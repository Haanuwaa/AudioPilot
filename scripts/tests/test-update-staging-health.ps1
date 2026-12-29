$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ($env:UPDATE_STAGING_HEARTBEAT_URL -or $env:UPDATE_STABLE_HEARTBEAT_URL) { throw 'Run this fixture without a real heartbeat URL.' }
$reporter = Join-Path $PSScriptRoot '../report-update-staging-health.ps1'
$privateUrl = 'https://hc-ping.com/01234567-89ab-4cde-8fab-0123456789ab'
$requests = [Collections.Generic.List[object]]::new()
$commands = [Collections.Generic.List[object]]::new()
function gh {
    param([Parameter(ValueFromRemainingArguments = $true)][string[]]$Arguments)
    $global:LASTEXITCODE = 0
    $commands.Add($Arguments)
    if ($Arguments[0] -ne 'issue') { throw 'Unexpected GitHub boundary.' }
    if ($Arguments[1] -eq 'list') {
        if ($case.existing) { @(@{number=42;title="[Updater $channel] Feed maintenance needs attention";body="First incident`n<!-- AudioPilot latest maintenance failure -->`nOld run"}) | ConvertTo-Json -AsArray }
        else { '[]' }
    }
    elseif ($Arguments[1] -notin @('create', 'close', 'edit')) { throw 'Unexpected issue operation.' }
}
function Invoke-WebRequest {
    [CmdletBinding()]
    param([uri]$Uri, [string]$Method, [int]$MaximumRedirection, [int]$TimeoutSec)
    $requests.Add(@{ uri = $Uri.AbsoluteUri; method = $Method; redirects = $MaximumRedirection; timeout = $TimeoutSec })
    if ($case.networkFailure) { throw "Injected transport failure at $Uri" }
    [pscustomobject]@{ StatusCode = 200 }
}
$cases = @(
    @{ name = 'not configured'; recovered = $true; url = ''; calls = 0; existing = $false; close = 0; create = 0; fails = $false; networkFailure = $false },
    @{ name = 'healthy feed'; recovered = $true; url = $privateUrl; calls = 1; existing = $true; close = 1; create = 0; fails = $false; networkFailure = $false },
    @{ name = 'failed feed'; recovered = $false; url = $privateUrl; calls = 0; existing = $false; close = 0; create = 1; fails = $false; networkFailure = $false },
    @{ name = 'failed monitor'; recovered = $true; url = $privateUrl; calls = 1; existing = $true; close = 0; create = 0; fails = $true; networkFailure = $true },
    @{ name = 'healthy stable feed'; channel = 'stable'; recovered = $true; url = $privateUrl; calls = 1; existing = $true; close = 1; create = 0; fails = $false; networkFailure = $false },
    @{ name = 'repeated stable failure'; channel = 'stable'; recovered = $false; url = $privateUrl; calls = 0; existing = $true; close = 0; create = 0; fails = $false; networkFailure = $false },
    @{ name = 'stable heartbeat failure'; channel = 'stable'; recovered = $true; url = $privateUrl; calls = 1; existing = $true; close = 0; create = 0; fails = $true; networkFailure = $true },
    @{ name = 'failed stable feed'; channel = 'stable'; recovered = $false; url = $privateUrl; calls = 0; existing = $false; close = 0; create = 1; fails = $false; networkFailure = $false }
)
foreach ($url in @($privateUrl.Replace('https:', 'http:'), $privateUrl.Replace('hc-ping.com', 'example.com'), ($privateUrl + '?secret=private'), ($privateUrl + '/start'))) {
    $cases += @{ name = 'invalid endpoint'; recovered = $true; url = $url; calls = 0; existing = $false; close = 0; create = 1; fails = $true; networkFailure = $false }
}
try {
    foreach ($case in $cases) {
        $requests.Clear(); $commands.Clear()
        $channel = if ($case.ContainsKey('channel')) { $case.channel } else { 'staging' }
        $variable = "UPDATE_$($channel.ToUpperInvariant())_HEARTBEAT_URL"
        [Environment]::SetEnvironmentVariable($variable, $case.url, 'Process')
        $failure = $null
        try { & $reporter -Channel $channel -FailureStage renewal -Recovered:($case.recovered) -RunUrl 'https://github.com/Haanuwaa/AudioPilot/actions/runs/1' }
        catch { $failure = $_.Exception.Message }
        if (($null -ne $failure) -ne $case.fails) { throw "Unexpected outcome: $($case.name)" }
        if ($requests.Count -ne $case.calls) { throw "Unexpected heartbeat count: $($case.name)" }
        if (@($commands | Where-Object { $_[1] -eq 'close' }).Count -ne $case.close -or @($commands | Where-Object { $_[1] -eq 'create' }).Count -ne $case.create) { throw "Incorrect alert handling: $($case.name)" }
        $updates = @($commands | Where-Object { $_[1] -eq 'edit' })
        $expectedEdit = $channel -eq 'stable' -and $case.existing -and (!$case.recovered -or $case.networkFailure)
        if ($updates.Count -ne [int]$expectedEdit) { throw "Unexpected alert refresh: $($case.name)" }
        if ($expectedEdit) {
            $body = $updates[0][-1]
            $stage = if ($case.networkFailure) { 'heartbeat' } else { 'renewal' }
            if (!$body.Contains('First incident') -or $body.Contains('Old run') -or !$body.Contains("**$stage**") -or
                !$body.Contains('https://github.com/Haanuwaa/AudioPilot/actions/runs/1') -or $body.Contains('hc-ping.com')) {
                throw 'Failed stage or run link missing, old evidence overwritten or private heartbeat disclosed.'
            }
        }
        if ($failure -and ($failure.Contains('hc-ping.com') -or $failure.Contains('01234567-89ab'))) { throw 'Private monitor URL leaked.' }
        if ($env:UPDATE_STAGING_HEARTBEAT_URL -or $env:UPDATE_STABLE_HEARTBEAT_URL) { throw 'Heartbeat URL remained in the child environment.' }
        foreach ($request in $requests) {
            if ($request.uri -cne $privateUrl -or $request.method -cne 'Get' -or $request.redirects -ne 0 -or $request.timeout -ne 15) { throw 'Unsafe heartbeat request options.' }
        }
    }

    $root = Join-Path ([IO.Path]::GetTempPath()) ("AudioPilot-Readback-" + [guid]::NewGuid().ToString('N'))
    try {
        $source = Join-Path $root 'renewal'
        New-Item -ItemType Directory -Path (Join-Path $source 'metadata') -Force | Out-Null
        'verified timestamp' | Set-Content -LiteralPath (Join-Path $source 'metadata/timestamp.json')
        $confirm = Join-Path $root 'confirm-stable-renewal.ps1'
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../confirm-stable-renewal.ps1') -Destination $confirm
        @'
[CmdletBinding()]
param([string]$Channel, [switch]$CheckOnly, [string]$Publisher, [string]$BootstrapHash, [int]$MinimumRootVersion, [string]$OutputDirectory)
if (!$CheckOnly -or $Channel -cne 'stable' -or $MinimumRootVersion -ne 2 -or $BootstrapHash -cne ('a' * 64)) {
    throw 'The readback must verify the stable feed without publishing and preserve bootstrap policy.'
}
New-Item -ItemType Directory -Path (Join-Path $OutputDirectory 'metadata') -Force | Out-Null
@{ channel = 'stable'; rootVersion = 2; action = 'checked'; warnings = @(); metadataVersion = $proof.version } |
    ConvertTo-Json | Set-Content -LiteralPath (Join-Path $OutputDirectory 'health.json')
$proof.timestamp | Set-Content -LiteralPath (Join-Path $OutputDirectory 'metadata/timestamp.json')
'@ | Set-Content -LiteralPath (Join-Path $root 'renew-update-staging.ps1')
        $proofs = @(
            @{ action = 'unchanged'; version = 6; timestamp = 'unused'; error = '' },
            @{ action = 'renewed'; version = 7; timestamp = 'verified timestamp'; error = '' },
            @{ action = 'renewed'; version = 6; timestamp = 'older timestamp'; error = 'renewed version' },
            @{ action = 'renewed'; version = 7; timestamp = 'different bytes'; error = 'timestamp bytes differ' }
        )
        foreach ($proof in $proofs) {
            @{ channel = 'stable'; rootVersion = 2; action = $proof.action; warnings = @(); metadataVersion = 7 } |
                ConvertTo-Json | Set-Content -LiteralPath (Join-Path $source 'health.json')
            $readback = Join-Path $root ([guid]::NewGuid().ToString('N'))
            try {
                & $confirm -RenewalDirectory $source -ReadbackDirectory $readback -Publisher 'fixture' -BootstrapHash ('a' * 64) -MinimumRootVersion 2 | Out-Null
                if ($proof.error) { throw 'The readback accepted unexpected public metadata.' }
                if ($proof.action -eq 'unchanged' -and (Test-Path -LiteralPath $readback)) { throw 'The no-op made an extra readback.' }
            }
            catch { if (!$proof.error -or !$_.Exception.Message.Contains($proof.error)) { throw } }
        }
    }
    finally {
        if ([IO.Path]::GetFileName($root) -cmatch '^AudioPilot-Readback-[a-f0-9]{32}$' -and (Test-Path -LiteralPath $root)) {
            Remove-Item -LiteralPath $root -Recurse -Force
        }
    }
    $fallback = Join-Path $PSScriptRoot '../invoke-stable-maintenance-fallback.ps1'
    $scenarios = @(
        @{ hours = 1; expected = 'Recent success' }
        @{ hours = 1; active = $true; expected = 'In progress' }
        @{ hours = 3; active = $true; expected = 'stalled' }
        @{ hours = 0.2; failure = $true; expected = 'Retry cooldown' }
        @{ hours = 3; preview = $true; expected = 'Due' }
        @{ hours = 3; expected = 'Requested' }
        @{ hours = 3; disable = $true; expected = 'Disabled' }
        @{ hours = 3; offline = $true; expected = 'Unable to read' }
    )
    foreach ($scenario in $scenarios) {
        & {
            $attempts = [Collections.Generic.List[string]]::new()
            function gh {
                $global:LASTEXITCODE = 0
                switch ($args[0]) {
                    'variable' { if ($scenario['disable']) { 'false' } else { 'true' } }
                    'run' {
                        if ($scenario['offline']) { $global:LASTEXITCODE = 1; return }
                        @{
                            databaseId = 1
                            status = if ($scenario['active']) { 'queued' } else { 'completed' }
                            conclusion = if ($scenario['failure']) { 'failure' } else { 'success' }
                            createdAt = [DateTimeOffset]::UtcNow.AddHours(-$scenario.hours)
                        } | ConvertTo-Json -AsArray
                    }
                    'workflow' { $attempts.Add(($args -join ' ')) }
                    default { throw 'Unexpected GitHub operation.' }
                }
            }
            try { $outcome = & $fallback -Dispatch:(!$scenario['preview']) }
            catch { $outcome = $_.Exception.Message }
            if ($outcome -notlike "*$($scenario.expected)*") { throw "Unexpected fallback result $outcome" }
            $expected = if ($scenario.expected -eq 'Requested') { 1 } else { 0 }
            if ($attempts.Count -ne $expected -or ($expected -and $attempts[0] -cne 'workflow run update-stable.yml --repo Haanuwaa/AudioPilot --ref main')) {
                throw 'Unexpected stable maintenance dispatch.'
            }
        }
    }
    @{ passed = $true; cases = ($cases.Count + $proofs.Count + $scenarios.Count); realNetworkRequests = 0; privateUrlRedacted = $true } | ConvertTo-Json
}
finally { Remove-Item Env:UPDATE_STAGING_HEARTBEAT_URL,Env:UPDATE_STABLE_HEARTBEAT_URL -ErrorAction SilentlyContinue }
