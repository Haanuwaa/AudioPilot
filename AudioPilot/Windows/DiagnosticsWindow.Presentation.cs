using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AudioPilot.Cli;
using AudioPilot.Localization;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Diagnostics;
using AudioPilot.Services.Routines;
using AudioPilot.ViewModels;

namespace AudioPilot;

internal sealed record DiagnosticsRoutine(int Number, string Id, RoutineActivity State)
{
    // The row can be active and have a problem at the same time. Surface the highest-priority
    // issue in the icon while the description still lists all applicable states.
    public RoutineIndicator Indicator => State switch
    {
        _ when State.HasFlag(RoutineActivity.LastFailed) => RoutineIndicator.Failed,
        _ when State.NeedsAttention() => RoutineIndicator.Warning,
        _ when State.HasFlag(RoutineActivity.Restoring) => RoutineIndicator.Restoring,
        _ when (State & (RoutineActivity.Delay | RoutineActivity.Queued | RoutineActivity.Waiting)) != 0 => RoutineIndicator.Waiting,
        _ when (State & (RoutineActivity.Active | RoutineActivity.Running | RoutineActivity.Temporary)) != 0 => RoutineIndicator.Active,
        _ when State.HasFlag(RoutineActivity.LastSkipped) => RoutineIndicator.Skipped,
        _ => RoutineIndicator.None,
    };

    public Func<LocalizationService, string> Title => loc => loc.FormatKey("Routine_Number", Number);
    public Func<LocalizationService, string> Description => loc =>
    {
        List<string> items = [];
        if (State.HasFlag(RoutineActivity.Active)) items.Add(loc["Diag_RoutineActive"]);
        if (State.HasFlag(RoutineActivity.Temporary)) items.Add(loc["Diag_RoutineTemporary"]);
        if (State.HasFlag(RoutineActivity.Delay)) items.Add(loc["Diag_RoutineDelay"]);
        if (State.HasFlag(RoutineActivity.Queued)) items.Add(loc["Diag_RoutineQueued"]);
        if (State.HasFlag(RoutineActivity.Running)) items.Add(loc["Diag_RoutineRunning"]);
        if (State.HasFlag(RoutineActivity.Waiting)) items.Add(loc["Message_WaitingForAppAudio"]);
        if (State.HasFlag(RoutineActivity.Restoring)) items.Add(loc["Diag_RoutineRestoring"]);
        if (State.HasFlag(RoutineActivity.Conflict)) items.Add(loc["Routine_ConflictDetected"]);
        if (State.HasFlag(RoutineActivity.ShortcutWarning)) items.Add(loc["Diag_RoutineShortcutWarning"]);
        if (State.HasFlag(RoutineActivity.BlockedSkip)) items.Add(loc["Diag_RoutineBlockedSkip"]);
        else if (State.HasFlag(RoutineActivity.LastSkipped)) items.Add(loc["Diag_RoutineLastSkipped"]);
        if (State.HasFlag(RoutineActivity.LastFailed)) items.Add(loc["Diag_RoutineLastFailed"]);
        return string.Join(" · ", items);
    };
}

/// <summary>A bounded display projection created through the CLI's existing redaction path.</summary>
internal sealed record DiagnosticsOperation(string Id, DateTimeOffset Timestamp, string Heading, string Context, bool Issue, string Details,
    DiagnosticAdvice? Advice = null, bool IsRoutine = false, string? StageCode = null, string? DelaySeconds = null, bool IsDeviceSwitch = false, string? RoutineId = null)
{
    public RoutineIndicator Indicator { get; init; }

    public string LocalTime => Timestamp.ToLocalTime().ToString(
        Platform.WindowsTimeFormatPreference.GetCurrentLongTimePattern("HH:mm:ss"),
        CultureInfo.CurrentCulture);
    public Func<LocalizationService, string> HeadingPresentation => FormatHeading;
    public Func<LocalizationService, string> ContextPresentation => loc =>
        RoutineHistoryText.Stage(StageCode, DelaySeconds, loc) ?? PresentContext(loc);

    private string PresentContext(LocalizationService loc)
    {
        int separator = Context.IndexOf(" · ", StringComparison.Ordinal);
        string source = separator < 0 ? Context : Context[..separator];
        if (source is "fallback" or "priority-return")
        {
            return string.Join(" · ", Context.Split(" · ").Select(part => part switch
            {
                "fallback" => loc["Priority_Title"],
                "priority-return" => loc["Priority_Restored"],
                "Multimedia" => loc["Picker_MultimediaRole"],
                "Console" => loc["Ui_Console"],
                "Communications" => loc["Ui_Communications"],
                "Input in use" => loc["Priority_RecordingBusy"],
                _ => part,
            }));
        }
        string? label = source switch
        {
            "hotkey" => loc["Manage_Shortcut"],
            "picker" => loc["Ui_DevicePicker"].TrimEnd(':'),
            "cli" => "CLI",
            _ => null,
        };
        return label == null ? Context : separator < 0 ? label : label + Context[separator..];
    }
    public Func<LocalizationService, string> AccessibleHeading => localization => $"{LocalTime}, {FormatHeading(localization)}";

    private string FormatHeading(LocalizationService localization)
    {
        if (StageCode != null) return localization["Diag_RoutineActivity"];
        int separator = Heading.LastIndexOf(" · ", StringComparison.Ordinal);
        if (separator < 0) return AppMessages.Translate(Heading, localization);
        string action = Heading[..separator];
        string? key = action switch
        {
            "switch output" or "switch output reverse" or "switch output device" => "Tray_SwitchOutput",
            "switch input" or "switch input reverse" or "switch input device" => "Tray_SwitchInput",
            "mute input set" or "mute input toggle" or "mute input on" or "mute input off" => "Ui_InputMute",
            "mute output set" or "mute output toggle" or "mute output on" or "mute output off" => "Ui_OutputMute",
            "deafen set" or "deafen toggle" or "deafen on" or "deafen off" => "Ui_Deafen",
            "media next track" => "Ui_NextTrack",
            "media previous track" => "Ui_PreviousTrack",
            "media play pause" => "Ui_PlayPause",
            "media pause" => "Ui_Pause",
            "media seek forward" => "Ui_SeekForward",
            "media seek backward" => "Ui_SeekBackward",
            "routine run" => "Diag_RoutineActivity",
            _ => null,
        };
        string label = key == null ? AppMessages.Translate(action, localization) : localization[key].TrimEnd(':');
        return label + " · " + AppMessages.Translate(Heading[(separator + 3)..], localization);
    }

    internal static DiagnosticsOperation FromEntry(ExecutionHistoryEntry entry, IReadOnlySet<string>? currentRoutineIds = null) =>
        FromEntry(entry, out _, currentRoutineIds);

    internal static DiagnosticsOperation FromEntry(ExecutionHistoryEntry entry,
        out CliOutputFormatter.CliExecutionHistoryEntrySnapshot value, IReadOnlySet<string>? currentRoutineIds)
    {
        value = CliOutputFormatter.CreateExecutionHistorySnapshot(entry, redactOutput: true);
        string outcome = value.Outcome switch { "success" => "Succeeded", "awaiting-app-audio" => "Waiting for app audio", "skipped" => "Skipped", "unconfirmed" => "Unconfirmed", "not-completed" => "Not completed", _ => "Failed" };
        string context = value.Source;
        if (value.ElapsedMs is { } elapsed) context += $" · {elapsed:N1} ms";
        if (!string.IsNullOrWhiteSpace(value.Summary))
        {
            context += " · " + TextElementLimit.Truncate(value.Summary, 200, appendEllipsis: true);
        }
        bool issue = !value.Success && !value.Skipped;
        string? routineId = entry.Kind == ExecutionHistoryKind.Routine && !string.IsNullOrWhiteSpace(entry.RoutineId)
            && (currentRoutineIds == null || currentRoutineIds.Contains(entry.RoutineId)) ? entry.RoutineId : null;
        var advice = DiagnosticAdvice.ForOperation(value.DiagCode, value.Kind, value.Action, issue);
        // A routine-specific link already takes the user to its history.
        if (routineId != null && advice?.Target?.TabIndex == 2) advice = advice with { Target = null };
        return new(value.OpId, entry.TimestampUtc,
            value.Action.Replace('-', ' ') + " · " + outcome, context, issue,
            CliOutputFormatter.FormatExecutionHistoryDetailText(value),
            advice, entry.Kind == ExecutionHistoryKind.Routine,
            entry.Action is "routine-end" or "routine-app-audio" or "routine-delay" or "routine-joined" or "routine-trigger-ended" or "routine-cancelled" ? value.DiagCode : null,
            value.Details?.GetValueOrDefault("delaySeconds"), entry.Kind == ExecutionHistoryKind.Switch, routineId)
        {
            Indicator = value.DiagCode switch
            {
                "routine-restore-complete" => RoutineIndicator.Restored,
                "routine-restore-failed" => RoutineIndicator.Failed,
                "routine-delay" => RoutineIndicator.Waiting,
                "routine-joined" or "routine-still-active" => RoutineIndicator.Active,
                "routine-restore-changed" or "routine-restore-unavailable" or "routine-restore-superseded" or "routine-restore-owned"
                    or "routine-audio-overridden" or "routine-cancelled" or "routine-trigger-ended" => RoutineIndicator.Skipped,
                "routine-run-partial" => RoutineIndicator.Warning,
                _ => value.Outcome switch
                {
                    "success" => RoutineIndicator.Succeeded,
                    "awaiting-app-audio" => RoutineIndicator.Waiting,
                    "skipped" => RoutineIndicator.Skipped,
                    "unconfirmed" or "not-completed" => RoutineIndicator.Warning,
                    _ => RoutineIndicator.Failed,
                },
            },
        };
    }
}

public partial class DiagnosticsWindow
{
    private bool _updatingOperations;
    private RuntimeProcessSnapshot? _previousResources;
    private RuntimeProcessSnapshot? _resourceComparisonBaseline;

    private static void SetRows(ItemsControl target, IEnumerable<KeyValuePair<string, string>> rows)
    {
        if (target.ItemsSource is IEnumerable<KeyValuePair<string, string>> previous && previous.SequenceEqual(rows)) return;
        target.ItemsSource = rows;
    }

    private void PopulateOverview(RuntimeHealthSnapshot health)
    {
        var audio = health.Audio;
        var check = _lastAudioDefaultsCheck is { } last && !(audio?.LastRefreshedUtc > last.CheckedUtc) ? last : null;
        var advice = DiagnosticAdvice.ForHealth(health, check?.Status, _localization);
        if (AdviceRows.ItemsSource is not IEnumerable<DiagnosticAdvice> previous || !previous.SequenceEqual(advice))
            AdviceRows.ItemsSource = advice;
        NoAdvice.Visibility = advice.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        GuidanceDetails.Visibility = advice.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        SetTabTitle(OverviewTab, "Ui_Overview", advice.Count);
        GuidanceHeader.Text = _localization.FormatKey("Diag_GuidanceCount", advice.Count);
        int registrationIssues = CountRegistrationIssues(health.Hotkeys);
        string bindings = health.Hotkeys is { BindingCount: var count } ? _localization.FormatKey(count == 1 ? "Diag_SingleBinding" : "Diag_BindingCount", count) : string.Empty;
        string shortcuts = health.Hotkeys is not { } keys ? _localization["Tray_Unavailable"]
            : keys.ShuttingDown ? _localization["Diag_Stopping"] : registrationIssues > 0 ? _localization.FormatKey(registrationIssues == 1 ? "Diag_SingleRegistrationIssue" : "Diag_RegistrationIssues", registrationIssues, bindings)
            : !keys.Initialized ? _localization["Diag_NotInitialized"]
            : keys.CaptureSuspended ? _localization["Diag_ShortcutEditingInProgress"] : _localization.FormatKey("Diag_BindingsHealthy", bindings);
        string audioDefaults = check != null ? _localization.FormatKey("Diag_OnDemand", DescribeAudioDefaults(check.Status))
            : audio == null ? _localization["Tray_Unavailable"]
            : audio.OutputDefault == "Not sampled" && audio.InputDefault == "Not sampled" ? _localization["Diag_NotYetSampled"]
            : audio.Stale ? _localization.FormatKey("Diag_LastKnown", DescribeAudioDefaults(audio.OutputDefault, audio.InputDefault))
            : DescribeAudioDefaults(audio.OutputDefault, audio.InputDefault);
        if (check == null && audio is { RefreshPending: true }) audioDefaults += _localization["Diag_RefreshPending"];
        List<HealthRow> rows =
        [
            new(_localization["Diag_Hotkeys"], shortcuts, HealthTarget.Shortcuts),
            new(_localization["Ui_AudioDefaults"], audioDefaults, HealthTarget.Audio),
            new(_localization["Tray_AutomaticRoutines"], AutomationState(health.RoutineWork), HealthTarget.Routines,
                health.RoutineWork is { AutomaticPaused: true, AutomaticResumeUtc: { } resume }
                    ? _localization.Speech.FormatKey("Diag_PauseUntil", resume.ToLocalTime()) : null),
            new(_localization["Common_Settings"], health.Settings is { } settings ? settings.LastSaveSucceeded == false ? _localization["Diag_LastSaveFailedSeeDetails"]
                : settings.SavePending ? _localization["Diag_SavePending"] : settings.LastSaveSucceeded == true ? _localization["Diag_LastSaveSucceeded"] : _localization["Diag_NoSaveAttemptRecorded"] : _localization["Tray_Unavailable"], HealthTarget.Settings),
            new(_localization["Ui_Logging"], health.Logging is { } logging ? logging.Level == "None" ? _localization["Ui_Disabled"]
                : logging.FileDirectoryError != null ? _localization["Diag_LogDirectoryUnavailable"]
                : logging.LastWriteSucceeded == false ? _localization["Diag_LastFileWriteFailedSeeDetails"]
                : logging.FailedWriteBatches > 0 ? _localization["Diag_LogWriteRecovered"]
                : _localization.FormatKey("Diag_DroppedWithLevel", FormatLogLevel(logging.Level), health.DroppedLogMessages) : _localization.FormatKey("Diag_DroppedCount", health.DroppedLogMessages), HealthTarget.Logging),
        ];
        if (health.Recovery is { Succeeded: false })
            rows.Add(new(_localization["Diag_ResumeRecovery"], _localization["Diag_IncompleteSeeRecoveryDetails"], HealthTarget.Recovery));
        if (HealthRows.ItemsSource is not IEnumerable<HealthRow> previousRows || !previousRows.SequenceEqual(rows))
            HealthRows.ItemsSource = rows;
    }

    private static int CountRegistrationIssues(HotkeyRuntimeSnapshot? hotkeys) =>
        hotkeys?.Registrations.Count(static key => key.LastOutcome is not ("None" or "Registered" or "Fallback")) ?? 0;

    private string FormatLogLevel(string level) =>
        Enum.TryParse(level, ignoreCase: true, out LogLevel parsedLevel)
            ? _localization.FormatValue(parsedLevel)
            : level;

    internal static string FormatGamepadHostStatus(HotkeyRuntimeSnapshot hotkeys, LocalizationService language)
    {
        if (!hotkeys.GamepadPollingActive)
        {
            return language["Diag_Inactive"];
        }

        string summary = language.FormatKey(
            "Diag_GamepadHostActive",
            hotkeys.GamepadBindingCount,
            hotkeys.GamepadConnectedSlotCount ?? 0);
        return hotkeys.GamepadConnectedControllers is { Count: > 0 }
            ? $"{summary} · {string.Join(", ", hotkeys.GamepadConnectedControllers)}"
            : summary;
    }

    internal static string FormatMidiHostStatus(HotkeyRuntimeSnapshot hotkeys, LocalizationService language)
    {
        if (hotkeys.MidiState == MidiInputState.Failed) return language["Diag_MidiHostFailed"];
        if (hotkeys.MidiState == MidiInputState.Starting) return language["Diag_MidiHostStarting"];
        if (!hotkeys.MidiActive)
        {
            return language["Diag_Inactive"];
        }

        int totalMidiBindings = hotkeys.MidiBindingCount + hotkeys.MidiVolumeMappingCount;
        return hotkeys.MidiBusyPortCount > 0
            ? language.FormatKey(
                "Diag_MidiHostActiveWithBusy",
                totalMidiBindings,
                hotkeys.MidiOpenPortCount ?? 0,
                hotkeys.MidiBusyPortCount)
            : language.FormatKey(
                "Diag_MidiHostActive",
                totalMidiBindings,
                hotkeys.MidiOpenPortCount ?? 0);
    }

    private string FormatRoutineSessionMonitoring(RoutineWorkSnapshot? work)
    {
        if (work == null)
        {
            return _localization["Tray_Unavailable"];
        }

        if (!work.OutputSessionMonitoring && !work.InputSessionMonitoring)
        {
            return _localization["Diag_Inactive"];
        }

        string direction = work.OutputSessionMonitoring && work.InputSessionMonitoring
            ? $"{_localization["Common_Output"]} + {_localization["Common_Input"]}"
            : work.OutputSessionMonitoring
                ? _localization["Common_Output"]
                : _localization["Common_Input"];
        return _localization.FormatKey(
            "Diag_SessionMonitoringActive",
            direction,
            work.ActiveAppAudioRuleSessions,
            work.PendingOutputLeases + work.PendingInputLeases);
    }

    private string DescribeAudioDefaults(AudioStatusSnapshot status) => DescribeAudioDefaults(Describe(status.Output.Kind), Describe(status.Input.Kind));

    private static string Describe(AudioEndpointStatusKind kind) => kind switch
    {
        AudioEndpointStatusKind.Available => "available",
        AudioEndpointStatusKind.NoDevice => "no active default",
        _ => "could not be checked",
    };

    private string DescribeAudioDefaults(string output, string input) =>
        string.Equals(output, "available", StringComparison.OrdinalIgnoreCase) && string.Equals(input, "available", StringComparison.OrdinalIgnoreCase)
            ? _localization["Diag_OutputAndInputAvailable"]
            : _localization.FormatKey("Diag_AudioPair", AudioDefaultState(output), AudioDefaultState(input));

    private string AudioDefaultState(string state) => state.ToLowerInvariant() switch
    {
        "available" => _localization["Diag_EndpointAvailable"],
        "no active default" or "unavailable" => _localization["Diag_EndpointMissing"],
        "not sampled" => _localization["Diag_EndpointUnsampled"],
        "could not be checked" => _localization["Diag_EndpointUnknown"],
        _ => state.ToLowerInvariant(),
    };

    private void PopulateReport(DiagnosticsReport report, bool languageChanged = false, bool userInitiated = false)
    {
        RuntimeHealthSnapshot health = report.Health;
        PopulateOverview(health);
        SetRows(BuildRows, _buildInformation.GetDisplayRows(_localization));
        BuildSummary.Text = _localization.FormatKey("Diag_BuildSummary", _buildInformation.Version, _buildInformation.ProcessArchitecture.ToLowerInvariant(), health.CapturedUtc.ToLocalTime());
        var details = new List<KeyValuePair<string, string>>();
        if (health.Hotkeys is { } hotkeys)
        {
            details.Add(new(_localization["Diag_ShortcutEditing"], hotkeys.CaptureSuspended ? _localization["Diag_InProgress"] : _localization["Diag_NotActive"]));
            details.Add(new(_localization["Diag_MessageHost"], hotkeys.KeyboardMessageHostRunning ? _localization["Diag_Running"] : _localization["Diag_Inactive"]));
            details.Add(new(_localization["Diag_KeyboardHook"], hotkeys.KeyboardHookRunning ? _localization["Diag_Running"] : _localization["Diag_Inactive"]));
            details.Add(new(_localization["Diag_MouseHook"], hotkeys.MouseHookRunning ? _localization["Diag_Running"] : _localization["Diag_Inactive"]));
            details.Add(new(_localization["Diag_GamepadHost"], FormatGamepadHostStatus(hotkeys, _localization)));
            details.Add(new(_localization["Diag_MidiHost"], FormatMidiHostStatus(hotkeys, _localization)));
            details.Add(new(_localization["Diag_FallbackRegistrations"], hotkeys.Registrations.Count(static key => key.LastOutcome == "Fallback").ToString()));
            int registrationIssues = CountRegistrationIssues(hotkeys);
            details.Add(new(_localization["Diag_RegistrationIssuesText"], registrationIssues == 0 ? _localization["Diag_NoneRecorded"] : registrationIssues.ToString()));
            foreach (var problem in hotkeys.Registrations.Where(static key => key.LastOutcome is not ("None" or "Registered" or "Fallback")))
                details.Add(new(AppMessages.Translate(Services.Hotkeys.HotkeyDisplayFormatter.FormatActionName(problem.ActionId), _localization),
                    AppMessages.Translate(problem.LastOutcome, _localization) + (problem.Win32Error == 0 ? "" : _localization.FormatKey("Diag_WindowsError", problem.Win32Error))));
        }
        SetRows(DetailRows, details);
        var routines = report.Routines ?? [];
        SetTabTitle(AutomationTab, "Diag_Automation", routines.Count(static r => r.State.NeedsAttention()));
        if (RoutineActivityList.ItemsSource is not IEnumerable<DiagnosticsRoutine> previousRoutines || !previousRoutines.SequenceEqual(routines))
        {
            string? selected = (RoutineActivityList.SelectedItem as DiagnosticsRoutine)?.Id;
            RoutineActivityList.ItemsSource = routines;
            if (selected != null) RoutineActivityList.SelectedItem = routines.FirstOrDefault(r => r.Id == selected);
        }
        RoutineActivityGroup.Visibility = report.Routines is { Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        SetRows(AutomationRows,
        [
            new(_localization["Tray_AutomaticRoutines"], AutomationState(health.RoutineWork)),
            new(_localization["Diag_ProcessMonitor"], AppMessages.Translate(health.ProcessMonitorMode, _localization)),
            new(_localization["Diag_FallbackReason"], health.ProcessMonitorFallbackReason ?? _localization["Diag_NoneRecorded"]),
            new(_localization["Diag_RoutineWork"], health.RoutineWork is { } work ? _localization.FormatKey("Diag_RoutineQueue", work.ActiveTasks, work.DeferredOperations) : _localization["Tray_Unavailable"]),
            new(_localization["Diag_SessionMonitoring"], FormatRoutineSessionMonitoring(health.RoutineWork)),
            new(_localization["Diag_DebounceSlots"], health.RoutineWork is { } pending ? string.Join(", ", pending.DebounceSlots.DefaultIfEmpty(_localization["Diag_None"])) : _localization["Tray_Unavailable"]),
        ]);
        List<KeyValuePair<string, string>> audioRows = health.Audio is { } devices ?
        [
            new(_localization["Diag_OutputDefault"], AudioDefaultState(devices.OutputDefault)), new(_localization["Diag_InputDefault"], AudioDefaultState(devices.InputDefault)),
            new(_localization["Ui_OutputRoles"], Roles(devices.OutputRolesSplit)), new(_localization["Ui_InputRoles"], Roles(devices.InputRolesSplit)),
            new(_localization["Diag_CacheRefresh"], devices.RefreshPending ? _localization["Diag_Pending"] : _localization["Diag_NotPending"]),
            new(_localization["Diag_LastCachedAudioCheck"], When(devices.LastRefreshedUtc)),
            new(_localization["Diag_CachedSample"], devices.LastRefreshedUtc == null ? _localization["Diag_EndpointUnsampled"] : devices.Stale ? _localization["Diag_LastKnownValues"] : _localization["Diag_WithinCacheLifetime"]),
        ] : [new KeyValuePair<string, string>(_localization["Ui_AudioDefaults"], _localization["Tray_Unavailable"])];
        if (health.AudioWorker is { } worker)
            audioRows.AddRange(
            [
                new(_localization["Diag_AudioWorker"], !worker.Initialized ? _localization["Diag_NotStarted"] : !worker.Running ? _localization["Diag_Stopped"] : worker.ShuttingDown ? _localization["Diag_Stopping"] : worker.Busy ? _localization["Diag_Busy"] : _localization["Diag_Idle"]),
                new(_localization["Diag_QueuedEntries"], _localization.FormatKey("Diag_AudioQueue", worker.QueuedEntries, worker.QueueCapacity)),
                new(_localization["Diag_ActiveCall"], worker.ActiveOperationElapsedMs is { } elapsed ? _localization.FormatKey("Diag_Seconds", elapsed / 1000) : _localization["Diag_None"]),
                new(_localization["Diag_LastAudioCallCompleted"], When(worker.LastCompletedUtc)),
            ]);
        SetRows(AudioRows, audioRows);
        var settingsRows = new List<KeyValuePair<string, string>>
        {
            new(_localization["Diag_SettingsLastWritten"], report.SettingsLastWritten is { } written
                ? _localization.FormatClockText(written.ToString("g")) : _localization["Tray_Unavailable"]),
        };
        if (health.Settings is { } save)
            settingsRows.AddRange(
            [
                new(_localization["Diag_AutoSave"], save.AutoSaveEnabled ? _localization["Ui_Enabled"] : _localization["Ui_Disabled"]), new(_localization["Diag_SavePending"], save.SavePending ? _localization["Diag_Yes"] : _localization["Diag_No"]),
                new(_localization["Diag_Storage"], save.UsingFallback ? _localization["Diag_FallbackLocation"] : _localization["Diag_PrimaryLocation"]),
                new(_localization["Diag_LastSaveAttempt"], When(save.LastSaveAttemptUtc)), new(_localization["Diag_SaveResult"], Outcome(save.LastSaveSucceeded)),
                new(_localization["Diag_SaveError"], save.LastSaveError ?? _localization["Diag_NoneRecorded"]), new(_localization["Diag_SettingsRecovery"], save.RecoveryWarning ? _localization["Diag_LoadRecoveryWarningRecorded"] : _localization["Diag_NoWarningRecorded"]),
            ]);
        SetRows(SettingsRows, settingsRows);
        SetRows(LoggingRows, health.Logging is { } log ? new List<KeyValuePair<string, string>>
        {
            new(_localization["Diag_Level"], FormatLogLevel(log.Level)), new(_localization["Diag_SensitiveLogRedaction"], log.RedactionEnabled ? _localization["Ui_Enabled"] : _localization["Ui_Disabled"]),
            new(_localization["Diag_QueuedMessages"], log.QueuedMessages.ToString()), new(_localization["Diag_DroppedMessages"], health.DroppedLogMessages.ToString()),
            new(_localization["Diag_LastFileWrite"], When(log.LastWriteAttemptUtc)), new(_localization["Diag_FileWriteResult"], Outcome(log.LastWriteSucceeded)),
            new(_localization["Diag_FileWriteError"], log.LastWriteError ?? _localization["Diag_NoneRecorded"]),
            new(_localization["Diag_FailedWriteBatches"], log.FailedWriteBatches.ToString()),
            new(_localization["Diag_LogDirectoryError"], log.FileDirectoryError ?? _localization["Diag_NoneRecorded"]),
        } : [new KeyValuePair<string, string>(_localization["Diag_LoggingState"], _localization["Tray_Unavailable"])]);
        SetRows(RecoveryRows, health.Recovery is { } recovery ? new List<KeyValuePair<string, string>>
        {
            new(_localization["Diag_LastCompleted"], When(recovery.CompletedUtc)), new(_localization["Diag_Result"], recovery.Succeeded ? _localization["Diag_Succeeded"] : _localization["Diag_Incomplete"]),
            new(_localization["Diag_AudioCallbacks"], recovery.AudioRecovered switch { true => _localization["Diag_Recovered"], false => _localization["Diag_Incomplete"], _ => _localization["Diag_Unknown"] }),
            new(_localization["Diag_DeviceAndMuteRefresh"], recovery.DevicesRefreshed switch { true => _localization["Diag_Completed"], false => _localization["Diag_Incomplete"], _ => _localization["Diag_Unknown"] }),
            new(_localization["Diag_HotkeyAttempts"], recovery.HotkeyAttempts.ToString()), new(_localization["Diag_HotkeyFailures"], recovery.HotkeyFailedCount.ToString()),
        } : [new KeyValuePair<string, string>(_localization["Diag_Recovery"], _localization["Diag_NoCompletedRecoveryInThisSession"])]);
        if (!languageChanged)
        {
            _resourceComparisonBaseline = _previousResources;
            _previousResources = report.Process;
        }
        PopulateResources(report.Process);
        var entries = report.Operations ?? [];
        int issues = entries.Count(static entry => entry.Issue);
        SetTabTitle(ActivityTab, "Diag_Activity", issues);
        RecentHeading.Visibility = issues > 0 ? Visibility.Visible : Visibility.Collapsed;
        var recent = entries.Where(static entry => entry.Issue).Take(2);
        if (RecentIssues.ItemsSource is not IEnumerable<DiagnosticsOperation> previousIssues || !previousIssues.SequenceEqual(recent))
            RecentIssues.ItemsSource = recent.ToArray();
        if (languageChanged) return;
        _lastReport = report;
        if (report.Operations == null) Report.Text = report.History;
        ApplyHistoryFilter();
        CopyDiagnosticsButton.IsEnabled = true;
        SetStatus(userInitiated ? new("Diag_SnapshotRefreshed", health.CapturedUtc.ToLocalTime()) : new("Diag_RedactedSnapshot"));

        string Roles(bool? split) => split == true ? _localization["Diag_DifferentDefaultsCanBeIntentional"] : split == false ? _localization["Diag_SameDefaultAcrossRoles"] : _localization["Diag_NoCompleteRoleSample"];
        string When(DateTimeOffset? time) => time is { } value
            ? _localization.FormatClockText(value.ToLocalTime().ToString("G")) : _localization["Diag_NotRecordedInThisSession"];
        string Outcome(bool? result) => result == true ? _localization["Diag_Succeeded"] : result == false ? _localization["Diag_Failed"] : _localization["Diag_NotRecorded"];
    }

    private string AutomationState(RoutineWorkSnapshot? routines) => routines == null ? _localization["Tray_Unavailable"]
        : routines.AutomaticPaused ? routines.AutomaticResumeUtc is { } time ? _localization.FormatKey("Diag_PauseUntil", time.ToLocalTime()) : _localization["Diag_PausedUntilResumed"]
        : routines.HasAutomaticRoutines == false ? _localization["Diag_NoneConfigured"] : routines.HasAutomaticRoutines == true ? _localization["Diag_Active"] : _localization["Diag_NotPaused"];

    private void PopulateResources(RuntimeProcessSnapshot? process)
    {
        SetRows(ProcessRows, process is { } current ? new List<KeyValuePair<string, string>>
        {
            new(_localization["Diag_Uptime"], current.Uptime is { } uptime ? uptime.ToString(@"d\.hh\:mm\:ss") : _localization["Tray_Unavailable"]),
            new(_localization["Diag_PrivateMemory"], Memory(current.PrivateBytes)), new(_localization["Diag_ManagedHeap"], Memory(current.ManagedBytes)), new(_localization["Diag_WorkingSet"], Memory(current.WorkingSetBytes)),
            new(_localization["Diag_Handles"], current.Handles.ToString()), new(_localization["Diag_Threads"], current.Threads.ToString()), new(_localization["Diag_ProcessID"], current.ProcessId.ToString()),
            new(_localization["Diag_Architecture"], current.Architecture), new(_localization["Diag_AllocatedSinceStart"], Memory(current.AllocatedBytes)),
            new(_localization["Diag_GCCollections"], _localization.FormatKey("Diag_GC", current.Gen0Collections, current.Gen1Collections, current.Gen2Collections)),
        } : [new KeyValuePair<string, string>(_localization["Diag_ProcessCounters"], _localization["Tray_Unavailable"])]);
        ResourceComparison.Text = process is { } next && _resourceComparisonBaseline is { } previous && next.ProcessId == previous.ProcessId
            ? _localization.FormatKey("Diag_ResourcesDelta", (next.PrivateBytes - previous.PrivateBytes) / 1048576d, (next.ManagedBytes - previous.ManagedBytes) / 1048576d, next.Handles - previous.Handles)
            : _localization["Diag_RefreshToCompareMemoryAndHandlesWith"];
        static string Memory(long bytes) => $"{bytes / 1048576d:N1} MiB";
    }

    private void HistorySearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        if (!_closed && _lastReport != null) ApplyHistoryFilter();
    }

    private void ClearHistorySearch_Click(object sender, RoutedEventArgs e)
    {
        ActivitySearch.Clear();
        ActivitySearch.Focus();
    }

    private void HistoryFilter_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_closed && _lastReport != null) ApplyHistoryFilter();
    }

    private void ApplyHistoryFilter()
    {
        var entries = _lastReport?.Operations ?? [];
        OperationsHint.Visibility = entries.Count > 0 && ActivitySplit.ActualWidth >= 550 ? Visibility.Visible : Visibility.Collapsed;
        HistoryFilter.Visibility = entries.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        string query = ActivitySearch.Text.Trim();
        bool Contains(string value) => _localization.ContainsForSearch(value, query);
        bool Matches(DiagnosticsOperation entry) => (HistoryFilter.SelectedIndex switch
        {
            1 => entry.Issue,
            2 => entry.IsRoutine,
            3 => entry.IsDeviceSwitch,
            4 => !entry.IsRoutine && !entry.IsDeviceSwitch,
            _ => true,
        }) && (query.Length == 0 || Contains(entry.HeadingPresentation(_localization))
            || Contains(entry.ContextPresentation(_localization)) || Contains(entry.Details) || Contains(entry.LocalTime));

        IReadOnlyList<DiagnosticsOperation> visible = HistoryFilter.SelectedIndex == 0 && query.Length == 0
            ? entries : [.. entries.Where(Matches)];
        if (OperationsList.ItemsSource is not IEnumerable<DiagnosticsOperation> previous || !previous.SequenceEqual(visible))
        {
            string? selectedId = (OperationsList.SelectedItem as DiagnosticsOperation)?.Id;
            // Replacing ItemsSource clears selection synchronously. Updating details in that gap
            // would reset the user's text selection and scroll offset even if the same operation survives.
            _updatingOperations = true;
            try
            {
                OperationsList.ItemsSource = visible;
                if (visible.Count > 0)
                    OperationsList.SelectedItem = visible.FirstOrDefault(operation => operation.Id == selectedId) ?? visible[0];
            }
            finally { _updatingOperations = false; }
            if (selectedId != null && OperationsList.SelectedItem != null) OperationsList.ScrollIntoView(OperationsList.SelectedItem);
        }
        OperationsList.Visibility = visible.Count > 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyOperations.Visibility = visible.Count == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyOperations.Text = _localization[entries.Count == 0 ? "Diag_NoOperationsRecordedThisSession"
            : query.Length > 0 ? "Settings_FindNoMatches" : HistoryFilter.SelectedIndex switch
            {
                1 => "Diag_NoIssuesInTheLatestOperations",
                2 => "Diag_NoRoutineOperations",
                _ => "Settings_FindNoMatches",
            }];
        UpdateSelectedOperation();
    }

    private void OperationsList_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (!_closed && !_updatingOperations && CopyOperationButton != null) UpdateSelectedOperation();
    }

    private void OperationsList_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || OperationsList.SelectedItem is not DiagnosticsOperation) return;
        e.Handled = true;
        OpenSelectedOperationDetails();
    }

    private void OperationsList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject origin
            || ItemsControl.ContainerFromElement(OperationsList, origin) is not ListBoxItem
            || OperationsList.SelectedItem is not DiagnosticsOperation) return;
        e.Handled = true;
        OpenSelectedOperationDetails();
    }

    private void OpenSelectedOperationDetails()
    {
        Report.Focus();
        Report.BringIntoView(new Rect(0, 0, 1, 24));
    }

    private void UpdateSelectedOperation()
    {
        bool hasSelection = OperationsList.SelectedItem is DiagnosticsOperation;
        CopyOperationButton.IsEnabled = hasSelection;
        OperationDetails.Visibility = hasSelection ? Visibility.Visible : Visibility.Collapsed;
        OperationAdvice.Content = (OperationsList.SelectedItem as DiagnosticsOperation)?.Advice;
        OperationAdvice.Visibility = OperationAdvice.Content == null ? Visibility.Collapsed : Visibility.Visible;
        ReviewUndo.Visibility = OperationsList.SelectedItem is DiagnosticsOperation selected && CanReviewUndo?.Invoke(selected.Id) == true
            ? Visibility.Visible : Visibility.Collapsed;
        ReviewOperation.Visibility = OperationsList.SelectedItem is DiagnosticsOperation { RoutineId.Length: > 0 }
            ? Visibility.Visible : Visibility.Collapsed;
        if (!_closed && OperationsList.SelectedItem is DiagnosticsOperation operation)
        {
            if (Report.Text == operation.Details) return;
            Report.Text = operation.Details;
            OperationDetails.ScrollToTop();
        }
        else if (!_closed && _lastReport?.Operations != null) Report.Text = _localization["Diag_SelectAnOperationToInspectItsRedacted"];
    }

    private void CopyOperation_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || _lifetime.IsCancellationRequested || OperationsList.SelectedItem is not DiagnosticsOperation operation) return;
        try
        {
            _copyText("AudioPilot operation (redacted)" + Environment.NewLine + operation.Details);
            SetStatus(new("Diag_RedactedOperationCopiedReviewBeforeSharing"));
        }
        catch (Exception ex)
        {
            Logger.Instance.Warning("DiagnosticsWindow", "diagnostics-operation-copy-failed", nameof(CopyOperation_Click), ex);
            SetStatus(new("Diag_TheOperationCouldNotBeCopiedTry"));
        }
    }

    private void ReviewRoutine_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || _lifetime.IsCancellationRequested || sender is not FrameworkElement { DataContext: DiagnosticsRoutine routine }) return;
        ReviewTarget(new(2, RoutineId: routine.Id));
    }

    private void ReviewSetting_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || _lifetime.IsCancellationRequested || sender is not FrameworkElement { DataContext: DiagnosticAdvice { Target: { } target } }) return;
        ReviewTarget(target);
    }

    private void ReviewTarget(DiagnosticReviewTarget target)
    {
        if (_closed || _lifetime.IsCancellationRequested) return;
        if (_reviewSetting == null) { SetStatus(new("Diag_OpenAudioPilotSMainWindowToReview")); return; }
        try { _reviewSetting(target); Close(); }
        catch (Exception ex)
        {
            Logger.Instance.Warning("DiagnosticsWindow", "diagnostics-review-setting-failed", nameof(ReviewSetting_Click), ex);
            if (!_closed) SetStatus(new("Diag_TheSettingCouldNotBeOpenedTry"));
        }
    }
}
