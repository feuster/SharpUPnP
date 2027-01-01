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
    public void Low_load_unless_bandwidth_is_to_be_saved()
    {
        ConversionSource hevc = new(10, "hevc", "yuv420p10le", "ac3"), h264 = new(10, "h264", "yuv420p", "ac3");
        var light = FFmpegConverter.Arguments("f", hevc, 0);
        var balanced = FFmpegConverter.Arguments("f", hevc, 0, mode: ConversionMode.Balanced);
        var small = FFmpegConverter.Arguments("f", hevc, 0, mode: ConversionMode.Small);
        static string After(List<string> arguments, string name) => arguments[arguments.IndexOf(name) + 1];

        Assert.Equal(("superfast", "25"), (After(balanced, "-preset"), After(balanced, "-crf")));
        Assert.Contains("-hwaccel", balanced);

        Assert.Contains("ultrafast", light);
        Assert.True(light.IndexOf("-hwaccel") >= 0 && light.IndexOf("-hwaccel") < light.IndexOf("-i"));
        Assert.Contains("veryfast", small);
        Assert.DoesNotContain("-hwaccel", small);
        // Nothing is decoded for a picture that is copied, nor for sound alone.
        Assert.DoesNotContain("-hwaccel", FFmpegConverter.Arguments("f", h264, 0));
        Assert.DoesNotContain("-hwaccel", FFmpegConverter.Arguments("f", new(10, null, null, "dts"), 0));
    }

    [Theory]
    [InlineData("Balanced", ConversionMode.Balanced)]
    [InlineData("small", ConversionMode.Small)]
    [InlineData("1", null)]
    [InlineData("", null)]
    [InlineData(null, null)]
    public void A_mode_is_known_by_its_name_only(string? name, ConversionMode? mode) =>
        Assert.Equal(mode, FFmpegConverter.ParseMode(name));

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
    public void Chapters_are_read_with_their_names()
    {
        var source = FFmpegConverter.Parse("""
              Duration: 00:20:00.00, start: 0.000000
              Chapters:
                Chapter #0:0: start 0.000000, end 300.500000
                  Metadata:
                    title           : Intro
                Chapter #0:1: start 300.500000, end 1200.000000
              Stream #0:0: Video: h264, yuv420p
                  Metadata:
                    title           : The picture
            """);

        Assert.Equal([new Chapter(0, "Intro"), new Chapter(300.5)], source!.Chapters);
    }

    [Fact]
    public async Task A_place_of_a_film_has_a_picture_of_its_own_when_ffmpeg_is_installed()
    {
        var converter = FFmpegConverter.TryFind(null, out _);
        Assert.SkipWhen(converter is null, "No ffmpeg with libx264.");
        var file = await Make(converter!, "places.mkv", "-f", "lavfi", "-i", "testsrc2=size=320x240:duration=20",
            "-g", "25", "-c:v", "libx264");

        var early = await converter!.FrameAsync(file, 2, Ct);
        var late = await converter.FrameAsync(file, 15, Ct);

        Assert.Equal([0xFF, 0xD8], early![..2]);
        Assert.NotEqual(early, late);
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

    [Fact]
    public async Task What_gives_nothing_is_started_again_once()
    {
        var conversions = new Conversions();
        var told = 0;
        using (var stream = conversions.Start("a", Silent, Talker, () => told++)!)
        {
            var text = new MemoryStream();
            await stream.CopyToAsync(text, Ct);
            Assert.NotEqual(0, text.Length);
        }
        Assert.Equal(1, told);

        var started = 0;
        using var both = conversions.Start("a", Silent, () => { started++; return Silent(); }, () => told++)!;
        Assert.Equal(0, await both.ReadAsync(new byte[16], Ct));
        Assert.Equal((1, 1), (started, told));
    }

    [Fact]
    public async Task What_was_replaced_is_not_started_again()
    {
        var conversions = new Conversions();
        var started = 0;
        using var first = conversions.Start("a", Sleeper, () => { started++; return Talker(); })!;
        var reading = first.CopyToAsync(Stream.Null, Ct);
        using var second = conversions.Start("a", Sleeper);

        await reading;

        Assert.Equal(0, started);
    }

    [Fact]
    public void A_plain_conversion_uses_neither_hardware_nor_a_copy()
    {
        var hevc = new ConversionSource(10, "hevc", "yuv420p", "aac");
        var h264 = new ConversionSource(10, "h264", "yuv420p", "aac");

        Assert.Contains("-hwaccel", FFmpegConverter.Arguments("f", hevc, 0));
        Assert.DoesNotContain("-hwaccel", FFmpegConverter.Arguments("f", hevc, 0, plain: true));
        Assert.Contains("ultrafast", FFmpegConverter.Arguments("f", hevc, 0, plain: true));
        Assert.Contains("libx264", FFmpegConverter.Arguments("f", h264, 0, plain: true));
    }

    private static Process Silent() => Shell("exit 0");

    private static Process Talker() => Shell("echo converted");

    private static Process Shell(string command)
    {
        var start = OperatingSystem.IsWindows()
            ? new ProcessStartInfo(Path.Combine(Environment.SystemDirectory, "cmd.exe"), ["/c", command])
            : new ProcessStartInfo("/bin/sh", ["-c", command]);
        start.RedirectStandardOutput = true;
        return Process.Start(start)!;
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
    public void A_subtitle_track_takes_the_title_below_it()
    {
        var source = FFmpegConverter.Parse("""
              Stream #0:0: Video: h264
              Stream #0:1(ger): Subtitle: subrip (default)
                Metadata:
                  title           : Deutsch (für Hörgeschädigte)
              Stream #0:2(eng): Subtitle: subrip
              Stream #0:3: Audio: aac
                Metadata:
                  title           : Surround
            """)!;
        Assert.Equal([new(0, "ger", "Deutsch (für Hörgeschädigte)"), new SubtitleTrack(1, "eng")], source.Subtitles);
        Assert.Equal(["Surround"], source.Titles);
    }

    [Fact]
    public void Subtitles_of_text_are_listed_with_their_place_among_all_of_them()
    {
        var source = FFmpegConverter.Parse("""
              Duration: 00:00:10.00, start: 0.000000
              Stream #0:0: Video: h264, yuv420p, 640x480
              Stream #0:1(ger): Audio: aac, 48000 Hz
              Stream #0:2(ger): Subtitle: hdmv_pgs_subtitle
              Stream #0:3(eng): Subtitle: subrip (default)
              Stream #0:4[0x1200](und): Subtitle: mov_text (tx3g / 0x67337874)
            """)!;

        // Pictures of text cannot become text.
        Assert.Equal([new(1, "eng"), new SubtitleTrack(2, "")], source.Subtitles);
    }

    [Fact]
    public void A_seek_with_subtitles_is_encoded_so_that_their_times_fit()
    {
        var source = new ConversionSource(100, "h264", "yuv420p", "aac");

        Assert.Contains("copy", FFmpegConverter.Arguments("f", source, 0, exact: true));
        Assert.Contains("libx264", FFmpegConverter.Arguments("f", source, 30, exact: true));
        Assert.DoesNotContain("-noaccurate_seek", FFmpegConverter.Arguments("f", source, 30, exact: true));
    }

    [Fact]
    public async Task Subtitles_are_read_as_web_vtt_when_ffmpeg_is_installed()
    {
        var converter = FFmpegConverter.TryFind(null, out _);
        Assert.SkipWhen(converter is null, "No ffmpeg with libx264.");
        var text = Path.Combine(_folder.Outside, "text.srt");
        await File.WriteAllTextAsync(text, "1\n00:00:01,000 --> 00:00:02,000\nHello there\n", Ct);
        var start = new ProcessStartInfo(converter.Path);
        foreach (var argument in new[] { "-v", "error", "-f", "lavfi", "-i", "color=d=3:s=64x64", "-i", text,
            "-c:v", "libx264", "-c:s", "srt", "-metadata:s:s:0", "language=ger", Path.Combine(_folder.Root, "film.mkv") })
            start.ArgumentList.Add(argument);
        using (var make = Process.Start(start)!) await make.WaitForExitAsync(Ct);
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
        var query = new Dictionary<string, string> { ["id"] = entry.Id, ["track"] = "0" };

        var info = await web.GetAsync("api/info", query, Ct);
        var listed = JsonDocument.Parse(info!.Body).RootElement.GetProperty("subtitles")[0];
        Assert.Equal((0, "ger"), (listed.GetProperty("track").GetInt32(), listed.GetProperty("language").GetString()));
        var content = await web.GetAsync("api/subtitles", query, Ct);
        Assert.Equal("text/vtt; charset=utf-8", content!.ContentType);
        var subtitles = System.Text.Encoding.UTF8.GetString(content.Body.Span);
        Assert.StartsWith("WEBVTT", subtitles);
        Assert.Contains("Hello there", subtitles);
        query["track"] = "1";
        Assert.Null(await web.GetAsync("api/subtitles", query, Ct));
    }

    [Fact]
    public void Subtitle_files_are_those_with_the_name_of_the_film()
    {
        foreach (var name in new[] { "film.mkv", "film.srt", "Film.de.forced.ass", "film.eng.vtt", "film.2.srt",
            "film.Director.srt", "filmed.srt", "film.de.txt", "other.srt" })
            _folder.File(name, [1]);

        var files = FFmpegConverter.SubtitleFiles(Path.Combine(_folder.Root, "film.mkv"));

        Assert.Equal([("Film.de.forced.ass", 1000, "de", "forced"), ("film.eng.vtt", 1001, "eng", ""),
            ("film.srt", 1002, "", "")],
            files.Select(f => (Path.GetFileName(f.Path), f.Track.Track, f.Track.Language, f.Track.Title)));
    }

    [Fact]
    public void Subtitle_files_may_use_underscores_and_name_the_language_in_words()
    {
        foreach (var name in new[] { "Film 2 .mkv", "Film 2_Deutsch_forced.srt", "Film 2_English.ass", "Film 2_3.srt",
            "Film 2_Director.srt", "Film 2_Deutsch.hdmv", "Film 22.srt" })
            _folder.File(name, [1]);

        var files = FFmpegConverter.SubtitleFiles(Path.Combine(_folder.Root, "Film 2 .mkv"));

        Assert.Equal([("Film 2_Deutsch_forced.srt", "de", "forced"), ("Film 2_English.ass", "en", "")],
            files.Select(f => (Path.GetFileName(f.Path), f.Track.Language, f.Track.Title)));
    }

    [Fact]
    public async Task A_subtitle_file_that_is_not_utf_8_is_read_when_ffmpeg_is_installed()
    {
        var converter = FFmpegConverter.TryFind(null, out _);
        Assert.SkipWhen(converter is null, "No ffmpeg with libx264.");
        var file = _folder.File("film.de.srt",
            System.Text.Encoding.Latin1.GetBytes("1\n00:00:01,000 --> 00:00:02,000\none\n\n"
                + "2\n00:00:03,000 --> 00:00:04,000\nGr\u00fc\u00dfe\n\n3\n00:00:05,000 --> 00:00:06,000\nthree\n"));

        var text = await converter.SubtitleFileAsync(file, Ct);

        var read = System.Text.Encoding.UTF8.GetString(text!);
        Assert.Contains("Gr\u00fc\u00dfe", read);
        Assert.Contains("three", read);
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
