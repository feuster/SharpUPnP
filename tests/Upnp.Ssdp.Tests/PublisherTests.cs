using System.Net;
using Upnp.Core;
using Xunit;

namespace Upnp.Ssdp.Tests;

public class PublisherTests
{
    private sealed record Service(string ServiceType) : IUpnpService
    {
        public string ServiceId => ServiceType;
        public ServiceDescription Description { get; } = new([], []);
        public ValueTask<SoapResponse> InvokeAsync(SoapRequest request, Uri baseUrl, CancellationToken ct) => throw new NotSupportedException();
        public IReadOnlyDictionary<string, string> GetEventedState() => new Dictionary<string, string>();
        public event EventHandler<StateChangedEventArgs>? StateChanged { add { } remove { } }
    }

    private sealed record Device(string Id, string DeviceType, IReadOnlyList<IUpnpService> Services,
        IReadOnlyList<IUpnpDevice> EmbeddedDevices) : IUpnpDevice
    {
        public UniqueDeviceName Udn => new(Id);
        public string FriendlyName => "f";
        public string Manufacturer => "m";
        public string ModelName => "n";
    }

    private static readonly Device Root = new("uuid:root", "urn:d:Root:1", [new Service("urn:s:A:1")],
        [new Device("uuid:child", "urn:d:Child:1", [new Service("urn:s:B:1")], [])]);

    private static readonly SsdpAdvertisement Advertisement =
        new(Root, address => new Uri($"http://{address}:8080/d.xml"), 3, "os UPnP/1.1 test/1");

    private readonly FakeInterfaces _interfaces = new(FakeInterfaces.Lan);
    private readonly FakeNetwork _network = new();
    private readonly List<TimeSpan> _delays = [];

    // Short waits pass at once; the re-announce wait never does.
    private SsdpPublisher Publisher() => new(_interfaces, _network, null, (delay, ct) =>
    {
        lock (_delays) _delays.Add(delay);
        return delay < TimeSpan.FromMinutes(1) ? Task.CompletedTask : Task.Delay(Timeout.Infinite, ct);
    });

    private static async Task Until(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++)
            await Task.Delay(10, TestContext.Current.CancellationToken);
        Assert.True(condition());
    }

    private IEnumerable<Sent> Notifications(string nts) =>
        _network.Sent.Where(s => s.Datagram.Headers.GetValueOrDefault("NTS") == nts);

    private List<Sent> Responses() => _network.Sent.Where(s => s.Datagram.Kind == SsdpKind.Response).ToList();

    private static string Search(string target, string? mx = "3", string man = "\"ssdp:discover\"") =>
        $"M-SEARCH * HTTP/1.1\r\nHOST: 239.255.255.250:1900\r\nMAN: {man}\r\n" +
        (mx is null ? "" : $"MX: {mx}\r\n") + $"ST: {target}\r\n\r\n";

    [Fact]
    public async Task Announces_every_device_and_service_twice()
    {
        await using var publication = await Publisher().PublishAsync(Advertisement, TestContext.Current.CancellationToken);

        var alive = Notifications("ssdp:alive").ToList();
        Assert.Equal(14, alive.Count);
        Assert.Equal(
        [
            "uuid:child", "uuid:child::urn:d:Child:1", "uuid:child::urn:s:B:1", "uuid:root",
            "uuid:root::upnp:rootdevice", "uuid:root::urn:d:Root:1", "uuid:root::urn:s:A:1",
        ], alive.Select(s => s.Datagram.Headers["USN"]).Distinct().Order(StringComparer.Ordinal));
        var headers = alive[0].Datagram.Headers;
        Assert.Equal("239.255.255.250:1900", headers["HOST"]);
        Assert.Equal("max-age=300", headers["CACHE-CONTROL"]);
        Assert.Equal("http://192.0.2.2:8080/d.xml", headers["LOCATION"]);
        Assert.Equal("os UPnP/1.1 test/1", headers["SERVER"]);
        Assert.Equal("3", headers["CONFIGID.UPNP.ORG"]);
        Assert.True(long.Parse(headers["BOOTID.UPNP.ORG"]) > 1_700_000_000);
        Assert.InRange(_delays[0], TimeSpan.Zero, TimeSpan.FromMilliseconds(100));
        await Until(() => { lock (_delays) return _delays.Any(d => d > TimeSpan.FromMinutes(1)); });
        lock (_delays)
            Assert.InRange(_delays.Single(d => d > TimeSpan.FromMinutes(1)), TimeSpan.FromSeconds(75), TimeSpan.FromSeconds(150));
    }

    [Fact]
    public async Task Dispose_sends_byebye_even_after_the_publish_token_is_cancelled()
    {
        using var cts = new CancellationTokenSource();
        var publication = await Publisher().PublishAsync(Advertisement, cts.Token);
        await cts.CancelAsync();

        await publication.DisposeAsync();

        Assert.Equal(7, Notifications("ssdp:byebye").Count());
    }

    [Fact]
    public async Task Line_break_in_server_is_refused() => await Assert.ThrowsAsync<ArgumentException>(() =>
        Publisher().PublishAsync(Advertisement with { Server = "a\r\nX: 1" }, TestContext.Current.CancellationToken));

    [Theory]
    [InlineData("ssdp:all", 7)]
    [InlineData("upnp:rootdevice", 1)]
    [InlineData("uuid:child", 1)]
    [InlineData("urn:d:Child:1", 1)]
    [InlineData("urn:s:A:1", 1)]
    [InlineData("urn:s:Missing:1", 0)]
    public async Task Search_is_answered_for_matching_targets(string target, int count)
    {
        await using var publication = await Publisher().PublishAsync(Advertisement, TestContext.Current.CancellationToken);

        _network.Receive(Search(target));
        _network.Receive(Search("uuid:root"));

        await Until(() => Responses().Count >= count + 1);
        var replies = Responses().Where(r => r.Datagram.Headers["ST"] != "uuid:root" || target == "ssdp:all").ToList();
        if (target != "ssdp:all") Assert.Equal(count, replies.Count);
        Assert.All(replies, r =>
        {
            if (target != "ssdp:all") Assert.Equal(target, r.Datagram.Headers["ST"]);
            Assert.Equal("192.0.2.9:50000", r.Destination.ToString());
            foreach (var name in new[] { "CACHE-CONTROL", "DATE", "EXT", "LOCATION", "SERVER", "USN", "BOOTID.UPNP.ORG", "CONFIGID.UPNP.ORG" })
                Assert.True(r.Datagram.Headers.ContainsKey(name), name);
        });
    }

    [Theory]
    [InlineData(null, "\"ssdp:discover\"", true, false)]
    [InlineData("x", "\"ssdp:discover\"", true, false)]
    [InlineData("2", "ssdp:other", true, false)]
    [InlineData(null, "\"ssdp:discover\"", false, true)]
    public async Task Invalid_searches_are_ignored(string? mx, string man, bool multicast, bool answered)
    {
        await using var publication = await Publisher().PublishAsync(Advertisement, TestContext.Current.CancellationToken);

        _network.Receive(Search("uuid:child", mx, man), multicast: multicast);
        _network.Receive(Search("uuid:root"));

        await Until(() => Responses().Any(r => r.Datagram.Headers["ST"] == "uuid:root"));
        Assert.Equal(answered, Responses().Any(r => r.Datagram.Headers["ST"] == "uuid:child"));
    }

    [Fact]
    public async Task Reply_delay_stays_within_capped_mx()
    {
        await using var publication = await Publisher().PublishAsync(Advertisement, TestContext.Current.CancellationToken);
        await Until(() => { lock (_delays) return _delays.Any(d => d > TimeSpan.FromMinutes(1)); });
        int before;
        lock (_delays) before = _delays.Count;

        for (var i = 0; i < 9; i++) _network.Receive(Search("uuid:root", "120"));

        await Until(() => Responses().Count == 9);
        lock (_delays) Assert.All(_delays.Skip(before), d => Assert.InRange(d, TimeSpan.Zero, TimeSpan.FromSeconds(5)));
    }

    [Fact]
    public async Task One_source_gets_at_most_ten_searches_answered()
    {
        await using var publication = await Publisher().PublishAsync(Advertisement, TestContext.Current.CancellationToken);

        for (var i = 0; i < 30; i++) _network.Receive(Search("uuid:root"));
        _network.Receive(Search("uuid:child"), source: "192.0.2.10");

        await Until(() => Responses().Any(r => r.Datagram.Headers["ST"] == "uuid:child"));
        await Task.Delay(100, TestContext.Current.CancellationToken);
        Assert.Equal(10, Responses().Count(r => r.Datagram.Headers["ST"] == "uuid:root"));
    }

    [Fact]
    public async Task Added_interface_sends_update_before_alive_with_a_new_boot_id()
    {
        await using var publication = await Publisher().PublishAsync(Advertisement, TestContext.Current.CancellationToken);
        var oldBootId = _network.Sent[0].Datagram.Headers["BOOTID.UPNP.ORG"];
        var before = _network.Sent.Count;

        _interfaces.Endpoints.Add(FakeInterfaces.Other);
        _interfaces.RaiseChanged();

        await Until(() => _network.Sent.Count >= before + 7 + 28);
        var after = _network.Sent.Skip(before).ToList();
        var updates = after.Take(7).ToList();
        Assert.All(updates, u =>
        {
            Assert.Equal("ssdp:update", u.Datagram.Headers["NTS"]);
            Assert.Equal(FakeInterfaces.Lan, u.Via);
            Assert.Equal(oldBootId, u.Datagram.Headers["BOOTID.UPNP.ORG"]);
        });
        var newBootId = updates[0].Datagram.Headers["NEXTBOOTID.UPNP.ORG"];
        Assert.True(long.Parse(newBootId) > long.Parse(oldBootId));
        Assert.All(after.Skip(7), s =>
        {
            Assert.Equal("ssdp:alive", s.Datagram.Headers["NTS"]);
            Assert.Equal(newBootId, s.Datagram.Headers["BOOTID.UPNP.ORG"]);
        });
        Assert.Contains(after, s => s.Datagram.Headers["LOCATION"] == "http://198.51.100.2:8080/d.xml");
    }
}
