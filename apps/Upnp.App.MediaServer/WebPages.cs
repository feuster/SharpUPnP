using System.Globalization;
using System.Buffers;
using System.Text;
using System.Text.Json;
using Upnp.WebServer;

namespace Upnp.App.MediaServer;

/// <summary>The files of the web interface, which are part of the program.</summary>
internal sealed class WebPages : IWebContentProvider
{
    private static readonly Dictionary<string, WebContent> Files = Load();

    public ValueTask<WebContent?> GetAsync(string path, IReadOnlyDictionary<string, string> query,
        CancellationToken ct) => ValueTask.FromResult(Files.GetValueOrDefault(path.Length == 0 ? "index.html" : path));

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
