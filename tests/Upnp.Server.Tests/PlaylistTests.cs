using System.Text;
using Upnp.Core;
using Xunit;

namespace Upnp.Server.Tests;

public sealed class PlaylistTests : IDisposable
{
    private readonly MediaFolder _folder = new();
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public void Dispose() => _folder.Dispose();

    private void List(string name, string text) => _folder.File(name, Encoding.UTF8.GetBytes(text));

    private static async Task<IReadOnlyList<DidlObject>> ChildrenAsync(FolderLibrary library, string id) =>
        (await library.GetChildrenAsync(id, 0, 100, [], Ct)).Objects;

    // The playlists and folders of the one media folder.
    private async Task<IReadOnlyList<DidlObject>> TopAsync(FolderLibrary library)
    {
        await library.ScanAsync(Ct);
        var root = Assert.Single(await ChildrenAsync(library, "folders"));
        return await ChildrenAsync(library, root.Id);
    }

    [Fact]
    public async Task Entries_keep_their_order_and_may_repeat_or_come_from_other_folders()
    {
        _folder.File("a/b.wav", MediaFolder.Wav());
        _folder.File("z.wav", MediaFolder.Wav());
        List("mix.m3u", "#EXTM3U\n#EXTINF:,whatever\nz.wav\na\\b.wav\nz.wav\nmissing.wav\n");
        var library = _folder.Library();

        var list = Assert.IsType<DidlContainer>((await TopAsync(library)).Single(o => o.Title == "mix"));

        Assert.Equal("object.container.playlistContainer", list.UpnpClass);
        var entries = await ChildrenAsync(library, list.Id);
        Assert.Equal(["z", "b", "z"], entries.Select(e => e.Title));
        Assert.Equal(3, entries.Select(e => e.Id).Distinct().Count());
    }

    [Fact]
    public async Task A_path_that_is_not_shared_is_left_out()
    {
        _folder.File("a.wav", MediaFolder.Wav());
        Directory.CreateDirectory(_folder.Outside);
        var secret = Path.Combine(_folder.Outside, "secret.wav");
        File.WriteAllBytes(secret, MediaFolder.Wav());
        List("bad.m3u", $"{secret}\n../outside/secret.wav\n\\\\server\\share\\x.wav\nfile://server/share/x.wav\nftp://x/y.mp3\n");

        var top = await TopAsync(_folder.Library());

        Assert.Equal(["a"], top.Select(o => o.Title));
    }

    [Fact]
    public async Task Stations_and_channels_are_published_as_they_are()
    {
        List("radio/tv.m3u8", "#EXTM3U x-tvg-url=\"a, b\"\n#EXTINF:-1 group-title=\"x, y\",Das Erste\n"
            + "https://example.org/live/master.m3u8\n#EXTINF:-1,Rock, the station\nhttps://example.org/mp3-192/direkt/\n");
        var library = _folder.Library();

        var folder = Assert.Single(await TopAsync(library));
        var list = Assert.Single(await ChildrenAsync(library, folder.Id));
        var entries = (await ChildrenAsync(library, list.Id)).Cast<DidlItem>().ToList();

        Assert.Equal(["Das Erste", "Rock, the station"], entries.Select(e => e.Title));
        Assert.Equal("object.item.videoItem.videoBroadcast", entries[0].UpnpClass);
        Assert.Equal("application/vnd.apple.mpegurl", entries[0].Resources[0].ProtocolInfo.ContentFormat);
        Assert.Equal("object.item.audioItem.audioBroadcast", entries[1].UpnpClass);
        Assert.Equal("https://example.org/mp3-192/direkt/", entries[1].Resources[0].Uri.AbsoluteUri);
    }

    [Fact]
    public async Task A_channel_keeps_its_logo_from_the_web_only()
    {
        List("tv.m3u", "#EXTM3U\n#EXTINF:-1 tvg-logo=\"https://example.org/a,b.png\",One\nhttp://example.org/1\n"
            + "http://example.org/2\n#EXTINF:-1 tvg-logo=\"javascript:alert(1)\",Three\nhttp://example.org/3\n"
            + "#EXTINF:-1 tvg-logo=\"file:///c:/secret.png\",Four\nhttp://example.org/4\n"
            + "#EXTINF:-1 tvg-logo=\"logos/five.png\",Five\nhttp://example.org/5\n");
        var library = _folder.Library();

        var list = Assert.Single(await TopAsync(library));
        var entries = (await ChildrenAsync(library, list.Id)).Cast<DidlItem>().ToList();

        Assert.Equal("One", entries[0].Title);
        Assert.Equal("https://example.org/a,b.png", entries[0].AlbumArtUri?.AbsoluteUri);
        Assert.All(entries.Skip(1), e => Assert.Null(e.AlbumArtUri));
        Assert.Equal(5, entries.Count);
    }

    [Fact]
    public async Task An_edited_playlist_changes_the_library()
    {
        _folder.File("a.wav", MediaFolder.Wav());
        List("l.m3u", "a.wav\n");
        var library = _folder.Library();
        await library.ScanAsync(Ct);
        var before = library.SystemUpdateId;

        List("l.m3u", "a.wav\na.wav\n");
        await library.ScanAsync(Ct);

        Assert.NotEqual(before, library.SystemUpdateId);
    }

    [Fact]
    public async Task A_logo_added_to_a_station_changes_the_library()
    {
        List("l.m3u", "#EXTINF:-1,One\nhttp://example.org/1\n");
        var library = _folder.Library();
        await library.ScanAsync(Ct);
        var before = library.SystemUpdateId;

        List("l.m3u", "#EXTINF:-1 tvg-logo=\"https://example.org/1.png\",One\nhttp://example.org/1\n");
        await library.ScanAsync(Ct);

        Assert.NotEqual(before, library.SystemUpdateId);
    }

    [Fact]
    public async Task A_name_in_the_dos_code_page_is_found()
    {
        _folder.File("Amhr\u00E1n.wav", MediaFolder.Wav());
        _folder.File("old.m3u", [.. "Amhr"u8, 0xA0, .. "n.wav"u8]);
        var library = _folder.Library();

        var list = (await TopAsync(library)).Single(o => o.Title == "old");

        Assert.Single(await ChildrenAsync(library, list.Id));
    }

    [Fact]
    public void Pls_and_manifests()
    {
        var entries = Playlists.Parse("[playlist]\nFile2=b.mp3\nFile1=http://x/y\nTitle1=One\nNumberOfEntries=2\n", pls: true);

        Assert.Equal([new("http://x/y", "One"), new("b.mp3", null)], entries);
        Assert.Empty(Playlists.Parse("#EXTM3U\n#EXT-X-TARGETDURATION:4\n#EXTINF:4,\ns1.ts\n", pls: false));
    }
}
