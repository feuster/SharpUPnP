# Phase 5: Upnp.Server and MediaServer App Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task.
> Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** A MediaServer:1 that control points can browse, play from and seek in.

**Architecture:** `Upnp.Server` holds ContentDirectory, ConnectionManager, the folder library and the registration.
`Upnp.App.MediaServer` only reads configuration and wires the Windows service or systemd.

**Tech Stack:** .NET 10, `Upnp.Hosting`, ATL 8.1.0, MetadataExtractor 2.10.0, Microsoft.Extensions.Hosting
(`.WindowsServices`, `.Systemd`), xunit.v3.

**Spec:** [ARCHITECTURE.md](../../../ARCHITECTURE.md) 3.5, 5.3, 5.4, 6.1, 7.1; ContentDirectory:1 and
ConnectionManager:1 service specifications (argument names, state variables, error codes and moderation are taken
from them, not from memory).

## Global Constraints

- General UPnP functionality lives in the NuGet libraries; the app adds only configuration and service wiring.
- AOT compatible where the dependencies allow it; report trim or AOT warnings of the metadata packages, do not hide
  them.
- Object and resource IDs: opaque, stable across restarts (truncated SHA-256 of root and relative path). Root is `0`
  with parent `-1`. No path is ever taken from a request.
- The library returns relative URIs `media/{id}` and `art/{id}`; ContentDirectory resolves them against `baseUrl`.
  `protocolInfo` uses `DlnaHeaders.ContentFeatures`.
- `Browse`: `RequestedCount=0` means all, but a page holds at most 500 objects.
- Search criteria: at most 1024 characters and 16 levels of nesting.
- `SystemUpdateID` starts from a time-based value and is evented at the rate the specification gives.
- Links are never followed, neither when scanning nor when opening. Files are opened with
  `FileShare.ReadWrite | FileShare.Delete`.
- The index is in memory, an immutable snapshot swapped atomically; `Browse` never waits for a scan.
- Tests generate their own small files. Every task starts with a failing run. One commit per task on `master`.

## Review Focus

1. A broken, locked, half-copied or unreadable file or folder: the scan continues and the rest is served.
2. A file removed or replaced by a link between scan and request: 404, nothing outside the roots is read.
3. Titles and names with any characters (quotes, `<`, control characters, non-BMP): valid DIDL and working URLs.
4. A very large folder: `Browse` answers in pages, `TotalMatches` is right, the reply stays readable.
5. A configured folder that is missing or appears later (network share): logged, not fatal, picked up by a rescan.

---

### Task 1: Media through the host, ContentDirectory, ConnectionManager

**Files:**
- Create: `src/Upnp.Hosting/IUpnpMediaSource.cs`, `src/Upnp.Server/{IContentLibrary,MediaServerDevice,
  ContentDirectory,ConnectionManager}.cs`, `tests/Upnp.Server.Tests/` (+ `.slnx`)
- Modify: `src/Upnp.Hosting/HostedDevice.cs`

**Interfaces (produces):**

```csharp
public interface IUpnpMediaSource : IUpnpDevice { IMediaResourceProvider? Media { get; } IMediaResourceProvider? Art { get; } }
public sealed record BrowseResult(IReadOnlyList<DidlObject> Objects, int TotalMatches);
public sealed record SortField(string Property, bool Descending);
public interface IContentLibrary {
    ValueTask<DidlObject?> GetAsync(string objectId, CancellationToken ct);
    ValueTask<BrowseResult> GetChildrenAsync(string containerId, int start, int count, IReadOnlyList<SortField> sort, CancellationToken ct);
    ValueTask<BrowseResult> SearchAsync(string containerId, SearchCriteria criteria, int start, int count, IReadOnlyList<SortField> sort, CancellationToken ct);
    ValueTask<MediaResource?> OpenMediaAsync(string resourceId, CancellationToken ct);
    ValueTask<MediaResource?> OpenArtAsync(string resourceId, CancellationToken ct);
    IReadOnlyList<string> MimeTypes { get; }
    uint SystemUpdateId { get; } event EventHandler? Changed; }
public sealed class MediaServerDevice : IUpnpMediaSource { MediaServerDevice(IContentLibrary library, UniqueDeviceName udn, string friendlyName); }
```

- [ ] **Step 1: Failing tests:** `Host_serves_media_and_art_of_the_device`, `Browse_metadata_and_children`,
  `Browse_pages_and_counts`, `Filter_keeps_required_properties`, `Unsupported_sort_is_refused`,
  `Unknown_object_is_refused`, `Urls_match_the_interface_of_the_call`, `Connection_manager_answers`,
  `System_update_id_is_evented_moderated`.
- [ ] **Step 2:** Run, see them fail.
- [ ] **Step 3: Implement.** The fake library of the tests lives in the test project.
- [ ] **Step 4:** All tests pass.
- [ ] **Step 5:** Commit `feat(server): content directory and connection manager`.

### Task 2: Search

**Files:** Create `src/Upnp.Server/SearchCriteria.cs`; test `tests/Upnp.Server.Tests/SearchTests.cs`.

Supported: `*`, `and`, `or`, parentheses; `upnp:class derivedfrom` and `=`; `dc:title`, `upnp:artist`,
`upnp:album` with `contains` and `=`. `GetSearchCapabilities` and `GetSortCapabilities` list exactly what works.

- [ ] **Step 1: Failing tests:** `And_binds_stronger_than_or`, `Escaped_quotes`, `Too_deep_is_refused`,
  `Too_long_is_refused`, `Unsupported_property_is_refused`, `Search_action_returns_matches_below_the_container`.
- [ ] **Step 2:** Run, see them fail.
- [ ] **Step 3: Implement.**
- [ ] **Step 4:** Run, pass.
- [ ] **Step 5:** Commit `feat(server): search`.

### Task 3: Folder library

**Files:** Create `src/Upnp.Server/{FolderLibrary,FolderScanner,MediaFormats,MediaMetadata}.cs`; modify
`Directory.Packages.props`; test `tests/Upnp.Server.Tests/FolderTests.cs`.

**Interfaces (produces):** `public sealed class FolderLibrary(FolderLibraryOptions options) : IContentLibrary` with
`Task ScanAsync(CancellationToken ct)`; `FolderLibraryOptions { IList<string> Folders; TimeSpan RescanInterval; }`.

Tree below the root: `Folders` (as on disk), `Artists`, `Albums`. Cover art: embedded picture, else `cover.jpg` or
`folder.jpg`, read when requested.

- [ ] **Step 1: Failing tests:** `Folders_artists_and_albums`, `Ids_are_the_same_after_a_restart`,
  `Broken_file_keeps_name_size_and_type`, `Link_leading_outside_is_skipped`, `Deleted_file_opens_as_null`,
  `Cover_art_is_found`, `Missing_folder_is_not_fatal`, `Special_characters_survive_didl`.
- [ ] **Step 2:** Run, see them fail.
- [ ] **Step 3: Implement.** Unchanged path, size and time reuse the metadata of the last scan.
- [ ] **Step 4:** Run, pass. Note AOT and trim warnings of ATL and MetadataExtractor.
- [ ] **Step 5:** Commit `feat(server): folder library`.

### Task 4: Watching and rescan

**Files:** Create `src/Upnp.Server/FolderWatcher.cs`; test `tests/Upnp.Server.Tests/WatchTests.cs`.

One sequential loop: watcher events debounced by 2 s, a watcher error forces a full scan, plus a rescan every 5
minutes. `Changed` and `SystemUpdateID` move only when the content changed.

- [ ] **Step 1: Failing tests:** `Added_changed_renamed_and_deleted_files_appear`,
  `Unchanged_rescan_keeps_the_update_id`, `Folder_that_appears_later_is_picked_up`, `Dispose_during_a_scan`.
- [ ] **Step 2:** Run, see them fail.
- [ ] **Step 3: Implement.**
- [ ] **Step 4:** Run, pass.
- [ ] **Step 5:** Commit `feat(server): watch folders`.

### Task 5: Registration, app, phase check

**Files:** Create `src/Upnp.Server/ServiceCollectionExtensions.cs`, `apps/Upnp.App.MediaServer/` (project,
`Program.cs`, `appsettings.json`, `upnp-mediaserver.service`, `README.md`).

```csharp
services.AddUpnpMediaServer<TLibrary>(o => { o.FriendlyName = "..."; o.StateDirectory = null; });
```

The registration adds the hosted service that loads the UDN, starts the device host, then the first scan.

- [ ] **Step 1: Failing tests:** `Registration_starts_and_stops_the_server`,
  `Browse_then_fetch_a_range_over_loopback`.
- [ ] **Step 2:** Run, see them fail; implement; run, pass.
- [ ] **Step 3: App.** Content root `AppContext.BaseDirectory`; `UseWindowsService`, `UseSystemd`; the unit file
  uses `StateDirectory=`. README: folders, `sc.exe`, systemd, firewall (UDP 1900, inbound TCP), service account
  and mapped drives.
- [ ] **Step 4:** ARCHITECTURE 3.5 and 6.1 (scanning is in `Upnp.Server`, no interface setting), TODO.md, tests on
  Windows and Ubuntu, commit `feat(server): media server app`.
- [ ] **Step 5: Phase check.** Scripted first: Windows control point calls `Browse`, then a range request on the
  result. Then VLC and BubbleUPnP with the user; if the Windows firewall blocks them, the user adds a program rule
  or the server runs on Debian.
- [ ] **Step 6:** One fresh reviewer over the range; fix Critical and Important findings test-first.
