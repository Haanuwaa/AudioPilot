[CmdletBinding()]
param(
    [string]$Version,
    [string]$PackageIdentifier = "Haanuwaa.AudioPilot",
    [string]$Publisher = "Haanuwaa",
    [string]$PackageName = "AudioPilot",
    [string]$RepositoryOwner = "Haanuwaa",
    [string]$RepositoryName = "AudioPilot",
    [string]$ManifestVersion = "1.28.0",
    [string]$MinimumOSVersion = "10.0.19041.0",
    [string]$OutputRoot,
    [string]$X86InstallerPath,
    [string]$X64InstallerPath,
    [string]$Arm64InstallerPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

. (Join-Path $PSScriptRoot "..\..\scripts\lib\Msi.ps1")
. (Join-Path $PSScriptRoot "..\..\scripts\lib\WinGet.ps1")

function Get-RepoRoot {
    return (Resolve-Path (Join-Path $PSScriptRoot "..\..")).Path
}

function Get-VersionFromProps {
    param([string]$RepoRoot)

    $versionPropsPath = Join-Path $RepoRoot "Version.props"
    [xml]$versionProps = Get-Content -Path $versionPropsPath
    return $versionProps.Project.PropertyGroup.AudioPilotVersion
}

function Ensure-Directory {
    param([string]$Path)

    New-Item -ItemType Directory -Path $Path -Force | Out-Null
}

function ConvertTo-YamlScalar {
    param([string]$Value)

    if ($null -eq $Value) {
        return "''"
    }

    return "'" + $Value.Replace("'", "''") + "'"
}

function New-YamlLine {
    param(
        [string]$Key,
        [string]$Value
    )

    return "$Key`: $(ConvertTo-YamlScalar -Value $Value)"
}

$repoRoot = Get-RepoRoot
if ([string]::IsNullOrWhiteSpace($OutputRoot)) {
    $OutputRoot = Join-Path $PSScriptRoot "manifests"
}

if ([string]::IsNullOrWhiteSpace($Version)) {
    $Version = Get-VersionFromProps -RepoRoot $repoRoot
}

if ($PackageIdentifier -cnotmatch '^[A-Za-z0-9_-]+(\.[A-Za-z0-9_-]+)+\z' -or
    $Version -cnotmatch '^\d+\.\d+\.\d+\z') { throw 'Invalid WinGet package identity.' }

if ([string]::IsNullOrWhiteSpace($X86InstallerPath)) {
    $X86InstallerPath = Join-Path $repoRoot "AudioPilot.Installer\bin\x86\Release\AudioPilot-$Version-x86.msi"
}
if ([string]::IsNullOrWhiteSpace($X64InstallerPath)) {
    $X64InstallerPath = Join-Path $repoRoot "AudioPilot.Installer\bin\x64\Release\AudioPilot-$Version-x64.msi"
}

if ([string]::IsNullOrWhiteSpace($Arm64InstallerPath)) {
    $Arm64InstallerPath = Join-Path $repoRoot "AudioPilot.Installer\bin\arm64\Release\AudioPilot-$Version-arm64.msi"
}

if (-not (Test-Path -LiteralPath $X86InstallerPath)) {
    throw "x86 installer not found: $X86InstallerPath"
}
if (-not (Test-Path -LiteralPath $X64InstallerPath)) {
    throw "x64 installer not found: $X64InstallerPath"
}

if (-not (Test-Path -LiteralPath $Arm64InstallerPath)) {
    throw "arm64 installer not found: $Arm64InstallerPath"
}

Assert-AudioPilotMsiIdentity -Path $X86InstallerPath -Version $Version -Architecture x86
Assert-AudioPilotMsiIdentity -Path $X64InstallerPath -Version $Version -Architecture x64
Assert-AudioPilotMsiIdentity -Path $Arm64InstallerPath -Version $Version -Architecture arm64

$x86Hash = (Get-FileHash -LiteralPath $X86InstallerPath -Algorithm SHA256).Hash.ToUpperInvariant()
$x64Hash = (Get-FileHash -LiteralPath $X64InstallerPath -Algorithm SHA256).Hash.ToUpperInvariant()
$arm64Hash = (Get-FileHash -LiteralPath $Arm64InstallerPath -Algorithm SHA256).Hash.ToUpperInvariant()
$x86ProductCode = Get-AudioPilotMsiProperty -Path $X86InstallerPath -PropertyName "ProductCode"
$x64ProductCode = Get-AudioPilotMsiProperty -Path $X64InstallerPath -PropertyName "ProductCode"
$arm64ProductCode = Get-AudioPilotMsiProperty -Path $Arm64InstallerPath -PropertyName "ProductCode"
$upgradeCode = Get-AudioPilotMsiProperty -Path $X64InstallerPath -PropertyName "UpgradeCode"
$arm64UpgradeCode = Get-AudioPilotMsiProperty -Path $Arm64InstallerPath -PropertyName "UpgradeCode"
$x86UpgradeCode = Get-AudioPilotMsiProperty -Path $X86InstallerPath -PropertyName "UpgradeCode"
Assert-AudioPilotWinGetMsiCodes -ProductCodes @($x86ProductCode, $x64ProductCode, $arm64ProductCode) `
    -UpgradeCodes @($x86UpgradeCode, $upgradeCode, $arm64UpgradeCode)

$releaseTag = "v$Version"
$repository = "$RepositoryOwner/$RepositoryName"
$releaseBaseUrl = "https://github.com/$repository/releases/download/$releaseTag"
$packageSegments = $PackageIdentifier -split '\.'
$listings = @(Get-AudioPilotWinGetListings)

$manifestDirectory = Join-Path $OutputRoot $packageSegments[0].Substring(0, 1).ToLowerInvariant()
foreach ($segment in $packageSegments) {
    $manifestDirectory = Join-Path $manifestDirectory $segment
}

$manifestDirectory = Join-Path $manifestDirectory $Version
Ensure-Directory -Path $manifestDirectory

$versionManifestPath = Join-Path $manifestDirectory "$PackageIdentifier.yaml"
$installerManifestPath = Join-Path $manifestDirectory "$PackageIdentifier.installer.yaml"

$versionManifestLines = @(
    "# yaml-language-server: `$schema=https://aka.ms/winget-manifest.version.$ManifestVersion.schema.json"
    New-YamlLine -Key "PackageIdentifier" -Value $PackageIdentifier
    New-YamlLine -Key "PackageVersion" -Value $Version
    New-YamlLine -Key "DefaultLocale" -Value "en-US"
    New-YamlLine -Key "ManifestType" -Value "version"
    New-YamlLine -Key "ManifestVersion" -Value $ManifestVersion
)

$installerManifestLines = @(
    "# yaml-language-server: `$schema=https://aka.ms/winget-manifest.installer.$ManifestVersion.schema.json"
    New-YamlLine -Key "PackageIdentifier" -Value $PackageIdentifier
    New-YamlLine -Key "PackageVersion" -Value $Version
    "Platform:"
    "- $(ConvertTo-YamlScalar -Value 'Windows.Desktop')"
    New-YamlLine -Key "MinimumOSVersion" -Value $MinimumOSVersion
    New-YamlLine -Key "InstallerType" -Value "msi"
    New-YamlLine -Key "Scope" -Value "user"
    # Let the MSI major upgrade preserve options and roll back the previous version on failure.
    New-YamlLine -Key "UpgradeBehavior" -Value "install"
    "Installers:"
    "- Architecture: $(ConvertTo-YamlScalar -Value 'x86')"
    "  InstallerUrl: $(ConvertTo-YamlScalar -Value "$releaseBaseUrl/AudioPilot-$Version-x86.msi")"
    "  InstallerSha256: $(ConvertTo-YamlScalar -Value $x86Hash)"
    "  ProductCode: $(ConvertTo-YamlScalar -Value $x86ProductCode)"
    "  AppsAndFeaturesEntries:"
    "  - DisplayName: $(ConvertTo-YamlScalar -Value $PackageName)"
    "    DisplayVersion: $(ConvertTo-YamlScalar -Value $Version)"
    "    Publisher: $(ConvertTo-YamlScalar -Value $Publisher)"
    "    ProductCode: $(ConvertTo-YamlScalar -Value $x86ProductCode)"
    "    UpgradeCode: $(ConvertTo-YamlScalar -Value $upgradeCode)"
    "- Architecture: $(ConvertTo-YamlScalar -Value 'x64')"
    "  InstallerUrl: $(ConvertTo-YamlScalar -Value "$releaseBaseUrl/AudioPilot-$Version-x64.msi")"
    "  InstallerSha256: $(ConvertTo-YamlScalar -Value $x64Hash)"
    "  ProductCode: $(ConvertTo-YamlScalar -Value $x64ProductCode)"
    "  AppsAndFeaturesEntries:"
    "  - DisplayName: $(ConvertTo-YamlScalar -Value $PackageName)"
    "    DisplayVersion: $(ConvertTo-YamlScalar -Value $Version)"
    "    Publisher: $(ConvertTo-YamlScalar -Value $Publisher)"
    "    ProductCode: $(ConvertTo-YamlScalar -Value $x64ProductCode)"
    "    UpgradeCode: $(ConvertTo-YamlScalar -Value $upgradeCode)"
    "- Architecture: $(ConvertTo-YamlScalar -Value 'arm64')"
    "  InstallerUrl: $(ConvertTo-YamlScalar -Value "$releaseBaseUrl/AudioPilot-$Version-arm64.msi")"
    "  InstallerSha256: $(ConvertTo-YamlScalar -Value $arm64Hash)"
    "  ProductCode: $(ConvertTo-YamlScalar -Value $arm64ProductCode)"
    "  AppsAndFeaturesEntries:"
    "  - DisplayName: $(ConvertTo-YamlScalar -Value $PackageName)"
    "    DisplayVersion: $(ConvertTo-YamlScalar -Value $Version)"
    "    Publisher: $(ConvertTo-YamlScalar -Value $Publisher)"
    "    ProductCode: $(ConvertTo-YamlScalar -Value $arm64ProductCode)"
    "    UpgradeCode: $(ConvertTo-YamlScalar -Value $upgradeCode)"
    New-YamlLine -Key "ManifestType" -Value "installer"
    New-YamlLine -Key "ManifestVersion" -Value $ManifestVersion
)

Set-Content -LiteralPath $versionManifestPath -Value $versionManifestLines -Encoding UTF8
Set-Content -LiteralPath $installerManifestPath -Value $installerManifestLines -Encoding UTF8

foreach ($listing in $listings) {
    $path = Join-Path $manifestDirectory "$PackageIdentifier.locale.$($listing.Culture).yaml"
    $lines = @(
        "# yaml-language-server: `$schema=https://aka.ms/winget-manifest.$($listing.Type).$ManifestVersion.schema.json"
        New-YamlLine -Key "PackageIdentifier" -Value $PackageIdentifier
        New-YamlLine -Key "PackageVersion" -Value $Version
        New-YamlLine -Key "PackageLocale" -Value $listing.Culture
        if ($listing.Type -ceq 'defaultLocale') {
            New-YamlLine -Key "Publisher" -Value $Publisher
            New-YamlLine -Key "PublisherUrl" -Value "https://github.com/$RepositoryOwner"
            New-YamlLine -Key "PublisherSupportUrl" -Value "https://github.com/$repository/issues"
            New-YamlLine -Key "PackageName" -Value $PackageName
            New-YamlLine -Key "License" -Value "MIT"
            New-YamlLine -Key "LicenseUrl" -Value "https://github.com/$repository/blob/main/LICENSE"
            New-YamlLine -Key "ReleaseNotesUrl" -Value "https://github.com/$repository/releases/tag/$releaseTag"
            New-YamlLine -Key "Copyright" -Value "Copyright (c) 2026 Haanuwaa"
            New-YamlLine -Key "Moniker" -Value "audiopilot"
            "Tags:"
            foreach ($tag in 'audio', 'hotkeys', 'mixer', 'routines', 'sound', 'windows') {
                "- $(ConvertTo-YamlScalar -Value $tag)"
            }
        }
        New-YamlLine -Key "PackageUrl" -Value $listing.Home
        New-YamlLine -Key "PrivacyUrl" -Value "$($listing.Home)privacy.html"
        New-YamlLine -Key "ShortDescription" -Value $listing.ShortDescription
        New-YamlLine -Key "Description" -Value $listing.Description
        "Documentations:"
        "- DocumentLabel: $(ConvertTo-YamlScalar -Value $listing.UserGuide)"
        "  DocumentUrl: $(ConvertTo-YamlScalar -Value "https://github.com/$repository/blob/main/docs/USER_GUIDE.md")"
        New-YamlLine -Key "ManifestType" -Value $listing.Type
        New-YamlLine -Key "ManifestVersion" -Value $ManifestVersion
    )
    Set-Content -LiteralPath $path -Value $lines -Encoding UTF8
}

Write-Host "Generated WinGet manifests in $manifestDirectory"
