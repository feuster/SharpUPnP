using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Net;
using System.Net.NetworkInformation;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using Microsoft.Win32;

namespace Upnp.App.MediaServer.Launcher;

/// <summary>The media server as it is installed as a service: its program and where its web page is.</summary>
internal sealed record InstalledService(string Program, bool WebPage, int Port, int WebPort)
{
    /// <summary>Every setting of the service by its name below "MediaServer".</summary>
    public IReadOnlyDictionary<string, string> Settings { get; init; } = new Dictionary<string, string>();

    private const string UnitFile = "/etc/systemd/system/upnp-mediaserver.service";

    /// <summary>Null when no service is installed or it cannot be read.</summary>
    public static InstalledService? Find()
    {
        try
        {
            var line = OperatingSystem.IsWindows()
                ? Registry.GetValue(@"HKEY_LOCAL_MACHINE\SYSTEM\CurrentControlSet\Services\SharpUPnPMediaServer",
                    "ImagePath", null) as string
                : File.Exists(UnitFile)
                    ? File.ReadLines(UnitFile).FirstOrDefault(l => l.StartsWith("ExecStart=", StringComparison.Ordinal))
                        ?["ExecStart=".Length..]
                    : null;
            if (line is null) return null;
            var unit = !OperatingSystem.IsWindows();
            var file = Path.Combine(Path.GetDirectoryName(Parse(line, null, unit).Program)!, "appsettings.json");
            return Parse(line, File.Exists(file) ? File.ReadAllText(file) : null, unit);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException
            or System.Security.SecurityException or ArgumentException)
        {
            return null;
        }
    }

    /// <param name="line">What the service is started with.</param>
    /// <param name="file">The content of the appsettings.json beside the program, if there is one.</param>
    /// <param name="unit">The line is written as in a systemd unit.</param>
    public static InstalledService Parse(string line, string? file, bool unit = false)
    {
        var words = Words(line, unit);
        var settings = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase);
        if (file is not null)
        {
            using var document = JsonDocument.Parse(file,
                new JsonDocumentOptions { CommentHandling = JsonCommentHandling.Skip, AllowTrailingCommas = true });
            if (document.RootElement.TryGetProperty("MediaServer", out var server)) Read(settings, "", server);
        }
        // The command line counts before the file.
        const string prefix = "--MediaServer:";
        foreach (var word in words.Skip(1).Where(w => w.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)))
            if (word.IndexOf('=') is var at and > 0) settings[word[prefix.Length..at]] = word[(at + 1)..];

        int Number(string name, int otherwise) => int.TryParse(settings.GetValueOrDefault(name), NumberStyles.None,
            CultureInfo.InvariantCulture, out var number) ? number : otherwise;

        return new(words.FirstOrDefault() ?? "",
            !bool.TryParse(settings.GetValueOrDefault("WebPage"), out var web) || web,
            Number("Port", 8290), Number("WebPort", 0))
        {
            Settings = settings,
        };

        // Lists get the names the command line uses: "Folders:0".
        static void Read(Dictionary<string, string> into, string name, JsonElement value)
        {
            switch (value.ValueKind)
            {
                case JsonValueKind.Object:
                    foreach (var property in value.EnumerateObject())
                        Read(into, name.Length == 0 ? property.Name : $"{name}:{property.Name}", property.Value);
                    break;
                case JsonValueKind.Array:
                    var index = 0;
                    foreach (var entry in value.EnumerateArray()) Read(into, $"{name}:{index++}", entry);
                    break;
                default:
                    into[name] = value.ToString();
                    break;
            }
        }
    }

    /// <summary>What the service runs with, for the fields of the window.</summary>
    public ServerSettings Window()
    {
        string Value(string name) => Settings.GetValueOrDefault(name) ?? "";

        IReadOnlyList<string> List(string name) => [.. Settings
            .Where(s => s.Key.StartsWith(name + ":", StringComparison.OrdinalIgnoreCase) && s.Value.Length > 0)
            .OrderBy(s => int.TryParse(s.Key.AsSpan(name.Length + 1), out var i) ? i : int.MaxValue)
            .Select(s => s.Value)];

        return new()
        {
            Program = Program,
            Folders = List("Folders"),
            Interfaces = List("Interfaces"),
            FriendlyName = Value("FriendlyName"),
            Port = Value("Port"),
            WebPage = WebPage,
            WebPort = Value("WebPort"),
            MaxUsers = Value("MaxUsers"),
            AllowedNames = Value("AllowedNames"),
            FFmpegPath = Value("FFmpegPath"),
            Conversion = ServerSettings.Conversions.FirstOrDefault(
                c => c.Equals(Value("Conversion"), StringComparison.OrdinalIgnoreCase)) ?? "light",
            StateDirectory = Value("StateDirectory"),
            RescanInterval = Value("RescanInterval"),
            SavePreviews = bool.TryParse(Value("SavePreviews"), out var save) && save,
            SoftwareDecoding = bool.TryParse(Value("SoftwareDecoding"), out var software) && software,
            WebUpload = bool.TryParse(Value("WebUpload"), out var upload) && upload,
            Ftp = bool.TryParse(Value("Ftp"), out var ftp) && ftp,
            FtpPlain = bool.TryParse(Value("FtpPlain"), out var plain) && plain,
            FtpPort = Value("FtpPort"),
            User = Value("User"),
            PasswordHash = Value("PasswordHash"),
        };
    }

    /// <summary>The words of a command line: as Windows takes it apart, or as systemd does a unit's.</summary>
    public static IReadOnlyList<string> Words(string line, bool unit)
    {
        var words = new List<string>();
        var word = new StringBuilder();
        bool quoted = false, any = false;
        for (var i = 0; i < line.Length; i++)
        {
            var c = line[i];
            if (c == '\\')
            {
                var count = 1;
                while (i + count < line.Length && line[i + count] == '\\') count++;
                var quote = i + count < line.Length && line[i + count] == '"';
                // Windows: backslashes only escape before a quote. systemd: each pair is one.
                word.Append('\\', unit || quote ? count / 2 : count);
                i += count - 1;
                if (count % 2 == 1 && quote) word.Append(line[++i]);
                any = true;
            }
            else if (c == '"') (quoted, any) = (!quoted, true);
            else if (!quoted && c is ' ' or '\t' or '\r' or '\n')
            {
                if (any) words.Add(word.ToString());
                word.Clear();
                any = false;
            }
            else
            {
                // systemd doubles these to mean themselves.
                if (unit && c is '%' or '$' && i + 1 < line.Length && line[i + 1] == c) i++;
                word.Append(c);
                any = true;
            }
        }
        if (any) words.Add(word.ToString());
        return words;
    }

    /// <summary>The web page as this computer opens it, or null. Only a web port of its own answers on localhost.</summary>
    public string? Page(IPAddress? lan) => !WebPage ? null : WebPort > 0 ? Url("localhost", WebPort) : Address(lan);

    /// <summary>The web page as others in the network open it, or null.</summary>
    public string? Address(IPAddress? lan)
    {
        // Port 0: the server takes any, which cannot be known here.
        var port = WebPort > 0 ? WebPort : Port;
        return WebPage && port > 0 && lan is not null ? Url(lan.ToString(), port) : null;
    }

    private static string Url(string host, int port) => port == 80 ? $"http://{host}/" : $"http://{host}:{port}/";

    /// <summary>The IPv4 address others reach this computer by: of an adapter with a gateway, not a virtual one.</summary>
    public static IPAddress? LanAddress() => NetworkInterface.GetAllNetworkInterfaces()
        .Where(a => a.OperationalStatus == OperationalStatus.Up
            && a.NetworkInterfaceType != NetworkInterfaceType.Loopback)
        .Select(a => a.GetIPProperties())
        .OrderByDescending(p => p.GatewayAddresses.Any(g => g.Address.AddressFamily == AddressFamily.InterNetwork))
        .SelectMany(p => p.UnicastAddresses)
        .Select(a => a.Address)
        .FirstOrDefault(a => a.AddressFamily == AddressFamily.InterNetwork);

    /// <summary>Runs the server's "service" command with administrator rights, which Windows asks for.
    /// Returns its exit code.</summary>
    /// <exception cref="Win32Exception">It was not run, for instance because the rights were refused.</exception>
    public static async Task<int> RunElevatedAsync(string program, IEnumerable<string> words)
    {
        var start = new ProcessStartInfo(program) { UseShellExecute = true, Verb = "runas" };
        foreach (var word in words) start.ArgumentList.Add(word);
        using var process = Process.Start(start)!;
        await process.WaitForExitAsync();
        return process.ExitCode;
    }
}
