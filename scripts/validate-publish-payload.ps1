[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PublishDir,
    [Parameter(Mandatory)][ValidateSet('win-x64', 'win-x86', 'win-arm64')][string]$RuntimeIdentifier,
    [Parameter(Mandatory)][string]$Version,
    [ValidateSet('Debug', 'Release')][string]$Configuration = 'Release',
    [ValidateSet('SelfContained', 'FrameworkDependent')][string]$DeploymentMode = 'SelfContained',
    [string]$ExpectedCommit,
    [switch]$FromArchive,
    [switch]$WriteManifest,
    [switch]$UpdatePilot,
    [switch]$UpdateBootstrap
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'lib/ReleaseDependencies.ps1')
$root = (Resolve-Path -LiteralPath $PublishDir).Path.TrimEnd('\', '/')
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '..'))
$manifestPath = "$root.payload.json"
function Require-File([string]$RelativePath) {
    $path = [IO.Path]::GetFullPath((Join-Path $root $RelativePath))
    if (-not $path.StartsWith("$root\", [StringComparison]::OrdinalIgnoreCase) -or
        -not [IO.File]::Exists($path)) { throw "Incomplete publish payload: $RelativePath" }
    return $path
}
function Assert-Machine([string]$RelativePath) {
    $stream = [IO.File]::OpenRead((Require-File $RelativePath))
    $reader = [IO.BinaryReader]::new($stream)
    try {
        if ($reader.ReadUInt16() -ne 0x5a4d) { throw "Invalid PE file: $RelativePath" }
        $stream.Position = 0x3c
        $offset = $reader.ReadInt32()
        if ($offset -lt 0x40 -or $offset -gt $stream.Length - 6) { throw "Invalid PE header: $RelativePath" }
        $stream.Position = $offset
        if ($reader.ReadUInt32() -ne 0x4550) { throw "Invalid PE signature: $RelativePath" }
        $expected = @{ 'win-x64' = 0x8664; 'win-x86' = 0x14c; 'win-arm64' = 0xaa64 }[$RuntimeIdentifier]
        if ($reader.ReadUInt16() -ne $expected) { throw "Payload architecture mismatch: $RelativePath ($RuntimeIdentifier expected)." }
    }
    finally { $reader.Dispose() }
}
if ($UpdatePilot -and $UpdateBootstrap) { throw 'Choose one updater package channel.' }
$null = Require-File 'com.haanuwaa.audiopilot.streamDeckPlugin'
& (Join-Path $PSScriptRoot 'pack-stream-deck.ps1') -PublishDir $root -VerifyOnly
$hasUpdater = $UpdatePilot -or $UpdateBootstrap
if ($FromArchive -and $WriteManifest) { throw 'Archive validation cannot write a publish manifest.' }
foreach ($file in @('LICENSE', 'THIRD-PARTY-NOTICES.txt', 'UPDATER-NOTICES.txt')) {
    if (Test-Path -LiteralPath (Join-Path $root $file)) { throw "Legal documents must be stored in licenses: $file" }
}
# WiX adds the optional browser integration separately. The shared publish
# directory also feeds portable archives, which must never include the host.
foreach ($file in @('AudioPilot.BrowserHost.exe', 'AudioPilot.BrowserHost.dll', 'AudioPilot.BrowserHost.deps.json',
    'AudioPilot.BrowserHost.runtimeconfig.json', 'audiopilot.chromium.json', 'audiopilot.gecko.json', 'register-BrowserHost.ps1')) {
    if (Test-Path -LiteralPath (Join-Path $root $file)) { throw "MSI-only browser integration in shared payload: $file" }
}
foreach ($file in @('README.txt', 'licenses/LICENSE', 'licenses/THIRD-PARTY-NOTICES.txt')) { $null = Require-File $file }
foreach ($file in @('licenses/LICENSE', 'licenses/THIRD-PARTY-NOTICES.txt')) {
    if ((Get-Item -LiteralPath (Require-File $file)).Length -eq 0) { throw "Empty publish notice: $file" }
}
$selfContained = $DeploymentMode -eq 'SelfContained'
$deploymentLabel = if ($selfContained) { 'Self-contained' } else { 'Framework-dependent' }
if ($selfContained) {
    foreach ($file in @('hostfxr.dll', 'hostpolicy.dll', 'coreclr.dll')) { Assert-Machine $file }
}
$about = [IO.File]::ReadAllText((Require-File 'README.txt'))
foreach ($line in @("Version: $Version", "Runtime identifier: $RuntimeIdentifier", "Build configuration: $Configuration", "Deployment: $deploymentLabel")) {
    if ($line -cnotin ($about -split '\r?\n')) { throw "Payload build information mismatch: $line" }
}
if (-not $FromArchive) {
    $catalogDirectory = Join-Path $repository 'AudioPilot.Core/Localization'
    foreach ($catalog in Get-ChildItem -LiteralPath $catalogDirectory -File -Filter 'Strings.*.resx') {
        $culture = $catalog.BaseName.Substring('Strings.'.Length)
        $relative = "$culture/AudioPilot.Core.resources.dll"
        $identity = [Reflection.AssemblyName]::GetAssemblyName((Require-File $relative))
        if ($identity.Name -cne 'AudioPilot.Core.resources' -or $identity.CultureName -cne $culture -or
            $identity.Version.ToString() -ne "$Version.0") {
            throw "Invalid app language satellite identity: $relative"
        }
    }
}
$productVersions = @()
$protocol = [IO.File]::OpenRead((Require-File 'AudioPilot.UpdateProtocol.dll'))
try {
    $pe = [Reflection.PortableExecutable.PEReader]::new($protocol)
    try {
        $metadata = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
        $hasPilotPolicy = @($metadata.ManifestResources | ForEach-Object { $metadata.GetString($metadata.GetManifestResource($_).Name) }) -ccontains 'AudioPilot.UpdateProtocol.PilotPolicy.json'
    } finally { $pe.Dispose() }
} finally { $protocol.Dispose() }
if ($hasPilotPolicy -ne [bool]$hasUpdater) { throw 'Pilot authorization does not match the requested payload type. Ordinary releases must not contain a pilot policy.' }
$null = Get-AudioPilotEmbeddedModel -AssemblyPath (Require-File 'AudioPilot.dll') -Profile "$DeploymentMode-$RuntimeIdentifier"
$entries = @('AudioPilot', 'AudioPilot.Cli')
if ($hasUpdater) {
    if ($UpdatePilot -and ($RuntimeIdentifier -cne 'win-x64' -or -not $selfContained)) { throw 'Pilot packages must be self-contained win-x64.' }
    $entries += 'AudioPilot.Updater'
    foreach ($obsolete in @('AudioPilot.Updater.Ui.exe','AudioPilot.Updater.Ui.dll','AudioPilot.Updater.Core.exe')) {
        if (Test-Path -LiteralPath (Join-Path $root $obsolete)) { throw "Payload contains an obsolete updater entry point: $obsolete" }
    }
    $null = Require-File 'AudioPilot.Updater.Core.dll'
    Assert-Machine 'AudioPilot.TufBridge.exe'
    if ((Get-Item -LiteralPath (Require-File 'licenses/UPDATER-NOTICES.txt')).Length -eq 0) { throw 'Empty updater notice.' }
    $null = Require-File 'updater-build-info.txt'
}
$firstPartyLibraries = @('AudioPilot.Core', 'AudioPilot.Ui.Shared', 'AudioPilot.WinRT', 'AudioPilot.UpdateProtocol')
if ($hasUpdater) { $firstPartyLibraries += 'AudioPilot.Updater.Core' }
foreach ($libraryName in $firstPartyLibraries) {
    $libraryPath = Require-File "$libraryName.dll"
    if ([Reflection.AssemblyName]::GetAssemblyName($libraryPath).Version.ToString() -ne "$Version.0") {
        throw "Payload library assembly version mismatch: $libraryName"
    }
}
foreach ($entry in $entries) {
    Assert-Machine "$entry.exe"
    $assembly = Require-File "$entry.dll"
    if ([Reflection.AssemblyName]::GetAssemblyName($assembly).Version.ToString() -ne "$Version.0") { throw "Payload assembly version mismatch: $entry" }
    $productVersions += [Diagnostics.FileVersionInfo]::GetVersionInfo($assembly).ProductVersion
    $runtime = Get-Content -LiteralPath (Require-File "$entry.runtimeconfig.json") -Raw | ConvertFrom-Json -AsHashtable
    if ($selfContained) {
        if ($runtime.runtimeOptions.Contains('framework') -or $runtime.runtimeOptions.Contains('frameworks') -or
            -not $runtime.runtimeOptions.Contains('includedFrameworks')) { throw "Payload is not self-contained: $entry" }
        $frameworks = @($runtime.runtimeOptions.includedFrameworks.name)
    }
    else {
        if ($runtime.runtimeOptions.Contains('includedFrameworks')) { throw "Payload is not framework-dependent: $entry" }
        $frameworks = @()
        foreach ($key in @('framework', 'frameworks')) {
            if ($runtime.runtimeOptions.Contains($key)) { $frameworks += @($runtime.runtimeOptions[$key].name) }
        }
    }
    if ('Microsoft.NETCore.App' -notin $frameworks) { throw "Payload is missing its .NET runtime configuration: $entry" }
    if ($entry -in @('AudioPilot', 'AudioPilot.Updater') -and 'Microsoft.WindowsDesktop.App' -notin $frameworks) { throw "Payload is missing its Windows Desktop runtime configuration: $entry" }
    $deps = Get-Content -LiteralPath (Require-File "$entry.deps.json") -Raw | ConvertFrom-Json -AsHashtable
    if (-not $deps.runtimeTarget.name.EndsWith("/$RuntimeIdentifier", [StringComparison]::Ordinal)) { throw "Dependency runtime mismatch: $entry" }
    foreach ($library in $deps.targets[$deps.runtimeTarget.name].Values) {
        foreach ($kind in @('runtime', 'native', 'resources')) {
            if (-not $library.Contains($kind)) { continue }
            foreach ($asset in $library[$kind].GetEnumerator()) {
                if ($asset.Key.EndsWith('/_._')) { continue }
                $name = [IO.Path]::GetFileName($asset.Key)
                if ($kind -eq 'resources') { $name = Join-Path $asset.Value.locale $name }
                $null = Require-File $name
                if ($kind -eq 'native' -and [IO.Path]::GetExtension($name) -in @('.dll', '.exe')) { Assert-Machine $name }
            }
        }
    }
}
$expectedVersionLabel = if ($UpdatePilot) { "$Version-pilot" } else { $Version }
if ($productVersions[0] -cne $productVersions[1] -or ($productVersions[0] -split '\+', 2)[0] -cne $expectedVersionLabel) { throw 'App and CLI build provenance do not match.' }
$commit = $ExpectedCommit
if ([string]::IsNullOrWhiteSpace($commit)) {
    $commit = & git -C $repository rev-parse HEAD
    if ($LASTEXITCODE -ne 0) { throw 'Cannot determine payload source commit.' }
}
if ($commit -cnotmatch '^[0-9a-f]{40}$') { throw 'Invalid expected payload source commit.' }
$expectedProductVersion = if ($UpdatePilot) { "$Version-pilot+$commit" } else { "$Version+$commit" }
if (@($productVersions | Where-Object { $_ -cne $expectedProductVersion }).Count) { throw 'Payload assemblies were not built from the current source commit.' }
if ($FromArchive) {
    Write-Host "Validated complete archived $DeploymentMode $RuntimeIdentifier payload."
    return
}
$inputs = & git -C $repository ls-files --cached --others --exclude-standard -- AudioPilot AudioPilot.Core AudioPilot.Ui.Shared AudioPilot.WinRT AudioPilot.CliHost AudioPilot.Updater/Protocol AudioPilot.Updater/PortableLauncher/CliPipeForwarder.hpp scripts/build-cli-native-host.ps1 scripts/pack-stream-deck.ps1 integrations/stream-deck/com.haanuwaa.audiopilot.sdPlugin Directory.Build.props Directory.Build.targets Directory.Packages.props Version.props global.json nuget.config LICENSE THIRD-PARTY-NOTICES.txt packaging/README.template.txt
# In an ignored source copy Git can resolve the parent HEAD yet return no build inputs.
if ($LASTEXITCODE -ne 0 -or $inputs -cnotcontains 'AudioPilot/AudioPilot.csproj' -or
    $inputs -cnotcontains 'AudioPilot.CliHost/AudioPilot.CliHost.csproj' -or $inputs -cnotcontains 'Version.props') {
    throw 'Cannot determine publish source inputs. Build from the AudioPilot repository root.'
}
if ($hasUpdater) {
    $inputs += & git -C $repository ls-files --cached --others --exclude-standard -- AudioPilot.Updater
    if ($LASTEXITCODE -ne 0) { throw 'Cannot determine updater pilot source inputs.' }
}
$sourceLines = foreach ($inputPath in ($inputs | Sort-Object -Unique)) {
    $path = Join-Path $repository $inputPath
    if ([IO.File]::Exists($path)) { "$inputPath $((Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash)" }
}
$sourceHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::UTF8.GetBytes(($sourceLines -join "`n"))))
$files = [ordered]@{}
if (@(Get-ChildItem -LiteralPath $root -Directory -Recurse | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }).Count) { throw 'Publish payload contains a directory link.' }
foreach ($file in (Get-ChildItem -LiteralPath $root -File -Recurse | Sort-Object FullName)) {
    if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) { throw "Payload contains a file link: $($file.Name)" }
    $files[[IO.Path]::GetRelativePath($root, $file.FullName).Replace('\', '/')] = (Get-FileHash -LiteralPath $file.FullName -Algorithm SHA256).Hash
}
if ($WriteManifest) {
    [ordered]@{ schema = 1; commit = $commit; sourceHash = $sourceHash; version = $Version; configuration = $Configuration; rid = $RuntimeIdentifier; deploymentMode = $DeploymentMode; files = $files } |
        ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $manifestPath -Encoding utf8NoBOM
}
else {
    if (-not [IO.File]::Exists($manifestPath)) { throw 'Publish provenance manifest is missing. Republish the payload before packaging.' }
    $manifest = Get-Content -LiteralPath $manifestPath -Raw | ConvertFrom-Json -AsHashtable
    if ($manifest.schema -ne 1 -or $manifest.deploymentMode -cne $DeploymentMode -or $manifest.commit -cne $commit -or $manifest.sourceHash -cne $sourceHash -or
        $manifest.version -cne $Version -or $manifest.configuration -cne $Configuration -or $manifest.rid -cne $RuntimeIdentifier) {
        throw 'Publish provenance is stale or does not match this build. Republish the payload before packaging.'
    }
    if ($manifest.files.Count -ne $files.Count) { throw 'Publish payload file set changed after publishing.' }
    foreach ($file in $files.Keys) {
        if (-not $manifest.files.Contains($file) -or $manifest.files[$file] -cne $files[$file]) { throw "Publish payload changed after publishing: $file" }
    }
}
Write-Host "Validated complete $RuntimeIdentifier payload ($($files.Count) files, version $Version)."
