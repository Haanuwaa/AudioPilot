using System.Text;
using System.Text.RegularExpressions;

namespace AudioPilot.Logging;

/// <summary>Copies redacted log entries without buffering all the decoded text for ordinary log files.</summary>
internal sealed partial class RedactedLogExporter
{
    private const int BatchCharacters = 128 * 1024;
    private const int HeaderLength = 27;
    private static readonly UTF8Encoding OutputEncoding = new(encoderShouldEmitUTF8Identifier: false);

    internal bool Truncated { get; private set; }
    private char[]? _input;
    private StringBuilder? _exceptions;
    private StringBuilder? _labels;

    [GeneratedRegex(@"\A" + LogContentRedactor.RecordHeaderPattern, RegexOptions.CultureInvariant)]
    private static partial Regex RecordHeaderRegex();

    internal long Copy(Stream source, Stream destination)
    {
        Truncated = false;
        using var reader = new StreamReader(source, Encoding.UTF8, detectEncodingFromByteOrderMarks: true, leaveOpen: true);
        using var writer = new StreamWriter(destination, OutputEncoding, leaveOpen: true);
        char[] input = _input ??= new char[BatchCharacters];
        int buffered = 0;
        long bytes = 0;
        while (true)
        {
            buffered += reader.ReadBlock(input.AsSpan(buffered));
            if (buffered < input.Length)
            {
                var sanitized = LogContentRedactor.SanitizeBatch(input.AsSpan(0, buffered), ref _exceptions, ref _labels);
                return bytes + Write(writer, sanitized);
            }

            int boundary = FindRecordBoundary(input);
            if (boundary == 0)
                return bytes + WriteRemainder(reader, writer, input);

            // Keep the next real header visible to the exception redactor so it handles the
            // preceding newline exactly as it would in the whole file. Emit the header with the next batch.
            ReadOnlySpan<char> nextHeader = input.AsSpan(boundary, HeaderLength);
            var redacted = LogContentRedactor.SanitizeBatch(input.AsSpan(0, boundary + HeaderLength),
                ref _exceptions, ref _labels);
            if (!redacted.EndsWith(nextHeader, StringComparison.Ordinal))
                return bytes + WriteRemainder(reader, writer, input);

            bytes += Write(writer, redacted[..^HeaderLength]);
            buffered = input.Length - boundary;
            input.AsSpan(boundary, buffered).CopyTo(input);
        }
    }

    private static int FindRecordBoundary(ReadOnlySpan<char> input)
    {
        int end = input.Length - HeaderLength;
        while (end > 0)
        {
            // Split only on a complete LF or CRLF record boundary.
            int newline = input[..end].LastIndexOf('\n');
            if (newline < 0) return 0;
            int header = newline + 1;
            if (RecordHeaderRegex().IsMatch(input.Slice(header, HeaderLength))) return header;
            end = newline;
        }
        return 0;
    }

    private long WriteRemainder(TextReader reader, TextWriter writer, char[] input)
    {
        var remainder = new StringBuilder();
        remainder.Append(input);
        int read;
        while ((read = reader.Read(input.AsSpan())) != 0)
        {
            if (remainder.Length + read > 4 * BatchCharacters)
            {
                Truncated = true;
                return Write(writer, "[Unstructured or oversized log remainder omitted]");
            }
            remainder.Append(input.AsSpan(0, read));
        }
        return Write(writer, LogContentRedactor.Sanitize(remainder.ToString()));
    }

    private static long Write(TextWriter writer, ReadOnlySpan<char> content)
    {
        writer.Write(content);
        return OutputEncoding.GetByteCount(content);
    }
}
