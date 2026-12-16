# Microsoft Store Preparation

AudioPilot can use the Microsoft Store's traditional desktop **MSI** submission path. The current per-user,
self-contained installers include the runtime. This plan keeps the MSI upgrade model, portable downloads and
TUF updater. There is no Store submission, Store identity or MSIX package in this repository.

## Local Preflight

Use PowerShell 7.4 or newer on Windows with a complete local release directory. From the repository root run

```powershell
pwsh ./scripts/prepare-store-submission.ps1
```

The script produces `artifacts/store/submission-draft.json` for review. It reads `release-manifest.json`,
checks the x86, x64 and arm64 MSI bytes, ProductVersion and architecture, and inspects the embedded cabinets and
Binary streams without launching the installer. It checks the installer and PE images with Windows Authenticode.
It writes no signatures and makes no Store, WinGet or GitHub submissions. Windows may consult certificate services.

The JSON is a local checklist. The URLs are candidates derived from the local release version. Confirm they serve
the same bytes before use. Generate a new checklist for each build and choose a new output file for each run.

```powershell
pwsh ./scripts/prepare-store-submission.ps1 -ReleaseRoot artifacts/release `
  -ReportPath artifacts/store/review.json -RequireValidSignatures
```

The second command writes the report and exits unsuccessfully on signature blockers. `SelfSigned`,
`NotSigned` and trust failures need review. `EmbeddedSignatureUnconfirmed` means Windows did not return an
embedded signature, which can happen when a catalog signature takes precedence. Check the embedded signature
independently. `LocallyValid` reflects this PC's trust store only. It cannot establish Microsoft Trusted Root
Program eligibility or certify Store acceptance.

## Before Submission

1. Review Microsoft's [MSI requirements][requirements] and [package entry instructions][upload].
   Register the publisher and reserve the product name in Partner Center.
2. Resolve the publisher transition with the [stable update authority](UPDATE_STABLE.md). Preserve trust
   history. The current pinned self-signed identity is unsuitable for this Store route. Verify the MSI and
   **every PE**, including installer custom actions, updater helpers, satellite assemblies and third-party
   dependencies, chain to a publicly trusted eligible issuer. Review redistribution and signing rights, and
   prefer appropriately signed upstream builds. Sign inputs before creating cabinets, then sign the installer.
   Generate release hashes, update metadata and distribution manifests from those final bytes.
3. Use a separate immutable, versioned HTTPS download URL per architecture. Do not replace bytes behind an
   existing release URL. If a rebuild changes already published files, keep it out of the existing public
   release. The next distributed build needs a new version and URLs. Submit those URLs to Partner Center on
   each update. Avoid `latest` links, expiring access tokens and downloader stubs.
4. On clean Windows test machines for each supported architecture, disconnect networking and test the Store's
   default `/qn` switch with no extra properties. Check silent setup, first launch, microphone permissions,
   tray accessibility, normal uninstall and upgrade with existing settings. Verify upgrade and rollback with
   the actual distribution signer. Preserve the resulting MSI logs privately.
5. Review privacy disclosures and store listing copy for the exact build. Provide public support and privacy
   URLs, representative screenshots using synthetic names, an icon, age rating and accessibility information.
   Confirm Windows 10 build 19041 or newer in the listing. Recheck any restrictions in the target markets.
6. Before broad promotion, verify a successful scheduled updater renewal after the latest publication, including
   the independent heartbeat and a later signed timestamp.
   See [renewal verification](UPDATE_STABLE.md#confirm-scheduled-renewal-after-publishing).

## Listing Draft

### Display name

AudioPilot

### Short description

Switch Windows audio devices, adjust individual apps and automate your listening setup.

### Description

Choose speakers and microphones from the system tray, keyboard, gamepad or MIDI controller.
Use Quick Mixer to adjust running apps, then save routines that switch devices or change volume when an app
opens. Keep a separate setup for meetings, music and games. AudioPilot runs in the Windows system tray.

### Suggested review notes

Start AudioPilot from the Start menu and open its tray icon. No account is needed.
Choose an available audio device and test Quick Mixer with a playing app. An active microphone is required for
recording features. MIDI and gamepad shortcuts require compatible hardware. Keep volume low for audio tests.

## Privacy Review Checklist

Document local settings, diagnostics, crash reports, optional log redaction and exported support bundles. Describe
which enabled features inspect running apps, window titles, network profiles, audio devices, microphone sessions,
shortcuts or controllers. Disclose opt-in on-device speech detection for selected app playback and microphone
audio, including process-tree scope and the tray stop command.
Explain local event subscribers, exported preset contents, update requests to GitHub,
how users disable features, and what data remains after ordinary uninstall. Compare the published policy against
[security and logging behavior](SECURITY.md#privacy-and-logging) and the [user guide](USER_GUIDE.md#logging-privacy).
Do not publish this maintainer checklist as a user privacy policy.

[requirements]: https://learn.microsoft.com/windows/apps/publish/publish-your-app/msi/app-package-requirements
[upload]: https://learn.microsoft.com/windows/apps/publish/publish-your-app/msi/upload-app-packages
