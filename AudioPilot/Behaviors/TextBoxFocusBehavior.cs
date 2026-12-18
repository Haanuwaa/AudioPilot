using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AudioPilot.Localization;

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

        private static readonly DependencyProperty MenuFactoryProperty = DependencyProperty.RegisterAttached(
            "MenuFactory", typeof(Func<TextBox, ContextMenu?>), typeof(TextBoxFocusBehavior));

        private static readonly Func<TextBox, ContextMenu?> EditableMenuFactory =
            static field => field.TryFindResource("EditableTextContextMenu") as ContextMenu;

        static TextBoxFocusBehavior()
        {
            // WPF picks the menu target in a base class handler, before instance handlers.
            EventManager.RegisterClassHandler(typeof(TextBox), ContextMenuService.ContextMenuOpeningEvent,
                new ContextMenuEventHandler(OnLazyContextMenuOpening));
        }

        public static bool GetCaretAtEndOnFirstFocus(DependencyObject element) => (bool)element.GetValue(CaretAtEndOnFirstFocusProperty);

        public static void SetCaretAtEndOnFirstFocus(DependencyObject element, bool value) => element.SetValue(CaretAtEndOnFirstFocusProperty, value);

        public static bool GetLazyEditableContextMenu(DependencyObject element) => (bool)element.GetValue(LazyEditableContextMenuProperty);

        public static void SetLazyEditableContextMenu(DependencyObject element, bool value) => element.SetValue(LazyEditableContextMenuProperty, value);

        private static void OnLazyContextMenuChanged(DependencyObject sender, DependencyPropertyChangedEventArgs e)
        {
            if (sender is not TextBox textBox) return;
            if ((bool)e.NewValue)
            {
                if (!TextContextMenuBehavior.GetIsDisabled(textBox) &&
                    textBox.ReadLocalValue(FrameworkElement.ContextMenuProperty) == DependencyProperty.UnsetValue)
                {
                    SetLazyMenu(textBox, EditableMenuFactory);
                }
            }
            else if (ReferenceEquals(textBox.GetValue(MenuFactoryProperty), EditableMenuFactory))
            {
                textBox.ClearValue(MenuFactoryProperty);
                if (textBox.ReadLocalValue(FrameworkElement.ContextMenuProperty) == null &&
                    !TextContextMenuBehavior.GetIsDisabled(textBox))
                {
                    textBox.ClearValue(FrameworkElement.ContextMenuProperty);
                }
            }
        }

        internal static void SetLazyMenu(TextBox textBox, Func<TextBox, ContextMenu?> factory)
        {
            // A local null keeps WPF's built-in editor menu disabled until first use.
            textBox.ContextMenu = null;
            textBox.SetValue(MenuFactoryProperty, factory);
        }

        private static void OnLazyContextMenuOpening(object sender, ContextMenuEventArgs e)
        {
            if (sender is not TextBox textBox ||
                textBox.GetValue(MenuFactoryProperty) is not Func<TextBox, ContextMenu?> factory ||
                textBox.ContextMenu != null || TextContextMenuBehavior.GetIsDisabled(textBox)) return;

            if (factory(textBox) is { } menu)
            {
                textBox.ClearValue(MenuFactoryProperty);
                LocalizationContext.SetService(menu, LocalizationContext.GetService(textBox));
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
