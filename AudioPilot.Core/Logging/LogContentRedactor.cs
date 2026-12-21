using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace AudioPilot.Logging
{
    internal static partial class LogContentRedactor
    {
        internal const string RecordHeaderPattern = @"\[[0-9]{4}-[0-9]{2}-[0-9]{2} [0-9]{2}:[0-9]{2}:[0-9]{2}\.[0-9]{3}\] \[";

        internal static string Sanitize(string content) => Sanitize(content, RedactValue);

        internal static string Sanitize(string content, Func<string, string> redactQuotedValue)
        {
            if (string.IsNullOrWhiteSpace(content)) return content;
            StringBuilder? exceptions = null, labels = null;
            return SanitizeFields(new(content), redactQuotedValue, ref exceptions, ref labels).ToString();
        }

        // The returned span is consumed synchronously before the next batch reuses either builder.
        internal static ReadOnlySpan<char> SanitizeBatch(ReadOnlySpan<char> content,
            ref StringBuilder? exceptions, ref StringBuilder? labels) =>
            SanitizeFields(new(content), RedactValue, ref exceptions, ref labels).Span;

        private static RedactionText SanitizeFields(RedactionText content, Func<string, string> redactQuotedValue,
            ref StringBuilder? exceptions, ref StringBuilder? labels)
        {
            var sanitized = SanitizeExceptions(content, ref exceptions);
            sanitized = sanitized.Replace(FramedRawValueRegex(), static match =>
            {
                if (!match.Groups[1].Success)
                {
                    return LogPrivacy.RedactedLabel(match.Value);
                }

                try { return LogPrivacy.RedactedLabel(JsonSerializer.Deserialize<string>(match.Groups[1].Value)); }
                catch (JsonException) { return LogPrivacy.RedactedLabel(match.Value); }
            });
            sanitized = sanitized.Replace(AbsoluteWindowsPathRegex(), "<path>");
            // Earlier forwarding logs recorded a stable account-derived suffix on both names.
            if (sanitized.Span.Contains("targetPipe=", StringComparison.Ordinal) || sanitized.Span.Contains("mutex=", StringComparison.Ordinal))
                sanitized = sanitized.Replace(IpcFieldsRegex(), "$1<ipc>$2");
            sanitized = SanitizePrivacyLabels(sanitized, ref labels);
            sanitized = sanitized.Replace(MediaMetadataRegex(), static match =>
                $"{match.Groups[1].Value}='{RedactValue(match.Groups[2].Value)}'");
            sanitized = sanitized.Replace(SensitiveFieldRegex(), static match =>
                match.Groups["safe"].Success ? match.Value : $"{match.Groups["prefix"].Value}{RedactValue(match.Groups["raw"].Value)}");
            sanitized = sanitized.Replace(UnsupportedPropertyRegex(), static match =>
                $"{match.Groups[1].Value}{RedactValue(match.Groups[2].Value)}");
            sanitized = sanitized.Replace(QuotedLiteralRegex(), match =>
                match.Groups["safe"].Success
                    ? match.Value
                    : $"'{redactQuotedValue(match.Groups["raw"].Value)}'");
            return sanitized;
        }

        private static RedactionText SanitizeExceptions(RedactionText text, ref StringBuilder? scratch)
        {
            var content = text.Span;
            StringBuilder? result = null;
            int copied = 0;
            foreach (var match in ExceptionMessageRegex().EnumerateMatches(content))
            {
                ReadOnlySpan<char> entry = content.Slice(match.Index, match.Length);
                // The regex has already matched "Exception: " and the colon after the type.
                int separator = entry.IndexOf(": ", StringComparison.Ordinal) + 2;
                int messageStart = separator + entry[separator..].IndexOf(": ", StringComparison.Ordinal) + 2;
                ReadOnlySpan<char> message = entry[messageStart..];
                int firstNewline = message.IndexOfAny('\r', '\n');
                ReadOnlySpan<char> firstLine = firstNewline >= 0 ? message[..firstNewline] : message;
                if ((RedactedValueRegex().IsMatch(firstLine) || FramedRawExactRegex().IsMatch(firstLine))
                    && (firstNewline < 0 || IsStackTrace(message[firstNewline..]))) continue;

                result ??= (scratch ??= new StringBuilder(content.Length)).Clear();
                result.Append(content[copied..(match.Index + messageStart)]);
                LogPrivacy.AppendRedactedLabel(result, message);
                copied = match.Index + match.Length;
            }
            return result == null ? text : new(result.Append(content[copied..]));
        }

        // A framed first line says nothing about an unstructured continuation. Preserve recognizable
        // runtime frames, but treat an ambiguous body like any other multiline exception message.
        private static bool IsStackTrace(ReadOnlySpan<char> continuation)
        {
            foreach (var line in continuation.EnumerateLines())
            {
                if (line.IsWhiteSpace() || line is "  [truncated]" or "[stack trace unavailable]"
                    or "--- End of stack trace from previous location ---") continue;
                if (!StackFrameRegex().IsMatch(line)) return false;
            }
            return true;
        }

        private static RedactionText SanitizePrivacyLabels(RedactionText text, ref StringBuilder? scratch)
        {
            var content = text.Span;
            StringBuilder? result = null;
            int copied = 0;
            foreach (var match in PrivacyLabelRegex().EnumerateMatches(content))
            {
                ReadOnlySpan<char> label = content.Slice(match.Index, match.Length);
                int valueStart = label.IndexOf('[') + 1;
                int valueEnd = label[^1] == ']' ? label.Length - 1 : label.Length;
                ReadOnlySpan<char> value = label[valueStart..valueEnd];
                if (RedactedValueRegex().IsMatch(value)) continue;

                result ??= (scratch ??= new StringBuilder(content.Length)).Clear();
                result.Append(content[copied..(match.Index + valueStart)]);
                LogPrivacy.AppendRedactedLabel(result, value);
                copied = match.Index + valueEnd; // Leave the closing bracket, if present, in the untouched text.
            }
            return result == null ? text : new(result.Append(content[copied..]));
        }

        // Most export batches fit one reusable chunk. Materialize a string only when a regex
        // actually needs Replace or the builder spans multiple chunks. Always match the whole batch.
        private readonly ref struct RedactionText
        {
            private readonly string? _string;
            internal ReadOnlySpan<char> Span { get; }

            internal RedactionText(string value)
            {
                _string = value;
                Span = value;
            }

            internal RedactionText(ReadOnlySpan<char> value) => Span = value;

            internal RedactionText(StringBuilder builder)
            {
                var chunks = builder.GetChunks();
                if (chunks.MoveNext() && chunks.Current.Length == builder.Length)
                    Span = chunks.Current.Span;
                else
                    Span = _string = builder.ToString();
            }

            internal RedactionText Replace(Regex regex, MatchEvaluator evaluator) =>
                _string == null && !regex.IsMatch(Span) ? this : new(regex.Replace(ToString(), evaluator));

            internal RedactionText Replace(Regex regex, string replacement) =>
                _string == null && !regex.IsMatch(Span) ? this : new(regex.Replace(ToString(), replacement));

            public override string ToString() => _string ?? Span.ToString();
        }

        /// <summary>Preserves existing anonymized identities so exported logs retain cross-entry correlation.</summary>
        private static string RedactValue(string value) =>
            RedactedValueRegex().IsMatch(value) ? value : LogPrivacy.RedactedLabel(value);

        [GeneratedRegex("""(?:(?<!\w)[A-Za-z]:[\\/]|\\\\|(?<!:)//)[^\r\n"]*?(?=;\s(?:reason|error|status|opId)=|["\r\n]|$)""", RegexOptions.CultureInvariant)]
        private static partial Regex AbsoluteWindowsPathRegex();

        // Keep the local exit code or forwarding mode. Older clients appended arbitrary
        // peer text after that field, potentially continuing across multiple lines.
        [GeneratedRegex(@"\b((?:targetPipe|mutex)=)\S+" +
            @"(?:( (?:exitCode=-?[0-9]+|mode=[a-z-]+)) (?:errorCode|requestProtocolVersion)=" +
            @"[^\r\n]*(?:(?>\r\n|\r|\n)(?!" + RecordHeaderPattern + @")[^\r\n]*)*)?", RegexOptions.CultureInvariant)]
        private static partial Regex IpcFieldsRegex();

        [GeneratedRegex(@"\b(?:device|process|session|id|networks)\[(?:(?:len=[0-9]+ hash=[A-F0-9]{8}|<empty>|<null>|<path>)\](?=[ \t]*(?:[\r\n]|\z|[,;|]?[ \t]*[a-zA-Z][a-zA-Z0-9]*=|\[[A-Za-z_][A-Za-z0-9_]*\][ \t]*(?:[\r\n]|\z)))|[^\r\n]*\]|[^\r\n]*)", RegexOptions.CultureInvariant)]
        private static partial Regex PrivacyLabelRegex();

        /// <summary>Uses snapshot field boundaries to handle apostrophes inside track titles, artists, and albums.</summary>
        [GeneratedRegex(@"\b(title|artist|album|source)='([^\r\n]*?)'(?=, (?:artist|album|source|positionSec)=')", RegexOptions.CultureInvariant)]
        private static partial Regex MediaMetadataRegex();

        /// <summary>Preserves sanitized fields and numeric media metrics; ambiguous raw quotes are consumed through the last quote on their line.</summary>
        [GeneratedRegex(@"(?<safe>(?:positionSec='(?:[+-]?[0-9]+(?:[.,][0-9]+)?|<null>)'|status='(?:Closed|Opened|Changing|Stopped|Playing|Paused)'|'(?:len=[0-9]+ hash=[A-F0-9]{8}|<empty>|<null>|<path>|[a-z-]+\[len=[0-9]+ hash=[A-F0-9]{8}\])'))(?=[^'\r\n]*(?:[\r\n]|\z)|,\s+[a-zA-Z][a-zA-Z0-9]*=)|'(?<raw>[^\r\n]*)'", RegexOptions.CultureInvariant)]
        private static partial Regex QuotedLiteralRegex();

        /// <summary>Old raw logs do not escape field delimiters; consume ambiguous sensitive tails rather than exposing part of a name.</summary>
        [GeneratedRegex(@"(?<prefix>\b(?:title|pattern|routineName|group|normalizedExpected|input|candidate|description|hotkey|exceptionMessage|loggingExceptionMessage)=)(?:(?<safe>'(?:len=[0-9]+ hash=[A-F0-9]{8}|<empty>|<null>)'|len=[0-9]+ hash=[A-F0-9]{8}|<empty>|<null>)(?=[ \t]*(?:[\r\n]|\z|[,;|]?[ \t]*[a-zA-Z][a-zA-Z0-9]*=|\[[A-Za-z_][A-Za-z0-9_]*\][ \t]*(?:[\r\n]|\z)))|(?<raw>[^\r\n]*))", RegexOptions.CultureInvariant)]
        private static partial Regex SensitiveFieldRegex();

        // The runtime can localize the word before the method signature.
        [GeneratedRegex(@"\A   \p{L}+ [^\s(.]+\.[^\s(]+\([^\r\n]*\)\z", RegexOptions.CultureInvariant)]
        private static partial Regex StackFrameRegex();

        private const string ExceptionHeaderPattern = @"(?:Inner exception|Exception): [^:\r\n]+: ";

        /// <summary>Only another complete header can terminate an unframed multiline message.</summary>
        [GeneratedRegex(@"\b" + ExceptionHeaderPattern + @"[^\r\n]*(?:(?:\r\n|\r|\n)(?![ \t]*" + ExceptionHeaderPattern + "|" + RecordHeaderPattern + @")[^\r\n]*)*", RegexOptions.CultureInvariant)]
        private static partial Regex ExceptionMessageRegex();

        // Even a truncated escape must stop at a record boundary, including a bare carriage return.
        [GeneratedRegex("""raw:("(?:\\[^\r\n]|[^"\\\r\n])*")|raw:"[^\r\n]*""", RegexOptions.CultureInvariant)]
        private static partial Regex FramedRawValueRegex();

        [GeneratedRegex("""\Araw:"(?:\\[^\r\n]|[^"\\\r\n])*"\z""", RegexOptions.CultureInvariant)]
        private static partial Regex FramedRawExactRegex();

        [GeneratedRegex(@"(\bunsupported (?:top-level )?property: )([^\r\n]*)", RegexOptions.CultureInvariant)]
        private static partial Regex UnsupportedPropertyRegex();

        [GeneratedRegex(@"\A(?:len=[0-9]+ hash=[A-F0-9]{8}|<empty>|<null>|<path>|(?:device|process|session|id)\[(?:len=[0-9]+ hash=[A-F0-9]{8}|<empty>|<path>)\])\z", RegexOptions.CultureInvariant)]
        private static partial Regex RedactedValueRegex();
    }
}
