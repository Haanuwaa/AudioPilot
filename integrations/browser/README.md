# AudioPilot browser extension

This directory builds the optional WebExtension for Edge, Chrome, Firefox and Floorp.
It runs locally with the [Windows companion bundled in the MSI](../../AudioPilot.BrowserHost/README.md).
The main extension has no audio capture permission. The [speech lab](#isolated-speech-experiment) in
[`experiment/`](experiment) builds separately. The extension and reviewer source builds exclude the lab,
its model and its `tabCapture` permission.

## Build and load

From the repository root with PowerShell 7.2 or later and Node.js 22 or later, run:

```powershell
node --test "integrations/browser/tests/*.test.js" integrations/browser/experiment/detector.test.js
pwsh -File integrations/browser/build.ps1
```

The build creates unpacked folders and versioned ZIPs under `artifacts/browser`.
It copies the app's tray artwork and emits eight browser locales. Both browser packages use the
three-part version from [manifest.json](manifest.json), independent of the desktop version in `Version.props`.
It uses a file allowlist for the ZIPs. Building does not change your browser or register the companion.

1. Install the matching MSI and enable **Settings → Global shortcuts → Media → Browser connection**.
2. In Edge or Chrome, enable developer mode on the extensions page and load the unpacked
   `artifacts/browser/chromium` folder.
3. For Firefox or Floorp development, use **This Firefox → Load Temporary Add-on** under
   `about:debugging` and select `artifacts/browser/firefox/manifest.json`. Temporary installs end on browser restart.
   Use a separate development profile and the Gecko ID from the current build.
   A signed package with a different ID cannot connect.
4. Open an ordinary HTTP or HTTPS page. Open AudioPilot from the browser toolbar and use **Pin this tab to AudioPilot**.
   The popup indicates success after the desktop app acknowledges the selection.
   A pinned tab can still lack a controllable player. The popup reports this separately and updates
   when a player becomes available.
   The suggested shortcut is **Ctrl+Shift+Y** where the browser allows it.

These are development packages. Production distribution requires browser-specific review and signing.
The Chrome Web Store public key gives unpacked builds in Chrome and Edge the same ID as the Chrome draft.
It cannot sign a package.
For local store drafts, use [the submission checklist](STORE.md). Store identities need separate
verification against the companion, bundled manifests and development registration script before distribution.

## Permissions and lifetime

The [privacy notice](PRIVACY.md) ships in both archives. Before a store submission,
compare the [public copy](https://haanuwaa.github.io/AudioPilot/browser-privacy.html) and listing disclosures
with the submitted version.
[Chrome requires disclosure of local processing](https://developer.chrome.com/docs/webstore/program-policies/user-data-faq).
[Mozilla includes native messaging in its data policies](https://extensionworkshop.com/documentation/publish/add-on-policies/).
The Firefox manifest declares browsing activity (hostname), website content (title)
and website activity (playback state). Only the optional browser name uses technical
data permission. The extension checks consent and individual site access separately.

- `activeTab` and `scripting` enable a temporary, user-selected page. A new document gets a new opaque ID.
  Closing the document, changing the selected player or disconnecting the companion ends temporary sharing.
- **Always share tabs from this site** asks the browser for the specific protocol and hostname across ports.
  This authorizes other tabs on that site, including future visits. Clear the checkbox to stop automatic sharing.
  Unpinning alone leaves a granted site available to the mixer and routines.
- Private tabs, internal pages, wildcard grants and cross-origin frames are excluded. There is no history permission.
  Up to 32 approved documents participate per connection. The popup reports a full connection
  without evicting a shared document. Close one or remove an automatic grant before retrying.
  **Manage shared sites** reads exact grants from the browser, including sites with no open tabs.
  Removing a grant does not require opening the website or connecting to the desktop.
  If access cannot be verified, the checkbox shows an indeterminate state. Open the list again
  to refresh it or check the browser's extension permissions.
- `alarms` schedules a one-time reconnect to the local companion after a prolonged outage.
  A long JavaScript timer alone can be lost when a Chromium worker goes idle.
- `nativeMessaging` sends tab state to `com.audiopilot.browser`. This includes a hostname, ephemeral media title,
  playback state, time, volume and browser audio flags. Page titles can contain private information.
  The extension uses the address locally to identify the site and does not send the page URL.
- Automatic sharing uses the browser's permission store. The extension does not write a browsing database,
  contact a remote service or register a background service on Windows.

Media commands normally operate on one unambiguous top-level HTML audio or video element.
Pausing a single player through AudioPilot keeps seeking available on a seekable timeline.
On multi-player pages, an explicit pause remembers the element and source for playback only.
A removed player or changed source cannot transfer resume to another idle player.
On `https://www.nts.live`, pausing detaches the stream. Edge may retain the old blob address even
when the media element is empty. AudioPilot checks for a replacement source before it uses the
original visible channel control once per Play request. It verifies the player and channel after
restart. It never navigates to a saved stream address.
Worldwide FM uses a live player outside the document. On `https://www.worldwidefm.net`,
AudioPilot checks the dedicated live toggle and its loading and playback states. Start playback
on the site first. AudioPilot only resumes the same control after it has confirmed a pause.
An archive player, conflicting media or a missing or ambiguous toggle prevents control.
The live toggle provides no seeking, elapsed time or volume. Use a pin or a preferred website
to target it directly. Neither radio integration constructs stream addresses or searches for generic buttons.

Play can be blocked by autoplay policies. Seeking requires loaded metadata and a usable finite range
containing the current position.
Recognized YouTube ad breaks and in-progress seeks are excluded. A late event from a different
source cannot confirm a jump. Custom players such as Spotify Web can expose transport buttons
that operate a remote device. The extension leaves these alone and ignores muted looping Spotify videos.
For direct players, next and previous require a matching YouTube or YouTube Music player outside a recognized ad break,
Apple Music's main audio element and a single playback bar on `https://music.apple.com`, or a playing
Bandcamp album on an artist subdomain with a single current row and a visible transport control.
YouTube Music can use either the original playback bar or the mini-player. If both match, the
command is refused. Album play buttons and generic website navigation controls are never used.
A successful button click does not guarantee a new track. Tab mute and audible state are browser-level.

On `https://soundcloud.com`, the [SoundCloud adapter](soundcloud.js) checks for a single player bar,
an advancing clock and unmuted tab audio. A second audible shared SoundCloud tab in the same
browser profile blocks control. Tabs outside the current sharing scope are never inspected.
It checks the track link locally to distinguish tracks with identical titles. A pause can only be
reversed for 30 seconds on the same player, track and clock, after the tab goes quiet.
Manual interaction resets that permission. No generic button, seek or volume fallback is used.

After the first nonempty snapshot, a supporting desktop sends a capabilities message with
`version: 1`. Optional flags include `indirectTracks` and `unconfirmed`.
Without `indirectTracks`, the extension omits skip bits for SoundCloud.
With `unconfirmed`, a click without a verified outcome can be reported immediately. Otherwise
the desktop uses its existing timeout. Neither path retries the click.
Only a connection that received the capabilities message includes `controls` in tab snapshots. The bits are
play/pause (1), seek (2), previous (4) and next (8). Zero means tab mute only. Missing means unknown.
This is a display hint. A command always checks the current document, player and applicable controls.
No new browser permissions are needed.

### Volume and mute

The extension can mute a tab without changing the website's volume. The mixer volume slider controls
the browser's Windows audio session. The companion still reads the element volume field to distinguish
a direct player from a page with only site controls. The field is read-only.

## Validation

The [test suites](tests) cover the popup, background worker, media controls, live radio and manifests.
Run a single suite with `node --test integrations/browser/tests/popup.test.js`, for example.
The Node tests simulate the extension messaging and DOM boundaries, including permissions, revocation,
startup races, rapid pin changes, timeouts, navigation, multiple players and 1, 10, 50 and 200 tab fixtures.
The serialization timings cover JavaScript snapshots only. Measure browser rendering, native messaging and
desktop latency separately.

For a clean automated test profile, use:

```powershell
pwsh -File integrations/browser/build.ps1 -TestOrigin http://localhost
```

This creates separate `artifacts/browser-test` folders with an HTTP localhost grant for test fixtures.
Never distribute that build. Exercise two tabs, seek forward and backward twice, pause, mute, unmute,
switch pins from the desktop, close the tab, then disconnect the companion. Verify an unrelated player
never receives commands. Repeat with an ordinary user-granted site before distribution.

The matching desktop sends an absolute deadline for each command. Both the extension and the
page check it before acting. A browser API call already submitted can still complete late.

For a longer check, leave an unselected tab paused at a known position. For eight minutes,
alternate status, play, forward and backward seek, mute, unmute and
pause in the selected tab. Check the spectator's position, mute and volume throughout. Delay
one status reply past the command deadline in a test copy. Expect that read to fail, the next
one to succeed on the same document, and the stale reply to be ignored. A timed-out playback
change must never be replayed. Verify that closing the browsers releases all peers and companions.

Compare Chrome and Edge under the same load, using default browser scheduling and one active
command per second per browser. Record end-to-end and in-extension times separately. Include
rejected and unconfirmed operations in the failure count. Browser throttling overrides are
diagnostic controls only. Keep them out of the shipping configuration.

For site checks, distinguish a command acknowledgement from an observed change in video identity.
Use a finite video and a live stream. Verify playback, seeking within a seekable range and a safe
refusal when the page provides no player. Repeat after the site's ads or track transitions finish.
Record aggregate outcomes without saving account details, browser profiles or media titles.

For SoundCloud, start the first track in a two-track playlist and pin only that tab. Check
`browser status --json` for playback and navigation without seek. With a different tab in front,
pause, wait for the tab to become silent, resume, then test Next and Previous. Check completed
commands in `diagnostics history --type media --json --redact`. Verify the actual player as well,
since Previous may restart a track. A pause on the site must leave AudioPilot unable to resume it.

## Isolated speech experiment

Build the separate Chromium-only development extension with:

```powershell
pwsh -File integrations/browser/experiment/build.ps1
```

Load `artifacts/browser-speech-lab` unpacked in a disposable browser profile. Play synthetic test speech
from an HTTP page on localhost or 127.0.0.1. Open the lab popup and choose **Start test**.
Keep the popup visible for up to 15 seconds. Closing it, changing tabs or navigating ends the test.
The test uses the default output and may briefly interrupt playback or change its routing.

The experiment processes 512-sample mono frames at 16 kHz with the app's
[hash-pinned Silero VAD model](../../docs/SPEECH_MODEL.md). Its JavaScript implementation is checked against
the same reference scores as the desktop detector. At most two frames are outstanding. Gaps reset recurrent state.
Only aggregate counts and the current score are shown. No microphone, recording, native bridge or routine is involved.
The score threshold helps verify signal flow. It is not a calibrated accuracy metric or the desktop speech gate.

[Chromium tab capture](https://developer.chrome.com/docs/extensions/reference/api/tabCapture)
redirects normal playback. Latency, output selection, recovery and battery impact need further testing.
Firefox's [captureTab](https://developer.mozilla.org/en-US/docs/Mozilla/Add-ons/WebExtensions/API/tabs/captureTab)
returns an image. The [full-tab API request](https://bugzilla.mozilla.org/show_bug.cgi?id=1391223) remains open.
[Element capture](https://developer.mozilla.org/en-US/docs/Web/API/HTMLMediaElement/captureStream)
cannot guarantee coverage of Web Audio, multiple players or cross-origin frames. Keep the experiment separate
until it can preserve playback and reliably respect user consent.
