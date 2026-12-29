# Stable updates

The first public release is **1.0.0**.
Publish security fixes under a new version so installed clients can discover them.
Approved public versions and package bytes are immutable. The repository's
release-tag ruleset blocks updates and deletions of version tags matching
`v[0-9]*`. New version tags can still be created. The stable and testing feed
tags can still receive metadata and package assets.
Never publish acceptance packages or keys.

The stable feed uses an independent TUF authority. Executables and installers require timestamped
Microsoft Artifact Signing signatures from the pinned profile. A separate key signs the detached
portable manifest. No private root is installed.
Windows may contact certificate services during Azure verification. A missing chain or unavailable
revocation information can block an update on a disconnected PC.

## User flow

See [installing an update](USER_GUIDE.md#install-an-update) for the approval prompt, transfer controls, settings
preservation, and rollback, and [CLI approval](CLI.md#update-with-approval) for automation. A missing variant or
newer helper requirement offers manual-update guidance rather than choosing another package.

The updater checks Windows Installer availability before preparing a restart and
reserves its transaction before shutting down AudioPilot. Detected contention
defers the update while the app stays running; later installation failures use recovery.
MSI sources still registered for repair are retained, along with pending recovery
files. Cleanup removes only owned obsolete sources; failed or ambiguous source
discovery preserves them. Portable extraction uses at most two workers, retains
full-package SHA-256 verification and durable writes, and joins both workers
before rollback or cleanup.

## Authority and package approval

Use `publish-update-staging.ps1 -Channel stable` for the shared authority tool.
Staging is still its default. Signed root channel bindings reject cross-channel
packages and authority use. Root and targets keys stay in the local DPAPI-protected
authority and encrypted offline backups. Only snapshot and timestamp keys belong
in the protected `updater-stable-renewal` Actions environment.

Before moving the live root role to two-of-three, arrange separate offline
custody and recovery storage for each key. Keep each private key and its backup
out of the other holders' storage. A single USB drive can back up the current
authority, but it cannot provide independent custody for a root quorum.
Verify recovery for each new key and test the rotation with disposable keys
before publishing. Each successive root must meet both the previous and new
root signing thresholds.

`packaging/updater/stable` contains public bootstrap configuration and certificate
only. Private keys and passwords must never enter the checkout or release assets.
Use `build-updater-packages.ps1 -Bootstrap` to produce initial portable downloads,
separate `.update.zip` payloads, MSIs, checksums, dependency inventories and SBOMs.
The generated `update-targets.json` is a proposal, not signed approval.

Each portable ZIP extracts into an `AudioPilot` folder with two launchers, `README.txt`, `licenses`, `app` and `data`.
`licenses` contains `LICENSE`, `THIRD-PARTY-NOTICES.txt` and `UPDATER-NOTICES.txt`. The `app` folder owns
versioned binaries and recovery state; settings, logs and window placement stay in `data`. Startup and taskbar
registrations point to the root launcher. MSIs remain self-contained and retain their existing options.
`README.txt` and `licenses` mirror the settled generation and are refreshed after commit or rollback. A locked file is
retried at the next launch without changing the deployment result; unchanged files are left alone.
Framework-dependent packages require the matching Windows Desktop runtime.

### Build with Azure Artifact Signing

Use the [signing check](MICROSOFT_STORE.md#azure-artifact-signing-check) to prepare a dedicated session.
Verify the profile hash independently before bootstrapping. The profile pin is uppercase SHA-256 of
the ASCII profile-specific EKU OID. The separately pinned manifest certificate still needs its private key
in the current user's certificate store. Preserve both pins and the verified TUF root across releases.

Copy the committed public policy and certificate into a fresh local policy directory. Add only the local
manifest certificate thumbprint to its identity receipt. To generate a policy from scratch, supply
`-ArtifactSigningProfileSha256` and the independent root and manifest pins to
`new-update-bootstrap-policy.ps1`. A new policy defaults to public access disabled. The committed
policy retains its existing activation state.

```powershell
$dir = 'artifacts/bootstrap-policy'
New-Item $dir -ItemType Directory -ErrorAction Stop
Copy-Item packaging/updater/stable/* $dir
@{ certificateThumbprint = $manifestThumbprint } | ConvertTo-Json |
    Set-Content "$dir/identity-receipt.json" -Encoding utf8NoBOM
$build = @{
    Bootstrap = $true
    Version = $version
    PolicyDirectory = $dir
    Runtimes = @('win-x64','win-x86','win-arm64')
    DeploymentModes = @('SelfContained','FrameworkDependent')
    SignTool = $signToolPath
}
./scripts/build-updater-packages.ps1 @build -OutputDirectory artifacts/plan -PlanSigningOnly
```

Review `artifacts/plan/signing-plan.json`. The plan builds unsigned inputs and counts one additional
signature per MSI. Identical bytes within a run use one signature. Set a numeric limit for the new build.
Use the trusted verifier built from this checkout, never one supplied by the packages under test.
The x86 package preserves the original Microsoft signature on `Microsoft.Xaml.Behaviors.dll`. Check its
pinned hash, publisher and timestamp separately. The transformed x64 and ARM64 copies need a new signature.
A failed build may already have consumed quota. Inspect the cause before retrying.

```powershell
dotnet build AudioPilot.Updater/Ui/AudioPilot.Updater.Ui.csproj -c Release `
  -p:RestoreLockedMode=true -o artifacts/release-verifier
if ($LASTEXITCODE) { throw 'Verifier build failed.' }
./scripts/build-updater-packages.ps1 @build -OutputDirectory artifacts/signed-build `
  -SigningMetadata $metadataPath -Dlib $dlibPath -SigningLimit $limit `
  -PublisherVerifier artifacts/release-verifier/AudioPilot.Updater.exe
```

For direct Visual Studio folder publishing, set `AUDIOPILOT_SIGNING_METADATA`, `AUDIOPILOT_SIGNING_DLIB`,
`AUDIOPILOT_PUBLISHER_VERIFIER` and `AUDIOPILOT_SIGNING_LIMIT` in the launching session only.
Keep the Azure CLI available there. For ordinary CI use the unsigned `-PayloadOnly` workflow.
Do not provide signing credentials to pull requests.

Initial ZIPs are public downloads. The separate `.update.zip` files are feed payloads; their proposed records still
require independent approval. Keep `Version.props` and the exact source commit aligned with the unpublished version.

Export the public downloads with the same trusted verifier.

```powershell
./scripts/package-release.ps1 -SignedBuildRoot artifacts/signed-build -Version X.Y.Z `
  -PublisherVerifier artifacts/release-verifier/AudioPilot.Updater.exe
```

Packaging copies the signed initial portable archives and MSIs, generates the
standard release metadata, and verifies the staged output before promotion.
Upload the thirteen public files to an unpublished `vX.Y.Z` draft. Dispatch
**Release Artifacts** on the matching source tag with `version` and
`signed_checksums_sha256` (the SHA256 of its `SHA256SUMS.txt`). The workflow checks
the pinned publisher/bootstrap, complete payloads and source identity, runs the
installer scenarios on those signed MSIs, and attests the final bytes before
publishing. An ordinary run performs validation only. Published versions cannot
be overwritten through this workflow.

`approve-update-package.ps1 -Channel stable -BootstrapSha256 <independent-pin>`
checks the actual Windows signatures through the shared verifier, the embedded
root/publisher policy, architecture, version, runtime and MSI cabinet contents.
Use its exact approved package records for the authority's Publish operation.
`publish-stable-update.ps1` performs that approval for all nine variants from the
same clean signed build and matching application draft, signs the catalog locally,
publishes with the timestamp last, and downloads all nine packages again for verification.
It compares MSI hashes directly and every portable payload file with the public
bootstrap ZIP. It never uses staging or exports signing keys to Actions.

For a release after the initial baseline, pass `-PreviousSignedBuildRoot` with the
retained build of the previous stable release. The publisher can add one delta for
each of the six portable variants when it is at least 25% smaller than the full
download. The TUF signer checks the delta against the hashes of both approved full
packages before publication. The nine full packages are required for every release.

```powershell
./scripts/publish-stable-update.ps1 -SignedBuildRoot artifacts/signed-build `
  -ReleaseRoot artifacts/release -AuthorityDirectory <existing-stable-authority> `
  -Publisher <staging-publisher.exe> -CertificateThumbprint <existing-thumbprint> `
  -SignTool <signtool.exe> -PublisherVerifier <trusted-AudioPilot.Updater.exe> `
  -OutputDirectory artifacts/stable-publication
```

Run this after local acceptance and validation-only CI pass, before promoting the
application draft. The signed release workflow checks that the stable feed matches
all nine final variants before it publishes the app. A missing or stale variant
blocks publication; renewal alone cannot repair it. Use a new application version
for future changes, and retain the publication export for an interrupted retry.
Do not execute downloaded candidate binaries to inspect their configuration.

Resume an interrupted upload with the same build, release directory and retained
publication directory. This verifies and reuses the signed export without opening
the signing authority or approving the version again:

```powershell
./scripts/publish-stable-update.ps1 -Resume -SignedBuildRoot artifacts/signed-build `
  -ReleaseRoot artifacts/release -Publisher <staging-publisher.exe> `
  -PublisherVerifier <trusted-AudioPilot.Updater.exe> -OutputDirectory artifacts/stable-publication
```

Resume also recognizes an already published catalog after online metadata renewal.
An incomplete local signing/export step needs explicit authority recovery; Resume
does not guess a replacement catalog, reset trust floors or sign the same version again.

Publish approved metadata/packages with
`publish-github-update-staging.ps1 -Channel stable`. The `updater-stable-feed`
release is labeled **Updater data - Stable** and remains a prerelease **container**,
separate from the main `v1.0.0` download;
its signed catalog contains stable application versions. Immutable assets are
uploaded first, with the timestamp last. Publication and renewal share the stable
channel's exclusive lease. An interrupted lease requires inspection.
GitHub displays the date this container was first published. The timestamp asset's
update time shows the last publication, and its signed expiry determines validity.
Uploads reconcile their server digest before committing. Empty failed-upload
placeholders can be retried; completed immutable assets are never overwritten.
The replacement timestamp is uploaded and verified under a temporary name, then
switched using server-side renames. The switch has a brief availability gap,
not an atomicity guarantee. Failed switches restore the previous timestamp when
the new timestamp has not committed; retained recovery assets support a later retry.
No recovery overwrites an observed newer timestamp or trust root.

The active signed catalog keeps the newest three approved versions of each
deployment/architecture/runtime variant. Immutable historical metadata and package
files are preserved. A paused job older than that window must be cancelled and
checked again; installing a replacement still requires approval. Client trust and
version floors are retained. Settled configuration snapshots are removed only
after the durable recovery receipt matches its journal.

`scripts/plan-update-feed-cleanup.ps1` reports retention for either channel using
the pinned bootstrap hash and the existing feed verifier. It preserves metadata,
current packages and packages without confirmed catalog history. A historical
package is eligible for review seven days after the latest catalog expiry or asset
update, whichever comes later. The report never removes assets.

## Renewal and recovery

The stable workflow attempts hourly maintenance and successful main-branch
CI/release fallbacks. It renews online metadata when eighteen hours or less
remain, normally every six hours. Timestamp expiry stays at 24 hours. No-op checks
still verify signatures, hashes, root floors and package asset identity.

Configure `UPDATE_STABLE_ROOT_SHA256`, `UPDATE_STABLE_ROOT_VERSION` and
`UPDATE_STABLE_RENEWAL_ENABLED`, plus protected environment secret
`UPDATE_STABLE_RENEWAL_KEYS`. That document contains exactly snapshot and timestamp
keys. It cannot authorize new packages or prolong targets approval.

Plan manual catalog renewal before the seven-day targets expiry warning.
Hold the stable publication lease and fetch a fresh checkpoint with
`renew-update-staging.ps1 -Channel stable -CheckOnly`. Review the approved
targets, then pass that checkpoint directory to
`publish-update-staging.ps1 -Channel stable -Operation RenewCatalog -PublicRepository <checkpoint>`
with the existing local authority, publisher and a new export directory.
Online renewals may have advanced the timestamp beyond the local copy. The
operator verifies the public metadata and checks the approved package bytes
against the checkpoint or retained authority before signing. Pass the lease SHA
to `publish-github-update-staging.ps1 -Channel stable -ExistingLeaseSha <lease>`
when publishing the verified export. Confirm the public feed and release the lease.

### Recover an expired catalog

The health report's `metadataVersion` is the signed TUF timestamp revision. Snapshot
and targets revisions can differ. Renew targets offline before the seven-day warning.
Online signing stops when 24 hours of approval remain. The scheduled summary shows
the UTC deadlines. Warnings can fail maintenance even after a successful upload.

If normal checkpoint verification fails specifically because metadata expired,
hold the publication lease and establish the highest observed timestamp revision
from retained trustworthy reports. Keep a backup of the offline authority.

1. Fetch a fresh directory with `renew-update-staging.ps1 -Channel stable -CheckOnly -RecoveryCheckpoint`
   and the usual publisher, bootstrap hash and output directory. This downloads
   unverified recovery input only. Inspect the public revisions and approved package list.
2. Follow the manual `RenewCatalog` procedure above with that directory as
   `-PublicRepository`, adding `-RecoverExpired -MinimumVersion <highest-observed-revision>`.
   This requires the same root chain, identical approved targets and retained local
   package bytes. The publisher authenticates the online roles before signing and
   checks the new export with normal expiry enforcement.
3. Confirm unchanged package hashes and advancing revisions. Publish with the same
   lease, then run a fresh ordinary check and confirm public readback before releasing it.

Stop for missing timestamps, unfinished publications, root expiry, changed approvals
or an uncertain revision floor. Resolve the original publication or key recovery
first. Never reset client trust state to repair expired metadata.

Optional repository secret `UPDATE_STABLE_HEARTBEAT_URL` uses a separate
[Healthchecks.io](https://healthchecks.io/) check: six-hour period, one-hour grace.
Only successful maintenance pings it. Configure and test its alert destination
before treating it as active. Missing Actions events cannot trigger Actions alerts.

Use a Simple check named **AudioPilot stable renewal** with Period **6 hours** and
Grace Time **1 hour**, attached to a verified email integration. Successful hourly
checks also ping when metadata is still fresh; the heartbeat means verified feed
health, not necessarily that a new timestamp was signed. After the first ping,
seven hours without another success causes a missed-maintenance alert. A Down event measures a missed heartbeat.
Check the published timestamp separately to determine whether clients can still authorize updates.

If the monitor changes from Down to Up without an email arriving, check the integration's delivery history
and the recipient's spam filters. Add a second independent notification channel if email delivery is unreliable.
A manual recovery confirms the publishing and heartbeat paths. Verify the next scheduled run separately.

Store only its UUID-based `https://hc-ping.com/<uuid>` ping URL in the Actions
secret. Treat that URL as a credential: do not put it in commits, issue bodies,
logs or chat. No Healthchecks management API key or signing key is needed.

Validate delivery with a separate temporary check using the same email integration:
Period **1 minute**, Grace Time **1 minute**. Ping it once, withhold further pings,
and confirm the actual Down email arrives. Ping it again and confirm recovery.
This exercises a missing job rather than only a test-message button, without
pausing production renewal. Remove or pause the temporary check afterward.
Then dispatch stable maintenance from `main` and verify its successful run appears
on the production check. A queued run, green Actions result alone, or a sent-email
record is not proof that the recipient received an alert.

### Independent scheduling fallback

Use a separate hourly scheduler on a trusted device with PowerShell 7, an available checkout and GitHub CLI
authenticated for the repository. Keep the metadata signing keys in the GitHub environment. The fallback
needs access to read Actions variables and runs and to dispatch the existing workflow. Use the script
without arguments to inspect its decision.

```powershell
pwsh -NoProfile -File scripts/invoke-stable-maintenance-fallback.ps1 -Dispatch
```

The script requests only `update-stable.yml` on `main` in `Haanuwaa/AudioPilot`. It respects the enable switch,
skips active runs and successes less than two hours old, and allows 45 minutes after a failure before retrying.
A job still open after two hours requires investigation. The existing workflow retains its publication lock
and decides whether to renew. Verify a requested run through completion, including the published expiry.
Keep the external heartbeat enabled. A device scheduler depends on uptime, network, CLI authentication
and the scheduler service. It cannot recover from a GitHub Actions outage.

To test email delivery, use a separate check with a one-minute period and one-minute grace. Ping it, wait for
Down, check the email integration's last delivery, ping again and verify recovery delivery. Pause the test
afterward. Confirm both messages in the mailbox, including junk folders, even when the integration reports
delivery. Never ping the production monitor manually to test alert delivery.

### Confirm scheduled renewal after publishing

The scheduled check runs at minute 47 UTC every hour. Successful qualifying runs of CI or Release Artifacts
on `main` provide a fallback. The release workflow also requests maintenance from `main` after verified tagged
publication when renewal is enabled. It reuses the website refresh job's dispatch permission without checking out
the tag or passing any signing inputs. Validation-only releases and website deployments do not start this step.

A successful dispatch only confirms GitHub received the request. Check for a successful scheduled run that
started after publication. After a renewal, a separate step without signing keys fetches the public feed again.
It verifies metadata signatures and asset identities, then compares the root and metadata versions and exact
timestamp bytes with the publisher's report before reporting success to the heartbeat. Unchanged metadata has
already gone through public verification. A readback failure may mean publication succeeded but is not visible
yet. Check the public timestamp and any concurrent publication before retrying.

```powershell
gh run list --repo Haanuwaa/AudioPilot --workflow update-stable.yml --event schedule --limit 5
gh api 'repos/Haanuwaa/AudioPilot/deployments?environment=updater-stable-renewal&per_page=5' --jq '.[] | [.id, .created_at, .ref]'
```

If run history is empty, check the deployment statuses with
`gh api repos/Haanuwaa/AudioPilot/deployments/<id>/statuses` and look for an
open stable maintenance issue. Deployment records can survive missing run logs.
They establish the job outcome when a status exists. They may omit the trigger
and the failing step. Stable maintenance retains the verified `health.json` report as an artifact for
14 days when available. The bot keeps the original issue and refreshes its latest failure stage and run link
on subsequent failures. A heartbeat failure can follow a successful feed check. Inspect both results before
attempting another publication. If no job starts, neither the artifact nor the issue can be updated.

If checks are missing or failing, dispatch maintenance from `main` while there
is still time to diagnose a failure. Verify the heartbeat and issue status.
Once 18 hours or less remain on the timestamp, compare the verified metadata
version and timestamp expiry before and after a scheduled run. A successful
manual check with unchanged metadata leaves scheduled signing unproven.

Expiry blocks installation safely; it does not stop the installed app. Renew
valid authority metadata without resetting client trust history. Root and targets
renewal remain explicit operator ceremonies. Keep encrypted authority and Windows
signing-key backups offline and verify restoration. Changing the manifest key or Azure profile requires
an explicit trust transition. Routine certificate renewal within the same Azure profile preserves its pin.

## Validation

Unit tests cover activation/pin boundaries and existing save/microphone barriers.
Stable acceptance uses Sandbox-only loopback HTTPS. It requires matching engineering
builds, 1.0.1 candidate packages and a prebuilt test feed with valid metadata and a
matching bootstrap root. Use the separate local fixture mode for ordinary loopback testing.
The stable acceptance opt-in is absent from production builds. The harness checks
single consent, declined actions, pause/reopen/resume, Windows signatures,
failed-start rollback, autosave, installer options and safe closing during commit.
Keep that evidence distinct from physical microphone tests and native ARM64/x86
installer execution. Public publication remains conditional on passing validation.
