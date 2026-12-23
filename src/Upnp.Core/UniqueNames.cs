namespace Upnp.Core;

/// <summary>Unique device name (UDN).</summary>
/// <param name="Value">The full name, "uuid:...".</param>
public readonly record struct UniqueDeviceName(string Value)
{
    /// <inheritdoc/>
    public override string ToString() => Value;
}

/// <summary>Unique service name (USN) as used by SSDP.</summary>
/// <param name="Udn">Device part.</param>
/// <param name="Target">Part after "::", or null.</param>
public readonly record struct UniqueServiceName(UniqueDeviceName Udn, string? Target)
{
    /// <summary>Parses "uuid:x" or "uuid:x::target".</summary>
    public static bool TryParse(string text, out UniqueServiceName result)
    {
        result = default;
        if (!text.StartsWith("uuid:", StringComparison.OrdinalIgnoreCase)) return false;
        var split = text.IndexOf("::", StringComparison.Ordinal);
        result = split < 0
            ? new(new(text), null)
            : new(new(text[..split]), text[(split + 2)..]);
        return true;
    }

    /// <inheritdoc/>
    public override string ToString() => Target is null ? Udn.Value : $"{Udn.Value}::{Target}";
}
