# Only for per-run BuildIsolationKey values. Persistent profiles own their own caches.
function Assert-AudioPilotBuildPath {
    param([Parameter(Mandatory)][string]$Path)
    $prefix = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..')) + [IO.Path]::DirectorySeparatorChar
    if (-not $Path.StartsWith($prefix, [StringComparison]::OrdinalIgnoreCase)) {
        throw "Build path outside the repository: $Path"
    }
    for ($current = $Path; $current; $current = [IO.Path]::GetDirectoryName($current)) {
        if (-not (Test-Path -LiteralPath $current -ErrorAction Stop)) { continue }
        if ((Get-Item -LiteralPath $current -Force -ErrorAction Stop).Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Refusing to follow a linked build path: $current"
        }
    }
}

function Get-AudioPilotBuildScratch {
    param(
        [Parameter(Mandatory)][string[]]$Projects,
        [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9-]+-[a-f0-9]{32}$')][string]$BuildKey
    )
    # Capture the graph before restore. Cleanup must not depend on project files still being readable.
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $paths = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $queue = [Collections.Generic.Queue[string]]::new()
    foreach ($project in $Projects) { $queue.Enqueue((Resolve-Path -LiteralPath $project -ErrorAction Stop).Path) }
    while ($queue.Count) {
        $project = $queue.Dequeue()
        if (-not $seen.Add($project)) { continue }
        Assert-AudioPilotBuildPath $project
        $directory = [IO.Path]::GetDirectoryName($project)
        foreach ($kind in 'bin','obj') {
            $path = Join-Path $directory "$kind/isolated/$BuildKey"
            if (-not $paths.Add($path)) { continue }
            Assert-AudioPilotBuildPath $path
            if (Test-Path -LiteralPath $path -ErrorAction Stop) { throw "Build scratch already exists: $path" }
        }
        [xml]$definition = Get-Content -LiteralPath $project -Raw -ErrorAction Stop
        foreach ($reference in $definition.SelectNodes('//*[local-name()="ProjectReference"]/@Include')) {
            $queue.Enqueue([IO.Path]::GetFullPath($reference.Value, $directory))
        }
    }
    $paths
}

function Remove-AudioPilotBuildScratch {
    param([Parameter(Mandatory)][string[]]$Paths)
    foreach ($path in $Paths) {
        try {
            $full = [IO.Path]::GetFullPath($path)
            if ($full -notmatch '[/\\](bin|obj)[/\\]isolated[/\\][A-Za-z0-9-]+-[a-f0-9]{32}$' -and
                $full -notmatch '[/\\]artifacts[/\\].*run-[a-f0-9]{32}[/\\](r2r-off|r2r-on|session-data)$') {
                throw "Unexpected build cleanup target: $full"
            }
            if (-not (Test-Path -LiteralPath $full -PathType Container -ErrorAction Stop)) { continue }
            Assert-AudioPilotBuildPath $full
            if (Get-ChildItem -LiteralPath $full -Recurse -Force -Attributes ReparsePoint -ErrorAction Stop | Select-Object -First 1) {
                throw "Refusing to remove linked contents in $full"
            }
            Remove-Item -LiteralPath $full -Recurse -Force -ErrorAction Stop
        }
        catch { Write-Warning "Build scratch cleanup skipped: $($_.Exception.Message)" }
    }
}
