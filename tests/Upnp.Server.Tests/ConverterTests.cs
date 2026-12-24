using System.Diagnostics;
using System.Text.Json;
using Upnp.Core;
using Xunit;

namespace Upnp.Server.Tests;

public sealed class ConverterTests : IDisposable
{
    private static CancellationToken Ct => TestContext.Current.CancellationToken;
    private static readonly string Name = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
    private readonly MediaFolder _folder = new();

    public ConverterTests() => Directory.CreateDirectory(_folder.Outside);

    public void Dispose() => _folder.Dispose();

    private string Fake(string folder)
    {
        Directory.CreateDirectory(folder);
        var file = Path.Combine(folder, Name);
        File.WriteAllText(file, "not a program");
        return file;
    }

    [Fact]
    public void The_given_path_wins_then_the_program_folder_then_the_path_variable()
    {
        var program = Path.Combine(_folder.Outside, "program");
        var listed = Path.Combine(_folder.Outside, "listed");
        var given = Fake(Path.Combine(_folder.Outside, "given"));
        var onPath = Fake(listed);

        Assert.Equal(onPath, FFmpegConverter.Locate(null, program, listed));
        var beside = Fake(program);
        Assert.Equal(beside, FFmpegConverter.Locate("", program, listed));
        Assert.Equal(given, FFmpegConverter.Locate(given, program, listed));
        // No other one instead of the one asked for.
        Assert.Null(FFmpegConverter.Locate(given + ".missing", program, listed));
    }

    [Fact]
    public void Relative_path_entries_are_not_searched()
    {
        // Below the current directory: from another drive, as on a build server, there is no relative path to it.
        var relative = "listed-" + Guid.NewGuid().ToString("n");
        Fake(Path.GetFullPath(relative));
        try
        {
            Assert.Null(FFmpegConverter.Locate(null, _folder.Root, relative));
        }
        finally
        {
            Directory.Delete(relative, recursive: true);
        }
    }

    [Fact]
    public void A_file_that_is_no_ffmpeg_is_refused()
    {
        Assert.Null(FFmpegConverter.TryFind(Fake(_folder.Outside), out var problem));
        Assert.NotNull(problem);
    }

    [Fact]
    public void The_description_of_a_file_is_read()
    {
        var source = FFmpegConverter.Parse("""
            Input #0, matroska,webm, from 'x.mkv':
              Duration: 01:02:03.50, start: 0.000000, bitrate: 1 kb/s
              Stream #0:0(eng): Video: h264 (High) (avc1 / 0x31637661), yuv420p(tv, progressive), 1280x720, 25 fps
              Stream #0:1: Audio: ac3, 48000 Hz, 5.1(side), fltp, 448 kb/s
              Stream #0:2: Video: png, rgba(pc), 100x100 (attached pic)
            """);

        Assert.Equal((3723.5, "h264", "yuv420p", "ac3"),
            (source!.Seconds, source.VideoCodec, source.PixelFormat, source.AudioCodec));
        Assert.Equal([""], source.Languages);
        Assert.True(source!.SilentInBrowsers);
        Assert.Null(FFmpegConverter.Parse("x: Invalid data found when processing input"));
    }

    [Theory]
    [InlineData("h264", "alac", true)]
    [InlineData("h264", "mp2", true)]
    [InlineData("h264", "aac", false)]
    [InlineData("h264", null, false)]
    [InlineData(null, "ac3", true)]
    [InlineData(null, "alac", false)]
    public void Sound_that_would_stay_silent_is_converted(string? video, string? audio, bool silent) =>
        Assert.Equal(silent, new ConversionSource(1, video, null, audio).SilentInBrowsers);

    [Fact]
    public void A_fitting_picture_is_copied_any_other_is_encoded()
    {
        var copied = FFmpegConverter.Arguments("f", new(10, "h264", "yuv420p", "ac3"), 5);
        var encoded = FFmpegConverter.Arguments("f", new(10, "hevc", "yuv420p10le", "ac3"), 0);
        var sound = FFmpegConverter.Arguments("f", new(10, null, null, "dts"), 0);

        Assert.Contains("copy", copied);
        Assert.Contains("-noaccurate_seek", copied);
        Assert.Contains("libx264", encoded);
        Assert.DoesNotContain("-ss", encoded);
        Assert.DoesNotContain("0:V:0", sound);
        Assert.Contains("-protocol_whitelist", sound);
    }

    [Fact]
    public void Every_sound_track_is_listed_and_the_chosen_one_is_converted()
    {
        var source = FFmpegConverter.Parse("""
              Duration: 00:00:10.00, start: 0.000000
              Stream #0:0: Video: h264, yuv420p, 640x480
              Stream #0:1(ger): Audio: ac3, 48000 Hz
              Stream #0:2[0x1100](eng): Audio: dts, 48000 Hz
            """)!;

        Assert.Equal(["ger", "eng"], source.Languages);
        Assert.Contains("0:a:1?", FFmpegConverter.Arguments("f", source, 0, 1));
    }

    [Fact]
    public async Task A_picture_larger_than_full_hd_is_scaled_down_when_encoded()
    {
        var converter = FFmpegConverter.TryFind(null, out _);
        Assert.SkipWhen(converter is null, "No ffmpeg with libx264.");
        foreach (var (made, expected) in new[] { ("2560x1440", "1920x1080"), ("1440x2560", "1080x1920"), ("322x242", "322x242") })
        {
            var file = await Make(converter!, $"{made}.avi", "-f", "lavfi", "-i", $"testsrc2=size={made}:duration=0.2",
                "-c:v", "mpeg4");
            var source = await converter!.ProbeAsync(file, Ct);
            using var process = converter.Convert(file, source!, 0);
            var converted = Path.Combine(_folder.Root, $"{made}.mp4");
            await using (var target = System.IO.File.Create(converted))
                await process.StandardOutput.BaseStream.CopyToAsync(target, Ct);

            using var read = Process.Start(new ProcessStartInfo(converter.Path, ["-hide_banner", "-i", converted])
                { RedirectStandardError = true })!;
            Assert.Contains($" {expected}", await read.StandardError.ReadToEndAsync(Ct));
        }
    }

    [Theory]
    [InlineData("p.jpg", "image/jpeg")]
    [InlineData("p.png", "image/png")]
    [InlineData("p%03d.jpg", "image/jpeg")]
    public async Task A_photo_has_a_small_picture_when_ffmpeg_is_installed(string name, string mime)
    {
        var converter = FFmpegConverter.TryFind(null, out _);
        Assert.SkipWhen(converter is null, "No ffmpeg with libx264.");
        var made = await Make(converter!, mime == "image/png" ? "made.png" : "made.jpg", "-f", "lavfi", "-i",
            "testsrc2=size=1600x1200", "-frames:v", "1");
        var file = Path.Combine(_folder.Root, name);
        System.IO.File.Move(made, file);

        var picture = await converter!.PhotoThumbnailAsync(file, mime, Ct);

        Assert.Equal([0xFF, 0xD8], picture![..2]);
        Assert.True(picture.Length < new FileInfo(file).Length);
    }

    private async Task<string> Make(FFmpegConverter converter, string name, params string[] arguments)
    {
        Directory.CreateDirectory(_folder.Root);
        var file = Path.Combine(_folder.Root, name);
        using var make = Process.Start(new ProcessStartInfo(converter.Path, ["-v", "error", "-y", .. arguments, file]))!;
        await make.WaitForExitAsync(Ct);
        return file;
    }

    [Fact]
    public void Only_two_conversions_run_and_a_viewer_replaces_its_own()
    {
        var conversions = new Conversions();
        var first = conversions.Start("a", Sleeper);
        using var second = conversions.Start("b", Sleeper);

        Assert.True(conversions.Busy("c"));
        Assert.False(conversions.Busy("a"));
        Assert.Null(conversions.Start("c", Sleeper));
        using var again = conversions.Start("a", Sleeper);
        Assert.NotNull(again);
        // The replaced one ends without taking its successor's place.
        first!.Dispose();
        Assert.True(conversions.Busy("c"));
        again.Dispose();
        Assert.False(conversions.Busy("c"));
    }

    [Fact]
    public void Closing_ends_what_runs_and_starts_nothing_more()
    {
        var conversions = new Conversions();
        Process? process = null;
        using var stream = conversions.Start("a", () => process = Sleeper());

        conversions.Close();

        Assert.True(process!.WaitForExit(TimeSpan.FromSeconds(5)));
        Assert.Null(conversions.Start("b", Sleeper));
        Assert.True(conversions.Ending.IsCancellationRequested);
    }

    [Fact]
    public async Task A_video_has_a_thumbnail_when_ffmpeg_is_installed()
    {
        var converter = FFmpegConverter.TryFind(null, out _);
        Assert.SkipWhen(converter is null, "No ffmpeg with libx264.");
        var file = Path.Combine(_folder.Root, "a.avi");
        Directory.CreateDirectory(_folder.Root);
        using (var make = Process.Start(new ProcessStartInfo(converter!.Path,
            ["-v", "error", "-f", "lavfi", "-i", "testsrc2=size=320x240:duration=4", "-c:v", "mpeg4", file]))!)
            await make.WaitForExitAsync(Ct);

        var source = await converter.ProbeAsync(file, Ct);
        var picture = await converter.ThumbnailAsync(file, source!, Ct);

        Assert.Equal([0xFF, 0xD8], picture![..2]);
    }

    private static Process Sleeper()
    {
        var start = OperatingSystem.IsWindows()
            ? new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "PING.EXE"), "-n 30 127.0.0.1")
            : new ProcessStartInfo("/bin/sleep", "30");
        start.RedirectStandardOutput = true;
        return Process.Start(start)!;
    }

    [Fact]
    public async Task A_file_is_converted_when_ffmpeg_is_installed()
    {
        var converter = FFmpegConverter.TryFind(null, out _);
        Assert.SkipWhen(converter is null, "No ffmpeg with libx264.");
        // A second of silence.
        var wave = new byte[44 + 16000];
        "RIFF"u8.CopyTo(wave);
        BitConverter.GetBytes(wave.Length - 8).CopyTo(wave, 4);
        "WAVEfmt "u8.CopyTo(wave.AsSpan(8));
        BitConverter.GetBytes(16).CopyTo(wave, 16);
        BitConverter.GetBytes((short)1).CopyTo(wave, 20);
        BitConverter.GetBytes((short)1).CopyTo(wave, 22);
        BitConverter.GetBytes(8000).CopyTo(wave, 24);
        BitConverter.GetBytes(16000).CopyTo(wave, 28);
        BitConverter.GetBytes((short)2).CopyTo(wave, 32);
        BitConverter.GetBytes((short)16).CopyTo(wave, 34);
        "data"u8.CopyTo(wave.AsSpan(36));
        BitConverter.GetBytes(16000).CopyTo(wave, 40);
        _folder.File("silence.wav", wave);
        var library = new FolderLibrary(new() { Folders = { _folder.Root } });
        await library.ScanAsync(Ct);
        var web = new WebLibrary(library, new NoPages(), converter);
        var folder = "folders";
        DidlObject entry;
        do
        {
            entry = (await library.GetChildrenAsync(folder, 0, 10, [], Ct)).Objects[0];
            folder = entry.Id;
        } while (entry is DidlContainer);
        var query = new Dictionary<string, string> { ["id"] = entry.Id, ["viewer"] = "v" };

        var info = await web.GetAsync("api/info", query, Ct);
        Assert.Equal(1, JsonDocument.Parse(info!.Body).RootElement.GetProperty("seconds").GetDouble(), 1);
        var content = await web.GetAsync("api/stream", query, Ct);
        await using var stream = await content!.Open!(Ct);
        var converted = new MemoryStream();
        await stream!.CopyToAsync(converted, Ct);

        Assert.Equal("audio/mp4", content.ContentType);
        Assert.Equal("ftyp"u8.ToArray(), converted.ToArray()[4..8]);
    }
}
