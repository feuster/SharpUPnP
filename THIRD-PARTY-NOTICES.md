# Third-party notices

SharpUPnP is under the MIT license (`LICENSE`). The release archives also contain these components, each under its
own license. Their full texts are in `licenses` of the archive (MediaInfoLib and LibVLC have their own folders, named
below).

| Component | License | In |
|---|---|---|
| [.NET and ASP.NET Core runtime](https://github.com/dotnet/dotnet) | MIT; in the Windows programs under the [.NET Library License](https://dotnet.microsoft.com/dotnet_library_license.htm) ([details](https://github.com/dotnet/core/blob/main/license-information-windows.md)) | all apps |
| [MediaInfoLib](https://mediaarea.net/en/MediaInfo) 26.12, Copyright MediaArea.net SARL | BSD-2-Clause; the Linux build also holds curl, OpenSSL (Apache-2.0) and Brotli (MIT). Texts in `media-server/licenses/MediaInfo` | media server |
| [hls.js](https://github.com/video-dev/hls.js) 1.7.5, Copyright Dailymotion | Apache-2.0 | media server (web page) |
| [MetadataExtractor](https://github.com/drewnoakes/metadata-extractor-dotnet) | Apache-2.0 | media server |
| [XmpCore](https://github.com/drewnoakes/xmp-core-dotnet) | BSD-3-Clause (Adobe XMP) | media server |
| [ATL (z440.atl.core)](https://github.com/Zeugma440/atldotnet) | MIT | media server |
| [Ude.NetStandard](https://github.com/yinyue200/ude) | MPL-1.1, GPL-2.0 or LGPL-2.1 | media server |
| [Spectre.Console](https://github.com/spectreconsole/spectre.console) | MIT | controller |
| [Avalonia](https://github.com/AvaloniaUI/Avalonia), MicroCom, Tmds.DBus.Protocol | MIT | player, controller window, server launcher |
| [SkiaSharp and HarfBuzzSharp](https://github.com/mono/SkiaSharp) with Skia and HarfBuzz | MIT, BSD-3-Clause | player, controller window, server launcher |
| [ANGLE](https://chromium.googlesource.com/angle/angle) | BSD-3-Clause | player, controller window, server launcher (Windows) |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | MIT | player, controller window |
| [LibVLCSharp](https://code.videolan.org/videolan/LibVLCSharp) | LGPL-2.1-or-later | player |
| [LibVLC](https://code.videolan.org/videolan/vlc) 3.0.24, Copyright VideoLAN | LGPL-2.1-or-later | player (Windows) |
| [libgcrypt](https://gnupg.org/software/libgcrypt/) 1.12.2 and [libgpg-error](https://gnupg.org/software/libgpg-error/) 1.61, inside LibVLC plugins | LGPL-2.1-or-later; notices in `licenses/libgcrypt.txt` | player (Windows) |
| [AppImage runtime](https://github.com/AppImage/type2-runtime) 20251108, which holds libfuse (LGPL-2.1), musl, squashfuse, zstd and zlib | MIT; sources of all are linked in `licenses/AppImage-runtime.txt` | player AppImage |

Each program is a single file that holds these components and unpacks them when it starts. LibVLC and LibVLCSharp
are used unmodified and linked dynamically. To use a changed one, build the player from its source (MIT) with that
library; the unpacked files are otherwise written again. Sources are at the links above; those of LibVLC 3.0.24 are
also at <https://download.videolan.org/vlc/3.0.24/>. The LGPL-2.1 and GPL-2.0 texts are in
`media-player/licenses/LibVLC` of the archives with a player.

The bundled LibVLC comes from the `VideoLAN.LibVLC.Windows` package, which VideoLAN publishes as LGPL-2.1-or-later.
Four of its plugins nevertheless state that they are under the GNU General Public License; the releases leave them out:
`codec/libx26410b`, `audio_filter/libdolby_surround_decoder`, `audio_filter/libheadphone_channel_mixer` and
`lua/liblua` (with the `lua` scripts).

ffmpeg is not part of any release.
