# Playlists

The media server reads playlists in its media folders. Each shows as a folder, named like the file without its
extension, with its entries in their own order. UPnP players and the web page list them like that.

## Formats

| Extension | Format | What is read |
|---|---|---|
| `.m3u`, `.m3u8` | M3U, extended M3U | one entry per line; the title of `#EXTINF` |
| `.pls` | PLS | `File1=`, `File2=`, … in the order of their numbers, with `Title1=`, … |

Other `#` lines and M3U attributes (`tvg-logo`, `group-title` and the like) are ignored: no channel logos, groups or
programme guide. Other formats (ASX, WPL, XSPF, CUE) are not read.

A file is read as UTF-8, with or without a byte order mark; else as Latin-1. A file name that is not found that way is
also tried as the DOS (850) and Windows (1252) code pages would write it.

## Entries

| Entry | Example | Result |
|---|---|---|
| Path beside the playlist | `Albums\song.mp3`, `../Music/song.mp3` | listed if it is a shared file |
| Full path or `file:` address | `D:\Music\song.mp3` | listed if it is a shared file |
| `http` or `https` address | `https://example.org/radio` | passed on as it is |
| Network share, other addresses | `\\nas\music\song.mp3`, `rtsp://…` | left out |

Paths may use `/` or `\`. On Windows upper and lower case do not matter. A playlist reaches only what the server shares:
a file outside the media folders is left out, and the log says how many entries of a playlist name nothing that is shared.

A shared file keeps its own title and tags. An address takes the title from the playlist, or shows its host name.

The server never fetches an address; the player or browser does. What it is follows from the address:

- ending in `.m3u8`: a TV stream (HLS);
- ending in a known extension (`.mp3`, `.mp4`, `.jpg`, …): that kind of file;
- anything else: internet radio in MP3.

```
#EXTM3U
#EXTINF:-1,Some Radio
https://example.org/stream
#EXTINF:-1,Some TV
https://example.org/live/master.m3u8
#EXTINF:215,A song of the media folder
Albums\song.mp3
```

```
[playlist]
File1=https://example.org/stream
Title1=Some Radio
NumberOfEntries=1
```

## Limits

- At most 4 MiB and 10,000 entries per playlist.
- An HLS manifest (a file with `#EXT-X-` lines) is one stream, not a playlist, and is not shown.
- A playlist without a usable entry is not shown, nor a folder that holds only such.

## Playing

- **Web page:** radio and TV come from their stations to the browser. Where the browser cannot play HLS itself, the
  page uses hls.js; the station has to allow other web pages to fetch it (CORS).
- **Media player:** plays entries through the library or as sent by a controller; HLS goes through a relay inside the
  player.
- **Other UPnP devices:** not tried with playlists.

Playlists can be uploaded and deleted like media files ([adding and deleting files](../apps/Upnp.App.MediaServer/README.md#adding-and-deleting-files));
their entries cannot be deleted one by one.
