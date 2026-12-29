#Requires -Version 7.4
# Local, opt-in Azure Artifact Signing readiness check. Never signs release inputs in place.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$SignTool,
    [Parameter(Mandatory)][string]$Dlib,
    [Parameter(Mandatory)][ValidatePattern('^https://[a-z0-9]+\.codesigning\.azure\.net/?$')][string]$Endpoint,
    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9-]+$')][string]$Account,
    [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9-]+$')][string]$Profile,
    [switch]$SignTestCopy
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$root = (Resolve-Path -LiteralPath (Join-Path $PSScriptRoot '..')).Path
$tool = (Resolve-Path -LiteralPath $SignTool).Path
$client = (Resolve-Path -LiteralPath $Dlib).Path
. (Join-Path $PSScriptRoot 'lib/ArtifactSigning.ps1')
Assert-AudioPilotSigningTools -SignTool $tool -Dlib $client
$document = New-AudioPilotSigningMetadata -Endpoint $Endpoint -Account $Account -Profile $Profile
$inputs = @(Get-ChildItem -Path "$root/AudioPilot/bin/Release/net*-windows*/AudioPilot.dll" -File)
if ($inputs.Count -ne 1 -or (Get-AuthenticodeSignature -LiteralPath $inputs[0].FullName).Status -ne 'NotSigned') {
    throw 'Build one unsigned desktop Release target first.'
}
if (!$SignTestCopy) {
    Write-Output 'Local tools and input checked. No authentication or signing request made.'
    return
}

# Keep the short-lived signed file out of distribution and the credentials out of metadata.
$temp = [IO.Directory]::CreateTempSubdirectory('AudioPilot-Signing-')
try {
    $metadata = Join-Path $temp.FullName 'metadata.json'
    $copy = Join-Path $temp.FullName 'AudioPilot.dll'
    Copy-Item -LiteralPath $inputs[0].FullName -Destination $copy
    $document | ConvertTo-Json | Set-Content -LiteralPath $metadata -Encoding utf8NoBOM
    & $tool sign /q /fd SHA256 /tr 'http://timestamp.acs.microsoft.com' /td SHA256 /dlib $client /dmdf $metadata $copy
    if ($LASTEXITCODE) { throw 'Signing failed. Check authentication, endpoint and certificate profile signer role.' }
    & $tool verify /q /pa /all /tw $copy
    if ($LASTEXITCODE) { throw 'SignTool did not verify the signature and timestamp.' }
    $signed = Get-AuthenticodeSignature -LiteralPath $copy
    if ($signed.Status -ne 'Valid' -or !$signed.TimeStamperCertificate -or $signed.SignatureType -ne 'Authenticode') {
        throw 'Expected a trusted embedded signature and timestamp.'
    }
    $usages = @($signed.SignerCertificate.Extensions |
        Where-Object { $_ -is [Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension] } |
        ForEach-Object { $_.EnhancedKeyUsages.Value })
    $identity = @($usages -match '^1\.3\.6\.1\.4\.1\.311\.97\.\d+\.\d+\.\d+\.\d+$')
    if ('1.3.6.1.5.5.7.3.3' -notin $usages -or '1.3.6.1.4.1.311.97.1.0' -notin $usages -or $identity.Count -ne 1) {
        throw 'Inspect the certificate manually. Expected an Artifact Signing Public Trust profile.'
    }
    [pscustomobject]@{ Signature = 'Valid'; Timestamped = $true; ProfileEku = $identity[0]; ArtifactSigningProfileSha256 = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData([Text.Encoding]::ASCII.GetBytes($identity[0]))); TestOnly = $true }
}
finally {
    foreach ($name in 'AudioPilot.dll', 'metadata.json') { [IO.File]::Delete((Join-Path $temp.FullName $name)) }
    $temp.Delete()
}
