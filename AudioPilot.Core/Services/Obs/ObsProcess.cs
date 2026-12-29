using System.Buffers;
using System.Buffers.Binary;
using System.ComponentModel;
using System.Diagnostics;
using System.Runtime.InteropServices;

namespace AudioPilot.Services.Obs;

internal static partial class ObsProcess
{
    // A process can exit between enumeration and the session/access checks.
    // An incomplete scan proves neither that OBS closed nor that it is unique.
    internal static int? TryFind()
    {
        try { return Find(); }
        catch (Exception ex) when (ex is InvalidOperationException or Win32Exception) { return null; }
    }

    // After Kick only the original process can still own the observed output.
    // Another instance may already be running by the time the first exits.
    internal static async Task WaitForExitAsync(int pid, CancellationToken token)
    {
        while (true)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                using var process = Process.GetProcessById(pid);
                await process.WaitForExitAsync(token).ConfigureAwait(false);
                return;
            }
            catch (ArgumentException) { return; } // Already gone.
            catch (Exception ex) when (ex is InvalidOperationException or Win32Exception)
            {
                // A denied handle alone cannot confirm that the output stopped.
                if (TryFind() is int current && current >= 0 && current != pid) return;
                await Task.Delay(TimeSpan.FromSeconds(5), token).ConfigureAwait(false);
            }
        }
    }

    private static int Find()
    {
        using var current = Process.GetCurrentProcess();
        int session = current.SessionId;
        int found = 0;
        return Unique("obs64") && Unique("obs32") ? found : -1;

        bool Unique(string name)
        {
            Process[] processes = Process.GetProcessesByName(name);
            try
            {
                foreach (var process in processes)
                {
                    if (process.SessionId != session || process.HasExited) continue;
                    if (found != 0) return false;
                    found = process.Id;
                }
                return true;
            }
            finally { foreach (var process in processes) process.Dispose(); }
        }
    }

    // Check the server side of this exact IPv4 loopback connection before
    // sending even the WebSocket handshake. A listening port alone is ambiguous.
    internal static unsafe bool OwnsConnection(int pid, int port, int clientPort)
    {
        uint size = 0;
        const uint insufficient = 122, ipv4 = 2, ownerPidConnections = 4;
        if (GetExtendedTcpTable(null, ref size, 0, ipv4, ownerPidConnections, 0) != insufficient ||
            size > 8 * 1024 * 1024) return false;
        size += 4096;
        var buffer = ArrayPool<byte>.Shared.Rent((int)size);
        try
        {
            fixed (byte* data = buffer)
            {
                if (GetExtendedTcpTable(data, ref size, 0, ipv4, ownerPidConnections, 0) != 0) return false;
                int count = *(int*)data;
                if (count < 0 || count > (buffer.Length - 4) / sizeof(TcpRow)) return false;
                var rows = (TcpRow*)(data + 4);
                for (int i = 0; i < count; i++)
                {
                    ref var row = ref rows[i];
                    if (row.State == 5 && row.Pid == pid && row.LocalAddress == 0x0100007F && row.RemoteAddress == 0x0100007F &&
                        BinaryPrimitives.ReverseEndianness((ushort)row.LocalPort) == port &&
                        BinaryPrimitives.ReverseEndianness((ushort)row.RemotePort) == clientPort) return true;
                }
            }
            return false;
        }
        finally { ArrayPool<byte>.Shared.Return(buffer, clearArray: true); }
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TcpRow
    {
        internal int State, LocalAddress, LocalPort, RemoteAddress, RemotePort, Pid;
    }

    [LibraryImport("iphlpapi.dll")]
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    private static unsafe partial uint GetExtendedTcpTable(byte* table, ref uint size, int sort, uint family, uint tableClass, uint reserved);
}
