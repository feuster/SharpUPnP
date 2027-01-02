# TODO

Release 1.0.0 (2026-12-26); `VERSION` is 1.2.0, not tagged yet. Open items first, then what is done; both by topic. Phases and their checks are in [ROADMAP.md](ROADMAP.md).

## Open

None of these holds back release 1.0.0 (2026-12-26): known limits, and what has not been tried.

### Libraries and network

- [ ] Web server: an IPv6 host with many addresses evades the limit per source; left open on purpose, grouping by /64
      would count a whole home network as one
- [ ] ARM64 and Raspberry Pi: playback, the release archives, MediaInfo, the speed of
      the web page conversion
- [ ] Linux with Wi-Fi: naming of the adapter (the wired one is LAN 1 in Debian; WSL has no Wi-Fi)
- [ ] Hosting: listener after sleep/resume with an unchanged address, link-local callbacks, the same link-local address
      on two interfaces, a control point on a second machine

### Media server

- [ ] Launcher not tried: its service buttons (administrator prompt), file and folder pickers, Linux, macOS
- [ ] Untested: FTP with Explorer and WinSCP, the launcher's upload and FTP fields by hand, web upload on Linux
- [ ] Link swapped in between the check and the open of a file (needs write access to a media folder); left open:
      there is no portable way to close the race

### Visualizer

- [ ] Not tried: Intel N100 (processor load, player and page), Linux, Safari, Edge, a phone, HLS radio (keeps the cover
      in the player), any station but ROCK ANTENNE (MP3 and AAC)
- [ ] Player: the choice in Settings not seen on screen; a file opened from the computer has no cover (only media of a
      server have one; reading it needs a tag reader in the player, not decided)
- [ ] Processor load on the development machine, window: 21 % of one core with the 3D field, 7 % without
- [ ] Web view: a phone with touch, and whether the 10 by 10 field comes up by itself on a slow device
- [ ] Player: after a jump in an MP3 the field is about 0.2 s off
- [ ] Player full screen: the field now stays above the controls; not seen on screen with the controls showing
- [ ] Web page: after the last change to the station titles (retry after a failed request) only Chrome had run them
- [ ] Further kinds (waveform, MilkDrop-like presets): not planned for now

### Station titles and sync

- [ ] Titles not seen with a station of the user's other than ROCK ANTENNE; the page's request not tried in Safari or
      on a phone; a station without `icy-br` shows a title about half a minute early
- [ ] Page: a station that does not answer the browser's question about the `Icy-MetaData` header shows no title (ROCK
      ANTENNE does). The server could read it instead, which would break the rule that it fetches no playlist address:
      wanted?
- [ ] TV: ZDF, Phoenix, WDR, 3sat and Tagesschau24 send no titles in their streams (2027-01-02). Showing the programme
      would need a guide (EPG) from another service: wanted?
- [ ] Radio over hours: no later re-sync, on purpose (it would be heard). Measured 25 minutes on ROCK ANTENNE; a station
      with little lead and a fast sound card could stutter after hours

### Users at once

- [ ] Only tried by tests: a second device refused over the network, the field of the launcher by hand, the setup's
      field on screen and an install over an older one

### Web page

- [ ] Chapter bar not tried: on a phone (touch scrolling), with films on the user's drive, on an Intel N100 (do the
      pictures disturb a film on the slow disk?), screen reader, Safari with a converted film
- [ ] Player: the chapter bar's new checkbox, and switching the bar on during a film, not seen on screen
- [ ] Page's video controls not tried: play on a device with a real Chromecast or AirPlay device (also whether the
      button appears over plain HTTP), Safari, Edge, picture-in-picture on a phone and for a TV channel
- [ ] Tray *Create missing previews* / *Stop creating previews* not tried by hand: the two entries taking each other's
      place, the warning under 5 % free space, a run of the installed service over the whole library
- [ ] Saved previews not tried: the tray menu and its window, the launcher's checkbox, installing the new setup (rights
      on `C:\ProgramData\SharpUPnP`, move of `metadata.json`), Linux systemd unit
- [ ] Web page on the user's phone: video previews missing on the first visit and playback sometimes failing
      (torn-file icon). Fixed what WebKit showed (15 s wait for every film) and added time limits and a second try;
      to be confirmed on the phone after installing a new build. Playback failure never reproduced. Which phone and
      browser is it?
- [ ] Player: the doubled subtitles of ZDFinfo are now listed once by name; not seen on screen
- [ ] Web page: no picture subtitles (PGS, DVD); reading subtitles from a very large file was not timed
- [ ] app.js has no automated tests; the windows of launcher, controller and player and the media server's `Program.cs`
      are hardly covered (coverage 2026-12-26: libraries 87 to 98 %, MediaInfo 28 %; apps 15 to 53 %)
- [ ] Web page: a radio stream (streams.rockland.de) did not load in Edge run by Playwright, visible or not, but played
      in Playwright's Chromium; try it in Edge by hand
- [ ] Web page: TV not tried in Safari or on a phone; no choice of the sound track where the browser plays HLS itself
      (Chrome, Edge), which would need hls.js there too; no subtitles of TV channels there either
- [ ] iPhone and Safari: the web page, above all playing a converted file (Playwright WebKit is not Safari; Safari may
      refuse a stream without ranges)


- [ ] Conversion: the software fallback not tried with an installed service (needs a new build installed); why hardware
      decoding gives nothing there is not known. The server now logs ffmpeg's last message when it falls back: read the
      log of the service after such a film
- [ ] NuGet packages: publish to nuget.org or GitHub Packages? The eight `Upnp.*` names were free on nuget.org on
      2026-12-29. Needs the user's account and key
- [ ] Logos looked up by the server itself: not built, it would have to fetch addresses

### Player

- [ ] Chapter bar of the player not seen on a small screen, with a mouse, or on Linux; a film from another make of
      media server not tried
- [ ] Player for macOS (LibVLC is set up for Windows and Linux only)
- [ ] Playlists: other UPnP devices not tried with them
- [ ] Player: station logos not looked at; dark transparent ones may be hard to see on the stage
- [ ] Player: drag and drop, Open folder by hand, a real mouse and double click, screen reader not tried
- [ ] Player: the video overlay not tried on a Linux desktop without a compositor
- [ ] Linux desktop: audio, full screen, screen reader (window and video playback seen under WSLg, where audio
      output fails)

### Controller

- [ ] Untested: controller window with a third-party renderer, Linux, screen reader
- [ ] Controller window: the next file and the title search not tried with a real renderer and server
- [ ] Controller: LOCATION may point at another host of the subnet (every device that answered an M-SEARCH here names its own
      address, so a stricter rule would not lock them out); volume assumes 0 to 100 (the three renderers here announce that)

### Setup and release

- [ ] Windows setup: licence to *Install* not run through by hand; browsing the media folder of the service not checked
- [ ] Windows setup: settings only the launcher knows (name, interfaces, UPnP port, rescan interval, web page off, state
      folder) are lost when the setup installs the service again: it does not read the service that is there
- [ ] Windows setup with the new settings: install, *Change*, upgrade, silent install and uninstall not run; the start
      menu entry with several long folder paths not checked (it may be cut off)
- [ ] Setup: an upgrade with the upload password left empty, and that the password stays out of the installer's log
- [ ] Setups are not signed
- [ ] The Windows setup runs the server program as SYSTEM to install the service: it unpacks its
  libraries with GetTempPath2. Observed on Windows 11: `C:\Windows\SystemTemp\.net`, writable by SYSTEM and
  administrators only; the folder stays after uninstalling. Older Windows 10 not checked
- [ ] Setup: an upgrade over an installation made in another language
- [ ] Windows on ARM64: the zip and the MSI
- [ ] macOS: the release archives and MediaInfo

### Languages and themes

- [ ] Untested: the themes on a Linux desktop

## Done

### Visualizer fixes and user limit (2027-01-02)

- [x] Spectrum 3D: bars closed; drawn on the render thread, a smaller field where pictures come late
- [x] Radio in the player: no more gaps and frozen visualizer (found with ROCK ANTENNE); the 3D field is centred
- [x] Web page: music opens the visualizer at once, with seek bar, volume and repeat; the music bar is hidden meanwhile
- [x] Setting `MaxUsers` in server, launcher and setup

### Visualizer and arrows (2027-01-01)

- [x] Visualizer for music and radio in player and web page: Spectrum 3D (default), bars or off, with a banner
- [x] Arrows at both ends of the chapter bar

### Chapter bar (2027-01-01)

- [x] Web page and player: chapters, else every five minutes, with pictures, in full screen; a button on small screens;
      a switch in the settings (off by default); pictures in memory only
- [x] Speed, picture-in-picture and play on a device in the page's video controls
- [x] How long the controls stay in full screen is a setting of page and player, 2 s by default

### Saved previews (2026-12-31)

- [x] Tray entry to create the missing previews, at idle priority, with a warning when the drive is nearly full
      (2027-01-01)

- [x] Preview pictures of the web page kept beside the tag cache (setting, off by default), deleted and measured on the
      web page and by the tray icon; folder cover before embedded pictures; tags of the installed Windows service in
      `ProgramData`

### Project and phases

- [x] Architecture specification (ARCHITECTURE.md)
- [x] Roadmap (ROADMAP.md)
- [x] Agents, skills and project rules recorded in CLAUDE.md
- [x] `git init`
- [x] Central `VERSION` file, read by Directory.Build.props
- [x] Root README
- [x] SDK pin, NuGet config, central versions, build scripts, LICENSE, git files
- [x] Seven library skeletons, `Upnp.Core.Tests`, dummy controller app, both solutions
- [x] Clean-copy build on Windows and Ubuntu
- [x] Spike A: video on Windows x64 and Ubuntu (WSLg)
- [x] Spike B: multicast on Windows and Ubuntu
- [x] CI workflow runs on GitHub (Ubuntu and Windows)
- [x] Phase 9, hardening: security review of the code (no defect found, 2026-12-26), IPv6, builds for all six targets,
      license notices, user documentation
- [x] Themes blue, red and green, for windows and web page (1.1.0)
- [x] Phase 9, release 1.0.0 (2026-12-26): nothing open holds it back
- [x] Phase 1: Upnp.Core ([plan](docs/superpowers/plans/2026-12-23-phase-1-upnp-core.md); 88 tests on Windows and Ubuntu)
- [x] Phase 2: Upnp.Ssdp ([plan](docs/superpowers/plans/2026-12-23-phase-2-upnp-ssdp.md), 159 tests)
- [x] Phase 3: Upnp.WebServer ([plan](docs/superpowers/plans/2026-12-23-phase-3-upnp-webserver.md), 238 tests)
- [x] Phase 4: Upnp.Hosting ([plan](docs/superpowers/plans/2026-12-23-phase-4-upnp-hosting.md), 286 tests; Windows control point found and switched the test lamp)
- [x] Phase 5: Upnp.Server and MediaServer app ([plan](docs/superpowers/plans/2026-12-23-phase-5-upnp-server.md); VLC on Android checked; Kodi finds it)
- [x] Phase 8: MediaPlayer app ([plan](docs/superpowers/plans/2026-12-23-phase-8-mediaplayer.md), checked by the user)

### Libraries and network

- [x] DLNA header values checked on the network (2026-12-24): where the other servers (two FRITZ!Box, two MiniDLNA)
      send `contentFeatures.dlna.org`, OP, CI and FLAGS have our values; they add `DLNA.ORG_PN`, which we leave out.
      The FRITZ!Box send `*` for JPEG (one of them) and no `transferMode`; of the MiniDLNA servers one file each was
      read. A Technisat AudioMaster MR3, a DIGITRADIO 143 and a Wegavision TV played our MP3 or MP4 with pause and
      seek, the TV also a JPEG
- [x] `TransportTests.A_controller_plays_a_track` failed once in a full library run (2026-12-24): the test let the
      service answer after 200 ms, so a busy machine read a half-done state (reproduced with a slow fake player)
- [x] Discovery between two machines (phase 2): Windows and Debian, both directions, IPv4 and IPv6, 2026-12-23
- [x] SSDP minor: a change during `ssdp:update` keeps the announced `BOOTID`; unicast search to a second address of one
      subnet is answered; a flood of spoofed sources no longer resets the reply limit of a busy one; no pause after
      errors of a single datagram; socket errors are logged (the /128 case was fixed before)
- [x] Web server, minor: four callback URLs per subscription at most; a content stream is always disposed; a non-ASCII
      `Server` option no longer gives 500; a failed bind can be tried again; `DisposeAsync` waits for running handlers
- [x] Searches and actions that name a lower device or service version than announced are answered
- [x] Core, minor: duration precision, negative `res` size, unreadable numbers, foreign `title` elements, broken SCPD
      entries, `channel` spelled either way
- [x] Hosting, minor: hanging callbacks, teardown, missing out arguments, early actions, failing `GetEventedState`,
      404 for an unknown service, publisher not told again, expiry by elapsed time, `DeviceIdentity` errors

### Media server

- [x] Server: the announced type follows the file signature (`MediaSignature` in `Upnp.Core`, shared with the player);
      the extension still decides what is published and is the hint where the signature is ambiguous
- [x] Optional: duration and resolution for all containers with MediaInfoLib (`Upnp.Server.MediaInfo`, own P/Invoke
      layer, no native code shipped: the library is installed from mediaarea.net or the distribution). Codecs are left
      out, DIDL-Lite has no field for them. `MediaInfo.Core.Native` rejected: third-party publisher, unsigned binaries
- [x] MediaInfo library bundled with the media server (`-p:BundleMediaInfo=false` leaves it out)
- [x] Media server launcher: a window for all settings and the service
      ([plan](docs/superpowers/plans/2026-12-25-server-settings.md)); start and stop of the server tried on Windows 11
- [x] Launcher: *Stop* asks the server to end, so that it says goodbye on the network
- [x] Media server: AVI files of an hour or more showed too long a duration (MetadataExtractor counts full hours
      twice; corrected, and the tag cache is read again)
- [x] Media server: systemd unit tried in Debian (WSL): start, web page, stop, restart after a kill; without
      MediaInfo (`libpsl5` missing there) and without ffmpeg
- [x] Media server: Windows service checked by the user
- [x] Media server: linux-x64 release archive run as systemd service, with conversion, thumbnail and clean stop
- [x] Design approved
- [x] Interim results while the first scan runs
- [x] Scan progress in the web page
- [x] Tray icon (`Launcher --tray`), autostart in the setup
- [x] Folders are listed first, then tags; the opened folder goes first
- [x] Commit in the version of the programs; About dialog in the web page
- [x] Commit in the version of the setups and in their file names
- [x] Installed service checked (2026-12-25): setup, `LocalService` reads the drive, tray icon, service description
- [x] The first scan of a large USB drive took days: MetadataExtractor seeked through every Matroska video (about 20 s
      each) for nothing that was used; it is left out for them (0.1 s with MediaInfo)
- [x] Playlists (radio, TV, music) are there during the first scan, not only at its end
- [x] Version 0.9.0
- [x] Large PNG files: only the size at their start is read
- [x] Upload and delete on the web page, FTP server, both off by default with one login
- [x] Command line, `service install` and launcher store a password hash only
- [x] Checked by the user with the installed service: upload on the web page, FTP, new files appearing in the page
- [x] Upload, delete and login in Chromium, Firefox and WebKit; FTP with TLS listing on Linux (WSL)
- [x] FTP upload and delete on Linux (WSL)
- [x] A setup page for these settings; an upgrade keeps them
- [x] FTP on port 21 by default on Windows
- [x] An empty shared folder is listed, so that files can be uploaded into it
- [x] The launcher follows the style guide, with the themes
- [x] Read SystemUpdateID before the query, so an old page never carries a new ID
- [x] Albums with the same title are told apart by album artist; folders are ordered by album, track, title
- [x] A folder that is deleted and recreated quickly is watched again
- [x] A reply too big for a reader holds fewer objects
- [x] Overlapping media folders list files twice: intended, each folder stands for itself
- [x] Unreadable tags are logged; embedded art above 10 MiB is not served (it is still parsed per request)
- [x] MediaServer app refuses an invalid Port setting
- [x] Scanner frees the previous index; names differing in unpaired surrogates get IDs of their own
- [x] Media server: network interfaces can be chosen, named by kind, number and MAC address
- [x] Media server: tag cache and rescan interval ([plan](docs/superpowers/plans/2026-12-24-tag-cache.md))
- [x] The tag cache is written every minute during a scan and when one is aborted
- [x] A temporary file left by a kill while saving is removed
- [x] A cancelled `ScanAsync` can publish without raising `Changed`
- [x] A library `RescanInterval` above 49 days ends the watcher
- [x] A locked file is tried again after 5 minutes, then at doubling intervals
- [x] Watcher tried on Linux (Ubuntu on WSL, 2026-12-24): unreadable subfolder, watch limit, mount over a media folder
- [x] Only one media server runs on a computer
- [x] The player plays files and folders given as arguments
- [x] About in the player; the project page in both About boxes
- [x] The single-instance check against the installed service and on Linux (WSL)

### Web page

- [x] Web page for the shared files: browse, play or download them in a browser; open to the local network like UPnP
- [x] Web page: upload offered only when logged in; About shows processor and memory use of the server and its ffmpeg, size of its JSON files and free drive space
- [x] Web page: search by title, small previews of photos, choice of the sound track, HD converted to 1080p at most
- [x] Web page: tried with Playwright in Chromium, Firefox, WebKit and WebKit with an iPhone profile; fixed: the dead
      full screen button on iPhones, and previews waiting 45 s for a format the browser says nothing about
- [x] Web page: play what browsers cannot with an installed ffmpeg, converted while playing, two at most
- [x] Web page: previews from the server, full screen by double click, controls that hide, rotation with the phone
      (checked by the user on Android)
- [x] Web page: glass themes on a phone, round folder corners and a glow sized to the screen (checked by the user)
- [x] Web page: scrolling on past *Show more* loads the next part of a long list (tried with Playwright in Chromium,
      Firefox and WebKit with made swipe events; checked by the user on a phone)
- [x] Web page: double click on music or internet radio starts and stops it; on the message "cannot play TV streams"
      it leaves full screen
- [x] Logos of stations and channels from `tvg-logo` in playlists (web page; player: not tried; 35 of 35 of the user's TV list
      shown in Chromium, Firefox and WebKit). ICY checked: all 68 streams of the user's radio lists name the title, none
      a picture, so title pictures are not read; an address that is itself an `.m3u`/`.pls` is not followed
- [x] Conversion: HEVC films gave nothing in the installed service with `light` and `balanced`; an empty conversion is
      started again in software
- [x] CI keeps the NuGet packages, which now have a description, a readme and the repository address
- [x] Copies of the user's radio lists with logos from the stations' websites (`artifacts/playlists`, not in git): 67
      of 68; radio-browser.info knew 24 and had a picture for 16, not all of them right; no stream sends `icy-logo`
- [x] Web page: the music bar closes when a film or a TV stream starts
- [x] Web page conversion: a choice of the subtitle tracks of text inside a file (tried in Firefox and Edge with a generated film)
- [x] Web page: subtitles for files the browser plays itself, and from subtitle files beside a film (Chromium,
      Firefox, WebKit)
- [x] Web page: TV with hls.js where the browser cannot play HLS itself
- [x] Web page: in Firefox a double click on the video leaves full screen again (checked by the user, as is the sound
      of TV there)
- [x] Web page: choice of the sound track of TV channels with hls.js (tried in Firefox)
- [x] Web page: subtitles of TV channels with hls.js off until chosen, drawn by the page (live ZDFinfo in Firefox,
      desktop and 360 px)
- [x] Subtitle files named with underscores or the language in words ("film_Deutsch_forced.srt"), also beside a film whose
      name ends in a space (checked against the user's files, not yet in the installed service)
- [x] Web page: TV tried in Edge 159, which plays HLS itself
- [x] Web page: *..* with an arrow leads one folder up, never above a shared folder
- [x] Web page: only the current subtitle line, track titles, the old place on the way back up
- [x] Web page in all languages in Chromium, Firefox and WebKit, also at 360 px; the player's windows in all
      languages (Windows)
- [x] Web page: slideshow of pictures, no repeat button on a single picture, volume slider within the page's own controls on small and touch screens
      (tried with Playwright against mocked answers; not on a real phone)
- [x] Web page: the viewer on a phone: upright the buttons start below the title, sideways it fits the screen
      (tried with Playwright in Chromium, Firefox and WebKit; not on a real phone)
- [x] Slideshow time per picture as a setting (web page and player), fade in on the web page, slideshow in the player
      (the player's window not tried by hand)

### Player

- [x] Phase 7: Upnp.Client ([plan](docs/superpowers/plans/2026-12-23-phase-7-upnp-client.md); our controller drives the headless renderer; final review done; checked with BubbleUPnP, 411 tests)
- [x] Player: browse media servers and play without a controller ([plan](docs/superpowers/plans/2026-12-24-player-library.md), 35 app tests)
- [x] Phase 7: the renderer fetches only `http`/`https`; media URLs on other hosts stay allowed (internet radio)
- [x] Renderer control takes duration, volume and media details from the backend's events
- [x] Player: every format the media server publishes is known by its first bytes (Musepack, DSDIFF and TIFF were
      missing); what has no known signature stays refused on purpose, a playlist could lead LibVLC anywhere
- [x] Playlists (M3U, PLS) from the media folders, radio and TV, queue with repeat and next/previous in player,
      renderer and web page ([plan](docs/superpowers/plans/2026-12-25-playlists.md))
- [x] Playlists: sound of radio and TV in the player confirmed by the user
- [x] Player: the log shows SOAP actions and GENA traffic
- [x] Player: accessibility tools can seek with the position slider
- [x] Player: seeking (through UI Automation) and the settings window checked
- [x] Player: UI review fixes (idle seek slider, narrow window, keyboard shortcuts, announced errors, theme error colour)
- [x] Player: idle screen that tells how to play something (phase 8)
- [x] Player: Avalonia 12, which brings screen reader support on Linux (not tried, see Open)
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
- [x] Look of the media server's web page, light and dark, focus rings with room around them
- [x] Open files, open folder and drop; local files over 127.0.0.1
- [x] Full screen with controls that hide, on video, music and pictures (Windows)
- [x] Linux (release archive under WSLg): the overlay over the video does not cover the picture
- [x] The volume slider has a visible label, in the player and the controller window
- [x] Player: subtitles off until chosen, selectable
- [x] Player: choice of the sound track
- [x] Renderer: Stop no longer waits behind a hanging volume or pause call; waiting commands are limited; shutdown
      does not wait a full timeout; oversized metadata is left out of LastChange
- [x] Renderer: a late Ended does not clear Failed (could not be reproduced, now covered by a test)
- [x] Renderer: a late failure of pause, seek or volume shows as `TransportStatus=ERROR_OCCURRED`, like other failures
      (not for a volume change while stopped)
- [x] NullPlaybackBackend: a timer callback racing a seek can no longer end the new playback
- [x] FactoryDefaults sets the volume to 90
- [x] A list is given up after two minutes
- [x] A folder is shown page by page; the list only grows, so that the chosen entry can stay selected
- [x] A device that does not answer is listed as such in the window
- [x] A device that does not answer no longer delays the server list, which fills as devices answer
- [x] Growing lists: selection and focus stay while a folder of 20 000 entries loads
- [x] Closing the drawer no longer starts a search
- [x] Backspace at the server list, or an empty folder, no longer moves the focus at a later Refresh
- [x] An entry without a title says so
- [x] An error that several layers report is logged once
- [x] Player and web page in English, German, French, Spanish and Italian, chosen under Settings

### Controller

- [x] Phase 6: Upnp.Controller and Controller app ([plan](docs/superpowers/plans/2026-12-23-phase-6-upnp-controller.md); browsed our server and MiniDLNA, drove a DIGITRADIO, 379 tests)
- [x] Phase 6: page `Browse` by `NumberReturned`, not by parsed object count (broken objects are skipped)
- [x] [Style guide](docs/style-guide.md); one theme for player and controller (`apps/Shared/Theme.axaml`)
- [x] Controller window (`Upnp.App.Controller.Gui`), in the setup and the archives
- [x] Firefox: the old subtitle line stayed after a jump, and in full screen every line stayed
- [x] Full screen of the web page with subtitles in Firefox (checked by the user and with Playwright)
- [x] Titles of the sound tracks; version in the window titles
- [x] Controller window: the next file of the list follows, and titles can be searched
- [x] Controller: absolute URLs of an IPv6 link-local device are accepted; control characters and direction marks are
      removed from titles; events end with an error when the local address changes; fewer large events are queued
- [x] Controller: one host can take at most 32 of the watcher's 256 places (forged source addresses still can fill it)
- [x] Controller: Ctrl+C at a menu (checked by the user)
- [x] Controller app: says that the search takes a few seconds
- [x] Controller: media URLs may name any web host: intended (internet radio needs it)
- [x] DIGITRADIO 143: our controller pauses an MP3 it sent (seek checked by SOAP). While DAB plays, the radio reports
      `NO_MEDIA_PRESENT` and answers Pause with "Transport is locked": live radio cannot be paused
- [x] DIGITRADIO 143: an MP3 played from a USB stick pauses over the radio's own interface (FSAPI), not over UPnP:
      the radio reports `NO_MEDIA_PRESENT` and answers Pause with "Transport is locked" for what it plays itself
- [x] Controller, launcher and tray in the five languages

### Setup and release

- [x] `publish-release.ps1`: self-contained archives for six RIDs, notices and checksums
- [x] A release build deletes all earlier ones first
- [x] LGPL and GPL texts are in the archives with a player; bundled LibVLC plugins that name the GPL are listed in
      THIRD-PARTY-NOTICES.md
- [x] The Windows player leaves out the four LibVLC plugins that name the GPL
- [x] Programs are single files; LibVLC for one architecture only
- [x] `service install|start|stop|uninstall` in the media server; tried in Debian (WSL)
- [x] `service install|start|stop|uninstall` on Windows 11 (2026-12-25): runs as LocalService, listens, `uninstall`
      removes the service and its `extract` folder
- [x] Windows setup (MSI) with optional service and firewall rules; Linux `install.sh`, tried in Debian (WSL)
- [x] Windows setup (x64, silent, Windows 11, 2026-12-25): install, add and remove the service, uninstall with the
      service running; no service, firewall rule, menu entry or registry key left, `appsettings.json` stays
- [x] Windows setup: web page, UPnP and FTP reached from another PC (checked by the user, 2026-12-26)
- [x] Icons and setup pictures ("Triad"): programs, player windows, web page and Windows setup
- [x] UPnP device icons of server and player (`IUpnpDevice.Icons`)
- [x] Linux AppImage of the player (`installer/build-appimage.ps1`; x86_64 starts in WSL)
- [x] Windows setup: pages for up to 8 media folders (with folder picker), ffmpeg and the port of the web page;
      dialogs, picker, empty first folder, wrong port and missing drive tried, nothing installed (2026-12-25)
- [x] The player AppImages were taken out of the release again: the Linux archives hold the player
- [x] The release workflow runs on GitHub: a tag builds all targets, adds the files to its release and removes those of
      an earlier run (2026-12-26)
- [x] `installer/InstallInstructions.txt` beside the packages and on every release
- [x] README: badges, features, screenshots; playlist formats in `docs/playlists.md`
- [x] Release: all six targets build, with both setups for Windows and both AppImages (2026-12-26)
- [x] GitHub workflow for releases (`release.yml`); its Linux build and the tests run through in WSL
- [x] Licence texts of the bundled components are in the archives (`licenses/components`, copied when a version changes)
- [x] libgcrypt 1.12.2 and libgpg-error 1.61 inside LibVLC plugins: LGPL; the libgcrypt notices are in the archives
- [x] Single-file player on Linux opens its window (AppImage in WSL; it said that LibVLC is missing)
- [x] Trimming: rejected, the trimmer warns in hundreds of places; may be tried again with a later .NET version
- [x] Archives run here: win-x64 (server, controller, player), linux-x64 in Debian (server as service, controller)
- [x] Setup: icons for the start menu links
- [x] Setup: the license page holds all included licenses below the MIT license
- [x] Windows setup in the five languages, chosen by the display language of Windows

### Languages and themes

- [x] The device description names the web page (`presentationURL`): Windows offers it by right-click
- [x] `ssdp:byebye` also when the console window is closed; SSDP `max-age` 5 minutes
- [x] A second entry `<name> (Web)` (`Basic:1`) whose double-click opens the page
- [ ] Try the double-click from a second Windows computer
- [x] The web page answers to the computer's name, alone and in the network's domain, `.local`, `.fritz` and
      `.fritz.box`
- [x] A release build keeps only its archives and setups (`publish-release.ps1`)
- [x] A setting for further allowed names (`AllowedNames`: launcher and setup, neither seen on screen; not tried with a
      real domain)
- [x] Every theme also as glass; *As the system* stays the default
- [ ] Glass themes on screen in the player and the launcher; open drop-downs in the windows
- [ ] A screenshot of the glass themes for the README
- [x] Light and dark selectable in all windows and on the web page; a new theme is one line in `Themes.cs`
- [x] Theme settings in Firefox; the player's mini player and full-screen bar in a light and a dark theme (Windows)
- [x] The heading of the log-in dialog was cut off in French and Spanish on a narrow screen
- [x] The setup's own pages in German, French, Spanish and Italian on screen
- [x] The firewall rules of the setup hold on public networks too, for the local subnet only

### Conversion

- [x] Light on the processor by default, a compromise and smaller streams as a setting (`Conversion`)
- [x] The same choice in the web page's settings, per browser
- [x] A real conversion played from a browser in each mode
- [ ] The launcher's list and the setup's page on screen
- [x] Without ffmpeg the web page offers no conversion choice, the launcher neither that nor saving previews
- [x] The setup offers conversion and saved previews only where `ffmpeg.exe` is named (dialog not seen on screen)
- [ ] Try on an Intel N100 (Windows and Linux): load, `-hwaccel auto`, also as a service
- [x] `-hwaccel auto` can be switched off (`SoftwareDecoding`: launcher and setup)
- [x] `-hwaccel auto` checked by the user on an Intel N100 (2027-01-01)
- [x] Hardware encoding (Quick Sync, VA-API): tried once, kept in `encoder.txt`, software as fallback
- [ ] Hardware encoding: the development machine has no Quick Sync; not yet reported for Linux (VA-API).
      Still to see: Linux, also as a service (systemd unit with `SupplementaryGroups=render`), and a conversion from a
      browser; if
      VA-API fails there, try `-low_power 1`

## Test devices

- BubbleUPnP on an Android phone is available for future tests (controller and renderer checks)
- On the network: AudioMaster MR3, DIGITRADIO 143 and Wegavision UHD (renderers); two FRITZ!Box and two MiniDLNA
  servers. An MR3 in standby stopped answering UPnP for some minutes when media was sent to it
