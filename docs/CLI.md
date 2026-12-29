# CLI Guide

AudioPilot supports command-line control through `AudioPilot.Cli.exe`.

In PowerShell, open the installation folder and run `.\AudioPilot.Cli.exe help` to get started. The examples below
assume that folder is on `PATH`; the MSI offers an optional **Add CLI to PATH** feature. Otherwise, use
`& "C:\path\to\AudioPilot.Cli.exe"` in place of the executable name.

Interactive help and messages follow the app language. Append `--lang <code>` to override it for one command.
For scripts, prefer `--json` and check the exit code. See [Language and automation](#language-and-automation).

The CLI is useful for shortcuts, scheduled scripts, and external automation tools. For repeatable actions, prefer
explicit states such as `mute input on`, `listen off`, and `media pause` over toggles. Saved routines let one command
apply a named audio setup.

Start with the [quick reference](#quick-reference) or [automation recipes](#common-automation-recipes). For scripts,
see [exit codes](#exit-codes), [JSON output](#json-mode---json), and
[diagnostic codes](#validation-and-diagnostic-codes).

The default help is a compact topic overview. Use `help <topic>` for syntax, behavior notes, and examples, or `help all`
for the complete command reference. Long help notes wrap consistently in interactive and redirected output.

## Contents

- [Quick reference](#quick-reference) and [automation recipes](#common-automation-recipes)
- [Updates with explicit approval](#update-with-approval)
- [Help topics](#help-topics) and [command syntax](#commands)
- [Exit codes](#exit-codes), [JSON](#json-mode---json), and [redaction](#redaction-mode---redact)
- [Explain audio and check references](#explain-audio-and-check-references)
- [Routines and requirements](#routines)
- [Settings transfer](#config-import-export-and-recovery) and [config keys](#supported-config-keys)
- [Runtime tuning](#advanced-runtime-tuning)
- [Runtime health](#runtime-health) and [diagnostic codes](#validation-and-diagnostic-codes)

## Execution Model

- `AudioPilot.Cli.exe` is the shipped CLI executable.
- The host project is `AudioPilot.CliHost`, but the published command users run is `AudioPilot.Cli.exe`.
- If a UI instance is running, commands are forwarded to that instance first.
- During initialization the app can return `runtime-host-unavailable` (exit code `3`). Once startup completes,
  commands work even if the **Settings Warnings** dialog is still open.
- If no UI instance is running, automation-safe commands run locally in headless mode.
- CLI writes update saved settings while retaining unsaved GUI fields. Clean GUI fields follow the saved change.
  Applying a retained draft later saves that GUI choice. A command that replaces an edited switch-order or routine
  list is rejected with guidance to save or discard the local edits first; unrelated CLI changes can still proceed.
- Queued settings mutations honor request cancellation. Once persistence starts, its committed result remains
  authoritative even if cancellation arrives, since cancellation cannot roll back a completed save.
- Routine execution applies device, volume, and mute actions in both modes, including volume-only and mute-only
  routines.
  Use per-app audio rules to combine Windows defaults with output and input preferences for specific apps.
  Manual runs skip closed apps, even with `RouteOnLaunch` enabled. An unavailable device for a running app can
  produce a partial failure.
  The separate primary application routing mode still requires its target to be running.
  A headless routine returns a failure if a requested volume cannot be applied or primary application routing is still pending.
- Routine inspection, mutation, export, and import commands are automation-safe and work in either forwarded or local
  headless execution.
- `show`, `hide`, `exit`, `startup open`, `runtime set`, `runtime reset`, `routine pause`, `routine resume`,
  `audio explain`, `app explain`, `app group`, `mix`, `open`, `target`, `mute deafen`, `browser status` and `watch`
  require a running UI host and return exit code `3` otherwise. A temporary runtime
  change cannot survive a headless CLI process exiting.
- `exit` requests normal shutdown. A successful acknowledgement means the request was accepted, with
  `processExitConfirmed: false`; scripts that must replace files should separately wait for that process to exit.
- `show` and `hide` are intentionally explicit and deterministic for automation; only the global window hotkey toggles
  based on current visibility.
- If forwarding fails because an existing instance is unreachable, the CLI returns exit code `4` so scripts can treat it
  as a transport problem instead of a normal command failure.
- Forwarded requests have a deadline and are canceled when the client disconnects. Requests that expire while queued
  are not executed. An explicit device-wait timeout extends the forwarding budget by that duration.
- The running app accepts requests up to 64 KiB and returns replies up to 4 MiB, including JSON framing fields
  and escaping. `forwarded-request-too-large` (exit 4) means the command was never sent. Shorten the arguments.
  `forwarded-response-too-large` (exit 8) means the command finished and the message gives its original exit code.
  Check the result before repeating any operation that changes state.
- Cancellation cannot undo a submitted native operation. AudioPilot keeps it serialized until it finishes, and reports
  an unknown outcome if its result cannot be returned. Check current state before retrying a cycle, toggle, or relative
  volume adjustment; prefer explicit target devices, mute states, and absolute volumes in retryable automation.
- Exit code `4` distinguishes `forwarded-command-expired` (never executed), `forwarded-command-outcome-unknown`
  (execution may have begun), and `ui-host-outcome-unknown` (the client attempted submission but received no result).
  The CLI never retries these commands in headless mode.
- Exit code `4` with `single-instance-acquisition-failed` means the CLI could not check the single-instance lock.
- Exit code `4` with `ui-host-session-unverified` means the CLI could not confirm that the pipe server
  belongs to the current Windows session. It stops without sending or retrying the command.
- If a running instance uses an incompatible forwarding protocol, the CLI returns exit code `6`.
- Local or forwarded runtime execution failures return exit code `7`.
- Headless settings and audio mutations are blocked while this installation is deploying or recovering an update.
  Help, status, read-only queries, diagnostic ZIP exports and updater controls remain available.
  A blocked mutation returns exit code `3` with `update-in-progress`, `update-recovery-required`,
  `update-generation-changed` or `update-state-unavailable`.
- `version` displays the three-part release version (for example `AudioPilot 1.0.0`). The same version
  appears in `installedVersion` in `update status --json`.
- `devices list midi` reports `midi-discovery-timeout` or `midi-discovery-unavailable` with exit code 3 if
  enumeration cannot complete. The scan allows up to six seconds for Windows MIDI Services to start
  and return the port list. An empty successful response means no ports were detected.
- A headless mute write can succeed while the subsequent state query fails. JSON output then reports
  `mute-state-unknown` with exit code 3. Check both input and output state before retrying deafen or any
  toggle. A partial failure can leave one of the two changed.
- A headless output policy command saves settings before updating active endpoints. If live application fails,
  the error explains that the change was saved. Verify the actual volume before playback.
- Relative file paths use the caller's working directory, including when using the portable launcher.
- Grouped-command parse failures point to the matching topic help in text mode, for example
  `AudioPilot.Cli.exe help devices`.
- Text-mode errors emitted by the host use the `[diag-code:<code>]` prefix so they align with command/runtime error
  output.
- `completion powershell|bash` prints shell completion scripts generated from the centralized CLI metadata, so
  completions track the documented command surface.
- `refresh` supports `--json` and returns a minimal success envelope for automation. If a device refresh is already
  running, the command waits for the queued refresh. It preserves unsaved edits without opening a prompt. Use Refresh
  in the main window to review an external settings change while you have unsaved edits.
- `refresh` failure paths use the normal error contract with exit code `7` and error code `refresh-failed` in both
  headless and forwarded execution.
- `network list` shows nearby Wi-Fi networks and connected profiles. Windows may ask for location access.
  A partial result can include a warning and older network names. Check `data.warnings` in JSON output.
  Use `--redact` before sharing the output. A successful empty or partial result returns `0`.
  Execution failures return exit code `7` and error code `network-list-failed`.
- `media play-pause|next|previous` remains fire-and-forget, but forwarded UI execution records a completed media history
  entry once overlay resolution finishes. Media history details include privacy-safe overlay diagnostics such
  as `diagCode`, `finalPhase`, `outcome`, `finalChangeKind`, `finalFallbackClassification`, `finalPath`,
  session-drop flags, and same-source conflict counters when available.
- Headless media history records the actual dispatch route and distinguishes a submitted command with an unknown
  outcome from a failed send. Play/Pause, Next, and Previous retain their fire-and-forget exit behavior.
- `media status [--json] [--redact]` uses the same player selection as media commands. If Windows has
  no current session and several sessions are present, automatic selection requires exactly one playing session.
  A failed read returns exit code `3` with `media-status-unavailable`; a successful query with no player still returns
  exit code `0` and `hasSession: false`. Support bundles report failed media collection separately.
- With Bluetooth reconnect enabled, headless switching and routine device targets wait for the audio endpoint to become
  available after Windows accepts the reconnect request (up to 12 seconds by default). Device notifications trigger
  early checks, with periodic checks covering missed notifications. An accepted reconnect request alone does not mean
  the switch succeeded.

Practical rule: if you are writing automation, prefer commands that already expose `--json`, and treat exit code `4`
separately from precondition or execution failures.

By default, `mute output` controls the Windows defaults for the selected output roles and `mute input`
controls all default inputs, including a separate communications microphone. Change either scope with
[`output-mute-all-defaults` or `input-mute-all-defaults`](#switching-and-hotkeys).
Use `target mute output` or `target mute input` for just the main device while the desktop app is running.
For example, `target mute output on` leaves a separate communications headset alone.
Push-to-talk controls input mute while enabled. Disable it before using either input mute command.

Roles that share a device also share its mute state. If only some devices are muted, a toggle mutes the group.
Before unmuting a group, AudioPilot checks each output against its configured volume cap.
If an output exceeds its cap, lower its volume and try again.

If a routine temporarily muted a device or app, an explicit mute-on command in the same running instance
cancels the pending unmute for each device or playback session it reaches. This also works when the target
is already muted. If a write fails, check the current state before relying on the mute.

`mute deafen` requires the desktop app and covers all default inputs and outputs regardless of those settings.
While Deafen is active, individual `off` and `toggle` commands return exit code `3` without unmuting devices.
`mute deafen off` restores only the changes the current session still owns. Devices muted before Deafen stay muted.
Ending the desktop session discards its restore information and does not unmute devices.
Use `mute input` and `mute output` to control those groups independently.

For mute, volume and media commands, `--require-running` can come before or after the final
`--json` and `--redact` flags where supported. Keep `--lang <code>` last.

If your automation relies on Deafen, append `--require-running` to **each** mute and endpoint volume
command, for example `mute input toggle --json --require-running` or `volume adjust input +2 --json --require-running`.
A standalone adjustment to a positive volume can unmute a device. With no desktop app running,
the guarded command returns exit code `3`
(`ui-host-unavailable`) without changing audio. Restarting the app starts a new session.

Mute commands wait for the audio write to complete. Failed, partially applied or superseded writes return a
nonzero exit status. The desktop app waits for a matching in-flight change.

### Language and automation

When both output streams are attached to a console, the CLI follows the app language. Local commands such as
`help` read the saved setting without creating a profile. If the file is missing or unreadable, the CLI follows
Windows and falls back to English. A command handled directly by the running app can reflect a language preview.

```powershell
AudioPilot.Cli.exe help devices --lang uk
AudioPilot.Cli.exe routine help --lang hi
AudioPilot.Cli.exe help all --lang en
AudioPilot.Cli.exe config list --lang id > settings-guide.txt
AudioPilot.Cli.exe status --json --redact
```

- Put `--lang` and the language code **last**, once. Use the same codes as `config set language`, including
  `System` for the Windows display language. Run `help` to list them. Codes are case-insensitive.
- If stdout or stderr is redirected, text defaults to English. This includes output captured by a shell.
  An explicit `--lang` also works with redirection. Redirected streams use UTF-8 without a byte order mark.
- Command words, flags, configuration keys and values, IDs, shell completion scripts, diagnostic codes and
  exit codes keep their original meanings. Copy the examples as written in every language.
- A valid language override has no effect on JSON, including `watch --json`. Use `--redact` where supported
  to mask sensitive fields. Choosing a language does not change the privacy settings.
- Low-level launcher errors, technical details, previously recorded messages and text from other programs
  can remain in English. Match structured error codes in scripts instead of comparing message text.

## Quick Reference

Common commands by task:

```powershell
# Inspect state
AudioPilot.Cli.exe status --json
AudioPilot.Cli.exe diagnostics status --json --redact
AudioPilot.Cli.exe diagnostics history --limit 20 --json --redact
AudioPilot.Cli.exe diagnostics history-detail <opId> --json --redact
AudioPilot.Cli.exe diagnostics export-logs .\artifacts\logs.zip --json --redact --detail manifest
AudioPilot.Cli.exe diagnostics export-bundle .\artifacts\support-bundle.zip --json --detail manifest
AudioPilot.Cli.exe media status --json --redact

# Switch devices and listen state
AudioPilot.Cli.exe switch output
AudioPilot.Cli.exe switch input --reverse
AudioPilot.Cli.exe switch output --device "Speakers" --dry-run --json
AudioPilot.Cli.exe switch output --device "Speakers"
AudioPilot.Cli.exe switch input --device-id <recordingDeviceId>
AudioPilot.Cli.exe listen toggle --json

# Work with volume
AudioPilot.Cli.exe volume get output --json
AudioPilot.Cli.exe volume set input 25
AudioPilot.Cli.exe volume adjust output +5
AudioPilot.Cli.exe volume adjust input -10 --json
AudioPilot.Cli.exe volume get output --device "Speakers"
AudioPilot.Cli.exe volume get output --device-id <playbackDeviceId>
AudioPilot.Cli.exe volume set input 15 --device-id <recordingDeviceId>

# Control application audio
AudioPilot.Cli.exe app list --json
AudioPilot.Cli.exe app list --input --json
AudioPilot.Cli.exe app volume get --process steam
AudioPilot.Cli.exe app volume set 35 --pid 1234
AudioPilot.Cli.exe app volume adjust -5 --pid 1234
AudioPilot.Cli.exe app mute on --pid 1234 --json
AudioPilot.Cli.exe app route get output --pid 1234 --json
AudioPilot.Cli.exe app route set input --pid 1234 --device-id <recordingDeviceId>
AudioPilot.Cli.exe app route clear output --pid 1234

# Resolve devices and cycle entries
AudioPilot.Cli.exe devices get output "Speakers" --json
AudioPilot.Cli.exe devices find input usb --json
AudioPilot.Cli.exe cycle test output --json
AudioPilot.Cli.exe cycle add output <deviceId>

# Work with routines
AudioPilot.Cli.exe routine list --json
AudioPilot.Cli.exe routine get routine-desk --json --redact
AudioPilot.Cli.exe routine next routine-morning --json
AudioPilot.Cli.exe network list --json --redact
AudioPilot.Cli.exe routine create routine.json --allow-any-path
AudioPilot.Cli.exe routine update routine-desk routine.json --allow-any-path
AudioPilot.Cli.exe routine delete routine-desk
AudioPilot.Cli.exe routine import routines.json --replace --allow-any-path
AudioPilot.Cli.exe routine export routines.json --allow-any-path

# Persisted config and runtime tuning
AudioPilot.Cli.exe config list --json
AudioPilot.Cli.exe runtime list --json
AudioPilot.Cli.exe config get output-switch-hotkey --json
AudioPilot.Cli.exe config get redact-log-content --json
AudioPilot.Cli.exe config set overlay-position BottomCenter
AudioPilot.Cli.exe config set play-app-sounds false
AudioPilot.Cli.exe config set redact-log-content false

# Startup control
AudioPilot.Cli.exe startup status --json

# Request graceful shutdown
AudioPilot.Cli.exe exit --json
```

Use cases:

- Read the saved interface language with `config get language --json`. For example, `config set language es`
  switches the app to Spanish. Accepted values are `System` (follow Windows), `en` (English), `es` (Spanish),
  `pt-BR` (Brazilian Portuguese), `de` (German), `fr` (French), `zh-Hans` (Simplified Chinese),
  `zh-Hant` (Traditional Chinese), `ru` (Russian), `ja` (Japanese), `ar` (Arabic), `it` (Italian), `ko` (Korean),
  `tr` (Turkish), `pl` (Polish), `th` (Thai), `hi` (Hindi), `id` (Indonesian), and `uk` (Ukrainian). Values are
  case-insensitive. A running app updates immediately unless a newer selection is being previewed in Settings.
  Use [`--lang`](#language-and-automation) for a temporary override without changing this setting.

- Use `status` to inspect device/cycle counts, listen state, and runtime settings. Use `devices list`, `volume get`,
  and `routine list` for individual device, volume/mute, and routine details.
- Use `switch`, `mute`, `listen`, and `media` for direct control.
- Use `volume get` and `volume set` for automation-safe output or input volume changes, including
  exact-name `--device` lookup or explicit non-default devices via `--device-id`.
- Use `devices get` and `devices find` to validate selectors before scripting follow-up volume or cycle changes.
- Use `routine` commands to inspect, mutate, or trigger saved automations.
- Use `routine export` to capture the current routines file shape, then edit that JSON for `routine create`,
  `routine update`, or `routine import` automation.
- Use `config` for persisted settings and `runtime` for in-memory tuning. `config set theme Dark --json` returns a
  structured acknowledgement. Both `runtime set` and `runtime reset` require the app to be running.
- Use `config list` and `runtime list` when you need to discover supported keys before scripting `get` or `set`
  operations.
- Use `listen-monitor-output-device-id` together with `listen-monitor-output-device-name` when you want listen
  monitoring to survive endpoint-ID changes more reliably. AudioPilot also saves the device's stable ID when
  Windows provides one. `listen-monitor-output-device-stable-id` accepts that optional identity without trimming
  or changing its case. Changing the endpoint ID clears the previous stable ID.
  If the selected monitor output cannot be resolved, enabling monitoring fails instead of using another output.
  Choose Default output in Settings to use the current system playback default.
- Use `cycle add`, `cycle remove`, and `cycle reorder` to script cycle maintenance without editing the full config file.
- Use `diagnostics status` when you need backup, log, or reconnect state for troubleshooting.
- Use `diagnostics history` to inspect recent routine, switch, media, and mute outcomes for the current app session.
- Use `diagnostics history-detail` when you need the full per-operation record for a specific `opId` returned by the
  history list.
- Use `diagnostics export-logs` when you need one zip archive containing the current log plus rotated log backups. Add
  `--redact` to sanitize paths, sensitive fields, and quoted identifiers inside the archived logs as well as the command
  output. Log exports and support bundles report redirected log sources as unavailable and skip their contents.
  Both use the logger's rotation list and skip personal copies with similar filenames.
- `--redact` also hashes routine and trigger IDs, which may contain custom text. Use original IDs from an unredacted
  query when running commands; hashed labels are for diagnostic correlation.
- Use `diagnostics export-bundle` when you need a support zip with status, recent history, media status,
  config validation, sanitized app logs, and redacted updater logs when present. Add `--include-sensitive` only for
  private/local troubleshooting where raw paths and names are acceptable.

### Saved playback groups

Create a group on **Output** in the main window or Quick Mixer, then run these commands with AudioPilot open.

```console
AudioPilot.Cli.exe app group list --json --redact
AudioPilot.Cli.exe app group get "Game night"
AudioPilot.Cli.exe app group adjust "Game night" -5
AudioPilot.Cli.exe app group mute "Game night" on
```

Adjust takes a signed change in percentage points from -100 to 100, excluding zero. It applies to
available sessions only. A partial write can change some levels and return exit code 5.
When a write cannot be confirmed, `mute` is `unavailable` and `maximumPercent` is null in JSON.
Run `app group get` before retrying. An unavailable member never brings in another process or the main output.
Use `app group list --json` privately to find stable IDs. Substitute `id:<group-id>` for the
name to keep targeting the same group after a rename. `--redact` masks group names and omits
usable IDs. Member paths are omitted even without it.

### Controller commands

These commands require the desktop app. Configure a pair in
[Mix balance](USER_GUIDE.md#mix-balance) before adjusting it.

```console
AudioPilot.Cli.exe open mix
AudioPilot.Cli.exe mix get --json
AudioPilot.Cli.exe mix adjust +5
AudioPilot.Cli.exe mix set -25
AudioPilot.Cli.exe mix reset
AudioPilot.Cli.exe target adjust output -2
AudioPilot.Cli.exe target mute output toggle
AudioPilot.Cli.exe target adjust input +2
AudioPilot.Cli.exe target mute input on
AudioPilot.Cli.exe target adjust foreground -2
AudioPilot.Cli.exe target mute "C:\Apps\Player.exe" toggle
```

Positive offsets favor the right side and negative offsets favor the left. Zero restores unchanged
levels. The offset is an integer between -100 and 100. Both sides need active playback to begin.
An unconfigured pair reports `configured: false`. A failed adjustment does not fall back to the main output volume.

For `target`, use `output`, `input`, `foreground`, the full path to an executable or its packaged app ID.
Adjust takes a signed change in percentage points. Mute supports `on`, `off` and `toggle`.
The command output omits app paths, but a literal path can appear in your shell history.

`target mute output` and `target mute input` change just the main output or input.
Use `mute output` or `mute input` for the configured group. Deafen blocks unmuting,
as does an output volume above a configured cap. A microphone hold blocks `target mute input`.

`target adjust output` and `target adjust input` adjust the main output or input volume
using the desktop shortcut behavior, including the volume overlay when enabled. A level
change keeps a muted device muted. Use steps from 0.1 to 100 points with at most one
decimal place.
The separate `volume adjust` commands retain their zero-mutes and positive-unmutes behavior
subject to the safeguards described under [Volume](#volume).

## Watch live state

Start the desktop app, then run one of the following in PowerShell.

```powershell
AudioPilot.Cli.exe watch --json
AudioPilot.Cli.exe watch --json --redact
AudioPilot.Cli.exe watch --json --redact --events volume,mute
AudioPilot.Cli.exe watch --events volume,mute,device,deafen,routine,seek-step,mix --json
```

The first line is a snapshot. Each following newline-delimited JSON record identifies a changed category.
Every record includes the latest complete state. The `--events` filter only selects which changes emit a record.

With `--redact`, the desktop replaces device display names and routine IDs before sending the first snapshot
or any later record over the pipe. Each label shows the trimmed value's length and a short hash. A routine
has the same label in `routines` and `duckingRoutines` for that connection. Each new subscription gets fresh
labels. Use ordinary `watch --json` when automation needs the original IDs.

The CLI stops with exit code 3 if the desktop cannot provide the redacted stream or sends unexpected labels.
It never retries with an unredacted subscription. Review output before sharing it, since levels, mute state,
device generations, automation activity, seek steps and the order of changes remain visible.

```json
{"schema":1,"sequence":1,"event":"snapshot","state":{"output":{"device":"Speakers","volume":40,"muted":false,"generation":1,"scopeMute":"partial"},"input":null,"deafen":false,"deafenPartial":false,"routines":[],"automaticPaused":false,"duckingRoutines":[],"seekStepSeconds":10,"mixOffset":null}}
```

- Volume is a whole percentage. Devices can be null. Unavailable level and mute readings are null.
- `muted` describes the primary endpoint. `scopeMute` describes the group as `muted`, `unmuted`, `partial`
  or `unavailable`. A separate communications endpoint can make the group state differ from the primary reading.
  `deafenPartial` flags an active Deafen session in which full muting cannot be confirmed.
- Each endpoint has a process-local generation number so two devices with the same display name can be distinguished.
  It can restart when the app restarts and does not expose a Windows endpoint ID.
- Routines are active stateful routine IDs. A one-shot command does not create a lasting active state.
  `automaticPaused` indicates that automatic activation is paused. `duckingRoutines` lists the subset of active IDs
  that own a temporary application volume reduction. Changes to either field emit a `routine` event.
- `mixOffset` is the current signed balance or null without a saved pair. The `mix` event omits app and group names.
- `seekStepSeconds` is the current seek distance in seconds, including any temporary selection.
  A change to this distance emits a `seek-step` event. No track titles, tab names or URLs are included.
- Up to four clients can subscribe within the same Windows user session. AudioPilot checks for changes every
  250 ms while connected. Short transitions can coalesce. Sequence numbers restart on reconnect.
- Use Ctrl+C to stop. Exit 2 indicates invalid options. Exit 3 indicates a missing desktop peer, a disconnect
  or an unavailable stream. Reconnect for a new snapshot. Errors go to standard error.
- This command has no audio writes. It does not stream microphone samples, level meters or application paths.

For a working client, see the [Stream Deck plugin](../integrations/stream-deck/README.md).

## Common Automation Recipes

These examples are intentionally short end-to-end flows you can paste into a shell and adapt.

### Switch Then Validate

```powershell
AudioPilot.Cli.exe switch output --json | Out-Null
if ($LASTEXITCODE -ne 0) {
  throw "Output switch failed"
}

$status = AudioPilot.Cli.exe status --json | ConvertFrom-Json
$status.data.availableOutputDevices
```

### Validate Automation Inputs

```powershell
AudioPilot.Cli.exe config validate --file .\backup\settings-export.json --json
if ($LASTEXITCODE -ne 0) {
  throw "Settings import validation failed"
}

AudioPilot.Cli.exe routine check --all --json
```

### Back Up Config

```powershell
# Export under the current working directory so no path override is needed
# The file retains original settings; --redact only sanitizes this command's response
AudioPilot.Cli.exe config export .\backup\settings-export.json --json --redact

if ($LASTEXITCODE -ne 0) {
  throw "Config export failed"
}
```

### Run A Routine From PowerShell

```powershell
$result = AudioPilot.Cli.exe routine run routine-desk --json --redact | ConvertFrom-Json

if ($LASTEXITCODE -ne 0) {
  throw "Routine run failed"
}

$result.data.id
$result.data.appliedOutputDeviceName
```

## Update With Approval

Human-readable update status, progress and command responses follow the CLI language. For scripts,
use `--json` and inspect the phase and error code. The command names and JSON fields stay the same in every language.

Official stable packages include the integrated updater. Development builds without an embedded update policy keep
the manual release link; CLI flags cannot enable that policy. See [updating AudioPilot](USER_GUIDE.md#install-an-update)
for the user flow and safety deferrals.

```powershell
AudioPilot.Cli.exe update check --json
AudioPilot.Cli.exe update status --json
# Replace 1.0.1 with the exact approved version offered for this installation
AudioPilot.Cli.exe update apply --version 1.0.1 --approve --json
```

`check` reads release metadata without downloading a package. `apply` requires a running app and approves download,
verification, installation and restart for that exact version. Exit code `0` means the request was accepted, not that
installation finished. Inspect `update status` for progress and the final outcome before deciding to retry.

`update pause` keeps resumable bytes; `update cancel` discards the managed partial transfer. To continue after a pause,
use `update resume --version 1.0.1 --approve`. Pause/cancel cannot abandon an armed installation or recovery.
An already-running helper can report status and accept transfer controls after the app exits.

## Shell Completion

Generate completion scripts directly from the CLI:

```powershell
AudioPilot.Cli.exe completion powershell
AudioPilot.Cli.exe completion bash
```

Typical setup:

```powershell
# PowerShell: register for the current session
Invoke-Expression (& AudioPilot.Cli.exe completion powershell)
```

```bash
# Bash: source in the current shell
source <(AudioPilot.Cli.exe completion bash)
```

The generated scripts only complete fixed command words and fixed flag values that are part of the documented CLI
surface. They intentionally do not invent dynamic values such as routine ids, device ids, or file paths.

## Help Topics

Use either `AudioPilot.Cli.exe help <topic>` or `AudioPilot.Cli.exe <topic> help` for grouped command help.
For core commands, `help status`, `status help` and `help core` all display the same page.
The [command reference](#commands) lists the full syntax. The notes below explain each topic's behavior.

### core

`AudioPilot.Cli.exe help core` or `AudioPilot.Cli.exe core help`.

show, hide, and exit require a running AudioPilot instance. status can run headlessly. Use --json for structured results
and --redact before sharing diagnostic values.

exit requests normal shutdown, including pending autosave and microphone-hold cleanup. Exit code 0 and shutdown-accepted
acknowledge the request; they do not confirm that the process has exited. Shutdown starts after the acknowledgement
attempt finishes. An accepted exit is not undone if the client disconnects. No running GUI returns exit code 3; an
unreachable instance returns a transport failure without force-killing it.

### update

`AudioPilot.Cli.exe help update` or `AudioPilot.Cli.exe update help`.

status reads update feedback and any active job. check reads stable release metadata without downloading a package.
Automatic checks may stay off.

apply and resume require --approve and the exact numeric release version. They use the existing updater controller,
preserve autosave and microphone guards, and require a running app to begin replacement. Exit code 0 confirms acceptance
of the request. Use update status to check whether installation completed.

Integrated updating requires a packaged update policy; development builds without one retain manual installation. These
commands cannot enable it. Pause/cancel do not interrupt an armed installation or recovery.

### window

`AudioPilot.Cli.exe help window` or `AudioPilot.Cli.exe window help`.

Coordinates and dimensions use physical screen pixels, including the window frame. Status describes the normal restore
bounds; state and visibility are reported separately.

Set accepts partial changes and restores a maximized window to normal. Sizes respect the app minimum and the selected
monitor work area; positions are kept on screen. Omitted dimensions retain their logical size across DPI changes.
Results report the applied bounds.

Reset restores the default size and centers on the visible window's monitor, or the pointer's monitor when hidden or
stopped. Without a running GUI, commands read or update saved placement without opening a window. Layout changes apply
immediately and are independent of settings auto-save.

### completion

`AudioPilot.Cli.exe help completion` or `AudioPilot.Cli.exe completion help`.

Use completion powershell or completion bash to print a shell script generated from the centralized CLI metadata.

### diagnostics

`AudioPilot.Cli.exe help diagnostics` or `AudioPilot.Cli.exe diagnostics help`.

Use diagnostics history to inspect recent routine, switch, media, and mute outcomes for the current app session.

Use diagnostics export-bundle to create a redacted support zip; pass --include-sensitive only for local private
troubleshooting.

Use --detail manifest when you want per-entry archive results in addition to the summary.

### browser

`AudioPilot.Cli.exe help browser` or `AudioPilot.Cli.exe browser help`.

Requires a running AudioPilot instance. Reports registration, listener and pin state along with connection and document
counts. Omits site names, titles, paths and tab IDs. The document limit applies separately to each connection.

### media

`AudioPilot.Cli.exe help media` or `AudioPilot.Cli.exe media help`.

Use media status to check the selected player. Add --json --redact before sharing the result. Append --require-running
to keep commands in the running desktop app.

With AudioPilot running, media open shows Now playing. Choose a player there or use media cycle to pin the next player.
Use media unpin to return to your saved preference. Closing the panel keeps the pin.

media play-pause, next and previous send commands without waiting for playback confirmation.

For automation, media play and media pause do nothing if the player is already in the requested state. They use a toggle
only if direct control is unavailable and the opposite state is clear. Exit code 0 includes accepted requests whose
state is still unconfirmed. These commands show no overlay.

Seeking requires a seekable player. Specify a duration such as 100ms, 1.5s, 1.5m, 1m30s or 1:30. Omit it to use the
session step or media-seek-step-seconds (default 10 seconds, range 0.1 seconds to 60 minutes).

With AudioPilot running, use media seek step to read the step, media seek cycle to advance it or media seek reset to
return to the saved step.

### mute

`AudioPilot.Cli.exe help mute` or `AudioPilot.Cli.exe mute help`.

Omitting the mode toggles mute. Pass --json to return the resulting state. Failed, partial or superseded writes return a
nonzero exit code.

By default, mute output follows selected output roles and mute input covers all default inputs. A mixed toggle mutes
first.

mute deafen requires the desktop app. It mutes all defaults and only restores changes it owns. Append --require-running
to guard other commands.

### listen

`AudioPilot.Cli.exe help listen` or `AudioPilot.Cli.exe listen help`.

Specify on, off, or toggle. Use status to check input monitoring without changing it.

### volume

`AudioPilot.Cli.exe help volume` or `AudioPilot.Cli.exe volume help`.

Use output or input for the main device of that type. Use --device or --device-id to choose another device.

set accepts 0 to 100, and adjust accepts -100 to +100 percentage points, both including decimals, clamping the result to
0-100% (and to any configured per-device output MaxVolumePercent cap while preserving StereoBalancePercent on stereo and
surround outputs). Zero mutes and a positive result unmutes; an adjustment of 0 leaves volume and mute unchanged. JSON
reports fractional percent (and previousPercent for adjust) rounded to up to 3 decimal places. In the running app,
Deafen keeps endpoints muted and active microphone holds retain their mute state while volume changes. Append
--require-running to avoid changing mute state through a standalone volume command if the desktop app closes.

### audio

`AudioPilot.Cli.exe help audio` or `AudioPilot.Cli.exe audio help`.

Requires the running desktop app. Reports known audio safeguards and active routine ownership without changing audio.

### mix

`AudioPilot.Cli.exe help mix` or `AudioPilot.Cli.exe mix help`.

Requires the running desktop app. Use whole percentages from -100 (favor left) to 100 (favor right). Reset returns to
center.

### target

`AudioPilot.Cli.exe help target` or `AudioPilot.Cli.exe target help`.

Requires the running desktop app. Select output, input, foreground, a full executable path or a packaged app ID. For
output and input, adjust preserves mute and takes signed steps of 0.1 to 100 percentage points with at most one decimal
place. target mute output and target mute input affect only the main device. Use mute output or mute input for the
configured scope.

### open

`AudioPilot.Cli.exe help open` or `AudioPilot.Cli.exe open help`.

Requires the running desktop app.

### app

`AudioPilot.Cli.exe help app` or `AudioPilot.Cli.exe app help`.

app explain requires --pid and the running desktop app. Group commands require the running desktop app and select saved
playback groups by name or stable ID (id: followed by 32 hex digits). Other commands except list and route list require
exactly one --pid or --process selector. Process names match exactly, ignoring case and an optional .exe suffix. For
volume and mute, multiple matching PIDs require --pid. For app route, when multiple processes share a name, AudioPilot
narrows to a unique active audio session or resolves multi-process apps sharing the same executable path; processes from
different executables still require --pid.

route list groups active app sessions by device and shows default roles. Add --include-idle to include idle sessions.
Both route list and route get --explain show session settings for playback only. A partial scan retains readable results
and sets observationComplete to false. Use --redact to hide app and device identities.

Add --voicemeeter to route list or route get --explain to inspect assignments in a running mixer. Windows results remain
available if the mixer cannot be read. No audio is captured or changed.

app list shows output sessions by default. Use --input to list processes with input sessions. Both lists include active
and idle sessions. Input discovery is read-only and returns process IDs, names and session counts. The percent and muted
fields are null. It does not read or change input volume. The result's direction identifies the selected inventory.

volume and mute control existing playback sessions for one exact PID across output devices, without changing device
volume or input mute states. Process metadata failures retain readable sessions and mark discovery incomplete. Writes
are rejected before any changes if relevant sessions could not be inspected (app-audio-discovery-incomplete). If a
collected session expires or cannot be read, list/get keeps readable results and returns exit code 3 with
failedSessions; treat the snapshot as incomplete.

Volume set/adjust accept decimals and preserve mute. Adjust adds percentage points to each session separately and clamps
to 0-100. Mute toggle mutes all selected sessions unless all are already muted. Readback reports the highest session
volume (rounded to up to 3 decimal places in JSON) and whether all are muted. Partial failures return exit code 3 and
may have changed some sessions; do not blindly retry adjust or toggle.

app route reads or changes one running process's Output/Input device preference, even without an audio session. set
requires exactly one active --device name or --device-id; duplicate names require an ID. clear restores Windows default
for that direction without changing system defaults, volumes, or mute. Writes cover Console, Multimedia, and
Communications roles and revalidate process identity and device availability.

route get --explain compares active streams with the Communications default. Use --role multimedia or --role console to
compare another default. The report includes all three roles. Use --pid if several processes match without a unique
active one. Multiple or incomplete streams cannot identify a call. --redact hides app and device identities and uses
generic guidance.

route get distinguishes Windows default, an explicit device (including a disconnected one), mixed role preferences, and
unavailable readback. Exit code 0 for a write confirms the saved preference, not immediate stream migration; some apps
must restart audio. Partial, unknown, or unconfirmed writes return 3; inspect the preference before retrying. With
AudioPilot running, manual routing takes priority over matching active routine routing for that direction. Standalone
commands apply once, without monitoring future sessions.

### routine

`AudioPilot.Cli.exe help routine` or `AudioPilot.Cli.exe routine help`.

routine pause suspends automatic activations in the running app until resumed, or for 1 to 1440 whole minutes. Manual
runs and active routine restoration continue. routine resume evaluates current conditions without replaying missed
events. Both require a running app and are session-only.

routine get inspects one routine without running it, including all triggers, conditions, and saved device identities.
Use an id when names are ambiguous. In routine list, the application and schedule fields summarize the first matching
trigger of each type; use routine get for all configured triggers.

routine check inspects current manual-run requirements and targets without applying audio actions or attempting
reconnects. Use --all instead of a selector to check every routine; exit code 3 means at least one check is unavailable,
otherwise 5 means at least one routine is blocked, and 0 means all are ready (including an empty list).

routine next previews the next scheduled occurrence; it does not run the routine or keep the app awake.

routine import merges by default. Pass --replace to replace the full saved routine list.

### config

`AudioPilot.Cli.exe help config` or `AudioPilot.Cli.exe config help`.

config import merges by default. Pass --replace to replace the imported settings snapshot. Add --dry-run to validate the
resulting configuration and preview which saved settings would change. config validate --file checks a JSON or ZIP
replacement import offline, using import defaults and normalization without loading or changing saved settings. It does
not check device availability. Without --file, config validate checks the current configuration and connected devices.

config set accepts --json and --redact after the value. Quote values containing spaces. An explicit empty value ("")
clears a shortcut or another setting that allows an empty value. For get/set, --redact masks the returned value; it does
not change the stored value.

### runtime

`AudioPilot.Cli.exe help runtime` or `AudioPilot.Cli.exe runtime help`.

runtime set and runtime reset require a running AudioPilot instance. Changes last until exit. Reset restores the saved
value where supported or the built-in default. Use runtime reset all to clear every temporary override without saving
settings. Use config set for supported persistent settings. Without a running app, runtime get/list report this CLI
process's defaults.

### network

`AudioPilot.Cli.exe help network` or `AudioPilot.Cli.exe network help`.

Lists currently visible network names for network-trigger routine setup. Use --redact before sharing output because
network names can identify locations.

### devices

`AudioPilot.Cli.exe help devices` or `AudioPilot.Cli.exe devices help`.

devices list midi queries Windows MIDI input ports on demand without opening them and reports whether each port matches
the configured midi-included-ports and midi-excluded-ports filters.

devices find accepts multi-word text and performs a case-insensitive substring search across ids and names.

### references

`AudioPilot.Cli.exe help references` or `AudioPilot.Cli.exe references help`.

Checks saved device and application references without changing settings. Exit 5 means review is needed and 3 means the
scan is incomplete.

### fallback

`AudioPilot.Cli.exe help fallback` or `AudioPilot.Cli.exe fallback help`.

Shows saved policy and the desktop monitor's last settled observations. With the desktop app closed, only saved policy
is available.

### cycle

`AudioPilot.Cli.exe help cycle` or `AudioPilot.Cli.exe cycle help`.

cycle show output includes any configured MaxVolumePercent volume cap and StereoBalancePercent L/R balance on each saved
output device.

cycle set-cap output sets a per-device volume ceiling (1 to 100, or off to clear) and cycle set-balance output sets
per-device L/R balance (-100 to 100, or center/0 to clear) on a configured output device, clamping active output audio
immediately.

cycle reorder expects the full current cycle device list in the new order; the parser rejects blank or duplicate ids,
and execution verifies the configured cycle membership.

### switch

`AudioPilot.Cli.exe help switch` or `AudioPilot.Cli.exe switch help`.

Without a device selector, switching cycles through the configured order. --device matches an exact name
(case-insensitive); --device-id matches an exact ID. Direct targets must be active and need not be in a cycle. Duplicate
names require an ID. Switching respects configured audio roles, Preserve Audio Levels, and Keep Mute State When
Switching. Explicit mute flags override mute preservation.

--reverse cannot be combined with a device selector. --dry-run previews without changing audio; --require-current checks
the current device before switching.

Input switching supports --reverse, --dry-run, and --require-current, but not --mute-input, --mute-output, or --deafen.

### watch

`AudioPilot.Cli.exe help watch` or `AudioPilot.Cli.exe watch help`.

watch --json streams a snapshot and changes while the desktop app is running. Press Ctrl+C to stop.

Filters limit which events trigger a record. Each record includes the full state.

Use --redact to mask device names and routine IDs, including temporary ducking, for this stream.

### wait

`AudioPilot.Cli.exe help wait` or `AudioPilot.Cli.exe wait help`.

Use --output or --input to scope the wait to one device class; the parser rejects passing both flags together, and
omitting both lets either class satisfy the wait.

### startup

`AudioPilot.Cli.exe help startup` or `AudioPilot.Cli.exe startup help`.

startup open is UI-only and requires a running UI host instance.

## Commands

### UI And Lifecycle Commands

```powershell
AudioPilot.Cli.exe completion powershell|bash
AudioPilot.Cli.exe show
AudioPilot.Cli.exe hide
AudioPilot.Cli.exe exit [--json]
AudioPilot.Cli.exe window status|reset [--json]
AudioPilot.Cli.exe window set [--x <pixels>] [--y <pixels>] [--width <pixels>] [--height <pixels>] [--json]
AudioPilot.Cli.exe update status|check|pause|cancel [--json]
AudioPilot.Cli.exe update apply|resume --version <version> --approve [--json]
AudioPilot.Cli.exe startup enable|disable|status [--json] [--redact]
AudioPilot.Cli.exe startup open
AudioPilot.Cli.exe help [all|core|update|window|completion|diagnostics|browser|media|mute|listen|volume|audio|mix|target|open|app|routine|config|runtime|network|devices|references|fallback|cycle|switch|watch|wait|startup]
AudioPilot.Cli.exe version
```

Grouped help is also available as `<topic> help`, for example `AudioPilot.Cli.exe diagnostics help` or
`AudioPilot.Cli.exe volume help`.
When a help topic or grouped subcommand is close to a known value, text-mode parse errors also include a
`Did you mean ...?` suggestion.

### Switching, Refresh, And Direct Control

```powershell
AudioPilot.Cli.exe switch output [--reverse|--device <name>|--device-id <deviceId>] [--mute-input] [--mute-output] [--deafen] [--dry-run] [--require-current <deviceId>] [--json] [--redact]
AudioPilot.Cli.exe switch input [--reverse|--device <name>|--device-id <deviceId>] [--dry-run] [--require-current <deviceId>] [--json] [--redact]
AudioPilot.Cli.exe wait --wait-for-device <deviceId> [--timeout <ms>] [--output|--input] [--json] [--redact]
AudioPilot.Cli.exe refresh [--json]
AudioPilot.Cli.exe diagnostics refresh [--json]
AudioPilot.Cli.exe diagnostics status [--json] [--redact] [--show-paths]
AudioPilot.Cli.exe diagnostics test-process-monitor [--json] [--redact]
AudioPilot.Cli.exe diagnostics history [--limit <n>] [--type routine|switch|media|mute] [--json] [--redact]
AudioPilot.Cli.exe diagnostics history-detail <opId> [--json] [--redact]
AudioPilot.Cli.exe diagnostics export-logs <path.zip> [--json] [--redact] [--detail summary|manifest] [--allow-any-path]
AudioPilot.Cli.exe diagnostics export-bundle <path.zip> [--json] [--detail summary|manifest] [--allow-any-path] [--include-sensitive]
AudioPilot.Cli.exe diagnostics reset-per-app-audio [--json]
AudioPilot.Cli.exe browser status [--json] [--redact]
AudioPilot.Cli.exe media play-pause|next|previous
AudioPilot.Cli.exe media play|pause|cycle|unpin|open [--json]
AudioPilot.Cli.exe media status [--json] [--redact]
AudioPilot.Cli.exe media seek forward|backward [duration] [--json]
AudioPilot.Cli.exe media seek step|cycle|reset [--json]
AudioPilot.Cli.exe mute output|input|deafen [toggle|on|off] [--json] [--require-running]
AudioPilot.Cli.exe listen toggle|on|off [--json] [--redact]
AudioPilot.Cli.exe volume get output|input [--device <name>|--device-id <deviceId>] [--json] [--redact] [--require-running]
AudioPilot.Cli.exe volume set output|input <percent> [--device <name>|--device-id <deviceId>] [--json] [--redact] [--require-running]
AudioPilot.Cli.exe volume adjust output|input <delta> [--device <name>|--device-id <deviceId>] [--json] [--redact] [--require-running]
AudioPilot.Cli.exe audio explain [--json] [--redact]
AudioPilot.Cli.exe mix get|reset [--json] [--redact]
AudioPilot.Cli.exe mix adjust|set <value> [--json] [--redact]
AudioPilot.Cli.exe target adjust <selector> <delta> [--json] [--redact]
AudioPilot.Cli.exe target mute <selector> on|off|toggle [--json] [--redact]
AudioPilot.Cli.exe open mixer|picker|settings|routines|routing|mix
AudioPilot.Cli.exe app list [--input] [--json] [--redact]
AudioPilot.Cli.exe app explain --pid <id> [--json] [--redact]
AudioPilot.Cli.exe app volume get [--pid <id>|--process <name>] [--json] [--redact]
AudioPilot.Cli.exe app volume set <percent> [--pid <id>|--process <name>] [--json] [--redact]
AudioPilot.Cli.exe app volume adjust <delta> [--pid <id>|--process <name>] [--json] [--redact]
AudioPilot.Cli.exe app mute on|off|toggle [--pid <id>|--process <name>] [--json] [--redact]
AudioPilot.Cli.exe app group list [--json] [--redact]
AudioPilot.Cli.exe app group get <name> [--json] [--redact]
AudioPilot.Cli.exe app group adjust <name> <delta> [--json] [--redact]
AudioPilot.Cli.exe app group mute <name> on|off|toggle [--json] [--redact]
AudioPilot.Cli.exe app route list output|input [--include-idle] [--voicemeeter] [--json] [--redact]
AudioPilot.Cli.exe app route get output|input [--pid <id>|--process <name>] [--explain [--role communications|multimedia|console] [--voicemeeter]] [--json] [--redact]
AudioPilot.Cli.exe app route set output|input [--pid <id>|--process <name>] [--device <name>|--device-id <deviceId>] [--json] [--redact]
AudioPilot.Cli.exe app route clear output|input [--pid <id>|--process <name>] [--json] [--redact]
```

### Routine Commands

```powershell
AudioPilot.Cli.exe routine pause [minutes] [--json] [--redact]
AudioPilot.Cli.exe routine resume [--json] [--redact]
AudioPilot.Cli.exe routine list [--json] [--redact]
AudioPilot.Cli.exe routine get <id|name> [--json] [--redact]
AudioPilot.Cli.exe routine next <id|name> [--json] [--redact]
AudioPilot.Cli.exe routine check <id|name>|--all [--json] [--redact]
AudioPilot.Cli.exe routine run|enable|disable|delete <id|name> [--json] [--redact]
AudioPilot.Cli.exe routine create <path.json> [--json] [--redact] [--allow-any-path]
AudioPilot.Cli.exe routine update <id|name> <path.json> [--json] [--redact] [--allow-any-path]
AudioPilot.Cli.exe routine import <path.json> [--merge(default)|--replace] [--json] [--redact] [--allow-any-path]
AudioPilot.Cli.exe routine export <path.json> [--json] [--redact] [--allow-any-path]
```

### Status, Config, And Runtime Commands

```powershell
AudioPilot.Cli.exe status [--json] [--redact]
AudioPilot.Cli.exe watch --json [--redact] [--events volume,mute,device,deafen,routine,seek-step,mix]
AudioPilot.Cli.exe config list [--json]
AudioPilot.Cli.exe config get <key> [--json] [--redact]
AudioPilot.Cli.exe config set <key> <value> [--json] [--redact]
AudioPilot.Cli.exe config export <path.json|path.zip> [--json] [--redact] [--allow-any-path]
AudioPilot.Cli.exe config import <path.json|path.zip> [--merge(default)|--replace] [--dry-run] [--json] [--redact] [--allow-any-path]
AudioPilot.Cli.exe config validate [--file <path.json|path.zip>] [--json] [--redact] [--allow-any-path]
AudioPilot.Cli.exe runtime list [--json]
AudioPilot.Cli.exe runtime get <key> [--json] [--redact]
AudioPilot.Cli.exe runtime set <key> <value> [--json] [--redact]
AudioPilot.Cli.exe runtime reset <key|all> [--json] [--redact]
AudioPilot.Cli.exe network list [--json] [--redact]
```

### Device And Cycle Commands

```powershell
AudioPilot.Cli.exe devices list output|input|midi [--json] [--redact]
AudioPilot.Cli.exe devices get output|input <id|name> [--json] [--redact]
AudioPilot.Cli.exe devices find output|input <text> [--json] [--redact]
AudioPilot.Cli.exe references check [--json] [--redact]
AudioPilot.Cli.exe fallback status [--json] [--redact]
AudioPilot.Cli.exe cycle show|validate|test output|input [--json] [--redact]
AudioPilot.Cli.exe cycle add|remove output|input <deviceId> [--json] [--redact]
AudioPilot.Cli.exe cycle reorder output|input <deviceId...> [--json] [--redact]
AudioPilot.Cli.exe cycle set-cap output <deviceId> <1..100|off> [--json] [--redact]
AudioPilot.Cli.exe cycle set-balance output <deviceId> <-100..100|center> [--json] [--redact]
```

Selector notes:

- `--device-id` always performs an exact ID match.
- `--device` performs an exact active-device name match.
- If multiple active devices share the same exact name, the CLI returns a precondition failure with the matching IDs so
  scripts can disambiguate.
- `devices get` applies the same exact ID-first, exact-name-second resolution used by volume targeting.
- `devices find` performs a case-insensitive substring search across IDs and names and returns ranked matches for
  scripting and validation.
- `cycle reorder` expects the full configured cycle list in the new order. The parser rejects blank or duplicate IDs,
  and execution still verifies that the submitted list matches the configured cycle exactly.

## Exit codes

- `0`: success
- `1`: media seek or explicit play/pause request could not complete (for example, unavailable, rejected, or timed out)
- `2`: invalid command-line usage
- `3`: command could not complete, for example an unavailable UI host, failed audio operation, or failed file export
- `4`: command forwarding failed, expired, or has an unknown outcome
- `5`: resolver or precondition failure after parsing succeeded, for example a missing config/runtime key, an ambiguous
  selector, or no configured cycle devices
- `6`: forwarded protocol mismatch
- `7`: runtime execution failure
- `8`: the command finished, but its output could not be delivered. A forwarded reply over 4 MiB returns
  `forwarded-response-too-large`. A local output write failure reports `output-delivery-failed` with
  `data.executionCompleted: true` and `data.commandExitCode` in JSON mode. Check current state before retrying a
  command that changes it. Cleanup failures are logged separately and preserve the command result.
- `70`: unexpected managed CLI failure
- `71`: launcher helper could not finish starting the app
- `73`: another launch or deployment holds the startup barrier
- `74`: launcher files or deployment state are missing or invalid
- `75`: launcher file access was denied

Native launcher preflight failures use the same JSON error envelope when `--json` is supplied. Their messages never
include installation paths or raw exception text. A managed command's output and exit code pass through unchanged.

## JSON mode (`--json`)

Commands that support `--json` return machine-readable output on `stdout` for both successes and failures, using one
uniform top-level envelope with camelCase property names:

```json
{
  "schemaVersion": "1.0.0",
  "ok": true,
  "data": {},
  "error": null
}
```

When a command fails (nonzero exit code), `ok` is `false`, `error` is always a structured object
`{ "code": "...", "message": "...", "exitCode": <int> }`, and `data` is either `null` or holds command-specific
diagnostic details (such as validation warnings, readiness checks, or partial routine outcomes). In text mode (without
`--json`), exit code `0` writes to `stdout` and nonzero exit codes write to `stderr`. If writing `--json` output to
`stdout` fails (broken pipe), a best-effort `output-delivery-failed` JSON envelope is written to `stderr` with exit
code `8`.

Configuration and routine export files use their separate PascalCase storage format; they are not CLI response
envelopes.

For `refresh`, success returns `ok: true` with a small `{ success, diagCode }` payload in `data`, and failures return
`ok: false` with `error.code = "refresh-failed"` and `error.exitCode = 7`.

To check a call without changing its route, run the app's speaker or microphone test, then use the
matching direction. For example, substitute the PID from `app list` or `app list --input`.

```powershell
AudioPilot.Cli.exe app route get output --process Discord --explain
AudioPilot.Cli.exe app route list output --include-idle
AudioPilot.Cli.exe app route list input --json --redact
AudioPilot.Cli.exe app route get input --pid 1234 --explain --role communications --json --redact
AudioPilot.Cli.exe app route list input --voicemeeter --json --redact
AudioPilot.Cli.exe app route get output --pid 1234 --explain --voicemeeter
```

A successful check means the report was produced. Inspect `data.finding`, `data.observationComplete`,
`data.activeDevices` and each entry in `data.roles`. An unknown preference differs from a confirmed
Windows default. A running stream can be silent. Neither `OtherDefault` nor `Different` proves the app
ignored a setting. For browsers these results describe a process, which can serve more than one tab.

With `--voicemeeter`, check `data.voicemeeter.status` separately from the Windows result. `Closed` means
AudioPilot couldn't reach the Remote server. This can happen during startup. Wait for the mixer to
open and retry. `Ready` means the assignments were readable. The audio engine may still be starting.

`data.voicemeeter.a1SampleRateHz` reports the A1 device rate when two readings agree. A zero rate
can occur while Voicemeeter waits for a startup prompt. Check the mixer and retry. A null or missing
value means the rate could not be confirmed. A positive rate alone cannot establish audibility.

A `Ready` report includes routes for the listed devices or the selected app's active endpoints. `OutsideEdition` means that
Windows exposes a port without a matching strip or bus in the running edition. `Unknown` means the
mapping could not be verified. AudioPilot never starts the mixer or reads its custom labels.

Use `route list input` to see which strips are assigned to a recording bus. Use `route list output`
to see which buses a playback strip feeds. Sources count active playback processes even when
`--include-idle` is set. Only `list` includes their names. A false `sessionsComplete` means the process
list may be incomplete. For an app's playback report, AudioPilot only shows a matched strip if the
same process is still active on it. If the scan is incomplete and the route is missing, retry while
the app is playing. An assignment alone cannot confirm audibility or rule out another capture
path. Check `customBusModes` separately. A Composite patch can route a source even when the normal send is off.

Use `diagnostics history --type routine` for activations, delays, cancellations and deactivation events.
A later `routine-app-audio` entry records whether deferred audio was applied, overridden manually or ended
before the application produced audio.
For a `routine-end` event, `diagnostics history-detail <opId> --json --redact` includes the restoration scope
and counts of newer changes, unavailable sessions, superseded settings and failures. A completed pass can
leave a newer manual volume or mute change in place.

`diagnostics history` and `diagnostics history-detail` include optional `diagCode`, `elapsedMs`, and `details` fields
when the current-session recorder has richer routine or media diagnostics for that operation. For media hotkey
and CLI media-command issues, `diagnostics history-detail <opId>` is the best place to inspect the final overlay phase
and outcome that would otherwise require reading trace logs. Older fields remain stable.

Use `browser status --json` with the desktop app running to check the [browser companion](BROWSER.md).
It reports registration, listener state, elevation and counts without exposing sites, titles or tab IDs.
`pinState` distinguishes a shared, pinned document (`tab`), a vanished document (`missing-tab`),
a desktop player pin (`desktop`) and no session pin (`none`). A shared tab can be unpinned.
A missing tab blocks playback commands until you clear or replace the pin. Use `media status`
to check actual playback. A pin alone cannot guarantee a controllable player on the page.
When both sides support it, `pinnedControls` reports `playPause`, `seek`, `previous` and `next`
for a pinned tab. All four false means only tab mute is available. A null or absent object
means there is no capability report. These flags describe the latest observation. The extension
rechecks the target at command time.
`sharedDocuments` is the total across connections. `fullConnections` counts connections at their
individual limit of 32 documents. Zero shared documents says nothing about saved site permissions.
The command leaves registration, sharing and playback unchanged.

Use `media cycle` to pin the next eligible desktop player or shared browser tab for this session.
Cycling skips duplicate Windows IDs and tabs without a directly controllable player.
See [target selection](BROWSER.md#choose-a-target) for site-specific controls.
Use `media unpin` to return to the saved preference. Both commands require a running desktop app.
With `--json`, success returns only the requested action in `data.action` (`cycle` or `unpin`).
Use `browser status --json` to check the resulting pin without disclosing the player or website.
For automation that relies on a session pin, append `--require-running` as the last option, for example
`media seek forward 5s --json --require-running`. Without this option the standalone CLI cannot see a
temporary pin when the desktop app is closed. It can still operate a Windows player.
A saved website target such as `config set media-preferred-player site:music.youtube.com` requires
the [browser companion](BROWSER.md) and exactly one authorized matching tab. An unavailable or ambiguous
website never falls back to Windows. A pin takes priority until cleared, even after the tab disappears.
Media status can contain page titles and hostnames. Use `media status --json --redact` when sharing output.

For a playing Windows session with a fixed duration, AudioPilot estimates the current position
from the player's last timestamp and playback rate when available. Buffering or delayed updates
can make that estimate inaccurate. A changing position alone does not confirm audible playback.
Shared tabs report the player position directly when available.

Use `media open` to show [Now playing](USER_GUIDE.md#now-playing) in the running desktop app.
Opening or closing the panel leaves playback and the current pin unchanged. Choosing a player in
the panel changes the target for subsequent commands sent to the app. **Use playback settings**
has the same effect as `media unpin`.

Without a pin, media commands, including `media status`, follow **Settings → Global shortcuts → Media → Preferred player**.
Use `media status` privately in automatic mode to find the Windows source ID of the current player.
Copy the exact ID, even if the UI shows a friendly name or an abbreviated suffix. For example,
if Edge reports `MSEdge`, the following commands select it and keep other players untouched when it closes.

```powershell
AudioPilot.Cli.exe config set media-preferred-player MSEdge
AudioPilot.Cli.exe config set media-player-fallback false
```

Use `config set media-preferred-player auto` to return to automatic selection. Set `media-player-fallback`
to `true` to allow Windows selection when the preferred app has no session. The default is `false`.
A paused player remains available. Unsupported commands and ambiguous sessions do not redirect to other apps.

`media play [--json]` and `media pause [--json]` are explicit automation commands.
They work with a running AudioPilot instance or directly through the standalone CLI,
without opening windows or showing overlays. No settings or hotkey bindings are required.
In automatic mode they use Windows' current media session, or the only session / only playing session
when no current session is designated. Ambiguous sessions are rejected. An unsupported
request never falls back to another player or a simulated Play/Pause key.

JSON results contain `data.success`, `data.code`, `data.message`, `data.requestedState`,
nullable `data.observedState`, `data.requestSent`, and `data.confirmed`. States use
Windows' names, such as `Playing` and `Paused`; `observedState` is the last state read
from that same session. Results contain no track metadata or media-source identifiers.
For a shared tab, a website button can report a state even when the underlying player is
unavailable. AudioPilot only confirms playback when it can observe the media element directly.

| Result code | Meaning |
| --- | --- |
| `media-playback-already-in-state` | The requested state was observed; nothing was sent. |
| `media-playback-confirmed` | The player reported the requested state. Playback can still be buffering, stalled or silent. |
| `media-playback-accepted` | The request was accepted but the requested state was not confirmed. |
| `media-playback-unavailable` | The selected browser tab was unavailable or the request could not be sent. |
| `media-playback-unconfirmed` | A browser request was sent but its outcome is unknown. Check the player before retrying. |
| `media-playback-no-session` | No session was available under the current player preference. |
| `media-playback-ambiguous-session` | Windows did not identify one unambiguous target. |
| `media-playback-unsupported` | The selected session does not support the explicit action. |
| `media-playback-rejected` | The selected session rejected the request. |
| `media-playback-busy` | The queue is full or an earlier submitted request is still pending. |
| `media-playback-timeout`, `media-playback-canceled`, `media-playback-failed` | The operation did not complete; `requestSent` indicates whether it had been submitted. |

Seek and explicit play/pause requests remain busy while an earlier native request is unresolved. If Windows confirms
that its media session has disappeared, AudioPilot releases that guard and can target a replacement player. Merely
changing the current player does not release it while the old session still exists. Late results from a removed
session cannot change the replacement player's cached seek position.

Exit code 0 covers the first three results, including accepted but unconfirmed requests.
Check `confirmed` when automation requires observed playback state. Other results return
1, and invalid arguments return 2. Once a request is submitted, a timeout or cancellation
cannot guarantee that the player will not apply it later. The running service blocks
further explicit requests while its previous request is pending; separate headless CLI
processes cannot share that guard. Avoid launching simultaneous headless media commands.

Both execution paths record the result in diagnostics history and log the requested and
observed states, submission/confirmation flags, and elapsed time. Successful outcomes
use Debug; unsuccessful outcomes use Info.

`media seek forward|backward [duration] [--json]` waits for the selected player to accept or reject the position change.
Use tenths of a second from 0.1 seconds to 60 minutes. A plain number means seconds. Use a decimal point in the CLI,
for example `1.5s` or `100ms`. Existing forms such as `90`, `1.5m`, `1m30s`, and `1:30` still work. Quote durations
with spaces, such as `"1m 30.5s"`. Omit the duration to use the running app's current step. Standalone seeks use
the saved `media-seek-step-seconds` (default 10 seconds). Add `--require-running` to insist on the desktop session.
`config set media-seek-step-seconds` accepts the same notation. `config get` and JSON `Hotkeys.Media.SeekStepSeconds`
represent the duration as seconds.

Use `media seek step` to read the current step, `media seek cycle` to advance once and `media seek reset` to
return to the saved step. All three require the running app and return a duration such as `30s` or, with
`--json`, a numeric `data.seekStepSeconds`. They work without an assigned shortcut or active player.
Cycling and resetting leave playback and the saved default alone. An explicit seek duration applies only once.

Set `media-seek-cycle-steps` to 2 through 8 distinct durations. Quote the list to protect its semicolons in PowerShell.
AudioPilot sorts the durations from shortest to longest and wraps around. The saved step is always included
once, even if omitted from all eight choices. `config get media-seek-cycle-steps` returns the configured list.
`media seek step` returns the active duration.

```powershell
AudioPilot.Cli.exe config set media-seek-cycle-steps "5s; 10s; 30s; 1m"
AudioPilot.Cli.exe media seek cycle --json
AudioPilot.Cli.exe media seek backward --require-running
AudioPilot.Cli.exe media seek reset
```

For forward and backward seeks, JSON uses the normal envelope with `data.success`, `data.code`, `data.message`, and nullable
`data.previousPositionSeconds`/ `data.targetPositionSeconds`. The previous position is the estimate used to calculate
the seek; the target is the requested destination, not a verification that playback reached it. Text output displays the
same `before → after` times as the overlay. Track metadata used by the overlay is not included in the seek JSON. Exit
codes are 0 for acceptance or a seek boundary, 1 for unavailable/rejected/uncertain results, and 2 for invalid
arguments.

Seeking follows the same session selection as `media play` and `media pause`. If the selected player disables
seeking or loses its timeline, AudioPilot leaves other players untouched. It never simulates keystrokes.
Do not automatically retry an uncertain result.
`media-seek-position-pending` means the player has not updated its timeline after accepted seeks. AudioPilot
waits for a fresh position before sending more. `media-seek-timeline-unavailable` means the selected player reports
seeking support but supplies no valid position range. This can happen when a browser loses its timeline after a seek,
independently of window focus. Seeking resumes on a subsequent request once the player reports a usable timeline again.

Seek results from both the running app and standalone CLI include the result code, requested offset, previous/target
positions, and elapsed time in logs. Unsuccessful results are logged at Info level; missing-timeline diagnostics include
the reported bounds, and Debug adds successful results, session selection, and normal timeline snapshots. Media source
identifiers follow the log-redaction setting.

`hasSession: false` means AudioPilot could not obtain a readable Windows media session; audio may still be playing in an
app that is not exposing one. A detected session can also have missing title/artist fields, including when the player
does not return metadata within the bounded wait. Available playback state can still be shown. Media overlay history uses
`media-overlay-no-session` for unavailable session context and `media-overlay-metadata-unavailable` for missing track
details; neither confirms that playback stopped or a transport command failed.

`diagnostics export-logs --json` reports `partialExport` when an input disappears, is unavailable, or exceeds
an export limit. `truncatedCount` counts truncation notices, including a single notice for a backup count limit.
Use `--detail manifest` to see which entries were affected. A shortened log containing an omission notice still
counts toward the number of files and bytes in the ZIP.

`diagnostics export-bundle --json` returns `diagCode = "diagnostics-export-bundle-success"`, `redactionMode`,
`partialExport`, `collectionIssueCount`, `fileCount`, and `exportedBytes`. Use `--detail manifest` when automation needs
the per-entry export results and `collectionIssues` list.

The archive's `manifest.json` also identifies the app build, Windows version, operating system and process
architectures, and .NET runtime. Redacted logs retain playback state, position, and existing anonymous identifiers for
troubleshooting.

If a log cannot be read, the bundle still includes the available diagnostics and marks the export as partial. The
manifest records the failed entry's exception type and HRESULT without its exception message or source path. A failure
to write the archive fails the export and preserves any existing destination file.

Failures while collecting optional diagnostics also mark the bundle partial. `CollectionIssues` in the archive
manifest identifies the affected entry, diagnostic code, and exception type. No exposed media player is an ordinary
result, not a collection failure. Missing log files can be expected when logging is disabled.

That manifest uses PascalCase keys and its own `SchemaVersion` of `"1.0"`. Files under `diagnostics/` use the normal
CLI envelope. The manifest's `ExportFileName` is anonymized unless `--include-sensitive` is requested.

Config and runtime commands use the same split:

- Missing command words or values are invalid usage and return exit code `2`. Required values cannot be empty or begin
  with `--`; prefix a relative file path with `./` if its filename begins with `--`.
- Unknown keys and rejected values are post-parse contract failures and return exit code `5`.

## Redaction mode (`--redact`)

`--redact` is a global opt-in privacy flag for output-producing commands.

- Default CLI behavior stays rich. Names, labels, and trigger targets are shown unless you request redaction.
- Use [`watch --json --redact`](#watch-live-state) to mask names and routine IDs starting with the first snapshot.
- `config set redact-log-content true|false` controls persisted application log redaction in `settings.json`; it does
  not change CLI command output by itself.
- Redaction preserves JSON property names, object shape, and operation IDs (routine and trigger IDs are hashed). Device
  IDs are anonymized along with names; use unredacted output when a script needs an actual device selector.
- Sensitive display values are anonymized instead of removed. This includes routine names, device names, trigger app
  paths, process names, and config import/export paths.
- `diagnostics status` already redacts absolute paths by default. `--redact` is stricter and keeps paths anonymized even
  if `--show-paths` is also passed.
  Settings backup counts and filenames cover the recovery candidates, including a pending backup when present.
- A warning containing embedded line breaks may appear as one anonymized label to prevent part of a private value
  from appearing as a separate line.
- `diagnostics export-bundle` is redacted by default and intentionally does not accept `--redact`; pass
  `--include-sensitive` only when you want raw local paths, names, and log content in a private bundle.
- `config export` and `routine export` retain raw settings in the exported file even with `--redact`; that flag only
  anonymizes their command response. `diagnostics export-logs --redact` also sanitizes the archived log contents.
- `config get` and `runtime get` accept `--redact` for consistency, although many keys do not currently expose sensitive
  display values.

Use `--redact` when you need one CLI invocation to avoid printing raw values.
Use `config set redact-log-content false` only when you intentionally want
background app logs to write raw identifiers until you turn that persisted
setting back on.

## Explain audio and check references

```powershell
AudioPilot.Cli.exe audio explain --json
AudioPilot.Cli.exe app explain --pid 1234 --redact --json
AudioPilot.Cli.exe references check --redact --json
```

Both `explain` commands report what the running app knows about Deafen, output and input mute,
microphone holds and active routines. In JSON, `outputMuted` and `inputMuted` are true only for a fully muted scope.
Use `outputMuteState` and `inputMuteState` to distinguish
`muted`, `unmuted`, `partial` and `unavailable`. During Deafen they cover all defaults.
Check `deafenPartial` before treating an active session as fully muted.

Each routine lists its triggers, whether it restores audio on
deactivation, and the previous and applied levels it still owns. The `routes` array includes the process ID,
audio direction and saved device name for each applied route, including child processes. Manual overrides
remove the affected routes. Levels and reductions are percentages. During a fade the reduction reflects
the latest applied level. The commands do not query hardware again. The PID filter keeps global safeguards
visible and limits routines to matching levels or routes. An empty list does not establish whether a process
is running. Redaction hides routine and device names, omits trigger descriptions and clears process IDs.

`references check` reviews saved device and application targets without modifying settings. JSON includes
`complete` and a `references` array with each finding's kind, name, target, status and affected settings
(`uses`). Exit code `0` means no issues were found, `5` means some references need review, and `3` means the
scan was incomplete. A disconnected device can be temporarily unavailable. Review the results in Diagnostics
before choosing a replacement.

## Routines

Pause automatic activations in the running app without changing saved settings:

```powershell
AudioPilot.Cli.exe routine pause 30 --json
AudioPilot.Cli.exe routine pause --json
AudioPilot.Cli.exe routine resume --json
```

The optional duration is a whole number from 1 to 1440 minutes. Omitting it pauses until resumed; another pause replaces
any existing deadline. Both commands require a running AudioPilot instance and report `automaticPaused`,
`automaticResumeUtc`, and `hasAutomaticRoutines` in JSON. Manual runs remain available, and active routines can still
end and restore normally. Resuming evaluates current conditions without replaying missed events. Pauses end when the
app exits; an already-resumed state is a successful no-op.

Routine selectors accept an exact routine id or an exact routine name. If multiple routines share the same name, the CLI
returns a precondition failure and requires the id.

### Routine file formats

- `routine create` and `routine update` accept a JSON file containing exactly one `AudioRoutine` object.
- `routine import` accepts either the `routine export` envelope shape (`SchemaVersion` plus `Routines`) or a raw JSON
  array of `AudioRoutine` objects.
- Envelopes use schema `1.0.0` and accept only `SchemaVersion` and one payload field (`Routine` or
  `Routines`). Unknown properties are rejected and property names are case-insensitive.
- Routine targets can be output devices, input devices, optional Communications-role output/input devices
  (`CommunicationsOutput`, `CommunicationsInput`), output volume, input volume, per-app playback volume and
  mute (`AppVolumePercent`/`AppMuteAction` when `RouteToApplication` is `true`, or multi-app `AppAudioRules` usable in
  any routine), output/input mute actions, input monitoring (`InputMonitoringAction`), or any supported combination.
  Volume targets accept 0 to 100 with at most one decimal place.
- Optional automatic trigger delay (`TriggerDelaySeconds`) accepts `0` to `60` seconds (`0` runs immediately).
- Scheduled times must use whole minutes; seconds or fractional seconds are rejected.
- If neither `--merge` nor `--replace` is passed, `routine import` merges by default.
- `routine import --merge` replaces matching routine ids and appends new ids.
- `routine import --replace` replaces the entire saved routine list.
- Routine files can retain enabled automatic triggers. Review `InputMonitoringAction`, device routing and
  restoration before importing. Shared presets start disabled.

### Routine output shape

`routine run` reports an unavailable application state with exit code 3 instead of claiming the app is not running.
On success, if the routine has per-app rules, JSON includes `anyAppAudioRuleApplied`. It is true when at least
one rule applied, even if the preference already matched. The `appAudioRules` list describes the configuration.
A manual run skips closed apps and does not wait for them to launch. Use `routine check` to preview individual targets.
On failure, JSON includes per-action volume, mute, per-app audio, input monitoring (`inputMonitoringSucceeded`,
`inputMonitoringFailureDetail`), and communications outcomes alongside device-switch outcomes;
`partialFailure` covers all actions. Missing or null outcomes mean the action was not attempted or its result was not recorded.

`routine list` reports a summary of saved triggers and targets. `routine get <id|name>` inspects the complete
configuration of one routine without running it, changing audio, or writing an export file. It also works when the UI
app is closed.

With the [OBS Studio connection](USER_GUIDE.md#connect-obs-studio) enabled in the running desktop app,
`status --json` includes `data.obs.status`. Only a connected observer supplies `streaming`, `recording`,
`paused` and `reconnecting`. The OBS block is omitted for `--redact`, disabled connections and standalone
headless status. No command accepts or prints the server password.
After OBS ends the session with **Kick**, `data.obs.status` is `SessionInvalidated`. This gives no
information about whether a stream or recording stopped. Choose **Retry** in AudioPilot to reconnect.

In `routine get --json`, an `ObsStudio` trigger uses `obs` to select `Streaming`, `Recording` or `Either`.
`conditions.obs` also accepts `Idle`, `NotStreaming` and `NotRecording`. The `required-obs` check
returns unknown without a live connection. A trigger by itself does not restrict manual runs.

For each playback level trigger, the text report shows its position in the trigger list, application,
threshold, minimum signal duration, quiet time and cooldown. Use `--redact` to hide application paths.

`routine get --json` returns one object under `data`, including volume percentages, `appAudioRules`, application title
filters, network matching, schedule days and time zone, and the scheduled reminder setting.
Schedule days are a sorted array of weekday names, and schedule time uses `HH:mm`.
Use `--redact` to anonymize names, device IDs, app paths, title filters, and network names.

If the conditions need repair, the response includes `conditionsRequireRepair: true`. An unreadable block
appears as `conditions: null` to avoid exposing the original data or presenting it as an empty set of requirements.
Use `routine check --all` to find blocked routines.

For example, `AudioPilot.Cli.exe routine get "Desk" --json --redact` produces a shareable configuration snapshot. A
missing or ambiguous selector returns exit code `5`; IDs take precedence over names.
Use `routine export` for a file in the editable storage format.

`routine check <id|name> [--json] [--redact]` inspects current manual-run readiness without executing the routine.
It reports all unmet requirements, unavailable or ambiguous device targets, and whether application routing requires
a running target app. Volume/mute actions without an explicit target check the current default endpoint. Requests
forwarded to the GUI also check its current deafen and microphone-hold restrictions. Device discovery is reused within
the check. It does not reconnect devices, apply routes, change audio, save the routine, or update last-run history.

Exit code `0` means the inspected requirements and targets are ready, `5` means the routine is blocked or waiting for
its target app (or no unique routine matches the selector), and `3` means a required read could not be completed. JSON reports
`checkedUtc`, `ready`, `routingState`, and individual `checks`. Redaction hides routine names and requirement/target
values. The `routingState` field describes the primary application target. A running primary target is reported
as `app-running-audio-not-checked` because routing can still wait until it produces audio. For individual rules,
look for `app-route` checks. A closed app is skipped in the current snapshot even if its rule has
`RouteOnLaunch` enabled. Different device preferences across audio roles block the affected route.
Readiness is a snapshot, not a guarantee that a later write will succeed. Automatic trigger delivery is not tested.

A ready result includes a read-only `changes` preview of explicit actions. Each row carries `area`, an optional
`target`, `before`, `after` and `status`. Levels are percentages, mute and monitoring are booleans, and device
names are strings. `--redact` hides names in all three value fields. A route following the system default
has `wasDefault: true`. When an `input-monitoring-output` row resets a saved destination to follow the system
default, it has `usesDefault: true` and `after: null`. Other rows omit `usesDefault`.
A separate `role` distinguishes console and multimedia defaults when they differ. A
nonzero `fadeMilliseconds` describes a planned volume fade. A changed app volume can also include
`returnFadeMilliseconds` when restoration is enabled and has its own timing. Zero means immediate restoration.
This describes the automatic routine's configuration. A manual run does not wait for a trigger to end.
Session rows reflect current playback, without
waiting for new sessions or predicting whether a routing write will succeed. Each routine in a batch uses
the same starting snapshot.

| Status | Meaning |
| --- | --- |
| `change` | The requested value differs from the current one. |
| `unchanged` | The observed value already matches. |
| `unknown` | A preview read was unavailable. This alone does not change the readiness exit code. |
| `skipped` | No running process matched the app rule. |
| `waiting` | There is no matching playback session right now. |
| `overlap` | An earlier rule already targets every matching session. |

A blocked or unavailable check returns an empty preview. See `checks` for the reasons.

Use `routine check --all --json` to inspect every configured routine, including disabled routines. The batch reuses
device discovery and returns each routine's result in `data.results`. An unavailable check returns exit code `3`;
otherwise, any blocked routine returns `5`, and all-ready or empty batches return `0`. No routines are executed.

```powershell
AudioPilot.Cli.exe routine check "Desk" --json --redact
```

`routine next <id|name> [--json] [--redact]` previews the next occurrence strictly after the current time for an enabled
scheduled routine with audio targets.
It reports `occurrenceUtc`, `occurrenceLocal` with its UTC offset, the effective `timeZoneId`, and `reminderUtc` when
reminders are enabled. An opted-out reminder is `null`.
For ranges, `occurrenceEndUtc` gives the end of the upcoming occurrence. `currentRangeEndUtc` gives the latest end
among currently matching schedule ranges, even if requirements prevented activation.
Weekday and daylight-saving handling match the scheduler: missing clock times advance to the first valid minute, and
repeated clock times use the earlier occurrence once.

This is a schedule preview. AudioPilot must be running and awake to execute it; device availability is not tested. The
reminder time is the planned one-minute warning and may already be past when queried during that final minute.
Disabled, unscheduled, or targetless routines return exit code `5`. If no valid occurrence exists within the next two
weeks, the command also returns `5`.

```powershell
AudioPilot.Cli.exe routine next "Morning speakers" --json --redact
```

- Text output includes target summary, hotkey, combined trigger summary,
  optional application target, optional restore-on-exit hint, optional app-only
  output scope, optional conflict summary, tray visibility, and routine id.
- JSON output includes `triggerMode`, `usesApplicationTrigger`, `triggerAppPath`,
  `restorePreviousAudioOnDeactivate`, `routeToApplication`, `showInTrayMenu`,
  `triggerSummary`, and `conflictSummary` for each routine. Scheduled routines also report `scheduleTime`,
  `scheduleDays`, `scheduleTimeZone`, and `notifyBeforeScheduledRun`.
- `routine run --json` returns the same trigger metadata alongside the applied device results so automation can
  correlate the run with the saved routine definition.

### Multiple automatic triggers

`Triggers` is the routine's single collection of automatic triggers, with up to 16 entries. All use OR: any
matching trigger can activate the shared actions. An empty collection means manual-only. Use `routine create`
or `routine update` with a JSON file, or edit them in the routine editor. `routine get --json` and exports
include the complete collection; list/run summaries show the combined triggers.

For example, a routine that activates while either a game or Steam Big Picture is open:

```json
{
  "Name": "Gaming volume",
  "OutputVolumePercent": 45,
  "RestorePreviousAudioOnDeactivate": true,
  "Triggers": [
    { "Id": "game", "Kind": "Application", "AppPath": "C:\\Games\\Game.exe" },
    { "Id": "steam", "Kind": "SteamBigPicture" }
  ]
}
```

Each trigger has a unique `Id` (generated when omitted) and a `Kind` other than `Hotkey`. Its optional fields include
`AppPath`, `ApplicationMode`, `TitlePattern`, `TitleMatchMode`, `Time`, `Days`, `TimeZoneId`, `NotifyBeforeRun`,
`NetworkName`, `NetworkDirection`, `Device`, `DeviceTransition`, `PlaybackSignal`, `Speech`, `Website`, `EndTime`,
`Activity` and `PowerSource`.
`Time` uses `HH:mm:ss`. `Days` contains day
names, with an empty array meaning daily. Duplicate definitions and invalid fields are rejected by validation.
Trigger IDs survive edits and removal of other entries; no entry has a reserved first-trigger identity.

For a [website activity trigger](BROWSER.md), use `"ApplicationMode":"WebsiteActive"` and `"Website":"meet.google.com"`.
Omit `AppPath`. Authorize the site in the extension separately. Settings cannot grant site access.

Application triggers accept six `ApplicationMode` values. `"AppLaunch"` is the default.
`"PlaybackActive"` and `"CaptureActive"` follow running playback and input sessions, including silent streams.
`"CaptureActive"` means the app is using an input. Windows cannot tell AudioPilot whether the app saves
the audio. For playback only, add a `PlaybackSignal` object to the trigger to require a minimum level.
Its integer fields are `ThresholdDb` (−60 to −1 dBFS, default −35), `QuietMilliseconds` (100–10000, default 750),
`MinimumActiveMilliseconds` (0–5000, default 100) and `CooldownMilliseconds` (0–30000, default 0).
Optionally set `ReleaseThresholdDb` from −63 up to 1 dB below `ThresholdDb`. Omit it to follow the
activation threshold by 3 dB. For example, with `"ThresholdDb":-35,"ReleaseThresholdDb":-45`, activation
starts at or above −35 dBFS and the quiet timer starts strictly below −45 dBFS.
The text output of `routine get` shows the effective release level and whether it is automatic or fixed.
In JSON, an omitted `releaseThresholdDb` means automatic, even if the effective level matches a fixed value.
For speech-based ducking use `"Speech":{"Source":"Application","Sensitivity":"Balanced"}` instead of `PlaybackSignal`.
Sources are `Application`, `Microphone` (omit `AppPath`) and `Conversation` (either source). Use `MicrophoneId`
for a fixed input, or omit it to follow the default. Sensitivity can be `Sensitive`, `Balanced` or `Strict`.
The same timing ranges apply with defaults of 96 ms minimum speech, 1000 ms quiet and no cooldown.
For `Conversation`, optionally set `MicrophoneSensitivity` and `MicrophoneMinimumActiveMilliseconds`
(0–5000). Each omitted value follows its playback setting. Both sources share quiet time and cooldown settings.

For `Application` or `Conversation`, set `"RequireAppCapture":true` inside `Speech` to limit analysis to
periods when the selected app has an active input stream. The default is false. This check includes
silent input streams and applies to both sources in a conversation. Separate input and playback
processes can qualify if both match the selected executable path or packaged app ID. AudioPilot listens for Windows
session changes and checks again every second while this restriction is enabled and authorized.
If input activity stops or cannot be verified, AudioPilot releases the restricted analysis sources.

Enable restoration and specify only volume reduction rules. The CLI cannot grant sample access.
Authorize the trigger in the editor for this session. Automatic speech transitions are excluded from watch.
See [audio activity and ducking](AUDIO_ACTIVITY.md) for lifetime and restoration behavior.
Use `"ProcessFocus"` for foreground windows or `"AppExit"` for a one-time action when an application closes.
Focus mode can also match `TitlePattern` using `TitleMatchMode`. Exit mode runs once after the last matching instance
closes, without keeping a restoration lifetime open. Startup, configuration changes, and resuming automatic routines
establish a baseline rather than replaying past exits. An uncertain process identity does not confirm an exit.

For example, apply an output volume after the last matching game instance closes:

```json
{
  "Name": "After the game closes",
  "OutputVolumePercent": 35,
  "Triggers": [
    { "Id": "game-closed", "Kind": "Application", "AppPath": "C:\\Games\\Game.exe", "ApplicationMode": "AppExit" }
  ]
}
```

Overlapping stateful triggers apply actions once and keep the original restoration snapshot until the final active
trigger ends. One-time events do not extend that lifetime and skip reapplying an already-active routine. Manual runs
can explicitly reapply its actions. `routine next` considers all schedules and returns the earliest occurrence;
its JSON `triggerId` identifies that schedule.

### Device availability and conditions

For **Audio device change**, use `{"Kind":"DeviceChange"}` for any connection or disconnection.
To react only when an input disappears, add this object to `Triggers`.

```json
{
  "Kind": "DeviceChange",
  "DeviceChange": { "Scope": "Input", "Transition": "Disconnected" }
}
```

Specify both `Scope` (`Any`, `Output` or `Input`) and `Transition` (`Connected`, `Disconnected` or `Both`).
Filtered changes compare complete device inventories after refresh. Multiple changes in a refresh
can produce a single run. Switching defaults alone does not match these filters.

For one specific device, add a `Triggers` entry with `Kind: "DeviceAvailability"`, `Device` and `DeviceTransition`.

- `Connected`, `Disconnected` and `Both` track Windows endpoint availability.
- `BecomesDefault` and `StopsBeingDefault` track the configured default for that direction.
- `BecomesCommunicationsDefault` and `StopsBeingCommunicationsDefault` track the communications role.

Startup and trigger edits establish a baseline without firing. A routine cannot change the same
default role it watches. Availability and default changes are separate events.
Default-role triggers normally check 450 ms after the latest watched role notification. After sleep,
the first comparison also waits until at least five seconds after wake. A temporary fallback that
reverts before the check does not fire the trigger. These checks precede any `TriggerDelaySeconds`.

Conditions apply to both manual and automatic execution. Every selected requirement must pass.
For example, switch to the dock when it becomes available, but only while the headset is unavailable:

```json
{
  "Name": "Dock without headset",
  "OutputDeviceId": "dock-endpoint-id",
  "OutputDeviceName": "Dock speakers",
  "Triggers": [
    {
      "Id": "dock-connected",
      "Kind": "DeviceAvailability",
      "Device": { "Id": "dock-endpoint-id", "Name": "Dock speakers", "Playback": true },
      "DeviceTransition": "Connected"
    }
  ],
  "Conditions": {
    "Device": { "Id": "headset-endpoint-id", "StableId": "optional-stable-id", "Playback": true },
    "DeviceAvailable": false
  }
}
```

`DeviceAvailable` defaults to `true`; set it to `false` to require absence. Set `DeviceMustBeDefault: true` to require
the selected endpoint to be AudioPilot's current default for its Output/Input detection role.
Use `DeviceMustBeCommunicationsDefault` instead for the communications role. Set `DeviceMuted`
to `true` or `false` to require a muted or unmuted device. Omit it to accept either. These checks
require an available device. Use the same fields with a `Second` prefix for the opposite direction.
Matching uses the endpoint ID first, then a unique stable ID. Names alone do not match.

`DefaultOutputMuted` and `DefaultInputMuted` check the current defaults without a device selection.
`Website` takes an exact lowercase hostname. `WebsiteAudioRequired` defaults to `true`.
Setting it to `false` requires a `Website` to check for silence.
Both values require a [shared tab](BROWSER.md). A standalone CLI without that shared state
cannot satisfy either condition. Redacted routine details mask the hostname.

On `DeviceActivity`, or ordinary `PlaybackActive` and `CaptureActive` application triggers,
`ReleaseDelaySeconds` accepts 0 (immediate), 1, 2, 5 or 10. Omit it for signal and speech triggers.

Set `Playback: false` for an input endpoint. `ApplicationPath` accepts a full executable path or packaged app AUMID.
`ApplicationStateRequired` defaults to `true`; set it to `false` to invert the selected app check.

For `ApplicationState: "Foreground"`, use `ForegroundTitlePattern` with `ForegroundTitleMatchMode`
(`Contains` by default, `Exact`, `Wildcard` or `Regex`). Omit the pattern to check just the app.
For example, the following requirement matches a particular meeting window.

```json
{
  "Conditions": {
    "ApplicationPath": "C:\\Apps\\Chat.exe",
    "ApplicationState": "Foreground",
    "ForegroundTitlePattern": "Team Meeting*",
    "ForegroundTitleMatchMode": "Wildcard"
  }
}
```

Matching ignores case. Wildcards use `*` for any sequence and `?` for one character.
With `ApplicationStateRequired: false`, the app and title match is inverted as a whole.
If the app matches but a required caption cannot be read reliably or pattern matching times out,
both polarities skip. Use a shortcut to test this while the target window is in front.
The terminal itself may be the foreground app when invoking the CLI.

`ConnectedNetwork` selects an exact network name, including letter case (`Office` and `office` are distinct).
`NetworkMustBeConnected` defaults to
`true`; set it to `false` to require disconnection. These flags apply only when their corresponding target is set.
Failed discovery remains unknown: an unreadable process or network list does not satisfy a negative requirement.
An ambiguous stable ID, incomplete inventory or failed device query likewise does not prove absence.
`routine get` and exports include these fields; `--redact` masks
identifiers, names, paths, hostnames, network names and window title patterns in routine details.

An unmet or unreadable requirement returns exit code `5`, before any reconnect, switch, routing, or volume action.
JSON error codes identify `routine-condition-device-unavailable`, `routine-condition-device-available`,
`routine-condition-device-not-default`, `routine-condition-app-not-running`, `routine-condition-app-running`,
`routine-condition-network-disconnected`, `routine-condition-network-connected`, `routine-condition-unavailable`,
`routine-condition-invalid`, `routine-condition-device-not-communications-default`,
`routine-condition-device-mute`, `routine-condition-website`,
`routine-condition-power`, `routine-condition-device-idle`, `routine-condition-device-busy`,
`routine-condition-app-playback`, `routine-condition-app-recording`, `routine-condition-app-foreground`.
Conditions are checked before actions, not continuously: they do not start or end a lifetime on their own.
Every incoming trigger rechecks requirements, including before joining an already-active routine. Joining does not
reapply actions. An explicit manual run also rechecks requirements.

### Activity, power and range settings

- Use `SecondDevice`, `SecondDeviceAvailable` and `SecondDeviceMustBeDefault` for the opposite direction
  alongside `Device`. For example, require both a default output and an available microphone.
- With `ApplicationPath`, choose `ApplicationState` from `Running` (default), `Playback`, `Recording` or
  `Foreground`. `Recording` checks for an active input stream, even if silent.
  `ApplicationStateRequired: false` negates the chosen state.
- Set `Conditions.PowerSource` to `PluggedIn` or `Battery` to restrict execution. A trigger with
  `Kind: "PowerSource"` uses the same values, or `Any` for both transitions. It ignores the initial reading.
- A `Scheduled` trigger with `Time: "22:00:00"` and `EndTime: "07:00:00"` stays active overnight.
  Weekdays refer to the start. Omit `EndTime` for a single run.
- Use `Kind: "DeviceActivity"` with `Activity` as below to react to streams. The same `Activity` object
  under `Conditions` checks for activity at execution. To require idle, include both `Activity`
  and `ActivityRequired: false` in `Conditions`.
  Choose `Playback: true` for output, `false` for input. Set `DefaultOnly: true` for the current default,
  supply a matching `Device` reference for a specific endpoint, or omit both for any endpoint.
  A running stream can be silent. AudioPilot ignores its own process and system sound sessions. Unknown
  activity cannot satisfy either an active or an idle requirement.

```json
{
  "Triggers": [
    { "Kind": "DeviceActivity", "Activity": { "Playback": false, "DefaultOnly": true } }
  ],
  "Conditions": { "PowerSource": "PluggedIn" }
}
```

### Time/day conditions

`Conditions.TimeWindow` optionally gates both manual and automatic actions. Example:

```json
{
  "Conditions": {
    "TimeWindow": {
      "Start": "22:00:00",
      "End": "02:00:00",
      "Days": ["Monday", "Tuesday", "Wednesday", "Thursday", "Friday"],
      "AllDay": false,
      "TimeZoneId": "Eastern Standard Time"
    }
  }
}
```

This is a condition fragment, not a complete routine. Times use whole minutes, include the start, and exclude the
end. Overnight weekdays refer to the start day: Friday 22:00–02:00 includes early Saturday. Empty `Days` means every
day. `AllDay: true` ignores the times and checks only the weekday. Equal times require `AllDay`; invalid time zones
or weekdays are rejected. The saved zone follows daylight-saving changes. An outside-window run returns exit code
`5` with `routine-condition-outside-time-window`. Conditions do not independently start or stop routines.

### Shared-hotkey groups

Set `HotkeyCycleGroup` to the same nonempty name and `Hotkey` to the same binding on each member. Group names are
case-insensitive and limited to 40 characters. Shortcut identity uses canonical modifier order, so `Ctrl+Alt+R` and
`Alt+Ctrl+R` are equivalent. Validation rejects inconsistent bindings, including disabled members;
when changing a group through JSON, update its members together in one routines import or settings import.

The GUI registers the group once. Each press advances in saved `DisplayOrder`, skipping disabled or ineligible
routines. Failed actions stop the press; only success advances its in-memory position. Busy presses are dropped.
CLI `routine run`, including GUI-backed requests, continues to run the named routine directly. An empty group
preserves individual-hotkey behavior. Exports and `routine get` include the group; `--redact` masks its name.

### Trigger behavior

- `AudioPilot startup` runs once after the app finishes booting.
- `Steam Big Picture` activates a routine while Steam Big Picture is visible.
- **Audio device change** runs once for the selected [device event](#device-availability-and-conditions).
  **Audio device activity** stays active while a matching stream runs, even during silence.
- A routine can combine any automatic trigger with an optional `Hotkey` and `ShowInTrayMenu`. A manual-only routine uses
  `Triggers: []` in JSON (no automatic triggers in the editor). Hotkeys and tray entries are optional;
  `routine run` and the GUI's **Run now** can run it directly.
- `restorePreviousAudioOnDeactivate` records the previous default output and input before activation and restores those
  defaults when the last active stateful trigger ends.
- `RouteToApplication` selects application routing for either output or input, with any trigger kind.
  `TargetAppPath` is required. Use an executable path or packaged-app AUMID. The trigger’s `AppPath` independently selects
  the application that activates an Application trigger. When `RouteToApplication` is `true`, optional `AppVolumePercent`
  (0 to 100 with at most one decimal place) and `AppMuteAction` (`Unchanged`, `Mute`, or `Unmute`) target that
  application's playback sessions separately from system/device volume and mute actions.
- `AppAudioRules` optionally lists up to 16 per-application audio rules. Each specifies an `AppPath` and one or
  more actions. Optional `Output` and `Input` device references set routing. With either device, set
  `"RouteOnLaunch": true` to also apply the selected devices once per detected launch during an active
  automatic routine in the desktop app. This defaults to false. If Windows needs a session to read the previous
  preference, the app can wait for a session notification before applying that direction. Manual and headless
  runs are one-shot. When restoration is enabled, an exact app match can retain the original preference
  across a restart during the same activation. If the app stays closed through deactivation, Windows may
  retain the assigned route.
  Rules can also set `VolumePercent` from 0 to 100 with at most one decimal place and `MuteAction` of
  `Unchanged`, `Mute` or `Unmute`. Active routines can adjust playback sessions that start later and, with
  restoration enabled, restore levels they still own.
  Set `"Duck": true` to reduce each session by `VolumePercent`. For example, 75 reduces 80% to 20%.
  `FadeMilliseconds` and the optional `ReturnFadeMilliseconds` accept 0 to 2000. Omit the return value for
  the same fade in both directions. Set it to 0 for immediate restoration. Both fades require a volume target
  when configured. A relative reduction with a playback threshold requires restoration.
- `InputMonitoringAction` accepts `Unchanged`, `Enable`, or `Disable` (default `Unchanged`) to control Windows "Listen
  to this device" using the configured monitor output (`Hotkeys.Listen`). With restoration enabled, a stateful
  routine restores the previous settings unless a newer command or an observed external change takes precedence.
  See [Windows Listen restoration](USER_GUIDE.md#listen-to-this-device) for timing limitations.
- `TriggerDelaySeconds` accepts `0` to `60` seconds (default `0`). It delays automatic trigger activation only; manual
  runs, hotkeys, and `routine run` execute immediately, and deactivation during the delay cancels activation.
- `CommunicationsOutput` and `CommunicationsInput` optionally select the system Communications role independently
  of `OutputDeviceId` and `InputDeviceId` (Console/Multimedia roles). Each is `null` to leave unchanged, or a device
  reference containing `Id`, optional `StableId`, `Name`, and `Playback` (`true` for output, `false` for input).
  They support communications-only routines. Application routing cannot be combined with communications targets.
  These fields appear in `routine get` and successful `routine run` JSON, with normal device redaction.
- Automatic trigger `Kind` also accepts `SessionLock`, `SessionUnlock`, and `SystemResume`. AudioPilot must be running
  to listen for those events. The headless CLI does not stay resident. `SystemResume` can run after audio recovery
  while the session is still locked. Use `SessionUnlock` alone if returning to the desktop is required.
  A routine with both triggers runs once per wake and unlock cycle. Unlocking cancels pending `SessionLock` work.
  A manual CLI run remains a one-time execution regardless of trigger kind.
- `OutputMuteAction` and `InputMuteAction` accept `Unchanged`, `Mute`, or `Unmute`. They default to `Unchanged`.
  Volume targets preserve mute; mute actions apply afterward without changing the level. An omitted device uses the
  current default. `routine get` includes these actions. `routine run` applies them once, without a restoration
  lifetime. With the GUI running, input mute actions respect push-to-talk/hold-to-mute ownership and unmute respects
  deafen. A blocked action returns failure and explains the reason; other actions may already have succeeded.
- Scheduled reminders use the trigger’s `NotifyBeforeRun` boolean, defaulting to `false`. Set it in a routine
  create/update/import payload, or use the editor's **Notify me 1 minute before** option.
  Reminders require the app to be running and awake; manual `routine run` does not wait or send a reminder.
- Network `Disconnect` watches the trigger’s `NetworkName`, even while other networks remain connected. With an
  empty name, it runs only when all networks disconnect. `Both` requires a name for connect and disconnect transitions.
- Focus routines re-evaluate title patterns when the focused window changes its title, without requiring a focus change.

Application-trigger routines support both desktop `.exe` paths and packaged-app AUMIDs. Packaged app matching uses the
saved AUMID first and can fall back to the WindowsApps package family when a running process does not expose
its AUMID. The CLI preserves whichever trigger target the routine already has saved.

When application routing is enabled, the app in `TargetAppPath` must already be running, regardless of the trigger.
If it is absent, `routine run` returns exit code `5` with `routine-target-app-not-running`; no device or volume changes
are applied. A system-default routine can run manually even if its automatic trigger app is closed.
JSON diagnostics distinguish `triggerAppPath` from `targetAppPath`, and include `targetApplicationName` and
`requiresRunningTargetApplication` when reporting an unavailable app.

Manual execution applies once; it does not start a new restoration lifetime. In a running GUI instance,
a manual run of an already-active automatic routine preserves its original restoration snapshot.
The GUI also maintains application-routing leases so newly created audio sessions follow the target while the app runs.
The standalone CLI applies routes to the app's current processes and exits; it does not monitor future sessions.

`diagnostics reset-per-app-audio` clears saved device assignments across apps without another prompt.
If the reset fails, some assignments may already have changed. Check **Volume mixer** in Windows Settings
before retrying. In JSON, a failed reset with `hadAssignments` set to `true` means the result is uncertain.

### Routine examples

Windows Listen can keep playing input audio through speakers after AudioPilot exits.
Use `status --json` and inspect `data.currentInputListenEnabled` to read the state without changing it.
`listen` requires a mode, even with `--json` or `--redact`. Use `listen on` or `listen off` in scripts that may
run more than once.

```powershell
# Toggle Windows "Listen to this device" on the current default input
AudioPilot.Cli.exe listen toggle

# Enable monitoring and inspect the resulting state
AudioPilot.Cli.exe listen on --json

# Stop monitoring while the same input is still the default
AudioPilot.Cli.exe listen off

# Use a dedicated output device for monitoring
AudioPilot.Cli.exe config set listen-monitor-output-device-id "device-id-here"
```

Mutation workflow:

```powershell
# Export the current routines as a starting point
AudioPilot.Cli.exe routine export routines.json --allow-any-path

# Create a new routine from a single JSON object
AudioPilot.Cli.exe routine create desk.json --allow-any-path

# Update an existing routine by id using a single JSON object payload
AudioPilot.Cli.exe routine update routine-desk desk.json --allow-any-path

# Replace the full routine list from an exported envelope
AudioPilot.Cli.exe routine import routines.json --replace --allow-any-path
```

Example `routine list` output:

```powershell
AudioPilot.Cli.exe routine list
1. Desk [enabled] | Output: Speakers | Hotkey: Ctrl+Alt+D | Trigger: Hotkey: Ctrl+Alt+D | Tray: shown | Id: routine-desk
2. Discord [enabled] | App: Discord | Output: Headset | Hotkey: none | Trigger: Application launch: Discord
  | App device routing | App: C:\Apps\Discord\Discord.exe | Device routing: app only
  | Conflict: Application trigger for Discord conflicts with 1 other enabled routine:
  different output targets. | Tray: hidden | Id: routine-discord
3. Spotify [enabled] | Output: Speakers | Hotkey: none | Trigger: Application launch: SpotifyAB SpotifyMusic | App: SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify | Tray: hidden | Id: routine-spotify
4. Big Picture [enabled] | Output: Headset | Hotkey: none | Trigger: Steam Big Picture | Restore on exit | Tray: hidden | Id: routine-big-picture
5. Docked [enabled] | Output: Speakers | Hotkey: none | Trigger: Any audio device changed
  | Conflict: Audio device change conflicts with 1 other enabled routine: different output targets.
  | Tray: hidden | Id: routine-device-change
6. Startup Ready [enabled] | Output: Speakers | Hotkey: none | Trigger: AudioPilot startup | Tray: hidden | Id: routine-audiopilot-startup
```

```json
{
  "schemaVersion": "1.0.0",
  "ok": true,
  "data": {
    "routines": [
      {
        "order": 1,
        "id": "routine-desk",
        "name": "Desk",
        "enabled": true,
        "hotkey": "Ctrl+Alt+D",
        "triggerMode": "Manual",
        "usesApplicationTrigger": false,
        "triggerAppPath": "",
        "targetAppPath": "",
        "restorePreviousAudioOnDeactivate": false,
        "routeToApplication": false,
        "showInTrayMenu": true,
        "triggerSummary": "Hotkey: Ctrl+Alt+D | Tray menu",
        "outputDeviceId": "out-1",
        "outputDeviceName": "Speakers",
        "inputDeviceId": "",
        "inputDeviceName": "",
        "targetSummary": "Output: Speakers",
        "conflictSummary": ""
      },
      {
        "order": 2,
        "id": "routine-discord",
        "name": "Discord",
        "enabled": true,
        "hotkey": "",
        "triggerMode": "Application launch",
        "usesApplicationTrigger": true,
        "triggerAppPath": "C:\\Apps\\Discord\\Discord.exe",
        "targetAppPath": "C:\\Apps\\Discord\\Discord.exe",
        "restorePreviousAudioOnDeactivate": false,
        "routeToApplication": true,
        "showInTrayMenu": false,
        "triggerSummary": "Application launch: Discord | App device routing",
        "outputDeviceId": "out-2",
        "outputDeviceName": "Headset",
        "inputDeviceId": "",
        "inputDeviceName": "",
        "targetSummary": "App: Discord | Output: Headset",
        "conflictSummary": "Application trigger for Discord conflicts with 1 other enabled routine: different output targets."
      },
      {
        "order": 3,
        "id": "routine-spotify",
        "name": "Spotify",
        "enabled": true,
        "hotkey": "",
        "triggerMode": "Application launch",
        "usesApplicationTrigger": true,
        "triggerAppPath": "SpotifyAB.SpotifyMusic_zpdnekdrzrea0!Spotify",
        "restorePreviousAudioOnDeactivate": false,
        "routeToApplication": false,
        "showInTrayMenu": false,
        "triggerSummary": "Application launch: SpotifyAB SpotifyMusic",
        "outputDeviceId": "out-1",
        "outputDeviceName": "Speakers",
        "inputDeviceId": "",
        "inputDeviceName": "",
        "targetSummary": "Output: Speakers",
        "conflictSummary": ""
      },
      {
        "order": 4,
        "id": "routine-big-picture",
        "name": "Big Picture",
        "enabled": true,
        "hotkey": "",
        "triggerMode": "Steam Big Picture",
        "usesApplicationTrigger": false,
        "triggerAppPath": "",
        "targetAppPath": "",
        "restorePreviousAudioOnDeactivate": true,
        "routeToApplication": false,
        "showInTrayMenu": false,
        "triggerSummary": "Steam Big Picture | Restore on exit",
        "outputDeviceId": "out-2",
        "outputDeviceName": "Headset",
        "inputDeviceId": "",
        "inputDeviceName": "",
        "targetSummary": "Output: Headset",
        "conflictSummary": ""
      },
      {
        "order": 5,
        "id": "routine-device-change",
        "name": "Docked",
        "enabled": true,
        "hotkey": "",
        "triggerMode": "Audio device change",
        "usesApplicationTrigger": false,
        "triggerAppPath": "",
        "targetAppPath": "",
        "restorePreviousAudioOnDeactivate": false,
        "routeToApplication": false,
        "showInTrayMenu": false,
        "triggerSummary": "Any audio device changed",
        "outputDeviceId": "out-1",
        "outputDeviceName": "Speakers",
        "inputDeviceId": "",
        "inputDeviceName": "",
        "targetSummary": "Output: Speakers",
        "conflictSummary": "Audio device change conflicts with 1 other enabled routine: different output targets."
      },
      {
        "order": 6,
        "id": "routine-audiopilot-startup",
        "name": "Startup Ready",
        "enabled": true,
        "hotkey": "",
        "triggerMode": "AudioPilot startup",
        "usesApplicationTrigger": false,
        "triggerAppPath": "",
        "targetAppPath": "",
        "restorePreviousAudioOnDeactivate": false,
        "routeToApplication": false,
        "showInTrayMenu": false,
        "triggerSummary": "AudioPilot startup",
        "outputDeviceId": "out-1",
        "outputDeviceName": "Speakers",
        "inputDeviceId": "",
        "inputDeviceName": "",
        "targetSummary": "Output: Speakers",
        "conflictSummary": ""
      }
    ]
  },
  "error": null
}
```

## Config Import, Export, And Recovery

For privacy, `diagnostics status` redacts absolute paths by default. Use `--show-paths` to include full paths unless
`--redact` is also set.

Default background log files also avoid raw routine and device identifiers where practical. CLI output is user-requested
output and may still include saved routine names, trigger targets, or device names unless you opt into `--redact`.

### Path safety

- `config export` and `config import` only allow paths under the current working directory, app base directory, or
  active settings directory by default.
- Relative file paths resolve from the calling terminal's working directory, including when a running AudioPilot
  instance handles the command.
- Paths through redirected directories must also resolve inside an allowed root. Use `--allow-any-path` to
  explicitly allow a destination outside those roots.
- Even with `--allow-any-path`, `config export` and `routine export` protect this profile's primary and fallback
  settings files, window layouts, microphone recovery record and updater state. Choose a different filename.
- `config export` and `config import` support plain `.json` files and `.zip` archives containing a root `settings.json`
  entry.
- Config and routine transfer files are limited to `4 MiB` of UTF-8 JSON. ZIP config imports also limit the
  decompressed `settings.json` entry to `4 MiB`. Oversized exports fail before replacing the destination file.
  The same limit applies to the resulting saved settings after a merge or routine import. If it is exceeded,
  the command reports an error and leaves the saved settings and backups intact.
- If neither `--merge` nor `--replace` is passed, `config import` merges by default.
- Add `--dry-run` to validate the resulting settings and report changes against the saved configuration. This
  works with either import mode and makes no settings or startup changes. Use `--redact` when sharing the preview.

### Validation and recovery

- AudioPilot can recover corrupt settings from `backups/settings.json.bak*`. If a lock or access error
  prevents reading the active profile, commands that require it fail. Restore access and retry the command.
- Log archives and settings backups are retained in `backups/` with a max count of `5` in newest-first order.
- Logs rotate around 5 MiB or when their creation date is at least three UTC calendar days old, including across app
  restarts. Log backups last written more than 21 days ago are removed at startup, on the first log write of each UTC
  day, and after size-based rotation. Settings backups have no age limit.
- `config import --merge` and `config import --replace` are mutually exclusive. Passing both returns invalid usage with
  exit code `2`.
- `config import --replace` requires a valid `SchemaVersion`. Both import modes reject unsupported properties at any
  nesting level, including null-valued and UI-only properties, and reject unsupported schema versions when supplied.

### Settings File Structure

Settings are stored in `settings.json` with a nested structure organized into logical sections.
The settings document and CLI response envelope both use version `1.0.0`.
Use `Routines.Items` for the list of routines in a settings file or merge patch.

Settings and routine files must use valid JSON: double-quoted property names and
strings, correctly typed values, and no comments or trailing commas. Property
names are matched case-insensitively; imports reject duplicate names, including
case variants. Enum values must be defined: an invalid number such as `999` is
rejected even when quoted as a string. Exports may escape characters such as `+` and emoji with Unicode
escapes; these decode to the original text when read.

Entries in `DeviceSwitching.Output.CycleDevices` may also include optional `MaxVolumePercent` (`1` to `100`, up to one
decimal place) and `StereoBalancePercent` (`-100` to `100` integer; `0` or omitted means centered) fields. Any global or
routine hotkey field (both in `settings.json` and `config set <hotkey-key>`) also accepts XInput, PlayStation
(DualShock 4 / DualSense / DualSense Edge), and generic HID/DirectInput controller chords using the `Gamepad:<chord>`
prefix (1 to 4 buttons joined with `+`, for example `Gamepad:Back+RB`, `Gamepad:L4`, `Gamepad:Mute`, or
`Gamepad:Touchpad+R1`), as well as USB/virtual MIDI controller triggers using the `Midi:` prefix (for example
`Midi:Ch1:Note36`, `Midi:Ch10:CC64`, or `Midi:Any:Note36`). Continuous MIDI fader/knob mappings are stored under
`Midi.VolumeControls` (`Control`, `TargetKind`, `TargetAppName`, `Mode` (`Absolute`, `RelativeTwosComplement`,
`RelativeBinaryOffset`, `RelativeSignBit`), `MinPercent`, `MaxPercent` and `RelativeStepPercent`).
For `Application`, set `TargetAppName` to a full executable path, packaged app ID or process name.
For `ApplicationGroup`, use a relative CC mode and set `TargetAppName` to the group's 32-character
ID from `app group list --json`, without the `id:` selector prefix. `MixBalance` uses the configured
pair and accepts an absolute fader or a relative CC encoder.
Absolute `MainOutput` (main output) and `MainInput` (main input) mappings also support
`SoftTakeover` and `FeedbackPort`.
Feedback requires a specific channel and either Pitch Bend or CC 0–119. Optional `MuteNote` (0–127)
requires an output port. See [MIDI feedback and soft takeover](CONTROLLERS.md) for examples.
Input port substring filters use `Midi.IncludedPorts` and `Midi.ExcludedPorts`.
Optional status lights use `Midi.Indicators`.

In JSON, `Hotkeys.Media.PreferredPlayer` holds a Windows media source ID or `site:music.youtube.com`. Use an empty string
(`""`) for automatic selection. The CLI uses `config set media-preferred-player auto` for the same
setting. Imports reject malformed IDs and private browsing IDs.

```json
{
  "SchemaVersion": "1.0.0",
  "App": {
    "Theme": "System",
    "Language": "System",
    "AutoSaveEnabled": false,
    "PlayAppSounds": true,
    "AutoScrollToMixerOnRestore": true,
    "CloseButtonBehavior": "Exit",
    "MinimizeButtonBehavior": "HideToTray",
    "TrayLeftClickAction": "ToggleWindow",
    "TrayDoubleClickAction": "None",
    "TrayMiddleClickAction": "None",
    "ShowTrayInputStatus": false
  },
  "Startup": {
    "Enabled": false,
    "UseTaskScheduler": false,
    "StartInTray": "WindowsStartupOnly",
    "SuppressDeviceWarnings": false
  },
  "Updates": {
    "CheckAutomatically": false
  },
  "DeviceSwitching": {
    "PreserveAudioLevels": true,
    "KeepMuteStateWhenSwitching": true,
    "BluetoothReconnectEnabled": true,
    "Fallback": {
      "Output": false,
      "Input": false,
      "IncludeCommunications": false,
      "ReturnOnReconnect": false,
      "SkipWhileRecording": true
    },
    "PickerShowAllAvailableDevices": false,
    "Output": {
      "CycleDevices": [],
      "MuteAllDefaults": false,
      "SwitchRoles": [
        "Multimedia",
        "Communications",
        "Console"
      ],
      "HotkeysEnabled": true,
      "SwitchHotkey": "",
      "ReverseSwitchHotkey": ""
    },
    "Input": {
      "CycleDevices": [],
      "MuteAllDefaults": true,
      "SwitchRoles": [
        "Multimedia",
        "Communications",
        "Console"
      ],
      "HotkeysEnabled": true,
      "SwitchHotkey": "",
      "ReverseSwitchHotkey": ""
    }
  },
  "Hotkeys": {
    "App": {
      "ToggleAppVisibility": "Ctrl+Alt+H",
      "ShowAudioStatus": "",
      "QuickDevicePicker": "",
      "VolumeMixer": ""
    },
    "Media": {
      "ShowCurrentTrack": "",
      "CyclePlayer": "",
      "NowPlaying": "",
      "PlayPause": "",
      "NextTrack": "",
      "PreviousTrack": "",
      "SeekForward": "",
      "SeekBackward": "",
      "CycleSeekStep": "",
      "SeekCycleSteps": "5s; 10s; 30s; 1m",
      "PreferredPlayer": "",
      "AllowPlayerFallback": false,
      "SeekStepSeconds": 10
    },
    "Mute": {
      "Input": "",
      "Output": "",
      "Deafen": "",
      "PushToTalk": "",
      "PushToTalkEnabled": false,
      "HoldToMute": ""
    },
    "Volume": {
      "OutputUp": "",
      "OutputDown": "",
      "OutputVolumeStepPercent": 5,
      "InputUp": "",
      "InputDown": "",
      "InputVolumeStepPercent": 5,
      "ForegroundUp": "",
      "ForegroundDown": "",
      "ForegroundMute": "",
      "ForegroundVolumeStepPercent": 5
    },
    "Listen": {
      "ListenToInput": "",
      "MonitorOutputDeviceId": "",
      "MonitorOutputDeviceName": "",
      "MonitorOutputDeviceStableId": null
    }
  },
  "Midi": {
    "VolumeControls": [],
    "IncludedPorts": [],
    "ExcludedPorts": []
  },
  "Routines": {
    "DefaultTimeZoneId": "Pacific Standard Time",
    "Items": []
  },
  "Overlay": {
    "Enabled": true,
    "Position": "TopRight",
    "MonitorMode": "Cursor",
    "DurationSeconds": 3.0,
    "ShowDeviceHotplugOverlays": true,
    "CheckRoutingAfterSwitch": false,
    "HideMediaDetails": false
  },
  "Diagnostics": {
    "LogLevel": "Info",
    "RedactLogContent": true,
    "DeviceReferenceFileMode": "Off"
  },
  "AdvancedTuning": {
    "AutoSaveDebounceMs": 750,
    "OutputSwitchDebounceMs": 100,
    "InputSwitchDebounceMs": 100,
    "ProcessMonitorFallbackIntervalMs": 2000,
    "BluetoothReconnect": {
      "MaxAttempts": 2,
      "AttemptTimeoutMs": 1200,
      "CooldownMs": 5000,
      "SuccessStabilizeWindowMs": 12000,
      "CachedEndpointVisibilityProbeAttempts": 4,
      "CachedEndpointVisibilityProbeDelayMs": 120,
      "OnlyLikelyBluetoothEndpoints": true
    },
    "SteamBigPicture": {
      "MonitorDebounceMs": 150,
      "ConfirmationDelayMs": 650
    }
  }
}
```

`Routines.DefaultTimeZoneId` defaults to the local Windows time zone; the example uses `Pacific Standard Time`.

Sections:

- **DeviceSwitching**: PreserveAudioLevels, KeepMuteStateWhenSwitching, BluetoothReconnectEnabled,
  PickerShowAllAvailableDevices, automatic fallback options, output/input device cycles, hotkeys, roles and mute scope
- **Hotkeys**: Organized by function (App, Media, Mute, Volume, Listen, Midi)
- **Routines**: Default time zone for new routines and the `Items` array with saved routines
- **Overlay**: Overlay display, monitor selection, device connection notifications and optional routing hints
- **App**: Theme, language, auto-save, app sounds, restore scrolling, and window/tray behavior
- **Startup**: Enabled, Task Scheduler, start-in-tray policy, and device-warning suppression
- **Updates**: Automatic update checks
- **Diagnostics**: Log level, log privacy, and device reference files
- **AdvancedTuning** covers autosave, device-switch debounce, process monitoring fallback, Bluetooth reconnect
  and Steam Big Picture timing

CLI `config` commands use flat keys that map to these nested paths (e.g., `output-switch-hotkey` maps to
`DeviceSwitching.Output.SwitchHotkey`; `preserve-audio-levels` maps to `DeviceSwitching.PreserveAudioLevels`).

`Routines.DefaultTimeZoneId` applies to new routines. Saved scheduled triggers retain their own `TimeZoneId`.
Their reminder choice is stored at `Routines.Items[].Triggers[].NotifyBeforeRun`.

## Supported Config Keys

### General app

`theme`, `language`, `auto-save-enabled`, `play-app-sounds`, `run-at-startup`, `use-scheduled-startup`,
`start-in-tray`, `check-for-updates`, `preserve-audio-levels`, `keep-mute-state-when-switching`,
`picker-show-all-available-devices`, `auto-scroll-to-mixer-on-restore`, `close-button-behavior`,
`minimize-button-behavior`, `tray-left-click-action`, `tray-double-click-action`, `tray-middle-click-action`, `suppress-device-startup-warnings`,
`generate-device-reference-file`, `schedule-timezone` (`auto` to use the Windows zone when creating a schedule, or a
Windows time
zone ID such as `Pacific Standard Time` or `UTC`, matching **Settings > Routines > Schedule time zone**)

`preserve-audio-levels` and `keep-mute-state-when-switching` both default to `true` and work independently.
Set the latter to `false` to keep each selected device's existing mute state. It maps to
`DeviceSwitching.KeepMuteStateWhenSwitching`; routine mute actions and explicit CLI mute flags override this option.
Deafen and active microphone hold controls still take priority.

`play-app-sounds` controls sounds for dialogs, tray notifications, and opted-in routines. Setting it to
`false` keeps tray notifications visible but silent. It maps to `App.PlayAppSounds` and the **Play app
sounds** checkbox.

### Logging and overlay

`log-level` (`Trace|Debug|Info|Warning|Error|Fatal|None`; use `None` to disable logging), `redact-log-content`,
`overlay-enabled`, `overlay-hotplug-enabled`, `overlay-check-routing-after-switch`, `overlay-hide-media-details`,
`overlay-position`, `overlay-monitor`, `overlay-duration-seconds`

`overlay-enabled=false` disables visual feedback, including tray-startup preparation, without disabling global hotkeys
or routine execution. When applied to the running UI, it also closes existing overlays.

### Switching and hotkeys

`output-switch-hotkey`, `output-reverse-switch-hotkey`,
`output-switch-roles`, `input-switch-hotkey`,
`input-reverse-switch-hotkey`, `input-switch-roles`,
`output-mute-all-defaults`, `input-mute-all-defaults`,
`output-hotkeys-enabled`, `input-hotkeys-enabled`, `toggle-app-visibility-hotkey`, `show-audio-status-hotkey`,
`quick-device-picker-hotkey`, `volume-mixer-hotkey`,
`show-current-track-hotkey`, `cycle-player-hotkey`, `now-playing-hotkey`,
`play-pause-hotkey`, `next-track-hotkey`, `previous-track-hotkey`,
`seek-forward-hotkey`, `seek-backward-hotkey`, `cycle-seek-step-hotkey`, `media-seek-step-seconds`, `media-seek-cycle-steps`,
`media-preferred-player`, `media-player-fallback`,
`mute-input-hotkey`, `mute-output-hotkey`, `deafen-hotkey`,
`listen-to-input-hotkey`, `output-volume-up-hotkey`,
`output-volume-down-hotkey`, `output-volume-step-percent`,
`input-volume-up-hotkey`, `input-volume-down-hotkey`, `input-volume-step-percent`,
`foreground-volume-up-hotkey`, `foreground-volume-down-hotkey`, `foreground-mute-hotkey`,
`foreground-volume-step-percent`, `midi-included-ports`, `midi-excluded-ports`, `midi-volume-controls`,
`push-to-talk-hotkey`, `push-to-talk-enabled`, `hold-to-mute-hotkey`

### Saved timing

| CLI key | Property under `AdvancedTuning` | Default | Range (ms) |
| --- | --- | ---: | ---: |
| `auto-save-debounce-ms` | `AutoSaveDebounceMs` | 750 | 100–10000 |
| `output-switch-debounce-ms` | `OutputSwitchDebounceMs` | 100 | 25–2000 |
| `input-switch-debounce-ms` | `InputSwitchDebounceMs` | 100 | 25–2000 |
| `process-monitor-fallback-interval-ms` | `ProcessMonitorFallbackIntervalMs` | 2000 | 500–10000 |

Autosave waits after the last edit; longer delays reduce writes but leave edits unsaved longer. Switching debounce
coalesces rapid requests; it does not add a fixed delay to every switch. These values have no controls in the UI.

### Listen, reconnect and automatic fallback

`listen-monitor-output-device-id` (empty uses the current default output when no monitor name or stable ID is set),
`listen-monitor-output-device-stable-id`, `listen-monitor-output-device-name`,
`bluetooth-reconnect-enabled`

Automatic device fallback uses `fallback-output`, `fallback-input`, `fallback-communications` and
`fallback-return` (all off by default) and `fallback-skip-recording` (on by default). These Boolean settings
use the saved device order and selected roles in the [running desktop app](USER_GUIDE.md#automatic-fallback).
Inspect the priority order with `cycle show output` or `cycle show input`. Use `cycle reorder` to change it.
The same order applies to manual cycling. Setting these keys with the app closed does not start a monitor.
Both `config validate` and `config validate --file` warn if an enabled direction has no saved devices
or no eligible role. For example, selecting only Communications requires `fallback-communications` to be on.
You can still set the options in any order.

Run `AudioPilot.Cli.exe fallback status --json --redact` to inspect both directions without starting a
monitor, polling the microphone or changing audio. Omit `--redact` for endpoint names and IDs. The desktop
app reports its most recent settled observation. With the app closed, the CLI reports only saved policy
and configured counts and roles. Use `cycle show` for the saved entries.

- `disabled`, `empty` and `no-roles` describe the saved setup. `offline` means the desktop monitor is absent.
- `suspended`, `settling` and `unavailable` mean the monitor has no settled, complete view to report.
  Unknown devices and ownership are null. `no-match` means a complete inventory had no eligible entry.
- `monitoring` means the monitor is watching for a qualifying change. `guarded` means a desktop safeguard
  currently prevents a switch. Check `guardReason` for mute, deafen, hold, audio test or lifecycle restrictions.
- `eligible` lists resolved devices in priority order. `preferred` is the first match. Each role reports its
  observed `current` device and whether AudioPilot still owns the selection (`owned`). A preferred device
  can differ from the current one after a manual switch. Enabling return does not override that choice.
- `lastAttempt` is historical. For example, `recording` means the last attempt was skipped for input
  activity. It does not say whether the input is in use now.

Use `diagnostics history --type switch --json --redact` in the running app session to review automatic
switch attempts. Look for `source` values of `fallback` or `priority-return` and check `success` and `skipped`.
`watch --events device --json` reports changes to the observed default devices. A skipped attempt can
appear in history without a device change.

`bluetooth-reconnect-max-attempts` (`1` to `3`),
`bluetooth-reconnect-attempt-timeout-ms` (`250` to `10000`),
`bluetooth-reconnect-cooldown-ms` (`500` to `30000`),
`bluetooth-reconnect-only-likely` (`true|false`),
`bluetooth-reconnect-cached-endpoint-probe-attempts` (`1` to `10`),
`bluetooth-reconnect-cached-endpoint-probe-delay-ms` (`25` to `1000`),
`bluetooth-reconnect-success-stabilize-window-ms` (`1000` to `120000`),
`steam-big-picture-monitor-debounce-ms` (`25` to `2000`),
`steam-big-picture-confirmation-delay-ms` (`50` to `5000`)

`output-switch-roles` and `input-switch-roles` accept a comma-separated subset of `Multimedia,Communications,Console` or
`all`. The first selected role in that order identifies the main output or main input.

`output-mute-all-defaults` defaults to `false` and `input-mute-all-defaults` defaults to `true`.
Set either to `false` to limit mute to the selected roles. An excluded microphone might remain live.
Set it to `true` to include all Windows defaults for that direction. Saving a scope does not mute or unmute devices.

`output-volume-step-percent`, `input-volume-step-percent`, and `foreground-volume-step-percent` accept `0.1` to `100`
percentage points with at most one decimal place. Foreground controls operate on the app active when the hotkey
is pressed, including its child audio processes. Browsers may share sessions across tabs.

`midi-included-ports` and `midi-excluded-ports` accept comma-separated MIDI input port name substrings (or empty to
clear); exclusions take precedence over inclusions and apply to both MIDI shortcuts and MIDI faders/knobs.
`midi-volume-controls` accepts a JSON array of `MidiVolumeMapping` objects (or `[]` / empty to clear), for example
`'[{"Control":"Midi:Ch1:CC7","TargetKind":"MainOutput"}]'`, with `Mode` set to `Absolute`, `RelativeTwosComplement`,
`RelativeBinaryOffset`, or `RelativeSignBit`.

Set `push-to-talk-hotkey` before setting `push-to-talk-enabled=true`. Enabled push-to-talk keeps the current default
microphones muted except while held; disabling restores their pre-mode states. `hold-to-mute-hotkey` temporarily
mutes and restores the prior state on release. These require the GUI/tray app to be running; headless configuration
changes take effect when it starts. Use a keyboard key, mouse button, controller button, or MIDI trigger; wheel input,
Pause, and Print Screen cannot be assigned to a hold. All five new hotkeys are unassigned by default, and push-to-talk
mode defaults to false.

`check-for-updates` is off by default. Set it to `true` to enable passive stable-release checks in the running app, or
on its next launch when configured headlessly. The CLI configuration command itself does not contact GitHub. The app
checks after startup and daily; failed checks retry after an hour. Settings shows a release link when a newer version is
available, and official stable packages also offer the integrated updater (**Open updater…** or
`update apply --version <v> --approve`) with explicit approval; development builds without an update policy remain
manual-only. Set it to `false` to cancel checks and hide the notice.

`use-scheduled-startup` selects a per-user Task Scheduler logon task instead of the usual Run registry entry. It
defaults to `false` and takes effect only when `run-at-startup` is enabled. The task uses no configured delay, normal
priority, and no elevation. It may start sooner after sign-in; timing depends on Windows startup load. Changing the mode
while startup is enabled replaces the registration immediately. For example:

```powershell
AudioPilot.Cli.exe config set use-scheduled-startup true
AudioPilot.Cli.exe startup enable
AudioPilot.Cli.exe startup status --json
```

`startup open` opens Task Scheduler for this mode, or Windows Startup Apps for the default mode. A manually disabled
scheduled task reports startup as disabled. Use `startup enable` to enable it again. Startup commands go to the
running desktop app. To move startup, exit that app from the tray and run `startup enable` from the desired copy.
`startup disable` leaves entries for other copies intact. JSON imports reconcile startup registration
before saving, and failures restore the previous registration.

`start-in-tray` controls when AudioPilot starts hidden in the system tray instead of opening the main window
(`WindowsStartupOnly`, `Always`, or `Never`). It defaults to `WindowsStartupOnly` (Windows logon launches via
`-startup` start hidden when configured, while opening `AudioPilot.exe` directly shows the window). Opening AudioPilot
again while it is already running always shows the window.

`close-button-behavior` (`Exit` or `HideToTray`, default `Exit`) controls whether clicking the main window close button
(`X`) exits AudioPilot or hides it to the system tray. `minimize-button-behavior` (`HideToTray` or `MinimizeToTaskbar`,
default `HideToTray`) controls whether clicking minimize (`_`) hides to the tray or minimizes to the taskbar.
The three tray click settings accept `None`, `QuickMixer`, `QuickDevicePicker`, `NowPlaying`, `ToggleWindow`,
`SwitchOutput`, `SwitchInput`, `MuteOutput`, `MuteInput` or `Deafen`.

| Setting | Default |
| --- | --- |
| `tray-left-click-action` | `ToggleWindow` |
| `tray-double-click-action` | `None` |
| `tray-middle-click-action` | `None` |

For example, `config set tray-middle-click-action NowPlaying` opens the player panel on a middle click.
Assigning distinct left-click and double-click actions briefly delays a single click.

`overlay-hotplug-enabled` (`true|false`, default `true`) toggles overlays when configured devices connect
or disconnect. `overlay-monitor` (`Cursor`, `ActiveWindow` or `Primary`, default `Cursor`) chooses the display.
`overlay-hide-media-details` (`true|false`, default `false`) hides media details in temporary overlays.
It leaves Now playing and CLI output unchanged. Use `media status --json --redact` before sharing output.

`show-tray-input-status` (`true|false`, default `false`) replaces the running application's tray
icon with the mute state of the Windows default input. A question mark indicates different
default inputs or an unknown state. Apps may use another input.

`overlay-check-routing-after-switch` (`true|false`, default `false`) enables a
one-time session check after a manual output or input switch handled by the running desktop app.
All three roles must be switched together with overlays enabled for at least 1.5 seconds.
The hint leaves command output, exit status and app routes unchanged. See [Overlay feedback](USER_GUIDE.md#overlay-feedback).

`suppress-device-startup-warnings` hides only [startup warnings](USER_GUIDE.md#device-startup-warnings)
about disconnected devices in the switch orders. Other warnings still appear.
`config validate` still reports those diagnostics for automation and troubleshooting.

`generate-device-reference-file` values:

- `false`: disable generation and remove the recognized AudioPilot export
- `true`: emit plaintext endpoint IDs and optional stable IDs
- `hashed`: hash both endpoint IDs and optional stable IDs

While AudioPilot is running, refreshes and export-mode changes queue generation in the background using a fresh device
inventory. The file may be updated shortly after the command returns. With the desktop app closed, setting
`false` removes the generated file and `hashed` removes any plaintext export after saving. New files are
generated when the desktop app next starts. If cleanup fails, the CLI reports that the settings were saved.
Check file access and repeat the same command to retry cleanup.

Hashed references keep device names and can be matched across exports. Use `devices list output --json`
or `devices list input --json` for current IDs without enabling a file. A hash cannot select a device.
For troubleshooting, share a reviewed, redacted diagnostic bundle.

### Hotkey examples

Volume hotkey examples:

```powershell
# Change main output volume by 5 percentage points per press
AudioPilot.Cli.exe config set output-volume-up-hotkey "Ctrl+Alt+PageUp"
AudioPilot.Cli.exe config set output-volume-down-hotkey "Ctrl+Alt+PageDown"
AudioPilot.Cli.exe config set output-volume-step-percent 5

# Change main input volume by 3 percentage points per press
AudioPilot.Cli.exe config set input-volume-up-hotkey "Ctrl+Alt+Home"
AudioPilot.Cli.exe config set input-volume-down-hotkey "Ctrl+Alt+End"
AudioPilot.Cli.exe config set input-volume-step-percent 3
```

Mouse hotkey examples:

```powershell
# Use side buttons for media navigation
AudioPilot.Cli.exe config set next-track-hotkey "Ctrl+MouseX1"
AudioPilot.Cli.exe config set previous-track-hotkey "Ctrl+MouseX2"

# Use modified wheel directions for volume or mute actions
AudioPilot.Cli.exe config set output-volume-up-hotkey "Ctrl+WheelUp"
AudioPilot.Cli.exe config set mute-input-hotkey "Ctrl+WheelDown"

# Tilt-wheel directions are supported on compatible mice
AudioPilot.Cli.exe config set next-track-hotkey "Ctrl+WheelRight"
AudioPilot.Cli.exe config set previous-track-hotkey "Ctrl+WheelLeft"
```

Supported mouse and wheel tokens are `MouseLeft`, `MouseRight`,
`MouseMiddle`, `MouseX1`, `MouseX2`, `WheelUp`, `WheelDown`, `WheelLeft`,
and `WheelRight`.

CLI and JSON hotkeys always use canonical, layout-independent tokens. The AudioPilot UI resolves number-row,
punctuation, international, and numpad-decimal key labels through the active Windows keyboard layout without rewriting
those saved tokens.

Standalone function and media/volume keys, `Pause`, `Scroll`, `PrintScreen`, `Insert`, and `NumLock` are supported
directly. Mouse side buttons also work without modifiers: `Mouse4`/`Mouse5` are aliases for `MouseX1`/`MouseX2`.
Text, navigation, Delete, left/right/middle mouse buttons, and wheel inputs require a modifier. A global shortcut may
override the key's usual action; Windows or another application may already reserve it.

```powershell
AudioPilot.Cli.exe config set show-audio-status-hotkey "Pause"
AudioPilot.Cli.exe config set quick-device-picker-hotkey "Ctrl+Alt+D"
AudioPilot.Cli.exe config set volume-mixer-hotkey "Ctrl+Alt+V"
AudioPilot.Cli.exe config set mute-input-hotkey "Mouse4"
```

An assigned standalone side button replaces its usual Back/Forward action. Clear the binding to restore that action.

Gamepad / controller chord examples (Xbox/XInput, PlayStation DualShock 4 / DualSense / DualSense Edge over USB or
Bluetooth, and generic HID/DirectInput gamepads):

```powershell
# Bind controller chords to any global or routine hotkey (including push-to-talk / hold-to-mute)
AudioPilot.Cli.exe config set output-switch-hotkey "Gamepad:Back+RB"
AudioPilot.Cli.exe config set mute-input-hotkey "Gamepad:LB+RB+A"
AudioPilot.Cli.exe config set push-to-talk-hotkey "Gamepad:L4"
AudioPilot.Cli.exe config set output-volume-up-hotkey "Gamepad:Back+DPadUp"
```

Canonical gamepad button tokens are `A`, `B`, `X`, `Y`, `LB`, `RB`, `LT`, `RT`, `Back`, `Start`, `LS`, `RS`,
`DPadUp`, `DPadDown`, `DPadLeft`, `DPadRight`, `Guide`, `Touchpad`, `Mute`, `L4`, `R4`, `L5`, and `R5` (up to 4 buttons
per chord, prefixed with `Gamepad:`). PlayStation and paddle aliases (`Cross`, `Circle`, `Square`, `Triangle`, `L1`,
`R1`, `L2`, `R2`, `Share`, `Create`, `Options`, `L3`, `R3`, `PS`, `Home`, `MicMute`, `LeftPaddle`, `RightPaddle`,
`FnL`, `FnR`) are accepted on input and normalized to canonical tokens. Keyboard modifiers cannot be combined with
`Gamepad:` chords.

```powershell
# Bind USB or virtual MIDI controller triggers (pads, buttons, keys, foot switches)
AudioPilot.Cli.exe config set mute-input-hotkey "Midi:Ch1:Note36"
AudioPilot.Cli.exe config set push-to-talk-hotkey "Midi:Ch1:CC64"
AudioPilot.Cli.exe config set output-switch-hotkey "Midi:Any:Note48"
```

Canonical MIDI trigger tokens use `Midi:Ch<1-16>:Note<0-127>`, `Midi:Ch<1-16>:CC<0-127>`, or `Midi:Any:Note<0-127>` /
`Midi:Any:CC<0-127>` (omitting the channel such as `Midi:Note36` or using `*` normalizes to `Any`). Note On with
velocity > 0 and Control Change >= 64 trigger press; Note Off, Note On velocity 0, and Control Change < 64 release
holds. Keyboard modifiers cannot be combined with `Midi:` triggers.

Persisted advanced-tuning examples:

```powershell
AudioPilot.Cli.exe config set auto-save-debounce-ms 1000
AudioPilot.Cli.exe config set output-switch-debounce-ms 150
AudioPilot.Cli.exe config set input-switch-debounce-ms 150
AudioPilot.Cli.exe config get bluetooth-reconnect-cached-endpoint-probe-attempts
AudioPilot.Cli.exe config set bluetooth-reconnect-cached-endpoint-probe-attempts 5
AudioPilot.Cli.exe config set bluetooth-reconnect-cached-endpoint-probe-delay-ms 150
AudioPilot.Cli.exe config set steam-big-picture-monitor-debounce-ms 200
AudioPilot.Cli.exe config set steam-big-picture-confirmation-delay-ms 800
```

## Advanced Runtime Tuning

Some advanced defaults are persisted under the nested `AdvancedTuning` section in `settings.json` and are applied during
startup, config import, and external settings reload. You can manage the persisted ones through flat `config
set/get` keys, and they are stored back into `settings.json -> AdvancedTuning`. Some runtime knobs can also be seeded
from persisted `AdvancedTuning` defaults.

Example:

```json
{
  "SchemaVersion": "1.0.0",
  "AdvancedTuning": {
    "AutoSaveDebounceMs": 750,
    "OutputSwitchDebounceMs": 100,
    "InputSwitchDebounceMs": 100,
    "ProcessMonitorFallbackIntervalMs": 2000,
    "BluetoothReconnect": {
      "MaxAttempts": 2,
      "AttemptTimeoutMs": 1200,
      "CooldownMs": 5000,
      "SuccessStabilizeWindowMs": 12000,
      "OnlyLikelyBluetoothEndpoints": true,
      "CachedEndpointVisibilityProbeAttempts": 4,
      "CachedEndpointVisibilityProbeDelayMs": 120
    },
    "SteamBigPicture": {
      "MonitorDebounceMs": 150,
      "ConfirmationDelayMs": 650
    }
  }
}
```

## Runtime Tuning Keys

`runtime get` reads the effective values in the process handling the command. `runtime set` requires a running
AudioPilot GUI instance; it changes that process only and never writes settings.

Some runtime knobs also have persisted startup defaults under `settings.json -> AdvancedTuning`. In those cases,
`config set` changes the saved startup default, while `runtime set` still acts only as an in-memory override for the
current app process.

Runtime overrides survive unrelated settings saves, imports, and external reloads. Changing a saved tuning value
replaces the override for that value only. Restarting restores all saved defaults. Saving the same value again does
not clear an override. In-flight operations may finish using values captured before a change.

Use `runtime reset <key>` to restore one setting or `runtime reset all` to clear all temporary overrides.
Both commands require a running AudioPilot instance and leave the settings file unchanged. Each key returns to
its loaded saved value if it supports persistence, or its built-in default otherwise. A bare `runtime reset`
is rejected. The JSON result includes `data.resetCount`, the number of keys reset, including unchanged keys.
For a single key, `data.value` reports the restored value unless redacted.

```powershell
AudioPilot.Cli.exe runtime reset auto-save-debounce-ms
AudioPilot.Cli.exe runtime reset hotplug-refresh-debounce-ms --json
AudioPilot.Cli.exe runtime reset all --json --redact
```

`runtime list --json` includes each key's built-in default, current value, range, and description. The built-in default
is separate from your saved startup setting, which you can inspect with `config get`.

### Switch behavior

`auto-save-debounce-ms` (`100` to `10000`), `output-switch-debounce-ms` (`25` to `2000`),
`input-switch-debounce-ms` (`25` to `2000`), `switch-retry-delay-ms` (`10` to `1000`),
`switch-retry-max-delay-ms` (`10` to `2000`), `switch-max-retries` (`1` to `10`)

The autosave and output/input debounce keys also support `config set` for persistence; see [Saved timing](#saved-timing).

### Bluetooth reconnect core

`bluetooth-reconnect-max-attempts` (`1` to `3`), `bluetooth-reconnect-attempt-timeout-ms` (`250` to `10000`),
`bluetooth-reconnect-cooldown-ms` (`500` to `30000`), `bluetooth-reconnect-only-likely` (`true|false`)

These reconnect-core values can also be persisted as startup defaults under
`settings.json -> AdvancedTuning -> BluetoothReconnect`.

### Bluetooth reconnect timing and adaptive windows

`bluetooth-reconnect-post-attempt-quick-recheck-delay-ms` (`50` to `5000`),
`bluetooth-reconnect-post-attempt-recheck-delay-ms` (`100` to `10000`),
`bluetooth-reconnect-success-recheck-initial-interval-ms` (`50` to `5000`),
`bluetooth-reconnect-success-recheck-mid-interval-ms` (`50` to `5000`),
`bluetooth-reconnect-success-recheck-interval-ms` (`100` to `5000`),
`bluetooth-reconnect-success-observed-recheck-interval-ms` (`50` to `5000`),
`bluetooth-reconnect-success-stabilize-window-ms` (`1000` to `120000`),
`bluetooth-reconnect-success-active-stable-ms` (`100` to `20000`),
`bluetooth-reconnect-success-timeout-grace-ms` (`0` to `10000`),
`bluetooth-reconnect-deferred-auto-switch-window-ms` (`1000` to `300000`)

`bluetooth-reconnect-success-stabilize-window-ms` can also be persisted with `config set`. It sets the foreground
endpoint-recovery wait window after reconnect, defaults to `12000` ms, and accepts `1000` to `120000` ms. It is separate
from the Bluetooth connection-attempt timeout and the later deferred-switch window. Increase it only when diagnostics
show that your device consistently appears late; a longer window can delay failure feedback.

```powershell
AudioPilot.Cli.exe config set bluetooth-reconnect-success-stabilize-window-ms 20000
```

### Bluetooth reconnect timeout circuit

`bluetooth-reconnect-timeout-circuit-threshold` (`1` to `10`), `bluetooth-reconnect-timeout-circuit-open-ms` (`1000` to
`900000`)

### Bluetooth cached-endpoint probe

`bluetooth-reconnect-cached-endpoint-probe-attempts` (`1` to `10`),
`bluetooth-reconnect-cached-endpoint-probe-delay-ms` (`25` to `1000`)

These cached-endpoint probe values can also be persisted as startup defaults under
`settings.json -> AdvancedTuning -> BluetoothReconnect`.

### Hotplug and hotkey timing

`hotplug-refresh-debounce-ms` (`50` to `2000`), `hotplug-refresh-fast-path-debounce-ms` (`25` to `1000`),
`hotplug-connected-overlay-suppress-ms` (`0` to `15000`), `resume-hotkey-retry-delay-ms` (`50` to `5000`)

When an enabled routine watches changes across outputs, inputs or all devices in one direction
(connection or disconnection), the shared device-change routine check waits for
`hotplug-refresh-debounce-ms` (350 ms by default) after the latest signal. This includes time spent
refreshing the UI. The device list and overlay can still use the fast path. Shortening the normal
interval can make routines react to temporary endpoints during a USB or Bluetooth mode change.

### Mixer refresh, diagnostics, and cache

`mixer-session-refresh-debounce-ms` (`50` to `2000`),
`show-window-mixer-refresh-debounce-ms` (`25` to `2000`),
`visible-mixer-activation-refresh-debounce-ms` (`25` to `2000`),
`mixer-snapshot-cache-interactive-ms` (`0` to `2000`),
`mixer-snapshot-cache-background-ms` (`0` to `4000`),
`mixer-diagnostics-summary-window-seconds` (`5` to `300`),
`mixer-cache-window-diagnostics-log-every-n-refreshes` (`1` to `1000`)

### Media overlay telemetry and state maintenance

`media-overlay-telemetry-flush-every-events` (`1` to `1000`),
`media-overlay-telemetry-flush-interval-seconds` (`1` to `600`),
`media-overlay-state-trim-command-cadence` (`1` to `1000`),
`media-overlay-state-trim-interval-seconds` (`1` to `600`),
`media-overlay-browser-same-source-playing-near-start-window-seconds` (`0` to `60`),
`media-overlay-same-source-paused-candidate-near-start-window-seconds` (`0` to `60`),
`media-overlay-ambiguous-same-source-near-start-window-seconds` (`0` to `10`),
`media-overlay-browser-pending-convergence-position-bucket-seconds` (`1` to `30`),
`media-overlay-same-source-metadata-fallback-max-position-delta-seconds` (`0` to `120`),
`media-overlay-preferred-source-single-candidate-trace-throttle-ms` (`0` to `10000`)

### Process-monitor fallback timing

`process-monitor-fallback-interval-ms` (`500` to `10000`, default `2000`) adjusts process snapshots only when
Windows event monitoring is unavailable. `status --json` reports `processMonitorMode` as `polling`,
`event-driven`, or `inactive`. Headless execution reports `inactive` because it does not monitor routine triggers.

`processMonitorFallbackReason` retains the reason Windows event monitoring became unavailable. It remains available
when the monitor is inactive, and the app keeps polling until its monitor is recreated.

Run `AudioPilot.Cli.exe diagnostics test-process-monitor --json` to test temporary WMI process-start and process-stop
subscriptions and delivery for one hidden test process. The test has an eight-second deadline, reports partial delivery
and permission failures, and cleans up its subscriptions and process handle. It never requests administrator elevation,
changes permissions, switches monitoring modes, or reports process names or IDs. A failed test returns exit code `3`;
AudioPilot can continue using its polling fallback. A successful elevated test does not justify running the app elevated
for normal use.

When AudioPilot is running, the command tests the app's permissions. Close the app before comparing an elevated
standalone CLI process. If a WMI call stalls past the deadline, cancellation prevents a later test-process launch and
the worker releases its subscriptions when that call returns.

Changes update an active polling timer without resetting its process baseline. A smaller interval can detect
application starts and exits sooner, at the cost of more scans. A process that starts and exits between snapshots
can still be missed. Use `config set` to persist a startup default under `settings.json -> AdvancedTuning`, or
`runtime set` for a temporary override; neither enables polling or affects event-driven monitoring.

```powershell
AudioPilot.Cli.exe status --json
AudioPilot.Cli.exe runtime set process-monitor-fallback-interval-ms 500
AudioPilot.Cli.exe runtime set process-monitor-fallback-interval-ms 2000
```

### Steam Big Picture detection timing

`steam-big-picture-monitor-debounce-ms` (`25` to `2000`), `steam-big-picture-confirmation-delay-ms` (`50` to `5000`)

These Steam Big Picture detection timing values can also be persisted as startup defaults under
`settings.json -> AdvancedTuning -> SteamBigPicture`.

### Advanced runtime tuning quick commands

```powershell
# Inspect current advanced runtime knobs
AudioPilot.Cli.exe runtime get auto-save-debounce-ms
AudioPilot.Cli.exe runtime get output-switch-debounce-ms
AudioPilot.Cli.exe runtime get switch-max-retries
AudioPilot.Cli.exe runtime get show-window-mixer-refresh-debounce-ms
AudioPilot.Cli.exe runtime get visible-mixer-activation-refresh-debounce-ms
AudioPilot.Cli.exe runtime get mixer-diagnostics-summary-window-seconds
AudioPilot.Cli.exe runtime get mixer-cache-window-diagnostics-log-every-n-refreshes
AudioPilot.Cli.exe runtime get hotplug-refresh-fast-path-debounce-ms
AudioPilot.Cli.exe runtime get bluetooth-reconnect-timeout-circuit-threshold
AudioPilot.Cli.exe runtime get bluetooth-reconnect-timeout-circuit-open-ms
AudioPilot.Cli.exe runtime get bluetooth-reconnect-cached-endpoint-probe-attempts
AudioPilot.Cli.exe runtime get bluetooth-reconnect-cached-endpoint-probe-delay-ms
AudioPilot.Cli.exe runtime get bluetooth-reconnect-success-recheck-initial-interval-ms
AudioPilot.Cli.exe runtime get bluetooth-reconnect-deferred-auto-switch-window-ms
AudioPilot.Cli.exe runtime get bluetooth-reconnect-success-timeout-grace-ms
AudioPilot.Cli.exe runtime get steam-big-picture-monitor-debounce-ms
AudioPilot.Cli.exe runtime get steam-big-picture-confirmation-delay-ms
AudioPilot.Cli.exe runtime get media-overlay-telemetry-flush-every-events
AudioPilot.Cli.exe runtime get media-overlay-telemetry-flush-interval-seconds
AudioPilot.Cli.exe runtime get media-overlay-state-trim-command-cadence
AudioPilot.Cli.exe runtime get media-overlay-state-trim-interval-seconds

# Tune diagnostics cadence for a noisy debugging session
AudioPilot.Cli.exe runtime set mixer-diagnostics-summary-window-seconds 15
AudioPilot.Cli.exe runtime set mixer-cache-window-diagnostics-log-every-n-refreshes 5

# Tune switch debounce and retry behavior
AudioPilot.Cli.exe runtime set auto-save-debounce-ms 900
AudioPilot.Cli.exe runtime set output-switch-debounce-ms 140
AudioPilot.Cli.exe runtime set input-switch-debounce-ms 140
AudioPilot.Cli.exe runtime set switch-retry-delay-ms 60
AudioPilot.Cli.exe runtime set switch-retry-max-delay-ms 120
AudioPilot.Cli.exe runtime set switch-max-retries 4

# Tune reconnect timeout-circuit behavior
AudioPilot.Cli.exe runtime set bluetooth-reconnect-timeout-circuit-threshold 3
AudioPilot.Cli.exe runtime set bluetooth-reconnect-timeout-circuit-open-ms 120000

# Tune reconnect recheck cadence and window behavior
AudioPilot.Cli.exe runtime set bluetooth-reconnect-post-attempt-quick-recheck-delay-ms 180
AudioPilot.Cli.exe runtime set bluetooth-reconnect-post-attempt-recheck-delay-ms 700
AudioPilot.Cli.exe runtime set bluetooth-reconnect-success-recheck-initial-interval-ms 180
AudioPilot.Cli.exe runtime set bluetooth-reconnect-success-recheck-mid-interval-ms 300
AudioPilot.Cli.exe runtime set bluetooth-reconnect-success-recheck-interval-ms 450
AudioPilot.Cli.exe runtime set bluetooth-reconnect-success-observed-recheck-interval-ms 220
AudioPilot.Cli.exe runtime set bluetooth-reconnect-success-stabilize-window-ms 10000
AudioPilot.Cli.exe runtime set bluetooth-reconnect-success-active-stable-ms 800
AudioPilot.Cli.exe runtime set bluetooth-reconnect-success-timeout-grace-ms 750
AudioPilot.Cli.exe runtime set bluetooth-reconnect-deferred-auto-switch-window-ms 20000

# Tune cached-endpoint probing and Steam Big Picture detection behavior
AudioPilot.Cli.exe runtime set bluetooth-reconnect-cached-endpoint-probe-attempts 5
AudioPilot.Cli.exe runtime set bluetooth-reconnect-cached-endpoint-probe-delay-ms 150
AudioPilot.Cli.exe runtime set steam-big-picture-monitor-debounce-ms 200
AudioPilot.Cli.exe runtime set steam-big-picture-confirmation-delay-ms 800

# Tune media overlay maintenance cadence for debugging sessions
AudioPilot.Cli.exe runtime set media-overlay-telemetry-flush-every-events 16
AudioPilot.Cli.exe runtime set media-overlay-telemetry-flush-interval-seconds 30
AudioPilot.Cli.exe runtime set media-overlay-state-trim-command-cadence 16
AudioPilot.Cli.exe runtime set media-overlay-state-trim-interval-seconds 15
```

Note: `auto-save-enabled`, `play-app-sounds`, `close-button-behavior`, `minimize-button-behavior`,
`tray-left-click-action`, `tray-double-click-action`, and `tray-middle-click-action` are stored under `App`; `use-scheduled-startup`,
`start-in-tray`, and `suppress-device-startup-warnings` under `Startup`; `check-for-updates` under `Updates`; and
`log-level`, `redact-log-content`, and `generate-device-reference-file` under `Diagnostics`. `schedule-timezone` maps to
`Routines.DefaultTimeZoneId`. `bluetooth-reconnect-enabled` is stored under `DeviceSwitching`.
`auto-save-debounce-ms`, `output-switch-debounce-ms`, `input-switch-debounce-ms`,
`process-monitor-fallback-interval-ms`, `bluetooth-reconnect-max-attempts`,
`bluetooth-reconnect-attempt-timeout-ms`, `bluetooth-reconnect-cooldown-ms`,
`bluetooth-reconnect-cached-endpoint-probe-attempts`, `bluetooth-reconnect-cached-endpoint-probe-delay-ms`,
`bluetooth-reconnect-only-likely`, `bluetooth-reconnect-success-stabilize-window-ms`,
`steam-big-picture-monitor-debounce-ms`, and
`steam-big-picture-confirmation-delay-ms` are persisted via `config set` and stored under
`settings.json -> AdvancedTuning`.

`runtime set` without a running GUI returns exit code `3` (`ui-host-unavailable`). Use `config set` for the supported
persistent keys when AudioPilot is closed. Headless commands load those saved values before using reconnect tuning.

## Validation And Diagnostic Codes

`config validate` returns only configuration diagnostics suitable for automation.

- Exit `0`: no warnings.
- Exit `5`: warnings found.

`refresh --json` returns:

```json
{
  "schemaVersion": "1.0.0",
  "ok": true,
  "data": {
    "success": true,
    "diagCode": "refresh-success"
  },
  "error": null
}
```

CLI surfaces stable `diag-code` values in text and JSON payloads for machine parsing.

- `switch-dry-run`: dry-run preview generated without mutation.
- `switch-success`: switch completed successfully.
- `require-current-mismatch`: `--require-current` guard failed.
- `routine-run-success`: routine execution completed successfully.
- `routine-next-occurrence`: a scheduled occurrence was found for a preview.
- `routine-not-scheduled`, `routine-has-no-targets`, `routine-no-upcoming-occurrence`: a routine cannot produce a
  schedule preview.
- `routine-state-updated`, `routine-state-unchanged`: routine enablement change result.
- `settings-invalid-data` means saving a routine change was refused, for example because the resulting settings exceed
  4 MiB.
- `routine-not-found`, `routine-selector-ambiguous`, `routine-disabled`: routine targeting or state precondition failed.
- `wait-device-found`: `wait` detected the requested device.
- `wait-device-timeout`: `wait` timed out before the device became available.
- `config-export-success`, `config-export-failed`: config export result.
- `config-import-success`, `config-import-file-missing`, `config-import-failed`: config import result.
- `invalid-hotkey-*`: invalid configured hotkey warning from validation.
- `invalid-output-volume-cap-*`, `invalid-input-volume-cap-*`, `invalid-output-stereo-balance-*`,
  `invalid-input-stereo-balance-*`: invalid or unsupported per-device output volume cap or L/R balance warnings.
- `invalid-routine-app-audio-rule*`, `routine-invalid-app-audio-rules`, `routine-duplicate-app-audio-rules`: invalid,
  exceeding-limit, or duplicate per-app volume/mute rules on a routine.
- `output-cycle-disconnected-devices`, `input-cycle-disconnected-devices`: disconnected cycle entries detected.

### Runtime Health

`diagnostics status --json` also includes `data.runtimeHealth`, which is included in a support bundle's
`diagnostics/status.json`. It reports the host mode, process-monitor mode and retained fallback reason, cumulative
dropped log count, and GUI hotkey/routine-work state. Hotkey state includes capture suspension, host-thread state,
binding count, last registration outcomes by numeric action ID, and passive gamepad/MIDI host telemetry
(`gamepadPollingActive`, `gamepadBindingCount`, `gamepadConnectedSlotCount`, `gamepadConnectedControllers`,
`midiState`, `midiActive`, `midiBindingCount`, `midiVolumeMappingCount`, `midiOpenPortCount`, and `midiBusyPortCount`);
it does not
include key values or custom names.
The MIDI listener reports `Idle`, `Starting`, `Running`, or `Failed`. Only `Running` sets `midiActive` to
`true`, even if no ports are open. CLI status never starts the listener or retries failed input.
Registration outcomes and delivery describe the last registration attempt, not a live test of shortcut delivery.
Routine work includes active/deferred counts and occupied debounce slots. These are on-demand snapshots, with no new
background sampler. GUI-backed text distinguishes automatic routines that are `active`, `paused`, or `none configured`.
JSON reports `automaticPaused`, `hasAutomaticRoutines`, and `automaticResumeUtc` under `data.runtimeHealth.routineWork`.
An indefinite pause has no resume deadline. Use `routine pause [minutes]` and `routine resume` to control the running
app's pause state; these diagnostic fields remain read-only.
Unused hook hosts can correctly be stopped. A headless command reports inactive process monitoring
and `null` GUI hotkey/routine-work state because it does not own those services.

Runtime health also includes cached audio defaults, refresh age/staleness, and split-role observations; settings-save
state and fallback storage; logging level, redaction, queue depth, and the last file-write result; and the last completed
sleep/resume recovery. Audio and recovery snapshots are unavailable in headless hosts that do not own them.
Unknown values are not reported as successful operations. Capture does not enumerate audio drivers or test hotkey delivery.

### Process Counters

`diagnostics status --json` includes `data.process`: the serving process ID and architecture, cumulative
allocated bytes, managed heap bytes, private/working-set bytes, handle/thread counts, GC collection counts, and uptime.
When the GUI is running these describe the GUI process; otherwise they describe the short-lived headless CLI.
Sampling does not force garbage collection. Compare deltas only within the same process lifetime, and use the
[application scenario runner](DEVELOPER_GUIDE.md#full-application-smoke-and-performance-trends) for repeatable trends.

## Automation Examples

```powershell
# Parse machine-readable status
$status = AudioPilot.Cli.exe status --json | ConvertFrom-Json
$status.data.availableOutputDevices
$status.data.bluetoothReconnect

# Use redaction when command output may be captured in shared logs
$safeStatus = AudioPilot.Cli.exe status --json --redact | ConvertFrom-Json
$safeStatus.data.availableOutputDevices
$safeStatus.data.warnings

# Redacted routine output hashes ids and anonymizes display values
$routines = AudioPilot.Cli.exe routine list --json --redact | ConvertFrom-Json
$routines.data.routines[0].id
$routines.data.routines[0].name

# Fail script early if output preflight fails
AudioPilot.Cli.exe cycle test output --json | Out-Null
if ($LASTEXITCODE -ne 0) {
  throw "Output cycle preflight failed"
}

# Validate configured output cycle and inspect issues
$validation = AudioPilot.Cli.exe cycle validate output --json | ConvertFrom-Json
if (-not $validation.data.isValid) {
  $validation.data.disconnectedDeviceNames
}

# Read listen state and monitor target from status
$status = AudioPilot.Cli.exe status --json | ConvertFrom-Json
$status.data.currentInputListenEnabled
$status.data.listenMonitorTargetOutputDeviceName

# Listen commands return the same listen status payload
$listen = AudioPilot.Cli.exe listen toggle --json | ConvertFrom-Json
$listen.data.currentInputListenEnabled
$listen.data.listenMonitorTargetOutputDeviceName

# Diagnostics status provides log and backup health details
$diag = AudioPilot.Cli.exe diagnostics status --json | ConvertFrom-Json
$diag.data.logBackupFiles
$diag.data.settingsBackupFiles
$diag.data.bluetoothReconnect

# Redaction overrides explicit path display for share-safe diagnostics output
$safeDiag = AudioPilot.Cli.exe diagnostics status --json --show-paths --redact | ConvertFrom-Json
$safeDiag.data.logDirectory
$safeDiag.data.settingsPath
```

## Package Usage

Check the ZIP checksum before extraction and the signature on `AudioPilot.Cli.exe` before running it.
Stable builds require Microsoft Artifact Signing. See [Windows download guidance](USER_GUIDE.md#download-verification-and-windows-warnings).

```powershell
# Self-contained package: no separate .NET runtime install required (archive contains a top-level AudioPilot\ folder)
Expand-Archive .\AudioPilot-1.0.0-SelfContained-win-x64.zip -DestinationPath .
.\AudioPilot\AudioPilot.Cli.exe status --json

# Framework-dependent package: requires the .NET Desktop Runtime
Expand-Archive .\AudioPilot-1.0.0-FrameworkDependent-win-x64.zip -DestinationPath .\AudioPilot-FD
.\AudioPilot-FD\AudioPilot\AudioPilot.Cli.exe version
```

## Contributor Notes

- Command parsing: `AudioPilot.Core/Cli/CliCommand.cs`
- Command execution: `AudioPilot.Core/Cli/CliCommandExecutor.cs`
- Headless host entry point: `AudioPilot.CliHost/Program.cs`
- In-app CLI adapters by command family: `AudioPilot/ViewModels/AppViewModel.Cli.cs` and
  `AudioPilot/Services/Cli/AppCliRuntimeService*.cs`

Related docs:

- User guide: [USER_GUIDE.md](USER_GUIDE.md)
- Developer guide: [DEVELOPER_GUIDE.md](DEVELOPER_GUIDE.md)
