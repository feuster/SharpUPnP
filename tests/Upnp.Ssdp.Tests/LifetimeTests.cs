using Upnp.Core;
using Xunit;

namespace Upnp.Ssdp.Tests;

public class LifetimeTests
{
    private sealed class Device : IUpnpDevice
    {
        public UniqueDeviceName Udn => new("uuid:1");
        public string DeviceType => "urn:d:Basic:1";
        public string FriendlyName => "f";
        public string Manufacturer => "m";
        public string ModelName => "n";
        public IReadOnlyList<IUpnpService> Services => [];
        public IReadOnlyList<IUpnpDevice> EmbeddedDevices => [];
    }

    private static readonly SsdpAdvertisement Advertisement =
        new(new Device(), _ => new Uri("http://192.0.2.2:8080/d.xml"), 1, "s");

    private static SsdpPublisher Publisher(FakeInterfaces interfaces, FakeNetwork network) => new(interfaces, network,
        null, (delay, ct) => delay < TimeSpan.FromMinutes(1) ? Task.CompletedTask : Task.Delay(Timeout.Infinite, ct));

    // Only reachable with no address at all, so no socket is opened.
    [Fact]
    public async Task Listening_without_any_address_waits_instead_of_ending()
    {
        using var channel = new UdpChannelFactory(2).Open([], listen: true);
        using var limit = new CancellationTokenSource(TimeSpan.FromMilliseconds(200));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var _ in channel.ReceiveAsync(limit.Token)) { }
        });
    }

    // No socket is opened while there is no address; afterwards the fake stands in.
    private sealed class OfflineThenFake(FakeNetwork network) : ISsdpChannelFactory
    {
        public ISsdpChannel Open(IReadOnlyList<LocalEndpointInfo> endpoints, bool listen) => endpoints.Count == 0
            ? new UdpChannelFactory(2).Open(endpoints, listen)
            : network.Open(endpoints, listen);
    }

    [Fact]
    public async Task Listening_resumes_when_an_address_appears()
    {
        var interfaces = new FakeInterfaces();
        var network = new FakeNetwork();
        network.Receive("NOTIFY * HTTP/1.1\r\nNT: a\r\nNTS: ssdp:byebye\r\nUSN: uuid:1\r\n\r\n");
        var discovery = new SsdpDiscovery(interfaces, new OfflineThenFake(network), null);
        using var limit = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        await using var found = discovery.ListenAsync(limit.Token).GetAsyncEnumerator(limit.Token);
        var next = found.MoveNextAsync().AsTask();
        Assert.False(next.IsCompleted);

        interfaces.Endpoints.Add(FakeInterfaces.Lan);
        interfaces.RaiseChanged();

        Assert.True(await next);
    }

    [Fact]
    public void A_failing_subscriber_does_not_hide_the_change_from_others()
    {
        using var provider = new NetworkInterfaceProvider();
        var reached = false;
        provider.Changed += (_, _) => throw new InvalidOperationException("boom");
        provider.Changed += (_, _) => reached = true;

        provider.RaiseChanged();

        Assert.True(reached);
    }

    [Fact]
    public async Task Disposing_from_a_change_handler_does_not_throw()
    {
        var interfaces = new FakeInterfaces(FakeInterfaces.Lan);
        IAsyncDisposable? publication = null;
        interfaces.Changed += (_, _) => Block.Until(publication!.DisposeAsync().AsTask());
        publication = await Publisher(interfaces, new FakeNetwork())
            .PublishAsync(Advertisement, TestContext.Current.CancellationToken);

        interfaces.RaiseChanged();
    }

    [Fact]
    public async Task Dispose_between_two_rounds_still_sends_byebye()
    {
        var interfaces = new FakeInterfaces(FakeInterfaces.Lan);
        var network = new FakeNetwork();
        var publication = await Publisher(interfaces, network)
            .PublishAsync(Advertisement, TestContext.Current.CancellationToken);
        var disposing = new TaskCompletionSource<Task>(TaskCreationOptions.RunContinuationsAsynchronously);
        interfaces.OnUnsubscribe = () => disposing.SetResult(publication.DisposeAsync().AsTask());

        interfaces.RaiseChanged();
        await await disposing.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.Equal(3, network.Sent.Count(s => s.Datagram.Headers.GetValueOrDefault("NTS") == "ssdp:byebye"));
    }

    [Fact]
    public async Task Leaving_a_search_early_stops_sending()
    {
        var network = new FakeNetwork();
        network.Receive("HTTP/1.1 200 OK\r\nLOCATION: http://192.0.2.9/d.xml\r\nST: a\r\nUSN: uuid:1\r\n\r\n");
        var discovery = new SsdpDiscovery(new FakeInterfaces(FakeInterfaces.Lan), network, null);

        await foreach (var _ in discovery.SearchAsync("ssdp:all", 1, TestContext.Current.CancellationToken))
            break;
        await Task.Delay(500, TestContext.Current.CancellationToken);

        Assert.Equal(0, network.SendsAfterDispose);
    }
}

/// <summary>Blocks like a synchronous event handler would.</summary>
internal static class Block
{
    public static void Until(Task task) => Assert.True(task.Wait(TimeSpan.FromSeconds(5)));
}
