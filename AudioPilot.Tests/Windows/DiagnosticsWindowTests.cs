using System.ComponentModel;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AudioPilot.Constants;
using AudioPilot.Localization;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Diagnostics;
using AudioPilot.Services.Routines;
using AudioPilot.Tests.Helpers;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests;

[Collection("WpfApplicationIsolation")]
public sealed partial class DiagnosticsWindowTests
{
    [Fact]
    public Task LanguageChangeKeepsSnapshotAndPendingExport() => SharedStaDispatcherHost.RunAsync(async () =>
    {
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        ResourceDictionary previous = app.Resources;
        app.Resources = CreateResources(AppTheme.Dark);
        var language = new LocalizationService("en");
        int reads = 0;
        var complete = new TaskCompletionSource<DiagnosticBundleSaveResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var window = new DiagnosticsWindow(() =>
        {
            reads++;
            return new(new(DateTimeOffset.UtcNow, "gui", "inactive", null, null, null, 0,
                Logging: new("None", true, 0, null, null, null)), "No history",
                Routines: [new(1, "private", RoutineReviewState.Capture(new() { HotkeyWarningKind = HotkeyWarningKind.ExternalConflict })),
                    new(2, "skipped", RoutineActivity.LastSkipped)]);
        }, _ => complete.Task, TestContext.Current.CancellationToken, chooseExportPath: () => "unused.zip", localization: language);
        try
        {
            var guidance = window.GuidanceDetails;
            var export = (Button)window.FindName("ExportButton");
            export.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            language.SetLanguage("es");
            await window.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle);
            Assert.Equal("Diagnóstico de AudioPilot", window.Title);
            Assert.Equal("Atajo (1)", AppMessages.Translate("Shortcut (1)", language));
            Assert.Equal("Atajo de rutina (10001)", AppMessages.Translate("Routine shortcut (10001)", language));
            Assert.Equal("Qué revisar (1)", window.GuidanceHeader.Text);
            Assert.Equal("Resumen (1)", window.OverviewTab.Content);
            Assert.Equal("Automatización (1)", window.AutomationTab.Content);
            Assert.Equal("Actividad", window.ActivityTab.Content);
            Assert.Equal("Sistema", window.SystemTab.Content);
            var warning = Assert.IsType<DiagnosticsRoutine>(window.RoutineActivityList.Items[0]);
            Assert.Equal(language["Diag_RoutineShortcutWarning"], warning.Description(language));
            Assert.Equal(Visibility.Visible, guidance.Visibility);
            Assert.False(export.IsEnabled);
            Assert.Contains("Guardando paquete de diagnóstico", ((TextBlock)window.FindName("Status")).Text, StringComparison.Ordinal);
            Assert.Equal(1, reads);
            complete.SetResult(new(true));
            await window.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle);
        }
        finally { complete.TrySetResult(new(false)); window.Close(); app.Resources = previous; }
    });

    private static readonly int[] ActivityWidths = [664, 464, 720];
    private static readonly string[] InvalidPauseDurations = ["", "0", "1441", "-1", "1.5", "99999999", "later"];
    private static readonly string[] ValidPauseDurations = ["1", "45", "1440", " 90 "];
    private static readonly string[] DiagnosticActionButtons = ["CopyDiagnosticsButton", "RefreshButton", "ExportButton"];

    [Fact]
    public Task FolderLabelsStayLocalizedAfterRefreshAndLiveLanguageChanges() => SharedStaDispatcherHost.RunAsync(async () =>
    {
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        ResourceDictionary previous = app.Resources;
        app.Resources = CreateResources(AppTheme.Dark);
        var language = new LocalizationService("en");
        string settingsPath = Path.Combine(Path.GetTempPath(), "AudioPilot-settings");
        string logPath = settingsPath;
        var window = new DiagnosticsWindow(() => new(new(DateTimeOffset.UtcNow, "gui", "inactive", null, null, null, 0), ""),
            _ => Task.FromResult(default(DiagnosticBundleSaveResult)), TestContext.Current.CancellationToken,
            folderActions: new(() => (settingsPath, logPath), _ => { }), localization: language);
        try
        {
            var settings = (Button)window.FindName("SettingsFolderButton");
            var logs = (Button)window.FindName("LogsFolderButton");
            Assert.Equal("Open data folder", settings.Content);
            Assert.Equal(Visibility.Collapsed, logs.Visibility);
            language.SetLanguage("es");
            await window.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle);
            Assert.Equal("Abrir carpeta de datos", settings.Content);

            logPath += "-logs";
            ((Button)window.FindName("RefreshButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal("Abrir carpeta de configuración", settings.Content);
            Assert.Equal(Visibility.Visible, logs.Visibility);
            Assert.Equal(language["Ui_OpenLogsFolder"], logs.Content);
            language.SetLanguage("en");
            await window.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle);
            Assert.Equal("Open settings folder", settings.Content);
            Assert.Equal("Open logs folder", logs.Content);
        }
        finally { window.Close(); app.Resources = previous; }
    });

    [Theory]
    [InlineData(AppTheme.Dark, "en")]
    [InlineData(AppTheme.Light, "es")]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Dark, "es")]
    public Task RoutineHealthAndFilterUseTheSameSnapshotAndReviewById(AppTheme theme, string language) => SharedStaDispatcherHost.RunAsync(() =>
    {
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        ResourceDictionary previous = app.Resources;
        app.Resources = CreateResources(theme);
        var loc = new LocalizationService(language);
        int reads = 0;
        DiagnosticReviewTarget? target = null;
        string copied = string.Empty;
        var routine = new DiagnosticsRoutine(3, "private-id", RoutineActivity.Temporary | RoutineActivity.Conflict | RoutineActivity.Waiting);
        var session = new RoutineLifetimeService().Register(new AudioRoutine
        {
            Id = routine.Id,
            Name = "Private movie",
            TriggerKind = RoutineTriggerKind.Application,
            RestorePreviousAudioOnDeactivate = true,
        }, 42, null, cancellationToken: TestContext.Current.CancellationToken);
        var release = AppViewModel.CreateRoutineReleaseEntry(session, true, new RoutineRestoreReport { Changed = 1 });
        Assert.Equal(loc["History_Changed"], RoutineHistoryText.Describe(release, loc));
        Assert.Equal("1", release.Details!["changedSinceApply"]);
        var end = DiagnosticsOperation.FromEntry(release);
        Assert.Equal(RoutineIndicator.Skipped, end.Indicator);
        Assert.Equal(RoutineIndicator.Warning, routine.Indicator);
        Assert.Equal(RoutineIndicator.Failed, (routine with { State = routine.State | RoutineActivity.LastFailed }).Indicator);
        Assert.Equal(RoutineIndicator.Waiting, (routine with { State = routine.State & ~RoutineActivity.Conflict }).Indicator);
        Assert.Equal(loc["History_Changed"], end.ContextPresentation(loc));
        Assert.DoesNotContain(routine.Id, end.Details);
        Assert.DoesNotContain("Private movie", end.Details);
        Assert.Contains(loc["Diag_RoutineTemporary"], routine.Description(loc));
        Assert.Contains(loc["Routine_ConflictDetected"], routine.Description(loc));
        Assert.Contains(loc["Message_WaitingForAppAudio"], routine.Description(loc));
        var window = new DiagnosticsWindow(() =>
        {
            reads++;
            return new(new(DateTimeOffset.UtcNow, "gui", "inactive", null, null, null, 0), "History",
                Operations: [end, DiagnosticsOperation.FromEntry(new("other", DateTimeOffset.UtcNow, ExecutionHistoryKind.Switch, "picker", "switch", true, false))],
                Routines: [routine]);
        }, _ => Task.FromResult(new DiagnosticBundleSaveResult(true)), TestContext.Current.CancellationToken,
            copyText: value => copied = value, reviewSetting: value => target = value, localization: loc);
        try
        {
            window.ActivityTab.IsChecked = true;
            window.HistoryFilter.SelectedIndex = 3;
            Assert.True(Assert.IsType<DiagnosticsOperation>(Assert.Single(window.OperationsList.Items)).IsDeviceSwitch);
            window.HistoryFilter.SelectedIndex = 4;
            Assert.Empty(window.OperationsList.Items);
            Assert.False(window.CopyOperationButton.IsEnabled);
            window.HistoryFilter.SelectedIndex = 2;
            window.ActivitySearch.Text = routine.Id;
            Assert.Empty(window.OperationsList.Items);
            window.ActivitySearch.Text = loc["History_Changed"];
            Assert.Equal(Visibility.Visible, window.ReviewOperation.Visibility);
            Assert.Equal(end.Details, window.Report.Text);
            Assert.Equal(Visibility.Visible, window.OperationDetails.Visibility);
            Assert.Same(end, Assert.Single(((ListBox)window.FindName("OperationsList")).Items.Cast<DiagnosticsOperation>()));
            var content = (FrameworkElement)window.Content;
            foreach (int width in ActivityWidths)
            {
                content.Measure(new Size(width, 441));
                content.Arrange(new Rect(0, 0, width, 441));
                content.UpdateLayout();
                Assert.Equal(width < 600 ? 1 : 0, Grid.GetRow(window.OperationDetails));
                Assert.True(window.OperationDetails.ActualHeight > 60);
                Assert.True(window.OperationsList.ActualWidth > 200);
                Assert.True(window.ActivitySearch.ActualWidth > 70);
                Assert.Equal(0, window.DiagnosticsViewport.ScrollableHeight);
                WpfVisualAssertions.NoBindingErrors(content);
            }
            content.Measure(new Size(464, 273));
            content.Arrange(new Rect(0, 0, 464, 273));
            content.UpdateLayout();
            Assert.True(window.DiagnosticsViewport.ScrollableHeight > 0);
            Assert.True(window.OperationsList.ActualHeight > 50);
            Assert.True(window.OperationDetails.ActualHeight > 50);
            window.OverviewTab.IsChecked = true;
            content.UpdateLayout();
            // Synthetic key events must not inherit a modifier being held on the developer's desktop.
            var next = new KeyEventArgs(Keyboard.PrimaryDevice, new TestKeyboardSource(), 0, Key.Right)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent, Source = window.OverviewTab };
            window.HandleNavigationKey(next, ModifierKeys.None);
            Assert.True(next.Handled);
            Assert.True(window.ActivityTab.IsChecked);
            var cycle = new KeyEventArgs(Keyboard.PrimaryDevice, new TestKeyboardSource(), 0, Key.Tab)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent, Source = window.ActivityTab };
            window.HandleNavigationKey(cycle, ModifierKeys.Control | ModifierKeys.Shift);
            Assert.True(cycle.Handled);
            Assert.True(window.OverviewTab.IsChecked);
            window.OverviewTab.IsChecked = true;
            content.UpdateLayout();
            var link = Assert.Single(WpfVisualTree.Descendants(window.HealthRows).OfType<Button>(),
                b => b.DataContext is DiagnosticsWindow.HealthRow r && r.Destination == DiagnosticsWindow.HealthTarget.Routines);
            // Immutable snapshots must not subscribe through WPF's property descriptor cache.
            Assert.Equal(System.Windows.Data.BindingMode.OneTime,
                link.GetBindingExpression(System.Windows.Automation.AutomationProperties.NameProperty)!.ParentBinding.Mode);
            link.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.True(window.AutomationTab.IsChecked);
            Assert.Equal(loc.FormatKey("Diag_SectionCount", loc["Diag_Automation"], 1), window.AutomationTab.Content);
            Assert.Equal(Visibility.Visible, window.AutomationScrollViewer.Visibility);
            ApplicationCommands.Find.Execute(null, window);
            Assert.Equal(Visibility.Visible, window.FindBar.Visibility);
            window.SectionSearch.Text = loc["Diag_RoutineActivity"];
            Assert.NotEqual(loc["Settings_FindNoMatches"], window.FindStatus.Text);
            window.SectionSearch.Text = loc["Message_WaitingForAppAudio"];
            Assert.Equal(loc.FormatKey("Settings_FindPosition", 1, 1), window.FindStatus.Text);
            var f3 = new KeyEventArgs(Keyboard.PrimaryDevice, new TestKeyboardSource(), 0, Key.F3)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent, Source = window.SectionSearch };
            window.HandleNavigationKey(f3, ModifierKeys.None);
            Assert.True(f3.Handled);
            window.SectionSearch.Text = routine.Id;
            Assert.Equal(loc["Settings_FindNoMatches"], window.FindStatus.Text);
            window.SystemTab.IsChecked = true;
            Assert.Equal(Visibility.Collapsed, window.FindBar.Visibility);
            window.ActivityTab.IsChecked = true;
            Assert.Equal(loc["History_Changed"], window.ActivitySearch.Text);
            window.AutomationTab.IsChecked = true;
            content.Measure(new Size(640, 540)); content.Arrange(new Rect(0, 0, 640, 540)); content.UpdateLayout();
            ((Button)window.FindName("CopyDiagnosticsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Contains(routine.Description(loc), copied);
            Assert.DoesNotContain(routine.Id, copied);
            Assert.DoesNotContain("Private movie", copied);
            var list = (ListBox)window.FindName("RoutineActivityList");
            var item = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(0));
            Assert.Equal(routine.Title(loc), System.Windows.Automation.AutomationProperties.GetName(item));
            var button = Assert.Single(WpfVisualTree.Descendants(list).OfType<Button>(), b => b.DataContext is DiagnosticsRoutine);
            WpfVisualAssertions.NoBindingErrors(content);
            if (theme == AppTheme.Light)
            {
                window.ActivityTab.IsChecked = true;
                window.ReviewOperation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            }
            else button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(new DiagnosticReviewTarget(2, RoutineId: routine.Id), target);
            Assert.Equal(1, reads);
        }
        finally { window.Close(); app.Resources = previous; }
        return Task.CompletedTask;
    });

    [Fact]
    public void ActivityLinksOnlyTargetExistingRoutinesAndSuppressDuplicateReviewActions()
    {
        var entry = new ExecutionHistoryEntry("issue", DateTimeOffset.UtcNow, ExecutionHistoryKind.Routine,
            "hotkey", "routine-run", false, false, RoutineId: "private-id", RoutineName: "Secret name");
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "PRIVATE-ID" };
        var current = DiagnosticsOperation.FromEntry(entry, ids);
        Assert.Equal(entry.RoutineId, current.RoutineId);
        Assert.NotNull(current.Advice);
        Assert.False(current.Advice.CanReview);
        Assert.DoesNotContain("private-id", current.Details);
        Assert.DoesNotContain("Secret name", current.Details);
        ids.Clear();
        var removed = DiagnosticsOperation.FromEntry(entry, ids);
        Assert.Null(removed.RoutineId);
        Assert.Equal(new DiagnosticReviewTarget(2), removed.Advice?.Target);
    }

    [Fact]
    public Task ReviewAdviceUsesTheCapturedSnapshot_AndIgnoresClicksAfterClose() => SharedStaDispatcherHost.RunAsync(() =>
    {
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        ResourceDictionary previous = app.Resources;
        app.Resources = CreateResources(AppTheme.Dark);
        int reads = 0, reviews = 0;
        DiagnosticReviewTarget? target = null;
        var window = new DiagnosticsWindow(() =>
        {
            reads++;
            return new(new(DateTimeOffset.UtcNow, "gui", "inactive", null, null, null, 0,
                Logging: new("None", true, 0, null, null, null)), "No history");
        }, _ => Task.FromResult(new DiagnosticBundleSaveResult(true)), TestContext.Current.CancellationToken,
            reviewSetting: value => { reviews++; target = value; });
        try
        {
            var guidance = window.GuidanceDetails;
            Assert.Equal("What to check (1)", window.GuidanceHeader.Text);
            Assert.Equal(Visibility.Visible, guidance.Visibility);
            var content = (FrameworkElement)window.Content;
            content.Measure(new Size(640, 540)); content.Arrange(new Rect(0, 0, 640, 540)); content.UpdateLayout();
            var rows = (ItemsControl)window.FindName("AdviceRows");
            var presenter = Assert.IsType<ContentPresenter>(rows.ItemContainerGenerator.ContainerFromIndex(0));
            var button = (Button)presenter.ContentTemplate.FindName("ReviewAdviceButton", presenter);
            Assert.Equal(Visibility.Visible, button.Visibility);
            WpfVisualAssertions.NoBindingErrors(content);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(new DiagnosticReviewTarget(3, "Log level"), target);
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, reviews);
            Assert.Equal(1, reads);
        }
        finally { window.Close(); app.Resources = previous; }
        return Task.CompletedTask;
    });

    [Theory]
    [InlineData("exported", false, false, false, "Review its contents")]
    [InlineData("missing", true, false, true, "missing log files were expected")]
    [InlineData("missing", false, false, false, "some diagnostic data was unavailable")]
    [InlineData("unavailable", true, false, false, "some diagnostic data was unavailable")]
    [InlineData("exported", false, true, false, "some diagnostic data was unavailable")]
    [InlineData("missing", true, true, false, "some diagnostic data was unavailable")]
    public Task BundleFeedbackDistinguishesPartialDataFromExpectedAbsentLogs(string entryStatus, bool disabled, bool collectionFailed, bool expected, string message)
        => SharedStaDispatcherHost.RunAsync(() =>
        {
            var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            ResourceDictionary previous = app.Resources;
            app.Resources = CreateResources(AppTheme.Dark);
            var export = new DiagnosticBundleExportResult("unused.zip", false, entryStatus != "exported" || collectionFailed, 4, 100,
                [new(entryStatus, "logs", "logs/", 0)], collectionFailed ? [new("diagnostics/media-status.json", "diagnostics-bundle-media-status-unavailable", "IOException")] : []);
            var result = DiagnosticBundleSaveResult.FromExport(export, disabled);
            Assert.Equal(expected, result.ExpectedMissingLogs);
            var window = new DiagnosticsWindow(() => new(new(DateTimeOffset.UtcNow, "gui", "inactive", null, null, null, 0), "No history"),
                _ => Task.FromResult(result), TestContext.Current.CancellationToken, chooseExportPath: () => "unused.zip");
            try
            {
                ((Button)window.FindName("ExportButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Contains(message, ((TextBlock)window.FindName("Status")).Text, StringComparison.Ordinal);
            }
            finally { window.Close(); app.Resources = previous; }
            return Task.CompletedTask;
        });

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public async Task OverviewHistoryAndResourcesUseOneRedactedSnapshotWithoutPolling(AppTheme theme)
    {
        await SharedStaDispatcherHost.RunAsync(async () =>
        {
            var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            ResourceDictionary previous = app.Resources;
            app.Resources = CreateResources(theme);
            int reads = 0;
            string? copied = null;
            DateTimeOffset now = DateTimeOffset.UtcNow;
            var successful = DiagnosticsOperation.FromEntry(new("successful", now, ExecutionHistoryKind.Switch, "picker",
                "switch-output-device", true, false, "Device switch completed.", OutputDeviceName: "Private device"));
            var failed = DiagnosticsOperation.FromEntry(new("failed", now, ExecutionHistoryKind.Mute, "hotkey",
                "mute-mic-set", false, false, "Mute change partially applied.", DiagCode: "mute-change-partial", TraceId: "mute-trace"));
            var health = new RuntimeHealthSnapshot(now, "gui", "inactive", null,
                new(true, false, false, 2, true, true, false, [new(1, "ExternalConflict", null, 1409)]),
                new(true, false, 0, 0, [], HasAutomaticRoutines: false), 0,
                new("Available", "Unavailable", true, false, false),
                new(true, true, true, now, false, "UnauthorizedAccessException", false),
                new("Info", true, 0, now, false, "IOException"),
                new(now, false, 2, 1), new(true, true, false, 2, 2048, true, 6000, now));
            var window = new DiagnosticsWindow(() =>
            {
                reads++;
                return new(health, "Complete redacted history", Process: new(42, "X64", 100, 1048576, reads * 2097152, 100, 20 + reads, 3, 1, 0, 0, TimeSpan.FromMinutes(5)),
                    Operations: [successful, failed with { }]);
            }, _ => Task.FromResult(new DiagnosticBundleSaveResult(true)), TestContext.Current.CancellationToken, copyText: text => copied = text);
            try
            {
                Assert.True(window.OverviewTab.IsChecked);
                Assert.Equal(Visibility.Collapsed, window.ActivityPage.Visibility);
                Assert.Equal(Visibility.Collapsed, window.AutomationScrollViewer.Visibility);
                Assert.Equal(Visibility.Collapsed, window.SystemScrollViewer.Visibility);
                Assert.Single(window.RecentIssues.Items);
                window.ActivityTab.IsChecked = true;
                var overview = ((ItemsControl)window.FindName("HealthRows")).Items.Cast<DiagnosticsWindow.HealthRow>().ToArray();
                Assert.Contains(overview, row => row.Key == "Shortcuts" && row.Value.Contains("1 registration issue", StringComparison.Ordinal));
                Assert.Contains(overview, row => row.Key == "Automatic routines" && row.Value == "None configured");
                Assert.Contains(overview, row => row.Key == "Logging" && row.Value.Contains("failed", StringComparison.Ordinal));
                Assert.DoesNotContain(overview, row => row.Key == "Process monitor");
                var audioRows = ((ItemsControl)window.FindName("AudioRows")).Items.Cast<KeyValuePair<string, string>>().ToArray();
                Assert.Contains(audioRows, row => row.Key == "Audio worker" && row.Value == "Busy");
                Assert.Contains(audioRows, row => row.Key == "Queued entries" && row.Value.StartsWith("2 / 2048", StringComparison.Ordinal));
                Assert.Contains(audioRows, row => row.Key == "Last operation completed");
                var list = (ListBox)window.FindName("OperationsList");
                var copyOperation = (Button)window.FindName("CopyOperationButton");
                Assert.True(copyOperation.IsEnabled);
                Assert.Equal(2, list.Items.Count);
                ((ComboBox)window.FindName("HistoryFilter")).SelectedIndex = 1;
                Assert.Single(list.Items);
                list.SelectedIndex = 0;
                Assert.True(copyOperation.IsEnabled);
                copyOperation.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Contains("mute-trace", copied, StringComparison.Ordinal);
                Assert.DoesNotContain("successful", copied, StringComparison.Ordinal);
                Assert.DoesNotContain("Complete redacted history", copied, StringComparison.Ordinal);
                Assert.Equal(new DiagnosticReviewTarget(1), ((DiagnosticAdvice)((ContentControl)window.FindName("OperationAdvice")).Content).Target);
                Assert.Contains("mute-change-partial", ((TextBox)window.FindName("Report")).Text, StringComparison.Ordinal);
                Assert.Equal(Visibility.Visible, window.OperationDetails.Visibility);
                Assert.Equal(1, reads);
                ((ComboBox)window.FindName("HistoryFilter")).SelectedIndex = 0;
                Assert.Equal("failed", ((DiagnosticsOperation)list.SelectedItem).Id);
                Assert.Contains("mute-change-partial", ((TextBox)window.FindName("Report")).Text, StringComparison.Ordinal);
                ((ComboBox)window.FindName("HistoryFilter")).SelectedIndex = 1;
                ((Button)window.FindName("CopyDiagnosticsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Contains("Complete redacted history", copied, StringComparison.Ordinal);
                Assert.Contains("AllocatedBytes", copied, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("Private device", successful.Details, StringComparison.Ordinal);
                var historySource = list.ItemsSource;
                var advice = (ItemsControl)window.FindName("AdviceRows");
                var adviceSource = advice.ItemsSource;
                var details = (TextBox)window.FindName("Report");
                int detailChanges = 0;
                details.TextChanged += (_, _) => detailChanges++;
                ((Button)window.FindName("RefreshButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(2, reads);
                Assert.Single(list.Items);
                Assert.Same(historySource, list.ItemsSource);
                Assert.Same(adviceSource, advice.ItemsSource);
                Assert.Equal(0, detailChanges);
                details.Select(0, 5);
                string selection = details.SelectedText;
                window.HistoryFilter.SelectedIndex = 0;
                Assert.Equal(selection, details.SelectedText);
                window.ActivitySearch.Text = "mute-trace";
                Assert.Equal(failed.Id, Assert.IsType<DiagnosticsOperation>(list.SelectedItem).Id);
                Assert.Equal(selection, details.SelectedText);
                Assert.Equal(0, detailChanges);
                window.ActivitySearch.Clear();
                window.HistoryFilter.SelectedIndex = 1;
                failed = failed with { Details = "New redacted details" };
                ((Button)window.FindName("RefreshButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(failed, list.SelectedItem);
                Assert.Equal(failed.Details, details.Text);
                Assert.Contains($"{2d:+0.0} MiB", ((TextBlock)window.FindName("ResourceComparison")).Text, StringComparison.Ordinal);
                Assert.Contains("+1", ((TextBlock)window.FindName("ResourceComparison")).Text, StringComparison.Ordinal);
                Assert.Contains(((ItemsControl)window.FindName("BuildRows")).Items.Cast<KeyValuePair<string, string>>(),
                    row => row.Key == "Deployment" && row.Value == AppBuildInformation.Current.Deployment);
                Assert.True(AppBuildInformation.Current.Deployment is "Framework-dependent" or "Self-contained");
                var content = (FrameworkElement)window.Content;
                content.Measure(new Size(440, 440));
                content.Arrange(new Rect(0, 0, 440, 440));
                await window.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle);
                var operationRow = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(0));
                var operationPeer = UIElementAutomationPeer.CreatePeerForElement(operationRow)!;
                Assert.Equal($"{failed.LocalTime}, Microphone mute · Failed", operationPeer.GetName());
                Assert.StartsWith("Shortcut", operationPeer.GetHelpText(), StringComparison.Ordinal);
                WpfVisualAssertions.NoBindingErrors(content);
                if (Environment.GetEnvironmentVariable("AUDIOPILOT_TEST_CAPTURE_DIR") is { Length: > 0 } directory)
                {
                    ((ComboBox)window.FindName("HistoryFilter")).SelectedIndex = 0;
                    content.Measure(new Size(640, 540));
                    content.Arrange(new Rect(0, 0, 640, 540));
                    window.OverviewTab.IsChecked = true;
                    await window.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle);
                    content.UpdateLayout();
                    var bitmap = new RenderTargetBitmap(640, 540, 96, 96, PixelFormats.Pbgra32);
                    var background = new DrawingVisual();
                    using (var drawing = background.RenderOpen())
                        drawing.DrawRectangle((Brush)app.Resources["WindowBackgroundBrush"], null, new Rect(0, 0, 640, 540));
                    bitmap.Render(background);
                    bitmap.Render(content);
                    var encoder = new PngBitmapEncoder();
                    encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    Directory.CreateDirectory(directory);
                    using var file = File.Create(Path.Combine(directory, $"diagnostics-overview-{theme}.png"));
                    encoder.Save(file);
                }
            }
            finally { window.Close(); app.Resources = previous; }
        });
    }

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public async Task DiagnosticsRefreshesOnlyOnRequest_AndUsesThemeWithoutShowingAWindow(AppTheme theme)
    {
        await SharedStaDispatcherHost.RunAsync(async () =>
        {
            var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            ResourceDictionary previous = app.Resources;
            app.Resources = CreateResources(theme);
            int reads = 0;
            int helpOpens = 0;
            string? copied = null;
            var lastWritten = new DateTime(2026, 10, 28, 12, 34, 0, DateTimeKind.Local);
            var window = new DiagnosticsWindow(() => new(new RuntimeHealthSnapshot(DateTimeOffset.UtcNow, "gui", "inactive", null,
                new HotkeyRuntimeSnapshot(true, false, false, 3, true, true, false,
                    [new(AppConstants.Hotkeys.OutputSwitchHotkeyId, "ExternalConflict", null, 1409),
                     new(AppConstants.Hotkeys.MediaPlayPauseId, "Fallback", "hook", 0), new(10001, "ParseError", null, 0)]),
                new RoutineWorkSnapshot(true, false, 0, 0, []), 0),
                $"Snapshot {++reads}\nRecent operations: none", lastWritten,
                new RuntimeProcessSnapshot(42, "X64", 32768, 16384, 65536, 49152, 75, 8, 4, 2, 1)), _ => Task.FromResult(new DiagnosticBundleSaveResult(true)), TestContext.Current.CancellationToken,
                copyText: text => copied = text, openHelp: () => { helpOpens++; return true; });
            try
            {
                var report = (TextBox)window.FindName("Report");
                Assert.Equal(1, reads);
                Assert.Contains(((ItemsControl)window.FindName("SettingsRows")).Items.Cast<KeyValuePair<string, string>>(),
                    row => row.Key == "Settings last written" && row.Value == lastWritten.ToString("g"));
                Assert.Contains("Snapshot 1", report.Text);
                Assert.Equal(Visibility.Collapsed, ((ComboBox)window.FindName("HistoryFilter")).Visibility);
                Assert.Equal("No operations recorded this session.", ((TextBlock)window.FindName("EmptyOperations")).Text);
                ((Button)window.FindName("RefreshButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(2, reads);
                Assert.Contains("Snapshot 2", report.Text);
                Assert.False(window.IsVisible);
                Assert.True(report.IsReadOnly);
                Assert.False(report.IsReadOnlyCaretVisible);
                Assert.Equal(((SolidColorBrush)app.Resources["WindowBackgroundBrush"]).Color, ((SolidColorBrush)window.Background).Color);
                var content = (FrameworkElement)window.Content;
                content.Measure(new Size(640, 540));
                content.Arrange(new Rect(0, 0, 640, 540));
                content.UpdateLayout();
                Assert.Equal(Visibility.Collapsed, window.SystemScrollViewer.Visibility);
                Assert.Equal(Visibility.Collapsed, window.AutomationScrollViewer.Visibility);
                Assert.False(((Button)window.FindName("TestProcessMonitorButton")).IsEnabled);
                var resourceRows = ((ItemsControl)window.FindName("ProcessRows")).Items.Cast<KeyValuePair<string, string>>().ToList();
                Assert.Contains(resourceRows, row => row.Key == "Managed heap" && row.Value == $"{16384 / 1048576d:N1} MiB");
                Assert.Contains(resourceRows, row => row.Key == "Handles" && row.Value == "75");
                var hotkeys = ((ItemsControl)window.FindName("DetailRows")).Items.Cast<KeyValuePair<string, string>>().ToList();
                Assert.Contains(hotkeys, row => row.Key == "Switch output" && row.Value.Contains("1409", StringComparison.Ordinal));
                Assert.Contains(hotkeys, row => row.Key == "Routine shortcut (10001)");
                Assert.Contains(hotkeys, row => row.Key == "Fallback registrations" && row.Value == "1");
                ((Button)window.FindName("CopyDiagnosticsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Contains("Snapshot 2", copied, StringComparison.Ordinal);
                Assert.Contains("Process ID: 42", copied, StringComparison.Ordinal);
                Assert.Contains("not a delivery test", copied, StringComparison.Ordinal);
                Assert.DoesNotContain("Working fallbacks", copied, StringComparison.Ordinal);
                Assert.True(window.OverviewTab.IsChecked);
                var information = AppBuildInformation.Current;
                Assert.Contains(information.Version, ((TextBlock)window.FindName("BuildSummary")).Text, StringComparison.Ordinal);
                Assert.Contains(information.ProcessArchitecture.ToLowerInvariant(), ((TextBlock)window.FindName("BuildSummary")).Text, StringComparison.Ordinal);
                window.SystemTab.IsChecked = true;
                content.UpdateLayout();
                var buildRows = (ItemsControl)window.FindName("BuildRows");
                var row = (ContentPresenter)buildRows.ItemContainerGenerator.ContainerFromIndex(0);
                var value = (TextBox)row.ContentTemplate.FindName("DiagnosticValue", row);
                Assert.True(value.IsReadOnly);
                Assert.False(value.IsReadOnlyCaretVisible);
                Assert.NotEmpty(value.Text);
                Assert.Null(value.ReadLocalValue(FrameworkElement.ContextMenuProperty));
                ApplicationCommands.SelectAll.Execute(null, value);
                Assert.Equal(value.Text, value.SelectedText);
                Assert.False(value.GetRectFromCharacterIndex(0).IsEmpty);
                var opening = (ContextMenuEventArgs)Activator.CreateInstance(typeof(ContextMenuEventArgs),
                    System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic, null,
                    [value, true, -1d, -1d], null)!;
                value.RaiseEvent(opening);
                Assert.False(opening.Handled);
                Assert.Equal(value.Text, value.SelectedText);
                string originalValue = value.Text;
                EditingCommands.Delete.Execute(null, value);
                Assert.Equal(originalValue, value.Text);
                var healthScroll = window.SystemScrollViewer;
                healthScroll.ScrollToBottom();
                content.UpdateLayout();
                double beforeWheel = healthScroll.VerticalOffset;
                Assert.True(beforeWheel > 0);
                value.RaiseEvent(new MouseWheelEventArgs(Mouse.PrimaryDevice, 0, 120) { RoutedEvent = Mouse.MouseWheelEvent });
                await window.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle);
                Assert.True(healthScroll.VerticalOffset < beforeWheel);
                WpfVisualAssertions.NoBindingErrors(content);
                ((Button)window.FindName("CopyBuildInfoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Contains(information.Version, copied, StringComparison.Ordinal);
                Assert.Contains(information.Framework, copied, StringComparison.Ordinal);
                Assert.Contains(information.OperatingSystem, copied, StringComparison.Ordinal);
                ApplicationCommands.Help.Execute(null, window);
                Assert.Equal(1, helpOpens);
                Assert.Equal(2, reads);
                ((Button)window.FindName("RefreshButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                content.UpdateLayout();
                Assert.Equal(3, reads);
                Assert.Contains("Snapshot 3", report.Text);
                var refreshedRow = (ContentPresenter)buildRows.ItemContainerGenerator.ContainerFromIndex(0);
                var refreshedValue = (TextBox)refreshedRow.ContentTemplate.FindName("DiagnosticValue", refreshedRow);
                Assert.Same(value, refreshedValue);
                Assert.Equal(originalValue, refreshedValue.SelectedText);
                content.Measure(new Size(440, 440));
                content.Arrange(new Rect(0, 0, 440, 440));
                await window.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle);
                Assert.Equal(Visibility.Collapsed, window.OperationDetails.Visibility);
                foreach (string name in DiagnosticActionButtons)
                {
                    var button = (Button)window.FindName(name);
                    Rect bounds = button.TransformToAncestor(content).TransformBounds(new Rect(button.RenderSize));
                    Assert.InRange(bounds.Bottom, 0, content.ActualHeight + 1);
                    Assert.InRange(bounds.Left, 0, content.ActualWidth);
                    Assert.InRange(bounds.Right, 0, content.ActualWidth + 1);
                }
                content.Measure(new Size(640, 540));
                content.Arrange(new Rect(0, 0, 640, 540));
                await window.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle);
                ((Button)window.FindName("CopyBuildInfoButton")).BringIntoView();
                await window.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle);
                WpfVisualAssertions.NoBindingErrors(content);
                if (Environment.GetEnvironmentVariable("AUDIOPILOT_TEST_CAPTURE_DIR") is { Length: > 0 } directory)
                {
                    Directory.CreateDirectory(directory);
                    window.OverviewTab.IsChecked = true;
                    ((Button)window.FindName("RefreshButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    var viewer = (ScrollViewer)window.FindName("HealthScrollViewer");
                    viewer.ScrollToTop();
                    await window.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle);
                    content.UpdateLayout();
                    Capture(string.Empty);
                    window.SystemTab.IsChecked = true;
                    content.UpdateLayout();
                    window.ProcessHeading.BringIntoView();
                    await window.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle);
                    content.UpdateLayout();
                    Capture("-resources");

                    void Capture(string suffix)
                    {
                        var bitmap = new RenderTargetBitmap(640, 540, 96, 96, PixelFormats.Pbgra32);
                        var background = new DrawingVisual();
                        using (var drawing = background.RenderOpen())
                            drawing.DrawRectangle((Brush)app.Resources["WindowBackgroundBrush"], null, new Rect(0, 0, 640, 540));
                        bitmap.Render(background);
                        bitmap.Render(content);
                        var encoder = new PngBitmapEncoder();
                        encoder.Frames.Add(BitmapFrame.Create(bitmap));
                        using var file = File.Create(Path.Combine(directory, $"diagnostics-{theme}{suffix}.png"));
                        encoder.Save(file);
                    }
                }
            }
            finally { window.Close(); app.Resources = previous; }
        });
    }

    [Fact]
    public async Task BuildActionsReportClipboardAndLaunchFailuresWithoutThrowing()
    {
        await SharedStaDispatcherHost.RunAsync(() =>
        {
            var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            ResourceDictionary previous = app.Resources;
            app.Resources = CreateResources(AppTheme.Dark);
            var report = new DiagnosticsReport(new RuntimeHealthSnapshot(DateTimeOffset.UtcNow, "gui", "inactive", null, null, null, 0), "No recent operations");
            var window = new DiagnosticsWindow(() => report, _ => Task.FromResult(new DiagnosticBundleSaveResult(true)), TestContext.Current.CancellationToken,
                copyText: _ => throw new InvalidOperationException("Clipboard temporarily unavailable"), openHelp: () => false);
            try
            {
                ((Button)window.FindName("CopyBuildInfoButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Contains("could not be copied", ((TextBlock)window.FindName("Status")).Text, StringComparison.Ordinal);
                ((Button)window.FindName("CopyDiagnosticsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Contains("Diagnostics could not be copied", ((TextBlock)window.FindName("Status")).Text, StringComparison.Ordinal);
                ApplicationCommands.Help.Execute(null, window);
                Assert.Contains("Help could not be opened", ((TextBlock)window.FindName("Status")).Text, StringComparison.Ordinal);
            }
            finally { window.Close(); app.Resources = previous; }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task ProcessMonitorTestIsExplicit_RejectsDuplicateClicks_AndRecoversFromFailure()
    {
        await SharedStaDispatcherHost.RunAsync(async () =>
        {
            var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            ResourceDictionary previous = app.Resources;
            app.Resources = CreateResources(AppTheme.Dark);
            int calls = 0;
            int captures = 0;
            var pending = new TaskCompletionSource<ProcessMonitorDiagnosticResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            string? copied = null;
            var window = new DiagnosticsWindow(() =>
            {
                captures++;
                return new(new(DateTimeOffset.UtcNow, "gui", "inactive", null, null, null, 0), "Redacted history");
            }, _ => Task.FromResult(new DiagnosticBundleSaveResult(true)), TestContext.Current.CancellationToken, copyText: text => copied = text,
                testProcessMonitor: _ => { calls++; return pending.Task; });
            try
            {
                Assert.Equal(Visibility.Collapsed, window.AutomationScrollViewer.Visibility);
                var button = (Button)window.FindName("TestProcessMonitorButton");
                var report = (TextBox)window.FindName("ProcessMonitorReport");
                window.AutomationTab.IsChecked = true;
                ((Button)window.FindName("RefreshButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(0, calls);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, calls);
                Assert.False(button.IsEnabled);
                await CompleteAndWaitForEnabledAsync(button, () => pending.SetResult(new(true, "event-delivery-confirmed", true, true, true, false, null, 20)));
                Assert.True(button.IsEnabled);
                Assert.Contains("event delivery confirmed", report.Text, StringComparison.Ordinal);
                ((Button)window.FindName("CopyDiagnosticsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Contains("event delivery confirmed", copied, StringComparison.Ordinal);
                Assert.Equal(2, captures);

                pending = new(TaskCreationOptions.RunContinuationsAsynchronously);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await CompleteAndWaitForEnabledAsync(button, () => pending.SetException(new InvalidOperationException("Injected probe failure")));
                Assert.True(button.IsEnabled);
                Assert.Contains("could not be completed", report.Text, StringComparison.Ordinal);
                Assert.Equal(2, calls);
            }
            finally { window.Close(); app.Resources = previous; }
        });
    }

    [Fact]
    public Task CheckingAudioDefaultsIsExplicit_AndDistinguishesFailedReadsFromMissingDevices() => SharedStaDispatcherHost.RunAsync(async () =>
    {
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        ResourceDictionary previous = app.Resources;
        app.Resources = CreateResources(AppTheme.Dark);
        DateTimeOffset now = DateTimeOffset.UtcNow;
        int checks = 0;
        string? copied = null;
        var pending = new TaskCompletionSource<DiagnosticsAudioDefaultsCheck>(TaskCreationOptions.RunContinuationsAsynchronously);
        var health = new RuntimeHealthSnapshot(now, "gui", "inactive", null,
            new(true, false, false, 1, true, false, false, []), null, 0,
            Audio: new("Available", "Available", false, false, false, now.AddMinutes(-2), Stale: true));
        var window = new DiagnosticsWindow(() => new(health, "History"), _ => Task.FromResult(new DiagnosticBundleSaveResult(true)),
            TestContext.Current.CancellationToken, copyText: text => copied = text, checkAudioDefaults: _ => { checks++; return pending.Task; });
        try
        {
            var guidance = window.GuidanceDetails;
            var button = (Button)window.FindName("CheckAudioDefaultsButton");
            var rows = (ItemsControl)window.FindName("HealthRows");
            Assert.Equal(Visibility.Collapsed, guidance.Visibility);
            Assert.Contains(rows.Items.Cast<DiagnosticsWindow.HealthRow>(), row => row.Key == "Audio defaults" && row.Value == "Last known: Output and input available");
            Assert.Contains(rows.Items.Cast<DiagnosticsWindow.HealthRow>(), row => row.Key == "Shortcuts" && row.Value.StartsWith("1 binding ·", StringComparison.Ordinal));
            Assert.Equal(Visibility.Collapsed, window.SystemScrollViewer.Visibility);
            window.SystemTab.IsChecked = true;
            ((Button)window.FindName("RefreshButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(0, checks);

            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(1, checks);
            Assert.False(button.IsEnabled);
            await CompleteAndWaitForEnabledAsync(button, () => pending.SetResult(new(now.AddSeconds(1),
                new(new(AudioEndpointStatusKind.Unavailable), new(AudioEndpointStatusKind.NoDevice)))));
            Assert.Contains(rows.Items.Cast<DiagnosticsWindow.HealthRow>(), row => row.Key == "Audio defaults"
                && row.Value == "Checked on demand: Output: could not be checked · Input: no active default");
            Assert.Equal(Visibility.Visible, guidance.Visibility);
            var advice = Assert.IsType<DiagnosticAdvice>(Assert.Single(((ItemsControl)window.FindName("AdviceRows")).Items));
            Assert.Equal(new DiagnosticReviewTarget(1), advice.Target);
            ((Button)window.FindName("CopyDiagnosticsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Contains("Audio defaults checked", copied, StringComparison.Ordinal);
        }
        finally { window.Close(); app.Resources = previous; }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ClosingOrShuttingDownCancelsTheProbe_AndIgnoresLateResults(bool shutdown)
    {
        await SharedStaDispatcherHost.RunAsync(async () =>
        {
            var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            ResourceDictionary previous = app.Resources;
            app.Resources = CreateResources(AppTheme.Dark);
            using var stopping = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
            var pending = new TaskCompletionSource<ProcessMonitorDiagnosticResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var audio = new TaskCompletionSource<DiagnosticsAudioDefaultsCheck>(TaskCreationOptions.RunContinuationsAsynchronously);
            var export = new TaskCompletionSource<DiagnosticBundleSaveResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken captured = default, audioToken = default;
            var window = new DiagnosticsWindow(() => new(new(DateTimeOffset.UtcNow, "gui", "inactive", null, null, null, 0), "History"),
                _ => export.Task, stopping.Token, testProcessMonitor: token => { captured = token; return pending.Task; }, chooseExportPath: () => "unused.zip",
                checkAudioDefaults: token => { audioToken = token; return audio.Task; });
            try
            {
                ((Button)window.FindName("TestProcessMonitorButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ((Button)window.FindName("ExportButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ((Button)window.FindName("CheckAudioDefaultsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var report = (TextBox)window.FindName("ProcessMonitorReport");
                string before = report.Text;
                var status = (TextBlock)window.FindName("Status");
                string beforeStatus = status.Text;
                var audioStatus = (TextBox)window.FindName("AudioDefaultsCheckStatus");
                string beforeAudioStatus = audioStatus.Text;
                if (shutdown) stopping.Cancel();
                else window.Close();
                await window.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle);
                Assert.True(captured.IsCancellationRequested);
                Assert.True(audioToken.IsCancellationRequested);
                if (shutdown) pending.SetResult(new(true, "event-delivery-confirmed", true, true, true, false, null, 20));
                else pending.SetException(new InvalidOperationException("Injected failure after close"));
                if (shutdown) export.SetResult(new(true));
                else export.SetException(new InvalidOperationException("Injected export failure after close"));
                audio.SetResult(new(DateTimeOffset.UtcNow, new(new(AudioEndpointStatusKind.Available), new(AudioEndpointStatusKind.Available))));
                await window.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle);
                Assert.Equal(before, report.Text);
                Assert.Equal(beforeStatus, status.Text);
                Assert.Equal(beforeAudioStatus, audioStatus.Text);
                Assert.False(window.IsVisible);
            }
            finally { window.Close(); app.Resources = previous; }
        });
    }

    [Fact]
    public async Task ExportHandlesPickerFailuresCancellationAndReentry_WithoutShowingADialog()
    {
        await SharedStaDispatcherHost.RunAsync(async () =>
        {
            var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            ResourceDictionary previous = app.Resources;
            app.Resources = CreateResources(AppTheme.Dark);
            int picks = 0;
            int writes = 0;
            int mode = 0;
            Button? button = null;
            var pending = new TaskCompletionSource<DiagnosticBundleSaveResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var window = new DiagnosticsWindow(() => new(new(DateTimeOffset.UtcNow, "gui", "inactive", null, null, null, 0), "History"),
                _ => { writes++; return pending.Task; }, TestContext.Current.CancellationToken, chooseExportPath: () =>
                {
                    picks++;
                    if (mode == 0) throw new InvalidOperationException("Injected picker failure");
                    if (mode == 1) return null;
                    button!.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    return "unused.zip";
                });
            try
            {
                button = (Button)window.FindName("ExportButton");
                var status = (TextBlock)window.FindName("Status");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Contains("could not be saved", status.Text, StringComparison.Ordinal);
                Assert.True(button.IsEnabled);
                mode = 1;
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(0, writes);
                Assert.True(button.IsEnabled);
                mode = 2;
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(3, picks);
                Assert.Equal(1, writes);
                Assert.False(button.IsEnabled);
                await CompleteAndWaitForEnabledAsync(button, () => pending.SetResult(new(true)));
                Assert.True(button.IsEnabled);
                Assert.Contains("bundle saved", status.Text, StringComparison.Ordinal);
            }
            finally { window.Close(); app.Resources = previous; }
        });
    }

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public async Task CustomPause_ValidatesTheDurationAndUsesTheAppTheme(AppTheme theme)
    {
        await SharedStaDispatcherHost.RunAsync(() =>
        {
            var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            ResourceDictionary previous = app.Resources;
            app.Resources = CreateResources(theme);
            var window = new PauseDurationWindow();
            try
            {
                var minutes = (TextBox)window.FindName("Minutes");
                var confirm = (Button)window.FindName("PauseButton");
                Assert.True(confirm.IsEnabled);
                foreach (string invalid in InvalidPauseDurations)
                {
                    minutes.Text = invalid;
                    Assert.False(confirm.IsEnabled);
                }
                foreach (string valid in ValidPauseDurations)
                {
                    minutes.Text = valid;
                    Assert.True(confirm.IsEnabled);
                }
                Assert.Null(window.SelectedDuration);
                var content = (FrameworkElement)window.Content;
                content.Measure(new Size(380, double.PositiveInfinity));
                content.Arrange(new Rect(new Point(), content.DesiredSize));
                content.UpdateLayout();
                WpfVisualAssertions.NoBindingErrors(content);
                Assert.False(window.IsVisible);
            }
            finally { window.Close(); app.Resources = previous; }
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task EditorChecksTheUnsavedSnapshot_RejectsDuplicateChecks_AndInvalidatesChangedResults()
    {
        await SharedStaDispatcherHost.RunAsync(async () =>
        {
            var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            ResourceDictionary previous = app.Resources;
            app.Resources = CreateResources(AppTheme.Dark);
            using var model = new RoutineEditorViewModel([], [], new AudioRoutine { Name = "Draft", MasterVolumePercent = 45, ShowInTrayMenu = true }, preloadNetworks: false);
            var result = new TaskCompletionSource<RoutineReadinessResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            AudioRoutine? captured = null;
            int calls = 0;
            var window = new RoutineEditorWindow(model, checkRoutine: (routine, _) => { calls++; captured = routine; return result.Task; });
            try
            {
                var button = (Button)window.FindName("CheckRoutineButton");
                var text = (TextBlock)window.FindName("ReadinessText");
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(1, calls);
                Assert.Equal("Draft", captured!.Name);
                model.Name = "Changed draft";
                await CompleteAndWaitForEnabledAsync(button, () => result.SetResult(new(DateTimeOffset.UtcNow, true, "not-required", [])));
                Assert.Contains("Routine changed", text.Text);
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await window.Dispatcher.InvokeAsync(static () => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                Assert.Equal(2, calls);
                Assert.Equal("Changed draft", captured.Name);
                Assert.Contains("Ready to run now", text.Text);
                var descriptor = DependencyPropertyDescriptor.FromProperty(TextBlock.TextProperty, typeof(TextBlock));
                var changes = new List<string>();
                void TrackText(object? sender, EventArgs args) => changes.Add(text.Text);
                descriptor.AddValueChanged(text, TrackText);
                try
                {
                    button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    await window.Dispatcher.InvokeAsync(static () => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                    Assert.Empty(changes);
                }
                finally { descriptor.RemoveValueChanged(text, TrackText); }
                Assert.Null(window.ResultRoutine);
                Assert.False(window.IsVisible);
            }
            finally { window.Close(); app.Resources = previous; }
        });
    }

    [Fact]
    public Task DiagnosticsPolish_LocalizesUnavailableDefaultsNoneAndCancelsExportWithBusyLabel() => SharedStaDispatcherHost.RunAsync(async () =>
    {
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        ResourceDictionary previous = app.Resources;
        app.Resources = CreateResources(AppTheme.Dark);
        var language = new LocalizationService("es");
        string? copied = null;
        CancellationToken exportToken = default;
        var exportCompletion = new TaskCompletionSource<DiagnosticBundleSaveResult>(TaskCreationOptions.RunContinuationsAsynchronously);
        var health = new RuntimeHealthSnapshot(DateTimeOffset.UtcNow, "gui", "inactive", null,
            new(true, false, false, 1, true, false, false, [new(AppConstants.Hotkeys.MuteMicId, "ExternalConflict", null, 1409)]),
            new(true, false, 0, 0, [], HasAutomaticRoutines: true), 0,
            Audio: new("Unavailable", "Available", false, false, false, DateTimeOffset.UtcNow, Stale: false),
            AudioWorker: new(true, true, false, 0, 1024, false, null, null));

        var window = new DiagnosticsWindow(
            () => new(health, "History"),
            _ => Task.FromResult(default(DiagnosticBundleSaveResult)),
            TestContext.Current.CancellationToken,
            copyText: text => copied = text,
            chooseExportPath: () => "bundle.zip",
            localization: language,
            exportWithCancellation: (_, token) => { exportToken = token; return exportCompletion.Task; });
        try
        {
            var audioRows = ((ItemsControl)window.FindName("AudioRows")).Items.Cast<KeyValuePair<string, string>>().ToList();
            var automationRows = ((ItemsControl)window.FindName("AutomationRows")).Items.Cast<KeyValuePair<string, string>>().ToList();
            var detailRows = ((ItemsControl)window.FindName("DetailRows")).Items.Cast<KeyValuePair<string, string>>().ToList();

            // Cached "Unavailable" maps to Spanish Diag_EndpointMissing (not untranslated "unavailable").
            Assert.Contains(audioRows, row => row.Value == language["Diag_EndpointMissing"]);
            Assert.DoesNotContain(audioRows, row => string.Equals(row.Value, "unavailable", StringComparison.OrdinalIgnoreCase));
            // ActiveCall & DebounceSlots use localized "Ninguno".
            Assert.Contains(audioRows, row => row.Value == language["Diag_None"]);
            Assert.Contains(automationRows, row => row.Value == language["Diag_None"]);
            // Win32 error suffix is localized in Spanish.
            Assert.Contains(detailRows, row => row.Value.Contains("error de Windows 1409", StringComparison.Ordinal));

            // Copy before any refresh omits the "Refresh to compare..." placeholder line.
            ((Button)window.FindName("CopyDiagnosticsButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.NotNull(copied);
            Assert.DoesNotContain(language["Diag_RefreshToCompareMemoryAndHandlesWith"], copied, StringComparison.Ordinal);

            // Refresh command (F5 / button) updates Status with timestamped refresh confirmation.
            NavigationCommands.Refresh.Execute(null, window);
            Assert.Contains("Captura actualizada", ((TextBlock)window.FindName("Status")).Text, StringComparison.Ordinal);

            // Export shows localized "Guardando…" while running and cancels its token when the window closes.
            var exportButton = (Button)window.FindName("ExportButton");
            exportButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.False(exportButton.IsEnabled);
            Assert.Equal(language["Diag_Saving"], exportButton.Content);
            Assert.True(exportToken.CanBeCanceled);
            window.Close();
            await window.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle);
            Assert.True(exportToken.IsCancellationRequested);
        }
        finally
        {
            exportCompletion.TrySetResult(new(false));
            if (window.IsLoaded) window.Close();
            app.Resources = previous;
        }
    });

    [Fact]
    public void DiagnosticsWindow_DisplaysGamepadHostAndRoutineSessionMonitoringRows() => SharedStaDispatcherHost.Run(() =>
    {
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        ResourceDictionary previous = app.Resources;
        app.Resources = CreateResources(AppTheme.Dark);
        var window = new DiagnosticsWindow(
            () => new DiagnosticsReport(
                new RuntimeHealthSnapshot(
                    DateTimeOffset.UtcNow,
                    "gui",
                    "wmi",
                    null,
                    new HotkeyRuntimeSnapshot(true, false, false, 4, true, false, false, [], GamepadPollingActive: true, GamepadBindingCount: 2, GamepadConnectedSlotCount: 1),
                    new RoutineWorkSnapshot(true, false, 0, 0, [], HasAutomaticRoutines: true, OutputSessionMonitoring: true, InputSessionMonitoring: false, ActiveAppAudioRuleSessions: 2, PendingOutputLeases: 1, PendingInputLeases: 0),
                    0),
                "Snapshot",
                null),
            _ => Task.FromResult(new DiagnosticBundleSaveResult(true)),
            TestContext.Current.CancellationToken);
        try
        {
            var detailRows = ((ItemsControl)window.FindName("DetailRows")).Items.Cast<KeyValuePair<string, string>>().ToList();
            Assert.Contains(detailRows, row => row.Key == "Gamepad host" && row.Value == "Running (bindings: 2, connected: 1)");

            var automationRows = ((ItemsControl)window.FindName("AutomationRows")).Items.Cast<KeyValuePair<string, string>>().ToList();
            Assert.Contains(automationRows, row => row.Key == "Session monitoring" && row.Value == "Output (2 app-audio rules, 1 pending routes)");
        }
        finally
        {
            window.Close();
            app.Resources = previous;
        }
    });

    [Fact]
    public void DiagnosticsWindow_DisplaysDormantGamepad_CombinedSessionMonitoring_AndSpanishLabels() => SharedStaDispatcherHost.Run(() =>
    {
        var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        ResourceDictionary previous = app.Resources;
        app.Resources = CreateResources(AppTheme.Dark);
        var localization = new LocalizationService("es");
        var window = new DiagnosticsWindow(
            () => new DiagnosticsReport(
                new RuntimeHealthSnapshot(
                    DateTimeOffset.UtcNow,
                    "gui",
                    "wmi",
                    null,
                    new HotkeyRuntimeSnapshot(true, false, false, 1, true, false, false, [], GamepadPollingActive: false, GamepadBindingCount: 0, GamepadConnectedSlotCount: null),
                    new RoutineWorkSnapshot(true, false, 0, 0, [], HasAutomaticRoutines: true, OutputSessionMonitoring: true, InputSessionMonitoring: true, ActiveAppAudioRuleSessions: 1, PendingOutputLeases: 2, PendingInputLeases: 1),
                    0),
                "Snapshot",
                null),
            _ => Task.FromResult(new DiagnosticBundleSaveResult(true)),
            TestContext.Current.CancellationToken,
            localization: localization);
        try
        {
            var detailRows = ((ItemsControl)window.FindName("DetailRows")).Items.Cast<KeyValuePair<string, string>>().ToList();
            Assert.Contains(detailRows, row => row.Key == localization["Diag_GamepadHost"] && row.Value == localization["Diag_Inactive"]);

            var automationRows = ((ItemsControl)window.FindName("AutomationRows")).Items.Cast<KeyValuePair<string, string>>().ToList();
            Assert.Contains(automationRows, row => row.Key == localization["Diag_SessionMonitoring"]
                && row.Value.Contains($"{localization["Common_Output"]} + {localization["Common_Input"]}", StringComparison.Ordinal)
                && row.Value.Contains('1', StringComparison.Ordinal)
                && row.Value.Contains('3', StringComparison.Ordinal));
        }
        finally
        {
            window.Close();
            app.Resources = previous;
        }
    });

    private static async Task CompleteAndWaitForEnabledAsync(Button button, Action complete)
    {
        var enabled = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void OnEnabledChanged(object sender, DependencyPropertyChangedEventArgs args)
        {
            if (button.IsEnabled) enabled.TrySetResult();
        }
        button.IsEnabledChanged += OnEnabledChanged;
        try
        {
            complete();
            await enabled.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        }
        finally { button.IsEnabledChanged -= OnEnabledChanged; }
    }

    private static ResourceDictionary CreateResources(AppTheme theme)
    {
        var resources = new ResourceDictionary
        {
            ["BoolToVisibilityConverter"] = new BooleanToVisibilityConverter(),
            ["InverseBoolToVisibilityConverter"] = new InverseBooleanToVisibilityConverter(),
        };
        resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"/AudioPilot;component/Themes/{theme}Theme.xaml", UriKind.Relative) });
        TestMenuResources.AddIcons(resources);
        return resources;
    }
}
