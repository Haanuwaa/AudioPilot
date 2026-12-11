using AudioPilot.Logging;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Services.Bluetooth;

[Collection("RuntimeTuningConfigIsolation")]
public sealed class BluetoothReconnectServiceTests
{
    private static readonly Guid ContainerId = Guid.NewGuid();

    [Theory]
    [InlineData("capture-id", true, true)]
    [InlineData("render-id", false, true)]
    [InlineData("unknown-id", false, false)]
    public async Task Reconnect_SharesReadinessByExactEndpointOrVerifiedContainer(string nextId, bool nextHasContainer, bool shouldShare)
    {
        var source = new FakeBluetoothAssociationEndpointSource();
        source.SnapshotCandidates = [source.CreateCandidate("paired-id", "Fixture Headset", connected: true)];
        bool firstRequest = true;
        var service = new BluetoothReconnectService(Logger.Instance, new FakeBluetoothAudioEndpointReconnectFallback(),
            source, _ => firstRequest || nextHasContainer ? ContainerId : null);
        var coordinator = new BluetoothReconnectCoordinator(service, Logger.Instance);
        var options = new BluetoothReconnectOptions(true, 1, 1000, 0, false);
        CancellationToken token = TestContext.Current.CancellationToken;

        Assert.True((await coordinator.TryReconnectDetailedAsync(
            [new() { Id = "render-id", Name = "Fixture Headset" }], [], BluetoothReconnectDeviceKind.Output,
            options, "first", cancellationToken: token)).ShouldWaitForReadiness);
        firstRequest = false;
        BluetoothReconnectAttemptResult next = await coordinator.TryReconnectDetailedAsync(
            [new() { Id = nextId, Name = "Fixture Headset" }], [],
            nextId == "render-id" ? BluetoothReconnectDeviceKind.Output : BluetoothReconnectDeviceKind.Input,
            options, "next", cancellationToken: token);

        Assert.True(next.ShouldWaitForReadiness);
        Assert.Equal(nextId, next.AcceptedTargetId);
        Assert.Equal(shouldShare ? 0 : 1, next.Attempts);
        Assert.Equal(shouldShare ? 1 : 2, source.PairCalls);
    }

    [Fact]
    public async Task Reconnect_DoesNotRepeatFailedCachedPairingWhenSnapshotReturnsSameEndpoint()
    {
        var source = new FakeBluetoothAssociationEndpointSource();
        source.SnapshotCandidates = [source.CreateCandidate("fixture", "Fixture Headset", connected: true)];
        var service = new BluetoothReconnectService(Logger.Instance, new FakeBluetoothAudioEndpointReconnectFallback(), source, _ => ContainerId);
        CancellationToken token = TestContext.Current.CancellationToken;
        Assert.True(await service.TryReconnectPairedAudioDeviceAsync("Fixture Headset", "endpoint", "warm", "output", token));

        var failed = source.CreateCandidate("fixture", "Fixture Headset", connected: false, pairStatus: "Failed");
        source.CandidateById = failed;
        source.SnapshotCandidates = [failed];
        Assert.False(await service.TryReconnectPairedAudioDeviceAsync("Fixture Headset", "endpoint", "retry", "output", token));
        Assert.Equal(2, source.GetEndpointsCalls);
        Assert.Equal(["fixture", "fixture"], source.PairedEndpointIds);
    }

    [Fact]
    public async Task Reconnect_KnownContainerRejectsCandidateWithoutPhysicalIdentity()
    {
        var source = new FakeBluetoothAssociationEndpointSource();
        source.SnapshotCandidates = [source.CreateCandidate("other", "Fixture Headset", true) with { ContainerId = null }];
        var service = new BluetoothReconnectService(Logger.Instance, new FakeBluetoothAudioEndpointReconnectFallback(), source, _ => ContainerId);
        Assert.False(await service.TryReconnectPairedAudioDeviceAsync("Fixture Headset", "intended-endpoint", "fixture", "output", TestContext.Current.CancellationToken));
        Assert.Empty(source.PairedEndpointIds);
    }

    [Fact]
    public async Task Reconnect_PreservesNativeFailureDetailsInDiagnostics()
    {
        using var log = TestLoggerScope.CreateInMemory("bluetooth-native-failure", LogLevel.Debug);
        var source = new FakeBluetoothAssociationEndpointSource();
        source.SnapshotCandidates = [source.CreateCandidate("fixture", "Fixture Headset", false) with
        {
            TryPairAsync = _ => Task.FromResult(new BluetoothAssociationEndpointPairAttempt(false, "exception", unchecked((int)0x80070005), "UnauthorizedAccessException")),
        }];
        var service = new BluetoothReconnectService(log.Logger, new FakeBluetoothAudioEndpointReconnectFallback(), source, _ => ContainerId);
        Assert.False(await service.TryReconnectPairedAudioDeviceAsync("Fixture Headset", "endpoint", "fixture", "input", TestContext.Current.CancellationToken));
        string text = log.DisposeAndReadLogText();
        Assert.Contains("hresult=0x80070005", text);
        Assert.Contains("exceptionType=UnauthorizedAccessException", text);
        Assert.DoesNotContain("Fixture Headset", text);
    }

    [Theory]
    [InlineData("Paired")]
    [InlineData("AlreadyPaired")]
    public async Task Reconnect_PairStatusSucceedsOnlyAfterConnectionObservation(string status)
    {
        var source = new FakeBluetoothAssociationEndpointSource();
        source.SnapshotCandidates = [source.CreateCandidate("fixture", "Fixture Headset", false, status,
            onPair: () => source.CandidateById = source.CreateCandidate("fixture", "Fixture Headset", false) with { IsConnected = true })];
        var service = new BluetoothReconnectService(Logger.Instance, new FakeBluetoothAudioEndpointReconnectFallback(), source, _ => ContainerId);
        Assert.True(await service.TryReconnectPairedAudioDeviceAsync("Fixture Headset", "endpoint", "fixture", "output", TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task Reconnect_PhysicalIdentityWinsOverDuplicateName_AndNeverFallsBackToOtherDevice(bool succeeds)
    {
        var source = new FakeBluetoothAssociationEndpointSource();
        source.SnapshotCandidates =
        [
            source.CreateCandidate("wrong", "Headset", true) with { ContainerId = Guid.NewGuid() },
            source.CreateCandidate("intended", "Renamed", succeeds)
        ];
        var service = new BluetoothReconnectService(Logger.Instance, new FakeBluetoothAudioEndpointReconnectFallback(), source, _ => ContainerId);
        Assert.Equal(succeeds, await service.TryReconnectPairedAudioDeviceAsync("Headset", "audio-endpoint", "identity", "output", TestContext.Current.CancellationToken));
        Assert.Equal(["intended"], source.PairedEndpointIds);
    }

    [Fact]
    public async Task Reconnect_UnknownIdentityDoesNotReuseNameCacheToResolveNewAmbiguity()
    {
        var source = new FakeBluetoothAssociationEndpointSource();
        var first = source.CreateCandidate("first", "Headset", true) with { ContainerId = null };
        source.SnapshotCandidates = [first];
        var service = new BluetoothReconnectService(Logger.Instance, new FakeBluetoothAudioEndpointReconnectFallback(), source, _ => null);
        Assert.True(await service.TryReconnectPairedAudioDeviceAsync("Headset", "audio-endpoint", "first", "output", TestContext.Current.CancellationToken));
        source.CandidateById = first;
        source.SnapshotCandidates = [first, source.CreateCandidate("second", "Headset", true) with { ContainerId = null, IsConnected = true }];
        Assert.False(await service.TryReconnectPairedAudioDeviceAsync("Headset", "audio-endpoint", "second", "output", TestContext.Current.CancellationToken));
        Assert.Equal(["first"], source.PairedEndpointIds);
    }
    [Fact]
    public async Task Reconnect_DifferentEndpointsWithSameName_DoNotShareRememberedAssociation()
    {
        var source = new FakeBluetoothAssociationEndpointSource();
        var first = source.CreateCandidate("association-a", "Bluetooth Headset", connected: true);
        var second = source.CreateCandidate("association-b", "Bluetooth Headset", connected: true);
        source.SnapshotCandidates = [first];
        var service = new BluetoothReconnectService(Logger.Instance, new FakeBluetoothAudioEndpointReconnectFallback(), source, _ => ContainerId);

        Assert.True(await service.TryReconnectPairedAudioDeviceAsync("Bluetooth Headset", "audio-a", "op-a", "output", TestContext.Current.CancellationToken));
        source.CandidateById = first;
        source.SnapshotCandidates = [second];
        Assert.True(await service.TryReconnectPairedAudioDeviceAsync("Bluetooth Headset", "audio-b", "op-b", "output", TestContext.Current.CancellationToken));

        Assert.Equal(["association-a", "association-b"], source.PairedEndpointIds);
        Assert.Equal(0, source.TryGetByIdCalls);
    }

    [Fact]
    public async Task TryReconnectUsingAudioEndpointControlAsync_ReturnsFalse_WhenDeviceNameIsEmpty()
    {
        var service = new BluetoothReconnectService(Logger.Instance, new FakeBluetoothAudioEndpointReconnectFallback());

        bool result = await service.TryReconnectUsingAudioEndpointControlAsync(string.Empty, "op-1", "output", CancellationToken.None);

        Assert.False(result);
    }

    [Fact]
    public async Task TryReconnectUsingAudioEndpointControlAsync_ReturnsFalse_WhenFallbackThrows()
    {
        var fallback = new FakeBluetoothAudioEndpointReconnectFallback
        {
            ExceptionToThrow = new InvalidOperationException("boom")
        };
        var service = new BluetoothReconnectService(Logger.Instance, fallback);

        bool result = await service.TryReconnectUsingAudioEndpointControlAsync("Headset", "op-1", "output", CancellationToken.None);

        Assert.False(result);
        Assert.Equal(1, fallback.Calls);
    }

    [Fact]
    public async Task TryReconnectUsingAudioEndpointControlAsync_PropagatesCancellation()
    {
        var fallback = new FakeBluetoothAudioEndpointReconnectFallback
        {
            ExceptionToThrow = new OperationCanceledException()
        };
        var service = new BluetoothReconnectService(Logger.Instance, fallback);

        await Assert.ThrowsAsync<OperationCanceledException>(() => service.TryReconnectUsingAudioEndpointControlAsync("Headset", "op-1", "output", CancellationToken.None));
    }

    [Fact]
    public async Task TryReconnectPairedAudioDeviceAsync_ReusesLastSuccessfulAssociationEndpointId()
    {
        var source = new FakeBluetoothAssociationEndpointSource();
        source.SnapshotCandidates =
        [
            source.CreateCandidate("endpoint-1", "Bluetooth Headset", connected: true)
        ];

        var service = new BluetoothReconnectService(Logger.Instance, new FakeBluetoothAudioEndpointReconnectFallback(), source, _ => ContainerId);

        bool first = await service.TryReconnectPairedAudioDeviceAsync("Bluetooth Headset", "op-1", "output", CancellationToken.None);

        source.SnapshotCandidates = [];
        source.CandidateById = source.CreateCandidate("endpoint-1", "Bluetooth Headset", connected: true);

        bool second = await service.TryReconnectPairedAudioDeviceAsync("Bluetooth Headset", "op-2", "output", CancellationToken.None);

        Assert.True(first);
        Assert.True(second);
        Assert.Equal(2, source.PairCalls);
        Assert.Equal(1, source.GetEndpointsCalls);
        Assert.Equal(1, source.TryGetByIdCalls);
    }

    [Fact]
    public async Task TryReconnectPairedAudioDeviceAsync_FallsBackToFuzzyMatching_WhenRememberedAssociationEndpointIdIsUnavailable()
    {
        var source = new FakeBluetoothAssociationEndpointSource();
        source.SnapshotCandidates =
        [
            source.CreateCandidate("endpoint-1", "Bluetooth Headset", connected: true)
        ];

        var service = new BluetoothReconnectService(Logger.Instance, new FakeBluetoothAudioEndpointReconnectFallback(), source, _ => ContainerId);

        bool first = await service.TryReconnectPairedAudioDeviceAsync("Bluetooth Headset", "op-1", "output", CancellationToken.None);

        source.CandidateById = null;
        source.SnapshotCandidates =
        [
            source.CreateCandidate("endpoint-2", "Bluetooth Headset", connected: true)
        ];

        bool second = await service.TryReconnectPairedAudioDeviceAsync("Bluetooth Headset", "op-2", "output", CancellationToken.None);

        Assert.True(first);
        Assert.True(second);
        Assert.Equal(2, source.GetEndpointsCalls);
        Assert.Equal(1, source.TryGetByIdCalls);
        Assert.Equal(2, source.PairCalls);
    }

    [Fact]
    public async Task TryReconnectPairedAudioDeviceAsync_InvalidatesFailedRememberedAssociationEndpointId()
    {
        var source = new FakeBluetoothAssociationEndpointSource();
        source.SnapshotCandidates =
        [
            source.CreateCandidate("endpoint-1", "Bluetooth Headset", connected: true)
        ];

        var service = new BluetoothReconnectService(Logger.Instance, new FakeBluetoothAudioEndpointReconnectFallback(), source, _ => ContainerId);

        bool first = await service.TryReconnectPairedAudioDeviceAsync("Bluetooth Headset", "op-1", "output", CancellationToken.None);

        source.CandidateById = source.CreateCandidate("endpoint-1", "Bluetooth Headset", connected: false, pairStatus: "Failed");
        source.SnapshotCandidates = [];

        bool second = await service.TryReconnectPairedAudioDeviceAsync("Bluetooth Headset", "op-2", "output", CancellationToken.None);

        source.CandidateById = null;
        source.SnapshotCandidates =
        [
            source.CreateCandidate("endpoint-2", "Bluetooth Headset", connected: true)
        ];

        bool third = await service.TryReconnectPairedAudioDeviceAsync("Bluetooth Headset", "op-3", "output", CancellationToken.None);

        Assert.True(first);
        Assert.False(second);
        Assert.True(third);
        Assert.Equal(1, source.TryGetByIdCalls);
        Assert.Equal(3, source.GetEndpointsCalls);
    }

    [Fact]
    public async Task TryReconnectPairedAudioDeviceAsync_RejectsMismatchedRememberedAssociationEndpoint_AndFallsBackToSnapshotOrdering()
    {
        var source = new FakeBluetoothAssociationEndpointSource();
        source.SnapshotCandidates =
        [
            source.CreateCandidate("endpoint-a", "Bluetooth Headset", connected: true)
        ];

        var service = new BluetoothReconnectService(Logger.Instance, new FakeBluetoothAudioEndpointReconnectFallback(), source, _ => ContainerId);

        bool first = await service.TryReconnectPairedAudioDeviceAsync("Bluetooth Headset", "op-1", "output", CancellationToken.None);

        source.CandidateById = source.CreateCandidate("endpoint-a", "Desk Speakers", connected: true);
        source.SnapshotCandidates =
        [
            source.CreateCandidate("endpoint-b", "Bluetooth Headset", connected: true)
        ];

        bool second = await service.TryReconnectPairedAudioDeviceAsync("Bluetooth Headset", "op-2", "output", CancellationToken.None);

        Assert.True(first);
        Assert.True(second);
        Assert.Equal(1, source.TryGetByIdCalls);
        Assert.Equal(2, source.GetEndpointsCalls);
        Assert.Equal(["endpoint-a", "endpoint-b"], source.PairedEndpointIds);
    }

    [Fact]
    public async Task TryReconnectPairedAudioDeviceAsync_RejectsAmbiguousTopRankCandidates()
    {
        var source = new FakeBluetoothAssociationEndpointSource();
        source.SnapshotCandidates =
        [
            source.CreateCandidate("endpoint-1", "Bluetooth Headset Stereo", connected: false),
            source.CreateCandidate("endpoint-2", "Bluetooth Headset Hands-Free AG Audio", connected: true),
        ];

        var service = new BluetoothReconnectService(Logger.Instance, new FakeBluetoothAudioEndpointReconnectFallback(), source, _ => ContainerId);

        bool result = await service.TryReconnectPairedAudioDeviceAsync("Bluetooth Headset", "op-ambiguous", "output", CancellationToken.None);

        Assert.False(result);
        Assert.Equal(0, source.PairCalls);
        Assert.Empty(source.PairedEndpointIds);
    }

    [Fact]
    public async Task TryReconnectPairedAudioDeviceAsync_RejectsAmbiguousSnapshot_WhenRememberedIdentityCannotBeRevalidated()
    {
        var source = new FakeBluetoothAssociationEndpointSource();
        source.SnapshotCandidates =
        [
            source.CreateCandidate("endpoint-2", "Bluetooth Headset Hands-Free AG Audio", connected: true)
        ];

        var service = new BluetoothReconnectService(Logger.Instance, new FakeBluetoothAudioEndpointReconnectFallback(), source, _ => ContainerId);

        bool first = await service.TryReconnectPairedAudioDeviceAsync("Bluetooth Headset", "op-1", "output", CancellationToken.None);

        source.CandidateById = null;
        source.SnapshotCandidates =
        [
            source.CreateCandidate("endpoint-1", "Bluetooth Headset Stereo", connected: false),
            source.CreateCandidate("endpoint-2", "Bluetooth Headset Hands-Free AG Audio", connected: true),
        ];

        bool second = await service.TryReconnectPairedAudioDeviceAsync("Bluetooth Headset", "op-2", "output", CancellationToken.None);

        Assert.True(first);
        Assert.False(second);
        Assert.Equal(["endpoint-2"], source.PairedEndpointIds);
    }

    [Theory]
    [InlineData("WH-1000XM4 Stereo", "WH-1000XM4 Hands-Free AG Audio", true)]
    [InlineData("Galaxy Buds2 Stereo", "Galaxy Buds2", true)]
    [InlineData("AirPods Pro Hands-Free AG Audio", "AirPods Pro Stereo", true)]
    [InlineData("USB DAC", "Bluetooth Headset", false)]
    [InlineData("Speakers (Realtek(R) Audio)", "Galaxy Buds2 Stereo", false)]
    public void ResolveMatchReason_HandlesNormalizedBluetoothVariants(string discoveredName, string expectedName, bool shouldMatch)
    {
        string normalizedExpected = BluetoothReconnectService.NormalizeForMatch(expectedName);
        string reason = BluetoothReconnectService.ResolveMatchReason(discoveredName, expectedName, normalizedExpected);

        if (shouldMatch)
        {
            Assert.False(string.IsNullOrWhiteSpace(reason));
        }
        else
        {
            Assert.True(string.IsNullOrWhiteSpace(reason));
        }
    }

    [Theory]
    [InlineData("WH-1000XM4 Stereo", "wh1000xm4")]
    [InlineData("Galaxy Buds2 Hands-Free AG Audio", "galaxy buds2")]
    [InlineData("AirPods Pro Bluetooth Stereo", "airpods pro")]
    public void NormalizeForMatch_RemovesRoleAndBluetoothNoise(string source, string expected)
    {
        string normalized = BluetoothReconnectService.NormalizeForMatch(source);

        Assert.Equal(expected, normalized);
    }

    [Theory]
    [InlineData("Bluetooth Headset", "bluetooth headset")]
    [InlineData("  Bluetooth Headphones  ", "bluetooth headphones")]
    [InlineData("WH-1000XM4 Stereo", "wh1000xm4")]
    public void ResolveRememberedDeviceKey_FallsBackWhenNormalizationIsEmpty(string source, string expected)
    {
        string key = BluetoothReconnectService.ResolveRememberedDeviceKey(source);

        Assert.Equal(expected, key);
    }

    [Theory]
    [InlineData("AlreadyPaired")]
    [InlineData("Paired")]
    public async Task TryReconnectPairedAudioDeviceAsync_PairStatusAloneDoesNotCountAsReconnectSuccess(string status)
    {
        var source = new FakeBluetoothAssociationEndpointSource();
        source.SnapshotCandidates =
        [
            source.CreateCandidate("endpoint-1", "Bluetooth Headset", pairStatus: status, connected: false)
        ];

        var service = new BluetoothReconnectService(Logger.Instance, new FakeBluetoothAudioEndpointReconnectFallback(), source, _ => ContainerId);

        bool result = await service.TryReconnectPairedAudioDeviceAsync("Bluetooth Headset", "op-already-paired", "output", CancellationToken.None);

        Assert.False(result);
        Assert.Equal(1, source.PairCalls);
        Assert.Equal(["endpoint-1"], source.PairedEndpointIds);
    }

    [Fact]
    public async Task TryReconnectPairedAudioDeviceAsync_LogsTraceWhenRememberedAssociationEndpointIdMissesAndSnapshotFallbackContinues()
    {
        using var loggerScope = new TestLoggerScope(nameof(TryReconnectPairedAudioDeviceAsync_LogsTraceWhenRememberedAssociationEndpointIdMissesAndSnapshotFallbackContinues), "bluetooth-cached-id-miss.log", LogLevel.Trace);

        var source = new FakeBluetoothAssociationEndpointSource();
        source.SnapshotCandidates =
        [
            source.CreateCandidate("endpoint-1", "Bluetooth Headset", connected: true)
        ];

        var service = new BluetoothReconnectService(loggerScope.Logger, new FakeBluetoothAudioEndpointReconnectFallback(), source, _ => ContainerId);

        bool first = await service.TryReconnectPairedAudioDeviceAsync("Bluetooth Headset", "op-1", "output", CancellationToken.None);

        source.CandidateById = null;
        source.SnapshotCandidates =
        [
            source.CreateCandidate("endpoint-2", "Bluetooth Headset", connected: true)
        ];

        bool second = await service.TryReconnectPairedAudioDeviceAsync("Bluetooth Headset", "op-2", "output", CancellationToken.None);

        Assert.True(first);
        Assert.True(second);

        string logText = loggerScope.DisposeAndReadLogText();
        Assert.Contains("reason=cached-id-miss", logText, StringComparison.Ordinal);
        Assert.Contains("action=fallback-snapshot", logText, StringComparison.Ordinal);
        Assert.Contains("opId=op-2", logText, StringComparison.Ordinal);
    }

    [Fact]
    public void LogEndpointSourceDiagnostics_EmitsWatcherCacheTimingFields()
    {
        using var loggerScope = new TestLoggerScope(nameof(BluetoothReconnectServiceTests), "bluetooth-source-diagnostics.log", LogLevel.Debug);

        BluetoothAssociationEndpointSource.LogEndpointSourceDiagnostics(
            loggerScope.Logger,
            opId: "op-source",
            kind: "output",
            mode: "snapshot",
            source: "watcher-cache",
            elapsedMs: 7,
            candidateCount: 2);

        string logText = loggerScope.DisposeAndReadLogText();

        Assert.Contains("bluetooth-reconnect-source | opId=op-source kind=output mode=snapshot source=watcher-cache elapsedMs=7 candidates=2", logText, StringComparison.Ordinal);
    }

    [Fact]
    public void TrySelectBestUniqueMatch_PrefersHigherRankRegardlessOfOrder()
    {
        List<(string Candidate, string MatchReason)> candidates =
        [
            ("candidate-a", "normalized-equal"),
            ("candidate-b", "exact"),
            ("candidate-c", "contains"),
        ];

        bool selected = BluetoothReconnectService.TrySelectBestUniqueMatch(candidates, out (string Candidate, string MatchReason)? best);

        Assert.True(selected);
        Assert.Equal(("candidate-b", "exact"), best);
    }

    [Fact]
    public void TrySelectBestUniqueMatch_ReturnsFalse_WhenTopRankIsAmbiguous()
    {
        List<(string Candidate, string MatchReason)> candidates =
        [
            ("candidate-a", "contains"),
            ("candidate-b", "contains"),
            ("candidate-c", "normalized-equal"),
        ];

        bool selected = BluetoothReconnectService.TrySelectBestUniqueMatch(candidates, out (string Candidate, string MatchReason)? best);

        Assert.False(selected);
        Assert.Null(best);
    }

    [Fact]
    public void OrderCandidatesByMatchPriority_PrefersHigherRankAndPreservesSourceOrderForTies()
    {
        List<(string Candidate, string MatchReason)> candidates =
        [
            ("candidate-a", "contains"),
            ("candidate-b", "exact"),
            ("candidate-c", "contains"),
        ];

        List<(string Candidate, string MatchReason)> ordered = BluetoothReconnectService.OrderCandidatesByMatchPriority(candidates);

        Assert.Equal(
            [
                ("candidate-b", "exact"),
                ("candidate-a", "contains"),
                ("candidate-c", "contains"),
            ],
            ordered);
    }

    [Theory]
    [InlineData("exact", true)]
    [InlineData("contains", true)]
    [InlineData("normalized-equal", true)]
    [InlineData("normalized-contains", false)]
    [InlineData("", false)]
    public void ShouldReuseRememberedAssociationEndpoint_AllowsOnlyStrongMatches(string matchReason, bool expected)
    {
        bool reusable = BluetoothReconnectService.ShouldReuseRememberedAssociationEndpoint(matchReason);

        Assert.Equal(expected, reusable);
    }

    private sealed class FakeBluetoothAudioEndpointReconnectFallback : IBluetoothAudioEndpointReconnectFallback
    {
        public int Calls { get; private set; }
        public Exception? ExceptionToThrow { get; set; }
        public bool Result { get; set; }

        public Task<bool> TryReconnectAsync(string deviceName, string opId, string kind, CancellationToken cancellationToken)
        {
            Calls++;
            if (ExceptionToThrow != null)
            {
                return Task.FromException<bool>(ExceptionToThrow);
            }

            return Task.FromResult(Result);
        }
    }

    private sealed class FakeBluetoothAssociationEndpointSource : IBluetoothAssociationEndpointSource
    {
        public IReadOnlyList<BluetoothAssociationEndpointCandidate> SnapshotCandidates { get; set; } = [];
        public BluetoothAssociationEndpointCandidate? CandidateById { get; set; }
        public int GetEndpointsCalls { get; private set; }
        public int TryGetByIdCalls { get; private set; }
        public int PairCalls { get; private set; }
        public List<string> PairedEndpointIds { get; } = [];

        public Task<IReadOnlyList<BluetoothAssociationEndpointCandidate>> GetAssociationEndpointsAsync(string opId, string kind, CancellationToken cancellationToken)
        {
            GetEndpointsCalls++;
            return Task.FromResult(SnapshotCandidates);
        }

        public Task<BluetoothAssociationEndpointCandidate?> TryGetAssociationEndpointByIdAsync(string endpointId, string opId, string kind, CancellationToken cancellationToken)
        {
            TryGetByIdCalls++;
            if (CandidateById != null && CandidateById.Id.Equals(endpointId, StringComparison.OrdinalIgnoreCase))
            {
                return Task.FromResult<BluetoothAssociationEndpointCandidate?>(CandidateById);
            }

            return Task.FromResult<BluetoothAssociationEndpointCandidate?>(null);
        }

        public BluetoothAssociationEndpointCandidate CreateCandidate(string id, string name, bool connected, string pairStatus = "Paired", Action? onPair = null)
        {
            return new BluetoothAssociationEndpointCandidate(
                id,
                name,
                IsPaired: true,
                IsConnected: false,
                TryPairAsync: _ =>
                {
                    PairCalls++;
                    PairedEndpointIds.Add(id);
                    onPair?.Invoke();
                    return Task.FromResult(new BluetoothAssociationEndpointPairAttempt(connected, pairStatus));
                }, ContainerId: ContainerId);
        }
    }

    [Fact]
    public void TryResolveDualModeSameContainerCandidate_PrefersClassicOverBle()
    {
        Guid sharedContainer = Guid.NewGuid();
        static Task<BluetoothAssociationEndpointPairAttempt> NoOpPair(CancellationToken _) =>
            Task.FromResult(new BluetoothAssociationEndpointPairAttempt(false, "noop"));

        var classic = new BluetoothAssociationEndpointCandidate(
            "Bluetooth#Bluetooth00:11:22:33:44:55-aa:bb:cc:dd:ee:ff",
            "WH-1000XM5",
            IsPaired: true,
            IsConnected: false,
            NoOpPair,
            sharedContainer);
        var ble = new BluetoothAssociationEndpointCandidate(
            "BluetoothLE#BluetoothLE00:11:22:33:44:55-aa:bb:cc:dd:ee:ff",
            "WH-1000XM5",
            IsPaired: true,
            IsConnected: false,
            NoOpPair,
            sharedContainer);
        var otherClassic = new BluetoothAssociationEndpointCandidate(
            "Bluetooth#Bluetooth00:11:22:33:44:55-11:22:33:44:55:66",
            "WH-1000XM5",
            IsPaired: true,
            IsConnected: false,
            NoOpPair,
            Guid.NewGuid());

        Assert.True(BluetoothReconnectService.TryResolveDualModeSameContainerCandidate(
            [(ble, "container"), (classic, "container")],
            topRankCount: 2,
            out var resolved));
        Assert.Equal(classic, resolved.Candidate);

        Assert.False(BluetoothReconnectService.TryResolveDualModeSameContainerCandidate(
            [(classic, "name"), (otherClassic, "name")],
            topRankCount: 2,
            out _));

        var emptyGuidClassic = classic with { ContainerId = Guid.Empty };
        var emptyGuidBle = ble with { ContainerId = Guid.Empty };
        Assert.False(BluetoothReconnectService.TryResolveDualModeSameContainerCandidate(
            [(emptyGuidBle, "container"), (emptyGuidClassic, "container")],
            topRankCount: 2,
            out _));

        var blankIdCandidate = classic with { Id = "   " };
        Assert.False(BluetoothReconnectService.TryResolveDualModeSameContainerCandidate(
            [(ble, "container"), (blankIdCandidate, "container")],
            topRankCount: 2,
            out _));
    }
}
