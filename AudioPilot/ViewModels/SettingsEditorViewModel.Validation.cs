using System.Collections;
using System.ComponentModel;
using AudioPilot.Localization;
using AudioPilot.Models;

namespace AudioPilot.ViewModels;

public sealed partial class SettingsEditorViewModel
{
    private static readonly Dictionary<string, LocalizedText> SettingsFieldHelp = new(StringComparer.Ordinal)
    {
        [nameof(SettingsOverlayDurationSecondsDraft)] = new("Message_OverlayDurationHelp"),
        [nameof(SettingsSeekStepSecondsDraft)] = new("Message_SeekStepHelp"),
        [nameof(SettingsOutputVolumeStepPercentDraft)] = new("Message_OutputVolumeStepHelp"),
        [nameof(SettingsInputVolumeStepPercentDraft)] = new("Message_InputVolumeStepHelp"),
        [nameof(SettingsForegroundVolumeStepPercentDraft)] = new("Message_AppVolumeStepHelp"),
    };

    private readonly Dictionary<string, string> _settingsFieldErrors = [with(StringComparer.Ordinal)];
    private readonly Dictionary<string, LocalizedText> _settingsFieldGuidance = new(SettingsFieldHelp, StringComparer.Ordinal);

    public bool HasErrors => _settingsFieldErrors.Count != 0;
    public IReadOnlyDictionary<string, LocalizedText> SettingsFieldGuidance => _settingsFieldGuidance;
    public event EventHandler<DataErrorsChangedEventArgs>? ErrorsChanged;

    public IEnumerable GetErrors(string? propertyName)
    {
        string[] errors = propertyName != null && _settingsFieldErrors.ContainsKey(propertyName)
            ? [_localization.Format(_settingsFieldGuidance[propertyName])] : [];
        return errors;
    }

    internal void NotifyErrorLanguageChanged()
    {
        foreach (string name in _settingsFieldErrors.Keys.ToArray())
            ErrorsChanged?.Invoke(this, new DataErrorsChangedEventArgs(name));
    }

    internal void RefreshFieldValidation()
    {
        bool hadErrors = HasErrors;
        bool changed = false;
        Set(nameof(SettingsOverlayDurationSecondsDraft), !SettingsOverlayEnabledDraft || TryGetOverlayDurationSeconds(out _), new("Message_OverlayDurationRange"));
        Set(nameof(SettingsSeekStepSecondsDraft), MediaSeekStep.TryParse(NumericDraft.Normalize(SettingsSeekStepSecondsDraft), out _, allowDecimalComma: true), new("Validation_SeekStep"));
        Set(nameof(SettingsForegroundVolumeStepPercentDraft), TryGetVolumeStepPercent(SettingsForegroundVolumeStepPercentDraft, out _)
            || (!HasSpecificVolumeStep && !HasConfiguredHotkeyDraft(SettingsForegroundVolumeUpHotkeyDraft) && !HasConfiguredHotkeyDraft(SettingsForegroundVolumeDownHotkeyDraft)), new("Validation_VolumeSteps"));
        Set(nameof(SettingsOutputVolumeStepPercentDraft), TryGetVolumeStepPercent(SettingsOutputVolumeStepPercentDraft, out _)
            || (!HasConfiguredHotkeyDraft(SettingsOutputVolumeUpHotkeyDraft) && !HasConfiguredHotkeyDraft(SettingsOutputVolumeDownHotkeyDraft)), new("Validation_VolumeSteps"));
        Set(nameof(SettingsInputVolumeStepPercentDraft), TryGetVolumeStepPercent(SettingsInputVolumeStepPercentDraft, out _)
            || (!HasConfiguredHotkeyDraft(SettingsInputVolumeUpHotkeyDraft) && !HasConfiguredHotkeyDraft(SettingsInputVolumeDownHotkeyDraft)), new("Validation_VolumeSteps"));
        if (changed) OnPropertyChanged(nameof(SettingsFieldGuidance));
        if (hadErrors != HasErrors) OnPropertyChanged(nameof(HasErrors));

        void Set(string name, bool valid, LocalizedText message)
        {
            string? next = valid ? null : LocalizationService.English.Format(message);
            if (_settingsFieldErrors.GetValueOrDefault(name) == next) return;
            if (next == null) _settingsFieldErrors.Remove(name);
            else _settingsFieldErrors[name] = next;
            _settingsFieldGuidance[name] = valid ? SettingsFieldHelp[name] : message;
            changed = true;
            ErrorsChanged?.Invoke(this, new DataErrorsChangedEventArgs(name));
        }
    }

    internal bool TryGetOverlayDurationSeconds(out double value)
    {
        value = 0;
        if (!DecimalInput.TryParse(NumericDraft.Normalize(SettingsOverlayDurationSecondsDraft).AsSpan().Trim(), allowDecimalComma: true, out decimal parsed))
        {
            return false;
        }

        value = (double)parsed;
        return double.IsFinite(value) && value >= 0.5 && value <= 10.0;
    }

    internal static bool TryGetVolumeStepPercent(string rawValue, out decimal value) =>
        VolumePercent.TryParseStep(NumericDraft.Normalize(rawValue), out value, allowDecimalComma: true);

    internal static bool HasConfiguredHotkeyDraft(string? value) =>
        !string.IsNullOrWhiteSpace(value);

    internal static bool TryResolveVolumeStepPercent(string rawValue, decimal fallbackValue, bool required, out decimal value)
    {
        if (TryGetVolumeStepPercent(rawValue, out value))
        {
            return true;
        }

        value = fallbackValue;
        return !required;
    }
}
