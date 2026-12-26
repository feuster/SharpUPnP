# Roadmap

Each phase ends with a check that must pass before the next one starts. Design: [ARCHITECTURE.md](ARCHITECTURE.md).
A detailed task plan is written at the start of each phase.

## Phase 0: Skeleton and risk spikes

- `global.json`, `nuget.config`, `Directory.Build.props`, `Directory.Packages.props`, both solutions, build scripts,
  `LICENSE`, `.gitignore`, `.gitattributes` (LF for `*.sh`), CI for Windows and Linux.
- Empty projects for all seven libraries, one dummy app referencing a packed package.
- Spike A: Avalonia 11.3 + `LibVLCSharp.Avalonia` plays video on Windows x64 and Linux (X11/XWayland); ARM64 if hardware exists.
- Spike B: multicast send/receive with port 1900 shared, on Windows and Linux.

**Check:** clean clone, run the build script, build the apps solution, on both OSes. Both spikes documented;
if spike A fails, revise ARCHITECTURE section 6.2 before going on.

## Phase 1: Upnp.Core

Models, serializers for descriptions, SCPD, SOAP, DIDL-Lite, LastChange, errors.

**Check:** round-trip tests with samples captured from real devices; DTD input is rejected.

## Phase 2: Upnp.Ssdp

Parser, discovery, publisher, interface handling, IPv4 then IPv6.

**Check:** parser tests; publish on one machine and discover from another (Windows and Linux); byebye observed.

## Phase 3: Upnp.WebServer

Kestrel host, routes, range streaming, DLNA headers, request validation.

**Check:** tests for 200, 206, 416, HEAD, oversized body, foreign Host header, unknown resource ID.

## Phase 4: Upnp.Hosting

Device host, description generation, SOAP dispatch, GENA publisher.

**Check:** a dummy device appears in a third-party control point; subscribe, notify, renew, unsubscribe tests;
a foreign CALLBACK URL is refused.

## Phase 5: Upnp.Server and MediaServer app

ContentDirectory, ConnectionManager, library scanning, Windows Service and systemd.

**Check:** VLC or Kodi browse the server, play a file and seek.

## Phase 6: Upnp.Controller and Controller app

Control point, typed clients, event subscriber, Spectre.Console UI.

**Check:** browse our server and a third-party server; drive a third-party renderer.

## Phase 7: Upnp.Client

AVTransport, RenderingControl, state machine, `NullPlaybackBackend`.

**Check:** state machine tests; our controller and Kodi or VLC control the headless renderer end to end.

## Phase 8: MediaPlayer app

LibVLC backend, MVVM views, mini player, log drawer.

**Check:** play from our server via our controller; UI actions show up as events on the controller, on both OSes.

## Phase 9: Hardening and release 1.0

Security review of ARCHITECTURE section 7.1, interop matrix with real devices, IPv6, self-contained publishes for six
RIDs, license notices, user documentation.

**Check:** full test run on Windows and Linux; interop matrix recorded; no open high-severity findings.

Released as 1.0.0 on 2026-12-26; the interop matrix was not written down.
