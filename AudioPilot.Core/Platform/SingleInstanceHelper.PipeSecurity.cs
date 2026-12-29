using System.IO.Pipes;
using System.Runtime.InteropServices;
using Microsoft.Win32.SafeHandles;

namespace AudioPilot.Platform;

public partial class SingleInstanceHelper
{
    internal const uint SecurityMandatoryUntrustedRid = 0x0000;
    internal const uint SecurityMandatoryLowRid = 0x1000;
    internal const uint SecurityMandatoryMediumRid = 0x2000;
    internal const uint SecurityMandatoryHighRid = 0x3000;

    private const uint TokenQuery = 0x0008;
    private const int TokenIntegrityLevelClass = 25;
    private const int ErrorInsufficientBuffer = 122;

    private static readonly Lazy<uint?> CurrentProcessIntegrityLevel = new(
        () => TryReadProcessIntegrityLevel(GetCurrentProcess()),
        LazyThreadSafetyMode.ExecutionAndPublication);

    internal static bool IsCurrentProcessElevated => CurrentProcessIntegrityLevel.Value is >= SecurityMandatoryHighRid;

    /// <summary>
    /// Checks the connected client's Windows session and requires at least the server's mandatory integrity level.
    /// Must be invoked after reading from the pipe so <c>ImpersonateNamedPipeClient</c> can inspect the client token.
    /// </summary>
    internal static bool VerifyClientIntegrity(NamedPipeServerStream server)
    {
        if (!SingleInstanceScope.Current.MatchesClientSession(server)) return false;
        uint? serverRid = CurrentProcessIntegrityLevel.Value;
        uint? clientRid = TryGetClientIntegrityLevel(server.SafePipeHandle);
        return IsClientIntegrityAllowed(serverRid, clientRid);
    }

    internal static bool IsClientIntegrityAllowed(uint? serverRid, uint? clientRid) =>
        serverRid.HasValue && clientRid.HasValue && clientRid.Value >= serverRid.Value;

    private static uint? TryGetClientIntegrityLevel(SafePipeHandle pipeHandle)
    {
        if (!ImpersonateNamedPipeClient(pipeHandle))
        {
            return null;
        }

        IntPtr tokenHandle = IntPtr.Zero;
        try
        {
            if (!OpenThreadToken(GetCurrentThread(), TokenQuery, openAsSelf: true, out tokenHandle))
            {
                return null;
            }

            return TryReadTokenIntegrityLevel(tokenHandle);
        }
        finally
        {
            if (tokenHandle != IntPtr.Zero)
            {
                _ = CloseHandle(tokenHandle);
            }

            if (!RevertToSelf())
            {
                Environment.FailFast("Failed to revert named-pipe client impersonation.");
            }
        }
    }

    private static uint? TryReadProcessIntegrityLevel(IntPtr processHandle)
    {
        if (!OpenProcessToken(processHandle, TokenQuery, out IntPtr tokenHandle))
        {
            return null;
        }

        try
        {
            return TryReadTokenIntegrityLevel(tokenHandle);
        }
        finally
        {
            _ = CloseHandle(tokenHandle);
        }
    }

    private static uint? TryReadTokenIntegrityLevel(IntPtr tokenHandle)
    {
        _ = GetTokenInformation(tokenHandle, TokenIntegrityLevelClass, IntPtr.Zero, 0, out uint requiredLength);
        int queryError = Marshal.GetLastWin32Error();
        if (queryError != ErrorInsufficientBuffer || requiredLength == 0 || requiredLength > 4096)
        {
            return null;
        }

        IntPtr buffer = Marshal.AllocHGlobal((int)requiredLength);
        try
        {
            if (!GetTokenInformation(tokenHandle, TokenIntegrityLevelClass, buffer, requiredLength, out _))
            {
                return null;
            }

            // TOKEN_MANDATORY_LABEL starts with SID_AND_ATTRIBUTES { PSID Sid; DWORD Attributes; }.
            IntPtr sid = Marshal.ReadIntPtr(buffer);
            if (sid == IntPtr.Zero)
            {
                return null;
            }

            IntPtr countPtr = GetSidSubAuthorityCount(sid);
            if (countPtr == IntPtr.Zero)
            {
                return null;
            }

            byte count = Marshal.ReadByte(countPtr);
            if (count == 0)
            {
                return null;
            }

            IntPtr ridPtr = GetSidSubAuthority(sid, (uint)(count - 1));
            return ridPtr == IntPtr.Zero ? null : unchecked((uint)Marshal.ReadInt32(ridPtr));
        }
        finally
        {
            Marshal.FreeHGlobal(buffer);
        }
    }

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr GetCurrentProcess();

    [LibraryImport("kernel32.dll")]
    private static partial IntPtr GetCurrentThread();

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool ImpersonateNamedPipeClient(SafePipeHandle namedPipeHandle);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool RevertToSelf();

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenThreadToken(IntPtr threadHandle, uint desiredAccess, [MarshalAs(UnmanagedType.Bool)] bool openAsSelf, out IntPtr tokenHandle);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool OpenProcessToken(IntPtr processHandle, uint desiredAccess, out IntPtr tokenHandle);

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetTokenInformation(IntPtr tokenHandle, int tokenInformationClass, IntPtr tokenInformation, uint tokenInformationLength, out uint returnLength);

    [LibraryImport("advapi32.dll")]
    private static partial IntPtr GetSidSubAuthorityCount(IntPtr pSid);

    [LibraryImport("advapi32.dll")]
    private static partial IntPtr GetSidSubAuthority(IntPtr pSid, uint nSubAuthority);

    [LibraryImport("kernel32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool CloseHandle(IntPtr hObject);
}
