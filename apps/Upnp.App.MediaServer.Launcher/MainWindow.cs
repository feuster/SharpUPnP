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
    private static readonly TimeSpan StopLimit = TimeSpan.FromSeconds(5);

    private readonly TextBox _program = Box(L.T("Server program"));
    private readonly TextBox _folders = Box(L.T("Media folders, one per line"), lines: 5);
    private readonly StackPanel _interfaces = new();
    private readonly TextBox _name = Box(L.T("Name"), L.T("SharpUPnP's default"));
    private readonly TextBox _port = Box(L.T("Port"), "8290");
    private readonly TextBox _allowedNames = Box(L.T("Further names"), "nas.example.org");
    private readonly CheckBox _webPage = new() { Content = L.T("Serve the web page") };
    private readonly TextBox _webPort = Box(L.T("Web page port"), L.T("same as Port"));
    private readonly TextBox _maxUsers = Box(L.T("Users at once"), L.T("no limit"));
    private readonly TextBox _ffmpeg = Box(L.T("ffmpeg program"), L.T("searched for"));
    // In the order of ServerSettings.Conversions.
    private readonly ComboBox _conversion = new()
    {
        ItemsSource = new[] { L.T("Light on the processor"), L.T("Balanced"), L.T("Small streams") },
    };
    // Shown only where there is an ffmpeg; their values are kept either way.
    private readonly Control[] _needFFmpeg;
    private readonly TextBox _state = Box(L.T("State folder"), L.T("default"));
    private readonly TextBox _rescan = Box(L.T("Rescan interval"), "01:00:00");
    private readonly CheckBox _savePreviews = new() { Content = L.T("Save preview pictures on the server") };
    private readonly CheckBox _softwareDecoding = new()
        { Content = L.T("Decode in software only (without -hwaccel auto)") };
    private readonly CheckBox _webUpload = new() { Content = L.T("Upload and delete files on the web page") };
    private readonly CheckBox _ftp = new() { Content = L.T("Serve FTP (with TLS)") };
    private readonly CheckBox _ftpPlain = new() { Content = L.T("FTP also without TLS (needed by the Windows Explorer; readable in the network)") };
    private readonly TextBox _ftpPort = Box(L.T("FTP port"), OperatingSystem.IsWindows() ? "21" : "2121");
    private readonly TextBox _user = Box(L.T("User name for upload and FTP"));
    private readonly TextBox _password = Box(L.T("Password for upload and FTP"));
    // Only the hash is kept: the password typed is turned into it when it is used.
    private string _hash = "";
    private readonly TextBox _command = Box(L.T("Command line"));
    private readonly TextBox _log = Box(L.T("Server log"), lines: 8);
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
        _start = Button(L.T("Start"), Start);
        _stop = Button(L.T("Stop"), Stop);
        _stop.IsEnabled = false;

        var rows = new StackPanel { Margin = new Thickness(16), Spacing = 10 };
        var settings = Button(L.T("Settings"), () => ThemeWindows.ShowSettings(this));
        settings.HorizontalAlignment = HorizontalAlignment.Right;
        rows.Children.Add(settings);
        Control[] Row(string label, Control input, params Control[] beside)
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
            var title = new TextBlock { Text = label, Margin = new Thickness(0, 6, 0, 0) };
            rows.Children.Add(title);
            rows.Children.Add(line);
            return [title, line];
        }

        Row(L.T("Server program"), _program, Button(L.T("Browse for the server program"), () => PickFile(_program)));
        Row(L.T("Media folders, one per line"), _folders, Button(L.T("Add folder"), AddFolder));
        Row(L.T("Network interfaces (none ticked: all)"), _interfaces);
        Row(L.T("Name"), _name);
        Row(L.T("Port"), _port);
        Row(L.T("Further names"), _allowedNames);
        Row(L.T("Users at once"), _maxUsers);
        rows.Children.Add(_webPage);
        Row(L.T("Web page port"), _webPort);
        Row(L.T("ffmpeg program"), _ffmpeg, Button(L.T("Browse for ffmpeg"), () => PickFile(_ffmpeg)));
        AutomationProperties.SetName(_conversion, L.T("Conversion"));
        _needFFmpeg = [.. Row(L.T("Conversion"), _conversion), _savePreviews, _softwareDecoding];
        rows.Children.Add(_softwareDecoding);
        rows.Children.Add(_savePreviews);
        Row(L.T("State folder"), _state, Button(L.T("Browse for the state folder"), PickState));
        Row(L.T("Rescan interval (hh:mm:ss)"), _rescan);
        rows.Children.Add(_webUpload);
        rows.Children.Add(_ftp);
        rows.Children.Add(_ftpPlain);
        Row(L.T("FTP port"), _ftpPort);
        Row(L.T("User name for upload and FTP"), _user);
        _password.PasswordChar = '•';
        Row(L.T("Password for upload and FTP"), _password);
        Row(L.T("Command line (in PowerShell, put & before it)"), _command, Button(L.T("Copy"), Copy));
        rows.Children.Add(new WrapPanel
        {
            ItemSpacing = 10,
            LineSpacing = 10,
            Margin = new Thickness(0, 8, 0, 0),
            Children =
            {
                _start, _stop,
                Button(L.T("Install service"), () => Service("install")),
                Button(L.T("Start service"), () => Service("start")),
                Button(L.T("Stop service"), () => Service("stop")),
                Button(L.T("Remove service"), () => Service("uninstall")),
            },
        });
        rows.Children.Add(_status);
        Row(L.T("Server log"), _log);
        Content = new ScrollViewer { Content = rows };

        Show(LoadSettings());
        foreach (var box in new[] { _program, _folders, _name, _port, _allowedNames,_webPort, _maxUsers, _ffmpeg, _state, _rescan,
            _ftpPort, _user, _password })
            box.TextChanged += (_, _) => Preview();
        foreach (var check in new[] { _webPage, _savePreviews, _softwareDecoding, _webUpload, _ftp, _ftpPlain })
            check.IsCheckedChanged += (_, _) => Preview();
        _conversion.SelectionChanged += (_, _) => Preview();
        Preview();
        if (_fromService && _status.Text is not { Length: > 0 })
            _status.Text = L.T("These are the values of the installed service.");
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
            _status.Text = L.F("The saved values cannot be read: {0}", e.Message);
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
        _allowedNames.Text = settings.AllowedNames;
        _webPage.IsChecked = settings.WebPage;
        _webPort.Text = settings.WebPort;
        _maxUsers.Text = settings.MaxUsers;
        _ffmpeg.Text = settings.FFmpegPath;
        _conversion.SelectedIndex = Math.Max(0, ServerSettings.Conversions.ToList().IndexOf(settings.Conversion));
        _state.Text = settings.StateDirectory;
        _rescan.Text = settings.RescanInterval;
        _savePreviews.IsChecked = settings.SavePreviews;
        _softwareDecoding.IsChecked = settings.SoftwareDecoding;
        _webUpload.IsChecked = settings.WebUpload;
        _ftp.IsChecked = settings.Ftp;
        _ftpPlain.IsChecked = settings.FtpPlain;
        _ftpPort.Text = settings.FtpPort;
        _user.Text = settings.User;
        _hash = settings.PasswordHash;
        _password.PlaceholderText = _hash.Length > 0 ? L.T("set; type to change") : L.T("none set");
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
        AllowedNames = Text(_allowedNames),
        WebPage = _webPage.IsChecked == true,
        WebPort = Text(_webPort),
        MaxUsers = Text(_maxUsers),
        FFmpegPath = Text(_ffmpeg),
        Conversion = ServerSettings.Conversions[Math.Max(0, _conversion.SelectedIndex)],
        StateDirectory = Text(_state),
        RescanInterval = Text(_rescan),
        SavePreviews = _savePreviews.IsChecked == true,
        SoftwareDecoding = _softwareDecoding.IsChecked == true,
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
        var ffmpeg = settings.FindsFFmpeg(Environment.GetEnvironmentVariable("PATH"));
        foreach (var control in _needFFmpeg) control.IsVisible = ffmpeg;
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
            _status.Text = L.F("appsettings.json beside the server cannot be read: {0}", e.Message);
        }
    }

    // Null, with the reason shown, when there is nothing that could be run.
    private (ServerSettings Settings, IReadOnlyList<string> Arguments)? Ready()
    {
        TakePassword();
        var settings = Read();
        Preview();
        if (_command.Text is not { Length: > 0 }) return null;
        if (!File.Exists(settings.Program)) _status.Text = L.T("Choose the server program.");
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
        _password.PlaceholderText = L.T("set; type to change");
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
            _status.Text = L.F("The values cannot be saved: {0}", e.Message);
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
            RedirectStandardInput = true,
        };
        foreach (var argument in arguments) start.ArgumentList.Add(argument);
        // Only for this server, not for a service or the command line shown.
        start.ArgumentList.Add("--MediaServer:StopWithInput=true");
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
            _status.Text = L.F("The server cannot be started: {0}", e.Message);
            server.Dispose();
            return;
        }
        _server = server;
        _stopping = false;
        _lines.Clear();
        _log.Text = "";
        _start.IsEnabled = false;
        _stop.IsEnabled = true;
        _status.Text = L.T("The server is running.");
        server.BeginOutputReadLine();
        server.BeginErrorReadLine();
    }

    private void Stop()
    {
        if (_server is not { } server) return;
        _stopping = true;
        try
        {
            // Asked to stop, so that it says goodbye on the network; one that does not listen is ended.
            server.StandardInput.Close();
            if (!server.WaitForExit(StopLimit)) server.Kill(entireProcessTree: true);
        }
        catch (Exception e) when (e is Win32Exception or InvalidOperationException or IOException)
        {
            _status.Text = L.F("The server cannot be stopped: {0}", e.Message);
        }
    }

    private void Ended(Process server)
    {
        var code = server.ExitCode;
        server.Dispose();
        _server = null;
        _start.IsEnabled = true;
        _stop.IsEnabled = false;
        _status.Text = _stopping || code == 0 ? L.T("The server has stopped.")
            : L.F("The server has ended with code {0}, see the log.", code);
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
            _status.Text = L.T("Choose the server program.");
            return;
        }
        string[] words = ["service", verb, .. arguments];
        var line = ServerSettings.CommandLine(words.Prepend(settings.Program), OperatingSystem.IsWindows());
        if (!OperatingSystem.IsWindows())
        {
            _command.Text = "sudo " + line;
            _status.Text = L.T("Run the command line above in a terminal.");
            return;
        }
        try
        {
            var code = await InstalledService.RunElevatedAsync(settings.Program, words);
            _status.Text = code == 0
                ? L.F("service {0}: done.", verb)
                : L.F("service {0} failed (code {1}). To see why, run in an administrator terminal: {2}", verb, code, line);
        }
        catch (Win32Exception e)
        {
            _status.Text = L.F("service {0} was not run: {1}", verb, e.Message);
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
