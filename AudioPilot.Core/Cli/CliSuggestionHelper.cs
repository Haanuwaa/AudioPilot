namespace AudioPilot.Cli
{
    internal static class CliSuggestionHelper
    {
        public static string BuildUnknownValueError(string valueKind, string requestedValue, IReadOnlyList<string> knownValues, string usageSuffix)
        {
            string? suggestion = FindBestMatch(requestedValue, knownValues);
            string suggestionText = suggestion == null ? string.Empty : $" Did you mean '{suggestion}'?";
            return $"Unknown {valueKind} '{requestedValue}'.{suggestionText} Use: {usageSuffix}";
        }

        public static string BuildUnknownKeyError(string keyKind, string requestedKey, IReadOnlyList<string> knownKeys)
        {
            string? suggestion = FindBestMatch(requestedKey, knownKeys);
            return suggestion == null
                ? $"Unknown {keyKind} key '{requestedKey}'."
                : $"Unknown {keyKind} key '{requestedKey}'. Did you mean '{suggestion}'?";
        }

        public static string? FindBestMatch(string requestedKey, IReadOnlyList<string> knownKeys)
        {
            if (string.IsNullOrWhiteSpace(requestedKey) || knownKeys.Count == 0)
            {
                return null;
            }

            string normalizedRequested = NormalizeKey(requestedKey);

            string? containsMatch = null;
            for (int i = 0; i < knownKeys.Count; i++)
            {
                string key = knownKeys[i];
                if (key.Length < normalizedRequested.Length) continue;
                string candidate = NormalizeKey(key);
                if (candidate.StartsWith(normalizedRequested, StringComparison.Ordinal)) return key;
                if (containsMatch == null && candidate.Contains(normalizedRequested, StringComparison.Ordinal)) containsMatch = key;
            }
            if (containsMatch != null) return containsMatch;

            string? bestCandidate = null;
            int bestDistance = Math.Max(2, normalizedRequested.Length / 3) + 1;
            for (int i = 0; i < knownKeys.Count; i++)
            {
                string candidate = knownKeys[i];
                // Even the cheapest edit sequence needs one operation per extra character.
                if (Math.Abs(normalizedRequested.Length - candidate.AsSpan().Trim().Length) >= bestDistance) continue;
                int distance = ComputeLevenshteinDistance(normalizedRequested, NormalizeKey(candidate));
                if (distance < bestDistance)
                {
                    bestDistance = distance;
                    bestCandidate = candidate;
                }
            }

            return bestCandidate;
        }

        private static string NormalizeKey(string key)
        {
            return key.Trim().ToLowerInvariant();
        }

        private static int ComputeLevenshteinDistance(string left, string right)
        {
            if (left.Length == 0)
            {
                return right.Length;
            }

            if (right.Length == 0)
            {
                return left.Length;
            }

            int width = right.Length + 1;
            Span<int> rows = width <= 128 ? stackalloc int[width * 2] : new int[width * 2];
            Span<int> previous = rows[..width];
            Span<int> current = rows[width..];

            for (int column = 0; column <= right.Length; column++)
            {
                previous[column] = column;
            }

            for (int row = 1; row <= left.Length; row++)
            {
                current[0] = row;
                for (int column = 1; column <= right.Length; column++)
                {
                    int substitutionCost = left[row - 1] == right[column - 1] ? 0 : 1;
                    current[column] = Math.Min(
                        Math.Min(current[column - 1] + 1, previous[column] + 1),
                        previous[column - 1] + substitutionCost);
                }

                Span<int> completed = current;
                current = previous;
                previous = completed;
            }

            return previous[right.Length];
        }
    }
}
