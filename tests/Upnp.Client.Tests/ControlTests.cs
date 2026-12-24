using Upnp.Core;
using Xunit;

namespace Upnp.Client.Tests;

public sealed class ControlTests : IAsyncDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly Uri A = new("http://192.168.0.2/a.mp3");
    private static readonly Uri B = new("http://192.168.0.2/b.mp3");
    private readonly FakeBackend _backend = new();
    private readonly MediaRendererControl _control;

    public ControlTests() => _control = new(_backend, TimeSpan.FromMilliseconds(500));

    public ValueTask DisposeAsync() => _control.DisposeAsync();

    private TransportState Transport => _control.State.Transport;

    private static async Task<int> Error(Task call) => (await Assert.ThrowsAsync<UpnpException>(() => call)).Code.Value;

    private static async Task WaitAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++) await Task.Delay(20, Ct);
        Assert.True(condition());
    }

    [Fact]
    public async Task Without_media_nothing_is_allowed()
    {
        Assert.Equal(TransportState.NoMediaPresent, Transport);
        Assert.Equal(701, await Error(_control.PlayAsync(Ct)));
        Assert.Equal(701, await Error(_control.PauseAsync(Ct)));
        Assert.Equal(701, await Error(_control.StopAsync(Ct)));
        Assert.Equal(701, await Error(_control.SeekAsync(TimeSpan.Zero, Ct)));
        Assert.Equal(TransportState.NoMediaPresent, Transport);
        Assert.Empty(_backend.Calls);
    }

    [Fact]
    public async Task Load_play_pause_seek_stop()
    {
        var states = new List<TransportState>();
        _control.StateChanged += (_, state) => states.Add(state.Transport);
        _backend.Duration = TimeSpan.FromMinutes(1);

        await _control.SetUriAsync(A, null, Ct);
        Assert.Equal((TransportState.Stopped, A), (Transport, _control.State.Uri));
        Assert.Equal(701, await Error(_control.PauseAsync(Ct)));
        await _control.PlayAsync(Ct);
        await _control.PlayAsync(Ct);
        await _control.PauseAsync(Ct);
        Assert.Equal(TransportState.PausedPlayback, Transport);
        await _control.PlayAsync(Ct);
        await _control.SeekAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Equal(711, await Error(_control.SeekAsync(TimeSpan.FromMinutes(2), Ct)));
        Assert.Equal(711, await Error(_control.SeekAsync(TimeSpan.FromSeconds(-1), Ct)));
        await _control.StopAsync(Ct);
        await _control.StopAsync(Ct);

        Assert.Equal(["load /a.mp3", "play", "pause", "play", "seek 30", "stop"], _backend.Calls);
        Assert.Contains(TransportState.Transitioning, states);
        Assert.Equal(TransportState.Stopped, Transport);
    }

    [Theory]
    [InlineData("file:///etc/passwd")]
    [InlineData("\\\\evil\\share\\a.mp3")]
    [InlineData("rtsp://192.168.0.2/a")]
    public async Task Only_web_uris_are_accepted(string uri)
    {
        Assert.Equal(716, await Error(_control.SetUriAsync(new(uri), null, Ct)));
        Assert.Equal(TransportState.NoMediaPresent, Transport);
    }

    [Fact]
    public async Task Metadata_is_read_and_junk_ignored()
    {
        var item = new DidlItem("1", "0", "Song", "object.item.audioItem",
            [new(A, new("http-get", "*", "audio/mpeg", "*"), null, TimeSpan.FromSeconds(90))]);
        await _control.SetUriAsync(A, DidlLiteSerializer.Write([item]), Ct);
        Assert.Equal(("Song", TimeSpan.FromSeconds(90)),
            (_control.State.Metadata!.Title, _control.State.Duration!.Value));
        await _control.SetUriAsync(B, "<broken", Ct);
        Assert.Equal((B, (DidlItem?)null), (_control.State.Uri!, _control.State.Metadata));
    }

    [Fact]
    public async Task New_uri_while_playing_keeps_playing()
    {
        await _control.SetUriAsync(A, null, Ct);
        await _control.PlayAsync(Ct);
        await _control.SetUriAsync(B, null, Ct);
        Assert.Equal((TransportState.Playing, B), (Transport, _control.State.Uri));
        Assert.Equal(["load /a.mp3", "play", "stop", "load /b.mp3", "play"], _backend.Calls);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stop_cancels_a_load(bool ignored)
    {
        _backend.HoldLoad = new();
        _backend.IgnoreCancel = ignored;
        await _control.SetUriAsync(A, null, Ct);
        var play = _control.PlayAsync(Ct);
        await WaitAsync(() => Transport == TransportState.Transitioning);
        await _control.StopAsync(Ct).WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await play;
        _backend.HoldLoad.TrySetResult();
        Assert.Equal((TransportState.Stopped, false), (Transport, _control.State.Failed));
        Assert.DoesNotContain("play", _backend.Calls);
    }

    [Fact]
    public async Task Stop_during_a_start_stops_the_backend()
    {
        _backend.HoldPlay = new();
        await _control.SetUriAsync(A, null, Ct);
        var play = _control.PlayAsync(Ct);
        await WaitAsync(() => _backend.Calls.Contains("play"));
        await _control.StopAsync(Ct);
        await play;
        Assert.Equal("stop", _backend.Calls[^1]);
        Assert.Equal(TransportState.Stopped, Transport);
    }

    [Fact]
    public async Task Stop_overtakes_a_play_that_has_not_started()
    {
        await using var control = new MediaRendererControl(_backend, TimeSpan.FromSeconds(30));
        _backend.HoldLoad = new();
        await control.SetUriAsync(A, null, Ct);
        var play = control.PlayAsync(Ct);
        await control.StopAsync(Ct).WaitAsync(TimeSpan.FromSeconds(5), Ct);
        await play;
        Assert.Equal(TransportState.Stopped, control.State.Transport);
    }

    [Fact]
    public async Task New_uri_during_a_load_is_played()
    {
        _backend.HoldLoad = new();
        await _control.SetUriAsync(A, null, Ct);
        var play = _control.PlayAsync(Ct);
        await WaitAsync(() => Transport == TransportState.Transitioning);
        var next = _control.SetUriAsync(B, null, Ct);
        _backend.HoldLoad = null;
        await next;
        await play;
        Assert.Equal((TransportState.Playing, B), (Transport, _control.State.Uri));
    }

    [Fact]
    public async Task Changing_the_track_never_looks_stopped()
    {
        await _control.SetUriAsync(A, null, Ct);
        await _control.PlayAsync(Ct);
        var states = new List<TransportState>();
        _control.StateChanged += (_, state) => states.Add(state.Transport);
        await _control.SetUriAsync(B, null, Ct);
        Assert.DoesNotContain(TransportState.Stopped, states);
    }

    [Fact]
    public async Task A_failing_pause_or_volume_leaves_the_playback_alone()
    {
        await _control.SetUriAsync(A, null, Ct);
        await _control.PlayAsync(Ct);
        _backend.Fail = true;
        Assert.Equal(501, await Error(_control.SetVolumeAsync(10, Ct)));
        Assert.Equal(501, await Error(_control.PauseAsync(Ct)));
        Assert.Equal((TransportState.Playing, true), (Transport, _control.State.Failed));
    }

    [Fact]
    public async Task Seek_while_stopped_applies_to_the_next_play()
    {
        await _control.SetUriAsync(A, null, Ct);
        await _control.SeekAsync(TimeSpan.FromSeconds(30), Ct);
        Assert.Empty(_backend.Calls);
        await _control.PlayAsync(Ct);
        Assert.Equal(["load /a.mp3", "seek 30", "play"], _backend.Calls);
    }

    [Fact]
    public async Task A_start_position_past_the_end_is_dropped()
    {
        _backend.Duration = TimeSpan.FromSeconds(10);
        await _control.SetUriAsync(A, null, Ct);
        await _control.SeekAsync(TimeSpan.FromSeconds(30), Ct);
        await _control.PlayAsync(Ct);
        Assert.Equal(["load /a.mp3", "play"], _backend.Calls);
    }

    [Fact]
    public async Task A_slowly_ending_load_does_not_overlap_or_stop_the_new_one()
    {
        _backend.HoldLoad = new();
        _backend.SlowUnwind = true;
        await _control.SetUriAsync(A, null, Ct);
        var play = _control.PlayAsync(Ct);
        await WaitAsync(() => _backend.Calls.Count == 1);
        var next = _control.SetUriAsync(B, null, Ct);
        _backend.HoldLoad = null;
        await next;
        await play;
        await Task.Delay(100, Ct);
        Assert.False(_backend.Overlapped);
        Assert.Equal((TransportState.Playing, false), (Transport, _control.State.Failed));
    }

    [Fact]
    public async Task A_throwing_cancel_callback_does_not_break_stop()
    {
        _backend.HoldLoad = new();
        _backend.OnCancel = () => throw new InvalidOperationException("callback");
        await _control.SetUriAsync(A, null, Ct);
        var play = _control.PlayAsync(Ct);
        await WaitAsync(() => _backend.Calls.Count == 1);
        await _control.StopAsync(Ct);
        await play;
        Assert.Equal(TransportState.Stopped, Transport);
    }

    [Fact]
    public async Task A_backend_blocking_its_caller_is_timed_out()
    {
        using var block = new ManualResetEventSlim();
        _backend.BlockLoad = block;
        await _control.SetUriAsync(A, null, Ct);
        try
        {
            Assert.Equal(501, await Error(_control.PlayAsync(Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct)));
            Assert.Equal((TransportState.Stopped, true), (Transport, _control.State.Failed));
        }
        finally
        {
            block.Set();
        }
    }

    [Fact]
    public async Task Skipping_tracks_while_paused_stays_paused()
    {
        await _control.SetUriAsync(A, null, Ct);
        await _control.PlayAsync(Ct);
        await _control.PauseAsync(Ct);
        _backend.HoldLoad = new();
        var second = _control.SetUriAsync(B, null, Ct);
        await WaitAsync(() => _backend.Calls.Contains("load /b.mp3"));
        var third = _control.SetUriAsync(A, null, Ct);
        _backend.HoldLoad = null;
        await second;
        await third;
        Assert.Equal((TransportState.PausedPlayback, A), (Transport, _control.State.Uri));
        Assert.Equal(1, _backend.Calls.Count(c => c == "play"));
    }

    [Fact]
    public async Task A_failed_volume_change_is_reported_in_the_state_until_one_works()
    {
        await _control.SetUriAsync(A, null, Ct);
        await _control.PlayAsync(Ct);
        _backend.Fail = true;
        Assert.Equal(501, await Error(_control.SetVolumeAsync(10, Ct)));
        Assert.Equal((TransportState.Playing, true), (Transport, _control.State.Failed));
        _backend.Fail = false;
        await _control.SetVolumeAsync(10, Ct);
        Assert.Equal((TransportState.Playing, false), (Transport, _control.State.Failed));
    }

    [Fact]
    public async Task A_duration_of_zero_is_unknown()
    {
        var item = new DidlItem("1", "0", "t", "object.item.audioItem",
            [new(A, new("http-get", "*", "audio/mpeg", "*"), null, TimeSpan.Zero)]);
        await _control.SetUriAsync(A, DidlLiteSerializer.Write([item]), Ct);
        await _control.SeekAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.Null(_control.State.Duration);
    }

    [Fact]
    public async Task What_the_backend_says_about_volume_and_media_reaches_the_state()
    {
        var backend = new FakeBackend { Volume = 40, Mute = true };
        await using var control = new MediaRendererControl(backend);
        Assert.Equal((40, true), (control.State.Volume, control.State.Mute));
        (backend.Volume, backend.Mute) = (55, false);
        backend.RaiseVolume();
        await WaitAsync(() => control.State is { Volume: 55, Mute: false });

        await control.SetUriAsync(A, null, Ct);
        await control.PlayAsync(Ct);
        Assert.Null(control.State.Duration);
        backend.Duration = TimeSpan.FromSeconds(70);
        backend.RaisePosition();
        await WaitAsync(() => control.State.Duration == TimeSpan.FromSeconds(70));
        backend.RaiseMetadata(new("1", "0", "From the file", "object.item.audioItem", []));
        await WaitAsync(() => control.State.Metadata?.Title == "From the file");
    }

    [Fact]
    public async Task A_new_uri_while_paused_stays_paused()
    {
        await _control.SetUriAsync(A, null, Ct);
        await _control.PlayAsync(Ct);
        await _control.PauseAsync(Ct);
        await _control.SetUriAsync(B, null, Ct);
        Assert.Equal((TransportState.PausedPlayback, B), (Transport, _control.State.Uri));
        await _control.PlayAsync(Ct);
        Assert.Equal(["load /a.mp3", "play", "pause", "stop", "load /b.mp3", "play"], _backend.Calls);
    }

    [Fact]
    public async Task Failing_or_hanging_backend_is_reported_and_the_next_command_works()
    {
        await _control.SetUriAsync(A, null, Ct);
        _backend.Fail = true;
        Assert.Equal(501, await Error(_control.PlayAsync(Ct)));
        Assert.Equal((TransportState.Stopped, true), (Transport, _control.State.Failed));
        _backend.Fail = false;
        _backend.HoldLoad = new();
        _backend.IgnoreCancel = true;
        Assert.Equal(501, await Error(_control.PlayAsync(Ct)));
        _backend.HoldLoad = null;
        await _control.PlayAsync(Ct);
        Assert.Equal((TransportState.Playing, false), (Transport, _control.State.Failed));
    }

    [Fact]
    public async Task End_of_track_stops_and_volume_is_bounded()
    {
        await _control.SetUriAsync(A, null, Ct);
        await _control.PlayAsync(Ct);
        _backend.Raise(PlaybackState.Ended);
        await WaitAsync(() => Transport == TransportState.Stopped);
        await _control.SetVolumeAsync(300, Ct);
        Assert.Equal(100, _control.State.Volume);
        await _control.SetVolumeAsync(-5, Ct);
        await _control.SetMuteAsync(true, Ct);
        Assert.Equal((0, true), (_control.State.Volume, _control.State.Mute));
    }

    [Fact]
    public async Task Concurrent_commands_run_one_after_another()
    {
        await _control.SetUriAsync(A, null, Ct);
        await Task.WhenAll(Enumerable.Range(0, 50).Select(async i =>
        {
            try
            {
                await (i % 2 == 0 ? _control.PlayAsync(Ct) : _control.StopAsync(Ct));
            }
            catch (UpnpException)
            {
                // Not allowed in this state.
            }
        }));
        await _control.StopAsync(Ct);
        Assert.Equal(TransportState.Stopped, Transport);
    }

    [Fact]
    public async Task Null_backend_plays_for_the_duration_of_the_track()
    {
        await using var control = new MediaRendererControl(new NullPlaybackBackend());
        var item = new DidlItem("1", "0", "t", "object.item.audioItem",
            [new(A, new("http-get", "*", "audio/mpeg", "*"), null, TimeSpan.FromMilliseconds(600))]);
        await control.SetUriAsync(A, DidlLiteSerializer.Write([item]), Ct);
        await control.PlayAsync(Ct);
        await Task.Delay(200, Ct);
        await control.PauseAsync(Ct);
        var paused = control.Position;
        await Task.Delay(600, Ct);
        Assert.Equal((TransportState.PausedPlayback, paused), (control.State.Transport, control.Position));
        await control.PlayAsync(Ct);
        await WaitAsync(() => control.State.Transport == TransportState.Stopped);
    }

    [Fact]
    public async Task Stop_does_not_wait_for_a_hanging_volume_call()
    {
        await using var control = new MediaRendererControl(_backend, TimeSpan.FromMinutes(1));
        await control.SetUriAsync(A, null, Ct);
        await control.PlayAsync(Ct);
        _backend.HoldVolume = new();
        var volume = control.SetVolumeAsync(20, Ct);
        await control.StopAsync(Ct).WaitAsync(TimeSpan.FromSeconds(10), Ct);
        Assert.Equal(TransportState.Stopped, control.State.Transport);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => volume);
    }

    [Fact]
    public async Task A_flood_of_commands_is_refused_but_stop_is_not()
    {
        await using var control = new MediaRendererControl(_backend, TimeSpan.FromMinutes(1));
        await control.SetUriAsync(A, null, Ct);
        _backend.HoldVolume = new();
        var flood = Enumerable.Range(0, 100).Select(_ => control.SetVolumeAsync(20, Ct)).ToList();
        Assert.True(flood.Count(t => t.IsFaulted) >= 30);
        var stop = control.StopAsync(Ct);
        await stop.WaitAsync(TimeSpan.FromSeconds(10), Ct);
    }

    [Fact]
    public async Task An_end_reported_after_a_failure_does_not_hide_it()
    {
        await _control.SetUriAsync(A, null, Ct);
        await _control.PlayAsync(Ct);
        _backend.Raise(PlaybackState.Failed);
        _backend.Raise(PlaybackState.Ended);
        // Runs after both reports. Not a stop: that would call them off.
        await _control.SetVolumeAsync(50, Ct);
        Assert.True(_control.State.Failed);
    }
}
