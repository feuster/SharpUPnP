using Avalonia.Input;
using Upnp.App.MediaPlayer.ViewModels;
using Upnp.App.MediaPlayer.Views;
using Upnp.Client;
using Xunit;

namespace Upnp.App.MediaPlayer.Tests;

public sealed class InteractionTests
{
    // Also a radio stream, which plays on without a length, must not drive the knob to the far end.
    [Fact]
    public async Task A_chosen_track_stays_chosen_while_the_lists_are_filled()
    {
        await using var control = new MediaRendererControl(new NullPlaybackBackend());
        var tracks = new FakeTracks();
        using var transport = new TransportViewModel(control, a => a(), tracks);
        // What a list does with new entries: it picks the first one.
        transport.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(transport.Subtitles)) transport.Subtitle = transport.Subtitles[0];
            if (e.PropertyName == nameof(transport.AudioTracks)) transport.AudioTrack = transport.AudioTracks[0];
        };
        tracks.Subtitle = 2;
        tracks.AudioTrack = 4;

        tracks.Fill([new(-1, "No subtitles"), new(2, "German")], [new(3, "German"), new(4, "English")]);

        Assert.Equal((2, 4), (tracks.Subtitle, tracks.AudioTrack));
        Assert.Equal("German", transport.Subtitle?.Name);
        Assert.Equal("English", transport.AudioTrack?.Name);
        var told = new List<string?>();
        transport.PropertyChanged += (_, e) => told.Add(e.PropertyName);
        transport.Subtitle = transport.Subtitles[0];
        transport.AudioTrack = transport.AudioTracks[0];
        Assert.Equal((-1, 3), (tracks.Subtitle, tracks.AudioTrack));
        // The other bars have to follow.
        Assert.Contains(nameof(transport.Subtitle), told);
        Assert.Contains(nameof(transport.AudioTrack), told);
    }

    private sealed class FakeTracks : ITracks
    {
        public IReadOnlyList<TrackChoice> Subtitles { get; private set; } = [];
        public int Subtitle { get; set; } = -1;
        public IReadOnlyList<TrackChoice> AudioTracks { get; private set; } = [];
        public int AudioTrack { get; set; } = -1;
        public event EventHandler? Changed;
        public void SelectSubtitle(int id) => Subtitle = id;
        public void SelectAudioTrack(int id) => AudioTrack = id;

        public void Fill(TrackChoice[] subtitles, TrackChoice[] sounds)
        {
            Subtitles = subtitles;
            AudioTracks = sounds;
            Changed?.Invoke(this, EventArgs.Empty);
        }
    }

    [Fact]
    public async Task Without_a_length_the_seek_slider_still_has_a_range()
    {
        await using var control = new MediaRendererControl(new NullPlaybackBackend());
        using var transport = new TransportViewModel(control, a => a());
        Assert.Equal(0, transport.Duration);
        transport.Position = TimeSpan.FromMinutes(30).TotalSeconds;
        Assert.InRange(transport.Position / transport.SeekMaximum, 0, 0.05);
    }

    [Fact]
    public async Task Keys_reach_playback_mute_and_volume()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var control = new MediaRendererControl(new NullPlaybackBackend());
        using var transport = new TransportViewModel(control, a => a());
        await control.SetUriAsync(new("http://host/a.mp3"), null, ct);

        Assert.True(Shortcuts.Handle(Key.Space, KeyModifiers.None, transport));
        await transport.PlayPauseCommand.ExecutionTask!;
        Assert.Equal(TransportState.Playing, control.State.Transport);
        Assert.True(Shortcuts.Handle(Key.MediaPlayPause, KeyModifiers.None, transport));
        await transport.PlayPauseCommand.ExecutionTask!;
        Assert.Equal(TransportState.PausedPlayback, control.State.Transport);
        Assert.True(Shortcuts.Handle(Key.M, KeyModifiers.Control, transport));
        await transport.MuteCommand.ExecutionTask!;
        Assert.True(control.State.Mute);
        Assert.True(Shortcuts.Handle(Key.Down, KeyModifiers.Control, transport));
        await Reaches(95);
        Assert.True(Shortcuts.Handle(Key.Up, KeyModifiers.Control, transport));
        Assert.True(Shortcuts.Handle(Key.Up, KeyModifiers.Control, transport));
        await Reaches(100);

        // Arrows and letters alone belong to the list and the sliders.
        Assert.False(Shortcuts.Handle(Key.Down, KeyModifiers.None, transport));
        Assert.False(Shortcuts.Handle(Key.M, KeyModifiers.None, transport));
        Assert.False(Shortcuts.Handle(Key.Space, KeyModifiers.Control, transport));

        // The volume is sent on without being waited for.
        async Task Reaches(int volume)
        {
            for (var i = 0; i < 200 && control.State.Volume != volume; i++) await Task.Delay(10, ct);
            Assert.Equal(volume, control.State.Volume);
        }
    }
}
