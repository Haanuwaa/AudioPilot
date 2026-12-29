using AudioPilot.Coordinators;
using AudioPilot.Models;

namespace AudioPilot.ViewModels;

public partial class AppViewModel
{
    private bool CannotRepairReferences() =>
        IsExportingSettings || IsResettingPerAppAudio || IsResettingSettings || _isApplyingSettings
        || _isSaving || IsSavingRoutines || _isCleaningUp || IsRuntimeShutdownRequested || HasPendingLocalEditsForRefresh();

    private async Task<string> ReviewMissingReferencesAsync(DiagnosticsWindow owner, CancellationToken token)
    {
        if (CannotRepairReferences()) return "Repair_Pending";
        Settings ReadSaved() => _settings.LoadSettingsReadOnly(allowRecovery: false);
        var baseline = await Task.Run(() => _settings.SettingsFileExists() ? ReadSaved() : null, token);
        if (baseline == null) return "Repair_Clear";
        var (scan, issues) = await ScanAsync();
        token.ThrowIfCancellationRequested();
        if (issues.Count == 0) return scan.Complete ? "Repair_Clear" : "Repair_Incomplete";
        if (CannotRepairReferences()) return "Repair_Pending";

        var dialog = new ReferenceRepairWindow(scan, issues, Localization, ApplyAsync);
        return DialogWindowHelper.ShowOwnedDialog(dialog, owner) == true ? "Message_SettingsSavedSuccessfully" : "";

        async Task<(ReferenceRepair Scan, IReadOnlyList<MissingReference> Issues)> ScanAsync()
        {
            var inventory = await RunDiagnosticsWorkAsync(ct => ComThreadingHelper.RunOnCoreAudioThreadAsync(
                () => new ReferenceRepair(_audio.ReadActiveDeviceInventory(true), _audio.ReadActiveDeviceInventory(false)), ct),
                "diagnostics-reference-check", cancellationToken: token);
            return (inventory, await Task.Run(() => inventory.Scan(baseline), token));
        }

        async Task<string?> ApplyAsync(MissingReference selected, string target)
        {
            if (CannotRepairReferences()) return "Repair_Pending";
            var (current, unresolved) = await ScanAsync();
            if (!unresolved.Any(item => item.Kind == selected.Kind && item.Identity == selected.Identity && item.Target == selected.Target
                && item.Status == selected.Status && item.Uses.SequenceEqual(selected.Uses))) return "Repair_Stale";

            if (selected.Kind != ReferenceKind.Application)
            {
                var before = scan.Devices(selected.Kind).FirstOrDefault(device => device.Id == target);
                var after = current.Devices(selected.Kind).FirstOrDefault(device => device.Id == target);
                if (before == null || after == null || before.StableId != after.StableId || before.Name != after.Name)
                    return "Repair_Stale";
            }
            var candidate = await Task.Run(() => current.Prepare(baseline, selected, target), token);
            if (candidate == null) return "Repair_Invalid";
            token.ThrowIfCancellationRequested();
            if (CannotRepairReferences()) return "Repair_Pending";

            using var activeSave = BeginActiveSettingsSave();
            using var suppression = SuppressAutoSave();
            IsApplyingSettings = true;
            try
            {
                var changed = await AppSettingsTransferCoordinator.CommitPreparedImportAsync(
                    baseline, candidate, ReadSaved, _settingsWriteSemaphore,
                    settings => SaveSettingsWithStartupRegistration(settings, savedBaseline: baseline),
                    PublishCliPersistedSettings, token);
                return changed == null ? null : "Repair_Stale";
            }
            finally
            {
                IsApplyingSettings = false;
                if (!_isCleaningUp && !IsRuntimeShutdownRequested && IsPersistedAutoSaveEnabled() && HasPendingLocalEditsForRefresh())
                    QueueAutoSave(nameof(ReviewMissingReferencesAsync));
            }
        }
    }
}
