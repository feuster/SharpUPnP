# TODO

Phases and their checks are defined in [ROADMAP.md](ROADMAP.md).

## Done

- [x] Architecture specification (ARCHITECTURE.md)
- [x] Roadmap (ROADMAP.md)
- [x] Agents, skills and project rules recorded in CLAUDE.md
- [x] `git init`
- [x] Central `VERSION` file, read by Directory.Build.props
- [x] Root README

## Phase 0 (results in [docs/spikes.md](docs/spikes.md))

- [x] SDK pin, NuGet config, central versions, build scripts, LICENSE, git files
- [x] Seven library skeletons, `Upnp.Core.Tests`, dummy controller app, both solutions
- [x] Clean-copy build on Windows and Ubuntu
- [x] Spike A: video on Windows x64 and Ubuntu (WSLg)
- [x] Spike B: multicast on Windows and Ubuntu
- [x] CI workflow runs on GitHub (Ubuntu and Windows)

## Next

- [x] Commit the current state
- [x] Phase 1: Upnp.Core ([plan](docs/superpowers/plans/2026-12-23-phase-1-upnp-core.md); 88 tests on Windows and Ubuntu)

## Later

- [x] Phase 2: Upnp.Ssdp ([plan](docs/superpowers/plans/2026-12-23-phase-2-upnp-ssdp.md), 159 tests)
- [x] Phase 3: Upnp.WebServer ([plan](docs/superpowers/plans/2026-12-23-phase-3-upnp-webserver.md), 238 tests)
- [x] Phase 4: Upnp.Hosting ([plan](docs/superpowers/plans/2026-12-23-phase-4-upnp-hosting.md), 286 tests; Windows control point found and switched the test lamp)
- [x] Phase 5: Upnp.Server and MediaServer app ([plan](docs/superpowers/plans/2026-12-23-phase-5-upnp-server.md); VLC on Android checked; Kodi finds it)
- [x] Phase 6: Upnp.Controller and Controller app ([plan](docs/superpowers/plans/2026-12-23-phase-6-upnp-controller.md); browsed our server and MiniDLNA, drove a DIGITRADIO, 379 tests)
- [x] Phase 7: Upnp.Client ([plan](docs/superpowers/plans/2026-12-23-phase-7-upnp-client.md); our controller drives the headless renderer; final review done; checked with BubbleUPnP, 411 tests)
- [x] Phase 8: MediaPlayer app ([plan](docs/superpowers/plans/2026-12-23-phase-8-mediaplayer.md), checked by the user)
- [x] Player: browse media servers and play without a controller ([plan](docs/superpowers/plans/2026-12-24-player-library.md), 35 app tests)
- [ ] Phase 9: hardening and release 1.0

## Open points

- [ ] DLNA header values: verify against real devices
- [ ] ARM64 playback: needs test hardware
- [ ] Real Linux desktop: playback, audio, `VideoView.Content` overlay
- [x] Discovery between two machines (phase 2): Windows and Debian, both directions, IPv4 and IPv6, 2026-12-23
- [x] SSDP minor: a change during `ssdp:update` keeps the announced `BOOTID`; unicast search to a second address of one
      subnet is answered; a flood of spoofed sources no longer resets the reply limit of a busy one; no pause after
      errors of a single datagram; socket errors are logged (the /128 case was fixed before)
- [x] Web server, minor: four callback URLs per subscription at most; a content stream is always disposed; a non-ASCII
      `Server` option no longer gives 500; a failed bind can be tried again; `DisposeAsync` waits for running handlers
- [ ] Web server: an IPv6 host with many addresses evades the limit per source; left open on purpose, grouping by /64
      would count a whole home network as one
- [x] Searches and actions that name a lower device or service version than announced are answered
- [x] Phase 6: page `Browse` by `NumberReturned`, not by parsed object count (broken objects are skipped)
- [x] Phase 7: the renderer fetches only `http`/`https`; media URLs on other hosts stay allowed (internet radio)
- [x] Core, minor: duration precision, negative `res` size, unreadable numbers, foreign `title` elements, broken SCPD
      entries, `channel` spelled either way
- [x] Hosting, minor: hanging callbacks, teardown, missing out arguments, early actions, failing `GetEventedState`,
      404 for an unknown service, publisher not told again, expiry by elapsed time, `DeviceIdentity` errors
- [ ] Hosting: the same link-local address on two interfaces is served once; needs such interfaces to test
- [ ] Hosting, to check: listener after sleep/resume with an unchanged address; link-local callbacks on real
      interfaces; a control point on a second machine

## Media format detection

- [x] Server: the announced type follows the file signature (`MediaSignature` in `Upnp.Core`, shared with the player);
      the extension still decides what is published and is the hint where the signature is ambiguous
- [x] Optional: duration and resolution for all containers with MediaInfoLib (`Upnp.Server.MediaInfo`, own P/Invoke
      layer, no native code shipped: the library is installed from mediaarea.net or the distribution). Codecs are left
      out, DIDL-Lite has no field for them. `MediaInfo.Core.Native` rejected: third-party publisher, unsigned binaries
- [x] MediaInfo library bundled with the media server (`-p:BundleMediaInfo=false` leaves it out)
- [ ] MediaInfo, to check: macOS and ARM64 (run on Windows x64 and Debian x64 only)

## Release

- [x] `publish-release.ps1`: self-contained archives for six RIDs, notices and checksums
- [ ] Run the archives on macOS, Windows ARM64 and a Raspberry Pi
- [ ] Player for macOS (LibVLC is set up for Windows and Linux only)
- [x] LGPL and GPL texts are in the archives with a player; bundled LibVLC plugins that name the GPL are listed in
      THIRD-PARTY-NOTICES.md
- [x] The Windows player leaves out the four LibVLC plugins that name the GPL
- [x] Programs are single files; LibVLC for one architecture only
- [x] `service install|start|stop|uninstall` in the media server; tried in Debian (WSL)
- [ ] `service` commands on Windows: need an administrator, not run yet
- [x] Windows setup (MSI) with optional service and firewall rules; Linux `install.sh`, tried in Debian (WSL)
- [ ] Windows setup: install, change and uninstall not run yet (only built, validated and unpacked)
- [ ] Icons and setup pictures: choose a proposal, then add the files named in `installer/README.md`
- [ ] After choosing icons: player windows, web page icon, UPnP device icon, Linux AppImage of the player
- [ ] Setups are not signed
- [ ] The Windows setup runs the server program as SYSTEM to install the service: it unpacks its
  libraries with GetTempPath2 (admin-only for SYSTEM on current Windows); not observed, older Windows 10 not checked
- [x] Licence texts of the bundled components are in the archives (`licenses/components`, copied when a version changes)
- [ ] Licence of libgcrypt and libgpg-error inside some LibVLC plugins: not checked in their source
- [ ] Single-file player on Linux: unpacks, but not seen with a window (WSL lacks `libICE`)
- [ ] Trimming would make the programs much smaller; left off, the trimmer warns in hundreds of places
- [x] Archives run here: win-x64 (server, controller, player), linux-x64 in Debian (server as service, controller)

## Web access

- [x] Web page for the shared files: browse, play or download them in a browser; open to the local network like UPnP
- [x] Web page: search by title, small previews of photos, choice of the sound track, HD converted to 1080p at most
- [ ] Web page: tried on Android Chrome and desktop Chrome only, not on iPhone, Safari or Firefox
- [x] Web page: play what browsers cannot with an installed ffmpeg, converted while playing, two at most
- [x] Web page: previews from the server, full screen by double click, controls that hide, rotation with the phone
      (checked by the user on Android)
- [ ] Web page conversion: not tried on a Raspberry Pi, iPhone, Safari (may refuse a stream without ranges) or
      Firefox; no subtitles
- [x] Media server: AVI files of an hour or more showed too long a duration (MetadataExtractor counts full hours
      twice; corrected, and the tag cache is read again)
- [x] Media server: systemd unit tried in Debian (WSL): start, web page, stop, restart after a kill; without
      MediaInfo (`libpsl5` missing there) and without ffmpeg
- [x] Media server: Windows service checked by the user
- [x] Media server: linux-x64 release archive run as systemd service, with conversion, thumbnail and clean stop

## Phase 8 notes

- [x] Renderer control takes duration, volume and media details from the backend's events
- [ ] Player: media formats without a known binary signature are refused; playlists and HLS streams do not play
- [x] Player: the log shows SOAP actions and GENA traffic
- [x] Player: accessibility tools can seek with the position slider
- [x] Player: seeking (through UI Automation) and the settings window checked
- [x] Player: UI review fixes (idle seek slider, narrow window, keyboard shortcuts, announced errors, theme error colour)
- [ ] Player: idle screen that tells how to play something (proposed by the UI review, not decided)
- [ ] Player: screen reader support on Linux needs Avalonia 12 (the player uses 11.3)

## Phase 8 review, deferred

- [x] Player: on closing, the device leaves the network before playback stops
- [x] Player: a hanging LibVLC stop no longer keeps the process alive; a Windows sign-out is not held up
- [x] Player: a lost pointer capture frees the seek slider; the slider is disabled without a duration
- [x] Player: Play right after Pause goes on instead of starting over
- [x] Player: a closed mini player is freed
- [x] Player: cover art is checked for its size and decoded off the UI thread
- [x] Player: the log shows the causes of an error
- [x] Player: MP3 radio that starts inside a frame plays; M4A sound sent as video/mp4 shows its time
- [x] Renderer service: a throwing `Started` subscriber no longer ends it
- [x] Docs: summary of `IHostedUpnpDevice`; `Volume` and `Mute` missing in ARCHITECTURE.md 3.6

## Test devices

- BubbleUPnP on an Android phone is available for future tests (controller and renderer checks)

## Phase 7 review, deferred

- [x] Renderer: Stop no longer waits behind a hanging volume or pause call; waiting commands are limited; shutdown
      does not wait a full timeout; oversized metadata is left out of LastChange
- [x] Renderer: a late Ended does not clear Failed (could not be reproduced, now covered by a test)
- [x] Renderer: a late failure of pause, seek or volume shows as `TransportStatus=ERROR_OCCURRED`, like other failures
      (not for a volume change while stopped)
- [x] NullPlaybackBackend: a timer callback racing a seek can no longer end the new playback
- [x] FactoryDefaults sets the volume to 90

## Phase 6 review, deferred

- [x] Controller: absolute URLs of an IPv6 link-local device are accepted; control characters and direction marks are
      removed from titles; events end with an error when the local address changes; fewer large events are queued
- [x] Controller: one host can take at most 32 of the watcher's 256 places (forged source addresses still can fill it)
- [ ] Controller: LOCATION may point at another host of the subnet; volume assumes 0 to 100; needs real devices, as
      stricter rules may lock some of them out
- [x] Controller: Ctrl+C at a menu (checked by the user)
- [x] Controller app: says that the search takes a few seconds
- [x] Controller: media URLs may name any web host: intended (internet radio needs it)
- [ ] DIGITRADIO 143 answers Pause with NO_MEDIA_PRESENT: check with a second control point; seek not tried on a device;
      needs hardware

## Phase 5 review, deferred

- [x] Read SystemUpdateID before the query, so an old page never carries a new ID
- [x] Albums with the same title are told apart by album artist; folders are ordered by album, track, title
- [x] A folder that is deleted and recreated quickly is watched again
- [x] A reply too big for a reader holds fewer objects
- [ ] Link swapped in between the check and the open of a file (needs write access to a media folder); left open:
      there is no portable way to close the race
- [x] Overlapping media folders list files twice: intended, each folder stands for itself
- [x] Unreadable tags are logged; embedded art above 10 MiB is not served (it is still parsed per request)
- [x] MediaServer app refuses an invalid Port setting
- [x] Scanner frees the previous index; names differing in unpaired surrogates get IDs of their own
- [x] Media server: network interfaces can be chosen, named by kind, number and MAC address
- [ ] Media server: interface selection not tried on Linux (Wi-Fi detection)

- [x] Media server: tag cache and rescan interval ([plan](docs/superpowers/plans/2026-12-24-tag-cache.md))

## Tag cache review, deferred

- [x] The tag cache is written every minute during a scan and when one is aborted
- [x] A temporary file left by a kill while saving is removed
- [x] A cancelled `ScanAsync` can publish without raising `Changed`
- [x] A library `RescanInterval` above 49 days ends the watcher
- [x] A locked file is tried again after 5 minutes, then at doubling intervals
- [x] Watcher tried on Linux (Ubuntu on WSL, 2026-12-24): unreadable subfolder, watch limit, mount over a media folder

## Player library review, deferred

- [x] A list is given up after two minutes
- [x] A folder is shown page by page; the list only grows, so that the chosen entry can stay selected
- [x] A device that does not answer is listed as such in the window
- [x] A device that does not answer no longer delays the server list, which fills as devices answer
- [x] Growing lists: selection and focus stay while a folder of 20 000 entries loads
- [x] Closing the drawer no longer starts a search
- [x] Backspace at the server list, or an empty folder, no longer moves the focus at a later Refresh
- [x] An entry without a title says so
- [x] An error that several layers report is logged once
