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

    private static ControllerViewModel Model(FakeTransport transport)
    {
        var film = new DidlItem("2", "1", "Film", "object.item.videoItem",
            [new(new("http://server/film.mp4"), new("http-get", "*", "video/mp4", "*"))]);
        var folder = new DidlContainer("1", "0", "Films", "object.container", 1);
        var server = new Server("Server", (_, _) => Task.FromResult<Browse>((id, _) => Pages(id == "0" ? folder : film)));
        var renderer = new Renderer("Renderer", transport, null);
        return new(_ => Task.FromResult(new Devices([server], [renderer])));
    }

    private static async IAsyncEnumerable<IReadOnlyList<DidlObject>> Pages(DidlObject only)
    {
        await Task.CompletedTask;
        yield return [only];
    }

    private sealed class FakeTransport : IAVTransportClient
    {
        private string _state = "STOPPED";
        public string? Uri { get; set; }
        public bool Fails { get; init; }

        public Task SetUriAsync(Uri uri, DidlItem? metadata, CancellationToken ct) => Do(() => Uri = uri.AbsoluteUri);
        public Task PlayAsync(CancellationToken ct) => Do(() => _state = "PLAYING");
        public Task PauseAsync(CancellationToken ct) => Do(() => _state = "PAUSED_PLAYBACK");
        public Task StopAsync(CancellationToken ct) => Do(() => _state = "STOPPED");
        public Task SeekAsync(TimeSpan position, CancellationToken ct) => Task.CompletedTask;
        public Task NextAsync(CancellationToken ct) => Task.CompletedTask;
        public Task PreviousAsync(CancellationToken ct) => Task.CompletedTask;
        public Task<string> GetStateAsync(CancellationToken ct) => Task.FromResult(_state);

        public Task<PlaybackPosition> GetPositionAsync(CancellationToken ct) =>
            Task.FromResult(new PlaybackPosition(TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(1), Uri));

        private Task Do(Action action)
        {
            if (Fails) return Task.FromException(new HttpRequestException("no answer"));
            action();
            return Task.CompletedTask;
        }
    }
}
