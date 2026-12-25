# Media server settings: Windows setup and launcher

## Windows setup (done)

Pages for up to 8 media folders, ffmpeg and the port of the web page. See [installer/README.md](../../../installer/README.md).

## Launcher (done)

`apps/Upnp.App.MediaServer.Launcher`, a small Avalonia window for Windows and Linux.

Considered: settings on the server's web page (needs a running server and opens configuration to the network) and a
WinForms window (no Linux). The Avalonia window was chosen.

- All settings: folders (any number), interfaces to tick, name, port, web page, web port, ffmpeg, state folder, rescan
  interval, with file and folder pickers.
- The same value checks as the server; the resulting command line is shown for copying.
- Values are saved per user; `appsettings.json` is not touched.
- Command line lists merge with `appsettings.json` by index: pass empty values for the file's remaining indexes, or its
  folders stay shared.
- Start and stop the server with its log; install and remove the service (asks for administrator rights).
- Tests for the command line and the value checks; part of the setup and the release archives.
