using System.Globalization;
using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Security.Cryptography;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Upnp.Core;
using Upnp.Ssdp;
using Upnp.WebServer;

namespace Upnp.Controller;

/// <summary>One event of a service.</summary>
/// <param name="Sequence">0 for the first event of a subscription.</param>
/// <param name="Properties">The changed variables.</param>
/// <param name="LastChange">The decoded LastChange of a renderer, null when there is none that can be read.</param>
public sealed record ServiceEvent(uint Sequence, IReadOnlyDictionary<string, string> Properties,
    LastChange? LastChange);

/// <summary>Follows the events of services.</summary>
public interface IEventSubscriber
{
    /// <summary>Subscribes, renews, and unsubscribes when the loop ends.</summary>
    IAsyncEnumerable<ServiceEvent> SubscribeAsync(RemoteService service, CancellationToken ct);
}

/// <inheritdoc/>
public sealed class EventSubscriber(INetworkInterfaceProvider interfaces, ILoggerFactory? logging = null)
    : IEventSubscriber
{
    // Each may be large.
    private const int QueueLength = 32;
    private static readonly TimeSpan Requested = TimeSpan.FromMinutes(30);
    private static readonly TimeSpan ShortestRenewal = TimeSpan.FromMilliseconds(500);
    private readonly ILoggerFactory _logging = logging ?? NullLoggerFactory.Instance;

    private sealed class Sink(string token, IPAddress device) : IEventNotificationSink
    {
        public Channel<ServiceEvent> Events { get; } = Channel.CreateBounded<ServiceEvent>(
            new BoundedChannelOptions(QueueLength) { FullMode = BoundedChannelFullMode.DropOldest });

        // Null until the answer to SUBSCRIBE is here; the first event may be faster.
        public volatile string? Sid;

        public ValueTask<bool> OnNotifyAsync(GenaNotification notification, CancellationToken ct)
        {
            var from = notification.RemoteAddress;
            if (from.IsIPv4MappedToIPv6) from = from.MapToIPv4();
            if (notification.Token != token || (Sid is { } sid && notification.Sid != sid)
                || !from.GetAddressBytes().AsSpan().SequenceEqual(device.GetAddressBytes()))
                return ValueTask.FromResult(false);

            LastChange? change = null;
            if (notification.Properties.TryGetValue("LastChange", out var xml))
            {
                try
                {
                    change = LastChangeSerializer.Read(xml);
                }
                catch (UpnpParseException)
                {
                    // The raw text is still passed on.
                }
            }
            Events.Writer.TryWrite(new(notification.Sequence, notification.Properties, change));
            return ValueTask.FromResult(true);
        }
    }

    /// <inheritdoc/>
    public async IAsyncEnumerable<ServiceEvent> SubscribeAsync(RemoteService service,
        [EnumeratorCancellation] CancellationToken ct)
    {
        var url = service.EventSubUrl
            ?? throw new InvalidOperationException($"{service.ServiceType} has no events.");
        var device = (await Dns.GetHostAddressesAsync(url.DnsSafeHost, ct).ConfigureAwait(false))[0];
        var local = LocalEndpointFor(device);
        var token = Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(16));
        var sink = new Sink(token, device);

        await using var server = new UpnpWebServer(new(ProductInfo.Name),
            _logging.CreateLogger<UpnpWebServer>());
        using var routes = server.Map(new("", Notifications: sink));
        await server.StartAsync([new(local.Address, local.PrefixLength)], ct).ConfigureAwait(false);
        var callback = new Uri(server.BaseAddresses[0], $"callback/{token}");

        // The device would go on sending to an address that is gone, and nothing would ever arrive.
        void OnAddresses(object? sender, EventArgs e)
        {
            if (!interfaces.GetEligibleInterfaces().Any(i => i.Address.Equals(local.Address)))
                sink.Events.Writer.TryComplete(new HttpRequestException("The local address changed; subscribe again."));
        }

        var granted = await SubscribeAsync(service, url, callback, sink, ct).ConfigureAwait(false);
        interfaces.Changed += OnAddresses;
        using var end = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var renewing = RenewAsync(service, url, callback, sink, granted, end.Token);
        try
        {
            await foreach (var e in sink.Events.Reader.ReadAllAsync(ct).ConfigureAwait(false))
                yield return e;
        }
        finally
        {
            interfaces.Changed -= OnAddresses;
            await end.CancelAsync().ConfigureAwait(false);
            await renewing.ConfigureAwait(false);
            await UnsubscribeAsync(service, url, sink).ConfigureAwait(false);
        }
    }

    private LocalEndpointInfo LocalEndpointFor(IPAddress device)
    {
        // The routing table knows which local address reaches the device.
        using var probe = new Socket(device.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        probe.Connect(device, 1900);
        var address = ((IPEndPoint)probe.LocalEndPoint!).Address.GetAddressBytes();
        var candidates = interfaces.GetEligibleInterfaces().Where(i => i.Contains(device)).ToList();
        return candidates.FirstOrDefault(i => i.Address.GetAddressBytes().AsSpan().SequenceEqual(address))
            ?? candidates.FirstOrDefault()
            ?? throw new HttpRequestException($"{device} is in none of the local networks.");
    }

    private static async Task<TimeSpan> SubscribeAsync(RemoteService service, Uri url, Uri callback, Sink sink,
        CancellationToken ct)
    {
        sink.Sid = null;
        using var request = Request("SUBSCRIBE", url);
        // A link-local zone means nothing to the device.
        var target = callback.HostNameType == UriHostNameType.IPv6
            ? new UriBuilder(callback) { Host = WithoutZone(callback) }.Uri
            : callback;
        request.Headers.TryAddWithoutValidation("CALLBACK", $"<{target.AbsoluteUri}>");
        request.Headers.TryAddWithoutValidation("NT", "upnp:event");
        var (sid, timeout) = await SendAsync(service, request, ct).ConfigureAwait(false);
        sink.Sid = sid ?? throw UpnpDiagnostics.Report(new UpnpParseException("Subscription without SID."));
        return timeout;
    }

    private static string WithoutZone(Uri uri) =>
        new IPAddress(IPAddress.Parse(uri.DnsSafeHost).GetAddressBytes()).ToString();

    private static async Task RenewAsync(RemoteService service, Uri url, Uri callback, Sink sink, TimeSpan granted,
        CancellationToken ct)
    {
        try
        {
            while (true)
            {
                var half = granted / 2;
                await Task.Delay(half > ShortestRenewal ? half : ShortestRenewal, ct).ConfigureAwait(false);
                try
                {
                    using var request = Request("SUBSCRIBE", url);
                    request.Headers.TryAddWithoutValidation("SID", sink.Sid);
                    granted = (await SendAsync(service, request, ct).ConfigureAwait(false)).Timeout;
                }
                catch (Exception e) when (e is HttpRequestException or TimeoutException)
                {
                    // Forgotten or briefly away: start over. A second failure ends the loop.
                    granted = await SubscribeAsync(service, url, callback, sink, ct).ConfigureAwait(false);
                }
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
        }
        catch (Exception e)
        {
            sink.Events.Writer.TryComplete(e);
        }
    }

    private static async Task UnsubscribeAsync(RemoteService service, Uri url, Sink sink)
    {
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(2));
        try
        {
            using var request = Request("UNSUBSCRIBE", url);
            request.Headers.TryAddWithoutValidation("SID", sink.Sid);
            await SendAsync(service, request, limit.Token).ConfigureAwait(false);
        }
        catch (Exception e) when (e is HttpRequestException or TimeoutException or OperationCanceledException)
        {
            // The device is gone; the subscription expires by itself.
        }
    }

    private static HttpRequestMessage Request(string method, Uri url) => new(new HttpMethod(method), url);

    private static async Task<(string? Sid, TimeSpan Timeout)> SendAsync(RemoteService service,
        HttpRequestMessage request, CancellationToken ct)
    {
        if (request.Method.Method == "SUBSCRIBE")
            request.Headers.TryAddWithoutValidation("TIMEOUT", $"Second-{(int)Requested.TotalSeconds}");
        var (status, headers) = await service.SendEventRequestAsync(request, ct).ConfigureAwait(false);
        if (status != HttpStatusCode.OK)
            throw UpnpDiagnostics.Report(
                new HttpRequestException($"{request.Method} answered {(int)status}.", null, status));

        string? Header(string name) =>
            headers.TryGetValues(name, out var values) ? values.FirstOrDefault()?.Trim() : null;
        var timeout = Header("TIMEOUT") is { } text
            && text.StartsWith("Second-", StringComparison.OrdinalIgnoreCase)
            && int.TryParse(text.AsSpan(7), NumberStyles.None, CultureInfo.InvariantCulture, out var seconds)
            && seconds < Requested.TotalSeconds
                ? TimeSpan.FromSeconds(seconds)
                : Requested;
        return (Header("SID"), timeout);
    }
}
