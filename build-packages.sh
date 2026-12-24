#!/usr/bin/env bash
# Packs all libraries into artifacts/packages, in dependency order.
set -euo pipefail
cd "$(dirname "$0")"

rm -rf artifacts/nuget-cache/upnp.* artifacts/packages/Upnp.*.nupkg

for name in Core Ssdp WebServer Hosting Server Server.MediaInfo Client Controller; do
  dotnet pack "src/Upnp.$name" -c Release -o artifacts/packages
done
