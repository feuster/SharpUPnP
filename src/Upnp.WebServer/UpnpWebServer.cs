using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Server.Kestrel.Core;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Upnp.Core;

namespace Upnp.WebServer;

/// <summary>Settings of the web server.</summary>
/// <param name="Server">SERVER header, "OS/version UPnP/1.1 product/version".</param>
/// <param name="Port">Port on every address; 0 picks a free one for each.</param>
public sealed record UpnpWebServerOptions(string Server, int Port = 0);

/// <summary>The HTTP side of UPnP. It serves fixed addresses; when they change, replace it.</summary>
public interface IUpnpWebServer : IAsyncDisposable
{
    /// <summary>Starts listening. Can be called once.</summary>
    /// <param name="addresses">Private, link-local or loopback addresses. Requests from outside all of these
    /// subnets are refused.</param>
    /// <param name="ct">Cancels the start.</param>
    /// <exception cref="ArgumentException">No address, or a public or unspecified one.</exception>
    Task StartAsync(IReadOnlyList<LocalSubnet> addresses, CancellationToken ct);

    /// <summary>One URL for each address, in the order given to <see cref="StartAsync"/>.</summary>
    IReadOnlyList<Uri> BaseAddresses { get; }

    /// <summary>The URL of a local address, ignoring its zone, or null if it is not served.</summary>
    Uri? BaseAddressFor(IPAddress local);

    /// <summary>Adds routes until the result is disposed.</summary>
    /// <exception cref="InvalidOperationException">The base path is in use.</exception>
    IDisposable Map(UpnpRoutes routes);
}

/// <inheritdoc/>
public sealed class UpnpWebServer : IUpnpWebServer
{
    private const int MaxConnections = 200;
    private const int MaxBodyBytes = 256 * 1024;

    private readonly UpnpWebServerOptions _options;
    private readonly ILogger _logger;
    private readonly ConcurrentDictionary<string, UpnpRoutes> _routes = new(StringComparer.Ordinal);
    private IReadOnlyList<LocalSubnet> _subnets = [];
    private WebApplication? _app;
    private int _started;

    /// <summary>Creates a server that is not yet listening.</summary>
    public UpnpWebServer(UpnpWebServerOptions options, ILogger<UpnpWebServer>? logger = null)
    {
        _options = options;
        _logger = logger ?? NullLogger<UpnpWebServer>.Instance;
    }

    /// <inheritdoc/>
    public IReadOnlyList<Uri> BaseAddresses { get; private set; } = [];

    /// <inheritdoc/>
    public async Task StartAsync(IReadOnlyList<LocalSubnet> addresses, CancellationToken ct)
    {
        if (addresses.Count == 0
            || !addresses.All(a => IPAddress.IsLoopback(a.Address) || LocalSubnet.IsLocalNetwork(a.Address)))
            throw new ArgumentException("Only private, link-local or loopback addresses are served.",
                nameof(addresses));
        if (Interlocked.Exchange(ref _started, 1) != 0)
            throw new InvalidOperationException("The server was already started.");

        _subnets = [.. addresses];
        var listening = new List<ListenOptions>();

        // The empty builder reads no configuration or environment of the application around it.
        var builder = WebApplication.CreateEmptyBuilder(new());
        builder.WebHost.UseKestrelCore().ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxConcurrentConnections = MaxConnections;
            kestrel.Limits.MaxRequestBodySize = MaxBodyBytes;
            foreach (var subnet in _subnets)
            {
                kestrel.Listen(subnet.Address, _options.Port, listen =>
                {
                    listen.Protocols = HttpProtocols.Http1;
                    listening.Add(listen);
                });
            }
        });
        builder.Services.AddSingleton<IHostLifetime, NoLifetime>();
        builder.Services.Configure<HostOptions>(host => host.ShutdownTimeout = TimeSpan.FromSeconds(2));

        _app = builder.Build();
        _app.Use((HttpContext context, RequestDelegate _) => HandleAsync(context));
        await _app.StartAsync(ct).ConfigureAwait(false);

        BaseAddresses = listening.Select(l => new UriBuilder("http",
            new IPAddress(l.IPEndPoint!.Address.GetAddressBytes()).ToString(), l.IPEndPoint.Port).Uri).ToList();
    }

    /// <inheritdoc/>
    public Uri? BaseAddressFor(IPAddress local)
    {
        for (var i = 0; i < BaseAddresses.Count; i++)
        {
            if (_subnets[i].Address.GetAddressBytes().AsSpan().SequenceEqual(local.GetAddressBytes()))
                return BaseAddresses[i];
        }
        return null;
    }

    /// <inheritdoc/>
    public IDisposable Map(UpnpRoutes routes)
    {
        var key = routes.BasePath.Trim('/') is { Length: > 0 } path ? "/" + path : "";
        if (!_routes.TryAdd(key, routes))
            throw new InvalidOperationException($"The base path '{routes.BasePath}' is in use.");
        return new Mapping(_routes, new(key, routes));
    }

    /// <inheritdoc/>
    public async ValueTask DisposeAsync()
    {
        if (Interlocked.Exchange(ref _app, null) is not { } app) return;
        // Open transfers are cut after the shutdown timeout.
        await app.StopAsync().ConfigureAwait(false);
        await app.DisposeAsync().ConfigureAwait(false);
    }

    private async Task HandleAsync(HttpContext context)
    {
        context.Response.Headers.Server = _options.Server;
        var connection = context.Connection;
        if (connection is not { RemoteIpAddress: { } remote, LocalIpAddress: { } local }
            || !_subnets.Any(s => s.Contains(remote))
            || !RequestGuard.IsOwnHost(context.Request.Headers.Host.ToString(), local, connection.LocalPort))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        try
        {
            await DispatchAsync(context, local).ConfigureAwait(false);
        }
        catch (Microsoft.AspNetCore.Http.BadHttpRequestException e)
        {
            Fail(context, e.StatusCode);
        }
        catch (Exception e) when (context.RequestAborted.IsCancellationRequested
            && e is OperationCanceledException or IOException)
        {
            // The client left.
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Request {Path} failed", context.Request.Path);
            UpnpDiagnostics.Report(e);
            Fail(context, StatusCodes.Status500InternalServerError);
        }
    }

    private static void Fail(HttpContext context, int status)
    {
        if (context.Response.HasStarted) context.Abort();
        else context.Response.StatusCode = status;
    }

    private Task DispatchAsync(HttpContext context, IPAddress local)
    {
        var path = context.Request.Path.Value ?? "";
        // The longest base path wins, so "" only takes what nothing else claims.
        foreach (var (key, routes) in _routes.OrderByDescending(r => r.Key.Length))
        {
            if (path.Length > key.Length && path[key.Length] == '/' && path.StartsWith(key, StringComparison.Ordinal))
                return RouteAsync(context, routes, path[(key.Length + 1)..], local);
        }
        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return Task.CompletedTask;
    }

    private Task RouteAsync(HttpContext context, UpnpRoutes routes, string rest, IPAddress local)
    {
        if ((rest == "description.xml" || rest.StartsWith("scpd/", StringComparison.Ordinal))
            && routes.Descriptions is { } descriptions)
            return DescribeAsync(context, descriptions, rest, local);

        if (rest.StartsWith("control/", StringComparison.Ordinal) && routes.Actions is { } actions)
            return SoapEndpoint.HandleAsync(context, actions, rest["control/".Length..], _logger);

        if (rest.StartsWith("event/", StringComparison.Ordinal) && routes.Subscriptions is { } subscriptions)
            return GenaEndpoint.SubscriptionAsync(context, subscriptions, rest["event/".Length..], local);
        if (rest.StartsWith("callback/", StringComparison.Ordinal) && routes.Notifications is { } sink)
            return GenaEndpoint.NotifyAsync(context, sink, rest["callback/".Length..]);

        if (rest.StartsWith("media/", StringComparison.Ordinal) && routes.Media is { } media)
            return MediaEndpoint.HandleAsync(context, media, rest["media/".Length..]);
        if (rest.StartsWith("art/", StringComparison.Ordinal) && routes.Art is { } art)
            return MediaEndpoint.HandleAsync(context, art, rest["art/".Length..]);

        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return Task.CompletedTask;
    }

    private static Task DescribeAsync(HttpContext context, IDescriptionProvider descriptions, string path,
        IPAddress local)
    {
        var response = context.Response;
        if (!RequestGuard.Allow(context, HttpMethods.Get, HttpMethods.Head)) return Task.CompletedTask;
        if (!descriptions.TryGet(path, local, out var xml))
        {
            response.StatusCode = StatusCodes.Status404NotFound;
            return Task.CompletedTask;
        }
        response.ContentType = "text/xml; charset=\"utf-8\"";
        response.ContentLength = xml.Length;
        return HttpMethods.IsHead(context.Request.Method)
            ? Task.CompletedTask
            : response.Body.WriteAsync(xml, context.RequestAborted).AsTask();
    }

    private sealed class Mapping(ConcurrentDictionary<string, UpnpRoutes> routes,
        KeyValuePair<string, UpnpRoutes> entry) : IDisposable
    {
        // Removes only its own entry, not one mapped later under the same path.
        public void Dispose() => routes.TryRemove(entry);
    }

    // The default lifetime would take over Ctrl+C from the application.
    private sealed class NoLifetime : IHostLifetime
    {
        public Task WaitForStartAsync(CancellationToken ct) => Task.CompletedTask;
        public Task StopAsync(CancellationToken ct) => Task.CompletedTask;
    }
}
