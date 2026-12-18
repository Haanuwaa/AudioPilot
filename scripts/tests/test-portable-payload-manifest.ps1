Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'

. (Join-Path $PSScriptRoot '../lib/PortablePayloadManifest.ps1')
Add-Type -AssemblyName System.IO.Compression.FileSystem

function New-TestCodeSigningCertificate {
    param(
        [ValidateSet('RSA', 'ECDSA')][string]$Algorithm = 'RSA',
        [switch]$NoCodeSigningEku,
        [switch]$Expired
    )

    $notBefore = if ($Expired) { [DateTimeOffset]::UtcNow.AddDays(-10) } else { [DateTimeOffset]::UtcNow.AddMinutes(-5) }
    $notAfter = if ($Expired) { [DateTimeOffset]::UtcNow.AddDays(-1) } else { [DateTimeOffset]::UtcNow.AddDays(1) }

    if ($Algorithm -eq 'RSA') {
        $key = [Security.Cryptography.RSA]::Create(2048)
        $request = [Security.Cryptography.X509Certificates.CertificateRequest]::new(
            'CN=AudioPilot',
            $key,
            [Security.Cryptography.HashAlgorithmName]::SHA256,
            [Security.Cryptography.RSASignaturePadding]::Pkcs1)
    }
    else {
        $key = [Security.Cryptography.ECDsa]::Create([Security.Cryptography.ECCurve+NamedCurves]::nistP256)
        $request = [Security.Cryptography.X509Certificates.CertificateRequest]::new(
            'CN=AudioPilot',
            $key,
            [Security.Cryptography.HashAlgorithmName]::SHA256)
    }

    try {
        if (-not $NoCodeSigningEku) {
            $oids = [Security.Cryptography.OidCollection]::new()
            [void]$oids.Add([Security.Cryptography.Oid]::new('1.3.6.1.5.5.7.3.3'))
            $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509EnhancedKeyUsageExtension]::new($oids, $false))
        }
        $request.CertificateExtensions.Add([Security.Cryptography.X509Certificates.X509KeyUsageExtension]::new(
            [Security.Cryptography.X509Certificates.X509KeyUsageFlags]::DigitalSignature, $false))
        return $request.CreateSelfSigned($notBefore, $notAfter)
    }
    finally {
        $key.Dispose()
    }
}

function Assert-Throws {
    param([Parameter(Mandatory)][string]$Name, [Parameter(Mandatory)][scriptblock]$Action)
    $threw = $false
    try { & $Action } catch { $threw = $true }
    if (-not $threw) { throw "Expected failure did not occur: $Name" }
}

$root = Join-Path ([IO.Path]::GetTempPath()) ('AudioPilot-manifest-test-' + [guid]::NewGuid().ToString('N'))
[IO.Directory]::CreateDirectory($root) | Out-Null

try {
    foreach ($algo in @('RSA', 'ECDSA')) {
        $cert = New-TestCodeSigningCertificate -Algorithm $algo
        try {
            $pin = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($cert.RawData))
            $payload = Join-Path $root "payload-$algo"
            [IO.Directory]::CreateDirectory((Join-Path $payload 'es')) | Out-Null
            [IO.File]::WriteAllText((Join-Path $payload 'AudioPilot.exe'), 'exe')
            [IO.File]::WriteAllText((Join-Path $payload 'coreclr.dll'), 'runtime')
            [IO.File]::WriteAllText((Join-Path $payload 'AudioPilot.deps.json'), '{}')
            [IO.File]::WriteAllText((Join-Path $payload 'es/AudioPilot.Core.resources.dll'), 'es')

            Write-AudioPilotSignedPayloadManifest -PayloadDirectory $payload -Certificate $cert
            Assert-AudioPilotSignedPayloadManifestDirectory -PayloadDirectory $payload -PublisherSha256 $pin

            $zipPath = Join-Path $root "payload-$algo.zip"
            [IO.Compression.ZipFile]::CreateFromDirectory($payload, $zipPath)
            $zip = [IO.Compression.ZipFile]::OpenRead($zipPath)
            try { Assert-AudioPilotSignedPayloadManifest -Archive $zip -Prefix '' -Certificate $cert }
            finally { $zip.Dispose() }
        }
        finally { $cert.Dispose() }
    }

    $cert = New-TestCodeSigningCertificate -Algorithm RSA
    $otherCert = New-TestCodeSigningCertificate -Algorithm RSA
    $noEkuCert = New-TestCodeSigningCertificate -Algorithm RSA -NoCodeSigningEku
    $expiredCert = New-TestCodeSigningCertificate -Algorithm RSA -Expired
    try {
        $pin = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($cert.RawData))
        $payload = Join-Path $root 'payload-negative'
        [IO.Directory]::CreateDirectory((Join-Path $payload 'es')) | Out-Null
        [IO.File]::WriteAllText((Join-Path $payload 'AudioPilot.exe'), 'exe')
        [IO.File]::WriteAllText((Join-Path $payload 'coreclr.dll'), 'runtime')
        [IO.File]::WriteAllText((Join-Path $payload 'es/AudioPilot.Core.resources.dll'), 'es')
        Write-AudioPilotSignedPayloadManifest -PayloadDirectory $payload -Certificate $cert

        # 1. Wrong publisher pin rejected
        Assert-Throws -Name 'wrong-pin' -Action {
            Assert-AudioPilotSignedPayloadManifestDirectory -PayloadDirectory $payload -PublisherSha256 ('A' * 64)
        }

        # 2. Tampered runtime DLL rejected (dir + zip)
        [IO.File]::WriteAllText((Join-Path $payload 'coreclr.dll'), 'tampered')
        Assert-Throws -Name 'tampered-dir' -Action {
            Assert-AudioPilotSignedPayloadManifestDirectory -PayloadDirectory $payload -PublisherSha256 $pin
        }
        $badZipPath = Join-Path $root 'tampered.zip'
        [IO.Compression.ZipFile]::CreateFromDirectory($payload, $badZipPath)
        Assert-Throws -Name 'tampered-zip' -Action {
            $z = [IO.Compression.ZipFile]::OpenRead($badZipPath)
            try { Assert-AudioPilotSignedPayloadManifest -Archive $z -Prefix '' -Certificate $cert } finally { $z.Dispose() }
        }
        [IO.File]::WriteAllText((Join-Path $payload 'coreclr.dll'), 'runtime')

        # 3. Extra rogue file rejected
        [IO.File]::WriteAllText((Join-Path $payload 'rogue.dll'), 'evil')
        Assert-Throws -Name 'rogue-file' -Action {
            Assert-AudioPilotSignedPayloadManifestDirectory -PayloadDirectory $payload -PublisherSha256 $pin
        }
        Remove-Item -LiteralPath (Join-Path $payload 'rogue.dll') -Force

        # 4. .updater-owned.json allowed in directory, rejected in portable update ZIP
        [IO.File]::WriteAllText((Join-Path $payload '.updater-owned.json'), '{}')
        Assert-AudioPilotSignedPayloadManifestDirectory -PayloadDirectory $payload -PublisherSha256 $pin
        $markerZipPath = Join-Path $root 'marker.zip'
        [IO.Compression.ZipFile]::CreateFromDirectory($payload, $markerZipPath)
        Assert-Throws -Name 'marker-in-zip' -Action {
            $z = [IO.Compression.ZipFile]::OpenRead($markerZipPath)
            try { Assert-AudioPilotSignedPayloadManifest -Archive $z -Prefix '' -Certificate $cert } finally { $z.Dispose() }
        }
        Remove-Item -LiteralPath (Join-Path $payload '.updater-owned.json') -Force

        # 5. Case-mismatch ZIP entry rejected (audiopilot.exe vs AudioPilot.exe)
        $caseZipPath = Join-Path $root 'case-mismatch.zip'
        $caseZip = [IO.Compression.ZipFile]::Open($caseZipPath, [IO.Compression.ZipArchiveMode]::Create)
        try {
            foreach ($f in @(Get-ChildItem -LiteralPath $payload -File -Recurse)) {
                $rel = [IO.Path]::GetRelativePath($payload, $f.FullName).Replace('\', '/')
                if ($rel -ceq 'AudioPilot.exe') { $rel = 'audiopilot.exe' }
                [void][IO.Compression.ZipFileExtensions]::CreateEntryFromFile($caseZip, $f.FullName, $rel)
            }
        }
        finally { $caseZip.Dispose() }
        Assert-Throws -Name 'case-mismatch-zip' -Action {
            $z = [IO.Compression.ZipFile]::OpenRead($caseZipPath)
            try { Assert-AudioPilotSignedPayloadManifest -Archive $z -Prefix '' -Certificate $cert } finally { $z.Dispose() }
        }

        # 6. Non-code-signing cert rejected at write time
        Assert-Throws -Name 'no-eku-cert' -Action {
            Write-AudioPilotSignedPayloadManifest -PayloadDirectory $payload -Certificate $noEkuCert
        }

        # 7. Expired cert rejected at verification time
        $expiredPayload = Join-Path $root 'payload-expired'
        [IO.Directory]::CreateDirectory($expiredPayload) | Out-Null
        [IO.File]::WriteAllText((Join-Path $expiredPayload 'AudioPilot.exe'), 'exe')
        Write-AudioPilotSignedPayloadManifest -PayloadDirectory $expiredPayload -Certificate $expiredCert
        $expiredPin = [Convert]::ToHexString([Security.Cryptography.SHA256]::HashData($expiredCert.RawData))
        Assert-Throws -Name 'expired-cert' -Action {
            Assert-AudioPilotSignedPayloadManifestDirectory -PayloadDirectory $expiredPayload -PublisherSha256 $expiredPin
        }

        # 8. First-party binary predicate matches case-insensitively and skips non-first-party DLLs
        if (-not (Test-AudioPilotFirstPartyBinary -FileName 'AudioPilot.Core.resources.dll') -or
            -not (Test-AudioPilotFirstPartyBinary -FileName 'audiopilot.helper.DLL') -or
            (Test-AudioPilotFirstPartyBinary -FileName 'coreclr.dll')) {
            throw 'Test-AudioPilotFirstPartyBinary returned unexpected result.'
        }
    }
    finally {
        $cert.Dispose()
        $otherCert.Dispose()
        $noEkuCert.Dispose()
        $expiredCert.Dispose()
    }

    Write-Host 'Portable payload manifest checks passed (RSA/ECDSA, directory/ZIP, tamper, rogue, marker, casing, EKU, expiry).'
}
finally {
    if (Test-Path -LiteralPath $root) { Remove-Item -LiteralPath $root -Recurse -Force }
}
