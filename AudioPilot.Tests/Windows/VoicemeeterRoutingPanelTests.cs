using System.Windows;
using System.Windows.Threading;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.Services.Audio;
using AudioPilot.ViewModels;
using NAudio.CoreAudioApi;
using static AudioPilot.Tests.Helpers.WpfWindowLayout;

namespace AudioPilot.Tests.Windows;

[Collection("WpfApplicationIsolation")]
public sealed class VoicemeeterRoutingPanelTests
{
    private static AudioStateWindow WindowFor(LocalizationService language,
        Func<CancellationToken, Task<VoicemeeterReport>> inspect)
    {
        var output = VoicemeeterFixtures.Windows(true);
        var app = output.Applications[0];
        var report = new ApplicationRoutingCheck(app.Process, true, output.Devices,
            [new(Role.Console, "v", new(true, false, null)), new(Role.Multimedia, "v", new(true, false, null)),
             new(Role.Communications, "aux", new(true, false, null))], ["v"], true)
        { Sessions = app.Sessions };
        return new(language, () => new(false, false, false, false, []), () => [], _ => "",
            _ => Task.FromResult(AudioUndoResult.Incomplete), new AudioSessionItem("Master", 50, true, false),
            false, null, _ => "", new((_, _) => Task.FromResult<RoutingProcess[]>([app.Process]),
                (_, _, _, _) => Task.FromResult(report), (_, _, _) => throw new InvalidOperationException(),
                (outgoing, _) => Task.FromResult(VoicemeeterFixtures.Windows(outgoing)), (_, ct) => inspect(ct)), true);
    }

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task ReadOnlyInspectionIsOnDemandAndFitsAllCatalogs(AppTheme theme) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(theme, () =>
        {
            foreach (var option in LocalizationService.Languages.Where(l => l.Code != "System"))
            {
                var language = new LocalizationService(option.Code);
                int reads = 0;
                var result = VoicemeeterFixtures.Inspect();
                var window = WindowFor(language, _ => { reads++; return Task.FromResult(result); });
                try
                {
                    var panel = Assert.IsType<RoutingReviewPanel>(window.RoutingContent.Content);
                    var vm = Assert.IsType<VoicemeeterRoutingPanel>(panel.DeviceMixer.Content);
                    Assert.False(vm.Details.IsExpanded);
                    Assert.Equal(0, reads);
                    vm.Details.IsExpanded = true;
                    Assert.Equal(1, reads);
                    Assert.Equal(language["Routing_VmShared"], vm.Notice.Text);
                    Assert.Equal(3, vm.Ports.Items.Count);
                    void CheckLayout(string scenario)
                    {
                        Layout(window, 360, 400);
                        Assert.Equal(0, window.Scroller.ScrollableWidth);
                        AssertFieldsWithin(panel, window.Scroller);
                        Layout(window, 540, scenario == "app" ? 856 : 780);
                        Assert.Equal(0, window.Scroller.ScrollableWidth);
                        AssertFieldsWithin(panel, window.Scroller);
                        WpfVisualAssertions.NoBindingErrors(panel);
                        Assert.Equal(language["Routing_VmTitle"], Assert.IsType<System.Windows.Controls.TextBlock>(vm.Details.Header).Text);
                        Capture((FrameworkElement)window.Content, $"vm-{scenario}-{theme}-{option.Code}.png", "AUDIOPILOT_VM_SHOTS");
                    }
                    CheckLayout("shared");
                    vm.Ports.SelectedIndex = 2;
                    Assert.Contains("VAIO3", vm.Notice.Text);
                    Assert.Empty(vm.Sources.Items);
                    CheckLayout("edition");
                    panel.IncludeIdle.IsChecked = true;
                    Assert.Equal(1, reads);
                    panel.Direction.SelectedIndex = 1;
                    Assert.Equal(2, reads);
                    Assert.Equal(2, vm.Sources.Items.Count);
                    Assert.Contains("B1", vm.Heading.Text);
                    CheckLayout("sources");
                    panel.Direction.SelectedIndex = 0;
                    panel.ByApp.IsChecked = true;
                    Assert.Same(vm, panel.AppMixer.Content);
                    Assert.Null(panel.DeviceMixer.Content);
                    Assert.Equal(Visibility.Collapsed, vm.Ports.Visibility);
                    Assert.Contains("B1", vm.Heading.Text);
                    CheckLayout("app");
                    result = result with { Matrix = result.Matrix! with { A1SampleRateHz = 0 } };
                    panel.Refresh();
                    Assert.Contains(language["Routing_VmNoClock"], vm.Notice.Text);
                    CheckLayout("startup");
                    result = result with { Matrix = result.Matrix! with { A1SampleRateHz = 48000 } };
                    panel.Refresh();
                    Assert.Equal(language["Routing_VmShared"], vm.Notice.Text);
                    var matrix = VoicemeeterFixtures.Banana;
                    matrix.Buses[3] = matrix.Buses[3] with { Normal = false, Composite = true };
                    matrix.Strips[0] = matrix.Strips[0] with { Solo = true };
                    matrix.Strips[3] = matrix.Strips[3] with { Muted = true, Sends = ["A1"] };
                    result = VoicemeeterInspection.Compose(matrix, VoicemeeterFixtures.Endpoints, VoicemeeterFixtures.Windows(true));
                    panel.Refresh();
                    Assert.DoesNotContain("B1", vm.Heading.Text);
                    Assert.Contains(language["Routing_VmComposite"], vm.Notice.Text);
                    CheckLayout("controls");
                    var texts = WpfVisualTree.Descendants(vm.Sources).OfType<System.Windows.Controls.TextBlock>();
                    Assert.Contains(texts, t => t.Text.Contains(language["Routing_VmMuted"], StringComparison.Ordinal)
                        && t.Text.Contains(language["Routing_VmOtherSolo"], StringComparison.Ordinal));
                    result = VoicemeeterInspection.Compose(matrix, VoicemeeterFixtures.Endpoints, null);
                    panel.Refresh();
                    Assert.Equal(language["Routing_Incomplete"], vm.Status.Text);
                    Assert.Empty(vm.Sources.Items);
                    Assert.Empty(vm.Ports.Items);
                    Assert.Equal(Visibility.Collapsed, vm.Heading.Visibility);
                    result = VoicemeeterFixtures.Inspect();
                    panel.Refresh();
                    Assert.Single(vm.Sources.Items);
                    vm.Details.IsExpanded = false;
                    Assert.Empty(vm.Sources.Items);
                    Assert.Empty(vm.Ports.Items);
                }
                finally { window.Close(); }
            }
            return Task.CompletedTask;
        }));

    [Fact]
    public Task LateSnapshotsCannotOverwriteAnotherSelectionOrSurviveClose() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, async () =>
        {
            TaskCompletionSource<VoicemeeterReport> delayed = new(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken pending = default;
            int calls = 0;
            var window = WindowFor(LocalizationService.English, ct =>
            {
                if (++calls == 2) return Task.FromResult(new VoicemeeterReport(VoicemeeterStatus.Closed, null, [], false));
                pending = ct;
                return delayed.Task;
            });
            try
            {
                var panel = Assert.IsType<RoutingReviewPanel>(window.RoutingContent.Content);
                var vm = Assert.IsType<VoicemeeterRoutingPanel>(panel.DeviceMixer.Content);
                vm.Details.IsExpanded = true;
                panel.Direction.SelectedIndex = 1;
                Assert.True(pending.IsCancellationRequested);
                delayed.SetResult(VoicemeeterFixtures.Inspect());
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
                Assert.Equal(LocalizationService.English["Routing_VmClosed"], vm.Status.Text);
                Assert.Empty(vm.Ports.Items);
                Assert.Equal(Visibility.Visible, panel.DeviceReport.Visibility);
                delayed = new(TaskCreationOptions.RunContinuationsAsynchronously);
                panel.Refresh();
                Assert.False(pending.IsCancellationRequested);
                panel.Stop();
                Assert.True(pending.IsCancellationRequested);
                delayed.SetResult(VoicemeeterFixtures.Inspect());
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.ContextIdle);
                Assert.Null(panel.DeviceMixer.Content);
                Assert.Empty(vm.Sources.Items);
            }
            finally { window.Close(); }
        }));
}
