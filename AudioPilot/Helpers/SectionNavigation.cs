using System.Windows.Controls;
using System.Windows.Input;

namespace AudioPilot.Helpers;

internal static class SectionNavigation
{
    internal static int? Target(Key key, ModifierKeys modifiers, int current, int count)
    {
        if (count <= 0) return null;
        if (key == Key.Tab && (modifiers == ModifierKeys.Control || modifiers == (ModifierKeys.Control | ModifierKeys.Shift)))
            return (current + (modifiers == ModifierKeys.Control ? 1 : count - 1)) % count;
        if (modifiers != ModifierKeys.Control) return null;
        int index = key switch
        {
            >= Key.D1 and <= Key.D9 => key - Key.D1,
            >= Key.NumPad1 and <= Key.NumPad9 => key - Key.NumPad1,
            _ => -1,
        };
        return index >= 0 && index < count ? index : null;
    }

    // Use the existing checked handlers so keyboard and pointer navigation stay in sync.
    internal static bool Select(KeyEventArgs e, ModifierKeys modifiers, params ReadOnlySpan<RadioButton> tabs)
    {
        if (e.Handled || (modifiers & ModifierKeys.Control) == 0) return false;
        int current = 0;
        while (current < tabs.Length && tabs[current].IsChecked != true) current++;
        if (Target(e.Key, modifiers, current, tabs.Length) is not int next || !tabs[next].IsEnabled) return false;
        e.Handled = true;
        if (!e.IsRepeat)
        {
            tabs[next].SetCurrentValue(RadioButton.IsCheckedProperty, true);
            tabs[next].Focus();
        }
        return true;
    }
}
