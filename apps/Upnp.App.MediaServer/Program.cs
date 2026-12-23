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

builder.Services.AddSingleton(folders);
builder.Services.AddUpnpDeviceHost(o =>
{
    if (int.TryParse(settings["Port"], out var port)) o.Port = port;
});
builder.Services.AddUpnpMediaServer<FolderLibrary>(o =>
{
    if (settings["FriendlyName"] is { Length: > 0 } name) o.FriendlyName = name;
    // systemd sets STATE_DIRECTORY for a unit with StateDirectory=.
    o.StateDirectory = settings["StateDirectory"] is { Length: > 0 } directory
        ? directory
        : Environment.GetEnvironmentVariable("STATE_DIRECTORY");
});

var app = builder.Build();
var services = app.Services.GetServices<IHostedService>().OfType<BackgroundService>().ToList();
await app.RunAsync();
// The host only logs a failed service; a non-zero code lets systemd or Windows restart it.
return services.Any(s => s.ExecuteTask?.IsFaulted == true) ? 1 : 0;
