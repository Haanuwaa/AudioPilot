# User Guide

This guide is for people who want to use AudioPilot day to day.

Use this page for setup, routines, settings, troubleshooting, and recovery. Use [CLI.md](CLI.md) for command-line
automation.

## Contents

- [Start here](#start-here)
- [Download verification and Windows warnings](#download-verification-and-windows-warnings)
- [MSI installation and command-line options](#msi-installation-and-command-line-options)
- [Everyday tasks](#everyday-tasks)
- [Tabs, mixers, media, and notifications](#how-the-app-is-organized)
  - [Quick Mixer](#quick-mixer), [app groups](#saved-app-groups) and [Mix balance](#mix-balance)
  - [Check routing](#check-routing) and [trace Voicemeeter assignments](#voicemeeter-routing)
  - [Now playing](#now-playing), [preferred player](#preferred-player) and [browser tabs](BROWSER.md)
- [Routines](#routines)
  - [Trigger on audio activity and lower another app](AUDIO_ACTIVITY.md)
  - [Preview a routine](#check-a-routine-before-running-it) or [review recent activity](#recent-routine-activity)
- [Common settings](#common-settings)
  - [Import all or part of a backup](#export-and-import-settings) or [share a preset](PRESETS.md)
- [Update checks](#check-for-updates) and [installing an update](#install-an-update)
- [Hotkeys and actions](#hotkeys-and-actions)
  - [Gamepad shortcuts](#gamepad-shortcuts) and [MIDI controls](#midi-shortcuts-and-volume-controls)
- [Settings and data files](#settings-file)
- [Troubleshooting](#troubleshooting)
- [Understanding and repairing audio settings](#understanding-and-repairing-audio-settings)
- [Safe diagnostics for a bug report](#safe-diagnostics-for-a-bug-report)

## Start Here

AudioPilot requires Windows 10 version 2004 or later and a CPU supported by .NET 11. On x86/x64, this includes SSE4.2
and POPCNT; older CPUs such as Intel Core 2 are not supported. Framework-dependent ZIPs require the matching .NET 11
Desktop Runtime. Self-contained ZIPs and MSIs include their runtime.

Open AudioPilot and choose the controls you need. These features can be set up independently:

- [Adjust the app you're using](#adjust-the-app-youre-using) with volume and mute hotkeys.
- [Control a background player](#now-playing) from the tray or [give it volume shortcuts](#specific-app-shortcuts).
- [Set up push-to-talk or hold-to-mute](#set-up-push-to-talk-or-hold-to-mute) for microphone control.
- [Build a routine](#build-a-routine-for-a-game-or-app) to apply audio settings automatically.
- [Switch between speakers and a headset](#switch-between-speakers-and-a-headset) with an ordered device list.
- [Test speakers, headphones, or a microphone](#test-speakers-headphones-or-a-microphone) before using them.

Choose just one task to start, save any settings you change, and try it. Volume and microphone hotkeys do not require
device-switch lists.

## Download verification and Windows warnings

Download from the [official GitHub releases](https://github.com/Haanuwaa/AudioPilot/releases).
Stable builds require Microsoft Artifact Signing. Never install a release certificate into Trusted Root.

1. Compare the SHA-256 hash of the MSI or ZIP with the entry for that filename in the release's `SHA256SUMS.txt`.
   If the hashes differ, stop. For example, use this PowerShell command for the x64 installer.

   ```powershell
   Get-FileHash .\AudioPilot-1.0.0-x64.msi -Algorithm SHA256
   ```

2. In File Explorer, right-click the MSI and choose **Properties > Digital Signatures**. For a portable ZIP,
   extract the whole archive first, then check the executable you intend to run. Select the signature and open
   **Details**. Windows should report a valid signature.
   If the signature is missing, invalid or from an unexpected publisher, stop and verify the release source.
3. If Windows or your browser warns about the download, read the warning before proceeding.
   [SmartScreen](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation)
   checks reputation. Edge may say a newly signed file **isn't commonly downloaded**. This warning alone
   does not mean Windows found malware. Leave protections enabled and stop if you cannot verify the file
   or if Windows detects a threat.

If Windows reports **Access denied** on a managed PC, ask your administrator to check application-control events
or endpoint-security history. Local administrator privileges do not rule out a policy block.

## MSI Installation And Command-Line Options

The x86, x64, and ARM64 MSI packages install for the current Windows user and include the .NET runtime. Use the package
matching your Windows architecture; use a ZIP package for a portable installation. Run setup as the Windows
account that will use AudioPilot, not as SYSTEM or another administrator account.

The default install location is `%LOCALAPPDATA%\AudioPilot`. Settings, routines, and settings backups are stored
under `%APPDATA%\AudioPilot`. Logs, log backups, generated device references, window placement, and update-notification
history use `%LOCALAPPDATA%\AudioPilot`. Normal uninstall preserves this saved data.

Before upgrading or uninstalling, save your edits and choose **Exit** from the installed app’s tray menu.
If Windows reports that files are in use, close the listed apps and retry.

The MSI accepts standard [Windows Installer
options](https://learn.microsoft.com/en-us/windows-server/administration/windows-commands/msiexec)
and these AudioPilot properties. Property names are case-sensitive; use uppercase names and `0` or `1` for switches.

| Property | Purpose | Fresh-install default |
| --- | --- | --- |
| `INSTALLFOLDER="C:\path\AudioPilot"` | Choose a writable app folder for a new installation. | `%LOCALAPPDATA%\AudioPilot` |
| `AUDIOPILOT_DATA_FOLDER="C:\path\Data"` | Command-line-only override for the saved settings folder. | `%APPDATA%\AudioPilot` |
| `INSTALLDESKTOPSHORTCUT=0` or `1` | Create a desktop shortcut. | `1` |
| `INSTALLSTARTMENUSHORTCUT=0` or `1` | Create Start Menu shortcuts. | `1` |
| `ADD_CLI_TO_PATH=0` or `1` | Add the app folder to your user PATH. Open a new terminal afterward. | `0` |
| `AUDIOPILOT_CLEAN_UNINSTALL=1` | Also delete saved AudioPilot data during uninstall. | Off; data is preserved |

Upgrades retain the previous install location and installer preferences when options are omitted. These properties
are installation options, not AudioPilot configuration commands. Configure startup, hotkeys, and other app preferences
in Settings or through [the CLI](CLI.md). The maintenance wizard does not offer an editor for shortcut/PATH choices.

Examples below are for **Command Prompt**. Substitute the downloaded MSI filename if using another version or ARM64.

If setup reports error **25001** on a new installation, check whether Windows redirects `%APPDATA%` to a
network share or a linked folder. The wizard changes only the program location. For settings, specify a
separate, empty, writable local folder dedicated to AudioPilot. For example, if `%LOCALAPPDATA%` is local,
run the following command.

```bat
msiexec /i "AudioPilot-1.0.0-x64.msi" AUDIOPILOT_DATA_FOLDER="%LOCALAPPDATA%\AudioPilotData"
```

If the error appears during removal, keep your saved data and retry the uninstall.

Silent installation with CLI access and no desktop shortcut:

```bat
msiexec /i "AudioPilot-1.0.0-x64.msi" /qn /norestart ADD_CLI_TO_PATH=1 INSTALLDESKTOPSHORTCUT=0 /L*v "%TEMP%\AudioPilot-install.log"
```

Use `/passive` instead of `/qn` for a progress display without wizard prompts. `/norestart` prevents an automatic
restart; `/L*v` records a verbose log. Silent installation does not launch AudioPilot afterward. The log folder must
already exist.

Silent uninstall while keeping settings:

```bat
msiexec /x "AudioPilot-1.0.0-x64.msi" /qn /norestart /L*v "%TEMP%\AudioPilot-uninstall.log"
```

Use the MSI for the installed product, or its Windows Installer product code in place of the filename. Add
`AUDIOPILOT_CLEAN_UNINSTALL=1` only if you also want to permanently remove settings, routines, logs, backups, and device
reference files, together with saved window placement. The interactive uninstall offers the same choice.

For automation, wait for `msiexec` to finish and check its exit code: `0` means success, `3010` means success with a
restart required, `1602` means cancelled, `1618` means another installation is running, and `1603` means installation
failed; inspect the verbose log. In PowerShell, use `Start-Process -Wait -PassThru` to wait and read `ExitCode`.

## Everyday Tasks

### Adjust The App You're Using

1. Open **Settings > Global shortcuts** and expand **Foreground app**.
2. Assign **Volume Up**, **Volume Down**, or **Mute** hotkeys. Set a volume step from 0.1 to 100 percentage points,
   with at most one decimal place. The default is 5.
3. Use **Apply settings**, then return to your game, browser, or other app while it is producing sound.
4. Press the shortcut. It targets that app's playback sessions and leaves output volume and other apps unchanged.

Browser tabs and windows can share sessions, so this controls browser volume rather than one tab. With the desktop
in front, or no matching audio session, AudioPilot reports that there is no app audio to control. Read
[Foreground App Audio](#foreground-app-audio) for matching rules and limitations.

### Set Up Push-to-Talk Or Hold-to-Mute

1. Open **Settings > Global shortcuts > While holding a key**.
2. Assign a keyboard, mouse-button, controller button/chord, or MIDI controller trigger for the behavior you want.
3. For **Push-to-Talk**, also check **Enable push-to-talk**. For **Hold-to-Mute**, leave that option off unless you want
   both behaviors.
4. Use **Apply settings** and test the shortcut before using it in a call.

Push-to-talk mutes the Windows default microphones as soon as you apply it. Hold its shortcut to speak; release to mute
again. Hold-to-mute temporarily mutes while pressed, then restores the previous state when released. An already-muted
microphone stays muted.

Both bindings start unassigned, and push-to-talk mode starts off. Keep AudioPilot running while using these controls.
See [Push-to-Talk And Hold-to-Mute](#push-to-talk-and-hold-to-mute) for restoration, deafen, and device-change behavior.

### Switch Between Speakers And A Headset

Use this when you regularly move between two or more output devices during work, gaming, or calls.

1. On **Output**, add the output devices you actually use to **Output Switch Order**.
2. Remove devices you do not want to rotate through.
3. Drag devices into order, or use the **Move up** and **Move down** arrow buttons. Ctrl-click or Shift-click to select
   several devices and drag them together. Hold near the top or bottom of the list to scroll; press Escape to cancel.
4. Assign an output switch hotkey. If useful, also assign a previous-device shortcut in Settings.
5. Save settings, minimize to tray, and test the cycle order twice.

Use the same steps on **Input** to cycle input devices.

### Test Speakers, Headphones, Or A Microphone

Test a device without making it the Windows default:

1. Open **Output** or **Input** and select the device from the available-devices dropdown.
2. Choose **Add** to put it in the switch-order list, if it is not already there.
3. Right-click that device's row in the list. Choose **Test output** for a short left/right/stereo chime, or
   **Test microphone…** to see its live input level.
4. For microphone playback, use headphones before enabling **Hear myself** to avoid feedback. Choose the monitor output
   and listening volume in the test panel. Choose **Stop** when finished.

With the row focused, **Shift+F10** or the **Menu** key also opens its context menu. You do not need a switching hotkey
to test a device. Remove it from the list afterward if you do not want it in your switch order.

See [Output and Input tabs](#output-and-input-tabs) for test privacy, automatic stopping, and monitoring behavior.

### Monitor Microphone Input

Use this when you want to hear your microphone or another input source through speakers or headphones.

1. Make sure the correct microphone is active as the current default input.
2. In **Settings**, assign a shortcut under **Input monitoring** if you want fast on and off control.
3. If monitoring should always go to a specific output device, set **Listen through**.
4. Test listen on and off once before relying on it in a call or stream.

This changes the Windows listen state for the current default input device. It does not switch your default output or
input device by itself.

### Build A Routine For A Game Or App

Use this when you want AudioPilot to react automatically when a desktop app or packaged app launches, or when its window
gains focus.

1. Create a routine. Keep **System defaults** under **Change devices for** to change Windows defaults, or choose
   **An application** and select the target app to reroute only its audio.
2. Choose the output device, input device, or both.
3. Under **Automatic triggers**, choose **Add trigger**, then **Application**. Select when it should activate
   and choose the exact desktop `.exe` path or packaged app. Confirm with **Add trigger**.
4. If you want your previous audio restored when the app closes or loses focus, enable **Restore previous audio when
   this routine deactivates**.
5. Add the routine, then save your routines unless auto-save is enabled.

Application-trigger matching uses the saved target, not just the file name. If the routine does not trigger, verify the
exact app path or packaged-app identifier first.

## How The App Is Organized

### Startup And Tray

By default (**Settings > Startup > Start in system tray: Only at Windows startup**), AudioPilot starts hidden in the
system tray when launched at Windows logon (`-startup`) once a device cycle, enabled switch hotkey, or enabled routine
is configured, and opens the main window when you launch `AudioPilot.exe` directly. You can change **Start in system
tray** to **Always** (both Windows startup and direct launches start in the tray once settings exist) or **Never
(always show window)**. Unconfigured first-run setups always open the main window so you can finish setup.
Choose **Show AudioPilot** from the tray menu whenever you need the window; launching `AudioPilot.exe` again while it
is already running always shows the existing instance.

Under **Settings > Window & tray**, turn on **Show default input mute in the tray icon** if you
want a persistent mute indicator. A slash means the Windows default input is muted. A question
mark means the default roles differ or the state could not be verified. A call may use a different
input. The icon reads mute state only and does not listen to audio.

Hotkeys, automatic routines and enabled overlays work even if you never open the main window.
Use **Exit** in the tray menu to stop AudioPilot.

Under **Settings > Window & tray**, choose what the **Close** and **Minimize** buttons do.
Expand **Tray icon clicks** to set separate actions for left-click, double-click and middle-click.

- By default, left-click shows or hides AudioPilot. Double-click and middle-click do nothing.
- Assign a click to [Quick Mixer](#quick-mixer), [Device Picker](#device-picker) or [Now playing](#now-playing)
  for one-click access. Other choices include switching devices, toggling mute and **Deafen**.
- Assigning a double-click action briefly delays a single click so only the intended action runs.

Right-click the tray icon to open any of the three panels. **Windows audio settings** links to Sound settings,
the Windows Volume mixer, microphone permissions and Bluetooth settings. To change which monitor shows
overlays or turn device connection and disconnection overlays on or off, use **Settings > Overlay**.

Right-click an Output or Input switch-order device for
**Open Windows device settings**. Older Windows versions open the general Sound page instead.

After AudioPilot has run once, its taskbar Jump List offers **Open device picker**, **Open Quick Mixer**, and
**Open routines**. These tasks open the requested view in the existing instance or start AudioPilot when needed.
Each portable folder has its own Jump List, separate from any installed copy. AudioPilot does not register
a portable notification sender in the registry or create a Start Menu shortcut. Windows can remember tray
icons and share notification preferences across portable copies under the name **AudioPilot**.

While the main window is on the taskbar, hover over its icon for **Previous track**, **Play/pause**, and **Next track**
thumbnail buttons. They use the same media controls and overlay feedback as the hotkeys, even without assigned
shortcuts. Hiding AudioPilot to the tray removes its taskbar thumbnail and buttons.

The four tabs stay visible while their content scrolls. Device lists and mixer names use the extra space when you
resize the window. Volume and mute controls change audio immediately; configuration changes are saved separately.

### Dialogs And Confirmations

AudioPilot confirmations and error messages follow the active light, dark,
system, or high-contrast theme. Use `Enter` for the emphasized default action,
`Esc` for the safest cancel or decline action, and `Alt+F4` to close with that
same safe result. Underlined access-key letters can be used with `Alt`.

Error and diagnostic dialogs include **Copy**. It copies only the message shown
in the dialog; AudioPilot does not automatically copy or log that text. During a
very early startup or shutdown failure, Windows may show a native fallback
dialog so the error is still visible even when the themed UI cannot load.

Enable or disable **Play app sounds** under **Settings > App behavior** to
control sounds for dialogs, tray notifications, and routines with sound enabled.
Turning it off keeps tray notifications visible but silent. AudioPilot plays one
Windows system sound when a themed dialog first appears; updates to an already
open dialog do not replay it. Dialog and tray sounds follow Windows sound and notification
settings.
Emergency native fallback dialogs are controlled by Windows and may still make
a sound when the AudioPilot setting is disabled.

If microphone hold controls cannot verify mute and overlays are off,
AudioPilot shows a tray warning.

Successful manual saves and Settings applies briefly show a green check beside the affected tabs, including with
auto-save on.
Diagnostics shows when the settings file was last written. Warnings and errors still use dialogs.
Tab to a control to see its explanation, where available. Press a key or move focus to dismiss it.
Screen readers can announce the control's name, shortcut and additional help separately.
If Narrator stays silent when you change a device in a closed dropdown, press **Alt+Down** to open the list.
Use the arrow keys to hear the choices, then press **Enter** to confirm.
When you search, filter or sort the full device or routine list, you may hear two positions.
For example, “3. Movie night, 1 of 1” means the third saved routine is the only visible result.

Background save, recovery, and unavailable-shortcut warnings notify once while the problem remains unresolved.
Successful recovery allows a notification for a new failure. Working shortcut fallbacks do not notify.
Click a tray notification to open AudioPilot. Reminders and automatic routine failures open Routines.
Save and shortcut warnings open Settings. Update offers open the Updates section of Settings.
Other notifications open the current tab.

### Output And Input Tabs

These tabs control the ordered cycle lists used by output and input switching.

Choose **Search and filter** beside the switch order heading, press `Ctrl+L` or choose **Open full list…** from the
context menu.
Double-clicking a device opens the full list with that device selected. The full list lets you search devices, check
connectivity and Windows default roles, or choose **Add devices…** (**Add…** in a narrow window) to browse available
devices. Select one or more and choose **Add selected**. The full list marks duplicate entries that resolve to the
same connected device. To drag rows or use **Move**, clear search and return to the full configured order. Changes
follow the same save and auto-save rules as the compact list.

Select a connected device for **Test…** or **Set as default**. Testing opens the controls in the main window.
Setting the default uses your configured Windows roles. These actions are unavailable for unknown or duplicate entries.
Use **More device actions** (•••) beside the device name to open Windows device settings or adjust **Volume & balance**
for an output in the switch order.

At either end of a compact list, the mouse wheel continues scrolling the page.

![Full output switch-order window with search, sorting, Windows default roles, and selected-device details](images/device_manager.png)

- Top-to-bottom order is the switch order.
- Save these lists to use them in the quick device picker. Cycling hotkeys are optional, and the picker can use a
  list with just one device.
- **Enabled** immediately enables or disables the saved next and previous device shortcuts for that tab. Save the choice
  to keep it after restarting, unless auto-save is on.
- Next device shortcuts move forward through the list.
- Previous device shortcuts move backward through the same list.
- If a configured device is disconnected, switching fails or skips safely and records diagnostics.
- If Windows returns only part of the device list, AudioPilot keeps saved switch-list entries tied to their
  exact device IDs. Refresh the list after reconnecting a device so AudioPilot can check for a unique match.

Right-click an individual row for actions that apply specifically to that device:

- **Test output** plays a short four-note chime directly through that endpoint: left, right, then both channels on
  stereo devices, or one channel on mono devices. It does not change the Windows default device, endpoint volume, or
  AudioPilot's Windows Volume Mixer level. If the tested device or AudioPilot itself is muted or set to 0% in the
  Windows Volume Mixer, AudioPilot reports that so you can unmute or raise it. If the device never reports that
  playback finished, the test times out after 10 seconds.
- **Test microphone** opens an inline level panel. Audio remains local, is never written to a recording file, and is
  retained only briefly in memory when live monitoring is enabled.
- **Set as default output/input** performs a persistent, role-aware switch using the same switching pipeline as the rest
  of AudioPilot.
- **Set volume & balance…** (output devices) lets you limit the maximum volume and adjust left/right balance.
  Enter a cap from 1% to 100% with up to one decimal place. Leave it blank or enter 100% to remove the limit.
  The cap only lowers volume above the limit. Balance reduces the opposite side and keeps center and subwoofer
  channels at the device volume on supported surround devices. Mono and unsupported layouts show a notice.
  The preview shows the two channel levels at the cap, or at 100% if you leave it blank. With a 60% cap and
  the balance 25% left, the preview shows 60% on the left and 45% on the right. These are hypothetical levels.
  Moving the sliders plays no sound and leaves device levels unchanged. Saving never raises the device volume.
  Double-click the balance slider to center it, or use **Reset** to clear both settings. Changes take effect
  when you choose **Save**. AudioPilot applies them to connected devices and uses them during device switches,
  volume shortcuts, mixer adjustments, routines, hotplug reconnects and CLI volume commands.

Microphone monitoring starts off the first time. Use headphones before enabling **Hear myself**, because speakers can
create loud feedback. For later tests in the same AudioPilot session, the app remembers the last Hear myself
choice, monitor output, and monitor volume without writing those test preferences to settings. If the selected monitor
output is unavailable, the test shows the meter and waits for you to choose an output and enable **Hear myself**.
If switching monitor outputs fails, AudioPilot stops playback through the old output and keeps the meter running.
The monitor volume starts at 50% and scales audio locally without changing AudioPilot's Windows Volume Mixer slider.
If an explicit monitor output or AudioPilot's Windows Volume Mixer session is muted or at 0%, AudioPilot reports it
while keeping the microphone level meter active. Bluetooth microphones and headsets
can add noticeable latency or cause Windows to select a headset profile. Stop the test with **Stop** or `Esc`; it also stops
automatically when AudioPilot is hidden, the tab changes, Windows suspends or locks, or a device used by the test
disconnects. Use the existing **Remove** button or `Ctrl+W` to remove one or more selected rows from the switch order.

For **Set as default output/input**, Windows roles determine whether a change is needed: a device can already serve one
role while another role still points elsewhere.

The microphone test is separate from AudioPilot's persistent Windows **Listen to this device** setting. Testing never
changes that Windows property; the Listen controls described below do.

### Settings Tab

The Settings tab controls the rest of the daily workflow, including:

- reverse switch hotkeys,
- media, mute, deafen, and window show/hide hotkeys,
- listen monitoring,
- foreground-app volume and microphone hold controls,
- MIDI controllers (continuous faders/knobs, Learn capture, and port filters),
- default schedule time zone for new routines,
- output and input role targeting,
- overlay behavior,
- startup behavior,
- logging and privacy,
- Bluetooth reconnect preflight,
- preserve-audio-levels behavior,
- tray restore behavior.

![Settings showing language and theme selectors, app behavior, and window and tray controls](images/settings.png)

Use **Apply settings** to persist staged Settings-tab changes. Import, Export, and Apply stay visible at the bottom
while you scroll. Shortcut groups can be expanded independently; Settings search opens matching groups without
changing their values. **Settings > Maintenance** contains About AudioPilot, Diagnostics, Reset window, Reset app
audio, and Reset app settings.
**Run at startup** is under **Settings > Startup** and applies immediately. Output/Input keep Refresh, Save settings,
and **Switch to selected** with their device controls. Select one available device in the switch-order list to switch
to it immediately; this uses the same action as the device's right-click menu.
**Refresh** updates the device list and checks for changes to saved settings. Choose **Keep my edits** to preserve
unsaved changes if prompted. Automatic device updates and CLI refreshes never ask you to discard your edits.

Each tab remembers its scroll position for the current session. With auto-save off, a dot beside a tab marks unsaved
changes. Hover over that indicator for up to three changed items, an "and N more" count, and the relevant save action.
Reverting an edit removes it from that summary. Successful saves show a green check beside
the affected tabs for four seconds. With auto-save off, new edits replace the check with a dot.
Tabs expand only while an indicator is visible. While auto-save is active, automatic saves stay quiet.
Explicit Save or Apply actions still show a brief confirmation check. With auto-save enabled, Apply also confirms
other tabs after saving their pending changes.
Save settings confirms the device tabs whose edits it saved. With no device edits, it briefly confirms only the
current tab.

Output and Input initially show four complete device rows. Their viewports grow in whole rows when you make the window
taller; adding or removing devices keeps the viewport size stable. Scroll inside the list to reach additional devices.
AudioPilot remembers the window size and position across restarts and checks restored bounds against the current
screens.
This local window placement is stored separately from imported/exported audio settings.
Installed copies use `%LOCALAPPDATA%\AudioPilot\window-placement.json`. Managed portable packages use
`data/window-placement.json` beneath the extracted root. Flat portable or source builds keep it beside the executable.
The device picker and Quick Mixer keep their independent pin, Always on top and pinned-layout state in
`quick-panel-layouts.json` alongside that file. Quick Mixer also saves its sort order and up to 96 app pins there.
These preferences save independently of settings auto-save. Neither panel opens automatically at startup.
If the portable data folder is unwritable, layouts use the [copy-specific fallback folder](#settings-file).
**Reset window** in Settings restores the default size and centers the window on the current screen, then saves that
placement immediately. The tray menu offers the same recovery action and opens the window. Audio settings are unaffected.

The CLI can inspect or change placement without opening a window:

```powershell
AudioPilot.Cli.exe window status --json
AudioPilot.Cli.exe window set --x 100 --y 100 --width 600 --height 500
AudioPilot.Cli.exe window reset
```

Coordinates and dimensions are physical screen pixels, including the window frame. Size/position options can be omitted
to retain the other values. Changes restore a maximized window to normal and fit it within the target screen's work
area,
respecting minimum size and DPI scaling. Reset uses the visible window's screen, or the pointer's screen when hidden
or stopped.
With AudioPilot stopped, these commands read or update the saved placement for the next launch. They apply independently
of settings auto-save.

Tray icon clicks, global shortcuts and MIDI controls start collapsed. The headers count customized clicks,
assigned shortcuts, enabled and disabled MIDI mappings, and included and excluded port patterns.
You can keep several groups open. AudioPilot remembers your choices until you exit.
Adding or importing MIDI mappings opens the editor. Applying settings reveals invalid shortcut or mapping fields.

Use **Find a setting…** or `Ctrl+F` to find controls by their labels or explanations. Search reveals and outlines
matching
controls, including those in collapsed sections, without hiding other settings or changing values. Matches are centered
in the visible settings area where scrolling permits. Interacting elsewhere clears the outline; typing or navigating
matches restores it. In the search field,
`Enter` or `F3` advances to the next match; hold `Shift` to go backward. `Esc` clears the search and restores the
sections'
previous expansion state. `Ctrl+F` continues to record normally when a hotkey-capture field has focus.

If you enable **Auto-save**, use **Apply settings** once to activate it. After that, AudioPilot automatically saves
device, routine, and settings changes after a short debounce instead of requiring separate manual saves.

### Quick Mixer

![Quick Mixer with sample output and app levels, mute controls and active meters](images/quick_mixer.png)

Open **Quick Mixer** from the system tray menu, a configured tray click action, the Windows taskbar Jump List, or its
global shortcut.
You can assign its global shortcut under **Settings > Global shortcuts > App**. The shortcut toggles an unpinned
flyout. The Jump List opens or activates it without showing the main window.
Use **Output** or **Input** to adjust the current device and individual apps without opening the main window.
Select the device name to open the device picker on that tab. Hover for the Windows role.
To open Quick Mixer with one click, use **… > Tray icon clicks**, choose **Quick Mixer** for the
left click and apply your settings. The headphones button toggles **Deafen**, which mutes the Windows
default-role output and input devices. Apps routed to other devices may still play or record.

Choose **⋯ > Filter apps…** or press `Ctrl+F` and type part of an app name. `Enter` selects the next match and
`Down` moves into the list. Choose **×** or press `Esc` to close the filter and show all rows.
On **Output**, open **⋯ > Sort apps** to switch from **Name (A–Z)** to **Playing first**. The menu shows the current
sort beside **Sort apps**. Playing apps move up after the mixer detects their audio, with brief pauses counted as
part of playback. Ordering waits during edits, group selection, and while the pointer rests on an app row. Pinning or
unpinning is different: the app moves immediately and stays selected so you can see where it went. Hover an app
and click its pin, press P on a focused app row, or right-click it (Shift+F10) to **Pin app** or **Unpin app**.
Pins are shared across both tabs and remembered with your sort choice. Pinned apps stay above other apps whenever
they have an audio session. The device control stays at the top. **System Sounds** appears only on **Output** in Quick Mixer.
Expand an app's chevron, or press Enter on a focused app row, to choose its **Preferred output** or
**Preferred input**. **Windows default** clears the
preference for that direction. The details also show the device Windows reports an active session on, or indicate
when several devices are in use. Some apps need to restart their audio stream before it moves.
In **Output**, click app names (or choose **Select apps**, Ctrl-click, or press Ctrl+Space on a focused app row) to
group their volumes and mute controls. Clicking an app name opens selection checkboxes automatically, and unselecting
the last checked app exits selection mode. Grouped apps show an accent bar and tint, and the selected count with
**Clear** appears below the tabs. Use **Clear** or Escape to clear the group. Selection and expanded rows are
independent of the main window.

Activity meters read signal peaks without recording audio. Both tabs use the same decibel scale from -60 dB to 0 dB, so
everyday listening levels fill a meaningful part of the bar and the yellow and red zones mark the loudest peaks.
Output bars follow the signal, volume setting and mute of each session, showing the strongest stream for a grouped app.
The bars show relative software levels.
Some players apply internal gain after the Windows session meter. Spotify's own volume or mute can therefore leave
session activity visible even when it is inaudible.
A gray input meter can still show a signal while muted. This does not mean apps receive audio.
The bar rises instantly and falls smoothly, and the thin peak marker holds for about a third of a second.
A dimmed bar means the signal could not be read reliably; hover it to see why. Some exclusive-mode streams can show
this state.
Apps using the same input can share its volume and mute settings.

Use Up and Down to move between rows, including when a slider has focus. On a focused row, Left and Right change
volume by one percentage point (hold Shift for five). Space or M toggles mute. Tab reaches the slider and buttons.
Ctrl+Tab switches between Output and Input. Device and session changes refresh automatically. Press F5 to refresh now.

Esc dismisses keyboard help, closes an open device list or filter, clears an app selection, then closes Quick Mixer,
one step per press. The flyout also closes when focus moves to another window. Use the pin button or Ctrl+P to keep
it open while switching apps.
Pinning is remembered separately for the picker and mixer. Drag either title to move it; pinned panels can also be
resized. Their shortcuts bring pinned windows forward, restoring them if minimized; Esc and Close still dismiss them.
The **…** window menu offers **Open AudioPilot** (opens the main window and dismisses an unpinned flyout), Move,
Resize, and a separate **Always on top** option (Ctrl+T while pinned). Pinned panels use normal window ordering by
default and have their own taskbar entry. Unpinned panels return to the compact flyout placement on the active display.
Saved pinned bounds are refitted for monitor and DPI changes.
Choose **Reset window layout** in that menu to restore the panel's default size and position on its current display.
It preserves Keep open and Always on top, and leaves the other panel's saved layout unchanged.
In Quick Mixer, **Reset preferences…** restores **Name (A–Z)**, clears app pins, and turns off
**Keep open** and **Always on top**. The next time you pin the mixer, your saved window size and position apply again.
Quick Mixer stops sampling peaks while hidden, minimized or closed. An enabled
[playback level trigger](AUDIO_ACTIVITY.md#trigger-on-playback-level) can still monitor matching streams.

### Save mix as routine

In **Quick Mixer**, select **Output** and open **… > Save mix as routine…**.
Choose the volume, mute and output fields to keep for up to 16 apps. If more than 16 apps are available, select the
ones you want. **Mixed** means that sessions of one app disagree on that field. AudioPilot leaves it unchanged
instead of applying the loudest session's volume to every session.

![Mix review with volume, mute and an optional output for the music player](images/mix_capture.png)

Expand **Device settings** to include available defaults, communications devices, levels or mute states.
These choices start unchecked. Review microphone settings carefully before saving.
An app's output checkbox also starts unchecked and appears only for a verified, explicit Windows preference.
You can select it by itself. Inherited preferences, different choices across Windows roles or matching processes,
and unavailable devices are skipped. An active stream on a device does not by itself save a route.

Choose **Review routine** to open a new manual routine. You can name it, add a shortcut, change the actions or cancel.
Capturing the mix does not change Windows audio. Saving a routine with absolute levels sets those levels
on matching playback sessions when you run it.

### Mixer View

Open the **Output mixer** to adjust playback by app. Open the **Input mixer** to see which apps use each
input and change their preferred inputs.

![Output mixer showing active output and input devices with individual app volumes](images/volume_mixer.png)

Right-click a mixer row in the main window or Quick Mixer and choose **Explain audio state**.
For an application, this filters the view to matching active routines. **Recent changes** or `Ctrl+Z`
opens a review before Undo. For all recent changes, open **Diagnostics > Overview**.

When active audio uses a different device from the one shown in the mixer, the app name includes the
device or a multiple-devices label. This can be intentional. Expand the row for details.

Right-click an app and choose **Create routine**. These options open editable drafts.

- **Route this app…** targets the app without changing Windows defaults. Choose an output or input.
- **Lower during calls…** starts with a 50% reduction and restoration. Choose the calling app whose
  input activity should trigger it. An open input stream can be silent. Speech analysis stays off.
- **Set volume when playback starts…** uses the displayed level as a starting point. Review it before
  saving, especially when the row represents several sessions. This can run again when playback resumes.

Input rows offer routing only. On output rows, **App shortcuts…** opens the same application
entry as **Settings > Global shortcuts > Specific apps**.

- The mixer shows one row per process with active or idle audio sessions.
- Both main mixer tabs keep the output and input controls together. **System Sounds**, when available,
  controls Windows sounds on the displayed default output. Quick Mixer keeps each tab focused on its own devices.
- Output and input volume controls show the device they affect. Hover the device name for its Windows default role.
- Long mixers scroll within the available window space. The wheel reaches the mixer before scrolling its rows,
  and returns to the page when you scroll above its first row. Output and Input remember their positions separately.
- Supplied app names keep their spelling and capitalization. Executable-name fallbacks remove `.exe`, explicit
  architecture suffixes, and compound build suffixes such as `-Win64-Shipping`; product numbers and edition labels stay.
- Each playback slider controls the process’s sessions across output devices.
  Expired sessions are ignored. The row displays active sessions when present, otherwise idle sessions: it shows their
  highest volume and is marked muted when all of those sessions are muted. Idle sessions left on other devices do not
  hide the mute indicator for active playback.
- It works well after a device switch when you want to rebalance a game, browser, music app, or voice app.
- The percentage remains visible beside each slider. Click its speaker icon (microphone in the Input mixer), right-click
  its knob, or focus the slider and press Space to toggle mute. The icon changes when muted, and the knob turns red.
  Screen readers also receive the mute state.
- A two-person icon beside an app in the Input mixer means Windows reports another active process on the same input.
  Hover over it for details. Changing volume or mute may affect other apps sharing the input.
  Some sessions may be hidden, so the absence of the icon does not guarantee exclusive use.
  Raising an input slider from zero leaves a muted input muted. Use the mute button to unmute explicitly.
- You can adjust an app’s input volume when Windows reports one active input for it. With no active input or multiple
  inputs, expand the app to check its devices or change its preferred input. An idle session on another device
  is never a target for the edit. AudioPilot does not reapply input volumes when new sessions appear.
- Input meters show the peaks Windows reports. Activity can remain visible while muted and does not confirm
  that an app receives audio. Some exclusive-mode streams may be missing or unavailable.
- Playback restoration respects newer volume changes observed through AudioPilot or Windows. Device-switch snapshots
  apply to sessions on the selected output; ambiguous application matches are skipped.
  Pending switch restoration keeps output session discovery active for up to 25 seconds, including while the main
  window is hidden. A newer switch replaces that pending restoration, even when level preservation is turned off.
- **Refresh** re-reads mixer names, including changing browser window titles, without replacing the existing sliders. A
  window title labels the process; it does not identify the tab receiving media hotkeys. Windows may show several
  sessions for one process as separate sliders, while AudioPilot groups them into one process control.
- Tab to a session's slider and use any arrow key for 0.1-point volume adjustments. Hold an arrow to accelerate
  smoothly; release it or move focus away to stop. Each new press starts with fine control again.
- Use Page Up/Down for 5-point changes, Home/End for minimum/maximum volume, and Space to mute or unmute once per press.

Expand an app’s chevron to choose its **Preferred output** in the Output mixer or its **Preferred input** in
the Input mixer.
The details also show where Windows reports active audio sessions. **Windows default** clears the application's
preference. Choices come from the active devices for that direction, regardless of switch order. Some apps need to
restart audio before their streams move. The mixer distinguishes mixed preferences, unavailable devices, and incomplete
discovery.

#### Check routing

If a call stays on the wrong device, expand the app in either mixer and select **Check routing**.
This opens the routing tab in **Explain audio state**. Check **Output** and **Input** separately.

1. Start the app's speaker or microphone test and press **F5**. Compare **Active on** with the
   **Communications** default. Choose **Multimedia** or **Console** to check another Windows role.
2. Look for a saved app preference or a disconnected device. Multiple active devices can be intentional.
   A call and an alert can use different outputs, and a running stream can be silent.
3. Check the device picker in the calling app. In a browser, check the meeting's audio menu first.
   A Windows preference can affect other tabs sharing a browser process.
4. To change a Windows preference from this tab, choose a device, review the scope, then select **Apply**.
   **Select call device** selects the current communications device as a fixed choice. It will not follow
   later changes to the communications default. **Windows default** clears the preference for all three
   roles in that direction. Neither action edits the calling app's settings.
5. Refresh while the app is playing or recording to check where the stream is active. A saved preference
   can take effect when the app next starts audio. If the route changed during review, check again before applying.

![Checking two Discord playback sessions against the Windows communications device](images/check_routing.png)

**To see which apps use a device**, right-click the output or input device in either mixer and
choose **Check routing**. From Diagnostics, open **Explain audio state**, select **Check routing**,
then choose **By device**.
Switch between **Output** and **Input** to see the Windows defaults for each role and the apps with
active sessions. **Show idle sessions** reveals inactive sessions from the same snapshot. Press **F5**
to read a fresh snapshot. If some details are unavailable, an empty list cannot rule out other apps.

Select an app to check its current route, then expand **Session details** to see each session and
its device. Playback percentages and mute states are settings. Even an active session can be silent.
**Mixed** means the sessions have different volume or mute settings. A shared input warning
appears when multiple processes have active sessions on that input. AudioPilot does not read input
levels here. Selecting an app only opens the review. **Apply** changes the app preference for that
direction across all three roles, with no individual session or group changes.

The comparison reads session metadata on demand. It does not record audio or identify individual calls.
If Windows cannot verify the preferences, the check stays read-only. The original mixer dropdown still
applies changes immediately.

#### Voicemeeter routing

On a PC with Voicemeeter installed, start the mixer you use,
open **Check routing** and expand **Voicemeeter routing**. Press **F5** after changing the mix.
Collapsing the section clears its results. AudioPilot never starts Voicemeeter or changes its controls.

Voicemeeter can report assignments before its audio engine starts. If **A1 reports 0 Hz**, wait a few
seconds, check the mixer for a startup prompt (such as Potato's evaluation dialog), then press **F5**.
The rate alone can't confirm whether a signal is reaching its destination.

- **By app** follows the app's active Windows endpoints. A saved preference alone does not show a live route.
- **By device → Output** shows where a playback strip sends audio. If two apps share a strip, a change to
  that strip can affect both. Use the Windows mixer for an individual app's level.
- **By device → Input** shows the strips assigned to a recording bus such as B1. Hardware strips can be
  assigned even when no source is connected. Check mute, solo and custom channel patches in Voicemeeter.

Windows can list more endpoints than the running edition supports. For example, if Windows shows playback
on VAIO3 while Banana is running, check whether you intended to use Voicemeeter Input or AUX Input.
After installing or reinstalling Voicemeeter, check the Windows output, input and communications
defaults. Setup can change them even if you haven't opened the mixer.
AudioPilot leaves ambiguous mappings and optional driver extensions unconfirmed. Assignments alone cannot
tell you what a caller hears or a stream records. A disabled send may deliberately prevent an echo.

Inspection uses the locally installed, verified x86 or x64 Remote library. It reads mixer settings and
Windows session metadata on demand, without audio samples or custom strip labels. If inspection is
unavailable, Windows routing still works. For automation, see [CLI routing](CLI.md#app).

#### Changing an app's route

A manual change accepted by Windows takes precedence over an active routine's routing for that direction until the
next routine activation. The mixer rechecks device choices when a routing target disappears, when devices or AudioPilot's
routing change, and when you return to the window. **Refresh** rereads open details, and **Retry** is available when
the read is incomplete or fails.

The CLI supports the same preferences with `app route get|set|clear output|input`, targeting one `--pid` or an
unambiguous `--process` name. Add `--explain` to `get` for the same role comparison and session details.
Use `app route list output` or `app route list input` to group apps by device. Add `--include-idle`
for idle sessions and `--redact` to hide app and device identities.
Use `set` with `--device` or `--device-id`; `clear` restores **Windows default**.
These commands also work when the main app is closed. See [application audio commands](CLI.md#app) for examples
and confirmation details. Temporary playback selections stay local to each mixer.
Use `app list --input --json` to find processes using inputs without reading or changing their volume.

#### Temporary playback groups

To adjust playback apps together, click their names (which opens selection checkboxes automatically), **Ctrl-click**
them, or use **Select apps** in the Applications header, then move a selected slider. Clicking the last selected app
again unselects it and exits selection mode; each app's chevron opens device routing. Their volume differences are
preserved, with each slider limited to 0-100%. **Clear** or Escape ends selection; moving an unselected slider adjusts
it alone. Device sliders and input sessions are excluded from grouping.

If you selected the apps manually, clicking a mute button gives all selected apps that button's new state.
You can also right-click the slider knob or press Space on the slider. A [recalled group](#saved-app-groups)
with mixed mute states always mutes the whole group first.

**Done** hides the checkboxes while retaining the selection. Switching tabs or hiding the main mixer clears it.

### Saved app groups

In the main **Output** mixer, choose **App groups**. In Quick Mixer, choose **… > App groups** or
click **App groups** below the tabs after selecting apps. Start with a temporary selection or choose
**New group**, enter a unique name, check 2 to 64 playback apps, then click **Save group**.
Switching between groups or choosing **New group** keeps your edits while this window is open.
Save each group separately before closing. AudioPilot saves full executable paths or packaged app IDs
in your settings. An app with the same filename in another folder won't match. Only playback apps
whose identity can be verified appear.

![Game night group with two of its three apps available and Studio Chat still selected](images/app_groups.png)

Pick a saved group and click **Select group** to select its available members in this mixer.
This leaves volume and mute unchanged. Apps that start later stay unselected until you select
the group again. Drag a selected slider to move the others by the same amount, within 0–100%.
If some selected members are muted, the first mute click mutes them all. The next click unmutes them.
**Clear** ends the temporary selection without deleting the group.

To edit a group, select it, change its name or checkboxes, then click **Save group**.
Unavailable apps stay checked until you remove them. **Delete** asks for a second click and
removes the group along with its shortcuts. Both mixers share these saved definitions.
If the group is part of **Mix balance**, change or clear the pair first. MIDI mappings and Stream Deck
keys that use the deleted group's ID need a new selection, even if you reuse the name.

Choose **Shortcut settings** in the group editor or open **Settings > Global shortcuts > Specific apps**.
Set any combination of volume up, volume down and mute. Clear the shortcuts there to keep the group.
Shortcuts use the foreground volume step and look up current playback sessions on every press,
even when both mixers are closed. The overlay shows how many members were available. A missing
member never redirects the shortcut to the foreground app, main output or main input.

### Mix balance

Select two playback apps in the main mixer and choose **Mix balance**, or select them in Quick Mixer
and use **… > Mix balance**. If both apps can be identified and you have no saved pair, they appear
as a draft. Choose **Save** to enable the slider. An existing pair takes priority.

You can also open **Quick Mixer > … > Mix balance** without a selection. For example, put a saved Games group on the left
and your chat app on the right. Pick two separate apps or groups and click **Save**. If an app
is missing, play audio in it and reopen Mix balance. Groups must have no members in common.

- Start playback on both sides. Slide right to hear chat more clearly. At 30% right, Games plays
  at 70% of each session's starting volume. Chat stays at its original level. Mute never changes.
- **Center** restores the starting levels wherever AudioPilot still controls them. Closing the
  panel keeps the balance active. **Clear** removes the saved pair and its shortcuts.
- Expand **Global shortcuts and controllers** to bind either direction or Center, then save.
  Each step moves five points. If a shortcut warning appears after saving, expand the section
  to see which binding needs attention. The slider remains available.
  You can also use a [MIDI control](CONTROLLERS.md) or the
  [Stream Deck plugin](../integrations/stream-deck/README.md#try-six-keys-on-stream-deck-mobile).

![Mix balance favoring Games by 30%, leaving Discord at 70% of its starting level](images/mix_balance.png)

Only sessions active when you start balancing participate. To include a new playback session,
click **Center** and move the slider again. Reopen the panel after editing the groups.
If a session disappears, a level changes elsewhere or a routine takes control, AudioPilot
stops the balance and tries to restore unaffected sessions.

Windows can remember a reduced volume when a player restarts. For up to five seconds after
detecting a missing session, AudioPilot checks for a single matching restart on the same output.
It restores the original level only if the original process exited, the app and Windows session
identifiers match, and the volume and mute state are unchanged. The balance stays off.
AudioPilot cannot distinguish a manual change to the exact same value. A later restart may
still need a manual volume adjustment.

AudioPilot saves one pair and its shortcuts, not the slider position. A normal exit attempts to
restore the levels. A crash or a disconnected device can prevent restoration. Check the Windows
mixer if an app remains quieter than expected.

### Overlay Feedback

AudioPilot can show overlays for switching, volume changes, media actions, and similar quick controls.
Icons identify the action or device alongside its text; mute states also retain their written labels and colors.
Audio status uses speaker and microphone icons to distinguish its sections. Media feedback uses a neutral information
icon when the player has not confirmed the requested state, rather than implying that playback changed.

- Use overlays when you want instant confirmation without restoring the main window.
- Overlays default to 3 seconds. Change **Overlay Duration (s)** in Settings to use 0.5 to 10 seconds.
  Repeated actions restart the countdown. Existing saved durations are preserved.
- Disable **Enable overlays** in Settings and apply the change if you prefer a quieter tray-first workflow. This closes
  existing overlays and suppresses further visual feedback; hotkeys and routines keep working.

If a manual switch excludes the communications role, the overlay explains that the communications default
was left alone. This applies to both outputs and inputs.

Turn on **Settings → Overlay → Check app routing after switching** to see a hint when an app still uses the
previous input or output. This option is off by default. Set the overlay duration to at least 1.5 seconds.

After a manual switch of all three roles, AudioPilot checks once for active streams on the previous device.
The check runs after a short delay and requires Console and Multimedia to have shared a previous default.
It reads Windows session state without opening the microphone, sampling audio or showing app names.
Known Windows app overrides and ambiguous results are skipped.

A stream can be active in silence or while the microphone is muted. An app can also deliberately choose
its own device. If an app keeps using the wrong device, open **Check routing** in the mixer
and check the app’s own audio settings. The hint never reroutes an app, changes mute or extends the timer.

### Media Controls

| What you want | What to use |
| --- | --- |
| See the current track briefly | **Show current track** displays a temporary overlay. |
| Pause, skip or seek without switching apps | Open [Now playing](#now-playing) or assign media shortcuts. |
| Keep controlling one app every time you start AudioPilot | Save a [preferred player](#preferred-player). |
| Control playback in the current tab | Open the [extension](BROWSER.md) from the browser toolbar. No desktop app is required. |
| Control a tab from another app | Enable [Browser connection](BROWSER.md) in the MSI installation and pin the tab with the extension. |
| Change the volume of a background app | Assign [specific app shortcuts](#specific-app-shortcuts). Selecting a player leaves volume shortcuts alone. |

Ordinary media controls use the session a player shares with Windows. A browser can play audio without
registering a session, especially in private browsing. A shared tab can report playback directly through
the extension. The available controls depend on the page.

**Show current track** displays **No media session detected** if AudioPilot cannot obtain a session
or **Track information unavailable** if the session lacks details. A player can still be audible in either
case. After a skip or a play/pause command, a missing session also leaves the outcome unconfirmed.
If the browser stops reporting a session, restart it and resume playback.

After a browser track change, AudioPilot briefly rechecks the title and cover together. The cover loads
in the background. A browser can still supply the previous image when the new track has none.
If a player stalls, AudioPilot limits outstanding play/pause and track changes to 16. It ignores additional
hotkey and taskbar presses until space is available.

### Now playing

Right-click the AudioPilot tray icon and choose **Now playing**, or use **… > Now playing** in Quick Mixer.
For faster access, assign a [tray click](#startup-and-tray) or a shortcut in **Settings > Global shortcuts > Media**.

![Now playing with a player selector, seek buttons and playback controls](images/now_playing.png)

| Control | What it changes |
| --- | --- |
| Player list | Select a Windows player or shared tab for this session. Media shortcuts and CLI commands sent to the running app follow that choice, even after you close the panel. |
| **Use playback settings** | Clear the session pin and return to your [saved preference](#preferred-player). **Automatic** lets Windows choose. |
| Pushpin or **Ctrl+P** | Keep the panel open when you switch windows. This lasts until you unpin or close the panel. It leaves player selection alone. |
| **Escape** | Dismiss the open player list or keyboard tip first. Press again to close the panel. |

The outer buttons [seek by the current step](#seek-forward-or-backward). The inner arrows go to the
previous or next track. The center button shows the action you can take. The progress bar shows the
position when the player reports a usable timeline. Unavailable controls are dimmed.

**Pinned player unavailable** means AudioPilot cannot reach the selected player right now. Resume playback
in the app or wait for it to reconnect. If you reloaded a pinned tab, pin the new page. To switch away,
choose another player or **Use playback settings**. AudioPilot never retries a failed command on another player.

**Sharing your screen?** Close the panel before sharing. **Hide media details** dismisses the current track
overlay and hides titles, artists, sites and cover art in future overlays. Now playing and other apps
still display their own details.

### Preferred player

Open **Settings > Global shortcuts > Media > Preferred player**. Start playback in the app and use
the refresh button beside the list if it isn't shown. A paused player can still be selected.
For example, choose Spotify to keep controlling music while watching a video in a browser.

Your saved choice applies to media shortcuts, seeking, **Show current track** and CLI media commands.
A [session pin](#now-playing) takes priority until you clear it or exit AudioPilot.
With the MSI and the [browser extension](BROWSER.md#choose-a-target), you can also save a website.
Exactly one shared tab must match its hostname.

To change players without opening Settings, assign **Cycle media player** just below **Preferred player**.
Each press selects the next available player for this session without starting playback or changing your saved
preference. [Shared browser tabs](BROWSER.md#choose-a-target) can appear individually. Use **Clear pin**
in the media target panel, **Use playback settings** in Now playing or `AudioPilot.Cli.exe media unpin`
to return to your saved preference.

To use the media keys on your keyboard, assign them to **Play/pause**, **Next track** and **Previous track**
in the same section. Unassigned keys still go through Windows. If you change the preference while a command
is queued, that command keeps the preference it had when you pressed the key.

- **Automatic** (default) follows Windows. Each browser decides which tab represents it. If Windows
  has no current player, AudioPilot can use a single session or the only playing session. If the choice
  is ambiguous, select a player before trying again.
- Choosing an app keeps controls on that app even if Windows switches players. If it has no media session,
  commands stop and the saved choice stays in the list. A browser profile or reinstall can change the app ID.
- **Let Windows choose if unavailable** allows automatic selection only when the chosen app has no session.
  Pausing, unsupported commands and missing seek data do not trigger a switch.

AudioPilot saves the Windows app ID with your shortcuts. Exported settings include this ID, which can contain
a local path. Selecting a player does not save track titles, artwork or browsing history.

With **Automatic**, Windows can change the current player between presses, even during a playlist change.
Use **Show current track** to check. If YouTube is current but doesn't expose **Next**, the shortcut
won't skip a song in Spotify. AudioPilot never sends a global key as a retry.

The list uses a familiar name when AudioPilot can identify the player. A short suffix such as
**Windows (…CDEF)** helps distinguish an unidentified player. If several sessions share a Windows app ID,
the player can appear in **Preferred player** but be missing from the session picker. Start just one
session or [pin a specific tab](BROWSER.md#choose-a-target).

Browsers choose which tab they expose to Windows media controls. Switching to a tab may leave another tab in
control, even a muted one. Try pausing and resuming the video you want to control. Picture-in-picture or fullscreen
playback can take priority. If a playlist shows **Next** or **Previous** but the hotkey has no effect, try the
player's own button once. The browser may start reporting those controls to Windows after the first track change.

For next/previous track actions, "loading" means metadata or confirmation is still pending. "Unchanged" means AudioPilot
did not observe a confirmed track change within its recovery window. When track details are missing after recovery, the
overlay reports **Track information unavailable** instead of claiming the track is unchanged.

### Seek forward or backward

Open **Settings → Global shortcuts → Seek**. Assign **Seek forward** and **Seek backward**.
Both shortcuts use the same **Seek step**, initially 10 seconds. Hold either shortcut to repeat it.
The Seek header shows how many shortcuts are assigned. Editing or clearing a binding keeps the section open.

Enter a duration from 0.1 seconds to 60 minutes, in tenths of a second. Plain numbers mean seconds. Use `0.1s`,
`100ms`, `1.5s`, or longer forms such as `1m30s` and `1:30`. Settings accepts a decimal comma or point.

Assign **Cycle seek step** to change the distance while listening. If you use the
[Stream Deck key](../integrations/stream-deck/README.md#change-the-seek-distance) or CLI instead,
choose **Steps** beside **Seek step** to open the same picker without assigning a shortcut.
Choose up to eight durations. Your saved **Seek step** stays checked even if it falls outside those eight.
Keep at least one other duration selected. To add a custom duration,
choose **+**, enter one value such as `2.5s`, then press Enter or choose **Add**. Press Escape to cancel.

Each press advances to the next longer duration, then wraps to the shortest. With the default choices and a
10-second step, the sequence is **30s → 1m → 5s → 10s**. If you set the saved step to 12 seconds, it
automatically appears between 10s and 30s.

Cycling shows the new step on the overlay when enabled. The Stream Deck key displays the current step
even when the overlay is off. Cycling never moves playback or repeats while held.
Both seek directions use the new step until you restart AudioPilot, change the saved step, list or cycle
shortcut, or run `AudioPilot.Cli.exe media seek reset`. Your saved **Seek step** stays the same.

For a one-time jump, use `AudioPilot.Cli.exe media seek backward 5s --require-running` or
`AudioPilot.Cli.exe media seek forward 30s --require-running`. These commands use the running app's
selected player and leave your saved step unchanged. See [CLI media controls](CLI.md#media).

After the player accepts a seek, the overlay shows the track and artist with the estimated starting position and
requested destination below them, such as `1:24 → 1:34` or `1:24.0 → 1:24.5 (+0.5s)`. Missing track metadata does not
prevent the times from being shown. **Waiting for player position** means the timeline has not caught up with previous
accepted seeks.

Seeking is limited to the player’s available range; some live streams and browser sessions do not support it. AudioPilot
shows **Seeking unavailable** when the player does not expose seeking support and **Player timeline unavailable** when
it exposes no usable position range. These hotkeys work across windows and displays; the browser does not need focus. A
browser can stop reporting its timeline after a seek even while playback continues. This can happen on YouTube
in Firefox-based browsers. Try pausing and resuming the video or reloading its tab to restore that data.
The timeline can disappear again after the next seek. AudioPilot waits for a usable timeline on the selected
player. It never sends arrow keys to the foreground app.

### Tray Notifications

Tray warnings report automatic-save failures and incomplete audio or hotkey recovery after sleep. Click a warning to
review the problem in AudioPilot. When several notifications arrive together, AudioPilot sends them to Windows
one at a time so each click opens the intended screen.
Repeated warnings are limited; normal playback, volume changes, and successful routines continue to use their existing
overlay feedback.

Scheduled routines can also show an optional reminder: enable **Notify me 1 minute before** in the routine editor's
Schedule section and save the routine. It is off by default.
AudioPilot must be running and awake; reminders missed during sleep or shutdown are not replayed. Routines due together
share a notification. Open it to review the schedule in Routines.

## Routines

Routines save audio actions as a named setup. Choose **what changes**, **when it runs**, and any optional
**conditions**.

**First routine?** Follow [Build a routine for a game or app](#build-a-routine-for-a-game-or-app), then return here for
specific options:

- **Actions:** [device targets](#output-input-and-communications-devices),
  [application routing](#app-only-routing-vs-default-switching), and [volume, mute, and monitoring](#routine-volume-mute-and-monitoring-actions).
- **Triggers:** [trigger types](#routine-trigger-modes) and [combining triggers](#multiple-automatic-triggers).
- **Conditions:** [requirements that must all pass](#routine-conditions).
- **Manual shortcuts:** [hotkeys and tray entries](#tray-behavior-for-routines), or
  [cycling routines with one hotkey](#shared-hotkey-routine-cycling).
- **Temporary setups:** [restore previous audio](#restore-on-deactivate).

For editor controls and list management, see [Edit and organize routines](#edit-and-organize-routines).

In this example, opening Steam Big Picture switches the output and input to a USB headset.
The **Only if** condition checks that the headset is available before switching. Closing Big Picture
restores the previous devices.

![Routine editor with headset targets, a Steam Big Picture trigger, and restore-on-exit enabled](images/routine_editor.png)

### Routine Trigger Modes

Automatic triggers, shortcuts, and tray entries are optional. A routine with none can still be saved and run with
**Run now** or `routine run` in the CLI. Conditions and action validation still apply.

The trigger picker groups **Applications and audio**, **Time and environment** and **System events**.
**Runs once** applies the actions for each matching event. **Stays active** tracks when the activity ends
and supports optional restoration. The label follows the selected mode, including schedule ranges.

For example, choose **Audio device change** to switch to a headset when you plug it in.
Choose **Audio device activity** to lower music while an app uses the headset microphone.

- `Application`: runs when AudioPilot detects a matching desktop app or packaged app launching, or when a matching
  application window gains focus if you choose the focus mode. A focus activation ends when focus moves to another
  app or its title stops matching; a launch activation ends when the process exits. Title matching also updates
  when the focused window changes its title, such as when switching browser tabs. A title change that leaves
  the same focus triggers matched in that window keeps the original delay. Rapid focus changes use the latest
  focused window. The focus monitor skips caption reads when no enabled focus trigger filters by title.
- `Application` → **During playback or speech** with **Running stream**, or **While application uses an input**,
  stays active while a matching playback or input stream is running. A silent stream can still count.
  AudioPilot checks Windows session state without recording sound. See [how to lower music during input activity](AUDIO_ACTIVITY.md).
- **OBS Studio** follows [streaming, recording or either](#connect-obs-studio) on this PC.
  For example, lower music while recording a tutorial and restore it after the recording stops.
- **While a website plays audio** uses the optional [browser connection](BROWSER.md#lower-music-when-a-website-makes-sound).
  It follows audible, unmuted tabs shared for the selected hostname. Focusing a page alone does not activate it.
- Choose **Audio level** under **Detection** to [ignore quiet playback](AUDIO_ACTIVITY.md#trigger-on-playback-level).
  Watch the live meter and timing preview while the app plays. **Release threshold** follows activation by
  3 dB unless you expand it and set a separate level. This uses peak readings without recording audio.
  For either audio level or speech, expand **Detection timing** to adjust the minimum signal duration,
  quiet time and cooldown. These fields and volume fades accept milliseconds or explicit units.
  For example, `1500`, `1500ms` and `1.5s` mean the same thing. The automatic trigger delay uses
  whole seconds, so `5`, `5s` and `5000ms` are equivalent there. You can enter `1m` for 60 seconds.
- Choose **Speech** under **Detection** to [lower music while someone speaks](AUDIO_ACTIVITY.md#lower-music-during-speech).
  The two speech templates are under **More templates**. Allow local analysis for this session to use them.
  You can limit detection to times when the selected app has an active input stream. With both sources
  selected, expand **Microphone detection settings** to tune your own voice separately.
  **Check mic settings** compares your usual background with a few spoken phrases.
  Apply a suggestion only if you want to change the microphone settings in this draft.
- `Application` → `When application exits`: runs once after the last matching instance closes. An app already absent
  when AudioPilot starts, or when you add the trigger, does not count as an exit. Existing launch-trigger restoration
  finishes before exit actions run. Pausing automatic routines discards pending exits; resuming establishes a fresh
  baseline without replaying exits that happened while paused. If process identity cannot be read reliably, AudioPilot
  retries briefly and skips an unverified exit.
- `Steam Big Picture`: stays active while Steam Big Picture is open.
- **Audio device change** runs once for a connection, a disconnection or either. Choose any audio device,
  any output, any input or a specific device. Enabling and disabling devices also count. Windows must report
  a change in audio device availability. Pairing a Bluetooth device alone may not be enough. A rapid unplug
  and reconnect between refreshes can go undetected by a filter. Opening AudioPilot or editing the trigger
  establishes its starting state without firing a connection event. Windows can temporarily remove devices
  during sleep. AudioPilot waits at least two seconds after wake to process pending device notifications.
  If a device watched by a connection filter is still missing, AudioPilot gives it until five seconds
  after wake to return. This can delay a real disconnection. A device that returns later may still
  count as a disconnection followed by a connection.
  **Any audio device** with **Connected or disconnected** can react to a notification
  even if the final device list is unchanged. For **Any output device**, **Any input device** or a
  one-way change on **Any audio device**, AudioPilot lets the device list settle before checking
  routines. This helps ignore brief USB connections as a speaker switches to Bluetooth. Longer
  changes can still count. To react only to your speaker's Bluetooth connection, select its Bluetooth
  entry instead of watching all outputs.
  A specific device also lets you choose when it becomes or stops being the default for regular audio
  or communications. Matching uses the saved device ID or stable ID. A name alone is insufficient.
  For example, lower the volume when speakers replace headphones as the default output. A routine cannot
  set the same default role it watches. AudioPilot ignores its own routine switches to avoid loops.
  Default triggers wait briefly for Windows to finish switching. After sleep, AudioPilot waits at
  least five seconds before comparing the current defaults with the ones from before sleep. This
  gives a reconnecting device time to reclaim its role. A fallback that remains can still trigger a routine.
  If Windows cannot identify a default, the trigger waits for a confirmed reading. To react to an unplug
  even when no replacement device is available, choose the disconnection event.
- `AudioPilot startup`: runs once after AudioPilot finishes starting.
- `Windows lock`: runs when you lock Windows (for example, `Win+L`). Useful for muting microphones or switching audio
  when stepping away.
- `Windows unlock`: runs when you unlock your Windows session, including after sleep.
- `Resume from sleep`: runs after sleep or hibernation once AudioPilot finishes audio recovery. It does not wake the computer.
- **Scheduled** runs at each selected start time or stays active for a [time range](#schedule-timing).
- **Audio device activity** stays active while a stream is running on a specific device, the current default
  or any device in the chosen direction. For example, lower music whenever any app uses your microphone.
  Silence still counts. AudioPilot ignores its own sessions and Windows system sounds.
  To ignore brief activity, set **Delay before running** on the routine. It applies to all its automatic triggers.
  For device streams and ordinary app playback or input activity, optionally keep the trigger active for
  1, 2, 5 or 10 seconds after a stream stops. By default it releases immediately. See
  [device activity and ducking](AUDIO_ACTIVITY.md#follow-a-device-across-apps) for examples and limitations.
- **Power source** runs once when Windows switches to battery, external power or either, as selected.
  Starting AudioPilot on battery establishes the initial state without firing the trigger.
- `Network`: runs when your PC connects to or disconnects from a network (supports Ethernet, WiFi, VPN). You can choose
  to trigger on connect, disconnect, or both.
  Both mode reacts when the named network is added or removed, even if another network remains connected. Disconnect
  can watch one named network too. Leave its network name blank to run only when all connected networks disappear.
  Names match exactly, including letter case; `Office` and `office` are different networks. The same rule applies to
  network requirements.

#### Connect OBS Studio

1. In OBS Studio, open **Tools → WebSocket Server Settings**. Enable the server and authentication.
   Use a strong server password. AudioPilot only connects to this PC. Keep the server private.
2. Open **OBS Studio connection** under **Settings → Routines** or directly below an OBS trigger
   or condition in the routine editor. The connection applies immediately, independently of saving
   the routine. Enter the port (normally 4455) and server password,
   then choose **Connect**. Leave saving unchecked for this session only.
3. Add an **OBS Studio** trigger to a routine and choose **Streaming**, **Recording** or
   **Streaming or recording**. Choose what to change, enable restoration if you want the old mix back,
   then save the routine and the routine list. Lowering an app temporarily requires restoration.

With **Streaming or recording**, starting a second output keeps the same adjustment. It ends when
both stop. A recording stays active while paused. A stream stays active while OBS reconnects.
Opening AudioPilot mid-session can activate a matching routine. An open OBS window, preview,
replay buffer or virtual camera alone does not count.

Run one OBS instance in the same Windows session. AudioPilot reads OBS WebSocket v5 status without
controlling OBS. If the connection drops, it retries and keeps existing adjustments until it can
confirm the new state. Closing OBS or choosing **Disconnect** ends the OBS trigger. When the password
changes, reconnect with the new password. Check the status in Settings before relying on a routine.

If you use **Kick** in OBS, AudioPilot stops trying to reconnect for the rest of this app session,
including after sleep. Choose **Retry** to reconnect. Removing the connection does not tell AudioPilot
whether you are still live, so existing adjustments stay in place until it can check again, the original
OBS process exits, or you choose **Disconnect**. Restarting OBS alone does not reconnect AudioPilot.
If you saved the password, choose **Disconnect and forget** to prevent
reconnection the next time AudioPilot starts.

The connection changes immediately, independently of **Apply settings**. If you opt in, Windows
Credential Manager stores the password for this AudioPilot profile on this PC. Settings exports,
imports, resets and shared presets do not transfer or remove it. Choose **Disconnect and forget**
before uninstalling or moving a portable copy to remove the saved credential.

#### Schedule Timing

Schedules use the time and time zone saved with the trigger, at minute precision. Choose the default for new
triggers and time-window conditions in **Settings > Routines > Schedule time zone** or with
`config set schedule-timezone`. **Windows default** uses the system time zone when you create the
trigger or condition. If Windows changes zones while AudioPilot is running, new entries use the new zone.
Saved schedules, existing conditions and entries you are already editing keep their original zones.
You can also choose a specific zone in the routine editor.
With the time zone field focused, start typing a city, Windows time zone name or UTC offset such as `UTC-04`.
Use the arrow keys and Enter to choose a result. Escape cancels without changing the zone.
Editing a scheduled routine preserves its saved zone. For example, a trigger saved in London keeps
London time after you travel to Tokyo. Change its zone explicitly to use Tokyo time. Hover the zone label for its
full Windows name and ID.

Select **Keep active until an end time** for a range. For example, set a lower volume from Monday at 22:00
until Tuesday at 07:00 by selecting Monday alone. Enable restoration to bring back the previous volume at 07:00.
A start time equal to the end time is invalid. If AudioPilot starts or resumes inside the range, it checks
eligibility then. A range that has already ended is skipped. Each boundary uses the first occurrence of a
repeated time and advances through a clock gap to the first valid minute. A range entirely inside a gap is skipped.

If a requirement blocks the 08:00–12:00 range, a second 09:00–10:00 range in the same routine checks again
at 09:00. Its end at 10:00 does not retry the earlier start. If the routine is already active, the two ranges
share one activation and restoration waits until noon or the last remaining trigger ends.

The routine details show the current range end or next scheduled start, its time zone and whether automation is paused
or the routine is disabled. The UTC offset reflects the date and time shown, including daylight saving.
The preview shares its calculation with `routine next`. Requirements still decide whether
actions run. If a schedule has no time zone, AudioPilot uses the local zone. An invalid or unavailable
time zone causes a validation error.

Set hours and minutes using the Windows taskbar's 12- or 24-hour format. Changing regional settings updates
the open editor and preserves the selected time. If a custom 12-hour clock omits AM and PM, schedule summaries
use 24-hour times so you can tell morning from evening.

If a timer runs late or Windows wakes from sleep, AudioPilot catches up once. When clocks move back, a repeated
time does not run the routine twice. When clocks move forward, a skipped time runs at the first valid local instant.

#### Lock, Unlock, And Resume Timing

Choose **Windows unlock** for actions that should wait until you return to your desktop. It works even if the
computer stayed awake. Choose **Resume from sleep** for actions that should run as soon as audio recovery finishes,
even if the screen is still locked. If you select both in one routine, the first matching event can run it
without waiting for the other. It runs only once in the same wake and unlock cycle.

**Windows lock** runs once when you lock the session. For example, you can mute a microphone on lock.
Unlocking does not undo that mute. All three triggers require AudioPilot to be running.
AudioPilot briefly waits for target devices to reappear, then uses its normal switching and reconnection path.

Another suspend, session lock or shutdown can cancel pending unlock and resume work. Unlocking or going
to sleep immediately after locking can cancel a pending lock action. AudioPilot checks that the routine
is still enabled and unchanged before execution.
These events do not hold a routine active or restore audio automatically.

### Multiple Automatic Triggers

Any matching trigger can activate a routine. Add up to 16 automatic triggers; they share the same actions and
[conditions](#routine-conditions). They do not all have to match.

Application launch, focus, playback, input activity, website audio, OBS Studio, device activity, scheduled ranges
and Steam Big Picture triggers stay active until their state ends.
If another trigger matches the same routine in the meantime, AudioPilot keeps the original activation without
repeating the actions. With restoration enabled, audio restores after the last active stateful trigger ends. For example,
a routine watching a game launch and Steam Big Picture remains active until both close.

Application exits, single-time schedules, power changes, network transitions, startup, lock, unlock, resume and
device availability and default role changes are one-time events.
They do not hold a routine active, and are skipped while that routine is already active. Two schedules at the same
instant run it once. A manual hotkey, tray command, or CLI run can still explicitly reapply the actions.

### Routine Conditions

Every selected condition must pass before actions run, including hotkey, tray, and CLI runs. A failed check skips the
routine without reconnecting devices, switching audio, or changing levels; the last-run status explains why.

Application fields in the editor show a resolved name for desktop paths and packaged app IDs, including the running-app
requirement. These labels identify the configured app; **Check routine** checks whether the requirement currently
passes.

Expand **Only when… (all must pass)** and enable just the requirements you need.

- Check an output and an input independently for availability, absence, current default or communications
  default status. Current default uses the first configured role for that direction. Matching uses the
  endpoint ID, then a unique stable ID. A name alone is insufficient.
- Require a selected device to be muted or unmuted, or check whichever output or input is currently
  the default. These checks only read the mute switch. Silence with the switch off still counts as unmuted.
- **Check OBS Studio state** requires a [connected OBS session](#connect-obs-studio). You can require
  streaming, recording, either, neither, no stream or no recording. An unknown state blocks the run,
  even for a negative requirement. Conditions are checked when the routine runs. To follow changes
  throughout a session, use the OBS trigger.
- **Check website audio** tests an exact hostname in [shared browser tabs](BROWSER.md). Both choices
  require a matching shared tab. With no shared evidence the routine skips, even for a quiet-site check.
- **Require audio device activity** checks for a running stream when the routine runs. Silent streams count
  as **In use**. For **Not in use** with any input or any output, every device in that direction must be idle.
  An unplugged or unreadable device cannot satisfy a specific device’s idle check. Choose **Unavailable**
  to check for disconnection. Use the **Audio device activity** trigger to react when a stream starts.
- Choose one app and check whether it is running, playing audio, using an input or in the foreground.
  You can also require the opposite. Foreground means the app that owns the focused window at check time.
  For **In foreground** or **Not in foreground**, optionally match the window title using **Contains**,
  **Exact**, **Wildcard** or **Regex**. Leave it blank to check the app alone. For example, match your
  meeting app and a title containing `Team Meeting` to exclude the app’s chat window.
  The negative option passes when a different app is in front or the selected app has a different title.
  A missing or unreadable title cannot prove a mismatch.

  To test this, press the routine shortcut with the target window in front. Clicking **Check routine**
  or **Run now** can put AudioPilot itself in front. A title condition checks once when the routine runs.
  To start a routine on focus changes, use the application focus trigger instead.
  A title filter reads the caption only after the selected application matches. Observed captions
  are not added to routine history. Your pattern is visible in routine details, copied summaries
  and full settings exports. Shared presets use a placeholder for the pattern.
- Require battery or external power, a network connection or disconnection, or a time window.
  For example, use a headset connection trigger with a battery requirement to run only when away from AC power.

Failed discovery stays **unknown** and skips the routine. It does not satisfy a negative requirement: an unreadable
application identity is not proof that the app stopped, and an unreadable network list is not proof of disconnection.

**Require day and time** adds a weekday and time window. Leave all weekdays unchecked for every day, or choose
**All day** to filter by weekday alone. Times include the start and exclude the end. An overnight window belongs
to its starting day: Monday 22:00–02:00 includes Tuesday before 02:00. Equal start and end times are rejected;
use **All day** instead. The saved time zone is shown in the editor. Daylight-saving changes follow its local clock,
so a repeated hour is eligible twice and a skipped hour has no matching instant.

Conditions are checked when actions run, not continuously. They do not independently trigger a routine or terminate
one that is already active. For overlapping activations, see [Multiple automatic
triggers](#multiple-automatic-triggers).
Changing a requirement in the editor follows the normal settings-edit lifetime rules.

If AudioPilot cannot read a routine's saved conditions, it blocks that routine, including **Run now**.
For example, **Unavailable** needs a device to check. An idle requirement needs an activity target,
and a quiet website requirement needs a hostname. You can still save changes to other routines.
The original conditions stay in the local settings file. You can correct the file with AudioPilot closed,
or choose **Edit** and confirm **Reset** to start a disabled draft with no conditions. Rebuild the
conditions before enabling the routine. Canceling the editor keeps the original conditions.

For example, combine a game-launch trigger with a headset-availability requirement to switch only when that headset
is ready. To support connecting the headset after launching the game, add an **Audio device change** trigger
for that headset and choose **Connected**. Require the game to be running so plugging in the headset on its own
does nothing. Use a second available device as a condition on a disconnect trigger when you want to switch only
if the replacement is ready. To keep a dock from taking over while your headset is connected, require that
headset to be **Unavailable**. AudioPilot skips the routine if it cannot reliably identify the device.

### Output, Input, and Communications Devices

With **System defaults** routing, the output and input devices set the normal Windows defaults (Console and
Multimedia roles). **Communications devices** independently selects the **Output device** and **Input device**
defaults for calls. Leave a target empty or choose **Leave unchanged** to preserve its roles. These routine targets
are explicit and do not inherit the global device-cycle role checkboxes.

For example, select speakers for normal output and a headset for communications output and input. This works
for apps that follow the Windows communications defaults. An app that selects its own device can stay on that device.
Communications targets are system-wide and cannot be combined with **An application** routing in the same routine.
The section opens automatically for saved communications targets. Saved unavailable targets remain selected.

When a stateful routine restores devices, each role is checked separately. A later routine assignment or an external
default-device change prevents restoration of that role, including changes away and back. A missing previous default
cannot be restored. Volume and mute actions use the regular output/input devices; there are no separate
communications-volume actions.

### App-Only Routing vs Default Switching

Under **Actions**, choose **System defaults** for system-wide switching or **An application** to route one app's output,
input, or both. Select the target with **Running apps**, **Browse**, **Store apps**, or an executable path/AUMID.
This works with every trigger, including schedules and manual-only routines. The action app can differ from the app
that activates an Application trigger.

With **An application**, the primary target must already be running. If it is closed, the entire routine skips.
To switch Windows defaults even when an app is closed, choose **System defaults** and add that app under
**Per-app audio rules**. Only its routing step is skipped.

AudioPilot never launches the app. With **An application**, it never switches system defaults as a fallback. You can configure
per-app playback volume and mute separately from output volume, input volume and input monitoring.

When an Application launch trigger routes that same app, each independently launched instance receives its routes.
Child processes stay with their existing process tree. Additional instances do not reapply device-wide volume or mute
actions. With restoration enabled, routes remain owned until the routine's last active stateful trigger ends.
If Windows can see a running process but cannot read its identity, AudioPilot keeps the current routing and waits for
verification before applying new routes.

Changing the automatic trigger leaves the action target unchanged. When the last trigger ends, AudioPilot
clears a temporary primary route only if it can verify that the app still uses the assigned device. A newer
temporary rule for the same app keeps its device until that rule ends.

As you edit an enabled routine, the editor names other enabled routines that could change the same devices,
volume levels, mute settings or input monitoring. It checks matching triggers and overlapping schedules.
It also checks for competition across different active triggers. Two schedules can be hours apart but still
conflict if one routine also activates whenever a microphone is in use.
For example, two routines that each reduce a player's current volume by 50% could leave it at 25% of its original level.
These potential overlaps do not add a save prompt. A warning cannot predict every combination of runtime events.

In the editor, choose **Show conflicting routine** to inspect a competing routine's triggers, actions and conditions
without leaving your draft. When several routines overlap, choose one from the menu. Close the read-only summary
to continue editing. After saving, choose **Show conflicting routine** in the details panel to select a competing routine.
If several routines compete, choose one from the menu.

### Routine Volume, Mute, And Monitoring Actions

In **Volume, mute & monitoring**, output and input each offer **Leave unchanged**, **Mute**, and **Unmute**, plus
optional **Input monitoring** (**Leave unchanged**, **Enable**, or **Disable** for Windows "Listen to this device" using
the configured monitor output). Per-app routines also expose **Set application volume** and **Application mute** for the
target app’s playback sessions. If the app has no playback session yet, the GUI waits until audio starts and
restores prior session values on stateful deactivation unless modified externally.

For output and app playback, **Set exactly** can raise or lower a level. **Lower to at most** changes only
louder levels when the action runs. A 25% target lowers 70% to 25% and leaves 12% alone. It does not
continuously enforce a cap, unmute audio or prevent later volume changes. Relative ducking reduces
each session by a percentage of its own level.

Open **Actions → Per-app audio rules** to mix several applications in one routine. This section works with
both routing scopes and opens automatically when you edit a routine with saved rules. Its counter includes the rule
you are editing. You can add up to 16 rules per routine (`AppAudioRules` in `settings.json`).

For example, leave the routing scope on **System defaults**, choose speakers as the output, then add a rule for
Discord with your headset as its output. The same rule can select a microphone. Leave either device unchanged
to keep the app's existing preference. You can browse to an executable or pick a packaged app while it is closed.

By default, device choices apply once when the routine runs. Closed apps are skipped without blocking other
actions. To include an app that opens later, add a trigger that keeps the routine active, select an output or
input under **Per-app audio rules** and check **Also apply these devices when the app opens during this routine**.
Choose **Add** or **Update** and save the routine.

While the routine is active, AudioPilot applies the selected devices when it detects the app opening or
restarting. If Windows needs an audio session before it can report the previous preference, AudioPilot waits
for a session notification and checks the same process again. It does not repeat a completed device change,
the Windows switch or the routine's other actions. Changing a route in the mixer stops automatic launch
routing for that app and direction for the rest of this activation. Test runs and manual runs (including CLI
commands) do not start watching for launches.

Detection can miss short-lived processes or apps Windows cannot identify. Audio may start before the route
takes effect. A missing or ambiguous device can leave one direction unchanged. A successful preference
change does not guarantee that an existing stream moves immediately.
Some apps select their own devices or reopen the stream later.

With restoration enabled, AudioPilot checks that the app still uses the assigned device before restoring its
previous preference. If the app restarts during the routine with launch routing enabled, AudioPilot can carry
the original preference across the restart when the executable path or packaged app ID matches exactly
and Windows kept the temporary route. If the app is closed when the routine ends, Windows can keep that
route. AudioPilot stops watching at that point. Reopen the app and reset its route in the mixer if needed.

If several active rules request the same direction when an app opens, only the most recently activated
one gets that launch. If a newer temporary rule takes over a route already applied by an older rule, the
older route can resume when the newer rule ends, provided the older rule is still active and the preference
has not been overridden. AudioPilot skips a route when Windows reports different preferences for different
audio roles, since it cannot restore them as one device.

A rule can also adjust a running app's playback sessions with a volume percentage and/or
mute action (for example, dropping Spotify to 20% and muting a browser when a game launches). Rules avoid being
overwritten by **Preserve audio levels** on the same switch; for active stateful routines, AudioPilot also watches for
new playback sessions so idle or newly launched target apps are adjusted as soon as they start playing (without
overriding manual user adjustments on already-handled sessions), and restores prior session volume and mute state on
stateful deactivation unless changed externally.

Use **Add** to include a new per-app rule or **Clear** to discard its draft. When editing an existing
rule, **Update** applies the edit and **Cancel** restores the original in its previous position.
Use **Remove** on the row to delete a rule.

System/device volume and mute actions affect the selected endpoint, or the current default if no endpoint is selected.
Volume targets accept 0 to 100 with at most one decimal place, such as `12.5` or `12,5`. You can create a mute-only or
monitoring-only routine without selecting a device or volume level.

Mute preserves the level. Volume targets preserve mute state, including at zero; select **Unmute** explicitly if a
routine should make a muted device audible. Levels apply before mute actions.

Input mute actions are skipped while push-to-talk or hold-to-mute controls the microphone. Unmute is blocked
while Deafen is active. If an output has a volume cap, AudioPilot checks the level before unmuting it,
including during restoration. If the level is unavailable or above the cap, the output stays muted.
Lower the volume to the cap or below before unmuting. Other routine actions can still complete.
Blocked actions are not queued for later.

For stateful automatic triggers, **Restore previous audio** also restores a mute action after the final active trigger
ends. A later mute change on that endpoint cancels mute restoration. Changing volume alone leaves it intact.
A newer routine activation or active microphone control can also prevent restoration.
See [manual activation behavior](#tray-behavior-for-routines) for hotkey, tray, and CLI runs.

If you explicitly mute a device or playback session that a routine has already muted, AudioPilot leaves it
muted when the routine ends. This applies to the device or session the command reached in the same AudioPilot
instance. Even if Windows reports a write error, the routine skips its pending unmute. Check the actual mute
state after an error, especially before using a microphone.

Explicit volume actions restore the level on the endpoint they changed, even if a different endpoint becomes the
Windows default. A later volume change, including changing away and back, prevents that restoration.

### Restore-On-Deactivate

Enable **Restore previous audio when this routine deactivates** for temporary setups, such as using a headset while
a game runs or lowering music while a microphone is in use. Application launch, focus, playback, input activity,
website audio, OBS Studio, device activity, scheduled ranges and Steam Big Picture support restoration. It waits for the
[last active trigger to end](#multiple-automatic-triggers).

Restoration covers affected default devices, endpoint levels, mute states, per-app audio adjustments, and input
monitoring state, respecting newer changes as described under [device targets](#output-input-and-communications-devices)
and [volume, mute, and monitoring actions](#routine-volume-mute-and-monitoring-actions).

With **An application**, AudioPilot clears the primary app’s temporary routes so it follows the current system
defaults. With **Per-app audio rules**, it tries to restore the previous device preference for each running app.
A closed app can keep its temporary route. Both paths respect newer routing changes. The trigger app and routed
app can differ. For manual runs, see [manual activation behavior](#tray-behavior-for-routines).

### Packaged Apps

Application routines support both normal desktop `.exe` targets and packaged apps such as Microsoft Store or MSIX-style
apps.

Packaged apps do not use a normal file path picker. Use the packaged-app picker flow when the target is not a plain
desktop executable.

Search the picker by app name or app ID. **Ctrl+F** returns to search, **Down Arrow** moves into the results, **Enter**
selects the highlighted app, and **F5** refreshes either app picker without losing your scroll position when the
search is unchanged. In both app pickers, **Escape** clears
a nonempty search when the search box has focus. Press it again to cancel. Hover a shortened app name
to read it in full. An empty search result is distinguished from an empty installed-app list; Refresh keeps your search
and retains the selected app if it is still available.

### Tray Behavior For Routines

Use **Manual shortcuts** to assign a hotkey, enable **Show this routine in the tray menu**, or both. Automatic triggers
are optional, so a routine can be tray-only. Right-click AudioPilot's notification-area icon to find enabled tray
routines. The tray shows shortcuts that run a single routine. If a shortcut cycles a group, selecting a tray entry
still runs that specific routine.

Manual shortcuts also work alongside automatic triggers and apply the saved setup once. There is no need to duplicate
the routine. Application-routing routines target their configured action app, which must already be running, even when
another app has focus. System-default routines do not require their trigger app for a
manual run.

When an automatic routine fails while AudioPilot is hidden, Windows shows a notification. Outstanding failures share
one notification until the affected routines succeed, are disabled, or no longer have automatic triggers. Expected
skips, such as unmet conditions, an unplugged target, or an active microphone safeguard, stay quiet. Manual failures
appear in AudioPilot.
Review the routine's last-run status or the current-session diagnostics history for details.

A manual run does not start a new restore-on-deactivate lifetime. Existing automatic triggers still determine when
an active routine ends. Manually reapplying its actions counts as a newer audio choice and can prevent restoration of
the affected application routes, default-device roles, volume levels, or mute states.

### Shared-hotkey routine cycling

To cycle devices for one app, right-click the app in the main mixer or Quick Mixer and choose
**Create routine** → **Cycle app devices…**. Start in the Output mixer for speakers or headphones, or in the
Input mixer for a microphone or another input. Select at least two devices, use the arrows to set their order,
then record a shortcut. Choose **Add** and save the routines. Each device gets an editable routine in the same
shortcut group.

![Cycling one player between USB headphones and studio speakers with Ctrl+Alt+R](images/cycle_app_devices.png)

Each press checks the running app’s Windows preference and picks the next connected device in the saved order.
If you edit the group to include the same device twice, only its first enabled entry counts.
If several processes match the app, exactly one must be using audio in the selected direction.
If the app follows Windows, AudioPilot uses its active device when clear. When the app is idle and has no
saved preference, all Windows roles must agree on a device. If they differ, start playback or use the app’s
input test and try the shortcut again. Other apps and Windows defaults stay
unchanged. A closed app, an uncertain route, or a failed write stops the press. If the sound stays on the old
device, check the app’s own audio settings. A stream may need to restart before it follows the new preference.

For other groups, under **When it runs**, expand **Cycle routines with one shortcut** and enter the same
**Shortcut cycle group** for the routines you want to cycle. Selecting an existing group fills in its hotkey.
Changing that hotkey in the editor updates
all group members when you accept and save the routine changes. Group names ignore letter case; unrelated groups
cannot share the same hotkey.

Each press runs the next eligible routine in the saved list order, wrapping at the end. Disabled routines, unmet
conditions, and application-routing routines whose target app is closed are skipped. The position advances only
on success and resets when AudioPilot restarts. A failed action stops that press and is reported; it does not
silently run another routine. Presses during an ongoing cycle are ignored rather than queued.

Tray entries and CLI `routine run` still run one specific routine. Cycling is a manual run and follows the same
restoration rules described above. Leave the group blank for an individual shortcut.

### Temporarily Pause Automatic Routines

Right-click the tray icon and choose **Automatic routines** to pause new automatic activations for **15 minutes**,
**30 minutes**, **1 hour**, or **until resumed**. Choose **Custom duration…** for a whole number of
minutes from 1 to 1440 (24 hours). Open that submenu again to resume early or change the pause duration.
The submenu appears only when an enabled saved routine has an automatic trigger, including routines hidden from the
tray.
If those routines are removed or disabled while paused, a direct **Resume automatic routines** action remains available.
The Routines tab shows a paused banner with a **Resume** button. It clears when the timer expires or you resume early.
The pause is kept only for this app session.
You can also control the running app through the [CLI](CLI.md#routines), using `routine pause [minutes]` and
`routine resume`.
Manual hotkeys, tray routine commands, CLI commands, and microphone-hold controls remain available. Already-running
activations can finish, and active routines still deactivate and restore their owned audio normally.

On resume, AudioPilot checks current applications, audio streams, the foreground window, Steam Big Picture,
connected networks and OBS Studio activity. If a stream started while routines were paused and is still live,
a matching OBS routine can run when you resume.
It skips past scheduled occurrences and unlock/resume events observed while paused. Device availability monitoring
continues observing changes during the pause; old transition events are not replayed.

### Edit And Organize Routines

The editor organizes fields into three sections: **Actions**, **Triggers & shortcuts**, and **Conditions**, alongside a
live **Routine preview** (`WHEN` / `ONLY IF` / `THEN`) and clickable **Needs attention** links for any validation issues.
New routines also offer dismissible **Quick start** templates (*Steam Big Picture*, *Work / calls*, *Night volume*,
*Per-app routing*). **More templates** adds input activity and speech ducking, headset connection and disconnection,
input mute on Windows lock and scheduled volume. Automatic templates start disabled.
Narrow windows group all eleven under **Templates**. Use **Import preset** to [start from a shared routine](PRESETS.md)
or **Capture current setup** to pre-fill active devices and levels. Routine names can contain up to 64 UTF-16 code units.
Press **Windows + .** to insert emoji in routine and app group names. Some emoji and accented letters
count as more than one unit. Their appearance depends on your Windows version and fonts.

Under **Triggers & shortcuts**, **Automatic triggers** comes first. **Manual shortcuts** below it
contains the hotkey, tray and cycling controls. A speech trigger that needs session permission shows
a reminder beside **Edit**. Choose **Add trigger** to edit a trigger inline, select its type, configure it,
and confirm **Add trigger**. Each confirmed row has **Edit** and **Remove**.
Optional automatic trigger delay (`0` to `60` seconds, with
`0`, `2`, `5`, and `10` second presets) delays automatic activation only and cancels if the trigger deactivates first.
Triggers take effect after choosing **Add routine** or **Update routine**. Use **Reset** to restore fields back to how
the editor opened; **Cancel**, Escape, or closing the editor prompts before discarding unsaved edits.

Under **Actions**, enable **Play a sound after applying** to hear a short cue when this routine successfully changes
audio. It is off by default and follows **Play app sounds**, output mute, and Deafen. It works for automatic triggers,
**Run now**, tray entries, and routine shortcuts. Checks, CLI runs, skipped runs, and restoring previous audio are
silent.

#### Check A Routine Before Running It

Use **Check routine** for a preview. It leaves your audio and saved settings untouched.
**Test run** applies the draft immediately without saving. Like other manual runs, it does not wait for an
automatic trigger to end and restore your previous audio. If you edit the draft while a check or test is running,
its result belongs to the earlier draft. Run it again to check the current settings. Select a linked validation
message or a linked readiness check to jump to the related field, including an app that is waiting to run. Editing
the draft clears stale links.

Press **Ctrl+S** to add or update the draft in the routines list, just like the editor’s primary button.
While recording a shortcut, **Ctrl+S** remains available for the shortcut itself.

When the check passes, **Estimated changes** shows current and expected device names, volume, mute and input
monitoring. Separate rows appear when Windows console and multimedia defaults differ. Output volume respects
the device cap. Ducking is calculated from each matching playback session's current level. For example, a 75%
reduction takes 80% to 20% and 40% to 10%. The preview distinguishes unchanged values, missing sessions,
stopped apps and overlapping rules. **Unknown** means a value could not be read. These results are estimates
for a manual run. They do not trigger a reconnect or wait for new sessions. The active devices and sessions may
change before you run the routine.

Selected device targets remain selected if they become unavailable, with a notice below the selector. Editing another
field will not remove them; choose **Leave unchanged** to remove a target. Volume-only routines can be saved without a
device currently connected. Switching to per-app routing automatically clears communications targets and shows a notice.

#### Network Suggestions

Opening the Routine Editor does not start a Wi-Fi scan. Selecting **Network** as the trigger type or opening
a network picker loads suggestions on demand. Triggers and conditions share the list. Use the circular arrow
or press **F5** with focus in either network name field to refresh it. You can keep typing during the scan.
Names match exactly, including case and spaces.

Suggestions include nearby Wi-Fi networks and connected profiles, such as Ethernet and VPN connections.
Type a hidden network name if it is missing. Windows may ask for location access when you scan. If access is
denied or the radio is off, you can still type a name and use any connected profiles Windows returns.
An incomplete scan can include older results. Refresh to try again. Network routines follow connected
profiles, so a network appearing in the list by itself does not activate a routine.

#### Find And Reorder Routines

Drag routines in the saved list to reorder them. Ctrl-click or Shift-click to select a group and move it together.
A line shows where the group will land; hold near a list edge to scroll, or press Escape to cancel. The **Move up** and
**Move down** buttons and **Alt+Up**/**Alt+Down** also move one selected item. Save afterward unless auto-save is
enabled.
Reordering does not run a routine or change audio.

Select a routine to see its actions, conditions, triggers, and restoration options in the details card. Hover truncated
names, trigger summaries, or last-run statuses to read them in full. Scheduled triggers show their saved time zone and
reminder setting.

Choose **Search and filter** beside **Saved routines**, press `Ctrl+L` or choose **Open full list…** from the
context menu to search by name, shortcut, trigger, action or condition. Try a required device name or a
configured website hostname. The full list keeps a single selected routine in view.
**Show routines needing attention…** opens the filtered list directly. The expanded view shows routine
details, the next scheduled trigger and the last result from this session. Double-click a routine to edit it.
Choose **Check routine** to preview the selected draft or **Run now** to apply it with the same safeguards as the
main window. Changing the routine invalidates its check result. Open **More routine actions** (•••) beside the
routine name to enable or disable the routine or export a preset.

#### Recent Routine Activity

In the main window or full list, select one routine and expand **Recent activity**. The list shows up to ten events
from the last 100 operations in this app session. Check the time and trigger to see when a delay began, why an
activation was skipped, or whether another trigger kept the routine active. If a routine waits for application audio,
the next event can show that the audio was applied, routing was changed manually, or the app closed before
audio appeared. A restoration entry can explain why
AudioPilot left newer changes alone or skipped an audio session that disappeared. This history clears on restart.

Choose **Run now** in an enabled routine's details to try it once. This uses current edits, including unsaved changes,
and checks its conditions. Save your routines to keep those edits and apply them to shortcuts and automatic triggers.

## Common Settings

### Interface Language

In **Settings**, look for the globe next to the first selector. **System default** follows the Windows display
language and falls back to English if there is no match. You can also choose **English**, **Español**,
**Português (Brasil)**, **Deutsch**, **Français**, **简体中文**, **繁體中文**, **Русский**, **日本語**, **العربية**, **Italiano**,
**한국어**, **Türkçe**, **Polski**, **ไทย**, **हिन्दी**, **Bahasa Indonesia**, or **Українська**.
For Chinese, Windows settings for Taiwan, Hong Kong and Macao select Traditional Chinese. Mainland China and
Singapore select Simplified Chinese.
Each language keeps its own name in the list. The Arabic interface reads from right to left.
Clocks, playback controls and the left and right audio channels keep their usual order.
You can type Devanagari, Thai, Arabic-Indic or full-width digits in fields such as pause duration and device volume limits.

The app and updater switch immediately. Pending edits, scroll position, device selection, and active operations
are preserved. Choose **Apply settings** to remember your choice, or use auto-save. To change the saved
preference from a terminal, run `AudioPilot.Cli.exe config set language es` for Spanish or use another
[language code](CLI.md). The system choice is stored as `"System"` in `App.Language`.

Device, application, routine, and track names keep their original spelling. New routine names and copy
suffixes use the language selected when you create them. Changing the interface language leaves numeric
input and Windows regional formats unchanged.

The standard MSI runs in English. Native Windows dialogs and portable launcher startup errors follow Windows
independently of your app preference. Interactive CLI help and messages follow the app language. Append
`--lang en` to get English for one command. [Redirected text defaults to English](CLI.md#language-and-automation).
Technical reports and some detailed errors may include English text.

Hover help remains available on disabled controls. Slider values and truncated names
also remain readable; hovering does not enable a control or change its value.

### Device Startup Warnings

Under **Settings > Startup**, enable **Hide device startup warnings** to skip startup dialog warnings about
disconnected devices in your output and input switch orders. Use **Apply settings** or auto-save to keep the choice.
Other startup warnings still appear. The **Settings Warnings** dialog is informational. You can leave it open
while eligible startup routines run and the CLI becomes available. Dismissing it does not unblock a routine
with unreadable conditions.

### Preserve Audio Levels

Find this option under **Settings > Device Switching > Preserve audio levels**.

- Enabled by default. Turn it off to use each selected device's existing volume levels.
- When enabled, AudioPilot captures current output mixer and session volumes before an output switch.
- After the switch, it applies those levels to sessions on the newly selected output device.
- This helps keep app volumes more consistent when moving between output devices.
- Input switching preserves the volume of the selected input device, even when no output device is available.
  Retries and delayed Bluetooth switches honor the same **Preserve audio levels** setting.
- If the selected device's volume changes before delayed preservation finishes, AudioPilot keeps the newer level.

Restoration stays tied to the selected endpoint. If another application or Windows changes the default during a switch,
AudioPilot skips stale restoration instead of applying the old levels to the new default. CLI switching waits for its
immediate post-switch work before exiting; sessions that an application creates later still depend on that application
moving its audio stream.

Saved device cycles and routine targets also retain an optional Windows stable endpoint ID when available. This helps
recover the same device after driver or Windows updates change its ordinary ID or name. Older Windows versions and
endpoints without this property continue to use the ordinary ID and unambiguous name fallback.

### Device picker

Add devices to **Output Switch Order** or **Input Switch Order** and save. Choose **Open device picker** from the
taskbar Jump List. A shortcut is optional: assign **Device picker** under
**Settings > Global shortcuts > App**, then use **Apply settings**. It starts unassigned. `Ctrl+Alt+D` is one example.

The picker shows your saved switch order by default. Enable **Show all available devices** beside the Output/Input tabs
to include every currently available device for the selected Output or Input tab, even without a saved switch order.
Configured devices appear first in their saved order, followed by other devices alphabetically. This view excludes
disconnected devices; turn it off to see configured devices that can reconnect. The checkbox saves automatically and
is remembered across launches for both tabs. Choosing an additional device does not add it to your switch order.
The open picker refreshes when Windows reports device changes and keeps the feedback from your last switch.
Choose **⋯ > Refresh** or press `F5` to refresh the device list immediately.
The picker shows **Current** when a device is the Windows default for every configured role on that tab.
When the defaults are split, each device shows the roles it serves, such as **Current · Communications**.

![Device picker showing the current speakers, a selected USB headset, and Bluetooth reconnect availability](images/device_picker.png)

- When AudioPilot is active on Output or Input, the picker opens on that tab. Otherwise, it remembers the tab of
your last
  successful picker switch for the current session, starting on Output before your first switch.
- The list starts focused, with the next switchable device after the current one highlighted, wrapping at the end.
  If no current device matches, it highlights the first switchable device. Opening the picker does not change audio.
- Use **Up/Down** to highlight a device and **Enter** to switch. Typing moves to search and filters the list.
- **Ctrl+F** returns to search and selects the current query.
- **Ctrl+Tab** changes between Output and Input. Clicking a device also switches to it.
- **Escape** clears an active search query first, or dismisses the picker when the search box is empty. The close
  button, clicking elsewhere, or pressing the shortcut again also dismisses the picker. The **…** window menu offers
  **Open AudioPilot** to jump to the main window.
- **Current** means the device matches all configured switching roles. The highlight is your pending choice.
- Icons reflect the device type reported by Windows, such as speakers, headphones, microphones, or display audio.
  Devices without type information use a generic icon.
- Disconnected devices remain listed. Eligible Bluetooth devices offer **Connect and switch** when reconnect is enabled.
- Switching uses the same role, volume, and mute settings as the normal device shortcuts.

An accepted switch continues if you dismiss the picker while it is connecting. Devices and their availability refresh
while the picker is open. Opening it temporarily preserves an application-focus routine; focusing another app still
deactivates that routine normally.

### Keep Mute State When Switching

Find this separate option under **Settings > Device Switching**. It is enabled by default.
Output and input switches carry the current device's muted or unmuted state to the selected device.
Turn it off to use each device's existing mute state. Volume preservation is independent, so you can keep
different speaker and headphone levels while retaining mute across switches.

Routine switches leave mute unchanged unless the routine specifies a mute action. Explicit CLI mute flags override
this option; deafen and active microphone hold controls still take priority. If the previous device's mute state cannot
be read, AudioPilot leaves the selected device's mute state unchanged. A newer mute choice on the selected device
also takes priority over delayed preservation.

### Run At Startup

- Controlled by the **Run at Startup** checkbox.
- Changes apply without pressing **Apply settings**. The Task Scheduler option is disabled while startup is off.
- By default, AudioPilot uses the current user's Windows startup registry. Windows decides when to launch these apps
  after sign-in.
- Windows limits the registry command to 260 characters, including quotes and the startup argument. If the path
  is too long, use a shorter installation folder. A failed switch to registry startup keeps the existing task.
- Windows can disable this registry-based launch independently. If it does not start, check **Settings > Apps >
  Startup** or Task Manager's **Startup apps** and enable AudioPilot there. AudioPilot's checkbox and CLI status check
  its registration; they do not inspect Windows' separate approval state.
- To try starting sooner after sign-in, enable **Settings > Startup > Task Scheduler for startup**, then apply
  settings. **Run at Startup** must also be enabled.
- This optional mode uses a Task Scheduler logon task with no configured delay, normal priority, and your usual user
  permissions. No administrator rights or password are required. Startup still depends on Windows load and has no
  guaranteed completion time.
- Both startup modes work on battery power and use your **Start in system tray** setting (defaulting to starting in the
  tray at Windows logon once configured). Switching modes replaces the previous registration.
- Installed and portable copies share the same Windows startup entries. Turning off **Run at Startup** or resetting
  settings removes only entries for the current copy. To move startup, exit the running copy from the tray,
  open the desired copy and enable **Run at Startup** there. Opening it alone won't replace another copy's entry.
- If Task Scheduler is unavailable when you turn off **Run at Startup**, AudioPilot can remove its verified Run
  entry and save your preference. A warning tells you if the scheduled task could not be checked or removed.
- Manage scheduled startup in Windows Task Scheduler under **Task Scheduler Library**, in the task named
  `AudioPilot Startup <your user SID>`. A task you disable there stays disabled until you explicitly enable startup
  again in AudioPilot. Uninstalling the MSI removes its own task. For a portable copy, disable startup before deleting
  the app folder.

### Auto-Save

- Controlled by **Settings > Enable auto-save**.
- It becomes active after you apply that setting once.
- Turning it off also requires **Apply Settings**.
- After it is active, AudioPilot automatically saves device, routine, and settings changes after a short debounce.
- Edits made during a save remain pending and are saved in the next pass.
- Routine edits that would require a confirmation dialog still stay manual instead of being auto-confirmed.

### Share selected routines or MIDI mappings

Use [presets and starter templates](PRESETS.md) to copy selected actions or mappings. Assign local devices and
applications, then review before enabling. See [audio activity and ducking](AUDIO_ACTIVITY.md) for temporary volume
changes and [controller feedback](CONTROLLERS.md) for motorized controls and mute lights.

### Export and Import Settings

**Export Settings** saves your last saved configuration, including device lists, hotkeys, routines, and app options,
as a ZIP or JSON file. If you have pending unsaved edits, AudioPilot warns you and lets you choose **Export anyway** or
**Cancel** so you can save or apply first.

Both formats contain the same settings, including saved routine actions that change routing. Neither includes
window positions, Quick Mixer sorting and pins, or current Windows per-app audio assignments. AudioPilot blocks
exports that would overwrite its own settings or local state files.

**Before importing**, save or apply any edits you want to keep. A successful import discards unsaved edits
even in groups you leave unchecked. To add individual routines or MIDI controls, use a [preset](PRESETS.md).

**Import Settings** validates the file and shows the groups that differ from your saved settings. All changed
groups start selected. Review the preview and choose **Import** to apply them all. When multiple groups
differ, expand **Customize import** to choose a subset. Clear **Select All** to pick just a few. The
preview and selection count update as you choose. Collapsing the list keeps your selection. Each
selected group replaces its saved values, including lists. Missing fields in a selected group use defaults.
Unchecked groups keep their saved values. Output and input shortcuts travel with their devices. MIDI volume
controls, port filters and routine indicators form one group. Routines include their shortcuts and per-app rules.
The preview shows the current and incoming values for log redaction, log level, device reference mode and
automatic update checks when they change.

A full backup preserves enabled routines. When importing routine changes, the preview flags automatic
routines that can turn on input monitoring, even beyond the names shown. To keep your current routines,
clear **Routines and per-app rules** in **Customize import** or cancel the import.

AudioPilot checks the combined settings before saving. If selected shortcuts conflict with ones you kept,
adjust the selection and try again. The import uses the file snapshot you reviewed, even if the file changes
after preview. If saved settings change while the confirmation is open, AudioPilot refreshes the preview
and asks again. Newly changed groups start unchecked and the picker opens for review. If no groups differ, the
app leaves saved settings and any edits untouched. Pending auto-saves pause during import. Cancelling or a failed
import retains edits and resumes auto-save.
Device references may need updating when moving to another PC.

### Reset App Settings

**Settings > Maintenance > Reset app settings…** asks for confirmation, then clears saved settings, recovery backups,
device lists, routines, and custom hotkeys. It restores default app options and turns off Windows startup, including
Task Scheduler startup. Windows device volumes and logs are retained, and any previously balanced output devices
are recentered to 0% L/R balance.

Pending auto-saves pause during confirmation. Cancelling resumes auto-save and keeps speech analysis permission.
A successful reset revokes that permission, discards pending edits and clears the session's Undo history.
If settings files cannot be removed, AudioPilot keeps Undo history,
attempts to restore any files already removed and reports the failure so you can resolve it and retry.
Recovery backups can also be reset when the main settings file is missing.

Window layouts, Quick Mixer preferences and Windows per-app audio assignments have separate reset commands.
Use **Reset window** for the main window, **Reset window layout** in either quick panel, **Reset preferences…**
in Quick Mixer, or **Reset app audio** in Settings for Windows per-app audio.
Both **Reset app audio** and the CLI command `diagnostics reset-per-app-audio` affect Windows device
assignments across apps, including routes set outside AudioPilot.
If Windows declines the reset or AudioPilot cannot verify it, check **Settings → System → Sound → Volume mixer**
and select the affected app's devices there. A failed reset can leave some assignments changed.

### Theme

- Choose **Application theme** below Language in Settings. Changes preview immediately; Apply settings or auto-save
  keeps the choice. Saving Output/Input device settings leaves the theme preview pending.
- `Light`, `Dark`, or `System`.
- `System` follows Windows theme changes.

### Logging Privacy

- `LogLevel` controls how much log detail the app writes. Selecting **None** shows a reminder that applying it clears
  existing logs; it does not remove logs until you apply or auto-save the setting.
- `RedactLogContent` controls whether logs replace sensitive names, labels, app targets, and exception messages with
  hashes. Exception types, HRESULTs, and stack methods remain available in local logs for troubleshooting.
- Keep redaction enabled unless you intentionally need raw identifiers for local troubleshooting. Raw values are quoted
  and escaped so embedded delimiters or line breaks remain part of one value.
- Redacted exports retain exception types and HRESULTs. They can also retain recognizable stack frames after a
  masked or properly escaped message. If a continuation is ambiguous, the exporter masks the entire exception body.
  Ambiguous names and multiline warnings can also hide surrounding text.
- Hashes help correlate entries within a session. They do not encrypt the data or guarantee anonymity.
  Review the contents of a support bundle before sharing it.

The default level is `Info`. For a media or hotkey issue, temporarily set `Debug` or `Trace`, reproduce it once, and
export a support bundle before restarting so current-session history is included. Restore `Info` afterward.
At `Debug` level, `media-current-snapshot` records whether Windows supplied a current session, the fallback candidate
count when needed, metadata availability, and capture time. `no-session` means no usable session was exposed;
`metadata-unavailable` means a session exists without track details. Timeouts and capture failures have separate
outcomes. Track titles, artists, and albums are not included in this diagnostic. Media commands also log
`reason=no-session-detected` at `Debug` level; command diagnostics distinguish `media-overlay-no-session` from
`media-overlay-metadata-unavailable`.

`media-command-routing-diagnostics` at `Debug` records the exposed session count, supported controls, and selection
reason. `candidateRoutes` is 1 when the selected session supports the command and 0 otherwise.
`Trace` adds per-session status.
`mixer-names-refreshed` records how many existing rows were renamed without logging their titles.

Logs rotate at approximately 5 MiB or after three days; up to five backups are retained, with backups older than 21 days
removed during cleanup. Diagnostic export does not upload anything.

### Check for Updates

Enable **Settings > Updates > Check automatically** and apply the change to check for newer stable GitHub releases.
It is off by default. Enabling it while AudioPilot is running starts a background check; on later launches,
the first check waits 30 seconds so it does not delay startup. Successful checks repeat daily while the app remains
running. Failed checks normally retry after an hour, without a dialog; server-requested cooldowns take precedence.
Reapplying settings or toggling the option does not bypass a pending retry or daily interval.

**Check now** works even when automatic checks are off and starts a check without waiting for the daily interval. It
stays unavailable
during a check or a server cooldown. The compact status beside it shows the last check's result, time, and any required
wait. Last-check feedback and server cooldowns survive restarts in `update-check.json` in the local state folder.
Checking never downloads or installs updates. CLI `update status` and `update check` provide the same feedback.

When a newer version is available, a green release link appears in Settings > Updates, for example
**Update available: 1.0.0 → 1.1.0**. High-contrast themes use the system text color instead.
Follow the update link to open that release in your browser. The manual release link always remains available.
Official stable packages also offer [Open updater...](#install-an-update) in this section.

AudioPilot also requests one Windows notification for each new version. It remembers the newest notified version
across restarts, separately from your settings. Windows notification settings can suppress its display. No update
message box is opened by an availability alert. Selecting the notification opens AudioPilot directly to **Settings >
Updates**, where you can open the release link or launch the updater. Installing through the updater still requires the
approval described below.
If tray delivery temporarily fails, AudioPilot retries after 1, 5, and 30 minutes without another release request.
Disabling update checks or exiting cancels pending retries. The in-app release link remains available if delivery fails.
The version record is `update-notification.json` in the local state folder: `%LOCALAPPDATA%\AudioPilot` for installed
copies, or the writable portable data folder for portable copies.

Disabling the option cancels automatic checks and notification retries, but keeps known release links and deliberate
manual checks available. Checks fetch public metadata from `api.github.com`;
GitHub receives the network request, including your IP address and an AudioPilot user-agent.
Settings, device names, logs, and other configuration are not sent. The checkbox is also available as JSON
`Updates.CheckAutomatically` or CLI `config set check-for-updates true`.

### Install An Update

In an official stable package, open **Settings > Updates > Open updater...**. Opening the window and checking its
metadata do not approve a download. The button shows **Opening...** while the helper starts.
The updater selects the newest approved stable version matching your installation,
architecture and runtime type. If that exact package is unavailable, use the manual release link instead.

Choose **Update and restart** to approve the displayed version. **Later** is the default. AudioPilot keeps running
during download and verification, then closes through its normal shutdown, installs and restarts. MSI updates preserve
your installation/data locations and shortcut/PATH choices. Managed portable updates preserve the separate `data` folder.
Portable ZIPs extract into an `AudioPilot` folder. Run its `AudioPilot.exe`; keep the `app` and `data` folders alongside
the launchers. `app` contains binaries and recovery state; `data` contains your settings, logs and window placement.
`README.txt` is beside the launchers. The `licenses` folder contains `LICENSE`, `THIRD-PARTY-NOTICES.txt` and
`UPDATER-NOTICES.txt`. Updates and recovery keep these documents matched to the installed version. MSI installations
also keep `README.txt` beside the executable and legal documents in `licenses`.

- **Pause** and **Pause and close** preserve the transfer. In the same window, choose **Resume and restart** to continue
  the approved update. Reopening the updater shows the approval prompt again.
- Minimizing the updater lets the approved update continue. Restore the window to see its latest status.
- Where a smaller portable download is available, the approval prompt lists both package sizes. The updater identifies
  the full download if it needs to fall back for the same version.
- **Cancel** discards the managed partial download. An installation already armed must finish or recover safely;
  closing its window does not abandon it.
- Final autosave must finish. Manually unsaved edits, microphone ownership or other active work can defer replacement;
  resolve the reason shown before trying again. The updater does not force the app closed.
- A candidate that fails its startup health check rolls back through MSI or portable recovery. An interrupted,
  already-approved recovery can settle without another installation approval. The restored app sends a Windows
  notification with the rollback result even if the updater window was closed.

Feed verification, including expiry, must succeed before installation. If the feed is expired or unavailable, the
current app keeps working. Retry later or use the manual release link; do not delete trust/recovery files to bypass
an error. For browser or SmartScreen prompts, see [Windows download guidance](#download-verification-and-windows-warnings).

Updater operation logs and rollback snapshots are separate from the main log and settings backups. Snapshots contain
original settings; Windows Installer logs may contain paths. Do not share them as redacted diagnostics or remove
pending recovery state. See [updater logs and recovery backups](UPDATER_DESIGN.md#operation-logs-and-recovery-backups)
for locations and cleanup behavior, and [CLI update commands](CLI.md#update-with-approval) for automation.

### Device roles and mute

Under **Settings > Device roles and mute**, choose the Windows roles that move when
you switch devices. Choose the mute scope separately for output and input.

- `Multimedia`: used by most media playback apps.
- `Communications`: used by chat and voice apps that target communications devices.
- `Console`: general/default role used by many games and desktop apps.

Keep the defaults unless you have a specific role-routing need. To switch between speakers
and headphones while keeping a dedicated call headset, select **Multimedia** and **Console**
for output and leave **Communications** unchecked. A calling app must use the communications
default or explicitly select the headset for this to work.

Windows can move **Console** and **Multimedia** together even if you select just one.

The first configured role in each direction determines the **main output** or **main input**.
When you change the selection, Settings uses Multimedia, Communications, Console order. An unchanged
selection keeps its saved order. Roles that share a device also share its volume and mute state.

Volume shortcuts and the Stream Deck **Output volume and mute** and **Input volume and mute** keys
control one main device each. Global mute shortcuts use the scopes below. For example, a Stream Deck
input key can mute your main microphone while a separate communications microphone stays live.

- **Output mute** starts on **Selected roles**. With the headset setup above, **Mute output**
  leaves the separate headset alone. Choose **All defaults** to include it.
- **Input mute** starts on **All defaults**. **Mute input** includes the communications input.
  **Selected roles** can leave other microphones live. Check your call app before relying on mute.
- A warning icon means only some devices are muted. The next global mute toggle mutes
  the rest. The individual mixer rows still show their own devices.
- **Deafen** attempts to mute every default input and output, regardless of selection.
  Press again to release the devices AudioPilot muted. A pre-muted device stays muted.
  A newer manual change, missing device or changed default can prevent restoration.
  An incomplete Deafen shows a warning. Check Windows before relying on silence.
  Quitting AudioPilot ends its ability to restore those changes and leaves mute in place.

These commands cannot silence apps using a different, non-default device. Changing the
scope takes effect on the next command and leaves existing mutes in place. Undo skips
an output mute change if a device it would restore is outside the current scope.

### Automatic fallback

Under **Settings > Device switching > Automatic fallback**, enable the output or input switch order.
Move preferred devices to the top of the corresponding switch list. When a default device disconnects,
AudioPilot waits for Windows to settle and looks for the first available device in that order.
It uses the selected switch roles. Communications also requires **Include selected communications roles**.

Fallback is off by default and runs only while AudioPilot is running. Pausing automatic routines leaves
fallback enabled. Use its own switches to disable it. Fallback does not change the starting
default, reconnect Bluetooth devices or adjust volume. By default it skips switches during microphone
use. Windows may still change its own defaults.

Enable **Switch back when a higher priority device reconnects** to return after AudioPilot made a
fallback switch. If Windows already chose the best device, AudioPilot does not claim that switch.
Choosing another device cancels automatic return. A restart or sleep cycle resets that history.

![Automatic fallback for output with switch back and microphone protection enabled](images/automatic_fallback.png)

### Bluetooth Reconnect Preflight

- Controlled by **Settings > Bluetooth > Reconnect before switching**.
- Applies to likely Bluetooth endpoints that are configured but currently disconnected.
- This is best-effort behavior. If reconnect cannot establish in time, normal switch precondition handling continues.
- The same reconnect path is used by routines and headless automation-safe switching.
- Reconnect targets already paired devices. An accepted driver request is followed by endpoint readiness checks;
  routines can wait up to 12 seconds by default for the audio endpoint to become available.
- Reconnect prefers the configured endpoint and its physical device identity. Ambiguous name matches are rejected, and a
  failed request does not try a different same-named device. Other audio profiles belonging to the same physical
  Bluetooth device may still be requested.

### Listen To This Device

- AudioPilot can toggle Windows **Listen to this device** for the current default input endpoint.
- Windows sends the input to the selected output. Anyone nearby may hear it over speakers. Closing AudioPilot
  can leave monitoring on. To stop it, turn Listen off for the same input. If the default has changed,
  open that input's **Properties → Listen** in the Windows Sound control panel and clear **Listen to this device**.
- If the overlay says **Monitoring may still be on**, check that same input in Windows. A second toggle
  could turn monitoring back on if the first command succeeded.
- Use a hotkey or `AudioPilot.Cli.exe listen toggle|on|off`.
- Choose **Default output** to follow the default output in Windows. A routine that enables Listen
  applies this choice even if Listen is already on and points to a specific device. **Check routine** previews
  that change as a move to **System default**.
- Turning Listen off preserves the saved output. A temporary routine restores the previous setting and
  output when it finishes. It skips a temporary change if it cannot read the settings to restore.
  If Windows cannot confirm the restored settings, routine history reports a failed step. Check the
  original input's **Properties → Listen** before assuming monitoring is off.
- A successful manual Listen command in the same AudioPilot instance cancels a pending restore for that
  input. To keep monitoring off, use `listen off` on that input even if the routine already turned it off.
  Once AudioPilot identifies the input, a manual Off request or a one-shot routine that turns Listen
  off prevents an earlier routine from turning it back on, even if Windows reports a write error.
  After an error, check **Properties → Listen** to confirm that monitoring is off.
- While a restore is pending, AudioPilot checks Windows notifications for changes to Listen and its
  destination. If it sees either value change, it leaves the newer settings alone, even if they later
  match the routine again. It also checks both values before restoring. A change that reverses before
  AudioPilot can read it may go undetected.
- If a specific monitor output is configured and available, AudioPilot routes listen audio there.
- If the selected output is unavailable or cannot be identified uniquely, enabling monitoring fails instead of using
  another output.
- If Windows accepts the change but its state cannot be fully read back, the overlay identifies it as unverified. A
  confirmed state or output mismatch is reported as a failure.
- **Monitor output unavailable** means the selected monitor target could not be resolved. Reconnect the output,
  select an available **Listen through**, or choose **Default output**, then enable Listen again.

### Output And Input Volume Hotkeys

- Global volume hotkeys adjust the [main output or main input](#device-roles-and-mute). The input
  device is usually a microphone, but can also be a line-in or virtual device.
- CLI keys `output-volume-step-percent` and `input-volume-step-percent` control the step size, matching the settings shown
  in the UI.
- Step values accept 0.1 to 100 percentage points with at most one decimal place.

### Foreground App Audio

Under **Settings > Global shortcuts**, expand **Foreground app** to assign volume up, volume down, and mute hotkeys.
All are unassigned by default. The step defaults to five percentage points and accepts 0.1 to 100 with at most one
decimal place.

The shortcuts control playback sessions belonging to the app you're using, including its child processes, across
active output devices. Each session keeps its own volume offset; raising volume does not unmute it. Mute silences
all matching sessions; pressing it again unmutes them. If the app has no controllable audio session, the overlay
says so. With the desktop or taskbar in front, it shows **No foreground app to control**. It never falls back to
changing output volume or another app. App labels use the session name or window title when available, like the mixer.
When an icon is available, the overlay adds it to the left of the app name and volume or mute status.
File Explorer only targets its own sessions, not applications it launched.

Browsers can share audio sessions across tabs and windows, so these are browser-volume controls, not per-tab controls.
Apps running with restricted access or unusual audio-process arrangements may not expose a match.

### Push-to-Talk And Hold-to-Mute

Expand **While holding a key** under **Settings > Global shortcuts**. Assign a **Push-to-Talk** hotkey, check
**Enable push-to-talk**, and apply the settings. The default inputs mute immediately, unmute while held,
and mute again on release.
The mode also applies at startup and to newly selected default inputs. While enabled, it reasserts mute after
other controls unmute an idle microphone. **Mute input** is unavailable while push-to-talk owns the inputs.
Disabling push-to-talk or exiting normally restores each input's previous mute state. If Deafen is still active,
the inputs stay muted.

**Hold-to-Mute** works independently: hold its shortcut to mute temporarily, then release to restore the prior state.
An already-muted microphone stays muted. Both hotkeys are unassigned by default, and push-to-talk mode is off.
The overlay shows muted in red and live in green. After a hold ends, the message reflects the restored
mute state. Mixed microphone states use a neutral message.

Use a keyboard key, mouse button, or controller button/chord. Wheel input, Pause, and Print Screen are not suitable for
holding. A modified shortcut ends when its key/button or a required modifier is released. If both holds overlap,
hold-to-mute takes priority. Deafen prevents push-to-talk from unmuting. AudioPilot observes independent keyboard and
mouse releases to recover when a low-level hook misses the release. Enabling push-to-talk during hold-to-mute keeps the
microphone muted.

AudioPilot cancels a hold when its binding changes, audio devices change, or Windows switches desktops or suspends.
Push-to-talk returns to its muted idle state; hold-to-mute restores the original endpoints
only while their mute state still matches the temporary value and no external mute change superseded the hold.
Changing input volume alone does not cancel restoration. An explicit mute/deafen choice cancels temporary
hold-to-mute restoration. After cancellation, release the shortcut before pressing it again. Keep AudioPilot running
while using these controls. Force-closing the process interrupts normal restoration.

If AudioPilot cannot verify mute after you release the key, treat the microphone as live. Check the input in
Windows or use its hardware mute switch before speaking. AudioPilot retries briefly, but a busy or unresponsive
audio driver can delay a mute change.

After an unexpected exit, check the microphone before joining a call. AudioPilot can re-mute an input during
the next startup. While push-to-talk is active, its recovery
target stays muted even if the microphone was live before you enabled it and the key was down during the crash.
A crash record never automatically unmutes a microphone. Recovery requires a recent saved record and an available
device. It cannot protect you while AudioPilot is stopped. Check the tray icon for shortcut registration and unmute
manually if needed.
A registered shortcut alone cannot confirm the device's mute state. If another application claims the shortcut,
choose a different one and confirm that push-to-talk mutes the microphone while idle.

## Hotkeys And Actions

Release builds include a `README.txt` file beside `AudioPilot.exe`. It records the release and build target, lists
every configurable global hotkey action, and summarizes the fixed in-window keyboard shortcuts. Configurable
bindings in that file are release defaults; your saved settings remain authoritative. Open **Settings > Maintenance >
About AudioPilot…** for version, build and license information. The **User guide**, **Website** and **GitHub**
buttons there open the guide, project website and source repository in your browser.

Fixed in-window shortcuts include `F1` for the current task's online guide (`README.txt` is a launch fallback),
`Ctrl+1` through `Ctrl+4` for direct tab selection, `Ctrl+Tab` for the next tab, `Ctrl+S` to save the current context,
`Ctrl+L` to open the searchable list on Output, Input or Routines,
`Ctrl+N` to create a routine, `Enter` to edit a routine when the routine list is focused, `Ctrl+F` to focus search in a
searchable picker, and `F5` to refresh devices. List-specific management shortcuts remain documented in `README.txt`.

In the main window, Routine Editor, Diagnostics, audio state window, Quick Mixer and quick device picker,
use `Ctrl+Tab` or `Ctrl+Shift+Tab` to move between sections. Use `Ctrl` with a number on the top row or
numeric keypad to jump to that section, starting at 1. The Routine Editor gives shortcut recording priority.

Supported hotkey actions:

- Output switch
- Input switch
- Output reverse switch
- Input reverse switch
- Show/hide app. If Windows declines to give AudioPilot keyboard focus, the window appears briefly. Click it to
  switch focus, or press the shortcut again while it is raised to dismiss it. The shortcut retries the show after
  the raise ends if AudioPilot is still in the background.
- Show audio status (unassigned by default)
- [Device picker](#device-picker) (unassigned by default)
- [Quick Mixer](#quick-mixer) (unassigned by default; also available from the Windows Jump List)
- [Cycle media player](#preferred-player) (unassigned by default)
- [Now playing](#now-playing) and [Show current track](#media-controls) (unassigned by default)
- Play/Pause, Next, Previous (unassigned by default)
- [Seek forward/backward](#seek-forward-or-backward) (unassigned by default, shared step defaults to 10 seconds)
- [Cycle seek step](#seek-forward-or-backward) (unassigned by default, changes the step for this session)
- [Mute output, Mute input and Deafen](#device-roles-and-mute)
- Input monitoring
- Output volume up
- Output volume down
- Input volume up
- Input volume down
- Foreground-app volume up/down and mute (unassigned by default)
- [Specific app](#specific-app-shortcuts) and [saved group](#saved-app-groups) volume up/down and mute
- [Mix balance](#mix-balance) toward either side or back to center
- Push-to-talk and hold-to-mute (unassigned by default, push-to-talk mode starts off)

Volume shortcuts preserve mute. To unmute a single device, use its mixer row. Global mute shortcuts
can affect several devices.

### Specific app shortcuts

In **Settings > Global shortcuts > Specific apps**, choose a running app, an executable or a packaged
app. Assign any combination of volume up, volume down and mute. These shortcuts keep targeting that
app when another window has focus. If there is no matching playback session, they leave other apps and
system volume alone. The step matches the foreground-app setting. Each session keeps its mute state
during volume changes. With mixed mute states, the first press mutes all matching sessions and a
second press unmutes them. Browser sessions can include several tabs.

### Gamepad Shortcuts

- Any global or routine shortcut field accepts Xbox/XInput, PlayStation (DualShock 4, DualSense, and DualSense
  Edge over USB or Bluetooth), and generic HID/DirectInput gamepad button chords (`Gamepad:Back+RB`,
  `Gamepad:Back+DPadUp`, `Gamepad:L4`, `Gamepad:Mute`, `Gamepad:Touchpad+RB`, etc.): click any shortcut box and press
  1 to 4 controller buttons (`A`/`Cross`, `B`/`Circle`, `X`/`Square`, `Y`/`Triangle`, `LB`/`L1`, `RB`/`R1`, `LT`/`L2`,
  `RT`/`R2`, `Back`/`Share`/`Create`, `Start`/`Options`, `LS`/`L3`, `RS`/`R3`, `DPadUp`, `DPadDown`, `DPadLeft`,
  `DPadRight`, `Touchpad`, `Mute`, `Guide`/`PS`, and back paddles `L4`/`R4`/`L5`/`R5` / DualSense Edge `FnL`/`FnR`),
  or set the `Gamepad:<chord>` value via CLI. Controller polling and passive Raw Input HID stay completely off unless
  at least one gamepad shortcut is configured or a shortcut box is focused.

### MIDI Shortcuts And Volume Controls

Use **Settings > MIDI controllers > MIDI status lights** for optional routine and global indicators.
Read the [controller guide](CONTROLLERS.md) before enabling output. A synthesizer may play these notes.

- Any global or routine shortcut field accepts USB or virtual MIDI controller triggers (pads, buttons, keys, and
  foot switches) using `Midi:Ch<1-16>:Note<0-127>`, `Midi:Ch<1-16>:CC<0-127>`, or `Midi:Any:<Note|CC>`. Click any
  shortcut box and press a pad/key/button, or configure via CLI. MIDI shortcuts expect momentary buttons or pads (CC
  values `>= 64` press and `< 64` release); toggle-mode CC buttons remain held until pressed again, and continuous
  relative rotary encoders should be mapped under **Faders & knobs** rather than shortcuts. MIDI input stays completely
  dormant (zero threads and zero open MIDI ports) unless at least one MIDI shortcut or MIDI fader/knob mapping is
  configured, a shortcut box is focused, **Learn** is active or you start a controller test.
  On Windows 11 with Windows MIDI Services, ports can be shared with DAWs. On older single-client drivers,
  ports already opened by another app are skipped and shown as busy in Diagnostics.
- **MIDI controllers:** Under the dedicated **MIDI controllers** section below **Global shortcuts**, expand **Faders &
  knobs** to bind continuous USB or virtual MIDI faders and rotary encoders (7-bit `CC0`–`CC127` or 14-bit
  `PitchBend`) to **Main output**, **Main input**, **Foreground app**, **Specific app** or **Mix balance**.
  For a specific app, select its executable or packaged identity, or type a process name to match by name.
  To adjust a [saved group](#saved-app-groups), choose **App group** and use a relative CC encoder.
- Use **Learn** to assign the control. Choose **Absolute** for a fader with optional minimum, maximum
  or inverted range. For a relative encoder, match its mode to the hardware (two's complement, binary
  offset or sign bit). See [controlling apps and groups](CONTROLLERS.md#control-playback-apps-and-groups).
- To keep a DAW keyboard separate from a fader controller, expand **Port filter** and choose
  **Detect MIDI ports**. Select an input and choose **Include** or **Ignore**. These filters apply to
  MIDI shortcuts and continuous controls.

If an absolute fader jumps when you touch it, enable [soft takeover](CONTROLLERS.md). The same guide covers
sending volume and mute feedback to a controller and avoiding feedback loops.

MIDI discovery runs in the background. A timeout can affect feedback outputs while input ports are still
available. If **Detect MIDI ports** or **Learn** reports a problem, check the controller connection and driver.
Retrying while Windows is still enumerating ports shares the pending request.

With multiple mappings, select a row in **Faders & knobs** to edit it below the list. Use the arrow keys to
switch mappings, Tab to enter the editor and Shift+Tab from the first field to return to the list. Switching
mappings stops **Learn**. The list shows disabled mappings and flags those that need attention. Select a
flagged row to see how to fix it. **Add MIDI control** opens the new mapping. Importing a preset selects its
first mapping and keeps the imported mappings disabled until you enable them.

### Show Audio Status

Assign **Settings > Global shortcuts > App > Show audio status**, then apply settings. The binding is
empty by default. Press it to show the main output and input names, volume
percentages, and mute states without opening AudioPilot or changing audio. It works
while AudioPilot is in the tray and uses the configured default-device roles, like
the volume hotkeys.

The overlay reads fresh values for each request and follows the existing overlay
enablement, position, and duration settings. A missing default device is shown as
**No default device**; a failed read is shown as **Status unavailable**. One endpoint
can still be displayed when the other is unavailable. A volume of 0% and a muted
device remain distinct states.
The volume and mute-status line is green when unmuted and red when muted. Unknown
mute states keep neutral text, and the status is always written out alongside the color.

The CLI binding key is `show-audio-status-hotkey`, stored in
`Hotkeys.App.ShowAudioStatus`. For textual or JSON audio status, use the existing
`AudioPilot.Cli.exe status` command.

### Hotkey Rules

- Duplicate hotkey combinations are blocked unless the routines belong to the same explicit
  [hotkey cycle group](#shared-hotkey-routine-cycling). A group cannot share its shortcut with another action or group.
- A short debounce helps avoid accidental repeated triggers.
- Holding volume or seek shortcuts repeats those actions; other keyboard shortcuts normally trigger once per press.
- Runtime labels for number-row, punctuation, and international keys follow the active Windows keyboard layout and
  refresh when the input language changes. For example, the US `OemPlus` key is shown as `=` rather than an ambiguous
  second `+`.
- Saved settings and CLI values remain canonical and do not change when the keyboard layout changes.
- Left, right, middle-button, and vertical or tilt-wheel hotkeys require at least one modifier.
- Mouse 4/5 (the side buttons) can be assigned without modifiers. Assigning one replaces its usual Back/Forward action;
  leaving it unassigned preserves normal behavior. The hotkey field explains this tradeoff.
- Bare text-producing keys such as `A`, `1`, or `/` also require a modifier. The field keeps a rejected key visible
  and explains how to correct it. Scrolling over a hotkey field without a modifier scrolls the page normally.
- Function keys, dedicated media/volume keys, Pause, Scroll Lock, Print Screen, Insert, and Num Lock can be assigned
  without a modifier, directly in any hotkey field. An informational warning explains that the global shortcut may
  override the key's usual action. The highlight clears after a successful save/apply; with auto-save, it clears when
  you leave the field after saving. Saved bindings reopen without that highlight, and the explanation stays in the
  tooltip. Conflicts with another hotkey or application remain highlighted until resolved.
- Global shortcuts pause while a hotkey field has focus, including with auto-save enabled. Leave the field and release
  held keys or mouse buttons to use them again.
- Navigation keys and Delete require a modifier when assigned as shortcuts. Plain Delete clears a hotkey field;
  Tab moves to the next field.
- Use plain Left/Right and Home/End, or mouse selection, to inspect long shortcut text. Ctrl+A selects the text
  without changing the binding.

## Settings File

Most people should manage settings from the UI or CLI instead of editing JSON directly.

AudioPilot stores settings in:

- MSI-installed app: `%AppData%/AudioPilot/settings.json` by default, or the command-line `AUDIOPILOT_DATA_FOLDER`
  configured at install time.
- Managed portable ZIP: `data/settings.json` beneath the extracted root, outside the `versions` payload folders.
- Flat portable or source run: app directory as `settings.json` when writable.
- If a portable or source build cannot save in its own folder, it uses
  `%LOCALAPPDATA%\AudioPilot.Portable\<folder-hash>\settings.json`. The hash identifies the data folder on this PC.
  Moving the copy or changing its drive letter changes the fallback path. Export settings before moving the copy.

A successful fallback save keeps that location authoritative across restarts even if the primary folder becomes
writable again. Open the active settings folder from Diagnostics. Reset covers this copy's settings and backups.
Each portable copy uses its own fallback folder, separate from the installed profile.

If the active settings file is corrupt, AudioPilot can recover from `backups/settings.json.bak*`.
If another program locks the file, AudioPilot retries briefly. If it still cannot read the file,
close the program holding it or check your access permissions, then restart AudioPilot or retry the command.
This protects saved changes and avoids running routines from an older backup.

Saved settings are limited to 4 MiB, including routines. If a save would exceed that limit, the current file and backups
stay intact. Remove some routines or other saved entries, then try again.
If the existing `settings.json` already exceeds 4 MiB, AudioPilot refuses to overwrite it because it cannot safely
check the entire file. Close AudioPilot and move the file to a safe location before restarting. Keep it until you
have verified the recovered settings.

MSI uninstall keeps your data folder by default so your settings can be reused later. Uninstalling from Windows
Apps & Features runs a normal uninstall and preserves saved data. For a clean uninstall that also removes settings,
logs, backups, updater workspaces, and local shell traces, use the Start Menu shortcut named `Uninstall AudioPilot and
delete settings`, open `Uninstall AudioPilot` (choose Remove and select `Also delete saved AudioPilot data`), or run
`msiexec /x {ProductCode} AUDIOPILOT_CLEAN_UNINSTALL=1`.

**Before a clean uninstall**, back up anything you want to keep. If you saved an
[OBS password](#connect-obs-studio), choose **Disconnect and forget** first. Windows Credential Manager
keeps that password separately. The installer removes recognized AudioPilot data from folders it owns.
Check those folders after removal for locked files or other items left behind.

AudioPilot uses settings format `1.0.0`. Read-only commands leave the file unchanged.
Before replacing a settings file, AudioPilot keeps a backup of the original.

AudioPilot leaves a settings file from a newer schema unchanged. It skips all routines from that file
because an unfamiliar condition or volume limit could change what a routine does. Saving and exporting
to JSON/ZIP are refused to protect fields this version does not understand.
This protection also applies when AudioPilot recovers those settings from a fallback file or backup.
Use the newer AudioPilot version to edit or export them. [Reset app settings](#reset-app-settings) still
deletes the profile and its backups after confirmation.

The file uses nested, PascalCase sections. Common JSON paths include:

| Setting | JSON path or section |
| --- | --- |
| Output/input cycles, roles, switch hotkeys, and output volume cap / L/R balance | `DeviceSwitching.Output`, `DeviceSwitching.Input` (`CycleDevices[].MaxVolumePercent`, `CycleDevices[].StereoBalancePercent`) |
| Global shortcuts | `Hotkeys.App`, `Hotkeys.Media`, `Hotkeys.Mute`, `Hotkeys.Volume` |
| Preferred player and fallback to Windows | `Hotkeys.Media.PreferredPlayer`, `Hotkeys.Media.AllowPlayerFallback` |
| MIDI port filters, indicators, faders and knobs | `Midi.IncludedPorts`, `Midi.ExcludedPorts`, `Midi.Indicators`, `Midi.VolumeControls` |
| Input monitoring shortcut and output | `Hotkeys.Listen` |
| Overlay placement, duration and device notifications | `Overlay` |
| Media privacy and routing hints | `Overlay.HideMediaDetails`, `Overlay.CheckRoutingAfterSwitch` |
| Saved routines and default schedule time zone | `Routines.Items`, `Routines.DefaultTimeZoneId` |
| Playback thresholds and per-app volume restoration | `Routines.Items[].Triggers[].PlaybackSignal`, `Routines.Items[].AppAudioRules[].ReturnFadeMilliseconds` |
| Preserve audio levels | `DeviceSwitching.PreserveAudioLevels` |
| Output and input mute scopes | `DeviceSwitching.Output.MuteAllDefaults` and `DeviceSwitching.Input.MuteAllDefaults` |
| Keep mute state when switching | `DeviceSwitching.KeepMuteStateWhenSwitching` |
| Automatic fallback | `DeviceSwitching.Fallback` with `Output`, `Input`, `IncludeCommunications`, `ReturnOnReconnect` and `SkipWhileRecording` |
| Bluetooth reconnect preflight | `DeviceSwitching.BluetoothReconnectEnabled` |
| Picker: Show all available devices | `DeviceSwitching.PickerShowAllAvailableDevices` |
| Logging, privacy and device reference files | `Diagnostics.LogLevel`, `Diagnostics.RedactLogContent`, `Diagnostics.DeviceReferenceFileMode` |
| Automatic update checks | `Updates.CheckAutomatically` |
| Startup, theme, and window/tray behavior | `Startup.*`, `App.Theme`, `App.CloseButtonBehavior`, `App.MinimizeButtonBehavior`, `App.TrayLeftClickAction`, `App.TrayDoubleClickAction`, `App.TrayMiddleClickAction`, `App.ShowTrayInputStatus` |
| App shortcuts and saved groups | `Hotkeys.Volume.SpecificApps[]` stores `Target`, `Up`, `Down` and `Mute`. A group also has `Members` and `GroupId`, and uses `Target` for its display name. |
| Mix balance | `Hotkeys.Volume.MixBalance` stores the pair and shortcuts. The current slider position is temporary. |

CLI config keys use hyphenated names. For example, `output-switch-hotkey` maps to
`DeviceSwitching.Output.SwitchHotkey` in `settings.json`.

Advanced tuning covers autosave delay, output/input switching debounce, process monitoring fallback,
Bluetooth reconnect timing and Steam Big Picture detection. Use `runtime set` to try a value in the running app.
For keys marked as persistent by `runtime list`, use `config set` to save it under `AdvancedTuning` in
`settings.json`. Use `runtime reset <key>` to restore one value or `runtime reset all` to clear all temporary
changes without restarting. Neither command changes saved settings. Autosave defaults to 750 ms and each switching
debounce to 100 ms. The process polling interval defaults to 2 seconds and only applies when event monitoring
is unavailable. The Bluetooth
`bluetooth-reconnect-success-stabilize-window-ms` key controls the endpoint wait window after reconnection.
Keep the timing defaults unless you need different autosave behavior or diagnostics show a responsiveness problem.

For full config and runtime key coverage, use [CLI.md](CLI.md).

## Logs And Device Reference Files

Log file:

- Installed copies store `AudioPilot.log` in `%LOCALAPPDATA%\AudioPilot`. Managed portable packages use `data/` under
  the extracted root. Flat portable or source builds use the app folder. If that folder is unwritable, logs use
  the [copy-specific fallback folder](#settings-file).
- Logs rotate before a write would exceed 5 MiB or when the active log is at least three UTC calendar days old. Up to
  five archives are retained in `backups/`. If a backup is locked and rotation is blocked, the active log stays within
  its size limit. Diagnostics shows failed write batches and an unavailable log folder. Archives last written more
  than 21 days ago are pruned at startup, on the first log write of each UTC day, and after size-based rotation.
- Settings backups use `backups/` beside [settings.json](#settings-file), with a separate five-file limit and no age
  limit.
  If rotation is interrupted, one additional `settings.json.bak.pending` recovery snapshot can remain. Recovery checks
  it first, and a later successful save folds it into the normal backups. Reset removes both kinds of settings backup.
  If another program locks the settings file itself, saving reports a failure; close that program and retry the save.
- Setting `LogLevel` to `None` stops logging and attempts to delete the active log and its backups. A file locked by
  another program can remain; close that program and apply `None` again to retry. Settings backups are unaffected.
- AudioPilot skips redirected log and backup folders during cleanup. A linked log file or a redirected folder can
  also prevent writing or rotating logs. Check **Diagnostics > System** for the last write result.

Optional device reference file:

- `DEVICES.txt`, in `%LOCALAPPDATA%\AudioPilot` for installed copies, or beside the active settings file for
  portable copies.

Generation is off by default. CLI config `generate-device-reference-file` accepts `false`, `true`, or `hashed`.
When enabled, generation runs as tracked background work using a fresh device inventory, including while the window is
hidden. A refresh or settings change queues generation; the file may appear shortly after that action completes.
Use this file to look up devices while writing scripts offline. For a one-time lookup, run
`AudioPilot.Cli.exe devices list output --json` or replace `output` with `input`. Editing the file has no effect
on settings. Plaintext lists names, endpoint IDs and any stable IDs supplied by Windows. Hashed mode replaces
both IDs with repeatable hashes and keeps names visible. You cannot use hashes as CLI selectors.

Switching to hashed mode removes the previous recognized plaintext export before refreshing the list.
Turning generation off removes the generated file. The CLI also removes obsolete exports with the desktop app
closed. Creating a new file requires the desktop app. If cleanup fails, a warning appears under the device reference
setting. AudioPilot also sends a tray notification if the main window is hidden. Close any program using the file,
then press `F5` in the main window to retry. The warning clears when cleanup succeeds.
Review a redacted diagnostic bundle before sharing it for support.

Privacy notes:

- Default logs try to avoid leaking raw sensitive identifiers when practical.
- CLI diagnostics can expose richer details when you explicitly request them.
- If you are sharing diagnostics publicly, prefer `--redact` and avoid `--show-paths` unless a maintainer asks for exact
  paths.

## Troubleshooting

### Window Stops Responding

After startup, AudioPilot checks the UI every two seconds while a window or menu is visible. Checks pause when
AudioPilot is hidden in the tray. A stall of about 20 seconds can open a recovery dialog in a separate process,
so it remains usable when the main window or tray menu is blocked. Short pauses, sleep and resume, update handoff,
shutdown, and debugger sessions do not trigger this automatic prompt.

Choose **Retry** to try opening the app again, or **Exit** to dismiss recovery and keep waiting. **Terminate and continue**
appears only when AudioPilot verifies the exact unresponsive owner. Force closing can lose unsaved changes and leave
a microphone muted; check its state afterward. Recovery never force closes the app automatically. The prompt closes
when the old process exits; an automatically opened prompt also closes if the original UI recovers. An automatic
prompt never restarts a process you exited or replaces an updater restart. Choose Retry or Terminate and continue
explicitly to start again. If opening recovery fails, AudioPilot retries a limited number of times while the stall persists.

When logging is enabled, `ui-stall-detected` and `ui-stall-recovered` record bounded timing information. No audio or
memory dump is captured. A system-wide or complete runtime stall can also stop the monitor; launching AudioPilot
again still offers the existing single-instance recovery checks.

### Unexpected Shutdown

If a fatal UI error occurs, AudioPilot stops accepting new actions and tries to restore any active microphone hold.
The error dialog tells you whether AudioPilot saved details to `AudioPilot.log`, file logging was disabled, or the
write could not be confirmed. After you close the dialog, AudioPilot shuts down. A sudden process or system failure
can prevent the dialog and log entry from appearing.

After restarting, check your microphone state. If you report the issue, include what you were doing and the
approximate time. Review log excerpts for private information before sharing them.

### Hotkey Does Nothing

1. Check for a conflict with another app.
2. Confirm the hotkey is saved.
3. Reopen the app from tray and verify the relevant hotkey is still assigned.
4. **Administrator / elevated windows (Windows UIPI):** When a window launched as Administrator (such as an elevated
   game, anti-cheat launcher, Task Manager, or elevated terminal) is focused, Windows blocks unelevated global hooks
   (push-to-talk, hold-to-mute, mouse/wheel shortcuts, hook fallbacks) and foreground-app volume control. Click a
   normal window, or only run AudioPilot elevated if you explicitly need hook delivery over admin windows.
5. **Controller / gamepad chord did not fire:** Confirm the controller is connected in XInput mode (Xbox or 3rd-party
   XInput controllers), as a Sony DualShock 4 / DualSense / DualSense Edge over USB or Bluetooth, or as a standard
   HID/DirectInput gamepad (including Nintendo Switch Pro and Joy-Con over Bluetooth). Nintendo Switch Pro over USB
   requires Nintendo's proprietary USB handshake before streaming HID reports, so use Bluetooth or a remapper such as
   Steam Input when wired. On DualSense and DualSense Edge over Bluetooth, AudioPilot automatically requests enhanced
   Bluetooth report mode (`0x31`) so the dedicated `Mute` button and DualSense Edge paddles (`L4`/`R4`/`L5`/`R5`) work;
   if a Bluetooth driver blocks that feature read, use USB or another chord. Standard Windows XInput has no back-paddle
   bits, so Xbox Elite and third-party XInput controllers that only expose paddles via hardware profiles must either
   use HID/DirectInput mode or map those paddles to a keyboard shortcut in the manufacturer's app. Controller hotkeys
   are also suspended on the Windows lock screen and UAC prompts.
6. **MIDI controller trigger or fader did not respond:** Confirm the MIDI port is visible in **Settings > MIDI
   controllers > Port filter > Detect MIDI ports** (or `AudioPilot.Cli.exe devices list midi`) and is not filtered out
   by **Only use MIDI ports** or **Ignore MIDI ports**. On older single-client Windows MIDI drivers (outside Windows 11
   Windows MIDI Services), a port already opened exclusively by a DAW is skipped cleanly and shown as busy in
   **Diagnostics > Automation > Shortcut registration**. Confirm the MIDI channel or `Any` matches what your
   controller sends, or use
   **Learn** to capture the exact message.

### Per-App Routing Or Bluetooth Quality Issues

1. **An app stays on the old device.** Start playback or a microphone test in the app and open
   [Check routing](#check-routing). Compare the active device with the app's Windows preference and its
   own device setting. Some apps only pick up a change when you restart playback or relaunch the app.
2. **Bluetooth audio sounds muffled during a call.** Some headsets switch to a lower-quality hands-free
   mode when their microphone is active. Try a separate microphone or stop input monitoring if it's in use.
3. **A virtual device is active but silent.** Check [Voicemeeter routing](#voicemeeter-routing) if you
   use it. Windows can expose a device that the running edition cannot mix.

### Update Defers Instead Of Restarting

1. Save or discard pending edits when auto-save is off.
2. Release any active push-to-talk, hold-to-mute, or microphone test/monitoring session.
3. Wait for any other Windows Installer (`msiexec`) operation to finish, then resume or approve the update again.

### Switch Fails

1. Confirm the target device is connected and active.
2. If it is wireless, wait for reconnect preflight to finish.
3. Verify the device is still in the configured cycle list.
4. Check `AudioPilot.log` or `AudioPilot.Cli.exe diagnostics status --json --redact`.

### Resume Or Hotplug Behavior Seems Stale

After wake, AudioPilot recovers audio state, re-registers hotkeys, and refreshes devices. Failure in one phase does not
block the others. A second sleep/wake cycle requests another recovery even if the earlier one is still running.

1. Wait briefly for recovery or refresh coalescing to finish.
2. Reopen the app from tray or run `AudioPilot.Cli.exe refresh`.
3. Retry the switch after recovery settles.

### Application Routine Does Not Trigger

1. Confirm the routine and its trigger are saved and the routine is enabled.
2. Verify the exact desktop path or packaged-app target, plus any window-title requirement for focus mode.
3. In launch mode, start the target app after saving the routine while AudioPilot is running. An app that was already
   running when monitoring began is not a new launch. Use a manual shortcut to apply the routine immediately.
4. Check **Only when…** requirements. A condition that fails when the trigger fires skips that run; satisfying it later
   does not rerun the routine by itself.
5. If using app-only routing, make sure the target app has a session for the requested output or input.
6. For [audio activity](AUDIO_ACTIVITY.md), check which process owns the stream. A helper process may need
   its own trigger. A muted stream may still be running.
7. Open [Recent activity](#recent-routine-activity) to see why the routine ran, skipped or restored audio.
   For issues across several routines, check [Diagnostics](#safe-diagnostics-for-a-bug-report) > **Automation**.

### Settings File Looks Wrong Or Missing

1. Open **Diagnostics > System > Settings > Open settings folder** to find the active location.
2. For managed portable packages, look in the extracted root's `data` folder. MSI copies use `%AppData%/AudioPilot` (or
   a command-line `AUDIOPILOT_DATA_FOLDER`); flat portable or source builds use the app directory.
   For a read-only copy, check the [portable fallback folder](#settings-file) on the same PC.
3. Back up the current file before editing anything.
4. Prefer UI or CLI reconfiguration before manual JSON edits.
5. If the file is unreadable, let the app attempt backup recovery first.

## Understanding And Repairing Audio Settings

Open **Settings > Maintenance > Diagnostics…**.

- **Overview > Explain audio state** lists active triggers, application routes, levels, mute changes,
  restoration policy, system mute, Deafen and microphone hold states. A change from 80% to
  20% with a 75% reduction means the routine reduced the original level by three quarters. These are
  AudioPilot's last applied values. Check the mixer for the current reading. Other apps can change it.
  Press **F5** to refresh the current view in **Explain audio state** or **Recent changes**.
  In **Check routing**, choose an app with an audio session to [compare devices and app preferences](#mixer-view).

  ![A routine triggered by input activity reduces Spotify from 80% to 20%](images/audio_state.png)

- **Overview > Recent changes** keeps up to 20 eligible changes for five minutes in memory. Review a
  manual device switch, playback route, output or app volume change, or playback mute toggle, then
  choose **Undo**. This includes volume and mute shortcuts for the output or foreground app and output
  mute from the tray. Repeated volume steps from the same source can combine into one entry.
  A group entry affects every listed session.
  If edits overlap, undo the newest one first. An older overlapping change stays hidden if the newer one
  cannot be restored. Refresh to check for additional eligible changes.
  The Output and Input switch lists also offer **Recent changes** in their right-click menus.
- Undo checks the target and applied value again. An unavailable device, closed session, changed level,
  input activity during a switch or safety limit can prevent restoration. Undo keeps playback
  muted if its level rose since you muted it. If you lowered the level, unmuting keeps the lower level.
  Check the mixer for partial results if a device or level changes during a group operation. Undo does
  not replay routines or change input mute. Sleep, reset and exit clear the list.
- **System > Settings > Review missing references…** checks saved devices and application targets.
  Save or discard pending edits first. If a device is only disconnected, reconnect it and check again.
  For a permanent replacement, select a saved target and review every affected setting before applying.
  One save updates all listed uses of that target. Remote, redirected and inaccessible paths can
  remain unverified. This does not rewrite Windows application routing preferences.

  ![Reviewing four uses of a disconnected headset before replacing it](images/reference_repair.png)

- **Automation > Controller details** shows controller and MIDI status. **F5** refreshes the status.
  If MIDI input failed, refreshing attempts to restart it once while it is still needed. After you
  choose **Detect MIDI ports**, refreshing also scans the ports again. **Start test** temporarily
  pauses AudioPilot shortcuts. Release the gamepad buttons or press a MIDI note or CC button to see
  the last input. Leaving the window ends the test.

See [CLI commands](CLI.md) for read-only checks with `audio explain`, `app explain --pid` and
`references check`. Use `--redact` before sharing output.

## Safe Diagnostics For A Bug Report

Open **Settings > Maintenance > Diagnostics…**. Use the four tabs or `Ctrl+1` through `Ctrl+4`. Switching tabs
keeps the same snapshot. Press `F5` to refresh it or `F1` for help.

![Diagnostics overview in the dark theme showing status links and a recent issue](images/diagnostics.png)

- **Overview** starts with audio state and recent changes, followed by suggestions.
  **Review setting** opens the relevant area without applying changes.
  Use the arrow beside a status to see details. Select a recent issue to open it in Activity.
- **Activity > Operations** shows up to 30 recent operations from this session. Combine search with **All**, **Issues**,
  **Routines**, **Device switches** or **Other**. These filters apply only to this view.
  Select an entry to read its redacted details. `Enter` moves focus to the details. **Copy operation** copies
  just that entry. **Review** appears for routine entries that still have a matching routine in the current list.
- **Activity > Live log** shows new messages at the current logging level. You can also open it from **System**.
  Search by text, time or level and filter by level and source. Scroll up to stop following new entries.
  **Pause** and minimizing Diagnostics freeze the display while new messages continue to arrive. The buffer
  holds up to 1,000 entries or 262,144 characters of text. When older entries expire, a selected source
  stays selected even if no matches remain. **Copy** copies selected rows or all matching rows when nothing
  is selected. The view redacts sensitive fields even when file redaction is off. Review copied text before
  sharing. **Clear** empties this view only. Leaving the live log stops collection and discards the buffer,
  search text and undo history. Neither action changes log files.
- **Automation** shows routine activity, the process monitor, shortcut registration, MIDI and gamepad status.
  Open Routines from here or go straight to the list of routines needing attention.
- **System** groups audio defaults, settings, logging, sleep recovery, app resources and build information.

`Ctrl+F` focuses Activity search or opens Find in the current section. Use the arrows in Find to move between matches.
Press `Enter` or `F3` to move forward, hold `Shift` to go backward and press `Esc` to close Find.
Automation search includes routine numbers and statuses, even for rows outside the visible list.
In Activity, press `Esc` in search to clear the query. Switch and mute entries include a `traceId` you can search for
in the logs when file logging is enabled.

Device switching and mute history includes normal hotkey, picker, and CLI paths; uncompleted switches can still have
recovery pending. Superseded requests are not reported as confirmed successes.
Direct CLI device selection uses the same log correlation as cycle commands. A routine that starts successfully while
application routing is pending shows **Waiting for app audio**, rather than completed.

Open **System** for cached audio defaults, their last sample time, and Windows role details.
**Refresh** beside the snapshot timestamp uses cached audio information. To read the current Windows defaults for
AudioPilot's output and input roles, choose **Check audio defaults** in that section. The check runs only when requested
and reports availability without switching devices or exposing their names. Different Windows roles can intentionally
use different devices.

The section also shows save outcomes, pending auto-save, storage location type, logging and redaction status, and the
last completed sleep/resume recovery. Check the file-write result separately from the dropped-message count.
**Open settings folder** and **Open logs folder** open the actual locations used by the running app. When those
locations are the same, a single **Open data folder** button is shown. Folder paths are not added to copied
diagnostics or support
bundles. The logs button is hidden when the logger has no file location.
The same section shows audio-worker state, queued entries, the active call's elapsed time,
and the last completed call. Queued entries can include canceled requests awaiting removal; their callers
have already been released. These values are collected on demand without starting the worker.

Version, app architecture, and snapshot time appear near the heading. Go to **System > App and build** for the recorded
revision, deployment type, build configuration, Windows, and .NET details. **Copy build info** copies those details;
**Open README.txt** opens the packaged reference, with the online user guide as a fallback. Pressing `F1` in the main
window, Quick Mixer, Device Picker, Diagnostics, About, and editors opens the online guide section for the current task.
**App resources** shows uptime, memory in MiB, handle/thread counts, and garbage-collection counts using the same
process snapshot as CLI diagnostics. Refresh also shows changes in memory and handles from the preceding sample.
Counters are sampled on open and **Refresh**, with no background polling or forced garbage collection. Cumulative
allocation is not retained memory or proof of a leak. Copy includes precise byte counts.
**Automation > Shortcut registration** shows the last registration attempt, gamepad host and MIDI host status
(open ports, skipped busy ports and active listeners). Registration does not test shortcut delivery.
Routine shortcuts use generic labels to keep custom names private.

**Automation > Routine activity** lists active and pending routines, conflicts, shortcut warnings, failed runs
and skipped runs. The tab count uses the same **Needs attention** rule as the full list. A routine counts once
for conflicts, shortcut warnings, failures or skips caused by invalid or unavailable requirements or targets.
Expected skips, such as an app not running, remain visible without increasing the count. Numbers refer to the order
in the main Routines list. Choose **Review** to open the matching
routine and its recent activity. The automatic routines status shows whether routines are configured, running
or paused, including the planned resume time for a timed pause.
Use **Refresh** to update the snapshot.

Choose **Automation > Test process monitor** to check temporary WMI subscriptions
and process start/stop event delivery. The test creates a temporary process without changing monitoring settings. Closing
Diagnostics or shutting down AudioPilot cancels it. If a native WMI call is still finishing after cancellation or a
timeout, a
new test reports that it is busy until cleanup finishes. Opening the section or refreshing the snapshot does not run
the test.

Use **Copy diagnostics** in the footer to copy the redacted snapshot, including all sections, unfiltered history,
and any completed audio-default or process-monitor check. It uses the displayed data. **Save support bundle…** exports
the same support-bundle format as the CLI. Review copied diagnostics and bundles before sharing.
The saved-bundle feedback identifies partial exports and distinguishes missing logs expected when logging is disabled.
If a diagnostic query fails, the bundle remains usable and its manifest lists `CollectionIssues`. Normal “no player”
results are not collection failures. Collection warnings also appear in CLI export output.

1. Describe what you expected and what happened instead.
2. Note whether the problem is switching, mixer behavior, listen monitoring, routines, or startup/tray behavior.
3. Prefer `AudioPilot.Cli.exe diagnostics export-bundle .\support-bundle.zip --json`; it is redacted by default and
   includes recent history, status, media state, config validation, sanitized app logs, and redacted updater logs when
   present. This is especially helpful for routine, updater, and media-hotkey issues because those paths include extra
   current-session diagnostics.
4. If you only need a quick snapshot, include `AudioPilot.Cli.exe status --json --redact` and
   `AudioPilot.Cli.exe diagnostics status --json --redact`.
5. Attach raw log excerpts only if you are comfortable sharing them, or rerun the bundle with `--include-sensitive` for
   private local troubleshooting.

If a maintainer needs exact machine-specific paths or identifiers, they can ask you to rerun diagnostics with less
redaction.

## CLI Summary

AudioPilot accepts CLI commands through `AudioPilot.Cli.exe`.

Behavior summary:

- With a running UI instance, commands are forwarded to that instance.
- Without a running UI instance, automation-safe commands run headlessly.
- UI-only commands such as `show`, `hide`, and `startup open` require a running UI host.
- CLI `show` and `hide` remain explicit actions for predictable scripts; the configured window hotkey is the toggle
  action.
- CLI `media play` and `media pause` request a specific playback state without showing overlays. They succeed without
  sending a command when the session already has that state, and report unsupported requests instead of toggling. Use
  `--json` and check `confirmed` when your automation needs observed playback state; a successful exit can also mean the
  player accepted the request without confirming its effect yet.

In PowerShell, use .\AudioPilot.Cli.exe from the app folder unless you added it to PATH.

Quick examples:

```powershell
AudioPilot.Cli.exe status --json
AudioPilot.Cli.exe media play --json
AudioPilot.Cli.exe media pause --json
AudioPilot.Cli.exe switch output
AudioPilot.Cli.exe switch input --reverse
AudioPilot.Cli.exe cycle test output --json
AudioPilot.Cli.exe diagnostics status --json --redact
AudioPilot.Cli.exe diagnostics export-bundle .\support-bundle.zip --json
AudioPilot.Cli.exe network list
```

Use [CLI.md](CLI.md) as the full command reference.

## Related Docs

- Landing page: [../README.md](../README.md)
- CLI reference: [CLI.md](CLI.md)
- Contributor workflow: [CONTRIBUTING.md](CONTRIBUTING.md)
