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

For most Windows PCs, choose the **x64 MSI installer** from the
[latest release](https://github.com/Haanuwaa/AudioPilot/releases/latest). It includes the runtime and installs for your
Windows account. Choose ARM64 for Windows on ARM, or a ZIP if you prefer a portable copy.

**Smaller portable download:** choose a **FrameworkDependent ZIP** from the
[latest release](https://github.com/Haanuwaa/AudioPilot/releases/latest) if you already have the matching
**.NET 11 Desktop Runtime** installed. It uses the shared runtime instead of bundling another copy.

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

| If your machine is... | Recommended artifact | Why |
| --- | --- | --- |
| Most modern Windows PCs | `AudioPilot-<version>-x64.msi` | Includes the runtime, shortcuts, and Windows uninstall support |
| Windows on ARM | `AudioPilot-<version>-arm64.msi` | Native ARM64 installer with the runtime included |
| A PC with the matching .NET 11 Desktop Runtime installed | `FrameworkDependent-win-x64.zip`, `FrameworkDependent-win-arm64.zip`, or `FrameworkDependent-win-x86.zip` | Smaller portable download using the shared runtime |
| A PC where you want a portable copy | `SelfContained-win-x64.zip`, `SelfContained-win-arm64.zip`, or `SelfContained-win-x86.zip` | Includes the runtime; extract the whole folder and run AudioPilot |
| Windows installations that require 32-bit binaries | `AudioPilot-<version>-x86.msi` | Includes the runtime and Windows uninstall support |

### Self-Contained vs Framework-Dependent

| Package type | Choose it when... | Tradeoff |
| --- | --- | --- |
| Self-contained | You want the simplest download-and-run path | Larger download, but no separate .NET install |
| Framework-dependent | You already have the .NET 11 Desktop Runtime installed or want a smaller package | Smaller download, but requires the runtime on the machine |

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

- Switch output and input devices from global hotkeys (keyboard, mouse, Xbox/PlayStation/HID gamepad chords, or MIDI
  triggers), configurable tray icon clicks (left, double, and middle click), routines, or CLI commands. Choose a saved
  device directly with the keyboard-friendly [device picker](docs/USER_GUIDE.md#device-picker).
- Map continuous USB or virtual **MIDI faders and knobs** to master output, microphone, foreground app, or per-app
  volumes under **Settings > MIDI controllers**, with live **Learn** capture and port filters.
- Set optional per-device **output volume caps** (1%–100%) and **L/R balance** (-100% left to +100% right on stereo
  and 4.0 / 5.1 / 7.1 surround outputs). Preview the left and right levels at the cap before saving. The limits
  apply to switches, hotkeys, mixer edits, routines, and CLI commands.
- Preserve output app/session levels and microphone levels across device switches when enabled.
- Adjust output and input volume with dedicated hotkeys.
- Adjust playback and recording levels in the main mixers, or open the [Quick mixer](docs/USER_GUIDE.md#quick-mixer)
  from the tray or taskbar Jump List for volume, mute, and live activity meters.
- Toggle mute mic, mute sound, deafen, and media actions.
- Toggle Windows input monitoring with optional dedicated monitor output routing.
- [Test speakers, headphones, and microphones](docs/USER_GUIDE.md#test-speakers-headphones-or-a-microphone) without changing
  Windows defaults.
- Optionally check for newer stable GitHub releases. Automatic checks are off by default. Official stable packages
  also offer [Update and restart](docs/USER_GUIDE.md#install-an-update), with your approval before downloading or installing.
- Route one app's output, input, or both to different devices without changing system defaults, and add multi-app
  playback volume & mute rules inside any routine (with live catch-up and automatic restore on stateful routines).

### Automation and controller integrations

- [Pin a browser tab](docs/BROWSER.md) for media shortcuts or trigger a routine when a website makes sound.
  Install AudioPilot with the Windows installer (MSI), enable **Browser connection**, and check
  [extension availability and setup](https://haanuwaa.github.io/AudioPilot/browser.html) for your browser.
  Ordinary media shortcuts also work in the portable edition without an extension.
- [Save a mix as a routine](docs/USER_GUIDE.md#save-mix-as-routine) from Quick Mixer. Choose which app levels,
  mute states and device settings to keep.
- [Switch automatically when a device disconnects](docs/USER_GUIDE.md#automatic-fallback) using the saved output
  or input order. Optionally switch back when a preferred device returns.
- [Trigger routines on recording or playback](docs/AUDIO_ACTIVITY.md). Set a playback threshold to ignore
  quiet streams and use separate fades for lowering and restoring other applications.
- [Lower music during speech](docs/AUDIO_ACTIVITY.md#lower-music-during-speech) from a voice chat app,
  a microphone or both. Optional local analysis requires permission and never saves audio.
- [Preview audio changes](docs/USER_GUIDE.md#check-a-routine-before-running-it) and
  [review recent routine activity](docs/USER_GUIDE.md#recent-routine-activity).
- [Start from a template or share a preset](docs/PRESETS.md) without replacing your entire configuration.
- [Restore all or selected settings](docs/USER_GUIDE.md#export-and-import-settings) from a backup.
- [Review audio changes in Diagnostics](docs/USER_GUIDE.md#understanding-and-repairing-audio-settings).
  Inspect active routines, undo recent mixer changes and repair missing devices or applications.
- [Test controllers and configure MIDI feedback](docs/CONTROLLERS.md), including optional status lights.
  [Stream Deck routine keys](integrations/stream-deck/README.md) can show active routines and temporary reductions.
- Run `AudioPilot.Cli.exe watch --json` with the desktop app open to follow [live state](docs/CLI.md#watch-live-state).

Use the bundled CLI and run `AudioPilot.Cli.exe --help` to see the available commands.
Install the Stream Deck plugin separately.

## User Documentation

- Setup, tasks, troubleshooting, and settings: [docs/USER_GUIDE.md](docs/USER_GUIDE.md)
- Automation and scripting: [docs/CLI.md](docs/CLI.md)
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
```

Commands forward to a running AudioPilot instance. Supported commands can also run headlessly when the app is closed.
See [docs/CLI.md](docs/CLI.md) for all commands, process selection, JSON output, and automation examples.

## Screens

### Mixer

AudioPilot includes both a Volume Mixer for playback sessions and a Recording Mixer for input-side sessions, so you can
rebalance either side without opening Windows audio panels.

<!-- markdownlint-disable MD033 -->
<p align="center">
  <img src="docs/images/volume_mixer.png" alt="AudioPilot volume mixer" width="48%" />
  <img src="docs/images/recording_mixer.png" alt="AudioPilot recording mixer" width="48%" />
</p>
<!-- markdownlint-enable MD033 -->

### Routines

Choose what should change, when it should run, and any requirements that must be met. Any configured trigger can run
a routine, and you can also give it a hotkey or tray entry. Overlapping active
triggers share one activation and restore audio only after the last one ends. Specific device availability triggers and
optional device, app, network, and time/day requirements help limit when routines run.
Named hotkey groups cycle through eligible routines in their saved order.

Routines save changes to output and input devices, communications defaults, volume, and mute. They can react to
application launch, focus, exit, playback or recording. Other triggers include schedules, network changes, Steam
Big Picture, device changes, AudioPilot startup, Windows lock, unlock and resume. Set the default **Schedule time
zone** in Settings.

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
    alt="Settings showing language, theme, auto-save, app sounds, and overlay controls" width="60%" />
</p>
<!-- markdownlint-enable MD033 -->

See the [user guide](docs/USER_GUIDE.md#how-the-app-is-organized) for the full device lists, quick picker, and control details.

## Performance

Quick Mixer samples peaks while visible. An optional [playback level trigger](docs/AUDIO_ACTIVITY.md#trigger-on-playback-level)
can monitor matching streams in the background, and its editor has a separate live preview. Gamepad and MIDI
listeners stay off when no shortcuts or faders are configured.

Measured on a Release build (**AMD Ryzen 7 5700X**, 8C/16T, Windows 11 build 26300, `.NET 11.0.1` x64) using
[`AudioPilot.Benchmarks`](AudioPilot.Benchmarks/Program.cs):

| Benchmark | Measured (median / p95) | Scope & notes |
| --- | --- | --- |
| Warmed named-pipe IPC (`transport`, 500 samples) | **0.29 ms** / 0.35 ms | Production client framing, dispatch, and reply parsing |
| Fresh CLI launch + IPC + exit (`startup`, 20 samples) | **34.9 ms** / 40.9 ms | `AudioPilot.Cli.exe status --json` (native pipe forwarder, self-contained R2R; **37.6 ms** median framework-dependent) against a warmed peer |
| Quick Mixer open & layout (`quick-mixer-ui`, 24 cases) | **44.3–77.0 ms** (median range) | 6 realized rows across 8–256 apps, **0 / 146** closed windows retained after GC |
| Quick Mixer live meter UI projection (`quick-mixer-ui`) | **0.005–0.058 ms** / 0.33–0.54 ms | Realized-row meter update and WPF layout per frame. Playing-first reorder p95 was 15.8 ms at 64 apps and 11.8 ms at 256 |
| Live Core Audio metering at 60 Hz (`metering`, 23 sources) | **0.95 ms** / 1.15 ms | 1,048 B steady worker alloc/frame, ~4.3% of 1 core (~0.27% total CPU), 0 net handle growth over 20 reopen cycles |

The Quick Mixer measurements use offscreen WPF controls with synthetic sessions in English and Spanish,
dark and light themes, and both mixer modes. The range covers individual case medians or p95 values.
Each case uses one warmup followed by five measured opens. These figures exclude GPU pacing and audio drivers.

Reproduce locally from a Release build:

```powershell
pwsh ./scripts/benchmark.ps1 -Mode Startup -BuildCliFixture
pwsh ./scripts/benchmark.ps1 -Mode Transport
dotnet build AudioPilot.Benchmarks/AudioPilot.Benchmarks.csproj -c Release
dotnet AudioPilot.Benchmarks/bin/Release/net11.0-windows10.0.19041.0/AudioPilot.Benchmarks.dll quick-mixer-ui artifacts/benchmarks/quick-mixer/local
dotnet AudioPilot.Benchmarks/bin/Release/net11.0-windows10.0.19041.0/AudioPilot.Benchmarks.dll metering artifacts/benchmarks/metering/local 5
```

See [docs/DEVELOPER_GUIDE.md](docs/DEVELOPER_GUIDE.md#quick-mixer-and-on-demand-metering) for probe methodology and
[scripts/README.md](scripts/README.md) for BenchmarkDotNet suites (`mixer`, `dsp`, `input`, `routines`, `codec`,
`settings`, `export`).

## Troubleshooting

- Hotkey does nothing: check for a conflict with another app and confirm the hotkey is saved.
- Switch failed: confirm the target device is still connected and active.
- Wireless device seems stale: Bluetooth reconnect preflight may recover it, but a device that stays unavailable still
  fails the switch.
- Resume behavior seems stale: wait briefly for recovery, then reopen from tray or run `AudioPilot.Cli.exe refresh`.
- Need share-safe diagnostics? Open **Settings > Maintenance > Diagnostics…**, or use
  `AudioPilot.Cli.exe diagnostics export-bundle .\support-bundle.zip --json`.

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
