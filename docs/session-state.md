# Session state, 2026-12-26

Where the work stands, for picking it up in a new session. Open items are in [TODO.md](../TODO.md).

## Git

- Branch `master`, one commit per area. The user pushes and tags.
- Version 1.0.0 (`VERSION`). The tag `v1.0.0` starts the release build (`Push_Release.bat`); its release is a draft
  until it is published on GitHub. The pre-release `V0.9.0` is there too.

## Last tasks

README with features and screenshots, `docs/playlists.md`, installation instructions on every release, no AppImage of
the player any more, version 1.0.0.

## Checked

- 2026-12-26, Windows, version 1.0.0: library tests 637 (633 passed, 4 skipped, network tests left out), app tests 104.
- `release.yml` ran on GitHub for `V0.9.0` and attached the files.

## Not checked

- None of the released packages was installed or run.
- The rest is in [TODO.md](../TODO.md).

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
