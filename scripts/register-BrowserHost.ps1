# Run in the extracted companion folder. The portable and installed app never run this script.
[CmdletBinding(SupportsShouldProcess, DefaultParameterSetName='Install')]
param(
    [Parameter(ParameterSetName='Remove', Mandatory)] [switch] $Remove,
    [Parameter(ParameterSetName='Install')] [string] $ApplicationPath
)

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$hostName = 'com.audiopilot.browser'
$exe = Join-Path $PSScriptRoot 'AudioPilot.BrowserHost.exe'
$chromium = Join-Path $PSScriptRoot 'audiopilot.chromium.json'
$gecko = Join-Path $PSScriptRoot 'audiopilot.gecko.json'
$locations = [ordered]@{
    "Software\Microsoft\Edge\NativeMessagingHosts\$hostName" = $chromium
    "Software\Google\Chrome\NativeMessagingHosts\$hostName" = $chromium
    "Software\Mozilla\NativeMessagingHosts\$hostName" = $gecko
}
if (-not $Remove -and ($exe -notmatch '^[A-Za-z]:\\' -or $exe.Length -gt 250 -or
    -not [IO.File]::Exists($exe) -or [IO.DriveInfo]::new([IO.Path]::GetPathRoot($exe)).DriveType -ne 'Fixed')) {
    throw 'Extract the companion to a permanent local folder on a fixed drive before registering.'
}
$operation = if ($Remove) { 'Unregister' } else { 'Register' }
if (-not $PSCmdlet.ShouldProcess($exe, "$operation AudioPilot browser companion for current user")) { return }

function Test-CompanionRegistration([Microsoft.Win32.RegistryKey]$Key, [string]$Manifest) {
    $pairedApp = $Key.GetValue('AudioPilotApplication', $null, 'DoNotExpandEnvironmentNames')
    return $Key.ValueCount -eq 2 -and -not $Key.SubKeyCount -and
        $pairedApp -and ($Remove -or [string]::Equals($pairedApp, $ApplicationPath, [StringComparison]::OrdinalIgnoreCase)) -and
        [string]::Equals($Key.GetValue('', $null, 'DoNotExpandEnvironmentNames'), $Manifest, [StringComparison]::OrdinalIgnoreCase) -and
        $Key.GetValueKind('') -eq 'String' -and $Key.GetValueKind('AudioPilotApplication') -eq 'String'
}

$hkcu = [Microsoft.Win32.RegistryKey]::OpenBaseKey('CurrentUser', 'Registry64')
$added = [Collections.Generic.List[string]]::new()
$created = [Collections.Generic.List[string]]::new()
try {
    if (-not $Remove) {
        $install = $hkcu.OpenSubKey('Software\Haanuwaa\AudioPilot')
        if ($null -eq $install) { throw 'Install the matching AudioPilot MSI first.' }
        try {
            $folder = $install.GetValue('InstallFolder', $null, 'DoNotExpandEnvironmentNames')
            if (-not $folder -or $install.GetValueKind('InstallFolder') -ne 'String' -or
                $install.GetValue('BrowserHost') -ne [IO.Path]::Combine($folder, 'AudioPilot.BrowserHost.exe')) {
                throw 'Install or repair the matching AudioPilot MSI first.'
            }
            $installedApp = [IO.Path]::Combine($folder, 'AudioPilot.exe')
            if ($ApplicationPath -and -not [string]::Equals($ApplicationPath, $installedApp, [StringComparison]::OrdinalIgnoreCase)) {
                throw 'The companion can pair only with the current MSI installation.'
            }
            $ApplicationPath = $installedApp
        } finally { $install.Dispose() }
        if ($ApplicationPath -notmatch '^[A-Za-z]:\\' -or [IO.Path]::GetFileName($ApplicationPath) -ne 'AudioPilot.exe' -or
            [IO.DriveInfo]::new([IO.Path]::GetPathRoot($ApplicationPath)).DriveType -ne 'Fixed') {
            throw 'Provide -ApplicationPath with the full path of the AudioPilot.exe you trust on a fixed drive.'
        }
        $ApplicationPath = [IO.Path]::GetFullPath($ApplicationPath)
        if (-not [IO.File]::Exists($ApplicationPath)) { throw 'The selected AudioPilot application does not exist.' }
    }
    foreach ($location in $locations.Keys) {
        $key = $hkcu.OpenSubKey($location)
        if ($null -eq $key) { continue }
        try {
            if (-not (Test-CompanionRegistration $key $locations[$location])) {
                throw 'Another registration owns this name. Unregister that companion from its own folder first.'
            }
        } finally { $key.Dispose() }
    }
    $manifests = @{}
    foreach ($manifest in @($chromium, $gecko)) {
        $data = [ordered]@{
            name = $hostName
            type = 'stdio'
            description = 'AudioPilot browser companion'
            path = $exe
        }
        if ($manifest -eq $gecko) {
            $data.allowed_extensions = @('audiopilot@haanuwaa.github.io')
        } else {
            $data.allowed_origins = @('chrome-extension://hniclfljlhijggfocndcmmhjfoghnjhf/')
        }
        $manifests[$manifest] = ConvertTo-Json -InputObject $data -Compress
        if ([IO.File]::Exists($manifest) -and [IO.File]::ReadAllText($manifest) -cne $manifests[$manifest]) {
            throw "Unexpected existing manifest in $PSScriptRoot. Check its contents first."
        }
    }
    if ($Remove) {
        foreach ($location in $locations.Keys) {
            $key = $hkcu.OpenSubKey($location)
            if ($null -eq $key) { continue }
            try {
                if (-not (Test-CompanionRegistration $key $locations[$location])) { throw 'Registration changed during removal.' }
            } finally { $key.Dispose() }
            $hkcu.DeleteSubKey($location, $false)
        }
        foreach ($manifest in $manifests.Keys) {
            if ([IO.File]::Exists($manifest)) { Remove-Item -LiteralPath $manifest }
        }
    } else {
        foreach ($manifest in $manifests.Keys) {
            if ([IO.File]::Exists($manifest)) { continue }
            $stream = [IO.File]::Open($manifest, 'CreateNew', 'Write', 'None')
            try {
                $created.Add($manifest)
                $bytes = [Text.Encoding]::UTF8.GetBytes($manifests[$manifest])
                $stream.Write($bytes, 0, $bytes.Length)
            } finally { $stream.Dispose() }
        }
        foreach ($location in $locations.Keys) {
            $key = $hkcu.CreateSubKey($location)
            try {
                if (Test-CompanionRegistration $key $locations[$location]) { continue }
                if ($key.ValueCount -or $key.SubKeyCount) { throw 'Registration changed during setup.' }
                $key.SetValue('AudioPilotApplication', $ApplicationPath, 'String')
                try { $key.SetValue('', $locations[$location], 'String') }
                catch { $key.DeleteValue('AudioPilotApplication', $false); throw }
                $added.Add($location)
            } finally { $key.Dispose() }
        }
    }
} catch {
    foreach ($location in $added) {
        $key = $hkcu.OpenSubKey($location)
        if ($null -eq $key) { continue }
        try { $owned = Test-CompanionRegistration $key $locations[$location] }
        finally { $key.Dispose() }
        if ($owned) { $hkcu.DeleteSubKey($location, $false) }
    }
    foreach ($manifest in $created) { Remove-Item -LiteralPath $manifest }
    throw
} finally { $hkcu.Dispose() }
Write-Output "$operation complete. Restart AudioPilot and reconnect the browser extension."
