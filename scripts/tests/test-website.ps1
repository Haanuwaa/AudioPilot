[CmdletBinding()]
param()
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent (Split-Path -Parent $PSScriptRoot)
$root = Join-Path $repo "artifacts/website-checks/$([Guid]::NewGuid().ToString('N'))"
[IO.Directory]::CreateDirectory($root) | Out-Null
try {
$metadataPath = Join-Path $root 'release.json'
$output = Join-Path $root 'public'
$release = @{
    tag_name = 'v1.2.3'; draft = $false; prerelease = $false
    assets = @(
        foreach ($architecture in @('x64', 'arm64', 'x86')) {
            foreach ($suffix in @("$architecture.msi", "FrameworkDependent-win-$architecture.zip", "SelfContained-win-$architecture.zip")) {
                $name = "AudioPilot-1.2.3-$suffix"
                @{ name = $name; size = 1234567; state = 'uploaded'; digest = 'sha256:' + ('a' * 64); browser_download_url = "https://github.com/Haanuwaa/AudioPilot/releases/download/v1.2.3/$name" }
            }
        }
        @{ name = 'SHA256SUMS.txt'; state = 'uploaded'; size = 1024; browser_download_url = 'https://github.com/Haanuwaa/AudioPilot/releases/download/v1.2.3/SHA256SUMS.txt' }
    )
}
$builder = Join-Path $repo 'scripts/build-website.ps1'
& {
    . (Join-Path $repo 'website/render.ps1')
    $source = Read-SiteStrings en $null
    $english = Get-Content -LiteralPath (Join-Path $repo 'website/locales/en.json') -Raw
    $repo = Join-Path $root 'catalog-test'
    [IO.Directory]::CreateDirectory((Join-Path $repo 'website/locales')) | Out-Null
    $badPath = Join-Path $repo 'website/locales/bad.json'
    foreach ($change in @(
        @('"intro":', '"intro":"duplicate","intro":'),
        @('{count}', '{value}'),
        @('{enablePath}', '<em>markup</em>'),
        @('[1]True[/1]', '[1]True[/2]'),
        @('[1]msiexec[/1]', '[1]anything[/1]')
    )) {
        $badCatalog = $english.Replace($change[0], $change[1])
        if ($badCatalog -ceq $english) { throw "Invalid test fixture for $($change[0])" }
        [IO.File]::WriteAllText($badPath, $badCatalog)
        $rejected = $false
        try { $null = Read-SiteStrings bad $source }
        catch { $rejected = $true }
        if (!$rejected) { throw "Invalid translation accepted for $($change[0])" }
    }
}
$release | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $metadataPath -Encoding utf8
& $builder -ReleaseMetadataPath $metadataPath -OutputDirectory $output
$html = Get-Content -LiteralPath (Join-Path $output 'index.html') -Raw
if ([Net.WebUtility]::HtmlDecode($html).Contains([char]0x2014)) {
    throw 'The published page contains an em dash.'
}
$privacy = Get-Content -LiteralPath (Join-Path $output 'browser-privacy.html') -Raw
$setup = Get-Content -LiteralPath (Join-Path $output 'browser.html') -Raw
if (!$html.Contains('href="browser.html"') -or !$setup.Contains('href="browser-privacy.html"') -or
    $setup -match '@@[A-Z0-9_]+@@|<script|<iframe|<form|http-equiv="refresh"' -or
    !$setup.Contains("default-src 'none'") -or !$setup.Contains('name="referrer" content="no-referrer"')) {
    throw 'Browser setup must work without scripts, redirects or remote assets.'
}
foreach ($browser in 'chrome', 'firefox') {
    if ([regex]::Matches($setup, " id=`"$browser`"").Count -ne 1) {
        throw "Missing or duplicate desktop link target for $browser."
    }
}
$notice = ConvertFrom-Markdown -LiteralPath (Join-Path $repo 'integrations/browser/PRIVACY.md')
if (!$html.Contains('href="browser-privacy.html"') -or !$privacy.Contains($notice.Html) -or
    $privacy -match '@@[A-Z0-9_]+@@|<script|<iframe|<form' -or !$privacy.Contains("default-src 'none'")) {
    throw 'Browser privacy must link to the packaged notice and work without scripts or remote assets.'
}
if (!$privacy.Contains('Chrome Web Store User Data Policy') -or
    !$privacy.Contains('https://developer.chrome.com/docs/webstore/program-policies/limited-use')) {
    throw 'The browser privacy page must include the Chrome Web Store Limited Use statement.'
}
$ids = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($element in [regex]::Matches($html, '\sid="([^"]+)"')) {
    if (!$ids.Add($element.Groups[1].Value)) { throw "Duplicate site ID $($element.Groups[1].Value)." }
}
foreach ($reference in [regex]::Matches($html, '(?:href="#|aria-(?:controls|labelledby|describedby)=")([^"]+)"')) {
    foreach ($id in $reference.Groups[1].Value.Split(' ', [StringSplitOptions]::RemoveEmptyEntries)) {
        if (!$ids.Contains($id)) { throw "Broken page or accessibility reference $id." }
    }
}
# Narrow screens hide the header download button. Both menus and the hero must remain useful without JavaScript.
$menus = @{}
foreach ($class in 'site-nav','mobile-nav-panel') {
    $panel = [regex]::Match($html, ('<nav class="' + $class + '".*?</nav>'), 'Singleline')
    $menus[$class] = @([regex]::Matches($panel.Value, 'href="([^"]+)"') | ForEach-Object { $_.Groups[1].Value })
}
if ($menus['mobile-nav-panel'] -cnotcontains '#download' -or
    (Compare-Object $menus['site-nav'] $menus['mobile-nav-panel'] -CaseSensitive) -or
    $html -cnotmatch '(?s)class="hero-actions"(?:(?!</div>).)*href="#download"') {
    throw 'Mobile navigation and desktop destinations must agree and the hero must include a download link.'
}
$embedded = [regex]::Match($html, '<script id="release-data" type="application/json">(.*?)</script>', 'Singleline')
if (-not $embedded.Success) { throw 'The built site has no download data.' }
$downloads = $embedded.Groups[1].Value | ConvertFrom-Json -AsHashtable
foreach ($architecture in @('x64', 'arm64', 'x86')) {
    foreach ($kind in @('installer', 'framework', 'portable')) {
        if (-not $downloads[$architecture][$kind].url.EndsWith("$architecture.$(if ($kind -eq 'installer') { 'msi' } else { 'zip' })", [StringComparison]::Ordinal)) {
            throw "Wrong $architecture/$kind download."
        }
    }
}
foreach ($match in [regex]::Matches($html, '(?:src|href)="((?:assets/|styles\.css|site\.js)[^"]*)"')) {
    $assetPath = $match.Groups[1].Value.Split('?')[0]
    if (-not (Test-Path -LiteralPath (Join-Path $output $assetPath))) { throw "Missing public asset: $assetPath." }
}
foreach ($asset in @('styles.css', 'site.js')) {
    $hash = (Get-FileHash -LiteralPath (Join-Path $repo "website/$asset") -Algorithm SHA256).Hash.Substring(0, 12).ToLowerInvariant()
    if (-not $html.Contains("${asset}?v=$hash", [StringComparison]::Ordinal)) { throw "Missing content version for $asset." }
}
foreach ($requiredAsset in @('assets/device_picker.png', 'assets/diagnostics.png', 'assets/og-card.png')) {
    if (-not (Test-Path -LiteralPath (Join-Path $output $requiredAsset))) { throw "Missing expected gallery/social asset: $requiredAsset." }
}
if (-not $html.Contains('<meta name="referrer" content="no-referrer"', [StringComparison]::Ordinal)) {
    throw 'Missing no-referrer meta tag.'
}
if (-not $html.Contains("connect-src 'none'", [StringComparison]::Ordinal)) {
    throw 'Missing strict connect-src CSP directive.'
}
if (-not $html.Contains('"@type": "SoftwareApplication"', [StringComparison]::Ordinal) -or
    -not $html.Contains('"softwareVersion": "1.2.3"', [StringComparison]::Ordinal)) {
    throw 'Missing or unexpanded SoftwareApplication JSON-LD metadata.'
}
$software = [regex]::Match($html, '<script type="application/ld\+json">(.*?)</script>', 'Singleline').Groups[1].Value | ConvertFrom-Json
$catalogs = @(Get-ChildItem -LiteralPath (Join-Path $repo 'AudioPilot.Core/Localization') -Filter 'Strings*.resx')
$expectedCount = $catalogs.Count
$registry = Get-Content -LiteralPath (Join-Path $repo 'AudioPilot.Core/Localization/LocalizationService.cs') -Raw
$appOrder = foreach ($entry in [regex]::Matches($registry, 'new\s+LanguageOption\("([^"]+)"')) {
    if ($entry.Groups[1].Value -cne 'System') { $entry.Groups[1].Value }
}
$menuOrder = [regex]::Matches($html, '<a lang="([^"]+)" hreflang=') | ForEach-Object { $_.Groups[1].Value }
if (($appOrder -join ',') -cne ($menuOrder -join ',')) {
    throw 'Website and desktop language selector order differs.'
}
$siteBase = 'https://haanuwaa.github.io/AudioPilot/'
$clientScript = Get-Content -LiteralPath (Join-Path $repo 'website/site.js') -Raw
$clientKeys = [regex]::Matches($clientScript, '\bcopy\.(\w+)') | ForEach-Object { $_.Groups[1].Value } | Sort-Object -Unique
if ($software.inLanguage.Count -ne $expectedCount -or !$html.Contains("<span>$expectedCount languages</span>")) {
    throw 'The hero language count and structured data must agree with the catalogs.'
}
foreach ($catalog in $catalogs) {
    $code = if ($catalog.BaseName -ceq 'Strings') { 'en' } else { $catalog.BaseName.Substring('Strings.'.Length) }
    if ($code -cnotin $software.inLanguage -or !$html.Contains('<span lang="' + $code + '"')) {
        throw "Missing website language label or structured data for $code."
    }
    $prefix = if ($code -eq 'en') { '' } else { "$code/" }
    $rootPath = if ($code -eq 'en') { './' } else { '../' }
    $direction = if ($code -eq 'ar') { 'rtl' } else { 'ltr' }
    foreach ($page in 'index.html', 'browser.html', 'browser-privacy.html', 'privacy.html') {
        $file = "$prefix$page"
        $body = Get-Content -LiteralPath (Join-Path $output $file) -Raw
        $suffix = if ($page -eq 'index.html') { '' } else { $page }
        if (!$body.Contains(('<html lang="{0}" dir="{1}">' -f $code,$direction)) -or
            !$body.Contains(('<link rel="canonical" href="{0}{1}{2}"' -f $siteBase,$prefix,$suffix)) -or
            $body -match '@@|\{[a-zA-Z]+\}</' -or [regex]::Matches($body, 'aria-current="page"').Count -ne 1) {
            throw "Invalid language, canonical URL or incomplete translation in $file."
        }
        foreach ($other in @($software.inLanguage) + 'x-default') {
            $folder = if ($other -in 'en','x-default') { '' } else { "$other/" }
            if (!$body.Contains(('hreflang="{0}" href="{1}{2}{3}"' -f $other,$siteBase,$folder,$suffix)) -or
                ($other -ne 'x-default' -and !$body.Contains(('hreflang="{0}" dir="auto" href="{1}{2}{3}"' -f $other,$rootPath,$folder,$suffix)))) {
                throw "Missing alternate or language menu link from $file to $other."
            }
        }
        foreach ($match in [regex]::Matches($body, '(?:src|srcset|href)="((?:\.\./)?(?:assets/|styles\.css|site\.js)[^"]*)"')) {
            $asset = Join-Path (Join-Path $output $prefix) $match.Groups[1].Value.Split('?')[0]
            if (!(Test-Path -LiteralPath $asset -PathType Leaf)) { throw "Missing asset in $file at $asset." }
        }
        if ($page -ne 'index.html') {
            if ($body -match '<script|<iframe|<form|http-equiv="refresh"' -or !$body.Contains("default-src 'none'")) {
                throw "Unexpected active content on $file."
            }
            if ($page -eq 'browser.html' -and (!$body.Contains('id="chrome"') -or !$body.Contains('id="firefox"') -or
                !$body.Contains('href="https://addons.mozilla.org/firefox/addon/audiopilot-for-windows/"'))) {
                throw "Broken desktop links in $file."
            }
            if ($page -eq 'browser-privacy.html' -and (!$body.Contains('media status --json --redact') -or
                !$body.Contains('https://developer.chrome.com/docs/webstore/program-policies/limited-use'))) {
                throw "Missing privacy guidance in $file."
            }
            if ($page -eq 'privacy.html') {
                [xml]$resources = Get-Content -LiteralPath $catalog.FullName -Raw
                foreach ($control in 'Routine_SpeechRevoke','Obs_Forget','Ui_Undo','Browser_Disable') {
                    $label = $resources.SelectSingleNode("/root/data[@name='$control']/value").InnerText -replace '_',''
                    if (!$label -or !$body.Contains('<strong dir="auto">' + [Net.WebUtility]::HtmlEncode($label) + '</strong>')) {
                        throw "Missing localized privacy control $control in $file."
                    }
                }
                foreach ($term in 'GitHub','HTTPS','MSI','OBS','Voicemeeter','MIDI','href="browser-privacy.html"') {
                    if (!$body.Contains($term)) { throw "Missing $term in $file." }
                }
                if (($code -ne 'en') -ne $body.Contains('href="../privacy.html" hreflang="en"')) {
                    throw "Wrong English policy link in $file."
                }
            }
            continue
        }
        if (!$body.Contains('href="privacy.html"')) { throw "Missing desktop privacy link in $file." }
        $copy = [regex]::Match($body, '<script id="site-copy" type="application/json">(.*?)</script>', 'Singleline').Groups[1].Value | ConvertFrom-Json -AsHashtable
        foreach ($key in $clientKeys) {
            if (!$copy.Contains($key) -or ($key -notin 'root','galleryPrefix' -and !$copy[$key])) { throw "Missing client string $key in $file." }
        }
        $galleryPrefix = if ($code -eq 'en') { '' } else { "$code-" }
        $heroPrefix = if ($code -eq 'en') { 'main_window_' } else { "$code-" }
        $hero = "$($copy.root)assets/$heroPrefix"
        if ($copy.previewPrefix -cne $heroPrefix -or
            !$body.Contains('media="(prefers-color-scheme: light) and (scripting: enabled)"') -or
            !$body.Contains('srcset="' + $hero + 'light.png"') -or
            $body -cnotmatch ('<img\s+id="hero-screenshot"[^>]*src="' + [regex]::Escape($hero) + 'dark\.png"') -or
            $body -cnotmatch '<img\s+id="lightbox-image"[^>]*loading="lazy"') {
            throw "Missing themed hero source, no-script fallback or deferred dialog image in $file."
        }
        $card = "${siteBase}assets/${galleryPrefix}og-card.png"
        if ($copy.galleryPrefix -cne $galleryPrefix -or
            [regex]::Matches($body, [regex]::Escape('content="' + $card + '"')).Count -ne 2 -or
            !$body.Contains("assets/${galleryPrefix}routine_editor.png") -or
            !$body.Contains("assets/${galleryPrefix}quick_mixer.png") -or
            !$body.Contains("assets/${galleryPrefix}volume_mixer.png")) {
            throw "Mismatched gallery or social preview in $file."
        }
        foreach ($view in 'mixer', 'input', 'routines', 'settings', 'picker', 'diagnostics', 'balance', 'player') {
            foreach ($attribute in 'data-view', 'data-view-panel', 'data-view-caption') {
                if ([regex]::Matches($body, "$attribute=`"$view`"").Count -ne 1) { throw "Check $attribute for $view in $file." }
            }
        }
        foreach ($picture in 'quick_mixer', 'volume_mixer', 'recording_mixer', 'routines_dashboard', 'settings', 'routine_editor', 'device_picker', 'diagnostics', 'mix_balance', 'now_playing', 'og-card') {
            $path = Join-Path $output "assets/${galleryPrefix}$picture.png"
            if (!(Test-Path -LiteralPath $path -PathType Leaf)) { throw "Missing gallery asset $path." }
        }
        if (!$body.Contains($embedded.Value) -or !$body.Contains(('a' * 64) + "'</code>") -or
            !$body.Contains("AudioPilot-1.2.3-x64.msi") -or !$body.Contains('SHA256SUMS.txt')) {
            throw "Downloads or verification changed in $file."
        }
    }
}
if (!$html.Contains(('a' * 64) + "'</code>") -or !$html.Contains('AudioPilot-1.2.3-x64.msi')) {
    throw 'Verification must still be available for x64 when JavaScript is disabled.'
}
foreach ($failure in @('missing-package', 'foreign-url', 'preview', 'duplicate', 'bad-state', 'bad-size', 'bad-hash', 'bad-tag', 'missing-checksums')) {
    $invalid = $release | ConvertTo-Json -Depth 5 | ConvertFrom-Json -AsHashtable
    switch ($failure) {
        missing-package { $invalid.assets = @($invalid.assets | Select-Object -Skip 1) }
        foreign-url { $invalid.assets[0].browser_download_url = 'https://example.com/installer.msi' }
        preview { $invalid.prerelease = $true }
        duplicate { $invalid.assets += $invalid.assets[0] }
        'bad-state' { $invalid.assets[1].state = 'starter' }
        'bad-size' { $invalid.assets[0].size = '123' }
        'bad-hash' { $invalid.assets[2].digest = 'sha256:' + ('b' * 63) + "'" }
        'bad-tag' { $invalid.tag_name = "v1.2.3`n" }
        'missing-checksums' { $invalid.assets = $invalid.assets[0..8] }
    }
    $invalid | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $metadataPath -Encoding utf8
    $rejected = $false
    try { & $builder -ReleaseMetadataPath $metadataPath -OutputDirectory $output }
    catch { $rejected = $true }
    if (-not $rejected) { throw "Invalid release was accepted: $failure." }
    if ((Get-Content -LiteralPath (Join-Path $output 'index.html') -Raw) -cne $html) { throw 'A failed build changed the valid site.' }
}
$release | ConvertTo-Json -Depth 5 | Set-Content -LiteralPath $metadataPath -Encoding utf8
$unexpected = Join-Path $output '.private-build-state'
Set-Content -LiteralPath $unexpected -Value 'fixture' -Encoding utf8
if ([OperatingSystem]::IsWindows()) { [IO.File]::SetAttributes($unexpected, [IO.FileAttributes]::Hidden) }
$rejected = $false
try { & $builder -ReleaseMetadataPath $metadataPath -OutputDirectory $output }
catch { $rejected = $true }
if (-not $rejected) { throw 'Unexpected hidden files in the publication directory were accepted.' }
[IO.File]::Delete($unexpected)
foreach ($case in @('output-root', 'output-parent', 'asset-directory', 'language-directory', 'extra-directory')) {
    $caseRoot = Join-Path $root $case
    $outside = Join-Path $caseRoot 'outside'
    [IO.Directory]::CreateDirectory($outside) | Out-Null
    $fixture = Join-Path $outside 'private-fixture.txt'
    [IO.File]::WriteAllText($fixture, 'Harmless private fixture.')
    $destination = Join-Path $caseRoot 'public'
    $link = switch ($case) {
        output-root { $destination }
        output-parent { $destination = Join-Path $caseRoot 'redirect/public'; Join-Path $caseRoot 'redirect' }
        asset-directory { [IO.Directory]::CreateDirectory($destination) | Out-Null; Join-Path $destination 'assets' }
        language-directory { [IO.Directory]::CreateDirectory($destination) | Out-Null; Join-Path $destination 'ar' }
        extra-directory { & $builder -ReleaseMetadataPath $metadataPath -OutputDirectory $destination; Join-Path $destination 'extra-assets' }
    }
    $linkType = if ([OperatingSystem]::IsWindows()) { 'Junction' } else { 'SymbolicLink' }
    New-Item -ItemType $linkType -Path $link -Target $outside | Out-Null
    try {
        $rejected = $false
        try { & $builder -ReleaseMetadataPath $metadataPath -OutputDirectory $destination }
        catch {
            if ($_.Exception.Message -notlike 'Redirected website output is not allowed:*') { throw }
            $rejected = $true
        }
        if (-not $rejected) { throw "Redirected output was accepted: $case." }
        if (@(Get-ChildItem -LiteralPath $outside -Force).Count -ne 1 -or [IO.File]::ReadAllText($fixture) -cne 'Harmless private fixture.') {
            throw "The rejected build changed files outside the output: $case."
        }
    }
    finally {
        $resolvedLink = [IO.Path]::GetFullPath($link)
        if (-not $resolvedLink.StartsWith($root + [IO.Path]::DirectorySeparatorChar, [StringComparison]::Ordinal) -or
            -not ((Get-Item -LiteralPath $link -Force).Attributes -band [IO.FileAttributes]::ReparsePoint)) {
            throw 'Refusing to remove an unexpected test link.'
        }
        [IO.Directory]::Delete($link)
    }
}
Write-Host "Website checks passed for $expectedCount languages, downloads, public assets and output safety."
}
finally {
    if (Test-Path -LiteralPath $root) {
        Remove-Item -LiteralPath $root -Recurse -Force
    }
}
