namespace Upnp.Core.Tests;

internal static class Samples
{
    public static byte[] Bytes(string path) =>
        File.ReadAllBytes(Path.Combine(AppContext.BaseDirectory, "Samples", path));

    public static byte[] Utf8(string xml) => System.Text.Encoding.UTF8.GetBytes(xml);
}
