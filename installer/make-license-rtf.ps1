# Writes the licence text of the setup: the MIT license of SharpUPnP, below it the third-party notices and the full
# texts of the components that are in the staged release. Run from the repository root.
param(
    [Parameter(Mandatory)] [string] $Staging,
    [Parameter(Mandatory)] [string] $Output
)
$ErrorActionPreference = 'Stop'

# The dialog shows RTF: hard-wrapped lines are joined, it wraps them itself.
function ConvertTo-Paragraphs([string] $text) {
    foreach ($block in ($text -replace "`r", '') -split "`n\s*`n") {
        $lines = @($block -split "`n" | ForEach-Object Trim | Where-Object { $_ })
        if (-not $lines) { continue }
        # A table or a list keeps a line for each row.
        if ($lines[0] -match '^([-*|] |\|)') {
            ($lines | Where-Object { $_ -notmatch '^\|[-| ]+\|$' }) -join "`n"
        }
        else { $lines -join ' ' }
    }
}

function ConvertTo-Rtf([string] $text) {
    $escaped = $text -replace '\\', '\\' -replace '\{', '\{' -replace '\}', '\}' -replace "`n", "\line "
    [regex]::Replace($escaped, '[^\x00-\x7F]', { param($c) "\u$([int16]::CreateTruncating([int][char]$c.Value))?" })
}

# Markdown marks are of no use in the dialog.
function Read-Markdown([string] $path) {
    (Get-Content $path -Raw -Encoding utf8) -replace '\[([^\]]+)\]\(([^)]+)\)', '$1 ($2)' -replace '<(https?:[^>]+)>', '$1' `
        -replace '(?m)^#+ *', '' -replace '\*\*|`', ''
}

$rtf = [Text.StringBuilder]::new('{\rtf1\ansi\deff0{\fonttbl{\f0 Segoe UI;}}\fs18 ')
function Add-Section([string] $title, [string] $text) {
    if ($title) { [void]$rtf.Append("\b $(ConvertTo-Rtf $title)\b0\par\par`n") }
    foreach ($paragraph in ConvertTo-Paragraphs $text) { [void]$rtf.Append("$(ConvertTo-Rtf $paragraph)\par\par`n") }
}

Add-Section 'SharpUPnP: MIT License' ((Get-Content (Join-Path $Staging 'LICENSE') -Raw) -replace '^\s*MIT License', '')
Add-Section '' (Read-Markdown (Join-Path $Staging 'THIRD-PARTY-NOTICES.md'))

# What the setup installs; the AppImage runtime is part of the Linux player only.
$files = Get-ChildItem (Join-Path $Staging 'licenses'), (Join-Path $Staging '*/licenses') -Recurse -File |
    Where-Object Name -ne 'AppImage-runtime.txt' | Sort-Object Name, FullName
$seen = [Collections.Generic.HashSet[string]]::new()
foreach ($file in $files) {
    $text = Get-Content $file.FullName -Raw -Encoding utf8
    if ($file.Extension -eq '.html') {
        $text = [Net.WebUtility]::HtmlDecode(($text -replace '(?s)<(style|script|head).*?</\1>', '' `
            -replace '(?i)<(p|br|h\d|li|div|tr)[^>]*>', "`n`n" -replace '<[^>]+>', ''))
    }
    # LibVLC brings the LGPL once more.
    if ($seen.Add($text)) {
        $title = if ($file.Name -eq 'License.html') { $file.Directory.Name } else { $file.BaseName }
        Add-Section $title $text
    }
}
[void]$rtf.Append('}')
Set-Content $Output $rtf.ToString() -Encoding ascii
