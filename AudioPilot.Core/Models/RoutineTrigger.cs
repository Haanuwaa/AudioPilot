using System.Globalization;
using System.Text.Json.Serialization;
using AudioPilot.Localization;
using AudioPilot.Services.Browser;

namespace AudioPilot.Models;

/// <summary>One automatic trigger, independent of the routine's actions and manual shortcuts.</summary>
public sealed record RoutineTrigger
{
    public string Id { get; init; } = Guid.NewGuid().ToString("N");
    public RoutineTriggerKind Kind { get; init; } = RoutineTriggerKind.Application;
    public RoutineDeviceReference? Device { get; init; }
    public DeviceAvailabilityTransition DeviceTransition { get; init; }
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
    public bool NotifyBeforeRun { get; init; }
    public string NetworkName { get; init; } = string.Empty;
    public NetworkTriggerDirection NetworkDirection { get; init; }

    [JsonIgnore]
    public bool IsStateful => IsStatefulMode(Kind, ApplicationMode);

    internal static bool IsStatefulMode(RoutineTriggerKind kind, ApplicationTriggerMode mode) =>
        kind == RoutineTriggerKind.SteamBigPicture || kind == RoutineTriggerKind.Application && mode != ApplicationTriggerMode.AppExit;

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
        string application = localization.FormatKey("Routine_AppTrigger", mode, displayName);
        if (ApplicationMode != ApplicationTriggerMode.ProcessFocus || string.IsNullOrWhiteSpace(titlePattern)) return application;
        string match = TitleMatchMode switch
        {
            ApplicationTriggerTitleMatchMode.Exact => localization["Routine_Exact"],
            ApplicationTriggerTitleMatchMode.Contains => localization["Routine_Contains"],
            ApplicationTriggerTitleMatchMode.Wildcard => localization["Routine_Wildcard"],
            ApplicationTriggerTitleMatchMode.Regex => localization["Routine_Regex"],
            _ => string.Empty,
        };
        return application + " | " + localization.FormatKey("Routine_Title", match, titlePattern);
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
                return localization["Routine_DeviceChange"];
            case RoutineTriggerKind.SessionUnlock:
                return localization["Routine_WindowsUnlock"];
            case RoutineTriggerKind.SessionLock:
                return localization["Routine_WindowsLock"];
            case RoutineTriggerKind.SystemResume:
                return localization["Routine_SystemResume"];
            case RoutineTriggerKind.DeviceAvailability:
                string transition = DeviceTransition switch
                {
                    DeviceAvailabilityTransition.Connected => localization["Diag_EndpointAvailable"],
                    DeviceAvailabilityTransition.Disconnected => localization["Routine_Unavailable"],
                    _ => localization["Routine_AvailabilityChanges"],
                };
                return localization.FormatKey("Routine_DeviceTrigger", transition, Device?.FormatDisplayName(localization) ?? localization["Routine_NotSelected"]);
            case RoutineTriggerKind.Scheduled:
                string days = Days is { Count: > 0 }
                    ? " " + string.Join(", ", Days.OrderBy(static day => (int)day).Select(day => localization.FormatValue(day)))
                    : string.Empty;
                string schedule = localization.FormatKey("Routine_ScheduledAt", Time.ToString(CultureInfo.CurrentCulture.DateTimeFormat.ShortTimePattern, CultureInfo.CurrentCulture), days);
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
            NormalizeTimeZoneId(TimeZoneId).ToUpperInvariant()),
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
            if (validatePattern && ApplicationMode == ApplicationTriggerMode.ProcessFocus && TitleMatchMode == ApplicationTriggerTitleMatchMode.Regex)
            {
                try { _ = new System.Text.RegularExpressions.Regex(TitlePattern ?? string.Empty, System.Text.RegularExpressions.RegexOptions.None, TimeSpan.FromMilliseconds(100)); }
                catch (ArgumentException) { return new("Message_ApplicationTitlePatternIsNotAValid"); }
            }
        }
        if (Kind == RoutineTriggerKind.Network && NetworkDirection != NetworkTriggerDirection.Disconnect && string.IsNullOrWhiteSpace(NetworkName))
            return new("Message_NetworkTriggerRequiresANetworkName");
        if (Kind == RoutineTriggerKind.Scheduled)
        {
            if (Time.Ticks % TimeSpan.TicksPerMinute != 0) return new("Message_ScheduledTimeMustUseWholeMinutes");
            try { _ = TimeZoneInfo.FindSystemTimeZoneById(TimeZoneId); }
            catch (Exception ex) when (ex is ArgumentException or TimeZoneNotFoundException or InvalidTimeZoneException) { return new("Message_ScheduledTriggerRequiresAValidTimeZone"); }
        }
        return null;
    }
}
