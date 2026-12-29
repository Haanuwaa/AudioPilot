# Only the three public metadata fields are copied. Never honor credential or URL
# overrides from a downloaded profile document.
function New-AudioPilotSigningMetadata {
    param(
        [Parameter(Mandatory)][ValidatePattern('^https://[a-z0-9]+\.codesigning\.azure\.net/?\z')][string]$Endpoint,
        [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9-]+\z')][string]$Account,
        [Parameter(Mandatory)][ValidatePattern('^[A-Za-z0-9-]+\z')][string]$Profile
    )
    @{
        Endpoint = $Endpoint.TrimEnd('/')
        CodeSigningAccountName = $Account
        CertificateProfileName = $Profile
        ExcludeCredentials = @('EnvironmentCredential', 'ManagedIdentityCredential', 'WorkloadIdentityCredential',
            'SharedTokenCacheCredential', 'VisualStudioCredential', 'VisualStudioCodeCredential',
            'AzurePowerShellCredential', 'AzureDeveloperCliCredential', 'InteractiveBrowserCredential')
    }
}

function Assert-AudioPilotSigningTools([string]$SignTool, [string]$Dlib) {
    if ([IO.Path]::GetFileName($SignTool) -ne 'signtool.exe' -or [IO.Path]::GetFileName($Dlib) -ne 'Azure.CodeSigning.Dlib.dll') {
        throw 'Use the Windows SDK SignTool and Microsoft Artifact Signing client.'
    }
    foreach ($file in $SignTool, $Dlib) {
        $signature = Get-AuthenticodeSignature -LiteralPath $file
        if ($signature.Status -ne 'Valid' -or $signature.SignerCertificate.Subject -notmatch '(?:^|, )O=Microsoft Corporation(?:,|$)') {
            throw 'The signing tools must have valid Microsoft signatures.'
        }
    }
}

function Invoke-AudioPilotArtifactSigning {
    param(
        [Parameter(Mandatory)][hashtable]$Session,
        [Parameter(Mandatory)][string[]]$Files
    )
    # Deduplicate within this invocation only. Never reuse an external signature cache.
    $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $unique = @{}
    $targets = foreach ($path in $Files) {
        $item = Get-Item -LiteralPath $path -Force
        if (!$seen.Add($item.FullName)) { throw 'Duplicate signing path.' }
        if ($item.Extension -notin '.dll','.exe','.msi' -or $item.PSIsContainer -or $item.LinkType) {
            throw 'Expected a regular signing input.'
        }
        # Keep PowerShell checks and .NET copies on the same file after Set-Location.
        $path = $item.FullName
        $digest = (Get-FileHash -LiteralPath $path -Algorithm SHA256).Hash
        if (!$Session.Signed.ContainsKey($digest)) { $unique[$digest] = $path }
        [pscustomobject]@{ Path=$path; Digest=$digest }
    }
    if ($Session.Signed.Count + $unique.Count -gt $Session.Limit) { throw 'Artifact signing limit exceeded.' }
    if ($Session.Plan) {
        foreach ($key in $unique.Keys) {
            if ((Get-AuthenticodeSignature -LiteralPath $unique[$key]).Status -ne 'NotSigned') {
                throw "Expected unsigned signing-plan input: $($unique[$key])"
            }
        }
        foreach ($key in $unique.Keys) { $Session.Signed[$key] = $unique[$key] }
        return
    }
    $temp = [IO.Directory]::CreateTempSubdirectory('AudioPilot-Sign-')
    try {
        $metadata = Join-Path $temp.FullName 'metadata.json'
        $Session.Metadata | ConvertTo-Json | Set-Content -LiteralPath $metadata -Encoding utf8NoBOM
        $pending = @{}
        foreach ($key in $unique.Keys) {
            $path = $unique[$key]
            $copy = Join-Path $temp.FullName ($key + [IO.Path]::GetExtension($path))
            [IO.File]::Copy($path,$copy)
            if ((Get-FileHash -LiteralPath $copy).Hash -cne $key -or
                (Get-AuthenticodeSignature -LiteralPath $copy).Status -ne 'NotSigned') {
                throw "Expected unchanged unsigned input: $path"
            }
            $pending[$key] = $copy
        }
        if ($pending.Count) {
            $copies = @($pending.Values)
            & $Session.Tool sign /q /fd SHA256 /tr 'http://timestamp.acs.microsoft.com' /td SHA256 /dlib $Session.Dlib /dmdf $metadata @copies | Out-Null
            if ($LASTEXITCODE) { throw 'Artifact Signing failed. Check the dedicated Azure CLI session, signer role and timestamp service.' }
            & $Session.Tool verify /q /pa /all /tw @copies | Out-Null
            if ($LASTEXITCODE) { throw 'Windows rejected a signature or timestamp.' }
            Invoke-AudioPilotPublisherVerification -Verifier $Session.Verifier -PublisherSha256 $Session.Publisher -ArtifactSigningProfileSha256 $Session.Profile -Files $copies
        }
        foreach ($target in $targets) {
            $key = $target.Digest
            if ($pending.ContainsKey($key)) { $source = $pending[$key] }
            else {
                $cached = $Session.Signed[$key]
                $source = $cached.Path
                if ((Get-FileHash -LiteralPath $source).Hash -cne $cached.Hash) { throw 'Signed input changed.' }
            }
            if ((Get-FileHash -LiteralPath $target.Path).Hash -cne $key) { throw 'Input changed during signing.' }
            $signedHash = (Get-FileHash -LiteralPath $source).Hash
            [IO.File]::Copy($source, $target.Path, $true)
            if ((Get-FileHash -LiteralPath $target.Path).Hash -cne $signedHash) { throw 'Signed copy mismatch.' }
            $Session.Signed[$key] = @{ Path=$target.Path; Hash=$signedHash }
        }
    }
    finally {
        foreach ($item in $temp.GetFiles()) { $item.Delete() }
        $temp.Delete()
    }
}

function Get-AudioPilotSigningInputs([string]$PayloadDirectory) {
    $expected = @(
        'AudioPilot.exe','AudioPilot.dll','AudioPilot.Core.dll','AudioPilot.Ui.Shared.dll','AudioPilot.WinRT.dll',
        'AudioPilot.Cli.exe','AudioPilot.Cli.dll','AudioPilot.Updater.exe','AudioPilot.Updater.dll',
        'AudioPilot.Updater.Core.dll','AudioPilot.UpdateProtocol.dll','AudioPilot.TufBridge.exe'
    )
    $catalogs = Join-Path $PSScriptRoot '../../AudioPilot.Core/Localization'
    foreach ($catalog in Get-ChildItem -LiteralPath $catalogs -File -Filter 'Strings.*.resx') {
        $expected += $catalog.BaseName.Substring('Strings.'.Length) + '/AudioPilot.Core.resources.dll'
    }
    $actual = @(Get-ChildItem -LiteralPath $PayloadDirectory -Recurse -Force -File |
        Where-Object { Test-AudioPilotFirstPartyBinary -FileName $_.Name } |
        ForEach-Object { [IO.Path]::GetRelativePath($PayloadDirectory,$_.FullName).Replace('\','/') })
    if (!$actual.Count -or (Compare-Object $expected $actual -CaseSensitive)) {
        throw 'The desktop signing list differs from the approved binaries and language assemblies.'
    }
    foreach ($name in $expected) { Join-Path $PayloadDirectory $name }
}
