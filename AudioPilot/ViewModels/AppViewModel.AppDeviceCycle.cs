using System.Windows;
using AudioPilot.Cli;
using AudioPilot.Models;
using AudioPilot.Services.Routines;

namespace AudioPilot.ViewModels;

public partial class AppViewModel
{
    private void AddAppDeviceCycle(Window owner, string target, bool output)
    {
        var window = new AppDeviceCycleWindow(Localization, target, output,
            output ? OutputInventory : InputInventory, BuildCurrentHotkeySnapshot());
        if (DialogWindowHelper.ShowOwnedDialog(window, owner) != true || !CanEditManagedList ||
            IsRuntimeShutdownRequested || !owner.IsVisible || window.Drafts.Length < 2) return;

        SelectedSettingsTabIndex = 2;
        int start = Routines.Count;
        _isApplyingRoutines = true;
        try
        {
            foreach (var draft in window.Drafts)
            {
                AttachRoutinePropertyHandler(draft);
                Routines.Add(draft);
            }
            ReindexRoutines();
            SelectedRoutineIndex = start;
        }
        finally { _isApplyingRoutines = false; }
        RefreshAfterRoutineCollectionChanged();
    }

    private async Task<RoutineCycleResult> CycleAppDevicesAsync(AudioRoutine[] members, CancellationToken token)
    {
        var first = members.First(r => r.Enabled);
        try
        {
            var target = first.TargetAppPath;
            var (candidates, closed) = await Task.Run(() =>
            {
                var processes = _routineRuntime.ProcessSnapshots.CaptureAll(
                    CliRoutineExecutionPolicy.GetCaptureOptionsForTriggerTarget(target));
                var matches = processes.Where(p => p.ProcessId > 0 && RoutineApplicationRouting.IsRoutineAppDirectMatch(target, p))
                    .ToDictionary(p => (uint)p.ProcessId, p => p.StartTimeUtcTicks);
                return (matches, matches.Count == 0 && RoutineApplicationRouting.GetApplicationPresence(target, processes) == false);
            }, token);
            if (candidates.Count == 0)
            {
                string code = closed ? "routine-target-app-not-running" : CliRoutineExecutionPolicy.TargetAppUnavailableCode;
                foreach (var member in members.Where(r => r.Enabled))
                    SetRoutineLastRunState(member, RoutineLastRunState.Skipped,
                        closed ? "Skipped (app not running)" : "Skipped (app state unavailable)", skipCode: code);
                return new(code);
            }

            bool output = first.HasOutputTarget;
            var check = await _audio.CheckAppCycleAsync(candidates, output, token);
            if (check == null || IsRuntimeShutdownRequested || IsUpdateAdmissionBlocked) return new(AppDeviceCycle.Unavailable);
            uint id = check.Process.Id;
            var result = await AppDeviceCycle.ApplyAsync(members, check, (device, ct) =>
                RunManualApplicationRoutingAsync(id, output,
                    () => _audio.ChangeApplicationRoutingAsync(id, output, check.Process.Started, device, check, ct), ct), token);
            if (result.Routine is { } selected)
            {
                CompleteRoutineExecution(selected, "hotkey", false, (int)id, result.Execution);
                if (selected.PlaySoundAfterApplying && result.Execution.CanPlayCompletionSound)
                    QueueRoutineCue(selected.Id, true, () => !token.IsCancellationRequested);
            }
            return result;
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { throw; }
        catch (Exception ex)
        {
            _logger.Warning("AppViewModel", $"cycle-app-device-failed | error={ex.GetType().Name}");
            return new(AppDeviceCycle.Unavailable);
        }
    }
}
