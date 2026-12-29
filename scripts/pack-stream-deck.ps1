[CmdletBinding()]
param([Parameter(Mandatory)][string]$PublishDir, [switch]$VerifyOnly)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$id = 'com.haanuwaa.audiopilot'
$source = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot "../integrations/stream-deck/$id.sdPlugin")).Path
$destination = Join-Path (Resolve-Path -LiteralPath $PublishDir).Path "$id.streamDeckPlugin"
$manifest = Get-Content -Raw -LiteralPath (Join-Path $source 'manifest.json') | ConvertFrom-Json
if ($manifest.UUID -cne $id -or $manifest.CodePath -cne 'plugin.js' -or $manifest.Version -notmatch '^\d+(\.\d+){3}$') {
    throw 'Invalid Stream Deck manifest.'
}

# The Elgato package is a ZIP with one .sdPlugin folder. CI also packs with
# the pinned vendor CLI and compares every entry with this offline payload.
[string[]]$files = foreach ($item in Get-ChildItem -LiteralPath $source -Force -Recurse) {
    if ($item.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Redirected Stream Deck source.' }
    if ($item.PSIsContainer) { continue }
    $name = [IO.Path]::GetRelativePath($source, $item.FullName).Replace('\', '/')
    if ($name -cnotmatch '^(?:manifest\.json|(?:plugin|actions|locale)\.js|routine\.html|[a-z]{2}(?:_[A-Z]{2})?\.json|images/[\w@-]+\.(?:png|svg))$') {
        throw "Unexpected Stream Deck source: $name"
    }
    $name
}
foreach ($required in 'manifest.json','plugin.js','actions.js','locale.js','routine.html','images/plugin.png') {
    if ($files -cnotcontains $required) { throw "Missing Stream Deck source: $required" }
}
[Array]::Sort($files, [StringComparer]::Ordinal)
if (!$VerifyOnly) {
    $temporary = "$destination.$([Guid]::NewGuid().ToString('N')).tmp"
    try {
        $zip = [IO.Compression.ZipFile]::Open($temporary, 'Create')
        try {
            foreach ($name in $files) {
                $entry = $zip.CreateEntry("$id.sdPlugin/$name")
                $entry.LastWriteTime = [DateTimeOffset]::new(2000, 1, 1, 0, 0, 0, [TimeSpan]::Zero)
                $output = $entry.Open()
                try { $output.Write([IO.File]::ReadAllBytes((Join-Path $source $name))) }
                finally { $output.Dispose() }
            }
        } finally { $zip.Dispose() }
        [IO.File]::Move($temporary, $destination, $true)
    } finally { [IO.File]::Delete($temporary) }
}
$zip = [IO.Compression.ZipFile]::OpenRead($destination)
try {
    if ($zip.Entries.Count -ne $files.Count) { throw 'Unexpected Stream Deck package entry count.' }
    foreach ($name in $files) {
        $entry = $zip.GetEntry("$id.sdPlugin/$name")
        $file = Get-Item -LiteralPath (Join-Path $source $name)
        if (!$entry -or $entry.Length -ne $file.Length) { throw "Missing or invalid Stream Deck entry: $name" }
        $stream = $entry.Open()
        try {
            if ((Get-FileHash -InputStream $stream).Hash -cne (Get-FileHash -LiteralPath $file.FullName).Hash) {
                throw "Stream Deck entry differs from source: $name"
            }
        } finally { $stream.Dispose() }
    }
} finally { $zip.Dispose() }
Write-Host "Verified Stream Deck $($manifest.Version) ($($files.Count) files)."
