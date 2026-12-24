using System.Diagnostics;
using System.Globalization;
using System.Text.RegularExpressions;
using Upnp.Core;

namespace Upnp.Server;

/// <summary>What ffmpeg says about a file.</summary>
/// <param name="Seconds">Length, 0 when unknown.</param>
/// <param name="VideoCodec">Null without a video; a cover picture does not count.</param>
/// <param name="PixelFormat">For example "yuv420p".</param>
/// <param name="AudioCodec">Null without sound.</param>
internal sealed record ConversionSource(double Seconds, string? VideoCodec, string? PixelFormat, string? AudioCodec)
{
    // Browsers play the picture and stay silent, without an error to react to.
    // With a picture, only sound known to work is left alone; sound on its own raises an error when it fails.
    public bool SilentInBrowsers => VideoCodec is null
        ? AudioCodec is "ac3" or "eac3" or "dts" or "truehd" or "mlp" or "wmav1" or "wmav2" or "wmapro" or "cook"
        : AudioCodec is not (null or "aac" or "mp3" or "opus" or "vorbis" or "flac");
}

/// <summary>An installed ffmpeg, which turns files a browser cannot play into a stream it can.</summary>
public sealed partial class FFmpegConverter
{
    // A file name says nothing: a "video.avi" may be a playlist that leads elsewhere. So only real containers
    // are read, and nothing but local files.
    private const string Formats = "mov,matroska,avi,mpeg,mpegts,asf,flac,mp3,ogg,wav,aac,ac3,eac3,dts,dtshd,"
        + "truehd,aiff,flv,ape,wv,dsf,iff,mpegvideo,h264,hevc,m4v";

    private static readonly TimeSpan Patience = TimeSpan.FromSeconds(20);
    private readonly SemaphoreSlim _probes = new(2);
    private readonly SemaphoreSlim _thumbnails = new(1);

    private FFmpegConverter(string path, string version) => (Path, Version) = (path, version);

    /// <summary>The program in use.</summary>
    public string Path { get; }

    /// <summary>The first line of "ffmpeg -version".</summary>
    public string Version { get; }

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
    internal async Task<ConversionSource?> ProbeAsync(string file, CancellationToken ct)
    {
        await _probes.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Without an output ffmpeg ends with an error, after it has described the input.
            var (_, _, description) = await Run(Path,
                ["-hide_banner", "-nostdin", .. Input(file)], ct).ConfigureAwait(false);
            return Parse(description);
        }
        finally
        {
            _probes.Release();
        }
    }

    internal static ConversionSource? Parse(string description)
    {
        string? video = null, pixels = null, audio = null;
        foreach (Match stream in StreamLine().Matches(description))
        {
            if (stream.Value.Contains("(attached pic)", StringComparison.Ordinal)) continue;
            if (stream.Groups["kind"].Value == "Audio") audio ??= stream.Groups["codec"].Value;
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
        return new(seconds, video, pixels, audio);
    }

    /// <summary>A small JPEG of a video, a tenth into it; null when ffmpeg finds no picture.</summary>
    internal async Task<byte[]?> ThumbnailAsync(string file, ConversionSource source, CancellationToken ct)
    {
        if (source.VideoCodec is null) return null;
        // One at a time: a folder full of films must not take the whole machine.
        await _thumbnails.WaitAsync(ct).ConfigureAwait(false);
        try
        {
            // Not the very start, which is often black. Of the next frames the most typical one is taken.
            var at = Math.Min(source.Seconds / 10, 600).ToString("0.###", CultureInfo.InvariantCulture);
            var (exit, picture, _) = await Run(Path, ["-v", "error", "-nostdin", "-ss", at, .. Input(file),
                "-map", "0:V:0", "-frames:v", "1", "-vf", "thumbnail=50,scale=400:-2", "-f", "mjpeg", "pipe:1"], ct)
                .ConfigureAwait(false);
            return exit == 0 && picture.Length > 0 ? picture : null;
        }
        finally
        {
            _thumbnails.Release();
        }
    }

    /// <summary>Starts a conversion from <paramref name="start"/> seconds on: MP4 in fragments on the output.</summary>
    internal Process Convert(string file, ConversionSource source, double start)
    {
        var process = Start(Path, Arguments(file, source, start));
        // Read away, or ffmpeg stops when the pipe is full.
        process.ErrorDataReceived += static (_, _) => { };
        process.BeginErrorReadLine();
        return process;
    }

    internal static List<string> Arguments(string file, ConversionSource source, double start)
    {
        // Such a picture is taken as it is, which costs next to nothing.
        var copy = source is { VideoCodec: "h264", PixelFormat: "yuv420p" };
        List<string> arguments = ["-v", "error", "-nostdin"];
        if (start > 0)
        {
            // A copied picture can only begin at a key frame; the sound then begins there, too.
            if (copy) arguments.Add("-noaccurate_seek");
            arguments.AddRange(["-ss", start.ToString("0.###", CultureInfo.InvariantCulture)]);
        }
        arguments.AddRange(Input(file));
        // "V" leaves cover pictures out.
        if (source.VideoCodec is not null)
        {
            arguments.AddRange(["-map", "0:V:0"]);
            arguments.AddRange(copy
                ? ["-c:v", "copy"]
                : ["-c:v", "libx264", "-preset", "veryfast", "-crf", "23", "-pix_fmt", "yuv420p",
                   "-vf", "scale=trunc(iw/2)*2:trunc(ih/2)*2", "-g", "50"]);
        }
        arguments.AddRange(["-map", "0:a:0?", "-c:a", "aac", "-ac", "2", "-b:a", "160k",
            "-movflags", "frag_keyframe+empty_moov+default_base_moof", "-f", "mp4", "pipe:1"]);
        return arguments;
    }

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
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        var process = Process.Start(start) ?? throw new InvalidOperationException("No process was started.");
        process.StandardInput.Close();
        return process;
    }

    private static async Task<(int Exit, byte[] Output, string Error)> Run(string program,
        IEnumerable<string> arguments, CancellationToken ct)
    {
        using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
        limit.CancelAfter(Patience);
        using var process = Start(program, arguments);
        try
        {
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

    [GeneratedRegex(@"^\s*Stream #0:\d+.*?: (?<kind>Video|Audio): (?<codec>[a-z0-9_]+).*$", RegexOptions.Multiline)]
    private static partial Regex StreamLine();

    [GeneratedRegex(@"\b(yuvj?4\d\dp(\d\d(le|be))?|nv12|p010le)\b")]
    private static partial Regex PixelName();

    [GeneratedRegex(@"^\s*Duration: (\d+:\d\d:\d\d(\.\d+)?)", RegexOptions.Multiline)]
    private static partial Regex DurationLine();
}
