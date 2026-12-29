#Requires -Version 7.3
# Compare payloads without installing or extracting them. Firefox validates the signature.
[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$Draft,
    [Parameter(Mandatory)][ValidatePattern('^[a-fA-F0-9]{64}$')][string]$DraftSha256,
    [Parameter(Mandatory)][string]$Xpi
)

$ErrorActionPreference = 'Stop'
Set-StrictMode -Version Latest
if ((Get-FileHash -LiteralPath $Draft -Algorithm SHA256).Hash -ne $DraftSha256) {
    throw 'The draft does not match the recorded upload hash.'
}

function Get-PayloadHashes([string]$Path, [switch]$SignedPackage) {
    $archive = [IO.Compression.ZipFile]::OpenRead((Get-Item -LiteralPath $Path).FullName)
    try {
        $hashes = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
        $names = [Collections.Generic.HashSet[string]]::new([StringComparer]::OrdinalIgnoreCase)
        foreach ($entry in $archive.Entries) {
            $name = $entry.FullName
            if (-not $names.Add($name)) { throw "Duplicate entry: $name" }
            if ($SignedPackage -and $name -cin @('META-INF/manifest.mf', 'META-INF/mozilla.sf',
                'META-INF/mozilla.rsa', 'META-INF/cose.manifest', 'META-INF/cose.sig')) { continue }
            if ($entry.Length -gt 1MB -or $hashes.Count -ge 100) { throw 'Unexpected AudioPilot package size.' }
            $stream = $entry.Open()
            try {
                if ($name -ceq 'manifest.json') {
                    # AMO rewrites the Windows manifest with LF and no trailing newline.
                    # Preserve every other byte, including property order and duplicate keys.
                    $bytes = [byte[]]::new([int]$entry.Length)
                    $stream.ReadExactly($bytes, 0, $bytes.Length)
                    $utf8 = [Text.UTF8Encoding]::new($false, $true)
                    $text = $utf8.GetString($bytes).Replace("`r`n", "`n") -creplace "`n\z", ""
                    $digest = [Security.Cryptography.SHA256]::HashData($utf8.GetBytes($text))
                    $hashes.Add($name, [Convert]::ToHexString($digest))
                } else {
                    $hashes.Add($name, (Get-FileHash -InputStream $stream -Algorithm SHA256).Hash)
                }
            }
            finally { $stream.Dispose() }
        }
        if ($SignedPackage -and -not ($names.Contains('META-INF/mozilla.rsa') -or $names.Contains('META-INF/cose.sig'))) {
            throw 'Missing Mozilla signature file.'
        }
        return $hashes
    } finally { $archive.Dispose() }
}

$expected = Get-PayloadHashes $Draft
$actual = Get-PayloadHashes $Xpi -SignedPackage
if ($expected.Count -ne $actual.Count) { throw 'Unexpected number of Firefox payload files.' }
foreach ($name in $expected.Keys) {
    if (!$actual.ContainsKey($name) -or $expected[$name] -cne $actual[$name]) { throw "Changed or missing file: $name" }
}
Write-Output "All $($expected.Count) files match after manifest line-ending normalization. Verify the signature separately by installing in release Firefox."
Get-FileHash -LiteralPath $Xpi -Algorithm SHA256
