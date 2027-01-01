<#
.SYNOPSIS
Builds the self-contained release archives into artifacts/release/<version>, each program as a single file,
and for Windows a setup (.msi) beside each. Nothing is uploaded or tagged.
All earlier builds below artifacts/release, of every version and target, are deleted first. Of a finished target
only the archive and the setup are kept: its staged folder and its publish output in apps/*/bin and obj are deleted.
Needs PowerShell 7.4 (pwsh); started from Windows PowerShell ("Run with PowerShell") it hands over to pwsh.
.PARAMETER Rid
The targets to build, one or several: win-x64, win-arm64, linux-x64, linux-arm64, osx-x64, osx-arm64.
Default: all of them. The macOS archives have no player.
.PARAMETER NoMediaInfo
Leaves MediaInfoLib out. The files get "-nomediainfo" in their names.
.PARAMETER NoSetup
Builds the archives only: no Windows setup (.msi).
.EXAMPLE
./publish-release.ps1
Builds everything for all targets.
.EXAMPLE
./publish-release.ps1 -Rid win-x64,linux-x64 -NoSetup
Builds the archives of two targets.
.EXAMPLE
./publish-release.ps1 -Rid linux-arm64 -NoMediaInfo
Builds one target without MediaInfoLib.
#>
param(
    [ValidateSet('win-x64', 'win-arm64', 'linux-x64', 'linux-arm64', 'osx-x64', 'osx-arm64')]
    [string[]] $Rid = @('win-x64', 'win-arm64', 'linux-x64', 'linux-arm64', 'osx-x64', 'osx-arm64'),
    [switch] $NoMediaInfo,
    [switch] $NoSetup
)
# Windows PowerShell 5.1 has to parse this whole file to get here: no ternary or other PowerShell 7 syntax in it.
if ($PSVersionTable.PSEdition -eq 'Desktop' -and $PSBoundParameters.Count -eq 0) {
    try { pwsh -NoProfile -ExecutionPolicy Bypass -File $PSCommandPath }
    finally { Read-Host 'Press Enter to close' }
    exit $LASTEXITCODE
}
if ($PSVersionTable.PSVersion -lt '7.4') { throw 'Run this script with PowerShell 7.4 or newer (pwsh).' }
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
Set-Location $PSScriptRoot

# Only what this run builds is left: nothing old can be taken for new.
$releases = Join-Path $PSScriptRoot 'artifacts/release'
if (Test-Path $releases) { Remove-Item $releases -Recurse -Force }

./build-packages.ps1

$version = (Get-Content VERSION -Raw).Trim()
$release = Join-Path $PSScriptRoot "artifacts/release/$version"
# The commit, as in the programs (Directory.Build.targets), so that two builds of one version can be told apart.
$commit = try { git describe --always --dirty '--exclude=*' 2>$null } catch { $null }
$build = if ($commit) { "$version-$commit" } else { $version }
$bundle = if ($NoMediaInfo) { 'false' } else { 'true' }
$suffix = if ($NoMediaInfo) { '-nomediainfo' } else { '' }

# Windows has no executable bit, so the modes are written here instead of being taken from the disk.
function New-TarGz([string] $Folder, [string] $Archive) {
    $file = [IO.File]::Create($Archive)
    $gzip = [IO.Compression.GZipStream]::new($file, [IO.Compression.CompressionLevel]::Optimal)
    $tar = [Formats.Tar.TarWriter]::new($gzip)
    try {
        $parent = Split-Path $Folder -Parent
        foreach ($item in Get-ChildItem $Folder -Recurse -File) {
            $name = [IO.Path]::GetRelativePath($parent, $item.FullName).Replace('\', '/')
            $entry = [Formats.Tar.PaxTarEntry]::new([Formats.Tar.TarEntryType]::RegularFile, $name)
            $runs = $item.Name -match '^(Upnp\.App\.(MediaServer(\.Launcher)?|MediaPlayer|Controller(\.Gui)?)|createdump|install\.sh)$'
            $entry.Mode = [IO.UnixFileMode]$(if ($runs) { 493 } else { 420 }) # 0755 : 0644
            $entry.DataStream = $item.OpenRead()
            try { $tar.WriteEntry($entry) } finally { $entry.DataStream.Dispose() }
        }
    }
    finally {
        $tar.Dispose()
        $gzip.Dispose()
        $file.Dispose()
    }
}

foreach ($target in $Rid) {
    $name = "SharpUPnP-$build-$target$suffix"
    $folder = Join-Path $release "staging/$name"

    # Project = folder. The launcher goes beside the server, where it looks for it.
    $apps = [ordered]@{ 'MediaServer' = 'media-server'; 'MediaServer.Launcher' = 'media-server'
        'Controller' = 'controller'; 'Controller.Gui' = 'controller' }
    # The player is set up for the LibVLC of Windows and Linux only.
    if (-not $target.StartsWith('osx')) { $apps['MediaPlayer'] = 'media-player' }
    foreach ($app in $apps.GetEnumerator()) {
        # LibVLC looks for its plugins in folders: the Windows player unpacks all it holds, the others only native code.
        $unpack = if ($app.Key -eq 'MediaPlayer' -and $target.StartsWith('win')) {
            'IncludeAllContentForSelfExtract' } else { 'IncludeNativeLibrariesForSelfExtract' }
        dotnet publish "apps/Upnp.App.$($app.Key)" -c Release -r $target --self-contained `
            -o (Join-Path $folder $app.Value) "-p:BundleMediaInfo=$bundle" `
            -p:PublishSingleFile=true -p:EnableCompressionInSingleFile=true "-p:$unpack=true"
        # Debug symbols of SkiaSharp and HarfBuzz: tens of megabytes beside the player.
        Remove-Item (Join-Path $folder "$($app.Value)/*.pdb")
    }
    Copy-Item LICENSE, THIRD-PARTY-NOTICES.md $folder
    # The player holds LibVLCSharp everywhere, and on Windows LibVLC too.
    if ($apps.Contains('MediaPlayer')) {
        New-Item -ItemType Directory (Join-Path $folder 'media-player/licenses') -Force | Out-Null
        Copy-Item licenses/LibVLC (Join-Path $folder 'media-player/licenses') -Recurse
    }
    # The full texts of what else is inside the programs (THIRD-PARTY-NOTICES.md).
    Copy-Item licenses/components (Join-Path $folder 'licenses') -Recurse

    if ($target.StartsWith('win')) {
        $archive = Join-Path $release "$name.zip"
        [IO.Compression.ZipFile]::CreateFromDirectory($folder, $archive, 'Optimal', $true)
        if (-not $NoSetup) {
            ./installer/build-msi.ps1 -Staging $folder -Arch $target.Substring(4) -Version $version `
                -Commit "$commit" -Output (Join-Path $release "$name.msi")
        }
    }
    else {
        if ($target.StartsWith('linux')) {
            Copy-Item installer/install.sh $folder
            $icon = 'assets/icons/Upnp.App.MediaPlayer.png'
            if (Test-Path $icon) { Copy-Item $icon (Join-Path $folder 'sharpupnp-player.png') }
        }
        New-TarGz $folder (Join-Path $release "$name.tar.gz")
    }
    # The archive holds it all: neither the staged folder nor what it was published from is kept beside it, which
    # would be gigabytes. What is locked by a running program stays and is said.
    Remove-Item $folder, "apps/*/bin/Release/*/$target", "apps/*/obj/Release/*/$target" -Recurse -Force `
        -ErrorAction Continue
}
Remove-Item (Join-Path $release 'staging') -Recurse -Force -ErrorAction Continue

Copy-Item installer/InstallInstructions.txt $release

Get-ChildItem $release -File -Filter 'SharpUPnP-*' |
    ForEach-Object { "$((Get-FileHash $_.FullName).Hash.ToLowerInvariant())  $($_.Name)" } |
    Set-Content (Join-Path $release 'SHA256SUMS.txt')
Get-ChildItem $release -File | Format-Table Name, Length
