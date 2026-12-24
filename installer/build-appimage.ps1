#Requires -Version 7.4
# Builds the player AppImage from a staged Linux release folder (publish-release.ps1 calls this).
param(
    [Parameter(Mandatory)] [string] $Staging,
    [Parameter(Mandatory)] [ValidateSet('x86_64', 'aarch64')] [string] $Arch,
    [Parameter(Mandatory)] [string] $Version,
    [Parameter(Mandatory)] [string] $Output
)
$ErrorActionPreference = 'Stop'
$PSNativeCommandUseErrorActionPreference = $true

if ($IsWindows -and -not (Get-Command wsl -ErrorAction SilentlyContinue)) {
    Write-Warning "No WSL: $(Split-Path $Output -Leaf) is not built."
    return
}

# Fixed releases, checked before use. The tool runs here; the runtime goes into the AppImage.
$tools = Join-Path (Split-Path $PSScriptRoot -Parent) 'artifacts/appimage-tools'
New-Item $tools -ItemType Directory -Force | Out-Null
function Get-Pinned([string] $Name, [string] $Url, [string] $Sha256) {
    $file = Join-Path $tools $Name
    if (-not (Test-Path $file) -or (Get-FileHash $file).Hash -ne $Sha256) { Invoke-WebRequest $Url -OutFile $file }
    if ((Get-FileHash $file).Hash -ne $Sha256) { throw "Checksum of $Url does not match." }
    $file
}
$tool = Get-Pinned 'appimagetool-1.9.1-x86_64.AppImage' `
    'https://github.com/AppImage/appimagetool/releases/download/1.9.1/appimagetool-x86_64.AppImage' `
    'ed4ce84f0d9caff66f50bcca6ff6f35aae54ce8135408b3fa33abfc3cb384eb0'
$runtimes = @{ x86_64 = '2fca8b443c92510f1483a883f60061ad09b46b978b2631c807cd873a47ec260d'
    aarch64 = '00cbdfcf917cc6c0ff6d3347d59e0ca1f7f45a6df1a428a0d6d8a78664d87444' }
$runtime = Get-Pinned "runtime-20251108-$Arch" `
    "https://github.com/AppImage/type2-runtime/releases/download/20251108/runtime-$Arch" $runtimes[$Arch]

$script = Join-Path $PSScriptRoot 'build-appimage.sh'
if ($IsWindows) {
    $paths = $script, $Staging, $Output, $tool, $runtime |
        ForEach-Object { (wsl wslpath -a ($_.Replace('\', '/'))).Trim() }
    wsl bash $paths[0] $paths[1] $Arch $Version $paths[2] $paths[3] $paths[4]
}
else { bash $script $Staging $Arch $Version $Output $tool $runtime }
