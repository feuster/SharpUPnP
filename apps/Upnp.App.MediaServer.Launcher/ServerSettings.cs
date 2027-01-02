using System.Globalization;
using System.Text.Json;
using Upnp.Core;

namespace Upnp.App.MediaServer.Launcher;

/// <summary>What the window holds: the server's settings and where its program is. An empty text field is not
/// passed, so that appsettings.json stays in charge of it.</summary>
internal sealed record ServerSettings
{
    public string Program { get; init; } = "";
    public IReadOnlyList<string> Folders { get; init; } = [];
    /// <summary>Empty for all.</summary>
    public IReadOnlyList<string> Interfaces { get; init; } = [];
    public string FriendlyName { get; init; } = "";
    /// <summary>Further host names the web page answers to, separated by commas.</summary>
    public string AllowedNames { get; init; } = "";
    public string Port { get; init; } = "";
    public bool WebPage { get; init; } = true;
    public string WebPort { get; init; } = "";
    public string FFmpegPath { get; init; } = "";
    /// <summary>How many devices at once; empty or 0 for no limit.</summary>
    public string MaxUsers { get; init; } = "";
    /// <summary>"light", "balanced" or "small".</summary>
    public string Conversion { get; init; } = "light";
    public string StateDirectory { get; init; } = "";
    public string RescanInterval { get; init; } = "";
    /// <summary>Keeps preview pictures in the media folders.</summary>
    public bool SavePreviews { get; init; }
    public bool SoftwareDecoding { get; init; }
    public bool WebUpload { get; init; }
    public bool Ftp { get; init; }
    public bool FtpPlain { get; init; }
    public string FtpPort { get; init; } = "";
    public string User { get; init; } = "";
    /// <summary>The password itself is never held or saved.</summary>
    public string PasswordHash { get; init; } = "";

    public static string DefaultFile => Path.Combine(
        Environment.GetFolderPath(Environment.SpecialFolder.ApplicationData), ProductInfo.Name,
        "mediaserver-launcher.json");

    /// <summary>The values of <see cref="Conversion"/>, the default first.</summary>
    public static IReadOnlyList<string> Conversions { get; } = ["light", "balanced", "small"];

    /// <summary>Whether there is an ffmpeg where the server looks for it: the one named, else beside the server,
    /// else on <paramref name="path"/>. A service may have another PATH than this user.</summary>
    public bool FindsFFmpeg(string? path)
    {
        if (FFmpegPath.Length > 0) return File.Exists(FFmpegPath);
        var name = OperatingSystem.IsWindows() ? "ffmpeg.exe" : "ffmpeg";
        return (path ?? "").Split(System.IO.Path.PathSeparator, StringSplitOptions.RemoveEmptyEntries)
            .Prepend(System.IO.Path.GetDirectoryName(Program) ?? "")
            .Where(System.IO.Path.IsPathFullyQualified)
            .Any(folder => File.Exists(System.IO.Path.Combine(folder, name)));
    }

    /// <summary>Why the server would refuse these settings, else null. The same rules as in the server.</summary>
    public string? Problem()
    {
        if (!Folders.Any(f => !string.IsNullOrWhiteSpace(f))) return L.T("Name at least one media folder.");
        if (!IsPort(Port)) return L.T("The port must be a number from 0 to 65535.");
        if (!IsPort(WebPort)) return L.T("The web port must be a number from 0 to 65535.");
        if (MaxUsers.Length > 0 && !int.TryParse(MaxUsers, NumberStyles.None, CultureInfo.InvariantCulture, out _))
            return L.T("The number of users must be 0 or more.");
        if (!IsPort(FtpPort)) return L.T("The FTP port must be a number from 1 to 65535.");
        if ((WebUpload || Ftp) && (User.Length == 0 || PasswordHash.Length == 0))
            return L.T("Upload and FTP need a user name and a password.");
        if (WebUpload && !WebPage) return L.T("Upload on the web page needs the web page.");
        if (RescanInterval.Length > 0
            && (!TimeSpan.TryParseExact(RescanInterval, @"hh\:mm\:ss", CultureInfo.InvariantCulture, out var every)
                || (every > TimeSpan.Zero && every < TimeSpan.FromMinutes(1))))
            return L.T("The rescan interval must be hh:mm:ss, at least 00:01:00, or 00:00:00 for never.");
        // Only the web page converts, so only then does the server look at ffmpeg.
        if (WebPage && FFmpegPath.Length > 0 && !File.Exists(FFmpegPath)) return L.F("There is no file '{0}'.", FFmpegPath);
        return null;

        static bool IsPort(string text) =>
            text.Length == 0 || ushort.TryParse(text, NumberStyles.None, CultureInfo.InvariantCulture, out _);
    }

    /// <summary>The server's command line.</summary>
    /// <param name="fileFolders">The indexes of the folders in the server's appsettings.json.</param>
    /// <param name="fileInterfaces">The same for its interfaces.</param>
    public IReadOnlyList<string> Arguments(IEnumerable<int> fileFolders, IEnumerable<int> fileInterfaces)
    {
        var arguments = new List<string>();
        List("Folders", [.. Folders.Where(f => !string.IsNullOrWhiteSpace(f))], fileFolders);
        List("Interfaces", Interfaces, fileInterfaces);
        Value("FriendlyName", FriendlyName);
        Value("Port", Port);
        Value("WebPage", WebPage ? "true" : "false");
        Value("WebPort", WebPort);
        Value("MaxUsers", MaxUsers);
        Value("AllowedNames", AllowedNames);
        Value("FFmpegPath", FFmpegPath);        Value("Conversion", Conversion);
        Value("StateDirectory", StateDirectory);
        Value("RescanInterval", RescanInterval);
        // Always said, so that a box without a tick switches off what appsettings.json switches on.
        Value("SavePreviews", SavePreviews ? "true" : "false");
        Value("SoftwareDecoding", SoftwareDecoding ? "true" : "false");
        Value("WebUpload", WebUpload ? "true" : "false");
        Value("Ftp", Ftp ? "true" : "false");
        Value("FtpPlain", FtpPlain ? "true" : "false");
        if (Ftp) Value("FtpPort", FtpPort);
        if (WebUpload || Ftp)
        {
            Value("User", User);
            Value("PasswordHash", PasswordHash);
        }
        return arguments;

        void Value(string name, string value)
        {
            if (value.Length > 0) arguments.Add($"--MediaServer:{name}={value}");
        }

        // Lists of the command line and of the file are merged by index: what the file has beyond these is blanked.
        void List(string name, IReadOnlyList<string> values, IEnumerable<int> inFile)
        {
            for (var i = 0; i < values.Count; i++) arguments.Add($"--MediaServer:{name}:{i}={values[i]}");
            foreach (var i in inFile.Where(i => i >= values.Count).Order())
                arguments.Add($"--MediaServer:{name}:{i}=");
        }
    }

    /// <summary>The indexes a list has in the server's appsettings.json; none when there is no such file.</summary>
    public static IReadOnlyList<int> FileIndexes(string program, string list)
    {
        var file = Path.Combine(Path.GetDirectoryName(Path.GetFullPath(program))!, "appsettings.json");
        if (!File.Exists(file)) return [];
        using var document = JsonDocument.Parse(File.ReadAllText(file),
            new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
        if (!Member(document.RootElement, "MediaServer", out var server) || !Member(server, list, out var values))
            return [];
        return values.ValueKind switch
        {
            JsonValueKind.Array => [.. Enumerable.Range(0, values.GetArrayLength())],
            JsonValueKind.Object => [.. values.EnumerateObject()
                .Select(p => int.TryParse(p.Name, NumberStyles.None, CultureInfo.InvariantCulture, out var i) ? i : -1)
                .Where(i => i >= 0)],
            _ => [],
        };

        // The configuration takes names in any case.
        static bool Member(JsonElement parent, string name, out JsonElement value)
        {
            value = default;
            if (parent.ValueKind != JsonValueKind.Object) return false;
            foreach (var property in parent.EnumerateObject())
            {
                if (!property.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) continue;
                value = property.Value;
                return true;
            }
            return false;
        }
    }

    /// <summary>One line to paste into a terminal: cmd or PowerShell on Windows, a shell elsewhere.</summary>
    public static string CommandLine(IEnumerable<string> words, bool windows) => string.Join(' ', words.Select(word =>
    {
        if (word.Length > 0 && word.All(c => char.IsLetterOrDigit(c) || "-_.:=/\\".Contains(c))) return word;
        if (!windows) return "'" + word.Replace("'", "'\\''") + "'";
        // A backslash before the closing quote would escape it.
        var trailing = word.Length - word.TrimEnd('\\').Length;
        return "\"" + word.Replace("\"", "\\\"") + new string('\\', trailing) + "\"";
    }));

    public static ServerSettings Load(string file) =>
        File.Exists(file) ? JsonSerializer.Deserialize<ServerSettings>(File.ReadAllText(file)) ?? new() : new();

    public void Save(string file)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(Path.GetFullPath(file))!);
        File.WriteAllText(file, JsonSerializer.Serialize(this, new JsonSerializerOptions { WriteIndented = true }));
    }
}
