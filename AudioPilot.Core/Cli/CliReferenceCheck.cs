using AudioPilot.Models;

namespace AudioPilot.Cli;

internal static class CliReferenceCheck
{
    internal static async Task<CliExecutionResult> RunAsync(Settings settings,
        Func<bool, IReadOnlyList<CycleDevice>> readDevices, bool jsonOutput, bool redactOutput, CancellationToken token)
    {
        var (output, input) = await ComThreadingHelper.RunOnCoreAudioThreadAsync(() =>
            (Output: readDevices(true), Input: readDevices(false)), token).ConfigureAwait(false);

        // File and package probes must not hold the Core Audio worker or block the UI.
        return await Task.Run(() => CliOutputFormatter.FormatReferenceCheck(settings, output, input,
            jsonOutput, redactOutput), token).ConfigureAwait(false);
    }
}
