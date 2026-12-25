using Upnp.Core;
using Xunit;

namespace Upnp.Client.Tests;

public sealed class QueueTests : IAsyncDisposable
{
    private readonly FakeBackend _backend = new();
    private readonly MediaRendererControl _control;
    private readonly List<TransportState> _seen = [];
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    public QueueTests()
    {
        _control = new(_backend);
        _control.StateChanged += (_, s) =>
        {
            lock (_seen) _seen.Add(s.Transport);
        };
    }

    public ValueTask DisposeAsync() => _control.DisposeAsync();

    private static QueueEntry Entry(int number, string upnpClass = "object.item.audioItem.musicTrack") =>
        new(new($"http://host/{number}.mp3"), new DidlItem($"{number}", "0", $"Track {number}", upnpClass, []));

    private Task PlayAsync(int index = 0) => _control.PlayQueueAsync([Entry(1), Entry(2), Entry(3)], index, Ct);

    // The end is handled on the control's worker.
    private async Task EndAsync(Func<RendererState, bool> until)
    {
        _backend.Raise(PlaybackState.Ended);
        for (var i = 0; i < 500 && !until(_control.State); i++) await Task.Delay(10, Ct);
        Assert.True(until(_control.State), _control.State.ToString());
    }

    private bool Playing(int track) => _control.State is { Transport: TransportState.Playing } s && s.Track == track;

    [Fact]
    public async Task The_next_track_follows_without_a_stop_and_the_last_one_ends_the_queue()
    {
        await PlayAsync(1);
        Assert.True(Playing(2));
        lock (_seen) _seen.Clear();

        await EndAsync(_ => Playing(3));
        lock (_seen) Assert.DoesNotContain(TransportState.Stopped, _seen);
        Assert.Equal("Track 3", _control.State.Metadata!.Title);

        await EndAsync(s => s.Transport == TransportState.Stopped);
        Assert.Equal(3, _control.State.Track);
    }

    [Theory]
    [InlineData(RepeatMode.One, 3, 3)]
    [InlineData(RepeatMode.All, 3, 1)]
    public async Task Repeat_decides_what_follows(RepeatMode mode, int from, int to)
    {
        await _control.SetRepeatAsync(mode, Ct);
        await PlayAsync(from - 1);

        await EndAsync(_ => Playing(to));
    }

    [Fact]
    public async Task Skipping_stops_at_the_ends_unless_all_repeat()
    {
        await _control.SetRepeatAsync(RepeatMode.One, Ct);
        await PlayAsync();

        await Assert.ThrowsAsync<UpnpException>(() => _control.SkipAsync(-1, Ct));
        await _control.SkipAsync(1, Ct);
        Assert.True(Playing(2));

        await _control.SetRepeatAsync(RepeatMode.All, Ct);
        await _control.SkipAsync(2, Ct);
        Assert.True(Playing(1));
    }

    [Fact]
    public async Task A_second_skip_overtakes_a_track_that_is_still_loading()
    {
        await PlayAsync();
        _backend.HoldLoad = new();
        var second = _control.SkipAsync(1, Ct);
        for (var i = 0; i < 500 && _control.State.Track != 2; i++) await Task.Delay(10, Ct);
        _backend.HoldLoad = null;

        await _control.SkipAsync(1, Ct);

        Assert.True(Playing(3));
        await second;
    }

    [Fact]
    public async Task A_uri_from_a_controller_ends_the_queue()
    {
        await _control.SetRepeatAsync(RepeatMode.All, Ct);
        await PlayAsync();

        await _control.SetUriAsync(new("http://host/other.mp3"), null, Ct);

        Assert.Equal((1, 1), (_control.State.Track, _control.State.Tracks));
        await EndAsync(s => s.Transport == TransportState.Stopped);
    }

    [Fact]
    public async Task A_station_that_breaks_off_does_not_lead_to_the_next()
    {
        const string Station = "object.item.audioItem.audioBroadcast";
        await _control.PlayQueueAsync([Entry(1, Station), Entry(2, Station)], 0, Ct);

        await EndAsync(s => s.Transport == TransportState.Stopped);
        Assert.Equal(1, _control.State.Track);
    }
}
