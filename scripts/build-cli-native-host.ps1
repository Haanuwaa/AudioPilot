[CmdletBinding()]
param(
    [Parameter(Mandatory)][ValidateSet('x86', 'x64', 'arm64')][string]$Platform,
    [Parameter(Mandatory)][string]$OutputPath,
    [ValidatePattern('^\d+\.\d+\.\d+$')][string]$Version,
    [string]$NuGetPackageRoot
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

if ([string]::IsNullOrWhiteSpace($Version)) {
    [xml]$versionProps = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../Version.props') -Raw
    $Version = ([string]($versionProps.Project.PropertyGroup.AudioPilotVersion | Select-Object -First 1)).Trim()
    if ($Version -cnotmatch '^\d+\.\d+\.\d+$') { throw "Invalid AudioPilotVersion in Version.props: '$Version'" }
}
$versionParts = $Version.Split('.')
$versionComma = "$($versionParts[0]),$($versionParts[1]),$($versionParts[2]),0"
$versionQuad = "$Version.0"

$source = (Resolve-Path (Join-Path $PSScriptRoot '../AudioPilot.CliHost/NativeHost/CliNativeHost.cpp')).Path
$manifestTemplate = (Resolve-Path (Join-Path $PSScriptRoot '../AudioPilot.CliHost/app.manifest')).Path
$outputFile = [IO.Path]::GetFullPath($OutputPath)
$destination = [IO.Path]::GetDirectoryName($outputFile)
if ([string]::IsNullOrWhiteSpace($destination)) { throw "Invalid OutputPath: $OutputPath" }
for ($current = $destination; $current; $current = [IO.Path]::GetDirectoryName($current)) {
    if ((Test-Path -LiteralPath $current) -and ((Get-Item -LiteralPath $current -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw 'Redirected native CLI host output.'
    }
}
New-Item -ItemType Directory -Force -Path $destination | Out-Null

# Locate Microsoft.NETCore.App.Host.win-<Platform> native pack (SDK packs or NuGet cache) for nethost.h, hostfxr.h, and libnethost.lib
$dotnetExe = (Get-Command dotnet -ErrorAction Stop).Source
$dotnetRoot = [IO.Path]::GetDirectoryName($dotnetExe)
$hostPackCandidates = [System.Collections.Generic.List[string]]::new()
$hostPackCandidates.Add((Join-Path $dotnetRoot "packs/Microsoft.NETCore.App.Host.win-$Platform"))
if (-not [string]::IsNullOrWhiteSpace($NuGetPackageRoot)) {
    $hostPackCandidates.Add((Join-Path $NuGetPackageRoot "microsoft.netcore.app.host.win-$Platform"))
}
if (-not [string]::IsNullOrWhiteSpace($env:NUGET_PACKAGES)) {
    $hostPackCandidates.Add((Join-Path $env:NUGET_PACKAGES "microsoft.netcore.app.host.win-$Platform"))
}
if (-not [string]::IsNullOrWhiteSpace($env:USERPROFILE)) {
    $hostPackCandidates.Add((Join-Path $env:USERPROFILE ".nuget/packages/microsoft.netcore.app.host.win-$Platform"))
}

$nativeDir = $hostPackCandidates |
    Where-Object { Test-Path -LiteralPath $_ } |
    ForEach-Object { Get-ChildItem -LiteralPath $_ -Directory } |
    Sort-Object { try { [Version]($_.Name -split '-')[0] } catch { [Version]'0.0.0' } } -Descending |
    ForEach-Object { Join-Path $_.FullName "runtimes/win-$Platform/native" } |
    Where-Object { Test-Path -LiteralPath (Join-Path $_ 'libnethost.lib') } |
    Select-Object -First 1
if ([string]::IsNullOrWhiteSpace($nativeDir)) {
    throw "Could not find libnethost.lib for win-$Platform in .NET SDK packs or NuGet cache (checked: $($hostPackCandidates -join ', '))."
}

$vswhere = Join-Path ${env:ProgramFiles(x86)} 'Microsoft Visual Studio/Installer/vswhere.exe'
if (-not (Test-Path -LiteralPath $vswhere)) { throw 'Visual Studio C++ build tools are required for native AudioPilot.Cli.exe.' }
$installation = & $vswhere -latest -products '*' -property installationPath
if ($LASTEXITCODE -ne 0 -or [string]::IsNullOrWhiteSpace($installation)) { throw 'No Visual Studio installation was found.' }

$savedEnvironment = @{}
foreach ($entry in [Environment]::GetEnvironmentVariables('Process').GetEnumerator()) {
    $savedEnvironment[[string]$entry.Key] = [string]$entry.Value
}

# rc.exe cannot resolve manifest paths at MAX_PATH. Keep per-invocation inputs short
# even when the isolated publish profile lives under a deep checkout.
$objDir = [IO.Directory]::CreateTempSubdirectory('AudioPilot-cli-').FullName
try {
    Import-Module (Join-Path $installation 'Common7/Tools/Microsoft.VisualStudio.DevShell.dll')
    $hostArchitecture = if ([Runtime.InteropServices.RuntimeInformation]::OSArchitecture -eq 'Arm64') { 'arm64' } else { 'x64' }
    Enter-VsDevShell -VsInstallPath $installation -SkipAutomaticLocation -DevCmdArguments "-arch=$Platform -host_arch=$hostArchitecture" | Out-Null
    $vcToolsDir = [Environment]::GetEnvironmentVariable('VCToolsInstallDir', 'Process')
    if ([string]::IsNullOrWhiteSpace($vcToolsDir) -or -not (Test-Path -LiteralPath (Join-Path $vcToolsDir "lib/$Platform/libcpmt.lib"))) {
        throw "Install the Visual Studio MSVC C++ build tools and runtime libraries for $Platform before building native AudioPilot.Cli.exe."
    }

    $generatedManifest = Join-Path $objDir 'AudioPilot.Cli.manifest'
    $manifestXml = [IO.File]::ReadAllText($manifestTemplate).Replace('version="1.0.0.0"', "version=`"$versionQuad`"")
    [IO.File]::WriteAllText($generatedManifest, $manifestXml, [Text.UTF8Encoding]::new($false))

    $rcPath = Join-Path $objDir 'CliNativeHost.rc'
    $resPath = Join-Path $objDir 'CliNativeHost.res'
    $rcContent = @"
#include <winver.h>
1 24 "$($generatedManifest.Replace('\', '\\'))"
VS_VERSION_INFO VERSIONINFO
 FILEVERSION $versionComma
 PRODUCTVERSION $versionComma
 FILEFLAGSMASK VS_FFI_FILEFLAGSMASK
 FILEFLAGS 0x0L
 FILEOS VOS_NT_WINDOWS32
 FILETYPE VFT_APP
 FILESUBTYPE VFT2_UNKNOWN
BEGIN
    BLOCK "StringFileInfo"
    BEGIN
        BLOCK "040904b0"
        BEGIN
            VALUE "CompanyName", "Haanuwaa\0"
            VALUE "FileDescription", "AudioPilot command-line host\0"
            VALUE "FileVersion", "$versionQuad\0"
            VALUE "InternalName", "AudioPilot.Cli\0"
            VALUE "LegalCopyright", "Copyright (c) 2026 Haanuwaa\0"
            VALUE "OriginalFilename", "AudioPilot.Cli.exe\0"
            VALUE "ProductName", "AudioPilot\0"
            VALUE "ProductVersion", "$Version\0"
        END
    END
    BLOCK "VarFileInfo"
    BEGIN
        VALUE "Translation", 0x0409, 1200
    END
END
"@
    [IO.File]::WriteAllText($rcPath, $rcContent, [Text.UTF8Encoding]::new($false))
    & rc.exe /nologo /c 65001 /fo $resPath $rcPath
    if ($LASTEXITCODE -ne 0) { throw "Version resource compilation failed for AudioPilot.Cli.exe ($Platform)." }

    $nethostLib = Join-Path $nativeDir 'libnethost.lib'
    & cl.exe /nologo /utf-8 /std:c++20 /O1 /Os /GL /W4 /WX /MT /EHsc /DUNICODE /D_UNICODE `
        "/I$nativeDir" $source $resPath `
        "/Fo$objDir/CliNativeHost.obj" "/Fe$outputFile" `
        /link /LTCG /OPT:REF /OPT:ICF /MANIFEST:NO /SUBSYSTEM:CONSOLE /DYNAMICBASE /NXCOMPAT "/IMPLIB:$objDir/CliNativeHost.lib" `
        "$nethostLib" kernel32.lib advapi32.lib bcrypt.lib
    if ($LASTEXITCODE -ne 0) { throw "Native AudioPilot.Cli.exe build failed for $Platform." }
}
finally {
    foreach ($entry in [Environment]::GetEnvironmentVariables('Process').GetEnumerator()) {
        $key = [string]$entry.Key
        if (-not $savedEnvironment.ContainsKey($key)) {
            [Environment]::SetEnvironmentVariable($key, $null, 'Process')
        }
    }
    foreach ($entry in $savedEnvironment.GetEnumerator()) {
        [Environment]::SetEnvironmentVariable($entry.Key, $entry.Value, 'Process')
    }
    if (Test-Path -LiteralPath $objDir) { Remove-Item -LiteralPath $objDir -Recurse -Force }
}
