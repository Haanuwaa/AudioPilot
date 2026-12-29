# SHA-256 of the original IL files from the signed NuGet packages.
# Review licenses, notices and upstream signatures before changing any entry.
$script:AudioPilotReviewedDependencyHashes = [ordered]@{
    # H.NotifyIcon 2.4.1 and its two companion packages
    'H.GeneratedIcons.System.Drawing.dll' = '062F717DA727DBD18E1EFC180918BD3913E34A80AF693AEBC140E33B9F10EC40'
    'H.NotifyIcon.dll' = '0027E443A6121AF8FB616C0200D3C63BF4ABB72E3C548E119FEE1EAE321A8368'
    'H.NotifyIcon.Wpf.dll' = '1A9BAAF2F4F385B1FE3FD59A35D42FC26341A900E55E8A26F8F10D33410EF360'
    # Microsoft.Xaml.Behaviors.Wpf 1.1.161
    'Microsoft.Xaml.Behaviors.dll' = 'DD0F31CF490D0740B248C781EFBCC036CE4AB44B3FFA40CE7D62C2A9F8880439'
    # NAudio 3.4.0
    'NAudio.Core.dll' = '94AC28C6D6CF52BCC6F9DCF2ADF552CFC6137C59E19BDAD53E1D6731872538B4'
    'NAudio.Wasapi.dll' = '80BC5BBF4D479CDEE622B27062AF67B60F2F870D482F3C8109AB8B13A495FC31'
}

function Get-AudioPilotReviewedDependencyNames {
    $script:AudioPilotReviewedDependencyHashes.Keys
}

# Only the original x86 assembly retains Microsoft's Authenticode signature.
# ReadyToRun produces different bytes for x64 and ARM64. Those need our signature.
function Get-AudioPilotDependencySigningInputs {
    param(
        [Parameter(Mandatory)][string]$PayloadDirectory,
        [Parameter(Mandatory)][ValidateSet('win-x86','win-x64','win-arm64')][string]$RuntimeIdentifier
    )
    $vendor = 'Microsoft.Xaml.Behaviors.dll'
    if ($RuntimeIdentifier -eq 'win-x86') {
        $path = Join-Path $PayloadDirectory $vendor
        $signature = Get-AuthenticodeSignature -LiteralPath $path
        if ((Get-FileHash -LiteralPath $path).Hash -cne $script:AudioPilotReviewedDependencyHashes[$vendor] -or
            $signature.Status -ne 'Valid' -or $signature.SignatureType -ne 'Authenticode' -or !$signature.TimeStamperCertificate -or
            $signature.SignerCertificate.Subject -notmatch '(?:^|, )O=Microsoft Corporation(?:,|$)') {
            throw 'Unexpected Microsoft signature or content for the original x86 XAML behaviors assembly.'
        }
    }
    foreach ($name in Get-AudioPilotReviewedDependencyNames) {
        if ($RuntimeIdentifier -eq 'win-x86' -and $name -ceq $vendor) { continue }
        Join-Path $PayloadDirectory $name
    }
}

function Get-AudioPilotVerifiedDependencyFiles {
    param(
        [Parameter(Mandatory)][string]$PayloadDirectory,
        [Parameter(Mandatory)][ValidateSet('win-x86','win-x64','win-arm64')][string]$RuntimeIdentifier,
        [Parameter(Mandatory)][string]$EvidenceDirectory
    )
    $payload = (Resolve-Path -LiteralPath $PayloadDirectory).Path
    $notices = Join-Path $payload 'licenses/THIRD-PARTY-NOTICES.txt'
    if ((Get-FileHash -LiteralPath $notices).Hash -cne (Get-FileHash -LiteralPath (Join-Path $PSScriptRoot '../../THIRD-PARTY-NOTICES.txt')).Hash) {
        throw 'The vendor license notices are missing or changed.'
    }

    $pins = $script:AudioPilotReviewedDependencyHashes
    $expected = @{}
    if ($RuntimeIdentifier -eq 'win-x86') {
        # The x86 package uses the unmodified NuGet assemblies.
        foreach ($name in $pins.Keys) { $expected[$name] = $pins[$name] }
    } else {
        # Match the IL read by the clean desktop compilation, then its actual native
        # output. Reject substitutions by subsequent CLI or updater publishes.
        $evidence = Get-Item -LiteralPath (Join-Path $EvidenceDirectory "$RuntimeIdentifier.sha256") -ErrorAction Stop
        if ($evidence.Length -gt 64KB -or ($evidence.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'Invalid ReadyToRun signing evidence.'
        }
        foreach ($line in [IO.File]::ReadAllLines($evidence.FullName)) {
            $name, $inputHash, $outputHash = $line.Split('|', 3)
            if ($name -cnotin $pins.Keys) { continue }
            if ($expected.ContainsKey($name) -or $inputHash -cne $pins[$name] -or $outputHash -cnotmatch '^[0-9A-F]{64}$') {
                throw "Unexpected ReadyToRun signing evidence for $name."
            }
            $expected[$name] = $outputHash
        }
    }

    foreach ($name in $pins.Keys) {
        $file = Get-Item -LiteralPath (Join-Path $payload $name) -ErrorAction Stop
        if (!$expected.ContainsKey($name) -or $file.Name -cne $name -or
            ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) -or
            (Get-FileHash -LiteralPath $file.FullName).Hash -cne $expected[$name]) {
            throw "Unverified dependency signing input: $name."
        }
    }
    # Never offer a partial list to a downstream signer.
    Get-AudioPilotDependencySigningInputs $payload $RuntimeIdentifier
}
