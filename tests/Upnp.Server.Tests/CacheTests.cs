using Xunit;

namespace Upnp.Server.Tests;

public sealed class CacheTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly MediaFolder _folder = new();

    public CacheTests() => Directory.CreateDirectory(_folder.Outside);

    public void Dispose() => _folder.Dispose();

    private string Cache => Path.Combine(_folder.Outside, "metadata.json");

    private async Task<string> Scan(string? cache = null)
    {
        var library = new FolderLibrary(new() { Folders = { _folder.Root }, CacheFile = cache ?? Cache });
        await library.ScanAsync(Ct);
        var found = await library.SearchAsync("0", SearchCriteria.Parse("upnp:class derivedfrom \"object.item\""),
            0, 500, [], Ct);
        return string.Join(',', found.Objects.Select(o => o.Title).Order());
    }

    private string Song(string title)
    {
        _folder.Song("a.wav", title, "Artist", "Album", 1);
        return Path.Combine(_folder.Root, "a.wav");
    }

    // Same size and time, other content: only the cache can still know the title.
    private static void Blank(string path)
    {
        var (length, written) = (new FileInfo(path).Length, File.GetLastWriteTimeUtc(path));
        File.WriteAllBytes(path, new byte[length]);
        File.SetLastWriteTimeUtc(path, written);
    }

    [Fact]
    public async Task An_unchanged_file_is_not_read_again_after_a_restart()
    {
        var song = Song("Kept");
        Assert.Equal("Kept", await Scan());
        Blank(song);
        Assert.Equal("Kept", await Scan());
    }

    [Fact]
    public async Task A_changed_file_is_read_again()
    {
        var song = Song("Old");
        await Scan();
        Song("Newer title");
        File.SetLastWriteTimeUtc(song, DateTime.UtcNow.AddMinutes(1));
        Assert.Equal("Newer title", await Scan());
    }

    [Fact]
    public async Task A_deleted_file_leaves_the_cache()
    {
        Song("Gone");
        _folder.File("b.wav", MediaFolder.Wav());
        await Scan();
        File.Delete(Path.Combine(_folder.Root, "a.wav"));
        await Scan();
        Assert.DoesNotContain("Gone", File.ReadAllText(Cache));
        Assert.Contains("b.wav", File.ReadAllText(Cache));
    }

    // A disk that is not there yet, or an empty mount point, must not empty the cache.
    [Fact]
    public async Task A_folder_that_is_away_keeps_its_entries()
    {
        var song = Song("Kept");
        await Scan();
        Blank(song);
        var away = _folder.Root + "-away";
        Directory.Move(_folder.Root, away);
        Assert.Equal("", await Scan());
        Directory.CreateDirectory(_folder.Root);
        Assert.Equal("", await Scan());
        Directory.Delete(_folder.Root);
        Directory.Move(away, _folder.Root);
        Assert.Equal("Kept", await Scan());
    }

    // "E:\\" or "/" as the media folder ends in a separator already.
    [Fact]
    public void A_whole_drive_that_is_away_keeps_its_entries()
    {
        var drive = Path.GetPathRoot(_folder.Root)!;
        var song = Path.Combine(drive, "away", "a.wav");
        var written = DateTime.UtcNow;
        var scan = new Snapshot();
        scan.Files[song] = (1, written, new(Title: "Kept"));
        var cache = new MetadataCache(Cache, Microsoft.Extensions.Logging.Abstractions.NullLogger.Instance);
        cache.Update(scan, [drive]);
        cache.Update(new Snapshot(), [drive]);
        Assert.Equal("Kept", cache.Find(song, 1, written)?.Title);
    }

    // A share that drops out must not leave "no tags" behind for good: the tag reader swallows the error.
    [Theory]
    [InlineData((int)MediaKind.Audio)]
    [InlineData((int)MediaKind.Video)]
    public void A_file_that_stops_being_readable_counts_as_failed(int kind)
    {
        using var stream = new Breaking(MediaFolder.Wav(), 12);
        Assert.True(MediaMetadata.Read(stream, (MediaKind)kind, "audio/wav").Failed);
    }

    private sealed class Breaking(byte[] content, int good) : MemoryStream(content)
    {
        public override int Read(byte[] buffer, int offset, int count) => Position < good
            ? base.Read(buffer, offset, (int)Math.Min(count, good - Position))
            : throw new IOException("gone");

        public override int Read(Span<byte> buffer)
        {
            var copy = new byte[buffer.Length];
            var read = Read(copy, 0, copy.Length);
            copy.AsSpan(0, read).CopyTo(buffer);
            return read;
        }

        public override int ReadByte()
        {
            var one = new byte[1];
            return Read(one, 0, 1) == 1 ? one[0] : -1;
        }
    }

    [Theory]
    [InlineData("not json {")]
    [InlineData("null")]
    [InlineData("{\"Version\":999,\"Files\":[]}")]
    [InlineData("{\"Version\":1,\"Files\":null}")]
    [InlineData("{\"Version\":1,\"Files\":[null]}")]
    public async Task A_useless_cache_is_replaced(string content)
    {
        File.WriteAllText(Cache, content);
        Song("Read");
        Assert.Equal("Read", await Scan());
        Assert.Contains("a.wav", File.ReadAllText(Cache));
    }

    [Fact]
    public async Task A_cache_that_cannot_be_written_does_no_harm()
    {
        Song("Read");
        Assert.Equal("Read", await Scan(_folder.Outside));
        Assert.Empty(Directory.GetFiles(Path.GetDirectoryName(_folder.Outside)!, "*.tmp"));
    }
}
