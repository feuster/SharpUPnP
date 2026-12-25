using System.Net;
using System.Net.Http.Headers;
using Upnp.App.MediaPlayer.Services;
using Upnp.Client;
using Xunit;

namespace Upnp.App.MediaPlayer.Tests;

public sealed class LocalMediaTests : IDisposable
{
    private readonly DirectoryInfo _folder = Directory.CreateTempSubdirectory("player-local-");

    public void Dispose() => _folder.Delete(recursive: true);

    private string File(string name, string content = "ID3 sound")
    {
        var path = Path.Combine(_folder.FullName, name);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllText(path, content);
        return path;
    }

    [Fact]
    public void A_folder_gives_its_media_by_name_and_pictures_only_without_other_media()
    {
        File("b.mp3");
        File("a.m3u8");
        File(Path.Combine("sub", "a.flac"));
        var picture = File("cover.jpg");
        File("notes.txt");

        Assert.Equal(["b.mp3", "a.flac"], LocalMedia.Find([_folder.FullName]).Select(Path.GetFileName));
        Assert.Equal([picture], LocalMedia.Find([picture]));
        Assert.Empty(LocalMedia.Find([File("notes.txt"), Path.Combine(_folder.FullName, "gone.bin")]));
    }

    [Fact]
    public async Task Chosen_files_play_as_a_queue_over_loopback_without_their_path()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var control = new MediaRendererControl(new NullPlaybackBackend());
        await using var local = new LocalMedia();
        var first = File("Erstes Lied.mp3", "ID3 0123456789");

        Assert.Equal("", await local.PlayAsync([first, File("zwei.mp3")], control));

        var state = control.State;
        Assert.Equal(TransportState.Playing, state.Transport);
        Assert.Equal(2, state.Tracks);
        Assert.Equal("Erstes Lied", state.Metadata!.Title);
        var uri = state.Uri!;
        Assert.True(uri.IsLoopback);
        // What a controller is told names no folder of this computer.
        Assert.DoesNotContain(_folder.Name, uri.AbsoluteUri + state.MetadataXml);

        using var client = new HttpClient();
        using var request = new HttpRequestMessage(HttpMethod.Get, uri);
        request.Headers.Range = new RangeHeaderValue(4, null);
        using var part = await client.SendAsync(request, ct);
        Assert.Equal(HttpStatusCode.PartialContent, part.StatusCode);
        Assert.Equal("0123456789", await part.Content.ReadAsStringAsync(ct));
        Assert.Equal("audio/mpeg", part.Content.Headers.ContentType?.MediaType);

        foreach (var wrong in new[] { "99", "-1", "zwei.mp3" })
        {
            using var answer = await client.GetAsync(new Uri(uri, wrong), ct);
            Assert.Equal(HttpStatusCode.NotFound, answer.StatusCode);
        }
        using var noToken = await client.GetAsync(new Uri(uri, "/0"), ct);
        Assert.Equal(HttpStatusCode.NotFound, noToken.StatusCode);
    }

    [Fact]
    public async Task Without_media_it_says_so()
    {
        await using var control = new MediaRendererControl(new NullPlaybackBackend());
        await using var local = new LocalMedia();

        Assert.NotEqual("", await local.PlayAsync([File("notes.txt")], control));
        Assert.Equal(TransportState.NoMediaPresent, control.State.Transport);
    }
}
