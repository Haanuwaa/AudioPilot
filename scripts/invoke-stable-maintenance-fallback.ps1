[CmdletBinding()]
param([switch]$Dispatch)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

# The local gh session reads history and can dispatch the workflow on main. Signing keys
# stay in GitHub Actions. A successful dispatch confirms the request, not a completed renewal.
$repo = 'Haanuwaa/AudioPilot'
$workflow = 'update-stable.yml'
$enabled = & gh variable get UPDATE_STABLE_RENEWAL_ENABLED --repo $repo
if ($LASTEXITCODE -ne 0) { throw 'Unable to determine whether stable renewal is enabled.' }
if ($enabled -cne 'true') { return 'Disabled' }

$history = & gh run list --repo $repo --workflow $workflow --branch main --limit 20 --json databaseId,status,conclusion,createdAt
if ($LASTEXITCODE -ne 0) { throw 'Unable to read stable maintenance history.' }
$runs = ConvertFrom-Json -InputObject ($history -join [Environment]::NewLine) -NoEnumerate
if ($runs -isnot [array]) { throw 'Invalid stable maintenance history.' }

$now = [DateTimeOffset]::UtcNow
foreach ($run in $runs) {
    $age = $now - [DateTimeOffset]$run.createdAt
    if ($age.TotalMinutes -lt -5) { throw 'Check the system clock before requesting maintenance.' }
    if ($run.status -ne 'completed') {
        if ($age.TotalHours -ge 2) { throw "Maintenance run $($run.databaseId) is stalled. Inspect it before retrying." }
        return 'In progress'
    }
    if ($run.conclusion -eq 'success' -and $age.TotalHours -lt 2) { return 'Recent success' }
    if ($age.TotalMinutes -lt 45) { return 'Retry cooldown' }
}

if (-not $Dispatch) { return 'Due' }
& gh workflow run $workflow --repo $repo --ref main
if ($LASTEXITCODE -ne 0) { throw 'GitHub did not confirm the stable maintenance request.' }
'Requested'
