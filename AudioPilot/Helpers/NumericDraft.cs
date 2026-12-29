namespace AudioPilot.Helpers;

/// <summary>Accept Devanagari, Thai and Arabic-Indic digits and full-width IME input in numeric editors without rewriting the user's text mid-composition.</summary>
internal static class NumericDraft
{
    internal static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        if (!text.AsSpan().ContainsAnyInRange('\uFF05', '\uFF53') &&
            !text.AsSpan().ContainsAnyInRange('\u0660', '\u066B') &&
            !text.AsSpan().ContainsAnyInRange('\u0966', '\u096F') &&
            !text.AsSpan().ContainsAnyInRange('\u0E50', '\u0E59') &&
            !text.AsSpan().ContainsAnyInRange('\u06F0', '\u06F9')) return text;

        // Fold only the characters understood by these editors. Keep the shared CLI parsers strict.
        return string.Create(text.Length, text, static (result, source) =>
        {
            for (int i = 0; i < result.Length; i++)
                result[i] = source[i] switch
                {
                    >= '０' and <= '９' or '．' or '，' or '％' or '：' or '＋' or
                        'ｍ' or 'Ｍ' or 'ｓ' or 'Ｓ' => (char)(source[i] - 0xFEE0),
                    >= '\u0660' and <= '\u0669' => (char)('0' + source[i] - '\u0660'),
                    >= '\u06F0' and <= '\u06F9' => (char)('0' + source[i] - '\u06F0'),
                    >= '\u0966' and <= '\u096F' => (char)('0' + source[i] - '\u0966'),
                    >= '\u0E50' and <= '\u0E59' => (char)('0' + source[i] - '\u0E50'),
                    '\u066A' => '%',
                    '\u066B' => '.',
                    _ => source[i],
                };
        });
    }
}
