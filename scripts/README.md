# Scripts

This folder contains repo automation for local development, CI, release packaging, and release validation.

## Daily Development

- `build.ps1`: restore and build the solution.
- `run-tests.ps1`: run pure, unit, integration, visual, stress, hardware-soak, or full test suites. Every run rejects empty
  discovery and writes a TRX report under `artifacts/testresults`. A successful run requires a single
  well-formed result summary whose total matches the executed and skipped tests. A truncated or inconsistent
  report fails validation even if the test process exits successfully.
  `-Category pure -NoBuild -NoRestore` runs a curated set of parser, settings-validation, and matching tests without
  closing AudioPilot. The explicit `Execution=Pure` trait selects these fixtures; broader unit/native runs retain the
  running-app guard. Pure checks supplement the complete unit suite, which still includes those tests.
  Integration allows deliberate skips when hardware is disabled or optional; strict hardware mode and other categories
  require executed tests. It refuses to stop a running AudioPilot
  UI unless `-StopRunningUi` is supplied explicitly. Routine validation clears inherited desktop/audio opt-ins. Visible
  windows, popups, and focus changes require `-Category visual -AllowDesktopInteraction`;
  real audio changes require `-Category integration -AllowHardwareAudio`. Neither is implied by a broad project review.
  The hardware-soak category also requires `-AllowHardwareAudio` and all four configured endpoint IDs,
  alternates both output and input defaults, creates silent WASAPI playback sessions, and repeatedly opens a microphone
  while restarting recording-session monitoring. Microphone data is discarded without files or speaker monitoring.
  `AUDIOPILOT_TEST_INPUT_DEVICE_ID` selects the recording-soak microphone; otherwise it uses the Console default.
  Each timed soak defaults to 30 minutes (three timed tests run sequentially); override with
  `AUDIOPILOT_HARDWARE_SOAK_MINUTES` (1-120). One-minute runs validate the harness but do not establish long-term stability.
  The runner timeout covers all three durations plus ten minutes for setup, cleanup, and the shorter hardware tests.
  Session soaks reuse explicit session identities: Windows may retain inactive sessions until process exit.
  They test repeated stream activation/disposal and subscription cleanup without growing the native session topology.
  Resource checks compare early and late post-warm-up medians, log growth rates, and count retained session registrations.
  The switch soak restores and verifies all six original default-role assignments, including after failure.
  The script owns the category filter and rejects extra filter arguments. Use `-TestClass` and optionally `-TestMethod`
  with a specific category for focused checks. Adding `-TestClass TestWindowFactoryTests` to an explicitly permitted
  visual run only opens that fixture's windows. Use simple class and method names, without
  namespaces or theory arguments. Focused checks retain category isolation and the explicit desktop/audio opt-ins.
  Their reports go under `artifacts/testresults/focused` so they do not replace complete-suite evidence.
  Run the complete visible suite on a dedicated test desktop or CI when practical; focus, activation, tray-menu, and
  monitor-placement checks intentionally expose windows. Layout-only fixtures remain concealed at their native size.
  GitHub Actions lists the ten slowest unit tests. For a local breakdown, use
  `./scripts/run-tests.ps1 -Category unit -DotnetTestArgs '--show-slowest-tests=10'`.
  Test durations can overlap. Use elapsed time to compare whole runs.
  Crash mini dumps and test-sequence capture are enabled by default. Pass `--crashdump-type Full` or `--hangdump`
  through `-DotnetTestArgs` for deeper diagnostic collection. Each invocation owns a GUID subdirectory, so concurrent
  runs cannot delete or overwrite one another. Each scope's `latest.json` identifies its last completed invocation,
  including its exit code. CI and aggregate validation use the exact run directory returned by `-ResultPathFile` for
  coverage. Retention keeps the ten most recent successful invocations per scope and preserves failed,
  unfinished, foreign, linked, and crash-bearing directories. Remove obsolete diagnostic evidence explicitly.
- `pwsh -NoProfile -File ./scripts/run-x86-interop.ps1` publishes and runs the x86 interop subset used by CI.
  It checks for a passing test in every selected class and requires the process architecture check to pass.
  Each invocation cleans up its own build and published test files, retaining the TRX report.
  Release builds use `-ReleaseGate` to put that report in the release unit results directory.
- `tests/test-runner.ps1`: verify test-runner argument transfer, category isolation, coverage retention, environment
  restoration, and failure handling with a fake dotnet process. CI runs this suite.
- `scan-dependencies.ps1`: check direct and transitive NuGet packages for vulnerabilities and available updates.
  Restore the solution, installer, benchmarks and browser host in locked mode first. JSON output version 1 and
  expected project identities are checked; failed queries and incomplete reports fail instead of reporting clean.
  Vulnerabilities fail the scan; available updates remain advisory. Raw reports go under `artifacts/dependencies`.
  `tests/test-dependency-scan.ps1` checks these outcomes without contacting package feeds.
  Dependency jobs use a dedicated package cache in runner temporary storage. The measured x64 MSI build and
  upgrade-baseline jobs share a separate workload cache; other jobs retain their existing cache configuration.
- `scan-go-dependencies.ps1`: verify module checksums and scan Go dependencies and the standard library for Windows
  x64, x86 and ARM64 clients and the Linux x64 publisher. It builds the pinned `govulncheck` once for the host, removes
  its temporary tool afterward, and retains the finding-enforcing text report for each target.
  Pass `-IncludeJson` when structured reports are needed.
  Dependency Scan runs it on pushes and pull requests touching Go module/version or .NET dependency files, weekly, and
  on manual dispatch; signed updater package preparation uses the same checks.
- `validate-ci-test-gate.ps1`: retain the required `test` check while unit/coverage, tooling, x86, ARM64, workflow lint,
  updater tests and benchmark smoke run independently. Failed, cancelled and missing jobs fail the gate. Skips are
  accepted only when successful path detection says that job is unnecessary; manual runs require every gate.
- `validate-workflows.ps1`: run pinned `actionlint` for workflow syntax, expressions and job dependencies. The separate
  release policy validator also enforces action pins and safe shell interpolation in named and shorthand steps.
  Full local validation requires Go; the lightweight development check keeps its existing scope. CI runs workflow
  lint separately, and the tooling script tests run without restoring the .NET solution.
- `validate-all.ps1`: build the application solution and benchmark project, run unit tests and script checks,
  and validate formatting and documentation.
  `-IncludeIntegration` and `-IncludeStress` add isolated suites; `-Coverage` also enforces the unit coverage baseline.
  `-Quick` builds once, runs pure fixtures, and checks changed formatting, line endings, and documentation links.
  Optionally pass `-TestClass` to select one pure fixture. `-NoRestore` reuses existing restores. For full validation,
  restore both the app solution and benchmark project before using it.
  Add `-IncludeWeb` to either mode for the website, browser extension and Stream Deck checks.
  Quick checks are a development aid; complete validation and CI/release gates retain their existing scope.
- `validate-web.ps1` runs the website build fixture, JavaScript syntax check, navigation and recovery tests,
  browser extension and Stream Deck plugin tests without building the desktop solution. It requires Node.js on PATH.
- `validate-format.ps1`: run or fix solution formatting. `-NoRestore` reuses a completed restore.
  Pass `-Configuration Release` after a Release build to use its generated WPF and WinRT inputs.
  Both modes of `validate-all.ps1` do this automatically.
  `-ChangedOnly` checks staged, unstaged, and untracked C# files
  locally, or changes against the pull-request base in CI. Build or analyzer configuration changes, including
  deleted or renamed inputs, trigger a full check. On Windows an oversized file list also triggers a full check.
  Run `./scripts/validate-format.ps1 -ChangedOnly -ProbeOnly` in PowerShell to see whether formatting is required.
  This returns a Boolean without invoking .NET. The PR formatting job uses it before restoring and building.
- `pack-stream-deck.ps1` builds the bundled Stream Deck package offline. Use `-VerifyOnly` to compare every
  entry to the source. CI also checks the [Elgato build](../integrations/stream-deck/README.md#build-the-package).
- `validate-line-endings.ps1`: check repository text files against `.gitattributes`, or normalize them with `-Fix`.
- `validate-doc-links.ps1`: validate markdown links.
- `validate-test-isolation.ps1`: require both a nonparallel collection and cleanup for recognized shared-state mutations,
  including tests in Helpers and partial classes. Local runs warn; CI runs strict. Use `-SelfTest` to check the audit
  fixtures.
- `validate-coverage.ps1`: enforce the same unique production-line coverage baseline and ratchet used by CI. Defaults
  to the completed full run selected by `artifacts/testresults/coverage/unit/latest.json`; a failed or focused latest run
  is rejected. Use `-CoverageRoot` to select another report directory. Historical results do not contaminate selection.
- `test-application-smoke.ps1`: launch isolated GUI/CLI processes, verify tray startup, command forwarding,
  show/refresh/hide, and graceful shutdown; retain JSON/Markdown performance reports and redacted logs.
  Requires `-AllowDesktopInteraction`. Use `-BaselinePath` for median comparisons, or the `application_smoke`
  manual CI input. It blocks startup registration and does not change audio levels or devices.
  For resource sampling, use `-ProfileSeconds 60` without a baseline. The last iteration writes
  `tray.csv` and `visible.csv` after the timing cycles. Leave the window untouched until it closes.
- `profile-runtime.ps1`: collect bounded CPU, memory, handle, and thread samples from a running AudioPilot process. It
  defaults to a five-minute tray-idle capture under the user's temporary `AudioPilotDiagnostics` folder and never
  imposes arbitrary pass/fail thresholds. The CSV separates total working set, private working set (blank when
  unavailable) and private committed memory. See [how to interpret these counters](../docs/PERFORMANCE.md#memory).
- `report-performance-trends.ps1`: summarize picker, overlay, mixer, media-command, and synthetic role-switch reports.
  The weekly `performance-trends.yml` workflow runs x64 and ARM64 separately on disposable desktops and compares each
  architecture with the last successful run when compatible. Comparisons require matching workload
  revisions, runtimes, build configurations, iteration counts and sampling schedules. Use a fresh capture
  directory and run each method separately through `run-tests.ps1 -TestClass ... -TestMethod ...`.
  Coverage, extra diagnostics, enabled console logging and suite-wide runs are excluded from comparisons.
  A missing or unreadable baseline leaves the current measurements available. Revision 2 uses linear interpolation
  for medians and p95 and separates overlay shutdown from the running resource trend. Role switching
  times exclude assertions. Its two directions run concurrently and share process resource counters.
  Picker workload revision 3 records how many closed windows are reachable at the first idle check.
  Every 20 cycles it requires all windows to be released within ten additional idle checks, 50 ms apart.
  These checks run outside the opening timer.
  Artifacts retain raw samples and early/late changes in handles, private bytes, managed bytes and GC commitment.
  Timing changes are informational. Real driver and
  Bluetooth behavior still require hardware testing. Visible picker/overlay checks stay opt-in for local runs.
- `update-cli-docs.ps1`: update generated CLI documentation blocks, or verify them with `-Check`. Uses Release by
  default; `-NoBuild` reuses an existing build.

## Release And Packaging

- `publish-release-profiles.ps1`: restore and publish signed portable profiles except the personal `FolderProfile`.
  One verifier build serves the batch, with a publisher check for each profile.
  `-Version` applies one version to app, CLI and updater; `-PayloadOnly` explicitly selects unsigned CI/installer payloads.
- `publish-portable-profile.ps1`: package a complete signed portable folder using the existing pinned publisher identity.
  Direct Visual Studio folder publishing uses it too. Preserves `data` and refuses running copies or unrelated files.
- `build-local-release-artifacts.ps1`: build local release artifacts end to end. Release MSIs reuse the self-contained
  profiles published earlier in the same invocation; Debug MSIs remain opt-in with `-IncludeDebugInstallers`.
  Prints step durations and writes `artifacts/local-build-timings.json`.
  Batch ordinary code/UI edits through development checks before preparing the complete release matrix; build the
  additional Debug installers when validating Debug packaging. Complete release validation still applies before shipping.
- The Release Artifacts workflow explicitly requests a website deployment from `main` after successful signed
  publication, since token-created release events do not start another workflow. The dispatch job runs after all
  existing release and installer gates. Start Release Artifacts explicitly on the version tag; tag pushes do not
  start a duplicate validation run. A manual run without the signed checksum digest remains validation-only.
- `test-artifact-signing.ps1` checks the Microsoft signing tools and unsigned desktop input. Only
  `-SignTestCopy` requests a signature on a disposable DLL. See the [setup and trust plan](../docs/MICROSOFT_STORE.md#azure-artifact-signing-check).
- `prepare-store-submission.ps1` inspects the MSI packages and embedded executables for signature blockers
  and writes a local checklist. It does not submit anything.
- `lib/InstallerSigning.ps1` restricts dependency signing to six reviewed MIT-licensed assemblies. For a
  dependency update, review the upstream license and `THIRD-PARTY-NOTICES.txt`, verify the restored package
  with `dotnet nuget verify --all <file.nupkg>` and compare its content hash with the lock file. Check the
  selected runtime asset in `AudioPilot/obj/project.assets.json`. If the vendor now signs it, preserve that
  signature and remove the signing exception. Otherwise pin the SHA-256 of the original DLL from the verified
  package. Never take this pin from the publish directory. Validate every architecture in a fresh build.
  For ReadyToRun builds, `Directory.Build.targets` records the original and compiled hashes so the signing
  step can reject stale builds, different inputs and files replaced by another publish.
- `package-release.ps1`: stage and verify the ZIP/MSI/winget outputs, checksums, release manifest, SBOM, and provenance
  before replacing the previous release directory.
- `validate-release-integrity.ps1`: validate packaged release artifacts, MSI metadata, SBOM, and provenance metadata.
- `publish-stable-update.ps1`: approve and publish all nine stable update variants from the clean signed build and
  matching application draft. `-Resume` reuses the retained approval and signed export without signing again, including
  recovery after an interrupted timestamp switch. Signing keys stay local; staging remains separate.
- `validate-stable-release.ps1`: verify the pinned stable catalog and download all nine matching packages, comparing
  MSI hashes and every portable payload file against the public downloads. Signed release publication requires it.
- `validate-winget-manifests.ps1`: check manifest consistency and actual MSI version/architecture. Add
  `-RequireNativeValidation` to require the installed winget client's schema checks without installing or submitting.
- `validate-release-schemas.py`: validate SPDX 3.0.1 JSON-LD against the pinned official JSON Schema and SHACL model,
  and winget YAML against its official schemas. Install `.github/quality/sbom-requirements.txt`, then pass `--sbom`
  and/or `--winget`. `--self-test` also checks rejection fixtures. Validation performs no network fetches.
- `release-body.ps1`: generate release notes. Use `-ChecksumTable` to print markdown checksum rows.
- `generate-wix-publish-fragment.ps1`: generate the WiX fragment from published app files.
- `prepare-msi-publish.ps1`: recreate only the dedicated `artifacts/publish/<rid>` MSI staging folder, rejecting
  custom destinations and directory links. Custom validated payloads can be reused with `UsePrebuiltPublish=true`.
- `validate-publish-payload.ps1`: check portable payloads for both deployment modes, dependency completeness, native
  architecture, and publish provenance before packaging or MSI harvesting. Publishing writes a sibling `.payload.json`
  manifest; it is not shipped inside the app. Reusing an altered or stale payload requires republishing.
- `tests/test-release-metadata.ps1`: check SBOM dependency scopes, bundled runtime coverage, SPDX checksums and
  timestamps, required metadata, and source provenance using temporary fixtures.
- `tests/test-winget-manifests.ps1`: check MSI version/architecture validation and duplicate installer rejection using
  minimal MSI database fixtures; no software is installed.
- `build-installer-custom-actions.ps1`: compile the installer ownership checks using Visual Studio C++ build tools.
  Install the MSVC libraries and Windows SDK for the target architecture. `-RunPolicyTests` runs temporary-fixture checks
  on a matching native host without installing an MSI or changing startup registration.

## Specialized Checks

- `validate-release-gate-policy.ps1`: verify the release workflow gate topology and GitHub Actions security policy,
  including immutable external-action SHAs, environment-mediated command inputs, and least-privilege permissions.
- `validate-release-hardware.ps1`: preflight hardware device IDs for integration release checks.
- `benchmark-readytorun.ps1`: measure application-only ReadyToRun publish size and repeated startup-to-window timing.
  Select `benchmark_readytorun` during manual CI dispatch. It opens temporary test windows on the desktop in isolated
  diagnostic sessions and writes each run to its own directory under `artifacts/benchmarks/readytorun`.
- `benchmark.ps1`: opt-in IPC and application benchmarks from the shared
  [`AudioPilot.Benchmarks`](../AudioPilot.Benchmarks/AudioPilot.Benchmarks.csproj) project.
  Each run removes its isolated build directories across the project-reference graph, including after failures,
  while preserving reports and other runs. Cleanup refuses linked directories and linked contents.
  Run `./scripts/benchmark.ps1 -Mode Both -BuildCliFixture` to build the CLI and benchmarks with shared isolated app outputs.
  Use `-Mode All -BuildCliFixture` for all BenchmarkDotNet suites, CLI startup and warmed transport.
  The offscreen WPF and read-only metering probes run separately as described in the
  [performance guide](../docs/PERFORMANCE.md#reproduce-the-component-tests).
  Codec mode measures serialization, parsing, and allocations for ASCII, Unicode, and escaped text with encoded
  body budgets of 64 B, 256 KiB, and 1 MiB. `codec-cases.json` records character, UTF-8, and full wire sizes.
  Startup mode measures fresh `status --json` processes against an isolated synthetic peer and reports median/p95.
  Point `-CliPath` at a published profile to measure shipping binaries; reports fingerprint both app assemblies,
  the host, runtime/dependency configuration, and any bundled runtime binaries. Peer runtime is recorded separately
  from the requested CLI runtime configuration. OS file caches are not flushed.
  Transport mode measures the warmed production IPC client and server in one process, including connection,
  framing, dispatch, and parsing, without CLI launch or real status collection. Settings mode measures existing
  device-setting and routine edit comparisons with 0, 10, and 100 entries, including a changed final entry.
  Fixture construction, cloning, and cached delegate binding are outside timed iterations.
  `-Mode All -Dry` runs all BenchmarkDotNet cases in one invocation under `smoke` so compatible cases share
  generated builds. This checks execution only. Normal and short runs retain the `comparisons` and `app` groups.
  It also checks the mixer, audio DSP, input, routine, and support-bundle fixtures on the same build. BenchmarkDotNet
  looks for projects inside the benchmark solution directory so stale copies under `artifacts` do not affect discovery.
  `-Mode Mixer` measures snapshot materialization, unchanged/changed/churning row projection, and grouped slider
  calculations at 1, 10, 100, and 500 synthetic sessions. It exercises the existing projection and grouping code,
  without an audio service, device discovery, native writes, driver latency, or visible windows.
  `-Mode Export` measures redacted support-bundle creation from 1, 10, and 50 MiB of synthetic Unicode/multiline logs,
  split across a current log and backup. Setup verifies inventory, redaction, and preserved diagnostic context.
  No user logs are read. `-Mode Dsp` measures microphone level metering and low-latency monitor-buffer gain loops on
  10 ms stereo frames. It also measures local speech detection on synthetic 32 ms frames, digital
  silence and a queued PCM path with the speech gate. `-Mode Input` measures MIDI fader burst coalescing and
  PlayStation/generic HID gamepad decoding.
  `-Mode Routines` measures process-launch matching and condition evaluation across 10, 50, and 100 routines.
  `-Mode App` includes mixer, export, DSP, input, and routines suites. Export resources record each child
  process's peak working set, including setup/validation; BenchmarkDotNet reports per-operation allocation separately.
  Use `-Mode Codec`, `Startup`, `Transport`, `Settings`, `Mixer`, `Export`, `Dsp`, `Input`, or `Routines`
  independently. Each invocation uses isolated build directories and stores reports under `artifacts/benchmarks`,
  including reports from failed invocations. Avoid overlapping measured runs when comparing timings.
  `-Dry` checks that the benchmarks execute; `-Mode All -Dry` also dry-runs the `app` suite. CI runs IPC/settings/app
  smoke benchmarks when benchmark, application, CLI, or relevant build inputs change, without timing thresholds. The
  weekly performance workflow runs the application suites separately on x64 and ARM64 using `-Short`; manual dispatch
  can opt in with `app_benchmarks`. These reports are informational, without failure thresholds for timing or
  allocation. `-ResultPathFile` records the completed report directory.
- `test-msi-smoke.ps1`: install, repair, option-preserving upgrade, downgrade-rejection, PATH/shortcut, and uninstall
  MSI smoke helper used by release automation. Use a disposable Windows account with fresh install and data
  directories. Even with `-DataRoot`, the MSI uses `%LOCALAPPDATA%\AudioPilot`. The script refuses existing files
  and redirected paths before installing, allowing only a leftover installer ownership marker in the data folders.
  It attempts to uninstall a temporary product if an assertion fails. Shortcut names and expected rejection
  messages come from the MSI being tested, including the older package for downgrade checks.
  CI builds its temporary older-version upgrade baseline without cabinet compression. Shipped MSIs retain high
  compression; the same payload, installation, rollback, and uninstall checks apply to the temporary fixture.
  Use `-VerifyUpgradeRollback` with `-UpgradeFromMsiPath` to force an upgrade failure after old-product removal and
  verify restoration of its registration, binaries, and saved data. `-VerifyUninstallRollback` checks that a failed
  uninstall also preserves the startup Run entry and scheduled task. `-ResultsRoot` redirects evidence output.
  `-VerifyCleanupSafety` rejects broad, unowned, and redirected data folders before clean uninstall.
- `test-msi-option-matrix.ps1`: exercises all eight desktop shortcut, Start menu shortcut, and CLI `PATH` combinations
  against an MSI on its native x64 or ARM64 runner, including both data-preserving and clean uninstall behavior,
  same-version replacement rejection, and preservation of another copy's startup registrations.
- `new-msi-same-version-probe.ps1`: create a test-only package with new ProductCode and PackageCode values while keeping
  the version unchanged. The smoke test verifies it is rejected alongside the installed product. Never distribute it.
- `new-msi-rollback-probe.ps1`: create a new test-only MSI copy with an intentional failure inside an upgrade
  or uninstall transaction (`-Operation Upgrade|Uninstall`). It refuses to overwrite the source or an existing output.
  Never distribute the probe as a release.
- `prepare-msi-sandbox.ps1`: prepare x64 installers and scripts for Windows Sandbox, with networking and device
  redirection disabled, read-only input mappings, and a dedicated writable results folder.
  Supply `-InstallMsiPath` and an older `-UpgradeFromMsiPath`. Open the generated `AudioPilot-validation.wsb` after
  Sandbox is installed and Windows has restarted; inspect `results/result.json` and `results/validation.log` afterward.
  The guest runs the eight option combinations, repair, upgrade and uninstall rollback, downgrade rejection,
  and uninstall checks.
  Preparation alone does not execute installations.

## Website

- `build-website.ps1` renders the home, setup and privacy pages for each language using published release metadata.
  See [website/README.md](../website/README.md) for preview and deployment instructions.
- `tests/test-website.ps1` checks language links, script-free pages, downloads, assets and unsafe output paths.
- `pages-recovery.mjs`: request at most one fresh website run after a confirmed Pages backend failure.
  Run its HTTP-isolated checks with `node --test scripts/tests/pages-recovery.test.mjs`.

## Updater Tooling

Updater tooling is optional. Start with [the updater guide](../AudioPilot.Updater/README.md),
[design and validation](../docs/UPDATER_DESIGN.md), or [normal-app pilot packaging](../docs/UPDATE_PILOT.md).

- `new-update-pilot-policy.ps1` and `build-updater-packages.ps1`: create an isolated, self-signed pilot.
  `prepare-update-pilot-sandbox.ps1` prepares its normal-app MSI/portable acceptance checks.
- `new-update-bootstrap-policy.ps1`: create a stable updater bootstrap policy used by the shared
  `build-updater-packages.ps1 -Bootstrap` path. See
  [stable package approval](../docs/UPDATE_STABLE.md#authority-and-package-approval). New policies default to public
  access disabled; production policies require the explicit build opt-in. Packaging does not approve packages or
  publish a feed. Initial portable ZIPs and updater payload ZIPs have separate layouts and filenames; use the receipt
  to distinguish them.
- `publish-update-pilot.ps1`: hold the staging publication lease across checkpoint adoption, signing and upload.
  Published candidate versions and approved package hashes are immutable.
- `publish-update-staging.ps1`: manage authority status, encrypted backup/restore, root rotation and catalog approval.
  `renew-update-staging.ps1` renews metadata or checks expiry; `-RenewBeforeHours 18` skips fresh online metadata.
  `report-update-staging-health.ps1` maintains failure alerts and an optional independent heartbeat.
  `invoke-stable-maintenance-fallback.ps1` checks for missed stable maintenance. Only `-Dispatch` can request a run on main.
  See [trust operations](../docs/UPDATE_STAGING.md) for offline custody and protected Actions setup; Actions receives
  only snapshot and timestamp keys.
- `build-tuf-bridge.ps1`: verify and cross-build the maintained TUF client. Stable builds omit the test repository
  generator unless `-SandboxAcceptance` is explicitly selected. `build-portable-launcher.ps1` compiles the
  native GUI and CLI portable launchers (with `-RunTests` for host-compatible native junction/policy checks).
  For staging, `sign-update-artifacts.ps1` and `sign-update-payload.ps1` sign first-party files and write the signed
  full-payload manifest (`AudioPilot.payload-manifest.json` + `.sig.json`) before packaging;
  `approve-update-package.ps1` checks final packages and verifies the signed payload manifest.
- `publish-github-update-staging.ps1`: publish public metadata and immutable packages to the separate staging feed,
  with the timestamp last. `attach-update-staging-feed.ps1` verifies and attaches that archive to the static website
  when `UPDATE_STAGING_PAGES_ENABLED=true` and a pinned root hash are configured. `plan-update-feed-cleanup.ps1`
  computes bounded retention plans for superseded staging/stable feed releases.
- `download-signed-release.ps1`: accept only a draft whose checksum file was explicitly approved and whose tag
  identifies the tested source. `package-release.ps1 -SignedBuildRoot` requires `-PublisherVerifier` and verifies
  signed bootstrap downloads during staging. Release Artifacts validates those bytes, runs the existing installer
  scenarios, and attests them before publication. Runs without signed input remain validation-only; published
  application assets are not overwritten.

The [validation table](../docs/UPDATER_DESIGN.md#validation) lists the focused Sandbox drivers (`prepare-update-sandbox.ps1`,
`prepare-update-lifecycle-sandbox.ps1`, `prepare-update-deployment-sandbox.ps1`, `prepare-update-signing-sandbox.ps1`,
`prepare-update-staging-sandbox.ps1`, `prepare-update-ui-sandbox.ps1`, and `prepare-update-pilot-sandbox.ps1`), including
lifecycle, interruption, rollback, signing, UI and HTTPS checks. Preparation alone does not run installations. Staging remains
separate from the enabled stable channel; both require one Update and restart approval for an uninterrupted flow.

## Maintenance And Helper Tests

- `clean-artifacts.ps1` removes files and folders under `artifacts/`, including current release builds
  and review kits. It does not check their age. Preview with `-WhatIf` and move anything you want to
  keep outside that directory first. Cached tools are preserved unless you pass `-IncludeTools`.
- `update-app-icon.ps1`: regenerate `AudioPilot/Images/audiopilot.ico` from source artwork.
- `lib/`: shared helper code for scripts; not intended as a direct command surface.
- `tests/test-msi-helpers.ps1`: create a small test database without installing anything and check query results and
  immediate file-lock release, including missing-table queries. Pass `-InstallerPath` with an MSI matching the host
  architecture to check option defaults, saved unchecked values, explicit overrides, cleanup ordering, and same-version
  detection in safe Windows Installer sessions. This does not install the package or open its dialogs.
- `tests/test-validation.ps1`: check local/PR formatting selection, failure propagation, optional test suites, and
  coverage enforcement using disposable fixtures.
