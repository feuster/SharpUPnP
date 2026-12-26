# Setups

`./publish-release.ps1` builds them with the release archives into `artifacts/release/<version>`; `-NoSetup` leaves the
Windows setup and the AppImage out. Nothing is signed.
The file names carry the version and the commit (`-dirty` with uncommitted changes); a build without git has no commit
in them. The setup shows both under *Installed apps*.
Its license page is made at each build (`make-license-rtf.ps1`): the MIT license of SharpUPnP, then the third-party
notices and the license texts of the components. `SHA256SUMS.txt` lists the files of the last build's commit.

## Windows (`SharpUPnP-<version>-<commit>-win-<arch>.msi`)

The setup speaks English, German, French, Spanish and Italian and follows the display language of Windows; elsewhere
it is English. All are in the one file: `build-msi.ps1` builds it once per file of `lang/` and stores the difference in
it as a transform. `msiexec /i <setup>.msi TRANSFORMS=:1036` shows another language (1031 German, 1036 French, 1040
Italian, 3082 Spanish). The license page stays English.
The language it was installed in is kept in the registry (`HKLM\Software\SharpUPnP`, `Language`): windows and web page
use it until the user chooses one.

Installs into `C:\Program Files\SharpUPnP`, one folder per program. Choose the programs, and under the media server:

- **Windows service** (off unless chosen): installs and starts the service `SharpUPnPMediaServer` for the
  media folders asked for, running as `LocalService`. It replaces a service of that name installed by hand. It also
  starts the launcher's [tray icon](../apps/Upnp.App.MediaServer.Launcher/README.md#tray-icon) at the end of the setup
  and at every logon. An upgrade or removal ends a running launcher.
- **Windows Firewall rule**: every network, public ones included, local subnet only
  ([Firewall](../apps/Upnp.App.MediaServer/README.md#firewall)).

The media server brings its [launcher](../apps/Upnp.App.MediaServer.Launcher/README.md), with a start menu entry of its
own. A service installed from the launcher while the *Windows service* feature is off is not known to the setup: remove it
with the launcher before uninstalling.

When the server or the service is being installed, two pages ask for its settings; the start menu entry and the
service get the same:

- up to 8 media folders, typed or chosen with *Browse*; more can be listed in `media-server\appsettings.json`, from
  index 8 on, written as `"Folders": { "8": "E:\\Music" }` (a field filled in the setup replaces the file's entry of the
  same index);
- `ffmpeg.exe` (*Browse* picks its folder);
- the port of the web page, 1 to 65535; empty shares port 8290 with the device. A silent setup takes `WEBPORT=`,
  `MEDIAFOLDER=`, `MEDIAFOLDER2=` to `MEDIAFOLDER8=` and `FFMPEG=`.

With the *Windows service* feature a third page switches on
[uploading and deleting files](../apps/Upnp.App.MediaServer/README.md#adding-and-deleting-files): web page, FTP, FTP
port, FTP without TLS, user name and password. It goes to the service only, never to the start menu entry. The password
is stored as a hash; left empty, the one of an earlier installation is kept. User name and password must hold no
quotation mark and not end in a backslash. A silent setup takes `WEBUPLOAD=true`, `FTP=true`, `FTPPLAIN=true`,
`FTPPORT=`, `UPLOADUSER=` and `UPLOADPASSWORD=`.

With the *Windows service* feature installed, an upgrade installs the service again with the values saved by the setup:
settings changed with the launcher are lost then, the upload and FTP switches and user name among them (the password's
hash is kept).

*Change* asks only when a feature is added: to change the settings of an installed service, remove the service and add
it again.

To add or remove the service later, run the setup again, or choose *Change* under *Installed apps*. Uninstalling removes
the service. `media-server\appsettings.json` is kept, also after uninstalling.

The setup is built with WiX 5.0.0 (`.config/dotnet-tools.json`); `build-msi.ps1` restores it.

## Linux (`install.sh` in the archive)

```
sudo ./install.sh                                        # into /opt/sharpupnp
sudo ./install.sh --service <media-folder>               # also as a systemd service
sudo ./install.sh --service <media-folder> --ffmpeg <ffmpeg>
sudo ./install.sh --uninstall
```

It adds `sharpupnp-server`, `sharpupnp-launcher`, `sharpupnp-controller` and `sharpupnp-player` to `/usr/local/bin` and menu entries for the
player and the launcher. macOS has no setup.

## Linux player (`SharpUPnP-Player-<version>-<commit>-<arch>.AppImage`)

```
chmod +x SharpUPnP-Player-<version>-<commit>-x86_64.AppImage
./SharpUPnP-Player-<version>-<commit>-x86_64.AppImage
```

An AppImage mounts itself with FUSE (`fusermount`); without it, start it with `--appimage-extract-and-run`.

It holds the player only. VLC and the desktop libraries come from the system, as the
[player's README](../apps/Upnp.App.MediaPlayer/README.md) lists. `build-appimage.ps1` builds it on Linux or, on Windows,
in WSL (`-NoSetup` leaves it out), with a pinned `appimagetool` and runtime.

## Icons and pictures

`py -3.13 assets/make-assets.py` (needs Pillow) draws them from the "Triad" design; the vector originals are in
`assets/icons/svg`. Each is used when the file is there.

| File | Size | Used for |
|---|---|---|
| `assets/icons/Upnp.App.MediaServer.ico` | 16 to 256 px | the server's program |
| `assets/icons/Upnp.App.MediaPlayer.ico` | 16 to 256 px | the player's program |
| `assets/icons/Upnp.App.Controller.ico` | 16 to 256 px | the controller's program |
| `assets/icons/Upnp.App.MediaPlayer.png` | 256 px | the player's menu entry on Linux |
| `assets/icons/setup.ico` | 16 to 256 px | the entry under *Installed apps* |
| `assets/setup/dialog.bmp` | 493×312, 24 bit | welcome and last page of the Windows setup; text starts at x = 164 |
| `assets/setup/banner.bmp` | 493×58, 24 bit | head of the other pages; text on the left |

The player's windows use the player icon, the web page shows the server's, and UPnP apps get `<program>-48.png` and
`-120.png` as the device icon.
