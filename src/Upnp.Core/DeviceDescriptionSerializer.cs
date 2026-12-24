using System.Globalization;
using System.Xml.Linq;
using static Upnp.Core.XmlGuard;

namespace Upnp.Core;

/// <summary>Reads and writes device description documents.</summary>
public static class DeviceDescriptionSerializer
{
    private const int MaxBytes = 512 * 1024;
    private const int MaxDepth = 8;
    private static readonly XNamespace Ns = "urn:schemas-upnp-org:device-1-0";

    /// <summary>Parses a description document.</summary>
    /// <exception cref="UpnpParseException">The document is not usable.</exception>
    public static DeviceDescription Read(ReadOnlyMemory<byte> xml)
    {
        var root = Load(xml, MaxBytes).Root("root");
        var device = root.Child("device") ?? throw UpnpDiagnostics.Report(new UpnpParseException("Missing <device>."));
        var configId = root.Attribute("configId")?.Value;
        return new(ReadDevice(device, 1), ToUri(root.Text("URLBase")),
            int.TryParse(configId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id) ? id : null);
    }

    private static DeviceInfo ReadDevice(XElement e, int depth)
    {
        if (depth > MaxDepth) throw UpnpDiagnostics.Report(new UpnpParseException($"Devices nested deeper than {MaxDepth}."));

        List<XElement> List(string list, string item) => e.Child(list)?.Children(item).ToList() ?? [];

        var icons = List("iconList", "icon")
            .Select(i => (Element: i, Url: ToUri(i.Text("url"))))
            .Where(i => Keep(i.Url is not null, "Icon without URL skipped."))
            .Select(i => new IconDescription(i.Element.Text("mimetype") ?? "", ToInt(i.Element.Text("width")),
                ToInt(i.Element.Text("height")), ToInt(i.Element.Text("depth")), i.Url!))
            .ToList();
        // A broken vendor service must not hide the rest of the device.
        var services = List("serviceList", "service")
            .Select(s => (Type: s.Text("serviceType"), Id: s.Text("serviceId"), Scpd: ToUri(s.Text("SCPDURL")),
                Control: ToUri(s.Text("controlURL")), Events: ToUri(s.Text("eventSubURL"))))
            .Where(s => Keep(s is { Type: not null, Id: not null, Scpd: not null, Control: not null },
                $"Incomplete service '{s.Id ?? s.Type}' skipped."))
            .Select(s => new ServiceReference(s.Type!, s.Id!, s.Scpd!, s.Control!, s.Events))
            .ToList();
        var embedded = List("deviceList", "device").Select(d => ReadDevice(d, depth + 1)).ToList();

        return new(new(e.Required("UDN")), e.Required("deviceType"), e.Required("friendlyName"),
            e.Text("manufacturer") ?? "", e.Text("modelName") ?? "", icons, services, embedded)
        {
            ModelNumber = e.Text("modelNumber"),
            ModelDescription = e.Text("modelDescription"),
            SerialNumber = e.Text("serialNumber"),
            ManufacturerUrl = ToUri(e.Text("manufacturerURL")),
            ModelUrl = ToUri(e.Text("modelURL")),
            PresentationUrl = ToUri(e.Text("presentationURL")),
        };
    }

    private static bool Keep(bool usable, string skipped)
    {
        if (!usable) UpnpDiagnostics.Report(new UpnpParseException(skipped));
        return usable;
    }

    /// <summary>Writes a description document as UTF-8.</summary>
    public static byte[] Write(DeviceDescription description) => ToUtf8(new XDocument(
        new XElement(Ns + "root",
            description.ConfigId is { } id ? new XAttribute("configId", id) : null,
            new XElement(Ns + "specVersion", new XElement(Ns + "major", 1), new XElement(Ns + "minor", 1)),
            Optional(Ns + "URLBase", description.UrlBase?.OriginalString),
            WriteDevice(description.Device))));

    private static XElement WriteDevice(DeviceInfo d) => new(Ns + "device",
        Optional(Ns + "deviceType", d.DeviceType),
        Optional(Ns + "friendlyName", d.FriendlyName),
        Optional(Ns + "manufacturer", d.Manufacturer),
        Optional(Ns + "manufacturerURL", d.ManufacturerUrl?.OriginalString),
        Optional(Ns + "modelDescription", d.ModelDescription),
        Optional(Ns + "modelName", d.ModelName),
        Optional(Ns + "modelNumber", d.ModelNumber),
        Optional(Ns + "modelURL", d.ModelUrl?.OriginalString),
        Optional(Ns + "serialNumber", d.SerialNumber),
        Optional(Ns + "UDN", d.Udn.Value),
        d.Icons.Count == 0 ? null : new XElement(Ns + "iconList", d.Icons.Select(i => new XElement(Ns + "icon",
            Optional(Ns + "mimetype", i.MimeType),
            Optional(Ns + "width", i.Width),
            Optional(Ns + "height", i.Height),
            Optional(Ns + "depth", i.Depth),
            Optional(Ns + "url", i.Url.OriginalString)))),
        d.Services.Count == 0 ? null : new XElement(Ns + "serviceList", d.Services.Select(s => new XElement(Ns + "service",
            Optional(Ns + "serviceType", s.ServiceType),
            Optional(Ns + "serviceId", s.ServiceId),
            Optional(Ns + "SCPDURL", s.ScpdUrl.OriginalString),
            Optional(Ns + "controlURL", s.ControlUrl.OriginalString),
            // UDA requires the element even without events.
            new XElement(Ns + "eventSubURL", Clean(s.EventSubUrl?.OriginalString ?? ""))))),
        d.EmbeddedDevices.Count == 0 ? null : new XElement(Ns + "deviceList", d.EmbeddedDevices.Select(WriteDevice)),
        Optional(Ns + "presentationURL", d.PresentationUrl?.OriginalString));
}
