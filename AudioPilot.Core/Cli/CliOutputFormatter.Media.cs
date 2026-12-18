using AudioPilot.Services.Browser;

namespace AudioPilot.Cli
{
    public static partial class CliOutputFormatter
    {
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

            return $"listen to input: {FormatListenState(status.CurrentInputListenEnabled)}{Environment.NewLine}" +
                   $"listen monitor target output: {FormatMonitorTarget(status.ListenMonitorTargetOutputDeviceName, status.ListenMonitorTargetUnavailable)}";
        }

        public static string FormatMediaSeek(MediaSeekResult result, bool jsonOutput) =>
            jsonOutput
                ? (result.Success ? SerializeCliJson(result) : SerializeCliErrorJson(result, 1, result.Code, result.Message))
                : result.Message;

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
            };
            if (jsonOutput) return SerializeCliJson(status);

            return $"registration: {state}{Environment.NewLine}" +
                   $"listening: {(snapshot.Listening ? "yes" : "no")}{Environment.NewLine}" +
                   $"elevated: {(elevated ? "yes" : "no")}{Environment.NewLine}" +
                   $"pin state: {status.PinState}{Environment.NewLine}" +
                   $"connections: {snapshot.Connections}{Environment.NewLine}" +
                   $"shared documents: {snapshot.SharedDocuments}{Environment.NewLine}" +
                   $"document limit per connection: {BrowserProtocol.DocumentLimit}{Environment.NewLine}" +
                   $"full connections: {snapshot.FullConnections}";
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
                return MediaOverlayMessageFormatter.NoSessionMessage;
            }

            var lines = new List<string>
            {
                $"playback status: {status.PlaybackStatus ?? "Unknown"}",
                $"title: {FormatOptionalOutput(status.Title)}",
                $"artist: {FormatOptionalOutput(status.Artist)}",
                $"album: {FormatOptionalOutput(status.AlbumTitle)}",
                $"source: {FormatOptionalOutput(status.SourceAppUserModelId)}",
                $"position seconds: {(status.PositionSeconds.HasValue ? status.PositionSeconds.Value.ToString() : "<unknown>")}",
            };

            return string.Join(Environment.NewLine, lines);
        }
    }
}
