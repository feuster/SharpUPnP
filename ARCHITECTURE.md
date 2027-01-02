# SharpUPnP Architecture

Modular UPnP AV / DLNA-compatible ecosystem in C# 14 on .NET 10, for Windows and Linux (x64 and ARM64); server and controller are
also published for macOS.
Status: release 1.2.0, with eight libraries and the programs media server (with launcher), media player and controller
(command line and window). Delivery order is in [ROADMAP.md](ROADMAP.md), what is open in [TODO.md](TODO.md).

## 1. Goals and constraints

- Core modules ship as **local NuGet packages**; everything consumes them through `<PackageReference>` only.
- No Windows-only dependencies: no `HttpListener`, WPF or WinUI.
- `net10.0`, `Nullable=enable`, `async`/`CancellationToken` throughout, `IAsyncEnumerable<T>` for discovery,
  `Span<T>`/`Memory<T>` for datagram parsing. `System.IO.Pipelines` comes with Kestrel; SSDP datagrams are
  whole messages and are parsed from a pooled buffer without a pipe.
- DI and logging only through the `Microsoft.Extensions.*.Abstractions` packages in the libraries.
- AOT-friendly: no reflection-based serialization. XML uses `XmlReader`/`XmlWriter`, JSON (app settings) uses source generators.
- License: MIT.

Out of scope for 1.0: DRM, transcoding for UPnP devices, DLNA certification, IGD/port mapping, Internet exposure.

## 2. Repository layout

```
SharpUPnP/
  global.json                  # pins SDK 10.0.x (an 11.x SDK may be installed)
  nuget.config
  VERSION                      # the one version of libraries, packages and apps
  Directory.Build.props
  Directory.Packages.props
  build-packages.ps1 / build-packages.sh
  publish-release.ps1          # release archives and Windows setups
  Push_Release.bat             # pushes and tags the version, which starts release.yml
  .github/workflows/           # ci.yml, release.yml
  installer/                   # MSI, install.sh, InstallInstructions.txt
  Upnp.Libraries.slnx          # src/ + tests/
  Upnp.Apps.slnx               # apps/
  src/    Upnp.Core  Upnp.Ssdp  Upnp.WebServer  Upnp.Hosting  Upnp.Server  Upnp.Server.MediaInfo
          Upnp.Client  Upnp.Controller
  apps/   Upnp.App.MediaServer  Upnp.App.MediaServer.Launcher  Upnp.App.MediaPlayer  Upnp.App.Controller
          Upnp.App.Controller.Gui  Shared (banner, icons, themes, languages)
  tests/  one test project per library, plus those of the server, its launcher, the player and the controller window
  artifacts/packages/.gitkeep  # local feed
```

Neither solution restores on a clean clone, because libraries reference each other as packages too.
Always run the pack script first.

## 3. Packages

```mermaid
graph BT
  Ssdp[Upnp.Ssdp] --> Core[Upnp.Core]
  Web[Upnp.WebServer] --> Core
  Hosting[Upnp.Hosting] --> Ssdp
  Hosting --> Web
  Server[Upnp.Server] --> Hosting
  Info[Upnp.Server.MediaInfo] --> Server
  Client[Upnp.Client] --> Hosting
  Controller[Upnp.Controller] --> Ssdp
  Controller --> Web
```

Two deliberate deviations from the original brief:

1. **`Upnp.Hosting` is a seventh package.** Device description generation, SSDP announcement, SOAP dispatch and
   GENA publishing are needed by both the server and the renderer. `IUpnpDevice`/`IUpnpService` live in `Upnp.Core`
   so the renderer never depends on the media server.
2. **`Upnp.Controller` references `Upnp.WebServer`** for GENA callbacks instead of building a second Kestrel endpoint.

Signatures below show intent; names may be refined during implementation.

### 3.1 Upnp.Core

Data models, XML, SOAP envelopes, constants, errors. Depends on nothing but the abstractions packages.

```csharp
public readonly record struct UniqueDeviceName(string Value);               // "uuid:..."
public readonly record struct UniqueServiceName(UniqueDeviceName Udn, string? Target);
public sealed record DeviceDescription(...);   // parsed <root>/<device> tree incl. icons, services
public sealed record ServiceDescription(IReadOnlyList<ActionDescription> Actions,
                                        IReadOnlyList<StateVariable> StateVariables);
public abstract record DidlObject(string Id, string ParentId, string Title, string UpnpClass);
public sealed record DidlContainer(...) : DidlObject(...);
public sealed record DidlItem(..., IReadOnlyList<DidlResource> Resources) : DidlObject(...);
public sealed record DidlResource(Uri Uri, ProtocolInfo ProtocolInfo, long? Size, TimeSpan? Duration);

public interface IUpnpDevice { UniqueDeviceName Udn { get; } string DeviceType { get; }
    string FriendlyName { get; } string Manufacturer { get; } string ModelName { get; }
    IReadOnlyList<IUpnpService> Services { get; }
    IReadOnlyList<IUpnpDevice> EmbeddedDevices { get; } }
public interface IUpnpService { string ServiceType { get; } string ServiceId { get; }
    ServiceDescription Description { get; }
    ValueTask<SoapResponse> InvokeAsync(SoapRequest request, Uri baseUrl, CancellationToken ct);
    IReadOnlyDictionary<string, string> GetEventedState();
    event EventHandler<StateChangedEventArgs>? StateChanged; }

public class UpnpException(UpnpErrorCode code, string description) : Exception;
```

Parsers and writers: `DeviceDescriptionSerializer`, `ScpdSerializer`, `SoapSerializer`, `DidlLiteSerializer`,
`LastChangeSerializer`, `GenaPropertySetSerializer`. All XML readers set `DtdProcessing.Prohibit`,
`XmlResolver = null` and a size limit.
`UpnpDiagnostics` keeps the last error and raises an event for each one, including content that was skipped. Parsers tolerate unknown elements and common vendor deviations.

### 3.2 Upnp.Ssdp

```csharp
public interface ISsdpDiscovery {
    IAsyncEnumerable<SsdpMessage> SearchAsync(string searchTarget, int mx, CancellationToken ct);
    IAsyncEnumerable<SsdpNotification> ListenAsync(CancellationToken ct); }
public interface ISsdpPublisher {
    Task<IAsyncDisposable> PublishAsync(SsdpAdvertisement ad, CancellationToken ct); } // dispose => byebye
public interface INetworkInterfaceProvider {
    IReadOnlyList<LocalEndpointInfo> GetEligibleInterfaces(); event EventHandler? Changed; }
```

Depends on `Upnp.Core`.

### 3.3 Upnp.WebServer

Embedded Kestrel (`<FrameworkReference Include="Microsoft.AspNetCore.App" />`, `WebApplication.CreateSlimBuilder`).
It owns HTTP and delegates meaning to handlers, so it knows nothing about devices.

```csharp
public interface IUpnpWebServer : IAsyncDisposable {
    Task StartAsync(IReadOnlyList<LocalSubnet> addresses, CancellationToken ct);
    IReadOnlyList<Uri> BaseAddresses { get; }  Uri? BaseAddressFor(IPAddress local);
    IDisposable Map(UpnpRoutes routes); }
public sealed record UpnpRoutes(string BasePath,   // one per hosted device or callback listener
    IDescriptionProvider? Descriptions = null, ISoapActionHandler? Actions = null,
    IEventSubscriptionHandler? Subscriptions = null, IEventNotificationSink? Notifications = null,
    IMediaResourceProvider? Media = null, IMediaResourceProvider? Art = null);
public interface IDescriptionProvider { bool TryGet(string path, IPAddress localAddress, out ReadOnlyMemory<byte> xml); }
public interface ISoapActionHandler { ValueTask<SoapResponse> HandleAsync(string service, SoapRequest r, CancellationToken ct); }
public interface IEventSubscriptionHandler { SubscriptionResult? Subscribe(SubscribeRequest r);
    SubscriptionResult? Renew(string service, string sid, TimeSpan? timeout); bool Unsubscribe(string service, string sid); }
public interface IEventNotificationSink { ValueTask<bool> OnNotifyAsync(GenaNotification n, CancellationToken ct); }
public interface IMediaResourceProvider { ValueTask<MediaResource?> GetAsync(string resourceId, CancellationToken ct); }
```

Routes: `/description.xml`, `/scpd/{service}.xml`, `/control/{service}`, `/event/{service}`,
`/callback/{token}`, `/media/{resourceId}`, `/art/{resourceId}`, all below the route's `BasePath`.
A server is fixed after start; when addresses change, its owner replaces it. It takes each address with its subnet and
refuses requests from outside all of them. It reads no configuration of the application and leaves Ctrl+C to it.
Depends on `Upnp.Core`.

### 3.4 Upnp.Hosting

`IUpnpDeviceHost` takes an `IUpnpDevice`, generates descriptions, maps the web server routes, announces over SSDP,
dispatches SOAP to `IUpnpService.InvokeAsync`, holds GENA subscriptions and sends `NOTIFY`.

```csharp
public interface IUpnpDeviceHost { Task<IAsyncDisposable> StartAsync(IUpnpDevice device, CancellationToken ct); }
services.AddUpnpDeviceHost(o => { o.Port = 0; o.Ttl = 2; });   // o.Adapters: empty for all
public static class DeviceIdentity { static UniqueDeviceName LoadOrCreate(string name, string? directory = null); }
```

- `DeviceIdentity` generates a UDN once and stores it, so controllers recognize the device after a restart.
- One web server per eligible address. A network change starts and stops only the servers it concerns; an address is
  announced only after its server listens, and one that cannot be served yet is retried.
- `baseUrl` of an action is the device's URL on the interface the call arrived on, for building media links.
- Eventing: 1800 s per subscription, at most 128, 32 per subscriber address, 3 callbacks each. A queue of 100 per
  subscriber drops the oldest event, which shows as a gap in `SEQ`. No redirects, no proxy, 30 s per message.

### 3.5 Upnp.Server

Reference MediaServer:1 with `ContentDirectory:1` and `ConnectionManager:1`.

```csharp
public interface IContentLibrary {
    ValueTask<DidlObject?> GetAsync(string objectId, CancellationToken ct);
    ValueTask<BrowseResult> GetChildrenAsync(string containerId, int start, int count, SortCriteria sort, CancellationToken ct);
    ValueTask<BrowseResult> SearchAsync(string containerId, SearchCriteria criteria, int start, int count, CancellationToken ct);
    uint SystemUpdateId { get; } event EventHandler? Changed; }
public sealed class MediaServerDevice : IUpnpDevice { ... }
services.AddUpnpMediaServer<TLibrary>(o => o.FriendlyName = "...");
public sealed class FolderLibrary : IRefreshingLibrary;       // scans and watches folders
```

The library interface is the extension point. `FolderLibrary` is the ready one: it builds the tree (folders, artists,
albums) from audio, video and images, watches for changes (`FileSystemWatcher`, inotify on Linux, plus a rescan
every hour by default, since watching misses changes on network shares), never follows links, and keeps its index in
memory. Tags are cached in a JSON file, so that a restart reads only new and changed files. Object and resource IDs are
opaque and stable across restarts; paths are never taken from a request. A media folder that holds nothing is listed
all the same, so that a first file can be uploaded. A scan lists the files first and
reads their tags afterwards, the folder last browsed first. While there is nothing else to show, the listing and then
the progress are published; the web interface asks `api/status` how far it is. Metadata comes from
[ATL](https://www.nuget.org/packages/z440.atl.core) (audio tags, duration, cover art) and
[MetadataExtractor](https://www.nuget.org/packages/MetadataExtractor) (image size and date, MP4/MOV/AVI duration and
resolution); it is not run on Matroska and WebM video, where it would seek through every cluster (seconds per file
on a slow disk) for nothing that is used. Other containers such as MKV get name, size and MIME type only, unless an `IMediaProbe` is set in
`FolderLibraryOptions.Probe`. It is asked only for what is still missing, and its identity is stored with the cache.

The add-on package `Upnp.Server.MediaInfo` is such a probe. It calls
[MediaInfoLib](https://mediaarea.net/en/MediaInfo) through its own P/Invoke layer and ships no native code. The
media server app bundles the library (`MediaInfo.targets`): official MediaArea downloads with pinned SHA-256, left out
with `-p:BundleMediaInfo=false`. A library installed by the distribution is used where none lies beside the program. The NuGet package `MediaInfo.Core.Native` is not used: its publisher is not MediaArea, and its Windows
binaries are unsigned.

**Playlists** ([formats](docs/playlists.md)). `.m3u`, `.m3u8` and `.pls` files are containers (`object.container.playlistContainer`) in their folder,
in file order. A local entry is looked up among the scanned files only; names in the DOS or Windows code page are tried
too. `http`/`https` entries are published unfetched as `audioBroadcast` or, for `.m3u8`, as `videoBroadcast`.

**Web interface.** With `WebPages` set, the server answers browsers below `web/` and on `localhost`. The device
description names the page as `presentationURL` (with a web port of its own as an address, per asking network; none on
IPv6 link-local). With `WebPageEntry` the host announces a second root device `Basic:1` that leads to the same page,
for Windows' double-click. The library
serves the data, the application the page: `api/browse` lists a folder as JSON and `api/search` what has the text
in its title. With a `Converter` there are also `api/info` (length, whether to convert, sound and subtitle tracks, chapters),
`api/subtitles` (one subtitle track of text as WebVTT; tracks from 1000 on are subtitle files beside the film, read
with their format named to ffmpeg, never guessed), `api/stream`
(MP4 in fragments from a start time and with a chosen sound track, 1080p at most, made while it is sent; `conversion=`
overrides the server's `ConversionMode` for this stream, by name only) and
`api/thumb` (a small JPEG of a photo, or of a video the browser cannot read; with `at=` of one second of a video, for
the chapter bar: the key frame before it, one ffmpeg at a time at idle priority, clamped to the length, the last 300 in
memory, never saved). Such a stream is a `WebContent` with `Open` instead of a
body: not opened for HEAD, 503 when none is free. Seeking is a new stream; a viewer's new one replaces its old one.
`MediaServerDevice.Dispose` ends what runs. Nothing converted is stored. Thumbnails are kept in memory;
with `FolderLibraryOptions.SavePreviews` also in `FolderLibraryOptions.PreviewFolder`, one folder in it for each media folder (`PreviewStore`), named
after path, size and time of the file, so that a changed file finds none. A complete scan removes the rest; the media
folders are not written to. `GET api/previews` says what is saved, `DELETE api/previews` removes it, with a
login token or from the same computer.
`POST api/previews`, with the same rights, makes the missing ones: one run at a time over what is listed then, one file
after the other with ffmpeg at idle priority and outside the turns viewers wait for; `DELETE api/previews/run` ends it,
as `DELETE api/previews` does first, and `GET` says `running`.
UPnP devices always get the file as it is.
Radio and TV go from their stations straight to the browser. Where it cannot play HLS itself, the media server's page
does so with hls.js, a file of the page loaded on first use; the station then has to allow that (CORS). The server
relays nothing; it only reads the song a station names (`api/song`, 6.2). A channel's subtitles are loaded by hls.js and drawn by the page, as a film's are, off until chosen.

### 3.6 Upnp.Client (MediaRenderer)

Despite the name, this package is the **renderer device** that is controlled remotely.
Services: `AVTransport:1`, `RenderingControl:1`, `ConnectionManager:1`.

```csharp
public interface IMediaPlaybackBackend : IAsyncDisposable {
    Task LoadAsync(Uri uri, DidlItem? metadata, CancellationToken ct);
    Task PlayAsync(CancellationToken ct);  Task PauseAsync(CancellationToken ct);  Task StopAsync(CancellationToken ct);
    Task SeekAsync(TimeSpan position, CancellationToken ct);
    Task SetVolumeAsync(int percent, CancellationToken ct);  Task SetMuteAsync(bool mute, CancellationToken ct);
    int Volume { get; }  bool Mute { get; }
    TimeSpan Position { get; }  TimeSpan? Duration { get; }
    IReadOnlyList<ProtocolInfo> SupportedProtocols { get; }
    event EventHandler<PlaybackStateChangedEventArgs>? StateChanged;
    event EventHandler<PositionChangedEventArgs>? PositionChanged;
    event EventHandler<MetadataChangedEventArgs>? MetadataChanged;
    event EventHandler<VolumeChangedEventArgs>? VolumeChanged; }

public interface IMediaRendererControl {   // the ONLY way to change renderer state, for SOAP and UI alike
    RendererState State { get; } TimeSpan Position { get; }
    event EventHandler<RendererState>? StateChanged;
    Task SetUriAsync(Uri? uri, string? didlMetadata, CancellationToken ct);
    Task PlayQueueAsync(IReadOnlyList<QueueEntry> queue, int index, CancellationToken ct);  // a URI set alone ends it
    Task SkipAsync(int tracks, CancellationToken ct);             // also AVTransport Next and Previous
    Task SetRepeatAsync(RepeatMode mode, CancellationToken ct);   // off, one, all; no SetPlayMode
    Task PlayAsync(CancellationToken ct); /* Pause, Stop, Seek, SetVolume, SetMute */ }
```

`services.AddUpnpMediaRenderer<TBackend>()` announces the device. Commands that take longer than 2 s are answered
while the state is `TRANSITIONING`; a late failure shows as `TransportStatus=ERROR_OCCURRED`.
A failed load, start or stop leaves the renderer stopped; a failed pause, seek or volume change leaves it playing or
paused, until the next command that works clears the status. A volume change that fails while stopped is not shown.

`NullPlaybackBackend` ships for headless use and tests. The LibVLC backend lives in the player app, so no library
depends on LibVLC.

Transport state machine: `NO_MEDIA_PRESENT → STOPPED → TRANSITIONING → PLAYING ⇄ PAUSED_PLAYBACK → STOPPED`.
Illegal transitions return error 701. Commands are serialized through one `Channel<T>` so SOAP and UI calls cannot interleave.

### 3.7 Upnp.Controller

```csharp
public sealed class ControlPoint {      // ConnectAsync(location), FindAsync(discovery, deviceType)
}                                       // RemoteDevice.Service(type), LocationNear(renderer)
public sealed class DeviceWatcher {     // IAsyncEnumerable<DeviceEvent> WatchAsync: found / updated / lost
}
public interface IContentDirectoryClient { /* BrowseAsync, BrowseAllAsync, BrowsePagesAsync, GetAsync, SearchAsync */ }
public interface IAVTransportClient { /* SetUri, Play, Pause, Stop, Seek, Next, Previous, GetState, GetPosition */ }
public interface IRenderingControlClient { /* GetVolume, SetVolume, GetMute, SetMute */ }
public interface IEventSubscriber { IAsyncEnumerable<ServiceEvent> SubscribeAsync(RemoteService service, CancellationToken ct); } // auto-renews
services.AddUpnpController();
```

A description may only name URLs on its own host; redirects and proxies are not used; replies are bounded and timed.
A server hands out media URLs with the address it was asked on, so a controller connects to it on the network of the
renderer (`LocationNear`).

## 4. Local NuGet workflow

### 4.1 nuget.config

```xml
<configuration>
  <config><add key="globalPackagesFolder" value="artifacts/nuget-cache" /></config>
  <packageSources><clear />
    <add key="local" value="./artifacts/packages" />
    <add key="nuget.org" value="https://api.nuget.org/v3/index.json" />
  </packageSources>
  <packageSourceMapping>
    <packageSource key="local"><package pattern="Upnp.*" /></packageSource>
    <packageSource key="nuget.org"><package pattern="*" /></packageSource>
  </packageSourceMapping>
</configuration>
```

Source mapping keeps `Upnp.*` from ever resolving from nuget.org (dependency confusion). A repository-local cache
means refreshing packages never touches the user's global cache.
The feed folder must exist before restore, hence the committed `.gitkeep`.

### 4.2 Directory.Build.props

```xml
<Project>
  <PropertyGroup>
    <TargetFramework>net10.0</TargetFramework>
    <LangVersion>14</LangVersion>
    <Nullable>enable</Nullable>
    <ImplicitUsings>enable</ImplicitUsings>
    <TreatWarningsAsErrors>true</TreatWarningsAsErrors>
    <UpnpVersion>$([System.IO.File]::ReadAllText('$(MSBuildThisFileDirectory)VERSION').Trim())</UpnpVersion>
    <Version>$(UpnpVersion)</Version>
    <Authors>Alexander Feuster</Authors>
    <PackageLicenseExpression>MIT</PackageLicenseExpression>
    <DebugType>embedded</DebugType>
    <EmbedAllSources>true</EmbedAllSources>
    <IsPackable>false</IsPackable>
  </PropertyGroup>
  <PropertyGroup Condition="$(MSBuildProjectName.StartsWith('Upnp.')) and !$(MSBuildProjectName.StartsWith('Upnp.App.')) and !$(MSBuildProjectName.EndsWith('.Tests'))">
    <IsPackable>true</IsPackable>
    <IsAotCompatible>true</IsAotCompatible>
    <GenerateDocumentationFile>true</GenerateDocumentationFile>
  </PropertyGroup>
</Project>
```

Only the libraries are packed. The version is read from the `VERSION` file in the repository root. With warnings as errors, an undocumented public member in a
library fails the build (CS1591); that is intended. Debugging across package boundaries uses **embedded PDBs with
embedded sources**, not `.snupkg`: symbol packages are meant for a symbol server, which a folder feed is not.

A release tag also publishes the packages to GitHub Packages (`release.yml`), where a version cannot be replaced;
builds of this repository still take them from the local feed only.

### 4.3 Directory.Packages.props

`ManagePackageVersionsCentrally=true`. Internal packages use `Version="$(UpnpVersion)"`. External packages are pinned to
exact versions (see section 8 for the current candidates).

### 4.4 Build scripts

Order: `Core → Ssdp, WebServer → Hosting → Server → Server.MediaInfo, Client, Controller → tests → apps`.
The scripts pack the libraries; tests and apps are built afterwards against the fresh packages.

`build-packages.ps1`:

```powershell
$ErrorActionPreference = 'Stop'; $PSNativeCommandUseErrorActionPreference = $true
Set-Location $PSScriptRoot
# A failed delete (e.g. locked DLL) must stop the script, or apps keep the old package.
foreach ($path in 'artifacts/nuget-cache/upnp.*', 'artifacts/packages/Upnp.*.nupkg') {
    if (Test-Path $path) { Remove-Item $path -Recurse -Force }
}
foreach ($p in 'Core','Ssdp','WebServer','Hosting','Server','Server.MediaInfo','Client','Controller') {
    dotnet pack "src/Upnp.$p" -c Release -o artifacts/packages
}
```

`build-packages.sh`:

```bash
#!/usr/bin/env bash
set -euo pipefail
cd "$(dirname "$0")"
rm -rf artifacts/nuget-cache/upnp.* artifacts/packages/Upnp.*.nupkg
for p in Core Ssdp WebServer Hosting Server Server.MediaInfo Client Controller; do
  dotnet pack "src/Upnp.$p" -c Release -o artifacts/packages
done
```

The PowerShell script needs PowerShell 7.4 or later, so that a failing `dotnet pack` stops it.
Consequence of the package-only rule: a change in `Upnp.Core` is visible downstream only after running the script.

## 5. Protocol details

Normative reference: [UDA 1.1](https://openconnectivity.org/upnp-specs/UPnP-arch-DeviceArchitecture-v1.1.pdf)
and [UDA 2.0](https://openconnectivity.org/upnp-specs/UPnP-arch-DeviceArchitecture-v2.0-20200417.pdf).
Devices advertise **UPnP/1.1** and `:1` device and service types for the widest interoperability.

### 5.1 SSDP

Background: [draft-cai-ssdp-v1-03](https://datatracker.ietf.org/doc/html/draft-cai-ssdp-v1-03) (expired; UDA is normative).

- IPv4 `239.255.255.250:1900`; IPv6 port 1900, listening on `FF02::C`, `FF05::C` and `FF0E::C`; sending to
  `FF02::C` from link-local and `FF05::C` from unique local addresses. Global addresses are not served.
- Malformed datagrams are only logged at debug level, so LAN noise does not hide errors in `UpnpDiagnostics`.
- Known limit: a unicast `M-SEARCH` to the shared port 1900 may be delivered to another process on the host.
- Advertisements: 3 for the root device, 2 per embedded device, 1 per service type in each device.
- `NOTIFY` `ssdp:alive` (`CACHE-CONTROL: max-age=300`, re-sent at a random interval below half of max-age),
  `ssdp:byebye` on shutdown, `ssdp:update` when a network change alters the set of interfaces.
  Send `BOOTID.UPNP.ORG` and `CONFIGID.UPNP.ORG`.
- `M-SEARCH`: answer unicast after a random delay in `[0, MX]`, MX capped at 5. Support `ssdp:all`, `upnp:rootdevice`,
  UDN, device type and service type.
- Multicast TTL 2 (IPv4) and hop limit per UDA (IPv6).

Sockets:

| Concern | Windows | Linux |
|---|---|---|
| Port 1900 shared with other stacks | `ReuseAddress` before bind (coexists with `SSDPSRV`) | `ReuseAddress` before bind |
| Receive IPv4 | bind `Any:1900`, `AddMembership` per interface | bind `Any:1900`, `AddMembership` per interface index |
| Receive IPv6 | second socket on `IPv6Any:1900`, IPv6-only, join both groups per interface index | same |
| Which interface received | `ReceiveMessageFrom` + `IPPacketInformation` | same |
| Send | one send socket per interface, bound to its address, `MulticastInterface` set | same; never send from `0.0.0.0` |

On Linux a socket bound to `Any` also receives multicast groups that other sockets on the host joined. We keep
`Any` (binding to the group address would lose unicast `M-SEARCH`) and drop every datagram whose destination
address and interface, taken from `IPPacketInformation`, are not ones we serve (confirmed for IPv4 and IPv6,
see [docs/spikes.md](docs/spikes.md)). `MulticastInterface` takes the index in network byte order for IPv4.

Unicast `M-SEARCH` replies to port 1900 may be delivered to another process sharing the port, so the discovery
client sends from an ephemeral port. Interfaces that are down, loopback or without multicast are skipped, and
`NetworkAddressChanged` rebuilds the sockets. `LOCATION` always carries the address of the sending interface.
Received `LOCATION` URLs are accepted only if they are HTTP and point into the receiving subnet.

Docs: [System.Net.Sockets](https://learn.microsoft.com/dotnet/api/system.net.sockets).

### 5.2 HTTP and media streaming

- Kestrel binds the chosen interface addresses with a dynamic port by default.
  Docs: [Kestrel](https://learn.microsoft.com/aspnet/core/fundamentals/servers/kestrel).
- Media has no minimum data rate, so a paused renderer is not cut off; at most 200 connections are open per
  listen address and 64 per source. Sources outside the subnets are dropped when they connect.
- Media is sent with `Results.File(..., enableRangeProcessing: true)`: `Accept-Ranges: bytes`, `206`, `416`, `HEAD`,
  conditional requests ([RFC 9110 §14](https://www.rfc-editor.org/rfc/rfc9110.html#section-14)). One range per request is enough.
- DLNA headers:
  - `contentFeatures.dlna.org: DLNA.ORG_OP=01;DLNA.ORG_CI=0;DLNA.ORG_FLAGS=01700000000000000000000000000000`
    (images: `DLNA.ORG_FLAGS=00F00000000000000000000000000000`), returned when the request has `getcontentFeatures.dlna.org: 1`.
  - `transferMode.dlna.org: Streaming` for audio/video, `Interactive` for images.
  - `protocolInfo`: `http-get:*:<mime>:<same DLNA fields>`; `DLNA.ORG_PN` only when the profile is certain.
  - DLNA guidelines are not freely published; these values are checked against real devices in the interop phase.

### 5.3 SOAP control

[SOAP 1.1](https://www.w3.org/TR/2000/NOTE-SOAP-20000508/), `POST` with `SOAPACTION: "urn:...:service:X:1#Action"`.
Faults are HTTP 500 with a `UPnPError` detail. Request bodies are limited to 64 KiB.

| Code | Meaning |
|---|---|
| 401, 402, 501 | invalid action, invalid args, action failed |
| 600-699 | common errors (value invalid, out of range, not implemented) |
| 700-799 | service-specific standard errors (e.g. ContentDirectory 701 no such object, AVTransport 701 transition not available) |
| 800-899 | vendor errors |

Action names and argument order come from the generated SCPD, which is the single source of truth.

### 5.4 Services and actions

Required/optional status follows the v1 service templates. "Optional, implemented" lists what we add.

| Service (spec) | Required | Optional, implemented |
|---|---|---|
| [ContentDirectory:1](https://upnp.org/specs/av/UPnP-av-ContentDirectory-v1-Service.pdf) | GetSearchCapabilities, GetSortCapabilities, GetSystemUpdateID, Browse | Search |
| [ConnectionManager:1](https://upnp.org/specs/av/UPnP-av-ConnectionManager-v1-Service.pdf) | GetProtocolInfo, GetCurrentConnectionIDs, GetCurrentConnectionInfo | none |
| [AVTransport:1](https://upnp.org/specs/av/UPnP-av-AVTransport-v1-Service.pdf) | SetAVTransportURI, GetMediaInfo, GetTransportInfo, GetPositionInfo, GetDeviceCapabilities, GetTransportSettings, Stop, Play, Seek, Next, Previous | Pause, GetCurrentTransportActions |
| [RenderingControl:1](https://upnp.org/specs/av/UPnP-av-RenderingControl-v1-Service.pdf) | ListPresets, SelectPreset | GetVolume, SetVolume, GetMute, SetMute |

Device templates: [MediaServer:1](https://upnp.org/specs/av/UPnP-av-MediaServer-v1-Device.pdf),
[MediaServer:4](https://upnp.org/specs/av/UPnP-av-MediaServer-v4-Device.pdf),
[MediaRenderer:1](https://upnp.org/specs/av/UPnP-av-MediaRenderer-v1-Device.pdf),
[MediaRenderer:3](https://upnp.org/specs/av/UPnP-av-MediaRenderer-v3-Device.pdf). Versions above 1 are not implemented.

`Seek` supports `REL_TIME` and `TRACK_NR`. `InstanceID` is 0 only.

### 5.5 GENA eventing

UDA section 4 is normative. Background: [draft-cohen-gena-client](https://datatracker.ietf.org/doc/html/draft-cohen-gena-client) (expired).

- `SUBSCRIBE` with `CALLBACK` and `NT: upnp:event` returns `SID` and `TIMEOUT: Second-1800`; renewal carries only `SID`;
  `UNSUBSCRIBE` removes. Invalid header combinations return 400, unknown SID 412.
- The initial `NOTIFY` (`SEQ: 0`, full state) follows the subscribe response. `SEQ` wraps to 1.
- One ordered send queue per subscriber with a timeout, so a slow controller cannot block others.
- AVTransport and RenderingControl event only `LastChange` (XML with `InstanceID val="0"`), moderated to at most one
  event per 200 ms. Position is **not** evented; controllers poll `GetPositionInfo`.
- ContentDirectory events `SystemUpdateID`; ConnectionManager events its three state variables.

## 6. Applications

### 6.1 Upnp.App.MediaServer

Generic Host with `Microsoft.Extensions.Hosting.WindowsServices` and `.Systemd` around `Upnp.Server`. It only reads
configuration (media folders, friendly name, port, state directory). See its
[README](apps/Upnp.App.MediaServer/README.md).

The launcher (`Upnp.App.MediaServer.Launcher`, Avalonia) holds no server code: it builds the server program's command
line, runs it, and calls its `service` command, elevated on Windows. It ends its server by closing the server's input
(`MediaServer:StopWithInput`). One media server runs per computer (`SingleInstance`), the service included.

### 6.2 Upnp.App.MediaPlayer (Avalonia)

[Avalonia](https://avaloniaui.net) with CommunityToolkit.Mvvm; [LibVLCSharp](https://code.videolan.org/videolan/LibVLCSharp) playback.

```
Views: MainWindow (video/album art, metadata, stream URI, transport bar, status bar), MiniPlayerWindow, LogDrawer, Settings
ViewModels: NowPlaying, Transport, NetworkStatus, Log
Services: LibVlcPlaybackBackend : IMediaPlaybackBackend ; renderer host from Upnp.Client ; LocalMedia
```

- **Library drawer:** browses media servers through `Upnp.Controller` and starts a file through
  `IMediaRendererControl`, like any controller would.
- **The player fetches media itself** and hands LibVLC the bytes: LibVLC would follow redirects and playlists to
  local files and network shares. Only http and https are requested, and content without a known binary media
  signature is refused. HLS streams go through a relay on 127.0.0.1 (random port, unguessable path): it fetches with
  http and https only, replaces every address in the manifests by one of its own and drops all others; LibVLC never
  sees an address of the stream. The volume follows hearing, gain = 10^(10·log2(p)/20). Behind an ID3 tag the demuxer is forced, so that LibVLC cannot choose a playlist reader.
- **Local files** (chosen or dropped by the user) are served by `LocalMedia` on 127.0.0.1, by number behind a random
  token, and queued like any other address. The `http`/`https` rule of control and backend stays as it is, and a
  controller sees no path. It is a UI feature: nothing a controller sends can add a file. An audio file's cover is the
  first picture of its tags (ATL), read only when asked for, pixel formats up to 10 MiB.
- **Full screen** hides everything but the stage of the same window; the video view is never moved, its native window
  would be made anew. Controls on the video are the content of `VideoView`, a window of its own: keys are handled
  there too, and a double click is read from `ClickCount`, since `DoubleTapped` comes twice there.
- **Look:** that of the server's web page, in `apps/Shared/Theme.axaml`; the colour themes of both are data in
  `apps/Shared/Themes.cs` ([style guide](docs/style-guide.md)): light and dark, between which the system's choice
  switches, and blue, red and green, each also as glass.
- **Languages:** `apps/Shared/lang/<id>.json`, keyed by the English text, so that English is the default and what
  shows where a translation is missing. The windows embed them; the server gives the page all of them as `texts.js`. Until the user chooses one, windows and
  page take the language the Windows setup was run in (`HKLM\Software\SharpUPnP`, `Language`).
  The Windows setup has its texts in `installer/lang/*.wxl`; `build-msi.ps1` builds it once per language and stores
  the differences in the one `.msi` as transforms, of which Windows Installer applies that of the display language.
- **Chapter bar:** `IChapters` of the backend gives the places (LibVLC's chapters, else every five minutes; the page
  has the same rule) and their pictures. These come from a second `MediaPlayer` without sound and window
  (`ChapterPictures`), which draws into memory through video callbacks and reads through an `HttpInput` of its own, so
  LibVLC still opens no address. A picture counts only once that player has reached the place: the first ones come
  from the start of the film. One at a time, cancelled with the film, disposed before LibVLC.
- **Visualizer:** `ISound` of the backend gives the levels of what is heard. LibVLC has no tap on a player's sound, so
  `SoundAnalysis` is a second `MediaPlayer` whose audio goes into callbacks: a file through an `HttpInput` of its own, a
  live stream as a copy of the bytes the first one reads (no second connection to the station). `Spectrum` turns the
  samples into 16 bands and `Visualizer` draws them; the page does the same with Web Audio, on a second audio element
  with `crossOrigin`, as an element once connected stays so and is silent for a station without CORS. The player
  draws on Avalonia's render thread in one call for all faces; `Pace` turns to the smaller field.
- **Radio:** a station is played without LibVLC's clock synchronisation (`:clock-synchro=0`). With it the half minute a
  server sends on connecting counts as late and is dropped, with gaps and jumps of the position after it. Nothing syncs
  again later: a sync needs a new connection, which is heard, and the lead of the server takes up the difference of the
  two clocks (28 s at 100 ppm last for days).
- **Station titles (ICY):** `HttpInput` asks with `Icy-MetaData: 1`; `IcyStream` takes the blocks out before anything
  else reads the bytes, and `TitleAt` gives each song when playing reaches its byte (`icy-br`). `IStreamTitle` of the
  backend brings it to the window; UPnP events do not carry it. The page asks the server (`api/song?id=`,
  `followSongs`), as many stations do not allow a browser to send that header: the server reads one block of the station
  of that library entry, keeps the answer 15 s for all viewers, and the call does not count for `MaxUsers`.
- **Sound and subtitle tracks** are chosen through `ITracks` of the backend; subtitles are off until chosen. This is a
  matter of the window: UPnP has no action for it, so it does not go through `IMediaRendererControl`.
- Data flow: `UI command → IMediaRendererControl → backend → state change → { GENA LastChange, UI }`.
  ViewModels never call the backend directly, so local actions are always evented to controllers.
- Events are marshalled with `Dispatcher.UIThread.Post`. The seek slider ignores updates while being dragged.
- Status bar: interface, IP, port, friendly name, connected controllers (from GENA subscribers).
- Mini player: small `Topmost` window. Log drawer: in-memory `ILogger` provider, bounded, showing renderer states,
  warnings and errors (the libraries do not log SOAP or GENA traffic).
- Accessibility: keyboard operable, automation names on controls.
- **Versions:** Avalonia 12. `LibVLCSharp.Avalonia` 3.10.2 is built against Avalonia 11.3 and works with 12 (video, mini
  player and closing checked on Windows x64).
- **Video surface:** `VideoView` is a native child window that hides ordinary Avalonia controls placed over it,
  so ordinary controls sit outside it. `VideoView.Content` does overlay on Windows and carries the full screen
  controls; on Linux that is unverified, so nothing essential may depend on it (Esc and F11 work without it). On Linux the view requires X11 or XWayland.
- **Native LibVLC:** Windows gets `VideoLAN.LibVLC.Windows` (3.0.24 contains x86, x64 and arm64).
  Linux uses the distribution packages (Ubuntu: `libvlc5`, `vlc-plugin-base`, `vlc-plugin-video-output`).
  The player maps `libvlc` to `libvlc.so.5` with `NativeLibrary.SetDllImportResolver`, so `libvlc-dev` is not needed.

### 6.3 Upnp.App.Controller

[Spectre.Console](https://spectreconsole.net) interactive CLI: discover devices, pick server and renderer, browse
(`Browse` with paging), send `SetAVTransportURI` with the item's DIDL-Lite, then Play, Pause, Seek, Volume.
Also usable with plain commands for scripts and headless hosts; `watch <renderer>` prints its events.

`Upnp.App.Controller.Gui` is the same control point as a window (Avalonia, the shared theme). It is a program of its
own, so that the command line one keeps its console output. It asks the renderer for state, position and volume once a
second instead of subscribing to events, which needs no inbound connection. When a file has played to its end it starts
the next one of the list; its search uses `Search` of the whole server.

## 7. Cross-cutting

### 7.1 Security (LAN only; UPnP has no authentication)

- Bind only to private and link-local addresses; reject requests whose source is outside the local subnets.
- GENA `CALLBACK` must be HTTP and resolve to the subscriber's own address
  ([CVE-2020-12695, CallStranger](https://nvd.nist.gov/vuln/detail/CVE-2020-12695)). Cap subscriptions.
- Validate the `Host` header against own addresses and names (DNS rebinding): the host name, alone and in the
  network's domains, `.local`, `.fritz` and `.fritz.box`, never a lookup of what was sent; `localhost` only on loopback. Further names only as
  configured (`AllowedNames`).
- Bound what is served at once where asked (`MaxUsers`, `UserLimit`): by address, media and page calls only. It
  spares a small computer and is no access control.
- Web page (media server, on unless switched off): reading is open to the local network like UPnP itself; changing
  files is off unless switched on and needs a login (below). Pages and
  `api/browse` and `api/search` below `web/`, with a Content-Security-Policy of `'self'`; for the stations and channels
  of playlists, media, pictures (their logos) and `fetch` may also reach `http` and `https`, and media and workers `blob:` (hls.js, which is
  part of the page). Scripts stay `'self'`. Also served on 127.0.0.1 and ::1, where only page, media and artwork are
  mapped; loopback is never announced.
- Conversion for the web page runs an installed ffmpeg (`Upnp.Server`): looked for at the configured path, beside the
  program and in absolute PATH entries, never by bare name. It reads local files of known container and picture formats
  only (no playlists), gets the path from the library, is started with separate arguments, runs twice at most and dies
  with its request. By default it spends bandwidth to save processor time (`ultrafast`, `-hwaccel auto`). Hardware
  decoding, and copying a picture, can give nothing at all (seen with HEVC in a Windows service): a conversion that ends
  without a byte is started once more in software, and that file stays in software until the server restarts;
  `Conversion` chooses a compromise (`balanced`) or the smallest streams (`small`). A listed hardware encoder need not
  run, so the graphics unit's one (Quick Sync on Windows, VA-API on Linux) is tried once, at the first start with
  ffmpeg, in the server's own account; the answer stays in `encoder.txt` of the data folder until that is deleted.
  `light` and `balanced` use it, with the same fallback to x264; a request unread for ten minutes ends.
- Rate-limit SSDP replies (amplification).
- Media is served by opaque ID only, inside configured roots, without following links out of them.
- A playlist can name only files that the scan found; its paths are never opened or probed. Its `http`/`https`
  addresses are published without being fetched, except that `api/song` reads one ICY block of a station, asked for by
  library ID, and answers with the title alone.
- Changing files (`FileAccessOptions`, off by default: web page and/or FTP) goes through `FileStore` alone. A path is
  matched level by level against the real entries of the shares, so `..`, short names, streams and links lead nowhere;
  names are checked, only published file types are taken, nothing is overwritten, an upload is written beside its place
  and renamed when complete. `LoginGuard` compares a PBKDF2 hash, delays and blocks guessers. The web calls take the
  token from a header, never a cookie, and refuse a foreign `Origin`; HTTP, so unencrypted. FTP requires TLS unless
  `FtpPlain` (port 21 on Windows, 2121 elsewhere), serves passive mode only, takes a data connection only from the control connection's address, and only the
  local subnets. A change is patched into the library at once, also while a scan runs.
- The About window of the web page reads `usage.json` (media server app): processor and memory of the server and the
  ffmpeg processes it started, the size of the JSON files in its state directory, and name, free and total space of the
  drives of the program and of the media folders. No login: whoever reaches the page sees it.
- The renderer fetches only `http`/`https` URIs; `file:` and other schemes are rejected.
- The player serves the files its user chose on 127.0.0.1 only, each by number behind a random token. Controllers see
  the address and title of what plays, no path; another user of the same machine could fetch those files with it.
- Treat all remote XML, headers and metadata as untrusted: size limits, no DTDs.

### 7.2 Deployment

- Windows Firewall and Linux `ufw`/`firewalld` must allow inbound UDP 1900 and the HTTP port. Documented per app.
- All apps need the ASP.NET Core runtime (because of `Upnp.WebServer`) or a self-contained publish.
- Releases are single files. The media server and the controller unpack native libraries only; the Windows player
  unpacks everything, as LibVLC looks for its plugins in folders. No trimming: it warns in hundreds of places.
- The media server installs itself (`service install`) as a Windows service of `LocalService`, or as a systemd unit.
- Publish targets (`publish-release.ps1`): `win-x64`, `win-arm64`, `linux-x64`, `linux-arm64`, and `osx-x64`,
  `osx-arm64` without the player, whose LibVLC setup covers Windows and Linux only.
- Setup file names carry version and commit. The license page of the MSI is made at each build from the staged release:
  the MIT license, then `THIRD-PARTY-NOTICES.md` and the license texts of the components.
- Setups (`installer/`): a WiX 5 MSI per Windows architecture, whose optional service feature runs the server's own
  `service` command, and `install.sh` in the Linux archives.
- Releases: a tag `v<VERSION>` makes `.github/workflows/release.yml` run `publish-release.ps1` for all six targets and
  attach the files, `SHA256SUMS.txt` and `installer/InstallInstructions.txt` to the release of that tag, or draft one.
  Nothing is signed.
- CI (`ci.yml`): packs and tests on Linux and Windows and keeps the packages with the run; they go to no feed.
- AOT: libraries are marked AOT compatible; releases are JIT.

### 7.3 Testing

Unit tests for XML round trips (with captured real-world samples), SSDP parsing, the transport state machine, range
and GENA behaviour. Integration tests run host and control point over loopback (test-only option that allows it);
multicast and interop tests are separate and manual or on dedicated runners (VLC, Kodi, a smart TV).
CI matrix: Windows and Linux. Tests use xunit.v3 on Microsoft.Testing.Platform (selected in `global.json`), run with
`dotnet test --solution Upnp.Libraries.slnx` and, for the apps, `dotnet test --solution Upnp.Apps.slnx`.

## 8. Dependencies

Versions of release 1.0.0; `Directory.Packages.props` is what counts.

| Package | Version | License | Used by |
|---|---|---|---|
| Avalonia | 12.2.2 | MIT | player, launcher, controller window |
| LibVLCSharp, LibVLCSharp.Avalonia | 3.10.2 | LGPL-2.1-or-later | player |
| VideoLAN.LibVLC.Windows | 3.0.24 | LGPL-2.1-or-later | player (Windows) |
| CommunityToolkit.Mvvm | 8.4.2 | MIT | player, controller window |
| Spectre.Console | 0.57.2 | MIT | controller |
| z440.atl.core | 8.1.0 | MIT | media server |
| MetadataExtractor | 2.10.0 | Apache-2.0 | media server |
| MediaInfoLib (native) | 26.12 | BSD-2-Clause | media server releases |
| xunit.v3 | 4.0.4 | Apache-2.0 | tests |

LGPL libraries are used unmodified and dynamically linked, only by the player; the MIT license of the packages is
unaffected, and player distributions include the LGPL notices. What a release holds, and under which license, is listed
in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md).

Further documentation: [dotnet pack](https://learn.microsoft.com/dotnet/core/tools/dotnet-pack),
[local feeds](https://learn.microsoft.com/nuget/hosting-packages/local-feeds),
[package source mapping](https://learn.microsoft.com/nuget/consume-packages/package-source-mapping).
