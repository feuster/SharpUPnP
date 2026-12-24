# SharpUPnP Media Player

A UPnP media renderer with a window: controllers send it music, video and pictures.

```
dotnet run --project apps/Upnp.App.MediaPlayer
```

On Linux, install VLC's libraries first (Ubuntu: `libvlc5`, `vlc-plugin-base`, `vlc-plugin-video-output`). The video
needs X11 or XWayland. macOS is not supported yet.

**Library** browses the media servers on the network and plays a file without any controller: Enter or a double
click opens a folder or plays a file.

Only http and https addresses are played; playlists and streams described by playlists (HLS) are not.
The device name is set under **Settings** and applies after a restart.
