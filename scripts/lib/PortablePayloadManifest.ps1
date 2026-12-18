Set-StrictMode -Version Latest

$script:AudioPilotPayloadManifestName = 'AudioPilot.payload-manifest.json'
$script:AudioPilotPayloadManifestSignatureName = 'AudioPilot.payload-manifest.sig.json'
$script:AudioPilotPayloadManifestFormat = 'AudioPilot.PortablePayloadManifest.v1'
$script:AudioPilotCodeSigningEkuOid = '1.3.6.1.5.5.7.3.3'

function Test-AudioPilotFirstPartyBinary {
    param([Parameter(Mandatory)][string]$FileName)
    $leaf = [IO.Path]::GetFileName($FileName)
    return $leaf.StartsWith('AudioPilot', [StringComparison]::OrdinalIgnoreCase) -and
        ($leaf.EndsWith('.exe', [StringComparison]::OrdinalIgnoreCase) -or $leaf.EndsWith('.dll', [StringComparison]::OrdinalIgnoreCase))
}

function Test-AudioPilotSafeRelativePayloadPath {
    param([Parameter(Mandatory)][string]$RelativePath)
    if ([string]::IsNullOrEmpty($RelativePath) -or $RelativePath.Contains(':') -or $RelativePath.Contains('\') -or [IO.Path]::IsPathRooted($RelativePath)) {
        return $false
    }
    foreach ($segment in $RelativePath.Split('/')) {
        if ($segment -ceq '' -or $segment -ceq '.' -or $segment -ceq '..' -or $segment.EndsWith(' ') -or $segment.EndsWith('.')) {
            return $false
        }
        $stem = ($segment.Split('.', 2))[0].ToUpperInvariant()
        if ($stem -in @('CON','PRN','AUX','NUL','COM1','COM2','COM3','COM4','COM5','COM6','COM7','COM8','COM9','LPT1','LPT2','LPT3','LPT4','LPT5','LPT6','LPT7','LPT8','LPT9')) {
            return $false
        }
    }
    return $true
}

function Assert-AudioPilotNoReparsePoint {
    param([Parameter(Mandatory)][string]$Path)
    for ($current = [IO.Path]::GetFullPath($Path); $current; $current = [IO.Path]::GetDirectoryName($current)) {
        if ((Test-Path -LiteralPath $current) -and ((Get-Item -LiteralPath $current -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw "Redirected portable manifest path: $current"
        }
    }
}

function Test-AudioPilotCodeSigningEku {
    param([Parameter(Mandatory)][Security.Cryptography.X509Certificates.X509Certificate2]$Certificate)
    foreach ($extension in $Certificate.Extensions) {
        if ($extension -is [Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]) {
            foreach ($oid in $extension.EnhancedKeyUsages) {
                if ($oid.Value -ceq $script:AudioPilotCodeSigningEkuOid) { return $true }
            }
        }
    }
    return $false
}

function Get-AudioPilotManifestSignedPayload {
    param([Parameter(Mandatory)][byte[]]$ManifestBytes)
    $prefix = [Text.Encoding]::UTF8.GetBytes($script:AudioPilotPayloadManifestFormat + "`n")
    $combined = [byte[]]::new($prefix.Length + $ManifestBytes.Length)
    [Array]::Copy($prefix, 0, $combined, 0, $prefix.Length)
    [Array]::Copy($ManifestBytes, 0, $combined, $prefix.Length, $ManifestBytes.Length)
    return $combined
}

function Read-AudioPilotStrictJsonObject {
    param(
        [Parameter(Mandatory)][byte[]]$Bytes,
        [Parameter(Mandatory)][string[]]$RequiredProperties
    )
    $options = [Text.Json.JsonDocumentOptions]@{ AllowTrailingCommas = $false; CommentHandling = [Text.Json.JsonCommentHandling]::Disallow; MaxDepth = 12 }
    $stream = [IO.MemoryStream]::new($Bytes, $false)
    try {
        $document = [Text.Json.JsonDocument]::Parse([IO.Stream]$stream, $options)
        try {
            if ($document.RootElement.ValueKind -ne [Text.Json.JsonValueKind]::Object) {
                throw 'Expected a JSON object.'
            }
            $allowed = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
            foreach ($name in $RequiredProperties) { [void]$allowed.Add($name) }
            $seen = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
            foreach ($property in $document.RootElement.EnumerateObject()) {
                if (-not $allowed.Contains($property.Name) -or -not $seen.Add($property.Name)) {
                    throw "Unexpected or duplicate JSON property: $($property.Name)"
                }
            }
            if ($seen.Count -ne $allowed.Count) {
                throw 'Missing required JSON properties.'
            }
            return $document.RootElement.Clone()
        }
        finally {
            $document.Dispose()
        }
    }
    finally {
        $stream.Dispose()
    }
}

function Read-AudioPilotVerifiedManifestMap {
    param(
        [Parameter(Mandatory)][byte[]]$ManifestBytes,
        [Parameter(Mandatory)][byte[]]$SignatureBytes,
        [Parameter(Mandatory)][string]$ExpectedPublisherSha256,
        [switch]$RequireCurrentValidity
    )

    $sigRoot = Read-AudioPilotStrictJsonObject -Bytes $SignatureBytes -RequiredProperties @('schema', 'certificateDerBase64', 'algorithm', 'signatureBase64')
    $sigSchema = $sigRoot.GetProperty('schema')
    if ($sigSchema.ValueKind -ne [Text.Json.JsonValueKind]::Number -or $sigSchema.GetInt32() -ne 1) {
        throw 'Unsupported portable payload manifest signature schema.'
    }
    $certDerText = $sigRoot.GetProperty('certificateDerBase64')
    $algorithmProp = $sigRoot.GetProperty('algorithm')
    $signatureText = $sigRoot.GetProperty('signatureBase64')
    if ($certDerText.ValueKind -ne [Text.Json.JsonValueKind]::String -or
        $algorithmProp.ValueKind -ne [Text.Json.JsonValueKind]::String -or
        $signatureText.ValueKind -ne [Text.Json.JsonValueKind]::String) {
        throw 'Invalid portable payload manifest signature metadata.'
    }

    $certBytes = [Convert]::FromBase64String($certDerText.GetString())
    $rawSignature = [Convert]::FromBase64String($signatureText.GetString())
    if ($certBytes.Length -eq 0 -or $certBytes.Length -gt 65536 -or $rawSignature.Length -eq 0 -or $rawSignature.Length -gt 4096) {
        throw 'Invalid portable payload manifest signature size.'
    }

    $embeddedCert = [Security.Cryptography.X509Certificates.X509Certificate2]::new([byte[]]$certBytes)
    try {
        $actualPin = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($embeddedCert.RawData))
        if ($actualPin -cne $ExpectedPublisherSha256.ToUpperInvariant()) {
            throw 'Portable payload manifest certificate differs from the approved publisher.'
        }
        if (-not (Test-AudioPilotCodeSigningEku -Certificate $embeddedCert)) {
            throw 'Portable payload manifest certificate lacks the code-signing EKU.'
        }
        if ($RequireCurrentValidity) {
            $now = [DateTime]::UtcNow
            if ($embeddedCert.NotBefore.ToUniversalTime() -gt $now -or $embeddedCert.NotAfter.ToUniversalTime() -le $now) {
                throw 'Portable payload manifest certificate is outside its validity period.'
            }
        }

        $signedPayload = Get-AudioPilotManifestSignedPayload -ManifestBytes $ManifestBytes
        $algorithm = $algorithmProp.GetString()
        $verified = $false
        if ($algorithm -ceq 'RS256') {
            $rsa = [Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPublicKey($embeddedCert)
            if ($null -ne $rsa) {
                try { $verified = $rsa.VerifyData($signedPayload, $rawSignature, [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pkcs1) }
                finally { $rsa.Dispose() }
            }
        }
        elseif ($algorithm -ceq 'ES256') {
            $ecdsa = [Security.Cryptography.X509Certificates.ECDsaCertificateExtensions]::GetECDsaPublicKey($embeddedCert)
            if ($null -ne $ecdsa) {
                try { $verified = $ecdsa.VerifyData($signedPayload, $rawSignature, [Security.Cryptography.HashAlgorithmName]::SHA256) }
                finally { $ecdsa.Dispose() }
            }
        }
        else {
            throw "Unsupported portable payload manifest signature algorithm: $algorithm"
        }

        if (-not $verified) {
            throw 'Portable payload manifest signature verification failed.'
        }
    }
    finally {
        $embeddedCert.Dispose()
    }

    $manifestRoot = Read-AudioPilotStrictJsonObject -Bytes $ManifestBytes -RequiredProperties @('schema', 'format', 'files')
    $schemaProp = $manifestRoot.GetProperty('schema')
    $formatProp = $manifestRoot.GetProperty('format')
    $filesProp = $manifestRoot.GetProperty('files')
    if ($schemaProp.ValueKind -ne [Text.Json.JsonValueKind]::Number -or $schemaProp.GetInt32() -ne 1 -or
        $formatProp.ValueKind -ne [Text.Json.JsonValueKind]::String -or $formatProp.GetString() -cne $script:AudioPilotPayloadManifestFormat -or
        $filesProp.ValueKind -ne [Text.Json.JsonValueKind]::Array) {
        throw 'Portable payload manifest schema or format is invalid.'
    }

    $declared = [Collections.Generic.Dictionary[string, object]]::new([StringComparer]::Ordinal)
    $seenInsensitive = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    $allowedRecordFields = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
    foreach ($field in @('path', 'length', 'sha256')) { [void]$allowedRecordFields.Add($field) }

    foreach ($item in $filesProp.EnumerateArray()) {
        if ($item.ValueKind -ne [Text.Json.JsonValueKind]::Object) { throw 'Invalid portable payload manifest record.' }
        $recordFields = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
        foreach ($prop in $item.EnumerateObject()) {
            if (-not $allowedRecordFields.Contains($prop.Name) -or -not $recordFields.Add($prop.Name)) {
                throw "Unexpected or duplicate portable payload manifest record field: $($prop.Name)"
            }
        }
        if ($recordFields.Count -ne 3) { throw 'Incomplete portable payload manifest record.' }
        $pathProp = $item.GetProperty('path')
        $lengthProp = $item.GetProperty('length')
        $shaProp = $item.GetProperty('sha256')
        if ($pathProp.ValueKind -ne [Text.Json.JsonValueKind]::String -or
            $lengthProp.ValueKind -ne [Text.Json.JsonValueKind]::Number -or
            $shaProp.ValueKind -ne [Text.Json.JsonValueKind]::String) {
            throw 'Invalid portable payload manifest record field type.'
        }
        $entryPath = $pathProp.GetString()
        $entryLength = $lengthProp.GetInt64()
        $entrySha = $shaProp.GetString()
        if (-not (Test-AudioPilotSafeRelativePayloadPath -RelativePath $entryPath) -or
            $entryPath -ieq $script:AudioPilotPayloadManifestName -or
            $entryPath -ieq $script:AudioPilotPayloadManifestSignatureName -or
            $entryPath -ieq '.updater-owned.json' -or
            $entryLength -lt 0 -or
            $entrySha -cnotmatch '^[A-F0-9]{64}$' -or
            -not $seenInsensitive.Add($entryPath)) {
            throw "Invalid or duplicate portable payload manifest record: $entryPath"
        }
        $declared.Add($entryPath, [pscustomobject]@{ Length = $entryLength; Sha256 = $entrySha })
    }

    if ($declared.Count -eq 0 -or $declared.Count -gt 4096) {
        throw 'Portable payload manifest file count is invalid.'
    }
    return $declared
}

function Write-AudioPilotSignedPayloadManifest {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$PayloadDirectory,
        [Parameter(Mandatory)][Security.Cryptography.X509Certificates.X509Certificate2]$Certificate
    )

    $root = (Resolve-Path -LiteralPath $PayloadDirectory).Path.TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar)
    Assert-AudioPilotNoReparsePoint -Path $root
    if (-not $Certificate.HasPrivateKey) {
        throw 'A signing certificate with an accessible private key is required to sign the portable payload manifest.'
    }
    if (-not (Test-AudioPilotCodeSigningEku -Certificate $Certificate)) {
        throw 'A code-signing certificate with EKU 1.3.6.1.5.5.7.3.3 is required to sign the portable payload manifest.'
    }

    $manifestPath = Join-Path $root $script:AudioPilotPayloadManifestName
    $signaturePath = Join-Path $root $script:AudioPilotPayloadManifestSignatureName
    foreach ($existing in @($manifestPath, $signaturePath)) {
        if (Test-Path -LiteralPath $existing) {
            Assert-AudioPilotNoReparsePoint -Path $existing
            Remove-Item -LiteralPath $existing -Force
        }
    }

    foreach ($dir in @(Get-ChildItem -LiteralPath $root -Directory -Recurse -Force)) {
        if ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Payload contains a directory link: $($dir.FullName)"
        }
    }

    $rawFiles = [Collections.Generic.List[object]]::new()
    foreach ($file in @(Get-ChildItem -LiteralPath $root -File -Recurse -Force)) {
        if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Payload contains a file link: $($file.FullName)"
        }
        $relative = [IO.Path]::GetRelativePath($root, $file.FullName).Replace('\', '/')
        if ($relative -ieq $script:AudioPilotPayloadManifestName -or
            $relative -ieq $script:AudioPilotPayloadManifestSignatureName -or
            $relative -ieq '.updater-owned.json') {
            continue
        }
        if (-not (Test-AudioPilotSafeRelativePayloadPath -RelativePath $relative)) {
            throw "Unsafe payload path: $relative"
        }
        $rawFiles.Add([pscustomobject]@{ Relative = $relative; FullName = $file.FullName })
    }

    if ($rawFiles.Count -eq 0) {
        throw 'Cannot sign an empty portable payload manifest.'
    }

    $fileArray = $rawFiles.ToArray()
    [Array]::Sort($fileArray, [Comparison[object]]{ param($a, $b) [StringComparer]::Ordinal.Compare($a.Relative, $b.Relative) })

    $entries = [Collections.Generic.List[object]]::new($fileArray.Length)
    foreach ($item in $fileArray) {
        $stream = [IO.File]::OpenRead($item.FullName)
        try {
            $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream))
            $entries.Add([ordered]@{
                path = $item.Relative
                length = [int64]$stream.Length
                sha256 = $hash
            })
        }
        finally {
            $stream.Dispose()
        }
    }

    $manifestJson = ([ordered]@{
        schema = 1
        format = $script:AudioPilotPayloadManifestFormat
        files = @($entries.ToArray())
    } | ConvertTo-Json -Depth 4 -Compress)
    $manifestBytes = [Text.UTF8Encoding]::new($false).GetBytes($manifestJson)
    [IO.File]::WriteAllBytes($manifestPath, $manifestBytes)

    $signedPayload = Get-AudioPilotManifestSignedPayload -ManifestBytes $manifestBytes
    $algorithm = $null
    $signatureBytes = $null
    $rsa = [Security.Cryptography.X509Certificates.RSACertificateExtensions]::GetRSAPrivateKey($Certificate)
    if ($null -ne $rsa) {
        try {
            $algorithm = 'RS256'
            $signatureBytes = $rsa.SignData($signedPayload, [Security.Cryptography.HashAlgorithmName]::SHA256, [Security.Cryptography.RSASignaturePadding]::Pkcs1)
        }
        finally {
            $rsa.Dispose()
        }
    }
    else {
        $ecdsa = [Security.Cryptography.X509Certificates.ECDsaCertificateExtensions]::GetECDsaPrivateKey($Certificate)
        if ($null -eq $ecdsa) {
            throw 'Unsupported signing certificate key algorithm for portable payload manifest.'
        }
        try {
            $algorithm = 'ES256'
            $signatureBytes = $ecdsa.SignData($signedPayload, [Security.Cryptography.HashAlgorithmName]::SHA256)
        }
        finally {
            $ecdsa.Dispose()
        }
    }

    $signatureJson = ([ordered]@{
        schema = 1
        certificateDerBase64 = [Convert]::ToBase64String($Certificate.RawData)
        algorithm = $algorithm
        signatureBase64 = [Convert]::ToBase64String($signatureBytes)
    } | ConvertTo-Json -Depth 4 -Compress)
    [IO.File]::WriteAllBytes($signaturePath, [Text.UTF8Encoding]::new($false).GetBytes($signatureJson))
}

function Assert-AudioPilotSignedPayloadManifest {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][IO.Compression.ZipArchive]$Archive,
        [AllowEmptyString()][string]$Prefix = '',
        [Parameter(Mandatory)][Security.Cryptography.X509Certificates.X509Certificate2]$Certificate
    )

    function Read-BoundedZipBytes([IO.Compression.ZipArchiveEntry]$Entry, [int]$MaxBytes) {
        if ($Entry.Length -le 0 -or $Entry.Length -gt $MaxBytes) {
            throw "Invalid ZIP entry length: $($Entry.FullName)"
        }
        $stream = $Entry.Open()
        try {
            $memory = [IO.MemoryStream]::new([int]$Entry.Length)
            try {
                $buffer = [byte[]]::new(16384)
                [long]$total = 0
                while (($count = $stream.Read($buffer, 0, $buffer.Length)) -gt 0) {
                    $total += $count
                    if ($total -gt $MaxBytes -or $total -gt $Entry.Length) {
                        throw "ZIP entry exceeded its declared size: $($Entry.FullName)"
                    }
                    $memory.Write($buffer, 0, $count)
                }
                if ($total -ne $Entry.Length) {
                    throw "ZIP entry was truncated: $($Entry.FullName)"
                }
                return $memory.ToArray()
            }
            finally {
                $memory.Dispose()
            }
        }
        finally {
            $stream.Dispose()
        }
    }

    if ($Archive.Entries.Count -eq 0 -or $Archive.Entries.Count -gt 4096) {
        throw 'Invalid portable archive entry count.'
    }

    $manifestEntry = $null
    $signatureEntry = $null
    $payloadEntries = [Collections.Generic.Dictionary[string, IO.Compression.ZipArchiveEntry]]::new([StringComparer]::Ordinal)
    $seenInsensitive = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
    [long]$totalExpanded = 0

    foreach ($entry in $Archive.Entries) {
        if ($entry.Length -lt 0) { throw "Invalid ZIP entry length: $($entry.FullName)" }
        $totalExpanded += $entry.Length
        if ($totalExpanded -gt 1GB) { throw 'Portable archive expanded size exceeds 1 GiB.' }
        if ($entry.FullName.Contains('\') -or -not $entry.FullName.StartsWith($Prefix, [StringComparison]::Ordinal)) {
            throw "Unsafe or mixed portable archive entry: $($entry.FullName)"
        }
        if ((($entry.ExternalAttributes -shr 16) -band 0xf000) -eq 0xa000 -or
            ($entry.ExternalAttributes -band [int][IO.FileAttributes]::ReparsePoint) -ne 0) {
            throw "Unsafe symbolic/reparse ZIP entry: $($entry.FullName)"
        }
        $relative = $entry.FullName.Substring($Prefix.Length)
        if ($relative.EndsWith('/') -or -not (Test-AudioPilotSafeRelativePayloadPath -RelativePath $relative)) {
            throw "Unsafe portable archive path: $relative"
        }
        if (-not $seenInsensitive.Add($relative)) {
            throw "Duplicate or case-colliding portable archive entry: $relative"
        }
        if ($relative -ieq '.updater-owned.json') {
            throw 'Portable update archive must not contain .updater-owned.json.'
        }
        if ($relative -ieq $script:AudioPilotPayloadManifestName) {
            if ($relative -cne $script:AudioPilotPayloadManifestName) { throw 'Non-canonical payload manifest entry name.' }
            $manifestEntry = $entry
            continue
        }
        if ($relative -ieq $script:AudioPilotPayloadManifestSignatureName) {
            if ($relative -cne $script:AudioPilotPayloadManifestSignatureName) { throw 'Non-canonical payload manifest signature entry name.' }
            $signatureEntry = $entry
            continue
        }
        $payloadEntries.Add($relative, $entry)
    }

    if ($null -eq $manifestEntry -or $null -eq $signatureEntry) {
        throw 'Portable archive is missing its signed payload manifest.'
    }

    $manifestBytes = Read-BoundedZipBytes -Entry $manifestEntry -MaxBytes (2MB)
    $signatureBytes = Read-BoundedZipBytes -Entry $signatureEntry -MaxBytes (64KB)
    $expectedPin = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($Certificate.RawData))
    $declared = Read-AudioPilotVerifiedManifestMap -ManifestBytes $manifestBytes -SignatureBytes $signatureBytes -ExpectedPublisherSha256 $expectedPin -RequireCurrentValidity

    if ($payloadEntries.Count -ne $declared.Count) {
        throw 'Portable archive file count differs from its signed payload manifest.'
    }

    $buffer = [byte[]]::new(65536)
    [long]$verifiedBytes = 0
    foreach ($pair in $payloadEntries.GetEnumerator()) {
        $relative = $pair.Key
        $entry = $pair.Value
        if (-not $declared.ContainsKey($relative)) {
            throw "Portable archive contains a file outside the signed payload manifest: $relative"
        }
        $expected = $declared[$relative]
        if ($entry.Length -ne $expected.Length) {
            throw "Portable archive file size differs from signed manifest: $relative"
        }
        $hasher = [Security.Cryptography.IncrementalHash]::CreateHash([Security.Cryptography.HashAlgorithmName]::SHA256)
        $stream = $entry.Open()
        try {
            [long]$copied = 0
            while (($count = $stream.Read($buffer, 0, $buffer.Length)) -gt 0) {
                $copied += $count
                $verifiedBytes += $count
                if ($copied -gt $entry.Length -or $verifiedBytes -gt 1GB) {
                    throw "Portable archive entry exceeded its declared or maximum size: $relative"
                }
                $hasher.AppendData($buffer, 0, $count)
            }
            if ($copied -ne $entry.Length) {
                throw "Portable archive entry was truncated: $relative"
            }
            $hash = [Convert]::ToHexString($hasher.GetHashAndReset())
            if ($hash -cne $expected.Sha256) {
                throw "Portable archive file hash differs from signed manifest: $relative"
            }
        }
        finally {
            $stream.Dispose()
            $hasher.Dispose()
        }
    }
}

function Assert-AudioPilotSignedPayloadManifestDirectory {
    [CmdletBinding()]
    param(
        [Parameter(Mandatory)][string]$PayloadDirectory,
        [Parameter(Mandatory)][ValidatePattern('^[A-Fa-f0-9]{64}$')][string]$PublisherSha256
    )

    $root = (Resolve-Path -LiteralPath $PayloadDirectory).Path.TrimEnd([IO.Path]::DirectorySeparatorChar, [IO.Path]::AltDirectorySeparatorChar)
    Assert-AudioPilotNoReparsePoint -Path $root
    $manifestPath = Join-Path $root $script:AudioPilotPayloadManifestName
    $signaturePath = Join-Path $root $script:AudioPilotPayloadManifestSignatureName
    if (-not (Test-Path -LiteralPath $manifestPath -PathType Leaf) -or -not (Test-Path -LiteralPath $signaturePath -PathType Leaf)) {
        throw 'Payload directory is missing its signed file manifest.'
    }
    Assert-AudioPilotNoReparsePoint -Path $manifestPath
    Assert-AudioPilotNoReparsePoint -Path $signaturePath

    $manifestInfo = Get-Item -LiteralPath $manifestPath
    $sigInfo = Get-Item -LiteralPath $signaturePath
    if ($manifestInfo.Length -le 0 -or $manifestInfo.Length -gt 2MB -or $sigInfo.Length -le 0 -or $sigInfo.Length -gt 64KB) {
        throw 'Payload directory manifest or signature size is invalid.'
    }
    $manifestBytes = [IO.File]::ReadAllBytes($manifestPath)
    $signatureBytes = [IO.File]::ReadAllBytes($signaturePath)
    $declared = Read-AudioPilotVerifiedManifestMap -ManifestBytes $manifestBytes -SignatureBytes $signatureBytes -ExpectedPublisherSha256 $PublisherSha256 -RequireCurrentValidity

    foreach ($dir in @(Get-ChildItem -LiteralPath $root -Directory -Recurse -Force)) {
        if ($dir.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Payload contains a directory link: $($dir.FullName)"
        }
    }

    $actual = [Collections.Generic.Dictionary[string, string]]::new([StringComparer]::Ordinal)
    foreach ($file in @(Get-ChildItem -LiteralPath $root -File -Recurse -Force)) {
        if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Payload contains a file link: $($file.FullName)"
        }
        $relative = [IO.Path]::GetRelativePath($root, $file.FullName).Replace('\', '/')
        if ($relative -ieq $script:AudioPilotPayloadManifestName -or
            $relative -ieq $script:AudioPilotPayloadManifestSignatureName -or
            $relative -ieq '.updater-owned.json') {
            continue
        }
        if (-not (Test-AudioPilotSafeRelativePayloadPath -RelativePath $relative) -or $actual.Count -ge 4096) {
            throw "Invalid payload directory file: $relative"
        }
        $actual.Add($relative, $file.FullName)
    }

    if ($actual.Count -ne $declared.Count) {
        throw 'Payload directory file count differs from its signed manifest.'
    }

    foreach ($pair in $actual.GetEnumerator()) {
        $relative = $pair.Key
        $fullPath = $pair.Value
        if (-not $declared.ContainsKey($relative)) {
            throw "Payload directory contains a file outside its signed manifest: $relative"
        }
        $expected = $declared[$relative]
        $stream = [IO.File]::OpenRead($fullPath)
        try {
            if ($stream.Length -ne $expected.Length) {
                throw "Payload directory file size differs from signed manifest: $relative"
            }
            $hash = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($stream))
            if ($hash -cne $expected.Sha256) {
                throw "Payload directory file hash differs from signed manifest: $relative"
            }
        }
        finally {
            $stream.Dispose()
        }
    }
}
