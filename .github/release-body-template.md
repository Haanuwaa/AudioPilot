# AudioPilot @@VERSION@@

Released @@DATE@@

Control Windows audio from the keyboard, tray, gamepad or MIDI controller. Set up a headset for calls,
lower music while someone speaks, or change the volume of the game in front of you.

## Downloads

**[Download the x64 installer][x64]** for most Windows PCs. It includes the runtime, installs for your
Windows account and offers an optional CLI entry on PATH.

| Windows PC | Installer | Portable with runtime | Smaller portable ZIP |
| --- | --- | --- | --- |
| Intel or AMD, 64-bit | [x64 MSI][x64] | [x64 ZIP][full-x64] | [x64 ZIP][shared-x64] |
| Windows on ARM | [ARM64 MSI][arm64] | [ARM64 ZIP][full-arm64] | [ARM64 ZIP][shared-arm64] |
| 32-bit Windows | [x86 MSI][x86] | [x86 ZIP][full-x86] | [x86 ZIP][shared-x86] |

The smaller ZIP requires the matching **.NET 11 Desktop Runtime**. Extract the entire ZIP and run
`AudioPilot.exe` inside the AudioPilot folder. Keep `app` and `data` beside the launchers.

**Already using an earlier @@VERSION@@ build?** The updater skips the same version. Back up your settings.
For an MSI installation, uninstall the previous build before installing this one. For a portable copy,
keep your data folder and replace the application files.

@@REQUIREMENTS@@

Windows may show an unknown publisher or SmartScreen warning. Stable builds use a self-signed certificate.
Check the [download guidance][warnings] and [SHA-256 checksums][hashes] before running the installer
or extracting a ZIP.

## What You Can Do

- **Switch devices.** Set separate playback and recording priorities, reconnect compatible Bluetooth
  headsets and choose whether to switch back when a preferred device returns.
- **Mix apps.** Adjust a group together, route a game to headphones or save the current mix as a routine.
  If a call stays on the wrong device, use **Check routing** to compare active sessions with Windows defaults.
- **Run routines automatically.** Apply a setup when a headset connects, a device becomes the default
  or Windows wakes from sleep. Limit it to a time range or to when your laptop is on battery power.
- **Automate calls.** Lower music while an app records, when playback crosses a threshold or during
  speech. Speech detection runs locally with permission for the current session. Preview changes and
  restore levels when the trigger ends.
- **Control playback and your microphone.** Pick a player, cycle seek distances, use push-to-talk or
  hold to mute. Pinning a browser tab requires the MSI and a [separate extension][browser].
- **See what changed.** Review routine activity, undo eligible audio edits and repair missing devices
  or apps. Export selected presets or restore parts of a settings backup.
- **Connect other tools.** Map MIDI faders, use Stream Deck keys or follow changes from a script with
  `AudioPilot.Cli.exe watch --json --redact` while the app is running.

[Getting started][guide] · [CLI reference][cli] · [Full changelog][changes] · [Source][source]

## Verify the Release

The assets include `SHA256SUMS.txt`, a release manifest, an SPDX software bill of materials and build
provenance. GitHub provides artifact attestations. In AudioPilot, **Update and restart** asks for
approval before downloading and verifying a newer release.

[x64]: https://github.com/@@REPOSITORY@@/releases/download/v@@VERSION@@/AudioPilot-@@VERSION@@-x64.msi
[full-x64]: https://github.com/@@REPOSITORY@@/releases/download/v@@VERSION@@/AudioPilot-@@VERSION@@-SelfContained-win-x64.zip
[shared-x64]: https://github.com/@@REPOSITORY@@/releases/download/v@@VERSION@@/AudioPilot-@@VERSION@@-FrameworkDependent-win-x64.zip
[arm64]: https://github.com/@@REPOSITORY@@/releases/download/v@@VERSION@@/AudioPilot-@@VERSION@@-arm64.msi
[full-arm64]: https://github.com/@@REPOSITORY@@/releases/download/v@@VERSION@@/AudioPilot-@@VERSION@@-SelfContained-win-arm64.zip
[shared-arm64]: https://github.com/@@REPOSITORY@@/releases/download/v@@VERSION@@/AudioPilot-@@VERSION@@-FrameworkDependent-win-arm64.zip
[x86]: https://github.com/@@REPOSITORY@@/releases/download/v@@VERSION@@/AudioPilot-@@VERSION@@-x86.msi
[full-x86]: https://github.com/@@REPOSITORY@@/releases/download/v@@VERSION@@/AudioPilot-@@VERSION@@-SelfContained-win-x86.zip
[shared-x86]: https://github.com/@@REPOSITORY@@/releases/download/v@@VERSION@@/AudioPilot-@@VERSION@@-FrameworkDependent-win-x86.zip
[hashes]: https://github.com/@@REPOSITORY@@/releases/download/v@@VERSION@@/SHA256SUMS.txt
[guide]: https://github.com/@@REPOSITORY@@/blob/v@@VERSION@@/docs/USER_GUIDE.md
[warnings]: https://github.com/@@REPOSITORY@@/blob/v@@VERSION@@/docs/USER_GUIDE.md#unsigned-downloads-and-windows-warnings
[cli]: https://github.com/@@REPOSITORY@@/blob/v@@VERSION@@/docs/CLI.md
[changes]: https://github.com/@@REPOSITORY@@/blob/v@@VERSION@@/docs/CHANGELOG.md
[browser]: https://github.com/@@REPOSITORY@@/blob/v@@VERSION@@/docs/BROWSER.md
[source]: https://github.com/@@REPOSITORY@@/tree/v@@VERSION@@
