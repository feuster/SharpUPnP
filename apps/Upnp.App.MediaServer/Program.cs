using System.Globalization;
using System.Runtime.InteropServices;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Hosting.WindowsServices;
using Microsoft.Extensions.Logging;
using Upnp.App.MediaServer;
using Upnp.Core;
using Upnp.Hosting;
using Upnp.Server;
using Upnp.Ssdp;

Console.WriteLine(Banner.Line("Media Server"));
string? verb = null;
if (args is ["service", ..])
{
    if (args.Length < 2 || !ServiceCommand.IsVerb(args[1]))
    {
        Console.Error.WriteLine(ServiceCommand.Usage);
        return 2;
    }
    (verb, args) = (args[1], args[2..]);
    // Only installing needs the settings.
    if (verb != "install") return ServiceCommand.Run(verb, []);
}

// A Windows service starts in System32, so the settings are looked for beside the program.
var builder = Host.CreateApplicationBuilder(new HostApplicationBuilderSettings
{
    Args = args,
    ContentRootPath = AppContext.BaseDirectory,
});
builder.Services.AddWindowsService(o => o.ServiceName = "SharpUPnP Media Server");
builder.Services.AddSystemd();

var settings = builder.Configuration.GetSection("MediaServer");
var folders = new FolderLibraryOptions();
foreach (var folder in settings.GetSection("Folders").GetChildren())
    if (!string.IsNullOrWhiteSpace(folder.Value)) folders.Folders.Add(folder.Value);
if (folders.Folders.Count == 0)
{
    Console.Error.WriteLine("No media folder. Set MediaServer:Folders in appsettings.json, "
        + "or pass --MediaServer:Folders:0=<path>.");
    return 1;
}

if (settings["RescanInterval"] is { Length: > 0 } text)
{
    // Exactly hours, minutes and seconds: a bare "5" would otherwise mean five days.
    if (!TimeSpan.TryParseExact(text, @"hh\:mm\:ss", CultureInfo.InvariantCulture, out var every)
        || (every > TimeSpan.Zero && every < TimeSpan.FromMinutes(1)))
    {
        Console.Error.WriteLine("MediaServer:RescanInterval must be hh:mm:ss, at least 00:01:00, or 00:00:00 for never.");
        return 1;
    }
    folders.RescanInterval = every;
}
int? port = 8290;
if (settings["Port"] is { Length: > 0 } number)
{
    if (!ushort.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
    {
        Console.Error.WriteLine("MediaServer:Port must be a number from 0 to 65535.");
        return 1;
    }
    port = parsed;
}
int? webPort = null;
if (settings["WebPort"] is { Length: > 0 } webNumber)
{
    if (!ushort.TryParse(webNumber, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
    {
        Console.Error.WriteLine("MediaServer:WebPort must be a number from 0 to 65535.");
        return 1;
    }
    // 0: the page shares the port of the device.
    if (parsed != 0) webPort = parsed;
}
var maxUsers = 0;
if (settings["MaxUsers"] is { Length: > 0 } users
    && !int.TryParse(users, NumberStyles.None, CultureInfo.InvariantCulture, out maxUsers))
{
    Console.Error.WriteLine("MediaServer:MaxUsers must be a number from 0 up; 0 for no limit.");
    return 1;
}
var interfaces = settings.GetSection("Interfaces").GetChildren().Select(c => c.Value)
    .OfType<string>().Where(v => !string.IsNullOrWhiteSpace(v)).ToList();
if (interfaces.FirstOrDefault(i => NetworkInterfaceProvider.MacOf(i) is null) is { } wrong)
{
    Console.Error.WriteLine($"MediaServer:Interfaces: '{wrong}' holds no MAC address. Available:");
    foreach (var adapter in NetworkInterfaceProvider.GetAdapters()) Console.Error.WriteLine($"  {adapter.Name}");
    return 1;
}
// A domain of one's own: the server answers only to names it knows (DNS rebinding).
var allowedNames = new List<string>();
foreach (var name in (settings["AllowedNames"] ?? "").Split([',', ';', ' '], StringSplitOptions.RemoveEmptyEntries))
{
    // As a browser sends it. A typo must not keep the server from starting.
    if (Uri.CheckHostName(name) == UriHostNameType.Dns) allowedNames.Add(new UriBuilder("http", name).Uri.IdnHost);
    else Console.Error.WriteLine($"MediaServer:AllowedNames: '{name}' is no host name and is ignored.");
}
// On unless switched off: by UPnP the files are open to the whole network anyway.
var web = true;
if (settings["WebPage"] is { Length: > 0 } flag && !bool.TryParse(flag, out web))
{
    Console.Error.WriteLine("MediaServer:WebPage must be true or false.");
    return 1;
}
var conversion = ConversionMode.Light;
if (settings["Conversion"] is { Length: > 0 } wanted)
{
    if (FFmpegConverter.ParseMode(wanted) is not { } named)
    {
        Console.Error.WriteLine("MediaServer:Conversion must be light, balanced or small.");
        return 1;
    }
    conversion = named;
}
// Only the web page converts, so only then is ffmpeg looked for.
FFmpegConverter? converter = null;
string? converterProblem = null;
if (web)
{
    var configured = settings["FFmpegPath"];
    converter = FFmpegConverter.TryFind(configured, out converterProblem);
    // A path that was asked for and cannot be used is a mistake to report, not to pass over.
    if (converter is null && !string.IsNullOrWhiteSpace(configured))
    {
        Console.Error.WriteLine($"MediaServer:FFmpegPath: {converterProblem}");
        return 1;
    }
    if (converter is not null) converter.Mode = conversion;
}
// Changing files, by the web page or FTP: off unless switched on, and never without a password.
var access = new FileAccessOptions { User = settings["User"] ?? "", PasswordHash = settings["PasswordHash"] ?? "" };
foreach (var (name, set) in new (string, Action<bool>)[]
    { ("WebUpload", v => access.WebUpload = v), ("Ftp", v => access.Ftp = v), ("FtpPlain", v => access.FtpPlain = v),
      ("SavePreviews", v => folders.SavePreviews = v),
      ("SoftwareDecoding", v => { if (converter is not null) converter.SoftwareDecoding = v; }) })
{
    if (settings[name] is not { Length: > 0 } value) continue;
    if (!bool.TryParse(value, out var on))
    {
        Console.Error.WriteLine($"MediaServer:{name} must be true or false.");
        return 1;
    }
    set(on);
}
if (settings["FtpPort"] is { Length: > 0 } ftpNumber)
{
    if (!ushort.TryParse(ftpNumber, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed) || parsed == 0)
    {
        Console.Error.WriteLine("MediaServer:FtpPort must be a number from 1 to 65535.");
        return 1;
    }
    access.FtpPort = parsed;
}
if (settings["Password"] is { Length: > 0 } password) access.PasswordHash = PasswordHash.Create(password);
// An installation without a password keeps the one of the installation before it.
else if (verb == "install" && (access.WebUpload || access.Ftp) && access.PasswordHash.Length == 0
    && ServiceCommand.StoredHash() is { } stored)
{
    access.PasswordHash = stored;
    args = [.. args, $"--MediaServer:PasswordHash={stored}"];
}
if (access.WebUpload || access.Ftp)
{
    if (access.User.Length == 0 || !PasswordHash.IsValid(access.PasswordHash))
    {
        Console.Error.WriteLine("MediaServer:WebUpload and MediaServer:Ftp need MediaServer:User and "
            + "MediaServer:Password (or MediaServer:PasswordHash).");
        return 1;
    }
    if (access.WebUpload && !web)
    {
        Console.Error.WriteLine("MediaServer:WebUpload needs the web page (MediaServer:WebPage).");
        return 1;
    }
}
// A service does not see the environment of the shell that installs it.
if (verb is not null && (access.WebUpload || access.Ftp)
    && (Environment.GetEnvironmentVariable("MediaServer__Password") is { Length: > 0 }
        || Environment.GetEnvironmentVariable("MediaServer__PasswordHash") is { Length: > 0 }))
{
    Console.Error.WriteLine("For a service pass the password as --MediaServer:Password=<password>, "
        + "not by the environment.");
    return 1;
}
// The settings have been checked: a service with wrong ones is not installed.
if (verb is not null) return ServiceCommand.Run(verb, args);
using var only = SingleInstance.Take();
if (only is null)
{
    Console.Error.WriteLine("A SharpUPnP media server is already running on this computer, perhaps as a service.");
    return 1;
}
// systemd sets STATE_DIRECTORY for a unit with StateDirectory=.
var state = settings["StateDirectory"] is { Length: > 0 } directory
    ? directory
    : Environment.GetEnvironmentVariable("STATE_DIRECTORY") is { Length: > 0 } unit ? unit : DeviceIdentity.DefaultDirectory;
// The installed Windows service keeps the tags where the user can look at them; its own profile is closed to them.
// The device ID and the FTP key stay there.
var data = state;
if (OperatingSystem.IsWindows() && WindowsServiceHelpers.IsWindowsService() && settings["StateDirectory"] is not { Length: > 0 })
{
    data = ServiceCommand.SharedDataFolder;
    try
    {
        Directory.CreateDirectory(data);
        var (old, moved) = (Path.Combine(state, "metadata.json"), Path.Combine(data, "metadata.json"));
        // Everything would be read anew without the file of the installation before.
        // Copied, not moved: a moved file would keep the rights of the profile it came from.
        if (File.Exists(old) && !File.Exists(moved))
        {
            File.Copy(old, moved);
            try { File.Delete(old); }
            catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
        }
    }
    catch (Exception e) when (e is IOException or UnauthorizedAccessException)
    {
        Console.Error.WriteLine($"{data} cannot be used: {e.Message}");
        data = state;
    }
}
folders.CacheFile = Path.Combine(data, "metadata.json");
folders.PreviewFolder = Path.Combine(data, "previews");
// Here, not when installing: a service may reach less of the graphics unit than the user who installs it.
if (converter is not null) await converter.UseHardwareAsync(Path.Combine(data, "encoder.txt"));
var mediaInfo = MediaInfoProbe.TryLoad(out var mediaInfoProblem);
folders.Probe = mediaInfo;

builder.Services.AddSingleton(folders);
builder.Services.AddUpnpDeviceHost(o =>
{
    if (port is { } fixedPort) o.Port = fixedPort;
    o.WebPort = webPort;
    o.MaxUsers = maxUsers;
    // Only where there are web pages: a second entry in Windows' network view that opens them on a double-click.
    o.WebPageEntry = true;
    foreach (var adapter in interfaces) o.Adapters.Add(adapter);
    foreach (var name in allowedNames) o.AllowedNames.Add(name);
});
builder.Services.AddUpnpMediaServer<FolderLibrary>(o =>
{
    if (settings["FriendlyName"] is { Length: > 0 } name) o.FriendlyName = name;
    o.StateDirectory = state;
    if (web) o.WebPages = new WebPages(data, [.. folders.Folders]);
    o.Converter = converter;
    o.FileAccess = access;
    o.Icons = AppIcons.Of(typeof(WebPages).Assembly);
});

var app = builder.Build();
var log = app.Services.GetRequiredService<ILoggerFactory>().CreateLogger("Upnp.App.MediaServer");
log.LogInformation("MediaInfoLib: {Version}", mediaInfo?.Identity ?? "not available");
if (mediaInfo is null && mediaInfoProblem is not null) log.LogWarning("MediaInfoLib cannot be loaded: {Problem}", mediaInfoProblem);
if (web) log.LogInformation("ffmpeg: {Version}", converter is null ? "not available" : $"{converter.Version} ({converter.Path}), conversion {converter.Mode.ToString().ToLowerInvariant()}, encoder {converter.HardwareEncoder ?? "libx264"}");
if (converterProblem is not null) log.LogWarning("ffmpeg cannot be used: {Problem}", converterProblem);
var adapters = NetworkInterfaceProvider.GetAdapters();
log.LogInformation("Network interfaces: {Interfaces}", string.Join(", ", adapters.Select(a => a.Name)));
// Not an error: an adapter may be plugged in later.
foreach (var missing in interfaces.Where(i => adapters.All(a => a.Mac != NetworkInterfaceProvider.MacOf(i))))
    log.LogWarning("Network interface {Interface} is not there", missing);
var services = app.Services.GetServices<IHostedService>().OfType<BackgroundService>().ToList();
// The launcher stops its server by closing the input: on Windows it has no signal to send. Then the goodbye on the
// network is said, which a server that is ended cannot.
if (bool.TryParse(settings["StopWithInput"], out var listens) && listens)
{
    var lifetime = app.Services.GetRequiredService<IHostApplicationLifetime>();
    new Thread(() =>
    {
        while (Console.In.ReadLine() is not null) { }
        lifetime.StopApplication();
    })
    { IsBackground = true }.Start();
}
// A closed console window or terminal ends the program unless it is held back until the goodbye has been said.
using var hangup = PosixSignalRegistration.Create(PosixSignal.SIGHUP, context =>
{
    context.Cancel = true;
    var lifetime = app.Services.GetRequiredService<IHostApplicationLifetime>();
    lifetime.StopApplication();
    lifetime.ApplicationStopped.WaitHandle.WaitOne(TimeSpan.FromSeconds(4));
});
await app.RunAsync();
// The host only logs a failed service; a non-zero code lets systemd restart it.
return services.Any(s => s.ExecuteTask?.IsFaulted == true) ? 1 : 0;
