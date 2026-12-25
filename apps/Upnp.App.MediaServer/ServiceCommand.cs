using System.Diagnostics;
using System.Text;

namespace Upnp.App.MediaServer;

/// <summary>"service install|start|stop|uninstall": the program as a Windows service or a systemd unit.</summary>
internal static class ServiceCommand
{
    private const string WindowsName = "SharpUPnPMediaServer";
    private const string DisplayName = "SharpUPnP Media Server";
    private const string Description = "Shares the media folders with UPnP and DLNA devices and serves a web page.";
    private const string UnitName = "upnp-mediaserver";
    private const string UnitFile = "/etc/systemd/system/" + UnitName + ".service";
    private const string LocalService = "NT AUTHORITY\\LocalService";

    public const string Usage = "usage: service <install|start|stop|uninstall> [--MediaServer:<name>=<value> ...]";

    public static bool IsVerb(string verb) => verb is "install" or "start" or "stop" or "uninstall";

    /// <summary>Runs a verb; <paramref name="settings"/> are those the installed service starts with.</summary>
    public static int Run(string verb, string[] settings)
    {
        if (!OperatingSystem.IsWindows() && !OperatingSystem.IsLinux())
            return Fail("Services are supported on Windows and on Linux with systemd only.");
        if (!Environment.IsPrivilegedProcess)
            return Fail(OperatingSystem.IsWindows()
                ? "Run this in a terminal that was started as administrator."
                : "Run this as root, for example with sudo.");
        try
        {
            if (OperatingSystem.IsWindows()) Windows(verb, settings);
            else Linux(verb, settings);
            return 0;
        }
        catch (Exception e) when (e is InvalidOperationException or ArgumentException or IOException
            or UnauthorizedAccessException or System.ComponentModel.Win32Exception)
        {
            return Fail(e.Message);
        }
    }

    private static int Fail(string message)
    {
        Console.Error.WriteLine(message);
        return 1;
    }

    private static string Program()
    {
        var program = Environment.ProcessPath!;
        // Run by "dotnet x.dll" the service would start the runtime alone.
        if (Path.GetFileNameWithoutExtension(program).Equals("dotnet", StringComparison.OrdinalIgnoreCase))
            throw new InvalidOperationException("Install from the published program, not through dotnet.");
        return program;
    }

    /// <summary>A service starts elsewhere than this terminal: paths are made absolute.</summary>
    internal static string[] Absolute(IEnumerable<string> settings) => [.. settings.Select(setting =>
    {
        var at = setting.IndexOf('=');
        if (at < 0) throw new ArgumentException($"Write settings as --name=value: '{setting}'.");
        var (key, value) = (setting[..at], setting[(at + 1)..]);
        var isPath = key.Contains("MediaServer:Folders:", StringComparison.OrdinalIgnoreCase)
            || key.EndsWith("MediaServer:FFmpegPath", StringComparison.OrdinalIgnoreCase)
            || key.EndsWith("MediaServer:StateDirectory", StringComparison.OrdinalIgnoreCase);
        return isPath && value.Length > 0 ? $"{key}={Path.GetFullPath(value)}" : setting;
    })];

    /// <summary>One command line as a Windows program takes it apart again.</summary>
    internal static string WindowsCommandLine(string program, IEnumerable<string> arguments)
    {
        var line = new StringBuilder($"\"{program}\"");
        foreach (var argument in arguments)
        {
            line.Append(' ');
            if (argument.Length > 0 && !argument.Any(c => c is ' ' or '\t' or '"'))
            {
                line.Append(argument);
                continue;
            }
            line.Append('"');
            var backslashes = 0;
            foreach (var c in argument)
            {
                if (c == '\\') { backslashes++; continue; }
                // Before a quote every backslash has to be doubled.
                line.Append('\\', c == '"' ? backslashes * 2 + 1 : backslashes).Append(c);
                backslashes = 0;
            }
            line.Append('\\', backslashes * 2).Append('"');
        }
        // Windows takes 32767 characters at most, and sc.exe gets the line with its quotes escaped once more.
        var text = line.ToString();
        if (text.Length + text.Count(c => c == '"') > 32_000)
            throw new ArgumentException("The settings are too long for a Windows service: name fewer media folders "
                + "here, or list them in appsettings.json.");
        return text;
    }

    /// <summary>The systemd unit that starts <paramref name="program"/>.</summary>
    internal static string Unit(string program, IEnumerable<string> arguments)
    {
        static string Quote(string text)
        {
            if (text.Any(char.IsControl)) throw new ArgumentException("A setting holds a control character.");
            return "\"" + text.Replace("\\", "\\\\").Replace("\"", "\\\"").Replace("%", "%%").Replace("$", "$$") + "\"";
        }

        var start = "ExecStart=" + string.Join(' ', arguments.Prepend(program).Select(Quote));
        using var stream = typeof(ServiceCommand).Assembly.GetManifestResourceStream("upnp-mediaserver.service")!;
        using var reader = new StreamReader(stream);
        var lines = reader.ReadToEnd().ReplaceLineEndings("\n").Split('\n')
            .Select(line => line.StartsWith("ExecStart=", StringComparison.Ordinal) ? start : line);
        return string.Join('\n', lines);
    }

    private static void Windows(string verb, string[] settings)
    {
        var system = Environment.SystemDirectory;
        var sc = Path.Combine(system, "sc.exe");
        switch (verb)
        {
            case "start" or "stop":
                Call(sc, verb, WindowsName);
                break;
            case "uninstall":
                // 1060: there is no such service, and nothing to wait for.
                if (Start(sc, "query", WindowsName).Exit == 1060)
                    throw new InvalidOperationException("The service is not installed.");
                // Not running is fine.
                Start(sc, "stop", WindowsName);
                for (var i = 0; i < 60 && !Start(sc, "query", WindowsName).Output.Contains(": 1 ", StringComparison.Ordinal); i++)
                    Thread.Sleep(500);
                Call(sc, "delete", WindowsName);
                var extracted = Path.Combine(AppContext.BaseDirectory, "extract");
                if (Directory.Exists(extracted)) Directory.Delete(extracted, recursive: true);
                Console.WriteLine($"Removed. A firewall rule of yours is removed with:\n"
                    + $"  netsh advfirewall firewall delete rule name=\"{DisplayName}\"");
                break;
            default:
                var program = Program();
                var line = WindowsCommandLine(program, Absolute(settings));
                Call(sc, "create", WindowsName, "binPath=", line, "start=", "auto", "obj=", LocalService,
                    "DisplayName=", DisplayName);
                Call(sc, "description", WindowsName, Description);
                // The libraries inside the program are unpacked where only administrators and the service may write:
                // the shared temporary folder would let others slip in their own.
                var unpack = Directory.CreateDirectory(Path.Combine(AppContext.BaseDirectory, "extract")).FullName;
                Call(Path.Combine(system, "icacls.exe"), unpack, "/grant", "*S-1-5-19:(OI)(CI)M");
                Call(Path.Combine(system, "reg.exe"), "add",
                    $@"HKLM\SYSTEM\CurrentControlSet\Services\{WindowsName}", "/v", "Environment",
                    "/t", "REG_MULTI_SZ", "/d", $"DOTNET_BUNDLE_EXTRACT_BASE_DIR={unpack}", "/f");
                Console.WriteLine($"Installed, running as {LocalService}: {line}\n"
                    + "Start it with: service start\n"
                    + "Other devices reach it once the firewall lets it in:\n"
                    + $"  netsh advfirewall firewall add rule name=\"{DisplayName}\" dir=in action=allow "
                    + $"program=\"{program}\" profile=private");
                break;
        }
    }

    private static void Linux(string verb, string[] settings)
    {
        switch (verb)
        {
            case "start" or "stop":
                Call("/usr/bin/systemctl", verb, UnitName);
                break;
            case "uninstall":
                if (!File.Exists(UnitFile)) throw new InvalidOperationException("The service is not installed.");
                Call("/usr/bin/systemctl", "disable", "--now", UnitName);
                File.Delete(UnitFile);
                Call("/usr/bin/systemctl", "daemon-reload");
                Console.WriteLine("Removed.");
                break;
            default:
                if (File.Exists(UnitFile))
                    throw new InvalidOperationException($"{UnitFile} exists already: service uninstall removes it.");
                var unit = Unit(Program(), Absolute(settings));
                File.WriteAllText(UnitFile, unit);
                Call("/usr/bin/systemctl", "daemon-reload");
                Call("/usr/bin/systemctl", "enable", UnitName);
                Console.WriteLine($"Installed as {UnitFile}. Start it with: service start\n"
                    + "The service runs as a user of its own: the program and the media must be readable by everyone.");
                break;
        }
    }

    private static (int Exit, string Output) Start(string program, params string[] arguments)
    {
        var start = new ProcessStartInfo(program) { UseShellExecute = false, RedirectStandardOutput = true,
            RedirectStandardError = true };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        using var process = Process.Start(start)!;
        var error = process.StandardError.ReadToEndAsync();
        var output = process.StandardOutput.ReadToEnd();
        process.WaitForExit();
        return (process.ExitCode, output + error.Result);
    }

    private static void Call(string program, params string[] arguments)
    {
        var (exit, output) = Start(program, arguments);
        if (exit != 0)
            throw new InvalidOperationException($"{Path.GetFileName(program)} {arguments[0]} failed: {output.Trim()}");
    }
}
