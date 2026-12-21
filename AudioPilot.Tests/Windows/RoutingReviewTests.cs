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
                    }), new AudioSessionItem("Discord", 55, false, false, processId: 42));
                try
                {
                    var content = (FrameworkElement)window.Content;
                    var panel = Assert.IsType<RoutingReviewPanel>(window.RoutingContent.Content);
                    Layout(window, 360, 400);
                    Assert.Equal(0, window.Scroller.ScrollableWidth);
                    AssertFieldsWithin(content, window.Scroller);
                    Assert.Equal(language["Routing_OtherDefault"], panel.Finding.Text);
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
            var window = WindowFor(LocalizationService.English, new(
                (_, _) => Task.FromResult(new[] { Example(false).Process }),
                (_, output, _, _) => output ? old.Task : Task.FromResult(Example(false) with { ScanComplete = false }),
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
