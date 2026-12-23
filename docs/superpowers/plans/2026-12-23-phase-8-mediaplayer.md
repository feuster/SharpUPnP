# Phase 8: MediaPlayer app

> **For agentic workers:** REQUIRED SUB-SKILL: superpowers:executing-plans.

**Goal:** A desktop media renderer with picture and sound for Windows and Linux.

**Architecture:** Avalonia app over `Upnp.Client`. A `LibVlcPlaybackBackend` implements `IMediaPlaybackBackend`;
view models talk only to `IMediaRendererControl`, so local actions are evented like remote ones.

**Tech Stack:** Avalonia 11.3.24, CommunityToolkit.Mvvm 8.4.2, LibVLCSharp and LibVLCSharp.Avalonia 3.10.2,
VideoLAN.LibVLC.Windows 3.0.24 (Windows only; Linux uses the distribution's libvlc).

**Spec:** ARCHITECTURE.md 3.6, 6.2, 7.

## Global Constraints

- General UPnP functionality goes into the NuGet modules; only application and UI stay in the app.
- No library depends on LibVLC or Avalonia.
- View models never call the backend; UI events are posted to the UI thread.
- Media and metadata come from the LAN: only http/https is opened, text is shown without control characters.
- Keyboard operable, automation names on all controls.
- Warnings are errors; app tests need no display.

## Review Focus

1. LibVLC raising events on its own threads, or blocking in Stop: no deadlock, window and controllers stay usable.
2. A URL that cannot be played or breaks off: state STOPPED with an error, the next track plays.
3. A redirect or playlist leading LibVLC to a local file or share: not opened.
4. Closing the window while playing or loading: byebye is sent and the process ends.
5. No libvlc on Linux, or no network: a clear message instead of a crash.

### Task 1: Library additions

**Files:** `src/Upnp.Client/{IMediaPlaybackBackend,MediaRendererControl,NullPlaybackBackend,
ServiceCollectionExtensions}.cs`, `src/Upnp.Hosting/{UpnpDeviceHost,HostedDevice,Subscriptions}.cs`; tests in both
test projects.

**Produces:**
- `IMediaPlaybackBackend.Volume` and `Mute`; the control starts with them and follows `VolumeChanged` and
  `MetadataChanged`; a duration learned after the start reaches `RendererState`.
- `IHostedUpnpDevice : IAsyncDisposable` returned by `IUpnpDeviceHost.StartAsync`:
  `IReadOnlyList<Uri> Locations`, `IReadOnlyList<IPAddress> Subscribers`, `event EventHandler? Changed`.
- `IUpnpMediaRenderer` from DI: the hosted device, for a status display.

### Task 2: LibVLC backend

**Files:** `apps/Upnp.App.MediaPlayer/{Upnp.App.MediaPlayer.csproj,LibVlcPlaybackBackend.cs}`;
tests `tests/Upnp.App.MediaPlayer.Tests/BackendTests.cs` (in `Upnp.Apps.slnx`).

**Produces:** `LibVlcPlaybackBackend : IMediaPlaybackBackend` for audio, video and images; on Linux `libvlc` resolves
to `libvlc.so.5`.

**Tests:** with dummy outputs and a generated WAV served on loopback: load, play, pause, seek, end, missing file,
redirect to a file. Skipped where libvlc is absent.

### Task 3: View models

**Files:** `apps/Upnp.App.MediaPlayer/ViewModels/{NowPlaying,Transport,NetworkStatus,Log}ViewModel.cs`,
`Services/LogBuffer.cs` (bounded in-memory `ILogger` provider); tests `ViewModelTests.cs`.

**Tests:** commands reach the control; refused commands show a message; the seek slider ignores updates while
dragged; the log stays bounded.

### Task 4: Views

**Files:** `apps/Upnp.App.MediaPlayer/{Program.cs,App.axaml,Views/MainWindow.axaml,Views/MiniPlayerWindow.axaml,
Views/LogDrawer.axaml,Views/SettingsWindow.axaml,README.md}`

**Produces:** video or album art, title and address, transport bar, status bar (address, name, controllers), topmost
mini player, log drawer, settings (device name, applied after a restart). Controls sit outside the video surface.

### Task 5: Phase check

The controller app gets `watch <renderer>`, which prints its events. On Windows and on WSL (WSLg): the player is
driven by our controller with media from our server; local play, pause, seek and volume show up in `watch`.
The user judges picture, sound and controls. Then ARCHITECTURE.md, TODO.md and one final review.
