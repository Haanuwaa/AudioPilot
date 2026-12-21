using System.Reflection;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace AudioPilot.Tests.Services.Internal;

public sealed class SessionMonitorCoordinatorTests
{
    [Fact]
    public async Task VolumeBridge_OnlyDeliversLatestPendingSnapshotAndDiscardsStoppedEvents()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var next = new TaskCompletionSource<float>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        CancellationToken token = TestContext.Current.CancellationToken;
        int calls = 0;
        var bridge = new CoreAudioSessionMonitorEndpoint.VolumeNotificationBridge(data =>
        {
            if (Interlocked.Increment(ref calls) == 1)
            {
                started.TrySetResult();
                release.Wait(TimeSpan.FromSeconds(5), token);
            }
            else next.TrySetResult(data.MasterVolume);
        });
        static AudioVolumeNotificationData Snapshot(float value) => new(Guid.Empty, false, value, [], Guid.Empty);
        bridge.Post(Snapshot(0.2f));
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            bridge.Post(Snapshot(0.4f));
            bridge.Post(Snapshot(0.7f));
        }
        finally { release.Set(); }
        Assert.Equal(0.7f, await next.Task.WaitAsync(TimeSpan.FromSeconds(5), token));
        bridge.Stop();
        bridge.Post(Snapshot(0.9f));
        Assert.Equal(2, calls);
    }

    [Fact]
    public async Task RegistrationCallback_CanDetachWithoutReleasingTheNativeSessionBeforeRegistrationReturns()
    {
        using var logger = new TestLoggerScope(nameof(SessionMonitorCoordinatorTests), "native-register-reentrant-stop.log");
        var scheduled = new List<Func<CancellationToken, Task>>();
        SessionMonitorCoordinator coordinator = null!;
        Task? drain = null;
        bool drainPendingInCallback = false;
        Task? repeatedDrain = null;
        bool repeatedDrainPending = false;
        var session = new StubAudioSessionControl2("callback-stop", onRegister: () =>
        {
            drain = coordinator.StopAndDrainAsync();
            drainPendingInCallback = !drain.IsCompleted;
            repeatedDrain = coordinator.StopAndDrainAsync();
            repeatedDrainPending = !repeatedDrain.IsCompleted;
        });
        var endpoint = new FakeSessionMonitorEndpoint("endpoint", "Device", [session]);
        coordinator = CreateCoordinator(logger, () => [endpoint], runBackgroundWork: (work, _) => scheduled.Add(work));
        try
        {
            coordinator.Update();
            await scheduled[0](TestContext.Current.CancellationToken);
            Assert.NotNull(drain);
            await drain.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.NotNull(repeatedDrain);
            await repeatedDrain.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.True(drainPendingInCallback);
            Assert.True(repeatedDrainPending);
            Assert.Equal(1, session.RegisterCallCount); Assert.Equal(1, session.UnregisterCallCount);
            Assert.Equal(1, endpoint.DisposeCount);
            Assert.Equal(0, coordinator.GetEndpointMonitorCountForTests());
        }
        finally { await coordinator.StopAndDrainAsync(); }
    }

    [Fact]
    public async Task StopAndDrainAsync_WaitsForCreationQueuedDuringUnsubscribe()
    {
        using var logger = TestLoggerScope.CreateInMemory("session-monitor-drain-creation.log");
        var late = new StubAudioSessionControl2("late");
        var endpoint = new FakeSessionMonitorEndpoint("output", "Output");
        endpoint.OnUnsubscribeSessionCreated = () => endpoint.TriggerSessionCreated(late);
        int created = 0;
        var coordinator = CreateCoordinator(logger, () => [endpoint], onSessionCreated: (_, _, _) => created++);
        var token = TestContext.Current.CancellationToken;
        try
        {
            await coordinator.UpdateImmediatelyAsync(token);
            Task? drain = null;
            bool pending = false;
            // Unsubscribe runs inline here. Its creation callback cannot dispose the
            // stale session until this worker returns to the queue.
            await ComThreadingHelper.RunOnCoreAudioThreadAsync(() =>
            {
                drain = coordinator.StopAndDrainAsync();
                pending = !drain.IsCompleted && late.DisposeCount == 0;
            }, token);
            Assert.NotNull(drain);
            await drain.WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.True(pending);
            Assert.Equal(1, late.DisposeCount);
            Assert.Equal(0, late.RegisterCallCount);
            Assert.Equal(0, created);
        }
        finally { await coordinator.StopAndDrainAsync(); }
    }

    [Fact]
    public async Task StopAndDrainAsync_IgnoresReplacementSessionsOnTheSameEndpoint()
    {
        using var logger = TestLoggerScope.CreateInMemory("session-monitor-drain-restart.log");
        var first = new FakeSessionMonitorEndpoint("output", "Output");
        var current = first;
        var replacement = new StubAudioSessionControl2("replacement");
        var coordinator = CreateCoordinator(logger, () => [current]);
        var token = TestContext.Current.CancellationToken;
        Task<bool>? restarted = null;
        first.OnUnsubscribeSessionCreated = () =>
        {
            current = new FakeSessionMonitorEndpoint("output", "Output", [replacement]);
            restarted = coordinator.UpdateImmediatelyAsync(token);
        };
        try
        {
            await coordinator.UpdateImmediatelyAsync(token);
            await coordinator.StopAndDrainAsync().WaitAsync(TimeSpan.FromSeconds(5), token);
            Assert.NotNull(restarted);
            Assert.True(await restarted.WaitAsync(TimeSpan.FromSeconds(5), token));
            Assert.Equal(1, coordinator.GetMonitoredSessionCountForTests());
            Assert.Equal(0, replacement.DisposeCount);
        }
        finally { await coordinator.StopAndDrainAsync(); }
        Assert.Equal(1, replacement.DisposeCount);
    }

    [Fact]
    public async Task ImmediateDiscoveryAttachesBeforeReturningAndCoalescesConcurrentRefresh()
    {
        using var logger = new TestLoggerScope(nameof(SessionMonitorCoordinatorTests), "immediate-restoration-discovery.log");
        var scheduled = new List<Func<CancellationToken, Task>>();
        var endpoint = new FakeSessionMonitorEndpoint("output", "Output");
        SessionMonitorCoordinator? coordinator = null;
        int enumerations = 0;
        coordinator = CreateCoordinator(logger, () =>
        {
            enumerations++;
            coordinator!.Update();
            return [endpoint];
        }, runBackgroundWork: (work, _) => scheduled.Add(work));
        try
        {
            await coordinator.UpdateImmediatelyAsync(TestContext.Current.CancellationToken);

            Assert.Equal(1, enumerations);
            Assert.Equal(1, endpoint.SessionCreatedSubscriberCount);
            Assert.Equal(1, coordinator.GetEndpointMonitorCountForTests());
            Assert.Single(scheduled);
        }
        finally { await coordinator.StopAndDrainAsync(); }
        Assert.Equal(1, endpoint.DisposeCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task InterruptedAttachment_ReleasesSessionsAndSubscriptions(bool failEnumeration)
    {
        using var logger = new TestLoggerScope(nameof(SessionMonitorCoordinatorTests), "session-monitor-attach-cleanup.log");
        var scheduled = new List<Func<CancellationToken, Task>>();
        var session = new StubAudioSessionControl2("created-before-interruption");
        var endpoint = new FakeSessionMonitorEndpoint("endpoint", "Device");
        var coordinator = CreateCoordinator(logger, () => [endpoint], runBackgroundWork: (work, _) => scheduled.Add(work));
        endpoint.OnGetExistingSessions = () =>
        {
            endpoint.TriggerSessionCreated(session);
            if (failEnumeration) { throw new InvalidOperationException("Endpoint disappeared during enumeration."); }
            coordinator.Stop();
        };
        try
        {
            coordinator.Update();
            await scheduled[0](CancellationToken.None);
            await coordinator.StopAndDrainAsync();

            Assert.Equal(0, coordinator.GetEndpointMonitorCountForTests());
            Assert.Equal(0, session.RegisterCallCount);
            Assert.Equal(0, session.UnregisterCallCount);
            Assert.Equal(1, session.DisposeCount);
            Assert.Equal(1, endpoint.DisposeCount);
            Assert.Equal(0, endpoint.SessionCreatedSubscriberCount);
            Assert.Equal(0, endpoint.EndpointVolumeSubscriberCount);
        }
        finally
        {
            await coordinator.StopAndDrainAsync();
        }
    }

    [Theory]
    [InlineData(AudioMixerMode.Output)]
    [InlineData(AudioMixerMode.Input)]
    public async Task SessionCreatedDuringAttachment_RemainsMonitored(AudioMixerMode mode)
    {
        using var logger = new TestLoggerScope(nameof(SessionMonitorCoordinatorTests), "session-monitor-attach-race.log");
        var scheduled = new List<Func<CancellationToken, Task>>();
        var signals = new List<AudioSessionLifecycleSignal>();
        var session = new StubAudioSessionControl2("created-during-attach");
        var endpoint = new FakeSessionMonitorEndpoint("endpoint", "Device");
        endpoint.OnGetExistingSessions = () => endpoint.TriggerSessionCreated(session);
        var coordinator = CreateCoordinator(logger, () => [endpoint], mixerMode: mode,
            onSessionLifecycleChanged: signals.Add, runBackgroundWork: (work, _) => scheduled.Add(work));
        try
        {
            coordinator.Update();
            await scheduled[0](CancellationToken.None);
            await DrainCreationQueueAsync();

            Assert.Equal(1, session.RegisterCallCount);
            session.RaiseVolumeChanged(0.25f, isMuted: true);
            AudioSessionLifecycleSignal signal = Assert.Single(signals);
            Assert.Equal(mode, signal.MixerMode);
            Assert.Equal(25f, signal.VolumePercent);
            Assert.True(signal.IsMuted);
        }
        finally
        {
            await coordinator.StopAndDrainAsync();
        }
        Assert.Equal(1, session.UnregisterCallCount);
    }

    [Fact]
    public async Task CreationDuringEnumeration_DefersNativeCallsAndRestoresExactlyOnce()
    {
        using var logger = TestLoggerScope.CreateInMemory("session-monitor-enumeration-overlap.log");
        var enumerated = new StubAudioSessionControl2("same");
        var callback = new StubAudioSessionControl2("same");
        var duplicate = new StubAudioSessionControl2("same");
        var endpoint = new FakeSessionMonitorEndpoint("endpoint", "Device", [enumerated]);
        var created = new List<ISessionMonitorSession>();
        var coordinator = CreateCoordinator(logger, () => [endpoint], onSessionCreated: (_, _, session) => created.Add(session));
        bool deferred = false;
        endpoint.OnGetExistingSessions = () =>
        {
            endpoint.TriggerSessionCreated(callback);
            endpoint.TriggerSessionCreated(duplicate);
            deferred = callback.RegisterCallCount == 0 && callback.DisposeCount == 0 && duplicate.DisposeCount == 0;
        };
        try
        {
            await coordinator.UpdateImmediatelyAsync(TestContext.Current.CancellationToken);
            await DrainCreationQueueAsync();
            Assert.True(deferred);
            Assert.Same(enumerated, Assert.Single(created));
            Assert.Equal(1, enumerated.RegisterCallCount);
            Assert.Equal(0, callback.RegisterCallCount);
            Assert.Equal(1, callback.DisposeCount);
            Assert.Equal(1, duplicate.DisposeCount);
            Assert.Equal(1, coordinator.GetMonitoredSessionCountForTests());
        }
        finally { await coordinator.StopAndDrainAsync(); }
        Assert.Equal(1, enumerated.UnregisterCallCount);
        Assert.Equal(1, enumerated.DisposeCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SessionExpiredBeforeFirstNotification_DropsRegistrationWithoutPublishing(bool created)
    {
        using var logger = TestLoggerScope.CreateInMemory("session-monitor-expired.log");
        var session = new StubAudioSessionControl2("expired") { State = AudioSessionState.AudioSessionStateExpired };
        var endpoint = new FakeSessionMonitorEndpoint("endpoint", "Device", created ? [] : [session]);
        int published = 0;
        var coordinator = CreateCoordinator(logger, () => [endpoint], onSessionCreated: (_, _, _) => published++);
        try
        {
            await coordinator.UpdateImmediatelyAsync(TestContext.Current.CancellationToken);
            if (created) endpoint.TriggerSessionCreated(session);
            await DrainCreationQueueAsync();
            Assert.Equal(0, published);
            Assert.Equal(0, coordinator.GetMonitoredSessionCountForTests());
            Assert.Equal(1, session.RegisterCallCount);
            Assert.Equal(1, session.UnregisterCallCount);
            Assert.Equal(1, session.DisposeCount);
        }
        finally { await coordinator.StopAndDrainAsync(); }
    }

    [Fact]
    public async Task LateCallbacksDoNotAffectReplacementOnSameEndpoint()
    {
        using var logger = TestLoggerScope.CreateInMemory("session-monitor-late-callback.log");
        var original = new StubAudioSessionControl2("same");
        var replacement = new StubAudioSessionControl2("same");
        var endpoint = new FakeSessionMonitorEndpoint("endpoint", "Device", [original]);
        var signals = new List<AudioSessionLifecycleSignal>();
        var coordinator = CreateCoordinator(logger, () => [endpoint], onSessionLifecycleChanged: signals.Add);
        try
        {
            await coordinator.UpdateImmediatelyAsync(TestContext.Current.CancellationToken);
            var stale = Assert.IsType<IAudioSessionEventsHandler>(original.RegisteredEvents, exactMatch: false);
            original.RaiseStateChanged(AudioSessionState.AudioSessionStateExpired);
            endpoint.TriggerSessionCreated(replacement);
            await DrainCreationQueueAsync();
            signals.Clear();
            stale.OnVolumeChanged(.5f, false);
            stale.OnStateChanged(AudioSessionState.AudioSessionStateExpired);
            stale.OnSessionDisconnected(AudioSessionDisconnectReason.DisconnectReasonServerShutdown);
            Assert.Empty(signals);
            Assert.Equal(1, coordinator.GetMonitoredSessionCountForTests());
            replacement.RaiseVolumeChanged(.3f, false);
            Assert.Equal(AudioSessionLifecycleSignalKind.VolumeChanged, Assert.Single(signals).Kind);
        }
        finally { await coordinator.StopAndDrainAsync(); }
    }

    [Fact]
    public async Task ExpirationReenteredOnAudioWorker_DoesNotUnregisterDuringCallback()
    {
        using var logger = TestLoggerScope.CreateInMemory("session-monitor-reentrant-expiration.log");
        var session = new StubAudioSessionControl2("existing");
        var endpoint = new FakeSessionMonitorEndpoint("endpoint", "Device", [session]);
        var coordinator = CreateCoordinator(logger, () => [endpoint]);
        try
        {
            await coordinator.UpdateImmediatelyAsync(TestContext.Current.CancellationToken);
            await ComThreadingHelper.RunOnCoreAudioThreadAsync(() =>
            {
                session.RaiseStateChanged(AudioSessionState.AudioSessionStateExpired);
                Assert.Equal(0, session.UnregisterCallCount);
                Assert.Equal(0, session.DisposeCount);
            }, TestContext.Current.CancellationToken);
            await DrainCreationQueueAsync();
            Assert.Equal(0, coordinator.GetMonitoredSessionCountForTests());
            Assert.Equal(1, session.UnregisterCallCount);
            Assert.Equal(1, session.DisposeCount);
        }
        finally { await coordinator.StopAndDrainAsync(); }
    }

    [Fact]
    public async Task Update_ReenteredFromCancellation_PreservesNewestRefreshWithoutDisposedTokenFailure()
    {
        using var loggerScope = new TestLoggerScope(nameof(SessionMonitorCoordinatorTests), "session-monitor-reentrant.log");
        var scheduled = new List<Func<CancellationToken, Task>>();
        int endpointEnumerations = 0;
        var coordinator = CreateCoordinator(loggerScope, () =>
        {
            endpointEnumerations++;
            return [];
        }, runBackgroundWork: (work, _) => scheduled.Add(work));
        try
        {
            coordinator.Update();
            FieldInfo? field = typeof(SessionMonitorCoordinator).GetField("_sessionMonitorDebounce", BindingFlags.Instance | BindingFlags.NonPublic);
            Assert.NotNull(field);
            var firstDebounce = Assert.IsType<CancellationTokenSource>(field.GetValue(coordinator));
            using CancellationTokenRegistration registration = firstDebounce.Token.Register(coordinator.Update);

            coordinator.Update();

            Assert.Equal(3, scheduled.Count);
            await scheduled[0](CancellationToken.None);
            await scheduled[2](CancellationToken.None);
            Assert.Equal(0, endpointEnumerations);
            await scheduled[1](CancellationToken.None);
            Assert.Equal(1, endpointEnumerations);
        }
        finally
        {
            await coordinator.StopAndDrainAsync();
        }
    }

    [Fact]
    public void Update_DoesNotScheduleWork_WhenServiceIsDisposed()
    {
        using var loggerScope = new TestLoggerScope(nameof(SessionMonitorCoordinatorTests), "session-monitor-disposed.log");
        var scheduled = new List<Func<CancellationToken, Task>>();

        var coordinator = CreateCoordinator(
            loggerScope,
            getActiveEndpoints: static () => [],
            runBackgroundWork: (work, _) => scheduled.Add(work),
            isDisposed: static () => true);

        coordinator.Update();

        Assert.Empty(scheduled);
        coordinator.Stop();

        string logText = loggerScope.DisposeAndReadLogText();
        Assert.Contains("session-monitor-update-skip | mode=Output reason=disposed", logText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Update_DropsStaleScheduledWork_WhenNewerUpdateArrives()
    {
        using var loggerScope = new TestLoggerScope(nameof(SessionMonitorCoordinatorTests), "session-monitor-stale.log");
        var scheduled = new List<Func<CancellationToken, Task>>();
        int endpointEnumerations = 0;

        var coordinator = CreateCoordinator(
            loggerScope,
            getActiveEndpoints: () =>
            {
                endpointEnumerations++;
                return [];
            },
            runBackgroundWork: (work, _) => scheduled.Add(work));

        coordinator.Update();
        coordinator.Update();

        Assert.Equal(2, scheduled.Count);

        await scheduled[0](CancellationToken.None);
        Assert.Equal(0, endpointEnumerations);

        await scheduled[1](CancellationToken.None);
        Assert.Equal(1, endpointEnumerations);

        coordinator.Stop();
    }

    [Fact]
    public async Task ExistingSystemSoundsSession_PublishesLifecycleSignalsAsSharedRowAffecting()
    {
        using var loggerScope = new TestLoggerScope(nameof(SessionMonitorCoordinatorTests), "session-monitor-system-sounds.log");
        var scheduled = new List<Func<CancellationToken, Task>>();
        var signals = new List<AudioSessionLifecycleSignal>();
        var session = new StubAudioSessionControl2("session-0", processId: 0);
        var endpoint = new FakeSessionMonitorEndpoint("render-primary", "Speakers", [session]);

        var coordinator = CreateCoordinator(
            loggerScope,
            mixerMode: AudioMixerMode.Output,
            getActiveEndpoints: () => [endpoint],
            onSessionLifecycleChanged: signal => signals.Add(signal),
            runBackgroundWork: (work, _) => scheduled.Add(work));

        coordinator.Update();
        await scheduled[0](CancellationToken.None);

        session.RaiseVolumeChanged(0.25f, isMuted: true);

        AudioSessionLifecycleSignal signal = Assert.Single(signals);
        Assert.Equal(AudioSessionLifecycleSignalKind.VolumeChanged, signal.Kind);
        Assert.True(signal.AffectsSharedRows);
        Assert.Equal(25f, signal.VolumePercent);
        Assert.True(signal.IsMuted);

        coordinator.Stop();
    }

    [Fact]
    public async Task Update_SkipsEndpointEnumeration_WhenShutdownTokenIsCancelled()
    {
        using var loggerScope = new TestLoggerScope(nameof(SessionMonitorCoordinatorTests), "session-monitor-cancelled.log");
        var scheduled = new List<Func<CancellationToken, Task>>();
        int endpointEnumerations = 0;

        var coordinator = CreateCoordinator(
            loggerScope,
            getActiveEndpoints: () =>
            {
                endpointEnumerations++;
                return [];
            },
            runBackgroundWork: (work, _) => scheduled.Add(work));

        coordinator.Update();
        Func<CancellationToken, Task> scheduledUpdate = Assert.Single(scheduled);

        using var shutdownCts = new CancellationTokenSource();
        shutdownCts.Cancel();

        await scheduledUpdate(shutdownCts.Token);

        Assert.Equal(0, endpointEnumerations);
        coordinator.Stop();
    }

    [Fact]
    public async Task Update_AttachesAllActiveEndpoints_ForOutputAndInput()
    {
        using var loggerScope = new TestLoggerScope(nameof(SessionMonitorCoordinatorTests), "session-monitor-multi-endpoint.log");
        var outputScheduled = new List<Func<CancellationToken, Task>>();
        var inputScheduled = new List<Func<CancellationToken, Task>>();
        var outputEndpointVolumes = new List<(AudioMixerMode MixerMode, string EndpointId, float VolumePercent)>();
        var inputEndpointVolumes = new List<(AudioMixerMode MixerMode, string EndpointId, float VolumePercent)>();

        var outputPrimary = new FakeSessionMonitorEndpoint("render-primary", "Speakers");
        var outputSecondary = new FakeSessionMonitorEndpoint("render-secondary", "Headset");
        var inputPrimary = new FakeSessionMonitorEndpoint("capture-primary", "Mic");
        var inputSecondary = new FakeSessionMonitorEndpoint("capture-secondary", "USB Mic");

        var outputCoordinator = CreateCoordinator(
            loggerScope,
            mixerMode: AudioMixerMode.Output,
            getActiveEndpoints: () => [outputPrimary, outputSecondary],
            onEndpointVolumeChanged: (mixerMode, endpointId, volumePercent, _) => outputEndpointVolumes.Add((mixerMode, endpointId, volumePercent)),
            runBackgroundWork: (work, _) => outputScheduled.Add(work));

        var inputCoordinator = CreateCoordinator(
            loggerScope,
            mixerMode: AudioMixerMode.Input,
            getActiveEndpoints: () => [inputPrimary, inputSecondary],
            onEndpointVolumeChanged: (mixerMode, endpointId, volumePercent, _) => inputEndpointVolumes.Add((mixerMode, endpointId, volumePercent)),
            runBackgroundWork: (work, _) => inputScheduled.Add(work));

        outputCoordinator.Update();
        inputCoordinator.Update();

        await outputScheduled[0](CancellationToken.None);
        await inputScheduled[0](CancellationToken.None);

        Assert.Equal(1, outputPrimary.SessionCreatedSubscriberCount);
        Assert.Equal(1, outputSecondary.SessionCreatedSubscriberCount);
        Assert.Equal(1, inputPrimary.SessionCreatedSubscriberCount);
        Assert.Equal(1, inputSecondary.SessionCreatedSubscriberCount);

        outputSecondary.TriggerEndpointVolume(0.35f);
        inputSecondary.TriggerEndpointVolume(0.62f);

        var (outputMixerMode, outputEndpointId, outputVolumePercent) = Assert.Single(outputEndpointVolumes);
        Assert.Equal(AudioMixerMode.Output, outputMixerMode);
        Assert.Equal("render-secondary", outputEndpointId);
        Assert.Equal(35f, outputVolumePercent);

        var (inputMixerMode, inputEndpointId, inputVolumePercent) = Assert.Single(inputEndpointVolumes);
        Assert.Equal(AudioMixerMode.Input, inputMixerMode);
        Assert.Equal("capture-secondary", inputEndpointId);
        Assert.Equal(62f, inputVolumePercent);

        outputCoordinator.Stop();
        inputCoordinator.Stop();
    }

    [Fact]
    public async Task SessionCreated_FromSecondaryEndpoint_IsPublishedAndMonitored()
    {
        using var loggerScope = new TestLoggerScope(nameof(SessionMonitorCoordinatorTests), "session-monitor-session-created.log");
        var scheduled = new List<Func<CancellationToken, Task>>();
        var createdCalls = new List<(AudioMixerMode MixerMode, object? Sender, ISessionMonitorSession Session)>();
        var signals = new List<AudioSessionLifecycleSignal>();
        var secondaryEndpoint = new FakeSessionMonitorEndpoint("render-secondary", "Headset");

        var coordinator = CreateCoordinator(
            loggerScope,
            getActiveEndpoints: () => [secondaryEndpoint],
            onSessionCreated: (mixerMode, sender, session) => createdCalls.Add((mixerMode, sender, session)),
            onSessionLifecycleChanged: signal => signals.Add(signal),
            runBackgroundWork: (work, _) => scheduled.Add(work));

        coordinator.Update();
        await scheduled[0](CancellationToken.None);

        var createdSession = new StubAudioSessionControl2("session-created-secondary");
        secondaryEndpoint.TriggerSessionCreated(createdSession, sender: secondaryEndpoint);
        await DrainCreationQueueAsync();
        createdSession.RaiseStateChanged(AudioSessionState.AudioSessionStateActive);

        var (createdMixerMode, createdSender, createdControl) = Assert.Single(createdCalls);
        Assert.Equal(AudioMixerMode.Output, createdMixerMode);
        Assert.Equal(secondaryEndpoint.EndpointId, createdSender);
        Assert.Same(createdSession, createdControl);

        AudioSessionLifecycleSignal signal = Assert.Single(signals);
        Assert.Equal(AudioSessionLifecycleSignalKind.StateChanged, signal.Kind);
        Assert.Equal("session-created-secondary", signal.SessionInstanceId);
        Assert.Equal("render-secondary", signal.EndpointId);

        coordinator.Stop();
    }

    [Fact]
    public async Task ExistingSessions_FromSecondaryEndpoint_PublishLifecycleSignalsWithEndpointIdentity()
    {
        using var loggerScope = new TestLoggerScope(nameof(SessionMonitorCoordinatorTests), "session-monitor-lifecycle-secondary.log");
        var scheduled = new List<Func<CancellationToken, Task>>();
        var signals = new List<AudioSessionLifecycleSignal>();
        var session = new StubAudioSessionControl2("secondary-session");
        var endpoint = new FakeSessionMonitorEndpoint("capture-secondary", "USB Mic", [session]);

        var coordinator = CreateCoordinator(
            loggerScope,
            mixerMode: AudioMixerMode.Input,
            getActiveEndpoints: () => [endpoint],
            onSessionLifecycleChanged: signal => signals.Add(signal),
            runBackgroundWork: (work, _) => scheduled.Add(work));

        coordinator.Update();
        await scheduled[0](CancellationToken.None);

        session.RaiseVolumeChanged(0.42f, isMuted: false);
        session.RaiseDisconnected(AudioSessionDisconnectReason.DisconnectReasonDeviceRemoval);

        Assert.Collection(
            signals,
            volume =>
            {
                Assert.Equal(AudioMixerMode.Input, volume.MixerMode);
                Assert.Equal(AudioSessionLifecycleSignalKind.VolumeChanged, volume.Kind);
                Assert.Equal("secondary-session", volume.SessionInstanceId);
                Assert.Equal("capture-secondary", volume.EndpointId);
                Assert.False(volume.AffectsSharedRows);
            },
            disconnected =>
            {
                Assert.Equal(AudioMixerMode.Input, disconnected.MixerMode);
                Assert.Equal(AudioSessionLifecycleSignalKind.Disconnected, disconnected.Kind);
                Assert.Equal("secondary-session", disconnected.SessionInstanceId);
                Assert.Equal("capture-secondary", disconnected.EndpointId);
                Assert.False(disconnected.AffectsSharedRows);
                Assert.Equal(AudioSessionDisconnectReason.DisconnectReasonDeviceRemoval, disconnected.DisconnectReason);
            });

        coordinator.Stop();
    }

    [Fact]
    public async Task Reconcile_DetachesRemovedEndpoints_AndStopsCallbacks()
    {
        using var loggerScope = new TestLoggerScope(nameof(SessionMonitorCoordinatorTests), "session-monitor-detach.log");
        var scheduled = new List<Func<CancellationToken, Task>>();
        var signals = new List<AudioSessionLifecycleSignal>();
        var retainedSession = new StubAudioSessionControl2("retained-session");
        var retainedEndpoint = new FakeSessionMonitorEndpoint("render-primary", "Speakers", [retainedSession]);
        var removedSession = new StubAudioSessionControl2("removed-session");
        var removedEndpoint = new FakeSessionMonitorEndpoint("render-secondary", "Headset", [removedSession]);
        int enumeration = 0;

        var coordinator = CreateCoordinator(
            loggerScope,
            getActiveEndpoints: () =>
            {
                enumeration++;
                return enumeration switch
                {
                    1 => [retainedEndpoint, removedEndpoint],
                    _ => [retainedEndpoint],
                };
            },
            onSessionLifecycleChanged: signal => signals.Add(signal),
            runBackgroundWork: (work, _) => scheduled.Add(work));

        coordinator.Update();
        await scheduled[0](CancellationToken.None);

        coordinator.Update();
        await scheduled[1](CancellationToken.None);

        Assert.Equal(1, removedEndpoint.DisposeCount);
        Assert.Equal(1, removedSession.UnregisterCallCount);
        Assert.Equal(0, removedEndpoint.SessionCreatedSubscriberCount);
        removedEndpoint.TriggerEndpointVolume(0.4f);
        Assert.Empty(signals);

        retainedSession.RaiseStateChanged(AudioSessionState.AudioSessionStateActive);
        AudioSessionLifecycleSignal retainedSignal = Assert.Single(signals);
        Assert.Equal("render-primary", retainedSignal.EndpointId);

        coordinator.Stop();
    }

    [Fact]
    public async Task Reconcile_IsIdempotent_WhenEndpointSetIsUnchanged()
    {
        using var loggerScope = new TestLoggerScope(nameof(SessionMonitorCoordinatorTests), "session-monitor-idempotent.log");
        var scheduled = new List<Func<CancellationToken, Task>>();
        var session = new StubAudioSessionControl2("stable-session");
        var firstEndpoint = new FakeSessionMonitorEndpoint("render-primary", "Speakers", [session]);
        var redundantEndpoint = new FakeSessionMonitorEndpoint("render-primary", "Speakers", [new StubAudioSessionControl2("stable-session")]);

        int enumeration = 0;
        var coordinator = CreateCoordinator(
            loggerScope,
            getActiveEndpoints: () =>
            {
                enumeration++;
                return enumeration switch
                {
                    1 => [firstEndpoint],
                    _ => [redundantEndpoint],
                };
            },
            runBackgroundWork: (work, _) => scheduled.Add(work));

        coordinator.Update();
        await scheduled[0](CancellationToken.None);

        coordinator.Update();
        await scheduled[1](CancellationToken.None);

        Assert.Equal(1, session.RegisterCallCount);
        Assert.Equal(0, session.UnregisterCallCount);
        Assert.Equal(1, redundantEndpoint.DisposeCount);

        coordinator.Stop();
    }

    [Fact]
    public async Task DuplicateSessionIdsAcrossEndpoints_DoNotCollide()
    {
        using var loggerScope = new TestLoggerScope(nameof(SessionMonitorCoordinatorTests), "session-monitor-duplicate-session-id.log");
        var scheduled = new List<Func<CancellationToken, Task>>();
        var signals = new List<AudioSessionLifecycleSignal>();
        var outputSession = new StubAudioSessionControl2("shared-session");
        var inputSession = new StubAudioSessionControl2("shared-session");
        var outputEndpoint = new FakeSessionMonitorEndpoint("render-primary", "Speakers", [outputSession]);
        var inputEndpoint = new FakeSessionMonitorEndpoint("render-secondary", "Headset", [inputSession]);

        var coordinator = CreateCoordinator(
            loggerScope,
            getActiveEndpoints: () => [outputEndpoint, inputEndpoint],
            onSessionLifecycleChanged: signal => signals.Add(signal),
            runBackgroundWork: (work, _) => scheduled.Add(work));

        coordinator.Update();
        await scheduled[0](CancellationToken.None);

        outputSession.RaiseStateChanged(AudioSessionState.AudioSessionStateActive);
        inputSession.RaiseStateChanged(AudioSessionState.AudioSessionStateActive);

        Assert.Collection(
            signals,
            first =>
            {
                Assert.Equal("shared-session", first.SessionInstanceId);
                Assert.Equal("render-primary", first.EndpointId);
            },
            second =>
            {
                Assert.Equal("shared-session", second.SessionInstanceId);
                Assert.Equal("render-secondary", second.EndpointId);
            });

        coordinator.Stop();
    }

    [Fact]
    public async Task Stop_ReturnsPromptly_WhenEndpointEnumerationIsBlocked()
    {
        CancellationToken testCancellationToken = TestContext.Current.CancellationToken;
        using var loggerScope = new TestLoggerScope(nameof(SessionMonitorCoordinatorTests), "session-monitor-stop-blocked-lookup.log");
        var scheduled = new List<Func<CancellationToken, Task>>();
        using var enumerationStarted = new ManualResetEventSlim(false);
        using var allowEnumerationToFinish = new ManualResetEventSlim(false);

        var coordinator = CreateCoordinator(
            loggerScope,
            getActiveEndpoints: () =>
            {
                enumerationStarted.Set();
                Assert.True(allowEnumerationToFinish.Wait(TimeSpan.FromSeconds(15), testCancellationToken));
                return [];
            },
            runBackgroundWork: (work, _) => scheduled.Add(work));

        coordinator.Update();
        Func<CancellationToken, Task> scheduledUpdate = Assert.Single(scheduled);

        Task updateTask = Task.Factory.StartNew(
            () => scheduledUpdate(testCancellationToken),
            CancellationToken.None,
            TaskCreationOptions.LongRunning,
            TaskScheduler.Default).Unwrap();

        try
        {
            Assert.True(enumerationStarted.Wait(TimeSpan.FromSeconds(10), testCancellationToken));

            Task stopTask = Task.Factory.StartNew(
                coordinator.Stop,
                CancellationToken.None,
                TaskCreationOptions.LongRunning,
                TaskScheduler.Default);
            await stopTask.WaitAsync(TimeSpan.FromSeconds(2), testCancellationToken);
        }
        finally
        {
            allowEnumerationToFinish.Set();
            await updateTask.WaitAsync(TimeSpan.FromSeconds(10), testCancellationToken);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Stop_DetachesWhileNativeSessionRegistrationOrMetadataIsBlocked(bool metadata)
    {
        using var logger = new TestLoggerScope(nameof(SessionMonitorCoordinatorTests), "native-attach-lock.log");
        using var release = new ManualResetEventSlim();
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int released = 0;
        void Block()
        {
            started.TrySetResult();
            if (release.Wait(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken)) Interlocked.Increment(ref released);
        }
        var session = new StubAudioSessionControl2("blocked", onRegister: metadata ? null : Block,
            onReadProcessId: metadata ? Block : null);
        var endpoint = new FakeSessionMonitorEndpoint("endpoint", "Device", [session]);
        var scheduled = new List<Func<CancellationToken, Task>>();
        var coordinator = CreateCoordinator(logger, () => [endpoint], runBackgroundWork: (work, _) => scheduled.Add(work));
        coordinator.Update();
        Task update = Task.Run(() => scheduled[0](TestContext.Current.CancellationToken), TestContext.Current.CancellationToken);
        Task? stop = null;
        try
        {
            await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            stop = Task.Factory.StartNew(coordinator.Stop, CancellationToken.None, TaskCreationOptions.LongRunning, TaskScheduler.Default);
            await stop.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
            Assert.Equal(0, coordinator.GetEndpointMonitorCountForTests());
            Assert.False(update.IsCompleted);
        }
        finally
        {
            release.Set();
            await update.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            if (stop != null) await stop.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            await coordinator.StopAndDrainAsync().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }
        Assert.True(released > 0);
        Assert.Equal(1, endpoint.DisposeCount);
        Assert.Equal(session.RegisterCallCount, session.UnregisterCallCount);
    }

    [Fact]
    public async Task Stop_ReleasesLockBeforeBlockingSessionDispose()
    {
        using var loggerScope = new TestLoggerScope(nameof(SessionMonitorCoordinatorTests), "session-monitor-stop-blocking-dispose.log");
        var scheduled = new List<Func<CancellationToken, Task>>();
        var unregisterReleased = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var unregisterStarted = new ManualResetEventSlim(false);
        using var allowUnregisterToFinish = new ManualResetEventSlim(false);
        var session = new StubAudioSessionControl2(
            "session-blocked-stop",
            onUnregister: () =>
            {
                unregisterStarted.Set();
                unregisterReleased.TrySetResult(allowUnregisterToFinish.Wait(TimeSpan.FromSeconds(5)));
            });
        var endpoint = new FakeSessionMonitorEndpoint("render-primary", "Speakers", [session]);

        var coordinator = CreateCoordinator(
            loggerScope,
            getActiveEndpoints: () => [endpoint],
            runBackgroundWork: (work, _) => scheduled.Add(work));

        coordinator.Update();
        await scheduled[0](CancellationToken.None);

        Task stopTask = Task.Run(coordinator.Stop, TestContext.Current.CancellationToken);
        try
        {
            Assert.True(unregisterStarted.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            endpoint.TriggerEndpointVolume(0.75f);
        }
        finally { allowUnregisterToFinish.Set(); }
        await stopTask.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        await coordinator.StopAndDrainAsync().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(await unregisterReleased.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task StopAndDrainAsync_WaitsForBlockingSessionDispose()
    {
        using var loggerScope = new TestLoggerScope(nameof(SessionMonitorCoordinatorTests), "session-monitor-stop-drain.log");
        var scheduled = new List<Func<CancellationToken, Task>>();
        var unregisterReleased = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var unregisterStarted = new ManualResetEventSlim(false);
        using var allowUnregisterToFinish = new ManualResetEventSlim(false);
        var session = new StubAudioSessionControl2(
            "session-blocked-drain",
            onUnregister: () =>
            {
                unregisterStarted.Set();
                unregisterReleased.TrySetResult(allowUnregisterToFinish.Wait(TimeSpan.FromSeconds(5)));
            });
        var endpoint = new FakeSessionMonitorEndpoint("render-primary", "Speakers", [session]);

        var coordinator = CreateCoordinator(
            loggerScope,
            getActiveEndpoints: () => [endpoint],
            runBackgroundWork: (work, _) => scheduled.Add(work));

        coordinator.Update();
        await scheduled[0](CancellationToken.None);

        Task drainTask = coordinator.StopAndDrainAsync();
        try
        {
            Assert.True(unregisterStarted.Wait(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
            Assert.False(drainTask.IsCompleted);
        }
        finally { allowUnregisterToFinish.Set(); }
        await drainTask.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(await unregisterReleased.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));

        string logText = loggerScope.DisposeAndReadLogText();
        Assert.Contains("session-monitor-stop-drain-start | mode=Output endpoints=1", logText, StringComparison.Ordinal);
        Assert.Contains("session-monitor-stop-drain-complete | mode=Output endpoints=1", logText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task StopThenRestart_WithReusedEndpointAndSessionId_IgnoresStaleSessionAndEndpointCallbacks()
    {
        using var loggerScope = new TestLoggerScope(nameof(SessionMonitorCoordinatorTests), "session-monitor-stale-overlap.log");
        var scheduled = new List<Func<CancellationToken, Task>>();
        var lifecycleSignals = new List<AudioSessionLifecycleSignal>();
        var endpointVolumes = new List<(AudioMixerMode MixerMode, string EndpointId, float VolumePercent)>();
        var staleSession = new StubAudioSessionControl2("shared-session");
        var replacementSession = new StubAudioSessionControl2("shared-session");
        FakeSessionMonitorEndpoint currentEndpoint = new("render-primary", "Speakers", [staleSession]);

        var coordinator = CreateCoordinator(
            loggerScope,
            getActiveEndpoints: () => [currentEndpoint],
            onEndpointVolumeChanged: (mixerMode, endpointId, volumePercent, _) => endpointVolumes.Add((mixerMode, endpointId, volumePercent)),
            onSessionLifecycleChanged: signal => lifecycleSignals.Add(signal),
            runBackgroundWork: (work, _) => scheduled.Add(work));

        try
        {
            coordinator.Update();
            await scheduled[0](CancellationToken.None);

            long staleMonitorInstanceId = GetInstalledMonitorInstanceId(coordinator, "render-primary");
            IAudioSessionEventsHandler staleEvents = Assert.IsType<IAudioSessionEventsHandler>(staleSession.RegisteredEvents, exactMatch: false);

            await coordinator.StopAndDrainAsync().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            currentEndpoint = new FakeSessionMonitorEndpoint("render-primary", "Speakers", [replacementSession]);
            coordinator.Update();
            await scheduled[1](CancellationToken.None);

            long replacementMonitorInstanceId = GetInstalledMonitorInstanceId(coordinator, "render-primary");
            Assert.NotEqual(staleMonitorInstanceId, replacementMonitorInstanceId);

            staleEvents.OnSessionDisconnected(AudioSessionDisconnectReason.DisconnectReasonDeviceRemoval);
            staleEvents.OnStateChanged(AudioSessionState.AudioSessionStateActive);
            staleEvents.OnVolumeChanged(0.42f, isMuted: false);
            InvokePrivateEndpointVolumeNotification(coordinator, "render-primary", staleMonitorInstanceId, 0.55f);

            Assert.Empty(lifecycleSignals);
            Assert.Empty(endpointVolumes);

            replacementSession.RaiseStateChanged(AudioSessionState.AudioSessionStateActive);
            replacementSession.RaiseVolumeChanged(0.61f, isMuted: false);
            currentEndpoint.TriggerEndpointVolume(0.35f);

            Assert.Collection(
                lifecycleSignals,
                stateChanged =>
                {
                    Assert.Equal(AudioSessionLifecycleSignalKind.StateChanged, stateChanged.Kind);
                    Assert.Equal("shared-session", stateChanged.SessionInstanceId);
                    Assert.Equal("render-primary", stateChanged.EndpointId);
                },
                volumeChanged =>
                {
                    Assert.Equal(AudioSessionLifecycleSignalKind.VolumeChanged, volumeChanged.Kind);
                    Assert.Equal("shared-session", volumeChanged.SessionInstanceId);
                    Assert.Equal("render-primary", volumeChanged.EndpointId);
                });

            var (mixerMode, endpointId, volumePercent) = Assert.Single(endpointVolumes);
            Assert.Equal(AudioMixerMode.Output, mixerMode);
            Assert.Equal("render-primary", endpointId);
            Assert.Equal(35f, volumePercent);
        }
        finally
        {
            await coordinator.StopAndDrainAsync().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task StopThenRestart_WithReusedEndpointId_IgnoresStaleSessionCreatedCallbacks()
    {
        using var loggerScope = new TestLoggerScope(nameof(SessionMonitorCoordinatorTests), "session-monitor-stale-created.log");
        var scheduled = new List<Func<CancellationToken, Task>>();
        var createdCalls = new List<(AudioMixerMode MixerMode, object? Sender, ISessionMonitorSession Session)>();
        var blockingSession = new StubAudioSessionControl2("shared-session");
        FakeSessionMonitorEndpoint currentEndpoint = new("render-primary", "Speakers", [blockingSession]);

        var coordinator = CreateCoordinator(
            loggerScope,
            getActiveEndpoints: () => [currentEndpoint],
            onSessionCreated: (mixerMode, sender, session) => createdCalls.Add((mixerMode, sender, session)),
            runBackgroundWork: (work, _) => scheduled.Add(work));

        try
        {
            coordinator.Update();
            await scheduled[0](CancellationToken.None);

            long staleMonitorInstanceId = GetInstalledMonitorInstanceId(coordinator, "render-primary");

            await coordinator.StopAndDrainAsync().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

            var replacementEndpoint = new FakeSessionMonitorEndpoint("render-primary", "Speakers");
            currentEndpoint = replacementEndpoint;
            coordinator.Update();
            await scheduled[1](CancellationToken.None);

            long replacementMonitorInstanceId = GetInstalledMonitorInstanceId(coordinator, "render-primary");
            Assert.NotEqual(staleMonitorInstanceId, replacementMonitorInstanceId);

            var staleCreatedSession = new StubAudioSessionControl2("new-session");
            InvokePrivateSessionCreated(coordinator, "render-primary", staleMonitorInstanceId, staleCreatedSession);
            await DrainCreationQueueAsync();

            Assert.Empty(createdCalls);
            Assert.Equal(1, staleCreatedSession.DisposeCount);

            var replacementCreatedSession = new StubAudioSessionControl2("new-session");
            replacementEndpoint.TriggerSessionCreated(replacementCreatedSession, sender: replacementEndpoint);
            await DrainCreationQueueAsync();

            var (createdMixerMode, createdSender, createdSession) = Assert.Single(createdCalls);
            Assert.Equal(AudioMixerMode.Output, createdMixerMode);
            Assert.Equal(replacementEndpoint.EndpointId, createdSender);
            Assert.Same(replacementCreatedSession, createdSession);
        }
        finally
        {
            await coordinator.StopAndDrainAsync().WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }
    }

    private static Task DrainCreationQueueAsync() =>
        ComThreadingHelper.QueueOnCoreAudioThreadAsync(static () => { })
            .WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

    private static SessionMonitorCoordinator CreateCoordinator(
        TestLoggerScope loggerScope,
        Func<IReadOnlyList<ISessionMonitorEndpoint>> getActiveEndpoints,
        Action<AudioMixerMode, string, ISessionMonitorSession>? onSessionCreated = null,
        Action<AudioMixerMode, string, float, bool>? onEndpointVolumeChanged = null,
        Action<AudioSessionLifecycleSignal>? onSessionLifecycleChanged = null,
        Action<Func<CancellationToken, Task>, string>? runBackgroundWork = null,
        Func<bool>? isDisposed = null,
        AudioMixerMode mixerMode = AudioMixerMode.Output)
    {
        Action<AudioMixerMode, string, ISessionMonitorSession> sessionCreatedHandler = onSessionCreated ?? ((_, _, _) => { });
        Action<AudioMixerMode, string, float, bool> endpointVolumeHandler = onEndpointVolumeChanged ?? ((_, _, _, _) => { });
        Action<AudioSessionLifecycleSignal> lifecycleHandler = onSessionLifecycleChanged ?? (_ => { });
        Action<Func<CancellationToken, Task>, string> backgroundWorkHandler = runBackgroundWork ?? ((_, _) => { });
        Func<bool> disposedEvaluator = isDisposed ?? (() => false);

        return new SessionMonitorCoordinator(
            loggerScope.Logger,
            mixerMode,
            getActiveEndpoints,
            sessionCreatedHandler,
            endpointVolumeHandler,
            lifecycleHandler,
            backgroundWorkHandler,
            disposedEvaluator);
    }

    private static long GetInstalledMonitorInstanceId(SessionMonitorCoordinator coordinator, string endpointId)
    {
        FieldInfo? field = typeof(SessionMonitorCoordinator).GetField("_endpointMonitors", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        object rawDictionary = field!.GetValue(coordinator) ?? throw new InvalidOperationException("Missing endpoint monitor dictionary.");
        var endpointMonitors = Assert.IsType<System.Collections.IDictionary>(rawDictionary, exactMatch: false);
        object endpointState = endpointMonitors[endpointId] ?? throw new InvalidOperationException("Missing endpoint state.");
        return (long)(endpointState.GetType().GetProperty("InstanceId")!.GetValue(endpointState) ?? 0L);
    }

    private static void InvokePrivateSessionCreated(SessionMonitorCoordinator coordinator, string endpointId, long monitorInstanceId, ISessionMonitorSession session)
    {
        MethodInfo? method = typeof(SessionMonitorCoordinator).GetMethod("HandleSessionCreated", BindingFlags.Instance | BindingFlags.NonPublic, null, [typeof(string), typeof(long), typeof(ISessionMonitorSession)], null);
        Assert.NotNull(method);
        _ = method!.Invoke(coordinator, [endpointId, monitorInstanceId, session]);
    }

    private static void InvokePrivateEndpointVolumeNotification(SessionMonitorCoordinator coordinator, string endpointId, long monitorInstanceId, float masterVolume)
    {
        MethodInfo? method = typeof(SessionMonitorCoordinator).GetMethod("HandleEndpointVolumeNotification", BindingFlags.Instance | BindingFlags.NonPublic, null, [typeof(string), typeof(long), typeof(AudioVolumeNotificationData)], null);
        Assert.NotNull(method);
        AudioVolumeNotificationData notification = new(Guid.Empty, muted: false, masterVolume, [], Guid.Empty);
        _ = method!.Invoke(coordinator, [endpointId, monitorInstanceId, notification]);
    }

    private sealed class FakeSessionMonitorEndpoint(
        string endpointId,
        string displayName,
        IReadOnlyList<StubAudioSessionControl2>? existingSessions = null) : ISessionMonitorEndpoint
    {
        private readonly List<SessionMonitorSessionCreatedDelegate> _sessionCreatedHandlers = [];
        private readonly List<AudioEndpointVolumeNotificationDelegate> _endpointVolumeHandlers = [];
        private readonly IReadOnlyList<StubAudioSessionControl2> _existingSessions = existingSessions ?? [];
        private bool _disposed;

        public string EndpointId { get; } = endpointId;
        public string DisplayName { get; } = displayName;
        public int DisposeCount { get; private set; }
        public int SessionCreatedSubscriberCount => _sessionCreatedHandlers.Count;
        public int EndpointVolumeSubscriberCount => _endpointVolumeHandlers.Count;
        public Action? OnGetExistingSessions { get; set; }
        public Action? OnUnsubscribeSessionCreated { get; set; }

        public IReadOnlyList<ISessionMonitorSession> GetExistingSessions()
        {
            OnGetExistingSessions?.Invoke();
            return _existingSessions;
        }

        public void SubscribeSessionCreated(SessionMonitorSessionCreatedDelegate handler)
        {
            _sessionCreatedHandlers.Add(handler);
        }

        public void UnsubscribeSessionCreated(SessionMonitorSessionCreatedDelegate handler)
        {
            OnUnsubscribeSessionCreated?.Invoke();
            _sessionCreatedHandlers.Remove(handler);
        }

        public void SubscribeEndpointVolume(AudioEndpointVolumeNotificationDelegate handler)
        {
            _endpointVolumeHandlers.Add(handler);
        }

        public void UnsubscribeEndpointVolume(AudioEndpointVolumeNotificationDelegate handler)
        {
            _endpointVolumeHandlers.Remove(handler);
        }

        public void TriggerSessionCreated(StubAudioSessionControl2 session, object? sender = null)
        {
            foreach (SessionMonitorSessionCreatedDelegate handler in _sessionCreatedHandlers.ToArray())
            {
                handler(sender, session);
            }
        }

        public void TriggerEndpointVolume(float masterVolume)
        {
            AudioVolumeNotificationData notification = new(Guid.Empty, muted: false, masterVolume, [], Guid.Empty);
            foreach (AudioEndpointVolumeNotificationDelegate handler in _endpointVolumeHandlers.ToArray())
            {
                handler(notification);
            }
        }

        public void Dispose()
        {
            if (_disposed)
            {
                return;
            }

            _disposed = true;
            DisposeCount++;
            _sessionCreatedHandlers.Clear();
            _endpointVolumeHandlers.Clear();
        }
    }

    private sealed class StubAudioSessionControl2(string sessionInstanceId, Action? onUnregister = null, uint processId = 42,
        Action? onRegister = null, Action? onReadProcessId = null) : ISessionMonitorSession
    {
        private sealed class FakeLease(uint processId, string displayName) : ISessionMonitorSessionLease
        {
            public AudioSessionState State => AudioSessionState.AudioSessionStateInactive;
            public uint ProcessId { get; } = processId;
            public string DisplayName { get; } = displayName;
            public void UseNativeControl(Action<AudioSessionControl> action) => throw new NotSupportedException();
            public void Dispose() { }
        }

        private IAudioSessionEventsHandler? _events;
        private readonly string _sessionInstanceId = sessionInstanceId;
        private readonly Action? _onUnregister = onUnregister;
        private readonly uint _processId = processId;

        public IAudioSessionEventsHandler? RegisteredEvents => _events;
        public int RegisterCallCount { get; private set; }
        public int UnregisterCallCount { get; private set; }
        public int DisposeCount { get; private set; }
        public AudioSessionState State { get; set; } = AudioSessionState.AudioSessionStateActive;

        public void RaiseStateChanged(AudioSessionState state)
        {
            Assert.NotNull(_events);
            _events!.OnStateChanged(state);
        }

        public void RaiseDisconnected(AudioSessionDisconnectReason reason)
        {
            Assert.NotNull(_events);
            _events!.OnSessionDisconnected(reason);
        }

        public void RaiseVolumeChanged(float volume, bool isMuted)
        {
            Assert.NotNull(_events);
            _events!.OnVolumeChanged(volume, isMuted);
        }

        public string SessionInstanceId => _sessionInstanceId;
        public string SessionId => _sessionInstanceId + "-identifier";
        public uint ProcessId { get { onReadProcessId?.Invoke(); return _processId; } }
        public string DisplayName => string.Empty;

        public void RegisterEventClient(IAudioSessionEventsHandler newNotifications)
        {
            onRegister?.Invoke();
            RegisterCallCount++;
            _events = newNotifications;
        }

        public void UnregisterEventClient(IAudioSessionEventsHandler newNotifications)
        {
            UnregisterCallCount++;
            _onUnregister?.Invoke();
            if (ReferenceEquals(_events, newNotifications))
            {
                _events = null;
            }
        }

        public ISessionMonitorSessionLease TryAcquireLease() => new FakeLease(_processId, DisplayName);
        public void Dispose() => DisposeCount++;
    }
}
