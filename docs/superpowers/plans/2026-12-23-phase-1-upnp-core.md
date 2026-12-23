# Phase 1: Upnp.Core Implementation Plan

> **For agentic workers:** REQUIRED SUB-SKILL: Use superpowers:executing-plans (or superpowers:subagent-driven-development) to implement this plan task by task. Steps use checkbox (`- [ ]`) syntax.

**Goal:** `Upnp.Core` with the models and serializers for device descriptions, SCPD, SOAP, DIDL-Lite, GENA property sets, LastChange and UPnP errors.

**Architecture:** Immutable records plus one static serializer per XML dialect. Every parser loads through one hardened internal helper (`XmlGuard`) into `XDocument`, which is AOT safe and shorter than hand-written reader loops (interpretation of ARCHITECTURE section 1).

**Tech Stack:** C# 14, .NET 10, `System.Xml.Linq`, xunit.v3 4.0.4. No new packages.

**Spec:** [ARCHITECTURE.md](../../../ARCHITECTURE.md) sections 3.1, 5.3, 5.5, 7.1; [ROADMAP.md](../../../ROADMAP.md) phase 1.

## Global Constraints

- Namespace `Upnp.Core` for all types; `Upnp.Core` gets no package dependencies.
- XML docs on every public member (CS1591 fails the build). `IsAotCompatible`, no reflection.
- Readers: `DtdProcessing.Prohibit`, `XmlResolver = null`, size limit per document kind.
- Size limits: SOAP request 64 KiB; SOAP response and DIDL 4 MiB; description and SCPD 512 KiB; GENA and LastChange 256 KiB; embedded device nesting at most 8.
- Every parse failure (bad XML, DTD, over limit, missing required field) throws `UpnpParseException`. A SOAP fault throws `UpnpException`.
- Description, SCPD, SOAP and GENA writers return `byte[]`, UTF-8 without BOM. DIDL and LastChange writers return `string` without XML declaration.
- Writers drop characters that are not legal in XML.
- Accepted vendor deviations: unknown elements and attributes; missing or wrong namespace (match by local name); surrounding whitespace; empty optional elements (read as null). Malformed XML is not repaired.
- Numbers, dates and durations use the invariant culture.

**Test cycle** (tests consume the package, so always pack first):

```powershell
./build-packages.ps1
dotnet test --solution Upnp.Libraries.slnx
```

A red step is a compile error or a failing assertion; a green step is zero failures and zero warnings.

Records that hold lists compare them by reference. Tests compare structurally (`Assert.Equivalent(expected, actual, strict: true)`) and also assert concrete values, so data lost by the first parse is caught.

## Review Focus

1. A DTD or entity bomb in any input: rejected by every parse entry point.
2. Control characters in a media title: the writer must not throw.
3. Relative URLs such as `/control` on Linux: must stay relative, not become `file:` URIs.
4. Durations over 24 hours, with fractions, or `NOT_IMPLEMENTED`.
5. `&` and `<` in titles when DIDL travels inside SOAP: escaped once per layer, identical after decoding.

---

### Task 1: Real-device samples

**Files:**
- Create: `tests/Upnp.Core.Tests/Samples/<device-kind>/{description,scpd-*,browse-response,lastchange}.xml`
- Create: `tests/Upnp.Core.Tests/Samples/README.md`

- [ ] **Step 1:** With a throwaway scratchpad script: M-SEARCH on the LAN, fetch descriptions and SCPDs, send read-only `Browse` requests, and capture an initial LastChange if a renderer is on.
- [ ] **Step 2:** Replace UDNs, serial numbers, friendly names, IP and MAC addresses and media titles with placeholders. Keep structure, namespaces and vendor elements.
- [ ] **Step 3:** In the README record per sample: device kind, date, "captured" or "hand-written". Never label a hand-written sample as captured.
- [ ] **Step 4:** Verify with `rg -n "192\.168\.|10\.\d+\.|172\.(1[6-9]|2\d|3[01])\." tests/Upnp.Core.Tests/Samples`: no hits.
- [ ] **Step 5:** Commit `test: add device samples`.

Without a suitable device the other tasks proceed with hand-written samples and the roadmap check stays open in TODO.md.

### Task 2: XML guard, names, device description

**Files:**
- Create: `src/Upnp.Core/{XmlGuard,UpnpParseException,UniqueNames,DeviceDescription,DeviceDescriptionSerializer}.cs`
- Test: `tests/Upnp.Core.Tests/{DeviceDescriptionTests,HostileInputTests}.cs`
- Modify: `tests/Upnp.Core.Tests/Upnp.Core.Tests.csproj` (copy `Samples/**` to output)

**Interfaces (produces):**

```csharp
internal static class XmlGuard { static XDocument Load(ReadOnlyMemory<byte> xml, int maxBytes);
    static XDocument Load(string xml, int maxChars); static byte[] ToUtf8(XDocument doc); static string Clean(string value); }
public sealed class UpnpParseException : Exception;            // (string message, Exception? inner = null)
public readonly record struct UniqueDeviceName(string Value);
public readonly record struct UniqueServiceName(UniqueDeviceName Udn, string? Target)
{ static bool TryParse(string text, out UniqueServiceName result); override string ToString(); } // "uuid:x::target"
public sealed record DeviceDescription(DeviceInfo Device, Uri? UrlBase = null, int? ConfigId = null)
{ Uri Resolve(Uri location, Uri url); }                        // base is UrlBase, else location
public sealed record DeviceInfo(UniqueDeviceName Udn, string DeviceType, string FriendlyName,
    string Manufacturer, string ModelName, IReadOnlyList<IconDescription> Icons,
    IReadOnlyList<ServiceReference> Services, IReadOnlyList<DeviceInfo> EmbeddedDevices)
{ string? ModelNumber, ModelDescription, SerialNumber; Uri? ManufacturerUrl, ModelUrl, PresentationUrl; } // init properties
public sealed record IconDescription(string MimeType, int Width, int Height, int Depth, Uri Url);
public sealed record ServiceReference(string ServiceType, string ServiceId, Uri ScpdUrl, Uri ControlUrl, Uri? EventSubUrl);
public static class DeviceDescriptionSerializer
{ static DeviceDescription Read(ReadOnlyMemory<byte> xml); static byte[] Write(DeviceDescription description); }
```

Required on read: `UDN`, `deviceType`, `friendlyName`. `manufacturer` and `modelName` default to `""` (UDA requires them, real devices omit them).

- [ ] **Step 1:** Failing tests:
  - `Reads_each_sample`: `Udn`, `DeviceType`, service count and first `ControlUrl` equal the values in the file.
  - `Round_trip_keeps_everything`: `Assert.Equivalent(Read(sample), Read(Write(Read(sample))), strict: true)`.
  - `Root_relative_url_stays_relative`: for `<controlURL>/control</controlURL>`, `Assert.False(url.IsAbsoluteUri)`; `Resolve(new Uri("http://10.0.0.2:80/d.xml"), url)` equals `http://10.0.0.2/control`.
  - `Missing_udn_throws`, `Over_size_limit_throws`, `Nesting_over_8_throws`: `Assert.Throws<UpnpParseException>`.
  - `HostileInputTests.Dtd_is_rejected`: theory over a delegate list of parsers, `UpnpParseException` for a document with `<!DOCTYPE`. Each later task adds its parser.
- [ ] **Step 2:** Run the test cycle, expect red.
- [ ] **Step 3:** Implement. Parse URLs starting with `/` with `UriKind.Relative`. `ProductInfo` stays.
- [ ] **Step 4:** Test cycle green.
- [ ] **Step 5:** Commit `feat(core): device description model and serializer`.

### Task 3: SCPD

**Files:** Create `src/Upnp.Core/{ServiceDescription,ScpdSerializer}.cs`; test `tests/Upnp.Core.Tests/ScpdTests.cs`.

**Interfaces (produces):**

```csharp
public sealed record ServiceDescription(IReadOnlyList<ActionDescription> Actions, IReadOnlyList<StateVariable> StateVariables);
public sealed record ActionDescription(string Name, IReadOnlyList<ArgumentDescription> Arguments);
public sealed record ArgumentDescription(string Name, ArgumentDirection Direction, string RelatedStateVariable);
public enum ArgumentDirection { In, Out }
public sealed record StateVariable(string Name, string DataType, bool SendEvents, string? DefaultValue,
    IReadOnlyList<string> AllowedValues, AllowedValueRange? Range);
public sealed record AllowedValueRange(string Minimum, string Maximum, string? Step);
public static class ScpdSerializer
{ static ServiceDescription Read(ReadOnlyMemory<byte> xml); static byte[] Write(ServiceDescription description); }
```

- [ ] **Step 1:** Failing tests: `Reads_sample_actions_in_argument_order`; `Round_trip_keeps_everything`; `SendEvents_defaults_to_yes_when_absent` (`Assert.True`); add `ScpdSerializer.Read` to `Dtd_is_rejected`.
- [ ] **Step 2:** Red. **Step 3:** Implement. **Step 4:** Green.
- [ ] **Step 5:** Commit `feat(core): SCPD model and serializer`.

### Task 4: SOAP, errors, device interfaces

**Files:** Create `src/Upnp.Core/{Soap,SoapSerializer,UpnpErrors,IUpnpDevice}.cs`; test `tests/Upnp.Core.Tests/SoapTests.cs`.

**Interfaces (produces):**

```csharp
public sealed record SoapRequest(string ServiceType, string ActionName, IReadOnlyList<KeyValuePair<string, string>> Arguments);
public sealed record SoapResponse(string ServiceType, string ActionName, IReadOnlyList<KeyValuePair<string, string>> Arguments);
public static class SoapSerializer
{ static byte[] WriteRequest(SoapRequest r); static SoapRequest ReadRequest(ReadOnlyMemory<byte> xml);
  static byte[] WriteResponse(SoapResponse r); static SoapResponse ReadResponse(ReadOnlyMemory<byte> xml); // fault => UpnpException
  static byte[] WriteFault(UpnpException error); }
public readonly record struct UpnpErrorCode(int Value);   // int-backed: 701 differs per service
//  static: InvalidAction 401, InvalidArgs 402, ActionFailed 501, ArgumentValueInvalid 600,
//  ArgumentValueOutOfRange 601, OptionalActionNotImplemented 602, NoSuchObject 701, TransitionNotAvailable 701
public class UpnpException(UpnpErrorCode code, string description) : Exception(description) { UpnpErrorCode Code; }
public interface IUpnpDevice { UniqueDeviceName Udn; string DeviceType; string FriendlyName;
    string Manufacturer; string ModelName; IReadOnlyList<IUpnpService> Services; IReadOnlyList<IUpnpDevice> EmbeddedDevices; }
public interface IUpnpService { string ServiceType; string ServiceId; ServiceDescription Description;
    ValueTask<SoapResponse> InvokeAsync(SoapRequest request, CancellationToken ct);
    IReadOnlyDictionary<string, string> GetEventedState(); event EventHandler<StateChangedEventArgs>? StateChanged; }
public sealed class StateChangedEventArgs(IReadOnlyDictionary<string, string> changes) : EventArgs;  // .Changes
```

`Manufacturer` and `ModelName` are additions to ARCHITECTURE 3.1, needed because the host generates the description from `IUpnpDevice`; update that section in this task.

- [ ] **Step 1:** Failing tests:
  - `Request_round_trip_keeps_argument_order`.
  - `Written_request_has_soap_1_1_envelope_and_service_namespace`.
  - `Fault_response_throws_with_code`: `Assert.Equal(701, ex.Code.Value)` and description text.
  - `Request_over_64_KiB_throws`; `Response_of_100_KiB_is_accepted`.
  - `Body_without_action_throws`; add both readers to `Dtd_is_rejected`.
- [ ] **Step 2:** Red. **Step 3:** Implement. **Step 4:** Green.
- [ ] **Step 5:** Commit `feat(core): SOAP serializer, errors and device interfaces`.

### Task 5: ProtocolInfo, durations, DIDL-Lite

**Files:** Create `src/Upnp.Core/{ProtocolInfo,UpnpDuration,Didl,DidlLiteSerializer}.cs`; test `tests/Upnp.Core.Tests/DidlTests.cs`.

**Interfaces (produces):**

```csharp
public readonly record struct ProtocolInfo(string Protocol, string Network, string ContentFormat, string AdditionalInfo)
{ static bool TryParse(string? text, out ProtocolInfo result); override string ToString(); }
public static class UpnpDuration
{ static bool TryParse(string? text, out TimeSpan value); static string Format(TimeSpan value); } // H+:MM:SS[.fff]
public abstract record DidlObject(string Id, string ParentId, string Title, string UpnpClass)
{ string? Creator, Artist, Album, Genre, Date; int? OriginalTrackNumber; Uri? AlbumArtUri; }      // init properties
public sealed record DidlContainer(string Id, string ParentId, string Title, string UpnpClass,
    int? ChildCount = null, bool Searchable = false) : DidlObject(Id, ParentId, Title, UpnpClass);
public sealed record DidlItem(string Id, string ParentId, string Title, string UpnpClass,
    IReadOnlyList<DidlResource> Resources) : DidlObject(Id, ParentId, Title, UpnpClass);
public sealed record DidlResource(Uri Uri, ProtocolInfo ProtocolInfo, long? Size = null, TimeSpan? Duration = null)
{ string? Resolution; }
public static class DidlLiteSerializer
{ static string Write(IEnumerable<DidlObject> objects); static IReadOnlyList<DidlObject> Read(string xml); }
```

Required on read: `id`, `parentID`, `dc:title`, `upnp:class`; an object without them is skipped. A `res` with an unreadable URI or `protocolInfo` is skipped, the object is kept. Written objects carry `restricted="1"`.

- [ ] **Step 1:** Failing tests:
  - `Reads_sample_browse_result` (through `SoapSerializer.ReadResponse`, then `Result`).
  - `Round_trip_keeps_everything`.
  - `Duration_parses`: theory `"0:03:25"`, `"25:00:00"`, `"0:00:01.500"`; `"NOT_IMPLEMENTED"` and `""` return false; `Format(TimeSpan.FromHours(25))` is `"25:00:00"`. Run under culture `de-DE`.
  - `Control_character_in_title_is_dropped`: title `"a\u0001b"` reads back `"ab"`.
  - `Ampersand_title_survives_didl_inside_soap`: title `"A & <B>"` identical after both decodes.
  - `Bad_res_is_skipped`; add `Read` to `Dtd_is_rejected`.
- [ ] **Step 2:** Red. **Step 3:** Implement. **Step 4:** Green.
- [ ] **Step 5:** Commit `feat(core): DIDL-Lite, protocolInfo and durations`.

### Task 6: GENA property set, LastChange, phase check

**Files:** Create `src/Upnp.Core/{GenaPropertySetSerializer,LastChange,LastChangeSerializer}.cs`; test `tests/Upnp.Core.Tests/EventingTests.cs`; modify `TODO.md`.

**Interfaces (produces):**

```csharp
public static class GenaPropertySetSerializer
{ static byte[] Write(IEnumerable<KeyValuePair<string, string>> properties);
  static IReadOnlyDictionary<string, string> Read(ReadOnlyMemory<byte> xml); }
public enum LastChangeKind { AvTransport, RenderingControl }   // .../metadata-1-0/AVT/ and /RCS/
public sealed record LastChange(LastChangeKind Kind, IReadOnlyList<LastChangeVariable> Variables);
public sealed record LastChangeVariable(string Name, string Value, uint InstanceId = 0, string? Channel = null);
public static class LastChangeSerializer
{ static string Write(LastChange change); static LastChange Read(string xml); }
```

- [ ] **Step 1:** Failing tests: `PropertySet_round_trip`; `LastChange_round_trip_keeps_channel` (`Volume`, channel `Master`); `Reads_sample_lastchange`; `LastChange_inside_propertyset_is_identical_after_decoding`; add both readers to `Dtd_is_rejected`.
- [ ] **Step 2:** Red. **Step 3:** Implement. **Step 4:** Green.
- [ ] **Step 5:** Run the test cycle on Ubuntu (WSL) too: zero failures.
- [ ] **Step 6:** Update TODO.md and commit `feat(core): eventing serializers`.

## Deferred

SSDP messages (phase 2), HTTP headers (phase 3), SCPD-based argument validation and dispatch, `X_DLNADOC` (phase 4), Browse and Search types (phase 5).
