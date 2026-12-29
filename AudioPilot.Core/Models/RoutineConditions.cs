using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using AudioPilot.Localization;
using AudioPilot.Services.Routines;

namespace AudioPilot.Models;

[JsonConverter(typeof(JsonStringEnumConverter<DeviceAvailabilityTransition>))]
public enum DeviceAvailabilityTransition { Connected, Disconnected, Both, BecomesDefault, StopsBeingDefault, BecomesCommunicationsDefault, StopsBeingCommunicationsDefault }

/// <summary>Identifies one audio endpoint by its current or stable identity, with a name for display.</summary>
public sealed record RoutineDeviceReference
{
    public string Id { get; init; } = string.Empty;
    public string Name { get; init; } = string.Empty;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? StableId { get; init; }
    public bool Playback { get; init; } = true;
    [JsonIgnore] public string DisplayName => $"{(Playback ? "Output" : "Input")}: {Name}";
    [JsonIgnore] public Func<LocalizationService, string> DisplayLabel => FormatDisplayName;
    internal string FormatDisplayName(LocalizationService localization) => localization.FormatKey(Playback ? "Routine_Output" : "Routine_Input", Name);
    [JsonIgnore] internal bool IsValid => !string.IsNullOrWhiteSpace(Id) || !string.IsNullOrEmpty(StableId);
    [JsonIgnore] internal string IdentityKey => $"{Playback}\u001f{Id?.Trim().ToUpperInvariant()}\u001f{StableId}";

    internal bool? GetAvailability(IReadOnlyList<CycleDevice> devices)
    {
        var (device, ambiguous) = Resolve(devices);
        return device != null ? true : ambiguous || devices is AudioDeviceInventory { IsComplete: false } ? null : false;
    }

    internal (CycleDevice? Device, bool Ambiguous) Resolve(IReadOnlyList<CycleDevice> devices)
    {
        if (!string.IsNullOrWhiteSpace(Id))
        {
            for (int i = 0; i < devices.Count; i++)
            {
                CycleDevice device = devices[i];
                if (string.Equals(device.Id, Id, StringComparison.OrdinalIgnoreCase))
                {
                    return (device, false);
                }
            }
        }

        if (devices is AudioDeviceInventory { IsComplete: false }) return (null, false);
        if (string.IsNullOrEmpty(StableId)) return (null, false);

        CycleDevice? match = null;
        for (int i = 0; i < devices.Count; i++)
        {
            CycleDevice device = devices[i];
            if (!string.Equals(device.StableId, StableId, StringComparison.Ordinal))
            {
                continue;
            }

            if (match != null)
            {
                return (null, true);
            }

            match = device;
        }

        return (match, false);
    }

}

[JsonConverter(typeof(JsonStringEnumConverter<RoutineApplicationState>))]
public enum RoutineApplicationState { Running, Playback, Recording, Foreground }

[JsonConverter(typeof(JsonStringEnumConverter<RoutinePowerSource>))]
public enum RoutinePowerSource { Any, PluggedIn, Battery }

[JsonConverter(typeof(JsonStringEnumConverter<ObsRequirement>))]
public enum ObsRequirement { Streaming, Recording, Either, Idle, NotStreaming, NotRecording }

/// <summary>With no specific device, observe the selected direction across all endpoints or its current default.</summary>
public sealed record RoutineDeviceActivity
{
    public bool Playback { get; init; }
    public bool DefaultOnly { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RoutineDeviceReference? Device { get; init; }

    [JsonIgnore] internal bool IsValid => Device == null || (!DefaultOnly && Device.IsValid && Device.Playback == Playback);
    [JsonIgnore] internal string IdentityKey => $"{Playback}\u001f{DefaultOnly}\u001f{Device?.IdentityKey}";
    [JsonIgnore] public Func<LocalizationService, string> DisplayLabel => FormatSummary;

    internal string FormatSummary(LocalizationService localization) => Device?.FormatDisplayName(localization)
        ?? localization[Playback ? DefaultOnly ? "Routine_DefaultOutput" : "Routine_AnyOutput"
            : DefaultOnly ? "Routine_DefaultInput" : "Routine_AnyInput"];
}

/// <summary>Optional requirements checked together before executing a routine's actions.</summary>
public sealed record RoutineConditions
{
    [JsonIgnore] internal System.Text.Json.JsonElement? Unreadable { get; init; }
    public RoutineTimeWindow? TimeWindow { get; init; }
    public RoutineDeviceReference? Device { get; init; }
    public bool DeviceAvailable { get; init; } = true;
    public bool DeviceMustBeDefault { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RoutineDeviceReference? SecondDevice { get; init; }
    public bool SecondDeviceAvailable { get; init; } = true;
    public bool SecondDeviceMustBeDefault { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool DeviceMustBeCommunicationsDefault { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SecondDeviceMustBeCommunicationsDefault { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? DeviceMuted { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? SecondDeviceMuted { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? DefaultOutputMuted { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public bool? DefaultInputMuted { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? Website { get; init; }
    public bool WebsiteAudioRequired { get; init; } = true;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public RoutineDeviceActivity? Activity { get; init; }
    public bool ActivityRequired { get; init; } = true;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public RoutinePowerSource PowerSource { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    [JsonConverter(typeof(OptionalChoiceJsonConverter<ObsRequirement>))]
    public ObsRequirement? Obs { get; init; }
    public string ApplicationPath { get; init; } = string.Empty;
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public RoutineApplicationState ApplicationState { get; init; }
    public bool ApplicationStateRequired { get; init; } = true;
    public string ForegroundTitlePattern { get; init => field = value?.Trim() ?? string.Empty; } = string.Empty;
    public ApplicationTriggerTitleMatchMode ForegroundTitleMatchMode { get; init; } = ApplicationTriggerTitleMatchMode.Contains;
    public string ConnectedNetwork { get; init; } = string.Empty;
    public bool NetworkMustBeConnected { get; init; } = true;
    [JsonIgnore]
    public bool HasRequirements => RequiresRepair || TimeWindow != null || Device != null || SecondDevice != null
        || DefaultOutputMuted.HasValue || DefaultInputMuted.HasValue || Website != null
        || Activity != null || Obs != null || PowerSource != RoutinePowerSource.Any || ApplicationState != RoutineApplicationState.Running || !ApplicationStateRequired
        || ForegroundTitlePattern.Length != 0
        || !string.IsNullOrWhiteSpace(ApplicationPath) || !string.IsNullOrWhiteSpace(ConnectedNetwork);

    // The editor cannot represent a missing target or contradictory device states.
    // Never silently drop those checks when opening a draft or arming a trigger.
    [JsonIgnore]
    internal bool RequiresRepair => Unreadable.HasValue
        || Obs.HasValue && !Enum.IsDefined(Obs.Value)
        || !ActivityRequired && Activity == null
        || !WebsiteAudioRequired && Website == null
        || !NetworkMustBeConnected && string.IsNullOrWhiteSpace(ConnectedNetwork)
        || InvalidDevice(Device, DeviceAvailable, DeviceMustBeDefault, DeviceMustBeCommunicationsDefault, DeviceMuted)
        || InvalidDevice(SecondDevice, SecondDeviceAvailable, SecondDeviceMustBeDefault, SecondDeviceMustBeCommunicationsDefault, SecondDeviceMuted);

    private static bool InvalidDevice(RoutineDeviceReference? device, bool available, bool normal, bool communications, bool? muted) =>
        device == null
            ? !available || normal || communications || muted.HasValue
            : (normal || communications || muted.HasValue) && (!available || normal && communications);

    [JsonIgnore]
    internal string ConfigurationKey => Unreadable.HasValue ? "invalid" : $"{Device?.IdentityKey}\u001f{DeviceAvailable}\u001f{DeviceMustBeDefault}\u001f{ApplicationPath}\u001f{ApplicationStateRequired}\u001f{ConnectedNetwork}\u001f{NetworkMustBeConnected}\u001f{TimeWindow?.ConfigurationKey}"
        + $"\u001f{SecondDevice?.IdentityKey}\u001f{SecondDeviceAvailable}\u001f{SecondDeviceMustBeDefault}\u001f{Activity?.IdentityKey}\u001f{ActivityRequired}\u001f{PowerSource}\u001f{Obs}\u001f{ApplicationState}"
        + $"\u001f{DeviceMustBeCommunicationsDefault}\u001f{SecondDeviceMustBeCommunicationsDefault}\u001f{DeviceMuted}\u001f{SecondDeviceMuted}\u001f{DefaultOutputMuted}\u001f{DefaultInputMuted}\u001f{Website}\u001f{WebsiteAudioRequired}"
        + $"\u001f{ForegroundTitleMatchMode}\u001f{ForegroundTitlePattern}";
    [JsonIgnore]
    public string Summary => BuildSummary();

    internal string BuildSummary(string? applicationDisplayName = null, LocalizationService? localization = null, string separator = "; ")
    {
        localization ??= LocalizationService.English;
        if (Unreadable.HasValue) return localization["Routine_UnreadableConditions"];
        if (RequiresRepair) return localization["Message_RoutineInvalidRequirement"];
        string Mute(bool? muted, string name) => muted.HasValue
            ? localization.FormatKey(muted.Value ? "Routine_MutedTarget" : "Routine_UnmutedTarget", name) : name;
        string applicationRequirement = ApplicationState switch
        {
            RoutineApplicationState.Playback => ApplicationStateRequired ? "Routine_RequirePlaying" : "Routine_RequireNotPlaying",
            RoutineApplicationState.Recording => ApplicationStateRequired ? "Routine_RequireRecording" : "Routine_RequireNotRecording",
            RoutineApplicationState.Foreground => ApplicationStateRequired ? "Routine_RequireForeground" : "Routine_RequireNotForeground",
            _ => ApplicationStateRequired ? "Routine_RequireRunning" : "Routine_RequireNotRunning",
        };
        string ApplicationSummary()
        {
            string app = !string.IsNullOrWhiteSpace(applicationDisplayName)
                ? applicationDisplayName
                : ApplicationPath.StartsWith("path[", StringComparison.Ordinal)
                    ? ApplicationPath
                    : RoutineTriggerPathHelper.GetTriggerDisplayName(ApplicationPath, localization);
            if (ForegroundTitlePattern.Length == 0) return localization.FormatKey(applicationRequirement, app);
            string title = RoutineTrigger.FormatTitle(localization, ForegroundTitleMatchMode, ForegroundTitlePattern);
            return localization.FormatKey(ApplicationStateRequired ? "Routine_ForegroundWindow" : "Routine_ExcludeForegroundWindow", app, title);
        }
        return string.Join(separator, new[]
        {
            TimeWindow?.FormatSummary(localization),
            Device == null ? null : Mute(DeviceMuted, localization.FormatKey(
                DeviceMustBeCommunicationsDefault ? "Routine_RequireCommunicationsDefault" :
                DeviceMustBeDefault ? "Routine_RequireDefault" : DeviceAvailable ? "Routine_RequireAvailable" : "Routine_RequireUnavailable", Device.FormatDisplayName(localization))),
            SecondDevice == null ? null : Mute(SecondDeviceMuted, localization.FormatKey(
                SecondDeviceMustBeCommunicationsDefault ? "Routine_RequireCommunicationsDefault" :
                SecondDeviceMustBeDefault ? "Routine_RequireDefault" : SecondDeviceAvailable ? "Routine_RequireAvailable" : "Routine_RequireUnavailable", SecondDevice.FormatDisplayName(localization))),
            DefaultOutputMuted.HasValue ? Mute(DefaultOutputMuted, localization["Routine_DefaultOutput"]) : null,
            DefaultInputMuted.HasValue ? Mute(DefaultInputMuted, localization["Routine_DefaultInput"]) : null,
            Website == null ? null : localization.FormatKey(WebsiteAudioRequired ? "Routine_SharedPlaying" : "Routine_SharedQuiet", Website),
            Activity == null ? null
                : !ActivityRequired && Activity is { Device: null, DefaultOnly: false }
                    ? localization[Activity.Playback ? "Routine_NoOutputActive" : "Routine_NoInputActive"]
                    : localization.FormatKey(ActivityRequired ? "Routine_RequireDeviceActive" : "Routine_RequireDeviceIdle", Activity.FormatSummary(localization)),
            Obs.HasValue ? $"{localization["Obs_Studio"]} · {localization.FormatValue(Obs.Value)}" : null,
            PowerSource == RoutinePowerSource.Any ? null : localization[PowerSource == RoutinePowerSource.PluggedIn ? "Routine_PluggedIn" : "Routine_OnBattery"],
            string.IsNullOrWhiteSpace(ApplicationPath) ? null : ApplicationSummary(),
            string.IsNullOrWhiteSpace(ConnectedNetwork) ? null : localization.FormatKey(NetworkMustBeConnected ? "Routine_RequireConnected" : "Routine_RequireDisconnected", ConnectedNetwork),
        }.OfType<string>());
    }

    internal string? Validate() => ValidateMessage() is { } message ? LocalizationService.English.Format(message) : null;

    internal LocalizedText? ValidateMessage() => ValidateMessage(out _);

    internal LocalizedText? ValidateMessage(out TimeZoneInfo? resolvedTimeZone) => ValidateMessage(out resolvedTimeZone, out _);

    internal LocalizedText? ValidateMessage(out TimeZoneInfo? resolvedTimeZone, out Regex? titleRegex)
    {
        resolvedTimeZone = null;
        titleRegex = null;
        if (Unreadable.HasValue) return new("Routine_UnreadableConditions");
        if (ApplicationState != RoutineApplicationState.Foreground && ForegroundTitlePattern.Length != 0 || !Enum.IsDefined(ForegroundTitleMatchMode))
            return new("Message_RoutineInvalidRequirement");
        if (!RoutineTitleMatcher.TryPrepare(ForegroundTitlePattern, ForegroundTitleMatchMode, out titleRegex))
            return new("Message_TitlePatternRegexIsInvalid");
        if (!Enum.IsDefined(ApplicationState) || !Enum.IsDefined(PowerSource) || Activity is { IsValid: false })
            return new("Message_RoutineInvalidRequirement");
        if (Website != null && !Services.Browser.BrowserHub.IsValidSite(Website))
            return new("Routine_WebsiteInvalid");
        if (RequiresRepair)
            return new("Message_RoutineInvalidRequirement");
        if (ConflictingMute(Device, DeviceMustBeDefault, DeviceMuted) || ConflictingMute(SecondDevice, SecondDeviceMustBeDefault, SecondDeviceMuted))
            return new("Message_RoutineMuteConflict");
        if (SecondDevice != null && (Device == null || Device.Playback == SecondDevice.Playback))
            return new("Message_RoutineSeparateDirections");
        if (Device is { IsValid: false } || SecondDevice is { IsValid: false }) return new("Message_ChooseTheDeviceRequiredByThisRoutine");
        if ((!ApplicationStateRequired || ApplicationState != RoutineApplicationState.Running || !string.IsNullOrWhiteSpace(ApplicationPath))
            && !RoutineTriggerPathHelper.LooksLikeSupportedStartupTarget(ApplicationPath))
            return new("Message_RequiredApplicationMustBeAFullExe");
        return TimeWindow?.ValidateMessage(out resolvedTimeZone);

        bool ConflictingMute(RoutineDeviceReference? device, bool normal, bool? muted) =>
            normal && device != null && muted.HasValue && (device.Playback ? DefaultOutputMuted : DefaultInputMuted) is bool expected && expected != muted;
    }
}
