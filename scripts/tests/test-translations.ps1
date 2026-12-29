#requires -Version 7.4
Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$validate = Join-Path $PSScriptRoot '../validate-translations.ps1'
$root = Join-Path ([IO.Path]::GetTempPath()) ("AudioPilot-Translations-" + [guid]::NewGuid().ToString('N'))
$app = Join-Path $root 'AudioPilot.Core/Localization'
$installer = Join-Path $root 'AudioPilot.Installer/Localization'
New-Item -ItemType Directory -Path $app, $installer -Force | Out-Null
try {
    $registration = 'new LanguageOption("System", new("Label")),new LanguageOption("en", new("Label")),new LanguageOption("es", new("Label"))'
    $registration | Set-Content -LiteralPath (Join-Path $app 'LocalizationService.cs')
    $baseline = '<root><data name="Label"><value>{0:N2} {1} {1}</value></data></root>'
    $translation = $baseline.Replace('{0:N2} {1} {1}', '{1} {1} {0:N2}')
    $baseline | Set-Content -LiteralPath (Join-Path $app 'Strings.resx')
    $translatedFile = Join-Path $app 'Strings.es.resx'
    $translation | Set-Content -LiteralPath $translatedFile
    $wxl = '<WixLocalization xmlns="http://wixtoolset.org/schemas/v4/wxl" Culture="en-US"><String Id="Language" Value="1033"/><String Id="Product" Value="[ProductName]"/></WixLocalization>'
    $wxl | Set-Content -LiteralPath (Join-Path $installer 'en-US.wxl')
    $wxl.Replace('en-US', 'es-ES').Replace('1033', '3082') | Set-Content -LiteralPath (Join-Path $installer 'es-ES.wxl')
    & $validate -RepositoryRoot $root | Out-Null
    function Assert-InvalidCatalog([string]$message) {
        try { & $validate -RepositoryRoot $root | Out-Null }
        catch { if ($_.Exception.Message -match $message) { return }; throw }
        throw "Translation check accepted $message."
    }
    $wxl.Replace('en-US', 'hi-IN').Replace('1033', '1081') | Set-Content -LiteralPath (Join-Path $installer 'hi-IN.wxl')
    Assert-InvalidCatalog 'Codepage 65001'
    Remove-Item -LiteralPath (Join-Path $installer 'hi-IN.wxl')
    $captions = New-Item -ItemType Directory -Path (Join-Path $installer 'WixUI')
    $captionFile = Join-Path $captions.FullName 'es-ES.wxl'
    $caption = '<WixLocalization xmlns="http://wixtoolset.org/schemas/v4/wxl" Culture="es-ES"><String Id="WelcomeDlg_Title" Value="Instalar [ProductName]"/></WixLocalization>'
    $caption.Replace('[ProductName]', 'AudioPilot') | Set-Content -LiteralPath $captionFile
    Assert-InvalidCatalog 'must contain'
    $caption.Replace('WelcomeDlg_Title', 'Product') | Set-Content -LiteralPath $captionFile
    Assert-InvalidCatalog 'duplicates shared key'
    $caption | Set-Content -LiteralPath $captionFile
    & $validate -RepositoryRoot $root | Out-Null
    $dialogs = New-Item -ItemType Directory -Path (Join-Path $installer 'Dialogs')
    $dialogFile = Join-Path $dialogs.FullName 'es-ES.wxl'
    $dialog = $caption.Replace('WelcomeDlg_Title', 'WelcomeDlgTitle').Replace('</WixLocalization>', '<String Id="UITextTimeRemaining" Value="{ [2] segundos}{ [1] minutos}"/></WixLocalization>')
    foreach ($test in @(
        @($dialog.Replace('es-ES', 'fr-FR'), 'must declare its installer culture'),
        @($dialog.Replace('WelcomeDlgTitle', 'Product'), 'duplicates shared key'),
        @($dialog.Replace('WelcomeDlgTitle', 'WelcomeDlg_Title'), 'duplicates shared key'),
        @($dialog.Replace('[ProductName]', 'AudioPilot'), 'placeholder mismatch WelcomeDlgTitle'),
        @($dialog.Replace('[2]', '[1]'), 'placeholder mismatch UITextTimeRemaining')
    )) {
        $test[0] | Set-Content -LiteralPath $dialogFile
        Assert-InvalidCatalog $test[1]
    }
    $dialog | Set-Content -LiteralPath $dialogFile
    & $validate -RepositoryRoot $root | Out-Null
    foreach ($test in @(
        @($translation.Replace('{1} {1}', '{1}'), 'placeholder mismatch'),
        @($translation.Replace('{0:N2}', '{0}'), 'placeholder mismatch'),
        @($translation.Replace('{1} {1}', '{0} {1}'), 'placeholder mismatch'),
        @($translation.Replace('{1}', '{broken'), 'invalid composite'),
        @($translation.Replace('Label', 'label'), 'missing Label'),
        @($translation.Replace('</root>', '<data name="Label"><value>dup</value></data></root>'), 'duplicate key'),
        @($translation.Replace('{1} {1} {0:N2}', ' '), 'invalid empty'),
        @($translation.Replace('name=', 'type="Object" name='), 'plain text')
    )) {
        $test[0] | Set-Content -LiteralPath $translatedFile
        Assert-InvalidCatalog $test[1]
    }
    $translation | Set-Content -LiteralPath $translatedFile
    $wxl.Replace('en-US', 'es-ES') | Set-Content -LiteralPath (Join-Path $installer 'es-ES.wxl')
    Assert-InvalidCatalog 'numeric Language ID'
    $wxl.Replace('en-US', 'es-ES').Replace('1033', '3082').Replace('[ProductName]', 'Changed') | Set-Content -LiteralPath (Join-Path $installer 'es-ES.wxl')
    Assert-InvalidCatalog 'placeholder mismatch Product'
    foreach ($mapping in @{ 'zh-Hans' = 'zh-CN'; 'zh-Hant' = 'zh-TW'; pl = 'pl-PL'; th = 'th-TH'; hi = 'hi-IN'; id = 'id-ID'; uk = 'uk-UA' }.GetEnumerator()) {
        ($registration + ',new LanguageOption("' + $mapping.Key + '", new("Label"))') | Set-Content -LiteralPath (Join-Path $app 'LocalizationService.cs')
        Assert-InvalidCatalog "$($mapping.Value).wxl is missing"
    }
    $wxl.Replace('en-US', 'id-ID').Replace('1033', '1057') | Set-Content -LiteralPath (Join-Path $installer 'id-ID.wxl')
    ($registration + ',new LanguageOption("id", new("Label"))') | Set-Content -LiteralPath (Join-Path $app 'LocalizationService.cs')
    Assert-InvalidCatalog 'Dialogs/id-ID.wxl is missing'
    $registration | Set-Content -LiteralPath (Join-Path $app 'LocalizationService.cs')
    $translation | Set-Content -LiteralPath (Join-Path $app 'Strings.fr.resx')
    Assert-InvalidCatalog 'Unregistered translation'
    '// new LanguageOption("fr", new("Label")),' | Add-Content -LiteralPath (Join-Path $app 'LocalizationService.cs')
    Assert-InvalidCatalog 'Unregistered translation'
    Write-Output 'Translation validator accepted reordered placeholders and rejected invalid catalogs.'
}
finally {
    if ([IO.Path]::GetFileName($root) -cmatch '^AudioPilot-Translations-[a-f0-9]{32}$') {
        Remove-Item -LiteralPath $root -Recurse -Force
    }
}
