# CLAUDE.md

Behavioral guidelines to reduce common LLM coding mistakes. Merge with project-specific instructions as needed.

**Tradeoff:** These guidelines bias toward caution over speed. For trivial tasks, use judgment.

## 1. Think Before Coding

**Don't assume. Don't hide confusion. Surface tradeoffs.**

Before implementing:
- State your assumptions explicitly. If uncertain, ask.
- If multiple interpretations exist, present them - don't pick silently.
- If a simpler approach exists, say so. Push back when warranted.
- If something is unclear, stop. Name what's confusing. Ask.

## 2. Simplicity First

**Minimum code that solves the problem. Nothing speculative.**

- No features beyond what was asked.
- No abstractions for single-use code.
- No "flexibility" or "configurability" that wasn't requested.
- No error handling for impossible scenarios.
- If you write 200 lines and it could be 50, rewrite it.

Ask yourself: "Would a senior engineer say this is overcomplicated?" If yes, simplify.

## 3. Surgical Changes

**Touch only what you must. Clean up only your own mess.**

When editing existing code:
- Don't "improve" adjacent code, comments, or formatting.
- Don't refactor things that aren't broken.
- Match existing style, even if you'd do it differently.
- If you notice unrelated dead code, mention it - don't delete it.

When your changes create orphans:
- Remove imports/variables/functions that YOUR changes made unused.
- Don't remove pre-existing dead code unless asked.

The test: Every changed line should trace directly to the user's request.

## 4. Goal-Driven Execution

**Define success criteria. Loop until verified.**

Transform tasks into verifiable goals:
- "Add validation" → "Write tests for invalid inputs, then make them pass"
- "Fix the bug" → "Write a test that reproduces it, then make it pass"
- "Refactor X" → "Ensure tests pass before and after"

For multi-step tasks, state a brief plan:
```
1. [Step] → verify: [check]
2. [Step] → verify: [check]
3. [Step] → verify: [check]
```

Strong success criteria let you loop independently. Weak criteria ("make it work") require constant clarification.

---

**These guidelines are working if:** fewer unnecessary changes in diffs, fewer rewrites due to overcomplication, and clarifying questions come before implementation rather than after mistakes.

---

## Project rules

- Chat with the user in **German**. The project language (code, comments, docs, commits) is **English**.
- Keep [TODO.md](TODO.md) up to date.
- Documents and artifacts are stored as local files in the project; do not publish them online.
- Design: [ARCHITECTURE.md](ARCHITECTURE.md). Delivery order: [ROADMAP.md](ROADMAP.md).
- General UPnP functionality belongs in the library modules (`src/`); only application and UI go into `apps/`.
- Commit and push only when asked.

## Working on the code

- Apps and tests consume the libraries as NuGet packages: after a change in `src/` run `bash build-packages.sh` (or
  `./build-packages.ps1`) before building or testing.
- Tests: `dotnet test --solution Upnp.Libraries.slnx --filter-not-trait "Category=Network"` and
  `dotnet test --solution Upnp.Apps.slnx`. Warnings are errors.
- MediaInfo and ffmpeg tests are skipped where the library or program is missing.
- A running app locks its `bin` folder; leave the user's processes alone and build elsewhere with `-o <folder>`.
- `FolderScanner` lists the files first and reads their tags afterwards, the folder last browsed first; what is shown
  meanwhile is always a new copy of the tree, never the scanner's own collections.
- An installed service shows nothing itself (session 0): its tray icon is the launcher with `--tray`.
- After a change to `installer/sharpupnp.wxs` check the order of its actions in the built `.msi`; whether it installs
  only the user can tell.
- `Directory.Build.targets` adds the commit to the version (`-dirty` with uncommitted changes); the version itself is in
  `VERSION`.
- `publish-release.ps1` also runs on GitHub (`release.yml`), on Windows and on Linux: keep it free of what only one
  machine has.
- The license page of the setup is made from the staged release (`installer/make-license-rtf.ps1`): a new component
  needs its text in `licenses/components` and a row in `THIRD-PARTY-NOTICES.md`, nothing in the setup.
- A scan must stay cheap per file: the user's drive holds over 80,000 files on a slow disk. Do not let a reader seek
  through whole files (ARCHITECTURE.md), and do not hold anything back until the scan ends.
- The web page (`apps/Upnp.App.MediaServer/web`) is embedded in the program: rebuild and restart to see a change.
- A new **or changed** text the user reads is translated into every language in the same change, without being asked.
  In a window or on the web page it is written in English (`{l:Tr '…'}`, `L.T`, `tr('…')`) with a line in every file of
  `apps/Shared/lang` (the English text is the key: a changed one needs its key changed). In the setup it is a string of
  `installer/lang/*.wxl`, never a literal in `sharpupnp.wxs`.
- A new language is always added to all parts, web page, windows and setup: `L.All` (`apps/Shared/Languages.cs`),
  `apps/Shared/lang/<id>.json` and `installer/lang/<id>-<COUNTRY>.wxl` with its language number. The web page and
  `build-msi.ps1` take it from there (each `.wxl` also names it as `LanguageId`); `LanguageTests` checks that nothing is missing.
- One media server per computer (`SingleInstance`): a second test server does not start while one runs, the installed
  service included. Stop only your own; for the user's service ask.
- A conversion must give something for every film: what hardware decoding or copying leaves empty is started again in
  software (`Conversions`). A new ffmpeg option that can fail goes under `plain` in `FFmpegConverter.Arguments`.
- The installed service runs as LocalService: what ffmpeg does in your session does not show what it does there. To
  compare, ask the running server's `api/stream` (reading only).
- `publish-release.ps1` keeps only the archives and setups of its last run: old releases go at the start, each target's
  staged folder and publish output right after it. To compile the setup alone, stage a target again first.
- `ci.yml` only keeps the packages with the run; `release.yml` publishes them to GitHub Packages on a tag.
- The server passes on the addresses a playlist names and fetches none, neither stream nor logo, with one exception:
  `api/song` reads one ICY block of the station of a library entry (an ID, never an address from the request).
  A logo counts only as
  `http` or `https`; title pictures from ICY are not read (no station of the user's lists sends one).
- A cover from tags follows one rule in two places (`MediaMetadata.Picture`, `LocalMedia.Cover` of the player): pixel
  pictures only, 10 MiB at most.
- The chapter bar's places follow one rule in two places (`marks` in `app.js`, `ChapterMarks.From` in the player):
  change both. Its pictures are never saved; in the page scroll events of the bar do not bubble, and Playwright's
  Firefox ignores the viewport in full screen (try small screens in Chromium and WebKit).
- The visualizer follows one rule in two places (`Spectrum.cs`/`Visualizer.cs` and `app.js`): change both. In the page
  only `wired` may be connected to Web Audio, never `plain`. Playwright's WebKit has no Web Audio here and its Chromium
  does not play an endless stream: try stations with `channel: 'chrome'`.
- A live station (no length) is played with `:clock-synchro=0`, its copy for the analysis too: radio servers send
  half a minute at once, which LibVLC drops as late. To measure sound trouble read `Media.Statistics.LostAudioBuffers`.
- ICY titles: in the player `IcyStream` takes the blocks out inside `HttpInput`, before anything reads the bytes; on
  the page `followSongs` asks `api/song` (`StationSongs`). Both read the title with `IcyMetadata` of `Upnp.Core`.
- The sound comes before the visualizer: nothing it does may be waited for by playback. Which side of a column shows
  depends on where the camera stands, not on the sign of the turn. The page's view borrows the music bar's `.controls`
  (`placeControls`); a dialog's `close` event comes late, so it checks whether the view is open again.
- `MaxUsers` (`UserLimit`) counts only `media/` and the page's `api/` of other computers, never descriptions, SOAP or
  events, and not `api/status` or `api/song`, which an open page asks by itself:
  televisions and routers ask on their own. It is spread like the other server settings, setup included.
- The setup can be compiled without `publish-release.ps1` (which empties `artifacts/release`): publish the apps into a
  scratch folder, copy the licences as that script does, and call `installer/build-msi.ps1`.
- The page's own video controls replace the browser's: what those offer for a film has to be added to `extras` in
  `app.js`. A new `src` resets `playbackRate` to `defaultPlaybackRate`: set both.
- A page test that mocks the server must send the Content-Security-Policy of `UpnpWebServer`, or it proves nothing about
  what the policy blocks.
- `api/info` and server-made previews have a time limit and a second try: what never answers must not hold up the queue
  of previews. `api/browse` and the rest have none.
- A browser may say nothing about a format (WebKit with MKV): wait for it once per format, not for every file.
- Upload and delete controls of the web page show only after a login.
- `usage.json` (`WebPages`, the About window) is open to everyone who reaches the page: put nothing there that needs a
  login. It counts ffmpeg through `FFmpegConverter.RunningProcesses`, so start ffmpeg only through `FFmpegConverter`.
- The web page is served below `<device>/web/`; `/` only redirects there, and `api/...` is below it too.
- Its Content-Security-Policy (`UpnpWebServer.PageAsync`) allows no inline scripts or styles and no scripts from
  elsewhere.
- `web/hls.min.js` is hls.js, unmodified, the full build (the light one has no separate audio tracks). On an update
  change the version in `THIRD-PARTY-NOTICES.md` and `licenses/components/hls.js.txt` too.
- Try the page in Firefox as well as in a Chromium browser: Firefox does not pass clicks on a video's controls to the
  page, and Chrome plays HLS itself, so hls.js does not run there.
- Playwright's Chromium, Firefox and WebKit are installed (`playwright-core` of the global `@playwright/cli`): try a
  change to the page in all three, also at 360 px and in the longer languages.
- That `playwright-core` may not match the installed browsers: install the matching version in the scratchpad
  (1.66.1 on 2027-01-01). Headless WebKit and Firefox draw no `backdrop-filter`: check blur in Chromium.
- A folder tile's round corners are points of its `clip-path`: a phone showed coloured corners with `border-radius`.
- The look of the web page (`web/app.css`) and of the windows (`apps/Shared/Theme.axaml`) is one: change both
  together, and `docs/style-guide.md` with them.
- Theme colours are only in `apps/Shared/Themes.cs` (the page's `themes.css` is made from it). A brush that Fluent
  draws in the accent is named in `ThemeWindows.cs`: a theme of our own does not get it by itself.
- The web page draws subtitles itself (`.caption`) from all lines of the track and its own clock, only the newest one.
  Do not leave them to the browser, and do not rely on `activeCues` or `cuechange`: Firefox keeps old lines there.
  The same holds for TV channels: hls.js only loads the chosen track (`subtitleDisplay = false`), the page draws it.
- hls.js runs only where the browser cannot play HLS (Firefox): try TV there, in Chrome and Edge it is never reached.
- A list in Avalonia that gets new entries writes a selection of its own back: tell it only of real changes.
- The player never lets LibVLC open an address itself: files and radio go through `HttpInput`, HLS through
  `HlsRelay`. Keep it that way (ARCHITECTURE.md 6.2).
- A conversion takes the viewer's one place (`Conversions`): what is read beside the film, such as subtitles, must not
  go through it.
- The renderer's services answer before a slow command has ended: in tests give a short limit only where a command is
  held back on purpose.
- The server writes nothing into the media folders on its own: saved previews (`PreviewStore`) lie beside
  `metadata.json`, for the installed Windows service in `C:\ProgramData\SharpUPnP`, which every local user can read, so
  no key and no password go there. The device ID and the FTP key stay in the state folder.
- Work of ffmpeg in the background runs at idle priority and takes none of the turns viewers wait for (`background` of
  `ProbeAsync` and the thumbnail methods). The tray asks `api/previews` every 10 s: answer nothing there that has to
  look at every file.
- The hardware encoder is tried once (`FFmpegConverter.UseHardwareAsync`) and the answer kept in `encoder.txt` of the
  data folder: the user does not want it tried at every start. The development machine has no Quick Sync.
- What needs ffmpeg is not offered without it: web page (`converts` in `api/previews`) and launcher (`FindsFFmpeg`).
  The setup shows it only where `FFMPEG` is set: it cannot search the PATH.
- `upnp-mediaserver.service` names the group `render` only as a comment: a unit with a missing group does not start.
  `ServiceCommand.Unit` switches it on.
- `SoftwareDecoding` (no `-hwaccel auto`) is named in the negative on purpose: an unticked box of the setup is an empty
  property, which the server takes as its default. Keep a default-off name for every new box there.
- A new server setting goes through the same places as `ConversionMode` (below), the web page only if it needs it;
  `SavePreviews` also shows in `api/previews`.
- What changes files (web upload, FTP) goes through `FileStore`; try writes and deletes in scratch folders only,
  never in the user's media folders.
- A server setting for changing files is spread over `Program.cs`, `appsettings.json`, the launcher
  (`ServerSettings`, `InstalledService.Window`, `MainWindow`) and the setup (`sharpupnp.wxs`): change them together.
  A password is stored and shown as a hash only, and never reaches a shortcut or the installer's log.
- Minimal target hardware is an Intel N100 class computer: assume no dedicated graphics card and do not tune to the
  development machine.
- The conversion mode (`ConversionMode`) is spread over `FFmpegConverter`, `Program.cs`, `appsettings.json`, the web
  page (`index.html`, `app.js`), the launcher (`ServerSettings`, `InstalledService.Window`, `MainWindow`) and the setup
  (`sharpupnp.wxs`): change them together. `light` is the default.
- A release: set `VERSION`, run all tests, commit; the tag `v<VERSION>` makes `release.yml` build and attach the files
  (pushing the tag is the user's step).
- `installer/InstallInstructions.txt` goes onto every release: change it when an installation changes.
- Commits are `type(scope): subject`, one per area.

## Agents

Snapshot of 2026-12-23; availability depends on the installed plugins.

**Most relevant here:** `scout` (search, logs), `advisor` (architecture, security, stuck debugging),
`ecc:csharp-reviewer`, `ecc:security-reviewer`, `ecc:architect`, `ecc:tdd-guide`, `ecc:silent-failure-hunter`,
`ecc:a11y-architect`, `ecc:network-troubleshooter`, `ecc:doc-updater`.

**All others**

- General: `claude`, `claude-code-guide`, `Explore`, `general-purpose`, `Plan`, `statusline-setup`, `web-fetch`.
- `egm:` `egm-bootstrap-orchestrator`, `egm-codebase-details`, `egm-comprehension`, `egm-design`,
  `egm-implementation-readiness`, `egm-inventive-catalyst`, `egm-structural`, `egm-style`, `egm-synthesizer`, `egm-zoom-out`.
- `ecc:` review: `code-reviewer`, `code-simplifier`, `comment-analyzer`, `commit-reviewer`, `cpp-reviewer`,
  `database-reviewer`, `django-reviewer`, `fastapi-reviewer`, `flutter-reviewer`, `fsharp-reviewer`, `gdscript-reviewer`,
  `go-reviewer`, `healthcare-reviewer`, `java-reviewer`, `kotlin-reviewer`, `mle-reviewer`, `network-config-reviewer`,
  `php-reviewer`, `pr-test-analyzer`, `python-reviewer`, `rag-pipeline-reviewer`, `react-reviewer`, `ruby-reviewer`,
  `rust-reviewer`, `swift-reviewer`, `type-design-analyzer`, `typescript-reviewer`, `vue-reviewer`, `bengali-reviewer`.
- `ecc:` build fixers: `build-error-resolver`, `cpp-build-resolver`, `dart-build-resolver`, `django-build-resolver`,
  `go-build-resolver`, `java-build-resolver`, `kotlin-build-resolver`, `pytorch-build-resolver`, `react-build-resolver`,
  `rust-build-resolver`, `swift-build-resolver`, `harmonyos-app-resolver`.
- `ecc:` other: `agent-evaluator`, `chief-of-staff`, `code-architect`, `code-explorer`, `conversation-analyzer`,
  `docs-lookup`, `e2e-runner`, `gan-evaluator`, `gan-generator`, `gan-planner`, `harness-optimizer`,
  `homelab-architect`, `loop-operator`, `marketing-agent`, `network-architect`, `opensource-forker`,
  `opensource-packager`, `opensource-sanitizer`, `performance-optimizer`, `planner`, `refactor-cleaner`,
  `seo-specialist`, `spec-miner`.

## Useful skills

| Purpose | Skills |
|---|---|
| .NET / C# | `ecc:dotnet-patterns`, `ecc:csharp-testing`, `ecc:windows-desktop-e2e` |
| Planning and workflow | `superpowers:writing-plans`, `superpowers:executing-plans`, `superpowers:test-driven-development`, `superpowers:systematic-debugging`, `superpowers:verification-before-completion` |
| Design | `ecc:architecture-decision-records`, `engineering:system-design`, `diagram-design:diagram-design`, `ui-ux-pro-max:ui-ux-pro-max` (player UI) |
| Review and quality | `code-review`, `security-review`, `simplify`, `engineering:testing-strategy`, `ecc:error-handling` |
| Codebase knowledge and docs | `graphify`, `ecc:update-docs`, `ecc:documentation-lookup` |
