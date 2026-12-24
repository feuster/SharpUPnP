using System.Collections.Concurrent;
using System.Diagnostics;
using Upnp.Core;
using Xunit;

namespace Upnp.Server.Tests;

public class ServiceTests
{
    private static readonly Uri BaseUrl = new("http://192.168.0.5:1234/dev/");
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly FakeLibrary _library = new();

    private MediaServerDevice Device(TimeSpan? moderation = null) =>
        new(_library, new("uuid:x"), "Server", moderation ?? TimeSpan.FromSeconds(2));

    private async Task<Dictionary<string, string>> Call(int service, string action,
        params (string Name, string Value)[] arguments)
    {
        var target = Device().Services[service];
        var response = await target.InvokeAsync(
            new(target.ServiceType, action, [.. arguments.Select(a => new KeyValuePair<string, string>(a.Name, a.Value))]),
            BaseUrl, Ct);
        return response.Arguments.ToDictionary(a => a.Key, a => a.Value);
    }

    private Task<Dictionary<string, string>> Browse(string id, string flag = "BrowseDirectChildren",
        string filter = "*", string start = "0", string count = "0", string sort = "") =>
        Call(0, "Browse", ("ObjectID", id), ("BrowseFlag", flag), ("Filter", filter), ("StartingIndex", start),
            ("RequestedCount", count), ("SortCriteria", sort));

    private static async Task<int> Error(Func<Task> call) =>
        (await Assert.ThrowsAsync<UpnpException>(call)).Code.Value;

    [Fact]
    public void Device_is_a_media_server_with_both_services()
    {
        var device = Device();
        Assert.Equal("urn:schemas-upnp-org:device:MediaServer:1", device.DeviceType);
        Assert.Equal(
            ["urn:schemas-upnp-org:service:ContentDirectory:1", "urn:schemas-upnp-org:service:ConnectionManager:1"],
            device.Services.Select(s => s.ServiceType));
        // Every argument must refer to a declared variable.
        foreach (var description in device.Services.Select(s => s.Description))
            foreach (var argument in description.Actions.SelectMany(a => a.Arguments))
                Assert.Contains(description.StateVariables, v => v.Name == argument.RelatedStateVariable);
    }

    [Fact]
    public async Task Browse_metadata_and_children()
    {
        var metadata = await Browse("0", "BrowseMetadata");
        Assert.Equal(("1", "1", "100"),
            (metadata["NumberReturned"], metadata["TotalMatches"], metadata["UpdateID"]));
        Assert.Equal("-1", Assert.Single(DidlLiteSerializer.Read(metadata["Result"])).ParentId);

        var children = await Browse("m");
        Assert.Equal(("3", "3"), (children["NumberReturned"], children["TotalMatches"]));
        Assert.Equal(["B", "a", "C"], DidlLiteSerializer.Read(children["Result"]).Select(o => o.Title));
    }

    [Fact]
    public async Task A_reply_too_big_to_read_holds_fewer_objects()
    {
        var title = new string('&', 20_000);
        _library.Huge = [.. Enumerable.Range(0, 300).Select(i => FakeLibrary.Songs[0] with { Id = $"h{i}", Title = title })];
        var page = await Browse("m");
        var returned = int.Parse(page["NumberReturned"]);
        Assert.InRange(returned, 1, 299);
        Assert.Equal("300", page["TotalMatches"]);
        Assert.Equal(returned, DidlLiteSerializer.Read(page["Result"]).Count);
    }

    [Fact]
    public async Task Browse_pages_and_counts()
    {
        var page = await Browse("m", start: "1", count: "1");
        Assert.Equal(("1", "3"), (page["NumberReturned"], page["TotalMatches"]));
        await Browse("m", count: "0");
        Assert.Equal((0, 500), _library.LastPage);
        await Browse("m", start: "4294967295", count: "4294967295");
        Assert.Equal((int.MaxValue, 500), _library.LastPage);
        Assert.Equal(402, await Error(() => Browse("m", start: "-1")));
        Assert.Equal(402, await Error(() => Browse("m", "Both")));
    }

    [Fact]
    public async Task Sort_is_passed_on_and_an_unsupported_one_refused()
    {
        await Browse("m", sort: "+upnp:artist,-dc:title");
        Assert.Equal([new SortField("upnp:artist", false), new SortField("dc:title", true)], _library.LastSort);
        Assert.Equal(709, await Error(() => Browse("m", sort: "+res@size")));
        Assert.Equal(709, await Error(() => Browse("m", sort: "dc:title")));
        Assert.Equal(709, await Error(() => Browse("m", sort: "+dc:date,+dc:date")));
    }

    [Fact]
    public async Task Unknown_object_and_wrong_kind_are_refused()
    {
        Assert.Equal(701, await Error(() => Browse("nope")));
        Assert.Equal(701, await Error(() => Browse("nope", "BrowseMetadata")));
        Assert.Equal(710, await Error(() => Browse("s0")));
    }

    [Fact]
    public async Task Filter_keeps_only_required_and_requested_properties()
    {
        var bare = Assert.IsType<DidlItem>(DidlLiteSerializer.Read((await Browse("s0", "BrowseMetadata", ""))["Result"])[0]);
        Assert.Equal(("B", null, null, 0), (bare.Title, bare.Artist, bare.AlbumArtUri, bare.Resources.Count));

        var some = Assert.IsType<DidlItem>(DidlLiteSerializer.Read(
            (await Browse("s0", "BrowseMetadata", "upnp:artist,res,res@size"))["Result"])[0]);
        Assert.Equal(("Artist", null), (some.Artist, some.Album));
        Assert.Equal((10L, null), (some.Resources[0].Size, some.Resources[0].Duration));
    }

    [Fact]
    public async Task Urls_are_resolved_against_the_interface_of_the_call()
    {
        var item = Assert.IsType<DidlItem>(DidlLiteSerializer.Read((await Browse("s0", "BrowseMetadata"))["Result"])[0]);
        Assert.Equal("http://192.168.0.5:1234/dev/media/r0", item.Resources[0].Uri.AbsoluteUri);
        Assert.Equal("http://192.168.0.5:1234/dev/art/r0", item.AlbumArtUri!.AbsoluteUri);
    }

    [Fact]
    public async Task Capabilities_and_update_id()
    {
        Assert.Contains("dc:title", (await Call(0, "GetSortCapabilities"))["SortCaps"]);
        Assert.Equal("100", (await Call(0, "GetSystemUpdateID"))["Id"]);
    }

    [Fact]
    public async Task Search_returns_matches_below_the_container()
    {
        Task<Dictionary<string, string>> Search(string id, string criteria) =>
            Call(0, "Search", ("ContainerID", id), ("SearchCriteria", criteria), ("Filter", "*"),
                ("StartingIndex", "0"), ("RequestedCount", "0"), ("SortCriteria", ""));

        var found = await Search("m", "dc:title = \"a\"");
        Assert.Equal(("1", "1"), (found["NumberReturned"], found["TotalMatches"]));
        var item = Assert.IsType<DidlItem>(Assert.Single(DidlLiteSerializer.Read(found["Result"])));
        Assert.StartsWith("http://192.168.0.5:1234/dev/media/", item.Resources[0].Uri.AbsoluteUri);
        Assert.Equal(710, await Error(() => Search("s0", "*")));
        Assert.Equal(710, await Error(() => Search("nope", "*")));
        Assert.Contains("upnp:class", (await Call(0, "GetSearchCapabilities"))["SearchCaps"]);
    }

    [Fact]
    public async Task Connection_manager_answers()
    {
        var protocols = await Call(1, "GetProtocolInfo");
        Assert.Equal(("http-get:*:audio/mpeg:*,http-get:*:image/jpeg:*", ""), (protocols["Source"], protocols["Sink"]));
        Assert.Equal("0", (await Call(1, "GetCurrentConnectionIDs"))["ConnectionIDs"]);
        var info = await Call(1, "GetCurrentConnectionInfo", ("ConnectionID", "0"));
        Assert.Equal(("-1", "-1", "-1", "Output", "Unknown"),
            (info["RcsID"], info["AVTransportID"], info["PeerConnectionID"], info["Direction"], info["Status"]));
        Assert.Equal(706, await Error(() => Call(1, "GetCurrentConnectionInfo", ("ConnectionID", "1"))));
        Assert.Equal(3, Device().Services[1].GetEventedState().Count);
    }

    [Fact]
    public async Task System_update_id_is_evented_moderated()
    {
        var service = Device(TimeSpan.FromMilliseconds(400)).Services[0];
        var events = new ConcurrentQueue<(long At, string Value)>();
        var watch = Stopwatch.StartNew();
        service.StateChanged += (_, e) => events.Enqueue((watch.ElapsedMilliseconds, e.Changes["SystemUpdateID"]));

        _library.Change();
        _library.Change();
        _library.Change();
        await Task.Delay(900, Ct);

        Assert.Equal(["101", "103"], events.Select(e => e.Value));
        Assert.True(events.Last().At - events.First().At >= 350);
        Assert.Equal("103", service.GetEventedState()["SystemUpdateID"]);
    }
}
