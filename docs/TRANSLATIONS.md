# Contributing Translations

You can improve a few existing strings without building AudioPilot. For a new language, include a complete catalog
and its language registration in the same change.

## Find the Right Strings

The app and standalone updater share the same catalogs. English is the source for all other translations.
Use the language's own name in the selector so users can find it even after an accidental switch.

| Language | App and updater | WiX installer |
| --- | --- | --- |
| English | [en](../AudioPilot.Core/Localization/Strings.resx) | [en-US](../AudioPilot.Installer/Localization/en-US.wxl) |
| Español | [es](../AudioPilot.Core/Localization/Strings.es.resx) | [es-ES](../AudioPilot.Installer/Localization/es-ES.wxl) |
| Português (Brasil) | [pt-BR](../AudioPilot.Core/Localization/Strings.pt-BR.resx) | [pt-BR](../AudioPilot.Installer/Localization/pt-BR.wxl) |
| Deutsch | [de](../AudioPilot.Core/Localization/Strings.de.resx) | [de-DE](../AudioPilot.Installer/Localization/de-DE.wxl) |
| Français | [fr](../AudioPilot.Core/Localization/Strings.fr.resx) | [fr-FR](../AudioPilot.Installer/Localization/fr-FR.wxl) |
| 简体中文 | [zh-Hans](../AudioPilot.Core/Localization/Strings.zh-Hans.resx) | [zh-CN](../AudioPilot.Installer/Localization/zh-CN.wxl) |
| 繁體中文 | [zh-Hant](../AudioPilot.Core/Localization/Strings.zh-Hant.resx) | [zh-TW](../AudioPilot.Installer/Localization/zh-TW.wxl) |
| Русский | [ru](../AudioPilot.Core/Localization/Strings.ru.resx) | [ru-RU](../AudioPilot.Installer/Localization/ru-RU.wxl) |
| 日本語 | [ja](../AudioPilot.Core/Localization/Strings.ja.resx) | [ja-JP](../AudioPilot.Installer/Localization/ja-JP.wxl) |
| العربية | [ar](../AudioPilot.Core/Localization/Strings.ar.resx) | [ar-SA](../AudioPilot.Installer/Localization/ar-SA.wxl) |
| Italiano | [it](../AudioPilot.Core/Localization/Strings.it.resx) | [it-IT](../AudioPilot.Installer/Localization/it-IT.wxl) |
| 한국어 | [ko](../AudioPilot.Core/Localization/Strings.ko.resx) | [ko-KR](../AudioPilot.Installer/Localization/ko-KR.wxl) |
| Türkçe | [tr](../AudioPilot.Core/Localization/Strings.tr.resx) | [tr-TR](../AudioPilot.Installer/Localization/tr-TR.wxl) |
| Polski | [pl](../AudioPilot.Core/Localization/Strings.pl.resx) | [pl-PL](../AudioPilot.Installer/Localization/pl-PL.wxl) |
| ไทย | [th](../AudioPilot.Core/Localization/Strings.th.resx) | [th-TH](../AudioPilot.Installer/Localization/th-TH.wxl) |
| हिन्दी | [hi](../AudioPilot.Core/Localization/Strings.hi.resx) | [hi-IN](../AudioPilot.Installer/Localization/hi-IN.wxl) |
| Bahasa Indonesia | [id](../AudioPilot.Core/Localization/Strings.id.resx) | [id-ID](../AudioPilot.Installer/Localization/id-ID.wxl) |
| Українська | [uk](../AudioPilot.Core/Localization/Strings.uk.resx) | [uk-UA](../AudioPilot.Installer/Localization/uk-UA.wxl) |

WiX supplies standard wizard text for most languages. For Indonesian, the missing wizard strings live in
[Dialogs/id-ID.wxl](../AudioPilot.Installer/Localization/Dialogs/id-ID.wxl). Check these against the dialogs in use
when updating WiX. For captions where the product name changes the grammar, follow
the [French overrides](../AudioPilot.Installer/Localization/WixUI/fr-FR.wxl) in the WixUI subdirectory.
Keep one [ProductName] per caption. French uses elision before AudioPilot, as in “Installation d’AudioPilot”.
Keep `Codepage="65001"` in the Hindi catalog so WiX can store Devanagari text in the MSI database.

The standard MSI ships in English. To check a translation, build a separate MSI by passing the WiX culture
to the [installer project](../AudioPilot.Installer/AudioPilot.Installer.wixproj), for example
`-p:InstallerCulture=fr-FR`. The installer does not read the app's language preference.

- Use Modern Standard Arabic. Set `FlowDirection="{loc:LayoutDirection}"` on window roots so an open
  window follows the active localization scope. Check mixed Arabic and Latin names, times, shortcuts and
  numeric input. Preserve the direction marks (`&#x200E;` and `&#x200F;`) around regional timestamps.
  Check overnight ranges with both 12- and 24-hour clocks. Keep physical channel positions and media
  transport controls left to right. WiX uses per-control reading order in the Arabic setup catalog.
- Check Korean word wrapping and input method composition in text fields. For Turkish, check both
  dotted and dotless I in searches. Keep identifiers such as CLI flags and device IDs culture-independent.
- Use shared Spanish terminology across regions. For both Chinese scripts and Japanese, check font fallback,
  punctuation, wrapping and full-width numeric input. For Polish, Russian and Ukrainian, check case and number agreement
  with counts such as 1, 2, 5, 11 and 21. Prefer a label followed by a number if a single format cannot cover all forms.
- For Hindi, check vowel signs and conjuncts above and below the line, and test Devanagari digits.
- For Thai, check line breaks in text without spaces, marks above and below letters, and numeric fields.
  Verify Traditional Chinese with Taiwan terminology. Check that Hong Kong and Macao also resolve to `zh-Hant`,
  while mainland China and Singapore resolve to `zh-Hans`.
- The [portable launcher](../AudioPilot.Updater/PortableLauncher/PortableLauncher.cpp) can fail before the app
  loads. Its [startup messages](../AudioPilot.Updater/PortableLauncher/LauncherMessages.hpp) follow Windows'
  display language, with the same eighteen languages and an English fallback. Keep the English CLI messages and exit
  codes stable when editing `FailureFor`. Run the [native tests](../AudioPilot.Updater/PortableLauncher/PortableLauncher.Tests.cpp)
  with `pwsh ./scripts/build-portable-launcher.ps1 -Platform x64 -OutputDirectory artifacts/launcher -RunTests`.
- CLI help and key descriptions use [reference resources](../AudioPilot.Core/Cli/Help/CliReference.es.resx).
  English comes from the command and key metadata. Add one `CliReference.<code>.resx` for each additional language.
  Put human result labels in [CliResults](../AudioPilot.Core/Cli/Results/CliResults.resx) and diagnostics in
  [CliDiagnostics](../AudioPilot.Core/Cli/Messages/CliDiagnostics.resx). Reuse desktop labels when they fit.
  Preserve command syntax, placeholders, option names, identifiers and JSON. Compare `help`, `help routine`,
  `config list` and an invalid command with and without a trailing `--lang <code>`.
- For existing translations, edit the value only. Keep keys, order, whitespace, XML escaping and comments intact.
  Use UTF-8. Include the screen or task in your pull request so reviewers can check context.
- Match the wording of related controls. Keep AudioPilot, MIDI, device names, file names, command switches,
  JSON properties, error codes and keyboard shortcuts intact. Do not include personal information in examples.
- Preserve every format token, including repeated arguments and numeric formats. You can change their order.
  For example, `{0} of {1}` can become `{0} de {1}`. Escape a literal brace as `{{` or `}}`. Keep `Common_Empty` empty.
  WiX tokens such as `[ProductName]` and font directives must also survive translation.

## Audio terminology

Use the same terms for a control in its label, shortcut, tooltip, screen reader text, CLI help and website
caption. Match the local Windows wording where possible. Translate the control’s purpose. A microphone
is one kind of input, and a Windows input can also be a line-in or a virtual device.

| Meaning | English wording |
| --- | --- |
| Device direction, routing and mixers | Output, Input, Output mixer, Input mixer |
| One device chosen by the first configured Windows role | Main output, Main input |
| Windows role assignment | Default output, Default input, communications device |
| An app’s saved device choice and its observed route | Preferred output or input, Active on |
| A setting the user adjusts | Volume |
| A signal measured by a meter | Level |
| A global action with a configurable scope | Mute output, Mute input |
| An active Windows input session | Using an input |

Playback controls and OBS recording describe activities. An active input session can be silent and does
not establish that an app is saving audio. Keep everyday terms such as microphone for voice features and
speakers for listening examples. Preserve Windows device names and literal commands such as `target mute input`.
Distinguish MIDI input and output ports from the audio devices a controller adjusts.

## Add an App Language

1. Copy `Strings.resx` to `Strings.<culture>.resx` in the same directory. Choose a .NET culture such as `pt-BR`
   for regional wording, `de` for a shared language, or `zh-Hans` for a specific script. Translate every value
   and preserve the source keys.
2. Add a language label key in every catalog. Register the code and label in
   [LocalizationService.Languages](../AudioPilot.Core/Localization/LocalizationService.cs) using the same syntax
   as the existing entries, for example `new LanguageOption("de", new("Language_German")),`.
3. Test the explicit choice and the System choice. Resolution tries the exact culture and then parent cultures,
   with English as fallback. Regional number and time formatting should still follow Windows.
4. Update tests that previously used the new language as an unsupported example. Ask another fluent speaker to
   review the wording. Include compact and expanded layouts, long device names, keyboard navigation, live language
   switches, error dialogs and both themes. Use synthetic device names in screenshots.
5. Add the culture to `SatelliteResourceLanguages` in [Directory.Build.props](../Directory.Build.props).
   Check that the published app includes `<culture>/AudioPilot.Core.resources.dll`. The publish validator
   discovers app catalogs automatically. To add an installer language, also set the correct WiX culture and numeric language
   ID, register the app-to-WiX culture mapping in [the validator](../scripts/validate-translations.ps1),
   and extend [the installer tests](../AudioPilot.Tests/Policy/InstallerLocalizationPolicyTests.cs).
   Check WiX UI support and walk through setup, maintenance, and removal.
   In the app, check **Volume & balance** with a 60% limit and 25% left balance. The localized preview should
   show 60% on the left and 45% on the right. In the updater, check progress, confirmation, and recovery text.

6. Add the native name to `$languageNames` in the [website builder](../scripts/build-website.ps1).
   Keep the selector order consistent with the desktop app. Add the [website catalog](../website/README.md#languages-and-browser-pages)
   and [preview images](../website/README.md#preview-images). Run `pwsh ./scripts/tests/test-website.ps1`.
   The language menu lists every site translation. The download description uses the app catalogs
   at the published release tag.
   Update the user guide, CLI reference, release notes and
   [packaged README template](../packaging/README.template.txt). Check that the portable launcher can
   display startup failures before the app loads. The app and updater share one catalog.

7. Add the browser popup strings to [messages.json](../integrations/browser/messages.json) and update the
   [locale coverage test](../integrations/browser/tests/manifest.test.js). The popup follows the browser language
   by default. Add the language to the selector in [popup.html](../integrations/browser/popup.html) so users can
   also select it manually. Use the browser locale for `value` and the website language tag for `lang`.
   For example, `pt_BR`, `zh_CN` and `zh_TW` map to `pt-BR`, `zh-Hans` and `zh-Hant` respectively.
   If the codes differ, add the mapping to the [popup tests](../integrations/browser/tests/popup.test.js).
   Check both [extension packages and store listings](../integrations/browser/STORE.md#local-packages).
   Verify the [Stream Deck language override](../integrations/stream-deck/README.md) separately.

## Validate the Change

From the repository root, use PowerShell 7.4 or newer. The same validation runs in the CI tooling job.

```powershell
pwsh ./scripts/validate-translations.ps1
pwsh ./scripts/tests/test-translations.ps1
```

The check reads the XML without loading resource objects. It checks registered catalogs, keys, empty strings,
format arguments, installer tokens and numeric installer language IDs. Automated checks cannot establish
translation quality or usable layouts.

With the repository SDK and Windows setup in [Contributing](CONTRIBUTING.md), run the focused tests as well.

```powershell
pwsh ./scripts/run-tests.ps1 -Category unit -TestClass LocalizationServiceTests
pwsh ./scripts/run-tests.ps1 -Category unit -TestClass InstallerLocalizationPolicyTests
pwsh ./scripts/run-tests.ps1 -Category unit -TestClass OverlayWindowTests
```

`LocalizationServiceTests` checks spelling and case for XAML references and complete C# key literals with
known resource prefixes. Add a runtime test for dynamically built keys and formatted messages. For overlays,
check both a language switch while the message is visible and a new message shown after the switch.
Use a device or routine named `Muted` to verify that user names stay unchanged when system labels translate.

For screen-reader checks, match the reader language to AudioPilot and try a closed dropdown and a
reorderable device list. Check the selected value and where focus returns after a move. If letters
disappear in speech, compare the Windows UI Automation name with the reader’s output. A different
reader language can affect how names such as `Stüdyo hoparlörleri` are announced.
