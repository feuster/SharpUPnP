using System.Net;
using System.Net.Sockets;
using System.Runtime.CompilerServices;
using System.Text;
using System.Threading.Channels;

namespace Upnp.Ssdp.Tests;

internal sealed class FakeInterfaces(params LocalEndpointInfo[] endpoints) : INetworkInterfaceProvider
{
    public static readonly LocalEndpointInfo Lan = new(IPAddress.Parse("192.0.2.2"), 24, 1, "lan");
    public static readonly LocalEndpointInfo Other = new(IPAddress.Parse("198.51.100.2"), 24, 2, "other");

    public List<LocalEndpointInfo> Endpoints { get; } = [.. endpoints];

    /// <summary>Runs once, when a handler unsubscribes.</summary>
    public Action? OnUnsubscribe { get; set; }

    private EventHandler? _changed;

    public event EventHandler? Changed
    {
        add => _changed += value;
        remove
        {
            _changed -= value;
            var hook = OnUnsubscribe;
            OnUnsubscribe = null;
            hook?.Invoke();
        }
    }

    public IReadOnlyList<LocalEndpointInfo> GetEligibleInterfaces() => [.. Endpoints];

    public void RaiseChanged() => _changed?.Invoke(this, EventArgs.Empty);
}

internal sealed record Sent(SsdpDatagram Datagram, IPEndPoint Destination, LocalEndpointInfo Via);

/// <summary>Stands in for the sockets. Every opened channel shares the queues.</summary>
internal sealed class FakeNetwork : ISsdpChannelFactory
{
    private readonly Channel<SsdpPacket> _incoming = Channel.CreateUnbounded<SsdpPacket>();
    private readonly List<Sent> _sent = [];

    public IReadOnlyList<Sent> Sent { get { lock (_sent) return [.. _sent]; } }

    public int SendsAfterDispose;

    public Action<Sent>? OnSend { get; set; }

    /// <summary>Makes receiving end once the queued packets are read.</summary>
    public void Complete() => _incoming.Writer.TryComplete();

    public void Receive(string text, string source = "192.0.2.9", LocalEndpointInfo? via = null, bool multicast = true) =>
        _incoming.Writer.TryWrite(new(Encoding.UTF8.GetBytes(text), new IPEndPoint(IPAddress.Parse(source), 50000),
            via ?? FakeInterfaces.Lan, multicast));

    public ISsdpChannel Open(IReadOnlyList<LocalEndpointInfo> endpoints, bool listen) => new Channel_(this);

    private sealed class Channel_(FakeNetwork network) : ISsdpChannel
    {
        private volatile bool _disposed;

        public async IAsyncEnumerable<SsdpPacket> ReceiveAsync([EnumeratorCancellation] CancellationToken ct)
        {
            await foreach (var packet in network._incoming.Reader.ReadAllAsync(ct))
                yield return packet;
        }

        public ValueTask SendAsync(ReadOnlyMemory<byte> data, IPEndPoint destination, LocalEndpointInfo via,
            CancellationToken ct)
        {
            if (_disposed)
            {
                Interlocked.Increment(ref network.SendsAfterDispose);
                throw new ObjectDisposedException(nameof(ISsdpChannel));
            }
            ct.ThrowIfCancellationRequested();
            if (!SsdpDatagram.TryParse(data.Span, out var datagram)) throw new SocketException();
            var sent = new Sent(datagram, destination, via);
            lock (network._sent) network._sent.Add(sent);
            network.OnSend?.Invoke(sent);
            return ValueTask.CompletedTask;
        }

        public void Dispose() => _disposed = true;
    }
}
