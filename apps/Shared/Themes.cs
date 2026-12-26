using Upnp.Core;

/// <summary>A colour theme of the windows and the web page. A new one is one more line in <see cref="Themes.All"/>.</summary>
/// <param name="Id">Saved in the settings and used in the web page's style sheet: lower case, no spaces.</param>
/// <param name="Dark">Which of the two basic looks it builds on.</param>
internal sealed record Theme(string Id, string Name, bool Dark, string Ground, string Surface, string Ink, string Muted,
    string Line, string Accent, string AccentHover, string Error, string Folder, string Up)
{
    /// <summary>Text on the accent colour.</summary>
    public string OnAccent => Dark ? Ground : Surface;
}

/// <summary>The colour themes, and which one the windows use.</summary>
internal static class Themes
{
    /// <summary>Light or dark, as the system is.</summary>
    public const string System = "system";

    // Text reaches 4.5:1 against ground, surface and accent; a test holds every line to it.
    // Folder and Up are tiles with a white icon.
    // "light" and "dark" are what the system choice switches between.
    public static readonly IReadOnlyList<Theme> All =
    [
        //  id        name     dark   ground     surface    ink        muted      line       accent     hover      error      folder     up
        new("light", "Light", false, "#EEF1F4", "#FFFFFF", "#14202B", "#52616F", "#D5DCE3", "#1F5F99", "#184E7E", "#B3261E", "#3D5A80", "#52616F"),
        new("dark",  "Dark",  true,  "#10161D", "#1A232D", "#E6EDF3", "#9FB0BF", "#2C3946", "#7DB8EE", "#9CCAF2", "#FF8A65", "#3D5A80", "#52616F"),
        new("blue",  "Blue",  true,  "#0A1F44", "#10294F", "#EAF6FF", "#A9C8EC", "#1E4A86", "#5BAFF9", "#B9DEFF", "#FFB089", "#1467C4", "#1467C4"),
        // The error colour is amber: a red one would look like the accent.
        new("red",   "Red",   true,  "#1C070A", "#300C13", "#FFE8EB", "#DDAAB2", "#6A1C27", "#FF4757", "#FFA3AE", "#FFC15C", "#A5162D", "#A5162D"),
        new("green", "Green", true,  "#141A07", "#222D0C", "#F5FAE6", "#BFCD97", "#43591A", "#B4D658", "#D9EC9A", "#FF9E7A", "#4D6B17", "#4D6B17"),
    ];

    /// <summary>Null for the system's choice, and for a theme that is not there.</summary>
    public static Theme? Find(string? id) => All.FirstOrDefault(t => t.Id == id);

    private static string File => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ProductInfo.Name, "theme.txt");

    /// <summary>One choice for all windows of the user.</summary>
    public static string Load()
    {
        try
        {
            return global::System.IO.File.Exists(File) && Find(global::System.IO.File.ReadAllText(File).Trim()) is { } theme
                ? theme.Id : System;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            UpnpDiagnostics.Report(e);
            return System;
        }
    }

    /// <summary>Returns why it could not be saved, else null.</summary>
    public static string? Save(string id)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File)!);
            global::System.IO.File.WriteAllText(File, id);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            UpnpDiagnostics.Report(e);
            return e.Message;
        }
    }
}
