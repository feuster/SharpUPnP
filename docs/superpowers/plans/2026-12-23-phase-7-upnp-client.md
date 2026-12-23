# Phase 7: Upnp.Client (MediaRenderer)

> **For agentic workers:** REQUIRED SUB-SKILL: superpowers:executing-plans.

**Goal:** A MediaRenderer:1 device that control points drive, with playback behind an interface.

**Architecture:** `Upnp.Client` builds on `Upnp.Core` and `Upnp.Hosting`. One `MediaRendererControl` owns the state;
SOAP services and a local user interface both go through it. Playback is an `IMediaPlaybackBackend`.

**Spec:** ARCHITECTURE.md 3.6, 5.4, 5.5, 7.1; UPnP AVTransport:1 and RenderingControl:1.

## Global Constraints

- General UPnP functionality lives in the NuGet library; no LibVLC or UI dependency.
- Only `http`/`https` URIs are accepted (error 716); `InstanceID` is 0 only (718 / 702).
- Commands run one after another through one channel, from SOAP and local calls alike.
- Only `LastChange` is evented, at most once per 200 ms; position is not evented.
- Metadata from a controller is untrusted: size-limited, unreadable metadata is ignored, the URI still loads.
- AOT compatible, warnings are errors, tests use loopback and generated data only.

## Review Focus

1. A command in a state that does not allow it: error 701, state unchanged.
2. A backend that fails or never returns: the renderer reports the error state and accepts the next command.
3. Stop or a new URI while loading: the old load is cancelled and cannot overwrite the new state.
4. Bad URI, huge or broken metadata, seek past the end, volume outside 0..100: refused or bounded.
5. A track ending by itself: state STOPPED and controllers are told.

### Task 1: Control, state machine, NullPlaybackBackend

**Files:** `src/Upnp.Client/{IMediaPlaybackBackend,NullPlaybackBackend,MediaRendererControl,RendererState}.cs`;
tests `tests/Upnp.Client.Tests/ControlTests.cs`

**Produces:** the interfaces of ARCHITECTURE 3.6. `RendererState(TransportState, Uri?, DidlItem?, TimeSpan? Duration,
int Volume, bool Mute, bool Failed)`. `NullPlaybackBackend` advances a clock and ends after the known duration.

**Tests:** every legal and illegal transition; serialized concurrent commands; cancelled load; failing backend; end of
track; volume and seek limits.

### Task 2: AVTransport:1

**Files:** `src/Upnp.Client/{AVTransportService,LastChangeQueue}.cs`; tests `TransportTests.cs`

**Produces:** all required actions of 5.4 plus `Pause` and `GetCurrentTransportActions`; `Seek` with `REL_TIME` and
`TRACK_NR`; `Next`/`Previous` answer 701 (one track); errors 701, 710, 711, 716, 718. Unknown values are
`NOT_IMPLEMENTED` as the spec says.

**Tests:** actions and error codes; LastChange content, moderation and full initial state.

### Task 3: RenderingControl:1, ConnectionManager:1, device and registration

**Files:** `src/Upnp.Client/{RenderingControlService,RendererConnectionManager,MediaRendererDevice,
ServiceCollectionExtensions}.cs`; tests `DeviceTests.cs`

**Produces:** `ListPresets`, `SelectPreset` (FactoryDefaults), volume and mute on channel `Master`; `Sink` lists the
backend's protocols. `services.AddUpnpMediaRenderer<TBackend>(o => o.FriendlyName = "...")`, device ID stored as
`mediarenderer`.

**Tests:** end to end on loopback with `Upnp.Controller`: play, pause, seek, volume, events.

### Task 4: Phase check

A temporary headless host in the session scratchpad (not in the repository; the player app of phase 8 is the real
one) runs the renderer on the LAN. Our controller drives it; the user checks with Kodi or VLC. ARCHITECTURE.md and
TODO.md are updated, tests run on Windows and Ubuntu, then one final review.
