using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;

namespace AudioPilot.Behaviors
{
    /// <summary>Places the initial keyboard caret after existing text while preserving pointer placement and later editing positions.</summary>
    public static class TextBoxFocusBehavior
    {
        public static readonly DependencyProperty CaretAtEndOnFirstFocusProperty = DependencyProperty.RegisterAttached(
            "CaretAtEndOnFirstFocus", typeof(bool), typeof(TextBoxFocusBehavior), new PropertyMetadata(false, OnEnabledChanged));

        public static readonly DependencyProperty LazyEditableContextMenuProperty = DependencyProperty.RegisterAttached(
            "LazyEditableContextMenu", typeof(bool), typeof(TextBoxFocusBehavior), new PropertyMetadata(false, OnLazyContextMenuChanged));

        private static readonly DependencyProperty HasInteractedProperty = DependencyProperty.RegisterAttached(
            "HasInteracted", typeof(bool), typeof(TextBoxFocusBehavior), new PropertyMetadata(false));

        private static readonly DependencyProperty IsLazyContextMenuPlaceholderProperty = DependencyProperty.RegisterAttached(
            "IsLazyContextMenuPlaceholder", typeof(bool), typeof(TextBoxFocusBehavior), new PropertyMetadata(false));

        public static bool GetCaretAtEndOnFirstFocus(DependencyObject element) => (bool)element.GetValue(CaretAtEndOnFirstFocusProperty);

        public static void SetCaretAtEndOnFirstFocus(DependencyObject element, bool value) => element.SetValue(CaretAtEndOnFirstFocusProperty, value);

        public static bool GetLazyEditableContextMenu(DependencyObject element) => (bool)element.GetValue(LazyEditableContextMenuProperty);

        public static void SetLazyEditableContextMenu(DependencyObject element, bool value) => element.SetValue(LazyEditableContextMenuProperty, value);

        private static void OnLazyContextMenuChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
        {
            if (sender is not TextBox textBox) return;
            textBox.ContextMenuOpening -= OnLazyContextMenuOpening;
            if ((bool)e.NewValue)
            {
                textBox.ContextMenuOpening += OnLazyContextMenuOpening;
                // Local null prevents WPF's TextBoxBase class handler from intercepting right-click
                // with its unstyled built-in editor menu before our lazy handler attaches EditableTextContextMenu.
                if (!TextContextMenuBehavior.GetIsDisabled(textBox) &&
                    textBox.ReadLocalValue(FrameworkElement.ContextMenuProperty) == DependencyProperty.UnsetValue)
                {
                    textBox.SetValue(IsLazyContextMenuPlaceholderProperty, true);
                    textBox.ContextMenu = null;
                }
            }
            else if ((bool)textBox.GetValue(IsLazyContextMenuPlaceholderProperty))
            {
                textBox.ClearValue(IsLazyContextMenuPlaceholderProperty);
                if (textBox.ReadLocalValue(FrameworkElement.ContextMenuProperty) == null)
                {
                    textBox.ClearValue(FrameworkElement.ContextMenuProperty);
                }
            }
        }

        private static void OnLazyContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            if (sender is not TextBox textBox) return;
            if (TextContextMenuBehavior.GetIsDisabled(textBox)) return;
            if (textBox.ContextMenu != null) return;
            if (!(bool)textBox.GetValue(IsLazyContextMenuPlaceholderProperty)) return;
            if (textBox.TryFindResource("EditableTextContextMenu") is ContextMenu menu)
            {
                textBox.ClearValue(IsLazyContextMenuPlaceholderProperty);
                textBox.ContextMenu = menu;
            }
        }

        private static void OnEnabledChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
        {
            if (sender is not TextBox textBox)
            {
                return;
            }

            textBox.GotKeyboardFocus -= OnGotKeyboardFocus;
            textBox.RemoveHandler(Mouse.PreviewMouseDownEvent, (MouseButtonEventHandler)OnPreviewMouseDown);
            if ((bool)e.NewValue && !(bool)textBox.GetValue(HasInteractedProperty))
            {
                textBox.GotKeyboardFocus += OnGotKeyboardFocus;
                textBox.AddHandler(Mouse.PreviewMouseDownEvent, (MouseButtonEventHandler)OnPreviewMouseDown, handledEventsToo: true);
            }
        }

        private static void OnPreviewMouseDown(object sender, MouseButtonEventArgs e)
        {
            CompleteInitialInteraction((TextBox)sender);
        }

        private static void OnGotKeyboardFocus(object sender, KeyboardFocusChangedEventArgs e)
        {
            var textBox = (TextBox)sender;
            if (!ReferenceEquals(e.NewFocus, textBox))
            {
                return;
            }

            CompleteInitialInteraction(textBox);
            if (!textBox.IsReadOnly && !textBox.AcceptsReturn && textBox.SelectionLength == 0 && textBox.CaretIndex == 0)
            {
                textBox.CaretIndex = textBox.Text.Length;
            }
        }

        private static void CompleteInitialInteraction(TextBox textBox)
        {
            textBox.SetValue(HasInteractedProperty, true);
            textBox.GotKeyboardFocus -= OnGotKeyboardFocus;
            textBox.RemoveHandler(Mouse.PreviewMouseDownEvent, (MouseButtonEventHandler)OnPreviewMouseDown);
        }
    }
}
