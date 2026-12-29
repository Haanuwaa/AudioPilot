using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.Tests.Helpers;
using AudioPilot.ViewModels;
using NAudio.CoreAudioApi;

namespace AudioPilot.Tests.Windows;

[Collection("WpfApplicationIsolation")]
public sealed class ListManagerWindowTests
{
    private static void Drain() => Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);

    [VisualIntegrationFact]
    [Trait(TestCategories.Name, TestCategories.Integration)]
    [Trait(TestCategories.Name, TestCategories.VisualWpf)]
    public Task ReorderRestoresTheMovedRowWithoutTakingFocusBackFromSearch() =>
        SharedStaDispatcherHost.RunAsync(() => WpfWindowLayout.WithResources(AppTheme.Dark, async () =>
        {
            using var workspace = new TestSettingsWorkspace(nameof(ListManagerWindowTests));
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher);
            var routines = harness.ViewModel.Routines;
            var moved = new AudioRoutine { Name = "Second", OutputVolumePercent = 30 };
            routines.Add(new() { Name = "First", OutputVolumePercent = 20 });
            routines.Add(moved);
            harness.ViewModel.SelectedRoutineIndex = 1;
            var window = new ListManagerWindow(harness.ViewModel, harness.Audio, ListManagerMode.Routines, TestContext.Current.CancellationToken);
            try
            {
                TestWindowFactory.ShowWindowForFocusTest(window);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var rows = window.Rows;
                ListBoxItem SelectedRow() => Assert.IsType<ListBoxItem>(rows.ItemContainerGenerator.ContainerFromItem(rows.SelectedItem));
                Assert.True(SelectedRow().Focus());
                window.MoveUpMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Same(moved, routines[0]);
                Assert.Same(SelectedRow(), Keyboard.FocusedElement);

                window.MoveDownMenuItem.RaiseEvent(new RoutedEventArgs(MenuItem.ClickEvent));
                Assert.True(window.SearchBox.Focus());
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Same(moved, routines[1]);
                Assert.Same(moved, Assert.IsType<ListManagerRow>(rows.SelectedItem).Item);
                Assert.True(window.SearchBox.IsKeyboardFocused);

                Assert.True(SelectedRow().Focus());
                routines.Remove(moved);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Empty(rows.SelectedItems);
                Assert.False(window.RemoveButton.IsEnabled);
                Assert.True(rows.IsKeyboardFocusWithin);
            }
            finally
            {
                window.Close();
                window.Detach();
            }
        }));

    [Fact]
    public void FullListOpensAtSelectedRoutineAndClockTicksKeepTheSearchCache()
    {
        TestExecutionGuards.EnsureSharedWpfApplication();
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var application = Application.Current;
            ResourceDictionary previous = application.Resources;
            var previousMain = application.MainWindow;
            application.Resources = new ResourceDictionary { Source = new Uri("/AudioPilot;component/Themes/DarkTheme.xaml", UriKind.Relative) };
            using var workspace = new TestSettingsWorkspace(nameof(ListManagerWindowTests));
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher);
            var routine = new AudioRoutine { Name = "Scheduled", OutputVolumePercent = 30, TriggerKind = RoutineTriggerKind.Scheduled };
            harness.ViewModel.Routines.Add(new() { Name = "Other", OutputVolumePercent = 20 });
            harness.ViewModel.Routines.Add(routine);
            harness.ViewModel.SelectedRoutineIndex = 1;
            var window = new ListManagerWindow(harness.ViewModel, harness.Audio, ListManagerMode.Routines, TestContext.Current.CancellationToken);
            try
            {
                TestWindowFactory.ShowWindowForLayoutTest(window);
                Drain();
                var rows = (ListBox)window.FindName("Rows");
                WpfVisualAssertions.SelectedOptionName(window.FilterBox, harness.ViewModel.Localization["Manage_AllRoutines"]);
                Assert.Equal(harness.ViewModel.Localization["Manage_AllRoutines"], window.FilterBox.Text);
                Assert.Same(routine, Assert.IsType<ListManagerRow>(rows.SelectedItem).Item);
                string SelectedName() => AutomationProperties.GetName(
                    Assert.IsType<ListBoxItem>(rows.ItemContainerGenerator.ContainerFromItem(rows.SelectedItem)));
                Assert.Equal(routine.Name, SelectedName());
                window.SearchBox.Text = "  ";
                Drain();
                Assert.Equal(routine.Name, SelectedName());
                // Changing the view can leave the same items in the same order.
                window.SortBox.SelectedIndex = 1;
                Drain();
                Assert.Equal(routine.DisplayName, SelectedName());
                window.SortBox.SelectedIndex = 0;
                window.FilterBox.SelectedIndex = 1;
                Drain();
                WpfVisualAssertions.SelectedOptionName(window.FilterBox, harness.ViewModel.Localization["Manage_Enabled"]);
                Assert.Equal(harness.ViewModel.Localization["Manage_Enabled"], window.FilterBox.Text);
                Assert.Equal(routine.DisplayName, SelectedName());
                window.FilterBox.SelectedIndex = 0;
                Drain();
                Assert.Equal(routine.Name, SelectedName());
                var clock = TestPrivateAccess.GetField<DispatcherTimer>(window, "_routineDetailsTimer");
                Assert.True(clock.IsEnabled);
                window.SearchBox.Text = "30%";
                Drain();
                Assert.Equal(routine.DisplayName, SelectedName());
                var cache = TestPrivateAccess.GetField<Dictionary<AudioRoutine, string[]>>(window, "_routineSearchSummaries");
                routine.RefreshLastRunStatusText();
                Drain();
                Assert.Same(cache, TestPrivateAccess.GetField<Dictionary<AudioRoutine, string[]>>(window, "_routineSearchSummaries"));
                window.SearchBox.Clear();
                Drain();
                Assert.Equal(routine.Name, SelectedName());
                rows.UnselectAll();
                Assert.False(clock.IsEnabled);
            }
            finally
            {
                window.Close();
                window.Detach();
                application.Resources = previous;
                application.MainWindow = previousMain;
            }
        });
    }

    [Fact]
    public void RoutineCheckDiscardsStaleResults_AndClosingCancelsPendingCheck()
    {
        TestExecutionGuards.EnsureSharedWpfApplication();
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var application = Application.Current;
            ResourceDictionary previous = application.Resources;
            Window? previousMain = application.MainWindow;
            application.Resources = new ResourceDictionary { Source = new Uri("/AudioPilot;component/Themes/DarkTheme.xaml", UriKind.Relative) };
            using var workspace = new TestSettingsWorkspace(nameof(ListManagerWindowTests));
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher);
            var routine = new AudioRoutine { Name = "Manual", OutputVolumePercent = 50 };
            harness.ViewModel.Routines.Add(routine);
            TaskCompletionSource<RoutineReadinessResult> pending = new();
            CancellationToken checkToken = default;
            AudioRoutine? checkedDraft = null;
            var window = new ListManagerWindow(harness.ViewModel, harness.Audio, ListManagerMode.Routines,
                TestContext.Current.CancellationToken, checkRoutine: (draft, token) =>
                {
                    checkedDraft = draft;
                    checkToken = token;
                    return pending.Task;
                });
            try
            {
                TestWindowFactory.ShowWindowForLayoutTest(window);
                Drain();
                var rows = (ListBox)window.FindName("Rows");
                window.SearchBox.Text = "50%";
                Assert.Single(rows.Items);
                routine.OutputVolumePercent = 45;
                Drain();
                Assert.Empty(rows.Items);
                window.SearchBox.Text = "45%";
                Assert.Single(rows.Items);
                window.SearchBox.Clear();
                routine.OutputVolumePercent = 50;
                Drain();
                rows.SelectedIndex = 0;
                var history = (Expander)window.FindName("RoutineHistory");
                Assert.Equal(Visibility.Visible, history.Visibility);
                history.IsExpanded = true;
                var historyText = (TextBox)window.FindName("RoutineHistoryText");
                Assert.Equal(harness.ViewModel.Localization["History_Empty"], historyText.Text);
                history.IsExpanded = false;
                Assert.Empty(historyText.Text);
                var check = (Button)window.FindName("CheckButton");
                var run = (Button)window.FindName("RunButton");
                var result = (TextBlock)window.FindName("ReadinessText");
                Assert.True(run.Command.CanExecute(run.CommandParameter));
                Assert.Same(routine, run.CommandParameter);
                check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.NotSame(routine, checkedDraft);
                Assert.Equal(50, checkedDraft!.OutputVolumePercent);
                Assert.False(check.IsEnabled);
                routine.OutputVolumePercent = 60;
                pending.SetResult(new(DateTimeOffset.UtcNow, true, "ready", []));
                Drain();
                Assert.Equal(Visibility.Collapsed, result.Visibility);
                Assert.True(check.IsEnabled);

                pending = new();
                check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                pending.SetResult(new(DateTimeOffset.UtcNow, true, "ready", []));
                Drain();
                Assert.Equal(Visibility.Visible, result.Visibility);
                Assert.Contains("Ready", result.Text, StringComparison.OrdinalIgnoreCase);
                harness.ViewModel.Localization.SetLanguage("es");
                Drain();
                Assert.Contains(harness.ViewModel.Localization["Routine_Ready"], result.Text, StringComparison.Ordinal);
                Assert.Equal(60, routine.OutputVolumePercent);
                routine.Enabled = false;
                Drain();
                Assert.Equal(Visibility.Collapsed, result.Visibility);
                Assert.False(run.Command.CanExecute(run.CommandParameter));
                routine.Enabled = true;
                Drain();

                var other = new AudioRoutine { Name = "Other manual", OutputVolumePercent = 30 };
                harness.ViewModel.Routines.Add(other);
                Drain();
                pending = new();
                check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                rows.SelectedItems.Add(rows.Items.OfType<ListManagerRow>().Single(row => ReferenceEquals(row.Item, other)));
                pending.SetResult(new(DateTimeOffset.UtcNow, true, "ready", []));
                Drain();
                Assert.Equal(2, rows.SelectedItems.Count);
                Assert.Equal(Visibility.Collapsed, result.Visibility);
                rows.SelectedItems.Clear();
                rows.SelectedIndex = 0;

                pending = new();
                check.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.Close();
                Assert.True(checkToken.IsCancellationRequested);
                pending.SetException(new InvalidOperationException("Late read failure"));
                Drain();
                Assert.False(window.IsVisible);
                harness.ViewModel.BeginRuntimeShutdown();
                Assert.False(run.Command.CanExecute(routine));

            }
            finally
            {
                window.Close();
                application.Resources = previous;
                application.MainWindow = previousMain;
            }
        });
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void DeviceManager_OpensAtRequestedEntry_RefreshesAnyRole_AndDisablesSaveDuringShutdown(bool output)
    {
        TestExecutionGuards.EnsureSharedWpfApplication();
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var application = Application.Current;
            ResourceDictionary previousResources = application.Resources;
            Window? previousMain = application.MainWindow;
            application.Resources = new ResourceDictionary
            {
                Source = new Uri("/AudioPilot;component/Themes/DarkTheme.xaml", UriKind.Relative),
            };
            using var workspace = new TestSettingsWorkspace(nameof(ListManagerWindowTests));
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher);
            harness.ViewModel.Routines.Add(new AudioRoutine { Id = "routine", Name = "Routine", OutputVolumePercent = 50 });
            var cycle = output ? harness.ViewModel.OutputCycleDevices : harness.ViewModel.InputCycleDevices;
            for (int index = 0; index < 24; index++)
                cycle.Add(new CycleDevice { Id = $"device-{index}", Name = $"Device {index}" });
            cycle[23].StableId = "last-device";

            Task<ListManagerDeviceInventory> read = Task.FromResult(new ListManagerDeviceInventory([cycle[23]],
                new Dictionary<Role, string> { [Role.Communications] = "device-23" }, []));
            var window = new ListManagerWindow(harness.ViewModel, harness.Audio, output ? ListManagerMode.Output : ListManagerMode.Input,
                TestContext.Current.CancellationToken, initialDeviceId: "device-23", readDevices: _ => read);
            try
            {
                TestWindowFactory.ShowWindowForLayoutTest(window);
                Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
                window.UpdateLayout();
                var rows = Assert.IsType<ListBox>(window.FindName("Rows"));
                Assert.Same(cycle[23], Assert.IsType<ListManagerRow>(rows.SelectedItem).Item);
                Assert.NotNull(rows.ItemContainerGenerator.ContainerFromIndex(23));
                Assert.True(((Button)window.FindName("TestButton")).IsEnabled);
                Assert.True(((Button)window.FindName("SetDefaultButton")).IsEnabled);

                var status = Assert.IsType<TextBlock>(window.FindName("DetailStatus"));
                var details = Assert.IsType<ItemsControl>(window.FindName("Details"));
                Assert.Equal("Connected", status.Text);
                Assert.Equal(new ListManagerDetail("Windows default roles", "Communications"), Assert.Single(details.Items.OfType<ListManagerDetail>()));

                // Output policy badges, clamped cap safety, live PropertyChanged sync, and Windows settings button.
                Assert.Equal(Visibility.Collapsed, status.Visibility);
                Assert.True(window.MoreButton.IsEnabled);
                Assert.Equal(Visibility.Collapsed, window.ExportRoutineItem.Visibility);
                Assert.Equal(output ? Visibility.Visible : Visibility.Collapsed, window.VolumeCapItem.Visibility);
                Assert.True(window.WindowsDeviceSettingsItem.IsEnabled);
                window.Width = window.MinWidth;
                window.Height = window.MinHeight;
                window.UpdateLayout();
                Assert.Equal("_Add…", window.AddButton.Content);
                Assert.Equal(window.AddButton.TranslatePoint(new Point(), window).Y, window.MoveButton.TranslatePoint(new Point(), window).Y);
                Assert.InRange(window.DetailViewport.ScrollableHeight, 0, 1);
                window.Width = 800;
                window.Height = 560;
                window.UpdateLayout();
                cycle[23].MaxVolumePercent = null;
                cycle[23].StereoBalancePercent = -25;
                ProjectPendingRows();
                var selectedRow = Assert.IsType<ListManagerRow>(rows.SelectedItem);
                if (output)
                {
                    Assert.Null(selectedRow.MaxVolumePercent);
                    Assert.Equal(-25, selectedRow.StereoBalancePercent);
                    Assert.Contains("L 25%", selectedRow.TitlePresentation(harness.ViewModel.Localization), StringComparison.Ordinal);
                    Assert.Contains(details.Items.OfType<ListManagerDetail>(), item => item.Label == "L/R balance" && item.Text == "L 25%");
                    cycle[23].MaxVolumePercent = 80m;
                    ProjectPendingRows();
                    selectedRow = Assert.IsType<ListManagerRow>(rows.SelectedItem);
                    Assert.Equal(80m, selectedRow.MaxVolumePercent);
                    Assert.Contains("Max 80%, L 25%", selectedRow.TitlePresentation(harness.ViewModel.Localization), StringComparison.Ordinal);
                    Assert.Equal($"{selectedRow.Name} (Max 80%, L 25%)", selectedRow.NameWithBadgesPresentation(harness.ViewModel.Localization));
                    Assert.Contains(details.Items.OfType<ListManagerDetail>(), item => item.Label == "Volume cap" && item.Text == "Max 80%");
                }
                else
                {
                    Assert.Null(selectedRow.MaxVolumePercent);
                    Assert.Null(selectedRow.StereoBalancePercent);
                    Assert.DoesNotContain("L 25%", selectedRow.TitlePresentation(harness.ViewModel.Localization), StringComparison.Ordinal);
                }
                cycle[23].MaxVolumePercent = null;
                cycle[23].StereoBalancePercent = null;
                ProjectPendingRows();

                var switchFeedback = (TextBlock)window.FindName("DeviceSwitchFeedbackText");
                Assert.Equal(Visibility.Collapsed, switchFeedback.Visibility);
                TestPrivateAccess.InvokeNonPublic(harness.ViewModel, "SetDeviceSwitchFeedback", output,
                    new LocalizedText("Device_SwitchUnavailable", "Desk headset"));
                ProjectPendingRows();
                Assert.Equal(Visibility.Visible, switchFeedback.Visibility);
                Assert.Contains("Device unavailable", switchFeedback.Text, StringComparison.Ordinal);
                harness.ViewModel.Localization.SetLanguage("es");
                ProjectPendingRows();
                Assert.Contains("Dispositivo no disponible", switchFeedback.Text, StringComparison.Ordinal);
                harness.ViewModel.Localization.SetLanguage("en");
                TestPrivateAccess.InvokeNonPublic(harness.ViewModel, "SetDeviceSwitchFeedback", output, null);
                ProjectPendingRows();
                Assert.Equal(Visibility.Collapsed, switchFeedback.Visibility);

                read = Task.FromResult(new ListManagerDeviceInventory([new CycleDevice { Id = "reconnected", Name = "Device 23", StableId = "last-device" }], new Dictionary<Role, string>(), []));
                RefreshAndProject();
                Assert.Equal("reconnected", Assert.IsType<CycleDevice>(TestPrivateAccess.InvokeNonPublic(window, "ResolveActionDevice")).Id);

                var add = Assert.IsType<Button>(window.FindName("AddButton"));
                var view = Assert.IsType<ComboBox>(window.FindName("FilterBox"));
                var empty = Assert.IsType<TextBlock>(window.FindName("EmptyText"));
                double normalHeight = window.Height;
                double minHeight = window.MinHeight;
                window.MinHeight = 0;
                window.Height = 312;
                window.UpdateLayout();
                Assert.True(window.ListViewport.ScrollableHeight > 0);
                Assert.True(rows.ActualHeight >= 50);
                window.Height = normalHeight;
                window.MinHeight = minHeight;
                window.UpdateLayout();
                Assert.Equal(0, window.ListViewport.ScrollableHeight);
                Assert.Equal("_Add devices…", add.Content);
                add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(3, view.SelectedIndex);
                Assert.Equal("_Add selected", add.Content);
                Assert.Equal(Visibility.Collapsed, window.MoveButton.Visibility);
                Assert.Equal(Visibility.Collapsed, window.RemoveButton.Visibility);
                Assert.Equal("No devices available to add.", empty.Text);

                var removed = new CycleDevice { Id = "disconnected", Name = "Disconnected device" };
                read = Task.FromResult(new ListManagerDeviceInventory([removed], new Dictionary<Role, string>(), []));
                RefreshAndProject();
                rows.SelectedIndex = 0;
                Assert.Same(removed, Assert.IsType<ListManagerRow>(rows.SelectedItem).Item);
                Assert.True(add.IsEnabled);

                read = Task.FromResult(new ListManagerDeviceInventory([removed], new Dictionary<Role, string>(), [], IsComplete: false));
                RefreshAndProject();
                Assert.False(add.IsEnabled);
                Assert.Contains("Some device status is unavailable", Assert.IsType<TextBlock>(window.FindName("CountText")).Text, StringComparison.Ordinal);
                Assert.Equal(Visibility.Visible, Assert.IsType<Button>(window.FindName("RefreshStatusButton")).Visibility);
                add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.DoesNotContain(cycle, device => device.Id == removed.Id);

                read = Task.FromException<ListManagerDeviceInventory>(new InvalidOperationException("Device inventory unavailable"));
                RequestRefresh();
                add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.DoesNotContain(cycle, device => device.Id == removed.Id);
                Assert.IsType<Task>(TestPrivateAccess.InvokeNonPublic(window, "RefreshDevicesAsync"), exactMatch: false).GetAwaiter().GetResult();
                Assert.Same(removed, Assert.IsType<ListManagerRow>(rows.SelectedItem).Item);
                add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.DoesNotContain(cycle, device => device.Id == removed.Id);
                ProjectPendingRows();
                Assert.False(((Button)window.FindName("TestButton")).IsEnabled);
                Assert.False(((Button)window.FindName("SetDefaultButton")).IsEnabled);
                Assert.Contains("status is unavailable", empty.Text, StringComparison.Ordinal);

                var replacement = new CycleDevice { Id = "replacement", Name = "Replacement device", StableId = "replacement-stable" };
                read = Task.FromResult(new ListManagerDeviceInventory([replacement], new Dictionary<Role, string>(), []));
                RefreshAndProject();
                rows.SelectedIndex = 0;
                Assert.True(add.IsEnabled);
                add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(0, view.SelectedIndex);
                var added = cycle[^1];
                Assert.Equal((replacement.Id, replacement.Name, replacement.StableId), (added.Id, added.Name, added.StableId));
                Assert.NotSame(replacement, added);

                rows.SelectedItems.Clear();
                rows.SelectedItems.Add(rows.Items[0]);
                rows.SelectedItems.Add(rows.Items[^1]);
                var remove = Assert.IsType<Button>(window.FindName("RemoveButton"));
                Assert.True(remove.IsEnabled);
                remove.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(23, cycle.Count);
                Assert.DoesNotContain(cycle, device => device.Id is "device-0" or "replacement");
                Assert.Equal(Enumerable.Range(1, cycle.Count), cycle.Select(device => device.DisplayOrder));

                // Multi-select add in "Available to add" adds multiple devices at once and stays on Available to add if more remain.
                var extraA = new CycleDevice { Id = "extra-a", Name = "Extra A" };
                var extraB = new CycleDevice { Id = "extra-b", Name = "Extra B" };
                var extraC = new CycleDevice { Id = "extra-c", Name = "Extra C" };
                var extraD = new CycleDevice { Id = "extra-d", Name = "Other D" };
                read = Task.FromResult(new ListManagerDeviceInventory([extraA, extraB, extraC, extraD], new Dictionary<Role, string>(), []));
                view.SelectedIndex = 3;
                RefreshAndProject();
                Assert.Equal(4, rows.Items.Count);
                rows.SelectedItems.Clear();
                rows.SelectedItems.Add(rows.Items[0]);
                rows.SelectedItems.Add(rows.Items[1]);
                Assert.True(add.IsEnabled);
                add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ProjectPendingRows();
                Assert.Contains(cycle, d => d.Id == "extra-a");
                Assert.Contains(cycle, d => d.Id == "extra-b");
                Assert.DoesNotContain(cycle, d => d.Id == "extra-c");
                Assert.Equal(3, view.SelectedIndex);
                Assert.Equal(2, rows.Items.Count);

                // Adding the last search-matched available device clears search so remaining available devices appear.
                var search = Assert.IsType<TextBox>(window.FindName("SearchBox"));
                search.Text = "Extra C";
                TestPrivateAccess.InvokeNonPublic(window, "ProjectRows");
                Assert.Single(rows.Items);
                rows.SelectedIndex = 0;
                add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                ProjectPendingRows();
                Assert.Contains(cycle, d => d.Id == "extra-c");
                Assert.Equal(3, view.SelectedIndex);
                Assert.Equal(string.Empty, search.Text);
                Assert.Single(rows.Items);

                // Disabled Move button explains why reordering is unavailable when filtered, without circular binding errors.
                var move = Assert.IsType<Button>(window.FindName("MoveButton"));
                Assert.Contains("Clear search, filter, and sort to reorder", System.Windows.Automation.AutomationProperties.GetHelpText(move), StringComparison.Ordinal);
                WpfVisualAssertions.NoBindingErrors((FrameworkElement)window.Content);

                view.SelectedIndex = 0;
                cycle.Clear();
                TestPrivateAccess.InvokeNonPublic(window, "ProjectRows");
                Assert.StartsWith("No devices in the switch order.", empty.Text, StringComparison.Ordinal);

                var onRoleChanged = TestPrivateAccess.GetField<Action<DataFlow, Role, string?>>(harness.Audio, "DefaultRoleChanged");
                onRoleChanged(output ? DataFlow.Capture : DataFlow.Render, Role.Communications, "other");
                Assert.Equal(0, TestPrivateAccess.GetField<int>(window, "_refreshRequested"));
                onRoleChanged(output ? DataFlow.Render : DataFlow.Capture, Role.Communications, "device-23");
                Assert.Equal(1, TestPrivateAccess.GetField<int>(window, "_refreshRequested"));

                var save = Assert.IsType<Button>(window.FindName("SaveButton"));
                Assert.True(save.IsEnabled);
                Assert.True(harness.ViewModel.SaveRoutinesCommand.CanExecute(null));
                harness.ViewModel.BeginRuntimeShutdown();
                Assert.False(save.Command.CanExecute(null));
                Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
                Assert.False(save.IsEnabled);
                Assert.False(harness.ViewModel.SaveRoutinesCommand.CanExecute(null));

                void RequestRefresh() => NavigationCommands.Refresh.Execute(null, window);

                void ProjectPendingRows() => Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);

                void RefreshAndProject()
                {
                    RequestRefresh();
                    ProjectPendingRows();
                }
            }
            finally
            {
                window.Close();
                application.Resources = previousResources;
                application.MainWindow = previousMain;
            }
        });
    }
}
