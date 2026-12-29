using AudioPilot.Constants;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.TestDoubles;

namespace AudioPilot.Tests.Services.Audio;

public sealed class AudioDeviceListenStateHelperTests
{
    private static QueueInputListenPropertyReader DisabledMonitor()
    {
        var reader = new QueueInputListenPropertyReader();
        reader.ListenEnabledResults.Enqueue((true, false, null));
        reader.RenderTargetResults.Enqueue((true, null, null));
        return reader;
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, false)]
    public void FailedExplicitListenEnableDoesNotDisableAnExistingOrUnknownMonitor(bool known, bool active)
    {
        var resolver = new FakeInputListenAudioDeviceResolver
        {
            DefaultRecordingEndpoint = new FakeAudioEndpointInfo("mic", "Microphone"),
            DefaultPlaybackEndpoint = new FakeAudioEndpointInfo("output", "Speakers"),
        };
        var reader = new QueueInputListenPropertyReader();
        reader.ListenEnabledResults.Enqueue((known, active, null));
        reader.ListenEnabledResults.Enqueue((true, true, null));
        var writer = new FakeInputListenPropertyWriter { Result = false };
        var helper = new AudioDeviceListenStateHelper(Logger.Instance, writer, reader, resolver);
        Assert.False(helper.SetCurrentInputListenState(true, null, null).Applied);
        Assert.Equal(1, writer.Calls);
        Assert.True(writer.LastEnabled);
    }

    [Theory]
    [InlineData(true, true, null, true)]
    [InlineData(true, true, "other", false)]
    [InlineData(false, true, null, false)]
    [InlineData(true, false, null, false)]
    public void FailedListenEnableClosesOnlyTheVerifiedNewMonitor(bool enabled, bool targetRead, string? target, bool close)
    {
        var resolver = new FakeInputListenAudioDeviceResolver
        {
            DefaultRecordingEndpoint = new FakeAudioEndpointInfo("mic", "Microphone"),
            DefaultPlaybackEndpoint = new FakeAudioEndpointInfo("output", "Speakers"),
        };
        var reader = new QueueInputListenPropertyReader();
        reader.ListenEnabledResults.Enqueue((true, false, null));
        reader.RenderTargetResults.Enqueue((true, "previous", null));
        reader.ListenEnabledResults.Enqueue((true, enabled, null));
        reader.RenderTargetResults.Enqueue((targetRead, target, null));
        var writer = new FakeInputListenPropertyWriter { Result = false, Error = "failed" };
        var helper = new AudioDeviceListenStateHelper(Logger.Instance, writer, reader, resolver);

        var result = helper.ApplyInputListenTransition(null, true, null, null, requireRestorable: true);

        Assert.False(result.ChangeResult.Applied);
        Assert.Null(result.Restore);
        Assert.Equal(close ? 2 : 1, writer.Calls);
        Assert.Equal(!close, writer.LastEnabled);
        if (close)
        {
            Assert.True(writer.LastRestoreDisabledTarget);
            Assert.Equal("previous", writer.LastRenderDeviceId);
        }
    }

    [Fact]
    public void NewRoutineWithIdenticalValuesSurvivesReleaseOfPreviousOwner()
    {
        var input = new FakeAudioEndpointInfo("mic", "Microphone");
        var resolver = new FakeInputListenAudioDeviceResolver
        {
            DefaultPlaybackEndpoint = new FakeAudioEndpointInfo("output", "Speakers"),
        };
        resolver.RecordingEndpointsById[input.Id] = input;
        var reader = new QueueInputListenPropertyReader();
        var writer = new FakeInputListenPropertyWriter();
        var helper = new AudioDeviceListenStateHelper(Logger.Instance, writer, reader, resolver);
        InputListenRestore Enable()
        {
            reader.ListenEnabledResults.Enqueue((true, false, null));
            reader.ListenEnabledResults.Enqueue((true, true, null));
            return Assert.IsType<InputListenRestore>(
                helper.ApplyInputListenTransition(input.Id, true, null, null, requireRestorable: true).Restore);
        }

        var first = Enable();
        var second = Enable();
        helper.ObserveListenChange(input.Id, first);
        Assert.Equal(4, reader.ListenEnabledCalls);
        helper.ReleaseRestore(input.Id, first);
        Assert.True(helper.HasPendingRestores);
        Assert.Equal(InputListenApplyStatus.NewerCommand,
            helper.SetInputListenState(input.Id, false, null, null, restoreIfUnchanged: first).Status);
        reader.ListenEnabledResults.Enqueue((true, true, null));
        Assert.True(helper.SetInputListenState(input.Id, false, null, null, restoreIfUnchanged: second).Verified);
        Assert.False(helper.HasPendingRestores);
        Assert.Equal(3, writer.Calls);
    }

    [Theory]
    [InlineData(true, false, true, null, true)]
    [InlineData(true, true, true, "output", true)]
    [InlineData(false, false, true, "output", true)]
    [InlineData(true, false, false, null, true)]
    [InlineData(true, true, true, null, false)]
    [InlineData(false, false, true, null, false)]
    [InlineData(true, true, false, null, false)]
    public void ListenObservation_OnlyConfirmedDeparturesCancelRestore(
        bool stateRead, bool observed, bool targetRead, string? target, bool superseded)
    {
        var input = new FakeAudioEndpointInfo("mic", "Microphone");
        var resolver = new FakeInputListenAudioDeviceResolver
        {
            DefaultRecordingEndpoint = input,
            DefaultPlaybackEndpoint = new FakeAudioEndpointInfo("output", "Speakers"),
        };
        resolver.RecordingEndpointsById[input.Id] = input;
        var reader = new QueueInputListenPropertyReader();
        var writer = new FakeInputListenPropertyWriter();
        var helper = new AudioDeviceListenStateHelper(Logger.Instance, writer, reader, resolver);
        reader.ListenEnabledResults.Enqueue((true, false, null));
        reader.ListenEnabledResults.Enqueue((true, true, null));
        var transition = helper.ApplyInputListenTransition(input.Id, true, null, null, requireRestorable: true);
        Assert.True(helper.HasPendingRestores);
        Assert.NotNull(transition.Restore);

        helper.ObserveListenChange("another-input", transition.Restore);
        Assert.Equal(2, reader.ListenEnabledCalls);
        reader.ListenEnabledResults.Enqueue((stateRead, observed, null));
        reader.RenderTargetResults.Enqueue((targetRead, target, null));
        helper.ObserveListenChange(input.Id, transition.Restore);
        Assert.Equal(!superseded, helper.HasPendingRestores);

        // At release Windows has returned to exactly what the routine applied.
        reader.ListenEnabledResults.Enqueue((true, true, null));
        var result = helper.SetInputListenState(input.Id, false, null, null, restoreIfUnchanged: transition.Restore);
        Assert.Equal(superseded ? InputListenApplyStatus.Superseded : InputListenApplyStatus.AppliedVerified, result.Status);
        Assert.Equal(superseded ? 1 : 2, writer.Calls);
        Assert.False(helper.HasPendingRestores);
        helper.ObserveListenChange(input.Id, transition.Restore);
        Assert.Equal(superseded ? 3 : 5, reader.ListenEnabledCalls);
    }

    [Theory]
    [InlineData(false, false)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public void ExplicitUnavailableOrAmbiguousOutput_DoesNotFallBackToDefaultSpeakers(bool toggle, bool ambiguous)
    {
        var speakers = new FakeAudioEndpointInfo("speakers", "Speakers");
        var resolver = new FakeInputListenAudioDeviceResolver
        {
            DefaultRecordingEndpoint = new FakeAudioEndpointInfo("mic", "Microphone"),
            DefaultPlaybackEndpoint = speakers,
        };
        if (ambiguous)
        {
            resolver.ActivePlaybackDeviceInfos.Add(new() { Id = "a", Name = "Headphones", StableId = "shared" });
            resolver.ActivePlaybackDeviceInfos.Add(new() { Id = "b", Name = "Headphones", StableId = "shared" });
        }
        var writer = new FakeInputListenPropertyWriter();
        var reader = new QueueInputListenPropertyReader();
        var helper = new AudioDeviceListenStateHelper(Logger.Instance, writer, reader, resolver);

        InputListenStateChangeResult result = toggle
            ? helper.ToggleCurrentInputListenState("missing", "Headphones", ambiguous ? "shared" : "missing-stable")
            : helper.SetCurrentInputListenState(true, "missing", "Headphones", ambiguous ? "shared" : "missing-stable");

        Assert.False(result.Applied);
        Assert.Equal(AppConstants.Audio.ErrorCodes.Listen.MonitorOutputUnavailable, result.Error);
        Assert.Equal("mic", result.InputDeviceId);
        Assert.Equal(0, writer.Calls);
        Assert.Equal(0, resolver.GetDefaultPlaybackEndpointCalls);
        Assert.Equal(0, speakers.DisposeCalls);
    }

    [Fact]
    public void Disabling_DoesNotRequireTheConfiguredOrDefaultOutput()
    {
        var resolver = new FakeInputListenAudioDeviceResolver { DefaultRecordingEndpoint = new FakeAudioEndpointInfo("mic", "Microphone") };
        var writer = new FakeInputListenPropertyWriter();
        var helper = new AudioDeviceListenStateHelper(Logger.Instance, writer, new QueueInputListenPropertyReader(), resolver);

        InputListenStateChangeResult result = helper.SetCurrentInputListenState(false, "missing", "Headphones", "missing-stable");

        Assert.True(result.Verified);
        Assert.False(result.Enabled);
        Assert.Equal("mic", result.InputDeviceId);
        Assert.Null(result.MonitorOutputDeviceId);
        Assert.Null(writer.LastRenderDeviceId);
        Assert.Equal(1, writer.Calls);
        Assert.Equal(0, resolver.GetDefaultPlaybackEndpointCalls);
    }

    [Theory]
    [InlineData(false, "verified")]
    [InlineData(true, "verified")]
    [InlineData(false, "unverified")]
    [InlineData(true, "unverified")]
    [InlineData(false, "write-failed")]
    [InlineData(true, "write-failed")]
    public void EndpointCleanupFailures_PreserveWriteResultAndReleaseBothEndpoints(bool toggle, string outcome)
    {
        using var loggerScope = new TestLoggerScope(nameof(AudioDeviceListenStateHelperTests), "listen-cleanup.log", LogLevel.Warning);
        var input = new FakeAudioEndpointInfo("mic", "Microphone") { DisposeException = new InvalidOperationException("Input cleanup failed") };
        var output = new FakeAudioEndpointInfo("headset", "Headphones") { DisposeException = new InvalidOperationException("Output cleanup failed") };
        var resolver = new FakeInputListenAudioDeviceResolver { DefaultRecordingEndpoint = input, DefaultPlaybackEndpoint = output };
        var writer = new FakeInputListenPropertyWriter { Result = outcome != "write-failed", Error = outcome == "write-failed" ? "write-denied" : null };
        var reader = DisabledMonitor();
        reader.ListenEnabledResults.Enqueue((outcome != "unverified", true, null));
        reader.RenderTargetResults.Enqueue((true, null, null));
        var helper = new AudioDeviceListenStateHelper(loggerScope.Logger, writer, reader, resolver);

        InputListenStateChangeResult result = toggle ? helper.ToggleCurrentInputListenState(null, null) : helper.SetCurrentInputListenState(true, null, null);

        Assert.Equal(outcome != "write-failed", result.Applied);
        Assert.Equal(outcome == "verified", result.Verified);
        Assert.Equal(outcome switch { "write-failed" => "write-denied", "unverified" => AppConstants.Audio.ErrorCodes.Listen.StateVerifyUnknown, _ => null }, result.Error);
        Assert.Equal("mic", result.InputDeviceId);
        Assert.Equal("Microphone", result.InputDeviceName);
        Assert.Equal("headset", result.MonitorOutputDeviceId);
        Assert.Equal("Headphones", result.MonitorOutputDeviceName);
        Assert.Null(writer.LastRenderDeviceId);
        Assert.Equal(1, input.DisposeCalls);
        Assert.Equal(1, output.DisposeCalls);
        Assert.Equal(2, loggerScope.DisposeAndReadLogText().Split("listen-endpoint-dispose-failed").Length - 1);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EndpointCleanupFailures_PreserveStatusResultAndReleaseBothEndpoints(bool nameFails)
    {
        var input = new FakeAudioEndpointInfo("mic", "Microphone") { DisposeException = new InvalidOperationException("Input cleanup failed") };
        var output = new FakeAudioEndpointInfo("headset", "Headphones")
        {
            DisposeException = new InvalidOperationException("Output cleanup failed"),
            NameException = nameFails ? new InvalidOperationException("Name unavailable") : null,
        };
        var resolver = new FakeInputListenAudioDeviceResolver { DefaultRecordingEndpoint = input };
        resolver.PlaybackEndpointsById["headset"] = output;
        var reader = new QueueInputListenPropertyReader();
        reader.ListenEnabledResults.Enqueue((true, true, null));
        reader.RenderTargetResults.Enqueue((true, "headset", null));
        var helper = new AudioDeviceListenStateHelper(Logger.Instance, new FakeInputListenPropertyWriter(), reader, resolver);

        bool success = helper.TryGetCurrentInputListenTargetOutputDeviceName(out string? name, out string? error);

        Assert.Equal(!nameFails, success);
        Assert.Equal(nameFails ? null : "Headphones", name);
        Assert.Equal(nameFails ? AppConstants.Audio.ErrorCodes.Listen.StateReadException : null, error);
        Assert.Equal(1, input.DisposeCalls);
        Assert.Equal(1, output.DisposeCalls);
    }

    [Fact]
    public void OptionalNameReadFailure_DoesNotPreventMonitoringOrInventDeviceNames()
    {
        var input = new FakeAudioEndpointInfo("mic") { NameException = new InvalidOperationException("Name unavailable") };
        var output = new FakeAudioEndpointInfo("headset") { NameException = new InvalidOperationException("Name unavailable") };
        var resolver = new FakeInputListenAudioDeviceResolver { DefaultRecordingEndpoint = input, DefaultPlaybackEndpoint = output };
        var reader = DisabledMonitor();
        reader.ListenEnabledResults.Enqueue((true, true, null));
        reader.RenderTargetResults.Enqueue((true, null, null));
        var helper = new AudioDeviceListenStateHelper(Logger.Instance, new FakeInputListenPropertyWriter(), reader, resolver);

        InputListenStateChangeResult result = helper.SetCurrentInputListenState(true, null, null);

        Assert.True(result.Verified);
        Assert.Equal("mic", result.InputDeviceId);
        Assert.Null(result.InputDeviceName);
        Assert.Equal("headset", result.MonitorOutputDeviceId);
        Assert.Null(result.MonitorOutputDeviceName);
    }

    [Fact]
    public void ListenRuntimePreservesNameOnlyPreference()
    {
        var resolver = new FakeInputListenAudioDeviceResolver { DefaultRecordingEndpoint = new FakeAudioEndpointInfo("input", "Microphone") };
        resolver.ActivePlaybackDeviceInfos.Add(new() { Id = "output", Name = "Preferred output" });
        resolver.PlaybackEndpointsById["output"] = new FakeAudioEndpointInfo("output", "Preferred output");
        var writer = new FakeInputListenPropertyWriter();
        var reader = DisabledMonitor();
        reader.ListenEnabledResults.Enqueue((true, true, null));
        reader.RenderTargetResults.Enqueue((true, "output", null));
        var helper = new AudioDeviceListenStateHelper(Logger.Instance, writer, reader, resolver);
        Assert.True(helper.SetCurrentInputListenState(true, null, "Preferred output").Applied);
        Assert.Equal("output", writer.LastRenderDeviceId);
    }

    [Theory]
    [InlineData(false, "old")]
    [InlineData(true, "old")]
    [InlineData(false, null)]
    [InlineData(true, null)]
    public void ListenRuntimeResolvesStableIdentityDespiteDuplicateNames(bool ambiguous, string? preferredId)
    {
        var resolver = new FakeInputListenAudioDeviceResolver { DefaultRecordingEndpoint = new FakeAudioEndpointInfo("input", "Microphone") };
        resolver.ActivePlaybackDeviceInfos.Add(new() { Id = "first", Name = "Same", StableId = "opaque" });
        resolver.ActivePlaybackDeviceInfos.Add(new() { Id = "second", Name = "Same", StableId = ambiguous ? "opaque" : "other" });
        resolver.PlaybackEndpointsById["first"] = new FakeAudioEndpointInfo("first", "Same");
        var writer = new FakeInputListenPropertyWriter();
        var reader = DisabledMonitor();
        reader.ListenEnabledResults.Enqueue((true, true, null));
        reader.RenderTargetResults.Enqueue((true, "first", null));
        var helper = new AudioDeviceListenStateHelper(Logger.Instance, writer, reader, resolver);
        InputListenStateChangeResult result = helper.SetCurrentInputListenState(true, preferredId, "Same", "opaque");
        Assert.Equal(!ambiguous, result.Applied);
        Assert.Equal(ambiguous ? null : "first", writer.LastRenderDeviceId);
    }

    [Fact]
    public void TryGetCurrentInputListenTargetOutputDeviceName_ReturnsFailure_WhenTargetEndpointUnavailable()
    {
        using var loggerScope = new TestLoggerScope(nameof(AudioDeviceListenStateHelperTests), "listen-helper-target.log", LogLevel.Trace);
        var resolver = new FakeInputListenAudioDeviceResolver
        {
            DefaultRecordingEndpoint = new FakeAudioEndpointInfo("input-1", "Microphone")
        };
        var reader = new QueueInputListenPropertyReader();
        reader.ListenEnabledResults.Enqueue((true, true, null));
        reader.RenderTargetResults.Enqueue((true, "missing-output", null));

        var helper = new AudioDeviceListenStateHelper(loggerScope.Logger, new FakeInputListenPropertyWriter(), reader, resolver);

        bool success = helper.TryGetCurrentInputListenTargetOutputDeviceName(out string? targetOutputDeviceName, out string? error);

        Assert.False(success);
        Assert.Null(targetOutputDeviceName);
        Assert.Equal(AppConstants.Audio.ErrorCodes.Listen.StateReadFailed, error);
    }

    [Fact]
    public void TryGetCurrentInputListenTargetOutputDeviceName_ReturnsNull_WhenListenDisabled()
    {
        using var loggerScope = new TestLoggerScope(nameof(AudioDeviceListenStateHelperTests), "listen-helper-disabled.log");
        var resolver = new FakeInputListenAudioDeviceResolver
        {
            DefaultRecordingEndpoint = new FakeAudioEndpointInfo("input-1", "Microphone")
        };
        var reader = new QueueInputListenPropertyReader();
        reader.ListenEnabledResults.Enqueue((true, false, null));
        reader.RenderTargetResults.Enqueue((true, "stale-output", null));

        var helper = new AudioDeviceListenStateHelper(loggerScope.Logger, new FakeInputListenPropertyWriter(), reader, resolver);

        bool success = helper.TryGetCurrentInputListenTargetOutputDeviceName(out string? targetOutputDeviceName, out string? error);

        Assert.True(success);
        Assert.Null(targetOutputDeviceName);
        Assert.Null(error);
        Assert.Equal(1, reader.ListenEnabledCalls);
        Assert.Equal(0, reader.RenderTargetCalls);
    }

    [Fact]
    public void TrySetCurrentInputListenState_ReturnsNoDefaultOutputDevice_WhenEnabledWithoutPlaybackTarget()
    {
        using var loggerScope = new TestLoggerScope(nameof(AudioDeviceListenStateHelperTests), "listen-helper-no-output.log");
        var resolver = new FakeInputListenAudioDeviceResolver
        {
            DefaultRecordingEndpoint = new FakeAudioEndpointInfo("input-1", "Microphone")
        };

        var helper = new AudioDeviceListenStateHelper(loggerScope.Logger, new FakeInputListenPropertyWriter(), new QueueInputListenPropertyReader(), resolver);

        bool success = helper.TrySetCurrentInputListenState(true, null, out bool changed, out string? error);

        Assert.False(success);
        Assert.False(changed);
        Assert.Equal(AppConstants.Audio.ErrorCodes.Listen.NoDefaultOutputDevice, error);
    }

    [Fact]
    public void TryToggleCurrentInputListenState_ReturnsReadError_WhenCurrentStateCannotBeRead()
    {
        using var loggerScope = new TestLoggerScope(nameof(AudioDeviceListenStateHelperTests), "listen-helper-toggle.log");
        var resolver = new FakeInputListenAudioDeviceResolver
        {
            DefaultRecordingEndpoint = new FakeAudioEndpointInfo("input-1", "Microphone")
        };
        var reader = new QueueInputListenPropertyReader();
        reader.ListenEnabledResults.Enqueue((false, false, AppConstants.Audio.ErrorCodes.Listen.StateReadFailed));

        var helper = new AudioDeviceListenStateHelper(loggerScope.Logger, new FakeInputListenPropertyWriter(), reader, resolver);

        bool success = helper.TryToggleCurrentInputListenState(null, out bool enabled, out string? error);

        Assert.False(success);
        Assert.False(enabled);
        Assert.Equal(AppConstants.Audio.ErrorCodes.Listen.StateReadFailed, error);
    }

    [Fact]
    public void TrySetCurrentInputListenState_RemapsStalePreferredOutputId_ByUniqueNameMatch()
    {
        using var loggerScope = new TestLoggerScope(nameof(AudioDeviceListenStateHelperTests), "listen-helper-remap.log", LogLevel.Trace);
        var writer = new FakeInputListenPropertyWriter();
        var resolver = new FakeInputListenAudioDeviceResolver
        {
            DefaultRecordingEndpoint = new FakeAudioEndpointInfo("input-1", "Microphone")
        };
        resolver.PlaybackEndpointsById["fresh-output"] = new FakeAudioEndpointInfo("fresh-output", "Bluetooth Headset Stereo");
        resolver.ActivePlaybackDeviceInfos.Add(new CycleDevice { Id = "fresh-output", Name = "Bluetooth Headset Stereo" });
        var reader = DisabledMonitor();
        reader.ListenEnabledResults.Enqueue((true, true, null));
        reader.RenderTargetResults.Enqueue((true, "fresh-output", null));

        var helper = new AudioDeviceListenStateHelper(loggerScope.Logger, writer, reader, resolver);

        bool success = helper.TrySetCurrentInputListenState(
            true,
            "missing-output",
            "Bluetooth Headset",
            out bool changed,
            out string? error);

        Assert.True(success);
        Assert.True(changed);
        Assert.Null(error);
        Assert.Equal("fresh-output", writer.LastRenderDeviceId);
    }

    [Fact]
    public void TrySetCurrentInputListenState_ReturnsVerifyMismatch_WhenVerifiedRenderTargetDiffers()
    {
        using var loggerScope = new TestLoggerScope(nameof(AudioDeviceListenStateHelperTests), "listen-helper-verify-mismatch.log");
        var writer = new FakeInputListenPropertyWriter();
        var resolver = new FakeInputListenAudioDeviceResolver
        {
            DefaultRecordingEndpoint = new FakeAudioEndpointInfo("input-1", "Microphone"),
            DefaultPlaybackEndpoint = new FakeAudioEndpointInfo("output-1", "Speakers")
        };
        var reader = DisabledMonitor();
        reader.ListenEnabledResults.Enqueue((true, true, null));
        reader.RenderTargetResults.Enqueue((true, "output-2", null));

        var helper = new AudioDeviceListenStateHelper(loggerScope.Logger, writer, reader, resolver);

        bool success = helper.TrySetCurrentInputListenState(true, null, out bool changed, out string? error);

        Assert.False(success);
        Assert.False(changed);
        Assert.Equal(AppConstants.Audio.ErrorCodes.Listen.StateVerifyMismatch, error);
        Assert.Null(writer.LastRenderDeviceId);
    }

    [Theory]
    [InlineData(true, true, false, false, null)]
    [InlineData(true, false, false, true, "wrong-output")]
    [InlineData(false, true, true, false, null)]
    public void SetCurrentInputListenState_RejectsKnownMismatch_WhenOtherPropertyCannotBeRead(
        bool enabled, bool stateReadable, bool postEnabled, bool targetReadable, string? postTargetId)
    {
        using var loggerScope = new TestLoggerScope(nameof(AudioDeviceListenStateHelperTests), "listen-helper-partial-mismatch.log");
        var resolver = new FakeInputListenAudioDeviceResolver
        {
            DefaultRecordingEndpoint = new FakeAudioEndpointInfo("input-1", "Microphone"),
            DefaultPlaybackEndpoint = new FakeAudioEndpointInfo("output-1", "Speakers")
        };
        var reader = enabled ? DisabledMonitor() : new QueueInputListenPropertyReader();
        reader.ListenEnabledResults.Enqueue((stateReadable, postEnabled, null));
        reader.RenderTargetResults.Enqueue((targetReadable, postTargetId, null));
        var helper = new AudioDeviceListenStateHelper(loggerScope.Logger, new FakeInputListenPropertyWriter(), reader, resolver);

        InputListenStateChangeResult result = helper.SetCurrentInputListenState(enabled, null, null);

        Assert.False(result.Applied);
        Assert.Equal(AppConstants.Audio.ErrorCodes.Listen.StateVerifyMismatch, result.Error);
    }

    [Fact]
    public void SetCurrentInputListenState_ReturnsAppliedUnverifiedAndLogsWarning_WhenVerificationCannotReadBack()
    {
        using var loggerScope = new TestLoggerScope(nameof(AudioDeviceListenStateHelperTests), "listen-helper-verify-unknown.log", LogLevel.Warning);
        var writer = new FakeInputListenPropertyWriter();
        var resolver = new FakeInputListenAudioDeviceResolver
        {
            DefaultRecordingEndpoint = new FakeAudioEndpointInfo("input-1", "Microphone"),
            DefaultPlaybackEndpoint = new FakeAudioEndpointInfo("output-1", "Speakers")
        };
        var reader = DisabledMonitor();
        reader.ListenEnabledResults.Enqueue((false, false, AppConstants.Audio.ErrorCodes.Listen.StateReadFailed));
        reader.RenderTargetResults.Enqueue((true, null, null));

        var helper = new AudioDeviceListenStateHelper(loggerScope.Logger, writer, reader, resolver);

        InputListenStateChangeResult result = helper.SetCurrentInputListenState(true, null, string.Empty);
        string logText = loggerScope.DisposeAndReadLogText();

        Assert.Equal(InputListenApplyStatus.AppliedUnverified, result.Status);
        Assert.True(result.Applied);
        Assert.False(result.Verified);
        Assert.True(result.Enabled);
        Assert.Equal(AppConstants.Audio.ErrorCodes.Listen.StateVerifyUnknown, result.Error);
        Assert.Contains(AppConstants.Audio.LogEvents.Listen.SetVerifyUnknown, logText);
        Assert.Contains("stateReadVerified=False", logText);
        Assert.Contains("renderTargetReadVerified=True", logText);
    }

    [Fact]
    public void TryToggleCurrentInputListenState_UsesSameInputEndpointForReadAndWrite()
    {
        using var loggerScope = new TestLoggerScope(nameof(AudioDeviceListenStateHelperTests), "listen-helper-stable-input.log");
        var writer = new FakeInputListenPropertyWriter();
        var resolver = new FakeInputListenAudioDeviceResolver
        {
            DefaultPlaybackEndpoint = new FakeAudioEndpointInfo("output-1", "Speakers")
        };
        resolver.DefaultRecordingEndpoints.Enqueue(new FakeAudioEndpointInfo("input-1", "Microphone A"));
        resolver.DefaultRecordingEndpoints.Enqueue(new FakeAudioEndpointInfo("input-2", "Microphone B"));
        var reader = new QueueInputListenPropertyReader();
        reader.ListenEnabledResults.Enqueue((true, false, null));
        reader.ListenEnabledResults.Enqueue((true, true, null));
        reader.RenderTargetResults.Enqueue((true, null, null));

        var helper = new AudioDeviceListenStateHelper(loggerScope.Logger, writer, reader, resolver);

        bool success = helper.TryToggleCurrentInputListenState(null, out bool enabled, out string? error);

        Assert.True(success);
        Assert.True(enabled);
        Assert.Null(error);
        Assert.Equal("input-1", writer.LastInputDeviceId);
        Assert.Null(writer.LastRenderDeviceId);
        Assert.Equal(1, resolver.GetDefaultRecordingEndpointCalls);
    }

    [Theory]
    [InlineData(null)]
    [InlineData("missing-output")]
    public void GetCurrentInputListenStatus_ReportsUnavailableTargetDistinctlyFromUnknown(string? target)
    {
        var resolver = new FakeInputListenAudioDeviceResolver
        {
            DefaultRecordingEndpoint = new FakeAudioEndpointInfo("input-1", "Microphone"),
        };
        var reader = new QueueInputListenPropertyReader();
        reader.ListenEnabledResults.Enqueue((true, true, null));
        reader.RenderTargetResults.Enqueue((true, target, null));
        var helper = new AudioDeviceListenStateHelper(Logger.Instance, new FakeInputListenPropertyWriter(), reader, resolver);

        InputListenStatusSnapshot status = helper.GetCurrentInputListenStatus();

        Assert.True(status.Enabled);
        Assert.Null(status.MonitorTargetOutputDeviceName);
        Assert.True(status.MonitorTargetUnavailable);
    }

    [Fact]
    public void GetCurrentInputListenStatus_DefaultEmptyTarget_ResolvesCurrentDefaultPlaybackDeviceName()
    {
        var resolver = new FakeInputListenAudioDeviceResolver
        {
            DefaultRecordingEndpoint = new FakeAudioEndpointInfo("input-1", "Microphone"),
            DefaultPlaybackEndpoint = new FakeAudioEndpointInfo("output-1", "Speakers"),
        };
        var reader = new QueueInputListenPropertyReader();
        reader.ListenEnabledResults.Enqueue((true, true, null));
        reader.RenderTargetResults.Enqueue((true, null, null));
        var helper = new AudioDeviceListenStateHelper(Logger.Instance, new FakeInputListenPropertyWriter(), reader, resolver);

        InputListenStatusSnapshot status = helper.GetCurrentInputListenStatus();

        Assert.True(status.Enabled);
        Assert.Equal("Speakers", status.MonitorTargetOutputDeviceName);
        Assert.False(status.MonitorTargetUnavailable);
    }

    [Fact]
    public void InputListenAudioDeviceResolver_GetDefaultPlaybackEndpoint_ReturnsNullOnElementNotFoundComException()
    {
        var resolver = new InputListenAudioDeviceResolver(
            static () => null,
            static () => throw new InvalidOperationException("No default", new System.Runtime.InteropServices.COMException("Not found", unchecked((int)0x80070490))),
            static _ => null,
            static () => []);

        Assert.Null(resolver.GetDefaultPlaybackEndpoint());
    }

    [Fact]
    public void ApplyInputListenTransition_SwitchesMonitorTarget_WhenListenAlreadyEnabled()
    {
        var writer = new FakeInputListenPropertyWriter();
        var resolver = new FakeInputListenAudioDeviceResolver
        {
            DefaultRecordingEndpoint = new FakeAudioEndpointInfo("input-1", "Microphone"),
            DefaultPlaybackEndpoint = new FakeAudioEndpointInfo("output-1", "Speakers"),
        };
        resolver.PlaybackEndpointsById["output-1"] = new FakeAudioEndpointInfo("output-1", "Speakers");
        resolver.PlaybackEndpointsById["output-2"] = new FakeAudioEndpointInfo("output-2", "Headphones");

        var reader = new QueueInputListenPropertyReader();
        // Initial read: Listen already enabled, targeting output-1
        reader.ListenEnabledResults.Enqueue((true, true, null));
        reader.RenderTargetResults.Enqueue((true, "output-1", null));
        // Post-write verification: Listen enabled, now targeting output-2
        reader.ListenEnabledResults.Enqueue((true, true, null));
        reader.RenderTargetResults.Enqueue((true, "output-2", null));

        var helper = new AudioDeviceListenStateHelper(Logger.Instance, writer, reader, resolver);

        AudioDeviceListenStateHelper.InputListenTransitionResult transition = helper.ApplyInputListenTransition(
            inputDeviceId: null,
            enabled: true,
            preferredRenderDeviceId: "output-2",
            preferredRenderDeviceName: "Headphones");

        Assert.True(transition.ChangeResult.Applied);
        Assert.True(transition.Changed);
        Assert.True(transition.HasOriginal);
        Assert.True(transition.OriginalEnabled);
        Assert.Equal("output-1", transition.OriginalRenderTargetId);
        Assert.Equal(1, writer.Calls);
        Assert.Equal("output-2", writer.LastRenderDeviceId);

        // Repeating with matching target output-2 is a no-op (Changed == false, no extra write)
        reader.ListenEnabledResults.Enqueue((true, true, null));
        reader.RenderTargetResults.Enqueue((true, "output-2", null));

        AudioDeviceListenStateHelper.InputListenTransitionResult sameTarget = helper.ApplyInputListenTransition(
            inputDeviceId: null,
            enabled: true,
            preferredRenderDeviceId: "output-2",
            preferredRenderDeviceName: "Headphones");

        Assert.True(sameTarget.ChangeResult.Applied);
        Assert.False(sameTarget.Changed);
        Assert.Equal(1, writer.Calls);
    }
}
