using System.IO;
using System.Windows.Threading;
using AudioPilot.Constants;
using AudioPilot.Coordinators;
using AudioPilot.Localization;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Audio.Testing;
using AudioPilot.Services.Diagnostics;
using AudioPilot.Services.Routines;

namespace AudioPilot.ViewModels
{
    public partial class AppViewModel
    {
        internal AppViewModel(
            SettingsService settings,
            StartupService startup,
            AudioDeviceService audio,
            HotkeyService hotkeys,
            AppAudioCommandCoordinator audioCommandCoordinator,
            AppSwitchCommandCoordinator switchCoordinator,
            AppShellService shell,
            Func<MixerViewModel> mixerFactory,
            Func<MixerViewModel> inputMixerFactory,
            OverlayService overlay,
            Dispatcher dispatcher,
            BluetoothReconnectCoordinator? routineBluetoothReconnectCoordinator = null,
            IProcessLifecycleMonitor? processLifecycleMonitor = null,
            ISteamBigPictureSignalMonitor? steamBigPictureSignalMonitor = null,
            Logger? logger = null,
            ExecutionHistoryService? executionHistory = null,
            IRoutineProcessSnapshotProvider? routineProcessSnapshotProvider = null,
            DeviceCacheHelper? deviceCache = null,
            IAudioEndpointTestService? audioEndpointTestService = null,
            IAppDialogService? dialogService = null,
            TimeProvider? settingsFeedbackTimeProvider = null,
            LocalizationService? localizationService = null,
            TimeProvider? autoSaveTimeProvider = null,
            Func<BluetoothReconnectCoordinator>? routineBluetoothReconnectCoordinatorFactory = null)
        {
            _logger = logger ?? Logger.Instance;
            _localization = localizationService ?? AudioPilot.Localization.LocalizationService.Default;
            _settingsFeedbackTimeProvider = settingsFeedbackTimeProvider ?? TimeProvider.System;
            _autoSaveTimeProvider = autoSaveTimeProvider ?? TimeProvider.System;
            _isInitializing = true;
            _settings = settings;
            _startup = startup;
            _audio = audio;
            _hotkeys = hotkeys;
            _shell = shell;
            _mixerFactory = mixerFactory;
            _inputMixerFactory = inputMixerFactory;
            _overlay = overlay;
            _dispatcher = dispatcher;
            _sessionProjections = new(dispatcher, _logger, (mode, instance, volume, muted) =>
                TryGetMixer(mode)?.ApplySessionStateFromSystem(instance, volume, muted));
            Updates = new UpdateCheckViewModel(dispatcher, _logger,
                notifyUpdate: new Services.Updates.UpdateNotificationService(_logger, shell.NotifyUpdateAvailableAsync).NotifyAsync);
            _deviceCache = deviceCache ?? DeviceCacheHelper.Instance;
            _audioCommandCoordinator = audioCommandCoordinator;
            _hotkeyRegistrationCoordinator = new AppHotkeyRegistrationCoordinator(_hotkeys, _logger, ChangeSpecificAppAudioFromHotkey);
            _switchCoordinator = switchCoordinator;

            _dialogs = dialogService ?? new AppDialogService(_logger);
            _backgroundWorkHelper = new BackgroundWorkQueue(_logger, () => _isCleaningUp || IsRuntimeShutdownRequested);
            _deviceReferenceGeneration = new DeviceReferenceGenerationCoordinator(
                work => RunBackgroundWork(work, nameof(GenerateDeviceReferenceFile), coalescingKey: nameof(GenerateDeviceReferenceFile)),
                token => ComThreadingHelper.RunOnCoreAudioThreadAsync(GetActiveDeviceInfoSnapshot, token),
                () => CurrentSettings?.Diagnostics.DeviceReferenceFileMode ?? DeviceReferenceFileMode.Off,
                (outputs, inputs, hashed) => _settings.GenerateDeviceReferenceFile(outputs, inputs, hashed),
                _settingsWriteSemaphore, () => _isCleaningUp,
                deleteReference: () => _settings.DeleteDeviceReferenceFiles(),
                hasReference: () => _settings.HasDeviceReferenceFiles(),
                removePlaintextReferences: () => _settings.DeleteDeviceReferenceFiles(plaintextOnly: true),
                cleanupStatusChanged: OnDeviceReferenceCleanupChanged);
            _executionHistory = new Lazy<ExecutionHistoryService>(() => executionHistory ?? new ExecutionHistoryService(), System.Threading.LazyThreadSafetyMode.ExecutionAndPublication);
            _routineBluetoothReconnectCoordinator = routineBluetoothReconnectCoordinator;
            _routineBluetoothReconnectCoordinatorFactory = routineBluetoothReconnectCoordinatorFactory;
            _routineRuntime = new RoutineRuntimeCoordinator(Routines,
                new RoutineRuntimeCallbacks(GetPersistedRoutineSnapshot, GetRoutineAvailabilityDevices,
                    (routine, source) => QueueAutomaticRoutine(routine, source,
                        routine.TriggerKind switch
                        {
                            RoutineTriggerKind.PowerSource => "power-source-trigger",
                            RoutineTriggerKind.DeviceAvailability => "default-device-trigger",
                            _ => "scheduled-routine-trigger",
                        }),
                    (routine, source) => QueueAutomaticRoutine(routine, source, "network-routine-trigger"),
                    ExecuteRoutineFromApplicationTrigger,
                    (routine, processId) => DeactivateRoutineFromApplicationTrigger(routine, processId),
                    NotifyUpcomingScheduledRoutines, handle => handle == Volatile.Read(ref _quickDevicePickerHandle) || handle == Volatile.Read(ref _quickMixerHandle),
                    OnRoutineAppProcessStarted, OnRoutineAppProcessStopped, OnSteamBigPictureMonitorSignaled,
                    ExecuteSystemEventRoutineAsync, OnAutomaticRoutinesResumed),
                _logger, _audio, processLifecycleMonitor, routineProcessSnapshotProvider, steamBigPictureSignalMonitor, shutdownToken: ShutdownToken);
            _audio.AudioSessionCreated += OnAudioSessionCreated;
            _audio.AudioSessionLifecycleChanged += OnAudioSessionLifecycleChanged;
            _audio.DefaultAudioDeviceChanged += OnDefaultAudioDeviceChanged;
            _audio.DeviceStateChanged += OnMeterDevicesChanged;
            _audio.DefaultRoleChanged += OnPrimaryEndpointIdentityChanged;
            _audio.ResolveSwitchMuteOverride = (playback, muted) => Deafen ? true
                : !playback && IsMicrophoneHoldControlling?.Invoke() == true ? null : muted;
            _routineLastRunRefreshTimer = new DispatcherTimer(DispatcherPriority.Background, _dispatcher)
            {
                Interval = TimeSpan.FromSeconds(AppConstants.Timing.RoutineLastRunRefreshIntervalSeconds)
            };
            _routineLastRunRefreshTimer.Tick += OnRoutineLastRunRefreshTimerTick;

            Hotkey = new HotkeyViewModel();
            OutputReverseHotkey = new HotkeyViewModel();
            InputHotkey = new HotkeyViewModel();
            InputReverseHotkey = new HotkeyViewModel();
            SettingsEditor = new SettingsEditorViewModel(
                _hotkeys,
                Localization,
                () => OutputInventory,
                Hotkey,
                OutputReverseHotkey,
                InputHotkey,
                InputReverseHotkey,
                new SettingsEditorCallbacks(
                    GetCachedSettingsSnapshot,
                    () => _themeBackingField,
                    () => _runAtStartup,
                    () => OutputHotkeysEnabled,
                    () => InputHotkeysEnabled,
                    () => Routines,
                    SuppressAutoSave,
                    RefreshLocalizedDeviceAndRoutineLabels,
                    ReportHotkeyAvailability,
                    QueueSettingsFeedbackRefresh,
                    enabled => PushToTalkModeChanged?.Invoke(enabled),
                    Updates.SetEnabled,
                    () => (_preserveAudioLevelsBackingField, KeepMuteStateWhenSwitching, _overlayEnabledBackingField, _overlayPositionBackingField, _overlayDurationSecondsTextBackingField),
                    () => Interlocked.Increment(ref _autoSaveDirtyRevision)));
            SettingsEditor.PropertyChanged += OnSettingsEditorPropertyChanged;
            SettingsEditor.ErrorsChanged += OnSettingsEditorErrorsChanged;
            _cliRuntime = CreateCliRuntimeService();
            InitializeRoutineInfrastructure();
            InitializeDeviceCycleSelectionTracking();
            AudioTesting = new AudioTestingViewModel(
                audioEndpointTestService ?? new AudioEndpointTestService(logger: _logger),
                _dispatcher,
                _logger,
                () => (_outputDevices, CurrentSettings?.Hotkeys.Listen.MonitorOutputDeviceId),
                (work, name) => TryRunBackgroundWork(work, name),
                ShutdownToken,
                () => !_isCleaningUp && !IsRuntimeShutdownRequested && !IsResettingSettings);
            AudioTesting.TestOutputCommand.AddObservedSource(this, nameof(IsRuntimeShutdownRequested), nameof(IsResettingSettings));
            AudioTesting.TestInputCommand.AddObservedSource(this, nameof(IsRuntimeShutdownRequested), nameof(IsResettingSettings));
            InitializeAudioEndpointTesting();
            _deviceFallback = new DeviceFallbackCoordinator(_audio.CreateFallbackBackend(),
                work => TryRunBackgroundWork(work, "device-fallback"),
                GetFallbackGuardReason,
                _logger, RecordFallbackHistory);
            _audio.DeviceStateChanged += _deviceFallback.DevicesChanged;
            _audio.DefaultRoleChanged += _deviceFallback.DefaultChanged;
            _audio.ExplicitRoleSwitch += _deviceFallback.ExplicitSwitch;
            InitializeRoutineSelectionTracking();

            string[] settingsBusyProperties =
            [
                nameof(IsRuntimeShutdownRequested),
                nameof(IsResettingSettings),
                nameof(IsSaving),
                nameof(IsApplyingSettings),
                nameof(IsSavingRoutines),
                nameof(IsExportingSettings),
                nameof(IsResettingPerAppAudio),
            ];

            var refreshCommand = TrackCommand(new RelayCommand(() => RefreshDevicesAsync(), () => !IsResettingSettings && !IsRefreshing, ex => HandleAsyncCommandException("refresh-devices", ex)), nameof(IsResettingSettings), nameof(IsRefreshing));
            var saveCommand = TrackCommand(new RelayCommand(() => SaveSettingsAsync(), () => !IsRuntimeShutdownRequested && !IsResettingSettings && !_isSaving && !_isApplyingSettings && !IsSavingRoutines && !IsExportingSettings && !IsResettingPerAppAudio, ex => HandleAsyncCommandException("save-settings", ex)), settingsBusyProperties);
            var saveCurrentContextCommand = TrackCommand(new RelayCommand(SaveCurrentContextAsync, () => !IsRuntimeShutdownRequested && !IsResettingSettings && !_isSaving && !_isApplyingSettings && !IsSavingRoutines && !IsExportingSettings && !IsResettingPerAppAudio, ex => HandleAsyncCommandException("save-current-context", ex)), settingsBusyProperties);
            var applySettingsCommand = TrackCommand(new RelayCommand(() => ApplySettingsAsync(), () => !IsRuntimeShutdownRequested && !IsResettingSettings && !_isApplyingSettings && !_isSaving && !IsSavingRoutines && !IsExportingSettings && !IsResettingPerAppAudio, ex => HandleAsyncCommandException("apply-settings", ex)), settingsBusyProperties);
            var importSettingsCommand = TrackCommand(new RelayCommand(ImportSettingsAsync, () => !IsRuntimeShutdownRequested && !IsResettingSettings && !_isApplyingSettings && !_isSaving && !IsSavingRoutines && !IsExportingSettings && !IsResettingPerAppAudio, ex => HandleAsyncCommandException("import-settings", ex)), settingsBusyProperties);
            var exportSettingsCommand = TrackCommand(new RelayCommand(ExportSettingsAsync, () => !IsRuntimeShutdownRequested && !IsResettingSettings && !_isApplyingSettings && !_isSaving && !IsSavingRoutines && !IsExportingSettings && !IsResettingPerAppAudio, ex => HandleAsyncCommandException("export-settings", ex)), settingsBusyProperties);
            var resetPerAppAudioRoutingCommand = TrackCommand(new RelayCommand(ResetPerAppAudioRoutingAsync, () => CanWritePerAppAudioReset() && !IsResettingPerAppAudio && !IsExportingSettings && !IsResettingSettings && !_isApplyingSettings && !_isSaving && !IsSavingRoutines, ex => HandleAsyncCommandException("reset-per-app-audio", ex)), settingsBusyProperties);
            var resetCommand = TrackCommand(new RelayCommand(ResetToDefaultsAsync, () => !IsRuntimeShutdownRequested && !IsResettingSettings && !_isApplyingSettings && !_isSaving && !IsSavingRoutines && !IsExportingSettings && !IsResettingPerAppAudio && !_isCleaningUp, ex => HandleAsyncCommandException("reset-settings", ex)), settingsBusyProperties);
            var addOutputCycleDeviceCommand = TrackCommand(new RelayCommand(AddOutputCycleDevice, CanAddOutputCycleDevice), nameof(SelectedAvailableOutputIndex), nameof(IsRefreshing));
            var removeOutputCycleDeviceCommand = TrackCommand(new RelayCommand(RemoveOutputCycleDevice, () => HasSelectedOutputCycleDevices), nameof(HasSelectedOutputCycleDevices));
            var moveOutputCycleDeviceUpCommand = TrackCommand(new RelayCommand(MoveOutputCycleDeviceUp, () => HasSingleSelectedOutputCycleDevice && SelectedOutputCycleIndex > 0), nameof(HasSingleSelectedOutputCycleDevice), nameof(SelectedOutputCycleIndex));
            var moveOutputCycleDeviceDownCommand = TrackCommand(new RelayCommand(MoveOutputCycleDeviceDown, () => HasSingleSelectedOutputCycleDevice && SelectedOutputCycleIndex >= 0 && SelectedOutputCycleIndex < OutputCycleDevices.Count - 1), nameof(HasSingleSelectedOutputCycleDevice), nameof(SelectedOutputCycleIndex), nameof(SelectedAvailableOutputIndex));
            var addInputCycleDeviceCommand = TrackCommand(new RelayCommand(AddInputCycleDevice, CanAddInputCycleDevice), nameof(SelectedAvailableInputIndex), nameof(IsRefreshing));
            var removeInputCycleDeviceCommand = TrackCommand(new RelayCommand(RemoveInputCycleDevice, () => HasSelectedInputCycleDevices), nameof(HasSelectedInputCycleDevices));
            var moveInputCycleDeviceUpCommand = TrackCommand(new RelayCommand(MoveInputCycleDeviceUp, () => HasSingleSelectedInputCycleDevice && SelectedInputCycleIndex > 0), nameof(HasSingleSelectedInputCycleDevice), nameof(SelectedInputCycleIndex));
            var moveInputCycleDeviceDownCommand = TrackCommand(new RelayCommand(MoveInputCycleDeviceDown, () => HasSingleSelectedInputCycleDevice && SelectedInputCycleIndex >= 0 && SelectedInputCycleIndex < InputCycleDevices.Count - 1), nameof(HasSingleSelectedInputCycleDevice), nameof(SelectedInputCycleIndex), nameof(SelectedAvailableInputIndex));
            var addRoutineCommand = TrackCommand(new RelayCommand(AddRoutine, () => !IsResettingSettings), nameof(IsResettingSettings));
            var runSelectedRoutineCommand = TrackCommand(new RelayCommand(async parameter =>
            {
                AudioRoutine? routine = parameter as AudioRoutine ?? (HasSingleSelectedRoutine ? SelectedRoutine : null);
                if (CanRunRoutineManually(routine)) await RunRoutineManuallyAsync(routine!, "manual");
            }, parameter => CanRunRoutineManually(parameter as AudioRoutine ?? (HasSingleSelectedRoutine ? SelectedRoutine : null)),
                ex => HandleAsyncCommandException("run-routine", ex)), nameof(HasSingleSelectedRoutine), nameof(SelectedRoutine), nameof(Routines), nameof(IsRuntimeShutdownRequested), nameof(IsResettingSettings), nameof(IsApplyingSettings), nameof(IsSaving), nameof(IsSavingRoutines));
            var editRoutineCommand = TrackCommand(new RelayCommand(EditSelectedRoutine, () => CanEditSelectedRoutine), nameof(CanEditSelectedRoutine));
            var duplicateRoutineCommand = TrackCommand(new RelayCommand(DuplicateSelectedRoutine, () => HasSingleSelectedRoutine), nameof(HasSingleSelectedRoutine));
            var copyRoutineCommand = TrackCommand(new RelayCommand(CopySelectedRoutineAsync, () => HasSingleSelectedRoutine, ex => HandleAsyncCommandException("copy-routine", ex)), nameof(HasSingleSelectedRoutine));
            var removeRoutineCommand = TrackCommand(new RelayCommand(RemoveSelectedRoutine, () => HasSelectedRoutines), nameof(HasSelectedRoutines));
            var moveRoutineUpCommand = TrackCommand(new RelayCommand(MoveSelectedRoutineUp, () => HasSingleSelectedRoutine && SelectedRoutineIndex > 0), nameof(HasSingleSelectedRoutine), nameof(SelectedRoutineIndex));
            var moveRoutineDownCommand = TrackCommand(new RelayCommand(MoveSelectedRoutineDown, () => HasSingleSelectedRoutine && SelectedRoutineIndex >= 0 && SelectedRoutineIndex < Routines.Count - 1), nameof(HasSingleSelectedRoutine), nameof(SelectedRoutineIndex), nameof(Routines));
            var enableSelectedRoutinesCommand = TrackCommand(new RelayCommand(EnableSelectedRoutines, () => CanEnableSelectedRoutines), nameof(CanEnableSelectedRoutines));
            var disableSelectedRoutinesCommand = TrackCommand(new RelayCommand(DisableSelectedRoutines, () => CanDisableSelectedRoutines), nameof(CanDisableSelectedRoutines));
            var saveRoutinesCommand = TrackCommand(new RelayCommand(SaveRoutinesFromButtonAsync, () => !IsRuntimeShutdownRequested && !IsResettingSettings && !_isApplyingSettings && !_isSaving && !IsSavingRoutines && !IsExportingSettings && !IsResettingPerAppAudio && (HasRoutines || HasUnsavedRoutineChanges), ex => HandleAsyncCommandException("save-routines", ex)),
                nameof(IsRuntimeShutdownRequested), nameof(IsResettingSettings), nameof(IsApplyingSettings), nameof(IsSaving), nameof(IsSavingRoutines), nameof(IsExportingSettings), nameof(IsResettingPerAppAudio), nameof(HasRoutines), nameof(HasUnsavedRoutineChanges));
            var nextSettingsTabCommand = TrackCommand(new RelayCommand(SwitchToNextSettingsTab));
            var previousSettingsTabCommand = TrackCommand(new RelayCommand(SwitchToPreviousSettingsTab));
            InitializeDiagnosticsCommand();
            InitializeWindowLayoutCommand();
            ResumeAutomaticRoutinesCommand = TrackCommand(new RelayCommand(ResumeAutomaticRoutines,
                () => !_isCleaningUp && AutomaticRoutinesPaused), nameof(AutomaticRoutinesPaused), nameof(IsRuntimeShutdownRequested));
            var selectSettingsTabCommand = TrackCommand(new RelayCommand(SelectSettingsTab));

            OutputCycleDevices.CollectionChanged += OnOutputCycleDevicesCollectionChanged;
            InputCycleDevices.CollectionChanged += OnInputCycleDevicesCollectionChanged;

            RefreshDevicesCommand = refreshCommand;
            SaveSettingsCommand = saveCommand;
            SaveCurrentContextCommand = saveCurrentContextCommand;
            ApplySettingsCommand = applySettingsCommand;
            ImportSettingsCommand = importSettingsCommand;
            ExportSettingsCommand = exportSettingsCommand;
            ResetPerAppAudioRoutingCommand = resetPerAppAudioRoutingCommand;
            ShowCommand = TrackCommand(new RelayCommand(ShowWindow));
            MinimizeCommand = TrackCommand(new RelayCommand(MinimizeWindow));
            ExitCommand = TrackCommand(new RelayCommand(ExitApplication));
            TaskbarMediaCommand = TrackCommand(new RelayCommand(ExecuteTaskbarMediaCommand, CanExecuteTaskbarMediaCommand), nameof(IsRuntimeShutdownRequested));
            ResetToDefaultsCommand = resetCommand;
            AddOutputCycleDeviceCommand = addOutputCycleDeviceCommand;
            RemoveOutputCycleDeviceCommand = removeOutputCycleDeviceCommand;
            MoveOutputCycleDeviceUpCommand = moveOutputCycleDeviceUpCommand;
            MoveOutputCycleDeviceDownCommand = moveOutputCycleDeviceDownCommand;
            ReorderOutputCycleDevicesCommand = TrackCommand(new RelayCommand(parameter => ReorderCycleDevices(parameter, output: true)));
            AddInputCycleDeviceCommand = addInputCycleDeviceCommand;
            RemoveInputCycleDeviceCommand = removeInputCycleDeviceCommand;
            MoveInputCycleDeviceUpCommand = moveInputCycleDeviceUpCommand;
            MoveInputCycleDeviceDownCommand = moveInputCycleDeviceDownCommand;
            ReorderInputCycleDevicesCommand = TrackCommand(new RelayCommand(parameter => ReorderCycleDevices(parameter, output: false)));
            AddRoutineCommand = addRoutineCommand;
            EditRoutineCommand = editRoutineCommand;
            RunSelectedRoutineCommand = runSelectedRoutineCommand;
            DuplicateRoutineCommand = duplicateRoutineCommand;
            CopyRoutineCommand = copyRoutineCommand;
            RemoveRoutineCommand = removeRoutineCommand;
            MoveRoutineUpCommand = moveRoutineUpCommand;
            MoveRoutineDownCommand = moveRoutineDownCommand;
            ReorderRoutinesCommand = TrackCommand(new RelayCommand(ReorderRoutines, _ => !IsSavingRoutines && !_isCleaningUp));
            EnableSelectedRoutinesCommand = enableSelectedRoutinesCommand;
            DisableSelectedRoutinesCommand = disableSelectedRoutinesCommand;
            SaveRoutinesCommand = saveRoutinesCommand;
            NextSettingsTabCommand = nextSettingsTabCommand;
            PreviousSettingsTabCommand = previousSettingsTabCommand;
            SelectSettingsTabCommand = selectSettingsTabCommand;
            ManageListCommand = TrackCommand(new RelayCommand(ShowListManager));
        }

        private string? GetFallbackGuardReason(bool output)
        {
            if (_isCleaningUp || IsRuntimeShutdownRequested) return "shutdown";
            if (IsUpdatePreparationBlocked) return "update";
            if (IsResettingSettings) return "reset";
            if (AudioTesting.IsAudioTestActive) return "audio-test";
            if (Deafen) return "deafen";
            if (output) return MuteOutput ? "output-muted" : null;
            if (MuteInput) return "input-muted";
            return IsMicrophoneHoldControlling?.Invoke() == true ? "microphone-hold" : null;
        }

        private Services.Cli.AppCliRuntimeService CreateCliRuntimeService()
        {
            var callbacks = new Services.Cli.AppCliRuntimeCallbacks(
                Host: new Services.Cli.CliHostCallbacks(
                    GetShutdownToken: () => ShutdownToken,
                    IsUnavailable: () => _isCleaningUp || IsRuntimeShutdownRequested,
                    ShowWindow: ShowWindow,
                    RefreshDevicesAsync: () => RefreshDevicesAsync(RefreshOrigin.Cli, ShutdownToken)),
                Settings: new Services.Cli.CliSettingsCallbacks(
                    GetCachedSettings: GetCachedSettingsSnapshot,
                    SaveSettingsWithStartupRegistration: (candidate, forceStartup) => SaveSettingsWithStartupRegistration(candidate, forceStartup: forceStartup),
                    ValidateDraftConflicts: ValidateCliDraftConflicts,
                    PublishPersistedSettings: PublishCliPersistedSettings,
                    ReadLanguageEditRevision: () => SettingsEditor.LanguageEditRevision,
                    ReadThemeEditRevision: () => Volatile.Read(ref _themeEditRevision),
                    PublishLanguage: PublishCliLanguage,
                    PublishTheme: PublishCliTheme,
                    BuildSettingsDiagnostics: settings => EvaluateSettingsDiagnostics(settings, includeDeviceAvailability: true)),
                Devices: new Services.Cli.CliDeviceSwitchCallbacks(
                    GetOutputCycle: () => SnapshotCycleDevicesForCli(OutputCycleDevices),
                    GetInputCycle: () => SnapshotCycleDevicesForCli(InputCycleDevices),
                    GetActiveOutputDevices: GetActiveOutputDeviceInfos,
                    GetActiveInputDevices: GetActiveInputDeviceInfos,
                    TrackDeviceSwitchAsync: TrackDeviceSwitchAsync,
                    StopAudioEndpointTestAsync: StopAudioEndpointTestAsync,
                    ScheduleOutputPostSwitchRefresh: ScheduleOutputPostSwitchRefresh,
                    SwitchOutputAsync: (muteInput, muteOutput, deafen, reverse) => SwitchDevicesAsync(muteInput, muteOutput, deafen, reverse, source: "cli"),
                    SwitchInputAsync: reverse => SwitchInputDevicesAsync(reverse, source: "cli")),
                Audio: new Services.Cli.CliAudioControlCallbacks(
                    GetPreserveAudioLevels: () => PreserveAudioLevels,
                    GetMuteState: target => target switch
                    {
                        "input" => Deafen ? InputMuteState == ScopeMute.Muted : MuteInput,
                        "output" => Deafen ? OutputMuteState == ScopeMute.Muted : MuteOutput,
                        "deafen" => Deafen,
                        _ => throw new ArgumentOutOfRangeException(nameof(target), target, "Unknown mute target."),
                    },
                    ApplyCliMuteAsync: (actionName, target, enabled, token) => target switch
                    {
                        "input" => ApplyCliMuteAsync(actionName, target, enabled, value => MuteInput = value, token),
                        "output" => ApplyCliMuteAsync(actionName, target, enabled, value => MuteOutput = value, token),
                        "deafen" => ApplyCliMuteAsync(actionName, target, enabled, value => Deafen = value, token),
                        _ => throw new ArgumentOutOfRangeException(nameof(target), target, "Unknown mute target."),
                    },
                    IsMicrophoneHoldControlling: () => IsMicrophoneHoldControlling?.Invoke() == true,
                    ProjectEndpointVolumeState: ProjectEndpointVolumeStateFromCommand,
                    RunManualApplicationRoutingAsync: RunManualApplicationRoutingAsync,
                    ResetPerAppAudioRoutingCoreAsync: ResetPerAppAudioRoutingCoreAsync),
                RoutinesAndDiagnostics: new Services.Cli.CliRoutineAndDiagnosticsCallbacks(
                    ExecuteRoutineForResolvedProcessAsync: (routine, processId, token) => ExecuteRoutineForResolvedProcessAsync(routine, processId, showOverlay: true, executionSource: "cli", cancellationToken: token, trackLifetime: false),
                    RecordExecutionHistory: RecordExecutionHistory,
                    GetRoutineMuteBlockReason: GetRoutineMuteBlockReason,
                    CaptureRuntimeHealth: CaptureRuntimeHealth,
                    RunProcessMonitorDiagnosticAsync: RunProcessMonitorDiagnosticAsync,
                    GetDiagnosticsHistoryOutput: GetDiagnosticsHistoryOutput,
                    GetDiagnosticsHistoryDetailOutput: GetDiagnosticsHistoryDetailOutput));

            return new Services.Cli.AppCliRuntimeService(
                _settings,
                _startup,
                _audio,
                _overlay,
                _logger,
                _routineRuntime,
                () => _audioCommandCoordinator,
                _settingsWriteSemaphore,
                callbacks);
        }

        private void HandleAsyncCommandException(string operation, Exception exception)
        {
            _logger.Error(
                "AppViewModel",
                () => $"ui-command-failed | operation={operation} reason={exception.GetType().Name}",
                nameof(HandleAsyncCommandException),
                exception);
            if (_isCleaningUp || IsRuntimeShutdownRequested) return;
            LocalizedText message = BuildCommandFailureMessage("CommandError_OperationFailed");
            RunBackgroundWork(
                token => _dialogs.ShowAsync(AppDialogRequest.Acknowledge(message, DialogText.Captions.Error, AppDialogKind.Error), token),
                $"show-{operation}-error-dialog");
        }

        private LocalizedText BuildCommandFailureMessage(string messageKey)
        {
            string guidance = !_logger.IsEnabled(LogLevel.Error) || _logger.RootDirectory == null ? "CommandError_FileLoggingOff"
                : _logger.CaptureHealth() is { LastWriteSucceeded: false } or { FileDirectoryError: not null }
                    ? "CommandError_LogWriteFailed" : "CommandError_CheckLog";
            return new("CommandError_WithGuidance", new LocalizedText(messageKey), new LocalizedText(guidance));
        }

        private RelayCommand TrackCommand(RelayCommand command, bool observeViewModel = false)
        {
            if (observeViewModel)
            {
                command.AddObservedSource(this);
            }

            _ownedCommands.Add(command);
            return command;
        }

        private RelayCommand TrackCommand(RelayCommand command, params string[] observedProperties)
        {
            if (observedProperties.Length > 0)
            {
                command.AddObservedSource(this, observedProperties);
            }

            _ownedCommands.Add(command);
            return command;
        }

        private void DisposeOwnedCommands()
        {
            foreach (IDisposable command in _ownedCommands)
            {
                command.Dispose();
            }

            _ownedCommands.Clear();
        }

        public bool RunAtStartup
        {
            get => _runAtStartup;
            set
            {
                if (_runAtStartup == value)
                    return;

                _runAtStartup = value;
                OnPropertyChanged(nameof(RunAtStartup));
                SyncMirroredSettingsDraftsFromLiveState(runAtStartup: value);

                if (_isInitializing)
                {
                    _logger.Trace("AppViewModel", "Skipping startup registry operations during initialization");
                    return;
                }

                _runAtStartupUserModified = true;
                _startupTogglePending = true;

                CancellationTokenSource cts = AppDebouncedBackgroundWorkCoordinator.BeginDebounce(
                    ref _startupDebounceCts);
                bool targetValue = value;
                string startupToggleOpId = AppStartupToggleCoordinator.CreateOperationId();
                bool IsStaleRequest() => AppStartupRegistryCoordinator.IsStaleDebounceRequest(_startupDebounceCts, cts, _runAtStartup, targetValue);

                RunBackgroundWork(async shutdownToken =>
                {
                    await AppDebouncedBackgroundWorkCoordinator.ExecuteAsync(
                        cts,
                        ownedDebounce => AppDebouncedBackgroundWorkCoordinator.ReleaseOwned(ref _startupDebounceCts, ownedDebounce),
                        linkedToken => AppStartupToggleCoordinator.ExecuteDebouncedToggleAsync(
                            new StartupToggleExecutionInput(AppConstants.Timing.StartupDebounceMs, startupToggleOpId),
                            new StartupToggleExecutionDependencies(
                                IsStaleRequest,
                                () => ApplyStartupToggleAsync(targetValue, startupToggleOpId, IsStaleRequest)),
                            _logger,
                            linkedToken),
                        shutdownToken);
                }, nameof(RunAtStartup), coalescingKey: nameof(RunAtStartup),
                    onDiscarded: () => AppDebouncedBackgroundWorkCoordinator.ReleaseOwned(ref _startupDebounceCts, cts));
            }
        }

        private async Task<bool> ApplyStartupToggleAsync(bool enable, string opId, Func<bool> isStaleRequest, bool allowDuringShutdown = false)
        {
            if (_isCleaningUp || (!allowDuringShutdown && IsRuntimeShutdownRequested) || AppDispatcherHelper.IsDispatcherUnavailable(_dispatcher)) return false;
            try
            {
                StartupRegistrationOutcome outcome = StartupRegistrationOutcome.Applied;
                bool applied = await ExecuteSettingsWriteAsync(async () =>
                {
                    if (_isCleaningUp || (!allowDuringShutdown && IsRuntimeShutdownRequested) || AppDispatcherHelper.IsDispatcherUnavailable(_dispatcher)) return false;
                    if (isStaleRequest()) return true;

                    Settings previous = GetCachedSettingsSnapshot() ?? _settings.LoadSettings();
                    Settings updated = AppStartupRegistryCoordinator.CreateStartupUpdatedSettings(previous, enable);
                    bool persistSettings = _settings.SettingsFileExists();
                    outcome = await Task.Run(() => _startup.ApplyRegistration(enable, updated.Startup.UseTaskScheduler,
                        persistSettings ? () => _settings.SaveSettings(updated) : null, opId, allowIncompleteDisable: true));

                    lock (_settingsLock)
                    {
                        _cachedSettings = updated;
                    }
                    if (_runAtStartup == enable) _startupTogglePending = false;
                    if (persistSettings) UpdateLastSettingsWriteTime();
                    await InvokeOnDispatcherAsync(NotifyAutoSaveStateChanged);
                    if (outcome == StartupRegistrationOutcome.Applied)
                    {
                        _logger.Info("AppViewModel", () => $"startup-toggle-applied | opId={opId} enabled={enable} settingsPersisted={persistSettings}");
                    }
                    return outcome == StartupRegistrationOutcome.Applied;
                }, waitingSignal: StartupToggleSettingsWriteWaitingForTests);
                if (outcome == StartupRegistrationOutcome.SchedulerUnavailable)
                {
                    await InvokeOnDispatcherAsync(async () =>
                    {
                        if (isStaleRequest() || ShutdownToken.IsCancellationRequested) return;
                        _ = await _dialogs.ShowAsync(AppDialogRequest.Acknowledge(
                            new LocalizedText("Message_StartupDisableSchedulerUnavailable"),
                            DialogText.Captions.Warning, AppDialogKind.Warning), cancellationToken: ShutdownToken);
                    });
                }
                return applied;
            }
            catch (OperationCanceledException) when (ShutdownToken.IsCancellationRequested) { return false; }
            catch (Exception ex)
            {
                _logger.Error("AppViewModel", () => $"startup-toggle-failed | opId={opId}", nameof(ApplyStartupToggleAsync), ex);
                await InvokeOnDispatcherAsync(async () =>
                {
                    if (isStaleRequest()) return;
                    bool restored = GetCachedSettingsSnapshot()?.Startup.Enabled ?? !enable;
                    using (SuppressAutoSave())
                    {
                        SetRunAtStartupInternal(restored);
                        OnPropertyChanged(nameof(RunAtStartup));
                    }
                    SyncMirroredSettingsDraftsFromLiveState(runAtStartup: restored);
                    if (!_isCleaningUp && !IsRuntimeShutdownRequested)
                    {
                        if (enable && ex is PathTooLongException)
                        {
                            await _dialogs.ShowAsync(AppDialogRequest.Acknowledge(
                                new LocalizedText("Message_StartupPathTooLong"), DialogText.Captions.Error, AppDialogKind.Error),
                                cancellationToken: ShutdownToken);
                        }
                        else
                        {
                            await _dialogs.ShowErrorAsync("Failed to update startup state.");
                        }
                    }
                });
                return false;
            }
        }

        private async Task<bool> SyncStartupSettingsAsync(StartupInitPlan plan, string startupToggleOpId)
        {
            if (!_settings.SettingsFileExists())
            {
                lock (_settingsLock)
                {
                    if (_cachedSettings != null)
                        _cachedSettings = AppStartupRegistryCoordinator.CreateStartupUpdatedSettings(_cachedSettings, plan.RunAtStartupValue, plan.UseTaskScheduler);
                }
                _logger.Info("AppViewModel", () => $"{AppConstants.Audio.LogEvents.ViewModel.App.StartupJsonSyncSkip} | opId={startupToggleOpId} reason=settings-file-missing");
                return true;
            }

            try
            {
                return await ExecuteSettingsWriteAsync(async () =>
                {
                    Settings? cachedSettingsCopy;
                    lock (_settingsLock)
                    {
                        if (_cachedSettings == null)
                        {
                            _logger.Warning("AppViewModel", () => $"{AppConstants.Audio.LogEvents.ViewModel.App.StartupJsonSyncFailed} | opId={startupToggleOpId} reason=cached-settings-null");
                            return false;
                        }
                        cachedSettingsCopy = _cachedSettings;
                    }

                    var updatedSettings = AppStartupRegistryCoordinator.CreateStartupUpdatedSettings(cachedSettingsCopy, plan.RunAtStartupValue, plan.UseTaskScheduler);

                    await Task.Run(() => _settings.SaveSettings(updatedSettings));

                    lock (_settingsLock)
                    {
                        _cachedSettings = updatedSettings;
                    }
                    UpdateLastSettingsWriteTime();
                    await InvokeOnDispatcherAsync(NotifyAutoSaveStateChanged);

                    _logger.Info("AppViewModel", () => $"{AppConstants.Audio.LogEvents.ViewModel.App.StartupJsonSyncSuccess} | opId={startupToggleOpId} enabled={plan.RunAtStartupValue}");
                    return true;
                });
            }
            catch (Exception ex)
            {
                _logger.Error("AppViewModel", () => $"startup-json-sync-failed | opId={startupToggleOpId} error={ex.GetType().Name}", nameof(SyncStartupSettingsAsync), ex);
                return false;
            }
        }

        public Task InitializeAsync(bool noSettingsFileExists) =>
            InitializeAsync(noSettingsFileExists, deferRoutineHotkeyRegistration: false);

        internal async Task InitializeAsync(bool noSettingsFileExists, bool deferRoutineHotkeyRegistration)
        {
            CancellationToken shutdownToken = ShutdownToken;
            var cacheTask = _deviceCache.RefreshAsync();
            var settingsTask = Task.Run(() => _settings.LoadSettings(), shutdownToken);

            await Task.WhenAll(RefreshAvailableDeviceCollectionsAsync(shutdownToken, allowUnavailableInventory: true), settingsTask, cacheTask);
            shutdownToken.ThrowIfCancellationRequested();

            if (_logger.IsEnabled(LogLevel.Trace))
            {
                _logger.Trace("AppViewModel", () => $"startup-device-snapshot | outputAvailable={_outputDevices.Count} inputAvailable={_inputDevices.Count}");
            }

            var loadedSettings = await settingsTask;
            lock (_settingsLock)
            {
                _cachedSettings = loadedSettings;
                UpdateLastSettingsWriteTime();
            }
            NotifyAutoSaveStateChanged();

            await _logger.ApplyLogLevelAsync(_cachedSettings);
            shutdownToken.ThrowIfCancellationRequested();
            _advancedTuning.Apply(loadedSettings.AdvancedTuning);

            var s = _cachedSettings;
            if (s == null)
            {
                _logger.Warning("AppViewModel", () => $"{AppConstants.Audio.LogEvents.ViewModel.App.AppInitFailed} | reason=settings-load-null");
                return;
            }

            Settings loadedSettingsCopy = s;

            ApplyOutputCycleFromSettings(loadedSettingsCopy.DeviceSwitching.Output.CycleDevices);
            ApplyRoutinesFromSettings(loadedSettingsCopy.Routines?.Items);
            Hotkey.LoadFromString(loadedSettingsCopy.DeviceSwitching.Output.SwitchHotkey);
            OutputReverseHotkey.LoadFromString(loadedSettingsCopy.DeviceSwitching.Output.ReverseSwitchHotkey);
            ApplyInputCycleFromSettings(loadedSettingsCopy.DeviceSwitching.Input.CycleDevices);
            InputHotkey.LoadFromString(loadedSettingsCopy.DeviceSwitching.Input.SwitchHotkey);
            InputReverseHotkey.LoadFromString(loadedSettingsCopy.DeviceSwitching.Input.ReverseSwitchHotkey);
            _outputHotkeysEnabledBackingField = loadedSettingsCopy.DeviceSwitching.Output.HotkeysEnabled;
            _inputHotkeysEnabledBackingField = loadedSettingsCopy.DeviceSwitching.Input.HotkeysEnabled;
            _preserveAudioLevelsBackingField = loadedSettingsCopy.DeviceSwitching.PreserveAudioLevels;
            KeepMuteStateWhenSwitching = loadedSettingsCopy.DeviceSwitching.KeepMuteStateWhenSwitching;
            _overlayEnabledBackingField = loadedSettingsCopy.Overlay.Enabled;
            _overlayPositionBackingField = loadedSettingsCopy.Overlay.Position;
            _overlayDurationSecondsTextBackingField = FormatOverlayDuration(loadedSettingsCopy.Overlay.DurationSeconds);
            Theme = loadedSettingsCopy.App.Theme;
            WindowThemeResolver.ApplyApplicationTheme(Theme);
            LoadLanguage(loadedSettingsCopy.App.Language);
            _dialogs.SetSoundsEnabled(loadedSettingsCopy.App.PlayAppSounds);
            OnPropertyChanged(nameof(OverlayEnabled));
            OnPropertyChanged(nameof(OverlayPosition));
            OnPropertyChanged(nameof(OverlayDurationSecondsText));
            ApplyDevicePolicies(loadedSettingsCopy);
            _deviceFallback.Configure(loadedSettingsCopy.DeviceSwitching);
            if (_audio.HasOutputPolicies)
            {
                RunBackgroundWork(
                    token => ComThreadingHelper.RunOnCoreAudioThreadAsync(() => _audio.TryClampActiveOutputDevicesToCaps("startup:output-policy"), token),
                    "clamp-output-volume-caps",
                    coalescingKey: "clamp-output-volume-caps");
            }
            ApplyOverlayDisplaySettings();

            Task muteInitTask = UpdateMuteFlagsFromSystem("init");
            GenerateDeviceReferenceFile();

            if (noSettingsFileExists)
            {
                _windowState.ShowBalloonOnFirstMinimize = true;
                _logger.Info("AppViewModel", () => $"{AppConstants.Audio.LogEvents.ViewModel.App.AppInitFirstRun} | showBalloonOnFirstMinimize=true");
            }

            SetRunAtStartupInternal(loadedSettingsCopy.Startup.Enabled);

            await muteInitTask;
            shutdownToken.ThrowIfCancellationRequested();
            Volatile.Write(ref _skipNextVisibleWindowRestoreRefresh, 1);

            using (SuppressAutoSave())
            {
                _isInitializing = false;
                OnPropertyChanged(nameof(RunAtStartup));
                OnPropertyChanged(nameof(PreserveAudioLevels));
                OnPropertyChanged(nameof(OverlayEnabled));
                OnPropertyChanged(nameof(OverlayPosition));
                OnPropertyChanged(nameof(OverlayDurationSecondsText));
                OnPropertyChanged(nameof(OutputHotkeysEnabled));
                OnPropertyChanged(nameof(InputHotkeysEnabled));
                SyncSettingsDraftFromCurrentState();
            }

            if (!deferRoutineHotkeyRegistration)
            {
                RegisterRoutineHotkeysFromSettings(loadedSettingsCopy, context: "init");
            }
        }

        internal void RegisterRoutineHotkeysForStartup(Settings settings) =>
            RegisterRoutineHotkeysFromSettings(settings, context: "init");

        internal async Task ReconcileStartupRegistrationAsync(bool noSettingsFileExists)
        {
            CancellationToken shutdownToken = ShutdownToken;
            if (_isCleaningUp || IsRuntimeShutdownRequested || shutdownToken.IsCancellationRequested)
            {
                return;
            }

            Settings? loadedSettingsCopy = GetCachedSettingsSnapshot();
            if (loadedSettingsCopy == null)
            {
                return;
            }

            try
            {
                string startupRegistryOpId = $"startup-registry:{Guid.NewGuid():N}";
                // A recovered backup or temporary defaults cannot authorize a logon change or a settings rewrite.
                bool observeOnly = _settings.LastLoadWarningResource != null || SettingsSchema.IsNewerVersion(loadedSettingsCopy.SchemaVersion);
                StartupInitPlan startupPlan = await Task.Run(() =>
                {
                    StartupSettings startupSettings = loadedSettingsCopy.Startup;
                    bool skipTaskForRunKey = noSettingsFileExists || observeOnly || (startupSettings.Enabled && !startupSettings.UseTaskScheduler);
                    StartupRegistrationSnapshot registration = _startup.ReadRegistration(skipTaskForRunKey, startupRegistryOpId);
                    if (AppDataPaths.IsPackagedDeployment())
                    {
                        // Windows Startup Apps wins over stale preferences, including a user-disabled task.
                        return new StartupInitPlan(StartupInitAction.None, "package-managed",
                            registration.Available ? registration.RunMatches : startupSettings.Enabled, false);
                    }
                    var plan = AppStartupRegistryCoordinator.BuildInitPlan(
                        noSettingsFileExists,
                        startupSettings,
                        registration,
                        observeOnly);

                    shutdownToken.ThrowIfCancellationRequested();
                    AppStartupRegistryCoordinator.ExecuteInitPlan(
                        plan,
                        noSettingsFileExists,
                        () => _startup.ApplyRegistration(true, plan.UseTaskScheduler, startupRegistryOpId: startupRegistryOpId,
                            automaticRepair: true),
                        () => _startup.ApplyRegistration(false, false, startupRegistryOpId: startupRegistryOpId),
                        startupRegistryOpId,
                        _logger);
                    return plan;
                }, shutdownToken);
                shutdownToken.ThrowIfCancellationRequested();

                if (_runAtStartupUserModified || _isCleaningUp || IsRuntimeShutdownRequested)
                {
                    return;
                }

                if (!observeOnly && (startupPlan.RunAtStartupValue != loadedSettingsCopy.Startup.Enabled
                    || startupPlan.UseTaskScheduler != loadedSettingsCopy.Startup.UseTaskScheduler))
                {
                    bool settingsSynchronized = await SyncStartupSettingsAsync(startupPlan, startupRegistryOpId);
                    if (!settingsSynchronized)
                    {
                        _logger.Warning("AppViewModel", () => $"startup-registry-init-settings-sync-failed | opId={startupRegistryOpId} enabled={startupPlan.RunAtStartupValue}");
                    }
                }

                shutdownToken.ThrowIfCancellationRequested();
                if (_runAtStartupUserModified || _isCleaningUp || IsRuntimeShutdownRequested)
                {
                    return;
                }

                if (_runAtStartup != startupPlan.RunAtStartupValue)
                {
                    using (SuppressAutoSave())
                    {
                        SetRunAtStartupInternal(startupPlan.RunAtStartupValue);
                        OnPropertyChanged(nameof(RunAtStartup));
                    }
                    SyncMirroredSettingsDraftsFromLiveState(runAtStartup: startupPlan.RunAtStartupValue);
                }

                if (SettingsUseScheduledStartupDraft == loadedSettingsCopy.Startup.UseTaskScheduler
                    && SettingsUseScheduledStartupDraft != startupPlan.UseTaskScheduler)
                {
                    using (SuppressAutoSave())
                    {
                        SettingsUseScheduledStartupDraft = startupPlan.UseTaskScheduler;
                    }
                }
            }
            catch (OperationCanceledException) when (shutdownToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.Warning("AppViewModel", () => $"startup-registry-init-sync-failed | error={ex.GetType().Name}", nameof(ReconcileStartupRegistrationAsync), ex);
            }
        }

        private void UpdateLastSettingsWriteTime()
        {
            QueueSettingsFeedbackRefresh();
            try
            {
                string settingsPath = GetSettingsPath();
                DateTime writeTime = File.GetLastWriteTime(settingsPath);
                lock (_settingsLock)
                {
                    _lastSettingsWriteTime = writeTime;
                }
                _logger.Trace("AppViewModel", () => $"settings-file-write-time-updated | writeTime={writeTime:yyyy-MM-dd HH:mm:ss.fff}");
            }
            catch (Exception ex)
            {
                _logger.Warning("AppViewModel", () => $"settings-file-write-time-update-failed | error={ex.GetType().Name}", nameof(UpdateLastSettingsWriteTime), ex);
            }
        }

        private async Task<bool> HasSettingsFileChangedAsync()
        {
            return await Task.Run(() =>
            {
                try
                {
                    string settingsPath = GetSettingsPath();
                    DateTime currentWriteTime = File.GetLastWriteTime(settingsPath);

                    DateTime lastTime;
                    lock (_settingsLock)
                    {
                        lastTime = _lastSettingsWriteTime;
                    }

                    bool changed = currentWriteTime != lastTime;

                    if (_logger.IsEnabled(AudioPilot.Logging.LogLevel.Trace))
                    {
                        string settingsFileName = Path.GetFileName(settingsPath);
                        _logger.Trace("AppViewModel", () => $"settings-file-change-check | file={settingsFileName} lastWriteTime={lastTime:yyyy-MM-dd HH:mm:ss.fff} currentWriteTime={currentWriteTime:yyyy-MM-dd HH:mm:ss.fff}");
                    }

                    if (changed)
                    {
                        _logger.Info("AppViewModel", () => $"settings-file-external-modification-detected | previousWriteTime={lastTime:yyyy-MM-dd HH:mm:ss.fff} currentWriteTime={currentWriteTime:yyyy-MM-dd HH:mm:ss.fff}");
                    }

                    return changed;
                }
                catch (Exception ex)
                {
                    _logger.Warning("AppViewModel", () => $"settings-file-change-check-failed | error={ex.GetType().Name}", nameof(HasSettingsFileChangedAsync), ex);
                    return false;
                }
            }, ShutdownToken);
        }

        internal bool TryBeginRefreshCycle()
        {
            if (!_refreshCoordinator.TryBeginRefreshCycle())
            {
                return false;
            }

            try
            {
                OnPropertyChanged(nameof(IsRefreshing));
                return true;
            }
            catch
            {
                _refreshCoordinator.EndRefreshCycle(succeeded: false);
                throw;
            }
        }

        internal void EndRefreshCycle(bool succeeded = true)
        {
            _refreshCoordinator.EndRefreshCycle(succeeded);
            OnPropertyChanged(nameof(IsRefreshing));
        }

        private void SetRunAtStartupInternal(bool value)
        {
            _startupTogglePending = false;
            if (_runAtStartup == value)
                return;

            _runAtStartup = value;
        }

        private async Task RefreshDevicesAsync(
            RefreshOrigin origin = RefreshOrigin.Interactive,
            CancellationToken? waitForRerun = null)
        {
            if (_isCleaningUp || IsResettingSettings)
                return;

            if (!_dispatcher.CheckAccess())
            {
                await InvokeOnDispatcherAsync(() => RefreshDevicesAsync(origin, waitForRerun));
                return;
            }

            if (!TryBeginRefreshCycle())
            {
                // CLI and device-triggered routines need the rerun's snapshot. Cancel only this caller's wait
                // when a newer notification supersedes it. The shared device read still belongs to its owner.
                Task cycle = _refreshCoordinator.CurrentCycle;
                _refreshCoordinator.MarkPendingRefresh(origin);
                _logger.Debug("AppViewModel", () => $"{AppConstants.Audio.LogEvents.ViewModel.App.RefreshSkip} | reason=in-progress");
                if (waitForRerun is { } token) await cycle.WaitAsync(token);
                return;
            }

            bool succeeded = false;
            try
            {
                ClearDeviceSwitchFeedback();
                do
                {
                    EnsureRefreshActive();
                    DateTime? loadedSettingsWriteTime = null;
                    string refreshOpId = $"refresh:{Guid.NewGuid():N}";
                    bool fullRefresh = (origin & (RefreshOrigin.Cli | RefreshOrigin.Interactive)) != 0;
                    AppRefreshExecutionResult refreshResult = await AppRefreshCycleCoordinator.ExecuteAsync(
                        new AppRefreshExecutionInput(
                            (origin & RefreshOrigin.Interactive) != 0,
                            fullRefresh,
                            fullRefresh,
                            _shell.IsWindowVisible,
                            _isCleaningUp,
                            OutputCycleDevices.Count),
                        new AppRefreshExecutionDependencies(
                            HasPendingLocalEditsForRefresh,
                            HasSettingsFileChangedAsync,
                            () => _dialogs.ShowAsync(AppDialogRequest.Confirm(
                                "Settings were changed outside the app, and you have unsaved local edits.",
                                DialogText.Captions.ExternalSettingsChangeDetected,
                                AppDialogKind.Warning,
                                "_Reload external settings",
                                "_Keep my edits",
                                AppDialogActionStyle.Destructive)),
                            () => RefreshAvailableDeviceCollectionsAsync(ShutdownToken),
                            async () =>
                            {
                                var loaded = await LoadSettingsForRefreshAsync();
                                loadedSettingsWriteTime = loaded.WriteTime;
                                return loaded.Settings;
                            },
                            settings =>
                            {
                                EnsureRefreshActive();
                                ApplyExternallyReloadedSettings(settings);
                                if (loadedSettingsWriteTime.HasValue)
                                {
                                    lock (_settingsLock)
                                    {
                                        _lastSettingsWriteTime = loadedSettingsWriteTime.Value;
                                    }
                                }
                            },
                            HasUiSettingsDivergedFromCachedSettings,
                            () => _dialogs.ShowAsync(AppDialogRequest.Confirm(
                                "You have unsaved local edits. Refresh can reload saved settings and discard those edits.",
                                DialogText.Captions.UnsavedChanges,
                                AppDialogKind.Warning,
                                "_Reload saved settings",
                                "_Keep my edits",
                                AppDialogActionStyle.Destructive)),
                            GetCachedSettingsSnapshot,
                            GenerateDeviceReferenceFile,
                            () => _deviceCache.Refresh(),
                            () => UpdateMuteFlagsFromSystem("refresh-workflow"),
                            async interactive =>
                            {
                                _audio.InvalidateRecentMixerSnapshotState(refreshProcessMetadata: true);
                                await RefreshMixerAsync(interactive);
                                if (!_isCleaningUp && TryGetActiveMixer() is { } mixer) await mixer.RefreshApplicationRoutingAsync();
                            },
                            () => Volatile.Read(ref _autoSaveDirtyRevision),
                            EnsureRefreshActive),
                        refreshOpId,
                        _logger,
                        ShutdownToken);

                    if (refreshResult.WorkflowOutcome == RefreshWorkflowOutcome.AbortSettingsReloadNull)
                    {
                        _logger.Warning("AppViewModel", () => $"refresh-aborted | opId={refreshOpId} reason=settings-reload-null");
                    }
                }
                while (_refreshCoordinator.TryConsumePendingRefresh(out origin));
                succeeded = true;
            }
            finally
            {
                EndRefreshCycle(succeeded);
            }
        }

        private void EnsureRefreshActive()
        {
            ShutdownToken.ThrowIfCancellationRequested();
            if (_isCleaningUp || IsResettingSettings)
                throw new OperationCanceledException("Refresh lifetime ended.");
        }

        private Task<(Settings Settings, DateTime WriteTime)> LoadSettingsForRefreshAsync()
        {
            return Task.Run(() =>
            {
                EnsureRefreshActive();
                DateTime writeTime = File.GetLastWriteTime(GetSettingsPath());
                return (_settings.LoadSettingsReadOnly(allowRecovery: false), writeTime);
            }, ShutdownToken);
        }

        private Settings? GetCachedSettingsSnapshot()
        {
            lock (_settingsLock)
            {
                return _cachedSettings;
            }
        }

        internal string? GetTrayMenuToggleAppVisibilityHotkey()
        {
            lock (_settingsLock)
            {
                return _cachedSettings?.Hotkeys.App.ToggleAppVisibility;
            }
        }

        internal (string? Output, string? Input) GetTrayMenuSwitchHotkeys()
        {
            lock (_settingsLock)
            {
                return (
                    _cachedSettings?.DeviceSwitching.Output.SwitchHotkey,
                    _cachedSettings?.DeviceSwitching.Input.SwitchHotkey);
            }
        }

        internal (string? QuickMixer, string? QuickDevicePicker) GetTrayMenuQuickPanelHotkeys()
        {
            lock (_settingsLock)
            {
                return (
                    _cachedSettings?.Hotkeys.App.VolumeMixer,
                    _cachedSettings?.Hotkeys.App.QuickDevicePicker);
            }
        }

        private void NotifyUpcomingScheduledRoutines(IReadOnlyList<ScheduledRoutineReminder> reminders)
        {
            if (_isCleaningUp || _backgroundWorkCts.IsCancellationRequested || AppDispatcherHelper.IsDispatcherUnavailable(_dispatcher))
            {
                return;
            }

            _dispatcher.BeginInvoke(() =>
            {
                if (_isCleaningUp || _backgroundWorkCts.IsCancellationRequested)
                {
                    return;
                }

                string[] CurrentNames() => [.. ScheduleTriggerCoordinator.GetCurrentReminders(
                        reminders, GetPersistedRoutineSnapshot(), DateTime.UtcNow)
                    .DistinctBy(static routine => routine.Id, StringComparer.OrdinalIgnoreCase)
                    .Select(static routine => routine.DisplayName)];

                string[] names = CurrentNames();
                // Immediate sends already have a fresh snapshot. Recheck queued reminders
                // if a schedule has changed or its occurrence has passed in the meantime.
                bool queued = false;
                _shell.NotifyUpcomingScheduledRoutines(names, () => !queued ||
                    (!_isCleaningUp && !_backgroundWorkCts.IsCancellationRequested && names.SequenceEqual(CurrentNames())));
                queued = true;
            });
        }

        private Task ExecuteSystemEventRoutineAsync(AudioRoutine routine, CancellationToken token)
        {
            if (routine.TriggerDelaySeconds > 0)
            {
                _routineRuntime.QueueWork(async workToken =>
                {
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(token, workToken);
                    await ExecuteRoutineForResolvedProcessAsync(routine, 0, showOverlay: true,
                        executionSource: "system-event", trackLifetime: false, cancellationToken: linked.Token);
                }, "system-event-delayed");
                return Task.CompletedTask;
            }

            return ExecuteRoutineForResolvedProcessAsync(routine, 0, showOverlay: true,
                executionSource: "system-event", trackLifetime: false, cancellationToken: token);
        }

        private void QueueAutomaticRoutine(AudioRoutine routine, string executionSource, string operation)
        {
            if (_isCleaningUp || ShutdownToken.IsCancellationRequested || AppDispatcherHelper.IsDispatcherUnavailable(_dispatcher))
            {
                return;
            }

            long generation = _routineRuntime.AutomationGeneration;
            _routineRuntime.QueueWork(async workToken =>
            {
                if (_routineRuntime.AutomaticPaused || generation != _routineRuntime.AutomationGeneration || AppDispatcherHelper.IsDispatcherUnavailable(_dispatcher))
                {
                    return;
                }

                try
                {
                    using var linked = CancellationTokenSource.CreateLinkedTokenSource(ShutdownToken, workToken);
                    Task execution = await _dispatcher.InvokeAsync(() =>
                    {
                        if (_routineRuntime.AutomaticPaused || generation != _routineRuntime.AutomationGeneration)
                        {
                            return Task.CompletedTask;
                        }

                        return ExecuteRoutineForResolvedProcessAsync(routine, 0, showOverlay: true, executionSource: executionSource, trackLifetime: false, cancellationToken: linked.Token);
                    }, DispatcherPriority.Normal, linked.Token).Task;
                    await execution;
                }
                catch (OperationCanceledException) when (_isCleaningUp || ShutdownToken.IsCancellationRequested || workToken.IsCancellationRequested || AppDispatcherHelper.IsDispatcherUnavailable(_dispatcher))
                {
                }
                catch (Exception ex)
                {
                    _logger.Error("AppViewModel", () => $"{operation}-failed | routineName={AudioPilot.Logging.LogPrivacy.Label(routine.Name)} reason={ex.GetType().Name}", exception: ex);
                }
            }, operation);
        }

        private Task ExecuteRoutineFromApplicationTrigger(AudioRoutine routine, int processId, CancellationToken cancellationToken)
            => ExecuteRoutineFromApplicationTrigger(
                routine,
                () => ExecuteRoutineForResolvedProcessAsync(
                    routine,
                    processId,
                    showOverlay: routine.Speech == null,
                    executionSource: routine.TriggerKind switch
                    {
                        RoutineTriggerKind.Scheduled => "schedule-range",
                        RoutineTriggerKind.ObsStudio => "obs-studio",
                        RoutineTriggerKind.DeviceActivity => "device-activity",
                        _ => routine.ApplicationTriggerMode switch
                        {
                            ApplicationTriggerMode.WebsiteActive => "website-audio",
                            ApplicationTriggerMode.CaptureActive => "application-recording",
                            ApplicationTriggerMode.PlaybackActive => "application-playback",
                            _ => "application-focus",
                        },
                    }, cancellationToken: cancellationToken));

        private Task ExecuteRoutineFromApplicationTrigger(AudioRoutine routine, Func<Task> executeRoutineAsync)
        {
            ArgumentNullException.ThrowIfNull(routine);
            ArgumentNullException.ThrowIfNull(executeRoutineAsync);

            long generation = _routineRuntime.AutomationGeneration;
            return _dispatcher.InvokeAsync(async () =>
            {
                if (_routineRuntime.AutomaticPaused || generation != _routineRuntime.AutomationGeneration) return;
                if (!routine.Enabled)
                {
                    return;
                }

                if (!routine.HasExecutionTarget)
                {
                    return;
                }

                await executeRoutineAsync();
            }).Task.Unwrap();
        }

        private void UpdateAutomaticRoutineTriggerStates()
        {
            if (Services.Updates.AppUpdateLifecycleSession.Current?.StartupBlocked == true) return;
            _routineRuntime.UpdateAutomaticTriggers();
            RefreshRoutineRuntimeTriggers();
        }
    }
}
