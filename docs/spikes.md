# Phase 0 results (2026-12-23)

Test systems: Windows 11 x64 (SDK 10.0.405), Ubuntu 26.04 x64 under WSL2 with WSLg (SDK 10.0.405).
Spike code was throwaway and is not part of the repository.

## Skeleton

| Check | Windows | Ubuntu |
|---|---|---|
| Pack script, tests, apps build, app run from a clean copy of the files | pass | pass |
| Changed `Upnp.Core` with the same version reaches the app after the script | pass | not run |
| Failing `dotnet pack` stops the script with a non-zero exit code | pass (`.ps1`, and `.sh` in Git Bash) | not run |

"Clean copy" means all tracked and untracked, non-ignored files copied to a new folder; nothing is committed yet.
The CI workflow has never run.

## Spike A: video with Avalonia 11.3.24 and LibVLCSharp.Avalonia 3.10.2

| Observation | Windows x64 | Ubuntu (WSLg) |
|---|---|---|
| Playback time advances, one video output, frame visible in a screenshot | pass | pass |
| LibVLC source | `VideoLAN.LibVLC.Windows` 3.0.24 (from the package folder) | system `libvlc.so.5` 3.0.23 |
| Sibling control drawn over `VideoView` | hidden | not visible |
| Control placed in `VideoView.Content` | visible | unknown: it lives in its own window, which the capture did not include |

- Ubuntu packages installed for this: `libvlc5`, `vlc-plugin-base`, `vlc-plugin-video-output`, `libice6`, `libsm6`
  (plus `libicu78` for .NET).
- Without `libvlc-dev` there is no unversioned `libvlc.so`. A `NativeLibrary.SetDllImportResolver` for the
  LibVLCSharp assembly that maps `libvlc` to `libvlc.so.5` solves it.
- WSLg has no hardware video acceleration here (VA-API errors, software decoding).

Not tested: audio output, Windows and Linux ARM64, a real Linux desktop (X11 or Wayland).

**Verdict:** the player design holds.

## Spike B: SSDP multicast and port 1900

| Observation | Windows | Ubuntu |
|---|---|---|
| Bind `Any:1900` while another stack holds it | pass (`SSDPSRV` running) | pass (Python socket with only `SO_REUSEADDR`, both start orders) |
| Receive on every eligible interface, IPv4 and IPv6 `ff02::c` | pass | pass |
| Traffic of a group joined by another socket reaches the `Any` socket | no | yes, IPv4 and IPv6 |
| Filter on destination address and arrival interface drops it | nothing to drop | pass |

- `MulticastInterface` takes the interface index in network byte order for IPv4 and as is for IPv6.
- Tested with multicast loopback on one host, TTL 1.

Not tested: discovery between two machines, `ff05::c`, who receives unicast datagrams when the port is shared.

**Verdict:** the socket design holds; keep `IP_MULTICAST_ALL` at its default and filter.
