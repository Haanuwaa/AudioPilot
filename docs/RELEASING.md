# Releasing

This guide describes how to ship a new AudioPilot release.

Use this page for maintainer release work. Use [CONTRIBUTING.md](CONTRIBUTING.md) for normal development workflow and
[CHANGELOG.md](CHANGELOG.md) for release-facing change notes.

## Versioning

- Follow Semantic Versioning.
- Update `AudioPilotVersion` in `Version.props` before release.
- Compare the settings contract with the last distributed binaries, including builds with the same product version.
  Follow [Settings Schema Evolution](DEVELOPER_GUIDE.md#settings-schema-evolution) and retain released fixtures.
  Test both directions on disposable copies. Verify what the older reader would execute as well as what it saves.
  In particular, a volume ceiling must never become an instruction to raise the volume.
- Keep the version and release date in [CHANGELOG.md](CHANGELOG.md) aligned with `Version.props`.
  The 1.0.0 entry introduces AudioPilot and documents its initial feature set.

## Pre-Release Checklist

1. Confirm all release-targeted work is merged.
2. Update the version's entry in [CHANGELOG.md](CHANGELOG.md) when preparing a new release.
3. Add an `Unreleased` section when there are changes to list.
4. Run local validation:

   ```powershell
   pwsh ./scripts/validate-all.ps1 -IncludeIntegration -IncludeStress -Coverage
   $markdownFiles = @(git ls-files '*.md')
   npx --yes --ignore-scripts markdownlint-cli2@0.25.0 --no-modules @markdownFiles
   ./scripts/build-local-release-artifacts.ps1 -Clean
   ```

   Run the opt-in hardware tests on a dedicated system. A default integration run can skip live audio.
   Use an interactive test desktop for the visual suite. Compare installer hashes with the exact artifacts
   used for sandbox validation, including after any rebuild.

5. Ensure CI is green for the exact release commit before publishing the draft.
6. Complete a privacy and logging review so default logs remain useful without exposing unnecessary sensitive
   identifiers.
7. Check the [GitHub REST API version schedule](https://docs.github.com/en/rest/about-the-rest-api/api-versions).
   Exercise release discovery and asset downloads with a supported replacement before support for
   `GitHubReleaseService`'s pinned `2022-11-28` version ends on March 10, 2028.

## Docs Consistency Check

Before tagging:

- `README.md`, `docs/USER_GUIDE.md`, and `docs/CLI.md` should not contradict one another.
- Detailed command, JSON, and exit-code behavior belongs only in [CLI.md](CLI.md).
- Contributor and maintainer workflow docs should still match the real script names and workflow names.
- Review [THIRD-PARTY-NOTICES.txt](../THIRD-PARTY-NOTICES.txt) whenever a shipped dependency or runtime changes. Keep
  the component versions, copyright/license texts, and upstream notices aligned with the restored packages.
- The notice includes WiX UI/Util installer components and exact upstream source links. App and CLI dependency coverage
  is checked against their lock files; release ZIP validation requires nonempty `licenses/LICENSE` and
  `licenses/THIRD-PARTY-NOTICES.txt` files.

## Package Validation

Build from a Git checkout. A source copy inside an ignored directory can inherit the parent commit
without exposing any build inputs. The validator rejects this case.

All six portable profiles require payload validation and a sibling `.payload.json` manifest. Publishing generates
these manifests. ZIP validation checks the extracted
payload against the expected commit, architecture, deployment mode, runtime configuration, and dependency files.

The SPDX 3.0.1 JSON-LD SBOM derives runtime dependencies from published `.deps.json` files, including bundled runtime
packs. Lifecycle-scoped relationships distinguish runtime, build, and test dependencies; artifact hashes use SHA-256.
Release CI runs `scripts/validate-release-schemas.py` against pinned official JSON Schema and SHACL resources before
attestation. Validation resolves the pinned context locally and disables remote context loading and ontology imports.
The signing action uses its generic predicate path with the standard `https://spdx.dev/Document/v3` type, preserving
the full JSON-LD document. Verify SBOM attestations with `gh attestation verify --predicate-type https://spdx.dev/Document/v3`.
The direct Python pins are listed in `.github/quality/sbom-requirements.txt` and monitored weekly by Dependabot.
Release CI uses CPython 3.14 on Windows x64 and installs the wheels in `sbom-requirements.lock.txt` with SHA-256
checking in a fresh virtual environment. When updating a direct pin, use the same Python and architecture to run
`python -m pip install --dry-run --ignore-installed --only-binary=:all: --report report.json -r .github/quality/sbom-requirements.txt`.
Update the full lock with the resolved versions and wheel digests, then validate sample metadata in the locked environment.

Integrity validation expects the current commit and clean source provenance by default. To validate a bundle
from another commit, pass `-ExpectedCommit <commit>`. Use `-AllowDirtySource` only for a local review bundle.

## Coverage Policy

- CI coverage policy is defined in `.github/quality/coverage-policy.json`.
- Coverage must stay above `minimumCoveragePercent`.
- Once measured coverage reaches or exceeds `nextTargetPercent`, CI fails until the policy file is ratcheted in the
  same PR.
- On a release milestone, raise `minimumCoveragePercent` toward `nextTargetPercent` and set the next target.
- Keep the policy update in the same PR as the coverage ratchet.
- Keep unit, integration, and stress coverage runs separated. Do not collapse them into one collector session; the known
  hardware-plus-stress combination can trigger CLR abort `0x80131506` under combined coverage collection.

CI uploads `artifacts/testresults/coverage` on pull requests, pushes to `main`, and manual dispatches for diagnostics
and trend review. Each category contains separate invocation directories. The gate uses the exact full unit-run
directory returned by `-ResultPathFile`; local validation without an explicit directory follows
`artifacts/testresults/coverage/unit/latest.json` and rejects an unsuccessful or incomplete report. See the
[test-runner reference](../scripts/README.md#daily-development).

## Release Gate In CI

Normal `CI` and release automation do different things:

- `.github/workflows/ci.yml` stays unit-oriented and does not set `AUDIOPILOT_RUN_INTEGRATION` or
  `AUDIOPILOT_RUN_STRESS`,
- `.github/workflows/release-artifacts.yml` splits unit, integration, and stress into separate jobs gating publication,
- the dedicated stress job enables `AUDIOPILOT_RUN_STRESS=1`,
- the integration job explicitly opts into real audio with `-AllowHardwareAudio` on its disposable runner; tests skip
  when their required endpoints are unavailable,
- the small set of visible WPF window tests remains manual-only because release automation does not set
  `AUDIOPILOT_RUN_VISUAL_WPF=1`.

After local validation, main CI and explicitly dispatched release validation for the same commit can run concurrently.
Wait for `CI`, `Dependency Scan` and the validation-only release run before requesting signed-draft promotion. Verify
the uploaded assets and provenance first. The approved promotion reruns the release gates and publishes automatically
after they pass; it does not wait for another manual Publish click.

Each self-contained profile is published and packaged into its MSI in one architecture-specific job. Framework-dependent
profiles and synthetic upgrade-baseline MSIs build independently. Installer verification waits for both MSI builds,
then runs the existing upgrade, rollback, and option-matrix scenarios on disposable runners, including native ARM64.
For versions after 1.0.0, installer verification also requires the most recent lower stable release's matching MSI.
Discovery, download and SHA-256 comparison against GitHub's asset digest must succeed before installing that baseline.
For 1.0.0, use the synthetic baseline for upgrade tests.
Actions retains the temporary test MSI and synthetic upgrade baseline for one day. If either has
expired, rerun the build jobs along with installer verification.

The x64 release gate runs the Quick Mixer window construction and theme probe. Read the integration summary for
passed, failed and unexecuted tests. Attach hardware results for the same commit separately, including Windows build,
architecture, device availability, timeouts and skips. Record any remaining accessibility or soak coverage gaps.

Package preparation and schema validation run alongside installer verification after all publish and MSI builds finish.
The final publication job still depends on every test and build gate. It downloads the prepared artifact and verifies
its final signed bytes and source commit before attestation and publication. Release ZIP and MSI compression are unchanged;
only the temporary upgrade baseline uses uncompressed cabinets.

For post-build verification, download the `audio-pilot-release-metadata` artifact from the successful release run into
the same directory as the nine public ZIP/MSI downloads. It contains the checksums, release manifest, SBOM, provenance,
and winget manifests needed by `validate-release-integrity.ps1`, avoiding a second download of the binaries from the
complete `audio-pilot-release-artifacts` CI bundle.

If you intentionally need the visible WPF checks during local release prep, use:

```powershell
pwsh ./scripts/run-tests.ps1 -Category visual -AllowDesktopInteraction
```

That path is manual-only and intentionally enables visible test windows for the dedicated WPF shell checks.

The `Release Artifacts` workflow runs the broader gate before publishing:

```powershell
pwsh ./scripts/run-tests.ps1 -Category unit
pwsh ./scripts/run-tests.ps1 -Category integration -AllowHardwareAudio
pwsh ./scripts/run-tests.ps1 -Category stress
```

Plain `dotnet test --project AudioPilot.Tests/AudioPilot.Tests.csproj` skips integration and stress tests
unless explicitly enabled.

Required integration device variables:

- `AUDIOPILOT_TEST_OUTPUT_DEVICE_A`
- `AUDIOPILOT_TEST_OUTPUT_DEVICE_B`
- `AUDIOPILOT_TEST_INPUT_DEVICE_A`
- `AUDIOPILOT_TEST_INPUT_DEVICE_B`

These values must be exact Core Audio endpoint IDs from the self-hosted Windows runner, not friendly names.

Tag behavior:

- GitHub-hosted `windows-latest` runs remain valid for release automation, but hardware validation is advisory only when
  no dedicated hardware runner or device-id secrets are available,
- when the required device secrets are present and preflight succeeds, the integration gate is enabled,
- when secrets are missing or preflight fails on a GitHub-hosted runner, the workflow warns and continues with
  software-only validation,
- for strict hardware enforcement, run the workflow on a self-hosted Windows runner with the required device
  configuration.

## Disposable Installer Validation

Before shipping installer changes, exercise installation and repair, all eight shortcut/CLI PATH combinations,
upgrade and forced-failure rollback, failed-uninstall rollback, downgrade rejection, normal uninstall, and explicit
saved-data removal.
Use a disposable Windows system. Smoke tests refuse an existing installation or startup Run entry and require
fresh install and data directories. The installer still uses `%LOCALAPPDATA%\AudioPilot` with a custom `-DataRoot`.
Only an installer ownership marker may remain in the data directories between cases. Clean-uninstall checks
also require an empty or absent `%TEMP%\AudioPilot.Diagnostics` directory. If a safety check fails, use a fresh
guest and keep the original files for inspection.

With Windows Sandbox installed and its required restart complete, prepare a bundle using a current x86 or x64 MSI
and an older baseline of the same architecture:

```powershell
./scripts/prepare-msi-sandbox.ps1 -InstallMsiPath <current-x64.msi> -UpgradeFromMsiPath <older-x64.msi>
```

Open the generated `AudioPilot-validation.wsb`. The guest runs the checks automatically and writes
`results/result.json`, `results/validation.log`, and individual MSI logs alongside the configuration.
Inputs are read-only, networking and device redirection are disabled, and only the dedicated results folder is writable
from the guest.
Wait for the final status in `results/result.json` before treating the run as complete. Some Windows Sandbox builds
can spend about two minutes per package in Windows Installer policy verification, even with networking enabled.
Compare the timestamps around `SOFTWARE RESTRICTION POLICY` in the install and repair logs. If the delay is there,
compare the same signed MSI on a full Windows test system before changing the installer. A Sandbox trace showed
two one-minute waits in the Defender client while its service was stopped. Keep security checks enabled.
See [Windows Sandbox issue 68](https://github.com/microsoft/Windows-Sandbox/issues/68).

For a slow repair with a short policy check, time `InstallValidate` and `InstallFinalize` separately using
successive `Doing action:` timestamps in `repair-current.log`. The policy check can fall inside `InstallFinalize`,
so avoid counting it twice. Repeat the same repair after first sign-in activity settles, recreating the same
missing files in the disposable installation. A gap between log messages alone cannot identify the cause.

The forced-rollback scenario modifies a separate test-only MSI copy to fail after removal of the old product inside the
transaction.
It checks the intended failure, restored product registration and binary hashes, and preserved saved data before
attempting the normal upgrade.
Never distribute this probe as a release artifact. CI requests the same scenario with
`test-msi-smoke.ps1 -VerifyUpgradeRollback`.

`-VerifyUninstallRollback` installs a separate probe that fails during uninstall, then verifies restored product
registration and binaries, saved data, and both startup mechanisms (Run entry and scheduled task). A subsequent normal
uninstall must remove both startup registrations. The option matrix includes this scenario in its all-options case.
Startup cleanup runs only after `InstallFinalize` succeeds, so a rolled-back uninstall leaves registration intact.
It removes a Run value or scheduled task only when its executable belongs to the copy being uninstalled.
Clean uninstall requires a dedicated data folder with an installer ownership marker and refuses broad paths or
directory links. Normal uninstall preserves data when ownership cannot be established.
Custom data folders must be empty or already carry a valid ownership marker. The installer can adopt the
standard `%APPDATA%\AudioPilot` folder even when it contains data.

Release CI runs installer smoke tests on native x64 and ARM64 runners, plus x86 under Windows emulation.
The option matrix also rejects a different
ProductCode at the same version, preserving the installed copy. The maintenance wizard offers removal. The smoke
test invokes Windows Installer repair directly with `msiexec /fomus` on the original product code.
Once distributed, keep release binaries immutable and increment the version for replacement installers.
Before distribution, uninstall an existing same-version copy to test a rebuilt package.
Use separate data folders for test builds. If you roll back, restore the matching settings backup while
AudioPilot is closed. A build that predates routine volume limits can interpret a ceiling as an exact target.

## Hardware Runner Setup

Configure the required device IDs as repository secrets in GitHub Actions.

The `release-gate-integration-tests` job currently uses `windows-latest`.
To enforce hardware validation, change that job's `runs-on` value in
`.github/workflows/release-artifacts.yml` to the labels of your self-hosted
Windows hardware runner and configure the required device-id secrets.
Adding secrets alone does not change runner selection. On a self-hosted
runner, the existing gate enables strict hardware enforcement.

Name note:

- validation commands use the `AudioPilot.CliHost` source project,
- the shipped executable inside release artifacts is always `AudioPilot.Cli.exe`.

Validate the configured IDs locally or on the runner with:

```powershell
pwsh ./scripts/validate-release-hardware.ps1 -Configuration Release
```

If you need to refresh the IDs on the runner:

```powershell
dotnet run --project AudioPilot.CliHost/AudioPilot.CliHost.csproj -c Release -- devices list output --json
dotnet run --project AudioPilot.CliHost/AudioPilot.CliHost.csproj -c Release -- devices list input --json

# After choosing an exact id, verify it resolves cleanly:
dotnet run --project AudioPilot.CliHost/AudioPilot.CliHost.csproj -c Release -- devices get output "<endpoint-id>" --json
dotnet run --project AudioPilot.CliHost/AudioPilot.CliHost.csproj -c Release -- devices get input "<endpoint-id>" --json
```

Use the `id` values from those commands, not the friendly `name` values.

Run the NAudio/Core Audio hardware suites after configuring the endpoint IDs:

```powershell
./scripts/run-tests.ps1 -Category integration -AllowHardwareAudio

# Rapidly switches configured defaults, then creates and tears down real silent WASAPI
# sessions across every active output while scanning endpoints and sessions.
# Defaults to 30 minutes; accepted range is 1-120.
$env:AUDIOPILOT_HARDWARE_SOAK_MINUTES = "30"
./scripts/run-tests.ps1 -Category hardware-soak -AllowHardwareAudio
```

Direct endpoint-test certification also accepts these optional endpoint IDs:

```powershell
$env:AUDIOPILOT_TEST_OUTPUT_DEVICE_ID = "non-default-render-endpoint-id"
$env:AUDIOPILOT_TEST_INPUT_DEVICE_ID = "capture-endpoint-id"
# Optional and intended for a headphone output to avoid feedback:
$env:AUDIOPILOT_TEST_MONITOR_DEVICE_ID = "monitor-render-endpoint-id"
./scripts/run-tests.ps1 -Category hardware-soak -AllowHardwareAudio
```

The direct-output check verifies that the Windows multimedia default does not change. The microphone check verifies real
packet metering and, only when the optional monitor endpoint is supplied, bounded live-monitor startup and
teardown. Use headphones for the monitor endpoint.

The integration suite validates managed endpoint notifications and real session-wrapper callbacks. The hardware soak
also validates rapid default-device switching and checks managed memory, private memory, and process-handle
growth while alternating session creation across active output endpoints. A physical unplug/replug, Bluetooth reconnect,
and real sleep/resume still require suitable hardware and operator control on the runner.

## Manual Release Validation

Before tagging, run the local validation flow when possible. Then do real-hardware checks:

- hotplug churn: unplug and replug output and input devices while the app is running,
- Bluetooth recovery: disconnect/reconnect an active headset and verify endpoint, session, mute, and mixer state
  recover,
- Windows lifecycle: change defaults, create/end application sessions, and sleep/resume while monitoring handle count
  and private memory,
- rapid hotkey bursts: trigger output, input, and reverse actions repeatedly,
- shutdown soak: minimize, restore, and exit repeatedly,
- settings recovery: corrupt the primary settings file and verify backup recovery.
- ARM64 certification: on native ARM64 Windows, install the ARM64 MSI and smoke-test startup, CLI device enumeration,
  default-device switching, and uninstall.

Confirm recovery candidates come from `backups/settings.json.bak*` and that the newest valid payload wins.

## Create The Release

1. Create and push the version tag. This records the release source without starting a second validation run:

   ```powershell
   git tag vX.Y.Z
   git push origin vX.Y.Z
   ```

2. Build the signed bootstrap packages and the trusted verifier using [stable release operations](UPDATE_STABLE.md#authority-and-package-approval).
3. Export them through the standard packager, then create an unpublished draft and upload its thirteen public assets:

   ```powershell
   ./scripts/package-release.ps1 -SignedBuildRoot artifacts/signed-build -Version X.Y.Z `
     -PublisherVerifier artifacts/release-verifier/AudioPilot.Updater.exe
   gh release create vX.Y.Z --draft --title "AudioPilot - X.Y.Z"
   gh release upload vX.Y.Z artifacts/release/*.zip artifacts/release/*.msi artifacts/release/*.json artifacts/release/SHA256SUMS.txt
   ```

4. After local acceptance and validation-only CI pass, publish the nine updater variants from that same build with
   [`publish-stable-update.ps1`](UPDATE_STABLE.md#authority-and-package-approval). Keep signing authority keys local.
   Promote the matching application draft:

   ```powershell
   $digest = (Get-FileHash artifacts/release/SHA256SUMS.txt -Algorithm SHA256).Hash
   gh workflow run release-artifacts.yml --ref vX.Y.Z -f version=X.Y.Z -f signed_checksums_sha256=$digest
   ```

5. Wait for the exact signed packages to pass the complete release gates, including stable-feed synchronization and
   native ARM64/x86 installer scenarios.
   The workflow attests those bytes and publishes the draft only after every gate passes. Confirm the public release page.

Release Artifacts has one explicit `workflow_dispatch` entry point. Pushing a tag does not start it automatically.
An intentional manual run without `signed_checksums_sha256` performs validation only; it does not publish unsigned
downloads. Signed promotion runs every existing test and installer scenario once. Published application versions are
immutable; use the next version for corrections.

Edit the summary in `.github/release-body-template.md`. Keep download choices first, describe representative
workflows and put the full release entry in the changelog. The script fills in requirements and links to the
tagged guides and all nine downloads. Preview it against the staged checksums before publication.

```powershell
./scripts/release-body.ps1 -Version X.Y.Z
```

## Publish Artifacts

Use the publish profiles under `AudioPilot/Properties/PublishProfiles`.

Each packaged publish output should include:

- `AudioPilot.exe`
- `AudioPilot.Cli.exe`
- generated `README.txt` build and shortcut information

### Supported Profiles

- `FrameworkDependent-win-x64`
- `FrameworkDependent-win-x86`
- `FrameworkDependent-win-arm64`
- `SelfContained-win-x64`
- `SelfContained-win-x86`
- `SelfContained-win-arm64`

The `win-x64` and `win-arm64` profiles enable ReadyToRun for AudioPilot's first-party managed assemblies
(`AudioPilot.dll`, `AudioPilot.Core.dll`, `AudioPilot.Ui.Shared.dll`, `AudioPilot.Cli.dll`, and
`AudioPilot.UpdateProtocol.dll`, plus `AudioPilot.Updater.dll` and `AudioPilot.Updater.Core.dll` for the updater) and
cold-path startup dependencies (`NAudio.Wasapi.dll`, `NAudio.Core.dll`, `H.NotifyIcon*.dll`, and
`Microsoft.Xaml.Behaviors.dll`). `Directory.Build.targets` excludes runtime and deferred assemblies (such as WinRT
projections and `System.Management`) from additional precompilation. `win-x86` keeps ReadyToRun disabled until
measurements on that architecture justify the tradeoff.

Keep this scope limited to application and cold-path startup assemblies. The previous whole-distribution benchmark
added 17.55% to publish size without a repeatable p95 improvement. Ordinary builds do not precompile; use a `win-x64`
or `win-arm64` release publish profile to obtain the startup benefit. Standalone Release `x64` and `arm64` MSI builds
use the same policy; `x86` and Debug installers leave ReadyToRun disabled.

Release profiles omit PDB debugging symbols, including when invoked directly from Visual Studio. The personal
`FolderProfile` produces a self-contained portable build with the signed integrated updater and remains outside release
automation. All seven folder profiles use the same portable layout and require the existing publisher signing identity.

To repeat the size and startup-to-window comparison on an idle desktop, run:

```powershell
./scripts/benchmark-readytorun.ps1 -Configuration Release
```

The benchmark runs in isolated diagnostic sessions and opens test windows. Each invocation keeps its own summary.
In CI, enable `benchmark_readytorun` during a manual dispatch.

### Published Files

Keep the published dependency files together. A library can be required by another library even when AudioPilot does not
call it directly.

| File | Purpose |
| --- | --- |
| `System.Numerics.Tensors.dll` | NAudio.Core's numeric-processing dependency. |
| `H.NotifyIcon*.dll`, `H.GeneratedIcons.System.Drawing.dll` | Tray integration and its icon dependency. |
| `AudioPilot.Ui.Shared.dll` | Shared WPF theme palettes, localization markup, dialogs, and window helpers used by both the main app and updater UI. |
| `AudioPilot.WinRT.dll`, `WinRT.Runtime.dll` | Scoped Windows Runtime API projections and interop used by media sessions and other Windows features. |
| `Microsoft.Xaml.Behaviors.dll` | WPF interaction behaviors. |
| `NAudio.Core.dll`, `NAudio.Wasapi.dll` | Windows audio devices, sessions, playback, and recording. |
| `System.Management.dll` | Windows management queries, including Bluetooth handling. |
| `*.deps.json`, `*.runtimeconfig.json` | .NET dependency resolution and runtime configuration for the app and CLI. |
| `README.txt` | Build information and usage reference. |
| `AudioPilot.payload-manifest.json`, `AudioPilot.payload-manifest.sig.json` | Signed portable payload manifest and detached publisher signature binding every non-first-party runtime file in signed portable builds. |
| `licenses/LICENSE`, `licenses/THIRD-PARTY-NOTICES.txt`, `licenses/UPDATER-NOTICES.txt` | App license, third-party notices, and packaged updater dependency licenses. The updater notice is included in updater-enabled builds. |

Self-contained outputs also contain the .NET runtime. Optional PDB files from development or personal publishes support
debugging; release profiles omit them. `settings.json`, `backups/`, and `AudioPilot.log` are user data created at
runtime and must not be included in release packages.

The upstream .NET and H.NotifyIcon notices in `licenses/THIRD-PARTY-NOTICES.txt` include license attributions
for Newtonsoft.Json and Hardcodet. Neither is an AudioPilot package dependency.

### Publish Commands

```powershell
./scripts/publish-release-profiles.ps1
```

The publish script restores each selected profile and produces the signed portable layout. Each ZIP extracts into
`AudioPilot`, containing the app and CLI launchers, `README.txt`, `licenses` for legal documents, `app` for binaries and
recovery, and `data` for user state. The exposed documents must match their copies in the active payload; archive
validation checks both. All publish profiles, including the personal folder profile, share this layout. MSI and update
payloads also keep `README.txt` beside the executable and legal documents in `licenses`. The repository's `LICENSE`
stays at the repository root.
Publishing into an existing owned folder preserves `data` and requires the app to be closed. It refuses unrelated files
or pending recovery. `FolderProfile` follows the same flow from Visual Studio, targeting the personal local folder.
It is intentionally excluded from bulk publication.
Folder publication creates and verifies signed directories without generating release ZIP archives. Release packaging
still creates both archives with the configured release compression.
Signed profile folders are written to `artifacts/portable/<mode>/<runtime>/AudioPilot`; CI payloads use the separate
`artifacts/publish/<mode>/<runtime>` directories.

Configure the Windows SDK signing tools and the [Azure signing profile](UPDATE_STABLE.md#build-with-azure-artifact-signing).
The separate key for the portable manifest must be available locally.
`-PayloadOnly` is the explicit unsigned intermediate-build mode used by CI and the local installer matrix. It omits the
portable shell and updater packaging; its outputs are validation payloads, not public downloads. Final public packages
are produced and approved through the signed bootstrap flow in [Stable updates](UPDATE_STABLE.md).

To publish one profile:

```powershell
./scripts/publish-release-profiles.ps1 -TargetProfile SelfContained-win-x64
```

### MSI Build Commands

Build the WiX installer after the publish outputs are ready:

```powershell
dotnet build AudioPilot.Installer/AudioPilot.Installer.wixproj -c Release -p:Platform=x86
dotnet build AudioPilot.Installer/AudioPilot.Installer.wixproj -c Release -p:Platform=x64
dotnet build AudioPilot.Installer/AudioPilot.Installer.wixproj -c Release -p:Platform=arm64
```

The release commands build an English MSI for each architecture. Each installed app and its updater support
all eighteen interface languages. For a separate setup language check, add `-p:InstallerCulture=fr-FR` to one of
the commands above or use another [WiX culture](TRANSLATIONS.md#find-the-right-strings). Keep these test
packages separate from release assets. The installer culture does not set the app's language.

Fresh MSI builds clean only their dedicated `artifacts/publish/<rid>` staging directory and reject directory links.
For a custom payload path, publish it first and use `UsePrebuiltPublish=true` with `PublishDirForMsi`;
that path is validated and read without being cleared.

For the full local artifact flow, including publish profiles, all Release MSIs, release ZIPs, winget manifests, and
integrity validation, use:

```powershell
./scripts/build-local-release-artifacts.ps1 -Clean
```

Packaging requires Release configuration. Use `-IncludeDebugInstallers` to also build Debug MSIs, or
`-Configuration Debug -SkipPackage` for a Debug-only artifact build. `-SkipPackage` also skips package integrity
validation so an older release directory is not mistaken for the new build. Custom package output directories
must be below `artifacts`, separate from publish and installer inputs; missing inputs are rejected before cleanup.

Local MSI validation note: if `dotnet build` fails with `WIX1105` because Windows Installer validation is blocked by the
machine policy or current shell, rerun from an elevated shell when you need local ICE validation. For local
artifact-only checks on that machine, you can add `-p:SuppressValidation=true` or run
`./scripts/build-local-release-artifacts.ps1 -Clean -SuppressMsiValidation`; do not make that the default project
setting because CI and release
builds should keep MSI validation enabled.

If you want to open `AudioPilot.Installer/AudioPilot.Installer.wixproj` inside Visual Studio, install FireGiant HeatWave
for your Visual Studio version. This is optional IDE support only and is not required by the command-line build or CI.

Current installer coverage:

- `x64`: MSI and ZIP
- `arm64`: MSI and ZIP
- `x86`: MSI and ZIP

The x86 MSI contains the same self-contained app and CLI as the x86 portable package. Its custom actions are compiled
as 32-bit DLLs with undecorated MSI entry points. CI tests installation and upgrade on the x64 Windows runner.

## Packaging And Integrity Validation

After publish completes, generate packages:

```powershell
./scripts/package-release.ps1 -Version X.Y.Z
```

This writes:

- `artifacts/release/SHA256SUMS.txt`
- `artifacts/release/release-manifest.json`
- `artifacts/release/AudioPilot-X.Y.Z-sbom.spdx.json`
- `artifacts/release/AudioPilot-X.Y.Z-provenance.json`
- `artifacts/release/*.zip`
- `artifacts/release/*.msi`
- `artifacts/release/winget/**/*.yaml`

Then validate package integrity:

```powershell
./scripts/validate-release-integrity.ps1 -ReleaseRoot artifacts/release
```

Validation covers:

- manifest and checksum count consistency,
- SHA256 parity between release artifacts, `SHA256SUMS.txt`, and `release-manifest.json`,
- required executables inside each ZIP package,
- expected MSI outputs and generated winget manifests,
- SHA-256 parity for every shared MSI and portable file, checked from the cabinets without installation,
- separate checks for the six MSI-only browser files, including the native manifests,
  runtime, version, architecture and both binary signatures for signed releases,
- SPDX SBOM and provenance metadata shape, subject coverage, and checksum parity.
- MSI-only winget manifest shape, including x86/x64/arm64 installer URLs, hashes, ProductCodes, UpgradeCode, platform
  baseline, and manifest version.

`release-manifest.json`, the SPDX SBOM, and the provenance JSON are attached to the public GitHub release alongside
checksums and binaries.

If you need checksum rows for the release body:

```powershell
./scripts/release-body.ps1 -ChecksumTable
```

Optional packaging flags:

```powershell
./scripts/package-release.ps1 -Version X.Y.Z -Clean
./scripts/package-release.ps1 -PublishRoot artifacts/publish -OutputRoot artifacts/release
```

Packaging verifies the complete staged release before replacing the existing output. Use `-Clean` when replacing an
unmanaged output directory. For local trial packages from a dirty working tree, explicitly pass `-AllowDirtySource`.

The local build script uses medium compression for Debug MSIs. Use `-DebugCompressionLevel high` to compare with the
Release compression setting.

## GitHub Actions Automation

Run `.github/workflows/release-artifacts.yml` explicitly through `workflow_dispatch` on the matching version tag.
Supply the approved draft's checksum digest for signed promotion. Tag pushes do not create an additional release run.

The workflow publishes all non-folder profiles through `scripts/publish-release-profiles.ps1`. Each MSI job publishes
and validates the self-contained profile for its architecture, packages that validated payload with
`-p:UsePrebuiltPublish=true`, and retains the profile for release packaging so installers and portable ZIPs contain
the same app files. It builds installers for `x86`, `x64`, and `arm64`, runs `scripts/package-release.ps1`, validates
the result, and uploads validation outputs as workflow artifacts. An explicitly approved signed draft additionally runs
its exact MSIs through the same scenarios, receives GitHub attestations, and is published without replacing any asset.

Create the signed draft before requesting promotion. Public release assets include:

- packaged ZIP files,
- MSI installers for `x86`, `x64`, and `arm64`,
- `SHA256SUMS.txt`,
- `release-manifest.json`,
- `AudioPilot-X.Y.Z-sbom.spdx.json`,
- `AudioPilot-X.Y.Z-provenance.json`.

Generated winget manifest YAML files remain in `artifacts/release/winget` and the workflow artifact for submission and
audit, but they are not attached as user-facing GitHub release assets.

## Distribution Guidance

- Recommend the `x64` MSI for most Windows PCs and the `arm64` MSI for Windows on ARM. Both include the runtime,
  shortcuts, and Add/Remove Programs integration.
- Use the [profile-pinned Azure build](UPDATE_STABLE.md#build-with-azure-artifact-signing). Include
  the [download guidance](USER_GUIDE.md#download-verification-and-windows-warnings) in release messaging.
  ZIP packaging does not give the contained app a trusted publisher signature.
- Checksums, SBOMs, provenance, and GitHub attestations supplement release verification; they do not replace Windows
  code signing. Sign final binaries and installers before generating checksums and attestations.
- Use ZIP artifacts for a portable layout; both MSI and ZIP packages are available for `x86`, `x64` and `arm64`.
- Framework-dependent ZIP builds are smaller but require the matching .NET runtime.
- Self-contained ZIP builds are larger but include the runtime.

MSI uninstall behavior:

- MSI installs keep settings and settings backups under `%APPDATA%\AudioPilot`. Logs, log backups, generated device
  references, and window placement use `%LOCALAPPDATA%\AudioPilot`. This can also be the default installation folder;
  local-state cleanup removes only recognized state files and log backups after verifying ownership.
- Managed portable ZIPs keep runtime data in the extracted root's `data/` folder. Flat builds use the executable
  directory. Test blocked writes, restart and reset with two copies. Each must use its own
  `%LOCALAPPDATA%\AudioPilot.Portable\<folder-hash>` fallback and preserve the installed profile and backups.
- Normal uninstall removes installed binaries, shortcuts, Add/Remove Programs entries, and installer registry values
  while preserving user-created settings, logs, backups, device data, and window placement.
- The MSI maintenance uninstall flow includes an unchecked `Also delete saved AudioPilot data` option before the final
  remove confirmation.
- The Start Menu includes `Uninstall AudioPilot`, which opens MSI maintenance mode so the cleanup option is visible
  before Remove.
- The Start Menu also includes `Uninstall AudioPilot and delete settings` for an explicit clean uninstall of
  `AUDIOPILOT_DATA_FOLDER` (default `%APPDATA%\AudioPilot`) and local state under `%LOCALAPPDATA%\AudioPilot`.
- Clean uninstall verifies ownership and removes only recognized AudioPilot data. Use disposable profiles to
  confirm unrelated files survive in both data locations, including nested directories and a pre-existing
  default roaming directory.
- Silent clean uninstall can be run with `msiexec /x {ProductCode} /qn /norestart AUDIOPILOT_CLEAN_UNINSTALL=1`.
  See the [user-facing MSI options](USER_GUIDE.md#msi-installation-and-command-line-options) for installation flags,
  defaults, logging, and automation exit codes.
- Keep Windows Installer’s files-in-use dialogs and Restart Manager enabled. Test upgrade and removal with a
  separate portable copy running. Verify that it stays open and that its startup registration is preserved.

## Post-Release

- Verify installation and launch on a clean Windows environment.
- Confirm the GitHub release body, assets, and checksums are correct.
- Start a new `Unreleased` section in [CHANGELOG.md](CHANGELOG.md) if needed.

## Microsoft Store Preparation

The [Store preflight and listing draft](MICROSOFT_STORE.md) cover local inspection of the existing MSI release.
The Store route requires public trust for the installer and its embedded executables. This check neither signs nor
submits a release. Review [Windows audio methods and consent](MICROSOFT_STORE.md#windows-audio-policy)
before submitting either installer format.

## WinGet Submission

`scripts/package-release.ps1` generates 20 YAML files under
`artifacts/release/winget/h/Haanuwaa/AudioPilot/X.Y.Z/`. The version and installer manifests cover all three
MSIs. The default `en-US` listing and 17 additional locales use the installer cultures and translated website copy.
Deploy the corresponding localized home and privacy pages before submitting. The user guide is in English.

### Validate locally

```powershell
./scripts/validate-winget-manifests.ps1 -ManifestRoot artifacts/release/winget -ReleaseRoot artifacts/release
```

The validator compares descriptions and URLs with the source translations. It checks MSI architecture, version,
publisher, product name, Apps and Features entries and SHA-256. Each architecture needs its own MSI
`ProductCode`. All three share AudioPilot's `UpgradeCode`. Release CI validates
the complete locale set against pinned WinGet 1.28.0 schemas and rejects duplicate YAML keys.

- WinGet uses the same per-user x86, x64 and ARM64 MSIs as GitHub. Portable ZIPs stay on GitHub.
- `UpgradeBehavior: install` delegates upgrades and rollback to Windows Installer. In a disposable VM, verify that
  upgrading through WinGet preserves the original installation options and that AudioPilot's updater sees the
  installed version. Repeat with the updater first and check that WinGet recognizes the newer installation.
- The technical minimum is Windows build `10.0.19041.0`. Official support is limited to Windows 11 and currently
  supported Windows 10 Enterprise/LTSC editions that meet the floor, subject to Microsoft and .NET 11 lifecycles.

### Verify the published files

After publishing the final GitHub release, run both checks from the release checkout with WinGet installed.

```powershell
./scripts/validate-winget-manifests.ps1 -ManifestRoot artifacts/release/winget -ReleaseRoot artifacts/release `
    -RequireNativeValidation -VerifyPublishedInstallers
```

This runs `winget validate` and streams the three anonymous downloads to check their lengths and SHA-256 hashes.
It installs and submits nothing. A draft, a missing asset or a different build at the same URL blocks submission.
Keep the download URLs and bytes stable once submitted.

1. Confirm that the localized links work and that all checks passed.
2. Fork [winget-pkgs](https://github.com/microsoft/winget-pkgs) and create branch `Haanuwaa.AudioPilot.X.Y.Z`.
3. Copy all 20 files into `manifests/h/Haanuwaa/AudioPilot/X.Y.Z/`.
4. Open a pull request titled `Haanuwaa.AudioPilot version X.Y.Z` and link the release notes.

## Related Docs

- Changelog: [CHANGELOG.md](CHANGELOG.md)
- Contributor workflow: [CONTRIBUTING.md](CONTRIBUTING.md)
- Developer guide: [DEVELOPER_GUIDE.md](DEVELOPER_GUIDE.md)
