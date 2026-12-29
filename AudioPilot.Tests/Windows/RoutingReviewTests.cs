using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using AudioPilot.ViewModels;
using NAudio.CoreAudioApi;
using static AudioPilot.Tests.Helpers.WpfWindowLayout;

namespace AudioPilot.Tests.Windows;

[Collection("WpfApplicationIsolation")]
public sealed class RoutingReviewTests
{
    private static ApplicationRoutingCheck Example(bool output, string name = "Discord")
    {
        string a = output ? "Speakers" : "USB Mic";
        string b = output ? "USB Headset" : "Headset Mic";
        return new(new(42, 123, name), output, [new() { Id = "a", Name = a }, new() { Id = "b", Name = b }],
            [new(Role.Console, "a", new(true, false, null)), new(Role.Multimedia, "a", new(true, false, null)),
             new(Role.Communications, "b", new(true, false, null))], ["A"], true);
    }

    private static AudioStateWindow WindowFor(LocalizationService language, RoutingReviewOperations operations, AudioSessionItem? item = null) =>
        new(language, () => new(false, false, false, false, []), () => [], _ => "", _ => Task.FromResult(AudioUndoResult.Incomplete),
            item, false, null, _ => "", operations, true);

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task DevicesAndSessionsCanBeInspectedWithoutWritingOrRescanningIdleRows(AppTheme theme) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(theme, () =>
        {
            foreach (var option in LocalizationService.Languages.Where(l => l.Code != "System"))
            {
                var language = new LocalizationService(option.Code);
                int reads = 0, checks = 0, writes = 0;
                var report = Example(true) with { Sessions = [new("a", true, 68, false), new("A", true, 30, true)] };
                var snapshot = new DeviceRoutingSnapshot(true, report.Devices, report.Roles,
                    [new(report.Process, report.Sessions), new(new(17, 1234, "Music"), [new("b", true, 42, false)]),
                        new(new(7, 5678, "Browser"), [new("a", false, 22, false)])], true);
                var window = WindowFor(language, new(
                    (_, _) => throw new InvalidOperationException(),
                    (pid, output, started, _) =>
                    {
                        checks++;
                        Assert.Equal((42u, true, (long?)123), (pid, output, started));
                        return Task.FromResult(report);
                    },
                    (_, _, _) => { writes++; throw new InvalidOperationException(); },
                    (output, _) => { reads++; Assert.True(output); return Task.FromResult(snapshot); }),
                    new AudioSessionItem("Master", 45, true, false));
                try
                {
                    var panel = Assert.IsType<RoutingReviewPanel>(window.RoutingContent.Content);
                    Assert.True(panel.ByDevice.IsChecked);
                    Layout(window, 360, 400);
                    Assert.Same(panel.FindResource("AppSectionTabButtonStyle"), panel.ByDevice.Style);
                    Assert.Same(panel.ByDevice.Style, panel.ByApp.Style);
                    Assert.Same(panel.FindResource(typeof(CheckBox)), panel.IncludeIdle.Style);
                    Assert.Equal(0, window.Scroller.ScrollableWidth);
                    AssertFieldsWithin(panel, window.Scroller);
                    Button[] Apps() => [.. WpfVisualTree.Descendants(panel.Endpoints).OfType<Button>()];
                    Assert.Equal(2, Apps().Length);
                    panel.IncludeIdle.IsChecked = true;
                    Layout(window, 524, 544);
                    Assert.Equal(1, reads);
                    Assert.Equal(0, checks);
                    Assert.Equal(3, Apps().Length);
                    Assert.Equal(Visibility.Collapsed, panel.Report.Visibility);
                    WpfVisualAssertions.NoBindingErrors(panel);
                    Capture((FrameworkElement)window.Content, $"routing-devices-{theme}-{option.Code}.png", "AUDIOPILOT_FEATURE_SHOTS");
                    Apps().Single(b => b.Content is TextBlock { Text: "Discord" }).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Equal(1, checks);
                    Assert.Equal(1, reads);
                    Assert.Equal(Visibility.Visible, panel.Report.Visibility);
                    Assert.Contains(language["Mix_Different"], panel.SessionList.Text);
                    Assert.Contains(language["Routing_SessionActive"], panel.SessionList.Text);
                    Assert.Contains(language["Routing_SessionMuted"], panel.SessionList.Text);
                    Assert.Contains("68%", panel.SessionList.Text);
                    Assert.Contains("30%", panel.SessionList.Text);
                    panel.SessionDetails.IsExpanded = true;
                    Layout(window, 524, 740);
                    WpfVisualAssertions.NoBindingErrors(panel);
                    Capture((FrameworkElement)window.Content, $"routing-sessions-{theme}-{option.Code}.png", "AUDIOPILOT_FEATURE_SHOTS");
                    Assert.Equal(0, writes);
                }
                finally { window.Close(); }
            }
            return Task.CompletedTask;
        }));

    [Fact]
    public Task LateDeviceReadsCannotOverwriteInputResultsOrOfferChanges() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, async () =>
        {
            var late = new TaskCompletionSource<DeviceRoutingSnapshot>(TaskCreationOptions.RunContinuationsAsynchronously);
            var report = Example(false);
            var snapshot = new DeviceRoutingSnapshot(false, report.Devices, report.Roles,
                [new(report.Process, [new("a", true)]), new(new(8, 456, "Recorder"), [new("A", true)])], false);
            var window = WindowFor(LocalizationService.English, new(
                (_, _) => throw new InvalidOperationException(), (_, _, _, _) => throw new InvalidOperationException(),
                (_, _, _) => throw new InvalidOperationException(), (output, _) => output ? late.Task : Task.FromResult(snapshot)),
                new AudioSessionItem("Master", 50, true, false));
            try
            {
                var panel = Assert.IsType<RoutingReviewPanel>(window.RoutingContent.Content);
                panel.Direction.SelectedIndex = 1;
                late.SetResult(snapshot with { Complete = true, Applications = [] });
                await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                Layout(window, 524, 544);
                Assert.Equal(LocalizationService.English["Routing_Incomplete"], panel.Status.Text);
                Assert.Equal(Visibility.Collapsed, panel.Report.Visibility);
                var text = WpfVisualTree.Descendants(panel.Endpoints).OfType<TextBlock>().Select(t => t.Text);
                Assert.Contains(text, t => t.Contains(LocalizationService.English["Mixer_SharedInputHelp"], StringComparison.Ordinal));
                Assert.DoesNotContain(text, t => t.Contains('%'));
                snapshot = new(false, [], [], [], true);
                panel.Refresh();
                Assert.Equal(LocalizationService.English["Routing_NoDevices"], panel.Status.Text);
                Assert.Empty(panel.Endpoints.Items);
            }
            finally { window.Close(); }
        }));

    [Fact]
    public void OnlyDistinctActiveOwnersShareAnInputAndIdleSessionsNeverCountAsActivity()
    {
        var report = Example(false);
        foreach (var device in report.Devices) device.Name = "Microphone";
        var snapshot = new DeviceRoutingSnapshot(false, report.Devices, report.Roles,
            [new(report.Process, [new("A", true), new("a", true), new("b", false)]),
                new(new(7, 234, "Discord"), [new("a", false), new("b", true)])], true);
        var devices = snapshot.ByDevice(true).ToArray();
        Assert.Equal(["Microphone (1)", "Microphone (2)"], devices.Select(d => d.Label));
        Assert.All(devices, device => Assert.False(device.SharedInput));
        Assert.Equal([Role.Console, Role.Multimedia], devices[0].Defaults);
        Assert.Equal(2, devices[0].Applications.Length);
        Assert.Equal(2, Assert.Single(snapshot.ByDevice(false).First().Applications).Sessions.Length);
        Assert.Single(snapshot.ByDevice(false).Last().Applications);
    }

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task CheckRoutingFitsAllLanguagesAndOnlyAppliesExplicitChanges(AppTheme theme) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(theme, () =>
        {
            foreach (LanguageOption option in LocalizationService.Languages.Where(o => o.Code != "System"))
            {
                var language = new LocalizationService(option.Code);
                int writes = 0;
                var window = WindowFor(language, new(
                    (_, _) => throw new InvalidOperationException(),
                    (_, output, _, _) => Task.FromResult(Example(output)),
                    (snapshot, id, _) =>
                    {
                        writes++;
                        return Task.FromResult(new ApplicationRoutingChange(ProcessAudioRoutingResult.Applied, new(true, false, id)));
                    }), new AudioSessionItem("Private window title", 55, false, false, processId: 42));
                try
                {
                    var content = (FrameworkElement)window.Content;
                    var panel = Assert.IsType<RoutingReviewPanel>(window.RoutingContent.Content);
                    Layout(window, 360, 400);
                    Assert.Equal(0, window.Scroller.ScrollableWidth);
                    AssertFieldsWithin(content, window.Scroller);
                    Assert.Equal(language["Routing_OtherDefault"], panel.Finding.Text);
                    Assert.Equal("Discord", panel.AppLabel.Text);
                    Assert.Contains("Discord", panel.Guidance.Text);
                    Assert.Equal(Visibility.Visible, panel.Report.Visibility);
                    Layout(window, 524, 544);
                    Assert.Equal(0, window.Scroller.ScrollableHeight);
                    WpfVisualAssertions.NoBindingErrors(content);
                    Capture(content, $"routing-{theme}-{option.Code}.png", "AUDIOPILOT_FEATURE_SHOTS");
                    panel.Comparison.SelectedIndex = 1;
                    Assert.Equal(language["Routing_Matches"], panel.Finding.Text);
                    panel.Direction.SelectedIndex = 1;
                    Assert.Contains("USB Mic", panel.Active.Text);
                    panel.UseCalls.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Equal("b", Assert.IsType<ApplicationRoutingDevice>(panel.Destination.SelectedValue).Id);
                    Layout(window, 524, 544);
                    Capture(content, $"apply-{theme}-{option.Code}.png", "AUDIOPILOT_FEATURE_SHOTS");
                    Assert.True(panel.Apply.IsEnabled);
                    Assert.Equal(0, writes);
                    panel.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Equal(1, writes);
                    NavigationCommands.Refresh.Execute(null, window);
                    Assert.Equal(1, writes);
                }
                finally { window.Close(); }
            }
            return Task.CompletedTask;
        }));

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task DiagnosticsPickerDistinguishesIdenticalDeviceNamesAndMixedRoles(AppTheme theme) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(theme, () =>
        {
            var report = Example(true, "ms-teams");
            foreach (var device in report.Devices) device.Name = "USB Audio";
            report.Roles[0] = new(Role.Console, "a", new(true, false, "a"));
            var window = WindowFor(LocalizationService.English, new(
                (_, _) => Task.FromResult(new[] { new RoutingProcess(41, 456, "Music"), report.Process }),
                (_, _, _, _) => Task.FromResult(report),
                (_, _, _) => throw new InvalidOperationException()));
            try
            {
                var panel = Assert.IsType<RoutingReviewPanel>(window.RoutingContent.Content);
                Assert.Equal(-1, panel.Applications.SelectedIndex);
                panel.Applications.SelectedIndex = 1;
                Layout(window, 524, 544);
                Assert.Equal(report.Process.Name, panel.Applications.Text);
                Assert.Contains("USB Audio (1)", panel.Active.Text);
                Assert.Equal("USB Audio (2)", panel.Destination.Devices![3].Name);
                Assert.False(Assert.IsType<ApplicationRoutingDevice>(panel.Destination.SelectedValue).IsSelectable);
                Assert.False(panel.Apply.IsEnabled);
                Assert.Contains("Teams", panel.Guidance.Text);
                WpfVisualAssertions.NoBindingErrors(panel);
                Capture((FrameworkElement)window.Content, $"diagnostics-{theme}.png", "AUDIOPILOT_FEATURE_SHOTS");
                panel.Destination.SelectedIndex = 1;
                Assert.True(panel.Apply.IsEnabled);
                Assert.Equal(LocalizationService.English["Routing_Clear"], panel.Scope.Text);
                report.Devices[0].Name = new string('W', 220);
                NavigationCommands.Refresh.Execute(null, window);
                Layout(window, 360, 400);
                Assert.Equal(0, window.Scroller.ScrollableWidth);
                AssertFieldsWithin(panel, window.Scroller);
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        }));

    [Fact]
    public Task DiagnosticsDoesNotSwitchToAnUnrelatedAppWhenTheSelectedProcessDisappears() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, () =>
        {
            var report = Example(true);
            var remaining = report.Process with { Started = report.Process.Started + 1 };
            var processes = new[] { report.Process };
            int checks = 0;
            var window = WindowFor(LocalizationService.English, new(
                (_, _) => Task.FromResult(processes),
                (_, _, _, _) => { checks++; return Task.FromResult(report); },
                (_, _, _) => throw new InvalidOperationException()));
            try
            {
                var panel = Assert.IsType<RoutingReviewPanel>(window.RoutingContent.Content);
                Assert.Equal(1, checks);
                processes = [remaining];
                panel.Refresh();
                panel.Refresh();
                Assert.Equal(1, checks);
                Assert.Equal(-1, panel.Applications.SelectedIndex);
                Assert.Equal(Visibility.Collapsed, panel.Report.Visibility);
                Assert.Equal(LocalizationService.English["Routing_Choose"], panel.Status.Text);
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        }));

    [Fact]
    public async Task ClosedRoutingWindowsReleaseTheirDevicePickers()
    {
        List<WeakReference> windows = [];
        await SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, () =>
        {
            for (int i = 0; i < 4; i++)
            {
                var window = WindowFor(LocalizationService.English, new(
                    (_, _) => throw new InvalidOperationException(),
                    (_, output, _, _) => Task.FromResult(Example(output)),
                    (_, _, _) => throw new InvalidOperationException()), new AudioSessionItem("Discord", 55, false, false, processId: 42));
                try
                {
                    Layout(window, 524, 544);
                    windows.Add(new WeakReference(window));
                }
                finally { window.Close(); }
            }
            return Task.CompletedTask;
        }));
        for (int i = 0; i < 3; i++)
        {
            await SharedStaDispatcherHost.RunAsync(async () =>
                await System.Windows.Threading.Dispatcher.Yield(System.Windows.Threading.DispatcherPriority.ApplicationIdle));
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        Assert.DoesNotContain(windows, window => window.IsAlive);
    }

    [Fact]
    public Task DiagnosticsDiscardsLateChecksAndDisablesChangesOnPartialReads() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, async () =>
        {
            var old = new TaskCompletionSource<ApplicationRoutingCheck>(TaskCreationOptions.RunContinuationsAsynchronously);
            var input = Example(false) with { ScanComplete = false };
            var window = WindowFor(LocalizationService.English, new(
                (_, _) => Task.FromResult(new[] { Example(false).Process }),
                (_, output, _, _) => output ? old.Task : Task.FromResult(input),
                (_, _, _) => throw new InvalidOperationException()));
            try
            {
                var panel = Assert.IsType<RoutingReviewPanel>(window.RoutingContent.Content);
                panel.Direction.SelectedIndex = 1;
                old.SetResult(Example(true));
                await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                Assert.Equal(Visibility.Collapsed, panel.Actions.Visibility);
                Assert.Contains("USB Mic", panel.Active.Text);
                Assert.Equal(LocalizationService.English["Routing_Incomplete"], panel.Finding.Text);
                input = input with { ActiveIds = [] };
                panel.Refresh();
                Assert.Equal(Visibility.Collapsed, panel.Active.Visibility);
                Assert.Equal(LocalizationService.English["Routing_Incomplete"], panel.Finding.Text);
                input = input with { ScanComplete = true };
                panel.Refresh();
                Assert.Equal(Visibility.Visible, panel.Active.Visibility);
                Assert.Equal(LocalizationService.English["Routing_NoStream"], panel.Active.Text);
                window.History.IsChecked = true;
                Assert.Equal(Visibility.Collapsed, window.RoutingContent.Visibility);
            }
            finally { window.Close(); }
        }));

    [Fact]
    public Task ReturningDuringPendingWriteRefreshesTheReviewedProcessAndAvoidsDoubleApply() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Light, async () =>
        {
            int checks = 0, writes = 0;
            var pending = new TaskCompletionSource<ApplicationRoutingChange>(TaskCreationOptions.RunContinuationsAsynchronously);
            var window = WindowFor(LocalizationService.English, new(
                (_, _) => Task.FromResult(new[] { Example(true).Process }),
                (_, output, _, _) => { checks++; return Task.FromResult(Example(output)); },
                (_, _, _) => { writes++; return pending.Task; }));
            try
            {
                var panel = Assert.IsType<RoutingReviewPanel>(window.RoutingContent.Content);
                panel.UseCalls.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                panel.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                panel.Apply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, writes);
                window.Current.IsChecked = true;
                window.Routing.IsChecked = true;
                pending.SetResult(new(ProcessAudioRoutingResult.Applied, new(true, false, "b")));
                await window.Dispatcher.InvokeAsync(() => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                Assert.Equal(2, checks);
                Assert.True(panel.Report.IsEnabled);
                Assert.Equal(Visibility.Visible, panel.Report.Visibility);
                Assert.False(panel.Apply.IsEnabled);
            }
            finally { window.Close(); }
        }));

    [Theory]
    [InlineData("ms-teams", "Routing_Teams")]
    [InlineData("Teams", "Routing_Teams")]
    [InlineData("Discord", "Routing_Discord")]
    [InlineData("Zoom", "Routing_Zoom")]
    [InlineData("firefox", "Routing_Browser")]
    [InlineData("floorp", "Routing_Browser")]
    [InlineData("msedge", "Routing_Browser")]
    [InlineData("chrome", "Routing_Browser")]
    [InlineData("Other", "Routing_Generic")]
    public void GuidanceUsesExactProcessIdentityAndIsGenericWhenRedacted(string process, string key)
    {
        var report = Example(false, process);
        Assert.Equal(key, report.GuidanceKey());
        Assert.Equal("Routing_Generic", report.GuidanceKey(true));
    }

    [Fact]
    public void OnlyCompareKnownEndpointIdsAndNeverGuessTheCallStream()
    {
        var example = Example(true);
        Assert.Equal(RoutingFinding.OtherDefault, example.Compare(Role.Communications));
        Assert.Equal(RoutingFinding.Idle, (example with { ActiveIds = [] }).Compare(Role.Communications));
        Assert.Equal(RoutingFinding.Multiple, (example with { ActiveIds = ["a", "b"] }).Compare(Role.Communications));
        Assert.Equal(RoutingFinding.Different, (example with
        {
            Devices = [.. example.Devices, new() { Id = "c", Name = "Speakers" }],
            ActiveIds = ["c"],
        }).Compare(Role.Communications));
        var changed = example with { ActiveIds = ["missing"] };
        Assert.False(changed.CanChange);
        Assert.Equal(RoutingFinding.Incomplete, changed.Compare(Role.Console));
        example.Roles[2] = new(Role.Communications, "b", new(true, false, "old"));
        Assert.Equal(RoutingFinding.PreferenceUnavailable, example.Compare(Role.Communications));
        example.Roles[2] = new(Role.Communications, "b", default);
        Assert.False(example.CanChange);
        Assert.Equal(RoutingFinding.Incomplete, example.Compare(Role.Communications));
    }
}
