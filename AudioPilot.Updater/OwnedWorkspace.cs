using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Text.Json;

namespace AudioPilot.Updater;

/// <summary>An isolated updater workspace, never an existing application or data directory.</summary>
internal sealed partial class OwnedWorkspace
{
    private const string Marker = "AudioPilot updater workspace 1";
    internal const int MaximumJsonBytes = 8192;
    private static readonly JsonSerializerOptions JsonOptions = new() { AllowDuplicateProperties = false };
    public string Root { get; }
    internal IUpdateLog? Diagnostics { get; set; }

    public OwnedWorkspace(string root)
    {
        Root = Path.TrimEndingDirectorySeparator(Path.GetFullPath(root));
        if (Root == Path.GetPathRoot(Root)) throw new InvalidOperationException("A drive root cannot be an updater workspace.");
        CheckAncestors(Root);
        string marker = Path.Combine(Root, ".updater");
        if (Directory.Exists(Root) && Directory.EnumerateFileSystemEntries(Root).Any())
        {
            CheckAncestors(marker);
            if (!File.Exists(marker) || new FileInfo(marker).Length > 64 || File.ReadAllText(marker) != Marker)
                throw new InvalidOperationException("Choose an empty updater workspace; existing app folders are not supported.");
        }
        else
        {
            Directory.CreateDirectory(Root);
            using var file = new FileStream(marker, FileMode.CreateNew, FileAccess.Write, FileShare.None);
            file.Write(System.Text.Encoding.UTF8.GetBytes(Marker));
        }
    }

    public string Resolve(string relative)
    {
        string path = Path.GetFullPath(Path.Combine(Root, relative));
        if (!path.StartsWith(Root + Path.DirectorySeparatorChar, StringComparison.OrdinalIgnoreCase))
            throw new InvalidDataException("Path escapes the updater workspace.");
        CheckAncestors(path);
        return path;
    }

    public FileStream Lock() => new(Resolve("update.lock"), FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None);

    // Leave room for the artifact and job fields even when non-ASCII paths expand to JSON escapes.
    internal static bool FitsSource(string source) => source.Length <= 2048 &&
        (source.Length <= 1024 || JsonEncodedText.Encode(source).EncodedUtf8Bytes.Length <= MaximumJsonBytes - 2048);

    public static T ReadJson<T>(string path)
    {
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length > MaximumJsonBytes) throw new InvalidDataException("Oversized updater state.");
        return JsonSerializer.Deserialize<T>(stream, JsonOptions) ?? throw new InvalidDataException("Empty updater state.");
    }

    public static void CheckAncestors(string path)
    {
        for (string? current = path; current != null; current = Path.GetDirectoryName(current))
        {
            if (Path.Exists(current) && (File.GetAttributes(current) & FileAttributes.ReparsePoint) != 0)
                throw new InvalidDataException("Redirected paths are not supported by the updater.");
        }
    }

    public static void WriteJson<T>(string path, T value, string temporarySuffix = ".new")
    {
        string temporary = path + temporarySuffix;
        using (var stream = CreateScratchFile(temporary))
        {
            JsonSerializer.Serialize(stream, value);
            stream.Flush(flushToDisk: true);
        }
        Promote(temporary, path);
    }

    internal static void WriteText(string path, string value)
    {
        string temporary = path + ".new";
        using (var stream = CreateScratchFile(temporary))
        {
            stream.Write(System.Text.Encoding.UTF8.GetBytes(value));
            stream.Flush(flushToDisk: true);
        }
        Promote(temporary, path);
    }

    internal static FileStream CreateScratchFile(string path, int bufferSize = 4096)
    {
        CheckAncestors(path);
        File.Delete(path);
        return new FileStream(path, FileMode.CreateNew, FileAccess.Write, FileShare.None, bufferSize, FileOptions.WriteThrough);
    }

    internal void RecordInstallation(string application)
    {
        string path = Resolve(".updater-installation");
        string owner = "AudioPilot installed updater workspace 1\n" + System.IO.Path.GetFullPath(application) + "\n";
        if (File.Exists(path))
        {
            if (new FileInfo(path).Length > 8192 || !File.ReadAllText(path).Equals(owner, StringComparison.OrdinalIgnoreCase))
                throw new InvalidDataException("The workspace belongs to another installation.");
            return;
        }
        WriteText(path, owner);
    }

    public static void Promote(string temporary, string path)
    {
        CheckAncestors(temporary);
        CheckAncestors(path);
        for (int attempt = 0; ; attempt++)
        {
            if (MoveFileEx(temporary, path, 1 | 8)) return;
            int error = Marshal.GetLastWin32Error();
            if (attempt >= 8 || error is not (5 or 32 or 33))
                throw new Win32Exception(error, "Durable state promotion failed.");
            Thread.Sleep(Math.Min(200, 40 * (attempt + 1)));
        }
    }

    internal static void MoveFileWithRetry(string source, string destination, bool overwrite)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                File.Move(source, destination, overwrite);
                return;
            }
            catch (Exception ex) when (attempt < 8 && IsTransientLockFailure(ex))
            {
                Thread.Sleep(Math.Min(200, 40 * (attempt + 1)));
            }
        }
    }

    internal static void MoveDirectoryWithRetry(string source, string destination)
    {
        for (int attempt = 0; ; attempt++)
        {
            try
            {
                Directory.Move(source, destination);
                return;
            }
            catch (Exception ex) when (attempt < 8 && IsTransientLockFailure(ex))
            {
                Thread.Sleep(Math.Min(200, 40 * (attempt + 1)));
            }
        }
    }

    private static bool IsTransientLockFailure(Exception ex) =>
        ex is UnauthorizedAccessException
        || (ex is IOException && (ex.HResult & 0xFFFF) is 5 or 32 or 33);

    [LibraryImport("kernel32.dll", EntryPoint = "MoveFileExW", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool MoveFileEx(string existing, string destination, uint flags);
}
