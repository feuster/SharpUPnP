using Upnp.App.MediaPlayer.ViewModels;
using Upnp.Client;
using Upnp.Core;
using Xunit;

namespace Upnp.App.MediaPlayer.Tests;

public sealed class LibraryViewModelTests : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly MediaRendererControl _control = new(new NullPlaybackBackend());

    public ValueTask DisposeAsync() => _control.DisposeAsync();

    private static DidlContainer Folder(string id, string title) => new(id, "0", title, "object.container");

    private static DidlItem Song(string id, string title, string uri) => new(id, "0", title,
        "object.item.audioItem.musicTrack",
        [new(new(uri), new("http-get", "*", "audio/mpeg", "*"))]);

    private static LibraryServer Server(Func<string, CancellationToken, Task<IReadOnlyList<DidlObject>>> browse) =>
        new("Ser\u0007ver", (id, ct) => One(browse(id, ct)));

    private static async IAsyncEnumerable<IReadOnlyList<DidlObject>> One(Task<IReadOnlyList<DidlObject>> page)
    {
        yield return await page;
    }

    private static async IAsyncEnumerable<LibraryServer> All(params LibraryServer[] servers)
    {
        foreach (var server in servers) yield return server;
        await Task.CompletedTask;
    }

    private LibraryViewModel Library(params LibraryServer[] servers) =>
        new(_ => All(servers), _control);

    private static Task<IReadOnlyList<DidlObject>> Answer(params DidlObject[] objects) =>
        Task.FromResult<IReadOnlyList<DidlObject>>(objects);

    [Fact]
    public async Task Folders_are_opened_and_left_again()
    {
        var library = Library(Server((id, _) => id == "0"
            ? Answer(Folder("1", "Mu\u0007sic"))
            : Answer(Song("2", "Song", "http://host/a.mp3"))));
        await library.RefreshCommand.ExecuteAsync(null);
        Assert.Equal("Server", Assert.Single(library.Entries).Title);
        Assert.False(library.CanGoBack);

        await library.OpenCommand.ExecuteAsync(library.Entries[0]);
        var folder = Assert.Single(library.Entries);
        Assert.Equal("Music", folder.Title);
        Assert.True(folder.IsFolder);
        await library.OpenCommand.ExecuteAsync(folder);
        Assert.Equal("Song", Assert.Single(library.Entries).Title);
        Assert.Equal("Server / Music", library.Path);

        await library.BackCommand.ExecuteAsync(null);
        Assert.Equal("Music", Assert.Single(library.Entries).Title);
        await library.BackCommand.ExecuteAsync(null);
        Assert.Equal("Server", Assert.Single(library.Entries).Title);
    }

    [Fact]
    public async Task A_file_is_played_with_its_description()
    {
        var library = Library(Server((_, _) => Answer(Song("2", "Song", "http://host/a.mp3"))));
        await library.RefreshCommand.ExecuteAsync(null);
        await library.OpenCommand.ExecuteAsync(library.Entries[0]);
        await library.OpenCommand.ExecuteAsync(library.Entries[0]);
        Assert.Equal(TransportState.Playing, _control.State.Transport);
        Assert.Equal(new Uri("http://host/a.mp3"), _control.State.Uri);
        Assert.Equal("Song", _control.State.Metadata?.Title);
        Assert.Equal("", library.Message);
    }

    [Fact]
    public async Task Pictures_make_a_queue_of_their_own()
    {
        static DidlItem Picture(string id) => new(id, "0", id, "object.item.imageItem.photo",
            [new(new($"http://host/{id}.jpg"), new("http-get", "*", "image/jpeg", "*"))]);
        var library = Library(Server((_, _) => Answer(Picture("a"), Song("s", "Song", "http://host/a.mp3"), Picture("b"))));
        await library.RefreshCommand.ExecuteAsync(null);
        await library.OpenCommand.ExecuteAsync(library.Entries[0]);
        Assert.True(library.HasPictures);
        Assert.Same(library.Entries[0], library.FirstPicture);
        using var transport = new TransportViewModel(_control, a => a());
        await library.OpenCommand.ExecuteAsync(library.FirstPicture);
        await transport.StartSlideshowAsync();
        Assert.True(transport.IsSliding);
        await library.OpenCommand.ExecuteAsync(library.Entries[2]);
        Assert.Equal(2, _control.State.Tracks);
        Assert.Equal(2, _control.State.Track);
    }

    [Fact]
    public async Task What_is_not_on_the_web_is_not_played()
    {
        var library = Library(Server((_, _) => Answer(Song("2", "Local", "file:///etc/passwd"))));
        await library.RefreshCommand.ExecuteAsync(null);
        await library.OpenCommand.ExecuteAsync(library.Entries[0]);
        await library.OpenCommand.ExecuteAsync(library.Entries[0]);
        Assert.Null(_control.State.Uri);
        Assert.NotEqual("", library.Message);
    }

    [Fact]
    public async Task A_server_that_fails_leaves_a_message()
    {
        var library = Library(Server((_, _) => Task.FromException<IReadOnlyList<DidlObject>>(
            new HttpRequestException("gone"))));
        await library.RefreshCommand.ExecuteAsync(null);
        await library.OpenCommand.ExecuteAsync(library.Entries[0]);
        Assert.Contains("gone", library.Message);
        Assert.False(library.IsBusy);
        // Nothing is shown of the folder, and there is a way back.
        Assert.Empty(library.Entries);
        await library.BackCommand.ExecuteAsync(null);
        Assert.Equal("Server", Assert.Single(library.Entries).Title);
    }

    // Like the message loop of a busy window: what is posted waits until it is run.
    private sealed class HeldLoop : SynchronizationContext
    {
        private readonly System.Collections.Concurrent.ConcurrentQueue<Action> _posted = new();
        public override void Post(SendOrPostCallback d, object? state) => _posted.Enqueue(() => d(state));
        public void Run()
        {
            while (_posted.TryDequeue(out var next)) next();
        }
    }

    [Fact]
    public void Two_quick_steps_back_end_at_the_servers()
    {
        var library = Library(Server(async (id, ct) =>
        {
            if (id == "0") return [Folder("1", "Music")];
            await Task.Delay(Timeout.Infinite, ct);
            return [];
        }));
        var before = SynchronizationContext.Current;
        var loop = new HeldLoop();
        SynchronizationContext.SetSynchronizationContext(loop);
        try
        {
            _ = library.RefreshCommand.ExecuteAsync(null);
            _ = library.OpenCommand.ExecuteAsync(library.Entries[0]);
            _ = library.OpenCommand.ExecuteAsync(library.Entries[0]);
            var first = library.BackCommand.ExecuteAsync(null);
            // The cancelling is over, but the loop has not come back to the first command yet.
            Thread.Sleep(200);
            var second = library.BackCommand.ExecuteAsync(null);
            for (var i = 0; i < 100 && !(first.IsCompleted && second.IsCompleted); i++)
            {
                loop.Run();
                Thread.Sleep(10);
            }
            Assert.False(library.CanGoBack);
            Assert.Equal("Server", Assert.Single(library.Entries).Title);
            Assert.False(library.IsBusy);
        }
        finally
        {
            SynchronizationContext.SetSynchronizationContext(before);
        }
    }

    [Fact]
    public async Task A_server_that_takes_too_long_is_given_up()
    {
        var library = new LibraryViewModel(_ => All(Server(async (_, ct) =>
            {
                await Task.Delay(Timeout.Infinite, ct);
                return [];
            })), _control) { Limit = TimeSpan.FromMilliseconds(100) };
        await library.RefreshCommand.ExecuteAsync(null);
        await library.OpenCommand.ExecuteAsync(library.Entries[0]).WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Contains("too long", library.Message);
        Assert.False(library.IsBusy);
    }

    [Fact]
    public void An_entry_without_a_title_is_not_blank() =>
        Assert.Equal("(no title)", new LibraryEntry("", false, Server((_, _) => Answer()), null).Label);

    [Fact]
    public async Task A_failure_without_words_still_says_something()
    {
        var library = Library(Server((_, _) => Task.FromException<IReadOnlyList<DidlObject>>(
            new UpnpException(new(501), ""))));
        await library.RefreshCommand.ExecuteAsync(null);
        await library.OpenCommand.ExecuteAsync(library.Entries[0]);
        Assert.NotEqual("", library.Message);
    }

    [Fact]
    public async Task Long_text_from_a_server_is_cut()
    {
        var huge = new string('x', 100_000);
        var library = Library(Server((id, _) => id == "0"
            ? Answer(Folder("1", huge))
            : Task.FromException<IReadOnlyList<DidlObject>>(new HttpRequestException(huge))));
        await library.RefreshCommand.ExecuteAsync(null);
        await library.OpenCommand.ExecuteAsync(library.Entries[0]);
        Assert.InRange(library.Entries[0].Title.Length, 1, 200);
        await library.OpenCommand.ExecuteAsync(library.Entries[0]);
        Assert.InRange(library.Message.Length, 1, 200);
        Assert.InRange(library.Path.Length, 1, 500);
    }

    [Fact]
    public async Task Pages_are_shown_as_they_arrive_and_the_list_is_kept()
    {
        var more = new TaskCompletionSource();
        async IAsyncEnumerable<IReadOnlyList<DidlObject>> Pages()
        {
            yield return [Song("1", "One", "http://host/1.mp3")];
            await more.Task;
            yield return [Song("2", "Two", "http://host/2.mp3")];
            throw new HttpRequestException("gone");
        }
        var library = Library(new LibraryServer("S", (_, _) => Pages()));
        await library.RefreshCommand.ExecuteAsync(null);
        var opening = library.OpenCommand.ExecuteAsync(library.Entries[0]);
        var list = library.Entries;
        var first = Assert.Single(list);
        Assert.True(library.IsBusy);
        more.SetResult();
        await opening.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        // The same list and the same first entry, and a failure takes nothing away.
        Assert.Same(list, library.Entries);
        Assert.Same(first, library.Entries[0]);
        Assert.Equal(2, library.Entries.Count);
        Assert.Contains("gone", library.Message);
    }

    [Fact]
    public async Task Servers_arrive_one_by_one_also_while_a_folder_is_open()
    {
        var late = new TaskCompletionSource();
        static LibraryServer Named(string name, bool answers = true) =>
            new(name, (_, _) => One(Answer()), answers);
        async IAsyncEnumerable<LibraryServer> Find()
        {
            yield return Named("Silent", answers: false);
            yield return Named("B");
            await late.Task;
            yield return Named("C");
            yield return Named("A");
        }
        var library = new LibraryViewModel(_ => Find(), _control);
        var searching = library.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(["B", "Silent"], library.Entries.Select(e => e.Title));
        var list = library.Entries;
        await library.OpenCommand.ExecuteAsync(list[0]);
        Assert.False(library.IsBusy);
        await library.BackCommand.ExecuteAsync(null);
        Assert.True(library.IsBusy);
        late.SetResult();
        await searching.WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Same(list, library.Entries);
        Assert.Equal(["A", "B", "C", "Silent"], library.Entries.Select(e => e.Title));
        Assert.False(library.IsBusy);
    }

    [Fact]
    public async Task An_answer_for_a_folder_that_was_left_is_dropped()
    {
        var slow = new TaskCompletionSource<IReadOnlyList<DidlObject>>();
        var library = Library(Server((_, _) => slow.Task));
        await library.RefreshCommand.ExecuteAsync(null);
        var waiting = library.OpenCommand.ExecuteAsync(library.Entries[0]);
        Assert.True(library.IsBusy);
        await library.BackCommand.ExecuteAsync(null);
        slow.SetResult([Song("2", "Late", "http://host/a.mp3")]);
        await waiting.WaitAsync(Ct);
        Assert.Equal("Server", Assert.Single(library.Entries).Title);
        Assert.False(library.IsBusy);
    }
}
