using System.Net;

namespace Upnp.Ssdp;

/// <summary>A local address SSDP is served on.</summary>
/// <param name="Address">The address.</param>
/// <param name="PrefixLength">Subnet prefix length in bits.</param>
/// <param name="InterfaceIndex">Index of the network interface.</param>
/// <param name="InterfaceName">Name of the network interface.</param>
public sealed record LocalEndpointInfo(IPAddress Address, int PrefixLength, int InterfaceIndex, string InterfaceName)
{
    /// <summary>Whether an address is in the subnet of this endpoint.</summary>
    public bool Contains(IPAddress remote)
    {
        if (remote.AddressFamily != Address.AddressFamily) return false;
        var mine = Address.GetAddressBytes();
        var other = remote.GetAddressBytes();
        for (int i = 0, bits = PrefixLength; bits > 0 && i < mine.Length; i++, bits -= 8)
        {
            var mask = bits >= 8 ? 0xFF : 0xFF << (8 - bits) & 0xFF;
            if ((mine[i] & mask) != (other[i] & mask)) return false;
        }
        return true;
    }
}
