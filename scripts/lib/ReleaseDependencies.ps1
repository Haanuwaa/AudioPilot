function Get-AudioPilotEmbeddedModel {
    param([Parameter(Mandatory)][string]$AssemblyPath, [Parameter(Mandatory)][string]$Profile)

    # Custom builds may omit the model. Every release profile needs exactly one
    # pinned resource, independently of the dependency list supplied with it.
    if (-not [IO.File]::Exists($AssemblyPath)) { throw "Missing desktop assembly for release profile $Profile." }
    $stream = [IO.File]::OpenRead($AssemblyPath)
    try {
        $pe = [Reflection.PortableExecutable.PEReader]::new($stream)
        try {
            $metadata = [Reflection.Metadata.PEReaderExtensions]::GetMetadataReader($pe)
            $found = $false
            foreach ($handle in $metadata.ManifestResources) {
                $entry = $metadata.GetManifestResource($handle)
                if (-not [string]::Equals($metadata.GetString($entry.Name), 'AudioPilot.SileroV6.3', [StringComparison]::Ordinal)) { continue }
                if ($found) { throw "Duplicate embedded speech model for release profile $Profile." }
                $found = $true
                $area = $pe.PEHeaders.CorHeader.ResourcesDirectory
                if (-not $entry.Implementation.IsNil -or $entry.Offset + 4 + 1250932 -gt $area.Size) { throw 'Invalid embedded speech resource.' }
                $reader = $pe.GetSectionData($area.RelativeVirtualAddress).GetReader([int]$entry.Offset, 4 + 1250932)
                if ($reader.ReadInt32() -ne 1250932 -or
                    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($reader.ReadBytes(1250932))) -cne '59892301A48E373121FF29EF512598B4E5FF7EBBA1A461E05D490FB3C21B354B') {
                    throw 'The embedded speech model differs from the pinned release.'
                }
            }
            if (-not $found) { throw "Missing embedded speech model for release profile $Profile." }
            [pscustomobject]@{
                name = 'snakers4/silero-vad'; version = 'v6.3'; type = 'SpeechModel'
                packageUrl = 'pkg:github/snakers4/silero-vad@v6.3'; profile = $Profile
            }
        } finally { $pe.Dispose() }
    } finally { $stream.Dispose() }
}

function Get-AudioPilotPublishedDependencies {
    param([Parameter(Mandatory)][string]$Directory, [Parameter(Mandatory)][string]$Profile)

    $dependencies = [Collections.Generic.Dictionary[string, object]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($entry in @('AudioPilot', 'AudioPilot.Cli', 'AudioPilot.Updater')) {
        $depsPath = Join-Path $Directory "$entry.deps.json"
        if ($entry -eq 'AudioPilot.Updater' -and -not (Test-Path -LiteralPath $depsPath)) { continue }
        $deps = Get-Content -LiteralPath $depsPath -Raw | ConvertFrom-Json -AsHashtable
        $target = $deps.targets[$deps.runtimeTarget.name]
        foreach ($identity in $deps.libraries.Keys) {
            $library = $deps.libraries[$identity]
            if ($library.type -notin @('package', 'runtimepack') -or -not $target.Contains($identity)) { continue }
            $assets = $target[$identity]
            $hasAssets = $false
            foreach ($kind in @('runtime', 'native', 'resources')) {
                if ($assets.Contains($kind) -and @($assets[$kind].Keys | Where-Object { -not $_.EndsWith('/_._') }).Count) { $hasAssets = $true }
            }
            if (-not $hasAssets) { continue }
            $name, $version = $identity -split '/', 2
            if ($library.type -eq 'runtimepack') { $name = $name -replace '^runtimepack\.', '' }
            $key = "$name@$version"
            $dependencies[$key] = [pscustomobject]@{
                name = $name; version = $version; type = $library.type
                packageUrl = "pkg:nuget/$name@$([Uri]::EscapeDataString($version))"
                profile = $Profile
            }
        }
    }
    $desktop = Join-Path $Directory 'AudioPilot.dll'
    Get-AudioPilotEmbeddedModel -AssemblyPath $desktop -Profile $Profile
    $dependencies.Values | Sort-Object name, version
    $goInfo = Join-Path $Directory 'updater-build-info.txt'
    if (Test-Path -LiteralPath $goInfo) {
        foreach ($line in Get-Content -LiteralPath $goInfo) {
            if ($line -cmatch '^\s*dep\s+(\S+)\s+(v\S+)\s+') {
                [pscustomobject]@{name=$Matches[1];version=$Matches[2];packageUrl="pkg:golang/$($Matches[1])@$([Uri]::EscapeDataString($Matches[2]))";type='GoModule';profile=$Profile}
            }
        }
    }
}

function Get-AudioPilotReleaseDependencies {
    param([object[]]$LockDependencies, [object[]]$PublishedDependencies)

    $inventory = [Collections.Generic.Dictionary[string, object]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($dependency in $LockDependencies) {
        $scope = if (@($dependency.projects | Where-Object { $_ -ne 'AudioPilot.Tests' }).Count) { 'build' } else { 'test' }
        $inventory["$($dependency.name)@$($dependency.version)"] = [pscustomobject]@{
            name = $dependency.name; version = $dependency.version; type = $dependency.type
            packageUrl = $dependency.packageUrl; projects = @($dependency.projects); scope = $scope
            profiles = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        }
    }
    foreach ($dependency in $PublishedDependencies) {
        $key = "$($dependency.name)@$($dependency.version)"
        if (-not $inventory.ContainsKey($key)) {
            $inventory[$key] = [pscustomobject]@{
                name = $dependency.name; version = $dependency.version; type = $dependency.type
                packageUrl = $dependency.packageUrl; projects = @(); scope = 'runtime'
                profiles = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
            }
        }
        $inventory[$key].scope = 'runtime'
        [void]$inventory[$key].profiles.Add($dependency.profile)
    }
    foreach ($dependency in ($inventory.Values | Sort-Object name, version)) {
        [pscustomobject]@{
            name = $dependency.name; version = $dependency.version; type = $dependency.type
            packageUrl = $dependency.packageUrl; projects = $dependency.projects; scope = $dependency.scope
            profiles = @($dependency.profiles | Sort-Object)
        }
    }
}
