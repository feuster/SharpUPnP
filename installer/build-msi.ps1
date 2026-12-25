#Requires -Version 7.4
# Builds the Windows setup from a staged release folder (publish-release.ps1 calls this).
param(
    [Parameter(Mandatory)] [string] $Staging,
    [Parameter(Mandatory)] [ValidateSet('x64', 'arm64')] [string] $Arch,
    [Parameter(Mandatory)] [string] $Version,
    [Parameter(Mandatory)] [string] $Output,
    [string] $Commit = ''
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
Set-Location (Split-Path $PSScriptRoot -Parent)

# WiX 5.0.0 is pinned in .config/dotnet-tools.json: later versions ask for a maintenance fee.
dotnet tool restore
$extensions = 'UI', 'Util', 'Firewall' | ForEach-Object { "WixToolset.$_.wixext" }
foreach ($extension in $extensions) { dotnet wix extension add "$extension/5.0.0" }

$options = @('-arch', $Arch, '-pdbtype', 'none', '-d', "Staging=$Staging", '-d', "Version=$Version",
    '-d', "Here=$PSScriptRoot", '-o', $Output)
# Windows Installer's version is numbers only: the commit goes into the description.
$options += '-d', "Build=$(if ($Commit) { "$Version ($Commit)" } else { $Version })"
foreach ($extension in $extensions) { $options += '-ext', $extension }
# Optional pictures: 493x312 and 493x58 pixels, 24 bit BMP, and an .ico.
foreach ($picture in @{ DialogBmp = 'setup/dialog.bmp'; BannerBmp = 'setup/banner.bmp'; SetupIcon = 'icons/setup.ico' }.GetEnumerator()) {
    $file = Join-Path $PWD "assets/$($picture.Value)"
    if (Test-Path $file) { $options += '-d', "$($picture.Key)=$file" }
}
# The licence dialog: MIT and below it what else the staged release holds.
$license = "$Output.license.rtf"
& "$PSScriptRoot/make-license-rtf.ps1" -Staging $Staging -Output $license
$options += '-d', "LicenseRtf=$license"
dotnet wix build installer/sharpupnp.wxs @options
Remove-Item $license
