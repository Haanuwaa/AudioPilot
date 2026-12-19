namespace AudioPilot.Services.UI
{
    public sealed class MediaOverlayCommandService
    {
        private readonly MediaOverlayEngine _engine;

        public MediaOverlayCommandService()
            : this(new MediaOverlayEngine())
        {
        }

        internal MediaOverlayCommandService(MediaOverlayEngine engine)
        {
            _engine = engine;
        }

        internal Task<MediaOverlayCommandResult> SendWithDetailedResultAsync(
            MediaOverlayCommand command,
            Func<Task<bool>> sendCommandAsync,
            Func<string?>? commandTargetSourceProvider,
            CancellationToken cancellationToken,
            Func<MediaKeyHelper.MediaCommandSendOutcome?>? commandOutcomeProvider = null,
            MediaPlayerPreference preference = default)
        {
            if (preference.IsTab()) return BrowserMedia.OverlayAsync(preference, command, sendCommandAsync);
            return _engine.SendWithDetailedResultAsync(command, sendCommandAsync, commandTargetSourceProvider, cancellationToken, commandOutcomeProvider, preference);
        }

        public Task<MediaOverlaySessionSnapshot> GetCurrentMediaSnapshotAsync(bool throwOnCaptureFailure = false, CancellationToken cancellationToken = default)
        {
            return _engine.GetCurrentMediaSnapshotAsync(throwOnCaptureFailure, cancellationToken);
        }

        internal Task<MediaOverlaySessionSnapshot> GetPlayerSnapshotAsync(MediaPlayerPreference preference, bool throwOnCaptureFailure, CancellationToken cancellationToken)
        {
            if (preference.IsTab()) return BrowserMedia.SnapshotAsync(preference, throwOnCaptureFailure, cancellationToken);
            return _engine.GetCurrentMediaSnapshotAsync(null, throwOnCaptureFailure, cancellationToken, preference);
        }

        internal Task<MediaOverlaySessionSnapshot> GetCurrentMediaSnapshotAsync(string? commandTargetSource, CancellationToken cancellationToken)
        {
            return _engine.GetCurrentMediaSnapshotAsync(commandTargetSource, false, cancellationToken);
        }
    }
}
