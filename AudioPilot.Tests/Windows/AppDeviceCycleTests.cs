using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Threading;
using AudioPilot.Behaviors;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.Tests.Helpers;
using AudioPilot.ViewModels;
using Microsoft.Xaml.Behaviors;

namespace AudioPilot.Tests.Windows;

[Collection("WpfApplicationIsolation")]
public sealed class AppDeviceCycleTests
{
    private const string Target = @"C:\Music\Player.exe";

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task GuidedCycleSupportsThemesAndLanguages(AppTheme theme) =>
        SharedStaDispatcherHost.RunAsync(() => WpfWindowLayout.WithResources(theme, () =>
        {
            foreach (var language in LocalizationService.Languages.Where(o => o.Code != "System"))
            {
                var locale = new LocalizationService(language.Code);
                var settings = new Settings();
                settings.Hotkeys.App.ShowAudioStatus = "Ctrl+Alt+Q";
                var window = new AppDeviceCycleWindow(locale, Target, true,
                [
                    new() { Id = "a", Name = "Studio speakers" },
                    new() { Id = "b", Name = "Headphones (USB Audio)", StableId = "stable" },
                    new() { Id = "c", Name = "HDMI monitor" },
                ], settings);
                try
                {
                    var root = (FrameworkElement)window.Content;
                    window.Shortcut.LoadFromString("Ctrl+Alt+Q");
                    window.Choices[0].Selected = window.Choices[1].Selected = true;
                    Assert.Empty(window.CreateDrafts());
                    Assert.Equal(Visibility.Visible, window.Conflict.Visibility);
                    window.Shortcut.LoadFromString("Ctrl+Alt+R");
                    WpfWindowLayout.Layout(window, 514, 461);
                    var row = window.Choices[1];
                    var group = UIElementAutomationPeer.CreatePeerForElement(window.Rows)!;
                    Assert.Equal(AutomationControlType.Group, group.GetAutomationControlType());
                    Assert.Equal(window.Direction.Text, group.GetName());
                    Assert.Equal(window.Choices.Select(choice => choice.Label),
                        group.GetChildren().OfType<CheckBoxAutomationPeer>().Select(peer => peer.GetName()));
                    var addPeer = UIElementAutomationPeer.CreatePeerForElement(window.Add)!;
                    Assert.DoesNotContain('\r', addPeer.GetAccessKey());
                    Assert.Equal("Enter", addPeer.GetAcceleratorKey());
                    var actions = WpfVisualTree.Descendants(window.Rows).OfType<Button>().Where(b => b.DataContext == row).ToArray();
                    Assert.Equal([locale.FormatKey("AppCycle_MoveUp", row.Label), locale.FormatKey("AppCycle_MoveDown", row.Label)],
                        actions.Select(AutomationProperties.GetName));
                    Assert.Equal([locale["Ui_MoveUpText"], locale["Ui_MoveDownText"]], actions.Select(button =>
                        Assert.Single(Interaction.GetBehaviors(button).OfType<HoverInfoPopupBehavior>()).Text));
                    Assert.All(actions, button => Assert.Empty(UIElementAutomationPeer.CreatePeerForElement(button)!.GetHelpText()));
                    actions[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    WpfWindowLayout.Layout(window, 514, 461);
                    Assert.True(window.Add.IsEnabled);
                    var checks = WpfVisualTree.Descendants(window.Rows).OfType<CheckBox>().ToList();
                    Assert.Same(row, checks[0].DataContext);
                    Assert.Equal(window.Choices.Select(choice => choice.Label),
                        group.GetChildren().OfType<CheckBoxAutomationPeer>().Select(peer => peer.GetName()));
                    Assert.Equal([1, 2, 3], checks.Select(AutomationProperties.GetPositionInSet));
                    Assert.All(checks, box =>
                    {
                        Assert.Equal(checks.Count, AutomationProperties.GetSizeOfSet(box));
                        Assert.Same(root.FindResource(typeof(CheckBox)), box.Style);
                    });
                    WpfVisualAssertions.NoBindingErrors(root);
                    WpfWindowLayout.Capture(root, $"cycle-{theme}-{language.Code}.png", "AUDIOPILOT_FEATURE_SHOTS");
                    var drafts = window.CreateDrafts();
                    Assert.Equal(["b", "a"], drafts.Select(r => r.OutputDeviceId));
                    Assert.Equal("stable", drafts[0].OutputDeviceStableId);
                    Assert.True(AppDeviceCycle.IsRouteGroup(drafts));
                    Assert.Single(RoutineHotkeyGroups.Representatives(drafts));
                    Assert.All(drafts, draft => Assert.Equal(Target, draft.TargetAppPath, ignoreCase: true));
                    Assert.False(AppViewModel.ValidateSettingsForCommit(new Settings { Routines = new() { Items = [.. drafts] } }).HasBlockingIssues);
                    Assert.Empty(settings.Routines.Items);
                    WpfWindowLayout.Layout(window, 366, 322);
                    WpfWindowLayout.AssertFieldsWithin(window.Body, window.Scroller);
                    window.Choices[1].Selected = false;
                    Assert.False(window.Add.IsEnabled);
                    Assert.Empty(window.CreateDrafts());
                }
                finally { window.Close(); }
            }
            return Task.CompletedTask;
        }));

    [Fact]
    public async Task CachedRowsAndShortcutDoNotRetainClosedCycleEditor()
    {
        WeakReference? closed = null;
        List<object> cached = [];
        await SharedStaDispatcherHost.RunAsync(() => WpfWindowLayout.WithResources(AppTheme.Dark, () =>
        {
            var window = new AppDeviceCycleWindow(LocalizationService.English, Target, true,
                [new() { Id = "a", Name = "Speakers" }, new() { Id = "b", Name = "Headphones" }], new Settings());
            try
            {
                WpfWindowLayout.Layout(window, 514, 461);
                cached.Add(window.Rows.ItemsSource);
                cached.Add(window.Shortcut);
                closed = new WeakReference(window);
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        }));
        for (int i = 0; i < 3; i++)
        {
            await SharedStaDispatcherHost.RunAsync(async () => await Dispatcher.Yield(DispatcherPriority.ApplicationIdle));
            GC.Collect();
            GC.WaitForPendingFinalizers();
        }
        Assert.NotNull(closed);
        Assert.False(closed.IsAlive);
        GC.KeepAlive(cached);
    }

    [Fact]
    public Task InputCycleKeepsDistinctEndpointIdsAndAvoidsExistingGroupNames() =>
        SharedStaDispatcherHost.RunAsync(() => WpfWindowLayout.WithResources(AppTheme.Dark, () =>
        {
            var settings = new Settings();
            var window = new AppDeviceCycleWindow(LocalizationService.English, Target, false,
            [
                new() { Id = "a", Name = "USB mic" },
                new() { Id = "b", Name = "USB mic", StableId = "alternate" },
                new() { Id = "A", Name = "duplicate" },
            ], settings);
            try
            {
                WpfWindowLayout.Layout(window, 514, 461);
                Assert.Equal(2, window.Choices.Count);
                Assert.NotEqual(window.Choices[0].Label, window.Choices[1].Label);
                foreach (var choice in window.Choices) choice.Selected = true;
                Assert.Empty(window.CreateDrafts());
                window.Shortcut.LoadFromString("Ctrl+Alt+R");
                var drafts = window.CreateDrafts();
                Assert.Equal(["a", "b"], drafts.Select(r => r.InputDeviceId));
                Assert.Equal("alternate", drafts[1].InputDeviceStableId);
                Assert.All(drafts, draft => Assert.False(draft.HasOutputTarget));
                settings.Routines.Items.AddRange(drafts);
                window.Shortcut.LoadFromString("Ctrl+Alt+T");
                Assert.NotEqual(drafts[0].HotkeyCycleGroup, window.CreateDrafts()[0].HotkeyCycleGroup);
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        }));
}
