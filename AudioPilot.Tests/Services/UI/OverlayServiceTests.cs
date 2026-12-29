using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.TestDoubles;
using NAudio.CoreAudioApi;

namespace AudioPilot.Tests.Services.UI;

public sealed class OverlayServiceTests
{
    [Theory]
    [InlineData(OverlayDeviceKind.Output, true, 3)]
    [InlineData(OverlayDeviceKind.Input, true, 3)]
    [InlineData(OverlayDeviceKind.Input, false, 1.4)]
    [InlineData(OverlayDeviceKind.Error, false, 3)]
    [InlineData(OverlayDeviceKind.Output, false, 1)]
    public void SwitchScopeIsImmediateAndObserversRequireEnoughTime(OverlayDeviceKind kind, bool excluded, double seconds)
    {
        using var clock = new ManualTimeProvider();
        var presenter = new RecordingOverlayPresenter();
        using var service = new OverlayService(action => action(), _ => presenter, clock: clock);
        service.UpdateDisplayOptions(OverlayPosition.Center, seconds, checkRoutingAfterSwitch: true);
        service.ShowSwitch(kind, "Switched", "Headset", excluded, _ => Task.FromResult(true), TestContext.Current.CancellationToken);

        Assert.Equal(1, presenter.ShowCount);
        if (excluded) Assert.Equal(SwitchHint.CommunicationsExcluded, Assert.Single(presenter.SwitchHints));
        else Assert.Empty(presenter.SwitchHints);
        Assert.False(clock.HasActiveTimer);
    }

    [Theory]
    [InlineData("opt-out")]
    [InlineData("current")]
    [InlineData("new-switch")]
    [InlineData("replacement")]
    [InlineData("expired")]
    [InlineData("disabled")]
    [InlineData("cancelled")]
    [InlineData("disposed")]
    public async Task PlaybackHintUpdatesOnlyItsOwnLiveResultWithoutRestartingTheTimer(string scenario)
    {
        using var clock = new ManualTimeProvider();
        using var stop = new CancellationTokenSource();
        var presenter = new RecordingOverlayPresenter();
        var pending = new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool defer = false;
        using var service = new OverlayService(action =>
        {
            if (defer) pending.TrySetResult(action);
            else action();
        }, _ => presenter, clock: clock);
        service.UpdateDisplayOptions(OverlayPosition.Center, 3, checkRoutingAfterSwitch: true);
        int checks = 0;
        service.ShowSwitch(OverlayDeviceKind.Output, "Switched output device", "Speakers", false, _ =>
        {
            Interlocked.Increment(ref checks);
            return Task.FromResult(true);
        }, stop.Token);
        Assert.Equal(1, presenter.ShowCount);
        clock.Advance(TimeSpan.FromMilliseconds(899));
        Assert.Equal(0, checks);
        defer = true;
        clock.Advance(TimeSpan.FromMilliseconds(1));
        Action apply = await pending.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        defer = false;
        Assert.Equal(1, checks);
        Assert.Empty(presenter.SwitchHints);
        switch (scenario)
        {
            case "opt-out": service.UpdateDisplayOptions(OverlayPosition.Center, 3); break;
            case "new-switch": service.CancelSwitchHint(); break;
            case "replacement": service.Show("Volume changed"); break;
            case "expired": clock.Advance(TimeSpan.FromSeconds(2)); break;
            case "disabled": service.UpdateEnabled(false); service.UpdateEnabled(true); break;
            case "cancelled": stop.Cancel(); break;
            case "disposed": service.Dispose(); break;
        }
        int shows = presenter.ShowCount;
        apply();
        if (scenario == "current") Assert.Equal(SwitchHint.Playback, Assert.Single(presenter.SwitchHints));
        else Assert.Empty(presenter.SwitchHints);
        Assert.Equal(shows, presenter.ShowCount);
        Assert.Equal(1, presenter.DeviceUpdateCount);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task OneOptionEnablesBothDirectionsAndRevokingItInvalidatesQueuedInputHints(bool revoke)
    {
        using var clock = new ManualTimeProvider();
        var presenter = new RecordingOverlayPresenter();
        var posted = new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool defer = false;
        using var service = new OverlayService(action =>
        {
            if (defer) posted.TrySetResult(action);
            else action();
        }, _ => presenter, clock: clock);
        service.UpdateDisplayOptions(OverlayPosition.Center, 3, checkRoutingAfterSwitch: true);
        Assert.True(service.CanCheckAfterSwitch(OverlayDeviceKind.Output));
        Assert.False(service.CanCheckAfterSwitch(OverlayDeviceKind.Error));
        service.ShowSwitch(OverlayDeviceKind.Input, "Switched input device", "Mic", false,
            _ => Task.FromResult(true), TestContext.Current.CancellationToken);
        defer = true;
        clock.Advance(TimeSpan.FromMilliseconds(900));
        var apply = await posted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        defer = false;
        if (revoke)
        {
            service.UpdateDisplayOptions(OverlayPosition.Center, 3);
            service.UpdateDisplayOptions(OverlayPosition.Center, 3, checkRoutingAfterSwitch: true);
        }
        apply();
        if (revoke) Assert.Empty(presenter.SwitchHints);
        else Assert.Equal(SwitchHint.Recording, Assert.Single(presenter.SwitchHints));
        Assert.Equal(1, presenter.ShowCount);
    }

    [Fact]
    public async Task OlderContentPresentedOutOfOrderCannotReceiveASwitchHint()
    {
        using var clock = new ManualTimeProvider();
        var presenter = new RecordingOverlayPresenter();
        var pending = new TaskCompletionSource<Action>(TaskCreationOptions.RunContinuationsAsynchronously);
        Action? first = null;
        int dispatchCount = 0;
        using var service = new OverlayService(action =>
        {
            switch (++dispatchCount)
            {
                case 1: first = action; break;
                case 2: action(); break;
                default: pending.TrySetResult(action); break;
            }
        }, _ => presenter, clock: clock);

        service.UpdateDisplayOptions(OverlayPosition.Center, 3, checkRoutingAfterSwitch: true);
        service.Show("Volume changed");
        service.ShowSwitch(OverlayDeviceKind.Output, "Switched output device", "Headphones", false, _ => Task.FromResult(true), TestContext.Current.CancellationToken);
        clock.Advance(TimeSpan.FromMilliseconds(900));
        Action apply = await pending.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.NotNull(first);
        first();
        apply();

        Assert.Equal(2, presenter.ShowCount);
        Assert.Empty(presenter.SwitchHints);
    }

    [Theory]
    [InlineData(OverlayDeviceKind.Output)]
    [InlineData(OverlayDeviceKind.Input)]
    public void VerifiedSwitchOnlySchedulesOneCheckWhenEnabled(OverlayDeviceKind kind)
    {
        using var clock = new ManualTimeProvider();
        var presenter = new RecordingOverlayPresenter();
        using var service = new OverlayService(action => action(), _ => presenter, clock: clock);
        using var audio = new AudioDeviceService();
        bool output = kind == OverlayDeviceKind.Output;
        using var receipt = ManualSwitchReceipt.Begin(output, "switch");
        void Show() => service.ShowSwitchResult(audio, kind, "Switched", "Headset", TestContext.Current.CancellationToken);

        ManualSwitchReceipt.Capture(output, "next", new() { [Role.Multimedia] = "old" });
        Show();
        Assert.Equal(SwitchHint.CommunicationsExcluded, Assert.Single(presenter.SwitchHints));
        Assert.False(clock.HasActiveTimer);

        service.UpdateDisplayOptions(OverlayPosition.Center, 3, checkRoutingAfterSwitch: true);
        ManualSwitchReceipt.Capture(output, "next", new() { [Role.Multimedia] = "old", [Role.Console] = "old", [Role.Communications] = "next" });
        Show();
        Assert.True(clock.HasActiveTimer);
        Show(); // Reconnect confirmation without another verified write.
        Assert.False(clock.HasActiveTimer);
    }

    [Fact]
    public void DefaultSettingsOnlyExplainTheRoleScope()
    {
        using var clock = new ManualTimeProvider();
        var presenter = new RecordingOverlayPresenter();
        using var service = new OverlayService(action => action(), _ => presenter, clock: clock);
        foreach (var kind in new[] { OverlayDeviceKind.Input, OverlayDeviceKind.Output })
        {
            service.ShowSwitch(kind, "Switched", "Headset", false,
                _ => Task.FromResult(true), TestContext.Current.CancellationToken);
            Assert.False(clock.HasActiveTimer);
            Assert.Empty(presenter.SwitchHints);
        }
        service.ShowSwitch(OverlayDeviceKind.Input, "Switched input device", "Mic", true,
            cancellationToken: TestContext.Current.CancellationToken);
        Assert.Equal(SwitchHint.CommunicationsExcluded, Assert.Single(presenter.SwitchHints));
        Assert.False(clock.HasActiveTimer);
    }

    [Fact]
    public void EnablingMediaPrivacyDismissesAnExistingTrackButLeavesUnrelatedFeedbackAlone()
    {
        var track = new RecordingOverlayPresenter();
        var replacement = new RecordingOverlayPresenter();
        int created = 0;
        using var service = new OverlayService(action => action(), _ => ++created == 1 ? track : replacement);
        service.ShowMediaTrack("Playing", "Private title", "Artist");
        service.UpdateDisplayOptions(OverlayPosition.Center, 3, hideMediaDetails: true);
        Assert.Equal(1, track.DisposeCount);
        service.UpdateDisplayOptions(OverlayPosition.Center, 3, hideMediaDetails: false);
        service.ShowMediaTrack("Playing", "Private title", "Artist");
        service.Show("Volume changed");
        service.UpdateDisplayOptions(OverlayPosition.Center, 3, hideMediaDetails: true);
        Assert.Equal(0, replacement.DisposeCount);
        Assert.Equal(2, created);
    }

    [Fact]
    public void QueuedMediaFeedbackRespectsPrivacyAtRequestAndPresentation()
    {
        var pending = new Queue<Action>();
        var presenter = new RecordingOverlayPresenter();
        using var service = new OverlayService(pending.Enqueue, _ => presenter);
        service.ShowMediaTrack("Playing", "Before", "Artist");
        service.UpdateDisplayOptions(OverlayPosition.Center, 3, hideMediaDetails: true);
        pending.Dequeue()();
        service.ShowMediaTrack("Paused", "During", "Site");
        service.UpdateDisplayOptions(OverlayPosition.Center, 3, hideMediaDetails: false);
        pending.Dequeue()();
        Assert.Equal(2, presenter.MediaMessages.Count);
        Assert.All(presenter.MediaMessages, item => Assert.Equal(("", null, null), (item.title, item.artist, item.detail)));
    }

    [Fact]
    public void PrivateMediaFeedbackKeepsActionAndSeekTimeWithoutSeedingTrackMetadata()
    {
        string? seed = null;
        var presenter = new RecordingOverlayPresenter();
        using var service = new OverlayService(action => action(), text => { seed = text; return presenter; });
        service.UpdateDisplayOptions(OverlayPosition.Center, 3, hideMediaDetails: true);
        service.ShowMediaTrack("Next track", "Private title", "Private site");
        Assert.DoesNotContain("Private", seed);
        Assert.Equal(("Next track", "", null, null), Assert.Single(presenter.MediaMessages));
        service.ShowMediaTrack("Seek forward", "Title", "Artist", "0:10");
        Assert.Equal(("Seek forward", "0:10", null, null), presenter.MediaMessages.Last());
        Assert.Empty(presenter.MediaArtworkRequests);
    }

    [Fact]
    public void RejectedNotificationsLeaveTheCurrentSwitchCheckArmed()
    {
        using var clock = new ManualTimeProvider();
        var presenter = new RecordingOverlayPresenter();
        using var service = new OverlayService(action => action(), _ => presenter, clock: clock);
        service.UpdateDisplayOptions(OverlayPosition.Center, 3, checkRoutingAfterSwitch: true);
        service.ShowSwitch(OverlayDeviceKind.Input, "Switched", "Mic", false, _ => Task.FromResult(true), TestContext.Current.CancellationToken);

        service.Show("Stale", isCurrent: static () => false);
        service.ShowMediaTrack("Playing", "Song", null, isCurrent: static () => false);
        var endpoint = new AudioEndpointStatus(AudioEndpointStatusKind.NoDevice);
        service.ShowAudioStatus(new(endpoint, endpoint), static () => false);
        Assert.Equal(1, presenter.ShowCount);
        Assert.True(clock.HasActiveTimer);

        service.ShowMediaTrack("Playing", "Song", null, isCurrent: static () => true);
        Assert.Equal(2, presenter.ShowCount);
        Assert.False(clock.HasActiveTimer);
    }

    [Fact]
    public void ADelayedSwitchCannotOverwriteNewerFeedbackOrAddAnOldScopeHint()
    {
        var queue = new Queue<Action>();
        var presenter = new RecordingOverlayPresenter();
        using var service = new OverlayService(queue.Enqueue, _ => presenter);
        service.ShowSwitch(OverlayDeviceKind.Output, "Switched", "Old", true, cancellationToken: TestContext.Current.CancellationToken);
        var stale = queue.Dequeue();
        service.ShowSwitch(OverlayDeviceKind.Input, "Switched", "New", false, cancellationToken: TestContext.Current.CancellationToken);
        queue.Dequeue()();
        stale();
        Assert.Equal("New", Assert.Single(presenter.Messages).deviceName);
        Assert.Empty(presenter.SwitchHints);
    }

    [Fact]
    public void CancelledReconnectCannotPresentAQueuedSwitch()
    {
        var queue = new Queue<Action>();
        var presenter = new RecordingOverlayPresenter();
        using var service = new OverlayService(queue.Enqueue, _ => presenter);
        using var stop = new CancellationTokenSource();
        service.ShowSwitch(OverlayDeviceKind.Input, "Switched", "Mic", true, cancellationToken: stop.Token);
        stop.Cancel();
        queue.Dequeue()();
        Assert.Empty(presenter.Messages);
        Assert.Empty(presenter.SwitchHints);
    }

    [Fact]
    public void TurningOffRoutingBeforePresentationStillShowsTheDeviceSwitch()
    {
        using var clock = new ManualTimeProvider();
        var queue = new Queue<Action>();
        var presenter = new RecordingOverlayPresenter();
        using var service = new OverlayService(queue.Enqueue, _ => presenter, clock: clock);
        service.UpdateDisplayOptions(OverlayPosition.Center, 3, checkRoutingAfterSwitch: true);
        service.ShowSwitch(OverlayDeviceKind.Output, "Switched", "Speakers", false, _ => Task.FromResult(true), TestContext.Current.CancellationToken);
        service.UpdateDisplayOptions(OverlayPosition.Center, 3);
        queue.Dequeue()();
        Assert.Equal(1, presenter.ShowCount);
        Assert.False(clock.HasActiveTimer);
    }

    [Fact]
    public async Task RoutingCheckCancelsQueuedWorkAtItsDisplayDeadline()
    {
        using var clock = new ManualTimeProvider();
        var presenter = new RecordingOverlayPresenter();
        using var service = new OverlayService(action => action(), _ => presenter, clock: clock);
        service.UpdateDisplayOptions(OverlayPosition.Center, 1.5, checkRoutingAfterSwitch: true);
        var started = new TaskCompletionSource<CancellationToken>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pending = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        service.ShowSwitch(OverlayDeviceKind.Input, "Switched", "Mic", false, token =>
        {
            started.SetResult(token);
            return pending.Task;
        }, TestContext.Current.CancellationToken);

        clock.Advance(TimeSpan.FromMilliseconds(900));
        var token = await started.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        clock.Advance(TimeSpan.FromMilliseconds(99));
        Assert.False(token.IsCancellationRequested);
        clock.Advance(TimeSpan.FromMilliseconds(1));
        pending.SetResult(true);
        Assert.True(token.IsCancellationRequested);
        Assert.Empty(presenter.SwitchHints);
    }

    [Fact]
    public void SwitchReplacedBeforeTheDelayNeverStartsAProbe()
    {
        using var clock = new ManualTimeProvider();
        var presenter = new RecordingOverlayPresenter();
        var queue = new Queue<Action>();
        using var service = new OverlayService(queue.Enqueue, _ => presenter, clock: clock);
        service.UpdateDisplayOptions(OverlayPosition.Center, 3, checkRoutingAfterSwitch: true);
        service.ShowSwitch(OverlayDeviceKind.Output, "Switched output device", "Speakers", false, _ => Task.FromResult(true), TestContext.Current.CancellationToken);
        service.CancelSwitchHint();
        queue.Dequeue()();
        Assert.False(clock.HasActiveTimer);

        service.ShowSwitch(OverlayDeviceKind.Output, "Switched output device", "Headphones", false, _ => Task.FromResult(true), TestContext.Current.CancellationToken);
        queue.Dequeue()();
        Assert.True(clock.HasActiveTimer);
        service.ShowMediaTrack("Playing", "Song", null);
        queue.Dequeue()();
        Assert.False(clock.HasActiveTimer);
        Assert.Empty(presenter.SwitchHints);
    }

    [Fact]
    public void ForegroundOverlayFirstUseSeedsThePresenterWithOnlyTheHeader()
    {
        var presenter = new RecordingOverlayPresenter();
        string? seed = null;
        using var service = new OverlayService(action => action(), initialMessage => { seed = initialMessage; return presenter; });
        string name = new('x', 2000);

        service.ShowForegroundApp("App muted", name, OverlayIcon.SpeakerMuted, null, default);

        Assert.Equal("App muted", seed);
        Assert.Equal((OverlayDeviceKind.Output, "App muted", name), Assert.Single(presenter.Messages));
    }

    [Fact]
    public async Task DisposalDuringPresenterCreationDoesNotLeaveAnOrphanOverlay()
    {
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var presenter = new RecordingOverlayPresenter();
        var service = new OverlayService(action => action(), _ =>
        {
            entered.SetResult();
            release.Task.GetAwaiter().GetResult();
            return presenter;
        });
        Task show = Task.Run(() => service.Show("Shutdown race"), TestContext.Current.CancellationToken);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Task disposal = Task.Run(service.Dispose, TestContext.Current.CancellationToken);
            await Task.Run(async () =>
            {
                while (service.IsOverlayEnabled()) await Task.Yield();
            }, TestContext.Current.CancellationToken).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            release.TrySetResult();
            await Task.WhenAll(show, disposal).WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
            Assert.False(service.HasPresenterForTests);
            Assert.Equal(0, presenter.ShowCount);
            Assert.Equal(1, presenter.DisposeCount);
        }
        finally
        {
            release.TrySetResult();
            await show;
            service.Dispose();
        }
    }

    [Fact]
    public void DelayedPresentationRetainsRequestTraceAndRestoresDispatchContext()
    {
        var queue = new Queue<Action>();
        string? presentationTrace = null;
        using var service = new OverlayService(queue.Enqueue, _ =>
        {
            presentationTrace = AudioPilot.Logging.OperationTrace.CurrentId;
            return new RecordingOverlayPresenter();
        });
        using (AudioPilot.Logging.OperationTrace.Start("request", id: "overlay-request"))
            service.Show("Audio status");
        Assert.Null(AudioPilot.Logging.OperationTrace.CurrentId);
        Assert.Single(queue)();
        Assert.Equal("overlay-request", presentationTrace);
        Assert.Null(AudioPilot.Logging.OperationTrace.CurrentId);
    }

    [Fact]
    public void InitiallyDisabled_DoesNotQueuePreparationOrShow_UntilEnabled()
    {
        var queue = new Queue<Action>();
        var presenter = new RecordingOverlayPresenter();
        int created = 0;
        using var service = new OverlayService(queue.Enqueue, _ => { created++; return presenter; }, initiallyEnabled: false);

        service.PrepareForFirstUse();
        service.ShowMediaTrack("Next track", "Song", "Artist");

        Assert.Empty(queue);
        Assert.Equal(0, created);

        service.UpdateEnabled(true);
        service.PrepareForFirstUse();
        Assert.Single(queue)();

        Assert.Equal(1, created);
        Assert.Equal(0, presenter.ShowCount);
    }

    [Fact]
    public void PrepareForFirstUse_CreatesOnceWithoutShowing_AndFirstHotkeyReusesPresenter()
    {
        int created = 0;
        var presenter = new RecordingOverlayPresenter();
        using var service = new OverlayService(action => action(), _ => { created++; return presenter; });

        service.PrepareForFirstUse();
        service.PrepareForFirstUse();

        Assert.Equal(1, created);
        Assert.Equal(0, presenter.ShowCount);
        service.ShowMediaTrack("Next track", "Song", "Artist");
        Assert.Equal(1, created);
        Assert.Equal(1, presenter.ShowCount);
        Assert.Equal(1, presenter.MediaUpdateCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void PrepareForFirstUse_QueuedBeforeDisableOrDispose_DoesNotCreatePresenter(bool dispose)
    {
        var queue = new Queue<Action>();
        int created = 0;
        using var service = new OverlayService(queue.Enqueue, _ => { created++; return new RecordingOverlayPresenter(); });
        service.PrepareForFirstUse();
        if (dispose)
        {
            service.Dispose();
        }
        else
        {
            service.UpdateEnabled(false);
        }
        while (queue.TryDequeue(out Action? action))
        {
            action();
        }
        Assert.False(service.HasPresenterForTests);
        Assert.Equal(0, created);
    }

    [Fact]
    public void PrepareForFirstUse_Failure_AllowsFirstShowToRetry()
    {
        int attempts = 0;
        var presenter = new RecordingOverlayPresenter();
        using var service = new OverlayService(action => action(), _ => ++attempts == 1
            ? throw new InvalidOperationException("Warmup failed")
            : presenter);
        service.PrepareForFirstUse();
        Assert.False(service.HasPresenterForTests);

        service.Show("Ready");
        Assert.Equal(2, attempts);
        Assert.Equal(1, presenter.ShowCount);
    }

    [Theory]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    [InlineData(double.NegativeInfinity)]
    public void UpdateDisplayOptions_NonFiniteDuration_UsesDefaultDuration(double duration)
    {
        var presenter = new RecordingOverlayPresenter();
        using var service = new OverlayService(dispatch: action => action(), presenterFactory: _ => presenter);

        service.UpdateDisplayOptions(OverlayPosition.Center, duration);
        service.Show("Safe duration");

        Assert.Equal(AudioPilot.Constants.AppConstants.Timing.OverlayAutoHideSeconds, presenter.DurationSeconds);
    }

    [Fact]
    public void Show_ReusesExistingPresenter_AcrossCalls()
    {
        int createdCount = 0;
        var presenter = new RecordingOverlayPresenter();

        var service = new OverlayService(
            dispatch: action => action(),
            presenterFactory: _ =>
            {
                createdCount++;
                return presenter;
            });

        service.Show("First");
        service.Show("Second");
        service.Show(OverlayActionStateKind.Disabled, "Hold-to-mute", "Microphone muted");
        service.Show(OverlayDeviceKind.Input, "Header", "Device");
        service.ShowMediaTrack("Skipped to next track", "Song", "Artist");

        Assert.True(service.HasPresenterForTests);
        Assert.Equal(1, createdCount);
        Assert.Equal(2, presenter.MessageUpdateCount);
        Assert.Equal(1, presenter.ActionUpdateCount);
        Assert.Equal("Microphone muted", Assert.Single(presenter.ActionDetails));
        Assert.Equal(1, presenter.DeviceUpdateCount);
        Assert.Equal(1, presenter.MediaUpdateCount);
        Assert.Equal(5, presenter.ShowCount);
        Assert.Equal(5, presenter.ApplyDisplayOptionsCount);
    }

    [Fact]
    public void Show_WhenDispatchUnavailable_DoesNotThrow()
    {
        var service = new OverlayService(
            dispatch: _ => throw new InvalidOperationException("Dispatcher unavailable"),
            presenterFactory: _ => new RecordingOverlayPresenter());

        service.Show("No dispatcher");

        Assert.False(service.HasPresenterForTests);
    }

    [Fact]
    public void UpdateDisplayOptions_AppliesToExistingPresenter()
    {
        var presenter = new RecordingOverlayPresenter();
        var service = new OverlayService(
            dispatch: action => action(),
            presenterFactory: _ => presenter);

        service.Show("init");
        service.UpdateDisplayOptions(OverlayPosition.Center, 4.2);

        Assert.True(service.HasPresenterForTests);
        Assert.Equal(2, presenter.ApplyDisplayOptionsCount);
    }

    [Fact]
    public void Show_WhenOverlayDisabled_DoesNotPresentUntilReenabled()
    {
        int createdCount = 0;
        var presenter = new RecordingOverlayPresenter();

        var service = new OverlayService(
            dispatch: action => action(),
            presenterFactory: _ =>
            {
                createdCount++;
                return presenter;
            });

        service.UpdateEnabled(false);
        service.Show("Suppressed");

        Assert.False(service.HasPresenterForTests);
        Assert.Equal(0, createdCount);
        Assert.Equal(0, presenter.ShowCount);

        service.UpdateEnabled(true);
        service.Show("Visible");

        Assert.True(service.HasPresenterForTests);
        Assert.Equal(1, createdCount);
        Assert.Equal(1, presenter.ShowCount);
    }

    [Fact]
    public void UpdateEnabled_WhenDisabledAfterUse_DisposesPresenters_AndRecreatesOnDemand()
    {
        var presenters = new List<RecordingOverlayPresenter>();
        var service = new OverlayService(
            dispatch: action => action(),
            presenterFactory: _ =>
            {
                var presenter = new RecordingOverlayPresenter();
                presenters.Add(presenter);
                return presenter;
            });

        service.Show("Visible");
        service.UpdateEnabled(false);

        Assert.False(service.HasPresenterForTests);
        RecordingOverlayPresenter firstPresenter = Assert.Single(presenters);
        Assert.Equal(1, firstPresenter.DisposeCount);

        service.UpdateEnabled(true);
        service.Show("Visible again");

        Assert.True(service.HasPresenterForTests);
        Assert.Equal(2, presenters.Count);
        Assert.Equal(1, presenters[1].ShowCount);
    }

    [Fact]
    public void ShowRoutine_UsesRoutinePresenterPath()
    {
        var presenter = new RecordingOverlayPresenter();
        var service = new OverlayService(
            dispatch: action => action(),
            presenterFactory: _ => presenter);

        service.ShowRoutine("Routine 1 - Output/Input", "Speakers", "Microphone");

        Assert.Equal(1, presenter.RoutineUpdateCount);
        Assert.Equal(1, presenter.ShowCount);
        Assert.Equal(1, presenter.ApplyDisplayOptionsCount);
    }

    [Fact]
    public void ShowRoutinePartial_UsesPartialRoutinePresenterPath()
    {
        var presenter = new RecordingOverlayPresenter();
        var service = new OverlayService(
            dispatch: action => action(),
            presenterFactory: _ => presenter);

        service.ShowRoutinePartial("Desk - Partial", "Speakers", null, null, "Microphone");

        Assert.Equal(1, presenter.RoutinePartialUpdateCount);
        Assert.Equal(1, presenter.ShowCount);
        Assert.Equal(1, presenter.ApplyDisplayOptionsCount);
    }

    [Fact]
    public void Show_ActionState_UsesActionPresenterPath()
    {
        var presenter = new RecordingOverlayPresenter();
        var service = new OverlayService(
            dispatch: action => action(),
            presenterFactory: _ => presenter);

        service.Show(OverlayActionStateKind.Enabled, "Output unmuted");

        var (stateKind, message) = Assert.Single(presenter.ActionMessages);
        Assert.Equal(OverlayActionStateKind.Enabled, stateKind);
        Assert.Equal("Output unmuted", message);
        Assert.Equal(1, presenter.ShowCount);
        Assert.Equal(1, presenter.ApplyDisplayOptionsCount);
    }

    [Fact]
    public void Dispose_DisposesCachedPresenters_AndClearsPresenterCache()
    {
        var presenters = new List<RecordingOverlayPresenter>();
        var service = new OverlayService(
            dispatch: action => action(),
            presenterFactory: _ =>
            {
                var presenter = new RecordingOverlayPresenter();
                presenters.Add(presenter);
                return presenter;
            });

        service.ShowStacked(
            [
                new OverlayService.OverlayStackItem(OverlayDeviceKind.Output, "Output", "Speakers"),
                new OverlayService.OverlayStackItem(OverlayDeviceKind.Input, "Input", "Mic")
            ]);

        service.Dispose();

        Assert.False(service.HasPresenterForTests);
        Assert.Equal(2, presenters.Count);
        Assert.All(presenters, presenter => Assert.Equal(1, presenter.DisposeCount));
    }

    [Fact]
    public void Show_AfterDispose_DoesNotRecreatePresenter()
    {
        int createdCount = 0;
        var service = new OverlayService(
            dispatch: action => action(),
            presenterFactory: _ =>
            {
                createdCount++;
                return new RecordingOverlayPresenter();
            });

        service.Dispose();
        service.Show("Too late");
        service.ShowMediaTrack("Current track", "Song", "Artist");

        Assert.Equal(0, createdCount);
        Assert.False(service.HasPresenterForTests);
    }

    [Fact]
    public void QueuedShow_WhenDisposedBeforeDispatch_DoesNotCreatePresenter()
    {
        Action? queuedAction = null;
        int createdCount = 0;
        var service = new OverlayService(
            dispatch: action => queuedAction = action,
            presenterFactory: _ =>
            {
                createdCount++;
                return new RecordingOverlayPresenter();
            });

        service.Show("Queued");
        service.Dispose();
        Assert.NotNull(queuedAction);
        queuedAction();

        Assert.Equal(0, createdCount);
        Assert.False(service.HasPresenterForTests);
    }

    [Fact]
    public void QueuedShow_WhenDisabledBeforeDispatch_DoesNotCreatePresenter()
    {
        Action? queuedAction = null;
        int createdCount = 0;
        var service = new OverlayService(
            dispatch: action => queuedAction = action,
            presenterFactory: _ =>
            {
                createdCount++;
                return new RecordingOverlayPresenter();
            });

        service.Show("Queued");
        service.UpdateEnabled(false);
        service.UpdateEnabled(true);
        Assert.NotNull(queuedAction);
        queuedAction();

        Assert.Equal(0, createdCount);
        Assert.False(service.HasPresenterForTests);
    }

    [Fact]
    public void QueuedStackedShow_UsesInvocationSnapshot()
    {
        Action? queuedAction = null;
        var presenters = new List<RecordingOverlayPresenter>();
        var items = new List<OverlayService.OverlayStackItem>
        {
            new(OverlayDeviceKind.Output, "Output", "Speakers"),
            new(OverlayDeviceKind.Input, "Input", "Mic"),
        };
        var service = new OverlayService(
            dispatch: action => queuedAction = action,
            presenterFactory: _ =>
            {
                var presenter = new RecordingOverlayPresenter();
                presenters.Add(presenter);
                return presenter;
            });

        service.ShowStacked(items);
        items.Clear();
        Assert.NotNull(queuedAction);
        queuedAction();

        Assert.Equal(2, presenters.Count);
        Assert.All(presenters, presenter => Assert.Equal(1, presenter.ShowCount));
    }

    [Fact]
    public void Show_WhenOverlayStackShrinks_DisposesUnusedPresenters()
    {
        var presenters = new List<RecordingOverlayPresenter>();
        var service = new OverlayService(
            dispatch: action => action(),
            presenterFactory: _ =>
            {
                var presenter = new RecordingOverlayPresenter();
                presenters.Add(presenter);
                return presenter;
            });

        service.ShowStacked(
            [
                new OverlayService.OverlayStackItem(OverlayDeviceKind.Output, "Output", "Speakers"),
                new OverlayService.OverlayStackItem(OverlayDeviceKind.Input, "Input", "Mic")
            ]);

        service.Show(OverlayDeviceKind.Error, "Failure", "Speakers");

        Assert.Equal(2, presenters.Count);
        Assert.Equal(0, presenters[0].DisposeCount);
        Assert.Equal(1, presenters[1].DisposeCount);
        Assert.Equal(2, presenters[0].ShowCount);
        Assert.Equal(1, presenters[1].ShowCount);
    }

    [Fact]
    public void ShowStacked_UsesCumulativeMeasuredAdvancesForVariableHeightCards()
    {
        int[] advances = [80, 125, 60];
        var presenters = new List<RecordingOverlayPresenter>();
        var service = new OverlayService(
            dispatch: action => action(),
            presenterFactory: _ =>
            {
                var presenter = new RecordingOverlayPresenter
                {
                    StackAdvancePixels = advances[presenters.Count],
                };
                presenters.Add(presenter);
                return presenter;
            });

        service.ShowStacked(
            [
                new OverlayService.OverlayStackItem(OverlayDeviceKind.Output, "First", "Tall output"),
                new OverlayService.OverlayStackItem(OverlayDeviceKind.Input, "Second", "Short input"),
                new OverlayService.OverlayStackItem(OverlayDeviceKind.Output, "Third", "Another output"),
            ]);

        Assert.Equal(0, Assert.Single(presenters[0].StackOffsets));
        Assert.Equal(80, Assert.Single(presenters[1].StackOffsets));
        Assert.Equal(205, Assert.Single(presenters[2].StackOffsets));
    }
}

