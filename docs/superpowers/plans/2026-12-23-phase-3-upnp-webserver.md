# Phase 3: Upnp.WebServer Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task.
> Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** The HTTP side of a UPnP device and of a control point's event callback: descriptions, SOAP, GENA requests
and media streaming.

**Architecture:** One embedded Kestrel without endpoint routing. A single request handler checks source and `Host`,
finds the route by base path in a thread-safe table and calls the matching endpoint. The server knows HTTP only;
meaning lives in the handler interfaces.

**Tech Stack:** .NET 10, `Microsoft.AspNetCore.App` (Kestrel), `Upnp.Core`, xunit.v3.

**Spec:** [ARCHITECTURE.md](../../../ARCHITECTURE.md) 3.3, 5.2, 5.3, 5.5, 7.1; UDA 1.1 sections 3 and 4.

## Global Constraints

- Namespace `Upnp.WebServer`; depends on `Upnp.Core` only. AOT compatible, warnings are errors, public members documented.
- HTTP/1.1 only. `Server` header is the caller's UPnP string (`OS/version UPnP/1.1 product/version`), never "Kestrel".
- Only private, link-local or loopback addresses may be listened on; anything else makes `StartAsync` throw.
- A request whose source is in none of the configured subnets gets 403. `Host` must be one of our own IP literals
  with our port (zone ignored), else 403.
- Unknown path 404, known path with wrong method 405.
- Body limits: control 64 KiB, callback 256 KiB, else 413 (also for chunked bodies). Concurrent connections: 200.
- Changed after review: a source outside the subnets is dropped when it connects (no 403); 64 connections per source.
- Client aborts are not errors. Handler exceptions go to `UpnpDiagnostics.Report`; parser errors are already reported
  by `Upnp.Core` and are not reported again.
- The embedded host must not read the application's configuration or environment and must not handle Ctrl+C.
- Tests use real Kestrel on loopback, against the packed package. Every task starts with a failing test run.
- Commit per task on `master`, ending with the attribution line.

## Review Focus

1. A renderer pauses and stops reading for minutes: the media response stays open (no minimum data rate for media).
2. A player seeks by dropping the connection mid-transfer: the stream is disposed, nothing lands in `UpnpDiagnostics`.
3. `Host` for a link-local address with or without zone, as `SsdpDiscovery` builds such URLs: accepted.
4. `SOAPACTION` without quotes: accepted; for another service type or action than the body: fault 401.
5. A route is removed or the server disposed while a transfer runs: disposal returns within 3 s.

---

### Task 1: Server, routes and request checks

**Files:**
- Create: `src/Upnp.Core/LocalSubnet.cs`; `src/Upnp.WebServer/{UpnpWebServer,UpnpRoutes,RequestGuard}.cs`
- Modify: `src/Upnp.Ssdp/LocalEndpointInfo.cs` (use `LocalSubnet`), `Upnp.Libraries.slnx`, `Upnp.WebServer.csproj`
- Test: `tests/Upnp.WebServer.Tests/ServerTests.cs`

**Interfaces (produces):**

```csharp
namespace Upnp.Core;      public sealed record LocalSubnet(IPAddress Address, int PrefixLength) { public bool Contains(IPAddress other); }
namespace Upnp.WebServer;
public sealed record UpnpWebServerOptions { string Server; int Port = 0; }
public interface IUpnpWebServer : IAsyncDisposable {
    Task StartAsync(IReadOnlyList<LocalSubnet> addresses, CancellationToken ct);   // once
    IReadOnlyList<Uri> BaseAddresses { get; }                                     // one per address, own port each
    Uri? BaseAddressFor(IPAddress local);                                          // ignores the zone
    IDisposable Map(UpnpRoutes routes); }                                          // duplicate BasePath throws
public sealed record UpnpRoutes(string BasePath, IDescriptionProvider? Descriptions = null,
    ISoapActionHandler? Actions = null, IEventSubscriptionHandler? Subscriptions = null,
    IEventNotificationSink? Notifications = null, IMediaResourceProvider? Media = null,
    IMediaResourceProvider? Art = null);
public interface IDescriptionProvider { bool TryGet(string path, IPAddress localAddress, out ReadOnlyMemory<byte> xml); }
public UpnpWebServer(UpnpWebServerOptions options, ILogger<UpnpWebServer>? logger = null)
```

`path` is relative to the base path: `description.xml` or `scpd/{service}.xml`.

- [ ] **Step 1: Write failing tests**, server started with `new LocalSubnet(IPAddress.Loopback, 8)`:
  `Description_is_served` (200, `text/xml; charset="utf-8"`, own `Server` header), `Head_returns_headers_only`,
  `Unknown_path_is_404`, `Wrong_method_is_405`, `Foreign_host_header_is_403`, `Source_outside_the_subnets_is_403`
  (subnet `127.0.0.1/32`, client bound to `127.0.0.2`), `Zone_in_the_host_header_is_ignored` (unit test of the guard),
  `Public_address_is_refused`, `Duplicate_base_path_throws`, `Disposed_route_is_gone`,
  `Application_configuration_is_ignored` (`ASPNETCORE_URLS` set, addresses unchanged).
- [ ] **Step 2:** `./build-packages.ps1; dotnet test --solution Upnp.Libraries.slnx` fails to compile.
- [ ] **Step 3: Implement.** `WebApplication.CreateEmptyBuilder` + `UseKestrelCore` + a no-op `IHostLifetime`,
  one `app.Run` delegate. `LocalEndpointInfo.Contains` delegates to `LocalSubnet`.
- [ ] **Step 4:** All tests pass, SSDP tests unchanged.
- [ ] **Step 5:** Commit `feat(web): server, routes and request checks`.

### Task 2: SOAP control

**Files:** Create `src/Upnp.WebServer/SoapEndpoint.cs`; test `tests/Upnp.WebServer.Tests/SoapTests.cs`.

**Interfaces:**
- Consumes: `SoapSerializer.ReadRequest/WriteResponse/WriteFault`, `UpnpException`, routes from Task 1.
- Produces: `public interface ISoapActionHandler { ValueTask<SoapResponse> HandleAsync(string service, SoapRequest request, CancellationToken ct); }`
  (`service` is the last segment of `/control/{service}`).

- [ ] **Step 1: Failing tests:** `Action_returns_response` (200, `EXT` header), `Upnp_error_returns_500_fault`
  (code 701 in body), `Other_exception_returns_501_without_details`, `Malformed_body_is_400`,
  `Missing_soapaction_is_401_fault`, `Mismatching_soapaction_is_401_fault`, `Unquoted_soapaction_is_accepted`,
  `Oversized_body_is_413`, `Oversized_chunked_body_is_413`, `Client_abort_is_not_reported`.
- [ ] **Step 2:** Run, see them fail.
- [ ] **Step 3: Implement.** Faults are HTTP 500 with `SoapSerializer.WriteFault`.
- [ ] **Step 4:** Run, pass.
- [ ] **Step 5:** Commit `feat(web): SOAP control`.

### Task 3: GENA requests

**Files:** Create `src/Upnp.WebServer/GenaEndpoint.cs`; test `tests/Upnp.WebServer.Tests/GenaTests.cs`.

**Interfaces (produces):**

```csharp
public sealed record SubscribeRequest(string Service, IReadOnlyList<Uri> Callbacks, TimeSpan? Timeout, IPAddress RemoteAddress, IPAddress LocalAddress);
public sealed record SubscriptionResult(string Sid, TimeSpan Timeout, Action? ResponseSent = null);
public interface IEventSubscriptionHandler {
    SubscriptionResult? Subscribe(SubscribeRequest request);                  // null => 503
    SubscriptionResult? Renew(string service, string sid, TimeSpan? timeout); // null => 412
    bool Unsubscribe(string service, string sid); }                           // false => 412
public sealed record GenaNotification(string Token, string Sid, uint Sequence,
    IReadOnlyDictionary<string, string> Properties, IPAddress RemoteAddress);
public interface IEventNotificationSink { ValueTask<bool> OnNotifyAsync(GenaNotification n, CancellationToken ct); } // false => 412
```

Status rules (UDA 1.1 tables 4-4 to 4-6): `SID` together with `NT` or `CALLBACK` 400; `CALLBACK` missing or without a
usable HTTP URL, `NT` not `upnp:event`, or missing/unknown `SID` 412. A callback is usable only if it is `http`, an IP
literal and equal to the sender's address (CallStranger); others are dropped from the list.
`TIMEOUT: Second-N` gives N seconds; missing, `infinite` or unreadable gives null.
`NOTIFY`: missing `NT`, `NTS` or `SEQ` 400; wrong `NT`/`NTS` or missing `SID` 412; bad body 400.

- [ ] **Step 1: Failing tests:** `Subscribe_returns_sid_and_timeout`, `Response_sent_runs_after_the_response`,
  `Foreign_callback_is_412`, `Missing_callback_or_wrong_nt_is_412`, `Sid_with_nt_is_400`, `Renew_passes_the_timeout`,
  `Unknown_sid_is_412`, `Unsubscribe_is_200`, `Full_handler_is_503`, `Notify_delivers_properties`,
  `Notify_for_unknown_sid_is_412`, `Notify_without_seq_is_400`, `Oversized_notify_is_413`.
- [ ] **Step 2:** Run, see them fail.
- [ ] **Step 3: Implement.** `ResponseSent` via `Response.OnCompleted`.
- [ ] **Step 4:** Run, pass.
- [ ] **Step 5:** Commit `feat(web): event subscriptions and notifications`.

### Task 4: Media streaming

**Files:** Create `src/Upnp.WebServer/{MediaEndpoint,DlnaHeaders}.cs`; test `tests/Upnp.WebServer.Tests/MediaTests.cs`.

**Interfaces (produces):**

```csharp
public sealed record MediaResource(Stream Content, string MimeType, DateTimeOffset? LastModified = null); // server disposes Content
public interface IMediaResourceProvider { ValueTask<MediaResource?> GetAsync(string resourceId, CancellationToken ct); }
public static class DlnaHeaders { public static string ContentFeatures(string mimeType); public static string TransferMode(string mimeType); }
```

`ContentFeatures`: `DLNA.ORG_OP=01;DLNA.ORG_CI=0;DLNA.ORG_FLAGS=` then `01700000000000000000000000000000`, for
`image/*` `00F00000000000000000000000000000` (as MiniDLNA sends). `TransferMode`: `Interactive` for images, else
`Streaming`. `contentFeatures.dlna.org` is sent only for `getcontentFeatures.dlna.org: 1`; `transferMode.dlna.org`
always.

- [ ] **Step 1: Failing tests:** `Get_returns_200_with_accept_ranges`, `Range_returns_206`,
  `Range_beyond_the_end_is_416`, `Head_returns_length_without_body`, `Unknown_resource_is_404`,
  `Art_uses_its_own_provider`, `Content_features_only_on_request`, `Images_are_interactive`,
  `Stream_is_disposed_after_client_abort`, `Dispose_does_not_wait_for_a_stalled_download`,
  `Media_has_no_minimum_data_rate` (the request feature is null).
- [ ] **Step 2:** Run, see them fail.
- [ ] **Step 3: Implement** with `Results.File(..., enableRangeProcessing: true)` or `Results.Stream`; clear
  `IHttpMinResponseDataRateFeature` for media and art; shutdown limited to 2 s.
- [ ] **Step 4:** Run, pass.
- [ ] **Step 5:** Commit `feat(web): media streaming`.

### Task 5: Docs and phase check

- [ ] **Step 1:** ARCHITECTURE 3.3 and 5.2: the signatures above, image flags, "a server is fixed after start; on a
  network change its owner replaces it".
- [ ] **Step 2:** Run the tests on Windows and in Ubuntu (WSL). Expected: all pass.
- [ ] **Step 3:** Roadmap check by name: 200 `Get_returns_200_with_accept_ranges`, 206 `Range_returns_206`,
  416 `Range_beyond_the_end_is_416`, HEAD `Head_returns_length_without_body`, oversized body `Oversized_body_is_413`,
  foreign Host `Foreign_host_header_is_403`, unknown resource `Unknown_resource_is_404`.
- [ ] **Step 4:** Update TODO.md, commit `docs: phase 3`.
- [ ] **Step 5:** One fresh reviewer over the whole range; fix Critical and Important findings test-first.
