using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;

namespace Upnp.WebServer;

internal static class RequestGuard
{
    /// <summary>Answers 405 when the method is not one of these.</summary>
    public static bool Allow(HttpContext context, params string[] methods)
    {
        if (methods.Contains(context.Request.Method, StringComparer.Ordinal)) return true;
        context.Response.StatusCode = StatusCodes.Status405MethodNotAllowed;
        context.Response.Headers.Allow = string.Join(", ", methods);
        return false;
    }

    /// <summary>Reads a request body. A longer one, chunked or not, makes Kestrel answer 413.</summary>
    public static async Task<ReadOnlyMemory<byte>> ReadBodyAsync(HttpContext context, int maxBytes)
    {
        context.Features.GetRequiredFeature<IHttpMaxRequestBodySizeFeature>().MaxRequestBodySize = maxBytes;
        var body = new MemoryStream();
        await context.Request.Body.CopyToAsync(body, context.RequestAborted).ConfigureAwait(false);
        return body.GetBuffer().AsMemory(0, (int)body.Length);
    }

    /// <summary>The names this computer goes by: its host name, alone and in the domains of its network.</summary>
    public static IReadOnlySet<string> OwnNames()
    {
        // A FRITZ!Box answers to its own domains, also where an adapter does not name them.
        var domains = new List<string> { "local", "fritz", "fritz.box" };
        var hosts = new List<string> { Environment.MachineName };
        try
        {
            var own = IPGlobalProperties.GetIPGlobalProperties();
            hosts.Add(own.HostName);
            hosts.Add(Dns.GetHostName());
            domains.Add(own.DomainName);
            domains.AddRange(NetworkInterface.GetAllNetworkInterfaces()
                .Select(i => i.GetIPProperties().DnsSuffix));
        }
        catch (Exception e) when (e is NetworkInformationException or System.Net.Sockets.SocketException
            or PlatformNotSupportedException)
        {
            // Without them the computer is still known by its machine name.
        }
        return Names(hosts, domains);
    }

    internal static IReadOnlySet<string> Names(IEnumerable<string> hosts, IEnumerable<string> domains)
    {
        var names = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var suffixes = domains.Select(d => d.Trim('.')).Where(d => d.Length > 0).ToList();
        foreach (var host in hosts.Select(h => h.Trim('.')).Where(h => h.Length > 0).ToList())
        {
            var label = host.Split('.')[0];
            names.Add(host);
            names.Add(label);
            foreach (var suffix in suffixes) names.Add($"{label}.{suffix}");
        }
        return names;
    }

    /// <summary>Whether a Host header names the address and port the request arrived on, or this computer by one
    /// of its names. This stops DNS rebinding, where a foreign name resolves to a local address.</summary>
    public static bool IsOwnHost(string host, IPAddress local, int port, IReadOnlySet<string>? names = null)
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

        // Browsers resolve this name themselves, so no foreign name can stand behind it.
        if (name.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            return requested == port && IPAddress.IsLoopback(local);

        if (requested != port) return false;
        if (IPAddress.TryParse(name, out var address))
            return address.GetAddressBytes().AsSpan().SequenceEqual(local.GetAddressBytes());
        // Never a lookup of the name: that is what rebinding lives on.
        return names?.Contains(name.TrimEnd('.')) == true;
    }
}
