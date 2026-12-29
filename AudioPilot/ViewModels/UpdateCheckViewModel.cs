using System.ComponentModel;
using System.Net.Http;
using System.Reflection;
using System.Runtime.CompilerServices;
using System.Threading.Channels;
using System.Windows.Input;
using System.Windows.Threading;
using AudioPilot.Constants;
using AudioPilot.Localization;
using AudioPilot.Logging;
using AudioPilot.Services.Updates;

namespace AudioPilot.ViewModels;

/// <summary>Owns opt-in update checks and feedback independently of window creation.</summary>
public sealed class UpdateCheckViewModel : INotifyPropertyChanged, IAsyncDisposable, IUpdateCheckController
{
    private readonly Dispatcher _dispatcher;
    private readonly Logger _logger;
    private readonly Func<CancellationToken, Task<PublishedRelease?>> _getLatest;
    private GitHubReleaseService? _releaseService;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;
    private readonly TimeProvider _timeProvider;
    private readonly Func<Version, CancellationToken, Task<bool>>? _notifyUpdate;
    private readonly Version _currentVersion;
    private readonly bool _isPreview;
    private readonly bool _persistFeedback;
    private readonly Lock _lifecycleLock = new();
    private readonly CancellationTokenSource _disposeCts = new();
    private CancellationTokenSource? _checkCancellation;
    private CancellationTokenSource? _cooldownRefreshCts;
    private Task _checkTask = Task.CompletedTask;
    private PublishedRelease? _latest;
    private sealed record CheckSchedule(long Timestamp, TimeSpan Interval, TimeSpan ServerCooldown);
    private CheckSchedule? _schedule;
    private readonly Channel<bool> _manualRequests = Channel.CreateBounded<bool>(1);
    private readonly RelayCommand _checkNowCommand;
    private static readonly TimeSpan[] NotificationRetryDelays = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30)];
    private LocalizedText _feedback = new("UpdateCheck_NotChecked");
    private bool _isChecking;
    private long _activeCheckRunId;
    private TaskCompletionSource<UpdateCheckSnapshot>? _manualCompletion;
    private DateTimeOffset? _lastCheckedUtc;
    private string? _lastError;
    private bool _started;
    private bool _savedSnapshotApplied;
    private Task _hydrationTask = Task.CompletedTask;
    private volatile bool _enabled;
    private volatile bool _disposed;

    internal UpdateCheckViewModel(Dispatcher dispatcher, Logger logger,
        Func<CancellationToken, Task<PublishedRelease?>>? getLatest = null,
        Func<TimeSpan, CancellationToken, Task>? delay = null,
        Version? currentVersion = null, bool? isPreview = null, TimeProvider? timeProvider = null,
        Func<Version, CancellationToken, Task<bool>>? notifyUpdate = null)
    {
        _dispatcher = dispatcher;
        _logger = logger;
        _delay = delay ?? Task.Delay;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _persistFeedback = getLatest == null;
        _savedSnapshotApplied = !_persistFeedback || !AppUpdateLauncher.SupportsReleaseChecks;
        _getLatest = getLatest ?? FetchLatestFromGitHubAsync;
        _notifyUpdate = notifyUpdate;
        _checkNowCommand = new RelayCommand(RequestCheck, () => CanCheckNow);
        Version assemblyVersion = currentVersion ?? typeof(UpdateCheckViewModel).Assembly.GetName().Version!;
        _currentVersion = new Version(assemblyVersion.Major, assemblyVersion.Minor, Math.Max(0, assemblyVersion.Build));
        string informationalVersion = typeof(UpdateCheckViewModel).Assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion ?? string.Empty;
        _isPreview = isPreview ?? informationalVersion.Split('+')[0].Contains('-');
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private Task<PublishedRelease?> FetchLatestFromGitHubAsync(CancellationToken token) =>
        (_releaseService ??= new GitHubReleaseService(timeProvider: _timeProvider)).GetLatestAsync(token);

    private bool ApplySavedSnapshot(UpdateCheckSnapshot? saved)
    {
        if (_savedSnapshotApplied) return false;
        _savedSnapshotApplied = true;
        if (saved == null || _lastCheckedUtc != null || _latest != null || _isChecking) return false;

        if (Version.TryParse(saved.LatestVersion, out var latest))
            _latest = new(latest, new Uri(AppConstants.Links.RepositoryUrl + "/releases/tag/v" + latest));
        _lastCheckedUtc = saved.LastCheckedUtc;
        _lastError = saved.ErrorCode;
        var now = _timeProvider.GetUtcNow();
        TimeSpan server = saved.RetryAfterUtc > now ? saved.RetryAfterUtc.Value - now : TimeSpan.Zero;
        TimeSpan daily = saved.LastCheckedUtc is { } checkedAt && checkedAt <= now
            ? TimeSpan.FromDays(1) - (now - checkedAt) : TimeSpan.Zero;
        _schedule = new(_timeProvider.GetTimestamp(), server > daily ? server : daily > TimeSpan.Zero ? daily : TimeSpan.Zero, server);
        _feedback = server > TimeSpan.Zero ? new("UpdateCheck_Retry", saved.RetryAfterUtc!.Value.ToLocalTime())
            : _lastCheckedUtc is { } last ? new("UpdateCheck_LastCheckedHistory", last.ToLocalTime(),
                new LocalizedText(IsUpdateAvailable ? "UpdateCheck_Available" : "UpdateCheck_NoNewer"))
            : new("UpdateCheck_NotChecked");
        return true;
    }

    private void EnsureSavedSnapshotLoaded()
    {
        if (_savedSnapshotApplied || !_dispatcher.CheckAccess()) return;
        if (ApplySavedSnapshot(UpdateCheckSnapshotStore.Read()) && _started && !_disposed)
        {
            if (!_enabled) ScheduleCooldownRefreshIfNeeded();
            PublishState();
        }
    }

    private async Task HydrateSavedSnapshotAsync(CancellationToken disposeToken)
    {
        try
        {
            UpdateCheckSnapshot? saved = await Task.Run(static () => UpdateCheckSnapshotStore.Read(), disposeToken).ConfigureAwait(false);
            if (_disposed || disposeToken.IsCancellationRequested || _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished) return;
            await _dispatcher.InvokeAsync(() =>
            {
                if (_disposed || !ApplySavedSnapshot(saved)) return;
                if (!_enabled) ScheduleCooldownRefreshIfNeeded();
                PublishState();
            }, DispatcherPriority.Background, disposeToken);
        }
        catch (OperationCanceledException) when (_disposed || disposeToken.IsCancellationRequested || _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished) { }
        catch (InvalidOperationException) when (_disposed || _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished) { }
    }

    public event PropertyChangedEventHandler? PropertyChanged;
    public bool IsUpdateAvailable => _latest != null && IsNewer(_latest.Version);
    public string UpdateMessage => IsUpdateAvailable ? LocalizationService.English.Format(AvailableMessage) : string.Empty;
    public string ReleaseLinkText => LocalizationService.English.Format(ReleaseLinkLabel);
    private LocalizedText AvailableMessage => new(_isPreview ? "UpdateCheck_UpgradePreview" : "UpdateCheck_Upgrade", _currentVersion, _latest?.Version);
    public LocalizedText ReleaseLinkLabel => IsUpdateAvailable ? AvailableMessage : new("UpdateCheck_Downloads");
    public Uri ReleaseUrl => _latest?.Url ?? new Uri(AppConstants.Links.RepositoryUrl + "/releases/latest");
    public bool AreChecksEnabled => _enabled;
    public bool CanCheckNow => _started && !_disposed && !_isChecking && _manualCompletion == null && ServerCooldownRemaining <= TimeSpan.Zero;
    public ICommand CheckNowCommand => _checkNowCommand;
    public string CheckStatus => LocalizationService.English.Format(CheckStatusLabel);
    public string CheckNowHelp => LocalizationService.English.Format(CheckHelpLabel);
    public LocalizedText CheckStatusLabel => _isChecking || _manualCompletion != null ? new("UpdateCheck_Checking") : _feedback;
    public LocalizedText CheckHelpLabel => ServerCooldownRemaining > TimeSpan.Zero ? _feedback : new("UpdateCheck_Help");

    UpdateCheckSnapshot IUpdateCheckController.Snapshot => Snapshot;
    Task<UpdateCheckSnapshot> IUpdateCheckController.CheckNowAsync(CancellationToken token) => CheckNowAsync(token);

    internal UpdateCheckSnapshot Snapshot
    {
        get
        {
            EnsureSavedSnapshotLoaded();
            return new(_currentVersion.ToString(), _latest?.Version.ToString(), ReleaseUrl.AbsoluteUri,
                IsUpdateAvailable, _enabled, _lastCheckedUtc, _lastError,
                ServerCooldownRemaining > TimeSpan.Zero ? _timeProvider.GetUtcNow() + TimeSpan.FromTicks(Math.Min(ServerCooldownRemaining.Ticks, (DateTimeOffset.MaxValue - _timeProvider.GetUtcNow()).Ticks)) : null);
        }
    }

    internal Task<UpdateCheckSnapshot> CheckNowAsync(CancellationToken token)
    {
        _dispatcher.VerifyAccess();
        ObjectDisposedException.ThrowIf(_disposed, this);
        token.ThrowIfCancellationRequested();
        EnsureSavedSnapshotLoaded();
        if (_isChecking || _manualCompletion != null)
        {
            return (_manualCompletion ??= new(TaskCreationOptions.RunContinuationsAsynchronously)).Task.WaitAsync(token);
        }
        if (!CanCheckNow) return Task.FromResult(Snapshot);
        RequestCheck();
        return _manualCompletion!.Task.WaitAsync(token);
    }

    private TimeSpan ServerCooldownRemaining => _schedule is { } schedule
        ? schedule.ServerCooldown - _timeProvider.GetElapsedTime(schedule.Timestamp) : TimeSpan.Zero;

    private void RequestCheck()
    {
        _dispatcher.VerifyAccess();
        EnsureSavedSnapshotLoaded();
        if (!CanCheckNow) return;
        _manualCompletion = new(TaskCreationOptions.RunContinuationsAsynchronously);
        _manualRequests.Writer.TryWrite(true);
        if (!_enabled) StartChecks(TimeSpan.Zero);
        PublishState();
    }

    internal void Start()
    {
        _dispatcher.VerifyAccess();
        if (_started || _disposed || !AppUpdateLauncher.SupportsReleaseChecks) return;
        _started = true;
        if (!_savedSnapshotApplied)
        {
            lock (_lifecycleLock)
            {
                if (!_disposed)
                {
                    _hydrationTask = HydrateSavedSnapshotAsync(_disposeCts.Token);
                }
            }
        }
        if (_enabled) StartChecks(TimeSpan.FromSeconds(30));
        else ScheduleCooldownRefreshIfNeeded();
        PublishState();
    }

    internal void SetEnabled(bool enabled)
    {
        _dispatcher.VerifyAccess();
        if (_disposed || _enabled == enabled || !AppUpdateLauncher.SupportsReleaseChecks) return;
        _enabled = enabled;
        // Preserve a manual request that joined a running check. If it is still queued
        // when automatic checks stop, give it its own worker. The previous worker may
        // already be finishing a different check and exit before reading the request.
        bool queuedManual = !enabled && !_isChecking && _manualCompletion != null;
        if (_manualCompletion == null || queuedManual)
        {
            CancelActiveChecks();
            _activeCheckRunId++;
            _isChecking = false;
            if (_started && (enabled || queuedManual))
            {
                CancelCooldownRefresh();
                StartChecks(TimeSpan.Zero);
            }
        }
        if (_started && !enabled)
        {
            ScheduleCooldownRefreshIfNeeded();
        }
        PublishState();
    }

    private void CancelCooldownRefresh()
    {
        lock (_lifecycleLock)
        {
            CancellationTokenSource? refresh = _cooldownRefreshCts;
            _cooldownRefreshCts = null;
            refresh?.Cancel();
        }
    }

    private void ScheduleCooldownRefreshIfNeeded()
    {
        CancelCooldownRefresh();
        if (_disposed || !_started || _enabled || ServerCooldownRemaining <= TimeSpan.Zero) return;
        CancellationTokenSource refresh;
        lock (_lifecycleLock)
        {
            if (_disposed || _enabled) return;
            refresh = CancellationTokenSource.CreateLinkedTokenSource(_disposeCts.Token);
            _cooldownRefreshCts = refresh;
        }
        _ = RunCooldownRefreshAsync(refresh);
    }

    private async Task RunCooldownRefreshAsync(CancellationTokenSource refresh)
    {
        CancellationToken token = refresh.Token;
        try
        {
            while (!token.IsCancellationRequested && !_disposed && !_enabled)
            {
                TimeSpan remaining = ServerCooldownRemaining;
                if (remaining <= TimeSpan.Zero) break;
                TimeSpan step = remaining > TimeSpan.FromDays(1) ? TimeSpan.FromDays(1) : remaining;
                await Task.Delay(step, _timeProvider, token).ConfigureAwait(false);
            }
            if (token.IsCancellationRequested || _disposed || _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished) return;
            await _dispatcher.InvokeAsync(PublishState, DispatcherPriority.Background, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || _disposed || _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished) { }
        catch (InvalidOperationException) when (_disposed || _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished) { }
        finally
        {
            lock (_lifecycleLock)
            {
                if (ReferenceEquals(_cooldownRefreshCts, refresh)) _cooldownRefreshCts = null;
            }
            refresh.Dispose();
        }
    }

    private void CancelActiveChecks()
    {
        lock (_lifecycleLock)
        {
            CancellationTokenSource? cancellation = _checkCancellation;
            _checkCancellation = null;
            cancellation?.Cancel();
        }
    }

    private void StartChecks(TimeSpan initialDelay)
    {
        lock (_lifecycleLock)
        {
            if (_disposed) return;
            var cancellation = new CancellationTokenSource();
            _checkCancellation = cancellation;
            Task previous = _checkTask;
            _checkTask = Task.Run(() => RunChecksAsync(previous, initialDelay, cancellation));
        }
    }

    private async Task RunChecksAsync(Task previous, TimeSpan initialDelay, CancellationTokenSource cancellation)
    {
        CancellationToken token = cancellation.Token;
        try
        {
            await previous.ConfigureAwait(false);
            previous = Task.CompletedTask;
            if (!_hydrationTask.IsCompleted) await _hydrationTask.WaitAsync(token).ConfigureAwait(false);
            if (Volatile.Read(ref _manualCompletion) != null) _manualRequests.Writer.TryWrite(true);
            TimeSpan remaining = _schedule is { } schedule
                ? schedule.Interval - _timeProvider.GetElapsedTime(schedule.Timestamp) : TimeSpan.Zero;
            if (remaining > initialDelay) initialDelay = remaining;
            TimeSpan untilCheck = initialDelay;
            TimeSpan? untilNotification = null;
            PublishedRelease? notificationRelease = null;
            int notificationAttempts = 0;
            while (!token.IsCancellationRequested && !_disposed)
            {
                TimeSpan wait = untilNotification.HasValue && untilNotification.Value < untilCheck
                    ? untilNotification.Value : untilCheck;
                // Long server cooldowns are retained, with each individual timer bounded.
                wait = wait < TimeSpan.Zero ? TimeSpan.Zero : wait > TimeSpan.FromDays(1) ? TimeSpan.FromDays(1) : wait;
                long started = _timeProvider.GetTimestamp();
                bool requested = await WaitForWorkAsync(wait, token).ConfigureAwait(false);
                TimeSpan elapsed = _timeProvider.GetElapsedTime(started);
                if (!requested && elapsed < wait) elapsed = wait;
                untilCheck -= elapsed;
                untilNotification -= elapsed;
                bool notify = false;
                if (requested || untilCheck <= TimeSpan.Zero)
                {
                    if (ServerCooldownRemaining > TimeSpan.Zero)
                    {
                        untilCheck = ServerCooldownRemaining;
                        await _dispatcher.InvokeAsync(() =>
                        {
                            Interlocked.Exchange(ref _manualCompletion, null)?.TrySetResult(Snapshot);
                            PublishState();
                        }, DispatcherPriority.Background, token);
                        if (!_enabled) return;
                    }
                    else
                    {
                        (bool succeeded, PublishedRelease? release) = await CheckAsync(token).ConfigureAwait(false);
                        if (!_enabled) return;
                        untilCheck = _schedule!.Interval;
                        if (succeeded)
                        {
                            notificationAttempts = 0;
                            notificationRelease = release;
                            untilNotification = null;
                            notify = release != null && IsNewer(release.Version);
                        }
                    }
                }
                else if (untilNotification <= TimeSpan.Zero)
                {
                    notify = true;
                }
                if (notify && _enabled && _notifyUpdate != null)
                {
                    bool delivered;
                    try { delivered = await _notifyUpdate(notificationRelease!.Version, token).ConfigureAwait(false); }
                    catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
                    catch (Exception ex)
                    {
                        delivered = false;
                        _logger.Debug("UpdateCheck", () => $"update-notification-unavailable | error={ex.GetType().Name}");
                    }
                    notificationAttempts++;
                    untilNotification = !delivered && notificationAttempts <= NotificationRetryDelays.Length
                        ? NotificationRetryDelays[notificationAttempts - 1] : null;
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested || _disposed || _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished)
        {
        }
        finally
        {
            lock (_lifecycleLock)
            {
                if (ReferenceEquals(_checkCancellation, cancellation)) _checkCancellation = null;
                cancellation.Dispose();
            }
        }
    }

    private bool IsNewer(Version version) => version > _currentVersion || (_isPreview && version == _currentVersion);

    private async Task<(bool Succeeded, PublishedRelease? Release)> CheckAsync(CancellationToken token)
    {
        long runId = await _dispatcher.InvokeAsync(() =>
        {
            // The timer can win just before Check Now is requested. Consume its wake-up
            // here so the next daily wait cannot turn into a second immediate request.
            _manualRequests.Reader.TryRead(out _);
            _isChecking = true;
            long id = ++_activeCheckRunId;
            PublishState();
            return id;
        }, DispatcherPriority.Background, token);
        try
        {
            PublishedRelease? release = await _getLatest(token).ConfigureAwait(false);
            token.ThrowIfCancellationRequested();
            _schedule = new(_timeProvider.GetTimestamp(), TimeSpan.FromDays(1), TimeSpan.Zero);
            await _dispatcher.InvokeAsync(() =>
            {
                _latest = release;
                _lastCheckedUtc = _timeProvider.GetUtcNow();
                _lastError = null;
                _feedback = new("UpdateCheck_LastChecked", _timeProvider.GetLocalNow(),
                    new LocalizedText(IsUpdateAvailable ? "UpdateCheck_Available" : release != null ? "UpdateCheck_Current" : "UpdateCheck_NoRelease"));
                _logger.Info("UpdateCheck", () => $"update-check-completed | current={_currentVersion} latest={release?.Version.ToString() ?? "none"} updateAvailable={IsUpdateAvailable}");
            }, DispatcherPriority.Background, token);
            return (true, release);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            TimeSpan serverDelay = ex is ReleaseCheckException { RetryAfter: { } delay } ? delay : TimeSpan.Zero;
            TimeSpan retry = serverDelay > TimeSpan.Zero ? serverDelay : TimeSpan.FromHours(1);
            _schedule = new(_timeProvider.GetTimestamp(), retry, serverDelay);
            await _dispatcher.InvokeAsync(() =>
            {
                _lastError = "update-check-failed";
                _feedback = new("UpdateCheck_Failed", _timeProvider.GetLocalNow());
                if (serverDelay > TimeSpan.Zero)
                {
                    DateTimeOffset now = _timeProvider.GetLocalNow();
                    DateTimeOffset after = serverDelay > DateTimeOffset.MaxValue - now ? DateTimeOffset.MaxValue : now + serverDelay;
                    _feedback = new("UpdateCheck_FailedWithRetry", _feedback, after);
                }
            }, DispatcherPriority.Background, token);
            string detail = ex is HttpRequestException http ? $" status={(int?)http.StatusCode}" : string.Empty;
            _logger.Debug("UpdateCheck", () => $"update-check-unavailable | error={ex.GetType().Name}{detail} retryMinutes={retry.TotalMinutes}");
            return (false, null);
        }
        finally
        {
            if (!_disposed && !_dispatcher.HasShutdownStarted && !_dispatcher.HasShutdownFinished)
            {
                try
                {
                    var snapshot = await _dispatcher.InvokeAsync(() =>
                    {
                        if (_activeCheckRunId == runId)
                        {
                            _isChecking = false;
                            if (!_enabled) ScheduleCooldownRefreshIfNeeded();
                            Interlocked.Exchange(ref _manualCompletion, null)?.TrySetResult(Snapshot);
                            PublishState();
                        }
                        return Snapshot;
                    }, DispatcherPriority.Background, _disposeCts.Token);
                    if (_persistFeedback) UpdateCheckSnapshotStore.Save(snapshot, _logger);
                }
                catch (OperationCanceledException) when (_disposed || _disposeCts.IsCancellationRequested || _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished) { }
                catch (InvalidOperationException) when (_disposed || _dispatcher.HasShutdownStarted || _dispatcher.HasShutdownFinished) { }
            }
        }
    }

    private async Task<bool> WaitForWorkAsync(TimeSpan duration, CancellationToken token)
    {
        using var wait = CancellationTokenSource.CreateLinkedTokenSource(token);
        Task timer = _delay(duration, wait.Token);
        Task<bool> request = _manualRequests.Reader.ReadAsync(wait.Token).AsTask();
        try { await Task.WhenAny(timer, request).ConfigureAwait(false); }
        finally
        {
            wait.Cancel();
            try { await Task.WhenAll(timer, request).ConfigureAwait(false); }
            catch (OperationCanceledException) when (wait.IsCancellationRequested) { }
        }
        token.ThrowIfCancellationRequested();
        return request.IsCompletedSuccessfully;
    }

    private void PublishState()
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(IsUpdateAvailable)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(UpdateMessage)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ReleaseUrl)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ReleaseLinkText)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ReleaseLinkLabel)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(AreChecksEnabled)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CanCheckNow)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CheckStatus)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CheckStatusLabel)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CheckNowHelp)));
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(CheckHelpLabel)));
        _checkNowCommand.RaiseCanExecuteChanged();
    }

    public async ValueTask DisposeAsync()
    {
        bool firstDispose;
        Task checkTask;
        Task hydrationTask;
        lock (_lifecycleLock)
        {
            firstDispose = !_disposed;
            _disposed = true;
            _enabled = false;
            _isChecking = false;
            CancellationTokenSource? cancellation = _checkCancellation;
            _checkCancellation = null;
            cancellation?.Cancel();
            CancellationTokenSource? cooldownRefresh = _cooldownRefreshCts;
            _cooldownRefreshCts = null;
            cooldownRefresh?.Cancel();
            if (firstDispose) _disposeCts.Cancel();
            checkTask = _checkTask;
            hydrationTask = _hydrationTask;
        }

        Interlocked.Exchange(ref _manualCompletion, null)?.TrySetCanceled();

        if (firstDispose)
        {
            if (_dispatcher.CheckAccess())
            {
                PublishState();
                _checkNowCommand.Dispose();
            }
            else
            {
                _checkNowCommand.Dispose();
                if (!_dispatcher.HasShutdownStarted && !_dispatcher.HasShutdownFinished)
                {
                    // Never block on Dispatcher.InvokeAsync during off-thread cleanup:
                    // synchronous Cleanup() on the STA thread may already be waiting for DisposeAsync().
                    _ = _dispatcher.BeginInvoke(PublishState);
                }
            }
        }

        try
        {
            await checkTask.ConfigureAwait(false);
            await hydrationTask.ConfigureAwait(false);
        }
        finally
        {
            if (firstDispose) _disposeCts.Dispose();
        }
    }
}
