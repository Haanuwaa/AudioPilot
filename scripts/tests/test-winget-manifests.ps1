Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repository = [IO.Path]::GetFullPath((Join-Path $PSScriptRoot '../..'))
. (Join-Path $PSScriptRoot '../lib/Msi.ps1')
. (Join-Path $PSScriptRoot '../lib/WinGet.ps1')

function Assert-ManifestRejected {
    param([string]$Path, [string]$Changed, [string]$Reason)

    $original = [IO.File]::ReadAllText($Path)
    try {
        [IO.File]::WriteAllText($Path, $Changed)
        try { & $validator -ManifestRoot $manifestRoot -ReleaseRoot $releaseRoot }
        catch { if ($_.Exception.Message -notlike "*$Reason*") { throw }; return }
        throw "Manifest validation missed: $Reason"
    }
    finally { [IO.File]::WriteAllText($Path, $original) }
}

# Exercise the public download guard without a server or network connection.
if (-not ('WinGetFixtureHandler' -as [type])) {
    Add-Type @'
public sealed class WinGetFixtureHandler : System.Net.Http.HttpMessageHandler {
    public byte[] Body;
    protected override System.Threading.Tasks.Task<System.Net.Http.HttpResponseMessage> SendAsync(
        System.Net.Http.HttpRequestMessage request, System.Threading.CancellationToken token)
        => System.Threading.Tasks.Task.FromResult(new System.Net.Http.HttpResponseMessage {
            Content = new System.Net.Http.ByteArrayContent(Body)
        });
}
'@
}
$handler = [WinGetFixtureHandler]::new()
$client = [Net.Http.HttpClient]::new($handler)
try {
    $handler.Body = [Text.Encoding]::UTF8.GetBytes('original')
    $expected = @{
        Url = 'https://example.invalid/test.msi'
        Length = $handler.Body.Length
        Sha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($handler.Body))
    }
    Assert-AudioPilotWinGetDownload -Client $client @expected
    foreach ($wrong in 'replaced', 'short', 'oversized') {
        $handler.Body = [Text.Encoding]::UTF8.GetBytes($wrong)
        try { Assert-AudioPilotWinGetDownload -Client $client @expected }
        catch { if ($_.Exception.Message -notmatch 'installer differs|download too large') { throw }; continue }
        throw "Unexpected download accepted: $wrong"
    }
}
finally { $client.Dispose() }

$root = Join-Path $repository "artifacts/testresults/winget/$([Guid]::NewGuid().ToString('N'))"
$releaseRoot = Join-Path $root 'release'
$manifestRoot = Join-Path $root 'winget'
New-Item -ItemType Directory -Path $releaseRoot -Force | Out-Null
$generator = Join-Path $repository 'packaging/winget/generate-winget-manifest.ps1'
$validator = Join-Path $PSScriptRoot '../validate-winget-manifests.ps1'
$installer = New-Object -ComObject WindowsInstaller.Installer
$paths = @{}
try {
    foreach ($architecture in @('x86', 'x64', 'arm64')) {
        $path = [IO.Path]::GetFullPath((Join-Path $releaseRoot "AudioPilot-1.0.0-$architecture.msi"))
        $database = $installer.GetType().InvokeMember('OpenDatabase','InvokeMethod',$null,$installer,@($path,3))
        try {
            $sql = @('CREATE TABLE `Property` (`Property` CHAR(72) NOT NULL, `Value` CHAR(0) LOCALIZABLE PRIMARY KEY `Property`)',
                "INSERT INTO ``Property`` (``Property``, ``Value``) VALUES ('ProductVersion', '1.0.0')",
                "INSERT INTO ``Property`` (``Property``, ``Value``) VALUES ('ProductName', 'AudioPilot')",
                "INSERT INTO ``Property`` (``Property``, ``Value``) VALUES ('Manufacturer', 'Haanuwaa')",
                "INSERT INTO ``Property`` (``Property``, ``Value``) VALUES ('ProductCode', '$([Guid]::NewGuid().ToString('B').ToUpperInvariant())')",
                "INSERT INTO ``Property`` (``Property``, ``Value``) VALUES ('UpgradeCode', '{00000000-1111-2222-3333-444444444444}')")
            foreach ($query in $sql) {
                $view = $database.GetType().InvokeMember('OpenView','InvokeMethod',$null,$database,@($query))
                try { $view.GetType().InvokeMember('Execute','InvokeMethod',$null,$view,$null) | Out-Null }
                finally { $view.GetType().InvokeMember('Close','InvokeMethod',$null,$view,$null) | Out-Null; [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($view) }
            }
            $summary = $database.GetType().InvokeMember('SummaryInformation','GetProperty',$null,$database,@(1))
            try {
                $template = if ($architecture -eq 'x86') { 'Intel' } else { $architecture }
                $summary.GetType().InvokeMember('Property','SetProperty',$null,$summary,@(7,"$template;1033")) | Out-Null
                $summary.GetType().InvokeMember('Persist','InvokeMethod',$null,$summary,$null) | Out-Null
            }
            finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($summary) }
            $database.GetType().InvokeMember('Commit','InvokeMethod',$null,$database,$null) | Out-Null
        }
        finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($database) }
        $paths[$architecture] = $path
    }
    $arguments = @{ Version = '1.0.0'; OutputRoot = $manifestRoot; X86InstallerPath = $paths.x86; X64InstallerPath = $paths.x64; Arm64InstallerPath = $paths.arm64 }
    & $generator @arguments
    & $validator -ManifestRoot $manifestRoot -ReleaseRoot $releaseRoot
    $generatedFiles = @(Get-ChildItem -LiteralPath $manifestRoot -Recurse -Filter '*.yaml')
    if ($generatedFiles.Count -ne 20) { throw 'Expected 18 locales, a version and an installer manifest.' }
    $directory = Join-Path $manifestRoot 'h/Haanuwaa/AudioPilot/1.0.0'
    foreach ($entry in @{'en-US'=''; 'zh-TW'='zh-Hant/'; 'zh-CN'='zh-Hans/'; 'pt-BR'='pt-BR/'}.GetEnumerator()) {
        $path = Join-Path $directory "Haanuwaa.AudioPilot.locale.$($entry.Key).yaml"
        $text = [IO.File]::ReadAllText($path)
        if (!$text.Contains("PrivacyUrl: 'https://haanuwaa.github.io/AudioPilot/$($entry.Value)privacy.html'")) {
            throw "Incorrect privacy page for $($entry.Key)."
        }
    }
    $path = Join-Path $directory 'Haanuwaa.AudioPilot.locale.zh-TW.yaml'
    $text = [IO.File]::ReadAllText($path)
    Assert-ManifestRejected $path ($text.Replace('zh-Hant/privacy.html', 'zh-Hans/privacy.html')) 'zh-TW PrivacyUrl mismatch'
    Assert-ManifestRejected $path ($text + "`nPrivacyUrl: 'https://example.invalid/'") 'Duplicate manifest key PrivacyUrl'
    foreach ($file in $generatedFiles) {
        if ([IO.File]::ReadAllText($file.FullName) -notmatch "(?m)^ManifestVersion: '1\.28\.0'\r?$") {
            throw "Generated manifest did not migrate to schema 1.28.0: $($file.Name)"
        }
    }
    foreach ($case in @('wrong-version', 'wrong-architecture')) {
        $bad = $arguments.Clone()
        if ($case -eq 'wrong-version') { $bad.Version = '9.9.9' } else { $bad.X86InstallerPath = $paths.x64 }
        $failed = $false
        try { & $generator @bad } catch { if ($_.Exception.Message -notmatch 'ProductVersion|summary architecture') { throw }; $failed = $true }
        if (-not $failed) { throw "Invalid winget generation accepted: $case" }
        Write-Host "Winget generator rejection passed: $case"
    }
    $manifest = Join-Path $directory 'Haanuwaa.AudioPilot.installer.yaml'
    $codes = @('x86', 'x64', 'arm64' | ForEach-Object { Get-AudioPilotMsiProperty $paths[$_] 'ProductCode' })
    $family = Get-AudioPilotMsiProperty $paths.x64 'UpgradeCode'
    foreach ($case in @(
        @{ Products = @($codes[0], $codes[0], $codes[2]); Families = @($family) * 3; Expected = 'distinct MSI ProductCode' },
        @{ Products = $codes; Families = @($family, $family, $codes[1]); Expected = 'share the MSI UpgradeCode' },
        @{ Products = @($codes[0], [guid]::Empty.ToString('B'), $codes[2]); Families = @($family) * 3; Expected = 'Invalid MSI identifier' }
    )) {
        try { Assert-AudioPilotWinGetMsiCodes -ProductCodes $case.Products -UpgradeCodes $case.Families }
        catch { if ($_.Exception.Message -notlike "*$($case.Expected)*") { throw }; continue }
        throw "WinGet accepted an invalid product family: $($case.Expected)"
    }
    $text = [IO.File]::ReadAllText($manifest)
    $changed = [regex]::Replace($text, '(?m)^    ProductCode: .*', "    ProductCode: '{00000000-1111-2222-3333-444444444444}'")
    Assert-ManifestRejected $manifest $changed 'Registered ProductCode mismatch'
    $changed = $text.Replace("- Architecture: 'x64'", "- Architecture: 'x86'`n- Architecture: 'x64'")
    Assert-ManifestRejected $manifest $changed 'exactly*installers'
    $copy = Join-Path $root 'original-x86.msi'
    Copy-Item -LiteralPath $paths.x86 -Destination $copy
    Copy-Item -LiteralPath $paths.x64 -Destination $paths.x86 -Force
    $failed = $false
    try { & $validator -ManifestRoot $manifestRoot -ReleaseRoot $releaseRoot } catch { if ($_.Exception.Message -notlike '*summary architecture*') { throw }; $failed = $true }
    if (-not $failed) { throw 'Wrong MSI architecture accepted by standalone validator.' }
    Copy-Item -LiteralPath $copy -Destination $paths.x86 -Force
    $database = $installer.GetType().InvokeMember('OpenDatabase','InvokeMethod',$null,$installer,@([string]$paths.x86,1))
    try {
        $view = $database.GetType().InvokeMember('OpenView','InvokeMethod',$null,$database,@("UPDATE ``Property`` SET ``Value``='9.9.9' WHERE ``Property``='ProductVersion'"))
        try { $view.GetType().InvokeMember('Execute','InvokeMethod',$null,$view,$null) | Out-Null }
        finally { $view.GetType().InvokeMember('Close','InvokeMethod',$null,$view,$null) | Out-Null; [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($view) }
        $database.GetType().InvokeMember('Commit','InvokeMethod',$null,$database,$null) | Out-Null
    }
    finally { [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($database) }
    $failed = $false
    try { & $validator -ManifestRoot $manifestRoot -ReleaseRoot $releaseRoot } catch { if ($_.Exception.Message -notlike '*ProductVersion*') { throw }; $failed = $true }
    if (-not $failed) { throw 'Wrong MSI version accepted by standalone validator.' }
    Write-Host 'Winget generation and standalone metadata checks passed.'
}
finally {
    [void][Runtime.InteropServices.Marshal]::FinalReleaseComObject($installer)
    $parent = [IO.Path]::GetFullPath((Join-Path $repository 'artifacts/testresults/winget')) + '\'
    if (-not $root.StartsWith($parent,[StringComparison]::OrdinalIgnoreCase)) { throw 'Unsafe winget fixture cleanup.' }
    Remove-Item -LiteralPath $root -Recurse -Force
}
