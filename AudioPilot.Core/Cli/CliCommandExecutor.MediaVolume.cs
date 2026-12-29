using System.Globalization;
using AudioPilot.Models;

namespace AudioPilot.Cli
{
    public static partial class CliCommandExecutor
    {
        private static async Task<CliExecutionResult> ExecuteMediaCommandAsync(CliCommand command, ICliCommandRuntime runtime)
        {
            if (command.Action is CliAction.MediaCycle or CliAction.MediaUnpin)
            {
                bool clear = command.Action == CliAction.MediaUnpin;
                if (!await runtime.ChangePlayerPinAsync(clear))
                    return BuildErrorResult(3, "media-pin-unavailable", "A running AudioPilot instance and an available target are required.", command.JsonOutput);
                return command.JsonOutput
                    ? new CliExecutionResult(0, CliOutputFormatter.SerializeCliJson(new { Action = clear ? "unpin" : "cycle" }))
                    : new CliExecutionResult(0);
            }

            if (command.Action is CliAction.MediaPlay or CliAction.MediaPause)
            {
                MediaPlaybackResult result = await runtime.MediaSetPlayingAsync(command.Action == CliAction.MediaPlay);
                return new CliExecutionResult(result.Success ? 0 : 1,
                    command.JsonOutput
                        ? (result.Success ? CliOutputFormatter.SerializeCliJson(result) : CliOutputFormatter.SerializeCliErrorJson(result, 1, result.Code, result.Message))
                        : result.Message);
            }

            if (command.Action == CliAction.MediaSeekStep)
            {
                SeekStepOperation? operation = command.Key switch
                {
                    "step" => SeekStepOperation.Current,
                    "cycle" => SeekStepOperation.Cycle,
                    "reset" => SeekStepOperation.Reset,
                    _ => null,
                };
                if (operation == null)
                    return BuildErrorResult(2, "invalid-seek-step-command", "Use media seek step, cycle or reset.", command.JsonOutput);
                if (await runtime.GetSeekStepAsync(operation.Value) is not decimal step)
                    return BuildErrorResult(3, "seek-step-unavailable", "Start AudioPilot to use session seek steps.", command.JsonOutput);
                return new CliExecutionResult(0, command.JsonOutput
                    ? CliOutputFormatter.SerializeCliJson(new { SeekStepSeconds = step })
                    : MediaSeekStep.Format(step));
            }

            if (command.Action == CliAction.MediaSeek)
            {
                decimal? seconds = null;
                if (command.Value != null)
                {
                    if (!MediaSeekStep.TryParse(command.Value, out decimal parsed))
                    {
                        return BuildErrorResult(2, "media-seek-invalid-step", MediaSeekStep.InputHelp, command.JsonOutput);
                    }

                    seconds = parsed;
                }

                MediaSeekResult result = await runtime.MediaSeekAsync(command.Reverse, seconds);
                return new CliExecutionResult(result.Success ? 0 : 1, CliOutputFormatter.FormatMediaSeek(result, command.JsonOutput));
            }

            if (command.Action == CliAction.MediaStatus)
            {
                try { return new CliExecutionResult(0, await runtime.GetMediaStatusAsync(command.JsonOutput, command.RedactOutput)); }
                catch (MediaSnapshotUnavailableException ex)
                {
                    return BuildErrorResult(3, "media-status-unavailable", ex.Message, command.JsonOutput);
                }
            }

            return command.Action switch
            {
                CliAction.MediaPlayPause => ExecuteNoOutput(runtime.MediaPlayPause),
                CliAction.MediaNextTrack => ExecuteNoOutput(runtime.MediaNextTrack),
                CliAction.MediaPreviousTrack => ExecuteNoOutput(runtime.MediaPreviousTrack),
                _ => BuildErrorResult(2, "unsupported-media-command", "Unsupported media command.", command.JsonOutput),
            };
        }

        private static async Task<CliExecutionResult> ExecuteMediaAndVolumeCommandAsync(CliCommand command, ICliCommandRuntime runtime)
        {
            if (command.Action is CliAction.SwitchOutputToDevice or CliAction.SwitchInputToDevice)
            {
                return await runtime.SwitchToDeviceAsync(command);
            }

            if (command.Action is CliAction.SwitchOutput or CliAction.SwitchInput)
            {
                return await ExecuteSwitchAsync(command, runtime, output: command.Action == CliAction.SwitchOutput);
            }

            return command.Action switch
            {
                CliAction.MuteInputToggle => ExecuteMuteCommand(command, runtime, await runtime.ToggleMuteInputAsync(), "input", "mute-input-toggle-failed"),
                CliAction.MuteInputOn => ExecuteMuteCommand(command, runtime, await runtime.SetMuteInputAsync(true), "input", "mute-input-set-failed"),
                CliAction.MuteInputOff => ExecuteMuteCommand(command, runtime, await runtime.SetMuteInputAsync(false), "input", "mute-input-set-failed"),
                CliAction.MuteOutputToggle => ExecuteMuteCommand(command, runtime, await runtime.ToggleMuteOutputAsync(), "output", "mute-output-toggle-failed"),
                CliAction.MuteOutputOn => ExecuteMuteCommand(command, runtime, await runtime.SetMuteOutputAsync(true), "output", "mute-output-set-failed"),
                CliAction.MuteOutputOff => ExecuteMuteCommand(command, runtime, await runtime.SetMuteOutputAsync(false), "output", "mute-output-set-failed"),
                CliAction.DeafenToggle => ExecuteMuteCommand(command, runtime, await runtime.ToggleDeafenAsync(), "deafen", "deafen-toggle-failed"),
                CliAction.DeafenOn => ExecuteMuteCommand(command, runtime, await runtime.SetDeafenAsync(true), "deafen", "deafen-set-failed"),
                CliAction.DeafenOff => ExecuteMuteCommand(command, runtime, await runtime.SetDeafenAsync(false), "deafen", "deafen-set-failed"),
                CliAction.ListenToggle => ExecuteListenCommand(command, runtime, () => runtime.ToggleListenToInput(), "listen-toggle-failed", "Failed to toggle input listen state."),
                CliAction.ListenOn => ExecuteListenCommand(command, runtime, () => runtime.SetListenToInput(true), "listen-set-failed", "Failed to enable input listen state."),
                CliAction.ListenOff => ExecuteListenCommand(command, runtime, () => runtime.SetListenToInput(false), "listen-set-failed", "Failed to disable input listen state."),
                CliAction.VolumeGetOutput => ExecuteVolumeRead(command, runtime, playback: true),
                CliAction.VolumeGetInput => ExecuteVolumeRead(command, runtime, playback: false),
                CliAction.VolumeSetOutput => ExecuteVolumeWrite(command, runtime, playback: true),
                CliAction.VolumeSetInput => ExecuteVolumeWrite(command, runtime, playback: false),
                CliAction.VolumeAdjustOutput => ExecuteVolumeWrite(command, runtime, playback: true, relative: true),
                CliAction.VolumeAdjustInput => ExecuteVolumeWrite(command, runtime, playback: false, relative: true),
                _ => BuildErrorResult(2, "unsupported-audio-command", "Unsupported audio command.", command.JsonOutput),
            };
        }

        private static CliExecutionResult ExecuteNoOutput(Action action)
        {
            action();
            return new CliExecutionResult(0);
        }

        private static CliExecutionResult ExecuteListenCommand(
            CliCommand command,
            ICliCommandRuntime runtime,
            Func<bool> execute,
            string errorCode,
            string errorMessage)
        {
            return execute()
                ? new CliExecutionResult(0, runtime.GetListenStatus(command.JsonOutput, command.RedactOutput))
                : BuildErrorResult(3, errorCode, errorMessage, command.JsonOutput);
        }

        private static CliExecutionResult ExecuteVolumeRead(CliCommand command, ICliCommandRuntime runtime, bool playback)
        {
            var (success, output) = runtime.GetVolume(playback, command.Key, command.JsonOutput, command.RedactOutput);
            return new CliExecutionResult(success ? 0 : 3, output);
        }

        private static CliExecutionResult ExecuteVolumeWrite(CliCommand command, ICliCommandRuntime runtime, bool playback, bool relative = false)
        {
            if (string.IsNullOrWhiteSpace(command.Value))
            {
                return BuildErrorResult(2, "missing-volume-percent", "Missing volume percent.", command.JsonOutput);
            }

            if (!float.TryParse(command.Value, NumberStyles.Float, CultureInfo.InvariantCulture, out float percent) || !float.IsFinite(percent) || percent < (relative ? -100f : 0f) || percent > 100f)
            {
                return BuildErrorResult(2, "invalid-volume-percent", relative ? "Invalid volume adjustment. Use a number between -100 and 100." : "Invalid volume percent. Use a number between 0 and 100.", command.JsonOutput);
            }

            var (success, output) = runtime.SetVolume(playback, command.Key, percent, command.JsonOutput, command.RedactOutput, relative);
            return new CliExecutionResult(success ? 0 : 3, output);
        }

        private static async Task<CliExecutionResult> ExecuteSwitchAsync(CliCommand command, ICliCommandRuntime runtime, bool output)
        {
            string kind = output ? "output" : "input";
            if (!string.IsNullOrWhiteSpace(command.Key))
            {
                string? current = runtime.GetCurrentDeviceId(output);
                if (!string.Equals(current, command.Key, StringComparison.OrdinalIgnoreCase))
                {
                    return BuildErrorResult(5, "require-current-mismatch", $"Current {kind} device does not match --require-current value.", command.JsonOutput);
                }
            }

            if (command.DryRun)
            {
                var (canSwitch, previewOutput) = runtime.PreviewSwitch(output, command.Reverse, command.JsonOutput, command.RedactOutput);
                return new CliExecutionResult(canSwitch ? 0 : 5, previewOutput);
            }

            bool switched = output
                ? await runtime.SwitchOutputAsync(command.MuteInput, command.MuteOutput, command.Deafen, command.Reverse)
                : await runtime.SwitchInputAsync(command.Reverse);
            if (!switched)
            {
                return BuildErrorResult(5, $"{kind}-switch-precondition", $"{char.ToUpperInvariant(kind[0])}{kind[1..]} switch precondition failed.", command.JsonOutput);
            }

            if (!command.JsonOutput)
            {
                return new CliExecutionResult(0);
            }

            return new CliExecutionResult(0, CliOutputFormatter.SerializeCliJson(new
            {
                Success = true,
                Kind = kind,
                command.Reverse,
                DryRun = false,
                DiagCode = "switch-success",
            }));
        }

        private static CliExecutionResult ExecuteMuteCommand(CliCommand command, ICliCommandRuntime runtime, bool success, string target, string errorCode)
        {
            if (!success)
            {
                string operation = command.Action is CliAction.MuteInputToggle or CliAction.MuteOutputToggle or CliAction.DeafenToggle ? "toggle" : "set";
                string errorMessage = target switch
                {
                    "input" => $"Failed to {operation} input mute.",
                    "output" => $"Failed to {operation} output mute.",
                    _ => $"Failed to {operation} deafen. The input and output may have changed independently. Check both before retrying.",
                };
                return BuildErrorResult(3, errorCode, errorMessage, command.JsonOutput);
            }

            if (!command.JsonOutput) return new CliExecutionResult(0);
            string? status = runtime.GetMuteStatus(target, jsonOutput: true);
            return status != null
                ? new CliExecutionResult(0, status)
                : BuildErrorResult(3, "mute-state-unknown", "The write succeeded but the mute state could not be verified. Check the device before retrying.", true);
        }
    }
}
