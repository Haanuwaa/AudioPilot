Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repositoryRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
$testRoot = Join-Path $repositoryRoot "artifacts/testresults/validation-scripts/$([Guid]::NewGuid().ToString('N'))"
$toolsRoot = Join-Path $testRoot 'tools'
$scriptsRoot = Join-Path $testRoot 'scripts'
New-Item -ItemType Directory -Path $toolsRoot, (Join-Path $scriptsRoot 'tests') -Force | Out-Null

# Exercise preparation only. Signing keys and unrelated authority files must stay on the host.
$fixture = Join-Path $testRoot 'ui-sandbox'
$authority = Join-Path $fixture 'authority'
$payload = Join-Path $fixture 'payload'
New-Item -ItemType Directory -Path $payload, (Join-Path $authority 'metadata'), (Join-Path $authority 'keys') -Force | Out-Null
foreach ($file in 'coreclr.dll', 'AudioPilot.TufBridge.exe') {
    Set-Content -LiteralPath (Join-Path $payload $file) -Value fixture
}
$publicFiles = @('bootstrap.root.json', 'metadata/timestamp.json', 'metadata/1.root.json', 'metadata/2.snapshot.json', 'metadata/2.targets.json')
foreach ($file in $publicFiles + @('keys/private.key', 'metadata/private.json', 'metadata/2.targets.json.bak')) {
    Set-Content -LiteralPath (Join-Path $authority $file) -Value fixture
}
$package = Join-Path $fixture 'package'
Set-Content -LiteralPath $package -Value fixture
$prepareUi = Join-Path $repositoryRoot 'scripts/prepare-update-ui-sandbox.ps1'
$inputs = @{
    BaselineZip = $package; CandidateZip = $package; BaselineMsi = $package; CandidateMsi = $package
    HelperDirectory = $payload; UiDirectory = $payload; StableFeedDirectory = $authority
}
$prepared = Join-Path $fixture 'prepared'
& $prepareUi @inputs -OutputRoot $prepared
$guestFeed = Join-Path $prepared 'input/feed'
$copied = @(Get-ChildItem -LiteralPath $guestFeed -Recurse -Force -File | ForEach-Object {
    [IO.Path]::GetRelativePath($guestFeed, $_.FullName).Replace('\', '/')
})
if (Compare-Object $publicFiles $copied -CaseSensitive) { throw 'Sandbox feed must include only public metadata.' }

$releasePolicy = Join-Path $repositoryRoot 'scripts/validate-release-gate-policy.ps1'
$releaseWorkflow = Get-Content -LiteralPath (Join-Path $repositoryRoot '.github/workflows/release-artifacts.yml') -Raw
& $releasePolicy
foreach ($mutation in @(
    @{ Pattern = '(?ms)(^  test-msi-installers:\r?\n).*?(^    needs:)'; Replacement = '$1$2'; Error = 'Installer verification must run even when validation skips fetching a signed draft' },
    @{ Pattern = "needs\.verify-signed-release\.result == 'success'"; Replacement = 'true'; Error = 'Installer verification must require success from verify-signed-release' },
    @{ Pattern = '(?m)^on:\r?\n'; Replacement = "on:`n  push:`n    tags: ['v*']`n"; Error = 'tag pushes must not start a duplicate release run' },
    @{ Pattern = '(?ms)(^  publish-and-package:.*?)(^      - publish-profiles\r?\n)'; Replacement = '$1'; Error = 'Release publication must depend on publish-profiles' },
    @{ Pattern = 'PUBLISH_PROFILE: SelfContained-win-'; Replacement = 'PUBLISH_PROFILE: Other-win-'; Error = 'publish the matching self-contained profile' },
    @{ Pattern = '-p:UsePrebuiltPublish=true'; Replacement = '-p:UsePrebuiltPublish=false'; Error = 'package the validated payload without republishing it' },
    @{ Pattern = 'test-publish-payload.ps1 -PublishDir "artifacts/publish/SelfContained/'; Replacement = 'test-publish-payload.ps1 -PublishDir "artifacts/publish/'; Error = 'test the same self-contained payload' },
    @{ Pattern = '(?m)^      - build-upgrade-baselines\r?\n'; Replacement = ''; Error = 'Installer verification must depend on build-upgrade-baselines' },
    @{ Pattern = '(?m)^      - test-msi-installers\r?\n'; Replacement = ''; Error = 'Release publication must depend on test-msi-installers' },
    @{ Pattern = '(?m)^      - prepare-packages\r?\n'; Replacement = ''; Error = 'Release publication must depend on prepare-packages' },
    @{ Pattern = '(?ms)(^  prepare-packages:.*?)(^      - build-msi-installers\r?\n)'; Replacement = '$1'; Error = 'Release preparation must depend on build-msi-installers' },
    @{ Pattern = '(?m)^          \./scripts/validate-release-integrity\.ps1 -ExpectedCommit \$env:RELEASE_COMMIT -Repository \$env:RELEASE_REPOSITORY\r?$'; Replacement = '          Write-Host skipped'; Error = 'verify the exact prepared artifacts' },
    @{ Pattern = '(?ms)(^  publish-and-package:.*?)(^      - verify-signed-release\r?\n)'; Replacement = '$1'; Error = 'Release publication must depend on verify-signed-release' },
    @{ Pattern = 'name: upgrade-baseline-'; Replacement = 'name: unrelated-baseline-'; Error = 'upgrade baselines must build independently' },
    @{ Pattern = 'name: audio-pilot-release-metadata'; Replacement = 'name: other-metadata'; Error = 'small verification metadata artifact' },
    @{ Pattern = 'predicate-type: https://spdx.dev/Document/v3'; Replacement = 'predicate-type: https://spdx.dev/Document/v2.3'; Error = 'standard SPDX v3 predicate' },
    @{ Pattern = 'predicate-path:'; Replacement = 'sbom-path:'; Error = 'sign the validated JSON-LD file' },
    @{ Pattern = '\$python scripts/validate-release-schemas\.py[^\r\n]*'; Replacement = 'python --version'; Error = 'schema validation must gate' },
    @{ Pattern = '--require-hashes --only-binary=:all: '; Replacement = ''; Error = 'hash-locked Python wheels' },
    @{ Pattern = '    needs: \[resolve-release-version, fetch-signed-release\]'; Replacement = '    needs: resolve-release-version'; Error = 'Signed verification must use a read-only token' },
    @{ Pattern = '\./scripts/validate-stable-release\.ps1[^\r\n]*'; Replacement = 'Write-Output skipped'; Error = 'stable feed must match all nine' }
    @{ Pattern = 'workflows/update-stable\.yml/dispatches" -f ref=main'; Replacement = 'workflows/update-stable.yml/dispatches" -f ref=other'; Error = 'Stable maintenance fallback must target main' }
    @{ Pattern = '(?m)^    needs: publish-and-package\r?$'; Replacement = '    needs: resolve-release-version'; Error = 'Website refresh must dispatch main only after' }
)) {
    $workflowFixture = Join-Path $testRoot 'release-workflow.yml'
    if (-not [regex]::IsMatch($releaseWorkflow,$mutation.Pattern)) { throw "Stale release-policy mutation: $($mutation.Error)" }
    Set-Content -LiteralPath $workflowFixture -Value ([regex]::Replace($releaseWorkflow, $mutation.Pattern, $mutation.Replacement))
    $rejected = $false
    try { & $releasePolicy -WorkflowPath $workflowFixture }
    catch {
        if ($_.Exception.Message -notlike "*$($mutation.Error)*") { throw }
        $rejected = $true
    }
    if (-not $rejected) { throw "Release workflow accepted an unsafe MSI payload mutation: $($mutation.Error)" }
}
$policyRoot = Join-Path $testRoot 'workflow-policy'
New-Item -ItemType Directory -Path (Join-Path $policyRoot 'scripts'), (Join-Path $policyRoot '.github/workflows'), (Join-Path $policyRoot '.github/actions') -Force | Out-Null
Copy-Item -LiteralPath $releasePolicy -Destination (Join-Path $policyRoot 'scripts')
$releaseFixture = Join-Path $policyRoot '.github/workflows/release-artifacts.yml'
Set-Content -LiteralPath $releaseFixture -Value $releaseWorkflow
$securityFixture = Join-Path $policyRoot '.github/workflows/security.yml'
foreach ($step in @(
    '      - uses: actions/checkout@main',
    ('      - name: unsafe action' + "`n" + '        uses: actions/checkout@main'),
    '      - run: echo "${{ github.event.pull_request.title }}"',
    ('      - run: |' + "`n" + '          echo "${{ github.event.pull_request.title }}"')
)) {
    @('name: fixture','on: workflow_dispatch','jobs:','  probe:','    runs-on: ubuntu-latest','    steps:',$step) | Set-Content -LiteralPath $securityFixture
    $rejected=$false
    try { & (Join-Path $policyRoot 'scripts/validate-release-gate-policy.ps1') -WorkflowPath $releaseFixture }
    catch { if ($_.Exception.Message -notlike 'GitHub Actions security validation failed:*') { throw }; $rejected=$true }
    if (-not $rejected) { throw 'The workflow policy accepted an unsafe shorthand or named step.' }
}
@('name: fixture','on: workflow_dispatch','jobs:','  probe:','    runs-on: ubuntu-latest','    steps:',
    '      - uses: actions/checkout@3d3c42e5aac5ba805825da76410c181273ba90b1',
    '      - run: |','          echo literal','        env:','          TITLE: ${{ github.event.pull_request.title }}') | Set-Content -LiteralPath $securityFixture
& (Join-Path $policyRoot 'scripts/validate-release-gate-policy.ps1') -WorkflowPath $releaseFixture

$cleanupRoot = Join-Path $testRoot 'cleanup'
$cleanupScript = Join-Path $cleanupRoot 'scripts/clean-artifacts.ps1'
$empty = Join-Path $cleanupRoot 'artifacts/empty'
$payload = Join-Path $cleanupRoot 'artifacts/build/nested/payload.bin'
$tool = Join-Path $cleanupRoot 'artifacts/tools/tool.exe'
$link = Join-Path $cleanupRoot 'artifacts/linked/subdir'
foreach ($path in @($cleanupScript, $payload, $tool, $link)) {
    [void][IO.Directory]::CreateDirectory((Split-Path -Parent $path))
}
Copy-Item -LiteralPath (Join-Path $repositoryRoot 'scripts/clean-artifacts.ps1') -Destination $cleanupScript
[void][IO.Directory]::CreateDirectory($empty)
[IO.File]::WriteAllBytes($payload, [byte[]]::new(1MB))
[IO.File]::WriteAllText($tool, 'preserve')
$linkType = if ($IsWindows) { 'Junction' } else { 'SymbolicLink' }
New-Item -ItemType $linkType -Path $link -Target (Split-Path -Parent $tool) | Out-Null
try {
    & $cleanupScript -WhatIf
    if (-not [IO.Directory]::Exists($empty) -or -not [IO.File]::Exists($payload)) { throw 'Cleanup preview removed artifacts.' }
    $summary = & $cleanupScript 6>&1
    if ([IO.Directory]::Exists($empty) -or [IO.File]::Exists($payload) -or "$summary" -notlike 'Removed 2 * (1 MiB reclaimed*') {
        throw "Cleanup failed to count and remove empty and populated directories: $summary"
    }
    if (-not [IO.Directory]::Exists($link) -or [IO.File]::ReadAllText($tool) -cne 'preserve') {
        throw 'Cleanup modified the linked directory or preserved tools.'
    }
}
finally {
    if ([IO.Directory]::Exists($link)) { [IO.Directory]::Delete($link) }
}

foreach ($script in @('validate-format.ps1', 'validate-all.ps1')) {
    Copy-Item -LiteralPath (Join-Path $repositoryRoot "scripts/$script") -Destination $scriptsRoot
}

Set-Content -LiteralPath (Join-Path $toolsRoot 'dotnet.ps1') -Value @'
ConvertTo-Json -InputObject @($args) | Set-Content -LiteralPath $env:AUDIOPILOT_FORMAT_TEST_RECORD
if ($args[0] -eq 'format') { Set-Content -LiteralPath "$env:AUDIOPILOT_FORMAT_TEST_RECORD.configuration" -Value $env:Configuration }
if ($args -contains '--version' -and $env:AUDIOPILOT_FORMAT_TEST_EXIT -eq '0') { Write-Output '10.0.401' }
exit ([int]$env:AUDIOPILOT_FORMAT_TEST_EXIT)
'@
$stepStub = @'
@{ script = Split-Path -Leaf $PSCommandPath; arguments = @($args) } |
    ConvertTo-Json -Compress | Add-Content -LiteralPath $env:AUDIOPILOT_VALIDATION_TEST_RECORD
if ((Split-Path -Leaf $PSCommandPath) -eq $env:AUDIOPILOT_VALIDATION_TEST_FAILURE) { exit 9 }
$resultIndex = [Array]::IndexOf($args, '-ResultPathFile')
if ($resultIndex -ge 0) { [IO.File]::WriteAllText($args[$resultIndex + 1], 'fixture exact run') }
exit 0
'@
foreach ($step in @(
    'build.ps1', 'run-tests.ps1', 'validate-coverage.ps1', 'validate-test-isolation.ps1', 'validate-web.ps1',
    'tests/test-dependency-scan.ps1', 'tests/test-ci-test-gate.ps1',
    'tests/test-benchmark-cleanup.ps1', 'tests/test-go-dependency-scan.ps1', 'validate-workflows.ps1',
    'validate-line-endings.ps1', 'update-cli-docs.ps1', 'validate-doc-links.ps1', 'validate-release-gate-policy.ps1',
    'tests/test-runner.ps1', 'tests/test-validation.ps1', 'tests/test-msi-helpers.ps1', 'tests/test-release-metadata.ps1',
    'validate-translations.ps1', 'tests/test-translations.ps1', 'tests/test-store-draft.ps1', 'tests/test-artifact-signing.ps1',
    'tests/test-winget-manifests.ps1', 'tests/test-performance-trends.ps1', 'tests/test-stable-release.ps1',
    'tests/test-feed-publication.ps1', 'tests/test-stable-publication-resume.ps1',
    'tests/test-update-feed-cleanup.ps1', 'tests/test-update-staging-health.ps1',
    'tests/test-portable-payload-manifest.ps1'
)) {
    Set-Content -LiteralPath (Join-Path $scriptsRoot $step) -Value $stepStub
}

$savedEnvironment = @{}
foreach ($name in @('PATH', 'GITHUB_EVENT_NAME', 'GITHUB_BASE_REF', 'AUDIOPILOT_FORMAT_TEST_RECORD',
    'AUDIOPILOT_FORMAT_TEST_EXIT', 'AUDIOPILOT_VALIDATION_TEST_RECORD', 'AUDIOPILOT_VALIDATION_TEST_FAILURE')) {
    $savedEnvironment[$name] = [Environment]::GetEnvironmentVariable($name)
}
Push-Location $testRoot
try {
    $env:PATH = $toolsRoot + [IO.Path]::PathSeparator + $env:PATH
    $env:GITHUB_EVENT_NAME = ''
    $env:GITHUB_BASE_REF = ''
    $env:AUDIOPILOT_FORMAT_TEST_RECORD = Join-Path $testRoot 'format.json'
    $env:AUDIOPILOT_FORMAT_TEST_EXIT = '0'
    $env:AUDIOPILOT_VALIDATION_TEST_RECORD = Join-Path $testRoot 'steps.jsonl'
    $env:AUDIOPILOT_VALIDATION_TEST_FAILURE = ''
    if ((Get-Command dotnet).Source -ne (Join-Path $toolsRoot 'dotnet.ps1')) { throw 'The fake formatter was not selected.' }

    & git init --quiet
    if ($LASTEXITCODE -ne 0) { throw 'Failed to create the disposable Git fixture.' }
    Set-Content -LiteralPath 'AudioPilot.Format.slnf' -Value '{}'
    Set-Content -LiteralPath 'tracked.cs' -Value '// initial'
    Set-Content -LiteralPath 'deleted.cs' -Value '// removed later'
    Set-Content -LiteralPath 'Directory.Build.targets' -Value '<Project />'
    Set-Content -LiteralPath '.gitignore' -Value "ignored.cs`nartifacts/`ntools/`nscripts/`n*.json`n*.jsonl"
    & git add AudioPilot.Format.slnf tracked.cs deleted.cs .gitignore Directory.Build.targets
    if ($LASTEXITCODE -ne 0) { throw 'Failed to stage the disposable fixture.' }
    & git -c user.name=ValidationFixture -c user.email=fixture@example.invalid -c commit.gpgsign=false commit --quiet -m fixture
    if ($LASTEXITCODE -ne 0) { throw 'Failed to commit the disposable fixture.' }
    Set-Content -LiteralPath 'documentation.md' -Value 'No .NET changes'
    if ((& ./scripts/validate-format.ps1 -ChangedOnly -ProbeOnly) -ne $false) { throw 'Documentation-only probe requested an unnecessary build.' }
    & git mv Directory.Build.targets renamed.txt
    if ($LASTEXITCODE -ne 0 -or (& ./scripts/validate-format.ps1 -ChangedOnly -ProbeOnly) -ne $true) {
        throw 'Renaming build configuration away did not trigger formatting.'
    }
    & git mv renamed.txt Directory.Build.targets
    if ($LASTEXITCODE -ne 0) { throw 'Failed to restore the renamed configuration.' }
    Add-Content -LiteralPath 'tracked.cs' -Value '// working change'
    if ((& ./scripts/validate-format.ps1 -ChangedOnly -ProbeOnly) -ne $true -or (Test-Path $env:AUDIOPILOT_FORMAT_TEST_RECORD)) {
        throw 'The formatting probe must find C# changes without running the formatter.'
    }
    Set-Content -LiteralPath 'new file.cs' -Value '// untracked'
    Set-Content -LiteralPath 'ignored.cs' -Value '// ignored'
    Remove-Item -LiteralPath 'deleted.cs'
    & pwsh -NoProfile -File scripts/validate-format.ps1 -ChangedOnly -NoRestore
    if ($LASTEXITCODE -ne 0) { throw 'Scoped formatting failed.' }
    $formatArguments = Get-Content -LiteralPath $env:AUDIOPILOT_FORMAT_TEST_RECORD -Raw | ConvertFrom-Json
    if ('--no-restore' -notin $formatArguments -or 'tracked.cs' -notin $formatArguments -or 'new file.cs' -notin $formatArguments -or
        'deleted.cs' -in $formatArguments -or 'ignored.cs' -in $formatArguments) {
        throw 'Scoped formatting did not select working changes and untracked C# files correctly.'
    }

    $env:AUDIOPILOT_FORMAT_TEST_EXIT = '7'
    & pwsh -NoProfile -File scripts/validate-format.ps1 -ChangedOnly
    if ($LASTEXITCODE -ne 7) { throw 'The formatter exit code was lost.' }
    $env:AUDIOPILOT_FORMAT_TEST_EXIT = '0'

    foreach ($configurationFile in @('.editorconfig', 'Directory.Build.props', 'project.csproj')) {
        Set-Content -LiteralPath $configurationFile -Value 'configuration change'
        & pwsh -NoProfile -File scripts/validate-format.ps1 -ChangedOnly
        if ($LASTEXITCODE -ne 0) { throw 'Configuration-aware formatting failed.' }
        $formatArguments = Get-Content -LiteralPath $env:AUDIOPILOT_FORMAT_TEST_RECORD -Raw | ConvertFrom-Json
        if ('--include' -in $formatArguments) { throw "$configurationFile changes did not trigger full-solution formatting." }
        Remove-Item -LiteralPath $configurationFile
    }
    Remove-Item -LiteralPath 'Directory.Build.targets'
    & pwsh -NoProfile -File scripts/validate-format.ps1 -ChangedOnly
    if ($LASTEXITCODE -ne 0) { throw 'Formatting after configuration deletion failed.' }
    $formatArguments = Get-Content -LiteralPath $env:AUDIOPILOT_FORMAT_TEST_RECORD -Raw | ConvertFrom-Json
    if ('--include' -in $formatArguments) { throw 'Deleted build configuration did not trigger full-solution formatting.' }
    & git restore -- Directory.Build.targets
    if ($LASTEXITCODE -ne 0) { throw 'Failed to restore the fixture configuration.' }

    # The same PR path used by CI must include files changed since its merge base.
    & git branch fixture-base
    if ($LASTEXITCODE -ne 0) { throw 'Failed to create the fixture base branch.' }
    & git remote add origin $testRoot
    if ($LASTEXITCODE -ne 0) { throw 'Failed to configure the local fixture remote.' }
    & git add tracked.cs 'new file.cs' deleted.cs
    if ($LASTEXITCODE -ne 0) { throw 'Failed to stage the fixture changes.' }
    & git -c user.name=ValidationFixture -c user.email=fixture@example.invalid -c commit.gpgsign=false commit --quiet -m changes
    if ($LASTEXITCODE -ne 0) { throw 'Failed to commit the fixture changes.' }
    $env:GITHUB_EVENT_NAME = 'pull_request'
    $env:GITHUB_BASE_REF = 'fixture-base'
    & pwsh -NoProfile -File scripts/validate-format.ps1 -ChangedOnly
    if ($LASTEXITCODE -ne 0) { throw 'PR formatting failed.' }
    $formatArguments = Get-Content -LiteralPath $env:AUDIOPILOT_FORMAT_TEST_RECORD -Raw | ConvertFrom-Json
    if ('tracked.cs' -notin $formatArguments -or 'new file.cs' -notin $formatArguments) { throw 'PR changes were missed.' }
    $env:GITHUB_BASE_REF = 'missing-fixture-base'
    & pwsh -NoProfile -File scripts/validate-format.ps1 -ChangedOnly *> (Join-Path $testRoot 'expected-fetch-failure.log')
    if ($LASTEXITCODE -eq 0) { throw 'A failed Git fetch was treated as a successful style check.' }
    $env:GITHUB_EVENT_NAME = ''

    foreach ($selection in @(
        @{ switches = @(); categories = @('unit') },
        @{ switches = @('-IncludeIntegration'); categories = @('unit', 'integration') },
        @{ switches = @('-IncludeStress'); categories = @('unit', 'stress') },
        @{ switches = @('-IncludeIntegration', '-IncludeStress'); categories = @('unit', 'integration', 'stress') }
    )) {
        Set-Content -LiteralPath $env:AUDIOPILOT_VALIDATION_TEST_RECORD -Value ''
        # Exercise the entire validation tail once. For other category combinations,
        # inject a failure immediately after tests instead of spawning every unrelated tool.
        $complete = $selection.switches.Count -eq 0
        $env:AUDIOPILOT_VALIDATION_TEST_FAILURE = if ($complete) { '' } else { 'test-runner.ps1' }
        & pwsh -NoProfile -File scripts/validate-all.ps1 @($selection.switches) -Coverage
        $expectedExit = if ($complete) { 0 } else { 9 }
        if ($LASTEXITCODE -ne $expectedExit) { throw 'Unexpected aggregate validation outcome.' }
        $env:AUDIOPILOT_VALIDATION_TEST_FAILURE = [string]::Empty
        $steps = @(Get-Content -LiteralPath $env:AUDIOPILOT_VALIDATION_TEST_RECORD | Where-Object { $_ } | ConvertFrom-Json)
        $tests = @($steps | Where-Object script -eq 'run-tests.ps1')
        if ('validate-web.ps1' -in $steps.script) { throw 'Default checks unexpectedly required Node.js.' }
        $categories = @($tests | ForEach-Object { $_.arguments[1] })
        if (($categories -join ',') -cne ($selection.categories -join ',')) { throw 'Optional suites replaced unit validation.' }
        $coverageStep = @($steps | Where-Object script -eq 'validate-coverage.ps1')
        if ($coverageStep.Count -ne 1 -or ($coverageStep[0].arguments -join '|') -cne '-CoverageRoot|fixture exact run') {
            throw 'Coverage did not use the directory returned by its own unit invocation.'
        }
        if ($complete) {
            if ((Get-Content -LiteralPath "$env:AUDIOPILOT_FORMAT_TEST_RECORD.configuration") -cne 'Release') {
                throw 'Formatting must use the generated files from the validated Release build.'
            }
            $docsStep = $steps | Where-Object script -eq 'update-cli-docs.ps1'
            if ('-NoBuild' -notin $docsStep.arguments) { throw 'CLI documentation checks rebuilt the solution.' }
        }
        elseif ($steps[-1].script -ne 'test-runner.ps1') { throw 'Unexpected validation stop point.' }
        foreach ($test in $tests) {
            if ('-NoBuild' -notin $test.arguments -or '-NoRestore' -notin $test.arguments) { throw 'The aggregate validator rebuilt an already built solution.' }
        }
    }
    Set-Content -LiteralPath $env:AUDIOPILOT_VALIDATION_TEST_RECORD -Value ''
    & pwsh -NoProfile -File scripts/validate-all.ps1 -Quick -NoRestore -TestClass CliCommandTests -IncludeWeb
    if ($LASTEXITCODE -ne 0) { throw 'Quick validation failed.' }
    $steps = @(Get-Content -LiteralPath $env:AUDIOPILOT_VALIDATION_TEST_RECORD | Where-Object { $_ } | ConvertFrom-Json)
    $test = @($steps | Where-Object script -eq 'run-tests.ps1')
    $build = @($steps | Where-Object script -eq 'build.ps1')
    if (@($steps | Where-Object script -eq 'validate-web.ps1').Count -ne 1) { throw 'Opt-in website and Stream Deck checks were missed.' }
    if ('-NoRestore' -notin $build[0].arguments -or $test.Count -ne 1 -or 'pure' -notin $test[0].arguments -or 'CliCommandTests' -notin $test[0].arguments -or
        @($steps | Where-Object script -eq 'test-runner.ps1').Count -ne 0) {
        throw 'Quick validation lost pure filtering, restore reuse, or its lightweight scope.'
    }
    foreach ($flag in @('-Coverage', '-IncludeIntegration', '-IncludeStress')) {
        & pwsh -NoProfile -File scripts/validate-all.ps1 -Quick $flag *> (Join-Path $testRoot 'invalid-quick.log')
        if ($LASTEXITCODE -eq 0) { throw "Quick validation silently accepted $flag." }
    }
    $env:AUDIOPILOT_VALIDATION_TEST_FAILURE = 'validate-web.ps1'
    & pwsh -NoProfile -File scripts/validate-all.ps1 -IncludeWeb
    if ($LASTEXITCODE -ne 9) { throw 'A website or Stream Deck check failure was lost.' }
    $env:AUDIOPILOT_VALIDATION_TEST_FAILURE = 'validate-coverage.ps1'
    Set-Content -LiteralPath $env:AUDIOPILOT_VALIDATION_TEST_RECORD -Value ''
    & pwsh -NoProfile -File scripts/validate-all.ps1 -Coverage
    if ($LASTEXITCODE -ne 9) { throw 'The coverage gate failure was lost.' }
    $steps = @(Get-Content -LiteralPath $env:AUDIOPILOT_VALIDATION_TEST_RECORD | Where-Object { $_ } | ConvertFrom-Json)
    if ($steps[-1].script -ne 'validate-coverage.ps1') { throw 'Validation continued after a failed coverage gate.' }
    $packageAst = [Management.Automation.Language.Parser]::ParseFile(
        (Join-Path $repositoryRoot 'scripts/package-release.ps1'), [ref]$null, [ref]$null)
    $promote = $packageAst.Find({ param($node) $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Publish-StagedRelease' }, $false)
    . ([scriptblock]::Create($promote.Extent.Text))
    $promotionRoot = Join-Path $testRoot 'promotion'
    $destination = Join-Path $promotionRoot 'release'
    $staged = Join-Path $promotionRoot 'release.staging-fixture'
    New-Item -ItemType Directory -Path $destination -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $destination 'release-manifest.json') -Value 'old release'
    $failed = $false
    try { Publish-StagedRelease -StagingPath $staged -DestinationPath $destination }
    catch { $failed = $true }
    if (-not $failed -or (Get-Content -LiteralPath (Join-Path $destination 'release-manifest.json')) -ne 'old release') {
        throw 'A failed release promotion did not restore the previous package.'
    }
    New-Item -ItemType Directory -Path $staged | Out-Null
    Set-Content -LiteralPath (Join-Path $staged 'release-manifest.json') -Value 'new release'
    Publish-StagedRelease -StagingPath $staged -DestinationPath $destination
    if ((Get-Content -LiteralPath (Join-Path $destination 'release-manifest.json')) -ne 'new release' -or
        @(Get-ChildItem -LiteralPath $promotionRoot -Force).Count -ne 1) { throw 'Release promotion did not replace the package cleanly.' }

    $sdkFunction = $packageAst.Find({
        param($node)
        $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq 'Get-DotNetSdkVersion'
    }, $true)
    if ($null -eq $sdkFunction) { throw 'The packaging SDK metadata probe was not found.' }
    Invoke-Expression $sdkFunction.Extent.Text
    foreach ($probeExitCode in @(0, 1)) {
        $env:AUDIOPILOT_FORMAT_TEST_EXIT = [string]$probeExitCode
        foreach ($callerExitCode in @(0, 9)) {
            $global:LASTEXITCODE = $callerExitCode
            $sdkVersion = Get-DotNetSdkVersion
            $expectedVersion = if ($probeExitCode -eq 0) { '10.0.401' } else { $null }
            if ($sdkVersion -ne $expectedVersion) { throw 'The optional SDK probe returned incorrect metadata.' }
            if ($global:LASTEXITCODE -ne $callerExitCode) { throw 'The optional SDK probe changed the caller exit code.' }
        }
    }
    foreach ($functionName in @('Get-RelativePathSafe', 'Get-LockFileDependencyInventory')) {
        $function = $packageAst.Find({
            param($node)
            $node -is [Management.Automation.Language.FunctionDefinitionAst] -and $node.Name -eq $functionName
        }, $true)
        if ($null -eq $function) { throw "Packaging function was not found: $functionName" }
        Invoke-Expression $function.Extent.Text
    }
    foreach ($project in @('AudioPilot', 'AudioPilot.Core', 'AudioPilot.Ui.Shared', 'AudioPilot.WinRT', 'AudioPilot.CliHost', 'AudioPilot.Installer', 'AudioPilot.Tests', 'AudioPilot.Updater', 'AudioPilot.Updater/Protocol', 'AudioPilot.Updater/Ui')) {
        $directory = Join-Path $testRoot $project
        New-Item -ItemType Directory -Path $directory -Force | Out-Null
        Set-Content -LiteralPath (Join-Path $directory 'packages.lock.json') -Value '{"dependencies":{"net10.0":{"CurrentDependency":{"type":"Direct","resolved":"1.2.3"}}}}'
    }
    foreach ($probe in @('artifacts/audit/probe', 'scratch/AudioPilot')) {
        $directory = Join-Path $testRoot $probe
        New-Item -ItemType Directory -Path $directory -Force | Out-Null
        Set-Content -LiteralPath (Join-Path $directory 'packages.lock.json') -Value '{"dependencies":{"net10.0":{"ObsoleteDependency":{"type":"Direct","resolved":"0.1.0"}}}}'
    }
    $inventory = @(Get-LockFileDependencyInventory -RepoRoot $testRoot)
    if ($inventory.Count -ne 1 -or $inventory[0].name -ne 'CurrentDependency' -or $inventory[0].projects.Count -ne 10) {
        throw 'Release dependency inventory included probe lockfiles or omitted a project lockfile.'
    }
    foreach ($script in @('package-release.ps1', 'build-local-release-artifacts.ps1')) {
        Copy-Item -LiteralPath (Join-Path $repositoryRoot "scripts/$script") -Destination $scriptsRoot
    }
    New-Item -ItemType Directory -Path (Join-Path $scriptsRoot 'lib') -Force | Out-Null
    Copy-Item -LiteralPath (Join-Path $repositoryRoot 'scripts/lib/ReleaseDependencies.ps1') -Destination (Join-Path $scriptsRoot 'lib')
    Copy-Item -LiteralPath (Join-Path $repositoryRoot 'scripts/lib/ReleaseSbom.ps1') -Destination (Join-Path $scriptsRoot 'lib')
    $publishRoot = Join-Path $testRoot 'artifacts/publish'
    $releaseRoot = Join-Path $testRoot 'artifacts/release'
    $signedRoot = Join-Path $testRoot 'artifacts/signed-build'
    New-Item -ItemType Directory -Path $signedRoot, $releaseRoot -Force | Out-Null
    $sentinel = Join-Path $releaseRoot 'keep.txt'
    Set-Content -LiteralPath $sentinel -Value 'previous release'
    $signedPackages = foreach ($mode in @('FrameworkDependent', 'SelfContained')) {
        foreach ($rid in @('win-arm64', 'win-x64', 'win-x86')) {
            @{ version = '1.0.0'; profile = "$mode-$rid"; runtime = $rid; mode = $mode }
        }
    }
    $fixtureCommit = (& git -C $testRoot rev-parse HEAD).Trim()
    if ($LASTEXITCODE -ne 0) { throw 'Failed to identify the signed build fixture.' }
    @{ sourceCommit = $fixtureCommit; sourceDirty = $false; channel = 'stable'; publicLiveUpdates = $true; packages = @($signedPackages) } |
        ConvertTo-Json -Depth 4 | Set-Content -LiteralPath (Join-Path $signedRoot 'update-build.json')
    $verifier = Join-Path $testRoot 'tools/publisher-verifier.exe'
    Set-Content -LiteralPath $verifier -Value 'preflight fixture'
    foreach ($scenario in @(
        @{ Output = $releaseRoot; Verifier = $verifier; Error = '*signed-build*payload*AudioPilot.Cli.exe*' },
        @{ Output = $publishRoot; Verifier = $verifier; Error = '*signed-build*payload*AudioPilot.Cli.exe*' },
        @{ Output = (Join-Path $signedRoot 'nested'); Verifier = $verifier; Error = '*overlap*' },
        @{ Output = $releaseRoot; Verifier = ''; Error = '*requires -PublisherVerifier*' }
    )) {
        $rejected = $false
        try { & (Join-Path $scriptsRoot 'package-release.ps1') -SignedBuildRoot 'artifacts/signed-build/' -PublisherVerifier $scenario.Verifier -OutputRoot $scenario.Output -Version '1.0.0' -Clean }
        catch {
            if ($_.Exception.Message -notlike $scenario.Error) { throw }
            $rejected = $true
        }
        if (-not $rejected -or (Test-Path -LiteralPath $publishRoot) -or (Get-Content -LiteralPath $sentinel) -ne 'previous release') {
            throw 'Signed packaging used an unsigned input or modified release output during preflight.'
        }
    }
    New-Item -ItemType Directory -Path $publishRoot | Out-Null
    foreach ($scenario in @(
        @{ Output = '.'; Version = '1.0.0'; Error = 'dedicated directory' },
        @{ Output = 'artifacts'; Version = '1.0.0'; Error = 'dedicated directory' },
        @{ Output = '../outside'; Version = '1.0.0'; Error = 'dedicated directory' },
        @{ Output = 'artifacts/publish'; Version = '1.0.0'; Error = 'overlap' },
        @{ Output = 'artifacts/publish/nested'; Version = '1.0.0'; Error = 'overlap' },
        @{ Output = 'artifacts/release'; Version = '../invalid'; Error = 'SemVer' },
        @{ Output = 'artifacts/release'; Version = '1.0.0'; Error = 'publish input missing' }
    )) {
        $rejected = $false
        try { & (Join-Path $scriptsRoot 'package-release.ps1') -OutputRoot $scenario.Output -Version $scenario.Version -Clean }
        catch {
            if ($_.Exception.Message -notlike "*$($scenario.Error)*") { throw }
            $rejected = $true
        }
        if (-not $rejected -or (Get-Content -LiteralPath $sentinel) -ne 'previous release') {
            throw 'Packaging failed to reject unsafe or incomplete input before deleting existing output.'
        }
    }
    $rejected = $false
    try { & (Join-Path $scriptsRoot 'package-release.ps1') -Version '1.0.0' -Repository 'invalid' -Clean }
    catch { if ($_.Exception.Message -notlike '*owner/name*') { throw }; $rejected = $true }
    if (-not $rejected -or (Get-Content -LiteralPath $sentinel) -ne 'previous release') { throw 'Invalid repository arguments must preserve previous output.' }
    foreach ($mode in @('FrameworkDependent', 'SelfContained')) {
        foreach ($rid in @('win-arm64', 'win-x64', 'win-x86')) {
            $directory = Join-Path $publishRoot "$mode/$rid"
            New-Item -ItemType Directory -Path $directory -Force | Out-Null
            Set-Content -LiteralPath (Join-Path $directory 'AudioPilot.Cli.exe') -Value 'fixture'
        }
    }
    $rejected = $false
    try { & (Join-Path $scriptsRoot 'package-release.ps1') -Version '1.0.0' -Clean }
    catch {
        if ($_.Exception.Message -notlike '*MSI input missing*') { throw }
        $rejected = $true
    }
    if (-not $rejected -or (Get-Content -LiteralPath $sentinel) -ne 'previous release') {
        throw 'Missing installers must preserve previous release output.'
    }
    foreach ($rid in @('x86', 'x64', 'arm64')) {
        $directory = Join-Path $testRoot "AudioPilot.Installer/bin/$rid/Release"
        New-Item -ItemType Directory -Path $directory -Force | Out-Null
        Set-Content -LiteralPath (Join-Path $directory "AudioPilot-1.0.0-$rid.msi") -Value 'fixture'
    }
    Set-Content -LiteralPath (Join-Path $scriptsRoot 'validate-publish-payload.ps1') -Value "throw 'Incomplete publish payload: fixture'"
    $rejected = $false
    try { & (Join-Path $scriptsRoot 'package-release.ps1') -Version '1.0.0' -Clean }
    catch { if ($_.Exception.Message -notlike '*Incomplete publish payload*') { throw }; $rejected = $true }
    if (-not $rejected -or (Get-Content -LiteralPath $sentinel) -ne 'previous release') { throw 'Invalid portable payloads must preserve previous output.' }
    $rejected = $false
    try { & (Join-Path $scriptsRoot 'build-local-release-artifacts.ps1') -Configuration Debug }
    catch {
        if ($_.Exception.Message -notlike '*Release packaging requires*') { throw }
        $rejected = $true
    }
    if (-not $rejected) { throw 'Debug packaging could mix old Release installers with new portable files.' }

    New-Item -ItemType Directory -Path (Join-Path $testRoot 'AudioPilot.Installer') -Force | Out-Null
    Set-Content -LiteralPath (Join-Path $testRoot 'AudioPilot.Installer/AudioPilot.Installer.wixproj') -Value '<Project />'
    foreach ($name in @('publish-release-profiles.ps1', 'validate-release-integrity.ps1')) {
        Set-Content -LiteralPath (Join-Path $scriptsRoot $name) -Value $stepStub
    }
    $env:AUDIOPILOT_FORMAT_TEST_EXIT = '0'
    $env:AUDIOPILOT_VALIDATION_TEST_FAILURE = ''
    Set-Content -LiteralPath $env:AUDIOPILOT_VALIDATION_TEST_RECORD -Value ''
    & (Join-Path $scriptsRoot 'build-local-release-artifacts.ps1') -Configuration Debug -Version '1.0.0' -SkipPackage
    $steps = @(Get-Content -LiteralPath $env:AUDIOPILOT_VALIDATION_TEST_RECORD | Where-Object { $_ } | ConvertFrom-Json)
    if ($steps.Count -ne 1 -or $steps[0].script -ne 'publish-release-profiles.ps1') {
        throw 'SkipPackage must not validate old release artifacts.'
    }
    $installerArguments = Get-Content -LiteralPath $env:AUDIOPILOT_FORMAT_TEST_RECORD -Raw | ConvertFrom-Json
    if ('-p:DefaultCompressionLevel=medium' -notin $installerArguments) { throw 'Local Debug MSI build lost its measured compression preset.' }
    & (Join-Path $scriptsRoot 'build-local-release-artifacts.ps1') -Configuration Release -Version '1.0.0' -SkipPackage
    $installerArguments = Get-Content -LiteralPath $env:AUDIOPILOT_FORMAT_TEST_RECORD -Raw | ConvertFrom-Json
    if ($installerArguments -like '-p:DefaultCompressionLevel=*') { throw 'Local Release MSI build overrode WiX compression.' }

    $profiler = Join-Path $repositoryRoot 'scripts/profile-runtime.ps1'
    $command = Get-Command $profiler
    foreach ($range in @(@('DurationSeconds', 1, 86400), @('SampleIntervalSeconds', 0.1, 3600))) {
        $attribute = @($command.Parameters[$range[0]].Attributes | Where-Object { $_ -is [Management.Automation.ValidateRangeAttribute] })
        if ($attribute.Count -ne 1 -or $attribute[0].MinRange -ne $range[1] -or $attribute[0].MaxRange -ne $range[2]) { throw 'Profiler bounds changed.' }
    }
    $savedTemp = $env:TEMP; $savedTmp = $env:TMP
    $profileTemp = Join-Path $testRoot 'profile-default-temp'
    [IO.Directory]::CreateDirectory($profileTemp) | Out-Null
    try {
        $env:TEMP = $profileTemp; $env:TMP = $profileTemp
        & $profiler -TargetProcessId $PID -DurationSeconds 1 -SampleIntervalSeconds 0.1
        $profiles = @(Get-ChildItem -LiteralPath (Join-Path $profileTemp 'AudioPilotDiagnostics') -Filter '*.csv')
        if ($profiles.Count -ne 1) { throw 'Profiler did not create exactly one default output.' }
        $profileCsv = $profiles[0].FullName
        if ([IO.Path]::GetDirectoryName($profileCsv) -cne (Join-Path $profileTemp 'AudioPilotDiagnostics')) { throw 'Profiler default output escaped its temporary directory.' }
    }
    finally { $env:TEMP = $savedTemp; $env:TMP = $savedTmp }
    $samples = @(Import-Csv -LiteralPath $profileCsv)
    if ($samples.Count -lt 1 -or @($samples | Where-Object { $_.ProcessId -ne $PID -or [double]$_.CpuPercent -lt 0 -or [double]$_.CpuPercent -gt 100 }).Count) {
        throw 'Profiler did not capture the requested process.'
    }
    foreach ($column in @('TimestampUtc','Phase','ProcessId','ElapsedSeconds','CpuPercent','WorkingSetMiB','PrivateWorkingSetMiB','PrivateMemoryMiB','HandleCount','ThreadCount')) {
        if ($column -cnotin $samples[0].PSObject.Properties.Name) { throw "Profiler CSV lost $column." }
    }
    foreach ($sample in $samples) {
        if ($sample.PrivateWorkingSetMiB -and
            ([double]$sample.PrivateWorkingSetMiB -le 0 -or [double]$sample.PrivateWorkingSetMiB -gt [double]$sample.WorkingSetMiB)) {
            throw 'Private resident pages must be a subset of the total working set.'
        }
    }
    $lockedCsv = Join-Path $testRoot 'locked-profile.csv'
    [IO.File]::WriteAllText($lockedCsv, 'previous output')
    $held = [IO.File]::Open($lockedCsv, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
    try {
        $failed = $false
        try { & $profiler -TargetProcessId $PID -DurationSeconds 1 -SampleIntervalSeconds 0.1 -OutputPath $lockedCsv | Out-Null }
        catch {
            $failure = $_.Exception.GetBaseException()
            if (($failure -isnot [IO.IOException] -and $failure -isnot [UnauthorizedAccessException]) -or
                ($failure.HResult -band 0xffff) -notin @(5, 32, 33)) { throw }
            $failed = $true
        }
        if (-not $failed -or [IO.File]::ReadAllText($lockedCsv) -cne 'previous output') { throw 'Profiler publication did not preserve locked output.' }
        if (@(Get-ChildItem -LiteralPath $testRoot -Filter 'locked-profile.csv.*.tmp').Count) { throw 'Profiler left temporary output after failure.' }
    }
    finally { $held.Dispose() }
    $info = [Diagnostics.ProcessStartInfo]::new((Get-Command pwsh).Source)
    $info.UseShellExecute = $false
    $info.CreateNoWindow = $true
    foreach ($argument in @('-NoProfile', '-Command', 'Start-Sleep -Seconds 5')) { $info.ArgumentList.Add($argument) }
    $child = [Diagnostics.Process]::Start($info)
    try {
        $partialCsv = Join-Path $testRoot 'partial-profile.csv'
        & $profiler -TargetProcessId $child.Id -DurationSeconds 10 -SampleIntervalSeconds 0.1 -OutputPath $partialCsv
        $samples = @(Import-Csv -LiteralPath $partialCsv)
        if (-not $child.HasExited -or $samples.Count -lt 1 -or [double]$samples[-1].ElapsedSeconds -ge 10) {
            throw 'Profiler did not preserve partial samples after target exit.'
        }
    }
    finally {
        if (-not $child.HasExited) { $child.Kill(); $child.WaitForExit() }
        $child.Dispose()
    }
    Write-Host 'Validation script checks passed: local/PR file selection, formatter/Git failures, unit retention, build reuse, coverage enforcement, optional SDK probe isolation, packaging safeguards, and profiling shutdown.'
}
finally {
    Pop-Location
    foreach ($name in $savedEnvironment.Keys) {
        [Environment]::SetEnvironmentVariable($name, $savedEnvironment[$name])
    }
}
& (Join-Path $PSScriptRoot 'Remove-TestFixture.ps1') -Path $testRoot
exit 0
