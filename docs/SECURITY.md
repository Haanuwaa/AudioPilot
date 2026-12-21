# Security Policy

This project is maintained by one person, so security handling is best-effort rather than backed by a formal team or a
24/7 response process.

## Supported Versions

Security fixes prioritize the latest release and issues on `main` that have not shipped yet.

## Release Verification

Official stable packages use a pinned self-signed Windows publisher. This does not establish public Windows trust or
remove SmartScreen warnings. Development builds may be unsigned. Download releases from
[Haanuwaa/AudioPilot](https://github.com/Haanuwaa/AudioPilot/releases), and compare downloads against the published
`SHA256SUMS.txt`. Checksums detect mismatched bytes; obtain them from the trusted release source too. The release pipeline
validates final signed packages before generating artifact attestations. Attestations and Authenticode signatures are
separate checks; neither guarantees that a managed Windows device will allow execution. Use the tagged source and
available attestations for the particular release, rather than assuming later pipeline changes apply retroactively.
See the [user guide](USER_GUIDE.md#unsigned-downloads-and-windows-warnings) for file unblocking and Windows warnings.

The integrated updater also verifies signed TUF metadata, package hashes and its independently pinned Windows publisher
before replacement. It does not import a trusted root certificate or bypass Windows policy. Downloads and installation
require an explicit **Update and restart** approval. Feed expiry blocks an update, not the installed application.
See [stable update operations](UPDATE_STABLE.md) for trust, key custody, renewal and recovery boundaries.

## Reporting A Vulnerability

Please do not open public GitHub issues for security vulnerabilities.

Preferred channel:

- [Report a vulnerability privately](https://github.com/Haanuwaa/AudioPilot/security/advisories/new) through GitHub.

Please include:

- a clear description of the issue,
- reproduction steps or a proof of concept,
- expected behavior versus actual behavior,
- affected version, commit, or environment,
- any notes about impact or likely exploitability.

## Response Expectations

- Initial triage target: within 7 days.
- Follow-up timing depends on severity, reproducibility, and available maintainer time.
- Coordinated disclosure is preferred until a fix or mitigation is available.

## Scope Notes

AudioPilot is a local Windows desktop application, not a network-facing service. That means the likely security surface
is narrower than a typical web app or daemon, but it does not mean the project is risk-free.

GUI and CLI communication uses local named pipes restricted to the same Windows user and elevation level.
Both ends check the Windows session on the connected pipe. The client also checks the server's ownership
and limits impersonation to identification. Other programs running with the same rights in your session can
use the same interface. The command and watch pipes do not authenticate individual executables.

The optional [browser companion](BROWSER.md) uses its own pipe. The installed app and companion check the
registered peer image path and Windows session. The browser sends shared document state and acknowledgements.
Desktop playback commands refer to a particular document on that connection. A missing pin stays unavailable
until the user clears it or selects another player. Keep the installation and browser registrations under
your control. A path check does not verify a file's signature.

Areas that still matter include:

- unsafe import or file-handling behavior,
- path handling bugs,
- privacy leaks in logs, diagnostics, exports, or backups,
- incorrect privilege assumptions,
- vulnerable third-party dependencies,
- command or automation paths that can cause unintended local impact,
- updater metadata, package verification, helper authentication, installation and rollback handling.

By contrast, large classes of remote-server vulnerabilities are less likely here simply because the app is not designed
as an Internet-exposed service.

Missing hardening ideas are still welcome, but some reports may be treated as enhancements rather than vulnerabilities.

## Privacy And Logging

- The optional [watch stream](CLI.md#watch-live-state) exposes local endpoint names, levels, mute and deafen
  status and active routine IDs to same-user subscribers. It never contains audio samples. Use
  `watch --json --redact` to mask device names and routine IDs before they cross that connection. Each
  subscription uses a fresh label key. Another eligible subscriber can still request the original values
  through ordinary `watch --json`. Treat activity and timing as private even when names are masked.
- The [Stream Deck plugin](../integrations/stream-deck/README.md) uses a local Stream Deck connection and a
  user-selected CLI installation. Keep its executable path under your control. It launches commands without a shell.
- Stream and playback level triggers read session state, application identity and optional peak levels.
  [Speech detection](AUDIO_ACTIVITY.md#privacy-and-permissions) additionally processes samples from an explicitly
  authorized application process tree or microphone in memory. AudioPilot does not persist those samples,
  transcribe them or send them to a service. No permission is stored in settings or exported presets.
  Session permission includes the recording restriction. A restricted trigger requires an active recording
  stream for the selected app. This does not establish that a call is taking place.
  Automatic speech activations are omitted from routine history and watch events. AudioPilot also skips
  per-app action and restoration logs for speech triggers because timestamps can reveal when someone speaks.
  Other applications can still observe volume changes. Treat full process memory dumps as sensitive while capture is running.
- MIDI feedback sends levels and mute indicators to explicitly selected local output ports.
- Review [shared presets](PRESETS.md) before distributing them. Action values, controller numbers and schedules can
  reveal preferences. Remap imported slots and check all actions before enabling the draft.
- Background logs are redacted by default where practical.
- Absolute paths are stripped from normal exception logging.
- Redaction is best-effort. Log aliases use a process-random key and a short digest. They allow correlation
  within one process and may collide. Review exports before sharing them publicly.
- Log sources have a 32 MiB file limit and share a 64 MiB input budget per export. The exporter snapshots
  lengths, limits backup files to 64 and processes up to 16 updater directories. Large unstructured records can
  cause the remaining text to be omitted. Inspect the manifest for truncated or unavailable entries.
- Default diagnostic bundles replace installation directory names with bundle-local aliases and export only
  selected updater state fields. Sensitive mode can include raw updater state, including local paths.
- The optional [browser extension](../integrations/browser/PRIVACY.md) shares selected page metadata
  with the installed companion. Unpinning a page keeps any site grant. Revoke the grant in the extension
  to stop future automatic sharing, including after the desktop connection is enabled again.
- CLI output can include identifiers. Use `browser status --json` for connection counts without site names.
  Use `media status --json --redact` for a player report without the original title or hostname.
- Privacy or logging issues that expose sensitive file paths, device names, routine names, or similar identifiers in
  places that should be redacted are in scope for private security reporting.

If you are reporting a privacy-related issue, include whether the problem appears in:

- background logs,
- CLI output,
- exported config or diagnostics output,
- backups or packaged artifacts.

Updater operation logs always redact private fields independently of the main app's logging preference. Recovery
snapshots contain original settings, and Windows Installer logs can include paths. Neither is a redacted support
bundle. See [updater logging and backups](UPDATER_DESIGN.md#operation-logs-and-recovery-backups).

## Dependency Scanning

- `.github/workflows/dependency-scan.yml` runs on every pull request to `main` because the branch requires
  a NuGet vulnerability check. It also runs weekly, on demand and on pushes to `main` that change dependency
  locks, projects, solution or build configuration, SDK selection, NuGet sources, Go inputs or the scanners.
- The workflow fails when direct or transitive vulnerable packages are detected.
- The same workflow scans Go code for Windows x64, x86 and ARM64 clients and the Linux x64 publisher. Module
  checksums are verified first. The pinned scanner retains JSON evidence and enforces findings with its text scan.
  Module-level advisories are reported separately from reachable vulnerable calls.

## Third-Party Dependencies

Reports that are primarily about a third-party dependency may be redirected upstream when appropriate, though dependency
impact on this repository is still useful to report privately.
