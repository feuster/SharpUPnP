# Third-party notices

SharpUPnP is under the MIT license (`LICENSE`). The release archives also contain these components, each under its
own license.

| Component | License | In |
|---|---|---|
| [.NET and ASP.NET Core runtime](https://github.com/dotnet/dotnet) | MIT | all apps |
| [MediaInfoLib](https://mediaarea.net/en/MediaInfo) 26.12, Copyright MediaArea.net SARL | BSD-2-Clause; the Linux build also holds curl, OpenSSL (Apache-2.0) and Brotli (MIT). Texts in `media-server/licenses/MediaInfo` | media server |
| [MetadataExtractor](https://github.com/drewnoakes/metadata-extractor-dotnet) | Apache-2.0 | media server |
| [XmpCore](https://github.com/drewnoakes/xmp-core-dotnet) | BSD-3-Clause (Adobe XMP) | media server |
| [ATL (z440.atl.core)](https://github.com/Zeugma440/atldotnet) | MIT | media server |
| [Ude.NetStandard](https://github.com/yinyue200/ude) | MPL-1.1, GPL-2.0 or LGPL-2.1 | media server |
| [Spectre.Console](https://github.com/spectreconsole/spectre.console) | MIT | controller |
| [Avalonia](https://github.com/AvaloniaUI/Avalonia), MicroCom, Tmds.DBus.Protocol | MIT | player |
| [SkiaSharp and HarfBuzzSharp](https://github.com/mono/SkiaSharp) with Skia and HarfBuzz | MIT, BSD-3-Clause | player |
| [ANGLE](https://chromium.googlesource.com/angle/angle) | BSD-3-Clause | player (Windows) |
| [CommunityToolkit.Mvvm](https://github.com/CommunityToolkit/dotnet) | MIT | player |
| [LibVLCSharp](https://code.videolan.org/videolan/LibVLCSharp) | LGPL-2.1-or-later | player |
| [LibVLC](https://code.videolan.org/videolan/vlc) 3.0.24, Copyright VideoLAN | LGPL-2.1-or-later; some plugins GPL-2.0-or-later | player (Windows) |

LibVLC and LibVLCSharp are used unmodified and linked dynamically; their libraries can be replaced. Sources are at the
links above; those of LibVLC 3.0.24 are also at <https://download.videolan.org/vlc/3.0.24/>. The LGPL-2.1 and GPL-2.0
texts are in `media-player/licenses/LibVLC` of the archives with a player.

VideoLAN publishes the bundled LibVLC package (`VideoLAN.LibVLC.Windows`) as LGPL-2.1-or-later and its GPL plugins
in a package of their own. Four plugins in it nevertheless state in their licence string that they are under the GNU
General Public License, version 2 or later: `audio_filter/libdolby_surround_decoder`,
`audio_filter/libheadphone_channel_mixer`, `codec/libx26410b` and `lua/liblua` (each `_plugin.dll` under
`media-player`). Passing the Windows player on with them is likely subject to the GPL.
