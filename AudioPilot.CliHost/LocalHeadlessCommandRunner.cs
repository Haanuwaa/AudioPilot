using AudioPilot.Cli;
using AudioPilot.Constants;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Diagnostics;
using AudioPilot.Services.UI;
namespace AudioPilot.CliHost
{
    internal sealed partial class LocalHeadlessCommandRunner : IDisposable, ICliCommandRuntime
    {
        // Headless commands run on the CLI worker. Adapt their synchronous file operations
        // here so the GUI must implement the asynchronous, coordinated write path.
        Task<CliExecutionResult> ICliCommandRuntime.SetRoutineEnabledAsync(string routineSelector, bool enabled, bool jsonOutput, bool redactOutput) =>
            Task.FromResult(SetRoutineEnabled(routineSelector, enabled, jsonOutput, redactOutput));

        Task<CliExecutionResult> ICliCommandRuntime.CreateRoutineAsync(string path, bool allowAnyPath, bool jsonOutput, bool redactOutput) =>
            Task.FromResult(CreateRoutine(path, allowAnyPath, jsonOutput, redactOutput));

        Task<CliExecutionResult> ICliCommandRuntime.UpdateRoutineAsync(string routineSelector, string path, bool allowAnyPath, bool jsonOutput, bool redactOutput) =>
            Task.FromResult(UpdateRoutine(routineSelector, path, allowAnyPath, jsonOutput, redactOutput));

        Task<CliExecutionResult> ICliCommandRuntime.DeleteRoutineAsync(string routineSelector, bool jsonOutput, bool redactOutput) =>
            Task.FromResult(DeleteRoutine(routineSelector, jsonOutput, redactOutput));

        Task<CliExecutionResult> ICliCommandRuntime.ImportRoutinesAsync(string path, bool replaceImport, bool allowAnyPath, bool jsonOutput, bool redactOutput) =>
            Task.FromResult(ImportRoutines(path, replaceImport, allowAnyPath, jsonOutput, redactOutput));

        Task<(bool Success, string Output)> ICliCommandRuntime.AddCycleDeviceAsync(bool output, string deviceId, bool jsonOutput, bool redactOutput) =>
            Task.FromResult(AddCycleDevice(output, deviceId, jsonOutput, redactOutput));

        Task<(bool Success, string Output)> ICliCommandRuntime.RemoveCycleDeviceAsync(bool output, string deviceId, bool jsonOutput, bool redactOutput) =>
            Task.FromResult(RemoveCycleDevice(output, deviceId, jsonOutput, redactOutput));

        Task<(bool Success, string Output)> ICliCommandRuntime.ReorderCycleAsync(bool output, IReadOnlyList<string> deviceIds, bool jsonOutput, bool redactOutput) =>
            Task.FromResult(ReorderCycle(output, deviceIds, jsonOutput, redactOutput));

        Task<(bool Updated, string? Error)> ICliCommandRuntime.SetConfigAsync(string key, string value) =>
            Task.FromResult(SetConfig(key, value));

        Task<(bool Success, string Output)> ICliCommandRuntime.ExportLogsAsync(string path, bool allowAnyPath, CliDiagnosticsExportDetailLevel detailLevel, bool jsonOutput, bool redactOutput) =>
            Task.FromResult(ExportLogs(path, allowAnyPath, detailLevel, jsonOutput, redactOutput));

        Task<(bool Success, string Output)> ICliCommandRuntime.ExportRoutinesAsync(string path, bool allowAnyPath, bool jsonOutput, bool redactOutput) =>
            Task.FromResult(ExportRoutines(path, allowAnyPath, jsonOutput, redactOutput));

        Task<(bool Success, string Output)> ICliCommandRuntime.ExportConfigAsync(string path, bool allowAnyPath, bool jsonOutput, bool redactOutput) =>
            Task.FromResult(ExportConfig(path, allowAnyPath, jsonOutput, redactOutput));

        Task<(bool Success, string Output)> ICliCommandRuntime.ImportConfigAsync(string path, bool replaceImport, bool allowAnyPath, bool jsonOutput, bool redactOutput) =>
            Task.FromResult(ImportConfig(path, replaceImport, allowAnyPath, jsonOutput, redactOutput));

        internal sealed record AudioOverrides(
            Func<bool?>? GetDefaultPlaybackMute = null,
            Func<bool, ScopeMute>? ReadScopeMute = null,
            Func<bool?>? GetDefaultCaptureMute = null,
            Func<(string? DeviceId, string? DeviceName)>? GetDefaultPlaybackDeviceSnapshot = null,
            Func<(bool Success, float Percent, bool Muted)>? GetDefaultPlaybackVolume = null,
            Func<(bool Success, float Percent, bool Muted)>? GetDefaultCaptureVolume = null,
            Func<string, (bool Success, float Percent, bool Muted)>? GetPlaybackVolumeByDeviceId = null,
            Func<string, (bool Success, float Percent, bool Muted)>? GetCaptureVolumeByDeviceId = null,
            Func<bool, bool>? TrySetPlaybackMute = null,
            Func<bool, bool>? TrySetMicrophoneMute = null,
            Func<float, (bool Success, float Percent, bool Muted)>? TrySetPlaybackVolume = null,
            Func<float, (bool Success, float Percent, bool Muted)>? TrySetCaptureVolume = null,
            Func<string, float, (bool Success, float Percent, bool Muted)>? TrySetPlaybackVolumeByDeviceId = null,
            Func<string, float, (bool Success, float Percent, bool Muted)>? TrySetCaptureVolumeByDeviceId = null,
            Func<bool>? TryToggleListenToInput = null,
            Func<bool, bool>? TrySetListenToInput = null,
            Func<(bool? Enabled, string? MonitorTargetOutputDeviceName)>? GetListenStatusSnapshot = null,
            Func<List<CycleDevice>>? GetActiveOutputDeviceInfos = null,
            Func<List<CycleDevice>>? GetActiveInputDeviceInfos = null,
            Func<string?>? GetCurrentOutputDeviceId = null,
            Func<string?>? GetCurrentInputDeviceId = null,
            Func<string>? GetLogRootDirectory = null,
            Func<uint, string, string, string?, ProcessAudioDeviceSwitchResult>? SwitchApplicationOutputDeviceDetailedAsync = null,
            Func<uint, string, string, string?, ProcessAudioDeviceSwitchResult>? SwitchApplicationInputDeviceDetailedAsync = null,
            Func<string, bool, bool, bool, bool, string?, (bool Success, string? DeviceName)>? SwitchAudioDeviceAsync = null,
            Func<string, string, string?, (bool Success, string? DeviceName)>? SwitchInputDeviceToAsync = null,
            Func<bool>? HasDefaultInputDevice = null,
            Func<Action, IDisposable>? SubscribeDeviceStateChanged = null,
            Func<int, Task>? DelayAsync = null,
            ApplicationRoutingOperations? ApplicationRouting = null,
            Action<AudioDeviceService>? ApplyOutputPolicy = null);

        private sealed class DelegateDisposable(Action dispose) : IDisposable
        {
            private Action? _dispose = dispose;

            public void Dispose()
            {
                Interlocked.Exchange(ref _dispose, null)?.Invoke();
            }
        }

        internal sealed record RuntimeServiceFactories(
            Func<SettingsService>? CreateSettingsService = null,
            Func<StartupService>? CreateStartupService = null,
            Func<AudioDeviceService>? CreateAudioService = null,
            Func<BluetoothReconnectCoordinator>? CreateBluetoothReconnectCoordinator = null,
            Func<IRoutineProcessSnapshotProvider>? CreateRoutineProcessSnapshotProvider = null,
            Func<WindowPlacementStore>? CreateWindowPlacementService = null);

        private sealed class LazyRuntimeServices : IDisposable
        {
            private readonly Lock _sync = new();
            private readonly Func<SettingsService> _createSettingsService;
            private readonly Func<StartupService> _createStartupService;
            private readonly Func<AudioDeviceService> _createAudioService;
            private readonly Func<BluetoothReconnectCoordinator> _createBluetoothReconnectCoordinator;
            private readonly Logger _logger;
            private readonly Action? _disposeOwner;
            private readonly bool _ownsCoreAudioExecutor;
            private int _disposeStarted;
            private SettingsService? _settingsService;
            private StartupService? _startupService;
            private AudioDeviceService? _audioService;
            private BluetoothReconnectCoordinator? _bluetoothReconnectCoordinator;

            private LazyRuntimeServices(
                Func<SettingsService> createSettingsService,
                Func<StartupService> createStartupService,
                Func<AudioDeviceService> createAudioService,
                Func<BluetoothReconnectCoordinator> createBluetoothReconnectCoordinator,
                Logger logger,
                Action? disposeOwner = null,
                bool ownsCoreAudioExecutor = false)
            {
                _createSettingsService = createSettingsService;
                _createStartupService = createStartupService;
                _createAudioService = createAudioService;
                _createBluetoothReconnectCoordinator = createBluetoothReconnectCoordinator;
                _logger = logger;
                _disposeOwner = disposeOwner;
                _ownsCoreAudioExecutor = ownsCoreAudioExecutor;
            }

            public static LazyRuntimeServices CreateDefault(RuntimeServiceFactories? factories = null, bool ownsCoreAudioExecutor = false, Logger? logger = null)
            {
                Logger resolvedLogger = logger ?? Logger.Instance;
                return new LazyRuntimeServices(
                    factories?.CreateSettingsService ?? (() => new SettingsService(null, null, resolvedLogger)),
                    factories?.CreateStartupService ?? (() => StartupService.CreateForExecutable(ResolveGuiExecutablePath())),
                    factories?.CreateAudioService ?? (() => new AudioDeviceService()),
                    factories?.CreateBluetoothReconnectCoordinator ?? (() => new BluetoothReconnectCoordinator(new BluetoothReconnectService(), resolvedLogger)),
                    resolvedLogger,
                    ownsCoreAudioExecutor: ownsCoreAudioExecutor);
            }

            public static LazyRuntimeServices CreateFromBundle(AppRuntimeServiceBundle runtimeServices, Logger? logger = null)
            {
                ArgumentNullException.ThrowIfNull(runtimeServices);
                return new LazyRuntimeServices(
                    () => runtimeServices.SettingsService,
                    () => runtimeServices.StartupService,
                    () => runtimeServices.AudioService,
                    () => runtimeServices.BluetoothReconnectCoordinator.Value,
                    logger ?? Logger.Instance,
                    runtimeServices.Dispose);
            }

            public SettingsService GetSettingsService() => GetOrCreate(ref _settingsService, _createSettingsService);
            public StartupService GetStartupService() => GetOrCreate(ref _startupService, _createStartupService);
            public AudioDeviceService GetAudioService()
            {
                AudioDeviceService service = GetOrCreate(ref _audioService, _createAudioService);
                service.AwaitPostSwitchCompletion = true;
                return service;
            }
            public BluetoothReconnectCoordinator GetBluetoothReconnectCoordinator() => GetOrCreate(ref _bluetoothReconnectCoordinator, _createBluetoothReconnectCoordinator);

            public void Dispose()
            {
                if (Interlocked.Exchange(ref _disposeStarted, 1) != 0)
                {
                    return;
                }

                if (_disposeOwner != null)
                {
                    _disposeOwner();
                    return;
                }
                try
                {
                    _audioService?.Dispose();
                }
                finally
                {
                    try { _bluetoothReconnectCoordinator?.StopDriverWorker(); } catch { }
                    try { BluetoothAssociationEndpointSource.DisposeWatcherCache(_logger); } catch { }
                    if (_ownsCoreAudioExecutor)
                    {
                        try { ComThreadingHelper.DisposeCoreAudioExecutor(); } catch { }
                    }
                }
            }

            private TService GetOrCreate<TService>(ref TService? service, Func<TService> factory)
                where TService : class
            {
                ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposeStarted) != 0, typeof(LazyRuntimeServices));

                if (service != null)
                {
                    return service;
                }

                lock (_sync)
                {
                    ObjectDisposedException.ThrowIf(_disposeStarted != 0, typeof(LazyRuntimeServices));
                    service ??= factory();
                    return service;
                }
            }
        }


        private readonly LazyRuntimeServices _runtimeServices;
        private readonly IRoutineProcessSnapshotProvider _routineProcessSnapshotProvider;
        private readonly AudioOverrides? _audioOverrides;
        private readonly Logger _logger;
        private Settings? _commandSettings;
        private int _commandActive;
        private string[]? _appliedOutputRoles;
        private string[]? _appliedInputRoles;
        private (bool Output, bool Input) _appliedMuteScopes;
        private readonly ExecutionHistoryService _executionHistory = new();
        private readonly CancellationTokenSource _lifetimeCts = new();
        private int _disposeStarted;
        private readonly AdvancedTuningState _advancedTuning = new();

        private Settings LoadSettings(bool readOnly = false)
        {
            Settings settings = _commandSettings ?? (readOnly ? SettingsService.LoadSettingsReadOnly() : SettingsService.LoadSettings());
            _logger.ApplyLogLevel(settings);
            _advancedTuning.Apply(settings.AdvancedTuning);
            return settings;
        }

        public LocalHeadlessCommandRunner()
            : this(ownsCoreAudioExecutor: false)
        {
        }

        internal LocalHeadlessCommandRunner(bool ownsCoreAudioExecutor, bool logPolicyApplied = false)
            : this(LazyRuntimeServices.CreateDefault(ownsCoreAudioExecutor: ownsCoreAudioExecutor), new RoutineProcessSnapshotProvider(Logger.Instance), null, logPolicyApplied: logPolicyApplied)
        {
        }

        internal LocalHeadlessCommandRunner(AppRuntimeServiceBundle runtimeServices, AudioOverrides? audioOverrides = null)
            : this(LazyRuntimeServices.CreateFromBundle(runtimeServices), new RoutineProcessSnapshotProvider(Logger.Instance), audioOverrides)
        {
        }

        internal LocalHeadlessCommandRunner(RuntimeServiceFactories runtimeServiceFactories, AudioOverrides? audioOverrides = null, MediaPlaybackService? mediaPlaybackService = null, Logger? logger = null)
            : this(
                LazyRuntimeServices.CreateDefault(runtimeServiceFactories, logger: logger),
                runtimeServiceFactories.CreateRoutineProcessSnapshotProvider?.Invoke() ?? new RoutineProcessSnapshotProvider(logger ?? Logger.Instance),
                audioOverrides, logger)
        {
            if (mediaPlaybackService != null) _mediaPlaybackService = new Lazy<MediaPlaybackService>(mediaPlaybackService);
            _createWindowPlacement = runtimeServiceFactories.CreateWindowPlacementService;
        }

        private readonly bool _logPolicyApplied;

        private LocalHeadlessCommandRunner(
            LazyRuntimeServices runtimeServices,
            IRoutineProcessSnapshotProvider routineProcessSnapshotProvider,
            AudioOverrides? audioOverrides,
            Logger? logger = null,
            bool logPolicyApplied = false)
        {
            _runtimeServices = runtimeServices;
            _routineProcessSnapshotProvider = routineProcessSnapshotProvider;
            _audioOverrides = audioOverrides;
            _logger = logger ?? Logger.Instance;
            _logPolicyApplied = logPolicyApplied;
            _mediaSeekService = new Lazy<MediaSeekService>(() => new MediaSeekService(logger: _logger));
            _mediaPlaybackService = new Lazy<MediaPlaybackService>(() => new MediaPlaybackService(logger: _logger));
        }

        private SettingsService SettingsService => _runtimeServices.GetSettingsService();
        private StartupService StartupService => _runtimeServices.GetStartupService();

        internal static string ResolveGuiExecutablePath()
        {
            return Path.Combine(AppContext.BaseDirectory, $"{AppConstants.Identity.AppName}.exe");
        }
        private AudioDeviceService? _commandAudio;
        private AudioDeviceService AudioService => _commandAudio ??= GetConfiguredAudioService(_commandSettings ?? LoadSettings());

        private AudioDeviceService GetConfiguredAudioService(Settings settings)
        {
            AudioDeviceService service = _runtimeServices.GetAudioService();
            var output = settings.DeviceSwitching.Output.SwitchRoles;
            var input = settings.DeviceSwitching.Input.SwitchRoles;
            var scopes = (Output: settings.DeviceSwitching.Output.MuteAllDefaults, Input: settings.DeviceSwitching.Input.MuteAllDefaults);
            if (_appliedOutputRoles == null || _appliedInputRoles == null || _appliedMuteScopes != scopes
                || !_appliedOutputRoles.SequenceEqual(output) || !_appliedInputRoles.SequenceEqual(input))
            {
                service.UpdateRoleConfiguration(output, input, scopes.Output, scopes.Input);
                _appliedMuteScopes = scopes;
                _appliedOutputRoles = [.. output];
                _appliedInputRoles = [.. input];
            }
            service.ConfigureOutputVolumeCaps(settings.DeviceSwitching.Output.CycleDevices);
            return service;
        }
        private BluetoothReconnectCoordinator BluetoothReconnectCoordinator => _runtimeServices.GetBluetoothReconnectCoordinator();

        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposeStarted, 1) != 0)
            {
                return;
            }

            _lifetimeCts.Cancel();
            try
            {
                _runtimeServices.Dispose();
            }
            finally
            {
                _lifetimeCts.Dispose();
            }
        }

        public async Task<CliExecutionResult> ExecuteAsync(CliCommand command)
        {
            ObjectDisposedException.ThrowIf(Volatile.Read(ref _disposeStarted) != 0, this);
            if (Interlocked.CompareExchange(ref _commandActive, 1, 0) != 0)
                throw new InvalidOperationException("A headless runner can execute only one command at a time.");
            try
            {
                if (command.Action is not (CliAction.Help or CliAction.Version or CliAction.Completion or CliAction.ConfigList or CliAction.ConfigImport or CliAction.ConfigImportPreview or CliAction.RuntimeList or CliAction.Show or CliAction.Hide or CliAction.Exit or CliAction.StartupOpen or CliAction.StartupStatus or CliAction.NetworkList or CliAction.Update or CliAction.WindowStatus or CliAction.MediaPlayPause or CliAction.MediaPlay or CliAction.MediaPause or CliAction.MediaNextTrack or CliAction.MediaPreviousTrack or CliAction.MediaStatus or CliAction.None)
                    && !(command.Action == CliAction.ConfigValidate && !string.IsNullOrWhiteSpace(command.Key)))
                {
                    _commandSettings = LoadSettings(readOnly: !CliHostRuntime.RequiresMutationLease(command) || command.Action is CliAction.WindowSet or CliAction.WindowReset);
                }
                else if (command.Action is CliAction.ConfigImport or CliAction.ConfigImportPreview or CliAction.ConfigValidate or CliAction.RuntimeList or CliAction.StartupOpen)
                {
                    try
                    {
                        _logger.ApplyLogLevel(SettingsService.LoadSettingsReadOnly());
                    }
                    catch (Exception ex)
                    {
                        _logger.Debug("LocalHeadlessCommandRunner", () => $"headless-log-level-load-skipped | error={ex.GetType().Name}", nameof(ExecuteAsync));
                    }
                }
                else if (!_logPolicyApplied && command.Action is CliAction.StartupStatus or CliAction.NetworkList or CliAction.Update or CliAction.WindowStatus or CliAction.MediaPlayPause or CliAction.MediaPlay or CliAction.MediaPause or CliAction.MediaNextTrack or CliAction.MediaPreviousTrack or CliAction.MediaStatus)
                {
                    CliHostRuntime.ApplyReadOnlyLogPolicy(_logger);
                }
                return await CliCommandExecutor.ExecuteAsync(command, this).ConfigureAwait(false);
            }
            finally
            {
                _commandAudio = null;
                _commandSettings = null;
                _appliedOutputRoles = null;
                _appliedInputRoles = null;
                Volatile.Write(ref _commandActive, 0);
            }
        }

        private CancellationToken GetLifetimeToken()
        {
            try
            {
                return _lifetimeCts.Token;
            }
            catch (ObjectDisposedException)
            {
                return new CancellationToken(canceled: true);
            }
        }

        public Task<CliExecutionResult> ExecuteUpdateAsync(CliCommand command) => Services.Updates.UpdateCommandService.ExecuteAsync(command, null, GetLifetimeToken());

        public void ShowWindow()
        {
        }

        public void HideWindow()
        {
        }

    }
}
