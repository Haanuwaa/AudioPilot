using System.Collections;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;
using AudioPilot.Behaviors;
using Microsoft.Xaml.Behaviors;

namespace AudioPilot.Helpers
{
    internal static class MainWindowInteractionHelper
    {
        internal static void AttachBackgroundFocusReset(Window window)
        {
            ArgumentNullException.ThrowIfNull(window);
            window.PreviewMouseDown -= OnWindowPreviewMouseDown;
            window.PreviewMouseDown += OnWindowPreviewMouseDown;
        }

        private static void OnWindowPreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            if (sender is not Window window || !ShouldClearRootFocus(e.OriginalSource as DependencyObject, window))
            {
                return;
            }

            if (ReferenceEquals(FocusManager.GetFocusedElement(window), window)
                && (!window.IsKeyboardFocusWithin || ReferenceEquals(Keyboard.FocusedElement, window)))
            {
                return;
            }

            ClearWidgetFocus(window);
        }

        internal static void ClearWidgetFocus(Window window)
        {
            IInputElement? focused = FocusManager.GetFocusedElement(window);
            IInputElement? keyboardFocused = window.IsKeyboardFocusWithin ? Keyboard.FocusedElement : null;
            ReleaseHotkeyCapture(focused);
            if (!ReferenceEquals(keyboardFocused, focused)) ReleaseHotkeyCapture(keyboardFocused);
            if (window.IsKeyboardFocusWithin) Keyboard.ClearFocus();
            if (focused is DependencyObject widget)
                FocusManager.SetFocusedElement(FocusManager.GetFocusScope(widget), null);
            if (keyboardFocused is DependencyObject keyboardWidget && !ReferenceEquals(keyboardWidget, focused))
                FocusManager.SetFocusedElement(FocusManager.GetFocusScope(keyboardWidget), null);
            FocusManager.SetFocusedElement(window, window);
            if (window.IsVisible && window.IsActive && window.WindowState != WindowState.Minimized)
                Keyboard.Focus(window);
        }

        private static void ReleaseHotkeyCapture(IInputElement? element)
        {
            if (element is TextBox field)
                Interaction.GetBehaviors(field).OfType<HotkeyCaptureBehavior>().FirstOrDefault()?.ReleaseCapture();
        }

        public static bool ShouldClearRootFocus(DependencyObject? source, DependencyObject? root)
        {
            if (source == null || IsInteractiveElement(source))
            {
                return false;
            }

            return !IsAnyComboBoxDropDownOpen(root);
        }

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
                if (source is ScrollBar) return true;
                if (ListBoxSelectedItemsBehavior.GetSelectionContext(source) is { } context)
                    return ReferenceEquals(context, selection);
                source = GetParentObject(source);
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

        public static bool IsAnyComboBoxDropDownOpen(DependencyObject? root)
        {
            if (root == null)
            {
                return false;
            }

            if (root is ComboBox comboBox && comboBox.IsDropDownOpen)
            {
                return true;
            }

            int childCount = VisualTreeHelper.GetChildrenCount(root);
            if (childCount == 0 && root is ContentControl { Content: DependencyObject content })
            {
                return IsAnyComboBoxDropDownOpen(content);
            }

            for (int i = 0; i < childCount; i++)
            {
                if (IsAnyComboBoxDropDownOpen(VisualTreeHelper.GetChild(root, i)))
                {
                    return true;
                }
            }

            return false;
        }

        public static bool IsInteractiveElement(DependencyObject? source)
        {
            while (source != null)
            {
                if (source is ButtonBase ||
                    source is TextBoxBase ||
                    source is ComboBox ||
                    source is ComboBoxItem ||
                    source is Hyperlink ||
                    source is TextElement ||
                    source is Popup ||
                    source is ListBoxItem ||
                    source is Slider ||
                    source is Thumb ||
                    source is CheckBox ||
                    source is TabItem ||
                    source is ScrollBar)
                {
                    return true;
                }

                if (source is FrameworkElement frameworkElement &&
                    (frameworkElement.TemplatedParent is ComboBoxItem || frameworkElement.TemplatedParent is ComboBox))
                {
                    return true;
                }

                source = GetParentObject(source);
            }

            return false;
        }

        private static DependencyObject? GetParentObject(DependencyObject source)
        {
            if (source is ContextMenu { PlacementTarget: { } target }) return target;
            if (source is Visual || source is Visual3D)
            {
                DependencyObject? visualParent = VisualTreeHelper.GetParent(source);
                if (visualParent != null)
                {
                    return visualParent;
                }
            }

            if (source is FrameworkContentElement frameworkContentElement)
            {
                if (frameworkContentElement.Parent != null)
                {
                    return frameworkContentElement.Parent;
                }

                return frameworkContentElement.TemplatedParent;
            }

            if (source is ContentElement contentElement)
            {
                return ContentOperations.GetParent(contentElement);
            }

            return LogicalTreeHelper.GetParent(source);
        }
    }
}
