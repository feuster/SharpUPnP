using Upnp.Controller;
using Upnp.Core;
using Xunit;

namespace Upnp.App.Controller.Gui.Tests;

public sealed class ControllerViewModelTests
{
    [Fact]
    public async Task A_file_of_a_folder_is_played_and_the_renderer_is_followed()
    {
        var transport = new FakeTransport();
        var model = Model(transport);

        await model.RefreshCommand.ExecuteAsync(null);
        Assert.Equal(["Films"], model.Entries.Select(e => e.Title));
        await model.OpenCommand.ExecuteAsync(model.Entries[0]);
        Assert.True(model.CanGoBack);
        Assert.Equal("Films", model.Path);
        await model.OpenCommand.ExecuteAsync(model.Entries[0]);

        Assert.Equal("http://server/film.mp4", transport.Uri);
        Assert.Equal("Film", model.Title);
        Assert.True(model.IsPlaying);
        Assert.Equal("0:10 / 1:00", model.Time);
        // Releasing the slider also ends the drag: one seek.
        model.BeginSeek();
        model.Position = 30;
        await Task.WhenAll(model.EndSeekAsync(), model.EndSeekAsync());
        Assert.Equal(1, transport.Seeks);
        await model.BackCommand.ExecuteAsync(null);
        Assert.Equal("1", model.CameFrom);

        await model.PlayPauseCommand.ExecuteAsync(null);
        Assert.False(model.IsPlaying);

        // Another controller starts something else: the title goes.
        transport.Uri = "http://elsewhere/song.mp3";
        await model.PollAsync();
        Assert.Equal("", model.Title);
    }

    [Fact]
    public async Task A_renderer_that_fails_ends_as_a_message()
    {
        var transport = new FakeTransport { Fails = true };
        var model = Model(transport);
        await model.RefreshCommand.ExecuteAsync(null);

        await model.StopCommand.ExecuteAsync(null);

        Assert.Equal("no answer", model.Message);
    }

    [Fact]
    public async Task Of_several_renderers_none_is_chosen_by_itself()
    {
        var two = new Devices([], [new("A", new FakeTransport(), null), new("B", new FakeTransport(), null)]);
        var model = new ControllerViewModel(_ => Task.FromResult(two));

        await model.RefreshCommand.ExecuteAsync(null);

        Assert.Null(model.Renderer);
    }

    [Fact]
    public async Task At_the_end_of_a_title_the_next_follows_but_not_after_stopping()
    {
        var transport = new FakeTransport();
        var model = Listing(transport, _ => [Item("1", "One"), Item("2", "Two"), Item("3", "Three")]);
        await model.RefreshCommand.ExecuteAsync(null);

        await model.OpenCommand.ExecuteAsync(model.Entries[0]);
        await Finish();
        Assert.Equal(("Two", "http://server/2.mp3"), (model.Title, transport.Uri));

        // Stopped in the middle, by someone else.
        transport.At = TimeSpan.FromSeconds(20);
        await model.PollAsync();
        transport.State = "STOPPED";
        await model.PollAsync();
        Assert.Equal("http://server/2.mp3", transport.Uri);

        // Stopped here, close to the end.
        transport.State = "PLAYING";
        transport.At = TimeSpan.FromSeconds(59);
        await model.PollAsync();
        await model.StopCommand.ExecuteAsync(null);
        Assert.Equal("http://server/2.mp3", transport.Uri);

        async Task Finish()
        {
            transport.At = TimeSpan.FromSeconds(59);
            await model.PollAsync();
            transport.State = "STOPPED";
            transport.At = TimeSpan.Zero;
            await model.PollAsync();
        }
    }

    [Fact]
    public async Task A_search_shows_its_matches_and_Back_leaves_them()
    {
        var asked = new List<string>();
        var model = Listing(new FakeTransport(), id =>
        {
            asked.Add(id);
            return [Item("1", "One")];
        });
        await model.RefreshCommand.ExecuteAsync(null);

        model.SearchText = " one ";
        await model.SearchCommand.ExecuteAsync(null);
        await model.SearchCommand.ExecuteAsync(null);
        Assert.Equal("Search results: one", model.Path);
        Assert.Equal(Network.SearchPrefix + "one", asked[^1]);
        await model.BackCommand.ExecuteAsync(null);
        Assert.False(model.CanGoBack);

        Assert.Equal("dc:title contains \"a \\\"b\\\" \\\\\"", Network.Criteria("a \"b\" \\"));
    }

    private static DidlItem Item(string id, string title) => new(id, "0", title, "object.item.audioItem",
        [new(new($"http://server/{id}.mp3"), new("http-get", "*", "audio/mpeg", "*"))]);

    private static ControllerViewModel Listing(FakeTransport transport, Func<string, DidlObject[]> list)
    {
        var server = new Server("Server", (_, _) => Task.FromResult<Browse>((id, _) => Pages(list(id))));
        return new(_ => Task.FromResult(new Devices([server], [new("Renderer", transport, null)])));
    }

    private static ControllerViewModel Model(FakeTransport transport)
    {
        var film = new DidlItem("2", "1", "Film", "object.item.videoItem",
            [new(new("http://server/film.mp4"), new("http-get", "*", "video/mp4", "*"))]);
        var folder = new DidlContainer("1", "0", "Films", "object.container", 1);
        var server = new Server("Server", (_, _) => Task.FromResult<Browse>((id, _) => Pages(id == "0" ? folder : film)));
        var renderer = new Renderer("Renderer", transport, null);
        return new(_ => Task.FromResult(new Devices([server], [renderer])));
    }

    private static async IAsyncEnumerable<IReadOnlyList<DidlObject>> Pages(params DidlObject[] all)
    {
        await Task.CompletedTask;
        yield return all;
    }

    private sealed class FakeTransport : IAVTransportClient
    {
        public string State { get; set; } = "STOPPED";
        public TimeSpan At { get; set; } = TimeSpan.FromSeconds(10);
        public string? Uri { get; set; }
        public bool Fails { get; init; }

        public Task SetUriAsync(Uri uri, DidlItem? metadata, CancellationToken ct) => Do(() => Uri = uri.AbsoluteUri);
        public Task PlayAsync(CancellationToken ct) => Do(() => State = "PLAYING");
        public Task PauseAsync(CancellationToken ct) => Do(() => State = "PAUSED_PLAYBACK");
        public Task StopAsync(CancellationToken ct) => Do(() => State = "STOPPED");
        public Task SeekAsync(TimeSpan position, CancellationToken ct) => Do(() => Seeks++);
        public int Seeks { get; private set; }
        public Task NextAsync(CancellationToken ct) => Task.CompletedTask;
        public Task PreviousAsync(CancellationToken ct) => Task.CompletedTask;
        public Task<string> GetStateAsync(CancellationToken ct) => Task.FromResult(State);

        public Task<PlaybackPosition> GetPositionAsync(CancellationToken ct) =>
            Task.FromResult(new PlaybackPosition(At, TimeSpan.FromMinutes(1), Uri));

        private Task Do(Action action)
        {
            if (Fails) return Task.FromException(new HttpRequestException("no answer"));
            action();
            return Task.CompletedTask;
        }
    }
}
