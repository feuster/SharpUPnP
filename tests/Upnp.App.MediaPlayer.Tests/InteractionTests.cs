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
    public async Task A_subtitle_stays_chosen_while_the_list_is_filled()
    {
        await using var control = new MediaRendererControl(new NullPlaybackBackend());
        var subtitles = new FakeSubtitles();
        using var transport = new TransportViewModel(control, a => a(), subtitles);
        // What a list does with new entries: it picks the first one.
        transport.PropertyChanged += (_, e) =>
        {
            if (e.PropertyName == nameof(transport.Subtitles)) transport.Subtitle = transport.Subtitles[0];
        };
        subtitles.Selected = 2;

        subtitles.Fill(new(-1, "No subtitles"), new(2, "German"));

        Assert.Equal(2, subtitles.Selected);
        Assert.Equal("German", transport.Subtitle?.Name);
        transport.Subtitle = transport.Subtitles[0];
        Assert.Equal(-1, subtitles.Selected);
    }

    private sealed class FakeSubtitles : ISubtitles
    {
        public IReadOnlyList<SubtitleChoice> Choices { get; private set; } = [];
        public int Selected { get; set; } = -1;
        public event EventHandler? Changed;
        public void Select(int id) => Selected = id;

        public void Fill(params SubtitleChoice[] choices)
        {
            Choices = choices;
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
