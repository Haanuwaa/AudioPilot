using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.TestDoubles;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.Windows;

[Collection("WpfApplicationIsolation")]
public sealed class PackagedAppPickerWindowTests
{
    [Fact]
    public void InitialInventory_AllowsSearchWhileLoadingAndRestoresThePreferredSelection()
    {
        var inventory = new TaskCompletionSource<IReadOnlyList<AudioDeviceHelper.PackagedAppIdentity>>(TaskCreationOptions.RunContinuationsAsynchronously);
        WithPicker((window, viewModel, _) =>
        {
            Assert.Equal(Visibility.Visible, window.InitialLoadingPanel.Visibility);
            window.RaiseEvent(new RoutedEventArgs(FrameworkElement.LoadedEvent, window));
            Assert.Empty(viewModel.FilteredApps);
            Assert.True(window.SearchTextBox.IsEnabled);
            Assert.False(window.SelectButton.IsEnabled);

            viewModel.SearchText = "music";
            inventory.SetResult([new("Video", "Video!App", "Video", "App"), new("Music", "Music!App", "Music", "App")]);
            TestPrivateAccess.RunTaskOnDispatcher(TestExecutionGuards.WaitUntilAsync(() => window.SelectButton.IsEnabled,
                "The preferred app did not become selectable after metadata loaded.", TimeSpan.FromSeconds(5)));

            Assert.Equal("Music!App", Assert.Single(viewModel.FilteredApps).AppUserModelId);
            Assert.Equal("Music!App", viewModel.SelectedAppUserModelId);
            Assert.Equal(Visibility.Collapsed, window.InitialLoadingPanel.Visibility);
            var escape = new KeyEventArgs(Keyboard.PrimaryDevice, new TestKeyboardSource(), 0, Key.Escape)
            { RoutedEvent = Keyboard.PreviewKeyDownEvent };
            SearchListNavigation.HandleKey(window.SearchTextBox, window.AppsList, escape, ModifierKeys.None);
            Assert.True(escape.Handled);
            Assert.Empty(viewModel.SearchText);
            Assert.Equal(2, viewModel.FilteredApps.Count);
            Assert.Equal("Music!App", viewModel.SelectedAppUserModelId);
        }, initialLoad: () => inventory.Task);
    }

    [Fact]
    public void RecycledIconContainer_ReleasesPendingWaitAndShowsTheNewAppsIcon()
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            WithPicker((window, _, _) =>
            {
                byte[] newIconBytes = CreateTestPngBytes(1, 1);
                var image = new Image
                {
                    DataContext = new AudioDeviceHelper.PackagedAppIdentity("Old", "Old!App", "Old", "App")
                    {
                        LoadIconBytes = () =>
                        {
                            started.SetResult();
                            release.Task.GetAwaiter().GetResult();
                            return newIconBytes;
                        }
                    }
                };
                Task oldRequest = TestPrivateAccess.InvokeNonPublicTask(window, "UpdateAppIconAsync", image);
                TestPrivateAccess.RunTaskOnDispatcher(started.Task);
                Assert.False(oldRequest.IsCompleted);
                image.DataContext = new AudioDeviceHelper.PackagedAppIdentity("New", "New!App", "New", "App")
                {
                    LoadIconBytes = () => newIconBytes,
                };
                TestPrivateAccess.RunTaskOnDispatcher(TestPrivateAccess.InvokeNonPublicTask(window, "UpdateAppIconAsync", image));
                TestPrivateAccess.RunTaskOnDispatcher(oldRequest);
                Assert.False(release.Task.IsCompleted);
                Assert.NotNull(image.Source);
            });
        }
        finally { release.TrySetResult(); }
    }

    [Fact]
    public void IconCache_EvictsOldestLoadersAndClearsOnReset()
    {
        WithPicker((window, _, _) =>
        {
            var loads = new int[66];
            var apps = Enumerable.Range(0, loads.Length).Select(index =>
                new AudioDeviceHelper.PackagedAppIdentity($"App {index}", $"App{index}!App", "Family", "App")
                {
                    LoadIconBytes = () =>
                    {
                        loads[index]++;
                        return null;
                    },
                }).ToArray();
            var image = new Image();
            void Show(int index)
            {
                image.DataContext = apps[index];
                TestPrivateAccess.RunTaskOnDispatcher(TestPrivateAccess.InvokeNonPublicTask(window, "UpdateAppIconAsync", image));
            }

            for (int i = 0; i < apps.Length; i++) Show(i);
            Show(64);
            Show(65);
            Assert.All(loads, count => Assert.Equal(1, count));
            Show(1);
            Assert.Equal(2, loads[1]);
            TestPrivateAccess.InvokeNonPublic(window, "ResetAppIcons");
            Show(65);
            Assert.Equal(2, loads[65]);
        });
    }

    private static byte[] CreateTestPngBytes(int width, int height)
    {
        byte[] pixels = new byte[width * height * 4];
        for (int index = 3; index < pixels.Length; index += 4) pixels[index] = 255;
        var bitmap = System.Windows.Media.Imaging.BitmapSource.Create(width, height, 96, 96, PixelFormats.Bgra32, null, pixels, width * 4);
        var encoder = new System.Windows.Media.Imaging.PngBitmapEncoder();
        encoder.Frames.Add(System.Windows.Media.Imaging.BitmapFrame.Create(bitmap));
        using var stream = new MemoryStream();
        encoder.Save(stream);
        return stream.ToArray();
    }

    [Fact]
    public void ClosingDuringRefresh_ReleasesTheAwaitBeforeInventoryCompletes()
    {
        var pending = new TaskCompletionSource<IReadOnlyList<AudioDeviceHelper.PackagedAppIdentity>>(TaskCreationOptions.RunContinuationsAsynchronously);
        try
        {
            WithPicker((window, _, dialogs) =>
            {
                NavigationCommands.Refresh.Execute(null, window);
                window.Close();
                TestPrivateAccess.RunTaskOnDispatcher(TestExecutionGuards.WaitUntilAsync(
                    () => !TestPrivateAccess.GetField<bool>(window, "_isRefreshing"),
                    "Closing the picker did not release its pending refresh", TimeSpan.FromSeconds(5)));
                Assert.False(pending.Task.IsCompleted);
                Assert.Empty(dialogs.Requests);
            }, () => pending.Task);
        }
        finally { pending.TrySetException(new InvalidOperationException("Late inventory failure")); }
    }

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public void SelectedRows_UseReadableTextAndIgnoreScrollbarDoubleClicks(AppTheme theme)
    {
        WithPicker((window, viewModel, _) =>
        {
            var list = (ListBox)window.FindName("AppsList");
            list.SelectedIndex = 0;
            list.UpdateLayout();
            var item = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(0));
            Assert.Equal("Music Player", System.Windows.Automation.AutomationProperties.GetName(item));
            Assert.Equal("Music!App", System.Windows.Automation.AutomationProperties.GetHelpText(item));
            TextBlock name = Assert.Single(WpfVisualTree.Descendants(item).OfType<TextBlock>(), text => text.Text == "Music Player");
            TextBlock appId = Assert.Single(WpfVisualTree.Descendants(item).OfType<TextBlock>(), text => text.Text == "Music!App");
            Color expected = ((SolidColorBrush)window.FindResource(SystemColors.HighlightTextBrushKey)).Color;
            Assert.Equal(expected, Assert.IsType<SolidColorBrush>(name.Foreground).Color);
            Assert.Equal(expected, Assert.IsType<SolidColorBrush>(appId.Foreground).Color);

            ScrollBar scrollbar = WpfVisualTree.Descendants(list).OfType<ScrollBar>().First();
            list.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            {
                RoutedEvent = Control.MouseDoubleClickEvent,
                Source = scrollbar,
            });
            Assert.Empty(viewModel.ConfirmedAppUserModelId);
            Assert.NotNull(viewModel.SelectedApp);

            FocusManager.SetFocusedElement(window, window.FindName("SearchTextBox") as IInputElement);
            window.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            {
                RoutedEvent = Mouse.PreviewMouseDownEvent,
                Source = list,
            });
            window.RaiseEvent(new MouseButtonEventArgs(Mouse.PrimaryDevice, 0, MouseButton.Left)
            {
                RoutedEvent = UIElement.PreviewMouseLeftButtonDownEvent,
                Source = list,
            });
            Assert.Null(viewModel.SelectedApp);
            Assert.Same(window, FocusManager.GetFocusedElement(window));
            Assert.False(((Button)window.FindName("SelectButton")).IsEnabled);
            Assert.Null(window.DialogResult);
        }, theme: theme);
    }

    [Fact]
    public void Refresh_DisablesConfirmationAndRetainsTheSelectedAppOnSuccess()
    {
        TaskCompletionSource<IReadOnlyList<AudioDeviceHelper.PackagedAppIdentity>> completion = new();
        int requests = 0;
        WithPicker((window, viewModel, dialogs) =>
        {
            viewModel.SearchText = "Musi";
            viewModel.TrySelectAppUserModelId("Music!App");
            NavigationCommands.Refresh.Execute(null, window);
            NavigationCommands.Refresh.Execute(null, window);
            Assert.Equal(1, requests);
            Assert.True(window.SearchTextBox.IsEnabled);
            window.SearchTextBox.Text = "Music";
            window.SearchTextBox.Select(1, 3);
            PumpDispatcher();
            Assert.Equal("Music", viewModel.SearchText);
            var select = (Button)window.FindName("SelectButton");
            Assert.False(select.IsEnabled);
            select.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
            Assert.Empty(viewModel.ConfirmedAppUserModelId);

            completion.SetResult([new("Music Player Updated", "Music!App", "Music", "App")]);
            PumpDispatcher();
            Assert.True(select.IsEnabled);
            Assert.Equal("Music", viewModel.SearchText);
            Assert.Equal("usi", window.SearchTextBox.SelectedText);
            Assert.Equal("Music Player Updated", viewModel.SelectedApp?.DisplayName);
            var list = (ListBox)window.FindName("AppsList");
            list.UpdateLayout();
            var updated = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(0));
            Assert.Equal("Music Player Updated", AutomationProperties.GetName(updated));
            Assert.Equal("Music!App", AutomationProperties.GetHelpText(updated));
            Assert.Contains(WpfVisualTree.Descendants(updated).OfType<TextBlock>(), text => text.Text == "Music Player Updated");
            Assert.Equal(viewModel.SelectedApp, list.SelectedItem);
            viewModel.ReplaceApps([new("Another app", "Other!App", "Other", "App"), new("Music Player Updated", "Music!App", "Music", "App")]);
            viewModel.SearchText = "";
            PumpDispatcher();
            Assert.Equal(2, list.Items.Count);
            Assert.Equal(viewModel.SelectedApp, list.SelectedItem);
            Assert.Equal("Music!App", viewModel.SelectedAppUserModelId);
            Assert.True(select.IsEnabled);
            viewModel.SearchText = "Other";
            PumpDispatcher();
            Assert.Null(list.SelectedItem);
            Assert.Null(viewModel.SelectedApp);
            Assert.False(select.IsEnabled);
            Assert.Empty(dialogs.Requests);
        }, () => { requests++; return completion.Task; });
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void RefreshFailure_PreservesExistingResultsAndDoesNotShowDialogsAfterClose(bool closeFirst)
    {
        TaskCompletionSource<IReadOnlyList<AudioDeviceHelper.PackagedAppIdentity>> completion = new();
        WithPicker((window, viewModel, dialogs) =>
        {
            viewModel.TrySelectAppUserModelId("Music!App");
            NavigationCommands.Refresh.Execute(null, window);
            if (closeFirst)
            {
                window.Close();
            }
            completion.SetException(new InvalidOperationException("Test inventory failure"));
            PumpDispatcher();
            Assert.Equal(closeFirst ? 0 : 1, dialogs.Requests.Count);
            if (closeFirst)
            {
                Assert.Empty(viewModel.FilteredApps);
                Assert.Empty(window.SelectedAppUserModelId);
            }
            else
            {
                Assert.Equal("Music!App", viewModel.SelectedAppUserModelId);
                Assert.True(((Button)window.FindName("SelectButton")).IsEnabled);
            }
        }, () => completion.Task);
    }

    private static void WithPicker(
        Action<PackagedAppPickerWindow, PackagedAppPickerViewModel, RecordingAppDialogService> action,
        Func<Task<IReadOnlyList<AudioDeviceHelper.PackagedAppIdentity>>>? refresh = null,
        AppTheme theme = AppTheme.Dark,
        Func<Task<IReadOnlyList<AudioDeviceHelper.PackagedAppIdentity>>>? initialLoad = null)
    {
        TestExecutionGuards.EnsureSharedWpfApplication();
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            Application application = Application.Current;
            ResourceDictionary originalResources = application.Resources;
            Window? originalMainWindow = application.MainWindow;
            ResourceDictionary resources = new() { ["BoolToVisibilityConverter"] = new BooleanToVisibilityConverter() };
            resources.MergedDictionaries.Add(new ResourceDictionary
            {
                Source = new Uri($"/AudioPilot;component/Themes/{theme}Theme.xaml", UriKind.Relative),
            });
            var viewModel = new PackagedAppPickerViewModel(initialLoad == null ? [new("Music Player", "Music!App", "Music", "App")] : []);
            var dialogs = new RecordingAppDialogService();
            PackagedAppPickerWindow? window = null;
            try
            {
                application.Resources = resources;
                window = new PackagedAppPickerWindow(viewModel, refresh ?? (() => Task.FromResult<IReadOnlyList<AudioDeviceHelper.PackagedAppIdentity>>([])),
                    dialogService: dialogs, initialLoad: initialLoad, preferredAppUserModelId: "Music!App");
                FrameworkElement content = Assert.IsType<FrameworkElement>(window.Content, exactMatch: false);
                content.Measure(new Size(424, 322));
                content.Arrange(new Rect(0, 0, 424, 322));
                content.UpdateLayout();
                PumpDispatcher();
                action(window, viewModel, dialogs);
            }
            finally
            {
                window?.Close();
                application.Resources = originalResources;
                application.MainWindow = originalMainWindow;
            }
        });
    }

    private static void PumpDispatcher() => Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
}
