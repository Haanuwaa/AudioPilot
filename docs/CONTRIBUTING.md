# Contributing

Thanks for contributing to AudioPilot.

This guide keeps changes predictable, reviewable, and easy to validate. Use [DEVELOPER_GUIDE.md](DEVELOPER_GUIDE.md) for
architecture details and [DOCS_STYLE_GUIDE.md](DOCS_STYLE_GUIDE.md) for documentation standards.

## Translations

See the [translation guide](TRANSLATIONS.md) for resource locations, placeholder rules, adding a language and
running the same text checks as CI without building AudioPilot.

## Development Setup

1. Install the .NET 11 SDK selected by `global.json` and PowerShell 7 (`pwsh`).
   Full local validation (`scripts/validate-all.ps1`, workflow linting via `scripts/validate-workflows.ps1`, and TUF
   updater builds) also requires the Go toolchain version pinned in `AudioPilot.Updater/TufBridge/.go-version`.
2. Fork and clone the repository.
3. Create a feature branch from `main`.
4. Run the default local loop:

   ```powershell
   pwsh ./scripts/validate-all.ps1 -Quick
   ```

This development check runs explicitly pure tests and scoped formatting without requiring a running AudioPilot to
close. For UI/native changes and before a PR, use the complete checks below. A repository-launched app still locks its
own build output; use another configuration or close it before rebuilding that output.

### Optional Installer Tooling

If you want to open and edit `AudioPilot.Installer/AudioPilot.Installer.wixproj` inside Visual Studio, install FireGiant
HeatWave for your Visual Studio version.

This is optional IDE integration only. Normal app build/test workflows and command-line MSI builds do not require
HeatWave.

MSI builds require Visual Studio C++ build tools with the Windows SDK and MSVC libraries for the target architecture
(x86, x64, or ARM64). The installer uses a small native DLL with a static runtime for path and startup ownership checks.
Regular .NET application builds and tests do not need the C++ tools.

## Recommended Workflow

1. Open an issue, or comment on an existing issue, before large changes.
2. Keep each PR scoped to one feature, fix, or cleanup topic.
3. Write commit messages that explain intent, not just the file touched.
4. Update docs in the same PR when behavior, commands, or user workflows change.

## Required Checks Before A PR

Run these locally:

```powershell
pwsh ./scripts/build.ps1
pwsh ./scripts/run-tests.ps1 -Category unit -NoBuild -NoRestore
pwsh ./scripts/validate-format.ps1 -Action check -Configuration Release
./scripts/validate-line-endings.ps1
./scripts/validate-test-isolation.ps1
./scripts/validate-release-gate-policy.ps1
./scripts/validate-doc-links.ps1
```

If you want the aggregate local pre-PR flow, use:

```powershell
pwsh ./scripts/validate-all.ps1
```

For website, browser extension or Stream Deck changes, install Node.js 24 LTS and run
`pwsh ./scripts/validate-web.ps1`. This checks the website build, JavaScript syntax,
navigation, Pages recovery, extension and plugin behavior with local fixtures. Add `-IncludeWeb`
to either quick or full validation to run these checks before the .NET build.
The default .NET checks do not require Node.js.

## Test Categories

- `pure`: parser, validation, and matching fixtures that can run alongside AudioPilot.
- `unit`: complete unit suite, including native hooks and shared resources; close AudioPilot first.
- `integration`: hardware-aware or broader workflow coverage.
- `visual`: manual-only visible WPF tests for window presentation and tray activation.
- `stress`: churn-oriented reliability coverage.
- `hardware-soak`: strict real-device switching and WASAPI session lifecycle soak; all four configured endpoint IDs are
  required.
- `full`: aggregate suite used for broader validation and release-oriented work.

Useful commands:

```powershell
pwsh ./scripts/run-tests.ps1 -Category integration
pwsh ./scripts/run-tests.ps1 -Category visual -AllowDesktopInteraction
pwsh ./scripts/run-tests.ps1 -Category stress
pwsh ./scripts/run-tests.ps1 -Category full
pwsh ./scripts/validate-all.ps1 -IncludeIntegration -IncludeStress -Coverage
```

For a focused unit check, select a test class directly:

```powershell
dotnet test --project AudioPilot.Tests/AudioPilot.Tests.csproj -c Release --filter-class "*OverlayServiceTests"
```

Use the category runner for integration and stress runs; an xUnit trait filter selects tests but does not enable their
environment opt-ins. Do not combine `--filter-query` with simple class, method, or trait filters.

The scripts clear inherited desktop and audio permissions for ordinary runs. `full`, `integration`, and
`validate-all.ps1 -IncludeIntegration` do not enable tests that mute devices or start real audio sessions.
To run those checks on a dedicated test system, use `-Category integration -AllowHardwareAudio`. The release workflow
opts in on its disposable runner.

`-Category visual -AllowDesktopInteraction` enables `AUDIOPILOT_RUN_INTEGRATION=1`, `AUDIOPILOT_RUN_VISUAL_WPF=1`, and
`AUDIOPILOT_TEST_SHOW_WINDOWS=1`. These tests can show windows, popups, tray menus, and change focus.
An offscreen parent does not keep a WPF popup offscreen, so popup tests belong in this category too.

The visual suite asserts native window state, geometry, focus traversal, popup lifetime, and tray behavior. It does not
compare screenshots or certify appearance at every display scale. Monitor tests use the displays currently connected;
a pass on one monitor does not establish mixed-DPI behavior. Check theme changes, keyboard scrolling, long labels, and
window restoration on the display configurations relevant to a change. The visual suite is excluded from both `full`
and the hosted release gate, so run it separately for UI changes.

Popup assertions should inspect `Popup.IsOpen` before calling `InfoPopupService.IsActiveFor`: that accessor can itself
close an invalid popup and would mask a missing visibility or lifetime event handler.

`-Category hardware-soak -AllowHardwareAudio` enables strict hardware enforcement and requires all four
`AUDIOPILOT_TEST_*_DEVICE_A/B` variables. Broad review or validation requests do not imply permission to run either
interactive suite on an occupied desktop.

Plain `dotnet test` is now unit-oriented by default:

- real audio tests discovery-skip unless both `AUDIOPILOT_RUN_INTEGRATION=1` and `AUDIOPILOT_RUN_AUDIO_HARDWARE=1` are
  set; stress tests require `AUDIOPILOT_RUN_STRESS=1`,
- visible WPF tests require `AUDIOPILOT_RUN_INTEGRATION=1`, `AUDIOPILOT_RUN_VISUAL_WPF=1`, and
  `AUDIOPILOT_TEST_SHOW_WINDOWS=1`,
- the default repo scripts and CI also exclude those categories explicitly,
- this keeps hardware-sensitive and visible-window integration tests out of the normal local and PR loop.

If you intentionally want the real visible WPF window tests, opt in explicitly:

```powershell
pwsh ./scripts/run-tests.ps1 -Category visual -AllowDesktopInteraction
```

Default GitHub Actions CI in `.github/workflows/ci.yml` stays unit-oriented:

- pull requests, pushes to `main`, and manual dispatches run the unit-oriented test pass with coverage collection and
  policy enforcement (`validate-coverage.ps1`), without setting `AUDIOPILOT_RUN_INTEGRATION` or
  `AUDIOPILOT_RUN_STRESS`,
- a separate self-contained x86 pass checks native interop and hotkey hosting, which an x64 test process cannot
  validate,
- manual runs execute unit tests and the full formatting check,
- stress and integration suites are reserved for explicit local runs and the separate release workflow.

Practical implication: adding or expanding stress coverage does not change default PR CI behavior unless the workflow
itself is updated.

Use the pure category for checks while AudioPilot is running. Direct `dotnet test` and Visual Studio do not enforce
the scripts' running-app guard, so invoking them directly does not make native hotkey or shared-resource tests safe
to run alongside the app. The complete unit suite uses the same process-isolation requirement as integration tests.

When starting the UI while another instance is running, the new process only forwards a Show request to the existing
instance and exits; it does not create a second full application instance. Windows cannot overwrite an executable
while that exact build output is running, so exit a repository-launched instance before rebuilding the same
configuration. Prefer Debug for Visual Studio development launches and reserve Release for release validation and
packaging.

Before a UI release, exercise the tray menu at 100%, 125%, 150%, and 200% display scaling. Verify mouse hover, keyboard
navigation, theme changes, and changing display scale while AudioPilot is already running; WPF popups use
their own native window and can expose DPI defects that do not appear in the main window.

To explicitly stop the UI before a test run:

```powershell
pwsh ./scripts/run-tests.ps1 -Category unit -StopRunningUi
```

## Script Reference

- `scripts/build.ps1`: restore and build the solution.
- `scripts/run-tests.ps1`: run unit, integration, visual, stress, hardware-soak, or full suites, with optional
  coverage. Visible UI requires `-AllowDesktopInteraction`; real audio requires `-AllowHardwareAudio`.
- `scripts/validate-format.ps1`: run formatter checks or fixes against the SDK-style project solution filter. Use
  `-ChangedOnly` for staged, unstaged, and untracked C# files locally, or changes against the pull-request base in CI.
- `scripts/validate-line-endings.ps1`: verify tracked and untracked text files follow `.gitattributes`; pass `-Fix` to
  normalize violations without changing file encoding.
- `scripts/validate-doc-links.ps1`: verify markdown links across repo docs.
- `scripts/validate-test-isolation.ps1`: audit recognized shared-state mutations for both a declared collection with
  `DisableParallelization = true` and cleanup. Helpers and partial test classes are included. Local runs report findings;
  CI runs with `-Strict`. Run `-SelfTest` to verify the audit fixtures. This source scan supplements review; it does not
  prove that every mutation is restored on every execution path.
- `scripts/validate-release-gate-policy.ps1`: verify the required release gates, immutable external-action SHAs,
  environment-mediated command inputs, and least-privilege workflow permissions.
- `scripts/validate-release-hardware.ps1`: verify `AUDIOPILOT_TEST_*` values resolve to exact endpoint IDs on the
  current runner.
- `scripts/benchmark-readytorun.ps1`: measure ReadyToRun publish size and repeated startup-to-window deltas.
- `scripts/validate-all.ps1`: build once, run unit tests and script checks, and validate formatting/docs.
  `-IncludeIntegration` and `-IncludeStress` add isolated suites; `-Coverage` also enforces the unit coverage baseline.
- `scripts/publish-release-profiles.ps1`: restore and publish all release profiles while intentionally skipping
  `FolderProfile`.
- `scripts/build-local-release-artifacts.ps1`: build local release ZIP/MSI artifacts and run release integrity
  validation.
- `scripts/package-release.ps1`: create packaged release artifacts, MSI staging, winget manifests, checksums, and a
  manifest.
- `scripts/validate-release-integrity.ps1`: validate release ZIPs, MSI installers, winget manifests, checksums, and
  manifest entries.
- `scripts/validate-winget-manifests.ps1`: validate generated winget YAML against the expected MSI-only release shape.
- `scripts/release-body.ps1`: generate release notes from packaged release metadata; use `-ChecksumTable` to render
  markdown checksum rows.

Shared release-script helpers live under `scripts/lib/`; they are implementation details for packaging and validation
scripts rather than standalone commands.

See [scripts/README.md](../scripts/README.md) for the complete script reference. Editor task files under `.vscode/` are
local and are not shipped with the repository.

## Pull Request Expectations

- Explain what changed and why.
- Include the validation commands you ran.
- Attach screenshots or GIFs for UI changes when possible.
- Call out tradeoffs, limitations, or behavior changes explicitly.
- Link related issues.

## Code Expectations

- Follow the existing structure, naming, and layering.
- Prefer root-cause fixes over short-lived workarounds.
- Avoid broad refactors in feature or bug-fix PRs unless the scope requires them.
- Preserve existing behavior unless the change is intentionally behavioral.

### Performance And Reliability Guardrails

- Preserve event coalescing in high-churn paths such as hotplug, session-created, and refresh loops.
- Prefer centralized timing and cadence constants in `AppConstants` over ad-hoc delays.
- For high-frequency diagnostics, prefer sampled or windowed summaries over per-item logging.

## Documentation Expectations

Use [DOCS_STYLE_GUIDE.md](DOCS_STYLE_GUIDE.md) as the source of truth.

Docs updates are required in the same PR when you change:

- command behavior, flags, exit codes, or JSON output shape,
- startup, tray, or minimize behavior,
- switch recovery, retry, debounce, or resume handling,
- hotplug refresh or mixer refresh behavior,
- cache or snapshot fast-path behavior,
- interop conventions or lifetime rules,
- settings keys or defaults.

Keep these ownership boundaries intact:

- `README.md`: landing page and high-level orientation.
- `docs/USER_GUIDE.md`: user workflows and troubleshooting.
- `docs/CLI.md`: detailed CLI reference.
- `docs/DEVELOPER_GUIDE.md`: architecture and implementation guidance.

## Testing Expectations

- Add or update tests when behavior changes.
- Keep tests focused and deterministic.
- Do not mix unrelated test refactors into the same PR.
- When you change logging patterns, keep at least one focused real log-file assertion where practical.

For intermittent test-host crashes or hangs, enable the test-only diagnostic extensions from PowerShell:

```powershell
./scripts/run-tests.ps1 -Category unit -Coverage -DotnetTestArgs @('--crashdump', '--hangdump', '--hangdump-timeout', '2m')
```

The crash collector records a dump and the active-test sequence when the worker process crashes, including under
coverage.
The hang timeout measures inactivity; increase it for deliberately long integration or hardware scenarios.
Diagnostic files stay under the selected category's results directory. Memory dumps can contain process data, so inspect
them before sharing. CI and release workflows upload selected test reports and sequence logs only.
Each invocation uses its own results directory. Automatic retention preserves failed or unfinished runs and directories
containing dumps or crash sequences; remove obsolete diagnostic evidence explicitly.
See Microsoft's
[test-platform dump documentation](https://learn.microsoft.com/en-us/dotnet/core/testing/microsoft-testing-platform-crash-hang-dumps).

WPF tests should normally use the shared STA dispatcher. Tests that require a fresh STA thread must shut down any
dispatcher
on its owning thread before exiting; `TestExecutionGuards.RunIsolatedSta` owns that cleanup, including when an assertion
fails.

## Coverage Policy

Coverage policy is defined in `.github/quality/coverage-policy.json`.

CI enforces both rules:

- coverage must stay above `minimumCoveragePercent`,
- once coverage reaches `nextTargetPercent`, CI fails until the policy file is ratcheted in the same PR.
- `scripts/validate-coverage.ps1` is the single local/CI implementation of that calculation and counts each production
  source line once,
- generated XAML/build output is excluded through `.github/quality/coverage.settings.xml`; async state machines and
  other compiler-generated user code remain included.

Keep unit, integration, and stress coverage runs separated. The known hardware-sensitive stress combination can still
trigger CLR abort `0x80131506` if those categories are forced through one combined coverage collection session.

Every scripted category writes an xUnit TRX report under `artifacts/testresults/<category>/<run-id>`. Coverage runs use
`artifacts/testresults/coverage/<category>/<run-id>`; focused runs have a separate `focused/<category>` scope.
Each scope's `latest.json` identifies its latest completed invocation. Retention keeps the ten most recent successful
runs while preserving failure and crash evidence. See the [test-runner reference](../scripts/README.md#daily-development)
for exact result selection and cleanup rules.

CI enforces and uploads the unit coverage report on both pull requests and pushes to `main`. `validate-coverage.ps1`
validates a complete unit run (pass `-CoverageRoot` to point at a specific unit run directory). Scripted runs reject
zero executed tests and categories in which every test is skipped.

## Release Trust Posture

- The stable build requires Microsoft Artifact Signing, a trusted certificate chain, a timestamp and a matching
  signing profile. Portable payload manifests have a separate signing key.
- Development builds without an embedded update policy retain manual installation. Use the
  [updater guide](../AudioPilot.Updater/README.md) for isolated validation and [stable operations](UPDATE_STABLE.md)
  for production packages, trust pins and immutable versions.
- If you modify packaging or release automation, preserve checksum generation, release manifest, SBOM, provenance, and
  validation behavior.

## Communication

Be respectful and constructive in issues and reviews. The project optimizes for clarity, maintainability, and reliable
behavior.

Use [../CODE_OF_CONDUCT.md](../CODE_OF_CONDUCT.md) for the baseline community expectations.

## Related Docs

- User guide: [USER_GUIDE.md](USER_GUIDE.md)
- Developer guide: [DEVELOPER_GUIDE.md](DEVELOPER_GUIDE.md)
- Docs style guide: [DOCS_STYLE_GUIDE.md](DOCS_STYLE_GUIDE.md)
- Releasing: [RELEASING.md](RELEASING.md)
