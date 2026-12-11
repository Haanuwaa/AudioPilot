using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using AudioPilot.Behaviors;
using Microsoft.Xaml.Behaviors;

namespace AudioPilot.Helpers
{
    internal static class MainWindowInteractionHelper
    {
        internal static void AttachBackgroundFocusReset(Window window) => BackgroundFocusResetHelper.Attach(window);

        internal static void ClearWidgetFocus(Window window) => BackgroundFocusResetHelper.ClearWidgetFocus(window);

        internal static void ReleaseHotkeyCapture(IInputElement? element)
        {
            if (element is TextBox field)
            {
                Interaction.GetBehaviors(field).OfType<HotkeyCaptureBehavior>().FirstOrDefault()?.ReleaseCapture();
            }
        }

        public static bool ShouldClearRootFocus(DependencyObject? source, DependencyObject? root) =>
            BackgroundFocusResetHelper.ShouldClearRootFocus(source, root);

        public static double ClampMouseWheelOffset(double currentOffset, double scrollableHeight, int delta, int wheelScrollLines = 3)
        {
            if (delta == 0)
            {
                return currentOffset;
            }

            double scrollStep = -(delta / 120.0) * 16.0 * Math.Max(1, wheelScrollLines);
            return Math.Max(0, Math.Min(currentOffset + scrollStep, scrollableHeight));
        }

        internal static bool ShouldPreserveListSelection(DependencyObject? source, IList selection)
        {
            while (source != null)
            {
                if (source is ScrollBar)
                {
                    return true;
                }

                if (ListBoxSelectedItemsBehavior.GetSelectionContext(source) is { } context)
                {
                    return ReferenceEquals(context, selection);
                }

                source = BackgroundFocusResetHelper.GetParentObject(source);
            }

            return false;
        }

        public static bool UnselectListBoxIfSelected(ListBox? listBox)
        {
            if (listBox == null || listBox.SelectedIndex < 0)
            {
                return false;
            }

            listBox.UnselectAll();
            return true;
        }

        public static bool IsAnyComboBoxDropDownOpen(DependencyObject? root) =>
            BackgroundFocusResetHelper.IsAnyComboBoxDropDownOpen(root);

        public static bool IsInteractiveElement(DependencyObject? source) =>
            BackgroundFocusResetHelper.IsInteractiveElement(source);
    }
}
