[CmdletBinding()]
param(
    [string]$ManifestRoot = "artifacts/release/winget",
    [string]$ReleaseRoot = "artifacts/release",
    [string]$Version,
    [string]$Repository = "Haanuwaa/AudioPilot",
    [string]$PackageIdentifier = "Haanuwaa.AudioPilot",
    [string]$ManifestVersion = "1.28.0",
    [string]$MinimumOSVersion = "10.0.19041.0",
    [switch]$RequireNativeValidation,
    [switch]$VerifyPublishedInstallers
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

. (Join-Path $PSScriptRoot "lib/Msi.ps1")
. (Join-Path $PSScriptRoot "lib/WinGet.ps1")

function ConvertFrom-YamlScalar {
    param([string]$Value)

    $trimmed = $Value.Trim()
    if ($trimmed.Length -ge 2 -and $trimmed.StartsWith("'") -and $trimmed.EndsWith("'")) {
        return $trimmed.Substring(1, $trimmed.Length - 2).Replace("''", "'")
    }

    if ($trimmed.Length -ge 2 -and $trimmed.StartsWith('"') -and $trimmed.EndsWith('"')) {
        return $trimmed.Substring(1, $trimmed.Length - 2).Replace('\"', '"').Replace('\\', '\')
    }

    return $trimmed
}

function Get-YamlValue {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Content,

        [Parameter(Mandatory = $true)]
        [string]$Key,

        [string]$Prefix = ''
    )

    $entries = [regex]::Matches($Content, "(?m)^$([regex]::Escape($Prefix + $Key)):[ \t]*(?<value>[^\r\n]*)\r?$")
    if ($entries.Count -gt 1) { throw "Duplicate manifest key $Key." }
    if ($entries.Count -eq 0) { return $null }
    return ConvertFrom-YamlScalar -Value $entries[0].Groups["value"].Value
}

function Assert-Equal {
    param(
        [string]$Actual,
        [string]$Expected,
        [string]$Description
    )

    if ($Actual -cne $Expected) {
        throw "$Description Expected '$Expected', actual '$Actual'."
    }
}

function Assert-Match {
    param(
        [string]$Value,
        [string]$Pattern,
        [string]$Description
    )

    if ($Value -notmatch $Pattern) {
        throw "$Description Value '$Value' does not match '$Pattern'."
    }
}

function Get-InstallerBlock {
    param(
        [string]$Content,
        [string]$Architecture
    )

    $escapedArchitecture = [regex]::Escape($Architecture)
    $pattern = "(?ms)^-\s+Architecture:\s*'?$escapedArchitecture'?\s*(?<block>.*?)(?=^-\s+Architecture:|^ManifestType:)"
    $match = [regex]::Match($Content, $pattern)
    if (-not $match.Success) {
        throw "Winget installer manifest is missing architecture '$Architecture'."
    }

    return $match.Value
}

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
function Resolve-RepoRelativePath {
    param([string]$Path)

    if ([System.IO.Path]::IsPathRooted($Path)) {
        return [System.IO.Path]::GetFullPath($Path)
    }

    return (Join-Path $repoRoot $Path)
}

$manifestRootPath = Resolve-RepoRelativePath -Path $ManifestRoot
$releaseRootPath = Resolve-RepoRelativePath -Path $ReleaseRoot

if (-not (Test-Path -LiteralPath $manifestRootPath)) {
    throw "Winget manifest root not found: $manifestRootPath"
}

$versionManifestCandidates = @(Get-ChildItem -LiteralPath $manifestRootPath -Recurse -File -Filter "$PackageIdentifier.yaml")
if ($versionManifestCandidates.Count -eq 0) {
    throw "No winget version manifest found under: $manifestRootPath"
}

if ([string]::IsNullOrWhiteSpace($Version)) {
    if ($versionManifestCandidates.Count -ne 1) {
        throw "Version was not provided and multiple winget version manifests were found under: $manifestRootPath"
    }

    $Version = Get-YamlValue -Content (Get-Content -LiteralPath $versionManifestCandidates[0].FullName -Raw) -Key "PackageVersion"
}

if ([string]::IsNullOrWhiteSpace($Version)) {
    throw "Unable to resolve winget manifest version."
}

if ($PackageIdentifier -cnotmatch '^[A-Za-z0-9_-]+(\.[A-Za-z0-9_-]+)+\z' -or
    $Version -cnotmatch '^\d+\.\d+\.\d+\z') { throw 'Invalid WinGet package identity.' }
$packageSegments = $PackageIdentifier -split '\.'
$manifestDirectory = Join-Path $manifestRootPath $packageSegments[0].Substring(0, 1).ToLowerInvariant()
foreach ($segment in $packageSegments) {
    $manifestDirectory = Join-Path $manifestDirectory $segment
}

$manifestDirectory = Join-Path $manifestDirectory $Version
if (-not (Test-Path -LiteralPath $manifestDirectory)) {
    throw "Expected winget manifest directory missing: $manifestDirectory"
}

$versionManifestPath = Join-Path $manifestDirectory "$PackageIdentifier.yaml"
$installerManifestPath = Join-Path $manifestDirectory "$PackageIdentifier.installer.yaml"
$listings = @(Get-AudioPilotWinGetListings)
$manifestFiles = @(Get-ChildItem -LiteralPath $manifestDirectory -File -Force | Where-Object Extension -In '.yaml', '.yml')
if ($manifestFiles.Count -ne ($listings.Count + 2)) {
    throw "Expected one installer, one version and $($listings.Count) localized WinGet manifests."
}

$versionManifest = Get-Content -LiteralPath $versionManifestPath -Raw
$installerManifest = Get-Content -LiteralPath $installerManifestPath -Raw
$locales = foreach ($listing in $listings) {
    $path = Join-Path $manifestDirectory "$PackageIdentifier.locale.$($listing.Culture).yaml"
    $content = Get-Content -LiteralPath $path -Raw -Encoding utf8
    $values = @{
        ManifestType = $listing.Type
        PackageLocale = $listing.Culture
        PackageUrl = $listing.Home
        PrivacyUrl = "$($listing.Home)privacy.html"
        ShortDescription = $listing.ShortDescription
        Description = $listing.Description
    }
    foreach ($entry in $values.GetEnumerator()) {
        Assert-Equal (Get-YamlValue $content $entry.Key) $entry.Value "$($listing.Culture) $($entry.Key) mismatch."
    }
    Assert-Equal (Get-YamlValue $content 'DocumentLabel' '- ') $listing.UserGuide "$($listing.Culture) guide label mismatch."
    Assert-Equal (Get-YamlValue $content 'DocumentUrl' '  ') "https://github.com/$Repository/blob/main/docs/USER_GUIDE.md" "$($listing.Culture) guide URL mismatch."
    if ($listing.Type -ceq 'defaultLocale') {
        $name = Get-YamlValue $content 'PackageName'
        $publisher = Get-YamlValue $content 'Publisher'
        Assert-Equal (Get-YamlValue $content 'ReleaseNotesUrl') "https://github.com/$Repository/releases/tag/v$Version" 'Release notes URL mismatch.'
    }
    $content
}

foreach ($content in (@($versionManifest, $installerManifest) + $locales)) {
    Assert-Equal -Actual (Get-YamlValue -Content $content -Key "PackageIdentifier") -Expected $PackageIdentifier -Description "PackageIdentifier mismatch."
    Assert-Equal -Actual (Get-YamlValue -Content $content -Key "PackageVersion") -Expected $Version -Description "PackageVersion mismatch."
    Assert-Equal -Actual (Get-YamlValue -Content $content -Key "ManifestVersion") -Expected $ManifestVersion -Description "ManifestVersion mismatch."
}

Assert-Equal -Actual (Get-YamlValue -Content $versionManifest -Key "DefaultLocale") -Expected "en-US" -Description "DefaultLocale mismatch."
Assert-Equal -Actual (Get-YamlValue -Content $versionManifest -Key "ManifestType") -Expected "version" -Description "Version manifest type mismatch."
Assert-Equal -Actual (Get-YamlValue -Content $installerManifest -Key "ManifestType") -Expected "installer" -Description "Installer manifest type mismatch."

Assert-Equal -Actual (Get-YamlValue -Content $installerManifest -Key "InstallerType") -Expected "msi" -Description "InstallerType mismatch."
Assert-Equal -Actual (Get-YamlValue -Content $installerManifest -Key "Scope") -Expected "user" -Description "Scope mismatch."
Assert-Equal -Actual (Get-YamlValue -Content $installerManifest -Key "UpgradeBehavior") -Expected "install" -Description "UpgradeBehavior must preserve the MSI transactional major upgrade."
Assert-Equal -Actual (Get-YamlValue -Content $installerManifest -Key "MinimumOSVersion") -Expected $MinimumOSVersion -Description "MinimumOSVersion mismatch."

if ($installerManifest -notmatch "(?m)^Platform:\s*$\r?\n-\s*'?(Windows\.Desktop)'?\s*$") {
    throw "Installer manifest must declare Platform: Windows.Desktop."
}

if ($Repository -cnotmatch '^[a-zA-Z0-9_-]+/[a-zA-Z0-9_-][a-zA-Z0-9_.-]*\z') {
    throw "Repository must be in 'owner/name' format. Actual value: $Repository"
}

$releaseBaseUrl = "https://github.com/$Repository/releases/download/v$Version"
$downloads = @()
$productCodes = @()
$upgradeCodes = @()
$x64Block = Get-InstallerBlock -Content $installerManifest -Architecture "x64"
$x86Block = Get-InstallerBlock -Content $installerManifest -Architecture "x86"
$arm64Block = Get-InstallerBlock -Content $installerManifest -Architecture "arm64"
if ([regex]::Matches($installerManifest, '(?m)^-\s+Architecture:').Count -ne 3) {
    throw 'Winget manifest must contain exactly the x86, x64 and arm64 installers.'
}

foreach ($entry in @(
        @{ Architecture = "x86"; Block = $x86Block },
        @{ Architecture = "x64"; Block = $x64Block },
        @{ Architecture = "arm64"; Block = $arm64Block }
    )) {
    $architecture = $entry.Architecture
    $block = $entry.Block
    $expectedFileName = "AudioPilot-$Version-$architecture.msi"
    $expectedUrl = "$releaseBaseUrl/$expectedFileName"
    $installerPath = Join-Path $releaseRootPath $expectedFileName

    $url = Get-YamlValue $block 'InstallerUrl' '  '
    $hash = Get-YamlValue $block 'InstallerSha256' '  '
    $productCode = Get-YamlValue $block 'ProductCode' '  '
    $upgradeCode = Get-YamlValue $block 'UpgradeCode' '    '
    Assert-Equal (Get-YamlValue $block 'ProductCode' '    ') $productCode "Registered ProductCode mismatch for $architecture."
    Assert-Equal (Get-YamlValue $block 'DisplayVersion' '    ') $Version "Registered version mismatch for $architecture."
    Assert-Equal (Get-YamlValue $block 'DisplayName' '  - ') $name "Registered name mismatch for $architecture."
    Assert-Equal (Get-YamlValue $block 'Publisher' '    ') $publisher "Registered publisher mismatch for $architecture."

    Assert-Equal -Actual $url -Expected $expectedUrl -Description "InstallerUrl mismatch for $architecture."
    Assert-Match -Value $hash -Pattern '^[A-F0-9]{64}$' -Description "InstallerSha256 mismatch for $architecture."
    $productCodes += $productCode
    $upgradeCodes += $upgradeCode

    if (-not (Test-Path -LiteralPath $installerPath)) {
        throw "Expected MSI artifact for winget validation is missing: $installerPath"
    }

    Assert-AudioPilotMsiIdentity -Path $installerPath -Version $Version -Architecture $architecture
    Assert-Equal (Get-AudioPilotMsiProperty -Path $installerPath -PropertyName ProductName) $name "MSI name mismatch for $architecture."
    Assert-Equal (Get-AudioPilotMsiProperty -Path $installerPath -PropertyName Manufacturer) $publisher "MSI publisher mismatch for $architecture."
    $actualHash = (Get-FileHash -LiteralPath $installerPath -Algorithm SHA256).Hash.ToUpperInvariant()
    Assert-Equal -Actual $actualHash -Expected $hash -Description "InstallerSha256 does not match MSI artifact for $architecture."
    $downloads += @{ Url = $expectedUrl; Length = (Get-Item -LiteralPath $installerPath).Length; Sha256 = $actualHash }
    Assert-Equal -Actual (Get-AudioPilotMsiProperty -Path $installerPath -PropertyName "ProductCode") -Expected $productCode -Description "ProductCode does not match MSI artifact for $architecture."
    Assert-Equal -Actual (Get-AudioPilotMsiProperty -Path $installerPath -PropertyName "UpgradeCode") -Expected $upgradeCode -Description "UpgradeCode does not match MSI artifact for $architecture."
}

Assert-AudioPilotWinGetMsiCodes -ProductCodes $productCodes -UpgradeCodes $upgradeCodes

if ($RequireNativeValidation) {
    $wingetCommand = Get-Command winget -CommandType Application -ErrorAction SilentlyContinue | Select-Object -First 1
    if ($null -eq $wingetCommand) { throw 'Native validation requires winget to be installed and available.' }
    & $wingetCommand.Source validate --manifest $manifestDirectory --disable-interactivity
    if ($LASTEXITCODE -ne 0) { throw "Native winget validation failed with exit code $LASTEXITCODE." }
}

if ($VerifyPublishedInstallers) {
    $client = [Net.Http.HttpClient]::new()
    try {
        foreach ($download in $downloads) { Assert-AudioPilotWinGetDownload -Client $client @download }
    }
    finally { $client.Dispose() }
    Write-Host 'Public installer downloads matched the three local MSI files.'
}
Write-Host "Winget manifest consistency and MSI metadata checks passed."
