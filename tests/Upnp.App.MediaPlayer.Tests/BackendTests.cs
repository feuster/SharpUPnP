using System.Net;
using System.Net.Sockets;
using Upnp.Client;
using Xunit;

namespace Upnp.App.MediaPlayer.Tests;

/// <summary>A loopback server with a silent WAV and a redirect to the same WAV as a local file.</summary>
internal sealed class MediaStub : IDisposable
{
    private readonly HttpListener _listener = new();
    private readonly string _local = Path.GetTempFileName();

    public MediaStub(TimeSpan length)
    {
        var port = FreePort();
        Base = new($"http://127.0.0.1:{port}/");
        _listener.Prefixes.Add(Base.AbsoluteUri);
        _listener.Start();
        var wav = Wav(length);
        File.WriteAllBytes(_local, wav);
        _ = ServeAsync(wav, Wav(TimeSpan.FromSeconds(60)));
    }

    public Uri Base { get; }

    public void Dispose()
    {
        _listener.Close();
        File.Delete(_local);
    }

    private static int FreePort()
    {
        var probe = new TcpListener(IPAddress.Loopback, 0);
        probe.Start();
        var port = ((IPEndPoint)probe.LocalEndpoint).Port;
        probe.Stop();
        return port;
    }

    private static byte[] Wav(TimeSpan length)
    {
        const int Rate = 8000;
        var data = (int)(length.TotalSeconds * Rate) * 2;
        using var buffer = new MemoryStream();
        using var writer = new BinaryWriter(buffer);
        writer.Write("RIFF"u8);
        writer.Write(36 + data);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(Rate);
        writer.Write(Rate * 2);
        writer.Write((short)2);
        writer.Write((short)16);
        writer.Write("data"u8);
        writer.Write(data);
        writer.Write(new byte[data]);
        return buffer.ToArray();
    }

    private async Task ServeAsync(byte[] wav, byte[] longWav)
    {
        while (_listener.IsListening)
        {
            try
            {
                var context = await _listener.GetContextAsync();
                var response = context.Response;
                switch (context.Request.Url!.AbsolutePath)
                {
                    case "/a.wav" or "/silent.m4a":
                        var m4a = context.Request.Url.AbsolutePath.EndsWith(".m4a");
                        var body = m4a ? await File.ReadAllBytesAsync(Path.Combine(AppContext.BaseDirectory, "Media", "silent.m4a")) : wav;
                        var start = 0;
                        if (context.Request.Headers["Range"] is { } range && range.StartsWith("bytes="))
                        {
                            start = int.Parse(range[6..].Split('-')[0]);
                            response.StatusCode = 206;
                            response.AddHeader("Content-Range", $"bytes {start}-{body.Length - 1}/{body.Length}");
                        }
                        response.ContentType = m4a ? "audio/mp4" : "audio/wav";
                        response.AddHeader("Accept-Ranges", "bytes");
                        response.ContentLength64 = body.Length - start;
                        await response.OutputStream.WriteAsync(body.AsMemory(start));
                        break;
                    case "/silent.mp3":
                        var mp3 = await File.ReadAllBytesAsync(
                            Path.Combine(AppContext.BaseDirectory, "Media", "silent.mp3"));
                        response.ContentType = "audio/mpeg";
                        response.ContentLength64 = mp3.Length;
                        await response.OutputStream.WriteAsync(mp3);
                        break;
                    // Radio: the broadcast is joined in the middle of a frame.
                    case "/radio" or "/noise":
                        var sound = await File.ReadAllBytesAsync(
                            Path.Combine(AppContext.BaseDirectory, "Media", "silent.mp3"));
                        var audio = 10 + (sound[6] << 21 | sound[7] << 14 | sound[8] << 7 | sound[9]);
                        var live = context.Request.Url.AbsolutePath == "/radio"
                            ? sound[(audio + 100)..]
                            : System.Text.Encoding.UTF8.GetBytes(new string('x', 20_000));
                        response.ContentType = "audio/mpeg";
                        response.ContentLength64 = live.Length;
                        await response.OutputStream.WriteAsync(live);
                        break;
                    // A playlist behind an empty ID3 tag: LibVLC skips the tag before it picks a reader.
                    case "/tagged.m3u8":
                        byte[] tagged =
                        [
                            .. "ID3"u8, 3, 0, 0, 0, 0, 0, 0,
                            .. System.Text.Encoding.UTF8.GetBytes(
                                "#EXTM3U\n#EXT-X-TARGETDURATION:4\n#EXTINF:4,\n" + new Uri(_local).AbsoluteUri
                                + "\n#EXT-X-ENDLIST\n"),
                        ];
                        response.ContentType = "audio/mpeg";
                        response.ContentLength64 = tagged.Length;
                        await response.OutputStream.WriteAsync(tagged);
                        break;
                    // Too long for LibVLC to hold as a whole, so a seek asks the server.
                    case "/norange.wav":
                        var hour = Wav(TimeSpan.FromMinutes(60));
                        response.ContentType = "audio/wav";
                        response.ContentLength64 = hour.Length;
                        await response.OutputStream.WriteAsync(hour);
                        break;
                    // Ten seconds of sound, then the connection drops or falls silent; it cannot be taken up again.
                    case "/drops.wav" or "/stalls.wav":
                        if (context.Request.Headers["Range"] is not null)
                        {
                            response.StatusCode = 404;
                            break;
                        }
                        response.ContentType = "audio/wav";
                        response.ContentLength64 = longWav.Length;
                        await response.OutputStream.WriteAsync(longWav.AsMemory(0, 160_000));
                        await response.OutputStream.FlushAsync();
                        if (context.Request.Url.AbsolutePath == "/drops.wav")
                        {
                            _ = Task.Delay(1500).ContinueWith(_ => response.Abort(), TaskScheduler.Default);
                        }
                        // Kept open and silent until the listener closes.
                        continue;
                    // A known signature and nothing behind it.
                    case "/broken.wav":
                        byte[] junk = [.. "RIFF"u8, .. new byte[4000]];
                        response.ContentLength64 = junk.Length;
                        await response.OutputStream.WriteAsync(junk);
                        break;
                    case "/redirect":
                        response.StatusCode = 302;
                        response.RedirectLocation = new Uri(_local).AbsoluteUri;
                        break;
                    case "/list.m3u" or "/list.m3u8":
                        var list = System.Text.Encoding.UTF8.GetBytes(
                            "#EXTM3U\n#EXT-X-TARGETDURATION:4\n#EXTINF:4,\n" + new Uri(_local).AbsoluteUri
                            + "\n#EXT-X-ENDLIST\n");
                        response.ContentType = "audio/x-mpegurl";
                        response.ContentLength64 = list.Length;
                        await response.OutputStream.WriteAsync(list);
                        break;
                    default:
                        response.StatusCode = 404;
                        break;
                }
                response.Close();
            }
            catch (Exception e) when (e is HttpListenerException or IOException or ObjectDisposedException)
            {
                // VLC closes connections as it likes.
            }
        }
    }
}

public sealed class BackendTests : IAsyncLifetime
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private readonly MediaStub _media = new(TimeSpan.FromSeconds(4));
    private LibVlcPlaybackBackend? _backend;
    private readonly List<PlaybackState> _states = [];

    public ValueTask InitializeAsync()
    {
        try
        {
            _backend = new("--vout=dummy", "--aout=dummy", "--intf=dummy");
            _backend.StateChanged += (_, e) =>
            {
                lock (_states) _states.Add(e.State);
            };
        }
        catch (LibVlcMissingException)
        {
            Assert.Skip("libvlc is not installed");
        }
        return ValueTask.CompletedTask;
    }

    public async ValueTask DisposeAsync()
    {
        if (_backend is not null) await _backend.DisposeAsync();
        _media.Dispose();
    }

    private bool Has(PlaybackState state)
    {
        lock (_states) return _states.Contains(state);
    }

    private static async Task WaitAsync(Func<bool> condition)
    {
        for (var i = 0; i < 400 && !condition(); i++) await Task.Delay(25, Ct);
        Assert.True(condition());
    }

    private async Task StartAsync(string path)
    {
        await _backend!.LoadAsync(new(_media.Base, path), null, Ct);
        await _backend.PlayAsync(Ct).WaitAsync(TimeSpan.FromSeconds(15), Ct);
    }

    [Fact]
    public async Task Plays_pauses_seeks_and_ends()
    {
        var positions = 0;
        _backend!.PositionChanged += (_, _) => Interlocked.Increment(ref positions);
        await StartAsync("a.wav");
        await WaitAsync(() => _backend.Duration is { TotalSeconds: > 3.5 and < 4.5 });
        await WaitAsync(() => _backend.Position > TimeSpan.Zero && Volatile.Read(ref positions) > 0);

        await _backend.PauseAsync(Ct);
        await Task.Delay(300, Ct);
        var paused = _backend.Position;
        await Task.Delay(500, Ct);
        Assert.Equal(paused, _backend.Position);

        await _backend.SeekAsync(TimeSpan.FromSeconds(3), Ct);
        await _backend.PlayAsync(Ct);
        await WaitAsync(() => Has(PlaybackState.Ended));

        // Once more after the end.
        await StartAsync("a.wav");
        await _backend.StopAsync(Ct);
        Assert.Equal(TimeSpan.Zero, _backend.Position);
    }

    // LibVLC's own MP4 reader reports no time for sound that does not come from a file.
    [Fact]
    public async Task The_position_of_an_mp4_song_moves()
    {
        await StartAsync("silent.m4a");
        await WaitAsync(() => _backend!.Position > TimeSpan.FromSeconds(2));
    }

    // gain = 10^(10 · log2(p) / 20); LibVLC amplifies by the cube of what it is given.
    [Theory]
    [InlineData(0, 0)]
    [InlineData(10, 28)]
    [InlineData(25, 46)]
    [InlineData(50, 68)]
    [InlineData(100, 100)]
    public void The_volume_follows_hearing(int percent, int given)
    {
        Assert.Equal(given, LibVlcPlaybackBackend.VlcVolume(percent));
        var wanted = percent == 0 ? 0 : Math.Pow(10, 10 * Math.Log2(percent / 100.0) / 20);
        Assert.Equal(wanted, Math.Pow(given / 100.0, 3), 0.01);
    }

    [Fact]
    public async Task Radio_joined_inside_a_frame_plays()
    {
        await StartAsync("radio");
        await WaitAsync(() => _backend!.Position > TimeSpan.FromSeconds(1));
        Assert.False(Has(PlaybackState.Failed));
    }

    [Fact]
    public async Task Text_called_mpeg_is_refused() =>
        await Assert.ThrowsAsync<IOException>(() => StartAsync("noise"));

    [Fact]
    public async Task Play_right_after_pause_goes_on()
    {
        await StartAsync("a.wav");
        await WaitAsync(() => _backend!.Position > TimeSpan.FromSeconds(1));
        await _backend!.PauseAsync(Ct);
        await _backend.PlayAsync(Ct).WaitAsync(TimeSpan.FromSeconds(5), Ct);
        Assert.True(_backend.Position >= TimeSpan.FromSeconds(1));
    }

    [Fact]
    public async Task A_tagged_mp3_plays()
    {
        await StartAsync("silent.mp3");
        await WaitAsync(() => _backend!.Position > TimeSpan.FromSeconds(1));
        Assert.False(Has(PlaybackState.Failed));
    }

    [Theory]
    [InlineData("drops.wav")]
    [InlineData("stalls.wav")]
    [InlineData("broken.wav")]
    public async Task What_breaks_off_counts_as_failed(string path)
    {
        try
        {
            await StartAsync(path);
        }
        catch (IOException)
        {
            return;
        }
        // A silent connection is only given up after a while.
        for (var i = 0; i < 1600 && !Has(PlaybackState.Failed) && !Has(PlaybackState.Ended); i++)
            await Task.Delay(25, Ct);
        Assert.True(Has(PlaybackState.Failed));
        Assert.False(Has(PlaybackState.Ended));
    }

    [Fact]
    public async Task A_seek_the_server_cannot_serve_does_not_end_the_track()
    {
        await StartAsync("norange.wav");
        await WaitAsync(() => _backend!.Position > TimeSpan.Zero);
        await _backend!.SeekAsync(TimeSpan.FromMinutes(50), Ct);
        await Task.Delay(3000, Ct);
        Assert.False(Has(PlaybackState.Ended));
        Assert.False(Has(PlaybackState.Failed));
    }

    [Fact]
    public async Task A_seek_before_play_starts_there()
    {
        await _backend!.LoadAsync(new(_media.Base, "a.wav"), null, Ct);
        await _backend.SeekAsync(TimeSpan.FromSeconds(2), Ct);
        await _backend.PlayAsync(Ct);
        await WaitAsync(() => _backend.Position >= TimeSpan.FromSeconds(2));
    }

    [Theory]
    [InlineData("missing.wav")]
    [InlineData("redirect")]
    public async Task What_cannot_be_played_fails_and_the_next_track_plays(string path)
    {
        await Assert.ThrowsAsync<IOException>(() => StartAsync(path));
        await StartAsync("a.wav");
        await WaitAsync(() => _backend!.Duration is not null);
    }

    [Theory]
    [InlineData("list.m3u")]
    [InlineData("list.m3u8")]
    [InlineData("tagged.m3u8")]
    public async Task A_playlist_does_not_lead_to_local_files(string path)
    {
        try
        {
            await StartAsync(path);
        }
        catch (IOException)
        {
        }
        await Task.Delay(2000, Ct);
        Assert.Null(_backend!.Duration);
        await StartAsync("a.wav");
    }

    [Fact]
    public async Task Only_web_media_is_opened() =>
        await Assert.ThrowsAsync<IOException>(() => _backend!.LoadAsync(new("file:///etc/hostname"), null, Ct));

    [Fact]
    public async Task Volume_and_mute_are_kept()
    {
        var changes = 0;
        _backend!.VolumeChanged += (_, _) => changes++;
        await _backend.SetVolumeAsync(30, Ct);
        await _backend.SetMuteAsync(true, Ct);
        await StartAsync("a.wav");
        Assert.Equal((30, true, 2), (_backend.Volume, _backend.Mute, changes));
    }
}
