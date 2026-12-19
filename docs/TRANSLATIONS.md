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
| Русский | [ru](../AudioPilot.Core/Localization/Strings.ru.resx) | [ru-RU](../AudioPilot.Installer/Localization/ru-RU.wxl) |
| 日本語 | [ja](../AudioPilot.Core/Localization/Strings.ja.resx) | [ja-JP](../AudioPilot.Installer/Localization/ja-JP.wxl) |

WiX provides the standard wizard text. For captions where the product name changes the grammar, follow
the [French overrides](../AudioPilot.Installer/Localization/WixUI/fr-FR.wxl) in the WixUI subdirectory.
Keep one [ProductName] per caption. French uses elision before AudioPilot, as in “Installation d’AudioPilot”.

The standard MSI ships in English. To check a translation, build a separate MSI by passing the WiX culture
to the [installer project](../AudioPilot.Installer/AudioPilot.Installer.wixproj), for example
`-p:InstallerCulture=fr-FR`. The installer does not read the app's language preference.

- Use shared Spanish terminology across regions. For Simplified Chinese and Japanese, check font fallback,
  punctuation, wrapping and full-width numeric input. For Russian, check case and number agreement with
  counts such as 1, 2, 5, 11 and 21. Prefer a label followed by a number if a single format cannot cover all forms.
- The [portable launcher](../AudioPilot.Updater/PortableLauncher/PortableLauncher.cpp) can fail before the app
  loads. Its [startup messages](../AudioPilot.Updater/PortableLauncher/LauncherMessages.hpp) follow Windows'
  display language, with the same eight languages and an English fallback. Keep the English CLI messages and exit
  codes stable when editing `FailureFor`. Run the [native tests](../AudioPilot.Updater/PortableLauncher/PortableLauncher.Tests.cpp)
  with `pwsh ./scripts/build-portable-launcher.ps1 -Platform x64 -OutputDirectory artifacts/launcher -RunTests`.
- For existing translations, edit the value only. Keep keys, order, whitespace, XML escaping and comments intact.
  Use UTF-8. Include the screen or task in your pull request so reviewers can check context.
- Match the wording of related controls. Keep AudioPilot, MIDI, device names, file names, command switches,
  JSON properties, error codes and keyboard shortcuts intact. Do not include personal information in examples.
- Preserve every format token, including repeated arguments and numeric formats. You can change their order.
  For example, `{0} of {1}` can become `{0} de {1}`. Escape a literal brace as `{{` or `}}`. Keep `Common_Empty` empty.
  WiX tokens such as `[ProductName]` and font directives must also survive translation.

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
   Run `pwsh ./scripts/tests/test-website.ps1` to check the local preview. Production uses the catalog
   filenames at the published release tag. Update the user guide, CLI reference, release notes and
   [packaged README template](../packaging/README.template.txt). Check that the portable launcher can
   display startup failures before the app loads. The app and updater share one catalog.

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
