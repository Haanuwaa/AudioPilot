using System.Runtime.CompilerServices;

namespace AudioPilot;

/// <summary>
/// Process entry point. Taskbar Jump List actions are handed to an already running instance before WPF loads:
/// a request that only needs one pipe message then skips most of the UI framework's startup cost. Any other
/// launch, or any handoff that does not succeed, continues through the normal application startup unchanged.
/// </summary>
internal static class Program
{
    [STAThread]
    private static void Main(string[] args)
    {
        if (TryForwardShellAction(args))
        {
            Environment.ExitCode = 0;
            return;
        }

        RunApplication();
    }

    internal static bool TryForwardShellAction(string[] args) =>
        TryForwardShellAction(args, static () => new SingleInstanceHelper(isHeadless: false, deferActivationListener: true, enableLogging: false));

    internal static bool TryForwardShellAction(
        string[] args,
        Func<SingleInstanceHelper> createHelper,
        Func<string, string?>? getEnvironmentVariable = null)
    {
        if (!ShellActivation.TryParseArguments(args, out ShellAction action)) return false;
        // Opt-in update lifecycle launches authenticate during normal startup; never shortcut them.
        if ((getEnvironmentVariable ?? Environment.GetEnvironmentVariable)(UpdateProtocol.UpdateLifecycleWire.EnvironmentVariable) != null) return false;
        try
        {
            using SingleInstanceHelper helper = createHelper();
            return helper.TryForwardShellActionToExistingInstance(ShellActivation.ToPayload(action));
        }
        catch (Exception)
        {
            // Normal startup owns recovery, user-facing errors and logging for every unsuccessful handoff.
            return false;
        }
    }

    // Kept out of Main so the JIT does not load WPF types until a normal launch actually needs them.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void RunApplication()
    {
        var app = new App();
        app.InitializeComponent();
        app.Run();
    }
}
