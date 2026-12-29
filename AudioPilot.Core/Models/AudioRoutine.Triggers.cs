using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using AudioPilot.Localization;

namespace AudioPilot.Models;

public sealed partial class AudioRoutine
{
    public const int MaxAutomaticTriggers = 16;
    private List<RoutineTrigger> _triggers = [];
    private RoutineTrigger? _manualTrigger;

    public List<RoutineTrigger> Triggers
    {
        get => _triggers;
        set
        {
            _triggers = value ?? [];
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasStatefulTriggers));
            OnTriggerSummariesChanged();
        }
    }

    private RoutineTrigger CurrentTrigger
    {
        get => _triggers.FirstOrDefault() ?? (_manualTrigger ??= new RoutineTrigger { Id = string.Empty, Kind = RoutineTriggerKind.Hotkey });
        set
        {
            if (value.Kind == RoutineTriggerKind.Hotkey)
            {
                if (_triggers.Count != 0) _triggers.RemoveAt(0);
                return;
            }
            if (string.IsNullOrEmpty(value.Id)) value = value with { Id = Guid.NewGuid().ToString("N") };
            if (_triggers.Count == 0) _triggers.Add(value);
            else _triggers[0] = value;
        }
    }

    private bool SetTriggerField<T>(T current, Action<T> assign, T value, [CallerMemberName] string? propertyName = null)
    {
        if (EqualityComparer<T>.Default.Equals(current, value)) return false;
        assign(value);
        OnPropertyChanged(propertyName);
        return true;
    }

    [JsonIgnore]
    internal string TriggerIdentity { get; set; } = string.Empty;
    [JsonIgnore]
    internal string RuntimeTriggerKey => string.IsNullOrEmpty(TriggerIdentity)
        ? KeyPart(Id) : $"{KeyPart(Id)}/{KeyPart(TriggerIdentity)}";

    // Imported IDs can contain the separator or a literal escape. Keep the
    // common GUID path allocation-free and leave persisted identities alone.
    private static string KeyPart(string id) => id.AsSpan().IndexOfAny('/', '%') < 0
        ? id : id.Replace("%", "%25", StringComparison.Ordinal).Replace("/", "%2F", StringComparison.Ordinal);

    [JsonIgnore]
    public bool HasStatefulTriggers => Triggers.Any(static trigger => trigger?.IsStateful == true);
    // Duplicate detection uses the effective thresholds. Editing and saving must also
    // distinguish a fixed release level from one that follows the activation slider.
    [JsonIgnore]
    internal string TriggerFingerprint => string.Join('\u001e', Triggers.Select(static trigger => trigger == null ? "null"
        : trigger.Id + "=" + trigger.ConfigurationKey + ":" + trigger.NotifyBeforeRun + ":" + trigger.ReleaseDelaySeconds
            + (trigger.PlaybackSignal?.ReleaseThresholdDb != null ? ":fixed" : string.Empty)));

    internal IEnumerable<AudioRoutine> ExpandAutomaticTriggers(Func<RoutineTrigger, bool>? include = null)
    {
        foreach (RoutineTrigger trigger in EnumerateValidAutomaticTriggers(include))
        {
            var projection = Clone(includeTriggers: false);
            projection.Triggers = [trigger.Copy()];
            projection.TriggerIdentity = trigger.Id;
            projection.RestorePreviousAudioOnDeactivate = RestorePreviousAudioOnDeactivate;
            yield return projection;
        }
    }

    internal IEnumerable<RoutineTrigger> EnumerateValidAutomaticTriggers(Func<RoutineTrigger, bool>? include = null)
    {
        // Reject these before registering monitors, especially speech capture.
        if (Conditions.RequiresRepair) yield break;
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        foreach (RoutineTrigger? configured in Triggers.Take(MaxAutomaticTriggers))
        {
            string id = configured?.Id?.Trim() ?? string.Empty;
            if (configured == null || id.Length == 0 || !ids.Add(id) || (include != null && !include(configured))) continue;
            RoutineTrigger trigger = configured.Normalize();
            if (trigger.ValidateMessage(validatePattern: false) != null || ValidatePlaybackActions(trigger) != null) continue;
            // Do not listen for a manually edited profile with invalid or ambiguous reductions.
            if (trigger.Speech != null && !Services.Routines.RoutineValidator.ValidateAppAudioRules(AppAudioRules, null).IsValid) continue;
            yield return trigger;
        }
    }

    internal string? ValidateTriggers() => ValidateTriggersMessage() is { } message ? LocalizationService.English.Format(message) : null;

    internal LocalizedText? ValidateTriggersMessage()
    {
        if (Triggers.Count > MaxAutomaticTriggers)
            return new("Validation_RoutineTriggerLimit", MaxAutomaticTriggers);
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        var configurations = new HashSet<string>(StringComparer.Ordinal);
        foreach (RoutineTrigger trigger in Triggers)
        {
            if (trigger == null) return new("Message_AutomaticTriggersCannotContainNullEntries");
            string id = trigger.Id?.Trim() ?? string.Empty;
            if (id.Length == 0 || !ids.Add(id)) return new("Validation_TriggerIdentity");
            LocalizedText? error = trigger.ValidateMessage() ?? ValidatePlaybackActions(trigger);
            if (error != null) return error;
            if (!configurations.Add(trigger.ConfigurationKey)) return new("Validation_DuplicateTriggers");
        }
        if (Conditions.Obs is { } requirement && Triggers.Count != 0 &&
            Triggers.TrueForAll(t => RoutineTrigger.ConflictsWithObsRequirement(t.Obs, requirement)))
            return new("Routine_ObsConflict");
        return null;
    }

    internal bool IsTemporaryDuckOnly => RestorePreviousAudioOnDeactivate && !PlaySoundAfterApplying &&
        !HasOutputTarget && !HasInputTarget && !HasCommunicationsTarget && !HasOutputVolumeTarget && !HasInputVolumeTarget &&
        !HasMuteTarget && !HasInputMonitoringTarget && !RouteToApplication && !AppVolumePercent.HasValue &&
        AppMuteAction == RoutineMuteAction.Unchanged && AppAudioRules is { Count: > 0 } &&
        AppAudioRules.TrueForAll(static rule => rule is { HasRoute: false, Duck: true, VolumePercent: > 0, MuteAction: RoutineMuteAction.Unchanged });

    private LocalizedText? ValidatePlaybackActions(RoutineTrigger trigger)
    {
        if (trigger.Kind == RoutineTriggerKind.DeviceAvailability && trigger.Device is { } device &&
            trigger.DeviceTransition switch
            {
                DeviceAvailabilityTransition.BecomesDefault or DeviceAvailabilityTransition.StopsBeingDefault =>
                    !RouteToApplication && (device.Playback ? HasOutputTarget : HasInputTarget),
                DeviceAvailabilityTransition.BecomesCommunicationsDefault or DeviceAvailabilityTransition.StopsBeingCommunicationsDefault =>
                    device.Playback ? CommunicationsOutput != null : CommunicationsInput != null,
                _ => false,
            })
            return new("Routine_DefaultTransitionFeedback");
        // A restored route can move the very stream that holds this activation,
        // then move it back on release and repeatedly retrigger the routine.
        if (trigger.Activity is { } sourceActivity)
        {
            bool playback = sourceActivity.Playback;
            if (playback && PlaySoundAfterApplying || RestorePreviousAudioOnDeactivate &&
                (HasInputMonitoringTarget || (playback ? HasOutputTarget || CommunicationsOutput != null : HasInputTarget || CommunicationsInput != null)
                || AppAudioRules?.Exists(rule => (playback ? rule?.Output : rule?.Input) != null) == true))
                return new("Routine_ActivityFeedback");
            if (!RestorePreviousAudioOnDeactivate && AppAudioRules?.Exists(static rule => rule?.Duck == true) == true)
                return new("Routine_ActivityNeedsRestore");
        }
        if (trigger.Kind == RoutineTriggerKind.ObsStudio && !RestorePreviousAudioOnDeactivate &&
            AppAudioRules?.Exists(static rule => rule?.Duck == true) == true)
            return new("Routine_ObsNeedsRestore");
        if (trigger.ApplicationMode == ApplicationTriggerMode.WebsiteActive && !RestorePreviousAudioOnDeactivate &&
            AppAudioRules?.Exists(static rule => rule?.Duck == true) == true)
            return new("Routine_WebsiteNeedsRestore");
        if (trigger.Speech != null && !IsTemporaryDuckOnly)
            return new("Routine_SpeechDuckingOnly");
        if ((trigger.PlaybackSignal == null && trigger.Speech == null) ||
            !RoutineTriggerPathHelper.TryClassifyTriggerTarget(trigger.AppPath, out var source, out bool sourceExe)) return null;
        bool TargetsSource(string? target)
        {
            if (!RoutineTriggerPathHelper.TryClassifyTriggerTarget(target, out var action, out bool actionExe)) return false;
            // The launcher and the child actually playing audio can be separate choices.
            if (sourceExe && actionExe)
                return RoutineTriggerPathHelper.IsNormalizedExecutableProcessMatch(source, action)
                    || RoutineTriggerPathHelper.IsNormalizedExecutableProcessMatch(action, source);
            if (sourceExe) return RoutineTriggerPathHelper.IsPackagedAppExecutablePathMatch(action, source);
            if (actionExe) return RoutineTriggerPathHelper.IsPackagedAppExecutablePathMatch(source, action);
            return string.Equals(source, action, StringComparison.OrdinalIgnoreCase);
        }

        if (RouteToApplication && TargetsSource(TargetAppPath))
            return new("Routine_SignalFeedback");
        if (AppAudioRules == null) return null;
        foreach (var rule in AppAudioRules)
        {
            if (rule == null) continue;
            if (TargetsSource(rule.AppPath)) return new("Routine_SignalFeedback");
            if (rule.Duck && !RestorePreviousAudioOnDeactivate) return new("Routine_SignalNeedsRestore");
        }
        return null;
    }
}
