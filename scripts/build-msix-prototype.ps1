#Requires -Version 7.2
# Private sideload experiment. Never sign with the public profile or include in release output.
[CmdletBinding()]
param(
    [string]$OutputDirectory,
    [switch]$IncludeUpgradeFixture
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Split-Path $PSScriptRoot -Parent
if (!$IsWindows) { throw 'The Windows SDK is required.' }
$sdk = Get-ChildItem (Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Windows Kits\10\bin') -Directory |
    Where-Object { $_.Name -match '^10\.0\.\d+\.\d+$' -and (Test-Path (Join-Path $_.FullName 'x64\MakeAppx.exe')) } |
    Sort-Object { [version]$_.Name } -Descending | Select-Object -First 1
if (!$sdk) { throw 'Install the Windows 10 or 11 SDK with MakeAppx.' }
$makeAppx = Join-Path $sdk.FullName 'x64\MakeAppx.exe'
if (!$OutputDirectory) { $OutputDirectory = Join-Path $root 'artifacts\msix-prototype' }
if (Test-Path -LiteralPath $OutputDirectory) { throw 'Choose a new output directory to avoid stale payloads.' }
$out = (New-Item -ItemType Directory -Path $OutputDirectory).FullName
$payload = Join-Path $out 'payload'
$version = ([xml](Get-Content -Raw (Join-Path $root 'Version.props'))).Project.PropertyGroup.AudioPilotVersion
$manifest = [xml](Get-Content -Raw (Join-Path $root 'packaging\msix\AppxManifest.xml'))
if ($manifest.Package.Identity.Version -ne "$version.0") { throw 'Check the prototype version against Version.props.' }

dotnet publish (Join-Path $root 'AudioPilot\AudioPilot.csproj') -c Release -r win-x64 --self-contained true -m:2 `
    -p:PublishReadyToRun=true -p:PublishSingleFile=false -p:DebugSymbols=false -p:DebugType=None `
    -p:RestoreLockedMode=true -p:BuildIsolationKey=MsixPrototype "-p:PublishDir=$payload" `
    -p:AudioPilotUpdatePolicy= -p:IncludeSourceRevisionInInformationalVersion=false
if ($LASTEXITCODE) { throw 'Publish failed.' }
# Neither the portable README nor the path-based plugin works as installed MSIX content.
foreach ($file in 'README.txt', 'com.haanuwaa.audiopilot.streamDeckPlugin') {
    $item = Join-Path $payload $file
    if (Test-Path -LiteralPath $item) { Move-Item -LiteralPath $item -Destination $out }
}
foreach ($file in 'AudioPilot.exe', 'AudioPilot.Cli.exe', 'AudioPilot.Core.dll', 'licenses\LICENSE', 'licenses\THIRD-PARTY-NOTICES.txt') {
    if (!(Test-Path -LiteralPath (Join-Path $payload $file))) { throw "Missing $file" }
}
if (Get-ChildItem -LiteralPath $payload -Recurse -File -Include '*.pdb','*Updater*.exe','AudioPilot.BrowserHost.exe','*.pfx','settings.json','*.streamDeckPlugin') {
    throw 'Unexpected debug, private or external integration files in package.'
}
Add-Type -AssemblyName System.Drawing
$assets = (New-Item -ItemType Directory -Path (Join-Path $payload 'Assets')).FullName
$image = [Drawing.Image]::FromFile((Join-Path $root 'AudioPilot\Images\audiopilot.png'))
try {
    foreach ($size in 44,50,150) {
        $name = if ($size -eq 50) { 'Store' } else { "Square$size" }
        $icon = [Drawing.Bitmap]::new($image, $size, $size)
        try { $icon.Save((Join-Path $assets "$name.png"), [Drawing.Imaging.ImageFormat]::Png) }
        finally { $icon.Dispose() }
    }
} finally { $image.Dispose() }

function New-LabPackage([string]$PackageVersion) {
    $manifest.Package.Identity.Version = $PackageVersion
    $manifest.Save((Join-Path $payload 'AppxManifest.xml'))
    $package = Join-Path $out "AudioPilot-Lab-$PackageVersion-x64.msix"
    & $makeAppx pack /d $payload /p $package /h SHA256 /no
    if ($LASTEXITCODE) { throw "MakeAppx failed for $PackageVersion." }
    Get-FileHash -LiteralPath $package
}
# Only the manifest version differs. This exercises deployment, not a settings migration.
if ($IncludeUpgradeFixture) { New-LabPackage '0.9.9.0' }
New-LabPackage "$version.0"
