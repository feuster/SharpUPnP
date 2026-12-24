using System.Globalization;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Upnp.Hosting;
using Upnp.Server;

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
int? port = null;
if (settings["Port"] is { Length: > 0 } number)
{
    if (!ushort.TryParse(number, NumberStyles.None, CultureInfo.InvariantCulture, out var parsed))
    {
        Console.Error.WriteLine("MediaServer:Port must be a number from 0 to 65535.");
        return 1;
    }
    port = parsed;
}
// systemd sets STATE_DIRECTORY for a unit with StateDirectory=.
var state = settings["StateDirectory"] is { Length: > 0 } directory
    ? directory
    : Environment.GetEnvironmentVariable("STATE_DIRECTORY") is { Length: > 0 } unit ? unit : DeviceIdentity.DefaultDirectory;
folders.CacheFile = Path.Combine(state, "metadata.json");

builder.Services.AddSingleton(folders);
builder.Services.AddUpnpDeviceHost(o =>
{
    if (port is { } fixedPort) o.Port = fixedPort;
});
builder.Services.AddUpnpMediaServer<FolderLibrary>(o =>
{
    if (settings["FriendlyName"] is { Length: > 0 } name) o.FriendlyName = name;
    o.StateDirectory = state;
});

var app = builder.Build();
var services = app.Services.GetServices<IHostedService>().OfType<BackgroundService>().ToList();
await app.RunAsync();
// The host only logs a failed service; a non-zero code lets systemd restart it.
return services.Any(s => s.ExecuteTask?.IsFaulted == true) ? 1 : 0;
