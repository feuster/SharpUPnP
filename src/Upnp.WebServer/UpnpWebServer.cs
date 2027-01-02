using System.Collections.Concurrent;
using System.Net;
using Microsoft.AspNetCore.Connections;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.AspNetCore.Server.Kestrel.Core.Features;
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
/// <param name="Names">Further host names a request may name, beside the computer's own.</param>
/// <param name="Users">Bounds the devices that are served media and the calls of the pages; null for no limit. The
/// computer itself does not count.</param>
public sealed record UpnpWebServerOptions(string Server, int Port = 0, IReadOnlyList<string>? Names = null,
    UserLimit? Users = null);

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
    // shortcut: an IPv6 host with several addresses gets this for each. Grouping by /64 would let one device of a
    // home network shut out the others; MaxConnections bounds the total.
    private const int MaxConnectionsPerSource = 64;
    private static readonly TimeSpan HandlerDrainLimit = TimeSpan.FromSeconds(5);

    private readonly UpnpWebServerOptions _options;
    private readonly ILogger _logger;
    private readonly ConcurrentDictionary<string, UpnpRoutes> _routes = new(StringComparer.Ordinal);
    private IReadOnlyList<LocalSubnet> _subnets = [];
    private readonly Dictionary<IPAddress, int> _sources = [];
    private readonly SemaphoreSlim _lifecycle = new(1, 1);
    private readonly HashSet<string> _names = new(RequestGuard.OwnNames(), StringComparer.OrdinalIgnoreCase);
    private WebApplication? _app;
    private bool _started;
    private int _running;
    private volatile bool _disposed;

    /// <summary>Creates a server that is not yet listening.</summary>
    public UpnpWebServer(UpnpWebServerOptions options, ILogger<UpnpWebServer>? logger = null)
    {
        // Kestrel refuses a header outside ASCII, on every request.
        _options = options with { Server = string.Concat(options.Server.Select(c => c is >= ' ' and <= '~' ? c : '?')) };
        _logger = logger ?? NullLogger<UpnpWebServer>.Instance;
        _names.UnionWith((options.Names ?? []).Select(n => n.Trim().TrimEnd('.')));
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
        await _lifecycle.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            ObjectDisposedException.ThrowIf(_disposed, this);
            if (_started) throw new InvalidOperationException("The server was already started.");
            try
            {
                await ListenAsync(addresses, ct).ConfigureAwait(false);
            }
            catch
            {
                if (_app is { } failed) await failed.DisposeAsync().ConfigureAwait(false);
                _app = null;
                throw;
            }
            _started = true;
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    private async Task ListenAsync(IReadOnlyList<LocalSubnet> addresses, CancellationToken ct)
    {
        _subnets = [.. addresses];
        var listening = new List<ListenOptions>();

        // The empty builder reads no configuration or environment of the application around it.
        var builder = WebApplication.CreateEmptyBuilder(new());
        builder.WebHost.UseKestrelCore().ConfigureKestrel(kestrel =>
        {
            kestrel.AddServerHeader = false;
            kestrel.Limits.MaxConcurrentConnections = MaxConnections;
            kestrel.Limits.MaxRequestBodySize = MaxBodyBytes;
            // Twice the default: more is ready when a player seeks or the disk hesitates.
            kestrel.Limits.MaxResponseBufferSize = 128 * 1024;
            foreach (var subnet in _subnets)
            {
                kestrel.Listen(subnet.Address, _options.Port, listen =>
                {
                    listen.Protocols = HttpProtocols.Http1;
                    listening.Add(listen);
                    listen.Use(next => connection => AdmitAsync(connection, next));
                });
            }
        });
        builder.Services.AddSingleton<IHostLifetime, NoLifetime>();
        builder.Services.Configure<HostOptions>(host => host.ShutdownTimeout = TimeSpan.FromSeconds(1));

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
        _disposed = true;
        // Waits for a running start: Kestrel crashes the process when it is disposed while starting.
        await _lifecycle.WaitAsync().ConfigureAwait(false);
        try
        {
            if (_app is not { } app) return;
            _app = null;
            try
            {
                // Open transfers are cut after the shutdown timeout.
                await app.StopAsync().ConfigureAwait(false);
            }
            finally
            {
                // A handler that ignores the abort is waited for, but not for ever.
                for (var waited = TimeSpan.Zero; Volatile.Read(ref _running) > 0 && waited < HandlerDrainLimit;
                    waited += TimeSpan.FromMilliseconds(50))
                    await Task.Delay(50).ConfigureAwait(false);
                await app.DisposeAsync().ConfigureAwait(false);
            }
        }
        finally
        {
            _lifecycle.Release();
        }
    }

    // Runs when a connection opens, so a refused one costs nothing afterwards. A paused player keeps its
    // connection for as long as it likes, hence the limit per source.
    private async Task AdmitAsync(ConnectionContext connection, ConnectionDelegate next)
    {
        if (connection.RemoteEndPoint is not IPEndPoint { Address: var source }
            || !_subnets.Any(s => s.Contains(source)))
            return;

        lock (_sources)
        {
            var open = _sources.GetValueOrDefault(source);
            if (open >= MaxConnectionsPerSource) return;
            _sources[source] = open + 1;
        }
        try
        {
            await next(connection).ConfigureAwait(false);
        }
        finally
        {
            lock (_sources)
            {
                if (--_sources[source] == 0) _sources.Remove(source);
            }
        }
    }

    private async Task HandleAsync(HttpContext context)
    {
        context.Response.Headers.Server = _options.Server;
        var connection = context.Connection;
        if (connection.LocalIpAddress is not { } local
            || !RequestGuard.IsOwnHost(context.Request.Headers.Host.ToString(), local, connection.LocalPort, _names))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return;
        }

        Interlocked.Increment(ref _running);
        IDisposable? place = null;
        try
        {
            if (_options.Users is { } users && Counts(context, local))
            {
                if ((place = users.Enter(connection.RemoteIpAddress ?? IPAddress.None)) is null)
                {
                    await RefuseAsync(context).ConfigureAwait(false);
                    return;
                }
            }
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
        finally
        {
            place?.Dispose();
            Interlocked.Decrement(ref _running);
        }
    }

    // What a person uses: media and the calls of the pages. Descriptions, browsing by UPnP and events do not count:
    // televisions and routers ask for them on their own.
    internal static bool Counts(HttpContext context, IPAddress local)
    {
        if (context.Connection.RemoteIpAddress is not { } remote || IPAddress.IsLoopback(remote) || remote.Equals(local))
            return false;
        var path = context.Request.Path.Value ?? "";
        // An open page asks for the status and a station's song by itself: a forgotten tab must not keep its place.
        return path.Contains("/media/", StringComparison.Ordinal) || path.Contains("/web/api/", StringComparison.Ordinal)
            && !path.EndsWith("/web/api/status", StringComparison.Ordinal)
            && !path.EndsWith("/web/api/song", StringComparison.Ordinal);
    }

    // Marked, so that the page can tell it from another refusal and say it in its language.
    private static Task RefuseAsync(HttpContext context)
    {
        context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
        context.Response.Headers.RetryAfter = "60";
        context.Response.Headers["X-Busy"] = "users";
        return context.Response.WriteAsync("The server is used by too many devices. Try again later.");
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
        // What a person types: the address alone.
        if (path == "/" && _routes.FirstOrDefault(r => r.Value.Web is not null) is { Value: not null } page)
        {
            context.Response.Redirect(page.Key + "/web/");
            return Task.CompletedTask;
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
        if (rest.StartsWith("icon/", StringComparison.Ordinal) && routes.Icons is { } icons)
            return MediaEndpoint.HandleAsync(context, icons, rest["icon/".Length..]);
        if (routes.Web is { } web)
        {
            if (rest.StartsWith("web/", StringComparison.Ordinal)) return PageAsync(context, web, rest["web/".Length..]);
            // Relative links need the slash.
            if (rest == "web")
            {
                context.Response.Redirect(context.Request.Path + "/");
                return Task.CompletedTask;
            }
        }

        context.Response.StatusCode = StatusCodes.Status404NotFound;
        return Task.CompletedTask;
    }

    // False when the call is for the pages.
    private static async Task<bool> CallAsync(HttpContext context, IWebRequestHandler handler, string path)
    {
        var request = context.Request;
        // A browser names the page a call comes from; one of another server is refused.
        var origin = request.Headers.Origin.ToString();
        if (origin.Length > 0 && !HttpMethods.IsGet(request.Method) && !HttpMethods.IsHead(request.Method)
            && !origin.Equals($"{request.Scheme}://{request.Headers.Host}", StringComparison.OrdinalIgnoreCase))
        {
            context.Response.StatusCode = StatusCodes.Status403Forbidden;
            return true;
        }
        var token = request.Headers["X-Token"].ToString();
        var call = new WebRequest(request.Method, path,
            request.Query.ToDictionary(q => q.Key, q => q.Value.ToString(), StringComparer.Ordinal),
            context.Connection.RemoteIpAddress ?? IPAddress.None, token.Length > 0 ? token : null,
            request.ContentLength, max =>
            {
                context.Features.GetRequiredFeature<IHttpMaxRequestBodySizeFeature>().MaxRequestBodySize = max;
                return request.Body;
            });
        if (await handler.HandleAsync(call, context.RequestAborted).ConfigureAwait(false) is not { } reply)
            return false;
        var response = context.Response;
        response.StatusCode = reply.Status;
        response.Headers.CacheControl = "no-store";
        response.Headers.XContentTypeOptions = "nosniff";
        if (reply.Body.Length == 0) return true;
        response.ContentType = "application/json; charset=utf-8";
        response.ContentLength = reply.Body.Length;
        if (!HttpMethods.IsHead(request.Method))
            await response.Body.WriteAsync(reply.Body, context.RequestAborted).ConfigureAwait(false);
        return true;
    }

    private static async Task PageAsync(HttpContext context, IWebContentProvider web, string path)
    {
        if (web is IWebRequestHandler handler && path.StartsWith("api/", StringComparison.Ordinal)
            && await CallAsync(context, handler, path).ConfigureAwait(false)) return;
        if (!RequestGuard.Allow(context, HttpMethods.Get, HttpMethods.Head)) return;
        var response = context.Response;
        var query = context.Request.Query.ToDictionary(q => q.Key, q => q.Value.ToString(), StringComparer.Ordinal);
        if (await web.GetAsync(path, query, context.RequestAborted).ConfigureAwait(false) is not { } content)
        {
            response.StatusCode = StatusCodes.Status404NotFound;
            return;
        }
        // Titles and tags come from files: nothing may run that this server did not send as a script file.
        response.Headers.ContentSecurityPolicy =
            // The stations and channels of playlists come from elsewhere. A page that plays them itself fetches them
            // (connect), hands them to the video as a blob and may do so in a worker, and their logos are pictures of
            // theirs (img); scripts stay this server's.
            "default-src 'self'; connect-src 'self' http: https:; media-src 'self' blob: http: https:; "
            + "img-src 'self' http: https:; worker-src 'self' blob:; object-src 'none'; base-uri 'none'; form-action 'none'; frame-ancestors 'none'";
        response.Headers.XContentTypeOptions = "nosniff";
        response.Headers.CacheControl = "no-cache";
        response.ContentType = content.ContentType;
        if (content.Open is { } open)
        {
            if (!HttpMethods.IsHead(context.Request.Method))
                await StreamAsync(context, open, StalledStreamLimit).ConfigureAwait(false);
            return;
        }
        response.ContentLength = content.Body.Length;
        if (!HttpMethods.IsHead(context.Request.Method))
            await response.Body.WriteAsync(content.Body, context.RequestAborted).ConfigureAwait(false);
    }

    // A paused player takes nothing for a while; a forgotten one must not keep what makes the content for ever.
    private static readonly TimeSpan StalledStreamLimit = TimeSpan.FromMinutes(10);

    private static async Task StreamAsync(HttpContext context, Func<CancellationToken, ValueTask<Stream?>> open,
        TimeSpan stalled)
    {
        var aborted = context.RequestAborted;
        var stream = await open(aborted).ConfigureAwait(false);
        if (stream is null)
        {
            context.Response.StatusCode = StatusCodes.Status503ServiceUnavailable;
            return;
        }
        await using (stream.ConfigureAwait(false))
        {
            if (context.Features.Get<IHttpMinResponseDataRateFeature>() is { } rate) rate.MinDataRate = null;
            var buffer = new byte[64 * 1024];
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(aborted);
            try
            {
                int read;
                while ((read = await stream.ReadAsync(buffer, aborted).ConfigureAwait(false)) > 0)
                {
                    limit.CancelAfter(stalled);
                    await context.Response.Body.WriteAsync(buffer.AsMemory(0, read), limit.Token)
                        .ConfigureAwait(false);
                    limit.CancelAfter(Timeout.InfiniteTimeSpan);
                }
            }
            catch (OperationCanceledException)
            {
                // The client left, or takes nothing: either way it is over.
                context.Abort();
            }
            catch (IOException)
            {
                context.Abort();
            }
        }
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
