[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PublishDir,
    [Parameter(Mandatory)][ValidateSet('win-x86', 'win-x64', 'win-arm64')][string]$RuntimeIdentifier,
    [Parameter(Mandatory)][string]$Version,
    [ValidateSet('SelfContained', 'FrameworkDependent')][string]$DeploymentMode = 'SelfContained'
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$validator = Join-Path $PSScriptRoot '../validate-publish-payload.ps1'
$source = (Resolve-Path -LiteralPath $PublishDir).Path
$testParent = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../../artifacts/testresults/payload'))
$fixture = Join-Path $testParent ([Guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $fixture -Force | Out-Null
Copy-Item -Path (Join-Path $source '*') -Destination $fixture -Recurse -Force
$arguments = @{ PublishDir = $fixture; RuntimeIdentifier = $RuntimeIdentifier; Version = $Version; DeploymentMode = $DeploymentMode }
try {
    & $validator @arguments -WriteManifest
    & $validator @arguments
    foreach ($file in @('AudioPilot.BrowserHost.exe', 'audiopilot.gecko.json')) {
        $unexpected = Join-Path $fixture $file
        Set-Content -LiteralPath $unexpected -Value 'fixture'
        try {
            & $validator @arguments -FromArchive
            throw "Portable validation accepted $file"
        } catch {
            if ($_.Exception.Message -notlike 'MSI-only browser integration*') { throw }
        } finally { Remove-Item -LiteralPath $unexpected }
    }
    $manifestText = Get-Content -LiteralPath "$fixture.payload.json" -Raw
    # A valid assembly at the expected path can still lack the model. Check the
    # initial MSI/publish gate and the archive gate without relying on manifest hashes.
    $desktop = Join-Path $fixture 'AudioPilot.dll'
    $savedDesktop = [IO.File]::ReadAllBytes($desktop)
    try {
        Copy-Item -LiteralPath (Join-Path $fixture 'AudioPilot.Core.dll') -Destination $desktop -Force
        foreach ($fromArchive in @($false, $true)) {
            $rejected = $false
            try { & $validator @arguments -FromArchive:$fromArchive -WriteManifest:(!$fromArchive) }
            catch { if ($_.Exception.Message -notlike 'Missing embedded speech model*') { throw }; $rejected = $true }
            if (-not $rejected) { throw 'A release profile without the embedded speech model was accepted.' }
        }
    }
    finally { [IO.File]::WriteAllBytes($desktop, $savedDesktop) }
    $plugin = Join-Path $fixture 'com.haanuwaa.audiopilot.streamDeckPlugin'
    $savedPlugin = [IO.File]::ReadAllBytes($plugin)
    try {
        # A modified script can have the same name, length and entry count.
        $archive = [IO.Compression.ZipFile]::Open($plugin, 'Update')
        try {
            $stream = $archive.GetEntry('com.haanuwaa.audiopilot.sdPlugin/plugin.js').Open()
            try { $stream.WriteByte(0) } finally { $stream.Dispose() }
        } finally { $archive.Dispose() }
        foreach ($fromArchive in @($false, $true)) {
            $rejected = $false
            try { & $validator @arguments -FromArchive:$fromArchive }
            catch { if ($_.Exception.Message -notlike 'Stream Deck entry differs from source: plugin.js') { throw }; $rejected = $true }
            if (-not $rejected) { throw 'Modified Stream Deck plugin accepted.' }
        }
    }
    finally { [IO.File]::WriteAllBytes($plugin, $savedPlugin) }
    $cases = @(
        @{ Name = 'missing-stream-deck'; File = 'com.haanuwaa.audiopilot.streamDeckPlugin'; Pattern = 'Incomplete publish payload' },
        @{ Name = 'missing-readme'; File = 'README.txt'; Pattern = 'Incomplete publish payload' },
        @{ Name = 'missing-license'; File = 'licenses/LICENSE'; Pattern = 'Incomplete publish payload' },
        @{ Name = 'missing-runtimeconfig'; File = 'AudioPilot.Cli.runtimeconfig.json'; Pattern = 'Incomplete publish payload' },
        @{ Name = 'missing-dependency'; File = 'NAudio.Wasapi.dll'; Pattern = 'Incomplete publish payload' },
        @{ Name = 'missing-spanish-satellite'; File = 'es/AudioPilot.Core.resources.dll'; Pattern = 'Incomplete publish payload' }
    )
    if ($DeploymentMode -eq 'SelfContained') { $cases += @{ Name = 'missing-runtime'; File = 'hostpolicy.dll'; Pattern = 'Incomplete publish payload' } }
    foreach ($case in $cases) {
        $file = Join-Path $fixture $case.File
        Move-Item -LiteralPath $file -Destination "$file.saved"
        try {
            $rejected = $false
            try { & $validator @arguments } catch { if ($_.Exception.Message -notmatch $case.Pattern) { throw }; $rejected = $true }
            if (-not $rejected) { throw "Invalid payload accepted: $($case.Name)" }
        }
        finally { Move-Item -LiteralPath "$file.saved" -Destination $file }
        Write-Host "Payload rejection passed: $($case.Name)"
    }
    $notice = Join-Path $fixture 'licenses/LICENSE'
    $noticeBytes = [IO.File]::ReadAllBytes($notice)
    try {
        [IO.File]::WriteAllBytes($notice, [byte[]]::new(0))
        $rejected = $false
        try { & $validator @arguments -FromArchive } catch { if ($_.Exception.Message -notlike '*Empty publish notice*') { throw }; $rejected = $true }
        if (-not $rejected) { throw 'Empty publish notice accepted.' }
    }
    finally { [IO.File]::WriteAllBytes($notice, $noticeBytes) }
    $flatNotice = Join-Path $fixture 'LICENSE'
    try {
        [IO.File]::WriteAllBytes($flatNotice, $noticeBytes)
        $rejected = $false
        try { & $validator @arguments -FromArchive } catch { if ($_.Exception.Message -notlike '*Legal documents must be stored in licenses*') { throw }; $rejected = $true }
        if (-not $rejected) { throw 'Flat legal document accepted in an archived payload.' }
    }
    finally { Remove-Item -LiteralPath $flatNotice -Force }
    foreach ($field in @('schema', 'commit', 'sourceHash', 'rid', 'deploymentMode')) {
        $manifest = $manifestText | ConvertFrom-Json -AsHashtable
        $manifest[$field] = 'stale'
        $manifest | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath "$fixture.payload.json"
        $rejected = $false
        try { & $validator @arguments } catch { if ($_.Exception.Message -notlike '*provenance is stale*') { throw }; $rejected = $true }
        if (-not $rejected) { throw "Invalid provenance accepted: $field" }
        Write-Host "Payload rejection passed: stale-$field"
    }
    Set-Content -LiteralPath "$fixture.payload.json" -Value $manifestText
    $hostPath = Join-Path $fixture $(if ($DeploymentMode -eq 'SelfContained') { 'hostfxr.dll' } else { 'AudioPilot.Cli.exe' })
    $bytes = [IO.File]::ReadAllBytes($hostPath)
    $wrongBytes = [byte[]]$bytes.Clone()
    $offset = [BitConverter]::ToInt32($bytes, 0x3c) + 4
    $wrongBytes[$offset] = 0
    [IO.File]::WriteAllBytes($hostPath, $wrongBytes)
    $rejected = $false
    try { & $validator @arguments } catch { if ($_.Exception.Message -notlike '*architecture mismatch*') { throw }; $rejected = $true }
    if (-not $rejected) { throw 'Mixed-architecture payload accepted.' }
    [IO.File]::WriteAllBytes($hostPath, $bytes)
    Add-Content -LiteralPath (Join-Path $fixture 'licenses/LICENSE') -Value 'changed after publish'
    $rejected = $false
    try { & $validator @arguments } catch { if ($_.Exception.Message -notlike '*changed after publishing*') { throw }; $rejected = $true }
    if (-not $rejected) { throw 'Modified publish file accepted.' }
    [IO.File]::WriteAllBytes($notice, $noticeBytes)

    # An ignored nested copy still inherits the parent HEAD, but has no tracked build inputs.
    $nested = Join-Path $fixture 'ignored-source'
    $scriptCopy = Join-Path $nested 'scripts/validate-publish-payload.ps1'
    New-Item -ItemType Directory -Path (Join-Path $nested 'scripts/lib'), (Join-Path $nested 'AudioPilot.Core/Localization') -Force | Out-Null
    Copy-Item -LiteralPath $validator -Destination $scriptCopy
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../pack-stream-deck.ps1') -Destination (Join-Path $nested 'scripts')
    $deck = New-Item -ItemType Directory -Path (Join-Path $nested 'integrations/stream-deck') -Force
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../../integrations/stream-deck/com.haanuwaa.audiopilot.sdPlugin') -Destination $deck.FullName -Recurse
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../lib/ReleaseDependencies.ps1') -Destination (Join-Path $nested 'scripts/lib')
    $rejected = $false
    try { & $scriptCopy @arguments -WriteManifest } catch { if ($_.Exception.Message -notlike '*Cannot determine publish source inputs*') { throw }; $rejected = $true }
    if (-not $rejected) { throw 'Empty source inventory accepted for publish provenance.' }
    Write-Host 'Payload checks passed (valid publish, dependency completeness, architecture, provenance, and file integrity).'
}
finally {
    $resolved = [IO.Path]::GetFullPath($fixture)
    $items = @(
        Get-Item -LiteralPath $resolved
        Get-ChildItem -LiteralPath $resolved -Recurse -Force
    )
    if (-not $resolved.StartsWith("$testParent\", [StringComparison]::OrdinalIgnoreCase) -or
        @($items | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }).Count) {
        throw 'Refusing unsafe payload fixture cleanup.'
    }
    Remove-Item -LiteralPath $resolved -Recurse -Force
    Remove-Item -LiteralPath "$resolved.payload.json" -Force -ErrorAction SilentlyContinue
}
