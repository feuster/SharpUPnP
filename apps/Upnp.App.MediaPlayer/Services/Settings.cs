using Upnp.App.MediaPlayer.ViewModels;
using Upnp.Core;

namespace Upnp.App.MediaPlayer.Services;

/// <summary>What the user set: the device's name.</summary>
public static class Settings
{
    private const int MaxName = 64;

    private static string File => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ProductInfo.Name, "mediaplayer-name.txt");

    public static string? LoadName()
    {
        try
        {
            return System.IO.File.Exists(File) ? Trim(System.IO.File.ReadAllText(File)) : null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            UpnpDiagnostics.Report(e);
            return null;
        }
    }

    /// <summary>An empty name goes back to the default. Returns why it could not be saved, else null.</summary>
    public static string? SaveName(string? name)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File)!);
            System.IO.File.WriteAllText(File, Trim(name) ?? "");
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            UpnpDiagnostics.Report(e);
            return e.Message;
        }
    }

    private static string? Trim(string? name)
    {
        var clean = Text.Clean(name).Trim();
        if (clean.Length > MaxName) clean = clean[..MaxName];
        return clean.Length == 0 ? null : clean;
    }
}
