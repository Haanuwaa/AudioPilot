# Audio activity routines and ducking

Use a temporary routine to lower the volume of music when a selected app uses an input. For example, use
**Discord** for the trigger and **Spotify** for the volume rule.

1. Open **Routines** and create a routine. Add an **Application** trigger for the call app and
   choose **While application uses an input**. Confirm **Add trigger**.
2. Enable **Restore previous audio when this routine deactivates**.
3. In **Per-app audio rules**, select the music app. Set volume to **75**, select **Reduce by this %**
   and enter **300** for **Fade (ms)**. Add the rule.
4. With music playing, choose [Check routine](USER_GUIDE.md#check-a-routine-before-running-it) to preview the
   reduction. Save the routine and the routine list.
5. Start the call app’s microphone test. Stop it and check the music volume. If it stays low, check
   [Recent activity](USER_GUIDE.md#recent-routine-activity) and whether another matching stream is still running.

A reduction of 75% takes a music session from 80% to 20%. A second session starting at 40% moves to 10%. Leave
**Reduce by this %** unchecked to set an absolute volume instead. Leave the fade blank or enter zero to change
volume immediately. With restoration enabled, leave **Return fade (ms)** blank to reuse the same duration,
enter **0** for an immediate return or set a separate duration up to 2000 ms. Mute changes remain immediate.

## Follow a device across apps

For calls across several apps, use **Audio device activity** in step 1 and choose **Any input**.
You can also follow the current default or a specific input or output. The current default follows the detection
role in Settings. With restoration enabled, a second matching stream keeps the reduction in place until both stop.

- Running streams can count during silence. Session checks exclude AudioPilot's own audio and Windows system sounds.
  No audio samples are needed. To follow an actual playback level, choose an application and **Audio level**.
- Enable restoration for relative reductions. To avoid repeated activation, keep input monitoring changes and
  changes to the monitored direction's routing out of a restoring device activity routine. An output device
  activity trigger also requires the completion sound to be off.
- To check activity only when a different trigger fires, use **Conditions**. For example, require all
  inputs to be idle before switching outputs. A failed check skips that run. Ending the call does not
  retry it.

## What activates the routine

**While application uses an input** follows active input streams. AudioPilot cannot determine whether
the app saves a recording.
**During playback or speech** with **Running stream** follows
running playback streams. Both use Windows audio session state. A silent, muted or background stream can remain
active. A conferencing app may hold the microphone open after leaving a call. A browser can share one audio process
across tabs, and a helper process with a different executable may need its own trigger.

AudioPilot reads session state and process identity for these triggers. It does not capture sound, inspect call
content or connect to a communications service. The monitor runs only for enabled audio activity triggers. It checks
current streams at startup, responds to session changes and periodically checks for missed notifications. Very short
bursts can fall between observations.

When multiple streams match, ending one stream leaves the routine active while another matching stream remains.
Other stateful triggers in the same routine can also keep it active. Use the existing automatic activation delay to
ignore brief sessions. Ending the stream during the delay cancels activation. A manual run applies the actions
directly and does not wait for a future stream to stop.

### Ignore brief streams or stay active across short gaps

Use **Audio device change** for a connection or a default device change. Choose **Audio device activity**
to follow running streams. To skip brief streams, try **Delay before running** on the routine with a value
of 2 seconds. This delays all automatic triggers in that routine. Leave release set to immediate so a
stream that stops during the delay cancels the pending activation.

For ordinary app playback, input use and audio device activity, choose how long to keep
the trigger active after a stream stops. Start with 2 seconds if a music player briefly closes its
stream between tracks. A matching stream returning during that interval avoids restoring and
reapplying the mix. The default is immediate. The other choices are 1, 5 and 10 seconds.

This is separate from the delay before a routine runs and the time it takes to fade back.
A confirmed removal of the watched endpoint bypasses the hold. Level and speech detection
already have their own release timing. Website triggers do not use this setting.

## Trigger on playback level

For a voice chat app that keeps an idle playback stream open, select **During playback or speech**,
choose the app and set **Detection** to **Audio level**. Play a typical sound in that app and watch
the meter. A dash means no usable measurement. Start with the default threshold of −35 dBFS and adjust
it above the background level. A value closer to zero requires a louder signal.

![Playback trigger with a live level of −26 dBFS above a threshold of −32 dBFS](images/playback_threshold.png)

The preview shows what the level trigger would do without applying any actions or recording audio.
The bar fills while the signal qualifies, stays full while active and drains during quiet time. If you set
a cooldown, a separate countdown follows release. These timers are independent of volume fades.
The meter shows the loudest matching session. The stage gives priority to a process that is already
active, so alternating sounds from different processes cannot combine to satisfy the minimum duration.

Try the defaults first. Expand **Detection timing** to change the three timers. When you reopen a
trigger with custom timing, the editor shows those fields automatically.
Detection timers and fades default to milliseconds. You can enter `250ms`, `1.5s` or `1,5s`.
The duration must convert to whole milliseconds within the field's range. A blank return fade
still inherits the first fade, while `0s` makes the return immediate.

- **Minimum signal** controls how long the level must reach the threshold before activation. Start with
  100 ms. The routine's optional activation delay still applies afterward.
- **Quiet time** keeps the routine active through pauses. With the default activation threshold of −35 dBFS,
  the signal must stay below −38 dBFS for the quiet time (750 ms by default) to release.
- **Release threshold** normally follows activation by 3 dB. If soft syllables cut out, expand it, clear
  **Keep 3 dB below activation** and try a lower value such as −45 dBFS. Keep it above the background
  noise so the routine can release. The slider allows −63 dBFS up to 1 dB below activation. Lowering
  activation moves a custom release value down if needed to keep that gap.
- **Cooldown** delays reactivation after release. The default is 0 ms.

The trigger checks Windows peak levels about every 50 ms while monitoring matching playback streams.
It uses the loudest matching session in each process. Each process has its own timing and cooldown.
It cannot identify speech or determine what reaches the speakers.
Use different applications for detection and the volume action. A relative reduction with a level trigger
requires restoration so that successive activations do not keep reducing the volume. A missing meter can
prevent activation. If readings remain unavailable for about two seconds, the level trigger releases.

### When sound returns during a fade

With **Audio level** or **Speech**, a temporary reduction can turn back down partway through the
return fade. For example, music lowered from 80% to 28% can head back toward 28% when the next
speaker starts. AudioPilot keeps the original 80% level for the final restoration.

This works when the routine only reduces volume, has no conditions or extra activation delay, and the
monitored source stays available. The signal still has to meet the minimum duration and cooldown.
A closed stream, device change or changed permission can require a fresh check. **Running stream**
and **While application uses an input** use separate stop and start events and complete the return
before a new activation.

## Lower music during speech

Choose **More templates** in the routine editor, then **Lower music during conversations** for a voice chat
app and your microphone, or **Lower music while I speak** for just your microphone. Pick the music app.
Review the trigger before saving. You can also start with a new routine.

1. Add an **Application** trigger. Set **Run when** to **During playback or speech** and **Detection** to **Speech**.
2. Choose **Application playback** for voices coming from the app, **Microphone** for your own voice, or
   **Application and microphone** for either. Select the app and input as appropriate. The default input follows
   Windows. A named microphone stays tied to its endpoint, even when disconnected.
3. For a chat app, you can enable **Analyze only while this app uses an input**. This is off by
   default. It applies to both sources in a combined trigger. The trigger waits for the selected app
   to have an active input stream and stops analysis when the stream goes away or cannot be verified.
   If Windows stops responding, AudioPilot expires the input activity check after two seconds. It can
   start analysis again once it confirms input activity. Other authorized routines can still use
   the same microphone independently.
   Windows reports stream activity, so a silent stream can still qualify. A listen-only call may never qualify.
4. Turn on local analysis for this session only if you want the selected audio analyzed. **Test detection**
   checks for speech for up to 15 seconds without applying volume changes. Use **Stop test** to end it early.
   In combined mode, check the application and microphone indicators separately. If the preview is waiting
   for the app to use an input, start a call or check the restriction in step 3. Opening the editor
   or checking a routine never starts the preview.
5. For a new routine, enable restoration, leave the completion sound off and add a **Reduce by this %** volume
   rule for a different application. Start with 65%, a 100 ms fade and a 450 ms return fade. Speech triggers
   only support temporary volume reductions. Mute, device switches and routing are unavailable.
6. Save the trigger, routine and routine list. With both sources selected, music stays lowered until both
   are quiet. Speech can [reverse a return fade](#when-sound-returns-during-a-fade). Manual volume
   changes take precedence over restoration.

![Speech detection for a voice chat application and the default microphone](images/speech_detection.png)

Start with **Balanced** and try **Test detection** before adjusting the timers. The defaults require
96 ms of consecutive speech and 1,000 ms of quiet before releasing, with no cooldown. Expand
**Detection timing** to change these values. Sensitivity changes the speech score needed to activate
the trigger and leaves your timing choices intact. Detection runs in 32 ms frames. Processing and the
volume fade add time before you hear the full reduction.

If you require an app to be using an input, start using the input in that app before the check.
For a microphone, use **Check mic settings** once in your usual environment. Keep normal background
sounds going and stay quiet until prompted. You have about 7.5 seconds to say a few short phrases
with natural pauses. Use your own words or the example on screen. The whole check takes up to
15 seconds and respects the same permission and app activity restrictions as **Test detection**.
Other enabled routines using that permission can still react to your voice during the check.
It compares the three sensitivities against both opening and release thresholds. When your settings
work for the sample, leave them alone. Repeat if your room or microphone changes.

**Apply suggestion** changes only the draft's microphone sensitivity or minimum signal time.
It never shortens your minimum or adjusts hardware gain. With both sources selected, the app's
playback settings stay as they were. Save the trigger and routine as usual. Very long timers can
outlast the sample. Use **Test detection** to check those manually. A short check can't predict
every noise or distinguish your voice from other speakers. If you frequently switch inputs,
select a specific microphone before checking it. A trigger set to the default input keeps its
settings when Windows changes devices.

- AudioPilot can analyze up to eight distinct sources at once. An app can have several playback
  processes. Combined triggers request the microphone first. If **Diagnostics** or **Test detection**
  reports the limit, close unused players or stop another test. AudioPilot retries automatically.
- During **Test detection**, check the microphone name and live peak level in dBFS. If you selected the
  default input, the name shows which device Windows supplied. A level closer to 0 dBFS is louder.
  If the input stays low and speech is missed, try **Sensitive** or move closer to the microphone.
  The meter measures sound level, not speech probability. The test never adjusts microphone gain.
- If coughs or music trigger the routine, try **Strict** and set **Minimum signal** to **128 ms**.
  This can miss short replies. Recorded dialogue and singing can still trigger any sensitivity.
- With both sources selected, expand **Microphone detection settings** to change just the microphone.
  For example, keep the app on **Balanced** and try **Strict** on a noisy microphone. Choose **Same as app**
  for sensitivity or clear the microphone minimum to inherit that setting again.
- If music keeps coming back between words, try **1,250 ms** of **Quiet time**. Music will take longer
  to return after the conversation. **Cooldown** delays the next activation after release. A separate
  activation delay on the routine also applies.

**Waiting for speech** means the detector is receiving audio frames. **Waiting for audio** means it has
no usable frames yet. If that persists, the preview suggests checks for the affected source. These tips
can remain after the test ends. **Stop test** ends only the preview. **Stop all speech analysis** also
revokes permission for every speech trigger, including those in other routines.

The [accuracy study](SPEECH_ACCURACY.md) compares these settings on speech, music and environmental sounds.

### Privacy and permissions

The optional speech detector processes short audio buffers locally. It never transcribes speech, identifies
people, saves samples or sends audio over the network. It can respond to recorded dialogue, including media
playing in a call app. App analysis covers the selected process and its children. Browser tabs can share
one process. It cannot isolate a particular tab or caller. For example, if a podcast triggers a call
routine, use a separate desktop app for the call or open it in a different browser and select that
browser as the source. AudioPilot never substitutes the entire system mix.

- Unless limited by the app input activity option, a microphone trigger opens the chosen input while enabled
  and authorized, even outside a call. Windows may show its microphone indicator.
  Muting inside a chat app does not necessarily mute the Windows
  microphone. AudioPilot never unmutes the input to analyze it.
- Permission applies to the selected sources and input activity restriction in this AudioPilot session.
  Other enabled routines with the same selection can use it. Enabling the restriction on one trigger
  does not stop other authorized triggers. Presets, settings and CLI commands cannot grant permission.
- If a saved trigger needs permission, open **Triggers & shortcuts** and choose **Edit** next to the
  reminder. Enable local analysis for this session. Templates start disabled, so check **Enabled** too.
- Check **Diagnostics → Automation** or the tray menu and choose **Stop all speech analysis** to revoke
  permission. Stopping a preview alone leaves enabled routines running. After quitting, locking Windows,
  suspending, pausing automatic routines or resetting settings, edit the trigger to allow analysis again.
- App playback analysis requires Windows build 20348 or later. If a source is unavailable, check the
  selected app, Windows microphone privacy settings and the input mute state. Use **Audio level** for
  a playback trigger without sample capture.

See [the speech detector implementation](SPEECH_MODEL.md) for the model version, integrity checks and benchmarks.

## How volume changes interact

- Reductions use each matching playback session's current volume. A 100% reduction sets that level to zero. It
  leaves the mute switch unchanged unless the rule explicitly changes mute.
- A fade runs from 0 to 2000 milliseconds. Windows and the audio driver can affect the actual timing. A manual
  volume change during a fade stops further volume writes to that session.
- With restoration enabled, `150 → 500 ms` means the volume changes over 150 ms and returns over 500 ms.
  A single duration applies in both directions. Set the return duration to 0 for immediate restoration.
- If a stream ends during a fade, a temporary rule restores from the last level it wrote. With restoration off,
  cancellation can leave a permanent change at an intermediate level.

## When sessions or routines overlap

- Temporary rules skip a playback session if Windows cannot identify it individually. A new player
  in the same process never inherits an older session's saved level or mute state solely by process ID.
- If two rules in one routine match the same playback session through overlapping process trees, the first matching
  rule controls that session. Later rules can still affect other sessions.
- If playback starts while several routines are already active, the newest matching routine gets first choice of the
  new session. Older routines skip it on later checks while that routine owns it. Changing the volume manually
  prevents restoration from overwriting your change.
- When two routines activate in sequence on an existing session with a unique identity, temporary volume-only
  reductions can stack. Two 50% reductions take 80% to 40%, then 20%. If the older one ends first, the newer one
  keeps its applied level until it ends, then restores 80%. If the newer one ends first it restores 40% until the
  older one ends. A manual adjustment, a permanent write or another routine changing mute can supersede that
  ownership. Prefer a single routine with multiple triggers for the same temporary mix.

## Website activity

Use [browser media controls](BROWSER.md) to detect audible, unmuted tabs on one authorized hostname.
The trigger follows the browser sound indicator. It needs no microphone, speech model or signal threshold.
To adapt the example below, replace its trigger with
`{"Kind":"Application","ApplicationMode":"WebsiteActive","Website":"meet.google.com"}`.
Keep restoration enabled for relative reductions.

## Configure the same reduction in JSON

This is one routine object for [`routine create`](CLI.md#routine-file-formats). Replace both example paths.
Use `PlaybackActive` in place of `CaptureActive` to follow playback. A relative rule or positive fade requires
`VolumePercent`.

```json
{
  "Name": "Lower music while the app uses an input",
  "RestorePreviousAudioOnDeactivate": true,
  "Triggers": [
    {
      "Id": "recording",
      "Kind": "Application",
      "AppPath": "C:\\Apps\\Recorder.exe",
      "ApplicationMode": "CaptureActive"
    }
  ],
  "AppAudioRules": [
    {
      "AppPath": "C:\\Apps\\Music.exe",
      "VolumePercent": 75,
      "Duck": true,
      "FadeMilliseconds": 300,
      "ReturnFadeMilliseconds": 500
    }
  ]
}
```
