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
$expectedCount = @(Get-ChildItem -LiteralPath (Join-Path $repo 'AudioPilot.Core/Localization') -Filter 'Strings*.resx').Count
if ($software.inLanguage.Count -ne $expectedCount -or !$html.Contains("<span>$expectedCount languages</span>")) {
    throw 'The hero language count and structured data must agree with the catalogs.'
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
foreach ($case in @('output-root', 'output-parent', 'asset-directory', 'extra-directory')) {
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
Write-Host 'Website downloads, public assets, invalid-release handling, and redirected-output guards passed.'
}
finally {
    if (Test-Path -LiteralPath $root) {
        Remove-Item -LiteralPath $root -Recurse -Force
    }
}
