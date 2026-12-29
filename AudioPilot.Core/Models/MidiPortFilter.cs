namespace AudioPilot.Models;

/// <summary>
/// Normalizes, formats, and evaluates optional MIDI input port include/exclude substring filters.
/// Empty include list allows all ports; exclude patterns always take precedence over include patterns.
/// </summary>
public static class MidiPortFilter
{
    public const int MaxPatterns = 32;
    public const int MaxPatternLength = 128;

    private static readonly char[] s_listSeparators = [',', '\r', '\n'];

    public static List<string> NormalizePatterns(IEnumerable<string>? patterns)
    {
        if (patterns == null)
        {
            return [];
        }

        List<string> normalized = [];
        HashSet<string> seen = [with(StringComparer.OrdinalIgnoreCase)];
        foreach (string? raw in patterns)
        {
            if (string.IsNullOrWhiteSpace(raw))
            {
                continue;
            }

            string trimmed = raw.Trim();
            if (trimmed.Length > MaxPatternLength)
            {
                trimmed = trimmed[..MaxPatternLength].TrimEnd();
                if (trimmed.Length == 0)
                {
                    continue;
                }
            }

            if (seen.Add(trimmed))
            {
                normalized.Add(trimmed);
                if (normalized.Count >= MaxPatterns)
                {
                    break;
                }
            }
        }

        return normalized;
    }

    public static List<string> ParsePatternList(string? raw)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            return [];
        }

        return NormalizePatterns(raw.Split(s_listSeparators, StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries));
    }

    public static string FormatPatternList(IEnumerable<string>? patterns) =>
        string.Join(", ", NormalizePatterns(patterns));

    public static bool AreEquivalent(IReadOnlyList<string>? left, IReadOnlyList<string>? right)
    {
        List<string> a = NormalizePatterns(left);
        List<string> b = NormalizePatterns(right);
        if (a.Count != b.Count)
        {
            return false;
        }

        for (int i = 0; i < a.Count; i++)
        {
            if (!string.Equals(a[i], b[i], StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }
        }

        return true;
    }

    public static bool ShouldOpenPort(
        string? portName,
        IReadOnlyList<string>? includedPatterns,
        IReadOnlyList<string>? excludedPatterns)
    {
        string candidate = portName?.Trim() ?? string.Empty;

        if (excludedPatterns != null && excludedPatterns.Count > 0)
        {
            for (int i = 0; i < excludedPatterns.Count; i++)
            {
                string? pattern = excludedPatterns[i];
                if (string.IsNullOrWhiteSpace(pattern))
                {
                    continue;
                }

                if (candidate.Contains(pattern.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    return false;
                }
            }
        }

        if (includedPatterns != null && includedPatterns.Count > 0)
        {
            bool hasEffectiveInclude = false;
            for (int i = 0; i < includedPatterns.Count; i++)
            {
                string? pattern = includedPatterns[i];
                if (string.IsNullOrWhiteSpace(pattern))
                {
                    continue;
                }

                hasEffectiveInclude = true;
                if (candidate.Contains(pattern.Trim(), StringComparison.OrdinalIgnoreCase))
                {
                    return true;
                }
            }

            if (hasEffectiveInclude)
            {
                return false;
            }
        }

        return true;
    }
}
