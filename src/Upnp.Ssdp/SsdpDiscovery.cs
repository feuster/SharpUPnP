using System.Globalization;
using System.Net;
using System.Runtime.CompilerServices;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Upnp.Core;

namespace Upnp.Ssdp;

/// <summary>Finds devices and follows their announcements.</summary>
public interface ISsdpDiscovery
{
    /// <summary>Searches once; ends a second after <paramref name="mx"/> seconds.</summary>
    IAsyncEnumerable<SsdpMessage> SearchAsync(string searchTarget, int mx, CancellationToken ct);

    /// <summary>Reports announcements until cancelled.</summary>
    IAsyncEnumerable<SsdpNotification> ListenAsync(CancellationToken ct);
}

/// <inheritdoc/>
public sealed class SsdpDiscovery : ISsdpDiscovery
{
    private readonly INetworkInterfaceProvider _interfaces;
    private readonly ISsdpChannelFactory _channels;
    private readonly ILogger _logger;

    /// <summary>Uses UDP sockets on the given interfaces.</summary>
    public SsdpDiscovery(INetworkInterfaceProvider interfaces, ILogger<SsdpDiscovery>? logger = null,
        SsdpOptions? options = null)
        : this(interfaces, new UdpChannelFactory((options ?? new()).Ttl, logger), logger)
    {
    }

    internal SsdpDiscovery(INetworkInterfaceProvider interfaces, ISsdpChannelFactory channels, ILogger? logger)
    {
        _interfaces = interfaces;
        _channels = channels;
        _logger = logger ?? NullLogger.Instance;
    }

    /// <inheritdoc/>
    public async IAsyncEnumerable<SsdpMessage> SearchAsync(string searchTarget, int mx,
        [EnumeratorCancellation] CancellationToken ct)
    {
        mx = Math.Clamp(mx, 1, 5);
        var endpoints = _interfaces.GetEligibleInterfaces();
        using var channel = _channels.Open(endpoints, listen: false);
        var requests = endpoints.Select(endpoint =>
        {
            var (destination, host) = SsdpGroup.For(endpoint);
            var data = new SsdpDatagram(SsdpKind.Search, new Dictionary<string, string>
            {
                ["HOST"] = host,
                ["MAN"] = "\"ssdp:discover\"",
                ["MX"] = mx.ToString(CultureInfo.InvariantCulture),
                ["ST"] = searchTarget,
            }).ToBytes();
            return (Data: data, Destination: destination, Via: endpoint);
        }).ToList();

        using var end = CancellationTokenSource.CreateLinkedTokenSource(ct);
        end.CancelAfter(TimeSpan.FromSeconds(mx + 1));
        var sending = SendSearchAsync(channel, requests, end.Token);
        var seen = new HashSet<(UniqueServiceName, Uri)>();
        try
        {
            await using var packets = channel.ReceiveAsync(end.Token).GetAsyncEnumerator(end.Token);
            while (true)
            {
                try
                {
                    if (!await packets.MoveNextAsync().ConfigureAwait(false)) break;
                }
                catch (OperationCanceledException) when (!ct.IsCancellationRequested)
                {
                    break;
                }

                if (ToMessage(packets.Current) is { } message && seen.Add((message.Usn, message.Location)))
                    yield return message;
            }
            // All answers are in; let the second round go out before the channel closes.
            await sending.ConfigureAwait(false);
        }
        finally
        {
            // Also when the caller stops early: nothing may use the channel after this.
            await end.CancelAsync().ConfigureAwait(false);
            await sending.ConfigureAwait(false);
        }
    }

    private static async Task SendSearchAsync(ISsdpChannel channel,
        IReadOnlyList<(byte[] Data, IPEndPoint Destination, LocalEndpointInfo Via)> requests, CancellationToken ct)
    {
        try
        {
            for (var round = 0; round < 2; round++)
            {
                if (round > 0) await Task.Delay(200, ct).ConfigureAwait(false);
                foreach (var (data, destination, via) in requests)
                    await channel.SendAsync(data, destination, via, ct).ConfigureAwait(false);
            }
        }
        catch (OperationCanceledException)
        {
            // The search is over.
        }
    }

    /// <inheritdoc/>
    public async IAsyncEnumerable<SsdpNotification> ListenAsync([EnumeratorCancellation] CancellationToken ct)
    {
        await foreach (var packet in Listening.ReceiveAsync(_interfaces, _channels, ct).ConfigureAwait(false))
        {
            if (ToNotification(packet) is { } notification)
                yield return notification;
        }
    }

    private SsdpMessage? ToMessage(SsdpPacket packet)
    {
        if (Parse(packet, SsdpKind.Response) is not { } headers) return null;
        if (Location(headers, packet.Interface) is not { } location
            || !headers.TryGetValue("ST", out var target)
            || !headers.TryGetValue("USN", out var usnText) || !UniqueServiceName.TryParse(usnText, out var usn))
            return Drop<SsdpMessage>(packet, "unusable search response");

        return new(usn, target, location, MaxAge(headers), headers.GetValueOrDefault("SERVER"), BootId(headers),
            packet.Source, packet.Interface);
    }

    private SsdpNotification? ToNotification(SsdpPacket packet)
    {
        if (Parse(packet, SsdpKind.Notify) is not { } headers) return null;
        SsdpNotificationKind? kind = headers.GetValueOrDefault("NTS") switch
        {
            "ssdp:alive" => SsdpNotificationKind.Alive,
            "ssdp:byebye" => SsdpNotificationKind.ByeBye,
            "ssdp:update" => SsdpNotificationKind.Update,
            _ => null,
        };
        var location = Location(headers, packet.Interface);
        if (kind is null || (location is null && kind != SsdpNotificationKind.ByeBye)
            || !headers.TryGetValue("NT", out var type)
            || !headers.TryGetValue("USN", out var usnText) || !UniqueServiceName.TryParse(usnText, out var usn))
            return Drop<SsdpNotification>(packet, "unusable notification");

        return new(kind.Value, usn, type, kind == SsdpNotificationKind.ByeBye ? null : location, MaxAge(headers),
            BootId(headers), packet.Source, packet.Interface);
    }

    private IReadOnlyDictionary<string, string>? Parse(SsdpPacket packet, SsdpKind expected)
    {
        if (!packet.Interface.Contains(packet.Source.Address))
            return Drop<IReadOnlyDictionary<string, string>>(packet, "source outside the subnet");
        if (!SsdpDatagram.TryParse(packet.Data.Span, out var datagram))
            return Drop<IReadOnlyDictionary<string, string>>(packet, "not SSDP");
        return datagram.Kind == expected ? datagram.Headers : null;
    }

    private T? Drop<T>(SsdpPacket packet, string reason) where T : class
    {
        _logger.LogDebug("SSDP datagram from {Source} dropped: {Reason}", packet.Source, reason);
        return null;
    }

    /// <summary>Only HTTP URLs with an address in the receiving subnet, so no one can point us elsewhere.</summary>
    private static Uri? Location(IReadOnlyDictionary<string, string> headers, LocalEndpointInfo endpoint) =>
        Uri.TryCreate(headers.GetValueOrDefault("LOCATION"), UriKind.Absolute, out var uri)
        && uri.Scheme == Uri.UriSchemeHttp
        && IPAddress.TryParse(uri.DnsSafeHost, out var address) && endpoint.Contains(address)
            ? address.IsIPv6LinkLocal ? Scoped(uri, address, endpoint.InterfaceIndex) : uri
            : null;

    // A link-local address is only reachable together with the interface it was seen on.
    private static Uri Scoped(Uri uri, IPAddress address, int interfaceIndex) => new(string.Create(
        CultureInfo.InvariantCulture,
        $"http://[{new IPAddress(address.GetAddressBytes())}%{interfaceIndex}]:{uri.Port}{uri.PathAndQuery}"));

    private static TimeSpan? MaxAge(IReadOnlyDictionary<string, string> headers)
    {
        foreach (var directive in headers.GetValueOrDefault("CACHE-CONTROL", "").Split(','))
        {
            var parts = directive.Split('=', 2);
            if (parts.Length == 2 && parts[0].Trim().Equals("max-age", StringComparison.OrdinalIgnoreCase)
                && int.TryParse(parts[1].Trim(), CultureInfo.InvariantCulture, out var seconds) && seconds >= 0)
                return TimeSpan.FromSeconds(seconds);
        }
        return null;
    }

    private static int? BootId(IReadOnlyDictionary<string, string> headers) =>
        int.TryParse(headers.GetValueOrDefault("BOOTID.UPNP.ORG"), CultureInfo.InvariantCulture, out var id) ? id : null;
}
