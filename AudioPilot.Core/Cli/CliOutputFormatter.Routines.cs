using System.Globalization;
using System.Text;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.ViewModels;

namespace AudioPilot.Cli
{
    public static partial class CliOutputFormatter
    {
        public static string FormatAutomaticRoutineState(bool paused, DateTimeOffset? resumeUtc, bool hasAutomaticRoutines, bool jsonOutput) =>
            jsonOutput ? SerializeCliJson(new { AutomaticPaused = paused, AutomaticResumeUtc = resumeUtc, HasAutomaticRoutines = hasAutomaticRoutines })
                : paused ? resumeUtc is { } time ? $"Automatic routines paused until {time:O} (UTC)." : "Automatic routines paused until resumed."
                : hasAutomaticRoutines ? "Automatic routines resumed." : "Automatic routines resumed; none are configured.";

        public static string FormatRoutineNextOccurrence(AudioRoutine routine, TimeZoneInfo timeZone, DateTime occurrenceUtc, bool jsonOutput, bool redactOutput = false, DateTime? currentRangeEndUtc = null)
        {
            var snapshot = new
            {
                Id = FormatRoutineId(routine.Id, redactOutput),
                TriggerId = redactOutput ? RedactLabel(routine.TriggerIdentity, "trigger-id") : routine.TriggerIdentity,
                Name = FormatRoutineName(routine.Name, redactOutput),
                OccurrenceUtc = occurrenceUtc.ToString("O", CultureInfo.InvariantCulture),
                CurrentRangeEndUtc = currentRangeEndUtc?.ToString("O", CultureInfo.InvariantCulture),
                OccurrenceEndUtc = Helpers.RoutineScheduleCalculator.TryGetActiveRange(routine.RuntimeTrigger, occurrenceUtc, out _, out var end)
                    ? end.ToString("O", CultureInfo.InvariantCulture) : null,
                OccurrenceLocal = TimeZoneInfo.ConvertTime(new DateTimeOffset(occurrenceUtc), timeZone).ToString("O", CultureInfo.InvariantCulture),
                TimeZoneId = timeZone.Id,
                ReminderUtc = routine.NotifyBeforeScheduledRun ? occurrenceUtc.AddMinutes(-1).ToString("O", CultureInfo.InvariantCulture) : null,
                DiagCode = "routine-next-occurrence",
            };

            if (jsonOutput)
            {
                return SerializeCliJson(snapshot);
            }

            return $"{snapshot.Name} (Id: {snapshot.Id}){Environment.NewLine}Next scheduled occurrence: {snapshot.OccurrenceLocal} [{snapshot.TimeZoneId}]{Environment.NewLine}UTC: {snapshot.OccurrenceUtc}"
                + (snapshot.CurrentRangeEndUtc == null ? string.Empty : $"{Environment.NewLine}Current range ends UTC: {snapshot.CurrentRangeEndUtc}")
                + (snapshot.OccurrenceEndUtc == null ? string.Empty : $"{Environment.NewLine}Next range ends UTC: {snapshot.OccurrenceEndUtc}")
                + (snapshot.ReminderUtc == null ? string.Empty : $"{Environment.NewLine}Reminder UTC: {snapshot.ReminderUtc}");
        }

        private sealed record CliRoutineDetailsSnapshot(
            string Id,
            string Name,
            bool Enabled,
            string OutputDeviceId,
            string? OutputDeviceStableId,
            string OutputDeviceName,
            string InputDeviceId,
            string? InputDeviceStableId,
            string InputDeviceName,
            decimal? MasterVolumePercent,
            decimal? MicVolumePercent,
            [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] decimal? AppVolumePercent,
            [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] RoutineMuteAction AppMuteAction,
            [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] RoutineAppAudioRule[]? AppAudioRules,
            RoutineDeviceReference? CommunicationsOutput,
            RoutineDeviceReference? CommunicationsInput,
            RoutineMuteAction OutputMuteAction,
            RoutineMuteAction InputMuteAction,
            [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] RoutineInputMonitoringAction InputMonitoringAction,
            string Hotkey,
            string HotkeyCycleGroup,
            [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] int TriggerDelaySeconds,
            [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool ConditionsRequireRepair,
            RoutineConditions? Conditions,
            RoutineTrigger?[] Triggers,
            string TargetAppPath,
            bool RouteToApplication,
            bool RestorePreviousAudioOnDeactivate,
            bool ShowInTrayMenu,
            [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool PlaySoundAfterApplying);

        public static string FormatRoutineDetails(AudioRoutine routine, bool jsonOutput, bool redactOutput = false)
        {
            var snapshot = new CliRoutineDetailsSnapshot(
                Id: FormatRoutineId(routine.Id, redactOutput),
                Name: FormatRoutineName(routine.Name, redactOutput),
                Enabled: routine.Enabled,
                OutputDeviceId: FormatOptionalDeviceId(routine.OutputDeviceId, redactOutput) ?? string.Empty,
                OutputDeviceStableId: FormatOptionalDeviceId(routine.OutputDeviceStableId, redactOutput),
                OutputDeviceName: FormatOptionalDeviceName(routine.OutputDeviceName, redactOutput) ?? string.Empty,
                InputDeviceId: FormatOptionalDeviceId(routine.InputDeviceId, redactOutput) ?? string.Empty,
                InputDeviceStableId: FormatOptionalDeviceId(routine.InputDeviceStableId, redactOutput),
                InputDeviceName: FormatOptionalDeviceName(routine.InputDeviceName, redactOutput) ?? string.Empty,
                MasterVolumePercent: routine.MasterVolumePercent,
                MicVolumePercent: routine.MicVolumePercent,
                AppVolumePercent: routine.AppVolumePercent,
                AppMuteAction: routine.AppMuteAction,
                AppAudioRules: routine.AppAudioRules is { Count: > 0 }
                    ? [.. routine.AppAudioRules.Where(static rule => rule != null).Select(rule => FormatAppAudioRule(rule, redactOutput))]
                    : null,
                CommunicationsOutput: FormatRoutineDevice(routine.CommunicationsOutput, redactOutput),
                CommunicationsInput: FormatRoutineDevice(routine.CommunicationsInput, redactOutput),
                OutputMuteAction: routine.OutputMuteAction,
                InputMuteAction: routine.InputMuteAction,
                InputMonitoringAction: routine.InputMonitoringAction,
                Hotkey: routine.Hotkey,
                HotkeyCycleGroup: redactOutput && !string.IsNullOrWhiteSpace(routine.HotkeyCycleGroup) ? RedactLabel(routine.HotkeyCycleGroup, "routine-group") : routine.HotkeyCycleGroup,
                TriggerDelaySeconds: routine.TriggerDelaySeconds,
                ConditionsRequireRepair: routine.Conditions.RequiresRepair,
                Conditions: routine.Conditions.Unreadable.HasValue ? null : routine.Conditions with
                {
                    Device = FormatRoutineDevice(routine.Conditions.Device, redactOutput),
                    SecondDevice = FormatRoutineDevice(routine.Conditions.SecondDevice, redactOutput),
                    Website = redactOutput && routine.Conditions.Website != null ? RedactLabel(routine.Conditions.Website, "website") : routine.Conditions.Website,
                    Activity = FormatActivity(routine.Conditions.Activity, redactOutput),
                    ForegroundTitlePattern = redactOutput && routine.Conditions.ForegroundTitlePattern.Length != 0
                        ? RedactLabel(routine.Conditions.ForegroundTitlePattern, "window-title") : routine.Conditions.ForegroundTitlePattern,
                    ApplicationPath = FormatOptionalPath(routine.Conditions.ApplicationPath, redactOutput) ?? string.Empty,
                    ConnectedNetwork = string.IsNullOrWhiteSpace(routine.Conditions.ConnectedNetwork) ? string.Empty : FormatNetworkName(routine.Conditions.ConnectedNetwork, redactOutput),
                },
                Triggers: [.. routine.Triggers.Select(trigger => trigger == null ? null : trigger with
                {
                    Id = redactOutput && !string.IsNullOrWhiteSpace(trigger.Id) ? RedactLabel(trigger.Id, "trigger-id") : trigger.Id,
                    Device = FormatRoutineDevice(trigger.Device, redactOutput),
                    Activity = FormatActivity(trigger.Activity, redactOutput),
                    Speech = trigger.Speech is { MicrophoneId.Length: > 0 } speech && redactOutput
                        ? speech with { MicrophoneId = FormatOptionalDeviceId(speech.MicrophoneId, true) } : trigger.Speech,
                    Days = [.. (trigger.Days ?? []).Order()],
                    AppPath = FormatOptionalPath(trigger.AppPath, redactOutput) ?? string.Empty,
                    Website = redactOutput && trigger.Website != null ? RedactLabel(trigger.Website, "website") : trigger.Website,
                    TitlePattern = redactOutput && !string.IsNullOrWhiteSpace(trigger.TitlePattern) ? RedactLabel(trigger.TitlePattern, "window-title") : trigger.TitlePattern,
                    NetworkName = string.IsNullOrWhiteSpace(trigger.NetworkName) ? string.Empty : FormatNetworkName(trigger.NetworkName, redactOutput),
                })],
                TargetAppPath: FormatOptionalPath(routine.TargetAppPath, redactOutput) ?? string.Empty,
                RouteToApplication: routine.RouteToApplication,
                RestorePreviousAudioOnDeactivate: routine.RestorePreviousAudioOnDeactivate,
                ShowInTrayMenu: routine.ShowInTrayMenu,
                PlaySoundAfterApplying: routine.PlaySoundAfterApplying);

            if (jsonOutput)
            {
                return SerializeCliJson(snapshot);
            }

            return string.Join(Environment.NewLine,
                $"Id: {snapshot.Id}",
                $"Name: {snapshot.Name}",
                $"Enabled: {snapshot.Enabled}",
                $"Output device: {snapshot.OutputDeviceName} ({snapshot.OutputDeviceId})",
                $"Input device: {snapshot.InputDeviceName} ({snapshot.InputDeviceId})",
                $"Master volume: {snapshot.MasterVolumePercent?.ToString(CultureInfo.InvariantCulture) ?? "unchanged"}",
                $"Microphone volume: {snapshot.MicVolumePercent?.ToString(CultureInfo.InvariantCulture) ?? "unchanged"}",
                $"Application volume: {snapshot.AppVolumePercent?.ToString(CultureInfo.InvariantCulture) ?? "unchanged"}",
                $"Application mute: {snapshot.AppMuteAction}",
                $"Communications playback: {snapshot.CommunicationsOutput?.Name ?? "unchanged"}",
                $"Communications microphone: {snapshot.CommunicationsInput?.Name ?? "unchanged"}",
                $"Output mute: {snapshot.OutputMuteAction}",
                $"Microphone mute: {snapshot.InputMuteAction}",
                $"Input monitoring: {snapshot.InputMonitoringAction}",
                $"Hotkey: {snapshot.Hotkey}",
                $"Hotkey cycle group: {snapshot.HotkeyCycleGroup}",
                $"Trigger delay (seconds): {snapshot.TriggerDelaySeconds}",
                $"Triggers (any): {FormatRoutineTriggerSummary(routine, redactOutput)}" + FormatPlaybackTimings(snapshot.Triggers),
                $"Conditions (all): {snapshot.Conditions?.Summary ?? LocalizationService.English["Routine_UnreadableConditions"]}",
                $"Target application: {snapshot.TargetAppPath}",
                $"App-only audio: {snapshot.RouteToApplication}",
                $"Restore previous audio: {snapshot.RestorePreviousAudioOnDeactivate}",
                $"Show in tray menu: {snapshot.ShowInTrayMenu}",
                $"Play sound after applying: {snapshot.PlaySoundAfterApplying}")
                + (routine.HasAppAudioRules
                    ? $"{Environment.NewLine}Per-app audio rules: {string.Join(", ", routine.EnumerateValidAppAudioRules().Select(rule => rule.FormatCliSummary(redactOutput, routine.RestorePreviousAudioOnDeactivate)))}"
                    : string.Empty);
        }

        private static string FormatPlaybackTimings(RoutineTrigger?[] triggers)
        {
            StringBuilder? details = null;
            for (int i = 0; i < triggers.Length; i++)
            {
                if (triggers[i] is not { Kind: RoutineTriggerKind.Application, ApplicationMode: ApplicationTriggerMode.PlaybackActive } trigger) continue;
                if (trigger.PlaybackSignal is { } signal)
                    (details ??= new()).AppendLine().Append(CultureInfo.InvariantCulture,
                        $"Playback trigger {i + 1} ({trigger.AppPath}): ≥ {signal.ThresholdDb} dBFS, minimum signal {signal.MinimumActiveMilliseconds} ms, quiet time {signal.QuietMilliseconds} ms, cooldown {signal.CooldownMilliseconds} ms, release below {signal.EffectiveReleaseThresholdDb} dBFS ({(signal.ReleaseThresholdDb.HasValue ? "fixed" : "automatic")})");
                if (trigger.Speech is { } speech)
                {
                    string microphone = string.IsNullOrEmpty(speech.MicrophoneId) ? "default microphone" : speech.MicrophoneId;
                    var source = speech.Source switch
                    {
                        SpeechSource.Microphone => microphone,
                        SpeechSource.Conversation => $"{trigger.AppPath} or {microphone}",
                        _ => trigger.AppPath,
                    };
                    (details ??= new()).AppendLine().Append(CultureInfo.InvariantCulture,
                        $"Speech trigger {i + 1} ({source}): {speech.Sensitivity}, minimum speech {speech.MinimumActiveMilliseconds} ms, quiet time {speech.QuietMilliseconds} ms, cooldown {speech.CooldownMilliseconds} ms. Requires local permission.");
                    if (speech.RequireAppCapture)
                        details.Append(" Only while the selected application has an active recording stream.");
                    if (speech.MicrophoneSensitivity != null || speech.MicrophoneMinimumActiveMilliseconds != null)
                    {
                        var mic = speech.ForSource(microphone: true);
                        details.Append(CultureInfo.InvariantCulture,
                            $" Microphone: {mic.Sensitivity}, minimum speech {mic.MinimumActiveMilliseconds} ms.");
                    }
                }
            }
            return details?.ToString() ?? string.Empty;
        }

        public static string FormatRoutineList(IReadOnlyList<AudioRoutine> routines, bool jsonOutput, bool redactOutput = false)
        {
            IReadOnlyDictionary<string, string> conflictSummaries = AppViewModelRoutineConflictHelper.BuildConflictSummaries(routines);
            var items = new List<CliRoutineItem>(routines.Count);
            for (int index = 0; index < routines.Count; index++)
            {
                AudioRoutine routine = routines[index];
                RoutineTrigger? appTrigger = routine.Triggers.FirstOrDefault(static t => t?.Kind == RoutineTriggerKind.Application);
                RoutineTrigger? schedule = routine.Triggers.FirstOrDefault(static t => t?.Kind == RoutineTriggerKind.Scheduled);
                bool isAppStartupTrigger = appTrigger != null;
                string conflictSummary = FormatRoutineConflictSummary(routine, conflictSummaries, redactOutput);
                items.Add(new CliRoutineItem(
                    index + 1,
                    FormatRoutineId(routine.Id, redactOutput),
                    FormatRoutineName(routine.Name, redactOutput),
                    routine.Enabled,
                    routine.Hotkey,
                    GetRoutineTriggerMode(routine),
                    isAppStartupTrigger,
                    FormatOptionalPath(appTrigger?.AppPath, redactOutput) ?? string.Empty,
                    FormatOptionalPath(routine.TargetAppPath, redactOutput) ?? string.Empty,
                    schedule?.Time.ToString("HH:mm", CultureInfo.InvariantCulture) ?? string.Empty,
                    schedule == null ? string.Empty : (schedule.Days.Count > 0 ? string.Join(", ", schedule.Days.Order()) : "Daily"),
                    schedule?.TimeZoneId ?? string.Empty,
                    schedule?.NotifyBeforeRun == true,
                    routine.RestorePreviousAudioOnDeactivate,
                    routine.RouteToApplication,
                    routine.ShowInTrayMenu,
                    FormatRoutineTriggerSummary(routine, redactOutput),
                    FormatOptionalDeviceId(routine.OutputDeviceId, redactOutput) ?? string.Empty,
                    FormatOptionalDeviceName(routine.OutputDeviceName, redactOutput) ?? string.Empty,
                    FormatOptionalDeviceId(routine.InputDeviceId, redactOutput) ?? string.Empty,
                    FormatOptionalDeviceName(routine.InputDeviceName, redactOutput) ?? string.Empty,
                    FormatRoutineTargetSummary(routine, redactOutput),
                    conflictSummary));
            }

            if (jsonOutput)
            {
                return SerializeCliJson(new CliRoutineListSnapshot(items));
            }

            if (items.Count == 0)
            {
                return "No routines configured.";
            }

            var builder = new StringBuilder();
            foreach (CliRoutineItem item in items)
            {
                string status = item.Enabled ? "enabled" : "disabled";
                string hotkey = string.IsNullOrWhiteSpace(item.Hotkey) ? "none" : item.Hotkey;
                string targets = string.IsNullOrWhiteSpace(item.TargetSummary) ? "No targets" : item.TargetSummary;
                string triggerSummary = string.IsNullOrWhiteSpace(item.TriggerSummary) ? item.TriggerMode : item.TriggerSummary;
                string trayMenu = item.ShowInTrayMenu ? "shown" : "hidden";
                builder.Append(item.Order);
                builder.Append(". ");
                builder.Append(item.Name);
                builder.Append(" [");
                builder.Append(status);
                builder.Append("] | ");
                builder.Append(targets);
                builder.Append(" | Hotkey: ");
                builder.Append(hotkey);
                builder.Append(" | Trigger: ");
                builder.Append(triggerSummary);
                if (item.UsesApplicationTrigger && !string.IsNullOrWhiteSpace(item.TriggerAppPath))
                {
                    builder.Append(" | App: ");
                    builder.Append(item.TriggerAppPath);
                }

                if (!string.IsNullOrWhiteSpace(item.ScheduleTime))
                {
                    builder.Append(" | Schedule: ");
                    builder.Append(item.ScheduleTime);
                    if (!string.IsNullOrWhiteSpace(item.ScheduleDays))
                    {
                        builder.Append(' ');
                        builder.Append('(');
                        builder.Append(item.ScheduleDays);
                        builder.Append(')');
                    }
                    if (!string.IsNullOrWhiteSpace(item.ScheduleTimeZone))
                    {
                        builder.Append(" [");
                        builder.Append(item.ScheduleTimeZone);
                        builder.Append(']');
                    }
                    if (item.NotifyBeforeScheduledRun)
                    {
                        builder.Append(" | Reminder: 1 minute before");
                    }
                }

                if (item.RouteToApplication)
                {
                    builder.Append(" | Device routing: app only");
                }

                if (!string.IsNullOrWhiteSpace(item.ConflictSummary))
                {
                    builder.Append(" | Conflict: ");
                    builder.Append(item.ConflictSummary);
                }

                builder.Append(" | Tray: ");
                builder.Append(trayMenu);
                builder.Append(" | Id: ");
                builder.AppendLine(item.Id);
            }

            return builder.ToString().TrimEnd();
        }

        private static RoutineDeviceActivity? FormatActivity(RoutineDeviceActivity? activity, bool redact) =>
            !redact || activity?.Device == null ? activity : activity with { Device = FormatRoutineDevice(activity.Device, true) };

        private static RoutineDeviceReference? FormatRoutineDevice(RoutineDeviceReference? device, bool redactOutput) => device == null || !redactOutput ? device : device with
        {
            Id = FormatOptionalDeviceId(device.Id, true) ?? string.Empty,
            StableId = FormatOptionalDeviceId(device.StableId, true),
            Name = FormatOptionalDeviceName(device.Name, true) ?? string.Empty,
        };

        private static string GetRoutineTriggerMode(AudioRoutine routine)
        {
            return routine.TriggerKind switch
            {
                RoutineTriggerKind.Application => routine.ApplicationTriggerMode switch
                {
                    ApplicationTriggerMode.ProcessFocus => "Application focus",
                    ApplicationTriggerMode.AppExit => "Application exit",
                    ApplicationTriggerMode.PlaybackActive when routine.Speech is { } speech => LocalizationService.English[speech.LabelKey],
                    ApplicationTriggerMode.PlaybackActive => "Application playback",
                    ApplicationTriggerMode.CaptureActive => "Application recording",
                    ApplicationTriggerMode.WebsiteActive => "Website audio",
                    _ => "Application launch",
                },
                RoutineTriggerKind.AudioPilotStartup => "AudioPilot startup",
                RoutineTriggerKind.SteamBigPicture => "Steam Big Picture",
                RoutineTriggerKind.DeviceChange or RoutineTriggerKind.DeviceAvailability => "Audio device change",
                RoutineTriggerKind.DeviceActivity => "Audio device activity",
                RoutineTriggerKind.PowerSource => "Power source",
                RoutineTriggerKind.SessionUnlock => "Windows unlock",
                RoutineTriggerKind.SessionLock => "Windows lock",
                RoutineTriggerKind.SystemResume => "Resume from sleep",
                RoutineTriggerKind.Network => "Network",
                RoutineTriggerKind.Scheduled => "Scheduled",
                _ => "Manual",
            };
        }

        [GeneratedRegex(@"Routine:\s+(.+?)(?=,\s+Routine:|\)(?: Choose distinct hotkeys for each action\.)?\s*\z|\z)", RegexOptions.CultureInvariant)]
        private static partial Regex RoutineValidationNameRegex();

        internal static string RedactRoutineMutationMessage(string message)
        {
            // Line breaks may be part of a user-supplied name. No line boundary is trustworthy here.
            if (message.AsSpan().ContainsAny('\r', '\n')) return RedactLabel(message, "diagnostic");
            string redacted = RoutineValidationNameRegex().Replace(message, static match =>
                $"Routine: {FormatRoutineName(match.Groups[1].Value, redactOutput: true)}");
            return RedactQuotedLiterals(redacted);
        }

        private static string FormatRoutineTriggerSummary(AudioRoutine routine, bool redactOutput)
        {
            if (!redactOutput)
            {
                return routine.TriggerSummary;
            }

            LocalizationService english = LocalizationService.English;
            var triggers = new List<string>();
            if (routine.Triggers.FirstOrDefault() is { } primary && FormatRedactedTriggerSummary(primary, english, includeScheduleDetails: false, isSecondarySummary: false) is { } primarySummary)
            {
                triggers.Add(primarySummary);
            }

            bool hasAppAudioOnlyOption = routine.RouteToApplication && (routine.HasOutputTarget || routine.HasInputTarget);
            bool addedAppAudioOnly = false;
            if (routine.HasApplicationTrigger && hasAppAudioOnlyOption)
            {
                triggers.Add(english["Routine_ApplicationAudioOnly"]);
                addedAppAudioOnly = true;
            }

            foreach (RoutineTrigger extra in routine.Triggers.Skip(1))
            {
                if (extra != null && FormatRedactedTriggerSummary(extra, english, includeScheduleDetails: true, isSecondarySummary: true) is { } extraSummary)
                {
                    triggers.Add(triggers.Count == 0 ? extraSummary : english.FormatKey("Routine_Or", extraSummary));
                }
            }

            if (!addedAppAudioOnly && hasAppAudioOnlyOption)
            {
                triggers.Add(english["Routine_ApplicationAudioOnly"]);
            }

            if (routine.HasTriggerDelay && routine.Triggers.Count > 0)
            {
                triggers.Add(english.FormatKey("Routine_TriggerDelaySummary", routine.TriggerDelaySeconds));
            }

            if (!string.IsNullOrWhiteSpace(routine.Hotkey))
            {
                triggers.Add(string.IsNullOrEmpty(routine.HotkeyCycleGroup)
                    ? english.FormatKey("Routine_Hotkey", routine.Hotkey)
                    : english.FormatKey("Routine_CycleGroup", RedactLabel(routine.HotkeyCycleGroup, "routine-group"), routine.Hotkey));
            }

            if (routine.RestorePreviousAudioOnDeactivate && routine.HasStatefulTriggers)
            {
                triggers.Add(english["Routine_RestoreOnExit"]);
            }

            if (routine.HasTrayMenuTrigger)
            {
                triggers.Add(english["Routine_TrayMenu"]);
            }

            return triggers.Count > 0
                ? string.Join(" | ", triggers)
                : english["Routine_RunManually"];
        }

        private static string? FormatRedactedTriggerSummary(RoutineTrigger trigger, LocalizationService localization, bool includeScheduleDetails, bool isSecondarySummary)
        {
            if (trigger.Kind == RoutineTriggerKind.Application && trigger.ApplicationMode == ApplicationTriggerMode.WebsiteActive)
                return localization["Routine_WebsiteActive"];
            if (trigger.Kind == RoutineTriggerKind.Application && trigger.Speech?.Source == SpeechSource.Microphone)
                return localization[trigger.Speech.LabelKey];
            if (isSecondarySummary)
            {
                if (trigger.Kind == RoutineTriggerKind.Hotkey) return localization["Routine_ManualOnly"];
                if (trigger.Kind == RoutineTriggerKind.Application && string.IsNullOrWhiteSpace(trigger.AppPath)) return localization["Routine_PickApp"];
            }

            string? formatted = trigger.Kind switch
            {
                RoutineTriggerKind.Application when !string.IsNullOrWhiteSpace(trigger.AppPath) => FormatRedactedApplicationTrigger(trigger, localization),
                RoutineTriggerKind.DeviceActivity => (trigger with { Activity = FormatActivity(trigger.Activity, true) })
                    .FormatAutomaticSummary(localization, includeScheduleDetails),
                RoutineTriggerKind.DeviceAvailability => (trigger.Device != null
                    ? trigger with { Device = trigger.Device with { Name = FormatOptionalDeviceName(trigger.Device.Name, true) ?? string.Empty } }
                    : trigger).FormatAutomaticSummary(localization, includeScheduleDetails),
                RoutineTriggerKind.Network when !string.IsNullOrWhiteSpace(trigger.NetworkName) =>
                    (trigger with { NetworkName = RedactLabel(trigger.NetworkName, "network") }).FormatAutomaticSummary(localization, includeScheduleDetails),
                _ => trigger.FormatAutomaticSummary(localization, includeScheduleDetails),
            };
            return formatted ?? (isSecondarySummary ? localization["Routine_RunManually"] : null);
        }

        private static string FormatRedactedApplicationTrigger(RoutineTrigger trigger, LocalizationService localization)
        {
            string displayName = RoutineTriggerPathHelper.GetTriggerDisplayName(trigger.AppPath, localization);
            return trigger.FormatApplicationSummary(localization, FormatProcessName(displayName, redactOutput: true),
                string.IsNullOrWhiteSpace(trigger.TitlePattern) ? null : RedactLabel(trigger.TitlePattern, "window-title"));
        }

        private static string FormatRoutineTargetSummary(AudioRoutine routine, bool redactOutput)
        {
            if (!redactOutput)
            {
                return routine.TargetSummary;
            }

            var parts = new List<string>();
            if (routine.RouteToApplication) parts.Add($"App: {FormatProcessName(RoutineTriggerPathHelper.GetTriggerDisplayName(routine.TargetAppPath), redactOutput: true)}");
            if (routine.HasOutputTarget)
            {
                parts.Add($"Output: {FormatDeviceName(routine.OutputDeviceName, redactOutput: true)}");
            }

            if (routine.HasInputTarget)
            {
                parts.Add($"Input: {FormatDeviceName(routine.InputDeviceName, redactOutput: true)}");
            }

            if (routine.HasAppVolumeTarget)
            {
                parts.Add($"App vol {routine.AppVolumePercent.GetValueOrDefault().ToString(System.Globalization.CultureInfo.InvariantCulture)}%");
            }

            if (routine.HasAppMuteTarget)
            {
                parts.Add($"App: {routine.AppMuteAction}");
            }

            foreach (RoutineAppAudioRule rule in routine.EnumerateValidAppAudioRules())
            {
                parts.Add(rule.FormatCliSummary(redactOutput, routine.RestorePreviousAudioOnDeactivate));
            }

            if (routine.HasMasterVolumeTarget)
            {
                parts.Add($"Master: {routine.MasterVolumePercent.GetValueOrDefault().ToString(System.Globalization.CultureInfo.InvariantCulture)}%");
            }

            if (routine.HasMicVolumeTarget)
            {
                parts.Add($"Microphone: {routine.MicVolumePercent.GetValueOrDefault().ToString(System.Globalization.CultureInfo.InvariantCulture)}%");
            }

            if (routine.CommunicationsOutput != null) parts.Add($"Communications output: {FormatDeviceName(routine.CommunicationsOutput.Name, redactOutput)}");
            if (routine.CommunicationsInput != null) parts.Add($"Communications microphone: {FormatDeviceName(routine.CommunicationsInput.Name, redactOutput)}");
            if (routine.OutputMuteAction != RoutineMuteAction.Unchanged) parts.Add($"Output: {routine.OutputMuteAction}");
            if (routine.InputMuteAction != RoutineMuteAction.Unchanged) parts.Add($"Microphone: {routine.InputMuteAction}");
            if (routine.InputMonitoringAction != RoutineInputMonitoringAction.Unchanged) parts.Add($"Input monitoring: {routine.InputMonitoringAction}");
            return parts.Count > 0
                ? string.Join(" | ", parts)
                : string.Empty;
        }

        private static RoutineAppAudioRule FormatAppAudioRule(RoutineAppAudioRule rule, bool redactOutput) => new()
        {
            AppPath = FormatOptionalPath(rule.AppPath, redactOutput) ?? string.Empty,
            Output = FormatRoutineDevice(rule.Output, redactOutput),
            Input = FormatRoutineDevice(rule.Input, redactOutput),
            RouteOnLaunch = rule.RouteOnLaunch,
            VolumePercent = rule.VolumePercent,
            Duck = rule.Duck,
            FadeMilliseconds = rule.FadeMilliseconds,
            ReturnFadeMilliseconds = rule.ReturnFadeMilliseconds,
            MuteAction = rule.MuteAction,
        };

        public static string FormatRoutineRunResult(AudioRoutine routine, string? appliedOutputDeviceName, string? appliedInputDeviceName, bool jsonOutput, bool redactOutput = false,
            bool? anyAppAudioRuleApplied = null)
        {
            const string diagCode = "routine-run-success";
            if (jsonOutput)
                return SerializeCliJson(BuildRoutineRunSnapshot(routine, appliedOutputDeviceName, appliedInputDeviceName, diagCode, redactOutput, anyAppAudioRuleApplied));

            var targets = new List<string>();
            if (!string.IsNullOrWhiteSpace(appliedOutputDeviceName))
            {
                targets.Add($"output '{FormatDeviceName(appliedOutputDeviceName, redactOutput)}'");
            }

            if (!string.IsNullOrWhiteSpace(appliedInputDeviceName))
            {
                targets.Add($"input '{FormatDeviceName(appliedInputDeviceName, redactOutput)}'");
            }

            if (routine.HasMasterVolumeTarget) targets.Add($"Master: {routine.MasterVolumePercent.GetValueOrDefault().ToString(CultureInfo.InvariantCulture)}%");
            if (routine.HasMicVolumeTarget) targets.Add($"Microphone: {routine.MicVolumePercent.GetValueOrDefault().ToString(CultureInfo.InvariantCulture)}%");
            if (routine.HasAppVolumeTarget) targets.Add($"App vol {routine.AppVolumePercent.GetValueOrDefault().ToString(CultureInfo.InvariantCulture)}%");
            if (routine.HasAppMuteTarget) targets.Add($"App: {routine.AppMuteAction}");
            if (routine.HasAppAudioRules)
            {
                string outcome = anyAppAudioRuleApplied switch
                {
                    true => " (at least one applied)",
                    false => " (none applied)",
                    null => string.Empty,
                };
                string configured = string.Join(", ", routine.EnumerateValidAppAudioRules().Select(rule =>
                    rule.FormatCliSummary(redactOutput, showReturn: false, showLaunch: false)));
                targets.Add($"Configured per-app rules{outcome}: {configured}");
            }
            if (routine.CommunicationsOutput != null) targets.Add($"communications output '{FormatDeviceName(routine.CommunicationsOutput.Name, redactOutput)}'");
            if (routine.CommunicationsInput != null) targets.Add($"communications microphone '{FormatDeviceName(routine.CommunicationsInput.Name, redactOutput)}'");
            if (routine.OutputMuteAction != RoutineMuteAction.Unchanged) targets.Add($"Output: {routine.OutputMuteAction}");
            if (routine.InputMuteAction != RoutineMuteAction.Unchanged) targets.Add($"Microphone: {routine.InputMuteAction}");
            if (routine.InputMonitoringAction != RoutineInputMonitoringAction.Unchanged) targets.Add($"Input monitoring: {routine.InputMonitoringAction}");
            return $"[diag-code:{diagCode}] Ran routine '{FormatRoutineName(routine.Name, redactOutput)}'{(targets.Count > 0 ? " -> " + string.Join(", ", targets) : string.Empty)}.";
        }

        private static CliRoutineRunSnapshot BuildRoutineRunSnapshot(AudioRoutine routine, string? appliedOutputDeviceName,
            string? appliedInputDeviceName, string diagCode, bool redactOutput, bool? anyAppAudioRuleApplied)
        {
            RoutineTrigger? appTrigger = routine.Triggers.FirstOrDefault(static trigger => trigger is { Kind: RoutineTriggerKind.Application });
            RoutineTrigger? scheduledTrigger = routine.Triggers.FirstOrDefault(static trigger => trigger is { Kind: RoutineTriggerKind.Scheduled });
            bool isAppStartupTrigger = appTrigger != null;
            string triggerAppPath = appTrigger?.AppPath ?? routine.TriggerAppPath;
            return new CliRoutineRunSnapshot(
                FormatRoutineId(routine.Id, redactOutput),
                FormatRoutineName(routine.Name, redactOutput),
                routine.Enabled,
                GetRoutineTriggerMode(routine),
                isAppStartupTrigger,
                FormatOptionalPath(triggerAppPath, redactOutput) ?? string.Empty,
                FormatOptionalPath(routine.TargetAppPath, redactOutput) ?? string.Empty,
                scheduledTrigger != null ? scheduledTrigger.Time.ToString("HH:mm", CultureInfo.InvariantCulture) : string.Empty,
                scheduledTrigger != null ? (scheduledTrigger.Days is { Count: > 0 } days ? string.Join(", ", days.Order()) : "Daily") : string.Empty,
                scheduledTrigger != null ? scheduledTrigger.TimeZoneId : string.Empty,
                scheduledTrigger != null && scheduledTrigger.NotifyBeforeRun,
                routine.RestorePreviousAudioOnDeactivate,
                routine.RouteToApplication,
                routine.ShowInTrayMenu,
                FormatRoutineTriggerSummary(routine, redactOutput),
                FormatOptionalDeviceName(appliedOutputDeviceName, redactOutput),
                FormatOptionalDeviceName(appliedInputDeviceName, redactOutput),
                diagCode, routine.OutputMuteAction, routine.InputMuteAction, FormatRoutineDevice(routine.CommunicationsOutput, redactOutput), FormatRoutineDevice(routine.CommunicationsInput, redactOutput))
            {
                MasterVolumePercent = routine.HasMasterVolumeTarget ? routine.MasterVolumePercent : null,
                MicVolumePercent = routine.HasMicVolumeTarget ? routine.MicVolumePercent : null,
                AppVolumePercent = routine.HasAppVolumeTarget ? routine.AppVolumePercent : null,
                AppMuteAction = routine.HasAppMuteTarget ? routine.AppMuteAction : RoutineMuteAction.Unchanged,
                AppAudioRules = routine.HasAppAudioRules
                    ? [.. routine.EnumerateValidAppAudioRules().Select(rule => FormatAppAudioRule(rule, redactOutput))]
                    : null,
                AnyAppAudioRuleApplied = routine.HasAppAudioRules ? anyAppAudioRuleApplied : null,
                InputMonitoringAction = routine.InputMonitoringAction,
            };
        }

        internal static string FormatRoutineError(
            int exitCode,
            string errorCode,
            string message,
            bool jsonOutput,
            AudioRoutine? routine = null,
            string? targetApplicationName = null,
            bool? requiresRunningTargetApplication = null,
            bool redactOutput = false,
            RoutineExecutionResult? execution = null)
        {
            RoutineExecutionResult outcome = execution ?? new(false);
            outcome = outcome with
            {
                Output = outcome.Output with
                {
                    Succeeded = !string.IsNullOrWhiteSpace(outcome.Output.FailureDetail) && outcome.Output.Succeeded == true && !outcome.Output.AppRouteApplied ? false : outcome.Output.Succeeded,
                },
                Input = outcome.Input with
                {
                    Succeeded = !string.IsNullOrWhiteSpace(outcome.Input.FailureDetail) && outcome.Input.Succeeded == true && !outcome.Input.AppRouteApplied ? false : outcome.Input.Succeeded,
                },
                AppAudio = outcome.AppAudio with
                {
                    Succeeded = (!string.IsNullOrWhiteSpace(outcome.AppAudio.FailureDetail) || outcome.AwaitingAppCompletion) && outcome.AppAudio.Succeeded == true && !outcome.AppAudio.Applied && !outcome.AppAudio.RulesApplied ? false : outcome.AppAudio.Succeeded,
                },
            };
            string? appliedOutputDeviceName = outcome.Output.Succeeded == true || outcome.Output.AppRouteApplied ? outcome.Output.DeviceName ?? routine?.OutputDeviceName : null;
            string? appliedInputDeviceName = outcome.Input.Succeeded == true || outcome.Input.AppRouteApplied ? outcome.Input.DeviceName ?? routine?.InputDeviceName : null;
            string displayMessage = redactOutput
                ? RedactRoutineMessage(message, routine, targetApplicationName)
                : message;

            string? displayOutputFailureDetail = FormatOptionalFailureDetail(outcome.Output.FailureDetail, redactOutput);
            string? displayInputFailureDetail = FormatOptionalFailureDetail(outcome.Input.FailureDetail, redactOutput);
            string? displayMuteFailureDetail = FormatOptionalFailureDetail(outcome.Mute.FailureDetail, redactOutput);
            string? displayCommunicationsFailureDetail = FormatOptionalFailureDetail(outcome.Communications.FailureDetail, redactOutput);
            string? displayInputMonitoringFailureDetail = FormatOptionalFailureDetail(outcome.InputMonitoring.FailureDetail, redactOutput);
            string? displayAppAudioFailureDetail = FormatOptionalFailureDetail(outcome.AppAudio.FailureDetail, redactOutput);

            if (jsonOutput)
            {
                RoutineTrigger? appTrigger = routine?.Triggers.FirstOrDefault(static trigger => trigger is { Kind: RoutineTriggerKind.Application });
                RoutineTrigger? scheduledTrigger = routine?.Triggers.FirstOrDefault(static trigger => trigger is { Kind: RoutineTriggerKind.Scheduled });
                var snapshot = new CliRoutineErrorSnapshot(
                    errorCode,
                    displayMessage,
                    exitCode,
                    routine == null ? null : FormatRoutineId(routine.Id, redactOutput),
                    FormatOptionalRoutineName(routine?.Name, redactOutput),
                    routine == null ? null : GetRoutineTriggerMode(routine),
                    routine == null ? null : appTrigger != null,
                    FormatOptionalPath(appTrigger?.AppPath ?? routine?.TriggerAppPath, redactOutput),
                    FormatOptionalPath(routine?.TargetAppPath, redactOutput),
                    scheduledTrigger?.Time.ToString("HH:mm", CultureInfo.InvariantCulture),
                    scheduledTrigger != null ? (scheduledTrigger.Days is { Count: > 0 } days ? string.Join(", ", days.Order()) : "Daily") : null,
                    scheduledTrigger?.TimeZoneId,
                    FormatOptionalProcessName(targetApplicationName, redactOutput),
                    requiresRunningTargetApplication,
                    routine?.RestorePreviousAudioOnDeactivate,
                    routine?.RouteToApplication,
                    FormatOptionalDeviceId(routine?.OutputDeviceId, redactOutput),
                    FormatOptionalDeviceId(routine?.InputDeviceId, redactOutput),
                    outcome.Output.Succeeded,
                    FormatOptionalDeviceName(appliedOutputDeviceName, redactOutput),
                    displayOutputFailureDetail,
                    outcome.Input.Succeeded,
                    FormatOptionalDeviceName(appliedInputDeviceName, redactOutput),
                    displayInputFailureDetail,
                    outcome.HasPartialSuccess)
                {
                    MasterVolumeSucceeded = outcome.Volume.MasterSucceeded,
                    MicVolumeSucceeded = outcome.Volume.MicSucceeded,
                    OutputMuteSucceeded = outcome.Mute.OutputSucceeded,
                    InputMuteSucceeded = outcome.Mute.InputSucceeded,
                    MuteFailureDetail = displayMuteFailureDetail,
                    CommunicationsOutputSucceeded = outcome.Communications.OutputSucceeded,
                    CommunicationsInputSucceeded = outcome.Communications.InputSucceeded,
                    CommunicationsFailureDetail = displayCommunicationsFailureDetail,
                    InputMonitoringSucceeded = outcome.InputMonitoring.Succeeded,
                    InputMonitoringFailureDetail = displayInputMonitoringFailureDetail,
                    AppAudioSucceeded = outcome.AppAudio.Succeeded,
                    AppAudioFailureDetail = displayAppAudioFailureDetail,
                };

                return SerializeCliErrorJson(snapshot, exitCode, errorCode, displayMessage);
            }

            string failureDetails = FormatRoutineFailureDetailText(displayOutputFailureDetail, displayInputFailureDetail,
                displayMuteFailureDetail, displayCommunicationsFailureDetail, displayInputMonitoringFailureDetail, displayAppAudioFailureDetail, outcome);
            if (outcome.HasPartialSuccess)
            {
                string partialFailureText = FormatRoutinePartialFailureText(routine, outcome, appliedOutputDeviceName, appliedInputDeviceName, redactOutput);
                return $"[diag-code:{errorCode}] {displayMessage} {partialFailureText}{(string.IsNullOrWhiteSpace(failureDetails) ? string.Empty : " " + failureDetails)}";
            }

            return string.IsNullOrWhiteSpace(failureDetails)
                ? $"[diag-code:{errorCode}] {displayMessage}"
                : $"[diag-code:{errorCode}] {displayMessage} {failureDetails}";
        }

        private static string FormatRoutinePartialFailureText(
            AudioRoutine? routine,
            RoutineExecutionResult outcome,
            string? appliedOutputDeviceName,
            string? appliedInputDeviceName,
            bool redactOutput)
        {
            List<string> succeededTargets = [];
            List<string> failedTargets = [];

            if (outcome.Output.Succeeded == true)
            {
                string outputName = string.IsNullOrWhiteSpace(appliedOutputDeviceName)
                    ? FormatOptionalDeviceName(routine?.OutputDeviceName, redactOutput) ?? "output"
                    : FormatDeviceName(appliedOutputDeviceName, redactOutput);
                succeededTargets.Add($"output '{outputName}'");
            }
            else if (outcome.Output.Succeeded == false)
            {
                string outputName = string.IsNullOrWhiteSpace(routine?.OutputDeviceName)
                    ? "output"
                    : $"output '{FormatDeviceName(routine.OutputDeviceName, redactOutput)}'";
                failedTargets.Add(outputName);
            }

            if (outcome.Input.Succeeded == true)
            {
                string inputName = string.IsNullOrWhiteSpace(appliedInputDeviceName)
                    ? FormatOptionalDeviceName(routine?.InputDeviceName, redactOutput) ?? "input"
                    : FormatDeviceName(appliedInputDeviceName, redactOutput);
                succeededTargets.Add($"input '{inputName}'");
            }
            else if (outcome.Input.Succeeded == false)
            {
                string inputName = string.IsNullOrWhiteSpace(routine?.InputDeviceName)
                    ? "input"
                    : $"input '{FormatDeviceName(routine.InputDeviceName, redactOutput)}'";
                failedTargets.Add(inputName);
            }

            Add(outcome.Volume.MasterSucceeded, "master volume");
            Add(outcome.Volume.MicSucceeded, "microphone volume");
            Add(outcome.Mute.OutputSucceeded, "output mute");
            Add(outcome.Mute.InputSucceeded, "microphone mute");
            Add(outcome.Communications.OutputSucceeded, "communications output");
            Add(outcome.Communications.InputSucceeded, "communications microphone");
            Add(outcome.InputMonitoring.Succeeded, "input monitoring");
            Add(outcome.AppAudio.Succeeded, "application audio");
            return $"Partial result: succeeded {string.Join(", ", succeededTargets)}; failed {string.Join(", ", failedTargets)}.";

            void Add(bool? succeeded, string label)
            {
                if (succeeded == true) succeededTargets.Add(label);
                else if (succeeded == false) failedTargets.Add(label);
            }
        }

        private static string? FormatOptionalFailureDetail(string? detail, bool redactOutput)
        {
            if (string.IsNullOrWhiteSpace(detail))
            {
                return null;
            }

            return redactOutput ? RedactQuotedLiterals(detail) : detail;
        }

        private static string FormatRoutineFailureDetailText(string? outputFailureDetail, string? inputFailureDetail,
            string? muteFailureDetail, string? communicationsFailureDetail, string? inputMonitoringFailureDetail, string? appAudioFailureDetail, RoutineExecutionResult outcome)
        {
            List<string> details = [];

            if (!string.IsNullOrWhiteSpace(outputFailureDetail))
            {
                details.Add($"Output failure: {outputFailureDetail}");
            }

            if (!string.IsNullOrWhiteSpace(inputFailureDetail))
            {
                details.Add($"Input failure: {inputFailureDetail}");
            }

            if (outcome.Volume.MasterSucceeded == false) details.Add("Master volume could not be applied.");
            if (outcome.Volume.MicSucceeded == false) details.Add("Microphone volume could not be applied.");
            if (!string.IsNullOrWhiteSpace(muteFailureDetail)) details.Add($"Mute failure: {muteFailureDetail}");
            if (!string.IsNullOrWhiteSpace(communicationsFailureDetail)) details.Add($"Communications failure: {communicationsFailureDetail}");
            if (!string.IsNullOrWhiteSpace(inputMonitoringFailureDetail)) details.Add($"Input monitoring failure: {inputMonitoringFailureDetail}");
            if (!string.IsNullOrWhiteSpace(appAudioFailureDetail)) details.Add($"Application audio failure: {appAudioFailureDetail}");
            return string.Join(" ", details);
        }

        public static string FormatRoutineStateChange(AudioRoutine routine, bool enabled, bool updated, bool jsonOutput, bool redactOutput = false)
        {
            string diagCode = updated ? "routine-state-updated" : "routine-state-unchanged";
            var snapshot = new CliRoutineStateSnapshot(
                FormatRoutineId(routine.Id, redactOutput),
                FormatRoutineName(routine.Name, redactOutput),
                enabled,
                updated,
                diagCode);

            if (jsonOutput)
            {
                return SerializeCliJson(snapshot);
            }

            string state = enabled ? "enabled" : "disabled";
            return updated
                ? $"[diag-code:{diagCode}] {state} routine '{FormatRoutineName(routine.Name, redactOutput)}'."
                : $"[diag-code:{diagCode}] Routine '{FormatRoutineName(routine.Name, redactOutput)}' is already {state}.";
        }

        public static string FormatRoutineMutationResult(AudioRoutine routine, string diagCode, string actionVerb, bool jsonOutput, bool redactOutput = false)
        {
            string routineName = FormatRoutineName(routine.Name, redactOutput);
            string triggerMode = GetRoutineTriggerMode(routine);
            if (jsonOutput)
            {
                return SerializeCliJson(new
                {
                    Id = FormatRoutineId(routine.Id, redactOutput),
                    Name = routineName,
                    routine.Enabled,
                    TriggerMode = triggerMode,
                    TriggerAppPath = FormatOptionalPath(routine.TriggerAppPath, redactOutput) ?? string.Empty,
                    TargetAppPath = FormatOptionalPath(routine.TargetAppPath, redactOutput) ?? string.Empty,
                    OutputDeviceId = FormatOptionalDeviceId(routine.OutputDeviceId, redactOutput) ?? string.Empty,
                    OutputDeviceName = FormatOptionalDeviceName(routine.OutputDeviceName, redactOutput) ?? string.Empty,
                    InputDeviceId = FormatOptionalDeviceId(routine.InputDeviceId, redactOutput) ?? string.Empty,
                    InputDeviceName = FormatOptionalDeviceName(routine.InputDeviceName, redactOutput) ?? string.Empty,
                    DiagCode = diagCode,
                });
            }

            return $"[diag-code:{diagCode}] {actionVerb} routine '{routineName}' (Id: {FormatRoutineId(routine.Id, redactOutput)}).";
        }

        public static string FormatRoutineImportResult(int importedCount, bool replaceImport, bool jsonOutput)
        {
            string mode = replaceImport ? "replace" : "merge";
            if (jsonOutput)
            {
                return SerializeCliJson(new
                {
                    ImportedCount = importedCount,
                    Mode = mode,
                    DiagCode = "routine-import-success",
                });
            }

            return $"[diag-code:routine-import-success] Imported {importedCount} routine{(importedCount == 1 ? string.Empty : "s")} using {mode} mode.";
        }

        public static string FormatRoutineExportResult(string path, int routineCount, bool jsonOutput, bool redactOutput = false)
        {
            if (jsonOutput)
            {
                return SerializeCliJson(new
                {
                    Success = true,
                    DiagCode = "routine-export-success",
                    ExportPath = FormatPath(path, redactOutput),
                    RoutineCount = routineCount,
                });
            }

            return $"[diag-code:routine-export-success] Exported {routineCount} routines to {FormatPath(path, redactOutput)}.";
        }
    }
}
