using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Threading;
using AudioPilot.Coordinators;
using AudioPilot.Logging;
using AudioPilot.Models;

namespace AudioPilot.ViewModels
{
    public partial class AppViewModel
    {
        private void OnRoutinesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            if (_isApplyingRoutines) return;
            if (e.OldItems != null)
            {
                foreach (AudioRoutine routine in e.OldItems.OfType<AudioRoutine>())
                {
                    routine.PropertyChanged -= OnRoutinePropertyChanged;
                }
            }

            if (e.NewItems != null)
            {
                foreach (AudioRoutine routine in e.NewItems.OfType<AudioRoutine>())
                {
                    AttachRoutinePropertyHandler(routine);
                }
            }

            ReindexRoutines();
            RefreshAfterRoutineCollectionChanged();
        }

        private void RefreshAfterRoutineCollectionChanged()
        {
            PruneStaleRoutineRuntimeStates();

            HasUnsavedRoutineChanges = HasRoutineEdits();
            OnPropertyChanged(nameof(Routines));
            if (_routineHistoryExpanded) OnPropertyChanged(nameof(SelectedRoutineHistory));
            OnPropertyChanged(nameof(HasRoutines));
            OnPropertyChanged(nameof(HasNoRoutines));
            RefreshHotkeyConflictIndicators();
            RefreshRoutineConflictIndicators();
            ApplyRoutineRuntimeStateToAllRoutines();
            UpdateRoutineLastRunRefreshTimerState(
                "routines-collection-changed",
                forceRefresh: _isWindowVisible && IsRoutinesTabActive);
            QueueAutoSave(nameof(Routines));
        }

        private void OnRoutinePropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (_isApplyingRoutines || IsRoutineRuntimeOnlyProperty(e.PropertyName))
            {
                return;
            }

            RefreshRoutineDraftIndicators();
            if (ReferenceEquals(sender, SelectedRoutine))
            {
                OnPropertyChanged(nameof(SelectedRoutine));
                if (_routineHistoryExpanded && e.PropertyName == nameof(AudioRoutine.Id)) OnPropertyChanged(nameof(SelectedRoutineHistory));
                OnPropertyChanged(nameof(SelectedRoutineSchedulePreview));
                OnPropertyChanged(nameof(HasSelectedRoutine));
                OnPropertyChanged(nameof(HasSingleSelectedRoutine));
                OnPropertyChanged(nameof(HasNoSelectedRoutine));
            }

            if (sender is AudioRoutine routine && SelectedRoutines.Contains(routine))
            {
                OnPropertyChanged(nameof(CanEnableSelectedRoutines));
                OnPropertyChanged(nameof(CanDisableSelectedRoutines));
            }

            if (string.Equals(e.PropertyName, nameof(AudioRoutine.Enabled), StringComparison.Ordinal))
            {
                (RunSelectedRoutineCommand as RelayCommand)?.RaiseCanExecuteChanged();
            }

            QueueAutoSave(nameof(Routines));
        }

        private void RefreshRoutineDraftIndicators()
        {
            HasUnsavedRoutineChanges = HasRoutineEdits();
            RefreshHotkeyConflictIndicators();
            RefreshRoutineConflictIndicators();
        }

        private void UpdateRoutineLastRunState(AudioRoutine routine, RoutineExecutionResult result)
        {
            if (result.Skipped)
            {
                if (result.SkipReason != null) SetRoutineLastRunState(routine, RoutineLastRunState.Skipped, result.SkipReason, skipCode: result.SkipCode);
                return;
            }

            RoutineLastRunState state = result.Success && result.AwaitingAppCompletion
                ? RoutineLastRunState.WaitingForApp
                : result.Success
                    ? RoutineLastRunState.Succeeded
                    : RoutineLastRunState.Failed;
            SetRoutineLastRunState(routine, state);
        }

        private void SetRoutineLastRunState(AudioRoutine routine, RoutineLastRunState state, string? detail = null,
            DateTimeOffset? timestamp = null, string? skipCode = null)
        {
            ArgumentNullException.ThrowIfNull(routine);

            TryUpdateRoutineState(routine.Id, routine, state, detail, timestamp, skipCode);
        }

        private void SetRoutineLastRunState(string? routineId, RoutineLastRunState state, string? detail = null, DateTimeOffset? timestamp = null)
            => TryUpdateRoutineState(routineId, null, state, detail, timestamp, null);

        private bool TryUpdateRoutineState(string? routineId, AudioRoutine? routine, RoutineLastRunState state,
            string? detail, DateTimeOffset? timestamp, string? skipCode, bool requireWaiting = false)
        {
            string normalizedRoutineId = NormalizeRoutineId(routineId);
            RoutineRuntimeState runtimeStateSnapshot;
            lock (_routineRuntimeStateLock)
            {
                // A late lease callback cannot turn a newer failure into success or settle the same wait twice.
                if (requireWaiting && (!_routineRuntimeStates.TryGetValue(normalizedRoutineId, out var pending) ||
                    pending.LastRunState != RoutineLastRunState.WaitingForApp)) return false;
                RoutineRuntimeState runtimeState = GetOrCreateRoutineRuntimeStateUnderLock(normalizedRoutineId);
                runtimeState.LastRunState = state;
                runtimeState.LastRunDetail = detail ?? string.Empty;
                runtimeState.LastRunSkipCode = state == RoutineLastRunState.Skipped ? skipCode : null;
                runtimeState.LastRunUtc = timestamp ?? DateTimeOffset.UtcNow;
                runtimeStateSnapshot = CloneRoutineRuntimeState(runtimeState);
            }

            ApplyRoutineRuntimeStateOnDispatcher(routine, normalizedRoutineId, runtimeStateSnapshot);
            return true;
        }

        private void ApplyRoutineRuntimeStateOnDispatcher(
            AudioRoutine? routine,
            string routineId,
            RoutineRuntimeState runtimeState)
        {
            if (AppDispatcherHelper.IsDispatcherUnavailable(_dispatcher))
            {
                return;
            }

            void Apply()
            {
                RoutineRuntimeState currentState = GetRoutineRuntimeStateSnapshot(routineId) ?? runtimeState;
                if (routine != null)
                {
                    ApplyRoutineRuntimeState(routine, currentState);
                }

                ApplyRoutineRuntimeStateToMatchingRoutine(routineId, currentState);
                UpdateRoutineLastRunRefreshTimerState("routine-last-run-state", forceRefresh: _isWindowVisible && IsRoutinesTabActive);
            }

            if (_dispatcher.CheckAccess())
            {
                Apply();
                return;
            }

            try
            {
                _ = _dispatcher.InvokeAsync(Apply, DispatcherPriority.Send);
            }
            catch (InvalidOperationException ex) when (AppDispatcherHelper.IsDispatcherUnavailable(_dispatcher))
            {
                _logger.Warning("AppViewModel", "Skipping routine runtime state apply because shutdown is in progress", nameof(SetRoutineLastRunState), ex);
            }
        }

        private void ApplyRoutineRuntimeStateToAllRoutines()
        {
            foreach (AudioRoutine routine in Routines)
            {
                string routineId = NormalizeRoutineId(routine.Id);
                RoutineRuntimeState runtimeState = GetRoutineRuntimeStateSnapshot(routineId) ?? new RoutineRuntimeState();
                ApplyRoutineRuntimeState(routine, runtimeState);
            }
        }

        private void ApplyRoutineRuntimeStateToMatchingRoutine(string routineId, RoutineRuntimeState runtimeState)
        {
            foreach (AudioRoutine routine in Routines)
            {
                if (string.Equals(NormalizeRoutineId(routine.Id), routineId, StringComparison.OrdinalIgnoreCase))
                {
                    ApplyRoutineRuntimeState(routine, runtimeState);
                    return;
                }
            }
        }

        private static void ApplyRoutineRuntimeState(AudioRoutine routine, RoutineRuntimeState runtimeState)
        {
            routine.LastRunUtc = runtimeState.LastRunUtc;
            routine.LastRunState = runtimeState.LastRunState;
            routine.LastRunDetail = runtimeState.LastRunDetail;
            routine.LastRunSkipCode = runtimeState.LastRunSkipCode;
        }

        private RoutineRuntimeState? GetRoutineRuntimeStateSnapshot(string routineId)
        {
            lock (_routineRuntimeStateLock)
            {
                return _routineRuntimeStates.TryGetValue(routineId, out RoutineRuntimeState? state)
                    ? CloneRoutineRuntimeState(state)
                    : null;
            }
        }

        private RoutineRuntimeState GetOrCreateRoutineRuntimeStateUnderLock(string routineId)
        {
            if (!_routineRuntimeStates.TryGetValue(routineId, out RoutineRuntimeState? state))
            {
                state = new RoutineRuntimeState();
                _routineRuntimeStates[routineId] = state;
            }

            return state;
        }

        private static RoutineRuntimeState CloneRoutineRuntimeState(RoutineRuntimeState state)
        {
            return new RoutineRuntimeState
            {
                LastRunUtc = state.LastRunUtc,
                LastRunState = state.LastRunState,
                LastRunDetail = state.LastRunDetail,
                LastRunSkipCode = state.LastRunSkipCode,
            };
        }

        private void PruneStaleRoutineRuntimeStates()
        {
            lock (_routineRuntimeStateLock)
            {
                if (_routineRuntimeStates.Count == 0)
                {
                    return;
                }

                HashSet<string> activeRoutineIds =
                [
                    with(StringComparer.OrdinalIgnoreCase),
                    .. Routines.Select(static routine => NormalizeRoutineId(routine.Id)),
                ];

                List<string>? staleRoutineIds = null;
                foreach (string routineId in _routineRuntimeStates.Keys)
                {
                    if (!activeRoutineIds.Contains(routineId))
                    {
                        staleRoutineIds ??= [];
                        staleRoutineIds.Add(routineId);
                    }
                }

                if (staleRoutineIds == null)
                {
                    return;
                }

                for (int index = 0; index < staleRoutineIds.Count; index++)
                {
                    _routineRuntimeStates.Remove(staleRoutineIds[index]);
                }
            }
        }

        private void RefreshRoutineConflictIndicators()
        {
            IReadOnlyDictionary<string, string> summaries = AppViewModelRoutineConflictHelper.BuildConflictSummaries(Routines, static () => DateTime.UtcNow, Localization);

            foreach (AudioRoutine routine in Routines)
            {
                string routineId = NormalizeRoutineId(routine.Id);
                if (summaries.TryGetValue(routineId, out string? summary))
                {
                    routine.HasConflict = true;
                    routine.ConflictSummary = summary;
                    continue;
                }

                routine.HasConflict = false;
                routine.ConflictSummary = string.Empty;
            }
        }

        private void RefreshRoutineHotkeyWarningIndicators(RoutineHotkeyRegistrationResult result)
        {
            Dictionary<string, AudioRoutine> routinesById = Routines.ToDictionary(routine => NormalizeRoutineId(routine.Id), StringComparer.OrdinalIgnoreCase);

            foreach (AudioRoutine routine in Routines)
            {
                routine.HotkeyWarningKind = HotkeyWarningKind.None;
                routine.HotkeyWarningSummary = string.Empty;
            }

            foreach ((string routineId, int hotkeyId) in result.AttemptedHotkeyIdsByRoutineId)
            {
                if (!routinesById.TryGetValue(NormalizeRoutineId(routineId), out AudioRoutine? routine))
                {
                    continue;
                }

                HotkeyRegistrationOutcome outcome = _hotkeys.GetLastRegistrationOutcome(hotkeyId);
                switch (outcome.Kind)
                {
                    case HotkeyRegistrationOutcomeKind.ExternalConflict:
                        routine.HotkeyWarningKind = HotkeyWarningKind.ExternalConflict;
                        routine.HotkeyWarningSummary = "Routine hotkey is unavailable on this system right now. Windows or another app may already be using it.";
                        break;

                    case HotkeyRegistrationOutcomeKind.Fallback:
                        routine.HotkeyWarningKind = HotkeyWarningKind.Fallback;
                        routine.HotkeyWarningSummary = "Routine hotkey registered with degraded delivery. AudioPilot had to fall back to hook-only capture for it.";
                        break;
                }
            }
        }

        private void RefreshRoutineLastRunStatusDisplays()
        {
            OnPropertyChanged(nameof(SelectedRoutineSchedulePreview));
            foreach (AudioRoutine routine in Routines)
            {
                routine.RefreshLastRunStatusText();
            }
        }

        private void OnRoutineLastRunRefreshTimerTick(object? sender, EventArgs e)
        {
            if (_isCleaningUp)
            {
                return;
            }

            RefreshRoutineLastRunStatusDisplays();
            UpdateRoutineLastRunRefreshTimerState("timer-tick");
        }

        private void UpdateRoutineLastRunRefreshTimerState(string context, bool forceRefresh = false)
        {
            if (_routineLastRunRefreshTimer == null)
            {
                return;
            }

            if (forceRefresh)
            {
                RefreshRoutineLastRunStatusDisplays();
            }

            bool shouldRun = ShouldRunRoutineLastRunRefreshTimer();
            bool isRunning = _routineLastRunRefreshTimer.IsEnabled;
            if (shouldRun == isRunning)
            {
                return;
            }

            if (shouldRun)
            {
                _routineLastRunRefreshTimer.Start();
            }
            else
            {
                _routineLastRunRefreshTimer.Stop();
            }

            if (_logger.IsEnabled(LogLevel.Debug))
            {
                _logger.Debug(
                    "AppViewModel",
                    () => $"routine-last-run-refresh-timer-state | active={shouldRun} context={context} visible={_isWindowVisible} routinesTab={IsRoutinesTabActive} trackedRoutineCount={Routines.Count}",
                    nameof(UpdateRoutineLastRunRefreshTimerState));
            }
        }

        private bool ShouldRunRoutineLastRunRefreshTimer()
        {
            return !_isCleaningUp
                && _isWindowVisible
                && IsRoutinesTabActive
                && (Routines.Any(ShouldTrackRoutineLastRunStatus) || SelectedRoutine?.Triggers.Any(static trigger => trigger?.Kind == RoutineTriggerKind.Scheduled) == true);
        }

        private static bool ShouldTrackRoutineLastRunStatus(AudioRoutine routine)
        {
            return routine.LastRunUtc.HasValue
                && routine.LastRunState != RoutineLastRunState.Never
                && routine.LastRunState != RoutineLastRunState.WaitingForApp;
        }

        private static RoutineExecutionResult BuildSkippedRoutineExecutionResult()
        {
            return new RoutineExecutionResult(Success: true, Skipped: true);
        }

        private static bool IsRoutineRuntimeOnlyProperty(string? propertyName)
        {
            return propertyName is nameof(AudioRoutine.HasConflict)
                or nameof(AudioRoutine.ConflictSummary)
                or nameof(AudioRoutine.HotkeyWarningKind)
                or nameof(AudioRoutine.HotkeyWarningSummary)
                or nameof(AudioRoutine.HasHotkeyWarning)
                or nameof(AudioRoutine.LastRunUtc)
                or nameof(AudioRoutine.LastRunState)
                or nameof(AudioRoutine.LastRunDetail)
                or nameof(AudioRoutine.LastRunSkipCode)
                or nameof(AudioRoutine.LastRunStatusText)
                or nameof(AudioRoutine.HasLastRunStatus)
                or nameof(AudioRoutine.HasLastRunBadge)
                or nameof(AudioRoutine.LastRunBadgeText)
                or nameof(AudioRoutine.ListItemStatus);
        }

        private static string NormalizeRoutineId(string? routineId)
        {
            return string.IsNullOrWhiteSpace(routineId)
                ? "unknown"
                : routineId.Trim();
        }
    }
}
