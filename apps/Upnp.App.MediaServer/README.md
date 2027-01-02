# SharpUPnP media server

A MediaServer:1 that publishes folders of audio, video and images, with a web page for browsers.

The program is a single file and needs no .NET: take `Upnp.App.MediaServer` (on Windows `Upnp.App.MediaServer.exe`)
from the `media-server` folder of a release archive. `appsettings.json` beside it is optional. There is also a
[setup](../../installer/README.md), which can install the service too.

In the commands below, replace `<media-folder>` with a folder to publish and `<install-dir>` with the folder the program
is in.

## Quick start

Windows (PowerShell, in `<install-dir>`):

```
.\Upnp.App.MediaServer.exe "--MediaServer:Folders:0=<media-folder>"
```

Linux and macOS (in `<install-dir>`):

```
./Upnp.App.MediaServer "--MediaServer:Folders:0=<media-folder>"
```

Then open `http://localhost:8290/`. `Ctrl+C` stops the server.

Linux also needs the ICU library (`libicu`), which desktop systems have. macOS has not been tried; the programs are not
notarized, remove the quarantine mark after unpacking with `xattr -dr com.apple.quarantine <folder>`.

## Run as a service

The [launcher](../Upnp.App.MediaServer.Launcher/README.md) does this from a window.

The program installs itself as a Windows service or a systemd unit that starts with the system. Put it where it is to
stay first: the service runs it from there.

Windows (terminal started as administrator):

```
.\Upnp.App.MediaServer.exe service install "--MediaServer:Folders:0=<media-folder>"
.\Upnp.App.MediaServer.exe service start
.\Upnp.App.MediaServer.exe service stop
.\Upnp.App.MediaServer.exe service uninstall
```

Linux with systemd:

```
sudo ./Upnp.App.MediaServer service install "--MediaServer:Folders:0=<media-folder>"
sudo ./Upnp.App.MediaServer service start
sudo ./Upnp.App.MediaServer service stop
sudo ./Upnp.App.MediaServer service uninstall
```

`install` takes the settings below as `--MediaServer:<name>=<value>` and keeps them in the service; relative paths are
made absolute. To change them, uninstall and install again. macOS has no `service` command.

On Windows the service is `SharpUPnPMediaServer` and runs as `NT AUTHORITY\LocalService`:

- `<install-dir>` should be writable by administrators only, such as a folder under `C:\Program Files`. The same goes
  for the folder of an ffmpeg named in `FFmpegPath`: whoever can replace a program there runs it as the service.
- The service must be able to read the program and the media. It may not see your own folders, and never sees mapped
  drives.
- It unpacks the libraries inside the program into `<install-dir>\extract`.
- `install` prints the firewall command; it does not change the firewall itself.
- It does not have your `PATH`: name ffmpeg with `--MediaServer:FFmpegPath=<ffmpeg>` or put it beside the program.

On Linux the unit is `upnp-mediaserver`, run by a user that systemd makes up for it: the program and the media must be
readable by everyone, and cannot lie in a home folder that others may not enter. Logs: `journalctl -u upnp-mediaserver`.

Only one server runs on a computer: a second one, also beside the installed service, says so and ends.
**About** on the web page shows the version, the project page and what the server, its ffmpeg processes included, takes of
the processor and the memory at the moment, the size of its JSON files (the tag cache), and the free space on the drives of the program and of the media folders.

## Settings

In the Windows Explorer's *Network* view the server appears twice: the media server itself, which a double-click
plays from (right-click: *View device webpage*), and *<name> (Web)*, which a double-click opens the web page of.

The page also answers to the computer's name, alone or in the network's domain (`http://mypc:8290/`,
`http://mypc.fritz.box:8290/`), where the network resolves it; other domain names are refused.

**Settings** on the web page chooses the theme (as the system, light, dark, blue, red or green, each of the five also as glass) and the language (English, the default,
German, French, Spanish or Italian); the browser remembers both.

Settings (`appsettings.json`, section `MediaServer`, or the command line):

| Setting | Meaning |
|---|---|
| `Folders` | The media folders. Required. As many as needed, see [Number of media folders](#number-of-media-folders). |
| `Interfaces` | Network adapters to serve on, e.g. `LAN 1 (00:11:22:33:44:55)`; empty for all. The MAC address selects the adapter. The server logs the names at start. |
| `FriendlyName` | Name shown by control points. |
| `Port` | HTTP port, default 8290; 0 picks a free one on every address, different at each start. |
| `WebPage` | `true` (default) serves the web page, `false` switches it off. |
| `WebPort` | A port of its own for the web page; 0 (default) shares `Port`. |
| `MaxUsers` | How many devices are served at once; 0 (default) for no limit. See [Users at once](#users-at-once). |
| `FFmpegPath` | The ffmpeg that converts for the web page; empty (default) searches for one. |
| `Conversion` | What a conversion spends: `light` (default), `balanced` or `small`. See [Conversion with ffmpeg](#conversion-with-ffmpeg). |
| `StateDirectory` | Where the device ID and the tag cache (`metadata.json`) are kept. |
| `RescanInterval` | `hh:mm:ss` between full rescans, default `01:00:00`; `00:00:00` for never. |
| `SavePreviews` | `true` keeps the preview pictures of the web page on the server. Default `false`. See [Saved previews](#saved-previews). |
| `WebUpload` | `true` lets a logged-in user upload and delete files on the web page. Default `false`. See [Adding and deleting files](#adding-and-deleting-files). |
| `Ftp` | `true` serves the media folders by FTP. Default `false`. |
| `FtpPort` | Port of FTP, default 21 on Windows and 2121 elsewhere, where ports below 1024 need special rights. |
| `FtpPlain` | `true` also allows FTP without TLS. Default `false`. |
| `User`, `Password` | The login for both. Required when one of them is on. `service install` stores `PasswordHash` in place of the password. |

A scan first looks through the folders, then reads the tags; the folder last opened goes first. The web page shows how
far it is. As long as there is nothing else to show (the first start, or a drive that was not there), every file is
listed by its name as soon as it is found, and tags follow every 30 seconds. Playlists are there from
the start; while folders are still being looked through, one may be short of entries.

Changes are noticed at once by watching the folders (inotify on Linux). The rescan catches what watching misses:
changes another computer makes on a network share, above all. Switch it off only for local disks that are always
mounted. A folder that cannot be watched is rescanned every 5 minutes regardless. A file that
cannot be read, a locked one for example, is tried again after 5 minutes, then at doubling intervals.

The tag cache holds file paths and tags. It only saves time at the next start and may be deleted. Delete it too
if a tag editor kept both the size and the time of a file, so that the old tags stay.

The extension decides what is published; the type announced follows the file's first bytes where they are clear, so
a FLAC file named `.mp3` is served as FLAC. Published: audio (MP3, FLAC, M4A, AAC, OGG, Opus, WAV, AIFF, WMA, APE, WavPack, DSD, AC3, DTS and more),
video (MP4, MKV, WebM, AVI, DivX, MOV, MPEG, TS, M2TS, VOB, WMV, FLV, 3GP, OGV) and images (JPEG, PNG, GIF, BMP,
WebP, TIFF, HEIC, AVIF). UPnP players get each file as it is and have to support the format themselves; only the web page can convert. Subtitle files
and disc images are not published. Links and hidden or system files are not published.

Playlists (`.m3u`, `.m3u8`, `.pls`) appear as folders, in their own order. A file they name is listed only if it lies
in a media folder; `http` and `https` addresses (internet radio, TV channels) are passed on as they are, and the server
does not fetch them (only the song a radio station names, for the web page). An address ending in `.m3u8` counts as a TV stream, one without a known extension as MP3 radio.
A station or channel takes the logo its playlist names (`tvg-logo`).
Formats, entries and limits: [playlists](../../docs/playlists.md).

Every setting can be given on the command line as `--MediaServer:<name>=<value>`, which wins over `appsettings.json`.
Quote an argument that holds spaces.

```
Upnp.App.MediaServer "--MediaServer:Folders:0=<media-folder>" "--MediaServer:Folders:1=<media-folder>"
    "--MediaServer:Interfaces:0=<adapter>" "--MediaServer:FriendlyName=<name>" --MediaServer:Port=8290
    --MediaServer:WebPage=true --MediaServer:WebPort=8080 "--MediaServer:FFmpegPath=<ffmpeg>"
    "--MediaServer:StateDirectory=<state-folder>"
    --MediaServer:RescanInterval=00:30:00 --Logging:LogLevel:Default=Debug
```

(One line in the shell; it is wrapped here only.) `Folders` and `Interfaces` are lists: count up from 0. Environment
variables work too, with `__` for `:`, for example `MediaServer__Port`; the command line wins over them. The only other
argument is `service <install|start|stop|uninstall>`, as the first one.

### Number of media folders

The server sets no limit on the number of folders. The system does:

- **Windows:** a command line holds 32767 characters, so a service takes only as many folders as fit;
  `service install` refuses a longer one. Further folders can be listed in `appsettings.json`,
  under indexes the command line does not use: of one index the command line wins.
- **Linux:** watching takes two inotify instances per folder. With the usual `fs.inotify.max_user_instances=128`
  about 60 folders are watched (measured: 121 instances with 100 folders); the server logs a warning for each of the
  rest and rescans them every 5 minutes. Raise the setting to watch more.
- **Windows setup:** it asks for up to 8 folders.

## Web page

Open `http://localhost:8290/` on the server itself, or `http://<server-address>:8290/` from another device in the
network; with `WebPort` set, use that port. The server logs the addresses at start. The address has to be an IP address, `localhost` or the computer's
name, alone or in the network's domain, `.local`, `.fritz` or `.fritz.box`: other host names are refused, so that web
pages of others cannot reach the server through your browser. A name in a domain of your own is added with
`MediaServer:AllowedNames=nas.example.org` (several separated by commas; a field in the launcher and the setup). Give
full names, without port, and only ones whose address you control. If another program holds the
port, the server logs a warning and tries again every few seconds; it is not on the network until the port is free.

The page lists the folders, searches the titles, plays or shows what the browser can, and downloads every file.
A long list comes in parts: *Show more*, or scrolling on past that button, loads the next one.
*About* shows the version. Inside a shared folder the first entry, *..* with an arrow, leads one folder up (back to the place the folder was left at), never above the
shared folder. Previews can be switched off on the page. With ffmpeg (below) a picture's preview is a small copy; without it, it is the
picture itself, so large photo folders load slowly. Video previews are taken by the browser, or by ffmpeg where it
cannot read the file; without either, and for music without a cover, an icon for the type is shown. A double click on the preview of a video or picture opens it in full screen, another one leaves it; on music or
internet radio it starts playing, and on what is already playing it stops. In full screen a click shows the controls of
a converted video; they go two seconds after the last action (**Settings**: 2 to 30 seconds, kept in this browser). The page turns with the phone as long as the phone's
rotation is on; in full screen Android may turn it even when rotation is locked, iPhone and iPad do not. Formats such
as AVI, MPEG-2, HEVC or WMV cannot be played in most browsers, and AC3 or DTS sound stays silent: the server converts
these with ffmpeg (below), else download them.

Music and videos of the listed folder or playlist play one after another, with previous, next and repeat (off, one,
all). Radio and TV come straight from their stations to the browser. Where the browser cannot play TV (HLS) by itself,
as Firefox on a computer, the page does it with [hls.js](https://github.com/video-dev/hls.js); the station then has to
allow other web pages to fetch it (CORS), which not every one does. A channel with several sound tracks offers them
above the picture there, not in full screen; browsers with HLS of their own (Chrome, Edge, Safari) do not. The same
goes for a channel's subtitles: where the page plays it, they are off until chosen beside the page's own controls;
Chrome and Edge offer none.
Stations and channels show the logo of their playlist, which the browser loads from the logo's host; *Previews* off
loads none. The bar in which music and radio play closes when a film or a TV stream starts.

The pictures of the listed folder can be run as a slideshow (*Slideshow* above the list or above an opened picture; *Settings* says how long each stays, 3 to 60 seconds). It ends
after the last one, or goes on with *Repeat: all*; the repeat button is there only while it runs. It takes the entries
listed so far, and a phone may dim its screen meanwhile. On phones and touch screens sound and video have the
page's own controls, with a volume slider among them, in place of the browser's; an iPhone and iPad keep the browser's,
as they take their volume only from their buttons.

### Users at once

With `MaxUsers` (a field in the launcher and the setup) only that many devices are served media and the calls of the
web page; a further one is told that the server is busy (503). A device is an address: it holds its place while it
takes something and for two minutes after, so a phone with two addresses counts twice. The server's own computer does
not count. Browsing and control by UPnP are not limited, and neither are the files of the web page itself. This is to
spare a small server, not to guard it: it asks for no login.

### Controls of the page

Where the page puts its own controls under a film in place of the browser's (chapter bar, subtitles, conversion, touch
screens), they offer what the browser's would, as far as the browser lets a page:

- **Speed** 0.5 to 2, for films; it stays after a jump. A converted film at a high speed may have to wait for the server.
- **Picture-in-picture**, which leaves full screen. The page's own subtitles do not show in the small window. Closing the
  film closes it.
- **Play on a device** (AirPlay, cast), only for a film the browser plays directly, and only while the browser finds a
  device: a device fetches the file by itself and cannot take a conversion made for this page.

Downloading stays in the window's top bar. An iPhone keeps the browser's controls for films it plays directly.

### Chapter bar

In full screen a film has a bar of places above the controls: its chapters when it has more than one, else a place
every five minutes; a film of up to five minutes without chapters has none. Each place shows a picture, and a press
jumps there. Arrows at both ends move the bar when not all places fit. Small screens (up to 40 rem wide or 32 rem high) show it with the button *Chapters*. It needs ffmpeg on the
server and, as subtitles do, gives the film the page's own controls; an iPhone, which can put no part of a page in full
screen, has none, and an iPad gets the page's own controls for such a film. It is off by default; **Settings** switches it on for this browser, from the next film on.

The pictures are made while the film plays, one at a time at idle priority, those around the current place first, and
none while the film waits for data. They are never saved: the server holds the last 300 in memory, also when saved
previews are on.

### Visualizer

A press on *Play* for music or radio opens a spectrum of 16 bands over the page, with cover and title below it and the
controls of the music bar: play, seek bar (no station has one), volume, previous, next, repeat, full screen. The music
bar is hidden meanwhile and comes back when the view is closed, which does not stop the music; its button
*Visualization* opens the view again. In full screen the buttons go after the set time. **Settings** chooses
*Spectrum 3D* (default), *Bars* or *Off*, per browser; switched on while something plays, it is there from the next
title on. It is computed in the browser; the server does nothing for it.

- Where the pictures keep coming under 18 a second, the field is drawn with 10 by 10 bars. The sound does not wait for
  the drawing.
- Where a radio station names its songs (ICY), the song stands beside the station's name. The server asks the
  station every 30 s while it plays and reads only up to the first title (usually 16 to 33 kB); apart from this it
  fetches no address of a playlist. TV channels whose stream sends no title show their name only; no programme guide
  (EPG) is used.
- A station must allow other pages to read its stream (CORS). One that does not plays in the music bar as before.
- Not on an iPhone or iPad, where sound that takes that way may stop when the screen locks, and not in a browser
  without Web Audio.
- It does not turn where reduced motion is asked for.

A film the page converts offers the subtitle tracks of text inside it (SRT, ASS, MP4 text), by the titles the file gives
them, as the sound tracks are. They are off until chosen; a line ends where the next begins. With subtitles on, a jump
always encodes the picture anew.

Subtitle files beside a film (SRT, VTT, ASS, SSA) are offered too: named like the film, with a language if you like,
after a dot or an underscore (`Film.srt`, `Film.de.srt`, `Film.eng.forced.ass`, `Film_Deutsch_forced.srt`). The
language is a code of two or three letters, or `Deutsch`, `German`, `English` or `Englisch`; after it may come
`forced`, `sdh` or `cc`. A file that is not UTF-8 is read as Western European. A video the
browser plays itself gets the page's own controls when it has subtitles, so that the page can draw them; where a page
cannot go full screen (iPhone) it keeps the browser's controls and has none. Picture subtitles (PGS, DVD) are not
shown.

Everyone in the network who reaches the server can use the page, as with UPnP itself. Only changing files needs a login.

## Saved previews

With `SavePreviews` (in the launcher and the setup, too) and ffmpeg, the server makes the video and photo previews of
the web page and keeps them in a folder `previews` of its own, beside `metadata.json`; the media folders stay as they
are. They are made when a folder is opened; a changed file gets a new one, and a scan removes those whose file has
gone. Music gets none: a `cover.jpg` or `folder.jpg` counts for all tracks of its folder, before a picture inside a
track.

The tray icon's *Create missing previews* (`POST api/previews`, with a login or from this computer) makes them for
everything listed at that moment, one file after the other with ffmpeg at idle priority. *Stop creating previews*
(`DELETE api/previews/run`) ends it, as deleting all previews and stopping the server do.

Where the folder cannot be written or the drive is full, the previews are shown without being kept. *About* on the web
page says what they take and, after a login, deletes them all; the tray icon of the installed service does the same and
opens that folder and the one of `metadata.json`. The installed Windows service keeps both in
`C:\ProgramData\SharpUPnP`, which every local user can read: the file holds the paths and tags of the media, the
pictures show them.

## Adding and deleting files

Both ways are off until switched on, share one user name and password, and reach nothing but the media folders.

```
Upnp.App.MediaServer "--MediaServer:Folders:0=<media-folder>" --MediaServer:WebUpload=true --MediaServer:Ftp=true
    "--MediaServer:User=<name>" "--MediaServer:Password=<password>"
```

A password on a command line can be read by other users of the machine while the program runs. To avoid that, set
`MediaServer__Password` in the environment, or use the launcher or `service install`, which store a hash only.

- **Web page:** *Log in*, open a folder below *Folders*, then *Upload files* or drop them on the page.
  Once logged in, each file and playlist there has a *Delete* button. An empty media folder is listed too; an empty
  folder inside one is not, so fill that by FTP. The page is served by HTTP, so the password and the files cross the network unencrypted.
- **FTP:** connect to the server (port 21 on Windows; on Linux and macOS 2121, which the client has to be given) with
  FileZilla, WinSCP or another client that knows FTP with TLS
  ("explicit"). The certificate is the server's own; its SHA-256 fingerprint is in the log at start. Folders can be made,
  and removed when empty. The Windows Explorer knows no TLS: it needs `FtpPlain`, which sends the password readable.
  Only passive mode is served, and only to the local network.

What holds for both: only media files and playlists are taken, nothing is overwritten, 100 MB stay free on the drive,
deleting is final (no recycle bin), and links, hidden files and names that start with a dot are out of reach. Five wrong
passwords block the address for five minutes. A change shows at once; the *Artists* and *Albums* views take a new file
in at the next scan.

A service needs the right to write in the media folders: on Windows it runs as `LocalService`. On Linux
`service install` lets the media folders through the sandbox (`ReadWritePaths`) when one of the two is switched on by
the command line; the folders' own permissions must allow the service's user to write too. FTP cannot rename, so
*New folder* in the Windows Explorer, which renames what it makes, does not work there.

## Conversion with ffmpeg

With [ffmpeg](https://ffmpeg.org/download.html) installed, the web page plays files the browser cannot: they are
converted to H.264 and AAC while they play, and nothing is stored. A picture that is H.264 already is only copied, a
larger one than 1080p is scaled down, and a file with several sound tracks lets you choose one.
ffmpeg is not part of SharpUPnP; it needs libx264, which the usual builds have (Debian, Raspberry Pi OS:
`sudo apt install ffmpeg`).

`Conversion` (in the launcher and the setup, too) says what a conversion spends; in the web page's settings each browser
can choose its own. Without ffmpeg the page and the launcher do not offer the choice, nor the launcher the saving of
preview pictures.

At its first start with ffmpeg the server tries the graphics unit's H.264 encoder: Quick Sync (`h264_qsv`) on Windows,
VA-API (`h264_vaapi`, `/dev/dri/renderD128`) on Linux. If it runs, `light` and `balanced` encode with it; `small` stays
with x264. The answer is kept in `encoder.txt` beside `metadata.json` and the computer is not asked again: delete the
file after changing the graphics hardware, its driver or ffmpeg, and once after running `service install` again on
Linux, which lets the unit use the graphics unit (group `render`). No dedicated graphics card is needed; NVENC and AMF
are not used.

Films are read with `-hwaccel auto`, except with `small`. `MediaServer:SoftwareDecoding=true` (a box in the launcher and
the setup) leaves that out, for a graphics unit whose decoder gives a broken picture; encoding is not changed.

| Value | x264 (without the hardware encoder) | Decoding | For |
|---|---|---|---|
| `light` (default) | `ultrafast`, CRF 23 | graphics unit where ffmpeg can (`-hwaccel auto`), else software | small computers such as an Intel N100; large streams |
| `balanced` | `superfast`, CRF 25 | as `light` | a little more load for mostly smaller streams |
| `small` | `veryfast`, CRF 23 | software | slow networks; the most load |

A conversion that gives nothing this way (the graphics unit can fail, above all in a service) is made again in software,
whatever the setting, so that it costs more processor time than the table says.

The server looks once at start: at `FFmpegPath` if set, else for `ffmpeg` (`ffmpeg.exe`) beside the program, then on
the `PATH`. It runs `ffmpeg -version` and logs the answer. A wrong `FFmpegPath` stops the start; without any ffmpeg the
page works as before. That check shows that the program calls itself ffmpeg, not where it comes from: the server runs
whatever it finds there, so only administrators should be able to write to these places.

At most two conversions run at a time, each using a good part of a small computer: a further viewer is told to try
later. Encoding HD video in real time is likely too much for a Raspberry Pi; sound alone and H.264 pictures are cheap.
A converted file has the page's own position bar. Where the picture is only copied, a jump starts at the key frame
before it, so the bar can be ahead of the picture by a few seconds. Stopping the server ends the conversions. A stream that is paused for long is dropped and started again on
playing.

## MediaInfoLib

The built-in readers know no duration or resolution for MKV, WebM, TS and several other containers.
[MediaInfoLib](https://mediaarea.net/en/MediaInfo) (BSD-2-Clause) fills them in. Every build and release of the server
holds it, inside the program file. It comes from [mediaarea.net](https://mediaarea.net/en/MediaInfo/Download); the
build checks its hash. A build made without it (see [Building from source](#building-from-source)) still uses a library put beside the program, or on Linux and macOS one installed in the system.

On Linux the bundled library needs `libpsl` (Debian, Ubuntu, Raspberry Pi OS: `sudo apt install libpsl5`). Without it
the distribution's `libmediainfo` is used if installed. The library beside the program gets no updates from the
distribution: to use the distribution's only, build without it.

The server logs at start whether it found the library. Adding, removing or updating it reads all files once again.
The library runs inside the server process: a file that crashes it takes the server down, so keep it up to date.
A service that restarts would meet the same file again: then remove the library, or the file.

## Firewall

Other devices need inbound UDP 1900 (discovery) and inbound TCP to the server's port; with FTP also to its port and to
the ports FTP picks for transfers, which a rule for the program covers. On Windows allow the program,
in a terminal started as administrator:

```
netsh advfirewall firewall add rule name="SharpUPnP Media Server" dir=in action=allow program="<install-dir>\Upnp.App.MediaServer.exe" profile=any remoteip=localsubnet
```

and remove the rule with `netsh advfirewall firewall delete rule name="SharpUPnP Media Server"`.

The rule, the setup's too, holds on every network, a public one included (Windows takes a new network for a public
one), but only for devices of the local subnet. On a network you do not trust, stop the server or remove the rule: the
web page and UPnP ask for no password.

The server has no authentication, as UPnP has none: run it only in a network you trust.

## Building from source

This needs the .NET 10 SDK; see [the project README](../../README.md#build).

```
dotnet run --project apps/Upnp.App.MediaServer -- "--MediaServer:Folders:0=<media-folder>"
dotnet publish apps/Upnp.App.MediaServer -p:BundleMediaInfo=false
./publish-release.ps1
```

The second line builds without MediaInfoLib, offline for example. `./publish-release.ps1` (PowerShell 7.4) builds the
release archives into `artifacts/release/<version>`, for Windows, Linux (x64 and ARM64, so a Raspberry Pi needs a
64-bit system) and macOS (without the player). `-Rid linux-arm64` builds one of them, `-NoMediaInfo` leaves the library
out.
