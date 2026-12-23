# Plan: SharpUPnP – Architektur und Roadmap

Stand: Ordner enthält nur `CLAUDE.md`, kein Git. SDK 10.0.405 und 11.0.101 sind installiert. Es entsteht noch kein Produktivcode.

## Was nach deiner Freigabe entsteht (Projektsprache Englisch, Chat Deutsch)
1. `ARCHITECTURE.md`: Struktur, Pakete, Interfaces, NuGet-Workflow, UI (MVVM), Protokolle, Sicherheit, Spec-Links.
2. `ROADMAP.md`: Core → SSDP → WebServer → Server → Controller → Renderer → UI → Härtung, je Phase mit Prüfkriterium.
3. `TODO.md`: laufend gepflegte Aufgabenliste.
4. `CLAUDE.md`: nur ergänzen (Sprachregel, Agents, Skills).

## Vorgeschlagene Entscheidungen
- `global.json` auf .NET 10 festlegen, sonst baut SDK 11.
- Gemeinsames Hosting (Announce, SOAP-Dispatch, GENA) kommt in ein **siebtes Paket `Upnp.Hosting`**; `IUpnpDevice`/`IUpnpService` nach `Upnp.Core`. So hängt der Renderer nicht am Server.
- `Upnp.Controller` nutzt für GENA-Callbacks `Upnp.WebServer` statt eines eigenen zweiten Kestrel-Endpunkts.
- Auch zwischen Bibliotheken und in Tests nur `PackageReference`; gepackt wird in Abhängigkeitsreihenfolge.
- Source Mapping: `Upnp.*` nur aus `./artifacts/packages`. Die Skripte löschen nur `upnp.*` aus dem Cache.
- Debugging über eingebettete PDBs mit `EmbedAllSources`; `.snupkg` wirkt in einem Ordner-Feed voraussichtlich nicht (wird geprüft).
- XML mit `XmlReader`/`XmlWriter` (AOT-tauglich), DTDs verboten.
- Sicherheit: GENA-Callback-URLs auf das lokale Netz beschränken (CallStranger), keine Pfadausbrüche beim Streaming.
- Pflicht-Actions laut Service-Specs ergänzen, die in deiner Liste fehlen.
- Lizenz: MIT.

## Risiken
- LibVLC auf Windows ARM64 und `LibVLCSharp.Avalonia` mit Avalonia 12 sind nicht offiziell belegt; die Roadmap testet das früh. Linux braucht vermutlich ein systemweit installiertes VLC.
- Natives Video-Fenster: Overlays darüber und Wayland sind heikel.
- Quellen: [LibVLCSharp.Avalonia](https://www.nuget.org/packages/LibVLCSharp.Avalonia), [libvlc-nuget](https://github.com/mfkl/libvlc-nuget)

## Agents für `CLAUDE.md`
- Projektrelevant: `scout`, `advisor`, `ecc:csharp-reviewer`, `ecc:security-reviewer`, `ecc:architect`, `ecc:tdd-guide`, `ecc:silent-failure-hunter`, `ecc:a11y-architect`, `ecc:network-troubleshooter`, `ecc:doc-updater`.
- Allgemein: `claude`, `general-purpose`, `Explore`, `Plan`, `web-fetch`, `claude-code-guide`, `statusline-setup`.
- Alle übrigen (`ecc:*`, `egm:*`) werden vollständig, aber kompakt mit aufgelistet.

## Nützliche Skills für `CLAUDE.md`
- .NET: `ecc:dotnet-patterns`, `ecc:csharp-testing`, `ecc:windows-desktop-e2e`.
- Ablauf: `superpowers:writing-plans`, `superpowers:test-driven-development`, `superpowers:systematic-debugging`, `superpowers:verification-before-completion`.
- Entwurf und Review: `ecc:architecture-decision-records`, `engineering:system-design`, `code-review`, `security-review`, `graphify`, `diagram-design:diagram-design`, `ui-ux-pro-max:ui-ux-pro-max`.

## Offen für dich
- Siebtes Paket und MIT-Lizenz in Ordnung?
- Soll ich beim Start auch `git init` ausführen? (Vorschlag: ja)
