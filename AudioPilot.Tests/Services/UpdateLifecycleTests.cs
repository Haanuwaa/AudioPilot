using System.Text;
using AudioPilot.Coordinators;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Updates;
using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.TestDoubles;
using AudioPilot.UpdateProtocol;

namespace AudioPilot.Tests.Services;

public sealed class UpdateLifecycleTests
{
    [Theory]
    [InlineData(false, false, "not-stopped")]
    [InlineData(true, false, "not-stopped")]
    [InlineData(true, true, "stopped")]
    public async Task UpdateShutdown_OnlyExitsAfterTeardownAndOnlyConfirmsACompleteDrain(bool confirmed, bool drained, string expected)
    {
        List<string> events = [];
        await AppUpdateLifecycleSession.CompleteShutdownAsync(confirmed,
            () => { events.Add("drain"); return Task.FromResult(drained); },
            kind => { events.Add(kind); return Task.CompletedTask; },
            () => events.Add("exit"));
        Assert.Equal(confirmed ? new[] { "drain", expected, "exit" } : [expected], events);
    }

    [Theory]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(true, true)]
    public async Task UpdateShutdown_FailureCannotStrandATornDownApp(bool confirmed, bool failReply)
    {
        int exits = 0;
        await Assert.ThrowsAsync<IOException>(() => AppUpdateLifecycleSession.CompleteShutdownAsync(confirmed,
            () => failReply ? Task.FromResult(false) : Task.FromException<bool>(new IOException()),
            _ => Task.FromException(new IOException()),
            () => exits++));
        Assert.Equal(confirmed ? 1 : 0, exits);
    }

    [Fact]
    public async Task RestartStartup_HoldsAutomationUntilCommitAndDoesNotReplayStartupRoutines()
    {
        using var logger = new TestLoggerScope(nameof(UpdateLifecycleTests), "startup-gate.log", LogLevel.Info);
        var vm = new FakeStartupViewModel { CurrentSettings = new Settings() };
        var gate = new Gate();
        bool published = false;
        var coordinator = new AppStartupCoordinator(vm, new FakeStartupHotkeyRegistrar(), logger.Logger, updateGate: gate);
        Task startup = coordinator.InitializeAsync(false, () => { published = true; return Task.CompletedTask; }, TestContext.Current.CancellationToken);
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.True(published);
        Assert.Equal(0, vm.EnableRoutineAppStartMonitoringCalls);
        Assert.Equal(0, vm.ExecuteAudioPilotStartupRoutinesCalls);
        gate.Commit.SetResult();
        await startup.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        Assert.Equal(1, vm.EnableRoutineAppStartMonitoringCalls);
        Assert.Equal(0, vm.ExecuteAudioPilotStartupRoutinesCalls);
    }

    [Fact]
    public async Task AbortedRestartStartup_NeverEnablesAutomation()
    {
        using var logger = new TestLoggerScope(nameof(UpdateLifecycleTests), "abort-gate.log", LogLevel.Info);
        var vm = new FakeStartupViewModel { CurrentSettings = new Settings() };
        var gate = new Gate();
        var coordinator = new AppStartupCoordinator(vm, new FakeStartupHotkeyRegistrar(), logger.Logger, updateGate: gate);
        Task startup = coordinator.InitializeAsync(false, static () => Task.CompletedTask, TestContext.Current.CancellationToken);
        await gate.Entered.Task.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken);
        gate.Commit.SetCanceled(TestContext.Current.CancellationToken);
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => startup);
        Assert.Equal(0, vm.EnableRoutineAppStartMonitoringCalls);
        Assert.Equal(0, vm.ExecuteAudioPilotStartupRoutinesCalls);
    }

    [Fact]
    public async Task FreshStartup_RetainsShellThenStartupRoutineOrdering()
    {
        using var logger = new TestLoggerScope(nameof(UpdateLifecycleTests), "fresh-order.log", LogLevel.Info);
        bool published = false;
        bool observed = false;
        var vm = new FakeStartupViewModel { CurrentSettings = new Settings() };
        vm.StartupRoutinesAsync = () => { observed = published && vm.EnableRoutineAppStartMonitoringCalls == 1; return Task.CompletedTask; };
        var coordinator = new AppStartupCoordinator(vm, new FakeStartupHotkeyRegistrar(), logger.Logger);
        await coordinator.InitializeAsync(false, () => { published = true; return Task.CompletedTask; }, TestContext.Current.CancellationToken);
        Assert.True(observed);
        Assert.Equal(1, vm.ExecuteAudioPilotStartupRoutinesCalls);
    }

    [Fact]
    public async Task Wire_RejectsDuplicateFieldsAndOtherProcessIdentity()
    {
        string nonce = new('A', 64);
        var launch = new UpdateLaunch(1, nonce, "AudioPilot.Update." + nonce, 1, 1, @"C:\helper.exe", Guid.NewGuid().ToString("N"), false, false);
        byte[] json = Encoding.UTF8.GetBytes($$"""{"Schema":1,"Nonce":"{{nonce}}","Kind":"commit","Kind":"abort","Pid":1}""");
        using var stream = new MemoryStream();
        stream.Write(BitConverter.GetBytes(json.Length));
        stream.Write(json);
        stream.Position = 0;
        await Assert.ThrowsAsync<System.Text.Json.JsonException>(() => UpdateLifecycleWire.ReadAsync(stream, launch, 1, TestContext.Current.CancellationToken));
        stream.SetLength(0);
        await UpdateLifecycleWire.WriteAsync(stream, new(1, nonce, "commit", 99), TestContext.Current.CancellationToken);
        stream.Position = 0;
        await Assert.ThrowsAsync<InvalidDataException>(() => UpdateLifecycleWire.ReadAsync(stream, launch, 1, TestContext.Current.CancellationToken));
        Assert.Throws<InvalidDataException>(() => UpdateLifecycleWire.ParseLaunch(UpdateLifecycleWire.SerializeLaunch(launch), null));
    }

    [Fact]
    public void IsUpdateBlockingWindow_AllowsTransientOverlayAndQuickPanels_BlocksDialogs()
    {
        SharedStaDispatcherHost.Run(() =>
        {
            var mainWindow = new System.Windows.Window();
            var dialogWindow = new System.Windows.Window();
            var overlayWindow = new OverlayWindow("Toast", foregroundAppIcons: null);
            try
            {
                // Hidden windows never block
                Assert.False(AppRuntimeHost.IsUpdateBlockingWindow(dialogWindow, mainWindow));
                Assert.False(AppRuntimeHost.IsUpdateBlockingWindow(overlayWindow, mainWindow));

                // Visible overlay toast never blocks updates; real visible secondary windows still do
                overlayWindow.Left = -10000;
                overlayWindow.Top = -10000;
                overlayWindow.Show();
                Assert.False(AppRuntimeHost.IsUpdateBlockingWindow(overlayWindow, mainWindow));

                dialogWindow.Left = -10000;
                dialogWindow.Top = -10000;
                dialogWindow.Width = 100;
                dialogWindow.Height = 100;
                dialogWindow.Show();
                Assert.True(AppRuntimeHost.IsUpdateBlockingWindow(dialogWindow, mainWindow));
                Assert.False(AppRuntimeHost.IsUpdateBlockingWindow(dialogWindow, dialogWindow));
            }
            finally
            {
                dialogWindow.Close();
                overlayWindow.Close();
                mainWindow.Close();
            }
        });
    }

    private sealed class Gate : IUpdateStartupGate
    {
        public bool Restart => true;
        public bool Visible => false;
        public TaskCompletionSource Entered { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public TaskCompletionSource Commit { get; } = new(TaskCreationOptions.RunContinuationsAsynchronously);
        public Task WaitForCommitAsync(CancellationToken token) { Entered.SetResult(); return Commit.Task.WaitAsync(token); }
    }
}
