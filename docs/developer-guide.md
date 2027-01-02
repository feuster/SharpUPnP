# SharpUPnP developer guide

How to use the libraries in your own programs. The design behind them is in [ARCHITECTURE.md](../ARCHITECTURE.md).
Every C# block below is a complete `Program.cs` of a console project with implicit usings (the `dotnet new console`
default).

## Getting the packages

Releases publish them to GitHub Packages (`https://nuget.pkg.github.com/feuster/index.json`), which asks for a GitHub
token with `read:packages` even for public packages; keep it out of files that are committed:

```
dotnet nuget add source https://nuget.pkg.github.com/feuster/index.json --name sharpupnp \
    --username <GitHub user> --password <token> --store-password-in-clear-text
```

Or build them from the source tree:

```
./build-packages.ps1          # Windows, PowerShell 7.4 or later
bash build-packages.sh        # Linux
```

They end up in `artifacts/packages`. Add that folder as a source in the `nuget.config` of your solution:

```xml
<configuration>
  <packageSources>
    <add key="sharpupnp" value="<repository>/artifacts/packages" />
  </packageSources>
</configuration>
```

and reference what you need. Dependencies come with a package, so one line is usually enough:

```
dotnet add package Upnp.Controller
dotnet add package Microsoft.Extensions.Hosting      # for the examples that use a host
```

| Package | Use it to | Brings |
|---|---|---|
| `Upnp.Core` | read and write UPnP documents | |
| `Upnp.Ssdp` | search for devices and announce them | Core |
| `Upnp.WebServer` | serve descriptions, actions, events and media over HTTP | Core |
| `Upnp.Hosting` | put your own device on the network | Ssdp, WebServer |
| `Upnp.Server` | publish a media server | Hosting |
| `Upnp.Server.MediaInfo` | get duration and resolution for more containers | Server |
| `Upnp.Client` | be a media renderer | Hosting |
| `Upnp.Controller` | control other devices | Ssdp, WebServer |

Apps need the ASP.NET Core runtime, or a self-contained publish. UPnP has no authentication: use it only in a network
you trust. On Windows the firewall may ask for permission the first time.

## Control devices (`Upnp.Controller`)

### Find a media server and browse it

```csharp
using Upnp.Controller;
using Upnp.Core;
using Upnp.Ssdp;

using var interfaces = new NetworkInterfaceProvider();
var discovery = new SsdpDiscovery(interfaces);
using var control = new ControlPoint();
using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));

// FindEachAsync hands out every device as soon as it answers; FindAsync waits for all of them.
await foreach (var server in control.FindEachAsync(discovery, "urn:schemas-upnp-org:device:MediaServer:1",
    (location, error) => Console.Error.WriteLine($"{location}: {error.Message}"), stop.Token))
{
    Console.WriteLine($"{server.Description.Device.FriendlyName}  {server.Location}");
    if (server.Service("urn:schemas-upnp-org:service:ContentDirectory:1") is not { } service) continue;

    var directory = new ContentDirectoryClient(service);
    // "0" is the root container. Large folders arrive page by page.
    await foreach (var page in directory.BrowsePagesAsync("0", stop.Token))
        foreach (var entry in page)
            Console.WriteLine(entry is DidlContainer ? $"  [{entry.Id}] {entry.Title}/" : $"  [{entry.Id}] {entry.Title}");
}
```

If you already know the description URL, use `await control.ConnectAsync(location, token)`.

### Play something on a renderer and follow it

The renderer fetches the media itself; the controller only tells it what to play.

```csharp
using Upnp.Controller;
using Upnp.Core;
using Upnp.Ssdp;

if (args is not [var serverUrl, var rendererUrl, var itemId])
{
    Console.Error.WriteLine("usage: <server-description-url> <renderer-description-url> <item-id>");
    return 1;
}

using var interfaces = new NetworkInterfaceProvider();
using var control = new ControlPoint();
using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(1));
var server = await control.ConnectAsync(new Uri(serverUrl), stop.Token);
var renderer = await control.ConnectAsync(new Uri(rendererUrl), stop.Token);

var directory = new ContentDirectoryClient(server.Service("urn:schemas-upnp-org:service:ContentDirectory:1")!);
if (await directory.GetAsync(itemId, stop.Token) is not DidlItem { Resources: [var resource, ..] } item)
{
    Console.Error.WriteLine("No such item.");
    return 1;
}

var service = renderer.Service("urn:schemas-upnp-org:service:AVTransport:1")!;
var transport = new AVTransportClient(service);
await transport.SetUriAsync(resource.Uri, item, stop.Token);
await transport.PlayAsync(stop.Token);

if (renderer.Service("urn:schemas-upnp-org:service:RenderingControl:1") is { } rendering)
    await new RenderingControlClient(rendering).SetVolumeAsync(30, stop.Token);

// Events, until the minute is over. The subscription is renewed and ended for you.
var events = new EventSubscriber(interfaces);
try
{
    await foreach (var message in events.SubscribeAsync(service, stop.Token))
        foreach (var variable in message.LastChange?.Variables ?? [])
            Console.WriteLine($"{variable.Name} = {variable.Value}");
}
catch (OperationCanceledException)
{
}
return 0;
```

`AVTransportClient` also has `PauseAsync`, `StopAsync` and `SeekAsync`. A device that refuses an action throws
`UpnpException` with the UPnP error code.

### Watch devices come and go, with dependency injection

```csharp
using Microsoft.Extensions.DependencyInjection;
using Upnp.Controller;

await using var services = new ServiceCollection()
    .AddUpnpController(new() { Timeout = TimeSpan.FromSeconds(5) })
    .BuildServiceProvider();

using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(1));
try
{
    await foreach (var change in services.GetRequiredService<DeviceWatcher>().WatchAsync(stop.Token))
        Console.WriteLine($"{change.Kind}: {change.Udn} {change.Location}");
}
catch (OperationCanceledException)
{
}
```

`AddUpnpController` also registers `ControlPoint`, `ISsdpDiscovery` and `IEventSubscriber`.

## Publish a media server (`Upnp.Server`)

### Folders

```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Upnp.Hosting;
using Upnp.Server;

if (args is not [var mediaFolder, ..]) return 1;

var builder = Host.CreateApplicationBuilder();
var folders = new FolderLibraryOptions { CacheFile = Path.Combine(DeviceIdentity.DefaultDirectory, "metadata.json") };
folders.Folders.Add(mediaFolder);
builder.Services.AddSingleton(folders);
// Before AddUpnpMediaServer, to fix the port or to choose adapters.
builder.Services.AddUpnpDeviceHost(o => o.Port = 8200);
builder.Services.AddUpnpMediaServer<FolderLibrary>(o => o.FriendlyName = "My server");
await builder.Build().RunAsync();
return 0;
```

`FolderLibrary` also reads the playlists in its folders ([formats](playlists.md)).

### Your own content

To let users add and delete files of a `FolderLibrary`, set `FileAccess` (off otherwise): `WebUpload` answers the
upload calls of the web page, `Ftp` starts an FTP server; both need `User` and `PasswordHash`.

```csharp
builder.Services.AddUpnpMediaServer<FolderLibrary>(o => o.FileAccess = new FileAccessOptions
{
    Ftp = true, User = "name", PasswordHash = Upnp.Core.PasswordHash.Create("password"),
});
```

A web interface is optional: give the server your pages, and they are served below `web/` and on `localhost`. They get
the library's content as JSON from `api/browse?id=&start=` and `api/search?q=&start=`, and from `api/status` how far a `FolderLibrary` is with reading
(`scanning`, `listing`, `files`, `total`, `update`). Everyone who reaches the server can use them.

The pages are sent with a Content-Security-Policy: scripts and styles have to be files of your own (nothing inline, no
CDN). Only media and `fetch` may also reach other `http` and `https` addresses, and media and workers may use `blob:`,
for pages that play streams themselves.

```csharp
builder.Services.AddUpnpMediaServer<FolderLibrary>(o => o.WebPages = new Pages());

internal sealed class Pages : IWebContentProvider
{
    public ValueTask<WebContent?> GetAsync(string path, IReadOnlyDictionary<string, string> query,
        CancellationToken ct) => ValueTask.FromResult(path == ""
            ? new WebContent("<!doctype html><title>Library</title>"u8.ToArray(), "text/html; charset=utf-8")
            : null);
}
```

With `o.Converter = FFmpegConverter.TryFind(null, out var problem);` the pages can also play what a browser cannot:
`api/info?id=&viewer=` says whether a file needs it, `api/stream?id=&viewer=&start=` converts it with the installed
ffmpeg. `viewer` is any random text of the page, so that seeking replaces its own stream; `api/thumb?id=` is a
picture of a video. `api/info` also lists the subtitle tracks of text, subtitle files beside the video among them;
`api/subtitles?id=&track=` returns one as WebVTT
with the times of the whole file, so a page has to move them by the start it asked for, and to ask for the stream with
`&exact=1` so that the picture begins exactly there. When you host `MediaServerDevice` yourself, pass the converter to its constructor and dispose the
device to end what still runs.

`converter.Mode` chooses what a conversion spends: `ConversionMode.Light` (default: little processor time, large
streams), `Balanced` or `Small` (the reverse). A page may override it for one stream with `&conversion=light`,
`balanced` or `small` on `api/stream`; anything else is ignored. `FFmpegConverter.ParseMode` reads these names.

Your own pages can make content while it is sent: return a `WebContent` with `Open`.

Implement `IContentLibrary` to publish something other than folders. Object `"0"` is the root and its parent is
`"-1"`. A resource URI such as `media/{id}` is resolved against the server's address and answered by
`OpenMediaAsync`.

```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Upnp.Core;
using Upnp.Server;
using Upnp.WebServer;

var builder = Host.CreateApplicationBuilder();
builder.Services.AddUpnpMediaServer<OneSong>();
await builder.Build().RunAsync();

internal sealed class OneSong : IContentLibrary
{
    private static readonly DidlContainer Root = new("0", "-1", "Root", "object.container", ChildCount: 1);

    private static readonly DidlItem Song = new("1", "0", "Beep", "object.item.audioItem.musicTrack",
        [new(new("media/beep", UriKind.Relative), new("http-get", "*", "audio/wav", "*"))]);

    public IReadOnlyList<string> MimeTypes => ["audio/wav"];

    // Change it and raise Changed whenever the content does.
    public uint SystemUpdateId => 1;

    public event EventHandler? Changed { add { } remove { } }

    public ValueTask<DidlObject?> GetAsync(string objectId, CancellationToken ct) =>
        ValueTask.FromResult<DidlObject?>(objectId switch { "0" => Root, "1" => Song, _ => null });

    public ValueTask<BrowseResult> GetChildrenAsync(string containerId, int start, int count,
        IReadOnlyList<SortField> sort, CancellationToken ct) =>
        ValueTask.FromResult(Page(containerId == "0" ? [Song] : [], start, count));

    public ValueTask<BrowseResult> SearchAsync(string containerId, SearchCriteria criteria, int start, int count,
        IReadOnlyList<SortField> sort, CancellationToken ct) =>
        ValueTask.FromResult(Page(criteria.Matches(Song) ? [Song] : [], start, count));

    public ValueTask<MediaResource?> OpenMediaAsync(string resourceId, CancellationToken ct) =>
        ValueTask.FromResult(resourceId == "beep" ? new MediaResource(Silence(), "audio/wav") : null);

    public ValueTask<MediaResource?> OpenArtAsync(string resourceId, CancellationToken ct) =>
        ValueTask.FromResult<MediaResource?>(null);

    private static BrowseResult Page(IReadOnlyList<DidlObject> all, int start, int count) =>
        new([.. all.Skip(start).Take(count)], all.Count);

    // One second of silence: 8000 Hz, one channel, 8 bits.
    private static MemoryStream Silence()
    {
        var content = new MemoryStream();
        var writer = new BinaryWriter(content);
        writer.Write("RIFF"u8);
        writer.Write(36 + 8000);
        writer.Write("WAVEfmt "u8);
        writer.Write(16);
        writer.Write((short)1);
        writer.Write((short)1);
        writer.Write(8000);
        writer.Write(8000);
        writer.Write((short)1);
        writer.Write((short)8);
        writer.Write("data"u8);
        writer.Write(8000);
        writer.Write(Enumerable.Repeat((byte)128, 8000).ToArray());
        writer.Flush();
        content.Position = 0;
        return content;
    }
}
```

A library that also implements `IRefreshingLibrary` gets its `RunAsync` called while the server runs.

### Duration and resolution (`Upnp.Server.MediaInfo`)

The package calls [MediaInfoLib](https://mediaarea.net/en/MediaInfo) and ships no native code. Put the library from
the MediaArea [download page](https://mediaarea.net/en/MediaInfo/Download) beside your program (`MediaInfo.dll`,
`libmediainfo.so.0` or `libmediainfo.0.dylib`), or install the distribution's package on Linux.

```csharp
using Upnp.Server;

var probe = MediaInfoProbe.TryLoad(out var problem);
Console.WriteLine(probe?.Identity ?? problem ?? "MediaInfoLib is not installed");

// Null is fine: the library then works with its built-in readers.
var options = new FolderLibraryOptions { Probe = probe };
Console.WriteLine(options.Probe is null ? "built-in readers only" : "with MediaInfoLib");
```

To read details with something else, implement `IMediaProbe` (`Identity` and `Probe(Stream)`). Change `Identity`
when the reader changes, so that cached files are read again.

## Be a renderer (`Upnp.Client`)

Implement `IMediaPlaybackBackend` around your player. It is called by one caller at a time, has to raise
`StateChanged` for `Ended` and `Failed`, and has to bear being disposed twice. `NullPlaybackBackend` plays nothing and
is enough to try the device out. The player app's
[`LibVlcPlaybackBackend`](../apps/Upnp.App.MediaPlayer/LibVlcPlaybackBackend.cs) is a complete implementation.

```csharp
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Upnp.Client;

var builder = Host.CreateApplicationBuilder();
builder.Services.AddUpnpMediaRenderer<NullPlaybackBackend>(o => o.FriendlyName = "My renderer");
using var host = builder.Build();

// A local user interface drives the renderer through the same object as remote controllers do.
var control = host.Services.GetRequiredService<IMediaRendererControl>();
control.StateChanged += (_, state) => Console.WriteLine($"{state.Transport} {state.Metadata?.Title}");

await host.RunAsync();
```

The control also plays a queue. It goes on by itself, controllers can skip through it with Next and Previous, and a URI
that a controller sets ends it:

```csharp
await control.SetRepeatAsync(RepeatMode.All, ct);   // Off, One, All
await control.PlayQueueAsync([new(firstUri, firstItem), new(secondUri, secondItem)], index: 0, ct);
await control.SkipAsync(1, ct);                     // -1 goes back
```

## Host your own device (`Upnp.Hosting`)

A device is an `IUpnpDevice` with `IUpnpService`s. The host writes the descriptions, announces the device, dispatches
actions and sends events.

```csharp
using Upnp.Core;
using Upnp.Hosting;
using Upnp.Ssdp;

using var interfaces = new NetworkInterfaceProvider();
var host = new UpnpDeviceHost(interfaces);
using var stop = new CancellationTokenSource(TimeSpan.FromMinutes(5));

await using var running = await host.StartAsync(new Lamp(DeviceIdentity.LoadOrCreate("lamp")), stop.Token);
foreach (var location in running.Locations) Console.WriteLine(location);
try
{
    await Task.Delay(Timeout.Infinite, stop.Token);
}
catch (OperationCanceledException)
{
}

internal sealed class Lamp(UniqueDeviceName udn) : IUpnpDevice
{
    public UniqueDeviceName Udn => udn;
    public string DeviceType => "urn:schemas-upnp-org:device:BinaryLight:1";
    public string FriendlyName => "Lamp";
    public string Manufacturer => "Example";
    public string ModelName => "Lamp";
    public IReadOnlyList<IUpnpService> Services { get; } = [new SwitchPower()];
    public IReadOnlyList<IUpnpDevice> EmbeddedDevices => [];
}

internal sealed class SwitchPower : IUpnpService
{
    private bool _on;

    public string ServiceType => "urn:schemas-upnp-org:service:SwitchPower:1";
    public string ServiceId => "urn:upnp-org:serviceId:SwitchPower";

    public ServiceDescription Description { get; } = new(
        [
            new("SetTarget", [new("newTargetValue", ArgumentDirection.In, "Target")]),
            new("GetStatus", [new("ResultStatus", ArgumentDirection.Out, "Status")]),
        ],
        [
            new("Target", "boolean", SendEvents: false, "0", AllowedValues: [], Range: null),
            new("Status", "boolean", SendEvents: true, "0", AllowedValues: [], Range: null),
        ]);

    public event EventHandler<StateChangedEventArgs>? StateChanged;

    public IReadOnlyDictionary<string, string> GetEventedState() =>
        new Dictionary<string, string> { ["Status"] = _on ? "1" : "0" };

    public ValueTask<SoapResponse> InvokeAsync(SoapRequest request, Uri baseUrl, CancellationToken ct)
    {
        List<KeyValuePair<string, string>> result = [];
        switch (request.ActionName)
        {
            case "SetTarget":
                _on = request.Arguments[0].Value is "1" or "true";
                StateChanged?.Invoke(this, new(GetEventedState()));
                break;
            case "GetStatus":
                result.Add(new("ResultStatus", _on ? "1" : "0"));
                break;
            default:
                throw new UpnpException(UpnpErrorCode.InvalidAction, "Invalid action");
        }
        return ValueTask.FromResult(new SoapResponse(ServiceType, request.ActionName, result));
    }
}
```

A device may bring pictures, which control points show: set `Icons` to PNG files, in the sizes 48 and 120 that DLNA
asks for. The media server and the renderer take them in their options:

```csharp
o.Icons = [new DeviceIcon(48, 48, File.ReadAllBytes("icon-48.png"))];
```

## Lower layers

### Search and listen (`Upnp.Ssdp`)

```csharp
using Upnp.Ssdp;

using var interfaces = new NetworkInterfaceProvider();
var discovery = new SsdpDiscovery(interfaces);
using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(30));

// Answers to one search; the second argument is how long devices may wait before they answer, in seconds.
await foreach (var message in discovery.SearchAsync("ssdp:all", 2, stop.Token))
    Console.WriteLine($"{message.SearchTarget}  {message.Location}");

// Announcements, until cancelled.
try
{
    await foreach (var notification in discovery.ListenAsync(stop.Token))
        Console.WriteLine($"{notification.Kind}: {notification.Usn}");
}
catch (OperationCanceledException)
{
}
```

### Documents (`Upnp.Core`)

```csharp
using Upnp.Core;

var item = new DidlItem("1", "0", "Song", "object.item.audioItem.musicTrack",
    [new(new("http://192.0.2.1/song.flac"), new("http-get", "*", "audio/flac", "*"), Size: 1000,
        Duration: TimeSpan.FromSeconds(200))])
{
    Artist = "Somebody",
};
var xml = DidlLiteSerializer.Write([item]);
Console.WriteLine(DidlLiteSerializer.Read(xml)[0].Title);

// What a file really is, from its first bytes (at least 12, at best MediaSignature.HeadLength).
if (args is [var file, ..])
{
    using var stream = File.OpenRead(file);
    var head = new byte[MediaSignature.HeadLength];
    var length = stream.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
    Console.WriteLine(MediaSignature.MimeType(head.AsSpan(0, length)) ?? "not recognised");
}
```

There are serializers of the same kind for device descriptions, service descriptions (SCPD), SOAP, GENA property sets
and `LastChange`. A document that cannot be read throws `UpnpParseException`.

### HTTP server (`Upnp.WebServer`)

`Upnp.Hosting` and `Upnp.Controller` use it for you. On its own it serves media with range requests:

```csharp
using System.Net;
using Upnp.Core;
using Upnp.WebServer;

if (args is not [var file]) return 1;

await using var server = new UpnpWebServer(new("Example/1.0", Port: 8300));
// Only these addresses are bound, and requests from outside their subnets are rejected.
await server.StartAsync([new LocalSubnet(IPAddress.Loopback, 8)], CancellationToken.None);
using var route = server.Map(new("demo", Media: new OneFile(file)));
Console.WriteLine($"{server.BaseAddresses[0]}demo/media/any");
Console.ReadLine();
return 0;

internal sealed class OneFile(string path) : IMediaResourceProvider
{
    public ValueTask<MediaResource?> GetAsync(string resourceId, CancellationToken ct) =>
        ValueTask.FromResult<MediaResource?>(new(File.OpenRead(path), "application/octet-stream"));
}
```

## Errors and logging

The libraries log through `Microsoft.Extensions.Logging`; with a host or dependency injection nothing else is needed,
and the constructors take an optional logger. Errors that are handled inside a library are also reported to
`UpnpDiagnostics`, which a user interface can show:

```csharp
using Upnp.Core;

UpnpDiagnostics.ErrorOccurred += (_, error) => Console.Error.WriteLine($"{error.Time:T} {error.Exception.Message}");
```
