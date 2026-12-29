# Microsoft Store Preparation

The first Store candidate is the traditional desktop **MSI**. Review the
[Windows audio methods and consent](#windows-audio-policy) for either format. The current per-user,
self-contained installers include the runtime. This plan keeps the MSI upgrade model, portable downloads and
TUF updater. The separate [MSIX experiment](../scripts/build-msix-prototype.ps1) uses a private lab identity.
Keep its packages and certificates out of the submission and release directories.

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
embedded signature, which can happen when a catalog signature takes precedence. The script checks that case
with a verified Windows SDK SignTool when available. `LocallyValid` reflects this PC's trust store only.
It cannot establish Microsoft Trusted Root Program eligibility or certify Store acceptance.

## Azure Artifact Signing check

Use [Microsoft's signing tools][tools] on a trusted Windows machine. Build the unsigned desktop Release target
first. Use the x64 Windows SDK SignTool and the x64 DLL from a verified Microsoft.Trusted.Signing.Client package
on x64 Windows. Keep the complete client package in a trusted directory. The local check was tested with SDK
10.0.26100.0 and client 1.0.95. In PowerShell, set the three paths to your local files.

```powershell
$m = Get-Content -LiteralPath $metadataPath -Raw | ConvertFrom-Json
$probe = @{
    SignTool = $signToolPath
    Dlib = $dlibPath
    Endpoint = $m.Endpoint
    Account = $m.CodeSigningAccountName
    Profile = $m.CertificateProfileName
}
./scripts/test-artifact-signing.ps1 @probe
```

This checks Microsoft signatures on the tools and requires one unsigned Release DLL. It makes no Azure
signing request. Keep the downloaded profile metadata outside the repository.

For a live check, use a dedicated Azure CLI session with the certificate profile signer role. Sign in to
[the directory that owns the account][tenant] with `az login --tenant <directory-id>`. Verify the account
and profile before adding `-SignTestCopy` to the last command. This consumes signing quota. The script signs
a temporary DLL, verifies the embedded signature and timestamp, reports the Public Trust profile identifier
and deletes the copy. Compare that identifier with an independently verified profile before using it in any
trust policy. Sign out of the dedicated session afterward. A successful test does not authorize a release.

### Publisher verification

[Artifact Signing rotates certificates][rotation]. The [stable policy](UPDATE_STABLE.md#build-with-azure-artifact-signing)
verifies the Windows chain, timestamp and profile-specific extended key usage (EKU).
A separate key authenticates the detached portable manifest.
Test renewal, revocation, rollback and installation before publication.

### Signing account checks

- At the certificate profile, [review role assignments][roles]. Grant signing identities only the
  Certificate Profile Signer role on the intended profile. Keep identity validation separate.
- Check [Identity Validation][renewal] and its notification addresses. Start renewal as soon as
  the 60-day window opens. The certificate rotation policy depends on a valid identity.
- For a signing audit trail, enable [Sign Transactions][history] under Monitoring > Diagnostic settings.
  Limit access to the destination and choose retention and cost controls before enabling ingestion.
  Reconcile successful operations with each release's approved inventory, including probes and partial
  runs. Count reused signed files once. A zero overage charge does not indicate how much of the
  [monthly allowance][quota] remains. A [budget alert][budget] tracks spend, not signatures.

[roles]: https://learn.microsoft.com/azure/artifact-signing/tutorial-assign-roles
[renewal]: https://learn.microsoft.com/azure/artifact-signing/how-to-renew-identity-validation
[history]: https://learn.microsoft.com/azure/artifact-signing/how-to-sign-history
[quota]: https://learn.microsoft.com/azure/artifact-signing/how-to-change-sku
[budget]: https://learn.microsoft.com/azure/cost-management-billing/costs/tutorial-acm-create-budgets

## Store servicing

The MSI keeps AudioPilot's opt-in update checks. Maintain the Store package URLs on every release.
Choose the servicing model before submitting. Do not assume a published MSI listing can
[switch directly to MSIX][format].

Evaluate MSIX separately if Store-managed updates are needed. Verify [packaged file and registry
behavior][msix], browser native messaging registration, launch at sign-in, CLI discovery, Stream Deck and
portable coexistence. Ensure exactly one updater owns each installation. A local deployment test cannot
verify Store licensing, Store-delivered updates or approval of restricted capabilities.

[tools]: https://learn.microsoft.com/azure/artifact-signing/how-to-signing-integrations
[tenant]: https://learn.microsoft.com/cli/azure/authenticate-azure-cli-interactively
[rotation]: https://learn.microsoft.com/azure/artifact-signing/concept-certificate-management
[msix]: https://learn.microsoft.com/windows/msix/desktop/desktop-to-uwp-behind-the-scenes
[format]: https://learn.microsoft.com/answers/questions/5759723/how-to-change-app-type-from-exe-msi-to-msix

## Private MSIX experiment

With PowerShell 7, the desktop build prerequisites and the Windows SDK, build an unsigned x64 test package.
The output directory must be new.

```powershell
./scripts/build-msix-prototype.ps1 -OutputDirectory artifacts/msix-prototype -IncludeUpgradeFixture
```

The lab identity is `Haanuwaa.AudioPilot.Lab`. Both packages contain the same application binaries.
Only the manifest version changes from `0.9.9.0` to `1.0.0.0` for a deployment test. This cannot validate
migration from older code. The lab uses English shell metadata. The app uses its own language resources.

Sign and trust the test packages **only in a disposable Windows guest** using a temporary code signing
certificate with the publisher in [the lab manifest](../packaging/msix/AppxManifest.xml). Never add this
certificate to a development or customer machine. Discard the guest after testing.

1. Install the lower package. Use `AudioPilot.Lab.Cli.exe config set language es` and `startup enable`.
   Upgrade with both apps closed. Verify language and startup status persist, then disable startup.
   Verify an OS-disabled startup task stays disabled. Test an actual sign-out separately.
2. Check `update status --json` for `package-managed`. Windows owns servicing for this identity.
   Confirm `update check` declines, including with the MSI app running. Test the reverse direction with
   the MSI CLI. Each `exit` must reach only its own app. Avoid simultaneous hotkey and routine assignments.
3. Check that browser registration and Stream Deck selection files stay unchanged. The MSI provides the
   browser native host. The lab omits it and the bundled plugin. An explicit test-process-only
   `AUDIOPILOT_CLI` pointing to the execution alias can test plugin commands. The existing automatic
   discovery path still targets the MSI. Do not save versioned WindowsApps paths.
4. In a separate run, pin the lower version in the guest and confirm its three Jump List tasks work.
   Upgrade with the app closed.
   Before reopening it normally, check each task from a fresh upgrade and verify it launches the new
   version. [Shell registration](../AudioPilot/Services/UI/AppShellIntegration.cs) currently uses the
   executable path for the target and icon. Launching the app first could mask a stale path by registering
   the tasks again. Remove the test pin before discarding the guest.
5. Remove each format first in separate runs. Verify the remaining app starts with its own settings.
   Check removal of the package alias and LocalState, the MSI registration and both guest certificate entries.
   Keep install timings separate from launch timings. Record network availability, VM load, test order
   and whether launch used the shell or a direct executable.

Before considering a public MSIX, resolve integration discovery, sign-in activation, Jump List targets
across upgrades, multiple active copies and hotkey ownership. Use a real reserved identity, complete shell
localization, verify each architecture and test Store servicing with a private flight. Keep the MSI as the
primary candidate until those checks pass.

## Before Submission

1. Review Microsoft's [MSI requirements][requirements] and [package entry instructions][upload].
   Register the publisher and reserve the product name in Partner Center.
2. Check the signing profile against the [stable update policy](UPDATE_STABLE.md). Verify the MSI and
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
   In [Age ratings](https://learn.microsoft.com/windows/apps/publish/publish-your-app/msi/age-ratings),
   verify **Complete** after saving. Revisit the questionnaire if an update changes any answer.
   Now playing controls media opened in other apps. AudioPilot offers no media catalog or built-in
   messaging service. Users exchange exported preset files outside the app.
6. Before broad promotion, verify a successful scheduled updater renewal after the latest publication, including
   the independent heartbeat and a later signed timestamp.
   See [renewal verification](UPDATE_STABLE.md#confirm-scheduled-renewal-after-publishing).

## Listing Draft

### Display name

AudioPilot

### Short description

Switch Windows audio devices, adjust individual apps and automate your listening setup.

### Description

Open Quick Mixer from the Windows system tray to check levels, turn down a game or move a call to your
headset. Use Mix balance to hear voice chat over the game. Some apps use their own audio device settings.

Save your mix as a routine and run it with a shortcut, when a headset connects or when a game opens.
Pin Now playing to control a supported player while you work. Set up shortcuts with a keyboard, mouse,
gamepad or MIDI controller.

AudioPilot is free and open source. No account is required. Optional speech detection runs on this PC
with permission and saves no audio. Automatic update checks are off by default.

### Listing materials

Use the [desktop privacy notice](https://haanuwaa.github.io/AudioPilot/privacy.html),
[support tracker](https://github.com/Haanuwaa/AudioPilot/issues) and
[project website](https://haanuwaa.github.io/AudioPilot/). Render the [vector icon](../AudioPilot/Images/audiopilot.svg)
as a 1080 × 1080 or 2160 × 2160 PNG for the square Store logo. Partner Center rejects the desktop
1024 × 1024 export. For [Store screenshots][screens], use fictional data
and show Quick Mixer, Device Picker, routines, input mixer, Now playing and settings.
Match the [localized captures](../website/README.md#preview-images) to the listing language.
Check the language codes in the Partner Center package and listing forms separately. The [MSI package
table][upload] lists 17 of the 18 desktop languages, including both Chinese scripts and Brazilian
Portuguese. It omits Arabic, but both Partner Center selectors offer Arabic. Check the available
options again when adding each final MSI.

For [bulk listing updates][import], start with a fresh Partner Center CSV export. Preserve all columns,
language headings and field names. For every language, supply `Description`, `Applicable license terms`
([MIT License](../LICENSE)), `Screenshots1` and `StoreLogos1`. Use paths relative to the CSV for images.
Keep each feature under the 200-character limit and [short descriptions][fields] under 270 characters
to avoid truncation in compact views. Compare saved text against a second export. Partner Center can
leave asset paths blank on export, so check each language's screenshot and logo previews in the editor.

[screens]: https://learn.microsoft.com/windows/apps/publish/publish-your-app/msi/screenshots-and-images
[import]: https://learn.microsoft.com/windows/apps/publish/publish-your-app/msi/import-and-export-store-listings
[fields]: https://learn.microsoft.com/windows/apps/publish/publish-your-app/msi/add-and-edit-store-listing-info

### Suggested review notes

Start AudioPilot from the Start menu and open Quick Mixer from the notification area. No account is needed.
Use a quiet test player and adjust its volume, then restore it. For switching tests, note the original Windows
devices for each role first. Choose a second playback device in AudioPilot, confirm the Windows default changes
and restore each original assignment. Device switching and per-app routing can persist after exit.

Try a manual routine with a test player. Keyboard and mouse shortcuts can work in the background.
Enabled routines can also change devices when a configured trigger fires. Use a spare input and headphones
to test Windows Listen. Check the selected output first. Monitoring can continue after exit. Turn it off on
the same input and verify the original settings. Reset app audio affects assignments across applications.
Test this only with disposable assignments.
Use a test microphone for recording functions. Speech detection requires permission for the current session.
Use the tray menu to stop speech analysis. External controllers, OBS, Voicemeeter, Stream Deck and the
browser extension are optional. Close AudioPilot from the tray before testing removal.

The MSI includes the AudioPilot updater. Check for updates in Settings. A download requires approval.
Windows default changes use `IPolicyConfig::SetDefaultEndpoint`. AudioPilot reads, sets and clears saved
app routes through `Windows.Media.Internal.AudioPolicyConfig`. Reset app audio uses its bulk clear method.
For Windows Listen, AudioPilot tries to write the input's monitoring destination and enabled state through
the endpoint property store. If Windows returns access denied, AudioPilot can try the same change through
`IPolicyConfig::SetPropertyValue`. It does not request elevation.

## Windows audio policy

[Store policy 10.2.8][policies] requires both user consent and supported methods for changes to Windows.
Section 10.2.9 adds requirements for installer URLs. It gives no exemption for an MSI. Signing, full trust,
successful Windows tests and a user's explicit request do not establish that a method is supported.
Microsoft's [linked guidance][defaults] discusses app defaults and pinning. It does not settle audio routing.

| Operation | Implementation and review question |
| --- | --- |
| Observe devices and current defaults | [MMDevice][devices] documents enumeration, reading defaults and notifications. Keep these separate from reading another app's saved preference. |
| Adjust levels and mute | [Endpoint volume][endpoint] and [session volume][session] expose these controls. Check user intent and actual scope, especially shared devices, multiple roles and restoration. |
| Change Windows defaults | [AudioPolicyConfig][policy-code] calls `IPolicyConfig::SetDefaultEndpoint` by role. The documented enumerator has no matching setter. Ask about playback and recording, including Communications. |
| Read or set one app's saved route | AudioPilot uses the internal `Windows.Media.Internal.AudioPolicyConfig` interface through version-dependent contracts and fixed method slots. Review Get separately from Set, including diagnostics, clearing a preference and deferred restoration. [Stream routing][streams] for an app's own streams does not replace this. |
| Reset all app routes | [Reset routing][reset-code] checks the Windows DefaultEndpoint registry store read-only and calls the internal bulk clear method. The registry check is a heuristic. A failed or unconfirmed reset may be partial. Never delete the Windows subtree as a fallback. |
| Change Windows Listen | [InputListenPropertyWriter][listen-code] uses property set `24DBB0FC-9311-4B3D-9CF0-18FF155639D4`, IDs 0 and 1, with an `IPolicyConfig::SetPropertyValue` fallback on access denial. [Opening a property store][properties] is documented with access restrictions. That alone does not establish support for these keys or the fallback. |

The Windows SDK 10.0.26100.0 headers and the public references above did not establish a supported
replacement for the last four operations. This is a certification risk assessment, not a Microsoft ruling.

Prioritize Windows Listen during review. Microsoft documents read-only access to the endpoint property
store for clients without administrator privileges. The fallback can run when opening the store, setting a
value or committing the change returns `E_ACCESSDENIED`. Include this behavior in the private review notes.
If a change cannot be confirmed, check the original input's **Properties → Listen** in the Sound control
panel. For an unconfirmed app routing reset, check Volume mixer before repeating the command.

### Desktop mixer precedents

[EarTrumpet](https://apps.microsoft.com/detail/9nblggh516xp) and
[Volumey](https://apps.microsoft.com/detail/9mzcq03mx0s3) advertise device switching and per-app routing.
[EarTrumpet's release source][ear] and [Volumey's implementation][vol] use the internal policy class.
These examples support testing the full desktop feature set. They do not establish approval of a particular
API, Windows Listen, bulk reset or unattended changes. Include these operations in the review notes.

### Optional clarification

If guidance is needed, use [Windows developer support][support] for an app management question.
Use fictional devices and applications in any reproduction. Ask for guidance per operation.

> AudioPilot is a desktop mixer that changes audio settings on explicit commands or user-configured
> shortcuts and routines. Actions can persist after exit. Some routines restore prior settings later.
> Under 10.2.8, which of the listed methods are supported for a full-trust desktop app distributed by
> MSI URL or MSIX? Is there a documented alternative for each unsupported method? Is explicit setup
> showing the affected roles, applications, trigger, persistence and restoration sufficient for repeated
> actions? Please distinguish passive inspection from writes and bulk reset.

If a method is ineligible, first evaluate the value of a reduced Store edition. Enforce any restrictions
in shared services across the UI, CLI, Stream Deck, startup, imported routines and background work. Report
unavailable actions before starting a multi-action routine. Never treat an unavailable read as proof that
an app follows the default. Keep device observation and supported mixer controls where appropriate.

For interactive use, [WindowsAudioSettings][settings-code] can already open [Windows Settings][settings]
at Sound or Volume mixer. Let the user make the change and refresh observed state. Windows may expose
additional controls only in the classic Sound dialog. Do not open Settings from unattended routines,
automate clicks, elevate on access denial or silently replace Listen with microphone capture.

[defaults]: https://blogs.windows.com/windowsexperience/2023/03/17/a-principled-approach-to-app-pinning-and-app-defaults-in-windows/
[devices]: https://learn.microsoft.com/windows/win32/api/mmdeviceapi/nn-mmdeviceapi-immdeviceenumerator
[endpoint]: https://learn.microsoft.com/windows/win32/api/endpointvolume/nn-endpointvolume-iaudioendpointvolume
[session]: https://learn.microsoft.com/windows/win32/api/audioclient/nn-audioclient-isimpleaudiovolume
[policy-code]: ../AudioPilot.Core/Platform/AudioPolicyConfig.cs
[ear]: https://github.com/File-New-Project/EarTrumpet/blob/2.3.0.0/EarTrumpet/Interop/Helpers/AudioPolicyConfigFactoryImplFor21H2.cs
[vol]: https://github.com/G-Stas/Volumey/blob/cf7c93db0306562839738de5ecbc26ece8b72339/Volumey/CoreAudioWrapper/CoreAudio/Interfaces/AudioPolicyConfigFactory.cs
[streams]: https://learn.microsoft.com/windows/win32/coreaudio/stream-routing-implementation-considerations
[reset-code]: ../AudioPilot.Core/Services/Audio/RegistryPerAppAudioRoutingResetter.cs
[listen-code]: ../AudioPilot.Core/Platform/InputListenPropertyWriter.cs
[properties]: https://learn.microsoft.com/windows/win32/api/mmdeviceapi/nf-mmdeviceapi-immdevice-openpropertystore
[support]: https://learn.microsoft.com/windows/apps/develop/support
[settings-code]: ../AudioPilot.Core/Services/UI/WindowsAudioSettings.cs
[settings]: https://learn.microsoft.com/windows/apps/develop/launch/launch-settings-app

## Consent and certification checks

Review the [Microsoft Store Policies][policies] for the exact candidate, including sections 10.2.7–10.2.9,
10.3, 10.5 and 10.6. Record the Windows build, package identity, consent steps and observed changes.

- **Review the [audio methods](#windows-audio-policy).** Document the remaining risks, test the exact
  standard-user build and match the listing to the available actions.
- **Verify deliberate changes.** Test initial launch, cancellation, imported routines, automatic triggers,
  role selection and Undo. Check that users can tell when defaults, per-app preferences or Windows Listen
  settings can outlast a session. Check that declining speech analysis leaves it off, including after restart.
- **Inspect the silent install.** A fresh MSI defaults to Start menu and desktop shortcuts, with CLI PATH
  changes off. Check the desktop shortcut against the desired consent flow. Test upgrades with each option
  previously declined. Verify no silent browser grants, plugin installation, OBS connection or launch at sign-in.
  Confirm that uninstall preserves unrelated registrations and respects the selected data removal option.
- **Describe background behavior.** Explain the tray lifetime, global shortcuts, device and session monitoring,
  and the difference between a configured trigger and explicit microphone analysis. List required permissions,
  hardware and optional software in certification notes. Provide a reproducible route through the core features
  without external accounts or peripherals.

## Privacy Review Checklist

Section 10.5.1 requires a privacy policy for Win32 and Desktop Bridge products. The planned Partner Center
and WinGet URL is `https://haanuwaa.github.io/AudioPilot/privacy.html`. Before using it, verify the deployed
page anonymously over HTTPS, including the language menu, contact link and the two localized privacy controls.
The [desktop policy](../website/privacy.html) and [browser extension notice](../integrations/browser/PRIVACY.md)
cover different data flows. Keep the extension listing pointed at its own notice.

- Compare the candidate with [security and logging behavior](SECURITY.md#privacy-and-logging) and
  [the user guide](USER_GUIDE.md#logging-privacy). Inspect settings, backups, logs, crash diagnostics and exports
  with synthetic sensitive values. File permissions and best-effort redaction have limits. Review storage,
  especially portable folders and exported copies, against section 10.5.4 before claiming compliance.
- Check which local programs can observe device names, routine events and media details. Verify revocation of
  browser access and speech analysis, including child processes and activity outside calls. Confirm that
  OBS credentials stay out of exports and that the user can remove them from Windows Credential Manager.
- Check requests to GitHub with automatic updates off and on. Revisit the policy for any future Store-managed
  package. Verify the actual update provider, redirected storage and removal behavior for that package.
  Reassess consent before adding any automatic upload of personal data or third-party sharing.

[policies]: https://learn.microsoft.com/windows/apps/publish/store-policies
[requirements]: https://learn.microsoft.com/windows/apps/publish/publish-your-app/msi/app-package-requirements
[upload]: https://learn.microsoft.com/windows/apps/publish/publish-your-app/msi/upload-app-packages
