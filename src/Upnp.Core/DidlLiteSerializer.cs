using System.Globalization;
using System.Xml.Linq;
using static Upnp.Core.XmlGuard;

namespace Upnp.Core;

/// <summary>Reads and writes DIDL-Lite content listings.</summary>
public static class DidlLiteSerializer
{
    private const int MaxChars = 4 * 1024 * 1024;
    private static readonly XNamespace Didl = "urn:schemas-upnp-org:metadata-1-0/DIDL-Lite/";
    private static readonly XNamespace Dc = "http://purl.org/dc/elements/1.1/";
    private static readonly XNamespace Upnp = "urn:schemas-upnp-org:metadata-1-0/upnp/";

    /// <summary>Parses a DIDL-Lite document. Objects that lack a required field are left out, so the result
    /// can be shorter than the NumberReturned of a Browse response.</summary>
    /// <exception cref="UpnpParseException">The document is not usable.</exception>
    public static IReadOnlyList<DidlObject> Read(string xml) =>
        Load(xml, MaxChars).Root("DIDL-Lite").Elements()
            .Where(e => e.Name.LocalName is "item" or "container")
            .Select(TryReadObject)
            .OfType<DidlObject>()
            .ToList();

    /// <summary>One broken object must not make a whole folder unreadable.</summary>
    private static DidlObject? TryReadObject(XElement e)
    {
        try
        {
            return ReadObject(e);
        }
        catch (UpnpParseException)
        {
            return null;
        }
    }

    private static DidlObject ReadObject(XElement e)
    {
        string Attribute(string name) =>
            e.Attribute(name)?.Value ?? throw UpnpDiagnostics.Report(new UpnpParseException($"DIDL object without {name}."));

        var id = Attribute("id");
        var parent = Attribute("parentID");
        // Untitled files exist: the element must be there, but may be empty.
        var title = (e.Element(Dc + "title") ?? e.Child("title"))?.Value.Trim() ?? throw UpnpDiagnostics.Report(new UpnpParseException("DIDL object without title."));
        var upnpClass = e.Required("class");

        DidlObject result = e.Name.LocalName == "container"
            ? new DidlContainer(id, parent, title, upnpClass,
                int.TryParse(e.Attribute("childCount")?.Value, CultureInfo.InvariantCulture, out var count) ? count : null,
                e.Attribute("searchable")?.Value is "1" or "true")
            : new DidlItem(id, parent, title, upnpClass, e.Children("res").Select(ReadResource).OfType<DidlResource>().ToList());

        return result with
        {
            Creator = e.Text("creator"),
            Artist = e.Text("artist"),
            Album = e.Text("album"),
            Genre = e.Text("genre"),
            Date = e.Text("date"),
            OriginalTrackNumber = int.TryParse(e.Text("originalTrackNumber"), CultureInfo.InvariantCulture,
                out var track) ? track : null,
            AlbumArtUri = ToUri(e.Text("albumArtURI")),
        };
    }

    /// <summary>Null when the resource cannot be used.</summary>
    private static DidlResource? ReadResource(XElement res)
    {
        var text = res.Value.Trim();
        // A leading slash would be read as a file path on Unix.
        if (text.StartsWith('/') || !Uri.TryCreate(text, UriKind.Absolute, out var uri)
            || !ProtocolInfo.TryParse(res.Attribute("protocolInfo")?.Value, out var protocol))
        {
            UpnpDiagnostics.Report(new UpnpParseException($"DIDL resource skipped: '{text}'."));
            return null;
        }

        return new(uri, protocol,
            long.TryParse(res.Attribute("size")?.Value, CultureInfo.InvariantCulture, out var size) && size >= 0 ? size : null,
            UpnpDuration.TryParse(res.Attribute("duration")?.Value, out var duration) ? duration : null)
        {
            Resolution = res.Attribute("resolution")?.Value,
        };
    }

    /// <summary>Writes a DIDL-Lite document without XML declaration.</summary>
    public static string Write(IEnumerable<DidlObject> objects) => ToText(new XElement(Didl + "DIDL-Lite",
        new XAttribute(XNamespace.Xmlns + "dc", Dc.NamespaceName),
        new XAttribute(XNamespace.Xmlns + "upnp", Upnp.NamespaceName),
        objects.Select(WriteObject)));

    private static XElement WriteObject(DidlObject o)
    {
        var container = o as DidlContainer;
        return new(Didl + (container is null ? "item" : "container"),
            new XAttribute("id", Clean(o.Id)),
            new XAttribute("parentID", Clean(o.ParentId)),
            new XAttribute("restricted", "1"),
            container?.ChildCount is { } count ? new XAttribute("childCount", count) : null,
            container is { Searchable: true } ? new XAttribute("searchable", "1") : null,
            Optional(Dc + "title", o.Title),
            Optional(Upnp + "class", o.UpnpClass),
            Optional(Dc + "creator", o.Creator),
            Optional(Upnp + "artist", o.Artist),
            Optional(Upnp + "album", o.Album),
            Optional(Upnp + "genre", o.Genre),
            Optional(Dc + "date", o.Date),
            Optional(Upnp + "originalTrackNumber", o.OriginalTrackNumber),
            Optional(Upnp + "albumArtURI", o.AlbumArtUri?.OriginalString),
            (o as DidlItem)?.Resources.Select(r => new XElement(Didl + "res",
                new XAttribute("protocolInfo", Clean(r.ProtocolInfo.ToString())),
                r.Size is { } size ? new XAttribute("size", size) : null,
                r.Duration is { } duration ? new XAttribute("duration", UpnpDuration.Format(duration)) : null,
                r.Resolution is { } resolution ? new XAttribute("resolution", Clean(resolution)) : null,
                Clean(r.Uri.OriginalString))));
    }
}
