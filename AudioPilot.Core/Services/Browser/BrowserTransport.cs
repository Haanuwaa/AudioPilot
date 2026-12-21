using System.Buffers.Binary;
using System.Runtime.InteropServices;
using System.Security;
using Microsoft.Win32;
using Microsoft.Win32.SafeHandles;

namespace AudioPilot.Services.Browser;

// Shared by the app and standalone native host. Forward the native messaging frame
// unchanged over the dedicated pipe. The CLI can query selected media metadata,
// but it never accepts native messaging frames or provides a browser connection.
internal static partial class BrowserTransport
{
    internal static string PipeName => SingleInstanceScope.Current.Qualify("AudioPilot.Browser.1");
    internal const int MaxPayload = 128 * 1024;
    internal const int MaxCommand = 1024;
    internal const string ChromeId = "hniclfljlhijggfocndcmmhjfoghnjhf";
    internal const string ChromiumOrigin = "chrome-extension://" + ChromeId + "/";
    internal const string GeckoId = "audiopilot@haanuwaa.github.io";

    internal static IReadOnlyList<string> Vendors { get; } = [@"Microsoft\Edge", @"Google\Chrome", "Mozilla"];
    internal static string Registration(string vendor) => $@"Software\{vendor}\NativeMessagingHosts\com.audiopilot.browser";

    internal static string ManifestName(string vendor) => vendor == "Mozilla" ? "audiopilot.gecko.json" : "audiopilot.chromium.json";
    internal const string Application = "AudioPilotApplication";
    internal const string Installer = @"Software\Haanuwaa\AudioPilot";
    internal const string HostName = "AudioPilot.BrowserHost.exe";

    internal static string? Literal(RegistryKey key, string name) =>
        key.GetValue(name, null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string value &&
        key.GetValueKind(name) == RegistryValueKind.String ? value : null;

    internal static bool CompleteHost(string host) =>
        File.Exists(host) && File.Exists(Path.ChangeExtension(host, "dll")) &&
        File.Exists(Path.ChangeExtension(host, "runtimeconfig.json")) && File.Exists(Path.ChangeExtension(host, "deps.json"));

    // Both registration paths (MSI and standalone) create the same three entries.
    // A partial write, failed removal or mixed pairing must never authorize a pipe.
    internal static string? PairedImage(bool isHost)
    {
        try
        {
            using var root = RegistryKey.OpenBaseKey(RegistryHive.CurrentUser, RegistryView.Registry64);
            return PairedImage(root, Environment.ProcessPath, isHost);
        }
        catch (Exception ex) when (ex is SecurityException or UnauthorizedAccessException or IOException or ArgumentException) { }
        return null;
    }

    internal static string? PairedImage(RegistryKey root, string? process, bool isHost)
    {
        using var installer = root.OpenSubKey(Installer);
        if (installer == null || Literal(installer, "InstallFolder") is not { } folder || !IsLocal(folder)) return null;
        string app = Path.Combine(folder, "AudioPilot.exe");
        if (!isHost && !Same(process, app)) return null;

        string? host = null;
        foreach (string vendor in Vendors)
        {
            using var key = root.OpenSubKey(Registration(vendor));
            if (key == null || !Same(Literal(key, Application), app) || Literal(key, "") is not { } file ||
                !Same(Path.GetFileName(file), ManifestName(vendor))) return null;
            if (host == null)
            {
                if (!IsLocal(file)) return null;
                host = Path.Combine(Path.GetDirectoryName(file)!, HostName);
                if (isHost && !Same(process, host)) return null;
                if (Same(host, Path.Combine(folder, HostName)) && !Same(Literal(installer, "BrowserHost"), host)) return null;
            }
            if (!Same(file, Path.Combine(Path.GetDirectoryName(host)!, ManifestName(vendor))) || !File.Exists(file)) return null;
        }
        if (host == null || !CompleteHost(host) || !File.Exists(app)) return null;
        return isHost ? app : host;
    }

    private static bool Same(string? left, string right) => string.Equals(left, right, StringComparison.OrdinalIgnoreCase);

    internal static bool IsLocal(string value) => Path.IsPathFullyQualified(value)
        && char.IsAsciiLetter(value[0]) && value[1] == ':' && new DriveInfo(value[..3]).DriveType == DriveType.Fixed;

    // MainModule can fail across x86/x64 boundaries. Query the actual local
    // process image through a limited-access handle, without trusting a payload field.
    internal static unsafe bool MatchesProcess(uint pid, string expected)
    {
        if (!ProcessIdToSessionId(pid, out int session) || session != SingleInstanceScope.Current.SessionId) return false;
        using var process = OpenProcess(0x1000, false, pid);
        if (process.IsInvalid) return false;
        int length = 1024;
        char* buffer = stackalloc char[length];
        return QueryFullProcessImageNameW(process, 0, buffer, ref length)
            && new ReadOnlySpan<char>(buffer, length).Equals(expected, StringComparison.OrdinalIgnoreCase);
    }

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ProcessIdToSessionId(uint pid, out int session);

    [LibraryImport("kernel32.dll")]
    private static partial SafeProcessHandle OpenProcess(uint access, [MarshalAs(UnmanagedType.Bool)] bool inherit, uint pid);

    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool QueryFullProcessImageNameW(SafeProcessHandle process, uint flags, char* file, ref int length);

    internal static bool ValidCaller(string[] args) =>
        (args.Length is 1 or 2 && args[0] == ChromiumOrigin &&
            (args.Length == 1 || args[1].StartsWith("--parent-window=", StringComparison.Ordinal)))
        || (args.Length == 2 && args[1] == GeckoId && Path.IsPathFullyQualified(args[0]) &&
            Path.GetFileName(args[0]).Equals("audiopilot.gecko.json", StringComparison.OrdinalIgnoreCase));

    internal static int Size(ReadOnlySpan<byte> prefix, int limit)
    {
        int length = BinaryPrimitives.ReadInt32LittleEndian(prefix);
        return length > 0 && length <= limit ? length : throw new InvalidDataException();
    }
}
