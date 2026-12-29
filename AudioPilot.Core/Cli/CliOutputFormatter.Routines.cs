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
                : Localized ? DescribeAutomaticRoutines(paused, resumeUtc, hasAutomaticRoutines)
                : paused ? resumeUtc is { } time ? $"Automatic routines paused until {time:O} (UTC)." : "Automatic routines paused until resumed."
                : hasAutomaticRoutines ? "Automatic routines resumed." : "Automatic routines resumed; none are configured.";

        private static string DescribeAutomaticRoutines(bool paused, DateTimeOffset? resumeUtc, bool configured)
        {
            if (!paused) return configured ? Result("Resume") : $"{Result("Resume")} {Result("NoRoutines")}";
            return resumeUtc is { } time
                ? $"{CliLanguage.Localization["Ui_AutomaticRoutinesPaused"]} · {Result("ResumeUtc")}: {time:O}"
                : Result("Paused");
        }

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

            return $"{snapshot.Name} (Id: {snapshot.Id}){Environment.NewLine}{Result("Next")}: {snapshot.OccurrenceLocal} [{snapshot.TimeZoneId}]{Environment.NewLine}UTC: {snapshot.OccurrenceUtc}"
                + (snapshot.CurrentRangeEndUtc == null ? string.Empty : $"{Environment.NewLine}{Result("CurrentRange")}: {snapshot.CurrentRangeEndUtc}")
                + (snapshot.OccurrenceEndUtc == null ? string.Empty : $"{Environment.NewLine}{Result("NextRange")}: {snapshot.OccurrenceEndUtc}")
                + (snapshot.ReminderUtc == null ? string.Empty : $"{Environment.NewLine}{Result("Reminder")}: {snapshot.ReminderUtc}");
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
            [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool OutputVolumeLowerOnly,
            decimal? OutputVolumePercent,
            [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool AppVolumeLowerOnly,
            decimal? InputVolumePercent,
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
                OutputVolumePercent: routine.OutputVolumePercent,
                OutputVolumeLowerOnly: routine.OutputVolumeLowerOnly,
                InputVolumePercent: routine.InputVolumePercent,
                AppVolumePercent: routine.AppVolumePercent,
                AppVolumeLowerOnly: routine.AppVolumeLowerOnly,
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
                $"{Ui("Name", "Ui_RoutineName")}: {snapshot.Name}",
                $"{Ui("Enabled", "Ui_Enabled")}: {Flag(snapshot.Enabled)}",
                $"{Ui("Output device", "Ui_OutputTarget")}: {snapshot.OutputDeviceName} ({snapshot.OutputDeviceId})",
                $"{Ui("Input device", "Ui_InputTarget")}: {snapshot.InputDeviceName} ({snapshot.InputDeviceId})",
                $"{Ui("Output volume", "Ui_OutputVolume")}: {FormatPlaybackLevel(snapshot.OutputVolumePercent, snapshot.OutputVolumeLowerOnly)}",
                $"{Ui("Input volume", "Ui_InputVolume")}: {snapshot.InputVolumePercent?.ToString(CultureInfo.InvariantCulture) ?? Ui("unchanged", "RoutinePreview_Unchanged")}",
                $"{Ui("Application volume", "RoutinePreview_AppVolume")}: {FormatPlaybackLevel(snapshot.AppVolumePercent, snapshot.AppVolumeLowerOnly)}",
                $"{Ui("Application mute", "RoutinePreview_AppMute")}: {ActionText(snapshot.AppMuteAction)}",
                $"{Ui("Communications output", "RoutinePreview_CommsOutput")}: {snapshot.CommunicationsOutput?.Name ?? Ui("unchanged", "RoutinePreview_Unchanged")}",
                $"{Ui("Communications input", "RoutinePreview_CommsInput")}: {snapshot.CommunicationsInput?.Name ?? Ui("unchanged", "RoutinePreview_Unchanged")}",
                $"{Ui("Output mute", "RoutinePreview_OutputMute")}: {ActionText(snapshot.OutputMuteAction)}",
                $"{Ui("Input mute", "RoutinePreview_InputMute")}: {ActionText(snapshot.InputMuteAction)}",
                $"{Ui("Input monitoring", "Routine_InputMonitoring")}: {ActionText(snapshot.InputMonitoringAction)}",
                $"{Ui("Hotkey", "Manage_Shortcut")}: {snapshot.Hotkey}",
                $"{Ui("Hotkey cycle group", "Ui_HotkeyCycleGroup")}: {snapshot.HotkeyCycleGroup}",
                $"{Ui("Trigger delay (seconds)", "Routine_TriggerDelaySecondsInput")}: {snapshot.TriggerDelaySeconds}",
                $"{Result("Triggers")}: {FormatRoutineTriggerSummary(routine, redactOutput, CliLanguage.Localization)}" + FormatPlaybackTimings(snapshot.Triggers),
                $"{Ui("Conditions (all)", "Ui_ConditionsAll")}: {snapshot.Conditions?.BuildSummary(localization: CliLanguage.Localization) ?? CliLanguage.Localization["Routine_UnreadableConditions"]}",
                $"{Ui("Target application", "Ui_RoutingTargetApplication")}: {snapshot.TargetAppPath}",
                $"{Ui("App-only audio", "Routine_ApplicationAudioOnly")}: {Flag(snapshot.RouteToApplication)}",
                $"{Ui("Restore previous audio", "Routine_RestorePreviousAudioOnDeactivate")}: {Flag(snapshot.RestorePreviousAudioOnDeactivate)}",
                $"{Ui("Show in tray menu", "Ui_ShowThisRoutineInTheTrayMenu")}: {Flag(snapshot.ShowInTrayMenu)}",
                $"{Ui("Play sound after applying", "Routine_PlaySoundAfterApplying")}: {Flag(snapshot.PlaySoundAfterApplying)}")
                + (routine.HasAppAudioRules
                    ? $"{Environment.NewLine}{Ui("Per-app audio rules", "Routine_AppAudioRulesHeading")}: {string.Join(", ", routine.EnumerateValidAppAudioRules().Select(rule => RuleText(rule, redactOutput, routine.RestorePreviousAudioOnDeactivate)))}"
                    : string.Empty);
        }

        private static string FormatPlaybackLevel(decimal? value, bool lowerOnly, bool includePercent = false)
        {
            if (!value.HasValue) return Ui("unchanged", "RoutinePreview_Unchanged");
            string number = value.Value.ToString(CultureInfo.InvariantCulture);
            return lowerOnly ? $"{Ui("lower to at most", "Routine_LowerToAtMost")} {number}%" : includePercent ? number + "%" : number;
        }

        private static string FormatPlaybackTimings(RoutineTrigger?[] triggers)
        {
            // Localized labels include the units. English text puts the unit after each value.
            string unit = Localized ? string.Empty : " ms";
            StringBuilder? details = null;
            for (int i = 0; i < triggers.Length; i++)
            {
                if (triggers[i] is not { Kind: RoutineTriggerKind.Application, ApplicationMode: ApplicationTriggerMode.PlaybackActive } trigger) continue;
                if (trigger.PlaybackSignal is { } signal)
                    (details ??= new()).AppendLine().Append(CultureInfo.InvariantCulture,
                        $"{Ui("Playback trigger", "Routine_SpeechApp")} {i + 1} ({trigger.AppPath}): ≥ {signal.ThresholdDb} dBFS, {Ui("minimum signal", "Routine_SignalMinimum")} {signal.MinimumActiveMilliseconds}{unit}, {Ui("quiet time", "Routine_SignalQuiet")} {signal.QuietMilliseconds}{unit}, {Ui("cooldown", "Routine_SignalCooldown")} {signal.CooldownMilliseconds}{unit}, {Ui("release below", "Routine_ReleaseThreshold")} {signal.EffectiveReleaseThresholdDb} dBFS ({(signal.ReleaseThresholdDb.HasValue ? Result("Fixed") : Ui("automatic", "Ui_PlayerAutomatic"))})");
                if (trigger.Speech is { } speech)
                {
                    string microphone = string.IsNullOrEmpty(speech.MicrophoneId) ? Ui("default input", "Routine_DefaultInput") : speech.MicrophoneId;
                    var source = speech.Source switch
                    {
                        SpeechSource.Microphone => microphone,
                        SpeechSource.Conversation => $"{trigger.AppPath} {Result("Or")} {microphone}",
                        _ => trigger.AppPath,
                    };
                    (details ??= new()).AppendLine().Append(CultureInfo.InvariantCulture,
                        $"{Ui("Speech trigger", "Routine_DetectionSpeech")} {i + 1} ({source}): {Sensitivity(speech.Sensitivity)}, {Ui("minimum speech", "Routine_SignalMinimum")} {speech.MinimumActiveMilliseconds}{unit}, {Ui("quiet time", "Routine_SignalQuiet")} {speech.QuietMilliseconds}{unit}, {Ui("cooldown", "Routine_SignalCooldown")} {speech.CooldownMilliseconds}{unit}. {Result("Permission")}");
                    if (speech.RequireAppCapture)
                        details.Append(' ').Append(Ui("Analyze only while this app uses an input.", "Routine_SpeechRequireCapture"));
                    if (speech.MicrophoneSensitivity != null || speech.MicrophoneMinimumActiveMilliseconds != null)
                    {
                        var mic = speech.ForSource(microphone: true);
                        details.Append(CultureInfo.InvariantCulture,
                            $" {Ui("Microphone", "Routine_SpeechMic")}: {Sensitivity(mic.Sensitivity)}, {Ui("minimum speech", "Routine_SignalMinimum")} {mic.MinimumActiveMilliseconds}{unit}.");
                    }
                }
            }
            return details?.ToString() ?? string.Empty;
        }

        private static string Sensitivity(SpeechSensitivity sensitivity) => Localized && Enum.IsDefined(sensitivity)
            ? CliLanguage.Localization[$"Routine_Speech{sensitivity}"] : sensitivity.ToString();

        private static string ActionText(RoutineMuteAction action) =>
            Localized ? CliLanguage.Localization.FormatValue(action) : action.ToString();

        private static string ActionText(RoutineInputMonitoringAction action) => !Localized ? action.ToString() : action switch
        {
            RoutineInputMonitoringAction.Enable => CliLanguage.Localization["RoutineChoice_Enable"],
            RoutineInputMonitoringAction.Disable => CliLanguage.Localization["RoutineChoice_Disable"],
            _ => CliLanguage.Localization["RoutinePreview_Unchanged"],
        };

        private static string RuleText(RoutineAppAudioRule rule, bool redact, bool showReturn, bool showLaunch = true)
        {
            if (!Localized) return rule.FormatCliSummary(redact, showReturn, showLaunch);
            var language = CliLanguage.Localization;
            if (!redact && showLaunch) return rule.FormatSummary(language, showReturn);
            string name = RoutineTriggerPathHelper.GetTriggerDisplayName(rule.AppPath, language);
            var actions = new List<string>();
            if (rule.VolumePercent is decimal volume) actions.Add(rule.FormatLevel(volume, CultureInfo.InvariantCulture, showReturn));
            if (rule.MuteAction != RoutineMuteAction.Unchanged) actions.Add(ActionText(rule.MuteAction));
            if (rule.Output != null) actions.Add(redact ? $"{language["Common_Output"]} [redacted]" : rule.Output.FormatDisplayName(language));
            if (rule.Input != null) actions.Add(redact ? $"{language["Common_Input"]} [redacted]" : rule.Input.FormatDisplayName(language));
            if (showLaunch && rule.RouteOnLaunch) actions.Add(language["Routine_RouteOnLaunchShort"]);
            string app = redact ? Logging.LogPrivacy.Process(name) : name;
            return actions.Count > 0 ? $"{app} ({string.Join(", ", actions)})" : app;
        }

        private static string FormatScheduleDays(RoutineTrigger? schedule, LocalizationService language)
        {
            if (schedule == null) return string.Empty;
            if (schedule.Days.Count == 0) return Ui("Daily", "Routine_EveryDay");
            var days = schedule.Days.Order();
            return Localized ? string.Join(", ", days.Select(day => language.FormatValue(day))) : string.Join(", ", days);
        }

        public static string FormatRoutineList(IReadOnlyList<AudioRoutine> routines, bool jsonOutput, bool redactOutput = false)
        {
            // The same summary builders are shared with JSON snapshots. Keep those invariant
            // even when a direct caller requests JSON inside a localized text scope.
            using var scope = jsonOutput ? CliLanguage.Use("en") : default;
            var language = CliLanguage.Localization;
            // Redaction of conflict messages relies on the invariant conflict template.
            var conflictSummaries = AppViewModelRoutineConflictHelper.BuildConflictSummaries(
                routines, static () => DateTime.UtcNow, redactOutput ? LocalizationService.English : language);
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
                    FormatScheduleDays(schedule, language),
                    schedule?.TimeZoneId ?? string.Empty,
                    schedule?.NotifyBeforeRun == true,
                    routine.RestorePreviousAudioOnDeactivate,
                    routine.RouteToApplication,
                    routine.ShowInTrayMenu,
                    FormatRoutineTriggerSummary(routine, redactOutput, language),
                    FormatOptionalDeviceId(routine.OutputDeviceId, redactOutput) ?? string.Empty,
                    FormatOptionalDeviceName(routine.OutputDeviceName, redactOutput) ?? string.Empty,
                    FormatOptionalDeviceId(routine.InputDeviceId, redactOutput) ?? string.Empty,
                    FormatOptionalDeviceName(routine.InputDeviceName, redactOutput) ?? string.Empty,
                    FormatRoutineTargetSummary(routine, redactOutput, language),
                    conflictSummary));
            }

            if (jsonOutput)
            {
                return SerializeCliJson(new CliRoutineListSnapshot(items));
            }

            if (items.Count == 0)
            {
                return Result("NoRoutines");
            }

            var builder = new StringBuilder();
            foreach (CliRoutineItem item in items)
            {
                string status = item.Enabled ? Ui("enabled", "Ui_Enabled") : Ui("disabled", "Ui_Disabled");
                string hotkey = string.IsNullOrWhiteSpace(item.Hotkey) ? Ui("none", "Update_None") : item.Hotkey;
                string targets = string.IsNullOrWhiteSpace(item.TargetSummary) ? Ui("No targets", "History_NoTargets") : item.TargetSummary;
                string triggerSummary = string.IsNullOrWhiteSpace(item.TriggerSummary) ? item.TriggerMode : item.TriggerSummary;
                string trayMenu = item.ShowInTrayMenu ? Ui("shown", "Diag_Yes") : Ui("hidden", "Diag_No");
                builder.Append(item.Order);
                builder.Append(". ");
                builder.Append(item.Name);
                builder.Append(" [");
                builder.Append(status);
                builder.Append("] | ");
                builder.Append(targets);
                builder.Append(" | ").Append(Ui("Hotkey", "Manage_Shortcut")).Append(": ");
                builder.Append(hotkey);
                builder.Append(" | ").Append(Ui("Trigger", "Ui_Triggers")).Append(": ");
                builder.Append(triggerSummary);
                if (item.UsesApplicationTrigger && !string.IsNullOrWhiteSpace(item.TriggerAppPath))
                {
                    builder.Append(" | ").Append(Ui("App", "Ui_App")).Append(": ");
                    builder.Append(item.TriggerAppPath);
                }

                if (!string.IsNullOrWhiteSpace(item.ScheduleTime))
                {
                    builder.Append(" | ").Append(Ui("Schedule", "Ui_Schedule")).Append(": ");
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
                        builder.Append(" | ").Append(Ui("Reminder: 1 minute before", "Ui_NotifyMe1MinuteBefore"));
                    }
                }

                if (item.RouteToApplication)
                {
                    builder.Append(" | ").Append(Ui("Device routing: app only", "Routine_ApplicationAudioOnly"));
                }

                if (!string.IsNullOrWhiteSpace(item.ConflictSummary))
                {
                    builder.Append(" | ").Append(Ui("Conflict", "Manage_Conflict")).Append(": ");
                    builder.Append(item.ConflictSummary);
                }

                builder.Append(" | ").Append(Ui("Tray", "Routine_TrayMenu")).Append(": ");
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
                RoutineTriggerKind.ObsStudio => "OBS Studio",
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

        private static string FormatRoutineTriggerSummary(AudioRoutine routine, bool redactOutput, LocalizationService language)
        {
            if (!redactOutput)
            {
                return routine.BuildTriggerSummary(true, language);
            }

            var triggers = new List<string>();
            if (routine.Triggers.FirstOrDefault() is { } primary && FormatRedactedTriggerSummary(primary, language, includeScheduleDetails: false, isSecondarySummary: false) is { } primarySummary)
            {
                triggers.Add(primarySummary);
            }

            bool hasAppAudioOnlyOption = routine.RouteToApplication && (routine.HasOutputTarget || routine.HasInputTarget);
            bool addedAppAudioOnly = false;
            if (routine.HasApplicationTrigger && hasAppAudioOnlyOption)
            {
                triggers.Add(language["Routine_ApplicationAudioOnly"]);
                addedAppAudioOnly = true;
            }

            foreach (RoutineTrigger extra in routine.Triggers.Skip(1))
            {
                if (extra != null && FormatRedactedTriggerSummary(extra, language, includeScheduleDetails: true, isSecondarySummary: true) is { } extraSummary)
                {
                    triggers.Add(triggers.Count == 0 ? extraSummary : language.FormatKey("Routine_Or", extraSummary));
                }
            }

            if (!addedAppAudioOnly && hasAppAudioOnlyOption)
            {
                triggers.Add(language["Routine_ApplicationAudioOnly"]);
            }

            if (routine.HasTriggerDelay && routine.Triggers.Count > 0)
            {
                triggers.Add(language.FormatKey("Routine_TriggerDelaySummary", routine.TriggerDelaySeconds));
            }

            if (!string.IsNullOrWhiteSpace(routine.Hotkey))
            {
                triggers.Add(string.IsNullOrEmpty(routine.HotkeyCycleGroup)
                    ? language.FormatKey("Routine_Hotkey", routine.Hotkey)
                    : language.FormatKey("Routine_CycleGroup", RedactLabel(routine.HotkeyCycleGroup, "routine-group"), routine.Hotkey));
            }

            if (routine.RestorePreviousAudioOnDeactivate && routine.HasStatefulTriggers)
            {
                triggers.Add(language["Routine_RestoreOnExit"]);
            }

            if (routine.HasTrayMenuTrigger)
            {
                triggers.Add(language["Routine_TrayMenu"]);
            }

            return triggers.Count > 0
                ? string.Join(" | ", triggers)
                : language["Routine_RunManually"];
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

        private static string FormatRoutineTargetSummary(AudioRoutine routine, bool redactOutput, LocalizationService language)
        {
            if (!redactOutput)
            {
                return routine.BuildTargetSummary(" | ", language);
            }

            var parts = new List<string>();
            if (routine.RouteToApplication) parts.Add($"{Ui("App", "Ui_App")}: {FormatProcessName(RoutineTriggerPathHelper.GetTriggerDisplayName(routine.TargetAppPath), redactOutput: true)}");
            if (routine.HasOutputTarget)
            {
                parts.Add($"{Ui("Output", "Common_Output")}: {FormatDeviceName(routine.OutputDeviceName, redactOutput: true)}");
            }

            if (routine.HasInputTarget)
            {
                parts.Add($"{Ui("Input", "Common_Input")}: {FormatDeviceName(routine.InputDeviceName, redactOutput: true)}");
            }

            if (routine.HasAppVolumeTarget)
            {
                parts.Add($"{Ui("App vol", "RoutinePreview_AppVolume")} {FormatPlaybackLevel(routine.AppVolumePercent, routine.AppVolumeLowerOnly, includePercent: true)}");
            }

            if (routine.HasAppMuteTarget)
            {
                parts.Add($"{Ui("App", "Ui_App")}: {ActionText(routine.AppMuteAction)}");
            }

            foreach (RoutineAppAudioRule rule in routine.EnumerateValidAppAudioRules())
            {
                parts.Add(RuleText(rule, redactOutput, routine.RestorePreviousAudioOnDeactivate));
            }

            if (routine.HasOutputVolumeTarget)
            {
                parts.Add($"{Ui("Output volume", "Ui_OutputVolume")}: {FormatPlaybackLevel(routine.OutputVolumePercent, routine.OutputVolumeLowerOnly, includePercent: true)}");
            }

            if (routine.HasInputVolumeTarget)
            {
                parts.Add($"{Ui("Input volume", "Ui_InputVolume")}: {routine.InputVolumePercent.GetValueOrDefault().ToString(System.Globalization.CultureInfo.InvariantCulture)}%");
            }

            if (routine.CommunicationsOutput != null) parts.Add($"{Ui("Communications output", "RoutinePreview_CommsOutput")}: {FormatDeviceName(routine.CommunicationsOutput.Name, redactOutput)}");
            if (routine.CommunicationsInput != null) parts.Add($"{Ui("Communications input", "RoutinePreview_CommsInput")}: {FormatDeviceName(routine.CommunicationsInput.Name, redactOutput)}");
            if (routine.OutputMuteAction != RoutineMuteAction.Unchanged) parts.Add($"{Ui("Output", "Common_Output")}: {ActionText(routine.OutputMuteAction)}");
            if (routine.InputMuteAction != RoutineMuteAction.Unchanged) parts.Add($"{Ui("Input", "Common_Input")}: {ActionText(routine.InputMuteAction)}");
            if (routine.InputMonitoringAction != RoutineInputMonitoringAction.Unchanged) parts.Add($"{Ui("Input monitoring", "Routine_InputMonitoring")}: {ActionText(routine.InputMonitoringAction)}");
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
            LowerOnly = rule.LowerOnly,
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
                targets.Add($"{Ui("output", "Common_Output")} '{FormatDeviceName(appliedOutputDeviceName, redactOutput)}'");
            }

            if (!string.IsNullOrWhiteSpace(appliedInputDeviceName))
            {
                targets.Add($"{Ui("input", "Common_Input")} '{FormatDeviceName(appliedInputDeviceName, redactOutput)}'");
            }

            if (routine.HasOutputVolumeTarget) targets.Add($"{Ui("Output volume", "Ui_OutputVolume")}: {FormatPlaybackLevel(routine.OutputVolumePercent, routine.OutputVolumeLowerOnly, includePercent: true)}");
            if (routine.HasInputVolumeTarget) targets.Add($"{Ui("Input volume", "Ui_InputVolume")}: {routine.InputVolumePercent.GetValueOrDefault().ToString(CultureInfo.InvariantCulture)}%");
            if (routine.HasAppVolumeTarget) targets.Add($"{Ui("App vol", "RoutinePreview_AppVolume")} {FormatPlaybackLevel(routine.AppVolumePercent, routine.AppVolumeLowerOnly, includePercent: true)}");
            if (routine.HasAppMuteTarget) targets.Add($"{Ui("App", "Ui_App")}: {ActionText(routine.AppMuteAction)}");
            if (routine.HasAppAudioRules)
            {
                string outcome = anyAppAudioRuleApplied switch
                {
                    true => $" ({Result("AnyApplied")})",
                    false => $" ({Result("NoneApplied")})",
                    null => string.Empty,
                };
                string configured = string.Join(", ", routine.EnumerateValidAppAudioRules().Select(rule =>
                    RuleText(rule, redactOutput, showReturn: false, showLaunch: false)));
                targets.Add($"{Ui("Configured per-app rules", "Routine_AppAudioRulesHeading")}{outcome}: {configured}");
            }
            if (routine.CommunicationsOutput != null) targets.Add($"{Ui("communications output", "RoutinePreview_CommsOutput")} '{FormatDeviceName(routine.CommunicationsOutput.Name, redactOutput)}'");
            if (routine.CommunicationsInput != null) targets.Add($"{Ui("communications input", "RoutinePreview_CommsInput")} '{FormatDeviceName(routine.CommunicationsInput.Name, redactOutput)}'");
            if (routine.OutputMuteAction != RoutineMuteAction.Unchanged) targets.Add($"{Ui("Output", "Common_Output")}: {ActionText(routine.OutputMuteAction)}");
            if (routine.InputMuteAction != RoutineMuteAction.Unchanged) targets.Add($"{Ui("Input", "Common_Input")}: {ActionText(routine.InputMuteAction)}");
            if (routine.InputMonitoringAction != RoutineInputMonitoringAction.Unchanged) targets.Add($"{Ui("Input monitoring", "Routine_InputMonitoring")}: {ActionText(routine.InputMonitoringAction)}");
            return $"[diag-code:{diagCode}] {Result("Run")} '{FormatRoutineName(routine.Name, redactOutput)}'{(targets.Count > 0 ? " -> " + string.Join(", ", targets) : string.Empty)}.";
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
                FormatRoutineTriggerSummary(routine, redactOutput, LocalizationService.English),
                FormatOptionalDeviceName(appliedOutputDeviceName, redactOutput),
                FormatOptionalDeviceName(appliedInputDeviceName, redactOutput),
                diagCode, routine.OutputMuteAction, routine.InputMuteAction, FormatRoutineDevice(routine.CommunicationsOutput, redactOutput), FormatRoutineDevice(routine.CommunicationsInput, redactOutput))
            {
                OutputVolumeLowerOnly = routine.OutputVolumeLowerOnly,
                OutputVolumePercent = routine.HasOutputVolumeTarget ? routine.OutputVolumePercent : null,
                InputVolumePercent = routine.HasInputVolumeTarget ? routine.InputVolumePercent : null,
                AppVolumeLowerOnly = routine.AppVolumeLowerOnly,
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
                    OutputVolumeSucceeded = outcome.Volume.OutputSucceeded,
                    InputVolumeSucceeded = outcome.Volume.InputSucceeded,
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

            displayMessage = CliMessages.Localize(displayMessage);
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
                    ? FormatOptionalDeviceName(routine?.OutputDeviceName, redactOutput) ?? Ui("output", "Common_Output")
                    : FormatDeviceName(appliedOutputDeviceName, redactOutput);
                succeededTargets.Add($"{Ui("output", "Common_Output")} '{outputName}'");
            }
            else if (outcome.Output.Succeeded == false)
            {
                string outputName = string.IsNullOrWhiteSpace(routine?.OutputDeviceName)
                    ? Ui("output", "Common_Output")
                    : $"{Ui("output", "Common_Output")} '{FormatDeviceName(routine.OutputDeviceName, redactOutput)}'";
                failedTargets.Add(outputName);
            }

            if (outcome.Input.Succeeded == true)
            {
                string inputName = string.IsNullOrWhiteSpace(appliedInputDeviceName)
                    ? FormatOptionalDeviceName(routine?.InputDeviceName, redactOutput) ?? Ui("input", "Common_Input")
                    : FormatDeviceName(appliedInputDeviceName, redactOutput);
                succeededTargets.Add($"{Ui("input", "Common_Input")} '{inputName}'");
            }
            else if (outcome.Input.Succeeded == false)
            {
                string inputName = string.IsNullOrWhiteSpace(routine?.InputDeviceName)
                    ? Ui("input", "Common_Input")
                    : $"{Ui("input", "Common_Input")} '{FormatDeviceName(routine.InputDeviceName, redactOutput)}'";
                failedTargets.Add(inputName);
            }

            Add(outcome.Volume.OutputSucceeded, Ui("output volume", "Ui_OutputVolume"));
            Add(outcome.Volume.InputSucceeded, Ui("input volume", "Ui_InputVolume"));
            Add(outcome.Mute.OutputSucceeded, Ui("output mute", "RoutinePreview_OutputMute"));
            Add(outcome.Mute.InputSucceeded, Ui("input mute", "RoutinePreview_InputMute"));
            Add(outcome.Communications.OutputSucceeded, Ui("communications output", "RoutinePreview_CommsOutput"));
            Add(outcome.Communications.InputSucceeded, Ui("communications input", "RoutinePreview_CommsInput"));
            Add(outcome.InputMonitoring.Succeeded, Ui("input monitoring", "Routine_InputMonitoring"));
            Add(outcome.AppAudio.Succeeded, Ui("application audio", "RoutinePreview_App"));
            return Localized ? $"{CliLanguage.Localization["Overlay_RoutinePartial"]} · {CliLanguage.Localization["Diag_Succeeded"]}: {string.Join(", ", succeededTargets)} · {CliLanguage.Localization["Diag_Failed"]}: {string.Join(", ", failedTargets)}."
                : $"Partial result: succeeded {string.Join(", ", succeededTargets)}; failed {string.Join(", ", failedTargets)}.";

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

            void AddFailure(string? detail, string original, string key)
            {
                if (string.IsNullOrWhiteSpace(detail)) return;
                string label = Localized ? $"{CliLanguage.Localization[key]} · {CliLanguage.Localization["Diag_Failed"]}" : original;
                details.Add($"{label}: {CliMessages.Localize(detail)}");
            }

            AddFailure(outputFailureDetail, "Output failure", "Common_Output");
            AddFailure(inputFailureDetail, "Input failure", "Common_Input");
            if (outcome.Volume.OutputSucceeded == false) details.Add(Ui("Output volume could not be applied.", "History_LevelFailed"));
            if (outcome.Volume.InputSucceeded == false) details.Add(Ui("Input volume could not be applied.", "History_InputLevelFailed"));
            AddFailure(muteFailureDetail, "Mute failure", "Ui_MuteControls");
            AddFailure(communicationsFailureDetail, "Communications failure", "Ui_Communications");
            AddFailure(inputMonitoringFailureDetail, "Input monitoring failure", "Routine_InputMonitoring");
            AddFailure(appAudioFailureDetail, "Application audio failure", "RoutinePreview_App");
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

            string state = enabled ? Ui("enabled", "Ui_Enabled") : Ui("disabled", "Ui_Disabled");
            if (Localized)
                return $"[diag-code:{diagCode}] {CliLanguage.Localization.FormatKey("Validation_RoutineName", snapshot.Name)}: {state} ({(updated ? Result("Updated") : CliLanguage.Localization["RoutinePreview_Unchanged"])}).";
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

            if (Localized)
            {
                string action = actionVerb switch
                {
                    "Created" => Result("Created"),
                    "Updated" => Result("Updated"),
                    "Deleted" => Result("Removed"),
                    _ => actionVerb,
                };
                return $"[diag-code:{diagCode}] {CliLanguage.Localization.FormatKey("Validation_RoutineName", routineName)} ({FormatRoutineId(routine.Id, redactOutput)}): {action}.";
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

            return Localized ? $"[diag-code:routine-import-success] {CliLanguage.Localization["Common_Routines"]} · {Result("Imported")} ({mode}): {importedCount}."
                : $"[diag-code:routine-import-success] Imported {importedCount} routine{(importedCount == 1 ? string.Empty : "s")} using {mode} mode.";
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

            return Localized ? $"[diag-code:routine-export-success] {CliLanguage.Localization["Common_Routines"]} · {Result("Exported")} ({routineCount}): {FormatPath(path, redactOutput)}."
                : $"[diag-code:routine-export-success] Exported {routineCount} routines to {FormatPath(path, redactOutput)}.";
        }
    }
}
