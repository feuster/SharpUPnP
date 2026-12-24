# Setups

`./publish-release.ps1` builds them with the release archives into `artifacts/release/<version>`; `-NoSetup` leaves the
Windows setup and the AppImage out. Nothing is signed.

## Windows (`SharpUPnP-<version>-win-<arch>.msi`)

Installs into `C:\Program Files\SharpUPnP`, one folder per program. Choose the programs, and under the media server:

- **Windows service** (off unless chosen): installs and starts the service `SharpUPnPMediaServer` for the
  media folder asked for, running as `LocalService`. It replaces a service of that name installed by hand.
- **Windows Firewall rule**: private networks, local subnet.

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

It adds `sharpupnp-server`, `sharpupnp-controller` and `sharpupnp-player` to `/usr/local/bin` and a menu entry for the
player. macOS has no setup.

## Linux player (`SharpUPnP-Player-<version>-<arch>.AppImage`)

```
chmod +x SharpUPnP-Player-<version>-x86_64.AppImage
./SharpUPnP-Player-<version>-x86_64.AppImage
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
