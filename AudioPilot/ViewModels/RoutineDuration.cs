using AudioPilot.Models;

namespace AudioPilot.ViewModels;

/// <summary>Plain numbers use the unit on the field. Reject fractions of the persisted unit instead of rounding.</summary>
internal static class RoutineDuration
{
    internal static bool TryMilliseconds(string? text, out int milliseconds) => TryParse(text, 1, out milliseconds);

    internal static bool TrySeconds(string? text, out int seconds) => TryParse(text, 1000, out seconds);

    private static bool TryParse(string? text, int unit, out int result)
    {
        result = 0;
        var input = NumericDraft.Normalize(text).AsSpan().Trim();
        int scale = unit;
        if (input.EndsWith("ms", StringComparison.OrdinalIgnoreCase))
        {
            scale = 1;
            input = input[..^2].TrimEnd();
        }
        else if (input.Length > 0 && input[^1] is 's' or 'S' or 'm' or 'M')
        {
            scale = input[^1] is 's' or 'S' ? 1000 : 60000;
            input = input[..^1].TrimEnd();
        }
        if (!DecimalInput.TryParse(input, allowDecimalComma: true, out decimal number)) return false;
        decimal value = number * scale / unit;
        if (value > int.MaxValue || value != decimal.Truncate(value)) return false;
        result = (int)value;
        return true;
    }
}
