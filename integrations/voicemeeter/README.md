# Voicemeeter routing probe

This standalone developer probe checks which output buses each input strip is assigned to.
For normal use, expand [Voicemeeter routing](../../docs/USER_GUIDE.md#voicemeeter-routing) in **Check routing**
or run `AudioPilot.Cli.exe app route list input --voicemeeter --json --redact`.
The desktop and CLI use their own read-only adapter. Neither requires Python or bundles Voicemeeter.

## Try it

Use Windows with Python 3.11 or newer. Run from the repository root as a standard user.

1. Check the machine registration without loading the library.

   ~~~powershell
   python -I -B integrations/voicemeeter/probe.py
   ~~~

   A result of `not-registered` means neither machine registry view has a recognized installation.
   A result of `library-found` indicates the expected file exists. This check does not verify its publisher.
2. If you trust the installed copy, start Voicemeeter yourself and request a single snapshot.

   ~~~powershell
   python -I -B integrations/voicemeeter/probe.py --inspect
   ~~~

3. To investigate a particular route, count input strips from **1** on the left, including hardware
   inputs. Choose the destination by its bus button. For example, inspect the fourth strip and B1 in Banana.

   ~~~powershell
   python -I -B integrations/voicemeeter/probe.py --inspect --route 4 B1
   ~~~

   Use the visible strip number here. The full matrix uses zero-based API indexes, so strip 4 is index 3.
   This reads the selected send, the two mute controls, the bus mode and the strip Solo buttons.
   It does not enumerate other sends or read labels by default.

4. Optionally add `--labels` to include custom strip and bus names. Names may identify people, apps or devices.
   The default skips those reads. The probe writes JSON to standard output only. Treat any copied output as private.

Exit code 0 means discovery or inspection succeeded. Code 1 means the snapshot or installation was unavailable.
Code 2 indicates invalid command syntax. Run once per check. There is no resident observer.

## Interpret the result

Each strip uses its zero-based API index. For example, a Banana strip with
`{"index": 3, "assigned": ["A1", "B2"]}` has sends to A1 and B2 enabled. Bus names remain independent of the
custom labels. Some configurations use B2 for a calling app, but the probe cannot infer that destination.

| Edition | Input indexes | Buses |
| --- | --- | --- |
| Standard | 0–2 | A1, B1 |
| Banana | 0–4 | A1–A3, B1–B2 |
| Potato | 0–7 | A1–A5, B1–B3 |

### Investigate one route

The `checks` array lists controls to inspect. A setting can be intentional. For example, sending a
calling app back to its own input can cause echo, so leave that send off if it is part of a mix-minus setup.

| Finding | What to look at in Voicemeeter |
| --- | --- |
| `send-off` | The selected A or B button on the input strip is off. Check which mix you intended. |
| `strip-muted` | The selected input strip is muted. Check whether that was intentional before changing it. |
| `bus-muted` | The output bus is muted. Changing it can affect every source sent there. |
| `check-other-solos` | Other strips have Solo enabled. Their one-based numbers appear in `soloStrips`. |
| `check-bus-mode` | Check how the selected [bus mode](https://voicemeeter.com/mix-down-and-mix-up-the-voicemeeter-bus-modes/) maps channels. |
| `check-composite-patch` | Check the Composite patch in System Settings. Individual sends alone cannot describe it. |

An empty list means none of these controls stood out. Check the app's selected device, gain,
hardware output and downstream recorder separately. A standard [Banana conference setup](https://voicemeeter.com/setup-voicemeeter-banana-with-zoom-and-other-conference-tools/)
illustrates why an app's playback endpoint and the bus feeding its microphone can differ.

**An enabled assignment does not prove audibility.** The probe cannot certify privacy, identify all Windows apps
sharing a virtual input, or detect independent capture paths such as [OBS application capture](https://obsproject.com/kb/application-audio-capture-guide).
It reads no samples, levels or application names from Windows sessions.

## Scope and safety

- Discovery follows the [vendor registration example](https://github.com/vburel2018/Voicemeeter-SDK/blob/main/example0/vmr_client.c).
  For this experiment only the standard VB\Voicemeeter folder under a registered Program Files directory
  is supported. Conflicting registrations, redirected folders and native ARM64 processes fail closed.
- Inspection loads the installed x86 or x64 Remote DLL matching the Python process by absolute path, restricting
  [dependency lookup](https://learn.microsoft.com/en-us/windows/win32/api/libloaderapi/nf-libloaderapi-loadlibraryexw)
  to System32. No DLL is bundled. The only exports used are login, logout, change detection and getters.
- Before the first snapshot, the probe retries an absent Remote server up to six times at 20 ms intervals.
  `server-unreachable` can mean the mixer is still starting. Wait for it to open and retry.
- A single thread reads up to ten snapshots, about 20 ms apart. It requires two matching snapshots and a clean
  final change check. A disconnect during a read discards the snapshot. Readable assignments do not establish
  whether the engine is passing audio. Use the desktop or CLI to check the A1 device sample rate.
  This does not guarantee an atomic view or bound the duration of an individual native call.
- API details come from the [SDK header](https://github.com/vburel2018/Voicemeeter-SDK/blob/main/VoicemeeterRemote.h)
  and the [Remote API guide](https://download.vb-audio.com/Download_CABLE/VoicemeeterRemoteAPI.pdf).

## Validate

Run the offline suite without installing a mixer.

~~~powershell
python -I -B -m unittest discover -s integrations/voicemeeter -v
~~~

The tests use simulated native callbacks. When validating a new mixer version, compare the reported
assignments against each real edition, including duplicate labels, disabled sends, engine restart and a busy
mixer. Compare a single route against the same matrix entry, then verify its Mute, Solo and bus mode flags
against the visible controls. Use an isolated setup outside calls and recording sessions for any changes.
Verify that an unavailable mixer stays closed and Windows defaults, levels and mute states remain unchanged.

For an edition check, compare the playback strip and recording bus separately. Windows can expose all
three pairs even while the running mixer has fewer channels.

| Running mixer | VAIO / B1 | AUX / B2 | VAIO3 / B3 |
| --- | --- | --- | --- |
| Standard | Strip 3 / B1 | Outside edition | Outside edition |
| Banana | Strip 4 / B1 | Strip 5 / B2 | Outside edition |
| Potato | Strip 6 / B1 | Strip 7 / B2 | Strip 8 / B3 |

These are [expected channels](https://voicemeeter.com/quick-tips-voicemeeter-virtual-inputs-and-outputs-windows-10-and-up/).
They do not imply that the corresponding send is enabled. In Potato, play a silent test stream on VAIO3
and compare strip 8's A4, A5 and B3 assignments with the mixer. Check that the B3 report lists strip 8
only if its B3 send is enabled. Check Composite patches separately. Stop the player and refresh. Its
name should disappear while the strip assignments remain.
