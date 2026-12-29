[CmdletBinding()]
param(
    [Parameter(Mandatory = $true)]
    [string]$InstallMsiPath,

    [string]$UpgradeFromMsiPath,

    [string]$ProductName = "AudioPilot",

    [string]$ManufacturerName = "Haanuwaa",

    [string]$ExpectedVersion,

    [string]$InstallRoot,

    [string]$DataRoot,

    [string]$ResultsRoot,

    [ValidateSet("0", "1")]
    [string]$DesktopShortcut = "1",

    [ValidateSet("0", "1")]
    [string]$StartMenuShortcut = "1",

    [ValidateSet("0", "1")]
    [string]$AddCliToPath = "0",

    [ValidatePattern('^[A-Za-z0-9._-]+$')]
    [string]$LogName = "default",

    [switch]$CleanUninstall,

    [switch]$VerifyUpgradeRollback,

    [switch]$VerifyUninstallRollback,

    [switch]$VerifySameVersion,

    [switch]$VerifyForeignStartup,

    [switch]$VerifyCleanupSafety
)

Set-StrictMode -Version Latest
$ErrorActionPreference = "Stop"
. (Join-Path $PSScriptRoot 'lib/Msi.ps1')

$script:msiSmokeMutex = $null
$script:msiSmokeMutexAcquired = $false

function Get-StartupTaskProbeXml {
    param($Folder, [string]$TaskName)
    $task = $null
    try {
        $task = $Folder.GetTask($TaskName)
        return [string]$task.Xml
    }
    catch {
        if ($_.Exception.HResult -eq -2147024894 -or ($null -ne $_.Exception.InnerException -and $_.Exception.InnerException.HResult -eq -2147024894)) {
            return $null
        }
        throw
    }
    finally {
        if ($null -ne $task) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($task) }
    }
}

function Release-MsiSmokeMutex {
    if ($script:msiSmokeMutexAcquired -and $null -ne $script:msiSmokeMutex) {
        try {
            $script:msiSmokeMutex.ReleaseMutex()
        }
        catch {
        }
    }

    if ($null -ne $script:msiSmokeMutex) {
        $script:msiSmokeMutex.Dispose()
    }

    $script:msiSmokeMutex = $null
    $script:msiSmokeMutexAcquired = $false
}

trap {
    Release-MsiSmokeMutex
    throw $_
}

function Acquire-MsiSmokeMutex {
    $script:msiSmokeMutex = [Threading.Mutex]::new($false, "Local\AudioPilot.MsiSmoke")
    $script:msiSmokeMutexAcquired = $script:msiSmokeMutex.WaitOne([TimeSpan]::FromMinutes(10))
    if (-not $script:msiSmokeMutexAcquired) {
        throw "Timed out waiting for another AudioPilot MSI smoke test to finish."
    }
}

function Invoke-MsiInstall {
    param(
        [Parameter(Mandatory = $true)]
        [string]$MsiPath,

        [Parameter(Mandatory = $true)]
        [string]$LogPath,

        [hashtable]$Properties = @{}
    )

    $arguments = @(
        "/i", $MsiPath,
        "/qn",
        "/norestart",
        "/l*v", $LogPath
    )

    foreach ($key in ($Properties.Keys | Sort-Object)) {
        $arguments += "$key=$($Properties[$key])"
    }

    $process = Start-Process -FilePath "msiexec.exe" -ArgumentList (ConvertTo-ProcessArgumentLine $arguments) -Wait -PassThru -NoNewWindow

    if ($process.ExitCode -ne 0) {
        throw "MSI install failed for '$MsiPath' with exit code $($process.ExitCode). Log: $LogPath"
    }
}

function Invoke-MsiInstallExpectFailure {
    param(
        [Parameter(Mandatory = $true)]
        [string]$MsiPath,

        [Parameter(Mandatory = $true)]
        [string]$LogPath,

        [Nullable[int]]$ExpectedExitCode
    )

    $arguments = @("/i", $MsiPath, "/qn", "/norestart", "/l*v", $LogPath)
    $process = Start-Process -FilePath "msiexec.exe" -ArgumentList (ConvertTo-ProcessArgumentLine $arguments) -Wait -PassThru -NoNewWindow
    if ($process.ExitCode -eq 0) {
        throw "Expected MSI install to be rejected, but it succeeded: '$MsiPath'. Log: $LogPath"
    }
    if ($null -ne $ExpectedExitCode -and $process.ExitCode -ne $ExpectedExitCode) {
        throw "Expected MSI exit code $ExpectedExitCode, got $($process.ExitCode). Log: $LogPath"
    }
}

function Invoke-MsiUninstall {
    param(
        [Parameter(Mandatory = $true)]
        [string]$ProductCode,

        [Parameter(Mandatory = $true)]
        [string]$LogPath,

        [hashtable]$Properties = @{}
    )

    $arguments = @(
        "/x", $ProductCode,
        "/qn",
        "/norestart",
        "/l*v", $LogPath
    )

    foreach ($key in ($Properties.Keys | Sort-Object)) {
        $arguments += "$key=$($Properties[$key])"
    }

    $process = Start-Process -FilePath "msiexec.exe" -ArgumentList (ConvertTo-ProcessArgumentLine $arguments) -Wait -PassThru -NoNewWindow

    if ($process.ExitCode -ne 0) {
        throw "MSI uninstall failed for product code '$ProductCode' with exit code $($process.ExitCode). Log: $LogPath"
    }
}

function ConvertTo-ProcessArgumentLine {
    param([Parameter(Mandatory = $true)][string[]]$Arguments)

    return ($Arguments | ForEach-Object {
        if ($_ -match '^(?<name>[A-Z][A-Z0-9_]*)=(?<value>.*)$') {
            $propertyName = $Matches.name
            $propertyValue = $Matches.value
            if ($propertyValue -match '[\s"]') {
                return $propertyName + '="' + $propertyValue.Replace('"', '""') + '"'
            }
        }

        if ($_ -notmatch '[\s"]') {
            return $_
        }

        '"' + $_.Replace('"', '""') + '"'
    }) -join ' '
}

function Test-UserPathContains {
    param([Parameter(Mandatory = $true)][string]$ExpectedPath)

    $pathValue = [string](Get-ItemPropertyValue -Path "HKCU:\Environment" -Name "Path" -ErrorAction SilentlyContinue)
    $normalizedExpected = $ExpectedPath.TrimEnd('\')
    return @($pathValue -split ';' | ForEach-Object { $_.Trim().TrimEnd('\') }) -contains $normalizedExpected
}

function Get-UninstallEntries {
    param([string]$DisplayName)

    $roots = @(
        "HKCU:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*",
        "HKLM:\Software\Microsoft\Windows\CurrentVersion\Uninstall\*",
        "HKLM:\Software\WOW6432Node\Microsoft\Windows\CurrentVersion\Uninstall\*"
    )

    $entries = foreach ($root in $roots) {
        Get-ItemProperty -Path $root -ErrorAction SilentlyContinue |
            Where-Object {
                $displayNameProperty = $_.PSObject.Properties["DisplayName"]
                $displayNameProperty -and $displayNameProperty.Value -eq $DisplayName
            }
    }

    return @($entries)
}

function Assert-PathExists {
    param([string]$Path)

    if (-not (Test-Path -LiteralPath $Path)) {
        throw "Expected path was not created: $Path"
    }
}

function Assert-PathMissing {
    param([string]$Path)

    if (Test-Path -LiteralPath $Path) {
        throw "Expected path to be removed: $Path"
    }
}

function Assert-RegistryValueMissing {
    param(
        [string]$Path,
        [string]$Name
    )

    $deadline = [Environment]::TickCount64 + 5000
    do {
        if (-not (Test-Path -LiteralPath $Path)) {
            return
        }

        $item = Get-ItemProperty -Path $Path -ErrorAction SilentlyContinue
        if ($null -eq $item -or -not $item.PSObject.Properties[$Name]) {
            return
        }

        Start-Sleep -Milliseconds 50
    } while ([Environment]::TickCount64 -lt $deadline)

    throw "Expected registry value to be removed: $Path :: $Name"
}

function Test-RegistryValueExists {
    param(
        [string]$Path,
        [string]$Name
    )

    if (-not (Test-Path -LiteralPath $Path)) {
        return $false
    }

    $item = Get-ItemProperty -Path $Path -ErrorAction SilentlyContinue
    return $null -ne $item -and $null -ne $item.PSObject.Properties[$Name]
}

function Assert-UninstallEntryDword {
    param(
        [Parameter(Mandatory = $true)]
        [object]$Entry,

        [Parameter(Mandatory = $true)]
        [string]$Name,

        [Parameter(Mandatory = $true)]
        [int]$ExpectedValue
    )

    $property = $Entry.PSObject.Properties[$Name]
    if (-not $property) {
        throw "Expected uninstall entry to include '$Name'."
    }

    if ([int]$property.Value -ne $ExpectedValue) {
        throw "Expected uninstall entry '$Name' to be $ExpectedValue, found '$($property.Value)'."
    }
}

function Get-VersionFromInstallerName {
    param([string]$Path)

    $fileName = [IO.Path]::GetFileNameWithoutExtension($Path)
    if ($fileName -match '^.+-(?<version>\d+\.\d+\.\d+)-(?<arch>x86|x64|arm64)$') {
        return $Matches.version
    }

    return $null
}

$resolvedInstallMsiPath = (Resolve-Path -LiteralPath $InstallMsiPath).Path
$resolvedUpgradeMsiPath = if ([string]::IsNullOrWhiteSpace($UpgradeFromMsiPath)) {
    $null
}
else {
    (Resolve-Path -LiteralPath $UpgradeFromMsiPath).Path
}

if ([string]::IsNullOrWhiteSpace($ExpectedVersion)) {
    $ExpectedVersion = Get-VersionFromInstallerName -Path $resolvedInstallMsiPath
}

$logBase = if ([string]::IsNullOrWhiteSpace($ResultsRoot)) { Join-Path $PSScriptRoot '..\artifacts\msi-smoke' } else { $ResultsRoot }
$logRoot = [IO.Path]::GetFullPath((Join-Path $logBase $LogName))
Acquire-MsiSmokeMutex

$currentUserSid = [Security.Principal.WindowsIdentity]::GetCurrent().User?.Value
if ([string]::IsNullOrWhiteSpace($currentUserSid)) {
    Release-MsiSmokeMutex
    throw "Unable to resolve the current Windows user SID for MSI startup-registration validation."
}

# Use the explicit user hive because CI and sandboxed test hosts can remap HKCU for the
# PowerShell process while the Windows Installer service continues to use the real hive.
$runRegistryPath = "Registry::HKEY_USERS\$currentUserSid\Software\Microsoft\Windows\CurrentVersion\Run"
$senderRegistryPath = "Registry::HKEY_USERS\$currentUserSid\Software\Classes\AppUserModelId\$ManufacturerName.$ProductName"
$startupProbeCreated = $false
$startupTaskProbeCreated = $false
$startupScheduler = $null
$startupTaskFolder = $null
$serviceRegistryIsRemapped = $env:CODEX_CI -eq "1"
$preexistingEntries = @(Get-UninstallEntries -DisplayName $ProductName)
if ($preexistingEntries.Count -gt 0) {
    Release-MsiSmokeMutex
    throw "Refusing to run the MSI smoke test while $ProductName is already installed for this user. Uninstall the existing copy or use a disposable test account."
}
if (Test-RegistryValueExists -Path $runRegistryPath -Name $ProductName) {
    Release-MsiSmokeMutex
    throw "Refusing to run the MSI smoke test while an existing $ProductName Run-at-startup value is present. Disable Run at Startup or use a disposable test account."
}
if (Test-RegistryValueExists -Path $senderRegistryPath -Name DisplayName) {
    Release-MsiSmokeMutex
    throw "Refusing to overwrite an existing $ProductName notification sender during MSI testing."
}

$installRoot = if ([string]::IsNullOrWhiteSpace($InstallRoot)) {
    [IO.Path]::GetFullPath((Join-Path $logRoot "install-root"))
}
else {
    [IO.Path]::GetFullPath($InstallRoot)
}
$dataRoot = if ([string]::IsNullOrWhiteSpace($DataRoot)) {
    [IO.Path]::GetFullPath((Join-Path $logRoot "data-root"))
}
else {
    [IO.Path]::GetFullPath($DataRoot)
}

# Even with a custom DataRoot, native cleanup touches the current user's real profile.
# Check before installing either package and before entering the uninstall-on-failure block.
$localStateRoot = Join-Path ([Environment]::GetFolderPath('LocalApplicationData')) 'AudioPilot'
Assert-AudioPilotMsiSmokeDirectory -Path $localStateRoot -AllowOwnershipMarker
Assert-AudioPilotMsiSmokeDirectory -Path $dataRoot -AllowOwnershipMarker
Assert-AudioPilotMsiSmokeDirectory -Path $installRoot
if ($CleanUninstall -or $VerifyCleanupSafety) {
    Assert-AudioPilotMsiSmokeDirectory -Path (Join-Path ([IO.Path]::GetTempPath()) 'AudioPilot.Diagnostics')
}
$resources = Get-AudioPilotMsiSmokeResources -Path $resolvedInstallMsiPath
if ($resolvedUpgradeMsiPath) {
    # Windows Installer evaluates the older package's own downgrade condition.
    $downgradeMessage = Get-AudioPilotMsiLaunchMessage -Path $resolvedUpgradeMsiPath -Property WIX_DOWNGRADE_DETECTED
}
New-Item -ItemType Directory -Path $logRoot -Force | Out-Null

try {

$exePath = Join-Path $installRoot "$ProductName.exe"
$startMenuFolder = Join-Path $env:APPDATA "Microsoft\Windows\Start Menu\Programs\$ProductName"
$startMenuShortcutPath = Join-Path $startMenuFolder "$ProductName.lnk"
$uninstallShortcutPath = Join-Path $startMenuFolder $resources.UninstallShortcut
$cleanUninstallShortcutPath = Join-Path $startMenuFolder $resources.CleanUninstallShortcut
$desktopShortcutPath = Join-Path ([Environment]::GetFolderPath("Desktop")) "$ProductName.lnk"
$userDataPath = $dataRoot
$userDataSentinelPath = Join-Path $userDataPath "smoke-user-data.txt"
$manufacturerRegistryPath = "HKCU:\Software\$ManufacturerName\$ProductName"
$installProperties = @{
    INSTALLFOLDER = $installRoot
    AUDIOPILOT_DATA_FOLDER = $userDataPath
    INSTALLDESKTOPSHORTCUT = $DesktopShortcut
    INSTALLSTARTMENUSHORTCUT = $StartMenuShortcut
    ADD_CLI_TO_PATH = $AddCliToPath
}
$isUpgradeSmoke = $null -ne $resolvedUpgradeMsiPath
if ($VerifyUpgradeRollback -and -not $isUpgradeSmoke) {
    throw 'Upgrade rollback verification requires -UpgradeFromMsiPath.'
}

if ($isUpgradeSmoke) {
    $upgradeInstallLog = Join-Path $logRoot "install-upgrade-baseline.log"
    Invoke-MsiInstall -MsiPath $resolvedUpgradeMsiPath -LogPath $upgradeInstallLog -Properties $installProperties

    $baselineEntries = @(Get-UninstallEntries -DisplayName $ProductName)
    if ($baselineEntries.Count -ne 1) {
        throw "Expected one uninstall entry after baseline install, found $($baselineEntries.Count)."
    }

    New-Item -ItemType Directory -Path $userDataPath -Force | Out-Null
    New-Item -ItemType File -Path $userDataSentinelPath -Value 'preserve-upgrade' | Out-Null

    if ($VerifyUpgradeRollback) {
        $baselineProductCode = [string]$baselineEntries[0].PSChildName
        $baselineVersion = [string]$baselineEntries[0].DisplayVersion
        $baselineHash = (Get-FileHash -LiteralPath $exePath -Algorithm SHA256).Hash
        $baselineCliHash = (Get-FileHash -LiteralPath (Join-Path $installRoot 'AudioPilot.Cli.exe') -Algorithm SHA256).Hash
        $probePath = Join-Path $logRoot "rollback-probe-$([Guid]::NewGuid().ToString('N')).msi"
        & (Join-Path $PSScriptRoot 'new-msi-rollback-probe.ps1') -InputMsiPath $resolvedInstallMsiPath -OutputMsiPath $probePath
        $rollbackLogPath = Join-Path $logRoot 'upgrade-rollback.log'
        Invoke-MsiInstallExpectFailure -MsiPath $probePath -LogPath $rollbackLogPath -ExpectedExitCode 1603

        $rollbackLog = Get-Content -LiteralPath $rollbackLogPath -Raw
        if ($rollbackLog -notmatch '(?m)Action ended .*RemoveExistingProducts\. Return value 1\.' -or $rollbackLog -notmatch 'AudioPilot intentional upgrade rollback probe') {
            throw 'The upgrade did not reach the intended failure after successful old-product removal.'
        }
        $restoredEntries = @(Get-UninstallEntries -DisplayName $ProductName)
        if ($restoredEntries.Count -ne 1 -or $restoredEntries[0].PSChildName -ne $baselineProductCode -or $restoredEntries[0].DisplayVersion -ne $baselineVersion) {
            throw 'Upgrade rollback did not restore the original product registration and version.'
        }
        if ((Get-FileHash -LiteralPath $exePath -Algorithm SHA256).Hash -ne $baselineHash -or
            (Get-FileHash -LiteralPath (Join-Path $installRoot 'AudioPilot.Cli.exe') -Algorithm SHA256).Hash -ne $baselineCliHash) {
            throw 'Upgrade rollback did not restore the original application and CLI binaries.'
        }
        if ((Get-Content -LiteralPath $userDataSentinelPath -Raw).Trim() -ne 'preserve-upgrade') {
            throw 'Upgrade rollback changed the user-data sentinel.'
        }
        Write-Host 'Failed-upgrade rollback restored product registration, binaries, and user data.'
    }
}

if ($VerifyUninstallRollback) {
    $uninstallProbePath = Join-Path $logRoot "uninstall-rollback-probe-$([Guid]::NewGuid().ToString('N')).msi"
    & (Join-Path $PSScriptRoot 'new-msi-rollback-probe.ps1') -InputMsiPath $resolvedInstallMsiPath -OutputMsiPath $uninstallProbePath -Operation Uninstall
    $resolvedInstallMsiPath = $uninstallProbePath
}

$unregisteredBrowsers = @('Microsoft\Edge', 'Google\Chrome', 'Mozilla') | ForEach-Object {
    $nativeKey = "HKCU:\Software\$_\NativeMessagingHosts\com.audiopilot.browser"
    if (-not (Test-Path -LiteralPath $nativeKey)) { $nativeKey }
}
$installLogPath = Join-Path $logRoot "install-current.log"
$currentInstallProperties = if ($isUpgradeSmoke) { @{} } else { $installProperties }
Invoke-MsiInstall -MsiPath $resolvedInstallMsiPath -LogPath $installLogPath -Properties $currentInstallProperties

$entries = @(Get-UninstallEntries -DisplayName $ProductName)
if ($entries.Count -ne 1) {
    throw "Expected one uninstall entry after current install, found $($entries.Count)."
}

$entry = $entries[0]
if ($VerifySameVersion) {
    $probe = Join-Path $logRoot 'same-version-probe.msi'
    & (Join-Path $PSScriptRoot 'new-msi-same-version-probe.ps1') -InputMsiPath $resolvedInstallMsiPath -OutputMsiPath $probe
    $sameVersionLog = Join-Path $logRoot 'same-version-rejected.log'
    Invoke-MsiInstallExpectFailure -MsiPath $probe -LogPath $sameVersionLog -ExpectedExitCode 1603
    if (-not (Get-Content -LiteralPath $sameVersionLog -Raw).Contains($resources.SameVersion, [StringComparison]::Ordinal)) { throw 'Same-version install failed without the expected policy message.' }
    $afterProbe = @(Get-UninstallEntries -DisplayName $ProductName)
    if ($afterProbe.Count -ne 1 -or $afterProbe[0].PSChildName -cne $entry.PSChildName) { throw 'Same-version rejection changed product registration.' }
    Write-Host 'Same-version replacement was rejected without changing the installed product.'
}
Assert-UninstallEntryDword -Entry $entry -Name "NoRepair" -ExpectedValue 1
if ((Get-ItemPropertyValue -LiteralPath $senderRegistryPath -Name DisplayName) -cne $ProductName) {
    throw "MSI did not register the notification sender before first launch."
}
$displayVersionProperty = $entry.PSObject.Properties["DisplayVersion"]
$installedDisplayVersion = if ($displayVersionProperty) { [string]$displayVersionProperty.Value } else { $null }

if (-not [string]::IsNullOrWhiteSpace($ExpectedVersion) -and $installedDisplayVersion -ne $ExpectedVersion) {
    throw "Installed DisplayVersion '$installedDisplayVersion' did not match expected version '$ExpectedVersion'."
}

Assert-PathExists -Path $exePath
$hostFiles = @('AudioPilot.BrowserHost.exe', 'AudioPilot.BrowserHost.dll', 'AudioPilot.BrowserHost.deps.json',
    'AudioPilot.BrowserHost.runtimeconfig.json', 'audiopilot.chromium.json', 'audiopilot.gecko.json')
foreach ($name in $hostFiles) { Assert-PathExists -Path (Join-Path $installRoot $name) }
foreach ($key in $unregisteredBrowsers) { Assert-PathMissing -Path $key }
if ($StartMenuShortcut -eq "1") {
    Assert-PathExists -Path $startMenuShortcutPath
    Assert-PathExists -Path $uninstallShortcutPath
    Assert-PathExists -Path $cleanUninstallShortcutPath
}
else {
    Assert-PathMissing -Path $startMenuShortcutPath
    Assert-PathMissing -Path $uninstallShortcutPath
    Assert-PathMissing -Path $cleanUninstallShortcutPath
}

if ($DesktopShortcut -eq "1") {
    Assert-PathExists -Path $desktopShortcutPath
}
else {
    Assert-PathMissing -Path $desktopShortcutPath
}

if ((Test-UserPathContains -ExpectedPath $installRoot) -ne ($AddCliToPath -eq "1")) {
    throw "CLI PATH option did not match ADD_CLI_TO_PATH=$AddCliToPath after installation."
}

if ($isUpgradeSmoke) {
    Assert-PathExists -Path $userDataSentinelPath
    $downgradeLogPath = Join-Path $logRoot 'downgrade-rejected.log'
    Invoke-MsiInstallExpectFailure -MsiPath $resolvedUpgradeMsiPath -LogPath $downgradeLogPath -ExpectedExitCode 1603
    $downgradeLog = Get-Content -LiteralPath $downgradeLogPath -Raw
    if (-not $downgradeLog.Contains($downgradeMessage, [StringComparison]::Ordinal)) {
        throw 'The downgrade failed without the expected newer-version rejection message.'
    }
    Assert-PathExists -Path $exePath
}
else {
    New-Item -ItemType Directory -Path $userDataPath -Force | Out-Null
    New-Item -ItemType File -Path $userDataSentinelPath -Value 'preserve-uninstall' | Out-Null
}
New-Item -Path $runRegistryPath -Force | Out-Null
$startupExecutable = if ($VerifyForeignStartup) { Join-Path $logRoot 'portable copy/AudioPilot.exe' } else { $exePath }
Set-ItemProperty -Path $runRegistryPath -Name $ProductName -Value $startupExecutable -Type String
$startupProbeCreated = $true

Assert-PathExists -Path $userDataSentinelPath
Assert-PathExists -Path $manufacturerRegistryPath

$productCode = $entry.PSChildName
if ([string]::IsNullOrWhiteSpace($productCode)) {
    throw "Unable to determine installed product code from uninstall entry."
}

$cliPath = Join-Path $installRoot 'AudioPilot.Cli.exe'
$hostPath = Join-Path $installRoot 'AudioPilot.BrowserHost.exe'
if ((Get-ItemPropertyValue -LiteralPath $manufacturerRegistryPath -Name BrowserHost) -ne $hostPath) {
    throw 'Incorrect bundled browser host location.'
}
$hostHash = (Get-FileHash -LiteralPath $hostPath -Algorithm SHA256).Hash
Remove-Item -LiteralPath $hostPath -Force
$cliHash = (Get-FileHash -LiteralPath $cliPath -Algorithm SHA256).Hash
Remove-Item -LiteralPath $cliPath -Force
$repairArguments = @('/fomus', $productCode, '/qn', '/norestart', '/l*v', (Join-Path $logRoot 'repair-current.log'))
$repairProcess = Start-Process -FilePath 'msiexec.exe' -ArgumentList (ConvertTo-ProcessArgumentLine $repairArguments) -Wait -PassThru -WindowStyle Hidden
if ($repairProcess.ExitCode -ne 0 -or (Get-FileHash -LiteralPath $cliPath -Algorithm SHA256).Hash -ne $cliHash) {
    throw 'MSI repair did not restore the missing CLI binary.'
}
if ((Get-FileHash -LiteralPath $hostPath -Algorithm SHA256).Hash -ne $hostHash) {
    throw 'MSI repair did not restore the browser host.'
}
foreach ($key in $unregisteredBrowsers) { Assert-PathMissing -Path $key }
# Exercise the installed native apphost and its shared runtime without opening a browser or pairing.
# Redirect both handles as a browser would. Missing handles also yield exit code 2.
$probeInfo = [Diagnostics.ProcessStartInfo]::new($hostPath)
$probeInfo.UseShellExecute = $false
$probeInfo.CreateNoWindow = $true
$probeInfo.RedirectStandardInput = $true
$probeInfo.RedirectStandardOutput = $true
$probeInfo.Arguments = 'chrome-extension://aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa/'
$hostProbe = [Diagnostics.Process]::Start($probeInfo)
try {
    $hostProbe.StandardInput.Close()
    if (-not $hostProbe.WaitForExit(15000)) {
        $hostProbe.Kill()
        throw 'Installed browser companion did not exit after an invalid caller.'
    }
    if ($hostProbe.ExitCode -ne 2) { throw "Unexpected browser companion probe exit code: $($hostProbe.ExitCode)" }
    if ($hostProbe.StandardOutput.ReadToEnd().Length) { throw 'Invalid callers must not receive output.' }
    Write-Host 'Installed browser companion launched and rejected an invalid caller.'
}
finally { $hostProbe.Dispose() }
$cliVersionOutput = @(& $cliPath version 2>&1) -join "`n"
if ($LASTEXITCODE -ne 0 -or $cliVersionOutput.Trim() -cne "AudioPilot $installedDisplayVersion") {
    throw "Installed CLI could not report the expected version: $cliVersionOutput"
}
if ((Test-Path -LiteralPath $desktopShortcutPath) -ne ($DesktopShortcut -eq '1') -or
    (Test-Path -LiteralPath $startMenuShortcutPath) -ne ($StartMenuShortcut -eq '1') -or
    (Test-UserPathContains -ExpectedPath $installRoot) -ne ($AddCliToPath -eq '1')) {
    throw 'MSI repair changed the installed shortcut or CLI PATH options.'
}
if (-not (Test-Path -LiteralPath $userDataSentinelPath)) {
    throw 'MSI repair removed saved user data.'
}

if ($VerifyUninstallRollback -or $VerifyForeignStartup) {
    $startupTaskName = "$ProductName Startup $currentUserSid"
    $startupScheduler = New-Object -ComObject Schedule.Service
    $startupScheduler.Connect()
    $startupTaskFolder = $startupScheduler.GetFolder('\')
    if (Get-StartupTaskProbeXml -Folder $startupTaskFolder -TaskName $startupTaskName) {
        throw 'A startup task already exists; refusing to overwrite it for the rollback test.'
    }
    $escapedExePath = [Security.SecurityElement]::Escape($startupExecutable)
    $taskDefinition = @"
<Task version="1.2" xmlns="http://schemas.microsoft.com/windows/2004/02/mit/task">
  <Triggers><LogonTrigger><UserId>$currentUserSid</UserId></LogonTrigger></Triggers>
  <Principals><Principal id="User"><UserId>$currentUserSid</UserId><LogonType>InteractiveToken</LogonType><RunLevel>LeastPrivilege</RunLevel></Principal></Principals>
  <Actions Context="User"><Exec><Command>$escapedExePath</Command></Exec></Actions>
</Task>
"@
    $registeredTask = $startupTaskFolder.RegisterTask($startupTaskName, $taskDefinition, 2, $currentUserSid, $null, 3)
    $startupTaskProbeCreated = $true
    try { $taskXml = [string]$registeredTask.Xml }
    finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($registeredTask) }
}
if ($VerifyUninstallRollback) {
    $rollbackLog = Join-Path $logRoot 'uninstall-rollback.log'
    $arguments = @('/x', $productCode, '/qn', '/norestart', '/l*v', $rollbackLog, 'AUDIOPILOT_FAIL_UNINSTALL=1')
    $failedUninstall = Start-Process -FilePath 'msiexec.exe' -ArgumentList (ConvertTo-ProcessArgumentLine $arguments) -Wait -PassThru -WindowStyle Hidden
    if ($failedUninstall.ExitCode -ne 1603 -or (Get-Content -LiteralPath $rollbackLog -Raw) -notmatch 'AudioPilotRollbackProbe') {
        throw 'Uninstall did not fail at the expected deferred rollback probe.'
    }
    $installationRestored = @(Get-UninstallEntries -DisplayName $ProductName).Count -eq 1 -and
        (Test-Path -LiteralPath $cliPath) -and (Get-FileHash -LiteralPath $cliPath -Algorithm SHA256).Hash -eq $cliHash
    $startupRunRestored = (Test-RegistryValueExists -Path $runRegistryPath -Name $ProductName) -and
        (Get-ItemPropertyValue -LiteralPath $runRegistryPath -Name $ProductName) -ceq $exePath
    $startupTaskRestored = (Get-StartupTaskProbeXml -Folder $startupTaskFolder -TaskName $startupTaskName) -ceq $taskXml
    if ((Get-ItemPropertyValue -LiteralPath $senderRegistryPath -Name DisplayName) -cne $ProductName) {
        throw "Uninstall rollback did not restore the notification sender."
    }
    if (-not $installationRestored -or -not $startupRunRestored -or -not $startupTaskRestored) {
        throw "Failed-uninstall rollback: installation=$installationRestored startupRun=$startupRunRestored startupTask=$startupTaskRestored"
    }
    Assert-PathExists -Path $exePath
    Assert-PathExists -Path $userDataSentinelPath
    Write-Host 'Failed-uninstall rollback preserved the application, user data, Run value, and startup task.'
}

if ($VerifyCleanupSafety) {
    $foreignData = Join-Path $logRoot 'unrelated data'
    New-Item -ItemType Directory -Path $foreignData -Force | Out-Null
    $foreignSentinel = Join-Path $foreignData 'must-survive.txt'
    Set-Content -LiteralPath $foreignSentinel -Value 'unrelated user data'
    foreach ($unsafe in @([Environment]::GetFolderPath('UserProfile'), $foreignData)) {
        try {
            Set-ItemProperty -LiteralPath $manufacturerRegistryPath -Name DataFolder -Value $unsafe
            $failureLog = Join-Path $logRoot "cleanup-rejected-$([Guid]::NewGuid().ToString('N')).log"
            $arguments = @('/x', $productCode, '/qn', '/norestart', '/l*v', $failureLog, 'AUDIOPILOT_CLEAN_UNINSTALL=1')
            $attempt = Start-Process -FilePath 'msiexec.exe' -ArgumentList (ConvertTo-ProcessArgumentLine $arguments) -Wait -PassThru -WindowStyle Hidden
            if ($attempt.ExitCode -ne 1603 -or -not (Get-Content -LiteralPath $failureLog -Raw).Contains($resources.InvalidDataFolder, [StringComparison]::Ordinal)) { throw 'Unsafe clean uninstall was not rejected by its folder ownership check.' }
            Assert-PathExists -Path $exePath
            Assert-PathExists -Path $userDataSentinelPath
            Assert-PathExists -Path $foreignSentinel
        }
        finally { Set-ItemProperty -LiteralPath $manufacturerRegistryPath -Name DataFolder -Value $userDataPath }
    }
    $junction = Join-Path $userDataPath 'redirected-test-folder'
    try {
        New-Item -ItemType Junction -Path $junction -Target $foreignData | Out-Null
        $failureLog = Join-Path $logRoot 'cleanup-link-rejected.log'
        $arguments = @('/x', $productCode, '/qn', '/norestart', '/l*v', $failureLog, 'AUDIOPILOT_CLEAN_UNINSTALL=1')
        $attempt = Start-Process -FilePath 'msiexec.exe' -ArgumentList (ConvertTo-ProcessArgumentLine $arguments) -Wait -PassThru -WindowStyle Hidden
        if ($attempt.ExitCode -ne 1603 -or -not (Get-Content -LiteralPath $failureLog -Raw).Contains($resources.InvalidDataFolder, [StringComparison]::Ordinal)) { throw 'Clean uninstall did not reject a redirected child directory.' }
        Assert-PathExists -Path $foreignSentinel
    }
    finally {
        if ((Get-Item -LiteralPath $junction).Attributes -band [IO.FileAttributes]::ReparsePoint) { [IO.Directory]::Delete($junction) }
    }
    Write-Host 'Clean uninstall rejected broad paths, unowned folders, and directory links without removing data.'
}

$uninstallLogPath = Join-Path $logRoot "uninstall-current.log"
$localStateMarker = Join-Path $localStateRoot '.audiopilot-data-owner'
Assert-PathExists -Path $localStateMarker
Assert-AudioPilotMsiSmokeDirectory -Path $localStateRoot -AllowOwnershipMarker
Assert-AudioPilotMsiSmokeDirectory -Path $userDataPath -AllowOwnershipMarker -AllowSmokeSentinel
$localStateFixtures = @{
    'window-placement.json' = '{"Left":100,"Top":100,"Right":700,"Bottom":600,"Dpi":96,"Maximized":false}'
    'update-notification.json' = '"2.0.0"'
    'DEVICES.txt' = 'MSI local device reference fixture'
    'AudioPilot.log' = 'MSI local log fixture'
    'backups/AudioPilot.log.bak' = 'MSI local log backup fixture'
}
$localStateHashes = @{}
foreach ($relative in $localStateFixtures.Keys) {
    $fixture = Join-Path $localStateRoot $relative
    New-Item -ItemType Directory -Force -Path (Split-Path -Parent $fixture) | Out-Null
    New-Item -ItemType File -Path $fixture -Value $localStateFixtures[$relative] | Out-Null
    $localStateHashes[$fixture] = (Get-FileHash -LiteralPath $fixture -Algorithm SHA256).Hash
}
$localUnknownSentinel = Join-Path $localStateRoot ("msi-preserve-{0}.txt" -f [guid]::NewGuid().ToString('N'))
Set-Content -LiteralPath $localUnknownSentinel -Value 'Unrelated local file must survive uninstall.' -Encoding utf8
$roamingSettings = Join-Path $userDataPath 'settings.json'
New-Item -ItemType File -Path $roamingSettings -Value '{}' | Out-Null
$roamingHash = (Get-FileHash -LiteralPath $roamingSettings).Hash
$uninstallProperties = @{}
if ($CleanUninstall) {
    $uninstallProperties["AUDIOPILOT_CLEAN_UNINSTALL"] = "1"
}

# Exercise the shared sender and publisher keys without masking the check for an empty product key below.
$registryProbeName = "AudioPilotSmoke-$([guid]::NewGuid().ToString('N'))"
$registryProbes = [Collections.Generic.List[string]]::new()
try {
    if ($VerifyCleanupSafety) {
        foreach ($key in @($senderRegistryPath, "HKCU:\Software\$ManufacturerName")) {
            New-ItemProperty -LiteralPath $key -Name $registryProbeName -PropertyType String -Value 'preserve' | Out-Null
            $registryProbes.Add($key)
        }
    }
    Invoke-MsiUninstall -ProductCode $productCode -LogPath $uninstallLogPath -Properties $uninstallProperties
    Assert-RegistryValueMissing -Path $senderRegistryPath -Name DisplayName
    foreach ($key in $registryProbes) {
        if ((Get-ItemPropertyValue -LiteralPath $key -Name $registryProbeName) -cne 'preserve') {
            throw "Uninstall changed an unrelated registry value in $key."
        }
    }
    if ($VerifyCleanupSafety) { Write-Host 'Uninstall preserved unrelated notification sender and publisher values.' }
}
finally {
    foreach ($key in $registryProbes) {
        Remove-ItemProperty -LiteralPath $key -Name $registryProbeName -ErrorAction SilentlyContinue
    }
}

$remainingEntries = @(Get-UninstallEntries -DisplayName $ProductName)
if ($remainingEntries.Count -ne 0) {
    throw "Expected uninstall entry to be removed after uninstall, found $($remainingEntries.Count)."
}

Assert-PathMissing -Path $exePath
foreach ($name in $hostFiles) { Assert-PathMissing -Path (Join-Path $installRoot $name) }
Assert-PathMissing -Path $startMenuShortcutPath
Assert-PathMissing -Path $uninstallShortcutPath
Assert-PathMissing -Path $desktopShortcutPath
Assert-PathMissing -Path $cleanUninstallShortcutPath
if (Test-UserPathContains -ExpectedPath $installRoot) {
    throw "MSI uninstall left the AudioPilot install directory in the current-user PATH."
}
Assert-PathExists -Path $userDataSentinelPath
if ($CleanUninstall) { Assert-PathMissing -Path $roamingSettings }
else {
    if ((Get-FileHash -LiteralPath $roamingSettings).Hash -cne $roamingHash) { throw 'Normal uninstall changed settings.' }
    Remove-Item -LiteralPath $roamingSettings
}
foreach ($fixture in $localStateHashes.Keys) {
    if ($CleanUninstall) { Assert-PathMissing -Path $fixture }
    else {
        Assert-PathExists -Path $fixture
        if ((Get-FileHash -LiteralPath $fixture -Algorithm SHA256).Hash -cne $localStateHashes[$fixture]) {
            throw 'Normal uninstall changed saved local state.'
        }
        Remove-Item -LiteralPath $fixture
    }
}
if (-not $CleanUninstall) { [IO.Directory]::Delete((Join-Path $localStateRoot 'backups')) }
Assert-PathExists -Path $localUnknownSentinel
Remove-Item -LiteralPath $localUnknownSentinel
if ($VerifyForeignStartup) {
    if ((Get-ItemPropertyValue -LiteralPath $runRegistryPath -Name $ProductName) -cne $startupExecutable -or
        (Get-StartupTaskProbeXml -Folder $startupTaskFolder -TaskName $startupTaskName) -cne $taskXml) { throw 'Uninstall changed another copy startup registration.' }
    Write-Host 'Uninstall preserved another copy Run value and scheduled task.'
}
elseif ($serviceRegistryIsRemapped -and (Test-RegistryValueExists -Path $runRegistryPath -Name $ProductName)) {
    Write-Warning "Skipping the service-visible startup cleanup assertion because this Codex test host remaps registry writes away from Windows Installer."
}
else {
    Assert-RegistryValueMissing -Path $runRegistryPath -Name $ProductName
}

if ($VerifyUninstallRollback -and -not $VerifyForeignStartup -and (Get-StartupTaskProbeXml -Folder $startupTaskFolder -TaskName $startupTaskName)) {
    throw 'Successful uninstall did not remove the startup task.'
}

if (Test-Path -LiteralPath $manufacturerRegistryPath) {
    throw "Expected current-user AudioPilot registry key to be removed: $manufacturerRegistryPath"
}

if (Test-Path -LiteralPath $userDataSentinelPath) {
    Remove-Item -LiteralPath $userDataSentinelPath -Force
}
if ((Test-Path -LiteralPath $userDataPath -PathType Container) -and -not (Get-ChildItem -LiteralPath $userDataPath -Force)) {
    Remove-Item -LiteralPath $userDataPath -Force
}

Write-Host "MSI smoke test passed."
}
finally {
    try {
        if ($startupTaskProbeCreated -and (Get-StartupTaskProbeXml -Folder $startupTaskFolder -TaskName $startupTaskName)) {
            $startupTaskFolder.DeleteTask($startupTaskName, 0)
        }
        if ($startupProbeCreated) {
            Remove-ItemProperty -LiteralPath $runRegistryPath -Name $ProductName -ErrorAction SilentlyContinue
        }

        $cleanupEntries = @(Get-UninstallEntries -DisplayName $ProductName)
        foreach ($cleanupEntry in $cleanupEntries) {
            $cleanupProductCode = [string]$cleanupEntry.PSChildName
            if (-not [string]::IsNullOrWhiteSpace($cleanupProductCode)) {
                Invoke-MsiUninstall `
                    -ProductCode $cleanupProductCode `
                    -LogPath (Join-Path $logRoot "cleanup-after-smoke-failure.log")
            }
        }
    }
    catch {
        Write-Warning "Failed to clean up the MSI smoke installation automatically: $($_.Exception.Message)"
    }
    finally {
        if ($null -ne $startupTaskFolder) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($startupTaskFolder) }
        if ($null -ne $startupScheduler) { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($startupScheduler) }
        Release-MsiSmokeMutex
    }
}
