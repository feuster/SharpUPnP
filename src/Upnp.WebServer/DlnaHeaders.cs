namespace Upnp.WebServer;

/// <summary>DLNA values for a kind of content. The same ones belong into its protocolInfo.</summary>
public static class DlnaHeaders
{
    /// <summary>contentFeatures.dlna.org: byte ranges, not converted, and the transfer flags.</summary>
    public static string ContentFeatures(string mimeType) =>
        "DLNA.ORG_OP=01;DLNA.ORG_CI=0;DLNA.ORG_FLAGS=" + (IsImage(mimeType)
            ? "00F00000000000000000000000000000"
            : "01700000000000000000000000000000");

    /// <summary>transferMode.dlna.org.</summary>
    public static string TransferMode(string mimeType) => IsImage(mimeType) ? "Interactive" : "Streaming";

    private static bool IsImage(string mimeType) => mimeType.StartsWith("image/", StringComparison.OrdinalIgnoreCase);
}
