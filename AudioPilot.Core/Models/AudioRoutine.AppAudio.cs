using System.Text.Json.Serialization;

namespace AudioPilot.Models;

public sealed partial class AudioRoutine
{
    public const int MaxAppAudioRules = 16;

    private bool _appVolumeLowerOnly;
    private decimal? _appVolumePercent;
    private RoutineMuteAction _appMuteAction;
    private List<RoutineAppAudioRule>? _appAudioRules;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AppVolumeLowerOnly
    {
        get => _appVolumeLowerOnly;
        set { if (SetField(ref _appVolumeLowerOnly, value)) OnPropertyChanged(nameof(TargetSummary)); }
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public decimal? AppVolumePercent
    {
        get => _appVolumePercent;
        set
        {
            decimal? normalized = value.HasValue ? VolumePercent.NormalizeLevel(value.Value) : null;
            if (!SetField(ref _appVolumePercent, normalized))
            {
                return;
            }

            NotifyAppAudioTargetChanged();
        }
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public RoutineMuteAction AppMuteAction
    {
        get => _appMuteAction;
        set
        {
            if (!SetField(ref _appMuteAction, value))
            {
                return;
            }

            NotifyAppAudioTargetChanged();
        }
    }

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public List<RoutineAppAudioRule>? AppAudioRules
    {
        get => _appAudioRules;
        set
        {
            List<RoutineAppAudioRule>? normalized = value is { Count: > 0 } ? value : null;
            if (ReferenceEquals(_appAudioRules, normalized))
            {
                return;
            }

            _appAudioRules = normalized;
            OnPropertyChanged();
            NotifyAppAudioTargetChanged();
        }
    }

    [JsonIgnore]
    public bool HasAppVolumeTarget => RouteToApplication && AppVolumePercent.HasValue;

    [JsonIgnore]
    public bool HasAppMuteTarget => RouteToApplication && AppMuteAction != RoutineMuteAction.Unchanged;

    [JsonIgnore]
    public bool HasAppAudioTarget => HasAppVolumeTarget || HasAppMuteTarget;

    [JsonIgnore]
    public bool HasAppAudioRules => _appAudioRules is { Count: > 0 }
        && _appAudioRules.Any(static rule => rule is { HasAction: true, HasValidTarget: true });

    [JsonIgnore]
    public bool HasAnyAppVolumeRule => _appAudioRules is { Count: > 0 }
        && _appAudioRules.Any(static rule => rule is { VolumePercent: not null, HasValidTarget: true });

    [JsonIgnore]
    public bool HasAnyAppMuteRule => _appAudioRules is { Count: > 0 }
        && _appAudioRules.Any(static rule => rule is { MuteAction: not RoutineMuteAction.Unchanged, HasValidTarget: true });

    internal IEnumerable<RoutineAppAudioRule> EnumerateValidAppAudioRules()
    {
        if (_appAudioRules is not { Count: > 0 })
        {
            yield break;
        }

        var seen = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (RoutineAppAudioRule? rule in _appAudioRules.Take(MaxAppAudioRules))
        {
            if (rule == null || !rule.HasAction || !rule.HasValidTarget || !rule.ValidTransition || !rule.ValidRoutes)
            {
                continue;
            }

            if (seen.Add(rule.NormalizedTargetKey))
            {
                yield return rule;
            }
        }
    }

    private void NotifyAppAudioTargetChanged()
    {
        OnPropertyChanged(nameof(HasAppVolumeTarget));
        OnPropertyChanged(nameof(HasAppMuteTarget));
        OnPropertyChanged(nameof(HasAppAudioTarget));
        OnPropertyChanged(nameof(HasAppAudioRules));
        OnPropertyChanged(nameof(HasAnyAppVolumeRule));
        OnPropertyChanged(nameof(HasAnyAppMuteRule));
        OnPropertyChanged(nameof(HasVolumeTarget));
        OnPropertyChanged(nameof(HasExecutionTarget));
        OnPropertyChanged(nameof(TargetKindBadgeText));
        OnPropertyChanged(nameof(TargetSummary));
        OnTriggerSummariesChanged();
    }
}
