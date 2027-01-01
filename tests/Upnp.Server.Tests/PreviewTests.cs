using System.Net;
using System.Text.Json;
using Microsoft.Extensions.Logging.Abstractions;
using Upnp.Core;
using Upnp.WebServer;
using Xunit;

namespace Upnp.Server.Tests;

public class PreviewTests
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly byte[] Picture = [0xFF, 0xD8, 1, 2, 3];

    private static FolderLibrary Library(MediaFolder folder, bool save = true) =>
        new(new() { Folders = { folder.Root }, PreviewFolder = Previews(folder), SavePreviews = save });

    private static string Previews(MediaFolder folder) => Path.Combine(folder.Outside, "previews");

    private static void Keep(PreviewStore store, string file) => store.Save(store.PathFor(file)!, Picture);

    [Fact]
    public void A_saved_preview_is_found_until_its_file_changes()
    {
        using var folder = new MediaFolder();
        var file = folder.File("a/clip.mp4", [1]);
        var store = Library(folder).Previews;

        Keep(store, file);
        Assert.Equal(Picture, store.Find(store.PathFor(file)!));
        Assert.Equal((Picture.Length, 1), store.Total());

        File.WriteAllBytes(file, [1, 2]);
        Assert.Null(store.Find(store.PathFor(file)!));
    }

    [Fact]
    public void Nothing_is_saved_while_the_setting_is_off()
    {
        using var folder = new MediaFolder();
        var file = folder.File("clip.mp4", [1]);
        var store = Library(folder, save: false).Previews;

        Keep(store, file);

        Assert.False(Directory.Exists(Previews(folder)));
    }

    [Fact]
    public void A_folder_that_cannot_be_written_is_not_an_error()
    {
        using var folder = new MediaFolder();
        var file = folder.File("clip.mp4", [1]);
        // A file where the folder would be: nothing can be created, on any system.
        Directory.CreateDirectory(folder.Outside);
        File.WriteAllBytes(Previews(folder), []);
        var store = Library(folder).Previews;

        Keep(store, file);

        Assert.True(store.Failed);
        Assert.Null(store.Find(store.PathFor(file)!));
    }

    [Fact]
    public void A_full_drive_leaves_no_half_file_and_is_tried_again_later()
    {
        using var folder = new MediaFolder();
        var file = folder.File("clip.mp4", [1]);
        var time = new Clock();
        var store = new PreviewStore(Previews(folder), [folder.Root], true, NullLogger.Instance, time);
        var tries = 0;
        store.Write = (path, data) =>
        {
            tries++;
            File.WriteAllBytes(path, data.AsSpan(0, 1).ToArray());
            throw new IOException("There is not enough space on the disk.");
        };

        Keep(store, file);
        Keep(store, file);

        Assert.Equal(1, tries);
        Assert.True(store.Failed);
        Assert.Empty(Directory.GetFiles(Previews(folder), "*", SearchOption.AllDirectories));

        time.Now += TimeSpan.FromMinutes(6);
        store.Write = File.WriteAllBytes;
        Keep(store, file);

        Assert.False(store.Failed);
        Assert.Equal(1, store.Total().Count);
    }

    [Fact]
    public async Task A_full_scan_removes_previews_without_a_file_and_nothing_else()
    {
        using var folder = new MediaFolder();
        var kept = folder.File("keep.mp4", [1]);
        var gone = folder.File("gone.mp4", [2]);
        var library = Library(folder);
        await library.ScanAsync(Ct);
        Keep(library.Previews, kept);
        Keep(library.Previews, gone);
        var foreign = Path.Combine(Path.GetDirectoryName(library.Previews.PathFor(kept))!, "holiday.jpg");
        File.WriteAllBytes(foreign, Picture);

        File.Delete(gone);
        await library.ScanAsync(Ct);

        Assert.NotNull(library.Previews.Find(library.Previews.PathFor(kept)!));
        Assert.True(File.Exists(foreign));
        Assert.Equal(1, library.Previews.Total().Count);
    }

    [Fact]
    public void The_media_folders_stay_as_they_are()
    {
        using var folder = new MediaFolder();
        var file = folder.File("a/clip.mp4", [1]);
        var before = Directory.GetFileSystemEntries(folder.Root, "*", SearchOption.AllDirectories);

        Keep(Library(folder).Previews, file);

        Assert.Equal(before, Directory.GetFileSystemEntries(folder.Root, "*", SearchOption.AllDirectories));
    }

    [Fact]
    public async Task A_media_folder_that_is_away_keeps_its_previews_and_one_that_was_dropped_loses_them()
    {
        using var folder = new MediaFolder();
        var away = Path.Combine(folder.Outside, "drive");
        Directory.CreateDirectory(away);
        File.WriteAllBytes(Path.Combine(away, "b.mp4"), [2]);
        var both = new FolderLibrary(new()
        {
            Folders = { folder.Root, away }, PreviewFolder = Previews(folder), SavePreviews = true,
        });
        Keep(both.Previews, folder.File("a.mp4", [1]));
        Keep(both.Previews, Path.Combine(away, "b.mp4"));
        Directory.Delete(away, recursive: true);

        await both.ScanAsync(Ct);
        Assert.Equal(2, both.Previews.Total().Count);

        var one = Library(folder);
        await one.ScanAsync(Ct);
        Assert.Equal(1, one.Previews.Total().Count);
    }

    [Fact]
    public async Task The_folder_cover_counts_before_the_embedded_picture()
    {
        using var folder = new MediaFolder();
        var file = folder.File("album/a.wav", MediaFolder.Wav());
        var track = new ATL.Track(file);
        track.EmbeddedPictures.Add(ATL.PictureInfo.fromBinaryData(MediaFolder.Png()));
        Assert.True(track.Save());
        byte[] cover = [0xFF, 0xD8, 9];
        folder.File("album/cover.jpg", cover);
        var library = Library(folder);
        await library.ScanAsync(Ct);
        var web = new WebLibrary(library, new NoPages());

        var found = await web.GetAsync("api/search", new Dictionary<string, string> { ["q"] = "a" }, Ct);
        var art = JsonDocument.Parse(found!.Body).RootElement.GetProperty("items").EnumerateArray()
            .First(i => i.TryGetProperty("art", out _)).GetProperty("art").GetString()!;
        var picture = await library.OpenArtAsync(art["art/".Length..], Ct);

        await using var content = picture!.Content;
        var served = new MemoryStream();
        await content.CopyToAsync(served, Ct);
        Assert.Equal(cover, served.ToArray());
    }

    [Fact]
    public async Task Only_this_computer_or_a_login_deletes_all_previews()
    {
        using var folder = new MediaFolder();
        var file = folder.File("clip.mp4", [1]);
        var library = Library(folder);
        Keep(library.Previews, file);
        var web = new WebLibrary(library, new NoPages());
        Task<WebReply?> Delete(IPAddress source) => web.HandleAsync(new("DELETE", "api/previews",
            new Dictionary<string, string>(), source, null, null, _ => Stream.Null), Ct).AsTask();

        Assert.Equal(401, (await Delete(IPAddress.Parse("203.0.113.7")))!.Status);
        Assert.Equal(1, library.Previews.Total().Count);

        var told = await web.GetAsync("api/previews", new Dictionary<string, string>(), Ct);
        Assert.Equal(1, JsonDocument.Parse(told!.Body).RootElement.GetProperty("count").GetInt32());
        // This library has no ffmpeg: the page offers nothing that needs one.
        Assert.False(JsonDocument.Parse(told.Body).RootElement.GetProperty("converts").GetBoolean());

        Assert.Equal(204, (await Delete(IPAddress.Loopback))!.Status);
        Assert.Empty(Directory.GetFileSystemEntries(Previews(folder)));
    }

    [Fact]
    public async Task Missing_previews_need_saving_and_ffmpeg_and_the_right_to_ask()
    {
        using var folder = new MediaFolder();
        var web = new WebLibrary(Library(folder), new NoPages());
        Task<WebReply?> Make(IPAddress source) => web.HandleAsync(new("POST", "api/previews",
            new Dictionary<string, string>(), source, null, null, _ => Stream.Null), Ct).AsTask();

        Assert.Equal(401, (await Make(IPAddress.Parse("203.0.113.7")))!.Status);
        Assert.Equal(409, (await Make(IPAddress.Loopback))!.Status);

        Task<WebReply?> Halt(IPAddress source) => web.HandleAsync(new("DELETE", "api/previews/run",
            new Dictionary<string, string>(), source, null, null, _ => Stream.Null), Ct).AsTask();
        Assert.Equal(401, (await Halt(IPAddress.Parse("203.0.113.7")))!.Status);
        Assert.Equal(204, (await Halt(IPAddress.Loopback))!.Status);
    }

    [Fact]
    public async Task Missing_previews_are_made_when_ffmpeg_is_installed()
    {
        var converter = FFmpegConverter.TryFind(null, out _);
        Assert.SkipWhen(converter is null, "No ffmpeg with libx264.");
        using var folder = new MediaFolder();
        var there = folder.File("there.png", MediaFolder.Png());
        var missing = folder.File("missing.png", MediaFolder.Png());
        folder.File("broken.mp4", [1]);
        var library = Library(folder);
        await library.ScanAsync(Ct);
        Keep(library.Previews, there);
        var web = new WebLibrary(library, new NoPages(), converter);

        var reply = await web.HandleAsync(new("POST", "api/previews", new Dictionary<string, string>(),
            IPAddress.Loopback, null, null, _ => Stream.Null), Ct);
        await web.Made;

        Assert.Equal(202, reply!.Status);
        Assert.NotNull(library.Previews.Find(library.Previews.PathFor(missing)!));
        Assert.Equal(Picture, library.Previews.Find(library.Previews.PathFor(there)!));
        Assert.Equal(2, library.Previews.Total().Count);
    }

    [Fact]
    public async Task The_chapter_bars_pictures_are_never_saved_when_ffmpeg_is_installed()
    {
        var converter = FFmpegConverter.TryFind(null, out _);
        Assert.SkipWhen(converter is null, "No ffmpeg with libx264.");
        using var folder = new MediaFolder();
        var film = Path.Combine(folder.Root, "film.mkv");
        var chapters = folder.File("chapters.txt", System.Text.Encoding.ASCII.GetBytes(";FFMETADATA1\n"
            + "[CHAPTER]\nTIMEBASE=1/1\nSTART=0\nEND=5\ntitle=One\n[CHAPTER]\nTIMEBASE=1/1\nSTART=5\nEND=10\n"));
        var start = new System.Diagnostics.ProcessStartInfo(converter!.Path);
        foreach (var argument in new[] { "-v", "error", "-f", "lavfi", "-i", "testsrc2=size=320x240:duration=10",
            "-i", chapters, "-map_chapters", "1", "-g", "25", "-c:v", "libx264", film })
            start.ArgumentList.Add(argument);
        using (var ffmpeg = System.Diagnostics.Process.Start(start)!) await ffmpeg.WaitForExitAsync(Ct);
        var library = Library(folder);
        await library.ScanAsync(Ct);
        var web = new WebLibrary(library, new NoPages(), converter);
        async Task<WebContent?> Get(string path, params (string Key, string Value)[] query) =>
            await web.GetAsync(path, query.ToDictionary(q => q.Key, q => q.Value), Ct);
        var found = await Get("api/search", ("q", "film"));
        var id = JsonDocument.Parse(found!.Body).RootElement.GetProperty("items")[0].GetProperty("id").GetString()!;

        var info = await Get("api/info", ("id", id));
        var early = await Get("api/thumb", ("id", id), ("at", "2"));
        var past = await Get("api/thumb", ("id", id), ("at", "999999"));

        var named = JsonDocument.Parse(info!.Body).RootElement.GetProperty("chapters");
        Assert.Equal(("One", 5), (named[0].GetProperty("title").GetString(), named[1].GetProperty("start").GetInt32()));
        Assert.Equal([0xFF, 0xD8], early!.Body.Span[..2].ToArray());
        Assert.Equal([0xFF, 0xD8], past!.Body.Span[..2].ToArray());
        Assert.False(Directory.Exists(Previews(folder)));
    }

    [Fact]
    public async Task A_login_deletes_from_anywhere()
    {
        using var folder = new MediaFolder();
        var library = Library(folder);
        Keep(library.Previews, folder.File("clip.mp4", [1]));
        var files = new WebFiles(library, new([folder.Root], library.Refresh, NullLogger.Instance),
            new("me", PasswordHash.Create("secret"), NullLogger.Instance));
        var web = new WebLibrary(library, new NoPages(), files: files);
        var elsewhere = IPAddress.Parse("203.0.113.7");
        var body = """{"user":"me","password":"secret"}"""u8.ToArray();
        var login = await web.HandleAsync(new("PUT", "api/login", new Dictionary<string, string>(), elsewhere, null,
            body.Length, _ => new MemoryStream(body)), Ct);
        var token = JsonDocument.Parse(login!.Body).RootElement.GetProperty("token").GetString();

        var reply = await web.HandleAsync(new("DELETE", "api/previews", new Dictionary<string, string>(), elsewhere,
            token, null, _ => Stream.Null), Ct);

        Assert.Equal(204, reply!.Status);
        Assert.Equal(0, library.Previews.Total().Count);
    }

    [Fact]
    public async Task Saving_a_preview_starts_no_scan()
    {
        using var folder = new MediaFolder();
        var file = folder.File("clip.mp4", [1]);
        var options = new FolderLibraryOptions
        {
            RescanInterval = TimeSpan.FromHours(1), Debounce = TimeSpan.FromMilliseconds(100), SavePreviews = true,
            // Inside a media folder, as when that holds the server's data.
            PreviewFolder = Path.Combine(folder.Root, "data", "previews"),
        };
        options.Folders.Add(folder.Root);
        // There before, as the data folder of a server is.
        Directory.CreateDirectory(options.PreviewFolder!);
        var library = new FolderLibrary(options);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var run = library.RunAsync(stop.Token);
        for (var i = 0; i < 100 && library.Scans == 0; i++) await Task.Delay(50, Ct);
        await Task.Delay(500, Ct);
        var scans = library.Scans;

        Keep(library.Previews, file);
        await Task.Delay(800, Ct);

        Assert.Equal(scans, library.Scans);
        await stop.CancelAsync();
        await run;
    }

    [Fact]
    public async Task A_scan_that_has_not_ended_removes_nothing()
    {
        using var folder = new MediaFolder();
        folder.File("a.mkv", [0x1A, 0x45, 0xDF, 0xA3]);
        var orphan = Path.Combine(Previews(folder), new string('B', 32), $"{new string('A', 32)}-1-1.jpg");
        Directory.CreateDirectory(Path.GetDirectoryName(orphan)!);
        File.WriteAllBytes(orphan, Picture);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var library = new FolderLibrary(new()
        {
            Folders = { folder.Root }, InterimInterval = TimeSpan.Zero, SavePreviews = true,
            PreviewFolder = Previews(folder),
        });
        // The interim result is shown, then the scan is ended.
        library.Changed += (_, _) => stop.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => library.ScanAsync(stop.Token));

        Assert.True(File.Exists(orphan));
    }

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset Now = DateTimeOffset.UnixEpoch;

        public override DateTimeOffset GetUtcNow() => Now;
    }
}
