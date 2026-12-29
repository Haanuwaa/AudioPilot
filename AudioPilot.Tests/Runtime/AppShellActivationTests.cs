using System.Runtime.CompilerServices;
using System.Windows;
using System.Windows.Threading;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Runtime;

[Collection("WpfApplicationIsolation")]
public sealed class AppShellActivationTests
{
    [Theory]
    [InlineData(1, false)]
    [InlineData(2, false)]
    [InlineData(3, false)]
    [InlineData(1, true)]
    [InlineData(2, true)]
    [InlineData(3, true)]
    public void QueuedJumpListAction_RechecksShutdownAndUpdateBeforeShowingAnyView(int actionValue, bool preparingUpdate)
    {
        TestExecutionGuards.EnsureSharedWpfApplication();
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            using var workspace = new TestSettingsWorkspace(nameof(AppShellActivationTests));
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher);
            var vm = harness.ViewModel;
            var originalLifetime = TestPrivateAccess.GetField<CancellationTokenSource>(vm, "_backgroundWorkCts");
            using var lifetime = new CancellationTokenSource();
            var manager = new AppMainWindowManager(Application.Current, harness.Messages);
            int presentations = 0;
            manager.ShowCoreOverrideForTests = () => { presentations++; return Task.FromResult(true); };
            var host = (AppRuntimeHost)RuntimeHelpers.GetUninitializedObject(typeof(AppRuntimeHost));
            TestPrivateAccess.SetField(host, "_appVm", vm);
            TestPrivateAccess.SetField(host, "_windowManager", manager);
            TestPrivateAccess.SetField(vm, "_backgroundWorkCts", lifetime);
            var action = (ShellAction)actionValue;
            try
            {
                if (action == ShellAction.Routines)
                {
                    Task<bool> healthy = App.ExecuteShellActionAsync(host, Dispatcher.CurrentDispatcher, action, lifetime.Token);
                    TestPrivateAccess.RunTaskOnDispatcher(healthy);
                    Assert.True(healthy.Result);
                    Assert.Equal(MainWindowOpenTarget.Routines, manager.PendingOpenTargetForTests);
                    presentations = 0;
                }
                Task<bool> queued = App.ExecuteShellActionAsync(host, Dispatcher.CurrentDispatcher, action, lifetime.Token);
                Assert.False(queued.IsCompleted);
                if (preparingUpdate) TestPrivateAccess.SetField(host, "_updatePreparationActive", true);
                else vm.BeginRuntimeShutdown();
                Assert.Equal(!preparingUpdate, lifetime.IsCancellationRequested);
                TestPrivateAccess.RunTaskOnDispatcher(queued);
                Assert.False(queued.Result);
                Assert.Equal(0, presentations);
                Assert.Null(TestPrivateAccess.GetField(vm, "_quickDevicePicker"));
                if (!preparingUpdate) Assert.False(vm.ShowWindowAsync().GetAwaiter().GetResult());
                Assert.False(App.ExecuteShellActionAsync(host, Dispatcher.CurrentDispatcher, action, lifetime.Token).GetAwaiter().GetResult());
            }
            finally
            {
                TestPrivateAccess.RunTaskOnDispatcher(manager.DisposeAsync().AsTask());
                TestPrivateAccess.SetField(vm, "_backgroundWorkCts", originalLifetime);
            }
        });
    }

    [Theory]
    [InlineData("picker", 1)]
    [InlineData("mixer", 2)]
    [InlineData("routines", 3)]
    public async Task ProgramFastPath_ForwardsJumpListArgsToRunningOwner(string arg, int expectedActionValue)
    {
        var expectedAction = (ShellAction)expectedActionValue;
        string scope = Guid.NewGuid().ToString("N");
        string mutex = $"AudioPilot.Tests.Mutex.{scope}";
        string pipe = $"AudioPilot.Tests.Pipe.{scope}";
        string? received = null;
        await using var owner = new SingleInstanceHelper(mutex, pipe);
        owner.CommandRequested += (payload, _) =>
        {
            received = payload;
            return Task.FromResult(new SingleInstanceCommandResult(0));
        };
        Assert.True(owner.TryAcquire());
        await owner.ActivationListenerReadyForTests.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        bool forwarded = Program.TryForwardShellAction(
            ["--shell-action", arg],
            () => new SingleInstanceHelper(mutex, pipe, deferActivationListener: true),
            static _ => null);

        Assert.True(forwarded);
        Assert.Equal(ShellActivation.ToPayload(expectedAction), received);
    }

    [Fact]
    public void ProgramFastPath_SkipsNonShellArgsUpdateLifecycleAndHelperFailures()
    {
        int helperCreations = 0;
        SingleInstanceHelper CountingFactory()
        {
            helperCreations++;
            throw new InvalidOperationException("Should not be called.");
        }

        Assert.False(Program.TryForwardShellAction([], CountingFactory, static _ => null));
        Assert.False(Program.TryForwardShellAction(["--version"], CountingFactory, static _ => null));
        Assert.False(Program.TryForwardShellAction(["--shell-action", "unknown"], CountingFactory, static _ => null));
        Assert.False(Program.TryForwardShellAction(["--shell-action", "picker", "--extra"], CountingFactory, static _ => null));
        Assert.False(Program.TryForwardShellAction(
            ["--shell-action", "picker"],
            CountingFactory,
            name => name == AudioPilot.UpdateProtocol.UpdateLifecycleWire.EnvironmentVariable ? "1" : null));
        Assert.Equal(0, helperCreations);

        Assert.False(Program.TryForwardShellAction(
            ["--shell-action", "mixer"],
            () =>
            {
                helperCreations++;
                throw new InvalidOperationException("Simulated transport failure.");
            },
            static _ => null));
        Assert.Equal(1, helperCreations);

        string missingScope = Guid.NewGuid().ToString("N");
        string missingMutex = $"AudioPilot.Tests.Mutex.{missingScope}";
        string missingPipe = $"AudioPilot.Tests.Pipe.{missingScope}";
        Assert.False(Program.TryForwardShellAction(
            ["--shell-action", "routines"],
            () => new SingleInstanceHelper(missingMutex, missingPipe, deferActivationListener: true),
            static _ => null));
        bool leakedMutex = Mutex.TryOpenExisting(missingMutex, out Mutex? existing);
        existing?.Dispose();
        Assert.False(leakedMutex);
    }

    [Fact]
    public async Task ProgramActivationFastPath_ForwardsEmptyArgsAndSkipsNonEmptyOrMissing()
    {
        string scope = Guid.NewGuid().ToString("N");
        string mutex = $"AudioPilot.Tests.Mutex.{scope}";
        string pipe = $"AudioPilot.Tests.Pipe.{scope}";
        int activated = 0;

        await using var owner = new SingleInstanceHelper(mutex, pipe, deferActivationListener: false);
        owner.ActivationRequested += (_, _) => Interlocked.Increment(ref activated);
        Assert.True(owner.TryAcquire());
        await owner.ActivationListenerReadyForTests.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);

        Assert.True(Program.TryForwardActivation(
            [],
            () => new SingleInstanceHelper(mutex, pipe, deferActivationListener: true),
            static _ => null));
        Assert.Equal(1, Volatile.Read(ref activated));

        int helperCreations = 0;
        SingleInstanceHelper CountingFactory()
        {
            helperCreations++;
            throw new InvalidOperationException("Should not be called.");
        }

        Assert.False(Program.TryForwardActivation(["-startup"], CountingFactory, static _ => null));
        Assert.False(Program.TryForwardActivation(
            [],
            CountingFactory,
            name => name == AudioPilot.UpdateProtocol.UpdateLifecycleWire.EnvironmentVariable ? "1" : null));
        Assert.Equal(0, helperCreations);

        string missingScope = Guid.NewGuid().ToString("N");
        string missingMutex = $"AudioPilot.Tests.Mutex.{missingScope}";
        string missingPipe = $"AudioPilot.Tests.Pipe.{missingScope}";
        Assert.False(Program.TryForwardActivation(
            [],
            () => new SingleInstanceHelper(missingMutex, missingPipe, deferActivationListener: true),
            static _ => null));
        bool leakedMutex = Mutex.TryOpenExisting(missingMutex, out Mutex? existing);
        existing?.Dispose();
        Assert.False(leakedMutex);
    }
}
