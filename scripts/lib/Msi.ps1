. (Join-Path $PSScriptRoot 'MsiPayload.ps1')
. (Join-Path $PSScriptRoot 'ReleaseArchive.ps1')

function Assert-AudioPilotMsiSmokeDirectory {
    param([Parameter(Mandatory)][string]$Path, [switch]$AllowOwnershipMarker, [switch]$AllowSmokeSentinel)

    # A missing leaf can still resolve through a junction in its parent path.
    $directory = [IO.DirectoryInfo]::new($Path)
    for ($item = $directory; $null -ne $item; $item = $item.Parent) {
        if (-not (Test-Path -LiteralPath $item.FullName -ErrorAction Stop)) { continue }
        $entry = Get-Item -LiteralPath $item.FullName -Force -ErrorAction Stop
        if (-not $entry.PSIsContainer -or ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Refusing MSI smoke test on a file or redirected path: $Path. Use a disposable test account."
        }
    }
    if (-not $directory.Exists) { return }
    foreach ($entry in $directory.EnumerateFileSystemInfos()) {
        # Preserving uninstalls leave the hidden marker between cases on the same CI runner.
        if (-not ($entry.Attributes -band ([IO.FileAttributes]::Directory -bor [IO.FileAttributes]::ReparsePoint))) {
            if ($AllowOwnershipMarker -and $entry.Name -ceq '.audiopilot-data-owner') { continue }
            if ($AllowSmokeSentinel -and $entry.Name -ceq 'smoke-user-data.txt') { continue }
        }
        throw "Refusing MSI smoke test on a nonempty directory: $Path. Use a disposable test account with fresh directories."
    }
}

function Get-AudioPilotMsiLaunchMessage {
    param([Parameter(Mandatory)][string]$Path,
        [Parameter(Mandatory)][ValidateSet('WIX_DOWNGRADE_DETECTED', 'AUDIOPILOT_SAME_VERSION_DETECTED')][string]$Property)
    $rules = @(Invoke-AudioPilotMsiQuery -Path $Path -Query 'SELECT `Condition`, `Description` FROM `LaunchCondition`' -Columns @('Condition', 'Description') |
        Where-Object { $_.Condition -match "\b$Property\b" })
    if ($rules.Count -ne 1 -or [string]::IsNullOrWhiteSpace($rules[0].Description)) {
        throw "Expected one launch condition message for $Property in $Path."
    }
    return $rules[0].Description.Replace('[ProductName]', (Get-AudioPilotMsiProperty -Path $Path -PropertyName ProductName))
}

function Get-AudioPilotMsiSmokeResources {
    param([Parameter(Mandatory)][string]$Path)
    $resources = @{}
    $shortcuts = @(Invoke-AudioPilotMsiQuery -Path $Path -Query 'SELECT `Shortcut`, `Name` FROM `Shortcut`' -Columns @('Id', 'Name'))
    foreach ($id in @('UninstallShortcut', 'CleanUninstallShortcut')) {
        $row = @($shortcuts | Where-Object Id -ceq $id)
        if ($row.Count -ne 1) { throw "Missing $id in $Path." }
        $name = ($row[0].Name -split '\|')[-1]
        if ([string]::IsNullOrWhiteSpace($name) -or $name.IndexOfAny([IO.Path]::GetInvalidFileNameChars()) -ge 0) {
            throw "Invalid $id name in $Path."
        }
        $resources[$id] = "$name.lnk"
    }
    $folderError = @(Invoke-AudioPilotMsiQuery -Path $Path -Query 'SELECT `Message` FROM `Error` WHERE `Error` = 25001' -Columns @('Message'))
    if ($folderError.Count -ne 1 -or [string]::IsNullOrWhiteSpace($folderError[0].Message)) {
        throw 'The native data folder validation error must have a localized message.'
    }
    $resources.InvalidDataFolder = $folderError[0].Message
    $resources.SameVersion = Get-AudioPilotMsiLaunchMessage -Path $Path -Property AUDIOPILOT_SAME_VERSION_DETECTED
    return $resources
}

function Assert-AudioPilotMsiIdentity {
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string]$Version,
        [Parameter(Mandatory)][ValidateSet('x86', 'x64', 'arm64')][string]$Architecture)
    $actualVersion = Get-AudioPilotMsiProperty -Path $Path -PropertyName 'ProductVersion'
    if ($actualVersion -cne $Version) { throw "MSI ProductVersion '$actualVersion' does not match expected version '$Version': $Path" }
    $template = (Get-AudioPilotMsiSummaryProperty -Path $Path -PropertyId 7) -split ';', 2
    $expected = if ($Architecture -eq 'x86') { 'Intel' } else { $Architecture }
    if (-not $template[0].Equals($expected, [StringComparison]::OrdinalIgnoreCase)) {
        throw "MSI summary architecture '$($template[0])' does not match expected architecture '$Architecture': $Path"
    }
}

function Assert-AudioPilotMsiComponentBitness {
    param([Parameter(Mandatory)][string[]]$Paths)
    $bitness = [Collections.Generic.Dictionary[string, bool]]::new([StringComparer]::OrdinalIgnoreCase)
    foreach ($path in $Paths) {
        foreach ($component in @(Invoke-AudioPilotMsiQuery -Path $path -Query 'SELECT `ComponentId`, `Attributes` FROM `Component`' -Columns @('Guid', 'Attributes'))) {
            if ([string]::IsNullOrWhiteSpace($component.Guid)) { continue }
            $is64Bit = ([int]$component.Attributes -band 256) -ne 0
            if ($bitness.ContainsKey($component.Guid) -and $bitness[$component.Guid] -ne $is64Bit) {
                throw "MSI component GUID is shared across 32-bit and 64-bit packages: $($component.Guid)"
            }
            $bitness[$component.Guid] = $is64Bit
        }
    }
}

function Get-AudioPilotMsiBrowserFiles {
    'AudioPilot.BrowserHost.exe', 'AudioPilot.BrowserHost.dll', 'AudioPilot.BrowserHost.deps.json',
    'AudioPilot.BrowserHost.runtimeconfig.json', 'audiopilot.chromium.json', 'audiopilot.gecko.json'
}

function Assert-AudioPilotMsiBrowserPayload {
    param([hashtable]$Extracted, [string]$Architecture, [string]$Version, [scriptblock]$VerifyBrowserBinaries)
    foreach ($name in 'audiopilot.chromium.json', 'audiopilot.gecko.json') {
        $reference = Join-Path $PSScriptRoot "../../AudioPilot.BrowserHost/$name"
        if ((Get-FileHash -LiteralPath $reference).Hash -cne (Get-FileHash -LiteralPath $Extracted[$name]).Hash) {
            throw "Unexpected MSI native messaging manifest: $name"
        }
    }
    $deps = Get-Content -LiteralPath $Extracted['AudioPilot.BrowserHost.deps.json'] -Raw | ConvertFrom-Json -AsHashtable
    $target = $deps.runtimeTarget.name
    $config = (Get-Content -LiteralPath $Extracted['AudioPilot.BrowserHost.runtimeconfig.json'] -Raw | ConvertFrom-Json).runtimeOptions
    $desktop = (Get-Content -LiteralPath $Extracted['AudioPilot.runtimeconfig.json'] -Raw | ConvertFrom-Json).runtimeOptions
    $runtime = @($desktop.includedFrameworks | Where-Object name -CEQ 'Microsoft.NETCore.App')
    if ($config.tfm -cne $desktop.tfm -or $runtime.Count -ne 1 -or $config.includedFrameworks.Count -ne 1 -or
        $config.includedFrameworks[0].name -cne $runtime[0].name -or $config.includedFrameworks[0].version -cne $runtime[0].version -or
        !$target.EndsWith("/win-$Architecture", [StringComparison]::Ordinal) -or
        !$deps.targets[$target]["AudioPilot.BrowserHost/$Version"].runtime.Contains('AudioPilot.BrowserHost.dll')) {
        throw 'MSI browser companion runtime differs from the desktop build.'
    }
    # Cabinet identifiers have no extension. Restore the real names for Authenticode.
    $binaries = foreach ($name in 'AudioPilot.BrowserHost.exe', 'AudioPilot.BrowserHost.dll') {
        $file = $Extracted[$name]
        $info = [Diagnostics.FileVersionInfo]::GetVersionInfo($file)
        if ($info.OriginalFilename -cne 'AudioPilot.BrowserHost.dll' -or $info.FileVersion -cne "$Version.0") {
            throw "Unexpected MSI browser companion identity: $name"
        }
        $destination = Join-Path ([IO.Path]::GetDirectoryName($file)) $name
        if ($file -cne $destination) { [IO.File]::Move($file, $destination) }
        $destination
    }
    $stream = [IO.File]::OpenRead($binaries[0])
    try {
        $reader = [Reflection.PortableExecutable.PEReader]::new($stream)
        try {
            if ($reader.PEHeaders.CoffHeader.Machine.ToString() -cne @{x64='Amd64'; x86='I386'; arm64='Arm64'}[$Architecture]) {
                throw 'MSI browser companion architecture mismatch.'
            }
        } finally { $reader.Dispose() }
    } finally { $stream.Dispose() }
    if ($VerifyBrowserBinaries) { & $VerifyBrowserBinaries $binaries }
}

function Assert-AudioPilotMsiPayload {
    param([Parameter(Mandatory)][string]$Path, [Parameter(Mandatory)][string]$PublishArchive, [switch]$FlatArchive,
        [ValidateSet('x86','x64','arm64')][string]$BrowserArchitecture, [scriptblock]$VerifyBrowserBinaries,
        [scriptblock]$VerifyInstallerActions)
    $browserFiles = @(if ($BrowserArchitecture) { Get-AudioPilotMsiBrowserFiles })
    $directories = @{}
    foreach ($row in @(Invoke-AudioPilotMsiQuery -Path $Path -Query 'SELECT `Directory`, `Directory_Parent`, `DefaultDir` FROM `Directory`' -Columns @('Directory', 'Parent', 'Name'))) { $directories[$row.Directory] = $row }
    $components = @{}
    foreach ($row in @(Invoke-AudioPilotMsiQuery -Path $Path -Query 'SELECT `Component`, `Directory_` FROM `Component`' -Columns @('Component', 'Directory'))) { $components[$row.Component] = $row.Directory }
    $files = @{}
    $fileIds = [Collections.Generic.Dictionary[string, string]]::new([StringComparer]::Ordinal)
    foreach ($row in @(Invoke-AudioPilotMsiQuery -Path $Path -Query 'SELECT `File`, `Component_`, `FileName`, `FileSize` FROM `File`' -Columns @('Id', 'Component', 'Name', 'Size'))) {
        $relative = ($row.Name -split '\|')[-1]
        $directory = $components[$row.Component]
        $visited = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        while ($directory -cne 'INSTALLFOLDER') {
            if (-not $directories.ContainsKey($directory) -or -not $visited.Add($directory)) { throw 'MSI payload file is outside INSTALLFOLDER or has a cyclic directory path.' }
            $folder = $directories[$directory]
            $name = (($folder.Name -split ':')[0] -split '\|')[-1]
            if ($name -ne '.') { $relative = "$name/$relative" }
            $directory = $folder.Parent
        }
        if ($files.ContainsKey($relative)) { throw "MSI contains duplicate payload path: $relative" }
        if (($row.Component -ceq 'BrowserHostComponent') -ne ($relative -cin $browserFiles)) {
            throw "Unexpected browser companion component or path: $relative"
        }
        $files[$relative] = [long]$row.Size
        $fileIds.Add($row.Id, $relative)
    }
    $temporary = Join-Path ([IO.Path]::GetTempPath()) ("AudioPilot-MsiPayload-" + [Guid]::NewGuid().ToString("N"))
    $archive = [IO.Compression.ZipFile]::OpenRead($PublishArchive)
    try {
        $layout = if ($FlatArchive) { @{Prefix='';Managed=$false} } else { Get-AudioPilotReleaseArchiveLayout $archive }
        $entries = @($archive.Entries | Where-Object { $_.Name -ne '' -and $_.FullName.StartsWith($layout.Prefix,[StringComparison]::Ordinal) -and
            (-not $layout.Managed -or $_.FullName -cne ($layout.Prefix+'.updater-owned.json')) })
        foreach ($name in $browserFiles) {
            if (!$files.ContainsKey($name)) { throw "Missing MSI browser companion file: $name" }
        }
        if ($entries.Count + $browserFiles.Count -ne $files.Count) { throw 'MSI payload file count differs from its self-contained release archive.' }
        $archivePaths = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        $extracted = Expand-AudioPilotMsiPayload -Path $Path -Destination $temporary -FileIds $fileIds -FileSizes $files
        foreach ($entry in $entries) {
            $relative = $entry.FullName.Substring($layout.Prefix.Length)
            if ([IO.Path]::GetFileName($relative) -in $browserFiles) { throw 'MSI-only browser companion in portable archive.' }
            if (-not $archivePaths.Add($relative)) { throw 'Portable archive contains a duplicate payload path.' }
            if (-not $files.ContainsKey($relative) -or $files[$relative] -ne $entry.Length) { throw "MSI payload differs from the self-contained release archive: $relative" }
            $stream = $entry.Open()
            try { $archiveHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream)) }
            finally { $stream.Dispose() }
            if (-not $extracted.ContainsKey($relative) -or (Get-FileHash -LiteralPath $extracted[$relative] -Algorithm SHA256).Hash -cne $archiveHash) {
                throw "MSI payload content differs from the self-contained release archive: $relative"
            }
        }
        if ($BrowserArchitecture) {
            $version = Get-AudioPilotMsiProperty -Path $Path -PropertyName ProductVersion
            Assert-AudioPilotMsiBrowserPayload $extracted $BrowserArchitecture $version $VerifyBrowserBinaries
        }
        if ($VerifyInstallerActions) {
            # This DLL is an MSI Binary stream, outside the cabinet compared above.
            $action = Join-Path $temporary 'AudioPilot.Installer.Actions.dll'
            [AudioPilot.Packaging.MsiCabinetReader]::Export([IO.Path]::GetFullPath($Path), 'Binary.AudioPilotInstallerActions', $action)
            & $VerifyInstallerActions $action
        }
    }
    finally {
        $archive.Dispose()
        if (Test-Path -LiteralPath $temporary) {
            $resolved = (Resolve-Path -LiteralPath $temporary).Path
            $tempRoot = [IO.Path]::GetFullPath([IO.Path]::GetTempPath()).TrimEnd('\') + '\'
            $cleanupItems = @(Get-Item -LiteralPath $resolved) + @(Get-ChildItem -LiteralPath $resolved -Recurse -Force)
            if (-not $resolved.StartsWith($tempRoot, [StringComparison]::OrdinalIgnoreCase) -or
                @($cleanupItems | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }).Count) {
                throw 'Unsafe MSI payload cleanup path.'
            }
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
}

function Invoke-AudioPilotMsiQuery {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Path,

        [Parameter(Mandatory = $true)]
        [string]$Query,

        [Parameter(Mandatory = $true)]
        [string[]]$Columns
    )

    $installer = New-Object -ComObject WindowsInstaller.Installer
    $database = $null
    $view = $null
    try {
        $database = $installer.GetType().InvokeMember("OpenDatabase", "InvokeMethod", $null, $installer, @($Path, 0))
        try {
            $view = $database.GetType().InvokeMember("OpenView", "InvokeMethod", $null, $database, @($Query))
        }
        catch {
            return @()
        }

        $rows = [Collections.Generic.List[object]]::new()
        $view.GetType().InvokeMember("Execute", "InvokeMethod", $null, $view, $null) | Out-Null

        while ($true) {
            $record = $view.GetType().InvokeMember("Fetch", "InvokeMethod", $null, $view, $null)
            if ($null -eq $record) {
                break
            }

            try {
                $row = [ordered]@{}
                for ($index = 0; $index -lt $Columns.Count; $index++) {
                    $row[$Columns[$index]] = $record.StringData($index + 1)
                }
                $rows.Add([pscustomobject]$row)
            }
            finally {
                [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($record)
            }
        }
        return $rows.ToArray()
    }
    finally {
        if ($null -ne $view) {
            try {
                $view.GetType().InvokeMember("Close", "InvokeMethod", $null, $view, $null) | Out-Null
            }
            catch {
            }
            [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($view)
        }
        if ($null -ne $database) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($database) }
        [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($installer)
    }
}

function Get-AudioPilotMsiProperty {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Path,

        [Parameter(Mandatory = $true)]
        [string]$PropertyName,

        [switch]$AllowMissing
    )

    if ($PropertyName -notmatch '^[A-Za-z0-9_]+$') {
        throw "MSI property name contains unsupported characters: $PropertyName"
    }

    $rows = @(Invoke-AudioPilotMsiQuery `
            -Path $Path `
            -Query "SELECT ``Value`` FROM ``Property`` WHERE ``Property``='$PropertyName'" `
            -Columns @("Value"))

    if ($rows.Count -eq 0) {
        if ($AllowMissing) {
            return $null
        }

        throw "MSI property '$PropertyName' was not found in '$Path'."
    }

    return [string]$rows[0].Value
}

function Get-AudioPilotMsiSummaryProperty {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Path,

        [Parameter(Mandatory = $true)]
        [ValidateRange(1, 19)]
        [int]$PropertyId
    )

    $installer = New-Object -ComObject WindowsInstaller.Installer
    $database = $null
    $summary = $null
    try {
        $database = $installer.GetType().InvokeMember("OpenDatabase", "InvokeMethod", $null, $installer, @($Path, 0))
        $summary = $database.GetType().InvokeMember("SummaryInformation", "GetProperty", $null, $database, @(0))
        return [string]$summary.GetType().InvokeMember("Property", "GetProperty", $null, $summary, @($PropertyId))
    }
    finally {
        if ($null -ne $summary) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($summary) }
        if ($null -ne $database) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($database) }
        [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($installer)
    }
}

function Test-AudioPilotMsiQueryHasRows {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Path,

        [Parameter(Mandatory = $true)]
        [string]$Query
    )

    $rows = @(Invoke-AudioPilotMsiQuery -Path $Path -Query $Query -Columns @("Value"))
    return $rows.Count -gt 0
}

function Get-AudioPilotMsiWildcardRemoveFileRows {
    param(
        [Parameter(Mandatory = $true)]
        [string]$Path
    )

    return @(Invoke-AudioPilotMsiQuery `
            -Path $Path `
            -Query "SELECT ``FileKey``, ``DirProperty`` FROM ``RemoveFile`` WHERE ``FileName``='*'" `
            -Columns @("FileKey", "DirProperty"))
}
