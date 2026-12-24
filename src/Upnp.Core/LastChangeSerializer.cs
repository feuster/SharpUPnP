using System.Globalization;
using System.Xml.Linq;
using static Upnp.Core.XmlGuard;

namespace Upnp.Core;

/// <summary>Reads and writes LastChange values.</summary>
public static class LastChangeSerializer
{
    private const int MaxChars = 256 * 1024;
    private const string AvTransport = "urn:schemas-upnp-org:metadata-1-0/AVT/";
    private const string RenderingControl = "urn:schemas-upnp-org:metadata-1-0/RCS/";

    /// <summary>Parses a LastChange value.</summary>
    /// <exception cref="UpnpParseException">The value is not usable.</exception>
    public static LastChange Read(string xml)
    {
        var root = Load(xml, MaxChars).Root("Event");
        var instances = root.Children("InstanceID").ToList();
        var variables = instances.SelectMany(instance =>
        {
            var id = uint.TryParse(instance.Attribute("val")?.Value, CultureInfo.InvariantCulture, out var n) ? n : 0;
            return instance.Elements().Select(v => new LastChangeVariable(v.Name.LocalName,
                v.Attribute("val")?.Value ?? "", id,
                (v.Attribute("channel") ?? v.Attribute("Channel"))?.Value));
        }).ToList();

        // Some devices send no or a wrong namespace; volume and mute only exist in RenderingControl.
        var kind = root.Name.NamespaceName switch
        {
            AvTransport => LastChangeKind.AvTransport,
            RenderingControl => LastChangeKind.RenderingControl,
            _ => variables.Any(v => v.Name is "Volume" or "Mute" or "PresetNameList")
                ? LastChangeKind.RenderingControl
                : LastChangeKind.AvTransport,
        };
        return new(kind, variables);
    }

    /// <summary>Writes a LastChange value without XML declaration.</summary>
    public static string Write(LastChange change)
    {
        XNamespace ns = change.Kind == LastChangeKind.AvTransport ? AvTransport : RenderingControl;
        return ToText(new XElement(ns + "Event",
            change.Variables.GroupBy(v => v.InstanceId).Select(instance => new XElement(ns + "InstanceID",
                new XAttribute("val", instance.Key),
                instance.Select(v => new XElement(ns + v.Name,
                    v.Channel is null ? null : new XAttribute("channel", Clean(v.Channel)),
                    new XAttribute("val", Clean(v.Value))))))));
    }
}
