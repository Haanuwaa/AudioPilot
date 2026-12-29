using AudioPilot.Coordinators;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.TestDoubles;

namespace AudioPilot.Tests.Services;

public sealed class MediaSeekServiceTests
{
    [Theory]
    [InlineData(1, 4, 14)]
    [InlineData(1.5, 3, 15)]
    [InlineData(0.5, 3, 12)]
    [InlineData(1, 15, 20)]
    [InlineData(0, 4, 10)]
    [InlineData(-1, 4, 10)]
    [InlineData(double.NaN, 4, 10)]
    [InlineData(double.PositiveInfinity, 4, 10)]
    [InlineData(1, -4, 10)]
    public void DisplaySeconds_UsesFractionalCheckpointAndValidPlaybackClock(double rate, int age, long expected)
    {
        DateTimeOffset now = DateTimeOffset.UnixEpoch.AddDays(1);
        Assert.Equal(expected, MediaTimelinePosition.DisplaySeconds(TimeSpan.FromSeconds(10.75), TimeSpan.Zero,
            TimeSpan.FromSeconds(20), rate, now.AddSeconds(-age), now));
    }

    [Fact]
    public void DisplaySeconds_KeepsReportedPositionForLiveOrUnusableTimelines()
    {
        DateTimeOffset now = DateTimeOffset.UnixEpoch.AddDays(1);
        DateTimeOffset updated = now.AddSeconds(-5);
        TimeSpan end = TimeSpan.FromSeconds(20);
        long Display(TimeSpan start, TimeSpan stop, DateTimeOffset at) =>
            MediaTimelinePosition.DisplaySeconds(TimeSpan.FromSeconds(10.75), start, stop, 1, at, now);

        Assert.Equal(10, Display(TimeSpan.Zero, TimeSpan.Zero, updated));
        Assert.Equal(10, Display(TimeSpan.Zero, TimeSpan.MaxValue, updated));
        Assert.Equal(10, Display(TimeSpan.FromSeconds(5), end, updated));
        Assert.Equal(10, Display(TimeSpan.Zero, TimeSpan.FromSeconds(8), updated));
        Assert.Equal(10, Display(TimeSpan.Zero, end, default));
        Assert.Equal(10, Display(TimeSpan.Zero, end, DateTimeOffset.UnixEpoch));
    }

    [Theory]
    [InlineData(false, "fault")]
    [InlineData(true, "fault")]
    [InlineData(false, "unsupported")]
    [InlineData(true, "unsupported")]
    [InlineData(false, "server-died")]
    [InlineData(true, "server-died")]
    [InlineData(false, "not-implemented")]
    [InlineData(true, "not-implemented")]
    public async Task SubmissionFaults_DistinguishUnknownOutcomesFromDefiniteRejection(bool synchronous, string failure)
    {
        Exception exception = failure switch
        {
            "unsupported" => new NotSupportedException("Outcome unavailable"),
            "server-died" => new System.Runtime.InteropServices.COMException("Reply unavailable", unchecked((int)0x80010007)),
            "not-implemented" => new System.Runtime.InteropServices.COMException("Unsupported operation", unchecked((int)0x80004001)),
            _ => new InvalidOperationException("Reply unavailable"),
        };
        var session = new Session
        {
            Send = () => synchronous ? throw exception : Task.FromException<bool>(exception),
        };
        var service = new MediaSeekService(_ => Task.FromResult<IMediaSeekSession?>(session), new Clock());

        MediaSeekResult result = await service.SeekAsync(10, TestContext.Current.CancellationToken);

        Assert.False(result.Success);
        Assert.Equal(failure == "not-implemented" ? "media-seek-rejected" : "media-seek-unconfirmed", result.Code);
        Assert.Equal(failure == "not-implemented" ? "Player could not seek" : "Seek result unknown", result.Message);
        Assert.Single(session.Targets);
        session.Send = () => Task.FromResult(true);
        Assert.Equal(40, (await service.SeekAsync(10, TestContext.Current.CancellationToken)).TargetPositionSeconds);
    }

    [Fact]
    public async Task UnsupportedDiscovery_RemainsUnavailableBeforeSubmission()
    {
        var service = new MediaSeekService(_ => throw new NotSupportedException("No unambiguous session"));
        Assert.Equal("media-seek-unavailable", (await service.SeekAsync(10, TestContext.Current.CancellationToken)).Code);
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task Selection_NeverSeeksAnotherPlayerWhenCurrentIsUnsupportedOrPlaybackIsAmbiguous(
        bool hasCurrent, bool streamPlaying)
    {
        var stream = new Session();
        stream.Timeline = stream.Timeline with { IsPlaying = streamPlaying, CanSeek = false, Maximum = TimeSpan.Zero };
        var player = new Session();
        player.Timeline = player.Timeline with { IsPlaying = true };
        var service = new MediaSeekService(_ => Task.FromResult<IMediaSeekSession?>(MediaKeyHelper.SelectSingleMediaSession(
            [stream, player], hasCurrent ? stream : null, session => session.Timeline.IsPlaying).Session), new Clock());

        MediaSeekResult result = await service.SeekAsync(10, TestContext.Current.CancellationToken);

        Assert.Empty(stream.Targets);
        if (hasCurrent || streamPlaying)
        {
            Assert.Equal("media-seek-unavailable", result.Code);
            Assert.Empty(player.Targets);
        }
        else
        {
            Assert.True(result.Success);
            Assert.Equal(TimeSpan.FromSeconds(40).Ticks, Assert.Single(player.Targets));
        }
    }

    [Theory]
    [InlineData(0)]
    [InlineData(30)]
    public async Task Selection_MissingCurrentTimelineNeverSeeksAnotherPlayingApp(int position)
    {
        var browser = new Session();
        var valid = browser.Timeline with { IsPlaying = true };
        browser.Timeline = valid with { Position = TimeSpan.FromSeconds(position), Maximum = TimeSpan.Zero };
        var other = new Session { Timeline = valid };
        var service = new MediaSeekService(_ => Task.FromResult<IMediaSeekSession?>(MediaKeyHelper.SelectSingleMediaSession(
            [browser, other], browser, session => session.Timeline.IsPlaying).Session), new Clock());

        var missing = await service.SeekAsync(10, TestContext.Current.CancellationToken);

        Assert.Equal("media-seek-timeline-unavailable", missing.Code);
        Assert.Empty(browser.Targets);
        Assert.Empty(other.Targets);
        browser.Timeline = valid;
        Assert.True((await service.SeekAsync(10, TestContext.Current.CancellationToken)).Success);
        Assert.Equal(TimeSpan.FromSeconds(40).Ticks, Assert.Single(browser.Targets));
        Assert.Empty(other.Targets);
    }

    private static readonly DateTimeOffset Now = new(2026, 9, 12, 12, 0, 0, TimeSpan.Zero);

    private sealed class Clock : TimeProvider
    {
        public DateTimeOffset NowUtc { get; set; } = Now;
        public override DateTimeOffset GetUtcNow() => NowUtc;
    }

    private sealed class Session : IMediaSeekSession
    {
        public bool IsPresent { get; set; } = true;
        public Task<bool> IsPresentAsync(CancellationToken cancellationToken) => Task.FromResult(IsPresent);
        public object Identity { get; set; } = new();
        public MediaSeekTimeline Timeline { get; set; } = new(true, false, 1, TimeSpan.FromSeconds(30),
            TimeSpan.Zero, TimeSpan.FromSeconds(100), Now, new("Track", "Artist", "Album", 1));
        public List<long> Targets { get; } = [];
        public Func<Task<bool>> Send { get; set; } = () => Task.FromResult(true);
        public Task<MediaSeekTimeline> ReadAsync(CancellationToken cancellationToken) => Task.FromResult(Timeline);
        public Task<bool> SeekAsync(long positionTicks)
        {
            Targets.Add(positionTicks);
            return Send();
        }
    }

    [Theory]
    [InlineData(10, 40)]
    [InlineData(-10, 20)]
    [InlineData(3600, 100)]
    [InlineData(-3600, 0)]
    public async Task SeeksInTicksAndClampsToRange(int offset, double expected)
    {
        var session = new Session();
        var service = new MediaSeekService(_ => Task.FromResult<IMediaSeekSession?>(session), new Clock());

        MediaSeekResult result = await service.SeekAsync(offset, TestContext.Current.CancellationToken);

        Assert.True(result.Success);
        Assert.Equal(expected, result.TargetPositionSeconds);
        Assert.Equal(30, result.PreviousPositionSeconds);
        Assert.Equal(TimeSpan.FromSeconds(expected).Ticks, Assert.Single(session.Targets));
    }

    [Fact]
    public async Task FractionalSeeksReuseTheAcceptedPositionInBothDirections()
    {
        var session = new Session();
        var service = new MediaSeekService(_ => Task.FromResult<IMediaSeekSession?>(session), new Clock());
        CancellationToken token = TestContext.Current.CancellationToken;

        MediaSeekResult forward = await service.SeekAsync(0.5m, token);
        MediaSeekResult nudge = await service.SeekAsync(0.1m, token);
        MediaSeekResult backward = await service.SeekAsync(-1.5m, token);

        Assert.Equal([305_000_000L, 306_000_000L, 291_000_000L], session.Targets);
        Assert.Equal("0:30.0 → 0:30.5 (+0.5s)", forward.PositionChangeText);
        Assert.Equal("0:30.5 → 0:30.6 (+0.1s)", nudge.PositionChangeText);
        Assert.Equal("0:30.6 → 0:29.1 (-1.5s)", backward.PositionChangeText);
    }

    [Theory]
    [InlineData(true, 2, 50)]
    [InlineData(false, 2, 40)]
    [InlineData(true, 0.5, 42.5)]
    public async Task ProjectsPlayingPositionUsingTimestampAndRate(bool playing, double rate, double expected)
    {
        var session = new Session();
        session.Timeline = session.Timeline with { IsPlaying = playing, PlaybackRate = rate, UpdatedAt = Now.AddSeconds(-5) };
        var service = new MediaSeekService(_ => Task.FromResult<IMediaSeekSession?>(session), new Clock());

        Assert.Equal(expected, (await service.SeekAsync(10, TestContext.Current.CancellationToken)).TargetPositionSeconds);
    }

    [Fact]
    public async Task SeekFeedbackKeepsMetadataFromTheCommandedTrack()
    {
        var session = new Session();
        MediaSeekTrackIdentity? track = session.Timeline.TrackIdentity;
        session.Send = () =>
        {
            session.Timeline = session.Timeline with { TrackIdentity = new("Different song", "Other artist", "Album", 2) };
            return Task.FromResult(true);
        };
        var service = new MediaSeekService(_ => Task.FromResult<IMediaSeekSession?>(session), new Clock());

        MediaSeekResult result = await service.SeekAsync(10, TestContext.Current.CancellationToken);

        Assert.Equal(track, result.Track);
        Assert.Equal("0:30 → 0:40", result.PositionChangeText);
    }

    [Theory]
    [InlineData(3599, 10, "59:59 → 1:00:09")]
    [InlineData(3605, -10, "1:00:05 → 59:55")]
    [InlineData(90060, 10, "25:01:00 → 25:01:10")]
    public async Task SeekFeedbackFormatsLongMediaWithoutWrappingHours(int position, int offset, string expected)
    {
        var session = new Session();
        session.Timeline = session.Timeline with { Position = TimeSpan.FromSeconds(position), Maximum = TimeSpan.FromDays(2) };
        var service = new MediaSeekService(_ => Task.FromResult<IMediaSeekSession?>(session), new Clock());

        Assert.Equal(expected, (await service.SeekAsync(offset, TestContext.Current.CancellationToken)).PositionChangeText);
    }

    [Fact]
    public async Task RepeatedPressesAccumulateAndDirectionCanReverseBeforeTimelineAcknowledgement()
    {
        var session = new Session();
        var service = new MediaSeekService(_ => Task.FromResult<IMediaSeekSession?>(session), new Clock());

        await service.SeekAsync(10, TestContext.Current.CancellationToken);
        await service.SeekAsync(10, TestContext.Current.CancellationToken);
        await service.SeekAsync(-5, TestContext.Current.CancellationToken);

        Assert.Equal([40d, 50d, 45d], session.Targets.Select(t => TimeSpan.FromTicks(t).TotalSeconds));
    }

    [Theory]
    [InlineData(false, false, "media-playback-already-in-state", 50)]
    [InlineData(true, false, "media-playback-unsupported", 50)]
    [InlineData(true, true, "media-playback-confirmed", 40)]
    public async Task ExplicitPlaybackInvalidatesPendingSeekOnlyWhenARequestIsSent(bool initiallyPlaying, bool canPause, string expectedCode, double expectedPosition)
    {
        var session = new Session();
        session.Timeline = session.Timeline with { IsPlaying = initiallyPlaying };
        var playbackSession = new FakeMediaPlaybackSession { Status = FakeMediaPlaybackSession.Desired(initiallyPlaying), CanPause = canPause };
        using var overlay = new OverlayService(action => action(), _ => new RecordingOverlayPresenter());
        var coordinator = new AppAudioCommandCoordinator(null!, overlay, new MediaOverlayCommandService(), Logger.Instance, () => new Settings(),
            mediaSeekService: new MediaSeekService(_ => Task.FromResult<IMediaSeekSession?>(session), new Clock()),
            mediaPlaybackService: playbackSession.CreateService());

        try
        {
            Assert.Equal(40, (await coordinator.MediaSeekAsync(false, 10, cancellationToken: TestContext.Current.CancellationToken)).TargetPositionSeconds);
            MediaPlaybackResult playback = await coordinator.MediaSetPlayingAsync(false, cancellationToken: TestContext.Current.CancellationToken);
            Assert.Equal(expectedCode, playback.Code);
            Assert.Equal(initiallyPlaying && canPause, playback.RequestSent);
            Assert.Equal(expectedPosition, (await coordinator.MediaSeekAsync(false, 10, cancellationToken: TestContext.Current.CancellationToken)).TargetPositionSeconds);
        }
        finally
        {
            await coordinator.ShutdownAsync();
        }
    }

    [Theory]
    [InlineData("track")]
    [InlineData("session")]
    [InlineData("external-seek")]
    [InlineData("navigation")]
    [InlineData("range")]
    [InlineData("metadata-missing")]
    public async Task ChangedContextDiscardsUnacknowledgedPosition(string change)
    {
        var session = new Session();
        var clock = new Clock();
        var service = new MediaSeekService(_ => Task.FromResult<IMediaSeekSession?>(session), clock);
        await service.SeekAsync(10, TestContext.Current.CancellationToken);
        switch (change)
        {
            case "track": session.Timeline = session.Timeline with { TrackIdentity = new("Other", "Artist", "Album", 2) }; break;
            case "session": session.Identity = new(); break;
            case "external-seek": session.Timeline = session.Timeline with { Position = TimeSpan.FromSeconds(5), UpdatedAt = Now.AddMilliseconds(1) }; break;
            case "navigation": service.InvalidatePosition(); break;
            case "range": session.Timeline = session.Timeline with { Minimum = TimeSpan.FromSeconds(2) }; break;
            case "metadata-missing": session.Timeline = session.Timeline with { TrackIdentity = null }; break;
        }

        Assert.Equal(change == "external-seek" ? 15d : 40d, (await service.SeekAsync(10, TestContext.Current.CancellationToken)).TargetPositionSeconds);
    }

    [Fact]
    public async Task RepeatedPressesDoNotExtendStalePositionLifetime()
    {
        var session = new Session();
        var clock = new Clock();
        var service = new MediaSeekService(_ => Task.FromResult<IMediaSeekSession?>(session), clock);
        await service.SeekAsync(10, TestContext.Current.CancellationToken);
        clock.NowUtc = Now.AddSeconds(1);
        await service.SeekAsync(10, TestContext.Current.CancellationToken);
        clock.NowUtc = Now.AddSeconds(2.1);

        Assert.Equal("media-seek-position-pending", (await service.SeekAsync(10, TestContext.Current.CancellationToken)).Code);
        Assert.Equal("media-seek-position-pending", (await service.SeekAsync(10, TestContext.Current.CancellationToken)).Code);
        Assert.Equal(2, session.Targets.Count);

        session.Timeline = session.Timeline with { Position = TimeSpan.FromSeconds(50), UpdatedAt = clock.NowUtc };
        Assert.Equal(60, (await service.SeekAsync(10, TestContext.Current.CancellationToken)).TargetPositionSeconds);
    }

    [Fact]
    public async Task RejectedFollowupPreservesLastAcceptedPosition()
    {
        var session = new Session();
        var service = new MediaSeekService(_ => Task.FromResult<IMediaSeekSession?>(session), new Clock());
        await service.SeekAsync(10, TestContext.Current.CancellationToken);
        session.Send = () => Task.FromResult(false);
        Assert.Equal("media-seek-rejected", (await service.SeekAsync(10, TestContext.Current.CancellationToken)).Code);
        session.Send = () => Task.FromResult(true);

        Assert.Equal(50, (await service.SeekAsync(10, TestContext.Current.CancellationToken)).TargetPositionSeconds);
    }

    [Fact]
    public async Task AcknowledgedTimelineDoesNotDoubleCountPriorSeek()
    {
        var session = new Session();
        var service = new MediaSeekService(_ => Task.FromResult<IMediaSeekSession?>(session), new Clock());
        await service.SeekAsync(10, TestContext.Current.CancellationToken);
        session.Timeline = session.Timeline with { Position = TimeSpan.FromSeconds(40), UpdatedAt = Now.AddMilliseconds(1) };

        Assert.Equal(50, (await service.SeekAsync(10, TestContext.Current.CancellationToken)).TargetPositionSeconds);
    }

    [Theory]
    [InlineData(false, 0, 100)]
    [InlineData(true, 0, 0)]
    [InlineData(true, 50, 20)]
    [InlineData(true, -1, 20)]
    public async Task UnsupportedOrInvalidTimelineNeverSends(bool enabled, int min, int max)
    {
        var session = new Session();
        session.Timeline = session.Timeline with { CanSeek = enabled, Minimum = TimeSpan.FromSeconds(min), Maximum = TimeSpan.FromSeconds(max) };
        var service = new MediaSeekService(_ => Task.FromResult<IMediaSeekSession?>(session), new Clock());

        Assert.Equal(enabled ? "media-seek-timeline-unavailable" : "media-seek-unavailable",
            (await service.SeekAsync(10, TestContext.Current.CancellationToken)).Code);
        Assert.Empty(session.Targets);
    }

    [Fact]
    public async Task MissingTimelineAfterAcceptedSeekIsDiagnosedAndFreshTimelineRestoresSeeking()
    {
        var session = new Session();
        var clock = new Clock();
        using var logs = TestLoggerScope.CreateInMemory("seek-timeline.log", LogLevel.Info);
        var service = new MediaSeekService(_ => Task.FromResult<IMediaSeekSession?>(session), clock, logs.Logger);
        await service.SeekAsync(10, TestContext.Current.CancellationToken);
        MediaSeekTimeline valid = session.Timeline;
        session.Timeline = valid with { Position = TimeSpan.Zero, Maximum = TimeSpan.Zero };

        MediaSeekResult missing = await service.SeekAsync(10, TestContext.Current.CancellationToken);

        Assert.False(missing.Success);
        Assert.Equal("media-seek-timeline-unavailable", missing.Code);
        Assert.Equal("Player timeline unavailable", missing.Message);
        Assert.Null(missing.TargetPositionSeconds);
        Assert.Single(session.Targets);
        clock.NowUtc = Now.AddSeconds(10);
        session.Timeline = valid with { Position = TimeSpan.FromSeconds(55), UpdatedAt = clock.NowUtc };
        Assert.Equal(65, (await service.SeekAsync(10, TestContext.Current.CancellationToken)).TargetPositionSeconds);
        Assert.Equal([40d, 65d], session.Targets.Select(t => TimeSpan.FromTicks(t).TotalSeconds));
        string logText = logs.DisposeAndReadLogText();
        Assert.Contains("media-seek-timeline-unavailable", logText);
        Assert.Contains("maximumSeconds=0.000", logText);
        Assert.DoesNotContain("Artist", logText);
    }

    [Fact]
    public async Task MovingLiveWindowClampsBackwardSeekToItsEarliestAvailablePosition()
    {
        var session = new Session();
        session.Timeline = session.Timeline with { Minimum = TimeSpan.FromSeconds(25) };
        var service = new MediaSeekService(_ => Task.FromResult<IMediaSeekSession?>(session), new Clock());

        Assert.Equal(25, (await service.SeekAsync(-10, TestContext.Current.CancellationToken)).TargetPositionSeconds);
        Assert.Equal("media-seek-limit", (await service.SeekAsync(-10, TestContext.Current.CancellationToken)).Code);
        Assert.Single(session.Targets);
    }

    [Fact]
    public async Task MissingSessionHasDistinctFeedback()
    {
        var service = new MediaSeekService(_ => Task.FromResult<IMediaSeekSession?>(null));
        Assert.Equal("media-seek-no-session", (await service.SeekAsync(10, TestContext.Current.CancellationToken)).Code);
    }

    [Theory]
    [InlineData(false, "media-seek-timeout")]
    [InlineData(true, "media-seek-unconfirmed")]
    public async Task SeekDeadlineUsesInjectedClockBeforeAndAfterSubmission(bool submit, string expectedCode)
    {
        using var clock = new ManualTimeProvider();
        var waiting = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var pendingSession = new TaskCompletionSource<IMediaSeekSession?>(TaskCreationOptions.RunContinuationsAsynchronously);
        var pendingSeek = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new Session { Send = () => { waiting.TrySetResult(); return pendingSeek.Task; } };
        var service = new MediaSeekService(_ =>
        {
            if (submit) return Task.FromResult<IMediaSeekSession?>(session);
            waiting.TrySetResult();
            return pendingSession.Task;
        }, clock);

        Task<MediaSeekResult> seek = service.SeekAsync(10, TestContext.Current.CancellationToken);
        await waiting.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.False(seek.IsCompleted);
        clock.Advance(TimeSpan.FromSeconds(2));

        Assert.Equal(expectedCode, (await seek.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken)).Code);
        Assert.Equal(submit ? 1 : 0, session.Targets.Count);
        pendingSession.TrySetResult(null);
        pendingSeek.TrySetResult(false);
    }

    [Fact]
    public async Task RejectionDoesNotAdvanceCachedPosition()
    {
        var session = new Session { Send = () => Task.FromResult(false) };
        var service = new MediaSeekService(_ => Task.FromResult<IMediaSeekSession?>(session), new Clock());
        Assert.Equal("media-seek-rejected", (await service.SeekAsync(10, TestContext.Current.CancellationToken)).Code);
        session.Send = () => Task.FromResult(true);
        Assert.Equal(40, (await service.SeekAsync(10, TestContext.Current.CancellationToken)).TargetPositionSeconds);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RemovedSessionReleasesPendingSeek_WithoutUsingItsLateResult(bool lateFault)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        using var canceled = new CancellationTokenSource();
        var oldSession = new Session { Send = () => { canceled.Cancel(); return completion.Task; } };
        Session selected = oldSession;
        var service = new MediaSeekService(_ => Task.FromResult<IMediaSeekSession?>(selected), new Clock());
        try
        {
            Assert.Equal("media-seek-unconfirmed", (await service.SeekAsync(10, canceled.Token)).Code);
            selected = new Session();
            Assert.Equal("media-seek-busy", (await service.SeekAsync(10, TestContext.Current.CancellationToken)).Code);
            Assert.Empty(selected.Targets);

            oldSession.IsPresent = false;
            Assert.Equal(40, (await service.SeekAsync(10, TestContext.Current.CancellationToken)).TargetPositionSeconds);
            if (lateFault) completion.SetException(new InvalidOperationException("Retired player failed"));
            else completion.SetResult(true);
            Assert.Equal(50, (await service.SeekAsync(10, TestContext.Current.CancellationToken)).TargetPositionSeconds);
            Assert.Single(oldSession.Targets);
            Assert.Equal(2, selected.Targets.Count);
        }
        finally
        {
            completion.TrySetResult(false);
        }
    }

    [Fact]
    public async Task UncertainSubmissionBlocksAdditionalSeekUntilOriginalCompletes()
    {
        var submitted = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new Session { Send = () => { submitted.SetResult(); return completion.Task; } };
        var service = new MediaSeekService(_ => Task.FromResult<IMediaSeekSession?>(session), new Clock());
        using var cancel = new CancellationTokenSource();
        Task<MediaSeekResult> first = service.SeekAsync(10, cancel.Token);
        await submitted.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        cancel.Cancel();

        Assert.Equal("media-seek-unconfirmed", (await first).Code);
        Assert.Equal("media-seek-busy", (await service.SeekAsync(10, TestContext.Current.CancellationToken)).Code);
        Assert.Single(session.Targets);
        completion.SetResult(true);
        session.Send = () => Task.FromResult(true);
        Assert.True((await service.SeekAsync(10, TestContext.Current.CancellationToken)).Success);
    }

    [Theory]
    [InlineData("unchanged")]
    [InlineData("expired")]
    [InlineData("navigation")]
    [InlineData("track")]
    public async Task LateAcceptedSeekUsesOnlyCurrentPositionEvidence(string context)
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new Session { Send = () => completion.Task };
        var clock = new Clock();
        var service = new MediaSeekService(_ => Task.FromResult<IMediaSeekSession?>(session), clock);
        using var cancellation = new CancellationTokenSource();
        Task<MediaSeekResult> first = service.SeekAsync(10, cancellation.Token);
        Assert.Single(session.Targets);
        cancellation.Cancel();
        Assert.Equal("media-seek-unconfirmed", (await first).Code);

        switch (context)
        {
            case "expired": clock.NowUtc = Now.AddSeconds(3); break;
            case "navigation": service.InvalidatePosition(); break;
            case "track": session.Timeline = session.Timeline with { TrackIdentity = new("Other", "Artist", "Album", 2) }; break;
        }
        completion.SetResult(true);
        session.Send = () => Task.FromResult(true);
        MediaSeekResult next = await service.SeekAsync(10, TestContext.Current.CancellationToken);
        if (context == "expired")
        {
            Assert.Equal("media-seek-position-pending", next.Code);
            Assert.Single(session.Targets);
        }
        else
        {
            Assert.Equal(context == "unchanged" ? 50d : 40d, next.TargetPositionSeconds);
            Assert.Equal(2, session.Targets.Count);
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task QueuedSeekFeedbackIsDiscardedWhenAudioStatusSupersedesIt(bool accepted)
    {
        var queue = new System.Collections.Concurrent.ConcurrentQueue<Action>();
        var presenter = new RecordingOverlayPresenter();
        using var overlay = new OverlayService(queue.Enqueue, _ => presenter);
        var session = new Session { Send = () => Task.FromResult(accepted) };
        var coordinator = new AppAudioCommandCoordinator(null!, overlay, new MediaOverlayCommandService(), Logger.Instance,
            () => new Settings(), mediaSeekService: new MediaSeekService(_ => Task.FromResult<IMediaSeekSession?>(session), new Clock()),
            audioStatusReader: () => new(new(AudioEndpointStatusKind.NoDevice), new(AudioEndpointStatusKind.NoDevice)));
        try
        {
            await coordinator.MediaSeekAsync(false, 10, cancellationToken: TestContext.Current.CancellationToken);
            coordinator.ShowAudioStatus();
            while (queue.TryDequeue(out Action? action)) action();
            Assert.Single(presenter.AudioStatusSnapshots);
            Assert.Empty(presenter.MediaMessages);
            Assert.Empty(presenter.Messages);
            Assert.Equal(1, presenter.ShowCount);
        }
        finally { await coordinator.ShutdownAsync(); }
    }

    [Fact]
    public async Task QueuedCancellationDoesNotSendOrDiscardFirstAcceptedPosition()
    {
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new Session { Send = () => completion.Task };
        var service = new MediaSeekService(_ => Task.FromResult<IMediaSeekSession?>(session), new Clock());
        Task<MediaSeekResult> first = service.SeekAsync(10, TestContext.Current.CancellationToken);
        using var cancel = new CancellationTokenSource();
        Task<MediaSeekResult> second = service.SeekAsync(10, cancel.Token);
        cancel.Cancel();
        Assert.Equal("media-seek-canceled", (await second).Code);
        completion.SetResult(true);
        await first;
        session.Send = () => Task.FromResult(true);

        Assert.Equal(50, (await service.SeekAsync(10, TestContext.Current.CancellationToken)).TargetPositionSeconds);
        Assert.Equal(2, session.Targets.Count);
    }

    [Fact]
    public void EffectiveCycleAlwaysIncludesTheSavedStepOnceEvenWithEightOtherChoices()
    {
        const string full = "5s; 10s; 15s; 2s; 30s; 1m; 1s; 2m";
        Assert.Equal([1m, 2m, 5m, 10m, 12m, 15m, 30m, 60m, 120m], MediaSeekStep.EffectiveCycle(full, 12));
        Assert.Equal([1m, 2m, 5m, 10m, 15m, 30m, 60m, 120m], MediaSeekStep.EffectiveCycle(full, 15));
        Assert.Equal([0.1m, 5m, 10m, 30m, 60m], MediaSeekStep.EffectiveCycle("invalid", 0.1m));
    }

    [Fact]
    public async Task CyclingWrapsWithoutChangingPlaybackOrTheSavedStepAndResetsOnRelevantEdits()
    {
        var presenter = new RecordingOverlayPresenter();
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        using var overlay = new OverlayService(action => action(), _ => presenter);
        var settings = new Settings();
        var coordinator = new AppAudioCommandCoordinator(audio, overlay, new MediaOverlayCommandService(), Logger.Instance, () => settings);
        try
        {
            Assert.Equal(10m, coordinator.GetSeekStep(SeekStepOperation.Current));
            Assert.Equal(30m, coordinator.GetSeekStep(SeekStepOperation.Cycle, showOverlay: true));
            Assert.Equal(("Seek step", "30s", null, null), Assert.Single(presenter.MediaMessages));
            Assert.Equal(60m, coordinator.GetSeekStep(SeekStepOperation.Cycle));
            Assert.Equal(5m, coordinator.GetSeekStep(SeekStepOperation.Cycle));
            Assert.Equal(10m, settings.Hotkeys.Media.SeekStepSeconds);
            settings = settings.Clone();
            Assert.Equal(5m, coordinator.GetSeekStep(SeekStepOperation.Current));
            coordinator.ApplySeekSettings(settings.Hotkeys.Media);
            Assert.Equal(5m, coordinator.GetSeekStep(SeekStepOperation.Current));
            var edited = HotkeysMediaSettings.Clone(settings.Hotkeys.Media);
            edited.SeekCycleSteps = "10s; 15s";
            coordinator.ApplySeekSettings(edited);
            coordinator.ApplySeekSettings(settings.Hotkeys.Media);
            Assert.Equal(10m, coordinator.GetSeekStep(SeekStepOperation.Current));
            Assert.Equal(30m, coordinator.GetSeekStep(SeekStepOperation.Cycle));
            Assert.Equal(10m, coordinator.GetSeekStep(SeekStepOperation.Reset));

            settings.Hotkeys.Media.SeekCycleSteps = "1m; 500ms";
            Assert.Equal(60m, coordinator.GetSeekStep(SeekStepOperation.Cycle));
            Assert.Equal(0.5m, coordinator.GetSeekStep(SeekStepOperation.Cycle));
            Assert.Equal(10m, coordinator.GetSeekStep(SeekStepOperation.Cycle));
            Assert.Equal(60m, coordinator.GetSeekStep(SeekStepOperation.Cycle));
            settings.Hotkeys.Media.SeekStepSeconds = 15;
            Assert.Equal(15m, coordinator.GetSeekStep(SeekStepOperation.Current));
            Assert.Equal(60m, coordinator.GetSeekStep(SeekStepOperation.Cycle));
            settings.Hotkeys.Media.CycleSeekStep = "Ctrl+Alt+S";
            Assert.Equal(15m, coordinator.GetSeekStep(SeekStepOperation.Current));
        }
        finally { await coordinator.ShutdownAsync(); }
        Assert.Null(coordinator.GetSeekStep(SeekStepOperation.Cycle));
    }

    [Fact]
    public async Task CyclingWhileSeekingOnlyChangesLaterImplicitOffsets()
    {
        var sent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new Session { Send = () => { sent.TrySetResult(); return completion.Task; } };
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        using var overlay = new OverlayService(action => action(), _ => new RecordingOverlayPresenter());
        var coordinator = new AppAudioCommandCoordinator(audio, overlay, new MediaOverlayCommandService(), Logger.Instance,
            () => new Settings(), mediaSeekService: new MediaSeekService(_ => Task.FromResult<IMediaSeekSession?>(session), new Clock()));
        try
        {
            var token = TestContext.Current.CancellationToken;
            var first = coordinator.MediaSeekAsync(false, cancellationToken: token);
            await sent.Task.WaitAsync(TimeSpan.FromSeconds(5), token);
            var queued = coordinator.MediaSeekAsync(false, cancellationToken: token);
            Assert.Equal(30m, coordinator.GetSeekStep(SeekStepOperation.Cycle));
            var once = coordinator.MediaSeekAsync(false, 5, cancellationToken: token);
            var last = coordinator.MediaSeekAsync(true, cancellationToken: token);
            completion.SetResult(true);
            await Task.WhenAll(first, queued, once, last);
            Assert.Equal([40d, 50d, 55d, 25d], session.Targets.Select(t => TimeSpan.FromTicks(t).TotalSeconds));
        }
        finally
        {
            completion.TrySetResult(false);
            await coordinator.ShutdownAsync();
        }
    }

    [Fact]
    public async Task CoordinatorUsesSavedStepAndSuppressesSupersededOverlay()
    {
        var sent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new Session { Send = () => { sent.TrySetResult(); return completion.Task; } };
        var service = new MediaSeekService(_ => Task.FromResult<IMediaSeekSession?>(session), new Clock());
        var presenter = new RecordingOverlayPresenter();
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        using var overlay = new OverlayService(action => action(), _ => presenter);
        var settings = new Settings();
        settings.Hotkeys.Media.SeekStepSeconds = 15;
        var history = new List<ExecutionHistoryEntry>();
        var coordinator = new AppAudioCommandCoordinator(audio, overlay, new MediaOverlayCommandService(), Logger.Instance,
            () => settings, mediaHistoryRecorder: history.Add, mediaSeekService: service);
        try
        {
            Task<MediaSeekResult> first = coordinator.MediaSeekAsync(false, source: "hotkey", cancellationToken: TestContext.Current.CancellationToken);
            await sent.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Task<MediaSeekResult> second = coordinator.MediaSeekAsync(true, 5, cancellationToken: TestContext.Current.CancellationToken);
            completion.SetResult(true);
            await Task.WhenAll(first, second);

            Assert.Equal([45d, 40d], session.Targets.Select(t => TimeSpan.FromTicks(t).TotalSeconds));
            Assert.Equal(("Seek backward", "Track", "Artist", "0:45 → 0:40"), Assert.Single(presenter.MediaMessages));
            Assert.Equal(["hotkey", "cli"], history.Select(h => h.Source));
            Assert.All(history, h => Assert.True(h.Success));
        }
        finally { await coordinator.ShutdownAsync(); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task CoordinatorShowsPositionsWithoutMetadataButNeverImpliesARejectedSeekMoved(bool accepted)
    {
        var session = new Session { Send = () => Task.FromResult(accepted) };
        session.Timeline = session.Timeline with { TrackIdentity = null };
        var presenter = new RecordingOverlayPresenter();
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        using var overlay = new OverlayService(action => action(), _ => presenter);
        var coordinator = new AppAudioCommandCoordinator(audio, overlay, new MediaOverlayCommandService(), Logger.Instance,
            () => new Settings(), mediaSeekService: new MediaSeekService(_ => Task.FromResult<IMediaSeekSession?>(session), new Clock()));
        try
        {
            await coordinator.MediaSeekAsync(false, 10, cancellationToken: TestContext.Current.CancellationToken);

            if (accepted)
            {
                Assert.Equal(("Seek forward", "Track information unavailable", null, "0:30 → 0:40"), Assert.Single(presenter.MediaMessages));
            }
            else
            {
                Assert.Empty(presenter.MediaMessages);
                Assert.Equal("Player could not seek", Assert.Single(presenter.Messages).header);
            }
        }
        finally { await coordinator.ShutdownAsync(); }
    }

    [Fact]
    public async Task ExpiredQueuedSeekDoesNotLetLaterCommandsOvertakeActiveTransport()
    {
        using var clock = new ManualTimeProvider();
        var firstSent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new Session();
        var presenter = new RecordingOverlayPresenter();
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        using var overlay = new OverlayService(action => action(), _ => presenter);
        var engine = new MediaOverlayEngine(
            currentSnapshotOverride: (_, _, _) => Task.FromResult(MediaOverlaySessionSnapshot.Empty),
            snapshotsBySourceOverride: (_, _) => Task.FromResult(new Dictionary<string, MediaOverlaySessionSnapshot>()),
            sessionSnapshotsOverride: (_, _) => Task.FromResult(new List<MediaOverlaySessionSnapshot>()));
        var coordinator = new AppAudioCommandCoordinator(audio, overlay, new MediaOverlayCommandService(engine), Logger.Instance,
            () => new Settings { Overlay = new() { Enabled = false } }, mediaPlayPauseCommandAsync: async cancellationToken =>
            {
                firstSent.TrySetResult();
                await release.Task.WaitAsync(cancellationToken);
                return new(true, MediaKeyHelper.MediaCommandRouteKind.Delegate);
            }, mediaSeekService: new MediaSeekService(_ => Task.FromResult<IMediaSeekSession?>(session), new Clock()), mediaTimeProvider: clock);
        try
        {
            coordinator.MediaPlayPause();
            await firstSent.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
            Task<MediaSeekResult> expired = coordinator.MediaSeekAsync(false, cancellationToken: TestContext.Current.CancellationToken);
            await clock.WaitForTimerAsync();
            clock.Advance(TimeSpan.FromSeconds(3));
            Assert.Equal("media-seek-timeout", (await expired.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken)).Code);
            Assert.False(TestPrivateAccess.GetField<Task>(coordinator, "_mediaSendOrderTail").IsCompleted);
            Task<MediaSeekResult> later = coordinator.MediaSeekAsync(false, cancellationToken: TestContext.Current.CancellationToken);
            Assert.Empty(session.Targets);
            release.TrySetResult();
            Assert.True((await later).Success);
            Assert.Single(session.Targets);
        }
        finally
        {
            release.TrySetResult();
            await coordinator.ShutdownAsync();
        }
    }

    [Fact]
    public async Task CoordinatorShutdownCancelsQueuedSeeksAndSuppressesLateFeedback()
    {
        var sent = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var completion = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var session = new Session { Send = () => { sent.TrySetResult(); return completion.Task; } };
        var presenter = new RecordingOverlayPresenter();
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        using var overlay = new OverlayService(action => action(), _ => presenter);
        var coordinator = new AppAudioCommandCoordinator(audio, overlay, new MediaOverlayCommandService(), Logger.Instance,
            () => new Settings(), mediaSeekService: new MediaSeekService(_ => Task.FromResult<IMediaSeekSession?>(session), new Clock()));
        Task<MediaSeekResult> first = coordinator.MediaSeekAsync(false, cancellationToken: TestContext.Current.CancellationToken);
        await sent.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Task<MediaSeekResult> queued = coordinator.MediaSeekAsync(false, cancellationToken: TestContext.Current.CancellationToken);

        await coordinator.ShutdownAsync();
        completion.SetResult(true);
        await Task.WhenAll(first, queued);
        Assert.Single(session.Targets);
        Assert.Empty(presenter.Messages);
        Assert.Equal("media-seek-canceled", (await coordinator.MediaSeekAsync(false, cancellationToken: TestContext.Current.CancellationToken)).Code);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(int.MinValue)]
    [InlineData(int.MaxValue)]
    public async Task InvalidOffsetsNeverRequestSession(int offset)
    {
        var service = new MediaSeekService(_ => throw new InvalidOperationException("Should not request session"));
        Assert.Equal("media-seek-invalid-step", (await service.SeekAsync(offset, TestContext.Current.CancellationToken)).Code);
    }

    [Fact]
    public void ResolveSeekBounds_FallsBackToEndTime_WhenMaxSeekTimeIsZero()
    {
        var (min1, max1) = MediaKeyHelper.ResolveSeekBounds(
            startTime: TimeSpan.Zero,
            endTime: TimeSpan.FromSeconds(180),
            minSeekTime: TimeSpan.Zero,
            maxSeekTime: TimeSpan.Zero);
        Assert.Equal(TimeSpan.Zero, min1);
        Assert.Equal(TimeSpan.FromSeconds(180), max1);

        // Respects narrower DVR MaxSeekTime when both EndTime and MaxSeekTime are positive
        var (min2, max2) = MediaKeyHelper.ResolveSeekBounds(
            startTime: TimeSpan.Zero,
            endTime: TimeSpan.FromSeconds(180),
            minSeekTime: TimeSpan.FromSeconds(15),
            maxSeekTime: TimeSpan.FromSeconds(120));
        Assert.Equal(TimeSpan.FromSeconds(15), min2);
        Assert.Equal(TimeSpan.FromSeconds(120), max2);

        // Caps to EndTime when MaxSeekTime exceeds EndTime
        var (_, max3) = MediaKeyHelper.ResolveSeekBounds(
            startTime: TimeSpan.Zero,
            endTime: TimeSpan.FromSeconds(90),
            minSeekTime: TimeSpan.Zero,
            maxSeekTime: TimeSpan.FromSeconds(180));
        Assert.Equal(TimeSpan.FromSeconds(90), max3);
    }

    [Fact]
    public async Task CoordinatorSeek_PropagatesSourceAndAlbumToOverlayArtwork()
    {
        var session = new Session();
        using var stream = new global::Windows.Storage.Streams.InMemoryRandomAccessStream();
        session.Timeline = session.Timeline with
        {
            SourceAppUserModelId = "chrome.exe",
            Artwork = global::Windows.Storage.Streams.RandomAccessStreamReference.CreateFromStream(stream),
        };
        var presenter = new RecordingOverlayPresenter();
        using var audio = new AudioDeviceService(new FakeInputListenPropertyWriter());
        using var overlay = new OverlayService(action => action(), _ => presenter);
        var coordinator = new AppAudioCommandCoordinator(audio, overlay, new MediaOverlayCommandService(), Logger.Instance,
            () => new Settings(), mediaSeekService: new MediaSeekService(_ => Task.FromResult<IMediaSeekSession?>(session), new Clock()));
        try
        {
            MediaSeekResult result = await coordinator.MediaSeekAsync(false, cancellationToken: TestContext.Current.CancellationToken);

            Assert.True(result.Success);
            Assert.Equal("chrome.exe", result.SourceAppUserModelId);
            var (title, artist, sourceAppUserModelId, albumTitle) = Assert.Single(presenter.MediaArtworkRequests);
            Assert.Equal("Track", title);
            Assert.Equal("Artist", artist);
            Assert.Equal("chrome.exe", sourceAppUserModelId);
            Assert.Equal("Album", albumTitle);
        }
        finally
        {
            await coordinator.ShutdownAsync();
        }
    }
}
