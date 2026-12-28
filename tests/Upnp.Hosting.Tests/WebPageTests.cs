using System.Net;
using System.Text;
using Upnp.Core;
using Upnp.WebServer;
using Xunit;

namespace Upnp.Hosting.Tests;

public class WebPageTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed class Device : IUpnpMediaSource, IWebContentProvider
    {
        public UniqueDeviceName Udn => new("uuid:5ba7e57d-0000-4000-8000-000000000002");
        public string DeviceType => "urn:schemas-upnp-org:device:MediaServer:1";
        public string FriendlyName => "Pages";
        public string Manufacturer => "SharpUPnP";
        public string ModelName => "Test";
        public IReadOnlyList<IUpnpService> Services => [];
        public IReadOnlyList<IUpnpDevice> EmbeddedDevices => [];
        public IMediaResourceProvider? Media => null;
        public IMediaResourceProvider? Art => null;
        public IWebContentProvider? Web => this;

        public ValueTask<WebContent?> GetAsync(string path, IReadOnlyDictionary<string, string> query,
            CancellationToken ct) =>
            ValueTask.FromResult<WebContent?>(new(Encoding.UTF8.GetBytes("hello"), "text/html"));
    }

    [Fact]
    public async Task The_page_can_have_a_port_of_its_own()
    {
        var interfaces = new FakeInterfaces();
        interfaces.Set(FakeInterfaces.Loopback(1));
        var port = FreePort();
        var host = new UpnpDeviceHost(interfaces, new() { WebPort = port }, null, list => new FakePublisher(list));
        await using var hosted = await host.StartAsync(new Device(), Ct);
        using var client = new HttpClient();

        Assert.All(hosted.WebPages, page => Assert.Equal(port, page.Port));
        Assert.Equal("hello", await client.GetStringAsync($"http://127.0.0.1:{port}/", Ct));
        // The device's port has no page any more.
        var device = hosted.Locations[0];
        Assert.Equal(HttpStatusCode.NotFound,
            (await client.GetAsync($"http://127.0.0.1:{device.Port}/", Ct)).StatusCode);
    }

    [Fact]
    public async Task A_second_entry_leads_to_the_page()
    {
        var interfaces = new FakeInterfaces();
        interfaces.Set(FakeInterfaces.Loopback(1));
        var announced = new List<FakePublisher>();
        var host = new UpnpDeviceHost(interfaces, new() { WebPageEntry = true }, null, list =>
        {
            announced.Add(new(list));
            return announced[^1];
        });
        await using var hosted = await host.StartAsync(new Device(), Ct);
        using var client = new HttpClient();

        Assert.Equal(2, announced.Count);
        var location = announced[1].Location(1);
        var entry = DeviceDescriptionSerializer.Read(await client.GetByteArrayAsync(location, Ct)).Device;
        Assert.Equal("urn:schemas-upnp-org:device:Basic:1", entry.DeviceType);
        Assert.Equal("Pages (Web)", entry.FriendlyName);
        Assert.NotEqual(new Device().Udn, entry.Udn);
        Assert.Equal("hello",
            await client.GetStringAsync(new Uri(location, entry.PresentationUrl!.OriginalString), Ct));
    }

    private static int FreePort()
    {
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        return ((IPEndPoint)listener.LocalEndpoint).Port;
    }

    [Fact]
    public async Task A_page_is_served_on_localhost_which_is_not_announced()
    {
        var host = new UpnpDeviceHost(new FakeInterfaces(), null, null, list => new FakePublisher(list));
        await using var hosted = await host.StartAsync(new Device(), Ct);
        using var client = new HttpClient();

        var page = hosted.WebPages.First(p => p.Host == "127.0.0.1");

        Assert.Empty(hosted.Locations);
        Assert.Equal("hello", await client.GetStringAsync($"http://localhost:{page.Port}/", Ct));
        // Only the pages: no device to control there.
        var description = new Uri(page, "../description.xml");
        Assert.Equal(HttpStatusCode.NotFound, (await client.GetAsync(description, Ct)).StatusCode);
    }
}
