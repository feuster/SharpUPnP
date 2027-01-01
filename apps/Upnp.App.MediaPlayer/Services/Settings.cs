using Upnp.App.MediaPlayer.ViewModels;
using Upnp.Core;

namespace Upnp.App.MediaPlayer.Services;

/// <summary>What the user set: the device's name and how long a slideshow shows a picture, how long the
/// controls stay in full screen, and the chapter bar.</summary>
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

    /// <summary>The chapter bar in full screen, off unless switched on.</summary>
    public static bool ChapterBar => _chapterBar ??= LoadChapterBar();

    private static bool LoadChapterBar()
    {
        try
        {
            return System.IO.File.Exists(ChapterFile) && System.IO.File.ReadAllText(ChapterFile) == "on";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            UpnpDiagnostics.Report(e);
            return false;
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

    private static string VisualizerFile => Path.Combine(Folder, "mediaplayer-visualizer.txt");
    private static string? _visualizer;

    /// <summary>What can be shown for sound; the second, the field of bars, unless set otherwise.</summary>
    public static IReadOnlyList<string> Visualizers { get; } = ["off", "spectrum", "bars"];

    public static string Visualizer => _visualizer ??= LoadVisualizer();

    private static string LoadVisualizer()
    {
        try
        {
            if (System.IO.File.Exists(VisualizerFile)
                && System.IO.File.ReadAllText(VisualizerFile) is var kind && Visualizers.Contains(kind)) return kind;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            UpnpDiagnostics.Report(e);
        }
        return "spectrum";
    }

    /// <summary>Returns why it could not be saved, else null.</summary>
    public static string? SaveVisualizer(string kind)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            System.IO.File.WriteAllText(VisualizerFile, kind);
            _visualizer = kind;
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            UpnpDiagnostics.Report(e);
            return e.Message;
        }
    }

    private static int? _slideSeconds;

    public static int SlideSeconds => _slideSeconds ??= LoadSeconds(SlideFile, SlideChoices, 5);

    /// <summary>Returns why it could not be saved, else null.</summary>
    public static string? SaveSlideSeconds(int seconds)
    {
        var error = SaveSeconds(SlideFile, seconds);
        if (error is null) _slideSeconds = seconds;
        return error;
    }

    private static string HideFile => Path.Combine(Folder, "mediaplayer-controls.txt");
    private static int? _hideSeconds;

    /// <summary>The seconds the controls can stay in full screen after the last action.</summary>
    public static IReadOnlyList<int> HideChoices { get; } = [2, 3, 5, 10, 15, 30];

    public static int HideSeconds => _hideSeconds ??= LoadSeconds(HideFile, HideChoices, 2);

    /// <summary>Returns why it could not be saved, else null.</summary>
    public static string? SaveHideSeconds(int seconds)
    {
        var error = SaveSeconds(HideFile, seconds);
        if (error is null) _hideSeconds = seconds;
        return error;
    }

    private static int LoadSeconds(string file, IReadOnlyList<int> choices, int fallback)
    {
        try
        {
            if (System.IO.File.Exists(file) && int.TryParse(System.IO.File.ReadAllText(file), out var seconds)
                && choices.Contains(seconds)) return seconds;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            UpnpDiagnostics.Report(e);
        }
        return fallback;
    }

    private static string? SaveSeconds(string file, int seconds)
    {
        try
        {
            Directory.CreateDirectory(Folder);
            System.IO.File.WriteAllText(file, seconds.ToString(System.Globalization.CultureInfo.InvariantCulture));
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
