using System.Buffers;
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
            json.WriteEndObject();
        }
        return new(buffer.WrittenMemory, "application/json; charset=utf-8");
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
        return files;
    }
}
