function Get-StoreMsiInputs([string]$ReleaseRoot) {
    $manifest = Get-Content -LiteralPath (Join-Path $ReleaseRoot 'release-manifest.json') -Raw | ConvertFrom-Json
    if ($manifest.app -cne 'AudioPilot' -or $manifest.version -cnotmatch '^\d+\.\d+\.\d+$' -or @($manifest.installers).Count -ne 3) {
        throw 'Expected one AudioPilot release with all three MSI architectures.'
    }
    foreach ($architecture in 'x86', 'x64', 'arm64') {
        $entry = @($manifest.installers | Where-Object architecture -CEQ $architecture)
        $name = "AudioPilot-$($manifest.version)-$architecture.msi"
        if ($entry.Count -ne 1 -or $entry[0].file -cne $name -or $entry[0].installerType -cne 'msi') {
            throw "Expected one $name in release-manifest.json."
        }
        $path = Join-Path $ReleaseRoot $name
        $file = Get-Item -LiteralPath $path
        if ($file.Attributes -band [IO.FileAttributes]::ReparsePoint -or $file.Length -ne $entry[0].sizeBytes -or
            (Get-FileHash -Algorithm SHA256 -LiteralPath $path).Hash -ine $entry[0].sha256) {
            throw "Local MSI differs from release manifest or is redirected: $name"
        }
        [pscustomobject]@{
            architecture = $architecture
            version = $manifest.version
            path = $file.FullName
            url = "https://github.com/Haanuwaa/AudioPilot/releases/download/v$($manifest.version)/$name"
            sha256 = $entry[0].sha256
        }
    }
}

function Test-StoreEmbeddedSignature([string]$Path) {
    # PowerShell prefers the catalog when both signatures exist. SignTool verify
    # without /a or a catalog switch checks only the embedded signature.
    if (!(Test-Path -LiteralPath $Path -PathType Leaf)) { return $false }
    $sdk = Join-Path ([Environment]::GetFolderPath('ProgramFilesX86')) 'Windows Kits/10/bin'
    $arch = [Runtime.InteropServices.RuntimeInformation]::ProcessArchitecture.ToString().ToLowerInvariant()
    $versions = Get-ChildItem -LiteralPath $sdk -Directory -ErrorAction SilentlyContinue |
        Where-Object { $_.Name -match '^10\.0\.\d+\.\d+$' } | Sort-Object { [version]$_.Name } -Descending
    foreach ($version in $versions) {
        $tool = Join-Path $version.FullName "$arch/signtool.exe"
        if (!(Test-Path -LiteralPath $tool -PathType Leaf)) { continue }
        $toolSignature = Get-AuthenticodeSignature -LiteralPath $tool
        if ($toolSignature.Status -ne 'Valid' -or $toolSignature.SignerCertificate.Subject -notmatch '(?:^|, )O=Microsoft Corporation(?:,|$)') {
            throw 'A valid Microsoft Windows SDK SignTool is required for embedded signature checks.'
        }
        & $tool verify /pa /all /q ([IO.Path]::GetFullPath($Path)) *> $null
        return $LASTEXITCODE -eq 0
    }
    return $false
}

function Get-StoreSignatureStatus([string]$Path) {
    $signature = Get-AuthenticodeSignature -LiteralPath $Path
    if ($signature.SignerCertificate -and $signature.SignerCertificate.Subject -ceq $signature.SignerCertificate.Issuer) { return 'SelfSigned' }
    if ($signature.Status -ne 'Valid') { return [string]$signature.Status }
    if ($signature.SignatureType -ne 'Authenticode' -or !$signature.SignerCertificate) {
        if ($signature.SignatureType -eq 'Catalog' -and $signature.SignerCertificate -and (Test-StoreEmbeddedSignature $Path)) {
            return 'LocallyValid'
        }
        return 'EmbeddedSignatureUnconfirmed'
    }
    return 'LocallyValid'
}

function Get-StorePeChecks([string]$Path) {
    # Inspect the MSI directly without running its installer, DLLs or custom actions.
    $ids = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    $sizes = @{}
    $names = @{}
    $query = 'SELECT `File`, `FileName`, `FileSize` FROM `File`'
    foreach ($file in Invoke-AudioPilotMsiQuery -Path $Path -Query $query -Columns @('Id','Name','Size')) {
        $ids.Add($file.Id, $file.Id)
        $sizes[$file.Id] = [long]$file.Size
        $names[$file.Id] = ($file.Name -split '\|')[-1]
    }
    if (!$ids.Count) { throw 'No files in MSI payload.' }
    $temporary = Join-Path ([IO.Path]::GetTempPath()) ("AudioPilot-Store-" + [guid]::NewGuid().ToString('N'))
    try {
        $extracted = Expand-AudioPilotMsiPayload -Path $Path -Destination $temporary -FileIds $ids -FileSizes $sizes
        $index = 0
        foreach ($binary in Invoke-AudioPilotMsiQuery -Path $Path -Query 'SELECT `Name` FROM `Binary`' -Columns @('Name')) {
            $id = "Binary.$($binary.Name)"
            $destination = Join-Path $temporary "stream-$index.bin"
            [AudioPilot.Packaging.MsiCabinetReader]::Export($Path, $id, $destination)
            $extracted.Add($id, $destination)
            $names[$id] = $id
            $index++
        }
        foreach ($id in $extracted.Keys | Sort-Object) {
            $file = $extracted[$id]
            $stream = [IO.File]::OpenRead($file)
            try { $isPe = $stream.ReadByte() -eq 0x4D -and $stream.ReadByte() -eq 0x5A }
            finally { $stream.Dispose() }
            if (!$isPe) { continue }
            # Cabinet file IDs have no useful extension. Authenticode needs an appropriate SIP.
            $pe = Join-Path $temporary "image-$index.dll"
            [IO.File]::Move($file, $pe)
            $index++
            [pscustomobject]@{ name = $names[$id]; id = $id; status = Get-StoreSignatureStatus $pe }
        }
    }
    finally {
        if (Test-Path -LiteralPath $temporary) {
            $resolved = (Resolve-Path -LiteralPath $temporary).Path
            $items = @(Get-Item -LiteralPath $resolved) + @(Get-ChildItem -LiteralPath $resolved -Recurse -Force)
            if ([IO.Path]::GetFullPath($temporary) -ne $resolved -or
                [IO.Path]::GetFileName($resolved) -cnotmatch '^AudioPilot-Store-[a-f0-9]{32}$' -or
                @($items | Where-Object { $_.Attributes -band [IO.FileAttributes]::ReparsePoint }).Count) {
                throw 'Unsafe Store inspection cleanup path.'
            }
            Remove-Item -LiteralPath $resolved -Recurse -Force
        }
    }
}
