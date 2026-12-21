[CmdletBinding()]
param(
    [string]$ReleaseRoot = 'artifacts/release',
    [string]$ReportPath = 'artifacts/store/submission-draft.json',
    [switch]$RequireValidSignatures
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (!$IsWindows) { throw 'Run Store preflight on Windows with PowerShell 7.' }
. (Join-Path $PSScriptRoot 'lib/Msi.ps1')
. (Join-Path $PSScriptRoot 'lib/StoreDraft.ps1')
$report = [IO.Path]::GetFullPath($ReportPath)
if (Test-Path -LiteralPath $report) { throw 'Choose a fresh path for the Store draft.' }
$inputs = @(Get-StoreMsiInputs $ReleaseRoot)
$blocked = $false
$packages = foreach ($msi in $inputs) {
    Assert-AudioPilotMsiIdentity -Path $msi.path -Version $msi.version -Architecture $msi.architecture
    $status = Get-StoreSignatureStatus $msi.path
    $checks = @(Get-StorePeChecks $msi.path)
    if (!$checks.Count) { throw 'MSI contains no PE images.' }
    $failures = @($checks | Where-Object status -CNE 'LocallyValid')
    if ($failures.Count -or $status -cne 'LocallyValid') { $blocked = $true }
    Write-Host "$($msi.architecture) MSI $status, $($failures.Count) of $($checks.Count) PE signatures need attention."
    [ordered]@{
        architecture = $msi.architecture
        url = $msi.url
        sha256 = $msi.sha256
        msiSignature = $status
        imagesChecked = $checks.Count
        imageFailures = $failures
    }
}
$draft = [ordered]@{
    schema = 1
    draftOnly = $true
    generatedUtc = [DateTimeOffset]::UtcNow.ToString('O')
    product = 'AudioPilot'
    version = $inputs[0].version
    installerType = 'MSI'
    silentSwitch = '/qn'
    minimumWindowsVersion = '10.0.19041.0'
    localSignatureBlockers = $blocked
    requiresManualReview = @('Microsoft Trusted Root Program chain', 'immutable release URLs and SHA-256', 'offline silent setup', 'privacy policy and listing', 'updater identity transition')
    packages = @($packages)
}
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($report)) | Out-Null
$stream = [IO.File]::Open($report, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)
try {
    $bytes = [Text.Encoding]::UTF8.GetBytes(($draft | ConvertTo-Json -Depth 8) + [Environment]::NewLine)
    $stream.Write($bytes)
}
finally { $stream.Dispose() }
Write-Output "Local Store draft created at $report. Manual review required. No submission was made."
if ($blocked -and $RequireValidSignatures) { throw 'Unresolved MSI or embedded PE signatures. See the Store draft.' }
