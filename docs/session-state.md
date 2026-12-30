# Session state, 2026-12-30

Where the work stands, for picking it up in a new session. Open items are in [TODO.md](../TODO.md).

## Git

- Branch `master`, one commit per area. The user pushes and tags.
- Version 1.1.0 (`VERSION`). The user pushes and tags.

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
Waiting for the user: publishing the packages; copying the lists into the media folder; rebuilding and installing.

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
