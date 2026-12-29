using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using AudioPilot.Localization;

namespace AudioPilot.Models;

/// <summary>Playback volume choices shown in the routine editor.</summary>
public enum RoutineVolumeMode { Exact, LowerOnly, Duck }

/// <summary>Routes a running application and adjusts volume or mute on its playback sessions.</summary>
public sealed class RoutineAppAudioRule : INotifyPropertyChanged
{
    private string _appPath = string.Empty;
    private RoutineDeviceReference? _output;
    private RoutineDeviceReference? _input;
    private bool _routeOnLaunch;
    private decimal? _volumePercent;
    private RoutineMuteAction _muteAction;
    private bool _duck;
    private bool _lowerOnly;
    private int _fadeMilliseconds;
    private int? _returnFadeMilliseconds;

    /// <summary>
    /// When enabled, <see cref="VolumePercent"/> is the percentage to subtract from each
    /// session's current level. A 75% reduction takes an 80% session to 20%.
    /// </summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool Duck
    {
        get => _duck;
        set => SetField(ref _duck, value);
    }

    /// <summary>Lower playback once when above the requested percentage, preserving quieter sessions.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool LowerOnly
    {
        get => _lowerOnly;
        set => SetField(ref _lowerOnly, value);
    }

    /// <summary>Volume transition duration for application and, by default, restoration. Zero is immediate. Mute never fades.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int FadeMilliseconds
    {
        get => _fadeMilliseconds;
        set => SetField(ref _fadeMilliseconds, value);
    }

    /// <summary>Optional restoration duration. Null follows the forward fade, zero restores immediately.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? ReturnFadeMilliseconds
    {
        get => _returnFadeMilliseconds;
        set => SetField(ref _returnFadeMilliseconds, value);
    }

    [JsonIgnore]
    internal bool ValidTransition => FadeMilliseconds is >= 0 and <= 2000
        && ReturnFadeMilliseconds is null or (>= 0 and <= 2000)
        && (!LowerOnly || (VolumePercent.HasValue && !Duck))
        && (VolumePercent.HasValue || (!Duck && FadeMilliseconds == 0 && ReturnFadeMilliseconds == null));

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
    public bool HasAction => HasRoute || HasSessionAction;

    internal bool HasSessionAction => VolumePercent.HasValue || MuteAction != RoutineMuteAction.Unchanged;
    internal bool HasRoute => Output != null || Input != null;
    internal bool ValidRoutes => (!RouteOnLaunch || HasRoute) && (Output == null || Output is { Playback: true, IsValid: true })
        && (Input == null || Input is { Playback: false, IsValid: true });

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RoutineDeviceReference? Output
    {
        get => _output;
        set { if (SetField(ref _output, value)) OnPropertyChanged(nameof(HasAction)); }
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RoutineDeviceReference? Input
    {
        get => _input;
        set { if (SetField(ref _input, value)) OnPropertyChanged(nameof(HasAction)); }
    }

    /// <summary>Also apply the selected devices on a verified app launch during an active automatic routine.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RouteOnLaunch
    {
        get => _routeOnLaunch;
        set => SetField(ref _routeOnLaunch, value);
    }

    public RoutineAppAudioRule Clone() => new()
    {
        AppPath = AppPath,
        Output = Output,
        Input = Input,
        RouteOnLaunch = RouteOnLaunch,
        VolumePercent = VolumePercent,
        MuteAction = MuteAction,
        Duck = Duck,
        LowerOnly = LowerOnly,
        FadeMilliseconds = FadeMilliseconds,
        ReturnFadeMilliseconds = ReturnFadeMilliseconds,
    };

    public RoutineAppAudioRule Normalize() => new()
    {
        AppPath = RoutineTriggerPathHelper.NormalizeTriggerTarget(AppPath),
        Output = Output,
        Input = Input,
        RouteOnLaunch = RouteOnLaunch,
        VolumePercent = VolumePercent is decimal level && Models.VolumePercent.IsValidLevel(level)
            ? Models.VolumePercent.NormalizeLevel(level)
            : VolumePercent,
        MuteAction = MuteAction,
        Duck = Duck,
        LowerOnly = LowerOnly,
        FadeMilliseconds = FadeMilliseconds,
        ReturnFadeMilliseconds = ReturnFadeMilliseconds,
    };

    public string FormatSummary(LocalizationService localization, bool showReturn = true)
    {
        string appName = RoutineTriggerPathHelper.GetTriggerDisplayName(AppPath, localization);
        List<string> actions = [];
        if (VolumePercent is decimal level)
        {
            actions.Add(FormatLevel(level, CultureInfo.CurrentCulture, showReturn));
        }

        if (MuteAction != RoutineMuteAction.Unchanged)
        {
            actions.Add(localization.FormatValue(MuteAction));
        }

        if (Output != null) actions.Add(Output.FormatDisplayName(localization));
        if (Input != null) actions.Add(Input.FormatDisplayName(localization));
        if (RouteOnLaunch) actions.Add(localization["Routine_RouteOnLaunchShort"]);
        return actions.Count > 0 ? $"{appName}: {string.Join(", ", actions)}" : appName;
    }

    public string FormatCliSummary(bool redact, bool showReturn = true, bool showLaunch = true)
    {
        string displayName = RoutineTriggerPathHelper.GetTriggerDisplayName(AppPath, LocalizationService.English);
        string appLabel = redact ? Logging.LogPrivacy.Process(displayName) : displayName;
        List<string> actions = [];
        if (VolumePercent is decimal level)
        {
            actions.Add(FormatLevel(level, CultureInfo.InvariantCulture, showReturn));
        }

        if (MuteAction != RoutineMuteAction.Unchanged)
        {
            actions.Add(MuteAction.ToString());
        }

        if (Output != null) actions.Add(redact ? "output [redacted]" : Output.DisplayName);
        if (Input != null) actions.Add(redact ? "input [redacted]" : Input.DisplayName);
        if (showLaunch && RouteOnLaunch) actions.Add("also on launch");
        return actions.Count > 0 ? $"{appLabel} ({string.Join(", ", actions)})" : appLabel;
    }

    internal string FormatLevel(decimal level, CultureInfo culture, bool showReturn = true) =>
        (Duck ? "−" : LowerOnly ? "≤ " : string.Empty) + level.ToString("0.#", culture) + "%"
        + (showReturn && ReturnFadeMilliseconds is int restore
            ? $" · {FadeMilliseconds.ToString(culture)} → {restore.ToString(culture)} ms"
            : FadeMilliseconds > 0 ? $" · {FadeMilliseconds.ToString(culture)} ms" : string.Empty);

    public bool ValueEquals(RoutineAppAudioRule? other) =>
        other != null
        && string.Equals(NormalizedTargetKey, other.NormalizedTargetKey, StringComparison.OrdinalIgnoreCase)
        && Output == other.Output && Input == other.Input && RouteOnLaunch == other.RouteOnLaunch
        && Duck == other.Duck && LowerOnly == other.LowerOnly && FadeMilliseconds == other.FadeMilliseconds
        && ReturnFadeMilliseconds == other.ReturnFadeMilliseconds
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
