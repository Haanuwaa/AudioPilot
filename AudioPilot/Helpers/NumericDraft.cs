namespace AudioPilot.Helpers;

/// <summary>Accept full-width IME input in numeric editors without rewriting the user's text mid-composition.</summary>
internal static class NumericDraft
{
    internal static string Normalize(string? text)
    {
        if (string.IsNullOrEmpty(text)) return string.Empty;
        if (!text.AsSpan().ContainsAnyInRange('\uFF05', '\uFF53') && !text.Contains('\u066B')) return text;

        // Fold only the characters understood by these editors. Keep the shared CLI parsers strict.
        return string.Create(text.Length, text, static (result, source) =>
        {
            for (int i = 0; i < result.Length; i++)
                result[i] = source[i] switch
                {
                    >= '０' and <= '９' or '．' or '，' or '％' or '：' or '＋' or
                        'ｍ' or 'Ｍ' or 'ｓ' or 'Ｓ' => (char)(source[i] - 0xFEE0),
                    '\u066B' => '.',
                    _ => source[i],
                };
        });
    }
}
