using System.Globalization;

namespace Upnp.Core;

/// <summary>Device and service types, "urn:domain:device|service:name:version".</summary>
public static class UpnpTypes
{
    /// <summary>Whether something of the offered type is also what was asked for: the same type, or a lower
    /// version of it, which a higher one must include (UDA 1.1, 2).</summary>
    public static bool Serves(string offered, string asked)
    {
        if (offered == asked) return true;
        if (!asked.StartsWith("urn:", StringComparison.Ordinal)) return false;
        var colon = offered.LastIndexOf(':');
        return colon > 0 && asked.Length > colon + 1
            && asked.AsSpan(0, colon + 1).SequenceEqual(offered.AsSpan(0, colon + 1))
            && int.TryParse(asked.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var wanted)
            && int.TryParse(offered.AsSpan(colon + 1), NumberStyles.None, CultureInfo.InvariantCulture, out var have)
            && wanted >= 1 && wanted <= have;
    }
}
