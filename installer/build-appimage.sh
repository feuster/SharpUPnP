#!/usr/bin/env bash
# Puts the staged Linux player into an AppImage (installer/build-appimage.ps1 calls this, on Linux or in WSL).
#   build-appimage.sh <staging> <x86_64|aarch64> <version> <output> <appimagetool> <runtime>
set -euo pipefail
staging="$1" arch="$2" version="$3" output="$4" tool="$5" runtime="$6"

# Built in /tmp: a Windows disk keeps no file modes.
work="$(mktemp -d)"
trap 'rm -rf "$work"' EXIT
app="$work/SharpUPnP.AppDir"
mkdir -p "$app/usr/bin" "$app/usr/share/doc/sharpupnp"
cp -r "$staging/media-player/." "$app/usr/bin/"
cp -r "$staging/licenses" "$staging/LICENSE" "$staging/THIRD-PARTY-NOTICES.md" "$app/usr/share/doc/sharpupnp/"
cp "$staging/sharpupnp-player.png" "$app/"
cat > "$app/sharpupnp-player.desktop" <<'ENTRY'
[Desktop Entry]
Type=Application
Name=SharpUPnP Media Player
Exec=Upnp.App.MediaPlayer
Icon=sharpupnp-player
Categories=AudioVideo;Player;
ENTRY
cat > "$app/AppRun" <<'RUN'
#!/bin/sh
exec "$(dirname "$(readlink -f "$0")")/usr/bin/Upnp.App.MediaPlayer" "$@"
RUN
chmod -R u=rwX,go=rX "$app"
chmod 755 "$app/AppRun" "$app/usr/bin/Upnp.App.MediaPlayer"

cp "$tool" "$work/appimagetool"
chmod 755 "$work/appimagetool"
# Without FUSE, which WSL and build machines often lack.
APPIMAGE_EXTRACT_AND_RUN=1 ARCH="$arch" VERSION="$version" \
  "$work/appimagetool" --no-appstream --runtime-file "$runtime" "$app" "$work/out.AppImage"
cp "$work/out.AppImage" "$output"
