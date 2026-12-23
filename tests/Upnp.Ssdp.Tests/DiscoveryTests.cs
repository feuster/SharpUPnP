using Xunit;

namespace Upnp.Ssdp.Tests;

public class DiscoveryTests
{
    private static string Response(string location, string usn = "uuid:1::upnp:rootdevice") =>
        $"HTTP/1.1 200 OK\r\nCACHE-CONTROL: max-age = 1800\r\nLOCATION: {location}\r\nSERVER: s\r\n" +
        $"ST: upnp:rootdevice\r\nUSN: {usn}\r\nBOOTID.UPNP.ORG: 7\r\n\r\n";

    private static (SsdpDiscovery, FakeNetwork) Create()
    {
        var network = new FakeNetwork();
        return (new SsdpDiscovery(new FakeInterfaces(FakeInterfaces.Lan), network, null), network);
    }

    private static async Task<List<SsdpMessage>> Search(SsdpDiscovery discovery, int mx = 1)
    {
        var found = new List<SsdpMessage>();
        await foreach (var message in discovery.SearchAsync("ssdp:all", mx, TestContext.Current.CancellationToken))
            found.Add(message);
        return found;
    }

    [Fact]
    public async Task Search_maps_and_deduplicates_responses()
    {
        var (discovery, network) = Create();
        network.Receive(Response("http://192.0.2.9:80/d.xml"));
        network.Receive(Response("http://192.0.2.9:80/d.xml"));
        network.Complete();

        var message = Assert.Single(await Search(discovery));

        Assert.Equal("uuid:1", message.Usn.Udn.Value);
        Assert.Equal("upnp:rootdevice", message.SearchTarget);
        Assert.Equal(new Uri("http://192.0.2.9:80/d.xml"), message.Location);
        Assert.Equal(TimeSpan.FromMinutes(30), message.MaxAge);
        Assert.Equal(7, message.BootId);
        Assert.Equal(FakeInterfaces.Lan, message.Interface);
    }

    [Theory]
    [InlineData("https://192.0.2.9/d.xml")]
    [InlineData("file:///etc/passwd")]
    [InlineData("http://host.example/d.xml")]
    [InlineData("http://198.51.100.9/d.xml")]
    [InlineData("/d.xml")]
    public async Task Unsafe_location_is_dropped(string location)
    {
        var (discovery, network) = Create();
        network.Receive(Response(location));
        network.Complete();

        Assert.Empty(await Search(discovery));
    }

    [Fact]
    public async Task Source_outside_subnet_and_garbage_are_dropped()
    {
        var (discovery, network) = Create();
        network.Receive(Response("http://192.0.2.9/d.xml"), source: "203.0.113.5");
        network.Receive("garbage");
        network.Receive(Response("http://192.0.2.9/d.xml", usn: "nonsense"));
        network.Complete();

        Assert.Empty(await Search(discovery));
    }

    [Theory]
    [InlineData(0, "1")]
    [InlineData(2, "2")]
    [InlineData(99, "5")]
    public async Task Search_sends_twice_with_clamped_mx(int mx, string sent)
    {
        var (discovery, network) = Create();
        network.Complete();

        await Search(discovery, mx);
        // Sending runs beside receiving.
        for (var i = 0; i < 100 && network.Sent.Count < 2; i++)
            await Task.Delay(20, TestContext.Current.CancellationToken);

        Assert.All(network.Sent, s =>
        {
            Assert.Equal("239.255.255.250:1900", s.Destination.ToString());
            Assert.Equal(sent, s.Datagram.Headers["MX"]);
            Assert.Equal("\"ssdp:discover\"", s.Datagram.Headers["MAN"]);
            Assert.Equal("ssdp:all", s.Datagram.Headers["ST"]);
        });
        Assert.Equal(2, network.Sent.Count);
    }

    [Theory]
    [InlineData("ssdp:alive", SsdpNotificationKind.Alive)]
    [InlineData("ssdp:byebye", SsdpNotificationKind.ByeBye)]
    [InlineData("ssdp:update", SsdpNotificationKind.Update)]
    public async Task Listening_reports_each_notification_kind(string nts, SsdpNotificationKind kind)
    {
        var (discovery, network) = Create();
        var location = kind == SsdpNotificationKind.ByeBye ? "" : "LOCATION: http://192.0.2.9/d.xml\r\n";
        network.Receive($"NOTIFY * HTTP/1.1\r\n{location}NT: upnp:rootdevice\r\nNTS: {nts}\r\n" +
                        "USN: uuid:1::upnp:rootdevice\r\n\r\n");
        network.Complete();

        var found = new List<SsdpNotification>();
        await foreach (var n in discovery.ListenAsync(TestContext.Current.CancellationToken))
            found.Add(n);

        var notification = Assert.Single(found);
        Assert.Equal(kind, notification.Kind);
        Assert.Equal("upnp:rootdevice", notification.NotificationType);
    }
}
