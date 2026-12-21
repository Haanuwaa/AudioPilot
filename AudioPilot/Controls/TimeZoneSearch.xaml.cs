using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using AudioPilot.Localization;
using AudioPilot.ViewModels;

namespace AudioPilot.Controls;

public partial class TimeZoneSearch : UserControl
{
    private readonly TimeZoneComboBox _owner;

    internal TimeZoneSearch(TimeZoneComboBox owner, ScrollViewer list)
    {
        _owner = owner;
        InitializeComponent();
        Original.Content = list;
        Matches.ItemTemplate = owner.ItemTemplate;
        MinWidth = MinimumSearchWidth;
    }

    private static double MinimumSearchWidth => Math.Min(320, SystemParameters.WorkArea.Width * 0.8);

    private void QueryChanged(object sender, TextChangedEventArgs e) => Filter();

    internal void Filter()
    {
        string query = Query.Text.Trim();
        bool active = query.Length != 0;
        // Keep the field still when the full list gives way to shorter matches.
        if (active && Matches.ItemsSource == null) MinWidth = Math.Max(MinWidth, ActualWidth);
        else if (!active) MinWidth = MinimumSearchWidth;
        Original.Visibility = active ? Visibility.Collapsed : Visibility.Visible;
        var localization = LocalizationContext.GetService(_owner);
        var results = active ? _owner.Items.OfType<ScheduleTimeZoneOption>()
            .Where(zone => TimeZoneComboBox.Matches(zone, zone.Display(localization), query)).ToArray() : null;
        if (results == null || Matches.ItemsSource is not ScheduleTimeZoneOption[] previous ||
            !previous.AsSpan().SequenceEqual(results))
            Matches.ItemsSource = results;
        Matches.Visibility = active && Matches.HasItems ? Visibility.Visible : Visibility.Collapsed;
        Empty.Visibility = active && !Matches.HasItems ? Visibility.Visible : Visibility.Collapsed;
        if (!Matches.HasItems) return;
        Matches.SelectedIndex = 0;
        // ScrollIntoView forces layout on every keystroke. Only reset a scrolled list.
        if (SearchListNavigation.FindScrollViewer(Matches) is { VerticalOffset: > 0 } viewer)
            viewer.ScrollToTop();
    }

    private void Highlight(int index)
    {
        Matches.SelectedIndex = Math.Clamp(index, 0, Matches.Items.Count - 1);
        Matches.ScrollIntoView(Matches.SelectedItem);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (e.Key == Key.Escape)
        {
            Close(null);
            e.Handled = true;
        }
        else if (Matches.ItemsSource != null && e.Key is Key.Down or Key.Up or Key.Enter)
        {
            e.Handled = true;
            if (!Matches.HasItems) return;
            if (e.Key == Key.Enter) Close(Matches.SelectedItem);
            else Highlight(Matches.SelectedIndex + (e.Key == Key.Down ? 1 : -1));
        }
        else base.OnPreviewKeyDown(e);
    }

    private void ChooseResult(object sender, MouseButtonEventArgs e)
    {
        if (e.OriginalSource is DependencyObject source && Matches.ContainerFromElement(source) is ListBoxItem item)
        {
            e.Handled = true;
            Close(item.Content);
        }
    }

    private void Close(object? item)
    {
        if (item is ScheduleTimeZoneOption zone && _owner.Items.Contains(zone))
            _owner.SetCurrentValue(Selector.SelectedItemProperty, zone);
        _owner.SetCurrentValue(ComboBox.IsDropDownOpenProperty, false);
        _owner.Focus();
    }
}
