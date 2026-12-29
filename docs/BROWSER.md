# Browser media controls

AudioPilot works without a browser extension. For ordinary play, pause and track shortcuts,
[Preferred player](USER_GUIDE.md#preferred-player) uses Windows media sessions.
Use the optional integration if you want to target a particular tab or trigger routines from
a website's audio.

## Control just the current tab

The extension's toolbar popup works even when AudioPilot is closed. On a regular web page,
use **Mute tab** or **Unmute tab** for the whole tab. When the extension recognizes one audio
or video player in the main page, the button shows **Play** or **Pause** and follows playback
changes while the popup is open. If **Play / pause** is disabled, follow the message above
the buttons. You may need to start playback on the page or choose between several players
using the site's controls. You can still mute the whole tab.

The popup checks again when you click. If the page changes and the controls disappear,
reopen the popup on the new page. If playback takes a while to start, check the player
before trying again. Embedded players and live calls may be unavailable.
On Spotify, SoundCloud, NTS and Worldwide FM use the site's
playback controls. The popup offers only tab mute on those sites.

These buttons don't pin the page or grant ongoing access. A tab you already share stays shared.

## Connect to AudioPilot for shortcuts and routines

1. The MSI includes a Windows companion. It starts disabled. In **Settings → Global shortcuts →
   Media → Browser connection**, select **Enable** to register it for your Windows account.
   This takes effect immediately, independently of Apply or auto-save. Portable builds omit the
   companion and the connection controls. Importing settings cannot opt you in.
2. Install the extension in each desktop browser profile where you want tab controls.
   Installing it alone does not share any tabs. Private windows are excluded.
3. Pin a page in the toolbar to share just that document. Separately, you can let a site share
   all matching tabs, including future visits. A site permission stays in effect after unpinning.
   Clear **Always share tabs from this site** to stop automatic sharing.
   If the browser hides the tab address after you remove access, reopen the popup on that page
   to pin it again.
   If AudioPilot can't verify site access, check the extension's permissions in the browser.

The popup follows your browser's language and system appearance by default. Select the
information icon to open **Settings and help**. Choose a language or theme, check the
assigned shortcut or open troubleshooting. These preferences stay in this browser profile.
They do not affect site access, the desktop app or other profiles.

### Finding the extension

The installed app links to the AudioPilot setup page from **Browser connection**. Under **Get the extension**, choose
**Chrome** or **Firefox** to see availability and the verified store link when available.
Enabling or refreshing the connection never opens a website. An idle extension
and a missing extension can both show **Waiting for a shared tab**. If you already installed
the extension, open its toolbar menu on the page you want and pin that tab.

- **Chrome** covers the Chrome Web Store for Chrome and Edge. Edge may ask you to
  [allow extensions from other stores](https://support.microsoft.com/en-us/edge/add-turn-off-or-remove-extensions-in-microsoft-edge).
- **Firefox** and Floorp use [AudioPilot on Mozilla Add-ons](https://addons.mozilla.org/firefox/addon/audiopilot-for-windows/).

Other Chromium and Firefox browsers may work if they accept the same extension ID,
support native messaging and use one of the Chrome, Edge or Mozilla registrations
on Windows. To check, pin a regular tab and look for its hostname in Quick Mixer.

Links open in your default browser. To install in another browser or profile, copy the listing
address into that browser. Check the publisher before installing. AudioPilot never scans your
browser profiles or changes browser permissions. Managed browsers may restrict installations.

### Why the portable edition omits browser registration

[Chrome](https://developer.chrome.com/docs/extensions/develop/concepts/native-messaging),
[Edge](https://learn.microsoft.com/en-us/microsoft-edge/extensions-chromium/developer-guide/native-messaging)
and [Firefox](https://developer.mozilla.org/en-US/docs/Mozilla/Add-ons/WebExtensions/Native_manifests)
find the companion through Windows registry entries that point to files on disk. A
[volatile registry key](https://learn.microsoft.com/en-us/windows/win32/api/winreg/nf-winreg-regcreatekeyexw)
can outlive the process that created it. Moving a portable copy after a crash could leave a
browser pointing at its old location. The installed edition owns a stable path and handles
registration cleanup during uninstall. Ordinary Windows media shortcuts work in both editions.

### Connecting the installed app

Run AudioPilot and the browser normally under the same Windows account. Neither needs administrator
privileges. If **Browser connection** warns that AudioPilot is running as administrator, exit
AudioPilot, reopen it normally and pin the tab again. Leave the browser at normal privileges.

The companion never installs an extension. The extension never installs or starts the desktop app.
If the desktop app is closed, automatic sharing can retry the connection when you open it again.

## Set up a development build

Use the matching local MSI and [browser extension](../integrations/browser/README.md).
Use this path for local testing before store approval. A development build needs the same
extension identity as the companion in the MSI.
Review the [extension privacy notice](../integrations/browser/PRIVACY.md) before enabling it.

If **Browser connection** is missing, check which copy of AudioPilot is running. Launch the
installed app from Start after closing any other copy, including one minimized to the tray.
The portable edition explains the MSI requirement in Settings. Running from the IDE, a Release
output folder or a portable ZIP does not load the MSI companion.

1. Install the matching MSI on a local fixed drive. Start AudioPilot and enable the browser connection.
   No separate companion download, registration script or restart is required.
2. Load the Chromium extension in Edge or Chrome, or temporarily load the Firefox extension in
   Floorp or Firefox. Temporary add-ons disappear on browser restart. Firefox and Floorp
   disclose the information sent to the local desktop app during installation.
   The optional technical data choice controls whether the browser name is shown.
3. Start playback and choose **Pin this tab to AudioPilot** in the browser toolbar popup.
   **Always share tabs from this site** also shares other tabs and future visits on that site.
4. Open **Settings → Global shortcuts → Media** and assign a shortcut to **Play/pause**.
   Try it with another app focused. **Show current track** uses your existing overlay.

## Choose a target

| Choice | What happens |
| --- | --- |
| Automatic | Windows chooses a media session. |
| Application | The saved Windows player handles commands. |
| Website | Refresh the preferred player list and choose a shared hostname. Exactly one shared document must match. |
| Session pin | A Windows player or shared tab takes priority over the saved choice until you clear the pin, choose another target or exit AudioPilot. |

Open [Now playing](USER_GUIDE.md#now-playing) from the tray to see the current player.
Choosing a shared tab sends playback commands through the extension. Choosing a Windows player
uses its Windows media session, even if you saved a website as your preference.
Choose **Use playback settings** to clear either pin. Closing the panel keeps the selection.
Sharing a site alone leaves your choice unchanged.

Use **Media target for this session** in Media settings or the Output page of Quick Mixer to
select, pin or mute a shared tab. Pin and mute take effect immediately. Mute changes the browser tab
and can outlast a pin. The browser volume slider still affects the whole Windows session.

With a compatible extension and desktop app, the line below the selected tab lists the detected
player controls. **Tab mute only** means AudioPilot cannot target a player on that page right now.
Try starting playback on the site. The list can change during
ads or track changes. AudioPilot checks the player again when you press a key.

**Cycle media player** changes the target without starting playback. It skips duplicate Windows
player IDs and includes shared tabs with a directly controllable player. When at least one such tab
is available, cycling also skips generic browser sessions. You can still select a shared tab manually
in Now playing, including a site with custom controls such as SoundCloud.
Assign a keyboard, controller or MIDI shortcut, or use the [Stream Deck plugin](../integrations/stream-deck/README.md).
Use **Clear pin** or the [CLI](CLI.md) command `media unpin` to return to the saved player.

A closed tab, page reload or disconnected browser can leave an unavailable pin. Clear it or pin the new
page. This prevents a queued command from reaching another player. A pin follows the document, including
ads and track changes within the same page. If two tabs have identical names, pin from the browser toolbar.

## Lower music when a website makes sound

1. Allow the call site in the extension, for example `meet.google.com`.
2. In a routine, add an **Application** trigger and choose **While a website plays audio**.
   Enter just the hostname, without a URL path, wildcard or port.
3. Add a relative volume reduction for Spotify and enable restoration on deactivation.

To check the same state only when another trigger runs, use **Conditions** > **Check website audio**.
At least one tab on that exact hostname must be shared. Playing requires an audible, unmuted match.
The opposite requires every matching shared tab to be quiet or muted. If a browser connection fills
its 32-document limit, AudioPilot cannot confirm silence. Missing evidence skips the routine.
No additional browser permissions are requested.

Any shared, audible and unmuted tab on that hostname can activate the routine, across connected browsers.
The trigger releases when the last match goes quiet, is muted or disconnects. Browser indicators can lag.
Music and alerts can also activate this trigger. Desktop [speech detection](AUDIO_ACTIVITY.md#lower-music-during-speech)
still works at process or microphone level.

## Privacy and limitations

- For a tab shared with the desktop, the extension sends an opaque identifier, hostname, browser name,
  media title, playback and audio state to the paired app. Private windows are excluded.
  The normal extension has no capture permission. It sends no page URL or audio samples.
- Titles can contain personal information. **Hide media details** hides them in overlays.
  Close Now playing and any open lists of shared tabs before sharing your screen.
  Use `media status --json --redact` when sharing output. Settings exports include saved website
  preferences and routine hostnames. Check the contents before sharing files.
- Most sites require a single identifiable audio or video player in the top-level page.
  Autoplay rules, cross-origin frames, live streams and custom players can limit controls.
  Players inside a web component's shadow tree are outside the extension's player search.
  A muted looping video may be decorative, so AudioPilot leaves it alone.
  If playback is blocked, click Play on the page once. On pages with several players, AudioPilot
  can resume the player it paused while the same element and source are still available.
  If Play is unconfirmed while a tab buffers, check the player before retrying. AudioPilot
  keeps the pin during normal buffering and does not repeat a pending Play request.
  If a video plays inside an embedded player that the extension cannot reach, clear the pin
  and select **Automatic** to use the browser's Windows media session. Check the selected
  player first, since Windows may choose a different tab.
- NTS Radio stops its live stream on pause. When you pause through AudioPilot, Play can restart
  that channel at the live broadcast using its original button. If the restart is unconfirmed,
  check the station and use its controls to restart if needed. AudioPilot won't click again
  on its own.
- On Worldwide FM, start the live stream on the site and pin the tab or select it as your
  preferred website. Player cycling skips this stream. AudioPilot can pause it and resume
  a stream it paused. The live control exposes no position, seeking or player volume.
  Pausing through Windows can leave the site's button showing Pause. If that happens,
  use the site's button to stop the stream, then start it again. Use the pinned controls
  from then on. The overlay reports that the command was sent. The CLI treats a button response
  as accepted without confirming playback.
  While an archive player is open, AudioPilot leaves the live stream alone. Close the archive
  and start the stream again on the site.
- Next and previous use the player's own buttons on YouTube, YouTube Music, Apple Music and supported
  Bandcamp album pages. On Bandcamp, start an album on the artist's Bandcamp subdomain first.
  Track navigation requires a single playing album and a visible, enabled button in that direction.
  Apple Music requires its main audio player and a single playback bar. Album previews may have a
  different queue from full songs. A page can ignore a click or restart a track on Previous.
  Track changes and seeking are unavailable during recognized YouTube ad breaks.
  Seeking also waits for media metadata and any previous seek to finish.
  A source change or unconfirmed seek never triggers an automatic retry. Check the current position
  before trying again. Under load, a command can expire before it reaches the player.
- On SoundCloud, start playback on the site, then pin the tab. Cycle media player skips this
  site-controlled player. AudioPilot shows **SoundCloud** instead of the track title. Allow a few
  seconds for the clock to advance. AudioPilot can pause, go back or skip ahead when one shared player is
  audible and its buttons are available. Previous may restart the track. Seeking is unavailable.
  After pausing through AudioPilot, wait for the tab to go quiet. You have up to 30 seconds
  to resume the same track. If you paused on the site or interacted with the page, use the site
  to resume. During ads, sign-in prompts or competing playback you may see **Tab mute only**.
  Competing playback checks cover shared SoundCloud tabs in the same browser profile.
- Spotify Web can show working controls without exposing a player, even when signed in.
  Two tabs can show the same advancing timer while only one produces sound.
  Spotify Connect can also control another device from that tab. AudioPilot avoids those buttons.
  Tab mute and website audio activity still work for sound produced in the tab. Player cycling skips
  tabs without a controllable player.
  - For Spotify Desktop, clear any tab pin and choose Spotify as the preferred player.
  - For Spotify Web, select **This web browser** in Spotify and start playback on the site.
    Clear the pin and choose your browser as the preferred player if Windows lists it.
    This controls the browser's current media session, which may change when another tab plays.
  - Spotify Connect can show the same track in both apps. Check the active device in Spotify.
    If the timer stalls, try the site's own Play button and check for a playback error.
- Automatic access uses the browser's protocol and hostname permission across ports.
  Clear the checkbox to revoke it. You can also open **Manage shared sites** in the popup
  and remove an exact site without visiting it. Clearing a pin alone keeps automatic access.
  The extension shares at most 32 documents per connection. If you reach the limit,
  close a shared tab or revoke a site, then retry. Silent tabs can count toward the limit.
- If the popup cannot find the companion, use the Windows installer and enable **Browser connection**.
  Run both applications without administrator privileges. If a change times out, check the selected
  player in AudioPilot before retrying. In Firefox, also check the extension's data permissions.
- **Waiting for a shared tab** is normal until the extension sends a tab. **Refresh** checks local
  registration. All three browser entries must agree on the same app and companion.
  An incomplete or mixed pairing stops working until repaired. **Enable** can restore missing entries.
  AudioPilot leaves a conflicting companion alone. Remove a
  [standalone development pairing](../AudioPilot.BrowserHost/README.md)
  from its own folder before enabling the bundled one. Repair the MSI if files are missing.
- With the desktop app running, use [`browser status`](CLI.md) to check registration and connection
  counts without listing sites. `not-managed` means this copy does not manage browser registration,
  as in the portable edition. A listener can be ready with no shared pages. If the pin state is
  `missing-tab`, pin the intended page again or use `media unpin` to resume normal player selection.
  Check **Manage shared sites** in each browser profile to see saved permissions.
  Unlike connection status, `media status` can reveal a title or hostname. Use
  `media status --json --redact` before sharing output.
- **Disable** closes active connections and removes this installation's browser registrations.
  A normal MSI uninstall also removes matching registrations. A repair or upgrade keeps the choice.
  Disable automatic sharing in the extension or remove it separately in each browser profile.
  Site permissions may allow sharing to resume if you enable the connection again.
