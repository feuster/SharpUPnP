using System.Text.Json;
using Upnp.WebServer;
using Xunit;

namespace Upnp.Server.Tests;

internal sealed class NoPages : IWebContentProvider
{
    public ValueTask<WebContent?> GetAsync(string path, IReadOnlyDictionary<string, string> query,
        CancellationToken ct) => ValueTask.FromResult<WebContent?>(null);
}

public class WebLibraryTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    [Fact]
    public async Task A_folder_is_listed_with_its_path_and_links()
    {
        using var folder = new MediaFolder();
        folder.Song("music/a.wav", "<script>", "Artist", "Album", 1);
        var library = new FolderLibrary(new() { Folders = { folder.Root } });
        await library.ScanAsync(Ct);
        var web = new WebLibrary(library, new NoPages());

        var root = await Browse(web, "folders");
        var music = root.GetProperty("items")[0];
        while (music.TryGetProperty("folder", out _))
        {
            root = await Browse(web, music.GetProperty("id").GetString()!);
            music = root.GetProperty("items")[0];
        }

        Assert.Equal("<script>", music.GetProperty("title").GetString());
        Assert.StartsWith("media/", music.GetProperty("url").GetString());
        Assert.Equal("audio/wav", music.GetProperty("mime").GetString());
        Assert.Equal("0", root.GetProperty("path")[0].GetProperty("id").GetString());
        Assert.Equal(1, root.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task Unknown_ids_and_items_are_not_listed()
    {
        var web = new WebLibrary(new FolderLibrary(new()), new NoPages());

        Assert.Null(await web.GetAsync("api/browse", new Dictionary<string, string> { ["id"] = "nope" }, Ct));
        Assert.NotNull(await web.GetAsync("api/browse", new Dictionary<string, string>(), Ct));
    }

    [Fact]
    public async Task Titles_are_searched_in_every_folder()
    {
        using var folder = new MediaFolder();
        folder.Song("music/a.wav", "Night \"Song\" \\ one", "Artist", "Album", 1);
        folder.Song("other/b.wav", "Daylight", "Artist", "Album", 2);
        var library = new FolderLibrary(new() { Folders = { folder.Root } });
        await library.ScanAsync(Ct);
        var web = new WebLibrary(library, new NoPages());

        async Task<string[]> Find(string text)
        {
            var content = await web.GetAsync("api/search", new Dictionary<string, string> { ["q"] = text }, Ct);
            return [.. JsonDocument.Parse(content!.Body).RootElement.GetProperty("items").EnumerateArray()
                .Select(i => i.GetProperty("title").GetString()!)];
        }

        Assert.Equal(["Night \"Song\" \\ one"], await Find("night \"song\" \\"));
        Assert.Empty(await Find("nothing"));
        Assert.Empty(await Find("  "));
    }

    [Theory]
    [InlineData("image/JPG", "image/jpeg")]
    [InlineData("image/png", "image/png")]
    [InlineData("image/svg+xml", null)]
    [InlineData("text/html", null)]
    public void Only_pixel_pictures_pass_as_cover(string named, string? served) =>
        Assert.Equal(served, MediaMetadata.RasterType(named));

    private static async Task<JsonElement> Browse(WebLibrary web, string id)
    {
        var content = await web.GetAsync("api/browse", new Dictionary<string, string> { ["id"] = id }, Ct);
        return JsonDocument.Parse(content!.Body).RootElement;
    }
}
