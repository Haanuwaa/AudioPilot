param(
    [ValidateSet("check", "fix")]
    [string]$Action = "check",
    [string]$SolutionPath = "AudioPilot.Format.slnf",
    [switch]$ChangedOnly,
    [switch]$ProbeOnly,
    [switch]$NoRestore,
    [ValidateSet('Debug', 'Release')]
    [string]$Configuration
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"

if (-not (Test-Path $SolutionPath)) {
    throw "Solution file not found: $SolutionPath"
}

$formatParameters = @($SolutionPath, "--severity", "info")
if ($NoRestore) { $formatParameters += "--no-restore" }
if ($Action -eq "check") {
    $formatParameters += "--verify-no-changes"
}

if ($ChangedOnly) {
    if ($env:GITHUB_EVENT_NAME -eq 'pull_request') {
        $baseRef = $env:GITHUB_BASE_REF
        if ([string]::IsNullOrWhiteSpace($baseRef)) {
            throw 'GITHUB_BASE_REF is required for pull_request events.'
        }
        $baseCommit = $null
        & git rev-parse --verify --quiet "refs/remotes/origin/$baseRef" *> $null
        if ($LASTEXITCODE -eq 0) {
            $baseCommit = "refs/remotes/origin/$baseRef"
        }
        else {
            & git fetch --no-tags origin $baseRef
            if ($LASTEXITCODE -ne 0) { throw 'Failed to fetch the pull-request base.' }
            $baseCommit = 'FETCH_HEAD'
        }
        $changed = @(& git -c core.quotepath=false diff --name-only --no-renames --diff-filter=ACDMT "$baseCommit...HEAD")
        if ($LASTEXITCODE -ne 0) { throw 'Failed to determine pull-request changes.' }
    }
    else {
        $changed = @(& git -c core.quotepath=false diff --name-only --no-renames --diff-filter=ACDMT HEAD)
        if ($LASTEXITCODE -ne 0) { throw 'Failed to determine working-tree changes.' }
        $changed += @(& git -c core.quotepath=false ls-files --others --exclude-standard)
        if ($LASTEXITCODE -ne 0) { throw 'Failed to determine untracked files.' }
    }

    $configurationChanged = @($changed | Where-Object {
        $_ -match '(^|/)(\.editorconfig|global\.json|nuget\.config|packages\.lock\.json)$|\.(props|targets|csproj|sln|slnf|slnx|globalconfig|ruleset)$'
    }).Count -gt 0
    if ($configurationChanged) {
        Write-Host 'Build or analyzer configuration changed; checking the full solution.'
    }
    else {
        $include = @($changed | Where-Object { $_.EndsWith('.cs', [StringComparison]::OrdinalIgnoreCase) -and (Test-Path -LiteralPath $_ -PathType Leaf) } | Sort-Object -Unique)
        if ($include.Count -eq 0) {
            if ($ProbeOnly) { return $false }
            Write-Host 'No changed C# files. Skipping scoped formatting.'
            exit 0
        }
        # Reserve room for the executable, options and quoting on Windows.
        if ($IsWindows -and (($include -join '   ').Length + $SolutionPath.Length) -gt 28000) {
            Write-Host 'The changed file list exceeds the Windows command line budget. Checking the full solution.'
        }
        else {
            $formatParameters += '--include'
            $formatParameters += $include
        }
    }
}

if ($ProbeOnly) { return $true }
$previousConfiguration = $env:Configuration
try {
    # dotnet format reads generated WPF and WinRT inputs through MSBuild.
    if ($Configuration) { $env:Configuration = $Configuration }
    & dotnet format @formatParameters
}
finally { $env:Configuration = $previousConfiguration }
exit $LASTEXITCODE
