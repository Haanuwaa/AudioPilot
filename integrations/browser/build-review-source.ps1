#Requires -Version 7.2
# Build the extension from an isolated copy of just the inputs supplied to AMO.
[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$version = (Get-Content (Join-Path $PSScriptRoot 'manifest.json') -Raw | ConvertFrom-Json).version
if ($version -notmatch '\A[0-9]+\.[0-9]+\.[0-9]+\z') { throw 'Expected a three-part extension version.' }
$output = Join-Path $root 'artifacts/browser-review'
$name = "AudioPilot-Browser-firefox-$version"
$draft = Join-Path $output "$name-draft.zip"
$hash = (Get-FileHash -LiteralPath $draft -Algorithm SHA256).Hash
$inputs = @('LICENSE', 'AudioPilot/Images/audiopilot.ico')
$inputs += 'build.ps1', 'manifest.json', 'messages.json', 'PRIVACY.md', 'background.js', 'media.js',
    'soundcloud.js', 'popup.html', 'popup.js', 'popup.css' | ForEach-Object { "integrations/browser/$_" }
$work = Join-Path $output ([Guid]::NewGuid().ToString('N'))
$source = Join-Path $work 'source.zip'
$null = New-Item -ItemType Directory -Path $work
try {
    $archive = [IO.Compression.ZipFile]::Open($source, 'Create')
    try {
        # Use the store package's fixed ZIP timestamp, independent of checkout and build times.
        $timestamp = [DateTimeOffset]::UnixEpoch.AddYears(10)
        foreach ($file in $inputs) {
            $entry = $archive.CreateEntry($file)
            $entry.LastWriteTime = $timestamp
            $stream = $entry.Open()
            try { $stream.Write([IO.File]::ReadAllBytes((Join-Path $root $file))) }
            finally { $stream.Dispose() }
        }
        $readme = $archive.CreateEntry('README.txt')
        $readme.LastWriteTime = $timestamp
        $writer = [IO.StreamWriter]::new($readme.Open())
        try {
            $writer.WriteLine(@"
AudioPilot for desktop Firefox $version

Build environment: Windows 11, PowerShell $($PSVersionTable.PSVersion), no third-party modules.
Install PowerShell from https://github.com/PowerShell/PowerShell/releases/tag/v$($PSVersionTable.PSVersion)
using the MSI matching your CPU. No Node.js, .NET SDK or browser is needed to build.

1. Extract this source ZIP to an empty folder, preserving the directory structure.
2. In that folder run the following in PowerShell:
   pwsh -NoProfile -File ./integrations/browser/build.ps1 -StoreDraft
3. The Firefox submission is artifacts/browser-review/$name-draft.zip
   SHA-256: $hash
   Ignore the separate Chromium build. Its Chrome Web Store public key is excluded from both store packages.

The script transforms manifest.json and messages.json, extracts the PNG icons from the ICO
and copies the readable JavaScript, HTML and CSS unchanged. There is no bundler or minifier.
The extension uses an optional local native messaging connection to AudioPilot on Windows.
No website account is required. This source bundle builds only the extension.
"@)
        } finally { $writer.Dispose() }
    } finally { $archive.Dispose() }
    $copy = Join-Path $work 'isolated'
    [IO.Compression.ZipFile]::ExtractToDirectory($source, $copy)
    & (Join-Path $copy 'integrations/browser/build.ps1') -StoreDraft | Out-Null
    $rebuilt = Join-Path $copy "artifacts/browser-review/$name-draft.zip"
    if ((Get-FileHash -LiteralPath $rebuilt -Algorithm SHA256).Hash -ne $hash) {
        throw 'The source archive did not reproduce the Firefox submission.'
    }
    Copy-Item -LiteralPath $source -Destination (Join-Path $output "$name-source.zip")
    Write-Output "Firefox source reproduced $hash"
} finally {
    if ([IO.Path]::GetDirectoryName($work) -eq $output) { Remove-Item -LiteralPath $work -Recurse -Force }
}
