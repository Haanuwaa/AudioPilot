# Updater design and validation

The updater is an optional component of AudioPilot. [Stable bootstrap packages](UPDATE_STABLE.md) embed their
independent root and publisher pins. Development builds without a policy retain manual updates. The
[staging pilot](UPDATE_PILOT.md) remains a separate x64 self-contained build.

## Trust and transfer

The maintained `go-tuf/v2` client verifies the pinned bootstrap, root rotation, role thresholds, metadata versions,
expiration, target identity, package length and SHA-256. At restart, the verifier checks each cached root rotation
in version order from the embedded root, including both signing thresholds. Durable trust state prevents rollback
after restart. There is no fallback to a custom verifier.

The [stable updater](UPDATE_STABLE.md#build-with-azure-artifact-signing) also checks timestamped Windows
signatures against the pinned Azure Artifact Signing profile. A separate certificate verifies the detached
portable manifest. The [staging pilot](UPDATE_STAGING.md) uses its own test identity.

The pilot fixes its origin, Windows publisher, deployment variant and candidate version at build time. Ordinary builds
cannot acquire that authorization through an environment variable. TLS validation and permitted redirect hosts stay
enabled. The operator publisher and its private keys are not part of the client payload.

Network requests honor standard `HTTPS_PROXY`, `HTTP_PROXY`, and `NO_PROXY` environment variables first, falling back on
Windows to the current user's WinINET proxy settings (`HKCU\Software\Microsoft\Windows\CurrentVersion\Internet Settings`:
`ProxyEnable`, `ProxyServer`, and `ProxyOverride`, including `<local>`, scheme-specific, SOCKS, and wildcard entries).

Downloads stream through bounded buffers to a partial file. Response headers have a 30-second deadline and body reads
have a separate 30-second inactivity deadline. Either timeout retains resumable bytes. A progressing download has no
absolute 30-second limit. Progress uses an atomic byte count so small reads do not allocate a job record per chunk.

Pause cancels the current request and preserves a checkpoint. Resume revalidates the target and requests the remaining
range, using If-Range when a strong ASCII ETag of at most 256 characters is available. Temporary CDN redirects stay in memory.
A malformed or oversized download checkpoint, an invalid saved validator or HTTP 416 causes a fresh transfer from zero.
Only the transfer checkpoint and partial file are disposable. Signed metadata, version floors and recovery journals
retain their separate validation rules. Every package still requires the expected length and full SHA-256 verification.
A digest mismatch discards the managed partial copy so a retry can read the original source again.

One **Update and restart** approval covers the exact release for an uninterrupted flow and defaults to Later.
No app preparation occurs until the complete package and its Windows publisher signatures are verified. Pausing
stops progression toward installation. In the same window, **Resume and restart** explicitly continues the approved
job only if the job ID, version and artifact still match. Reopening the window requires fresh confirmation.
The engine retains independent staging and installation operations for controlled tooling.
CLI cancellation revokes the approved flow from its metadata check onward. A late check result cannot start a new
download or installation. Pause and safe close keep resumable bytes; cancellation discards managed staging even when
verification is finishing. An armed installation still settles through commit or recovery. Once recovery
is accepted, a late cancellation or window close waits for it to settle.

Static stable-feed configuration is validated once per immutable feed instance. TUF discovery, package verification
and the final deployment authorization remain operation-scoped checks.

## Application lifetime

The app stages the packaged helper outside the replaceable payload. The cache includes shared dependencies and
localized resources but omits the desktop, CLI and browser host entry points and their configuration files.
This only changes the helper cache. Verification of the full update package is unchanged.
A ready cached runtime can be shared under a read
lease after full SHA-256 verification of every file. Copying or repairing a runtime requires an exclusive lease;
an active incomplete or corrupt cache is not modified. Cache repairs replace files atomically, and resumed downloads
verify that the open partial file has only one link before writing. Active leases also prevent trimming. The helper
and app authenticate exact PID, creation time, executable path, Windows user and session over bounded named-pipe messages.
Updater pipe clients use Windows' Identification impersonation level. Launch AudioPilot and its updater without
administrator elevation.

Before replacement, the original app stops admitting conflicting work and checks its save and microphone barriers.
Final autosave must drain; manually unsaved changes must be resolved. Microphone ownership defers installation.
A failed final save check leaves the app open. Once shutdown starts, the original app exits even if
cleanup fails or the updater disconnects. Replacement requires both a confirmed drain and a clean exit.
The final online authorization finishes before quiescing the app. Its open, verified package has a two-minute monotonic
handoff deadline; replacement checks during that handoff are local. An expired handoff requires retry/recovery,
not an online request after the original app closes.

A candidate starts with routine activation and microphone ownership deferred. Only a verified commit resumes normal
operation. Aborting before commit does not replay startup routines or rewrite saved settings. A committed restart
preserves visibility and does not replay startup routines already run by the original instance. Only an uncommitted,
microphone-deferred candidate belongs to the helper's kill-on-close job.

## Deployment and recovery

A portable delta is an optional TUF target for the exact previous version and full
target package. After approval, the job verifies the archive and the installed file
set, then copies verified unchanged files and extracts changed files to an owned
directory. Both full portable archives and reconstructed delta directories are
verified against a domain-separated publisher-signed payload manifest
(`AudioPilot.payload-manifest.json` + `.sig.json`) in addition to Authenticode
pinning on first-party binaries. It verifies the resulting file hashes and publisher
while the app runs.
The same update approval covers a full download if the baseline or delta is unusable.
An interrupted transfer keeps its resumable bytes. Cancellation removes the staged
generation. After the existing save and microphone barrier, deployment moves the
verified directory into the versions directory and uses the existing health check
and rollback pointer. MSI continues to use a full signed installer.

MSI replacement retains the registered installation/data folders, shortcut choices and CLI PATH option. Its transaction
commits after candidate health succeeds; a failed start rolls back. Reboot-required and uncertain installer outcomes
are not treated as confirmed success. Recovery waits for Windows Installer instead of killing it.
The journal records the last confirmed deployment, architecture, runtime and version before replacement. Recovery UI
uses those facts while candidate files may be missing or incomplete; it does not inspect a half-replaced installation
before the recovery barrier. Installation identity and recorded generation paths must still match.
Journal writes become authoritative after durable promotion. If a pending write is truncated and the previous pending
record is intact, recovery uses that record. It waits for the relevant app processes to exit and reconciles the
installed version or portable generation before restoring configuration.

Portable installs use stable native launchers, versioned payload folders and a durable current/previous generation
pointer. Settings and window placement live outside the replaced generation. The launcher routes an interrupted update
through recovery before normal startup. Configuration snapshots and the recovery journal settle an approved interrupted
installation without requesting another install approval.
Marked portable generations are trimmed after settlement, preserving the current payload, its rollback payload and
all pending recovery references. Configuration snapshots are removed only after a durable settlement receipt matches
the completed journal. Unmarked folders, redirected trees and busy files are left alone for a later cleanup.

An idle portable installation can refresh its binding after a folder move; MSI Modify can refresh saved installer
options. Both retain job identity and trust/version floors. Pending installation or recovery remains bound to its
recorded paths and must settle before rebinding. A different copy cannot adopt that workspace.

Closing the updater pauses a reversible transfer, cancels reversible preparation, or hides an armed installation while
its controller finishes. The helper remains alive until installation/recovery settles. A failed recovery retains its
journal and offers retry; it never guesses that an uncertain deployment succeeded.

## Validation

Unit, integration and stress tests run through the normal test runner. Real audio changes and visible desktop tests
remain opt-in. Sandbox preparation scripts create read-only public inputs and a dedicated results mapping; preparing a
configuration does not itself run an installation. Signing keys and host settings are not mapped into the guest.

| Check | Entry point |
| --- | --- |
| Synthetic portable/MSI transactions and interruption | `scripts/prepare-update-sandbox.ps1` |
| Real-app save, microphone and startup barriers | `scripts/prepare-update-lifecycle-sandbox.ps1` |
| Real-app deployment, rollback and helper interruption | `scripts/prepare-update-deployment-sandbox.ps1` |
| Windows signatures and approved package ordering | `scripts/prepare-update-signing-sandbox.ps1` |
| Local TUF approval and publication | `scripts/prepare-update-staging-sandbox.ps1` |
| UI, local packages and loopback/public HTTPS | `scripts/prepare-update-ui-sandbox.ps1` |
| Packaged normal-app MSI/portable pilot | `scripts/prepare-update-pilot-sandbox.ps1` |
| Disposable key backup, rotation and renewal | `scripts/tests/test-update-authority.ps1` |

The [pilot acceptance flow](UPDATE_PILOT.md#staging-publication-and-validation) verifies normal app entry, a single
explicit update/restart approval, HTTPS pause/reopen/resume, failed-start recovery, final autosave, installer options
and safe closing. Its driver uses files for child logs because a deliberately surviving app can inherit its helper's
standard handles.

Keep physical-device, native ARM64/x86, restricted-policy, power-loss and additional installer interruption coverage
distinct from mocked or x64 Sandbox results. Stable scheduled renewal is verified only by an actual scheduled run,
not a manual dispatch. Staging maintenance is manual-only. Stable selection uses the newest approved package matching
the exact deployment variant; a publicly trusted
signing identity remains separate from the finite pilot. Stable public activation is a reviewed build and publication
step; it does not relax those gates.

## Operation logs and recovery backups

Opening Settings or changing the display language does not stage an updater. When an action requires a new
helper process, AudioPilot stages and verifies the runtime outside the installation before launching it.

The window and CLI-driven helper share `updater.log` in the owned updater workspace. Installed builds use
`%LOCALAPPDATA%\AudioPilot\updater\installations\<installation-id>`; staging builds use `updater-pilot` instead of
`updater`. A managed portable copy keeps the workspace in its root's `app` folder. Logs rotate at 1 MiB and retain two
archives under `backups/updater.log.bak` and `backups/updater.log.bak.1`, with the existing age-based pruning.

The existing queued writer records session, approval, phase, preparation, restart, recovery and failure events.
Progress updates and status polls do not generate log records. Each log instance has a run ID. Private messages and
unrecognized fields are always hashed, independently of the main app's redaction option; raw paths, feed URLs,
settings contents, pipe identities and approval credentials are omitted. Error types, HRESULTs, native/HTTP codes and
method origins remain available. Logging failure does not change update outcomes. Shutdown gives log draining a
one-second budget after runtime cleanup; an interrupted log is never used to decide whether an update committed.

The native TUF bridge returns only a schema and an allowlisted failure reason. Expired metadata, unavailable or
rate-limited feeds, network failures, damaged trust state and a target no longer offered remain distinct in job feedback.
Raw native error text, server-provided text and local paths do not cross that boundary. An unknown reason becomes a
generic verification failure, preserving the fail-closed result without guessing that the network caused it.

`job.json` and `recovery.json` remain the durable state authority. `TufBridge` persists
verified TUF root rotations and latest role metadata in an append-only hash-chained
`trust.journal` that compacts atomically once it reaches 4 MiB (64 MiB hard bound),
preserving the complete root rotation chain from the pinned bootstrap root.
Configuration snapshots under `snapshots/<id>` keep
settings, settings recovery backups and window placement for rollback. They are separate from log archives and contain
original configuration data. Windows Installer's separate `install.log` may contain installation paths; it does not use
the updater's redacted formatter. Successful MSI deployment attempts to delete this log. Failed or interrupted
installs can leave it in the updater workspace. The app logging switch does not remove it. Treat it as sensitive.
The diagnostic bundle excludes this installer log and summarizes updater JSON unless sensitive mode is selected.

Snapshots include `settings.json`, its hashed location markers, recognized settings recovery backups,
`window-placement.json` and `quick-panel-layouts.json`. The budget covers a 4 MiB settings file, five retained backups,
a pending backup and space for layout files and markers. Failed captures are removed immediately. When a job reopens,
the helper reclaims unreferenced marked snapshots and keeps recovery snapshots until settlement is durable.
Unreadable journals defer pruning. Temporary UI-helper logs are removed only from that launch's own directory after
their writer drains.

Staged helper copies are marked before copying and protected by runtime leases. Interrupted, idle copies are reclaimed;
the current helper and one completed previous copy are retained. Settled portable package ZIPs are removed when the job
closes. Paused transfers, unresolved recovery and trust state remain available. MSI sources use hash-specific paths and
remain available while registered for repair or needed by recovery. Obsolete owned sources are trimmed only after
successful source discovery; failed or ambiguous discovery preserves them. Checking another release must not remove
or overwrite an installed package's repair source.

Normal uninstall continues to preserve user data. Clean uninstall also removes an installed updater workspace only when
its ownership marker matches the exact executable, no job or deployment lease is active, and any recovery journal has a
matching durable completion receipt. Other installations, portable roots and unfinished recovery are preserved. Shared
helper caches are reclaimed only when no installed workspaces remain, and active helper leases always prevent deletion.
