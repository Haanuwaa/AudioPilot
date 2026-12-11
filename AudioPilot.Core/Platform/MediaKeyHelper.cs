using System.Diagnostics;
using System.Runtime.InteropServices;
using AudioPilot.Constants;
using AudioPilot.Logging;
using Windows.Media.Control;

namespace AudioPilot.Platform
{
    public static partial class MediaKeyHelper
    {
        private const uint ExpectedInputCount = 2;

        [LibraryImport("user32.dll", SetLastError = true)]
        private static partial uint SendInput(uint nInputs, [In] INPUT[] pInputs, int cbSize);

        [StructLayout(LayoutKind.Sequential)]
        private struct INPUT
        {
            public uint type;
            public InputUnion U;
            public static int Size => Marshal.SizeOf<INPUT>();
        }

        [StructLayout(LayoutKind.Explicit)]
        private struct InputUnion
        {
            [FieldOffset(0)] public MOUSEINPUT mi;
            [FieldOffset(0)] public KEYBDINPUT ki;
            [FieldOffset(0)] public HARDWAREINPUT hi;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct KEYBDINPUT
        {
            public ushort wVk;
            public ushort wScan;
            public uint dwFlags;
            public uint time;
            public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MOUSEINPUT
        {
            public int dx; public int dy; public uint mouseData; public uint dwFlags; public uint time; public IntPtr dwExtraInfo;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct HARDWAREINPUT
        {
            public uint uMsg; public ushort wParamL; public ushort wParamH;
        }

        private const uint INPUT_KEYBOARD = 1;
        private const uint KEYEVENTF_EXTENDEDKEY = 0x0001;
        private const uint KEYEVENTF_KEYUP = 0x0002;

        private const ushort VK_MEDIA_NEXT_TRACK = 0xB0;
        private const ushort VK_MEDIA_PREV_TRACK = 0xB1;
        private const ushort VK_MEDIA_PLAY_PAUSE = 0xB3;

        internal enum SystemMediaCommand
        {
            PlayPause,
            NextTrack,
            PreviousTrack,
        }

        internal enum MediaCommandRouteKind
        {
            None,
            Delegate,
            TestOverride,
            CurrentGsmc,
            PlayingGsmc,
            ControllableGsmc,
            SendInputFallback,
        }

        internal enum PlayPauseOperation
        {
            None,
            Toggle,
            Play,
            Pause,
        }

        internal readonly record struct MediaCommandSendOutcome(
            bool Sent,
            MediaCommandRouteKind Route,
            bool SuppressFallback = false,
            string? CandidateSourceAppUserModelId = null,
            string? FailureReason = null,
            double ElapsedMs = 0,
            int? ErrorCode = null,
            string? UnsupportedNavigationSourceAppUserModelId = null)
        {
            public static MediaCommandSendOutcome FromDelegate(bool sent) =>
                new(sent, MediaCommandRouteKind.Delegate, FailureReason: sent ? null : "delegate-returned-false");

            public bool UsedSendInputFallback => Route == MediaCommandRouteKind.SendInputFallback;
            public string? CommandTargetSourceAppUserModelId => Sent && !UsedSendInputFallback ? CandidateSourceAppUserModelId : null;
            public bool IsUnconfirmed => !Sent && SuppressFallback && FailureReason is "gsmc-command-timeout" or "gsmc-command-fault";
        }

        private enum SystemMediaCommandCandidateKind
        {
            Current,
            Playing,
            Controllable,
        }

        private readonly record struct ObservedSessionPlaybackInfo(
            GlobalSystemMediaTransportControlsSession Session,
            GlobalSystemMediaTransportControlsSessionPlaybackInfo? PlaybackInfo);

        private readonly record struct SystemMediaCommandCandidate(
            GlobalSystemMediaTransportControlsSession Session,
            GlobalSystemMediaTransportControlsSessionPlaybackInfo PlaybackInfo,
            SystemMediaCommandCandidateKind Kind);

        private readonly record struct SystemMediaManagerLease(
            GlobalSystemMediaTransportControlsSessionManager Manager,
            Task<GlobalSystemMediaTransportControlsSessionManager> RequestTask);

        private readonly record struct SystemMediaSessionState(
            IReadOnlyList<GlobalSystemMediaTransportControlsSession> Sessions,
            GlobalSystemMediaTransportControlsSession? Current);

        private static readonly Lock _lock = new();
        private static readonly Lock _systemMediaManagerLock = new();
        private static Task<GlobalSystemMediaTransportControlsSessionManager>? _systemMediaManagerTask;

        internal static Func<ushort, (uint Result, int ErrorCode)>? SendInputOverrideForTests { get; set; }
        internal static Func<ushort, nuint, bool, (uint Result, int ErrorCode)>? DetailedSendInputOverrideForTests { get; set; }
        internal static Func<Task<GlobalSystemMediaTransportControlsSessionManager>>? SystemMediaManagerRequestOverrideForTests { get; set; }
        internal static Func<SystemMediaCommand, MediaCommandSendOutcome>? DetailedSystemMediaCommandOverrideForTests { get; set; }
        internal static Func<SystemMediaCommand, bool>? SystemMediaCommandOverrideForTests { get; set; }
        internal static ILogger? LoggerOverrideForTests { get; set; }

        public static bool TryPressPlayPause() => TryPressPlayPauseDetailed().Sent;
        public static bool TryPressNextTrack() => TryPressNextTrackDetailed().Sent;
        public static bool TryPressPreviousTrack() => TryPressPreviousTrackDetailed().Sent;
        public static async Task<bool> TryPressNextTrackAsync(CancellationToken cancellationToken = default) => (await TryPressNextTrackDetailedAsync(cancellationToken).ConfigureAwait(false)).Sent;
        internal static MediaCommandSendOutcome TryPressPlayPauseDetailed() => SendCommandDetailed(SystemMediaCommand.PlayPause, VK_MEDIA_PLAY_PAUSE, "PlayPause");
        internal static MediaCommandSendOutcome TryPressNextTrackDetailed() => SendCommandDetailed(SystemMediaCommand.NextTrack, VK_MEDIA_NEXT_TRACK, "NextTrack");
        internal static MediaCommandSendOutcome TryPressPreviousTrackDetailed() => SendCommandDetailed(SystemMediaCommand.PreviousTrack, VK_MEDIA_PREV_TRACK, "PreviousTrack");
        internal static Task<MediaCommandSendOutcome> TryPressPlayPauseDetailedAsync(CancellationToken cancellationToken = default) => SendCommandDetailedAsync(SystemMediaCommand.PlayPause, VK_MEDIA_PLAY_PAUSE, "PlayPause", cancellationToken);
        internal static Task<MediaCommandSendOutcome> TryPressNextTrackDetailedAsync(CancellationToken cancellationToken = default) => SendCommandDetailedAsync(SystemMediaCommand.NextTrack, VK_MEDIA_NEXT_TRACK, "NextTrack", cancellationToken);
        internal static Task<MediaCommandSendOutcome> TryPressPreviousTrackDetailedAsync(CancellationToken cancellationToken = default) => SendCommandDetailedAsync(SystemMediaCommand.PreviousTrack, VK_MEDIA_PREV_TRACK, "PreviousTrack", cancellationToken);
        public static async Task PrewarmSystemMediaCommandsAsync(CancellationToken cancellationToken = default)
        {
            if (DetailedSystemMediaCommandOverrideForTests != null
                || SystemMediaCommandOverrideForTests != null
                || DetailedSendInputOverrideForTests != null
                || SendInputOverrideForTests != null)
            {
                return;
            }

            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                using var timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(AppConstants.Timing.SystemMediaCommandTimeoutMs));
                _ = (await GetSystemMediaManagerAsync(timeoutCts.Token).ConfigureAwait(false)).Manager;
                GetLogger()?.Trace("MediaKeyHelper", "media-command-gsmc-prewarm-completed", nameof(PrewarmSystemMediaCommandsAsync));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
            }
            catch (OperationCanceledException)
            {
                GetLogger()?.Trace("MediaKeyHelper", () => $"media-command-gsmc-prewarm-timeout timeoutMs={AppConstants.Timing.SystemMediaCommandTimeoutMs}", nameof(PrewarmSystemMediaCommandsAsync));
            }
            catch (Exception ex)
            {
                ResetFaultedSystemMediaManagerTask();
                GetLogger()?.Trace("MediaKeyHelper", () => $"media-command-gsmc-prewarm-failed reason={ex.GetType().Name}", nameof(PrewarmSystemMediaCommandsAsync));
            }
        }

        private static MediaCommandSendOutcome SendCommandDetailed(SystemMediaCommand command, ushort fallbackVk, string keyName)
        {
            long started = Stopwatch.GetTimestamp();
            lock (_lock)
            {
                MediaCommandSendOutcome result = TrySendSystemMediaCommand(command, keyName);
                if (result.Sent)
                {
                    return CompleteOutcome(result, started);
                }

                if (result.SuppressFallback)
                {
                    return CompleteOutcome(result, started);
                }

                return CompleteOutcome(SendInputFallback(fallbackVk, keyName, result), started);
            }
        }

        private static async Task<MediaCommandSendOutcome> SendCommandDetailedAsync(SystemMediaCommand command, ushort fallbackVk, string keyName, CancellationToken cancellationToken)
        {
            long started = Stopwatch.GetTimestamp();
            MediaCommandSendOutcome result = await TrySendSystemMediaCommandAsync(command, keyName, cancellationToken).ConfigureAwait(false);
            if (result.Sent)
            {
                return CompleteOutcome(result, started);
            }

            if (result.SuppressFallback)
            {
                return CompleteOutcome(result, started);
            }

            cancellationToken.ThrowIfCancellationRequested();
            lock (_lock)
            {
                cancellationToken.ThrowIfCancellationRequested();
                return CompleteOutcome(SendInputFallback(fallbackVk, keyName, result), started);
            }
        }

        internal static void ResetTestHooks()
        {
            SendInputOverrideForTests = null;
            DetailedSendInputOverrideForTests = null;
            SystemMediaManagerRequestOverrideForTests = null;
            DetailedSystemMediaCommandOverrideForTests = null;
            SystemMediaCommandOverrideForTests = null;
            LoggerOverrideForTests = null;
            ResetSystemMediaManagerTask();
        }

        private static MediaCommandSendOutcome TrySendSystemMediaCommand(SystemMediaCommand command, string keyName)
            => TrySendSystemMediaCommandAsync(command, keyName, CancellationToken.None).GetAwaiter().GetResult();

        private static async Task<MediaCommandSendOutcome> TrySendSystemMediaCommandAsync(SystemMediaCommand command, string keyName, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (DetailedSystemMediaCommandOverrideForTests != null)
            {
                return DetailedSystemMediaCommandOverrideForTests(command);
            }

            if (SystemMediaCommandOverrideForTests != null)
            {
                bool sent = SystemMediaCommandOverrideForTests(command);
                return new MediaCommandSendOutcome(
                    sent,
                    MediaCommandRouteKind.TestOverride,
                    FailureReason: sent ? null : "test-override-returned-false");
            }

            if (DetailedSendInputOverrideForTests != null || SendInputOverrideForTests != null)
            {
                return new MediaCommandSendOutcome(
                    Sent: false,
                    MediaCommandRouteKind.None,
                    FailureReason: "sendinput-test-override");
            }

            try
            {
                using CancellationTokenSource timeoutCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                timeoutCts.CancelAfter(TimeSpan.FromMilliseconds(AppConstants.Timing.SystemMediaCommandTimeoutMs));
                return await TrySendSystemMediaCommandCoreAsync(command, keyName, timeoutCts.Token, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (OperationCanceledException)
            {
                GetLogger()?.Trace("MediaKeyHelper", () => $"media-command-gsmc-timeout:{keyName} timeoutMs={AppConstants.Timing.SystemMediaCommandTimeoutMs}", nameof(TrySendSystemMediaCommand));
                return new MediaCommandSendOutcome(Sent: false, MediaCommandRouteKind.None, FailureReason: "gsmc-timeout");
            }
            catch (Exception ex)
            {
                ResetFaultedSystemMediaManagerTask();
                GetLogger()?.Trace("MediaKeyHelper", () => $"media-command-gsmc-fallback:{keyName} reason={ex.GetType().Name}", nameof(TrySendSystemMediaCommand));
                return new MediaCommandSendOutcome(Sent: false, MediaCommandRouteKind.None, FailureReason: $"gsmc-{ex.GetType().Name}");
            }
        }

        private static MediaCommandSendOutcome SendInputFallback(ushort fallbackVk, string keyName, MediaCommandSendOutcome previousOutcome)
        {
            try
            {
                var (result, errorCode) = SendInputMediaKey(fallbackVk);

                if (result != ExpectedInputCount)
                {
                    if (result == 1)
                    {
                        TryReleaseMediaKey(fallbackVk, keyName);
                    }
                    Exception failure = errorCode != 0
                        ? new System.ComponentModel.Win32Exception(errorCode)
                        : new InvalidOperationException($"SendInput returned {result} instead of {ExpectedInputCount}.");
                    GetLogger()?.Error("MediaKeyHelper", $"media-key-send-failed:{keyName}", nameof(SendCommandDetailed), failure);
                    return previousOutcome with
                    {
                        Sent = false,
                        Route = MediaCommandRouteKind.SendInputFallback,
                        FailureReason = "sendinput-partial",
                        ErrorCode = errorCode,
                    };
                }

                return previousOutcome with
                {
                    Sent = true,
                    Route = MediaCommandRouteKind.SendInputFallback,
                    FailureReason = null,
                    ErrorCode = null,
                };
            }
            catch (Exception ex)
            {
                GetLogger()?.Error("MediaKeyHelper", $"media-key-send-exception:{keyName}", nameof(SendCommandDetailed), ex);
                return previousOutcome with
                {
                    Sent = false,
                    Route = MediaCommandRouteKind.SendInputFallback,
                    FailureReason = $"sendinput-{ex.GetType().Name}",
                };
            }
        }

        private static async Task<MediaCommandSendOutcome> TrySendSystemMediaCommandCoreAsync(SystemMediaCommand command, string keyName, CancellationToken cancellationToken, CancellationToken callerCancellationToken)
        {
            SystemMediaManagerLease managerLease = await GetSystemMediaManagerAsync(cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();

            SystemMediaSessionState sessionState = ReadSystemMediaSessionState(managerLease);
            IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions = sessionState.Sessions;
            GlobalSystemMediaTransportControlsSession? current = sessionState.Current;

            var (candidates, observedSessions, currentPlaybackInfo) = SelectSystemMediaCommandCandidatesWithCache(sessions, current, command);
            LogRoutingDiagnosticsIfNeeded(
                observedSessions,
                current,
                currentPlaybackInfo,
                candidates,
                command,
                keyName);

            foreach (SystemMediaCommandCandidate candidate in candidates)
            {
                callerCancellationToken.ThrowIfCancellationRequested();
                MediaCommandSendOutcome outcome;
                try
                {
                    // Give each actual command submission its own timeout budget so earlier manager/enumeration
                    // work cannot starve the submitted WinRT RPC into a spurious gsmc-command-timeout.
                    using CancellationTokenSource commandTimeoutCts = CancellationTokenSource.CreateLinkedTokenSource(callerCancellationToken);
                    commandTimeoutCts.CancelAfter(TimeSpan.FromMilliseconds(AppConstants.Timing.SystemMediaCommandTimeoutMs));
                    outcome = await ResolveSubmittedCommandOutcomeAsync(
                        TrySendSystemMediaCommandAsync(candidate, command, commandTimeoutCts.Token),
                        BuildSystemMediaOutcome(false, candidate, false, null),
                        callerCancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (callerCancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception ex)
                {
                    GetLogger()?.Trace(
                        "MediaKeyHelper",
                        () => $"media-command-candidate-failed:{keyName} candidate={candidate.Kind} source={GetSafeSessionSourceForLog(candidate.Session)} reason={ex.GetType().Name}",
                        nameof(TrySendSystemMediaCommand));
                    return BuildSystemMediaOutcome(false, candidate, true, "gsmc-command-fault") with { ErrorCode = ex.HResult };
                }

                if (outcome.SuppressFallback)
                {
                    GetLogger()?.Trace(
                        "MediaKeyHelper",
                        () => $"media-command-outcome-unknown:{keyName} candidate={candidate.Kind} source={GetSafeSessionSourceForLog(candidate.Session)} reason={outcome.FailureReason} fallbackSuppressed=true",
                        nameof(TrySendSystemMediaCommand));
                    return outcome;
                }

                if (outcome.Sent)
                {
                    GetLogger()?.Trace(
                        "MediaKeyHelper",
                        () => $"media-command-sent:gsmc:{keyName} candidate={candidate.Kind} source={GetSafeSessionSourceForLog(candidate.Session)}",
                        nameof(TrySendSystemMediaCommand));
                    return outcome;
                }

                if (outcome.FailureReason is not null)
                {
                    GetLogger()?.Trace("MediaKeyHelper",
                        () => $"media-command-candidate-rejected:{keyName} candidate={candidate.Kind} source={GetSafeSessionSourceForLog(candidate.Session)} reason={outcome.FailureReason} errorCode={outcome.ErrorCode}",
                        nameof(TrySendSystemMediaCommand));
                }
            }

            return new MediaCommandSendOutcome(
                Sent: false,
                MediaCommandRouteKind.None,
                SuppressFallback: false,
                FailureReason: "no-system-media-candidate",
                UnsupportedNavigationSourceAppUserModelId: candidates.Count == 0
                    ? TryGetUnsupportedNavigationSource(sessions, current, command)
                    : null);
        }

        private static string? TryGetUnsupportedNavigationSource(
            IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions,
            GlobalSystemMediaTransportControlsSession? current,
            SystemMediaCommand command)
        {
            if (sessions.Count != 1 || current is null || command == SystemMediaCommand.PlayPause) return null;
            try
            {
                GlobalSystemMediaTransportControlsSession session = sessions[0];
                GlobalSystemMediaTransportControlsSessionPlaybackInfo? info = session.GetPlaybackInfo();
                bool? supported = info?.Controls is { } controls ? command switch
                {
                    SystemMediaCommand.NextTrack => controls.IsNextEnabled,
                    SystemMediaCommand.PreviousTrack => controls.IsPreviousEnabled,
                    _ => null,
                } : null;
                return SelectUnsupportedNavigationSource(command, sessions.Count,
                    current.SourceAppUserModelId, session.SourceAppUserModelId, supported);
            }
            catch (Exception ex)
            {
                GetLogger()?.Trace("MediaKeyHelper", $"Navigation capability could not be established. {ex.GetType().Name}");
                return null;
            }
        }

        internal static string? SelectUnsupportedNavigationSource(SystemMediaCommand command, int sessionCount,
            string? currentSource, string? sessionSource, bool? supported)
        {
            return command is SystemMediaCommand.NextTrack or SystemMediaCommand.PreviousTrack
                && sessionCount == 1 && supported == false
                && !string.IsNullOrWhiteSpace(currentSource)
                && string.Equals(currentSource, sessionSource, StringComparison.OrdinalIgnoreCase)
                    ? currentSource : null;
        }

        /// <summary>Prevents automatic resends when a submitted command times out or fails with an uncertain outcome.</summary>
        internal static async Task<MediaCommandSendOutcome> ResolveSubmittedCommandOutcomeAsync(
            Task<bool> commandTask,
            MediaCommandSendOutcome pendingOutcome,
            CancellationToken callerCancellationToken)
        {
            try
            {
                bool sent = await commandTask.ConfigureAwait(false);
                return pendingOutcome with { Sent = sent };
            }
            catch (OperationCanceledException) when (!callerCancellationToken.IsCancellationRequested)
            {
                return pendingOutcome with
                {
                    Sent = false,
                    SuppressFallback = true,
                    FailureReason = "gsmc-command-timeout",
                };
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex)
            {
                bool rejected = IsDefiniteMediaCommandRejection(ex);
                return pendingOutcome with
                {
                    Sent = false,
                    SuppressFallback = !rejected,
                    FailureReason = rejected ? "gsmc-command-rejected" : "gsmc-command-fault",
                    ErrorCode = ex.HResult,
                };
            }
        }

        /// <summary>Only documented rejections or unexecuted calls permit an automatic fallback after an exception.</summary>
        internal static bool IsDefiniteMediaCommandRejection(Exception exception) => exception.HResult is
            unchecked((int)0x80004001) or // E_NOTIMPL
            unchecked((int)0x80070005) or // E_ACCESSDENIED
            unchecked((int)0x80070057) or // E_INVALIDARG
            unchecked((int)0x80070032) or // ERROR_NOT_SUPPORTED
            unchecked((int)0x80010001) or // RPC_E_CALL_REJECTED
            unchecked((int)0x8001000A) or // RPC_E_CANTTRANSMIT_CALL
            unchecked((int)0x80010012) or // RPC_E_SERVER_DIED_DNE
            unchecked((int)0x8001010A) or // RPC_E_SERVERCALL_RETRYLATER
            unchecked((int)0x8001010B) or // RPC_E_SERVERCALL_REJECTED
            unchecked((int)0x800706BF);   // RPC_S_CALL_FAILED_DNE

        private static MediaCommandSendOutcome BuildSystemMediaOutcome(
            bool sent,
            SystemMediaCommandCandidate candidate,
            bool suppressFallback,
            string? failureReason)
        {
            return new MediaCommandSendOutcome(
                sent,
                GetRouteKind(candidate.Kind),
                SuppressFallback: suppressFallback,
                CandidateSourceAppUserModelId: GetSafeSessionSource(candidate.Session),
                FailureReason: failureReason);
        }

        private static MediaCommandRouteKind GetRouteKind(SystemMediaCommandCandidateKind candidateKind)
        {
            return candidateKind switch
            {
                SystemMediaCommandCandidateKind.Current => MediaCommandRouteKind.CurrentGsmc,
                SystemMediaCommandCandidateKind.Playing => MediaCommandRouteKind.PlayingGsmc,
                SystemMediaCommandCandidateKind.Controllable => MediaCommandRouteKind.ControllableGsmc,
                _ => MediaCommandRouteKind.None,
            };
        }

        private static MediaCommandSendOutcome CompleteOutcome(MediaCommandSendOutcome outcome, long startedTimestamp)
        {
            return outcome with
            {
                ElapsedMs = Stopwatch.GetElapsedTime(startedTimestamp).TotalMilliseconds,
            };
        }

        private static void LogRoutingDiagnosticsIfNeeded(
            IReadOnlyList<ObservedSessionPlaybackInfo> observedSessions,
            GlobalSystemMediaTransportControlsSession? current,
            GlobalSystemMediaTransportControlsSessionPlaybackInfo? currentPlaybackInfo,
            IReadOnlyCollection<SystemMediaCommandCandidate> candidates,
            SystemMediaCommand command,
            string keyName)
        {
            ILogger? logger = GetLogger();
            if (logger == null ||
                !logger.IsEnabled(LogLevel.Debug))
            {
                return;
            }

            try
            {
                bool currentSupports = currentPlaybackInfo != null && SupportsSystemMediaCommand(currentPlaybackInfo, command);
                int commandableCount = 0;
                int playingCount = 0;
                bool anyPlayingCommandable = false;
                for (int i = 0; i < observedSessions.Count; i++)
                {
                    GlobalSystemMediaTransportControlsSessionPlaybackInfo? info = observedSessions[i].PlaybackInfo;
                    if (info == null)
                    {
                        continue;
                    }

                    bool isPlaying = info.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing;
                    if (isPlaying)
                    {
                        playingCount++;
                    }

                    if (SupportsSystemMediaCommand(info, command))
                    {
                        commandableCount++;
                        if (isPlaying)
                        {
                            anyPlayingCommandable = true;
                        }
                    }
                }

                string currentSource = LogPrivacy.Id(current?.SourceAppUserModelId);
                string sessionDetails = logger.IsEnabled(LogLevel.Trace)
                    ? $" sessionSummary={BuildMediaCommandSessionSummary(observedSessions, command)}"
                    : string.Empty;
                string routeSelectionReason = ClassifyRouteSelectionReason(
                    observedSessions.Count,
                    commandableCount > 0,
                    current is not null,
                    currentSupports,
                    anyPlayingCommandable);
                string nextRoute = candidates.Count == 0
                    ? "none"
                    : candidates.First().Kind.ToString();

                logger.Debug(
                    "MediaKeyHelper",
                    () => $"media-command-routing-diagnostics | command={keyName} selectionReason={routeSelectionReason} nextRoute={nextRoute} sessions={observedSessions.Count} commandable={commandableCount} playing={playingCount} currentSource={currentSource} currentSupports={currentSupports} candidateRoutes={candidates.Count}{sessionDetails}",
                    nameof(TrySendSystemMediaCommand));
            }
            catch (Exception ex)
            {
                logger.Debug(
                    "MediaKeyHelper",
                    () => $"media-command-routing-diagnostics-failed | command={keyName} reason={ex.GetType().Name}",
                    nameof(TrySendSystemMediaCommand));
            }
        }

        private static string BuildMediaCommandSessionSummary(
            IReadOnlyList<ObservedSessionPlaybackInfo> observedSessions,
            SystemMediaCommand command)
        {
            if (observedSessions.Count == 0)
            {
                return "[]";
            }

            IEnumerable<string> summaries = observedSessions.Take(5).Select(observed =>
            {
                string status = observed.PlaybackInfo?.PlaybackStatus.ToString() ?? "Unknown";
                bool supports = observed.PlaybackInfo != null && SupportsSystemMediaCommand(observed.PlaybackInfo, command);
                return $"{LogPrivacy.Id(GetSafeSessionSource(observed.Session))}:status={status}:supports={supports}";
            });

            string suffix = observedSessions.Count > 5 ? $",+{observedSessions.Count - 5}" : string.Empty;
            return $"[{string.Join(",", summaries)}{suffix}]";
        }

        private static string ClassifyRouteSelectionReason(
            int sessionCount,
            bool anyCommandable,
            bool hasCurrentSession,
            bool currentSupports,
            bool anyPlayingCommandable)
        {
            if (sessionCount == 0)
            {
                return "NoMediaSessions";
            }

            if (!anyCommandable)
            {
                return "NoCommandableSessions";
            }

            if (currentSupports)
            {
                return "CurrentCommandable";
            }

            if (anyPlayingCommandable)
            {
                return "PlayingCommandable";
            }

            return !hasCurrentSession
                ? "NoCurrentSession"
                : "ControllableFallback";
        }

        private static async Task<bool> TrySendSystemMediaCommandAsync(
            SystemMediaCommandCandidate candidate,
            SystemMediaCommand command,
            CancellationToken cancellationToken)
        {
            GlobalSystemMediaTransportControlsSession session = candidate.Session;
            return command switch
            {
                SystemMediaCommand.PlayPause => await TrySendPlayPauseAsync(session, candidate.PlaybackInfo, cancellationToken).ConfigureAwait(false),
                SystemMediaCommand.NextTrack => await session.TrySkipNextAsync().AsTask(cancellationToken).ConfigureAwait(false),
                SystemMediaCommand.PreviousTrack => await session.TrySkipPreviousAsync().AsTask(cancellationToken).ConfigureAwait(false),
                _ => false,
            };
        }

        private static async Task<bool> TrySendPlayPauseAsync(
            GlobalSystemMediaTransportControlsSession session,
            GlobalSystemMediaTransportControlsSessionPlaybackInfo playbackInfo,
            CancellationToken cancellationToken)
        {
            PlayPauseOperation operation = SelectPlayPauseOperation(
                playbackInfo.PlaybackStatus,
                playbackInfo.Controls.IsPlayPauseToggleEnabled,
                playbackInfo.Controls.IsPlayEnabled,
                playbackInfo.Controls.IsPauseEnabled);

            return operation switch
            {
                PlayPauseOperation.Toggle => await session.TryTogglePlayPauseAsync().AsTask(cancellationToken).ConfigureAwait(false),
                PlayPauseOperation.Play => await session.TryPlayAsync().AsTask(cancellationToken).ConfigureAwait(false),
                PlayPauseOperation.Pause => await session.TryPauseAsync().AsTask(cancellationToken).ConfigureAwait(false),
                _ => false,
            };
        }

        internal static PlayPauseOperation SelectPlayPauseOperation(
            GlobalSystemMediaTransportControlsSessionPlaybackStatus playbackStatus,
            bool canToggle,
            bool canPlay,
            bool canPause)
        {
            if (canToggle)
            {
                return PlayPauseOperation.Toggle;
            }

            if (playbackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
            {
                return canPause ? PlayPauseOperation.Pause : PlayPauseOperation.None;
            }

            return canPlay ? PlayPauseOperation.Play : PlayPauseOperation.None;
        }

        private static SystemMediaSessionState ReadSystemMediaSessionState(SystemMediaManagerLease managerLease)
        {
            try
            {
                return new SystemMediaSessionState(
                    managerLease.Manager.GetSessions(),
                    managerLease.Manager.GetCurrentSession());
            }
            catch
            {
                InvalidateSystemMediaManagerTask(managerLease.RequestTask);
                throw;
            }
        }

        internal static Task<bool> ProbeSystemMediaManagerForTestsAsync() =>
            ProbeSystemMediaManagerCoreForTestsAsync(CancellationToken.None);

        internal static async Task<bool> ProbeCancelledSystemMediaManagerForTestsAsync()
        {
            using var cancellationSource = new CancellationTokenSource();
            cancellationSource.Cancel();
            return await ProbeSystemMediaManagerCoreForTestsAsync(cancellationSource.Token).ConfigureAwait(false);
        }

        private static async Task<bool> ProbeSystemMediaManagerCoreForTestsAsync(CancellationToken cancellationToken)
        {
            try
            {
                SystemMediaManagerLease managerLease =
                    await GetSystemMediaManagerAsync(cancellationToken).ConfigureAwait(false);
                _ = ReadSystemMediaSessionState(managerLease);
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal static async Task<GlobalSystemMediaTransportControlsSessionManager> GetSharedSessionManagerAsync(CancellationToken cancellationToken)
        {
            SystemMediaManagerLease lease = await GetSystemMediaManagerAsync(cancellationToken).ConfigureAwait(false);
            return lease.Manager;
        }

        internal static void InvalidateSharedSessionManager(GlobalSystemMediaTransportControlsSessionManager manager)
        {
            lock (_systemMediaManagerLock)
            {
                if (_systemMediaManagerTask is { IsCompletedSuccessfully: true } completed && ReferenceEquals(completed.Result, manager))
                {
                    _systemMediaManagerTask = null;
                }
            }
        }

        private static async Task<SystemMediaManagerLease> GetSystemMediaManagerAsync(CancellationToken cancellationToken)
        {
            Task<GlobalSystemMediaTransportControlsSessionManager> requestTask;
            lock (_systemMediaManagerLock)
            {
                if (_systemMediaManagerTask == null || _systemMediaManagerTask.IsCanceled || _systemMediaManagerTask.IsFaulted)
                {
                    _systemMediaManagerTask = SystemMediaManagerRequestOverrideForTests?.Invoke()
                        ?? GlobalSystemMediaTransportControlsSessionManager.RequestAsync().AsTask();
                }

                requestTask = _systemMediaManagerTask;
            }

            try
            {
                GlobalSystemMediaTransportControlsSessionManager manager =
                    await requestTask.WaitAsync(cancellationToken).ConfigureAwait(false);
                return new SystemMediaManagerLease(manager, requestTask);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                if (!requestTask.IsCompleted)
                {
                    InvalidateSystemMediaManagerTask(requestTask);
                }

                throw;
            }
        }

        private static void ResetFaultedSystemMediaManagerTask()
        {
            lock (_systemMediaManagerLock)
            {
                if (_systemMediaManagerTask?.IsFaulted == true || _systemMediaManagerTask?.IsCanceled == true)
                {
                    _systemMediaManagerTask = null;
                }
            }
        }

        private static void InvalidateSystemMediaManagerTask(
            Task<GlobalSystemMediaTransportControlsSessionManager> expectedTask)
        {
            lock (_systemMediaManagerLock)
            {
                if (ReferenceEquals(_systemMediaManagerTask, expectedTask))
                {
                    _systemMediaManagerTask = null;
                }
            }
        }

        private static void ResetSystemMediaManagerTask()
        {
            lock (_systemMediaManagerLock)
            {
                _systemMediaManagerTask = null;
            }
        }

        /// <summary>
        /// Prevents Next/Previous Track from hijacking an actively playing current session (e.g. a video or stream)
        /// by falling back to an unrelated paused background music player.
        /// </summary>
        internal static bool ShouldIncludePausedControllableFallback(
            SystemMediaCommand command,
            GlobalSystemMediaTransportControlsSessionPlaybackStatus? currentPlaybackStatus) =>
            !(command is SystemMediaCommand.NextTrack or SystemMediaCommand.PreviousTrack
              && currentPlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing);

        private static (
            List<SystemMediaCommandCandidate> Candidates,
            List<ObservedSessionPlaybackInfo> ObservedSessions,
            GlobalSystemMediaTransportControlsSessionPlaybackInfo? CurrentPlaybackInfo) SelectSystemMediaCommandCandidatesWithCache(
            IReadOnlyList<GlobalSystemMediaTransportControlsSession> sessions,
            GlobalSystemMediaTransportControlsSession? current,
            SystemMediaCommand command)
        {
            List<SystemMediaCommandCandidate> candidates = [];
            List<ObservedSessionPlaybackInfo> observedSessions = [with(sessions.Count)];
            GlobalSystemMediaTransportControlsSessionPlaybackInfo? currentPlaybackInfo = null;

            if (current != null)
            {
                currentPlaybackInfo = TryReadPlaybackInfo(current);
                if (currentPlaybackInfo != null && SupportsSystemMediaCommand(currentPlaybackInfo, command))
                {
                    AddCandidateIfNew(candidates, new SystemMediaCommandCandidate(current, currentPlaybackInfo, SystemMediaCommandCandidateKind.Current));
                }
            }

            List<SystemMediaCommandCandidate> commandableSessions = [];
            foreach (GlobalSystemMediaTransportControlsSession session in sessions)
            {
                GlobalSystemMediaTransportControlsSessionPlaybackInfo? playbackInfo =
                    current != null && Equals(session, current)
                        ? currentPlaybackInfo
                        : TryReadPlaybackInfo(session);
                observedSessions.Add(new ObservedSessionPlaybackInfo(session, playbackInfo));

                if (playbackInfo != null && SupportsSystemMediaCommand(playbackInfo, command))
                {
                    commandableSessions.Add(new SystemMediaCommandCandidate(session, playbackInfo, SystemMediaCommandCandidateKind.Controllable));
                }
            }

            foreach (SystemMediaCommandCandidate candidate in commandableSessions)
            {
                if (candidate.PlaybackInfo.PlaybackStatus == GlobalSystemMediaTransportControlsSessionPlaybackStatus.Playing)
                {
                    AddCandidateIfNew(candidates, candidate with { Kind = SystemMediaCommandCandidateKind.Playing });
                }
            }

            if (ShouldIncludePausedControllableFallback(command, currentPlaybackInfo?.PlaybackStatus))
            {
                foreach (SystemMediaCommandCandidate candidate in commandableSessions)
                {
                    AddCandidateIfNew(candidates, candidate);
                }
            }

            return (candidates, observedSessions, currentPlaybackInfo);
        }

        private static GlobalSystemMediaTransportControlsSessionPlaybackInfo? TryReadPlaybackInfo(
            GlobalSystemMediaTransportControlsSession session)
        {
            try
            {
                return session.GetPlaybackInfo();
            }
            catch (Exception ex)
            {
                GetLogger()?.Trace(
                    "MediaKeyHelper",
                    () => $"media-command-session-skipped | source={GetSafeSessionSourceForLog(session)} reason={ex.GetType().Name}",
                    nameof(SelectSystemMediaCommandCandidatesWithCache));
                return null;
            }
        }

        private static void AddCandidateIfNew(
            List<SystemMediaCommandCandidate> candidates,
            SystemMediaCommandCandidate candidate)
        {
            if (!candidates.Any(existing => Equals(existing.Session, candidate.Session)))
            {
                candidates.Add(candidate);
            }
        }

        private static bool SupportsSystemMediaCommand(
            GlobalSystemMediaTransportControlsSessionPlaybackInfo playbackInfo,
            SystemMediaCommand command)
        {
            GlobalSystemMediaTransportControlsSessionPlaybackControls controls = playbackInfo.Controls;
            return command switch
            {
                SystemMediaCommand.PlayPause => SelectPlayPauseOperation(
                    playbackInfo.PlaybackStatus,
                    controls.IsPlayPauseToggleEnabled,
                    controls.IsPlayEnabled,
                    controls.IsPauseEnabled) != PlayPauseOperation.None,
                SystemMediaCommand.NextTrack => controls.IsNextEnabled,
                SystemMediaCommand.PreviousTrack => controls.IsPreviousEnabled,
                _ => false,
            };
        }

        private static string? GetSafeSessionSource(GlobalSystemMediaTransportControlsSession session)
        {
            try
            {
                return session.SourceAppUserModelId;
            }
            catch (Exception)
            {
                return null;
            }
        }

        private static string GetSafeSessionSourceForLog(GlobalSystemMediaTransportControlsSession session)
            => LogPrivacy.Id(GetSafeSessionSource(session));

        private static void TryReleaseMediaKey(ushort vk, string keyName)
        {
            try
            {
                var (result, errorCode) = SendInputMediaKey(vk, keyUpOnly: true);
                if (result != 1)
                {
                    GetLogger()?.Warning("MediaKeyHelper", $"media-key-release-failed:{keyName} win32={errorCode}");
                }
            }
            catch (Exception ex)
            {
                GetLogger()?.Warning("MediaKeyHelper", $"media-key-release-exception:{keyName} reason={ex.GetType().Name}");
            }
        }

        private static (uint Result, int ErrorCode) SendInputMediaKey(ushort vk, bool keyUpOnly = false)
        {
            if (DetailedSendInputOverrideForTests != null)
            {
                return DetailedSendInputOverrideForTests(vk, AppConstants.Hotkeys.SyntheticMediaInputMarker, keyUpOnly);
            }

            if (SendInputOverrideForTests != null)
            {
                return SendInputOverrideForTests(vk);
            }

            INPUT[] inputs =
            [
                new INPUT
                {
                    type = INPUT_KEYBOARD,
                    U = new InputUnion
                    {
                        ki = new KEYBDINPUT
                        {
                            wVk = vk,
                            dwFlags = KEYEVENTF_EXTENDEDKEY,
                            dwExtraInfo = (IntPtr)AppConstants.Hotkeys.SyntheticMediaInputMarker,
                        }
                    }
                },
                new INPUT
                {
                    type = INPUT_KEYBOARD,
                    U = new InputUnion
                    {
                        ki = new KEYBDINPUT
                        {
                            wVk = vk,
                            dwFlags = KEYEVENTF_EXTENDEDKEY | KEYEVENTF_KEYUP,
                            dwExtraInfo = (IntPtr)AppConstants.Hotkeys.SyntheticMediaInputMarker,
                        }
                    }
                }
            ];

            if (keyUpOnly) inputs = [inputs[1]];
            uint expectedCount = (uint)inputs.Length;
            uint result = SendInput(expectedCount, inputs, INPUT.Size);
            int errorCode = result == expectedCount ? 0 : Marshal.GetLastWin32Error();
            return (result, errorCode);
        }

        private static ILogger? GetLogger()
        {
            return LoggerOverrideForTests ?? Logger.Instance;
        }
    }
}
