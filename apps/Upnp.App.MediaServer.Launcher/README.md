# SharpUPnP Media Server Launcher

A window for every setting of the [media server](../Upnp.App.MediaServer/README.md#settings). It passes them to the
server program on its command line; `appsettings.json` is not changed.

- **Server program:** found by itself when it lies beside the launcher, as after the setup and in the release archives.
- **Media folders:** one per line, as many as needed; *Add folder* picks them.
- An empty field is not passed, so `appsettings.json` or the server's default applies. The folders and the ticked
  network interfaces are complete lists: further entries of `appsettings.json` are switched off.
- **Conversion:** what the web page's [conversion](../Upnp.App.MediaServer/README.md#conversion-with-ffmpeg) spends:
  light on the processor (default), balanced or small streams. It is always passed, so it counts before
  `appsettings.json`.
- This choice and the next box are shown only where there is an ffmpeg: the one named, else beside the server or on the
  `PATH` of the user.
- **Further names:** host names of your own domain that the web page answers to, separated by commas.
- **Users at once:** how many devices are served media and the web page at the same time
  ([details](../Upnp.App.MediaServer/README.md#users-at-once)); empty for no limit.
- **Decode in software only:** leaves out `-hwaccel auto`, off by default; shown with an ffmpeg only.
- **Save preview pictures on the server:** the web page's
  [saved previews](../Upnp.App.MediaServer/README.md#saved-previews), off by default.
- **Upload and FTP:** two ways to [add and delete files](../Upnp.App.MediaServer/README.md#adding-and-deleting-files),
  off by default, with one user name and password. Only a hash of the password is saved and passed on; an empty password
  field keeps the one that is set.
- **Command line:** what the server is started with, to copy. It is written for cmd; in PowerShell put `&` before it.
- **Start / Stop:** runs the server and shows its log. Closing the launcher stops it. On Windows the server is ended
  without telling the network, so control points may list it for a while.
- **Install / Start / Stop / Remove service:** the server's
  [`service` command](../Upnp.App.MediaServer/README.md#run-as-a-service). Windows asks for administrator rights; on
  Linux the launcher shows the `sudo` command to run in a terminal. To change an installed service, remove and install it.
  A service does not see mapped drives and must be able to read the folders.

**Settings** chooses the theme and the language of the windows (English, German, French, Spanish, Italian); the
player and the controller use the same choice. **Stop** asks the server it started to end, so that it says goodbye on
the network.

## Tray icon

`--tray` shows an icon beside the clock for the installed service, which cannot show one itself. Its menu opens the web
page, copies its address for other devices, opens this window, and starts or stops the service (Windows asks for
administrator rights). It also opens the folder of the saved previews and the one of `metadata.json`, and deletes all
previews after asking; an entry is greyed out while there is nothing for it. With saved previews switched on it also
creates the missing ones (while that runs, the entry is replaced by one that stops it), and asks first when less than 5 % of the drive of the data folder are free. The address is taken from the installed service, not from the values of this window. Without a web
port the page is opened by the computer's address in the network. On Linux start and stop are greyed out: use `sudo`.

With an installed service the window shows the service's values (its command line and the `appsettings.json` beside the
program), not the saved ones. Without one it shows the saved values.

The values are saved for the user, in `SharpUPnP/mediaserver-launcher.json` below the application data folder.

```
dotnet run --project apps/Upnp.App.MediaServer.Launcher
```
