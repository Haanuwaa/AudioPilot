using System.Collections.Concurrent;
using System.Reflection;
using System.Windows.Threading;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using AudioPilot.ViewModels;
using NAudio.CoreAudioApi;

namespace AudioPilot.Tests.ViewModels;

public sealed class MixerViewModelChurnTests
{
    [Fact]
    public Task ProcessLookupKeepsFullWidthIdsAndRejectsReplacedRows() => SharedStaDispatcherHost.RunAsync(async () =>
    {
        using var fixture = new MixerTestFixture();
        var mixer = fixture.Mixer;
        var row = new AudioSessionItem("Original", 50, false, false, processId: uint.MaxValue);
        var replacement = new AudioSessionItem("Replacement", 50, false, false, processId: uint.MaxValue);
        const string key = "pid:4294967295";
        var token = TestContext.Current.CancellationToken;
        Assert.True(await mixer.ApplyRefreshResultsAsync(0, null, [(key, row)], null, token));
        Assert.True(mixer.IsCurrentInteractionRow(row));
        Assert.True(await mixer.ApplyRefreshResultsAsync(0, [key], [(key, replacement)], null, token,
            [new AudioSessionSnapshot("Renamed", 50, "Output", "app", null, uint.MaxValue)]));
        Assert.False(mixer.IsCurrentInteractionRow(row));
        Assert.True(mixer.IsCurrentInteractionRow(replacement));
        Assert.Equal("Renamed", replacement.DisplayName);
    });

    [Theory]
    [InlineData(32, true)]
    [InlineData(33, false)]
    public Task MainMixerRetentionIsBoundedAndExpires(int count, bool retained) => SharedStaDispatcherHost.RunAsync(async () =>
    {
        using var fixture = new MixerTestFixture(AudioMixerMode.Output);
        MixerViewModel mixer = fixture.Mixer;
        var rows = Enumerable.Range(1, count).Select(i => ($"pid:{i}", new AudioSessionItem($"App {i}", 50, false, false, processId: (uint)i))).ToList();
        Assert.True(await mixer.ApplyRefreshResultsAsync(0, null, rows, null, TestContext.Current.CancellationToken));
        mixer.TrimIdleState(keepRows: true);
        Assert.Equal(retained, mixer.HasParkedRows);
        Assert.Equal(retained ? count : 0, mixer.Sessions.Count);
        mixer.DiscardParkedRows();
        Assert.Empty(mixer.Sessions);
        Assert.False(mixer.HasParkedRows);
    });

    [StressFact]
    [Trait("Category", "Stress")]
    public async Task RepeatedCreationRefreshAndIdleTrim_ReportsResources()
    {
        await SharedStaDispatcherHost.RunAsync(async () =>
        {
            var performance = new ScenarioPerformanceRecorder("mixer-lifecycle");
            for (int cycle = 0; cycle < 160; cycle++)
            {
                long started = System.Diagnostics.Stopwatch.GetTimestamp();
                using var mixerFixture = new MixerTestFixture(cycle % 2 == 0 ? AudioMixerMode.Output : AudioMixerMode.Input);
                MixerViewModel mixer = mixerFixture.Mixer;
                try
                {
                    var rows = Enumerable.Range(0, 24).Select(index => ($"pid:{index + 100}", new AudioSessionItem($"App {index}", 50, false, false, processId: (uint)(index + 100)))).ToList();
                    Assert.True(await mixer.ApplyRefreshResultsAsync(0, null, rows, null, TestContext.Current.CancellationToken));
                    Assert.Equal(24, mixer.Sessions.Count);
                    mixer.TrimIdleState();
                    Assert.Empty(mixer.Sessions);
                }
                finally { mixer.Cleanup(); }
                performance.Record(started);
            }
            performance.WriteReport();
        });
    }

    [Fact]
    public void EditSnapshotReuse_ClearsRowReferences_AndCapturesNewRevisions()
    {
        using var mixerFixture = new MixerTestFixture();
        MixerViewModel mixer = mixerFixture.Mixer;
        var item = new AudioSessionItem("Application", 50, false, false, processId: 42);
        var rows = TestPrivateAccess.GetField<ConcurrentDictionary<string, AudioSessionItem>>(mixer, "_sessionsById");
        rows["pid:42"] = item;
        var capture = typeof(MixerViewModel).GetMethod("CaptureRowEditStates", BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<Func<Dictionary<string, MixerViewModel.MixerRowEditState>>>(mixer);
        var first = capture();
        long revision = first["pid:42"].VolumeRevision;
        TestPrivateAccess.InvokeNonPublic(mixer, "ReturnRowEditStates", first, 0);
        Assert.Empty(first);
        item.Volume = 75;
        item.BeginVolumeEdit(item.VolumeEditRevision);
        var next = capture();

        Assert.Same(first, next);
        Assert.True(next["pid:42"].VolumeRevision > revision);
        Assert.True(next["pid:42"].VolumeWasPending);
        Assert.Same(item, next["pid:42"].Item);
    }

    [Fact]
    public void EditSnapshotReuse_DoesNotShareInFlightSnapshots_OrRetainMoreThanOne()
    {
        using var mixerFixture = new MixerTestFixture();
        MixerViewModel mixer = mixerFixture.Mixer;
        var capture = typeof(MixerViewModel).GetMethod("CaptureRowEditStates", BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<Func<Dictionary<string, MixerViewModel.MixerRowEditState>>>(mixer);
        var first = capture();
        var second = capture();
        Assert.NotSame(first, second);
        TestPrivateAccess.InvokeNonPublic(mixer, "ReturnRowEditStates", first, 0);
        TestPrivateAccess.InvokeNonPublic(mixer, "ReturnRowEditStates", second, 0);

        Assert.Same(first, capture());
        var next = capture();
        Assert.NotSame(first, next);
        Assert.NotSame(second, next);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void EditSnapshotReuse_DropsIdleAndStaleRefreshBuffers(bool returnAfterTrim)
    {
        using var mixerFixture = new MixerTestFixture();
        MixerViewModel mixer = mixerFixture.Mixer;
        var capture = typeof(MixerViewModel).GetMethod("CaptureRowEditStates", BindingFlags.Instance | BindingFlags.NonPublic)!
            .CreateDelegate<Func<Dictionary<string, MixerViewModel.MixerRowEditState>>>(mixer);
        var states = capture();
        if (!returnAfterTrim) TestPrivateAccess.InvokeNonPublic(mixer, "ReturnRowEditStates", states, 0);
        mixer.TrimIdleState();
        if (returnAfterTrim) TestPrivateAccess.InvokeNonPublic(mixer, "ReturnRowEditStates", states, 0);

        Assert.NotSame(states, capture());
        Assert.Empty(states);
    }

    [Theory]
    [InlineData(AudioMixerMode.Output, false)]
    [InlineData(AudioMixerMode.Output, true)]
    [InlineData(AudioMixerMode.Input, false)]
    [InlineData(AudioMixerMode.Input, true)]
    public async Task Refresh_RenamesExistingRowWithoutReplacingItOrOverwritingPendingVolume(
        AudioMixerMode mode, bool pendingVolume)
    {
        using var mixerFixture = new MixerTestFixture(mode);
        MixerViewModel mixer = mixerFixture.Mixer;
        var item = new AudioSessionItem("Old browser title", 75f, false, false, processId: 42,
            sessionInstanceId: "old-session", endpointId: "old-endpoint");
        var rows = TestPrivateAccess.GetField<ConcurrentDictionary<string, AudioSessionItem>>(mixer, "_sessionsById");
        rows["pid:42"] = item;
        mixer.Sessions.Add(item);
        TestPrivateAccess.SetField(mixer, "_refreshGeneration", 1);
        if (pendingVolume)
        {
            object states = TestPrivateAccess.GetField<object>(mixer, "_throttleStates");
            Type stateType = states.GetType().GenericTypeArguments[1];
            object state = Activator.CreateInstance(stateType, nonPublic: true)!;
            stateType.GetField("HasPending")!.SetValue(state, true);
            states.GetType().GetMethod("TryAdd")!.Invoke(states, ["pid:42", state]);
        }

        List<string?> notifications = [];
        int writes = 0;
        item.PropertyChanged += (_, args) => notifications.Add(args.PropertyName);
        item.VolumeChanged += _ => writes++;
        item.MuteChanged += _ => writes++;
        AudioSessionSnapshot[] snapshot =
        [
            new("New browser title", 25f, "Output", "browser", null, 42,
                true, "new-session", "new-endpoint", 2),
        ];

        Task<bool> applyTask = mixer.ApplyRefreshResultsAsync(1, null, null,
            [("pid:42", 25f, true)], CancellationToken.None, snapshot);
        TestPrivateAccess.RunTaskOnDispatcher(applyTask, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(await applyTask);
        Assert.Same(item, Assert.Single(mixer.Sessions));
        Assert.Equal("New browser title", item.DisplayName);
        Assert.Equal("new-session", item.SessionInstanceId);
        Assert.Equal("new-endpoint", item.EndpointId);
        Assert.Equal(2, item.SessionCount);
        Assert.Equal(pendingVolume ? 75f : 25f, item.Volume);
        Assert.True(item.IsMuted);
        Assert.Equal(0, writes);
        Assert.Single(notifications, name => name == nameof(AudioSessionItem.DisplayName));

        notifications.Clear();
        applyTask = mixer.ApplyRefreshResultsAsync(1, null, null, null, CancellationToken.None, snapshot);
        TestPrivateAccess.RunTaskOnDispatcher(applyTask, cancellationToken: TestContext.Current.CancellationToken);
        Assert.True(await applyTask);
        Assert.Empty(notifications);

        TestPrivateAccess.SetField(mixer, "_refreshGeneration", 2);
        applyTask = mixer.ApplyRefreshResultsAsync(1, null, null, null, CancellationToken.None,
            [snapshot[0] with { DisplayName = "Stale title", SessionInstanceId = "stale-session" }]);
        TestPrivateAccess.RunTaskOnDispatcher(applyTask, cancellationToken: TestContext.Current.CancellationToken);
        Assert.False(await applyTask);
        Assert.Equal("New browser title", item.DisplayName);
        Assert.Equal("new-session", item.SessionInstanceId);
        Assert.Empty(notifications);
    }

    [Theory]
    [InlineData("Output Volume")]
    [InlineData("Input Volume Controller")]
    [InlineData("System Sounds")]
    public void ProcessNamedLikeSharedControl_RetainsProcessRouting(string displayName)
    {
        var snapshot = new AudioSessionSnapshot(displayName, 50f, "Output", "app", null, 42);
        using var fixture = new MixerTestFixture();
        object?[] arguments = [snapshot, null, null];
        MethodInfo identityMethod = typeof(MixerViewModel).GetMethod("FindSnapshotRow", BindingFlags.NonPublic | BindingFlags.Instance)!;
        Assert.Null(identityMethod.Invoke(fixture.Mixer, arguments));
        Assert.Equal("pid:42", arguments[1]);
        Assert.Equal(42u, arguments[2]);
        MethodInfo createMethod = typeof(MixerViewModel).GetMethod("CreateSessionItem", BindingFlags.NonPublic | BindingFlags.Static)!;
        var item = (AudioSessionItem)createMethod.Invoke(null, [snapshot, (uint?)42])!;
        Assert.False(item.IsOutputEndpoint);
        Assert.False(item.IsInputEndpoint);
        Assert.False(item.IsSystemSounds);
        Assert.Equal(42u, item.ProcessId);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ContinuousEndpointDrag_KeepsTheScheduledWriteDeadline(bool microphone)
    {
        using var mixerFixture = new MixerTestFixture();
        MixerViewModel mixer = mixerFixture.Mixer;
        var item = new AudioSessionItem("Endpoint", 75f, isOutputEndpoint: !microphone, isInputEndpoint: microphone);
        string rowId = microphone ? "input:primary" : "output:primary";
        object states = TestPrivateAccess.GetField<object>(mixer, "_throttleStates");
        Type stateType = states.GetType().GenericTypeArguments[1];
        object state = Activator.CreateInstance(stateType, nonPublic: true)!;
        using var scheduled = new CancellationTokenSource();
        stateType.GetField("TrailingCts")!.SetValue(state, scheduled);
        stateType.GetField("HasPending")!.SetValue(state, true);
        stateType.GetField("LastAppliedTimestamp")!.SetValue(state, System.Diagnostics.Stopwatch.GetTimestamp());
        states.GetType().GetMethod("TryAdd")!.Invoke(states, [rowId, state]);
        try
        {
            TestPrivateAccess.InvokeNonPublic(mixer, "OnItemVolumeChanged", item);
            item.SetVolumeFromSystem(63f);
            TestPrivateAccess.InvokeNonPublic(mixer, "OnItemVolumeChanged", item);

            Assert.Same(scheduled, stateType.GetField("TrailingCts")!.GetValue(state));
            Assert.False(scheduled.IsCancellationRequested);
            Assert.Equal(63f, stateType.GetField("PendingVolume")!.GetValue(state));
        }
        finally
        {
            mixer.Cleanup();
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void TrailingWrite_OnlyConsumesOwnedPendingValueAndReleasesTimerBeforeAudio(bool staleCallback)
    {
        using var mixerFixture = new MixerTestFixture();
        MixerViewModel mixer = mixerFixture.Mixer;
        object states = TestPrivateAccess.GetField<object>(mixer, "_throttleStates");
        Type stateType = states.GetType().GenericTypeArguments[1];
        object state = Activator.CreateInstance(stateType, nonPublic: true)!;
        using var scheduled = new CancellationTokenSource();
        using var superseded = new CancellationTokenSource();
        stateType.GetField("TrailingCts")!.SetValue(state, scheduled);
        stateType.GetField("HasPending")!.SetValue(state, true);
        stateType.GetField("PendingVolume")!.SetValue(state, 63f);
        states.GetType().GetMethod("TryAdd")!.Invoke(states, ["pid:42", state]);
        TestPrivateAccess.SetField(mixer, "_disposed", true);

        TestPrivateAccess.InvokeNonPublic(mixer, "ApplyTrailingEdge", "pid:42", staleCallback ? superseded : scheduled);

        Assert.Same(staleCallback ? scheduled : null, stateType.GetField("TrailingCts")!.GetValue(state));
        Assert.Equal(staleCallback, (bool)stateType.GetField("HasPending")!.GetValue(state)!);
    }

    [Fact]
    public void RepeatedMuteToggles_PublishBothUserIntentsWithoutWaitingForCom()
    {
        using var mixerFixture = new MixerTestFixture();
        MixerViewModel mixer = mixerFixture.Mixer;
        var item = new AudioSessionItem("Game", 80, false, false, processId: 10);
        List<bool> requests = [];
        item.MuteChanged += changed => requests.Add(changed.IsMuted);

        mixer.ToggleMute(item);
        Assert.True(item.IsMuted);
        mixer.ToggleMute(item);
        Assert.False(item.IsMuted);
        Assert.Equal([true, false], requests);
    }

    [Fact]
    public void GroupedRow_SingleSessionNotificationCannotOverwriteCombinedState()
    {
        using var mixerFixture = new MixerTestFixture();
        MixerViewModel mixer = mixerFixture.Mixer;
        var rows = TestPrivateAccess.GetField<ConcurrentDictionary<string, AudioSessionItem>>(mixer, "_sessionsById");
        var item = new AudioSessionItem("Game", 80, false, false, processId: 10, sessionCount: 2);
        rows["pid:10"] = item;
        TestPrivateAccess.InvokeNonPublic(mixer, "ReplaceSessionInstanceMappings", new Dictionary<string, string>
        {
            ["representative"] = "pid:10",
        });

        Assert.False(mixer.ApplySessionStateFromSystem("representative", 20, true));
        Assert.Equal(80, item.Volume);
        Assert.False(item.IsMuted);

        item.UpdateRoutingMetadataFromSystem(null, "representative", "output", sessionCount: 1);
        Assert.True(mixer.ApplySessionStateFromSystem("representative", 20, true));
        Assert.Equal(20, item.Volume);
        Assert.True(item.IsMuted);
    }

    [Fact]
    public void SessionMappings_RefreshRetargetsExistingInstancesAndRemovesDepartedSessions()
    {
        using var mixerFixture = new MixerTestFixture();
        MixerViewModel mixer = mixerFixture.Mixer;
        var rows = TestPrivateAccess.GetField<ConcurrentDictionary<string, AudioSessionItem>>(mixer, "_sessionsById");
        var first = new AudioSessionItem("First", 10f, false, false, processId: 1);
        var second = new AudioSessionItem("Second", 20f, false, false, processId: 2);
        rows["pid:1"] = first;
        rows["pid:2"] = second;
        TestPrivateAccess.InvokeNonPublic(mixer, "ReplaceSessionInstanceMappings", new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["retargeted"] = "pid:1",
            ["departed"] = "pid:1",
        });
        var replacement = new Dictionary<string, string>(StringComparer.OrdinalIgnoreCase)
        {
            ["RETARGETED"] = "pid:2",
            ["added"] = "pid:1",
        };
        TestPrivateAccess.InvokeNonPublic(mixer, "ReplaceSessionInstanceMappings", replacement);
        TestPrivateAccess.InvokeNonPublic(mixer, "ReplaceSessionInstanceMappings", replacement);

        Assert.False(mixer.ApplySessionStateFromSystem("departed", 99f, false));
        Assert.True(mixer.ApplySessionStateFromSystem("retargeted", 70f, false));
        Assert.True(mixer.ApplySessionStateFromSystem("ADDED", 40f, false));
        Assert.Equal(70f, second.Volume);
        Assert.Equal(40f, first.Volume);

        TestPrivateAccess.InvokeNonPublic(mixer, "ReplaceSessionInstanceMappings", [null]);
        Assert.False(mixer.ApplySessionStateFromSystem("added", 99f, false));
        Assert.False(mixer.ApplySessionStateFromSystem("retargeted", 99f, false));
    }

    [Theory]
    [InlineData(AudioMixerMode.Output)]
    [InlineData(AudioMixerMode.Input)]
    public async Task QueuedMutations_AfterCleanup_DoNotWriteOrPublishResults(AudioMixerMode mode)
    {
        using var mixerFixture = new MixerTestFixture(mode);
        MixerViewModel mixer = mixerFixture.Mixer;
        var item = new AudioSessionItem("Endpoint", 75f, mode == AudioMixerMode.Output, mode == AudioMixerMode.Input);
        var completion = new TaskCompletionSource<MixerViewModel.MixerMutationResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        Task observation = TestPrivateAccess.InvokeNonPublic<Task>(mixer, "ObserveVolumeApplyAsync", completion.Task, "late-write");
        mixer.Cleanup();

        Assert.Equal(0, TestPrivateAccess.InvokeNonPublic<MixerViewModel.MixerMutationResult>(mixer, "ApplyVolumeChange", item, item.Volume, item.EndpointId).Attempted);
        Assert.Equal(0, TestPrivateAccess.InvokeNonPublic<MixerViewModel.MixerMutationResult>(mixer, "ApplyMuteChange", item, true, item.EndpointId, null).Attempted);
        completion.SetResult(MixerViewModel.MixerMutationResult.Failure());
        await observation.WaitAsync(TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);

        Assert.False(mixer.RequiresActivationRefresh);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task SupersededVolumeWrite_DoesNotRollbackOrRequestRecovery(bool disposeBeforeStarting)
    {
        using var mixerFixture = new MixerTestFixture();
        MixerViewModel mixer = mixerFixture.Mixer;
        var item = new AudioSessionItem("Output Volume", 75f, isOutputEndpoint: true, isInputEndpoint: false);
        object states = TestPrivateAccess.GetField<object>(mixer, "_throttleStates");
        Type stateType = states.GetType().GenericTypeArguments[1];
        object state = Activator.CreateInstance(stateType, nonPublic: true)!;
        var cancellation = new CancellationTokenSource();
        if (disposeBeforeStarting)
        {
            cancellation.Cancel();
            cancellation.Dispose();
        }

        Task<MixerViewModel.MixerMutationResult> write = TestPrivateAccess.InvokeNonPublic<Task<MixerViewModel.MixerMutationResult>>(
            mixer, "RunTrailingVolumeApplyAsync", "output:primary", 60000, state, cancellation);
        if (!disposeBeforeStarting) { cancellation.Cancel(); }
        MixerViewModel.MixerMutationResult result = await write;
        await TestPrivateAccess.InvokeNonPublic<Task>(mixer, "ObserveVolumeApplyAsync", Task.FromResult(result), "test");

        Assert.Equal(0, result.Attempted);
        Assert.False(mixer.RequiresActivationRefresh);
        Assert.Equal(75f, item.Volume);
    }

    [Theory]
    [InlineData(AudioMixerMode.Output, "output:primary")]
    [InlineData(AudioMixerMode.Input, "input:primary")]
    public void EndpointProjection_PreservesPendingSharedSliderValue(AudioMixerMode mode, string rowId)
    {
        using var ownerFixture = new MixerTestFixture();
        MixerViewModel owner = ownerFixture.Mixer;
        using var peerFixture = new MixerTestFixture(AudioMixerMode.Input);
        MixerViewModel peer = peerFixture.Mixer;
        var item = new AudioSessionItem("Endpoint", 75f, isOutputEndpoint: mode == AudioMixerMode.Output, isInputEndpoint: mode == AudioMixerMode.Input);
        owner.Sessions.Add(item);
        peer.Sessions.Add(item);
        var bridge = new MixerSharedSessionCoordinator(AudioMixerMode.Output);
        TestPrivateAccess.SetField(owner, "_sharedSessionBridge", bridge);
        TestPrivateAccess.SetField(peer, "_sharedSessionBridge", bridge);
        bridge.AttachVolumeChangedHandler(rowId, item, owner);
        bridge.AttachVolumeChangedHandler(rowId, item, peer);
        object states = TestPrivateAccess.GetField<object>(owner, "_throttleStates");
        Type stateType = states.GetType().GenericTypeArguments[1];
        object state = Activator.CreateInstance(stateType, nonPublic: true)!;
        FieldInfo pending = stateType.GetField("HasPending")!;
        pending.SetValue(state, true);
        states.GetType().GetProperty("Item")!.SetValue(states, state, [rowId]);

        owner.ApplyEndpointStateFromSystem(mode, 45f, false);
        peer.ApplyEndpointStateFromSystem(mode, 45f, false);
        Assert.Equal(75f, item.Volume);

        pending.SetValue(state, false);
        peer.ApplyEndpointStateFromSystem(mode, 80f, false);
        Assert.Equal(80f, item.Volume);
    }

    [Fact]
    public void ShouldApplyVolumeImmediately_RespectsThrottleInterval()
    {
        bool immediate = MixerViewModel.ShouldApplyVolumeImmediately(60, 50);
        bool throttled = MixerViewModel.ShouldApplyVolumeImmediately(10, 50);

        Assert.True(immediate);
        Assert.False(throttled);
    }

    [Fact]
    public void ShouldUseTrailingEdgeOnly_ReturnsTrueForEndpointRows()
    {
        var master = new AudioSessionItem("Output Volume", 50f, isOutputEndpoint: true, isInputEndpoint: false);
        var mic = new AudioSessionItem("Input Volume", 50f, isOutputEndpoint: false, isInputEndpoint: true);
        var app = new AudioSessionItem("Discord", 50f, isOutputEndpoint: false, isInputEndpoint: false, processId: 42);

        Assert.True(MixerViewModel.ShouldUseTrailingEdgeOnly(master));
        Assert.True(MixerViewModel.ShouldUseTrailingEdgeOnly(mic));
        Assert.False(MixerViewModel.ShouldUseTrailingEdgeOnly(app));
    }

    [Fact]
    public void ApplyEndpointMuteStateFromSystem_UpdatesEndpointRowsWithoutWritingBack()
    {
        using var mixerFixture = new MixerTestFixture();
        MixerViewModel mixer = mixerFixture.Mixer;
        var master = new AudioSessionItem("Output Volume", 50f, isOutputEndpoint: true, isInputEndpoint: false);
        var microphone = new AudioSessionItem("Input Volume", 50f, isOutputEndpoint: false, isInputEndpoint: true);
        var application = new AudioSessionItem("Discord", 50f, isOutputEndpoint: false, isInputEndpoint: false, processId: 42);
        int muteWriteBacks = 0;
        master.MuteChanged += _ => muteWriteBacks++;
        microphone.MuteChanged += _ => muteWriteBacks++;

        mixer.Sessions.Add(master);
        mixer.Sessions.Add(microphone);
        mixer.Sessions.Add(application);

        mixer.ApplyEndpointMuteStateFromSystem(playbackMuted: true, microphoneMuted: true);
        Assert.True(master.IsMuted);
        Assert.True(microphone.IsMuted);

        mixer.ApplyEndpointMuteStateFromSystem(playbackMuted: false, microphoneMuted: null);
        Assert.False(master.IsMuted);
        Assert.True(microphone.IsMuted);

        mixer.ApplyEndpointMuteStateFromSystem(playbackMuted: true, microphoneMuted: null);
        mixer.ApplyEndpointMuteStateFromSystem(playbackMuted: null, microphoneMuted: false);
        Assert.True(master.IsMuted);
        Assert.False(microphone.IsMuted);
        Assert.False(application.IsMuted);
        Assert.Equal(0, muteWriteBacks);
    }

    [Fact]
    public void ApplyEndpointStateFromSystem_UpdatesOnlyMatchingEndpointRowWithoutWritingBack()
    {
        using var mixerFixture = new MixerTestFixture();
        MixerViewModel mixer = mixerFixture.Mixer;
        var master = new AudioSessionItem("Output Volume", 50f, isOutputEndpoint: true, isInputEndpoint: false);
        var microphone = new AudioSessionItem("Input Volume", 40f, isOutputEndpoint: false, isInputEndpoint: true);
        var application = new AudioSessionItem("Discord", 30f, isOutputEndpoint: false, isInputEndpoint: false, processId: 42);
        int writeBacks = 0;
        master.VolumeChanged += _ => writeBacks++;
        master.MuteChanged += _ => writeBacks++;

        mixer.Sessions.Add(master);
        mixer.Sessions.Add(microphone);
        mixer.Sessions.Add(application);

        mixer.ApplyEndpointStateFromSystem(AudioMixerMode.Output, 73f, isMuted: true);

        Assert.Equal(73f, master.Volume);
        Assert.True(master.IsMuted);
        Assert.Equal(40f, microphone.Volume);
        Assert.False(microphone.IsMuted);
        Assert.Equal(30f, application.Volume);
        Assert.Equal(0, writeBacks);
    }

    [Fact]
    public void ApplySessionStateFromSystem_UsesStableInstanceMappingWithoutWritingBack()
    {
        using var mixerFixture = new MixerTestFixture();
        MixerViewModel mixer = mixerFixture.Mixer;
        var application = new AudioSessionItem("Discord", 30f, isOutputEndpoint: false, isInputEndpoint: false, processId: 42);
        int writeBacks = 0;
        application.VolumeChanged += _ => writeBacks++;
        application.MuteChanged += _ => writeBacks++;
        mixer.Sessions.Add(application);

        var sessionsById = TestPrivateAccess.GetField<ConcurrentDictionary<string, AudioSessionItem>>(mixer, "_sessionsById");
        sessionsById["pid:42"] = application;
        var rowIdsByInstance = TestPrivateAccess.GetField<ConcurrentDictionary<string, string>>(mixer, "_sessionRowIdByInstanceId");
        rowIdsByInstance["session-instance-42"] = "pid:42";

        bool applied = mixer.ApplySessionStateFromSystem("session-instance-42", 64f, isMuted: true);
        bool unknownApplied = mixer.ApplySessionStateFromSystem("other-session", 90f, isMuted: false);

        Assert.True(applied);
        Assert.False(unknownApplied);
        Assert.Equal(64f, application.Volume);
        Assert.True(application.IsMuted);
        Assert.Equal(0, writeBacks);
    }

    [Theory]
    [InlineData(10, 75, false, 70)]
    [InlineData(80, 75, false, 0)]
    [InlineData(10, 75, true, 75)]
    [InlineData(80, 75, true, 75)]
    public void ResolveTrailingApplyDelay_ReturnsExpectedDelay(
        double elapsedMs,
        int throttleIntervalMs,
        bool trailingEdgeOnly,
        int expected)
    {
        int actual = MixerViewModel.ResolveTrailingApplyDelay(elapsedMs, throttleIntervalMs, trailingEdgeOnly);

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(true, 0f, 10f, true)]
    [InlineData(true, 0.005f, 10f, true)]
    [InlineData(true, 30f, 40f, false)]
    [InlineData(true, 30f, 0f, false)]
    [InlineData(false, 0f, 10f, false)]
    public void ShouldAutoUnmuteOnVolumeDrag_ReturnsExpectedValue(bool isMuted, float previousVolume, float currentVolume, bool expected)
    {
        var row = new AudioSessionItem("Player", currentVolume, false, false, processId: 42, isMuted: isMuted);
        bool actual = MixerViewModel.ShouldAutoUnmuteOnVolumeDrag(row, previousVolume, currentVolume);

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData((int)AudioMixerMode.Output, (int)DataFlow.Render)]
    [InlineData((int)AudioMixerMode.Input, (int)DataFlow.Capture)]
    public void GetProcessSessionFlow_ReturnsExpectedDataFlow(int mixerMode, int expectedFlow)
    {
        DataFlow actual = MixerViewModel.GetProcessSessionFlow((AudioMixerMode)mixerMode);

        Assert.Equal((DataFlow)expectedFlow, actual);
    }

    [Theory]
    [InlineData("output:primary", true)]
    [InlineData("input:primary", true)]
    [InlineData("system:sounds", true)]
    [InlineData("pid:42", false)]
    public void IsSharedSessionId_ReturnsExpectedValue(string sessionId, bool expected)
    {
        bool actual = MixerViewModel.IsSharedSessionId(sessionId);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void SwapRefreshTokenSource_ReturnsPreviousAndSetsNext()
    {
        CancellationTokenSource? current = new();
        using var next = new CancellationTokenSource();

        var previous = MixerViewModel.SwapRefreshTokenSource(ref current, next);

        Assert.NotNull(previous);
        Assert.Same(next, current);

        previous?.Dispose();
    }

    [Fact]
    public void BeginRefreshCycle_CancelsAndReplacesPreviousRefreshToken()
    {
        using var mixerFixture = new MixerTestFixture();
        MixerViewModel mixer = mixerFixture.Mixer;

        CancellationTokenSource first = mixer.BeginRefreshCycle();
        CancellationTokenSource second = mixer.BeginRefreshCycle();

        try
        {
            Assert.True(first.IsCancellationRequested);
            Assert.Same(second, TestPrivateAccess.GetField<CancellationTokenSource?>(mixer, "_refreshCts"));
        }
        finally
        {
            second.Dispose();
        }
    }

    [Theory]
    [InlineData(5, 5, 0, false)]
    [InlineData(5, 4, 0, true)]
    [InlineData(5, 6, 0, true)]
    [InlineData(5, 5, 1, true)]
    public void ShouldScanForRemovedSessions_MatchesExpectedFastPath(
        int existingCount,
        int incomingCount,
        int addedCount,
        bool expected)
    {
        bool result = MixerViewModel.ShouldScanForRemovedSessions(existingCount, incomingCount, addedCount);
        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(true, false, 100, 300, 10000, 10000)]
    [InlineData(true, true, 100, 300, 10000, 100)]
    [InlineData(false, false, 100, 300, 10000, 300)]
    public void ResolveSnapshotCacheWindowMs_ReturnsExpectedWindow(
        bool interactive,
        bool hasCompletedFirstRefresh,
        int interactiveCacheWindowMs,
        int backgroundCacheWindowMs,
        int prewarmReuseWindowMs,
        int expected)
    {
        int actual = MixerViewModel.ResolveSnapshotCacheWindowMs(
            interactive,
            hasCompletedFirstRefresh,
            interactiveCacheWindowMs,
            backgroundCacheWindowMs,
            prewarmReuseWindowMs);

        Assert.Equal(expected, actual);
    }

    [Theory]
    [InlineData(false, false, false, false)]
    [InlineData(true, false, false, true)]
    [InlineData(false, true, false, true)]
    [InlineData(false, false, true, true)]
    public void ShouldCollectRefreshElapsedTiming_MatchesObservableLogs(
        bool traceEnabled,
        bool debugEnabled,
        bool warningEnabled,
        bool expected)
    {
        bool actual = MixerViewModel.ShouldCollectRefreshElapsedTiming(traceEnabled, debugEnabled, warningEnabled);

        Assert.Equal(expected, actual);
    }

    [Fact]
    public void ShouldSkipRefreshForRepeatedSnapshotReference_ReturnsTrue_ForSameReference()
    {
        AudioSessionSnapshot[] snapshots =
        [
            new("Output Volume", 50f, "Playback", null, null, null),
        ];

        bool actual = MixerViewModel.ShouldSkipRefreshForRepeatedSnapshotReference(snapshots, snapshots);

        Assert.True(actual);
    }

    [Fact]
    public void ShouldSkipRefreshForRepeatedSnapshotReference_ReturnsFalse_ForDifferentReferences()
    {
        IReadOnlyList<AudioSessionSnapshot> first =
        [
            new AudioSessionSnapshot("Output Volume", 50f, "Playback", null, null, null),
        ];
        IReadOnlyList<AudioSessionSnapshot> second =
        [
            new AudioSessionSnapshot("Output Volume", 50f, "Playback", null, null, null),
        ];

        bool actual = MixerViewModel.ShouldSkipRefreshForRepeatedSnapshotReference(first, second);

        Assert.False(actual);
    }

    [Fact]
    public async Task ApplyRefreshResultsAsync_DropsStaleGenerationBeforeMutatingSessions()
    {
        using var mixerFixture = new MixerTestFixture();
        MixerViewModel mixer = mixerFixture.Mixer;
        List<(string Id, AudioSessionItem Item)> toAdd =
        [
            ("output:primary", new AudioSessionItem("Output Volume", 50f, isOutputEndpoint: true, isInputEndpoint: false)),
            ("input:primary", new AudioSessionItem("Input Volume", 25f, isOutputEndpoint: false, isInputEndpoint: true)),
            ("pid:42", new AudioSessionItem("Discord", 75f, isOutputEndpoint: false, isInputEndpoint: false, processId: 42))
        ];

        TestPrivateAccess.SetField(mixer, "_refreshGeneration", 2);

        Task<bool> applyTask = mixer.ApplyRefreshResultsAsync(1, null, toAdd, null, CancellationToken.None);
        TestPrivateAccess.RunTaskOnDispatcher(applyTask, cancellationToken: TestContext.Current.CancellationToken);

        bool applied = await applyTask;
        var sessionsById = TestPrivateAccess.GetField<ConcurrentDictionary<string, AudioSessionItem>>(mixer, "_sessionsById");

        Assert.False(applied);
        Assert.Empty(mixer.Sessions);
        Assert.Empty(sessionsById);
    }

    [Fact]
    public async Task ApplyRefreshResultsAsync_AppliesCurrentGenerationExactlyOnce()
    {
        using var mixerFixture = new MixerTestFixture();
        MixerViewModel mixer = mixerFixture.Mixer;
        List<(string Id, AudioSessionItem Item)> toAdd =
        [
            ("output:primary", new AudioSessionItem("Output Volume", 50f, isOutputEndpoint: true, isInputEndpoint: false)),
            ("input:primary", new AudioSessionItem("Input Volume", 25f, isOutputEndpoint: false, isInputEndpoint: true)),
            ("pid:42", new AudioSessionItem("Discord", 75f, isOutputEndpoint: false, isInputEndpoint: false, processId: 42))
        ];

        TestPrivateAccess.SetField(mixer, "_refreshGeneration", 3);

        Task<bool> applyTask = mixer.ApplyRefreshResultsAsync(3, null, toAdd, null, CancellationToken.None);
        TestPrivateAccess.RunTaskOnDispatcher(applyTask, cancellationToken: TestContext.Current.CancellationToken);

        bool applied = await applyTask;
        var sessionsById = TestPrivateAccess.GetField<ConcurrentDictionary<string, AudioSessionItem>>(mixer, "_sessionsById");

        Assert.True(applied);
        Assert.Equal(3, mixer.Sessions.Count);
        Assert.Equal(3, sessionsById.Count);
        Assert.Collection(
            mixer.Sessions,
            session => Assert.True(session.IsOutputEndpoint),
            session => Assert.True(session.IsInputEndpoint),
            session => Assert.Equal("Discord", session.DisplayName));
    }

    [Fact]
    public async Task ApplyRefreshResultsAsync_UsesSingleSharedSessionInstanceAcrossPeerMixers()
    {
        using var sourceMixerFixture = new MixerTestFixture(AudioMixerMode.Output);
        MixerViewModel sourceMixer = sourceMixerFixture.Mixer;
        using var peerMixerFixture = new MixerTestFixture(AudioMixerMode.Input);
        MixerViewModel peerMixer = peerMixerFixture.Mixer;
        MixerViewModel.ConnectSharedSessionPair(sourceMixer, peerMixer);
        TestPrivateAccess.SetField(sourceMixer, "_refreshGeneration", 1);
        TestPrivateAccess.SetField(peerMixer, "_refreshGeneration", 1);

        Task<bool> sourceApplyTask = sourceMixer.ApplyRefreshResultsAsync(
            1,
            idsToRemove: null,
            toAdd:
            [
                ("output:primary", new AudioSessionItem("Output Volume", 25f, isOutputEndpoint: true, isInputEndpoint: false))
            ],
            toUpdate: null,
            CancellationToken.None);
        TestPrivateAccess.RunTaskOnDispatcher(sourceApplyTask, cancellationToken: TestContext.Current.CancellationToken);

        Task<bool> peerApplyTask = peerMixer.ApplyRefreshResultsAsync(
            1,
            idsToRemove: null,
            toAdd:
            [
                ("output:primary", new AudioSessionItem("Output Volume", 25f, isOutputEndpoint: true, isInputEndpoint: false))
            ],
            toUpdate: null,
            CancellationToken.None);
        TestPrivateAccess.RunTaskOnDispatcher(peerApplyTask, cancellationToken: TestContext.Current.CancellationToken);

        bool sourceApplied = await sourceApplyTask;
        bool peerApplied = await peerApplyTask;

        Assert.True(sourceApplied);
        Assert.True(peerApplied);

        var sourceSessionsById = TestPrivateAccess.GetField<ConcurrentDictionary<string, AudioSessionItem>>(sourceMixer, "_sessionsById");
        var peerSessionsById = TestPrivateAccess.GetField<ConcurrentDictionary<string, AudioSessionItem>>(peerMixer, "_sessionsById");

        AudioSessionItem sourceMaster = sourceSessionsById["output:primary"];
        AudioSessionItem peerMaster = peerSessionsById["output:primary"];

        Assert.Same(sourceMaster, peerMaster);

        Task<bool> updateTask = sourceMixer.ApplyRefreshResultsAsync(
            1,
            idsToRemove: null,
            toAdd: null,
            toUpdate: [("output:primary", 72f, false)],
            CancellationToken.None);
        TestPrivateAccess.RunTaskOnDispatcher(updateTask, cancellationToken: TestContext.Current.CancellationToken);

        bool updated = await updateTask;

        Assert.True(updated);
        Assert.Equal(72f, peerMaster.Volume);
    }

    [Fact]
    public async Task SharedSessionObject_IsVisibleFromBothMixerCollections()
    {
        using var sourceMixerFixture = new MixerTestFixture(AudioMixerMode.Output);
        MixerViewModel sourceMixer = sourceMixerFixture.Mixer;
        using var peerMixerFixture = new MixerTestFixture(AudioMixerMode.Input);
        MixerViewModel peerMixer = peerMixerFixture.Mixer;
        MixerViewModel.ConnectSharedSessionPair(sourceMixer, peerMixer);

        TestPrivateAccess.SetField(sourceMixer, "_refreshGeneration", 1);
        TestPrivateAccess.SetField(peerMixer, "_refreshGeneration", 1);

        Task<bool> sourceApplyTask = sourceMixer.ApplyRefreshResultsAsync(
            1,
            idsToRemove: null,
            toAdd:
            [
                ("output:primary", new AudioSessionItem("Output Volume", 40f, isOutputEndpoint: true, isInputEndpoint: false))
            ],
            toUpdate: null,
            CancellationToken.None);
        TestPrivateAccess.RunTaskOnDispatcher(sourceApplyTask, cancellationToken: TestContext.Current.CancellationToken);

        Task<bool> peerApplyTask = peerMixer.ApplyRefreshResultsAsync(
            1,
            idsToRemove: null,
            toAdd:
            [
                ("output:primary", new AudioSessionItem("Output Volume", 40f, isOutputEndpoint: true, isInputEndpoint: false))
            ],
            toUpdate: null,
            CancellationToken.None);
        TestPrivateAccess.RunTaskOnDispatcher(peerApplyTask, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(await sourceApplyTask);
        Assert.True(await peerApplyTask);
        Assert.Same(sourceMixer.Sessions.Single(), peerMixer.Sessions.Single());
    }

    private static readonly string[] SharedSliderEventNames = ["VolumeChanged", "MuteChanged"];

    [Theory]
    [InlineData(AudioMixerMode.Output, false)]
    [InlineData(AudioMixerMode.Input, false)]
    [InlineData(AudioMixerMode.Output, true)]
    [InlineData(AudioMixerMode.Input, true)]
    public void SharedSliders_RetainOneWriteHandlerAfterLateConnectionAndTrayRestore(AudioMixerMode firstMode, bool peerAlreadyPopulated)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var outputFixture = new MixerTestFixture(AudioMixerMode.Output);
            MixerViewModel output = outputFixture.Mixer;
            using var inputFixture = new MixerTestFixture(AudioMixerMode.Input);
            MixerViewModel input = inputFixture.Mixer;
            MixerViewModel first = firstMode == AudioMixerMode.Output ? output : input;
            MixerViewModel second = firstMode == AudioMixerMode.Output ? input : output;

            static void Populate(MixerViewModel mixer, float increase = 0, bool muted = false)
            {
                TestPrivateAccess.SetField(mixer, "_refreshGeneration", 1);
                Task<bool> apply = mixer.ApplyRefreshResultsAsync(1, null,
                [
                    ("output:primary", new AudioSessionItem("Output Volume", 45f + increase, isOutputEndpoint: true, isInputEndpoint: false, isMuted: muted)),
                    ("input:primary", new AudioSessionItem("Input Volume", 35f + increase, isOutputEndpoint: false, isInputEndpoint: true, isMuted: muted)),
                    ("system:sounds", new AudioSessionItem("System Sounds", 25f + increase, isOutputEndpoint: false, isInputEndpoint: false, isSystemSounds: true, isMuted: muted)),
                ], null, CancellationToken.None);
                TestPrivateAccess.RunTaskOnDispatcher(apply);
                Assert.True(apply.GetAwaiter().GetResult());
            }

            static void AssertWriteOwner(AudioSessionItem item, MixerViewModel? expectedOwner)
            {
                foreach (string eventName in SharedSliderEventNames)
                {
                    Delegate[] callbacks = TestPrivateAccess.GetField<Delegate?>(item, eventName)?.GetInvocationList() ?? [];
                    if (expectedOwner == null) { Assert.Empty(callbacks); }
                    else { Assert.Same(expectedOwner, Assert.Single(callbacks).Target); }
                }
            }

            try
            {
                Populate(first);
                AudioSessionItem[] originalRows = [.. first.Sessions];
                if (peerAlreadyPopulated) { Populate(second); }
                MixerViewModel.ConnectSharedSessionPair(output, input);
                if (!peerAlreadyPopulated) { Populate(second); }
                MixerViewModel.ConnectSharedSessionPair(output, input);
                for (int index = 0; index < output.Sessions.Count; index++)
                {
                    Assert.Same(output.Sessions[index], input.Sessions[index]);
                    AssertWriteOwner(output.Sessions[index], output);
                }
                first.TrimIdleState();
                second.TrimIdleState();
                foreach (AudioSessionItem row in originalRows) { AssertWriteOwner(row, null); }

                Populate(first, increase: 20, muted: true);
                Populate(second, increase: 20, muted: true);
                for (int index = 0; index < output.Sessions.Count; index++)
                {
                    Assert.Same(output.Sessions[index], input.Sessions[index]);
                    AssertWriteOwner(output.Sessions[index], output);
                    Assert.Equal(65f - (index * 10), output.Sessions[index].Volume);
                    Assert.True(output.Sessions[index].IsMuted);
                }

                output.TrimIdleState();
                foreach (AudioSessionItem row in input.Sessions) { AssertWriteOwner(row, input); }
            }
            finally
            {
                output.Cleanup();
                input.Cleanup();
            }
        });
    }

    [Fact]
    public void SharedSystemSounds_PreservesPendingValueThroughOwnershipTransferAndDelayedRefresh()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var outputFixture = new MixerTestFixture(AudioMixerMode.Output);
            MixerViewModel output = outputFixture.Mixer;
            using var inputFixture = new MixerTestFixture(AudioMixerMode.Input);
            MixerViewModel input = inputFixture.Mixer;
            MixerViewModel.ConnectSharedSessionPair(output, input);
            var row = new AudioSessionItem("System Sounds", 75f, isOutputEndpoint: false, isInputEndpoint: false, isSystemSounds: true);
            foreach (MixerViewModel mixer in new[] { input, output })
            {
                Task<bool> add = mixer.ApplyRefreshResultsAsync(0, null, [("system:sounds", row)], null, CancellationToken.None);
                TestPrivateAccess.RunTaskOnDispatcher(add);
                Assert.True(add.GetAwaiter().GetResult());
                TestPrivateAccess.GetField<ConcurrentDictionary<string, string>>(mixer, "_sessionRowIdByInstanceId")["system-session"] = "system:sounds";
            }

            object states = TestPrivateAccess.GetField<object>(input, "_throttleStates");
            Type stateType = states.GetType().GenericTypeArguments[1];
            object state = Activator.CreateInstance(stateType, nonPublic: true)!;
            FieldInfo pending = stateType.GetField("HasPending")!;
            states.GetType().GetProperty("Item")!.SetValue(states, state, ["system:sounds"]);
            try
            {
                Task<bool> delayed = output.ApplyRefreshResultsAsync(0, null, null,
                    [("system:sounds", 40f, true)], CancellationToken.None);
                pending.SetValue(state, true);
                TestPrivateAccess.RunTaskOnDispatcher(delayed);
                Assert.True(delayed.GetAwaiter().GetResult());
                Assert.False(output.ApplySessionStateFromSystem("system-session", 40f, true));
                Assert.Equal(75f, row.Volume);
                Assert.True(row.IsMuted);

                pending.SetValue(state, false);
                Assert.True(output.ApplySessionStateFromSystem("system-session", 60f, true));
                Assert.Equal(60f, row.Volume);
                Assert.True(row.IsMuted);
            }
            finally
            {
                output.Cleanup();
                input.Cleanup();
            }
        });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RefreshMetadata_IsCommittedWithRowsAndCannotReviveTrimmedState(bool trimBeforeApply)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var mixerFixture = new MixerTestFixture();
            MixerViewModel mixer = mixerFixture.Mixer;
            IReadOnlyList<AudioSessionSnapshot> snapshot = [new("App", 50f, "Device", "app", null, 42)];
            Task<bool> apply = mixer.ApplyRefreshResultsAsync(0, null,
                [("pid:42", new AudioSessionItem("App", 50f, false, false, processId: 42))], null,
                CancellationToken.None, snapshot, new() { ["instance-42"] = "pid:42" });
            if (trimBeforeApply) { mixer.TrimIdleState(); }
            TestPrivateAccess.RunTaskOnDispatcher(apply);
            Assert.Equal(!trimBeforeApply, apply.GetAwaiter().GetResult());
            if (!trimBeforeApply)
            {
                Assert.Same(snapshot, TestPrivateAccess.GetField<IReadOnlyList<AudioSessionSnapshot>>(mixer, "_lastProcessedSnapshotEntries"));
                Assert.True(mixer.ApplySessionStateFromSystem("instance-42", 65f, false));
                mixer.TrimIdleState();
            }
            Assert.Empty(mixer.Sessions);
            Assert.Null(TestPrivateAccess.GetField<IReadOnlyList<AudioSessionSnapshot>?>(mixer, "_lastProcessedSnapshotEntries"));
            Assert.False(mixer.ApplySessionStateFromSystem("instance-42", 65f, false));
            mixer.Cleanup();
        });
    }

    [Fact]
    public async Task SharedSessionVolumeSubscription_AttachesToAvailableMixer_WhenPreferredOwnerIsAbsent()
    {
        using var outputMixerFixture = new MixerTestFixture(AudioMixerMode.Output);
        MixerViewModel outputMixer = outputMixerFixture.Mixer;
        using var inputMixerFixture = new MixerTestFixture(AudioMixerMode.Input);
        MixerViewModel inputMixer = inputMixerFixture.Mixer;
        MixerViewModel.ConnectSharedSessionPair(outputMixer, inputMixer);
        TestPrivateAccess.SetField(inputMixer, "_refreshGeneration", 1);

        Task<bool> inputApplyTask = inputMixer.ApplyRefreshResultsAsync(
            1,
            idsToRemove: null,
            toAdd:
            [
                ("output:primary", new AudioSessionItem("Output Volume", 35f, isOutputEndpoint: true, isInputEndpoint: false))
            ],
            toUpdate: null,
            CancellationToken.None);
        TestPrivateAccess.RunTaskOnDispatcher(inputApplyTask, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(await inputApplyTask);
        Assert.Contains(
            "output:primary",
            TestPrivateAccess.GetField<ConcurrentDictionary<string, byte>>(inputMixer, "_subscribedSessionIds").Keys);
    }

    [Fact]
    public async Task SharedSessionVolumeSubscription_TransfersToPeer_WhenOwnerRemovesSharedSession()
    {
        using var outputMixerFixture = new MixerTestFixture(AudioMixerMode.Output);
        MixerViewModel outputMixer = outputMixerFixture.Mixer;
        using var inputMixerFixture = new MixerTestFixture(AudioMixerMode.Input);
        MixerViewModel inputMixer = inputMixerFixture.Mixer;
        MixerViewModel.ConnectSharedSessionPair(outputMixer, inputMixer);
        TestPrivateAccess.SetField(outputMixer, "_refreshGeneration", 1);
        TestPrivateAccess.SetField(inputMixer, "_refreshGeneration", 1);

        Task<bool> outputApplyTask = outputMixer.ApplyRefreshResultsAsync(
            1,
            idsToRemove: null,
            toAdd:
            [
                ("output:primary", new AudioSessionItem("Output Volume", 45f, isOutputEndpoint: true, isInputEndpoint: false))
            ],
            toUpdate: null,
            CancellationToken.None);
        TestPrivateAccess.RunTaskOnDispatcher(outputApplyTask, cancellationToken: TestContext.Current.CancellationToken);

        Task<bool> inputApplyTask = inputMixer.ApplyRefreshResultsAsync(
            1,
            idsToRemove: null,
            toAdd:
            [
                ("output:primary", new AudioSessionItem("Output Volume", 45f, isOutputEndpoint: true, isInputEndpoint: false))
            ],
            toUpdate: null,
            CancellationToken.None);
        TestPrivateAccess.RunTaskOnDispatcher(inputApplyTask, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(await outputApplyTask);
        Assert.True(await inputApplyTask);
        Assert.Contains(
            "output:primary",
            TestPrivateAccess.GetField<ConcurrentDictionary<string, byte>>(outputMixer, "_subscribedSessionIds").Keys);
        Assert.DoesNotContain(
            "output:primary",
            TestPrivateAccess.GetField<ConcurrentDictionary<string, byte>>(inputMixer, "_subscribedSessionIds").Keys);

        Task<bool> removeTask = outputMixer.ApplyRefreshResultsAsync(
            1,
            idsToRemove: ["output:primary"],
            toAdd: null,
            toUpdate: null,
            CancellationToken.None);
        TestPrivateAccess.RunTaskOnDispatcher(removeTask, cancellationToken: TestContext.Current.CancellationToken);

        Assert.True(await removeTask);
        Assert.DoesNotContain(
            "output:primary",
            TestPrivateAccess.GetField<ConcurrentDictionary<string, byte>>(outputMixer, "_subscribedSessionIds").Keys);
        Assert.Contains(
            "output:primary",
            TestPrivateAccess.GetField<ConcurrentDictionary<string, byte>>(inputMixer, "_subscribedSessionIds").Keys);
    }

    [Fact]
    public async Task ApplyRefreshResultsAsync_BatchInsertsUnsortedItemsWithoutBreakingMixerOrder()
    {
        using var mixerFixture = new MixerTestFixture();
        MixerViewModel mixer = mixerFixture.Mixer;
        mixer.Sessions.Add(new AudioSessionItem("Output Volume", 50f, isOutputEndpoint: true, isInputEndpoint: false));
        mixer.Sessions.Add(new AudioSessionItem("System Sounds", 20f, isOutputEndpoint: false, isInputEndpoint: false, isSystemSounds: true));

        List<(string Id, AudioSessionItem Item)> toAdd =
        [
            ("pid:99", new AudioSessionItem("Zoom", 40f, isOutputEndpoint: false, isInputEndpoint: false, processId: 99)),
            ("input:primary", new AudioSessionItem("Input Volume", 30f, isOutputEndpoint: false, isInputEndpoint: true)),
            ("pid:42", new AudioSessionItem("Discord", 70f, isOutputEndpoint: false, isInputEndpoint: false, processId: 42))
        ];

        TestPrivateAccess.SetField(mixer, "_refreshGeneration", 2);

        Task<bool> applyTask = mixer.ApplyRefreshResultsAsync(2, null, toAdd, null, CancellationToken.None);
        TestPrivateAccess.RunTaskOnDispatcher(applyTask, cancellationToken: TestContext.Current.CancellationToken);

        bool applied = await applyTask;

        Assert.True(applied);
        Assert.Collection(
            mixer.Sessions,
            session => Assert.True(session.IsOutputEndpoint),
            session => Assert.True(session.IsInputEndpoint),
            session => Assert.True(session.IsSystemSounds),
            session => Assert.Equal("Discord", session.DisplayName),
            session => Assert.Equal("Zoom", session.DisplayName));
    }

    [Fact]
    public async Task ApplyRefreshResultsAsync_WhenDispatcherShutdown_ReturnsFalseWithoutMutatingSessions()
    {
        Dispatcher dispatcher = AppViewModelDispatcherSafetyTests.CreateShutdownDispatcher();
        using var mixerFixture = new MixerTestFixture(dispatcher: dispatcher);
        MixerViewModel mixer = mixerFixture.Mixer;
        List<(string Id, AudioSessionItem Item)> toAdd =
        [
            ("pid:42", new AudioSessionItem("Discord", 75f, isOutputEndpoint: false, isInputEndpoint: false, processId: 42))
        ];

        TestPrivateAccess.SetField(mixer, "_refreshGeneration", 1);

        bool applied = await mixer.ApplyRefreshResultsAsync(1, null, toAdd, null, CancellationToken.None);
        var sessionsById = TestPrivateAccess.GetField<ConcurrentDictionary<string, AudioSessionItem>>(mixer, "_sessionsById");

        Assert.False(applied);
        Assert.Empty(mixer.Sessions);
        Assert.Empty(sessionsById);
    }

    [Fact]
    public async Task ApplyRefreshResultsAsync_AfterCleanup_DropsRefreshResultsWithoutMutatingSessions()
    {
        using var mixerFixture = new MixerTestFixture();
        MixerViewModel mixer = mixerFixture.Mixer;
        List<(string Id, AudioSessionItem Item)> toAdd =
        [
            ("pid:42", new AudioSessionItem("Discord", 75f, isOutputEndpoint: false, isInputEndpoint: false, processId: 42))
        ];

        TestPrivateAccess.SetField(mixer, "_refreshGeneration", 1);

        mixer.Cleanup();

        Task<bool> applyTask = mixer.ApplyRefreshResultsAsync(1, null, toAdd, null, CancellationToken.None);
        TestPrivateAccess.RunTaskOnDispatcher(applyTask, cancellationToken: TestContext.Current.CancellationToken);

        bool applied = await applyTask;
        var sessionsById = TestPrivateAccess.GetField<ConcurrentDictionary<string, AudioSessionItem>>(mixer, "_sessionsById");

        Assert.False(applied);
        Assert.Empty(mixer.Sessions);
        Assert.Empty(sessionsById);
    }

    [Fact]
    public void CompleteRefreshSettlementCycle_CompletesPriorCycleWithoutCompletingNewCycle()
    {
        using var mixerFixture = new MixerTestFixture();
        MixerViewModel mixer = mixerFixture.Mixer;

        TaskCompletionSource<object?> firstCycle = TestPrivateAccess.InvokeNonPublic<TaskCompletionSource<object?>>(mixer, "EnterRefreshSettlementCycle");

        TestPrivateAccess.SetField(mixer, "_activeRefreshCount", 0);

        TaskCompletionSource<object?> secondCycle = TestPrivateAccess.InvokeNonPublic<TaskCompletionSource<object?>>(mixer, "EnterRefreshSettlementCycle");

        TestPrivateAccess.InvokeNonPublicStatic(typeof(MixerViewModel), "CompleteRefreshSettlementCycle", firstCycle);

        Assert.True(firstCycle.Task.IsCompleted);
        Assert.False(secondCycle.Task.IsCompleted);
        Assert.Same(secondCycle, TestPrivateAccess.GetField<TaskCompletionSource<object?>>(mixer, "_refreshSettlementTcs"));
    }

    [Fact]
    public void MarkActivationRefreshStale_WhenSessionsPresent_SetsFlag()
    {
        using var mixerFixture = new MixerTestFixture();
        MixerViewModel mixer = mixerFixture.Mixer;
        mixer.Sessions.Add(new AudioSessionItem("Spotify", 50f, isOutputEndpoint: false, isInputEndpoint: false, processId: 321));

        mixer.MarkActivationRefreshStale("test");

        Assert.True(mixer.RequiresActivationRefresh);
    }

    [Fact]
    public void TrimIdleState_ClearsActivationRefreshFlag()
    {
        using var mixerFixture = new MixerTestFixture();
        MixerViewModel mixer = mixerFixture.Mixer;
        mixer.Sessions.Add(new AudioSessionItem("Spotify", 50f, isOutputEndpoint: false, isInputEndpoint: false, processId: 321));
        mixer.MarkActivationRefreshStale("test");

        mixer.TrimIdleState();

        Assert.False(mixer.RequiresActivationRefresh);
    }
}

