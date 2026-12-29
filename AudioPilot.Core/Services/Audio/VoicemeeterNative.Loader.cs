using System.Runtime.InteropServices;
using System.Security.Cryptography.X509Certificates;
using Microsoft.Win32;

namespace AudioPilot.Services.Audio;

internal static partial class VoicemeeterNative
{
    private const string UninstallKey = @"SOFTWARE\Microsoft\Windows\CurrentVersion\Uninstall\VB:Voicemeeter {17359A74-1236-5467}";
    private static readonly RegistryView[] Views = [RegistryView.Registry32, RegistryView.Registry64];

    internal static bool IsRegistered()
    {
        try
        {
            foreach (RegistryView view in Views)
            {
                using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var key = machine.OpenSubKey(UninstallKey);
                if (key != null) return true;
            }
        }
        catch (Exception)
        {
            // Optional feature. Windows routing must remain usable with restricted registry access.
        }
        return false;
    }

    internal static VoicemeeterObservation Inspect()
    {
        string? library = RuntimeInformation.ProcessArchitecture switch
        {
            Architecture.X64 => "VoicemeeterRemote64.dll",
            Architecture.X86 => "VoicemeeterRemote.dll",
            _ => null
        };
        if (library == null) return new(VoicemeeterStatus.Unsupported);

        try
        {
            List<string> registrations = [];
            List<string> roots = [];
            foreach (RegistryView view in Views)
            {
                using var machine = RegistryKey.OpenBaseKey(RegistryHive.LocalMachine, view);
                using var key = machine.OpenSubKey(UninstallKey);
                if (key != null)
                {
                    if (key.GetValueKind("UninstallString") != RegistryValueKind.String ||
                        key.GetValue("UninstallString") is not string registered)
                        return new(VoicemeeterStatus.Untrusted);
                    registrations.Add(registered);
                }
                using var windows = machine.OpenSubKey(@"SOFTWARE\Microsoft\Windows\CurrentVersion");
                if (windows?.GetValue("ProgramFilesDir", null, RegistryValueOptions.DoNotExpandEnvironmentNames) is string root)
                    roots.Add(root);
            }
            if (registrations.Count == 0) return new(VoicemeeterStatus.NotInstalled);
            string? folder = RegisteredFolder(registrations, roots);
            if (folder == null) return new(VoicemeeterStatus.Untrusted);
            string path = Path.Combine(folder, library);
            if (!File.Exists(path)) return new(VoicemeeterStatus.Unavailable);
            for (string? part = path; part != null; part = Path.GetDirectoryName(part))
                if ((File.GetAttributes(part) & FileAttributes.ReparsePoint) != 0) return new(VoicemeeterStatus.Untrusted);

            // Keep the verified file open without delete or write sharing until unload.
            using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            if (!TrustedPublisher(path, input)) return new(VoicemeeterStatus.Untrusted);
            nint module = LoadLibraryEx(path, 0, (uint)DllImportSearchPath.System32);
            if (module == 0) return new(VoicemeeterStatus.Unavailable);
            try
            {
                return Read(new Remote(module), Thread.Sleep);
            }
            finally
            {
                NativeLibrary.Free(module);
            }
        }
        catch (Exception)
        {
            // No native errors, private paths or configuration details in reports or logs.
            return new(VoicemeeterStatus.Unavailable);
        }
    }

    internal static string? RegisteredFolder(IEnumerable<string> registrations, IEnumerable<string> roots)
    {
        // HKLM's uninstall string is a location hint only. Never run it or use its filename.
        string? match = null;
        foreach (string registration in registrations)
        {
            string path = registration;
            if (path.Length > 1 && path[0] == '"' && path[^1] == '"') path = path[1..^1];
            if (!path.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ||
                path.Contains('"') || path.Contains('/') || path.Contains(@"..", StringComparison.Ordinal))
                return null;
            string? folder = Path.GetDirectoryName(path);
            if (folder == null || folder.Length < 4 || !char.IsAsciiLetter(folder[0]) || folder[1] != ':' ||
                folder[2] != '\\' || path.AsSpan(2).Contains(':') || !Path.IsPathFullyQualified(path)) return null;
            if (!roots.Any(root => string.Equals(folder, Path.Combine(root, "VB", "Voicemeeter"), StringComparison.OrdinalIgnoreCase)) ||
                (match != null && !string.Equals(match, folder, StringComparison.OrdinalIgnoreCase)))
                return null;
            match = folder;
        }
        return match;
    }

    // Check the actual Authenticode signer using Windows' cached trust data. Never start a
    // certificate download or interactive prompt just because the user expanded a report.
    private static unsafe bool TrustedPublisher(string path, FileStream input)
    {
        const uint noRevocation = 0x10, cacheOnly = 0x1000, disableMd2Md4 = 0x2000;
        var action = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
        fixed (char* name = path)
        {
            var file = new TrustFile
            {
                Size = (uint)sizeof(TrustFile),
                Path = (nint)name,
                Handle = input.SafeFileHandle.DangerousGetHandle()
            };
            var data = new TrustData
            {
                Size = (uint)sizeof(TrustData),
                Ui = 2,
                Choice = 1,
                File = (nint)(&file),
                StateAction = 1,
                Flags = noRevocation | cacheOnly | disableMd2Md4
            };
            try
            {
                if (WinVerifyTrust(-1, ref action, ref data) != 0 || data.State == 0) return false;
                nint provider = WTHelperProvDataFromStateData(data.State);
                if (provider == 0) return false;
                nint signer = WTHelperGetProvSignerFromChain(provider, 0, 0, 0);
                if (signer == 0) return false;
                nint chain = WTHelperGetProvCertFromChain(signer, 0);
                if (chain == 0) return false;
                var certificate = Marshal.PtrToStructure<ProviderCertificate>(chain);
                if (certificate.Certificate == 0) return false;
                using var leaf = new X509Certificate2(certificate.Certificate);
                return leaf.GetNameInfo(X509NameType.SimpleName, false) == "BUREL VINCENT Entrepreneur individuel";
            }
            finally
            {
                data.StateAction = 2;
                _ = WinVerifyTrust(-1, ref action, ref data);
                GC.KeepAlive(input);
            }
        }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustFile { public uint Size; public nint Path, Handle, Subject; }
    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public uint Size;
        public nint Policy, Sip;
        public uint Ui, Revocation, Choice;
        public nint File;
        public uint StateAction;
        public nint State, Url;
        public uint Flags, Context;
        public nint SignatureSettings;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ProviderCertificate { public uint Size; public nint Certificate; }

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("kernel32.dll", EntryPoint = "LoadLibraryExW", StringMarshalling = StringMarshalling.Utf16)]
    private static partial nint LoadLibraryEx(string path, nint file, uint flags);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("wintrust.dll")]
    private static partial int WinVerifyTrust(nint window, ref Guid action, ref TrustData data);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("wintrust.dll")]
    private static partial nint WTHelperProvDataFromStateData(nint state);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("wintrust.dll")]
    private static partial nint WTHelperGetProvSignerFromChain(nint provider, uint index, int counterSigner, uint counterIndex);

    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("wintrust.dll")]
    private static partial nint WTHelperGetProvCertFromChain(nint signer, uint index);
}
