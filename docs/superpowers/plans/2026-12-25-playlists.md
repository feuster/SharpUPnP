# Playlists, repeat, next/previous (design and plan)

Asked for: M3U-style playlists from the media folders (music, internet radio, TV), in the player and on the web
page; repeat off / one / all; next and previous track. Tried with a radio list and a list of German TV channels.

## Approaches

- **Server reads the playlist and shows it as a folder (chosen):** every control point, TV and the web page get it.
- **Player reads the playlist file:** other devices cannot use it, and the player would resolve foreign paths.

## 1. Server (`Upnp.Server`)

- `.m3u`, `.m3u8`, `.pls` become an `object.container.playlistContainer` in their folder, entries in file order.
- A local entry is only looked up among the scanned files (case-insensitive on Windows); no path from a playlist is
  ever opened or probed. Missing entries are left out and logged.
- `http`/`https` entries are published as they are, without network access while scanning: `.m3u8` as
  `videoItem.videoBroadcast` (HLS type), a known extension by that type, anything else as
  `audioItem.audioBroadcast` with `audio/mpeg` (a guess).
- Titles from `#EXTINF` (after the first comma outside quotes) or `TitleN`; BOM and non-UTF-8 files handled; size
  and entry count capped; a local file with `#EXT-X-` tags is an HLS manifest and skipped.
- The playlist file takes part in change detection. A folder holding only a remote playlist is published.

## 2. Queue (`Upnp.Client`)

- Starting a file in the player queues the audio and video files of the shown list (folder or playlist).
- Repeat: off, one, all. One repeats only at the natural end; next/previous still move on.
- Next/Previous also answer UPnP controllers. A controller's own URI replaces the queue and plays once.
- Between tracks no `STOPPED` is sent. A track that fails stops with a message; a broadcast that ends never
  advances. Stop and a new URI cancel an advance; a failed advance must not end the command worker.

## 3. TV in the player

- LibVLC gets neither the HLS address nor the manifest directly: it would resolve nested addresses itself.
- A relay on 127.0.0.1 (random port, unguessable path) fetches with the player's `http`/`https` client, rewrites every
  address in the manifests and serves only addresses it found there.
- **Spike first** (Das Erste, ZDF, a DELUXE channel). If it fails, stop and revisit; the rule is not loosened.

## 4. Web page

- Queue with next, previous and repeat for music and radio; `media-src` of the content security policy also allows
  `http:` and `https:`.
- TV: the browser's own HLS where `canPlayType` says so; other browsers say that they cannot play it. Converting with
  ffmpeg was planned and left out: current Chrome plays the streams itself, and ffmpeg would have to open remote
  manifests. Channel logos are not shown.

## Not included

Shuffle, editing playlists, programme guide, pages that are not streams (the YouTube entry in the TV list).

## Steps and checks

1. Server: tests for order, duplicates, path outside the roots, remote-only folder, edited playlist, quoted commas.
2. Queue: tests for advance without `STOPPED`, repeat modes, ends, failed next track, stop during advance, controller
   URI, dropped radio stream. Player buttons, keys, mini player.
3. TV relay: spike, then tests for rewriting (including `file:` addresses).
4. Web page: browser check with both example lists.

Then ARCHITECTURE.md 6.2 and 7.1, READMEs, TODO.md. No commit.
