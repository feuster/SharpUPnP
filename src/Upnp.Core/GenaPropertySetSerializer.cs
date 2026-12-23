using System.Xml.Linq;
using static Upnp.Core.XmlGuard;

namespace Upnp.Core;

/// <summary>Reads and writes GENA property sets, the body of an event NOTIFY.</summary>
public static class GenaPropertySetSerializer
{
    private const int MaxBytes = 256 * 1024;
    private static readonly XNamespace Ns = "urn:schemas-upnp-org:event-1-0";

    /// <summary>Writes state variables as UTF-8.</summary>
    public static byte[] Write(IEnumerable<KeyValuePair<string, string>> properties) => ToUtf8(new XDocument(
        new XElement(Ns + "propertyset", new XAttribute(XNamespace.Xmlns + "e", Ns.NamespaceName),
            properties.Select(p => new XElement(Ns + "property", new XElement(p.Key, Clean(p.Value)))))));

    /// <summary>Parses a property set. A repeated variable keeps its last value.</summary>
    /// <exception cref="UpnpParseException">The document is not usable.</exception>
    public static IReadOnlyDictionary<string, string> Read(ReadOnlyMemory<byte> xml)
    {
        var result = new Dictionary<string, string>();
        foreach (var variable in Load(xml, MaxBytes).Root("propertyset").Children("property").Elements())
            result[variable.Name.LocalName] = ValueOf(variable);
        return result;
    }
}
