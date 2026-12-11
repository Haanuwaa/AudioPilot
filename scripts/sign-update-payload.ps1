[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$PayloadDirectory,
    [Parameter(Mandatory)][string]$ReceiptPath,
    [Parameter(Mandatory)][string]$CertificateThumbprint,
    [Parameter(Mandatory)][string]$SignTool,
    [uri]$TimestampUrl,
    [switch]$TestIdentity
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'lib/PortablePayloadManifest.ps1')
$payload = (Resolve-Path -LiteralPath $PayloadDirectory).Path.TrimEnd([IO.Path]::DirectorySeparatorChar)
$receipt = [IO.Path]::GetFullPath($ReceiptPath)
if ($receipt.StartsWith($payload + [IO.Path]::DirectorySeparatorChar, [StringComparison]::OrdinalIgnoreCase) -or (Test-Path -LiteralPath $receipt)) { throw 'Use a new signing receipt outside the package payload.' }
$files = @(Get-ChildItem -LiteralPath $payload -File -Recurse | Where-Object { Test-AudioPilotFirstPartyBinary -FileName $_.Name } | Sort-Object FullName | ForEach-Object FullName)
foreach ($name in @('AudioPilot.exe', 'AudioPilot.dll', 'AudioPilot.Core.dll', 'AudioPilot.Ui.Shared.dll', 'AudioPilot.WinRT.dll', 'AudioPilot.Cli.exe', 'AudioPilot.Cli.dll', 'AudioPilot.Updater.exe', 'AudioPilot.Updater.dll', 'AudioPilot.Updater.Core.dll', 'AudioPilot.UpdateProtocol.dll', 'AudioPilot.TufBridge.exe')) {
    if ((Join-Path $payload $name) -cnotin $files) { throw "Missing first-party payload file: $name" }
}
$arguments = @{ CertificateThumbprint = $CertificateThumbprint; SignTool = $SignTool; TestIdentity = $TestIdentity }
if ($TimestampUrl) { $arguments.TimestampUrl = $TimestampUrl }
$signed = @(& (Join-Path $PSScriptRoot 'sign-update-artifacts.ps1') -Files $files @arguments)
$certificate = Get-Item -LiteralPath "Cert:\CurrentUser\My\$CertificateThumbprint"
Write-AudioPilotSignedPayloadManifest -PayloadDirectory $payload -Certificate $certificate
$record = @{ schema = 1; stage = 'first-party-payload'; testOnly = [bool]$TestIdentity; files = @($signed | ForEach-Object { @{ name = [IO.Path]::GetRelativePath($payload, $_.Path).Replace('\', '/'); sha256 = $_.Sha256; publisher = $_.Publisher; thumbprint = $_.Thumbprint; timestamped = $_.Timestamped } }) }
[IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($receipt)) | Out-Null
$record | ConvertTo-Json -Depth 6 | Set-Content -LiteralPath $receipt -Encoding utf8NoBOM
Write-Output @{ receipt = $receipt; signed = $signed.Count; testOnly = [bool]$TestIdentity; next = 'Regenerate the payload manifest, package these exact bytes, sign the MSI, then approve the packages before TUF publishing.' }
