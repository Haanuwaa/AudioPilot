[CmdletBinding()]
param(
    [ValidateSet('Codec', 'Startup', 'Transport', 'Settings', 'Both', 'All', 'Mixer', 'Export', 'Dsp', 'Input', 'Routines', 'App')][string]$Mode = 'Both',
    [string]$CliPath = 'AudioPilot.CliHost/bin/Release/net11.0-windows10.0.19041.0/AudioPilot.Cli.exe',
    [ValidateRange(3, 200)][int]$StartupIterations = 30,
    [ValidateRange(0, 20)][int]$StartupWarmupIterations = 3,
    [ValidateRange(20, 100000)][int]$TransportIterations = 500,
    [ValidateRange(0, 1000)][int]$TransportWarmupIterations = 20,
    [switch]$Dry,
    [switch]$Short,
    [string]$ResultPathFile,
    [switch]$BuildCliFixture
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
if (-not $IsWindows) { throw 'AudioPilot benchmarks require Windows.' }
if ($Dry -and $Short) { throw 'Choose Dry or Short, not both.' }
$usesCli = $Mode -in @('Startup', 'Both', 'All')
if ($BuildCliFixture -and (-not $usesCli -or $PSBoundParameters.ContainsKey('CliPath'))) {
    throw 'Use -BuildCliFixture with Startup, Both, or All and omit -CliPath.'
}
$repoRoot = (Resolve-Path (Join-Path $PSScriptRoot '..')).Path
if ($usesCli -and -not $BuildCliFixture) {
    $CliPath = (Resolve-Path -LiteralPath ([IO.Path]::GetFullPath($CliPath, $repoRoot))).Path
}
$benchmarkRoot = Join-Path $repoRoot 'AudioPilot.Benchmarks'
$project = Join-Path $benchmarkRoot 'AudioPilot.Benchmarks.csproj'
$buildProjects = if ($BuildCliFixture) { @((Join-Path $repoRoot 'AudioPilot.CliHost/AudioPilot.CliHost.csproj'), $project) } else { @($project) }
$runId = [Guid]::NewGuid().ToString('N')
$output = Join-Path $repoRoot "artifacts/benchmarks/run-$runId"
$buildKey = "Benchmark-$runId"
$isolatedOutput = "bin/isolated/$buildKey/Release/net11.0-windows10.0.19041.0"
. (Join-Path $PSScriptRoot 'lib/IsolatedBuild.ps1')
Assert-AudioPilotBuildPath $output
$scratch = Get-AudioPilotBuildScratch -Projects $buildProjects -BuildKey $buildKey
New-Item -ItemType Directory -Path $output | Out-Null
$previousCliTelemetry = $env:DOTNET_CLI_TELEMETRY_OPTOUT
try {
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = '1'
    foreach ($buildProject in $buildProjects) {
        $projectName = [IO.Path]::GetFileNameWithoutExtension($buildProject)
        & dotnet restore $buildProject "-p:BuildIsolationKey=$buildKey" --locked-mode --nologo
        if ($LASTEXITCODE -ne 0) { throw "$projectName restore failed." }
        & dotnet build $buildProject -c Release "-p:BuildIsolationKey=$buildKey" --no-restore --nologo
        if ($LASTEXITCODE -ne 0) { throw "$projectName build failed." }
    }

    if ($BuildCliFixture) {
        $CliPath = (Resolve-Path -LiteralPath (Join-Path $repoRoot "AudioPilot.CliHost/$isolatedOutput/AudioPilot.Cli.exe")).Path
    }
    $executable = Join-Path $benchmarkRoot "$isolatedOutput/AudioPilot.Benchmarks.dll"
    if ($Mode -notin @('Mixer', 'Export', 'Dsp', 'Input', 'Routines', 'App')) {
        & dotnet $executable verify $output
        if ($LASTEXITCODE -ne 0) { throw 'AudioPilot benchmark fixture verification failed.' }
    }
    if ($Mode -in @('All', 'Mixer', 'Export', 'Dsp', 'Input', 'Routines', 'App')) {
        & dotnet $executable verify-app
        if ($LASTEXITCODE -ne 0) { throw 'AudioPilot application benchmark fixture verification failed.' }
    }
    if ($Mode -in @('Codec', 'Settings', 'Both', 'All', 'Mixer', 'Export', 'Dsp', 'Input', 'Routines', 'App')) {
        # Dry smoke checks can share one generated build. Keep normal measurement groups and paths stable.
        $suites = switch ($Mode) {
            'All' { if ($Dry) { 'smoke' } else { 'comparisons'; 'app' } }
            'Both' { 'codec' }
            default { $Mode.ToLowerInvariant() }
        }
        $previousReportDirectory = $env:AUDIOPILOT_BENCHMARK_REPORT_DIR
        # Resolve projects within the benchmark solution so ignored worktrees and old fixtures cannot shadow the project.
        Push-Location -LiteralPath $benchmarkRoot
        try {
            $env:AUDIOPILOT_BENCHMARK_REPORT_DIR = Join-Path $output 'resources'
            foreach ($name in $suites) {
                # Cold generated builds can exceed BenchmarkDotNet's two-minute default on hosted Windows runners.
                $arguments = @($executable, $name, '--artifacts', (Join-Path $output $name), '--filter', '*', '--buildTimeout', '240')
                if ($Dry) { $arguments += @('--job', 'Dry') }
                elseif ($Short) { $arguments += @('--job', 'Short') }
                & dotnet @arguments
                if ($LASTEXITCODE -ne 0) { throw "AudioPilot $name benchmark failed." }
            }
        }
        finally {
            Pop-Location
            $env:AUDIOPILOT_BENCHMARK_REPORT_DIR = $previousReportDirectory
        }
    }
    if ($usesCli) {
        & dotnet $executable startup $CliPath $output $StartupIterations $StartupWarmupIterations
        if ($LASTEXITCODE -ne 0) { throw 'IPC startup benchmark failed.' }
    }
    if ($Mode -in @('Transport', 'All')) {
        & dotnet $executable transport $output $TransportIterations $TransportWarmupIterations
        if ($LASTEXITCODE -ne 0) { throw 'Warmed IPC benchmark failed.' }
    }
}
finally {
    $env:DOTNET_CLI_TELEMETRY_OPTOUT = $previousCliTelemetry
    Remove-AudioPilotBuildScratch -Paths $scratch
}
if ($ResultPathFile) { Set-Content -LiteralPath $ResultPathFile -Value $output -Encoding utf8 }
Write-Host "AudioPilot benchmark reports: $output"
