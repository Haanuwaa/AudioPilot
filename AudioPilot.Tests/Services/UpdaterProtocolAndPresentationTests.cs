using System.Buffers.Binary;
using System.Text;
using AudioPilot.Localization;
using AudioPilot.Tests.Helpers;
using AudioPilot.UpdateProtocol;
using AudioPilot.Updater;
using AudioPilot.Updater.Trust;
using AudioPilot.Updater.Ui;

namespace AudioPilot.Tests.Services;

public sealed class UpdaterProtocolAndPresentationTests
{
    [Fact]
    public void UpdaterPresentation_CoversAllPhasesDeferredReasonsAndFeedFailures()
    {
        LocalizationService en = LocalizationService.English;
        var sampleArtifact = new UpdateArtifact("pkg.msi", "msi", "x64", "self-contained", 1024, new string('A', 64));
        static UpdateJobState MakeState(UpdateJobPhase phase, UpdateArtifact? artifact = null, string? version = null, string? reason = null, UpdateJobPhase? failurePhase = null) =>
            new(1, 1, "job-1", "ctx", phase, Artifact: artifact, Version: version, Reason: reason, FailurePhase: failurePhase);

        UpdaterPresentation rolledBack = UpdaterPresentation.From(MakeState(UpdateJobPhase.RolledBack, version: "1.0.1"), false, true, true, en);
        Assert.Equal(en["Update_AudioPilotWasRestored"], rolledBack.Heading);

        UpdaterPresentation cancelled = UpdaterPresentation.From(MakeState(UpdateJobPhase.Cancelled), false, true, false, en);
        Assert.Equal(en["Update_UpdateCancelled"], cancelled.Heading);

        UpdaterPresentation knownFeedFailure = UpdaterPresentation.From(MakeState(UpdateJobPhase.Failed, artifact: sampleArtifact, reason: "feed-rate-limited", failurePhase: UpdateJobPhase.Staging), false, true, true, en);
        Assert.Equal(en["Update_TheUpdateCouldNotContinue"], knownFeedFailure.Heading);
        Assert.Equal(en["Update_TheUpdateServerIsLimitingRequestsWait"], knownFeedFailure.Message);

        UpdaterPresentation accessDenied = UpdaterPresentation.From(MakeState(UpdateJobPhase.Failed, artifact: sampleArtifact, reason: "feed-access-denied", failurePhase: UpdateJobPhase.Checking), false, true, true, en);
        Assert.Equal(en["Update_TheUpdateServerDeniedAccessCheckNetwork"], accessDenied.Message);

        UpdaterPresentation preparingFail = UpdaterPresentation.From(MakeState(UpdateJobPhase.Failed, artifact: sampleArtifact, failurePhase: UpdateJobPhase.Preparing), false, true, false, en);
        Assert.Equal(en["Update_AudioPilotCouldNotPrepareToRestart"], preparingFail.Heading);

        UpdaterPresentation timeoutFail = UpdaterPresentation.From(MakeState(UpdateJobPhase.Failed, artifact: sampleArtifact, reason: nameof(TimeoutException), failurePhase: UpdateJobPhase.Staging), false, true, true, en);
        Assert.Equal(en["Update_DownloadStalled"], timeoutFail.Heading);

        UpdaterPresentation genericLocalFail = UpdaterPresentation.From(MakeState(UpdateJobPhase.Failed, artifact: sampleArtifact, failurePhase: UpdateJobPhase.Verifying), false, true, false, en);
        Assert.Equal(en["Update_CancelThisAttemptToSelectAPackage"], genericLocalFail.Message);

        UpdaterPresentation genericRemoteFail = UpdaterPresentation.From(MakeState(UpdateJobPhase.Failed, artifact: sampleArtifact, failurePhase: UpdateJobPhase.Verifying), false, true, true, en);
        Assert.Equal(en["Update_RetryTheDownloadOrCancelThisAttempt"], genericRemoteFail.Message);

        (string Reason, string Key)[] deferredReasons =
        [
            ("microphone-owned", "Update_ReleaseMicrophoneHoldControlsOrDisablePush"),
            ("audio-test-active", "Update_AudioTestActive"),
            ("routine-work-active", "Update_ARoutineIsStillRunningTryAgain"),
            ("settings-busy", "Update_SettingsAreBeingSavedTryAgainIn"),
            ("unsaved-changes", "Update_SaveOrDiscardPendingChangesInAudioPilot"),
            ("dialog-active", "Update_FinishTheOpenDialogOrActiveInteraction"),
            ("interaction-active", "Update_FinishTheOpenDialogOrActiveInteraction"),
            ("resume-in-progress", "Update_AudioPilotIsRecoveringFromSleepTryAgain"),
            ("installer-busy", "Update_InstallerBusy"),
            ("other-reason", "Update_AudioPilotIsNotReadyToRestartSafely"),
        ];
        foreach ((string reason, string expectedKey) in deferredReasons)
        {
            UpdaterPresentation deferred = UpdaterPresentation.From(MakeState(UpdateJobPhase.Deferred, reason: reason), false, true, true, en);
            Assert.Equal(en[expectedKey], deferred.Message);
        }
    }

    [Fact]
    public async Task UpdaterControlWire_CoversEndpointResultValidationAndFraming()
    {
        using var scope = new TestScopedDirectory(nameof(UpdaterProtocolAndPresentationTests));
        string workspace = scope.Root;

        Assert.Null(UpdaterControlWire.ReadEndpoint(workspace));
        Assert.Null(UpdaterControlWire.ReadLastResult(workspace));

        // Oversized endpoint rejected.
        string endpointPath = UpdaterControlWire.EndpointPath(workspace);
        await File.WriteAllTextAsync(endpointPath, new string(' ', 4097), TestContext.Current.CancellationToken);
        Assert.Throws<InvalidDataException>(() => UpdaterControlWire.ReadEndpoint(workspace));

        // Invalid schema/pipe endpoint rejected.
        await File.WriteAllTextAsync(endpointPath, "{\"Schema\":2,\"Pipe\":\"bad\",\"Pid\":0,\"Started\":1,\"Helper\":\"C:\\\\bad.exe\"}", TestContext.Current.CancellationToken);
        Assert.Throws<InvalidDataException>(() => UpdaterControlWire.ReadEndpoint(workspace));

        // Placement bounds validation.
        Assert.True(new UpdaterWindowPlacement(10, 20, 800, 600).IsValid);
        Assert.False(new UpdaterWindowPlacement(10, 20, 0, 600).IsValid);
        Assert.False(new UpdaterWindowPlacement(-2_000_000, 20, 800, 600).IsValid);

        // Write/Read round-trip & invalid length rejection.
        using var stream = new MemoryStream();
        var req = new UpdaterControlRequest(1, "status", Language: "en");
        await UpdaterControlWire.WriteAsync(stream, req, TestContext.Current.CancellationToken);
        stream.Position = 0;
        UpdaterControlRequest roundTrip = await UpdaterControlWire.ReadAsync<UpdaterControlRequest>(stream, TestContext.Current.CancellationToken);
        Assert.Equal("status", roundTrip.Operation);

        using var badLength = new MemoryStream(new byte[4]);
        await Assert.ThrowsAsync<InvalidDataException>(() => UpdaterControlWire.ReadAsync<UpdaterControlRequest>(badLength, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task UpdateLifecycleWire_AndUpdateClientPolicy_CoverFramingAndGuards()
    {
        string nonce = new('a', 64);
        string diag = Guid.NewGuid().ToString("N");
        var launch = new UpdateLaunch(1, nonce, "AudioPilot.Update." + nonce, Environment.ProcessId, 123456, @"C:\Apps\AudioPilot.Updater.exe", diag, false, true);

        Assert.Equal($"AudioPilot.Update.Attach.{Environment.ProcessId}.123456", UpdateLifecycleWire.AttachmentPipe(Environment.ProcessId, 123456));
        UpdateMessage msg = UpdateLifecycleWire.Message(launch, "ready", "ok", visible: true);
        Assert.Equal(nonce, msg.Nonce);
        Assert.Equal("ready", msg.Kind);
        Assert.Equal("ok", msg.Reason);
        Assert.True(msg.Visible);

        // ParseLaunch valid & invalid.
        string serialized = UpdateLifecycleWire.SerializeLaunch(launch);
        UpdateLaunch parsed = UpdateLifecycleWire.ParseLaunch(serialized, diag);
        Assert.Equal(launch.Nonce, parsed.Nonce);
        Assert.Throws<InvalidDataException>(() => UpdateLifecycleWire.ParseLaunch(serialized, Guid.NewGuid().ToString("N")));
        Assert.Throws<InvalidDataException>(() => UpdateLifecycleWire.ParseLaunch(new string('x', 9000), diag));

        // WriteAsync / ReadAsync round-trip + PID mismatch rejection.
        using var pipe = new MemoryStream();
        await UpdateLifecycleWire.WriteAsync(pipe, msg, TestContext.Current.CancellationToken);
        pipe.Position = 0;
        UpdateMessage readBack = await UpdateLifecycleWire.ReadAsync(pipe, launch, Environment.ProcessId, TestContext.Current.CancellationToken);
        Assert.Equal("ready", readBack.Kind);

        pipe.Position = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() => UpdateLifecycleWire.ReadAsync(pipe, launch, Environment.ProcessId + 1, TestContext.Current.CancellationToken));

        // WriteLaunchAsync framing.
        using var launchStream = new MemoryStream();
        await UpdateLifecycleWire.WriteLaunchAsync(launchStream, launch, TestContext.Current.CancellationToken);
        Assert.True(launchStream.Length > 4);
        int len = BinaryPrimitives.ReadInt32LittleEndian(launchStream.ToArray().AsSpan(0, 4));
        Assert.Equal(launchStream.Length - 4, len);

        // UpdateClientPolicy guards & invalid base64 rejection.
        Assert.False(UpdateClientPolicy.IsHelperPath("relative.exe"));
        Assert.Throws<InvalidOperationException>(UpdateClientPolicy.RequirePackaged);
        Assert.Throws<InvalidOperationException>(UpdateClientPolicy.RequireConfigured);
        byte[] badBase64Policy = Encoding.UTF8.GetBytes("{\"Schema\":1,\"CandidateVersion\":\"1.0.1\",\"BootstrapRoot\":\"!!!not-base64!!!\",\"PublisherSha256\":\"" + new string('A', 64) + "\",\"Channel\":\"staging\"}");
        Assert.Throws<InvalidDataException>(() => UpdateClientPolicy.Parse(badBase64Policy));
    }
}
