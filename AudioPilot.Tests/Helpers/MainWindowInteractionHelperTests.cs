using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using AudioPilot.Behaviors;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.Helpers;

public sealed class MainWindowInteractionHelperTests
{
    [Fact]
    public void ListSelectionContext_PreservesOnlyItsSelection_AndFollowsContextMenuTargets()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            object[] selection = ["Device"];
            object[] otherSelection = ["Other device"];
            var region = new Grid();
            ListBoxSelectedItemsBehavior.SetSelectionContext(region, selection);
            var button = new Button { Content = new TextBlock { Text = "Remove" } };
            region.Children.Add(button);
            Assert.True(MainWindowInteractionHelper.ShouldPreserveListSelection((TextBlock)button.Content, selection));
            Assert.False(MainWindowInteractionHelper.ShouldPreserveListSelection(button, otherSelection));
            var menu = new ContextMenu { PlacementTarget = button };
            var item = new MenuItem { Header = "Action" };
            menu.Items.Add(item);
            Assert.True(MainWindowInteractionHelper.ShouldPreserveListSelection(item, selection));
            Assert.False(MainWindowInteractionHelper.ShouldPreserveListSelection(item, otherSelection));
            Assert.True(MainWindowInteractionHelper.ShouldPreserveListSelection(new ScrollBar(), selection));
            Assert.False(MainWindowInteractionHelper.ShouldPreserveListSelection(new Slider(), selection));
            Assert.False(MainWindowInteractionHelper.ShouldPreserveListSelection(null, selection));
        });
    }

    [Fact]
    public void ShouldClearRootFocus_ReturnsFalse_WhenSourceIsNull()
    {
        Assert.False(MainWindowInteractionHelper.ShouldClearRootFocus(null, null));
    }

    [Fact]
    public void ShouldClearRootFocus_ReturnsFalse_WhenComboBoxDropDownIsOpen()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            ComboBox comboBox = new()
            {
                IsDropDownOpen = true
            };

            bool result = MainWindowInteractionHelper.ShouldClearRootFocus(comboBox, comboBox);

            Assert.False(result);
        });
    }

    [Fact]
    public void ShouldClearRootFocus_ReturnsFalse_ForInteractiveSource()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            Button button = new();

            bool result = MainWindowInteractionHelper.ShouldClearRootFocus(button, new Grid());

            Assert.False(result);
        });
    }

    [Fact]
    public void ShouldClearRootFocus_ReturnsTrue_ForPlainRootSource()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            Border border = new();

            bool result = MainWindowInteractionHelper.ShouldClearRootFocus(border, new Grid());

            Assert.True(result);
        });
    }

    [Theory]
    [InlineData(50, 100, 0, 50)]
    [InlineData(50, 100, 120, 2)]
    [InlineData(50, 100, -120, 98)]
    [InlineData(0, 100, 120, 0)]
    [InlineData(100, 100, -120, 100)]
    public void ClampMouseWheelOffset_ReturnsExpectedValue(double currentOffset, double scrollableHeight, int delta, double expected)
    {
        double result = MainWindowInteractionHelper.ClampMouseWheelOffset(currentOffset, scrollableHeight, delta);

        Assert.Equal(expected, result);
    }

    [Theory]
    [InlineData(50, 200, -20, 3, 58)]
    [InlineData(50, 200, 30, 3, 38)]
    [InlineData(50, 200, -120, 5, 130)]
    public void ClampMouseWheelOffset_ScalesProportionalDeltasAndWheelLines(double currentOffset, double scrollableHeight, int delta, int wheelScrollLines, double expected)
    {
        double result = MainWindowInteractionHelper.ClampMouseWheelOffset(currentOffset, scrollableHeight, delta, wheelScrollLines);

        Assert.Equal(expected, result);
    }

    [Fact]
    public void UnselectListBoxIfSelected_Unselects_WhenSelectionExists()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            ListBox listBox = new();
            listBox.Items.Add("Desk");
            listBox.Items.Add("Headset");
            listBox.SelectedIndex = 1;

            bool result = MainWindowInteractionHelper.UnselectListBoxIfSelected(listBox);

            Assert.True(result);
            Assert.Equal(-1, listBox.SelectedIndex);
        });
    }

    [Fact]
    public void UnselectListBoxIfSelected_ReturnsFalse_WhenNothingSelected()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            ListBox listBox = new();
            listBox.Items.Add("Desk");

            bool result = MainWindowInteractionHelper.UnselectListBoxIfSelected(listBox);

            Assert.False(result);
        });
    }

    [Fact]
    public void AttachBackgroundFocusReset_ClearsFocusOnPlainBackground_AndPreservesInteractiveOrOpenComboBox()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var background = new Border();
            var textBox = new TextBox();
            var button = new Button();
            var comboBox = new PopupFreeComboBox();
            var root = new StackPanel();
            root.Children.Add(background);
            root.Children.Add(textBox);
            root.Children.Add(button);
            root.Children.Add(comboBox);
            var window = new Window { Content = root };
            root.Measure(new Size(400, 400));
            root.Arrange(new Rect(0, 0, 400, 400));

            MainWindowInteractionHelper.AttachBackgroundFocusReset(window);
            MainWindowInteractionHelper.AttachBackgroundFocusReset(window);
            FocusManager.SetFocusedElement(window, textBox);

            button.RaiseEvent(CreatePreviewMouseDown());
            Assert.Same(textBox, FocusManager.GetFocusedElement(window));

            comboBox.IsDropDownOpen = true;
            Assert.True(comboBox.IsDropDownOpen);
            background.RaiseEvent(CreatePreviewMouseDown());
            Assert.Same(textBox, FocusManager.GetFocusedElement(window));

            comboBox.IsDropDownOpen = false;
            background.RaiseEvent(CreatePreviewMouseDown());
            Assert.Same(window, FocusManager.GetFocusedElement(window));

            var nestedScope = new Grid();
            FocusManager.SetIsFocusScope(nestedScope, true);
            var nestedBox = new TextBox();
            nestedScope.Children.Add(nestedBox);
            root.Children.Add(nestedScope);
            FocusManager.SetFocusedElement(nestedScope, nestedBox);
            MainWindowInteractionHelper.ClearWidgetFocus(window);
            Assert.Same(window, FocusManager.GetFocusedElement(window));
        });
    }

    [Fact]
    public void SecondaryWindows_ClearWidgetFocusWhenPlainBackgroundIsClicked()
    {
        TestExecutionGuards.EnsureSharedWpfApplication();
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var pause = new PauseDurationWindow();
            try
            {
                FocusManager.SetFocusedElement(pause, pause.Minutes);
                ((UIElement)pause.Content).RaiseEvent(CreatePreviewMouseDown());
                Assert.Same(pause, FocusManager.GetFocusedElement(pause));
            }
            finally { pause.Close(); }

            var dialog = new AppDialogWindow(AppDialogRequest.Acknowledge("Body", "Title", AppDialogKind.Information));
            try
            {
                FocusManager.SetFocusedElement(dialog, dialog.MessageText);
                dialog.CaptionText.RaiseEvent(CreatePreviewMouseDown());
                Assert.Same(dialog, FocusManager.GetFocusedElement(dialog));
            }
            finally { dialog.Close(); }

            var picker = new QuickDevicePickerWindow(
                _ => Task.FromResult(new QuickDevicePickerSnapshot([])),
                _ => Task.FromResult(true),
                0);
            try
            {
                FocusManager.SetFocusedElement(picker, picker.SearchBox);
                ((UIElement)picker.Content).RaiseEvent(CreatePreviewMouseDown());
                Assert.Same(picker, FocusManager.GetFocusedElement(picker));
            }
            finally { picker.Close(); }
        });
    }

    private static MouseButtonEventArgs CreatePreviewMouseDown() =>
        new(Mouse.PrimaryDevice, 0, MouseButton.Left) { RoutedEvent = Mouse.PreviewMouseDownEvent };

    private sealed class PopupFreeComboBox : ComboBox
    {
        static PopupFreeComboBox() => IsDropDownOpenProperty.OverrideMetadata(typeof(PopupFreeComboBox),
            new FrameworkPropertyMetadata(false, FrameworkPropertyMetadataOptions.None, null, static (_, value) => value));
    }
}
