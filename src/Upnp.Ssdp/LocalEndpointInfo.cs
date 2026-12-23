using System.Net;
using Upnp.Core;

namespace Upnp.Ssdp;

/// <summary>A local address SSDP is served on.</summary>
/// <param name="Address">The address.</param>
/// <param name="PrefixLength">Subnet prefix length in bits.</param>
/// <param name="InterfaceIndex">Index of the network interface.</param>
/// <param name="InterfaceName">Name of the network interface.</param>
public sealed record LocalEndpointInfo(IPAddress Address, int PrefixLength, int InterfaceIndex, string InterfaceName)
{
    /// <summary>Whether an address is in the subnet of this endpoint.</summary>
    public bool Contains(IPAddress remote) => new LocalSubnet(Address, PrefixLength).Contains(remote);
}
