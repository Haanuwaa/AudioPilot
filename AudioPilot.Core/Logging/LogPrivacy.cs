using System.Buffers.Binary;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Text.Json;

namespace AudioPilot.Logging
{
    public static class LogPrivacy
    {
        private static int _policyVersion = 1;
        private static readonly byte[] SessionHashKey = RandomNumberGenerator.GetBytes(32);
        private static readonly JsonSerializerOptions RawValueOptions = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

        internal static int PolicyVersion => Volatile.Read(ref _policyVersion);
        public static bool IsRedactionEnabled => (PolicyVersion & 1) != 0;

        public static string Label(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return "<empty>";
            }

            string trimmed = value.Trim();
            if (!IsRedactionEnabled)
            {
                return FormatRawValue(trimmed);
            }

            return RedactedLabel(trimmed);
        }

        internal static string RedactedLabel(string? value) => RedactedLabel(value.AsSpan());

        internal static string RedactedLabel(ReadOnlySpan<char> value) => RedactedLabel(value, SessionHashKey);

        internal static string RedactedLabel(ReadOnlySpan<char> value, ReadOnlySpan<byte> key)
        {
            value = value.Trim();
            if (value.IsEmpty)
            {
                return "<empty>";
            }

            return $"len={value.Length} hash={HashPrefix(value, key):X8}";
        }

        internal static void AppendRedactedLabel(StringBuilder destination, ReadOnlySpan<char> value)
        {
            value = value.Trim();
            if (value.IsEmpty)
                destination.Append("<empty>");
            else
                destination.Append($"len={value.Length} hash={HashPrefix(value, SessionHashKey):X8}");
        }

        /// <summary>Frames opt-in raw values so delimiters and newlines cannot create additional log fields or records.</summary>
        internal static string FormatRawValue(string value) => "raw:" + JsonSerializer.Serialize(value, RawValueOptions);

        public static string Device(string? name) => $"device[{Label(name)}]";
        public static string Process(string? name) => $"process[{Label(name)}]";
        public static string Session(string? displayName) => $"session[{Label(displayName)}]";
        public static string Id(string? id) => $"id[{Label(id)}]";

        public static void ApplySettings(Models.Settings? settings) =>
            ApplyRedaction(settings?.Diagnostics.RedactLogContent ?? true);

        internal static void ApplyRedaction(bool redactLogContent)
        {
            int enabled = redactLogContent ? 1 : 0;
            while (true)
            {
                int current = PolicyVersion;
                if ((current & 1) == enabled || Interlocked.CompareExchange(ref _policyVersion, unchecked(current + 1), current) == current)
                    return;
            }
        }

        internal static byte[] GetSessionHashKeyForTests() => (byte[])SessionHashKey.Clone();

        private static uint HashPrefix(ReadOnlySpan<char> value, ReadOnlySpan<byte> key)
        {
            int byteCount = Encoding.UTF8.GetByteCount(value);
            Span<byte> utf8 = byteCount <= 512 ? stackalloc byte[byteCount] : new byte[byteCount];
            Encoding.UTF8.GetBytes(value, utf8);
            Span<byte> hash = stackalloc byte[HMACSHA256.HashSizeInBytes];
            HMACSHA256.HashData(key, utf8, hash);
            // X8 formats the first four bytes in their original order, including leading zeros.
            return BinaryPrimitives.ReadUInt32BigEndian(hash);
        }
    }
}
