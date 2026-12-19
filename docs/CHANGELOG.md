# Changelog

## [1.0.0] - 2026-12-19

Initial release of AudioPilot, a Windows app for audio control and automation.

### Device Switching

- Build separate output and input switch orders. Cycle with global shortcuts or from the tray, or choose a specific
  device in the app, Device Picker, or CLI. Shortcuts can also cycle in reverse.
- Choose which Windows audio roles to switch, including Communications. Optionally preserve applicable volume levels
  and mute states across device changes, and set optional per-device output volume caps (1% to 100%) and L/R balance
  (-100% to +100%) on stereo and surround (4.0 / 5.1 / 7.1) playback devices. Preview the left and right channel
  levels at the cap without playing a test sound or changing device volume.
- Use the keyboard-friendly Device Picker to search saved devices or show every available output or input. The list
  refreshes on device changes, and eligible Bluetooth devices can reconnect before switching.
- Use the saved device order for automatic fallback. Choose whether to switch back when a preferred device returns.

See [device switching and the Device Picker](USER_GUIDE.md#device-picker).

### Mixers and App Routing

- Adjust output, microphone, system sounds, and individual app levels in the main mixers. Select several playback apps
  to adjust their volume or mute together while preserving their relative volume differences.
- Use Quick Mixer for playback and recording controls, live Windows signal meters, and keyboard search. Select
  playback groups independently of the main window. Pin apps on either tab and optionally sort Output by **Playing first**.
- Set an app's preferred output or input and see which device its current audio session uses. Use **Windows default**
  to clear an assignment. Recording controls can affect other apps that share the same microphone level.
- Save the current mix as a routine draft from Quick Mixer.
- Review and undo recent playback mute changes, mixer edits and volume shortcuts in the mixer or Diagnostics.
  Undo shows the affected devices or sessions and leaves microphone mute unchanged.

See [Quick Mixer](USER_GUIDE.md#quick-mixer) and the [main mixers](USER_GUIDE.md#mixer-view).

### Global Shortcuts and Microphone Controls

- Open AudioPilot, Device Picker, or Quick Mixer with global shortcuts, including when a focused app prevents native
  hotkey delivery. If Windows declines to focus the main window, it appears briefly and can be clicked to activate it.
- See the current Output and Input devices in Device Picker, with role labels when Windows uses different defaults.
- Assign shortcuts for output, input, and foreground-app volume or mute, with volume steps as small as 0.1 percentage
  point. Use **Deafen** to mute the Windows default-role output and input devices.
- Configure push-to-talk or hold-to-mute for temporary microphone control. Push-to-talk keeps the default microphones
  muted between presses while it is enabled.
- Assign Xbox/XInput, PlayStation (DualShock 4, DualSense, and DualSense Edge over USB or Bluetooth), and generic
  HID/DirectInput gamepad button chords (including back paddles `L4`, `R4`, `L5`, `R5`) directly in any global or
  routine shortcut field (for example, `Gamepad:Back+RB`, `Gamepad:L4`, `Gamepad:Mute`, or `Gamepad:Touchpad+RB`),
  including switching, mute/deafen, repeating volume/seek, push-to-talk, hold-to-mute, and routines, with zero
  background polling or Raw Input listeners when no gamepad shortcuts are assigned.
- Assign USB or virtual MIDI controller triggers (pads, buttons, keys, and foot switches such as `Midi:Ch1:Note36`,
  `Midi:Ch10:CC64`, or `Midi:Any:Note48`) directly in any global or routine shortcut field, including repeating
  volume/seek, push-to-talk, and hold-to-mute. AudioPilot opens MIDI inputs for configured shortcuts or mappings
  and while listening for a new assignment.
- Use [soft takeover and feedback](CONTROLLERS.md) to prevent volume jumps and keep a controller in sync.
- Test controllers, configure MIDI status lights and see active routine and ducking feedback on Stream Deck.
- Lower music during speech from an app, microphone or both with optional local analysis and session consent.
  Preview each source, tune the microphone separately or limit analysis to when the app uses a microphone.
  Temporary volume reductions can reverse a return fade when speech or a playback level trigger resumes.
- Map continuous USB or virtual MIDI faders and rotary encoders (7-bit CC or 14-bit Pitch Bend, Absolute or Relative
  2's complement / binary offset / sign-bit modes, with live **Learn**, on-demand **Detect MIDI ports**, and optional
  MIDI port include/exclude filters in **Settings > MIDI controllers** and the CLI) directly to Master output,
  Microphone, Foreground app, or specific application volumes via a shared reference-counted MIDI hub with 25 ms
  coalescing.
- Test speakers, headphones, and microphones without changing Windows defaults. Check live mic levels and monitor
  microphone input through a chosen output.

See [hotkeys and actions](USER_GUIDE.md#hotkeys-and-actions) and [audio tests](USER_GUIDE.md#test-speakers-headphones-or-a-microphone).

### Routines

- Save named setups for default devices, Communications devices, per-app routes, per-app playback volume and mute rules,
  fractional volume levels, and mute. Run them from the app, tray, CLI, or a shortcut. Multiple routines can share a
  shortcut and cycle in order.
- [Lower music while an app records or plays audio](AUDIO_ACTIVITY.md) with relative levels and separate
  fade times for reducing and restoring volume. Preview the playback trigger and adjust its activation and release levels.
- Preview estimated audio changes with **Check routine**, follow conflict links to the relevant fields and
  review activation, skip and restoration details in **Recent activity**.
- Trigger routines when an app opens, gains focus, or exits, or while Steam Big Picture is active. Use device changes,
  network connections, schedules (with a configurable default **Schedule time zone** in Settings), AudioPilot startup,
  Windows lock, Windows unlock, or system resume as triggers.
- Press F5 in either network name field in the Routine Editor to refresh Wi-Fi suggestions.
- Combine automatic triggers and require all selected device, app, network, and time conditions to pass. Temporarily
  pause automatic routines without losing your setup.
- Restore previous audio after supported stateful routines end, with safeguards for newer manual changes and
  microphone controls.
- Optionally play a chime when a routine changes audio. When AudioPilot is hidden, genuine automatic routine failures
  share one Windows notification until they clear.

See [routines, triggers, and conditions](USER_GUIDE.md#routines).

### Media and Desktop Controls

- Play, pause, skip, and show the current track in supported Windows media sessions. Seek forward or backward by a
  configurable step from 0.1 seconds to one hour. Optional overlays show action feedback, track details and cover art
  when available, or app icons for foreground volume controls.
- Choose a preferred player for media shortcuts, track information and CLI commands. Allow Windows to choose
  another player if the preferred app has no session. An unsupported command stays with the selected player.
- The installed edition includes an optional [browser companion](BROWSER.md). With the separate extension,
  pin a tab, mute it in Quick Mixer or run routines when a shared website plays audio.
  Browser connection starts disabled. Ordinary media shortcuts work without the extension.
- Run in the tray and optionally start with Windows. Configure tray left-click, double-click, and middle-click actions
  (including Quick Mixer, Device Picker, device switching, mute sound/mic, and deafen). Open Device Picker, Quick Mixer,
  and Routines from the taskbar Jump List (with an isolated path-scoped shell identity on portable builds), and use
  media buttons in the taskbar thumbnail. Selecting an update notification opens **Settings > Updates** directly.
- Pin Device Picker and Quick Mixer as independent windows with saved layouts and separate **Always on top** controls.
  Choose a light, dark, or system theme.
- Switch the app and updater between English, Spanish, Brazilian Portuguese, German, French, Simplified
  Chinese, Russian and Japanese without restarting. Spanish uses shared wording across regions.

See [media controls](USER_GUIDE.md#media-controls) and [startup and tray](USER_GUIDE.md#startup-and-tray).

### CLI, Settings, and Diagnostics

- Script device, mixer, media, routine, and configuration tasks with `AudioPilot.Cli.exe` (including `devices list
  midi`, `cycle set-cap`, and `cycle set-balance`). Use JSON output and shell completion for automation. Supported
  commands work through the running app or headlessly.
- Follow [live state](CLI.md#watch-live-state) with `AudioPilot.Cli.exe watch --json` while the desktop app runs.
  Add `--redact` to mask device names and routine IDs in snapshots and changes.
- Check fallback status, audio state and references from the CLI. Refresh without discarding unsaved edits.
- Clear temporary tuning overrides with `runtime reset <key>` or `runtime reset all` without restarting AudioPilot.
- Enable optional auto-save, restore all or selected settings from a backup, or
  [share individual routines and MIDI controls](PRESETS.md). The CLI supports validation and dry runs.
- Review current-session operation history, shortcut registration (including gamepad and MIDI hosts), save and logging
  health, and on-demand audio defaults in **Diagnostics**, or view build details and links in **About AudioPilot**.
  Copy redacted diagnostics or export a support bundle (including redacted updater logs when present) for
  troubleshooting.
- See what is controlling the current audio state in Diagnostics. Review missing device and application
  references and preview replacements before saving.

See the [CLI reference](CLI.md), [common settings](USER_GUIDE.md#common-settings), and
[bug-report diagnostics](USER_GUIDE.md#safe-diagnostics-for-a-bug-report).

### Installation and Updates

- Choose a per-user MSI or a portable ZIP for x64, ARM64, or x86. The installer includes the runtime and offers a CLI
  PATH option. Portable builds are available with the runtime included or as a smaller framework-dependent download.
- Check for updates in official stable packages and approve the exact version from the app or CLI. AudioPilot stays
  open during downloading and verification, and the transfer can be paused, resumed, or canceled.
- Use smaller portable update packages when available, with full package fallback. Installation preserves settings
  and applies autosave and microphone safeguards. MSI and portable installs can roll back if the new version fails
  its startup health check.

See [downloads and system requirements](../README.md#get-audiopilot) and [installing an update](USER_GUIDE.md#install-an-update).
