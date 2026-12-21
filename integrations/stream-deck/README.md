# AudioPilot for Stream Deck

This preview is distributed as source. Build the plugin package separately from the AudioPilot
desktop downloads. To run it, use Windows, Stream Deck 7.1 or later with its Node 24 runtime,
and matching AudioPilot desktop and CLI builds with `watch --json` support.

## Build the package

Install Node 24 and the [Elgato CLI](https://docs.elgato.com/streamdeck/cli/commands/pack/).
From the repository root, run the tests and package the plugin.

```powershell
node --test integrations/stream-deck/plugin.test.js
streamdeck pack integrations/stream-deck/com.haanuwaa.audiopilot.sdPlugin --output artifacts
```

The generated `.streamDeckPlugin` file in `artifacts` contains the plugin only.
Install AudioPilot and its CLI separately.

## Install and use

1. Start AudioPilot. The plugin expects `%LOCALAPPDATA%\AudioPilot\AudioPilot.Cli.exe`. For a portable or custom
   installation, set the user environment variable `AUDIOPILOT_CLI` to the full path of your trusted CLI executable
   and restart Stream Deck. The plugin does not search the current directory or PATH.
2. Open the packaged `.streamDeckPlugin` with Stream Deck. Add an AudioPilot action to a key or dial.
3. Press **Output** or **Microphone** to toggle mute. Turn a dial to adjust volume by two points per tick.
   **Deafen** toggles deafen. **Cycle output** and **Cycle input** advance through the corresponding
   device lists. Their labels show the current device names.
4. For **Run routine**, set a saved routine name or ID in the property inspector. Use an ID for active-state
   feedback and enter a short caption to keep the key readable. A manual run is a one-time action.
   Only a stateful activation displays as active.
   Changing or clearing the selection discards queued presses for the old routine on that key.
   A command already sent to AudioPilot can still finish.
   If the inspector reports a disconnect, reopen the action and verify the last edit.

5. Add **Media controls** to a key. Choose **Play/pause** (default), **Play**, **Pause**, **Next track**, **Previous track**,
   **Seek forward**, **Seek backward**, **Cycle seek step**, **Cycle player** or **Unpin player**.
   Cycle player changes the temporary selection among available media apps and authorized browser tabs.
   Unpin player returns to the saved preference. Track titles, tab names and hostnames are never requested
   for the media key.
   These commands require a running AudioPilot desktop session. A closed app never causes a media key
   to fall back to standalone CLI execution. Command delivery does not guarantee playback, particularly
   where a site lacks next or previous track controls. A changed command discards queued presses for
   the old selection.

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

Routine keys keep their labels as the icon changes. A filled play symbol means the routine is active.
A blue downward arrow marks a routine that owns a temporary volume reduction. An amber pause symbol on an
idle routine means automatic activation is paused. Manual runs remain available.
If the icon never changes, check for a custom key image. [Stream Deck gives your image priority](https://docs.elgato.com/streamdeck/sdk/guides/keys/).
Remove the custom image to see the plugin's status icons.

The inspector and key or dial feedback follow Stream Deck's language by default. Each control has an optional
language override for English, Spanish, German, French, Japanese, Brazilian Portuguese, Russian and Simplified
Chinese. Device names and custom captions stay as entered. Action names in the Stream Deck library follow
[Stream Deck's supported languages](https://docs.elgato.com/streamdeck/sdk/guides/i18n/) with English as the
fallback. Use the override for Russian and Brazilian Portuguese.

Visible controls share one [watch subscription](../../docs/CLI.md#watch-live-state). The plugin uses the
default stream to display device names and match routine IDs to keys. Adding `--redact` to a separate
CLI session only masks that session's output. The plugin reconnects
when AudioPilot restarts and closes the subscription when the last visible action disappears. It connects
only to Stream Deck on local loopback. Commands are passed as separate arguments with no shell. A failed
command clears queued gestures and alerts the originating control if still visible. Toggle commands
are never retried automatically.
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
