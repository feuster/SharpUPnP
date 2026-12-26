using System.Text.Json;
using Microsoft.Win32;
using Upnp.Core;

/// <summary>
/// The texts of the player and the web page. The English text is the key: it is the default, and what shows where a
/// translation is missing. The translations are apps/Shared/lang/&lt;id&gt;.json, embedded as lang/&lt;id&gt;.json.
/// </summary>
internal static class L
{
    public static readonly IReadOnlyList<(string Id, string Name)> All =
        [("en", "English"), ("de", "Deutsch"), ("fr", "Français"), ("es", "Español"), ("it", "Italiano")];

    private static Dictionary<string, string> _texts = [];

    public static string T(string english) => _texts.GetValueOrDefault(english) is { Length: > 0 } text ? text : english;

    /// <summary>A sentence with {0}, {1}: whole, as word order differs.</summary>
    public static string F(string english, params object?[] values) => string.Format(T(english), values);

    public static void Use(string id) => _texts = Texts(id);

    /// <summary>Empty for English and for a language that is not there.</summary>
    public static Dictionary<string, string> Texts(string id)
    {
        using var stream = typeof(L).Assembly.GetManifestResourceStream($"lang/{id}.json");
        var texts = new Dictionary<string, string>(StringComparer.Ordinal);
        if (stream is null) return texts;
        using var json = JsonDocument.Parse(stream);
        foreach (var entry in json.RootElement.EnumerateObject()) texts[entry.Name] = entry.Value.GetString()!;
        return texts;
    }

    private static string File => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ProductInfo.Name, "language.txt");

    /// <summary>What the user chose, else the language of the Windows setup.</summary>
    public static string Saved()
    {
        try
        {
            return Choose(System.IO.File.Exists(File) ? System.IO.File.ReadAllText(File).Trim() : null, OfSetup());
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            UpnpDiagnostics.Report(e);
            return Choose(OfSetup());
        }
    }

    /// <summary>The first of them that is a language here, else English.</summary>
    public static string Choose(params string?[] ids) => ids.FirstOrDefault(id => All.Any(l => l.Id == id)) ?? "en";

    /// <summary>Null without a Windows setup.</summary>
    public static string? OfSetup()
    {
        if (!OperatingSystem.IsWindows()) return null;
        try
        {
            using var key = Registry.LocalMachine.OpenSubKey($@"Software\{ProductInfo.Name}");
            return key?.GetValue("Language") as string;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or System.Security.SecurityException)
        {
            UpnpDiagnostics.Report(e);
            return null;
        }
    }

    /// <summary>Returns why it could not be saved, else null.</summary>
    public static string? Save(string id)
    {
        try
        {
            Directory.CreateDirectory(Path.GetDirectoryName(File)!);
            System.IO.File.WriteAllText(File, id);
            return null;
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            UpnpDiagnostics.Report(e);
            return e.Message;
        }
    }
}
