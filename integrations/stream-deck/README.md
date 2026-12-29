# AudioPilot for Stream Deck

The MSI and portable ZIP include the plugin package and AudioPilot CLI. Use the Stream Deck desktop app
7.1 or later on Windows. It supplies the Node 24 runtime. Phone users pair Stream Deck Mobile with the PC
in Elgato's app. The plugin runs on the PC.

## Build the package

Developers can reproduce the validation from the repository root with Node 24, npm and PowerShell 7.
The [Elgato CLI](https://docs.elgato.com/streamdeck/cli/commands/pack/) is pinned for validation.
The desktop build creates the same file tree offline with stable entry order and timestamps.

```powershell
node --test integrations/stream-deck/plugin.test.js
npm ci --prefix integrations/stream-deck --ignore-scripts
node integrations/stream-deck/node_modules/@elgato/cli/bin/streamdeck.mjs pack integrations/stream-deck/com.haanuwaa.audiopilot.sdPlugin --output artifacts/deck --no-update-check
./scripts/pack-stream-deck.ps1 -PublishDir artifacts/deck -VerifyOnly
```

## Install and use

1. In AudioPilot, open **Settings** and search for **Stream Deck**. Expand **Elgato Stream Deck**.
   The default installation uses `%LOCALAPPDATA%\AudioPilot\AudioPilot.Cli.exe`. For a custom or portable
   installation, check the path and choose **Use this copy**. Quit Stream Deck from the tray and reopen
   it after changing that choice. For a portable installation the path points to the launcher in the
   extracted folder, so ordinary updates keep working.
2. Choose **Open plugin** and accept installation in Stream Deck. If Windows cannot open the file,
   install the Stream Deck desktop app and use **Open folder** to find
   `com.haanuwaa.audiopilot.streamDeckPlugin`. Drag **Open AudioPilot** onto a key, select **Quick Mixer**
   and press it. The mixer should appear without changing audio. If the actions are missing, quit Stream Deck
   from the Windows tray and reopen it. Updating or repairing AudioPilot replaces the bundled file only.
   Open it again to update the installed plugin. Stream Deck manages removal, profiles and pairing.
3. Press **Output volume and mute** or **Input volume and mute** to toggle mute. Both actions offer separate mute,
   unmute and volume up or down keys. Turn a dial to adjust volume by two points per tick.
   Each action controls only the main output or main input. A separate
   communications device keeps its own settings.
   **Deafen** mutes all default inputs and outputs. Press again to restore only the devices
   AudioPilot muted. **Cycle output** and **Cycle input** advance through the corresponding
   device lists. Their labels show the current device names.
4. For **Run routine**, set a saved routine name or ID in the property inspector. Use an ID for active-state
   feedback and enter a short caption to keep the key readable. A manual run is a one-time action.
   Only a stateful activation displays as active.
   Changing or clearing the selection discards queued presses for the old routine on that key.
   A command already sent to AudioPilot can still finish.
   If the inspector reports a disconnect, reopen the action and verify the last edit.

5. Add **Media controls** to a key. Choose **Play/pause** (default), **Play**, **Pause**, **Next track**, **Previous track**,
   **Seek forward**, **Seek backward**, **Cycle seek step**, **Cycle player** or **Unpin player**.
   Cycle player changes the selection in [Now playing](../../docs/USER_GUIDE.md#now-playing).
   It skips ambiguous Windows players and [tabs without direct controls](../../docs/BROWSER.md#choose-a-target).
   Unpin player returns to the saved preference. Track titles, tab names and hostnames are never requested
   for the media key.
   These commands require a running AudioPilot desktop session. A closed app never causes a media key
   to fall back to standalone CLI execution. Command delivery does not guarantee playback, particularly
   where a site lacks next or previous track controls. A changed command discards queued presses for
   the old selection.

### Control apps and groups

Assign **App audio** to a key or dial. Choose a target in the inspector.

- **Focused app** controls the foreground app when AudioPilot handles your gesture. A busy plugin
  rejects a foreground gesture instead of queuing it behind a command that could move focus.
- **App** takes a full local executable path such as `C:\Music\Player.exe` or a packaged app ID.
  You can paste the path from File Explorer's **Copy as path**. Leave out command-line arguments.
  The selector is stored in the Stream Deck profile and passed as a local command argument.
  Check for personal paths and custom key titles before sharing profiles.
- **Saved group** loads the names of your saved groups from the running AudioPilot app.
  The plugin requests this list only when configuring a group. It saves the selected ID, so
  renaming a group preserves the binding. Recreating a deleted group requires selecting it again.

Keys can toggle mute, mute, unmute or move volume by two points. Dials adjust by two points per
tick and toggle mute when pressed. An app key shows its assigned command and optional title.
It does not poll individual apps or automatically display paths, group names or live session levels.
An alert means the command could not be confirmed. Check the mixer before retrying a group change
because some members may have responded.

### Balance two sources and open tools

Set up both sides in [Mix balance](../../docs/USER_GUIDE.md#mix-balance) first. Use **Mix balance** keys to favor the
left or right by five points, or return to center. Turn a dial for two points per tick and press
to center. The key follows the current offset. An unavailable mix cannot be adjusted.

**Open AudioPilot** opens Quick Mixer, the device picker, Now playing, routines, Check routing,
Mix balance or Settings in the running app.

### Try six keys on Stream Deck Mobile

All ten actions work as keys on Mobile. Assign separate keys for the two directions of
a dial, such as **Volume −2** and **Volume +2**. The desktop plugin handles both
mobile and physical keys. No separate phone plugin is needed.

You can try the plugin without a physical Stream Deck. The free version of
[Stream Deck Mobile 2.0](https://help.elgato.com/hc/en-us/articles/16786832942221-Elgato-Stream-Deck-Mobile-2-0-Getting-Started)
provides six keys on iOS and Android.

1. [Install the plugin](#install-and-use) on your Windows PC and start AudioPilot.
2. Connect your phone and PC to the same local network. In the top-left device menu of the
   desktop app, choose **Add Mobile Device**. Open Stream Deck Mobile and follow the pairing
   prompt. If the desktop shows a QR code, scan it from the phone app.
3. Select **Stream Deck Mobile** in the desktop app. Use the profile menu just below the
   device name to create a test profile if you want to keep your existing keys.
4. Drag **AudioPilot → Open AudioPilot** onto an empty key. Leave **Quick Mixer** selected.
   Once the key shows **Quick Mixer**, tap it on your phone to open the mixer on the PC.
   If the AudioPilot category is missing after linking a development build, quit Stream Deck
   from the Windows tray and reopen it.

For a six-key layout, set up a pair in [Mix balance](../../docs/USER_GUIDE.md#mix-balance) first,
or use the second row for media controls.

Stream Deck handles pairing. AudioPilot does not start a network listener for this layout.

| Row | Left | Middle | Right |
| --- | --- | --- | --- |
| Output volume and mute | Volume −2 | Toggle mute | Volume +2 |
| Mix balance | Left 5 | Reset balance | Right 5 |

The top row controls just the main output. A separate communications headset keeps
its own mute state. Volume changes use the same desktop overlay as volume shortcuts and keep a
muted output muted. The keys still show the volume while muted. The value comes from Windows,
so rapid taps can show just the final value. For broader control, set
[**Settings > Device roles and mute > Output mute**](../../docs/USER_GUIDE.md#device-roles-and-mute)
to **All defaults** and use AudioPilot's **Mute output** shortcut.

For an input row, use the same three commands under **Input volume and mute**.
Adjusting the volume keeps a muted input muted. A slashed microphone on the volume
keys and **Muted** on the toggle indicate the main input's state. The key leaves a separate
communications input alone. To mute all default inputs together, use AudioPilot's
**Mute input** shortcut with its default scope.

An amber **Partial** warning on **Deafen** means AudioPilot could not confirm mute on every
default device. Check the devices before relying on silence. Pressing **Deafen** again ends
the session and attempts to restore the devices AudioPilot muted.

The bottom row shows the same balance on all three keys. **Left 5** lowers the right side from
center, and **Right 5** lowers the left. Tap **Center** to reset the balance to 0.

For a feedback check without changing volume or playback, assign **Media controls → Cycle seek step**.
Note the starting value, tap once and check that the label changes. Close the phone app and reopen
it on the same profile. The label should match the last value. Tap once more to confirm the key
still responds, then cycle back to your starting value. Disconnecting discards queued taps.

### Automate playback

Add **Media controls** to a Stream Deck **Multi Action**. Choose **Pause** when starting a meeting
or **Play** when returning. The sequence keeps its own image and title.
Each requests a specific state. Pressing **Pause** again leaves an already paused player alone.
The same player selection and browser pin apply to all three playback commands. A player may
accept a request before reporting its new state. Allow time for playback to change before a dependent
step in another plugin. On a standalone key, Play and Pause show the command you assigned.

### Change the seek distance

Put **Cycle seek step** beside **Seek forward** and **Seek backward**. The key shows the current
distance for both directions. Each press selects the next longer step and wraps to the shortest,
without moving playback or changing your saved default. The key also follows changes from other controls.

In AudioPilot, open **Settings → Global shortcuts → Seek**. Choose **Steps** to
[customize the cycle](../../docs/USER_GUIDE.md#seek-forward-or-backward) without assigning a desktop
shortcut. If a shortcut is assigned, the choices are already visible. Your saved step is always included.

### Key feedback and connection

The music notes open **Now playing**. The triangle alone starts playback. On a routine key,
the triangle beside three lines fills in when the routine is active.
A blue downward arrow marks a routine that owns a temporary volume reduction. An amber pause symbol on an
idle routine means automatic activation is paused. Manual runs remain available.
If the icon never changes, check for a custom key image. [Stream Deck gives your image priority](https://docs.elgato.com/streamdeck/sdk/guides/keys/).
Remove the custom image to see the plugin's status icons.

Use the default bottom title alignment and 10-point size to leave room for both the icon and
up to two lines of feedback. Long device names and custom captions can end in an ellipsis.
Shortening a title leaves the selected device, app or routine unchanged.

The inspector and key or dial feedback follow Stream Deck's language by default. Each control has an optional
language override for Arabic, Brazilian Portuguese, English, French, German, Hindi, Indonesian, Italian,
Japanese, Korean, Polish, Russian, Simplified Chinese, Spanish, Thai, Traditional Chinese, Turkish and Ukrainian.
Device names and custom captions stay as entered.
Action names in the Stream Deck library follow
[Stream Deck's supported languages](https://docs.elgato.com/streamdeck/sdk/guides/i18n/) with English as the
fallback. If your preferred language is missing from Stream Deck, select it in the action's **Language** menu.

The optional **Use this copy** selection stores only the absolute CLI path in
`%LOCALAPPDATA%\AudioPilot.StreamDeck\cli.txt` for the current Windows user. Choose **Undo** to clear it,
including before moving or removing a portable copy. If you already moved the folder, quit Stream Deck
from the tray. Open AudioPilot in the new folder, find **Elgato Stream Deck** in Settings, choose **Undo**
on the old path, then **Use this copy** on the new path. Reopen Stream Deck. Your keys still work without
reinstalling the plugin. A missing selected executable stops the plugin from launching commands.
An explicit `AUDIOPILOT_CLI` environment variable takes priority and remains under your control.
The plugin never searches PATH or the current directory.

Visible controls share one [watch subscription](../../docs/CLI.md#watch-live-state). The plugin uses the
default stream to display device names and match routine IDs to keys. Adding `--redact` to a separate
CLI session only masks that session's output. The plugin reconnects
when AudioPilot restarts and closes the subscription when the last visible action disappears. It connects
only to Stream Deck on local loopback. Commands are passed as separate arguments with no shell. A failed
command clears queued gestures and alerts the originating control if still visible. Toggle commands
are never retried automatically. Use matching desktop and CLI builds.
The [`target adjust` and `target mute` commands](../../docs/CLI.md#target) control one main device.
For example, `target mute input toggle` affects the main input only. The global `mute input toggle`
command follows the input mute scope in Settings.
Deafen uses `--require-running`.
If the desktop app exits between a watch update and a press or dial turn, the CLI refuses the command.
This prevents a standalone volume adjustment from unmuting a device during Deafen.
While offline, reconnect attempts slow from three seconds to a maximum of 30 seconds. Pressing a key
or pressing a dial can request an earlier reconnect. Turning a dial while offline keeps the normal retry delay.
Wait for the state to appear before issuing commands.

The plugin waits up to 12 seconds for the first snapshot. Once connected, an idle system needs no polling
from the plugin. Rapid turns on the same dial are combined while a command is running. Up to 12 gestures
can wait, and pending gestures expire after 2.5 seconds. Switching devices discards queued volume,
mute and deafen gestures for the previous device. If a switch finishes before the new device appears
in the watch stream, those controls reject gestures for up to 2.5 seconds. A second cycle on the
same device list waits for that update and expires like other queued gestures. The other device's
volume and mute controls remain available. The same guard applies when a routine reports a default
device switch. Per-app routes leave the default controls available. Commands already sent to
AudioPilot may still take effect.

## Test on hardware

The plugin has no third-party runtime dependencies. The automated tests use a simulated Stream Deck and CLI.
On real hardware, check a second key, turning and pressing a dial, rapid rotations, device removal, switching
profiles, and quitting and restarting AudioPilot. For media keys, pin a tab, seek twice, cycle to another
player, then unpin. Press **Cycle seek step** followed immediately by **Seek forward** and verify the
new distance. Run `AudioPilot.Cli.exe media seek reset` and check that the key returns to the saved step.
Close AudioPilot before pressing Play/pause and check that no player changes state.
