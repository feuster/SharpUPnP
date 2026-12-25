#Requires -Version 7.4
<#
.SYNOPSIS
Builds the self-contained release archives into artifacts/release/<version>, each program as a single file,
for Windows a setup (.msi) beside each and for Linux an AppImage of the player. Nothing is uploaded or tagged.
.EXAMPLE
./publish-release.ps1
./publish-release.ps1 -Rid linux-arm64 -NoMediaInfo
#>
param(
    [ValidateSet('win-x64', 'win-arm64', 'linux-x64', 'linux-arm64', 'osx-x64', 'osx-arm64')]
    [string[]] $Rid = @('win-x64', 'win-arm64', 'linux-x64', 'linux-arm64', 'osx-x64', 'osx-arm64'),
    [switch] $NoMediaInfo,
    [switch] $NoSetup
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true
Set-Location $PSScriptRoot

./build-packages.ps1

$version = (Get-Content VERSION -Raw).Trim()
$release = Join-Path $PSScriptRoot "artifacts/release/$version"
$bundle = $NoMediaInfo ? 'false' : 'true'
$suffix = $NoMediaInfo ? '-nomediainfo' : ''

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
            $runs = $item.Name -match '^(Upnp\.App\.(MediaServer(\.Launcher)?|MediaPlayer|Controller)|createdump|install\.sh)$'
            $entry.Mode = [IO.UnixFileMode]($runs ? 493 : 420) # 0755 : 0644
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
    $name = "SharpUPnP-$version-$target$suffix"
    $folder = Join-Path $release "staging/$name"
    if (Test-Path $folder) { Remove-Item $folder -Recurse -Force }

    # Project = folder. The launcher goes beside the server, where it looks for it.
    $apps = [ordered]@{ 'MediaServer' = 'media-server'; 'MediaServer.Launcher' = 'media-server'
        'Controller' = 'controller' }
    # The player is set up for the LibVLC of Windows and Linux only.
    if (-not $target.StartsWith('osx')) { $apps['MediaPlayer'] = 'media-player' }
    foreach ($app in $apps.GetEnumerator()) {
        # LibVLC looks for its plugins in folders: the Windows player unpacks all it holds, the others only native code.
        $unpack = $app.Key -eq 'MediaPlayer' -and $target.StartsWith('win') ?
            'IncludeAllContentForSelfExtract' : 'IncludeNativeLibrariesForSelfExtract'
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
        if (Test-Path $archive) { Remove-Item $archive }
        [IO.Compression.ZipFile]::CreateFromDirectory($folder, $archive, 'Optimal', $true)
        if (-not $NoSetup) {
            ./installer/build-msi.ps1 -Staging $folder -Arch $target.Substring(4) -Version $version `
                -Output (Join-Path $release "$name.msi")
        }
    }
    else {
        if ($target.StartsWith('linux')) {
            Copy-Item installer/install.sh $folder
            $icon = 'assets/icons/Upnp.App.MediaPlayer.png'
            if (Test-Path $icon) { Copy-Item $icon (Join-Path $folder 'sharpupnp-player.png') }
        }
        New-TarGz $folder (Join-Path $release "$name.tar.gz")
        if ($target.StartsWith('linux') -and -not $NoSetup) {
            $arch = $target.EndsWith('arm64') ? 'aarch64' : 'x86_64'
            ./installer/build-appimage.ps1 -Staging $folder -Arch $arch -Version $version `
                -Output (Join-Path $release "SharpUPnP-Player-$version-$arch$suffix.AppImage")
        }
    }
}

Get-ChildItem $release -File -Filter 'SharpUPnP-*' |
    ForEach-Object { "$((Get-FileHash $_.FullName).Hash.ToLowerInvariant())  $($_.Name)" } |
    Set-Content (Join-Path $release 'SHA256SUMS.txt')
Get-ChildItem $release -File | Format-Table Name, Length
