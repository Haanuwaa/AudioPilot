using AudioPilot.Logging;
using AudioPilot.Services.Browser;

namespace AudioPilot.Cli
{
    public static partial class CliOutputFormatter
    {
        internal static WatchState RedactWatchState(WatchState state, byte[] key)
        {
            WatchEndpoint? Endpoint(WatchEndpoint? endpoint) => endpoint == null ? null :
                endpoint with { Device = $"device[{LogPrivacy.RedactedLabel(endpoint.Device, key)}]" };

            // Ducking IDs are a case-insensitive subset. Reuse their active labels within this record only.
            var active = new string[state.Routines.Length];
            for (int i = 0; i < active.Length; i++)
                active[i] = $"routine-id[{LogPrivacy.RedactedLabel(state.Routines[i], key)}]";
            string[]? ducking = state.DuckingRoutines;
            if (ducking is { Length: > 0 })
            {
                var labels = new Dictionary<string, string>(active.Length, StringComparer.OrdinalIgnoreCase);
                for (int i = 0; i < active.Length; i++) labels[state.Routines[i]] = active[i];
                ducking = Array.ConvertAll(ducking, id => labels[id]);
            }
            return state with { Output = Endpoint(state.Output), Input = Endpoint(state.Input), Routines = active, DuckingRoutines = ducking };
        }

        public static string FormatListenStatus(
            bool? currentInputListenEnabled,
            string? listenMonitorTargetOutputDeviceName,
            bool jsonOutput,
            bool redactOutput = false,
            bool listenMonitorTargetUnavailable = false)
        {
            var status = new CliListenStatusSnapshot(
                currentInputListenEnabled,
                FormatOptionalDeviceName(listenMonitorTargetOutputDeviceName, redactOutput),
                listenMonitorTargetUnavailable);

            if (jsonOutput)
            {
                return SerializeCliJson(status);
            }

            return $"{Ui("listen to input", "Routine_InputMonitoring")}: {FormatListenState(status.CurrentInputListenEnabled)}{Environment.NewLine}" +
                   $"{Ui("listen monitor target output", "Ui_ListenMonitorOutputText")}: {FormatMonitorTarget(status.ListenMonitorTargetOutputDeviceName, status.ListenMonitorTargetUnavailable)}";
        }

        public static string FormatMediaSeek(MediaSeekResult result, bool jsonOutput) =>
            jsonOutput
                ? (result.Success ? SerializeCliJson(result) : SerializeCliErrorJson(result, 1, result.Code, result.Message))
                : Localized ? FormatSeekText(result) : result.Message;

        private static string PlaybackState(string? value) => value switch
        {
            "Playing" => Ui(value, "Overlay_CurrentlyPlaying"),
            "Paused" => Ui(value, "Enum_UpdateJobPhase_Paused"),
            "Stopped" => Ui(value, "Diag_Stopped"),
            null => Ui("Unknown", "Diag_Unknown"),
            _ => value,
        };

        private static string FormatSeekText(MediaSeekResult result)
        {
            var language = CliLanguage.Localization;
            if (result.Code == "media-seek-accepted" && result.PositionChangeText is { } change)
            {
                string direction = result.TargetPositionSeconds > result.PreviousPositionSeconds ? "Overlay_SeekForward" : "Overlay_SeekBackward";
                return $"{language[direction]}: {change}";
            }

            if (Localization.OverlayLabels.FindKey(result.Message) is { } key) return language[key];
            string? state = result.Code switch
            {
                "media-seek-busy" => Result("SeekBusy"),
                "media-seek-position-pending" => Result("SeekWaiting"),
                "media-seek-limit" when result.Message == "End of seekable media" => Result("End"),
                "media-seek-limit" when result.Message == "Start of seekable media" => Result("Start"),
                "media-seek-rejected" or "media-seek-failed" => language["Diag_Failed"],
                "media-seek-unavailable" => language["Tray_Unavailable"],
                "media-seek-unconfirmed" => language["Diag_Unknown"],
                "media-seek-timeout" => Result("TimedOut"),
                "media-seek-canceled" => Result("Cancelled"),
                _ => null,
            };
            return state == null ? CliMessages.Localize(result.Message) : $"{Result("Seek")}: {state}";
        }

        internal static string FormatBrowserStatus(
            BrowserConnection registration,
            BrowserStatus snapshot,
            bool elevated,
            bool jsonOutput)
        {
            string state = registration == BrowserConnection.Hidden ? "not-managed" : registration.ToString().ToLowerInvariant();
            var status = new
            {
                Registration = state,
                snapshot.Listening,
                Elevated = elevated,
                PinState = snapshot.Pin switch
                {
                    BrowserPinState.Tab => "tab",
                    BrowserPinState.MissingTab => "missing-tab",
                    BrowserPinState.Desktop => "desktop",
                    _ => "none",
                },
                snapshot.Connections,
                snapshot.SharedDocuments,
                DocumentLimitPerConnection = BrowserProtocol.DocumentLimit,
                snapshot.FullConnections,
                PinnedControls = snapshot.Pin == BrowserPinState.Tab && snapshot.PinnedControls is { } controls
                    ? new
                    {
                        PlayPause = controls.HasFlag(BrowserControls.Playback),
                        Seek = controls.HasFlag(BrowserControls.Seek),
                        Previous = controls.HasFlag(BrowserControls.Previous),
                        Next = controls.HasFlag(BrowserControls.Next),
                    }
                    : null,
            };
            if (jsonOutput) return SerializeCliJson(status);

            return $"{Result("Registration")}: {state}{Environment.NewLine}" +
                   $"{Result("Listening")}: {(snapshot.Listening ? Ui("yes", "Diag_Yes") : Ui("no", "Diag_No"))}{Environment.NewLine}" +
                   $"{Result("Elevated")}: {(elevated ? Ui("yes", "Diag_Yes") : Ui("no", "Diag_No"))}{Environment.NewLine}" +
                   $"{Result("Pin")}: {status.PinState}{Environment.NewLine}" +
                   $"{Result("Connections")}: {snapshot.Connections}{Environment.NewLine}" +
                   $"{Result("Shared")}: {snapshot.SharedDocuments}{Environment.NewLine}" +
                   $"{Result("Limit")}: {BrowserProtocol.DocumentLimit}{Environment.NewLine}" +
                   $"{Result("Full")}: {snapshot.FullConnections}" +
                   (status.PinnedControls == null ? "" : Environment.NewLine +
                       $"{Result("Controls")}: {(snapshot.PinnedControls == BrowserControls.None ? Ui("tab mute only", "Browser_MuteOnly") : snapshot.PinnedControls.ToString())}");
        }

        public static string FormatMediaStatus(MediaOverlaySessionSnapshot snapshot, bool jsonOutput, bool redactOutput = false)
        {
            bool hasSession = !MediaOverlayEngine.IsSessionMissing(snapshot);
            var status = new CliMediaStatusSnapshot(
                hasSession,
                hasSession ? snapshot.PlaybackStatus?.ToString() : null,
                hasSession ? FormatOptionalMediaField(snapshot.Title, redactOutput) : null,
                hasSession ? FormatOptionalMediaField(snapshot.Artist, redactOutput) : null,
                hasSession ? FormatOptionalMediaField(snapshot.AlbumTitle, redactOutput) : null,
                hasSession ? FormatOptionalMediaSource(snapshot.SourceAppUserModelId, redactOutput) : null,
                hasSession ? snapshot.PositionSeconds : null);

            if (jsonOutput)
            {
                return SerializeCliJson(status);
            }

            if (!status.HasSession)
            {
                return Ui(MediaOverlayMessageFormatter.NoSessionMessage, "Overlay_NoMediaSessionDetected");
            }

            var lines = new List<string>
            {
                $"{Ui("playback status", "Ui_Status")}: {PlaybackState(status.PlaybackStatus)}",
                $"{Result("Title")}: {FormatOptionalOutput(status.Title)}",
                $"{Result("Artist")}: {FormatOptionalOutput(status.Artist)}",
                $"{Result("Album")}: {FormatOptionalOutput(status.AlbumTitle)}",
                $"{Result("Source")}: {FormatOptionalOutput(status.SourceAppUserModelId)}",
                $"{Result("Position")}: {(status.PositionSeconds.HasValue ? status.PositionSeconds.Value.ToString() : UnknownValue)}",
            };

            return string.Join(Environment.NewLine, lines);
        }
    }
}
