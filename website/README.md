# Project Website

The public project home is [haanuwaa.github.io/AudioPilot](https://haanuwaa.github.io/AudioPilot/).
The site uses HTML, CSS, and a small script for screenshot and architecture selection. There are no npm dependencies,
external fonts, analytics scripts, cookies, or browser requests to the GitHub API.

The build renders `browser-privacy.html` from the extension's [privacy notice](../integrations/browser/PRIVACY.md).
Edit that Markdown file to update both the packaged notice and the script-free website page.

The MSI links to `browser.html#chrome` and `browser.html#firefox`. Keep both anchors stable.
Update each availability paragraph with its verified store link when the listing goes live.
See the [browser review checklist](../integrations/browser/STORE.md#identity-and-release-gates).

Build from the repository root with PowerShell 7 and an authenticated GitHub CLI. The local preview uses Python 3.

```powershell
New-Item -ItemType Directory -Path artifacts -Force | Out-Null
gh api repos/Haanuwaa/AudioPilot/releases/latest > artifacts/website-release.json
if ($LASTEXITCODE -ne 0) { throw 'Could not read the latest published release.' }
pwsh ./scripts/build-website.ps1 -ReleaseMetadataPath artifacts/website-release.json -UseReleaseTag
python -m http.server 8765 --bind 127.0.0.1 --directory artifacts/website/public
```

Open `http://127.0.0.1:8765/`. The builder reuses the app logo and documentation screenshots, and derives version,
download URLs, sizes and SHA-256 hashes from the published release. `-UseReleaseTag` reads the language catalog
filenames at the published tag for the FAQ, hero and structured data. Omit the switch for an offline preview of the
checked-out translations with previously saved release metadata. The builder rejects missing or unfinished packages,
missing checksums, invalid hashes, preview releases and unexpected download URLs. It rejects linked output roots
and ancestors, linked files or directories, and unexpected output entries before creating or copying content.
Never publish the repository root or a data folder.

`.github/workflows/website.yml` validates website changes on pull requests using fixture releases. PR checks use
read-only permissions and do not upload or deploy a site. Production builds check out `main`, then read the latest
published stable release. The `github-pages` environment permits deployments from `main` only.
Source changes on `main` and manual runs from `main` also refresh the site.

A stable release's **published** event requests a `workflow_dispatch` on `main`, and `.github/workflows/release-artifacts.yml`
also dispatches `website.yml` explicitly in its `refresh-website` job after verified publication (because GitHub
suppresses ordinary `release: published` events emitted by `GITHUB_TOKEN`). That short request job has `actions: write`;
it does not check out release-tag files, and the deployment job remains on the approved `main` ref. No additional token
or secret is required.

Production deployments finish before the next one starts. PR checks have separate concurrency groups and cancel
obsolete checks for the same PR. The website has its own deployment and does not add work to application release gates.

For a manual refresh, use **Run workflow** on `main` (leave **Recovery attempt** unchecked), or
`gh workflow run website.yml --ref main --repo Haanuwaa/AudioPilot`. This starts a fresh run without a commit.
After a confirmed Pages `deployment_failed` response, the workflow can request one fresh run automatically.
Only the recovery job receives `pages: read` and `actions: write`; it has no Pages deployment or OIDC write permission.
The original run stays failed. The fresh run repeats the build checks and cannot request another recovery.
Content failures, missing deployment creation, unreadable status, pending/cancelled states, and rerun attempts do not
trigger automatic recovery. A failed dispatch is reported without resending an ambiguous request.

Run the focused build checks with `pwsh ./scripts/tests/test-website.ps1`. To exercise navigation and recovery
without a browser or deployment, run the following command.

```powershell
node --test scripts/tests/pages-recovery.test.mjs scripts/tests/website-navigation.test.mjs
```

These tests simulate mobile menu interactions, package verification, clipboard updates and HTTP responses.
The main docs check also validates website links to sections in the repository guides.

The presentation uses system fonts and a restrained audio-equipment/manual style. Preview copy and captions share grid
cells when JavaScript is enabled (and stack readably when JavaScript is disabled). Full-size screenshot links open an
in-page native `<dialog>` preview with a direct PNG fallback. CSS and JavaScript URLs include their content hashes so
a new layout requests the matching assets. The PowerShell examples compare files locally with GitHub release asset
digests. Files stay on the local PC. The x64 installer check remains usable without JavaScript.

Keep benchmark values, hardware details and graphs in the [performance guide](../docs/PERFORMANCE.md).
The site links to that guide from the footer.

The gallery includes Mixers, Routines (with a routine-editor screenshot), Microphone, Device Picker, Diagnostics, and
Settings, plus a `1200x630` OpenGraph card (`website/og-card.png`). Screenshots share the documentation's sample
devices and applications so updating screenshots does not require duplicate website copies.

When `UPDATE_STAGING_PAGES_ENABLED` and `UPDATE_STAGING_ROOT_SHA256` are configured on the repository,
`.github/workflows/website.yml` also runs `scripts/attach-update-staging-feed.ps1` after building the site to verify
and attach the optional public staging updater feed under `updates/staging/`.
