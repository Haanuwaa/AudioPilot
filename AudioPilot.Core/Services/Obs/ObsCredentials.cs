using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text;

namespace AudioPilot.Services.Obs;

// Device-local, per-user and per-profile. No secret or connection settings
// enter portable data, settings backups, CLI output or diagnostic exports.
internal static partial class ObsCredentials
{
    private const int NotFound = 1168;
    private const uint Generic = 1;
    private static readonly string Target = "AudioPilot/OBS/" + Convert.ToHexString(SHA256.HashData(
        Encoding.UTF8.GetBytes(AppDataPaths.ResolveProfile().Primary.ToUpperInvariant())));

    internal static unsafe (int Port, string Password)? Read()
    {
        if (!CredReadW(Target, Generic, 0, out Credential* credential))
        {
            if (Marshal.GetLastPInvokeError() == NotFound) return null;
            throw new InvalidOperationException();
        }
        try
        {
            if (credential->Blob == null || credential->Size is < 2 or > 2048 || credential->Size % 2 != 0 ||
                !int.TryParse(Marshal.PtrToStringUni((nint)credential->User), out int port) || port is < 1 or > 65535)
                throw new InvalidOperationException();
            var password = new ReadOnlySpan<char>(credential->Blob, (int)credential->Size / 2);
            if (password.Contains('\0')) throw new InvalidOperationException();
            return (port, password.ToString());
        }
        finally
        {
            if (credential->Blob != null && credential->Size is > 0 and <= 2048)
                CryptographicOperations.ZeroMemory(new Span<byte>(credential->Blob, (int)credential->Size));
            CredFree(credential);
        }
    }

    internal static unsafe void Save(int port, string password)
    {
        fixed (char* target = Target, user = port.ToString(System.Globalization.CultureInfo.InvariantCulture), blob = password)
        {
            var value = new Credential
            {
                Type = Generic,
                TargetName = target,
                User = user,
                Blob = blob,
                Size = (uint)password.Length * 2,
                Persist = 2,
            };
            if (!CredWriteW(&value, 0)) throw new InvalidOperationException();
        }
    }

    internal static void Delete()
    {
        if (!CredDeleteW(Target, Generic, 0) && Marshal.GetLastPInvokeError() != NotFound)
            throw new InvalidOperationException();
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct Credential
    {
        internal uint Flags, Type;
        internal char* TargetName, Comment;
        internal long LastWritten;
        internal uint Size;
        internal char* Blob;
        internal uint Persist, AttributeCount;
        internal nint Attributes;
        internal char* Alias, User;
    }

    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool CredReadW(string name, uint type, uint flags, out Credential* result);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static unsafe partial bool CredWriteW(Credential* credential, uint flags);

    [LibraryImport("advapi32.dll", SetLastError = true, StringMarshalling = StringMarshalling.Utf16)]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CredDeleteW(string name, uint type, uint flags);

    [LibraryImport("advapi32.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static unsafe partial void CredFree(Credential* credential);
}
