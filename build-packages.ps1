#Requires -Version 7.4
# Packs all libraries into artifacts/packages, in dependency order.
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
Set-Location $PSScriptRoot

# A failed delete (e.g. locked DLL) must stop the script, or apps keep the old package.
foreach ($path in 'artifacts/nuget-cache/upnp.*', 'artifacts/packages/Upnp.*.nupkg') {
    if (Test-Path $path) { Remove-Item $path -Recurse -Force }
}

foreach ($name in 'Core', 'Ssdp', 'WebServer', 'Hosting', 'Server', 'Server.MediaInfo', 'Client', 'Controller') {
    dotnet pack "src/Upnp.$name" -c Release -o artifacts/packages
}
