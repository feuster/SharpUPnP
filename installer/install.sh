#!/usr/bin/env bash
# Installs the programs of this release archive into /opt/sharpupnp, or removes them.
#   sudo ./install.sh [--service <media-folder> [--ffmpeg <ffmpeg>]]
#   sudo ./install.sh --uninstall
set -euo pipefail

target=/opt/sharpupnp
bin=/usr/local/bin
desktop=/usr/share/applications/sharpupnp-player.desktop
launcher_desktop=/usr/share/applications/sharpupnp-launcher.desktop
here="$(cd "$(dirname "$0")" && pwd)"

usage() {
  echo "usage: sudo ./install.sh [--service <media-folder> [--ffmpeg <ffmpeg>]] | --uninstall" >&2
  exit 2
}

media=''
ffmpeg=''
uninstall=''
while [ $# -gt 0 ]; do
  case "$1" in
    --service) [ $# -ge 2 ] || usage; media="$(realpath -- "$2")"; shift 2 ;;
    --ffmpeg) [ $# -ge 2 ] || usage; ffmpeg="$(realpath -- "$2")"; shift 2 ;;
    --uninstall) uninstall=1; shift ;;
    *) usage ;;
  esac
done
[ "$(id -u)" -eq 0 ] || { echo "Run this as root, for example with sudo." >&2; exit 1; }

server="$target/media-server/Upnp.App.MediaServer"
service_exists() { [ -e /etc/systemd/system/upnp-mediaserver.service ]; }

if [ -n "$uninstall" ]; then
  if service_exists && [ -x "$server" ]; then "$server" service uninstall; fi
  rm -f "$bin/sharpupnp-server" "$bin/sharpupnp-launcher" "$bin/sharpupnp-controller" "$bin/sharpupnp-controller-gui" "$bin/sharpupnp-player" \
    "$desktop" "$launcher_desktop"
  rm -rf /opt/sharpupnp
  echo "Removed."
  exit 0
fi

[ -d "$here/media-server" ] || { echo "Run this from the unpacked release archive." >&2; exit 1; }
[ "$here" != "$target" ] || { echo "Run the install.sh of the new archive." >&2; exit 1; }
[ -z "$media" ] || [ -d "$media" ] || { echo "No such folder: $media" >&2; exit 1; }

# An installed service is installed again, so that it runs the new program with the settings given now.
if service_exists && [ -n "$media" ]; then "$here/media-server/Upnp.App.MediaServer" service uninstall; fi
running=''
if service_exists && systemctl is-active --quiet upnp-mediaserver; then running=1; systemctl stop upnp-mediaserver; fi

mkdir -p "$target"
# Settings of an earlier installation are kept.
kept=''
if [ -f "$target/media-server/appsettings.json" ]; then
  kept="$(mktemp)"
  cp "$target/media-server/appsettings.json" "$kept"
fi
for part in media-server controller media-player licenses LICENSE THIRD-PARTY-NOTICES.md install.sh; do
  [ -e "$here/$part" ] || continue
  rm -rf "${target:?}/$part"
  cp -r "$here/$part" "$target/"
done
if [ -n "$kept" ]; then
  cp "$kept" "$target/media-server/appsettings.json"
  rm -f "$kept"
fi
# Readable by all, changeable by root only: the service runs as a user of its own.
chown -R root:root "$target"
chmod -R u=rwX,go=rX "$target"

mkdir -p "$bin"
ln -sfn "$server" "$bin/sharpupnp-server"
if [ -x "$server.Launcher" ]; then
  ln -sfn "$server.Launcher" "$bin/sharpupnp-launcher"
  mkdir -p "$(dirname "$launcher_desktop")"
  cat > "$launcher_desktop" <<ENTRY
[Desktop Entry]
Type=Application
Name=SharpUPnP Media Server Launcher
Exec=$server.Launcher
Categories=AudioVideo;Settings;
ENTRY
fi
ln -sfn "$target/controller/Upnp.App.Controller" "$bin/sharpupnp-controller"
ln -sfn "$target/controller/Upnp.App.Controller.Gui" "$bin/sharpupnp-controller-gui"
if [ -x "$target/media-player/Upnp.App.MediaPlayer" ]; then
  ln -sfn "$target/media-player/Upnp.App.MediaPlayer" "$bin/sharpupnp-player"
  mkdir -p "$(dirname "$desktop")"
  icon=''
  if [ -f "$here/sharpupnp-player.png" ]; then
    cp "$here/sharpupnp-player.png" "$target/"
    icon="Icon=$target/sharpupnp-player.png"
  fi
  cat > "$desktop" <<ENTRY
[Desktop Entry]
Type=Application
Name=SharpUPnP Media Player
Exec=$target/media-player/Upnp.App.MediaPlayer
Categories=AudioVideo;Player;
$icon
ENTRY
fi

if [ -n "$media" ]; then
  arguments=("--MediaServer:Folders:0=$media")
  [ -z "$ffmpeg" ] || arguments+=("--MediaServer:FFmpegPath=$ffmpeg")
  "$server" service install "${arguments[@]}"
  "$server" service start
elif [ -n "$running" ]; then
  systemctl start upnp-mediaserver
fi
echo "Installed in $target."
