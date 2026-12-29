using System.Runtime.CompilerServices;
using System.Text.RegularExpressions;
using AudioPilot.Models;

namespace AudioPilot.Services.Routines;

/// <summary>Shared matching rules for focus events and point-in-time foreground requirements.</summary>
internal static class RoutineTitleMatcher
{
    internal static readonly TimeSpan Timeout = TimeSpan.FromMilliseconds(100);

    // Cloned routines and readiness projections share the configured string. Use weak
    // keys so editing or deleting a rule does not retain the old expression. Never
    // key either table by an observed caption.
    private static readonly ConditionalWeakTable<string, Regex> Wildcards = [];
    private static readonly ConditionalWeakTable<string, Regex> Expressions = [];

    // Wildcards are escaped and can be prepared lazily after application identity matches.
    internal static bool TryPrepare(string? pattern, ApplicationTriggerTitleMatchMode mode, out Regex? prepared)
    {
        prepared = null;
        if (!Enum.IsDefined(mode)) return false;
        if (mode != ApplicationTriggerTitleMatchMode.Regex || string.IsNullOrWhiteSpace(pattern)) return true;
        try { prepared = GetOrCreate(pattern, mode); }
        catch (ArgumentException) { return false; }
        return true;
    }

    private static Regex GetOrCreate(string pattern, ApplicationTriggerTitleMatchMode mode) =>
        mode == ApplicationTriggerTitleMatchMode.Wildcard
            ? Wildcards.GetValue(pattern, static key => CreateRegex(key, ApplicationTriggerTitleMatchMode.Wildcard))
            : Expressions.GetValue(pattern, static key => CreateRegex(key, ApplicationTriggerTitleMatchMode.Regex));

    internal static Regex CreateRegex(string pattern, ApplicationTriggerTitleMatchMode mode, bool compile = false)
    {
        const RegexOptions options = RegexOptions.IgnoreCase | RegexOptions.CultureInvariant;
        if (mode == ApplicationTriggerTitleMatchMode.Regex)
            return new(pattern, compile ? options | RegexOptions.Compiled : options, Timeout);

        string escaped = "^" + Regex.Escape(pattern).Replace("\\*", ".*").Replace("\\?", ".") + "$";
        try { return new(escaped, options | RegexOptions.NonBacktracking, Timeout); }
        catch (NotSupportedException)
        {
            // Very long wildcard patterns can exceed the non-backtracking engine's state limit.
            return new(escaped, options, Timeout);
        }
    }

    internal static bool Matches(string title, string pattern, ApplicationTriggerTitleMatchMode mode, Regex? prepared) =>
        mode switch
        {
            ApplicationTriggerTitleMatchMode.Exact => string.Equals(title, pattern, StringComparison.OrdinalIgnoreCase),
            ApplicationTriggerTitleMatchMode.Contains => title.Contains(pattern, StringComparison.OrdinalIgnoreCase),
            ApplicationTriggerTitleMatchMode.Wildcard or ApplicationTriggerTitleMatchMode.Regex =>
                (prepared ?? GetOrCreate(pattern, mode)).IsMatch(title),
            _ => false,
        };
}
