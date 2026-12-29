using AudioPilot.Localization;
using AudioPilot.Logging;

namespace AudioPilot.Helpers
{
    /// <summary>
    /// Normalizes and classifies routine trigger targets so executable paths and packaged app identifiers can be
    /// compared and displayed consistently across routine save, execution, and monitoring flows.
    /// </summary>
    internal static class RoutineTriggerPathHelper
    {
        /// <summary>
        /// Normalizes a routine trigger target into the canonical form used for persistence and comparisons.
        /// </summary>
        internal static string NormalizeTriggerTarget(string? rawValue)
        {
            if (TryClassifyTriggerTarget(rawValue, out string normalizedTarget, out _))
            {
                return normalizedTarget;
            }

            return NormalizeExecutablePath(rawValue);
        }

        internal static bool TryClassifyTriggerTarget(string? rawValue, out string normalizedTarget, out bool isExecutablePath)
        {
            string normalizedExecutable = NormalizeExecutablePath(rawValue);
            if (!string.IsNullOrWhiteSpace(normalizedExecutable)
                && Path.IsPathFullyQualified(normalizedExecutable)
                && normalizedExecutable.EndsWith(".exe", StringComparison.OrdinalIgnoreCase))
            {
                normalizedTarget = normalizedExecutable;
                isExecutablePath = true;
                return true;
            }

            string normalizedPackaged = NormalizePackagedAppId(rawValue);
            if (IsValidNormalizedPackagedAppId(normalizedPackaged))
            {
                normalizedTarget = normalizedPackaged;
                isExecutablePath = false;
                return true;
            }

            normalizedTarget = string.Empty;
            isExecutablePath = false;
            return false;
        }

        /// <summary>
        /// Produces a normalized executable path by trimming quotes, expanding environment variables, and resolving
        /// rooted paths to their full filesystem representation when possible.
        /// </summary>
        internal static string NormalizeExecutablePath(string? rawPath)
        {
            if (string.IsNullOrWhiteSpace(rawPath))
            {
                return string.Empty;
            }

            if (IsSimpleNormalizedFullWindowsPath(rawPath))
            {
                return rawPath;
            }

            string trimmed = rawPath.Trim().Trim('"');
            if (trimmed.Length == 0)
            {
                return string.Empty;
            }

            try
            {
                if (trimmed.StartsWith("file:", StringComparison.OrdinalIgnoreCase) &&
                    Uri.TryCreate(trimmed, UriKind.Absolute, out Uri? candidateUri) && candidateUri.IsFile)
                {
                    trimmed = candidateUri.LocalPath;
                }

                string expanded = trimmed.Contains('%', StringComparison.Ordinal)
                    ? Environment.ExpandEnvironmentVariables(trimmed)
                    : trimmed;
                expanded = expanded.Replace(Path.AltDirectorySeparatorChar, Path.DirectorySeparatorChar);
                if (!Path.IsPathFullyQualified(expanded))
                {
                    return expanded;
                }

                return Path.GetFullPath(expanded);
            }
            catch (Exception ex)
            {
                Logger logger = Logger.Instance;
                if (logger.IsEnabled(LogLevel.Trace))
                {
                    logger.Trace("RoutineTriggerPathHelper", () => $"normalize-executable-path-fallback | reason={ex.GetType().Name}", nameof(NormalizeExecutablePath));
                }

                return trimmed;
            }
        }

        private static bool IsSimpleNormalizedFullWindowsPath(string path)
        {
            if (path.Length < 4 || !char.IsAsciiLetter(path[0]) || path[1] != ':' || path[2] != '\\')
            {
                return false;
            }

            // Ensure no trailing whitespace, quotes, dots, or directory separators that GetFullPath/Trim would alter.
            char last = path[^1];
            if (!char.IsAsciiLetterOrDigit(last))
            {
                return false;
            }

            for (int i = 2; i < path.Length; i++)
            {
                char ch = path[i];
                if (ch < 0x20 || ch == '/' || ch == '%' || ch == '"')
                {
                    return false;
                }

                if (ch == '\\')
                {
                    if (i > 2 && path[i - 1] is '.' or ' ')
                    {
                        return false;
                    }

                    if (i + 1 < path.Length && path[i + 1] is '\\' or '.')
                    {
                        return false;
                    }
                }
            }

            // Fall back to Path.GetFullPath for filenames whose leading token could match legacy DOS device names
            // (CON, PRN, AUX, NUL, COM0-COM9, LPT0-LPT9, CONIN$, CONOUT$), including multi-dot or space-padded forms.
            ReadOnlySpan<char> fileName = Path.GetFileName(path.AsSpan());
            int tokenEnd = fileName.IndexOfAny('.', ' ');
            ReadOnlySpan<char> token = tokenEnd >= 0 ? fileName[..tokenEnd] : fileName;
            if (token.Length is 3 or 4)
            {
                char first = char.ToUpperInvariant(token[0]);
                if (first is 'C' or 'P' or 'A' or 'N' or 'L')
                {
                    return false;
                }
            }
            else if (token.Equals("CONIN$", StringComparison.OrdinalIgnoreCase)
                || token.Equals("CONOUT$", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            return true;
        }

        internal static bool IsExecutablePathMatch(string? leftPath, string? rightPath)
        {
            string normalizedLeft = NormalizeExecutablePath(leftPath);
            string normalizedRight = NormalizeExecutablePath(rightPath);

            return !string.IsNullOrWhiteSpace(normalizedLeft)
                && !string.IsNullOrWhiteSpace(normalizedRight)
                && string.Equals(normalizedLeft, normalizedRight, StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsExecutableProcessMatch(string? executablePath, string? triggerPath, string? processName = null)
        {
            string normalizedExecutablePath = NormalizeExecutablePath(executablePath);
            string normalizedTriggerPath = NormalizeExecutablePath(triggerPath);
            return IsNormalizedExecutableProcessMatch(normalizedExecutablePath, normalizedTriggerPath, processName);
        }

        internal static bool IsNormalizedExecutableProcessMatch(string normalizedExecutablePath, string normalizedTriggerPath, string? processName = null)
        {
            if (string.IsNullOrWhiteSpace(normalizedTriggerPath))
            {
                return false;
            }

            if (!string.IsNullOrWhiteSpace(normalizedExecutablePath) &&
                string.Equals(normalizedExecutablePath, normalizedTriggerPath, StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }

            return IsKnownLauncherChildProcessMatch(normalizedExecutablePath, normalizedTriggerPath, processName);
        }

        internal static bool LooksLikeExecutablePath(string? rawPath)
        {
            string normalized = NormalizeExecutablePath(rawPath);
            return !string.IsNullOrWhiteSpace(normalized)
                && Path.IsPathFullyQualified(normalized)
                && normalized.EndsWith(".exe", StringComparison.OrdinalIgnoreCase);
        }

        internal static bool LooksLikePackagedAppId(string? rawValue) =>
            IsValidNormalizedPackagedAppId(NormalizePackagedAppId(rawValue));

        private static bool IsValidNormalizedPackagedAppId(string normalized)
        {
            if (string.IsNullOrWhiteSpace(normalized)
                || normalized.StartsWith("file:", StringComparison.OrdinalIgnoreCase)
                || normalized.Contains('%', StringComparison.Ordinal)
                || normalized.Contains(Path.DirectorySeparatorChar, StringComparison.Ordinal)
                || normalized.Contains(Path.AltDirectorySeparatorChar, StringComparison.Ordinal)
                || Path.IsPathRooted(normalized))
            {
                return false;
            }

            int separatorIndex = normalized.IndexOf('!');
            return separatorIndex > 0 && separatorIndex < normalized.Length - 1;
        }

        internal static bool LooksLikeSupportedStartupTarget(string? rawValue) =>
            TryClassifyTriggerTarget(rawValue, out _, out _);

        /// <summary>
        /// Returns a human-friendly display name for a trigger target for use in routine UI, diagnostics, and
        /// operation identifiers.
        /// </summary>
        internal static string GetTriggerDisplayName(string? rawValue, LocalizationService? localization = null)
        {
            localization ??= LocalizationService.English;
            if (LooksLikeExecutablePath(rawValue))
            {
                string normalizedPath = NormalizeExecutablePath(rawValue);
                string fileName = Path.GetFileNameWithoutExtension(normalizedPath);
                return string.IsNullOrWhiteSpace(fileName) ? localization["Ui_Application"] : fileName;
            }

            if (LooksLikePackagedAppId(rawValue))
            {
                string normalized = NormalizePackagedAppId(rawValue);
                int exclamationIndex = normalized.IndexOf('!');
                string packageFamilyName = exclamationIndex > 0 ? normalized[..exclamationIndex] : normalized;
                int underscoreIndex = packageFamilyName.IndexOf('_');
                string cleaned = underscoreIndex > 0 ? packageFamilyName[..underscoreIndex] : packageFamilyName;
                cleaned = cleaned.Replace('.', ' ').Trim();
                return string.IsNullOrWhiteSpace(cleaned) ? localization["Routine_PackagedApp"] : cleaned;
            }

            return localization["Ui_Application"];
        }

        internal static bool IsPackagedAppMatch(string? triggerTarget, string? appUserModelId, string? executablePath = null)
        {
            string normalizedTrigger = NormalizePackagedAppId(triggerTarget);
            string normalizedAumid = NormalizePackagedAppId(appUserModelId);
            if (string.IsNullOrWhiteSpace(normalizedTrigger)) return false;
            return !string.IsNullOrWhiteSpace(normalizedAumid)
                ? string.Equals(normalizedTrigger, normalizedAumid, StringComparison.OrdinalIgnoreCase)
                : IsPackagedAppExecutablePathMatch(normalizedTrigger, executablePath);
        }

        internal static bool IsPackagedAppExecutablePathMatch(string? triggerTarget, string? executablePath)
        {
            string packageFamilyName = GetPackagedAppPackageFamilyName(triggerTarget);
            if (string.IsNullOrWhiteSpace(packageFamilyName) ||
                !TryExtractWindowsAppsPackageFamilyName(executablePath, out string executablePackageFamilyName))
            {
                return false;
            }

            return string.Equals(packageFamilyName, executablePackageFamilyName, StringComparison.OrdinalIgnoreCase);
        }

        internal static bool IsPackagedAppPackageFamilyMatch(string normalizedTrigger, string? executablePackageFamilyName)
        {
            if (string.IsNullOrEmpty(executablePackageFamilyName))
            {
                return false;
            }

            int separatorIndex = normalizedTrigger.IndexOf('!');
            if (separatorIndex <= 0)
            {
                return false;
            }

            return normalizedTrigger.AsSpan(0, separatorIndex)
                .Equals(executablePackageFamilyName.AsSpan(), StringComparison.OrdinalIgnoreCase);
        }

        internal static string GetPackagedAppPackageFamilyName(string? appUserModelId)
        {
            string normalized = NormalizePackagedAppId(appUserModelId);
            int separatorIndex = normalized.IndexOf('!');
            return separatorIndex > 0
                ? normalized[..separatorIndex]
                : string.Empty;
        }

        internal static bool TryExtractWindowsAppsPackageFamilyName(string? executablePath, out string packageFamilyName)
        {
            packageFamilyName = string.Empty;
            if (string.IsNullOrWhiteSpace(executablePath)
                || !executablePath.Contains("WindowsApps", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string normalizedPath = NormalizeExecutablePath(executablePath);
            if (string.IsNullOrWhiteSpace(normalizedPath))
            {
                return false;
            }

            ReadOnlySpan<char> pathSpan = normalizedPath.AsSpan();
            int start = 0;
            while (start < pathSpan.Length)
            {
                int sepOffset = pathSpan[start..].IndexOfAny(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                if (sepOffset < 0)
                {
                    break;
                }

                ReadOnlySpan<char> segment = pathSpan.Slice(start, sepOffset);
                int nextStart = start + sepOffset + 1;
                if (segment.Equals("WindowsApps", StringComparison.OrdinalIgnoreCase))
                {
                    if (nextStart >= pathSpan.Length)
                    {
                        return false;
                    }

                    int nextSepOffset = pathSpan[nextStart..].IndexOfAny(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar);
                    ReadOnlySpan<char> packageFullName = nextSepOffset < 0
                        ? pathSpan[nextStart..]
                        : pathSpan.Slice(nextStart, nextSepOffset);
                    return TryConvertPackageFullNameToFamilyName(packageFullName, out packageFamilyName);
                }

                start = nextStart;
            }

            return false;
        }

        private static bool TryConvertPackageFullNameToFamilyName(ReadOnlySpan<char> packageFullName, out string packageFamilyName)
        {
            packageFamilyName = string.Empty;
            if (packageFullName.IsWhiteSpace())
            {
                return false;
            }

            int underscoreCount = 0;
            int firstUnderscore = -1;
            int lastUnderscore = -1;
            for (int i = 0; i < packageFullName.Length; i++)
            {
                if (packageFullName[i] == '_')
                {
                    if (firstUnderscore < 0)
                    {
                        firstUnderscore = i;
                    }

                    lastUnderscore = i;
                    underscoreCount++;
                }
            }

            if (underscoreCount < 4)
            {
                return false;
            }

            ReadOnlySpan<char> firstPart = packageFullName[..firstUnderscore];
            ReadOnlySpan<char> lastPart = packageFullName[(lastUnderscore + 1)..];
            if (firstPart.IsWhiteSpace() || lastPart.IsWhiteSpace())
            {
                return false;
            }

            packageFamilyName = string.Concat(firstPart, "_", lastPart);
            return true;
        }

        internal static string NormalizePackagedAppId(string? rawValue)
        {
            if (string.IsNullOrWhiteSpace(rawValue))
            {
                return string.Empty;
            }

            char first = rawValue[0];
            char last = rawValue[^1];
            if (!char.IsWhiteSpace(first) && first != '"' && !char.IsWhiteSpace(last) && last != '"')
            {
                return rawValue;
            }

            return rawValue.Trim().Trim('"');
        }

        private static bool IsKnownLauncherChildProcessMatch(string executablePath, string triggerPath, string? processName)
        {
            ReadOnlySpan<char> triggerFileName = Path.GetFileName(triggerPath.AsSpan());
            if (triggerFileName.IsWhiteSpace())
            {
                return false;
            }

            bool isSteam = triggerFileName.Equals("steam.exe", StringComparison.OrdinalIgnoreCase);
            bool isSquirrel = !isSteam && triggerFileName.Equals("Update.exe", StringComparison.OrdinalIgnoreCase);
            if (!isSteam && !isSquirrel)
            {
                return false;
            }

            ReadOnlySpan<char> executableProcessName = Path.GetFileNameWithoutExtension(executablePath.AsSpan());
            ReadOnlySpan<char> candidateProcessName = !executableProcessName.IsWhiteSpace()
                ? executableProcessName
                : processName.AsSpan();

            if (isSteam)
            {
                return IsSteamWebHelperMatch(executablePath, triggerPath, candidateProcessName);
            }

            return IsSquirrelUpdateAppProcessMatch(executablePath, triggerPath, candidateProcessName);
        }

        private static bool IsSteamWebHelperMatch(string executablePath, string triggerPath, ReadOnlySpan<char> processName)
        {
            if (!processName.Equals("steamwebhelper", StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            string? steamDirectory = Path.GetDirectoryName(triggerPath);
            return IsPathUnderDirectory(executablePath, steamDirectory);
        }

        private static bool IsSquirrelUpdateAppProcessMatch(string executablePath, string triggerPath, ReadOnlySpan<char> processName)
        {
            if (string.IsNullOrWhiteSpace(executablePath))
            {
                return false;
            }

            string? appRootDirectory = Path.GetDirectoryName(triggerPath);
            string appRootName = Path.GetFileName(appRootDirectory) ?? string.Empty;
            string? executableDirectory = Path.GetDirectoryName(executablePath);
            string executableDirectoryName = Path.GetFileName(executableDirectory) ?? string.Empty;
            string? executableParentDirectory = Path.GetDirectoryName(executableDirectory ?? string.Empty);

            return !string.IsNullOrWhiteSpace(appRootName) &&
                !string.IsNullOrWhiteSpace(executableDirectoryName) &&
                executableDirectoryName.StartsWith("app-", StringComparison.OrdinalIgnoreCase) &&
                string.Equals(NormalizeExecutablePath(executableParentDirectory), NormalizeExecutablePath(appRootDirectory), StringComparison.OrdinalIgnoreCase) &&
                processName.Equals(appRootName.AsSpan(), StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsPathUnderDirectory(string executablePath, string? parentDirectory)
        {
            if (string.IsNullOrWhiteSpace(executablePath) || string.IsNullOrWhiteSpace(parentDirectory))
            {
                return false;
            }

            string normalizedExecutablePath = NormalizeExecutablePath(executablePath);
            string normalizedParentDirectory = NormalizeExecutablePath(parentDirectory);
            if (string.IsNullOrWhiteSpace(normalizedExecutablePath) || string.IsNullOrWhiteSpace(normalizedParentDirectory))
            {
                return false;
            }

            string parentWithSeparator = normalizedParentDirectory.TrimEnd(Path.DirectorySeparatorChar, Path.AltDirectorySeparatorChar) + Path.DirectorySeparatorChar;
            return normalizedExecutablePath.StartsWith(parentWithSeparator, StringComparison.OrdinalIgnoreCase);
        }
    }
}
