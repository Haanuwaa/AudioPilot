# Offline safety checks. Never contact Azure or require a signing identity.
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../lib/ArtifactSigning.ps1')
. (Join-Path $PSScriptRoot '../lib/PublisherVerification.ps1')
. (Join-Path $PSScriptRoot '../lib/PortablePayloadManifest.ps1')

function Assert-Rejected([scriptblock]$Test, [string]$Reason) {
    try { & $Test }
    catch {
        if ($_.Exception.Message -notmatch $Reason) { throw }
        return
    }
    throw "Missing rejection: $Reason"
}

$pin = 'A' * 64
$policy = [pscustomobject]@{ ArtifactSigningProfileSha256 = $pin }
if ((Get-AudioPilotArtifactSigningPin $policy $pin) -cne $pin) { throw 'Wrong pin.' }
Assert-Rejected { Get-AudioPilotArtifactSigningPin $policy ('B' * 64) } 'differs'
Assert-Rejected { Get-AudioPilotArtifactSigningPin ([pscustomobject]@{}) $pin } 'Invalid'
Assert-Rejected { Get-AudioPilotArtifactSigningPin ([pscustomobject]@{}) } 'Invalid'
Assert-Rejected { Get-AudioPilotArtifactSigningPin ([pscustomobject]@{ ArtifactSigningProfileSha256 = "$pin`n" }) } 'Invalid'
Assert-Rejected { Get-AudioPilotArtifactSigningPin ([pscustomobject]@{ ArtifactSigningProfileSha256 = $null }) } 'Invalid'
$document = New-AudioPilotSigningMetadata 'https://eus.codesigning.azure.net/' 'test-account' 'test-profile'
if ($document.Endpoint -cne 'https://eus.codesigning.azure.net' -or 'AzureCliCredential' -in $document.ExcludeCredentials -or
    'InteractiveBrowserCredential' -notin $document.ExcludeCredentials) { throw 'Unexpected Azure metadata.' }
foreach ($url in 'http://eus.codesigning.azure.net','https://eus.codesigning.azure.net.invalid','https://eus.codesigning.azure.net/api') {
    Assert-Rejected { New-AudioPilotSigningMetadata $url 'test-account' 'test-profile' } 'Endpoint'
}
$dir = [IO.Directory]::CreateTempSubdirectory('AudioPilot-SigningTest-')
try {
    $session = @{ Plan=$true; Limit=1; Signed=@{} }
    $statuses = [Collections.Generic.Queue[string]]::new()
    function Get-AuthenticodeSignature([string]$LiteralPath) { @{ Status=$statuses.Dequeue() } }
    $files = foreach ($name in 'AudioPilot.exe','AudioPilot.Cli.exe','AudioPilot.dll') {
        $path = Join-Path $dir.FullName $name
        [IO.File]::WriteAllText($path, [IO.Path]::GetExtension($name))
        $path
    }
    Assert-Rejected { Invoke-AudioPilotArtifactSigning $session @($files[0],$files[0]) } 'Duplicate signing path'
    $statuses.Enqueue('Valid')
    Assert-Rejected { Invoke-AudioPilotArtifactSigning $session @($files[0]) } 'Expected unsigned'
    $batch = @{ Plan=$true; Limit=2; Signed=@{} }
    $statuses.Enqueue('NotSigned')
    $statuses.Enqueue('Valid')
    Assert-Rejected { Invoke-AudioPilotArtifactSigning $batch $files } 'Expected unsigned'
    if ($batch.Signed.Count) { throw 'A rejected batch changed the signing plan.' }

    # The PowerShell location can differ from the process working directory.
    Push-Location -LiteralPath $dir.FullName
    try {
        $approval = @{
            Package = 'AudioPilot.exe'; Kind = 'portable'; Version = '1.0.0'; Architecture = 'win-x64'
            Runtime = 'self-contained'; CertificateThumbprint = 'unused'; SignTool = 'unused'
            OutputManifest = 'AudioPilot.dll'
        }
        Assert-Rejected { & (Join-Path $PSScriptRoot '../approve-update-package.ps1') @approval } 'new approval manifest path'
        $statuses.Enqueue('NotSigned')
        Invoke-AudioPilotArtifactSigning $session @('AudioPilot.exe','AudioPilot.Cli.exe')
        if (@($session.Signed.Values)[0] -notin $files) { throw 'Signing plan retained a relative file path.' }
    }
    finally { Pop-Location }
    Invoke-AudioPilotArtifactSigning $session @($files[1])
    if ($session.Signed.Count -ne 1) { throw 'Duplicate files consumed more than one signature.' }
    Assert-Rejected { Invoke-AudioPilotArtifactSigning $session @($files[2]) } 'limit exceeded'
    Assert-Rejected { Get-AudioPilotSigningInputs $dir.FullName } 'differs'
    if ([IO.File]::ReadAllText($files[0]) -cne '.exe') { throw 'Dry run modified the input.' }
}
finally {
    foreach ($item in $dir.GetFiles()) { $item.Delete() }
    $dir.Delete()
}
Write-Host 'Artifact Signing offline checks passed.'
