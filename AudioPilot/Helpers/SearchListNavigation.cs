using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;

namespace AudioPilot.Helpers;

internal static class SearchListNavigation
{
    internal static ScrollViewer? FindScrollViewer(DependencyObject parent)
    {
        int count = VisualTreeHelper.GetChildrenCount(parent);
        for (int i = 0; i < count; i++)
        {
            var child = VisualTreeHelper.GetChild(parent, i);
            if (child is ScrollViewer viewer) return viewer;
            if (FindScrollViewer(child) is { } nested) return nested;
        }
        return null;
    }

    internal static void RestoreOffset(ListBox results, double offset, Func<bool> stillCurrent)
    {
        // Restore after ItemsSource binding and layout, before the next user scroll.
        _ = results.Dispatcher.InvokeAsync(() =>
        {
            if (!stillCurrent() || FindScrollViewer(results) is not { } scroll) return;
            results.UpdateLayout();
            scroll.ScrollToVerticalOffset(Math.Clamp(offset, 0, scroll.ScrollableHeight));
        }, DispatcherPriority.Loaded);
    }

    internal static void HandleKey(TextBox search, ListBox results, KeyEventArgs e, bool refreshing = false)
        => HandleKey(search, results, e, Keyboard.Modifiers, refreshing);

    internal static void HandleKey(TextBox search, ListBox results, KeyEventArgs e, ModifierKeys modifiers, bool refreshing = false)
    {
        if (modifiers != ModifierKeys.None) return;
        if (e.Key == Key.Escape && (search.Text.Length > 0 || e.IsRepeat))
        {
            if (!e.IsRepeat) search.Clear();
            e.Handled = true;
            return;
        }

        if (e.Key != Key.Down || refreshing || !results.IsEnabled || results.Items.Count == 0) return;
        if (results.SelectedIndex < 0) results.SelectedIndex = 0;
        results.ScrollIntoView(results.SelectedItem);
        results.UpdateLayout();
        if (results.ItemContainerGenerator.ContainerFromIndex(results.SelectedIndex) is ListBoxItem item) item.Focus();
        else results.Focus();
        e.Handled = true;
    }
}
