using System.Security.Cryptography;
using System.Text;
using AudioPilot.Models;
using AudioPilot.UpdateProtocol;

namespace AudioPilot.Services.Configuration;

/// <summary>Writes stable device references and suppresses only successfully persisted, unchanged exports.</summary>
internal sealed class DeviceReferenceFileWriter(Action<string, string> writeFile)
{
    private const string Title = "AudioPilot device reference";
    private const string Description = "Generated from the current device inventory. Editing this file does not change settings.";
    private const string HashedNotice = "IDs are hashed; device names remain visible. Hashed IDs cannot be used as CLI device selectors.";
    private const string PlaintextNotice = "Format: endpoint ID | device name. IDs and names may identify your devices.";
    private readonly Lock _gate = new();

    public bool WriteIfChanged(string path, IEnumerable<CycleDevice> outputDevices, IEnumerable<CycleDevice> inputDevices, bool anonymizeIds)
    {
        lock (_gate)
        {
            var content = new StringBuilder(512);
            content.AppendLine(Title);
            content.AppendLine(Description);
            content.AppendLine(anonymizeIds ? HashedNotice : PlaintextNotice);
            content.AppendLine("Stable ID is included when Windows provides one. Use a redacted diagnostic bundle for support.");
            content.AppendLine();
            AppendDevices(content, "OUTPUT", outputDevices, anonymizeIds);
            content.AppendLine();
            AppendDevices(content, "INPUT", inputDevices, anonymizeIds);
            string text = content.ToString();
            // Check the directory chain before opening an existing file for comparison, too.
            if (UpdatePathSecurity.HasRedirectedAncestor(path))
                throw new IOException("Redirected device reference path.");
            if (MatchesFile(path, text)) return false;

            writeFile(path, text);
            return true;
        }
    }

    // A portable copy can share its directory with unrelated files. Never claim one by filename alone.
    internal static DeviceReferenceFileMode? ReadMode(string path)
    {
        if (UpdatePathSecurity.HasRedirectedAncestor(path) || !File.Exists(path)) return null;
        using var reader = OpenReference(path);
        Span<char> header = stackalloc char[256];
        return ParseMode(header[..reader.ReadBlock(header)]);
    }

    private static DeviceReferenceFileMode? ParseMode(ReadOnlySpan<char> header)
    {
        var lines = header.EnumerateLines();
        if (!lines.MoveNext() || !lines.Current.SequenceEqual(Title)
            || !lines.MoveNext() || !lines.Current.SequenceEqual(Description)
            || !lines.MoveNext()) return null;
        return lines.Current switch
        {
            HashedNotice => DeviceReferenceFileMode.Hashed,
            PlaintextNotice => DeviceReferenceFileMode.Plaintext,
            _ => null,
        };
    }

    private static StreamReader OpenReference(string path) =>
        new(new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read | FileShare.Delete, bufferSize: 1));

    private static bool MatchesFile(string path, string text)
    {
        if (!File.Exists(path)) return false;
        using var reader = OpenReference(path);
        Span<char> buffer = stackalloc char[1024];
        int count = reader.ReadBlock(buffer);
        if (ParseMode(buffer[..count]) == null) throw new IOException("Unrecognized device reference file.");
        int offset = 0;
        while (count > 0)
        {
            if (count > text.Length - offset || !buffer[..count].SequenceEqual(text.AsSpan(offset, count))) return false;
            offset += count;
            count = reader.ReadBlock(buffer);
        }
        return offset == text.Length;
    }

    private static void AppendDevices(StringBuilder content, string direction, IEnumerable<CycleDevice> devices, bool anonymizeIds)
    {
        content.AppendLine($"[{direction} DEVICES]");
        content.AppendLine();
        foreach (CycleDevice device in devices
            .Where(static device => device != null && !string.IsNullOrWhiteSpace(device.Id))
            .OrderBy(static device => device.Id, StringComparer.OrdinalIgnoreCase)
            .ThenBy(static device => device.Id, StringComparer.Ordinal)
            .ThenBy(static device => device.Name, StringComparer.Ordinal)
            .ThenBy(static device => device.StableId, StringComparer.Ordinal))
        {
            AppendId(content, device.Id, anonymizeIds);
            content.Append(" | ").AppendLine(SingleLine(device.Name));
            if (!string.IsNullOrEmpty(device.StableId))
            {
                content.Append("  Stable ID: ");
                AppendId(content, device.StableId, anonymizeIds);
                content.AppendLine();
            }
        }
    }

    private static void AppendId(StringBuilder content, string id, bool anonymizeIds)
    {
        if (!anonymizeIds)
        {
            content.Append(SingleLine(id));
            return;
        }

        Span<byte> bytes = stackalloc byte[512];
        Span<byte> hash = stackalloc byte[SHA256.HashSizeInBytes];
        if (Encoding.UTF8.TryGetBytes(id, bytes, out int written)) SHA256.HashData(bytes[..written], hash);
        else SHA256.HashData(Encoding.UTF8.GetBytes(id), hash);
        Span<char> hex = stackalloc char[20];
        Convert.TryToHexString(hash[..10], hex, out _);
        content.Append("sha256:").Append(hex);
    }

    private static string SingleLine(string? value) =>
        value?.Replace('\r', ' ').ReplaceLineEndings(" ") ?? string.Empty;
}
