# SharpUPnP

[![CI](https://github.com/feuster/SharpUPnP/actions/workflows/ci.yml/badge.svg?branch=master)](https://github.com/feuster/SharpUPnP/actions/workflows/ci.yml)
[![Release](https://img.shields.io/github/v/release/feuster/SharpUPnP?include_prereleases)](https://github.com/feuster/SharpUPnP/releases)
[![License: MIT](https://img.shields.io/badge/license-MIT-blue)](LICENSE)
![.NET](https://img.shields.io/badge/.NET-10.0-512BD4)
![Platform](https://img.shields.io/badge/platform-windows%20%7C%20linux-lightgrey)

UPnP AV / DLNA-compatible libraries and apps in C# on .NET 10, for Windows and Linux. The server and the controller are
also built for macOS, where they have not been run yet.

Release 1.2.0. Known limits and what was not tried are listed in [TODO.md](TODO.md).

## Features

**Media server**
- Publishes folders of audio, video and images, with [playlists](docs/playlists.md) for music, internet radio and TV (with their logos), to any
  UPnP or DLNA player on the network
- Folders, artists and albums, with tags and cover art; duration and resolution through MediaInfoLib
- Shows what it has found while the first scan of a large drive still runs
- [Keeps the preview pictures](apps/Upnp.App.MediaServer/README.md#saved-previews) of its web page if wanted (off by
  default), outside the media folders, which stay unchanged; the tray icon of the service creates the missing ones at
  low priority, and stops that again
- Runs as a program, Windows service or systemd unit

**Web page** of the media server
- Browse, search, play and download in any browser, also on a phone; previews, full screen, repeat, slideshow of pictures
- Long folders come in parts: *Show more*, or just scroll on past it
- A [chapter bar in full screen](apps/Upnp.App.MediaServer/README.md#chapter-bar): the chapters of a film, else a
  place every five minutes, each with a picture (needs ffmpeg; off by default). Where the page has its own video
  controls, they offer speed, picture-in-picture and playing on a device as far as the browser can
- A [visualizer for music and radio](apps/Upnp.App.MediaServer/README.md#visualizer): a 3D spectrum or bars, with
  cover, title, seek bar and volume. Radio stations that name their songs show them
- The [number of devices served at once](apps/Upnp.App.MediaServer/README.md#users-at-once) can be limited (off by
  default)
- Reached by the computer's address or name, also as `name.local`, `name.fritz` and `name.fritz.box`; names of your own domain can be added
- With an installed [ffmpeg](apps/Upnp.App.MediaServer/README.md#conversion-with-ffmpeg) it plays files the browser
  cannot, with a choice of sound and subtitle tracks; subtitle files beside a film are offered too
- Conversion [light on the processor, balanced or with small streams](apps/Upnp.App.MediaServer/README.md#conversion-with-ffmpeg),
  set for the server and, if wanted, per browser; uses Quick Sync or VA-API where it runs, no graphics card is needed; decoding by the graphics unit can be switched off
- TV (HLS) also where the browser cannot play it itself, with [hls.js](THIRD-PARTY-NOTICES.md)
- [Upload and delete files](apps/Upnp.App.MediaServer/README.md#adding-and-deleting-files) there or by FTP with TLS
  (both off by default, behind a login)
- *About* shows what the server takes of processor and memory, the size of its data and of the saved previews, and the free space on its drives

**Media player** (Windows, Linux)
- A UPnP renderer: controllers send it music, video and pictures
- Also plays on its own: from media servers, or files and folders of the computer
- Queue with repeat, sound and subtitle tracks, full screen, mini player, keyboard control
- A chapter bar with pictures in full screen, off by default
- A visualizer for music and radio, a 3D spectrum or bars, in the window and in full screen; on by default. Radio stations that name their songs show them

**Controller**
- Finds servers and renderers, browses and searches, plays one file after the other
- As a window or on the command line

**Launcher and setup**
- A window for all settings of the media server, to start it or install it as a service; a tray icon for the service
- Windows setup with optional service and firewall rules; `install.sh` for Linux

Windows, web page and setup speak English, German, French, Spanish and Italian, and have light, dark, blue, red and green themes, each also
as glass with highlights (web page and windows).

## Screenshots

| Web page: pictures | Web page: video |
|---|---|
| ![Web page showing a folder of pictures, dark theme](docs/screenshots/web-pictures.png) | ![Web page playing a video, light theme](docs/screenshots/web-video.png) |

| Web page: folders, in a glass theme |
|---|
| ![Web page showing the folder tiles of the playlists, light glass theme](docs/screenshots/web-folders.png) |

| Web page on a phone, in three glass themes |
|---|
| ![Three phone views of the web page: folders in dark glass, pictures in light glass, folders in red glass](docs/screenshots/web-phone.png) |

| Web page: music | |
|---|---|
| ![Web page playing an MP3 from a folder of music with cover art](docs/screenshots/web-music.png) | |

| Web page: visualizer | Web page: chapter bar in full screen |
|---|---|
| ![A 3D spectrum over the web page, with cover, title, seek bar and volume below it](docs/screenshots/web-visualizer.png) | ![A film in full screen with a row of chapter pictures above the controls](docs/screenshots/web-chapters.png) |

| Web page: radio playlist | Web page: TV from a playlist |
|---|---|
| ![Web page playing a radio station, with the song the station names below the 3D spectrum](docs/screenshots/web-radio.png) | ![Web page playing a TV channel of a playlist](docs/screenshots/web-tv.png) |

| Themes of the web page and the windows |
|---|
| ![The web page in the themes light, dark, blue, red and green](docs/screenshots/themes.png) |

Light and dark are what *As the system* switches between; blue, red and green are chosen in the settings.

| Media player: radio with its song and the visualizer |
|---|
| ![Media player window with a 3D spectrum, the station and the song it names](docs/screenshots/player-visualizer.png) |

| Media player | Controller |
|---|---|
| ![Media player playing a video](docs/screenshots/player.png) | ![Controller window with server, renderer and playback controls](docs/screenshots/controller.png) |

*Big Buck Bunny* (c) copyright 2008, Blender Foundation, [peach.blender.org](https://peach.blender.org), licensed under
[CC BY 3.0](https://creativecommons.org/licenses/by/3.0/). The pictures are CC0. The music is
from [Remix.Kwed.Org](https://remix.kwed.org/), where the remixes of C64 tunes are free to download. The music, film and station of the visualizer and chapter bar pictures are generated test media. TV is the public stream of ARTE;
the rights to what they show remain with them.

## Apps

| App | What it does |
|---|---|
| [Media server](apps/Upnp.App.MediaServer/README.md) | Publishes media folders, also as a web page |
| [Media server launcher](apps/Upnp.App.MediaServer.Launcher/README.md) | Settings, start and service of the media server; tray icon |
| [Media player](apps/Upnp.App.MediaPlayer/README.md) | A renderer with a window, which can also browse media servers by itself |
| [Controller](apps/Upnp.App.Controller/README.md) | Control point, as a window or on the command line |

The look of the web page and the windows is described in the [style guide](docs/style-guide.md). One media server runs
per computer, and the player plays the files given on its command line.

## Libraries

| Package | Contents |
|---|---|
| `Upnp.Core` | Models and serializers: device and service descriptions, SOAP, DIDL-Lite, events |
| `Upnp.Ssdp` | Discovery and announcement |
| `Upnp.WebServer` | HTTP server with media streaming and event endpoints |
| `Upnp.Hosting` | Puts a device on the network |
| `Upnp.Server` | MediaServer device, folder library, web interface and conversion with ffmpeg |
| `Upnp.Server.MediaInfo` | Optional: duration and resolution for more containers through MediaInfoLib |
| `Upnp.Client` | MediaRenderer device with a replaceable playback backend |
| `Upnp.Controller` | Control point |

A release tag publishes the packages to GitHub Packages
(`https://nuget.pkg.github.com/feuster/index.json`); reading them there needs a GitHub token with `read:packages`, even
for public packages. Each CI run also keeps them as `nuget-packages`. The
[developer guide](docs/developer-guide.md) shows how to use them, with examples.

## Release

`./publish-release.ps1` (PowerShell 7.4 or later) builds self-contained archives into `artifacts/release/<version>`, after deleting all earlier builds in `artifacts/release`, each program as a single file, and a setup for Windows
(see [installer/README.md](installer/README.md); the Linux archives have an `install.sh`). File names carry the version
of [VERSION](VERSION) and the commit, and the setup shows all included licenses:

```
./publish-release.ps1                          # all targets
./publish-release.ps1 -Rid <rid>[,<rid>...]    # only these targets
./publish-release.ps1 -NoMediaInfo             # without MediaInfoLib
./publish-release.ps1 -NoSetup                 # archives only
Get-Help ./publish-release.ps1 -Detailed       # help
```

| Argument | Values | Default | Effect |
|---|---|---|---|
| `-Rid` | `win-x64`, `win-arm64`, `linux-x64`, `linux-arm64`, `osx-x64`, `osx-arm64` | all six | Targets to build |
| `-NoMediaInfo` | switch | off | Leaves MediaInfoLib out; file names end in `-nomediainfo` |
| `-NoSetup` | switch | off | No Windows setup (.msi) |

The arguments can be combined. They need a `pwsh` prompt: "Run with PowerShell" in the Explorer starts the script
without arguments, so it builds everything. The macOS archives have no player. Notices of the included components
are in [THIRD-PARTY-NOTICES.md](THIRD-PARTY-NOTICES.md); notes for Linux
and macOS are in the [media server README](apps/Upnp.App.MediaServer/README.md#quick-start).

On GitHub, `.github/workflows/release.yml` builds the same: a tag `v<VERSION>` (or `V<VERSION>`) collects all targets with their checksums in a draft release, which is published by hand, or adds them to the release already made for that tag. A tag also publishes the NuGet packages; started by hand (*Run workflow*) it only builds and keeps the files with the run.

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
dotnet run --project apps/Upnp.App.MediaServer -- "--MediaServer:Folders:0=<media-folder>"
dotnet run --project apps/Upnp.App.MediaServer.Launcher
dotnet run --project apps/Upnp.App.MediaPlayer
dotnet run --project apps/Upnp.App.Controller.Gui
dotnet run --project apps/Upnp.App.Controller
```

Replace `<media-folder>` with a folder to publish. The first build of the server downloads MediaInfoLib; see its
[README](apps/Upnp.App.MediaServer/README.md#mediainfolib) to build without it.

ffmpeg is optional and not part of SharpUPnP; without it, its tests are skipped.

On Linux, the player needs VLC's libraries; see its [README](apps/Upnp.App.MediaPlayer/README.md).

## Security

UPnP has no authentication. Use these apps only in a network you trust, and do not expose them to the Internet.
Uploading and deleting files (web page or FTP) is off until switched on and needs a password.

## Documentation

- [Developer guide](docs/developer-guide.md): using the packages
- [ARCHITECTURE.md](ARCHITECTURE.md): design
- [ROADMAP.md](ROADMAP.md): delivery phases
- [TODO.md](TODO.md): state and open points

The version of all libraries, packages and apps is in [VERSION](VERSION). A build from a git checkout adds the commit,
with `-dirty` when files were changed since.

## License

[MIT](LICENSE) Copyright © 2026-2027 Alexander Feuster.

## Note on the use of AI (voluntary)

Parts of this project (source code, tests and documentation) were created with the assistance of AI language models:

- Claude Sonnet 5.6 (Anthropic), used through Claude Code
