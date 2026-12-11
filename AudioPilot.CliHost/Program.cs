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
