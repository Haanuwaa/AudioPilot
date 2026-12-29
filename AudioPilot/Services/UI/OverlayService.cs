using System.Windows;
using System.Windows.Media.Imaging;
using AudioPilot.Logging;
using AudioPilot.Models;
using Windows.Storage.Streams;

namespace AudioPilot.Services.UI
{
    public enum OverlayActionStateKind
    {
        Enabled = 0,
        Disabled = 1,
        Neutral = 2,
    }

    public class OverlayService : IDisposable
    {
        public readonly record struct OverlayStackItem(OverlayDeviceKind Kind, string Header, string DeviceName);

        internal interface IOverlayPresenter : IDisposable
        {
            int StackAdvancePixels { get; }
            void SetIcon(OverlayIcon icon);
            void SetSwitchHint(SwitchHint hint);
            void UpdateContent(string message);
            void UpdateContent(OverlayActionStateKind stateKind, string message, string? detail = null);
            void UpdateContent(OverlayDeviceKind kind, string header, string deviceName, OverlayActionStateKind? headerState = null, bool verbatim = false);
            void UpdateForegroundAppContent(string header, string appName, OverlayActionStateKind? headerState, ForegroundProcessTarget target);
            void UpdateRoutineContent(string header, string? outputDeviceName, string? inputDeviceName);
            void UpdateAudioStatusContent(AudioStatusSnapshot snapshot);
            void UpdateRoutinePartialContent(string header, string? outputDeviceName, string? inputDeviceName, string? failedOutputDeviceName, string? failedInputDeviceName);
            void UpdateContent(string header, string title, string? artist, string? detail, bool reserveArtworkSpace, string? sourceAppUserModelId, string? albumTitle);
            void LoadMediaArtwork(IRandomAccessStreamReference artwork, Func<bool>? isCurrent, string? title = null, string? artist = null, string? sourceAppUserModelId = null, string? albumTitle = null);
            void ApplyDisplayOptions(OverlayPosition position, double durationSeconds, int stackIndex, int? stackOffsetPixels = null, OverlayMonitorMode monitorMode = OverlayMonitorMode.Cursor);
            void ShowOverlay();
        }

        /// <summary>Owns a reusable overlay without assigning it as the application's main window; disposal also closes unshown preparations.</summary>
        private sealed class OverlayWindowPresenter : IOverlayPresenter
        {
            private readonly OverlayWindow _window;

            public OverlayWindowPresenter(string initialMessage)
            {
                Application? application = Application.Current;
                Window? mainWindow = application?.MainWindow;
                _window = new OverlayWindow(initialMessage) { DeferLayoutUntilShow = true };
                if (application != null && mainWindow == null && ReferenceEquals(application.MainWindow, _window))
                {
                    application.MainWindow = null;
                }
            }

            public int StackAdvancePixels => _window.StackAdvancePixels;
            public void SetIcon(OverlayIcon icon) => _window.SetIcon(icon);
            public void SetSwitchHint(SwitchHint hint)
            {
                if (hint == SwitchHint.CommunicationsExcluded || _window.CanUpdateSwitchHint) _window.SetSwitchHint(hint);
            }
            public void UpdateContent(string message) => _window.UpdateContent(message);
            public void UpdateContent(OverlayActionStateKind stateKind, string message, string? detail = null) => _window.UpdateContent(stateKind, message, detail);
            public void UpdateContent(OverlayDeviceKind kind, string header, string deviceName, OverlayActionStateKind? headerState = null, bool verbatim = false) =>
                _window.UpdateContent(kind, header, deviceName, headerState, verbatim);
            public void UpdateForegroundAppContent(string header, string appName, OverlayActionStateKind? headerState, ForegroundProcessTarget target) =>
                _window.UpdateForegroundAppContent(header, appName, headerState, target);
            public void UpdateRoutineContent(string header, string? outputDeviceName, string? inputDeviceName) => _window.UpdateRoutineContent(header, outputDeviceName, inputDeviceName);
            public void UpdateAudioStatusContent(AudioStatusSnapshot snapshot) => _window.UpdateAudioStatusContent(snapshot);
            public void UpdateRoutinePartialContent(string header, string? outputDeviceName, string? inputDeviceName, string? failedOutputDeviceName, string? failedInputDeviceName) => _window.UpdateRoutinePartialContent(header, outputDeviceName, inputDeviceName, failedOutputDeviceName, failedInputDeviceName);
            public void UpdateContent(string header, string title, string? artist, string? detail, bool reserveArtworkSpace, string? sourceAppUserModelId, string? albumTitle) =>
                _window.UpdateContent(header, title, artist, detail, reserveArtworkSpace, sourceAppUserModelId, albumTitle);
            public void LoadMediaArtwork(IRandomAccessStreamReference artwork, Func<bool>? isCurrent, string? title = null, string? artist = null, string? sourceAppUserModelId = null, string? albumTitle = null)
            {
                if (MediaOverlayArtwork.TryGetCached(title, artist, out BitmapSource? cached, sourceAppUserModelId, albumTitle) && cached != null)
                {
                    _ = _window.TryApplyCachedMediaArtwork(cached, isCurrent);
                    return;
                }

                _ = _window.LoadMediaArtworkAsync(token => MediaOverlayArtwork.LoadAsync(artwork, title, artist, token, sourceAppUserModelId, albumTitle), isCurrent);
            }
            public void ApplyDisplayOptions(OverlayPosition position, double durationSeconds, int stackIndex, int? stackOffsetPixels = null, OverlayMonitorMode monitorMode = OverlayMonitorMode.Cursor) => _window.ApplyDisplayOptions(position, durationSeconds, stackIndex, stackOffsetPixels, monitorMode);
            public void ShowOverlay() => _window.ShowOverlay();

            public void Dispose()
            {
                try
                {
                    if (AppDispatcherHelper.IsDispatcherUnavailable(_window.Dispatcher))
                    {
                        _window.Cleanup();
                        return;
                    }

                    if (_window.Dispatcher.CheckAccess())
                    {
                        _window.Close();
                    }
                    else
                    {
                        _window.Dispatcher.Invoke(_window.Close);
                    }
                }
                catch (InvalidOperationException) when (AppDispatcherHelper.IsDispatcherUnavailable(_window.Dispatcher))
                {
                    _window.Cleanup();
                }
            }
        }

        private readonly Logger _logger;
        private readonly TimeProvider _clock;
        private long _switchHintRevision;
        private long _displayedSwitchRevision;
        private volatile bool _hideMediaDetails;
        private bool _presentingMediaDetails;
        private volatile bool _checkRoutingAfterSwitch;

        internal bool CanCheckAfterSwitch(OverlayDeviceKind kind) =>
            _checkRoutingAfterSwitch && (kind is OverlayDeviceKind.Input or OverlayDeviceKind.Output)
            && IsOverlayEnabled() && _overlayDurationSeconds >= 1.5;

        private CancellationTokenSource? _pendingSwitchHint;
        private readonly Action<Action> _dispatch;
        private readonly Func<string, IOverlayPresenter> _presenterFactory;
        private readonly Lock _presenterLock = new();
        private readonly List<IOverlayPresenter> _overlayPresenters = [];
        private long _overlayEnabledState;
        private int _disposed;
        private OverlayPosition _overlayPosition = OverlayPosition.BottomRight;
        private OverlayMonitorMode _overlayMonitorMode = OverlayMonitorMode.Cursor;
        private double _overlayDurationSeconds = AudioPilot.Constants.AppConstants.Timing.OverlayAutoHideSeconds;

        public OverlayService(bool initiallyEnabled = true)
            : this(DispatchOnCurrentApplication, initialMessage => new OverlayWindowPresenter(initialMessage), initiallyEnabled)
        {
        }

        internal OverlayService(Action<Action> dispatch, Func<string, IOverlayPresenter> presenterFactory, bool initiallyEnabled = true, TimeProvider? clock = null)
        {
            _logger = Logger.Instance;
            _clock = clock ?? TimeProvider.System;
            _dispatch = dispatch;
            _presenterFactory = presenterFactory;
            _overlayEnabledState = initiallyEnabled ? 1L : 0L;
        }

        internal bool HasPresenterForTests { get { lock (_presenterLock) return _overlayPresenters.Count > 0; } }

        /// <summary>
        /// Prepares a reusable presenter without showing it. Disabled or superseded requests create nothing.
        /// </summary>
        internal void PrepareForFirstUse()
        {
            _ = TryDispatch(() =>
            {
                try
                {
                    _ = EnsurePresenter(0, string.Empty, preparing: true);
                }
                catch (Exception ex)
                {
                    _logger.Debug("OverlayService", () => $"overlay-prepare-failed | error={ex.GetType().Name}", nameof(PrepareForFirstUse));
                }
            }, replacesContent: false);
        }

        public void UpdateDisplayOptions(OverlayPosition position, double durationSeconds, OverlayMonitorMode monitorMode = OverlayMonitorMode.Cursor,
            bool checkRoutingAfterSwitch = false,
            bool hideMediaDetails = false)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            _overlayPosition = position;
            _overlayMonitorMode = monitorMode;
            _overlayDurationSeconds = double.IsFinite(durationSeconds)
                ? Math.Clamp(durationSeconds, 0.5, 10.0)
                : AudioPilot.Constants.AppConstants.Timing.OverlayAutoHideSeconds;
            bool enablePrivacy = hideMediaDetails && !_hideMediaDetails;
            _hideMediaDetails = hideMediaDetails;
            if (enablePrivacy)
            {
                // A visible title or pending cover must not survive a switch to private feedback.
                MediaOverlayArtwork.ClearCache();
                if (_presentingMediaDetails) ReleaseUnusedPresenters(0);
            }
            _checkRoutingAfterSwitch = checkRoutingAfterSwitch;
            if (!checkRoutingAfterSwitch || _overlayDurationSeconds < 1.5) ClearDisplayedSwitchHint();
            int stackOffsetPixels = 0;
            IOverlayPresenter[] presenters;
            lock (_presenterLock) presenters = [.. _overlayPresenters];
            for (int i = 0; i < presenters.Length; i++)
            {
                IOverlayPresenter presenter = presenters[i];
                presenter.ApplyDisplayOptions(_overlayPosition, _overlayDurationSeconds, i, stackOffsetPixels, _overlayMonitorMode);
                stackOffsetPixels = AddStackAdvance(stackOffsetPixels, presenter.StackAdvancePixels);
            }
        }

        public void UpdateEnabled(bool enabled)
        {
            if (Volatile.Read(ref _disposed) != 0)
            {
                return;
            }

            long enabledValue = enabled ? 1L : 0L;
            while (true)
            {
                long currentState = Volatile.Read(ref _overlayEnabledState);
                if ((currentState & 1L) == enabledValue)
                {
                    return;
                }

                long nextState = unchecked(((currentState & ~1L) + 2L) | enabledValue);
                if (Interlocked.CompareExchange(ref _overlayEnabledState, nextState, currentState) == currentState)
                {
                    if (!enabled)
                    {
                        CancelSwitchHint();
                        MediaOverlayArtwork.ClearCache();
                        ReleasePresentersAfterDisable(nextState);
                    }

                    return;
                }
            }
        }

        private void ReleasePresentersAfterDisable(long disabledState)
        {
            try
            {
                _dispatch(() =>
                {
                    if (Volatile.Read(ref _disposed) == 0 &&
                        Volatile.Read(ref _overlayEnabledState) == disabledState)
                    {
                        ReleaseUnusedPresenters(0);
                    }
                });
            }
            catch (Exception ex)
            {
                _logger.Debug("OverlayService", () => $"overlay-disable-release-dispatch-failed | error={ex.GetType().Name}", nameof(UpdateEnabled));
            }
        }

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0)
            {
                return;
            }

            CancelSwitchHint();
            IOverlayPresenter[] presenters;
            lock (_presenterLock)
            {
                presenters = [.. _overlayPresenters];
                _overlayPresenters.Clear();
            }
            foreach (IOverlayPresenter presenter in presenters)
            {
                try
                {
                    presenter.Dispose();
                }
                catch (Exception ex)
                {
                    _logger.Warning("OverlayService", () => $"overlay-presenter-dispose-failed | scope=all error={ex.GetType().Name}", nameof(Dispose), ex);
                }
            }

            GC.SuppressFinalize(this);
        }

        public void Show(string message, Func<bool>? isCurrent = null, OverlayIcon icon = OverlayIcon.None)
        {
            if (!IsOverlayEnabled())
            {
                return;
            }

            if (!TryDispatch(() =>
            {
                try
                {
                    if (isCurrent != null && !isCurrent()) return;
                    IOverlayPresenter? presenter = EnsurePresenter(0, message);
                    if (presenter == null) return;
                    presenter.ApplyDisplayOptions(_overlayPosition, _overlayDurationSeconds, 0, monitorMode: _overlayMonitorMode);

                    presenter.UpdateContent(message);
                    presenter.SetIcon(icon);
                    using var trace = OperationTrace.Start("overlay-presentation", _logger);
                    presenter.ShowOverlay();
                    trace.Complete();
                    ReleaseUnusedPresenters(1);
                }
                catch (Exception ex)
                {
                    _logger.Error("OverlayService", () => $"overlay-show-failed | mode=plain error={ex.GetType().Name}", nameof(Show), ex);
                }
            }, replacesContent: isCurrent == null))
            {
                return;
            }
        }

        public void Show(OverlayActionStateKind stateKind, string message, string? detail = null, OverlayIcon icon = OverlayIcon.None)
        {
            if (!IsOverlayEnabled())
            {
                return;
            }

            if (!TryDispatch(() =>
            {
                try
                {
                    IOverlayPresenter? presenter = EnsurePresenter(0, message);
                    if (presenter == null) return;
                    presenter.ApplyDisplayOptions(_overlayPosition, _overlayDurationSeconds, 0, monitorMode: _overlayMonitorMode);

                    presenter.UpdateContent(stateKind, message, detail);
                    presenter.SetIcon(icon);
                    using var trace = OperationTrace.Start("overlay-presentation", _logger);
                    presenter.ShowOverlay();
                    trace.Complete();
                    ReleaseUnusedPresenters(1);
                }
                catch (Exception ex)
                {
                    _logger.Error("OverlayService", () => $"overlay-show-failed | mode=action stateKind={stateKind} error={ex.GetType().Name}", nameof(Show), ex);
                }
            }))
            {
                return;
            }
        }

        public void Show(string header, string deviceName)
        {
            Show(OverlayDeviceKind.Output, header, deviceName);
        }

        public void Show(OverlayDeviceKind kind, string header, string deviceName, OverlayIcon? icon = null, OverlayActionStateKind? headerState = null) =>
            ShowNamedResult(kind, header, deviceName, icon, headerState, foregroundTarget: null);

        private readonly record struct SwitchRequest(bool CommunicationsExcluded, Func<CancellationToken, Task<bool>>? Check, CancellationToken Token);

        internal void ShowSwitch(OverlayDeviceKind kind, string header, string deviceName, bool communicationsExcluded,
            Func<CancellationToken, Task<bool>>? checkPreviousDevice = null, CancellationToken cancellationToken = default) =>
            ShowNamedResult(kind, header, deviceName, null, null, foregroundTarget: null,
                switchRequest: new SwitchRequest(communicationsExcluded, checkPreviousDevice, cancellationToken));

        internal void ShowRoutineSummary(string name, string summary) =>
            ShowNamedResult(OverlayDeviceKind.Output, name, summary, OverlayIcon.None, null, foregroundTarget: null, verbatim: true);

        internal void ShowForegroundApp(string header, string appName, OverlayIcon icon, OverlayActionStateKind? headerState, ForegroundProcessTarget target) =>
            ShowNamedResult(OverlayDeviceKind.Output, header, appName, icon, headerState, target);

        private void ShowNamedResult(OverlayDeviceKind kind, string header, string name, OverlayIcon? icon, OverlayActionStateKind? headerState,
            ForegroundProcessTarget? foregroundTarget, bool verbatim = false, SwitchRequest? switchRequest = null)
        {
            if (!IsOverlayEnabled())
            {
                return;
            }

            long revision = InvalidateSwitchHint();
            if (!TryDispatch(() =>
            {
                try
                {
                    if (switchRequest is { } request && (request.Token.IsCancellationRequested || revision != Volatile.Read(ref _switchHintRevision))) return;
                    IOverlayPresenter? presenter = EnsurePresenter(0, foregroundTarget.HasValue ? header : $"{header}\n{name}");
                    if (presenter == null) return;
                    presenter.ApplyDisplayOptions(_overlayPosition, _overlayDurationSeconds, 0, monitorMode: _overlayMonitorMode);

                    if (foregroundTarget is { } target) presenter.UpdateForegroundAppContent(header, name, headerState, target);
                    else presenter.UpdateContent(kind, header, name, headerState, verbatim);
                    if (icon.HasValue) presenter.SetIcon(icon.Value);
                    if (switchRequest is { CommunicationsExcluded: true }) presenter.SetSwitchHint(SwitchHint.CommunicationsExcluded);
                    using var trace = OperationTrace.Start("overlay-presentation", _logger);
                    presenter.ShowOverlay();
                    trace.Complete();
                    ReleaseUnusedPresenters(1);
                    if (switchRequest is { CommunicationsExcluded: false, Check: { } check, Token: var token }
                        && CanCheckAfterSwitch(kind) && !token.IsCancellationRequested)
                    {
                        Volatile.Write(ref _displayedSwitchRevision, revision);
                        _ = CheckSwitchHintAsync(presenter, kind, revision, check, token);
                    }
                }
                catch (Exception ex)
                {
                    _logger.Error("OverlayService", () => $"overlay-show-failed | mode=device kind={kind} error={ex.GetType().Name}", nameof(Show), ex);
                }
            }, replacesContent: false))
            {
                return;
            }
        }

        internal void CancelSwitchHint() => InvalidateSwitchHint();

        private long InvalidateSwitchHint()
        {
            long revision = Interlocked.Increment(ref _switchHintRevision);
            CancelProbe(Volatile.Read(ref _pendingSwitchHint));
            return revision;
        }

        // A display option change or a guarded notification can retire the visible
        // check without discarding a newer switch confirmation still in the UI queue.
        private void ClearDisplayedSwitchHint()
        {
            Volatile.Write(ref _displayedSwitchRevision, 0);
            CancelProbe(Volatile.Read(ref _pendingSwitchHint));
        }

        private void CancelProbe(CancellationTokenSource? pending)
        {
            try { pending?.Cancel(); }
            catch (ObjectDisposedException) { } // The observer finished on another thread.
            catch (AggregateException ex) { LogHintFailure(ex); }
        }

        private async Task CheckSwitchHintAsync(IOverlayPresenter presenter, OverlayDeviceKind kind, long revision,
            Func<CancellationToken, Task<bool>> check, CancellationToken cancellationToken)
        {
            // A switch can already be superseded when its UI dispatch runs. Never inspect audio for that stale result.
            if (revision != Volatile.Read(ref _switchHintRevision)) return;
            using var pending = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            Volatile.Write(ref _pendingSwitchHint, pending);
            try
            {
                long started = _clock.GetTimestamp();
                var deadline = TimeSpan.FromSeconds(_overlayDurationSeconds - 0.5);
                bool Current() => revision == Volatile.Read(ref _switchHintRevision) && revision == Volatile.Read(ref _displayedSwitchRevision)
                    && !cancellationToken.IsCancellationRequested && CanCheckAfterSwitch(kind) && _clock.GetElapsedTime(started) < deadline;

                await Task.Delay(TimeSpan.FromMilliseconds(900), _clock, pending.Token).ConfigureAwait(false);
                if (!Current()) return;
                // Do not leave a scan waiting on the audio worker past the useful display window.
                var remaining = deadline - _clock.GetElapsedTime(started);
                if (remaining <= TimeSpan.Zero) return;
                using var expiry = _clock.CreateTimer(_ => CancelProbe(pending), null, remaining, Timeout.InfiniteTimeSpan);
                if (!await check(pending.Token).ConfigureAwait(false) || !Current()) return;

                _ = TryDispatch(() =>
                {
                    if (!Current()) return;
                    try { presenter.SetSwitchHint(kind == OverlayDeviceKind.Output ? SwitchHint.Playback : SwitchHint.Recording); }
                    catch (Exception ex) { LogHintFailure(ex); }
                }, replacesContent: false);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex) { LogHintFailure(ex); }
            finally { Interlocked.CompareExchange(ref _pendingSwitchHint, null, pending); }
        }

        private void LogHintFailure(Exception error) =>
            _logger.Debug("OverlayService", () => $"overlay-switch-hint-unavailable | error={error.GetType().Name}", nameof(CheckSwitchHintAsync));

        public void ShowAudioStatus(AudioStatusSnapshot snapshot, Func<bool>? isCurrent = null)
        {
            if (!IsOverlayEnabled())
            {
                return;
            }

            _ = TryDispatch(() =>
            {
                try
                {
                    if (isCurrent != null && !isCurrent()) return;
                    IOverlayPresenter? presenter = EnsurePresenter(0, "Audio status");
                    if (presenter == null) return;
                    presenter.ApplyDisplayOptions(_overlayPosition, _overlayDurationSeconds, 0, monitorMode: _overlayMonitorMode);
                    presenter.UpdateAudioStatusContent(snapshot);
                    using var trace = OperationTrace.Start("overlay-presentation", _logger);
                    presenter.ShowOverlay();
                    trace.Complete();
                    ReleaseUnusedPresenters(1);
                }
                catch (Exception ex)
                {
                    _logger.Error("OverlayService", () => $"overlay-show-failed | mode=audio-status error={ex.GetType().Name}", nameof(ShowAudioStatus), ex);
                }
            }, replacesContent: isCurrent == null);
        }

        public void ShowRoutine(string header, string? outputDeviceName, string? inputDeviceName)
        {
            if (!IsOverlayEnabled())
            {
                return;
            }

            if (!TryDispatch(() =>
            {
                try
                {
                    string initialMessage = string.Join(
                        "\n",
                        new[] { header, outputDeviceName, inputDeviceName }.Where(static value => !string.IsNullOrWhiteSpace(value)));

                    IOverlayPresenter? presenter = EnsurePresenter(0, initialMessage);
                    if (presenter == null) return;
                    presenter.ApplyDisplayOptions(_overlayPosition, _overlayDurationSeconds, 0, monitorMode: _overlayMonitorMode);
                    presenter.UpdateRoutineContent(header, outputDeviceName, inputDeviceName);
                    using var trace = OperationTrace.Start("overlay-presentation", _logger);
                    presenter.ShowOverlay();
                    trace.Complete();
                    ReleaseUnusedPresenters(1);
                }
                catch (Exception ex)
                {
                    _logger.Error("OverlayService", () => $"overlay-show-failed | mode=routine error={ex.GetType().Name}", nameof(ShowRoutine), ex);
                }
            }))
            {
                return;
            }
        }

        public void ShowRoutinePartial(string header, string? outputDeviceName, string? inputDeviceName, string? failedOutputDeviceName, string? failedInputDeviceName)
        {
            if (!IsOverlayEnabled())
            {
                return;
            }

            if (!TryDispatch(() =>
            {
                try
                {
                    string initialMessage = string.Join(
                        "\n",
                        new[] { header, outputDeviceName, inputDeviceName, failedOutputDeviceName, failedInputDeviceName }.Where(static value => !string.IsNullOrWhiteSpace(value)));

                    IOverlayPresenter? presenter = EnsurePresenter(0, initialMessage);
                    if (presenter == null) return;
                    presenter.ApplyDisplayOptions(_overlayPosition, _overlayDurationSeconds, 0, monitorMode: _overlayMonitorMode);
                    presenter.UpdateRoutinePartialContent(header, outputDeviceName, inputDeviceName, failedOutputDeviceName, failedInputDeviceName);
                    using var trace = OperationTrace.Start("overlay-presentation", _logger);
                    presenter.ShowOverlay();
                    trace.Complete();
                    ReleaseUnusedPresenters(1);
                }
                catch (Exception ex)
                {
                    _logger.Error("OverlayService", () => $"overlay-show-failed | mode=routine-partial error={ex.GetType().Name}", nameof(ShowRoutinePartial), ex);
                }
            }))
            {
                return;
            }
        }

        public void ShowMediaTrack(string header, string title, string? artist, string? detail = null, Func<bool>? isCurrent = null, OverlayIcon icon = OverlayIcon.Media) =>
            ShowMediaTrack(header, title, artist, detail, isCurrent, icon, artwork: null);

        internal void ShowMediaTrack(
            string header,
            string title,
            string? artist,
            string? detail,
            Func<bool>? isCurrent,
            OverlayIcon icon,
            IRandomAccessStreamReference? artwork,
            string? sourceAppUserModelId = null,
            string? albumTitle = null)
        {
            if (!IsOverlayEnabled())
            {
                return;
            }

            // A queued notification must respect privacy both when requested and when shown.
            bool privateRequest = _hideMediaDetails;
            if (!TryDispatch(() =>
            {
                try
                {
                    if (isCurrent != null && !isCurrent()) return;
                    bool track = header != "Seek step";
                    bool hide = privateRequest || _hideMediaDetails;
                    if (hide && track)
                    {
                        title = detail ?? "";
                        artist = detail = sourceAppUserModelId = albumTitle = null;
                        artwork = null;
                    }
                    IOverlayPresenter? presenter = EnsurePresenter(0, $"{header}\n{title}", mediaDetails: track && !hide);
                    if (presenter == null) return;
                    presenter.ApplyDisplayOptions(_overlayPosition, _overlayDurationSeconds, 0, monitorMode: _overlayMonitorMode);

                    presenter.UpdateContent(header, title, artist, detail, artwork != null, sourceAppUserModelId, albumTitle);
                    presenter.SetIcon(icon);
                    using var trace = OperationTrace.Start("overlay-presentation", _logger);
                    presenter.ShowOverlay();
                    trace.Complete();
                    if (artwork != null) presenter.LoadMediaArtwork(artwork, isCurrent, title, artist, sourceAppUserModelId, albumTitle);
                    ReleaseUnusedPresenters(1);
                }
                catch (Exception ex)
                {
                    _logger.Error("OverlayService", () => $"overlay-show-failed | mode=media-track error={ex.GetType().Name}", nameof(ShowMediaTrack), ex);
                }
            }, replacesContent: isCurrent == null))
            {
                return;
            }
        }

        public void ShowStacked(IReadOnlyList<OverlayStackItem> items)
        {
            if (!IsOverlayEnabled())
            {
                return;
            }

            OverlayStackItem[] itemSnapshot = [.. items];
            if (itemSnapshot.Length == 0)
            {
                return;
            }

            if (!TryDispatch(() =>
            {
                try
                {
                    int stackOffsetPixels = 0;
                    for (int index = 0; index < itemSnapshot.Length; index++)
                    {
                        OverlayStackItem item = itemSnapshot[index];
                        IOverlayPresenter? presenter = EnsurePresenter(index, $"{item.Header}\n{item.DeviceName}");
                        if (presenter == null) return;
                        presenter.ApplyDisplayOptions(_overlayPosition, _overlayDurationSeconds, index, stackOffsetPixels, _overlayMonitorMode);
                        presenter.UpdateContent(item.Kind, item.Header, item.DeviceName);
                        using var trace = OperationTrace.Start("overlay-presentation", _logger);
                        presenter.ShowOverlay();
                        trace.Complete();
                        stackOffsetPixels = AddStackAdvance(stackOffsetPixels, presenter.StackAdvancePixels);
                    }

                    ReleaseUnusedPresenters(itemSnapshot.Length);
                }
                catch (Exception ex)
                {
                    _logger.Error("OverlayService", () => $"overlay-show-failed | mode=stacked count={itemSnapshot.Length} error={ex.GetType().Name}", nameof(ShowStacked), ex);
                }
            }))
            {
                return;
            }
        }

        private IOverlayPresenter? EnsurePresenter(int index, string initialMessage, bool preparing = false, bool mediaDetails = false)
        {
            // Concurrent requests can reach the dispatcher in a different order. Track actual content as well as intent.
            if (!preparing && index == 0)
            {
                ClearDisplayedSwitchHint();
                _presentingMediaDetails = mediaDetails;
            }
            IOverlayPresenter? rejected = null;
            lock (_presenterLock)
            {
                if (Volatile.Read(ref _disposed) != 0) return null;
                while (_overlayPresenters.Count <= index)
                {
                    IOverlayPresenter created = _presenterFactory(initialMessage);
                    if (Volatile.Read(ref _disposed) != 0)
                    {
                        rejected = created;
                        break;
                    }
                    _overlayPresenters.Add(created);
                }
                if (rejected == null) return _overlayPresenters[index];
            }
            // Never hold the cache lock while a presenter marshals disposal to its UI thread.
            rejected.Dispose();
            return null;
        }

        private static int AddStackAdvance(int currentOffsetPixels, int stackAdvancePixels)
        {
            long nextOffset = (long)Math.Max(0, currentOffsetPixels) + Math.Max(1, stackAdvancePixels);
            return (int)Math.Min(int.MaxValue, nextOffset);
        }

        private void ReleaseUnusedPresenters(int keepCount)
        {
            if (keepCount == 0) _presentingMediaDetails = false;
            while (true)
            {
                IOverlayPresenter presenter;
                lock (_presenterLock)
                {
                    if (_overlayPresenters.Count <= keepCount) return;
                    int lastIndex = _overlayPresenters.Count - 1;
                    presenter = _overlayPresenters[lastIndex];
                    _overlayPresenters.RemoveAt(lastIndex);
                }

                try
                {
                    presenter.Dispose();
                }
                catch (Exception ex)
                {
                    _logger.Warning("OverlayService", () => $"overlay-presenter-dispose-failed | scope=unused error={ex.GetType().Name}", nameof(ReleaseUnusedPresenters), ex);
                }
            }
        }

        private bool TryDispatch(Action action, bool replacesContent = true)
        {
            long enabledState = Volatile.Read(ref _overlayEnabledState);
            if (Volatile.Read(ref _disposed) != 0 || !IsOverlayEnabled(enabledState))
            {
                return false;
            }

            if (replacesContent) CancelSwitchHint();
            string? traceId = OperationTrace.CurrentId;
            try
            {
                _dispatch(() =>
                {
                    using var context = OperationTrace.Attach(traceId);
                    if (Volatile.Read(ref _disposed) == 0 &&
                        Volatile.Read(ref _overlayEnabledState) == enabledState)
                    {
                        action();
                    }
                });
                return true;
            }
            catch (Exception ex)
            {
                _logger.Debug("OverlayService", () => $"overlay-dispatch-failed | error={ex.GetType().Name}", nameof(TryDispatch));
                return false;
            }
        }

        internal bool IsOverlayEnabled() => Volatile.Read(ref _disposed) == 0 && IsOverlayEnabled(Volatile.Read(ref _overlayEnabledState));

        private static bool IsOverlayEnabled(long state) => (state & 1L) != 0;

        private static void DispatchOnCurrentApplication(Action action)
        {
            if (Application.Current?.Dispatcher == null)
            {
                throw new InvalidOperationException("Application dispatcher is not available.");
            }

            var dispatcher = Application.Current.Dispatcher;
            if (AppDispatcherHelper.IsDispatcherUnavailable(dispatcher))
            {
                throw new InvalidOperationException("Application dispatcher is shutting down.");
            }

            try
            {
                _ = dispatcher.BeginInvoke(action);
            }
            catch (InvalidOperationException ex) when (AppDispatcherHelper.IsDispatcherUnavailable(dispatcher))
            {
                throw new InvalidOperationException("Application dispatcher is shutting down.", ex);
            }
        }
    }
}
