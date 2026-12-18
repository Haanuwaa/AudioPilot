# AudioPilot browser companion

This optional Windows companion relays approved browser tab controls between the
AudioPilot extension and a running AudioPilot desktop app in the same Windows
session. It has no web server or network dependency. It does not start AudioPilot.

## Installed app

The MSI includes the host and two local native messaging manifests. It shares
the app's self-contained runtime. [Enable the connection](../docs/BROWSER.md)
in Media settings and install the separate extension. The app registers the
host only on request. Disabling or uninstalling removes matching registrations.
Portable builds omit the host and skip registration and listening.

## Standalone developer alternative

The separate developer package includes its own .NET runtime. Use only one
pairing at a time. Disable the bundled connection before testing this package.

1. Extract the matching architecture archive into a permanent private directory
   on a local fixed drive, outside the AudioPilot or portable app directory.
2. Review the included script and run `.\register-BrowserHost.ps1` in PowerShell
   from that directory as your regular user to pair with the current MSI
   installation. The installed desktop build must include the browser integration.
   The optional `-ApplicationPath` parameter checks the expected MSI executable path.
   Portable and unrelated executables are rejected before registration.
3. Restart AudioPilot and connect the matching extension. The companion allows
   only the paired Chrome Web Store ID for Chrome and Edge, and the Firefox ID for Firefox and Floorp.

The script creates two JSON manifests here and three per-user native messaging
registrations for com.audiopilot.browser under Microsoft Edge, Google Chrome and
Mozilla. These keys store the selected application path. Both ends check the
other process's executable path, user and Windows session before exchanging
messages. Use a private folder since anyone able to modify your account's
files or registry can change that pairing. Re-register after moving the app.
There is no browser installation, elevation or scheduled task. Portable
AudioPilot alone never writes these registrations.

## Remove or replace the standalone host

Disconnect the extension, close AudioPilot, then run `.\register-BrowserHost.ps1 -Remove`
from the same directory before deleting or moving it. This removes only matching
companion registrations and manifests. Disable or remove the extension separately.
For an update, repeat setup with a fresh archive.

## Development

From the repository root run `pwsh -File scripts/build-BrowserHost.ps1 -RuntimeIdentifier win-x64`
(or win-x86 or win-arm64). Pass `-OutputRoot` to stage additional builds
without overwriting a previous package. Packaging does not register the host. Keep the native
manifests, transport and registration script aligned with the [extension identities](../integrations/browser/STORE.md#identity-and-release-gates).
