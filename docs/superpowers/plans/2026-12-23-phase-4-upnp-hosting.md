# Phase 4: Upnp.Hosting Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans to implement this plan task-by-task.
> Steps use checkbox (`- [ ]`) syntax for tracking.

**Goal:** Put an `IUpnpDevice` on the network: descriptions, SSDP, SOAP dispatch and GENA eventing.

**Architecture:** One `UpnpWebServer` per local address, so an address change touches only that server. The host
drives the SSDP publisher through its own `INetworkInterfaceProvider`, which changes only after the servers listen.
Subscriptions live in the host and survive address changes.

**Tech Stack:** .NET 10, `Upnp.Core`, `Upnp.Ssdp`, `Upnp.WebServer`, xunit.v3.

**Spec:** [ARCHITECTURE.md](../../../ARCHITECTURE.md) 3.4, 5.1, 5.3, 5.5, 7.1; UDA 1.1 sections 2, 3 and 4.

## Global Constraints

- General UPnP functionality lives in the NuGet libraries; apps add only application logic and UI.
- Namespace `Upnp.Hosting`. AOT compatible, warnings are errors, public members documented.
- `LOCATION` lookup never throws; it ignores the zone and keeps entries for removed addresses.
- `configId`: stable hash (not `GetHashCode`) of the generated documents, 0 to 16777215, same value in SSDP.
- SOAP: unknown service, wrong service type or unknown action 401; missing in-argument 402. Arguments are matched by
  name and passed in SCPD order; the reply uses the hosted service's type and SCPD order; a missing out argument 501.
- GENA: always grant 1800 s; at most 128 subscriptions, 32 per source address (503 beyond); at most 3 callbacks each.
- Initial event is `SEQ: 0` with all evented variables, sent after the SUBSCRIBE response. Only `SendEvents`
  variables are sent. Queued events are not merged; the queue holds 100, `SEQ` is assigned on queuing, so a dropped
  event shows as a gap. `SEQ` wraps to 1.
- No lock is held while calling into a service. A `StateChanged` handler only queues.
- Event delivery: no redirects, no proxy, no cookies, response body not read, 30 s per message, from the address the
  subscription arrived on, to the subscriber's address (with its zone). A failed delivery keeps the subscription.
- One sequential loop handles start, address changes and stop. Stop order: byebye, servers, subscriptions, handlers.
- Tests use a fake interface provider with 127.0.0.1/8, a fake publisher and real HTTP; nothing goes to the LAN.
  Every task starts with a failing run. One commit per task on `master`.

## Review Focus

1. A dead or slow subscriber delays neither other subscribers nor the code raising `StateChanged`.
2. Unsubscribe or expiry while a `NOTIFY` is in flight: no exception, nothing sent afterwards.
3. An address change while a transfer runs on another address: the transfer continues, SIDs stay valid.
4. No network at start: `StartAsync` succeeds and announces later. An address that cannot be bound yet is reported,
   not announced, and retried after 5 s.
5. `InvokeAsync` or `GetEventedState` throws, or `StateChanged` fires during start or dispose: the host keeps running.

---

### Task 1: Core changes and descriptions

**Files:**
- Modify: `src/Upnp.Ssdp/NetworkInterfaceProvider.cs` (IPv6 /128 becomes /64), `src/Upnp.Core/IUpnpDevice.cs`
- Create: `src/Upnp.Hosting/DeviceDocuments.cs`, `src/Upnp.Hosting/DeviceIdentity.cs`,
  `tests/Upnp.Hosting.Tests/DocumentTests.cs` (+ csproj, `.slnx`)

**Interfaces (produces):**

```csharp
ValueTask<SoapResponse> IUpnpService.InvokeAsync(SoapRequest request, Uri baseUrl, CancellationToken ct);
internal sealed class DeviceDocuments {                      // built once from the device tree
    DeviceDocuments(IUpnpDevice device);
    string BasePath { get; }                                  // from the UDN, URL-safe
    int ConfigId { get; }
    IReadOnlyList<IUpnpService> Services { get; }             // index = service key, whole tree
    bool TryGet(string path, out ReadOnlyMemory<byte> xml); } // description.xml, scpd/{key}.xml
```

```csharp
public static class DeviceIdentity {   // generated once, then read from {directory}/{name}.udn
    static UniqueDeviceName LoadOrCreate(string name, string? directory = null); } // default: per-user app data
```

`baseUrl` is the device's URL on the interface the request arrived on, so a later service can build media links.
URLs in the description are root-relative (`/{base}/control/{key}`).

- [ ] **Step 1: Failing tests:** `Unique_local_128_is_widened`, `Description_lists_the_whole_device_tree`,
  `Service_urls_are_distinct_for_repeated_service_ids`, `Scpd_matches_the_service_description`,
  `Config_id_is_stable_and_follows_the_content`, `Udn_is_created_once_and_read_again`, `Unreadable_udn_file_is_replaced`,
  `Name_with_path_characters_is_refused`.
- [ ] **Step 2:** Run, see them fail.
- [ ] **Step 3: Implement** with `DeviceDescriptionSerializer.Write` and `ScpdSerializer.Write`.
- [ ] **Step 4:** All tests pass.
- [ ] **Step 5:** Commit `feat(hosting): device documents`.

### Task 2: SOAP dispatch

**Files:** Create `src/Upnp.Hosting/ActionDispatcher.cs`; test `tests/Upnp.Hosting.Tests/DispatchTests.cs`.

**Interfaces:** `internal sealed class ActionDispatcher(DeviceDocuments documents, Uri baseUrl) : ISoapActionHandler`.

- [ ] **Step 1: Failing tests:** `Arguments_arrive_in_scpd_order`, `Reply_uses_own_type_and_order`,
  `Unknown_service_type_or_action_is_401`, `Missing_argument_is_402`, `Missing_out_argument_is_501`,
  `Service_gets_the_base_url`, `Upnp_error_is_passed_on`.
- [ ] **Step 2:** Run, see them fail.
- [ ] **Step 3: Implement.**
- [ ] **Step 4:** Run, pass.
- [ ] **Step 5:** Commit `feat(hosting): action dispatch`.

### Task 3: GENA publisher

**Files:** Create `src/Upnp.Hosting/{Subscriptions,EventSender}.cs`; test `tests/Upnp.Hosting.Tests/EventTests.cs`.

**Interfaces:** `internal sealed class Subscriptions(DeviceDocuments documents, TimeProvider time, ...)
: IEventSubscriptionHandler, IAsyncDisposable`, with `void Publish(int serviceKey, IReadOnlyDictionary<string,string> changes)`.

- [ ] **Step 1: Failing tests:** `Subscribe_sends_the_initial_event_first`, `Changes_are_notified_in_order`,
  `Change_before_the_initial_event_follows_it`, `Renew_extends`, `Unsubscribe_stops_events`,
  `Expired_subscription_is_gone`, `Foreign_callback_is_refused` (through the web server),
  `Redirect_is_not_followed`, `Slow_subscriber_does_not_block_others`, `Second_callback_is_tried`,
  `Overflow_leaves_a_sequence_gap`, `Sequence_wraps_to_1`, `Too_many_subscriptions_are_503`,
  `Variables_without_events_are_not_sent`.
- [ ] **Step 2:** Run, see them fail.
- [ ] **Step 3: Implement.** One bounded queue and one sender task per subscription; a shared `SocketsHttpHandler`
  whose `ConnectCallback` binds the local address and connects to the subscriber's address.
- [ ] **Step 4:** Run, pass.
- [ ] **Step 5:** Commit `feat(hosting): eventing`.

### Task 4: Host and address changes

**Files:** Create `src/Upnp.Hosting/{UpnpDeviceHost,HostInterfaces,ServiceCollectionExtensions}.cs`;
test `tests/Upnp.Hosting.Tests/HostTests.cs`. Modify `Directory.Packages.props`
(`Microsoft.Extensions.DependencyInjection.Abstractions`).

**Interfaces (produces):**

```csharp
public sealed record UpnpDeviceHostOptions { string Server; int Port; int Ttl; }
public interface IUpnpDeviceHost { Task<IAsyncDisposable> StartAsync(IUpnpDevice device, CancellationToken ct); }
public UpnpDeviceHost(INetworkInterfaceProvider interfaces, UpnpDeviceHostOptions? options = null, ILoggerFactory? logging = null)
services.AddUpnpDeviceHost(Action<UpnpDeviceHostOptions>? configure = null);
```

- [ ] **Step 1: Failing tests:** `Announced_location_serves_the_description`, `Action_and_events_work_end_to_end`,
  `New_address_is_announced_after_its_server_listens`, `Open_stream_survives_an_unrelated_change`,
  `Removed_address_stops_listening`, `No_network_at_start_is_not_an_error`, `Dispose_sends_byebye_before_closing`,
  `Dispose_during_a_change_ends_cleanly`, `Registration_resolves_the_host`.
- [ ] **Step 2:** Run, see them fail.
- [ ] **Step 3: Implement.** Forward every provider change to the publisher, after the servers are updated. Map routes
  before each server starts.
- [ ] **Step 4:** Run, pass.
- [ ] **Step 5:** Commit `feat(hosting): device host`.

### Task 5: Check command, docs, phase check

- [ ] **Step 1:** Replace `announce` in `apps/Upnp.App.Controller` by `host [seconds]`: a `BinaryLight:1` with
  `SwitchPower:1` (`SetTarget`, `GetTarget`, `GetStatus`, evented `Status`), toggling every 10 s.
- [ ] **Step 2:** ARCHITECTURE 3.1, 3.4: new signature, one server per address, `DeviceIdentity`, no `o.Interfaces`, limits above.
- [ ] **Step 3:** Tests on Windows and Ubuntu (WSL).
- [ ] **Step 4:** Third-party control point: try `UPnP.UPnPDeviceFinder` on Windows (find, call, event), and
  `gupnp-universal-cp` on the Debian machine with the user. If Windows blocks incoming TCP, host on Debian.
- [ ] **Step 5:** One fresh reviewer over the range; fix Critical and Important findings test-first; update TODO.md.
