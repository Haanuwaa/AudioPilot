using System.Windows;
using AudioPilot.Models;
using AudioPilot.Services.Routines;

namespace AudioPilot.ViewModels;

internal enum MixerAppAction { Route, Lower, StartingVolume, Shortcuts, Cycle }

public partial class AppViewModel
{
    private bool _openingMixerAction;

    internal async Task OpenMixerActionAsync(AudioSessionItem item, MixerAppAction action)
    {
        if (_openingMixerAction || !CanEditManagedList || !item.IsApplication ||
            (item.IsRecordingApplication && action is not (MixerAppAction.Route or MixerAppAction.Cycle))) return;
        _openingMixerAction = true;
        try
        {
            string? target = null;
            if (item.ProcessId is > 0 and <= int.MaxValue && item.ProcessStartedTicks is > 0)
            {
                int pid = (int)item.ProcessId.Value;
                long expected = item.ProcessStartedTicks.Value;
                var process = await Task.Run(() => _routineRuntime.ProcessSnapshots.TryCapture(pid), ShutdownToken);
                if (process is { } current && current.ProcessId == pid && current.StartTimeUtcTicks == expected
                    && item.ProcessStartedTicks == expected)
                    target = RoutineMixSnapshot.ApplicationTarget(current);
            }
            if (IsRuntimeShutdownRequested || !CanEditManagedList) return;
            if (string.IsNullOrEmpty(target))
            {
                await _dialogs.ShowErrorAsync(Localization["Mixer_VerifyFailed"], Localization["Ui_Applications"]);
                return;
            }
            if (action == MixerAppAction.Shortcuts)
            {
                await EditSpecificAppShortcutsAsync(target);
                return;
            }
            if (!await ShowWindowAsync(ShutdownToken) || !CanEditManagedList ||
                Application.Current?.MainWindow is not { IsEnabled: true, IsVisible: true } owner) return;
            if (action == MixerAppAction.Cycle)
            {
                AddAppDeviceCycle(owner, target, !item.IsRecordingApplication);
                return;
            }
            var draft = CreateMixerDraft(action, target, BuildNextRoutineName(), item.Volume);
            AddRoutineDraft(owner, draft, action, item.IsRecordingApplication);
        }
        catch (OperationCanceledException) when (IsRuntimeShutdownRequested) { }
        catch (Exception ex)
        {
            _logger.Debug("AppViewModel", () => $"mixer-action-failed | error={ex.GetType().Name}", nameof(OpenMixerActionAsync));
            if (!IsRuntimeShutdownRequested)
                await _dialogs.ShowErrorAsync(Localization["Mixer_VerifyFailed"], Localization["Ui_Applications"]);
        }
        finally { _openingMixerAction = false; }
    }

    internal static AudioRoutine CreateMixerDraft(MixerAppAction action, string target, string name, float volume)
    {
        var draft = new AudioRoutine { Name = name, Enabled = true };
        switch (action)
        {
            case MixerAppAction.Route:
                // The current stream may follow a default. Let the user choose a device.
                draft.RouteToApplication = true;
                draft.TargetAppPath = target;
                break;
            case MixerAppAction.Lower:
                draft.TriggerKind = RoutineTriggerKind.Application;
                draft.ApplicationTriggerMode = ApplicationTriggerMode.CaptureActive;
                draft.RestorePreviousAudioOnDeactivate = true;
                draft.AppAudioRules = [new() { AppPath = target, Duck = true, VolumePercent = 50m }];
                break;
            case MixerAppAction.StartingVolume:
                // Process launch can precede creation of the playback session.
                draft.TriggerKind = RoutineTriggerKind.Application;
                draft.ApplicationTriggerMode = ApplicationTriggerMode.PlaybackActive;
                draft.TriggerAppPath = target;
                draft.RouteToApplication = true;
                draft.TargetAppPath = target;
                if (volume is >= 0 and <= 100) draft.AppVolumePercent = VolumePercent.NormalizeLevel((decimal)volume);
                break;
            default: throw new ArgumentOutOfRangeException(nameof(action));
        }
        return draft;
    }

    private async Task ShowTrayClicksAsync()
    {
        if (await ShowWindowAsync(MainWindowOpenTarget.Settings, cancellationToken: ShutdownToken)
            && Application.Current?.MainWindow is MainWindow owner && ReferenceEquals(owner.AppViewModel, this))
            owner.FocusTrayClicks();
    }
}
