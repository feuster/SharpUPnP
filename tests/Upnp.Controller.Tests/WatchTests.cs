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
        double? maxAge = 1800, int? boot = 1, string type = "upnp:rootdevice") =>
        _discovery.Notifications.Writer.TryWrite(new(kind, new(new(udn), type), type,
            location is null ? null : new(location), maxAge is { } s ? TimeSpan.FromSeconds(s) : null, boot,
            new(IPAddress.Parse("192.168.0.9"), 1900), Lan));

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
    public async Task Silent_device_expires()
    {
        Notify(SsdpNotificationKind.Alive, "uuid:a", maxAge: 0.3);
        await Next();
        Assert.Equal((DeviceEventKind.Lost, "uuid:a"), await Next());
    }

    [Fact]
    public async Task Flood_of_devices_is_bounded()
    {
        for (var i = 0; i < 300; i++) Notify(SsdpNotificationKind.Alive, $"uuid:{i}");
        for (var i = 0; i < 256; i++) await Next();
        Notify(SsdpNotificationKind.ByeBye, "uuid:0", null);
        Assert.Equal((DeviceEventKind.Lost, "uuid:0"), await Next());
    }
}
