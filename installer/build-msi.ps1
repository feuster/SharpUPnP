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
    '-d', "Here=$PSScriptRoot")
# Windows Installer's version is numbers only: the commit goes into the description.
$options += '-d', "Build=$(if ($Commit) { "$Version ($Commit)" } else { $Version })"
foreach ($extension in $extensions) { $options += '-ext', $extension }
# One for all languages of this build: a transform must change texts only.
$options += '-d', "ProductCode=$([guid]::NewGuid().ToString('B').ToUpperInvariant())"
# Optional pictures: 493x312 and 493x58 pixels, 24 bit BMP, and an .ico.
foreach ($picture in @{ DialogBmp = 'setup/dialog.bmp'; BannerBmp = 'setup/banner.bmp'; SetupIcon = 'icons/setup.ico' }.GetEnumerator()) {
    $file = Join-Path $PWD "assets/$($picture.Value)"
    if (Test-Path $file) { $options += '-d', "$($picture.Key)=$file" }
}
# The licence dialog: MIT and below it what else the staged release holds.
$license = "$Output.license.rtf"
& "$PSScriptRoot/make-license-rtf.ps1" -Staging $Staging -Output $license
$options += '-d', "LicenseRtf=$license"
# One setup for all languages: English, and for each other file in lang a transform stored inside it, named by its
# language number. Windows Installer applies the one that matches the display language of Windows.
function Build-Msi([string] $culture, [string] $msi) {
    dotnet wix build installer/sharpupnp.wxs @options -culture $culture -loc "installer/lang/$culture.wxl" -o $msi
}

# The installer's COM objects take no direct calls from PowerShell.
function Invoke-Com($object, [string] $name, [string] $kind, [object[]] $arguments) {
    $object.GetType().InvokeMember($name, $kind, $null, $object, $arguments)
}

$work = "$Output.languages"
New-Item -ItemType Directory -Force $work | Out-Null
Build-Msi 'en-US' $Output
$transforms = [ordered]@{}
foreach ($file in Get-ChildItem "$PSScriptRoot/lang/*.wxl" | Where-Object BaseName -ne 'en-US') {
    $lcid = ([xml](Get-Content $file -Raw -Encoding utf8)).SelectSingleNode("//*[@Id='Language']").Value
    Build-Msi $file.BaseName "$work/$lcid.msi"
    dotnet wix msi transform -t language $Output "$work/$lcid.msi" -out "$work/$lcid.mst"
    $transforms[$lcid] = (Resolve-Path "$work/$lcid.mst").Path
}

$installer = New-Object -ComObject WindowsInstaller.Installer
$database = Invoke-Com $installer OpenDatabase InvokeMethod @((Resolve-Path $Output).Path, 1)
$view = Invoke-Com $database OpenView InvokeMethod @('SELECT `Name`, `Data` FROM `_Storages`')
Invoke-Com $view Execute InvokeMethod $null | Out-Null
foreach ($lcid in $transforms.Keys) {
    $record = Invoke-Com $installer CreateRecord InvokeMethod @(2)
    Invoke-Com $record StringData SetProperty @(1, $lcid) | Out-Null
    Invoke-Com $record SetStream InvokeMethod @(2, $transforms[$lcid]) | Out-Null
    Invoke-Com $view Modify InvokeMethod @(3, $record) | Out-Null
}
Invoke-Com $view Close InvokeMethod $null | Out-Null
# The summary names the platform and the languages the setup speaks.
$summary = Invoke-Com $database SummaryInformation GetProperty @(1)
$platform = (Invoke-Com $summary Property GetProperty @(7)).Split(';')[0]
Invoke-Com $summary Property SetProperty @(7, "$platform;$(@('1033') + $transforms.Keys -join ',')") | Out-Null
Invoke-Com $summary Persist InvokeMethod $null | Out-Null
Invoke-Com $database Commit InvokeMethod $null | Out-Null
# Closes the file.
foreach ($object in $record, $summary, $view, $database, $installer) {
    [Runtime.InteropServices.Marshal]::FinalReleaseComObject($object) | Out-Null
}
Remove-Item $license
Remove-Item $work -Recurse
