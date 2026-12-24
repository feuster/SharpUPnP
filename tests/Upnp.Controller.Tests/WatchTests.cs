using System.Net;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using Upnp.Core;
using Upnp.Ssdp;
using Xunit;

namespace Upnp.Controller.Tests;

public sealed class WatchTests : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly LocalEndpointInfo Lan = new(IPAddress.Parse("192.168.0.2"), 24, 1, "lan");
    private readonly FakeDiscovery _discovery = new();
    private readonly CancellationTokenSource _stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
    private IAsyncEnumerator<DeviceEvent> _events = null!;

    public ValueTask InitializeAsync()
    {
        _events = new DeviceWatcher(_discovery).WatchAsync(_stop.Token).GetAsyncEnumerator(_stop.Token);
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        await _stop.CancelAsync();
        _stop.Dispose();
    }

    private sealed class FakeDiscovery : ISsdpDiscovery
    {
        public Channel<SsdpNotification> Notifications { get; } = Channel.CreateUnbounded<SsdpNotification>();
        public List<SsdpMessage> Found { get; } = [];

        public async IAsyncEnumerable<SsdpMessage> SearchAsync(string searchTarget, int mx,
            [EnumeratorCancellation] CancellationToken ct)
        {
            await Task.Yield();
            foreach (var message in Found) yield return message;
        }

        public IAsyncEnumerable<SsdpNotification> ListenAsync(CancellationToken ct) =>
            Notifications.Reader.ReadAllAsync(ct);
    }

    private void Notify(SsdpNotificationKind kind, string udn, string? location = "http://192.168.0.9:1/d.xml",
        double? maxAge = 1800, int? boot = 1, string type = "upnp:rootdevice", string from = "192.168.0.9") =>
        _discovery.Notifications.Writer.TryWrite(new(kind, new(new(udn), type), type,
            location is null ? null : new(location), maxAge is { } s ? TimeSpan.FromSeconds(s) : null, boot,
            new(IPAddress.Parse(from), 1900), Lan));

    private async Task<(DeviceEventKind, string)> Next()
    {
        Assert.True(await _events.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(5), Ct));
        return (_events.Current.Kind, _events.Current.Udn.Value);
    }

    [Fact]
    public async Task Search_answers_and_announcements_give_one_event_per_device()
    {
        _discovery.Found.Add(new(new(new("uuid:a"), "upnp:rootdevice"), "upnp:rootdevice",
            new("http://192.168.0.9:1/d.xml"), TimeSpan.FromMinutes(30), null, 1,
            new(IPAddress.Parse("192.168.0.9"), 1900), Lan));
        Assert.Equal((DeviceEventKind.Found, "uuid:a"), await Next());
        Notify(SsdpNotificationKind.Alive, "uuid:a");
        Notify(SsdpNotificationKind.Alive, "uuid:a", "http://[fe80::1]:1/d.xml");
        Notify(SsdpNotificationKind.Alive, "uuid:x", type: "urn:x:device:Child:1");
        Notify(SsdpNotificationKind.Alive, "uuid:b");
        Assert.Equal((DeviceEventKind.Found, "uuid:b"), await Next());
    }

    [Fact]
    public async Task New_port_or_boot_id_is_an_update_and_byebye_loses()
    {
        Notify(SsdpNotificationKind.Alive, "uuid:a");
        Assert.Equal(DeviceEventKind.Found, (await Next()).Item1);
        Notify(SsdpNotificationKind.Alive, "uuid:a", "http://192.168.0.9:2/d.xml");
        Assert.Equal(DeviceEventKind.Updated, (await Next()).Item1);
        Assert.Equal(2, _events.Current.Location.Port);
        Notify(SsdpNotificationKind.Alive, "uuid:a", "http://192.168.0.9:2/d.xml", boot: 2);
        Assert.Equal(DeviceEventKind.Updated, (await Next()).Item1);
        Notify(SsdpNotificationKind.ByeBye, "uuid:a", null);
        Assert.Equal(DeviceEventKind.Lost, (await Next()).Item1);
        Notify(SsdpNotificationKind.ByeBye, "uuid:a", null);
        Notify(SsdpNotificationKind.Alive, "uuid:a");
        Assert.Equal(DeviceEventKind.Found, (await Next()).Item1);
    }

    [Fact]
    public async Task Find_prefers_ipv4_and_skips_what_cannot_be_connected()
    {
        using var stub = new StubDevice { Reply = (_, _) => (200, StubDevice.Description()) };
        SsdpMessage Answer(string udn, Uri location) => new(new(new(udn), null), "x", location, null, null, null,
            new(IPAddress.Loopback, 1900), Lan);
        _discovery.Found.Add(Answer("uuid:stub", new("http://[::1]:1/d.xml")));
        _discovery.Found.Add(Answer("uuid:stub", stub.Location));
        _discovery.Found.Add(Answer("uuid:gone", new("http://127.0.0.1:1/d.xml")));
        using var point = new ControlPoint();
        var skipped = new List<Uri>();

        var found = await point.FindAsync(_discovery, "x", (location, _) => skipped.Add(location), Ct);
        Assert.Equal(stub.Location, Assert.Single(found).Location);
        Assert.Equal(1, Assert.Single(skipped).Port);
    }

    [Fact]
    public async Task The_address_on_the_renderers_network_is_chosen()
    {
        using var stub = new StubDevice { Reply = (_, _) => (200, StubDevice.Description()) };
        var other = new LocalEndpointInfo(IPAddress.Parse("10.0.0.2"), 24, 2, "virtual");
        SsdpMessage Answer(string udn, Uri location, LocalEndpointInfo via) => new(new(new(udn), null), "x",
            location, null, null, null, new(IPAddress.Loopback, 1900), via);
        var onLan = new Uri("http://127.0.0.1:1/d.xml");
        using var point = new ControlPoint();

        _discovery.Found.Add(Answer("uuid:server", stub.Location, other));
        _discovery.Found.Add(Answer("uuid:server", onLan, Lan));
        var server = Assert.Single(await point.FindAsync(_discovery, "x", null, Ct));
        _discovery.Found.Clear();
        _discovery.Found.Add(Answer("uuid:renderer", stub.Location, Lan));
        var renderer = Assert.Single(await point.FindAsync(_discovery, "x", null, Ct));

        Assert.Equal(onLan, server.LocationNear(renderer));
        Assert.Equal(renderer.Location, renderer.LocationNear(server));
    }

    [Fact]
    public async Task A_failed_address_is_never_chosen()
    {
        using var stub = new StubDevice { Reply = (_, _) => (200, StubDevice.Description()) };
        var other = new LocalEndpointInfo(IPAddress.Parse("10.0.0.2"), 24, 2, "virtual");
        SsdpMessage Answer(string udn, Uri location, LocalEndpointInfo via) => new(new(new(udn), null), "x",
            location, null, null, null, new(IPAddress.Loopback, 1900), via);
        using var point = new ControlPoint();

        _discovery.Found.Add(Answer("uuid:server", new("http://127.0.0.1:1/d.xml"), Lan));
        _discovery.Found.Add(Answer("uuid:server", stub.Location, other));
        var failed = 0;
        var server = Assert.Single(await point.FindAsync(_discovery, "x", (_, _) => failed++, Ct));
        // A device with a working address is not reported.
        Assert.Equal(0, failed);
        _discovery.Found.Clear();
        _discovery.Found.Add(Answer("uuid:gone", new("http://127.0.0.1:1/d.xml"), Lan));
        _discovery.Found.Add(Answer("uuid:gone", new("http://127.0.0.1:2/d.xml"), other));
        Assert.Empty(await point.FindAsync(_discovery, "x", (_, _) => failed++, Ct));
        Assert.Equal(1, failed);
        _discovery.Found.Clear();
        _discovery.Found.Add(Answer("uuid:renderer", stub.Location, Lan));
        var renderer = Assert.Single(await point.FindAsync(_discovery, "x", null, Ct));

        Assert.Equal(stub.Location, server.LocationNear(renderer));
    }

    [Fact]
    public async Task A_silent_device_does_not_delay_the_others()
    {
        using var stub = new StubDevice { Reply = (_, _) => (200, StubDevice.Description()) };
        using var silent = new StubDevice { Reply = (_, _) => null };
        SsdpMessage Answer(string udn, Uri location) => new(new(new(udn), null), "x", location, null, null, null,
            new(IPAddress.Loopback, 1900), Lan);
        _discovery.Found.Add(Answer("uuid:silent", silent.Location));
        _discovery.Found.Add(Answer("uuid:stub", stub.Location));
        using var point = new ControlPoint(new() { Timeout = TimeSpan.FromSeconds(30) });

        await using var found = point.FindEachAsync(_discovery, "x", null, Ct).GetAsyncEnumerator(Ct);
        Assert.True(await found.MoveNextAsync().AsTask().WaitAsync(TimeSpan.FromSeconds(10), Ct));
        Assert.Equal(stub.Location, found.Current.Location);
    }

    [Fact]
    public async Task Search_floods_are_bounded()
    {
        for (var i = 0; i < 200; i++)
            _discovery.Found.Add(new(new(new($"uuid:{i}"), null), "x", new($"http://127.0.0.1:1/{i}"), null, null,
                null, new(IPAddress.Loopback, 1900), Lan));
        using var point = new ControlPoint(new() { Timeout = TimeSpan.FromMilliseconds(200) });
        var failed = 0;
        Assert.Empty(await point.FindAsync(_discovery, "x", (_, _) => Interlocked.Increment(ref failed), Ct)
            .WaitAsync(TimeSpan.FromSeconds(10), Ct));
        Assert.Equal(64, failed);
    }

    [Fact]
    public async Task Two_networks_do_not_flip_the_address()
    {
        var other = new LocalEndpointInfo(IPAddress.Parse("172.20.0.2"), 24, 2, "virtual");
        Notify(SsdpNotificationKind.Alive, "uuid:a");
        await Next();
        _discovery.Notifications.Writer.TryWrite(new(SsdpNotificationKind.Alive,
            new(new("uuid:a"), "upnp:rootdevice"), "upnp:rootdevice", new("http://172.20.0.9:1/d.xml"),
            TimeSpan.FromMinutes(30), 1, new(IPAddress.Parse("172.20.0.9"), 1900), other));
        Notify(SsdpNotificationKind.Alive, "uuid:a");
        Notify(SsdpNotificationKind.Alive, "uuid:b");
        Assert.Equal((DeviceEventKind.Found, "uuid:b"), await Next());
    }

    [Fact]
    public async Task Silent_device_expires()
    {
        Notify(SsdpNotificationKind.Alive, "uuid:a", maxAge: 0.3);
        await Next();
        Assert.Equal((DeviceEventKind.Lost, "uuid:a"), await Next());
    }

    [Fact]
    public async Task Flood_of_devices_is_bounded()
    {
        for (var i = 0; i < 300; i++)
            Notify(SsdpNotificationKind.Alive, $"uuid:{i}", from: $"192.168.0.{10 + i / 20}");
        for (var i = 0; i < 256; i++) await Next();
        Notify(SsdpNotificationKind.ByeBye, "uuid:0", null);
        Assert.Equal((DeviceEventKind.Lost, "uuid:0"), await Next());
    }

    [Fact]
    public async Task One_host_cannot_fill_the_list()
    {
        for (var i = 0; i < 300; i++) Notify(SsdpNotificationKind.Alive, $"uuid:{i}");
        Notify(SsdpNotificationKind.Alive, "uuid:other", from: "192.168.0.10");
        for (var i = 0; i < 32; i++) Assert.Equal((DeviceEventKind.Found, $"uuid:{i}"), await Next());
        Assert.Equal((DeviceEventKind.Found, "uuid:other"), await Next());
    }
}
