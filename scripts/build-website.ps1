[CmdletBinding()]
param(
    [Parameter(Mandatory)][string]$ReleaseMetadataPath,
    [string]$OutputDirectory = 'artifacts/website/public',
    [switch]$UseReleaseTag
)
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$repo = Split-Path -Parent $PSScriptRoot
$release = Get-Content -LiteralPath $ReleaseMetadataPath -Raw | ConvertFrom-Json
if ($release.draft -isnot [bool] -or $release.draft -or $release.prerelease -isnot [bool] -or $release.prerelease -or
    $release.tag_name -isnot [string] -or $release.tag_name -cnotmatch '\Av(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\.(0|[1-9][0-9]*)\z') {
    throw 'The website requires a published stable release with a numeric version.'
}
$version = $release.tag_name.Substring(1)
$repositoryUrl = 'https://github.com/Haanuwaa/AudioPilot'
# Production describes the download, even when main has new, unreleased languages.
$catalogs = if ($UseReleaseTag) {
    gh api "repos/Haanuwaa/AudioPilot/contents/AudioPilot.Core/Localization?ref=$($release.tag_name)" --jq '.[].name'
    if ($LASTEXITCODE -ne 0) { throw 'Could not read the language catalogs for the release tag.' }
}
else {
    Get-ChildItem -LiteralPath (Join-Path $repo 'AudioPilot.Core/Localization') -Filter 'Strings*.resx' -Name
}
if ($catalogs -cnotcontains 'Strings.resx') { throw 'Missing English language catalog.' }
# Match the stable native-name order of LocalizationService.Languages, omitting System.
$languageNames = [ordered]@{
    en = 'English'; id = 'Bahasa Indonesia'; de = 'Deutsch'; es = 'Español'; fr = 'Français'; it = 'Italiano'
    pl = 'Polski'; 'pt-BR' = 'Português (Brasil)'; tr = 'Türkçe'; ru = 'Русский'; uk = 'Українська'; ar = 'العربية'
    hi = 'हिन्दी'; th = 'ไทย'; ja = '日本語'; 'zh-Hans' = '简体中文'; 'zh-Hant' = '繁體中文'; ko = '한국어'
}
foreach ($file in $catalogs) {
    if ($file -cmatch '^Strings\.(.+)\.resx$' -and $Matches[1] -cnotin $languageNames.Keys) {
        throw "Missing website language name for $file."
    }
}
$languages = @($languageNames.Keys | Where-Object { $_ -eq 'en' -or $catalogs -ccontains "Strings.$_.resx" })
$languageLabels = foreach ($code in $languages) {
    $direction = if ($code -eq 'ar') { ' dir="rtl"' } else { ' dir="ltr"' }
    '<span lang="{0}"{1}>{2}</span>' -f $code, $direction, [Net.WebUtility]::HtmlEncode($languageNames[$code])
}

$downloads = [ordered]@{}
foreach ($architecture in @('x64', 'arm64', 'x86')) {
    $packages = [ordered]@{}
    foreach ($kind in @('installer', 'framework', 'portable')) {
        $name = switch ($kind) {
            installer { "AudioPilot-$version-$architecture.msi" }
            framework { "AudioPilot-$version-FrameworkDependent-win-$architecture.zip" }
            portable { "AudioPilot-$version-SelfContained-win-$architecture.zip" }
        }
        $assets = @($release.assets | Where-Object { $_.name -ceq $name })
        if ($assets.Count -ne 1) { throw "The published release must contain exactly one $name." }
        $asset = $assets[0]
        $expectedUrl = "$repositoryUrl/releases/download/$($release.tag_name)/$name"
        if ($asset.browser_download_url -isnot [string] -or !$expectedUrl.Equals($asset.browser_download_url, [StringComparison]::Ordinal) -or
            ($asset.size -isnot [long] -and $asset.size -isnot [int]) -or $asset.size -le 0 -or
            $asset.state -cne 'uploaded' -or $asset.digest -isnot [string] -or $asset.digest -cnotmatch '\Asha256:[0-9a-f]{64}\z') {
            throw "Invalid release asset: $name."
        }
        $packages[$kind] = @{
            url = $expectedUrl
            size = [string]::Format([Globalization.CultureInfo]::InvariantCulture, '{0:0.0} MB', ($asset.size / 1e6))
            sha256 = $asset.digest.Substring(7)
        }
    }
    $downloads[$architecture] = $packages
}
if (@($release.assets | Where-Object {
    $_.name -ceq 'SHA256SUMS.txt' -and $_.state -ceq 'uploaded' -and $_.size -gt 0 -and
    $_.browser_download_url -ceq "$repositoryUrl/releases/download/$($release.tag_name)/SHA256SUMS.txt"
}).Count -ne 1) { throw 'Missing or invalid SHA256SUMS.txt release asset.' }
$tokens = @{
    VERSION = $version
    LANGUAGES_JSON = ConvertTo-Json -InputObject $languages -Compress
    INSTALLER_HASH = $downloads.x64.installer.sha256
    DOWNLOADS_JSON = $downloads | ConvertTo-Json -Depth 5 -Compress -EscapeHandling EscapeHtml
    STYLE_VERSION = (Get-FileHash -LiteralPath (Join-Path $repo 'website/styles.css') -Algorithm SHA256).Hash.Substring(0, 12).ToLowerInvariant()
    SCRIPT_VERSION = (Get-FileHash -LiteralPath (Join-Path $repo 'website/site.js') -Algorithm SHA256).Hash.Substring(0, 12).ToLowerInvariant()
}
foreach ($kind in @('installer', 'framework', 'portable')) {
    $tokens["$($kind.ToUpperInvariant())_URL"] = $downloads.x64[$kind].url
    $tokens["$($kind.ToUpperInvariant())_SIZE"] = $downloads.x64[$kind].size
}
. (Join-Path $repo 'website/render.ps1')
$pages = New-SitePages
$directories = @('assets') + @($languageNames.Keys | Where-Object { $_ -ne 'en' })
$output = [IO.Path]::GetFullPath($OutputDirectory)
$assetsDirectory = Join-Path $output 'assets'
$gallery = @('volume_mixer.png', 'recording_mixer.png', 'routines_dashboard.png', 'settings.png',
    'routine_editor.png', 'device_picker.png', 'diagnostics.png', 'mix_balance.png', 'now_playing.png', 'quick_mixer.png')
$images = @('main_window_dark.png', 'main_window_light.png') + $gallery
$previews = foreach ($locale in $languageNames.Keys) {
    if ($locale -eq 'en') { continue }
    foreach ($image in @('dark.png', 'light.png', 'og-card.png') + $gallery) {
        $file = "$locale-$image"
        if (!(Test-Path -LiteralPath (Join-Path $repo "website/previews/$file") -PathType Leaf)) {
            throw "Missing website preview $file."
        }
        $file
    }
}
$allowed = @($pages.Keys) + @('styles.css', 'site.js', '.nojekyll', 'assets/audiopilot.svg', 'assets/audiopilot.png', 'assets/og-card.png') + @($images | ForEach-Object { "assets/$_" })
$allowed += @($previews | ForEach-Object { "assets/$_" })
$ancestor = $output
while ($ancestor) {
    $entry = $null
    try { $entry = Get-Item -LiteralPath $ancestor -Force -ErrorAction Stop }
    catch [Management.Automation.ItemNotFoundException] { }
    if ($entry -and ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint)) {
        throw "Redirected website output is not allowed: $ancestor"
    }
    $ancestor = [IO.Path]::GetDirectoryName($ancestor)
}
if ([IO.Directory]::Exists($output)) {
    foreach ($entry in Get-ChildItem -LiteralPath $output -Recurse -Force) {
        if ($entry.Attributes -band [IO.FileAttributes]::ReparsePoint) {
            throw "Redirected website output is not allowed: $($entry.FullName)"
        }
        $relative = [IO.Path]::GetRelativePath($output, $entry.FullName).Replace('\', '/')
        if ($entry.PSIsContainer) {
            if ($relative -cnotin $directories) { throw "Unexpected directory in website output: $relative." }
        }
        elseif ($relative -cnotin $allowed) { throw "Unexpected file in website output: $relative. Use an empty output directory." }
    }
}
foreach ($dir in $directories) {
    [IO.Directory]::CreateDirectory((Join-Path $output $dir)) | Out-Null
}
foreach ($page in $pages.Keys) {
    [IO.File]::WriteAllText((Join-Path $output $page), $pages[$page], [Text.UTF8Encoding]::new($false))
}
[IO.File]::WriteAllText((Join-Path $output '.nojekyll'), '')
foreach ($file in @('styles.css', 'site.js')) { Copy-Item -LiteralPath (Join-Path $repo "website/$file") -Destination $output -Force }
foreach ($image in $images) { Copy-Item -LiteralPath (Join-Path $repo "docs/images/$image") -Destination $assetsDirectory -Force }
foreach ($preview in $previews) { Copy-Item -LiteralPath (Join-Path $repo "website/previews/$preview") -Destination $assetsDirectory -Force }
foreach ($image in @('audiopilot.svg', 'audiopilot.png')) { Copy-Item -LiteralPath (Join-Path $repo "AudioPilot/Images/$image") -Destination $assetsDirectory -Force }
Copy-Item -LiteralPath (Join-Path $repo 'website/og-card.png') -Destination $assetsDirectory -Force
Write-Host "Built AudioPilot $version website at $output"
