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

Keys: Space plays or pauses, Ctrl+M mutes, Ctrl+Up and Ctrl+Down change the volume. A focused button or list keeps the
keys it uses itself. In a narrow window the library and the log take turns.

While nothing plays, the window shows the name to choose in a controller and a button that opens the library.

**Library** browses the media servers on the network and plays a file without any controller: Enter or a double
click opens a folder or plays a file.

Only http and https addresses are played; playlists and streams described by playlists (HLS) are not.
The device name is set under **Settings** and applies after a restart.
