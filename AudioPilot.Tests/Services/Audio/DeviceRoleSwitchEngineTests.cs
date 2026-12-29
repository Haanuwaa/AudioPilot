using System.Runtime.InteropServices;
using AudioPilot.Constants;
using AudioPilot.Tests.Helpers;
using NRole = NAudio.CoreAudioApi.Role;

namespace AudioPilot.Tests.Services.Audio;

[Collection("RuntimeTuningConfigIsolation")]
public sealed class DeviceRoleSwitchEngineTests : IDisposable
{
    private readonly int _originalRetryDelayMs = RuntimeTuningConfig.SwitchRetryDelayMs;
    private readonly int _originalMaxDelayMs = RuntimeTuningConfig.SwitchRetryMaxDelayMs;
    private readonly int _originalMaxRetries = RuntimeTuningConfig.SwitchMaxRetries;

    public void Dispose()
    {
        RuntimeTuningConfig.SwitchRetryDelayMs = _originalRetryDelayMs;
        RuntimeTuningConfig.SwitchRetryMaxDelayMs = _originalMaxDelayMs;
        RuntimeTuningConfig.SwitchMaxRetries = _originalMaxRetries;
    }

    public DeviceRoleSwitchEngineTests()
    {
        RuntimeTuningConfig.SwitchRetryDelayMs = AppConstants.Timing.SwitchRetryDelayMs;
        RuntimeTuningConfig.SwitchRetryMaxDelayMs = AppConstants.Timing.SwitchRetryMaxDelayMs;
        RuntimeTuningConfig.SwitchMaxRetries = AppConstants.Timing.SwitchMaxRetries;
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedSwitch_RollsBackRemainingRoles_WhenOneRollbackFails(bool output)
    {
        RuntimeTuningConfig.SwitchMaxRetries = 1;
        using var loggerScope = new TestLoggerScope(nameof(DeviceRoleSwitchEngineTests), "switch-rollback-partial.log");
        var rollbackAttempts = new List<NRole>();
        bool applied = false;
        void Apply(string id, NRole role)
        {
            if (id == "target") { applied = true; return; }
            rollbackAttempts.Add(role);
            if (role == NRole.Multimedia) throw new COMException("Endpoint disappeared");
        }
        string GetDefault(NRole role) => !applied ? $"original-{role}" : role == NRole.Communications ? "external-choice" : "target";

        bool success = output
            ? await DeviceRoleSwitchEngine.TrySwitchOutputRolesAsync(
                "target", [NRole.Multimedia, NRole.Console, NRole.Communications], Apply, GetDefault, loggerScope.Logger,
                "rollback-test", "test", cancellationToken: TestContext.Current.CancellationToken)
            : await DeviceRoleSwitchEngine.TrySwitchInputRolesAsync(
                "target", "Microphone", [NRole.Multimedia, NRole.Console, NRole.Communications], Apply, GetDefault, loggerScope.Logger,
                "rollback-test", "test", false, false, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(success);
        Assert.Equal([NRole.Multimedia, NRole.Console], rollbackAttempts);
        Assert.Contains("role=Multimedia", loggerScope.DisposeAndReadLogText());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Switch_WithMissingPreviousDefault_AssignsValidTarget(bool output)
    {
        string? current = null;
        using var logger = new TestLoggerScope(nameof(DeviceRoleSwitchEngineTests), "missing-default.log");
        string GetDefault(NRole _) => current ?? throw new COMException("No default", unchecked((int)0x80070490));
        void Apply(string id, NRole _) => current = id;
        bool success = output
            ? await DeviceRoleSwitchEngine.TrySwitchOutputRolesAsync("target", [NRole.Console], Apply, GetDefault, logger.Logger, "missing", "test", cancellationToken: TestContext.Current.CancellationToken)
            : await DeviceRoleSwitchEngine.TrySwitchInputRolesAsync("target", "Target", [NRole.Console], Apply, GetDefault, logger.Logger, "missing", "test", false, false, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(success);
        Assert.Equal("target", current);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Rollback_PreservesExternalChoice_AndUntouchedRoles(bool output)
    {
        RuntimeTuningConfig.SwitchMaxRetries = 1;
        using var logger = new TestLoggerScope(nameof(DeviceRoleSwitchEngineTests), "external-choice.log");
        var defaults = new Dictionary<NRole, string> { [NRole.Console] = "original", [NRole.Multimedia] = "original", [NRole.Communications] = "target" };
        var writes = new List<(string, NRole)>();
        void Apply(string id, NRole role)
        {
            writes.Add((id, role));
            if (role == NRole.Multimedia)
            {
                defaults[NRole.Console] = "external-choice";
                throw new COMException("Disconnected");
            }
            defaults[role] = id;
        }
        Task Switch() => output
            ? DeviceRoleSwitchEngine.TrySwitchOutputRolesAsync("target", [NRole.Console, NRole.Multimedia, NRole.Communications], Apply, role => defaults[role], logger.Logger, "external", "test", cancellationToken: TestContext.Current.CancellationToken)
            : DeviceRoleSwitchEngine.TrySwitchInputRolesAsync("target", "Target", [NRole.Console, NRole.Multimedia, NRole.Communications], Apply, role => defaults[role], logger.Logger, "external", "test", false, false, cancellationToken: TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<COMException>(Switch);
        Assert.Equal("external-choice", defaults[NRole.Console]);
        Assert.Equal("original", defaults[NRole.Multimedia]);
        Assert.Equal("target", defaults[NRole.Communications]);
        Assert.Equal(2, writes.Count);
    }

    [Fact]
    public void ReadDefault_DoesNotSuppressOtherComFailures()
    {
        Assert.Throws<COMException>(() => DeviceRoleSwitchEngine.ReadDefaultDeviceId(_ => throw new COMException("Access denied", unchecked((int)0x80070005)), NRole.Console));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task Retry_AfterFailedReadChecksUnverifiedRoleBeforeWritingAgain(bool output, bool manual)
    {
        using var logger = TestLoggerScope.CreateInMemory("verify-read.log");
        NRole[] roles = [NRole.Console, NRole.Communications];
        var defaults = roles.ToDictionary(role => role, _ => "original");
        var writes = new List<(NRole Role, string Id)>();
        bool fault = true, conflict = false;
        void Apply(string id, NRole role)
        {
            writes.Add((role, id));
            defaults[role] = id;
        }
        void Batch(string id, IReadOnlyList<NRole> pending)
        {
            foreach (var role in pending) Apply(id, role);
        }
        string Read(NRole role)
        {
            if (fault && writes.Count != 0 && role == NRole.Communications)
            {
                fault = false;
                if (manual) defaults[role] = "manual";
                throw new COMException("Verification interrupted");
            }
            return defaults[role];
        }
        bool result = output
            ? await DeviceRoleSwitchEngine.TrySwitchOutputRolesAsync("target", roles, Apply, Read, logger.Logger, "read", "test",
                () => conflict = true, Batch, cancellationToken: TestContext.Current.CancellationToken)
            : await DeviceRoleSwitchEngine.TrySwitchInputRolesAsync("target", "Target", roles, Apply, Read, logger.Logger, "read", "test",
                false, false, () => conflict = true, Batch, cancellationToken: TestContext.Current.CancellationToken);

        Assert.Equal(!manual, result);
        Assert.Equal(manual, conflict);
        Assert.Single(writes, w => w.Role == NRole.Communications);
        Assert.Equal(manual ? "manual" : "target", defaults[NRole.Communications]);
        Assert.Equal(manual ? "original" : "target", defaults[NRole.Console]);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnreadableVerification_DoesNotRepeatOrReverseAWrite(bool missing)
    {
        using var logger = TestLoggerScope.CreateInMemory("unverified.log");
        RuntimeTuningConfig.SwitchMaxRetries = 2;
        var writes = new List<string>();
        bool suppressed = false;
        int reads = 0;
        string? Read(NRole role)
        {
            if (writes.Count == 0) return "original";
            if (++reads <= 2) return missing ? null : throw new COMException("Read failed");
            return "target";
        }
        Task<bool> Switch() => DeviceRoleSwitchEngine.TrySwitchOutputRolesAsync("target", [NRole.Console],
            (id, _) => writes.Add(id), Read, logger.Logger, "unverified", "test", () => suppressed = true,
            cancellationToken: TestContext.Current.CancellationToken);
        if (missing) Assert.False(await Switch());
        else await Assert.ThrowsAsync<COMException>(Switch);
        Assert.Equal(["target"], writes);
        Assert.True(suppressed);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task Retry_PreservesNewerChoiceOnVerifiedRoleAndRollsBackOtherRoles(bool output)
    {
        using var logger = TestLoggerScope.CreateInMemory("external-choice-during-retry.log");
        NRole[] roles = [NRole.Console, NRole.Multimedia, NRole.Communications];
        var defaults = roles.ToDictionary(role => role, _ => "original");
        var writes = new List<(NRole Role, string Device)>();
        bool consoleVerified = false;
        void Apply(string device, NRole role)
        {
            writes.Add((role, device));
            if (role != NRole.Multimedia) defaults[role] = device;
        }
        string Read(NRole role)
        {
            if (role == NRole.Console && defaults[role] == "target") consoleVerified = true;
            if (role == NRole.Multimedia && consoleVerified) defaults[NRole.Console] = "manual-choice";
            return defaults[role];
        }

        int conflicts = 0;
        void RecordConflict() => conflicts++;
        bool result = output
            ? await DeviceRoleSwitchEngine.TrySwitchOutputRolesAsync("target", roles, Apply, Read, logger.Logger, "conflict", "test", RecordConflict, cancellationToken: TestContext.Current.CancellationToken)
            : await DeviceRoleSwitchEngine.TrySwitchInputRolesAsync("target", "Target", roles, Apply, Read, logger.Logger, "conflict", "test", false, false, RecordConflict, cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(result);
        Assert.Equal(1, conflicts);
        Assert.Equal("manual-choice", defaults[NRole.Console]);
        Assert.Equal("original", defaults[NRole.Communications]);
        Assert.Equal([(NRole.Console, "target"), (NRole.Multimedia, "target"), (NRole.Communications, "target"),
            (NRole.Communications, "original")], writes);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    public async Task CancellationDuringRoleWritesOrVerification_RollsBackAndStopsTheAttempt(bool output, bool duringVerification)
    {
        using var logger = new TestLoggerScope(nameof(DeviceRoleSwitchEngineTests), "switch-cancel-transaction.log");
        using var cancellation = new CancellationTokenSource();
        NRole[] roles = [NRole.Console, NRole.Multimedia, NRole.Communications];
        var defaults = roles.ToDictionary(role => role, role => $"original-{role}");
        int writes = 0;
        void Apply(string id, NRole role)
        {
            defaults[role] = id;
            if (id != "target") return;
            writes++;
            if (!duringVerification) cancellation.Cancel();
        }
        string Read(NRole role)
        {
            if (duringVerification && writes > 0) cancellation.Cancel();
            return defaults[role];
        }
        Task Switch() => output
            ? DeviceRoleSwitchEngine.TrySwitchOutputRolesAsync("target", roles, Apply, Read, logger.Logger, "cancel", "test", cancellationToken: cancellation.Token)
            : DeviceRoleSwitchEngine.TrySwitchInputRolesAsync("target", "Target", roles, Apply, Read, logger.Logger, "cancel", "test", false, false, cancellationToken: cancellation.Token);

        await Assert.ThrowsAnyAsync<OperationCanceledException>(Switch);
        Assert.Equal(duringVerification ? 3 : 1, writes);
        Assert.All(roles, role => Assert.Equal($"original-{role}", defaults[role]));
    }

    [Fact]
    public async Task TrySwitchOutputRolesAsync_RetriesConfiguredAttempts_WhenVerificationNeverSucceeds()
    {
        int applyCalls = 0;
        using var loggerScope = new TestLoggerScope(nameof(DeviceRoleSwitchEngineTests), "switch-engine-output-retries.log");

        bool success = await DeviceRoleSwitchEngine.TrySwitchOutputRolesAsync(
            targetDeviceId: "target-id",
            outputRoles: [NRole.Multimedia],
            applyConfiguredRoles: (_, _) => applyCalls++,
            getDefaultPlaybackDevice: _ => null,
            logger: loggerScope.Logger,
            opId: "testop",
            contextMethod: nameof(TrySwitchOutputRolesAsync_RetriesConfiguredAttempts_WhenVerificationNeverSucceeds),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(success);
        Assert.Equal(AudioPilot.Constants.AppConstants.Timing.SwitchMaxRetries, applyCalls);
    }

    [Fact]
    public async Task TrySwitchInputRolesAsync_RetriesConfiguredAttempts_WhenVerificationNeverSucceeds()
    {
        int applyCalls = 0;
        using var loggerScope = new TestLoggerScope(nameof(DeviceRoleSwitchEngineTests), "switch-engine-input-retries.log");

        bool success = await DeviceRoleSwitchEngine.TrySwitchInputRolesAsync(
            targetDeviceId: "target-id",
            targetName: "Target",
            inputRoles: [NRole.Communications],
            applyConfiguredRoles: (_, _) => applyCalls++,
            getDefaultRecordingDevice: _ => null,
            logger: loggerScope.Logger,
            opId: "testop",
            contextMethod: nameof(TrySwitchInputRolesAsync_RetriesConfiguredAttempts_WhenVerificationNeverSucceeds),
            emitVerifyRetryWarning: false,
            traceComRetry: false,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(success);
        Assert.InRange(applyCalls, 1, AudioPilot.Constants.AppConstants.Timing.SwitchMaxRetries);
    }

    [Fact]
    public async Task TrySwitchOutputRolesAsync_ThrowsOnFinalAttempt_WhenComExceptionPersists()
    {
        int applyCalls = 0;
        using var loggerScope = new TestLoggerScope(nameof(DeviceRoleSwitchEngineTests), "switch-engine-output-com-exception.log");

        await Assert.ThrowsAsync<COMException>(() => DeviceRoleSwitchEngine.TrySwitchOutputRolesAsync(
            targetDeviceId: "target-id",
            outputRoles: [NRole.Multimedia],
            applyConfiguredRoles: (_, _) =>
            {
                applyCalls++;
                throw new COMException("simulated", unchecked((int)0x80004005));
            },
            getDefaultPlaybackDevice: _ => null,
            logger: loggerScope.Logger,
            opId: "testop",
            contextMethod: nameof(TrySwitchOutputRolesAsync_ThrowsOnFinalAttempt_WhenComExceptionPersists),
            cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(AudioPilot.Constants.AppConstants.Timing.SwitchMaxRetries, applyCalls);
    }

    [Fact]
    public async Task TrySwitchOutputRolesAsync_ThrowsOnFinalAttempt_WhenVerificationThrows()
    {
        int applyCalls = 0;
        int readCalls = 0;
        using var loggerScope = new TestLoggerScope(nameof(DeviceRoleSwitchEngineTests), "switch-engine-output-verify-exception.log");

        await Assert.ThrowsAsync<InvalidOperationException>(() => DeviceRoleSwitchEngine.TrySwitchOutputRolesAsync(
            targetDeviceId: "target-id",
            outputRoles: [NRole.Multimedia],
            applyConfiguredRoles: (deviceId, _) =>
            {
                if (deviceId == "target-id") applyCalls++;
            },
            getDefaultPlaybackDevice: _ => ++readCalls == 1
                ? "original-id"
                : throw new InvalidOperationException("verify failed"),
            logger: loggerScope.Logger,
            opId: "testop",
            contextMethod: nameof(TrySwitchOutputRolesAsync_ThrowsOnFinalAttempt_WhenVerificationThrows),
            cancellationToken: TestContext.Current.CancellationToken));

        Assert.InRange(applyCalls, 1, AudioPilot.Constants.AppConstants.Timing.SwitchMaxRetries);
    }

    [Fact]
    public async Task TrySwitchOutputRolesAsync_WhenCanceledDuringRetryDelay_StopsAfterCurrentAttempt()
    {
        RuntimeTuningConfig.SwitchRetryDelayMs = 500;

        int applyCalls = 0;
        using var loggerScope = new TestLoggerScope(nameof(DeviceRoleSwitchEngineTests), "switch-engine-output-cancel.log");
        using var cancellationTokenSource = new CancellationTokenSource();

        Exception? exception = await Record.ExceptionAsync(() => DeviceRoleSwitchEngine.TrySwitchOutputRolesAsync(
            targetDeviceId: "target-id",
            outputRoles: [NRole.Multimedia],
            applyConfiguredRoles: (_, _) =>
            {
                applyCalls++;
                cancellationTokenSource.Cancel();
            },
            getDefaultPlaybackDevice: _ => null,
            logger: loggerScope.Logger,
            opId: "testop",
            contextMethod: nameof(TrySwitchOutputRolesAsync_WhenCanceledDuringRetryDelay_StopsAfterCurrentAttempt),
            cancellationToken: cancellationTokenSource.Token));

        Assert.IsType<OperationCanceledException>(exception, exactMatch: false);
        Assert.Equal(1, applyCalls);
    }

    [Fact]
    public async Task TrySwitchOutputRolesAsync_DoesNotWaitForSharedCoreAudioWorker()
    {
        RuntimeTuningConfig.SwitchMaxRetries = 1;
        CancellationToken testCancellationToken = TestContext.Current.CancellationToken;

        using var loggerScope = new TestLoggerScope(nameof(DeviceRoleSwitchEngineTests), "switch-engine-output-worker-starvation.log");
        using var blockerStarted = new ManualResetEventSlim(false);
        using var releaseBlocker = new ManualResetEventSlim(false);

        Task blockerTask = Task.Run(() => ComThreadingHelper.RunOnCoreAudioThreadAsync(() =>
        {
            blockerStarted.Set();
            Assert.True(releaseBlocker.Wait(TimeSpan.FromSeconds(5), testCancellationToken));
        }, testCancellationToken), testCancellationToken);

        Assert.True(blockerStarted.Wait(TimeSpan.FromSeconds(5), testCancellationToken));

        int applyCalls = 0;
        bool success = await DeviceRoleSwitchEngine.TrySwitchOutputRolesAsync(
            targetDeviceId: "target-id",
            outputRoles: [NRole.Multimedia],
            applyConfiguredRoles: (_, _) => applyCalls++,
            getDefaultPlaybackDevice: _ => null,
            logger: loggerScope.Logger,
            opId: "testop",
            contextMethod: nameof(TrySwitchOutputRolesAsync_DoesNotWaitForSharedCoreAudioWorker),
            cancellationToken: testCancellationToken)
            .WaitAsync(TimeSpan.FromSeconds(1), testCancellationToken);

        Assert.False(success);
        Assert.Equal(1, applyCalls);

        releaseBlocker.Set();
        await blockerTask.WaitAsync(TimeSpan.FromSeconds(5), testCancellationToken);
    }

    [Fact]
    public async Task TrySwitchInputRolesAsync_ThrowsOnFinalAttempt_WhenComExceptionPersists()
    {
        int applyCalls = 0;
        using var loggerScope = new TestLoggerScope(nameof(DeviceRoleSwitchEngineTests), "switch-engine-input-com-exception.log");

        await Assert.ThrowsAsync<COMException>(() => DeviceRoleSwitchEngine.TrySwitchInputRolesAsync(
            targetDeviceId: "target-id",
            targetName: "Target",
            inputRoles: [NRole.Multimedia],
            applyConfiguredRoles: (_, _) =>
            {
                applyCalls++;
                throw new COMException("simulated", unchecked((int)0x80004005));
            },
            getDefaultRecordingDevice: _ => null,
            logger: loggerScope.Logger,
            opId: "testop",
            contextMethod: nameof(TrySwitchInputRolesAsync_ThrowsOnFinalAttempt_WhenComExceptionPersists),
            emitVerifyRetryWarning: false,
            traceComRetry: true,
            cancellationToken: TestContext.Current.CancellationToken));

        Assert.Equal(AudioPilot.Constants.AppConstants.Timing.SwitchMaxRetries, applyCalls);
    }

    [Fact]
    public async Task TrySwitchInputRolesAsync_ThrowsOnFinalAttempt_WhenVerificationThrows()
    {
        int applyCalls = 0;
        int readCalls = 0;
        using var loggerScope = new TestLoggerScope(nameof(DeviceRoleSwitchEngineTests), "switch-engine-input-verify-exception.log");

        await Assert.ThrowsAsync<InvalidOperationException>(() => DeviceRoleSwitchEngine.TrySwitchInputRolesAsync(
            targetDeviceId: "target-id",
            targetName: "Target",
            inputRoles: [NRole.Multimedia],
            applyConfiguredRoles: (deviceId, _) =>
            {
                if (deviceId == "target-id") applyCalls++;
            },
            getDefaultRecordingDevice: _ => ++readCalls == 1
                ? "original-id"
                : throw new InvalidOperationException("verify failed"),
            logger: loggerScope.Logger,
            opId: "testop",
            contextMethod: nameof(TrySwitchInputRolesAsync_ThrowsOnFinalAttempt_WhenVerificationThrows),
            emitVerifyRetryWarning: true,
            traceComRetry: false,
            cancellationToken: TestContext.Current.CancellationToken));

        Assert.InRange(applyCalls, 1, AudioPilot.Constants.AppConstants.Timing.SwitchMaxRetries);
    }

    [Fact]
    public async Task TrySwitchInputRolesAsync_WhenCanceledDuringRetryDelay_StopsAfterCurrentAttempt()
    {
        RuntimeTuningConfig.SwitchRetryDelayMs = 500;

        int applyCalls = 0;
        using var loggerScope = new TestLoggerScope(nameof(DeviceRoleSwitchEngineTests), "switch-engine-input-cancel.log");
        using var cancellationTokenSource = new CancellationTokenSource();

        Exception? exception = await Record.ExceptionAsync(() => DeviceRoleSwitchEngine.TrySwitchInputRolesAsync(
            targetDeviceId: "target-id",
            targetName: "Target",
            inputRoles: [NRole.Communications],
            applyConfiguredRoles: (_, _) =>
            {
                applyCalls++;
                cancellationTokenSource.Cancel();
            },
            getDefaultRecordingDevice: _ => null,
            logger: loggerScope.Logger,
            opId: "testop",
            contextMethod: nameof(TrySwitchInputRolesAsync_WhenCanceledDuringRetryDelay_StopsAfterCurrentAttempt),
            emitVerifyRetryWarning: false,
            traceComRetry: false,
            cancellationToken: cancellationTokenSource.Token));

        Assert.IsType<OperationCanceledException>(exception, exactMatch: false);
        Assert.Equal(1, applyCalls);
    }

    [Fact]
    public async Task TrySwitchOutputRolesAsync_VerifiesEveryRole()
    {
        RuntimeTuningConfig.SwitchMaxRetries = 1;
        var assignments = new Dictionary<NRole, string>
        {
            [NRole.Console] = "old-console",
            [NRole.Multimedia] = "old-multimedia",
            [NRole.Communications] = "old-communications",
        };
        using var loggerScope = new TestLoggerScope(nameof(DeviceRoleSwitchEngineTests), "switch-engine-all-roles.log");

        bool success = await DeviceRoleSwitchEngine.TrySwitchOutputRolesAsync(
            "target-id",
            [NRole.Console, NRole.Multimedia, NRole.Communications],
            (deviceId, role) => assignments[role] = deviceId,
            role => assignments[role],
            loggerScope.Logger,
            "testop",
            nameof(TrySwitchOutputRolesAsync_VerifiesEveryRole),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(success);
        Assert.All(assignments.Values, deviceId => Assert.Equal("target-id", deviceId));
    }

    [Fact]
    public async Task TrySwitchInputRolesAsync_AppliesEveryRole_WhenOneRoleAlreadyTargetsDevice()
    {
        RuntimeTuningConfig.SwitchMaxRetries = 1;
        var assignments = new Dictionary<NRole, string>
        {
            [NRole.Console] = "target-id",
            [NRole.Multimedia] = "old-multimedia",
            [NRole.Communications] = "old-communications",
        };
        var appliedRoles = new List<NRole>();
        using var loggerScope = new TestLoggerScope(nameof(DeviceRoleSwitchEngineTests), "switch-engine-input-diverged-roles.log");

        bool success = await DeviceRoleSwitchEngine.TrySwitchInputRolesAsync(
            "target-id",
            "Target",
            [NRole.Console, NRole.Multimedia, NRole.Communications],
            (deviceId, role) =>
            {
                appliedRoles.Add(role);
                assignments[role] = deviceId;
            },
            role => assignments[role],
            loggerScope.Logger,
            "testop",
            nameof(TrySwitchInputRolesAsync_AppliesEveryRole_WhenOneRoleAlreadyTargetsDevice),
            emitVerifyRetryWarning: false,
            traceComRetry: false,
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(success);
        Assert.Equal([NRole.Console, NRole.Multimedia, NRole.Communications], appliedRoles);
        Assert.All(assignments.Values, deviceId => Assert.Equal("target-id", deviceId));
    }

    [Fact]
    public async Task TrySwitchOutputRolesAsync_RollsBackEveryRole_WhenOneRoleCannotBeApplied()
    {
        RuntimeTuningConfig.SwitchMaxRetries = 1;
        var assignments = new Dictionary<NRole, string>
        {
            [NRole.Console] = "old-console",
            [NRole.Multimedia] = "old-multimedia",
        };
        using var loggerScope = new TestLoggerScope(nameof(DeviceRoleSwitchEngineTests), "switch-engine-role-rollback.log");

        bool success = await DeviceRoleSwitchEngine.TrySwitchOutputRolesAsync(
            "target-id",
            [NRole.Console, NRole.Multimedia],
            (deviceId, role) =>
            {
                if (role != NRole.Multimedia || deviceId != "target-id") assignments[role] = deviceId;
            },
            role => assignments[role],
            loggerScope.Logger,
            "testop",
            nameof(TrySwitchOutputRolesAsync_RollsBackEveryRole_WhenOneRoleCannotBeApplied),
            cancellationToken: TestContext.Current.CancellationToken);

        Assert.False(success);
        Assert.Equal("old-console", assignments[NRole.Console]);
        Assert.Equal("old-multimedia", assignments[NRole.Multimedia]);
    }

    [Fact]
    public async Task TrySwitchOutputRolesAsync_WithBatchAndReaderScope_UsesSingleScopeAndSingleBatchPerAttempt()
    {
        RuntimeTuningConfig.SwitchMaxRetries = 1;
        var assignments = new Dictionary<NRole, string>
        {
            [NRole.Console] = "old-console",
            [NRole.Multimedia] = "old-multimedia",
            [NRole.Communications] = "old-communications",
        };
        int batchCalls = 0;
        int singleRoleCalls = 0;
        int scopeCreations = 0;
        int scopeDisposals = 0;
        using var loggerScope = new TestLoggerScope(nameof(DeviceRoleSwitchEngineTests), "switch-engine-batch-scope.log");

        bool success = await DeviceRoleSwitchEngine.TrySwitchOutputRolesAsync(
            "target-id",
            [NRole.Console, NRole.Multimedia, NRole.Communications],
            (_, _) => singleRoleCalls++,
            _ => throw new InvalidOperationException("Scoped reader should be used instead of fallback reader."),
            loggerScope.Logger,
            "batch-op",
            nameof(TrySwitchOutputRolesAsync_WithBatchAndReaderScope_UsesSingleScopeAndSingleBatchPerAttempt),
            cancellationToken: TestContext.Current.CancellationToken,
            applyRolesBatch: (deviceId, roles) =>
            {
                batchCalls++;
                foreach (NRole role in roles) assignments[role] = deviceId;
            },
            createDefaultReaderScope: () =>
            {
                scopeCreations++;
                return (new DelegateDisposable(() => scopeDisposals++), role => assignments[role]);
            });

        Assert.True(success);
        Assert.Equal(1, batchCalls);
        Assert.Equal(0, singleRoleCalls);
        Assert.Equal(1, scopeCreations);
        Assert.Equal(1, scopeDisposals);
        Assert.All(assignments.Values, deviceId => Assert.Equal("target-id", deviceId));
    }

    private sealed class DelegateDisposable(Action onDispose) : IDisposable
    {
        public void Dispose() => onDispose();
    }
}

