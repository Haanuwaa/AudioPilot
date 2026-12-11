# User Guide

This guide is for people who want to use AudioPilot day to day.

Use this page for setup, routines, settings, troubleshooting, and recovery. Use [CLI.md](CLI.md) for command-line
automation.

## Contents

- [Start here](#start-here)
- [Unsigned downloads and Windows warnings](#unsigned-downloads-and-windows-warnings)
- [MSI installation and command-line options](#msi-installation-and-command-line-options)
- [Everyday tasks](#everyday-tasks)
- [Tabs, mixers, media, and notifications](#how-the-app-is-organized)
- [Routines](#routines)
- [Common settings](#common-settings)
- [Update checks](#check-for-updates) and [installing an update](#install-an-update)
- [Hotkeys and actions](#hotkeys-and-actions)
- [Settings and data files](#settings-file)
- [Troubleshooting](#troubleshooting)
- [Safe diagnostics for a bug report](#safe-diagnostics-for-a-bug-report)

## Start Here

AudioPilot requires Windows 10 version 2004 or later and a CPU supported by .NET 11. On x86/x64, this includes SSE4.2
and POPCNT; older CPUs such as Intel Core 2 are not supported. Framework-dependent ZIPs require the matching .NET 11
Desktop Runtime. Self-contained ZIPs and MSIs include their runtime.

Open AudioPilot and choose the controls you need. These features can be set up independently:

- [Adjust the app you're using](#adjust-the-app-youre-using) with volume and mute hotkeys.
- [Set up push-to-talk or hold-to-mute](#set-up-push-to-talk-or-hold-to-mute) for microphone control.
- [Build a routine](#build-a-routine-for-a-game-or-app) to apply audio settings automatically.
- [Switch between speakers and a headset](#switch-between-speakers-and-a-headset) with an ordered device list.
- [Test speakers, headphones, or a microphone](#test-speakers-headphones-or-a-microphone) before using them.

Choose just one task to start, save any settings you change, and try it. Volume and microphone hotkeys do not require
device-switch lists.

## Unsigned Downloads And Windows Warnings

AudioPilot does not yet have a publicly trusted signing identity. Stable updater packages use a pinned self-signed
publisher; ordinary developer builds may be unsigned. Self-signing lets the updater verify its exact publisher but
does not establish Windows reputation. Do not install the certificate into Trusted Root. Windows may identify the
publisher as unknown or display a SmartScreen warning. Download from the
[official GitHub releases](https://github.com/Haanuwaa/AudioPilot/releases).

After verifying the source, you can remove Windows' downloaded-file mark:

1. Right-click the downloaded ZIP or MSI in File Explorer and open **Properties**.
2. On **General**, select **Unblock** if it appears, then **Apply** or **OK**. If it is absent, skip this step.
3. For a ZIP, do this **before extracting**, then extract the entire archive. If you already extracted a blocked ZIP,
   unblock the archive and extract it again into a fresh folder. Keep the app's companion files together.

PowerShell's
[Unblock-File](https://learn.microsoft.com/en-us/powershell/module/microsoft.powershell.utility/unblock-file)
performs the same operation. Unblocking does not sign the app or establish that it is safe.

If SmartScreen shows **Windows protected your PC** for an unrecognized app, **More info > Run anyway** may be available.
Proceed only if you trust the source and intended download. Unblocking and
[SmartScreen reputation](https://learn.microsoft.com/en-us/windows/apps/package-and-deploy/smartscreen-reputation)
are separate checks.
[Smart App
Control](https://support.microsoft.com/en-us/windows/security/threat-malware-protection/smart-app-control-frequently-asked-questions)
or organization policies can still block an unsigned or self-signed app; a Run anyway option is not guaranteed.
If Windows reports **Access denied** before the app opens on a managed PC, inspect application-control events or your
endpoint-security product's block history. Local administrator membership does not rule out a policy block.

To check download integrity, compare its SHA-256 hash with the matching filename in the release's `SHA256SUMS.txt`:

```powershell
Get-FileHash .\AudioPilot-1.0.0-x64.msi -Algorithm SHA256
```

Use your actual downloaded filename. A matching hash confirms it matches the published file; checksums and GitHub
build attestations are not Windows publisher signatures.

## MSI Installation And Command-Line Options

The x86, x64, and ARM64 MSI packages install for the current Windows user and include the .NET runtime. Use the package
matching your Windows architecture; use a ZIP package for a portable installation. Run setup as the Windows
account that will use AudioPilot, not as SYSTEM or another administrator account.

The default install location is `%LOCALAPPDATA%\AudioPilot`. Settings, routines, and settings backups are stored
under `%APPDATA%\AudioPilot`. Logs, log backups, generated device references, window placement, and update-notification
history use `%LOCALAPPDATA%\AudioPilot`. Close AudioPilot before an upgrade. Normal uninstall preserves this saved data.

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

Use this when you regularly move between two or more playback devices during work, gaming, or calls.

1. On **Output**, add the playback devices you actually use to **Output Switch Order**.
2. Remove devices you do not want to rotate through.
3. Drag devices into order, or use the **Move up** and **Move down** arrow buttons. Ctrl-click or Shift-click to select
   several devices and drag them together. Hold near the top or bottom of the list to scroll; press Escape to cancel.
4. Assign an output switch hotkey. If useful, also assign a previous-device shortcut in Settings.
5. Save settings, minimize to tray, and test the cycle order twice.

Use the same steps on **Input** to cycle microphones.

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
3. If monitoring should always go to a specific playback device, set **Listen through**.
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

Configured hotkeys, routine triggers, and enabled overlay feedback work before you open the main window. Hiding the
window does not stop them. Use **Exit** in the tray menu to stop AudioPilot. Under **Settings > App behavior**, you can
also configure whether the **Close button (`X`)** exits AudioPilot or hides it to the system tray, whether the
**Minimize button (`_`)** hides to the tray or minimizes to the taskbar, and choose separate **Tray left-click**
(default: showing/hiding the window), **Tray double-click** (default: none, so single-click opens instantly; setting a
distinct double-click action defers single-click briefly so it does not flash), and **Tray middle-click** (default:
none) — each configurable to open the quick volume mixer, open the device picker, show/hide AudioPilot, switch output or
input devices, mute/unmute sound or microphone, toggle deafen, or do nothing. Under
**Settings > Overlay**, you can also toggle **Show overlays when devices connect or disconnect** and pick which
**Monitor** displays overlays on multi-monitor setups.

The tray menu includes **Quick mixer**, **Device picker**, and a **Windows audio settings** submenu for Sound settings,
Windows volume mixer, microphone permissions, and **Open Bluetooth settings** for pairing or managing devices in
Windows.
Right-click an Output or Input switch-order device for
**Open Windows device settings**. Older Windows versions open the general Sound page instead.

After AudioPilot has run once, its taskbar Jump List offers **Open device picker**, **Open quick mixer**, and
**Open routines**. These tasks open the requested view in the existing instance or start AudioPilot when needed.
Portable builds use an isolated path-scoped shell identity so their Jump List stays separate from any installed copy
without writing Start Menu shortcuts or registry keys.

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
Most control explanations are also available when you tab to the control; press a key or move focus
to dismiss the explanation. Screen readers can read those explanations through each control's help text.

Background save, recovery, and unavailable-shortcut warnings notify once while the problem remains unresolved.
Successful recovery allows a notification for a new failure. Working shortcut fallbacks do not notify.
Opening a tray notification brings up AudioPilot at its current tab.

### Output And Input Tabs

These tabs control the ordered cycle lists used by output and input switching.

Use the expand button beside the switch order heading or choose **Open full list…** from the list's context menu.
Double-clicking a device opens the full list with that device selected. The full list lets you search devices, check
connectivity and Windows default roles, or choose **Add devices…** to browse devices that can be added. If two saved
entries
resolve to the same connected device, the full list marks the duplicate. To drag rows or use **Move**, clear search and
return to the full configured order. Changes follow the same save and auto-save rules as the compact list.
Select a connected device for **Test…** or **Set as default**. Testing opens its existing controls in the main window;
setting the default uses your configured Windows roles. Unknown or duplicate device entries cannot perform these
actions.
At either end of a compact list, the mouse wheel continues scrolling the page.

![Full output switch-order window with search, sorting, Windows default roles, and selected-device details](images/device_manager.png)

- Top-to-bottom order is the switch order.
- Save these lists to use them in the quick device picker. Cycling hotkeys are optional, and the picker can use a
list with
  just one device.
- **Enabled** immediately enables or disables the saved next and previous device shortcuts for that tab. Save the choice
  to keep it after restarting, unless auto-save is on.
- Next device shortcuts move forward through the list.
- Previous device shortcuts move backward through the same list.
- If a configured device is disconnected, switching fails or skips safely and records diagnostics.

Right-click an individual row for actions that apply specifically to that device:

- **Test output** plays a short four-note chime directly through that endpoint: left, right, then both channels on
  stereo devices, or one channel on mono devices. It does not change the Windows default device, endpoint volume, or
  AudioPilot's Windows Volume Mixer level. If the tested device or AudioPilot itself is muted or set to 0% in the
  Windows Volume Mixer, AudioPilot reports that so you can unmute or raise it.
- **Test microphone** opens an inline level panel. Audio remains local, is never written to a recording file, and is
  retained only briefly in memory when live monitoring is enabled.
- **Set as default output/input** performs a persistent, role-aware switch using the same switching pipeline as the rest
  of AudioPilot.
- **Set volume & balance…** (output devices) configures an optional maximum volume cap (1% to 100%) and optional L/R
  balance (-100% left to +100% right, applied to stereo and 4.0 / 5.1 / 7.1 surround playback endpoints; mono and
  unsupported channel layouts show an unavailable note). AudioPilot enforces both during device switches, volume
  shortcuts, mixer adjustments, routines, hotplug reconnects, and CLI volume commands.

Microphone monitoring starts off the first time. Use headphones before enabling **Hear myself**, because speakers can
create loud feedback. For later tests in the same AudioPilot session, the app remembers the last Hear myself
choice, monitor output, and monitor volume without writing those test preferences to settings. If the selected monitor
output is unavailable, the test shows the meter and waits for you to choose an output and enable **Hear myself**.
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
The device picker and quick mixer keep their independent pin, Always on top and pinned-layout state in
`quick-panel-layouts.json` alongside that file. It is separate from settings auto-save and does not open panels at startup.
An unwritable portable data folder uses the normal fallback location.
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

### Quick mixer

Open **Quick mixer** from the system tray menu, a configured tray click action, the Windows taskbar Jump List, or its
global shortcut.
You can assign its global shortcut under **Settings > Global shortcuts > App**. The shortcut toggles an unpinned
flyout. The Jump List opens or activates it without showing the main window.
Use **Output** or **Input** to adjust the current device and individual apps without opening the main window.
The device row also shows the device name. The headphones button toggles **Deafen**, which mutes the Windows
default-role output and input devices. Apps routed to other devices may still play or record.

Press Ctrl+F and type part of an app name to filter the list to matching apps. Enter selects the next match, Down moves
into the list, and Escape closes search and shows every row again.
On **Output**, open **⋯ > Sort apps** to switch from **Name (A–Z)** to **Playing first**. The menu shows the current
sort beside **Sort apps**. Playing apps move up after the mixer detects their audio, with brief pauses counted as
part of playback. Ordering waits during edits, group selection, and while the pointer rests on an app row. Pinning or
unpinning is different: the app moves immediately and stays selected so you can see where it went. Hover an app
and click its pin, press P on a focused app row, or right-click it (Shift+F10) to **Pin app** or **Unpin app**.
Pins are shared across both tabs and remembered with your sort choice. Pinned apps stay above other apps whenever
they have an audio session. The device and System Sounds controls stay at the top, separated from apps by a divider.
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
Input meters can remain active in muted gray while muted so you can still tell the microphone is picking up sound.
The bar rises instantly and falls smoothly, and the thin peak marker holds for about a third of a second.
A dimmed bar means the signal could not be read reliably; hover it to see why. Some exclusive-mode streams can show
this state.
Some Input sliders share the microphone level with other apps.

Use Up and Down to move between rows. On a focused row, Left and Right change its volume by 1% (Shift for 5%), and
Space or M toggles mute. Tab still reaches each row's slider and buttons; Up and Down on a slider also move between
rows. Ctrl+Tab changes Output/Input,
F5 refreshes, and Esc closes. Device and session changes also refresh automatically. The flyout closes
when focus moves to another window. Use the pin button or Ctrl+P to keep it open while switching apps.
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
Peak polling stops while the mixer is hidden, minimized or closed.

### Mixer View

Use the mixer when switching devices is not enough and you need to rebalance active apps.

![Playback mixer showing active output and microphone devices with individual application levels](images/volume_mixer.png)

- It shows one row per process with active or idle audio sessions.
- Output and input volume controls show the device they affect. Hover the device name for its Windows default role.
- Long mixers scroll within the available window space. The wheel reaches the mixer before scrolling its rows,
  and returns to the page when you scroll above its first row. Output and Input remember their positions separately.
- Supplied app names keep their spelling and capitalization. Executable-name fallbacks remove `.exe`, explicit
  architecture suffixes, and compound build suffixes such as `-Win64-Shipping`; product numbers and edition labels stay.
- Each process slider controls all of its sessions across output devices, or input devices in the recording mixer.
  Expired sessions are ignored. The row displays active sessions when present, otherwise idle sessions: it shows their
  highest volume and is marked muted when all of those sessions are muted. Idle sessions left on other devices do not
  hide the mute indicator for active playback.
- It works well after a device switch when you want to rebalance a game, browser, music app, or voice app.
- The percentage remains visible beside each slider. Click its speaker icon (microphone in Recording Mixer), right-click
  its knob, or focus the slider and press Space to toggle mute. The icon changes when muted, and the knob turns red.
  Screen readers also receive the mute state.
- Recording sliders can change input volume for other apps sharing that device. AudioPilot does not remember
  and automatically reapply per-app recording volumes when new sessions appear; deliberate slider changes still apply.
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

Expand an application's chevron to choose its **Preferred output** or its **Preferred input** in Recording Mixer.
The details also show where Windows reports active audio sessions. **Windows default** clears the application's
preference. Choices come from the active devices for that direction, regardless of switch order. Some apps need to
restart audio before their streams move. The mixer distinguishes mixed preferences, unavailable devices, and incomplete
discovery.

A manual change accepted by Windows takes precedence over an active routine's routing for that direction until the
next routine activation. The mixer rechecks device choices when a routing target disappears, when devices or AudioPilot's
routing change, and when you return to the window. **Refresh** rereads open details, and **Retry** is available when
the read is incomplete or fails.

The CLI supports the same preferences with `app route get|set|clear output|input`, targeting one `--pid` or an
unambiguous `--process` name. Use `set` with `--device` or `--device-id`; `clear` restores **Windows default**.
These commands also work when the main app is closed. See [application audio commands](CLI.md#app) for examples
and confirmation details. Playback grouping remains a GUI interaction.
Use `app list --input --json` to discover recording process IDs without reading or changing input levels.

To adjust playback apps together, click their names (which opens selection checkboxes automatically), **Ctrl-click**
them, or use **Select apps** in the Applications header, then move a selected slider. Clicking the last selected app
again unselects it and exits selection mode; each app's chevron opens device routing. Their volume differences are
preserved, with each slider limited to 0-100%. **Clear** or Escape ends selection; moving an unselected slider adjusts
it alone. Master, microphone, and recording sliders are excluded from grouping. Clicking a selected app's mute button
mutes or unmutes all selected apps to the clicked app's new state. The same applies to right-clicking its slider knob
or pressing Space on its slider. **Done** hides the checkboxes while retaining the group.
Selection is temporary and clears when switching tabs or hiding the mixer.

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

### Media Controls

Media track details depend on the browser or player sharing a media session with Windows.
If an app or a private browsing mode does not expose one, AudioPilot cannot display its track metadata.
The overlay shows the title and artist as soon as they are available. If Windows provides cover art, it loads in the
background and appears to the left of the centered text.
**Show current track** displays **No media session detected** when it cannot obtain a session,
or **Track information unavailable** when a session is readable but lacks track details.
Neither message means that no audio is playing. Windows may have no session for a playing browser tab.
Next/previous and play/pause also show **No media session detected** after a successful command dispatch
when no session context is readable; this does not confirm that the player handled the command.
If this suddenly happens in a browser, fully restarting the browser and resuming playback can restore its Windows media
registration.
Hotkeys and overlay feedback remain available when AudioPilot starts in the tray, before you open its main window.

Browsers choose which tab they expose to Windows media controls. When several tabs are playing, a muted tab can still be
selected: Windows' media-control API does not expose tab mute state or every browser tab. AudioPilot cannot redirect
commands to a tab the browser does not expose. In Firefox-based browsers, try pausing and resuming the desired tab;
picture-in-picture or fullscreen playback can take priority. Twitch's theatre mode is not fullscreen.

For next/previous track actions, "loading" means metadata or confirmation is still pending. "Unchanged" means AudioPilot
did not observe a confirmed track change within its recovery window. When track details are missing after recovery, the
overlay reports **Track information unavailable** instead of claiming the track is unchanged.

**Seek Forward** and **Seek Backward** move within the selected track or video by the **Seek Step** set in Settings
under **Seek** in the Global shortcuts section. Seek, Output volume, and Input volume start expanded when their
hotkeys are configured and collapsed when empty. You can expand or collapse each section yourself; editing or clearing
a binding keeps it open.

Enter a duration from 0.1 seconds to 60 minutes, in tenths of a second. Plain numbers mean seconds. Use `0.1s`,
`100ms`, `1.5s`, or longer forms such as `1m30s` and `1:30`. Settings accepts a decimal comma or point.

After the player accepts a seek, the overlay shows the track and artist with the estimated starting position and
requested destination below them, such as `1:24 → 1:34` or `1:24.0 → 1:24.5 (+0.5s)`. Missing track metadata does not
prevent the times from being shown. **Waiting for player position** means the timeline has not caught up with previous
accepted seeks.

Seeking is limited to the player’s available range; some live streams and browser sessions do not support it. AudioPilot
shows **Seeking unavailable** when the player does not expose seeking support and **Player timeline unavailable** when
it exposes no usable position range. These hotkeys work across windows and displays; the browser does not need focus. A
browser can stop reporting its timeline after a seek even while playback continues. Try pausing and resuming the video
or reloading its tab to restore that data. AudioPilot resumes seeking when a valid timeline returns; it does not guess a
position, seek another player, or send arrow keys to the foreground app.

### Tray Notifications

Tray warnings report automatic-save failures and incomplete audio or hotkey recovery after sleep. Open the warning to
open AudioPilot and review the problem.
Repeated warnings are limited; normal playback, volume changes, and successful routines continue to use their existing
overlay feedback.

Scheduled routines can also show an optional reminder: enable **Notify me 1 minute before** in the routine editor's
Schedule section and save the routine. It is off by default.
AudioPilot must be running and awake; reminders missed during sleep or shutdown are not replayed. Routines due together
share a notification. Open it to bring up AudioPilot, then select Routines to review the schedule.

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

This example uses a headset and microphone while Steam Big Picture is active, then restores the previous audio setup
when it closes. Its hotkey and tray entry can also run it manually.

![Routine editor with headset targets, a Steam Big Picture trigger, and restore-on-exit enabled](images/routine_editor.png)

### Routine Trigger Modes

Automatic triggers, shortcuts, and tray entries are optional. A routine with none can still be saved and run with
**Run now** or `routine run` in the CLI. Conditions and action validation still apply.

- `Application`: runs when AudioPilot detects a matching desktop app or packaged app launching, or when a matching
  application window gains focus if you choose the focus mode. A focus activation ends when focus moves to another
  app or its title stops matching; a launch activation ends when the process exits. Title matching also updates
  when the already-focused window changes its title, such as when switching browser tabs. Rapid focus changes use
  the latest focused window rather than replaying earlier windows.
- `Application` → `When application exits`: runs once after the last matching instance closes. An app already absent
  when AudioPilot starts, or when you add the trigger, does not count as an exit. Existing launch-trigger restoration
  finishes before exit actions run. Pausing automatic routines discards pending exits; resuming establishes a fresh
  baseline without replaying exits that happened while paused. If process identity cannot be read reliably, AudioPilot
  retries briefly and skips an unverified exit.
- `Steam Big Picture`: stays active while Steam Big Picture is open.
- `Device availability`: watches one output or input device becoming available, unavailable, or either. This means
  Windows reports an active audio endpoint; a Bluetooth radio connection alone may not be enough. Opening AudioPilot
  or editing the trigger establishes its starting state and does not fire a connection event. Matching uses the saved
  device ID or stable ID; another device with the same name does not count.
- `Device change`: runs after AudioPilot finishes a hotplug or default-device refresh.
- `AudioPilot startup`: runs once after AudioPilot finishes starting.
- `Windows lock`: runs when you lock Windows (for example, `Win+L`). Useful for muting microphones or switching audio
  when stepping away.
- `Windows unlock`: runs when you unlock your Windows session, including after sleep.
- `System resume`: runs after Windows resumes and AudioPilot finishes audio recovery. It does not wake the computer.
- `Scheduled`: runs at a specific time daily or on selected weekdays. See [schedule timing](#schedule-timing) below.
- `Network`: runs when your PC connects to or disconnects from a network (supports Ethernet, WiFi, VPN). You can choose
  to trigger on connect, disconnect, or both.
  Both mode reacts when the named network is added or removed, even if another network remains connected. Disconnect
  can watch one named network too. Leave its network name blank to run only when all connected networks disappear.
  Names match exactly, including letter case; `Office` and `office` are different networks. The same rule applies to
  network requirements.

#### Schedule Timing

Schedules use the time and time zone saved with the trigger, at minute precision. New triggers and time-window
conditions start from the **Schedule time zone** selected in **Settings > App behavior** (or CLI
`config set schedule-timezone`), defaulting to **Automatic** (following the current Windows time zone) unless you pick
a specific time zone manually; you can also change the time zone directly on any scheduled trigger or time-window
condition. Editing a scheduled routine preserves its saved zone. Hover the zone label for its full Windows name and ID.

The selected routine's details show its next scheduled trigger, time zone, and whether automatic routines are paused
or the routine is disabled. This shares the calculation used by `routine next`; requirements still decide whether
actions run. An explicitly invalid or unavailable time zone remains a validation error and never falls back to the
local zone. Missing time zones in older settings use the local zone.

The editor follows the Windows system-tray clock format, including 12/24-hour format, hour padding, and whether seconds
are shown. Regional format changes update an open editor without changing the selected time. A delayed timer or resume
catches up once, repeated clock intervals do not duplicate an occurrence, and a time inside a daylight-saving gap runs
at the first valid local instant.

#### Lock, Unlock, And Resume Timing

These triggers require AudioPilot to be running. A routine configured for both unlock and resume runs once during the
same wake/unlock cycle. AudioPilot briefly waits for target devices to reappear, then uses its normal
switching/reconnect path.

Another suspend, session lock, or shutdown cancels pending unlock/resume work, and unlocking cancels any pending
`Windows lock` work so lock routines never run after you return. Changed or disabled routines are checked again before
execution. These events do not hold a routine active or restore audio automatically.

### Multiple Automatic Triggers

Any matching trigger can activate a routine. Add up to 16 automatic triggers; they share the same actions and
[conditions](#routine-conditions). They do not all have to match.

Application launch/focus and Steam Big Picture triggers remain active until their matching state ends. If another
trigger activates the same routine in the meantime, AudioPilot keeps the original activation instead of applying its
actions again. With restoration enabled, audio restores only after the last active stateful trigger ends. For example,
a routine watching a game launch and Steam Big Picture remains active until both close.

Application exits, schedules, network transitions, startup, unlock/resume, and device changes are one-time events.
They do not hold a routine active, and are skipped while that routine is already active. Two schedules at the same
instant run it once. A manual hotkey, tray command, or CLI run can still explicitly reapply the actions.

### Routine Conditions

Every selected condition must pass before actions run, including hotkey, tray, and CLI runs. A failed check skips the
routine without reconnecting devices, switching audio, or changing levels; the last-run status explains why.

Application fields in the editor show a resolved name for desktop paths and packaged app IDs, including the running-app
requirement. These labels identify the configured app; **Check routine** checks whether the requirement currently
passes.

Expand **Only when… (all must pass)** to require a day/time window; a device to be **Available**, **Unavailable**, or
the **Current default**; an application to be **Running** or **Not running**; and/or a network to be **Connected** or
**Not connected**. Leave unused requirements blank or disabled. Current-default checks use AudioPilot's configured
Output/Input detection role and match the endpoint ID first, then a unique stable ID, without guessing by name.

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

For example, combine a game-launch trigger with a headset-availability requirement to switch only when that headset
is ready. Add a device-availability trigger too if connecting the headset should run the actions, and require the game
to be running so connecting it while the game is closed does nothing. Use a second available device as a condition on
a disconnect trigger when you want to switch only if the replacement is ready. To keep a dock from taking over while
your headset is connected, require that headset to be **Unavailable**. An unreadable or ambiguous device identity
skips the routine; it does not count as unavailable.

### Output, Input, and Communications Devices

With **System defaults** routing, the output and input devices set the normal Windows defaults (Console and
Multimedia roles). **Communications devices** independently selects the **Output device** and **Input device**
defaults for calls. Leave a target empty or choose **Leave unchanged** to preserve its roles. These routine targets
are explicit and do not inherit the global device-cycle role checkboxes.

For example, select speakers for normal output and a headset for communications output and input. Calling apps
must follow Windows communications defaults; an app with its own fixed device selection may ignore them.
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

The target app must already be running. If it is closed, the routine skips without changing devices or volume levels.
AudioPilot does not launch it or switch system defaults as a fallback. When targeting an application, you can configure
per-app playback volume and mute separately from system/device volume, microphone level, and input monitoring.

When an Application launch trigger routes that same app, each independently launched instance receives its routes.
Child processes stay with their existing process tree. Additional instances do not reapply device-wide volume or mute
actions. With restoration enabled, routes remain owned until the routine's last active stateful trigger ends.
If Windows can see a running process but cannot read its identity, AudioPilot keeps the current routing and waits for
verification before applying new routes.

Existing application-routing routines retain their original app as the action target. Changing the automatic trigger
later does not change that target.

The routine details panel warns about competing device targets, volume levels, and mute actions for matching triggers,
including device availability. These warnings are advisory: they do not block saving or prove that every possible
runtime overlap has been detected.

### Routine Volume, Mute, And Monitoring Actions

In **Volume, mute & monitoring**, output and microphone each offer **Leave unchanged**, **Mute**, and **Unmute**, plus
optional **Input monitoring** (**Leave unchanged**, **Enable**, or **Disable** for Windows "Listen to this device" using
the configured monitor output). Per-app routines also expose **Set application volume** and **Application mute** for the
target app's playback mixer sessions; if the app has no playback session yet, the GUI waits until audio starts and
restores prior session values on stateful deactivation unless modified externally.

Any routine—both system-default and per-app—also supports **Per-app volume & mute rules** (up to 16 rules per routine,
`AppAudioRules` in `settings.json`). Each rule targets a running app's playback sessions with a volume percentage and/or
mute action (for example, dropping Spotify to 20% and muting a browser when a game launches). Rules avoid being
overwritten by **Preserve audio levels** on the same switch; for active stateful routines, AudioPilot also watches for
new playback sessions so idle or newly launched target apps are adjusted as soon as they start playing (without
overriding manual user adjustments on already-handled sessions), and restores prior session volume and mute state on
stateful deactivation unless changed externally.

System/device volume and mute actions affect the selected endpoint, or the current default if no endpoint is selected.
Volume targets accept 0 to 100 with at most one decimal place, such as `12.5` or `12,5`. You can create a mute-only or
monitoring-only routine without selecting a device or volume level.

Mute preserves the level. Volume targets preserve mute state, including at zero; select **Unmute** explicitly if a
routine should make a muted device audible. Levels apply before mute actions.

Microphone mute actions are skipped while push-to-talk or hold-to-mute controls the microphone. Unmute is blocked
while deafen is active. Other routine actions can still complete; the overlay and execution history explain the
blocked action. These actions are not queued for later.

For stateful automatic triggers, **Restore previous audio** also restores a mute action after the final active trigger
ends. Restoration belongs to the endpoint that was changed. A newer endpoint notification, including a manual mute or
volume change, cancels that mute restoration. A newer routine activation or active microphone control can also prevent
restoration. See [manual activation behavior](#tray-behavior-for-routines) for hotkey, tray, and CLI runs.

Explicit volume actions restore the level on the endpoint they changed, even if a different endpoint becomes the
Windows default. A later volume change, including changing away and back, prevents that restoration.

### Restore-On-Deactivate

Enable **Restore previous audio when this routine deactivates** for temporary setups, such as using a headset while
a game runs or a couch setup while Steam Big Picture is open. Application launch/focus and Steam Big Picture triggers
support this; restoration waits for the [last active trigger to end](#multiple-automatic-triggers).

Restoration covers affected default devices, endpoint levels, mute states, per-app audio adjustments, and input
monitoring state, respecting newer changes as described under [device targets](#output-input-and-communications-devices)
and [volume, mute, and monitoring actions](#routine-volume-mute-and-monitoring-actions).

For application routing, restoration clears the selected target app's routes so it follows current system defaults,
unless another routine or a newer manual run owns those routes. The trigger app and routed app can differ. For manual
runs, see [manual activation behavior](#tray-behavior-for-routines).

### Packaged Apps

Application routines support both normal desktop `.exe` targets and packaged apps such as Microsoft Store or MSIX-style
apps.

Packaged apps do not use a normal file path picker. Use the packaged-app picker flow when the target is not a plain
desktop executable.

Search the picker by app name or app ID. **Ctrl+F** returns to search, **Down Arrow** moves into the results, **Enter**
selects the highlighted app, **F5** refreshes the installed-app list, and **Escape** cancels. Hover a shortened app name
to read it in full. An empty search result is distinguished from an empty installed-app list; Refresh keeps your search
and retains the selected app if it is still available.

### Tray Behavior For Routines

Use **Manual shortcuts** to assign a hotkey, enable **Show this routine in the tray menu**, or both. Automatic triggers
are optional, so a routine can be tray-only. Right-click AudioPilot's notification-area icon to find enabled tray
routines.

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

Under **When it runs**, expand **Cycle routines with one shortcut** and enter the same **Shortcut cycle group** for the
routines you want to cycle. Selecting an existing group fills in its hotkey. Changing that hotkey in the editor updates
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

On resume, AudioPilot checks current application, foreground-window, Steam Big Picture, and connected-network state.
It skips past scheduled occurrences and unlock/resume events observed while paused. Device availability monitoring
continues observing changes during the pause; old transition events are not replayed.

### Edit And Organize Routines

The editor organizes fields into three sections: **Actions**, **Triggers & shortcuts**, and **Conditions**, alongside a
live **Routine preview** (`WHEN` / `ONLY IF` / `THEN`) and clickable **Needs attention** links for any validation issues.
New routines also offer dismissible **Quick start** templates (*Gaming headset*, *Work / calls*, *Night volume cap*,
*Per-app routing*) and **Capture current setup** to pre-fill active devices and levels. Routine names can contain up to
64 characters.

Choose **Add trigger** to edit a trigger inline inside the editor, select its type, configure it, and confirm **Add
trigger**. Each confirmed row has **Edit** and **Remove**. Optional automatic trigger delay (`0` to `60` seconds, with
`0`, `2`, `5`, and `10` second presets) delays automatic activation only and cancels if the trigger deactivates first.
Triggers take effect after choosing **Add routine** or **Update routine**. Use **Reset** to restore fields back to how
the editor opened; **Cancel**, Escape, or closing the editor prompts before discarding unsaved edits.

Under **Actions**, enable **Play a sound after applying** to hear a short cue when this routine successfully changes
audio. It is off by default and follows **Play app sounds**, output mute, and Deafen. It works for automatic triggers,
**Run now**, tray entries, and routine shortcuts. Checks, CLI runs, skipped runs, and restoring previous audio are
silent.

Choose **Check routine** to inspect the current edited routine without saving or changing audio, or **Test run** to
apply its actions immediately without saving. Edits invalidate a displayed check result.

Selected device targets remain selected if they become unavailable, with a notice below the selector. Editing another
field will not remove them; choose **Leave unchanged** to remove a target. Volume-only routines can be saved without a
device currently connected. Switching to per-app routing automatically clears communications targets and shows a notice.

Network triggers and conditions let you select an available network or type a name. Names match exactly, including
case. The circular-arrow button refreshes the shared network list without clearing saved names. If Windows denies
Wi-Fi scanning, the editor explains the location privacy settings to check. Connected network profiles remain
available, and you can still type a name.

Drag routines in the saved list to reorder them. Ctrl-click or Shift-click to select a group and move it together.
A line shows where the group will land; hold near a list edge to scroll, or press Escape to cancel. The **Move up** and
**Move down** buttons and **Alt+Up**/**Alt+Down** also move one selected item. Save afterward unless auto-save is
enabled.
Reordering does not run a routine or change audio.

Select a routine to see its actions, conditions, triggers, and restoration options in the details card. Hover truncated
names, trigger summaries, or last-run statuses to read them in full. Scheduled triggers show their saved time zone and
reminder setting.

Use the expand button beside **Saved routines** or choose **Open full list…** from the context menu to search by name,
shortcut, or trigger. The expanded view shows routine details, the next scheduled trigger, and the last result from the
current session. Double-click a routine to edit it.
The details pane also offers **Check routine** and **Run now**, using the selected draft and the same safeguards as
the main window. Changing the routine invalidates its check result.

Choose **Run now** in an enabled routine's details to try it once. This uses current edits, including unsaved changes,
and checks its conditions. Save your routines to keep those edits and apply them to shortcuts and automatic triggers.

## Common Settings

### Interface Language

Choose **Language / Idioma** near the top of Settings. Options are **System default**, **English**, and **Español**.
The interface changes immediately. Use **Apply settings** to remember the choice, or let enabled auto-save save it.
Changing language preserves pending edits, scrolling, device selection, and operations already in progress.
You can also save the choice with `AudioPilot.Cli.exe config set language es`. It accepts `System`, `en`, or `es`,
case-insensitively. The system choice is saved as `"System"` in `App.Language`.

Spanish is available throughout Settings, the device picker, routine editors and full lists, the mixers,
Diagnostics, the tray, and the updater. Device, application, routine, and track names keep their original spelling.
Windows dialogs use Windows' display language. Technical reports and some detailed error messages can still
contain English. Interface language does not change numeric input or Windows' regional formats.

Hover help remains available on disabled controls. Slider values and truncated names
also remain readable; hovering does not enable a control or change its value.

### Device Startup Warnings

Under **Settings > Startup**, enable **Hide device startup warnings** to skip startup dialog warnings about
disconnected devices in your output and input switch orders. Use **Apply settings** or auto-save to keep the choice.
Other startup warnings still appear.

### Preserve Audio Levels

Find this option under **Settings > Device Switching > Preserve audio levels**.

- Enabled by default. Turn it off to use each selected device's existing volume levels.
- When enabled, AudioPilot captures current output mixer and session volumes before an output switch.
- After the switch, it applies those levels to sessions on the newly selected output device.
- This helps keep app volumes more consistent when moving between playback devices.
- Input switching preserves the volume of the selected input device, even when no playback device is available.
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
- Windows can disable this registry-based launch independently. If it does not start, check **Settings > Apps >
  Startup** or Task Manager's **Startup apps** and enable AudioPilot there. AudioPilot's checkbox and CLI status check
  its registration; they do not inspect Windows' separate approval state.
- To try starting sooner after sign-in, enable **Settings > Startup > Task Scheduler for startup**, then apply
  settings. **Run at Startup** must also be enabled.
- This optional mode uses a Task Scheduler logon task with no configured delay, normal priority, and your usual user
  permissions. No administrator rights or password are required. Startup still depends on Windows load and has no
  guaranteed completion time.
- Both startup modes work on battery power and use your **Start in system tray** setting (defaulting to starting in the
  tray at Windows logon once configured). Switching modes replaces the previous
  registration; disabling **Run at Startup** removes it while remembering your preferred mode.
- If Task Scheduler is unavailable when you turn off **Run at Startup**, AudioPilot can remove its verified Run
  entry and save your preference. A warning tells you if the scheduled task could not be checked or removed.
- Manage scheduled startup in Windows Task Scheduler under **Task Scheduler Library**, in the task named
  `AudioPilot Startup <your user SID>`. A task you disable there stays disabled until you explicitly enable startup
  again in AudioPilot. MSI uninstall removes the task; portable users should disable startup before deleting their app
  folder.

### Auto-Save

- Controlled by **Settings > Enable auto-save**.
- It becomes active after you apply that setting once.
- Turning it off also requires **Apply Settings**.
- After it is active, AudioPilot automatically saves device, routine, and settings changes after a short debounce.
- Edits made during a save remain pending and are saved in the next pass.
- Routine edits that would require a confirmation dialog still stay manual instead of being auto-confirmed.

### Export and Import Settings

**Export Settings** saves your last saved configuration, including device lists, hotkeys, routines, and app options,
as a ZIP or JSON file. If you have pending unsaved edits, AudioPilot warns you and lets you choose **Export anyway** or
**Cancel** so you can save or apply first.

**Import Settings** validates the selected file and previews changes to device orders, hotkeys, routines, startup,
and push-to-talk before asking for confirmation. Import applies that validated snapshot even if the source file changes
after preview. If saved settings change while the confirmation is open, AudioPilot shows an updated preview
and asks again. Import replaces the current configuration. Pending auto-saves pause while choosing
the file and confirming replacement. Cancelling or an unsuccessful import retains your edits and resumes auto-save;
a successful import discards the pending edits. Device references may need updating when moving to another PC.

### Reset App Settings

**Settings > Maintenance > Reset app settings…** asks for confirmation, then clears saved settings, recovery backups,
device lists, routines, and custom hotkeys. It restores default app options and turns off Windows startup, including
Task Scheduler startup. Windows master audio levels and logs are retained, and any previously balanced output devices
are recentered to 0% L/R balance.

Pending auto-saves are paused during confirmation. Cancelling resumes auto-save; confirming discards pending edits. If
settings files cannot be removed, AudioPilot attempts to restore any files already removed and reports the failure so
you can resolve it and retry. Recovery backups can also be reset when the main settings file is missing.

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
- Redacted exports also sanitize older raw logs. Ambiguous quoted names or unescaped fields may cause surrounding text
  to be redacted too. Exception bodies, including continuation and stack text, are redacted as a whole; their types and
  HRESULTs are retained.
  Hashes support correlation; they are not encryption or a guarantee of anonymity.

The default level is `Info`. For a media or hotkey issue, temporarily set `Debug` or `Trace`, reproduce it once, and
export a support bundle before restarting so current-session history is included. Restore `Info` afterward.
At `Debug` level, `media-current-snapshot` records whether Windows supplied a current session, the fallback candidate
count when needed, metadata availability, and capture time. `no-session` means no usable session was exposed;
`metadata-unavailable` means a session exists without track details. Timeouts and capture failures have separate
outcomes. Track titles, artists, and albums are not included in this diagnostic. Media commands also log
`reason=no-session-detected` at `Debug` level; command diagnostics distinguish `media-overlay-no-session` from
`media-overlay-metadata-unavailable`.

`media-command-routing-diagnostics` at `Debug` records the exposed session count, supported controls, and selection
reason. `candidateRoutes` counts possible command routes, not distinct tabs; `Trace` adds per-session status.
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
The **Project website** link is at the top of Settings. The **Project repository** link remains in
**Diagnostics > App and build**.
Follow the update link to open that release in your browser. The manual release link always remains available.
Official stable packages also offer [Open updater...](#install-an-update) in this section. Development builds without
an embedded update policy retain manual installation; changing a CLI flag cannot enable integrated updating.
Replacing a release with the same version number does not count as an update.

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
an error. Self-signing does not remove Windows warnings. See [Windows download guidance](#unsigned-downloads-and-windows-warnings).

Updater operation logs and rollback snapshots are separate from the main log and settings backups. Snapshots contain
original settings; Windows Installer logs may contain paths. Do not share them as redacted diagnostics or remove
pending recovery state. See [updater logs and recovery backups](UPDATER_DESIGN.md#operation-logs-and-recovery-backups)
for locations and cleanup behavior, and [CLI update commands](CLI.md#update-with-approval) for automation.

### Switch Roles

Role targeting controls which Windows default roles are changed during a switch.

- `Multimedia`: used by most media playback apps.
- `Communications`: used by chat and voice apps that target communications devices.
- `Console`: general/default role used by many games and desktop apps.

Keep the defaults unless you have a specific role-routing need.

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
- Use a hotkey or `AudioPilot.Cli.exe listen toggle|on|off`.
- Choose **Default output** to follow the current system playback default.
- If a specific monitor output is configured and available, AudioPilot routes listen audio there.
- If the selected output is unavailable or cannot be identified uniquely, enabling monitoring fails instead of using
  another output.
- If Windows accepts the change but its state cannot be fully read back, the overlay identifies it as unverified. A
  confirmed state or output mismatch is reported as a failure.
- **Monitor output unavailable** means the selected monitor target could not be resolved. Reconnect the output,
  select an available **Listen through**, or choose **Default output**, then enable Listen again.

### Output And Input Volume Hotkeys

- AudioPilot can raise or lower the current default output and input device levels from global hotkeys. The input
  device is usually a microphone, but can also be a line-in or virtual device.
- CLI keys `master-volume-step-percent` and `mic-volume-step-percent` control the step size, matching the settings shown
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
**Enable push-to-talk**, and apply the settings. The current default microphones mute immediately, unmute while held,
and mute again on release.
The mode also applies at startup and to newly selected default microphones. While enabled, it reasserts mute after
other controls unmute an idle microphone. Disabling it or exiting normally restores each microphone's pre-mode state,
unless you made a newer explicit microphone-mute or deafen choice in AudioPilot.

**Hold-to-Mute** works independently: hold its shortcut to mute temporarily, then release to restore the prior state.
An already-muted microphone stays muted. Both hotkeys are unassigned by default, and push-to-talk mode is off.
The overlay shows **Microphone muted** in red and **Microphone live** in green. After a hold ends, its message reflects
the restored mute state; mixed microphone states use a neutral message.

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
while using these controls; force-closing the process cannot perform restoration.

## Hotkeys And Actions

Release builds include a `README.txt` file beside `AudioPilot.exe`. It records the release and build target, lists
every configurable global hotkey action, and summarizes the fixed in-window keyboard shortcuts. Configurable
bindings in that file are release defaults; your saved settings remain authoritative. Open **Settings > Maintenance >
About AudioPilot…** for a compact dialog with version, build metadata, license, and quick project links.

Fixed in-window shortcuts include `F1` for the current task's online guide (`README.txt` is a launch fallback),
`Ctrl+1` through `Ctrl+4` for direct tab selection, `Ctrl+Tab` for the next tab, `Ctrl+S` to save the current context,
`Ctrl+N` to create a routine, `Enter` to edit a routine when the routine list is focused, `Ctrl+F` to focus search in a
searchable picker, and `F5` to refresh devices. List-specific management shortcuts remain documented in `README.txt`.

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
- [Quick mixer](#quick-mixer) (unassigned by default; also available from the Windows Jump List)
- Show current track
- Play/Pause, Next, Previous (unassigned by default)
- Seek forward/backward (unassigned by default; shared seek step defaults to 10 seconds)
- Mute mic
- Mute sound
- Deafen
- Listen input
- Output volume up
- Output volume down
- Input volume up
- Input volume down
- Foreground-app volume up/down and mute (unassigned by default)
- Push-to-talk and hold-to-mute (unassigned by default; push-to-talk mode starts off)
- Any global or routine shortcut field also accepts Xbox/XInput, PlayStation (DualShock 4, DualSense, and DualSense
  Edge over USB or Bluetooth), and generic HID/DirectInput gamepad button chords (`Gamepad:Back+RB`,
  `Gamepad:Back+DPadUp`, `Gamepad:L4`, `Gamepad:Mute`, `Gamepad:Touchpad+RB`, etc.): click any shortcut box and press
  1 to 4 controller buttons (`A`/`Cross`, `B`/`Circle`, `X`/`Square`, `Y`/`Triangle`, `LB`/`L1`, `RB`/`R1`, `LT`/`L2`,
  `RT`/`R2`, `Back`/`Share`/`Create`, `Start`/`Options`, `LS`/`L3`, `RS`/`R3`, `DPadUp`, `DPadDown`, `DPadLeft`,
  `DPadRight`, `Touchpad`, `Mute`, `Guide`/`PS`, and back paddles `L4`/`R4`/`L5`/`R5` / DualSense Edge `FnL`/`FnR`),
  or set the `Gamepad:<chord>` value via CLI. Controller polling and passive Raw Input HID stay completely off unless
  at least one gamepad shortcut is configured or a shortcut box is focused.
- Any global or routine shortcut field also accepts USB or virtual MIDI controller triggers (pads, buttons, keys, and
  foot switches) using `Midi:Ch<1-16>:Note<0-127>`, `Midi:Ch<1-16>:CC<0-127>`, or `Midi:Any:<Note|CC>`. Click any
  shortcut box and press a pad/key/button, or configure via CLI. MIDI shortcuts expect momentary buttons or pads (CC
  values `>= 64` press and `< 64` release); toggle-mode CC buttons remain held until pressed again, and continuous
  relative rotary encoders should be mapped under **Faders & knobs** rather than shortcuts. MIDI input stays completely
  dormant (zero threads and zero open MIDI ports) unless at least one MIDI shortcut or MIDI fader/knob mapping is
  configured, a shortcut box is focused, or **Learn** is active. On Windows 11 with Windows MIDI Services, ports can be
  shared with DAWs; on older single-client drivers, ports already opened by another app are skipped cleanly and shown as
  busy in Diagnostics.
- **MIDI controllers:** Under the dedicated **MIDI controllers** section below **Global shortcuts**, expand **Faders &
  knobs** to bind continuous USB or virtual MIDI faders and rotary encoders (7-bit `CC0`–`CC127` or 14-bit
  `PitchBend`) to **Master output**, **Microphone**, **Foreground app**, or a **Specific app** (enter the process name
  such as `Spotify` or `Discord`; pasted `.exe` paths are reduced to the process name automatically). Use **Learn** to
  assign a fader/knob live, pick **Absolute** (with optional min/max range or inverted range) or **Relative** encoder
  mode (2's complement, binary offset, or sign-bit; adjusts across the full `0%`–`100%` range), and enjoy rate-limited
  updates that respect output volume caps, stereo balance, and mute ownership. Expand **Port filter** to inspect ports
  with **Detect MIDI ports** or globally limit which USB/virtual MIDI ports AudioPilot opens across all MIDI shortcuts
  and faders/knobs (**Only use MIDI ports** / **Ignore MIDI ports**), which is useful when running a DAW keyboard
  alongside a dedicated fader controller.

Volume up and down change the level while preserving the current mute state. Use a mute shortcut to unmute.

### Show Audio Status

Assign **Settings > Global shortcuts > App > Show audio status**, then apply settings. The binding is
empty by default. Press it to show the current output and microphone names, volume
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
- Portable or source fallback: `%AppData%/AudioPilot/settings.json` when its data directory is not writable.

A successful fallback save keeps that location authoritative across restarts even if the primary folder becomes
writable again. Diagnostics opens the active settings folder, so use it instead of guessing from the package location.

If the active settings file is corrupted or unreadable, recovery is attempted from `backups/settings.json.bak*`.

Saved settings are limited to 4 MiB, including routines. If a save would exceed that limit, the current file and backups
stay intact. Remove some routines or other saved entries, then try again.

MSI uninstall keeps your data folder by default so your settings can be reused later. Uninstalling from Windows
Apps & Features runs a normal uninstall and preserves saved data. For a clean uninstall that also removes settings,
logs, backups, updater workspaces, and local shell traces, use the Start Menu shortcut named `Uninstall AudioPilot and
delete settings`, open `Uninstall AudioPilot` (choose Remove and select `Also delete saved AudioPilot data`), or run
`msiexec /x {ProductCode} AUDIOPILOT_CLEAN_UNINSTALL=1`.

A settings file from a newer schema is left unchanged during loading. Saving and exporting to JSON/ZIP
are refused to protect fields this version does not understand.
Use the newer AudioPilot version to edit or export those settings; copying the original settings file preserves it
unchanged.

The file uses nested, PascalCase sections. Common JSON paths include:

| Setting | JSON path or section |
| --- | --- |
| Output/input cycles, roles, switch hotkeys, and output volume cap / L/R balance | `DeviceSwitching.Output`, `DeviceSwitching.Input` (`CycleDevices[].MaxVolumePercent`, `CycleDevices[].StereoBalancePercent`) |
| Global hotkeys, MIDI port filters, and MIDI faders/knobs | `Hotkeys.App`, `Hotkeys.Media`, `Hotkeys.Mute`, `Hotkeys.Volume` (`MidiControls`), `Hotkeys.Midi` |
| Input monitoring shortcut and output | `Hotkeys.Listen` |
| Overlay enablement, position, monitor, duration, and hotplug | `Overlay` |
| Saved routines and default schedule time zone | `Routines.Items` (`AppAudioRules`), `Routines.DefaultTimeZoneId` |
| Preserve audio levels | `DeviceSwitching.PreserveAudioLevels` |
| Keep mute state when switching | `DeviceSwitching.KeepMuteStateWhenSwitching` |
| Bluetooth reconnect preflight | `DeviceSwitching.BluetoothReconnectEnabled` |
| Picker: Show all available devices | `DeviceSwitching.PickerShowAllAvailableDevices` |
| Logging level and privacy | `Diagnostics.LogLevel`, `Diagnostics.RedactLogContent` |
| Startup, theme, and window/tray behavior | `Startup.*`, `App.Theme`, `App.CloseButtonBehavior`, `App.MinimizeButtonBehavior`, `App.TrayLeftClickAction`, `App.TrayDoubleClickAction`, `App.TrayMiddleClickAction` |

CLI config keys use hyphenated names instead: for example, `output-switch-hotkey` maps to
`DeviceSwitching.Output.SwitchHotkey`. Do not put CLI key names or old flat property names at the root of
`settings.json`.

Advanced tuning for autosave delay, output/input switching debounce, Bluetooth reconnect timing and Steam Big Picture
detection is available through CLI config keys and the nested `AdvancedTuning` section in `settings.json`, without
additional UI controls. Autosave defaults to 750 ms and each switching debounce to 100 ms. The Bluetooth
`bluetooth-reconnect-success-stabilize-window-ms` key controls the endpoint wait window after reconnection.
Keep the timing defaults unless you need different autosave behavior or diagnostics show a responsiveness problem.

For full config and runtime key coverage, use [CLI.md](CLI.md).

## Logs And Device Reference Files

Log file:

- Installed copies store `AudioPilot.log` in `%LOCALAPPDATA%\AudioPilot`. Managed portable packages use `data/` under
  the extracted root. Flat portable or source builds use the app folder, with the normal fallback if unwritable.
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

Optional device reference file:

- `DEVICES.txt`, in `%LOCALAPPDATA%\AudioPilot` for installed copies, or beside the active settings file for
  portable copies.

Generation is off by default. CLI config `generate-device-reference-file` accepts `false`, `true`, or `hashed`.
When enabled, generation runs as tracked background work using a fresh device inventory, including while the window is
hidden. A refresh or settings change queues generation; the file may appear shortly after that action completes.
The file is a generated reference, not a settings file; editing it does not change AudioPilot. Each entry includes the
endpoint ID and friendly name, plus a stable ID when Windows provides one. Hashed IDs cannot be used as CLI device
selectors. The hashed mode anonymizes both endpoint and stable IDs but keeps friendly device names; it is not a fully
redacted support report. Use a diagnostic bundle when sharing troubleshooting information.
Turning generation off in the running app deletes any existing `DEVICES.txt` file in the active data folder.

Privacy notes:

- Default logs try to avoid leaking raw sensitive identifiers when practical.
- CLI diagnostics can expose richer details when you explicitly request them.
- If you are sharing diagnostics publicly, prefer `--redact` and avoid `--show-paths` unless a maintainer asks for exact
  paths.

## Troubleshooting

### Window Stops Responding

After startup, AudioPilot checks UI responsiveness in the background. A sustained stall of about 20 seconds can open
the recovery dialog in a separate process, so it remains usable when the main window or tray menu is blocked. Short
pauses, sleep/resume, update handoff, shutdown, and debugger sessions do not trigger this automatic prompt.

Choose **Retry** to try opening the app again, or **Exit** to dismiss recovery and keep waiting. **Terminate and continue**
appears only when AudioPilot verifies the exact unresponsive owner. Force closing can lose unsaved changes and leave
a microphone muted; check its state afterward. Recovery never force closes the app automatically. The prompt closes
when the old process exits; an automatically opened prompt also closes if the original UI recovers. An automatic
prompt never restarts a process you exited or replaces an updater restart. Choose Retry or Terminate and continue
explicitly to start again. If opening recovery fails, AudioPilot retries a limited number of times while the stall persists.

When logging is enabled, `ui-stall-detected` and `ui-stall-recovered` record bounded timing information. No audio or
memory dump is captured. A system-wide or complete runtime stall can also stop the monitor; launching AudioPilot
again still offers the existing single-instance recovery checks.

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
   **Diagnostics > Hotkey registration**. Confirm the MIDI channel or `Any` matches what your controller sends, or use
   **Learn** to capture the exact message.

### Per-App Routing Or Bluetooth Quality Issues

1. **Per-app routing did not move an already-playing app:** Windows saves the preference immediately, but some games
   and browsers only read it when opening a new audio stream. Restart the app's audio playback or relaunch the app.
2. **Bluetooth headset audio sounds muffled during mic use:** Activating a Bluetooth headset's microphone switches
   Windows from stereo A2DP to Hands-Free Profile (HFP), which lowers playback quality until recording stops. Use a
   separate microphone or disable input monitoring when you want full stereo playback.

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
5. If using app-only routing, make sure the target app has a playback or recording session for the requested direction.
6. Check the routine's last-run detail or the log for started, skipped, completed, or restore events.

### Settings File Looks Wrong Or Missing

1. Open **Diagnostics > Audio and app health > Settings > Open settings folder** to find the active location.
2. For managed portable packages, look in the extracted root's `data` folder. MSI copies use `%AppData%/AudioPilot` (or
   a command-line `AUDIOPILOT_DATA_FOLDER`); flat portable or source builds use the app directory.
   `%AppData%/AudioPilot` is the normal fallback.
3. Back up the current file before editing anything.
4. Prefer UI or CLI reconfiguration before manual JSON edits.
5. If the file is unreadable, let the app attempt backup recovery first.

## Safe Diagnostics For A Bug Report

Open **Settings > Maintenance > Diagnostics…** for a compact overview of hotkeys, cached audio defaults, automatic
routines, saves, and logging. Registration issues are visible in the overview; details remain collapsed.
Automatic routines distinguish none configured, active, and paused, including the planned resume time for a timed pause.

![Diagnostics in dark theme showing Overview, Recent operations, and collapsed detail sections](images/diagnostics.png)

**What to check** appears below Overview when the snapshot has actionable suggestions. **Review setting** opens the
relevant area without applying your edits.
Recent operations shows up to 30 entries from the current session. **All / Issues** appears when there is history and
filters the existing snapshot. Select an entry and press `Enter` or expand **Operation details** to read its redacted
result. **Copy operation** copies only that entry. New switch and mute entries include a `traceId` you can search for
in the logs when file logging is enabled.
Device switching and mute history includes normal hotkey, picker, and CLI paths; uncompleted switches can still have
recovery pending. Superseded requests are not reported as confirmed successes.
Direct CLI device selection uses the same log correlation as cycle commands. A routine that starts successfully while
application routing is pending shows **Waiting for app audio**, rather than completed.

Expand **Audio and app health** for cached audio defaults, their last sample time, and Windows role details.
**Refresh** beside the snapshot timestamp uses cached audio information. To read the current Windows defaults for
AudioPilot's output and input roles, choose **Check audio defaults** in that section. The check runs only when requested
and reports availability without switching devices or exposing their names. Different Windows roles can intentionally
use different devices.

The section also shows save outcomes, pending auto-save, storage location type, logging and redaction status, and the
last completed sleep/resume recovery. Check the file-write result separately from the dropped-message count.
**Open settings folder** and **Open logs folder** open the actual locations used by the running app. When those
locations
are the same, a single **Open data folder** button is shown. Folder paths are not added to copied diagnostics or support
bundles. The logs button is hidden when the logger has no file location.
The same collapsed section shows audio-worker state, queued entries, the active call's elapsed time,
and the last completed call. Queued entries can include canceled requests awaiting removal; their callers
have already been released. These values are collected on demand without starting the worker.

Version, app architecture, and snapshot time appear near the heading. Expand **App and build** for the recorded
revision, deployment type, build configuration, Windows, and .NET details. **Copy build info** copies those details;
**Open README.txt** opens the packaged reference, with the online user guide as a fallback. Pressing `F1` in the main
window, Quick Mixer, Device Picker, Diagnostics, About, and editors opens the online guide section for the current task.
**App resources** shows uptime, memory in MiB, handle/thread counts, and garbage-collection counts using the same
process snapshot as CLI diagnostics. Refresh also shows changes in memory and handles from the preceding sample.
Counters are sampled on open and **Refresh**, with no background polling or forced garbage collection. Cumulative
allocation is not retained memory or proof of a leak. Copy includes precise byte counts.
Extra detail stays collapsed until opened. Hotkey details describe the last registration attempt, including gamepad host
and MIDI host status (open ports, skipped busy ports, and active listeners), not a test of shortcut delivery; routine
shortcuts use generic labels rather than custom names.

Expand **Automation and process monitor** and choose **Test process monitor** to check temporary WMI subscriptions
and process
start/stop event delivery. The test creates a temporary process without changing monitoring settings. Closing
Diagnostics
or shutting down AudioPilot cancels it. If a native WMI call is still finishing after cancellation or a timeout, a
new test
reports that it is busy until cleanup finishes. Opening the section or refreshing the snapshot does not run the test.

Use **Copy diagnostics** in the footer to copy the redacted snapshot, including collapsed details, unfiltered history,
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
