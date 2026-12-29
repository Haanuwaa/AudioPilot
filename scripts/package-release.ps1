[CmdletBinding()]
param(
    [string]$PublishRoot = "artifacts/publish",
    [string]$OutputRoot = "artifacts/release",
    [string]$InstallerRoot = "AudioPilot.Installer/bin",
    [string]$Version,
    [string]$Repository = "Haanuwaa/AudioPilot",
    [string]$SignedBuildRoot,
    [switch]$Clean,
    [switch]$AllowDirtySource,
    [string]$PublisherVerifier
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot 'lib/ReleaseDependencies.ps1')
. (Join-Path $PSScriptRoot 'lib/ReleaseSbom.ps1')

function Publish-StagedRelease {
    param([string]$StagingPath, [string]$DestinationPath, [switch]$ReplaceUnmanagedOutput)

    $lockPath = "$DestinationPath.package.lock"
    $lock = [IO.FileStream]::new($lockPath, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write, [IO.FileShare]::None, 1, [IO.FileOptions]::DeleteOnClose)
    $backup = "$StagingPath.previous"
    try {
        if ([IO.Directory]::Exists($DestinationPath)) {
            $destination = [IO.DirectoryInfo]::new($DestinationPath)
            if ($destination.Attributes -band [IO.FileAttributes]::ReparsePoint) {
                throw "Refusing to replace a linked release directory: $DestinationPath"
            }
            if (-not $ReplaceUnmanagedOutput -and -not [IO.File]::Exists((Join-Path $DestinationPath 'release-manifest.json')) -and
                @(Get-ChildItem -LiteralPath $DestinationPath -Force | Select-Object -First 1).Count -gt 0) {
                throw "The release directory contains unmanaged files. Use -Clean to replace it: $DestinationPath"
            }
            [IO.Directory]::Move($DestinationPath, $backup)
        }
        try {
            [IO.Directory]::Move($StagingPath, $DestinationPath)
        }
        catch {
            if ([IO.Directory]::Exists($backup)) {
                try { [IO.Directory]::Move($backup, $DestinationPath) }
                catch { throw "Release promotion and rollback failed. Previous release retained at '$backup'. $($_.Exception.Message)" }
            }
            throw
        }
        if ([IO.Directory]::Exists($backup)) {
            try { [IO.Directory]::Delete($backup, $true) }
            catch { Write-Warning "New release published. Previous output could not be removed from '$backup': $($_.Exception.Message)" }
        }
    }
    finally { $lock.Dispose() }
}

function Resolve-Version {
    param([string]$ExplicitVersion)

    if (-not [string]::IsNullOrWhiteSpace($ExplicitVersion)) {
        return $ExplicitVersion.Trim()
    }

    $versionPropsPath = Join-Path $PSScriptRoot "../Version.props"
    if (Test-Path $versionPropsPath) {
        try {
            [xml]$projXml = Get-Content -Path $versionPropsPath -Raw
            $fromVersion = $projXml.Project.PropertyGroup.AudioPilotVersion | Select-Object -First 1
            if (-not [string]::IsNullOrWhiteSpace($fromVersion)) {
                return $fromVersion.Trim()
            }
        }
        catch {
        }
    }

    return (Get-Date).ToString("yyyy.MM.dd-HHmm")
}

function Add-ArtifactRecord {
    param(
        [System.Collections.Generic.List[object]]$List,
        [System.Collections.Generic.List[string]]$Checksums,
        [string]$Path,
        [hashtable]$Metadata
    )

    $item = Get-Item -LiteralPath $Path
    $hash = Get-FileHash -LiteralPath $Path -Algorithm SHA256

    $record = [ordered]@{
        file = $item.Name
        sizeBytes = $item.Length
        sha256 = $hash.Hash.ToLowerInvariant()
    }

    foreach ($key in $Metadata.Keys) {
        $record[$key] = $Metadata[$key]
    }

    $List.Add([pscustomobject]$record)
    if ($null -ne $Checksums) {
        $Checksums.Add("$($hash.Hash.ToLowerInvariant()) *$($item.Name)")
    }
}

function Get-RelativePathSafe {
    param(
        [string]$BasePath,
        [string]$TargetPath
    )

    $baseUri = [Uri]((Resolve-Path -LiteralPath $BasePath).Path.TrimEnd('\') + '\')
    $targetUri = [Uri](Resolve-Path -LiteralPath $TargetPath).Path
    return $baseUri.MakeRelativeUri($targetUri).ToString()
}

function Resolve-GitExecutable {
    $gitCommand = Get-Command git.exe -ErrorAction SilentlyContinue
    if ($null -ne $gitCommand) {
        return $gitCommand.Source
    }

    $installRoots = @(
        [Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFiles),
        [Environment]::GetFolderPath([Environment+SpecialFolder]::ProgramFilesX86)
    ) | Where-Object { -not [string]::IsNullOrWhiteSpace($_) } | Select-Object -Unique

    foreach ($installRoot in $installRoots) {
        foreach ($relativePath in @("Git/cmd/git.exe", "Git/bin/git.exe")) {
            $candidate = Join-Path $installRoot $relativePath
            if (Test-Path -LiteralPath $candidate -PathType Leaf) {
                return $candidate
            }
        }
    }

    return $null
}

function Get-GitCommitMetadata {
    param([string]$RepoRoot)

    $gitExecutable = Resolve-GitExecutable
    $gitDirectory = Join-Path $RepoRoot ".git"
    if ([string]::IsNullOrWhiteSpace($gitExecutable)) {
        if (Test-Path -LiteralPath $gitDirectory) {
            throw "Git is required to capture release provenance for this repository, but git.exe could not be found."
        }

        return [ordered]@{
            commit = $null
            branch = $null
            tag = $null
            dirty = $null
        }
    }

    $commit = (& $gitExecutable -C $RepoRoot rev-parse HEAD 2>$null)
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($commit)) {
        throw "Unable to capture the Git commit for release provenance."
    }

    $branch = (& $gitExecutable -C $RepoRoot rev-parse --abbrev-ref HEAD 2>$null)
    if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($branch)) {
        throw "Unable to capture the Git branch for release provenance."
    }

    $tag = (& $gitExecutable -C $RepoRoot describe --tags --exact-match 2>$null)
    if ($LASTEXITCODE -ne 0) {
        $tag = $null
    }

    $status = (& $gitExecutable -C $RepoRoot status --porcelain 2>$null)
    if ($LASTEXITCODE -ne 0) {
        throw "Unable to capture the Git working-tree state for release provenance."
    }

    $dirty = @($status).Count -gt 0

    [ordered]@{
        commit = if ($commit) { "$commit".Trim() } else { $null }
        branch = if ($branch) { "$branch".Trim() } else { $null }
        tag = if ($tag) { "$tag".Trim() } else { $null }
        dirty = $dirty
    }
}

function Get-DotNetSdkVersion {
    $previousExitCode = Get-Variable LASTEXITCODE -Scope Global -ValueOnly -ErrorAction SilentlyContinue
    try {
        $version = (& dotnet --version 2>$null)
        if ($LASTEXITCODE -eq 0 -and -not [string]::IsNullOrWhiteSpace($version)) {
            return "$version".Trim()
        }
    }
    catch {
    }
    finally {
        $global:LASTEXITCODE = $previousExitCode
    }

    return $null
}

function Get-LockFileDependencyInventory {
    param([string]$RepoRoot)

    $byIdentity = [ordered]@{}
    $lockFiles = @(
        'AudioPilot/packages.lock.json',
        'AudioPilot.Core/packages.lock.json',
        'AudioPilot.Ui.Shared/packages.lock.json',
        'AudioPilot.WinRT/packages.lock.json',
        'AudioPilot.CliHost/packages.lock.json',
        'AudioPilot.Updater/packages.lock.json',
        'AudioPilot.Updater/Protocol/packages.lock.json',
        'AudioPilot.Updater/Ui/packages.lock.json',
        'AudioPilot.Installer/packages.lock.json',
        'AudioPilot.Tests/packages.lock.json'
    ) | ForEach-Object { Get-Item -LiteralPath (Join-Path $RepoRoot $_) } |
        Sort-Object FullName

    foreach ($lockFile in $lockFiles) {
        $lock = Get-Content -Path $lockFile.FullName -Raw | ConvertFrom-Json
        if ($null -eq $lock.dependencies) {
            continue
        }

        $projectPath = Get-RelativePathSafe -BasePath $RepoRoot -TargetPath (Split-Path -Parent $lockFile.FullName)
        foreach ($tfmProperty in $lock.dependencies.PSObject.Properties) {
            foreach ($dependencyProperty in $tfmProperty.Value.PSObject.Properties) {
                $dependencyName = [string]$dependencyProperty.Name
                $dependency = $dependencyProperty.Value
                $resolvedProperty = $dependency.PSObject.Properties["resolved"]
                if ($null -eq $resolvedProperty) {
                    continue
                }

                $resolvedVersion = [string]$resolvedProperty.Value
                if ([string]::IsNullOrWhiteSpace($resolvedVersion)) {
                    continue
                }

                $identity = "$dependencyName@$resolvedVersion"
                if (-not $byIdentity.Contains($identity)) {
                    $typeProperty = $dependency.PSObject.Properties["type"]
                    $contentHashProperty = $dependency.PSObject.Properties["contentHash"]
                    $byIdentity[$identity] = [ordered]@{
                        name = $dependencyName
                        version = $resolvedVersion
                        type = if ($null -ne $typeProperty) { [string]$typeProperty.Value } else { $null }
                        contentHash = if ($null -ne $contentHashProperty) { [string]$contentHashProperty.Value } else { $null }
                        packageUrl = "pkg:nuget/$dependencyName@$([Uri]::EscapeDataString($resolvedVersion))"
                        targetFrameworks = New-Object System.Collections.Generic.HashSet[string]
                        projects = New-Object System.Collections.Generic.HashSet[string]
                    }
                }

                [void]$byIdentity[$identity].targetFrameworks.Add([string]$tfmProperty.Name)
                [void]$byIdentity[$identity].projects.Add($projectPath)
            }
        }
    }

    foreach ($entry in $byIdentity.Values) {
        [pscustomobject][ordered]@{
            name = $entry.name
            version = $entry.version
            type = $entry.type
            contentHash = $entry.contentHash
            packageUrl = $entry.packageUrl
            targetFrameworks = @($entry.targetFrameworks | Sort-Object)
            projects = @($entry.projects | Sort-Object)
        }
    }
}

function Get-ProvenanceMaterial {
    param([string]$RepoRoot)

    $materialPaths = @(
        "Version.props",
        "Directory.Build.props",
        "Directory.Build.targets",
        "Directory.Packages.props",
        "global.json",
        "AudioPilot.sln",
        "AudioPilot/packages.lock.json",
        "AudioPilot.Core/packages.lock.json",
        "AudioPilot.Ui.Shared/packages.lock.json",
        "AudioPilot.WinRT/packages.lock.json",
        "AudioPilot.CliHost/packages.lock.json",
        "AudioPilot.Updater/packages.lock.json",
        "AudioPilot.Updater/Protocol/packages.lock.json",
        "AudioPilot.Updater/Ui/packages.lock.json",
        "AudioPilot.Updater/TufBridge/go.mod",
        "AudioPilot.Updater/TufBridge/go.sum",
        "AudioPilot.Updater/TufBridge/.go-version",
        "AudioPilot.Installer/packages.lock.json",
        "AudioPilot.Tests/packages.lock.json",
        'scripts/package-release.ps1',
        'scripts/lib/ReleaseDependencies.ps1',
        'scripts/lib/ReleaseArchive.ps1',
        'scripts/lib/PublisherVerification.ps1',
        'scripts/lib/InstallerSigning.ps1',
        'scripts/lib/StoreDraft.ps1',
        'scripts/lib/Msi.ps1',
        'scripts/lib/MsiPayload.ps1',
        'scripts/build-installer-custom-actions.ps1',
        'scripts/lib/ArtifactSigning.ps1',
        'scripts/lib/PortablePayloadManifest.ps1',
        'scripts/build-updater-packages.ps1',
        'scripts/publish-portable-profile.ps1',
        'packaging/README.template.txt',
        'packaging/updater/stable/update-policy.json',
        'packaging/updater/stable/update-publisher.cer',
        'scripts/validate-publish-payload.ps1'
    )
    $materialPaths += @(Get-ChildItem -LiteralPath (Join-Path $RepoRoot 'AudioPilot/Properties/PublishProfiles') -Filter '*.pubxml' |
        Where-Object BaseName -ne 'FolderProfile' |
        ForEach-Object { Get-RelativePathSafe -BasePath $RepoRoot -TargetPath $_.FullName })

    foreach ($relativePath in $materialPaths) {
        $path = Join-Path $RepoRoot $relativePath
        if (-not (Test-Path -LiteralPath $path)) {
            continue
        }

        $hash = Get-FileHash -LiteralPath $path -Algorithm SHA256
        [pscustomobject][ordered]@{
            path = $relativePath.Replace('\', '/')
            sha256 = $hash.Hash.ToLowerInvariant()
        }
    }
}

function Write-ReleaseProvenance {
    param(
        [string]$Path,
        [string]$Version,
        [string]$Repository,
        [string]$PublishRoot,
        [string]$OutputRoot,
        [object[]]$ArtifactRecords,
        [object[]]$Materials,
        [object]$GitMetadata
    )

    $subjects = foreach ($artifact in $ArtifactRecords) {
        $artifactTypeProperty = $artifact.PSObject.Properties["artifactType"]
        $installerTypeProperty = $artifact.PSObject.Properties["installerType"]
        $artifactType = if ($null -ne $artifactTypeProperty -and -not [string]::IsNullOrWhiteSpace([string]$artifactTypeProperty.Value)) {
            [string]$artifactTypeProperty.Value
        }
        elseif ($null -ne $installerTypeProperty -and -not [string]::IsNullOrWhiteSpace([string]$installerTypeProperty.Value)) {
            [string]$installerTypeProperty.Value
        }
        else {
            "release-package"
        }

        [ordered]@{
            name = [string]$artifact.file
            digest = [ordered]@{
                sha256 = [string]$artifact.sha256
            }
            sizeBytes = [long]$artifact.sizeBytes
            artifactType = $artifactType
        }
    }

    $githubRunUrl = if ($env:GITHUB_SERVER_URL -and $env:GITHUB_REPOSITORY -and $env:GITHUB_RUN_ID) {
        "$env:GITHUB_SERVER_URL/$env:GITHUB_REPOSITORY/actions/runs/$env:GITHUB_RUN_ID"
    }
    else {
        $null
    }

    $provenance = [ordered]@{
        schemaVersion = "AudioPilot.ReleaseProvenance.v1"
        app = "AudioPilot"
        version = $Version
        repository = $Repository
        generatedAtUtc = (Get-Date).ToUniversalTime().ToString("o")
        source = [ordered]@{
            git = $GitMetadata
        }
        build = [ordered]@{
            runner = if ($env:GITHUB_ACTIONS -eq "true") { "github-actions" } else { "local" }
            workflow = $env:GITHUB_WORKFLOW
            runId = $env:GITHUB_RUN_ID
            runAttempt = $env:GITHUB_RUN_ATTEMPT
            runUrl = $githubRunUrl
            actor = $env:GITHUB_ACTOR
            eventName = $env:GITHUB_EVENT_NAME
            ref = $env:GITHUB_REF
            sha = $env:GITHUB_SHA
            dotnetSdkVersion = Get-DotNetSdkVersion
            os = [System.Runtime.InteropServices.RuntimeInformation]::OSDescription
            processArchitecture = [System.Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString()
            packageScript = "scripts/package-release.ps1"
            publishRoot = $PublishRoot
            outputRoot = $OutputRoot
        }
        materials = @($Materials)
        subjects = @($subjects)
        verification = [ordered]@{
            checksumFile = "SHA256SUMS.txt"
            releaseManifest = "release-manifest.json"
            sbom = "AudioPilot-$Version-sbom.spdx.json"
        }
    }

    $provenance | ConvertTo-Json -Depth 10 | Set-Content -Path $Path -Encoding UTF8
}

function New-ReleaseZipPackage {
    [CmdletBinding(SupportsShouldProcess = $true)]
    param(
        [Parameter(Mandatory = $true)]
        [string]$SourceDirectory,

        [Parameter(Mandatory = $true)]
        [string]$DestinationPath
    )

    if (-not $PSCmdlet.ShouldProcess($DestinationPath, "Create ZIP package")) {
        return
    }

    Add-Type -AssemblyName System.IO.Compression.FileSystem

    if (Test-Path -LiteralPath $DestinationPath) {
        Remove-Item -LiteralPath $DestinationPath -Force
    }

    $files = @(Get-ChildItem -LiteralPath $SourceDirectory -Recurse -File | Sort-Object FullName)
    if ($files.Count -eq 0) {
        throw "Cannot package empty publish directory: $SourceDirectory"
    }

    $archive = [System.IO.Compression.ZipFile]::Open($DestinationPath, [System.IO.Compression.ZipArchiveMode]::Create)
    try {
        foreach ($file in $files) {
            $relativePath = [System.IO.Path]::GetRelativePath($SourceDirectory, $file.FullName).Replace('\', '/')
            $entryPath = "AudioPilot/$relativePath"
            [System.IO.Compression.ZipFileExtensions]::CreateEntryFromFile(
                $archive,
                $file.FullName,
                $entryPath,
                [System.IO.Compression.CompressionLevel]::SmallestSize) | Out-Null
        }
    }
    finally {
        $archive.Dispose()
    }
}

$repoRoot = Resolve-Path (Join-Path $PSScriptRoot "..")
$outputRootPath = [IO.Path]::GetFullPath($OutputRoot, $repoRoot.Path).TrimEnd([IO.Path]::DirectorySeparatorChar)
$artifactsRoot = [IO.Path]::GetFullPath((Join-Path $repoRoot 'artifacts'))
if (-not $outputRootPath.StartsWith($artifactsRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
    throw 'Release output must be a dedicated directory below the repository artifacts directory.'
}
$signedRoot = $null
if ($SignedBuildRoot) {
    if ([string]::IsNullOrWhiteSpace($PublisherVerifier)) { throw 'Signed packaging requires -PublisherVerifier built from trusted source.' }
    $PublisherVerifier = [IO.Path]::GetFullPath($PublisherVerifier, $repoRoot.Path)
    if (-not (Test-Path -LiteralPath $PublisherVerifier -PathType Leaf)) { throw 'Signed packaging requires -PublisherVerifier built from trusted source.' }
    $signedRoot = [IO.Path]::GetFullPath($SignedBuildRoot, $repoRoot.Path).TrimEnd([IO.Path]::DirectorySeparatorChar)
    if (-not $signedRoot.StartsWith($artifactsRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Signed build input must be a dedicated directory below the repository artifacts directory.'
    }
    for ($ancestor = [IO.DirectoryInfo]::new($signedRoot); $null -ne $ancestor; $ancestor = $ancestor.Parent) {
        if ($ancestor.Exists -and ($ancestor.Attributes -band [IO.FileAttributes]::ReparsePoint)) { throw 'Redirected signed build input.' }
    }
    $publishRootPath = $installerRootPath = $signedRoot
}
else {
    if ($PublisherVerifier) { throw '-PublisherVerifier requires -SignedBuildRoot.' }
    $publishRootPath = [IO.Path]::GetFullPath($PublishRoot, $repoRoot.Path)
    $installerRootPath = [IO.Path]::GetFullPath($InstallerRoot, $repoRoot.Path)
}
foreach ($inputRoot in @($publishRootPath, $installerRootPath)) {
    $inputRoot = $inputRoot.TrimEnd([IO.Path]::DirectorySeparatorChar)
    if ($outputRootPath.Equals($inputRoot, [StringComparison]::OrdinalIgnoreCase) -or
        $inputRoot.StartsWith($outputRootPath + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or
        $outputRootPath.StartsWith($inputRoot + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase)) {
        throw 'Release output must not overlap publish or installer inputs.'
    }
}
for ($directory = [IO.DirectoryInfo]::new($outputRootPath); $null -ne $directory; $directory = $directory.Parent) {
    if ($directory.Exists -and ($directory.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Release output must not follow directory links: $($directory.FullName)"
    }
}
$resolvedVersion = Resolve-Version -ExplicitVersion $Version
if ($resolvedVersion -notmatch '^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$') {
    throw 'Release version must use numeric SemVer core format (for example, 1.2.3).'
}
if ($Repository -cnotmatch '^[A-Za-z0-9_.-]+/[A-Za-z0-9_.-]+$') {
    throw "Repository must be in 'owner/name' format. Actual value: $Repository"
}
$repositoryParts = $Repository.Split('/')

if (-not (Test-Path -LiteralPath $publishRootPath -PathType Container)) {
    throw "Publish root not found: $publishRootPath"
}

$targets = @(
    @{ Profile = "FrameworkDependent-win-arm64"; Mode = "FrameworkDependent"; Rid = "win-arm64"; Source = "FrameworkDependent/win-arm64" },
    @{ Profile = "FrameworkDependent-win-x64";   Mode = "FrameworkDependent"; Rid = "win-x64";   Source = "FrameworkDependent/win-x64" },
    @{ Profile = "FrameworkDependent-win-x86";   Mode = "FrameworkDependent"; Rid = "win-x86";   Source = "FrameworkDependent/win-x86" },
    @{ Profile = "SelfContained-win-arm64";      Mode = "SelfContained";      Rid = "win-arm64"; Source = "SelfContained/win-arm64" },
    @{ Profile = "SelfContained-win-x64";        Mode = "SelfContained";      Rid = "win-x64";   Source = "SelfContained/win-x64" },
    @{ Profile = "SelfContained-win-x86";        Mode = "SelfContained";      Rid = "win-x86";   Source = "SelfContained/win-x86" }
)

$installerTargets = @(
    @{ Architecture = "x86"; Source = "x86/Release/AudioPilot-$resolvedVersion-x86.msi" },
    @{ Architecture = "x64"; Source = "x64/Release/AudioPilot-$resolvedVersion-x64.msi" },
    @{ Architecture = "arm64"; Source = "arm64/Release/AudioPilot-$resolvedVersion-arm64.msi" }
)
if ($signedRoot) {
    $build = Get-Content -LiteralPath (Join-Path $signedRoot 'update-build.json') -Raw | ConvertFrom-Json
    $sourceCommit = (& git -C $repoRoot rev-parse HEAD).Trim()
    if ($LASTEXITCODE -ne 0 -or $build.sourceDirty -or $build.sourceCommit -cne $sourceCommit -or
        $build.channel -cne 'stable' -or $build.publicLiveUpdates -isnot [bool] -or -not $build.publicLiveUpdates -or $build.packages.Count -ne 6) {
        throw 'Signed export requires a clean stable build of the current source and all six portable profiles.'
    }
    foreach ($target in $targets) {
        $records = @($build.packages | Where-Object { $_.version -ceq $resolvedVersion -and $_.profile -ceq $target.Profile -and $_.runtime -ceq $target.Rid -and $_.mode -ceq $target.Mode })
        if ($records.Count -ne 1) { throw 'Missing or duplicate signed build profile.' }
        $target.Source = "$resolvedVersion/$($target.Profile)/payload"
    }
    foreach ($target in $installerTargets) { $target.Source = "$resolvedVersion/SelfContained-win-$($target.Architecture)/AudioPilot-$resolvedVersion-win-$($target.Architecture).msi" }
}
foreach ($target in $targets) {
    $cliPath = Join-Path $publishRootPath "$($target.Source)/AudioPilot.Cli.exe"
    if (-not (Test-Path -LiteralPath $cliPath -PathType Leaf)) {
        throw "Expected publish input missing for '$($target.Profile)': $cliPath"
    }
}
foreach ($target in $installerTargets) {
    $msiPath = Join-Path $installerRootPath $target.Source
    if (-not (Test-Path -LiteralPath $msiPath -PathType Leaf)) {
        throw "Expected MSI input missing for '$($target.Architecture)': $msiPath"
    }
}
$OutputRoot = [IO.Path]::GetRelativePath($repoRoot.Path,$outputRootPath).Replace('\','/')
foreach ($inputName in @('PublishRoot','InstallerRoot')) {
    $inputPath = if ($inputName -eq 'PublishRoot') { $publishRootPath } else { $installerRootPath }
    $label = if ($inputPath.StartsWith($repoRoot.Path+[IO.Path]::DirectorySeparatorChar,[StringComparison]::OrdinalIgnoreCase)) {
        [IO.Path]::GetRelativePath($repoRoot.Path,$inputPath).Replace('\','/')
    } else { 'external build input' }
    Set-Variable -Name $inputName -Value $label
}
foreach ($target in $targets) {
    & (Join-Path $PSScriptRoot 'validate-publish-payload.ps1') -PublishDir (Join-Path $publishRootPath $target.Source) `
        -RuntimeIdentifier $target.Rid -Version $resolvedVersion -DeploymentMode $target.Mode -UpdateBootstrap:([bool]$SignedBuildRoot)
}
$lockDependencies = @(Get-LockFileDependencyInventory -RepoRoot $repoRoot)
$publishedDependencies = @(foreach ($target in $targets) {
    Get-AudioPilotPublishedDependencies -Directory (Join-Path $publishRootPath $target.Source) -Profile $target.Profile
})
$dependencyInventory = @(Get-AudioPilotReleaseDependencies -LockDependencies $lockDependencies -PublishedDependencies $publishedDependencies)
$gitMetadata = Get-GitCommitMetadata -RepoRoot $repoRoot
$provenanceMaterials = @(Get-ProvenanceMaterial -RepoRoot $repoRoot)
$wingetScriptPath = Join-Path $repoRoot 'packaging/winget/generate-winget-manifest.ps1'
if (-not (Test-Path -LiteralPath $wingetScriptPath -PathType Leaf)) { throw "Winget manifest generator not found: $wingetScriptPath" }
$releaseDestination = $outputRootPath
$outputRootPath = "$releaseDestination.staging-$([Guid]::NewGuid().ToString('N'))"
New-Item -ItemType Directory -Path $outputRootPath | Out-Null
try {
    $packages = New-Object System.Collections.Generic.List[object]
    $installers = New-Object System.Collections.Generic.List[object]
    $wingetManifests = New-Object System.Collections.Generic.List[object]
    $metadataArtifacts = New-Object System.Collections.Generic.List[object]
    $checksumLines = New-Object System.Collections.Generic.List[string]

    foreach ($target in $targets) {
        $sourceDir = Join-Path $publishRootPath $target.Source
        if (-not (Test-Path $sourceDir)) {
            throw "Expected publish output missing for profile '$($target.Profile)': $sourceDir"
        }

        $cliExePath = Join-Path $sourceDir "AudioPilot.Cli.exe"
        if (-not (Test-Path $cliExePath)) {
            throw "Expected CLI host executable missing for profile '$($target.Profile)': $cliExePath"
        }

        $zipFileName = "AudioPilot-$resolvedVersion-$($target.Profile).zip"
        $zipPath = Join-Path $outputRootPath $zipFileName
        if ($SignedBuildRoot) { Copy-Item -LiteralPath (Join-Path $signedRoot $zipFileName) -Destination $zipPath }
        else { New-ReleaseZipPackage -SourceDirectory $sourceDir -DestinationPath $zipPath }

        $packageRecord = @{
            profile = $target.Profile
            mode = $target.Mode
            runtimeIdentifier = $target.Rid
            packageFile = [IO.Path]::GetFileName($zipPath)
            cliHostExecutable = "AudioPilot.Cli.exe"
        }
        if ($SignedBuildRoot) { $packageRecord.layout = 'managed-portable' }

        Add-ArtifactRecord -List $packages -Checksums $checksumLines -Path $zipPath -Metadata $packageRecord

        Write-Output "Packaged $($target.Profile) -> $([IO.Path]::GetFileName($zipPath))"
    }

    foreach ($target in $installerTargets) {
        $sourcePath = Join-Path $installerRootPath $target.Source
        if (-not (Test-Path -LiteralPath $sourcePath)) {
            throw "Expected MSI output missing for architecture '$($target.Architecture)': $sourcePath"
        }

        $destinationPath = Join-Path $outputRootPath "AudioPilot-$resolvedVersion-$($target.Architecture).msi"
        Copy-Item -LiteralPath $sourcePath -Destination $destinationPath -Force

        Add-ArtifactRecord -List $installers -Checksums $checksumLines -Path $destinationPath -Metadata @{
            architecture = $target.Architecture
            installerFile = [IO.Path]::GetFileName($destinationPath)
            installerType = "msi"
        }

        Write-Output "Staged installer $($target.Architecture) -> $([IO.Path]::GetFileName($destinationPath))"
    }

    $wingetOutputRoot = Join-Path $outputRootPath "winget"

    & $wingetScriptPath `
        -Version $resolvedVersion `
        -RepositoryOwner $repositoryParts[0] `
        -RepositoryName $repositoryParts[1] `
        -OutputRoot $wingetOutputRoot `
        -X86InstallerPath (Join-Path $outputRootPath "AudioPilot-$resolvedVersion-x86.msi") `
        -X64InstallerPath (Join-Path $outputRootPath "AudioPilot-$resolvedVersion-x64.msi") `
        -Arm64InstallerPath (Join-Path $outputRootPath "AudioPilot-$resolvedVersion-arm64.msi")

    & (Join-Path $repoRoot "scripts/validate-winget-manifests.ps1") `
        -ManifestRoot $wingetOutputRoot `
        -ReleaseRoot $outputRootPath `
        -Version $resolvedVersion `
        -Repository $Repository

    $generatedWingetFiles = @(Get-ChildItem -Path $wingetOutputRoot -Recurse -File -Filter "*.yaml" | Sort-Object FullName)
    if ($generatedWingetFiles.Count -eq 0) {
        throw "No winget manifest files were generated in: $wingetOutputRoot"
    }

    foreach ($file in $generatedWingetFiles) {
        Add-ArtifactRecord -List $wingetManifests -Checksums $null -Path $file.FullName -Metadata @{
            manifestFile = $file.Name
            relativePath = Get-RelativePathSafe -BasePath $outputRootPath -TargetPath $file.FullName
            artifactType = "winget-manifest"
        }
    }

    $publicArtifactRecords = @($packages.ToArray()) + @($installers.ToArray())

    $sbomPath = Join-Path $outputRootPath "AudioPilot-$resolvedVersion-sbom.spdx.json"
    Write-ReleaseSbom `
        -Path $sbomPath `
        -Version $resolvedVersion `
        -Repository $Repository `
        -ArtifactRecords $publicArtifactRecords `
        -Dependencies $dependencyInventory
    Add-ArtifactRecord -List $metadataArtifacts -Checksums $checksumLines -Path $sbomPath -Metadata @{
        artifactType = "sbom"
        format = "SPDX-3.0.1"
    }
    Write-Output "Generated SBOM -> $([IO.Path]::GetFileName($sbomPath))"

    $provenancePath = Join-Path $outputRootPath "AudioPilot-$resolvedVersion-provenance.json"
    Write-ReleaseProvenance `
        -Path $provenancePath `
        -Version $resolvedVersion `
        -Repository $Repository `
        -PublishRoot $PublishRoot `
        -OutputRoot $OutputRoot `
        -ArtifactRecords $publicArtifactRecords `
        -Materials $provenanceMaterials `
        -GitMetadata $gitMetadata
    Add-ArtifactRecord -List $metadataArtifacts -Checksums $checksumLines -Path $provenancePath -Metadata @{
        artifactType = "provenance"
        format = "AudioPilot.ReleaseProvenance.v1"
    }
    Write-Output "Generated provenance -> $([IO.Path]::GetFileName($provenancePath))"

    $manifest = [ordered]@{
        app = "AudioPilot"
        version = $resolvedVersion
        generatedAtUtc = (Get-Date).ToUniversalTime().ToString("o")
        publishRoot = $PublishRoot
        outputRoot = $OutputRoot
        installerRoot = $InstallerRoot
        packageCount = $packages.Count
        installerCount = $installers.Count
        wingetManifestCount = $wingetManifests.Count
        metadataArtifactCount = $metadataArtifacts.Count
        packages = $packages
        installers = $installers
        wingetManifests = $wingetManifests
        metadataArtifacts = $metadataArtifacts
        dependencyCount = $dependencyInventory.Count
        dependencies = $dependencyInventory
    }

    $manifestPath = Join-Path $outputRootPath "release-manifest.json"
    $checksumsPath = Join-Path $outputRootPath "SHA256SUMS.txt"

    $manifest | ConvertTo-Json -Depth 6 | Set-Content -Path $manifestPath -Encoding UTF8
    $manifestHash = (Get-FileHash -LiteralPath $manifestPath -Algorithm SHA256).Hash.ToLowerInvariant()
    $checksumLines.Add("$manifestHash *release-manifest.json")
    $checksumLines | Set-Content -Path $checksumsPath -Encoding UTF8

    $verification = @{ ReleaseRoot = $outputRootPath; ExpectedCommit = $gitMetadata.commit; Repository = $Repository; AllowDirtySource = $AllowDirtySource }
    if ($signedRoot) {
        $verification.RequireSignedBootstrap = $true
        $verification.PublisherVerifier = $PublisherVerifier
    }
    & (Join-Path $PSScriptRoot 'validate-release-integrity.ps1') @verification
    Publish-StagedRelease -StagingPath $outputRootPath -DestinationPath $releaseDestination -ReplaceUnmanagedOutput:$Clean
}
finally {
    if ([IO.Directory]::Exists($outputRootPath)) {
        try { [IO.Directory]::Delete($outputRootPath, $true) }
        catch { Write-Warning "Staged release could not be removed from '$outputRootPath': $($_.Exception.Message)" }
    }
}

Write-Output ""
Write-Output "Release packaging complete."
Write-Output "Manifest:  $(Join-Path $releaseDestination 'release-manifest.json')"
Write-Output "Checksums: $(Join-Path $releaseDestination 'SHA256SUMS.txt')"
Write-Output "Packages:  $($packages.Count)"
