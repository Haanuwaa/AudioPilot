Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$runner = Join-Path $repositoryRoot 'scripts/run-tests.ps1'
$project = Join-Path $repositoryRoot 'AudioPilot.Tests/AudioPilot.Tests.csproj'
$runRoot = Join-Path $repositoryRoot "artifacts/testresults/script-tests/$([Guid]::NewGuid().ToString('N'))"
$toolsRoot = Join-Path $runRoot 'tools'
New-Item -ItemType Directory -Path $toolsRoot -Force | Out-Null
Copy-Item -LiteralPath (Join-Path $PSScriptRoot 'fixtures/dotnet.ps1') -Destination $toolsRoot

function Get-TestRunDirectory([string]$Root) {
    $run = Get-Content -LiteralPath (Join-Path $Root 'latest.json') -Raw | ConvertFrom-Json
    if ($run.RunId -notmatch '^[a-f0-9]{32}$') { throw 'Invalid test run identity.' }
    return Join-Path $Root $run.RunId
}
function Get-TestRecord([string]$Root) {
    return Get-Content -LiteralPath (Join-Path (Get-TestRunDirectory $Root) 'record.json') -Raw
}

$savedEnvironment = @{}
$interactionVariables = @('AUDIOPILOT_RUN_AUDIO_HARDWARE', 'AUDIOPILOT_RUN_VISUAL_WPF', 'AUDIOPILOT_TEST_SHOW_WINDOWS', 'AUDIOPILOT_RUN_HARDWARE_SOAK')
$soakVariables = @('AUDIOPILOT_HARDWARE_SOAK_MINUTES', 'AUDIOPILOT_TEST_OUTPUT_DEVICE_A', 'AUDIOPILOT_TEST_OUTPUT_DEVICE_B', 'AUDIOPILOT_TEST_INPUT_DEVICE_A', 'AUDIOPILOT_TEST_INPUT_DEVICE_B')
foreach ($name in @('PATH', 'AUDIOPILOT_TEST_FOCUSED_MEASUREMENT', 'TESTINGPLATFORM_TELEMETRY_OPTOUT', 'DOTNET_CLI_TELEMETRY_OPTOUT', 'AUDIOPILOT_TEST_ALLOW_RUNNING_UI', 'AUDIOPILOT_DISABLE_CONSOLE_LOGGING', 'AUDIOPILOT_SCRIPT_TEST_FAIL_CATEGORY', 'AUDIOPILOT_SCRIPT_TEST_MIXED_STREAMS', 'AUDIOPILOT_REQUIRE_INTEGRATION_HARDWARE', 'AUDIOPILOT_SCRIPT_TEST_GATE_ROOT', 'AUDIOPILOT_SCRIPT_TEST_TRX') + $interactionVariables + $soakVariables) {
    $savedEnvironment[$name] = [Environment]::GetEnvironmentVariable($name)
}
Push-Location $runRoot
try {
    $env:PATH = $toolsRoot + [IO.Path]::PathSeparator + $env:PATH
    $env:AUDIOPILOT_TEST_ALLOW_RUNNING_UI = '1'
    $env:AUDIOPILOT_DISABLE_CONSOLE_LOGGING = 'original'
    $env:AUDIOPILOT_TEST_FOCUSED_MEASUREMENT = 'inherited'
    $env:TESTINGPLATFORM_TELEMETRY_OPTOUT = '0'
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '0'
    foreach ($name in $interactionVariables) { [Environment]::SetEnvironmentVariable($name, '1') }
    Remove-Item Env:AUDIOPILOT_SCRIPT_TEST_FAIL_CATEGORY -ErrorAction SilentlyContinue
    Remove-Item Env:AUDIOPILOT_SCRIPT_TEST_MIXED_STREAMS -ErrorAction SilentlyContinue
    Remove-Item Env:AUDIOPILOT_REQUIRE_INTEGRATION_HARDWARE -ErrorAction SilentlyContinue
    if ((Get-Command dotnet).Source -ne (Join-Path $toolsRoot 'dotnet.ps1')) { throw 'The fake dotnet was not selected.' }
    $extra = @('--long-running', '120', '--diagnostic-output-directory', 'directory with spaces; $(literal)', '--crashdump', '--crashdump-type', 'Full')
    & $runner -Category full -Project $project -Coverage -ShowLogs -DotnetTestArgs $extra
    if ($LASTEXITCODE -ne 0) { throw 'Full invocation failed.' }
    foreach ($category in @('unit', 'integration', 'stress')) {
        $record = Get-TestRecord "artifacts/testresults/coverage/$category" | ConvertFrom-Json
        foreach ($argument in $extra) {
            if ($argument -cnotin $record.Arguments) { throw "Argument was not preserved: $argument" }
        }
        if (@($record.Arguments | Where-Object { $_ -eq '--crashdump' }).Count -ne 1 -or
            @($record.Arguments | Where-Object { $_ -eq '--crashdump-type' }).Count -ne 1 -or
            'Mini' -in $record.Arguments) { throw 'Explicit crash-dump arguments were duplicated or overridden.' }
        if ($record.TelemetryOptOut -ne '1' -or $record.CliTelemetryOptOut -ne '1') { throw "Testing platform telemetry was enabled during $category." }
        if ($record.Logging) { throw 'ShowLogs did not clear inherited suppression.' }
        if ($record.AudioHardware -or $record.VisualWpf -or $record.ShowWindows -or $record.HardwareSoak) {
            throw "Default $category run inherited permission to affect the desktop or audio."
        }
        $policyIndex = [Array]::IndexOf($record.Arguments, '--zero-tests-policy')
        $expectedPolicy = if ($category -eq 'integration') { 'allow-skipped' } else { 'strict' }
        if ($policyIndex -lt 0 -or $record.Arguments[$policyIndex + 1] -ne $expectedPolicy) {
            throw "Default $category run did not preserve its expected zero-test policy."
        }
        if ($category -ne 'unit' -and '--no-build' -notin $record.Arguments) { throw 'A later category rebuilt the solution.' }
    }
    & $runner -Category unit -Project $project -NoBuild
    if ($LASTEXITCODE -ne 0 -or $env:AUDIOPILOT_DISABLE_CONSOLE_LOGGING -ne 'original') { throw 'The caller logging environment was not restored.' }
    $record = Get-TestRecord 'artifacts/testresults/unit' | ConvertFrom-Json
    if ($env:GITHUB_ACTIONS -eq 'true' -and '--show-slowest-tests' -notin $record.Arguments) {
        throw 'The CI unit run lost its slow test summary.'
    }
    if ($record.TelemetryOptOut -ne '1' -or $env:TESTINGPLATFORM_TELEMETRY_OPTOUT -ne '0' -or $env:DOTNET_CLI_TELEMETRY_OPTOUT -ne '0') {
        throw 'The runner must isolate test platform telemetry and restore the caller setting.'
    }
    Remove-Item Env:TESTINGPLATFORM_TELEMETRY_OPTOUT
    $dumpTypeIndex = [Array]::IndexOf($record.Arguments, '--crashdump-type')
    if ('--crashdump' -notin $record.Arguments -or $dumpTypeIndex -lt 0 -or $record.Arguments[$dumpTypeIndex + 1] -ne 'Mini') {
        throw 'Default test runs must collect a native mini dump if the process crashes.'
    }
    foreach ($name in $interactionVariables) {
        if ([Environment]::GetEnvironmentVariable($name) -ne '1') { throw "Caller environment was not restored: $name" }
    }

    foreach ($category in @('visual', 'hardware-soak')) {
        $rejected = $false
        try { & $runner -Category $category -Project $project -NoBuild }
        catch {
            if ($_.Exception.Message -notmatch '-Allow(DesktopInteraction|HardwareAudio)') { throw }
            $rejected = $true
        }
        if (-not $rejected) { throw "$category accepted inherited environment without explicit permission." }
        if (Test-Path "artifacts/testresults/$category") { throw "$category launched tests before checking permission." }
    }

    foreach ($name in $soakVariables | Where-Object { $_ -ne 'AUDIOPILOT_HARDWARE_SOAK_MINUTES' }) {
        [Environment]::SetEnvironmentVariable($name, $name)
    }
    foreach ($scenario in @(@{ Minutes = ''; Timeout = '100m' }, @{ Minutes = '120'; Timeout = '370m' })) {
        $env:AUDIOPILOT_HARDWARE_SOAK_MINUTES = $scenario.Minutes
        & $runner -Category hardware-soak -AllowHardwareAudio -Project $project -NoBuild
        if ($LASTEXITCODE -ne 0) { throw 'Hardware soak invocation failed.' }
        $record = Get-TestRecord 'artifacts/testresults/hardware-soak' | ConvertFrom-Json
        if ($record.TelemetryOptOut -ne '1' -or (Test-Path Env:TESTINGPLATFORM_TELEMETRY_OPTOUT)) {
            throw 'Hardware soak must suppress telemetry without leaving the variable set.'
        }
        $timeoutIndex = [Array]::IndexOf($record.Arguments, '--timeout')
        if ($timeoutIndex -lt 0 -or $record.Arguments[$timeoutIndex + 1] -ne $scenario.Timeout) {
            throw 'Hardware soak timeout does not cover all sequential soaks plus cleanup.'
        }
    }
    & $runner -Category hardware-soak -AllowHardwareAudio -Project $project -NoBuild -DotnetTestArgs @('--timeout', '400m')
    $record = Get-TestRecord 'artifacts/testresults/hardware-soak' | ConvertFrom-Json
    if (@($record.Arguments | Where-Object { $_ -eq '--timeout' }).Count -ne 1 -or '400m' -notin $record.Arguments) {
        throw 'Explicit soak timeout was overridden.'
    }

    & $runner -Category unit -Project $project -NoBuild -DotnetTestArgs @('--timeout=2m', '--long-running=90')
    $record = Get-TestRecord 'artifacts/testresults/unit' | ConvertFrom-Json
    if ('2m' -notin $record.Arguments -or @($record.Arguments | Where-Object { $_ -eq '--timeout' }).Count -ne 1 -or
        '90' -notin $record.Arguments -or @($record.Arguments | Where-Object { $_ -eq '--long-running' }).Count -ne 1) {
        throw 'Equals-form timing options were duplicated or overridden.'
    }

    & $runner -Category visual -AllowDesktopInteraction -Project $project -NoBuild
    if ($LASTEXITCODE -ne 0) { throw 'Explicit visual invocation failed.' }
    $record = Get-TestRecord 'artifacts/testresults/visual' | ConvertFrom-Json
    if ($record.FocusedMeasurement) { throw 'Full visual suite reported a focused measurement.' }
    if ($record.ShowWindows -ne '1' -or $record.VisualWpf -ne '1' -or $record.AudioHardware -or $record.HardwareSoak) {
        throw 'Visual opt-in did not stay separate from audio permission.'
    }

    $completeVisualReport = Get-TestRecord 'artifacts/testresults/visual'
    $completeUnitReport = Get-TestRecord 'artifacts/testresults/unit'
    & $runner -Category visual -AllowDesktopInteraction -TestClass TestWindowFactoryTests -TestMethod VisibleFixture_UsesAppPaletteControlsAndNativeTitleBarWithoutChangingApplicationTheme -Project $project -NoBuild
    if ($LASTEXITCODE -ne 0) { throw 'Focused visual invocation failed.' }
    $record = Get-TestRecord 'artifacts/testresults/focused/visual' | ConvertFrom-Json
    if ($record.FocusedMeasurement -ne '1' -or $env:AUDIOPILOT_TEST_FOCUSED_MEASUREMENT -ne 'inherited') {
        throw 'The runner must mark focused measurements and restore the caller setting.'
    }
    $queryIndex = [Array]::IndexOf($record.Arguments, '--filter-query')
    if ($record.Arguments[$queryIndex + 1] -cne '/*/*/TestWindowFactoryTests/VisibleFixture_UsesAppPaletteControlsAndNativeTitleBarWithoutChangingApplicationTheme/[Category=VisualWpf]') {
        throw 'Focused visual invocation lost its class, method, or category filter.'
    }
    & $runner -Category stress -TestClass MixerViewModelChurnTests -TestMethod RepeatedCreationRefreshAndIdleTrim_ReportsResources -Coverage -Project $project -NoBuild
    $record = Get-TestRecord 'artifacts/testresults/coverage/focused/stress' | ConvertFrom-Json
    if ($record.FocusedMeasurement) { throw 'Coverage results cannot serve as focused measurements.' }
    & $runner -Category unit -TestClass SettingsValidationServiceTests -Project $project -NoBuild
    if ($LASTEXITCODE -ne 0) { throw 'Focused unit invocation failed.' }
    $record = Get-TestRecord 'artifacts/testresults/focused/unit' | ConvertFrom-Json
    $queryIndex = [Array]::IndexOf($record.Arguments, '--filter-query')
    if ($record.Arguments[$queryIndex + 1] -cne '/*/*/SettingsValidationServiceTests/*/[(Category!=Integration)&(Category!=Stress)&(Category!=VisualWpf)&(Category!=HardwareSoak)]' -or $record.ShowWindows) {
        throw 'Focused unit invocation weakened category isolation.'
    }
    if ((Get-TestRecord 'artifacts/testresults/visual') -cne $completeVisualReport -or
        (Get-TestRecord 'artifacts/testresults/unit') -cne $completeUnitReport) {
        throw 'Focused checks overwrote complete-suite reports.'
    }
    $rejected = $false
    try { & $runner -Category full -TestClass TestWindowFactoryTests -Project $project -NoBuild }
    catch { $rejected = $_.Exception.Message -match 'specific category' }
    if (-not $rejected) { throw 'A focused full run must be rejected instead of failing midway through unrelated empty categories.' }

    & $runner -Category full -AllowHardwareAudio -Project $project -NoBuild
    if ($LASTEXITCODE -ne 0) { throw 'Explicit hardware invocation failed.' }
    foreach ($category in @('unit', 'integration', 'stress')) {
        $record = Get-TestRecord "artifacts/testresults/$category" | ConvertFrom-Json
        $expectedAudioPermission = if ($category -eq 'integration') { '1' } else { '' }
        if ([string]$record.AudioHardware -ne $expectedAudioPermission -or $record.ShowWindows -or $record.VisualWpf -or $record.HardwareSoak) {
            throw "Hardware opt-in leaked across categories: $category"
        }
        $policyIndex = [Array]::IndexOf($record.Arguments, '--zero-tests-policy')
        $expectedPolicy = if ($category -eq 'integration') { 'allow-skipped' } else { 'strict' }
        if ($policyIndex -lt 0 -or $record.Arguments[$policyIndex + 1] -ne $expectedPolicy) {
            throw "Optional hardware invocation did not preserve the zero-test policy for $category."
        }
    }

    $env:AUDIOPILOT_REQUIRE_INTEGRATION_HARDWARE = '1'
    & $runner -Category unit -Project $project -NoBuild
    $record = Get-TestRecord 'artifacts/testresults/unit' | ConvertFrom-Json
    if ($record.RequireHardware -or $record.Integration -or $record.Stress -or $record.AudioHardware) {
        throw 'Unit run inherited integration, stress or hardware flags.'
    }
    if ($env:AUDIOPILOT_REQUIRE_INTEGRATION_HARDWARE -ne '1') { throw 'Hardware requirement was not restored.' }
    & $runner -Category integration -AllowHardwareAudio -Project $project -NoBuild
    if ($LASTEXITCODE -ne 0) { throw 'Required hardware invocation failed.' }
    $record = Get-TestRecord 'artifacts/testresults/integration' | ConvertFrom-Json
    $policyIndex = [Array]::IndexOf($record.Arguments, '--zero-tests-policy')
    if ($policyIndex -lt 0 -or $record.Arguments[$policyIndex + 1] -ne 'strict') { throw 'Required hardware allowed all tests to skip.' }
    if (($record.Arguments -join ' ') -notmatch 'Execution!=Explicit') { throw 'Hardware run includes explicit Windows configuration tests.' }
    foreach ($mode in @('not-runnable', 'partial-skip')) {
        $env:AUDIOPILOT_SCRIPT_TEST_TRX = $mode
        $rejected = $false
        try { & $runner -Category integration -AllowHardwareAudio -Project $project -NoBuild }
        catch { if ($_.Exception.Message -notlike '*TRX report*') { throw }; $rejected = $true }
        if (-not $rejected) { throw "Required hardware accepted '$mode' evidence." }
    }
    Remove-Item Env:AUDIOPILOT_SCRIPT_TEST_TRX
    Remove-Item Env:AUDIOPILOT_REQUIRE_INTEGRATION_HARDWARE

    Remove-Item Env:AUDIOPILOT_TEST_ALLOW_RUNNING_UI
    function Get-Process { param([string]$Name) if ($Name -eq 'AudioPilot') { [pscustomobject]@{ Id = 1 } } }
    try {
        & $runner -Category pure -Project $project -NoBuild
        if ($LASTEXITCODE -ne 0) { throw 'Pure tests were blocked by the running-app guard.' }
        $record = Get-TestRecord 'artifacts/testresults/pure' | ConvertFrom-Json
        $query = $record.Arguments[[Array]::IndexOf($record.Arguments, '--filter-query') + 1]
        if ($query -notlike '*Execution=Pure*' -or $record.AudioHardware -or $record.VisualWpf -or $record.ShowWindows) {
            throw 'Pure tests lost their explicit discovery or interaction restrictions.'
        }
        foreach ($override in @('', '0', 'false', 'yes')) {
            $env:AUDIOPILOT_TEST_ALLOW_RUNNING_UI = $override
            $blocked = $false
            try { & $runner -Category unit -Project $project -NoBuild }
            catch { $blocked = $_.Exception.Message -like '*UI is running*' }
            if (-not $blocked) { throw "The unit suite accepted an implicit UI override: '$override'." }
        }
        $env:AUDIOPILOT_TEST_ALLOW_RUNNING_UI = 'true'
        & $runner -Category unit -Project $project -NoBuild
        if ($LASTEXITCODE -ne 0) { throw 'Explicit running-UI override failed.' }
    }
    finally { Remove-Item Function:Get-Process; $env:AUDIOPILOT_TEST_ALLOW_RUNNING_UI = '1' }

    $gateRoot = Join-Path $runRoot 'concurrent'
    New-Item -ItemType Directory -Path $gateRoot -Force | Out-Null
    $env:AUDIOPILOT_SCRIPT_TEST_GATE_ROOT = $gateRoot
    $info = [Diagnostics.ProcessStartInfo]::new((Get-Command pwsh).Source)
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    $info.WorkingDirectory = $runRoot
    foreach ($argument in @('-NoProfile', '-File', $runner, '-Category', 'unit', '-Project', $project, '-NoBuild', '-TestClass', 'FirstConcurrentProbe')) { $info.ArgumentList.Add($argument) }
    $first = [Diagnostics.Process]::Start($info)
    try {
        $watch = [Diagnostics.Stopwatch]::StartNew()
        while (-not (Test-Path -LiteralPath (Join-Path $gateRoot 'started'))) {
            if ($watch.Elapsed.TotalSeconds -gt 5) { throw 'First concurrent test run did not start.' }
            Start-Sleep -Milliseconds 20
        }
        $firstDirectory = [IO.File]::ReadAllText((Join-Path $gateRoot 'started'))
        if ((Test-Path -LiteralPath (Join-Path $gateRoot 'started.tmp')) -or
            -not (Test-Path -LiteralPath (Join-Path $firstDirectory 'record.json') -PathType Leaf)) {
            throw 'Concurrent test readiness was signaled before publishing the complete run path.'
        }
        & $runner -Category unit -Project $project -NoBuild -TestClass SecondConcurrentProbe
        $secondDirectory = Get-TestRunDirectory 'artifacts/testresults/focused/unit'
        if ($firstDirectory -eq $secondDirectory -or -not (Test-Path -LiteralPath (Join-Path $firstDirectory 'record.json'))) {
            throw 'A concurrent focused run replaced the active invocation.'
        }
    }
    finally {
        Set-Content -LiteralPath (Join-Path $gateRoot 'release') -Value release
        if (-not $first.WaitForExit(8000)) { $first.Kill(); $first.WaitForExit(); throw 'Concurrent test helper failed to stop.' }
        if ($first.ExitCode -ne 0) { throw 'First concurrent test run failed.' }
        $first.Dispose()
        Remove-Item Env:AUDIOPILOT_SCRIPT_TEST_GATE_ROOT
    }
    if (-not (Test-Path -LiteralPath (Join-Path $secondDirectory 'record.json'))) { throw 'The first run overwrote the second run results.' }

    foreach ($withCoverage in @($false, $true)) {
        $resultsRoot = if ($withCoverage) { 'artifacts/testresults/coverage/unit' } else { 'artifacts/testresults/unit' }
        & $runner -Category unit -Project $project -NoBuild -Coverage:$withCoverage
        $firstDirectory = Get-TestRunDirectory $resultsRoot
        Set-Content -LiteralPath (Join-Path $firstDirectory 'previous-crash.dmp') -Value 'dump sentinel'
        & $runner -Category unit -Project $project -NoBuild -Coverage:$withCoverage
        $secondDirectory = Get-TestRunDirectory $resultsRoot
        if ($firstDirectory -eq $secondDirectory -or
            (Get-Content -LiteralPath (Join-Path $firstDirectory 'previous-crash.dmp') -Raw).Trim() -ne 'dump sentinel') {
            throw 'A later run replaced an earlier invocation or its crash evidence.'
        }
    }

    $resultsRoot = 'artifacts/testresults/unit'
    $activeDirectory = Join-Path $resultsRoot ([Guid]::NewGuid().ToString('N'))
    $foreignDirectory = Join-Path $resultsRoot ([Guid]::NewGuid().ToString('N'))
    New-Item -ItemType Directory -Path $activeDirectory, $foreignDirectory -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $foreignDirectory 'run.json') -Value '{'
    $seeded = @(foreach ($index in 1..20) {
        $id = [Guid]::NewGuid().ToString('N')
        $directory = Join-Path $resultsRoot $id
        New-Item -ItemType Directory -Path $directory -Force | Out-Null
        @{ Owner = 'AudioPilot.TestRunner'; RunId = $id; ExitCode = 0; CompletedUtc = [DateTimeOffset]::UtcNow.AddDays(-1).AddSeconds(-$index).ToString('O') } |
            ConvertTo-Json | Set-Content -LiteralPath (Join-Path $directory 'run.json')
        $directory
    })
    Set-Content -LiteralPath (Join-Path $seeded[-1] 'keep.dmp') -Value 'dump sentinel'
    & $runner -Category unit -Project $project -NoBuild
    if ((Test-Path -LiteralPath $seeded[-2]) -or -not (Test-Path -LiteralPath $seeded[-1]) -or
        -not (Test-Path -LiteralPath $activeDirectory) -or -not (Test-Path -LiteralPath $foreignDirectory)) {
        throw 'Result retention removed active/foreign/crash evidence or failed to bound successful reports.'
    }
    Get-TestRecord $resultsRoot | Out-Null

    $coverageRoot = Join-Path $runRoot 'coverage-selection'
    $id = [Guid]::NewGuid().ToString('N')
    $successfulCoverage = Join-Path $coverageRoot $id
    New-Item -ItemType Directory -Path $successfulCoverage -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $successfulCoverage 'result.cobertura.xml') -Value '<coverage><packages><package><classes><class filename="source.cs"><lines><line number="1" hits="1"/><line number="2" hits="0"/></lines></class></classes></package></packages></coverage>'
    $policy = Join-Path $runRoot 'coverage-policy.json'
    @{ minimumCoveragePercent = 40; ratchetStepPercent = 1; nextTargetPercent = 80 } | ConvertTo-Json | Set-Content -LiteralPath $policy
    foreach ($scenario in @(@{ExitCode=0;Focused=$false;RunId=$id;Category='unit'}, @{ExitCode=7;Focused=$false;RunId=$id;Category='unit'}, @{ExitCode=0;Focused=$true;RunId=$id;Category='unit'}, @{ExitCode=0;Focused=$false;RunId='../outside';Category='unit'}, @{ExitCode=0;Focused=$false;RunId=$id;Category='pure'})) {
        $scenario.Owner = 'AudioPilot.TestRunner'
        $scenario | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $successfulCoverage 'run.json')
        $scenario | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $coverageRoot 'latest.json')
        $rejected = $false
        try { & (Join-Path $repositoryRoot 'scripts/validate-coverage.ps1') -CoverageRoot $coverageRoot -PolicyPath $policy }
        catch { $rejected = $true }
        $shouldReject = $scenario.ExitCode -ne 0 -or $scenario.Focused -or $scenario.RunId -ne $id -or $scenario.Category -ne 'unit'
        if ($rejected -ne $shouldReject) { throw 'Coverage selected a failed/focused/unsafe run or rejected the completed full run.' }
        $scenario | ConvertTo-Json | Set-Content -LiteralPath (Join-Path $successfulCoverage 'run.json')
        $rejected = $false
        try { & (Join-Path $repositoryRoot 'scripts/validate-coverage.ps1') -CoverageRoot $successfulCoverage -PolicyPath $policy }
        catch { $rejected = $true }
        if ($rejected -ne $shouldReject) { throw 'Selecting a run directory directly bypassed coverage validation.' }
    }

    # Coverage must count class-level lines once per source location, regardless of class order.
    @{ Owner = 'AudioPilot.TestRunner'; ExitCode = 0; Focused = $false; RunId = $id; Category = 'unit' } |
        ConvertTo-Json | Set-Content -LiteralPath (Join-Path $successfulCoverage 'run.json')
    $coveragePath = Join-Path $successfulCoverage 'result.cobertura.xml'
    $coverageScript = Join-Path $repositoryRoot 'scripts/validate-coverage.ps1'
    $classes = @(
        '<class filename="source.cs"><methods><method><lines><line number="2" hits="1"/></lines></method></methods><lines><line number="1" hits="0"/><line number="2" hits="0"/></lines></class>',
        '<class filename="SOURCE.cs"><lines><line number="1" hits="2"/></lines></class>',
        '<class filename="obj/Debug/temp.cs"><lines><line number="1" hits="1"/></lines></class>',
        '<class filename="view.g.i.cs"><lines><line number="1" hits="1"/></lines></class>'
    )
    foreach ($order in @('forward','reverse')) {
        if ($order -eq 'reverse') { [array]::Reverse($classes) }
        "<coverage><packages><package><classes>$($classes -join '')</classes></package></packages></coverage>" | Set-Content -LiteralPath $coveragePath
        $report = & $coverageScript -CoverageRoot $successfulCoverage -PolicyPath $policy 6>&1
        if ("$report" -notmatch '50% \(1/2;.*excluded generated lines: 2\)') { throw 'Coverage combined method, generated or duplicate lines incorrectly.' }
    }
    # 23/32 is 71.875%. Rounding it to 71.88% before comparison would pass a higher
    # minimum or trigger the next ratchet too early.
    $lines = foreach ($number in 1..32) {
        '<line number="{0}" hits="{1}"/>' -f $number, [int]($number -le 23)
    }
    ('<coverage><packages><package><classes><class filename="edge.cs"><lines>' + ($lines -join '') +
        '</lines></class></classes></package></packages></coverage>') | Set-Content -LiteralPath $coveragePath
    foreach ($gate in @(
        @{ Minimum = 71.88; Target = 80; Failure = 'Coverage baseline failed' },
        @{ Minimum = 71.875; Target = 71.88; Failure = $null },
        @{ Minimum = 70; Target = 71.875; Failure = 'Coverage ratchet threshold reached' }
    )) {
        @{ minimumCoveragePercent = $gate.Minimum; ratchetStepPercent = 1; nextTargetPercent = $gate.Target } |
            ConvertTo-Json | Set-Content -LiteralPath $policy
        $failure = $null
        try { $report = & $coverageScript -CoverageRoot $successfulCoverage -PolicyPath $policy 6>&1 }
        catch { $failure = $_.Exception.Message }
        if ($gate.Failure) {
            if (!$failure -or !$failure.StartsWith("$($gate.Failure): 71.875% (23/32)", [StringComparison]::Ordinal)) {
                throw "Unexpected coverage threshold result: $failure"
            }
        }
        elseif ($failure -or "$report" -notmatch '71\.875% \(23/32;') {
            throw "Expected coverage to meet the minimum and stay below the ratchet: $failure"
        }
    }
    foreach ($line in @('<line number="0" hits="1"/>', '<line number="1"/>', '<line number="1" hits="-1"/>')) {
        ('<coverage><packages><package><classes><class filename="file.cs"><lines>' + $line + '</lines></class></classes></package></packages></coverage>') | Set-Content -LiteralPath $coveragePath
        $rejected = $false
        try { & $coverageScript -CoverageRoot $successfulCoverage -PolicyPath $policy }
        catch { if ($_.Exception.GetBaseException().Message -notlike 'Invalid Cobertura line*') { throw }; $rejected = $true }
        if (-not $rejected) { throw 'Coverage accepted invalid line data.' }
    }

    $resultFile = Join-Path $runRoot 'exact-run.txt'
    & $runner -Category unit -Project $project -NoBuild -Coverage -ResultPathFile $resultFile
    $requestedRun = [IO.File]::ReadAllText($resultFile)
    & $runner -Category unit -Project $project -NoBuild -Coverage
    if ($requestedRun -eq (Get-TestRunDirectory 'artifacts/testresults/coverage/unit') -or
        -not (Test-Path -LiteralPath (Join-Path $requestedRun 'AudioPilot.Tests-unit.trx'))) {
        throw 'The exact invocation result was lost when another run updated latest.json.'
    }

    foreach ($mode in @('missing', 'skipped', 'failed-counter', 'failed-outcome', 'aborted', 'incomplete', 'not-runnable', 'duplicate', 'truncated', 'nested', 'foreign-counters', 'double-counters', 'unaccounted', 'excess-skips')) {
        $env:AUDIOPILOT_SCRIPT_TEST_TRX = $mode
        $rejected = $false
        try { & $runner -Category unit -Project $project -NoBuild }
        catch { if ($_.Exception.Message -notlike '*TRX report*') { throw }; $rejected = $true }
        $run = Get-Content -LiteralPath 'artifacts/testresults/unit/latest.json' -Raw | ConvertFrom-Json
        if (-not $rejected -or $run.ExitCode -eq 0) { throw "The test runner accepted '$mode' test evidence." }
    }
    foreach ($mode in @('skipped', 'not-runnable')) {
        $env:AUDIOPILOT_SCRIPT_TEST_TRX = $mode
        & $runner -Category integration -Project $project -NoBuild
        if ($LASTEXITCODE -ne 0) { throw 'Optional integration no longer accepts skipped hardware evidence.' }
    }
    Remove-Item Env:AUDIOPILOT_SCRIPT_TEST_TRX

    & $runner -Category unit -Project $project -NoBuild -DotnetTestArgs @('--show-slowest-tests=3')
    $record = Get-TestRecord 'artifacts/testresults/unit' | ConvertFrom-Json
    if (@($record.Arguments -ceq '--show-slowest-tests').Count -ne 1 -or
        $record.Arguments[[Array]::IndexOf($record.Arguments, '--show-slowest-tests') + 1] -cne '3') {
        throw 'The slow test summary was duplicated or overridden.'
    }
    foreach ($option in @('--list-tests', '--ignore-exit-code', '--no-restore', '--results-directory', '--', '--timeout=', '--show-slowest-tests=')) {
        $rejected = $false
        try { & $runner -Category unit -Project $project -DotnetTestArgs @($option) }
        catch { $rejected = $_.Exception.Message -like '*DotnetTestArgs option*' -or $_.Exception.Message -like '*Missing value*' }
        if (-not $rejected) { throw "Unsafe test option was accepted: $option" }
    }

    foreach ($filter in @('--filter-class', '--filter-not-class', '--filter', '--filter-query', '--filter-class=Example')) {
        $rejected = $false
        try { & $runner -Category unit -Project $project -DotnetTestArgs @($filter, 'Example') }
        catch {
            if ($_.Exception.Message -notlike '*extra filter arguments are not supported*') { throw }
            $rejected = $true
        }
        if (-not $rejected) { throw "Unsafe extra filter was accepted: $filter" }
    }

    $env:AUDIOPILOT_SCRIPT_TEST_MIXED_STREAMS = '1'
    $mixedOutput = & $runner -Category full -Project $project -NoBuild 2>&1 | Out-String
    if ($LASTEXITCODE -ne 0 -or $mixedOutput -notmatch 'script warning sentinel' -or
        $mixedOutput -notmatch 'native stderr sentinel' -or $mixedOutput -match 'Cannot process the XML|#< CLIXML') {
        throw "Child stream output was not preserved as text: $mixedOutput"
    }
    Remove-Item Env:AUDIOPILOT_SCRIPT_TEST_MIXED_STREAMS

    $failureRoot = Join-Path $runRoot 'failure'
    New-Item -ItemType Directory -Path $failureRoot | Out-Null
    Set-Location $failureRoot
    $env:AUDIOPILOT_SCRIPT_TEST_FAIL_CATEGORY = 'integration'
    & $runner -Category full -Project $project -Coverage
    if ($LASTEXITCODE -ne 7 -or (Test-Path 'artifacts/testresults/coverage/stress')) { throw 'Child failure did not stop subsequent categories.' }
    Write-Host 'Test runner checks passed: interaction opt-ins, environment isolation, argument preservation, category retention, logging, diagnostic retention, filter rejection, mixed-stream output, and child failure propagation.'
}
finally {
    Pop-Location
    foreach ($name in $savedEnvironment.Keys) {
        [Environment]::SetEnvironmentVariable($name, $savedEnvironment[$name])
    }
}
& (Join-Path $PSScriptRoot 'Remove-TestFixture.ps1') -Path $runRoot
exit 0
