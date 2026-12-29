AudioPilot
==========

Windows audio controls and automation for gaming, calls, and everyday use.

- Adjust the game or browser you are using with volume and mute hotkeys, leaving other apps unchanged.
- Use push-to-talk to speak while holding a key, or hold-to-mute for a temporary pause.
- Apply devices, volume levels, and mute states automatically with routines.

Build information
-----------------
Version: {{VERSION}}
Release date: {{RELEASE_DATE}}
Build configuration: {{CONFIGURATION}}
Integrated updater: {{INTEGRATED_UPDATER}}
Target framework: {{TARGET_FRAMEWORK}}
Runtime identifier: {{RUNTIME_IDENTIFIER}}
Deployment: {{DEPLOYMENT}}
ReadyToRun: {{READY_TO_RUN}}
Minimum compatible OS: Windows 10 version 2004 or later, including Windows 11
CPU: .NET 11 baseline (x86/x64 requires SSE4.2 and POPCNT; older CPUs such as Intel Core 2 are not supported)
Repository: {{REPOSITORY_URL}}
License: MIT (see licenses/LICENSE)

Third-party libraries, runtime, installer components, and Unicode data: see licenses/THIRD-PARTY-NOTICES.txt.
{{UPDATER_NOTICES_BLOCK}}
Windows download warnings
-------------------------
{{SIGNING_WARNING}}
For portable downloads, check the ZIP checksum before extraction. Keep the files together and check the executable you plan to run. Leave Windows security protections enabled.
Download help: {{REPOSITORY_URL}}/blob/main/docs/USER_GUIDE.md#download-verification-and-windows-warnings

Getting started
---------------
In Settings, follow Windows or choose English, Spanish, Brazilian Portuguese, German, French, Simplified Chinese, Traditional Chinese, Russian, Japanese, Arabic, Italian, Korean, Turkish, Polish, Thai, Hindi, Indonesian, or Ukrainian. The app and updater switch immediately. Save the preference with your other settings.
Use Export Settings before moving to another computer. Import Settings selects all changed groups by default. Expand the group list to restore only part of a backup.
Under Settings > Global shortcuts, assign app-volume shortcuts in Foreground app or microphone hold shortcuts in While holding a key. Use Apply settings to save. These shortcuts start unassigned.
Push-to-talk also requires Enable push-to-talk. Applying it mutes the default microphones until its key is held. Hold-to-mute restores the prior mute state on release.
Browser volume shortcuts can affect tabs and windows that share audio sessions. They do not control individual tabs.
Use Routines for automatic audio actions. To cycle devices, add them on Output or Input, assign a switch hotkey, and save. Minimize to tray to keep your controls available.
Under Settings > Device switching, Automatic fallback can choose the next available device from your switch order when a device disconnects.

Use the Output and Input device context menus to test speakers, headphones, or microphones without changing Windows defaults.
Use Set volume & balance on an output device to limit volume and adjust stereo or surround balance. Preview the left and right levels at the cap without playing audio or changing device volume.

Configurable global hotkeys
---------------------------
These work while AudioPilot is in the tray. Assign device-switch hotkeys on the Output and Input tabs, and other global hotkeys in Settings.
Unassigned actions are available but do not have a default key combination.

- Show or hide AudioPilot: Ctrl+Alt+H
- Show audio status: Unassigned
- Device picker: Unassigned (choose from saved switch orders or all available devices)
- Quick Mixer: Unassigned (also available from the taskbar Jump List)
- Switch to next output device: Unassigned
- Switch to previous output device: Unassigned
- Switch to next input device: Unassigned
- Switch to previous input device: Unassigned
- Now playing: Unassigned
- Show current track: Unassigned
- Play or pause media: Unassigned
- Next track: Unassigned
- Previous track: Unassigned
- Seek forward or backward: Unassigned (shared step defaults to 10 seconds)
- Cycle media player: Unassigned (changes the target for this session)
- Cycle seek step: Unassigned (session only, default steps 5s, 10s, 30s, 1m)
- Mute or unmute input: Unassigned
- Mute or unmute output: Unassigned
- Deafen or undeafen: Unassigned
- Toggle Listen to this device: Unassigned
- Raise output volume: Unassigned
- Lower output volume: Unassigned
- Raise input volume: Unassigned
- Lower input volume: Unassigned
- Raise or lower foreground app volume: Unassigned (step defaults to 5 percentage points)
- Mute or unmute foreground app: Unassigned
- Adjust or mute a specific playback app or saved group: Assign under Settings > Global shortcuts > Specific apps
- Favor either side or center Mix balance: Configure a pair and shortcuts in Quick Mixer > ... > Mix balance
- Push-to-talk: Off and unassigned (mute between presses when enabled)
- Hold-to-mute: Unassigned (restore the previous microphone mute state on release)
- Run a routine: Optional individual hotkey, or a shared hotkey for a named cycle group

Media players and browser tabs
------------------------------
Right-click the tray icon and choose Now playing. Select a player to direct media shortcuts to it until you choose another player, clear the pin or exit AudioPilot. Closing the panel keeps the selection.
Choose Use playback settings to clear the pin. Set a lasting preference under Settings > Global shortcuts > Media. Both editions can control Windows players.
To target one tab, use the installed edition, enable Browser connection and install the separate extension when available. Setup: https://haanuwaa.github.io/AudioPilot/browser.html
Pin the playing tab in the extension. If you close the pinned page, pin a new one or clear the pin before controlling another player.
With AudioPilot running, use AudioPilot.Cli.exe media open to show the panel or AudioPilot.Cli.exe browser status --json to check the connection without naming sites.

In-window keyboard shortcuts
----------------------------
- F1: Open the online guide for the current task, with README.txt as a fallback if the browser cannot be launched.
- Ctrl+1, Ctrl+2, Ctrl+3, or Ctrl+4: Open the Output, Input, Routines, or Settings tab.
- Esc: Hide the main window to the tray. During a microphone test, stop the test instead.
- Ctrl+Tab: Move to the next main tab.
- Ctrl+Shift+Tab: Move to the previous main tab.
- Ctrl+Tab, Ctrl+Shift+Tab and Ctrl+number also work in the Routine Editor, Diagnostics, audio state window, Quick Mixer and quick device picker. Section numbers start at 1 and include the numeric keypad.
- Ctrl+S: Save or apply the current tab.
- Ctrl+N: Create a routine.
- Ctrl+L: Open Search and filter for the current Output, Input, or Routines list.
- Diagnostics: Ctrl+1 through Ctrl+4 select Overview, Activity, Automation, or System. Ctrl+F searches the current section. F5 refreshes the snapshot.
- Enter on the focused routine list: Edit the single selected routine.
- Ctrl+F in a searchable picker: Focus its search box and select the current query.
- Quick device picker: Up/Down selects, Enter switches, Ctrl+Tab changes Output/Input, typing searches, and Esc clears the search query first or closes when empty. Opens with the next selectable device selected. Show all available devices is optional and remembered.
- Ctrl+P: Keep Quick Mixer, Device Picker or Now playing open while you switch apps. In Now playing, this lasts only while the panel is open.
- F5: Refresh audio devices in the main window. In Quick Mixer, device and app pickers, and Diagnostics, refresh the current view. In a network name field, refresh Wi-Fi suggestions.
- Ctrl+Z in a mixer list: Review eligible recent changes before choosing Undo. Changes expire after five minutes or when you close AudioPilot.
- Ctrl+A: Select all rows in a focused output, input, or routine list.
- Ctrl+W or Delete: Remove the selected rows from a focused output, input, or routine list.
- Alt+Up or Alt+Down: Move the selected device or routine in its ordered list.
- Left or Right: Adjust a focused mixer volume slider. Up and Down work too. Each press changes 0.1 percentage points; holding accelerates and releasing resets to fine control.
- Page Up or Page Down: Adjust a focused mixer slider by 5 percentage points. Home or End: Set minimum or maximum volume.
- Space: Mute or unmute the session for a focused mixer volume slider.
- Delete: Clear a focused hotkey field.
- Shift+F10 or the Menu key: Open the focused item's context menu.
- Enter or Esc in an editor or picker: Confirm or cancel when the dialog permits it.

Hotkey notes
------------
Assign keyboard shortcuts, supported mouse buttons, the mouse wheel, media keys or controller chords. Gamepads include XInput, DualShock 4, DualSense and generic HID/DirectInput devices. Back paddles work separately only when Windows sees distinct buttons.
For Stream Deck or Stream Deck Mobile, search Settings for Stream Deck, check the CLI path and choose Open plugin. Confirm in the Stream Deck desktop app. Assign Open AudioPilot > Quick Mixer to a key to test it.
Use MIDI Learn to capture notes or control changes. Map faders and knobs to volume using CC or Pitch Bend. Soft takeover helps avoid volume jumps on absolute controls.
In Diagnostics > Automation > Controller details, test a gamepad or MIDI controller. Settings > MIDI controllers > MIDI status lights can show when a routine is active.
Optional MIDI feedback can move a motorized fader. Check the output port before saving. See {{REPOSITORY_URL}}/blob/main/docs/CONTROLLERS.md
Display labels use familiar key names such as Num *, Num +, Enter, Page Up, Backspace, Print Screen, and Next Track. Runtime punctuation, number-row, international-key, and numpad-decimal labels follow the active Windows keyboard layout; saved and CLI values remain canonical.
Bindings shown here are release defaults. Your saved settings may differ.

Routines
--------
Choose audio actions, then when the routine runs. Normal and communications device targets, per-app or system volume levels, multi-app playback volume/mute rules, mute actions, and input monitoring actions are independent; unspecified actions leave audio unchanged.
Any configured automatic trigger can start a routine. Options include application launch, focus or exit, device changes, AudioPilot startup, Windows lock, unlock or resume, schedules, Steam Big Picture and network changes. Choose the default Schedule time zone in Settings.
Optional conditions must all pass for automatic and manual runs, including device state, a running app, a connected network, and day/time windows.
Start with a template in the routine editor or use Import preset to adapt a shared routine. Review app and device targets before enabling automation.
Use Check routine to preview changes. Test run applies the draft immediately without saving. Expand Recent activity on a saved routine to review what happened.
In Quick Mixer > Output, open the options menu and choose Save mix as routine to preview and edit a new draft.
By default, playback and recording triggers follow running audio streams, including silent ones. Enable a playback level threshold to wait for a signal. To lower music while recording, use Reduce by this % and enable restoration.
Speech detection is optional. It analyzes audio locally with permission for this session and never saves samples. Use Test detection before enabling a temporary reduction. Recorded voices and singing may also activate it.
Run now and CLI commands can run routines without a hotkey, tray entry, or automatic trigger. Optional hotkeys and tray entries also run routines manually. A named hotkey cycle group runs eligible routines in saved order.
Stateful automatic triggers can restore previous audio when the last active trigger ends, respecting newer audio changes. Manual runs apply actions once without starting a restoration lifetime.
Lock and unlock/resume triggers require AudioPilot to be running and do not wake the computer.

Troubleshooting
---------------
Open Settings > Maintenance > Diagnostics. In Overview, choose Explain audio state to see what active routines control. Recent changes lists eligible device switches, playback levels, playback mute changes and playback routes for review. Undo never changes input mute.
To replace a missing device or app across saved settings, open System > Settings > Review missing references. Check the affected settings before applying.

Optional update checks
----------------------
Settings > Updates > Check automatically is off by default. When enabled, AudioPilot checks public GitHub release metadata after startup and daily while running.
Check now checks release information even when automatic checks are off. Checking does not download or install a package; the manual release link remains available.
Official stable packages also offer Open updater. Update and restart asks for approval before downloading, verifying, installing and restarting. AudioPilot stays running until replacement is ready.
Pause or close stops progression toward installation; continuing requires fresh approval. Once installation is armed, it must finish or recover. Unsaved edits and microphone ownership can defer replacement.
GitHub receives your IP address and an AudioPilot user-agent. Settings, device names, and logs are not sent. CLI: config set check-for-updates true.

Help and support
----------------
- CLI help: AudioPilot.Cli.exe --help
- List configurable keys: AudioPilot.Cli.exe config list
- List current output devices: AudioPilot.Cli.exe devices list output --json
- Stream live changes with the desktop app open: AudioPilot.Cli.exe watch --json (Ctrl+C stops the stream). Add --redact to mask device names and routine IDs.
- The CLI uses English commands. Run AudioPilot.Cli.exe help watch for event filters.
- Settings / Maintenance / About AudioPilot shows version, build details, and quick links to the guide, website, repository, licenses, and README.txt.
- Settings / Maintenance / Diagnostics shows current-session health and recent operations, and can save a redacted support bundle (including redacted updater logs when available).
- Diagnostics > Activity > Live log shows new entries while the view is open. Leaving it clears the view and keeps log files intact.
- Create a redacted support bundle: AudioPilot.Cli.exe diagnostics export-bundle support-bundle.zip --json
- Export support bundles before restarting AudioPilot to include current-session history. Exports stay on your computer until you share them.
- Config and routine exports are backups containing original settings, even with --redact. Use a diagnostic bundle for support.
- Configured hotkeys and enabled overlays work before opening the main window. Turning off Enable overlays in Settings removes visual feedback without disabling hotkeys or routines.
- Run at Startup uses the Windows Run entry by default. Settings > Startup > Task Scheduler for startup optionally uses a per-user logon task with no configured delay or elevation. Windows still controls when startup completes.
- Available media details and controls depend on the Windows player or shared tab. Hide media details applies to overlays. Close Now playing before sharing your screen.
- Emoji use Windows Segoe UI Emoji. Available glyphs depend on the Windows font version; AudioPilot does not bundle a font.
- User guide: {{REPOSITORY_URL}}/blob/main/docs/USER_GUIDE.md
- Installed data: settings and settings backups use %AppData%/AudioPilot by default (or the command-line AUDIOPILOT_DATA_FOLDER passed to the MSI). Logs, log backups, DEVICES.txt, and window placement use %LocalAppData%/AudioPilot.
- Portable data: managed updater packages keep data under the extracted folder's data directory, outside versions. Flat portable or source builds use the app folder. Portable builds use an isolated path-scoped taskbar Jump List identity without registering Start Menu shortcuts or AppUserModelId registry keys. If the settings file cannot be written, this copy uses %LOCALAPPDATA%\AudioPilot.Portable\<folder-hash> instead. Open the active settings folder from Diagnostics. Export settings before moving the copy or changing its drive letter.
- Open the current settings or log folder from Diagnostics. Updater logs and recovery snapshots are separate; see the user guide before removing updater state.
- DEVICES.txt is an optional offline device list, off by default. Plaintext includes names, endpoint IDs and any stable IDs. Hashed keeps the names and replaces both kinds of ID with repeatable hashes. These hashes cannot select devices in CLI commands. Editing the file does not change settings.
- Help improve a translation: {{REPOSITORY_URL}}/blob/main/docs/TRANSLATIONS.md
- README.txt contains build and reference information only. It does not include user, device, application, or settings data.
