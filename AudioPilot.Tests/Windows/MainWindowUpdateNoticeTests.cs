using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Media;
using System.Windows.Threading;
using AudioPilot.Behaviors;
using AudioPilot.Coordinators;
using AudioPilot.Localization;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Updates;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Windows;

[Collection("WpfApplicationIsolation")]
public sealed class MainWindowUpdateNoticeTests
{
    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task PackageSettingsExplainUpdateOwnershipWithoutOfferingStandaloneControls(AppTheme theme) =>
        SharedStaDispatcherHost.RunAsync(() => WpfWindowLayout.WithResources(theme, () =>
        {
            using var scope = new TestScopedDirectory(nameof(MainWindowUpdateNoticeTests));
            try
            {
                AppDataPaths.PackageOverride = ("AudioPilot.Test_x", scope.Root);
                var panel = new AudioPilot.Views.SettingsSystemPanel();
                panel.Measure(new Size(400, double.PositiveInfinity));
                panel.Arrange(new Rect(panel.DesiredSize));
                Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
                Assert.Equal(Visibility.Collapsed, panel.ScheduledStartupOption.Visibility);
                Assert.Equal(Visibility.Collapsed, Assert.IsType<Grid>(panel.CheckNowButton.Parent).Visibility);
                Assert.Equal(Visibility.Collapsed, Assert.IsType<WrapPanel>(panel.UpdateNotice.Parent).Visibility);
                Assert.Contains(WpfVisualTree.Descendants(panel).OfType<TextBlock>(),
                    text => text.Text == LocalizationService.Default["Update_PackageManaged"] && text.ActualHeight > 0);
                return Task.CompletedTask;
            }
            finally { AppDataPaths.PackageOverride = null; }
        }));

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public void DeferredSettings_KeepsManualChecksAndKnownReleaseVisibleWhenAutomaticChecksAreDisabled(AppTheme theme)
    {
        TestExecutionGuards.EnsureSharedWpfApplication();
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            Application application = Application.Current;
            ResourceDictionary originalResources = application.Resources;
            Window? originalMainWindow = application.MainWindow;
            ResourceDictionary resources = new()
            {
                ["BoolToVisibilityConverter"] = new BooleanToVisibilityConverter(),
                ["InverseBoolToVisibilityConverter"] = new InverseBooleanToVisibilityConverter(),
                ["CycleDeviceListBoxItemStyle"] = new Style(typeof(ListBoxItem)),
            };
            resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri($"/AudioPilot;component/Themes/{theme}Theme.xaml", UriKind.Relative),
            });
            TestMenuResources.AddIcons(resources);

            using var workspace = new TestSettingsWorkspace(nameof(MainWindowUpdateNoticeTests));
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher);
            harness.SetCachedSettings(new Settings { App = new() { Theme = theme } });
            var version = new Version(typeof(MainWindow).Assembly.GetName().Version!.Major + 1, 0, 0);
            var release = new PublishedRelease(version, new Uri($"https://github.com/Haanuwaa/AudioPilot/releases/tag/v{version}"));
            TestPrivateAccess.SetField(harness.ViewModel.Updates, "_latest", release);
            harness.ViewModel.Updates.SetEnabled(true);
            MainWindow? window = null;
            try
            {
                application.Resources = resources;
                window = new MainWindow(new MainWindowDependencies(harness.ViewModel,
                    new MainWindowVisibilityCoordinator(Logger.Instance), static () => Task.CompletedTask));
                var tabs = (TabControl)window.FindName("DeviceTabControl");
                var settingsTab = (TabItem)tabs.Items[3];
                Assert.Null(settingsTab.Content);
                tabs.SelectedIndex = 3;
                Assert.Null(DeferredTabContentBehavior.GetTemplate(settingsTab));
                var content = Assert.IsType<AudioPilot.Views.SettingsPage>(settingsTab.Content);
                content.EnsureComplete();
                content.Measure(new Size(400, double.PositiveInfinity));
                content.Arrange(new Rect(content.DesiredSize));
                Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);

                var updateText = Assert.Single(WpfVisualTree.Descendants(content).OfType<TextBlock>(), block => block.Name == "UpdateNotice");
                Hyperlink updateLink = Assert.Single(updateText.Inlines.OfType<Hyperlink>());
                Assert.True(harness.ViewModel.Updates.IsUpdateAvailable);
                Assert.Equal(Visibility.Visible, updateText.Visibility);
                Assert.True(updateLink.Focusable);
                Assert.Contains(version.ToString(), new TextRange(updateLink.ContentStart, updateLink.ContentEnd).Text);
                Assert.Equal(release.Url, updateLink.NavigateUri);
                Assert.Equal(harness.ViewModel.Updates.ReleaseLinkText, new HyperlinkAutomationPeer(updateLink).GetName());
                Assert.Equal(((SolidColorBrush)window.FindResource("DialogSuccessBrush")).Color, ((SolidColorBrush)updateLink.Foreground).Color);

                Button checkNow = Assert.Single(WpfVisualTree.Descendants(content).OfType<Button>(), button => button.Name == "CheckNowButton");
                TextBlock checkStatus = Assert.Single(WpfVisualTree.Descendants(content).OfType<TextBlock>(), block => block.Name == "UpdateCheckStatus");
                var checkRow = Assert.IsType<Grid>(checkNow.Parent);
                Assert.Same(harness.ViewModel.Updates.CheckNowCommand, checkNow.Command);
                Assert.Equal(harness.ViewModel.Updates.CheckStatus, checkStatus.Text);
                Assert.Equal(harness.ViewModel.Localization.Speech.Format(harness.ViewModel.Updates.CheckStatusLabel),
                    UIElementAutomationPeer.CreatePeerForElement(checkStatus)!.GetName());
                Assert.Equal(Visibility.Visible, checkRow.Visibility);

                harness.ViewModel.Updates.SetEnabled(false);
                Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
                Assert.Equal(Visibility.Visible, updateText.Visibility);
                Assert.True(updateLink.Focusable);
                Assert.Equal(Visibility.Visible, checkRow.Visibility);
            }
            finally
            {
                if (window != null)
                {
                    window.AllowCloseForRuntimeShutdown();
                    window.Close();
                }
                application.Resources = originalResources;
                application.MainWindow = originalMainWindow;
            }
        });
    }
}
