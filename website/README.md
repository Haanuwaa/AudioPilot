# Project Website

The public project home is [haanuwaa.github.io/AudioPilot](https://haanuwaa.github.io/AudioPilot/).
The site uses HTML, CSS, and a small script for screenshot and architecture selection. There are no npm dependencies,
external fonts, analytics scripts, cookies, or browser requests to the GitHub API.

## Languages and browser pages

The build generates the home, browser setup, desktop privacy and extension privacy pages in 18 languages.
English keeps the original URLs. Other languages use directories such as `ar/`, `pt-BR/` and `zh-Hant/`.
The globe switches languages on the same page. On the home page, the menu can suggest a browser language
and preserve a section such as `#download`.
It never redirects visitors automatically or stores their choice. Bookmark a translated URL to return to it.
The menu follows the desktop selector's native names and order. English is first, followed by the other
Latin-script names alphabetically, then the remaining scripts. The two Chinese variants stay together.
Only the app offers **System default**. The suggested website link is separate from this stable list.

Edit [the English catalog](locales/en.json) and its translations in `website/locales/`. The four HTML files are
templates. Keep placeholders such as `{version}` and `{pin}`, along with paired markers such as `[1]…[/1]`.
The [renderer](render.ps1) escapes text, supplies links and reads setup labels from desktop and extension resources.
Keep commands, flags, filenames and verification results literal. Check the Arabic version with both short and
long device names and make sure PowerShell samples remain left to right.

Use `privacy.html` for the desktop application and `<locale>/privacy.html` for translated copies.
The [desktop policy template](privacy.html) uses localized controls for stopping speech analysis, removing an
OBS password, clearing the Stream Deck path and revoking browser access.
Check [the desktop privacy checklist](../docs/MICROSOFT_STORE.md#privacy-review-checklist)
when changing data flows, installation, or updates.

The English `browser-privacy.html` comes from the extension's [privacy notice](../integrations/browser/PRIVACY.md).
When it changes, update the matching catalog paragraphs in every language. The build compares the English catalog
with the packaged notice. Have a fluent reviewer check the meaning of each translation before release.
Each translated notice links to the English original. Setup and privacy work without JavaScript.

The MSI links to `browser.html#chrome` and `browser.html#firefox`. Keep both anchors stable.
When a listing goes live, add its verified URL to the renderer and update the corresponding availability
paragraph in every catalog.
See the [browser review checklist](../integrations/browser/STORE.md#identity-and-release-gates).

## Preview and validation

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
The language menu always covers the website translations. The download's language list can be shorter.
Never publish the repository root or a data folder.

Run `pwsh ./scripts/validate-web.ps1` for the local build, navigation, recovery and integration checks.
Preview small and large screens in both color schemes. Check the language menu, tab navigation, script-free
download instructions and the SHA-256 command after changing architecture or package.

## Deployment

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

The gallery groups eight views in two rows, switching to four rows when its column is narrow or text is enlarged.
Without JavaScript the descriptions stack and only the Quick Mixer caption appears under its image.
Full-size screenshot links open an in-page native `<dialog>` preview with a direct PNG fallback.
CSS and JavaScript URLs include their content hashes so
a new layout requests the matching assets. The PowerShell examples compare files locally with GitHub release asset
digests. Files stay on the local PC. The x64 installer check remains usable without JavaScript.

Keep benchmark values, hardware details and graphs in the [performance guide](../docs/PERFORMANCE.md).
The site links to that guide from the footer.

## Preview images

English reuses the [documentation screenshots](../docs/images/) and `website/og-card.png`.
For each other language, keep the following files under `website/previews/`, prefixed with the language code
and a hyphen, for example `ar-volume_mixer.png`.

- `dark.png` and `light.png` show Output and Input at 968 × 1050. Keep the same dimensions for the
  English `main_window_dark.png` and `main_window_light.png` so every page reserves the right space.
- `volume_mixer.png`, `recording_mixer.png`, `routines_dashboard.png`, `settings.png`, `device_picker.png`,
  `diagnostics.png`, `mix_balance.png`, `now_playing.png` and `routine_editor.png` show the corresponding views.
  For the compact panels, set `AUDIOPILOT_FEATURE_SHOTS` to a temporary directory and run
  `BalanceAndShortcutsFitAllLanguages`, `PlayerPanelUsesAvailableControlsAndPreservesMissingPin` and
  `EndpointPickerAndActiveRouteCuesShareExistingMixerRows`. Use the `balance-Dark-<locale>`,
  `now-playing-Dark-<locale>` and `routes-Dark-<locale>` captures. The last supplies `quick_mixer.png`
  with sample meter readings. The Mixers panel links to the full Output mixer as well.
  For both routine views, show the same saved Steam Big Picture example as the [guide](../docs/USER_GUIDE.md).
  Size the window to show the last option and the activity row without a large empty area below them.
- `og-card.png` is a 1200 × 630 social preview. Keep its title and summary in sync with the home page.

Capture the actual localized controls with fictional devices, sessions and diagnostics. Leave enough height
for wrapped rows and check the last item in each list. Verify the enlarged images as well as the embedded
previews. Each page references only its own language's images.

## Optional staging feed

When `UPDATE_STAGING_PAGES_ENABLED` and `UPDATE_STAGING_ROOT_SHA256` are configured on the repository,
`.github/workflows/website.yml` also runs `scripts/attach-update-staging-feed.ps1` after building the site to verify
and attach the optional public staging updater feed under `updates/staging/`.
