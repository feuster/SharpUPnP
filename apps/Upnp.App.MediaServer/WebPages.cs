using System.Globalization;
using System.Buffers;
using System.Diagnostics;
using System.Text;
using System.Text.Json;
using Upnp.Server;
using Upnp.WebServer;

namespace Upnp.App.MediaServer;

/// <summary>The files of the web interface, which are part of the program.</summary>
internal sealed class WebPages(string? state = null, params string[] folders) : IWebContentProvider
{
    private static readonly Dictionary<string, WebContent> Files = Load();

    public async ValueTask<WebContent?> GetAsync(string path, IReadOnlyDictionary<string, string> query,
        CancellationToken ct) => path == "usage.json" ? await UsageAsync(state, folders, ct).ConfigureAwait(false)
            : Files.GetValueOrDefault(path.Length == 0 ? "index.html" : path);

    // What the server and its ffmpeg processes take of the computer: processor time over half a second, and memory;
    // the space the server's JSON files take, and that on the drives of the program and of the media folders.
    private static async Task<WebContent> UsageAsync(string? state, string[] folders, CancellationToken ct)
    {
        List<Process> processes = [Process.GetCurrentProcess(), .. FFmpegConverter.RunningProcesses()];
        try
        {
            var before = processes.Select(ProcessorTime).ToList();
            var clock = Stopwatch.StartNew();
            await Task.Delay(500, ct).ConfigureAwait(false);
            var elapsed = clock.Elapsed * Environment.ProcessorCount;
            var used = TimeSpan.Zero;
            long memory = 0;
            for (var i = 0; i < processes.Count; i++)
            {
                processes[i].Refresh();
                // One that ended meanwhile is left out.
                if (ProcessorTime(processes[i]) is not { } now || before[i] is not { } then) continue;
                used += now - then;
                memory += processes[i].WorkingSet64;
            }
            var buffer = new ArrayBufferWriter<byte>();
            using (var json = new Utf8JsonWriter(buffer))
            {
                json.WriteStartObject();
                json.WriteNumber("processor", Math.Clamp(Math.Round(100 * (used / elapsed), 1), 0, 100));
                json.WriteNumber("memory", memory);
                json.WriteNumber("total", GC.GetGCMemoryInfo().TotalAvailableMemoryBytes);
                json.WriteNumber("data", JsonBytes(state));
                WriteDrives(json, [AppContext.BaseDirectory, .. folders]);
                json.WriteEndObject();
            }
            return new(buffer.WrittenMemory, "application/json; charset=utf-8");
        }
        finally
        {
            foreach (var process in processes) process.Dispose();
        }

        static TimeSpan? ProcessorTime(Process process)
        {
            try { return process.HasExited ? null : process.TotalProcessorTime; }
            catch (Exception e) when (e is InvalidOperationException or System.ComponentModel.Win32Exception) { return null; }
        }
    }

    private static WebContent About()
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteString("name", "SharpUPnP Media Server");
            json.WriteString("version", Banner.Version);
            json.WriteString("copyright", Banner.Copyright);
            json.WriteStartArray("themes");
            foreach (var theme in Themes.All)
            {
                json.WriteStartObject();
                json.WriteString("id", theme.Id);
                json.WriteString("name", theme.Name);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteEndObject();
        }
        return new(buffer.WrittenMemory, "application/json; charset=utf-8");
    }

    // What the server keeps: the tag cache, above all.
    private static long JsonBytes(string? directory)
    {
        try
        {
            return Directory.Exists(directory)
                ? new DirectoryInfo(directory).EnumerateFiles("*.json").Sum(file => file.Length) : 0;
        }
        // Also a file that was replaced while it was looked at.
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return 0; }
    }

    // A network share has no drive here and is left out, as is a drive that is not there.
    private static void WriteDrives(Utf8JsonWriter json, string[] paths)
    {
        var comparison = OperatingSystem.IsWindows() ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
        var mounted = DriveInfo.GetDrives();
        // The longest mount point above a path is the one it is on.
        var used = paths.Select(path => mounted
                .Where(d => (Path.TrimEndingDirectorySeparator(Path.GetFullPath(path)) + Path.DirectorySeparatorChar)
                    .StartsWith(Path.TrimEndingDirectorySeparator(d.Name)
                        + (Path.EndsInDirectorySeparator(Path.TrimEndingDirectorySeparator(d.Name)) ? "" : Path.DirectorySeparatorChar), comparison))
                .MaxBy(d => d.Name.Length))
            .OfType<DriveInfo>().DistinctBy(d => d.Name);
        json.WriteStartArray("drives");
        foreach (var drive in used)
        {
            try
            {
                var (free, total) = (drive.AvailableFreeSpace, drive.TotalSize);
                json.WriteStartObject();
                json.WriteString("name", drive.Name);
                json.WriteNumber("free", free);
                json.WriteNumber("total", total);
                json.WriteEndObject();
            }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
        json.WriteEndArray();
    }

    // All languages at once, as a script: the page's texts are there before anything is drawn.
    private static string Texts()
    {
        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            foreach (var (id, _) in L.All)
            {
                json.WriteStartObject(id);
                foreach (var (english, text) in L.Texts(id)) json.WriteString(english, text);
                json.WriteEndObject();
            }
            json.WriteEndObject();
        }
        var names = string.Join(", ", L.All.Select(l => $"['{l.Id}', '{l.Name}']"));
        return $"const languages = [{names}];\nconst setupLanguage = '{L.Choose(L.OfSetup())}';\nconst texts = {Encoding.UTF8.GetString(buffer.WrittenSpan)};\n";
    }

    // Without a chosen theme the page is light or dark as the system is.
    private static string ThemeSheet()
    {
        static string Rule(string selector, Theme t) => $"{selector} {{ color-scheme: {(t.Dark ? "dark" : "light")}; "
            + $"--ground: {t.Ground}; --surface: {t.Surface}; --ink: {t.Ink}; --muted: {t.Muted}; --line: {t.Line}; "
            + $"--accent: {t.Accent}; --folder: {t.Folder}; --up: {t.Up}; {(t.Glass ? Glass(t) : "")}}}\n";

        static string Alpha(string colour, double alpha) =>
            colour + ((int)Math.Round(alpha * 255)).ToString("X2", CultureInfo.InvariantCulture);

        static string Glass(Theme t) => $"--glass: {Alpha(t.Surface, Themes.GlassOpacity)}; "
            + $"--sheen: {Alpha("#FFFFFF", t.Sheen)}; --accent-sheen: {Alpha("#FFFFFF", Themes.AccentSheen)}; "
            + $"--shine: {Alpha("#FFFFFF", t.Dark ? 0.22 : 0.9)}; --glow1: {Alpha(t.Accent, Themes.Glow)}; "
            + $"--glow2: {Alpha(t.Folder, Themes.Glow)}; ";
        return Rule(":root", Themes.Find("light")!)
            + "@media (prefers-color-scheme: dark) {\n" + Rule(":root", Themes.Find("dark")!) + "}\n"
            + string.Concat(Themes.All.Select(t => Rule($":root[data-theme=\"{t.Id}\"]", t)));
    }

    private static Dictionary<string, WebContent> Load()
    {
        var assembly = typeof(WebPages).Assembly;
        var files = new Dictionary<string, WebContent>(StringComparer.Ordinal);
        foreach (var name in assembly.GetManifestResourceNames().Where(n => n.StartsWith("web/", StringComparison.Ordinal)))
        {
            using var stream = assembly.GetManifestResourceStream(name)!;
            var bytes = new MemoryStream();
            stream.CopyTo(bytes);
            var type = Path.GetExtension(name) switch
            {
                ".html" => "text/html; charset=utf-8",
                ".css" => "text/css; charset=utf-8",
                ".js" => "text/javascript; charset=utf-8",
                ".svg" => "image/svg+xml",
                _ => "application/octet-stream",
            };
            files[name["web/".Length..]] = new(bytes.ToArray(), type);
        }
        files["about.json"] = About();
        files["texts.js"] = new(Encoding.UTF8.GetBytes(Texts()), "text/javascript; charset=utf-8");
        files["themes.css"] = new(Encoding.UTF8.GetBytes(ThemeSheet()), "text/css; charset=utf-8");
        return files;
    }
}
