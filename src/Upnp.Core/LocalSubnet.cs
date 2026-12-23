using System.Net;
using System.Net.Sockets;

namespace Upnp.Core;

/// <summary>A local address and the subnet it belongs to.</summary>
/// <param name="Address">The address.</param>
/// <param name="PrefixLength">Subnet prefix length in bits.</param>
public sealed record LocalSubnet(IPAddress Address, int PrefixLength)
{
    /// <summary>Whether an address is in this subnet. The IPv6 zone is not compared.</summary>
    public bool Contains(IPAddress other)
    {
        if (other.AddressFamily != Address.AddressFamily) return false;
        var mine = Address.GetAddressBytes();
        var theirs = other.GetAddressBytes();
        for (int i = 0, bits = PrefixLength; bits > 0 && i < mine.Length; i++, bits -= 8)
        {
            var mask = bits >= 8 ? 0xFF : 0xFF << (8 - bits) & 0xFF;
            if ((mine[i] & mask) != (theirs[i] & mask)) return false;
        }
        return true;
    }

    /// <summary>Whether an address is private, unique local or link-local. Loopback is not.</summary>
    public static bool IsLocalNetwork(IPAddress address)
    {
        if (address.AddressFamily == AddressFamily.InterNetworkV6)
            return address.IsIPv6LinkLocal || address.IsIPv6UniqueLocal;
        var b = address.GetAddressBytes();
        return b[0] == 10 || (b[0] == 172 && (b[1] & 0xF0) == 16) || (b[0] == 192 && b[1] == 168)
               || (b[0] == 169 && b[1] == 254);
    }
}
