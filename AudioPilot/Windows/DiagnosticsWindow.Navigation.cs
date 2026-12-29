using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace AudioPilot;

public partial class DiagnosticsWindow
{
    internal enum HealthTarget { Shortcuts, Audio, Routines, Settings, Logging, Recovery }

    internal sealed record HealthRow(string Key, string Value, HealthTarget Destination, string? SpokenValue = null)
    {
        public string HelpText => SpokenValue ?? Value;
    }

    private SettingsFindController? _sectionFind;
    private ScrollViewer CurrentSectionViewer => AutomationTab.IsChecked == true ? AutomationScrollViewer
        : SystemTab.IsChecked == true ? SystemScrollViewer : HealthScrollViewer;

    private void SetTabTitle(RadioButton tab, string key, int count)
    {
        string label = _localization[key];
        // PopulateReport also runs on language change. Replace the initial plain-label
        // binding so its later notification cannot overwrite a freshly translated count.
        tab.Content = count > 0 ? _localization.FormatKey("Diag_SectionCount", label, count) : label;
    }

    private void Section_Checked(object sender, RoutedEventArgs e)
    {
        CloseFind();
        HealthScrollViewer.Visibility = sender == OverviewTab ? Visibility.Visible : Visibility.Collapsed;
        ActivityPage.Visibility = sender == ActivityTab ? Visibility.Visible : Visibility.Collapsed;
        FindButton.Visibility = sender == ActivityTab ? Visibility.Collapsed : Visibility.Visible;
        AutomationScrollViewer.Visibility = sender == AutomationTab ? Visibility.Visible : Visibility.Collapsed;
        SystemScrollViewer.Visibility = sender == SystemTab ? Visibility.Visible : Visibility.Collapsed;
    }

    private void Window_PreviewKeyDown(object sender, KeyEventArgs e) => HandleNavigationKey(e, Keyboard.Modifiers);

    internal void HandleNavigationKey(KeyEventArgs e, ModifierKeys modifiers)
    {
        if (SectionNavigation.Select(e, modifiers, OverviewTab, ActivityTab, AutomationTab, SystemTab))
        {
            UpdateFindStatus();
            return;
        }
        if (modifiers == ModifierKeys.Control) return;
        if (modifiers == ModifierKeys.None && e.OriginalSource is RadioButton current
            && e.Key is Key.Left or Key.Right or Key.Home or Key.End)
        {
            RadioButton[] tabs = current == OperationsMode || current == LiveMode
                ? [OperationsMode, LiveMode] : [OverviewTab, ActivityTab, AutomationTab, SystemTab];
            int index = Array.IndexOf(tabs, current);
            if (index < 0) return;
            int next = e.Key switch
            {
                Key.Home => 0,
                Key.End => tabs.Length - 1,
                _ when (e.Key == Key.Left) != (current.FlowDirection == FlowDirection.RightToLeft) =>
                    (index + tabs.Length - 1) % tabs.Length,
                _ => (index + 1) % tabs.Length,
            };
            tabs[next].IsChecked = true;
            tabs[next].Focus();
        }
        else if (e.Key == Key.Escape && FindBar.Visibility == Visibility.Visible) CloseFindAndFocusTab();
        else if (e.Key == Key.Escape && LiveSearch.IsKeyboardFocused && LiveSearch.Text.Length > 0) LiveSearch.Clear();
        else if (e.Key == Key.Enter && LiveSearch.IsKeyboardFocused && LiveList.Items.Count > 0)
        {
            LiveList.SelectedIndex = 0;
            LiveList.ScrollIntoView(LiveList.SelectedItem);
            LiveList.UpdateLayout();
            (LiveList.ItemContainerGenerator.ContainerFromIndex(0) as ListBoxItem)?.Focus();
        }
        else if (e.Key == Key.Escape && ActivitySearch.IsKeyboardFocused && ActivitySearch.Text.Length > 0) ActivitySearch.Clear();
        else if ((e.Key == Key.Enter && SectionSearch.IsKeyboardFocused || e.Key == Key.F3 && _sectionFind != null)
            && modifiers is ModifierKeys.None or ModifierKeys.Shift)
            _sectionFind?.Move(modifiers == ModifierKeys.Shift ? -1 : 1);
        else if (e.Key == Key.Enter && ActivitySearch.IsKeyboardFocused && OperationsList.SelectedItem is { } item)
        {
            OperationsList.ScrollIntoView(item);
            OperationsList.UpdateLayout();
            (OperationsList.ItemContainerGenerator.ContainerFromItem(item) as ListBoxItem)?.Focus();
        }
        else return;
        e.Handled = true;
        UpdateFindStatus();
    }

    private void Find_Executed(object sender, ExecutedRoutedEventArgs e)
    {
        if (ActivityTab.IsChecked == true)
        {
            var search = LiveMode.IsChecked == true ? LiveSearch : ActivitySearch;
            search.Focus();
            search.SelectAll();
            return;
        }

        var viewer = CurrentSectionViewer;
        _sectionFind ??= new((FrameworkElement)viewer.Content, viewer, includeReadOnlyValues: true,
            searchableList: viewer == AutomationScrollViewer ? new(RoutineActivityList, item =>
                item is DiagnosticsRoutine routine ? $"{routine.Title(_localization)} {routine.Description(_localization)}" : string.Empty) : null);
        FindBar.Visibility = Visibility.Visible;
        SectionSearch.Focus();
        SectionSearch.SelectAll();
    }

    private void CloseFind()
    {
        _sectionFind?.Dispose();
        _sectionFind = null;
        SectionSearch.Clear();
        UpdateFindStatus();
        FindBar.Visibility = Visibility.Collapsed;
    }

    private void CloseFindAndFocusTab()
    {
        CloseFind();
        (AutomationTab.IsChecked == true ? AutomationTab : SystemTab.IsChecked == true ? SystemTab : OverviewTab).Focus();
    }

    private void CloseFind_Click(object sender, RoutedEventArgs e) => CloseFindAndFocusTab();

    private void UpdateFindStatus()
    {
        FindStatus.Text = string.IsNullOrWhiteSpace(SectionSearch.Text) ? string.Empty : _sectionFind?.Status;
        FindPrevious.IsEnabled = FindNext.IsEnabled = _sectionFind?.HasMatches == true;
    }

    private void FindPrevious_Click(object sender, RoutedEventArgs e)
    {
        _sectionFind?.Move(-1);
        UpdateFindStatus();
    }

    private void FindNext_Click(object sender, RoutedEventArgs e)
    {
        _sectionFind?.Move(1);
        UpdateFindStatus();
    }

    private void SectionSearch_TextChanged(object sender, TextChangedEventArgs e) => RefreshSectionSearch();

    private void RefreshSectionSearch()
    {
        if (_sectionFind == null) return;
        CurrentSectionViewer.UpdateLayout();
        _sectionFind.Search(SectionSearch.Text);
        UpdateFindStatus();
    }

    private void ActivitySplit_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool wide = e.NewSize.Width >= 550;
        OperationsHint.Visibility = wide && _lastReport?.Operations is { Count: > 0 } ? Visibility.Visible : Visibility.Collapsed;
        DetailColumn.Width = wide ? new(1, GridUnitType.Star) : new(0);
        DetailRow.Height = wide ? new(0) : new(1.1, GridUnitType.Star);
        Grid.SetColumn(OperationDetails, wide ? 1 : 0);
        Grid.SetRow(OperationDetails, wide ? 0 : 1);
        OperationsList.Margin = wide ? new(0, 0, 12, 0) : new(0, 0, 0, 8);
    }

    private void ViewActivity_Click(object sender, RoutedEventArgs e)
    {
        OperationsMode.IsChecked = true;
        ActivityTab.IsChecked = true;
        HistoryFilter.SelectedIndex = 0;
        ActivitySearch.Clear();
        if (sender is FrameworkElement { DataContext: DiagnosticsOperation operation })
            OperationsList.SelectedItem = operation;
        if (OperationsList.SelectedItem is { } item) OperationsList.ScrollIntoView(item);
        if (!OperationsList.Focus()) ActivitySearch.Focus();
    }

    private void OpenStatus_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: HealthRow row }) return;
        var heading = row.Destination switch
        {
            HealthTarget.Shortcuts => HotkeyHeading,
            HealthTarget.Audio => AudioHeading,
            HealthTarget.Routines => RoutineHeading,
            HealthTarget.Settings => SettingsHeading,
            HealthTarget.Logging => LoggingHeading,
            _ => RecoveryHeading,
        };
        (heading == HotkeyHeading || heading == RoutineHeading ? AutomationTab : SystemTab).IsChecked = true;
        var viewer = CurrentSectionViewer;
        viewer.UpdateLayout();
        heading.Focus();
        viewer.ScrollToVerticalOffset(heading.TranslatePoint(new Point(), (UIElement)viewer.Content).Y);
    }

    private void ReviewOperation_Click(object sender, RoutedEventArgs e)
    {
        if (OperationsList.SelectedItem is DiagnosticsOperation { RoutineId: { Length: > 0 } id }) ReviewTarget(new(2, RoutineId: id));
    }

    private void OpenRoutines_Click(object sender, RoutedEventArgs e) => ReviewTarget(new(2));
    private void ReviewAttention_Click(object sender, RoutedEventArgs e) => ReviewTarget(new(2, NeedsAttention: true));
    private void OpenSettings_Click(object sender, RoutedEventArgs e) => ReviewTarget(new(3));
    private void OpenLogging_Click(object sender, RoutedEventArgs e) => ReviewTarget(new(3, "Log level"));
    private void OpenShortcuts_Click(object sender, RoutedEventArgs e) => ReviewTarget(new(3, "Global shortcuts"));
}
