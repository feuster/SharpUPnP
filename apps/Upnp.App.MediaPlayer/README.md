# SharpUPnP Media Player

A UPnP media renderer with a window: controllers send it music, video and pictures.

```
dotnet run --project apps/Upnp.App.MediaPlayer
```

The player has no arguments of its own. The .NET host settings work, for example
`--Logging:LogLevel:Default=Debug` for more in the log.

On Linux, install VLC's libraries first (Ubuntu: `libvlc5`, `vlc-plugin-base`, `vlc-plugin-video-output`). The video
needs X11 or XWayland. A desktop system has the other libraries the window needs; a minimal one may lack them
(Debian, Ubuntu: `libice6`, `libsm6`, `libfontconfig1`). The release also has the player as an
[AppImage](../../installer/README.md), which needs the same libraries. macOS is not supported yet.

Keys: Space plays or pauses, Ctrl+M mutes, Ctrl+Up and Ctrl+Down change the volume, Ctrl+Left and Ctrl+Right (or
the media keys) go to the previous and next track. A focused button or list keeps the
keys it uses itself. In a narrow window the library and the log take turns.

While nothing plays, the window shows the name to choose in a controller and a button that opens the library.

**Library** browses the media servers on the network and plays a file without any controller: Enter or a double
click opens a folder or plays a file. What is listed with it, a folder or a playlist, becomes the queue: it plays on
from the chosen track, **Repeat** goes through off, one and all, and controllers can skip with Next and Previous. A
controller that sends media of its own ends the queue.

Only http and https addresses are played. Playlist files are not: the media server shows them as folders. HLS
streams (TV channels) play through a relay inside the player, so that VLC itself opens no address the stream names.
The device name is set under **Settings** and applies after a restart.
