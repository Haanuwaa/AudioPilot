using System.Globalization;
using System.Text.Json.Serialization;
using AudioPilot.Localization;
using AudioPilot.Services.Browser;
using AudioPilot.Services.Routines;

namespace AudioPilot.Models;

[JsonConverter(typeof(JsonStringEnumConverter<DeviceChangeScope>))]
public enum DeviceChangeScope { Any, Output, Input }

/// <summary>Filters a hardware notification by changes in the active endpoint inventory.</summary>
public sealed record RoutineDeviceChange([property: JsonRequired] DeviceChangeScope Scope,
    [property: JsonRequired] DeviceAvailabilityTransition Transition)
{
    internal bool IsValid => Enum.IsDefined(Scope) && Transition is DeviceAvailabilityTransition.Connected
        or DeviceAvailabilityTransition.Disconnected or DeviceAvailabilityTransition.Both;
    internal bool IsUnfiltered => Scope == DeviceChangeScope.Any && Transition == DeviceAvailabilityTransition.Both;
    internal bool Includes(bool playback) => Scope == DeviceChangeScope.Any ||
        Scope == (playback ? DeviceChangeScope.Output : DeviceChangeScope.Input);

    internal bool Matches(bool playback, DeviceAvailabilityTransition transition) =>
        Includes(playback) && (Transition == DeviceAvailabilityTransition.Both || Transition == transition);

    internal string FormatSummary(LocalizationService text) =>
        $"{text["Enum_DeviceChangeScope_" + Scope]} · {text["Enum_DeviceAvailabilityTransition_" + Transition]}";
}

[JsonConverter(typeof(JsonStringEnumConverter<ObsActivity>))]
public enum ObsActivity { Streaming, Recording, Either }

/// <summary>One automatic trigger, independent of the routine's actions and manual shortcuts.</summary>
public sealed record RoutineTrigger
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public RoutineTriggerKind Kind { get; init; } = RoutineTriggerKind.Application;
    public RoutineDeviceReference? Device { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RoutineDeviceChange? DeviceChange { get; init; }
    public DeviceAvailabilityTransition DeviceTransition { get; init; }
    internal static IReadOnlyList<int> ReleaseDelayChoices { get; } = [0, 1, 2, 5, 10];
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public int ReleaseDelaySeconds { get; init; }
    internal static bool IsValidReleaseDelay(int seconds, RoutineTriggerKind kind, ApplicationTriggerMode mode, bool customDetection) =>
        seconds == 0 || ReleaseDelayChoices.Contains(seconds) && SupportsReleaseDelay(kind, mode, customDetection);

    internal static bool SupportsReleaseDelay(RoutineTriggerKind kind, ApplicationTriggerMode mode, bool customDetection) =>
        kind == RoutineTriggerKind.DeviceActivity ||
            kind == RoutineTriggerKind.Application && mode is ApplicationTriggerMode.PlaybackActive or ApplicationTriggerMode.CaptureActive && !customDetection;

    private string WithDelay(LocalizationService localization, string summary) =>
        ReleaseDelaySeconds == 0 ? summary : localization.FormatKey("Routine_StreamDelaySummary", summary, ReleaseDelaySeconds);
    public string AppPath { get; init; } = string.Empty;
    public ApplicationTriggerMode ApplicationMode { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Website { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public PlaybackSignalSettings? PlaybackSignal { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SpeechSettings? Speech { get; init; }
    public string TitlePattern { get; init; } = string.Empty;
    public ApplicationTriggerTitleMatchMode TitleMatchMode { get; init; } = ApplicationTriggerTitleMatchMode.Contains;
    public TimeOnly Time { get; init; } = new(12, 0);
    public HashSet<DayOfWeek> Days { get; init; } = [];
    public string TimeZoneId { get; init; } = TimeZoneInfo.Local.Id;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public TimeOnly? EndTime { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RoutineDeviceActivity? Activity { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public RoutinePowerSource PowerSource { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonConverter(typeof(OptionalChoiceJsonConverter<ObsActivity>))]
    public ObsActivity? Obs { get; init; }

    internal static bool IsValidObsOption(RoutineTriggerKind kind, ObsActivity? activity) =>
        kind == RoutineTriggerKind.ObsStudio ? activity.HasValue && Enum.IsDefined(activity.Value) : activity == null;

    internal static bool ConflictsWithObsRequirement(ObsActivity? activity, ObsRequirement requirement) =>
        activity != null && (requirement == ObsRequirement.Idle
            || activity == ObsActivity.Streaming && requirement == ObsRequirement.NotStreaming
            || activity == ObsActivity.Recording && requirement == ObsRequirement.NotRecording);

    [JsonIgnore]
    internal RoutineTimeWindow? ScheduleWindow => Kind == RoutineTriggerKind.Scheduled && EndTime is { } end
        ? new() { Start = Time, End = end, Days = Days == null ? [] : [.. Days], TimeZoneId = TimeZoneId }
        : null;

    public bool NotifyBeforeRun { get; init; }
    public string NetworkName { get; init; } = string.Empty;
    public NetworkTriggerDirection NetworkDirection { get; init; }

    [JsonIgnore]
    public bool IsStateful => IsStatefulMode(Kind, ApplicationMode, EndTime);

    internal static bool IsStatefulMode(RoutineTriggerKind kind, ApplicationTriggerMode mode, TimeOnly? endTime = null) =>
        kind is RoutineTriggerKind.SteamBigPicture or RoutineTriggerKind.DeviceActivity or RoutineTriggerKind.ObsStudio ||
        kind == RoutineTriggerKind.Scheduled && endTime.HasValue ||
        kind == RoutineTriggerKind.Application && mode != ApplicationTriggerMode.AppExit;

    [JsonIgnore]
    public string Summary => FormatSummary(LocalizationService.English);

    [JsonIgnore]
    public Func<LocalizationService, string> SummaryPresentation => FormatSummary;

    internal string FormatSummary(LocalizationService localization)
    {
        if (Kind == RoutineTriggerKind.Hotkey) return localization["Routine_ManualOnly"];
        if (Kind == RoutineTriggerKind.Application && Speech?.Source == SpeechSource.Microphone) return localization[Speech.LabelKey];
        if (Kind == RoutineTriggerKind.Application && ApplicationMode == ApplicationTriggerMode.WebsiteActive)
            return FormatWebsiteSummary(localization);
        if (Kind == RoutineTriggerKind.Application && string.IsNullOrWhiteSpace(AppPath)) return localization["Routine_PickApp"];
        return FormatAutomaticSummary(localization, includeScheduleDetails: true) ?? localization["Routine_RunManually"];
    }

    internal string FormatApplicationSummary(LocalizationService localization, string displayName, string? titlePattern)
    {
        string mode = ApplicationMode switch
        {
            ApplicationTriggerMode.AppLaunch => localization["Routine_Launch"],
            ApplicationTriggerMode.ProcessFocus => localization["Routine_Focus"],
            ApplicationTriggerMode.AppExit => localization["Routine_Exit"],
            ApplicationTriggerMode.PlaybackActive => localization[Speech?.LabelKey ?? "Routine_PlaybackActive"],
            ApplicationTriggerMode.CaptureActive => localization["Routine_CaptureActive"],
            _ => string.Empty,
        };
        if (PlaybackSignal is { } signal) mode += $" {signal.LevelSummary}";
        if (Speech != null) return $"{mode} · {displayName}";
        string application = WithDelay(localization, localization.FormatKey("Routine_AppTrigger", mode, displayName));
        if (ApplicationMode != ApplicationTriggerMode.ProcessFocus || string.IsNullOrWhiteSpace(titlePattern)) return application;
        return application + " | " + FormatTitle(localization, TitleMatchMode, titlePattern);
    }

    internal static string FormatTitle(LocalizationService localization, ApplicationTriggerTitleMatchMode mode, string titlePattern)
    {
        string match = mode switch
        {
            ApplicationTriggerTitleMatchMode.Exact => localization["Routine_Exact"],
            ApplicationTriggerTitleMatchMode.Contains => localization["Routine_Contains"],
            ApplicationTriggerTitleMatchMode.Wildcard => localization["Routine_Wildcard"],
            ApplicationTriggerTitleMatchMode.Regex => localization["Routine_Regex"],
            _ => string.Empty,
        };
        return localization.FormatKey("Routine_Title", match, titlePattern);
    }

    private string FormatWebsiteSummary(LocalizationService localization) =>
        $"{localization["Routine_WebsiteActive"]} · {Website}";

    internal string? FormatAutomaticSummary(LocalizationService localization, bool includeScheduleDetails)
    {
        switch (Kind)
        {
            case RoutineTriggerKind.Application when ApplicationMode == ApplicationTriggerMode.WebsiteActive:
                return FormatWebsiteSummary(localization);
            case RoutineTriggerKind.Application when Speech?.Source == SpeechSource.Microphone:
                return localization[Speech.LabelKey];
            case RoutineTriggerKind.Application when !string.IsNullOrWhiteSpace(AppPath):
                return FormatApplicationSummary(localization, RoutineTriggerPathHelper.GetTriggerDisplayName(AppPath, localization), TitlePattern);
            case RoutineTriggerKind.AudioPilotStartup:
                return localization["Routine_AudioPilotStartup"];
            case RoutineTriggerKind.SteamBigPicture:
                return "Steam Big Picture";
            case RoutineTriggerKind.DeviceChange:
                return DeviceChange?.FormatSummary(localization) ?? localization["Routine_AnyDeviceChange"];
            case RoutineTriggerKind.SessionUnlock:
                return localization["Routine_WindowsUnlock"];
            case RoutineTriggerKind.SessionLock:
                return localization["Routine_WindowsLock"];
            case RoutineTriggerKind.SystemResume:
                return localization["Routine_SystemResume"];
            case RoutineTriggerKind.ObsStudio:
                return $"{localization["Obs_Studio"]} · {(Obs.HasValue ? localization.FormatValue(Obs.Value) : localization["Routine_NotSelected"])}";
            case RoutineTriggerKind.PowerSource:
                return localization[PowerSource switch
                {
                    RoutinePowerSource.PluggedIn => "Routine_WhenPluggedIn",
                    RoutinePowerSource.Battery => "Routine_WhenOnBattery",
                    _ => "RoutineChoice_PowerChanged",
                }];
            case RoutineTriggerKind.DeviceActivity:
                return WithDelay(localization, localization.FormatKey("Routine_WhileInUse", Activity?.FormatSummary(localization) ?? localization["Routine_NotSelected"]));
            case RoutineTriggerKind.DeviceAvailability:
                string device = Device?.FormatDisplayName(localization) ?? localization["Routine_NotSelected"];
                return $"{device} · {localization["Enum_DeviceAvailabilityTransition_" + DeviceTransition]}";
            case RoutineTriggerKind.Scheduled:
                if (ScheduleWindow is { } window)
                    return window.FormatSummary(localization, includeScheduleDetails) + (includeScheduleDetails && NotifyBeforeRun ? localization["Routine_Reminder"] : string.Empty);
                string days = Days is { Count: > 0 }
                    ? " " + string.Join(", ", Days.OrderBy(static day => (int)day).Select(day => localization.FormatValue(day)))
                    : string.Empty;
                string schedule = localization.FormatKey("Routine_ScheduledAt", localization.FormatScheduleTime(Time), days);
                return includeScheduleDetails ? schedule + $" [{TimeZoneId}]" + (NotifyBeforeRun ? localization["Routine_Reminder"] : string.Empty) : schedule;
            case RoutineTriggerKind.Network when NetworkDirection == NetworkTriggerDirection.Disconnect || !string.IsNullOrWhiteSpace(NetworkName):
                if (string.IsNullOrWhiteSpace(NetworkName)) return localization["Routine_NetworkAllNetworksDisconnected"];
                string direction = NetworkDirection switch
                {
                    NetworkTriggerDirection.Connect => localization["Routine_Connect"],
                    NetworkTriggerDirection.Disconnect => localization["Routine_Disconnect"],
                    NetworkTriggerDirection.Both => localization["Routine_ConnectDisconnect"],
                    _ => string.Empty,
                };
                return localization.FormatKey("Routine_NetworkTrigger", direction, NetworkName);
            default:
                return null;
        }
    }

    public RoutineTrigger Copy() => this with { Days = Days == null ? [] : [.. Days] };

    internal RoutineTrigger Normalize() => this with
    {
        DeviceChange = Kind == RoutineTriggerKind.DeviceChange && DeviceChange is { IsUnfiltered: true } ? null : DeviceChange,
        Activity = Kind == RoutineTriggerKind.DeviceActivity ? Activity : null,
        PowerSource = Kind == RoutineTriggerKind.PowerSource ? PowerSource : RoutinePowerSource.Any,
        EndTime = Kind == RoutineTriggerKind.Scheduled ? EndTime : null,
        Device = Kind == RoutineTriggerKind.DeviceAvailability ? Device : null,
        AppPath = Kind == RoutineTriggerKind.Application ? RoutineTriggerPathHelper.NormalizeTriggerTarget(AppPath) : string.Empty,
        Website = Kind == RoutineTriggerKind.Application && ApplicationMode == ApplicationTriggerMode.WebsiteActive
            ? Website?.Trim().ToLowerInvariant() : null,
        ApplicationMode = Kind == RoutineTriggerKind.Application ? ApplicationMode : ApplicationTriggerMode.AppLaunch,
        TitlePattern = Kind == RoutineTriggerKind.Application && ApplicationMode == ApplicationTriggerMode.ProcessFocus ? TitlePattern?.Trim() ?? string.Empty : string.Empty,
        TitleMatchMode = Kind == RoutineTriggerKind.Application && ApplicationMode == ApplicationTriggerMode.ProcessFocus ? TitleMatchMode : ApplicationTriggerTitleMatchMode.Contains,
        Days = Kind == RoutineTriggerKind.Scheduled && Days != null ? [.. Days] : [],
        NotifyBeforeRun = Kind == RoutineTriggerKind.Scheduled && NotifyBeforeRun,
        Time = Kind == RoutineTriggerKind.Scheduled ? Time : new(12, 0),
        TimeZoneId = Kind == RoutineTriggerKind.Scheduled ? NormalizeTimeZoneId(TimeZoneId) : string.Empty,
        NetworkName = Kind == RoutineTriggerKind.Network ? NetworkName ?? string.Empty : string.Empty,
        NetworkDirection = Kind == RoutineTriggerKind.Network ? NetworkDirection : NetworkTriggerDirection.Connect,
    };

    private static string NormalizeTimeZoneId(string? value)
    {
        string id = value?.Trim() ?? string.Empty;
        if (id.Length == 0) return TimeZoneInfo.Local.Id;
        try { return TimeZoneInfo.FindSystemTimeZoneById(id).Id; }
        catch (Exception ex) when (ex is ArgumentException or TimeZoneNotFoundException or InvalidTimeZoneException) { return id; }
    }

    internal static RoutineTrigger Capture(AudioRoutine routine, string? id = null) => new()
    {
        Id = id ?? routine.Triggers.FirstOrDefault()?.Id ?? Guid.NewGuid().ToString("N"),
        Kind = routine.TriggerKind,
        DeviceChange = routine.RuntimeTrigger.DeviceChange,
        Activity = routine.RuntimeTrigger.Activity,
        ReleaseDelaySeconds = routine.RuntimeTrigger.ReleaseDelaySeconds,
        PowerSource = routine.RuntimeTrigger.PowerSource,
        Obs = routine.RuntimeTrigger.Obs,
        EndTime = routine.RuntimeTrigger.EndTime,
        Device = routine.TriggerDevice,
        DeviceTransition = routine.DeviceTransition,
        AppPath = routine.TriggerAppPath,
        Website = routine.TriggerWebsite,
        ApplicationMode = routine.ApplicationTriggerMode,
        PlaybackSignal = routine.PlaybackSignal,
        Speech = routine.Speech,
        TitlePattern = routine.ApplicationTriggerTitlePattern,
        TitleMatchMode = routine.ApplicationTriggerTitleMatchMode,
        Time = routine.ScheduleTime,
        Days = [.. routine.ScheduleDays],
        TimeZoneId = routine.ScheduleTimeZoneId,
        NotifyBeforeRun = routine.NotifyBeforeScheduledRun,
        NetworkName = routine.TriggerNetworkName,
        NetworkDirection = routine.NetworkTriggerDirection,
    };

    internal string ConfigurationKey => Kind switch
    {
        RoutineTriggerKind.Application => BuildApplicationConfigurationKey(),
        RoutineTriggerKind.Scheduled => string.Join('\u001f', Kind, Time.ToString("O", CultureInfo.InvariantCulture),
            Days is null || Days.Count is 0 or 7 ? string.Empty : string.Join(',', Days.Order()),
            NormalizeTimeZoneId(TimeZoneId).ToUpperInvariant(), EndTime?.ToString("O", CultureInfo.InvariantCulture)),
        RoutineTriggerKind.ObsStudio => $"{Kind}\u001f{Obs}",
        RoutineTriggerKind.PowerSource => $"{Kind}\u001f{PowerSource}",
        RoutineTriggerKind.DeviceActivity => $"{Kind}\u001f{Activity?.IdentityKey}",
        RoutineTriggerKind.DeviceChange when DeviceChange is { IsUnfiltered: false } => $"{Kind}\u001f{DeviceChange.Scope}\u001f{DeviceChange.Transition}",
        RoutineTriggerKind.Network => string.Join('\u001f', Kind, NetworkName, NetworkDirection),
        RoutineTriggerKind.DeviceAvailability => $"{Kind}\u001f{Device?.IdentityKey}\u001f{DeviceTransition}",
        _ => Kind.ToString(),
    };

    private string BuildApplicationConfigurationKey()
    {
        if (ApplicationMode == ApplicationTriggerMode.WebsiteActive)
            return string.Join('\u001f', Kind, ApplicationMode, Website?.Trim().ToLowerInvariant());
        if (ApplicationMode == ApplicationTriggerMode.PlaybackActive && Speech is { } speech)
            return string.Join('\u001f', Kind, RoutineTriggerPathHelper.NormalizeTriggerTarget(AppPath).ToUpperInvariant(),
                ApplicationMode, FormattableString.Invariant($"speech|{speech.Source}|{speech.Sensitivity}|{speech.QuietMilliseconds}|{speech.MinimumActiveMilliseconds}|{speech.CooldownMilliseconds}|{speech.RequireAppCapture}|{speech.MicrophoneSensitivity}|{speech.MicrophoneMinimumActiveMilliseconds}|{speech.MicrophoneId}"));
        if (ApplicationMode == ApplicationTriggerMode.PlaybackActive && PlaybackSignal is { } signal)
            return string.Join('\u001f', Kind, RoutineTriggerPathHelper.NormalizeTriggerTarget(AppPath).ToUpperInvariant(),
                ApplicationMode, FormattableString.Invariant($"{signal.ThresholdDb}|{signal.EffectiveReleaseThresholdDb}|{signal.QuietMilliseconds}|{signal.MinimumActiveMilliseconds}|{signal.CooldownMilliseconds}"));
        string normalizedPattern = ApplicationMode == ApplicationTriggerMode.ProcessFocus
            ? TitlePattern?.Trim() ?? string.Empty : string.Empty;
        // Regex escapes such as \d and \D differ even under IgnoreCase.
        if (TitleMatchMode != ApplicationTriggerTitleMatchMode.Regex)
            normalizedPattern = normalizedPattern.ToUpperInvariant();
        ApplicationTriggerTitleMatchMode normalizedMode = normalizedPattern.Length > 0
            ? TitleMatchMode
            : ApplicationTriggerTitleMatchMode.Contains;
        return string.Join('\u001f', Kind, RoutineTriggerPathHelper.NormalizeTriggerTarget(AppPath).ToUpperInvariant(),
            ApplicationMode, normalizedPattern, normalizedMode);
    }

    internal string? Validate(bool validatePattern = true) => ValidateMessage(validatePattern) is { } message ? LocalizationService.English.Format(message) : null;

    internal LocalizedText? ValidateMessage(bool validatePattern = true)
    {
        if (!Enum.IsDefined(Kind) || Kind == RoutineTriggerKind.Hotkey) return new("Message_ChooseAnAutomaticTriggerType");
        if (!IsValidReleaseDelay(ReleaseDelaySeconds, Kind, ApplicationMode, Speech != null || PlaybackSignal != null))
            return new("Message_TriggerContainsAnInvalidOption");
        if (Speech != null && (Kind != RoutineTriggerKind.Application || ApplicationMode != ApplicationTriggerMode.PlaybackActive ||
            PlaybackSignal != null || !Speech.IsValid || Speech.Source == SpeechSource.Microphone && !string.IsNullOrEmpty(AppPath)))
            return new("Message_TriggerContainsAnInvalidOption");
        if (PlaybackSignal != null)
        {
            if (Kind != RoutineTriggerKind.Application || ApplicationMode != ApplicationTriggerMode.PlaybackActive)
                return new("Message_TriggerContainsAnInvalidOption");
            if (!PlaybackSignal.HasValidThresholds) return new("Routine_LevelThresholdInvalid");
            if (!PlaybackSignal.IsValid) return new("Routine_SignalInvalid");
        }
        if (!Enum.IsDefined(ApplicationMode) || !Enum.IsDefined(TitleMatchMode) || !Enum.IsDefined(NetworkDirection) ||
            (Days != null && Days.Any(static day => !Enum.IsDefined(day)))) return new("Message_TriggerContainsAnInvalidOption");
        if (!IsValidObsOption(Kind, Obs) || !Enum.IsDefined(PowerSource) || Kind != RoutineTriggerKind.PowerSource && PowerSource != RoutinePowerSource.Any
            || Kind != RoutineTriggerKind.Scheduled && EndTime.HasValue || Kind != RoutineTriggerKind.DeviceActivity && Activity != null)
            return new("Message_TriggerContainsAnInvalidOption");
        if (DeviceChange != null && (Kind != RoutineTriggerKind.DeviceChange || !DeviceChange.IsValid))
            return new("Message_TriggerContainsAnInvalidOption");
        if (Kind == RoutineTriggerKind.DeviceActivity && Activity is not { IsValid: true })
            return new("Message_ChooseAnAudioDeviceAndAValid");
        if (Kind == RoutineTriggerKind.DeviceAvailability && (Device is not { IsValid: true } || !Enum.IsDefined(DeviceTransition)))
            return new("Message_ChooseAnAudioDeviceAndAValid");
        if (Kind == RoutineTriggerKind.Application)
        {
            if (ApplicationMode == ApplicationTriggerMode.WebsiteActive)
            {
                if (!string.IsNullOrEmpty(AppPath) || Website == null || !BrowserHub.IsValidSite(Website))
                    return new("Routine_WebsiteInvalid");
            }
            else if (Speech?.Source != SpeechSource.Microphone && !RoutineTriggerPathHelper.LooksLikeSupportedStartupTarget(AppPath))
                return new("Message_ApplicationTriggerRequiresAFullExePath");
            if (validatePattern && ApplicationMode == ApplicationTriggerMode.ProcessFocus &&
                !RoutineTitleMatcher.TryPrepare(TitlePattern, TitleMatchMode, out _))
                return new("Message_ApplicationTitlePatternIsNotAValid");
        }
        if (Kind == RoutineTriggerKind.Network && NetworkDirection != NetworkTriggerDirection.Disconnect && string.IsNullOrWhiteSpace(NetworkName))
            return new("Message_NetworkTriggerRequiresANetworkName");
        if (Kind == RoutineTriggerKind.Scheduled)
        {
            if (ScheduleWindow?.ValidateMessage() is { } error) return error;
            if (Time.Ticks % TimeSpan.TicksPerMinute != 0) return new("Message_ScheduledTimeMustUseWholeMinutes");
            try { _ = TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId); }
            catch (Exception ex) when (ex is ArgumentException or TimeZoneNotFoundException or InvalidTimeZoneException) { return new("Message_ScheduledTriggerRequiresAValidTimeZone"); }
        }
        return null;
    }
}
