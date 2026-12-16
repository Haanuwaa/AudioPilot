[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$RenewalDirectory,
    [Parameter(Mandatory)][string]$ReadbackDirectory,
    [Parameter(Mandatory)][string]$Publisher,
    [Parameter(Mandatory)][ValidatePattern('^[A-Fa-f0-9]{64}$')][string]$BootstrapHash,
    [Parameter(Mandatory)][ValidateRange(1, 32)][int]$MinimumRootVersion
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

$expected = Get-Content -LiteralPath (Join-Path $RenewalDirectory 'health.json') -Raw | ConvertFrom-Json
if ($expected.channel -cne 'stable' -or $expected.action -cnotin @('renewed', 'unchanged') -or $expected.warnings.Count) {
    throw 'A successful stable renewal report is required.'
}
# A fresh no-op has already checked the public metadata and approved GitHub assets.
if ($expected.action -ceq 'unchanged') { return }
if (Test-Path -LiteralPath $ReadbackDirectory) { throw 'Use a fresh readback directory.' }
& (Join-Path $PSScriptRoot 'renew-update-staging.ps1') -Channel stable -CheckOnly -Publisher $Publisher `
    -BootstrapHash $BootstrapHash -MinimumRootVersion $MinimumRootVersion -OutputDirectory $ReadbackDirectory | Out-Null

$actual = Get-Content -LiteralPath (Join-Path $ReadbackDirectory 'health.json') -Raw | ConvertFrom-Json
if ($actual.channel -cne 'stable' -or $actual.action -cne 'checked' -or $actual.warnings.Count -or
    $actual.rootVersion -ne $expected.rootVersion -or $actual.metadataVersion -ne $expected.metadataVersion) {
    throw 'Public stable metadata did not confirm the renewed version. Inspect publication history before retrying.'
}
$local = Get-FileHash -LiteralPath (Join-Path $RenewalDirectory 'metadata/timestamp.json') -Algorithm SHA256
$remote = Get-FileHash -LiteralPath (Join-Path $ReadbackDirectory 'metadata/timestamp.json') -Algorithm SHA256
if ($local.Hash -cne $remote.Hash) { throw 'The public stable timestamp bytes differ from the renewed timestamp.' }
Write-Output "Confirmed public stable metadata version $($actual.metadataVersion) and all approved asset identities."
