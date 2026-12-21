# Browser store review

The extension needs a compatible AudioPilot for Windows build and its
[MSI-bundled native companion](../../AudioPilot.BrowserHost/README.md). Prepare updates locally
and keep existing store reviews intact until a new submission is authorized.
Verify signed downloads and the native connection before adding store links to the setup page.

## Listing copy

### AudioPilot

Choose which browser tab your AudioPilot media shortcuts control on Windows.

Pin a tab from the toolbar, switch to another app and use your AudioPilot shortcuts to play,
pause or seek. You can also mute a shared tab in Quick Mixer. To use the same site regularly,
turn on **Always share tabs from this site**. This also lets your local routines respond when
a tab on that site makes sound. Open **Manage shared sites** to review or remove access
without returning to the site.

Requires the AudioPilot desktop app and browser companion for Windows. Playback commands
depend on the player. Sites that hide their player or control another device may support
only tab mute and audio activity. Private windows are excluded.

The extension shares the hostname, available title and playback information with AudioPilot
on this PC. It has no audio capture, microphone access, analytics or remote service.

## Local packages

Run these commands from the repository root. The build has no upload or signing step.

```powershell
node --test "integrations/browser/tests/*.test.js" integrations/browser/experiment/detector.test.js
pwsh -File integrations/browser/build.ps1 -StoreDraft
pwsh -File integrations/browser/build-review-source.ps1
web-ext lint --source-dir artifacts/browser-review/firefox
```

Set the extension version in [manifest.json](manifest.json) for both stores. Verify the actual
compatible desktop MSI and its checksum in the reviewer instructions. Its version can differ.
Use the two versioned `-draft.zip` files in `artifacts/browser-review`. The same Chromium archive
is the Chrome Web Store input for both Chrome and Edge. The build excludes the public key and verifies
the archived manifest and file list. Save the generated `SHA256SUMS.txt` with the submitted archives.
The Firefox draft uses `audiopilot@haanuwaa.github.io`. Select desktop Firefox on Windows.
The build rejects a mobile target. The review script exports only the inputs needed to build
the extension, extracts them in isolation and checks the rebuilt Firefox ZIP against the draft.
Attach the separate Firefox source archive only in the reviewer source field.
Keep the development archives, local test profiles and speech experiment out of submissions.

For the [Chrome listing](https://developer.chrome.com/docs/webstore/cws-dashboard-listing),
use the 128 px app icon, a 440 by 280 promotional tile and 1280 by 800 screenshots of the toolbar
and desktop controls. Use a demonstration profile with no personal browsing information.
Review each locale against the built popup. The desktop and extension ship eight UI languages.

### Mozilla listing preparation

Keep the listing text, desktop Firefox ZIP and reviewer source together locally. In the
[Mozilla listing flow](https://extensionworkshop.com/documentation/publish/submitting-an-add-on/),
continuing after validation can create the add-on and version before the listing details step.
An incomplete submission is not a reliable way to save editable copy. Self-distribution
uses a version too. Use the listed channel when ready to submit.

- **Name** AudioPilot
- **Proposed URL slug** `audiopilot-for-windows` (confirm availability in the Developer Hub)
- **Summary** Control a Firefox tab with AudioPilot media shortcuts on Windows.
- **Category** Music & Video
- **License** MIT
- **Support** [AudioPilot issues](https://github.com/Haanuwaa/AudioPilot/issues)
- **Website** [AudioPilot for Windows](https://haanuwaa.github.io/AudioPilot/)
- **Privacy policy** Use the [packaged notice](PRIVACY.md).
- **Reviewer notes** Include the [walkthrough](#reviewer-walkthrough), the source ZIP build
  instructions and a working link to the matching MSI. Make the Windows desktop dependency
  clear in the listing. Use Firefox or Floorp screenshots with sample tabs.

## Desktop distribution

- For personal testing, use the unpacked or temporary installation in [the build guide](README.md).
  Store publication is unnecessary for these tests.
- Use one Chrome Web Store listing for Chrome and
  [Edge with other stores allowed](https://support.microsoft.com/en-us/edge/add-turn-off-or-remove-extensions-in-microsoft-edge).
  Edge uses the same extension ID but still needs its own Windows native messaging registration.
- Use one listed desktop extension on [Mozilla Add-ons](https://extensionworkshop.com/documentation/publish/signing-and-distribution-overview/)
  for Firefox and Floorp. An unlisted XPI has no public store page. Reserve the intended version
  for the listed submission. Do not use that ID and version for an unlisted rehearsal.

**Mozilla validation.** The package targets desktop Firefox 140 or later. The validator may also check
the mobile version of the consent field and report `KEY_FIREFOX_ANDROID_UNSUPPORTED_BY_MIN_VERSION`.
This warning concerns a platform the package excludes. Keep the [desktop-only manifest](https://developer.mozilla.org/en-US/docs/Mozilla/Add-ons/WebExtensions/manifest.json/browser_specific_settings)
and verify that the warning refers specifically to `data_collection_permissions`. Investigate other warnings separately.

## Permission and privacy review

| Permission | Reason |
| --- | --- |
| `activeTab` | Let the user pin the current page without granting permanent site access. |
| `scripting` | Run packaged player controls in the selected top-level document in an isolated environment. |
| `nativeMessaging` | Exchange tab state and media commands with the local Windows companion. |
| `alarms` | Retry an interrupted native connection when an approved document remains open. |
| Optional HTTP and HTTPS host access | Let users enable a specific protocol and hostname across ports, including future visits. |

The site build renders the [privacy notice](PRIVACY.md) at `browser-privacy.html`.
Before submitting, verify that `https://haanuwaa.github.io/AudioPilot/browser-privacy.html` is live,
readable without signing in and includes the notice from the submitted archive. The website
also includes the [Chrome Limited Use statement](https://developer.chrome.com/docs/webstore/program-policies/limited-use).
Check that statement on the live page before submission. Use the privacy URL on each listing.
Disclose local processing of browsing activity, website content and playback activity. Titles
may be sensitive. Browser identification is optional on Firefox. Match the dashboard answers
to the manifest and actual behavior, including the native bridge. There is no remotely hosted
executable code. See the [Chrome disclosure FAQ](https://developer.chrome.com/docs/webstore/program-policies/user-data-faq)
and [Mozilla add-on policies](https://extensionworkshop.com/documentation/publish/add-on-policies/).

## Identity and release gates

1. Verify the Chrome Web Store ID `hniclfljlhijggfocndcmmhjfoghnjhf` against the signed extension in both
   browsers. The public key in the development manifest reproduces that ID for local tests. See [Chromium identity](https://developer.chrome.com/docs/extensions/reference/manifest/key)
   and [Edge native messaging](https://learn.microsoft.com/en-us/microsoft-edge/extensions-chromium/developer-guide/native-messaging).
   For Firefox, confirm the [Manifest V3 add-on ID](https://extensionworkshop.com/documentation/develop/extensions-and-the-add-on-id/)
   in the draft matches the ID registered to the publisher on AMO. The draft alone does not reserve it.
   Verify the signed XPI in Firefox and Floorp. Use a separate profile for temporary installs.
2. Pair the exact verified IDs in `BrowserTransport.ValidCaller`, both native manifests in AudioPilot.BrowserHost and `scripts/register-BrowserHost.ps1`.
   Test each store identity, both registered and unregistered, and rejection of unrelated IDs.
   Keep Chromium development IDs out of the production allowlist. Never permit wildcard origins.
3. Provide the compatible MSI with its bundled companion, source revision, build instructions,
   support link and privacy URL to the reviewers. Confirm the public privacy page works without
   signing in and matches the notice shipped in the extension. Verify install, repair, opt-in,
   disable and uninstall on Windows. For native ARM64, run the Release Artifacts workflow with
   the signed checksums input empty on the exact candidate revision. Check the ARM64 smoke
   results and separately test a signed extension launching the installed companion.
   Check the installed desktop build and extension agree on the command deadline field.
4. Deploy the [setup page](../../website/browser.html) with the desktop release. Check the
   `#chrome` and `#firefox` destinations from the installed app. Keep each availability
   message until that listing is publicly installable. Verify the Chrome ID and the final
   Mozilla listing slug in a signed-out browser. Replace each message with the verified
   link independently. Never link to a dashboard, search result or unlisted XPI.
5. Repeat the checks below on each store-signed build. Keep the package hashes, results and date
   with the release evidence. Publishing requires a separate decision.

## Reviewer access

Prefer a desktop-first release. Keep the extension packages, screenshots and disclosure
answers frozen while validating the desktop candidate. After the signed desktop release,
download the x64 MSI from the public release without credentials. Compare its SHA-256 with the
approved release record, then check the companion in a clean Windows profile. Use the exact
asset URL and digest in both sets of reviewer instructions. Version and filename alone do
not identify a particular build. Never use a local test MSI digest for the published file.

For earlier review, a revocable, read-only HTTPS link to just the approved MSI can be provided
in reviewer notes with permission from the release owner. Anyone with a bearer link can download
it. Test access signed out, keep it valid through review and revoke it afterward. Keep private
links out of listings, source ZIPs, screenshots, issues, CI logs and version control.

- **Chrome** Use [Test instructions](https://developer.chrome.com/docs/webstore/cws-dashboard-test-instructions).
  When authorized to submit, choose [deferred publishing](https://developer.chrome.com/docs/webstore/publish)
  if a separate launch decision is needed.
- **Firefox** Include the instructions in reviewer notes and the reproducible source ZIP in its
  own field. Treat a [listed submission](https://extensionworkshop.com/documentation/publish/submitting-an-add-on/)
  as a publication decision. Approval can make it public immediately.

## Firefox package comparison

Check the version history for the registered ID before submitting. A successful local build
does not guarantee that a version is available. [Mozilla reserves uploaded version numbers](https://blog.mozilla.org/addons/2016/03/09/amo-updates-on-version-number-re-use/)
even for unlisted builds and disabled or deleted versions. Keep the signed XPI separate from
new local builds. Always compare against the original submission, even when filenames match.

Keep the exact submitted ZIP and record its SHA-256 before upload. For the XPI returned by Mozilla,
run the following from the repository root with those values:

```powershell
./integrations/browser/compare-firefox-package.ps1 -Draft $submittedZip -DraftSha256 $uploadHash -Xpi $downloadedXpi
```

This compares every payload file by name and digest, excluding only recognized signing metadata.
Only `manifest.json` permits line-ending normalization and one final newline difference.
It does not authenticate the signature. Use a clean release Firefox profile with normal signature
enforcement and check the installed ID, version and native connection. Repeat in Floorp.

## Reviewer walkthrough

1. In a clean Windows x64 user profile, install the matching MSI. Launch AudioPilot normally
   from Start and enable **Settings → Global shortcuts → Media → Browser connection**.
   Check for the waiting status. The portable edition has no companion. Assign a Play/pause
   shortcut in Media and apply settings.
   Open two regular browser tabs containing different finite HTML videos.
   No account or streaming subscription is required.
2. Start the first video and choose **Pin this tab to AudioPilot**. Verify the selected hostname
   in Quick Mixer. Pause or seek using a configured media shortcut. Check the second tab is unchanged.
3. Mute and unmute the shared tab. Close it. A shortcut must leave the other player alone.
   Clear the unavailable pin in AudioPilot before continuing.
4. On a regular page, enable **Always share tabs from this site** without pinning.
   Open another page on the same site. Verify both appear. From a different site, open
   **Manage shared sites** and remove the first site. Both pages should disappear from AudioPilot
   while still open in the browser. Private windows should never appear.
5. Disable the connection in Media settings. Check that shared tabs disappear. Re-enable and uninstall the MSI.
   Verify that another installation's registrations are preserved.
