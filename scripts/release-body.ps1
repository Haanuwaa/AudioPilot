[CmdletBinding()]
param(
    [string]$ChecksumsPath = "artifacts/release/SHA256SUMS.txt",
    [string]$ManifestPath = "artifacts/release/release-manifest.json",
    [string]$Version,
    [string]$Repository = "Haanuwaa/AudioPilot",
    [string]$ChangelogPath = "docs/CHANGELOG.md",
    [string]$OutputPath = "artifacts/release-notes.md",
    [switch]$ChecksumTable
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Get-ChangelogReleaseDate {
    param(
        [string]$Path,
        [string]$Version
    )

    if (-not (Test-Path -LiteralPath $Path -PathType Leaf)) {
        return $null
    }

    $escapedVersion = [regex]::Escape($Version)
    $headerPattern = "^##\s+\[$escapedVersion\]\s+-\s+(?<date>\d{4}-\d{2}-\d{2})\s*$"
    foreach ($line in (Get-Content -LiteralPath $Path)) {
        $headerMatch = [regex]::Match($line, $headerPattern)
        if ($headerMatch.Success) { return $headerMatch.Groups["date"].Value }
    }
    return $null
}

if (-not (Test-Path -LiteralPath $ChecksumsPath)) {
    throw "Checksums file not found: $ChecksumsPath"
}

function Get-ChecksumRows {
    param([string]$Path)

    $lines = @(Get-Content -LiteralPath $Path | Where-Object { -not [string]::IsNullOrWhiteSpace($_) })
    if ($lines.Count -eq 0) {
        throw "No checksum entries found in: $Path"
    }

    $rows = @(foreach ($line in $lines) {
        if ($line -match '^(?<hash>[a-fA-F0-9]{64})\s+\*(?<file>.+)$') {
            [pscustomobject]@{
                File = $matches.file.Trim()
                Hash = $matches.hash.ToLowerInvariant()
            }
        }
    })

    if ($rows.Count -eq 0) {
        throw "Could not parse checksum lines from: $Path"
    }

    return @($rows)
}

if ($ChecksumTable) {
    Write-Output "| Artifact | SHA256 |"
    Write-Output "|---|---|"
    foreach ($row in (Get-ChecksumRows -Path $ChecksumsPath)) {
        Write-Output "| $($row.File) | $($row.Hash) |"
    }

    exit 0
}

if (Test-Path -LiteralPath $ChecksumsPath -PathType Container) {
    throw "Checksums path points to a directory, expected a file: $ChecksumsPath"
}

$resolvedVersion = $Version
if ([string]::IsNullOrWhiteSpace($resolvedVersion)) {
    if (Test-Path -LiteralPath $ManifestPath) {
        $manifest = Get-Content -LiteralPath $ManifestPath -Raw | ConvertFrom-Json
        if (-not [string]::IsNullOrWhiteSpace($manifest.version)) {
            $resolvedVersion = $manifest.version
        }
    }
}

if ([string]::IsNullOrWhiteSpace($resolvedVersion)) {
    throw "Version not provided and could not be inferred from manifest: $ManifestPath"
}

$releaseDate = Get-ChangelogReleaseDate -Path $ChangelogPath -Version $resolvedVersion
if ([string]::IsNullOrWhiteSpace($releaseDate)) {
    $releaseDate = (Get-Date).ToString("yyyy-MM-dd")
}

$requirements = @(
    '- **Minimum compatible OS**: Windows 10 version 2004 (build 19041) or later.'
    '- **CPU**: x86 and x64 require SSE4.2 and POPCNT for .NET 11.'
    '- **Official OS support**: Windows 11 and supported Windows 10 Enterprise/LTSC editions meeting the minimum build, subject to Microsoft and .NET support lifecycles.'
)

$template = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../.github/release-body-template.md') -Raw
$outLines = $template.TrimEnd().Replace('@@VERSION@@', $resolvedVersion).
    Replace('@@DATE@@', $releaseDate).
    Replace('@@REQUIREMENTS@@', ($requirements -join "`n")).
    Replace('@@REPOSITORY@@', $Repository)
if ($outLines -match '@@[A-Z_]+@@') { throw 'Unresolved release template field.' }

$outputDirectory = Split-Path -Parent $OutputPath
if (-not [string]::IsNullOrWhiteSpace($outputDirectory)) {
    New-Item -ItemType Directory -Path $outputDirectory -Force | Out-Null
}

$outLines | Set-Content -Path $OutputPath -Encoding UTF8
Write-Host "Release notes written to: $OutputPath"
