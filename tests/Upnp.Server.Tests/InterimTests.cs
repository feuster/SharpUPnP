using System.Text.Json;
using Upnp.Core;
using Upnp.WebServer;
using Xunit;

namespace Upnp.Server.Tests;

/// <summary>What a running scan shows before it has ended.</summary>
public sealed class InterimTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly MediaFolder _folder = new();
    private readonly Watching _probe = new();
    private readonly FolderLibrary _library;

    public InterimTests()
    {
        // Two files the built-in readers know nothing about, so the probe is asked for each.
        foreach (var name in new[] { "music/a.mkv", "music/b.mkv" })
            _folder.File(name, [0x1A, 0x45, 0xDF, 0xA3, 0, 0, 0, 0]);
        _folder.File("music/list.m3u", "a.mkv\nb.mkv"u8.ToArray());
        _library = new(new() { Folders = { _folder.Root }, Probe = _probe, InterimInterval = TimeSpan.Zero });
    }

    public void Dispose() => _folder.Dispose();

    private async Task<IReadOnlyList<DidlObject>> Found(string what) => (await _library.SearchAsync("0",
        SearchCriteria.Parse($"upnp:class derivedfrom \"{what}\""), 0, 500, [], Ct)).Objects;

    [Fact]
    public async Task Files_read_so_far_are_published_and_counted()
    {
        var start = _library.SystemUpdateId;
        var changes = 0;
        _library.Changed += (_, _) => changes++;
        IReadOnlyList<DidlObject> early = [], lists = [];
        var earlyId = start;
        JsonElement status = default;
        _probe.OnSecond = () =>
        {
            early = Found("object.item").GetAwaiter().GetResult();
            lists = Found("object.container.playlistContainer").GetAwaiter().GetResult();
            earlyId = _library.SystemUpdateId;
            status = Status().GetAwaiter().GetResult();
        };

        await _library.ScanAsync(Ct);

        // Everything is there by name before the first file has been read through.
        Assert.Equal(2, early.Count);
        // Playlists too: a long scan must not keep radio and TV back.
        Assert.Single(lists);
        Assert.NotEqual(start, earlyId);
        Assert.True(changes >= 2);
        Assert.True(status.GetProperty("scanning").GetBoolean());
        Assert.Equal(1, status.GetProperty("files").GetInt32());
        Assert.Equal(2, (await Found("object.item")).Count);
        Assert.Single(await Found("object.container.playlistContainer"));

        var done = await Status();
        Assert.False(done.GetProperty("scanning").GetBoolean());
        Assert.Equal(2, done.GetProperty("files").GetInt32());
        Assert.Equal(2, done.GetProperty("total").GetInt32());
    }

    [Fact]
    public async Task A_scan_that_was_ended_is_made_good_by_the_next_one()
    {
        await CancelAtSecond();
        Assert.NotEmpty(await Found("object.item"));
        Assert.Single(await Found("object.container.playlistContainer"));

        await _library.ScanAsync(Ct);

        Assert.Single(await Found("object.container.playlistContainer"));
    }

    [Fact]
    public async Task An_empty_result_replaces_what_was_shown_meanwhile()
    {
        await CancelAtSecond();
        Directory.Delete(Path.Combine(_folder.Root, "music"), recursive: true);

        await _library.ScanAsync(Ct);

        Assert.Empty(await Found("object.item"));
    }

    [Fact]
    public async Task Files_that_appear_after_an_empty_scan_are_not_counted_as_all_read()
    {
        var music = Path.Combine(_folder.Root, "music");
        var away = _folder.Root + "-away";
        Directory.Move(music, away);
        await _library.ScanAsync(Ct);
        Directory.Move(away, music);
        JsonElement status = default;
        _probe.OnSecond = () => status = Status().GetAwaiter().GetResult();

        await _library.ScanAsync(Ct);

        // One file is read: a total, when there is one already, is that of both.
        if (status.TryGetProperty("total", out var total)) Assert.True(total.GetInt32() == 2, status.ToString());
    }

    [Fact]
    public async Task A_folder_that_is_opened_is_read_first()
    {
        // Told apart by their length: a probe is given the content only.
        using var folder = new MediaFolder();
        var lengths = new Dictionary<string, int> { ["a/1.mkv"] = 8, ["a/2.mkv"] = 9, ["b/1.mkv"] = 10 };
        foreach (var (name, length) in lengths)
        {
            var content = new byte[length];
            new byte[] { 0x1A, 0x45, 0xDF, 0xA3 }.CopyTo(content, 0);
            folder.File(name, content);
        }
        var probe = new Watching();
        var library = new FolderLibrary(new()
        {
            Folders = { folder.Root }, Probe = probe, InterimInterval = TimeSpan.Zero,
        });
        var order = new List<long>();
        probe.OnEach = length =>
        {
            order.Add(length);
            if (order.Count > 1) return;
            // Open the folder that would come last.
            var other = length == 10 ? "a" : "b";
            var all = library.SearchAsync("0", SearchCriteria.Parse("upnp:class = \"object.container.storageFolder\""),
                0, 50, [], Ct).AsTask().GetAwaiter().GetResult().Objects;
            library.GetChildrenAsync(all.Single(o => o.Title == other).Id, 0, 10, [], Ct).AsTask().GetAwaiter()
                .GetResult();
        };

        await library.ScanAsync(Ct);

        // The first file read was of one folder; the next is of the one opened meanwhile.
        Assert.NotEqual(order[0] == 10, order[1] == 10);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task What_is_changed_during_a_scan_stays_changed_when_it_ends(bool rescan)
    {
        if (rescan)
        {
            await _library.ScanAsync(Ct);
            foreach (var name in new[] { "music/c.mkv", "music/d.mkv" })
                _folder.File(name, [0x1A, 0x45, 0xDF, 0xA3, 0, 0, 0, 0, 0]);
        }
        var music = Path.Combine(_folder.Root, "music");
        var calls = 0;
        _probe.OnEach = _ =>
        {
            // The second file of this scan is being read: the list of files has been made.
            if (++calls != (rescan ? 1 : 2)) return;
            File.Delete(Path.Combine(music, "a.mkv"));
            _folder.File("new/e.wav", MediaFolder.Wav());
            _library.Refresh(music);
            _library.Refresh(Path.Combine(_folder.Root, "new"));
        };

        await _library.ScanAsync(Ct);

        var titles = (await Found("object.item")).Select(o => o.Title).ToList();
        Assert.DoesNotContain("a", titles);
        Assert.Contains("e", titles);
    }

    private async Task CancelAtSecond()
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(Ct);
        _probe.OnSecond = stop.Cancel;
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => _library.ScanAsync(stop.Token));
        _probe.OnSecond = null;
    }

    private async Task<JsonElement> Status()
    {
        var content = await new WebLibrary(_library, new NoPages())
            .GetAsync("api/status", new Dictionary<string, string>(), Ct);
        return JsonDocument.Parse(content!.Body).RootElement;
    }

    private sealed class NoPages : IWebContentProvider
    {
        public ValueTask<WebContent?> GetAsync(string path, IReadOnlyDictionary<string, string> query,
            CancellationToken ct) => ValueTask.FromResult<WebContent?>(null);
    }

    private sealed class Watching : IMediaProbe
    {
        private int _calls;

        public Action? OnSecond { get; set; }

        public Action<long>? OnEach { get; set; }

        public string Identity => "watching 1";

        public MediaDetails? Probe(Stream content)
        {
            if (++_calls == 2) OnSecond?.Invoke();
            OnEach?.Invoke(content.Length);
            return null;
        }
    }
}
