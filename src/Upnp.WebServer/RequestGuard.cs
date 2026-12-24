using System.Globalization;
using System.Net;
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

        // Browsers resolve this name themselves, so no foreign name can stand behind it.
        if (name.Equals("localhost", StringComparison.OrdinalIgnoreCase))
            return requested == port && IPAddress.IsLoopback(local);

        return requested == port && IPAddress.TryParse(name, out var address)
            && address.GetAddressBytes().AsSpan().SequenceEqual(local.GetAddressBytes());
    }
}
