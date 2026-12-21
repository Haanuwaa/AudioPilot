[CmdletBinding(SupportsShouldProcess = $true)]
param(
    [switch]$IncludeTools
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$artifactsRoot = [IO.Path]::GetFullPath((Join-Path $repoRoot 'artifacts'))
if (-not (Test-Path -LiteralPath $artifactsRoot -PathType Container)) {
    Write-Host 'No artifacts directory found.'
    exit 0
}

$artifactsItem = Get-Item -LiteralPath $artifactsRoot -Force
if ($artifactsItem.Attributes -band [IO.FileAttributes]::ReparsePoint) {
    throw "Refusing to clean redirected artifacts root: $artifactsRoot"
}

$entries = @(Get-ChildItem -LiteralPath $artifactsRoot -Force)
$removed = 0
$reclaimedBytes = [long]0

foreach ($entry in $entries) {
    if (-not $IncludeTools -and $entry.Name -ieq 'tools') {
        continue
    }

    if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) {
        Write-Warning "Skipping reparse point: $($entry.FullName)"
        continue
    }

    if ($entry.PSIsContainer) {
        $sizeBytes = [long]0
        $hasLink = $false
        # Count and inspect in one pass. Never remove a directory after an incomplete scan.
        Get-ChildItem -LiteralPath $entry.FullName -Recurse -Force -ErrorAction Stop | ForEach-Object {
            if ($_.Attributes -band [IO.FileAttributes]::ReparsePoint) { $hasLink = $true }
            elseif (-not $_.PSIsContainer) { $sizeBytes += $_.Length }
        }
        if ($hasLink) {
            Write-Warning "Skipping directory containing reparse point: $($entry.FullName)"
            continue
        }
    }
    else {
        $sizeBytes = [long]$entry.Length
    }

    if ($PSCmdlet.ShouldProcess($entry.FullName, 'Remove local artifact')) {
        Remove-Item -LiteralPath $entry.FullName -Recurse -Force
        $removed++
        $reclaimedBytes += $sizeBytes
    }
}

$reclaimedMiB = [Math]::Round($reclaimedBytes / 1MB, 1)
Write-Host "Removed $removed local artifact entry/entries ($reclaimedMiB MiB reclaimed; tools preserved: $(-not $IncludeTools))."
