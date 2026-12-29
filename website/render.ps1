# Catalog text is escaped before inserting the approved links, emphasis and code.
function Read-SiteStrings([string]$Locale, $English) {
    $path = Join-Path $repo "website/locales/$Locale.json"
    $raw = Get-Content -LiteralPath $path -Raw
    $catalog = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    $json = [System.Text.Json.JsonDocument]::Parse($raw)
    try {
        foreach ($property in $json.RootElement.EnumerateObject()) {
            if (!$catalog.TryAdd($property.Name, $property.Value.GetString())) {
                throw "Duplicate website key for $Locale.$($property.Name)"
            }
        }
    }
    finally { $json.Dispose() }
    if ($English -and (Compare-Object @($English.Keys) @($catalog.Keys) -CaseSensitive)) {
        throw "Website keys differ for $Locale."
    }
    foreach ($key in $catalog.Keys) {
        $value = $catalog[$key]
        if ($value -isnot [string] -or !$value.Trim() -or $value -match '@@|[<>\x00-\x1f\u202a-\u202e\ufffd]') {
            throw "Invalid text for $Locale.$key"
        }
        if (!$English) { continue }
        # Phrases can change order. Only balanced, non-nested spans are supported.
        $pattern = '\{[a-zA-Z]+\}|\[(\d+)\][^\[\]{}]+\[/\1\]'
        if ($English[$key] -notmatch '[{}\[\]]' -and $value -notmatch '[{}\[\]]') { continue }
        $original = [regex]::Matches($English[$key], '\{\w+\}|\[\d+\]') | ForEach-Object Value | Sort-Object
        $actual = [regex]::Matches($value, '\{\w+\}|\[\d+\]') | ForEach-Object Value | Sort-Object
        if (($original -join ',') -cne ($actual -join ',') -or ($value -replace $pattern) -match '[{}\[\]]') {
            throw "Check placeholders in $Locale.$key"
        }
        if ($key -in 'cliLead', 'installerHelp', 'portableHelp', 'verifyHelp') {
            foreach ($literal in [regex]::Matches($English[$key], '\[(\d+)\].+?\[/\1\]')) {
                if (!$value.Contains($literal.Value)) { throw "Changed literal in $Locale.$key" }
            }
        }
    }
    return $catalog
}

function Get-SitePath([string]$Locale, [string]$Page) {
    $prefix = if ($Locale -eq 'en') { '' } else { "$Locale/" }
    if ($Page -eq 'index.html') { return $prefix }
    return "$prefix$Page"
}

function Get-LanguageMenu($Locale, $Page, $RootPath, $Caption) {
    $links = foreach ($code in $languageNames.Keys) {
        $url = $RootPath + (Get-SitePath $code $Page)
        $selected = if ($code -eq $Locale) { ' aria-current="page"' } else { '' }
        $name = [Net.WebUtility]::HtmlEncode($languageNames[$code])
        "<a lang=""$code"" hreflang=""$code"" dir=""auto"" href=""$url""$selected>$name</a>"
    }
    $label = [Net.WebUtility]::HtmlEncode($Caption)
    $native = [Net.WebUtility]::HtmlEncode($languageNames[$Locale])
    return @"
<details class="languages" name="navigation">
  <summary title="$label" aria-label="$label · $native">
    <svg width="18" height="18" viewBox="0 0 24 24" aria-hidden="true" fill="none" stroke="currentColor" stroke-width="1.65">
      <circle cx="12" cy="12" r="9.5"/><ellipse cx="12" cy="12" rx="4.4" ry="9.5"/><path d="M2.5 12h19"/>
    </svg>
    <span>$native</span>
  </summary>
  <nav class="language-list" aria-label="$label">
    $($links -join [Environment]::NewLine)
  </nav>
</details>
"@
}

function Get-SetupLabels([string]$Locale) {
    $name = if ($Locale -eq 'en' -or $Locale -notin $languages) { 'Strings.resx' } else { "Strings.$Locale.resx" }
    [xml]$resources = Get-Content -LiteralPath (Join-Path $repo "AudioPilot.Core/Localization/$name") -Raw
    $labels = @{}
    foreach ($entry in $resources.root.data) { $labels[$entry.name] = $entry.value }
    $ext = $extensionLabels[($browserCodes[$Locale] ?? $Locale)]
    $parts = @($labels.Common_Settings, $labels.Ui_GlobalHotkeys, $labels.Ui_Media, $labels.Browser_Connection)
    if ($parts -contains $null -or $parts -contains '' -or !$labels.Browser_Enable) {
        throw "Missing $Locale browser settings path."
    }
    $arrow = if ($name -eq 'Strings.ar.resx') { ' ← ' } else { ' → ' }
    $terms = @{
        pin = $ext.pin
        remember = $ext.remember
        manage = $ext.manage
        stopSpeech = $labels.Routine_SpeechRevoke
        forgetObs = $labels.Obs_Forget
        undoDeck = $labels.Ui_Undo -replace '_',''
        disable = $labels.Browser_Disable
        disablePath = ($parts + $labels.Browser_Disable) -join $arrow
        enablePath = ($parts + $labels.Browser_Enable) -join $arrow
    }
    foreach ($name in @($terms.Keys)) {
        if (!$terms[$name]) { throw "Missing $Locale setup label $name." }
        $terms[$name] = '<strong dir="auto">' + [Net.WebUtility]::HtmlEncode($terms[$name]) + '</strong>'
    }
    $terms.cliLanguage = '<code dir="ltr">--lang</code>'
    $terms.redact = '<code dir="ltr">media status --json --redact</code>'
    $terms.remove = '<code dir="ltr">-Remove</code>'
    return $terms
}

function Format-SiteText([string]$Key, [string]$Value, $Terms) {
    $text = [Net.WebUtility]::HtmlEncode($Value)
    if ($spans.ContainsKey($Key)) {
        $index = 0
        foreach ($tag in $spans[$Key]) {
            $index++
            $open = if ($tag -in 'strong','code') { "<$tag>" } else { "<a href=""$tag"">" }
            $close = if ($tag -in 'strong','code') { "</$tag>" } else { '</a>' }
            $text = $text.Replace("[$index]", $open).Replace("[/$index]", $close)
        }
    }
    return [regex]::Replace($text, '\{([a-zA-Z]+)\}', {
        param($match)
        $name = $match.Groups[1].Value
        if (!$Terms.ContainsKey($name)) { throw "Unknown token $name for $Key." }
        [string]$Terms[$name]
    })
}

function New-SitePages {
    $baseUrl = 'https://haanuwaa.github.io/AudioPilot/'
    $guide = "$repositoryUrl/blob/main/docs/USER_GUIDE.md"
    $spans = @{
        balanceHelp = 'strong'; routingHelp = 'strong'; cliLead = 'code','code'
        installerHelp = 'code'; portableHelp = 'code'
        verifyHelp = 'strong','strong',"$repositoryUrl/releases/download/v$version/SHA256SUMS.txt"
        noScript = "$repositoryUrl/releases/latest"; systemsHelp = 'strong'
        networkHelp = 'strong'; windowsHelp = "$guide#download-verification-and-windows-warnings"
        startHelp = "$guide#start-here"; updatesHelp = 'strong'
        contactHelp = "$repositoryUrl/discussions","$repositoryUrl/issues"
        firefoxStatus = 'https://addons.mozilla.org/firefox/addon/audiopilot-for-windows/'
        setupIntro = './#download'; spotifyHelp = "$repositoryUrl/blob/main/docs/BROWSER.md"
        stopStep = 'browser-privacy.html'; privacy13 = $repositoryUrl
        limitedUse = 'https://developer.chrome.com/docs/webstore/program-policies/limited-use'
    }
    $browserCodes = @{ 'pt-BR' = 'pt_BR'; 'zh-Hans' = 'zh_CN'; 'zh-Hant' = 'zh_TW' }
    $extensionLabels = Get-Content -LiteralPath (Join-Path $repo 'integrations/browser/messages.json') -Raw | ConvertFrom-Json -AsHashtable
    $notice = ConvertFrom-Markdown -LiteralPath (Join-Path $repo 'integrations/browser/PRIVACY.md')
    $clientKeys = @(
        'archStatus', 'armHint', 'audiopilotOutput', 'audiopilotOutputDark'
        'outputAlt', 'quickAlt', 'cliCopied', 'commentCompletion'
        'playerName', 'playerAlt', 'balanceName', 'balanceAlt'
        'commentDiagnostics', 'commentRoutine', 'commentWatch', 'copied'
        'copy', 'copyCommand', 'copyError', 'copyHint', 'cycleInput'
        'cycleOutput', 'diagAlt', 'diagnostics', 'downloadFramework'
        'downloadInstaller', 'downloadPortable', 'exampleInput', 'exampleOutput'
        'inputAlt', 'inputLight', 'inputLightTitle', 'inputName'
        'commentStatus', 'commentApp', 'quickName', 'mostWindowsPCs'
        'optionsAlt', 'outputDark', 'pickerAlt', 'devicePicker'
        'preview', 'switchToDarkTheme', 'recordingAlt', 'recordingName'
        'routineAlt', 'routines', 'screenshot', 'settings'
        'suggest', 'commentDevice', 'switchToLightTheme', 'verifyCopied'
        'x86Hint'
    )
    $templates = @{}
    foreach ($page in 'index.html','browser.html','browser-privacy.html','privacy.html') {
        $templates[$page] = Get-Content -LiteralPath (Join-Path $repo "website/$page") -Raw
    }
    $site = @{}
    $english = Read-SiteStrings 'en' $null
    foreach ($locale in $languageNames.Keys) {
        $strings = Read-SiteStrings $locale $english
        $rootPath = if ($locale -eq 'en') { './' } else { '../' }
        $values = $tokens.Clone()
        $values.LOCALE = $locale
        $values.DIR = if ($locale -eq 'ar') { 'rtl' } else { 'ltr' }
        $values.ROOT = if ($locale -eq 'en') { '' } else { '../' }
        $values.GALLERY_PREFIX = if ($locale -eq 'en') { '' } else { "$locale-" }
        $values.QUICK_PREVIEW = [Net.WebUtility]::HtmlEncode($strings.preview.Replace('{name}', $strings.quickName))
        $values.PREVIEW_PREFIX = if ($locale -eq 'en') { 'main_window_' } else { "$locale-" }
        $terms = Get-SetupLabels $locale
        $terms.count = $languages.Count
        $terms.version = $version
        $separator = if ($locale -eq 'ar') { '، ' } elseif ($locale -in 'zh-Hans','zh-Hant','ja') { '、' } else { ', ' }
        $terms.languages = $languageLabels -join $separator
        $terms.arch = 'x64'
        $client = @{}
        foreach ($key in $clientKeys) { $client[$key] = $strings[$key] }
        $client.root = $values.ROOT
        $client.galleryPrefix = $values.GALLERY_PREFIX
        $client.previewPrefix = $values.PREVIEW_PREFIX
        $values.CLIENT_JSON = ConvertTo-Json -InputObject $client -Compress -EscapeHandling EscapeHtml
        $values.SUMMARY_JSON = ConvertTo-Json -InputObject $strings.shortSummary -Compress -EscapeHandling EscapeHtml
        $values.PRIVACY_SOURCE = ''
        $values.DESKTOP_PRIVACY_SOURCE = ''
        $paragraphs = foreach ($n in 0..13) {
            $tag = if (!$n) { 'h1' } elseif ($n -in 2,7,9) { 'h2' } else { 'p' }
            $content = Format-SiteText "privacy$n" $strings["privacy$n"] $terms
            "<$tag>$content</$tag>"
        }
        $values.BROWSER_PRIVACY = $paragraphs -join [Environment]::NewLine
        if ($locale -eq 'en') {
            # A policy edit must also be reflected in the translation source.
            $source = [Net.WebUtility]::HtmlDecode($notice.Html) -replace ' id="[^"]+"', ''
            $translation = [Net.WebUtility]::HtmlDecode($values.BROWSER_PRIVACY) -replace ' dir="(ltr|auto)"', ''
            if (($source.Trim() -replace '\s+', ' ') -cne ($translation.Trim() -replace '\s+', ' ')) {
                throw 'Update the website privacy translations to match integrations/browser/PRIVACY.md.'
            }
            $values.BROWSER_PRIVACY = $notice.Html
        }
        else {
            $values.PRIVACY_SOURCE = '<p><a href="../browser-privacy.html" hreflang="en">@@t.source@@</a></p>'
            $values.DESKTOP_PRIVACY_SOURCE = '<p><a href="../privacy.html" hreflang="en">@@t.source@@</a></p>'
        }
        foreach ($page in $templates.Keys) {
            $values.LANGUAGE_MENU = Get-LanguageMenu $locale $page $rootPath $strings.language
            $values.CANONICAL = $baseUrl + (Get-SitePath $locale $page)
            $alternates = foreach ($code in @($languageNames.Keys) + 'x-default') {
                $target = if ($code -eq 'x-default') { 'en' } else { $code }
                $url = $baseUrl + (Get-SitePath $target $page)
                "<link rel=""alternate"" hreflang=""$code"" href=""$url"" />"
            }
            $values.ALTERNATES = $alternates -join [Environment]::NewLine
            $html = [regex]::Replace($templates[$page], '@@([A-Z0-9_]+)@@', {
                param($match)
                $id = $match.Groups[1].Value
                if (!$values.ContainsKey($id)) { throw "Unknown website token $match." }
                [string]$values[$id]
            })
            $html = [regex]::Replace($html, '@@t\.(\w+)@@', {
                param($match)
                $key = $match.Groups[1].Value
                if (!$strings.ContainsKey($key)) { throw "Missing $locale.$key" }
                Format-SiteText $key $strings[$key] $terms
            })
            if ($html -match '@@') { throw "An unresolved token remains in $locale/$page." }
            $path = if ($locale -eq 'en') { $page } else { "$locale/$page" }
            $site[$path] = $html
        }
    }
    return $site
}
