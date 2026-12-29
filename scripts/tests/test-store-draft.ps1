Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
. (Join-Path $PSScriptRoot '../lib/StoreDraft.ps1')
. (Join-Path $PSScriptRoot '../lib/InstallerSigning.ps1')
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
    Push-Location -LiteralPath $root
    try {
        $rejected = $false
        try { & (Join-Path $PSScriptRoot '../prepare-store-submission.ps1') -ReleaseRoot '.' -ReportPath 'release-manifest.json' }
        catch { if ($_.Exception.Message -notmatch 'fresh path') { throw }; $rejected = $true }
        if (!$rejected) { throw 'Store draft ignored an existing file in the current directory.' }
    }
    finally { Pop-Location }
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
    function Test-StoreEmbeddedSignature([string]$Path) { return $Path -eq 'embedded-fixture' }
    if ((Get-StoreSignatureStatus 'embedded-fixture') -ne 'LocallyValid') { throw 'A verified embedded signature was rejected.' }
    $fake.Status = 'NotSigned'
    if ((Get-StoreSignatureStatus 'fixture') -ne 'NotSigned') { throw 'An unsigned file passed.' }

    # Replace the reviewed digests only in this test scope. Never sign these fixtures.
    $files = @(Get-AudioPilotReviewedDependencyNames)
    if ($files.Count -ne 6 -or 'AudioPilot.dll' -in $files) { throw 'Unexpected dependency allowlist.' }
    $licenses = New-Item -ItemType Directory -Path (Join-Path $root 'licenses')
    Copy-Item -LiteralPath (Join-Path $PSScriptRoot '../../THIRD-PARTY-NOTICES.txt') -Destination $licenses.FullName
    $il = [ordered]@{}
    $evidence = Join-Path $root 'win-x64.sha256'
    foreach ($file in $files) {
        $path = Join-Path $root $file
        [IO.File]::WriteAllText($path, "IL $file")
        $il[$file] = (Get-FileHash -LiteralPath $path).Hash
    }
    $script:AudioPilotReviewedDependencyHashes = $il
    $fake = @{ Status='Valid'; SignatureType='Authenticode'; TimeStamperCertificate=$true
        SignerCertificate=@{Subject='O=Microsoft Corporation'} }
    function Test-Selection([string]$Rid, [bool]$Expected) {
        $success = $true
        try { $selected = @(Get-AudioPilotVerifiedDependencyFiles -PayloadDirectory $root -RuntimeIdentifier $Rid -EvidenceDirectory $root) }
        catch {
            if ($_.Exception.Message -notmatch 'Unverified dependency|Unexpected ReadyToRun|Unexpected Microsoft signature') { throw }
            $success = $false
        }
        $expectedCount = if ($Rid -eq 'win-x86') { 5 } else { 6 }
        if ($success -ne $Expected -or ($success -and $selected.Count -ne $expectedCount)) {
            throw "Unexpected dependency verification result for $Rid."
        }
    }
    Test-Selection win-x86 $true
    $fake.Status = 'NotSigned'
    Test-Selection win-x86 $false
    $fake.Status = 'Valid'
    $fake.TimeStamperCertificate = $null
    Test-Selection win-x86 $false
    $fake.TimeStamperCertificate = $true
    $fake.SignerCertificate.Subject = 'O=Other Corporation'
    Test-Selection win-x86 $false
    $fake.SignerCertificate.Subject = 'O=Microsoft Corporation'
    $records = foreach ($file in $files) {
        $path = Join-Path $root $file
        [IO.File]::WriteAllText($path, "R2R $file")
        "$file|$($il[$file])|$((Get-FileHash -LiteralPath $path).Hash)"
    }
    [IO.File]::WriteAllLines($evidence, [string[]]$records)
    Test-Selection win-x64 $true
    Test-Selection win-x86 $false
    [IO.File]::AppendAllText($evidence, $records[0])
    Test-Selection win-x64 $false
    [IO.File]::WriteAllText($evidence, ($records -join "`n").Replace($il[$files[0]], ('0' * 64)))
    Test-Selection win-x64 $false
    [IO.File]::WriteAllLines($evidence, [string[]]$records)
    [IO.File]::AppendAllText($path, 'changed after publish')
    Test-Selection win-x64 $false
    Write-Output 'Store preparation fixtures passed.'
}
finally {
    if ([IO.Path]::GetFileName($root) -cmatch '^AudioPilot-StoreTest-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $root -Recurse -Force
    }
}
