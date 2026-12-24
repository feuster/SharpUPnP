using System.Buffers;
using System.Globalization;
using System.Text.Json;
using Upnp.Core;
using Upnp.WebServer;

namespace Upnp.Server;

/// <summary>A library for a browser: "api/browse?id=&amp;start=" lists a folder as JSON; the pages that show it
/// come from the application.</summary>
internal sealed class WebLibrary(IContentLibrary library, IWebContentProvider pages) : IWebContentProvider
{
    private const int PageSize = 100;
    // Parents are followed for the breadcrumbs; a library of others might go in circles.
    private const int MaxDepth = 64;

    public async ValueTask<WebContent?> GetAsync(string path, IReadOnlyDictionary<string, string> query,
        CancellationToken ct)
    {
        if (path != "api/browse") return await pages.GetAsync(path, query, ct).ConfigureAwait(false);

        var id = query.GetValueOrDefault("id") is { Length: > 0 } asked ? asked : "0";
        _ = int.TryParse(query.GetValueOrDefault("start"), NumberStyles.None, CultureInfo.InvariantCulture,
            out var start);
        if (await library.GetAsync(id, ct).ConfigureAwait(false) is not DidlContainer folder) return null;

        var trail = new List<DidlObject> { folder };
        while (trail.Count < MaxDepth && trail[^1].ParentId != "-1"
            && await library.GetAsync(trail[^1].ParentId, ct).ConfigureAwait(false) is { } parent)
            trail.Add(parent);
        var page = await library.GetChildrenAsync(id, start, PageSize, [], ct).ConfigureAwait(false);

        var buffer = new ArrayBufferWriter<byte>();
        using (var json = new Utf8JsonWriter(buffer))
        {
            json.WriteStartObject();
            json.WriteStartArray("path");
            for (var i = trail.Count - 1; i >= 0; i--)
            {
                json.WriteStartObject();
                json.WriteString("id", trail[i].Id);
                json.WriteString("title", trail[i].Title);
                json.WriteEndObject();
            }
            json.WriteEndArray();
            json.WriteNumber("total", page.TotalMatches);
            json.WriteStartArray("items");
            foreach (var entry in page.Objects) Write(json, entry);
            json.WriteEndArray();
            json.WriteEndObject();
        }
        return new(buffer.WrittenMemory, "application/json; charset=utf-8");
    }

    private static void Write(Utf8JsonWriter json, DidlObject entry)
    {
        json.WriteStartObject();
        json.WriteString("id", entry.Id);
        json.WriteString("title", entry.Title);
        if (entry is DidlContainer folder)
        {
            json.WriteBoolean("folder", true);
            if (folder.ChildCount is { } count) json.WriteNumber("count", count);
        }
        else if (entry is DidlItem { Resources: [var resource, ..] })
        {
            json.WriteString("url", resource.Uri.OriginalString);
            json.WriteString("mime", resource.ProtocolInfo.ContentFormat);
            if (resource.Size is { } size) json.WriteNumber("size", size);
            if (resource.Duration is { } duration) json.WriteNumber("seconds", (long)duration.TotalSeconds);
            if (resource.Resolution is { } resolution) json.WriteString("resolution", resolution);
        }
        if (entry.Artist is { } artist) json.WriteString("artist", artist);
        if (entry.AlbumArtUri is { } art) json.WriteString("art", art.OriginalString);
        json.WriteEndObject();
    }
}
