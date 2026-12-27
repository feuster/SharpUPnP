using Upnp.Core;
using System.Net;
using Microsoft.Extensions.Logging;
using Upnp.App.MediaPlayer.Services;
using Upnp.App.MediaPlayer.ViewModels;
using Upnp.Client;
using Upnp.Hosting;
using Xunit;

namespace Upnp.App.MediaPlayer.Tests;

internal sealed class FakeDevice : IHostedUpnpDevice
{
    public IReadOnlyList<Uri> Locations { get; set; } = [];
    public IReadOnlyList<IPAddress> Subscribers { get; set; } = [];
    public event EventHandler? Changed;
    public void Change() => Changed?.Invoke(this, EventArgs.Empty);
    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

internal sealed class FakeRenderer : IUpnpMediaRenderer
{
    public string FriendlyName => "Living\u0007 room";
    public IHostedUpnpDevice? Device { get; private set; }
    public event EventHandler? Started;

    public void Start(IHostedUpnpDevice device)
    {
        Device = device;
        Started?.Invoke(this, EventArgs.Empty);
    }
}

// The null backend, except that nothing named "bad" can be loaded.
internal sealed class PickyBackend : IMediaPlaybackBackend
{
    private readonly NullPlaybackBackend _inner = new();
    public int Volume => _inner.Volume;
    public bool Mute => _inner.Mute;
    public TimeSpan Position => _inner.Position;
    public TimeSpan? Duration => _inner.Duration;
    public IReadOnlyList<Upnp.Core.ProtocolInfo> SupportedProtocols => _inner.SupportedProtocols;
    public event EventHandler<PlaybackStateChangedEventArgs>? StateChanged { add => _inner.StateChanged += value; remove => _inner.StateChanged -= value; }
    public event EventHandler<PositionChangedEventArgs>? PositionChanged { add => _inner.PositionChanged += value; remove => _inner.PositionChanged -= value; }
    public event EventHandler<MetadataChangedEventArgs>? MetadataChanged { add => _inner.MetadataChanged += value; remove => _inner.MetadataChanged -= value; }
    public event EventHandler<VolumeChangedEventArgs>? VolumeChanged { add => _inner.VolumeChanged += value; remove => _inner.VolumeChanged -= value; }
    public Task LoadAsync(Uri uri, Upnp.Core.DidlItem? metadata, CancellationToken ct) =>
        uri.AbsolutePath.Contains("bad") ? Task.FromException(new IOException("bad")) : _inner.LoadAsync(uri, metadata, ct);
    public Task PlayAsync(CancellationToken ct) => _inner.PlayAsync(ct);
    public Task PauseAsync(CancellationToken ct) => _inner.PauseAsync(ct);
    public Task StopAsync(CancellationToken ct) => _inner.StopAsync(ct);
    public Task SeekAsync(TimeSpan position, CancellationToken ct) => _inner.SeekAsync(position, ct);
    public Task SetVolumeAsync(int percent, CancellationToken ct) =>
        percent == 13 ? Task.FromException(new IOException("bad")) : _inner.SetVolumeAsync(percent, ct);
    public Task SetMuteAsync(bool mute, CancellationToken ct) => _inner.SetMuteAsync(mute, ct);
    public ValueTask DisposeAsync() => _inner.DisposeAsync();
}

public sealed class ViewModelTests : IAsyncDisposable
{
    [Fact]
    public void An_error_that_a_library_logged_is_not_listed_again()
    {
        var log = new LogBuffer();
        var error = new IOException("no socket");
        log.CreateLogger("Upnp.Ssdp.SsdpPublisher").LogWarning(error, "No SSDP socket");
        log.Report(error);
        Assert.Single(log.Lines);
    }

    [Fact]
    public async Task Only_media_that_stopped_is_called_unplayable()
    {
        var ct = TestContext.Current.CancellationToken;
        await using var control = new MediaRendererControl(new PickyBackend());
        using var transport = new TransportViewModel(control, a => a());
        await control.SetUriAsync(new("http://host/a.mp3"), null, ct);
        await control.PlayAsync(ct);
        await Assert.ThrowsAsync<Upnp.Core.UpnpException>(() => control.SetVolumeAsync(13, ct));
        Assert.True(control.State.Failed);
        Assert.DoesNotContain("cannot be played", transport.Message);
        await Assert.ThrowsAsync<Upnp.Core.UpnpException>(() => control.SetUriAsync(new("http://host/bad"), null, ct));
        Assert.Contains("cannot be played", transport.Message);
    }

    [Fact]
    public async Task A_drag_that_ends_twice_seeks_once()
    {
        var backend = new NullPlaybackBackend();
        var seeks = 0;
        backend.PositionChanged += (_, _) => Interlocked.Increment(ref seeks);
        await using var control = new MediaRendererControl(backend);
        var item = new Upnp.Core.DidlItem("1", "0", "t", "object.item.audioItem",
            [new(new("http://host/a.mp3"), new("http-get", "*", "audio/mpeg", "*"), null, TimeSpan.FromMinutes(1))]);
        await control.SetUriAsync(new("http://host/a.mp3"), Upnp.Core.DidlLiteSerializer.Write([item]),
            TestContext.Current.CancellationToken);
        await control.PlayAsync(TestContext.Current.CancellationToken);
        using var transport = new TransportViewModel(control, a => a());
        transport.BeginSeek();
        var first = transport.EndSeekAsync();
        var second = transport.EndSeekAsync();
        await Task.WhenAll(first, second);
        Assert.Equal(1, seeks);
    }

    [Fact]
    public void An_error_is_logged_once_and_with_its_cause()
    {
        var log = new LogBuffer();
        var error = new IOException("outer", new InvalidOperationException("inner"));
        log.Report(error);
        log.Report(error);
        Assert.Contains("outer ← inner", Assert.Single(log.Lines));
    }

    private const string Metadata =
        """
        <DIDL-Lite xmlns="urn:schemas-upnp-org:metadata-1-0/DIDL-Lite/" xmlns:dc="http://purl.org/dc/elements/1.1/"
          xmlns:upnp="urn:schemas-upnp-org:metadata-1-0/upnp/">
          <item id="1" parentID="0" restricted="1">
            <dc:title>So‮ng</dc:title><upnp:artist>Artist</upnp:artist><upnp:album>Album</upnp:album>
            <upnp:albumArtURI>http://host/art.jpg</upnp:albumArtURI>
            <upnp:class>object.item.audioItem.musicTrack</upnp:class>
            <res protocolInfo="http-get:*:audio/mpeg:*" duration="0:03:00">http://host/a.mp3</res>
          </item>
        </DIDL-Lite>
        """;

    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly MediaRendererControl _control = new(new NullPlaybackBackend());

    public ValueTask DisposeAsync() => _control.DisposeAsync();

    private static async Task WaitAsync(Func<bool> condition)
    {
        for (var i = 0; i < 200 && !condition(); i++) await Task.Delay(10, Ct);
        Assert.True(condition());
    }

    private TransportViewModel Transport() => new(_control, a => a());

    [Fact]
    public async Task Commands_reach_the_control()
    {
        using var transport = Transport();
        Assert.False(transport.HasMedia);
        await _control.SetUriAsync(new("http://host/a.mp3"), Metadata, Ct);
        Assert.True(transport.HasMedia);
        Assert.Equal(180, transport.Duration);

        await transport.PlayPauseCommand.ExecuteAsync(null);
        Assert.Equal(TransportState.Playing, _control.State.Transport);
        Assert.True(transport.IsPlaying);
        await transport.PlayPauseCommand.ExecuteAsync(null);
        Assert.Equal(TransportState.PausedPlayback, _control.State.Transport);
        await transport.StopCommand.ExecuteAsync(null);
        Assert.Equal(TransportState.Stopped, _control.State.Transport);

        transport.Volume = 40;
        await WaitAsync(() => _control.State.Volume == 40);
        await transport.MuteCommand.ExecuteAsync(null);
        Assert.True(_control.State.Mute);
        Assert.True(transport.IsMuted);
    }

    [Fact]
    public async Task A_refused_command_shows_a_message_and_the_next_one_clears_it()
    {
        using var transport = Transport();
        await transport.StopCommand.ExecuteAsync(null);
        Assert.NotEqual("", transport.Message);
        await _control.SetUriAsync(new("http://host/a.mp3"), null, Ct);
        await transport.PlayPauseCommand.ExecuteAsync(null);
        Assert.Equal("", transport.Message);
    }

    [Fact]
    public async Task The_failure_message_goes_when_the_next_track_plays()
    {
        await using var control = new MediaRendererControl(new PickyBackend());
        using var transport = new TransportViewModel(control, a => a());
        await control.SetUriAsync(new("http://host/bad.mp3"), null, Ct);
        await Assert.ThrowsAnyAsync<Exception>(() => control.PlayAsync(Ct));
        Assert.NotEqual("", transport.Message);
        await control.SetUriAsync(new("http://host/good.mp3"), null, Ct);
        await control.PlayAsync(Ct);
        Assert.Equal("", transport.Message);
    }

    [Fact]
    public async Task A_slideshow_goes_through_the_pictures_and_ends_after_the_last()
    {
        var time = new Clock();
        using var transport = new TransportViewModel(_control, a => a(), time: time);
        QueueEntry Picture(string name) => new(new($"http://host/{name}.jpg"),
            new DidlItem(name, "0", name, "object.item.imageItem.photo", []));
        await _control.PlayQueueAsync([Picture("a"), Picture("b")], 0, Ct);
        Assert.True(transport.CanSlide);
        Assert.False(transport.ShowsRepeat);
        await transport.SlideshowCommand.ExecuteAsync(null);
        Assert.True(transport.ShowsRepeat);
        transport.Tick();
        Assert.Equal(1, _control.State.Track);
        time.Seconds += 61;
        transport.Tick();
        // Waits for the skip, which runs behind the commands before it.
        await _control.SetVolumeAsync(50, Ct);
        Assert.Equal(2, _control.State.Track);
        Assert.True(transport.IsSliding);
        await _control.PlayAsync(Ct);
        time.Seconds += 61;
        transport.Tick();
        Assert.False(transport.IsSliding);
    }

    private sealed class Clock : TimeProvider
    {
        public long Seconds;
        public override long TimestampFrequency => 1;
        public override long GetTimestamp() => Seconds;
    }

    [Fact]
    public async Task The_seek_slider_keeps_still_while_dragged_and_seeks_on_release()
    {
        using var transport = Transport();
        await _control.SetUriAsync(new("http://host/a.mp3"), Metadata, Ct);
        await _control.PlayAsync(Ct);
        transport.BeginSeek();
        transport.Position = 90;
        transport.Tick();
        Assert.Equal(90, transport.Position);
        await transport.EndSeekAsync();
        transport.Tick();
        Assert.InRange(transport.Position, 90, 100);
    }

    [Fact]
    public async Task What_plays_is_shown_without_control_characters()
    {
        using var playing = new NowPlayingViewModel(_control, a => a());
        await _control.SetUriAsync(new("http://host/a.mp3"), Metadata, Ct);
        Assert.Equal("Song", playing.Title);
        Assert.Equal("Artist · Album", playing.Details);
        Assert.Equal("http://host/a.mp3", playing.Address);
        Assert.Equal(new Uri("http://host/art.jpg"), playing.Art);
        Assert.False(playing.ShowsVideo);

        await _control.SetUriAsync(new("http://host/films/a%20b.mkv"), null, Ct);
        await _control.PlayAsync(Ct);
        Assert.Equal("a b.mkv", playing.Title);
        Assert.Null(playing.Art);
        Assert.True(playing.ShowsVideo);
    }

    [Fact]
    public async Task The_idle_screen_shows_while_nothing_plays()
    {
        using var playing = new NowPlayingViewModel(_control, a => a());
        Assert.True(playing.IsIdle);
        Assert.False(playing.ShowsCover);

        await _control.SetUriAsync(new("http://host/a.mp3"), Metadata, Ct);
        Assert.True(playing.IsIdle);

        await _control.PlayAsync(Ct);
        Assert.False(playing.IsIdle);
        Assert.True(playing.ShowsCover);

        await _control.PauseAsync(Ct);
        Assert.False(playing.IsIdle);

        await _control.StopAsync(Ct);
        Assert.True(playing.IsIdle);
        Assert.False(playing.ShowsCover);
        Assert.False(playing.ShowsVideo);
    }

    [Fact]
    public void The_status_follows_the_device()
    {
        var renderer = new FakeRenderer();
        using var status = new NetworkStatusViewModel(renderer, a => a());
        Assert.Equal("Living room", status.Name);
        var device = new FakeDevice { Locations = [new("http://[fe80::1]:5001/d.xml"), new("http://192.0.2.1:5000/d.xml")] };
        renderer.Start(device);
        Assert.Equal("192.0.2.1:5000", status.Address);
        Assert.Equal("No controller connected", status.Controllers);
        device.Subscribers = [IPAddress.Parse("192.0.2.7"), IPAddress.Parse("192.0.2.7")];
        device.Change();
        Assert.Equal("Controllers: 192.0.2.7", status.Controllers);
    }

    [Fact]
    public void The_log_stays_bounded()
    {
        using var buffer = new LogBuffer(3);
        using var log = new LogViewModel(buffer, a => a());
        var logger = buffer.CreateLogger("Upnp.Test");
        for (var i = 0; i < 10; i++) logger.Log(LogLevel.Information, default, $"line\n{i}", null, (s, _) => s);
        Assert.Equal(3, log.Lines.Count);
        Assert.EndsWith("Test: line 9", log.Lines[^1]);
    }
}
