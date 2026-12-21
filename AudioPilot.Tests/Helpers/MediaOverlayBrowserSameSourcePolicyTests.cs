using AudioPilot.Constants;
using Windows.Media.Control;

namespace AudioPilot.Tests.Helpers;

public sealed class MediaOverlayBrowserSameSourcePolicyTests
{
    [Theory]
    [InlineData("MSEdge", "Playlist B", 0, true, "Playlist B")]
    [InlineData("MSEdge", "Playlist A", 0, true, "Sibling")]
    [InlineData("MSEdge", "Another tab", 220, true, "Sibling")]
    [InlineData("MSEdge", "Another tab", null, true, "Sibling")]
    [InlineData("MSEdge", "Another tab", 0, false, "Sibling")]
    [InlineData("MSEdge", null, 0, true, "Sibling")]
    [InlineData("Other", "Playlist B", 0, true, "Sibling")]
    public void PlaylistHandoffOnlyAcceptsANewPlayingTrackNearStartOnTheSameSource(
        string source, string? title, int? position, bool playing, string expected)
    {
        MediaOverlaySessionSnapshot baseline = new(
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing, "Playlist A", "Creator", null, "MSEdge", 53);
        var first = baseline with { Title = "Sibling", PositionSeconds = 182 };
        var latest = baseline with
        {
            Title = title,
            PositionSeconds = position,
            SourceAppUserModelId = source,
            PlaybackStatus = playing ? baseline.PlaybackStatus : GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused,
        };

        Assert.Equal(expected, MediaOverlayEngine.SelectSettledBrowserTrack(baseline, first, latest).Title);
    }

    [Fact]
    public void SettledArtworkCanArriveLateWithoutReplacingTheOriginalPlaybackState()
    {
        using var stream = new global::Windows.Storage.Streams.InMemoryRandomAccessStream();
        var cover = global::Windows.Storage.Streams.RandomAccessStreamReference.CreateFromStream(stream);
        MediaOverlaySessionSnapshot first = new(
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing, "Track", "Artist", "Album", "MSEdge", 0);
        var latest = first with { Artwork = cover, PositionSeconds = 1 };
        var settled = MediaOverlayEngine.SelectSettledBrowserTrack(MediaOverlaySessionSnapshot.Empty, first, latest);

        Assert.Same(cover, settled.Artwork);
        Assert.Equal(first.PositionSeconds, settled.PositionSeconds);
        Assert.Same(cover, MediaOverlayEngine.SelectSettledBrowserTrack(MediaOverlaySessionSnapshot.Empty, latest, first).Artwork);
    }

    [Fact]
    public void CandidateFingerprints_DistinguishMetadataSeparators_WhileNormalizingCaseAndWhitespace()
    {
        var first = new MediaOverlaySessionSnapshot(
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing, "A|B", "C", "Album", "brave", 0);
        var other = first with { Title = "A", Artist = "B|C" };
        var normalized = first with { Title = " a|b ", Artist = " c ", AlbumTitle = " album ", SourceAppUserModelId = " BRAVE " };

        Assert.NotEqual(MediaOverlayBrowserSameSourcePolicy.BuildPendingCandidateFingerprint(first),
            MediaOverlayBrowserSameSourcePolicy.BuildPendingCandidateFingerprint(other));
        Assert.NotEqual(MediaOverlayBrowserSameSourcePolicy.BuildPendingCandidateTrackFingerprint(first),
            MediaOverlayBrowserSameSourcePolicy.BuildPendingCandidateTrackFingerprint(other));
        Assert.Equal(MediaOverlayBrowserSameSourcePolicy.BuildPendingCandidateFingerprint(first),
            MediaOverlayBrowserSameSourcePolicy.BuildPendingCandidateFingerprint(normalized));
        Assert.Equal(MediaOverlayBrowserSameSourcePolicy.BuildPendingCandidateTrackFingerprint(first),
            MediaOverlayBrowserSameSourcePolicy.BuildPendingCandidateTrackFingerprint(normalized));
    }

    [Fact]
    public void IsBrowserLikeSource_ReturnsTrue_ForKnownBrowserAppIds()
    {
        Assert.True(MediaOverlayBrowserSameSourcePolicy.IsBrowserLikeSource("Brave"));
        Assert.True(MediaOverlayBrowserSameSourcePolicy.IsBrowserLikeSource("Chromium.IS35MD6VSEMY3F3YBN6TO6X5E4"));
        Assert.True(MediaOverlayBrowserSameSourcePolicy.IsBrowserLikeSource("msedge"));
        Assert.True(MediaOverlayBrowserSameSourcePolicy.IsBrowserLikeSource("firefox"));
    }

    [Fact]
    public void ShouldIgnoreRecentSignal_ReturnsTrue_ForPendingBrowserSameSourceCandidate()
    {
        MediaOverlaySessionSnapshot baseline = new(
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
            "Track A",
            "Artist A",
            null,
            "brave",
            0);
        MediaOverlaySessionSnapshot candidate = new(
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
            "Wrong Tab",
            "Other Artist",
            null,
            "brave",
            40);
        PreferredSourceCandidateResolution resolution = MediaOverlayPreferredSourceCandidateEvaluator.ResolveCandidateResolution(
            baseline,
            candidate,
            allowSingleCandidateMetadataChangeFallback: true,
            hasRecentSignalForSource: true);

        bool ignored = MediaOverlayBrowserSameSourcePolicy.ShouldIgnoreRecentSignal(
            hasRecentSignalForSource: true,
            baseline,
            candidate,
            resolution);

        Assert.True(ignored);
    }

    [Fact]
    public void CanPendingCandidateConverge_ReturnsTrue_ForAmbiguousNearStart()
    {
        bool canConverge = MediaOverlayBrowserSameSourcePolicy.CanPendingCandidateConverge(
            PreferredSourceCandidateDecision.Pending(PreferredSourceCandidateReason.AmbiguousSameSourceNearStart));

        Assert.True(canConverge);
    }

    [Fact]
    public void CanPendingCandidateConverge_ReturnsTrue_ForPlayingWithoutMetadata()
    {
        bool canConverge = MediaOverlayBrowserSameSourcePolicy.CanPendingCandidateConverge(
            PreferredSourceCandidateDecision.Pending(PreferredSourceCandidateReason.PlayingWithoutMetadata));

        Assert.True(canConverge);
    }

    [Fact]
    public void CanPendingCandidateConverge_ReturnsFalse_ForFarPositionDelta()
    {
        bool canConverge = MediaOverlayBrowserSameSourcePolicy.CanPendingCandidateConverge(
            PreferredSourceCandidateDecision.Pending(PreferredSourceCandidateReason.FarPositionDelta));

        Assert.False(canConverge);
    }

    [Fact]
    public void CanFarPositionCandidateConvergeByPositionCorrection_ReturnsTrue_ForFarPositionDelta()
    {
        bool canConverge = MediaOverlayBrowserSameSourcePolicy.CanFarPositionCandidateConvergeByPositionCorrection(
            PreferredSourceCandidateDecision.Pending(PreferredSourceCandidateReason.FarPositionDelta));

        Assert.True(canConverge);
    }

    [Fact]
    public void GetPendingConvergenceEligibilityReason_ReturnsAmbiguousNearStart_ForRecoverableBrowserPendingReason()
    {
        string reason = MediaOverlayBrowserSameSourcePolicy.GetPendingConvergenceEligibilityReason(
            PreferredSourceCandidateDecision.Pending(PreferredSourceCandidateReason.AmbiguousSameSourceNearStart));

        Assert.Equal("ambiguous-near-start", reason);
    }

    [Fact]
    public void BuildPendingCandidateFingerprint_UsesConfiguredPositionBucketSize()
    {
        MediaOverlaySessionSnapshot first = new(
            GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing,
            "Track A",
            "Artist",
            null,
            "brave",
            AppConstants.MediaOverlay.BrowserPendingConvergencePositionBucketSeconds - 1);
        MediaOverlaySessionSnapshot second = first with
        {
            PositionSeconds = AppConstants.MediaOverlay.BrowserPendingConvergencePositionBucketSeconds,
        };

        string firstFingerprint = MediaOverlayBrowserSameSourcePolicy.BuildPendingCandidateFingerprint(first);
        string secondFingerprint = MediaOverlayBrowserSameSourcePolicy.BuildPendingCandidateFingerprint(second);

        Assert.NotEqual(firstFingerprint, secondFingerprint);
    }

    [Fact]
    public void CanStableObservationCorroborate_ReturnsFalse_ForAmbiguousNearStartOutsideStrictWindow()
    {
        bool canConverge = MediaOverlayBrowserSameSourcePolicy.CanStableObservationCorroborate(
            BrowserPendingCandidateReasonClass.AmbiguousNearStart,
            previousPositionSeconds: 2,
            currentPositionSeconds: 6);

        Assert.False(canConverge);
    }

    [Fact]
    public void CanStableObservationCorroborate_ReturnsTrue_ForAmbiguousNearStartInsideStrictWindow()
    {
        Assert.True(MediaOverlayBrowserSameSourcePolicy.CanStableObservationCorroborate(
            BrowserPendingCandidateReasonClass.AmbiguousNearStart,
            previousPositionSeconds: 0,
            currentPositionSeconds: 1));
        Assert.True(MediaOverlayBrowserSameSourcePolicy.CanStableObservationCorroborate(
            BrowserPendingCandidateReasonClass.AmbiguousNearStart,
            previousPositionSeconds: 1,
            currentPositionSeconds: 2));
    }

    [Fact]
    public void BrowserSameSourceConflictLedger_ActivatesConflict_WhenDistinctSameSourceCandidatesAppear()
    {
        MediaOverlayBrowserSameSourceConflictLedger tracker = new();
        DateTimeOffset nowUtc = DateTimeOffset.UtcNow;

        _ = tracker.Observe(
            "brave",
            1,
            new BrowserSameSourceEvidence(
                BrowserPendingCandidateReasonClass.PausedSibling,
                "brave|wrong-tab|paused|0",
                "brave|wrong-tab|artist|album",
                0,
                false),
            nowUtc);
        BrowserSameSourceLedgerObservation observation = tracker.Observe(
            "brave",
            1,
            new BrowserSameSourceEvidence(
                BrowserPendingCandidateReasonClass.AmbiguousNearStart,
                "brave|track-b|artist-b|0",
                "brave|track-b|artist-b|album",
                0,
                false),
            nowUtc.AddMilliseconds(50));

        Assert.True(observation.ConflictActive);
        Assert.Equal(2, observation.DistinctCandidateCount);
        Assert.Contains("paused-sibling", observation.RivalReasonClasses, StringComparison.Ordinal);
    }

    [Fact]
    public void BrowserSameSourceConflictLedger_SingleSeenRivalDoesNotBlockImmediatePostConflictRecorroboration()
    {
        MediaOverlayBrowserSameSourceConflictLedger tracker = new();
        DateTimeOffset nowUtc = DateTimeOffset.UtcNow;

        _ = tracker.Observe(
            "brave",
            1,
            new BrowserSameSourceEvidence(
                BrowserPendingCandidateReasonClass.PausedSibling,
                "brave|wrong-tab|paused|0",
                "brave|wrong-tab|artist|album",
                0,
                false),
            nowUtc);
        _ = tracker.Observe(
            "brave",
            1,
            new BrowserSameSourceEvidence(
                BrowserPendingCandidateReasonClass.AmbiguousNearStart,
                "brave|track-b|artist-b|0",
                "brave|track-b|artist-b|album",
                0,
                false),
            nowUtc.AddMilliseconds(50));

        BrowserSameSourceLedgerObservation tooSoonObservation = tracker.Observe(
            "brave",
            1,
            new BrowserSameSourceEvidence(
                BrowserPendingCandidateReasonClass.AmbiguousNearStart,
                "brave|track-b|artist-b|0",
                "brave|track-b|artist-b|album",
                0,
                false),
            nowUtc.AddMilliseconds(150));
        BrowserSameSourceLedgerObservation quietWindowObservation = tracker.Observe(
            "brave",
            1,
            new BrowserSameSourceEvidence(
                BrowserPendingCandidateReasonClass.AmbiguousNearStart,
                "brave|track-b|artist-b|0",
                "brave|track-b|artist-b|album",
                0,
                false),
            nowUtc.AddMilliseconds(AppConstants.MediaOverlay.TrackLoadRecoveryRetryDelayMs + 100));

        Assert.True(tooSoonObservation.PostConflictRecorroborated);
        Assert.True(quietWindowObservation.PostConflictRecorroborated);
        Assert.Equal(BrowserSameSourcePromotionKind.PostConflictRecorroboration, quietWindowObservation.PromotionKind);
    }

    [Fact]
    public void BrowserSameSourceConflictLedger_ReinforcedRivalHistoryIsReported_WhenCandidateRecorroborates()
    {
        MediaOverlayBrowserSameSourceConflictLedger tracker = new();
        DateTimeOffset nowUtc = DateTimeOffset.UtcNow;

        _ = tracker.Observe(
            "brave",
            1,
            new BrowserSameSourceEvidence(
                BrowserPendingCandidateReasonClass.PausedSibling,
                "brave|wrong-tab|paused|0",
                "brave|wrong-tab|artist|album",
                0,
                false),
            nowUtc);
        _ = tracker.Observe(
            "brave",
            1,
            new BrowserSameSourceEvidence(
                BrowserPendingCandidateReasonClass.PausedSibling,
                "brave|wrong-tab|paused|0",
                "brave|wrong-tab|artist|album",
                0,
                false),
            nowUtc.AddMilliseconds(100));

        _ = tracker.Observe(
            "brave",
            1,
            new BrowserSameSourceEvidence(
                BrowserPendingCandidateReasonClass.AmbiguousNearStart,
                "brave|track-b|artist-b|0",
                "brave|track-b|artist-b|album",
                0,
                false),
            nowUtc.AddMilliseconds(AppConstants.MediaOverlay.TrackLoadRecoveryRetryDelayMs + 50));
        BrowserSameSourceLedgerObservation observation = tracker.Observe(
            "brave",
            1,
            new BrowserSameSourceEvidence(
                BrowserPendingCandidateReasonClass.AmbiguousNearStart,
                "brave|track-b|artist-b|0",
                "brave|track-b|artist-b|album",
                0,
                false),
            nowUtc.AddMilliseconds(AppConstants.MediaOverlay.TrackLoadRecoveryRetryDelayMs + 100));

        Assert.True(observation.PostConflictRecorroborated);
        Assert.Equal(0, observation.ActiveRivalCount);
        Assert.Equal(1, observation.ReinforcedRivalCount);
        Assert.Equal(0, observation.StaleRivalCount);
    }

    [Fact]
    public void BrowserSameSourceConflictLedger_StaleRivalCanBeIgnored_WhenLaterWinnerRecorroborates()
    {
        MediaOverlayBrowserSameSourceConflictLedger tracker = new();
        DateTimeOffset nowUtc = DateTimeOffset.UtcNow;

        _ = tracker.Observe(
            "brave",
            1,
            new BrowserSameSourceEvidence(
                BrowserPendingCandidateReasonClass.PausedSibling,
                "brave|wrong-tab|paused|0",
                "brave|wrong-tab|artist|album",
                0,
                false),
            nowUtc);
        _ = tracker.Observe(
            "brave",
            1,
            new BrowserSameSourceEvidence(
                BrowserPendingCandidateReasonClass.AmbiguousNearStart,
                "brave|track-b|artist-b|0",
                "brave|track-b|artist-b|album",
                0,
                false),
            nowUtc.AddMilliseconds(50));
        BrowserSameSourceLedgerObservation observation = tracker.Observe(
            "brave",
            1,
            new BrowserSameSourceEvidence(
                BrowserPendingCandidateReasonClass.AmbiguousNearStart,
                "brave|track-b|artist-b|0",
                "brave|track-b|artist-b|album",
                0,
                false),
            nowUtc.AddMilliseconds(AppConstants.MediaOverlay.TrackLoadRecoveryRetryDelayMs + 125));

        Assert.True(observation.PostConflictRecorroborated);
        Assert.True(observation.StaleRivalIgnored);
        Assert.Equal(0, observation.ActiveRivalCount);
        Assert.Equal(0, observation.ReinforcedRivalCount);
        Assert.Equal(1, observation.StaleRivalCount);
    }

    [Fact]
    public void LateBrowserObservationCannotReplaceTheNewerCommandsEvidence()
    {
        var tracker = new MediaOverlayBrowserSameSourceConflictLedger();
        var current = new BrowserSameSourceEvidence(BrowserPendingCandidateReasonClass.FarPosition, "playing", "track", 41, true);
        tracker.RecordObservation("Floorp", 2, current);
        tracker.RecordObservation("floorp", 1, current with { TrackFingerprint = "old" });
        tracker.Clear("Floorp", 1);
        tracker.RecordObservation("Floorp", -1, current with { TrackFingerprint = "snapshot" });
        Assert.Equal(1, tracker.GetSummary("Floorp", 2).DistinctCandidateCount);
        tracker.Clear("Floorp", 2);
        Assert.Equal(0, tracker.EntryCount);
    }

    [Fact]
    public void BrowserSameSourceConflictLedger_SingleCandidateSummary_DoesNotReportConflictActivity()
    {
        MediaOverlayBrowserSameSourceConflictLedger tracker = new();
        DateTimeOffset nowUtc = DateTimeOffset.UtcNow;

        _ = tracker.Observe(
            "brave",
            1,
            new BrowserSameSourceEvidence(
                BrowserPendingCandidateReasonClass.FarPosition,
                "brave|wrong-tab|38",
                "brave|wrong-tab|artist|album",
                38,
                false),
            nowUtc);

        BrowserSameSourceCommandSummary summary = tracker.GetSummary("brave", 1);

        Assert.False(summary.ConflictObserved);
        Assert.False(summary.ConflictActive);
        Assert.Equal(1, summary.DistinctCandidateCount);
        Assert.Equal(0, summary.ActiveRivalCount);
        Assert.Equal(0, summary.ReinforcedRivalCount);
        Assert.Equal(0, summary.StaleRivalCount);
        Assert.Equal("<none>", summary.RivalReasonClasses);
        Assert.True(summary.HasBlockedRivalEvidence);
        Assert.True(summary.HasPendingCandidateEvidence);
        Assert.False(summary.HasPendingNonWinnerRivalEvidence);
    }
}
