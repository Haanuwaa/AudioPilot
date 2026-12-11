using System.Windows;
using System.Windows.Controls;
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
            var dialogs = new RecordingAppDialogService();
            using var logger = Logger.CreateInMemoryForTests();
            var window = new RunningAppPickerWindow(
                vm,
                _ => Task.FromException<IReadOnlyList<RunningAppIdentity>>(new InvalidOperationException("Snapshot failed")),
                logger: logger,
                dialogService: dialogs,
                loadOnOpen: false);

            try
            {
                await TestPrivateAccess.InvokeNonPublicTask(window, "LoadAppsAsync", false, null);

                Assert.Single(dialogs.Requests);
                RunningAppIdentity retained = Assert.Single(vm.FilteredApps);
                Assert.Equal("Spotify", retained.DisplayName);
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
