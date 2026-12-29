using System.Globalization;
using System.Windows;
using AudioPilot.Cli;

namespace AudioPilot.ViewModels;

public partial class AppViewModel
{
    internal async Task<CliExecutionResult> ApplyCreatorFromCliAsync(CliCommand command, CancellationToken token)
    {
        CliExecutionResult Error(int exit, string code, string message) =>
            new(exit, command.JsonOutput ? CliOutputFormatter.SerializeCliErrorJson(exit, code, message) : message);
        if (!CliCommand.ValidCreatorRequest(command.Action, command.Key, command.Value))
            return Error(2, "invalid-request", "Invalid controller command.");
        bool Ready() => !token.IsCancellationRequested && !IsRuntimeShutdownRequested && !_isCleaningUp && !IsUpdateAdmissionBlocked;
        if (!Ready()) return Error(3, "busy", "AudioPilot is busy.");
        if (command.Action == CliAction.OpenPanel)
        {
            switch (command.Key)
            {
                case "picker": ShowQuickDevicePicker(); break;
                case "mixer": ShowQuickMixer(); break;
                case "mix": await ShowMixBalanceAsync(); break;
                case "routing":
                    _ = _dispatcher.InvokeAsync(() =>
                    {
                        if (!IsRuntimeShutdownRequested && !_isCleaningUp)
                            ShowAudioState(Application.Current?.MainWindow, checkRouting: true);
                    });
                    break;
                default:
                    bool opened = await ShowWindowAsync(command.Key == "settings" ? MainWindowOpenTarget.Settings :
                        MainWindowOpenTarget.Routines, cancellationToken: token);
                    return new(opened ? 0 : 3);
            }
            return new(0);
        }
        if (command.Action is CliAction.TargetAdjust or CliAction.TargetMute)
        {
            decimal? delta = CliGroupOperation.TryDelta(command.Value, out var change) ? change : null;
            bool? force = command.Value switch { "on" => true, "off" => false, _ => null };
            bool input = CliCommand.IsInputTarget(command.Key);
            if (input || CliCommand.IsOutputTarget(command.Key))
            {
                var applied = await ComThreadingHelper.RunOnCoreAudioThreadAsync(() =>
                    delta.HasValue ? _audioCommandCoordinator.AdjustEndpoint(!input, delta.Value, Ready)
                        : _audioCommandCoordinator.MuteEndpoint(!input, force, Ready), token);
                if (applied is not { } endpoint) return Error(5, "target-unavailable",
                    input ? "Could not adjust the main input." : "Could not adjust the main output.");
                return new(0, command.JsonOutput ? CliOutputFormatter.SerializeCliJson(new { Code = "applied", endpoint.Percent, endpoint.Muted }) : "applied");
            }
            var result = string.Equals(command.Key, "foreground", StringComparison.OrdinalIgnoreCase)
                ? await ForegroundAudio.ApplyAsync(ForegroundAudioControlService.CaptureTarget(), delta, Ready, force, token)
                : await ForegroundAudio.ApplySpecificAppAsync(command.Key!, DateTime.UtcNow.Ticks, delta, Ready, token, force);
            if (result.Code != "applied") return Error(5, "target-" + result.Code, "Playback target unavailable or partially adjusted.");
            return new(0, command.JsonOutput ? CliOutputFormatter.SerializeCliJson(new { result.Code, result.Changed, result.Muted }) : result.Code);
        }
        if (command.Action != CliAction.MixGet)
        {
            int value = command.Value == null ? 0 : int.Parse(command.Value, CultureInfo.InvariantCulture);
            var code = await ApplyBalanceAsync(value, command.Action == CliAction.MixAdjust, token);
            if (code != "applied") return Error(5, "mix-" + code, "Check Mix balance and active playback.");
        }
        var offset = MixOffset;
        return new(0, command.JsonOutput ? CliOutputFormatter.SerializeCliJson(new { Offset = offset ?? 0, Configured = offset.HasValue })
            : offset?.ToString(CultureInfo.InvariantCulture) ?? "unconfigured");
    }
}
