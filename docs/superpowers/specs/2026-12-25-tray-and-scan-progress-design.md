# Tray icon, interim scan results and scan progress

## Intent

The media server installed as a service on a large folder (a whole 18 TB drive) looks dead: it lists nothing until
the first scan has ended, shows no progress, and nothing on the desktop says that it runs.

Goals:

1. Media appear while the first scan runs, for UPnP and the web page.
2. The web page shows how far the scan is.
3. A tray icon with a menu exists where the service is installed.
4. The installed service reads the media and is reachable by UPnP.

Non-goals: a pause or cancel control for scans, settings in the web page, tray notifications, firewall rules for
public networks.

## Approaches

The tray icon cannot come from the service (session 0), so a program in the user's session shows it.

- **A, chosen:** the Launcher gets a `--tray` mode. No new project; Avalonia has tray icons on Windows and Linux.
- B: a program of its own. Starts leaner, but another project in the setup, and Windows only.

## Scan in two phases (`Upnp.Server`)

1. **Structure:** the folders are looked through by name, size and time only. Every media file is listed with its file
   name, so it can be browsed and played before its tags are read.
2. **Tags:** read folder by folder in tree order.

The folder last browsed (web page or UPnP) goes first, then what is below it, then the rest, in both phases.

While the last completed scan has found no media, what there is gets published after phase 1, then every 30 seconds,
and a few seconds after the opened folder is read through. Otherwise the old content stays until the scan ends. An
interim has the playlists too. Each raises `SystemUpdateID`; after one, the final result is always published.

## Progress (`Upnp.Server`, web page)

- `api/status` answers `{"scanning":true,"listing":false,"files":12400,"total":81496,"update":7}`. During phase 1
  `files` counts what was found and there is no `total`; afterwards `files` counts what was read.
- The page shows a `<progress>` element and a line of text. It rebuilds the list only if its entries changed, the
  viewer is closed and no further page was loaded.

## Version and About

The build adds the commit (`git describe --always --dirty`) to the version. The banners and the web page's About dialog
(`about.json`, from the app) show it as `0.1.0 (1a2b3c4-dirty)`. Setups and their file names follow later.

## Tray (`Upnp.App.MediaServer.Launcher --tray`)

- Menu: open web page, copy address, settings (the launcher window), start service, stop service (both with the
  elevation the window already uses; a refused prompt changes nothing), exit.
- The address comes from the installed service (its command line and the `appsettings.json` beside the program), not
  from the launcher's saved values. With a web port the page opens on `localhost`, without one on a LAN address.
  "Copy address" always gives a LAN address. Without a web page both entries are disabled.
- One instance per session. Closing the settings window leaves the tray running.

## Setup

- The "Windows service" feature adds an autostart entry (`HKLM\...\Run`) for the tray. The setup starts the tray when it ends; later it starts at
  logon.
- The setup ends a running tray before upgrading or removing, since it locks the launcher's program file.

## Reading and access by the service

No code change is planned. The scan is assumed to be slow, not failing: verified by running the new build against the
drive with its own state folder and ports. This does not prove that `LocalService` can read it; that is checked on the
installed service with the new setup.

UPnP access: the network is "Public" in Windows, the setup's firewall rule covers private networks. The user sets the
network to "Private"; the rule stays as it is.

## Tests

- At the first file read, all files are listed by name.
- A folder opened mid-scan is read next.
- A cancelled first scan followed by a complete one.
- An interim followed by an empty final result.
- The tray's addresses with and without a web port, and with the web page off.

## Order

Scan phases, progress, tray, setup, documentation and `TODO.md`.
