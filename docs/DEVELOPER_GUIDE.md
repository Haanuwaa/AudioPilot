# Developer Guide

This guide explains the AudioPilot architecture, repo layout, and contributor guardrails.

Use this page when you need implementation context. Use [CONTRIBUTING.md](CONTRIBUTING.md) for the contributor workflow
and [CLI.md](CLI.md) for the exact CLI contract.

## Contents

- [Architecture and ownership](#architecture-at-a-glance)
- [Settings and serialization](#json-serialization)
- [Windows and UI](#windows-and-ui-shape)
- [Audio implementation](#audio-implementation-split) and [routines](#routines)
- [CLI architecture](#cli-architecture)
- [Logging and privacy](#logging-and-privacy)
- [Caches](#snapshot-and-cache-fast-paths) and [tuning](#tunable-controls)
- [Testing](#testing-strategy), [profiling](#runtime-profiling), and [release validation](#release-validation)

## Platform Baseline

- The compile-time API and installer floor is `net11.0-windows10.0.19041.0`, corresponding to Windows 10 version 2004
  (build 19041).
- Official support covers Windows 11 and currently supported Windows 10 Enterprise/LTSC editions that meet that build
  floor, subject to the Microsoft and .NET 11 support lifecycles.
- The build floor expresses technical compatibility; it does not make every newer Windows build or edition
  vendor-supported.
- Windows 8 and 8.1 are not supported.
- The .NET 11 CPU baseline applies to every deployment mode. On x86/x64 it includes SSE4.2 and POPCNT;
  older CPUs such as Intel Core 2 are not supported. ReadyToRun images can fall back to JIT compilation on supported
  CPUs that lack the newer R2R instruction-set target. See Microsoft's
  [hardware compatibility notes](https://learn.microsoft.com/en-us/dotnet/core/compatibility/jit/11/minimum-hardware-requirements).
- Do not raise the Windows SDK floor casually. Guard newer APIs explicitly if support policy changes.

## Dependency Servicing

Package versions and selective transitive overrides live in `Directory.Packages.props`; committed lock files make
restores reproducible. NAudio.Core declares a minimum `System.Numerics.Tensors` version of 9.0.0. We pin 11.0.0
to match the app's .NET 11 target. NAudio uses the compatible floating-point `TensorPrimitives.Add` and `Multiply`
operations, not the formerly experimental tensor types that changed in .NET 10. Test-tooling overrides stay on
their existing release lines and are not shipped with the app. Remove an override when its parent package supplies
an equal or newer compatible version; do not downgrade that parent dependency to retain an old pin.

For dependency changes, inspect the complete restore diff, refresh affected third-party notices, and run the relevant
build, regression, and native smoke checks. A servicing version alone is not evidence of a performance improvement.

## Architecture At A Glance

`AudioPilot.sln` is the single solution. The WPF desktop app (`AudioPilot`), shared WPF UI library
(`AudioPilot.Ui.Shared`), WPF-free shared domain library (`AudioPilot.Core`), scoped WinRT interop library
(`AudioPilot.WinRT`), headless CLI host (`AudioPilot.CliHost`), tests, installer, and updater have component folders at
the repository root. `AudioPilot.CliHost` references `AudioPilot.Core` directly without pulling in WPF or tray
dependencies. `AudioPilot.Updater/AudioPilot.Updater.csproj` owns the updater engine; its `Ui/` and `Protocol/`
directories contain separate supporting projects (`AudioPilot.Updater.Ui` shares themes, localization markup, and
dialogs via `AudioPilot.Ui.Shared` without referencing `AudioPilot`). See the
[updater guide](../AudioPilot.Updater/README.md) for their boundaries and validation tools.

- UI: WPF windows plus view models.
- Coordinators: multi-service orchestration for app and workflow behavior.
- Services: domain behavior grouped by audio, Bluetooth, configuration, hotkeys, UI, and internal coordination.
- Platform: low-level OS integration, COM, single-instance handling, and cache/materialization helpers.
- Threading: STA UI thread plus a dedicated Core Audio COM worker.
- Hotkeys: WM_HOTKEY registration plus low-level keyboard and mouse hooks where needed, alongside `GamepadChordService`
  (adaptive XInput polling with `XInputGetStateEx` Guide support plus passive PlayStation DualShock 4 / DualSense /
  DualSense Edge and generic HID/DirectInput Raw Input via `hid.dll`), `MidiHotkeyService`, and
  `MidiVolumeControlService` sharing a single reference-counted `MidiInputHub` over `WinMmMidiInputBackend`
  (`winmm.dll` `CALLBACK_WINDOW` with debounced hotplug refresh and busy-port retry). All hosts stay dormant with zero
  threads, timers, or open handles when no bindings, mappings, or captures are active.

Foreground volume shortcuts capture the foreground PID before leaving the native input callback (resolving hosted
`Windows.UI.Core.CoreWindow` child PIDs inside `ApplicationFrameWindow` for Store/UWP apps). The Core Audio
worker resolves its creation time, enumerates fresh playback sessions across active outputs, and checks process
ancestry with creation-time guards. Matching uses process identity, never a shared executable name. One operation
runs at a time. Related shortcuts retain input order in bounded queues; compatible volume repeats can coalesce,
while mute remains discrete. Explorer targets exclude shell descendants, and queued work checks shutdown cancellation
before accessing or changing audio.

Microphone holds use the existing keyboard/mouse hooks, `GamepadChordService`, and `MidiHotkeyService` for press and
release (releasing immediately on desktop switches such as UAC or lock screen). Each press has a generation so delayed
callbacks cannot act on a later press. A release check runs every 16 ms only during an active hold. Idle push-to-talk
waits on a coalesced event signal; endpoint notifications trigger a fresh read, and writes occur only when needed.
`MicrophoneHoldService` owns the mode/hold lease, mute precedence, cancellation, and restoration before Core Audio
shutdown. Endpoint reconciliation retains original states for unchanged microphones without briefly unmuting them.
Temporary hold-to-mute restores only while it retains ownership and the current mute still matches its temporary
value. Endpoint writes carry an operation context; observed external mute transitions invalidate temporary ownership.
Repeated notifications of the captured baseline do not invalidate it. Hardware notifications can lag, so handlers
also request a fresh read. System state refreshes must not be treated as new user mute requests. Push-to-talk
activation requires a registered hotkey and a persisted enable setting.
While a talk press has the microphone open, a refresh or write that is still queued after 150 ms can be
canceled. The hold loop then attempts to mute the endpoints it already owns. A call that started retains
exclusive ownership until it returns. After 500 ms the app warns that mute is unverified and continues waiting.
If an unmute finishes after the press ended, the worker tries to mute again before taking another job.
If an opening or release write fails, the same worker attempts to mute before taking another job.
Windows may have changed the endpoint even when the operation reported failure.
These timings are software safeguards and cannot bound how long an audio driver takes to respond.
Fault recovery retains the mode's original mute states, attempts every endpoint, and makes at most three timed retries.
Failed endpoint handles are refreshed without discarding their saved states. After retries are exhausted, a new input,
device change, or settings application can retry; idle failures do not poll. User mute/deafen choices supersede older
restoration states. Unregistering a hold invalidates delayed callbacks before cancellation is announced, and consumed
keys/buttons remain suppressed until release across binding changes.

`Services/Routines/RoutineExecutionService` runs the same execution sequence for the GUI and headless CLI:
check conditions, resolve saved targets, reconnect when needed, switch devices or application routes, apply volume/mute
actions, and return a `RoutineExecutionResult`. It clones the routine before dispatching execution to the thread pool,
so synchronous device calls and COM-worker waits cannot block the calling UI dispatcher. It checks cancellation between
effects and keeps output/input failures independent. `RoutineExecutionOperations` supplies the audio and reconnect boundary
for native execution and isolated tests; it does not own or dispose the caller's services.

The GUI retains overlays, history, and presentation state. `RoutineRuntimeCoordinator` owns process and Steam monitors,
lazy schedule/network/focus coordinators, system-event coordination, configuration snapshots, and bounded background work.
Routing and Steam refreshes use owned debounce slots; replacing work cannot release its replacement's slot. Shutdown
rejects new work, cancels pending work, drains it, and then disposes native monitors without materializing unused ones.
`AppViewModel` supplies execution and presentation callbacks and restores active routine effects before final disposal.
`RoutineLifetimeService` owns active application/Steam sessions,
per-application routing leases, activation claims, cancellation, and process-monitor subscriptions. It serializes
stateful execution and deferred routing with restoration. Snapshot capture and native restoration/cleanup run off
the UI dispatcher; presentation and monitor updates resume on the caller's context. Cancellation is checked after
snapshot capture before any action runs. Deactivation keeps the audio gate until cleanup and teardown finish, and
rechecks session ownership after dispatching the background work. Deactivation captures a specific session generation;
queued work cannot remove a replacement session or restore across a newer activation. Process snapshots include
start time when Windows exposes it, so PID reuse does not keep an expired session or routing lease alive.
`RoutineApplicationRouting` contains the process-matching and lease-reconciliation rules without WPF dependencies.
The host still supplies monitor scheduling, native audio operations, and presentation callbacks.

`RoutineAppAudioClaims` holds tracker references for one refresh in activation priority order. Each live
session checks the relevant trackers. Pending leases consult only strictly newer activations. Overlapping
trigger branches share a tracker. Keep historical session keys for the activation lifetime so a temporarily
absent session cannot trigger a second duck or lose a manual adjustment. Temporary playback changes
require a session instance ID. Compatible late arrivals share a restoration scan in groups of up to
128 records. Preserve ownership and previous duck layers if a group cannot be combined.

A routing refresh carries outstanding output work into a replacement input refresh. Clear that demand
only after the current pass completes successfully. Apply and reset use the same bounded ancestry walk.
Reset checks live identities and stops on an unreadable ancestor.

Speech subscriptions restricted to input activity share the timestamp of their last successful capture scan.
Their two-second deadline runs independently of activation and restoration. The editor preview enforces
the same limit. Expiring one subscription must preserve other authorized consumers of the source.

Playback level detection uses one `PlaybackSignalGate` per trigger and process. The editor uses the same gate
with an independent read-only sampler while the level controls are visible. Both evaluate unrounded session
peaks on a 50 ms interval. Only the display rounds to whole dBFS. A missing reading interrupts a pending
activation, while a confirmed stream end starts the quiet timer. Gate progress measures elapsed sample
time, independent of UI redraws and of any app volume fades.

When adding trigger fields, check `RoutineTrigger.ConfigurationKey` for duplicate detection and runtime
identity, `AudioRoutine.TriggerFingerprint` for editor changes and `AppViewModel.AreRoutineListsEquivalent`
for pending saves and CLI draft conflicts. A fixed release level and an automatic one can be numerically
equal while representing different choices for the next edit.

Deferred application routing is accepted only by a host that can continue monitoring it; a headless command reports
the pending route as a failure. Explicit routine volume targets
take precedence over automatic post-switch volume restoration.

`RoutineReadinessService` uses read-only operations for the CLI's `routine check`. It shares condition evaluation,
persisted endpoint resolution, application selection, and GUI mute guards with execution, while inspecting each
requirement independently and retaining all blockers. It performs no reconnects, audio writes, settings saves, or
last-run updates. Endpoint volume reads/writes and step policy live in `Services/Audio/EndpointVolumeOperations`;
overlay formatting and caller-specific mute/ownership policy remain with their callers.

Runtime health is captured on demand for diagnostics and support bundles. Snapshots expose state and counts rather
than captured inputs, hotkey combinations, or custom routine names. Headless hosts explicitly omit GUI-owned state.
The runtime-health snapshot reads cached audio defaults and distinguishes incomplete role samples from confirmed split
roles. The GUI's separate **Check audio defaults** action reads availability for the two detection roles on the existing
Core Audio worker. It keeps its timestamped result separate from cached role data and collects no endpoint identities.
Save, logger-write, and resume producers retain only their last outcome; diagnostics does not add workers or polling.
The same structured health fields are exposed by CLI diagnostics and support bundles. Routine pause deadlines use
remaining monotonic duration when reporting an expected UTC resume time.

The Diagnostics window reuses these snapshots and the bounded execution-history recorder. Build identity is captured
once by `AppBuildInformation` and shared with support-bundle metadata. It contains application/runtime details without
user paths or settings. Deployment is embedded as assembly metadata, rather than inferred from install paths.
The operation list reuses the CLI redaction projection and bounded history, filters snapshots without collecting,
and preserves full unfiltered history when copying. Switch boundaries and completed mute writes record their source
once; retries that have not completed are not labelled confirmed failures. Resource comparisons retain one previous
sample only. The window also provides static next-step guidance and single-entry copying.
New switch/mute entries retain the ambient service trace ID and emit a name-free completion record for log correlation.
Bundle export shares a typed result with the GUI so expected missing logs do not masquerade as export failure.
Queued GUI exports recheck cancellation on the dispatcher before collection starts. Bundle payloads carry collection
issues separately from written-file status; the manifest and CLI distinguish an explicit query failure from idle media.
Direct CLI selection shares the switch trace/history boundary without additional endpoint-name reads. Deferred routine
history keeps its accepted `success` flag while reporting the `awaiting-app-audio` outcome in both GUI and CLI.
Setting-review navigation closes the dialog before revealing the relevant tab, without applying drafts.
The routine editor uses
`RoutineReadinessService` against an edited snapshot and invalidates feedback when the editor changes. Neither UI
adds continuous collection. Automatic-routine pause belongs to the runtime/lifetime owners: manual commands remain
available, queued automatic activations are invalidated, active work can complete, and deactivation remains enabled.
Its session-only relative timer is disposed during shutdown. Resume re-evaluates current state and rebases the
scheduler rather than replaying missed occurrences.

Show AudioPilot, Device Picker, and Quick Mixer prefer `WM_HOTKEY` so Windows can grant foreground activation
permission. The keyboard hook passes those presses through and schedules a fallback when the native message is
missing after 80 ms. Delivery correlates native messages with the physical key cycle and debounces the original press
times. Injected input does not change the physical repeat state. A fallback retains its foreground check through
window preparation. Pending dispatches are dropped if capture, registration, or shutdown invalidates them. See
[Windows hotkey activation behavior](https://devblogs.microsoft.com/oldnewthing/20090226-00/?p=19013).

Window restoration requests normal activation and checks the native foreground window. If Windows declines activation
after the main-window shortcut and the original foreground still matches, AudioPilot raises the main window for up to
three seconds without changing keyboard focus. A click, activation, dismissal, or switch to another app clears topmost.
If the raise times out or focus moves to another app, the next main-window shortcut retries the show while AudioPilot
is still in the background. Other show requests use normal window stacking. WPF's `IsActive` can be true while another
process still owns foreground.

## Repository Taxonomy

### `Platform/`

Use this for low-level OS-facing helpers such as COM, threading, single-instance activation, and cache materialization.

Do not put workflow orchestration here.

### `Coordinators/`

Use coordinators when one behavior spans multiple services or UI concerns.

Keep core domain logic in services whenever possible.

### `Services/`

The repo separates services by responsibility, including audio, Bluetooth, configuration, hotkeys, internal
coordination, and UI concerns.

`Services/Internal` is reserved for service-layer coordination that should not become a broad app-facing entry point.

## JSON Serialization

All application JSON uses the .NET runtime's `System.Text.Json`. Settings and
routine persistence share the cached, read-only `SettingsJson.Options`; CLI
response envelopes and IPC retain their separate protocol options. Imports use
`SettingsJson.ImportOptions` to reject unmapped and non-persisted properties at
every nesting level. Settings and routine import checks derive their accepted
property names from that same serializer contract.

Settings and routine imports accept case-insensitive property names and require
valid JSON syntax and value types. Duplicate names, including case variants, are
rejected in imports. Partial settings imports merge nested objects, replace
arrays, and generally ignore null values for known properties. One exception is
`Hotkeys.Listen.MonitorOutputDeviceStableId`. An explicit null clears it, as does
changing the monitor device ID without supplying a replacement stable ID.
Unknown null-valued keys still fail validation. Full replacements are normalized after reading.
Use `JsonDocument` for read-only inspection and `JsonNode` when modifying a tree.

`AudioRoutine` defers trigger-dependent normalization through the JSON
deserialization callbacks so property order cannot discard trigger configuration.
Persisted model enums use generic `JsonStringEnumConverter<TEnum>` attributes.
`DefinedEnumJsonConverterFactory` wraps the runtime converters to reject
undefined enum values before model setters can normalize them, while preserving
named model enums and numeric schedule weekdays. UI-only properties use
`JsonIgnore`. Settings extension data uses `JsonElement`
and survives cloning without converting date-like strings or large numbers.

### Settings Schema Evolution

`Settings.CurrentSchemaVersion` is the settings storage contract, independent of
`AudioPilotVersion` and the CLI response envelope version. All three currently use `1.0.0`.
Full profiles and merge patches use `Routines.Items`. Standalone routine exports use a
`Routines` array in their own envelope. There is no settings migration step.

The UI groups settings by what users want to import. Several groups span or
subdivide JSON sections. **MIDI** owns the entire `Midi` section, including volume
controls, indicators and port filters. Shortcuts triggered by MIDI stay with their
actions. **Switching** includes `DeviceSwitching.Fallback`, while the output and
input groups own their respective device lists. **Appearance** owns `App.Theme` and
`App.Language`. When adding a field, check the section clone, the change preview
in `AppSettingsTransferCoordinator` and the selected values in
`SettingsImportSelection.Prepare`. Test that importing another group leaves
the field unchanged.

Missing settings receive model defaults. Whole and fractional volume steps, routine volume levels, and seek durations
are part of the `1.0.0` storage contract.
Loading checks the declared schema before decoding the settings model. A newer schema shows an update warning,
preserves the original file and uses defaults in memory if its fields cannot be read.
Even when decoding succeeds, the settings loader omits all routines from a newer schema in memory.
Older code could otherwise run actions without understanding their conditions or volume limits.
Startup leaves the existing Windows startup registration alone in this case.
Saves check both the model and the destination under the settings lock. Before
making a fallback authoritative, the save also checks the readable primary schema.
Saves compare UTF-8 bytes and skip parsing only when the document matches the outgoing content
or a previously validated fingerprint. Always check the full file, even when it exceeds the
comparison buffer. Clear rented buffers before returning them because profiles can contain private data.
JSON/ZIP exports reject unsupported schemas before creating or replacing a destination,
since typed models cannot preserve unknown nested fields.

`AppDataPaths.ResolveProfile` supplies the same primary and fallback pair to settings and fast CLI reads.
Managed portable copies use the stable `data/` directory as their identity across payload generations.
Flat builds use the executable directory. Both derive a private fallback from the normalized primary path
under `%LOCALAPPDATA%\AudioPilot.Portable`. Keep MSI settings, backups and local state outside this pair.
A writable primary directory can still hold local state when only the settings file is read-only.

After a successful fallback save, `settings.json.<location-hash>.location` in the
fallback directory keeps that location authoritative for this primary/fallback
pair across restarts, even if the old primary remains readable or becomes writable
again. The marker contains no directory paths. It is committed only after the
fallback settings file, is not rewritten on ordinary saves, and is included in the
transactional settings reset. If marker creation fails, Save reports failure.
Missing authoritative fallback files recover from their own backups before older
primary backups; they do not silently load the stale primary settings file.

GUI saves capture their intended field changes before waiting for the settings
write semaphore. Under that semaphore, `SettingsSavePatch` applies those changes
to the latest committed settings and validates the merged result before writing.
Unedited fields retain concurrent CLI changes. Changed collections are replaced
as a unit, and an explicit GUI edit wins a conflict on the same field. CLI
publication preserves the editor involved in a pending GUI save; runtime settings
still update. Edits made after the captured save remain eligible for the existing
trailing autosave pass.

When a future change needs migration, implement and test it in the same release
as the change, before distribution. Users should not need to edit released
settings manually. Advance the schema when adding persisted keys, renaming or
moving keys, changing types, or changing stored meanings. Imports reject unknown
fields. Local profiles discard unrecognized root fields. Unrecognized fields in
shortcut groups, MIDI mappings, device roles, fallback settings, routine actions
or triggers (including nested app audio and speech rules) trigger recovery.
Unreadable conditions stay available for repair and block execution.
Include additive fields in the schema and supply safe defaults when they are absent.
App changes that do not alter the storage contract need no schema bump.

- Transform versioned JSON before deserializing into the new model, so old keys
  and values are not discarded before migration can read them.
- Use the same ordered migration steps for startup, backup recovery, and imports.
  Partial imports must preserve omitted values instead of introducing defaults.
- Preserve a recoverable original before replacing a file. Validate the migrated
  result and write atomically under the settings lock; conversion or write
  failures must leave the original available and report an actionable error.
- Define downgrade handling explicitly: never silently save over an unsupported
  newer schema and discard fields the running version does not understand.
- Keep fixed JSON fixtures from released schemas in `AudioPilot.Tests/Fixtures/Settings/`.
  The `1.0.0.json` fixture checks non-default values through loading, saving, and
  both import modes. Do not regenerate old fixtures from changed models. Test
  repeated loads, imports, downgrade behavior and failure recovery.

## Windows And UI Shape

The presentation surfaces share the app's theme and localization resources:

- `MainWindow`: the on-demand primary view for device lists, mixer, settings, and restore behavior.
- `OverlayWindow`: transient visual feedback for switching, volume, media, and similar quick actions.
- `QuickDevicePickerWindow`: searchable output/input switching without opening the main window.
- `QuickMixerWindow`: tray and hotkey access to output and input controls with live activity meters.
- `ListManagerWindow`: expanded device-order and routine browsing that edits the same draft as the compact lists.
- `RoutineEditorWindow`: modal routine editor with inline trigger editing via `RoutineTriggerEditorPanel`
  (`RoutineTriggerEditorWindow` is retained only for test overrides).
- `PackagedAppPickerWindow` and `RunningAppPickerWindow`: modal application pickers shared by routine triggers,
  requirements, and routing.
- `DiagnosticsWindow`: on-demand health snapshots, recent operations and redacted support exports.
- `AboutWindow`: version, build details, license, and project/documentation links.
- `DeviceVolumeCapWindow`: per-device output volume cap and L/R stereo balance editor.
- `PauseDurationWindow` and shared `AppDialogWindow` (in `AudioPilot.Ui.Shared`): confirmations, warnings and custom
  automatic-routine pause duration.
- The separate updater process owns `UpdaterWindow`, reusing shared themes, dialogs, and localization via
  `AudioPilot.Ui.Shared` while its controller owns transfer, installation and recovery lifetimes.

### UI Layer Rules

- `MainWindow` should stay focused on window wiring, dispatcher boundaries, and concrete WPF interactions.
- `AppRuntimeHost` owns eager runtime composition, hotkeys, hot-plug/resume subscriptions, forwarded CLI work, and
  ordered shutdown. It must not depend on a materialized main window.
- `WatchPublisher` starts after initialization succeeds. The host waits for all four listeners to drain
  on shutdown before disposing the view model and its audio services. After the handshake, a listener
  monitors the pipe for disconnects or unexpected input so a quiet client can free its slot immediately.
  The watch v1 handshake accepts only `0x01` (ordinary) and `0x81` (redacted). Each redacted subscription
  masks names and routine IDs with its own key before serialization. Keep the shared sample unchanged
  for other listeners. The CLI validates masked labels and never falls back to an ordinary subscription.
- `AppRuntimeServiceBundle` owns audio-service disposal, Bluetooth watcher-cache cleanup, and the GUI's device cache
  and Core Audio executor. Concurrent disposal callers await the same completion. The host withholds platform-resource
  release when an external microphone-hold owner has not drained. Injected headless bundles do not own global COM resources.
- `AppTrayIconService` owns the taskbar icon and tray menu. `AppMainWindowManager` is the only production path that
  constructs, shows, hides, or closes `MainWindow`.

- `ViewModels/AppViewModel*.cs` owns application state, command entry points, and orchestration across services;
  `ViewModels/SettingsEditorViewModel*.cs` owns Settings tab drafts, hotkey capture drafts, field validation, and
  conflict warnings; `Services/Cli/AppCliRuntimeService*.cs` owns GUI-backed CLI command execution.
- `AudioTestingViewModel` owns endpoint-test commands, monitor preferences, meter updates, and test-service cleanup.
  Device panels bind through `AppViewModel.AudioTesting`; switching the default device remains application
  orchestration.
- Resume-registration results belong to the coordinator layer, keeping recovery and registration coordinators
  independent of nested `AppViewModel` types.
- Extract cohesive UI behavior when it has its own responsibilities or reuse. Keep trivial forwarding and one-line
  conditions in their callers; a new `MainWindow*Helper` or `AppViewModel*Helper` is not required for every decision.
- Services should not reach up into WPF controls or assume a specific window state.

Practical rule: concrete-control behavior belongs in a window or window helper;
tray/menu behavior belongs in `AppTrayIconService`. If logic reasons about
switching policy, persistence sequencing, or app state, it probably belongs in
`AppViewModel`, a coordinator, or a service.

### Interface Localization

The app and standalone updater share the same eighteen catalogs. See [Contributing Translations](TRANSLATIONS.md)
for the app cultures, installer cultures, launcher strings, and validation commands. The CLI uses a [request-scoped language](../AudioPilot.Core/Cli/CliLanguage.cs)
for interactive text. Keep command syntax, JSON and diagnostic codes invariant. Redirected text defaults to
English unless the caller appends `--lang <code>`. The portable launcher's graphical errors follow the
Windows display language before the managed app starts.

#### Adding a Language

1. Copy [the neutral English catalog](../AudioPilot.Core/Localization/Strings.resx) to
   `AudioPilot.Core/Localization/Strings.<culture>.resx`. Keep every key and preserve the numbered format arguments.
2. Register the culture and its language-label key in
   [LocalizationService.Languages](../AudioPilot.Core/Localization/LocalizationService.cs).
   Add the label to every catalog. Use the language's own name so users can recognize it in any interface.
3. Run `./scripts/run-tests.ps1 -Category unit -TestClass LocalizationServiceTests` to check catalog parity and
   format arguments. Review the narrowest window sizes and switch languages with a draft or a dialog open.
4. Run [the publish payload validator](../scripts/validate-publish-payload.ps1) against the published app folder.
   Confirm the new culture folder and `AudioPilot.Core.resources.dll` are in the ZIP and MSI.
   Check the updater UI if the package includes it.

#### Localizing UI text

Use `{loc:Loc Resource_Key}` for fixed XAML text and `{loc:LocBinding MessageProperty}` for a `LocalizedText` message
or enum display value. The inherited `LocalizationContext.Service` allows an isolated service in tests. Hover
behaviors forward that scope from their owner because behaviors are outside the logical tree. Display messages
retain resource keys and arguments until rendering; language changes update existing bindings and dialog actions.
Preserve device names and application/user data as arguments. Numeric formatting, command syntax, logs, and
persisted enum/identifier values remain independent of interface language.
Use `LocBinding Message=True` for existing app-owned messages shared with logs or CLI output. `AppMessages`
recognizes those messages at presentation time and preserves user-supplied names, paths, and technical details.
Prefer `LocalizedText` with explicit arguments for new UI messages.
For app-owned settings failures, attach resource keys with `SettingsFailure.WithPresentation` while retaining the
original exception type and message. Dialogs can then translate the guidance and include raw platform errors as
verbatim arguments. Keep logs and CLI output on their existing invariant paths.
Routine validation follows the same boundary. `ValidateMessage` methods return resource keys for the editor,
readiness checks, and save diagnostics. Their string-returning counterparts retain English for internal callers.
Localize CLI presentation separately.

`Settings.App.Language` defaults to `System`. The Settings selector previews immediately and persists through Apply or
auto-save. It must not reload settings, rebuild device rows, or restart active operations. Pending Apply uses an edit
revision to preserve a newer language selection. Settings search refreshes without revealing a match or moving the
viewport. Native Windows dialogs continue to use Windows' language.

Use item templates to translate selector labels while keeping their selection keys and item objects stable.
Diagnostics rerenders the captured snapshot on a language change. It collects new information only when requested.
The app passes its language and theme to the updater at launch. It can refresh both together with a
`presentation` command on the authenticated channel. This does not start the updater or approve an update.
Resource tests check catalog keys, format arguments, compiled translations, and XAML references.
The updater runtime stager preserves
culture subdirectories, hashes resource files by relative path, and includes them in repair and ownership-aware cleanup.

The MSI uses one [WiX catalog](TRANSLATIONS.md#find-the-right-strings) per build. The standard release uses
`en-US`. The installer project flattens the default culture output to `bin/<platform>/Release/AudioPilot-*.msi`.
Pass `-p:InstallerCulture=es-ES` to the installer project to test a Spanish MSI. The setup language is independent
of the interface language selected after installation.

### UI Stall Recovery

While a window or menu is visible, the monitor samples a cancellable Input-priority dispatcher operation every
two seconds from a worker. With no visible UI it waits for an activity signal without a polling timer.
`UiResponsivenessMonitor` offers recovery after 20 seconds of sustained UI-only delay, once per stall. Native power
callbacks reset the deadline even if suspend/resume both occur between samples or the dispatcher is blocked. Window
power notifications and sampling gaps over ten seconds provide fallback resets. Detection is suppressed during
debugging, startup, shutdown and update handoff. Power callbacks only update atomic state; they never call UI/audio APIs.
Normal shutdown drains the monitor before disposing the logger; all stop callers share its completion. Recovery launch
runs separately, with one attempt in flight and up to three attempts spaced at least ten seconds after a failure is
observed. Cancellation prevents queued launch work from starting and observes late native-call failures without
waiting for an uncancellable Process.Start. Native power subscriptions are removed when the monitor stops.
Logs contain timings and fixed event names, not stacks, audio or memory dumps.

Recovery starts the same executable in an independent process only after a stall. It preserves an isolated diagnostic
session and removes updater control variables. The private recovery argument
grants no authority: process path, user/session, creation time and the current pipe owner are checked separately.
A scoped lease prevents duplicate automatic recovery windows. Ownership checks never forward the original request;
prompt cancellation stops observation, and exited/recovered/replaced owners dismiss automatic prompts without taking
ownership or restarting. Manual second-launch recovery and explicit Retry/restart still acquire normally. Force termination
still requires explicit approval and a fresh exact-owner probe, with existing graceful-close and microphone warnings.

### Windows Sign-In Registration

`StartupService` manages either the per-user Run value or the optional Task Scheduler logon task selected by
`Startup.UseTaskScheduler`. `WindowsStartupTaskStore` owns `AudioPilot Startup <SID>` in the root task folder,
scopes COM objects to each operation, and registers with the interactive user token and least privilege. It adds no
package dependency.

The task uses no configured logon delay, normal process priority, no idle/network/battery requirement, and no execution
time limit. `StartupTaskDefinition` compares effective task values because Windows omits schema defaults and converts
the trigger SID to an account name. XML boolean values accept both textual and numeric forms. Initialization and path
repair preserve a manually disabled task or trigger; an explicit startup-enable action restores it. Startup
reconciliation runs off the dispatcher, and a healthy Run registration avoids Task Scheduler COM calls. Tray startup
attempts actual registration immediately and retries asynchronously every 250 ms for up to ten seconds, with shutdown
cancellation and the existing main-window fallback. Retry timing is logged; individual registration failures use debug
logging during this bounded startup window.

The live Run at Startup toggle, UI saves, CLI configuration, and imports persist startup changes with a registration
rollback if registration or settings persistence fails. The debounced live toggle checks for newer user intent again
after acquiring the settings write lock and runs registration off the UI thread. Manual JSON edits are reconciled at the
next app launch. Installed and portable copies share a Run value and a scheduled task per user. Reconciliation checks
each entry against the current executable before making changes. A different path requires an explicit startup enable
in the desired copy. MSI removes its own task only after successful uninstall, excluding major upgrades. Disable
portable startup before deletion. Live tests and benchmarks must preserve both the Run value and the task, including its
disabled state. The production task launches the GUI executable directly, without a shell. Console test helpers must use
`ProcessStartInfo.CreateNoWindow` with `UseShellExecute=false` to prevent console flashes.

The integration filter excludes tests marked `Execution=Explicit`. Strict live audio runs reject both
skipped and non-runnable hardware cases. Run `StartupTaskIntegrationTests` separately with explicit consent.
It briefly registers a uniquely named task, checks Windows normalization
and disabling, and removes it in `finally`. It does not launch the application or affect the user's AudioPilot task.
Run it explicitly:

```powershell
dotnet test --project AudioPilot.Tests/AudioPilot.Tests.csproj -c Release -- --filter-query '/*/*/StartupTaskIntegrationTests/*' --explicit on
```

Actual sign-in timing needs measurement across real logon sessions.

### Passive Update Checks

`UpdateCheckViewModel` serializes opt-in checks, cancels them on disable/shutdown, and retains the daily success or
hourly failure cooldown across option toggles. `GitHubReleaseService` requests public metadata with a ten-second
timeout, a one-MiB decoded response limit, no cookies or redirects, and a repository-controlled release URL. Its
per-instance ETag cache retains only validated metadata, reuses it on HTTP 304, and clears it when the release endpoint
returns 404. Conditional requests and compression reduce repeated transfer and parsing; checks remain unauthenticated
and are still subject to GitHub's rate limits. No update assets are downloaded.

### List Reordering

`ListBoxReorderBehavior` handles drag thresholds, selection gestures, insertion feedback, and edge scrolling for output,
input, and routine lists. Only a drag originating in the same list is accepted, and a change to item order or membership
during the drag invalidates the drop. Cancellation does not mutate the collection. `ListReorderRequest` preserves item
identity and relative order using collection Move events; view-model handlers maintain display numbering and existing
save semantics. The buttons and keyboard shortcuts remain available without a mouse. The behavior releases its timer and
adorners on drag completion, unload, or detach.

### Windowless Tray Startup

The tray service uses H.NotifyIcon.Wpf and explicitly creates its native icon with
`ForceCreate(enablesEfficiencyMode: false)`. AudioPilot must not opt into process
throttling when hidden: hotkeys, overlays, monitoring, and scheduled routines remain
active. Readiness requires native registration, so failed registration keeps the
main window accessible. Cached bitmap frames are converted synchronously through
the library's bitmap stream API, avoiding its URI-based `IconSource` conversion.
Mouse and keyboard menus share signed screen-coordinate handling; Escape returns
focus to the notification area. Native tray regression tests are opt-in visual tests.
If dynamic menu population fails, Show and Exit remain available for recovery.

Windows reports balloon clicks by tray icon. Sending another banner before the previous one closes can
silence clicks on the first banner. `TrayBalloonQueue` waits for a click, dismissal, or expiry and checks
eligibility again before sending. Up to eight requests can wait. If the shell stops responding, the queue
rejects waiting requests after a minute (longer for extended accessibility timeouts) and preserves the active
click target. A fresh request can resume delivery after another five minutes without a callback.

When checking clicks in Windows Sandbox, wait for the intended banner to appear under the pointer.
The shell's shown event can precede the visible banner by more than a second. Verify the native click
callback and the requested destination for each banner, including when requests arrive together.

Configured launches initialize `AppRuntimeHost` without constructing `MainWindow`
or a main HWND. The tray icon is published only after startup initialization has
produced a usable runtime. At the next dispatcher-idle opportunity, the tray
service resolves and measures an unattached representative menu template once;
the real menu is still rebuilt from current device, routine, hotkey, and window
state every time it opens.

Show, Settings, and activation requests go through `AppMainWindowManager`, which
serializes creation and retains one successfully created window for the rest of
the process. The default Output panel is created with that window, while Input,
Routines, and Settings are materialized only when first selected. Hide before
first Show is a no-op and must never call the window factory. A failed on-demand
construction leaves the tray runtime operational; another attempt occurs only
after a later explicit request.

The overlay service starts disabled until saved settings are applied. When enabled,
both visible and tray startup prepare a reusable overlay without showing it or
creating its native window handle. Disabling overlays releases presenters and
invalidates queued preparation/presentation work. Routine scheduling and hotkeys
remain independent of the views; the routine status display timer runs only while
the Routines tab is visible. Deferred tab content is retained after first selection
so tab changes preserve edits and do not repeatedly construct controls.

Overlay icons are explicit `OverlayIcon` presentation metadata backed by shared frozen vector geometries. Do not
infer mute or playback state from display strings. Keep explanatory text, use neutral icons for unconfirmed commands,
and clear icon state when reusing a presenter for another message.

Overlay HWNDs use native input transparency and no-activation styles so they cannot
intercept clicks or steal focus. Display-change work is marshalled to the overlay
dispatcher. Fade-out storyboards are controllable and removed when interrupted or
completed, allowing rapid successive hotkeys to reuse the same window safely.
Overlay width is 360 device-independent units, constrained to the target work
area. Native positioning uses physical pixels. Cross-monitor moves relocate the
HWND before measuring at its actual DPI; a queued layout pass reconciles native
size changes. DPI-change suggested rectangles do not replace the selected monitor.
The monitor scale-factor API is only an initial estimate, since it can differ
from the window DPI. Invalidated monitor handles are resolved again after
display changes.

The main window first renders off-screen at full opacity with a themed native background. During this preparation,
`WindowFirstPresentationHelper` cloaks it through DWM, keeping composition active without exposing the window. It remains
cloaked through the primary-monitor move, DPI resize, recentering, and final Loaded/Render passes. Only then is it revealed
and activated. Cancellation hides the window before releasing the cloak, so a later show cannot inherit an invisible
surface. Trace event `window-first-presentation-cloak` records the native result.
Modal windows use the same off-screen first render through `DialogWindowHelper`. It fits their normal bounds to the
owner's monitor before reveal. Resizable dialogs retain native maximization across the monitor's usable work area.
Before activation, native placement is checked against a connected monitor's
work area. Windows whose title bar is inaccessible are moved back on-screen;
usable positions, including windows spanning monitors, are preserved. Trace
events `window-placement-check` and `window-activation-result` record native
geometry, DPI, foreground HWND, and minimized state. Recovery emits
`window-placement-recovered`; native positioning failures produce warnings.

Normal runtime shutdown closes admission paths first, drains owned runtime work,
then disposes dialogs and the asynchronous logger before stopping the application
dispatcher. `App.OnExit` retains an idempotent logger/resource fallback for early
startup failures and OS-driven termination.

The runtime closes view-model shell command admission before awaiting shutdown work. Taskbar media controls are
disabled through a queued UI notification; Jump List actions recheck admission after dispatcher handoff, and Device
Picker entry points reject shutdown work. This gate does not cancel the settings token needed for pending saves.

`AudioPilot/Program.cs` handles `--shell-action` Jump List launches before WPF loads: if an existing instance already
owns the single-instance mutex (and no update-lifecycle environment handshake is active), it forwards the payload over
the activation pipe without initializing WPF or file logging. Any unsuccessful handoff falls through to normal startup.

Shutdown step deadlines bound the host's wait, not the lifetime of an unfinished
owner. Audio disposal and view-model cleanup keep their shared completion tasks
pending after a diagnostic grace period expires, retaining dependencies until
tracked work stops. A faulted or timed-out owner does not authorize disposing its
dependencies. Synchronous audio and runtime-bundle disposal use a bounded wait;
the underlying cleanup continues if that wait expires. Resume recovery exposes
separate completion for shutdown waiters and for the actual recovery worker.
Logger disposal runs final writes on a worker and applies one deadline to the
whole drain, retaining its primitives until accepted producers and writes finish.

Windows session ending uses a separate two-second preparation budget inside `OnSessionEnding` (because WPF schedules
`CriticalShutdown` immediately after `OnSessionEnding` returns with `Cancel == false`), with an idempotent
`WM_ENDSESSION` fallback via `Platform/SessionEndingNotifications.cs`. Preparation sets shared `SessionEndingState`
(suppressing fallback native message boxes in both `AudioPilot` and `AudioPilot.Updater`), marks open windows and
`RoutineEditorWindow` closable without prompts, opens the shutdown admission barrier, and runs pending autosave,
window-placement and Quick Panel layout flushes, audio-test stop, microphone-hold restoration, stateful routine
restoration, and dialog disposal in parallel. A short dispatcher frame permits UI continuations to finish within the
budget. Log flushing on this path is non-blocking in `OnExit` for both the main app and updater.

### App Dialogs

User-facing modal prompts go through the application-owned `IAppDialogService`.
Callers build app-native requests and await the result; production code outside
`NativeAppDialogFallback.cs` must not reference WPF message-box APIs.

- The service serializes dialogs on the UI dispatcher. Confirmations remain FIFO.
- Identical acknowledgements with the same owner, actions and presentation share a repeat count.
  Distinct notices queue separately. If a window declines an update while closing, the service presents
  the remaining callers again. A rejected update cannot acknowledge an unseen notice.
- Caller cancellation removes an unobserved queued request. An active dialog
  closes only when its final coalesced caller cancels. Presentation rechecks the
  request on the UI dispatcher, including cancellation and repeats received
  while waiting for that dispatcher.
- Dynamic acknowledgement updates and cancellation-driven closes use one tracked
  presenter-operation pump. Keep presenter calls outside the dialog state lock
  and drain that pump during shutdown. Revalidate the presentation identity inside
  the dispatched callback so stale operations cannot affect a later dialog.
- An explicit visible owner takes precedence, followed by the active AudioPilot
  window and the visible main window. A dialog is standalone and appears in the
  taskbar when no safe owner exists.
- Dialog text is selectable. Error and diagnostic requests can expose a Copy
  action that copies only the displayed message. Long messages scroll within the
  available space while the action buttons remain visible. Dismissing a custom
  confirmation without a cancel action returns Cancelled, never its first action.
- `IAppDialogSoundPlayer` maps dialog kinds to Windows system sounds. The
  presenter signals it only after the custom window first renders, so active
  acknowledgement updates do not replay a sound and failed custom presentation
  cannot double-sound before native fallback. The tray service reads the same
  live `IAppDialogService.SoundsEnabled` preference when sending a notification
  and passes it to H.NotifyIcon's `sound` option. `App.PlayAppSounds`
  is the persisted key for both dialog and tray notification sounds. Tests
  must inject or retain the noninteractive presenter rather than invoking the
  Windows sound backend.
- Logs contain kind, result, ownership mode, timing, repetition count, and
  fallback reason only. Never add message text or user-selected paths to dialog
  logs.
- Native Windows presentation is an emergency boundary for early startup,
  dispatcher shutdown, and custom XAML or theme failures. It uses a safe active
  owner when one is available and otherwise remains standalone. It is not a
  normal UI path.
- Tests install a process-wide noninteractive presenter in the assembly module
  initializer. New tests should inject `RecordingAppDialogService` when they need
  to assert requests or results.

- `AboutWindow` (`Settings > Maintenance > About AudioPilot…`) displays `AppBuildInformation`, license, and project
  links; `F1` across all windows opens context-sensitive online Help (`AppHelpTopic`), with packaged `README.txt` as
  a launch fallback.
- Managed portable builds use a launcher-scoped AUMID (`Haanuwaa.AudioPilot.Portable.<hash>`).
  Flat and source builds use `Haanuwaa.AudioPilot.Local.<hash>` even when no MSI is installed.
  Both keep their own Jump Lists without writing HKCU AppUserModelId registry keys or Start Menu shortcuts.
  Only the hidden tray message window uses `AudioPilot` as its sender. Windows can group portable notification
  preferences under that name. Each copy keeps its own tray icon, click callbacks and Jump List.
  The MSI owns the `DisplayName` value for `Haanuwaa.AudioPilot` through the Windows Installer Registry table,
  including when shortcuts are disabled. The app never writes sender registration at runtime.
  Leave other values, subkeys and Windows-managed notification preferences intact.

Keep dialog workflows asynchronous end to end. Do not add synchronous wrappers,
dispatcher waits, `.Result`, or `.GetAwaiter().GetResult()`.

## Audio Implementation Split

The audio stack is intentionally split:

- default output and input switching uses an in-project `IPolicyConfig` COM bridge,
- enumeration, device notifications, and audio sessions use NAudio,
- process naming, enrichment, filtering, and cache behavior live in app services and helpers.

This keeps switching reliability under direct control while still using library support for discovery and session
objects.

Mixer rows group sessions by process ID. Volume and mute writes enumerate all current sessions for that process in the
mixer's playback/capture direction; a row's representative endpoint and session ID must not restrict writes. Snapshots
ignore expired sessions, prefer active metadata over idle metadata, and retain every endpoint containing a represented
process in selective scans. Displayed volume and mute combine active sessions when present, otherwise idle sessions:
volume is their maximum and mute requires all of those sessions to be muted. Idle sessions on previous endpoints must
not override active state. Session counts still include all live sessions. Single-session callbacks must not overwrite
grouped state: those rows use the coalesced snapshot refresh. Queued writes capture the requested value before entering
the COM queue. At Trace level, `mixer-process-volume-write` and `mixer-process-mute-write` report the target
endpoint/session, state, requested value, and readback; `mixer-process-*-applied` records the number of sessions
updated. A cache-update message alone does not identify which stream received a write.

Dragging an output or input volume slider uses bounded trailing writes. Later movements update the pending
value without restarting its deadline. A trailing callback releases its timer slot before writing audio
and only consumes work it still owns, so a superseded callback cannot steal a newer request.
Endpoint monitors are registered before notifications are
subscribed, and existing and newly created sessions use the same registration path. Failed or interrupted attachment
releases the partial monitor and its sessions. System Sounds classification uses Windows' native session flag; shared
row names never take precedence over a nonzero process ID.

Endpoint tests and live microphone monitoring honor WASAPI silent-packet flags; packet bytes are ignored when the driver
marks them silent.
Canceling a monitor configuration preserves the running test state. Hiding the window or leaving the device tab stops
the test and cancels pending monitor changes.

NAudio endpoint tests request optional low latency with `WithLowLatency()`. The boolean parameter means `required`,
not enabled; requiring it can fail when recording starts, after the builder has returned.
Let NAudio fall back to standard shared mode and inspect `LowLatencyUnavailableReason` in stream-start diagnostics. Keep
player ownership outside `Init` so failed format negotiation follows the normal cleanup path.
Default-output monitoring uses Windows stream routing, which cannot be combined with low-latency mode. Keep capture
callbacks span-based and consume packet data before returning.

`DeviceReferenceGenerationCoordinator` schedules exports through the view model's tracked background-work queue.
It reads a fresh output/input inventory on the Core Audio executor instead of using the dropdown collections. Discovery
runs outside the settings-write gate; before committing, the worker acquires that gate and rechecks request generation,
shutdown, and the latest export mode. Turning generation off invalidates pending requests without scheduling another
read. Running reads remain tracked until they finish, and cancellation prevents a subsequent write.

`DeviceReferenceFileWriter` owns deterministic `DEVICES.txt` output, including optional stable IDs and hashing both
identifier types in hashed mode. It compares the destination's actual contents using a bounded streaming buffer, so
unchanged exports are preserved across restarts and external modifications are repaired on the next generation.
Writes are atomic. On entry to hashed mode, the coordinator first retires recognized plaintext exports under the
settings gate, including an owned portable fallback. If inventory discovery fails, an older plaintext export must
not become the fallback. Off and reset leave unrelated files and redirected paths alone.

### Ownership and failure handling

| Operation | Owner and lifetime | Failure behavior |
| --- | --- | --- |
| Microphone recovery | Startup reads the local marker before enabling live holds. The Core Audio worker checks capture direction and active state. | Retry a pending mute once at startup and record progress per device. Push-to-talk keeps a muted recovery target during a press. Never replay an unmute. Alert the user when manual review is needed. |
| Temporary microphone changes | Each hold tracks the endpoint, notification context and external mute revision. Explicit mute and deafen choices supersede temporary restoration. | Record ownership changes in the callback before queuing refresh work. Volume movement alone keeps the lease. |
| Endpoint volume notification | The session monitor owns the subscription. Each bridge holds one pending notification and coalesces refreshes on the thread pool. | Stop delivery on detach. A handler already in progress still needs the coordinator's current endpoint check. |
| MIDI discovery | Detect, Learn and CLI discovery share a single in-flight scan per process. UI requests use a generation check. | A three-second deadline releases each caller. Windows can still own the native call. Repeated requests join it, and backend reactivation waits for the old worker to exit. |
| Output policy | A headless operation caches its configured audio service for one command. After saving, it transitions from the original cycle to the new one so removed balances can be centered. | A failed live write leaves persisted settings intact. Check the device before replaying an operation. |
| Restoring routines | An action that changes a value takes ownership. An equal-value no-op leaves restoration with the earlier writer, even across two routines. | An external change can invalidate restoration. Test both overlap and user intervention when changing this policy. |

For regression tests, use synthetic endpoint IDs and assert the ordered writes, including the absence of an unmute.
Distinguish failed discovery from an empty device list. The native WinMM and WinRT broker probes run as integration
tests. A passing unit suite alone does not establish that the host can enumerate devices.

## Switch Architecture Seams

- `AppSwitchCommandCoordinator`: end-to-end output and input switch orchestration, including operation ids, reconnect
  fallback, deferred auto-switch logic, and overlay decisions.
- `AppSwitchRequestCoordinator`: request gating only, including debounce, in-progress suppression, and coalesced retry
  admission.
- `AppSwitchIntentTracker`: shared input/output request versions, cancellation tokens, and reconnect state. Admission
  and token replacement are atomic; cancellation callbacks run outside its lock. It has no audio-device or UI
  dependencies.
- `BluetoothReconnectCoordinator`: reconnect eligibility, cooldown, timeout-circuit behavior, and reconnect attempt
  summaries.
- `AudioDeviceService`: enumeration, active and default device lookup, direct switch execution, and stable audio-facing
  helpers.
- Both switch directions preserve request options and intent cancellation through retries and delayed Bluetooth
  switching. Reconnect progress uses the matching input/output tracker; successful deferred input switches also show
  completion feedback.
- `DeviceRoleSwitchEngine` applies and verifies configured roles for both directions. Rollback attempts every original
  role even if an earlier role cannot be restored.
- Input switches look up the selected endpoint directly. Input volume restoration targets that endpoint and does
  not depend on playback availability or playback retry state; stale or shutdown work skips restoration.
- Endpoint lookups used by switching and mixer mutations validate the requested playback/capture direction.

When adding switch behavior, extend the narrowest seam that owns the decision already. Do not widen the command
coordinator unless the decision genuinely belongs at workflow level.

## Important Components

- `Platform/ComThreadingHelper.cs`: dedicated MTA worker for Core Audio calls, queue backpressure, and worker restart
  handling.
- `Platform/AudioPolicyConfig.cs`: default endpoint policy COM bridge.
- `Platform/DeviceCacheHelper.cs`: immutable cache snapshots, on-demand device materialization, and topology
  fingerprint short-circuits.
- `Services/Audio/AudioDeviceService.cs`: switch execution, retries, and device event handling.
- `Services/Audio/AudioSessionService.cs`: detached session snapshots and recent-snapshot fast paths.
- `Coordinators/AppSwitchCommandCoordinator.cs`: orchestration for switch flows and reconnect preflight.
- `ViewModels/AppViewModel*.cs`: lifecycle, command orchestration, and cancellation-aware app behavior.

## Hotplug, Refresh, And Resume Behavior

### Hotplug And Refresh Coalescing

- Device notifications arrive in bursts for one physical change.
- `AppRuntimeHost` immediately reconciles audio tests and microphone holds. `AppHotplugRefreshCoordinator`
  delays device-list refreshes until the burst settles. Superseded work checks cancellation on the dispatcher
  and between refresh, overlay and routine phases. Shutdown waits for all admitted refreshes, including
  superseded device reads, before releasing the view model and audio services.
- Hotplug diagnostics measure `delayElapsedMs` from the last request to dispatcher execution, including queue time.
- `MixerSessionProjectionQueue` keeps the latest volume and mute per mixer, endpoint and session instance.
  It applies one batch at a time, yielding to UI input between batches. Cleanup discards pending updates.
- `AppViewModel` runs one device refresh at a time. Overlapping hotplug requests wait for the queued
  refresh to finish before the overlay and routines inspect device availability. Superseding a request
  cancels its wait and leaves the shared refresh running.
- Hotplug refresh updates device lists even when hidden, but mixer refresh is deferred unless the window is visible.
- Hiding the main window releases its monitoring demand immediately. The active mixer can reuse up to
  32 settled rows during the 45-second hidden-tab grace period. The controls stay hidden and disabled
  until a current snapshot arrives on restore. Switching tabs or opening Quick Mixer discards those
  rows. Pending edits still flush before a full trim.

Preserve these guarantees. Do not reintroduce one-refresh-per-notification behavior.

### Suspend And Resume

- `AppRuntimeHost` subscribes to power-mode and session changes.
- Resume events are forwarded into app-view-model recovery.
- `AudioDeviceService` performs controlled post-resume recovery to reduce stale endpoint and session state.
- `AppRuntimeStartupResumeCoordinator` uses a monotonic cooldown for duplicate notifications. A new sleep/wake cycle
  bypasses that cooldown and requests one trailing recovery if an earlier cycle is still running.
- Queued recovery does not start while suspended or after disposal. Audio cache invalidation coalesces callers already
  waiting for the same recovery, without suppressing a subsequent cycle.
- Audio, hotkey registration, and device refresh failures are isolated; remaining phases still run. Failure logs include
  the phase and operation id. Shutdown cancellation stops the pipeline.
- Suspend stops temporary output/input tests. Persistent Windows Listen settings remain owned by Windows; resume does
  not toggle them.

If you change user-visible behavior here, update [USER_GUIDE.md](USER_GUIDE.md) troubleshooting guidance in the same PR.

### Windows Listen Verification

- Listen mutations use the same input endpoint for read, write, and verification, under a mutation lock.
- If an enable write reports failure, AudioPilot attempts to turn monitoring back off only when it was
  previously off and both the live state and requested target can be confirmed. It never enables monitoring
  to compensate for a failed disable.
- A confirmed mismatch in either enabled state or output target fails verification even when the other property cannot
  be read. Unreadable properties without a known mismatch produce an applied-but-unverified result.
- An unresolved explicit monitor output is a read failure. The overlay reports **Output unavailable**; only a
  successfully read empty target uses **Default output**.

## Bluetooth Reconnect Preflight

- Reconnect preflight is a best-effort recovery path for likely Bluetooth endpoints that are configured but currently
  disconnected.
- Core implementation lives in `Services/Bluetooth/BluetoothReconnectService.cs`,
  `Services/Bluetooth/BluetoothReconnectCoordinator.cs`, `Coordinators/AppSwitchCommandCoordinator.cs`, and
  `AudioPilot.CliHost/LocalHeadlessCommandRunner.cs`.
- Reconnect is bounded. Each attempt gets a `1200 ms` timeout budget, uses a `5000 ms` cooldown, and opens a timeout
  circuit for `180000 ms` after `2` consecutive timeout-class failures.
- The reconnect flow reserves `250 ms` for the pairing and discovery side before KS fallback work spends the remaining
  linked budget. Do not let fallback paths run past the remaining per-attempt deadline.
- An accepted KS reconnect request is not proof of a connected device. Cached and full-scan KS paths return after
  requesting the related audio profiles; the switch coordinator observes endpoint readiness asynchronously for up to
  `12000 ms`, followed by a `2000 ms` grace period. Late arrivals can complete through the deferred switch flow.
- KS selection uses one endpoint inventory for cached and full-scan requests, revalidating cached names and skipping
  disabled endpoints. Before requesting the selected profile, it resolves the identities and topology IDs of
  disconnected Bluetooth companions with the same nonempty physical ContainerID. Reconnect requests can temporarily
  invalidate endpoint metadata, so companion requests use those resolved IDs while rechecking active/disabled state.
  Companion names are not used for identity, and shared topology IDs are requested once per attempt. A failed shared
  topology request still allows each endpoint's direct fallback. Missing properties and stale or failed companions do
  not discard an accepted request for the device. Primary identity failures are logged at Info with the failing stage,
  available HRESULT, and property variant details.
- KS reconnect does not block the Core Audio worker waiting for visibility or repeat an accepted request just because
  the endpoint is still disconnected. The cached-endpoint probe tuning values still control association-endpoint
  observation after pairing.
- Headless output/input switching and routine targets share an endpoint-readiness wait: accepted requests use the
  configured success stabilization window (12 seconds by default); other attempted requests use the short post-attempt
  recheck budget. The CLI wait coalesces notification bursts into one pending recheck, periodically rechecks
  availability, honors runner disposal, and logs `bluetooth-reconnect-cli-readiness`.
- Timeout or failure falls back to normal precondition handling.
- Eligibility is intentionally conservative. Do not broaden heuristics without tests for false-positive devices.
- Remembered association endpoints are scoped to the audio endpoint ID when available, preventing same-named devices
  from sharing reconnect history. Cached and full-scan KS paths honor cancellation before issuing reconnect requests.

## Routines

Routines are persisted audio workflows that reuse the same core switch pipeline as manual switching.

- Trigger entry points live in `ViewModels/AppViewModel.Routines.cs`, `ViewModels/AppViewModel.RoutineAppStart.cs`,
  and `ViewModels/AppViewModel.RoutineStateful.cs`.
- `AudioRoutine.Triggers` stores up to 16 automatic triggers with OR semantics. Options include application
  launch, focus, exit, playback and recording, Steam Big Picture, device changes, device activity, power source,
  startup, schedule, network, Windows lock (`SessionLock`),
  unlock (`SessionUnlock`), and resume (`SystemResume`). `RoutineSystemEventCoordinator` cancels pending `SessionLock`
  work when a quick unlock arrives and coalesces wake/unlock transitions.
- **Audio device change** edits two trigger kinds. `DeviceChange` without a filter follows the hotplug refresh.
  A scope or transition filter compares complete active endpoint ID sets per direction. `DeviceAvailability`
  tracks a saved endpoint and supports default role changes. `DeviceActivity` tracks streams independently.
- Optional manual hotkeys, tray entries, and CLI runs are independent of automatic triggers. `RoutineHotkeyGroups`
  validates explicit shared bindings; `RoutineHotkeyCycleService` runs eligible members in saved order.
- `RoutineConditionEvaluator` checks time/day, device availability/current-default, application running/not-running,
  and network connected/not-connected requirements before actions. Discovery failures remain unknown and cannot
  satisfy negative requirements. Conditions do not continuously activate or deactivate routines.
- Readiness requests reuse process snapshots by capture mode within that request, including failed reads. There is
  no persistent process cache. Output/Input availability reads run independently outside the coordinator lock;
  configuration and observation generations prevent stale discovery from publishing transitions.
- `RoutineApplicationExitCoordinator` seeds a baseline without firing and claims each last-instance exit once.
  Starts, configuration changes, pause, and shutdown invalidate obsolete pending work. Exit actions wait for ordinary
  launch-session deactivation/restoration, share the existing process monitor, and acquire no restoration lifetime.
- `RoutineExecutionService` owns action execution for both hosts. System-default and application routing are separate
  scopes; communications targets, volume targets, and mute actions have their own ownership and restoration rules.
- `RoutineLifetimeService` tracks stateful trigger claims so actions are not repeatedly applied to an already-active
  routine. Restoration waits for the last active claim and respects superseding changes. Manual runs apply once and
  do not acquire an automatic restoration lifetime.
- Application routines may keep a process-scoped lease for per-app routing.
- Application launch, focus, playback, recording and Steam Big Picture can open stateful restore sessions.
- Launch, exit and focus triggers use process and foreground-window events with process metadata lookup.
  [RoutineRuntimeCoordinator.Activity.cs](../AudioPilot/Services/Routines/RoutineRuntimeCoordinator.Activity.cs)
  tracks playback and capture using Windows audio sessions. See
  [RoutineAudioActivityTests](../AudioPilot.Tests/Services/Routines/RoutineAudioActivityTests.cs) and the
  [audio activity guide](AUDIO_ACTIVITY.md) for matching, timing and restoration behavior.
- The [speech detector guide](SPEECH_MODEL.md) covers the embedded model, streaming state,
  reference checks and inference benchmark.

`Helpers/RoutineScheduleCalculator.cs` owns time-zone, weekday, and daylight-saving calculations shared by the
scheduler, reminders, editor, conflict detection, and CLI previews.
`ScheduleTriggerCoordinator` owns timer lifetime, execution windows, and occurrence/reminder deduplication. New schedule
consumers should use the calculator without depending on the timer coordinator. The GUI next-trigger preview reuses
the visible routine-status timer and performs no discovery. Only a missing time zone defaults to local time.
An explicit invalid time zone fails validation.

When changing routine behavior, keep [README.md](../README.md), [USER_GUIDE.md](USER_GUIDE.md), and [CLI.md](CLI.md)
aligned because the same routine can be invoked from tray, hotkey, automation, or background triggers.

## CLI Architecture

The CLI project and output names differ intentionally:

- project: `AudioPilot.CliHost`
- shipped executable: `AudioPilot.Cli.exe`

Key files:

- `AudioPilot.Core/Cli/CliCommand.cs`: parser model.
- `AudioPilot.Core/Cli/CliCommandExecutor.cs`: execution layer.
- `AudioPilot.CliHost/Program.cs`: headless process host entry point.
- `AudioPilot/ViewModels/AppViewModel.Cli.cs` and `AudioPilot/Services/Cli/AppCliRuntimeService*.cs`: in-app bridges
  and GUI-backed CLI execution grouped by command family.

Behavior rules:

- `AudioPilot.Cli.exe` attempts single-instance forwarding first.
- If a UI instance is available, commands are forwarded to that process.
- If no UI instance is running, only automation-safe commands execute headlessly.
- Routine list, get, check, next, run, enable, disable, create, update, delete, import, and export support forwarded and
  headless paths.
- Routine queries obtain detached snapshots through `ICliCommandRuntime.GetRoutinesSnapshot`. The shared executor
  handles selection and formatting; the UI adapter only marshals the snapshot read, and the headless adapter only loads
  settings.
- UI-only commands such as `show`, `hide`, and `startup open` fail with exit code `3` if no UI host is running.
- `routine pause [minutes]` and `routine resume` control the GUI's existing session-only automation pause; they require
  a running UI host and leave manual execution and active-routine restoration available.
- Forwarded global mute commands await the ViewModel's completed write outcome. Keep dispatcher waits asynchronous,
  suppress stale feedback after supersession or shutdown, and retain the single history entry produced by the write.
- Diagnostic status uses `CliDiagnosticsSnapshot` and typed Bluetooth/runtime-tuning components. Keep raw paths in the
  internal snapshot until the formatter applies the caller's path-display and redaction options.
- Forwarding failures return exit code `4`.
- Forwarded requests are limited to 64 KiB and responses to 4 MiB. Request writes and response reads share a bounded
  deadline; explicit device-wait timeouts extend the command budget. The host cancels queued or running requests on
  expiry or client disconnect. Cancellation cannot undo an already-submitted native operation, so an unknown outcome
  must not fall back to headless execution or an automatic retry. See [CLI execution rules](CLI.md#execution-model).

Use [CLI.md](CLI.md) for the full command and JSON contract.

`CliVolumeOperation` owns shared selection, range checks, relative adjustment, zero-delta semantics, and
result formatting. Each host retains endpoint acquisition and lifetime; only the GUI projects successful
writes into mixer state. Relative adjustments resolve a specific endpoint before reading and writing.
`SettingsPersistenceTransaction` decides whether startup registration participates in a save. The existing
startup transaction rolls registration back if persistence fails; GUI admission, cancellation, and UI
publication remain in the view model.

## Interop Conventions

- Prefer `LibraryImport` over `DllImport`.
- Use explicit string marshalling when interop strings must be deterministic.
- Use generated COM interop where adopted and avoid mixing runtime COM release helpers into that path.
- Keep `<AllowUnsafeBlocks>true</AllowUnsafeBlocks>` enabled because the source-generated interop path requires it.
- Match native structure size and alignment on every shipped architecture, including complete unions even when only one
  member is read. `PROPVARIANT` is 16 bytes on x86 and 24 bytes on x64/ARM64.
- Check architecture-specific exports and pointer-sized message arguments. Windows exposes
  `GetWindowLongW`/`SetWindowLongW` on x86; the `Ptr` exports are used on 64-bit Windows. Do not pack 64 bits of data
  into an x86
  `IntPtr`.
- Run the focused x86 interop tests when changing native declarations or window-message transport. CI runs these in a
  self-contained x86 process alongside the main x64 unit suite. A separate `windows-11-arm` job runs the unit suite
  natively on ARM64. The release unit gate also runs on both architectures. Architecture jobs assert the test process
  architecture so emulation cannot silently substitute.
- Layout tests cover pointer-bearing input, window-message, process, and Wi-Fi structures. ARM64 cross-publishing alone
  does not validate native calls; hardware audio, Bluetooth, and display behavior still need device testing.

Practical rule: change interop declarations first, preserve call flow, then validate with a strict build and broader
tests.

## Logging And Privacy

- Default logs should avoid raw user-configured identifiers when practical.
- Reuse `AudioPilot.Core/Logging/LogPrivacy.cs` for routine names, ids, device labels, session labels, and similar
  diagnostics.
- `Logger` already strips absolute paths from exception details. Do not add raw paths back into normal diagnostics
  without a strong reason.
- Pass the exception to the logger when a failure needs diagnosis, so its stack, HRESULT, and inner failures remain
  available. Exception records are bounded to eight exceptions and 4,096 characters, plus a truncation marker.
  Keep exception messages masked in lifecycle and internal logger fallbacks even when raw file logging is enabled.
  These paths can write to trace listeners or standard error.
- Create one redacted history snapshot per operation per Diagnostics refresh. Reuse it for the row, details and
  copied history. Keep any original routine ID used for local navigation out of shared text.
- The file logger allows 8,192 queued entries plus a reserved fatal entry. Messages over 1,024 UTF-16 code units
  share a separate budget of 8,388,608 queued code units. Exhausting that budget increments the drop counters
  and leaves the remaining slots available for short messages. Bodies over 65,536 code units are replaced with
  a size notice so the logger never splits a quoted raw field.
- Diagnostics subscribes only while **Activity > Live log** is visible. The writer hands entries to
  `LiveLogSession` outside the file lock. This view always sanitizes source and message, omits exception
  details and replaces messages over 4,096 characters with a redacted label. Keep UI access on the dispatcher.
  Each viewer uses a generation captured before message construction to exclude entries started before
  opening or clearing the view. The 250 ms refresh reads at most 1,000 rows and 262,144 source and message
  characters. Track the last examined sequence even if no rows match. Pause and minimize defer rendering
  while policy changes still invalidate buffered rows and copy access. No file tail or extra sink runs when closed.
- CLI output is separate from background logs. Richer CLI output is acceptable only when that distinction is intentional
  and documented.
- The CLI disables console logging and drains an initialized logger before exit. Keep command output and JSON error
  envelopes separate from background diagnostics, including when file logging fails.
- The UI and CLI can write the same log. A path-specific named mutex covers append, rotation, and deletion before
  opening the file; acquisition is bounded to one second and recovers abandoned ownership.
  Keep this cross-process protection when changing logging: separate append streams can otherwise overwrite records at
  the same file offset.
- Explicit export redaction must not depend on the current `LogPrivacy` setting. Support-bundle metadata, including
  user-chosen filenames, must follow the selected export privacy mode too.
- Diagnostic bundles tolerate unavailable source logs and record the exception type and HRESULT in their manifest.
  They also collect redacted updater logs (`updater/`, `updater/installations/<hash>/`, `updater-pilot/`, and managed
  portable sibling `app/` directories) when present. Archive write failures must propagate to the atomic writer; they
  must not be reported as missing source logs or replace an existing export.
- For multi-step flows, prefer a shared correlation token such as `opId` across started, skipped, completed, and failed
  events.
- Keep at least one focused real log-file assertion when adding a new logging pattern.
- Prefer stable event-style messages with short key/value context like `reason=`, `result=`, and `count=` over
  prose-only strings.
- Use `Trace` for frequent internal churn, `Debug` for support-useful state transitions, and `Info` when the event helps
  explain a user-visible outcome.
- Avoid silent `catch (Exception)` unless the path is intentionally best-effort and the missing log would not matter
  during support diagnosis.
- Handle failures at the boundary that owns the outcome. Expected shutdown cancellation and disappearing-device probes
  should stay quiet; a failed network read must preserve the previous state instead of impersonating a disconnect.
- Error reporting can fail too. Background callbacks and UI error dialogs must not leave a task unobserved, a command
  disabled, or startup shutdown unfinished when their failure handlers throw.
- Process-monitor cleanup clears the event source before stopping and disposing it. Cleanup failures are logged by stage
  and must not prevent promotion to the polling fallback.

CLI execution and hotkey dispatch establish an `OperationTrace`. Logs produced within that asynchronous
operation carry `traceId`; existing `opId` fields remain available for history and local diagnostics.
CoreAudio queue items and overlay dispatch explicitly carry the ID across their worker boundary.
At Debug level, `operation-stage-start` and `operation-stage-end` report stage, elapsed milliseconds,
and outcome for commands, reconnects, switching, role assignment, post-switch work, and overlays.
A hotkey's `dispatched` outcome means its callback ran; check subsequent switching/restoration stages
for completion. Likewise, `completed` post-switch work means the work drained, not that every session
accepted its volume. Existing detailed failures remain authoritative. `incomplete` means the stage left
without a reported outcome, including an exception or early return; it never means success.

Do not log command payloads, device names, or settings values in trace metadata. When adding a custom
queue, capture `OperationTrace.CurrentId` at enqueue and attach it during execution, including null for
uncorrelated work. Do not retain the entire execution context on a long-lived worker.

## Snapshot And Cache Fast Paths

- `DeviceCacheHelper` computes topology fingerprints and skips cache rewrites when nothing changed.
- `AudioSessionService` exposes detached playback/recording snapshots with a bounded recent-snapshot fast path.
  Native session controls stay inside the collectors that acquire and release them; retired session-list APIs are not
  an alternate cache surface.
- Mixer refresh uses separate cache windows for interactive and background contexts.
- Snapshot freshness checks reject negative ages after a system-clock correction. The same rule prevents stale PID
  volume matching and reuse of remembered Bluetooth endpoints; reconnect timing recorded in the future is reset.
- Snapshot scans release unvisited playback and capture endpoints after cancellation or failure. Device materialization
  reads the native collection count once.
- Playback fingerprints reuse the materialized endpoint list, avoiding a second set of native device wrappers.
  Selective scans reuse their detached scan-state set rather than copying it again.
- Session-monitor start/stop transitions are serialized, and each direction reads its current consumer state before
  changing subscriptions.
- Mixer cleanup prevents queued volume/mute mutations and their completion callbacks from applying after disposal.
  Shared endpoint rows retain one active write owner across the two mixers.
- Duplicate endpoint notifications retain existing immutable snapshot arrays when row state is unchanged; changed rows
  still publish a new array.
- Mixer session and process mappings update only changed entries. Fuzzy volume matching starts with the smallest
  word-index bucket while preserving the original candidate order for ambiguous matches.
- Session-name disambiguation allocates index lists only for repeated names. Routine exports reuse the routine copies
  already owned by their cloned settings snapshot.

Use these paths before adding new polling, delay, or debounce layers.

## Tunable Controls

High-impact constants live in `Constants/AppConstants.cs`.

Examples:

- switch debounce and retry timing,
- cleanup timing budgets,
- mixer refresh debounce,
- hotkey debounce and diagnostics windows,
- hotplug refresh debounce,
- session snapshot fast-path windows,
- Bluetooth reconnect limits and timing bounds.

Reuse a shared constant when it represents the same policy or identity. Equal numeric values alone are not a reason
to couple unrelated features. Keep a component's layout tolerances, native protocol values, and one-owner algorithm
details local; promote them only when multiple components must stay in sync.

## Known Limits And Constraints

- Audio-session process metadata: `1024` max entries with a `15` second TTL. The platform helper's file-description
  cache is separately bounded at `2048` entries with the same TTL; other identity caches can retain entries longer.
- Hotkey debounce trackers: `1024` max entries with `HotkeyDebounceTicks` set to `50 * 10000` ticks and retention kept
  for `8x` that window.
- Volume cache: `2048` max entries with a `15` minute TTL and `75 ms` write throttling.
- Media overlay single-candidate trace retention: `128` entries retained for `300` seconds, with `1000 ms` trace
  throttling.
- Packaged app inventory: `2048` max cached entries.
- Window-to-process map cache TTL: `5` seconds; detached mixer snapshot fast-path windows remain intentionally short
  (`100` to `300 ms`) to avoid stale mixer decisions.
- Saved settings and settings/routine transfer max size: `4 MiB` of UTF-8 JSON, including decompressed ZIP settings entries.
  Exports exceeding the limit fail before replacing an existing destination.
- Settings backup retention: `5` backup files.
- Logs: approximately `5 MiB` per active file, `5` backups, rotation after `3` UTC calendar days based on persisted
  creation time, and `21` days of backup retention. Age checks run at startup and on the first write of each UTC day;
  size rotation also prunes expired backups. Settings backups are excluded from log cleanup.
- Settings cross-process lock timeout: `5000 ms`.
- Hotplug refresh debounce: `350 ms`.
- Shutdown step timeout: `5000 ms`.

When updating behavior around any of these limits, prefer adjusting `AppConstants` and documenting the reason rather
than hard-coding new local exceptions.

## Now Playing

`NowPlayingWindow` shows the current player and sends commands through `NowPlayingSource`.
Keep these three choices independent.

- `Hotkeys.Media.PreferredPlayer` holds the saved preference. `BrowserMedia.Resolve` applies a
  session pin first. Use `BrowserHub.CapturePin()` and its revision when acting on a displayed choice.
  A failed read disables transport controls but leaves the pin available to clear.
- `MediaPlayerOption.NameFor` formats labels for Settings, Quick Mixer and Now playing. Resolve browser
  installation names on a worker. The UI reads the cached names only. Never route by a display label.
  Windows app IDs compare without case, while tab tokens require an exact match.
- **Keep open** applies to the current window only. It neither changes the player nor saves a layout.
  WPF can raise `Deactivated` during close. Set the closing guard before raising `Closing`, reset it
  on cancellation and check it again in deferred dismissal callbacks.

Exercise these paths in `NowPlayingTests` and `QuickMixerTests`. The deactivation tests raise the
event during close so they can run without taking focus on the test desktop.

## Media Overlay Behavior

Key implementation points:

- `AudioPilot.Core/Services/UI/MediaOverlayCommandService.cs`
- `AudioPilot.Core/Services/UI/MediaOverlay/MediaOverlayEngine.cs`
- `AudioPilot.Core/Services/UI/MediaOverlay/MediaOverlayEngine.SnapshotProvider.cs`
- `AudioPilot.Core/Services/UI/MediaOverlay/MediaOverlayEngine.CandidateResolver.cs`
- `AudioPilot.Core/Services/UI/MediaOverlay/MediaOverlayTrackNavigationRecoveryCoordinator.cs`
- `AudioPilot.Core/Services/UI/MediaOverlay/MediaOverlayStateStore.cs`

Behavior notes:

- media overlays are inferred from before and after Windows media session snapshots,
- source selection prefers a currently playing session with usable metadata,
- sticky-source reuse is valid only while that source still resolves to an active session,
- all retry phases are deadline-aware and share a `9000 ms` maximum capture budget,
- extended track-load recovery does not start if its initial delay no longer fits inside the remaining deadline budget,
- session-drop recovery logs whether extended track-load recovery was actually attempted and whether the phase ended
  because the deadline budget was exhausted,
- same-app multi-session behavior remains a distinct edge case and should be tested before heuristic changes.

Submitted media commands that time out have an unknown result. They must not be retried through another session or
synthetic media input, which could toggle playback twice or skip two tracks.
The overlay reports an unknown result, and history records `media-command-unconfirmed`. Discovery failures and explicit
command rejection can still use fallback.
Queued global hotkey callbacks become inactive when their registration is removed or replaced, including hook snapshots
captured before the change.

Media artwork comes from the Windows session's thumbnail reference. The overlay renders text first and reserves artwork
space only when that reference exists. It rejects late artwork from superseded tracks and cancels provider work off the
UI thread when the overlay changes or closes.

## Testing Strategy

Default loop:

```powershell
pwsh ./scripts/run-tests.ps1 -Category unit
```

For ordinary edits, `pwsh ./scripts/validate-all.ps1 -Quick` builds once and runs explicitly pure fixtures with scoped
formatting and inexpensive repository checks. After restoring and building,
`pwsh ./scripts/run-tests.ps1 -Category pure -NoBuild -NoRestore` can run while AudioPilot remains open.
Pure fixtures carry `Execution=Pure` and must not acquire
native hotkeys, alter audio, or use the running application's IPC. Add pure fixtures deliberately after reviewing their
complete dependency path. Complete unit/native validation remains required before release. Use controlled clocks for
logical timeout tests and retain real bounded waits as failure guards. Assertions in best-effort cleanup callbacks must
report their outcomes to the test thread, where failures cannot be swallowed by production cleanup.

Each test invocation writes to its own GUID directory. Scope-local `latest.json` records the completed run and exit code;
coverage validation follows that record, while failed runs and crash diagnostics remain available for inspection.
The normal ViewModel harness constructs startup dependencies with in-memory registry/task stores and lazily constructs
mixers through the production constructor. Its audio service, ViewModel, and mixers share an owned, injected device
cache; ordinary fixture construction and disposal do not mutate the cache singleton.
Keep constructor-bypassing shells limited to deliberate low-level lifecycle
fixtures, and migrate them as those components gain smaller injectable collaborators.

This default path is non-visual and does not change real audio. Real audio tests require both
`AUDIOPILOT_RUN_INTEGRATION=1` and `AUDIOPILOT_RUN_AUDIO_HARDWARE=1`; stress tests require `AUDIOPILOT_RUN_STRESS=1`.
The scripts clear inherited desktop/audio permissions, including during `full` and
`validate-all.ps1 -IncludeIntegration`. Run hardware checks separately with `-Category integration -AllowHardwareAudio`
on a dedicated test system.

Tests using `SharedStaDispatcherHost` own the shared dispatcher for their complete async body, including awaits.
Unrelated test bodies queue until that work finishes; a timed-out caller retains ownership until its work drains.
Nested calls on the dispatcher reuse the current ownership. Execution timeouts start after acquiring ownership.
Use a private `HotkeyCaptureSession` in unit tests so editor capture cannot suspend another test's registrations;
reserve the shared session for deliberately isolated application integration tests. Keep the runner's default parallelism.

The live Wi-Fi scan in `NativeWifiScannerTests` is an explicit integration test (`--explicit on` with a filter selecting
that test). Unit runs cover cancellation and native data handling without scanning nearby networks.

Visible WPF tests, including native popup tests, require `-Category visual -AllowDesktopInteraction`. Direct runs
require `AUDIOPILOT_RUN_INTEGRATION=1`, `AUDIOPILOT_RUN_VISUAL_WPF=1`, and
`AUDIOPILOT_TEST_SHOW_WINDOWS=1`. These tests can change focus and must be explicitly requested on an occupied desktop.

Visible windows from `TestWindowFactory` use the app's control styles, palette, and native title-bar theming.
The default follows the system theme; pass an explicit theme for light/dark coverage. Resources stay local to the
fixture so it does not change the application's theme or load the user's settings. Silent fixtures remain minimal.
Small control fixtures test behavior; use the real app windows for layout and appearance checks. Overlays and the
device picker retain their custom borderless presentation.

Check rendered picker/editor trees with `WpfVisualAssertions.NoBindingErrors` so
layout tests also detect failed bindings. Exercise theme and window size independently.
Use a one-physical-pixel tolerance for viewport boundaries and the visual's actual
DPI for captures. WPF bitmap captures contain client visuals; native title-bar
appearance is checked separately. Wait for presentation state rather than fixed
setup delays; negative visibility checks still need a bounded observation period.
Consolidate identical parameterized bodies without discarding distinct boundary inputs.

Broader coverage:

```powershell
pwsh ./scripts/run-tests.ps1 -Category integration
pwsh ./scripts/run-tests.ps1 -Category visual -AllowDesktopInteraction
pwsh ./scripts/run-tests.ps1 -Category stress
pwsh ./scripts/run-tests.ps1 -Category full
```

Fast stress coverage includes overlapping routine lifetimes, mixed media/seek/status bursts, queue saturation,
shutdown during delayed player replies, and repeated successful output/input role assignments using simulated devices.
These tests exercise production coordination with controlled ordering and bounded waits; they do not change live audio.

Synthetic device-test coverage includes invalidated streams, audio-service loss, access denial, unsupported encodings,
and extensible PCM/float formats, including 24 valid bits in a 32-bit container and multichannel high-rate packets.
These checks verify format handling, failure feedback, and cleanup without requiring matching hardware. Actual driver
timing, reconnection behavior, and audible quality still require hardware tests.

The unit suite replays controller disconnects and reconnections in `GamepadChordTests` and `MidiHotkeyTests`.
It checks one release per hold, including repeated disconnects, both MIDI note-off encodings and a fresh press
after reconnect. For physical checks, use an isolated profile with no audio actions. Check each transport
separately, look for duplicate input, then unplug during a held chord and verify that the hold ends once.
For a MIDI loopback, isolate the test ports from other MIDI software, send messages through both directions,
check pickup and feedback, then remove the pair and verify the original port list. A loopback cannot establish
physical control travel or motor behavior.

For native resource lifetime validation, use `scripts/run-tests.ps1 -Category hardware-soak -AllowHardwareAudio`
on a dedicated test system. Configure distinct active devices in `AUDIOPILOT_TEST_OUTPUT_DEVICE_A/B` and
`AUDIOPILOT_TEST_INPUT_DEVICE_A/B`. Playback, recording, and successful-switch soaks each default to 30 minutes.
The playback soak uses explicitly configured output endpoints; without output selectors it covers all active outputs.
Set `AUDIOPILOT_HARDWARE_SOAK_MINUTES=1` for a shorter harness check. The recording soak opens the microphone without
saving audio or enabling speaker monitoring; use `AUDIOPILOT_TEST_INPUT_DEVICE_ID` to choose its endpoint.
The soak logs report live managed bytes after collection, GC commitment, private process bytes,
handles, and session registrations. GC commitment includes space for future allocations and
overlaps private bytes. Check repeated load and idle intervals before attributing a rise to retention.
The test runner sets both `TESTINGPLATFORM_TELEMETRY_OPTOUT=1` and `DOTNET_CLI_TELEMETRY_OPTOUT=1`
and restores the caller's environment afterward. For direct runs, set `DOTNET_CLI_TELEMETRY_OPTOUT=1`
before launching the test process. Microsoft.Testing.Platform can otherwise open network handles
partway through a run. The benchmark scripts also suppress SDK telemetry during their builds.
Keep these hardware runs separate from ordinary CI; simulated stress cannot establish driver or device stability.

### Test Philosophy

- Prefer focused tests around coordinators, helpers, and services.
- Preserve debounce, coalescing, retry, and cancellation behavior when refactoring.
- Keep unit tests deterministic and hardware-independent where possible.
- Use integration and stress suites for hardware-sensitive coverage.
- When changing resume, hotplug, reconnect, or shutdown behavior, validate both success and failure or timeout paths.

Good test targets include pure decision helpers, coordinator sequencing, settings persistence and recovery, log privacy,
and CLI machine-readable output contracts.

### Runtime Profiling

Use the bounded sampler when investigating idle CPU, retained memory, handles, or threads without requiring a profiler
installation:

```powershell
pwsh ./scripts/profile-runtime.ps1 -DurationSeconds 300 -Phase tray-idle
```

Pass `-TargetProcessId` when multiple AudioPilot processes exist. Samples are written atomically to a CSV under the
temporary `AudioPilotDiagnostics` directory by default; `-OutputPath` selects another destination. CPU is
normalized across logical processors to match the percentage shown by Task Manager. The sampler reuses one process
handle, retains partial results if the target exits, and weights average CPU by elapsed time. Compare stable phases
such as visible idle, tray idle, mixer activity, and repeated test start/stop rather than treating one working-set
value or a brief scheduler wake-up as a leak. For managed-heap attribution, pair the samples with `dotnet-counters`
or `dotnet-gcdump` and confirm that growth survives a full collection before changing lifetime ownership.

Keep fractional CPU samples when processing the CSV; rounding to whole percentages hides light background activity.
Compare a fresh process without tracing or UI inspection attached as well: profiling tools and UI Automation
clients can change CPU, memory, and thread activity. Separate first-use view warmup from repeated operations, and
measure published-package startup separately from a framework-dependent development build.

For tray and overlay lifetime checks, measure repeated use of the existing windows as well as creation/disposal stress.
Compare native handle growth against a minimal WPF window with the same transparency settings before
attributing it to AudioPilot. Keep audio and startup-registration snapshots around live runs and restore them afterward;
an isolated settings directory does not isolate Windows startup registration (the Run entry or scheduled task).

For method-level attribution, collect a bounded
[dotnet-trace](https://learn.microsoft.com/en-us/dotnet/core/diagnostics/dotnet-trace) capture from the selected
process:

```powershell
dotnet-trace collect --process-id <PID> --duration 00:00:00:30 --profile dotnet-sampled-thread-time,dotnet-common --output artifacts/runtime.nettrace
dotnet-trace report artifacts/runtime.nettrace topN --inclusive
```

Sampled thread time includes waiting threads; its percentages are not equivalent to CPU utilization. Use traces to
locate expensive call paths, then compare identical Release workloads with warmup and repeated measurements.
Measure allocations separately from retained heap size. `GC.GetAllocatedBytesForCurrentThread()` is useful for
synchronous work but excludes allocations made by other threads or asynchronous continuations. Record the runtime,
JIT settings, input size, and measurement range. Keep synthetic workloads isolated from audio devices and visible
windows, and do not turn timing measurements into flaky pass/fail unit tests.

### Full-Application Smoke And Performance Trends

Build Release, then run on an interactive Windows desktop:

```powershell
./scripts/test-application-smoke.ps1 -Iterations 5 -Cycles 3 -AllowDesktopInteraction
```

This launches real GUI and CLI processes. It verifies configured tray startup, the registered tray icon,
the PID serving CLI diagnostics, a configuration round trip, blocked startup registration, device listing,
show/refresh/hide cycles, completed mixer refreshes, and normal window-close shutdown. Failure or timeout
fails the scenario; forced termination is cleanup only. It does not exercise tray-menu clicks, change audio
levels, switch endpoints, or replace hardware-specific integration tests.

Both mutex and pipe identities include the Windows user and session, including diagnostic launches.
Activation clients have bounded waits and disconnect cancellation. Concurrent requests share an in-flight presentation.
Once it completes, the next request starts a new presentation even if a previous client is still disconnecting.
Shutdown retains instance ownership until accepted callbacks drain, even if the caller stops waiting.

Each run uses a fresh `AUDIOPILOT_DIAGNOSTIC_SESSION` GUID. GUI and CLI must inherit the same value.
This selects a separate instance mutex, command pipe and `watch` stream. Both primary and fallback data use
`%TEMP%/AudioPilot.Diagnostics/<GUID>`. The installed browser companion stays disabled for diagnostic sessions.
Startup registration is prohibited. The fixture has no hotkeys or routines, disables app
sounds and update checks, and uses a missing device entry solely to select configured tray startup.
The runner removes its own data after copying redacted logs into its report directory. This opt-in is a
development aid, not a security sandbox: manually invoking audio commands in that session still affects Windows.

Reports under `artifacts/benchmarks/application/<run>/` contain JSON, Markdown, and per-iteration logs.
They measure tray/CLI readiness, first show separately from restoration, refresh request time, actual mixer
refresh timings, cumulative allocated bytes, managed/private memory, handles, collections, and graceful
shutdown. Allocations are process-wide approximate counters; diagnostics do not force GC. CLI timings include
client startup and IPC. Tray readiness includes log flush/poll latency; mixer samples include background
refreshes. These are fresh processes with warm OS caches, not cold-boot measurements.

Use `-AppPath` and `-CliPath` to test matching published binaries. Use `-BaselinePath <previous-report.json>`
to record median differences. Compare identical scenario settings, deployment/runtime, architecture, displays,
audio sessions, and machine load. First-frame initialization and warm refreshes have different costs; memory
growth within a few cycles is not by itself a leak. Reports intentionally impose no performance thresholds.

The CI workflow has an opt-in **application_smoke** input. It uploads reports without running the desktop
scenario on every push. Hosted-runner measurements are trends, not a substitute for repeatable local baselines.
The performance trends workflow runs each method through `scripts/run-tests.ps1` with both
`-TestClass` and `-TestMethod`. To reproduce it, use a fresh capture directory and omit `-Coverage`,
`-ShowLogs` and extra test arguments. Only these focused runs with telemetry disabled qualify for
median comparisons. Workload, sample cycles, architecture, runtime and build configuration must match.
Theme cases for each window share a test process, and the two
simulated switching directions share process counters. Compare each scenario against its own baseline.
Picker and overlay samples follow forced collections. Synthetic stress samples use ordinary GC timing,
so their managed bytes include objects awaiting collection. GC commitment reflects the latest collection.
The separate ReadyToRun comparison rejects runtime overrides that disable precompiled code.

### Performance measurements

The [performance guide](PERFORMANCE.md) covers tray memory, CPU use, device switching and mixer layout.
Use its [reproduction steps](PERFORMANCE.md#reproduce-the-component-tests) to build the benchmark runner.

### Quick Mixer and on-demand metering

The Quick Mixer flyout opens from the taskbar Jump List or configurable `Hotkeys.App.VolumeMixer`
shortcut. Jump List activation preserves main-window visibility. The shortcut toggles an unpinned flyout and
restores or activates a pinned one.
It shares mixer rows, grouped volume and mute writes, and the guarded per-app routing path. Selection, active
slider gestures, routing panels, and scroll state belong to each presentation. Output groups are app-only, and
per-app routing is available on both tabs. Deafen uses the same app-level mute state as the main window.
Session monitoring follows the union of main-window and flyout demand; opening the flyout
does not select a main tab or initialize the other mixer.

**Save mix as routine** starts in the Quick Mixer output menu. The review resolves each app against a
process snapshot, rechecks the process start time and omits ambiguous targets. Icons use the same
bounded reader as Quick Mixer. Only the selected actions enter the routine draft.

Playback threshold triggers share a separate output sampler at 50 ms intervals. Stream discovery updates
its process filter. The trigger editor uses an independent 80 ms sampler for the visible preview.
Both use raw session peaks without the display envelope or the mixer's volume and mute controls.
An ordinary stream activity trigger needs no peak measurements.

Quick Mixer polls peaks while visible. The main mixer does not poll peaks.
The Quick Mixer meter samples peaks at a 16 ms cadence. Device and session notifications invalidate reader discovery,
with a 15-second reconciliation interval and a two-second retry for unavailable readers or incomplete inventories.
Output readers cache each session's native volume and mute values. Notifications invalidate the cache, and
the readers recheck the values after 64 ms if a notification is missed. They read directly if registration fails.
The visible Device Picker refreshes on device, default-role, display-name and saved-settings changes, with the
same reconciliation and recovery intervals. Both paths coalesce notifications that arrive in a burst.
`AudioMeterSampler.AcquireVisibility(mode)` returns a lease for a visible Output or Input presentation.
Separate leases keep each other alive; disposing the last lease releases native readers and parks the
single worker. Existing main-window grouping, routing, virtualization, scroll state and microphone
ownership are unchanged. Both the picker and mixer expose a Keep open toggle (Ctrl+P). Pinned state, topmost preference
and native pinned geometry are independent per panel in local `quick-panel-layouts.json`, outside settings.json.
`QuickPanelWindowController` shares pin/topmost/resize/move behavior; placement capture and DPI/work-area restoration
reuse the main placement service. Changes debounce to atomic background writes; close captures final state and shutdown
drains pending writes. The updater snapshots both layout files and clean uninstall removes them as owned local state.
Pin suppresses deactivation dismissal, but never explicit close or shutdown. Pinned windows have a taskbar entry and
default to normal z-order; Always on top is independent. Invoking a pinned shortcut restores/activates the existing window.
The pinned picker stays open after switching and refreshes current-device state after releasing its switch guard.
On `WM_DESTROY`, the shared panel controller [releases the UI Automation provider map for that window](https://learn.microsoft.com/en-us/windows/win32/api/uiautomationcoreapi/nf-uiautomationcoreapi-uiareturnrawelementprovider).
This lets the last focused list item and its panel be collected without another focus change.
Hiding, minimizing and cancelling a close preserve the window's accessibility providers.
The flyout releases leases on hide/minimize/close and reads the latest snapshot on one
UI timer, updating only realized rows without queuing dispatcher work for every native tick.
Application icons use two background workers, a process-wide two-reader native I/O limit, a bounded
queue and a 64-entry window-scoped cache. Rows release their icon references when virtualized or when the panel hides.
Closing cancels waits for native slots. Blocked native extraction retains its slot until it returns, so reopening
cannot accumulate native readers.
Queue saturation defers visible rows for 250 ms rather than caching a missing icon. Session identity changes
invalidate row icons and retry delays; removed rows stop requesting icons. Panel reset replaces saved geometry,
preserves pin/topmost preferences, and uses the panel's current monitor without rebuilding its audio rows.
The shared panel lifetime also clears WPF's automatic `Application.MainWindow` assignment to a flyout;
opening or closing one never replaces an existing main window.
Network paths are not opened, native icons are released, and missing icons retain themed glyphs.

Sampling and the realized-row display timer target 16 ms while visible. Output session peaks are
scaled by each native session's volume and mute before taking the maximum for a grouped app. Endpoint bars use the row volume.
A local slider edit shows the requested level for up to 250 ms while waiting for Windows to confirm it.
Partial control reads remain unknown. Control changes reset the held peak.
Output and Input bars share a -60 to 0 dB scale so the meter zones line up with perceived loudness on both tabs.
`AudioLevelEnvelope` gives the live bar an instant attack and a 48 dB/second elapsed-time release; the peak marker uses
`AudioPeakEnvelope` with a 350 ms hold followed by 55 dB/second decay. These ballistics are shared constants in
`AudioMeterPresentation`. Volume/mute edits, control changes and endpoint
changes reset both envelopes so a stale bar or marker does not hide the effect of a control.
Peak decay uses elapsed time, rather than UI tick count. The microphone test shares the same peak marker ballistics
and display cadence; its RMS bar keeps an 8 ms attack and 100 ms release. Device buffering and
desktop scheduling still determine actual latency; this is a signal display, not an audio monitor.

Quick Mixer keyboard handling lives in `QuickMixerWindow`. A focused row container handles Left/Right volume steps
(one bounded group gesture per key hold), Space/M mute, Ctrl+Space group selection, Enter routing and P pin; Up/Down
on a row slider move between rows. Ctrl+F applies an `Items.Filter` to the bound row view; closing search clears it,
and tab changes reapply it to the new page. `QuickMixerPage.UpdateSectionDividers` marks the first app row after the
fixed device and System Sounds rows.

The dedicated MTA owns discovery, peak reads and disposal. It never starts a playback/capture stream
or writes levels, mute, routing, settings or device defaults. `RequestRefresh` coalesces discovery requests;
while visible, a two-second fallback also discovers newly created sessions/reconnected endpoints. A read
failure remains unavailable, incomplete discovery remains unknown, and snapshots older than 250 ms
are not current. The limits are 256 readers and 32 endpoints, shared fairly between demanded modes;
truncation is explicit. Endpoint/session identity is retained without exporting native interfaces to views.

`Dispose` detaches immediately, including during a stalled driver call. `StopAsync(token)` allows bounded
waiting for `Completion`; it does not abort the native thread or release its objects on another thread.
An outstanding native call must return before its owning worker can finish cleanup. Observe `Completion`
for terminal initialization/cleanup errors. No replacement worker is started while that worker is blocked.

After [building the benchmarks](PERFORMANCE.md#reproduce-the-component-tests), use the same PowerShell session for
the additional synthetic probes. Run each separately without competing builds or tests.

```powershell
dotnet $bench quick-mixer-profile artifacts/benchmarks/quick-mixer/profile
dotnet $bench surface-ui artifacts/benchmarks/surfaces
dotnet $bench meter-response artifacts/benchmarks/meter-response/local
```

The UI probe uses synthetic rows and real WPF controls across Output/Input, English/Spanish and both
themes. It records construction/layout and realized-row meter projection/layout for 8/64/256 apps.
The probe warms all 24 cases before measuring, then rotates their order over five rounds to reduce
the effect of running any one list size first. Each window gets a fresh fixture.
The requested theme is active before timing starts. Each synthetic app has one active
endpoint so recording rows show editable controls. Rerun both builds with the same
probe when comparing older results that included theme changes or inactive input rows.
`MedianConstructionMs` includes binding the page. `MedianFirstLayoutMs` covers the
first measure, arrange and layout update. Use `MedianConstructionLayoutMs` for the
combined time because the component medians can come from different samples.
Opening ends at the first completed layout, before the probe walks
the visual tree or takes a screenshot. The dispatcher drains and closed windows are collected between
samples, outside the measured interval. Use the profile's open/close batches to study repeated use
without collection between windows.

Two prebuilt meter frames alternate to exercise the PID index and row updates. Each window receives
two untimed updates to prime its index. The five measured windows contribute 20 updates each.
`AllocatingMeterFrames` counts the updates with any UI-thread allocation, including WPF layout.
For comparisons, rerun both builds with this procedure. Older results included the row-count check
when opening and the first index build in the recurring meter samples.

The Playing first scenario also checks replacement sessions and pins with 64/256 apps. It measures
how long the sort takes while an app slider holds the order at the bottom of the list and after the
slider releases it. The probe checks closed windows after the dispatcher drains and the creation
stack has returned.

For a deeper investigation, run `quick-mixer-profile` separately on an idle machine. It records
UI-thread allocations for six rows using prebuilt meter snapshots at 64, 65 and 256 apps.
Check the first allocating frame (one-based), number of allocating frames and largest allocation alongside the mean to distinguish
an occasional allocation from recurring work.
Each of the two Playing first cases records 200 promotions after warmup. Compare synchronous
collection changes and layout separately in `quick-mixer-profile.json`. GC counts cover the entire
process, so an overlapping collection alone does not establish a cause. The final phase opens and
closes 24 windows per batch with 256 apps each. The optional final argument sets the batch
count from 1 to 100 (default 12). Batch zero is a warmup. Compare subsequent batches after the
dispatcher drains and the probe forces collection.

Run `verify-app` first to catch broken templates or missing resources. It exercises refresh and reorder in both
themes for playback and recording with synthetic data. It has no timing thresholds.

Use `surface-ui` to compare the main and Quick Mixer, device switch order and Quick Device Picker.
It writes 32 reference PNGs and 112 cases to the output directory. In `surface-ui.json`, compare
refresh, reorder and scroll separately. A picker refresh switches the default between two devices.
Picker `Reorder` moves the first device to the end and back. `DeviceChange` removes and restores
the third device. Both use prebuilt snapshots so these measurements exclude discovery.
The main mixer uses the application viewport XAML inside a synthetic outer `ScrollViewer` without the
production event handlers. Device lists recycle by default. The `Standard` cases disable recycling at
256 devices for comparison. Compare the first scroll and later visits separately.
For 64 and 256 entries, `StepScroll` measures consecutive 48 DIP steps or one row per step
for item-based lists. `Scroll` alternates between the top and bottom of the entire list.
`JumpScroll` advances in ninths of the scroll range to separate larger jumps inside the
application group from the extra work of bringing system rows back into view.
Timing covers WPF binding and layout on synthetic data at 460 × 500 DIPs.
The probe drains the dispatcher and collects closed controls between cases, outside the timed
samples. Rerun both sides of a comparison with the same probe. Earlier runs could include work
from a previous list in the next list's allocation counts.
Surface cases run in a fixed order. Runtime warmup and tiered compilation can make later
cases faster, even after the two warmups. Compare matching cases across builds. Before
attributing a difference to a theme, reverse the order in a local probe and repeat.

Run timing comparisons after builds and tests finish. Alternate the two builds on the same machine
and compare matching themes, directions and list sizes. If timings change across unrelated controls,
check total CPU and the benchmark process separately in Task Manager. Repeat under similar load
before attributing a slowdown to the template. Compare allocated bytes alongside elapsed time.

These probes run offscreen without native audio, GPU frame pacing, native icons or cold-process
startup. The UI probe renders its images through WPF without Windows capture.

The developer tool `quick-mixer-preview <output-directory>` opens the flyout with synthetic
volume/mute controls and simulated meters for interactive testing; it does not write live audio. This
inspection harness stays open when deactivated and exposes a taskbar entry; production does neither.

`meter-response` compares 50/50, 16/16 and 16/33 ms sampling/display intervals with deterministic
synthetic steps through the production sampler and row projection. Each of 29 changes gets a full
137 ms interval. Latency covers observed changes only. Check `MissedSteps` before comparing runs.
The probe excludes hardware and GPU latency and does not start any recording.

The separate `metering` command reads existing streams without generating audio or opening a recording.
The JSON report includes 10/20/30/60 Hz native sampling, a peak-only 60 Hz comparison, 8/64/256
synthetic sources, worker read times and allocations, twenty open/close cycles and before/after
endpoint volume, mute and default-role checks. Source IDs are hashed. Names, PIDs, PCM and private
paths are omitted. Rates are requested frequencies. The probe polls the latest snapshot, so the
observed count can be lower. Median and p95 read times exclude the first observed sample.
`SteadySamples` counts complete, successful reads without discovery or truncation used for the
steady allocation median. Both meter probes measure process CPU over the sampling interval,
including polling or projection and excluding shutdown and report generation.

`Reopen` exercises both meter directions together. `TabReopen` measures Output and Input
separately, as Quick Mixer requests them. After one warm-up per direction, the probe releases
the native readers between 20 opens. The medians cover worker time and managed allocation
for discovery and the first meter read. They exclude window layout and the time spent hidden.
Check `DiscoverySamples`, `MissedDiscoveryFrames` and `IncompleteDiscoveries` before comparing
runs. A missed first frame never counts as a fast discovery. `ChangedInventories` counts valid
samples whose sources differ from the first valid sample. Repeat with stable devices and
sessions if this count is nonzero.
Compare the peak-only cost only when its source identities match the normal 60 Hz case.
Resource deltas from a short run do not establish absence of leaks. Successful zero-valued Input reads
establish API availability, but actual per-app capture activity requires a separately authorized recording.

Windows endpoint meters report peaks before endpoint attenuation, so a muted endpoint can still show
activity. Software meters report zero for exclusive-mode streams. Never interpret an endpoint peak as
proof that sound is audible, and never duplicate it as an unavailable application's own peak. See
[Microsoft's peak-meter contract](https://learn.microsoft.com/en-us/windows/win32/api/endpointvolume/nn-endpointvolume-iaudiometerinformation).

## Release Validation

### Device-switch regression coverage

Role switching treats `E_NOTFOUND` as an absent previous default, while other read failures remain errors. Rollback
checks each attempted role before restoring it and leaves externally changed assignments alone. Windows does not offer
an atomic compare-and-set for default roles, so this is a best-effort ownership check.

Immediate mute and volume restoration runs on tracked COM workers. Headless runners enable `AwaitPostSwitchCompletion`
before using the audio service, so CLI output/input switches finish that work before reporting completion and disposing
the service. GUI switching releases its gate after queuing restoration; a newer switch invalidates the older work.
Restoration opens the intended endpoint IDs, checks whether the operation is still current, and remains tracked during
shutdown. Do not move this work into an unawaited CLI task or re-resolve its target from the current default.
Output preservation owns temporary session discovery for at most 25 seconds from the switch attempt. Pending
snapshots carry a generation, so a replacement switch, empty capture, expiry, or shutdown cannot revive older work.
Attach discovery before the immediate session-volume scan, apply known mute state before waiting for level capture,
and retain native capture ownership until it actually finishes even when its waiter is canceled.

Cycle entries use optional `StableId`; routine targets use `OutputDeviceStableId` and `InputDeviceStableId`. Read
`PKEY_AudioEndpoint_StableId` (`{1da5d803-d492-4edd-8c23-e0c0ffee7f0e}`, PID 12; Windows SDK 10.0.28000.2705), preserve
the string verbatim, and compare with `StringComparison.Ordinal`. Property failure or absence must not make an
otherwise usable device disappear. See
[Microsoft's stable endpoint ID contract](https://learn.microsoft.com/en-us/windows/win32/coreaudio/pkey-audioendpoint-stableid).
These optional fields are part of the 1.0.0 schema.

Hardware validation should cover the following separately from simulated regression tests:

| Scenario | Check |
| --- | --- |
| USB DAC/headset through a hub | Unplug during a switch, reconnect on another port, and verify recovery without redirecting levels to another endpoint. |
| HDMI/DisplayPort hotplug | Connect/disconnect a display with split Multimedia/Communications roles; verify affected roles and rollback. |
| Bluetooth Classic | Reconnect, microphone/profile transitions, and two identical device names; only the selected physical device should receive requests. |
| Bluetooth LE Audio | Active endpoint switching and unavailable reconnect behavior; Classic driver reconnect support must not be assumed. |
| Sleep/resume and audio service restart | Missing defaults and stale handles should fail or recover without overwriting a newer choice. |
| Headless CLI | Switch with preservation enabled, wait for process exit, and verify final mute/volume state. |

Capture all role assignments and affected endpoint levels before live tests, then restore them. Passing simulated tests
does not establish coverage of every driver, firmware, or bus combination.

### Release gates

Use [RELEASING.md](RELEASING.md) as the source of truth.

Release artifact builds run alongside the unit, integration, and stress gates. Publication depends on every gate and
artifact build succeeding.
MSI uploads contain only the installer, and already-compressed release bundles are uploaded without another compression
pass.

For local release builds, `scripts/build-local-release-artifacts.ps1` reuses the freshly published self-contained
Release binaries for MSI packaging.
Explicit `UsePrebuiltPublish=true` builds validate dependency completeness, runtime architecture, Release configuration,
and a sibling publish manifest containing source provenance and file hashes;
standalone MSI builds publish their own payload by default.
MSI cabinets use high compression for smaller installers; `-p:DefaultCompressionLevel=mszip` can reduce local build time.
Debug installers are optional and keep their own Debug payload. Batch normal edits through development checks before
building the complete release matrix; include Debug installers when the Debug packaging path needs validation.

Local release builds record step timings in `artifacts/local-build-timings.json`. The ReadyToRun comparison runs when
`benchmark_readytorun` is selected during manual CI dispatch, or through `scripts/benchmark-readytorun.ps1`.
Use it after SDK, dependency, or startup changes to reassess the x64 precompilation tradeoff; it is not a release gate.
It opens isolated test windows, preserves both forms of Windows startup registration, and removes its temporary publish
copies.
Regular push validation still includes coverage and all required checks.

Generated application manifests are keyed by assembly version and rebuilt when the template or project changes.
Generated `README.txt` files retain their timestamps when their contents are unchanged.
This preserves incremental compilation during repeated builds and publishes.

Release validation should confirm:

1. build and default tests pass,
2. stress and integration coverage passes,
3. manual churn checks on real hardware pass,
4. publish artifacts are correct for the target architectures.

## Related Docs

- Contributor workflow: [CONTRIBUTING.md](CONTRIBUTING.md)
- User guide: [USER_GUIDE.md](USER_GUIDE.md)
- CLI reference: [CLI.md](CLI.md)
- Releasing: [RELEASING.md](RELEASING.md)
