# Player Library Browser Plan

**Goal:** The media player browses UPnP media servers and plays a chosen file without any controller.

**Architecture:** UI only. Discovery and browsing come from `Upnp.Controller` (`ControlPoint.FindAsync`,
`ContentDirectoryClient.BrowseAllAsync`); playback goes through `IMediaRendererControl.SetUriAsync` + `PlayAsync`,
so connected controllers are told what plays.

## Constraints

- No library changes unless something is missing for any UPnP application.
- Only http/https resources are played; names from servers are shown without control characters.
- Keyboard operable, automation names, no display needed for the view model tests.

## Review focus

A server that vanishes or answers badly leaves a message, not a hang or a crash; a large folder keeps the window
responsive; a slow answer for a folder that was already left is dropped.

## Tasks

1. `ViewModels/LibraryViewModel.cs` (+ `LibraryViewModelTests.cs`): server list with refresh; open folder, go back,
   play item (first `http-get` web resource, with its DIDL-Lite); busy and error state. Finding and browsing are
   passed in as delegates, so the tests need no network.
2. `Views/LibraryDrawer.axaml`: a **Library** button opens the drawer on the left; Enter or double click opens a
   folder or plays a file. README, ARCHITECTURE.md, TODO.md.
3. Check on Windows against our server, then one review.

## Not included

Text search, playlists and playing the next file automatically.
