using Upnp.App.MediaPlayer.ViewModels;
using Upnp.Core;

namespace Upnp.App.MediaPlayer.Services;

/// <summary>What the user set: the device's name and how long a slideshow shows a picture, and the chapter bar.</summary>
public static class Settings
{
    private const int MaxName = 64;

    private static string Folder => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ProductInfo.Name);
    private static string File => Path.Combine(Folder, "mediaplayer-name.txt");
    private static string SlideFile => Path.Combine(Folder, "mediaplayer-slideshow.txt");

    /// <summary>The seconds a picture of a slideshow can stay.</summary>
    public static IReadOnlyList<int> SlideChoices { get; } = [3, 5, 10, 15, 30, 60];

    private static string ChapterFile => Path.Combine(Folder, "mediaplayer-chapters.txt");
    private static bool? _chapterBar;

    /// <summary>The chapter bar in full screen, on unless switched off.</summary>
    public static bool ChapterBar => _chapterBar ??= LoadChapterBar();

    private static bool LoadChapterBar()
    {
        try
        {
            return !System.IO.File.Exists(ChapterFile) || System.IO.File.ReadAllText(ChapterFile) != "off";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            UpnpDiagnostics.Report(e);
            return true;
        }
    }

    /// <summary>Returns why it could not be saved, else null.</summary>
    public static string? SaveChapterBar(bool on)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            System.IO.File.WriteAllText(ChapterFile, on ? "on" : "off");
            _chapterBar = on;
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            UpnpDiagnostics.Report(e);
            return e.Message;
        }
    }

    private static int? _slideSeconds;

    public static int SlideSeconds => _slideSeconds ??= LoadSlideSeconds();

    private static int LoadSlideSeconds()
    {
        try
        {
            if (System.IO.File.Exists(SlideFile) && int.TryParse(System.IO.File.ReadAllText(SlideFile), out var seconds)
                && SlideChoices.Contains(seconds)) return seconds;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            UpnpDiagnostics.Report(e);
        }
        return 5;
    }

    /// <summary>Returns why it could not be saved, else null.</summary>
    public static string? SaveSlideSeconds(int seconds)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            System.IO.File.WriteAllText(SlideFile, seconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
            _slideSeconds = seconds;
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            UpnpDiagnostics.Report(e);
            return e.Message;
        }
    }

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
