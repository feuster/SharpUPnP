# Phase 6: Upnp.Controller and Controller app

> **For agentic workers:** REQUIRED SUB-SKILL: superpowers:executing-plans.

**Goal:** A control point that finds devices, browses media servers and drives renderers, with a CLI.

**Architecture:** `Upnp.Controller` builds on `Upnp.Ssdp` (discovery), `Upnp.Core` (XML, SOAP) and `Upnp.WebServer`
(callback listener). The app holds only the user interface.

**Spec:** ARCHITECTURE.md 3.7, 5.3, 5.5, 6.3, 7.1.

## Global Constraints

- General UPnP functionality lives in the NuGet library; the app only reads input and prints.
- Everything from a device is untrusted. Only `http`/`https` URLs on the same host as the description are fetched or
  called; no redirects are followed; no proxy is used.
- Reply limits: description 256 KiB, SOAP 4 MiB, events 256 KiB. Every request has a 10 s timeout.
- A missing or broken value in a reply does not end the program; a UPnP fault becomes `UpnpException` with its code.
- AOT compatible, warnings are errors, tests generate their own data and use loopback only.

## Review Focus

1. A description pointing control or event URLs at another host: refused.
2. A server that returns fewer objects than `NumberReturned`, or `TotalMatches` 0: paging ends.
3. A device that vanishes mid-session: a clear error, the CLI stays usable.
4. A renderer that answers `NOT_IMPLEMENTED` or omits durations and positions: shown as unknown.
5. A subscription that the device forgot (412 on renewal): subscribed again.

### Task 1: Connect to a device and invoke actions

**Files:** `src/Upnp.Controller/{ControlPoint,RemoteDevice,DeviceHttp}.cs`; `tests/Upnp.Controller.Tests/ConnectTests.cs`

**Produces:**
`Task<RemoteDevice> ConnectAsync(Uri location, CancellationToken ct)`;
`RemoteDevice(DeviceDescription Description, Uri Location)` with `RemoteService? Service(string serviceType)`
(embedded devices included; a higher version satisfies a lower one);
`RemoteService.InvokeAsync(string action, IReadOnlyList<KeyValuePair<string,string>> arguments, CancellationToken ct)`.

**Tests** (against our own hosted media server on loopback): connect and invoke; UPnP fault keeps its code; foreign,
`file:` and redirecting URLs are refused; oversized and broken documents throw; unreachable device throws in time.

### Task 2: Typed clients

**Files:** `src/Upnp.Controller/{ContentDirectoryClient,AVTransportClient,RenderingControlClient}.cs`;
tests `ClientTests.cs`

**Produces:** the interfaces of ARCHITECTURE 3.7. `BrowseAsync` returns objects, `NumberReturned`, `TotalMatches` and
`UpdateId`; `BrowseAllAsync` pages by `NumberReturned` and stops at 0. `AVTransportClient.SetUriAsync` sends the
item's DIDL-Lite. Times are `TimeSpan?`, null for `NOT_IMPLEMENTED`. Volume is clamped to 0..100.

**Tests:** browse, search and paging against our server; transport and volume against a fake renderer device.

### Task 3: Watching devices

**Files:** `src/Upnp.Controller/DeviceWatcher.cs`; tests `WatchTests.cs`

**Produces:** `IAsyncEnumerable<DeviceEvent> WatchAsync(CancellationToken ct)` with found, updated (new location or
boot id) and lost (byebye or max-age), one entry per root UDN, at most 256 devices.

**Tests** with a fake `ISsdpDiscovery` and short max-age.

### Task 4: Event subscriptions

**Files:** `src/Upnp.Controller/EventSubscriber.cs`; tests `EventTests.cs`

**Produces:** `IAsyncEnumerable<ServiceEvent> SubscribeAsync(RemoteService service, CancellationToken ct)`: callback
listener on the local address that reaches the device, unguessable token, renewal at half the timeout, new
subscription after 412, UNSUBSCRIBE when the loop ends. `LastChange` values are decoded.

**Tests** against hosted devices: initial and later events, renewal with a short timeout, unsubscribe, bounded queue.

### Task 5: App, registration and phase check

**Files:** `src/Upnp.Controller/ServiceCollectionExtensions.cs`; `apps/Upnp.App.Controller/` (replaces the temporary
check tool), `README.md`; ARCHITECTURE.md, TODO.md.

**App:** Spectre.Console 0.57.2. Interactive: choose server and renderer, browse with paging, play, pause, seek,
volume. Commands for scripts: `discover`, `browse <location> [id]`, `play <renderer> <server> <id>`,
`pause|stop <renderer>`, `volume <renderer> [0-100]`. Names from the network are escaped before printing.

**Check:** browse our server and a third-party server; drive a third-party renderer. Then one final review.
