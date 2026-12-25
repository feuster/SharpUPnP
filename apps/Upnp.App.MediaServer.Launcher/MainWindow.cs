using System.ComponentModel;
using System.Diagnostics;
using System.Globalization;
using System.Text;
using System.Text.Json;
using Avalonia;
using Avalonia.Automation;
using Avalonia.Controls;
using Avalonia.Input.Platform;
using Avalonia.Layout;
using Avalonia.Media;
using Avalonia.Platform;
using Avalonia.Platform.Storage;
using Avalonia.Threading;
using Upnp.Core;
using Upnp.Ssdp;

namespace Upnp.App.MediaServer.Launcher;

internal sealed class MainWindow : Window
{
    private const int LogLines = 500;

    private readonly TextBox _program = Box("Server program");
    private readonly TextBox _folders = Box("Media folders, one per line", lines: 5);
    private readonly StackPanel _interfaces = new();
    private readonly TextBox _name = Box("Name", "SharpUPnP's default");
    private readonly TextBox _port = Box("Port", "8290");
    private readonly CheckBox _webPage = new() { Content = "Serve the web page" };
    private readonly TextBox _webPort = Box("Web page port", "same as Port");
    private readonly TextBox _ffmpeg = Box("ffmpeg program", "searched for");
    private readonly TextBox _state = Box("State folder", "default");
    private readonly TextBox _rescan = Box("Rescan interval", "01:00:00");
    private readonly CheckBox _webUpload = new() { Content = "Upload and delete files on the web page" };
    private readonly CheckBox _ftp = new() { Content = "Serve FTP (with TLS)" };
    private readonly CheckBox _ftpPlain = new() { Content = "FTP also without TLS (needed by the Windows Explorer; readable in the network)" };
    private readonly TextBox _ftpPort = Box("FTP port", OperatingSystem.IsWindows() ? "21" : "2121");
    private readonly TextBox _user = Box("User name for upload and FTP");
    private readonly TextBox _password = Box("Password for upload and FTP");
    // Only the hash is kept: the password typed is turned into it when it is used.
    private string _hash = "";
    private readonly TextBox _command = Box("Command line");
    private readonly TextBox _log = Box("Server log", lines: 8);
    private readonly TextBlock _status = new() { TextWrapping = TextWrapping.Wrap };
    private readonly Button _start;
    private readonly Button _stop;
    private readonly Queue<string> _lines = new();
    private Process? _server;
    // Ending the server on Windows gives a code that would otherwise look like a failure.
    private bool _stopping;
    private bool _fromService;

    public MainWindow()
    {
        Title = "SharpUPnP Media Server Launcher " + Banner.Version;
        Width = 760;
        Height = 820;
        Icon = new WindowIcon(AssetLoader.Open(new Uri("avares://Upnp.App.MediaServer.Launcher/Assets/icon.ico")));
        AutomationProperties.SetLiveSetting(_status, AutomationLiveSetting.Polite);
        _command.IsReadOnly = _log.IsReadOnly = true;
        _command.TextWrapping = TextWrapping.Wrap;
        _start = Button("Start", Start);
        _stop = Button("Stop", Stop);
        _stop.IsEnabled = false;

        var rows = new StackPanel { Margin = new Thickness(16), Spacing = 10 };
        var settings = Button("Settings", () => ThemeWindows.ShowSettings(this));
        settings.HorizontalAlignment = HorizontalAlignment.Right;
        rows.Children.Add(settings);
        void Row(string label, Control input, params Control[] beside)
        {
            var line = new DockPanel();
            foreach (var control in beside.Reverse())
            {
                control.Margin = new Thickness(12, 0, 0, 0);
                control.VerticalAlignment = VerticalAlignment.Top;
                DockPanel.SetDock(control, Dock.Right);
                line.Children.Add(control);
            }
            line.Children.Add(input);
            rows.Children.Add(new TextBlock { Text = label, Margin = new Thickness(0, 6, 0, 0) });
            rows.Children.Add(line);
        }

        Row("Server program", _program, Button("Browse for the server program", () => PickFile(_program)));
        Row("Media folders, one per line", _folders, Button("Add folder", AddFolder));
        Row("Network interfaces (none ticked: all)", _interfaces);
        Row("Name", _name);
        Row("Port", _port);
        rows.Children.Add(_webPage);
        Row("Web page port", _webPort);
        Row("ffmpeg program", _ffmpeg, Button("Browse for ffmpeg", () => PickFile(_ffmpeg)));
        Row("State folder", _state, Button("Browse for the state folder", PickState));
        Row("Rescan interval (hh:mm:ss)", _rescan);
        rows.Children.Add(_webUpload);
        rows.Children.Add(_ftp);
        rows.Children.Add(_ftpPlain);
        Row("FTP port", _ftpPort);
        Row("User name for upload and FTP", _user);
        _password.PasswordChar = '•';
        Row("Password for upload and FTP", _password);
        Row("Command line (in PowerShell, put & before it)", _command, Button("Copy", Copy));
        rows.Children.Add(new WrapPanel
        {
            ItemSpacing = 10,
            LineSpacing = 10,
            Margin = new Thickness(0, 8, 0, 0),
            Children =
            {
                _start, _stop,
                Button("Install service", () => Service("install")),
                Button("Start service", () => Service("start")),
                Button("Stop service", () => Service("stop")),
                Button("Remove service", () => Service("uninstall")),
            },
        });
        rows.Children.Add(_status);
        Row("Server log", _log);
        Content = new ScrollViewer { Content = rows };

        Show(LoadSettings());
        foreach (var box in new[] { _program, _folders, _name, _port, _webPort, _ffmpeg, _state, _rescan,
            _ftpPort, _user, _password })
            box.TextChanged += (_, _) => Preview();
        foreach (var check in new[] { _webPage, _webUpload, _ftp, _ftpPlain })
            check.IsCheckedChanged += (_, _) => Preview();
        Preview();
        if (_fromService && _status.Text is not { Length: > 0 })
            _status.Text = "These are the values of the installed service.";
    }

    protected override void OnClosing(WindowClosingEventArgs e)
    {
        Save();
        Stop();
        base.OnClosing(e);
    }

    private static TextBox Box(string name, string? placeholder = null, int lines = 1)
    {
        var box = new TextBox { PlaceholderText = placeholder };
        if (lines > 1)
        {
            box.AcceptsReturn = true;
            box.Height = lines * 22;
        }
        AutomationProperties.SetName(box, name);
        return box;
    }

    private static Button Button(string text, Action click)
    {
        var button = new Button { Content = text };
        button.Click += (_, _) => click();
        return button;
    }

    private ServerSettings LoadSettings()
    {
        // An installed service is what runs: its values are shown, whatever was saved here before.
        if (InstalledService.Find() is { } service)
        {
            _fromService = true;
            return service.Window();
        }
        var settings = new ServerSettings();
        try
        {
            settings = ServerSettings.Load(ServerSettings.DefaultFile);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException)
        {
            _status.Text = $"The saved values cannot be read: {e.Message}";
        }
        if (settings.Program.Length > 0) return settings;
        // The setup and the release archives put the server beside the launcher.
        var beside = Path.Combine(AppContext.BaseDirectory,
            OperatingSystem.IsWindows() ? "Upnp.App.MediaServer.exe" : "Upnp.App.MediaServer");
        return File.Exists(beside) ? settings with { Program = beside } : settings;
    }

    private void Show(ServerSettings settings)
    {
        _program.Text = settings.Program;
        _folders.Text = string.Join(Environment.NewLine, settings.Folders);
        _name.Text = settings.FriendlyName;
        _port.Text = settings.Port;
        _webPage.IsChecked = settings.WebPage;
        _webPort.Text = settings.WebPort;
        _ffmpeg.Text = settings.FFmpegPath;
        _state.Text = settings.StateDirectory;
        _rescan.Text = settings.RescanInterval;
        _webUpload.IsChecked = settings.WebUpload;
        _ftp.IsChecked = settings.Ftp;
        _ftpPlain.IsChecked = settings.FtpPlain;
        _ftpPort.Text = settings.FtpPort;
        _user.Text = settings.User;
        _hash = settings.PasswordHash;
        _password.PlaceholderText = _hash.Length > 0 ? "set; type to change" : "none set";
        var adapters = NetworkInterfaceProvider.GetAdapters().Select(a => a.Name).ToList();
        // A chosen adapter that is not there now stays in the list, or saving would lose it.
        foreach (var name in adapters.Union(settings.Interfaces))
        {
            var box = new CheckBox
            {
                Content = new TextBlock { Text = name },
                IsChecked = settings.Interfaces.Contains(name),
                Tag = name,
            };
            AutomationProperties.SetName(box, name);
            box.IsCheckedChanged += (_, _) => Preview();
            _interfaces.Children.Add(box);
        }
    }

    private ServerSettings Read() => new()
    {
        Program = Text(_program),
        Folders = [.. (_folders.Text ?? "").Split('\n').Select(f => f.Trim()).Where(f => f.Length > 0)],
        Interfaces = [.. _interfaces.Children.OfType<CheckBox>().Where(c => c.IsChecked == true)
            .Select(c => (string)c.Tag!)],
        FriendlyName = Text(_name),
        Port = Text(_port),
        WebPage = _webPage.IsChecked == true,
        WebPort = Text(_webPort),
        FFmpegPath = Text(_ffmpeg),
        StateDirectory = Text(_state),
        RescanInterval = Text(_rescan),
        WebUpload = _webUpload.IsChecked == true,
        Ftp = _ftp.IsChecked == true,
        FtpPlain = _ftpPlain.IsChecked == true,
        FtpPort = Text(_ftpPort),
        User = Text(_user),
        // A stand-in until it is used: making the hash at every letter would take too long.
        PasswordHash = _password.Text is { Length: > 0 } ? "(made when used)" : _hash,
    };

    private static string Text(TextBox box) => box.Text?.Trim() ?? "";

    private static IReadOnlyList<string> Arguments(ServerSettings settings) => settings.Program.Length == 0
        ? settings.Arguments([], [])
        : settings.Arguments(ServerSettings.FileIndexes(settings.Program, "Folders"),
            ServerSettings.FileIndexes(settings.Program, "Interfaces"));

    private void Preview()
    {
        var settings = Read();
        try
        {
            _command.Text = ServerSettings.CommandLine(Arguments(settings).Prepend(settings.Program),
                OperatingSystem.IsWindows());
            _status.Text = settings.Problem() ?? "";
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException or JsonException
            or ArgumentException or NotSupportedException)
        {
            _command.Text = "";
            _status.Text = $"appsettings.json beside the server cannot be read: {e.Message}";
        }
    }

    // Null, with the reason shown, when there is nothing that could be run.
    private (ServerSettings Settings, IReadOnlyList<string> Arguments)? Ready()
    {
        TakePassword();
        var settings = Read();
        Preview();
        if (_command.Text is not { Length: > 0 }) return null;
        if (!File.Exists(settings.Program)) _status.Text = "Choose the server program.";
        // The message is far below: the field it is about comes into view with the focus.
        if ((settings.WebUpload || settings.Ftp) && settings.User.Length == 0) _user.Focus();
        else if ((settings.WebUpload || settings.Ftp) && settings.PasswordHash.Length == 0) _password.Focus();
        if (_status.Text is { Length: > 0 }) return null;
        Save();
        return (settings, Arguments(settings));
    }

    // What is saved, copied or run holds the hash of the password typed, never a stand-in.
    private void TakePassword()
    {
        if (_password.Text is not { Length: > 0 } password) return;
        _hash = PasswordHash.Create(password);
        _password.Text = "";
        _password.PlaceholderText = "set; type to change";
    }

    private void Save()
    {
        TakePassword();
        try
        {
            Read().Save(ServerSettings.DefaultFile);
        }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException)
        {
            _status.Text = $"The values cannot be saved: {e.Message}";
        }
    }

    private void Start()
    {
        if (_server is not null || Ready() is not var (settings, arguments)) return;
        var start = new ProcessStartInfo(settings.Program)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            RedirectStandardOutput = true,
            RedirectStandardError = true,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        // Redirected, a .NET program writes in the code page of its console, which on Windows is the OEM one.
        if (OperatingSystem.IsWindows())
            start.StandardOutputEncoding = start.StandardErrorEncoding = CodePagesEncodingProvider.Instance
                .GetEncoding(CultureInfo.CurrentCulture.TextInfo.OEMCodePage) ?? Encoding.UTF8;
        var server = new Process { StartInfo = start, EnableRaisingEvents = true };
        server.OutputDataReceived += (_, e) => Log(e.Data);
        server.ErrorDataReceived += (_, e) => Log(e.Data);
        server.Exited += (_, _) => Dispatcher.UIThread.Post(() => Ended(server));
        try
        {
            server.Start();
        }
        catch (Win32Exception e)
        {
            _status.Text = $"The server cannot be started: {e.Message}";
            server.Dispose();
            return;
        }
        _server = server;
        _stopping = false;
        _lines.Clear();
        _log.Text = "";
        _start.IsEnabled = false;
        _stop.IsEnabled = true;
        _status.Text = "The server is running.";
        server.BeginOutputReadLine();
        server.BeginErrorReadLine();
    }

    private void Stop()
    {
        if (_server is not { } server) return;
        _stopping = true;
        try
        {
            // shortcut: on Windows the server is ended without its goodbye on the network, so control points list it
            // until the announcement runs out; give the server a way to be asked to stop if that matters.
            if (OperatingSystem.IsWindows()) server.Kill(entireProcessTree: true);
            else Process.Start("kill", [server.Id.ToString()]).Dispose();
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException)
        {
            _status.Text = $"The server cannot be stopped: {e.Message}";
        }
    }

    private void Ended(Process server)
    {
        var code = server.ExitCode;
        server.Dispose();
        _server = null;
        _start.IsEnabled = true;
        _stop.IsEnabled = false;
        _status.Text = _stopping || code == 0 ? "The server has stopped." : $"The server has ended with code {code}, see the log.";
    }

    private void Log(string? line)
    {
        if (line is null) return;
        Dispatcher.UIThread.Post(() =>
        {
            _lines.Enqueue(line);
            while (_lines.Count > LogLines) _lines.Dequeue();
            _log.Text = string.Join(Environment.NewLine, _lines);
            // The start of the last line: at its end a long line would scroll the others out of sight.
            _log.CaretIndex = _log.Text.LastIndexOf('\n') + 1;
        });
    }

    // Installing and removing need administrator rights: Windows asks for them, on Linux it is the user's sudo.
    private async void Service(string verb)
    {
        var settings = Read();
        IReadOnlyList<string> arguments = [];
        if (verb == "install")
        {
            if (Ready() is not var (_, all)) return;
            arguments = all;
        }
        else if (!File.Exists(settings.Program))
        {
            _status.Text = "Choose the server program.";
            return;
        }
        string[] words = ["service", verb, .. arguments];
        var line = ServerSettings.CommandLine(words.Prepend(settings.Program), OperatingSystem.IsWindows());
        if (!OperatingSystem.IsWindows())
        {
            _command.Text = "sudo " + line;
            _status.Text = "Run the command line above in a terminal.";
            return;
        }
        try
        {
            var code = await InstalledService.RunElevatedAsync(settings.Program, words);
            _status.Text = code == 0
                ? $"service {verb}: done."
                : $"service {verb} failed (code {code}). To see why, run in an administrator terminal: {line}";
        }
        catch (Win32Exception e)
        {
            _status.Text = $"service {verb} was not run: {e.Message}";
        }
    }

    private async void AddFolder()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new() { AllowMultiple = true });
        foreach (var path in folders.Select(f => f.TryGetLocalPath()).OfType<string>())
            _folders.Text = string.IsNullOrWhiteSpace(_folders.Text)
                ? path
                : _folders.Text.TrimEnd() + Environment.NewLine + path;
    }

    private async void PickState()
    {
        var folders = await StorageProvider.OpenFolderPickerAsync(new());
        if (folders.Count > 0 && folders[0].TryGetLocalPath() is { } path) _state.Text = path;
    }

    private async void PickFile(TextBox box)
    {
        var files = await StorageProvider.OpenFilePickerAsync(new());
        if (files.Count > 0 && files[0].TryGetLocalPath() is { } path) box.Text = path;
    }

    private async void Copy()
    {
        if (_password.Text is { Length: > 0 })
        {
            TakePassword();
            Preview();
        }
        if (Clipboard is { } clipboard) await clipboard.SetTextAsync(_command.Text);
    }
}
