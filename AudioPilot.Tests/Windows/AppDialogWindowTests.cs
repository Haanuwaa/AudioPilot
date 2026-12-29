using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using AudioPilot.Localization;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Windows;

[Collection("WpfApplicationIsolation")]
public sealed class AppDialogWindowTests
{
    [VisualIntegrationFact]
    [Trait("Category", "Integration")]
    [Trait("Category", "VisualWpf")]
    public void NativeDialog_WithLongMessage_KeepsFocusedActionsVisibleAndClosesCleanly()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var request = AppDialogRequest.Acknowledge(
                string.Join(Environment.NewLine, Enumerable.Repeat("Detailed error information", 100)),
                "Dialog layout test", AppDialogKind.Error);
            var window = new AppDialogWindow(request) { MaxHeight = 300 };
            bool rendered = false;
            void OnPresented()
            {
                rendered = true;
                try
                {
                    Rect actions = window.ActionsPanel.TransformToAncestor(window).TransformBounds(new Rect(window.ActionsPanel.RenderSize));
                    Assert.InRange(actions.Bottom, 1, window.ActualHeight);
                    Assert.True(window.MessageText.ViewportHeight < window.MessageText.ExtentHeight);
                    var viewer = Assert.IsType<ScrollViewer>(window.MessageText.Template.FindName("PART_ContentHost", window.MessageText));
                    Assert.Equal(Visibility.Visible, viewer.ComputedVerticalScrollBarVisibility);
                    Assert.True(Assert.IsType<Button>(window.ActionsPanel.Children[0]).IsKeyboardFocused);
                }
                finally
                {
                    window.Complete(AppDialogResult.Cancelled);
                }
            }

            try
            {
                AudioPilot.Helpers.DialogWindowHelper.ShowOwnedDialog(window, owner: null, onPresented: OnPresented);
                Assert.True(rendered);
                Assert.Equal(AppDialogResult.Cancelled, window.Result);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Fact]
    public void SelectionDialog_FiltersPreviewAndRequiresAtLeastOneChoice()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            _ = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var locale = new LocalizationService("en");
            bool startup = true;
            bool updates = true;
            var request = AppDialogRequest.Confirm("Preview", "Import Settings", AppDialogKind.Warning,
                "_Import", "_Cancel", AppDialogActionStyle.Destructive) with
            {
                Choices =
                [
                    new(new("Import_Group_Startup"), startup, selected => startup = selected),
                    new(new("Import_Group_Updates"), updates, selected => updates = selected),
                ],
                MessagePresentation = language => (startup ? language["Import_Group_Startup"] : "")
                    + (updates ? language["Import_Group_Updates"] : "") + ".",
            };
            var dialog = new AppDialogWindow(request, locale);
            try
            {
                Button confirm = Assert.IsType<Button>(dialog.ActionsPanel.Children[0]);
                CheckBox first = Assert.IsType<CheckBox>(dialog.ChoicesPanel.Children[0]);
                Assert.Equal("StartupUpdates.", dialog.MessageText.Text);
                Assert.True(confirm.IsEnabled);
                Assert.False(dialog.ChoicesContainer.IsExpanded);
                Assert.Equal(Visibility.Visible, dialog.ChoicesContainer.Visibility);
                Assert.Equal("All 2 groups selected", dialog.ChoiceStatus.Text);
                IExpandCollapseProvider picker = new ExpanderAutomationPeer(dialog.ChoicesContainer);
                picker.Expand();
                ((IToggleProvider)new CheckBoxAutomationPeer(first)).Toggle();
                Assert.Equal("Updates.", dialog.MessageText.Text);
                Assert.False(dialog.SelectAllChoices.IsChecked);
                picker.Collapse();
                Assert.Equal("1 of 2 selected", dialog.ChoiceStatus.Text);
                Assert.False(startup);
                Assert.True(updates);
                locale.SetLanguage("es");
                Assert.Equal("Actualizaciones.", dialog.MessageText.Text);
                Assert.Equal("1 de 2 seleccionados", dialog.ChoiceStatus.Text);
                Assert.False(dialog.ChoicesContainer.IsExpanded);
                picker.Expand();
                IToggleProvider all = new CheckBoxAutomationPeer(dialog.SelectAllChoices);
                all.Toggle();
                Assert.True(startup && updates);
                all.Toggle();
                Assert.False(confirm.IsEnabled);
                Assert.False(startup || updates);
                Assert.Equal("0 de 2 seleccionados", dialog.ChoiceStatus.Text);
                all.Toggle();
                Assert.True(confirm.IsEnabled);
                Assert.True(startup && updates);
            }
            finally { dialog.Close(); }
        });
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void ImportChoices_SkipSingleApprovedGroupButRevealUnapprovedChanges(bool selected, bool single)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            _ = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var choice = new AppDialogChoice(new("Import_Group_Startup"), selected, value => selected = value);
            var request = AppDialogRequest.Confirm("Preview", "Import Settings", AppDialogKind.Warning,
                "_Import", "_Cancel", AppDialogActionStyle.Destructive) with
            {
                Choices = single ? [choice] : [choice, new(new("Import_Group_Updates"), true, _ => { })],
            };
            var dialog = new AppDialogWindow(request);
            try
            {
                var confirm = Assert.IsType<Button>(dialog.ActionsPanel.Children[0]);
                Assert.Equal(selected ? Visibility.Collapsed : Visibility.Visible, dialog.ChoicesContainer.Visibility);
                Assert.Equal(!selected, dialog.ChoicesContainer.IsExpanded);
                Assert.Equal(selected || !single, confirm.IsEnabled);
                if (!selected)
                {
                    var first = Assert.IsType<CheckBox>(dialog.ChoicesPanel.Children[0]);
                    ((IToggleProvider)new CheckBoxAutomationPeer(first)).Toggle();
                    Assert.True(selected);
                    Assert.True(confirm.IsEnabled);
                }
            }
            finally { dialog.Close(); }
        });
    }

    [Fact]
    public void CancelledPresentation_DoesNotCreateOrShowAWindow()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            Application application = Application.Current
                ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            int windowCount = application.Windows.Count;
            var presenter = new AppDialogWindowPresenter();
            var request = AppDialogRequest.Acknowledge("message", "caption", AppDialogKind.Information);

            Task<AppDialogResult> result = presenter.PresentAsync(request, new CancellationToken(canceled: true));

            Assert.True(result.IsCompletedSuccessfully);
            Assert.Equal(AppDialogResult.Cancelled, result.GetAwaiter().GetResult());
            Assert.Equal(windowCount, application.Windows.Count);
        });
    }

    [Theory]
    [InlineData(404, 440, 13, true, "es")]
    [InlineData(404, 340, 13, true, "es")]
    [InlineData(564, 296, 13, true, "es")]
    [InlineData(564, 296, 13, true, "en")]
    [InlineData(564, 296, 13, true, "pt-BR")]
    [InlineData(564, 296, 13, true, "fr")]
    [InlineData(564, 296, 13, true, "de")]
    [InlineData(564, 296, 13, true, "ru")]
    [InlineData(564, 296, 13, true, "ja")]
    [InlineData(564, 296, 13, true, "ar")]
    [InlineData(564, 296, 13, true, "it")]
    [InlineData(564, 296, 13, true, "ko")]
    [InlineData(564, 296, 13, true, "tr")]
    [InlineData(564, 296, 13, true, "pl")]
    [InlineData(564, 296, 13, true, "zh-Hant")]
    [InlineData(564, 296, 13, true, "th")]
    [InlineData(564, 296, 13, true, "hi")]
    [InlineData(564, 296, 13, true, "id")]
    [InlineData(564, 296, 13, true, "uk")]
    [InlineData(564, 296, 13, true, "zh-Hans")]
    [InlineData(424, 320, 1, true, "en")]
    [InlineData(424, 320, 1, true, "es")]
    [InlineData(564, 320, 1, true, "en")]
    [InlineData(564, 320, 1, true, "es")]
    [InlineData(424, 320, 1, false, "en")]
    [InlineData(424, 320, 1, false, "es")]
    [InlineData(564, 320, 2, true, "en")]
    [InlineData(564, 320, 2, true, "es")]
    public void Import_OnShortWorkArea_KeepsLongFileNameFromHidingThePreview(int width, int height, int groups, bool selected, string language)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            _ = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            string file = new string('W', 245) + ".zip";
            var request = AppDialogRequest.Confirm(string.Join(Environment.NewLine, Enumerable.Repeat("Change", 20)),
                "Import Settings", AppDialogKind.Warning, "_Import", "_Cancel", AppDialogActionStyle.Destructive) with
            {
                SummaryResource = new("Import_SelectGroups", file),
                Choices = [.. Enumerable.Range(0, groups).Select(_ => new AppDialogChoice(new("Import_Group_Startup"), selected, _ => { }))],
            };
            var window = new AppDialogWindow(request, new(language)) { MaxHeight = height };
            try
            {
                if (groups > 1) window.ChoicesContainer.IsExpanded = true;
                var content = Assert.IsType<Grid>(window.Content);
                var client = new Size(width, height - 39);
                content.Measure(client);
                content.Arrange(new Rect(client));
                content.UpdateLayout();
                Assert.Contains(file, Assert.IsType<string>(window.SummaryText.ToolTip));
                Assert.Contains(file, AutomationProperties.GetName(window.SummaryText));
                Assert.True(window.SummaryText.Focusable);
                Assert.True(ToolTipService.GetShowsToolTipOnKeyboardFocus(window.SummaryText));
                if (groups > 1 || !selected) Assert.True(window.ChoiceScroller.ActualHeight > 0);
                else Assert.Equal(Visibility.Collapsed, window.ChoicesContainer.Visibility);
                Assert.True(Assert.IsType<Button>(window.ActionsPanel.Children[1]).IsDefault);
                Assert.Equal(selected, Assert.IsType<Button>(window.ActionsPanel.Children[0]).IsEnabled);
                Assert.True(window.MessageText.ActualHeight >= 34);
                Assert.True(window.MessageText.TranslatePoint(new Point(), content).Y < window.ActionsPanel.TranslatePoint(new Point(), content).Y);
            }
            finally { window.Close(); }
        });
    }

    [Fact]
    public void LongMessage_InShortWorkArea_KeepsActionsWithinContentBounds()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var request = AppDialogRequest.Acknowledge(
                string.Join(Environment.NewLine, Enumerable.Repeat("Detailed error information", 100)),
                "An operation failed", AppDialogKind.Error, summary: "Three settings need attention.");
            var window = new AppDialogWindow(request);
            try
            {
                var content = Assert.IsType<Grid>(window.Content);
                content.Measure(new Size(440, 260));
                content.Arrange(new Rect(0, 0, 440, 260));
                Rect actions = window.ActionsPanel.TransformToAncestor(content).TransformBounds(
                    new Rect(window.ActionsPanel.RenderSize));

                Assert.True(actions.Bottom <= 224, $"Actions bottom {actions.Bottom} exceeds the available content height 224.");
                Assert.True(window.MessageText.ActualHeight > 0);
                Assert.Equal(Visibility.Visible, window.SummaryText.Visibility);
                Assert.Equal(0, window.MessageText.VerticalOffset);
                Assert.True(window.SummaryText.TranslatePoint(new Point(), content).Y < window.MessageText.TranslatePoint(new Point(), content).Y);
                Assert.Equal(VerticalAlignment.Top, Assert.IsType<Border>(window.KindIcon.Parent).VerticalAlignment);
            }
            finally
            {
                window.Close();
            }
        });
    }

    [Theory]
    [InlineData("/AudioPilot;component/Themes/LightTheme.xaml")]
    [InlineData("/AudioPilot;component/Themes/DarkTheme.xaml")]
    public void Window_ConstructsWithThemedSelectableContentAndAccessibleActions(string themeUri)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            Application application = Application.Current
                ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var theme = new ResourceDictionary { Source = new Uri(themeUri, UriKind.Relative) };
            application.Resources.MergedDictionaries.Add(theme);
            try
            {
                var request = new AppDialogRequest(
                    new string('x', 2_000),
                    "Reset settings",
                    AppDialogKind.Warning,
                    [
                        new AppDialogAction("_Reset", AppDialogResult.Confirmed, AppDialogActionStyle.Destructive, isDefault: true),
                        new AppDialogAction("_Cancel", AppDialogResult.Declined, isCancel: true),
                    ],
                    allowCopy: true,
                    automationHelpText: "Review the warning before resetting settings.");

                var window = new AppDialogWindow(request);

                Assert.Equal(440, window.Width);
                Assert.Equal(ResizeMode.NoResize, window.ResizeMode);
                Assert.Equal(WindowStyle.SingleBorderWindow, window.WindowStyle);
                Assert.True(window.MessageText.IsReadOnly);
                Assert.False(window.MessageText.IsReadOnlyCaretVisible);
                Assert.Null(window.MessageText.ReadLocalValue(FrameworkElement.ContextMenuProperty));
                Assert.Equal(ScrollBarVisibility.Auto, window.MessageText.VerticalScrollBarVisibility);
                Assert.Equal(Visibility.Visible, window.CopyButton.Visibility);
                Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(window.MessageText));
                Assert.Equal(2, window.ActionsPanel.Children.Count);
                Button defaultButton = Assert.IsType<Button>(window.ActionsPanel.Children[0]);
                Assert.True(defaultButton.IsDefault);
                Assert.Equal("Reset", AutomationProperties.GetName(defaultButton));

                window.Close();
                Assert.Equal(AppDialogResult.Declined, window.Result);
            }
            finally
            {
                application.Resources.MergedDictionaries.Remove(theme);
            }
        });
    }

    [Theory]
    [InlineData(260)]
    [InlineData(520)]
    public void ThreeActionStartupDialog_KeepsButtonsWithinAvailableHeight(double availableHeight)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            Application application = Application.Current
                ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var theme = new ResourceDictionary
            {
                Source = new Uri("/AudioPilot;component/Themes/DarkTheme.xaml", UriKind.Relative),
            };
            application.Resources.MergedDictionaries.Add(theme);
            try
            {
                var request = new AppDialogRequest(
                    "AudioPilot appears to be running but is not responding.",
                    "Startup error",
                    AppDialogKind.Warning,
                    [
                        new AppDialogAction("_Retry", AppDialogResult.Retry, AppDialogActionStyle.Primary, isDefault: true),
                        new AppDialogAction("_Terminate and continue", AppDialogResult.TerminateExisting, AppDialogActionStyle.Destructive),
                        new AppDialogAction("E_xit", AppDialogResult.Cancelled, isCancel: true),
                    ]);
                var window = new AppDialogWindow(request);

                var content = Assert.IsType<Grid>(window.Content);
                content.Measure(new Size(window.Width, availableHeight));
                content.Arrange(new Rect(0, 0, window.Width, availableHeight));

                Assert.Equal(3, window.ActionsPanel.Children.Count);
                Assert.True(window.ActionsPanel.DesiredSize.Width <= window.Width - 36);
                Rect actions = window.ActionsPanel.TransformToAncestor(content).TransformBounds(new Rect(window.ActionsPanel.RenderSize));
                Assert.InRange(actions.Bottom, 1, availableHeight - 36);
                Assert.Equal(ResizeMode.NoResize, window.ResizeMode);
                window.Close();
            }
            finally
            {
                application.Resources.MergedDictionaries.Remove(theme);
            }
        });
    }
}
