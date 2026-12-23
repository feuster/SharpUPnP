namespace Upnp.Core;

/// <summary>The four fields of a UPnP protocolInfo string.</summary>
/// <param name="Protocol">For example "http-get".</param>
/// <param name="Network">Usually "*".</param>
/// <param name="ContentFormat">MIME type.</param>
/// <param name="AdditionalInfo">DLNA parameters or "*".</param>
public readonly record struct ProtocolInfo(string Protocol, string Network, string ContentFormat, string AdditionalInfo)
{
    /// <summary>Parses "protocol:network:contentFormat:additionalInfo".</summary>
    public static bool TryParse(string? text, out ProtocolInfo result)
    {
        var parts = text?.Trim().Split(':', 4);
        result = parts is { Length: 4 } ? new(parts[0], parts[1], parts[2], parts[3]) : default;
        return parts is { Length: 4 };
    }

    /// <inheritdoc/>
    public override string ToString() => $"{Protocol}:{Network}:{ContentFormat}:{AdditionalInfo}";
}
