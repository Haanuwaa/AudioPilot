# Changelog

## [1.0.0] - 2026-12-28

Initial release of AudioPilot, a Windows app for audio control and automation.

[Devices](#device-switching) · [Mixers](#mixers-and-app-routing) ·
[Shortcuts](#global-shortcuts-and-microphone-controls) · [Controllers](#controllers-and-stream-deck) ·
[Routines](#routines) · [Media](#media-and-desktop-controls) · [Diagnostics](#cli-settings-and-diagnostics) ·
[Installation](#installation-and-updates)

### Device Switching

- Build separate output and input switch orders. Cycle with global shortcuts or from the tray, or choose a specific
  device in the app, Device Picker, or CLI. Shortcuts can also cycle in reverse.
- Choose which Windows audio roles to switch, including Communications. Optionally preserve applicable volume levels
  and mute states across device changes, and set optional per-device output volume caps (1% to 100%) and L/R balance
  (-100% to +100%) on stereo and surround (4.0 / 5.1 / 7.1) output devices. Preview the left and right channel
  levels at the cap without playing a test sound or changing device volume.
- Use the keyboard-friendly Device Picker to search saved devices or show every available output or input. The list
  refreshes on device changes, and eligible Bluetooth devices can reconnect before switching.
- Use the saved device order for automatic fallback. Choose whether to switch back when a preferred device returns.

See [device switching and the Device Picker](USER_GUIDE.md#device-picker).

### Mixers and App Routing

- Adjust output, input, System Sounds and individual app volumes in the main mixers. Select several playback apps
  to adjust their volume or mute together while preserving their relative volume differences.
- Use Quick Mixer for output and input controls, live Windows signal meters, and keyboard search. Select
  playback groups independently of the main window. Pin apps on either tab and optionally sort Output by **Playing first**.
- Save a playback group once and recall it in either mixer. Assign volume and mute shortcuts to the group.
  Selecting the group leaves levels alone and marks unavailable members.
- Use **Check routing** to compare active output and input sessions with saved app preferences and
  Windows defaults. Choose **Windows default** to clear an assignment. An app can still select its own device.
- Expand **Voicemeeter routing** to see which apps share a strip, which strips feed a recording bus and
  whether the running edition supports the selected endpoint. The same read-only check is available in the CLI.
- Inspect active or idle sessions on a device, including separate playback levels and mute states.
  Create a shared routine shortcut to cycle one app through selected outputs or inputs.
- See when apps share an input before adjusting its volume.
- Save playback levels, mute states and selected Windows app output preferences as a routine draft from Quick Mixer.
- Review and undo eligible device switches, playback routes, mixer edits and volume shortcuts during this
  session. Undo checks for later changes and leaves input mute unchanged.

See [Quick Mixer](USER_GUIDE.md#quick-mixer) and the [main mixers](USER_GUIDE.md#mixer-view).

### Global Shortcuts and Microphone Controls

- Open the main window, Device Picker or Quick Mixer without leaving a game. Adjust the volume of the main
  output, main input or foreground app in steps as small as 0.1 percentage point.
- Adjust or mute a specific playback app by shortcut while another window has focus.
- Optionally show the default input's mute state in the tray icon, including when the state is uncertain.
- Hold a shortcut to mute temporarily or use push-to-talk to keep default microphones muted between presses.
  Choose the scope of **Mute output** and **Mute input** independently. **Deafen** targets all default outputs and inputs.
- Test speakers, headphones and microphones without changing Windows defaults. Watch the mic level and
  choose where to monitor your input.

See [hotkeys and actions](USER_GUIDE.md#hotkeys-and-actions) and
[audio tests](USER_GUIDE.md#test-speakers-headphones-or-a-microphone).

### Controllers and Stream Deck

- Assign gamepad chords or MIDI buttons to shortcuts and routines. Test inputs in Diagnostics. Extra buttons
  such as rear paddles work separately when Windows reports distinct controls.
- Set up [Mix balance](USER_GUIDE.md#mix-balance) in Quick Mixer. Favor one side of an app or group pair
  by lowering the other. Use Center to restore unchanged levels.
- Use a relative MIDI encoder for a saved group or a fader or knob for Mix balance.
- Map MIDI faders and encoders to the main output, main input, foreground app or a specific app. Learn a control,
  filter ports and use soft takeover to avoid jumps. Send feedback to indicators for selected routine states.
- The bundled [Stream Deck plugin](../integrations/stream-deck/README.md) shows routine activity and temporary
  volume reductions. Adjust playback apps, saved groups and Mix balance, open panels, assign separate play
  and pause keys or cycle the current seek distance.

See [controller setup and feedback](CONTROLLERS.md).

### Routines

- Save named setups for default devices, Communications devices, per-app routes, per-app playback volume and mute rules,
  fractional volume levels, and mute. Run them from the app, tray, CLI, or a shortcut. Multiple routines can share a
  shortcut and cycle in order.
- Choose **Lower to at most** for playback volume actions to leave quieter apps and outputs at their current level.
- Switch Windows defaults and route individual apps in the same routine. Optionally apply those routes
  to apps that open or restart while an automatic routine stays active.
- [Connect OBS Studio](USER_GUIDE.md#connect-obs-studio) to run a routine while streaming, recording or
  doing either. For example, lower music until both outputs stop. You can also require a particular
  OBS state before a different trigger runs. AudioPilot reads status without controlling OBS.
- [Lower music while an app uses an input or plays audio](AUDIO_ACTIVITY.md) with relative levels and separate
  fade times for reducing and restoring volume. Preview the playback trigger and adjust its activation and release levels.
- Preview estimated audio changes with **Check routine**, follow conflict links to the relevant fields and
  review activation, skip and restoration details in **Recent activity**.
- Trigger routines when an app opens, gains focus or exits, or while Steam Big Picture is active.
  Watch for connections or disconnections across all audio devices, outputs, inputs or a specific device.
  A specific device can also trigger a routine when it gains or loses a default role, including communications.
  Other triggers include network connections, scheduled times or ranges, audio device activity, power source changes,
  AudioPilot startup, Windows lock, unlock and resume.
- Keep device and application stream triggers active across short interruptions with an optional release delay.
- [Detect speech locally](AUDIO_ACTIVITY.md#lower-music-during-speech) from a voice chat app, your microphone
  or both. Use **Check mic settings** to compare background noise with your normal speaking voice.
  Test each source before saving. Analysis requires permission for this session and only triggers
  temporary reductions. Optionally wait for the chat app to use a microphone before analyzing sound.
- Combine automatic triggers and require all selected conditions to pass. Check output and input separately,
  including mute state and communications defaults. Check streams, shared website audio, foreground apps,
  power, networks and time windows. Pause automation without losing your setup.
- Optionally match a foreground app by its window title. Search saved routines by their actions and
  conditions as well as names, shortcuts and triggers.
- Restore previous audio after supported stateful routines end, with safeguards for newer manual changes and
  microphone controls.
- Optionally play a chime when a routine changes audio. When AudioPilot is hidden, genuine automatic routine failures
  share one Windows notification until they clear.

See [routines, triggers, and conditions](USER_GUIDE.md#routines).

### Media and Desktop Controls

- Play, pause, skip, and show the current track in supported Windows media sessions. Seek forward or backward by a
  configurable step from 0.1 seconds to one hour. Optional overlays show action feedback, track details and cover art
  when available, or app icons for foreground volume controls.
- Open [Now playing](USER_GUIDE.md#now-playing) from the tray, Quick Mixer, a shortcut or the CLI.
  Choose a player for this session and use its available playback controls. **Ctrl+P** keeps the
  panel open while you switch apps. You can hide media details in temporary overlays.
- Choose a preferred player for media shortcuts, track information and CLI commands. Allow Windows to choose
  another player if the preferred app has no session. An unsupported command stays with the selected player.
- Use the browser extension on its own to mute the current tab or play and pause a supported player.
  Connect the MSI's optional [browser companion](BROWSER.md) to pin a tab, mute it in Quick Mixer
  or run routines when a shared website plays audio.
  Browser connection starts disabled. A missing pin blocks commands until you choose a new target or
  clear the pin. Ordinary media shortcuts work without the extension.
- Assign **Cycle seek step** to switch between saved distances for this session. Use **Cycle media player**
  to change the active target without replacing your preferred player.
- Run in the tray and optionally start with Windows. Configure tray left-click, double-click, and middle-click actions
  (including Quick Mixer, Device Picker, device switching, Mute output, Mute input and Deafen).
  Open Device Picker, Quick Mixer and Routines from the taskbar Jump List and use media buttons in the
  taskbar thumbnail. Portable copies have separate Jump Lists by path. Selecting an update notification
  opens **Settings > Updates** directly.
- Pin Device Picker and Quick Mixer as independent windows with saved layouts and separate **Always on top** controls.
  Choose a light, dark, or system theme.
- Switch the app and updater between English, Spanish, Brazilian Portuguese, German, French, Simplified and
  Traditional Chinese, Russian, Japanese, Arabic, Italian, Korean, Turkish, Polish, Thai, Hindi, Indonesian and
  Ukrainian without restarting.
  The Arabic interface supports right-to-left navigation. Numeric editors accept Devanagari, Thai, Arabic-Indic and
  full-width digits.

See [media controls](USER_GUIDE.md#media-controls) and [startup and tray](USER_GUIDE.md#startup-and-tray).

### CLI, Settings, and Diagnostics

- AudioPilot leaves newer settings formats untouched and skips their routines to avoid running
  actions without the required conditions or volume limits.
- Script device, mixer, media, routine and settings changes with `AudioPilot.Cli.exe`. Use JSON output and shell
  completion for automation. Supported commands can run without the desktop app. Use `browser status` with
  the app open to check the connection without listing sites.
- Read interactive command help, examples and results in any of the 18 interface languages.
  [Choose a language for one command](CLI.md#language-and-automation) with `--lang`. Redirected text defaults
  to English and JSON keeps the same schema and values across languages.
- Follow [live state](CLI.md#watch-live-state) with `AudioPilot.Cli.exe watch --json` while the desktop app runs.
  Add `--redact` to mask device names and routine IDs in snapshots and changes.
- Check fallback status, audio state and references from the CLI. Refresh without discarding unsaved edits.
- Clear temporary tuning overrides with `runtime reset <key>` or `runtime reset all` without restarting AudioPilot.
- Enable optional auto-save, restore all or selected settings from a backup, or
  [share individual routines and MIDI controls](PRESETS.md). The CLI supports validation and dry runs.
- Review current-session operation history, shortcut registration (including gamepad and MIDI hosts), save and logging
  health, and on-demand audio defaults in **Diagnostics**, or view build details and links in **About AudioPilot**.
  Follow new entries in **Activity > Live log** or export a redacted support bundle, including updater logs
  when present. Review the local archive before sharing it.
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
