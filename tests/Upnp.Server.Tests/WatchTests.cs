using Upnp.Core;
using Xunit;

namespace Upnp.Server.Tests;

public sealed class WatchTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly MediaFolder _folder = new();

    public void Dispose() => _folder.Dispose();

    private static async Task<string> Titles(FolderLibrary library) => string.Join(',', (await library
        .SearchAsync("0", SearchCriteria.Parse("upnp:class derivedfrom \"object.item\""), 0, 500, [], Ct))
        .Objects.Select(o => o.Title).Order());

    private static async Task Expect(FolderLibrary library, string titles)
    {
        for (var i = 0; i < 200 && await Titles(library) != titles; i++) await Task.Delay(50, Ct);
        Assert.Equal(titles, await Titles(library));
    }

    private FolderLibrary Library(string root, TimeSpan rescan)
    {
        var options = new FolderLibraryOptions { RescanInterval = rescan, Debounce = TimeSpan.FromMilliseconds(100) };
        options.Folders.Add(root);
        return new(options);
    }

    [Fact]
    public async Task Added_changed_renamed_and_deleted_files_appear()
    {
        // The rescan is far away: only the watcher can notice.
        var library = Library(_folder.Root, TimeSpan.FromHours(1));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var run = library.RunAsync(stop.Token);
        await Expect(library, "");

        var a = _folder.File("sub/a.wav", MediaFolder.Wav());
        await Expect(library, "a");
        var id = library.SystemUpdateId;
        File.AppendAllText(a, "more");
        for (var i = 0; i < 200 && library.SystemUpdateId == id; i++) await Task.Delay(50, Ct);
        Assert.NotEqual(id, library.SystemUpdateId);
        File.Move(a, Path.Combine(_folder.Root, "sub", "b.wav"));
        await Expect(library, "b");
        Directory.Delete(Path.Combine(_folder.Root, "sub"), true);
        await Expect(library, "");

        await stop.CancelAsync();
        await run;
    }

    [Fact]
    public async Task Folder_that_appears_later_is_picked_up()
    {
        var later = Path.Combine(_folder.Root, "later");
        var library = Library(later, TimeSpan.FromMilliseconds(200));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var run = library.RunAsync(stop.Token);
        _folder.File("later/x.wav", MediaFolder.Wav());
        await Expect(library, "x");
        await stop.CancelAsync();
        await run;
    }

    [Fact]
    public async Task Without_an_interval_nothing_is_scanned_again_but_a_missing_folder_is_awaited()
    {
        var later = Path.Combine(_folder.Root, "later");
        var library = Library(later, TimeSpan.Zero);
        library.Options.RetryInterval = TimeSpan.FromMilliseconds(100);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var run = library.RunAsync(stop.Token);
        await Task.Delay(600, Ct);
        Assert.Equal(1, library.Scans);
        _folder.File("later/x.wav", MediaFolder.Wav());
        await Expect(library, "x");
        await Task.Delay(600, Ct);
        var scans = library.Scans;
        await Task.Delay(600, Ct);
        Assert.Equal(scans, library.Scans);
        await stop.CancelAsync();
        await run;
    }

    // On Linux a watcher dies without a word when its folder is mounted over or replaced.
    [Theory]
    [InlineData(200, true)]
    [InlineData(0, false)]
    public async Task Each_timed_rescan_watches_anew(int interval, bool anew)
    {
        var library = Library(_folder.Root, TimeSpan.FromMilliseconds(interval));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var run = library.RunAsync(stop.Token);
        for (var i = 0; i < 40 && library.Watched < 2; i++) await Task.Delay(50, Ct);
        Assert.Equal(anew, library.Watched >= 2);
        await stop.CancelAsync();
        await run;
    }

    [Fact]
    public async Task An_interval_longer_than_a_timer_can_wait_keeps_watching()
    {
        var library = Library(_folder.Root, TimeSpan.FromDays(60));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var run = library.RunAsync(stop.Token);
        await Task.Delay(300, Ct);
        _folder.File("a.wav", MediaFolder.Wav());
        await Expect(library, "a");
        await stop.CancelAsync();
        await run;
    }

    // Unlocking a file raises no event, so only trying again finds its tags.
    [Fact]
    public async Task A_locked_file_is_tried_again_soon()
    {
        _folder.Song("a.wav", "Title", "Artist", "Album", 1);
        var library = Library(_folder.Root, TimeSpan.Zero);
        library.Options.FailedRetryInterval = TimeSpan.FromMilliseconds(200);
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        Task run;
        using (new FileStream(Path.Combine(_folder.Root, "a.wav"), FileMode.Open, FileAccess.Read, FileShare.None))
        {
            run = library.RunAsync(stop.Token);
            await Expect(library, "a");
        }
        await Expect(library, "Title");
        await stop.CancelAsync();
        await run;
    }

    [Fact]
    public async Task A_folder_made_anew_is_watched_again()
    {
        var root = Path.Combine(_folder.Root, "music");
        Directory.CreateDirectory(root);
        var library = Library(root, TimeSpan.FromHours(1));
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        var run = library.RunAsync(stop.Token);
        await Task.Delay(300, Ct);
        Directory.Delete(root);
        Directory.CreateDirectory(root);
        await Task.Delay(1000, Ct);
        _folder.File("music/a.wav", MediaFolder.Wav());
        await Expect(library, "a");
        await stop.CancelAsync();
        await run;
    }

    [Fact]
    public void Only_a_lost_watch_counts_as_one()
    {
        // An unreadable subfolder or a burst of changes leaves the watcher working.
        Assert.False(FolderWatcher.Deafens(new UnauthorizedAccessException()));
        Assert.False(FolderWatcher.Deafens(new InternalBufferOverflowException()));
        Assert.True(FolderWatcher.Deafens(new IOException("inotify watch limit")));
    }

    [Fact]
    public async Task Stopping_during_a_scan_ends_cleanly()
    {
        for (var i = 0; i < 200; i++) _folder.File($"f{i}/x.wav", MediaFolder.Wav());
        for (var i = 0; i < 5; i++)
        {
            var library = Library(_folder.Root, TimeSpan.FromHours(1));
            using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
            var run = library.RunAsync(stop.Token);
            await Task.Delay(i * 5, Ct);
            await stop.CancelAsync();
            await run.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        }
    }

    [Fact]
    public async Task New_cover_is_noticed()
    {
        _folder.File("x.wav", MediaFolder.Wav());
        var library = _folder.Library();
        await library.ScanAsync(Ct);
        var id = library.SystemUpdateId;
        _folder.File("cover.jpg", [1]);
        await library.ScanAsync(Ct);
        Assert.NotEqual(id, library.SystemUpdateId);
    }
}
