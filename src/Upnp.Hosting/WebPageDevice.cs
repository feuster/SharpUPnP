using System.Security.Cryptography;
using System.Text;
using Upnp.Core;

namespace Upnp.Hosting;

/// <summary>A device without services that stands for the web page of another.</summary>
internal sealed class WebPageDevice(IUpnpDevice of) : IUpnpDevice
{
    // Follows the other's name, so that it stays the same from start to start.
    public UniqueDeviceName Udn { get; } =
        new($"uuid:{new Guid(SHA256.HashData(Encoding.UTF8.GetBytes(of.Udn.Value + "/web")).AsSpan(0, 16))}");
    public string DeviceType => "urn:schemas-upnp-org:device:Basic:1";
    public string FriendlyName => $"{of.FriendlyName} (Web)";
    public string Manufacturer => of.Manufacturer;
    public string ModelName => of.ModelName;
    public IReadOnlyList<IUpnpService> Services => [];
    public IReadOnlyList<IUpnpDevice> EmbeddedDevices => [];
    public IReadOnlyList<DeviceIcon> Icons => of.Icons;
}
