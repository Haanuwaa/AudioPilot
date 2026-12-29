using AudioPilot.Models;
using AudioPilot.Services.Routines;

namespace AudioPilot.Cli;

public static partial class CliOutputFormatter
{
    internal static string FormatRoutineCheck(AudioRoutine routine, RoutineReadinessResult result, bool jsonOutput, bool redactOutput)
    {
        string name = FormatRoutineName(routine.Name, redactOutput);
        string code = result.Ready ? "routine-check-ready" : result.Unavailable ? "routine-check-unavailable" : "routine-check-blocked";

        if (jsonOutput)
        {
            object snapshot = BuildRoutineCheckSnapshot(routine, result, redactOutput);
            return result.Ready
                ? SerializeCliJson(snapshot)
                : SerializeCliErrorJson(snapshot, result.Unavailable ? 3 : 5, code, $"Routine '{name}': not ready for a manual run.");
        }
        string preview = result.Changes.Count == 0 ? string.Empty
            : Environment.NewLine + CliLanguage.Localization["RoutinePreview_Heading"] + Environment.NewLine
                + string.Join(Environment.NewLine, result.Changes.Select(change =>
                    "- " + (redactOutput ? change.Redact() : change).Format(CliLanguage.Localization)));
        if (Localized)
        {
            var language = CliLanguage.Localization;
            string heading = language.FormatKey("Validation_RoutineName", name);
            string Check(RoutineReadinessItem check)
            {
                var item = redactOutput && check.Target != null ? check with { Target = "<redacted>" } : check;
                return $"- {item.Area}: {item.Status}. {item.FormatForUi(language)}";
            }
            return $"[diag-code:{code}] {heading}: {language[result.HeadingKey]}{Environment.NewLine}" +
                string.Join(Environment.NewLine, result.Checks.Select(Check)) + preview + Environment.NewLine + Result("Readiness");
        }

        return $"[diag-code:{code}] Routine '{name}': {(result.Ready ? "ready for a manual run" : "not ready for a manual run")}.{Environment.NewLine}" +
            string.Join(Environment.NewLine, result.Checks.Select(check => $"- {check.Area}: {check.Status}. {check.Message}{(check.Target == null ? string.Empty : $" Target: {(redactOutput ? "<redacted>" : check.Target)}.")}")) +
            preview + Environment.NewLine + Result("Readiness");
    }
    internal static string FormatRoutineChecks(IReadOnlyList<(AudioRoutine Routine, RoutineReadinessResult Result)> results, bool jsonOutput, bool redactOutput)
    {
        bool ready = results.All(static item => item.Result.Ready);
        string code = ready ? "routine-check-all-ready" : results.Any(static item => item.Result.Unavailable) ? "routine-check-all-unavailable" : "routine-check-all-blocked";
        if (jsonOutput)
        {
            var payload = new
            {
                DiagCode = code,
                ReadOnly = true,
                Ready = ready,
                results.Count,
                Results = results.Select(item => BuildRoutineCheckSnapshot(item.Routine, item.Result, redactOutput)).ToArray()
            };
            return ready
                ? SerializeCliJson(payload)
                : SerializeCliErrorJson(payload, results.Any(static item => item.Result.Unavailable) ? 3 : 5, code, "One or more routines are not ready for a manual run.");
        }
        return (Localized ? $"[diag-code:{code}] {Result("Checked")}: {results.Count}." : $"[diag-code:{code}] Checked {results.Count} routines.") + Environment.NewLine +
            string.Join(Environment.NewLine + Environment.NewLine, results.Select(item => FormatRoutineCheck(item.Routine, item.Result, false, redactOutput)));
    }

    private static object BuildRoutineCheckSnapshot(AudioRoutine routine, RoutineReadinessResult result, bool redactOutput) => new
    {
        Id = FormatRoutineId(routine.Id, redactOutput),
        Name = FormatRoutineName(routine.Name, redactOutput),
        DiagCode = result.Ready ? "routine-check-ready" : result.Unavailable ? "routine-check-unavailable" : "routine-check-blocked",
        ReadOnly = true,
        result.CheckedUtc,
        result.Ready,
        result.RoutingState,
        Changes = redactOutput ? [.. result.Changes.Select(static change => change.Redact())] : result.Changes,
        Checks = redactOutput ? [.. result.Checks.Select(static check => check.Target == null ? check : check with { Target = "<redacted>" })] : result.Checks,
        Note = EnglishResult("Readiness"),
    };

}
