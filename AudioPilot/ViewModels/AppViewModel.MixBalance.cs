using System.Windows;
using AudioPilot.Models;

namespace AudioPilot.ViewModels;

public partial class AppViewModel
{
    private MixBalanceWindow? _balanceWindow;
    private bool _openingBalance;
    private readonly Lock _balanceGate = new();
    private (int Value, bool Relative, MixBalanceSettings? Pair, Func<bool>? Current)? _pendingBalance;
    private bool _balanceBusy;
    private int _monitoringBalance;
    internal int? MixOffset => CurrentSettings?.Hotkeys.Volume.MixBalance == null ? null : _audio.MixOffset;

    internal void ApplyMidiMixBalance(bool relative, float percent)
    {
        if (float.IsFinite(percent)) QueueBalance(relative, (int)Math.Round(Math.Clamp(percent, -200, 200), MidpointRounding.AwayFromZero));
    }

    private void QueueBalance(bool relative, int value, Func<bool>? current = null)
    {
        if (IsRuntimeShutdownRequested || IsUpdateAdmissionBlocked || _isCleaningUp) return;
        // An offset spans -100..100. A coalesced turn can traverse all 200 points.
        value = relative ? Math.Clamp(value, -200, 200) : Math.Clamp(value, -100, 100);
        var pair = CurrentSettings?.Hotkeys.Volume.MixBalance;
        lock (_balanceGate)
        {
            if (relative && _pendingBalance is { } last && last.Pair == pair)
            {
                relative = last.Relative;
                int limit = relative ? 200 : 100;
                value = Math.Clamp(last.Value + value, -limit, limit);
            }
            _pendingBalance = (value, relative, pair, current);
            if (_balanceBusy) return;
            _balanceBusy = true;
        }
        RunBackgroundWork(DrainBalanceAsync, "balance", onDiscarded: DiscardBalance);
    }

    private void DiscardBalance()
    {
        lock (_balanceGate)
        {
            _pendingBalance = null;
            _balanceBusy = false;
        }
    }

    private async Task DrainBalanceAsync(CancellationToken token)
    {
        try
        {
            while (!token.IsCancellationRequested)
            {
                (int Value, bool Relative, MixBalanceSettings? Pair, Func<bool>? Current) request;
                lock (_balanceGate)
                {
                    if (!_pendingBalance.HasValue) { _balanceBusy = false; return; }
                    request = _pendingBalance.Value;
                    _pendingBalance = null;
                }
                if (request.Pair != CurrentSettings?.Hotkeys.Volume.MixBalance || request.Current?.Invoke() == false) continue;
                var result = await ApplyBalanceAsync(request.Value, request.Relative, token);
                if (result != "applied")
                {
                    DiscardBalance();
                    return;
                }
            }
            DiscardBalance();
        }
        catch { DiscardBalance(); throw; }
    }

    private async Task<string> ApplyBalanceAsync(int value, bool relative, CancellationToken token, bool check = false)
    {
        if (_isCleaningUp || IsRuntimeShutdownRequested || IsUpdateAdmissionBlocked) return "busy";
        var volume = CurrentSettings?.Hotkeys.Volume;
        bool valid = volume?.MixBalance is { } pair && pair.Valid;
        HashSet<string> left = [], right = [];
        if (valid) valid = volume!.MixBalance!.TryResolve(volume.SpecificApps, out left, out right);
        string code = valid || _audio.NeedsMixCheck || (!relative && value == 0)
            ? await _audio.ApplyMixBalanceAsync(left, right, valid ? value : 0, valid && relative, token)
            : "unavailable";
        EnsureBalanceMonitor();
        if (!check || code != "applied")
            await _dispatcher.InvokeAsync(() =>
            {
                if (IsRuntimeShutdownRequested) return;
                if (_balanceWindow != null) _balanceWindow.UpdateOffset(_audio.MixOffset, code);
                else if (!check)
                    _overlay.Show(code == "applied" ? Localization["Balance_Title"] + "  " + MixBalanceWindow.FormatOffset(_audio.MixOffset)
                        : Localization[code == "changed" ? "Balance_Changed" : "Balance_Unavailable"]);
            });
        return code;
    }

    private void EnsureBalanceMonitor()
    {
        if (!IsRuntimeShutdownRequested && !_isCleaningUp && _audio.NeedsMixCheck &&
            Interlocked.CompareExchange(ref _monitoringBalance, 1, 0) == 0)
            RunBackgroundWork(MonitorBalanceAsync, "balance-monitor", onDiscarded: () => Volatile.Write(ref _monitoringBalance, 0));
    }

    private async Task MonitorBalanceAsync(CancellationToken token)
    {
        try
        {
            while (!IsRuntimeShutdownRequested && _audio.NeedsMixCheck)
            {
                await Task.Delay(1000, token);
                await ApplyBalanceAsync(0, true, token, check: true);
            }
            if (!IsRuntimeShutdownRequested)
                await _dispatcher.InvokeAsync(() =>
                {
                    if (_audio.MixOffset == 0) _balanceWindow?.SyncStoppedBalance();
                });
        }
        finally
        {
            Volatile.Write(ref _monitoringBalance, 0);
            if (!token.IsCancellationRequested) EnsureBalanceMonitor();
        }
    }

    internal async Task ShowMixBalanceAsync(AudioSessionItem[]? selection = null)
    {
        if (_openingBalance || IsRuntimeShutdownRequested || IsUpdateAdmissionBlocked || _isCleaningUp) return;
        if (_balanceWindow != null) { _balanceWindow.Activate(); return; }
        _openingBalance = true;
        try
        {
            // Freeze the selected process identities before discovery. PIDs alone can be reused.
            var pair = selection is { Length: 2 } ? selection.Select(static row =>
                (row.ProcessId, row.ProcessStartedTicks)).ToArray() : null;
            var snapshot = await _audio.CheckDeviceRoutingAsync(true, ShutdownToken);
            var apps = await Task.Run(() => snapshot.Applications.Select(app => (app.Process,
                Target: SpecificAppTarget.MemberIdentity(SpecificAppTarget.ReadIdentity((int)app.Process.Id), app.Process.Started)))
                .Where(static app => app.Target != null).ToArray(), ShutdownToken);
            string? Resolve(int index) => apps.FirstOrDefault(app => pair != null &&
                app.Process.Id == pair[index].ProcessId && app.Process.Started == pair[index].ProcessStartedTicks).Target;
            if (IsRuntimeShutdownRequested || IsUpdateAdmissionBlocked || CurrentSettings is not { } settings) return;
            var app = Application.Current;
            var previous = app?.MainWindow;
            var window = new MixBalanceWindow(Localization, settings, apps.Select(static a => a.Target!), _audio.MixOffset, SaveBalanceAsync,
                value =>
                {
                    if (value == 0 || _balanceWindow?.Matches(CurrentSettings?.Hotkeys.Volume) == true)
                        QueueBalance(false, value);
                    else _balanceWindow?.UpdateOffset(_audio.MixOffset, "changed");
                }, SettingsEditor.RefreshBalanceRegistrationWarning, pair == null ? null : (Resolve(0), Resolve(1)));
            if (app != null && ReferenceEquals(app.MainWindow, window)) app.MainWindow = previous;
            _balanceWindow = window;
            window.Closed += (_, _) => _balanceWindow = null;
            window.Show();
        }
        catch (OperationCanceledException) when (IsRuntimeShutdownRequested) { }
        catch (Exception ex)
        {
            _balanceWindow = null;
            _logger.Warning("AppViewModel", $"mix-balance-unavailable | hresult=0x{ex.HResult:X8}");
            if (!IsRuntimeShutdownRequested) await _dialogs.ShowErrorAsync(Localization["Balance_Unavailable"], Localization["Balance_Title"]);
        }
        finally { _openingBalance = false; }
    }

    private async Task<string?> SaveBalanceAsync(MixBalanceSettings? expected, MixBalanceSettings? replacement)
    {
        if (!CanEditManagedList || IsApplyingSettings || IsSaving || IsExportingSettings) return "Groups_Pending";
        using var save = BeginActiveSettingsSave();
        IsApplyingSettings = true;
        try
        {
            return await ExecuteSettingsWriteAsync(async () =>
            {
                if (GetCachedSettingsSnapshot() is not { } baseline || baseline.Hotkeys.Volume.MixBalance != expected ||
                    await HasSettingsFileChangedAsync()) return "Repair_Stale";
                if (!SettingsEditor.MatchesSpecificApps(baseline.Hotkeys.Volume.SpecificApps)) return "Groups_Pending";
                if (replacement != null && !replacement.TryResolve(baseline.Hotkeys.Volume.SpecificApps, out _, out _))
                    return "Mix_Invalid";
                var updated = baseline.Clone();
                updated.Hotkeys.Volume.MixBalance = replacement;
                if (ValidateSettingsForCommit(updated).HasBlockingIssues) return "Balance_Conflict";
                if (_audio.MixOffset != 0) await ApplyBalanceAsync(0, false, ShutdownToken);
                await Task.Run(() => _settings.SaveSettings(updated), ShutdownToken);
                if (CommitSavedSettingsDuringShutdown(updated)) return null;
                using var suppression = SuppressAutoSave();
                lock (_settingsLock) _cachedSettings = updated;
                UpdateLastSettingsWriteTime();
                _hotkeyRegistrationCoordinator.RefreshSpecificApps(updated);
                RefreshRegistrationWarningsForAllHotkeys(updated);
                return null;
            }, cancellationToken: ShutdownToken);
        }
        finally
        {
            IsApplyingSettings = false;
            if (!IsRuntimeShutdownRequested && IsPersistedAutoSaveEnabled() && HasPendingLocalEditsForRefresh())
                QueueAutoSave(nameof(SaveBalanceAsync));
        }
    }
}
