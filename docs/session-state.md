# Session state, 2026-12-26

Where the work stands, for picking it up in a new session. Open items are in [TODO.md](../TODO.md).

## Git

- Branch `master`: the work below is committed, one commit per area, on top of `6277621`. The user pushes.
- Version 0.9.0. Setup with these changes: `artifacts/release/0.9.0/SharpUPnP-0.9.0-6277621-dirty-win-x64.msi`, not
  installed yet (built before the commits; build again for a clean version).

After that, committed too: the Windows setup in five languages, its language as the default of the programs and the
web page, and the translation rules in `CLAUDE.md`. Build the setup again to install it; an upgrade over an
installation in another language is not tried.

## Last task: finish open TODO items, review all code, extend the CI

Review: `src/` and `apps/` read over this and the previous session; no security defect found.

Fixed or added:

- Empty media folders are listed (web page and UPnP), so a first file can be uploaded.
- PNG tags are read from the header only (large PNG files were slow).
- Subtitle files beside a video (`name[.lang].srt|vtt|ass|ssa`) are offered on the web page; files that are not UTF-8
  are read as Windows-1252 without losing lines.
- Volume sliders of player and controller have a visible label.
- Launcher *Stop* ends its server cleanly (`MediaServer:StopWithInput`).
- Controller: plays the next file, searches titles.
- Controller, launcher and tray are translated (de, fr, es, it); language selection in their settings.
- `.github/workflows/release.yml`: builds all six targets on a tag `v<VERSION>` or by hand, and drafts a release
  that requires the Windows x64 setup and the Linux x64 archive.

## Checked

- Windows: library tests 637 (4 skipped), app tests 100, no failures. Win-x64 setup builds.
- Web page: Chromium, Firefox and WebKit, five languages; subtitle files, also the fall back to conversion when
  such a video fails. Upload into an empty folder: Chromium only.
- WSL Ubuntu: `publish-release.ps1 -Rid linux-x64` and both test solutions (before the last fixes).
- On screen: controller (fr) and the upper part of the launcher (de).

## Not checked

- The release workflow has never run on GitHub (actionlint and the shell steps of the draft job only).
- Auto-next and search of the controller against real devices (tested with fakes).
- The launcher's *Stop* button by hand; its lower part with the long FTP checkbox text in other languages.
- Installing the new setup; the volume label of the mini player on screen.

## Waiting for the user

- Push, then install the new setup.
- A tag or a manual run for the first release build on GitHub.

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
