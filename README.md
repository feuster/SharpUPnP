# SharpUPnP

UPnP AV / DLNA-compatible libraries and apps in C# on .NET 10, for Windows and Linux.

The project is before release 1.0: the libraries and apps work, hardening is still open (see [TODO.md](TODO.md)).

## Apps

| App | What it does |
|---|---|
| [Media server](apps/Upnp.App.MediaServer/README.md) | Publishes folders of audio, video and images. Runs as a Windows service or systemd unit. |
| [Media player](apps/Upnp.App.MediaPlayer/README.md) | A renderer with a window, which can also browse media servers by itself. |
| [Controller](apps/Upnp.App.Controller/README.md) | Command line control point: find devices, browse, play. |

## Libraries

| Package | Contents |
|---|---|
| `Upnp.Core` | Models and serializers: device and service descriptions, SOAP, DIDL-Lite, events |
| `Upnp.Ssdp` | Discovery and announcement |
| `Upnp.WebServer` | HTTP server with media streaming and event endpoints |
| `Upnp.Hosting` | Puts a device on the network |
| `Upnp.Server` | MediaServer device and folder library |
| `Upnp.Server.MediaInfo` | Optional: duration and resolution for more containers through MediaInfoLib |
| `Upnp.Client` | MediaRenderer device with a replaceable playback backend |
| `Upnp.Controller` | Control point |

The packages are not published on a feed; they are built into `artifacts/packages`.

## Release

`./publish-release.ps1` builds self-contained archives into `artifacts/release` (see
[media server](apps/Upnp.App.MediaServer/README.md#release-archives)).

## Build

You need the .NET 10 SDK. The apps consume the libraries as NuGet packages, so pack them first, and again after
every change to a library:

```
./build-packages.ps1          # Windows, PowerShell 7.4 or later
bash build-packages.sh        # Linux
dotnet build Upnp.Apps.slnx
```

Tests:

```
dotnet test --solution Upnp.Libraries.slnx
dotnet test --solution Upnp.Apps.slnx
```

## Run

```
dotnet run --project apps/Upnp.App.MediaServer -- --MediaServer:Folders:0=C:\Media
dotnet run --project apps/Upnp.App.MediaPlayer
dotnet run --project apps/Upnp.App.Controller
```

On Linux, the player needs VLC's libraries; see its [README](apps/Upnp.App.MediaPlayer/README.md).

## Security

UPnP has no authentication. Use these apps only in a network you trust, and do not expose them to the Internet.

## Documentation

- [ARCHITECTURE.md](ARCHITECTURE.md): design
- [ROADMAP.md](ROADMAP.md): delivery phases
- [TODO.md](TODO.md): state and open points

The version of all libraries, packages and apps is in [VERSION](VERSION).

## License

[MIT](LICENSE)
