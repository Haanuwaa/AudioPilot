using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Threading;
using AudioPilot.Coordinators;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Audio.Metering;
using AudioPilot.Services.Audio.Testing;

namespace AudioPilot.ViewModels;

/// <summary>Owns endpoint-test commands, monitor preferences, UI state, and the test service lifetime.</summary>
public sealed class AudioTestingViewModel : INotifyPropertyChanged, IAsyncDisposable
{
    private readonly IAudioEndpointTestService _audioEndpointTestService;
    private readonly Dispatcher _dispatcher;
    private readonly Logger _logger;
    private readonly CancellationToken _shutdownToken;
    private readonly Func<(IReadOnlyList<CycleDevice> Devices, string? PreferredOutputId)> _getMonitorOutputs;
    private readonly Func<Func<CancellationToken, Task>, string, bool> _tryRunBackgroundWork;
    private readonly Func<bool>? _canStartTest;
    private volatile bool _isDisposed;

    internal AudioTestingViewModel(
        IAudioEndpointTestService service,
        Dispatcher dispatcher,
        Logger logger,
        Func<(IReadOnlyList<CycleDevice> Devices, string? PreferredOutputId)> getMonitorOutputs,
        Func<Func<CancellationToken, Task>, string, bool> tryRunBackgroundWork,
        CancellationToken shutdownToken,
        Func<bool>? canStartTest = null)
    {
        _audioEndpointTestService = service;
        _dispatcher = dispatcher;
        _logger = logger;
        _shutdownToken = shutdownToken;
        _getMonitorOutputs = getMonitorOutputs;
        _tryRunBackgroundWork = tryRunBackgroundWork;
        _canStartTest = canStartTest;
        _audioEndpointTestService.StateChanged += OnAudioEndpointTestStateChanged;
        _audioTestUiTimer = new DispatcherTimer(DispatcherPriority.Render, _dispatcher)
        {
            Interval = AudioMeterPresentation.RefreshInterval,
        };
        _audioTestUiTimer.Tick += OnAudioTestUiTimerTick;

        TestOutputCommand = new RelayCommand(TestOutputDeviceFromContextAsync, IsUsableCycleDevice, ex => HandleAudioTestCommandException("test-output", ex));
        StopCommand = new RelayCommand(() => StopAudioEndpointTestAsync(AudioEndpointTestStopReason.User), () => !_isDisposed && _audioTestState.Phase != AudioEndpointTestPhase.Idle, ex => HandleAudioTestCommandException("stop-test", ex));
        StopCommand.AddObservedSource(this);
        TestInputCommand = new RelayCommand(TestInputDeviceFromContextAsync, IsUsableCycleDevice, ex => HandleAudioTestCommandException("test-input", ex));
        ApplyAudioEndpointTestState(service.CurrentState);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));

    private readonly DispatcherTimer _audioTestUiTimer;
    private AudioEndpointTestState _audioTestState = AudioEndpointTestState.Idle;
    private long _lastAppliedSequence;
    private long _displayedElapsedSeconds;
    private readonly AudioEndpointTestPreferences _audioTestPreferences = new();
    private CancellationTokenSource? _audioTestMonitorDebounceCts;
    private bool _updatingAudioTestUi;

    public ObservableCollection<CycleDevice> MonitorOutputDevices { get; } = [];

    public RelayCommand TestOutputCommand { get; }
    public RelayCommand StopCommand { get; }
    public RelayCommand TestInputCommand { get; }

    public bool IsOutputTestStatusVisible =>
        _audioTestState.Kind == AudioEndpointTestKind.Output && _audioTestState.Phase != AudioEndpointTestPhase.Idle;

    public bool IsOutputTestRunning =>
        _audioTestState.Kind == AudioEndpointTestKind.Output &&
        _audioTestState.Phase is AudioEndpointTestPhase.Starting or AudioEndpointTestPhase.Running or AudioEndpointTestPhase.Stopping;

    public bool IsInputTestPanelVisible =>
        _audioTestState.Kind == AudioEndpointTestKind.Input && _audioTestState.Phase != AudioEndpointTestPhase.Idle;

    public bool IsInputTestRunning =>
        _audioTestState.Kind == AudioEndpointTestKind.Input &&
        _audioTestState.Phase is AudioEndpointTestPhase.Starting or AudioEndpointTestPhase.Running or AudioEndpointTestPhase.Stopping;

    public bool CanConfigureMonitoring =>
        _audioTestState is { Kind: AudioEndpointTestKind.Input, Phase: AudioEndpointTestPhase.Running };

    public bool CanHearMyself =>
        CanConfigureMonitoring && SelectedMonitorOutput != null;

    internal bool IsAudioTestActive =>
        _audioEndpointTestService.HasPendingStartRequest ||
        _audioEndpointTestService.CurrentState.Phase is
            AudioEndpointTestPhase.Starting or AudioEndpointTestPhase.Running or AudioEndpointTestPhase.Stopping;

    internal AudioEndpointTestKind ActiveOrPendingKind => _audioEndpointTestService.ActiveOrPendingKind;

    public string Status => _audioTestState.Status;
    public string EndpointName => _audioTestState.Endpoint.Name;
    public string ActionText => _audioTestState.Phase == AudioEndpointTestPhase.Failed ? "Dismiss" : "Stop";

    public double LevelPercent
    {
        get;
        private set
        {
            if (!ShouldUpdateMeterValue(field, value)) return;
            field = value;
            OnPropertyChanged(nameof(LevelPercent));
            OnPropertyChanged(nameof(LevelText));
        }
    }

    public double PeakPercent
    {
        get;
        private set
        {
            if (!ShouldUpdateMeterValue(field, value)) return;
            field = value;
            OnPropertyChanged(nameof(PeakPercent));
        }
    }

    private static bool ShouldUpdateMeterValue(double current, double next) =>
        current != next && (next == 0 || current == 0 || Math.Abs(current - next) >= 0.05);

    public string LevelText => LevelPercent is >= 0.05 and < 9.95
        ? $"{LevelPercent:0.0}%"
        : $"{LevelPercent:0}%";

    public string Elapsed
    {
        get;
        private set
        {
            if (field == value) return;
            field = value;
            OnPropertyChanged(nameof(Elapsed));
        }
    } = "00:00";

    public bool HearMyself
    {
        get => _audioTestPreferences.HearMyself;
        set
        {
            if (value && HasMonitorFallbackNotice) return;
            if (_audioTestPreferences.HearMyself == value) return;
            _audioTestPreferences.HearMyself = value;
            OnPropertyChanged(nameof(HearMyself));
            if (!_updatingAudioTestUi) QueueAudioTestMonitorConfiguration(0);
        }
    }

    public double MonitorVolume
    {
        get => _audioTestPreferences.MonitorVolumePercent;
        set
        {
            double normalized = double.IsFinite(value) ? Math.Clamp(value, 0, 100) : 0;
            if (Math.Abs(_audioTestPreferences.MonitorVolumePercent - normalized) < 0.05) return;
            _audioTestPreferences.MonitorVolumePercent = normalized;
            OnPropertyChanged(nameof(MonitorVolume));
            OnPropertyChanged(nameof(MonitorVolumeText));
            if (!_updatingAudioTestUi && HearMyself) QueueAudioTestMonitorConfiguration(50);
        }
    }

    public string MonitorVolumeText => $"{MonitorVolume:0}%";

    public CycleDevice? SelectedMonitorOutput
    {
        get;
        set
        {
            if (ReferenceEquals(field, value)) return;
            field = value;
            if (!_updatingAudioTestUi && value != null)
            {
                _audioTestPreferences.RememberMonitorOutput(value.Id);
                MonitorFallbackNotice = string.Empty;
            }
            OnPropertyChanged(nameof(SelectedMonitorOutput));
            OnPropertyChanged(nameof(CanHearMyself));
            if (!_updatingAudioTestUi && value != null && HearMyself) QueueAudioTestMonitorConfiguration(0);
        }
    }

    public string MonitorFallbackNotice
    {
        get;
        private set
        {
            if (field == value) return;
            field = value;
            OnPropertyChanged(nameof(MonitorFallbackNotice));
            OnPropertyChanged(nameof(HasMonitorFallbackNotice));
        }
    } = string.Empty;

    public bool HasMonitorFallbackNotice => !string.IsNullOrWhiteSpace(MonitorFallbackNotice);

    private bool IsUsableCycleDevice(object? parameter) =>
        !_isDisposed && (_canStartTest?.Invoke() ?? true) && parameter is CycleDevice { Id.Length: > 0 };

    private async Task TestOutputDeviceFromContextAsync(object? parameter)
    {
        if (parameter is CycleDevice device)
            await _audioEndpointTestService.StartOutputTestAsync(AudioEndpointReference.FromCycleDevice(device), _shutdownToken);
    }

    private async Task TestInputDeviceFromContextAsync(object? parameter)
    {
        if (parameter is not CycleDevice device) return;
        AudioEndpointReference target = AudioEndpointReference.FromCycleDevice(device);
        RefreshAudioTestMonitorOutputOptions();
        await _audioEndpointTestService.StartInputTestAsync(target, ResolveSelectedAudioTestMonitorEndpoint(), _shutdownToken);
        if (HearMyself &&
            SelectedMonitorOutput != null &&
            _audioEndpointTestService.CurrentState is { Kind: AudioEndpointTestKind.Input, Phase: AudioEndpointTestPhase.Running } state &&
            state.Endpoint == target)
        {
            await _audioEndpointTestService.ConfigureInputMonitoringAsync(
                true,
                ResolveSelectedAudioTestMonitorEndpoint(),
                (float)(MonitorVolume / 100d),
                _shutdownToken);
        }
    }

    internal void RefreshAudioTestMonitorOutputOptions()
    {
        (IReadOnlyList<CycleDevice> outputDevices, string? preferredOutputId) = _getMonitorOutputs();
        string selectedMonitorOutputId = _audioTestPreferences.ResolveAvailableMonitorOutputId(
            outputDevices.Select(static device => device.Id),
            preferredOutputId,
            out bool usedDefaultFallback);

        bool disableMonitoring = usedDefaultFallback && HearMyself;
        _updatingAudioTestUi = true;
        try
        {
            MonitorOutputDevices.Clear();
            MonitorOutputDevices.Add(new CycleDevice { Id = string.Empty, Name = "Default output" });
            foreach (CycleDevice device in outputDevices)
            {
                if (!string.IsNullOrWhiteSpace(device.Id))
                {
                    MonitorOutputDevices.Add(device.Clone());
                }
            }

            SelectedMonitorOutput = usedDefaultFallback ? null : MonitorOutputDevices.FirstOrDefault(device =>
                device.Id.Equals(selectedMonitorOutputId, StringComparison.OrdinalIgnoreCase));
            if (disableMonitoring) HearMyself = false;
        }
        finally
        {
            _updatingAudioTestUi = false;
        }

        MonitorFallbackNotice = usedDefaultFallback
            ? "The last monitor output is unavailable. Choose an output to hear yourself."
            : string.Empty;
        if (disableMonitoring && _audioTestState.Phase == AudioEndpointTestPhase.Running)
            QueueAudioTestMonitorConfiguration(0);
    }

    private AudioEndpointReference? ResolveSelectedAudioTestMonitorEndpoint()
    {
        return SelectedMonitorOutput is { Id.Length: > 0 } selected
            ? AudioEndpointReference.FromCycleDevice(selected)
            : null;
    }

    private void QueueAudioTestMonitorConfiguration(int delayMs)
    {
        if (_isDisposed) return;
        CancellationTokenSource nextCts = AppDebouncedBackgroundWorkCoordinator.BeginDebounce(
            ref _audioTestMonitorDebounceCts);
        bool enabled = HearMyself;
        float volume = (float)(MonitorVolume / 100.0);
        AudioEndpointReference? endpoint = ResolveSelectedAudioTestMonitorEndpoint();
        bool queued = _tryRunBackgroundWork(shutdownToken =>
        {
            return AppDebouncedBackgroundWorkCoordinator.ExecuteDelayedAsync(
                nextCts,
                owned => AppDebouncedBackgroundWorkCoordinator.ReleaseOwned(
                    ref _audioTestMonitorDebounceCts,
                    owned),
                delayMs,
                token => _audioEndpointTestService.ConfigureInputMonitoringAsync(enabled, endpoint, volume, token),
                shutdownToken);
        }, "configure-input-test-monitoring");

        if (!queued)
        {
            AppDebouncedBackgroundWorkCoordinator.ReleaseOwned(ref _audioTestMonitorDebounceCts, nextCts);
        }
    }

    private void OnAudioEndpointTestStateChanged(AudioEndpointTestState state)
    {
        if (_dispatcher.CheckAccess())
        {
            ApplyAudioEndpointTestState(state);
        }
        else if (!AppDispatcherHelper.IsDispatcherUnavailable(_dispatcher))
        {
            _ = _dispatcher.BeginInvoke(() => ApplyAudioEndpointTestState(state), DispatcherPriority.Background);
        }
    }

    internal void ApplyAudioEndpointTestState(AudioEndpointTestState state)
    {
        if (_isDisposed) return;
        if (state.Revision < _audioTestState.Revision || (state.Sequence > 0 && state.Sequence <= _lastAppliedSequence))
        {
            _logger.Debug(
                "AudioTestingViewModel",
                () => $"audio-test-stale-ui-state-ignored | incomingRevision={state.Revision} currentRevision={_audioTestState.Revision} incomingSequence={state.Sequence} currentSequence={_lastAppliedSequence} phase={state.Phase}");
            return;
        }

        if (state.Sequence > 0)
        {
            _lastAppliedSequence = state.Sequence;
        }

        AudioEndpointTestState previous = _audioTestState;
        _audioTestState = state;
        if (state is { Kind: AudioEndpointTestKind.Input, Phase: AudioEndpointTestPhase.Running, MonitoringEnabled: false } &&
            state.FailureKind != AudioEndpointTestFailureKind.None &&
            HearMyself)
        {
            _updatingAudioTestUi = true;
            try
            {
                HearMyself = false;
            }
            finally
            {
                _updatingAudioTestUi = false;
            }
        }

        if (state.Kind != AudioEndpointTestKind.Input || state.Phase != AudioEndpointTestPhase.Running)
            AppDebouncedBackgroundWorkCoordinator.CancelAndDispose(ref _audioTestMonitorDebounceCts);
        string[] properties = [nameof(IsOutputTestStatusVisible), nameof(IsOutputTestRunning), nameof(IsInputTestPanelVisible), nameof(IsInputTestRunning), nameof(CanConfigureMonitoring), nameof(CanHearMyself), nameof(EndpointName), nameof(ActionText)];
        foreach (string property in properties) OnPropertyChanged(property);
        if (!string.Equals(previous.Status, state.Status, StringComparison.Ordinal))
        {
            OnPropertyChanged(nameof(Status));
        }

        if (IsInputTestRunning) _audioTestUiTimer.Start();
        else
        {
            _audioTestUiTimer.Stop();
            LevelPercent = 0;
            PeakPercent = 0;
        }

        if (!IsInputTestRunning || state.StartedAt == null)
        {
            _displayedElapsedSeconds = 0;
            Elapsed = "00:00";
        }
    }

    private void OnAudioTestUiTimerTick(object? sender, EventArgs e)
    {
        AudioInputLevelSnapshot level = _audioEndpointTestService.ReadInputLevel();
        LevelPercent = level.LevelPercent;
        PeakPercent = level.PeakPercent;
        if (_audioTestState.StartedAt is { } startedAt)
        {
            long elapsedSeconds = Math.Max(0, (DateTimeOffset.UtcNow - startedAt).Ticks / TimeSpan.TicksPerSecond);
            if (elapsedSeconds == _displayedElapsedSeconds) return;
            _displayedElapsedSeconds = elapsedSeconds;
            Elapsed = $"{elapsedSeconds / 60:00}:{elapsedSeconds % 60:00}";
        }
    }

    internal Task StopAudioEndpointTestAsync(AudioEndpointTestStopReason reason)
    {
        AppDebouncedBackgroundWorkCoordinator.CancelAndDispose(ref _audioTestMonitorDebounceCts);
        return _audioEndpointTestService.StopAsync(reason);
    }
    internal Task ReconcileAudioEndpointTestDevicesAsync(CancellationToken cancellationToken) => _audioEndpointTestService.ReconcileActiveEndpointsAsync(cancellationToken);

    internal void RequestStopAudioEndpointTest(AudioEndpointTestStopReason reason)
    {
        if (_isDisposed) return;
        if (_audioEndpointTestService.HasPendingStartRequest || _audioEndpointTestService.CurrentState.Phase != AudioEndpointTestPhase.Idle)
        {
            _ = StopAudioEndpointTestForLifecycleAsync(reason);
        }
    }

    private async Task StopAudioEndpointTestForLifecycleAsync(AudioEndpointTestStopReason reason)
    {
        try
        {
            await StopAudioEndpointTestAsync(reason);
        }
        catch (ObjectDisposedException) when (_isDisposed)
        {
        }
        catch (Exception ex)
        {
            _logger.Warning(
                "AudioTestingViewModel",
                () => $"audio-test-lifecycle-stop-failed | reason={reason} error={ex.GetType().Name}",
                nameof(StopAudioEndpointTestForLifecycleAsync),
                ex);
        }
    }

    private void HandleAudioTestCommandException(string operation, Exception exception) =>
        _logger.Warning("AudioTestingViewModel", () => $"audio-test-command-failed | operation={operation} error={exception.GetType().Name}", nameof(HandleAudioTestCommandException), exception);

    public async ValueTask DisposeAsync()
    {
        if (_isDisposed) return;
        _isDisposed = true;
        TestOutputCommand.Dispose();
        TestInputCommand.Dispose();
        StopCommand.Dispose();
        _audioTestUiTimer.Stop();
        _audioTestUiTimer.Tick -= OnAudioTestUiTimerTick;
        _audioEndpointTestService.StateChanged -= OnAudioEndpointTestStateChanged;
        AppDebouncedBackgroundWorkCoordinator.CancelAndDispose(ref _audioTestMonitorDebounceCts);
        await _audioEndpointTestService.DisposeAsync();
    }
}
