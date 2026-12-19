using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using AudioPilot.Logging;
using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.TestDoubles;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.Windows;

[Collection("WpfApplicationIsolation")]
public sealed class RunningAppPickerWindowTests
{
    [Fact]
    public Task RefreshKeepsScrollWhenSelectionIsOffscreen() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(async () =>
        {
            var apps = Enumerable.Range(1, 60).Select(i =>
                new RunningAppIdentity($"App {i:00}", $@"C:\{i}.exe", $@"C:\{i}.exe", i, i, false, "Test")).ToArray();
            var vm = new RunningAppPickerViewModel(apps) { SelectedApp = apps[0] };
            using var logger = Logger.CreateInMemoryForTests();
            var window = new RunningAppPickerWindow(vm, _ => Task.FromResult<IReadOnlyList<RunningAppIdentity>>(apps),
                logger: logger, dialogService: new RecordingAppDialogService(), loadOnOpen: false);
            try
            {
                var root = (FrameworkElement)window.Content;
                root.Measure(new Size(530, 450));
                root.Arrange(new Rect(0, 0, 530, 450));
                root.UpdateLayout();
                var scroll = Assert.IsType<ScrollViewer>(SearchListNavigation.FindScrollViewer(window.AppsList));
                scroll.ScrollToEnd();
                root.UpdateLayout();
                double before = scroll.VerticalOffset;
                Assert.True(before > 0);
                await TestPrivateAccess.InvokeNonPublicTask(window, "LoadAppsAsync", false, null);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                root.UpdateLayout();
                Assert.Equal(before, scroll.VerticalOffset);
                Assert.Equal(apps[0], vm.SelectedApp);
                var last = Assert.IsType<ListBoxItem>(window.AppsList.ItemContainerGenerator.ContainerFromIndex(apps.Length - 1));
                Assert.Equal(apps[^1].DisplayName, AutomationProperties.GetName(last));
                Assert.Equal(apps[^1].TargetPath, AutomationProperties.GetHelpText(last));
                Assert.Contains(WpfVisualTree.Descendants(last).OfType<TextBlock>(), text => text.Text == apps[^1].SecondaryText);
            }
            finally { window.Close(); }
        }));

    [Fact]
    public Task InitialLoad_PopulatesAppsSelectsPreferredTargetAndHidesLoadingPanel() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(async () =>
        {
            RunningAppIdentity[] apps =
            [
                new("Google Chrome", @"C:\Apps\Chrome\chrome.exe", @"C:\Apps\Chrome\chrome.exe", 10, 1, false, "YouTube"),
                new("Discord", @"C:\Apps\Discord\Discord.exe", @"C:\Apps\Discord\Discord.exe", 20, 2, false, "Voice"),
            ];
            var vm = new RunningAppPickerViewModel([]);
            var dialogs = new RecordingAppDialogService();
            using var logger = Logger.CreateInMemoryForTests();
            var window = new RunningAppPickerWindow(
                vm,
                _ => Task.FromResult<IReadOnlyList<RunningAppIdentity>>(apps),
                logger: logger,
                dialogService: dialogs,
                loadOnOpen: true,
                preferredTargetPath: @"C:\Apps\Discord\Discord.exe");

            try
            {
                Assert.Equal(Visibility.Visible, window.InitialLoadingPanel.Visibility);
                Assert.False(window.RefreshButton.IsEnabled);

                window.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent));
                await TestExecutionGuards.WaitUntilAsync(
                    () => window.InitialLoadingPanel.Visibility == Visibility.Collapsed,
                    "Initial running-app load did not finish.");

                Assert.Equal(2, vm.FilteredApps.Count);
                Assert.Equal("Discord", vm.SelectedApp?.DisplayName);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                window.SearchTextBox.Text = "no matches";
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Empty(vm.FilteredApps);
                var escape = new KeyEventArgs(Keyboard.PrimaryDevice, new TestKeyboardSource(), 0, Key.Escape)
                { RoutedEvent = Keyboard.PreviewKeyDownEvent };
                // Synthetic WPF events otherwise read the desktop's current modifier state.
                SearchListNavigation.HandleKey(window.SearchTextBox, window.AppsList, escape, ModifierKeys.Control);
                Assert.False(escape.Handled);
                Assert.Equal("no matches", window.SearchTextBox.Text);
                SearchListNavigation.HandleKey(window.SearchTextBox, window.AppsList, escape, ModifierKeys.None);
                Assert.True(escape.Handled);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Empty(vm.SearchText);
                Assert.Equal(2, vm.FilteredApps.Count);
                Assert.True(window.RefreshButton.IsEnabled);
                Assert.Empty(dialogs.Requests);
            }
            finally
            {
                window.Close();
            }
        }));

    [Fact]
    public Task RefreshFailure_ReportsErrorPreservesExistingAppsAndReEnablesControls() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(async () =>
        {
            RunningAppIdentity[] initial =
            [
                new("Spotify", @"C:\Apps\Spotify\Spotify.exe", @"C:\Apps\Spotify\Spotify.exe", 30, 3, false, "Music"),
            ];
            var vm = new RunningAppPickerViewModel(initial);
            vm.TrySelectTargetPath(initial[0].TargetPath);
            var pending = new TaskCompletionSource<IReadOnlyList<RunningAppIdentity>>(TaskCreationOptions.RunContinuationsAsynchronously);
            var dialogs = new RecordingAppDialogService();
            using var logger = Logger.CreateInMemoryForTests();
            var window = new RunningAppPickerWindow(
                vm,
                _ => pending.Task,
                logger: logger,
                dialogService: dialogs,
                loadOnOpen: false);

            try
            {
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.True(window.SelectButton.IsEnabled);
                Task refresh = TestPrivateAccess.InvokeNonPublicTask(window, "LoadAppsAsync", false, null);
                Assert.True(window.SearchTextBox.IsEnabled);
                window.SearchTextBox.Text = "Spot";
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Equal("Spot", vm.SearchText);
                Assert.False(window.SelectButton.IsEnabled);
                pending.SetException(new InvalidOperationException("Snapshot failed"));
                await refresh;

                Assert.Single(dialogs.Requests);
                RunningAppIdentity retained = Assert.Single(vm.FilteredApps);
                Assert.Equal("Spotify", retained.DisplayName);
                Assert.Equal("Spot", vm.SearchText);
                Assert.True(window.SelectButton.IsEnabled);
                Assert.True(window.RefreshButton.IsEnabled);
                Assert.True(window.SearchTextBox.IsEnabled);
                Assert.True(window.AppsList.IsEnabled);
            }
            finally
            {
                window.Close();
            }
        }));

    [Fact]
    public Task ClosingWindow_CancelsPendingLoadAndClearsLoadedApps() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(async () =>
        {
            var pending = new TaskCompletionSource<IReadOnlyList<RunningAppIdentity>>(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken observedToken = default;
            var vm = new RunningAppPickerViewModel(
            [
                new("OBS Studio", @"C:\Apps\OBS\obs64.exe", @"C:\Apps\OBS\obs64.exe", 40, 4, false, "Recording"),
            ]);
            var dialogs = new RecordingAppDialogService();
            using var logger = Logger.CreateInMemoryForTests();
            var window = new RunningAppPickerWindow(
                vm,
                token =>
                {
                    observedToken = token;
                    return pending.Task;
                },
                logger: logger,
                dialogService: dialogs,
                loadOnOpen: false);

            Task loadTask = TestPrivateAccess.InvokeNonPublicTask(window, "LoadAppsAsync", false, null);
            Assert.False(loadTask.IsCompleted);

            window.Close();
            await loadTask;

            Assert.True(observedToken.IsCancellationRequested);
            Assert.Empty(vm.FilteredApps);
            Assert.Empty(dialogs.Requests);
            pending.TrySetException(new InvalidOperationException("Late fault after close must be observed silently."));
            await window.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle);
        }));

    private static async Task WithResources(Func<Task> action)
    {
        Application app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        ResourceDictionary previous = app.Resources;
        Window? previousMain = app.MainWindow;
        var resources = new ResourceDictionary
        {
            ["BoolToVisibilityConverter"] = new BooleanToVisibilityConverter(),
            ["InverseBoolToVisibilityConverter"] = new InverseBooleanToVisibilityConverter(),
            ["EditableTextContextMenu"] = new ContextMenu(),
        };
        resources.MergedDictionaries.Add(new ResourceDictionary
        {
            Source = new Uri("/AudioPilot;component/Themes/DarkTheme.xaml", UriKind.Relative),
        });
        app.Resources = resources;
        try { await action(); }
        finally { app.Resources = previous; app.MainWindow = previousMain; }
    }
}
