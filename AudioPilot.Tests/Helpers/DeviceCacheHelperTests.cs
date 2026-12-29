using System.Reflection;
using System.Runtime.CompilerServices;
using System.Runtime.InteropServices;
using AudioPilot.Logging;
using AudioPilot.Tests.TestDoubles;
using NAudio.CoreAudioApi;

namespace AudioPilot.Tests.Helpers;

[Collection("DeviceCacheHelperIsolation")]
public sealed class DeviceCacheHelperTests : IDisposable
{
    public DeviceCacheHelperTests()
    {
        DeviceCacheHelper.DisposeSingleton();
    }

    public void Dispose() => DeviceCacheHelper.DisposeSingleton();

    [Fact]
    public void Instance_Throws_WhenNotInitialized()
    {
        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => _ = DeviceCacheHelper.Instance);

        Assert.Contains("not initialized", ex.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Initialize_SetsSingleton_AndDisposeSingleton_ClearsIt()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());

        DeviceCacheHelper.Initialize(audio);

        Assert.True(DeviceCacheHelper.IsInitialized);
        Assert.NotNull(DeviceCacheHelper.Instance);

        DeviceCacheHelper.DisposeSingleton();

        Assert.False(DeviceCacheHelper.IsInitialized);
    }

    [Fact]
    public void Initialize_Throws_WhenAlreadyInitialized()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());

        DeviceCacheHelper.Initialize(audio);

        InvalidOperationException ex = Assert.Throws<InvalidOperationException>(() => DeviceCacheHelper.Initialize(audio));

        Assert.Contains("already initialized", ex.Message, StringComparison.OrdinalIgnoreCase);

        DeviceCacheHelper.DisposeSingleton();
    }

    [Fact]
    public void InitializeForTests_SetsSingleton_AndDisposeSingleton_ClearsIt()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());

        DeviceCacheHelper.InitializeForTests(audio, CreateRuntime());

        Assert.True(DeviceCacheHelper.IsInitialized);
        Assert.NotNull(DeviceCacheHelper.Instance);

        DeviceCacheHelper.DisposeSingleton();

        Assert.False(DeviceCacheHelper.IsInitialized);
    }

    [Fact]
    public void ShouldThrottleInvalidationDiagnostics_UsesWindowCorrectly()
    {
        Assert.True(DeviceCacheHelper.ShouldThrottleInvalidationDiagnostics(105, 10, minIntervalMs: 100));
        Assert.False(DeviceCacheHelper.ShouldThrottleInvalidationDiagnostics(250, 10, minIntervalMs: 100));
    }

    [Fact]
    public void BuildTopologyFingerprintForTests_ChangesWhenTopologyChanges()
    {
        string baseline = DeviceCacheHelper.BuildTopologyFingerprintForTests(
            [("out-1", "Speakers", DeviceState.Active), ("out-2", "Headset", DeviceState.Active)],
            [("in-1", "Mic", DeviceState.Active), null]);

        string same = DeviceCacheHelper.BuildTopologyFingerprintForTests(
            [("out-1", "Speakers", DeviceState.Active), ("out-2", "Headset", DeviceState.Active)],
            [("in-1", "Mic", DeviceState.Active), null]);

        string changed = DeviceCacheHelper.BuildTopologyFingerprintForTests(
            [("out-1", "Speakers", DeviceState.Unplugged), ("out-2", "Headset", DeviceState.Active)],
            [("in-1", "Mic", DeviceState.Active), null]);

        Assert.Equal(baseline, same);
        Assert.NotEqual(baseline, changed);
    }

    [Fact]
    public void InvalidateCache_SetsInvalidatedFlag_WhenInitialized()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());

        DeviceCacheHelper.Initialize(audio);
        DeviceCacheHelper cache = DeviceCacheHelper.Instance;

        Assert.False(cache.CacheInvalidatedForTests);

        cache.InvalidateCache();

        Assert.True(cache.CacheInvalidatedForTests);
    }

    [Fact]
    public void InvalidateCache_ThrottlesRepeatedDiagnosticsWithinWindow()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());

        DeviceCacheHelper.Initialize(audio);
        DeviceCacheHelper cache = DeviceCacheHelper.Instance;

        cache.InvalidateCache();
        long firstTicks = cache.LastInvalidateTicksForTests;

        cache.InvalidateCache();

        Assert.Equal(firstTicks, cache.LastInvalidateTicksForTests);
    }

    [Fact]
    public async Task RefreshAsync_CompletesAndLeavesNoRefreshInProgress_AfterInvalidation()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());

        DeviceCacheHelper.Initialize(audio);
        DeviceCacheHelper cache = DeviceCacheHelper.Instance;

        cache.InvalidateCache();

        await cache.RefreshAsync();

        Assert.False(cache.RefreshInProgressForTests);
    }

    [Fact]
    public async Task RefreshAsync_ClearsInvalidationAndAdvancesExpiry()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());

        DeviceCacheHelper.Initialize(audio);
        DeviceCacheHelper cache = DeviceCacheHelper.Instance;

        await cache.RefreshAsync();
        long firstExpiry = cache.DeviceCacheExpiryTicksForTests;

        cache.InvalidateCache();
        Assert.True(cache.CacheInvalidatedForTests);

        await cache.RefreshAsync();

        Assert.False(cache.CacheInvalidatedForTests);
        Assert.True(cache.DeviceCacheExpiryTicksForTests >= firstExpiry);
        Assert.True(cache.DeviceCacheExpiryTicksForTests > Environment.TickCount64);
    }

    [Fact]
    public async Task RefreshAsync_PopulatesTopologyFingerprint_AndDisposeClearsIt()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());

        DeviceCacheHelper.Initialize(audio);
        DeviceCacheHelper cache = DeviceCacheHelper.Instance;

        await cache.RefreshAsync();

        Assert.False(string.IsNullOrWhiteSpace(cache.LastTopologyFingerprintForTests));

        DeviceCacheHelper.DisposeSingleton();

        Assert.Equal(string.Empty, cache.LastTopologyFingerprintForTests);
    }

    [Fact]
    public async Task RefreshAsync_RepeatedWithoutInvalidation_ReusesFingerprint_AndKeepsExpiryAdvanced()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());

        DeviceCacheHelper.Initialize(audio);
        DeviceCacheHelper cache = DeviceCacheHelper.Instance;

        await cache.RefreshAsync();
        string firstFingerprint = cache.LastTopologyFingerprintForTests;
        long firstExpiry = cache.DeviceCacheExpiryTicksForTests;

        await cache.RefreshAsync();

        Assert.Equal(firstFingerprint, cache.LastTopologyFingerprintForTests);
        Assert.True(cache.DeviceCacheExpiryTicksForTests >= firstExpiry);
    }

    [Fact]
    public async Task RefreshAsync_AfterInvalidationWithUnchangedTopology_ReusesFingerprint_AndClearsInvalidation()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());

        DeviceCacheHelper.Initialize(audio);
        DeviceCacheHelper cache = DeviceCacheHelper.Instance;

        await cache.RefreshAsync();
        string firstFingerprint = cache.LastTopologyFingerprintForTests;

        cache.InvalidateCache();
        Assert.True(cache.CacheInvalidatedForTests);

        await cache.RefreshAsync();

        Assert.False(cache.CacheInvalidatedForTests);
        Assert.Equal(firstFingerprint, cache.LastTopologyFingerprintForTests);
    }

    [Fact]
    public async Task InvalidateCache_AfterRefresh_KeepsExistingExpiryUntilNextRefreshRuns()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());

        DeviceCacheHelper.Initialize(audio);
        DeviceCacheHelper cache = DeviceCacheHelper.Instance;

        await cache.RefreshAsync();
        long expiryBeforeInvalidation = cache.DeviceCacheExpiryTicksForTests;

        cache.InvalidateCache();

        Assert.True(cache.CacheInvalidatedForTests);
        Assert.Equal(expiryBeforeInvalidation, cache.DeviceCacheExpiryTicksForTests);
    }

    [Fact]
    public async Task TrimForHiddenMode_ClearsPendingAccessDiagnostics_WithoutDroppingSnapshots()
    {
        using var loggerScope = new TestLoggerScope(nameof(DeviceCacheHelperTests), "device-cache-hidden-trim.log", LogLevel.Debug);
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        MMDevice playbackDevice = CreateTestDevice();
        DeviceCacheHelper.InitializeForTests(
            audio,
            CreateRuntime(
                capture: new DeviceCacheRefreshCapture(
                    [null, new DeviceCacheSnapshotData("playback-a", "Playback A", DeviceState.Active), null],
                    [null, null, null]),
                materializeDeviceById: id => id == "playback-a" ? playbackDevice : null),
            loggerScope.Logger);
        DeviceCacheHelper cache = DeviceCacheHelper.Instance;

        await cache.RefreshAsync();
        _ = cache.GetPlaybackDevice(Role.Multimedia);

        int playbackSnapshotCountBeforeTrim = GetPlaybackSnapshotCount(cache);
        Assert.True(GetPendingAccessDiagnosticsCount(cache) > 0);
        Assert.True(playbackSnapshotCountBeforeTrim > 0);

        cache.TrimDiagnosticsForHiddenMode();

        Assert.Equal(0, GetPendingAccessDiagnosticsCount(cache));
        Assert.Equal(playbackSnapshotCountBeforeTrim, GetPlaybackSnapshotCount(cache));
    }

    [Fact]
    public async Task RefreshAsync_WhenInvokedConcurrently_CompletesBothCalls_AndLeavesNoRefreshInProgress()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());

        DeviceCacheHelper.Initialize(audio);
        DeviceCacheHelper cache = DeviceCacheHelper.Instance;

        cache.InvalidateCache();

        Task firstRefresh = cache.RefreshAsync();
        Task secondRefresh = cache.RefreshAsync();

        await Task.WhenAll(firstRefresh, secondRefresh);

        Assert.False(cache.RefreshInProgressForTests);
        Assert.False(cache.CacheInvalidatedForTests);
        Assert.False(string.IsNullOrWhiteSpace(cache.LastTopologyFingerprintForTests));
    }

    [Fact]
    public async Task RefreshAsync_UsesInjectedRefreshRunner_AndPublishesActiveCompletionTask()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        var gate = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        int runnerCalls = 0;

        DeviceCacheHelper.InitializeForTests(audio, CreateRuntime(
            runRefreshWorkAsync: async refreshWork =>
            {
                Interlocked.Increment(ref runnerCalls);
                await gate.Task;
                await refreshWork();
            }));
        DeviceCacheHelper cache = DeviceCacheHelper.Instance;

        Task refreshTask = cache.RefreshAsync();
        Task completionTask = cache.WaitForRefreshCompletionForTestsAsync();

        Assert.True(cache.RefreshInProgressForTests);
        Assert.False(completionTask.IsCompleted);
        Assert.Equal(1, runnerCalls);

        gate.SetResult(true);

        await Task.WhenAll(refreshTask, completionTask);

        Assert.False(cache.RefreshInProgressForTests);
        Assert.True(completionTask.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task GetPlaybackDevice_WhenRefreshAlreadyTriggered_ReusesBackgroundRefreshCompletion()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());

        DeviceCacheHelper cache = InitializePausedRefresh(audio, out TaskCompletionSource resume);

        cache.InvalidateCache();

        using MMDevice? firstDevice = cache.GetPlaybackDevice(Role.Multimedia);
        Task firstRefreshCompletion = cache.WaitForRefreshCompletionForTestsAsync();

        try
        {
            using MMDevice? secondDevice = cache.GetPlaybackDevice(Role.Multimedia);
            Assert.False(firstRefreshCompletion.IsCompleted);
            Assert.Same(firstRefreshCompletion, cache.WaitForRefreshCompletionForTestsAsync());
        }
        finally
        {
            resume.SetResult();
            await firstRefreshCompletion.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }

        Task postCompletion = cache.WaitForRefreshCompletionForTestsAsync();

        Assert.False(cache.RefreshInProgressForTests);
        Assert.False(cache.CacheInvalidatedForTests);
        Assert.False(string.IsNullOrWhiteSpace(cache.LastTopologyFingerprintForTests));
        Assert.NotSame(firstRefreshCompletion, postCompletion);
        Assert.True(postCompletion.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task PlaybackAndRecordingAccessors_WhenBackgroundRefreshInProgress_ShareSameCompletionTask()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());

        DeviceCacheHelper cache = InitializePausedRefresh(audio, out TaskCompletionSource resume);

        cache.InvalidateCache();

        using MMDevice? playbackDevice = cache.GetPlaybackDevice(Role.Multimedia);
        Task sharedCompletion = cache.WaitForRefreshCompletionForTestsAsync();

        try
        {
            using MMDevice? recordingDevice = cache.GetRecordingDevice(Role.Console);
            Assert.False(sharedCompletion.IsCompleted);
            Assert.Same(sharedCompletion, cache.WaitForRefreshCompletionForTestsAsync());
        }
        finally
        {
            resume.SetResult();
            await sharedCompletion.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }

        Assert.False(cache.RefreshInProgressForTests);
    }

    [Fact]
    public async Task RefreshAsync_WhenBackgroundRefreshAlreadyRunning_AwaitsExistingRefreshCompletion()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());

        DeviceCacheHelper cache = InitializePausedRefresh(audio, out TaskCompletionSource resume);

        cache.InvalidateCache();

        using MMDevice? playbackDevice = cache.GetPlaybackDevice(Role.Multimedia);
        Task backgroundRefreshCompletion = cache.WaitForRefreshCompletionForTestsAsync();

        Task explicitRefresh = cache.RefreshAsync();

        try
        {
            Assert.False(backgroundRefreshCompletion.IsCompleted);
            Assert.False(explicitRefresh.IsCompleted);
            Assert.Same(backgroundRefreshCompletion, cache.WaitForRefreshCompletionForTestsAsync());
        }
        finally
        {
            resume.SetResult();
            await Task.WhenAll(backgroundRefreshCompletion, explicitRefresh)
                .WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }

        Assert.False(cache.RefreshInProgressForTests);
        Assert.False(cache.CacheInvalidatedForTests);
        Assert.False(string.IsNullOrWhiteSpace(cache.LastTopologyFingerprintForTests));
    }

    [Fact]
    public async Task ResumeRefreshWaitsForNewCaptureWhenAnOlderRefreshIsInFlight()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        var previousCapture = new TaskCompletionSource<DeviceCacheRefreshCapture>(TaskCreationOptions.RunContinuationsAsynchronously);
        var currentCapture = new TaskCompletionSource<DeviceCacheRefreshCapture>(TaskCreationOptions.RunContinuationsAsynchronously);
        var currentStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        int captures = 0;
        DeviceCacheHelper.InitializeForTests(audio, CreateRuntime(captureSnapshotsAsync: () =>
        {
            if (Interlocked.Increment(ref captures) == 1) return previousCapture.Task;
            currentStarted.TrySetResult();
            return currentCapture.Task;
        }));
        var cache = DeviceCacheHelper.Instance;
        var snapshot = new DeviceCacheRefreshCapture([null, null, null], [null, null, null]);
        Task previousRefresh = cache.RefreshAsync();
        cache.InvalidateCache();
        CancellationToken token = TestContext.Current.CancellationToken;
        var deadline = TimeSpan.FromSeconds(5);
        Task<bool> resume = cache.RefreshAfterResumeAsync(token);
        try
        {
            previousCapture.SetResult(snapshot);
            await currentStarted.Task.WaitAsync(deadline, token);
            Assert.False(resume.IsCompleted);
        }
        finally
        {
            previousCapture.TrySetResult(snapshot);
            currentCapture.TrySetResult(snapshot);
            await previousRefresh.WaitAsync(deadline, token);
        }

        Assert.True(await resume.WaitAsync(deadline, token));
        Assert.Equal(2, captures);
    }

    [Fact]
    public async Task GetPlaybackDevice_WhenMaterializationFails_InvalidatesCache()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        DeviceCacheHelper.InitializeForTests(audio, CreateRuntime(
            capture: new DeviceCacheRefreshCapture(
                [null, new DeviceCacheSnapshotData("playback-a", "Playback A", DeviceState.Active), null],
                [null, null, null]),
            materializeDeviceById: _ => throw new COMException("materialize-failed")));
        DeviceCacheHelper cache = DeviceCacheHelper.Instance;

        await cache.RefreshAsync();

        _ = cache.GetPlaybackDevice(Role.Multimedia);

        Assert.True(cache.CacheInvalidatedForTests);
    }

    [Fact]
    public async Task AccessDiagnostics_AggregatesCacheHitsAndFallbacks_IntoSummaryLog()
    {
        using var loggerScope = new TestLoggerScope(nameof(DeviceCacheHelperTests), "device-cache-access-diagnostics.log", LogLevel.Debug);
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        MMDevice playbackDevice = CreateTestDevice();
        MMDevice recordingFallback = CreateTestDevice();
        DeviceCacheHelper.InitializeForTests(
            audio,
            CreateRuntime(
                capture: new DeviceCacheRefreshCapture(
                    [null, new DeviceCacheSnapshotData("playback-a", "Playback A", DeviceState.Active), null],
                    [null, null, null]),
                materializeDeviceById: id => id == "playback-a" ? playbackDevice : null,
                fallbackRecordingDevice: (role, _) => role == Role.Console ? recordingFallback : null),
            loggerScope.Logger);
        DeviceCacheHelper cache = DeviceCacheHelper.Instance;

        await cache.RefreshAsync();

        Assert.Same(playbackDevice, cache.GetPlaybackDevice(Role.Multimedia));
        Assert.Same(playbackDevice, cache.GetPlaybackDevice(Role.Multimedia));
        Assert.Same(recordingFallback, cache.GetRecordingDevice(Role.Console));
        Assert.Same(recordingFallback, cache.GetRecordingDevice(Role.Console));

        cache.FlushAccessDiagnosticsForTests();

        string logText = loggerScope.DisposeAndReadLogText();

        Assert.Contains("event=get-playback-cache-hit role=Multimedia reason=cache-hit count=2", logText, StringComparison.Ordinal);
        Assert.Contains("event=get-recording-fallback role=Console reason=invalid-cache-entry count=2", logText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task RefreshAsync_WhenSnapshotCaptureThrows_LogsFetchFailure_AndClearsExpiry()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        DeviceCacheHelper.InitializeForTests(audio, CreateRuntime(
            captureException: new InvalidOperationException("capture-failed")));
        DeviceCacheHelper cache = DeviceCacheHelper.Instance;

        await cache.RefreshAsync();

        Assert.Equal(0, cache.DeviceCacheExpiryTicksForTests);
        Assert.False(cache.RefreshInProgressForTests);
        Assert.True(cache.WaitForRefreshCompletionForTestsAsync().IsCompletedSuccessfully);
    }

    [Fact]
    public async Task GetPlaybackDevice_WhenBackgroundRefreshThrows_LeavesRefreshIdle()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        DeviceCacheHelper.InitializeForTests(audio, CreateRuntime(
            runRefreshWorkAsync: _ => throw new InvalidOperationException("background-refresh-failed")));
        DeviceCacheHelper cache = DeviceCacheHelper.Instance;

        cache.InvalidateCache();

        using MMDevice? playbackDevice = cache.GetPlaybackDevice(Role.Multimedia);

        await cache.WaitForRefreshCompletionForTestsAsync();

        Assert.False(cache.RefreshInProgressForTests);
        Assert.True(cache.CacheInvalidatedForTests);
    }

    [Fact]
    public async Task Refresh_WhenFireAndForgetRefreshThrows_LeavesRefreshIdle()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        DeviceCacheHelper.InitializeForTests(audio, CreateRuntime(
            runRefreshWorkAsync: _ => throw new InvalidOperationException("refresh-task-faulted")));
        DeviceCacheHelper cache = DeviceCacheHelper.Instance;

        cache.Refresh();

        await cache.WaitForRefreshCompletionForTestsAsync();

        Assert.False(cache.RefreshInProgressForTests);
        Assert.True(cache.WaitForRefreshCompletionForTestsAsync().IsCompletedSuccessfully);
    }

    [Fact]
    public async Task GetPlaybackDevice_WhenSnapshotMissingForFallbackRole_ReturnsInjectedFallbackDevice()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        MMDevice fallbackDevice = CreateTestDevice();
        DeviceCacheHelper.InitializeForTests(audio, CreateRuntime(
            capture: new DeviceCacheRefreshCapture([null, null, null], [null, null, null]),
            fallbackPlaybackDevice: (role, _) => role == Role.Multimedia ? fallbackDevice : null));
        DeviceCacheHelper cache = DeviceCacheHelper.Instance;

        await cache.RefreshAsync();

        MMDevice? result = cache.GetPlaybackDevice(Role.Multimedia);

        Assert.Same(fallbackDevice, result);
    }

    [Fact]
    public async Task GetRecordingDevice_WhenSnapshotMissingForFallbackRole_ReturnsInjectedFallbackDevice()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        MMDevice fallbackDevice = CreateTestDevice();
        DeviceCacheHelper.InitializeForTests(audio, CreateRuntime(
            capture: new DeviceCacheRefreshCapture([null, null, null], [null, null, null]),
            fallbackRecordingDevice: (role, _) => role == Role.Console ? fallbackDevice : null));
        DeviceCacheHelper cache = DeviceCacheHelper.Instance;

        await cache.RefreshAsync();

        MMDevice? result = cache.GetRecordingDevice(Role.Console);

        Assert.Same(fallbackDevice, result);
    }

    [Fact]
    public async Task IsPlaybackMuted_ReturnsInjectedMuteState_WhenPrimaryDeviceAvailable()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        DeviceCacheHelper.InitializeForTests(audio, CreateRuntime(
            capture: new DeviceCacheRefreshCapture(
                [null, new DeviceCacheSnapshotData("playback-a", "Playback A", DeviceState.Active), null],
                [null, null, null]),
            materializeDeviceById: _ => CreateTestDevice(),
            probeMuteState: static (_, _, _) => true));
        DeviceCacheHelper cache = DeviceCacheHelper.Instance;

        await cache.RefreshAsync();

        bool isMuted = cache.IsPlaybackMuted();

        Assert.True(isMuted);
    }

    [Fact]
    public async Task IsPlaybackMuted_ReturnsFalse_WhenProbeReportsUnmuted()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        DeviceCacheHelper.InitializeForTests(audio, CreateRuntime(
            capture: new DeviceCacheRefreshCapture(
                [null, new DeviceCacheSnapshotData("playback-a", "Playback A", DeviceState.Active), null],
                [null, null, null]),
            materializeDeviceById: _ => CreateTestDevice(),
            probeMuteState: static (_, _, _) => false));
        DeviceCacheHelper cache = DeviceCacheHelper.Instance;

        await cache.RefreshAsync();

        bool isMuted = cache.IsPlaybackMuted();

        Assert.False(isMuted);
        Assert.False(cache.CacheInvalidatedForTests);
    }

    [Fact]
    public async Task TryGetPlaybackMuteState_DistinguishesUnmutedFromUnavailable()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        DeviceCacheHelper.InitializeForTests(audio, CreateRuntime(
            capture: new DeviceCacheRefreshCapture(
                [null, new DeviceCacheSnapshotData("playback-a", "Playback A", DeviceState.Active), null],
                [null, null, null]),
            materializeDeviceById: _ => CreateTestDevice(),
            probeMuteState: static (_, _, _) => false));
        DeviceCacheHelper cache = DeviceCacheHelper.Instance;
        await cache.RefreshAsync();

        bool read = cache.TryGetPlaybackMuteState(out bool muted);

        Assert.True(read);
        Assert.False(muted);

        DeviceCacheHelper.DisposeSingleton();
        DeviceCacheHelper.InitializeForTests(audio, CreateRuntime(
            capture: new DeviceCacheRefreshCapture(
                [null, new DeviceCacheSnapshotData("playback-a", "Playback A", DeviceState.Active), null],
                [null, null, null]),
            materializeDeviceById: _ => CreateTestDevice(),
            probeMuteState: static (_, _, _) => null));
        cache = DeviceCacheHelper.Instance;
        await cache.RefreshAsync();

        read = cache.TryGetPlaybackMuteState(out muted);

        Assert.False(read);
        Assert.False(muted);
    }

    [Fact]
    public async Task IsRecordingMuted_InvalidComObject_InvalidateCacheAndReturnsFalse()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        DeviceCacheHelper.InitializeForTests(audio, CreateRuntime(
            capture: new DeviceCacheRefreshCapture(
                [null, null, null],
                [new DeviceCacheSnapshotData("recording-a", "Recording A", DeviceState.Active), null, null]),
            materializeDeviceById: _ => CreateTestDevice(),
            probeMuteState: static (_, _, _) => throw new COMException("stale-device", unchecked((int)0x80010108))));
        DeviceCacheHelper cache = DeviceCacheHelper.Instance;

        await cache.RefreshAsync();

        bool isMuted = cache.IsRecordingMuted();

        Assert.False(isMuted);
        Assert.True(cache.CacheInvalidatedForTests);
    }

    [Fact]
    public async Task IsPlaybackMuted_PropagatesProbeContext()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        string? capturedContext = null;
        DeviceCacheHelper.InitializeForTests(audio, CreateRuntime(
            capture: new DeviceCacheRefreshCapture(
                [null, new DeviceCacheSnapshotData("playback-a", "Playback A", DeviceState.Active), null],
                [null, null, null]),
            materializeDeviceById: _ => CreateTestDevice(),
            probeMuteState: (_, _, context) =>
            {
                capturedContext = context;
                return true;
            }));
        DeviceCacheHelper cache = DeviceCacheHelper.Instance;

        await cache.RefreshAsync();

        bool isMuted = cache.IsPlaybackMuted("show-window:playback");

        Assert.True(isMuted);
        Assert.Equal("show-window:playback", capturedContext);
    }

    [Fact]
    public async Task InvalidateCache_DuringBackgroundRefresh_DoesNotLeaveRefreshMarkedInProgress()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        DeviceCacheHelper cache = InitializePausedRefresh(audio, out TaskCompletionSource resume);

        cache.InvalidateCache();

        using MMDevice? playbackDevice = cache.GetPlaybackDevice(Role.Multimedia);
        Task backgroundRefreshCompletion = cache.WaitForRefreshCompletionForTestsAsync();

        try
        {
            Assert.False(backgroundRefreshCompletion.IsCompleted);
            cache.InvalidateCache();
        }
        finally
        {
            resume.SetResult();
            await backgroundRefreshCompletion.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }

        Assert.False(cache.RefreshInProgressForTests);
    }

    [Fact]
    public async Task WaitForRefreshCompletionForTestsAsync_OnDisposedCache_ReturnsCompletedTask()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());

        DeviceCacheHelper.Initialize(audio);
        DeviceCacheHelper cache = DeviceCacheHelper.Instance;

        DeviceCacheHelper.DisposeSingleton();

        Task completion = cache.WaitForRefreshCompletionForTestsAsync();
        await completion;

        Assert.True(completion.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task DisposeSingleton_DuringInFlightRefresh_CompletesPublishedRefreshTask()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        DeviceCacheHelper cache = InitializePausedRefresh(audio, out TaskCompletionSource resume);

        Task refreshTask = cache.RefreshAsync();
        Task completionTask = cache.WaitForRefreshCompletionForTestsAsync();

        try
        {
            Assert.True(cache.RefreshInProgressForTests);
            Assert.False(completionTask.IsCompleted);
            DeviceCacheHelper.DisposeSingleton();
            await completionTask.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.True(completionTask.IsCompletedSuccessfully);
            Assert.False(cache.RefreshInProgressForTests);
        }
        finally
        {
            resume.SetResult();
            await refreshTask.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public void AccessorsWithoutRefresh_WhenCacheInvalidated_DoNotStartBackgroundRefresh()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());

        DeviceCacheHelper.Initialize(audio);
        DeviceCacheHelper cache = DeviceCacheHelper.Instance;

        cache.InvalidateCache();

        _ = cache.GetPlaybackDeviceIdWithoutRefresh(Role.Multimedia);
        _ = cache.GetPlaybackDeviceNameWithoutRefresh(Role.Multimedia);
        _ = cache.GetRecordingDeviceIdWithoutRefresh(Role.Console);
        _ = cache.GetRecordingDeviceNameWithoutRefresh(Role.Console);

        Assert.True(cache.CacheInvalidatedForTests);
        Assert.False(cache.RefreshInProgressForTests);
        Assert.True(cache.WaitForRefreshCompletionForTestsAsync().IsCompletedSuccessfully);
    }

    [Fact]
    public void WaitForRefreshCompletionForTestsAsync_WithoutActiveRefresh_ReturnsCompletedTask()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());

        DeviceCacheHelper.Initialize(audio);
        DeviceCacheHelper cache = DeviceCacheHelper.Instance;

        Task completion = cache.WaitForRefreshCompletionForTestsAsync();

        Assert.True(completion.IsCompletedSuccessfully);
    }

    [Fact]
    public async Task DisposeSingleton_AfterRefresh_ResetsExpiryTicks()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());

        DeviceCacheHelper.Initialize(audio);
        DeviceCacheHelper cache = DeviceCacheHelper.Instance;

        await cache.RefreshAsync();
        Assert.True(cache.DeviceCacheExpiryTicksForTests > 0);

        DeviceCacheHelper.DisposeSingleton();

        Assert.Equal(0, cache.DeviceCacheExpiryTicksForTests);
    }

    [Fact]
    public void DisposeSingleton_AfterInvalidation_ClearsInvalidationStateAndTicks()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());

        DeviceCacheHelper.Initialize(audio);
        DeviceCacheHelper cache = DeviceCacheHelper.Instance;

        cache.InvalidateCache();
        Assert.True(cache.CacheInvalidatedForTests);
        Assert.True(cache.LastInvalidateTicksForTests > 0);

        DeviceCacheHelper.DisposeSingleton();

        Assert.False(cache.CacheInvalidatedForTests);
        Assert.Equal(0, cache.LastInvalidateTicksForTests);
    }

    [Fact]
    public void InvalidateCache_OnDisposedInstance_DoesNotRestoreInvalidationState()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());

        DeviceCacheHelper.Initialize(audio);
        DeviceCacheHelper cache = DeviceCacheHelper.Instance;

        DeviceCacheHelper.DisposeSingleton();

        cache.InvalidateCache();

        Assert.False(cache.CacheInvalidatedForTests);
        Assert.Equal(0, cache.LastInvalidateTicksForTests);
    }

    [Fact]
    public async Task DisposedInstance_AccessorsReturnNull_AndRefreshIsNoOp()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());

        DeviceCacheHelper.Initialize(audio);
        DeviceCacheHelper cache = DeviceCacheHelper.Instance;

        DeviceCacheHelper.DisposeSingleton();

        cache.InvalidateCache();
        await cache.RefreshAsync();

        Assert.Null(cache.GetPlaybackDeviceIdWithoutRefresh(Role.Multimedia));
        Assert.Null(cache.GetPlaybackDeviceNameWithoutRefresh(Role.Multimedia));
        Assert.Null(cache.GetRecordingDeviceIdWithoutRefresh(Role.Console));
        Assert.Null(cache.GetRecordingDeviceNameWithoutRefresh(Role.Console));
    }

    private static DeviceCacheHelper InitializePausedRefresh(AudioDeviceService audio, out TaskCompletionSource resume)
    {
        // Publish the completion task immediately, but keep the refresh in flight until the test releases it.
        var gate = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        resume = gate;
        DeviceCacheHelper.InitializeForTests(audio, CreateRuntime(
            runRefreshWorkAsync: async work =>
            {
                await gate.Task;
                await work();
            }));
        return DeviceCacheHelper.Instance;
    }

    [Fact]
    public async Task HealthReportsCacheFreshnessWithoutDiscovery_AndFailedRefreshKeepsLastSuccess()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        int captures = 0;
        bool fail = false;
        DeviceCacheHelper.InitializeForTests(audio, CreateRuntime(captureSnapshotsAsync: () =>
        {
            captures++;
            return fail ? Task.FromException<DeviceCacheRefreshCapture>(new IOException("capture unavailable"))
                : Task.FromResult(new DeviceCacheRefreshCapture([null, null, null], [null, null, null]));
        }));
        var cache = DeviceCacheHelper.Instance;
        try
        {
            Assert.Null(cache.CaptureHealth().LastRefreshedUtc);
            Assert.True(cache.CaptureHealth().Stale);
            Assert.Equal(0, captures);
            await cache.RefreshAsync();
            var refreshed = cache.CaptureHealth();
            Assert.NotNull(refreshed.LastRefreshedUtc);
            Assert.False(refreshed.Stale);
            TestPrivateAccess.SetField(cache, "_deviceCacheExpiryTicks", Environment.TickCount64 - 1);
            Assert.True(cache.CaptureHealth().Stale);
            Assert.Equal(refreshed.LastRefreshedUtc, cache.CaptureHealth().LastRefreshedUtc);
            Assert.Equal(1, captures);
            fail = true;
            await cache.RefreshAsync();
            Assert.Equal(refreshed.LastRefreshedUtc, cache.CaptureHealth().LastRefreshedUtc);
            Assert.True(cache.CaptureHealth().Stale);
            Assert.Equal(2, captures);
        }
        finally { DeviceCacheHelper.DisposeSingleton(); }
    }

    private static DeviceCacheHelperRuntime CreateRuntime(
        DeviceCacheRefreshCapture? capture = null,
        Exception? captureException = null,
        Func<string, MMDevice?>? materializeDeviceById = null,
        Func<Role, string, MMDevice?>? fallbackPlaybackDevice = null,
        Func<Role, string, MMDevice?>? fallbackRecordingDevice = null,
        Func<Logger, MMDevice, string, bool?>? probeMuteState = null,
        Func<Func<Task>, Task>? runRefreshWorkAsync = null,
        Func<Task<DeviceCacheRefreshCapture>>? captureSnapshotsAsync = null)
    {
        return new DeviceCacheHelperRuntime
        {
            CaptureSnapshotsAsync = captureSnapshotsAsync ?? (() => captureException != null
                ? Task.FromException<DeviceCacheRefreshCapture>(captureException)
                : Task.FromResult(capture ?? new DeviceCacheRefreshCapture([null, null, null], [null, null, null]))),
            MaterializeDeviceById = materializeDeviceById ?? (_ => null),
            GetFallbackPlaybackDevice = fallbackPlaybackDevice ?? ((_, _) => null),
            GetFallbackRecordingDevice = fallbackRecordingDevice ?? ((_, _) => null),
            ProbeMuteState = probeMuteState ?? ((_, _, _) => null),
            RunRefreshWorkAsync = runRefreshWorkAsync ?? (refreshWork => refreshWork()),
        };
    }

    [Fact]
    public async Task ConcurrentRefreshBurst_CapturesOnceAndDisposalRejectsLatePublication()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        var captureGate = new TaskCompletionSource<DeviceCacheRefreshCapture>(TaskCreationOptions.RunContinuationsAsynchronously);
        int captures = 0;
        DeviceCacheHelper.InitializeForTests(audio, CreateRuntime(captureSnapshotsAsync: () =>
        {
            Interlocked.Increment(ref captures);
            return captureGate.Task;
        }));
        var cache = DeviceCacheHelper.Instance;
        Task[] refreshes = [.. Enumerable.Range(0, 100).Select(_ => cache.RefreshAsync())];
        try
        {
            Assert.Equal(1, captures);
            DeviceCacheHelper.DisposeSingleton();
            captureGate.SetResult(new([null, new("late-output", "Late output", DeviceState.Active), null], [null, null, null]));
            await Task.WhenAll(refreshes).WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.Null(cache.GetPlaybackDeviceIdWithoutRefresh(Role.Multimedia));
            Assert.Equal(0, cache.DeviceCacheExpiryTicksForTests);
            Assert.False(cache.RefreshInProgressForTests);
        }
        finally
        {
            captureGate.TrySetResult(new([null, null, null], [null, null, null]));
            DeviceCacheHelper.DisposeSingleton();
        }
    }

    [Fact]
    public async Task InvalidationAfterFastRefresh_RemainsEffectiveWithinDiagnosticThrottleWindow()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        DeviceCacheHelper.InitializeForTests(audio, CreateRuntime());
        var cache = DeviceCacheHelper.Instance;
        try
        {
            cache.InvalidateCache();
            await cache.RefreshAsync();
            var lastLog = typeof(DeviceCacheHelper).GetField("_lastInvalidateTicks", BindingFlags.Instance | BindingFlags.NonPublic)!;
            lastLog.SetValue(cache, Environment.TickCount64 + 60_000);
            cache.InvalidateCache();
            Assert.True(cache.CacheInvalidatedForTests);
        }
        finally { DeviceCacheHelper.DisposeSingleton(); }
    }

    [Fact]
    public async Task InvalidationDuringCapture_DiscardsObsoleteResultAndNextRefreshRecovers()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        var captureGate = new TaskCompletionSource<DeviceCacheRefreshCapture>(TaskCreationOptions.RunContinuationsAsynchronously);
        int captures = 0;
        DeviceCacheHelper.InitializeForTests(audio, CreateRuntime(captureSnapshotsAsync: () =>
            Interlocked.Increment(ref captures) == 1 ? captureGate.Task : Task.FromResult(
                new DeviceCacheRefreshCapture([null, new("new-output", "New output", DeviceState.Active), null], [null, null, null]))));
        var cache = DeviceCacheHelper.Instance;
        try
        {
            Task refresh = cache.RefreshAsync();
            cache.InvalidateCache();
            captureGate.SetResult(new([null, new("old-output", "Old output", DeviceState.Active), null], [null, null, null]));
            await refresh.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Assert.True(cache.CacheInvalidatedForTests);
            Assert.Null(cache.GetPlaybackDeviceIdWithoutRefresh(Role.Multimedia));
            await cache.RefreshAsync();
            Assert.Equal("new-output", cache.GetPlaybackDeviceIdWithoutRefresh(Role.Multimedia));
            Assert.False(cache.CacheInvalidatedForTests);
        }
        finally
        {
            captureGate.TrySetResult(new([null, null, null], [null, null, null]));
            DeviceCacheHelper.DisposeSingleton();
        }
    }

    [Fact]
    public async Task InvalidatedSnapshot_IsNotMaterializedOnFirstRead()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        int materializations = 0;
        int fallbacks = 0;
        DeviceCacheHelper.InitializeForTests(audio, CreateRuntime(
            capture: new([null, new("old-output", "Old output", DeviceState.Active), null], [null, null, null]),
            materializeDeviceById: _ => { materializations++; return null; },
            fallbackPlaybackDevice: (_, _) => { fallbacks++; return null; }));
        var cache = DeviceCacheHelper.Instance;
        try
        {
            await cache.RefreshAsync();
            cache.InvalidateCache();
            using var device = cache.GetPlaybackDeviceWithoutRefresh(Role.Multimedia);
            Assert.Equal(0, materializations);
            Assert.Equal(1, fallbacks);
            Assert.Null(cache.GetPlaybackDeviceIdWithoutRefresh(Role.Multimedia));
        }
        finally { DeviceCacheHelper.DisposeSingleton(); }
    }

    [Fact]
    public async Task FallbackRead_DoesNotBlockCacheInvalidation()
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var release = new ManualResetEventSlim();
        DeviceCacheHelper.InitializeForTests(audio, CreateRuntime(fallbackPlaybackDevice: (_, _) =>
        {
            entered.TrySetResult();
            release.Wait(TimeSpan.FromSeconds(10));
            return null;
        }));
        var cache = DeviceCacheHelper.Instance;
        Task read = Task.Run(() => { using var device = cache.GetPlaybackDeviceWithoutRefresh(Role.Multimedia); }, TestContext.Current.CancellationToken);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            await Task.Run(cache.InvalidateCache, TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        }
        finally
        {
            release.Set();
            await read;
            DeviceCacheHelper.DisposeSingleton();
        }
    }

    [Theory]
    [InlineData(Role.Console, Role.Multimedia)]
    [InlineData(Role.Communications, Role.Communications)]
    public async Task PrimaryReads_UseConfiguredRolesFromWarmCache(Role outputRole, Role inputRole)
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        List<string> materialized = [];
        DeviceCacheHelper.InitializeForTests(audio, CreateRuntime(
            capture: new(
                [new("out-console", "Console output", DeviceState.Active), new("out-media", "Media output", DeviceState.Active), new("out-comms", "Comms output", DeviceState.Active)],
                [new("in-console", "Console input", DeviceState.Active), new("in-media", "Media input", DeviceState.Active), new("in-comms", "Comms input", DeviceState.Active)]),
            materializeDeviceById: id => { materialized.Add(id); return CreateTestDevice(); }));
        var cache = DeviceCacheHelper.Instance;
        try
        {
            audio.UpdateRoleConfiguration([outputRole.ToString()], [inputRole.ToString()]);
            await cache.RefreshAsync();
            using var output = cache.GetPrimaryPlaybackDevice();
            using var input = cache.GetPrimaryRecordingDevice();
            Assert.Equal(outputRole == Role.Console ? "out-console" : "out-comms", materialized[0]);
            Assert.Equal(inputRole == Role.Multimedia ? "in-media" : "in-comms", materialized[1]);
            Assert.Equal(outputRole == Role.Console ? "Console output" : "Comms output", cache.GetPlaybackDeviceNameWithoutRefresh());
            Assert.Equal(inputRole == Role.Multimedia ? "Media input" : "Comms input", cache.GetRecordingDeviceNameWithoutRefresh());
        }
        finally { DeviceCacheHelper.DisposeSingleton(); }
    }

    [Theory]
    [InlineData(Role.Console)]
    [InlineData(Role.Multimedia)]
    [InlineData(Role.Communications)]
    public void MissingSnapshot_FallbackReceivesExactRequestedRole(Role role)
    {
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        Role? outputRole = null;
        Role? inputRole = null;
        DeviceCacheHelper.InitializeForTests(audio, CreateRuntime(
            fallbackPlaybackDevice: (requested, _) => { outputRole = requested; return null; },
            fallbackRecordingDevice: (requested, _) => { inputRole = requested; return null; }));
        try
        {
            var cache = DeviceCacheHelper.Instance;
            using var output = cache.GetPlaybackDeviceWithoutRefresh(role);
            using var input = cache.GetRecordingDeviceWithoutRefresh(role);
            Assert.Equal(role, outputRole);
            Assert.Equal(role, inputRole);
        }
        finally { DeviceCacheHelper.DisposeSingleton(); }
    }

    private static MMDevice CreateTestDevice()
    {
        return (MMDevice)RuntimeHelpers.GetUninitializedObject(typeof(MMDevice));
    }

    private static int GetPendingAccessDiagnosticsCount(DeviceCacheHelper cache)
    {
        var field = typeof(DeviceCacheHelper).GetField("_pendingAccessDiagnostics", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        var value = field!.GetValue(cache);
        Assert.NotNull(value);
        return ((System.Collections.IDictionary)value!).Count;
    }

    private static int GetPlaybackSnapshotCount(DeviceCacheHelper cache)
    {
        var field = typeof(DeviceCacheHelper).GetField("_cachedPlaybackSnapshots", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(field);
        var snapshots = (Array)field!.GetValue(cache)!;
        int count = 0;
        foreach (object? snapshot in snapshots)
        {
            if (snapshot != null)
            {
                count++;
            }
        }

        return count;
    }
}

