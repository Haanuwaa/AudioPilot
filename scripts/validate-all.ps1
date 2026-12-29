param(
    [string]$SolutionPath = "AudioPilot.sln",
    [string]$FormatSolutionPath = "AudioPilot.Format.slnf",
    [switch]$IncludeIntegration,
    [switch]$IncludeStress,
    [switch]$IncludeWeb,
    [switch]$Coverage,
    [switch]$Quick,
    [switch]$NoRestore,
    [ValidatePattern('^[A-Za-z_][A-Za-z0-9_]*$')]
    [string]$TestClass
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

function Invoke-Step {
    param(
        [string]$Label,
        [string]$ScriptPath,
        [string[]]$ScriptArgs = @()
    )

    Write-Host "==> $Label"
    & pwsh -NoProfile -ExecutionPolicy Bypass -File $ScriptPath @ScriptArgs
    if ($LASTEXITCODE -ne 0) {
        exit $LASTEXITCODE
    }
}

if (($Quick -and ($IncludeIntegration -or $IncludeStress -or $Coverage)) -or ($TestClass -and -not $Quick)) {
    throw 'Quick validation supports pure tests and scoped formatting. Use complete validation for integration, stress, or coverage; -TestClass requires -Quick.'
}
if ($IncludeWeb) {
    Invoke-Step -Label 'Validate the website, browser extension and Stream Deck plugin' -ScriptPath 'scripts/validate-web.ps1'
}
$buildArgs = @('-SolutionPath', $SolutionPath)
if ($NoRestore) { $buildArgs += '-NoRestore' }
Invoke-Step -Label "Build solution" -ScriptPath "scripts/build.ps1" -ScriptArgs $buildArgs

if ($Quick) {
    $testArgs = @('-Category', 'pure', '-NoBuild', '-NoRestore')
    if ($TestClass) { $testArgs += @('-TestClass', $TestClass) }
    Invoke-Step -Label 'Run pure tests (development check)' -ScriptPath 'scripts/run-tests.ps1' -ScriptArgs $testArgs
    Invoke-Step -Label 'Validate changed formatting' -ScriptPath 'scripts/validate-format.ps1' -ScriptArgs @('-Action', 'check', '-SolutionPath', $FormatSolutionPath, '-Configuration', 'Release', '-ChangedOnly', '-NoRestore')
    Invoke-Step -Label 'Validate line endings' -ScriptPath 'scripts/validate-line-endings.ps1'
    Invoke-Step -Label 'Validate documentation links' -ScriptPath 'scripts/validate-doc-links.ps1'
    Write-Host 'Quick development checks passed. Complete validation remains required before release.'
    exit 0
}

$benchmarkProject = 'AudioPilot.Benchmarks/AudioPilot.Benchmarks.csproj'
Write-Host '==> Build benchmark project'
if (-not $NoRestore) {
    & dotnet restore $benchmarkProject --locked-mode --nologo
    if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }
}
& dotnet build $benchmarkProject -c Release --no-restore --nologo
if ($LASTEXITCODE -ne 0) { exit $LASTEXITCODE }

$testCategories = @('unit')
if ($IncludeIntegration) { $testCategories += 'integration' }
if ($IncludeStress) { $testCategories += 'stress' }
foreach ($category in $testCategories) {
    $testArgs = @('-Category', $category, '-NoBuild', '-NoRestore')
    if ($Coverage) { $testArgs += '-Coverage' }
    if ($Coverage -and $category -eq 'unit') {
        $resultPathFile = [IO.Path]::GetTempFileName()
        try {
            Invoke-Step -Label "Run tests ($category)" -ScriptPath 'scripts/run-tests.ps1' -ScriptArgs ($testArgs + @('-ResultPathFile', $resultPathFile))
            $coverageRun = [IO.File]::ReadAllText($resultPathFile)
            if ([string]::IsNullOrWhiteSpace($coverageRun)) { throw 'The unit coverage run did not return its results directory.' }
            Invoke-Step -Label 'Enforce unit coverage baseline' -ScriptPath 'scripts/validate-coverage.ps1' -ScriptArgs @('-CoverageRoot', $coverageRun)
        }
        finally { Remove-Item -LiteralPath $resultPathFile -Force }
    }
    else {
        Invoke-Step -Label "Run tests ($category)" -ScriptPath 'scripts/run-tests.ps1' -ScriptArgs $testArgs
    }
}

Invoke-Step -Label 'Validate script behavior' -ScriptPath 'scripts/tests/test-runner.ps1'
Invoke-Step -Label 'Validate local validation scripts' -ScriptPath 'scripts/tests/test-validation.ps1'
Invoke-Step -Label 'Validate performance trend reporting' -ScriptPath 'scripts/tests/test-performance-trends.ps1'
Invoke-Step -Label 'Validate dependency reporting' -ScriptPath 'scripts/tests/test-dependency-scan.ps1'
Invoke-Step -Label 'Validate CI test aggregation' -ScriptPath 'scripts/tests/test-ci-test-gate.ps1'
Invoke-Step -Label 'Validate benchmark cleanup' -ScriptPath 'scripts/tests/test-benchmark-cleanup.ps1'
Invoke-Step -Label 'Validate Go scan error handling' -ScriptPath 'scripts/tests/test-go-dependency-scan.ps1'
Invoke-Step -Label 'Validate MSI inspection helpers' -ScriptPath 'scripts/tests/test-msi-helpers.ps1'
Invoke-Step -Label 'Validate release metadata' -ScriptPath 'scripts/tests/test-release-metadata.ps1'
Invoke-Step -Label 'Validate portable payload manifest' -ScriptPath 'scripts/tests/test-portable-payload-manifest.ps1'
Invoke-Step -Label 'Validate stable release synchronization' -ScriptPath 'scripts/tests/test-stable-release.ps1'
Invoke-Step -Label 'Validate interrupted feed publication' -ScriptPath 'scripts/tests/test-feed-publication.ps1'
Invoke-Step -Label 'Validate stable publication resume' -ScriptPath 'scripts/tests/test-stable-publication-resume.ps1'
Invoke-Step -Label 'Validate update feed cleanup planning' -ScriptPath 'scripts/tests/test-update-feed-cleanup.ps1'
Invoke-Step -Label 'Validate update staging health reporting' -ScriptPath 'scripts/tests/test-update-staging-health.ps1'
Invoke-Step -Label 'Validate application and installer translations' -ScriptPath 'scripts/validate-translations.ps1'
Invoke-Step -Label 'Validate translation fixtures' -ScriptPath 'scripts/tests/test-translations.ps1'
Invoke-Step -Label 'Validate offline Microsoft Store preparation' -ScriptPath 'scripts/tests/test-store-draft.ps1'
Invoke-Step -Label 'Validate offline signing safeguards' -ScriptPath 'scripts/tests/test-artifact-signing.ps1'
Invoke-Step -Label 'Validate winget metadata handling' -ScriptPath 'scripts/tests/test-winget-manifests.ps1'
Invoke-Step -Label "Audit static test-hook isolation" -ScriptPath "scripts/validate-test-isolation.ps1" -ScriptArgs @("-Strict")
Invoke-Step -Label "Validate line endings" -ScriptPath "scripts/validate-line-endings.ps1"
Invoke-Step -Label "Validate full solution formatting" -ScriptPath "scripts/validate-format.ps1" -ScriptArgs @("-Action", "check", "-SolutionPath", $FormatSolutionPath, "-Configuration", "Release", "-NoRestore")
Invoke-Step -Label "Validate generated CLI docs blocks" -ScriptPath "scripts/update-cli-docs.ps1" -ScriptArgs @("-Check", "-NoBuild")
Invoke-Step -Label "Validate documentation links" -ScriptPath "scripts/validate-doc-links.ps1"
Invoke-Step -Label "Validate release gate policy" -ScriptPath "scripts/validate-release-gate-policy.ps1"
Invoke-Step -Label 'Validate workflow syntax and expressions' -ScriptPath 'scripts/validate-workflows.ps1'
