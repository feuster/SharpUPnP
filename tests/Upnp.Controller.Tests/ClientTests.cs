using System.Net;
using System.Text;
using Upnp.Core;
using Upnp.Hosting;
using Upnp.Server;
using Upnp.Ssdp;
using Xunit;

namespace Upnp.Controller.Tests;

public sealed class ClientTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly StubDevice _device = new();
    private readonly ControlPoint _point = new();
    private readonly Dictionary<string, string> _sent = [];

    public void Dispose()
    {
        _device.Dispose();
        _point.Dispose();
    }

    // Answers each action with the values the test gives, and keeps the arguments of the last call.
    private async Task<RemoteService> Service(string type, Func<string, (string, string)[]> answer)
    {
        _device.Reply = (path, body) =>
        {
            if (path == "description.xml") return (200, StubDevice.Description(type: type));
            var request = SoapSerializer.ReadRequest(Encoding.UTF8.GetBytes(body));
            _sent.Clear();
            foreach (var (name, value) in request.Arguments) _sent[name] = value;
            return (200, Encoding.UTF8.GetString(SoapSerializer.WriteResponse(new(type, request.ActionName,
                [.. answer(request.ActionName).Select(v => KeyValuePair.Create(v.Item1, v.Item2))]))));
        };
        return (await _point.ConnectAsync(_device.Location, Ct)).Service(type)!;
    }

    private static string Items(int count, int from = 0) => DidlLiteSerializer.Write(Enumerable.Range(from, count)
        .Select(i => new DidlContainer($"{i}", "0", $"c{i}", "object.container", null, false)));

    [Theory]
    [InlineData(3, 0)]   // TotalMatches unknown
    [InlineData(3, 99)]  // promises more than it has
    public async Task Paging_ends(int perPage, int total)
    {
        var calls = 0;
        var client = new ContentDirectoryClient(await Service(StubDevice.Cds, _ => ++calls < 3
            ? [("Result", Items(perPage, calls * perPage)), ("NumberReturned", $"{perPage}"), ("TotalMatches", $"{total}")]
            : [("Result", Items(0)), ("NumberReturned", "0"), ("TotalMatches", $"{total}")]));
        Assert.Equal(2 * perPage, (await client.BrowseAllAsync("0", Ct)).Count);
        Assert.Equal(3, calls);
        Assert.Equal($"{2 * perPage}", _sent["StartingIndex"]);
    }

    [Fact]
    public async Task A_server_ignoring_the_start_index_is_asked_twice()
    {
        var calls = 0;
        var client = new ContentDirectoryClient(await Service(StubDevice.Cds, _ =>
        {
            calls++;
            return [("Result", Items(3)), ("NumberReturned", "3"), ("TotalMatches", "0")];
        }));
        Assert.Equal(3, (await client.BrowseAllAsync("0", Ct)).Count);
        Assert.Equal(2, calls);
    }

    [Theory]
    [InlineData("\\\\evil\\share\\a.mp3")]
    [InlineData("file:///etc/passwd")]
    [InlineData("javascript:alert(1)")]
    public async Task Only_web_urls_are_given_to_a_renderer(string url)
    {
        var transport = new AVTransportClient(await Service("urn:schemas-upnp-org:service:AVTransport:1", _ => []));
        var bad = new Uri(url, UriKind.RelativeOrAbsolute);
        var good = new Uri("http://192.168.0.2/a.mp3");
        var audio = new ProtocolInfo("http-get", "*", "audio/mpeg", "*");
        var item = new DidlItem("1", "0", "t", "object.item.audioItem", [new(bad, audio), new(good, audio)])
        {
            AlbumArtUri = bad,
        };

        await Assert.ThrowsAsync<InvalidOperationException>(() => transport.SetUriAsync(bad, item, Ct));
        await transport.SetUriAsync(good, item, Ct);
        var sent = (DidlItem)DidlLiteSerializer.Read(_sent["CurrentURIMetaData"]).Single();
        Assert.Equal(good, Assert.Single(sent.Resources).Uri);
        Assert.Null(sent.AlbumArtUri);
    }

    [Fact]
    public async Task Paging_counts_what_the_server_returned_not_what_could_be_read()
    {
        const string broken = """<DIDL-Lite xmlns="urn:schemas-upnp-org:metadata-1-0/DIDL-Lite/"><item/></DIDL-Lite>""";
        var client = new ContentDirectoryClient(await Service(StubDevice.Cds,
            _ => [("Result", broken), ("NumberReturned", "1"), ("TotalMatches", "2")]));
        Assert.Empty(await client.BrowseAllAsync("0", Ct));
        Assert.Equal("1", _sent["StartingIndex"]);
    }

    [Fact]
    public async Task Transport_sends_metadata_and_reads_unknown_values_as_null()
    {
        const string type = "urn:schemas-upnp-org:service:AVTransport:1";
        var transport = new AVTransportClient(await Service(type, action => action switch
        {
            "GetPositionInfo" => [("TrackDuration", "NOT_IMPLEMENTED"), ("RelTime", "0:01:02"), ("TrackURI", "")],
            "GetTransportInfo" => [("CurrentTransportState", "PLAYING"), ("CurrentTransportStatus", "OK")],
            _ => [],
        }));
        var item = new DidlItem("1", "0", "A & B", "object.item.audioItem",
            [new(new("http://192.168.0.2/a.mp3"), new("http-get", "*", "audio/mpeg", "*"))]);

        await transport.SetUriAsync(item.Resources[0].Uri, item, Ct);
        Assert.Equal(("0", "http://192.168.0.2/a.mp3"), (_sent["InstanceID"], _sent["CurrentURI"]));
        Assert.Equal("A & B", DidlLiteSerializer.Read(_sent["CurrentURIMetaData"]).Single().Title);

        await transport.PlayAsync(Ct);
        Assert.Equal("1", _sent["Speed"]);
        await transport.SeekAsync(TimeSpan.FromSeconds(75), Ct);
        Assert.Equal(("REL_TIME", "0:01:15"), (_sent["Unit"], _sent["Target"]));

        var position = await transport.GetPositionAsync(Ct);
        Assert.Equal((TimeSpan.FromSeconds(62), (TimeSpan?)null), (position.Position!.Value, position.Duration));
        Assert.Equal("PLAYING", await transport.GetStateAsync(Ct));
    }

    [Fact]
    public async Task Volume_stays_in_range_and_junk_is_null()
    {
        const string type = "urn:schemas-upnp-org:service:RenderingControl:1";
        var reply = "250";
        var rendering = new RenderingControlClient(await Service(type,
            action => action == "GetVolume" ? [("CurrentVolume", reply)] : []));
        await rendering.SetVolumeAsync(180, Ct);
        Assert.Equal(("100", "Master"), (_sent["DesiredVolume"], _sent["Channel"]));
        Assert.Equal(100, await rendering.GetVolumeAsync(Ct));
        reply = "loud";
        Assert.Null(await rendering.GetVolumeAsync(Ct));
        await rendering.SetMuteAsync(true, Ct);
        Assert.Equal("1", _sent["DesiredMute"]);
    }

    private sealed class Loopback : INetworkInterfaceProvider, ISsdpPublisher, IAsyncDisposable
    {
        public SsdpAdvertisement? Ad { get; private set; }
        public event EventHandler? Changed { add { } remove { } }
        public IReadOnlyList<LocalEndpointInfo> GetEligibleInterfaces() => [new(IPAddress.Loopback, 8, 1, "lo")];

        public Task<IAsyncDisposable> PublishAsync(SsdpAdvertisement advertisement, CancellationToken ct)
        {
            Ad = advertisement;
            return Task.FromResult<IAsyncDisposable>(this);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }

    [Fact]
    public async Task Browses_and_searches_our_media_server()
    {
        var folder = Directory.CreateTempSubdirectory("ctl").FullName;
        try
        {
            File.WriteAllBytes(Path.Combine(folder, "a.jpg"), [1]);
            File.WriteAllBytes(Path.Combine(folder, "b.jpg"), [1]);
            var library = new FolderLibrary(new() { Folders = { folder } });
            await library.ScanAsync(Ct);
            var network = new Loopback();
            await using var running = await new UpnpDeviceHost(network, null, null, _ => network)
                .StartAsync(new MediaServerDevice(library, new("uuid:t"), "Ours"), Ct);

            var server = await _point.ConnectAsync(network.Ad!.Location(IPAddress.Loopback), Ct);
            var client = new ContentDirectoryClient(server.Service("urn:schemas-upnp-org:service:ContentDirectory:1")!);
            var page = await client.BrowseAsync("0", 0, 2, Ct);
            Assert.Equal((2, 3), (page.Objects.Count, page.TotalMatches));
            Assert.Equal(3, (await client.BrowseAllAsync("0", Ct)).Count);
            Assert.Equal("Folders", (await client.GetAsync("folders", Ct))!.Title);
            var found = await client.SearchAsync("0", "upnp:class derivedfrom \"object.item\"", 0, 10, Ct);
            Assert.Equal(["a", "b"], found.Objects.Select(o => o.Title).Order());
            var fault = await Assert.ThrowsAsync<UpnpException>(() => client.BrowseAsync("nope", 0, 0, Ct));
            Assert.Equal(701, fault.Code.Value);
        }
        finally
        {
            Directory.Delete(folder, true);
        }
    }
}
