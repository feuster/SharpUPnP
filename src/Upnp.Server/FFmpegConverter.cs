using System.Collections.Concurrent;
using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Upnp.Core;

namespace Upnp.Server;

/// <summary>A subtitle track of text.</summary>
/// <param name="Track">Its place among all subtitle tracks of the file, pictures included.</param>
/// <param name="Language">For example "ger", empty when the file does not say.</param>
/// <param name="Title">The name the file gives it, or empty.</param>
internal sealed record SubtitleTrack(int Track, string Language, string Title = "");

/// <summary>A chapter: where it starts, in seconds, and its name or empty.</summary>
internal sealed record Chapter(double Start, string Title = "");

/// <summary>What ffmpeg says about a file.</summary>
/// <param name="Seconds">Length, 0 when unknown.</param>
/// <param name="VideoCodec">Null without a video; a cover picture does not count.</param>
/// <param name="PixelFormat">For example "yuv420p".</param>
/// <param name="AudioCodec">Null without sound.</param>
internal sealed record ConversionSource(double Seconds, string? VideoCodec, string? PixelFormat, string? AudioCodec)
{
    /// <summary>One entry for each sound track, empty when the file does not say.</summary>
    public IReadOnlyList<string> Languages { get; init; } = [];

    /// <summary>The title of each of these tracks, empty where it has none.</summary>
    public IReadOnlyList<string> Titles { get; init; } = [];

    public IReadOnlyList<SubtitleTrack> Subtitles { get; init; } = [];

    public IReadOnlyList<Chapter> Chapters { get; init; } = [];

    // Browsers play the picture and stay silent, without an error to react to.
    // With a picture, only sound known to work is left alone; sound on its own raises an error when it fails.
    public bool SilentInBrowsers => VideoCodec is null
        ? AudioCodec is "ac3" or "eac3" or "dts" or "truehd" or "mlp" or "wmav1" or "wmav2" or "wmapro" or "cook"
        : AudioCodec is not (null or "aac" or "mp3" or "opus" or "vorbis" or "flac");
}

/// <summary>What a conversion spends: processor time or bandwidth.</summary>
public enum ConversionMode
{
    /// <summary>As little load as possible; large streams.</summary>
    Light,
    /// <summary>A little more load for smaller streams.</summary>
    Balanced,
    /// <summary>The smallest streams, the most load.</summary>
    Small,
}

/// <summary>An installed ffmpeg, which turns files a browser cannot play into a stream it can.</summary>
public sealed partial class FFmpegConverter
{
    // A file name says nothing: a "video.avi" may be a playlist that leads elsewhere. So only real containers
    // are read, and nothing but local files.
    private const string Formats = "mov,matroska,avi,mpeg,mpegts,asf,flac,mp3,ogg,wav,aac,ac3,eac3,dts,dtshd,"
        + "truehd,aiff,flv,ape,wv,dsf,iff,mpegvideo,h264,hevc,m4v";

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);
    // For work in the background: it runs at idle priority and may be kept waiting. It takes none of the turns below,
    // so that a viewer never waits behind it.
    private static readonly TimeSpan BackgroundPatience = TimeSpan.FromMinutes(5);
    private readonly SemaphoreSlim _probes = new(2);
    private readonly SemaphoreSlim _thumbnails = new(1);
    private readonly SemaphoreSlim _subtitles = new(1);
    private readonly SemaphoreSlim _frames = new(1);

    private FFmpegConverter(string path, string version) => (Path, Version) = (path, version);

    /// <summary>The program in use.</summary>
    public string Path { get; }

    /// <summary>The first line of "ffmpeg -version".</summary>
    public string Version { get; }

    /// <summary>What conversions spend.</summary>
    public ConversionMode Mode { get; set; }

    /// <summary>Reads films without the graphics unit (no "-hwaccel auto"); encoding is not touched.</summary>
    public bool SoftwareDecoding { get; set; }

    /// <summary>The H.264 encoder of the graphics unit in use, for example "h264_qsv"; null encodes in software.
    /// </summary>
    public string? HardwareEncoder { get; private set; }

    /// <summary>Tries the graphics unit's encoder, Quick Sync on Windows and VA-API on Linux, and keeps the answer
    /// in <paramref name="file"/>: the computer is asked once. Deleting the file has it asked again.</summary>
    public async Task UseHardwareAsync(string file, CancellationToken ct = default)
    {
        var candidate = OperatingSystem.IsWindows() ? "h264_qsv" : OperatingSystem.IsLinux() ? "h264_vaapi" : null;
        if (candidate is null) return;
        HardwareEncoder = await ChooseEncoderAsync(file, candidate, async () =>
        {
            // With the arguments of a conversion: an encoder that is only listed need not run.
            var (exit, _, _) = await Run(Path, ["-v", "error", "-nostdin", .. Device(candidate), "-f", "lavfi",
                "-i", "color=black:s=640x360:d=0.2", .. Encoding(candidate, "23"), "-f", "null", "-"],
                ct, TimeSpan.FromSeconds(10)).ConfigureAwait(false);
            return exit == 0;
        }).ConfigureAwait(false);
    }

    internal static async Task<string?> ChooseEncoderAsync(string file, string candidate, Func<Task<bool>> trial)
    {
        try
        {
            // Only the name that is looked for: what is read here goes to ffmpeg.
            if (File.Exists(file))
                return (await File.ReadAllTextAsync(file).ConfigureAwait(false)).Trim() == candidate ? candidate : null;
            var works = await trial().ConfigureAwait(false);
            try
            {
                Directory.CreateDirectory(System.IO.Path.GetDirectoryName(file)!);
                await File.WriteAllTextAsync(file, works ? candidate : "none").ConfigureAwait(false);
            }
            // What was found still counts; the next start asks again.
            catch (Exception e) when (e is IOException or UnauthorizedAccessException)
            {
                UpnpDiagnostics.Report(e);
            }
            return works ? candidate : null;
        }
        // A trial that did not end says nothing: nothing is kept, and the next start tries again.
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            UpnpDiagnostics.Report(e);
            return null;
        }
    }

    private static string[] Device(string? encoder) =>
        encoder == "h264_vaapi" ? ["-vaapi_device", "/dev/dri/renderD128"] : [];

    private static string[] Encoding(string encoder, string quality) => encoder == "h264_vaapi"
        ? ["-c:v", encoder, "-qp", quality, "-vf", Scale + ",format=nv12,hwupload", "-g", "50"]
        : ["-c:v", encoder, "-preset", "veryfast", "-global_quality", quality, "-pix_fmt", "nv12", "-vf", Scale,
            "-g", "50"];

    /// <summary>Looks for ffmpeg and asks it once for its version: at <paramref name="configured"/> if given,
    /// else beside the program, else on the PATH.</summary>
    /// <param name="configured">The file to use; no other is tried then.</param>
    /// <param name="problem">Why a file that was asked for or found cannot be used.</param>
    /// <returns>Null when there is none that can be used.</returns>
    /// <remarks>"ffmpeg -version" shows that the program calls itself ffmpeg, not where it comes from.</remarks>
    public static FFmpegConverter? TryFind(string? configured, out string? problem)
    {
        var file = Locate(configured, AppContext.BaseDirectory, Environment.GetEnvironmentVariable("PATH"));
        if (file is null)
        {
            problem = string.IsNullOrWhiteSpace(configured) ? null : $"There is no file '{configured}'.";
            return null;
        }
        try
        {
            var (exit, bytes, _) = Run(file, ["-version"], CancellationToken.None).GetAwaiter().GetResult();
            var output = System.Text.Encoding.UTF8.GetString(bytes);
            var first = output.Split('\n')[0].Trim();
            if (exit != 0 || !first.StartsWith("ffmpeg version ", StringComparison.Ordinal))
                problem = $"'{file}' does not answer like ffmpeg.";
            else if (!output.Contains("--enable-libx264", StringComparison.Ordinal))
                problem = $"'{file}' cannot encode H.264 (built without libx264).";
            else
            {
                problem = null;
                return new(file, first);
            }
        }
        catch (Exception e) when (e is not OutOfMemoryException)
        {
            problem = $"'{file}' cannot be started: {e.Message}";
        }
        return null;
    }

    // Never by bare name: Windows would also look in the current folder. A relative PATH entry means the same.
    internal static string? Locate(string? configured, string programFolder, string? path)
    {
        if (!string.IsNullOrWhiteSpace(configured))
            return File.Exists(configured) ? System.IO.Path.GetFullPath(configured) : null;
        var name = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        return (path ?? "").Split(System.IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Where(System.IO.Path.IsPathFullyQualified)
            .Prepend(programFolder)
            .Select(folder => System.IO.Path.Combine(folder, name))
            .FirstOrDefault(File.Exists);
    }

    /// <summary>Reads length and codecs of a file; null when ffmpeg cannot read it.</summary>
    internal async Task<ConversionSource?> ProbeAsync(string file, CancellationToken ct, bool background = false)
    {
        if (!background) await _probes.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Without an output ffmpeg ends with an error, after it has described the input.
            var (_, _, description) = await Run(Path,
                ["-hide_banner", "-nostdin", .. Input(file)], ct,
                background ? BackgroundPatience : null, background).ConfigureAwait(false);
            return Parse(description);
        }
        finally
        {
            if (!background) _probes.Release();
        }
    }

    internal static ConversionSource? Parse(string description)
    {
        string? video = null, pixels = null, audio = null;
        var languages = new List<string>();
        var titles = new List<string>();
        var subtitles = new List<SubtitleTrack>();
        var track = -1;
        foreach (Match stream in StreamLine().Matches(description))
        {
            if (stream.Value.Contains("(attached pic)", StringComparison.Ordinal)) continue;
            var language = stream.Groups["language"].Value is var named && named != "und" ? named : "";
            if (stream.Groups["kind"].Value == "Audio")
            {
                audio ??= stream.Groups["codec"].Value;
                languages.Add(language);
                titles.Add(Title(description, stream.Index + stream.Length));
            }
            else if (stream.Groups["kind"].Value == "Subtitle")
            {
                track++;
                if (stream.Groups["codec"].Value is "subrip" or "srt" or "ass" or "ssa" or "mov_text" or "webvtt" or "text")
                    subtitles.Add(new(track, language, Title(description, stream.Index + stream.Length)));
            }
            else if (video is null)
            {
                video = stream.Groups["codec"].Value;
                pixels = PixelName().Match(stream.Value) is { Success: true } p ? p.Value : null;
            }
        }
        if (video is null && audio is null) return null;
        var seconds = DurationLine().Match(description) is { Success: true } d
            && TimeSpan.TryParse(d.Groups[1].Value, CultureInfo.InvariantCulture, out var length)
            ? length.TotalSeconds : 0;
        var chapters = new List<Chapter>();
        foreach (Match chapter in ChapterLine().Matches(description))
        {
            // Its name stands below it, before the next chapter or stream.
            var from = chapter.Index + chapter.Length;
            var next = NextPart().Match(description, from);
            var lines = description[from..(next.Success ? next.Index : description.Length)];
            chapters.Add(new(double.Parse(chapter.Groups[1].Value, CultureInfo.InvariantCulture),
                TitleLine().Match(lines) is { Success: true } named ? named.Groups[1].Value.Trim() : ""));
        }
        return new(seconds, video, pixels, audio)
            { Languages = languages, Titles = titles, Subtitles = subtitles, Chapters = chapters };
    }

    /// <summary>A small JPEG of a video at <paramref name="seconds"/>, taken from the key frame before it: nothing
    /// is decoded on the way there. Null when there is none. One at a time, at idle priority.</summary>
    internal async Task<byte[]?> FrameAsync(string file, int seconds, CancellationToken ct)
    {
        await _frames.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var (exit, picture, _) = await Run(Path, ["-v", "error", "-nostdin", "-noaccurate_seek", "-ss",
                seconds.ToString(CultureInfo.InvariantCulture), .. Input(file), "-map", "0:V:0", "-frames:v", "1",
                "-vf", "scale=240:-2", "-f", "mjpeg", "pipe:1"], ct, BackgroundPatience, background: true)
                .ConfigureAwait(false);
            return exit == 0 && picture.Length > 0 ? picture : null;
        }
        finally
        {
            _frames.Release();
        }
    }

    /// <summary>One subtitle track of a file as WebVTT; null when ffmpeg cannot read it.</summary>
    internal async Task<byte[]?> SubtitlesAsync(string file, int track, CancellationToken ct)
    {
        await _subtitles.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // The text lies all through the file, which is read to its end: a large one takes a while.
            var (exit, text, _) = await Run(Path, ["-v", "error", "-nostdin", .. Input(file),
                "-map", $"0:s:{track.ToString(CultureInfo.InvariantCulture)}", "-fs", "4M", "-f", "webvtt", "pipe:1"],
                ct, TimeSpan.FromMinutes(5)).ConfigureAwait(false);
            return exit == 0 && text.Length > 0 ? text : null;
        }
        finally
        {
            _subtitles.Release();
        }
    }

    // Subtitle files beside a film are numbered from here, apart from the tracks inside it.
    internal const int FirstFileTrack = 1000;

    /// <summary>The subtitle files of a film: its name, then possibly a language: "film.srt", "film.de.forced.ass",
    /// "film_Deutsch_forced.srt".
    /// </summary>
    internal static IReadOnlyList<(string Path, SubtitleTrack Track)> SubtitleFiles(string film)
    {
        // "Film .mkv" comes with "Film_de.srt".
        var name = System.IO.Path.GetFileNameWithoutExtension(film).TrimEnd();
        try
        {
            return [.. new DirectoryInfo(System.IO.Path.GetDirectoryName(film)!).EnumerateFiles()
                // A link could lead out of the media folders.
                .Where(f => f.LinkTarget is null && SubtitleFormat(f.Name) is not null
                    && f.Name.StartsWith(name, StringComparison.OrdinalIgnoreCase))
                .Select(f => (File: f, Match: SubtitleName().Match(f.Name[name.Length..].TrimStart())))
                .Where(f => f.Match.Success)
                .OrderBy(f => f.File.Name, StringComparer.OrdinalIgnoreCase)
                .Take(10)
                .Select((f, i) => (f.File.FullName, new SubtitleTrack(FirstFileTrack + i,
                    Language(f.Match.Groups["language"].Value), f.Match.Groups["kind"].Value)))];
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return [];
        }
    }

    // A language written out is shown by its code.
    private static string Language(string named) => named.ToLowerInvariant() switch
    {
        "deutsch" or "german" => "de",
        "english" or "englisch" => "en",
        var code => code,
    };

    // Named to ffmpeg, never guessed: a file could pose as a list that leads it elsewhere.
    private static string? SubtitleFormat(string file) => System.IO.Path.GetExtension(file).ToLowerInvariant() switch
    {
        ".srt" => "srt", ".vtt" => "webvtt", ".ass" or ".ssa" => "ass", _ => null,
    };

    /// <summary>A subtitle file as WebVTT; null when ffmpeg cannot read it.</summary>
    internal async Task<byte[]?> SubtitleFileAsync(string file, CancellationToken ct)
    {
        if (SubtitleFormat(file) is not { } format) return null;
        await _subtitles.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Asked beforehand: ffmpeg leaves out the lines it cannot decode and reports success.
            string[] encoding = await IsUnicodeAsync(file, ct).ConfigureAwait(false) ? [] : ["-sub_charenc", "CP1252"];
            var (exit, text, _) = await Run(Path, ["-v", "error", "-nostdin", "-protocol_whitelist", "file",
                "-format_whitelist", format, .. encoding, "-f", format, "-i", file, "-fs", "4M", "-f", "webvtt",
                "pipe:1"], ct).ConfigureAwait(false);
            return exit == 0 && text.Length > 0 ? text : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            return null;
        }
        finally
        {
            _subtitles.Release();
        }
    }

    // UTF-8, or UTF-16 marked as such; older files are Western European. A file too large for a subtitle is not read.
    private static async Task<bool> IsUnicodeAsync(string file, CancellationToken ct)
    {
        if (new FileInfo(file).Length > 8 << 20) throw new IOException("Too large for a subtitle file.");
        var bytes = await File.ReadAllBytesAsync(file, ct).ConfigureAwait(false);
        return bytes is [0xFF, 0xFE, ..] or [0xFE, 0xFF, ..] || System.Text.Unicode.Utf8.IsValid(bytes);
    }

    /// <summary>A small JPEG of a video, a tenth into it; null when ffmpeg finds no picture.</summary>
    internal async Task<byte[]?> ThumbnailAsync(string file, ConversionSource source, CancellationToken ct,
        bool background = false)
    {
        if (source.VideoCodec is null) return null;
        // One at a time: a folder full of films must not take the whole machine.
        if (!background) await _thumbnails.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Not the very start, which is often black. Of the next frames the most typical one is taken.
            var at = Math.Min(source.Seconds / 10, 600).ToString("0.###", CultureInfo.InvariantCulture);
            var (exit, picture, _) = await Run(Path, ["-v", "error", "-nostdin", "-ss", at, .. Input(file),
                "-map", "0:V:0", "-frames:v", "1", "-vf", "thumbnail=50,scale=400:-2", "-f", "mjpeg", "pipe:1"], ct,
                background ? BackgroundPatience : null, background).ConfigureAwait(false);
            return exit == 0 && picture.Length > 0 ? picture : null;
        }
        finally
        {
            if (!background) _thumbnails.Release();
        }
    }

    /// <summary>A small JPEG of a picture, turned as the camera held it; null when ffmpeg cannot read it.</summary>
    internal async Task<byte[]?> PhotoThumbnailAsync(string file, string mimeType, CancellationToken ct,
        bool background = false)
    {
        // Named, not guessed: by its extension ffmpeg would take a "%" in a name for a sequence of files.
        var format = mimeType switch
        {
            "image/jpeg" => "jpeg_pipe", "image/png" => "png_pipe", "image/gif" => "gif", "image/bmp" => "bmp_pipe",
            "image/webp" => "webp_pipe", "image/tiff" => "tiff_pipe", _ => null,
        };
        if (format is null) return null;
        if (!background) await _thumbnails.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            var (exit, picture, _) = await Run(Path, ["-v", "error", "-nostdin", "-f", format,
                "-protocol_whitelist", "file", "-i", file, "-frames:v", "1", "-vf", "scale='min(400,iw)':-2",
                "-f", "mjpeg", "pipe:1"], ct,
                background ? BackgroundPatience : null, background).ConfigureAwait(false);
            return exit == 0 && picture.Length > 0 ? picture : null;
        }
        finally
        {
            if (!background) _thumbnails.Release();
        }
    }

    /// <summary>The mode of this name, in any case; null for anything else, numbers included.</summary>
    public static ConversionMode? ParseMode(string? name)
    {
        foreach (var mode in Enum.GetValues<ConversionMode>())
            if (mode.ToString().Equals(name, StringComparison.OrdinalIgnoreCase)) return mode;
        return null;
    }

    /// <summary>Starts a conversion from <paramref name="start"/> seconds on: MP4 in fragments on the output.</summary>
    internal Process Convert(string file, ConversionSource source, double start, int track = 0, bool exact = false,
        ConversionMode? mode = null, bool plain = false, Action<string>? said = null)
    {
        var process = Start(Path, Arguments(file, source, start, track, exact, mode ?? Mode, plain, HardwareEncoder,
            SoftwareDecoding));
        // Read away, or ffmpeg stops when the pipe is full.
        process.ErrorDataReceived += (_, e) =>
        {
            if (e.Data is { Length: > 0 } line) said?.Invoke(line);
        };
        process.BeginErrorReadLine();
        return process;
    }

    // Exact: the picture begins at the start itself, as subtitles need it.
    // Plain: everything in software, for what gave nothing otherwise.
    internal static List<string> Arguments(string file, ConversionSource source, double start, int track = 0,
        bool exact = false, ConversionMode mode = ConversionMode.Light, bool plain = false, string? encoder = null,
        bool software = false)
    {
        // Such a picture is taken as it is, which costs next to nothing.
        var copy = !plain && source is { VideoCodec: "h264", PixelFormat: "yuv420p" } && !(exact && start > 0);
        List<string> arguments = ["-v", "error", "-nostdin"];
        if (start > 0)
        {
            // A copied picture can only begin at a key frame; the sound then begins there, too.
            if (copy) arguments.Add("-noaccurate_seek");
            arguments.AddRange(["-ss", start.ToString("0.###", CultureInfo.InvariantCulture)]);
        }
        // The graphics unit of a small computer decodes HEVC and the like; what it cannot, ffmpeg does itself.
        // Where it fails altogether, as it can in a service, the conversion is started again without it (Conversions).
        if (!plain && !software && mode != ConversionMode.Small && !copy && source.VideoCodec is not null)
            arguments.AddRange(["-hwaccel", "auto"]);
        // Small streams are the software encoder's strength; a copied picture needs no encoder at all.
        var hardware = plain || copy || mode == ConversionMode.Small || source.VideoCodec is null ? null : encoder;
        arguments.AddRange(Device(hardware));
        arguments.AddRange(Input(file));
        // "V" leaves cover pictures out.
        if (source.VideoCodec is not null)
        {
            arguments.AddRange(["-map", "0:V:0"]);
            var (preset, crf) = mode switch
            {
                ConversionMode.Small => ("veryfast", "23"),
                // At CRF 23 "superfast" can give larger streams than "ultrafast".
                ConversionMode.Balanced => ("superfast", "25"),
                _ => ("ultrafast", "23"),
            };
            arguments.AddRange(copy
                ? ["-c:v", "copy"]
                : hardware is not null ? Encoding(hardware, crf)
                : ["-c:v", "libx264", "-preset", preset, "-crf", crf, "-pix_fmt", "yuv420p",
                   "-vf", Scale, "-g", "50"]);
        }
        arguments.AddRange(["-map", $"0:a:{track.ToString(CultureInfo.InvariantCulture)}?", "-c:a", "aac", "-ac", "2", "-b:a", "160k",
            "-movflags", "frag_keyframe+empty_moov+default_base_moof", "-f", "mp4", "pipe:1"]);
        return arguments;
    }

    // Full HD at most, upright or lying: more costs time a viewer waits for. Even sides, as H.264 wants them.
    private const string Scale = "scale=w='min(iw,if(gt(iw,ih),1920,1080))':h='min(ih,if(gt(iw,ih),1080,1920))'"
        + ":force_original_aspect_ratio=decrease,scale=trunc(iw/2)*2:trunc(ih/2)*2";

    [GeneratedRegex(@"^([._](?<language>deutsch|german|english|englisch|[a-z]{2,3}))?([._](?<kind>forced|sdh|cc))?\.[a-z]+$",
        RegexOptions.IgnoreCase)]
    private static partial Regex SubtitleName();

    private static string[] Input(string file) =>
        ["-protocol_whitelist", "file", "-format_whitelist", Formats, "-i", file];

    private static Process Start(string program, IEnumerable<string> arguments)
    {
        var start = new ProcessStartInfo(program)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardInput = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
            // ffmpeg writes names as UTF-8, whatever the console uses.
            StandardErrorEncoding = System.Text.Encoding.UTF8,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        var process = Process.Start(start) ?? throw new InvalidOperationException("No process was started.");
        process.StandardInput.Close();
        // Not the process' own name: that throws when it has ended already.
        Started[process.Id] = System.IO.Path.GetFileNameWithoutExtension(program);
        return process;
    }

    // Name as well as id: the system gives the id of an ended process to another one.
    private static readonly ConcurrentDictionary<int, string> Started = new();

    /// <summary>The ffmpeg processes of this program that still run. The caller disposes them.</summary>
    public static IReadOnlyList<Process> RunningProcesses()
    {
        var running = new List<Process>();
        foreach (var (id, name) in Started)
        {
            try
            {
                var process = Process.GetProcessById(id);
                if (!process.HasExited && process.ProcessName == name) { running.Add(process); continue; }
                process.Dispose();
            }
            catch (Exception e) when (e is ArgumentException or InvalidOperationException
                or System.ComponentModel.Win32Exception) { }
            Started.TryRemove(id, out _);
        }
        return running;
    }

    private static async Task<(int Exit, byte[] Output, string Error)> Run(string program,
        IEnumerable<string> arguments, CancellationToken ct, TimeSpan? patience = null, bool background = false)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(patience ?? Patience);
        using var process = Start(program, arguments);
        try
        {
            if (background) Lower(process);
            var bytes = new MemoryStream();
            var output = process.StandardOutput.BaseStream.CopyToAsync(bytes, limit.Token);
            var error = process.StandardError.ReadToEndAsync(limit.Token);
            await process.WaitForExitAsync(limit.Token).ConfigureAwait(false);
            await output.ConfigureAwait(false);
            return (process.ExitCode, bytes.ToArray(), await error.ConfigureAwait(false));
        }
        finally
        {
            Kill(process);
        }
    }

    private static void Lower(Process process)
    {
        try
        {
            process.PriorityClass = ProcessPriorityClass.Idle;
        }
        // It has ended already.
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            UpnpDiagnostics.Report(e);
        }
    }

    internal static void Kill(Process process)
    {
        try
        {
            if (!process.HasExited) process.Kill(entireProcessTree: true);
        }
        catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception)
        {
            UpnpDiagnostics.Report(e);
        }
    }

    // The title stands in the lines below its stream, before the next one.
    private static string Title(string description, int from)
    {
        var next = StreamLine().Match(description, from);
        var lines = description[from..(next.Success ? next.Index : description.Length)];
        return TitleLine().Match(lines) is { Success: true } found ? found.Groups[1].Value.Trim() : "";
    }

    [GeneratedRegex(@"^\s+title\s*: (.*)$", RegexOptions.Multiline)]
    private static partial Regex TitleLine();

    [GeneratedRegex(@"^\s*Chapter #\d+:\d+: start (\d+(?:\.\d+)?), end [^\r\n]*", RegexOptions.Multiline)]
    private static partial Regex ChapterLine();

    [GeneratedRegex(@"^\s*(Chapter|Stream) #", RegexOptions.Multiline)]
    private static partial Regex NextPart();

    [GeneratedRegex(@"^\s*Stream #0:\d+(\[0x[0-9a-f]+\])?(\((?<language>[a-z]{2,3})\))?.*?: (?<kind>Video|Audio|Subtitle): (?<codec>[a-z0-9_]+).*$", RegexOptions.Multiline)]
    private static partial Regex StreamLine();

    [GeneratedRegex(@"\b(yuvj?4\d\dp(\d\d(le|be))?|nv12|p010le)\b")]
    private static partial Regex PixelName();

    [GeneratedRegex(@"^\s*Duration: (\d+:\d\d:\d\d(\.\d+)?)", RegexOptions.Multiline)]
    private static partial Regex DurationLine();
}
