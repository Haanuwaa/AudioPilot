# Share a routine or MIDI mapping

Presets let you copy selected controls without replacing the recipient's settings. AudioPilot writes a
UTF-8 `.audiopilot.json` file. Keep the matching extension when saving. For a full backup of your own
configuration, use [Export Settings](USER_GUIDE.md#export-and-import-settings).

## Start with a routine template

Choose **Routines → Add**. The editor’s **Quick start** bar offers the first four starters below.
Open **More templates** for the remaining starters. In narrow windows, **Templates** lists all eleven.

| Template | Initial behavior | What to choose |
| --- | --- | --- |
| Steam Big Picture | Opening Big Picture sets output to 65%, unmutes playback and sets the microphone level to 85%. It leaves microphone mute unchanged and restores audio on exit. | Choose your devices and review both levels before enabling. |
| Work / calls | Adds a tray action that unmutes playback and disables input monitoring. Microphone mute stays unchanged. | Choose communications devices if needed. |
| Night volume | When run between 22:00 and 07:00, sets output to 25%. This can raise a quieter level. | Run manually or add a trigger. The time window alone does not start the routine. |
| Per-app routing | Focuses the app picker. After you pick an app, the editor moves to the playback selector. | Choose an output, a microphone or both. Leave a device unchanged to keep its current route. |
| Lower music during recording | While the first app has an active recording stream, lower the second app's volume by 70% over 300 ms. Restore when recording ends. | Choose the recording app for the trigger and your player for the action. Recording activity can continue during silence. |
| Lower music during conversations | Reduce the player level by 65% when speech comes from the call app or microphone. | Choose both apps and edit the trigger to allow analysis. |
| Lower music while I speak | Reduce the player level by 65% while speaking into the microphone. | Choose the player and review the input before granting permission. |
| Switch when headset connects | Switch playback to the chosen output when it connects. | Choose the headset output. Keep the current microphone or select one to switch to. |
| Switch when headset disconnects | Switch to a specific fallback when the headset output disappears. | With the headset connected, select its output, a different output to switch to and optionally a microphone. |
| Mute microphone when Windows locks | Mute the default microphone on lock. Unlocking leaves it muted. | Enable the routine when ready. Unmute manually when you need the microphone again. |
| Set volume to 20% at 10 PM | Set output volume to 20% daily at 22:00 local time. | Review the schedule and level. This one-time change each evening has no automatic morning reset. |

[Speech detection](AUDIO_ACTIVITY.md#lower-music-during-speech) uses a 100 ms fade and a 450 ms return
fade in both templates. The conversation template uses the same sensitivity and minimum speech
duration for both sources. You can override either value for the microphone. For call apps, you can
also limit analysis to periods when the selected app has an active recording stream. This option is
off by default. A silent recording stream still counts. AudioPilot watches Windows session changes
and rechecks every second while this restriction is enabled and authorized.

Shared presets preserve these options and use an input slot for an explicit microphone.
Each user grants permission to analyze audio locally in the trigger editor.

Starters with automatic triggers and all imported routines start **disabled**. Review their actions,
triggers and conditions before enabling them. Work / calls, Night volume and Per-app routing start
enabled for manual use. To unmute the microphone as part of a routine, explicitly select **Unmute**
for the microphone. Save the routine and the routine list to apply changes.

Both headset templates watch the output you select. They leave the microphone unchanged unless you choose one.
To switch only when a replacement device is ready, require that device to be **Available** under **Conditions**.

The lock template runs only while AudioPilot is running and automation is active. It targets the current
default microphone. The normal system event delay is 750 ms. A quick unlock or immediate sleep can cancel a pending action,
and other microphones can still record.
Use a hardware mute switch when you need to guarantee silence.

If the current draft has edits, AudioPilot asks before replacing it. Declining keeps your edits.
Cancelling the editor discards the draft.

## Exchange a routine

1. Right-click a routine and choose **Export selected routine**. In the full list, select a routine
   and choose **More routine actions** (•••) → **Export preset**.
2. On the receiving PC, choose **Routines → Add → Quick start → Import preset**. Cancelling the
   file picker or review leaves the current draft unchanged. Reset returns to the initial draft.
3. Assign each numbered slot to a local app, device, network, website or window title pattern. References to
   the same slot share one choice. Choose a running app, browse for an executable, select a
   Store app or enter a path or packaged app ID. Each per-app volume rule needs a distinct target. The review
   shows the action next to each target. For playback level triggers, check the levels beside the app slot.
   For example, `≥ -32 / < -44 dBFS` shows activation and custom release levels.
   A minus sign on a volume percentage means reduction relative to the current level. Device and
   network slots indicate where they are used. Enter network names exactly, including any spaces at either end.
4. Choose **Review routine**. Check the local schedule, any device changes, microphone actions,
   volume rules and automatic triggers before saving. Existing routines are preserved.

AudioPilot checks conditions before exporting. If a device condition has only a display name,
select the device again in **Conditions** and save the routine before retrying the export.

When sharing, explain each slot to the recipient separately, for example “App 1 is the call client
and App 2 is the music player.” Scheduled times and ranges keep their wall-clock values in the receiving
PC's time zone. Specific activity devices use numbered slots. A rule following any device or the current
default needs no mapping. Presets preserve role and mute checks and stream release delays.
Website conditions and triggers use numbered slots in place of actual hostnames.
The same hostname in both uses one slot.
A foreground condition and a focus trigger also share a slot when they use the same title pattern.
The preset keeps the match mode. Enter a local pattern when importing. A full settings export
includes the configured patterns, so review it before sharing.
The recipient must authorize website access separately in the browser.

## Exchange MIDI controls

Under **Settings → MIDI controllers**, use **Export preset** on one mapping or **Export all mappings**
for the controller layout. Choose **Import preset** to open a layout. Select just the rows you want.
Enter local process names for app targets and local output port names for feedback. Choose **Add
drafts** to append disabled controls. Verify channel and controller numbers, ranges, mode, soft
takeover and any motor or LED feedback before enabling controls. Check for conflicts with existing
shortcuts and mappings. Save settings to apply your changes.

## Privacy and limits

Preset files contain action values and timing, trigger kinds, numbered references, MIDI controls
and options. They omit routine names, application paths and IDs, network names, window title
patterns, local device names and IDs, MIDI mapping names and port names, hotkeys, activation
history and account-specific settings. Review the file before sharing if your schedule or controller
layout is sensitive.

A preset contains one routine or up to 64 MIDI mappings. Imports accept at most 64 KiB and reject
unknown schema versions, extra JSON fields, duplicate keys, incomplete control definitions and invalid
trigger options. The review uses the same parsed
snapshot even if someone replaces the file while the dialog is open. Local mapping failures leave
the existing configuration unchanged.
