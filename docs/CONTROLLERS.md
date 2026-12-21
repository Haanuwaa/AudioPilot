# MIDI feedback and soft takeover

Open **Settings → MIDI controllers**. Under **Port filter**, use **Detect MIDI ports** to see input ports and
the system's feedback outputs. Output names can differ from input names. Choose an absolute master output or
default microphone mapping. Existing faders remain input-only unless you enter an output port.

Detection runs in the background. Windows can report the inputs even if the feedback outputs time out.
Check the controller connection and driver, then try **Detect MIDI ports** again. Retrying while Windows is
still checking the ports shares the pending request.

To build a filter, select a detected input and choose **Include** or **Ignore**. The first include
limits listening to matching names. Ignore rules take priority. To undo a rule, remove it from the
corresponding text field. Detection preserves rules for disconnected devices.
If the selected input disappears during a scan, choose another input before adding a rule.

The fields also accept comma-separated parts of names. For example, `KeyLab` matches both
`KeyLab 49` and `KeyLab 61`. If a port name contains a comma, type a distinctive part without the
comma. Check the filtered labels before applying your settings.

For a **Foreground app** mapping, each new batch of fader input targets the current app. You can
send the same level again after switching apps, including moving the fader all the way down.

## Pick up the current level

Select **Soft takeover** for a non-motorized fader. If Windows is at 60% and the fader starts at 20%, the
first movement leaves Windows unchanged. Move the fader across 60% to take control. A one-point tolerance
allows for MIDI quantization. If the endpoint changes, move across its level again. Values beyond the mapping
range use the nearest limit for pickup. Reversed limits are supported.

## Check controller inputs

Open **Diagnostics → Automation → Controller details** to inspect gamepad and MIDI hosts, bindings,
connected XInput slots and detected ports. Choose **Start test**, release a gamepad chord or press a
MIDI note or CC button. AudioPilot pauses its shortcuts while testing. The dialog shows only the most
recent input and stops testing when it loses focus. Use this test for buttons and chords.

To record a gamepad shortcut, press the buttons together on one controller, then release them.
AudioPilot records the largest combination held at once on that controller. If it disconnects
during capture, release all buttons and try again.

The first port scan may take a few seconds while Windows starts its MIDI service. Diagnostics shows
**Starting MIDI input** until the listener finishes checking the ports. If MIDI input is unavailable, press
**F5** in Diagnostics or Controller details to retry once. A running
listener with zero open ports is a different case. Use **Detect MIDI ports** to check connected ports
and filters. Refreshing leaves an idle listener stopped.

## Light a button for an active routine

1. Save a routine with a sustained trigger, such as application recording activity.
2. Open **Settings → MIDI controllers → MIDI status lights**. Choose the routine, **Deafen active**
   or **Automatic routines paused**.
3. Select a uniquely named controller output, channel (1–16) and note (0–127). Use **Detect MIDI ports**
   to verify the output name. A synthesizer can play the note, so select a controller that supports LEDs.
4. Choose **Add**, then **Done**. Apply settings if auto-save is off. Trigger the routine and let the
   final matching trigger end to check both states.

![Setting MIDI notes for Deafen and a saved routine](images/midi_indicators.png)

Lights are optional. They use MIDI Note On messages and do not require an input binding. Up to 32 lights
can be saved. Reserve a different port, channel or note for each light and mute LED. An indicator follows
a saved routine by ID even after a rename. If you replace the routine, review the light assignment.

## Send feedback to hardware

1. Check the controller manual for its output protocol. Use an explicit channel 1–16 with CC 0–119 or pitch
   bend. Choose a port that accepts feedback. Sending feedback to a synthesizer can play notes.
2. Enter the exact, unique Windows output name under **Feedback output**. Saving can move a motorized fader.
   The mapping sends the default endpoint level on its own controller and channel, scaled to the configured
   range. A port name must be unambiguous. A missing or busy port is retried every two seconds.
3. Optionally enter a **Mute LED note** from 0 to 127. Mute sends Note On with velocity 127 and unmute
   sends velocity zero. Leave the field empty for a volume-only controller.
4. Save and test with the volume low. Clear the note and output name to disable output.

Feedback checks endpoint state about ten times a second only for configured controls. The app skips repeated
values. The app ignores MIDI messages identical to recent output for 180 ms across input ports to avoid
feedback loops. It always processes note releases so a microphone hold or repeat can end. Use a separate
note or channel for LEDs and held shortcuts. A looped-back LED release can end a hold early. For two
physical controllers, use different channels or control numbers to avoid shadowing input.
Avoid routing MIDI output back to input. No feedback is sent for application targets or relative encoders.
Controllers requiring proprietary handshakes, touch sensors or SysEx need their own translation.

In a MIDI volume mapping JSON object, the optional fields are `SoftTakeover` (boolean), `FeedbackPort` (name)
and `MuteNote` (integer). Feedback uses the same absolute scaling as the input control.
See [presets](PRESETS.md) before sharing a mapping and [Stream Deck setup](../integrations/stream-deck/README.md)
for control through the desktop CLI and a local Stream Deck connection.
