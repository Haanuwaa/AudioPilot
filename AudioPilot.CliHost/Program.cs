using System.Text;
using AudioPilot.Cli;
using AudioPilot.Logging;

namespace AudioPilot.CliHost
{
    internal static class Program
    {
#if AUDIOPILOT_CLI_ENGINEERING
        private const string ForceHeadlessFailureEnvVar = "AUDIOPILOT_TEST_FORCE_HEADLESS_FAILURE";
#endif

        private static int Main(string[] args)
        {
            Environment.SetEnvironmentVariable("AUDIOPILOT_DISABLE_CONSOLE_LOGGING", "1");
            try
            {
                bool interactive = !Console.IsOutputRedirected && !Console.IsErrorRedirected;
                // On Windows the UTF-16 console writer uses WriteConsoleW without changing the shared code page.
                if (OperatingSystem.IsWindows() && (!Console.IsOutputRedirected || !Console.IsErrorRedirected))
                    Console.OutputEncoding = Encoding.Unicode;
                // Native forwarding writes UTF-8. Keep redirected managed output identical without
                // changing the code page of the caller's console or emitting a byte order mark.
                if (Console.IsOutputRedirected && Console.Out.Encoding.CodePage != Encoding.UTF8.CodePage)
                    Console.SetOut(new StreamWriter(Console.OpenStandardOutput(), new UTF8Encoding(false)) { AutoFlush = true });
                if (Console.IsErrorRedirected && Console.Error.Encoding.CodePage != Encoding.UTF8.CodePage)
                    Console.SetError(new StreamWriter(Console.OpenStandardError(), new UTF8Encoding(false)) { AutoFlush = true });
                if (!CliLanguage.TrySelect(ref args, interactive, SettingsService.ReadCliLanguage, out string language))
                {
                    bool json = CliHostUtilities.PrefersJson(args);
                    using var errorLanguage = CliLanguage.Use(interactive && !json
                        ? Localization.LocalizationService.NormalizeLanguage(SettingsService.ReadCliLanguage()) : "en");
                    string codes = string.Join(", ", Localization.LocalizationService.Languages.Select(option => option.Code));
                    CliHostUtilities.WriteCliError(json ? Console.Out : Console.Error, 2, "invalid-usage",
                        $"Invalid --lang. Use one of: {codes}", json, includeUsage: false);
                    return 2;
                }

                using var scope = CliLanguage.Use(language);
                return CliHostProcessBoundary.Execute(
                    args,
                    Console.Error,
                    () => ExecuteCore(args),
                    logFailureMetadata: null,
                    Console.Out,
                    logFailure: (metadata, exception) =>
                    {
                        Logger logger = Logger.Instance;
                        CliHostRuntime.ApplyReadOnlyLogPolicy(logger);
                        logger.Error("CliHost", metadata, nameof(Main), exception);
                    });
            }
            finally
            {
                Logger.DisposeInstanceIfCreated();
            }
        }

        private static int ExecuteCore(string[] args)
        {
#if AUDIOPILOT_CLI_ENGINEERING
            if (CliDocsMaintenance.TryHandle(args, Console.Out, Console.Error, out int maintenanceExitCode))
            {
                return maintenanceExitCode;
            }
#endif

            if (args.Length > 0 && string.Equals(args[0].Trim(), "watch", StringComparison.OrdinalIgnoreCase))
            {
                if (args.Length == 2 && args[1].Trim().ToLowerInvariant() is "help" or "--help" or "-h")
                {
                    Console.WriteLine(CliCommand.GetHelpText("watch"));
                    return 0;
                }
                using var stop = new CancellationTokenSource();
                void Cancel(object? sender, ConsoleCancelEventArgs e) { e.Cancel = true; stop.Cancel(); }
                Console.CancelKeyPress += Cancel;
                try
                {
                    int code = AudioPilot.Cli.WatchStream.ListenAsync(AudioPilot.Cli.WatchStream.Name, args, Console.Out, stop.Token).GetAwaiter().GetResult();
                    if (code == 2) Console.Error.WriteLine(AudioPilot.Cli.WatchStream.Usage);
                    if (code == 3) Console.Error.WriteLine(CliMessages.Localize("AudioPilot watch disconnected. Start the desktop app first."));
                    return code;
                }
                finally { Console.CancelKeyPress -= Cancel; }
            }

            return CliHostRuntime.Execute(
                args,
                new CliHostRuntimeDependencies(
                    () => new SingleInstanceHelperAdapter(),
                    () => new LocalHeadlessCommandRunnerAdapter(),
                    ShouldForceHeadlessFailure,
                    Console.Out,
                    Console.Error));
        }

        private static bool ShouldForceHeadlessFailure()
        {
#if AUDIOPILOT_CLI_ENGINEERING
            string? value = Environment.GetEnvironmentVariable(ForceHeadlessFailureEnvVar);
            return string.Equals(value, "1", StringComparison.Ordinal);
#else
            return false;
#endif
        }

    }
}
