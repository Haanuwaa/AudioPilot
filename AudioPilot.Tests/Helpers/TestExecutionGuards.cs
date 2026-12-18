using System.Runtime.ExceptionServices;
using System.Windows;
using System.Windows.Threading;
using NAudio.CoreAudioApi;

namespace AudioPilot.Tests.Helpers;

internal static class TestCategories
{
    internal const string Name = "Category";
    internal const string Execution = "Execution";
    internal const string Pure = "Pure";
    internal const string Integration = "Integration";
    internal const string VisualWpf = "VisualWpf";
    internal const string Stress = "Stress";
    internal const string HardwareSoak = "HardwareSoak";
}

internal static class TestExecutionGuards
{
    private const string IntegrationEnvVar = "AUDIOPILOT_RUN_INTEGRATION";
    private const string AudioHardwareEnvVar = "AUDIOPILOT_RUN_AUDIO_HARDWARE";
    private const string StressEnvVar = "AUDIOPILOT_RUN_STRESS";
    private const string VisualWpfEnvVar = "AUDIOPILOT_RUN_VISUAL_WPF";
    private const string RequireIntegrationHardwareEnvVar = "AUDIOPILOT_REQUIRE_INTEGRATION_HARDWARE";
    private const string HardwareSoakEnvVar = "AUDIOPILOT_RUN_HARDWARE_SOAK";
    private const string ShowWindowsEnvVar = "AUDIOPILOT_TEST_SHOW_WINDOWS";

    internal static bool ShouldRunIntegration() =>
        OperatingSystem.IsWindows() && IsTruthyEnvironmentVariable(IntegrationEnvVar);

    internal static bool ShouldRunAudioHardware() =>
        ShouldRunIntegration() && IsTruthyEnvironmentVariable(AudioHardwareEnvVar);

    internal static bool ShouldRunStress() =>
        OperatingSystem.IsWindows() && IsTruthyEnvironmentVariable(StressEnvVar);

    internal static bool ShouldRunHardwareSoak() =>
        ShouldRunAudioHardware() && ShouldRunStress() && IsTruthyEnvironmentVariable(HardwareSoakEnvVar);

    internal static bool ShouldRunVisualWpfIntegration() =>
        ShouldRunIntegration() && IsTruthyEnvironmentVariable(VisualWpfEnvVar) && ShouldShowTestWindows();

    internal static bool ShouldRequireIntegrationHardware() =>
        OperatingSystem.IsWindows() && IsTruthyEnvironmentVariable(RequireIntegrationHardwareEnvVar);

    internal static bool ShouldShowTestWindows() =>
        OperatingSystem.IsWindows() && IsTruthyEnvironmentVariable(ShowWindowsEnvVar);

    internal static string GetAudioHardwareSkipReason() =>
        $"Real audio test disabled. These tests can change mute, devices, playback, or recording. Use -Category integration -AllowHardwareAudio, or explicitly set {IntegrationEnvVar}=1 and {AudioHardwareEnvVar}=1.";

    internal static string GetStressSkipReason() =>
        $"Stress test disabled. Set {StressEnvVar}=1 to enable.";

    internal static string GetHardwareSoakSkipReason() =>
        $"Hardware soak disabled. Use -Category hardware-soak -AllowHardwareAudio, or explicitly set {IntegrationEnvVar}=1, {AudioHardwareEnvVar}=1, {StressEnvVar}=1, and {HardwareSoakEnvVar}=1.";

    internal static string GetVisualWpfSkipReason() =>
        $"Visual WPF integration test disabled. Use -Category visual -AllowDesktopInteraction, or explicitly set {IntegrationEnvVar}=1, {VisualWpfEnvVar}=1, and {ShowWindowsEnvVar}=1.";

    internal static bool RequireStressEnabled(string scopeName)
    {
        if (ShouldRunStress())
        {
            return true;
        }

        Console.WriteLine($"[{scopeName}] {GetStressSkipReason()}");
        return false;
    }

    internal static bool RequireAudioHardwareEnabled(string scopeName)
    {
        if (ShouldRunAudioHardware())
        {
            return true;
        }

        Console.WriteLine($"[{scopeName}] {GetAudioHardwareSkipReason()}");
        return false;
    }

    internal static bool RequireVisualWpfIntegrationEnabled(string scopeName)
    {
        if (ShouldRunVisualWpfIntegration())
        {
            return true;
        }

        Console.WriteLine($"[{scopeName}] {GetVisualWpfSkipReason()}");
        return false;
    }

    internal static bool ReportOptionalIntegrationPrerequisite(string scopeName, string message)
    {
        Assert.Skip($"[{scopeName}] {message} Optional integration hardware is unavailable on this environment.");
        return false;
    }

    internal static bool RequireDefaultAudioEndpoints(string scopeName, params (DataFlow Flow, Role Role)[] endpoints)
        => ComThreadingHelper.RunOnCoreAudioThread(() =>
        {
            using var enumerator = new MMDeviceEnumerator();
            return RequireAudioEndpointPrerequisite(scopeName, () =>
            {
                foreach (var (flow, role) in endpoints)
                {
                    using var endpoint = enumerator.GetDefaultAudioEndpoint(flow, role);
                }
            }, ShouldRequireIntegrationHardware());
        });

    internal static bool RequireAudioEndpointPrerequisite(string scopeName, Action probe, bool requireHardware)
    {
        try
        {
            probe();
            return true;
        }
        catch (CoreAudioException ex) when (ex.HResult == unchecked((int)0x80070490))
        {
            const string message = "A required default audio endpoint is unavailable (HRESULT 0x80070490).";
            if (requireHardware)
                throw CreateRequiredIntegrationPrerequisiteException(scopeName, message, ex);
            return ReportOptionalIntegrationPrerequisite(scopeName, message);
        }
    }

    internal static InvalidOperationException CreateRequiredIntegrationPrerequisiteException(string scopeName, string message, Exception? innerException = null)
    {
        string fullMessage =
            $"[{scopeName}] {message} Strict hardware mode is enabled via {RequireIntegrationHardwareEnvVar}=1, so this is treated as a hard failure.";
        return innerException is null
            ? new InvalidOperationException(fullMessage)
            : new InvalidOperationException(fullMessage, innerException);
    }

    internal static bool TryGetNonEmptyEnvironmentVariable(string name, out string value)
    {
        value = Environment.GetEnvironmentVariable(name) ?? string.Empty;
        return !string.IsNullOrWhiteSpace(value);
    }

    internal static void RunSta(Action action, TimeSpan? timeout = null)
        => RunIsolatedSta(action, timeout);

    /// <summary>Runs isolated WPF work and shuts down its dispatcher before the COM apartment exits, releasing native input and composition resources.</summary>
    internal static void RunIsolatedSta(Action action, TimeSpan? timeout = null)
    {
        TimeSpan waitTimeout = timeout ?? TimeSpan.FromSeconds(30);
        if (waitTimeout <= TimeSpan.Zero || waitTimeout.TotalMilliseconds > int.MaxValue)
        {
            throw new ArgumentOutOfRangeException(nameof(timeout));
        }

        Exception? capturedException = null;
        var completed = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);

        var thread = new Thread(() =>
        {
            try
            {
                action();
            }
            catch (Exception ex)
            {
                capturedException = ex;
            }
            finally
            {
                try
                {
                    Dispatcher.FromThread(Thread.CurrentThread)?.InvokeShutdown();
                }
                catch (Exception ex)
                {
                    capturedException = capturedException == null
                        ? ex
                        : new AggregateException("STA test action and dispatcher cleanup both failed.", capturedException, ex);
                }
                finally
                {
                    completed.TrySetResult();
                }
            }
        })
        {
            IsBackground = true,
        };
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();

        CancellationToken testCancellation = TestContext.Current?.CancellationToken ?? CancellationToken.None;
        int waitTimeoutMs = Math.Clamp((int)Math.Ceiling(waitTimeout.TotalMilliseconds), 1, int.MaxValue);
        if (!completed.Task.Wait(waitTimeoutMs, testCancellation))
        {
            throw new TimeoutException("Timed out while waiting for STA test thread to complete.");
        }

        if (!thread.Join(TimeSpan.FromSeconds(2)))
        {
            throw new TimeoutException("STA test thread signaled completion but did not terminate.");
        }

        if (capturedException != null)
        {
            ExceptionDispatchInfo.Capture(capturedException).Throw();
        }
    }

    internal static void RunOnSharedSta(Action action, TimeSpan? timeout = null)
        => SharedStaDispatcherHost.Run(action, timeout);

    internal static Task RunOnSharedStaAsync(Func<Task> action, TimeSpan? timeout = null)
        => SharedStaDispatcherHost.RunAsync(action, timeout);

    internal static void EnsureSharedWpfApplication()
    {
        RunOnSharedSta(static () =>
        {
            UiSharedRegistration.Initialize();
            if (Application.Current == null)
            {
                _ = new Application
                {
                    ShutdownMode = ShutdownMode.OnExplicitShutdown,
                };
            }
        });
    }

    internal static async Task WaitUntilAsync(
        Func<bool> condition,
        string failureMessage,
        TimeSpan? timeout = null,
        TimeSpan? pollInterval = null)
    {
        ArgumentNullException.ThrowIfNull(condition);

        TimeSpan effectiveTimeout = timeout ?? TimeSpan.FromSeconds(2);
        TimeSpan effectivePollInterval = pollInterval ?? TimeSpan.FromMilliseconds(5);
        long deadline = Environment.TickCount64 + (long)Math.Max(0, effectiveTimeout.TotalMilliseconds);

        while (true)
        {
            if (condition())
            {
                return;
            }

            int remainingMs = (int)Math.Max(0, deadline - Environment.TickCount64);
            if (remainingMs == 0)
            {
                Assert.True(condition(), failureMessage);
                return;
            }

            int waitMs = Math.Min(remainingMs, (int)Math.Max(1, effectivePollInterval.TotalMilliseconds));
            await Task.Delay(waitMs, TestContext.Current.CancellationToken);
        }
    }

    internal static async Task AssertDoesNotCompleteWithinAsync(Task task, TimeSpan timeout, string failureMessage, CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(task);

        Task completed = await Task.WhenAny(
            task,
            Task.Delay(timeout, cancellationToken));
        if (ReferenceEquals(completed, task))
        {
            await task;
            Assert.Fail(failureMessage);
        }
        await completed;
    }

    private static bool IsTruthyEnvironmentVariable(params string[] names)
    {
        foreach (string name in names)
        {
            string? value = Environment.GetEnvironmentVariable(name);
            if (string.Equals(value, "1", StringComparison.OrdinalIgnoreCase) ||
                string.Equals(value, "true", StringComparison.OrdinalIgnoreCase))
            {
                return true;
            }
        }

        return false;
    }
}

