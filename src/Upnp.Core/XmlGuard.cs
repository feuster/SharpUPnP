using System.Globalization;
using System.Text;
using System.Xml;
using System.Xml.Linq;

namespace Upnp.Core;

/// <summary>The only place that turns untrusted XML into a document, plus tolerant lookups by local name.</summary>
internal static class XmlGuard
{
    private const int MaxDepth = 64;

    public static XDocument Load(ReadOnlyMemory<byte> xml, int maxBytes)
    {
        if (xml.Length > maxBytes) throw UpnpDiagnostics.Report(new UpnpParseException($"XML exceeds {maxBytes} bytes."));
        return Load(settings => XmlReader.Create(new MemoryStream(xml.ToArray(), writable: false), settings));
    }

    public static XDocument Load(string xml, int maxChars)
    {
        if (xml.Length > maxChars) throw UpnpDiagnostics.Report(new UpnpParseException($"XML exceeds {maxChars} characters."));
        return Load(settings => XmlReader.Create(new StringReader(xml), settings));
    }

    private static XDocument Load(Func<XmlReaderSettings, XmlReader> open)
    {
        var settings = new XmlReaderSettings { DtdProcessing = DtdProcessing.Prohibit, XmlResolver = null };
        try
        {
            // Checked while reading: deep nesting overflows the stack later and costs quadratic time in XDocument.
            using (var scan = open(settings))
                while (scan.Read())
                    if (scan.Depth > MaxDepth)
                        throw UpnpDiagnostics.Report(new UpnpParseException($"XML nested deeper than {MaxDepth} elements."));

            using var reader = open(settings);
            return XDocument.Load(reader);
        }
        catch (XmlException e)
        {
            throw UpnpDiagnostics.Report(new UpnpParseException("Invalid XML.", e));
        }
    }

    public static byte[] ToUtf8(XDocument doc)
    {
        var stream = new MemoryStream();
        using (var writer = XmlWriter.Create(stream, new XmlWriterSettings
        {
            Encoding = new UTF8Encoding(false),
            NewLineHandling = NewLineHandling.Entitize, // keep line breaks in values as they are
        }))
            doc.Save(writer);
        return stream.ToArray();
    }

    /// <summary>An element as text without XML declaration, for documents that travel inside another one.</summary>
    public static string ToText(XElement element)
    {
        var text = new StringBuilder();
        using (var writer = XmlWriter.Create(text, new XmlWriterSettings
        {
            OmitXmlDeclaration = true,
            NewLineHandling = NewLineHandling.Entitize,
        }))
            element.Save(writer);
        return text.ToString();
    }

    /// <summary>Drops characters that XML 1.0 cannot carry.</summary>
    public static string Clean(string value)
    {
        var result = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            if (XmlConvert.IsXmlChar(value[i])) result.Append(value[i]);
            else if (i + 1 < value.Length && XmlConvert.IsXmlSurrogatePair(value[i + 1], value[i]))
                result.Append(value[i]).Append(value[++i]);
        }
        return result.ToString();
    }

    /// <summary>Text content; markup a device forgot to escape is returned as XML instead of being lost.</summary>
    public static string ValueOf(XElement element) => element.HasElements
        // From a copy without ancestors: each node would otherwise collect all their namespaces again.
        ? string.Concat(new XElement("v", element.Nodes()).Nodes().Select(n => n.ToString(SaveOptions.DisableFormatting)))
        : element.Value;

    public static XElement? Child(this XElement parent, string name) =>
        parent.Elements().FirstOrDefault(e => e.Name.LocalName == name);

    public static IEnumerable<XElement> Children(this XElement parent, string name) =>
        parent.Elements().Where(e => e.Name.LocalName == name);

    /// <summary>Trimmed text of a child element; null when absent or empty.</summary>
    public static string? Text(this XElement parent, string name) =>
        parent.Child(name)?.Value.Trim() is { Length: > 0 } value ? value : null;

    public static string Required(this XElement parent, string name) =>
        parent.Text(name) ?? throw UpnpDiagnostics.Report(new UpnpParseException($"Missing <{name}> in <{parent.Name.LocalName}>."));

    public static XElement Root(this XDocument doc, string name) =>
        doc.Root is { } root && root.Name.LocalName == name
            ? root
            : throw UpnpDiagnostics.Report(new UpnpParseException($"Root element <{name}> expected."));

    public static int ToInt(string? text) =>
        int.TryParse(text, NumberStyles.Integer, CultureInfo.InvariantCulture, out var value) ? value : 0;

    /// <summary>Element with cleaned text, or null when there is no value (XElement.Add ignores null).</summary>
    public static XElement? Optional(XName name, object? value) =>
        value is null ? null : new XElement(name, Clean(Convert.ToString(value, CultureInfo.InvariantCulture)!));

    /// <summary>A URI from the wire. A leading slash stays relative, also on Unix.</summary>
    public static Uri? ToUri(string? text) =>
        text is not null && Uri.TryCreate(text, text.StartsWith('/') ? UriKind.Relative : UriKind.RelativeOrAbsolute,
            out var uri) ? uri : null;
}
