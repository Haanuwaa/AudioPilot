# CI and release must select the same native boundary tests and prove each class ran.
param([switch]$ReleaseGate)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
$project = Join-Path $root 'AudioPilot.Tests/AudioPilot.Tests.csproj'
$runId = [guid]::NewGuid().ToString('N')
$key = "x86-$runId"
$scope = if ($ReleaseGate) { 'unit' } else { 'x86' }
$results = Join-Path $root "artifacts/testresults/$scope/$runId"
$publish = Join-Path $root "AudioPilot.Tests/bin/isolated/$key/publish"
. (Join-Path $PSScriptRoot 'lib/IsolatedBuild.ps1')
Assert-AudioPilotBuildPath $results
$scratch = Get-AudioPilotBuildScratch -Projects $project -BuildKey $key
$report = 'AudioPilot.Tests-x86.trx'
$classes = @(
    'NativeInteropLayoutTests', 'DiagnosticSessionTests', 'CoreAudioNativeInteropTests',
    'KeyboardHotkeyMessageHostTests', 'NativeHotkeyCallbackContainmentTests', 'OverlayInlineBuilderTests',
    'NativeWifiScannerTests', 'AudioDeviceHelperTests', 'NativeAppDialogFallbackTests',
    'GamepadChordTests', 'MidiHotkeyTests', 'ScopedWinRtProjectionTests',
    'ProcessEnumerationHelperTests', 'SystemPowerNotificationsTests'
)
$query = '/*/*/(' + ($classes -join ')|(') + ')/*/[(Category!=Integration)&(Category!=Stress)&(Category!=VisualWpf)&(Category!=HardwareSoak)]'

# Also isolate direct invocations from a developer's subsequent test runs.
$previous = @{}
foreach ($name in 'DOTNET_CLI_TELEMETRY_OPTOUT', 'TESTINGPLATFORM_TELEMETRY_OPTOUT',
    'AUDIOPILOT_DISABLE_CONSOLE_LOGGING', 'AUDIOPILOT_TEST_ARCHITECTURE', 'AUDIOPILOT_TEST_SHOW_WINDOWS') {
    $previous[$name] = [Environment]::GetEnvironmentVariable($name)
}
try {
    Remove-Item -LiteralPath Env:AUDIOPILOT_TEST_SHOW_WINDOWS -ErrorAction SilentlyContinue
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    $env:TESTINGPLATFORM_TELEMETRY_OPTOUT = '1'
    $env:AUDIOPILOT_DISABLE_CONSOLE_LOGGING = '1'
    $env:AUDIOPILOT_TEST_ARCHITECTURE = 'X86'
    & dotnet publish $project -c Release -r win-x86 --self-contained true `
        "-p:BuildIsolationKey=$key" "-p:NuGetLockFilePath=obj/isolated/$key/packages.lock.json" -o $publish --nologo
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
    & (Join-Path $publish 'AudioPilot.Tests.exe') --minimum-expected-tests $classes.Count --zero-tests-policy strict `
        --progress off --results-directory $results --report-xunit-trx --report-xunit-trx-filename $report --filter-query $query
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
finally {
    foreach ($name in $previous.Keys) {
        if ($null -eq $previous[$name]) { Remove-Item -LiteralPath "Env:$name" -ErrorAction SilentlyContinue }
        else { [Environment]::SetEnvironmentVariable($name, $previous[$name]) }
    }
    Remove-AudioPilotBuildScratch -Paths $scratch
}

[xml]$run = Get-Content -LiteralPath (Join-Path $results $report) -Raw
$passed = @($run.TestRun.Results.UnitTestResult | Where-Object outcome -ceq 'Passed' | ForEach-Object { $_.testName.Split('(')[0] })
foreach ($class in $classes) {
    if (-not ($passed -clike "*.$class.*")) { throw "No passing x86 tests for $class." }
}
if (-not ($passed -clike '*.NativeInteropLayoutTests.TestProcess_UsesRequestedArchitecture')) {
    throw 'Missing x86 process architecture evidence.'
}
Write-Host "Verified $($passed.Count) x86 tests across all $($classes.Count) interop classes."
