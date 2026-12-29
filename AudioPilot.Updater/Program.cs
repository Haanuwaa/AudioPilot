namespace AudioPilot.Updater;

internal static partial class Program
{
    public static async Task<int> Main(string[] args)
    {
        try
        {
            if (args is ["build-portable-delta", var baseline, var target, var version, var output])
            {
                using var cancel = new CancellationTokenSource();
                void OnCancel(object? sender, ConsoleCancelEventArgs eventArgs) { eventArgs.Cancel = true; cancel.Cancel(); }
                Console.CancelKeyPress += OnCancel;
                try { await PortableDelta.CreateAsync(baseline, target, version, output, cancel.Token); }
                finally { Console.CancelKeyPress -= OnCancel; }
                return 0;
            }
            if (args is ["verify-artifact-publisher", var profile, .. var signedFiles] && signedFiles.Length > 0)
            {
                if (UpdateProtocol.UpdateClientPolicy.Current is { } embedded && embedded.ArtifactSigningProfileSha256 != profile)
                    throw new InvalidDataException("The requested profile differs from this build.");
                foreach (string file in signedFiles) Trust.WindowsUpdatePublisher.VerifyArtifactFile(file, profile);
                Console.WriteLine("Verified timestamped Azure Artifact Signing publisher.");
                return 0;
            }
            if (args is ["pilot-launch", var root, .. var forwarded])
            {
                AudioPilot.UpdateProtocol.UpdateClientPolicy.RequirePackaged();
                AudioPilot.UpdateProtocol.UpdateClientPolicy.RequireUnelevated();
                return await PortableLauncher.RunAsync(new OwnedWorkspace(root), arguments: forwarded);
            }
#if AUDIOPILOT_UPDATE_ENGINEERING
            if (await TryRunValidationCommandAsync(args) is int exitCode) return exitCode;
#endif
            Console.Error.WriteLine("Open the packaged updater from AudioPilot Settings.");
            return 2;
        }
        catch (Exception error)
        {
            if (args is ["pilot-launch", ..])
            {
                int code = AudioPilot.UpdateProtocol.PortableLaunchFailure.ExitCode(error);
                try { Console.Error.WriteLine($"AudioPilot startup failed (code {code}; {error.GetType().Name}; HRESULT 0x{error.HResult:X8})."); }
                catch (IOException) { }
                return code;
            }
            Console.Error.WriteLine(error);
            return 1;
        }
    }
}
