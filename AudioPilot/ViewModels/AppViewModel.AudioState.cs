using System.Windows;
using AudioPilot.Cli;
using AudioPilot.Coordinators;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Services.Routines;

namespace AudioPilot.ViewModels;

internal enum AudioUndoResult { Applied, Blocked, Superseded, MuteChanged, Incomplete }

internal sealed record AudioStateRoutine(string Name, string[] Triggers, bool Restore, RoutineOwnedLevel[] Levels, RoutineOwnedRoute[] Routes);
internal sealed record AudioStateSnapshot(bool Deafen, bool OutputMuted, bool InputMuted, bool MicrophoneHold,
    AudioStateRoutine[] Routines, ScopeMute? OutputScope = null, ScopeMute? InputScope = null, bool DeafenPartial = false);

public partial class AppViewModel
{
    private AudioStateSnapshot CaptureAudioState(uint? pid, LocalizationService language, bool redact = false, bool includeSpeech = false)
    {
        List<AudioStateRoutine> routines = [];
        foreach (var group in _routineRuntime.Lifetime.Sessions.Where(s => includeSpeech || s.ActiveTrigger?.Speech == null)
            .GroupBy(static s => s.RoutineId, StringComparer.OrdinalIgnoreCase))
        {
            var first = group.First();
            List<RoutineOwnedLevel> owned = [];
            foreach (var restoration in group.Select(static s => s.RestoreSnapshot?.AudioRestoration).Distinct())
                restoration?.CopyOwnedLevels(owned);
            List<RoutineOwnedRoute> routes = [];
            foreach (var session in group.Where(static s => s.RoutingLease != null)
                .DistinctBy(static s => (s.ActivationSequence, s.RoutingLease!.LeaseKey)))
                _routineRuntime.Lifetime.DescribeRouting(session, pid, routes, owned);
            if (pid.HasValue)
            {
                owned.RemoveAll(level => level.ProcessId != pid);
                if (owned.Count == 0 && routes.Count == 0) continue;
            }
            if (redact)
                for (int i = 0; i < routes.Count; i++) routes[i] = routes[i] with { DeviceName = "<redacted>" };
            string[] triggers = redact ? [] : [.. group.Select(s => s.ActiveTrigger?.FormatAutomaticSummary(language, true))
                .OfType<string>().Distinct(StringComparer.CurrentCultureIgnoreCase)];
            routines.Add(new(redact ? "<redacted>" : first.RoutineName, triggers,
                first.RestorePreviousAudioOnDeactivate, [.. owned], [.. routes]));
        }
        return new(Deafen, OutputMuteState == ScopeMute.Muted, InputMuteState == ScopeMute.Muted,
            IsMicrophoneHoldControlling?.Invoke() == true, [.. routines],
            OutputMuteState, InputMuteState, DeafenPartial);
    }

    internal CliExecutionResult ExplainAudioFromCli(uint? pid, bool jsonOutput, bool redactOutput)
    {
        var state = CaptureAudioState(pid, LocalizationService.English, redactOutput);
        static decimal? Percent(float? value) => value.HasValue ? Math.Round((decimal)value.Value * 100m, 2) : null;
        if (jsonOutput)
        {
            return new(0, CliOutputFormatter.SerializeCliJson(new
            {
                state.Deafen,
                state.OutputMuted,
                state.InputMuted,
                state.MicrophoneHold,
                state.DeafenPartial,
                OutputMuteState = new MuteObservation(null, OutputMuteState).Label,
                InputMuteState = new MuteObservation(null, InputMuteState).Label,
                Routines = state.Routines.Select(r => new
                {
                    r.Name,
                    r.Triggers,
                    r.Restore,
                    Routes = r.Routes.Select(route => new
                    {
                        Pid = redactOutput ? (uint?)null : route.ProcessId,
                        route.Playback,
                        route.DeviceName,
                    }),
                    Levels = r.Levels.Select(l => new
                    {
                        Pid = redactOutput ? (uint?)null : l.ProcessId,
                        Before = Percent(l.Before),
                        Applied = Percent(l.Applied),
                        l.PreviousMute,
                        l.AppliedMute,
                        l.Reduction,
                    }),
                }),
            }));
        }
        var rows = AudioStatePresentation.Describe(state, LocalizationService.English,
            id => redactOutput ? "<redacted>" : $"PID {id}");
        return new(0, string.Join(Environment.NewLine, rows.Select(row => row.Title + Environment.NewLine + row.Detail)));
    }

    internal void ShowAudioState(Window? owner, AudioSessionItem? item = null, bool changes = false, string? operation = null, bool checkRouting = false)
    {
        if (_isCleaningUp || IsRuntimeShutdownRequested) return;
        Dictionary<uint, string> labels = [];
        static string? FindLabel(MixerViewModel? mixer, uint pid) => mixer is { HasParkedRows: false }
            ? mixer.Sessions.FirstOrDefault(row => row.ProcessId == pid)?.DisplayName : null;
        string ProcessLabel(uint pid)
        {
            if (labels.TryGetValue(pid, out var name)) return name;
            return labels[pid] = item?.ProcessId == pid ? item.DisplayName :
                FindLabel(_mixer, pid) ?? FindLabel(_inputMixer, pid) ?? $"PID {pid}";
        }
        string EndpointLabel(string id) => _outputDevices.Concat(_inputDevices)
            .FirstOrDefault(device => string.Equals(device.Id, id, StringComparison.OrdinalIgnoreCase))?.Name ?? Localization["RoutinePreview_Unknown"];
        AudioStateSnapshot Capture()
        {
            labels.Clear();
            return CaptureAudioState(item?.IsApplication == true ? item.ProcessId : null, Localization, includeSpeech: true);
        }
        AudioEdit[] History()
        {
            labels.Clear();
            var entries = _audio.RecentChanges.Snapshot(latestOnly: true);
            if (item == null) return entries;
            if (item.IsApplication && item.ProcessId is uint pid) return [.. entries.Where(edit => edit.Includes(pid))];
            return [.. entries.Where(edit => item.IsInputEndpoint ? !edit.Playback :
                item.IsOutputEndpoint && edit.Playback && edit.Kind is AudioEditKind.Device or AudioEditKind.OutputVolume or AudioEditKind.OutputMute)];
        }
        var window = new AudioStateWindow(Localization, Capture, History,
            ProcessLabel, UndoAudioEditAsync, item, changes, operation, EndpointLabel,
            new(_audio.ListRoutingProcessesAsync, _audio.CheckApplicationRoutingAsync, ApplyReviewedRouteAsync, _audio.CheckDeviceRoutingAsync,
                VoicemeeterNative.IsRegistered() ? (devices, token) =>
                    VoicemeeterInspection.ReadAsync(devices is { Output: true } ? (_, _) => Task.FromResult(devices)
                        : _audio.CheckDeviceRoutingAsync, token) : null), checkRouting);
        DialogWindowHelper.ShowOwnedDialog(window, owner);
    }

    private Task<ApplicationRoutingChange> ApplyReviewedRouteAsync(ApplicationRoutingCheck report, string? deviceId, CancellationToken token) =>
        RunManualApplicationRoutingAsync(report.Process.Id, report.Output, () =>
            _audio.ChangeApplicationRoutingAsync(report.Process.Id, report.Output, report.Process.Started, deviceId, report, token), token);

    private async Task<AudioUndoResult> UndoAudioEditAsync(AudioEdit edit)
    {
        bool Permitted() => !_isCleaningUp && !IsRuntimeShutdownRequested && !IsResettingSettings &&
            !IsUpdatePreparationBlocked && Volatile.Read(ref _quickPanelsSystemSuspended) == 0 &&
            !AudioTesting.IsAudioTestActive && !Deafen && (edit.Playback || (!MuteInput && IsMicrophoneHoldControlling?.Invoke() != true));
        try
        {
            if (!Permitted()) return AudioUndoResult.Blocked;
            if (!_audio.RecentChanges.IsCurrent(edit)) return AudioUndoResult.Superseded;
            bool changed;
            if (edit.Kind == AudioEditKind.Route)
            {
                var result = await RunManualApplicationRoutingAsync(edit.ProcessId, true,
                    () => _audio.UndoRouteAsync(edit, Permitted, ShutdownToken), ShutdownToken);
                changed = result.Result != ProcessAudioRoutingResult.Failed;
            }
            else
            {
                changed = await _routineRuntime.Lifetime.ApplyRoutingAsync(Permitted,
                    () => _audio.UndoAsync(edit, Permitted, ShutdownToken), ShutdownToken);
            }
            if (!_isCleaningUp && edit.Kind == AudioEditKind.OutputMute)
                await UpdateMuteFlagsFromSystem("undo-output-mute");
            if (!_isCleaningUp) await RefreshVisibleMixerAsync(MixerRefreshTarget.Both, true);
            if (changed) return AudioUndoResult.Applied;
            if (!Permitted()) return AudioUndoResult.Blocked;
            return edit.Mutes != null ? AudioUndoResult.MuteChanged : AudioUndoResult.Incomplete;
        }
        catch (Exception ex)
        {
            _logger.Warning("AudioUndo", () => $"undo-incomplete | kind={edit.Kind} error={ex.GetType().Name}");
            return AudioUndoResult.Incomplete;
        }
    }
}
