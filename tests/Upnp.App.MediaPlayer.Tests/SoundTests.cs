using System.Diagnostics;
using System.Net;
using System.Net.Sockets;
using Upnp.App.MediaPlayer;
using Upnp.App.MediaPlayer.Views;
using Xunit;

namespace Upnp.App.MediaPlayer.Tests;

public sealed class SoundTests
{
    [Theory]
    [InlineData(1000, 44100)]
    [InlineData(100, 48000)]
    [InlineData(8000, 44100)]
    public void A_sine_at_full_scale_fills_its_band_alone(int frequency, int rate)
    {
        var samples = Enumerable.Range(0, Spectrum.Samples)
            .Select(i => (float)Math.Sin(2 * Math.PI * frequency * i / rate)).ToArray();
        var levels = new float[Spectrum.Bands];

        Spectrum.Levels(samples, rate, levels);

        var band = (int)(Math.Log(frequency / 40.0) / Math.Log(16000 / 40.0) * Spectrum.Bands);
        Assert.InRange(levels[band], .95f, 1f);
        Assert.All(Enumerable.Range(0, Spectrum.Bands).Where(b => Math.Abs(b - band) > 2), b => Assert.True(levels[b] < .3f));
    }

    [Fact]
    public void Bars_sink_by_time_and_the_rows_keep_what_was()
    {
        var motion = new SpectrumMotion();
        var loud = Enumerable.Repeat(1f, Spectrum.Bands).ToArray();
        var quiet = new float[Spectrum.Bands];

        motion.Step(loud, .1);
        motion.Step(quiet, .1);

        Assert.InRange(motion.Bars[0], .83f, .85f);
        Assert.Equal(1f, motion.Peaks[0]);
        Assert.Equal(1f, motion.Row(1, 0));
    }

    [Fact]
    public void Only_pictures_that_keep_coming_late_are_too_slow()
    {
        var fine = new Pace();
        var slow = new Pace();
        for (var i = 0; i < 200; i++)
        {
            // A window that was away counts for nothing.
            fine.Add(i == 50 ? 60_000 : 47);
            slow.Add(90);
        }

        Assert.False(fine.Slow);
        Assert.True(slow.Slow);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task The_levels_are_those_of_the_place_that_plays_when_libvlc_and_ffmpeg_are_installed(bool seekable,
        bool fromTheStart)
    {
        var folder = Directory.CreateTempSubdirectory("sharpupnp-sound").FullName;
        try
        {
            var file = Path.Combine(folder, "beeps.mp3");
            // A tenth of a second of sound at the start of every second.
            Ffmpeg("-f", "lavfi", "-i", "aevalsrc='0.8*sin(2*PI*1000*t)*lt(mod(t,1),0.1)':d=40:s=44100", "-ac", "1", file);
            LibVlcPlaybackBackend backend;
            try
            {
                backend = new("--vout=dummy", "--aout=dummy", "--intf=dummy");
            }
            catch (LibVlcMissingException)
            {
                Assert.Skip("libvlc is not installed");
                return;
            }
            await using var player = backend;
            var ct = TestContext.Current.CancellationToken;
            using var server = new SoundServer(await File.ReadAllBytesAsync(file, ct), seekable);
            if (fromTheStart) player.Analyse = true;
            await player.LoadAsync(server.Address, null, ct);
            await player.PlayAsync(ct);
            if (!fromTheStart)
            {
                // Switched on while the station plays: there are levels, their time is only near.
                await Task.Delay(3000, ct);
                player.Analyse = true;
                var levels = new float[Spectrum.Bands];
                var loud = 0;
                for (var i = 0; i < 300; i++)
                {
                    if (player.TryLevels(levels) && levels.Max() > .7f) loud++;
                    await Task.Delay(15, ct);
                }
                Assert.True(loud > 0, "no levels after switching on while playing");
                return;
            }

            Check("start", await OnsetsAsync(player, 7));
            if (!seekable) return;
            await player.PauseAsync(ct);
            await Task.Delay(1500, ct);
            await player.PlayAsync(ct);
            Check("after a pause", await OnsetsAsync(player, 5));
            await player.SeekAsync(TimeSpan.FromSeconds(20.5), ct);
            await Task.Delay(1000, ct);
            Check("after a jump", await OnsetsAsync(player, 8));
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Theory]
    [InlineData("audio/mpeg")]
    // Not every server names sound as such.
    [InlineData("application/octet-stream")]
    public async Task A_station_that_sends_ahead_loses_no_sound_when_libvlc_and_ffmpeg_are_installed(string type)
    {
        var folder = Directory.CreateTempSubdirectory("sharpupnp-station").FullName;
        try
        {
            var file = Path.Combine(folder, "tone.mp3");
            Ffmpeg("-f", "lavfi", "-i", "sine=frequency=1000:duration=40", "-ac", "1", file);
            LibVlcPlaybackBackend backend;
            try
            {
                backend = new("--vout=dummy", "--aout=dummy", "--intf=dummy");
            }
            catch (LibVlcMissingException)
            {
                Assert.Skip("libvlc is not installed");
                return;
            }
            await using var player = backend;
            var ct = TestContext.Current.CancellationToken;
            // As a radio server does on connecting: half a minute at once.
            using var server = new SoundServer(await File.ReadAllBytesAsync(file, ct), false, ahead: 30, type: type);
            await player.LoadAsync(server.Address, null, ct);
            await player.PlayAsync(ct);
            await Task.Delay(8000, ct);

            var lost = player.Player.Media!.Statistics.LostAudioBuffers;
            Assert.True(lost < 50, $"{lost} buffers lost");
            Assert.InRange(player.Position.TotalSeconds, 5, 11);

            // And it goes on after a pause.
            await player.PauseAsync(ct);
            await Task.Delay(2000, ct);
            var paused = player.Position.TotalSeconds;
            await player.PlayAsync(ct);
            await Task.Delay(4000, ct);
            Assert.InRange(player.Position.TotalSeconds - paused, 2, 6);
            Assert.True(player.Player.Media!.Statistics.LostAudioBuffers < 50);
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    [Fact]
    public async Task A_station_that_stalls_is_heard_again_when_libvlc_and_ffmpeg_are_installed()
    {
        var folder = Directory.CreateTempSubdirectory("sharpupnp-stall").FullName;
        try
        {
            var file = Path.Combine(folder, "tone.mp3");
            Ffmpeg("-f", "lavfi", "-i", "sine=frequency=1000:duration=40", "-ac", "1", file);
            LibVlcPlaybackBackend backend;
            try
            {
                backend = new("--vout=dummy", "--aout=dummy", "--intf=dummy");
            }
            catch (LibVlcMissingException)
            {
                Assert.Skip("libvlc is not installed");
                return;
            }
            await using var player = backend;
            var ct = TestContext.Current.CancellationToken;
            // Little ahead, and after six seconds nothing for four.
            using var server = new SoundServer(await File.ReadAllBytesAsync(file, ct), false, stall: 4);
            player.Analyse = true;
            await player.LoadAsync(server.Address, null, ct);
            await player.PlayAsync(ct);
            await Task.Delay(14_000, ct);

            var position = player.Position.TotalSeconds;
            var levels = new float[Spectrum.Bands];
            var loud = 0;
            for (var i = 0; i < 100; i++)
            {
                if (player.TryLevels(levels) && levels.Max() > .5f) loud++;
                await Task.Delay(40, ct);
            }
            Assert.InRange(player.Position.TotalSeconds - position, 2.5, 6);
            Assert.True(loud > 50, $"levels in {loud} of 100");
        }
        finally
        {
            Directory.Delete(folder, recursive: true);
        }
    }

    private static void Check(string when, List<double> offsets)
    {
        var text = $"{when}: {string.Join(" ", offsets.Select(o => o.ToString("0.00")))}";
        TestContext.Current.TestOutputHelper!.WriteLine(text);
        Assert.True(offsets.Count >= 2, text);
        Assert.All(offsets, o => Assert.True(Math.Abs(o) < .25, text));
    }

    // Where the levels jump up, measured from the whole second of the player's own place.
    private static async Task<List<double>> OnsetsAsync(LibVlcPlaybackBackend player, int seconds)
    {
        var offsets = new List<double>();
        var levels = new float[Spectrum.Bands];
        var since = Stopwatch.StartNew();
        var position = player.Position;
        var told = Stopwatch.StartNew();
        var loud = true;
        while (since.Elapsed.TotalSeconds < seconds)
        {
            if (player.Position != position) (position, told) = (player.Position, Stopwatch.StartNew());
            var now = position.TotalSeconds + Math.Min(.5, told.Elapsed.TotalSeconds);
            if (player.TryLevels(levels))
            {
                var on = levels.Max() > .7f;
                if (on && !loud) offsets.Add(now - Math.Round(now));
                loud = on;
            }
            await Task.Delay(15, TestContext.Current.CancellationToken);
        }
        return offsets;
    }

    private static void Ffmpeg(params string[] arguments)
    {
        var start = new ProcessStartInfo("ffmpeg") { RedirectStandardError = true };
        foreach (var argument in (string[])["-v", "error", "-y", .. arguments]) start.ArgumentList.Add(argument);
        try
        {
            using var process = Process.Start(start)!;
            var error = process.StandardError.ReadToEnd();
            process.WaitForExit();
            Assert.True(process.ExitCode == 0, error);
        }
        catch (System.ComponentModel.Win32Exception)
        {
            Assert.Skip("ffmpeg is not installed");
        }
    }

    // With ranges and a length, or as a radio station: neither, and no faster than it plays.
    private sealed class SoundServer : IDisposable
    {
        private readonly HttpListener _listener = new();

        public SoundServer(byte[] sound, bool seekable, int ahead = 2, int stall = 0, string type = "audio/mpeg")
        {
            var probe = new TcpListener(IPAddress.Loopback, 0);
            probe.Start();
            var port = ((IPEndPoint)probe.LocalEndpoint).Port;
            probe.Stop();
            Address = new($"http://127.0.0.1:{port}/sound.mp3");
            _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
            _listener.Start();
            _ = ServeAsync(sound, seekable, ahead, stall, type);
        }

        public Uri Address { get; }

        public void Dispose() => _listener.Close();

        private async Task ServeAsync(byte[] sound, bool seekable, int ahead, int stall, string type)
        {
            while (_listener.IsListening)
            {
                try
                {
                    var context = await _listener.GetContextAsync();
                    _ = SendAsync(context, sound, seekable, ahead, stall, type);
                }
                catch (Exception e) when (e is HttpListenerException or ObjectDisposedException)
                {
                    return;
                }
            }
        }

        private static async Task SendAsync(HttpListenerContext context, byte[] sound, bool seekable, int ahead,
            int stall, string type)
        {
            try
            {
                var response = context.Response;
                response.ContentType = type;
                if (seekable)
                {
                    var start = 0;
                    if (context.Request.Headers["Range"] is { } range && range.StartsWith("bytes=", StringComparison.Ordinal))
                    {
                        start = int.Parse(range[6..].Split('-')[0]);
                        response.StatusCode = 206;
                        response.AddHeader("Content-Range", $"bytes {start}-{sound.Length - 1}/{sound.Length}");
                    }
                    response.ContentLength64 = sound.Length - start;
                    await response.OutputStream.WriteAsync(sound.AsMemory(start));
                }
                else
                {
                    response.SendChunked = true;
                    // Some seconds ahead at once, then as fast as it plays.
                    var second = sound.Length / 40;
                    for (var at = 0; at < sound.Length; at += second / 4)
                    {
                        await response.OutputStream.WriteAsync(sound.AsMemory(at, Math.Min(second / 4, sound.Length - at)));
                        if (at > ahead * second) await Task.Delay(250);
                        // Once, six seconds of sound in.
                        if (stall > 0 && at > 8 * second)
                        {
                            await Task.Delay(stall * 1000);
                            stall = 0;
                        }
                    }
                }
                response.Close();
            }
            catch (Exception e) when (e is HttpListenerException or IOException or ObjectDisposedException
                or InvalidOperationException)
            {
                // The player hung up.
            }
        }
    }
}
