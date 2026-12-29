#Requires -Version 7.2
[CmdletBinding(DefaultParameterSetName = 'Development')]
param(
    [Parameter(ParameterSetName = 'Test', Mandatory)]
    [ValidateSet('http://localhost')][string]$TestOrigin,
    [Parameter(ParameterSetName = 'Store', Mandatory)]
    [switch]$StoreDraft
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
$root = (Resolve-Path (Join-Path $PSScriptRoot '../..')).Path
$output = Join-Path $root $(if ($StoreDraft) { 'artifacts/browser-review' }
    elseif ($TestOrigin) { 'artifacts/browser-test' }
    else { 'artifacts/browser' })
# Match the ID accepted by the installed companion in Firefox and Floorp.
$firefoxId = 'audiopilot@haanuwaa.github.io'
$manifestJson = Get-Content (Join-Path $PSScriptRoot 'manifest.json') -Raw
$version = ($manifestJson | ConvertFrom-Json -AsHashtable).version
if ($version -isnot [string] -or $version -cnotmatch '\A(?:0|[1-9][0-9]{0,4})(?:\.(?:0|[1-9][0-9]{0,4})){2}\z' -or
    $version -eq '0.0.0' -or ([version]$version).Major -gt 65535 -or
    ([version]$version).Minor -gt 65535 -or ([version]$version).Build -gt 65535) {
    throw 'Expected a three-part browser extension version with components from 0 to 65535.'
}
$ico = [System.IO.File]::ReadAllBytes((Join-Path $root 'AudioPilot/Images/audiopilot.ico'))
$checksums = @()
foreach ($family in 'chromium', 'firefox') {
    $folder = Join-Path $output $family
    $null = New-Item -Path $folder -ItemType Directory -Force
    $manifest = $manifestJson | ConvertFrom-Json -AsHashtable
    # The Chrome Web Store public key keeps unpacked Chrome and Edge on the same ID.
    if ($StoreDraft -or $family -eq 'firefox') { $manifest.Remove('key') }
    if ($family -eq 'firefox') {
        $manifest.background = @{ scripts = @('media.js', 'soundcloud.js', 'background.js') }
        $manifest.browser_specific_settings = [ordered]@{
            # Desktop Firefox only. Adding gecko_android would enable a mobile listing.
            gecko = [ordered]@{
                id = $firefoxId
                strict_min_version = '140.0'
                # Mozilla includes local native messaging in the data transmission disclosure.
                data_collection_permissions = [ordered]@{
                    required = @('browsingActivity', 'websiteContent', 'websiteActivity')
                    optional = @('technicalAndInteraction')
                }
            }
        }
    }
    else {
        $manifest.background = @{ service_worker = 'background.js' }
        $manifest.minimum_chrome_version = '120'
    }
    if ($TestOrigin) {
        $manifest.name += ' (localhost test)'
        $manifest.host_permissions = @("$TestOrigin/*")
    }
    $manifest | ConvertTo-Json -Depth 10 | Set-Content (Join-Path $folder 'manifest.json') -Encoding utf8NoBOM
    $files = 'background.js','media.js','soundcloud.js','popup.html','popup.js','popup.css'
    foreach ($file in $files) {
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot $file) -Destination $folder
    }
    # Extract the same small-size PNG frames used in the tray. No graphics toolchain required.
    $paths = @('manifest.json', 'LICENSE', 'PRIVACY.md') + $files
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'PRIVACY.md') -Destination $folder
    Copy-Item -LiteralPath (Join-Path $root 'LICENSE') -Destination $folder
    for ($i = 0; $i -lt [BitConverter]::ToUInt16($ico, 4); $i++) {
        $entry = 6 + 16 * $i
        $size = [string]$ico[$entry]
        if (!$manifest.icons.Contains($size)) { continue }
        $offset = [BitConverter]::ToInt32($ico, $entry + 12)
        $length = [BitConverter]::ToInt32($ico, $entry + 8)
        if ([BitConverter]::ToUInt32($ico, $offset) -ne 0x474E5089) { throw "Expected PNG icon at size $size" }
        $file = $manifest.icons[$size]
        [IO.File]::WriteAllBytes((Join-Path $folder $file), [byte[]]$ico[$offset..($offset+$length-1)])
        $paths += $file
    }
    foreach ($icon in $manifest.icons.Values) {
        if ($icon -notin $paths) { throw "Missing icon $icon" }
    }
    $texts = Get-Content (Join-Path $PSScriptRoot 'messages.json') -Raw | ConvertFrom-Json -AsHashtable
    foreach ($lang in $texts.Keys) {
        $dir = Join-Path $folder "_locales/$lang"
        $null = New-Item -ItemType Directory -Path $dir -Force
        # Identify the browser's actual catalog, including language fallbacks.
        $messages = [ordered]@{ popupLocale = @{ message = $lang } }
        foreach ($key in $texts.en.Keys) {
            if (!$texts[$lang][$key]) { throw "Missing $key in $lang" }
            $messages[$key] = @{ message = $texts[$lang][$key] }
        }
        $messages | ConvertTo-Json | Set-Content (Join-Path $dir 'messages.json') -Encoding utf8NoBOM
        $paths += "_locales/$lang/messages.json"
    }
    if (!$TestOrigin) {
        $suffix = if ($StoreDraft) { '-draft' } else { '' }
        $zipPath = Join-Path $output "AudioPilot-Browser-$family-$($manifest.version)$suffix.zip"
        $stream = [System.IO.File]::Create($zipPath)
        try {
            $archive = [System.IO.Compression.ZipArchive]::new($stream, 'Create')
            try {
                foreach ($relative in $paths) {
                    $entry = $archive.CreateEntry($relative)
                    $entry.LastWriteTime = [DateTimeOffset]::UnixEpoch.AddYears(10)
                    $dest = $entry.Open()
                    try {
                        $dest.Write([System.IO.File]::ReadAllBytes((Join-Path $folder $relative)))
                    } finally { $dest.Dispose() }
                }
            } finally { $archive.Dispose() }
        } finally { $stream.Dispose() }
        if ($StoreDraft) {
            $archive = [System.IO.Compression.ZipFile]::OpenRead($zipPath)
            try {
                $entry = $archive.GetEntry('manifest.json')
                $reader = [System.IO.StreamReader]::new($entry.Open())
                try { $draft = $reader.ReadToEnd() | ConvertFrom-Json -AsHashtable }
                finally { $reader.Dispose() }
                if ($family -eq 'firefox' -and ($draft.browser_specific_settings.Contains('gecko_android') -or
                    $draft.browser_specific_settings.gecko.id -cne $firefoxId)) {
                    throw 'Expected the desktop Firefox extension identity and platform.'
                }
                if ($draft.Contains('key') -or $draft.Contains('host_permissions') -or
                    $draft.incognito -ne 'not_allowed' -or $draft.permissions.Count -ne 5 -or
                    (Compare-Object $draft.permissions @('activeTab', 'scripting', 'nativeMessaging', 'alarms', 'storage')) -or
                    (Compare-Object $draft.optional_host_permissions @('https://*/*', 'http://*/*')) -or
                    $draft.Contains('content_scripts') -or $draft.Contains('externally_connectable') -or
                    $archive.Entries.Count -ne $paths.Count -or (Compare-Object $paths $archive.Entries.FullName)) {
                    throw "Unexpected permissions or files in $zipPath"
                }
            } finally { $archive.Dispose() }
            $hash = Get-FileHash -LiteralPath $zipPath -Algorithm SHA256
            $checksums += "$($hash.Hash.ToLowerInvariant())  $([IO.Path]::GetFileName($zipPath))"
            $hash
        }
    }
    Write-Output $folder
}
if ($StoreDraft) {
    $checksums | Set-Content -LiteralPath (Join-Path $output 'SHA256SUMS.txt') -Encoding utf8NoBOM
}
