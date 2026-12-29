using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using AudioPilot.Views;

namespace AudioPilot.Tests;

public sealed partial class MainWindowPresentationTests
{
    [Collection("WpfApplicationIsolation")]
    public sealed class MidiSettingsLayoutTests
    {
        private static readonly string[] DetectedInputs = ["Studio Controller"];
        private static readonly string[] DetectedOutputs = ["Studio Controller", "Desktop USB MIDI Controller"];

        [Theory]
        [InlineData(AppTheme.Dark)]
        [InlineData(AppTheme.Light)]
        public Task MidiCreatorTargetsFitAllLanguages(AppTheme theme) => WithWindow(theme, async (window, model) =>
        {
            var root = (FrameworkElement)window.Content;
            var panel = Assert.Single(WpfVisualTree.Descendants(root).OfType<SettingsShortcutsPanel>());
            var section = (Expander)panel.FindName("MidiVolumeControlsExpander");
            var form = (ContentControl)panel.FindName("MidiMappingEditor");
            var viewer = (ScrollViewer)window.FindName("MainContentScrollViewer");
            model.SettingsMidiVolumeControlsExpanded = true;
            var editor = model.SettingsEditor;
            var group = new SpecificAppHotkeys("Game audio", Members: [@"C:\Apps\Game.exe", @"C:\Apps\Music.exe"]);
            editor.SettingsSpecificAppsDraft.Add(new(group));
            for (int i = 0; i < 4; i++)
            {
                editor.AddMidiVolumeControl();
                editor.SettingsMidiVolumeControlsDraft[i].Control = $"Midi:Ch1:CC{i + 7}";
            }
            var drafts = editor.SettingsMidiVolumeControlsDraft;
            drafts[0].TargetKind = MidiVolumeTargetKind.Application;
            drafts[0].TargetAppName = @"C:\Apps\Music.exe";
            drafts[1].TargetKind = MidiVolumeTargetKind.MixBalance;
            drafts[2].TargetKind = MidiVolumeTargetKind.ApplicationGroup;
            drafts[2].SelectedGroup = Assert.Single(drafts[2].Groups);
            drafts[3].TargetKind = MidiVolumeTargetKind.MainOutput;
            foreach (var option in AudioPilot.Localization.LocalizationService.Languages.Where(o => o.Code != "System"))
            {
                model.SettingsLanguageDraft = option.Code;
                editor.SelectedMidiVolumeControl = drafts[0];
                await Layout(window, 414, 776);
                foreach (var button in WpfVisualTree.Descendants(form).OfType<Button>().Where(b => b.Visibility == Visibility.Visible))
                    AssertVisible(button, section);
                editor.SelectedMidiVolumeControl = drafts[2];
                await Layout(window, 500, 776);
                viewer.ScrollToVerticalOffset(viewer.VerticalOffset + section.TranslatePoint(new Point(), viewer).Y - 8);
                await Layout(window, 500, 776);
                var picker = Assert.Single(WpfVisualTree.Descendants(form).OfType<ComboBox>(), c => c.ItemsSource == drafts[2].Groups);
                AssertVisible(picker, viewer);
                Assert.Same(drafts[2].SelectedGroup, picker.SelectedItem);
                Assert.Equal(group.GroupId, drafts[2].ToModel().TargetAppName);
                WpfWindowLayout.Capture(root, $"midi-creator-{theme}-{option.Code}.png", "AUDIOPILOT_FEATURE_SHOTS");
                editor.SelectedMidiVolumeControl = drafts[3];
                await Layout(window, 414, 776);
                var pickup = Assert.Single(WpfVisualTree.Descendants(form).OfType<CheckBox>(),
                    field => Equals(field.Content, model.Localization["Ui_MidiPickup"]));
                AssertVisible(pickup, section);
                Assert.Equal(model.Localization["Ui_MidiPickupHelp"], AutomationProperties.GetHelpText(pickup));
            }
            WpfVisualAssertions.NoBindingErrors(panel);
        }, initialTab: 3);

        [Fact]
        public Task MidiMappingNavigationKeepsTheSelectedDraftInView() => WithWindow(AppTheme.Dark, async (window, model) =>
        {
            var editor = model.SettingsEditor;
            var rows = editor.SettingsMidiVolumeControlsDraft;
            var panel = Assert.Single(WpfVisualTree.Descendants((FrameworkElement)window.Content).OfType<SettingsShortcutsPanel>());
            var list = (ListBox)panel.FindName("MidiMappingsList");
            var form = (ContentControl)panel.FindName("MidiMappingEditor");
            window.Width = 484;
            window.Height = 800;
            TestWindowFactory.ShowWindowForLayoutTest(window);
            for (int index = 0; index < 64; index++)
            {
                editor.AddMidiVolumeControl();
                rows[index].Control = $"Midi:Ch1:CC{index}";
            }
            await Layout(window, 484, 800);
            Assert.Same(rows[^1], list.SelectedItem);
            Assert.NotNull(list.ItemContainerGenerator.ContainerFromItem(rows[^1]));
            Assert.InRange(WpfVisualTree.Descendants(list).OfType<ListBoxItem>().Count(), 1, 12);
            list.SelectedIndex = 0;
            await Layout(window, 484, 800);
            var first = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(0));
            first.BringIntoView();
            await Layout(window, 484, 800);
            Assert.True(first.Focus());
            Assert.True(first.MoveFocus(new TraversalRequest(FocusNavigationDirection.Next)));
            Assert.True(form.IsKeyboardFocusWithin);
            Assert.True(((FrameworkElement)Keyboard.FocusedElement!).MoveFocus(new TraversalRequest(FocusNavigationDirection.Previous)));
            Assert.True(list.IsKeyboardFocusWithin);
            Keyboard.ClearFocus();

            list.SelectedIndex = 37;
            await Layout(window, 484, 800);
            Assert.Same(rows[37], form.Content);
            Assert.NotNull(list.ItemContainerGenerator.ContainerFromIndex(37));
            rows[37].RemoveCommand.Execute(null);
            await Layout(window, 484, 800);
            Assert.Same(rows[37], list.SelectedItem);
            Assert.Equal(38, rows[37].Position);
            Assert.Equal("Midi:Ch1:CC38", editor.SelectedMidiVolumeControl!.Control);
            editor.AddMidiVolumeControl();
            await Layout(window, 484, 800);
            Assert.Same(rows[^1], list.SelectedItem);
            Assert.NotNull(list.ItemContainerGenerator.ContainerFromItem(rows[^1]));
            WpfVisualAssertions.NoBindingErrors(panel);
        }, initialTab: 3);

        [Theory]
        [InlineData(AppTheme.Dark, "en")]
        [InlineData(AppTheme.Light, "en")]
        [InlineData(AppTheme.Dark, "es")]
        [InlineData(AppTheme.Light, "es")]
        public Task MappingListSharesOneEditorAndPreservesDrafts(AppTheme theme, string language) => WithWindow(theme, async (window, model) =>
        {
            model.SettingsLanguageDraft = language;
            var editor = model.SettingsEditor;
            var drafts = model.SettingsMidiVolumeControlsDraft;
            var root = (FrameworkElement)window.Content;
            var panel = Assert.Single(WpfVisualTree.Descendants(root).OfType<SettingsShortcutsPanel>());
            var section = (Expander)panel.FindName("MidiVolumeControlsExpander");
            var list = (ListBox)panel.FindName("MidiMappingsList");
            var form = (ContentControl)panel.FindName("MidiMappingEditor");
            var viewer = (ScrollViewer)window.FindName("MainContentScrollViewer");
            model.SettingsMidiVolumeControlsExpanded = true;
            await Layout(window, 484, 920);
            Assert.Equal(Visibility.Collapsed, list.Visibility);
            Assert.Equal(Visibility.Collapsed, form.Visibility);

            for (int i = 0; i < 8; i++)
            {
                editor.AddMidiVolumeControl();
                drafts[i].Control = $"Midi:Ch1:CC{i + 7}";
            }
            drafts[0].FeedbackPort = "Studio Controller";
            drafts[0].MuteNoteText = "64";
            drafts[0].SoftTakeover = true;
            drafts[1].TargetKind = MidiVolumeTargetKind.MainInput;
            drafts[2].TargetKind = MidiVolumeTargetKind.Application;
            drafts[2].TargetAppName = "Spotify";
            drafts[3].TargetKind = MidiVolumeTargetKind.ForegroundApp;
            drafts[3].Enabled = false;
            await Layout(window, 484, 920);
            Assert.Equal(Visibility.Visible, list.Visibility);
            Assert.Same(drafts[^1], list.SelectedItem);
            Assert.Same(list.SelectedItem, form.Content);
            list.SelectedIndex = 0;
            await Layout(window, 484, 920);
            Assert.Same(drafts[0], form.Content);
            list.SelectedIndex = -1;
            Assert.Same(drafts[0], list.SelectedItem);
            Assert.Same(drafts[0], form.Content);
            Assert.Equal(model.Localization["Ui_Disabled"], drafts[3].MappingStatus);
            Assert.Contains("Spotify", drafts[2].MappingSummary, StringComparison.Ordinal);
            Assert.Contains(model.Localization.FormatValue(drafts[1].TargetKind), drafts[1].MappingSummary, StringComparison.Ordinal);
            var port = Assert.Single(WpfVisualTree.Descendants(form).OfType<TextBox>(), box => box.Name == "MidiFeedbackPort");
            Assert.Equal("Studio Controller", port.Text);
            foreach (double width in SettingsLayoutWidths)
            {
                await Layout(window, width, 920);
                viewer.ScrollToVerticalOffset(viewer.VerticalOffset + section.TranslatePoint(new Point(), viewer).Y - 6);
                await Layout(window, width, 920);
                Capture(root, $"midi-mappings-{theme}-{language}-{width}", (int)width, 920);
                foreach (var button in WpfVisualTree.Descendants(section).OfType<Button>())
                    AssertVisible(button, section);
            }

            list.SelectedIndex = 1;
            await Layout(window, 484, 920);
            Assert.Same(drafts[1], port.DataContext);
            Assert.Empty(port.Text);
            port.SetCurrentValue(TextBox.TextProperty, "Second controller");
            Assert.Equal("Second controller", drafts[1].FeedbackPort);
            Assert.Equal("Studio Controller", drafts[0].FeedbackPort);
            drafts[2].TargetAppName = string.Empty;
            Assert.True(drafts[2].HasValidationError);
            Assert.Equal(model.Localization["Ui_MidiNeedsReview"], drafts[2].MappingStatus);
            Assert.False(editor.CanExportAllMidi);
            list.SelectedIndex = 2;
            await Layout(window, 484, 920);
            Assert.Same(drafts[2], form.Content);
            Assert.Contains(WpfVisualTree.Descendants(form).OfType<TextBlock>(), text => text.Text == drafts[2].ValidationError);
            viewer.ScrollToVerticalOffset(viewer.VerticalOffset + section.TranslatePoint(new Point(), viewer).Y - 6);
            await Layout(window, 484, 920);
            Capture(root, $"midi-review-{theme}-{language}", 484, 920);
            drafts[2].TargetAppName = "Spotify";
            Assert.True(editor.CanExportAllMidi);
            model.SettingsLanguageDraft = language == "en" ? "es" : "en";
            await Layout(window, 484, 920);
            Assert.Same(drafts[2], list.SelectedItem);
            Assert.Equal(model.Localization["Ui_Disabled"], drafts[3].MappingStatus);
            drafts[2].TargetAppName = "A very long application name for testing the controller selector";
            await Layout(window, 414, 920);
            var item = Assert.IsType<ListBoxItem>(list.ItemContainerGenerator.ContainerFromIndex(2));
            Assert.Equal(drafts[2].MappingSummary, AutomationProperties.GetName(item));
            Assert.Equal(drafts[2].MappingSummary, item.ToolTip);
            AssertVisible(item, list);
            for (int index = drafts.Count; index > 1; index--) editor.SelectedMidiVolumeControl!.RemoveCommand.Execute(null);
            await Layout(window, 414, 920);
            Assert.Equal(Visibility.Collapsed, list.Visibility);
            Assert.Same(Assert.Single(drafts), form.Content);
            drafts[0].RemoveCommand.Execute(null);
            await Layout(window, 414, 920);
            Assert.Equal(Visibility.Collapsed, form.Visibility);
            Assert.Null(form.Content);
            WpfVisualAssertions.NoBindingErrors(section);
        }, initialTab: 3);

        [Theory]
        [InlineData(AppTheme.Dark, "en")]
        [InlineData(AppTheme.Light, "en")]
        [InlineData(AppTheme.Dark, "es")]
        [InlineData(AppTheme.Light, "es")]
        public Task FeedbackFieldsFitAndTrackDraftChanges(AppTheme theme, string language) => WithWindow(theme, async (window, model) =>
        {
            model.SettingsLanguageDraft = language;
            model.SettingsEditor.AddMidiVolumeControl();
            var draft = Assert.Single(model.SettingsMidiVolumeControlsDraft);
            draft.Control = "Midi:Ch1:CC7";
            var root = (FrameworkElement)window.Content;
            var panel = Assert.Single(WpfVisualTree.Descendants(root).OfType<SettingsShortcutsPanel>());
            var faders = (Expander)panel.FindName("MidiVolumeControlsExpander");
            var viewer = (ScrollViewer)window.FindName("MainContentScrollViewer");
            await Layout(window, 414, 840);
            Assert.True(faders.IsExpanded);
            var port = Assert.Single(WpfVisualTree.Descendants(faders).OfType<TextBox>(), field => field.Name == "MidiFeedbackPort");
            var note = Assert.Single(WpfVisualTree.Descendants(faders).OfType<TextBox>(), field => field.Name == "MidiMuteNote");
            var pickup = Assert.Single(WpfVisualTree.Descendants(faders).OfType<CheckBox>(),
                field => Equals(field.Content, model.Localization["Ui_MidiPickup"]));
            var exportAll = Assert.Single(WpfVisualTree.Descendants(faders).OfType<Button>(), button => Equals(button.Tag, "ExportAllMidi"));
            var export = Assert.Single(WpfVisualTree.Descendants(faders).OfType<Button>(), button => Equals(button.Tag, "ExportMidi"));
            var input = Assert.Single(WpfVisualTree.Descendants(faders).OfType<TextBox>(),
                field => AutomationProperties.GetName(field) == model.Localization["Ui_MidiControl"]);
            Assert.True(port.IsEnabled);
            Assert.False(note.IsEnabled);
            Assert.Equal(model.Localization["Ui_MidiOutputPort"], AutomationProperties.GetName(port));
            Assert.Equal(model.Localization["Ui_MidiMuteNote"], AutomationProperties.GetName(note));
            port.SetCurrentValue(TextBox.TextProperty, "Studio Controller");
            await Layout(window, 414, 840);
            Assert.True(note.IsEnabled);
            note.SetCurrentValue(TextBox.TextProperty, "64");
            pickup.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
            Assert.Equal("64", draft.MuteNoteText);
            Assert.True(draft.SoftTakeover);
            Assert.False(draft.HasValidationError);

            foreach (double width in SettingsLayoutWidths)
            {
                await Layout(window, width, 840);
                viewer.ScrollToVerticalOffset(viewer.VerticalOffset + faders.TranslatePoint(new Point(), viewer).Y - 6);
                await Layout(window, width, 840);
                Capture(root, $"midi-settings-{theme}-{language}-{width}", (int)width, 840);
                Assert.True(export.IsEnabled);
                Assert.InRange(Math.Abs(input.TranslatePoint(new Point(), port).X), 0, 1);
                foreach (Button action in WpfVisualTree.Descendants(faders).OfType<Button>())
                    AssertVisible(action, faders);

                foreach (Control field in new Control[] { port, note, pickup })
                {
                    AssertVisible(field, faders);
                    Assert.True(field.ActualWidth > 0);
                    Assert.Equal(model.Localization[field == pickup ? "Ui_MidiPickupHelp" : "Validation_MidiFeedbackHelp"],
                        AutomationProperties.GetHelpText(field));
                }

                foreach (TextBox field in new[] { port, note })
                {
                    var label = Assert.Single(WpfVisualTree.Descendants(faders).OfType<Label>(), item => item.Target == field);
                    Assert.Equal(AutomationProperties.GetName(field), label.Content);
                    AssertVisible(label, faders);
                    Point origin = label.TranslatePoint(new Point(), field);
                    Assert.InRange(Math.Abs(origin.X), 0, 1);
                    Assert.InRange(Math.Abs(origin.Y + label.ActualHeight), 0, 1);
                }

                WpfVisualAssertions.NoBindingErrors(faders);
            }

            note.SetCurrentValue(TextBox.TextProperty, "1000");
            await Layout(window, 414, 840);
            Assert.True(draft.HasValidationError);
            Assert.False(export.IsEnabled);
            Assert.False(exportAll.IsEnabled);
            Assert.Contains(WpfVisualTree.Descendants(faders).OfType<TextBlock>(),
                text => text.Text == model.Localization["Validation_MidiFeedbackHelp"] && text.Visibility == Visibility.Visible);
            viewer.ScrollToVerticalOffset(viewer.VerticalOffset + faders.TranslatePoint(new Point(), viewer).Y - 6);
            await Layout(window, 414, 840);
            Capture(root, $"midi-settings-{theme}-{language}-invalid", 414, 840);
            port.Clear();
            Assert.True(note.IsEnabled);
            note.Clear();
            await Layout(window, 414, 840);
            Assert.False(draft.HasValidationError);
            Assert.False(note.IsEnabled);
            Assert.True(export.IsEnabled);
            Assert.True(exportAll.IsEnabled);

            // Exercise the selectable discovery summary using synthetic names, without enumerating hardware.
            model.SettingsEditor.ApplyDetectedMidiPorts(new(DetectedInputs), new(DetectedOutputs));
            model.SettingsMidiIncludedPortsDraft = "Studio";
            model.SettingsMidiPortFilterExpanded = true;
            var filter = (Expander)panel.FindName("MidiPortFilterExpander");
            await Layout(window, 414, 580);
            viewer.ScrollToVerticalOffset(viewer.VerticalOffset + filter.TranslatePoint(new Point(), viewer).Y - 6);
            await Layout(window, 414, 580);
            Capture(root, $"midi-settings-{theme}-{language}-ports", 414, 580);
            var summary = Assert.Single(WpfVisualTree.Descendants(filter).OfType<TextBox>(), field => field.IsReadOnly);
            Assert.Contains("Desktop USB MIDI Controller", summary.Text, StringComparison.Ordinal);
            AssertVisible(summary, filter);
            model.SettingsEditor.ApplyDetectedMidiPorts(new(DetectedInputs), new([], "midi-discovery-timeout"));
            await Layout(window, 414, 580);
            Assert.Contains("Studio Controller", summary.Text, StringComparison.Ordinal);
            Assert.Contains(model.Localization["Ui_MidiOutputDiscoveryUnavailable"], summary.Text, StringComparison.Ordinal);
            Assert.DoesNotContain("Desktop USB MIDI Controller", summary.Text, StringComparison.Ordinal);
            AssertVisible(summary, filter);
            WpfVisualAssertions.NoBindingErrors(filter);
        }, initialTab: 3);
    }
}
