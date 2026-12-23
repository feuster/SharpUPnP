# TODO

Phases and their checks are defined in [ROADMAP.md](ROADMAP.md).

## Done

- [x] Architecture specification (ARCHITECTURE.md)
- [x] Roadmap (ROADMAP.md)
- [x] Agents, skills and project rules recorded in CLAUDE.md
- [x] `git init`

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
- [ ] Phase 4: Upnp.Hosting ([plan](docs/superpowers/plans/2026-12-23-phase-4-upnp-hosting.md), in progress)
- [ ] Phase 5: Upnp.Server and MediaServer app
- [ ] Phase 6: Upnp.Controller and Controller app
- [ ] Phase 7: Upnp.Client
- [ ] Phase 8: MediaPlayer app
- [ ] Phase 9: hardening and release 1.0

## Open points

- [ ] DLNA header values: verify against real devices
- [ ] ARM64 playback: needs test hardware
- [ ] Real Linux desktop: playback, audio, `VideoView.Content` overlay
- [x] Discovery between two machines (phase 2): Windows and Debian, both directions, IPv4 and IPv6, 2026-12-23
- [ ] SSDP minor: a second network change during `ssdp:update` can leave `BOOTID` behind; a unique local /128
      address accepts nothing; unicast search to a second address of one subnet is dropped; reply limit can be
      reset by 256 spoofed sources; 100 ms pause after receive errors; socket errors are not logged, only recorded
- [ ] Web server, minor: unlimited callback URLs per subscription (phase 4 should try only the first few); a
      resource stream is not disposed if reading its length throws; a non-ASCII `Server` option gives 500 on every
      request; a failed bind needs a new instance; transfers and handlers can outlive `DisposeAsync` briefly; an IPv6
      host with many addresses evades the limit per source
- [ ] Phase 4: take the zone of a link-local callback from `SubscribeRequest.RemoteAddress`; `BaseAddresses` is set
      just after the server starts accepting; check the service name in control and event URLs
- [ ] Searches for a lower device or service version than announced are not answered (only `:1` so far)
- [ ] Phase 6: page `Browse` by `NumberReturned`, not by parsed object count (broken objects are skipped)
- [ ] Phase 4: answer SOAP with the host's own service type, never the one from the request
- [ ] Phase 6/7: reject `file:`, UNC and foreign-host URLs from parsed documents (ARCHITECTURE 7.1)
- [ ] Core, minor: duration can lose 1 ms or be dropped with 10+ fraction digits; negative `res` size passes;
      garbage numbers read as 0; foreign elements can shadow `dc:title`; strict SCPD; `Channel` capitalisation
