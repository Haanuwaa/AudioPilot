using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using AudioPilot.Localization;

namespace AudioPilot.Models;

/// <summary>Targets a specific application's playback audio session for volume and/or mute adjustments inside a routine.</summary>
public sealed class RoutineAppAudioRule : INotifyPropertyChanged
{
    private string _appPath = string.Empty;
    private decimal? _volumePercent;
    private RoutineMuteAction _muteAction;

    public string AppPath
    {
        get => _appPath;
        set
        {
            string normalized = value?.Trim() ?? string.Empty;
            if (!SetField(ref _appPath, normalized))
            {
                return;
            }

            OnPropertyChanged(nameof(NormalizedTargetKey));
            OnPropertyChanged(nameof(HasValidTarget));
        }
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? VolumePercent
    {
        get => _volumePercent;
        set
        {
            if (!SetField(ref _volumePercent, value))
            {
                return;
            }

            OnPropertyChanged(nameof(HasAction));
        }
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public RoutineMuteAction MuteAction
    {
        get => _muteAction;
        set
        {
            if (!SetField(ref _muteAction, value))
            {
                return;
            }

            OnPropertyChanged(nameof(HasAction));
        }
    }

    [JsonIgnore]
    public string NormalizedTargetKey => RoutineTriggerPathHelper.NormalizeTriggerTarget(_appPath);

    [JsonIgnore]
    public bool HasValidTarget => RoutineTriggerPathHelper.LooksLikeSupportedStartupTarget(NormalizedTargetKey);

    [JsonIgnore]
    public bool HasAction => VolumePercent.HasValue || MuteAction != RoutineMuteAction.Unchanged;

    public RoutineAppAudioRule Clone() => new()
    {
        AppPath = AppPath,
        VolumePercent = VolumePercent,
        MuteAction = MuteAction,
    };

    public RoutineAppAudioRule Normalize() => new()
    {
        AppPath = RoutineTriggerPathHelper.NormalizeTriggerTarget(AppPath),
        VolumePercent = VolumePercent is decimal level && Models.VolumePercent.IsValidLevel(level)
            ? Models.VolumePercent.NormalizeLevel(level)
            : VolumePercent,
        MuteAction = MuteAction,
    };

    public string FormatSummary(LocalizationService localization)
    {
        string appName = RoutineTriggerPathHelper.GetTriggerDisplayName(AppPath, localization);
        List<string> actions = [];
        if (VolumePercent is decimal level)
        {
            actions.Add($"{level.ToString("0.#", CultureInfo.CurrentCulture)}%");
        }

        if (MuteAction != RoutineMuteAction.Unchanged)
        {
            actions.Add(localization.FormatValue(MuteAction));
        }

        return actions.Count > 0 ? $"{appName}: {string.Join(", ", actions)}" : appName;
    }

    public string FormatCliSummary(bool redact)
    {
        string displayName = RoutineTriggerPathHelper.GetTriggerDisplayName(AppPath, LocalizationService.English);
        string appLabel = redact ? Logging.LogPrivacy.Process(displayName) : displayName;
        List<string> actions = [];
        if (VolumePercent is decimal level)
        {
            actions.Add($"{level.ToString("0.#", CultureInfo.InvariantCulture)}%");
        }

        if (MuteAction != RoutineMuteAction.Unchanged)
        {
            actions.Add(MuteAction.ToString());
        }

        return actions.Count > 0 ? $"{appLabel} ({string.Join(", ", actions)})" : appLabel;
    }

    public bool ValueEquals(RoutineAppAudioRule? other) =>
        other != null
        && string.Equals(NormalizedTargetKey, other.NormalizedTargetKey, StringComparison.OrdinalIgnoreCase)
        && VolumePercent == other.VolumePercent
        && MuteAction == other.MuteAction;

    public event PropertyChangedEventHandler? PropertyChanged;

    private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(field, value))
        {
            return false;
        }

        field = value;
        OnPropertyChanged(propertyName);
        return true;
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null) =>
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
}
