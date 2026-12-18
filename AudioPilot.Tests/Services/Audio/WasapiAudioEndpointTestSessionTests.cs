using AudioPilot.Services.Audio.Testing;
using AudioPilot.Tests.Helpers;
using NAudio.CoreAudioApi;
using NAudio.Wave;

namespace AudioPilot.Tests.Services.Audio;

public sealed class WasapiAudioEndpointTestSessionTests
{
    private static readonly AudioEndpointReference Output = new("output", "Output");
    private static readonly AudioEndpointReference Input = new("input", "Input");

    [Fact]
    public async Task FailedMonitorSwitch_StopsOldPlaybackWithoutStoppingCapture()
    {
        using var logger = TestLoggerScope.CreateInMemory("monitor-switch.log");
        var first = new FakePlayer();
        var factory = new FakeMonitorFactory();
        factory.Results.Enqueue(new(first, null, null));
        await using var session = new WasapiInputTestSession(
            Input, null, new FakeDisposable(), new FakeDisposable(), new FakeRecorder(), factory, logger.Logger);
        await session.ConfigureMonitoringAsync(true, Output, 0.5f, TestContext.Current.CancellationToken);
        factory.Failure = new InvalidOperationException("Output unavailable");
        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            session.ConfigureMonitoringAsync(true, new("other", "Other"), 0.5f, TestContext.Current.CancellationToken));
        Assert.False(session.MonitoringEnabled);
        Assert.False(session.Completion.IsCompleted);
        Assert.Equal(1, first.DisposeCount);
        Assert.Equal(0, first.SubscriberCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task MonitorPlaybackFailure_CompletesInputTestIncludingDuringStart(bool duringStart)
    {
        using var logger = TestLoggerScope.CreateInMemory("monitor-stopped.log");
        var failure = new InvalidOperationException("render device lost");
        var player = new FakePlayer { StopDuringPlay = duringStart ? failure : null };
        var factory = new FakeMonitorFactory();
        factory.Results.Enqueue(new AudioTestMonitorPlaybackResources(player, null, null));
        await using var session = new WasapiInputTestSession(
            Input, null, new FakeDisposable(), new FakeDisposable(), new FakeRecorder(), factory, logger.Logger);

        await session.ConfigureMonitoringAsync(true, Output, 0.5f, TestContext.Current.CancellationToken);
        if (!duringStart) player.RaiseStopped(failure);

        AudioEndpointTestException exception = await Assert.ThrowsAsync<AudioEndpointTestException>(
            () => session.Completion.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
        Assert.Same(failure, exception.InnerException);
        Assert.Contains("monitoring stopped", exception.Message);
    }

    [Fact]
    public async Task MonitorStartFailure_CompletesInputTestAndReleasesResources()
    {
        using var logger = TestLoggerScope.CreateInMemory("monitor-start.log");
        var player = new FakePlayer { PlayFailure = new InvalidOperationException("start failed") };
        var device = new FakeDisposable();
        var factory = new FakeMonitorFactory();
        factory.Results.Enqueue(new AudioTestMonitorPlaybackResources(player, null, device));
        var session = new WasapiInputTestSession(
            Input, null, new FakeDisposable(), new FakeDisposable(), new FakeRecorder(), factory, logger.Logger);

        await Assert.ThrowsAsync<InvalidOperationException>(() =>
            session.ConfigureMonitoringAsync(true, Output, 0.5f, TestContext.Current.CancellationToken));
        await Assert.ThrowsAsync<AudioEndpointTestException>(() => session.Completion);
        await session.DisposeAsync();

        Assert.Equal(1, player.DisposeCount);
        Assert.Equal(1, device.DisposeCount);
    }

    [Fact]
    public async Task ReplacedOrDisabledMonitor_LateStoppedCallbackDoesNotStopCapture()
    {
        using var logger = TestLoggerScope.CreateInMemory("monitor-stale-stop.log");
        var first = new FakePlayer();
        var second = new FakePlayer();
        var factory = new FakeMonitorFactory();
        factory.Results.Enqueue(new AudioTestMonitorPlaybackResources(first, null, null));
        factory.Results.Enqueue(new AudioTestMonitorPlaybackResources(second, null, null));
        await using var session = new WasapiInputTestSession(
            Input, null, new FakeDisposable(), new FakeDisposable(), new FakeRecorder(), factory, logger.Logger);

        await session.ConfigureMonitoringAsync(true, Output, 0.5f, TestContext.Current.CancellationToken);
        Action firstStopped = first.CaptureStoppedCallback();
        await session.ConfigureMonitoringAsync(true, new("other", "Other"), 0.5f, TestContext.Current.CancellationToken);
        firstStopped();
        Action secondStopped = second.CaptureStoppedCallback();
        await session.ConfigureMonitoringAsync(false, null, 0.5f, TestContext.Current.CancellationToken);
        secondStopped();

        Assert.False(session.Completion.IsCompleted);
        Assert.False(session.MonitoringEnabled);
        Assert.Equal(0, first.SubscriberCount);
        Assert.Equal(0, second.SubscriberCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Start_RecordsLowLatencyFallbackReason(bool input)
    {
        using var logger = TestLoggerScope.CreateFileBacked("wasapi-latency", "fallback.log");
        const string reason = "IAudioClient3 is not supported";
        if (input)
        {
            var recorder = new FakeRecorder { LowLatencyUnavailableReason = reason };
            await using var session = new WasapiInputTestSession(
                Input, null, new FakeDisposable(), new FakeDisposable(), recorder, new FakeMonitorFactory(), logger.Logger);
            session.Start();
        }
        else
        {
            var player = new FakePlayer { LowLatencyUnavailableReason = reason };
            await using var session = new WasapiOutputTestSession(
                Output, new FakeDisposable(), new FakeDisposable(), player, logger.Logger);
            session.Start();
        }

        string log = logger.DisposeAndReadLogText();
        Assert.Contains(input ? "input-test-stream-started" : "output-test-stream-started", log);
        Assert.Contains("lowLatency=False", log);
        Assert.Contains($"lowLatencyUnavailableReason={reason}", log);
    }

    [Fact]
    public async Task SilentCapturePacket_ProducesSilenceInMonitorDespiteNonzeroPacketData()
    {
        using var logger = TestLoggerScope.CreateInMemory("silent-capture.log");
        var recorder = new FakeRecorder();
        var factory = new FakeMonitorFactory();
        factory.Results.Enqueue(new AudioTestMonitorPlaybackResources(new FakePlayer(), null, null));
        await using var session = new WasapiInputTestSession(
            Input, null, new FakeDisposable(), new FakeDisposable(), recorder, factory, logger.Logger);
        await session.ConfigureMonitoringAsync(true, Output, 0.5f, TestContext.Current.CancellationToken);

        byte[] packet = [.. Enumerable.Repeat((byte)0x7F, 1024)];
        recorder.RaiseData(packet, AudioClientBufferFlags.Silent);
        byte[] playback = new byte[packet.Length];
        Assert.Equal(playback.Length, factory.Source!.Read(playback));

        Assert.All(playback, value => Assert.Equal(0, value));
        Assert.Equal(0, session.ReadLevel().LevelPercent);
        Assert.False(session.Completion.IsCompleted);
    }

    [Fact]
    public async Task OutputStartFailure_DisposesEveryOwnedResourceAndPreservesStartFailure()
    {
        using var logger = TestLoggerScope.CreateInMemory("output-start-failure.log");
        var player = new FakePlayer { PlayFailure = new InvalidOperationException("start failed") };
        var device = new FakeDisposable();
        var enumerator = new FakeDisposable { Failure = new InvalidOperationException("enumerator dispose") };
        var session = new WasapiOutputTestSession(Output, enumerator, device, player, logger.Logger);

        InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            AudioEndpointTestResourceDisposer.StartOrDisposeAsync(
                session,
                session.Start,
                static _ => { }));

        Assert.Equal("start failed", failure.Message);
        Assert.Equal(1, player.DisposeCount);
        Assert.Equal(1, device.DisposeCount);
        Assert.Equal(1, enumerator.DisposeCount);
    }

    [Fact]
    public async Task OutputDisposeFailure_DoesNotSkipDeviceOrEnumeratorCleanup()
    {
        using var logger = TestLoggerScope.CreateInMemory("output-dispose-failure.log");
        var player = new FakePlayer { DisposeFailure = new InvalidOperationException("player dispose") };
        var device = new FakeDisposable { Failure = new InvalidOperationException("device dispose") };
        var enumerator = new FakeDisposable { Failure = new InvalidOperationException("enumerator dispose") };
        var session = new WasapiOutputTestSession(Output, enumerator, device, player, logger.Logger);

        await Assert.ThrowsAnyAsync<Exception>(async () => await session.DisposeAsync());

        Assert.Equal(1, player.DisposeCount);
        Assert.Equal(1, device.DisposeCount);
        Assert.Equal(1, enumerator.DisposeCount);
    }

    [Fact]
    public async Task InputStartFailure_DisposesRecorderDeviceEnumeratorAndGate()
    {
        using var logger = TestLoggerScope.CreateInMemory("input-start-failure.log");
        var recorder = new FakeRecorder { StartFailure = new InvalidOperationException("capture start") };
        var device = new FakeDisposable();
        var enumerator = new FakeDisposable();
        var session = new WasapiInputTestSession(
            Input,
            null,
            enumerator,
            device,
            recorder,
            new FakeMonitorFactory(),
            logger.Logger);

        InvalidOperationException failure = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            AudioEndpointTestResourceDisposer.StartOrDisposeAsync(
                session,
                session.Start,
                static _ => { }));

        Assert.Equal("capture start", failure.Message);
        Assert.Equal(1, recorder.DisposeCount);
        Assert.Equal(1, device.DisposeCount);
        Assert.Equal(1, enumerator.DisposeCount);
    }

    [Fact]
    public async Task InputDisposeFailures_DoNotSkipAnyCaptureOrMonitorResource()
    {
        using var logger = TestLoggerScope.CreateInMemory("input-dispose-failures.log");
        var recorder = new FakeRecorder { DisposeFailure = new InvalidOperationException("recorder dispose") };
        var captureDevice = new FakeDisposable { Failure = new InvalidOperationException("capture device dispose") };
        var captureEnumerator = new FakeDisposable { Failure = new InvalidOperationException("capture enumerator dispose") };
        var monitorPlayer = new FakePlayer { DisposeFailure = new InvalidOperationException("monitor player dispose") };
        var monitorDevice = new FakeDisposable { Failure = new InvalidOperationException("monitor device dispose") };
        var monitorEnumerator = new FakeDisposable { Failure = new InvalidOperationException("monitor enumerator dispose") };
        var monitorFactory = new FakeMonitorFactory();
        monitorFactory.Results.Enqueue(new AudioTestMonitorPlaybackResources(monitorPlayer, monitorEnumerator, monitorDevice));
        var session = new WasapiInputTestSession(
            Input,
            null,
            captureEnumerator,
            captureDevice,
            recorder,
            monitorFactory,
            logger.Logger);
        await session.ConfigureMonitoringAsync(true, Output, 0.5f, TestContext.Current.CancellationToken);

        await Assert.ThrowsAnyAsync<Exception>(async () => await session.DisposeAsync());

        Assert.Equal(1, monitorPlayer.DisposeCount);
        Assert.Equal(1, monitorDevice.DisposeCount);
        Assert.Equal(1, monitorEnumerator.DisposeCount);
        Assert.Equal(1, recorder.DisposeCount);
        Assert.Equal(1, captureDevice.DisposeCount);
        Assert.Equal(1, captureEnumerator.DisposeCount);
    }

    [Fact]
    public async Task MonitorReplacementCleanupFailure_StillDisposesAllOldResourcesAndKeepsNewMonitorOwned()
    {
        using var logger = TestLoggerScope.CreateInMemory("monitor-replacement-failure.log");
        var firstPlayer = new FakePlayer { DisposeFailure = new InvalidOperationException("old player dispose") };
        var firstDevice = new FakeDisposable { Failure = new InvalidOperationException("old device dispose") };
        var firstEnumerator = new FakeDisposable();
        var secondPlayer = new FakePlayer();
        var secondDevice = new FakeDisposable();
        var secondEnumerator = new FakeDisposable();
        var monitorFactory = new FakeMonitorFactory();
        monitorFactory.Results.Enqueue(new AudioTestMonitorPlaybackResources(firstPlayer, firstEnumerator, firstDevice));
        monitorFactory.Results.Enqueue(new AudioTestMonitorPlaybackResources(secondPlayer, secondEnumerator, secondDevice));
        var session = new WasapiInputTestSession(
            Input,
            null,
            new FakeDisposable(),
            new FakeDisposable(),
            new FakeRecorder(),
            monitorFactory,
            logger.Logger);
        await session.ConfigureMonitoringAsync(true, Output, 0.5f, TestContext.Current.CancellationToken);

        await Assert.ThrowsAnyAsync<Exception>(() => session.ConfigureMonitoringAsync(
            true,
            new AudioEndpointReference("output-2", "Output 2"),
            0.6f,
            TestContext.Current.CancellationToken));

        Assert.Equal(1, firstPlayer.DisposeCount);
        Assert.Equal(1, firstDevice.DisposeCount);
        Assert.Equal(1, firstEnumerator.DisposeCount);
        Assert.True(session.MonitoringEnabled);
        Assert.Equal("output-2", session.MonitorEndpoint?.Id);

        await session.DisposeAsync();
        Assert.Equal(1, secondPlayer.DisposeCount);
        Assert.Equal(1, secondDevice.DisposeCount);
        Assert.Equal(1, secondEnumerator.DisposeCount);
    }

    [Fact]
    public async Task CancelDuringOldMonitorCleanup_DoesNotStartReplacement()
    {
        using var logger = TestLoggerScope.CreateInMemory("monitor-replacement-canceled.log");
        var cleanupStarted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var releaseCleanup = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var oldPlayer = new FakePlayer { BeforeDispose = () => { cleanupStarted.TrySetResult(); return releaseCleanup.Task; } };
        var replacement = new FakePlayer();
        var replacementDevice = new FakeDisposable();
        var replacementEnumerator = new FakeDisposable();
        var factory = new FakeMonitorFactory();
        factory.Results.Enqueue(new AudioTestMonitorPlaybackResources(oldPlayer, null, null));
        factory.Results.Enqueue(new AudioTestMonitorPlaybackResources(replacement, replacementEnumerator, replacementDevice));
        await using var session = new WasapiInputTestSession(Input, null, new FakeDisposable(), new FakeDisposable(),
            new FakeRecorder(), factory, logger.Logger);
        await session.ConfigureMonitoringAsync(true, Output, 0.5f, TestContext.Current.CancellationToken);

        using var cancellation = new CancellationTokenSource();
        Task change = session.ConfigureMonitoringAsync(true, new("output-2", "Output 2"), 0.5f, cancellation.Token);
        try
        {
            await cleanupStarted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            cancellation.Cancel();
        }
        finally { releaseCleanup.TrySetResult(); }

        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => change);
        Assert.Equal(0, replacement.PlayCount);
        Assert.Equal(1, replacement.DisposeCount);
        Assert.Equal(1, replacementDevice.DisposeCount);
        Assert.Equal(1, replacementEnumerator.DisposeCount);
        Assert.False(session.MonitoringEnabled);
        Assert.False(session.Completion.IsCompleted);
    }

    [Fact]
    public async Task RepeatedMonitorReconfiguration_DisposesEveryReplacedResourceExactlyOnce()
    {
        using var logger = TestLoggerScope.CreateInMemory("monitor-reconfiguration.log");
        var monitorFactory = new FakeMonitorFactory();
        var resources = Enumerable.Range(0, 20)
            .Select(_ => new AudioTestMonitorPlaybackResources(
                new FakePlayer(),
                new FakeDisposable(),
                new FakeDisposable()))
            .ToArray();
        foreach (AudioTestMonitorPlaybackResources resource in resources)
        {
            monitorFactory.Results.Enqueue(resource);
        }

        var session = new WasapiInputTestSession(
            Input,
            null,
            new FakeDisposable(),
            new FakeDisposable(),
            new FakeRecorder(),
            monitorFactory,
            logger.Logger);

        for (int index = 0; index < resources.Length; index++)
        {
            await session.ConfigureMonitoringAsync(
                true,
                new AudioEndpointReference($"monitor-{index}", $"Monitor {index}"),
                0.5f,
                TestContext.Current.CancellationToken);
        }

        await session.ConfigureMonitoringAsync(false, null, 0.5f, TestContext.Current.CancellationToken);
        await session.DisposeAsync();
        await session.DisposeAsync();

        foreach (AudioTestMonitorPlaybackResources resource in resources)
        {
            Assert.Equal(1, Assert.IsType<FakePlayer>(resource.Player).DisposeCount);
            Assert.Equal(1, Assert.IsType<FakeDisposable>(resource.Device).DisposeCount);
            Assert.Equal(1, Assert.IsType<FakeDisposable>(resource.Enumerator).DisposeCount);
        }
    }

    private sealed class FakePlayer : IAudioTestPlayerAdapter
    {
        private EventHandler<StoppedEventArgs>? _playbackStopped;

        public event EventHandler<StoppedEventArgs>? PlaybackStopped
        {
            add => _playbackStopped += value;
            remove => _playbackStopped -= value;
        }

        public bool LowLatencyActive { get; init; }
        public string? LowLatencyUnavailableReason { get; init; }
        public int LatencyMilliseconds { get; init; } = 50;
        public float Volume { get; set; }
        public Exception? PlayFailure { get; init; }
        public Exception? StopDuringPlay { get; init; }
        public int SubscriberCount => _playbackStopped?.GetInvocationList().Length ?? 0;
        public void RaiseStopped(Exception? exception) => _playbackStopped?.Invoke(this, new StoppedEventArgs(exception));
        public Action CaptureStoppedCallback()
        {
            EventHandler<StoppedEventArgs>? callback = _playbackStopped;
            return () => callback?.Invoke(this, new StoppedEventArgs(new InvalidOperationException("late stop")));
        }
        public Exception? DisposeFailure { get; init; }
        public Func<Task>? BeforeDispose { get; init; }
        public int PlayCount { get; private set; }
        public int DisposeCount { get; private set; }
        public void Init(IWaveProvider source) { }
        public void Play()
        {
            PlayCount++;
            if (PlayFailure != null) throw PlayFailure;
            if (StopDuringPlay != null) RaiseStopped(StopDuringPlay);
        }
        public async ValueTask DisposeAsync()
        {
            DisposeCount++;
            if (BeforeDispose != null) await BeforeDispose();
            if (DisposeFailure != null) throw DisposeFailure;
        }
    }

    private sealed class FakeRecorder : IAudioTestRecorderAdapter
    {
        private CaptureDataAvailableHandler? _dataAvailable;
        private EventHandler<StoppedEventArgs>? _recordingStopped;

        public event CaptureDataAvailableHandler? DataAvailable
        {
            add => _dataAvailable += value;
            remove => _dataAvailable -= value;
        }

        public event EventHandler<StoppedEventArgs>? RecordingStopped
        {
            add => _recordingStopped += value;
            remove => _recordingStopped -= value;
        }

        public WaveFormat WaveFormat { get; } = new WaveFormat(48_000, 16, 1);
        public bool LowLatencyActive { get; init; }
        public string? LowLatencyUnavailableReason { get; init; }
        public int LatencyMilliseconds { get; init; } = 50;
        public Exception? StartFailure { get; init; }
        public Exception? DisposeFailure { get; init; }
        public int DisposeCount { get; private set; }
        public void StartRecording()
        {
            if (StartFailure != null) throw StartFailure;
        }
        public void RaiseData(byte[] data, AudioClientBufferFlags flags = AudioClientBufferFlags.None) => _dataAvailable?.Invoke(data, flags, 0, 0);
        public ValueTask DisposeAsync()
        {
            DisposeCount++;
            return DisposeFailure == null ? ValueTask.CompletedTask : ValueTask.FromException(DisposeFailure);
        }
    }

    private sealed class FakeMonitorFactory : IAudioTestMonitorPlayerFactory
    {
        public Exception? Failure { get; set; }
        public Queue<AudioTestMonitorPlaybackResources> Results { get; } = [];
        public IWaveProvider? Source { get; private set; }

        public Task<AudioTestMonitorPlaybackResources> CreateAsync(
            AudioEndpointReference? monitorEndpoint,
            IWaveProvider source,
            float volume,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (Failure != null) throw Failure;
            Source = source;
            AudioTestMonitorPlaybackResources resources = Results.Dequeue();
            resources.Player.Volume = volume;
            return Task.FromResult(resources);
        }
    }

    private sealed class FakeDisposable : IDisposable
    {
        public Exception? Failure { get; init; }
        public int DisposeCount { get; private set; }
        public void Dispose()
        {
            DisposeCount++;
            if (Failure != null) throw Failure;
        }
    }
}
