using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Upnp.Core;

namespace Upnp.Ssdp;

/// <summary>A received datagram and the local endpoint it arrived on.</summary>
internal sealed record SsdpPacket(ReadOnlyMemory<byte> Data, IPEndPoint Source, LocalEndpointInfo Interface,
    bool Multicast);

internal interface ISsdpChannel : IDisposable
{
    IAsyncEnumerable<SsdpPacket> ReceiveAsync(CancellationToken ct);

    /// <summary>Sends from the address of <paramref name="via"/>. Socket errors are reported, not thrown.</summary>
    ValueTask SendAsync(ReadOnlyMemory<byte> data, IPEndPoint destination, LocalEndpointInfo via, CancellationToken ct);
}

internal interface ISsdpChannelFactory
{
    /// <param name="endpoints">Addresses to serve.</param>
    /// <param name="listen">True to also receive on port 1900.</param>
    ISsdpChannel Open(IReadOnlyList<LocalEndpointInfo> endpoints, bool listen);
}

internal static class SsdpGroup
{
    public const int Port = 1900;
    public static readonly IPAddress V4 = IPAddress.Parse("239.255.255.250");

    /// <summary>Link-local, site-local and global scope; all must be listened on.</summary>
    public static readonly IPAddress[] V6 = [IPAddress.Parse("ff02::c"), IPAddress.Parse("ff05::c"), IPAddress.Parse("ff0e::c")];

    /// <summary>Where to multicast from an endpoint, and the HOST header that goes with it.</summary>
    public static (IPEndPoint Destination, string Host) For(LocalEndpointInfo endpoint)
    {
        if (endpoint.Address.AddressFamily == AddressFamily.InterNetwork)
            return (new(V4, Port), "239.255.255.250:1900");
        if (!endpoint.Address.IsIPv6LinkLocal)
            return (new(V6[1], Port), "[FF05::C]:1900");
        return (new(new IPAddress(V6[0].GetAddressBytes(), endpoint.InterfaceIndex), Port), "[FF02::C]:1900");
    }
}

internal sealed class UdpChannelFactory(int ttl, ILogger? logger = null) : ISsdpChannelFactory
{
    public ISsdpChannel Open(IReadOnlyList<LocalEndpointInfo> endpoints, bool listen) =>
        new UdpChannel(endpoints, listen, ttl, logger ?? NullLogger.Instance);
}

/// <summary>
/// One sending socket per local address. When listening, one more socket on port 1900, shared with other stacks.
/// </summary>
internal sealed class UdpChannel : ISsdpChannel
{
    private readonly Dictionary<LocalEndpointInfo, Socket> _senders = [];
    private readonly List<(Socket Socket, LocalEndpointInfo? Owner)> _receivers = [];
    private readonly IReadOnlyList<LocalEndpointInfo> _endpoints;

    private readonly ILogger _logger;

    public UdpChannel(IReadOnlyList<LocalEndpointInfo> endpoints, bool listen, int ttl, ILogger logger)
    {
        _endpoints = endpoints;
        _logger = logger;
        foreach (var endpoint in _endpoints)
        {
            var socket = TryOpen(() => Sender(endpoint, ttl), endpoint.Address);
            if (socket is null) continue;
            _senders[endpoint] = socket;
            if (!listen) _receivers.Add((socket, endpoint));
        }

        if (!listen) return;
        foreach (var family in _endpoints.Select(e => e.Address.AddressFamily).Distinct())
        {
            if (TryOpen(() => Listener(family), family) is { } shared) _receivers.Add((shared, null));
        }
    }

    private Socket? TryOpen(Func<Socket> open, object what)
    {
        try
        {
            return open();
        }
        catch (SocketException e)
        {
            _logger.LogWarning(e, "No SSDP socket for {Address}", what);
            UpnpDiagnostics.Report(e);
            return null;
        }
    }

    private static Socket Sender(LocalEndpointInfo endpoint, int ttl)
    {
        var v4 = endpoint.Address.AddressFamily == AddressFamily.InterNetwork;
        var level = v4 ? SocketOptionLevel.IP : SocketOptionLevel.IPv6;
        var socket = new Socket(endpoint.Address.AddressFamily, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            socket.Bind(new IPEndPoint(endpoint.Address, 0));
            // IPv4 wants the interface index in network byte order, IPv6 does not.
            socket.SetSocketOption(level, SocketOptionName.MulticastInterface,
                v4 ? IPAddress.HostToNetworkOrder(endpoint.InterfaceIndex) : endpoint.InterfaceIndex);
            socket.SetSocketOption(level, SocketOptionName.MulticastTimeToLive, ttl);
            socket.MulticastLoopback = true;
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private Socket Listener(AddressFamily family)
    {
        var v4 = family == AddressFamily.InterNetwork;
        var level = v4 ? SocketOptionLevel.IP : SocketOptionLevel.IPv6;
        var socket = new Socket(family, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            if (!v4) socket.DualMode = false;
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            socket.SetSocketOption(level, SocketOptionName.PacketInformation, true);
            socket.Bind(new IPEndPoint(v4 ? IPAddress.Any : IPAddress.IPv6Any, SsdpGroup.Port));
            foreach (var index in _endpoints.Where(e => e.Address.AddressFamily == family)
                         .Select(e => e.InterfaceIndex).Distinct())
            {
                foreach (var group in v4 ? [SsdpGroup.V4] : SsdpGroup.V6)
                {
                    try
                    {
                        socket.SetSocketOption(level, SocketOptionName.AddMembership,
                            v4 ? new MulticastOption(group, index) : new IPv6MulticastOption(group, index));
                    }
                    catch (SocketException e)
                    {
                        _logger.LogWarning(e, "Cannot join {Group} on interface {Interface}", group, index);
                        UpnpDiagnostics.Report(e);
                    }
                }
            }
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    public async IAsyncEnumerable<SsdpPacket> ReceiveAsync([EnumeratorCancellation] CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var packets = Channel.CreateBounded<SsdpPacket>(
            new BoundedChannelOptions(256) { FullMode = BoundedChannelFullMode.DropOldest });
        var loops = _receivers.Select(r => ReceiveLoopAsync(r.Socket, r.Owner, packets.Writer, stop.Token)).ToList();
        try
        {
            // Without a socket nothing arrives, but the caller still waits for a change or its own cancellation.
            if (loops.Count == 0) await Task.Delay(Timeout.Infinite, ct).ConfigureAwait(false);
            await foreach (var packet in packets.Reader.ReadAllAsync(ct).ConfigureAwait(false))
                yield return packet;
        }
        finally
        {
            await stop.CancelAsync().ConfigureAwait(false);
            await Task.WhenAll(loops).ConfigureAwait(false);
        }
    }

    private async Task ReceiveLoopAsync(Socket socket, LocalEndpointInfo? owner, ChannelWriter<SsdpPacket> writer,
        CancellationToken ct)
    {
        // Larger than any datagram we accept, so oversized ones are recognised by the parser.
        var buffer = new byte[16 * 1024];
        var any = new IPEndPoint(socket.AddressFamily == AddressFamily.InterNetwork ? IPAddress.Any : IPAddress.IPv6Any, 0);
        while (!ct.IsCancellationRequested)
        {
            try
            {
                if (owner is null)
                {
                    var result = await socket.ReceiveMessageFromAsync(buffer, SocketFlags.None, any, ct)
                        .ConfigureAwait(false);
                    var source = (IPEndPoint)result.RemoteEndPoint;
                    var info = result.PacketInformation;
                    if (Arrival(_endpoints, info.Interface, source.Address, info.Address) is { } arrival)
                        writer.TryWrite(new(buffer[..result.ReceivedBytes], source, arrival.Endpoint,
                            arrival.Multicast));
                }
                else
                {
                    var result = await socket.ReceiveFromAsync(buffer, SocketFlags.None, any, ct).ConfigureAwait(false);
                    writer.TryWrite(new(buffer[..result.ReceivedBytes], (IPEndPoint)result.RemoteEndPoint, owner, false));
                }
            }
            catch (Exception e) when (e is OperationCanceledException or ObjectDisposedException)
            {
                return;
            }
            catch (SocketException e)
            {
                _logger.LogDebug(e, "SSDP receive failed");
                UpnpDiagnostics.Report(e);
                // Errors of one datagram, such as Windows reporting a send to a closed port, must not slow down
                // the next: anyone could cause them. Anything else might repeat at once.
                if (e.SocketErrorCode is not (SocketError.ConnectionReset or SocketError.MessageSize))
                    await Task.Delay(100, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

    /// <summary>The endpoint a datagram on port 1900 is for, null when it is for none.</summary>
    internal static (LocalEndpointInfo Endpoint, bool Multicast)? Arrival(
        IReadOnlyList<LocalEndpointInfo> endpoints, int interfaceIndex, IPAddress source, IPAddress destination)
    {
        // Linux also delivers groups other sockets joined, so check where it was meant to go.
        var multicast = SsdpGroup.V6.Any(g => SameAddress(g, destination)) || destination.Equals(SsdpGroup.V4);
        // An interface can have several addresses in one subnet: the one asked for comes first.
        var endpoint = endpoints.Where(e => e.InterfaceIndex == interfaceIndex
                && e.Address.AddressFamily == source.AddressFamily)
            .OrderByDescending(e => SameAddress(destination, e.Address))
            .ThenByDescending(e => e.Contains(source)).FirstOrDefault();
        return endpoint is not null && (multicast || SameAddress(destination, endpoint.Address))
            ? (endpoint, multicast)
            : null;
    }

    // IPAddress.Equals also compares the scope ID, which the two sides set differently.
    private static bool SameAddress(IPAddress a, IPAddress b) =>
        a.AddressFamily == b.AddressFamily && a.GetAddressBytes().AsSpan().SequenceEqual(b.GetAddressBytes());

    public async ValueTask SendAsync(ReadOnlyMemory<byte> data, IPEndPoint destination, LocalEndpointInfo via,
        CancellationToken ct)
    {
        if (!_senders.TryGetValue(via, out var socket)) return;
        try
        {
            await socket.SendToAsync(data, SocketFlags.None, destination, ct).ConfigureAwait(false);
        }
        catch (SocketException e)
        {
            // Not louder: an unreachable network fails for every datagram of an announcement.
            _logger.LogDebug(e, "SSDP send to {Destination} failed", destination);
            UpnpDiagnostics.Report(e);
        }
    }

    public void Dispose()
    {
        foreach (var socket in _senders.Values) socket.Dispose();
        foreach (var (socket, _) in _receivers) socket.Dispose();
    }
}
