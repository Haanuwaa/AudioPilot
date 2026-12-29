# AudioPilot browser extension privacy

The optional extension connects a desktop browser to AudioPilot on Windows.
Installing AudioPilot alone does not grant access to any tabs. The extension uses
browser information to control media you choose and activate local website audio routines.
The extension sends information to the AudioPilot application on your Windows PC through a native messaging companion.
The extension and companion have no analytics, advertising or remote service.
They do not send this information to the developer or sell it.

## What you choose to share

**Pin this tab to AudioPilot** shares the current document until you unpin it,
select another player, close or leave that document, or disconnect the companion. **Always share tabs from this site**
also includes other tabs and later visits on that protocol and hostname, across
ports. Automatic sharing can include a page even when it is silent. The extension
excludes private windows. You can use AudioPilot without installing the extension.

Opening the toolbar popup checks the current address locally to show the hostname.
It does not by itself share a new page with the desktop app. For each shared document,
it sends a temporary identifier, hostname, page title when a player is available,
playback position, duration, available player controls (play/pause, seek, previous and next), volume, mute and audio activity
to the companion. The browser name helps distinguish similar tabs. On Firefox
and Floorp this name is optional and depends on the technical data permission.
No browser version, profile identifier, page address path or query is sent as
a separate field. A page title can itself contain sensitive information.

On SoundCloud, the extension compares the player clock and track link inside the shared tab.
It sends a fixed SoundCloud label when controls are available. The track link and title stay in the tab.

The popup's playback and mute buttons do not share new tabs. While the popup is open, the extension
checks playback state locally on the current page to show Play or Pause.
Tabs you already share continue to report their state.
The standard extension does not capture audio or access your microphone.
It can operate a page's existing media controls. A site can observe and
remember those changes under its own privacy policy.

## Where the information appears

The extension keeps current tab state in memory. It does not build a browsing
history. The companion passes messages between the browser and AudioPilot in memory.
The browser remembers site grants and can preserve mute settings.
The MSI installs the companion with registration off. Enabling the connection
stores companion registration paths for the current Windows user. AudioPilot
can display shared information in player lists, overlays and command output.
Use `media status --json --redact` for support requests. Before sharing
settings exports or presets, check for hostnames you saved as preferences
or routine triggers. Those settings remain until you edit or remove them.
The extension saves your language and theme in this browser profile only.
It does not share these preferences with AudioPilot.

## Stopping access

Clear automatic access in the toolbar popup or revoke the permission in your
browser. Clear a temporary pin in the popup or AudioPilot. Clearing a pin alone
leaves any automatic site permission in effect. You can disable or remove the
extension at any time.

In the installed app, choose **Settings → Global shortcuts → Media → Browser
connection → Disable** to disconnect immediately and remove that installation's
registrations. Uninstalling the MSI also removes matching registrations. Browser
permissions remain until revoked and can allow sharing to resume if you reconnect.
If you paired a standalone developer host separately, run its registration script
with `-Remove` from its original folder.

To remove saved hostnames, clear the preferred
website and edit or remove the relevant routines in AudioPilot. Settings exports
and command output you saved separately remain under your control.

For questions, use the contact options on the [AudioPilot project page](https://github.com/Haanuwaa/AudioPilot).
Avoid posting private titles or addresses in public reports.
