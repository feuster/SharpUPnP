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

public sealed class ViewModelTests : IAsyncDisposable
{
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
        Assert.Equal("a b.mkv", playing.Title);
        Assert.Null(playing.Art);
        Assert.True(playing.ShowsVideo);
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
