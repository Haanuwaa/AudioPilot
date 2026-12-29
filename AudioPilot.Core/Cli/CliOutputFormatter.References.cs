using AudioPilot.Localization;
using AudioPilot.Models;

namespace AudioPilot.Cli;

public static partial class CliOutputFormatter
{
    internal static CliExecutionResult FormatReferenceCheck(Settings settings, IReadOnlyList<CycleDevice> outputs,
        IReadOnlyList<CycleDevice> inputs, bool jsonOutput, bool redactOutput)
    {
        var scan = new ReferenceRepair(outputs, inputs);
        var references = scan.Scan(settings).Select(item => new
        {
            Kind = item.Kind.ToString().ToLowerInvariant(),
            Name = redactOutput ? "<redacted>" : item.Name,
            Target = redactOutput ? "<redacted>" : item.Target,
            item.Status,
            Uses = item.Uses.Select(use => use.Describe(jsonOutput ? LocalizationService.English : CliLanguage.Localization, redactOutput)).ToArray(),
        }).ToArray();
        var data = new { scan.Complete, References = references };
        int exit = !scan.Complete ? 3 : references.Length == 0 ? 0 : 5;
        string message = exit switch
        {
            3 => jsonOutput ? "Some references could not be verified." : Result("BadReferences"),
            5 => jsonOutput ? "Review unavailable or ambiguous references in Diagnostics." : Result("ReviewReferences"),
            _ => jsonOutput ? "No missing device or application references." : Result("NoReferences"),
        };
        if (jsonOutput)
            return new(exit, exit == 0 ? SerializeCliJson(data)
                : SerializeCliErrorJson(data, exit, exit == 3 ? "references-incomplete" : "references-review", message));

        return new(exit, string.Join(Environment.NewLine, references.Select(item =>
            $"{item.Kind} ({item.Status}): {item.Name} [{item.Target}] | {string.Join(", ", item.Uses)}").Prepend(message)));
    }
}
