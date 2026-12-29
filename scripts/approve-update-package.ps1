[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Package,
    [Parameter(Mandatory)][ValidateSet('msi', 'portable')][string]$Kind,
    [Parameter(Mandatory)][ValidatePattern('^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$')][string]$Version,
    [Parameter(Mandatory)][ValidateSet('win-x64', 'win-x86', 'win-arm64')][string]$Architecture,
    [Parameter(Mandatory)][ValidateSet('self-contained', 'framework-dependent')][string]$Runtime,
    [ValidatePattern('^(0|[1-9]\d*)\.(0|[1-9]\d*)\.(0|[1-9]\d*)$')][string]$MinimumHelperVersion = '1.0.0',
    [Parameter(Mandatory)][string]$CertificateThumbprint,
    [Parameter(Mandatory)][string]$SignTool,
    [Parameter(Mandatory)][string]$OutputManifest,
    [string]$PayloadArchive,
    [uri]$TimestampUrl,
    [switch]$TestIdentity,
    [string]$Verifier,
    [string]$ArtifactSigningProfileSha256,
    [ValidatePattern('^[A-F0-9]{64}$')][string]$BootstrapSha256,
    [ValidateSet('staging','stable')][string]$Channel = 'staging'
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot 'lib/PortablePayloadManifest.ps1')
if ($Channel -cnotin @('stable','staging')) { throw 'Use a canonical approval channel.' }
if ($Channel -ceq 'stable' -and ($TestIdentity -or -not $BootstrapSha256 -or -not $Verifier)) { throw 'Stable approval requires the real verifier and independently supplied bootstrap root pin.' }
if ($Channel -ceq 'staging' -and $ArtifactSigningProfileSha256) { throw 'Artifact Signing is reserved for stable updates.' }
$path = (Resolve-Path -LiteralPath $Package).Path
$output = [IO.Path]::GetFullPath($OutputManifest, $PWD.ProviderPath)
if (Test-Path -LiteralPath $output) { throw 'Use a new approval manifest path.' }
if ([IO.Path]::GetExtension($path) -cne $(if ($Kind -eq 'msi') { '.msi' } else { '.zip' })) { throw 'Package extension does not match its deployment kind.' }
$sign = @{ CertificateThumbprint = $CertificateThumbprint; SignTool = $SignTool; VerifyOnly = $true; TestIdentity = $TestIdentity }
if ($TimestampUrl) { $sign.TimestampUrl = $TimestampUrl }
$certificate = Get-Item -LiteralPath "Cert:\CurrentUser\My\$CertificateThumbprint"
$publisherHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($certificate.RawData))
$profilePin = ''
$dependencies = @()
if ($Channel -ceq 'stable') {
    . (Join-Path $PSScriptRoot 'lib/PublisherVerification.ps1')
    . (Join-Path $PSScriptRoot 'lib/ReleaseArchive.ps1')
    $trusted = Get-Content -LiteralPath (Join-Path $PSScriptRoot '../packaging/updater/stable/update-policy.json') -Raw | ConvertFrom-Json
    if ($trusted.PublisherSha256 -cne $publisherHash -or $trusted.BootstrapSha256 -cne $BootstrapSha256) {
        throw 'Approval certificate or root differs from the stable policy.'
    }
    $profilePin = Get-AudioPilotArtifactSigningPin -Policy $trusted -Expected $ArtifactSigningProfileSha256
    . (Join-Path $PSScriptRoot 'lib/InstallerSigning.ps1')
    $dependencies = @(Get-AudioPilotReviewedDependencyNames)
}

function Confirm-PackageImages([string[]]$Files) {
    if ($Channel -ceq 'stable') {
        Invoke-AudioPilotPublisherVerification -Verifier $Verifier -PublisherSha256 $publisherHash -ArtifactSigningProfileSha256 $profilePin -Files $Files
        return $Files
    }
    & (Join-Path $PSScriptRoot 'sign-update-artifacts.ps1') -Files $Files @sign
}

$heldPackage = [IO.File]::Open($path, [IO.FileMode]::Open, [IO.FileAccess]::Read, [IO.FileShare]::Read)
try {
    $checks = @()
    if ($Kind -eq 'msi') {
        $checks += @(Confirm-PackageImages @($path))
        . (Join-Path $PSScriptRoot 'lib/Msi.ps1')
        Assert-AudioPilotMsiIdentity -Path $path -Version $Version -Architecture $Architecture.Substring(4)
        if ((Get-AudioPilotMsiProperty -Path $path -PropertyName ProductName) -cne 'AudioPilot') { throw 'Unexpected MSI product.' }
        if (-not $PayloadArchive) { throw 'MSI approval requires the exact separately approved portable ZIP.' }
        $payloadZip = [IO.Compression.ZipFile]::OpenRead((Resolve-Path -LiteralPath $PayloadArchive).Path)
        try { $flat = $null -ne $payloadZip.GetEntry('AudioPilot.exe') } finally { $payloadZip.Dispose() }
        $verifyHost = $null
        if (!$TestIdentity) {
            $verifyHost = { param($images) Confirm-PackageImages $images }
        }
        $verifyAction = if ($Channel -ceq 'stable') { $verifyHost } else { $null }
        $checks += @(Assert-AudioPilotMsiPayload -Path $path -PublishArchive (Resolve-Path -LiteralPath $PayloadArchive).Path -FlatArchive:$flat `
            -BrowserArchitecture $Architecture.Substring(4) -VerifyBrowserBinaries $verifyHost -VerifyInstallerActions $verifyAction)
    }
    else {
        Add-Type -AssemblyName System.IO.Compression
        $archive = [IO.Compression.ZipArchive]::new($heldPackage, [IO.Compression.ZipArchiveMode]::Read, $true)
        $temporary = Join-Path ([IO.Path]::GetTempPath()) ('AudioPilot-signature-check-' + [guid]::NewGuid().ToString('N'))
        [IO.Directory]::CreateDirectory($temporary) | Out-Null
        try {
            if ($archive.Entries.Count -gt 2048) { throw 'Too many ZIP entries.' }
            $prefix = if ($null -ne $archive.GetEntry('AudioPilot/AudioPilot.exe')) { 'AudioPilot/' } else { '' }
            $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
            $images = [Collections.Generic.List[string]]::new()
            foreach ($entry in $archive.Entries) {
                if (-not $entry.FullName.StartsWith($prefix, [StringComparison]::Ordinal)) { throw 'Mixed portable archive layouts.' }
                $relative = $entry.FullName.Substring($prefix.Length)
                if (-not $names.Add($relative) -or $relative.EndsWith('/') -or $relative -match '[\\:]|(^|/)\.\.?(/|$)|^/' -or (($entry.ExternalAttributes -shr 16) -band 0xf000) -eq 0xa000) { throw 'Unsafe or duplicate ZIP entry.' }
                $fileName = [IO.Path]::GetFileName($relative)
                if ($relative -cnotin $dependencies -and -not (Test-AudioPilotFirstPartyBinary -FileName $fileName)) { continue }
                if ($entry.Length -le 0 -or $entry.Length -gt 64MB -or $images.Count -ge 64) { throw 'Invalid publisher-signed binary size or count.' }
                $destination = Join-Path $temporary ($relative.Replace('/', [IO.Path]::DirectorySeparatorChar))
                [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($destination)) | Out-Null
                $input = $entry.Open(); $file = [IO.File]::Open($destination, [IO.FileMode]::CreateNew)
                try {
                    $buffer = [byte[]]::new(65536); [long]$copied = 0
                    while (($count = $input.Read($buffer, 0, $buffer.Length)) -gt 0) {
                        $copied += $count
                        if ($copied -gt $entry.Length) { throw 'First-party ZIP entry expanded beyond its declared length.' }
                        $file.Write($buffer, 0, $count)
                    }
                    if ($copied -ne $entry.Length) { throw 'Truncated first-party ZIP entry.' }
                }
                finally { $file.Dispose(); $input.Dispose() }
                if ($relative -cnotin $dependencies) { $images.Add($destination) }
            }
            if ($Channel -ceq 'stable') {
                foreach ($file in Get-AudioPilotDependencySigningInputs $temporary $Architecture) { $images.Add($file) }
            }
            $checks += @(Confirm-PackageImages $images.ToArray())
            Assert-AudioPilotSignedPayloadManifest -Archive $archive -Prefix $prefix -Certificate $certificate
            if (($Runtime -eq 'self-contained') -ne $names.Contains('coreclr.dll')) { throw 'ZIP runtime differs from its staging identity.' }
            $requiredFiles = @('AudioPilot.exe', 'AudioPilot.dll', 'AudioPilot.Core.dll', 'AudioPilot.Ui.Shared.dll', 'AudioPilot.WinRT.dll', 'AudioPilot.Cli.exe', 'AudioPilot.Cli.dll', 'AudioPilot.UpdateProtocol.dll')
            if ($Channel -ceq 'stable') { $requiredFiles += @('AudioPilot.Updater.exe','AudioPilot.Updater.dll','AudioPilot.Updater.Core.dll','AudioPilot.TufBridge.exe') }
            foreach ($required in $requiredFiles + $dependencies) {
                if (-not $names.Contains($required) -or -not (Test-Path -LiteralPath (Join-Path $temporary $required))) { throw "Missing publisher-signed file: $required" }
            }
            if ($Channel -ceq 'stable') {
                $policy = Read-AudioPilotEmbeddedUpdatePolicy (Join-Path $temporary 'AudioPilot.UpdateProtocol.dll')
                if ($policy.Schema -ne 1 -or $policy.Channel -cne 'stable' -or $policy.PublicUpdatesEnabled -isnot [bool] -or
                    -not $policy.PublicUpdatesEnabled -or $null -ne $policy.CandidateVersion -or $policy.PublisherSha256 -cne $publisherHash -or
                    (Get-AudioPilotArtifactSigningPin -Policy $policy) -cne $profilePin -or $policy.BootstrapSha256 -cne $BootstrapSha256 -or
                    [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Convert]::FromBase64String($policy.BootstrapRoot))) -cne $BootstrapSha256) {
                    throw 'Stable package embeds another bootstrap or publisher.'
                }
                # Go -trimpath omits linker flags from build info; check the independent pin in the signed native image.
                $native = [IO.File]::ReadAllBytes((Join-Path $temporary 'AudioPilot.TufBridge.exe'))
                if (-not [Text.Encoding]::ASCII.GetString($native).Contains($BootstrapSha256)) { throw 'Native verifier lacks the independently supplied bootstrap pin.' }
            }
            $actualVersion = [Diagnostics.FileVersionInfo]::GetVersionInfo((Join-Path $temporary 'AudioPilot.exe')).FileVersion
            if ([version]$actualVersion -ne [version]"$Version.0") { throw 'ZIP executable version differs from its staging identity.' }
            $hostFile = [IO.File]::OpenRead((Join-Path $temporary 'AudioPilot.exe'))
            $reader = [Reflection.PortableExecutable.PEReader]::new($hostFile)
            try {
                $expectedMachine = @{ 'win-x64' = 'Amd64'; 'win-x86' = 'I386'; 'win-arm64' = 'Arm64' }[$Architecture]
                if ($reader.PEHeaders.CoffHeader.Machine.ToString() -cne $expectedMachine) { throw 'ZIP executable architecture differs from its staging identity.' }
            }
            finally { $reader.Dispose(); $hostFile.Dispose() }
        }
        finally {
            $archive.Dispose()
            $resolved = [IO.Path]::GetFullPath($temporary)
            if (-not $resolved.StartsWith([IO.Path]::GetFullPath([IO.Path]::GetTempPath()), [StringComparison]::OrdinalIgnoreCase) -or (Get-Item -LiteralPath $resolved -Force).Attributes -band [IO.FileAttributes]::ReparsePoint) { throw 'Unsafe temporary signature directory.' }
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
    $identity = [ordered]@{
        product = 'AudioPilot'; channel = $Channel; version = $Version; kind = $Kind; architecture = $Architecture
        runtime = $Runtime; minimumHelperVersion = $MinimumHelperVersion; windowsPublisherSha256 = $publisherHash
        windowsTrust = $(if ($Channel -ceq 'stable') { 'azure-artifact-signing' } elseif ($TestIdentity) { 'self-signed-staging' } else { 'publicly-trusted' })
    }
    $heldPackage.Position = 0
    $packageHash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($heldPackage))
    $approved = @{ schema = 1; channel = $Channel; packages = @(@{ path = $path; name = [IO.Path]::GetFileName($path); sha256 = $packageHash; identity = $identity }) }
    [IO.Directory]::CreateDirectory([IO.Path]::GetDirectoryName($output)) | Out-Null
    $bytes = [Text.Encoding]::UTF8.GetBytes(($approved | ConvertTo-Json -Depth 8) + [Environment]::NewLine)
    $stream = [IO.File]::Open($output, [IO.FileMode]::CreateNew, [IO.FileAccess]::Write)
    try { $stream.Write($bytes) }
    finally { $stream.Dispose() }
    Write-Output @{ package = $path; checkedSignatures = $checks.Count; publisherSha256 = $publisherHash; testOnly = [bool]$TestIdentity; manifest = $output }
}
finally { $heldPackage.Dispose() }
