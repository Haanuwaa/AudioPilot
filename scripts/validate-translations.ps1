#requires -Version 7.4
[CmdletBinding()]
param([string]$RepositoryRoot = (Join-Path $PSScriptRoot '..'))

Set-StrictMode -Version Latest
$ErrorActionPreference = 'Stop'
$catalogDirectory = Join-Path $RepositoryRoot 'AudioPilot.Core/Localization'
$installerDirectory = Join-Path $RepositoryRoot 'AudioPilot.Installer/Localization'

function Read-TranslationCatalog([string]$Path, [switch]$Installer, [switch]$Supplemental) {
    # Parse text only. Do not instantiate arbitrary resource types or resolve external entities.
    $reader = [Xml.XmlReader]::Create($Path, [Xml.XmlReaderSettings]@{
        DtdProcessing = [Xml.DtdProcessing]::Prohibit
        XmlResolver = $null
        MaxCharactersInDocument = 16MB
    })
    try { $document = [Xml.Linq.XDocument]::Load($reader, [Xml.Linq.LoadOptions]::PreserveWhitespace) }
    finally { $reader.Dispose() }
    $file = [IO.Path]::GetFileName($Path)
    $entries = [Collections.Generic.Dictionary[string,string]]::new([StringComparer]::Ordinal)
    $root = $document.Root
    if ($Installer) {
        if ($root.Name.LocalName -cne 'WixLocalization' -or $root.Attribute('Culture').Value -cne [IO.Path]::GetFileNameWithoutExtension($file)) {
            throw "$file must declare its installer culture."
        }
        # WiX defaults hi-IN to ASCII. Packaging English alone would miss a broken Hindi build.
        if (!$Supplemental -and $file -ceq 'hi-IN.wxl' -and $root.Attribute('Codepage')?.Value -cne '65001') {
            throw "$file needs UTF-8 (Codepage 65001) for Devanagari."
        }
        $items = $root.Elements($root.Name.Namespace + 'String')
    } else {
        if ($root.Name.LocalName -cne 'root') { throw "$file is missing the resx root." }
        $items = $root.Elements('data')
    }
    foreach ($item in $items) {
        if ($Installer) {
            $key = $item.Attribute('Id').Value
            $value = $item.Attribute('Value').Value
        } else {
            $key = $item.Attribute('name').Value
            if ($item.Attribute('type') -or $item.Attribute('mimetype') -or @($item.Elements('value')).Count -ne 1 -or $item.Element('value').HasElements) {
                throw "$file / $key must contain one plain text value."
            }
            $value = $item.Element('value').Value
            try { $null = [Text.CompositeFormat]::Parse($value) }
            catch { throw "$file / $key has invalid composite formatting." }
        }
        if ([string]::IsNullOrWhiteSpace($key) -or !$entries.TryAdd($key, $value)) { throw "$file has an empty or duplicate key '$key'." }
        if ($key -ceq 'Common_Empty' ? $value.Length -ne 0 : [string]::IsNullOrWhiteSpace($value)) { throw "$file / $key has invalid empty text." }
    }
    if ($entries.Count -eq 0) { throw "$file contains no translated strings." }
    if ($Installer -and !$Supplemental) {
        $culture = [Globalization.CultureInfo]::GetCultureInfo($root.Attribute('Culture').Value)
        if ($culture.IsNeutralCulture -or !$entries.ContainsKey('Language') -or $entries['Language'] -cne [string]$culture.LCID) {
            throw "$file must use the numeric Language ID for $($culture.Name)."
        }
    }
    return $entries
}

function Compare-TranslationCatalog($Source, $Target, [string]$File, [string]$Pattern) {
    $errors = [Collections.Generic.List[string]]::new()
    foreach ($key in $Source.Keys) {
        if (!$Target.ContainsKey($key)) { $errors.Add("missing $key"); continue }
        if ($Target[$key] -ceq $Source[$key] -or ($Source[$key] -notmatch $Pattern -and $Target[$key] -notmatch $Pattern)) { continue }
        # Compare multisets so translators can reorder arguments but cannot drop a repeated token.
        $original = @([regex]::Matches($Source[$key], $Pattern) | ForEach-Object Value | Sort-Object -CaseSensitive)
        $translated = @([regex]::Matches($Target[$key], $Pattern) | ForEach-Object Value | Sort-Object -CaseSensitive)
        if (($original -join '|') -cne ($translated -join '|')) { $errors.Add("placeholder mismatch $key") }
    }
    foreach ($key in $Target.Keys) {
        if (!$Source.ContainsKey($key)) { $errors.Add("unknown $key") }
    }
    if ($errors.Count) { throw "$File has $($errors.Count) error(s). $(($errors | Select-Object -First 20) -join ', ')" }
    Write-Output "$File passed ($($Target.Count) keys)."
}

$english = Read-TranslationCatalog (Join-Path $catalogDirectory 'Strings.resx')
$languageSource = Get-Content -Raw -LiteralPath (Join-Path $catalogDirectory 'LocalizationService.cs')
$languageSource = [regex]::Replace($languageSource, '(?ms)^\s*//[^\r\n]*|/\*.*?\*/', '')
$registered = [Collections.Generic.HashSet[string]]::new([StringComparer]::Ordinal)
foreach ($entry in [regex]::Matches($languageSource, 'new\s+LanguageOption\("([^"]+)",\s*new\("([^"]+)"\)\)')) {
    $culture = $entry.Groups[1].Value
    if (!$registered.Add($culture) -or !$english.ContainsKey($entry.Groups[2].Value)) { throw "Duplicate language or missing label for $culture." }
}
$installerCultures = @{
    en = 'en-US'; es = 'es-ES'; de = 'de-DE'; fr = 'fr-FR'; 'pt-BR' = 'pt-BR'
    'zh-Hans' = 'zh-CN'; 'zh-Hant' = 'zh-TW'; ru = 'ru-RU'; ja = 'ja-JP'; ar = 'ar-SA'
    it = 'it-IT'; ko = 'ko-KR'; tr = 'tr-TR'; pl = 'pl-PL'; th = 'th-TH'; hi = 'hi-IN'; id = 'id-ID'; uk = 'uk-UA'
}
foreach ($code in $registered) {
    if ($installerCultures.ContainsKey($code)) {
        $name = $installerCultures[$code] + '.wxl'
        if (!(Test-Path -LiteralPath (Join-Path $installerDirectory $name) -PathType Leaf)) {
            throw "The supported installer catalog $name is missing."
        }
        if ($code -ceq 'id' -and !(Test-Path -LiteralPath (Join-Path $installerDirectory 'Dialogs' $name) -PathType Leaf)) {
            throw "WiX does not supply Indonesian dialogs. Dialogs/$name is missing."
        }
    }
}
if (!$registered.Remove('en') -or !$registered.Remove('System')) { throw 'Expected English and System language registrations.' }
foreach ($file in Get-ChildItem -LiteralPath $catalogDirectory -Filter 'Strings.*.resx' -File) {
    if ($file.Name -cnotmatch '^Strings\.([a-zA-Z0-9-]+)\.resx$' -or !$registered.Remove($Matches[1])) {
        throw "Unregistered translation file $($file.Name)."
    }
    $actual = Read-TranslationCatalog $file.FullName
    Compare-TranslationCatalog $english $actual $file.Name '(?<!\{)(?:\{\{)*\{\d+[^{}]*\}'
}
if ($registered.Count) { throw "Missing translation files for $($registered -join ', ')." }
$installer = Read-TranslationCatalog (Join-Path $installerDirectory 'en-US.wxl') -Installer
foreach ($file in Get-ChildItem -LiteralPath $installerDirectory -Filter '*.wxl' -File) {
    if ($file.Name -ceq 'en-US.wxl') { continue }
    $actual = Read-TranslationCatalog $file.FullName -Installer
    Compare-TranslationCatalog $installer $actual $file.Name '\[[^\]]+\]|\{\\[^}]+\}'
}

# WiX product captions can need language-specific grammar. The main catalog owns all shared keys.
$captions = Join-Path $installerDirectory 'WixUI'
$captionCatalogs = @{}
if (Test-Path -LiteralPath $captions -PathType Container) {
    foreach ($file in Get-ChildItem -LiteralPath $captions -Filter '*.wxl' -File) {
        if (!(Test-Path -LiteralPath (Join-Path $installerDirectory $file.Name) -PathType Leaf)) {
            throw "WixUI/$($file.Name) is missing its main catalog."
        }
        $values = Read-TranslationCatalog $file.FullName -Installer -Supplemental
        $captionCatalogs[$file.Name] = $values
        foreach ($key in $values.Keys) {
            if ($installer.ContainsKey($key)) { throw "WixUI/$($file.Name) duplicates shared key $key." }
            if ([regex]::Matches($values[$key], '\[ProductName\]').Count -ne 1) {
                throw "WixUI/$($file.Name) / $key must contain [ProductName] once."
            }
        }
        Write-Output "WixUI/$($file.Name) passed ($($values.Count) captions)."
    }
}

# WiX supplies no source catalog in this repository for these standard installer dialogs.
# Check the MSI fields that carry product names, disk costs, and time estimates.
$dialogs = Join-Path $installerDirectory 'Dialogs'
if (Test-Path -LiteralPath $dialogs -PathType Container) {
    foreach ($file in Get-ChildItem -LiteralPath $dialogs -Filter '*.wxl' -File) {
        if (!(Test-Path -LiteralPath (Join-Path $installerDirectory $file.Name) -PathType Leaf)) {
            throw "Dialogs/$($file.Name) is missing its main catalog."
        }
        $values = Read-TranslationCatalog $file.FullName -Installer -Supplemental
        foreach ($key in $values.Keys) {
            if ($installer.ContainsKey($key) -or $captionCatalogs[$file.Name]?.ContainsKey($key)) {
                throw "Dialogs/$($file.Name) duplicates shared key $key."
            }
            $expected = switch -CaseSensitive -Regex ($key) {
                '^UITextSelParentCost' { '[1][2][3][4]' }
                '^UITextSelChildCost' { '[1]' }
                '^UITextTimeRemaining$' { '[1][2]' }
                '_Title$|^ProgressDlg(Title|Text)|^VerifyReadyDlg.+Title$' { '[ProductName]' }
                '^(WelcomeDlg|MaintenanceWelcomeDlg|PrepareDlg|ExitDialog|ResumeDlg|UserExit|FatalError)Title$' { '[ProductName]' }
                '^(WelcomeDlgDescription|WelcomeUpdateDlgDescriptionUpdate|InstallDirDlgFolderLabel|CancelDlgText|ResumeDlgDescription)$' { '[ProductName]' }
                '^(UserExit|FatalError)Description1$|^VerifyReadyDlg(Repair|Remove|Update)Text$|^MaintenanceTypeDlg(ChangeDisabled|RepairDisabled|RemoveDisabled|Remove)Text$' { '[ProductName]' }
                default { '' }
            }
            $fields = [regex]::Matches($values[$key], '\[[^\]]+\]') | ForEach-Object Value | Sort-Object -CaseSensitive
            if (($fields -join '') -cne $expected) { throw "Dialogs/$($file.Name) placeholder mismatch $key." }
        }
        Write-Output "Dialogs/$($file.Name) passed ($($values.Count) strings)."
    }
}
