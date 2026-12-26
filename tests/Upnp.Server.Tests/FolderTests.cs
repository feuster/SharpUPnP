using System.Diagnostics;
using Upnp.Core;
using Xunit;

namespace Upnp.Server.Tests;

/// <summary>A temporary media folder with generated files.</summary>
internal sealed class MediaFolder : IDisposable
{
    private readonly string _temp = Directory.CreateTempSubdirectory("media").FullName;

    public MediaFolder() => Directory.CreateDirectory(Root);

    public string Root => Path.Combine(_temp, "root");
    public string Outside => Path.Combine(_temp, "outside");

    public string File(string relative, byte[] content)
    {
        var path = Path.Combine(Root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        System.IO.File.WriteAllBytes(path, content);
        return path;
    }

    /// <summary>One second of silence.</summary>
    public static byte[] Wav()
    {
        var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write("RIFF"u8);
        writer.Write(36 + 8000);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(8000);
        writer.Write(8000);
        writer.Write((short)1);
        writer.Write((short)8);
        writer.Write("data"u8);
        writer.Write(8000);
        writer.Write(new byte[8000]);
        return bytes.ToArray();
    }

    public static byte[] Png() => Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mNk+M9QDwADhgGAWjR9awAAAABJRU5ErkJggg==");

    public void Song(string relative, string title, string artist, string album, int number)
    {
        var track = new ATL.Track(File(relative, Wav()))
        {
            Title = title, Artist = artist, Album = album, TrackNumber = number,
        };
        Assert.True(track.Save());
    }

    public FolderLibrary Library() => new(new() { Folders = { Root } });

    public void Dispose()
    {
        // A junction has to go first, on its own.
        foreach (var link in new DirectoryInfo(Root).GetDirectories().Where(d => d.LinkTarget is not null))
            link.Delete();
        Directory.Delete(_temp, true);
    }
}

public sealed class FolderTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly MediaFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    [Fact]
    public async Task Albums_of_one_title_are_told_apart_by_album_artist()
    {
        foreach (var (file, albumArtist) in new[] { ("a.wav", "One"), ("b.wav", "Two"), ("c.wav", "Two") })
        {
            _folder.Song(file, file, "Somebody", "Greatest Hits", 1);
            var track = new ATL.Track(Path.Combine(_folder.Root, file)) { AlbumArtist = albumArtist };
            Assert.True(track.Save());
        }
        var library = await Scan(_folder.Library());
        var albums = await Children(library, "Albums");
        Assert.Equal([1, 2], albums.Cast<DidlContainer>().Select(a => a.ChildCount!.Value).Order());
    }

    [Fact]
    public async Task A_wrong_extension_does_not_decide_the_type_also_from_the_cache()
    {
        _folder.File("sound.jpg", MediaFolder.Wav());
        _folder.File("picture.mp3", MediaFolder.Png());
        var cache = Path.Combine(_folder.Outside, "cache.json");
        for (var start = 0; start < 2; start++)
        {
            var library = await Scan(new(new() { Folders = { _folder.Root }, CacheFile = cache }));
            var items = (await All(library)).DistinctBy(i => i.Title).ToDictionary(i => i.Title);
            Assert.Equal("audio/wav", items["sound"].Resources[0].ProtocolInfo.ContentFormat);
            Assert.Equal("object.item.audioItem.musicTrack", items["sound"].UpnpClass);
            Assert.Equal("image/png", items["picture"].Resources[0].ProtocolInfo.ContentFormat);
            Assert.Equal("object.item.imageItem.photo", items["picture"].UpnpClass);
        }
    }

    // Windows allows half a surrogate pair in a name; UTF-8 would make them all alike.
    [Fact]
    public void Names_that_differ_in_broken_characters_only_get_ids_of_their_own()
    {
        Assert.NotEqual(FolderScanner.Hash("a\ud800"), FolderScanner.Hash("a\ud801"));
        Assert.Equal("ca978112ca1bbdcafac231b39a23dc4d", FolderScanner.Hash("a"));
    }

    private static async Task<FolderLibrary> Scan(FolderLibrary library)
    {
        await library.ScanAsync(Ct);
        return library;
    }

    private static async Task<IReadOnlyList<DidlObject>> Children(FolderLibrary library, params string[] path)
    {
        var id = "0";
        foreach (var title in path)
            id = (await library.GetChildrenAsync(id, 0, 500, [], Ct)).Objects.Single(o => o.Title == title).Id;
        return (await library.GetChildrenAsync(id, 0, 500, [], Ct)).Objects;
    }

    private static async Task<List<DidlItem>> All(FolderLibrary library, string criteria = "*") =>
        [.. (await library.SearchAsync("0", SearchCriteria.Parse(criteria), 0, 500, [], Ct)).Objects.OfType<DidlItem>()];

    private static async Task<byte[]?> Read(Upnp.WebServer.MediaResource? resource)
    {
        if (resource is null) return null;
        await using var content = resource.Content;
        var copy = new MemoryStream();
        await content.CopyToAsync(copy, Ct);
        return copy.ToArray();
    }

    private static string Id(Uri uri) => uri.OriginalString[(uri.OriginalString.IndexOf('/') + 1)..];

    [Fact]
    public async Task Folders_artists_and_albums()
    {
        _folder.Song("music/b.wav", "Second", "Band", "Record", 2);
        _folder.Song("music/a.wav", "First", "Band", "Record", 1);
        _folder.File("pictures/p.png", MediaFolder.Png());
        _folder.File("notes.txt", [1]);
        Directory.CreateDirectory(Path.Combine(_folder.Root, "empty"));
        var library = await Scan(_folder.Library());

        Assert.Equal(["Folders", "Artists", "Albums"], (await Children(library)).Select(o => o.Title));
        Assert.Equal(["music", "pictures"], (await Children(library, "Folders", "root")).Select(o => o.Title));
        Assert.Equal(["First", "Second"], (await Children(library, "Artists", "Band")).Select(o => o.Title));
        Assert.Equal(["First", "Second"], (await Children(library, "Albums", "Record")).Select(o => o.Title));

        var song = Assert.IsType<DidlItem>((await Children(library, "Folders", "root", "music"))[0]);
        Assert.Equal(("First", "Band", "Record", 1), (song.Title, song.Artist, song.Album, song.OriginalTrackNumber));
        var resource = Assert.Single(song.Resources);
        Assert.Equal("audio/wav", resource.ProtocolInfo.ContentFormat);
        Assert.Contains("DLNA.ORG_OP=01", resource.ProtocolInfo.AdditionalInfo);
        Assert.Equal(1, resource.Duration!.Value.TotalSeconds, 1);
        Assert.StartsWith("media/", resource.Uri.OriginalString);
        Assert.Equal(resource.Size, (await Read(await library.OpenMediaAsync(Id(resource.Uri), Ct)))!.Length);

        var picture = Assert.IsType<DidlItem>(Assert.Single(await Children(library, "Folders", "root", "pictures")));
        Assert.Equal(("p", "1x1"), (picture.Title, picture.Resources[0].Resolution));

        // Each file is found once, whatever view lists it, and every object can be asked for by id.
        Assert.Equal(3, (await All(library)).Count);
        foreach (var item in await Children(library, "Artists", "Band"))
            Assert.Equal(item.ParentId, (await library.GetAsync(item.Id, Ct))!.ParentId);
    }

    [Fact]
    public async Task A_media_folder_without_media_is_shown_so_that_files_can_be_put_into_it()
    {
        var library = await Scan(_folder.Library());
        Assert.Equal(["root"], (await Children(library, "Folders")).Select(o => o.Title));
        Assert.Empty(await Children(library, "Folders", "root"));

        // Also after the last file went through the server.
        var song = _folder.File("a.wav", MediaFolder.Wav());
        library.Refresh(_folder.Root);
        File.Delete(song);
        library.Refresh(_folder.Root);
        Assert.Equal(["root"], (await Children(library, "Folders")).Select(o => o.Title));
    }

    [Fact]
    public void Of_a_png_only_the_size_at_its_start_is_read()
    {
        // The header and nothing else: the rest of a large picture is never looked at.
        byte[] head = [.. MediaFolder.Png()[..16], 0, 0, 2, 128, 0, 0, 1, 224];
        var metadata = MediaMetadata.Read(new MemoryStream(head), MediaKind.Image, "image/png");
        Assert.Equal(("640x480", false), (metadata.Resolution, metadata.Failed));
        Assert.Equal(new MediaMetadata(), MediaMetadata.Read(new MemoryStream(head[..20]), MediaKind.Image, "image/png"));
    }

    [Fact]
    public async Task Sort_and_page()
    {
        _folder.Song("a.wav", "A", "x", "y", 2);
        _folder.Song("b.wav", "B", "x", "y", 1);
        var library = await Scan(_folder.Library());
        var page = await library.SearchAsync("0", SearchCriteria.Parse("upnp:class derivedfrom \"object.item\""),
            0, 1, [new("dc:title", true)], Ct);
        Assert.Equal(("B", 2), (Assert.Single(page.Objects).Title, page.TotalMatches));
    }

    [Fact]
    public async Task Ids_are_the_same_after_a_restart()
    {
        _folder.Song("m/a.wav", "A", "x", "y", 1);
        var first = await All(await Scan(_folder.Library()));
        var second = await All(await Scan(_folder.Library()));
        Assert.Equal((first[0].Id, first[0].Resources[0].Uri), (second[0].Id, second[0].Resources[0].Uri));
    }

    [Fact]
    public async Task Broken_file_keeps_name_size_and_type()
    {
        _folder.File("broken.mp3", [1, 2, 3]);
        _folder.File("broken.mp4", [1, 2, 3]);
        _folder.File("empty.jpg", []);
        var items = await All(await Scan(_folder.Library()));
        Assert.Equal(["broken", "broken", "empty"], items.Select(i => i.Title).Order());
        Assert.All(items, i => Assert.NotNull(i.Resources[0].Size));
    }

    [Fact]
    public async Task Link_leading_outside_is_skipped_also_when_made_after_the_scan()
    {
        Directory.CreateDirectory(_folder.Outside);
        System.IO.File.WriteAllBytes(Path.Combine(_folder.Outside, "secret.wav"), MediaFolder.Wav());
        Link(Path.Combine(_folder.Root, "link"), _folder.Outside);
        _folder.File("later/secret.wav", MediaFolder.Wav());
        var library = await Scan(_folder.Library());

        var item = Assert.Single(await All(library));
        var later = Path.Combine(_folder.Root, "later");
        Directory.Delete(later, true);
        Link(later, _folder.Outside);
        Assert.Null(await library.OpenMediaAsync(Id(item.Resources[0].Uri), Ct));
    }

    private static void Link(string path, string target)
    {
        if (!OperatingSystem.IsWindows())
        {
            Directory.CreateSymbolicLink(path, target);
            return;
        }
        // A junction needs no special rights.
        using var mklink = Process.Start(new ProcessStartInfo("cmd", $"/c mklink /J \"{path}\" \"{target}\"")
        {
            RedirectStandardOutput = true,
        })!;
        mklink.WaitForExit();
        Assert.Equal(0, mklink.ExitCode);
    }

    [Fact]
    public async Task Deleted_and_unknown_files_open_as_null()
    {
        var path = _folder.File("a.wav", MediaFolder.Wav());
        var library = await Scan(_folder.Library());
        var uri = (await All(library))[0].Resources[0].Uri;
        System.IO.File.Delete(path);
        Assert.Null(await library.OpenMediaAsync(Id(uri), Ct));
        Assert.Null(await library.OpenMediaAsync("../a.wav", Ct));
        Assert.Null(await library.OpenArtAsync("nope", Ct));
    }

    [Fact]
    public async Task Open_file_can_still_be_deleted()
    {
        var path = _folder.File("a.wav", MediaFolder.Wav());
        var library = await Scan(_folder.Library());
        var resource = await library.OpenMediaAsync(Id((await All(library))[0].Resources[0].Uri), Ct);
        await using var content = resource!.Content;
        System.IO.File.Delete(path);
    }

    [Fact]
    public async Task Cover_art_is_found_embedded_or_beside_the_file()
    {
        _folder.File("a/x.wav", MediaFolder.Wav());
        _folder.File("a/Folder.jpg", [1, 2, 3]);
        _folder.Song("b/y.wav", "Y", "x", "y", 1);
        var track = new ATL.Track(Path.Combine(_folder.Root, "b", "y.wav"));
        track.EmbeddedPictures.Add(ATL.PictureInfo.fromBinaryData(MediaFolder.Png()));
        Assert.True(track.Save());
        var library = await Scan(_folder.Library());

        var audio = (await All(library, "upnp:class derivedfrom \"object.item.audioItem\"")).OrderBy(i => i.Title).ToList();
        Assert.Equal([1, 2, 3], await Read(await library.OpenArtAsync(Id(audio[0].AlbumArtUri!), Ct)));
        Assert.Equal(MediaFolder.Png(), await Read(await library.OpenArtAsync(Id(audio[1].AlbumArtUri!), Ct)));
    }

    [Theory]
    [InlineData(1)]
    [InlineData(3599)]
    [InlineData(5335)]
    [InlineData(7300)]
    public async Task Avi_has_duration_and_resolution(int seconds)
    {
        // Main header, then one video stream at 25 frames per second.
        var bytes = new MemoryStream();
        using var writer = new BinaryWriter(bytes);
        writer.Write("RIFF"u8);
        writer.Write(4 + 12 + 64 + 12 + 64);
        writer.Write("AVI LIST"u8);
        writer.Write(4 + 64 + 12 + 64);
        writer.Write("hdrlavih"u8);
        writer.Write(56);
        foreach (var value in (int[])[40000, 0, 0, 0, seconds * 25, 0, 1, 0, 320, 240, 0, 0, 0, 0]) writer.Write(value);
        writer.Write("LIST"u8);
        writer.Write(4 + 64);
        writer.Write("strlstrh"u8);
        writer.Write(56);
        writer.Write("vidsMJPG"u8);
        foreach (var value in (int[])[0, 0, 0, 1, 25, 0, seconds * 25, 0, 0, 0, 0, 0]) writer.Write(value);
        _folder.File("v.avi", bytes.ToArray());

        var resource = (await All(await Scan(_folder.Library())))[0].Resources[0];
        Assert.Equal((TimeSpan.FromSeconds(seconds), "320x240"), (resource.Duration, resource.Resolution));
    }

    [Fact]
    public async Task One_odd_timestamp_does_not_empty_the_library()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only NTFS stores a time .NET cannot show.");
        _folder.File("good.wav", MediaFolder.Wav());
        BreakTime(_folder.File("odd.wav", MediaFolder.Wav()));
        _folder.File("x/cover.jpg", [1]);
        _folder.File("x/song.wav", MediaFolder.Wav());
        BreakTime(Path.Combine(_folder.Root, "x", "cover.jpg"));
        var items = await All(await Scan(_folder.Library()));
        Assert.Equal(["good", "song"], items.Select(i => i.Title).Order());
    }

    [Fact]
    public async Task Stopping_does_not_wait_for_a_large_folder()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Only NTFS stores a time .NET cannot show.");
        // The first entry is logged, and the logger stops the scan; the folder has more entries.
        BreakTime(_folder.File("a.wav", MediaFolder.Wav()));
        _folder.File("b.wav", MediaFolder.Wav());
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var scanner = new FolderScanner([_folder.Root], new Stopper(stop));
        Assert.ThrowsAny<OperationCanceledException>(() => scanner.Scan(new(), stop.Token));
        await Task.CompletedTask;
    }

    private sealed class Stopper(CancellationTokenSource stop) : Microsoft.Extensions.Logging.ILogger
    {
        public IDisposable? BeginScope<TState>(TState state) where TState : notnull => null;
        public bool IsEnabled(Microsoft.Extensions.Logging.LogLevel logLevel) => true;
        public void Log<TState>(Microsoft.Extensions.Logging.LogLevel logLevel,
            Microsoft.Extensions.Logging.EventId eventId, TState state, Exception? exception,
            Func<TState, Exception?, string> formatter) => stop.Cancel();
    }

    [System.Runtime.InteropServices.DllImport("kernel32")]
    private static extern bool SetFileTime(Microsoft.Win32.SafeHandles.SafeFileHandle file, IntPtr created,
        IntPtr read, ref long written);

    private static void BreakTime(string path)
    {
        using var file = System.IO.File.Open(path, FileMode.Open, FileAccess.ReadWrite);
        var written = long.MaxValue - 1;
        Assert.True(SetFileTime(file.SafeFileHandle, 0, 0, ref written));
    }

    [Fact]
    public async Task A_file_being_written_keeps_its_tags()
    {
        _folder.Song("s.wav", "Real Title", "x", "y", 1);
        var library = _folder.Library();
        using (new FileStream(Path.Combine(_folder.Root, "s.wav"), FileMode.Open, FileAccess.Write,
            FileShare.ReadWrite | FileShare.Delete))
            await library.ScanAsync(Ct);
        Assert.Equal("Real Title", (await All(library))[0].Title);
    }

    [Fact]
    public async Task A_file_locked_during_a_scan_gets_its_tags_later()
    {
        Assert.SkipUnless(OperatingSystem.IsWindows(), "Linux has no such locks.");
        _folder.Song("s.wav", "Real Title", "x", "y", 1);
        var library = _folder.Library();
        using (new FileStream(Path.Combine(_folder.Root, "s.wav"), FileMode.Open, FileAccess.Read, FileShare.None))
            await library.ScanAsync(Ct);
        await library.ScanAsync(Ct);
        Assert.Equal("Real Title", (await All(library))[0].Title);
    }

    [Fact]
    public void A_format_without_a_reader_is_not_read_again()
    {
        var path = _folder.File("a.mkv", [1, 2, 3]);
        var scanner = new FolderScanner([_folder.Root], Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        var first = scanner.Scan(new(), Ct);
        Assert.Same(first.Files[path].Metadata, scanner.Scan(first, Ct).Files[path].Metadata);
    }

    [Theory]
    [InlineData("audioItem", "mp3 mp2 flac m4a m4b aac ogg oga opus wav aif aiff wma ape wv mpc dsf dff mka ac3 dts")]
    [InlineData("videoItem", "mp4 m4v mkv webm avi divx mov mpg mpeg m2v ts m2ts mts vob wmv asf flv 3gp ogv ogm")]
    [InlineData("imageItem", "jpg jpeg png gif bmp webp tif tiff heic heif avif")]
    public async Task Common_extensions_are_published(string kind, string extensions)
    {
        foreach (var extension in extensions.Split(' ')) _folder.File($"{extension}.{extension.ToUpperInvariant()}", [1]);
        var found = await All(await Scan(_folder.Library()), $"upnp:class derivedfrom \"object.item.{kind}\"");
        Assert.Equal(extensions.Split(' ').Order(), found.Select(i => i.Title).Order());
    }

    [Fact]
    public async Task Missing_folder_is_not_fatal()
    {
        _folder.File("a.wav", MediaFolder.Wav());
        var library = await Scan(new(new() { Folders = { Path.Combine(_folder.Root, "nope"), _folder.Root } }));
        Assert.Single(await All(library));
    }

    [Fact]
    public async Task Special_characters_survive_didl()
    {
        _folder.File("Ümlaut & 'quote' 𝄞.wav", MediaFolder.Wav());
        _folder.Song("b.wav", "<a> \u0001 \"q\"", "x", "y", 1);
        var items = await All(await Scan(_folder.Library()));
        var read = DidlLiteSerializer.Read(DidlLiteSerializer.Write(items));
        Assert.Contains("Ümlaut & 'quote' 𝄞", read.Select(o => o.Title));
        Assert.Equal(2, read.Count);
    }

    [Fact]
    public async Task Update_id_moves_only_with_the_content()
    {
        _folder.File("a.wav", MediaFolder.Wav());
        var library = await Scan(_folder.Library());
        var changes = 0;
        library.Changed += (_, _) => changes++;
        var id = library.SystemUpdateId;

        await library.ScanAsync(Ct);
        Assert.Equal((id, 0), (library.SystemUpdateId, changes));
        _folder.File("b.wav", MediaFolder.Wav());
        await library.ScanAsync(Ct);
        Assert.Equal((id + 1, 1), (library.SystemUpdateId, changes));
    }
}
