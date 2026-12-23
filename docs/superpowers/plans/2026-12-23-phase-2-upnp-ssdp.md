# Phase 2: Upnp.Ssdp Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans (or superpowers:subagent-driven-development) to implement this plan task by task. Steps use checkbox (`- [ ]`) syntax.

**Goal:** SSDP discovery, listening and publishing on IPv4 and IPv6.

**Architecture:** Pure logic (datagrams, advertisement set, filters, timing) is separate from the sockets, which sit behind one internal interface, so CI tests run without multicast.

**Tech Stack:** C# 14, .NET 10, `System.Net.Sockets`, `Microsoft.Extensions.Logging.Abstractions`, xunit.v3.

**Spec:** [ARCHITECTURE.md](../../../ARCHITECTURE.md) 3.2, 5.1, 7.1; [docs/spikes.md](../../spikes.md) spike B; UDA 1.1 section 1 and Annex A.

## Global Constraints

- Namespace `Upnp.Ssdp`; XML docs on public members; `async` with `CancellationToken`.
- IPv4 `239.255.255.250:1900`. IPv6: listen on `FF02::C`, `FF05::C`, `FF0E::C`; send `FF02::C` from link-local, `FF05::C` from unique local addresses.
- TTL default 2, configurable. `CACHE-CONTROL: max-age=1800`; re-announce at a random interval below half of it.
- Initial set after a random 0-100 ms, sent twice a few hundred ms apart (never more than three times).
- `M-SEARCH`: multicast without valid `MX` is ignored; `MX` capped at 5; unicast is answered within 1 s. Reply after a random delay in `[0, MX]`.
- Only interfaces that are up, not loopback, multicast capable, with private or link-local addresses. Datagrams from outside the receiving subnet are dropped.
- Multicast loopback stays on, so server and player on one host find each other.
- Bad datagrams: `TryParse` returns false and a debug log line. They are **not** recorded in `UpnpDiagnostics` (LAN noise would hide real errors). Socket and interface errors are logged as warnings and recorded in `UpnpDiagnostics.Report`, which becomes public.
- A `SocketException` in a receive loop (Windows `ConnectionReset`, oversized datagram) is reported and the loop continues.
- `BOOTID.UPNP.ORG` starts at Unix seconds. `SEARCHPORT` is optional and not implemented.
- Test cycle: `./build-packages.ps1`, then `dotnet test --solution Upnp.Libraries.slnx`. Tests that use real multicast are `Explicit = true`.

## Review Focus

1. LF-only line ends, odd header casing, missing `CACHE-CONTROL`: accepted.
2. CR or LF inside a value we write (`SERVER`, search target): rejected, no header injection.
3. `LOCATION` that is not HTTP, uses a host name or points outside the receiving subnet: dropped.
4. IPv6 link-local `LOCATION`: gets the scope ID of the receiving interface.
5. Dispose or network change while replies are pending: no exception, byebye still sent.

---

### Task 1: Datagrams and test project

**Files:** `src/Upnp.Ssdp/SsdpDatagram.cs`; `tests/Upnp.Ssdp.Tests/` (add to `Upnp.Libraries.slnx`) with `Samples/*.txt`; `Directory.Packages.props`.

**Interfaces:** `internal sealed record SsdpDatagram(SsdpKind Kind, IReadOnlyDictionary<string,string> Headers)` with `static bool TryParse(ReadOnlySpan<byte>, out SsdpDatagram?)` and `byte[] ToBytes()`; `enum SsdpKind { Search, Notify, Response }`; `InternalsVisibleTo("Upnp.Ssdp.Tests")`.

- [ ] Capture raw datagrams from the LAN (search, response, alive); replace IPs, UDNs and names; record them as captured in `Samples/README.md`.
- [ ] Failing tests: each sample parses; round trip; LF-only and lower-case headers accepted; garbage, over 8 KiB and unknown start line return false; value with CR/LF throws on write.
- [ ] Implement, test, commit `feat(ssdp): datagram parser and writer`.

### Task 2: Interfaces

**Files:** `LocalEndpointInfo.cs`, `NetworkInterfaceProvider.cs`.

**Interfaces:** `record LocalEndpointInfo(IPAddress Address, int PrefixLength, int InterfaceIndex, string InterfaceName) { bool Contains(IPAddress remote); }`; `INetworkInterfaceProvider { IReadOnlyList<LocalEndpointInfo> GetEligibleInterfaces(); event EventHandler? Changed; }`. `Changed` is debounced by 1 s.

- [ ] Failing tests on a pure eligibility function: loopback, down, no multicast, public address rejected; private and link-local accepted; `Contains` for /24 and IPv6 /64.
- [ ] Implement, test, commit `feat(ssdp): network interface provider`.

### Task 3: Sockets and discovery (IPv4)

**Files:** `SsdpChannel.cs` (internal interface, UDP implementation), `SsdpDiscovery.cs`, `SsdpMessages.cs`.

**Interfaces:**

```csharp
public sealed record SsdpMessage(UniqueServiceName Usn, string SearchTarget, Uri Location,
    TimeSpan? MaxAge, string? Server, int? BootId, IPEndPoint Source, LocalEndpointInfo Interface);
public sealed record SsdpNotification(SsdpNotificationKind Kind, UniqueServiceName Usn, string NotificationType,
    Uri? Location, TimeSpan? MaxAge, int? BootId, IPEndPoint Source, LocalEndpointInfo Interface);
public enum SsdpNotificationKind { Alive, ByeBye, Update }
public interface ISsdpDiscovery {
    IAsyncEnumerable<SsdpMessage> SearchAsync(string searchTarget, int mx, CancellationToken ct);
    IAsyncEnumerable<SsdpNotification> ListenAsync(CancellationToken ct); }
```

Search sends from an ephemeral port per interface, twice 200 ms apart, ends after `mx` + 1 s, and yields each USN and location once. The 1900 socket uses `ReuseAddress` and filters on destination address and interface.

- [ ] Failing tests with a fake channel: results mapped and de-duplicated; `mx` clamped to 1..5; bad `LOCATION` and foreign source dropped; each notification kind; a `SocketException` does not end the loop.
- [ ] One explicit test finds real devices.
- [ ] Implement, test, commit `feat(ssdp): discovery and listening`.

### Task 4: Publisher

**Files:** `SsdpPublisher.cs`, `AdvertisementSet.cs`.

**Interfaces:** `record SsdpAdvertisement(IUpnpDevice Device, Func<IPAddress, Uri> Location, int ConfigId, string Server)`; `ISsdpPublisher { Task<IAsyncDisposable> PublishAsync(SsdpAdvertisement ad, CancellationToken ct); }`; disposing sends byebye.

- [ ] Failing tests: a root with one embedded device and two services yields 3 + 2 + 2 NT/USN pairs; required headers present; `LOCATION` follows the sending interface; re-announce interval below 900 s; byebye is sent even if the publish token is cancelled, bounded to 2 s.
- [ ] Implement, test, commit `feat(ssdp): publisher`.

### Task 5: Search replies and ssdp:update

**Files:** `SearchResponder.cs`; extend `SsdpPublisher.cs`.

- [ ] Failing tests: `ssdp:all`, `upnp:rootdevice`, UDN, device and service type each get the right replies, with our matched value as `ST`; the `MX` rules above; response headers include `CACHE-CONTROL`, `DATE`, `EXT`, `LOCATION`, `SERVER`, `ST`, `USN`, `BOOTID`, `CONFIGID`; at most 10 searches per source in 10 s and 64 pending replies.
- [ ] Failing test: an added or changed interface sends `ssdp:update` (old `BOOTID`, larger `NEXTBOOTID`) on unaffected interfaces, then alive with the new `BOOTID` on all; all updates precede the first alive.
- [ ] Implement, test, commit `feat(ssdp): search replies and update`.

### Task 6: IPv6 and phase check

**Files:** extend `SsdpChannel.cs`; `apps/Upnp.App.Controller/Program.cs`; `ARCHITECTURE.md` 5.1; `TODO.md`.

- [ ] Failing tests: group and `HOST` chosen per source address scope; link-local `LOCATION` gets the scope ID.
- [ ] IPv6 socket on `IPv6Any:1900`, IPv6 only, joining all three groups per interface index.
- [ ] Temporary app commands `discover` and `announce` (dummy device) for manual checks.
- [ ] Run tests on Windows and Ubuntu. Check between two machines: announce on one, discover on the other, byebye observed, in both directions.
- [ ] Update `ARCHITECTURE.md` (`FF0E::C`, known limit: unicast `M-SEARCH` to a shared port 1900 may reach another process) and `TODO.md`; commit.

WSL2 runs in NAT mode here, so it is not a second machine. Without one, the phase check stays open in TODO.md.

## Deferred

Fetching descriptions and tracking lost devices (phase 6), DI registration (first consumer), `SEARCHPORT`.
