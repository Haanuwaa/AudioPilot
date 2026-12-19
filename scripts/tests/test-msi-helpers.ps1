param([string]$InstallerPath)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../lib/Msi.ps1')

$testRoot = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot "../../artifacts/testresults/msi-helpers/$([Guid]::NewGuid().ToString('N'))"))
New-Item -ItemType Directory -Path $testRoot -Force | Out-Null
$fixturePath = [IO.Path]::GetFullPath((Join-Path $testRoot 'fixture.msi'))
$installer = New-Object -ComObject WindowsInstaller.Installer
$database = $null
$summary = $null
try {
    $database = $installer.GetType().InvokeMember('OpenDatabase', 'InvokeMethod', $null, $installer, @($fixturePath, 3))
    foreach ($sql in @(
        'CREATE TABLE `Property` (`Property` CHAR(72) NOT NULL, `Value` CHAR(0) LOCALIZABLE PRIMARY KEY `Property`)',
        "INSERT INTO ``Property`` (``Property``, ``Value``) VALUES ('Probe', 'expected')",
        "INSERT INTO ``Property`` (``Property``, ``Value``) VALUES ('ProductName', 'AudioPilot')",
        'CREATE TABLE `Shortcut` (`Shortcut` CHAR(72) NOT NULL, `Name` CHAR(255) NOT NULL PRIMARY KEY `Shortcut`)',
        "INSERT INTO ``Shortcut`` (``Shortcut``, ``Name``) VALUES ('UninstallShortcut', 'SHORT|Desinstalar AudioPilot')",
        "INSERT INTO ``Shortcut`` (``Shortcut``, ``Name``) VALUES ('CleanUninstallShortcut', 'Eliminar')",
        'CREATE TABLE `LaunchCondition` (`Condition` CHAR(255) NOT NULL, `Description` CHAR(255) NOT NULL PRIMARY KEY `Condition`)',
        "INSERT INTO ``LaunchCondition`` (``Condition``, ``Description``) VALUES ('NOT WIX_DOWNGRADE_DETECTED', 'Anterior: [ProductName].')",
        "INSERT INTO ``LaunchCondition`` (``Condition``, ``Description``) VALUES ('Installed OR NOT AUDIOPILOT_SAME_VERSION_DETECTED', 'Igual: [ProductName].')",
        'CREATE TABLE `Error` (`Error` SHORT NOT NULL, `Message` CHAR(255) NOT NULL PRIMARY KEY `Error`)',
        "INSERT INTO ``Error`` (``Error``, ``Message``) VALUES (25001, 'Carpeta no permitida.')",
        'CREATE TABLE `Component` (`Component` CHAR(72) NOT NULL, `ComponentId` CHAR(38) NOT NULL, `Attributes` SHORT NOT NULL PRIMARY KEY `Component`)',
        "INSERT INTO ``Component`` (``Component``, ``ComponentId``, ``Attributes``) VALUES ('Probe', '{B523FBB9-F66F-4919-939D-01A5E16FC979}', 256)"
    )) {
        $view = $database.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $database, @($sql))
        try {
            $view.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $view, $null) | Out-Null
        }
        finally {
            $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null) | Out-Null
            [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($view)
        }
    }
    $summary = $database.GetType().InvokeMember('SummaryInformation', 'GetProperty', $null, $database, @(1))
    $summary.GetType().InvokeMember('Property', 'SetProperty', $null, $summary, @(7, 'x64;1033')) | Out-Null
    $summary.GetType().InvokeMember('Persist', 'InvokeMethod', $null, $summary, $null) | Out-Null
    $database.GetType().InvokeMember('Commit', 'InvokeMethod', $null, $database, $null) | Out-Null
}
finally {
    if ($null -ne $summary) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($summary) }
    if ($null -ne $database) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($database) }
    [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($installer)
}

$cases = @(
    @{ Name = 'smoke-profile-preflight'; Run = {
        $root = Join-Path $testRoot 'profile with spaces'
        Assert-AudioPilotMsiSmokeDirectory -Path $root
        New-Item -ItemType Directory -Path $root | Out-Null
        Assert-AudioPilotMsiSmokeDirectory -Path $root
        $marker = Join-Path $root '.audiopilot-data-owner'
        [IO.File]::WriteAllText($marker, 'marker')
        [IO.File]::SetAttributes($marker, [IO.FileAttributes]::Hidden)
        Assert-AudioPilotMsiSmokeDirectory -Path $root -AllowOwnershipMarker
        $sentinel = Join-Path $root 'smoke-user-data.txt'
        [IO.File]::WriteAllText($sentinel, 'fixture')
        Assert-AudioPilotMsiSmokeDirectory -Path $root -AllowOwnershipMarker -AllowSmokeSentinel
        $reject = {
            param([string]$Path)
            try { Assert-AudioPilotMsiSmokeDirectory -Path $Path -AllowOwnershipMarker }
            catch { if ($_.Exception.Message -like 'Refusing MSI smoke test*') { return }; throw }
            throw "MSI smoke accepted a populated or redirected directory: $Path"
        }
        & $reject $root
        [IO.File]::Delete($sentinel)
        foreach ($name in @('AudioPilot.log', 'settings.json', 'unrelated.txt')) {
            $state = Join-Path $root $name
            [IO.File]::WriteAllText($state, 'preserve')
            [IO.File]::SetAttributes($state, [IO.FileAttributes]::Hidden)
            & $reject $root
            if ([IO.File]::ReadAllText($state) -cne 'preserve') { throw 'Preflight changed existing data.' }
            [IO.File]::Delete($state)
        }
        $link = Join-Path $testRoot 'redirected-profile'
        New-Item -ItemType Junction -Path $link -Target $root | Out-Null
        try {
            & $reject $link
            & $reject (Join-Path $link 'missing-child')
        }
        finally { [IO.Directory]::Delete($link) }
        New-Item -ItemType Directory -Path (Join-Path $root 'backups') | Out-Null
        & $reject $root
    } },
    @{ Name = 'localized-smoke-resources'; Run = {
        $resources = Get-AudioPilotMsiSmokeResources -Path $casePath
        if ($resources.UninstallShortcut -cne 'Desinstalar AudioPilot.lnk' -or $resources.CleanUninstallShortcut -cne 'Eliminar.lnk' -or
            $resources.InvalidDataFolder -cne 'Carpeta no permitida.' -or $resources.SameVersion -cne 'Igual: AudioPilot.' -or
            (Get-AudioPilotMsiLaunchMessage -Path $casePath -Property WIX_DOWNGRADE_DETECTED) -cne 'Anterior: AudioPilot.') {
            throw 'MSI smoke expectations did not use the localized package resources.'
        }
    } },
    @{ Name = 'managed-publish-staging'; Run = {
        $repository = Join-Path $testRoot 'staging-repository'
        $scripts = Join-Path $repository 'scripts'
        New-Item -ItemType Directory -Path $scripts -Force | Out-Null
        $prepare = Join-Path $scripts 'prepare-msi-publish.ps1'
        Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../prepare-msi-publish.ps1') -Destination $prepare
        $expected = Join-Path $repository 'artifacts/publish/win-x64'
        New-Item -ItemType Directory -Path $expected -Force | Out-Null
        [IO.File]::WriteAllText((Join-Path $expected 'stale-payload'), 'fixture')
        & $prepare -PublishDir $expected -RuntimeIdentifier win-x64
        if (-not [IO.Directory]::Exists($expected) -or [IO.Directory]::GetFileSystemEntries($expected).Length) {
            throw 'Owned staging was not recreated empty.'
        }
        $unrelated = Join-Path $repository 'unrelated'
        New-Item -ItemType Directory -Path $unrelated -Force | Out-Null
        $sentinel = Join-Path $unrelated 'keep.txt'
        [IO.File]::WriteAllText($sentinel, 'preserve')
        foreach ($destination in @($unrelated, $repository, (Join-Path $repository 'artifacts/publish'))) {
            $rejected = $false
            try { & $prepare -PublishDir $destination -RuntimeIdentifier win-x64 }
            catch { if ($_.Exception.Message -notlike '*cleanup is restricted*') { throw }; $rejected = $true }
            if (-not $rejected -or [IO.File]::ReadAllText($sentinel) -cne 'preserve') { throw 'Unowned staging was modified.' }
        }
        $link = Join-Path $expected 'link'
        New-Item -ItemType Junction -Path $link -Target $unrelated | Out-Null
        try {
            $rejected = $false
            try { & $prepare -PublishDir $expected -RuntimeIdentifier win-x64 }
            catch { if ($_.Exception.Message -notlike '*redirected entries*') { throw }; $rejected = $true }
            if (-not $rejected -or [IO.File]::ReadAllText($sentinel) -cne 'preserve') { throw 'Staging cleanup followed a child link.' }
        }
        finally { [IO.Directory]::Delete($link) }
        [IO.Directory]::Delete($expected)
        New-Item -ItemType Junction -Path $expected -Target $unrelated | Out-Null
        try {
            $rejected = $false
            try { & $prepare -PublishDir $expected -RuntimeIdentifier win-x64 }
            catch { if ($_.Exception.Message -notlike '*directory links*') { throw }; $rejected = $true }
            if (-not $rejected -or [IO.File]::ReadAllText($sentinel) -cne 'preserve') { throw 'Staging cleanup followed a root link.' }
        }
        finally { [IO.Directory]::Delete($expected) }
    } },
    @{ Name = 'property'; Run = {
        if ((Get-AudioPilotMsiProperty -Path $casePath -PropertyName Probe) -cne 'expected') { throw 'Property value changed.' }
    } },
    @{ Name = 'empty-query'; Run = {
        if ($null -ne (Get-AudioPilotMsiProperty -Path $casePath -PropertyName Missing -AllowMissing)) { throw 'Missing property was not empty.' }
    } },
    @{ Name = 'missing-table'; Run = {
        if (@(Invoke-AudioPilotMsiQuery -Path $casePath -Query 'SELECT `Value` FROM `MissingTable`' -Columns @('Value')).Count -ne 0) { throw 'Missing table was not empty.' }
    } },
    @{ Name = 'bitness-conflict'; Run = {
        Assert-AudioPilotMsiComponentBitness -Paths @($casePath, $fixturePath)
        $otherPath = Join-Path $testRoot 'other-bitness.msi'
        Copy-Item -LiteralPath $fixturePath -Destination $otherPath
        $editor = New-Object -ComObject WindowsInstaller.Installer
        $database = $null
        $view = $null
        try {
            $database = $editor.GetType().InvokeMember('OpenDatabase', 'InvokeMethod', $null, $editor, @([string]$otherPath, [int16]1))
            $view = $database.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $database, @('UPDATE `Component` SET `Attributes`=0'))
            $view.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $view, $null) | Out-Null
            $database.GetType().InvokeMember('Commit', 'InvokeMethod', $null, $database, $null) | Out-Null
        }
        finally {
            if ($null -ne $view) { $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null) | Out-Null; [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($view) }
            if ($null -ne $database) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($database) }
            [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($editor)
        }
        $rejected = $false
        try { Assert-AudioPilotMsiComponentBitness -Paths @($casePath, $otherPath) }
        catch { if ($_.Exception.Message -notlike '*shared across 32-bit and 64-bit*') { throw }; $rejected = $true }
        if (-not $rejected) { throw 'Conflicting component bitness was accepted.' }
    } },
    @{ Name = 'payload-content'; Run = {
        $payloadPath = Join-Path $testRoot 'payload'
        $cabinetPath = Join-Path $testRoot 'payload.cab'
        [IO.File]::WriteAllBytes($payloadPath, [Text.Encoding]::ASCII.GetBytes('ABCD'))
        $cabinetOutput = & (Join-Path $env:SystemRoot 'System32/makecab.exe') /D CompressionType=MSZIP $payloadPath $cabinetPath 2>&1
        if ($LASTEXITCODE -ne 0) { throw "Could not build fixture cabinet: $cabinetOutput" }
        $editor = New-Object -ComObject WindowsInstaller.Installer
        $database = $null
        $record = $null
        try {
            $database = $editor.GetType().InvokeMember('OpenDatabase', 'InvokeMethod', $null, $editor, @([string]$casePath, [int16]1))
            foreach ($sql in @(
                'ALTER TABLE `Component` ADD `Directory_` CHAR(72)',
                "UPDATE ``Component`` SET ``Directory_``='INSTALLFOLDER'",
                'CREATE TABLE `Directory` (`Directory` CHAR(72) NOT NULL, `Directory_Parent` CHAR(72), `DefaultDir` CHAR(255) NOT NULL PRIMARY KEY `Directory`)',
                "INSERT INTO ``Directory`` (``Directory``, ``DefaultDir``) VALUES ('INSTALLFOLDER', '.')",
                'CREATE TABLE `File` (`File` CHAR(72) NOT NULL, `Component_` CHAR(72) NOT NULL, `FileName` CHAR(255) NOT NULL, `FileSize` LONG NOT NULL PRIMARY KEY `File`)',
                "INSERT INTO ``File`` (``File``, ``Component_``, ``FileName``, ``FileSize``) VALUES ('payload', 'Probe', 'LICENSE', 4)",
                'CREATE TABLE `Media` (`DiskId` SHORT NOT NULL, `Cabinet` CHAR(255) PRIMARY KEY `DiskId`)',
                "INSERT INTO ``Media`` (``DiskId``, ``Cabinet``) VALUES (1, '#payload.cab')"
            )) {
                $view = $database.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $database, @($sql))
                try { $view.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $view, $null) | Out-Null }
                finally { $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null) | Out-Null; [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($view) }
            }
            $record = $editor.GetType().InvokeMember('CreateRecord', 'InvokeMethod', $null, $editor, @([int16]1))
            $record.GetType().InvokeMember('SetStream', 'InvokeMethod', $null, $record, @([int16]1, [string]$cabinetPath)) | Out-Null
            $view = $database.GetType().InvokeMember('OpenView', 'InvokeMethod', $null, $database, @("INSERT INTO ``_Streams`` (``Name``, ``Data``) VALUES ('payload.cab', ?)"))
            try { $view.GetType().InvokeMember('Execute', 'InvokeMethod', $null, $view, @($record)) | Out-Null }
            finally { $view.GetType().InvokeMember('Close', 'InvokeMethod', $null, $view, $null) | Out-Null; [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($view) }
            $database.GetType().InvokeMember('Commit', 'InvokeMethod', $null, $database, $null) | Out-Null
        }
        finally {
            if ($record) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($record) }
            if ($database) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($database) }
            [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($editor)
        }
        $zipPath = Join-Path $testRoot 'payload.zip'
        foreach ($content in @('ABCD', 'ABCE')) {
            if (Test-Path -LiteralPath $zipPath) { Remove-Item -LiteralPath $zipPath }
            $zip = [IO.Compression.ZipFile]::Open($zipPath, [IO.Compression.ZipArchiveMode]::Create)
            try {
                $entry = $zip.CreateEntry('AudioPilot/LICENSE')
                $stream = $entry.Open()
                try { $stream.Write([Text.Encoding]::ASCII.GetBytes($content)) } finally { $stream.Dispose() }
            }
            finally { $zip.Dispose() }
            if ($content -eq 'ABCD') {
                Assert-AudioPilotMsiPayload -Path $casePath -PublishArchive $zipPath
                $rejected = $false
                try { Assert-AudioPilotMsiPayload -Path $casePath -PublishArchive $zipPath -BrowserArchitecture x64 }
                catch { if ($_.Exception.Message -notlike 'Missing MSI browser companion file*') { throw }; $rejected = $true }
                if (!$rejected) { throw 'Release validation accepted an MSI without the browser companion.' }
            }
            else {
                $rejected = $false
                try { Assert-AudioPilotMsiPayload -Path $casePath -PublishArchive $zipPath }
                catch { if ($_.Exception.Message -notlike '*payload content differs*') { throw }; $rejected = $true }
                if (-not $rejected) { throw 'An equal-size payload content mismatch was accepted.' }
            }
        }
    } },
    @{ Name = 'browser-identity'; Run = {
        $inputs = @{}
        foreach ($name in 'audiopilot.chromium.json','audiopilot.gecko.json') {
            $inputs[$name] = Join-Path $PSScriptRoot "../../AudioPilot.BrowserHost/$name"
        }
        foreach ($name in @($inputs.Keys)) {
            $wrong = $inputs.Clone()
            $wrong[$name] = $fixturePath
            $rejected = $false
            try { Assert-AudioPilotMsiBrowserPayload $wrong 'x64' '1.0.0' }
            catch { if ($_.Exception.Message -cne "Unexpected MSI native messaging manifest: $name") { throw }; $rejected = $true }
            if (!$rejected) { throw "Release validation accepted a mismatched $name." }
        }
    } },
    @{ Name = 'summary'; Run = {
        if ((Get-AudioPilotMsiSummaryProperty -Path $casePath -PropertyId 7) -cne 'x64;1033') { throw 'Summary value changed.' }
    } }
)
$failures = [Collections.Generic.List[string]]::new()
foreach ($case in $cases) {
    $casePath = [IO.Path]::GetFullPath((Join-Path $testRoot "$($case.Name).msi"))
    Copy-Item -LiteralPath $fixturePath -Destination $casePath
    try {
        & $case.Run
        # The caller must be able to replace the MSI immediately, without forcing a GC.
        $exclusive = [IO.File]::Open($casePath, [IO.FileMode]::Open, [IO.FileAccess]::ReadWrite, [IO.FileShare]::None)
        $exclusive.Dispose()
        Write-Host "MSI helper check passed: $($case.Name)"
    }
    catch {
        $failures.Add("$($case.Name): $($_.Exception.Message)`n$($_.ScriptStackTrace)")
    }
}
if ($failures.Count -gt 0) { throw ($failures -join [Environment]::NewLine) }
Write-Host "MSI helper checks passed ($($cases.Count) cases; no installation performed)."

if (-not [string]::IsNullOrWhiteSpace($InstallerPath)) {
    $packagePath = (Resolve-Path -LiteralPath $InstallerPath).Path
    $sender = @(Invoke-AudioPilotMsiQuery -Path $packagePath -Query 'SELECT `Root`, `Key`, `Value`, `Component_` FROM `Registry` WHERE `Name`=''DisplayName''' -Columns @('Root', 'Key', 'Value', 'Component') |
        Where-Object Key -eq 'Software\Classes\AppUserModelId\Haanuwaa.AudioPilot')
    if ($sender.Count -ne 1 -or $sender[0].Root -ne '1' -or $sender[0].Value -cne 'AudioPilot' -or
        $sender[0].Component -cne 'InstallerRegistryComponent') {
        throw 'MSI must register the current-user notification sender independently of optional shortcuts.'
    }
    # A "-" or "*" in the Registry table removes an entire key on uninstall, including unrelated values.
    if (Test-AudioPilotMsiQueryHasRows -Path $packagePath -Query 'SELECT `Registry` FROM `Registry` WHERE `Name`=''-'' OR `Name`=''*''') {
        throw 'MSI must remove its individual registry values and preserve unrelated values in shared keys.'
    }
    $browserFiles = @(Invoke-AudioPilotMsiQuery -Path $packagePath -Query 'SELECT `FileName` FROM `File` WHERE `Component_`=''BrowserHostComponent''' -Columns @('FileName') |
        ForEach-Object { ($_.FileName -split '\|')[-1] })
    if ($browserFiles.Count -ne 6 -or (Compare-Object (Get-AudioPilotMsiBrowserFiles) $browserFiles -CaseSensitive)) {
        throw 'The MSI must include exactly the six expected browser companion files.'
    }
    $registryKeys = @(Invoke-AudioPilotMsiQuery -Path $packagePath -Query 'SELECT `Key` FROM `Registry`' -Columns @('Key'))
    if ($registryKeys | Where-Object Key -Match '\\NativeMessagingHosts(\\|$)') {
        throw 'Installing the MSI must not register a browser host.'
    }
    Write-Host 'MSI browser payload, notification sender and registry ownership checks passed.'
    $nativeActions = @(Invoke-AudioPilotMsiQuery -Path $packagePath -Query 'SELECT `Action`, `Type`, `Source`, `Target` FROM `CustomAction`' -Columns @('Action', 'Type', 'Source', 'Target'))
    $executeSteps = @(Invoke-AudioPilotMsiQuery -Path $packagePath -Query 'SELECT `Action`, `Condition`, `Sequence` FROM `InstallExecuteSequence`' -Columns @('Action', 'Condition', 'Sequence'))
    $cleanup = @($nativeActions | Where-Object Action -eq 'CleanupOwnedStartup')
    $cleanupStep = @($executeSteps | Where-Object Action -eq 'CleanupOwnedStartup')
    $finalizeStep = @($executeSteps | Where-Object Action -eq 'InstallFinalize')
    if ($cleanup.Count -ne 1 -or [int]$cleanup[0].Type -ne 65 -or $cleanup[0].Source -cne 'AudioPilotInstallerActions' -or $cleanup[0].Target -cne 'CleanupOwnedStartup' -or
        $cleanupStep.Count -ne 1 -or [int]$cleanupStep[0].Sequence -le [int]$finalizeStep[0].Sequence -or $cleanupStep[0].Condition -cne 'REMOVE="ALL" AND NOT UPGRADINGPRODUCTCODE') {
        throw 'Owned startup cleanup must be native, nonfatal, and run only after successful non-upgrade uninstall.'
    }
    $localCleanup = @($nativeActions | Where-Object Action -eq 'CleanupLocalState')
    $localCleanupStep = @($executeSteps | Where-Object Action -eq 'CleanupLocalState')
    if ($localCleanup.Count -ne 1 -or [int]$localCleanup[0].Type -ne 65 -or $localCleanup[0].Source -cne 'AudioPilotInstallerActions' -or $localCleanup[0].Target -cne 'CleanupLocalState' -or
        $localCleanupStep.Count -ne 1 -or [int]$localCleanupStep[0].Sequence -le [int]$cleanupStep[0].Sequence -or
        $localCleanupStep[0].Condition -cne 'REMOVE="ALL" AND AUDIOPILOT_CLEAN_UNINSTALL="1" AND NOT UPGRADINGPRODUCTCODE') {
        throw 'Local state cleanup must run only after startup cleanup during a requested clean uninstall, excluding upgrades.'
    }
    $validationStep = @($executeSteps | Where-Object Action -eq 'ValidateDataFolder')
    $validateInstall = @($executeSteps | Where-Object Action -eq 'InstallValidate')
    $initialize = @($executeSteps | Where-Object Action -eq 'InstallInitialize')
    if ($validationStep.Count -ne 1 -or $validateInstall.Count -ne 1 -or $initialize.Count -ne 1 -or
        [int]$validationStep[0].Sequence -le [int]$validateInstall[0].Sequence -or
        [int]$validationStep[0].Sequence -ge [int]$initialize[0].Sequence -or
        @($executeSteps | Where-Object Action -like 'Wix4RemoveFoldersEx_*').Count -ne 0) {
        throw 'Resolve removal intent before checking ownership. Recursive data deletion is forbidden.'
    }
    $equalVersion = @(Invoke-AudioPilotMsiQuery -Path $packagePath -Query 'SELECT `VersionMin`, `VersionMax`, `Attributes`, `ActionProperty` FROM `Upgrade`' -Columns @('VersionMin', 'VersionMax', 'Attributes', 'ActionProperty') | Where-Object ActionProperty -eq 'AUDIOPILOT_SAME_VERSION_DETECTED')
    if ($equalVersion.Count -ne 1 -or $equalVersion[0].VersionMin -cne $equalVersion[0].VersionMax -or ([int]$equalVersion[0].Attributes -band 770) -ne 770) {
        throw 'Same-version products must be detected inclusively without automatic removal.'
    }
    $null = Get-AudioPilotMsiSmokeResources -Path $packagePath
    $null = Get-AudioPilotMsiLaunchMessage -Path $packagePath -Property WIX_DOWNGRADE_DETECTED
    Write-Host 'MSI native ownership, cleanup ordering, and same-version detection checks passed.'
    $optionNames = @('INSTALLDESKTOPSHORTCUT', 'INSTALLSTARTMENUSHORTCUT', 'ADD_CLI_TO_PATH', 'AUDIOPILOT_CLEAN_UNINSTALL')
    $actions = @{}
    foreach ($action in @(Invoke-AudioPilotMsiQuery -Path $packagePath -Query 'SELECT `Action`, `Type`, `Source` FROM `CustomAction`' -Columns @('Action', 'Type', 'Source'))) {
        if ($action.Source -in $optionNames) {
            if (([int]$action.Type -band 63) -ne 51 -or ([int]$action.Type -band 256) -eq 0) {
                throw "Option action $($action.Action) must only set a property and run in the first sequence."
            }
            $actions[$action.Action] = $action
        }
    }
    if ($actions.Count -eq 0) { throw 'No installer option actions were found.' }
    $sequence = @(Invoke-AudioPilotMsiQuery -Path $packagePath -Query 'SELECT `Action`, `Condition`, `Sequence` FROM `InstallUISequence`' -Columns @('Action', 'Condition', 'Sequence') |
        Where-Object { $actions.ContainsKey($_.Action) } | Sort-Object { [int]$_.Sequence })
    $optionCases = @(
        @{ Name = 'fresh-defaults'; Properties = @{}; Expected = @('1', '1', '', '') },
        @{ Name = 'saved-disabled'; Properties = @{ PREVIOUS_AUDIOPILOT_DATA_FOLDER = 'C:\FixtureData'; PREVIOUS_INSTALLDESKTOPSHORTCUT = '0'; PREVIOUS_INSTALLSTARTMENUSHORTCUT = '0'; PREVIOUS_ADD_CLI_TO_PATH = '0' }; Expected = @('', '', '', '') },
        @{ Name = 'saved-unchecked'; Properties = @{ PREVIOUS_AUDIOPILOT_DATA_FOLDER = 'C:\FixtureData' }; Expected = @('', '', '', '') },
        @{ Name = 'saved-enabled'; Properties = @{ PREVIOUS_AUDIOPILOT_DATA_FOLDER = 'C:\FixtureData'; PREVIOUS_INSTALLDESKTOPSHORTCUT = '1'; PREVIOUS_INSTALLSTARTMENUSHORTCUT = '1'; PREVIOUS_ADD_CLI_TO_PATH = '1' }; Expected = @('1', '1', '1', '') },
        @{ Name = 'explicit-disable-overrides-saved'; Properties = @{ PREVIOUS_AUDIOPILOT_DATA_FOLDER = 'C:\FixtureData'; PREVIOUS_INSTALLDESKTOPSHORTCUT = '1'; PREVIOUS_INSTALLSTARTMENUSHORTCUT = '1'; PREVIOUS_ADD_CLI_TO_PATH = '1'; INSTALLDESKTOPSHORTCUT = '0'; INSTALLSTARTMENUSHORTCUT = '0'; ADD_CLI_TO_PATH = '0'; AUDIOPILOT_CLEAN_UNINSTALL = '0' }; Expected = @('', '', '', '') },
        @{ Name = 'explicit-enable-overrides-saved'; Properties = @{ PREVIOUS_AUDIOPILOT_DATA_FOLDER = 'C:\FixtureData'; PREVIOUS_INSTALLDESKTOPSHORTCUT = '0'; PREVIOUS_INSTALLSTARTMENUSHORTCUT = '0'; PREVIOUS_ADD_CLI_TO_PATH = '0'; INSTALLDESKTOPSHORTCUT = '1'; INSTALLSTARTMENUSHORTCUT = '1'; ADD_CLI_TO_PATH = '1'; AUDIOPILOT_CLEAN_UNINSTALL = '1' }; Expected = @('1', '1', '1', '1') }
    )
    $installer = New-Object -ComObject WindowsInstaller.Installer
    $previousUi = $installer.GetType().InvokeMember('UILevel', 'GetProperty', $null, $installer, $null)
    try {
        $installer.GetType().InvokeMember('UILevel', 'SetProperty', $null, $installer, @(2)) | Out-Null
        $validationConditions = @(Invoke-AudioPilotMsiQuery -Path $packagePath -Query 'SELECT `Condition`, `Description` FROM `LaunchCondition`' -Columns @('Condition', 'Description'))
        $validationSession = $null
        try {
            $validationSession = $installer.GetType().InvokeMember('OpenPackage', 'InvokeMethod', $null, $installer, @($packagePath, 1))
            foreach ($optionName in $optionNames) {
                # The option name is stable across installer languages. The rest of the explanation is localized.
                $rule = @($validationConditions | Where-Object { $_.Description.StartsWith("$optionName ", [StringComparison]::Ordinal) })
                if ($rule.Count -ne 1) { throw "Missing validation for $optionName." }
                foreach ($value in @('', '0', '1', '2', 'true', 'false', 'yes')) {
                    $validationSession.GetType().InvokeMember('Property', 'SetProperty', $null, $validationSession, @($optionName, $value)) | Out-Null
                    $actual = $validationSession.GetType().InvokeMember('EvaluateCondition', 'InvokeMethod', $null, $validationSession, @($rule[0].Condition))
                    $expected = if ($value -in @('', '0', '1')) { 1 } else { 0 }
                    if ($actual -ne $expected) { throw "$optionName incorrectly validated '$value': $actual" }
                }
                $validationSession.GetType().InvokeMember('Property', 'SetProperty', $null, $validationSession, @($optionName, '')) | Out-Null
            }
            Write-Host 'MSI switch validation checks passed.'
            $result = $validationSession.GetType().InvokeMember('DoAction', 'InvokeMethod', $null, $validationSession, @('SetAUDIOPILOT_DATA_FOLDER'))
            $roamingFolder = $validationSession.GetType().InvokeMember('Property', 'GetProperty', $null, $validationSession, @('AppDataFolder'))
            $defaultDataFolder = $validationSession.GetType().InvokeMember('Property', 'GetProperty', $null, $validationSession, @('AUDIOPILOT_DATA_FOLDER'))
            if ($result -ne 1 -or -not $defaultDataFolder.Equals([IO.Path]::Combine($roamingFolder, 'AudioPilot'), [StringComparison]::OrdinalIgnoreCase)) {
                throw 'The default data folder must resolve before costing and native folder validation.'
            }
            $sameVersionRule = @(Invoke-AudioPilotMsiQuery -Path $packagePath -Query 'SELECT `Condition` FROM `LaunchCondition`' -Columns @('Condition') | Where-Object Condition -like '*AUDIOPILOT_SAME_VERSION_DETECTED*')
            if ($sameVersionRule.Count -ne 1) { throw 'Same-version launch protection is missing.' }
            foreach ($case in @(
                @{ Installed = ''; Detected = ''; Expected = 1 },
                @{ Installed = ''; Detected = '{OTHER-PRODUCT}'; Expected = 0 },
                @{ Installed = '1'; Detected = '{OTHER-PRODUCT}'; Expected = 1 }
            )) {
                $validationSession.GetType().InvokeMember('Property', 'SetProperty', $null, $validationSession, @('Installed', $case.Installed)) | Out-Null
                $validationSession.GetType().InvokeMember('Property', 'SetProperty', $null, $validationSession, @('AUDIOPILOT_SAME_VERSION_DETECTED', $case.Detected)) | Out-Null
                $actual = $validationSession.GetType().InvokeMember('EvaluateCondition', 'InvokeMethod', $null, $validationSession, @($sameVersionRule[0].Condition))
                if ($actual -ne $case.Expected) { throw 'Same-version protection must allow fresh install and original-product maintenance, while rejecting a duplicate product.' }
            }
            Write-Host 'MSI same-version fresh-install, duplicate, and maintenance conditions passed.'

            $backActions = @(Invoke-AudioPilotMsiQuery -Path $packagePath -Query 'SELECT `Dialog_`, `Control_`, `Event`, `Argument`, `Condition`, `Ordering` FROM `ControlEvent`' -Columns @('Dialog', 'Control', 'Event', 'Argument', 'Condition', 'Ordering') |
                Where-Object { $_.Dialog -eq 'VerifyReadyDlg' -and $_.Control -eq 'Back' -and $_.Event -eq 'NewDialog' } |
                Sort-Object { [int]$_.Ordering })
            foreach ($case in @(
                @{ Installed = ''; Mode = ''; Expected = 'CliOptionsDlg' },
                @{ Installed = '1'; Mode = 'Change'; Expected = 'MaintenanceTypeDlg' },
                @{ Installed = '1'; Mode = 'Remove'; Expected = 'CleanUninstallDlg' }
            )) {
                $validationSession.GetType().InvokeMember('Property', 'SetProperty', $null, $validationSession, @('Installed', $case.Installed)) | Out-Null
                $validationSession.GetType().InvokeMember('Property', 'SetProperty', $null, $validationSession, @('PATCH', '')) | Out-Null
                $validationSession.GetType().InvokeMember('Property', 'SetProperty', $null, $validationSession, @('WixUI_InstallMode', $case.Mode)) | Out-Null
                $destination = ''
                foreach ($action in $backActions) {
                    $condition = $validationSession.GetType().InvokeMember('EvaluateCondition', 'InvokeMethod', $null, $validationSession, @($action.Condition))
                    if ($condition -in @(1, 2)) { $destination = $action.Argument }
                }
                if ($destination -cne $case.Expected) { throw "Incorrect wizard Back destination: $destination (expected $($case.Expected))." }
            }
            Write-Host 'MSI fresh-install and maintenance Back navigation checks passed.'


        }
        finally {
            if ($null -ne $validationSession) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($validationSession) }
        }
        foreach ($optionCase in $optionCases) {
            $session = $null
            try {
                # Safe sessions ignore installed state and cannot change the computer. Only type-51 property actions run.
                $session = $installer.GetType().InvokeMember('OpenPackage', 'InvokeMethod', $null, $installer, @($packagePath, 1))
                foreach ($entry in $optionCase.Properties.GetEnumerator()) {
                    $session.GetType().InvokeMember('Property', 'SetProperty', $null, $session, @($entry.Key, $entry.Value)) | Out-Null
                }
                foreach ($step in $sequence) {
                    $condition = $session.GetType().InvokeMember('EvaluateCondition', 'InvokeMethod', $null, $session, @($step.Condition))
                    if ($condition -eq 3) { throw "Invalid condition for $($step.Action)." }
                    if ($condition -in @(1, 2)) {
                        $result = $session.GetType().InvokeMember('DoAction', 'InvokeMethod', $null, $session, @($step.Action))
                        if ($result -ne 1) { throw "Property action $($step.Action) failed: $result" }
                    }
                }
                for ($index = 0; $index -lt $optionNames.Count; $index++) {
                    $actual = $session.GetType().InvokeMember('Property', 'GetProperty', $null, $session, @($optionNames[$index]))
                    if ($actual -cne $optionCase.Expected[$index]) { throw "$($optionCase.Name): $($optionNames[$index]) expected '$($optionCase.Expected[$index])', found '$actual'." }
                }
                Write-Host "MSI option check passed: $($optionCase.Name)"
            }
            finally {
                if ($null -ne $session) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($session) }
            }
        }
    }
    finally {
        $installer.GetType().InvokeMember('UILevel', 'SetProperty', $null, $installer, @($previousUi)) | Out-Null
        [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($installer)
    }
}
