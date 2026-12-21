Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = Join-Path $PSScriptRoot "../../artifacts/testresults/performance-report/$([guid]::NewGuid().ToString('N'))"
$current = Join-Path $root 'current'
$baseline = Join-Path $root 'baseline'
New-Item -ItemType Directory -Path $current, $baseline -Force | Out-Null
$names = @('picker-lifetime-Dark', 'picker-lifetime-Light', 'media-overlay-lifetime-Dark', 'media-overlay-lifetime-Light',
    'mixer-lifecycle', 'media-command-lifecycle', 'output-role-switches', 'input-role-switches')
foreach ($name in $names) {
    $latencyName = switch -Wildcard ($name) {
        'picker-lifetime-*' { 'MedianOpenMs' }
        'media-overlay-lifetime-*' { 'MedianUpdateMs' }
        default { 'MedianMs' }
    }
    @{ SchemaVersion = 1; Scenario = $name; Architecture = 'X64'; Runtime = '.NET test'; WorkloadVersion = 1
        FocusedMeasurement = $true; TelemetryOptOut = $true; TestConfiguration = 'Release'
        Iterations = 20; WarmupIterations = 5; SampleInterval = 10; $latencyName = 2
        Samples = @(@{ Cycle = 2; Handles = 99; PrivateBytes = 99000; ManagedBytes = 99000; CommittedGcBytes = 99000 },
            @{ Cycle = 10; Handles = 10; PrivateBytes = 1000; ManagedBytes = 500; CommittedGcBytes = 900 },
            @{ Cycle = 20; Handles = 13; PrivateBytes = 1400; ManagedBytes = 600; CommittedGcBytes = 1100 }) } |
        ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $current "$name.json") -Encoding utf8
}
$reporter = Join-Path $PSScriptRoot '../report-performance-trends.ps1'
& $reporter -ReportDirectory $current -Architecture X64 -JobSummaryPath ''
$first = Get-Content (Join-Path $current 'summary.json') -Raw | ConvertFrom-Json
if ($first.Scenarios.Count -ne 8 -or @($first.Scenarios | Where-Object { $_.LateMinusEarlyHandles -ne 3 -or $_.LateMinusEarlyPrivateBytes -ne 400 -or $_.LateMinusEarlyManagedBytes -ne 100 -or $_.LateMinusEarlyCommittedGcBytes -ne 200 -or $_.ResourceSamples -ne 2 }).Count -ne 0) { throw 'Incorrect growth calculations.' }
Copy-Item -LiteralPath (Join-Path $current 'summary.json') -Destination $baseline
& $reporter -ReportDirectory $current -Architecture X64 -BaselineDirectory $baseline -JobSummaryPath ''
$comparison = Get-Content (Join-Path $current 'summary.json') -Raw | ConvertFrom-Json
if (@($comparison.Scenarios | Where-Object MedianChangeMs -ne 0).Count -ne 0) { throw 'Incorrect baseline comparison.' }
$legacy = Get-Content (Join-Path $baseline 'summary.json') -Raw | ConvertFrom-Json -AsHashtable
foreach ($row in $legacy.Scenarios) { $row.Remove('TelemetryOptOut'); $row.Remove('TestConfiguration') }
$malformed = Get-Content (Join-Path $baseline 'summary.json') -Raw | ConvertFrom-Json -AsHashtable
foreach ($row in $malformed.Scenarios) { $row.Iterations = $true }
$partial = '{"SchemaVersion":1,"Architecture":"X64","Scenarios":['
foreach ($data in @(($legacy | ConvertTo-Json -Depth 8), ($malformed | ConvertTo-Json -Depth 8), $partial, ($partial + 'null,{"TelemetryOptOut":true}]}'))) {
    $data | Set-Content (Join-Path $baseline 'summary.json')
    & $reporter -ReportDirectory $current -Architecture X64 -BaselineDirectory $baseline -JobSummaryPath ''
    $unmatched = Get-Content (Join-Path $current 'summary.json') -Raw | ConvertFrom-Json
    if ($unmatched.Scenarios.Count -ne 8 -or @($unmatched.Scenarios | Where-Object { $null -ne $_.MedianChangeMs }).Count) {
        throw 'Missing current results or compared a baseline with incomplete metadata.'
    }
}
$first | ConvertTo-Json -Depth 8 | Set-Content (Join-Path $baseline 'summary.json')
$mixerPath = Join-Path $current 'mixer-lifecycle.json'
$original = Get-Content -LiteralPath $mixerPath -Raw
foreach ($mutation in @(
    @{ Key = 'TestConfiguration'; Value = 'Debug' },
    @{ Key = 'FocusedMeasurement'; Value = $false },
    @{ Key = 'TelemetryOptOut'; Value = $false },
    @{ Key = 'Runtime'; Value = '.NET different' },
    @{ Key = 'WarmupIterations'; Value = 4 },
    @{ Key = 'SampleInterval'; Value = 5 },
    @{ Key = 'WorkloadVersion'; Value = 2 }
)) {
    $report = $original | ConvertFrom-Json -AsHashtable
    $report[$mutation.Key] = $mutation.Value
    $report | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $mixerPath
    & $reporter -ReportDirectory $current -Architecture X64 -BaselineDirectory $baseline -JobSummaryPath ''
    $different = Get-Content -LiteralPath (Join-Path $current 'summary.json') -Raw | ConvertFrom-Json
    $skipped = @($different.Scenarios | Where-Object { $null -eq $_.MedianChangeMs })
    if ($skipped.Count -ne 1 -or $skipped[0].Scenario -cne 'mixer-lifecycle') {
        throw "Compared incompatible $($mutation.Key), or suppressed other matching scenarios."
    }
}

foreach ($mutation in @(
    @{ Key = 'Samples'; Value = @(@{ Cycle = 1; Handles = 3; PrivateBytes = 100; ManagedBytes = 50; CommittedGcBytes = 75 }); Error = 'No resource samples after warm-up' },
    @{ Key = 'TelemetryOptOut'; Value = 'false'; Error = 'Invalid workload metadata' },
    @{ Key = 'Architecture'; Value = 'Arm64'; Error = 'Wrong process architecture' },
    @{ Key = 'Samples'; Value = @(@{ Cycle = 21; Handles = 3; PrivateBytes = 100; ManagedBytes = 50 }); Error = 'Invalid resource sample' },
    @{ Key = 'Architecture'; Value = $null; Error = 'Wrong process architecture' },
    @{ Key = 'SchemaVersion'; Value = $true; Error = 'Invalid report schema or scenario' },
    @{ Key = 'SchemaVersion'; Value = 99; Error = 'Invalid report schema or scenario' },
    @{ Key = 'Scenario'; Value = 'other-workload'; Error = 'Invalid report schema or scenario' }
)) {
    $report = $original | ConvertFrom-Json -AsHashtable
    $report[$mutation.Key] = $mutation.Value
    $report | ConvertTo-Json -Depth 4 | Set-Content -LiteralPath $mixerPath
    $rejected = $false
    try { & $reporter -ReportDirectory $current -Architecture X64 -JobSummaryPath '' }
    catch { if ($_.Exception.Message -notlike "*$($mutation.Error)*") { throw }; $rejected = $true }
    if (-not $rejected) { throw "Accepted invalid performance metadata: $($mutation.Key)" }
}
Write-Host 'Performance report calculations, baseline compatibility, and identity validation passed.'
