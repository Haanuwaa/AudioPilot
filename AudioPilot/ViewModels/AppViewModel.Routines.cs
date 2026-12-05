using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows;
using AudioPilot.Coordinators;
using AudioPilot.Models;

namespace AudioPilot.ViewModels
{
    public partial class AppViewModel
    {
        internal RoutineSystemEventCoordinator RoutineSystemEvents => _routineRuntime.SystemEvents;

        private sealed class RoutineRuntimeState
        {
            public DateTimeOffset? LastRunUtc { get; set; }
            public RoutineLastRunState LastRunState { get; set; } = RoutineLastRunState.Never;
            public string LastRunDetail { get; set; } = string.Empty;
            public string? LastRunSkipCode { get; set; }
        }

        internal static Func<int, CancellationToken, Task> RoutineReconnectPostAttemptDelayAsyncForTests { get; set; } = Task.Delay;
        internal static Func<bool, string?, decimal, string, bool>? ApplyRoutineAbsoluteVolumeOverrideForTests { get; set; }
        internal static Func<string, bool> RoutineClipboardTextWriter { get; set; } = TryWriteRoutineClipboardText;

        internal readonly record struct RoutineOverlayDisplay(string Header, string? OutputDeviceName, string? InputDeviceName);
        internal readonly record struct RemovedPerAppRoutingTarget(string NormalizedTriggerPath, bool ResetOutput, bool ResetInput);
        internal readonly record struct PerAppRoutingSelection(bool Output, bool Input);

        private readonly Dictionary<string, RoutineRuntimeState> _routineRuntimeStates = [with(StringComparer.OrdinalIgnoreCase)];
        private readonly Lock _routineRuntimeStateLock = new();
        private bool _isApplyingRoutines;

        public ObservableCollection<AudioRoutine> Routines { get; } = [];

        public ObservableCollection<AudioRoutine> SelectedRoutines { get; } = [];

        public ObservableCollection<CycleDevice> AvailableRoutineOutputDevices { get; } = [];

        public ObservableCollection<CycleDevice> AvailableRoutineInputDevices { get; } = [];

        private int _selectedRoutineIndex = -1;

        public int SelectedRoutineIndex
        {
            get => _selectedRoutineIndex;
            set
            {
                if (_selectedRoutineIndex == value)
                {
                    return;
                }

                _selectedRoutineIndex = value;
                OnPropertyChanged(nameof(SelectedRoutineIndex));
                OnPropertyChanged(nameof(SelectedRoutine));
                OnPropertyChanged(nameof(SelectedRoutineSchedulePreview));
                OnPropertyChanged(nameof(HasSelectedRoutine));
                OnPropertyChanged(nameof(HasSingleSelectedRoutine));
                OnPropertyChanged(nameof(HasNoSelectedRoutine));
                OnPropertyChanged(nameof(CanEditSelectedRoutine));
                UpdateRoutineLastRunRefreshTimerState("routine-selection");
            }
        }

        public AudioRoutine? SelectedRoutine =>
            SelectedRoutineIndex >= 0 && SelectedRoutineIndex < Routines.Count
                ? Routines[SelectedRoutineIndex]
                : null;

        public bool HasSelectedRoutine => SelectedRoutine != null;
        public string SelectedRoutineSchedulePreview => SelectedRoutine is { } routine
            ? RoutineScheduleCalculator.BuildPreview(routine, DateTime.UtcNow, AutomaticRoutinesPaused) : string.Empty;

        public bool HasSelectedRoutines => SelectedRoutines.Count > 0;

        public bool HasSingleSelectedRoutine => SelectedRoutines.Count == 1 && SelectedRoutine != null;

        public bool HasNoSelectedRoutine => HasRoutines && SelectedRoutine == null;

        public bool HasRoutines => Routines.Count > 0;

        public bool HasNoRoutines => Routines.Count == 0;

        public bool CanEditSelectedRoutine => HasSingleSelectedRoutine;

        public bool CanEnableSelectedRoutines => SelectedRoutines.Any(static routine => !routine.Enabled);

        public bool CanDisableSelectedRoutines => SelectedRoutines.Any(static routine => routine.Enabled);

        private bool _isSavingRoutines;

        public bool IsSavingRoutines
        {
            get => _isSavingRoutines;
            private set
            {
                if (_isSavingRoutines == value)
                {
                    return;
                }

                _isSavingRoutines = value;
                OnPropertyChanged(nameof(IsSavingRoutines));
            }
        }

        private bool _hasUnsavedRoutineChanges;

        public bool HasUnsavedRoutineChanges
        {
            get => _hasUnsavedRoutineChanges;
            private set
            {
                if (_hasUnsavedRoutineChanges == value)
                {
                    return;
                }

                _hasUnsavedRoutineChanges = value;
                OnPropertyChanged(nameof(HasUnsavedRoutineChanges));
            }
        }

        private void InitializeRoutineInfrastructure()
        {
            Routines.CollectionChanged += OnRoutinesCollectionChanged;
        }

        private void InitializeRoutineSelectionTracking()
        {
            SelectedRoutines.CollectionChanged += OnSelectedRoutinesCollectionChanged;
        }

        private void OnSelectedRoutinesCollectionChanged(object? sender, NotifyCollectionChangedEventArgs e)
        {
            OnPropertyChanged(nameof(HasSelectedRoutines));
            OnPropertyChanged(nameof(HasSingleSelectedRoutine));
            OnPropertyChanged(nameof(CanEditSelectedRoutine));
            OnPropertyChanged(nameof(CanEnableSelectedRoutines));
            OnPropertyChanged(nameof(CanDisableSelectedRoutines));
        }

        internal void RefreshRoutineDeviceOptions()
        {
            AppViewModelDeviceCycleHelper.SyncCycleDevices(AvailableRoutineOutputDevices, _outputDevices);
            AppViewModelDeviceCycleHelper.SyncCycleDevices(AvailableRoutineInputDevices, _inputDevices);
        }

        internal RoutineHotkeyRegistrationResult RegisterRoutineHotkeysFromSettings(Settings settings, string? context = null)
        {
            ArgumentNullException.ThrowIfNull(settings);

            var result = _hotkeyRegistrationCoordinator.RegisterRoutineHotkeys(settings.Routines.Items, OnRoutineTriggeredFromHotkey);
            _hotkeyRegistrationCoordinator.LogRoutineRegistrationResult(result, context);
            RefreshRoutineHotkeyWarningIndicators(result);
            return result;
        }

        internal void ApplyRoutinesFromSettings(IEnumerable<AudioRoutine>? routines)
        {
            List<AudioRoutine> incoming = routines?.OfType<AudioRoutine>().ToList() ?? [];
            if (!AreRoutineListsEquivalent(Routines, incoming))
            {
                List<AudioRoutine> replacements = CloneRoutines(incoming);
                string? selectedRoutineId = SelectedRoutine?.Id;
                _isApplyingRoutines = true;
                try
                {
                    DetachRoutinePropertyHandlers();
                    SelectedRoutines.Clear();
                    Routines.Clear();

                    foreach (AudioRoutine routine in replacements)
                    {
                        AttachRoutinePropertyHandler(routine);
                        Routines.Add(routine);
                    }
                }
                finally
                {
                    _isApplyingRoutines = false;
                }

                int newIndex = Routines.FindIndex(r => r.Id == selectedRoutineId);
                SelectedRoutineIndex = newIndex >= 0 ? newIndex : (Routines.Count > 0 ? 0 : -1);
            }
            else
            {
                _isApplyingRoutines = true;
                try
                {
                    for (int index = 0; index < Routines.Count; index++)
                    {
                        Routines[index].DisplayOrder = index + 1;
                        Routines[index].Hotkey = incoming[index].Hotkey;
                        Routines[index].RestorePreviousAudioOnDeactivate = incoming[index].RestorePreviousAudioOnDeactivate;
                    }
                }
                finally { _isApplyingRoutines = false; }
            }

            PruneStaleRoutineRuntimeStates();
            HasUnsavedRoutineChanges = false;

            OnPropertyChanged(nameof(HasRoutines));
            OnPropertyChanged(nameof(HasNoRoutines));
            OnPropertyChanged(nameof(HasNoSelectedRoutine));
            OnPropertyChanged(nameof(Routines));
            OnPropertyChanged(nameof(SelectedRoutine));
            RefreshHotkeyConflictIndicators();
            RefreshRoutineConflictIndicators();
            ApplyRoutineRuntimeStateToAllRoutines();
            RefreshRoutineLastRunStatusDisplays();
            UpdateRoutineLastRunRefreshTimerState("apply-routines");
            UpdateAutomaticRoutineTriggerStates();
        }

        internal IReadOnlyList<AppTrayMenuBuilder.TrayRoutine> GetTrayMenuRoutines()
        {
            var routines = GetCachedSettingsSnapshot()?.Routines.Items;
            if (routines == null) return [];
            return [.. routines.Where(static routine => routine is { Enabled: true, ShowInTrayMenu: true })
                .Select(static routine => new AppTrayMenuBuilder.TrayRoutine(routine.Id, routine.Name, routine.Hotkey))];
        }

        internal async Task RunRoutineFromTrayAsync(string routineId)
        {
            var persistedRoutines = GetCachedSettingsSnapshot()?.Routines.Items;
            if (persistedRoutines == null ||
                !AppViewModelTrayRoutineHelper.TryResolveTrayRoutine(routineId, persistedRoutines, out AudioRoutine? routine))
            {
                return;
            }

            await RunRoutineManuallyAsync(routine, "tray");
        }
        private void AttachRoutinePropertyHandler(AudioRoutine routine)
        {
            routine.PropertyChanged -= OnRoutinePropertyChanged;
            routine.PropertyChanged += OnRoutinePropertyChanged;
        }

        private void DetachRoutinePropertyHandlers()
        {
            foreach (AudioRoutine routine in Routines)
            {
                routine.PropertyChanged -= OnRoutinePropertyChanged;
            }
        }

        private void ReindexRoutines()
        {
            for (int index = 0; index < Routines.Count; index++)
            {
                Routines[index].DisplayOrder = index + 1;
            }
        }

        private AudioRoutine? OpenRoutineEditor(AudioRoutine? existingRoutine, Window? owner)
        {
            if (_isCleaningUp || IsRuntimeShutdownRequested) return null;
            RefreshRoutineDeviceOptions();

            Settings hotkeySnapshot = BuildCurrentHotkeySnapshot();
            Settings? persistedSettings = GetCachedSettingsSnapshot();
            hotkeySnapshot.Routines.Items = [];
            HashSet<string> reservedHotkeyKeys = BuildAssignedHotkeyKeySet(hotkeySnapshot);

            using var viewModel = new RoutineEditorViewModel(
                AvailableRoutineOutputDevices,
                AvailableRoutineInputDevices,
                existingRoutine,
                suggestedName: existingRoutine == null ? BuildNextRoutineName() : null,
                reservedHotkeyKeys: reservedHotkeyKeys,
                scheduleTimeZoneId: persistedSettings?.Routines.DefaultTimeZoneId,
                preloadNetworks: true,
                otherRoutines: Routines,
                captureCurrentAudioSetup: CaptureCurrentAudioSetupSnapshot);
            if (existingRoutine != null)
                viewModel.EditorHotkey.AcknowledgeSavedBinding(persistedSettings?.Routines.Items
                    .FirstOrDefault(routine => string.Equals(routine.Id, existingRoutine.Id, StringComparison.OrdinalIgnoreCase))?.Hotkey);
            var window = new RoutineEditorWindow(
                viewModel,
                dialogService: _dialogs,
                checkRoutine: CheckRoutineDraftAsync,
                testRoutine: TestRoutineDraftAsync);

            bool? result = DialogWindowHelper.ShowOwnedDialog(window, owner ?? Application.Current?.MainWindow);
            if (result != true || window.ResultRoutine is not { } edited || _isCleaningUp || IsRuntimeShutdownRequested
                || (existingRoutine != null && !Routines.Contains(existingRoutine))) return null;
            AudioPilot.Services.Routines.RoutineHotkeyGroups.UpdateMemberHotkeys(edited, Routines);
            return edited;
        }

        internal RoutineAudioSetupSnapshot? CaptureCurrentAudioSetupSnapshot()
        {
            if (_isCleaningUp || IsRuntimeShutdownRequested) return null;
            try
            {
                string? outId = null, outName = null, outStableId = null;
                string? inId = null, inName = null, inStableId = null;
                string? commsOutId = null, commsOutName = null, commsOutStableId = null;
                string? commsInId = null, commsInName = null, commsInStableId = null;
                decimal? masterVol = null, micVol = null;
                RoutineMuteAction outMute = RoutineMuteAction.Unchanged, inMute = RoutineMuteAction.Unchanged;

                using (var output = _audio.GetDefaultPlaybackDevice(NAudio.CoreAudioApi.Role.Multimedia))
                {
                    if (output != null)
                    {
                        outId = output.ID;
                        outName = output.FriendlyName;
                        outStableId = AvailableRoutineOutputDevices.FirstOrDefault(d => string.Equals(d.Id, outId, StringComparison.OrdinalIgnoreCase))?.StableId;
                        try
                        {
                            masterVol = Math.Round((decimal)(output.AudioEndpointVolume.MasterVolumeLevelScalar * 100f), 0);
                            outMute = output.AudioEndpointVolume.Mute ? RoutineMuteAction.Mute : RoutineMuteAction.Unmute;
                        }
                        catch { }
                    }
                }

                using (var input = _audio.GetDefaultRecordingDevice(NAudio.CoreAudioApi.Role.Multimedia))
                {
                    if (input != null)
                    {
                        inId = input.ID;
                        inName = input.FriendlyName;
                        inStableId = AvailableRoutineInputDevices.FirstOrDefault(d => string.Equals(d.Id, inId, StringComparison.OrdinalIgnoreCase))?.StableId;
                        try
                        {
                            micVol = Math.Round((decimal)(input.AudioEndpointVolume.MasterVolumeLevelScalar * 100f), 0);
                            inMute = input.AudioEndpointVolume.Mute ? RoutineMuteAction.Mute : RoutineMuteAction.Unmute;
                        }
                        catch { }
                    }
                }

                using (var commsOut = _audio.GetDefaultPlaybackDevice(NAudio.CoreAudioApi.Role.Communications))
                {
                    if (commsOut != null)
                    {
                        commsOutId = commsOut.ID;
                        commsOutName = commsOut.FriendlyName;
                        commsOutStableId = AvailableRoutineOutputDevices.FirstOrDefault(d => string.Equals(d.Id, commsOutId, StringComparison.OrdinalIgnoreCase))?.StableId;
                    }
                }

                using (var commsIn = _audio.GetDefaultRecordingDevice(NAudio.CoreAudioApi.Role.Communications))
                {
                    if (commsIn != null)
                    {
                        commsInId = commsIn.ID;
                        commsInName = commsIn.FriendlyName;
                        commsInStableId = AvailableRoutineInputDevices.FirstOrDefault(d => string.Equals(d.Id, commsInId, StringComparison.OrdinalIgnoreCase))?.StableId;
                    }
                }

                return new RoutineAudioSetupSnapshot(
                    outId, outName, outStableId,
                    inId, inName, inStableId,
                    commsOutId, commsOutName, commsOutStableId,
                    commsInId, commsInName, commsInStableId,
                    masterVol, micVol, outMute, inMute);
            }
            catch
            {
                return null;
            }
        }

        internal async Task<RoutineExecutionResult> TestRoutineDraftAsync(AudioRoutine routine, CancellationToken token)
        {
            if (IsRuntimeShutdownRequested || _isCleaningUp || IsUpdateAdmissionBlocked)
            {
                throw new OperationCanceledException(ShutdownToken);
            }

            AudioRoutine snapshot = routine.Clone();
            snapshot.Enabled = true;
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, ShutdownToken);
            return await ExecuteRoutineAsync(snapshot, showOverlay: true, executionSource: "manual", isTestRun: true, cancellationToken: linked.Token);
        }

        internal async Task<Services.Routines.RoutineReadinessResult> CheckRoutineDraftAsync(AudioRoutine routine, CancellationToken token)
        {
            if (IsRuntimeShutdownRequested || _isCleaningUp) throw new OperationCanceledException(ShutdownToken);

            using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, ShutdownToken);
            var service = new Services.Routines.RoutineReadinessService(
                AudioPilot.Services.Routines.RoutineReadOperations.Create(_audio, _logger, _routineRuntime.ProcessSnapshots) with
                {
                    GetMuteBlockReason = GetRoutineMuteBlockReason,
                    GetListenMonitorOutput = GetConfiguredListenMonitorOutputForReadiness,
                },
                _routineRuntime.ProcessSnapshots);
            var completion = new TaskCompletionSource<Services.Routines.RoutineReadinessResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            _ = completion.Task.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            CancellationToken requestToken = linked.Token;
            if (!_routineRuntime.QueueWork(async _ =>
            {
                try { completion.TrySetResult(await service.CheckAsync(routine, requestToken)); }
                catch (OperationCanceledException) { completion.TrySetCanceled(requestToken); }
                catch (Exception ex) { completion.TrySetException(ex); }
            }, "routine-readiness-ui", onDiscarded: () => completion.TrySetCanceled(requestToken))) throw new OperationCanceledException(requestToken);
            return await completion.Task.WaitAsync(requestToken);
        }

        private CycleDevice? GetConfiguredListenMonitorOutputForReadiness()
        {
            var listen = (CurrentSettings ?? _settings.LoadSettingsReadOnly()).Hotkeys.Listen;
            if (listen == null || (string.IsNullOrWhiteSpace(listen.MonitorOutputDeviceId) && string.IsNullOrWhiteSpace(listen.MonitorOutputDeviceName) && string.IsNullOrEmpty(listen.MonitorOutputDeviceStableId)))
            {
                return null;
            }

            return new CycleDevice
            {
                Id = listen.MonitorOutputDeviceId ?? string.Empty,
                Name = listen.MonitorOutputDeviceName ?? string.Empty,
                StableId = listen.MonitorOutputDeviceStableId,
            };
        }

        private string BuildNextRoutineName()
        {
            var usedNames = new HashSet<string>(Routines.Select(routine => routine.Name), StringComparer.OrdinalIgnoreCase);

            for (int index = 1; index <= Routines.Count + 1; index++)
            {
                string candidate = $"Routine {index}";
                if (!usedNames.Contains(candidate))
                {
                    return candidate;
                }
            }

            return $"Routine {Routines.Count + 1}";
        }

        private static string FormatRoutineClipboardValue(string? value, string fallback)
        {
            return string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
        }

        private static string BuildDuplicateRoutineNameCandidate(string? baseName, int? suffixNumber)
        {
            string suffix = suffixNumber.HasValue
                ? $" (Copy {suffixNumber.Value})"
                : " (Copy)";
            int maxBaseLength = Math.Max(0, AudioRoutine.MaxNameLength - suffix.Length);
            string normalizedBaseName = string.IsNullOrWhiteSpace(baseName)
                ? string.Empty
                : baseName.Trim();

            if (normalizedBaseName.Length > maxBaseLength)
            {
                normalizedBaseName = normalizedBaseName[..maxBaseLength].TrimEnd();
            }

            if (normalizedBaseName.Length == 0)
            {
                normalizedBaseName = "Routine";
                if (normalizedBaseName.Length > maxBaseLength)
                {
                    normalizedBaseName = normalizedBaseName[..maxBaseLength].TrimEnd();
                }
            }

            return $"{normalizedBaseName}{suffix}";
        }

        private static bool TryWriteRoutineClipboardText(string text)
        {
            try
            {
                Clipboard.SetText(text);
                return true;
            }
            catch
            {
                return false;
            }
        }

        internal static bool AreRoutineListsEquivalent(IEnumerable<AudioRoutine>? left, IEnumerable<AudioRoutine>? right)
        {
            if (left is null or IReadOnlyCollection<AudioRoutine> { Count: 0 }
                && right is null or IReadOnlyCollection<AudioRoutine> { Count: 0 }) return true;
            using var leftItems = (left ?? []).Where(static routine => routine != null).GetEnumerator();
            using var rightItems = (right ?? []).Where(static routine => routine != null).GetEnumerator();
            while (leftItems.MoveNext())
            {
                if (!rightItems.MoveNext()) return false;
                AudioRoutine leftRoutine = leftItems.Current;
                AudioRoutine rightRoutine = rightItems.Current;
                if (!string.Equals(leftRoutine.Id, rightRoutine.Id, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(leftRoutine.Name, rightRoutine.Name, StringComparison.Ordinal) ||
                    leftRoutine.Enabled != rightRoutine.Enabled ||
                    !string.Equals(leftRoutine.OutputDeviceId, rightRoutine.OutputDeviceId, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(leftRoutine.OutputDeviceStableId, rightRoutine.OutputDeviceStableId, StringComparison.Ordinal) ||
                    !string.Equals(leftRoutine.OutputDeviceName, rightRoutine.OutputDeviceName, StringComparison.Ordinal) ||
                    !string.Equals(leftRoutine.InputDeviceId, rightRoutine.InputDeviceId, StringComparison.OrdinalIgnoreCase) ||
                    !string.Equals(leftRoutine.InputDeviceStableId, rightRoutine.InputDeviceStableId, StringComparison.Ordinal) ||
                    !string.Equals(leftRoutine.InputDeviceName, rightRoutine.InputDeviceName, StringComparison.Ordinal) ||
                    leftRoutine.MasterVolumePercent != rightRoutine.MasterVolumePercent ||
                    leftRoutine.MicVolumePercent != rightRoutine.MicVolumePercent ||
                    leftRoutine.AppVolumePercent != rightRoutine.AppVolumePercent ||
                    leftRoutine.AppMuteAction != rightRoutine.AppMuteAction ||
                    leftRoutine.CommunicationsOutput != rightRoutine.CommunicationsOutput || leftRoutine.CommunicationsInput != rightRoutine.CommunicationsInput ||
                    leftRoutine.OutputMuteAction != rightRoutine.OutputMuteAction || leftRoutine.InputMuteAction != rightRoutine.InputMuteAction ||
                    leftRoutine.InputMonitoringAction != rightRoutine.InputMonitoringAction ||
                    !AreHotkeyStringsEquivalent(leftRoutine.Hotkey, rightRoutine.Hotkey) ||
                    !string.Equals(leftRoutine.HotkeyCycleGroup, rightRoutine.HotkeyCycleGroup, StringComparison.Ordinal) ||
                    leftRoutine.TriggerDelaySeconds != rightRoutine.TriggerDelaySeconds ||
                    leftRoutine.TriggerFingerprint != rightRoutine.TriggerFingerprint ||
                    leftRoutine.Conditions != rightRoutine.Conditions ||
                    !ArePrimaryRoutineTriggersEquivalent(leftRoutine.Triggers.FirstOrDefault(), rightRoutine.Triggers.FirstOrDefault()) ||
                    leftRoutine.RouteToApplication != rightRoutine.RouteToApplication ||
                    !string.Equals(leftRoutine.TargetAppPath, rightRoutine.TargetAppPath, StringComparison.OrdinalIgnoreCase) ||
                    leftRoutine.ShowInTrayMenu != rightRoutine.ShowInTrayMenu ||
                    leftRoutine.PlaySoundAfterApplying != rightRoutine.PlaySoundAfterApplying ||
                    (leftRoutine.RestorePreviousAudioOnDeactivate && leftRoutine.HasStatefulTriggers) != (rightRoutine.RestorePreviousAudioOnDeactivate && rightRoutine.HasStatefulTriggers))
                {
                    return false;
                }
            }

            return !rightItems.MoveNext();
        }

        private static bool ArePrimaryRoutineTriggersEquivalent(RoutineTrigger? left, RoutineTrigger? right)
        {
            if (left == null && right == null) return true;
            return (left?.Kind ?? RoutineTriggerKind.Hotkey) == (right?.Kind ?? RoutineTriggerKind.Hotkey)
                && left?.Device == right?.Device
                && (left?.DeviceTransition ?? default) == (right?.DeviceTransition ?? default)
                && string.Equals(left == null ? string.Empty : left.AppPath, right == null ? string.Empty : right.AppPath, StringComparison.OrdinalIgnoreCase)
                && (left?.ApplicationMode ?? default) == (right?.ApplicationMode ?? default)
                && string.Equals(left == null ? string.Empty : left.TitlePattern, right == null ? string.Empty : right.TitlePattern, StringComparison.Ordinal)
                && (left?.TitleMatchMode ?? ApplicationTriggerTitleMatchMode.Contains) == (right?.TitleMatchMode ?? ApplicationTriggerTitleMatchMode.Contains)
                && (left?.Time ?? new TimeOnly(12, 0)) == (right?.Time ?? new TimeOnly(12, 0))
                && (left?.Days is { } days ? days.SetEquals(right?.Days ?? []) : right?.Days is not { Count: > 0 })
                && string.Equals(left == null ? TimeZoneInfo.Local.Id : left.TimeZoneId, right == null ? TimeZoneInfo.Local.Id : right.TimeZoneId, StringComparison.OrdinalIgnoreCase)
                && (left?.NotifyBeforeRun ?? false) == (right?.NotifyBeforeRun ?? false)
                && string.Equals(left == null ? string.Empty : left.NetworkName, right == null ? string.Empty : right.NetworkName, StringComparison.Ordinal)
                && (left?.NetworkDirection ?? default) == (right?.NetworkDirection ?? default);
        }
    }
}
