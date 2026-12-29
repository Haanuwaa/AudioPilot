[CmdletBinding()]
param(
    [ValidateSet('win-x86', 'win-x64', 'win-arm64')] [string] $RuntimeIdentifier = 'win-x64',
    [string] $OutputRoot
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path -Parent $PSScriptRoot
$project = Join-Path $root 'AudioPilot.BrowserHost/AudioPilot.BrowserHost.csproj'
$base = if ($OutputRoot) { [IO.Path]::GetFullPath($OutputRoot) } else { Join-Path $root 'artifacts/browser-host' }
$destination = Join-Path $base $RuntimeIdentifier
$version = ([xml][IO.File]::ReadAllText((Join-Path $root 'Version.props'))).Project.PropertyGroup.AudioPilotVersion
$zip = Join-Path $base "AudioPilot.BrowserHost-$version-$RuntimeIdentifier.zip"

# Always package a fresh payload. Generated manifests contain installation paths.
if ((Test-Path -LiteralPath $destination) -or (Test-Path -LiteralPath $zip)) {
    throw "Destination exists. Move or remove the old unregistered payload before building: $destination"
}
# The SDK can reuse an earlier trimmed deps.json after the reachable set of
# framework assemblies changes. Isolate linker inputs and validate the payload.
$isolation = 'browser-host-' + [Guid]::NewGuid().ToString('N')
. (Join-Path $PSScriptRoot 'lib/IsolatedBuild.ps1')
$scratch = Get-AudioPilotBuildScratch -Projects $project -BuildKey $isolation
try {
    dotnet publish $project -r $RuntimeIdentifier -c Release --self-contained true "-p:BuildIsolationKey=$isolation" -p:RestoreLockedMode=true -p:DebugType=None -o $destination
    if ($LASTEXITCODE -ne 0) { throw 'Browser companion publish failed.' }
}
finally {
    Remove-AudioPilotBuildScratch -Paths $scratch
}
$deps = Get-Content -LiteralPath (Join-Path $destination 'AudioPilot.BrowserHost.deps.json') -Raw | ConvertFrom-Json -AsHashtable
$runtime = $deps.targets[$deps.runtimeTarget.name]
$listed = foreach ($package in $runtime.Values) {
    if ($package.Contains('runtime')) { $package.runtime.Keys }
}
foreach ($dll in Get-ChildItem -LiteralPath $destination -Filter '*.dll' -File) {
    if ($listed -contains $dll.Name) { continue }
    try { $null = [Reflection.AssemblyName]::GetAssemblyName($dll.FullName) }
    catch [BadImageFormatException] { continue }
    throw "The managed assembly $($dll.Name) has no matching runtime dependency."
}
foreach ($entry in $listed) {
    if (-not [IO.File]::Exists((Join-Path $destination $entry))) { throw "Missing browser host dependency $entry." }
}
foreach ($file in @('scripts/register-BrowserHost.ps1', 'LICENSE', 'THIRD-PARTY-NOTICES.txt', 'AudioPilot.BrowserHost/README.md')) {
    Copy-Item -LiteralPath (Join-Path $root $file) -Destination $destination
}
[IO.Compression.ZipFile]::CreateFromDirectory($destination, $zip)
Write-Output $zip
