using System.Net;
using Upnp.Core;

namespace Upnp.Ssdp;

/// <summary>What to announce about a device.</summary>
/// <param name="Device">Root device.</param>
/// <param name="Location">Description URL as seen from a local address.</param>
/// <param name="ConfigId">CONFIGID.UPNP.ORG.</param>
/// <param name="Server">SERVER header, "OS/version UPnP/1.1 product/version".</param>
public sealed record SsdpAdvertisement(IUpnpDevice Device, Func<IPAddress, Uri> Location, int ConfigId, string Server);

internal static class AdvertisementSet
{
    /// <summary>The notification types and USNs of a device tree: 3 for the root, 2 per embedded device,
    /// 1 per service type of each device.</summary>
    public static List<(string Type, UniqueServiceName Usn)> Of(IUpnpDevice root)
    {
        var result = new List<(string, UniqueServiceName)>
        {
            ("upnp:rootdevice", new(root.Udn, "upnp:rootdevice")),
        };
        Add(root);
        return result;

        void Add(IUpnpDevice device)
        {
            result.Add((device.Udn.Value, new(device.Udn, null)));
            result.Add((device.DeviceType, new(device.Udn, device.DeviceType)));
            foreach (var type in device.Services.Select(s => s.ServiceType).Distinct())
                result.Add((type, new(device.Udn, type)));
            foreach (var child in device.EmbeddedDevices) Add(child);
        }
    }
}
