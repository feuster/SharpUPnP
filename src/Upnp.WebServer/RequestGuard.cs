using System.Globalization;
using System.Net;

namespace Upnp.WebServer;

internal static class RequestGuard
{
    /// <summary>Whether a Host header names the address and port the request arrived on. This stops DNS
    /// rebinding, where a foreign name resolves to a local address.</summary>
    public static bool IsOwnHost(string host, IPAddress local, int port)
    {
        var colon = host.LastIndexOf(':');
        // A colon inside the brackets of an IPv6 literal does not start a port.
        if (colon < host.LastIndexOf(']')) colon = -1;
        var requested = 80;
        if (colon >= 0 && !int.TryParse(host.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture,
                out requested))
            return false;

        // Clients do not send a zone (RFC 6874), and Kestrel refuses a Host header that has one.
        var name = (colon >= 0 ? host[..colon] : host).Trim('[', ']');

        return requested == port && IPAddress.TryParse(name, out var address)
            && address.GetAddressBytes().AsSpan().SequenceEqual(local.GetAddressBytes());
    }
}
