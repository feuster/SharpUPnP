# Session state, 2027-01-02

Where the work stands, for picking it up in a new session. Open items are in [TODO.md](../TODO.md).

## Git

- Branch `master`, one commit per area. The user pushes and tags.
- Version 1.2.0 (`VERSION`). The user pushes and tags.

## Saved previews (2026-12-31)

The web page's video and photo previews can be kept in `previews` beside `metadata.json` (`SavePreviews`, off by
default); the user wants the media folders unchanged, so an earlier version with a folder in each library was dropped
before it was committed. Music gets none, and the folder cover now counts before an embedded picture. The installed
Windows service moves `metadata.json` to `C:\ProgramData\SharpUPnP`.

Checked: all tests without the network ones; a test server from the scratch folder with generated videos in
Playwright's three browsers at 360 px (saved, shown, deleted after login, media folder unchanged, previews appear when
`api/previews` never answers); deletion from this computer and refusal of a foreign origin; the setup builds with the
new actions in order. Not checked: see [TODO.md](../TODO.md).

Measured on the user's drive before: 25,891 videos at about 10 KB and 1,784 photos at about 23 KB, some 300 MB in all.

## Missing previews (2027-01-01)

The tray icon creates the previews that are missing (`POST api/previews`) and stops that again
(`DELETE api/previews/run`); the server does the work, and one of the two menu entries is shown. Under 5 % free space on
the drive of the data folder it asks first. Checked: all tests without the network ones. Not checked: the menu and the
dialog on screen, and a run of the installed service, which needs the new build.

## Station titles and last open points (2027-01-02)

ICY titles in player and page; no re-sync for long radio (measured: lead of 30 s stays flat over 25 minutes, no lost
sound); full screen field above the controls; a stream without a description counts as sound by its type; doubled HLS
subtitles listed once; ffmpeg's message logged on the software fallback. The user asked for the computer to be shut down
afterwards. Open questions are in [TODO.md](../TODO.md#station-titles-and-sync).

## Visualizer fixes and user limit (2027-01-02)

The columns of Spectrum 3D are closed, the player draws on the render thread, both fall back to 10 by 10 bars, the
page's view has the music bar's controls and opens on *Play*, and `MaxUsers` limits the devices served. Checked: all
tests without the network ones; the view in Chrome and Firefox at 1280 and 360 px with a server limited to one user
(own computer exempt, so the refusal itself is covered by tests only); the setup compiled in the scratch folder, its
actions in order. Not checked: see [TODO.md](../TODO.md).

Later that day: radio in the player stuttered and the visualizer froze, because LibVLC dropped what a station sends
ahead; fixed with `:clock-synchro=0`, measured with ROCK ANTENNE in test and app. The 3D field is centred now.

## Visualizer and chapter bar arrows (2027-01-01)

Own renderer after Kodi's spectrum visualizer (VLC's `glspectrum` did not load in a console trial).
Same levels and drawing in `Spectrum.cs`/`Visualizer.cs` and `app.js`. Checked: app tests; the page over the LAN address
in Chrome and Firefox with files and two local stations (with and without CORS), at 360 px in French; the player on
screen in window and full screen; the arrows in Chrome, Firefox and WebKit and in the player. Playwright's WebKit on
Windows has no Web Audio, and its Chromium builds do not play an endless stream: use `channel: 'chrome'` for stations.
Not checked: see [TODO.md](../TODO.md).

## Chapter bar (2027-01-01)

Web page and player show a bar of places in full screen (chapters, else every five minutes) with pictures that are only
held in memory; switched in the settings, off by default. Chapters come from ffmpeg (server) and LibVLC (player);
MediaInfo was tried and dropped, it lost chapters of MP4. Checked: all tests; the page in Playwright's three browsers
(WebKit with MP4, it loads no WebM on Windows, and no converted stream); the player on screen in full screen on a large
display. A two hour 1080p HEVC film on the development machine: about 0.3 s for each of the player's 24 pictures while
the film kept time; the page had all 24 after some 3 s. Not checked: see
[TODO.md](../TODO.md).

## Extras of the page's controls (2027-01-01)

Speed, picture-in-picture and play on a device in the page's own video controls. Checked over the LAN address (plain
HTTP, no secure context) in Playwright's three browsers, picture-in-picture also with a Chromium window: WebKit on Windows
has no picture-in-picture and no cast; no cast device was there, so that button was never shown. Not checked: Safari,
Edge, a real phone, TV channels.

## Last tasks

`Conversion` = `light` (default), `balanced` or `small`, for the server, launcher, setup and, per browser, the web page.
After that: glass variants of all five themes (`<id>-glass`).
Then: `presentationURL` for the web page; the user chose a second `Basic:1` entry for the double-click (`UpnpDeviceHostOptions.WebPageEntry`).
Then: SSDP `max-age` 300 s; byebye also on SIGHUP (closed console window).
Then: the web page also answers to the computer's names (`RequestGuard.OwnNames`).
2026-12-29: the music bar closes when a film or TV stream starts; logos of stations and channels from `tvg-logo`
([playlists](playlists.md)). Offered, not answered: copies of the user's radio lists with logos (the lists have none;
never change files in the media folders).
Then: software fallback for conversions that give nothing (HEVC in the service); package metadata and upload in CI;
radio list copies with logos in `artifacts/playlists` (`add-logos.py` beside them makes them again).
Then: upload on the web page offered only when logged in; About shows processor, memory, size of the JSON files and
free drive space. Checked with mocked server answers only (the installed service was running): not the values during a
conversion, nor the longer languages in the About window. The user confirmed its colours.
2026-12-30: subtitles of TV channels can be chosen on the web page (ZDFinfo; the user confirmed it in Firefox);
subtitle files with underscores or a language in words are found (checked against `Blade Runner 2049` in `C:\Media`,
with the server's answers completed in the test: the installed service still has the old state). WebKit did not play the
channel, so it is untried there.
2026-12-31: video previews on the web page. In WebKit each MKV waited 15 s before the server was asked; now once per
format. `info()` and server previews have a time limit and a second try, a failed picture is asked for again. Tested
with the changed `app.js` put into the page of the server at `192.168.0.10` (Playwright WebKit, Firefox, Chromium; with
one preview request failing and one never answered). The server itself still has the old page.

Waiting for the user: publishing the packages; copying the lists into the media folder; rebuilding and installing.

Open questions to the user:

- Which phone and browser shows the fault? The cause on it is assumed, not seen.
- Does playback still fail after the new build? It was never reproduced; then: which film, what the page shows.
- The user saw the fault begin with the changes to the processor load of conversions; no link was found (server
  previews took 0.3 s for the films tried, and the waiting code is older). Still the case after the new build?

## Checked

- 2026-12-28, Windows: library and app tests without failures (4 tests skipped).
- The server's ffmpeg call with a seek; software fallback of `-hwaccel auto` for H.264 Hi10P.
- The setup builds, and its actions are in the right order.
- Test server beside the service (mutex name changed for the build only): glass themes in Chromium, Firefox and WebKit
  at 360 and 1100 px; a converted film with a jump in each mode (Edge); the controller window in two glass themes.

- 2026-12-29: library and app tests without failures; music bar and logos in Playwright's three browsers against a
  mocked server, the 35 logos of the user's TV list from their real hosts.

## Not checked

- 2026-12-29: logos in the player; nothing of that day with an installed build.
- An Intel N100, a computer without a graphics unit, `-hwaccel auto` in a service.
- The software fallback with an installed service; the CI step that keeps the packages (runs after the next push).
- Glass themes in the player and the launcher.
- Installing the setup; its new list and the launcher's on screen.

## Test helpers (not in git)

`artifacts/test/cov.py` and `cov.settings.xml` (coverage), `artifacts/test/review-findings.md`, and Playwright runs in
`artifacts/test/e2e` (first argument `$(npm root -g)`, second the address of the web page):

- `web.js <root> <url> C:/ai/SharpUPnP C:/ai/SharpUPnP/artifacts/test/e2e`: media folder `share`, `WebUpload=true`,
  user `me`, password `testpass1`.
- `subtitles.js <root> <url> <folder for screenshots>`: media folder `sc-share` (the script opens the folder by the
  name `share`, so copy or rename it to that first).
- `upload-empty.js <root> <url> "upload me.mp3"`: an empty media folder named `newshare`, upload settings as above.

 A second media server does not start while the service runs: build one with the
mutex name in `SingleInstance.cs` changed for the build only.
