using System.Diagnostics;
using System.IO;
using System.Windows.Input;
using AudioPilot.Cli;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Diagnostics;
using AudioPilot.Services.Routines;

namespace AudioPilot.ViewModels;

public partial class AppViewModel
{
    private RecoveryHealthSnapshot? _lastResumeHealth;
    private DiagnosticsWindow? _diagnosticsWindow;
    private AboutWindow? _aboutWindow;
    public ICommand OpenRecentChangesCommand { get; private set; } = null!;
    public ICommand OpenDiagnosticsCommand { get; private set; } = null!;
    public ICommand OpenAboutCommand { get; private set; } = null!;

    private void InitializeDiagnosticsCommand()
    {
        OpenRecentChangesCommand = TrackCommand(new RelayCommand(() => ShowAudioState(System.Windows.Application.Current?.MainWindow, changes: true)));
        OpenDiagnosticsCommand = TrackCommand(new RelayCommand(() =>
        {
            if (_isCleaningUp || ShutdownToken.IsCancellationRequested) return;
            if (_diagnosticsWindow != null)
            {
                _ = _diagnosticsWindow.Activate();
                return;
            }

            DiagnosticReviewTarget? review = null;
            var window = new DiagnosticsWindow(CaptureDiagnosticsReport, path => SaveDiagnosticsBundleAsync(path, CancellationToken.None), ShutdownToken,
                testProcessMonitor: RunProcessMonitorDiagnosticAsync, reviewSetting: target => review = target,
                folderActions: new(() => (Path.GetDirectoryName(_settings.GetSettingsPath())!, _logger.RootDirectory), path =>
                {
                    string folder = Path.GetFullPath(path);
                    Directory.CreateDirectory(folder);
                    using var process = Process.Start(new ProcessStartInfo(folder) { UseShellExecute = true });
                }), checkAudioDefaults: CheckDiagnosticsAudioDefaultsAsync, localization: Localization,
                exportWithCancellation: SaveDiagnosticsBundleAsync, liveLogger: _logger)
            {
                ReadHardware = () => new(_hotkeys.CaptureRuntimeSnapshot(), CurrentSettings?.Midi ?? new(), _hotkeys.MidiFeedbackUnavailable),
                RetryMidiInput = _hotkeys.RetryFailedMidiInputAsync,
                ReviewReferences = ReviewMissingReferencesAsync,
                CanReviewUndo = _audio.RecentChanges.HasOperation,
            };
            window.ReviewAudioState = (history, id) => ShowAudioState(window, changes: history, operation: id);
            _diagnosticsWindow = window;
            try
            {
                DialogWindowHelper.ShowAppOwnedDialog(window);
            }
            finally
            {
                _diagnosticsWindow = null;
            }

            if (review != null && !_isCleaningUp && !ShutdownToken.IsCancellationRequested)
            {
                if (System.Windows.Application.Current?.MainWindow is MainWindow main && ReferenceEquals(main.DataContext, this))
                    main.ReviewDiagnosticSetting(review);
                else
                {
                    SelectedSettingsTabIndex = review.TabIndex;
                    if (review.RoutineId != null) SelectRoutineForReview(review.RoutineId);
                }
            }
        }));

        OpenAboutCommand = TrackCommand(new RelayCommand(() =>
        {
            if (_isCleaningUp || ShutdownToken.IsCancellationRequested) return;
            if (_aboutWindow != null)
            {
                _ = _aboutWindow.Activate();
                return;
            }

            var window = new AboutWindow(localization: Localization, shutdownToken: ShutdownToken);
            _aboutWindow = window;
            try
            {
                DialogWindowHelper.ShowAppOwnedDialog(window);
            }
            finally
            {
                _aboutWindow = null;
            }
        }));
    }

    private Task<DiagnosticBundleSaveResult> SaveDiagnosticsBundleAsync(string path, CancellationToken cancellationToken = default) => RunDiagnosticsWorkAsync(token =>
        InvokeOnDispatcherAsync(async () =>
        {
            token.ThrowIfCancellationRequested();
            if (_isCleaningUp || IsRuntimeShutdownRequested) throw new OperationCanceledException(token);
            bool loggingDisabled = _logger.MinimumLevel == LogLevel.None;
            var (success, _, result) = await ExportDiagnosticBundleCoreAsync(path, allowAnyPath: true,
                CliDiagnosticsExportDetailLevel.Summary, jsonOutput: false, includeSensitive: false, cancellationToken: token);
            return success && result is { } export ? DiagnosticBundleSaveResult.FromExport(export, loggingDisabled) : new(false);
        }, new DiagnosticBundleSaveResult(false)), "diagnostics-ui-export", cancellationToken: cancellationToken);

    private Task<ProcessMonitorDiagnosticResult> RunProcessMonitorDiagnosticAsync(CancellationToken token)
    {
        Task nativeWork = Task.CompletedTask;
        return RunDiagnosticsWorkAsync(
            cancellation => ProcessMonitorDiagnosticService.RunAsync(cancellationToken: cancellation, trackWork: task => nativeWork = task),
            "diagnostics-process-monitor-test", () => nativeWork, token);
    }

    private Task<DiagnosticsAudioDefaultsCheck> CheckDiagnosticsAudioDefaultsAsync(CancellationToken token) => RunDiagnosticsWorkAsync(
        cancellation => ComThreadingHelper.RunOnCoreAudioThreadAsync(() =>
        {
            var status = _audio.ReadDefaultAudioAvailability(cancellation);
            return new DiagnosticsAudioDefaultsCheck(DateTimeOffset.UtcNow, status);
        }, cancellation), "diagnostics-audio-defaults-check", cancellationToken: token);

    private async Task<T> RunDiagnosticsWorkAsync<T>(Func<CancellationToken, Task<T>> operation, string name,
        Func<Task>? waitForCleanup = null, CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ShutdownToken);
        CancellationToken token = linked.Token;
        token.ThrowIfCancellationRequested();
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        _ = completion.Task.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        if (!TryRunBackgroundWork(async _ =>
        {
            try { token.ThrowIfCancellationRequested(); completion.TrySetResult(await operation(token)); }
            catch (OperationCanceledException) { completion.TrySetCanceled(token); }
            catch (Exception ex) { completion.TrySetException(ex); }
            finally
            {
                // Return feedback promptly while shutdown still tracks uninterruptible native cleanup.
                if (waitForCleanup != null) await waitForCleanup();
            }
        }, name, onDiscarded: () => completion.TrySetCanceled(token))) throw new OperationCanceledException(token);
        return await completion.Task.WaitAsync(token);
    }

    private DiagnosticsReport CaptureDiagnosticsReport()
    {
        DateTime lastWritten;
        lock (_settingsLock) lastWritten = _lastSettingsWriteTime;
        RuntimeProcessSnapshot? process = null;
        try { process = RuntimeProcessSnapshot.Capture(); }
        catch (Exception ex) { _logger.Warning("AppViewModel", "diagnostics-ui-process-counters-unavailable", nameof(CaptureDiagnosticsReport), ex); }
        var entries = _executionHistory.Value.GetEntries(limit: 30);
        // History can outlive a deleted routine. Only offer direct review for a current draft.
        var routineIds = entries.Any(static entry => entry.Kind == ExecutionHistoryKind.Routine)
            ? Routines.Select(static routine => routine.Id).ToHashSet(StringComparer.OrdinalIgnoreCase) : null;
        // Use the same redacted snapshot for the row, the detail view and the copied history.
        var history = new CliOutputFormatter.CliExecutionHistoryEntrySnapshot[entries.Count];
        var operations = new DiagnosticsOperation[entries.Count];
        for (int i = 0; i < entries.Count; i++)
            operations[i] = DiagnosticsOperation.FromEntry(entries[i], out history[i], routineIds);
        return new(CaptureRuntimeHealth(), CliOutputFormatter.FormatExecutionHistoryText(history),
            lastWritten == default || lastWritten == DateTime.FromFileTime(0) ? null : lastWritten, process,
            operations, CaptureRoutineActivity());
    }

    internal bool SelectRoutineForReview(string id)
    {
        int index = 0;
        foreach (var routine in Routines)
        {
            if (string.Equals(routine.Id, id, StringComparison.OrdinalIgnoreCase))
            {
                SelectedRoutines.Clear();
                SelectedRoutines.Add(routine);
                SelectedRoutineIndex = index;
                RoutineHistoryExpanded = true;
                return true;
            }
            index++;
        }
        return false;
    }

    private List<DiagnosticsRoutine> CaptureRoutineActivity()
    {
        var activity = _routineRuntime.Lifetime.CaptureActivity();
        List<DiagnosticsRoutine> result = [];
        for (int i = 0; i < Routines.Count; i++)
        {
            var routine = Routines[i];
            RoutineActivity state = activity.GetValueOrDefault(routine.Id) | RoutineReviewState.Capture(routine);
            if (state != RoutineActivity.None) result.Add(new(i + 1, routine.Id, state));
        }
        return result;
    }

    private RuntimeHealthSnapshot CaptureRuntimeHealth()
    {
        ProcessLifecycleMonitorStatus monitor = _routineRuntime.ProcessMonitor is FallbackProcessLifecycleMonitor fallback
            ? fallback.GetStatus() : new(_routineRuntime.ProcessMonitor.IsRunning ? "active" : "inactive", null);
        return new(DateTimeOffset.UtcNow, "gui", monitor.Mode, monitor.FallbackReason,
            _hotkeys.CaptureRuntimeSnapshot(), _routineRuntime.CaptureWorkSnapshot() with { HasAutomaticRoutines = HasAutomaticRoutines }, _logger.TotalDroppedCount,
            _deviceCache.CaptureHealth(),
            _settings.CaptureHealth(IsPersistedAutoSaveEnabled(), _autoSaveDebounceCts != null || _isSaving || _isApplyingSettings || IsSavingRoutines),
            _logger.CaptureHealth(), Volatile.Read(ref _lastResumeHealth), ComThreadingHelper.CaptureRuntimeHealth());
    }

    internal IReadOnlyList<SettingsDiagnostic> GetStartupConfigurationWarnings(Settings settings, bool includeDeviceAvailability) =>
        EvaluateSettingsDiagnostics(settings, includeDeviceAvailability).Warnings;

    private SettingsDiagnosticsResult EvaluateSettingsDiagnostics(Settings settings, bool includeDeviceAvailability) =>
        SettingsValidationService.EvaluateDiagnostics(settings,
            _hasDeviceInventorySnapshot && _outputInventoryComplete ? _outputDevices : null,
            _hasDeviceInventorySnapshot && _inputInventoryComplete ? _inputDevices : null,
            includeDeviceAvailability);

    public Localization.LocalizedText? GetConfigurationLoadWarningForUi() => _settings.LastLoadWarningResource;
}
