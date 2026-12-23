using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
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
}

internal sealed class UdpChannelFactory(int ttl) : ISsdpChannelFactory
{
    public ISsdpChannel Open(IReadOnlyList<LocalEndpointInfo> endpoints, bool listen) =>
        new UdpChannel(endpoints, listen, ttl);
}

/// <summary>
/// One sending socket per local address. When listening, one more socket on port 1900, shared with other stacks.
/// </summary>
internal sealed class UdpChannel : ISsdpChannel
{
    private readonly Dictionary<LocalEndpointInfo, Socket> _senders = [];
    private readonly List<(Socket Socket, LocalEndpointInfo? Owner)> _receivers = [];
    private readonly IReadOnlyList<LocalEndpointInfo> _endpoints;

    public UdpChannel(IReadOnlyList<LocalEndpointInfo> endpoints, bool listen, int ttl)
    {
        _endpoints = endpoints.Where(e => e.Address.AddressFamily == AddressFamily.InterNetwork).ToList();
        foreach (var endpoint in _endpoints)
        {
            var socket = TryOpen(() => Sender(endpoint, ttl));
            if (socket is null) continue;
            _senders[endpoint] = socket;
            if (!listen) _receivers.Add((socket, endpoint));
        }

        if (listen && _endpoints.Count > 0 && TryOpen(() => Listener()) is { } shared)
            _receivers.Add((shared, null));
    }

    private static Socket? TryOpen(Func<Socket> open)
    {
        try
        {
            return open();
        }
        catch (SocketException e)
        {
            UpnpDiagnostics.Report(e);
            return null;
        }
    }

    private static Socket Sender(LocalEndpointInfo endpoint, int ttl)
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            socket.Bind(new IPEndPoint(endpoint.Address, 0));
            socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastInterface,
                IPAddress.HostToNetworkOrder(endpoint.InterfaceIndex));
            socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.MulticastTimeToLive, ttl);
            socket.MulticastLoopback = true;
            return socket;
        }
        catch
        {
            socket.Dispose();
            throw;
        }
    }

    private Socket Listener()
    {
        var socket = new Socket(AddressFamily.InterNetwork, SocketType.Dgram, ProtocolType.Udp);
        try
        {
            socket.SetSocketOption(SocketOptionLevel.Socket, SocketOptionName.ReuseAddress, true);
            socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.PacketInformation, true);
            socket.Bind(new IPEndPoint(IPAddress.Any, SsdpGroup.Port));
            foreach (var index in _endpoints.Select(e => e.InterfaceIndex).Distinct())
            {
                try
                {
                    socket.SetSocketOption(SocketOptionLevel.IP, SocketOptionName.AddMembership,
                        new MulticastOption(SsdpGroup.V4, index));
                }
                catch (SocketException e)
                {
                    UpnpDiagnostics.Report(e);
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
            if (loops.Count == 0) yield break;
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
        var any = new IPEndPoint(IPAddress.Any, 0);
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
                    // Linux also delivers groups other sockets joined, so check where it was meant to go.
                    var endpoint = _endpoints.Where(e => e.InterfaceIndex == info.Interface)
                        .OrderByDescending(e => e.Contains(source.Address)).FirstOrDefault();
                    var multicast = info.Address.Equals(SsdpGroup.V4);
                    if (endpoint is not null && (multicast || info.Address.Equals(endpoint.Address)))
                        writer.TryWrite(new(buffer[..result.ReceivedBytes], source, endpoint, multicast));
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
                // Windows reports ConnectionReset after a send to a closed port; keep receiving.
                UpnpDiagnostics.Report(e);
                await Task.Delay(100, CancellationToken.None).ConfigureAwait(false);
            }
        }
    }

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
            UpnpDiagnostics.Report(e);
        }
    }

    public void Dispose()
    {
        foreach (var socket in _senders.Values) socket.Dispose();
        foreach (var (socket, _) in _receivers) socket.Dispose();
    }
}
