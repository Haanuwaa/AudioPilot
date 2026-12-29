using System.Windows;
using AudioPilot.Services.Routines;

namespace AudioPilot.ViewModels;

public partial class AppViewModel
{
    private bool _capturingMix;

    private async Task SaveMixAsRoutineAsync()
    {
        if (!CanEditManagedList || _capturingMix) return;
        _capturingMix = true;
        try
        {
            // A flyout can disappear on deactivation. Always own both dialogs from
            // the main window, which also exposes the pending routine after Add.
            if (!await ShowWindowAsync(ShutdownToken)) return;
            var owner = Application.Current?.MainWindow;
            if (!CanEditManagedList || owner is not { IsVisible: true, IsEnabled: true }) return;
            RefreshRoutineDeviceOptions();
            using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(ShutdownToken);
            var window = new MixCaptureWindow(Localization);
            var token = lifetime.Token;
            window.Closed += (_, _) => lifetime.Cancel();

            async void LoadMix()
            {
                try
                {
                    var selection = await CaptureMixAsync(token);
                    if (!token.IsCancellationRequested) window.ShowSelection(selection);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
                catch (Exception ex)
                {
                    _logger.Debug("AppViewModel", () => $"mix-read-failed | error={ex.GetType().Name}", nameof(SaveMixAsRoutineAsync));
                    if (!token.IsCancellationRequested) window.ShowSelection(null);
                }
            }

            if (DialogWindowHelper.ShowOwnedDialog(window, owner, onPresented: LoadMix) == true
                && CanEditManagedList && owner.IsVisible && window.DataContext is RoutineMixSelection selection
                && selection.CreateDraft(BuildNextRoutineName()) is { } draft)
                AddRoutineDraft(owner, draft);
        }
        catch (OperationCanceledException) when (IsRuntimeShutdownRequested) { }
        catch (Exception ex)
        {
            _logger.Debug("AppViewModel", () => $"mix-review-failed | error={ex.GetType().Name}", nameof(SaveMixAsRoutineAsync));
            if (!IsRuntimeShutdownRequested)
                await _dialogs.ShowErrorAsync(Localization["Mix_Failed"], Localization["Mix_Title"]);
        }
        finally { _capturingMix = false; }
    }

    private async Task<RoutineMixSelection?> CaptureMixAsync(CancellationToken token)
    {
        // Allow trailing slider writes to land. A timeout must never turn the
        // optimistic value displayed by the mixer into a persistent action.
        for (int i = 0; i < 50 && HasPendingWrites(); i++) await Task.Delay(20, token);
        if (HasPendingWrites()) return null;

        var apps = await Task.Run(() => RoutineMixSnapshot.Capture(_routineRuntime.ProcessSnapshots,
            () => RoutineAppSessionAudioService.ReadMixLevels(_audio, _logger), token), token);
        token.ThrowIfCancellationRequested();
        if (apps.Apps.Count != 0)
        {
            try { apps = await _audio.ReadMixOutputsAsync(apps, token); }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // Preference access is optional. Keep the verified session settings.
                apps = apps with { Apps = [.. apps.Apps.Select(app => app with { OutputSkipped = true })] };
            }
        }
        token.ThrowIfCancellationRequested();
        var setup = await CaptureCurrentAudioSetupSnapshotAsync(token);
        token.ThrowIfCancellationRequested();
        return !CanEditManagedList || HasPendingWrites() ? null : new RoutineMixSelection(apps, setup, Localization);

        bool HasPendingWrites() => _mixer?.HasPendingMixEdits == true || _inputMixer?.HasPendingMixEdits == true;
    }
}
