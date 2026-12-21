using System.IO.Pipes;
using System.Runtime.InteropServices;
using System.Security.Principal;
using AudioPilot.Services.Browser;
using Microsoft.Win32.SafeHandles;

namespace AudioPilot.BrowserHost;

internal static partial class Program
{
    [LibraryImport("kernel32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetNamedPipeServerProcessId(SafePipeHandle pipe, out uint pid);

    // Native messaging dedicates a child process and its standard handles to one
    // connection. Return as soon as either side closes, including when the other
    // pump is blocked on a synchronous Windows standard handle.
    private static async Task<int> Main(string[] args)
    {
        if (!BrowserTransport.ValidCaller(args) || !Console.IsInputRedirected || !Console.IsOutputRedirected) return 2;
        try
        {
            using var pipe = new NamedPipeClientStream(".", BrowserTransport.PipeName, PipeDirection.InOut,
                PipeOptions.CurrentUserOnly | PipeOptions.Asynchronous, TokenImpersonationLevel.Identification);
            pipe.Connect(300);
            if (!SingleInstanceScope.Current.MatchesServerSession(pipe) ||
                !GetNamedPipeServerProcessId(pipe.SafePipeHandle, out uint pid) ||
                BrowserTransport.PairedImage(isHost: true) is not { } app ||
                !BrowserTransport.MatchesProcess(pid, app)) return 3;

            Task upstream = Task.Run(() => CopyFrames(Console.OpenStandardInput(), pipe, BrowserTransport.MaxPayload));
            Task downstream = Task.Run(() => CopyFrames(pipe, Console.OpenStandardOutput(), BrowserTransport.MaxCommand));
            await (await Task.WhenAny(upstream, downstream).ConfigureAwait(false)).ConfigureAwait(false);
            return 0;
        }
        catch (Exception ex) when (ex is IOException or TimeoutException or InvalidDataException or UnauthorizedAccessException
            or ArgumentException or InvalidOperationException)
        {
            // Stderr can land in browser logs. Never include payload or exception text.
            return 3;
        }
    }

    private static void CopyFrames(Stream source, Stream destination, int limit)
    {
        byte[] frame = new byte[limit + 4];
        while (true)
        {
            int count = source.ReadAtLeast(frame.AsSpan(0, 4), 4, throwOnEndOfStream: false);
            if (count == 0) return;
            if (count != 4) throw new InvalidDataException();
            int size = BrowserTransport.Size(frame, limit) + 4;
            source.ReadExactly(frame, count, size - count);
            destination.Write(frame, 0, size);
            destination.Flush();
        }
    }
}
