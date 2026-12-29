using System.Collections.Concurrent;
using AudioPilot.Constants;
using AudioPilot.Logging;
using AudioPilot.Models;
using NAudio.CoreAudioApi;
using NRole = NAudio.CoreAudioApi.Role;

namespace AudioPilot.Services.Audio
{
    internal interface IProcessAudioRouter
    {
        ProcessAudioRoutingResult TrySetProcessDevice(uint processId, DataFlow flow, string targetDeviceId, IReadOnlyList<NRole> roles);
        ProcessAudioRoutingResult TryClearProcessDevice(uint processId, DataFlow flow, IReadOnlyList<NRole> roles);
        ApplicationDevicePreference ReadProcessPreference(uint processId, DataFlow flow, IReadOnlyList<NRole> roles) => default;
        ProcessAudioRoutingWrite WriteProcessPreference(uint processId, DataFlow flow, IReadOnlyList<NRole> roles, string? deviceId)
        {
            var result = deviceId == null ? TryClearProcessDevice(processId, flow, roles) : TrySetProcessDevice(processId, flow, deviceId, roles);
            return new(result, result != ProcessAudioRoutingResult.Failed);
        }
    }

    internal readonly record struct PerAppAudioRoutingResetResult(bool Success, bool HadAssignments);

    internal enum InputListenApplyStatus
    {
        NotApplied,
        AppliedUnverified,
        AppliedVerified,
        Superseded,
        NewerCommand,
    }

    // Each temporary change owns a distinct instance, even when two routines write the same values.
    internal sealed class InputListenRestore(bool enabled, string? renderTargetId)
    {
        private int _checkQueued;
        internal bool Enabled { get; } = enabled;
        internal string? RenderTargetId { get; } = renderTargetId;
        internal bool ChangedExternally { get; set; }
        internal bool TryQueueCheck() => Interlocked.Exchange(ref _checkQueued, 1) == 0;
        internal void ClearQueuedCheck() => Volatile.Write(ref _checkQueued, 0);
    }

    internal readonly record struct InputListenStateChangeResult(
        InputListenApplyStatus Status,
        bool Enabled,
        string? Error,
        string? InputDeviceId = null,
        string? InputDeviceName = null,
        string? MonitorOutputDeviceId = null,
        string? MonitorOutputDeviceName = null)
    {
        public bool Applied => Status is InputListenApplyStatus.AppliedVerified or InputListenApplyStatus.AppliedUnverified;
        public bool Verified => Status == InputListenApplyStatus.AppliedVerified;
    }

    internal interface IPerAppAudioRoutingResetter
    {
        PerAppAudioRoutingResetResult TryResetAll();
    }

    internal readonly record struct ProcessAudioDeviceSwitchResult(ProcessAudioRoutingResult Result, string? DeviceName, bool Changed = false)
    {
        public bool Success => Result != ProcessAudioRoutingResult.Failed;
    }

    internal sealed class AudioPolicyProcessAudioRouter : IProcessAudioRouter
    {
        public ApplicationDevicePreference ReadProcessPreference(uint processId, DataFlow flow, IReadOnlyList<NRole> roles) =>
            AudioPolicyConfig.ReadProcessPreference(processId, flow, roles);

        public ProcessAudioRoutingWrite WriteProcessPreference(uint processId, DataFlow flow, IReadOnlyList<NRole> roles, string? deviceId) =>
            AudioPolicyConfig.WriteProcessPreference(processId, flow, roles, deviceId);

        public ProcessAudioRoutingResult TrySetProcessDevice(uint processId, DataFlow flow, string targetDeviceId, IReadOnlyList<NRole> roles)
        {
            return AudioPolicyConfig.TrySetProcessDefaultDevice(processId, flow, roles, targetDeviceId);
        }

        public ProcessAudioRoutingResult TryClearProcessDevice(uint processId, DataFlow flow, IReadOnlyList<NRole> roles)
        {
            return AudioPolicyConfig.TryClearProcessDefaultDevice(processId, flow, roles);
        }
    }

    public partial class AudioDeviceService : IAudioDeviceEnumerator, IDisposable, IAsyncDisposable
    {
        internal static Action<bool>? SetMicrophoneMuteOverrideForTests { get; set; }
        internal static Action<bool>? SetPlaybackMuteOverrideForTests { get; set; }
        private static bool? _microphoneMuteStateForTests;
        private static bool? _playbackMuteStateForTests;

        public event Action? DeviceStateChanged;
        public event Action<AudioMixerMode>? AudioSessionCreated;
        internal event Action<AudioSessionLifecycleSignal>? AudioSessionLifecycleChanged;
        internal event Action<DataFlow, NRole>? DefaultAudioDeviceChanged;
        internal event Action? DefaultMicrophoneRolesChanged;

        private readonly MMDeviceEnumerator _enumerator;
        private readonly TimeProvider? _timeProvider;
        private readonly Logger _logger;
        private readonly Func<DeviceCacheHelper?> _deviceCacheAccessor;
        private readonly ReaderWriterLockSlim _enumeratorLock = new();
        private readonly SwitchExecutionCoordinator _switchExecutionCoordinator = new();
        private long _outputSwitchRevision;
        private long _inputSwitchRevision;
        internal bool AwaitPostSwitchCompletion { get; set; }
        internal volatile bool KeepMuteStateWhenSwitching = true;
        private readonly Lock _outputPolicySync = new();
        private volatile CycleDevice[] _outputVolumeCaps = [];
        private readonly List<CycleDevice> _pendingStereoRecenterTargets = [];
        internal Func<bool, bool?, bool?>? ResolveSwitchMuteOverride { get; set; }
        private long _microphoneMuteRevision;
        private long _playbackMuteRevision;
        private const int DeferredProcessOutputLogEvery = 10;
        private const int DeferredProcessOutputLogCounterCapacity = 128;
        private static readonly NRole[] DefaultOutputRoles =
        [
            NRole.Multimedia,
            NRole.Communications,
            NRole.Console
        ];
        private static readonly NRole[] DefaultInputRoles =
        [
            NRole.Console,
            NRole.Communications,
            NRole.Multimedia
        ];
        private readonly AudioRoleConfiguration _roleConfiguration = new(DefaultOutputRoles, DefaultInputRoles);
        private readonly AudioDeviceRoleConfigurationHelper _roleConfigurationHelper;
        private readonly LogCooldownGate _debugLogCooldown = new(AppConstants.Timing.AudioDeviceQueryLogCooldownMs);
        private readonly BoundedLogOccurrenceCounter _deferredProcessOutputLogCounts = new(DeferredProcessOutputLogCounterCapacity);

        private readonly AudioSessionService _sessionService;
        private readonly VolumeControlService _volumeService;
        private readonly AudioDeviceSessionProcessResolver _sessionProcessResolver;
        private readonly AudioDeviceListenStateHelper _listenStateHelper;
        private readonly AudioDeviceEndpointQueryHelper _endpointQueryHelper;
        private readonly AudioDeviceSessionMonitoringCoordinatorFacade _sessionMonitoringFacade;
        private readonly AudioDeviceProcessRoutingHelper _processRoutingHelper;
        private readonly IInputListenPropertyWriter _inputListenPropertyWriter;
        private readonly IInputListenPropertyReader _inputListenPropertyReader;
        private readonly IInputListenAudioDeviceResolver _inputListenDeviceResolver;
        private readonly IProcessAudioRouter _processAudioRouter;
        private readonly IPerAppAudioRoutingResetter _perAppAudioRoutingResetter;

        private volatile bool _disposed;

        internal ConcurrentDictionary<int, Task> BackgroundTasksForTests => _backgroundTasks;
        private readonly Lock _disposeSync = new();
        private Task? _disposeTask;

        private readonly SessionMonitorCoordinator _playbackSessionMonitorCoordinator;
        private readonly SessionMonitorCoordinator _recordingSessionMonitorCoordinator;
        private readonly AudioDeviceBackgroundWorkHelper _backgroundWorkHelper;
        private readonly AudioDeviceNotificationRegistrationHelper _notificationRegistrationHelper;
        private readonly AudioDeviceResumeRecoveryHelper _resumeRecoveryHelper;
        private readonly AudioDeviceResumeRecoveryCoordinator _resumeRecoveryCoordinator;
        private readonly Action _outputSwitchCompletionSessionMonitoringUpdate;
        private readonly CancellationTokenSource _backgroundWorkCts = new();
        private readonly ConcurrentDictionary<int, Task> _backgroundTasks = new();
        private int _backgroundTaskId;
        private readonly DeviceStateMetricsTracker _deviceStateMetricsTracker = new();
        private readonly TaskCompletionSource<bool> _disposeStartedCompletionSource = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly TaskCompletionSource<bool> _disposeCleanupBarrierCompletionSource = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private readonly Func<Task>? _sessionMonitoringDrainOverride;
        private readonly Func<CancellationToken, Task> _waitForSessionInitializationAsync;

        public AudioDeviceService()
            : this(new InputListenPropertyWriter(Logger.Instance))
        {
        }

        internal AudioDeviceService(
            IInputListenPropertyWriter inputListenPropertyWriter,
            IInputListenPropertyReader? inputListenPropertyReader = null,
            IInputListenAudioDeviceResolver? inputListenDeviceResolver = null,
            IProcessAudioRouter? processAudioRouter = null,
            IPerAppAudioRoutingResetter? perAppAudioRoutingResetter = null,
            Func<IAudioDeviceEnumerator, AudioSessionService>? audioSessionServiceFactory = null,
            Action? outputSwitchCompletionSessionMonitoringUpdate = null,
            Func<Task>? sessionMonitoringDrainOverride = null,
            Logger? logger = null,
            Func<DeviceCacheHelper?>? deviceCacheAccessor = null,
            Func<CancellationToken, Task>? waitForSessionInitializationAsync = null,
            TimeProvider? timeProvider = null)
        {
            _timeProvider = timeProvider;
            _enumerator = new MMDeviceEnumerator();
            _logger = logger ?? Logger.Instance;
            _deviceCacheAccessor = deviceCacheAccessor ?? AudioSessionService.ResolveDeviceCacheOrNull;
            _endpointQueryHelper = new AudioDeviceEndpointQueryHelper(
                _enumerator,
                _enumeratorLock,
                _logger,
                () => _disposed,
                GetConfiguredOutputRolesSnapshot,
                GetConfiguredInputRolesSnapshot,
                LogDebugWithCooldown);
            _inputListenPropertyWriter = inputListenPropertyWriter;
            _inputListenPropertyReader = inputListenPropertyReader ?? new InputListenPropertyReader(_logger);
            _inputListenDeviceResolver = inputListenDeviceResolver ?? new InputListenAudioDeviceResolver(
                () => GetDefaultRecordingDevice(),
                () => TryGetDefaultPlaybackDevice(),
                TryGetPlaybackDeviceById,
                () => ReadActiveDeviceInventory(output: true),
                id => TryGetRecordingDeviceForRoutine(id));
            _listenStateHelper = new AudioDeviceListenStateHelper(
                _logger,
                _inputListenPropertyWriter,
                _inputListenPropertyReader,
                _inputListenDeviceResolver);
            _processAudioRouter = processAudioRouter ?? new AudioPolicyProcessAudioRouter();
            _processRoutingHelper = new AudioDeviceProcessRoutingHelper(_logger, _processAudioRouter, DeferredProcessOutputLogEvery,
                (processId, flow) =>
                {
                    _routineRoutes.Forget(processId, flow == DataFlow.Render);
                    NotifyApplicationRoutingChanged(flow);
                });
            _perAppAudioRoutingResetter = perAppAudioRoutingResetter ?? new RegistryPerAppAudioRoutingResetter(_logger);
            _sessionMonitoringDrainOverride = sessionMonitoringDrainOverride;
            _waitForSessionInitializationAsync = waitForSessionInitializationAsync
                ?? (token => Task.Delay(AppConstants.Timing.SessionInitDelayMs, token));

            Func<IAudioDeviceEnumerator, AudioSessionService> resolvedAudioSessionServiceFactory =
                audioSessionServiceFactory ?? (enumerator => new AudioSessionService(
                    enumerator,
                    _deviceCacheAccessor,
                    _logger,
                    () => PlaybackDetectionRole,
                    () => RecordingDetectionRole));

            _sessionService = resolvedAudioSessionServiceFactory(this);
            _volumeService = new VolumeControlService(
                this,
                _sessionService.GetCachedProcessInfo,
                _sessionService.IsCacheEntryExpired);
            _sessionProcessResolver = new AudioDeviceSessionProcessResolver(
                _logger,
                _sessionService.GetCachedProcessInfo,
                _sessionService.IsCacheEntryExpired);
            _playbackSessionMonitorCoordinator = new SessionMonitorCoordinator(
                _logger,
                AudioMixerMode.Output,
                GetActivePlaybackMonitorEndpoints,
                OnSessionCreated,
                OnEndpointVolumeChanged,
                NotifyAudioSessionLifecycleChanged,
                RunBackgroundWork,
                () => _disposed);
            _recordingSessionMonitorCoordinator = new SessionMonitorCoordinator(
                _logger,
                AudioMixerMode.Input,
                GetActiveCaptureMonitorEndpoints,
                OnSessionCreated,
                OnEndpointVolumeChanged,
                NotifyAudioSessionLifecycleChanged,
                RunBackgroundWork,
                () => _disposed);
            _backgroundWorkHelper = new AudioDeviceBackgroundWorkHelper(_logger, () => _disposed);
            _sessionMonitoringFacade = new AudioDeviceSessionMonitoringCoordinatorFacade(
                _logger,
                _sessionService,
                _playbackSessionMonitorCoordinator,
                _recordingSessionMonitorCoordinator,
                () => _disposed,
                NotifyAudioSessionLifecycleChanged,
                () => _volumeService.IsPostSwitchRestorationActive);
            _volumeService.PostSwitchRestorationChanged += _sessionMonitoringFacade.Update;
            _notificationRegistrationHelper = new AudioDeviceNotificationRegistrationHelper(
                _logger,
                CreateDeviceNotificationSubscription,
                () => _sessionMonitoringFacade.Update(),
                () => _sessionMonitoringFacade.Stop());
            _resumeRecoveryHelper = new AudioDeviceResumeRecoveryHelper(
                _logger,
                () => _disposed,
                () => _notificationRegistrationHelper.IsRegistered,
                RegisterNotificationClient,
                _sessionMonitoringFacade.RecoverAsync,
                resetNotificationClient: UnregisterNotificationClient);
            _resumeRecoveryCoordinator = new AudioDeviceResumeRecoveryCoordinator(
                _logger,
                () => _disposed);
            _outputSwitchCompletionSessionMonitoringUpdate = outputSwitchCompletionSessionMonitoringUpdate ?? _sessionMonitoringFacade.Update;
            _roleConfigurationHelper = new AudioDeviceRoleConfigurationHelper(_roleConfiguration, _logger);

            _logger.Info("AudioDeviceService", "Service initialized with delegated services");
        }

        internal bool TryEnterOutputSwitchGateForTests() => _switchExecutionCoordinator.TryEnterOutput();
        internal void ExitOutputSwitchGateForTests() => _switchExecutionCoordinator.ExitOutputForTests();
        internal bool TryEnterInputSwitchGateForTests() => _switchExecutionCoordinator.TryEnterInput();
        internal void ExitInputSwitchGateForTests() => _switchExecutionCoordinator.ExitInputForTests();
        internal bool IsResumeRecoveryWaitingOnSemaphoreForTests => _resumeRecoveryCoordinator.IsWaitingOnSemaphoreForTests;
        internal int ActiveResumeRecoveryCountForTests => _resumeRecoveryCoordinator.ActiveRecoveryCountForTests;
        internal SemaphoreSlim ResumeRecoverySemaphoreForTests => _resumeRecoveryCoordinator.SemaphoreForTests;
        internal Task WaitForDisposeStartedForTestsAsync() => _disposeStartedCompletionSource.Task;
        internal Task WaitForDisposeCleanupBarrierForTestsAsync() => _disposeCleanupBarrierCompletionSource.Task;
        internal Task WaitForResumeRecoveryDrainedForTestsAsync() => _resumeRecoveryCoordinator.WaitForActiveResumeRecoveryAsync();
        internal void SetResumeRecoveryStateForTests(TaskCompletionSource<bool> completionSource, int activeCount) => _resumeRecoveryCoordinator.SetStateForTests(completionSource, activeCount);
        internal void CompleteOutputSwitchAttemptForTests() => CompleteOutputSwitchAttempt();

        internal void RaiseAudioSessionCreatedForTests(AudioMixerMode mixerMode = AudioMixerMode.Output)
        {
            NotifyAudioSessionCreated(mixerMode);
        }

        internal void RaiseAudioSessionLifecycleChangedForTests(AudioSessionLifecycleSignal signal)
        {
            NotifyAudioSessionLifecycleChanged(signal);
        }

        internal void RaiseDeviceStateChangedForTests()
        {
            OnDeviceStateChange();
        }

        internal void RaiseDefaultPlaybackDeviceChangedForTests()
        {
            OnDeviceSwitchNotification(DataFlow.Render, NRole.Multimedia);
        }

        internal int GetSessionMonitoringConsumerCountForTests(AudioMixerMode mixerMode)
        {
            return _sessionMonitoringFacade.GetConsumerCountForTests(mixerMode);
        }

        internal int GetSessionMonitoringEndpointCountForTests(AudioMixerMode mixerMode)
        {
            return _sessionMonitoringFacade.GetEndpointMonitorCountForTests(mixerMode);
        }

        internal void InvalidateRecentMixerSnapshotState(bool refreshProcessMetadata = false)
        {
            if (refreshProcessMetadata)
            {
                _sessionService.ClearCaches();
            }
            else
            {
                _sessionService.InvalidateRecentMixerSnapshotState();
            }
        }

        public void UpdateRoleConfiguration(IEnumerable<string>? outputRoles, IEnumerable<string>? inputRoles,
            bool muteAllOutputs = false, bool muteAllInputs = true)
        {
            var (configuredOutputs, configuredInputs) = _roleConfigurationHelper.UpdateConfiguration(
                outputRoles,
                inputRoles,
                DefaultOutputRoles,
                DefaultInputRoles);
            _mutePolicy = new(configuredOutputs, configuredInputs, muteAllOutputs, muteAllInputs);
            _sessionService.InvalidateRecentMixerSnapshotState();
        }

        public void ConfigureOutputVolumeCaps(IEnumerable<CycleDevice>? outputCycleDevices)
        {
            if (outputCycleDevices == null)
            {
                lock (_outputPolicySync)
                {
                    CycleDevice[] previous = _outputVolumeCaps;
                    _outputVolumeCaps = [];
                    RecordClearedStereoBalancesLocked(previous, []);
                }
                return;
            }

            List<CycleDevice> snapshot = [];
            bool anyPolicy = false;
            foreach (CycleDevice? device in outputCycleDevices)
            {
                if (device == null || string.IsNullOrWhiteSpace(device.Id))
                {
                    continue;
                }

                decimal? normalizedCap = OutputVolumeCapPolicy.NormalizeCap(device.MaxVolumePercent);
                int? normalizedBalance = OutputStereoBalancePolicy.NormalizeBalance(device.StereoBalancePercent);
                if (normalizedCap.HasValue || normalizedBalance.HasValue)
                {
                    anyPolicy = true;
                }

                snapshot.Add(new CycleDevice
                {
                    Id = device.Id,
                    Name = device.Name,
                    StableId = device.StableId,
                    MaxVolumePercent = normalizedCap,
                    StereoBalancePercent = normalizedBalance,
                });
            }

            CycleDevice[] next = anyPolicy ? [.. snapshot] : [];
            lock (_outputPolicySync)
            {
                CycleDevice[] previous = _outputVolumeCaps;
                _outputVolumeCaps = next;
                RecordClearedStereoBalancesLocked(previous, next);
            }
        }

        internal bool HasOutputPolicies => _outputVolumeCaps.Length > 0;

        internal bool HasPendingStereoRecenter
        {
            get
            {
                lock (_outputPolicySync)
                {
                    return _pendingStereoRecenterTargets.Count > 0;
                }
            }
        }

        private void RecordClearedStereoBalancesLocked(CycleDevice[] previous, CycleDevice[] next)
        {
            // Remove any pending recenter target that now has an explicit non-zero balance again.
            for (int i = _pendingStereoRecenterTargets.Count - 1; i >= 0; i--)
            {
                CycleDevice pending = _pendingStereoRecenterTargets[i];
                if (OutputStereoBalancePolicy.ResolveBalance(next, pending.Id, pending.StableId, pending.Name) != null)
                {
                    _pendingStereoRecenterTargets.RemoveAt(i);
                }
            }

            if (previous.Length == 0)
            {
                return;
            }

            for (int i = 0; i < previous.Length; i++)
            {
                CycleDevice prev = previous[i];
                if (!prev.StereoBalancePercent.HasValue)
                {
                    continue;
                }

                if (OutputStereoBalancePolicy.ResolveBalance(next, prev.Id, prev.StableId, prev.Name) == null
                    && !ContainsMatchingPolicyTarget(_pendingStereoRecenterTargets, prev))
                {
                    _pendingStereoRecenterTargets.Add(new CycleDevice
                    {
                        Id = prev.Id,
                        StableId = prev.StableId,
                        Name = prev.Name,
                        StereoBalancePercent = 1, // sentinel for ResolveBalance lookup
                    });
                }
            }
        }

        private static bool ContainsMatchingPolicyTarget(List<CycleDevice> targets, CycleDevice candidate)
        {
            for (int i = 0; i < targets.Count; i++)
            {
                CycleDevice existing = targets[i];
                if (!string.IsNullOrWhiteSpace(candidate.Id) && string.Equals(existing.Id, candidate.Id, StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }

                if (!string.IsNullOrWhiteSpace(candidate.StableId) && string.Equals(existing.StableId, candidate.StableId, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        private void RemoveHandledPendingRecenterTarget(string? deviceId, string? stableId, string? deviceName)
        {
            lock (_outputPolicySync)
            {
                if (_pendingStereoRecenterTargets.Count == 0)
                {
                    return;
                }

                if (!string.IsNullOrWhiteSpace(deviceId))
                {
                    bool removedById = false;
                    for (int i = _pendingStereoRecenterTargets.Count - 1; i >= 0; i--)
                    {
                        if (string.Equals(_pendingStereoRecenterTargets[i].Id, deviceId, StringComparison.OrdinalIgnoreCase))
                        {
                            _pendingStereoRecenterTargets.RemoveAt(i);
                            removedById = true;
                        }
                    }

                    if (removedById)
                    {
                        return;
                    }
                }

                if (!string.IsNullOrWhiteSpace(stableId))
                {
                    int stableMatchIndex = -1;
                    int stableMatchCount = 0;
                    for (int i = 0; i < _pendingStereoRecenterTargets.Count; i++)
                    {
                        CycleDevice pending = _pendingStereoRecenterTargets[i];
                        if (!string.IsNullOrWhiteSpace(pending.StableId)
                            && string.Equals(pending.StableId, stableId, StringComparison.Ordinal))
                        {
                            stableMatchIndex = i;
                            stableMatchCount++;
                        }
                    }

                    if (stableMatchCount == 1)
                    {
                        _pendingStereoRecenterTargets.RemoveAt(stableMatchIndex);
                        return;
                    }

                    if (stableMatchCount > 1)
                    {
                        return;
                    }
                }

                if (!string.IsNullOrWhiteSpace(deviceName))
                {
                    string trimmedName = deviceName.Trim();
                    int nameMatchIndex = -1;
                    int nameMatchCount = 0;
                    for (int i = 0; i < _pendingStereoRecenterTargets.Count; i++)
                    {
                        CycleDevice pending = _pendingStereoRecenterTargets[i];
                        bool compatibleStable = string.IsNullOrWhiteSpace(stableId)
                            || string.IsNullOrWhiteSpace(pending.StableId)
                            || string.Equals(pending.StableId, stableId, StringComparison.Ordinal);
                        if (compatibleStable
                            && !string.IsNullOrWhiteSpace(pending.Name)
                            && string.Equals(pending.Name.Trim(), trimmedName, StringComparison.OrdinalIgnoreCase))
                        {
                            nameMatchIndex = i;
                            nameMatchCount++;
                        }
                    }

                    if (nameMatchCount == 1)
                    {
                        _pendingStereoRecenterTargets.RemoveAt(nameMatchIndex);
                    }
                }
            }
        }

        public decimal? GetOutputVolumeCap(string? deviceId, string? stableId = null, string? deviceName = null) =>
            OutputVolumeCapPolicy.ResolveCap(_outputVolumeCaps, deviceId, stableId, deviceName);

        public decimal? GetOutputVolumeCap(MMDevice? device) =>
            OutputVolumeCapPolicy.ResolveCap(_outputVolumeCaps, device);

        public int? GetOutputStereoBalance(string? deviceId, string? stableId = null, string? deviceName = null) =>
            OutputStereoBalancePolicy.ResolveBalance(_outputVolumeCaps, deviceId, stableId, deviceName);

        public int? GetOutputStereoBalance(MMDevice? device) =>
            OutputStereoBalancePolicy.ResolveBalance(_outputVolumeCaps, device);

        internal async Task<OutputBalanceSupport> TryGetOutputEndpointBalanceSupportAsync(
            string? deviceId, string? stableId, string? deviceName, CancellationToken cancellationToken)
        {
            if (_disposed)
            {
                return OutputBalanceSupport.Unknown;
            }

            try
            {
                using var cts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                cts.CancelAfter(TimeSpan.FromMilliseconds(250));
                Task<OutputBalanceSupport> probeTask = ComThreadingHelper.RunOnCoreAudioThreadAsync(
                    () => ProbeOutputEndpointBalanceSupportOnCoreAudioThread(deviceId, stableId, deviceName),
                    cts.Token);
                return await probeTask.WaitAsync(cts.Token).ConfigureAwait(false);
            }
            catch
            {
                return OutputBalanceSupport.Unknown;
            }
        }

        private OutputBalanceSupport ProbeOutputEndpointBalanceSupportOnCoreAudioThread(string? deviceId, string? stableId, string? deviceName)
        {
            if (_disposed)
            {
                return OutputBalanceSupport.Unknown;
            }

            MMDevice? device = null;
            try
            {
                if (!string.IsNullOrWhiteSpace(deviceId))
                {
                    MMDevice? byId = TryGetPlaybackDeviceById(deviceId);
                    if (byId != null)
                    {
                        bool isActive = false;
                        try { isActive = byId.State == DeviceState.Active; }
                        catch { }
                        if (isActive)
                        {
                            device = byId;
                        }
                        else
                        {
                            byId.Dispose();
                        }
                    }
                }

                if (device == null && (!string.IsNullOrWhiteSpace(stableId) || !string.IsNullOrWhiteSpace(deviceName)))
                {
                    device = TryResolveUniqueActivePlaybackDevice(stableId, deviceName);
                }

                if (device == null)
                {
                    return OutputBalanceSupport.Unknown;
                }

                if (!AudioDeviceHelper.TryGetEndpointVolume(_logger, device, out var volume, "probe-output-balance-support"))
                {
                    return OutputBalanceSupport.Unknown;
                }

                int channelCount;
                try
                {
                    channelCount = volume.Channels.Count;
                }
                catch
                {
                    return OutputBalanceSupport.Unknown;
                }

                uint? speakerMask = AudioEndpointIdentity.TryGetPhysicalSpeakerMask(device);
                return OutputStereoBalancePolicy.EvaluateBalanceSupport(channelCount, speakerMask);
            }
            catch
            {
                return OutputBalanceSupport.Unknown;
            }
            finally
            {
                device?.Dispose();
            }
        }

        private MMDevice? TryResolveUniqueActivePlaybackDevice(string? stableId, string? deviceName)
        {
            using MMDeviceCollection? devices = GetActivePlaybackDevices();
            if (devices == null)
            {
                return null;
            }

            string? trimmedName = string.IsNullOrWhiteSpace(deviceName) ? null : deviceName.Trim();
            MMDevice? stableMatch = null;
            bool stableAmbiguous = false;
            MMDevice? nameMatch = null;
            bool nameAmbiguous = false;

            try
            {
                for (int i = 0; i < devices.Count; i++)
                {
                    MMDevice candidate = devices[i];
                    bool kept = false;
                    try
                    {
                        string? candidateStable = AudioEndpointIdentity.TryGetStableId(candidate);
                        if (!string.IsNullOrWhiteSpace(stableId)
                            && string.Equals(candidateStable, stableId, StringComparison.Ordinal))
                        {
                            if (!stableAmbiguous)
                            {
                                if (stableMatch == null)
                                {
                                    stableMatch = candidate;
                                    kept = true;
                                }
                                else
                                {
                                    stableAmbiguous = true;
                                    stableMatch.Dispose();
                                    stableMatch = null;
                                }
                            }
                        }
                        else if (trimmedName != null
                            && (string.IsNullOrWhiteSpace(stableId) || string.IsNullOrWhiteSpace(candidateStable))
                            && string.Equals(candidate.FriendlyName?.Trim(), trimmedName, StringComparison.OrdinalIgnoreCase))
                        {
                            if (!nameAmbiguous)
                            {
                                if (nameMatch == null)
                                {
                                    nameMatch = candidate;
                                    kept = true;
                                }
                                else
                                {
                                    nameAmbiguous = true;
                                    nameMatch.Dispose();
                                    nameMatch = null;
                                }
                            }
                        }
                    }
                    catch
                    {
                    }

                    if (!kept)
                    {
                        candidate.Dispose();
                    }
                }

                if (stableMatch != null && !stableAmbiguous)
                {
                    nameMatch?.Dispose();
                    nameMatch = null;
                    MMDevice result = stableMatch;
                    stableMatch = null;
                    return result;
                }

                if (string.IsNullOrWhiteSpace(stableId) || !stableAmbiguous)
                {
                    if (nameMatch != null && !nameAmbiguous)
                    {
                        MMDevice result = nameMatch;
                        nameMatch = null;
                        return result;
                    }
                }

                return null;
            }
            finally
            {
                stableMatch?.Dispose();
                nameMatch?.Dispose();
            }
        }

        internal readonly record struct OutputPolicyResult(int Updated, int Compliant, int Failed);

        internal bool TryClampActiveOutputDevicesToCaps(string reason) => ApplyActiveOutputPolicies(reason).Updated != 0;

        internal OutputPolicyResult ApplyActiveOutputPolicies(string reason)
        {
            CycleDevice[] policies;
            CycleDevice[] pendingRecenters;
            lock (_outputPolicySync)
            {
                policies = _outputVolumeCaps;
                pendingRecenters = _pendingStereoRecenterTargets.Count > 0 ? [.. _pendingStereoRecenterTargets] : [];
            }

            if ((policies.Length == 0 && pendingRecenters.Length == 0) || _disposed)
            {
                return default;
            }

            int updated = 0, compliant = 0, failed = 0;
            ComThreadingHelper.RunOnCoreAudioThread(() =>
            {
                using MMDeviceCollection? devices = GetActivePlaybackDevices();
                if (devices == null)
                {
                    failed++;
                    return;
                }

                for (int index = 0; index < devices.Count; index++)
                {
                    MMDevice? device = null;
                    try
                    {
                        device = devices[index];
                        if (device == null)
                        {
                            continue;
                        }

                        string? deviceId = null;
                        string? stableId = null;
                        string? friendlyName = null;
                        try { deviceId = device.ID; } catch { }
                        try { stableId = AudioEndpointIdentity.TryGetStableId(device); } catch { }
                        try { friendlyName = device.FriendlyName; } catch { }

                        decimal? cap = OutputVolumeCapPolicy.ResolveCap(policies, deviceId, stableId, friendlyName);
                        int? balance = OutputStereoBalancePolicy.ResolveBalance(policies, deviceId, stableId, friendlyName);
                        bool shouldRecenter = !balance.HasValue && pendingRecenters.Length > 0
                            && OutputStereoBalancePolicy.ResolveBalance(pendingRecenters, deviceId, stableId, friendlyName) != null;
                        if (!cap.HasValue && !balance.HasValue && !shouldRecenter)
                        {
                            continue;
                        }

                        if (!AudioDeviceHelper.TryGetEndpointVolume(_logger, device, out var volume, reason))
                        {
                            failed++;
                            continue;
                        }

                        uint? speakerMask = (balance is int b && b != 0) || shouldRecenter
                            ? AudioEndpointIdentity.TryGetPhysicalSpeakerMask(device)
                            : null;

                        bool changed = false;
                        if (cap is decimal capPercent && volume.MasterVolumeLevelScalar * 100f > (float)capPercent + 0.05f)
                        {
                            if (!EndpointVolumeOperations.TryApplyEndpointVolume(volume, (float)capPercent, muteAtZero: false,
                                unmuteAboveZero: false, out _, maxVolumePercent: capPercent, stereoBalancePercent: balance, physicalSpeakerMask: speakerMask))
                            {
                                failed++;
                                continue;
                            }
                            changed = true;
                        }
                        if ((shouldRecenter || balance is not null and not 0)
                            && OutputStereoBalancePolicy.EvaluateBalanceSupport(volume.Channels.Count, speakerMask) != OutputBalanceSupport.Supported)
                        {
                            failed++;
                            continue;
                        }
                        if (shouldRecenter || (!changed && balance is not null and not 0))
                        {
                            changed |= OutputStereoBalancePolicy.TryApplyStereoBalance(volume, balance ?? 0, physicalSpeakerMask: speakerMask);
                            if (shouldRecenter) RemoveHandledPendingRecenterTarget(deviceId, stableId, friendlyName);
                        }
                        if (changed) updated++;
                        else compliant++;
                    }
                    catch (Exception ex)
                    {
                        failed++;
                        _logger.Warning("AudioDeviceService", () => $"output-policy-failed | error={ex.GetType().Name}");
                    }
                    finally
                    {
                        device?.Dispose();
                    }
                }
            });

            return new(updated, compliant, failed);
        }

        internal static NRole[] NormalizeConfiguredRoles(IEnumerable<string>? configuredRoles, IReadOnlyList<NRole> fallback)
        {
            return AudioRoleConfiguration.NormalizeConfiguredRoles(configuredRoles, fallback);
        }

        internal NRole PlaybackDetectionRole => ResolveDetectionRole(GetConfiguredOutputRolesSnapshot(), NRole.Multimedia);
        internal NRole RecordingDetectionRole => ResolveDetectionRole(GetConfiguredInputRolesSnapshot(), NRole.Console);

        private NRole[] GetConfiguredOutputRolesSnapshot()
        {
            return _roleConfigurationHelper.GetOutputRolesSnapshot();
        }

        private NRole[] GetConfiguredInputRolesSnapshot()
        {
            return _roleConfigurationHelper.GetInputRolesSnapshot();
        }

        internal static NRole ResolveDetectionRole(IReadOnlyList<NRole> configuredRoles, NRole fallback)
        {
            return AudioRoleConfiguration.ResolveDetectionRole(configuredRoles, fallback);
        }

        private static void ApplyConfiguredRoles(string targetDeviceId, IReadOnlyList<NRole> roles)
        {
            AudioRoleConfiguration.ApplyConfiguredRoles(targetDeviceId, roles);
        }

        private static void ApplyConfiguredRole(string targetDeviceId, NRole role)
        {
            AudioRoleConfiguration.ApplyConfiguredRole(targetDeviceId, role);
        }

        private void LogDebugWithCooldown(string key, Func<string> messageFactory)
        {
            if (!_logger.IsEnabled(LogLevel.Debug))
            {
                return;
            }

            if (!_debugLogCooldown.TryEnter(key))
            {
                return;
            }

            _logger.Debug("AudioDeviceService", messageFactory);
        }

        internal static bool ShouldLogEveryNthOccurrence(int occurrence, int every)
        {
            return occurrence <= 1 || every <= 1 || occurrence % every == 0;
        }

        private bool ShouldLogDeferredProcessAudio(string scope, string op, out int occurrence)
        {
            string key = $"{scope}-deferred:{op}";
            occurrence = _deferredProcessOutputLogCounts.Increment(key);
            return ShouldLogEveryNthOccurrence(occurrence, DeferredProcessOutputLogEvery);
        }

        private void ResetDeferredProcessAudioLogCount(string scope, string op)
        {
            string key = $"{scope}-deferred:{op}";
            _deferredProcessOutputLogCounts.Remove(key);
        }

        private bool TryRunBackgroundWork(Func<CancellationToken, Task> operation, string operationName)
        {
            return _backgroundWorkHelper.TryQueue(
                _backgroundTasks,
                ref _backgroundTaskId,
                _backgroundWorkCts,
                operation,
                operationName);
        }

        private void RunBackgroundWork(Func<CancellationToken, Task> operation, string operationName)
        {
            _ = TryRunBackgroundWork(operation, operationName);
        }

        private void ObserveDetachedTask(Task task, string operationName)
        {
            _ = task.ContinueWith(
                completedTask =>
                {
                    Exception? exception = completedTask.Exception;
                    if (exception != null && _logger.IsEnabled(LogLevel.Warning))
                    {
                        _logger.Warning(
                            "AudioDeviceService",
                            () => $"detached-task-faulted | operation={operationName} error={exception.GetBaseException().GetType().Name}");
                    }
                },
                CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously,
                TaskScheduler.Default);
        }

        public Task<bool> RecoverAfterSystemResumeAsync(CancellationToken cancellationToken = default)
        {
            if (_disposed) return Task.FromResult(false);
            CancellationToken effectiveToken;
            try
            {
                effectiveToken = cancellationToken.CanBeCanceled ? cancellationToken : _backgroundWorkCts.Token;
            }
            catch (ObjectDisposedException) when (_disposed)
            {
                return Task.FromResult(false);
            }

            ComThreadingHelper.InvalidateWorkerDeviceEnumerator();

            return _resumeRecoveryCoordinator.RecoverAfterSystemResumeAsync(
                _deviceCacheAccessor,
                _sessionService.InvalidateRecentMixerSnapshotState,
                _resumeRecoveryHelper.RecoverCallbacksAsync,
                effectiveToken);
        }

        public MuteOperationResult SetMicrophoneMute(bool mute)
        {
            RecordEndpointMuteIntent(playback: false);
            if (SetMicrophoneMuteOverrideForTests is Action<bool> overrideAction)
            {
                overrideAction(mute);
                _microphoneMuteStateForTests = mute;
                return new MuteOperationResult(1, 1, 0);
            }

            return ApplyScopeMute(playback: false, mute, null);
        }

        public MuteOperationResult SetPlaybackMute(bool mute) => SetPlaybackMute(mute, null);

        internal MuteOperationResult SetPlaybackMute(bool mute, MuteEditCapture? capture)
        {
            RecordEndpointMuteIntent(playback: true);
            if (SetPlaybackMuteOverrideForTests is Action<bool> overrideAction)
            {
                overrideAction(mute);
                _playbackMuteStateForTests = mute;
                return new MuteOperationResult(1, 1, 0);
            }

            return ApplyScopeMute(playback: true, mute, capture);
        }

        internal long RecordEndpointMuteIntent(bool playback)
        {
            return Interlocked.Increment(ref (playback ? ref _playbackMuteRevision : ref _microphoneMuteRevision));
        }

        internal long GetEndpointMuteIntentRevision(bool playback)
            => Interlocked.Read(ref (playback ? ref _playbackMuteRevision : ref _microphoneMuteRevision));

        internal static void ResetTestHooks()
        {
            SetMicrophoneMuteOverrideForTests = null;
            SetPlaybackMuteOverrideForTests = null;
            _microphoneMuteStateForTests = null;
            _playbackMuteStateForTests = null;
        }

        internal static bool TryGetMuteStateOverrideForTests(out bool playbackMuted, out bool microphoneMuted)
        {
            if (SetMicrophoneMuteOverrideForTests == null && SetPlaybackMuteOverrideForTests == null)
            {
                playbackMuted = false;
                microphoneMuted = false;
                return false;
            }

            playbackMuted = _playbackMuteStateForTests ?? false;
            microphoneMuted = _microphoneMuteStateForTests ?? false;
            return true;
        }

        /// <summary>
        /// Reads the Windows "Listen to this device" state for the current default recording endpoint.
        /// </summary>
        /// <param name="enabled">Resolved listen state when read succeeds.</param>
        /// <param name="error">Stable error code when the read fails.</param>
        /// <returns><c>true</c> when the listen state was read; otherwise <c>false</c>.</returns>
        public bool TryGetCurrentInputListenState(out bool enabled, out string? error)
        {
            return _listenStateHelper.TryGetCurrentInputListenState(out enabled, out error);
        }

        /// <summary>
        /// Resolves the playback endpoint currently configured as monitor target for the default input listen setting.
        /// </summary>
        /// <param name="targetOutputDeviceName">Friendly output-device name when available; otherwise <c>null</c>.</param>
        /// <param name="error">Stable error code when read/resolve fails.</param>
        /// <returns><c>true</c> when read succeeds (even if no target is configured); otherwise <c>false</c>.</returns>
        public bool TryGetCurrentInputListenTargetOutputDeviceName(out string? targetOutputDeviceName, out string? error)
        {
            return _listenStateHelper.TryGetCurrentInputListenTargetOutputDeviceName(out targetOutputDeviceName, out error);
        }

        internal InputListenStatusSnapshot GetCurrentInputListenStatus()
        {
            return _listenStateHelper.GetCurrentInputListenStatus();
        }

        internal MMDevice? TryGetDefaultPlaybackDevice(NRole? role = null)
        {
            return _endpointQueryHelper.TryGetDefaultPlaybackDevice(role);
        }

        /// <summary>
        /// Writes the Windows "Listen to this device" state for the current default recording endpoint.
        /// </summary>
        /// <param name="enabled">Target listen state.</param>
        /// <param name="changed">
        /// <c>true</c> when the write was applied. Inspect <paramref name="error"/> for
        /// <see cref="AppConstants.Audio.ErrorCodes.Listen.StateVerifyUnknown"/> when read-back verification was unavailable.
        /// </param>
        /// <param name="error">Stable failure or verification-status code.</param>
        /// <returns><c>true</c> when the write was applied, including an unverified application; otherwise <c>false</c>.</returns>
        public bool TrySetCurrentInputListenState(bool enabled, out bool changed, out string? error)
        {
            return TrySetCurrentInputListenState(enabled, string.Empty, out changed, out error);
        }

        public bool TrySetCurrentInputListenState(bool enabled, string? preferredRenderDeviceId, out bool changed, out string? error)
        {
            return _listenStateHelper.TrySetCurrentInputListenState(enabled, preferredRenderDeviceId, out changed, out error);
        }

        internal InputListenStateChangeResult SetCurrentInputListenState(string? preferredRenderDeviceId, string? preferredRenderDeviceName, bool enabled, string? preferredRenderDeviceStableId = null)
        {
            return _listenStateHelper.SetCurrentInputListenState(enabled, preferredRenderDeviceId, preferredRenderDeviceName, preferredRenderDeviceStableId);
        }

        internal InputListenPropertiesSnapshot ReadInputListenSnapshot(string inputDeviceId)
        {
            using var input = _inputListenDeviceResolver.TryGetRecordingEndpoint(inputDeviceId);
            return input == null ? default : _inputListenPropertyReader.ReadListenSnapshot(input);
        }

        internal InputListenStateChangeResult RestoreInputListenState(string inputDeviceId, string? renderDeviceId, bool enabled, InputListenRestore applied)
        {
            return _listenStateHelper.SetInputListenState(inputDeviceId, enabled, renderDeviceId, null, restoreIfUnchanged: applied);
        }

        internal void ReleaseInputListenRestore(string inputDeviceId, InputListenRestore applied) =>
            _listenStateHelper.ReleaseRestore(inputDeviceId, applied);

        internal AudioDeviceListenStateHelper.InputListenTransitionResult ApplyInputListenTransition(string? inputDeviceId, string? preferredRenderDeviceId, string? preferredRenderDeviceName, bool enabled, string? preferredRenderDeviceStableId, bool requireRestorable)
        {
            return _listenStateHelper.ApplyInputListenTransition(inputDeviceId, enabled, preferredRenderDeviceId, preferredRenderDeviceName, preferredRenderDeviceStableId, requireRestorable);
        }

        /// <summary>
        /// Toggles the Windows "Listen to this device" state for the current default recording endpoint.
        /// </summary>
        /// <param name="enabled">Resulting listen state when toggle succeeds.</param>
        /// <param name="error">Stable failure or verification-status code.</param>
        /// <returns><c>true</c> when the toggle was applied, including an unverified application; otherwise <c>false</c>.</returns>
        public bool TryToggleCurrentInputListenState(out bool enabled, out string? error)
        {
            return TryToggleCurrentInputListenState(string.Empty, out enabled, out error);
        }

        public bool TryToggleCurrentInputListenState(string? preferredRenderDeviceId, out bool enabled, out string? error)
        {
            return _listenStateHelper.TryToggleCurrentInputListenState(preferredRenderDeviceId, out enabled, out error);
        }

        internal InputListenStateChangeResult ToggleCurrentInputListenState(string? preferredRenderDeviceId, string? preferredRenderDeviceName, string? preferredRenderDeviceStableId = null)
        {
            return _listenStateHelper.ToggleCurrentInputListenState(preferredRenderDeviceId, preferredRenderDeviceName, preferredRenderDeviceStableId);
        }

        public MMDevice? TryGetPlaybackDeviceById(string deviceId)
        {
            return _endpointQueryHelper.TryGetDeviceById(deviceId, DataFlow.Render);
        }

        public MMDevice? TryGetCaptureDeviceById(string deviceId)
        {
            return _endpointQueryHelper.TryGetDeviceById(deviceId, DataFlow.Capture);
        }

        /// <summary>
        /// Stops background audio work and releases device, session, and notification resources.
        /// </summary>
        public ValueTask DisposeAsync()
        {
            GC.SuppressFinalize(this);
            lock (_disposeSync)
            {
                if (_disposeTask != null) return new(_disposeTask);
                _disposed = true;
                return new(_disposeTask = Task.Run(DisposeCoreAsync));
            }
        }

        private async Task DisposeCoreAsync()
        {
            _disposeStartedCompletionSource.TrySetResult(true);

            if (_logger.IsEnabled(LogLevel.Info))
                _logger.Info("AudioDeviceService", "Disposing audio device service");

            bool backgroundTasksCompleted = true;
            Task[] pendingTasks = [];
            try
            {
                pendingTasks = BackgroundTaskHelper.CancelAndSnapshotPendingTasks(_backgroundWorkCts, _backgroundTasks);
                _resumeRecoveryCoordinator.SignalShutdown();

                UnregisterNotificationClient();

                Task sessionMonitoringDrainTask = StopSessionMonitoringAndDrainAsync();

                if (!sessionMonitoringDrainTask.IsCompleted)
                {
                    pendingTasks = [.. pendingTasks, sessionMonitoringDrainTask];
                }

                Task resumeRecoveryDrainTask = _resumeRecoveryCoordinator.WaitForActualRecoveryDrainAsync();
                if (!resumeRecoveryDrainTask.IsCompleted)
                {
                    pendingTasks = [.. pendingTasks, resumeRecoveryDrainTask];
                }

                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.Debug(
                        "AudioDeviceService",
                        () => $"shutdown-dispose-summary | notificationClientUnregistered=true sessionMonitoringDrainPending={!sessionMonitoringDrainTask.IsCompleted} resumeRecoveryDrainPending={!resumeRecoveryDrainTask.IsCompleted} pendingTaskCount={pendingTasks.Length}");
                }

                backgroundTasksCompleted = await AudioDeviceServiceLifecycle.DrainBackgroundTasksAsync(pendingTasks, _logger, _timeProvider);
            }
            catch (Exception ex)
            {
                backgroundTasksCompleted = false;
                _logger.Warning("AudioDeviceService", "Audio background-work shutdown failed", nameof(DisposeAsync), ex);
            }
            if (!backgroundTasksCompleted && _logger.IsEnabled(LogLevel.Warning))
            {
                _logger.Warning("AudioDeviceService", "audio-disposal-deferred | reason=unfinished-background-work");
            }

            // The host bounds its wait. Keep this task pending and retain dependencies
            // until the actual owners stop, even when the diagnostic grace period expires.
            pendingTasks = [.. pendingTasks, .. BackgroundTaskHelper.SnapshotPendingTasks(_backgroundTasks),
                _resumeRecoveryCoordinator.WaitForActualRecoveryDrainAsync()];
            try { await Task.WhenAll(pendingTasks).ConfigureAwait(false); }
            catch (Exception ex) { _logger.Warning("AudioDeviceService", "audio-background-drain-failed", nameof(DisposeCoreAsync), ex); }
            BackgroundTaskHelper.DisposeResources(_backgroundWorkCts, _backgroundTasks);
            await Task.Run(DisposeFinalResources).ConfigureAwait(false);
        }

        private void DisposeFinalResources()
        {
            AudioDeviceServiceLifecycle.DisposeOwnedResource(_logger, _deafenSession.Dispose, "deafen-session");
            _volumeService.PostSwitchRestorationChanged -= _sessionMonitoringFacade.Update;
            AudioDeviceServiceLifecycle.DisposeOwnedResource(_logger, () => _sessionService?.Dispose(), "session-service");
            AudioDeviceServiceLifecycle.DisposeOwnedResource(_logger, () => _volumeService?.Dispose(), "volume-service");
            _disposeCleanupBarrierCompletionSource.TrySetResult(true);

            _enumeratorLock.EnterWriteLock();
            try
            {
                AudioDeviceServiceLifecycle.DisposeOwnedResource(_logger, _enumerator.Dispose, "device-enumerator");
            }
            finally
            {
                _enumeratorLock.ExitWriteLock();
            }
            AudioDeviceServiceLifecycle.DisposeOwnedResource(_logger, _enumeratorLock.Dispose, "enumerator-lock");
            AudioDeviceServiceLifecycle.DisposeOwnedResource(_logger, _switchExecutionCoordinator.Dispose, "switch-execution-coordinator");
            AudioDeviceServiceLifecycle.DisposeOwnedResource(_logger, _resumeRecoveryCoordinator.Dispose, "resume-recovery-coordinator");
            _debugLogCooldown.Clear();
            _deferredProcessOutputLogCounts.Clear();
            AudioDeviceServiceLifecycle.DisposeOwnedResource(_logger, static () => AudioDeviceHelper.ClearCaches(waitForPackagedAppDiscovery: false), "static-audio-caches");
        }

        public void Dispose()
        {
            try { DisposeAsync().AsTask().WaitAsync(TimeSpan.FromMilliseconds(AppConstants.Timing.ShutdownStepTimeoutMs), _timeProvider ?? TimeProvider.System).GetAwaiter().GetResult(); }
            catch (TimeoutException) { _logger.Warning("AudioDeviceService", "audio-disposal-deferred | reason=synchronous-dispose-timeout"); }
            GC.SuppressFinalize(this);
        }
    }
}
