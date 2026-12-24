# SharpUPnP media server

A MediaServer:1 that publishes folders of audio, video and images.

```
Upnp.App.MediaServer --MediaServer:Folders:0=C:\Media
```

Settings (`appsettings.json`, section `MediaServer`, or the command line):

| Setting | Meaning |
|---|---|
| `Folders` | The media folders. Required. |
| `Interfaces` | Network adapters to serve on, e.g. `LAN 1 (00:11:22:33:44:55)`; empty for all. The MAC address selects the adapter. The server logs the names at start. |
| `FriendlyName` | Name shown by control points. |
| `Port` | HTTP port; 0 picks a free one on every address. Set a fixed one for firewall rules. |
| `StateDirectory` | Where the device ID and the tag cache (`metadata.json`) are kept. |
| `RescanInterval` | `hh:mm:ss` between full rescans, default `01:00:00`; `00:00:00` for never. |

Changes are noticed at once by watching the folders (inotify on Linux). The rescan catches what watching misses:
changes another computer makes on a network share, above all. Switch it off only for local disks that are always
mounted. A folder that cannot be watched is rescanned every 5 minutes regardless. A file that
cannot be read, a locked one for example, is tried again after 5 minutes, then at doubling intervals.

The tag cache holds file paths and tags. It only saves time at the next start and may be deleted. Delete it too
if a tag editor kept both the size and the time of a file, so that the old tags stay.

The extension decides what is published; the type announced follows the file's first bytes where they are clear, so
a FLAC file named `.mp3` is served as FLAC. Published: audio (MP3, FLAC, M4A, AAC, OGG, Opus, WAV, AIFF, WMA, APE, WavPack, DSD, AC3, DTS and more),
video (MP4, MKV, WebM, AVI, DivX, MOV, MPEG, TS, M2TS, VOB, WMV, FLV, 3GP, OGV) and images (JPEG, PNG, GIF, BMP,
WebP, TIFF, HEIC, AVIF). The server does not convert: the player has to support the format itself. Subtitle files,
playlists and disc images are not published. Links and hidden or system files are not published.

## Windows service

```
dotnet publish apps/Upnp.App.MediaServer -c Release -r win-x64 --self-contained -o C:\SharpUPnP
sc.exe create SharpUPnPMediaServer binPath= "C:\SharpUPnP\Upnp.App.MediaServer.exe" start= auto
sc.exe start SharpUPnPMediaServer
```

A service account may not see your own folders, and never sees mapped drives: use paths it can read, or UNC paths
with an account that has access. A missing folder is logged and picked up once it appears.

## systemd

Publish for `linux-x64` or `linux-arm64` to `/opt/sharpupnp`, adjust the folder in `upnp-mediaserver.service`, then:

```
sudo cp upnp-mediaserver.service /etc/systemd/system/
sudo systemctl enable --now upnp-mediaserver
```

## Firewall

Other devices need inbound UDP 1900 (discovery) and inbound TCP to the server's port. On Windows allow the program:

```
netsh advfirewall firewall add rule name="SharpUPnP Media Server" dir=in action=allow program="C:\SharpUPnP\Upnp.App.MediaServer.exe" profile=private
```

The server has no authentication, as UPnP has none: run it only in a network you trust.
