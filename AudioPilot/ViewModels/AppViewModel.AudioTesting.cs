using System.Windows.Input;
using AudioPilot.Coordinators;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Services.Audio.Testing;

namespace AudioPilot.ViewModels;

public partial class AppViewModel
{
    public AudioTestingViewModel AudioTesting { get; }
    public ICommand SetDefaultOutputDeviceCommand { get; private set; } = null!;
    public ICommand SetDefaultInputDeviceCommand { get; private set; } = null!;
    public ICommand SetOutputDeviceVolumeCapCommand { get; private set; } = null!;
    public ICommand OpenWindowsDeviceSettingsCommand { get; private set; } = null!;
    public ICommand SwitchToSelectedDeviceCommand { get; private set; } = null!;
    public LocalizedText? OutputDeviceSwitchFeedback { get; private set; }
    public LocalizedText? InputDeviceSwitchFeedback { get; private set; }
    public LocalizedText? ActiveDeviceSwitchFeedback => SelectedSettingsTabIndex switch
    {
        0 => OutputDeviceSwitchFeedback,
        1 => InputDeviceSwitchFeedback,
        _ => null,
    };
    private long _directOutputRequestRevision;
    private long _directInputRequestRevision;

    private void InitializeAudioEndpointTesting()
    {
        SetDefaultOutputDeviceCommand = TrackCommand(new RelayCommand(parameter => SetDefaultDeviceFromContextAsync(parameter, output: true), CanSetDefaultDevice,
            ex => HandleAsyncCommandException("set-default-output", ex)), observeViewModel: true);
        SetDefaultInputDeviceCommand = TrackCommand(new RelayCommand(parameter => SetDefaultDeviceFromContextAsync(parameter, output: false), CanSetDefaultDevice,
            ex => HandleAsyncCommandException("set-default-input", ex)), observeViewModel: true);
        SetOutputDeviceVolumeCapCommand = TrackCommand(new RelayCommand(async parameter =>
        {
            if (parameter is CycleDevice device) await EditOutputDeviceVolumeCapAsync(device);
        }, CanEditOutputDeviceVolumeCap, ex => HandleAsyncCommandException("edit-output-volume", ex)), observeViewModel: true);
        SwitchToSelectedDeviceCommand = TrackCommand(new RelayCommand(SwitchToSelectedDeviceAsync,
            () => ResolveSelectedSwitchDevice() != null,
            ex => HandleAsyncCommandException("switch-selected-device", ex)), observeViewModel: true);
        OpenWindowsDeviceSettingsCommand = TrackCommand(new RelayCommand(async parameter =>
        {
            if (parameter is CycleDevice device && !WindowsAudioSettings.OpenDevice(device.Id))
                await _dialogs.ShowErrorAsync("Windows audio settings could not be opened.");
        }, IsUsableCycleDevice, ex => HandleAsyncCommandException("open-windows-device-settings", ex)));
    }

    private static bool IsUsableCycleDevice(object? parameter) => parameter is CycleDevice { Id.Length: > 0 };
    private bool CanSetDefaultDevice(object? parameter) => !_isCleaningUp && !IsRuntimeShutdownRequested && !IsResettingSettings && IsUsableCycleDevice(parameter);
    private bool CanEditOutputDeviceVolumeCap(object? parameter) => CanEditManagedList && parameter is CycleDevice device && OutputCycleDevices.Contains(device);

    private bool _probingOutputBalance;

    internal async Task<bool> EditOutputDeviceVolumeCapAsync(CycleDevice device, System.Windows.Window? owner = null)
    {
        if (_probingOutputBalance || !CanEditOutputDeviceVolumeCap(device) || IsUpdateAdmissionBlocked) return false;
        owner ??= Helpers.DialogWindowHelper.ResolveVisibleOwner();
        string id = device.Id;
        OutputBalanceSupport balanceSupport;
        _probingOutputBalance = true;
        try
        {
            balanceSupport = await _audio.TryGetOutputEndpointBalanceSupportAsync(id, device.StableId, device.Name, ShutdownToken);
        }
        finally { _probingOutputBalance = false; }

        // A device refresh, closing the owner or opening a different modal can race the probe.
        if (IsRuntimeShutdownRequested || IsUpdateAdmissionBlocked || !CanEditOutputDeviceVolumeCap(device)
            || device.Id != id || (owner != null && (!owner.IsEnabled || Helpers.DialogWindowHelper.ResolveVisibleOwner(owner) == null)))
            return false;
        var dialog = new DeviceVolumeCapWindow(device.Name, device.MaxVolumePercent, device.StereoBalancePercent, Localization, balanceSupport, ShutdownToken);
        bool? dialogResult = owner != null
            ? Helpers.DialogWindowHelper.ShowOwnedDialog(dialog, owner)
            : Helpers.DialogWindowHelper.ShowAppOwnedDialog(dialog);
        if (dialogResult != true) return false;
        return ApplyOutputDevicePolicies(device, dialog.SelectedMaxVolumePercent, dialog.SelectedStereoBalancePercent);
    }

    internal bool ApplyOutputDevicePolicies(CycleDevice device, decimal? capPercent, int? stereoBalancePercent)
    {
        if (_isCleaningUp || IsRuntimeShutdownRequested || IsResettingSettings || IsUpdateAdmissionBlocked
            || device == null || !OutputCycleDevices.Contains(device))
        {
            return false;
        }
        decimal? normalizedCap = Services.Audio.OutputVolumeCapPolicy.NormalizeCap(capPercent);
        int? normalizedBalance = Services.Audio.OutputStereoBalancePolicy.NormalizeBalance(stereoBalancePercent);
        bool capChanged = device.MaxVolumePercent != normalizedCap;
        bool balanceChanged = device.StereoBalancePercent != normalizedBalance;
        if (!capChanged && !balanceChanged) return false;
        device.MaxVolumePercent = normalizedCap;
        device.StereoBalancePercent = normalizedBalance;
        PublishDeviceCycleSnapshot(output: true);
        _audio.ConfigureOutputVolumeCaps(OutputCycleDevices);
        RunBackgroundWork(
            token => ComThreadingHelper.RunOnCoreAudioThreadAsync(() => _audio.TryClampActiveOutputDevicesToCaps("device-policy:volume-and-balance"), token),
            "clamp-output-volume-caps",
            coalescingKey: "clamp-output-volume-caps");
        QueueAutoSave(nameof(OutputCycleDevices));
        return true;
    }

    private CycleDevice? ResolveSelectedSwitchDevice()
    {
        if (_isCleaningUp || IsRuntimeShutdownRequested || IsResettingSettings || !_hasDeviceInventorySnapshot || !IsDeviceTabsActive)
            return null;
        bool output = SelectedSettingsTabIndex == 0;
        var selection = output ? SelectedOutputCycleDevices : SelectedInputCycleDevices;
        var cycle = output ? OutputCycleDevices : InputCycleDevices;
        if (selection.Count != 1 || !cycle.Contains(selection[0])) return null;
        CycleDevice selected = selection[0];
        return PersistedAudioDeviceResolver.TryResolveMatch(selected, output ? OutputInventory : InputInventory) != null ? selected : null;
    }

    private async Task SwitchToSelectedDeviceAsync()
    {
        if (ResolveSelectedSwitchDevice() is not { } selected) return;
        await SetDefaultDeviceFromContextAsync(selected, SelectedSettingsTabIndex == 0);
    }

    private async Task SetDefaultDeviceFromContextAsync(object? parameter, bool output)
    {
        if (!CanSetDefaultDevice(parameter) || parameter is not CycleDevice device) return;
        CycleDevice target = device.Clone();
        long revision = output ? Interlocked.Increment(ref _directOutputRequestRevision) : Interlocked.Increment(ref _directInputRequestRevision);
        bool IsCurrent() => revision == (output ? Volatile.Read(ref _directOutputRequestRevision) : Volatile.Read(ref _directInputRequestRevision));
        SetDeviceSwitchFeedback(output, null);
        DirectDeviceSwitchOutcome outcome = DirectDeviceSwitchOutcome.Failed;
        try
        {
            outcome = await TrackDirectDeviceSwitchAsync(async () =>
            {
                await StopAudioEndpointTestAsync(AudioEndpointTestStopReason.Replaced);
                if (!IsCurrent() || _isCleaningUp || IsRuntimeShutdownRequested) return DirectDeviceSwitchOutcome.Canceled;
                Settings settings = CurrentSettings ?? new Settings();
                return output
                    ? await _switchCoordinator.SwitchOutputToDeviceAsync(target, false, false, Deafen, PreserveAudioLevels, BluetoothReconnectOptions.FromSettings(settings), ScheduleOutputPostSwitchRefresh)
                    : await _switchCoordinator.SwitchInputToDeviceAsync(target, PreserveAudioLevels, BluetoothReconnectOptions.FromSettings(settings));
            }, output, target.Name);
        }
        catch (Exception ex)
        {
            _logger.Error("AppViewModel", "manual-device-switch-failed", nameof(SetDefaultDeviceFromContextAsync), ex);
            if (IsCurrent() && !_isCleaningUp && !IsRuntimeShutdownRequested && _overlay.IsOverlayEnabled())
                _overlay.Show(OverlayDeviceKind.Error, output ? "Failed to switch output device" : "Failed to switch input device", target.Name);
        }

        if (IsCurrent() && !_isCleaningUp && !IsRuntimeShutdownRequested && !_overlay.IsOverlayEnabled()
            && outcome is DirectDeviceSwitchOutcome.Unavailable or DirectDeviceSwitchOutcome.Failed)
            SetDeviceSwitchFeedback(output, new(outcome == DirectDeviceSwitchOutcome.Unavailable ? "Device_SwitchUnavailable" : "Device_SwitchFailed", target.Name));
    }

    private void ClearDeviceSwitchFeedback(bool? output = null)
    {
        long outputRevision = Volatile.Read(ref _directOutputRequestRevision);
        long inputRevision = Volatile.Read(ref _directInputRequestRevision);
        if (!_dispatcher.CheckAccess())
        {
            if (!_dispatcher.HasShutdownStarted && !_dispatcher.HasShutdownFinished)
            {
                _ = _dispatcher.BeginInvoke(() =>
                {
                    if (output != false && outputRevision == Volatile.Read(ref _directOutputRequestRevision))
                        SetDeviceSwitchFeedback(output: true, null);
                    if (output != true && inputRevision == Volatile.Read(ref _directInputRequestRevision))
                        SetDeviceSwitchFeedback(output: false, null);
                });
            }
            return;
        }

        if (output != false) SetDeviceSwitchFeedback(output: true, null);
        if (output != true) SetDeviceSwitchFeedback(output: false, null);
    }

    private void SetDeviceSwitchFeedback(bool output, LocalizedText? feedback)
    {
        if ((output ? OutputDeviceSwitchFeedback : InputDeviceSwitchFeedback) == feedback) return;
        if (output) OutputDeviceSwitchFeedback = feedback;
        else InputDeviceSwitchFeedback = feedback;
        OnPropertyChanged(output ? nameof(OutputDeviceSwitchFeedback) : nameof(InputDeviceSwitchFeedback));
        OnPropertyChanged(nameof(ActiveDeviceSwitchFeedback));
    }

    internal Task StopAudioEndpointTestAsync(AudioEndpointTestStopReason reason) => AudioTesting.StopAudioEndpointTestAsync(reason);
    internal Task ReconcileAudioEndpointTestDevicesAsync(CancellationToken cancellationToken) => AudioTesting.ReconcileAudioEndpointTestDevicesAsync(cancellationToken);
    private void RequestStopAudioEndpointTest(AudioEndpointTestStopReason reason) => AudioTesting.RequestStopAudioEndpointTest(reason);
}
