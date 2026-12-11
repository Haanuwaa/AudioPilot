using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Documents;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Media3D;

namespace AudioPilot.Helpers
{
    /// <summary>Clears control keyboard focus when clicking empty window background surfaces.</summary>
    internal static class BackgroundFocusResetHelper
    {
        private static Action<IInputElement?>? _beforeClearFocusHook;

        internal static void RegisterBeforeClearFocusHook(Action<IInputElement?>? hook) =>
            Volatile.Write(ref _beforeClearFocusHook, hook);

        internal static void Attach(Window window)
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
            Action<IInputElement?>? hook = Volatile.Read(ref _beforeClearFocusHook);
            hook?.Invoke(focused);
            if (!ReferenceEquals(keyboardFocused, focused))
            {
                hook?.Invoke(keyboardFocused);
            }

            if (window.IsKeyboardFocusWithin)
            {
                Keyboard.ClearFocus();
            }

            if (focused is DependencyObject widget)
            {
                FocusManager.SetFocusedElement(FocusManager.GetFocusScope(widget), null);
            }

            if (keyboardFocused is DependencyObject keyboardWidget && !ReferenceEquals(keyboardWidget, focused))
            {
                FocusManager.SetFocusedElement(FocusManager.GetFocusScope(keyboardWidget), null);
            }

            FocusManager.SetFocusedElement(window, window);
            if (window.IsVisible && window.IsActive && window.WindowState != WindowState.Minimized)
            {
                Keyboard.Focus(window);
            }
        }

        public static bool ShouldClearRootFocus(DependencyObject? source, DependencyObject? root)
        {
            if (source == null || IsInteractiveElement(source))
            {
                return false;
            }

            return !IsAnyComboBoxDropDownOpen(root);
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

        internal static DependencyObject? GetParentObject(DependencyObject source)
        {
            if (source is ContextMenu { PlacementTarget: { } target })
            {
                return target;
            }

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
