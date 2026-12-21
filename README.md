# AudioPilot

<!-- markdownlint-disable MD033 -->
<img src="AudioPilot/Images/audiopilot.png" alt="AudioPilot logo" width="96" align="right" />
<!-- markdownlint-enable MD033 -->

[![CI](https://github.com/Haanuwaa/AudioPilot/actions/workflows/ci.yml/badge.svg)](https://github.com/Haanuwaa/AudioPilot/actions/workflows/ci.yml)
[![.NET](https://img.shields.io/badge/.NET-11.0-purple)](https://dotnet.microsoft.com/)
[![License: MIT](https://img.shields.io/badge/License-MIT-green.svg)](LICENSE)

AudioPilot is a free, open-source Windows app for audio controls and automation, built for gaming, calls, and everyday use.

- **Adjust the app you're using.** Lower a game's or browser's volume with a hotkey while leaving other apps alone.
- **Control your microphone while holding a shortcut.** Use push-to-talk to speak, or hold-to-mute for a temporary
  pause, from a keyboard key, mouse button, gamepad chord, or MIDI controller trigger.
- **Apply audio settings automatically.** Use routines to choose devices, endpoint or per-app volume levels, and mute
  states when an app opens, a device becomes available, or a schedule or other trigger fires.

Device-switching hotkeys, playback and recording mixers, media controls, and audio-status overlays are included too.
Configure the controls you need, then keep AudioPilot in the tray.
[Switch languages without restarting](docs/USER_GUIDE.md#interface-language). AudioPilot and its updater support
English, Spanish, Brazilian Portuguese, German, French, Simplified Chinese, Russian, and Japanese.

**[Download AudioPilot](https://haanuwaa.github.io/AudioPilot/#download)** |
[Choose a package](#get-audiopilot) | [Set up your first controls](#start-here)

<!-- markdownlint-disable MD033 -->
<p align="center">
  <img src="docs/images/main_window_dark.png" alt="AudioPilot Output tab in dark theme" width="49%" />
  <img src="docs/images/main_window_light.png" alt="AudioPilot Input tab in light theme" width="49%" />
</p>
<!-- markdownlint-enable MD033 -->

Screenshots use sample devices, applications, and routines.

## Get AudioPilot

**[Choose the x64 MSI](https://haanuwaa.github.io/AudioPilot/#download)**
for most Windows PCs. The installer includes the runtime and installs for your Windows account.

- Minimum compatible OS: Windows 10 version 2004 (build 19041) or later
- A CPU supported by .NET 11; x86/x64 requires SSE4.2 and POPCNT, excluding older CPUs such as Intel Core 2
- Official support: Windows 11 and currently supported Windows 10 Enterprise/LTSC editions that meet the minimum build,
  subject to the Microsoft and .NET 11 support lifecycles

**Windows download warnings:** AudioPilot does not yet have a publicly trusted signing identity. Stable updater
packages use a pinned self-signed publisher; ordinary developer builds may be unsigned. Windows may show an
unknown-publisher or SmartScreen warning. After checking the source, open the ZIP or MSI's **Properties** and
select **Unblock** if shown. Unblock a ZIP before extracting it. See the
[Windows download guidance](docs/USER_GUIDE.md#unsigned-downloads-and-windows-warnings) for details and SmartScreen prompts.

### Which Release Should I Download?

| Package | When to choose it |
| --- | --- |
| MSI installer | You want shortcuts, Windows uninstall, optional CLI setup or the browser companion. |
| SelfContained ZIP | You want a portable copy with its own .NET runtime. |
| FrameworkDependent ZIP | You want a smaller portable copy and already have the matching .NET 11 Desktop Runtime. |

Each package comes in x64, ARM64 and x86. For portable use, extract the whole folder to a writable location.
Keep the launchers, `app` and `data` together. The [release page](https://github.com/Haanuwaa/AudioPilot/releases/latest)
includes checksums and the full list of files.

Automatic update checks are off by default. Official stable packages ask for approval before
[downloading and installing an update](docs/USER_GUIDE.md#install-an-update).

## Start Here

Install the MSI or extract the whole ZIP, then launch AudioPilot. Start with whichever task you need:

| To start with... | Set up... |
| --- | --- |
| Volume controls for your game or browser | **Settings > Global shortcuts > Foreground app**: [assign volume or mute hotkeys](docs/USER_GUIDE.md#adjust-the-app-youre-using), then use **Apply settings** |
| Push-to-talk or hold-to-mute | **Settings > Global shortcuts > While holding a key**: [assign a hotkey](docs/USER_GUIDE.md#set-up-push-to-talk-or-hold-to-mute); push-to-talk also needs **Enable push-to-talk**. Use **Apply settings** |
| Automatic audio settings | **Routines**: choose audio actions and a trigger, then save the routine and the routine list |
| Switching speakers, headsets, or microphones | **Output** or **Input**: add devices to the switch-order list, arrange them, assign a hotkey, and save |

Foreground and microphone-hold hotkeys are unassigned by default. Enabling push-to-talk mutes the default microphones
until you hold its key. Browser volume controls can affect multiple tabs or windows that share audio sessions.

Minimize to tray and try your chosen controls. You do not need a device-switch list to use volume or microphone hotkeys.

If you prefer less manual saving, enable auto-save in Settings and use Apply settings once. After that, AudioPilot
saves device, routine, and settings edits automatically after you pause editing.

If you want the full walkthrough, use [docs/USER_GUIDE.md](docs/USER_GUIDE.md).

## More Audio Controls

| What you want to do | Where to start |
| --- | --- |
| Use headphones when connected and speakers when unplugged | [Automatic fallback](docs/USER_GUIDE.md#automatic-fallback) follows your saved device order. Choose whether to switch back. |
| Limit output volume or balance left and right channels | Preview the levels in **Set volume & balance**. [Test devices](docs/USER_GUIDE.md#test-speakers-headphones-or-a-microphone) without changing Windows defaults. |
| Send a game to speakers and a call to a headset | Choose devices per app in the [main mixers](docs/USER_GUIDE.md#mixer-view). Open [Quick Mixer](docs/USER_GUIDE.md#quick-mixer) from the tray. |
| Find out why a call stayed on the speakers | Expand the app in either mixer and choose **Check routing**. Compare its active audio sessions with the Windows communications defaults. |
| Reuse your current mix | [Save mix as routine](docs/USER_GUIDE.md#save-mix-as-routine) in Quick Mixer. Pick which levels, mutes and device settings to keep. |
| Lower music during a call | [Respond to a recording stream or playback level](docs/AUDIO_ACTIVITY.md), or [detect speech](docs/AUDIO_ACTIVITY.md#lower-music-during-speech) locally with session permission. |
| Control a player from another app | [Choose a player](docs/USER_GUIDE.md#preferred-player) and [cycle seek distances](docs/USER_GUIDE.md#seek-forward-or-backward) without switching windows. |
| Find out why audio changed | [Diagnostics](docs/USER_GUIDE.md#understanding-and-repairing-audio-settings) explains active routines, offers Undo for recent edits and helps repair missing devices or apps. |

### Automation and controller integrations

- **Browser tabs.** Ordinary media shortcuts work in every edition. To
  [pin a tab](docs/BROWSER.md) or run a routine when a website makes sound, use the MSI, enable
  **Browser connection** and check [extension availability](https://haanuwaa.github.io/AudioPilot/browser.html).
- **Controllers.** [Bind gamepad buttons or MIDI controls](docs/CONTROLLERS.md), test them and set up
  MIDI feedback. The separate [Stream Deck plugin](integrations/stream-deck/README.md) can show active
  routines and temporary reductions or cycle the seek step.
- **Reusable setups.** [Choose a template or share a preset](docs/PRESETS.md),
  [preview a routine](docs/USER_GUIDE.md#check-a-routine-before-running-it) or
  [restore selected settings](docs/USER_GUIDE.md#export-and-import-settings) from a backup.

## User Documentation

- Setup, tasks, troubleshooting, and settings: [docs/USER_GUIDE.md](docs/USER_GUIDE.md)
- Automation and scripting: [docs/CLI.md](docs/CLI.md)
- [Performance measurements and benchmark methods](docs/PERFORMANCE.md)
- Release notes: [docs/CHANGELOG.md](docs/CHANGELOG.md)
- Security policy: [docs/SECURITY.md](docs/SECURITY.md)

## CLI Summary

AudioPilot supports command-line control through `AudioPilot.Cli.exe`.

In PowerShell, run these from the app folder with `.\AudioPilot.Cli.exe`, or add that folder to `PATH` to use the
examples as written. The MSI offers an optional **Add CLI to PATH** feature.

Quick examples:

```powershell
AudioPilot.Cli.exe --help
AudioPilot.Cli.exe status --json
AudioPilot.Cli.exe switch output --device "Speakers"
AudioPilot.Cli.exe volume adjust master +5
AudioPilot.Cli.exe app volume set 35 --process spotify
# With the desktop app open, follow changes until Ctrl+C
AudioPilot.Cli.exe watch --json --redact
```

Commands forward to a running AudioPilot instance. Supported commands can also run headlessly when the app is closed.
See [docs/CLI.md](docs/CLI.md) for all commands, process selection, JSON output, and automation examples.

## Screens

### Mixer

Use Volume Mixer to balance playback by app. Recording Mixer shows which apps are using an input and lets you
choose their preferred microphones. Recording levels can affect other apps sharing the same microphone.

<!-- markdownlint-disable MD033 -->
<p align="center">
  <img src="docs/images/volume_mixer.png" alt="AudioPilot volume mixer" width="48%" />
  <img src="docs/images/recording_mixer.png" alt="Recording Mixer showing two apps sharing a microphone" width="48%" />
</p>
<!-- markdownlint-enable MD033 -->

### Routines

Choose what should change, when it should run, and any requirements that must be met. Any configured trigger can run
a routine, and you can also give it a hotkey or tray entry. Optional device, app, power, network and time
requirements help limit when routines run.
Named hotkey groups cycle through eligible routines in their saved order.

Use **Audio device change** to switch to a headset when it connects, or react to any input or output
disconnecting. Use **Audio device activity** to lower music while a microphone is in use. With restoration
enabled, AudioPilot restores the previous mix after the last active trigger ends.

Other triggers include application launch, focus, exit, playback or recording, power and network changes,
Steam Big Picture, AudioPilot startup, Windows lock, unlock and resume. Set quiet hours with a scheduled
range and choose the default **Schedule time zone** in Settings.

<!-- markdownlint-disable MD033 -->
<p align="center">
  <img src="docs/images/routines_dashboard.png" alt="AudioPilot routines dashboard" width="68%" />
</p>
<details>
  <summary>See a configured routine in the editor</summary>
  <p align="center">
    <img src="docs/images/routine_editor.png"
      alt="Routine editor with headset targets, a Steam Big Picture trigger, and restore on exit" width="78%" />
  </p>
</details>
<!-- markdownlint-enable MD033 -->

### Settings

Choose your language and theme, configure app behavior, and expand shortcut groups as needed. Language changes and
theme previews apply immediately. Apply settings or enable auto-save to keep your choices.

<!-- markdownlint-disable MD033 -->
<p align="center">
  <img src="docs/images/settings.png"
    alt="Settings showing language, theme, auto-save, app sounds, and window and tray controls" width="60%" />
</p>
<!-- markdownlint-enable MD033 -->

See the [user guide](docs/USER_GUIDE.md#how-the-app-is-organized) for the full device lists, quick picker, and control details.

## Troubleshooting

- Hotkey does nothing? Check for a conflict with another app and confirm the hotkey is saved.
- Switch failed? Confirm the target device is still connected and active.
- Headset missing? Check Bluetooth pairing and power, then refresh the device list.
- Audio slow to return after sleep? Wait briefly for recovery, then reopen from tray or run `AudioPilot.Cli.exe refresh`.
- Reporting a problem? Open **Settings > Maintenance > Diagnostics…**, or use
  `AudioPilot.Cli.exe diagnostics export-bundle .\support-bundle.zip --json`. Review the redacted bundle before sharing.

For deeper troubleshooting and recovery steps, use [docs/USER_GUIDE.md](docs/USER_GUIDE.md).

## Contributing

- [Contribute or validate translations](docs/TRANSLATIONS.md)
- [Prepare an offline Microsoft Store submission draft](docs/MICROSOFT_STORE.md)

If you want to change AudioPilot rather than just use it:

- Workflow and local validation: [docs/CONTRIBUTING.md](docs/CONTRIBUTING.md)
- Architecture and implementation guidance: [docs/DEVELOPER_GUIDE.md](docs/DEVELOPER_GUIDE.md)
- Release process: [docs/RELEASING.md](docs/RELEASING.md)
- Updater architecture: [AudioPilot.Updater/README.md](AudioPilot.Updater/README.md)
- Production update operations: [docs/UPDATE_STABLE.md](docs/UPDATE_STABLE.md)

### Build From Source

AudioPilot uses C# 15 and WPF on .NET 11. On Windows, install the .NET 11 SDK and PowerShell 7, then run:

```powershell
git clone https://github.com/Haanuwaa/AudioPilot.git
cd AudioPilot
pwsh ./scripts/build.ps1
pwsh ./scripts/run-tests.ps1 -Category unit -NoBuild -NoRestore
dotnet run --project AudioPilot/AudioPilot.csproj -c Release --no-build --no-restore
```

## Support Expectations

AudioPilot is maintained by one person.

- Report reproducible bugs in [Issues](https://github.com/Haanuwaa/AudioPilot/issues); pull requests are welcome.
- Use [Discussions](https://github.com/Haanuwaa/AudioPilot/discussions) for setup questions, workflows, and feature ideas.
- Response time is best-effort rather than guaranteed.
- Small, focused fixes and clear repro steps are much easier to act on than broad requests.

If you are opening an issue, include the shortest reproducible setup you can, and use redacted diagnostics unless exact
paths or names are needed.

## License

MIT License. See [LICENSE](LICENSE).

Bundled libraries, runtime and installer components, and Unicode emoji data have separate notices in
[THIRD-PARTY-NOTICES.txt](THIRD-PARTY-NOTICES.txt).
