# SharpUPnP Media Player

A UPnP media renderer with a window: controllers send it music, video and pictures.

```
dotnet run --project apps/Upnp.App.MediaPlayer
```

Files and folders given as arguments play at once, so "Open with" works:

```
Upnp.App.MediaPlayer "D:\Music\song.mp3"
```

The .NET host settings work too, for example `--Logging:LogLevel:Default=Debug` for more in the log (write them with
`=`: an argument without a leading dash is taken as a file).

On Linux, install VLC's libraries first (Ubuntu: `libvlc5`, `vlc-plugin-base`, `vlc-plugin-video-output`). The video
needs X11 or XWayland. A desktop system has the other libraries the window needs; a minimal one may lack them
(Debian, Ubuntu: `libice6`, `libsm6`, `libfontconfig1`). macOS is not supported yet.

It looks like the media server's web page and follows the light or dark setting of the system.

**Files of this computer** play without a server: **Open files…** (Ctrl+O), **Open folder…** (with its subfolders), or
drop files and folders on the window. They become the queue; pictures are left out where there is also music or video.

**Language:** English (the default), German, French, Spanish or Italian, chosen under **Settings**; it applies after a
restart. The log, and messages that come from a device or from VLC, stay in English.

**About** shows the version and the project page, <https://github.com/feuster/SharpUPnP>.

**Full screen:** the button, F11 or a double click on the picture; the same or Esc leads back. A click or a key brings
the controls up, and they go two seconds after the last action (**Settings**: 2 to 30 seconds). The player leaves full screen when nothing plays.

**Station titles:** where a radio station names its songs (ICY), the song stands below the station's name, also in the
banner in full screen. It appears when playing reaches it, as stations send ahead. TV channels name nothing of the kind, and no programme guide is used.

**Covers:** files opened from this computer show the picture in their tags; a picture file in the folder is not used.

**Visualizer:** while music or radio plays, a spectrum of 16 bands takes the place of the cover: as a 3D field that
keeps the last moments (default), or as flat bars; **Settings** switches between them or off. The cover moves into a
corner, in full screen into a banner below with title, position and bar, which stays when the controls go. The sound is
analysed by a second, silent player: for a file over a connection of its own, for a station from a copy of the stream.
Not for HLS radio, which keeps its cover. The sound comes first: pictures there is no time for are left out, and
where they keep coming under 14 a second the field is drawn with 10 by 10 bars. Switched on while a station already plays, and after a jump, the field may be
a fraction of a second off. In full screen the field stays above the banner and the controls. A stream sent to the
player without a word about what it is counts as sound where its server says so. The turning stops where Windows is set to show no animations.

**Chapter bar:** switched on in **Settings** (off by default), a film in full screen shows a bar of places above the controls: its chapters, else one every five
minutes (films up to five minutes without chapters have none). A press jumps there; arrows at both ends move the bar when
not all places fit. The pictures are made while the film
plays, by a second connection to the same address, and are kept in memory only. On a small screen (640 wide or 512 high
at most) a button *Chapters* brings the bar. The switch also takes effect on the film that plays. Not for TV streams
(HLS) or a server that tells no length. Where two pictures in a row fail to come, for example from a server that cannot
deliver parts of a file, the rest of the bar stays without.

**Sound and subtitles:** a film with several sound tracks or with subtitle tracks gets a list for each beside the
volume. Subtitles are off until chosen, also forced ones; a chosen track shows from its next line on. Controllers cannot
choose either.

Keys: Space plays or pauses, Ctrl+M mutes, Ctrl+Up and Ctrl+Down change the volume, Ctrl+Left and Ctrl+Right (or
the media keys) go to the previous and next track. A focused button or list keeps the
keys it uses itself. In a narrow window the library and the log take turns.

While nothing plays, the window shows the name to choose in a controller and a button that opens the library.

**Library** browses the media servers on the network and plays a file without any controller: Enter or a double
click opens a folder or plays a file. What is listed with it, a folder or a playlist, becomes the queue: it plays on
from the chosen track, **Repeat** goes through off, one and all, and controllers can skip with Next and Previous. A
controller that sends media of its own ends the queue.

Controllers can send http and https addresses only. Your own files are served to the player itself on 127.0.0.1,
so no path of this computer reaches a controller; it learns the title. Another user of the same computer who reads
that address from the player could fetch the files chosen in this session. Only the files and addresses themselves are played, not playlist files: the media server shows those as folders. HLS
streams (TV channels) play through a relay inside the player, so that VLC itself opens no address the stream names.
**Slideshow:** pictures chosen from the library or opened together form a queue; *Slideshow* runs through it. A folder
of the library with two pictures or more also has a *Slideshow* button of its own. How
long each picture stays (3 to 60 seconds) is set under **Settings**. Repeat is offered for pictures only while it runs.

The device name is set under **Settings** and applies after a restart. The theme (as the system, light, dark, blue, red or green, each of the five also as glass) is set
there too and applies at once; the controller and the launcher use the same choice.
