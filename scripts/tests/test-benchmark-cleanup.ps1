Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repo = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
# BenchmarkDotNet skips dot-prefixed directories when looking for projects.
$root = Join-Path $repo "artifacts/testresults/.benchmark-cleanup/$([guid]::NewGuid().ToString('N'))"
foreach ($case in @('success','restore-failure','build-failure','verify-failure','run-failure','linked-content','shared-cli','shared-cli-dry','shared-cli-build-failure')) {
    $fixture = Join-Path $root $case
    New-Item -ItemType Directory -Path (Join-Path $fixture 'scripts'), (Join-Path $fixture 'AudioPilot.Benchmarks'),
        (Join-Path $fixture 'AudioPilot'), (Join-Path $fixture 'AudioPilot.Updater/Protocol') -Force | Out-Null
    New-Item -ItemType Directory -Path (Join-Path $fixture 'scripts/lib') | Out-Null
    foreach ($script in 'benchmark.ps1','lib/IsolatedBuild.ps1') {
        Copy-Item -LiteralPath (Join-Path $repo "scripts/$script") -Destination (Join-Path $fixture "scripts/$script")
    }
    Set-Content -LiteralPath (Join-Path $fixture 'AudioPilot.Benchmarks/AudioPilot.Benchmarks.csproj') -Value '<Project><ItemGroup><ProjectReference Include="../AudioPilot/AudioPilot.csproj"/></ItemGroup></Project>'
    Set-Content -LiteralPath (Join-Path $fixture 'AudioPilot/AudioPilot.csproj') -Value '<Project><ItemGroup><ProjectReference Include="../AudioPilot.Updater/Protocol/AudioPilot.UpdateProtocol.csproj"/></ItemGroup></Project>'
    Set-Content -LiteralPath (Join-Path $fixture 'AudioPilot.Updater/Protocol/AudioPilot.UpdateProtocol.csproj') -Value '<Project/>'
    $sharedCli = $case -like 'shared-cli*'
    if ($sharedCli) {
        New-Item -ItemType Directory -Path (Join-Path $fixture 'AudioPilot.CliHost') | Out-Null
        Set-Content -LiteralPath (Join-Path $fixture 'AudioPilot.CliHost/AudioPilot.CliHost.csproj') -Value '<Project><ItemGroup><ProjectReference Include="../AudioPilot/AudioPilot.csproj"/></ItemGroup></Project>'
    }
    $owned = [Collections.Generic.List[string]]::new()
    $buildKeys = [Collections.Generic.List[string]]::new()
    $buildOrder = [Collections.Generic.List[string]]::new()
    $verification = [Collections.Generic.List[string]]::new()
    $observedSuites = [Collections.Generic.List[string]]::new()
    $unrelated = Join-Path $fixture 'unrelated'
    New-Item -ItemType Directory -Path $unrelated -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $unrelated 'keep') -Value 'untouched'
    $originalTelemetry = $env:DOTNET_CLI_TELEMETRY_OPTOUT
    function dotnet {
        if ($env:DOTNET_CLI_TELEMETRY_OPTOUT -cne '1') { throw 'SDK telemetry was not isolated.' }
        if ($args[0] -in @('restore', 'build')) {
            $projectName = [IO.Path]::GetFileNameWithoutExtension($args[1])
            $key = @($args | Where-Object {$_ -clike '-p:BuildIsolationKey=*'})[0].Substring('-p:BuildIsolationKey='.Length)
            $buildKeys.Add($key)
            $buildOrder.Add("$($args[0]) $projectName")
        }
        if ($args[0] -ceq 'restore') {
            foreach ($project in @($projectName,'AudioPilot','AudioPilot.Updater/Protocol')) {
                foreach ($kind in @('bin','obj')) {
                    $directory = Join-Path $fixture "$project/$kind/isolated/$key"
                    if ($owned.Contains($directory)) { continue }
                    New-Item -ItemType Directory -Path $directory -Force | Out-Null
                    Set-Content -LiteralPath (Join-Path $directory 'scratch') -Value 'owned'
                    $owned.Add($directory)
                    $other = Join-Path $fixture "$project/$kind/isolated/another-run"
                    New-Item -ItemType Directory -Path $other -Force | Out-Null
                    Set-Content -LiteralPath (Join-Path $other 'keep') -Value 'untouched'
                }
            }
            if ($case -ceq 'linked-content') { New-Item -ItemType Junction -Path (Join-Path $owned[0] 'linked') -Target $unrelated | Out-Null }
        }
        if ($args[0] -ceq 'build' -and $projectName -ceq 'AudioPilot.CliHost' -and $sharedCli) {
            $cliBin = Join-Path $fixture "AudioPilot.CliHost/bin/isolated/$key/Release/net11.0-windows10.0.19041.0"
            New-Item -ItemType Directory -Path $cliBin | Out-Null
            Set-Content -LiteralPath (Join-Path $cliBin 'AudioPilot.Cli.exe') -Value 'fixture'
        }
        if ($args[1] -in @('comparisons', 'app', 'smoke')) {
            $observedSuites.Add($args[1])
            if (($args -contains 'Dry') -ne ($case -eq 'shared-cli-dry')) { throw 'Unexpected benchmark job.' }
            $timeout = [array]::IndexOf($args, '--buildTimeout')
            if ($timeout -lt 0 -or $args[$timeout + 1] -cne '240') {
                throw 'Missing generated benchmark build timeout.'
            }
        }
        if ($args[1] -ceq 'startup') {
            $cliExe = Join-Path $fixture "AudioPilot.CliHost/bin/isolated/$($buildKeys[0])/Release/net11.0-windows10.0.19041.0/AudioPilot.Cli.exe"
            if ([IO.Path]::GetFullPath($args[2]) -cne [IO.Path]::GetFullPath($cliExe) -or -not (Test-Path -LiteralPath $args[2])) {
                throw 'Startup used a CLI outside the shared build.'
            }
        }
        if ($args[1] -in @('verify', 'verify-app')) { $verification.Add($args[1]) }
        if ($args[1] -ceq 'verify') { Set-Content -LiteralPath (Join-Path $args[2] 'report.json') -Value 'evidence' }
        if ($args[1] -in @('comparisons', 'app', 'smoke') -and (Get-Location).Path -ne (Join-Path $fixture 'AudioPilot.Benchmarks')) {
            throw 'BenchmarkDotNet did not run from the benchmark solution directory.'
        }
        $simulatedExitCode = if (($case -ceq 'restore-failure' -and $args[0] -ceq 'restore') -or
            ($case -in @('build-failure','shared-cli-build-failure') -and $args[0] -ceq 'build' -and $projectName -ceq 'AudioPilot.Benchmarks') -or
            ($case -ceq 'verify-failure' -and $args[1] -ceq 'verify') -or
            ($case -ceq 'run-failure' -and $args[1] -ceq 'transport')) { 7 } else { 0 }
        # Only the benchmark script invoking this stub should observe a simulated failure.
        Set-Variable -Name LASTEXITCODE -Scope 1 -Value $simulatedExitCode
    }
    $failed = $false
    try {
        if ($sharedCli) { & (Join-Path $fixture 'scripts/benchmark.ps1') -Mode All -BuildCliFixture -Dry:($case -eq 'shared-cli-dry') }
        else { & (Join-Path $fixture 'scripts/benchmark.ps1') -Mode Transport -TransportIterations 20 -TransportWarmupIterations 0 }
    }
    catch {
        if ($_.Exception.Message -notlike '*failed*') { throw }
        $failed = $true
    }
    if ($env:DOTNET_CLI_TELEMETRY_OPTOUT -cne $originalTelemetry) { throw "Benchmark leaked the telemetry setting: $case" }
    if ($failed -ne ($case -like '*-failure')) { throw "Unexpected benchmark outcome: $case" }
    $expectedSuites = if ($case -eq 'shared-cli-dry') { 'smoke' } else { 'comparisons|app' }
    if ($sharedCli -and -not $failed -and (
        ($observedSuites -join '|') -cne $expectedSuites -or
        ($buildOrder -join '|') -cne 'restore AudioPilot.CliHost|build AudioPilot.CliHost|restore AudioPilot.Benchmarks|build AudioPilot.Benchmarks' -or
        @($buildKeys | Sort-Object -Unique).Count -ne 1 -or ($verification -join '|') -cne 'verify|verify-app')) {
        throw 'The shared build did not verify both IPC/settings and app fixtures.'
    }
    $remaining = @($owned | Where-Object { Test-Path -LiteralPath $_ })
    if ($remaining.Count -ne $(if ($case -ceq 'linked-content') { 1 } else { 0 })) { throw "Benchmark scratch was not reclaimed correctly: $case" }
    if ((Get-Content -LiteralPath (Join-Path $unrelated 'keep')) -cne 'untouched' -or
        @(Get-ChildItem -LiteralPath $fixture -Recurse -File -Filter keep).Count -lt 7) { throw 'Benchmark cleanup touched unrelated data.' }
    if ($case -in @('success','run-failure','linked-content','shared-cli','shared-cli-dry') -and
        @(Get-ChildItem -LiteralPath (Join-Path $fixture 'artifacts/benchmarks') -Recurse -File -Filter report.json).Count -ne 1) { throw 'Benchmark cleanup lost its report.' }
    if ($case -ceq 'linked-content') { Remove-Item -LiteralPath (Join-Path $owned[0] 'linked') -Force }
}
foreach ($case in 'build-BrowserHost.ps1', 'benchmark-readytorun.ps1') {
    $fixture = Join-Path $root $case
    New-Item -ItemType Directory -Path (Join-Path $fixture 'scripts/lib') -Force | Out-Null
    foreach ($file in $case,'lib/IsolatedBuild.ps1') {
        Copy-Item -LiteralPath (Join-Path $repo "scripts/$file") -Destination (Join-Path $fixture "scripts/$file")
    }
    Set-Content -LiteralPath (Join-Path $fixture 'Version.props') -Value '<Project><PropertyGroup><AudioPilotVersion>1.0.0</AudioPilotVersion></PropertyGroup></Project>'
    foreach ($project in 'AudioPilot.BrowserHost','AudioPilot','AudioPilot.CliHost') {
        New-Item -ItemType Directory -Path (Join-Path $fixture $project) | Out-Null
        Set-Content -LiteralPath (Join-Path $fixture "$project/$project.csproj") -Value '<Project/>'
    }
    $owned = [Collections.Generic.List[string]]::new()
    function dotnet {
        $key = @($args | Where-Object { $_ -clike '-p:BuildIsolationKey=*' })[0].Split('=')[1]
        $projectFile = (Resolve-Path -LiteralPath $args[1]).Path
        if (-not $projectFile.StartsWith($fixture + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
            throw "Expected an isolated project: $projectFile"
        }
        $directory = Split-Path -Parent $projectFile
        foreach ($kind in 'bin','obj') {
            $path = Join-Path $directory "$kind/isolated/$key"
            New-Item -ItemType Directory -Path $path -Force | Out-Null
            $owned.Add($path)
        }
        # A project becoming unreadable after restore starts must not mask the original failure.
        Set-Content -LiteralPath $projectFile -Value '<not-valid-xml'
        Set-Variable -Name LASTEXITCODE -Scope 1 -Value 7
    }
    $savedDotnet = $env:DOTNET_ReadyToRun
    $savedComPlus = $env:COMPlus_ReadyToRun
    Push-Location -LiteralPath $fixture
    try {
        $env:DOTNET_ReadyToRun = $null
        $env:COMPlus_ReadyToRun = $null
        try {
            & (Join-Path $fixture "scripts/$case")
            throw "Unexpected success: $case"
        }
        catch {
            if ($_.Exception.Message -notmatch '^(Browser companion publish failed|dotnet restore failed)') { throw }
        }
        if ($owned.Count -ne 2 -or @($owned | Where-Object { Test-Path -LiteralPath $_ }).Count) {
            throw "Build failure left scratch directories: $case"
        }
    }
    finally {
        Pop-Location
        $env:DOTNET_ReadyToRun = $savedDotnet
        $env:COMPlus_ReadyToRun = $savedComPlus
    }
}
foreach ($name in 'DOTNET_ReadyToRun', 'COMPlus_ReadyToRun') {
    $saved = [Environment]::GetEnvironmentVariable($name)
    try {
        [Environment]::SetEnvironmentVariable($name, '0')
        try {
            & (Join-Path $repo 'scripts/benchmark-readytorun.ps1') -Project 'missing-project.csproj'
            throw "ReadyToRun comparison accepted $name=0."
        }
        catch { if ($_.Exception.Message -notlike 'Clear DOTNET_ReadyToRun*') { throw } }
    }
    finally { [Environment]::SetEnvironmentVariable($name, $saved) }
}
& (Join-Path $PSScriptRoot 'Remove-TestFixture.ps1') -Path $root
Write-Host 'Benchmark cleanup checks passed: complete reference graph, failures, reports, unrelated runs, and directory links.'
