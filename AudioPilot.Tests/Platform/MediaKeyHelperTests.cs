using AudioPilot.Constants;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Platform;

[Collection("MediaKeyHelperIsolation")]
public sealed class MediaKeyHelperTests
{
    private sealed record Player(string Id, bool Playing);

    [Fact]
    public void PreferredPlayerKeepsAPausedPlayerAndOnlyFallsBackWhenAbsent()
    {
        var browser = new Player("MSEdge", true);
        var music = new Player("Player", false);
        var preference = new MediaPlayerPreference("player", true);
        static (Player? Player, bool UseAutomatic) Resolve(MediaPlayerPreference preference, Player[] players, Player? current) =>
            preference.Resolve(players, current, p => p.Id, p => p.Playing);

        Assert.Same(music, Resolve(preference, [browser, music], browser).Player);
        Assert.True(Resolve(preference, [browser], browser).UseAutomatic);
        Assert.False(Resolve(new("player", false), [browser], browser).UseAutomatic);
        Assert.True(Resolve(default, [browser, music], music).UseAutomatic);
        Assert.True(Resolve(preference, [new("Player.web", true)], null).UseAutomatic);
        var active = new Player("Player", true);
        Assert.Same(active, Resolve(preference, [music, active], browser).Player);
        Assert.Same(music, Resolve(preference, [music, active], music).Player);
        foreach (var duplicate in new[] { music, active })
        {
            var result = Resolve(preference, [duplicate, duplicate with { }], browser);
            Assert.Null(result.Player);
            Assert.False(result.UseAutomatic);
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task PreferredPlayerNeverEmitsAnUntargetedMediaKey(bool fallback)
    {
        try
        {
            int sends = 0;
            MediaKeyHelper.DetailedSystemMediaCommandOverrideForTests = _ => new(false, MediaKeyHelper.MediaCommandRouteKind.None);
            MediaKeyHelper.SendInputOverrideForTests = _ => { sends++; return (2, 0); };
            var preference = new MediaPlayerPreference("Player", fallback);
            Assert.True(MediaKeyHelper.TryPressNextTrackDetailed(preference).SuppressFallback);
            Assert.True((await MediaKeyHelper.TryPressPlayPauseDetailedAsync(preference, TestContext.Current.CancellationToken)).SuppressFallback);
            Assert.Equal(0, sends);
        }
        finally
        {
            MediaKeyHelper.ResetTestHooks();
        }
    }

    [Theory]
    [InlineData(1, "MSEdge", "msedge", true)]
    [InlineData(2, "MSEdge", "MSEdge", false)]
    [InlineData(1, "MSEdge", "Other", false)]
    [InlineData(1, null, null, false)]
    [InlineData(1, "", "", false)]
    public void SinglePlayerAliasRequiresOneMatchingNonemptySource(int count, string? current, string? listed, bool expected) =>
        Assert.Equal(expected, MediaKeyHelper.IsOnlyCurrentPlayer(count, current, listed));

    [Fact]
    public void PendingRequestRecognizesCurrentAndListedSessionsWithoutMatchingByAppName()
    {
        var current = new object();
        var listed = new object();
        var removed = new object();
        Assert.True(MediaKeyHelper.IsSessionPresent(current, current, [listed]));
        Assert.True(MediaKeyHelper.IsSessionPresent(listed, current, [listed]));
        Assert.True(MediaKeyHelper.IsSessionPresent(listed, null, [listed]));
        Assert.False(MediaKeyHelper.IsSessionPresent(removed, current, [listed]));
        Assert.False(MediaKeyHelper.IsSessionPresent(removed, null, []));
    }

    [Theory]
    [InlineData("NextTrack", 1, "Player", "Player", false, "Player")]
    [InlineData("PreviousTrack", 1, "Player", "Player", false, "Player")]
    [InlineData("PlayPause", 1, "Player", "Player", false, null)]
    [InlineData("NextTrack", 1, "Player", "Player", true, null)]
    [InlineData("NextTrack", 1, "Player", "Player", null, null)]
    [InlineData("NextTrack", 2, "Player", "Player", false, null)]
    [InlineData("NextTrack", 1, "Player", "Other", false, null)]
    [InlineData("NextTrack", 1, null, "Player", false, null)]
    public void UnsupportedNavigationHint_RequiresExplicitSingleCurrentPlayerEvidence(
        string command, int sessionCount, string? current, string session, bool? supported, string? expected)
    {
        Assert.Equal(expected, MediaKeyHelper.SelectUnsupportedNavigationSource(
            Enum.Parse<MediaKeyHelper.SystemMediaCommand>(command), sessionCount, current, session, supported));
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task UnsupportedNavigation_PreservesExactlyOneNativeFallbackSend(bool next)
    {
        int sends = 0;
        try
        {
            MediaKeyHelper.DetailedSystemMediaCommandOverrideForTests = _ => new MediaKeyHelper.MediaCommandSendOutcome(
                false, MediaKeyHelper.MediaCommandRouteKind.None, UnsupportedNavigationSourceAppUserModelId: "Player");
            MediaKeyHelper.SendInputOverrideForTests = _ => { sends++; return (2, 0); };

            MediaKeyHelper.MediaCommandSendOutcome result = next
                ? await MediaKeyHelper.TryPressNextTrackDetailedAsync(cancellationToken: TestContext.Current.CancellationToken)
                : await MediaKeyHelper.TryPressPreviousTrackDetailedAsync(cancellationToken: TestContext.Current.CancellationToken);

            Assert.Equal(1, sends);
            Assert.True(result.Sent);
            Assert.True(result.UsedSendInputFallback);
            Assert.Equal("Player", result.UnsupportedNavigationSourceAppUserModelId);
            Assert.Null(result.CommandTargetSourceAppUserModelId);
        }
        finally
        {
            MediaKeyHelper.ResetTestHooks();
        }
    }

    [Theory]
    [InlineData("PlayPause", 1, 0)]
    [InlineData("Next", 1, 0)]
    [InlineData("Previous", 1, 0)]
    [InlineData("Next", 1, 1)]
    [InlineData("Next", 1, 2)]
    [InlineData("Next", 0, 0)]
    [InlineData("Next", 2, 0)]
    public void NativeFallback_OnlyReleasesPartialKeyDownAndPreservesOriginalOutcome(string command, uint sentCount, int cleanupFailure)
    {
        var calls = new List<(ushort Key, nuint Marker, bool KeyUpOnly)>();
        try
        {
            MediaKeyHelper.DetailedSendInputOverrideForTests = (key, marker, keyUpOnly) =>
            {
                calls.Add((key, marker, keyUpOnly));
                if (!keyUpOnly) return (sentCount, sentCount == 2 ? 0 : 5);
                if (cleanupFailure == 2) throw new InvalidOperationException("Injected release failure");
                return cleanupFailure == 1 ? (0u, 87) : (1u, 0);
            };

            MediaKeyHelper.MediaCommandSendOutcome outcome = command switch
            {
                "PlayPause" => MediaKeyHelper.TryPressPlayPauseDetailed(),
                "Previous" => MediaKeyHelper.TryPressPreviousTrackDetailed(),
                _ => MediaKeyHelper.TryPressNextTrackDetailed(),
            };

            Assert.Equal(sentCount == 2, outcome.Sent);
            Assert.Equal(MediaKeyHelper.MediaCommandRouteKind.SendInputFallback, outcome.Route);
            Assert.False(calls[0].KeyUpOnly);
            Assert.Equal(sentCount == 1 ? 2 : 1, calls.Count);
            if (sentCount == 1)
            {
                Assert.True(calls[1].KeyUpOnly);
                Assert.Equal(calls[0].Key, calls[1].Key);
                Assert.Equal(AppConstants.Hotkeys.SyntheticMediaInputMarker, calls[1].Marker);
            }
            if (sentCount != 2)
            {
                Assert.Equal("sendinput-partial", outcome.FailureReason);
                Assert.Equal(5, outcome.ErrorCode);
            }
        }
        finally
        {
            MediaKeyHelper.ResetTestHooks();
        }
    }

    [Fact]
    public void NativeFallback_DoesNotReportRejectedCandidateAsCommandTarget()
    {
        try
        {
            MediaKeyHelper.DetailedSystemMediaCommandOverrideForTests = _ => new MediaKeyHelper.MediaCommandSendOutcome(
                false, MediaKeyHelper.MediaCommandRouteKind.CurrentGsmc, CandidateSourceAppUserModelId: "rejected-player");
            MediaKeyHelper.SendInputOverrideForTests = _ => (2, 0);

            MediaKeyHelper.MediaCommandSendOutcome result = MediaKeyHelper.TryPressNextTrackDetailed();

            Assert.True(result.Sent);
            Assert.True(result.UsedSendInputFallback);
            Assert.Equal("rejected-player", result.CandidateSourceAppUserModelId);
            Assert.Null(result.CommandTargetSourceAppUserModelId);
        }
        finally
        {
            MediaKeyHelper.ResetTestHooks();
        }
    }

    [Fact]
    public async Task SubmittedCommandTimeout_SuppressesRetryWithoutClaimingSuccess()
    {
        using var timeout = new CancellationTokenSource();
        timeout.Cancel();
        var pending = new MediaKeyHelper.MediaCommandSendOutcome(false, MediaKeyHelper.MediaCommandRouteKind.CurrentGsmc, CandidateSourceAppUserModelId: "player");

        MediaKeyHelper.MediaCommandSendOutcome result = await MediaKeyHelper.ResolveSubmittedCommandOutcomeAsync(
            Task.FromCanceled<bool>(timeout.Token), pending, TestContext.Current.CancellationToken);

        Assert.False(result.Sent);
        Assert.True(result.SuppressFallback);
        Assert.Equal("gsmc-command-timeout", result.FailureReason);
        Assert.Equal("player", result.CandidateSourceAppUserModelId);
    }

    [Fact]
    public async Task SubmittedCommandCallerCancellation_Propagates()
    {
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => MediaKeyHelper.ResolveSubmittedCommandOutcomeAsync(
            Task.FromCanceled<bool>(cancellation.Token), default, cancellation.Token));
    }

    [Theory]
    [InlineData(unchecked((int)0x80010007), true)]
    [InlineData(unchecked((int)0x80004005), true)]
    [InlineData(unchecked((int)0x80004001), false)]
    [InlineData(unchecked((int)0x80070005), false)]
    [InlineData(unchecked((int)0x80070057), false)]
    [InlineData(unchecked((int)0x80070032), false)]
    [InlineData(unchecked((int)0x80010001), false)]
    [InlineData(unchecked((int)0x8001000A), false)]
    [InlineData(unchecked((int)0x80010012), false)]
    [InlineData(unchecked((int)0x8001010A), false)]
    [InlineData(unchecked((int)0x8001010B), false)]
    [InlineData(unchecked((int)0x800706BF), false)]
    public async Task SubmittedCommandFault_OnlyDefiniteRejectionAllowsOneFallback(int hresult, bool uncertain)
    {
        int fallbackSends = 0;
        try
        {
            MediaKeyHelper.DetailedSystemMediaCommandOverrideForTests = _ => MediaKeyHelper.ResolveSubmittedCommandOutcomeAsync(
                Task.FromException<bool>(new System.Runtime.InteropServices.COMException("Player reply failed", hresult)),
                new(false, MediaKeyHelper.MediaCommandRouteKind.CurrentGsmc, CandidateSourceAppUserModelId: "player"),
                TestContext.Current.CancellationToken).GetAwaiter().GetResult();
            MediaKeyHelper.SendInputOverrideForTests = _ => { fallbackSends++; return (2, 0); };

            MediaKeyHelper.MediaCommandSendOutcome result = await MediaKeyHelper.TryPressNextTrackDetailedAsync(cancellationToken: TestContext.Current.CancellationToken);

            Assert.Equal(uncertain ? 0 : 1, fallbackSends);
            Assert.Equal(uncertain, result.IsUnconfirmed);
            Assert.Equal(!uncertain, result.Sent);
            Assert.Equal(uncertain, result.SuppressFallback);
            if (uncertain)
            {
                Assert.Equal("gsmc-command-fault", result.FailureReason);
                Assert.Equal(hresult, result.ErrorCode);
            }
        }
        finally { MediaKeyHelper.ResetTestHooks(); }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task SubmittedCommandAcknowledgement_PreservesResultAndAllowsRejectedCommandFallback(bool sent)
    {
        var pending = new MediaKeyHelper.MediaCommandSendOutcome(false, MediaKeyHelper.MediaCommandRouteKind.CurrentGsmc);
        MediaKeyHelper.MediaCommandSendOutcome result = await MediaKeyHelper.ResolveSubmittedCommandOutcomeAsync(
            Task.FromResult(sent), pending, TestContext.Current.CancellationToken);

        Assert.Equal(sent, result.Sent);
        Assert.False(result.SuppressFallback);
    }

    [Theory]
    [InlineData(global::Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing, true, true, true, "Toggle")]
    [InlineData(global::Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing, false, true, true, "Pause")]
    [InlineData(global::Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing, false, true, false, "None")]
    [InlineData(global::Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused, false, true, true, "Play")]
    [InlineData(global::Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Paused, false, false, true, "None")]
    [InlineData(global::Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Stopped, false, false, true, "None")]
    [InlineData(global::Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus.Closed, false, false, false, "None")]
    public void SelectPlayPauseOperation_UsesAdvertisedExplicitCapability(
        global::Windows.Media.Control.GlobalSystemMediaTransportControlsSessionPlaybackStatus status,
        bool canToggle,
        bool canPlay,
        bool canPause,
        string expected)
    {
        Assert.Equal(expected, MediaKeyHelper.SelectPlayPauseOperation(status, canToggle, canPlay, canPause).ToString());
    }

    [Theory]
    [InlineData(1, "Edge", "Edge", true)]
    [InlineData(1, "Edge", null, true)]
    [InlineData(1, "Edge", "Spotify", false)]
    [InlineData(1, "Spotify", "Spotify", false)]
    [InlineData(1, "Edge", "", false)]
    [InlineData(0, null, null, false)]
    [InlineData(2, "Edge", "Edge", false)]
    public void GlobalRetryRequiresTheOriginalPlayerToRemainAlone(int count, string? listed, string? current, bool allowed)
    {
        Assert.Equal(allowed, MediaKeyHelper.CanRetrySinglePlayer("Edge", count, listed, current));
    }

    [Theory]
    [InlineData("PlayPause")]
    [InlineData("NextTrack")]
    [InlineData("PreviousTrack")]
    public async Task MultiplePlayers_DoNotSendGlobalKeysAfterRejection(string command)
    {
        try
        {
            MediaKeyHelper.DetailedSystemMediaCommandOverrideForTests = _ => new(
                false, MediaKeyHelper.MediaCommandRouteKind.CurrentGsmc,
                SuppressFallback: !MediaKeyHelper.CanRetrySinglePlayer("Edge", 2, "Edge", "Edge"),
                CandidateSourceAppUserModelId: "Edge", FailureReason: "gsmc-command-rejected");
            int sends = 0;
            MediaKeyHelper.SendInputOverrideForTests = _ => { sends++; return (2, 0); };
            CancellationToken token = TestContext.Current.CancellationToken;
            var outcome = command switch
            {
                "PlayPause" => await MediaKeyHelper.TryPressPlayPauseDetailedAsync(cancellationToken: token),
                "NextTrack" => await MediaKeyHelper.TryPressNextTrackDetailedAsync(cancellationToken: token),
                _ => await MediaKeyHelper.TryPressPreviousTrackDetailedAsync(cancellationToken: token),
            };

            Assert.False(outcome.Sent);
            Assert.False(outcome.IsUnconfirmed);
            Assert.Equal(0, sends);
        }
        finally
        {
            MediaKeyHelper.ResetTestHooks();
        }
    }

    [Fact]
    public void TryPressNextTrack_UsesSystemMediaCommandBeforeNativeSend()
    {
        try
        {
            MediaKeyHelper.SystemMediaCommandOverrideForTests = static command =>
                command == MediaKeyHelper.SystemMediaCommand.NextTrack;
            MediaKeyHelper.SendInputOverrideForTests = static _ => throw new InvalidOperationException("native fallback should not run");

            bool sent = MediaKeyHelper.TryPressNextTrack();

            Assert.True(sent);
        }
        finally
        {
            MediaKeyHelper.ResetTestHooks();
        }
    }

    [Fact]
    public async Task TryPressNextTrackAsync_UsesSystemMediaCommandBeforeNativeSend()
    {
        try
        {
            MediaKeyHelper.SystemMediaCommandOverrideForTests = static command =>
                command == MediaKeyHelper.SystemMediaCommand.NextTrack;
            MediaKeyHelper.SendInputOverrideForTests = static _ => throw new InvalidOperationException("native fallback should not run");

            bool sent = await MediaKeyHelper.TryPressNextTrackAsync(TestContext.Current.CancellationToken);

            Assert.True(sent);
        }
        finally
        {
            MediaKeyHelper.ResetTestHooks();
        }
    }

    [Fact]
    public async Task TryPressNextTrackDetailedAsync_WhenCallerAlreadyCancelled_DoesNotInvokeAnyRoute()
    {
        int systemCommandCount = 0;
        int nativeFallbackCount = 0;
        using var cancellation = new CancellationTokenSource();
        cancellation.Cancel();
        try
        {
            MediaKeyHelper.SystemMediaCommandOverrideForTests = _ =>
            {
                Interlocked.Increment(ref systemCommandCount);
                return false;
            };
            MediaKeyHelper.SendInputOverrideForTests = _ =>
            {
                Interlocked.Increment(ref nativeFallbackCount);
                return (2u, 0);
            };

            await Assert.ThrowsAnyAsync<OperationCanceledException>(
                () => MediaKeyHelper.TryPressNextTrackDetailedAsync(cancellationToken: cancellation.Token));

            Assert.Equal(0, systemCommandCount);
            Assert.Equal(0, nativeFallbackCount);
        }
        finally
        {
            MediaKeyHelper.ResetTestHooks();
        }
    }

    [Fact]
    public void TryPressNextTrackDetailed_ReportsSystemMediaOverrideRoute()
    {
        try
        {
            MediaKeyHelper.SystemMediaCommandOverrideForTests = static command =>
                command == MediaKeyHelper.SystemMediaCommand.NextTrack;
            MediaKeyHelper.SendInputOverrideForTests = static _ => throw new InvalidOperationException("native fallback should not run");

            MediaKeyHelper.MediaCommandSendOutcome outcome = MediaKeyHelper.TryPressNextTrackDetailed();

            Assert.True(outcome.Sent);
            Assert.Equal(MediaKeyHelper.MediaCommandRouteKind.TestOverride, outcome.Route);
            Assert.False(outcome.UsedSendInputFallback);
            Assert.Null(outcome.FailureReason);
            Assert.True(outcome.ElapsedMs >= 0);
        }
        finally
        {
            MediaKeyHelper.ResetTestHooks();
        }
    }

    [Fact]
    public void TryPressNextTrackDetailed_HonorsExplicitFallbackSuppression_WhenDetailedCommandRequestsIt()
    {
        try
        {
            MediaKeyHelper.DetailedSystemMediaCommandOverrideForTests = static _ => new MediaKeyHelper.MediaCommandSendOutcome(
                Sent: false,
                MediaKeyHelper.MediaCommandRouteKind.ControllableGsmc,
                SuppressFallback: true,
                CandidateSourceAppUserModelId: "Spotify.exe",
                FailureReason: "fallback-suppressed");
            MediaKeyHelper.SendInputOverrideForTests = static _ => throw new InvalidOperationException("native fallback should not run");

            MediaKeyHelper.MediaCommandSendOutcome outcome = MediaKeyHelper.TryPressNextTrackDetailed();

            Assert.False(outcome.Sent);
            Assert.Equal(MediaKeyHelper.MediaCommandRouteKind.ControllableGsmc, outcome.Route);
            Assert.True(outcome.SuppressFallback);
            Assert.False(outcome.UsedSendInputFallback);
            Assert.Equal("fallback-suppressed", outcome.FailureReason);
        }
        finally
        {
            MediaKeyHelper.ResetTestHooks();
        }
    }

    [Fact]
    public void TryPressNextTrackDetailed_UsesNativeFallback_WhenNoSystemMediaCandidateExists()
    {
        try
        {
            MediaKeyHelper.DetailedSystemMediaCommandOverrideForTests = static _ => new MediaKeyHelper.MediaCommandSendOutcome(
                Sent: false,
                MediaKeyHelper.MediaCommandRouteKind.None,
                FailureReason: "no-system-media-candidate");
            MediaKeyHelper.SendInputOverrideForTests = static _ => (2u, 0);

            MediaKeyHelper.MediaCommandSendOutcome outcome = MediaKeyHelper.TryPressNextTrackDetailed();

            Assert.True(outcome.Sent);
            Assert.Equal(MediaKeyHelper.MediaCommandRouteKind.SendInputFallback, outcome.Route);
            Assert.True(outcome.UsedSendInputFallback);
            Assert.Null(outcome.FailureReason);
        }
        finally
        {
            MediaKeyHelper.ResetTestHooks();
        }
    }

    [Fact]
    public void NativeFallback_StampsSyntheticInputMarker()
    {
        nuint observedMarker = 0;
        try
        {
            MediaKeyHelper.DetailedSystemMediaCommandOverrideForTests = static _ => new MediaKeyHelper.MediaCommandSendOutcome(
                Sent: false,
                MediaKeyHelper.MediaCommandRouteKind.None,
                FailureReason: "no-system-media-candidate");
            MediaKeyHelper.DetailedSendInputOverrideForTests = (_, marker, _) =>
            {
                observedMarker = marker;
                return (2u, 0);
            };

            Assert.True(MediaKeyHelper.TryPressPlayPause());
            Assert.Equal(AppConstants.Hotkeys.SyntheticMediaInputMarker, observedMarker);
        }
        finally
        {
            MediaKeyHelper.ResetTestHooks();
        }
    }

    [Fact]
    public void TryPressPlayPauseDetailed_UsesNativeFallback_WhenNoSystemMediaCandidateExists()
    {
        try
        {
            MediaKeyHelper.DetailedSystemMediaCommandOverrideForTests = static _ => new MediaKeyHelper.MediaCommandSendOutcome(
                Sent: false,
                MediaKeyHelper.MediaCommandRouteKind.None,
                FailureReason: "no-system-media-candidate");
            MediaKeyHelper.SendInputOverrideForTests = static _ => (2u, 0);

            MediaKeyHelper.MediaCommandSendOutcome outcome = MediaKeyHelper.TryPressPlayPauseDetailed();

            Assert.True(outcome.Sent);
            Assert.Equal(MediaKeyHelper.MediaCommandRouteKind.SendInputFallback, outcome.Route);
            Assert.True(outcome.UsedSendInputFallback);
        }
        finally
        {
            MediaKeyHelper.ResetTestHooks();
        }
    }

    [Fact]
    public void TryPressPreviousTrackDetailed_ReportsNativeFallbackFailure()
    {
        try
        {
            MediaKeyHelper.DetailedSystemMediaCommandOverrideForTests = static _ => new MediaKeyHelper.MediaCommandSendOutcome(
                Sent: false,
                MediaKeyHelper.MediaCommandRouteKind.None,
                FailureReason: "no-system-media-candidate");
            MediaKeyHelper.SendInputOverrideForTests = static _ => (1u, 5);

            MediaKeyHelper.MediaCommandSendOutcome outcome = MediaKeyHelper.TryPressPreviousTrackDetailed();

            Assert.False(outcome.Sent);
            Assert.Equal(MediaKeyHelper.MediaCommandRouteKind.SendInputFallback, outcome.Route);
            Assert.True(outcome.UsedSendInputFallback);
            Assert.Equal("sendinput-partial", outcome.FailureReason);
            Assert.Equal(5, outcome.ErrorCode);
        }
        finally
        {
            MediaKeyHelper.ResetTestHooks();
        }
    }

    [Fact]
    public async Task ProbeSystemMediaManagerAsync_ReacquiresManagerAfterCachedManagerBecomesUnusable()
    {
        // A manager cached by an earlier test would bypass the request override.
        MediaKeyHelper.ResetTestHooks();
        int managerRequestCount = 0;
        try
        {
            MediaKeyHelper.SystemMediaManagerRequestOverrideForTests = () =>
            {
                managerRequestCount++;
                return Task.FromResult<global::Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager>(null!);
            };
            bool firstProbeSucceeded = await MediaKeyHelper.ProbeSystemMediaManagerForTestsAsync();
            bool secondProbeSucceeded = await MediaKeyHelper.ProbeSystemMediaManagerForTestsAsync();

            Assert.False(firstProbeSucceeded);
            Assert.False(secondProbeSucceeded);
            Assert.Equal(2, managerRequestCount);
        }
        finally
        {
            MediaKeyHelper.ResetTestHooks();
        }
    }

    [Fact]
    public async Task ProbeSystemMediaManagerAsync_ReacquiresAfterPendingRequestIsCancelled()
    {
        // A manager cached by an earlier test would bypass the request override.
        MediaKeyHelper.ResetTestHooks();
        int managerRequestCount = 0;
        try
        {
            MediaKeyHelper.SystemMediaManagerRequestOverrideForTests = () =>
            {
                managerRequestCount++;
                return new TaskCompletionSource<global::Windows.Media.Control.GlobalSystemMediaTransportControlsSessionManager>(
                    TaskCreationOptions.RunContinuationsAsynchronously).Task;
            };

            Assert.False(await MediaKeyHelper.ProbeCancelledSystemMediaManagerForTestsAsync());
            Assert.False(await MediaKeyHelper.ProbeCancelledSystemMediaManagerForTestsAsync());
            Assert.Equal(2, managerRequestCount);
        }
        finally
        {
            MediaKeyHelper.ResetTestHooks();
        }
    }

    [Fact]
    public void TryPressPlayPause_FallsBackToNativeSend_WhenSystemMediaCommandDoesNotHandle()
    {
        try
        {
            MediaKeyHelper.SystemMediaCommandOverrideForTests = static _ => false;
            MediaKeyHelper.SendInputOverrideForTests = static _ => (2u, 0);

            bool sent = MediaKeyHelper.TryPressPlayPause();

            Assert.True(sent);
        }
        finally
        {
            MediaKeyHelper.ResetTestHooks();
        }
    }

    [Fact]
    public void TryPressPlayPause_ReturnsTrue_WhenNativeSendSucceeds()
    {
        try
        {
            MediaKeyHelper.SendInputOverrideForTests = static _ => (2u, 0);

            bool sent = MediaKeyHelper.TryPressPlayPause();

            Assert.True(sent);
        }
        finally
        {
            MediaKeyHelper.ResetTestHooks();
        }
    }

    [Fact]
    public void TryPressNextTrack_LogsFailure_WhenNativeSendReturnsPartialCount()
    {
        using var logScope = new TestLoggerScope(nameof(TryPressNextTrack_LogsFailure_WhenNativeSendReturnsPartialCount), "mediakey.log");

        try
        {
            MediaKeyHelper.LoggerOverrideForTests = logScope.Logger;
            MediaKeyHelper.SendInputOverrideForTests = static _ => (1u, 5);

            bool sent = MediaKeyHelper.TryPressNextTrack();

            Assert.False(sent);

            string logText = logScope.DisposeAndReadLogText();
            Assert.Contains("media-key-send-failed:NextTrack", logText, StringComparison.Ordinal);
            Assert.Contains("Win32Exception", logText, StringComparison.Ordinal);
        }
        finally
        {
            MediaKeyHelper.ResetTestHooks();
        }
    }

    [Fact]
    public void TryPressPreviousTrack_LogsException_WhenNativeSendThrows()
    {
        using var logScope = new TestLoggerScope(nameof(TryPressPreviousTrack_LogsException_WhenNativeSendThrows), "mediakey.log");

        try
        {
            MediaKeyHelper.LoggerOverrideForTests = logScope.Logger;
            MediaKeyHelper.SendInputOverrideForTests = static _ => throw new InvalidOperationException("boom");

            bool sent = MediaKeyHelper.TryPressPreviousTrack();

            Assert.False(sent);

            string logText = logScope.DisposeAndReadLogText();
            Assert.Contains("media-key-send-exception:PreviousTrack", logText, StringComparison.Ordinal);
            Assert.Contains("InvalidOperationException", logText, StringComparison.Ordinal);
        }
        finally
        {
            MediaKeyHelper.ResetTestHooks();
        }
    }

}
