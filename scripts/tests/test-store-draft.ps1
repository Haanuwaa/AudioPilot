Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../lib/StoreDraft.ps1')
$root = Join-Path ([IO.Path]::GetTempPath()) ("AudioPilot-StoreTest-" + [guid]::NewGuid().ToString('N'))
New-Item -ItemType Directory -Path $root | Out-Null
try {
    $manifest = Join-Path $root 'release-manifest.json'
    $msis = foreach ($arch in 'x86', 'x64', 'arm64') {
        $name = "AudioPilot-1.0.0-$arch.msi"
        $path = Join-Path $root $name
        [IO.File]::WriteAllText($path, $arch)
        @{ file = $name; installerType = 'msi'; architecture = $arch; sizeBytes = $arch.Length; sha256 = (Get-FileHash $path).Hash }
    }
    function Save-Fixture {
        @{ app = 'AudioPilot'; version = '1.0.0'; installers = $msis } | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $manifest
    }
    function Assert-InvalidInputs([string]$expected) {
        try { Get-StoreMsiInputs $root | Out-Null }
        catch { if ($_.Exception.Message -match $expected) { return }; throw }
        throw "Expected validation failure for $expected."
    }
    Save-Fixture
    $packages = @(Get-StoreMsiInputs $root)
    if ($packages.Count -ne 3 -or $packages[1].url -cne 'https://github.com/Haanuwaa/AudioPilot/releases/download/v1.0.0/AudioPilot-1.0.0-x64.msi') {
        throw 'Incorrect candidate Store package URL.'
    }
    $msis[0].architecture = 'x64'
    Save-Fixture
    Assert-InvalidInputs 'Expected one'
    $msis[0].architecture = 'x86'
    $msis[0].file = '../unrelated.msi'
    Save-Fixture
    Assert-InvalidInputs 'Expected one'
    $msis[0].file = 'AudioPilot-1.0.0-x86.msi'
    Save-Fixture
    [IO.File]::WriteAllText((Join-Path $root $msis[0].file), 'abc')
    Assert-InvalidInputs 'differs from release manifest'
    function Get-AuthenticodeSignature([string]$LiteralPath) { return $fake }
    $fake = @{ Status = 'Valid'; SignatureType = 'Authenticode'; SignerCertificate = @{Subject = 'A'; Issuer = 'A'} }
    if ((Get-StoreSignatureStatus 'fixture') -ne 'SelfSigned') { throw 'A locally trusted self-signed certificate passed.' }
    $fake.SignerCertificate.Issuer = 'B'
    if ((Get-StoreSignatureStatus 'fixture') -ne 'LocallyValid') { throw 'A valid embedded signature was rejected.' }
    $fake.SignatureType = 'Catalog'
    if ((Get-StoreSignatureStatus 'fixture') -ne 'EmbeddedSignatureUnconfirmed') { throw 'A catalog signature passed.' }
    $fake.Status = 'NotSigned'
    if ((Get-StoreSignatureStatus 'fixture') -ne 'NotSigned') { throw 'An unsigned file passed.' }
    Write-Output 'Store preparation fixtures passed.'
}
finally {
    if ([IO.Path]::GetFileName($root) -cmatch '^AudioPilot-StoreTest-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $root -Recurse -Force
    }
}
