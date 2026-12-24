using System.Reflection;
using Upnp.Core;

/// <summary>The device icons built into an app (assets/icons); none when there are none.</summary>
internal static class AppIcons
{
    public static IReadOnlyList<DeviceIcon> Of(Assembly app) => [.. new[] { 48, 120 }.Select(size =>
    {
        using var stream = app.GetManifestResourceStream($"icon/{size}.png");
        if (stream is null) return null;
        var bytes = new MemoryStream();
        stream.CopyTo(bytes);
        return new DeviceIcon(size, size, bytes.ToArray(), 32);
    }).OfType<DeviceIcon>()];
}
