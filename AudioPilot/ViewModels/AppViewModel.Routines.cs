using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.Windows;
using AudioPilot.Coordinators;
using AudioPilot.Localization;
using AudioPilot.Models;

namespace AudioPilot.ViewModels
{
    internal sealed class RoutineDeviceOptions : SnapshotCollection<CycleDevice>
    {
        internal bool IsComplete { get; private set; } = true;

        internal void Refresh(IReadOnlyList<CycleDevice> inventory)
        {
            bool wasComplete = IsComplete;
            IsComplete = inventory is not AudioDeviceInventory { IsComplete: false };
            // The same visible rows can become safe to match after a successful retry.
            if (!AppViewModelDeviceCycleHelper.SyncCycleDevices(this, inventory) && wasComplete != IsComplete)
                OnCollectionChanged(new(NotifyCollectionChangedAction.Reset));
        }
    }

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

        private readonly RoutineDeviceOptions _availableRoutineOutputDevices = [];
        public ObservableCollection<CycleDevice> AvailableRoutineOutputDevices => _availableRoutineOutputDevices;

        private readonly RoutineDeviceOptions _availableRoutineInputDevices = [];
        public ObservableCollection<CycleDevice> AvailableRoutineInputDevices => _availableRoutineInputDevices;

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
                if (_routineHistoryExpanded) OnPropertyChanged(nameof(SelectedRoutineHistory));
                OnPropertyChanged(nameof(SelectedRoutineSchedulePreview));
                OnPropertyChanged(nameof(HasSelectedRoutine));
                OnPropertyChanged(nameof(HasSingleSelectedRoutine));
                OnPropertyChanged(nameof(ShowSingleRoutineDetails));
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
        public Func<LocalizationService, string> SelectedRoutineSchedulePreview => SelectedRoutine is { } routine
            ? RoutineScheduleCalculator.PreviewPresentation(routine, DateTime.UtcNow, AutomaticRoutinesPaused)
            : static _ => string.Empty;

        private string _windowsTimeZoneDisplayName = TimeZoneInfo.Local.DisplayName;
        public Func<LocalizationService, string> WindowsTimeZonePresentation =>
            localization => localization.FormatTimeZoneName(_windowsTimeZoneDisplayName);

        internal void RefreshScheduleClock(string windowsTimeZoneDisplayName, bool afterWake)
        {
            // Wake recovery requests the check once the audio devices have settled.
            if (!afterWake) _routineRuntime.RequestScheduleCheck();
            if (_windowsTimeZoneDisplayName != windowsTimeZoneDisplayName)
            {
                _windowsTimeZoneDisplayName = windowsTimeZoneDisplayName;
                OnPropertyChanged(nameof(WindowsTimeZonePresentation));
            }
            OnPropertyChanged(nameof(SelectedRoutineSchedulePreview));
        }

        public bool HasSelectedRoutines => SelectedRoutines.Count > 0;

        public bool HasSingleSelectedRoutine => SelectedRoutines.Count == 1 && SelectedRoutine != null;

        public bool HasMultipleSelectedRoutines => SelectedRoutines.Count > 1;

        public bool ShowSingleRoutineDetails => SelectedRoutine != null && !HasMultipleSelectedRoutines;

        public int SelectedRoutineCount => SelectedRoutines.Count;

        public bool HasNoSelectedRoutine => HasRoutines && SelectedRoutine == null && !HasMultipleSelectedRoutines;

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
            OnPropertyChanged(nameof(HasMultipleSelectedRoutines));
            OnPropertyChanged(nameof(ShowSingleRoutineDetails));
            OnPropertyChanged(nameof(HasNoSelectedRoutine));
            OnPropertyChanged(nameof(SelectedRoutineCount));
            OnPropertyChanged(nameof(CanEditSelectedRoutine));
            OnPropertyChanged(nameof(CanEnableSelectedRoutines));
            OnPropertyChanged(nameof(CanDisableSelectedRoutines));
        }

        internal void RefreshRoutineDeviceOptions()
        {
            _availableRoutineOutputDevices.Refresh(OutputInventory);
            _availableRoutineInputDevices.Refresh(InputInventory);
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
            if (_routineHistoryExpanded) OnPropertyChanged(nameof(SelectedRoutineHistory));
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
                // A tray click runs this exact routine. A shared shortcut cycles the whole group.
                .Select(static routine => new AppTrayMenuBuilder.TrayRoutine(routine.Id, routine.Name,
                    string.IsNullOrWhiteSpace(routine.HotkeyCycleGroup) ? routine.Hotkey : string.Empty))];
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

        private AudioRoutine? OpenRoutineEditor(AudioRoutine? existingRoutine, Window? owner, AudioRoutine? draft = null,
            MixerAppAction? action = null, bool input = false)
        {
            if (_isCleaningUp || IsRuntimeShutdownRequested) return null;
            RefreshRoutineDeviceOptions();

            // A confirmed repair starts from a disabled copy. Reset inside the
            // editor must return to this safe baseline, never the active original.
            var originalConditions = existingRoutine?.Conditions;
            bool repairConditions = originalConditions?.RequiresRepair == true;
            AudioRoutine? baseline = existingRoutine;
            if (repairConditions)
            {
                baseline = existingRoutine!.Clone();
                baseline.Conditions = new();
                baseline.Enabled = false;
            }

            Settings hotkeySnapshot = BuildCurrentHotkeySnapshot();
            Settings? persistedSettings = GetCachedSettingsSnapshot();
            hotkeySnapshot.Routines.Items = [];
            HashSet<string> reservedHotkeyKeys = BuildAssignedHotkeyKeySet(hotkeySnapshot);
            List<MidiContinuousControl> reservedMidiVolumeControls = SettingsEditorViewModel.BuildAssignedMidiVolumeCcControls(hotkeySnapshot);

            using var viewModel = new RoutineEditorViewModel(
                AvailableRoutineOutputDevices,
                AvailableRoutineInputDevices,
                baseline,
                suggestedName: existingRoutine == null ? BuildNextRoutineName() : null,
                reservedHotkeyKeys: reservedHotkeyKeys,
                scheduleTimeZoneId: persistedSettings?.Routines.DefaultTimeZoneId,
                otherRoutines: Routines,
                captureCurrentAudioSetup: CaptureCurrentAudioSetupSnapshot,
                captureCurrentAudioSetupAsync: CaptureCurrentAudioSetupSnapshotAsync,
                reservedMidiVolumeControls: reservedMidiVolumeControls);
            if (repairConditions) viewModel.SelectedSection = RoutineEditorSection.Conditions;
            if (existingRoutine == null && draft != null) viewModel.ApplyReviewedPreset(draft);
            if (action == MixerAppAction.Lower && viewModel.TriggerEntries.Count == 1)
            {
                viewModel.SelectedSection = RoutineEditorSection.Triggers;
                viewModel.EditAutomaticTrigger(viewModel.TriggerEntries[0]);
            }
            if (existingRoutine != null)
                viewModel.EditorHotkey.AcknowledgeSavedBinding(persistedSettings?.Routines.Items
                    .FirstOrDefault(routine => string.Equals(routine.Id, existingRoutine.Id, StringComparison.OrdinalIgnoreCase))?.Hotkey);
            AudioRoutine? edited = PresentRoutineEditorForTests is { } present
                ? present(viewModel)
                : ShowRoutineEditor(viewModel, owner, action == MixerAppAction.Route ? input : null);
            if (edited == null || _isCleaningUp || IsRuntimeShutdownRequested
                || (existingRoutine != null && !Routines.Contains(existingRoutine))
                || (repairConditions && !ReferenceEquals(originalConditions, existingRoutine!.Conditions))) return null;
            AudioPilot.Services.Routines.RoutineHotkeyGroups.UpdateMemberHotkeys(edited, Routines);
            return edited;
        }

        private AudioRoutine? ShowRoutineEditor(RoutineEditorViewModel viewModel, Window? owner, bool? focusInput = null)
        {
            var window = new RoutineEditorWindow(
                viewModel,
                dialogService: _dialogs,
                checkRoutine: CheckRoutineDraftAsync,
                testRoutine: TestRoutineDraftAsync,
                reviewPreset: viewModel.IsEditingExistingRoutine ? null : (editor, action) => OpenPresetAsync(editor, action));

            if (focusInput is bool input)
                window.Loaded += (_, _) => (input ? window.InputDeviceBox : window.OutputDeviceBox).Focus();
            bool? result = DialogWindowHelper.ShowOwnedDialog(window, owner ?? Application.Current?.MainWindow);
            return result == true ? window.ResultRoutine : null;
        }

        internal RoutineAudioSetupSnapshot? CaptureCurrentAudioSetupSnapshot()
        {
            if (_isCleaningUp || IsRuntimeShutdownRequested) return null;
            (Dictionary<string, string?> outputStableIds, Dictionary<string, string?> inputStableIds) = SnapshotRoutineDeviceStableIds();
            return CaptureCurrentAudioSetupSnapshotCore(outputStableIds, inputStableIds);
        }

        internal async Task<RoutineAudioSetupSnapshot?> CaptureCurrentAudioSetupSnapshotAsync(CancellationToken cancellationToken = default)
        {
            if (_isCleaningUp || IsRuntimeShutdownRequested) return null;
            (Dictionary<string, string?> outputStableIds, Dictionary<string, string?> inputStableIds) = SnapshotRoutineDeviceStableIds();
            try
            {
                using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ShutdownToken);
                return await ComThreadingHelper.RunOnCoreAudioThreadAsync(
                    () => CaptureCurrentAudioSetupSnapshotCore(outputStableIds, inputStableIds),
                    linked.Token).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                return null;
            }
            catch (Exception ex)
            {
                _logger.Debug("AppViewModel", () => $"routine-setup-snapshot-failed | error={ex.GetType().Name}", nameof(CaptureCurrentAudioSetupSnapshotAsync));
                return null;
            }
        }

        private (Dictionary<string, string?> OutputStableIds, Dictionary<string, string?> InputStableIds) SnapshotRoutineDeviceStableIds()
        {
            Dictionary<string, string?> outputStableIds = [with(StringComparer.OrdinalIgnoreCase)];
            foreach (CycleDevice device in AvailableRoutineOutputDevices)
            {
                if (!string.IsNullOrWhiteSpace(device.Id))
                {
                    outputStableIds.TryAdd(device.Id, device.StableId);
                }
            }

            Dictionary<string, string?> inputStableIds = [with(StringComparer.OrdinalIgnoreCase)];
            foreach (CycleDevice device in AvailableRoutineInputDevices)
            {
                if (!string.IsNullOrWhiteSpace(device.Id))
                {
                    inputStableIds.TryAdd(device.Id, device.StableId);
                }
            }

            return (outputStableIds, inputStableIds);
        }

        private RoutineAudioSetupSnapshot? CaptureCurrentAudioSetupSnapshotCore(
            Dictionary<string, string?> outputStableIds,
            Dictionary<string, string?> inputStableIds)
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

                using (var output = _audio.TryGetDefaultPlaybackDevice(NAudio.CoreAudioApi.Role.Multimedia))
                {
                    if (output != null)
                    {
                        outId = output.ID;
                        outName = output.FriendlyName;
                        outputStableIds.TryGetValue(outId, out outStableId);
                        try
                        {
                            masterVol = Math.Round((decimal)(output.AudioEndpointVolume.MasterVolumeLevelScalar * 100f), 0);
                            outMute = output.AudioEndpointVolume.Mute ? RoutineMuteAction.Mute : RoutineMuteAction.Unmute;
                        }
                        catch (Exception ex)
                        {
                            _logger.Debug("AppViewModel", () => $"routine-setup-snapshot-output-level-failed | error={ex.GetType().Name}", nameof(CaptureCurrentAudioSetupSnapshotCore));
                        }
                    }
                }

                using (var input = _audio.GetDefaultRecordingDevice(NAudio.CoreAudioApi.Role.Multimedia))
                {
                    if (input != null)
                    {
                        inId = input.ID;
                        inName = input.FriendlyName;
                        inputStableIds.TryGetValue(inId, out inStableId);
                        try
                        {
                            micVol = Math.Round((decimal)(input.AudioEndpointVolume.MasterVolumeLevelScalar * 100f), 0);
                            inMute = input.AudioEndpointVolume.Mute ? RoutineMuteAction.Mute : RoutineMuteAction.Unmute;
                        }
                        catch (Exception ex)
                        {
                            _logger.Debug("AppViewModel", () => $"routine-setup-snapshot-input-level-failed | error={ex.GetType().Name}", nameof(CaptureCurrentAudioSetupSnapshotCore));
                        }
                    }
                }

                using (var commsOut = _audio.TryGetDefaultPlaybackDevice(NAudio.CoreAudioApi.Role.Communications))
                {
                    if (commsOut != null)
                    {
                        commsOutId = commsOut.ID;
                        commsOutName = commsOut.FriendlyName;
                        outputStableIds.TryGetValue(commsOutId, out commsOutStableId);
                    }
                }

                using (var commsIn = _audio.GetDefaultRecordingDevice(NAudio.CoreAudioApi.Role.Communications))
                {
                    if (commsIn != null)
                    {
                        commsInId = commsIn.ID;
                        commsInName = commsIn.FriendlyName;
                        inputStableIds.TryGetValue(commsInId, out commsInStableId);
                    }
                }

                return new RoutineAudioSetupSnapshot(
                    outId, outName, outStableId,
                    inId, inName, inStableId,
                    commsOutId, commsOutName, commsOutStableId,
                    commsInId, commsInName, commsInStableId,
                    masterVol, micVol, outMute, inMute);
            }
            catch (Exception ex)
            {
                _logger.Debug("AppViewModel", () => $"routine-setup-snapshot-core-failed | error={ex.GetType().Name}", nameof(CaptureCurrentAudioSetupSnapshotCore));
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

        private CycleDevice? GetConfiguredListenMonitorOutputForReadiness() =>
            Services.Routines.RoutineReadOperations.GetConfiguredListenMonitorOutput(CurrentSettings ?? _settings.LoadSettingsReadOnly());

        internal string BuildNextRoutineName()
        {
            var usedNames = new HashSet<string>(Routines.Select(routine => routine.Name), StringComparer.OrdinalIgnoreCase);

            for (int index = 1; index <= Routines.Count + 1; index++)
            {
                string candidate = Localization.FormatKey("Routine_Number", index);
                if (!usedNames.Contains(candidate))
                {
                    return candidate;
                }
            }

            return Localization.FormatKey("Routine_Number", Routines.Count + 1);
        }

        private static string FormatRoutineClipboardValue(string? value, string fallback)
        {
            return string.IsNullOrWhiteSpace(value) ? fallback : value.Trim();
        }

        private static string BuildDuplicateRoutineNameCandidate(string? baseName, int? suffixNumber, LocalizationService language)
        {
            string suffix = suffixNumber.HasValue
                ? language.FormatKey("Routine_CopyNumberSuffix", suffixNumber.Value)
                : language["Routine_CopySuffix"];
            int maxBaseLength = Math.Max(0, AudioRoutine.MaxNameLength - suffix.Length);
            string normalizedBaseName = TextElementLimit.Truncate(baseName?.Trim() ?? string.Empty, maxBaseLength).TrimEnd();
            if (normalizedBaseName.Length == 0)
            {
                normalizedBaseName = TextElementLimit.Truncate(language["Routine_DefaultName"], maxBaseLength).TrimEnd();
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
                    leftRoutine.OutputVolumePercent != rightRoutine.OutputVolumePercent ||
                    leftRoutine.OutputVolumeLowerOnly != rightRoutine.OutputVolumeLowerOnly ||
                    leftRoutine.AppVolumeLowerOnly != rightRoutine.AppVolumeLowerOnly ||
                    leftRoutine.InputVolumePercent != rightRoutine.InputVolumePercent ||
                    leftRoutine.AppVolumePercent != rightRoutine.AppVolumePercent ||
                    leftRoutine.AppMuteAction != rightRoutine.AppMuteAction ||
                    !AreAppAudioRuleListsEquivalent(leftRoutine.AppAudioRules, rightRoutine.AppAudioRules) ||
                    leftRoutine.CommunicationsOutput != rightRoutine.CommunicationsOutput || leftRoutine.CommunicationsInput != rightRoutine.CommunicationsInput ||
                    leftRoutine.OutputMuteAction != rightRoutine.OutputMuteAction || leftRoutine.InputMuteAction != rightRoutine.InputMuteAction ||
                    leftRoutine.InputMonitoringAction != rightRoutine.InputMonitoringAction ||
                    !AreHotkeyStringsEquivalent(leftRoutine.Hotkey, rightRoutine.Hotkey) ||
                    !string.Equals(leftRoutine.HotkeyCycleGroup, rightRoutine.HotkeyCycleGroup, StringComparison.Ordinal) ||
                    leftRoutine.TriggerDelaySeconds != rightRoutine.TriggerDelaySeconds ||
                    leftRoutine.Conditions != rightRoutine.Conditions ||
                    !AreRoutineTriggersEquivalent(leftRoutine.Triggers, rightRoutine.Triggers) ||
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

        private static bool AreAppAudioRuleListsEquivalent(List<RoutineAppAudioRule>? left, List<RoutineAppAudioRule>? right)
        {
            int leftCount = left?.Count ?? 0;
            int rightCount = right?.Count ?? 0;
            if (leftCount != rightCount) return false;
            for (int i = 0; i < leftCount; i++)
            {
                if (!(left![i]?.ValueEquals(right![i]) ?? right![i] == null))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool AreRoutineTriggersEquivalent(List<RoutineTrigger> left, List<RoutineTrigger> right)
        {
            if (left.Count != right.Count) return false;
            for (int i = 0; i < left.Count; i++)
            {
                RoutineTrigger a = left[i], b = right[i];
                if (ReferenceEquals(a, b)) continue;
                if (a == null || b == null || a.Id != b.Id || a.Kind != b.Kind ||
                    a.Device != b.Device || a.DeviceTransition != b.DeviceTransition ||
                    !string.Equals(a.AppPath, b.AppPath, StringComparison.OrdinalIgnoreCase) ||
                    a.PlaybackSignal != b.PlaybackSignal || a.Speech != b.Speech ||
                    a.ApplicationMode != b.ApplicationMode || a.TitlePattern != b.TitlePattern ||
                    a.TitleMatchMode != b.TitleMatchMode || a.Time != b.Time ||
                    !string.Equals(a.TimeZoneId, b.TimeZoneId, StringComparison.OrdinalIgnoreCase) ||
                    a.NotifyBeforeRun != b.NotifyBeforeRun || a.NetworkName != b.NetworkName ||
                    a.NetworkDirection != b.NetworkDirection ||
                    (a.Days?.Count ?? 0) != (b.Days?.Count ?? 0) ||
                    (a.Days is { Count: > 0 } && !a.Days.SetEquals(b.Days!))) return false;
            }
            return true;
        }
    }
}
