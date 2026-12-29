using System.Windows.Threading;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Services.Routines;

namespace AudioPilot.ViewModels;

public partial class AppViewModel
{
    private volatile bool _routineHistoryExpanded;

    public bool RoutineHistoryExpanded
    {
        get => _routineHistoryExpanded;
        set
        {
            if (_routineHistoryExpanded == value) return;
            _routineHistoryExpanded = value;
            OnPropertyChanged(nameof(RoutineHistoryExpanded));
            OnPropertyChanged(nameof(SelectedRoutineHistory));
        }
    }

    public Func<LocalizationService, string> SelectedRoutineHistory
    {
        get
        {
            if (!_routineHistoryExpanded || SelectedRoutine is not { } routine) return static _ => string.Empty;
            return GetRoutineHistory(routine.Id);
        }
    }

    internal event Action<string>? RoutineHistoryChanged;

    internal Func<LocalizationService, string> GetRoutineHistory(string id)
    {
        var entries = _executionHistory.Value.GetEntries(10, ExecutionHistoryKind.Routine, id);
        if (entries.Count == 0) return static loc => loc["History_Empty"];
        var timeFormat = Platform.WindowsTimeFormatPreference.GetCurrentLongTimePattern("HH:mm:ss");
        return localization => string.Join("\n\n", entries.Select(entry =>
            $"{localization.FormatClockText(entry.TimestampUtc.ToLocalTime().ToString(timeFormat))}  ·  {RoutineHistoryText.Describe(entry, localization)}"));
    }

    private void RefreshRoutineHistory(string? id)
    {
        if ((!_routineHistoryExpanded && RoutineHistoryChanged == null) || id == null || AppDispatcherHelper.IsDispatcherUnavailable(_dispatcher)) return;
        _ = _dispatcher.InvokeAsync(() =>
        {
            if (_isCleaningUp) return;
            RoutineHistoryChanged?.Invoke(id);
            if (_routineHistoryExpanded && string.Equals(id, SelectedRoutine?.Id, StringComparison.OrdinalIgnoreCase))
                OnPropertyChanged(nameof(SelectedRoutineHistory));
        }, DispatcherPriority.Background);
    }

    private void RecordRoutineStage(AudioRoutine routine, string source, string action, string summary, bool skipped = false)
    {
        if (routine.Speech != null && source == "application-playback") return;
        RecordExecutionHistory(new($"{action}:{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ExecutionHistoryKind.Routine,
            source, action, !skipped, skipped, summary, RoutineId: routine.Id, RoutineName: routine.Name, DiagCode: action,
            Details: new Dictionary<string, string>
            {
                ["trigger"] = routine.TriggerKind.ToString(),
                ["delaySeconds"] = routine.TriggerDelaySeconds.ToString(System.Globalization.CultureInfo.InvariantCulture),
            }));
    }

    private RoutineExecutionResult RecordExpiredTrigger(AudioRoutine routine, string source)
    {
        RecordRoutineStage(routine, source, "routine-trigger-ended", "The trigger was no longer active when execution started.", skipped: true);
        return BuildSkippedRoutineExecutionResult();
    }

    private void RecordRoutineRelease(RoutineStatefulSession session, bool system, RoutineRestoreReport? report)
    {
        if (session.ActiveTrigger?.Speech == null) RecordExecutionHistory(CreateRoutineReleaseEntry(session, system, report));
    }

    internal static ExecutionHistoryEntry CreateRoutineReleaseEntry(RoutineStatefulSession session, bool system, RoutineRestoreReport? report)
    {
        var (code, message) = report switch
        {
            null when session.RestorePreviousAudioOnDeactivate => ("routine-still-active", "Another trigger is keeping the routine active."),
            null => ("routine-ended", "Routine ended with restoration disabled."),
            { Failed: > 0 } => ("routine-restore-failed", "Some restoration steps failed."),
            { Changed: > 0 } => ("routine-restore-changed", "Newer audio changes were left untouched."),
            { Unavailable: > 0 } => ("routine-restore-unavailable", "Unavailable devices or unidentifiable audio sessions were skipped."),
            { Superseded: > 0 } => ("routine-restore-superseded", "Newer actions took control of some audio settings."),
            _ when !system => ("routine-restore-owned", "Only owned changes were eligible for restoration."),
            _ => ("routine-restore-complete", "The restoration pass finished."),
        };
        return new($"routine-end:{Guid.NewGuid():N}", DateTimeOffset.UtcNow, ExecutionHistoryKind.Routine,
            "deactivation", "routine-end", report == null || report.Failed == 0, false, message,
            RoutineId: session.RoutineId, RoutineName: session.RoutineName, DiagCode: code,
            Details: new Dictionary<string, string>
            {
                ["trigger"] = session.TriggerKind.ToString(),
                ["restoreSystem"] = system.ToString(),
                ["restoreOwned"] = (report != null).ToString(),
                ["changedSinceApply"] = (report?.Changed ?? 0).ToString(),
                ["unavailable"] = (report?.Unavailable ?? 0).ToString(),
                ["superseded"] = (report?.Superseded ?? 0).ToString(),
                ["failed"] = (report?.Failed ?? 0).ToString(),
            });
    }
}

internal static class RoutineHistoryText
{
    internal static string? Stage(string? code, string? delaySeconds, LocalizationService text) => code switch
    {
        "routine-audio-applied" => text["History_AudioApplied"],
        "routine-audio-ended" => text["History_AudioEnded"],
        "routine-audio-overridden" => text["History_AudioOverridden"],
        "routine-delay" => text.FormatKey("History_Delay", delaySeconds ?? "0"),
        "routine-cancelled" => text["History_Cancelled"],
        "routine-joined" => text["History_Joined"],
        "routine-trigger-ended" => text["History_Expired"],
        "routine-still-active" => text["History_StillActive"],
        "routine-ended" => text["History_Ended"],
        "routine-restore-failed" => text["History_RestoreFailed"],
        "routine-restore-changed" => text["History_Changed"],
        "routine-restore-unavailable" => text["History_Unavailable"],
        "routine-restore-superseded" => text["History_Superseded"],
        "routine-restore-owned" => text["History_Owned"],
        "routine-restore-complete" => text["History_Complete"],
        "routine-run-partial" => text["History_Partial"],
        _ => null,
    };

    internal static string Describe(ExecutionHistoryEntry entry, LocalizationService text)
    {
        string outcome = Stage(entry.DiagCode, entry.Details?.GetValueOrDefault("delaySeconds"), text) ?? entry switch
        {
            _ when entry.Success && entry.AwaitingAppCompletion == true => text["Message_WaitingForAppAudio"],
            _ when entry.Skipped => text["Routine_Skipped"],
            _ => text[entry.Success ? "Diag_Succeeded" : "Diag_Failed"],
        };
        if (entry.Action is "routine-end" or "routine-app-audio") return outcome;
        string source = entry.Source switch
        {
            "steam-big-picture" => "Steam Big Picture",
            "Scheduled trigger" or "schedule-range" => text["RoutineChoice_Scheduled"],
            "obs-studio" => text["Obs_Studio"],
            "device-activity" => text["RoutineChoice_DeviceActivity"],
            "power-plugged-in" => text["Routine_WhenPluggedIn"],
            "power-battery" => text["Routine_WhenOnBattery"],
            "system-event" => entry.Details?.GetValueOrDefault("trigger") switch
            {
                nameof(RoutineTriggerKind.SessionLock) => text["Routine_WindowsLock"],
                nameof(RoutineTriggerKind.SessionUnlock) => text["Routine_WindowsUnlock"],
                nameof(RoutineTriggerKind.SystemResume) => text["Routine_SystemResume"],
                nameof(RoutineTriggerKind.DeviceChange) => text["Routine_DeviceChange"],
                nameof(RoutineTriggerKind.AudioPilotStartup) => text["Routine_AudioPilotStartup"],
                _ => text["History_SystemEvent"],
            },
            "manual" => text["RoutineChoice_Manual"],
            "hotkey" => text["Ui_Hotkey"],
            "tray" => text["History_Tray"],
            "cli" => "CLI",
            "website-audio" => text["Routine_WebsiteActive"],
            "application-recording" => text["RoutineChoice_CaptureActive"],
            "application-playback" => text["RoutineChoice_PlaybackActive"],
            "application-launch" => text["RoutineChoice_WhenApplicationLaunches"],
            "application-focus" => text["RoutineChoice_WhenApplicationWindowIsFocused"],
            "application-exit" => text["RoutineChoice_WhenApplicationExits"],
            "device-change" or "device-availability" or "device-default" => text["Routine_DeviceChange"],
            "network-connect-trigger" => text["RoutineChoice_ConnectToSpecificNetwork"],
            "network-disconnect-trigger" => text["RoutineChoice_DisconnectFromNetwork"],
            _ => AppMessages.Translate(entry.Source.Replace('-', ' '), text),
        };
        string description = $"{source} · {outcome}";
        if (!string.IsNullOrWhiteSpace(entry.Reason) && (!entry.Success || entry.AwaitingAppCompletion != true))
            description += "\n" + AppMessages.Translate(entry.Reason, text);
        if (entry.Action != "routine-run" || entry.Skipped || (entry.Success && entry.AwaitingAppCompletion == true)) return description;

        // Only display recorded results. The selected routine may have been edited since this run.
        List<string> applied = [];
        List<string> failed = [];
        Add(entry.OutputSucceeded, "RoutinePreview_Output", entry.OutputDeviceName);
        Add(entry.InputSucceeded, "RoutinePreview_Input", entry.InputDeviceName);
        Add(Result("communicationsOutputSucceeded"), "RoutinePreview_CommsOutput");
        Add(Result("communicationsInputSucceeded"), "RoutinePreview_CommsInput");
        Add(Result("outputVolumeSucceeded"), "RoutinePreview_OutputVolume");
        Add(Result("inputVolumeSucceeded"), "RoutinePreview_InputVolume");
        Add(Result("outputMuteSucceeded"), "RoutinePreview_OutputMute");
        Add(Result("inputMuteSucceeded"), "RoutinePreview_InputMute");
        Add(Result("inputMonitoringSucceeded"), "RoutinePreview_Monitor");
        Add(Result("appAudioSucceeded"), "RoutinePreview_App");
        if (failed.Count > 0) description += $"\n{text["Diag_Failed"]} · {string.Join(", ", failed)}";
        if (applied.Count > 0) description += $"\n{text["History_Applied"]} · {string.Join(", ", applied)}";
        return description;

        bool? Result(string key) => bool.TryParse(entry.Details?.GetValueOrDefault(key), out var value) ? value : null;

        void Add(bool? result, string label, string? device = null)
        {
            if (!result.HasValue) return;
            string name = text[label];
            if (!string.IsNullOrWhiteSpace(device)) name += $" ({device})";
            (result.Value ? applied : failed).Add(name);
        }
    }
}
