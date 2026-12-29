using AudioPilot.Localization;
using AudioPilot.Models;

namespace AudioPilot.ViewModels;

public partial class AppViewModel
{
    private readonly LocalizationService? _localization;

    public LocalizationService Localization => _localization ?? LocalizationService.Default;

    public string SettingsLanguageDraft
    {
        get => SettingsEditor.SettingsLanguageDraft;
        set => SettingsEditor.SettingsLanguageDraft = value;
    }

    private void LoadLanguage(string? language) => SettingsEditor.LoadLanguage(language);

    private void RefreshLocalizedDeviceAndRoutineLabels()
    {
        if (Routines.Count > 1) RefreshRoutineConflictIndicators();
        foreach (CycleDevice device in OutputCycleDevices)
        {
            if (device.HasVolumeCap || device.HasStereoBalance)
            {
                device.RefreshDisplayName();
            }
        }
    }

    private void PublishCliLanguage(Settings settings, long editRevision)
    {
        if (!_dispatcher.CheckAccess())
        {
            if (AppDispatcherHelper.IsDispatcherUnavailable(_dispatcher)) return;
            try
            {
                _dispatcher.Invoke(() => PublishCliLanguage(settings, editRevision));
            }
            catch (OperationCanceledException) when (AppDispatcherHelper.IsDispatcherUnavailable(_dispatcher))
            {
            }
            catch (InvalidOperationException) when (AppDispatcherHelper.IsDispatcherUnavailable(_dispatcher))
            {
            }

            return;
        }

        bool preserveDraft = CurrentSettings is { } previous
            && SettingsLanguageDraft != LocalizationService.NormalizeLanguage(previous.App.Language);
        lock (_settingsLock)
        {
            _cachedSettings = settings;
        }

        UpdateLastSettingsWriteTime();
        if (!preserveDraft && SettingsEditor.LanguageEditRevision == editRevision && !_isCleaningUp && !IsRuntimeShutdownRequested)
        {
            using var suppression = SuppressAutoSave();
            LoadLanguage(settings.App.Language);
        }

        QueueSettingsFeedbackRefresh();
    }
}
