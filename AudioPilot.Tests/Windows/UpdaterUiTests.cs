using System.Buffers.Binary;
using System.IO.Pipes;
using System.Security.Cryptography;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Threading;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using AudioPilot.Updater;
using AudioPilot.Updater.Trust;
using AudioPilot.Updater.Ui;
using AudioPilot.Updater.Validation;

namespace AudioPilot.Tests.Windows;

[Collection("WpfApplicationIsolation")]
public sealed class UpdaterUiTests
{
    private static CancellationToken Token => TestContext.Current.CancellationToken;

    [Theory]
    [InlineData("""{"App":{"Theme":"Dark"}}""", AppTheme.Dark)]
    [InlineData("""{"app":{"theme":"Light"}}""", AppTheme.Light)]
    [InlineData("""{"App":{"Theme":"unknown"}}""", AppTheme.System)]
    [InlineData("""{"App":{"Theme":{}}}""", AppTheme.System)]
    public void SavedThemeUsesCurrentSettingsSchemaAndSizeLimit(string json, AppTheme expected)
    {
        using var directory = new TestScopedDirectory(nameof(SavedThemeUsesCurrentSettingsSchemaAndSizeLimit));
        string settings = Path.Combine(directory.Root, "settings.json");
        File.WriteAllText(settings, json.PadRight(1024 * 1024 + 1));
        Assert.Equal(expected, UpdaterApplication.ReadTheme(directory.Root));
    }

    [Fact]
    public async Task CancelledStartupSignalStopsTheHelperBeforeBindingAnyInstallation()
    {
        string name = UpdateProtocol.UpdaterControlWire.StartupSignalPrefix + Guid.NewGuid().ToString("N");
        string readyName = UpdateProtocol.UpdaterControlWire.ReadySignalPrefix + Guid.NewGuid().ToString("N");
        using var cancelled = new EventWaitHandle(true, EventResetMode.ManualReset, name);
        using var ready = new EventWaitHandle(false, EventResetMode.ManualReset, readyName);
        string[] command = ["--automation", "missing-app", "missing-workspace", "missing-session", "0", "0", "--ready-event", readyName, "--startup-event", name];
        Assert.Equal(0, await UpdaterAutomation.RunAsync(command));
        Assert.False(ready.WaitOne(0));
        command[^1] = "Local\\unrelated-event";
        Assert.Equal(2, await UpdaterAutomation.RunAsync(command));
        command[^1] = name;
        command[^3] = "Local\\unrelated-ready-event";
        Assert.Equal(2, await UpdaterAutomation.RunAsync(command));
    }

    [Theory]
    [InlineData("presented")]
    [InlineData("closed")]
    [InlineData("failed")]
    public async Task ShowWaitsForPresentationAndAFailedPresentationDoesNotStopControl(string outcome)
    {
        using var fixture = new Fixture();
        await using var session = fixture.Session();
        var entered = Signal();
        var ready = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        var bounds = new UpdateProtocol.UpdaterWindowPlacement(-600, 100, 550, 480);
        UpdateProtocol.UpdaterWindowPlacement? received = null;
        AppTheme selectedTheme = AppTheme.Dark;
        AppTheme shownTheme = AppTheme.System;
        await using var server = new UpdaterControlServer(session, fixture.Workspace, show: placement =>
        {
            received = placement;
            shownTheme = selectedTheme;
            entered.TrySetResult();
            return ready.Task;
        }, setTheme: theme => selectedTheme = theme);
        var endpoint = OwnedWorkspace.ReadJson<UpdateProtocol.UpdaterEndpoint>(fixture.Workspace.Resolve("control.json"));
        Task<UpdateProtocol.UpdaterControlReply> opening = SendControlAsync(endpoint, new(1, "show", Window: bounds, Theme: "Light"));
        try
        {
            await entered.Task.WaitAsync(Token);
            Assert.Equal(bounds, received);
            Assert.Equal(AppTheme.Light, shownTheme);
            Assert.False(opening.IsCompleted);
            if (outcome == "failed") ready.SetException(new InvalidOperationException("Synthetic presentation failure."));
            else ready.SetResult(outcome == "presented");
            var reply = await opening.WaitAsync(Token);
            Assert.Equal(outcome == "presented", reply.Accepted);
            Assert.Equal(outcome == "presented" ? null : "update-window-closed", reply.Error);
            Assert.True((await SendControlAsync(endpoint, new(1, "status"))).Accepted);
            Assert.Equal(0, fixture.Runtime.Deploys);
        }
        finally { ready.TrySetResult(false); await opening.WaitAsync(Token); }
    }

    [Fact]
    public async Task ControlServerRecoversAfterAbruptClientDisconnect()
    {
        using var fixture = new Fixture();
        await using var session = fixture.Session();
        await using var server = new UpdaterControlServer(session, fixture.Workspace);
        var endpoint = OwnedWorkspace.ReadJson<UpdateProtocol.UpdaterEndpoint>(fixture.Workspace.Resolve("control.json"));

        using (var abruptClient = new NamedPipeClientStream(".", endpoint.Pipe, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly))
        {
            await abruptClient.ConnectAsync(Token);
            // Disconnect immediately without writing a request (transitions server pipe to Broken).
        }

        var reply = await SendControlAsync(endpoint, new(1, "status"));
        Assert.True(reply.Accepted);
        Assert.Equal("Idle", reply.Phase);
    }

    [Fact]
    public async Task ControlServerDispose_StopsAcceptingNewPipeConnectionsWhileApprovalIsInFlight()
    {
        using var fixture = new Fixture();
        using var client = new HttpClient(new PackageHandler(fixture.Source));
        await using var session = fixture.RemoteSession(client);
        var entered = Signal();
        var release = Signal();
        fixture.BeforeAuthorization = async _ =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(Token);
        };

        await using var server = new UpdaterControlServer(session, fixture.Workspace);
        var endpoint = OwnedWorkspace.ReadJson<UpdateProtocol.UpdaterEndpoint>(fixture.Workspace.Resolve("control.json"));
        Assert.True(server.Handle(new(1, "apply", "1.0.1", true)).Accepted);
        await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);

        Task disposing = server.DisposeAsync().AsTask();
        try
        {
            Assert.False(disposing.IsCompleted);
            Assert.False(server.Handle(new(1, "apply", "1.0.1", true)).Accepted);

            using var connectTimeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
            connectTimeout.CancelAfter(TimeSpan.FromSeconds(1.5));
            using var lateClient = new NamedPipeClientStream(".", endpoint.Pipe, PipeDirection.InOut, PipeOptions.Asynchronous | PipeOptions.CurrentUserOnly);
            await Assert.ThrowsAnyAsync<Exception>(async () =>
            {
                await lateClient.ConnectAsync(connectTimeout.Token);
                await UpdateProtocol.UpdaterControlWire.WriteAsync(lateClient, new UpdateProtocol.UpdaterControlRequest(1, "status"), connectTimeout.Token);
                _ = await UpdateProtocol.UpdaterControlWire.ReadAsync<UpdateProtocol.UpdaterControlReply>(lateClient, connectTimeout.Token);
            });
        }
        finally
        {
            release.TrySetResult();
        }

        await disposing.WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.False(File.Exists(fixture.Workspace.Resolve("control.json")));
    }

    [Fact]
    public async Task StartupAbandonmentCannotInterruptActiveWorkAndRequiresAnExplicitOwner()
    {
        using var fixture = new Fixture();
        using var client = new HttpClient(new PackageHandler(fixture.Source));
        await using var session = fixture.RemoteSession(client);
        var entered = Signal(); var release = Signal();
        fixture.BeforeAuthorization = async token => { entered.TrySetResult(); await release.Task.WaitAsync(token); };
        int abandoned = 0;
        await using var server = new UpdaterControlServer(session, fixture.Workspace, abandonStartup: () => abandoned++);
        Assert.True(server.Handle(new(1, "apply", "1.0.1", true)).Accepted);
        try
        {
            await entered.Task.WaitAsync(Token);
            Assert.False(server.Handle(new(1, "abandon-startup")).Accepted);
            Assert.False(server.StartupAbandoned);
            Assert.Equal(0, abandoned);
            Assert.True(server.Handle(new(1, "cancel")).Accepted);
        }
        finally { release.TrySetResult(); }
        await server.ActiveApproval!.WaitAsync(Token);
        Assert.Equal(0, fixture.Runtime.Deploys);
        Assert.True(server.Handle(new(1, "abandon-startup")).Accepted);
        Assert.True(server.StartupAbandoned);
        Assert.Equal(1, abandoned);
        Assert.False(server.Handle(new(1, "show")).Accepted);
        await server.DisposeAsync();
        await using var regular = new UpdaterControlServer(session, fixture.Workspace);
        Assert.False(regular.Handle(new(1, "abandon-startup")).Accepted);
    }

    [Fact]
    public async Task WindowPlacementIsAcceptedOnlyForAValidShowRequest()
    {
        using var fixture = new Fixture();
        await using var session = fixture.Session();
        int shows = 0;
        await using var server = new UpdaterControlServer(session, fixture.Workspace, show: _ => { shows++; return Task.FromResult(true); });
        Assert.False(server.Handle(new(1, "status", Window: new(0, 0, 550, 480))).Accepted);
        Assert.False(server.Handle(new(1, "show", Window: new(0, 0, 0, 480))).Accepted);
        Assert.False(server.Handle(new(1, "show", Window: new(int.MaxValue, 0, 550, 480))).Accepted);
        Assert.Equal(0, shows);
        Assert.True(server.Handle(new(1, "show", Window: new(-550, 100, 550, 480))).Accepted);
        Assert.Equal(1, shows);
    }

    private static async Task<UpdateProtocol.UpdaterControlReply> SendControlAsync(UpdateProtocol.UpdaterEndpoint endpoint,
        UpdateProtocol.UpdaterControlRequest request)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(Token);
        timeout.CancelAfter(TimeSpan.FromSeconds(10));
        using var pipe = new NamedPipeClientStream(".", endpoint.Pipe, PipeDirection.InOut, PipeOptions.Asynchronous);
        await pipe.ConnectAsync(timeout.Token);
        await UpdateProtocol.UpdaterControlWire.WriteAsync(pipe, request, timeout.Token);
        return await UpdateProtocol.UpdaterControlWire.ReadAsync<UpdateProtocol.UpdaterControlReply>(pipe, timeout.Token);
    }

    [Theory]
    [InlineData("current", "Update_YouAreUpToDate")]
    [InlineData("no-release", "Update_NoReleaseAvailable")]
    [InlineData("feed-network", "Update_CouldNotCheckForUpdates")]
    public Task CheckSummaryFollowsTheResultAndLiveLanguageWithoutOfferingAnInstall(string result, string expectedKey) => SharedStaDispatcherHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        using var client = new HttpClient(new PackageHandler(fixture.Source));
        await using var session = fixture.RemoteSession(client);
        var entered = Signal();
        var release = Signal();
        fixture.BeforeAuthorization = async token =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
            if (result == "feed-network") throw UpdateFeedException.FromBridge("{\"schema\":1,\"reason\":\"feed-network\"}"u8);
            throw new UpdateSelectionException(result);
        };
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var resources = app.Resources;
        var language = new LocalizationService("en");
        var window = new UpdaterWindow(session, AppTheme.Dark, localization: language);
        try
        {
            var summary = (TextBlock)window.FindName("VersionText");
            Assert.Equal("Not checked", summary.Text);
            ((Button)window.FindName("VerifyButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await entered.Task.WaitAsync(Token);
            window.Refresh(force: true);
            Assert.Equal(language["Update_CheckingUpdateInformation"], summary.Text);
            release.TrySetResult();
            await window.ActiveAction!.WaitAsync(Token);
            Assert.Equal(language[expectedKey], summary.Text);
            Assert.False(((Button)window.FindName("InstallButton")).IsEnabled);
            Assert.Null(session.Snapshot.Artifact);
            Assert.Equal(0, session.Snapshot.Bytes);
            Assert.Equal(0, fixture.Runtime.Deploys);
            Assert.False(Directory.Exists(fixture.Workspace.Resolve("job-stage")));
            language.SetLanguage("es");
            Assert.Equal(language[expectedKey], summary.Text);
        }
        finally
        {
            release.TrySetResult();
            window.Close();
            await window.WindowClosed.WaitAsync(Token);
            app.Resources = resources;
            WindowThemeResolver.SetApplicationThemeProvider(null);
        }
    });

    [Fact]
    public Task PresentationControlRepaintsPendingApprovalWithoutStartingAnUpdate() => SharedStaDispatcherHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        using var client = new HttpClient(new PackageHandler(fixture.Source));
        await using var session = fixture.RemoteSession(client);
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var resources = app.Resources;
        app.Resources = [];
        var localization = new LocalizationService("en");
        var answer = new TaskCompletionSource<bool>(TaskCreationOptions.RunContinuationsAsynchronously);
        AppDialogWindow? dialog = null;
        UpdaterWindow? windowOwner = null;
        var window = new UpdaterWindow(session, AppTheme.Dark, confirm: (consent, _) =>
        {
            dialog = new AppDialogWindow(consent.CreateDialog(windowOwner!));
            return answer.Task;
        }, localization: localization);
        windowOwner = window;
        await using var server = new UpdaterControlServer(session, fixture.Workspace, action => window.Dispatcher.InvokeAsync(action).Task,
            setLanguage: localization.SetLanguage, setTheme: window.ApplyTheme);
        try
        {
            var update = (Button)window.FindName("VerifyButton");
            update.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await window.ActiveAction!.WaitAsync(Token);
            update.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Task pending = window.ActiveAction!;
            var approval = Assert.IsType<AppDialogWindow>(dialog);
            var updaterHandle = new WindowInteropHelper(window).EnsureHandle();
            approval.Owner = window;
            var approvalHandle = new WindowInteropHelper(approval).EnsureHandle();
            var before = session.Snapshot;
            Assert.False(server.Handle(new(1, "language", Language: "es")).Accepted);
            Assert.False(server.Handle(new(1, "presentation", Language: "es")).Accepted);
            Assert.False(server.Handle(new(1, "presentation", Theme: "Light")).Accepted);
            Assert.False(server.Handle(new(1, "presentation", Approve: true, Language: "es", Theme: "Light")).Accepted);
            Assert.False(server.Handle(new(1, "status", Theme: "Light")).Accepted);
            Assert.False(server.Handle(new(1, "presentation", Language: "es", Theme: "1")).Accepted);
            Assert.False(server.Handle(new(1, "presentation", Language: "zz", Theme: "Light")).Accepted);
            Assert.Equal("en", localization.EffectiveLanguage);
            var endpoint = OwnedWorkspace.ReadJson<UpdateProtocol.UpdaterEndpoint>(fixture.Workspace.Resolve("control.json"));
            Assert.True((await SendControlAsync(endpoint, new(1, "presentation", Language: "es", Theme: "Light"))).Accepted);
            await window.Dispatcher.InvokeAsync(static () => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            Assert.Equal("Actualización de AudioPilot", window.Title);
            Assert.Equal("Actualizar y reiniciar", approval.Title);
            Assert.Contains("LightTheme.xaml", Assert.Single(app.Resources.MergedDictionaries).Source.OriginalString, StringComparison.Ordinal);
            foreach (var (surface, handle) in new (Window, nint)[] { (window, updaterHandle), (approval, approvalHandle) })
            {
                Assert.Equal(handle, new WindowInteropHelper(surface).Handle);
                var background = Assert.IsType<SolidColorBrush>(surface.Background);
                Assert.Equal(background.Color, HwndSource.FromHwnd(handle).CompositionTarget.BackgroundColor);
            }
            var content = Assert.IsType<Grid>(window.Content);
            var viewport = new Size(window.MinWidth - 16, window.MinHeight - 40);
            content.Measure(viewport);
            content.Arrange(new Rect(viewport));
            var close = Assert.IsType<Button>(window.FindName("CloseButton"));
            Assert.Equal("_Actualizar y reiniciar", update.Content);
            Assert.True(update.ActualWidth > 0);
            Assert.True(close.ActualWidth > 0);
            Assert.InRange(close.TranslatePoint(new Point(close.ActualWidth, 0), content).X, 0, content.ActualWidth);
            WpfVisualAssertions.NoBindingErrors(content);
            Assert.Same(before, session.Snapshot);
            Assert.Same(pending, window.ActiveAction);
            Assert.False(pending.IsCompleted);
            Assert.Equal(0, fixture.Runtime.Deploys);
            answer.SetResult(false);
            await pending.WaitAsync(Token);
            Assert.Equal(UpdateJobPhase.Available, session.Snapshot.Phase);
        }
        finally
        {
            answer.TrySetResult(false);
            dialog?.Close();
            window.Close();
            await window.WindowClosed.WaitAsync(Token);
            app.Resources = resources;
            WindowThemeResolver.SetApplicationThemeProvider(null);
        }
    });

    [Theory]
    [InlineData("feed-expired", "expired")]
    [InlineData("feed-trust-state", "trust")]
    [InlineData("feed-network", "connection")]
    [InlineData("update-no-longer-offered", "latest release")]
    public async Task FeedFailureReasonSurvivesTheControllerAndProvidesAppropriateGuidance(string reason, string guidance)
    {
        using var fixture = new Fixture();
        using var client = new HttpClient(new PackageHandler(fixture.Source));
        await using var session = fixture.RemoteSession(client);
        var error = UpdateFeedException.FromBridge(System.Text.Encoding.UTF8.GetBytes($"{{\"schema\":1,\"reason\":\"{reason}\"}}"));
        fixture.BeforeAuthorization = _ => throw error;
        var state = await session.CheckAsync(Token);
        Assert.Equal(UpdateJobPhase.Failed, state.Phase);
        Assert.Equal(reason, state.Reason);
        Assert.Contains(guidance, UpdaterPresentation.From(state, false, true, remote: true).Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, fixture.Runtime.Deploys);
    }

    [Theory]
    [InlineData("private path and server text")]
    [InlineData("{\"schema\":1,\"reason\":\"private path\"}")]
    [InlineData("{\"schema\":1,\"reason\":\"feed-expired\",\"reason\":\"feed-network\"}")]
    public void UnknownOrAmbiguousBridgeErrorsDoNotExposePrivateOutput(string output)
    {
        var error = UpdateFeedException.FromBridge(System.Text.Encoding.UTF8.GetBytes(output));
        Assert.Equal("feed-verification-failed", error.Reason);
        Assert.DoesNotContain("private", error.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(16385)]
    public async Task InvalidControlFrameDoesNotStopSubsequentCommandsOrCleanup(int length)
    {
        using var fixture = new Fixture();
        await using var session = fixture.Session();
        await using var server = new UpdaterControlServer(session, fixture.Workspace);
        var endpoint = OwnedWorkspace.ReadJson<UpdateProtocol.UpdaterEndpoint>(
            AudioPilot.UpdateProtocol.UpdaterControlWire.EndpointPath(fixture.Workspace.Root));
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(Token);
        deadline.CancelAfter(TimeSpan.FromSeconds(10));
        using (var invalid = new NamedPipeClientStream(".", endpoint.Pipe, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            await invalid.ConnectAsync(deadline.Token);
            byte[] header = new byte[4]; BinaryPrimitives.WriteInt32LittleEndian(header, length);
            await invalid.WriteAsync(header, deadline.Token);
            Assert.Equal(0, await invalid.ReadAsync(new byte[1], deadline.Token));
        }
        using (var valid = new NamedPipeClientStream(".", endpoint.Pipe, PipeDirection.InOut, PipeOptions.Asynchronous))
        {
            await valid.ConnectAsync(deadline.Token);
            await AudioPilot.UpdateProtocol.UpdaterControlWire.WriteAsync(valid, new UpdateProtocol.UpdaterControlRequest(1, "status"), deadline.Token);
            Assert.True((await AudioPilot.UpdateProtocol.UpdaterControlWire.ReadAsync<UpdateProtocol.UpdaterControlReply>(valid, deadline.Token)).Accepted);
        }
        await server.DisposeAsync();
        Assert.False(File.Exists(fixture.Workspace.Resolve("control.json")));
        Assert.Equal(0, fixture.Runtime.Deploys);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task RevokingApprovedCheckPreventsDeploymentEvenWhenMetadataReturnsAfterCancellation(bool closeControl)
    {
        using var fixture = new Fixture();
        using var client = new HttpClient(new PackageHandler(fixture.Source));
        await using var session = fixture.RemoteSession(client);
        var entered = Signal(); var release = Signal();
        fixture.BeforeAuthorization = async _ => { entered.TrySetResult(); await release.Task.WaitAsync(Token); };
        await using var server = new UpdaterControlServer(session, fixture.Workspace);
        Assert.True(server.Handle(new(1, "apply", "1.0.1", true)).Accepted);
        Task? closing = null;
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
            if (closeControl) closing = server.DisposeAsync().AsTask();
            else Assert.True(server.Handle(new(1, "cancel")).Accepted);
        }
        finally { release.TrySetResult(); }
        await server.ActiveApproval!.WaitAsync(TimeSpan.FromSeconds(5), Token);
        if (closing != null) await closing.WaitAsync(Token);
        Assert.Equal(UpdateJobPhase.Cancelled, session.Snapshot.Phase);
        Assert.Equal(0, fixture.Runtime.Deploys);
        Assert.False(fixture.Runtime.Preparing.Task.IsCompleted);
        Assert.False(Directory.Exists(fixture.Workspace.Resolve("job-stage")));
        Assert.Equal("update-cancelled", server.Handle(new(1, "status")).Error);
    }

    [Fact]
    public async Task ControlServerApplyResumesFailedDownloadWithRetainedArtifact()
    {
        using var fixture = new Fixture();
        int attempts = 0;
        using var client = new HttpClient(new PackageHandler(fixture.Source, observe: _ =>
        {
            if (Interlocked.Increment(ref attempts) == 1)
                throw new HttpRequestException("transient-download-failure");
        }));
        await using var session = fixture.RemoteSession(client);
        UpdateJobState available = await session.CheckAsync(Token);
        Assert.Equal(UpdateJobPhase.Available, available.Phase);

        UpdateJobState failed = await session.UpdateAndRestartAsync(available, Token);
        Assert.Equal(UpdateJobPhase.Failed, failed.Phase);
        Assert.NotNull(failed.Artifact);

        await using var server = new UpdaterControlServer(session, fixture.Workspace);
        Assert.True(server.Handle(new(1, "apply", "1.0.1", true)).Accepted);
        await server.ActiveApproval!.WaitAsync(TimeSpan.FromSeconds(10), Token);
        Assert.Null(server.Handle(new(1, "status")).Error);
        Assert.Equal(1, fixture.Runtime.Deploys);
    }

    [Fact]
    public Task ControlCancelAdmitsIdleDiscardOnDispatcherAndRepliesAfterCleanup() => SharedStaDispatcherHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        await using var session = fixture.Session();
        Assert.Equal(UpdateJobPhase.Ready, (await session.VerifyAsync(fixture.Source)).Phase);
        var job = TestPrivateAccess.GetField<LocalUpdateJob>(session, "_job");
        var dispatcher = Dispatcher.CurrentDispatcher;
        bool pendingAtDispatchReturn = false;
        await using var server = new UpdaterControlServer(session, fixture.Workspace, action => dispatcher.InvokeAsync(() =>
        {
            // Until this callback returns, a worker cannot delete the package.
            lock (TestPrivateAccess.GetField<Lock>(job, "_sync"))
            {
                var reply = action();
                pendingAtDispatchReturn = session.IsDiscarding && session.Snapshot.Phase == UpdateJobPhase.Ready;
                return reply;
            }
        }).Task);
        var endpoint = OwnedWorkspace.ReadJson<UpdateProtocol.UpdaterEndpoint>(fixture.Workspace.Resolve("control.json"));
        var cancelled = await SendControlAsync(endpoint, new(1, "cancel"));
        Assert.True(pendingAtDispatchReturn);
        Assert.True(cancelled.Accepted);
        Assert.Equal("Cancelled", cancelled.Phase);
        Assert.False(File.Exists(fixture.Workspace.Resolve("job-stage/candidate.zip")));
        Assert.False((await SendControlAsync(endpoint, new(1, "cancel"))).Accepted);
        Assert.Equal("Cancelled", (await SendControlAsync(endpoint, new(1, "status"))).Phase);
    });

    [Fact]
    public async Task ControlDiscardFailureRejectsRequestAndLeavesStatusAndRetryAvailable()
    {
        using var fixture = new Fixture();
        await using var session = fixture.Session();
        Assert.Equal(UpdateJobPhase.Ready, (await session.VerifyAsync(fixture.Source)).Phase);
        await using var server = new UpdaterControlServer(session, fixture.Workspace);
        var endpoint = OwnedWorkspace.ReadJson<UpdateProtocol.UpdaterEndpoint>(fixture.Workspace.Resolve("control.json"));
        string package = fixture.Workspace.Resolve("job-stage/candidate.zip");
        var attributes = File.GetAttributes(package);
        try
        {
            File.SetAttributes(package, attributes | FileAttributes.ReadOnly);
            var rejected = await SendControlAsync(endpoint, new(1, "cancel"));
            Assert.False(rejected.Accepted);
            Assert.Equal("update-command-failed", rejected.Error);
            var status = await SendControlAsync(endpoint, new(1, "status"));
            Assert.True(status.Accepted);
            Assert.Equal("Ready", status.Phase);
        }
        finally { File.SetAttributes(package, attributes); }
        var retry = await SendControlAsync(endpoint, new(1, "cancel"));
        Assert.True(retry.Accepted);
        Assert.Equal("Cancelled", retry.Phase);
        Assert.False(File.Exists(package));
    }

    [Fact]
    public Task DiscardingAnIdlePackageLeavesTheDispatcherFreeAndCloseDrainsCleanup() => SharedStaDispatcherHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        await using var session = fixture.Session();
        Assert.Equal(UpdateJobPhase.Ready, (await session.VerifyAsync(fixture.Source)).Phase);
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var resources = app.Resources;
        var window = new UpdaterWindow(session, AppTheme.Dark);
        try
        {
            var cancel = (Button)window.FindName("CancelButton");
            var job = TestPrivateAccess.GetField<LocalUpdateJob>(session, "_job");
            Task closing;
            // Hold the job lock so the worker cannot finish before we inspect the UI.
            lock (TestPrivateAccess.GetField<Lock>(job, "_sync"))
            {
                cancel.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(session.IsDiscarding);
                Assert.False(cancel.IsEnabled);
                Assert.False(session.Cancel());
                Assert.False(session.Pause());
                closing = session.CloseSafelyAsync();
                Assert.False(closing.IsCompleted);
                Assert.Equal(UpdateJobPhase.Ready, session.Snapshot.Phase);
            }
            await closing.WaitAsync(Token);
            await window.ActiveAction!.WaitAsync(Token);
            Assert.Equal(UpdateJobPhase.Cancelled, session.Snapshot.Phase);
            Assert.True(session.IsClosed);
            Assert.False(File.Exists(fixture.Workspace.Resolve("job-stage/candidate.zip")));
            Assert.Equal(0, fixture.Runtime.Deploys);
        }
        finally
        {
            window.Close();
            await window.WindowClosed.WaitAsync(Token);
            app.Resources = resources;
            WindowThemeResolver.SetApplicationThemeProvider(null);
        }
    });

    [Fact]
    public async Task AvailableUpdateCanBeCancelledBeforeAnyStagingDirectoryExists()
    {
        using var fixture = new Fixture();
        using var client = new HttpClient(new PackageHandler(fixture.Source));
        await using var session = fixture.RemoteSession(client);
        Assert.Equal(UpdateJobPhase.Available, (await session.CheckAsync(Token)).Phase);
        Assert.False(Directory.Exists(fixture.Workspace.Resolve("job-stage")));
        Assert.True(session.Cancel());
        Assert.Equal(UpdateJobPhase.Cancelled, session.Snapshot.Phase);
        Assert.False(session.Cancel());
        Assert.Equal(0, fixture.Runtime.Deploys);
        Assert.True(File.Exists(fixture.Source));
    }

    [Fact]
    public async Task CancelDuringStagingFinalizationDiscardsThePackageBeforePreparation()
    {
        using var fixture = new Fixture();
        using var release = new ManualResetEventSlim();
        var entered = Signal();
        fixture.OpenVerifiedStream = path => new FinishingFileStream(path, entered, release);
        using var client = new HttpClient(new PackageHandler(fixture.Source));
        await using var session = fixture.RemoteSession(client);
        await session.CheckAsync(Token);
        var action = session.UpdateAndRestartAsync(session.Snapshot, Token);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
            Assert.Equal(UpdateJobPhase.Ready, session.Snapshot.Phase);
            Assert.True(session.Cancel());
        }
        finally { release.Set(); }
        Assert.Equal(UpdateJobPhase.Cancelled, (await action.WaitAsync(Token)).Phase);
        Assert.False(File.Exists(fixture.Workspace.Resolve("job-stage/candidate.zip")));
        Assert.False(fixture.Runtime.Preparing.Task.IsCompleted);
        Assert.Equal(0, fixture.Runtime.Deploys);
    }

    private sealed class FinishingFileStream(string path, TaskCompletionSource entered, ManualResetEventSlim release)
        : FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read)
    {
        protected override void Dispose(bool disposing)
        {
            try { if (disposing) { entered.TrySetResult(); release.Wait(Token); } }
            finally { base.Dispose(disposing); }
        }
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task FailedMetadataReadsOfferCheckRecoveryWithoutClaimingADownload(bool timeout)
    {
        using var fixture = new Fixture();
        fixture.BeforeAuthorization = _ => throw (timeout ? new TimeoutException("metadata timeout") : new InvalidDataException("metadata rejected"));
        using var client = new HttpClient(new PackageHandler(fixture.Source));
        await using var session = fixture.RemoteSession(client);
        var state = await session.CheckAsync(Token);
        var view = UpdaterPresentation.From(state, busy: false, selected: true, remote: true);
        Assert.Equal(UpdateJobPhase.Checking, state.FailurePhase);
        Assert.Null(state.Artifact);
        Assert.Equal(0, state.Bytes);
        Assert.Equal("Could not check for updates", view.Heading);
        Assert.DoesNotContain("Retry the download", view.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Contains("Nothing was installed", view.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(view.CanResume);
    }

    [Fact]
    public Task StartupFailureWithoutSessionDoesNotOfferPreviewInstructions() => SharedStaDispatcherHost.RunAsync(async () =>
    {
        var language = new LocalizationService("en");
        var window = new UpdaterWindow(null, AppTheme.Light, localization: language);
        try
        {
            Assert.Equal(Visibility.Visible, window.PackageSelectionPanel.Visibility);
            window.ShowStartupFailure(new IOException("private path"));
            language.SetLanguage("es");
            Assert.Equal(language["Update_TheUpdaterCouldNotOpen"], window.StatusHeading.Text);
            Assert.Equal(Visibility.Visible, window.StatusIcon.Visibility);
            Assert.Same(AppDialogWindow.GetIcon(AppDialogKind.Error), window.StatusIcon.Data);
            Assert.Equal(Visibility.Collapsed, window.ModeBadge.Visibility);
            Assert.Equal(Visibility.Collapsed, window.ModeDescription.Visibility);
            Assert.Equal(Visibility.Collapsed, window.InstallationSummary.Visibility);
            Assert.Equal(Visibility.Collapsed, window.PackageSelectionPanel.Visibility);
            Assert.Equal(Visibility.Visible, window.ManualDownloadLink.Visibility);
            Assert.Contains(language.FormatKey("Update_StartupDetail", nameof(IOException)), window.DetailsText.Text);
            Assert.DoesNotContain(language["Update_LocalPackages"], window.DetailsText.Text);
            Assert.DoesNotContain("private path", window.DetailsText.Text);
        }
        finally { window.Close(); await window.WindowClosed; WindowThemeResolver.SetApplicationThemeProvider(null); }
    });

    [Theory]
    [InlineData(AppTheme.Dark, false)]
    [InlineData(AppTheme.Light, false)]
    [InlineData(AppTheme.Dark, true)]
    [InlineData(AppTheme.Light, true)]
    public Task LocalizedUpdaterHeadingAndManualDownloadFitAtMinimumWidth(AppTheme theme, bool failedCheck) =>
        SharedStaDispatcherHost.RunAsync(() => WpfWindowLayout.WithResources(theme, () => CheckUpdaterLayout(theme, failedCheck)));

    private static async Task CheckUpdaterLayout(AppTheme theme, bool failedCheck)
    {
        using var fixture = new Fixture();
        fixture.BeforeAuthorization = _ => throw (failedCheck
            ? UpdateFeedException.FromBridge("""{"schema":1,"reason":"feed-access-denied"}"""u8)
            : (Exception)new UpdateSelectionException("bootstrap-required"));
        using var client = new HttpClient(new PackageHandler(fixture.Source));
        await using var session = fixture.RemoteSession(client);
        await session.CheckAsync(Token);
        var language = new LocalizationService("en");
        var window = new UpdaterWindow(session, theme, localization: language);
        try
        {
            Assert.Equal(Visibility.Visible, window.ManualDownloadLink.Visibility);
            Assert.Equal(System.Windows.Input.KeyboardNavigationMode.Local,
                System.Windows.Input.KeyboardNavigation.GetTabNavigation(window.Actions));
            Assert.Equal(failedCheck, window.CancelButton.Visibility == Visibility.Visible);
            Assert.True(window.PauseButton.TabIndex < window.CloseButton.TabIndex);
            Assert.True(window.CancelButton.TabIndex < window.CloseButton.TabIndex);
            foreach (var option in LocalizationService.Languages)
            {
                if (option.Code == "System") continue;
                language.SetLanguage(option.Code);
                // Exercise the longer channel badge alongside the manual update actions.
                window.ModeLabel.Text = language["Update_OptInStaging"];
                WpfWindowLayout.Layout(window, window.MinWidth - 16, window.MinHeight - 40);
                Assert.True(window.UpdateScrollViewer.IsAncestorOf(window.ManualDownloadLink));
                var heading = Assert.Single(WpfVisualTree.Descendants((FrameworkElement)window.Content).OfType<TextBlock>(),
                    text => text.Text == language["Ui_AudioPilotUpdate"]);
                Assert.Null(LayoutInformation.GetLayoutClip(heading));
                Assert.Null(LayoutInformation.GetLayoutClip(window.ManualDownloadLink));
                Assert.True(window.UpdateScrollViewer.ViewportHeight > 0);
                Assert.Equal(FlowDirection.LeftToRight, window.StatusIcon.FlowDirection);
                Assert.Equal(FlowDirection.LeftToRight, window.InstalledText.FlowDirection);
                foreach (var button in WpfVisualTree.Descendants(window.Actions).OfType<Button>())
                    if (button.Visibility == Visibility.Visible) Assert.Null(LayoutInformation.GetLayoutClip(button));
                WpfWindowLayout.Capture((FrameworkElement)window.Content, $"update-{theme}-{option.Code}-{failedCheck}.png", "AUDIOPILOT_UPDATE_SHOTS");
            }
        }
        finally { window.Close(); await window.WindowClosed; WindowThemeResolver.SetApplicationThemeProvider(null); }
    }

    [Fact]
    public Task StartupAndManualUpdateFailuresKeepAUsefulManualDownloadAction() => SharedStaDispatcherHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        fixture.BeforeAuthorization = _ => throw new UpdateSelectionException("bootstrap-required");
        using var client = new HttpClient(new PackageHandler(fixture.Source));
        await using var session = fixture.RemoteSession(client);
        await session.CheckAsync(Token);
        var window = new UpdaterWindow(session, AppTheme.Dark);
        try
        {
            Assert.Equal(Visibility.Visible, ((TextBlock)window.FindName("ManualDownloadLink")).Visibility);
            window.ShowStartupFailure(new IOException("synthetic startup failure"));
            Assert.DoesNotContain("--local-ui", ((TextBlock)window.FindName("StatusMessage")).Text);
            Assert.Equal(Visibility.Collapsed, ((Button)window.FindName("VerifyButton")).Visibility);
            Assert.Equal(Visibility.Collapsed, ((Button)window.FindName("PauseButton")).Visibility);
            Assert.True(((Button)window.FindName("CloseButton")).IsEnabled);
            Assert.False(((Expander)window.FindName("TechnicalDetails")).IsExpanded);
        }
        finally { window.Close(); await window.WindowClosed; WindowThemeResolver.SetApplicationThemeProvider(null); }
    });

    [Fact]
    public Task PreparedWindow_BindsOnceWithCurrentPresentationAndNoEarlyActions() => SharedStaDispatcherHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        using var client = new HttpClient(new PackageHandler(fixture.Source));
        await using var session = fixture.RemoteSession(client);
        var language = new LocalizationService("en");
        var window = UpdaterWindow.Prepare(AppTheme.Dark, language);
        try
        {
            Assert.False(window.IsVisible);
            Assert.Equal(IntPtr.Zero, new WindowInteropHelper(window).Handle);
            Assert.Null(window.ActiveAction);
            language.SetLanguage("es");
            window.BindSession(session, AppTheme.Light);
            Assert.Equal(language["Update_CheckForUpdates"], window.VerifyButton.Content);
            Assert.Equal(Visibility.Collapsed, window.PackageSelectionPanel.Visibility);
            Assert.Throws<InvalidOperationException>(() => window.BindSession(session, AppTheme.Dark));
            Assert.Equal(UpdateJobPhase.Idle, session.Snapshot.Phase);
            Assert.False(session.IsBusy);
            Assert.False(window.IsVisible);
        }
        finally { window.Close(); await window.WindowClosed.WaitAsync(Token); }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task CancelledOrFailedWindowPreparation_ReleasesHiddenWindowWithoutClosingTheSession(bool failBinding) => SharedStaDispatcherHost.RunAsync(async () =>
    {
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        using var fixture = new Fixture();
        var invalidFeed = new HttpsTestFeed("http://127.0.0.1/", "unused", "unused", "candidate.zip");
        await using var session = new UpdaterSession(new LocalUpdateJob(fixture.Workspace, fixture, fixture.Runtime),
            fixture.Runtime, fixture.Runtime.Inspect(), invalidFeed);
        var window = UpdaterWindow.Prepare(AppTheme.Dark);
        try
        {
            if (failBinding)
                Assert.Throws<InvalidDataException>(() => window.BindSession(session, AppTheme.Dark));
        }
        finally { window.DiscardPreparedWindow(); }
        await window.WindowClosed.WaitAsync(Token);
        Assert.Throws<InvalidOperationException>(() => window.BindSession(session, AppTheme.Light));
        Assert.False(session.IsClosed);
        Assert.Equal(0, fixture.Runtime.Disposals);
        Assert.DoesNotContain(window, app.Windows.Cast<Window>());
    });

    [Fact]
    public Task FailedDirectWindowBinding_DoesNotLeaveAHiddenWindowOrCloseTheSession() => SharedStaDispatcherHost.RunAsync(async () =>
    {
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        using var fixture = new Fixture();
        var invalidFeed = new HttpsTestFeed("http://127.0.0.1/", "unused", "unused", "candidate.zip");
        await using var session = new UpdaterSession(new LocalUpdateJob(fixture.Workspace, fixture, fixture.Runtime),
            fixture.Runtime, fixture.Runtime.Inspect(), invalidFeed);
        var existing = app.Windows.OfType<UpdaterWindow>().ToHashSet();
        try
        {
            Assert.Throws<InvalidDataException>(() => new UpdaterWindow(session, AppTheme.Dark));
            Assert.Empty(app.Windows.OfType<UpdaterWindow>().Except(existing));
            Assert.False(session.IsClosed);
            Assert.Equal(0, fixture.Runtime.Disposals);
        }
        finally
        {
            foreach (var orphan in app.Windows.OfType<UpdaterWindow>().Except(existing).ToArray())
                orphan.DiscardPreparedWindow();
        }
    });

    [Fact]
    public Task ClosingUpdaterWindow_ClearsApplicationThemeProvider() => SharedStaDispatcherHost.RunAsync(async () =>
    {
        var providerField = typeof(WindowThemeResolver).GetField("_applicationThemeProvider", System.Reflection.BindingFlags.Static | System.Reflection.BindingFlags.NonPublic)!;
        var window = new UpdaterWindow(null, AppTheme.Dark);
        try
        {
            Assert.NotNull(providerField.GetValue(null));
            window.Close();
            await window.WindowClosed.WaitAsync(Token);
            Assert.Null(providerField.GetValue(null));
        }
        finally
        {
            window.Close();
            WindowThemeResolver.SetApplicationThemeProvider(null);
        }
    });

    [VisualIntegrationTheory]
    [Trait("Category", "Integration")]
    [Trait("Category", "VisualWpf")]
    [InlineData(WindowState.Normal)]
    [InlineData(WindowState.Maximized)]
    public Task ReopeningTheUpdaterRestoresItsPreviousWindowState(WindowState previous) => SharedStaDispatcherHost.RunAsync(async () =>
    {
        var window = UpdaterWindow.Prepare(AppTheme.Dark);
        try
        {
            window.BindSession(null, AppTheme.Dark);
            window.ShowActivated = false;
            window.ShowInTaskbar = false;
            window.Show();
            window.WindowState = previous;
            window.WindowState = WindowState.Minimized;
            var restored = Signal();
            window.StateChanged += (_, _) => { if (window.WindowState != WindowState.Minimized) restored.TrySetResult(); };
            window.ShowOrActivate();
            await restored.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
            Assert.Equal(previous, window.WindowState);
        }
        finally { window.Close(); await window.WindowClosed; WindowThemeResolver.SetApplicationThemeProvider(null); }
    });

    [VisualIntegrationTheory]
    [Trait("Category", "Integration")]
    [Trait("Category", "VisualWpf")]
    [InlineData(false)]
    [InlineData(true)]
    public Task RestoringUpdaterRefreshesCompletedCheckAndOnlyPollsWhileVisible(bool hide) => SharedStaDispatcherHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        using var client = new HttpClient(new PackageHandler(fixture.Source));
        await using var session = fixture.RemoteSession(client);
        var entered = Signal();
        var release = Signal();
        fixture.BeforeAuthorization = async token =>
        {
            entered.TrySetResult();
            await release.Task.WaitAsync(token);
            throw new UpdateSelectionException("no-release");
        };
        _ = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var language = new LocalizationService("en");
        var window = new UpdaterWindow(session, AppTheme.Dark, localization: language)
        {
            Opacity = 0,
            ShowActivated = false,
            ShowInTaskbar = false,
        };
        try
        {
            window.Show();
            var check = session.CheckAsync();
            await entered.Task.WaitAsync(Token);
            window.Refresh();
            var poll = TestPrivateAccess.GetField<DispatcherTimer>(window, "_poll");
            var summary = (TextBlock)window.FindName("VersionText");
            Assert.True(poll.IsEnabled);
            Assert.Equal(language["Update_CheckingUpdateInformation"], summary.Text);

            SuspendPresentation();
            Assert.False(poll.IsEnabled);
            ResumePresentation();
            Assert.True(poll.IsEnabled);
            SuspendPresentation();
            Assert.False(poll.IsEnabled);

            release.TrySetResult();
            await check.WaitAsync(Token);
            Assert.False(session.IsBusy);
            Assert.Equal(language["Update_CheckingUpdateInformation"], summary.Text);
            ResumePresentation();
            Assert.Equal(language["Update_NoReleaseAvailable"], summary.Text);
            Assert.False(poll.IsEnabled);
        }
        finally
        {
            release.TrySetResult();
            window.Close();
            await window.WindowClosed;
            WindowThemeResolver.SetApplicationThemeProvider(null);
        }

        void SuspendPresentation()
        {
            if (hide) window.Hide();
            else window.WindowState = WindowState.Minimized;
        }

        void ResumePresentation()
        {
            if (hide) window.Show();
            else window.WindowState = WindowState.Normal;
        }
    });

    [Fact]
    public async Task WorkspaceLogRetainsFailuresAndRecovery_AndDrainsAfterControlCleanup()
    {
        using var fixture = new Fixture();
        UpdaterLog.Attach(fixture.Workspace);
        await using var session = fixture.Session();
        await session.VerifyAsync(fixture.Source);
        fixture.Runtime.DeferralReason = "microphone-owned";
        Assert.Equal(UpdateJobPhase.Deferred, (await session.InstallAsync()).Phase);
        fixture.Runtime.DeferralReason = null;
        fixture.Runtime.FailDeployment = true;
        Assert.Equal(UpdateJobPhase.RolledBack, (await session.InstallAsync()).Phase);
        await session.CloseSafelyAsync();
        UpdateLog.Write(session.Diagnostics, new(UpdateLogKind.CleanupFailed, Error: new IOException(@"private path C:\Users\ExampleUser\Secret\settings.json")));
        await session.DisposeAsync();
        string text = await File.ReadAllTextAsync(fixture.Workspace.Resolve("updater.log"), Token);
        Assert.Contains("event=SessionOpened", text);
        Assert.Contains("phase=Deferred", text);
        Assert.Contains("reason=microphone-owned", text);
        Assert.Contains("event=OperationFailed", text);
        Assert.Contains("phase=RolledBack", text);
        Assert.Contains("event=CleanupFailed", text);
        Assert.Contains("event=SessionClosed", text);
        Assert.DoesNotContain("ExampleUser", text);
        Assert.DoesNotContain("settings.json", text);
        Assert.Equal(1, fixture.Runtime.Recovers);
        using var exclusive = File.Open(fixture.Workspace.Resolve("updater.log"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Fact]
    public async Task FailingDiagnosticCallbacksCannotChangeUpdateOutcomeOrCleanup()
    {
        using var fixture = new Fixture();
        var diagnostics = new ThrowingUpdateLog();
        fixture.Workspace.Diagnostics = diagnostics;
        await using var session = fixture.Session();
        Assert.Equal(UpdateJobPhase.Ready, (await session.VerifyAsync(fixture.Source)).Phase);
        Assert.Equal(UpdateJobPhase.Completed, (await session.InstallAsync()).Phase);
        await session.DisposeAsync();
        Assert.True(diagnostics.Calls > 0);
        Assert.True(diagnostics.Disposed);
        Assert.True(fixture.Runtime.Disposed);
        Assert.Equal(1, fixture.Runtime.Deploys);
    }

    private sealed class ThrowingUpdateLog : IUpdateLog
    {
        internal int Calls;
        internal bool Disposed;
        public void Write(UpdateLogEvent entry) { Calls++; throw new IOException("injected log failure"); }
        public ValueTask DisposeAsync() { Disposed = true; return ValueTask.FromException(new IOException("injected log disposal failure")); }
    }

    [Fact]
    public async Task RuntimeCleanupFailureStillDisposesDownloadClientAndDrainsLog_WithoutReplacingTheError()
    {
        using var fixture = new Fixture();
        UpdaterLog.Attach(fixture.Workspace);
        var handler = new PackageHandler(fixture.Source);
        using var client = new HttpClient(handler);
        var session = fixture.RemoteSession(client);
        var failure = new IOException("injected runtime disposal failure");
        fixture.Runtime.DisposalFailure = failure;
        Assert.Same(failure, await Assert.ThrowsAsync<IOException>(() => session.DisposeAsync().AsTask()));
        Assert.True(session.IsClosed);
        Assert.True(handler.Disposed);
        Assert.Equal(1, fixture.Runtime.Disposals);
        await session.DisposeAsync();
        Assert.Equal(1, fixture.Runtime.Disposals);
        string text = await File.ReadAllTextAsync(fixture.Workspace.Resolve("updater.log"), Token);
        Assert.Contains("event=CleanupFailed", text);
        Assert.Contains("event=SessionClosed", text);
        using var exclusive = File.Open(fixture.Workspace.Resolve("updater.log"), FileMode.Open, FileAccess.ReadWrite, FileShare.None);
    }

    [Fact]
    public async Task AutomationRequiresExactVersionAndApproval_ThenCancellationRevokesRestart()
    {
        using var fixture = new Fixture();
        using var client = new HttpClient(new PackageHandler(fixture.Source));
        var copying = Signal();
        await using var session = fixture.RemoteSession(client, async (_, token) =>
        { copying.TrySetResult(); await Task.Delay(Timeout.InfiniteTimeSpan, token); });
        await using var server = new UpdaterControlServer(session, fixture.Workspace);
        Assert.False(server.Handle(new(1, "apply", "1.0.1")).Accepted);
        Assert.False(server.Handle(new(1, "apply", "1.0", true)).Accepted);
        Assert.True(server.Handle(new(1, "apply", "9.0.0", true)).Accepted);
        await server.ActiveApproval!.WaitAsync(Token);
        Assert.Equal("requested-version-unavailable", server.Handle(new(1, "status")).Error);
        Assert.False(Directory.Exists(fixture.Workspace.Resolve("job-download")));
        Assert.Equal(0, fixture.Runtime.Deploys);
        Assert.True(server.Handle(new(1, "apply", "1.0.1", true)).Accepted);
        await copying.Task.WaitAsync(Token);
        Assert.True(server.Handle(new(1, "pause")).Accepted);
        await server.ActiveApproval!.WaitAsync(Token);
        Assert.Equal(UpdateJobPhase.Paused, session.Snapshot.Phase);
        Assert.False(fixture.Runtime.Preparing.Task.IsCompleted);
        Assert.True(server.Handle(new(1, "cancel")).Accepted);
        await server.DisposeAsync();
        Assert.False(server.Handle(new(1, "apply", "1.0.1", true)).Accepted);
        Assert.Equal("Cancelled", AudioPilot.UpdateProtocol.UpdaterControlWire.ReadLastResult(fixture.Workspace.Root)!.Phase);
        Assert.Equal(0, fixture.Runtime.Deploys);
    }

    [Fact]
    public void StagingCdnPolicy_RejectsCrossOriginCredentialsAndDowngrades()
    {
        Assert.True(HttpsStagingFeed.IsReleaseAsset(new Uri("https://release-assets.githubusercontent.com/github-production-release-asset/1/file?sig=temporary")));
        foreach (string url in new[]
        {
            "http://release-assets.githubusercontent.com/github-production-release-asset/file",
            "https://release-assets.githubusercontent.com.evil.invalid/github-production-release-asset/file",
            "https://name:secret@release-assets.githubusercontent.com/github-production-release-asset/file",
            "https://release-assets.githubusercontent.com:444/github-production-release-asset/file",
            "https://release-assets.githubusercontent.com/unrelated/file"
        })
        {
            Assert.False(HttpsStagingFeed.IsReleaseAsset(new Uri(url)));
        }
    }

    [Fact]
    public async Task ReleaseRedirectHandler_ForwardsTransferHeadersIncludingIdentityEncodingWithoutCredentials()
    {
        const string origin = "https://github.com/Haanuwaa/AudioPilot/releases/download/updater-stable-feed/";
        const string cdn = "https://release-assets.githubusercontent.com/github-production-release-asset/1/package.zip";
        HttpRequestMessage? redirectedRequest = null;
        var inner = new StubHttpHandler(request =>
        {
            if (request.RequestUri!.AbsoluteUri.StartsWith(origin, StringComparison.Ordinal))
            {
                var redirect = new HttpResponseMessage(System.Net.HttpStatusCode.Found);
                redirect.Headers.Location = new Uri(cdn);
                return redirect;
            }
            redirectedRequest = request;
            return new HttpResponseMessage(System.Net.HttpStatusCode.OK);
        });
        using var client = new HttpClient(new HttpsStagingFeed.ReleaseRedirectHandler(origin, inner));
        using var initial = new HttpRequestMessage(HttpMethod.Get, origin + "package.zip");
        initial.Headers.AcceptEncoding.ParseAdd("identity");
        initial.Headers.Range = new System.Net.Http.Headers.RangeHeaderValue(128, null);
        initial.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", "secret");

        using var response = await client.SendAsync(initial, Token);
        Assert.Equal(System.Net.HttpStatusCode.OK, response.StatusCode);
        Assert.NotNull(redirectedRequest);
        Assert.Equal("identity", Assert.Single(redirectedRequest!.Headers.AcceptEncoding).Value);
        Assert.Equal(128, Assert.Single(redirectedRequest.Headers.Range!.Ranges).From);
        Assert.Null(redirectedRequest.Headers.Authorization);
    }

    [Fact]
    public async Task ControlServer_RejectsClientsFailingIntegrityCheckWithoutDispatching()
    {
        using var fixture = new Fixture();
        UpdaterLog.Attach(fixture.Workspace);
        await using var session = fixture.Session();
        int dispatched = 0;
        await using var server = new UpdaterControlServer(
            session,
            fixture.Workspace,
            dispatch: action => { dispatched++; return Task.FromResult(action()); },
            verifyClientIntegrity: static _ => false);

        var endpoint = OwnedWorkspace.ReadJson<UpdateProtocol.UpdaterEndpoint>(fixture.Workspace.Resolve("control.json"));
        await Assert.ThrowsAnyAsync<IOException>(() =>
            SendControlAsync(endpoint, new(1, "apply", "1.0.1", true)));
        Assert.Equal(0, dispatched);
        Assert.Equal(0, fixture.Runtime.Deploys);

        await server.DisposeAsync();
        await fixture.Workspace.Diagnostics!.DisposeAsync();
        string log = File.ReadAllText(fixture.Workspace.Resolve("updater.log"));
        Assert.Contains("reason=unauthorized-client", log, StringComparison.Ordinal);
    }

    private sealed class StubHttpHandler(Func<HttpRequestMessage, HttpResponseMessage> responder) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken cancellationToken) =>
            Task.FromResult(responder(request));
    }

    [Fact]
    public async Task ClosingDuringCopy_PausesAndRetainsProgressForReopening()
    {
        using var fixture = new Fixture();
        var copied = Signal();
        var session = fixture.Session(async (_, token) => { copied.TrySetResult(); await Task.Delay(Timeout.Infinite, token); });
        var action = session.VerifyAsync(fixture.Source);
        await copied.Task.WaitAsync(Token);
        await session.CloseSafelyAsync();
        Assert.Equal(UpdateJobPhase.Paused, (await action).Phase);
        Assert.True(session.Snapshot.Bytes > 0);
        Assert.True(fixture.Runtime.Disposed);
        Assert.Equal(0, fixture.Runtime.Deploys);
        Assert.True(File.Exists(fixture.Source));
        await using var reopened = fixture.Session();
        Assert.Equal(UpdateJobPhase.Paused, reopened.Snapshot.Phase);
        foreach (string language in new[] { "en", "es" })
        {
            var localization = new LocalizationService(language);
            var view = UpdaterPresentation.From(reopened.Snapshot, busy: false, selected: true, language: localization);
            Assert.Equal(localization["Update_CopyPaused"], view.Heading);
            Assert.Equal(localization["Update_YourProgressIsSavedResumeToFinish"], view.Message);
            Assert.True(view.CanResume);
            Assert.False(view.CanInstall);
        }
        Assert.Equal(UpdateJobPhase.Ready, (await reopened.VerifyAsync(fixture.Source)).Phase);
    }

    [Fact]
    public async Task ClosingDuringPreparation_ReleasesAdmissionAndNeverDeploys()
    {
        using var fixture = new Fixture();
        fixture.Runtime.HoldPreparation = true;
        await using var session = fixture.Session();
        await session.VerifyAsync(fixture.Source);
        var action = session.InstallAsync();
        await fixture.Runtime.Preparing.Task.WaitAsync(Token);
        await session.CloseSafelyAsync();
        Assert.Equal(UpdateJobPhase.Cancelled, (await action).Phase);
        Assert.Equal(1, fixture.Runtime.CancelledPreparation);
        Assert.False(fixture.Runtime.AdmissionBlocked);
        Assert.Equal(0, fixture.Runtime.Deploys);
    }

    [Fact]
    public async Task ClosingDuringInstallation_JoinsCommitWithoutCancellingTheWorker()
    {
        using var fixture = new Fixture();
        fixture.Runtime.HoldDeployment = true;
        await using var session = fixture.Session();
        await session.VerifyAsync(fixture.Source);
        var action = session.InstallAsync();
        await fixture.Runtime.Deploying.Task.WaitAsync(Token);
        var closing = session.CloseSafelyAsync();
        Assert.False(closing.IsCompleted);
        Assert.False(fixture.Runtime.Disposed);
        Assert.False(session.Cancel());
        fixture.Runtime.ReleaseDeployment.TrySetResult();
        Assert.Equal(UpdateJobPhase.Completed, (await action).Phase);
        await closing;
        Assert.True(fixture.Runtime.Disposed);
        Assert.Equal(0, fixture.Runtime.CancelledPreparation);
    }

    [Fact]
    public async Task ClosingWithFailedRecoveryAllowsAttentionThenAnExplicitIdleClose()
    {
        using var fixture = new Fixture();
        fixture.Runtime.HoldDeployment = true;
        fixture.Runtime.FailDeployment = fixture.Runtime.FailRecovery = true;
        await using var session = fixture.Session();
        await session.VerifyAsync(fixture.Source);
        var action = session.InstallAsync();
        await fixture.Runtime.Deploying.Task.WaitAsync(Token);
        var closing = session.CloseSafelyAsync();
        fixture.Runtime.ReleaseDeployment.TrySetResult();
        Assert.Equal(UpdateJobPhase.RecoveryRequired, (await action).Phase);
        await Assert.ThrowsAsync<InvalidOperationException>(() => closing);
        Assert.False(fixture.Runtime.Disposed);
        await session.CloseSafelyAsync();
        Assert.True(fixture.Runtime.Disposed);
        Assert.True(File.Exists(fixture.Workspace.Resolve("job.json")));
        Assert.Equal(1, fixture.Runtime.Recovers);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ThemedWindow_RequiresExplicitInstallAndHasAccessibleActions(bool light) => SharedStaDispatcherHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        await using var session = fixture.Session();
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        ResourceDictionary resources = app.Resources;
        var window = new UpdaterWindow(session, light ? AppTheme.Light : AppTheme.Dark, () => fixture.Source, static (_, _) => Task.FromResult(true));
        try
        {
            var browse = (Button)window.FindName("BrowseButton");
            var verify = (Button)window.FindName("VerifyButton");
            var install = (Button)window.FindName("InstallButton");
            Assert.Null(((TextBox)window.FindName("PackagePath")).ReadLocalValue(FrameworkElement.ContextMenuProperty));
            Assert.Null(((TextBox)window.FindName("DetailsText")).ReadLocalValue(FrameworkElement.ContextMenuProperty));
            Assert.False(install.IsDefault);
            Assert.False(install.IsEnabled);
            browse.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(verify.IsEnabled);
            verify.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await window.ActiveAction!.WaitAsync(Token);
            Assert.True(install.IsEnabled);
            Assert.Equal(Visibility.Visible, install.Visibility);
            Assert.False(install.IsKeyboardFocused);
            Assert.False(((Expander)window.FindName("TechnicalDetails")).IsExpanded);
            install.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await window.ActiveAction!.WaitAsync(Token);
            Assert.Equal(UpdateJobPhase.Completed, session.Snapshot.Phase);
            Assert.Equal(1, fixture.Runtime.Deploys);
            Assert.Equal("AudioPilot was updated", ((TextBlock)window.FindName("StatusHeading")).Text);
            Assert.Equal(Visibility.Visible, window.StatusIcon.Visibility);
            Assert.Same(AppDialogWindow.GetIcon(AppDialogKind.Success), window.StatusIcon.Data);
            Assert.Equal("1.0.1 (x64)", ((TextBlock)window.FindName("InstalledText")).Text);
            window.Close();
            await window.WindowClosed.WaitAsync(Token);
        }
        finally { window.Close(); app.Resources = resources; WindowThemeResolver.SetApplicationThemeProvider(null); }
    });

    [Fact]
    public Task SingleApprovalDownloadsVerifiesAndInstalls_DecliningKeepsTheOriginalUntouched() => SharedStaDispatcherHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        using var client = new HttpClient(new PackageHandler(fixture.Source));
        await using var session = fixture.RemoteSession(client);
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var resources = app.Resources;
        bool allowUpdate = false;
        int confirmations = 0;
        var window = new UpdaterWindow(session, AppTheme.Dark, confirm: (consent, _) =>
        {
            confirmations++;
            Assert.False(consent.PackageReady);
            return Task.FromResult(allowUpdate);
        });
        try
        {
            ((Button)window.FindName("VerifyButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await window.ActiveAction!.WaitAsync(Token);
            Assert.Equal(UpdateJobPhase.Available, session.Snapshot.Phase);
            Assert.Equal(0, session.Snapshot.Bytes);
            Assert.Equal("1.0.1", ((TextBlock)window.FindName("VersionText")).Text);
            Assert.False(Directory.Exists(fixture.Workspace.Resolve("job-stage")));
            Assert.Equal(0, confirmations);
            ((Button)window.FindName("VerifyButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await window.ActiveAction!.WaitAsync(Token);
            Assert.Equal(1, confirmations);
            Assert.Equal(UpdateJobPhase.Available, session.Snapshot.Phase);
            allowUpdate = true;
            ((Button)window.FindName("VerifyButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await window.ActiveAction!.WaitAsync(Token);
            Assert.Equal(UpdateJobPhase.Completed, session.Snapshot.Phase);
            Assert.Equal(2, confirmations);
            Assert.Equal(1, fixture.Runtime.Deploys);
            window.Close(); await window.WindowClosed.WaitAsync(Token);
        }
        finally { window.Close(); app.Resources = resources; WindowThemeResolver.SetApplicationThemeProvider(null); }
    });

    [Theory]
    [InlineData("pause")]
    [InlineData("cancel")]
    [InlineData("close")]
    public async Task InterruptingApprovedDownloadCannotPrepareOrRestartTheApp(string interrupt)
    {
        using var fixture = new Fixture();
        using var client = new HttpClient(new PackageHandler(fixture.Source));
        var transferred = Signal();
        await using var session = fixture.RemoteSession(client, async (_, token) =>
        {
            transferred.TrySetResult();
            await Task.Delay(Timeout.InfiniteTimeSpan, token);
        });
        await session.CheckAsync(Token);
        var work = session.UpdateAndRestartAsync(session.Snapshot, Token);
        await transferred.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
        Assert.False(fixture.Runtime.Preparing.Task.IsCompleted);
        if (interrupt == "pause") Assert.True(session.Pause());
        else if (interrupt == "cancel") Assert.True(session.Cancel());
        else await session.CloseSafelyAsync();
        Assert.Equal(interrupt == "cancel" ? UpdateJobPhase.Cancelled : UpdateJobPhase.Paused, (await work).Phase);
        Assert.Equal(0, fixture.Runtime.Deploys);
        Assert.False(fixture.Runtime.Preparing.Task.IsCompleted);
        Assert.True(File.Exists(fixture.Source));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task PausedUpdateOnlyNeedsAnotherDialogAfterReopening(bool reopen) => SharedStaDispatcherHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        var transferred = Signal();
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var resources = app.Resources;
        var localization = new LocalizationService("en");
        int confirmations = 0;
        await using var first = fixture.RemoteSession(new HttpClient(new PackageHandler(fixture.Source)), async (_, token) =>
        {
            if (transferred.TrySetResult()) await Task.Delay(Timeout.InfiniteTimeSpan, token);
        });
        var window = Open(first);
        try
        {
            Click("VerifyButton");
            await window.ActiveAction!.WaitAsync(TimeSpan.FromSeconds(5), Token);
            Click("VerifyButton");
            await transferred.Task.WaitAsync(TimeSpan.FromSeconds(5), Token);
            window.Refresh(force: true);
            Assert.Equal(localization["Update_PauseAndClose"], FindButton("CloseButton").Content);
            Click("PauseButton");
            await window.ActiveAction!.WaitAsync(TimeSpan.FromSeconds(5), Token);
            Assert.Equal(UpdateJobPhase.Paused, first.Snapshot.Phase);
            Assert.Equal(0, fixture.Runtime.Deploys);
            Assert.Equal(localization["Update_ResumeAndRestart"], FindButton("PauseButton").Content);
            Assert.Equal(1, confirmations);

            if (reopen)
            {
                window.Close();
                await window.WindowClosed.WaitAsync(TimeSpan.FromSeconds(5), Token);
                await using var second = fixture.RemoteSession(new HttpClient(new PackageHandler(fixture.Source)));
                window = Open(second);
                Assert.Equal(localization["Update_Resume"], FindButton("PauseButton").Content);
                await ResumeAsync(second);
            }
            else await ResumeAsync(first);
        }
        finally
        {
            if (!window.WindowClosed.IsCompleted) window.Close();
            await window.WindowClosed.WaitAsync(TimeSpan.FromSeconds(5), Token);
            app.Resources = resources;
            WindowThemeResolver.SetApplicationThemeProvider(null);
        }

        UpdaterWindow Open(UpdaterSession session) => new(session, AppTheme.Dark, confirm: (_, _) =>
        {
            confirmations++;
            return Task.FromResult(true);
        }, localization: localization);
        Button FindButton(string name) => (Button)window.FindName(name);
        void Click(string name) => FindButton(name).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        async Task ResumeAsync(UpdaterSession session)
        {
            Click("PauseButton");
            await window.ActiveAction!.WaitAsync(TimeSpan.FromSeconds(5), Token);
            Assert.Equal(UpdateJobPhase.Completed, session.Snapshot.Phase);
            Assert.Equal(reopen ? 2 : 1, confirmations);
            Assert.Equal(1, fixture.Runtime.Deploys);
            window.Close();
            await window.WindowClosed.WaitAsync(TimeSpan.FromSeconds(5), Token);
        }
    });

    [Fact]
    public Task ClosingPendingInstallConfirmation_CancelsConsentWithoutPreparing() => SharedStaDispatcherHost.RunAsync(async () =>
    {
        using var fixture = new Fixture();
        await using var session = fixture.Session();
        await session.VerifyAsync(fixture.Source);
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        var resources = app.Resources;
        var entered = Signal();
        var window = new UpdaterWindow(session, AppTheme.Dark, confirm: async (_, token) =>
        {
            entered.TrySetResult(); await Task.Delay(Timeout.InfiniteTimeSpan, token); return true;
        });
        try
        {
            ((Button)window.FindName("InstallButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            await entered.Task.WaitAsync(Token);
            var action = window.ActiveAction;
            window.Close(); await window.WindowClosed.WaitAsync(TimeSpan.FromSeconds(10), Token);
            await action!.WaitAsync(Token);
            Assert.False(fixture.Runtime.Preparing.Task.IsCompleted);
            Assert.Equal(0, fixture.Runtime.Deploys);
            Assert.True(fixture.Runtime.Disposed);
        }
        finally { window.Close(); app.Resources = resources; WindowThemeResolver.SetApplicationThemeProvider(null); }
    });

    [Fact]
    public async Task MicrophoneOwnershipDefersInstallationAndKeepsThePackageReady()
    {
        using var fixture = new Fixture();
        fixture.Runtime.DeferralReason = "microphone-owned";
        await using var session = fixture.Session();
        await session.VerifyAsync(fixture.Source);
        var result = await session.InstallAsync();
        Assert.Equal(UpdateJobPhase.Deferred, result.Phase);
        Assert.Equal(0, fixture.Runtime.Deploys);
        Assert.False(fixture.Runtime.AdmissionBlocked);
        var view = UpdaterPresentation.From(result, busy: false, selected: true);
        Assert.Contains("microphone", view.Message, StringComparison.OrdinalIgnoreCase);
        Assert.True(view.CanInstall);
        Assert.False(view.CanBrowse);
        fixture.Runtime.DeferralReason = null;
        Assert.Equal(UpdateJobPhase.Completed, (await session.InstallAsync()).Phase);
        Assert.Equal(1, fixture.Runtime.Deploys);
    }

    [Fact]
    public async Task MissingPreparedDeltaFallsBackToTheApprovedFullPackageBeforePreparation()
    {
        using var fixture = new Fixture();
        var feed = new HttpsTestFeed("https://127.0.0.1:45123/", "unused", "unused", "candidate.zip");
        var approval = await fixture.AuthorizeAsync(feed.Target, fixture.Runtime.Inspect(), Token);
        var delta = approval.Artifact with { FileName = PortableDelta.Name(approval.Artifact.FileName, "1.0.0"), Length = 50 };
        fixture.Delta = delta;
        string statePath = fixture.Workspace.Resolve("job.json");
        await using (var job = new LocalUpdateJob(fixture.Workspace, fixture, fixture.Runtime))
        {
            var available = await job.CheckAsync(feed, Token);
            Assert.Equal(UpdateJobPhase.Available, available.Phase);
            Assert.Equal(delta, available.Delta);
        }
        OwnedWorkspace.WriteJson(statePath, OwnedWorkspace.ReadJson<UpdateJobState>(statePath) with
        {
            Phase = UpdateJobPhase.Ready,
            Delta = delta,
            PreparedGeneration = "1.0.1_" + Guid.NewGuid().ToString("N")
        });
        UpdaterSession? observer = null;
        using var client = new HttpClient(new PackageHandler(fixture.Source, request =>
        {
            Assert.Equal(feed.GetPackageUri(approval.Artifact), request.RequestUri);
            Assert.False(fixture.Runtime.Preparing.Task.IsCompleted);
            var state = observer!.Snapshot;
            Assert.Equal(approval.Version, state.Version);
            Assert.Equal(approval.Artifact.Length, state.DownloadLength);
            var view = UpdaterPresentation.From(state, busy: true, selected: true, remote: true);
            Assert.Equal(LocalizationService.Default["Update_DownloadingFullPackage"], view.Heading);
        }));
        await using var session = fixture.RemoteSession(client);
        observer = session;
        var result = await session.UpdateAndRestartAsync(session.Snapshot, Token);
        Assert.Equal(UpdateJobPhase.Completed, result.Phase);
        Assert.True(result.FullDownloadOnly);
        Assert.Equal(1, fixture.Runtime.Deploys);
    }

    [Fact]
    public void PresentationDoesNotOfferCancellationOrInstallationDuringRecovery()
    {
        var state = new UpdateJobState(1, 1, Guid.NewGuid().ToString("N"), "fixture", UpdateJobPhase.Recovering);
        var view = UpdaterPresentation.From(state, busy: true, selected: true);
        Assert.False(view.CanCancel);
        Assert.False(view.CanInstall);
        Assert.False(view.CanBrowse);
        Assert.True(view.Indeterminate);
    }

    [Theory]
    [InlineData(nameof(UpdateJobPhase.Staging), true)]
    [InlineData(nameof(UpdateJobPhase.Paused), true)]
    [InlineData(nameof(UpdateJobPhase.Verifying), false)]
    [InlineData(nameof(UpdateJobPhase.Preparing), false)]
    [InlineData(nameof(UpdateJobPhase.Installing), false)]
    [InlineData(nameof(UpdateJobPhase.Recovering), false)]
    public void ByteCountsAreOnlyShownForTransferProgress(string phaseName, bool showsBytes)
    {
        var phase = Enum.Parse<UpdateJobPhase>(phaseName);
        var artifact = new UpdateArtifact("package.zip", "portable", "win-x64", "self-contained", 10_000_000, new string('A', 64));
        var state = new UpdateJobState(1, 1, Guid.NewGuid().ToString("N"), "fixture", phase, Artifact: artifact, Bytes: artifact.Length);
        var view = UpdaterPresentation.From(state, busy: phase != UpdateJobPhase.Paused, selected: true, remote: true, language: LocalizationService.English);
        Assert.Equal(showsBytes, view.Progress.Length > 0);
        if (showsBytes) Assert.Equal(LocalizationService.English.FormatKey("Update_000Of100", 10d, 10d), view.Progress);
        Assert.Equal(!showsBytes, view.Indeterminate);
    }

    [Fact]
    public Task ConsentUsesDecimalMegabytesForBothTransfers() => SharedStaDispatcherHost.RunAsync(() =>
    {
        var owner = new Window();
        try
        {
            var language = LocalizationService.English;
            LocalizationContext.SetService(owner, language);
            var full = new UpdateConsent("1.0.0", "1.0.1", 10_000_000, false);
            Assert.Contains(language.FormatKey("Update_ConsentDownload", 10d), full.CreateDialog(owner).Message, StringComparison.Ordinal);
            var delta = full with { DeltaBytes = 2_500_000 };
            Assert.Contains(language.FormatKey("Update_ConsentDeltaDownload", 2.5d, 10d), delta.CreateDialog(owner).Message, StringComparison.Ordinal);
        }
        finally { owner.Close(); }
        return Task.CompletedTask;
    });

    private static TaskCompletionSource Signal() => new(TaskCreationOptions.RunContinuationsAsynchronously);
    private sealed class Fixture : IDisposable, ILocalUpdateTrust
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "AudioPilot-ui-" + Guid.NewGuid().ToString("N"));
        public OwnedWorkspace Workspace { get; }
        public string Source { get; }
        public Runtime Runtime { get; } = new();
        public Func<CancellationToken, Task>? BeforeAuthorization;
        public Func<string, FileStream>? OpenVerifiedStream;
        public UpdateArtifact? Delta;
        private readonly AuthorizedUpdate _authorization;
        public Fixture()
        {
            Workspace = new(Path.Combine(_root, "work"));
            Source = Path.Combine(_root, "candidate.zip");
            byte[] data = RandomNumberGenerator.GetBytes(180000);
            File.WriteAllBytes(Source, data);
            var artifact = new UpdateArtifact("candidate.zip", "portable", "win-x64", "self-contained", data.Length, Convert.ToHexString(SHA256.HashData(data)));
            _authorization = new("1.0.1", artifact);
        }
        public UpdaterSession Session(Func<long, CancellationToken, Task>? checkpoint = null) => new(new LocalUpdateJob(Workspace, this, Runtime, checkpoint), Runtime, Runtime.Inspect());
        public UpdaterSession RemoteSession(HttpClient client, Func<long, CancellationToken, Task>? checkpoint = null) => new(new LocalUpdateJob(Workspace, this, Runtime, checkpoint), Runtime, Runtime.Inspect(),
            new HttpsTestFeed("https://127.0.0.1:45123/", "unused", "unused", "candidate.zip"), client);
        public async Task<AuthorizedUpdate> AuthorizeAsync(string target, UpdateSelection selection, CancellationToken token)
        {
            if (BeforeAuthorization != null) await BeforeAuthorization(token);
            return _authorization with { Delta = Delta };
        }
        public async Task<VerifiedLocalUpdate> OpenPackageAsync(string path, UpdateSelection selection, CancellationToken token)
        {
            await ResumableDownload.VerifyAsync(path, _authorization.Artifact.Length, _authorization.Artifact.Sha256, token);
            return new(() => _authorization, _authorization, path, OpenVerifiedStream?.Invoke(path) ?? File.OpenRead(path));
        }
        public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
    }
    private sealed class PackageHandler(string path, Action<HttpRequestMessage>? observe = null) : HttpMessageHandler
    {
        internal bool Disposed;
        protected override void Dispose(bool disposing) { Disposed = true; base.Dispose(disposing); }
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken token)
        {
            observe?.Invoke(request);
            return Task.FromResult(new HttpResponseMessage(System.Net.HttpStatusCode.OK)
            { Content = new ByteArrayContent(File.ReadAllBytes(path)), RequestMessage = request });
        }
    }
    private sealed class Runtime : ILocalUpdateRuntime, IAsyncDisposable
    {
        public string Context => "ui-test";
        public bool RecoveryPending { get; private set; }
        public bool HoldPreparation, HoldDeployment, FailDeployment, FailRecovery, Disposed, AdmissionBlocked;
        public string? DeferralReason;
        public int Deploys, CancelledPreparation, Recovers, Disposals;
        public Exception? DisposalFailure;
        public TaskCompletionSource Preparing { get; } = Signal();
        public TaskCompletionSource Deploying { get; } = Signal();
        public TaskCompletionSource ReleaseDeployment { get; } = Signal();
        public UpdateSelection Inspect() => new("portable", "win-x64", "self-contained", "1.0.0", "1.0.0");
        public async Task<UpdateJobPreparation> PrepareAsync(CancellationToken token)
        {
            AdmissionBlocked = true; Preparing.TrySetResult();
            if (HoldPreparation) await Task.Delay(Timeout.Infinite, token);
            return DeferralReason == null ? new(true) : new(false, DeferralReason);
        }
        public Task CancelPreparationAsync(CancellationToken token) { CancelledPreparation++; AdmissionBlocked = false; return Task.CompletedTask; }
        public async Task<bool> DeployAsync(VerifiedLocalUpdate package)
        {
            Deploys++; RecoveryPending = true; Deploying.TrySetResult();
            if (HoldDeployment) await ReleaseDeployment.Task;
            if (FailDeployment) throw new IOException("injected deployment failure");
            RecoveryPending = false; return true;
        }
        public Task<bool> RecoverAsync() { Recovers++; if (FailRecovery) throw new IOException("injected recovery failure"); RecoveryPending = false; return Task.FromResult(false); }
        public ValueTask DisposeAsync() { Disposed = true; Disposals++; return DisposalFailure == null ? ValueTask.CompletedTask : ValueTask.FromException(DisposalFailure); }
    }
}
