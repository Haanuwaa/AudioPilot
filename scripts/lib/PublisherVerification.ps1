# Stable releases use separate pins for detached portable manifests and
# Authenticode. Never select the trust mode from a package being verified.
function Get-AudioPilotArtifactSigningPin {
    param([Parameter(Mandatory)]$Policy, [string]$Expected)
    $property = $Policy.PSObject.Properties['ArtifactSigningProfileSha256']
    if (!$property -or $property.Value -isnot [string] -or $property.Value -cnotmatch '^[A-F0-9]{64}\z') {
        throw 'Invalid Artifact Signing profile pin.'
    }
    $pin = $property.Value
    if ($Expected -and $Expected -cne $pin) { throw 'Artifact Signing profile differs from the trusted policy.' }
    return $pin
}

function Invoke-AudioPilotPublisherVerification {
    param(
        [Parameter(Mandatory)][string]$Verifier,
        [Parameter(Mandatory)][ValidatePattern('^[a-fA-F0-9]{64}$')][string]$PublisherSha256,
        [Parameter(Mandatory)][ValidateNotNullOrEmpty()][string[]]$Files,
        [string]$ArtifactSigningProfileSha256
    )
    $start = [Diagnostics.ProcessStartInfo]::new((Resolve-Path -LiteralPath $Verifier).Path)
    $start.UseShellExecute = $false
    $start.CreateNoWindow = $true
    $start.RedirectStandardOutput = $true
    $start.RedirectStandardError = $true
    if ($ArtifactSigningProfileSha256 -cnotmatch '^[A-F0-9]{64}\z') { throw 'Invalid Artifact Signing profile pin.' }
    $command = @('verify-artifact-publisher', $ArtifactSigningProfileSha256)
    foreach ($argument in $command + $Files) { $start.ArgumentList.Add($argument) }
    $process = [Diagnostics.Process]::Start($start)
    try {
        $stdout = $process.StandardOutput.ReadToEndAsync()
        $stderr = $process.StandardError.ReadToEndAsync()
        if (-not $process.WaitForExit(60000)) {
            $process.Kill($true)
            $process.WaitForExit()
            throw 'Pinned Windows verification timed out.'
        }
        $null = $stdout.GetAwaiter().GetResult()
        $null = $stderr.GetAwaiter().GetResult()
        if ($process.ExitCode -ne 0) { throw 'Pinned Windows signature verification failed.' }
    }
    finally { $process.Dispose() }
}
