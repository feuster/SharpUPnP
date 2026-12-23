namespace Upnp.Core;

/// <summary>A parsed device description document.</summary>
/// <param name="Device">The root device.</param>
/// <param name="UrlBase">Deprecated URLBase element of UPnP 1.0 devices.</param>
/// <param name="ConfigId">The configId attribute of UPnP 1.1.</param>
public sealed record DeviceDescription(DeviceInfo Device, Uri? UrlBase = null, int? ConfigId = null)
{
    /// <summary>Makes a URL from this description absolute.</summary>
    /// <param name="location">Where the description was fetched from.</param>
    /// <param name="url">A URL found in the description.</param>
    /// <exception cref="UpnpParseException">The URL cannot be resolved.</exception>
    public Uri Resolve(Uri location, Uri url)
    {
        // A URLBase without http scheme cannot serve as a base.
        var baseUrl = UrlBase is { IsAbsoluteUri: true, Scheme: "http" or "https" } ? UrlBase : location;
        return Uri.TryCreate(baseUrl, url, out var result)
            ? result
            : throw UpnpDiagnostics.Report(new UpnpParseException($"Invalid URL '{url.OriginalString}'."));
    }
}

/// <summary>One device of a description, including its embedded devices.</summary>
/// <param name="Udn">Unique device name.</param>
/// <param name="DeviceType">Device type URN.</param>
/// <param name="FriendlyName">Name for users.</param>
/// <param name="Manufacturer">Manufacturer, empty when the device sends none.</param>
/// <param name="ModelName">Model, empty when the device sends none.</param>
/// <param name="Icons">Icons.</param>
/// <param name="Services">Services of this device.</param>
/// <param name="EmbeddedDevices">Child devices.</param>
public sealed record DeviceInfo(UniqueDeviceName Udn, string DeviceType, string FriendlyName,
    string Manufacturer, string ModelName, IReadOnlyList<IconDescription> Icons,
    IReadOnlyList<ServiceReference> Services, IReadOnlyList<DeviceInfo> EmbeddedDevices)
{
    /// <summary>Model number.</summary>
    public string? ModelNumber { get; init; }
    /// <summary>Model description.</summary>
    public string? ModelDescription { get; init; }
    /// <summary>Serial number.</summary>
    public string? SerialNumber { get; init; }
    /// <summary>Manufacturer web site.</summary>
    public Uri? ManufacturerUrl { get; init; }
    /// <summary>Model web site.</summary>
    public Uri? ModelUrl { get; init; }
    /// <summary>Web UI of the device.</summary>
    public Uri? PresentationUrl { get; init; }
}

/// <summary>A device icon.</summary>
/// <param name="MimeType">MIME type.</param>
/// <param name="Width">Width in pixels.</param>
/// <param name="Height">Height in pixels.</param>
/// <param name="Depth">Colour depth.</param>
/// <param name="Url">Where to fetch it.</param>
public sealed record IconDescription(string MimeType, int Width, int Height, int Depth, Uri Url);

/// <summary>A service entry of a device.</summary>
/// <param name="ServiceType">Service type URN.</param>
/// <param name="ServiceId">Service ID.</param>
/// <param name="ScpdUrl">Service description URL.</param>
/// <param name="ControlUrl">SOAP URL.</param>
/// <param name="EventSubUrl">Eventing URL, null when the service has no events.</param>
public sealed record ServiceReference(string ServiceType, string ServiceId, Uri ScpdUrl, Uri ControlUrl, Uri? EventSubUrl);
