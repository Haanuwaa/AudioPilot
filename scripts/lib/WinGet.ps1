function Assert-AudioPilotWinGetMsiCodes {
    param([string[]]$ProductCodes, [string[]]$UpgradeCodes)

    # These are three separate products in one MSI major-upgrade family.
    foreach ($code in ($ProductCodes + $UpgradeCodes)) {
        $id = [guid]::Empty
        if (![guid]::TryParseExact($code, 'B', [ref]$id) -or $id -eq [guid]::Empty -or
            $code -cne $id.ToString('B').ToUpperInvariant()) {
            throw "Invalid MSI identifier in WinGet release: $code"
        }
    }
    if ($ProductCodes.Count -ne 3 -or @($ProductCodes | Sort-Object -Unique).Count -ne 3) {
        throw 'WinGet architectures require distinct MSI ProductCode values.'
    }
    if ($UpgradeCodes.Count -ne 3 -or @($UpgradeCodes | Sort-Object -Unique).Count -ne 1) {
        throw 'WinGet architectures must share the MSI UpgradeCode.'
    }
}

function Get-AudioPilotWinGetListings {
    # Reuse the published copy rather than keeping a separate translation catalog for WinGet.
    $site = Join-Path $PSScriptRoot '../../website/locales'
    $installer = Join-Path $PSScriptRoot '../../AudioPilot.Installer/Localization'
    $languages = @(Get-ChildItem -LiteralPath $site -File -Filter '*.json' | ForEach-Object BaseName)
    $cultures = @(Get-ChildItem -LiteralPath $installer -File -Filter '*.wxl' | ForEach-Object BaseName)
    foreach ($culture in $cultures) {
        $code = switch ($culture) {
            'pt-BR' { 'pt-BR' }
            'zh-CN' { 'zh-Hans' }
            'zh-TW' { 'zh-Hant' }
            default { $culture.Split('-')[0] }
        }
        if ($code -cnotin $languages) { throw "Missing website translations for $culture." }
        $copy = Get-Content -LiteralPath (Join-Path $site "$code.json") -Raw -Encoding utf8 | ConvertFrom-Json -AsHashtable
        foreach ($key in 'intro', 'apps', 'rules', 'userGuide') {
            if ($copy[$key] -isnot [string] -or !$copy[$key].Trim() -or
                $copy[$key] -match '[\p{Cc}\u2028-\u202e\ufffd<>\[\]{}]|@@') {
                throw "WinGet needs single-line plain text for $code.$key."
            }
        }
        if ($copy.intro.Length -gt 256) { throw "WinGet short description too long for $code." }
        $url = 'https://haanuwaa.github.io/AudioPilot/'
        if ($code -cne 'en') { $url += "$code/" }
        [pscustomobject]@{
            Culture = $culture
            Type = if ($culture -ceq 'en-US') { 'defaultLocale' } else { 'locale' }
            Home = $url
            ShortDescription = $copy.intro
            Description = "$($copy.apps) $($copy.rules)"
            UserGuide = $copy.userGuide
        }
    }
}

function Assert-AudioPilotWinGetDownload {
    param([Net.Http.HttpClient]$Client, [uri]$Url, [long]$Length, [string]$Sha256)

    # An unauthenticated download exercises the actual installer URL including CDN redirects.
    # Never execute or save the response. Bound both the number of bytes read and the total wait.
    $timeout = [Threading.CancellationTokenSource]::new([TimeSpan]::FromMinutes(3))
    $digest = [Security.Cryptography.IncrementalHash]::CreateHash([Security.Cryptography.HashAlgorithmName]::SHA256)
    $stream = $null
    try {
        $stream = $Client.GetStreamAsync($Url, $timeout.Token).GetAwaiter().GetResult()
        $buffer = [byte[]]::new(128KB)
        $total = 0L
        while (($read = $stream.ReadAsync($buffer, 0, $buffer.Length, $timeout.Token).GetAwaiter().GetResult()) -gt 0) {
            $total += $read
            if ($total -gt $Length) { throw "WinGet download too large: $Url" }
            $digest.AppendData($buffer, 0, $read)
        }
        if ($total -ne $Length -or [Convert]::ToHexString($digest.GetHashAndReset()) -cne $Sha256) {
            throw "Public WinGet installer differs from the local MSI: $Url"
        }
    }
    finally {
        if ($stream) { $stream.Dispose() }
        $digest.Dispose()
        $timeout.Dispose()
    }
}
