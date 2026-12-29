using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Automation.Provider;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.TestDoubles;
using AudioPilot.ViewModels;
using static AudioPilot.Tests.Helpers.WpfWindowLayout;

namespace AudioPilot.Tests.Windows;

[Collection("WpfApplicationIsolation")]
public sealed partial class RoutineEditorWindowTests
{
    [Fact]
    public Task NameLimitsRespectJoinedEmojiAndReplacementSelections() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, () =>
        {
            using var model = CreateModel();
            var window = new RoutineEditorWindow(model);
            try
            {
                var field = (TextBox)window.FindName("RoutineNameTextBox");
                field.SetCurrentValue(TextBox.TextProperty, new string('N', AudioRoutine.MaxNameLength));
                field.Select(3, 4);
                const string emoji = "👩🏽‍💻";
                var composition = new TextComposition(InputManager.Current, field, emoji);
                var input = new TextCompositionEventArgs(Keyboard.PrimaryDevice, composition)
                {
                    RoutedEvent = TextCompositionManager.PreviewTextInputEvent,
                };
                field.RaiseEvent(input);
                Assert.True(input.Handled);
                Assert.True(Paste(emoji).CommandCancelled);
                Assert.Equal("A", Paste("A" + emoji).DataObject.GetData(DataFormats.UnicodeText));
                Assert.Equal("🇨🇦", Paste("🇨🇦").DataObject.GetData(DataFormats.UnicodeText));

                DataObjectPastingEventArgs Paste(string text)
                {
                    var data = new DataObject(DataFormats.UnicodeText, text);
                    var paste = new DataObjectPastingEventArgs(data, false, DataFormats.UnicodeText);
                    field.RaiseEvent(paste);
                    return paste;
                }
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        }));

    [Theory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public Task LowerOnlyVolumeModesRoundTripAndRemainExclusive(AppTheme theme) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(theme, async () =>
        {
            using var model = new RoutineEditorViewModel([], [], new AudioRoutine
            {
                Name = "Night",
                OutputVolumePercent = 25,
                OutputVolumeLowerOnly = true,
                RouteToApplication = true,
                TargetAppPath = @"C:\Apps\Voice.exe",
                AppVolumePercent = 30,
                AppAudioRules = [new() { AppPath = @"C:\Apps\Music.exe", VolumePercent = 40, Duck = true }],
            }, preloadNetworks: false);
            var window = new RoutineEditorWindow(model);
            try
            {
                model.SelectedSection = RoutineEditorSection.Actions;
                Layout(window, 880, 700);
                Assert.Equal(1, window.OutputVolumeModeBox.SelectedIndex);
                Assert.Equal(0, window.AppVolumeModeBox.SelectedIndex);
                window.AppVolumeModeBox.SetCurrentValue(Selector.SelectedIndexProperty, 1);
                model.EditAppAudioRule(Assert.Single(model.AppAudioRules));
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.DataBind);
                Assert.Equal(2, window.NewAppAudioRuleVolumeModeBox.SelectedIndex);
                window.NewAppAudioRuleVolumeModeBox.SetCurrentValue(Selector.SelectedIndexProperty, 1);
                Assert.True(model.AddAppAudioRule());
                var saved = model.BuildRoutine();
                Assert.True(saved.AppVolumeLowerOnly);
                Assert.True(saved.OutputVolumeLowerOnly);
                var rule = Assert.Single(saved.AppAudioRules!);
                Assert.False(rule.Duck);
                Assert.True(rule.LowerOnly);
                Assert.Contains("≤ 40%", saved.TargetSummary, StringComparison.Ordinal);
            }
            finally { window.Close(); }
        }));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ScheduleFieldsPreserveZoneWhenFirstShownAndRevisited(bool trigger) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, async () =>
        {
            using var model = CreateModel();
            var window = new RoutineEditorWindow(model);
            try
            {
                model.SelectedSection = trigger ? RoutineEditorSection.Triggers : RoutineEditorSection.Conditions;
                if (trigger)
                {
                    Assert.Null(window.InlineTriggerEditorCard.Child);
                    window.NewTriggerButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    model.ActiveTriggerDraft!.ScheduleTimeZoneId = "UTC";
                }
                else
                {
                    model.IsConditionsExpanded = true;
                    model.ConditionTimeZoneId = "UTC";
                }

                string name = trigger ? "ScheduleTimeZoneComboBox" : "ConditionTimeZoneComboBox";
                IEnumerable<ComboBox> ZoneFields() => WpfVisualTree.Descendants((FrameworkElement)window.Content)
                    .OfType<ComboBox>().Where(box => box.Name == name);
                void ShowSchedule(bool visible)
                {
                    if (trigger) model.ActiveTriggerDraft!.SelectedTriggerMode = visible ? "Scheduled" : "Device change";
                    else model.RequireTimeWindow = visible;
                    Layout(window, 880, 700);
                }

                ShowSchedule(false);
                if (trigger)
                {
                    var triggerPanel = Assert.IsType<AudioPilot.Controls.RoutineTriggerEditorPanel>(window.InlineTriggerEditorCard.Child);
                    Assert.Same(model.ActiveTriggerDraft, triggerPanel.DataContext);
                    Assert.False(model.ActiveTriggerDraft!.IsScheduledTriggerSelected);
                }
                Assert.Empty(ZoneFields());
                ShowSchedule(true);
                var field = Assert.Single(ZoneFields());
                await TestExecutionGuards.WaitUntilAsync(() => field.Items.Count > 0, "Time zones did not load", TimeSpan.FromSeconds(5));
                Assert.Equal("UTC", field.SelectedValue);
                // Windows can supply a Latin UTC prefix even when the surrounding editor is Arabic.
                var host = new ContentPresenter { FlowDirection = FlowDirection.RightToLeft, ContentTemplate = field.ItemTemplate };
                LocalizationContext.SetService(host, new LocalizationService("ar"));
                host.Content = new ScheduleTimeZoneOption("UTC", "(UTC) Coordinated Universal Time");
                host.ApplyTemplate();
                await Dispatcher.Yield(DispatcherPriority.Background);
                var zoneLabel = Assert.IsType<TextBlock>(VisualTreeHelper.GetChild(host, 0));
                Assert.Equal("(UTC) Coordinated Universal Time", zoneLabel.Text);
                Assert.Equal(FlowDirection.LeftToRight, zoneLabel.FlowDirection);
                host.Content = new ScheduleTimeZoneOption("UTC", "التوقيت العالمي");
                await Dispatcher.Yield(DispatcherPriority.Background);
                Assert.Equal("التوقيت العالمي", zoneLabel.Text);
                Assert.Equal(FlowDirection.RightToLeft, zoneLabel.FlowDirection);

                field.SetCurrentValue(Selector.SelectedValueProperty, "Pacific Standard Time");
                ShowSchedule(false);
                ShowSchedule(true);
                Assert.Equal("Pacific Standard Time", field.SelectedValue);
                Assert.Equal("Pacific Standard Time", trigger ? model.ActiveTriggerDraft!.ScheduleTimeZoneId : model.ConditionTimeZoneId);

                if (trigger)
                {
                    var panel = Assert.IsType<AudioPilot.Controls.RoutineTriggerEditorPanel>(window.InlineTriggerEditorCard.Child);
                    panel.CancelTriggerButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    window.NewTriggerButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.Same(panel, window.InlineTriggerEditorCard.Child);
                    model.ActiveTriggerDraft!.ScheduleTimeZoneId = "UTC";
                    ShowSchedule(true);
                    await TestExecutionGuards.WaitUntilAsync(() => Equals(Assert.Single(ZoneFields()).SelectedValue, "UTC"),
                        "A new draft did not select its own time zone", TimeSpan.FromSeconds(5));
                    Assert.Equal("UTC", model.ActiveTriggerDraft.ScheduleTimeZoneId);
                }
            }
            finally { window.Close(); }
        }));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task DeviceChoicesKeepOneSelectedEndpointThroughRenameAndReconnection(bool triggerEditor) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, () =>
        {
            var outputs = new RoutineDeviceOptions { new() { Id = "same", Name = "Before", StableId = "dock" } };
            using var model = new RoutineEditorViewModel(outputs, [new() { Id = "same", Name = "Microphone" }]);
            if (triggerEditor)
            {
                model.AddAutomaticTrigger();
                model.SelectedTriggerMode = "Device change";
            }
            else { model.RequireDevice = true; model.IsConditionsExpanded = true; model.SelectedSection = RoutineEditorSection.Conditions; }

            Window window = triggerEditor
                ? new RoutineTriggerEditorWindow(model, (_, _, _) => { }, (_, _, _) => Task.CompletedTask)
                : new RoutineEditorWindow(model);
            try
            {
                Layout(window, 564, 620);
                string property = triggerEditor ? nameof(RoutineTriggerDraftViewModel.SelectedChangeTarget) : nameof(model.SelectedRequiredDevice);
                var picker = Assert.Single(WpfVisualTree.Descendants((FrameworkElement)window.Content).OfType<ComboBox>(), combo =>
                    System.Windows.Data.BindingOperations.GetBinding(combo, Selector.SelectedItemProperty)?.Path.Path == property);
                picker.SelectedIndex = triggerEditor ? 3 : 0;
                outputs.Refresh([new() { Id = "same", Name = "After" }]);
                CheckSelection("After");
                outputs.Refresh([]);
                CheckSelection("After");
                outputs.Refresh([new() { Id = "same", Name = "Reconnected", StableId = "dock" }]);
                CheckSelection("Reconnected");

                void CheckSelection(string name)
                {
                    Layout(window, 564, 620);
                    Assert.Equal(triggerEditor ? 5 : 1, picker.Items.Count);
                    var selected = Assert.IsType<RoutineDeviceReference>(picker.SelectedItem);
                    Assert.True(selected.Playback);
                    Assert.Equal(name, selected.Name);
                    Assert.Equal("dock", selected.StableId);
                    Assert.Equal(selected, triggerEditor ? model.SelectedAvailabilityDevice : model.SelectedRequiredDevice);
                }
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        }));

    [Fact]
    public Task DeviceTargetsCancelLongNameHelpWhenTheSelectionChanges() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, () =>
        {
            string name = string.Join(" ", Enumerable.Repeat("Studio USB audio interface", 5));
            using var model = new RoutineEditorViewModel([new() { Id = "out", Name = name }],
                [new() { Id = "in", Name = name }], preloadNetworks: false)
            {
                SelectedSection = RoutineEditorSection.Actions,
                IsCommunicationsExpanded = true,
            };
            var window = new RoutineEditorWindow(model);
            try
            {
                Layout(window, 424, 620);
                foreach (var picker in new[] { window.OutputDeviceBox, window.InputDeviceBox,
                    window.CommunicationsOutputBox, window.CommunicationsInputBox })
                {
                    picker.SelectedIndex = picker.Items.Count - 1;
                    Layout(window, 424, 620);
                    Assert.True(AudioPilot.Behaviors.TrimmedTextPopupBehavior.IsTextTrimmed(picker));
                    // Constrain the actual dropdown list independently of the one-line selection.
                    var popup = (Popup)picker.Template.FindName("PART_Popup", picker);
                    var list = (FrameworkElement)popup.Child;
                    LocalizationContext.SetService(list, LocalizationContext.GetService(picker));
                    list.Measure(new Size(440, 420));
                    list.Arrange(new Rect(new Point(), list.DesiredSize));
                    list.UpdateLayout();
                    var row = Assert.Single(WpfVisualTree.Descendants(list).OfType<TextBlock>(), text => text.Text == name);
                    Assert.Equal(TextWrapping.Wrap, row.TextWrapping);
                    Assert.False(AudioPilot.Behaviors.TrimmedTextPopupBehavior.IsTextTrimmed(row));
                    Assert.True(AudioPilot.Behaviors.TrimmedTextPopupBehavior.IsTextTrimmed(picker));
                    var help = Assert.Single(Microsoft.Xaml.Behaviors.Interaction.GetBehaviors(picker)
                        .OfType<AudioPilot.Behaviors.TrimmedTextPopupBehavior>());
                    using var pending = new CancellationTokenSource();
                    CancellationToken token = pending.Token;
                    TestPrivateAccess.SetField(help, "_hoverDelayCts", pending);
                    picker.SelectedIndex = 0;
                    Assert.True(token.IsCancellationRequested);
                    Layout(window, 424, 620);
                    Assert.False(AudioPilot.Behaviors.TrimmedTextPopupBehavior.IsTextTrimmed(picker));
                }
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        }));

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task DeviceNameHelpRecognizesClippedAndVisibleSelections(bool triggerEditor) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, () =>
        {
            using var model = CreateModel();
            if (triggerEditor)
            {
                model.AddAutomaticTrigger();
                model.SelectedTriggerMode = "Device change";
            }
            else { model.RequireDevice = true; model.IsConditionsExpanded = true; model.SelectedSection = RoutineEditorSection.Conditions; }
            Window window = triggerEditor
                ? new RoutineTriggerEditorWindow(model, (_, _, _) => { }, (_, _, _) => Task.CompletedTask)
                : new RoutineEditorWindow(model);
            try
            {
                Layout(window, 564, 620);
                string property = triggerEditor ? nameof(RoutineTriggerDraftViewModel.SelectedChangeTarget) : nameof(model.SelectedRequiredDevice);
                var picker = Assert.Single(WpfVisualTree.Descendants((FrameworkElement)window.Content).OfType<ComboBox>(), combo =>
                    System.Windows.Data.BindingOperations.GetBinding(combo, Selector.SelectedItemProperty)?.Path.Path == property);
                picker.ItemsSource = new RoutineDeviceReference[]
                {
                    new() { Id = "long", Name = string.Join(" ", Enumerable.Repeat("Long device name", 12)) },
                    new() { Id = "short", Name = "Speakers" },
                };
                picker.SelectedIndex = 0;
                Layout(window, 564, 620);
                Assert.True(AudioPilot.Behaviors.TrimmedTextPopupBehavior.IsTextTrimmed(picker));
                var help = Microsoft.Xaml.Behaviors.Interaction.GetBehaviors(picker).OfType<AudioPilot.Behaviors.HoverInfoPopupBehavior>().Single();
                using var pending = new CancellationTokenSource();
                CancellationToken token = pending.Token;
                TestPrivateAccess.SetField(help, "_hoverDelayCts", pending);
                picker.SelectedIndex = 1;
                Assert.True(token.IsCancellationRequested);
                Layout(window, 564, 620);
                Assert.False(AudioPilot.Behaviors.TrimmedTextPopupBehavior.IsTextTrimmed(picker));
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        }));

    [Fact]
    public Task TriggerValidationChangesLanguageWithoutResettingTheDraft() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, async () =>
        {
            var language = new LocalizationService("en");
            using var model = CreateModel();
            model.AddAutomaticTrigger();
            model.SelectedTriggerMode = "Application";
            model.TriggerAppPath = "unfinished application path";
            var window = new RoutineTriggerEditorWindow(model, (_, _, _) => { }, (_, _, _) => Task.CompletedTask);
            LocalizationContext.SetService(window, language);
            try
            {
                Assert.False(model.ConfirmTriggerEdit());
                var error = Assert.IsType<LocalizedText>(model.TriggerEditorErrorText);
                Layout(window, 564, 620);
                var message = window.TriggerEditorPanel.TriggerValidationMessage;
                string english = message.Text;
                Assert.Equal(model.TriggerEditorError, english);
                language.SetLanguage("es");
                await window.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle);
                Assert.Equal(language.Format(error), message.Text);
                Assert.NotEqual(english, message.Text);
                Assert.Same(error, model.TriggerEditorErrorText);
                Assert.True(model.IsEditingAutomaticTrigger);
                Assert.Empty(model.TriggerEntries);
                Assert.Equal("unfinished application path", model.TriggerAppPath);
                Assert.False(window.IsVisible);
            }
            finally { window.Close(); }
        }));

    private static readonly string[] EditorLanguages = ["en", "es", "en"];

    [Theory]
    [InlineData(AppTheme.Dark, 424)]
    [InlineData(AppTheme.Light, 424)]
    [InlineData(AppTheme.Dark, 572)]
    [InlineData(AppTheme.Light, 572)]
    public Task RoutineEditorLocalizesRemainingMessagesAndKeepsAlignedSectionsAndDrafts(AppTheme theme, double width) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(theme, async () =>
        {
            var language = new LocalizationService("en");
            using var model = CreateModel();
            string pendingName = new('N', AudioRoutine.MaxNameLength - 1);
            model.Name = pendingName;
            model.OutputVolumePercentText = "65";
            model.RouteToApplication = true;
            model.RequireTimeWindow = true;
            model.ConditionStart = "09:15";
            model.IsConditionsExpanded = true;
            var window = new RoutineEditorWindow(model, localization: language);
            try
            {
                var volume = (Expander)window.FindName("VolumeTargetsExpander");
                var remaining = (TextBlock)window.FindName("RoutineNameRemainingText");
                var timeZone = (TextBlock)window.FindName("ConditionTimeZoneText");
                var viewer = (ScrollViewer)window.FindName("RoutineEditorScrollViewer");
                volume.IsExpanded = true;
                Layout(window, width, 620);
                viewer.ScrollToVerticalOffset(80);
                Layout(window, width, 620);
                double offset = viewer.VerticalOffset;
                foreach (string code in EditorLanguages)
                {
                    language.SetLanguage(code);
                    await window.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle);
                    Layout(window, width, 620);
                    bool spanish = code == "es";
                    Assert.Equal(spanish ? "Editor de rutinas" : "Routine Editor", window.Title);
                    Assert.Equal(spanish ? "Dispositivo de salida de comunicaciones" : "Communications output device",
                        AutomationProperties.GetName((ComboBox)window.FindName("CommunicationsOutputBox")));
                    Assert.Equal(spanish ? "Dispositivo de entrada de comunicaciones" : "Communications input device",
                        AutomationProperties.GetName((ComboBox)window.FindName("CommunicationsInputBox")));
                    Assert.Equal(spanish ? "1 carácter restante" : "1 character remaining", remaining.Text);
                    Assert.StartsWith(spanish ? "Zona horaria: " : "Time zone: ", timeZone.Text, StringComparison.Ordinal);
                    Assert.Contains(TimeZoneDisplayFormatter.FormatRoutineZone(TimeZoneInfo.Local.Id), timeZone.Text, StringComparison.Ordinal);
                    Assert.True(volume.IsExpanded);
                    Assert.True(model.IsConditionsExpanded);
                    Assert.Equal(pendingName, model.Name);
                    Assert.Equal("65", model.OutputVolumePercentText);
                    Assert.Equal("09:15", model.ConditionStart);
                    Assert.InRange(Math.Abs(viewer.VerticalOffset - offset), 0, 1);
                    string summary = ((TextBlock)window.FindName("RoutineSummaryText")).Text;
                    Assert.Contains(spanish ? "Volumen de salida: 65%" : "Output volume: 65%", summary, StringComparison.Ordinal);
                    Assert.Contains(spanish ? "Aplicación: Aplicación" : "App: Application", summary, StringComparison.Ordinal);
                    Assert.Equal(spanish ? "Actualizar rutina" : "Update routine", ((Button)window.FindName("SaveRoutineButton")).Content);
                    AssertFieldsWithin((FrameworkElement)viewer.Content, viewer);
                    model.Name = pendingName[..^1];
                    Layout(window, width, 620);
                    Assert.Equal(spanish ? "2 caracteres restantes" : "2 characters remaining", remaining.Text);
                    model.Name = pendingName;
                    Layout(window, width, 620);
                }
                WpfVisualAssertions.NoBindingErrors((FrameworkElement)window.Content);
            }
            finally { window.Close(); }
        }));

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task SectionHeadersExposeTheirNamesAndCurrentSummaries(AppTheme theme)
        => SharedStaDispatcherHost.RunAsync(() => WithResources(theme, () =>
        {
            using var model = CreateModel();
            var window = new RoutineEditorWindow(model);
            try
            {
                Layout(window, 564, 620);
                (RoutineEditorSection Section, string Field, string Name, string Summary)[] sections =
                [
                    (RoutineEditorSection.Actions, "CommunicationsExpander", "Communications devices", model.CommunicationsSummary),
                    (RoutineEditorSection.Actions, "VolumeTargetsExpander", "Volume, mute & monitoring", model.VolumeTargetsSummary),
                    (RoutineEditorSection.Actions, "AppAudioRulesExpander", "Per-app audio rules", model.AppAudioRuleCount),
                    (RoutineEditorSection.Triggers, "HotkeyCyclingExpander", "Cycle routines with one shortcut", model.HotkeyCyclingSummary),
                    (RoutineEditorSection.Conditions, "ConditionsExpander", "Only when… (all must pass)", model.ConditionsSummary),
                ];
                foreach (var (Section, Field, Name, Summary) in sections)
                {
                    model.SelectedSection = Section;
                    Layout(window, 564, 620);
                    var expander = (Expander)window.FindName(Field);
                    var toggle = (ToggleButton)expander.Template.FindName("HeaderToggle", expander);
                    var peer = UIElementAutomationPeer.CreatePeerForElement(toggle)!;
                    Assert.Equal(Name, peer.GetName());
                    Assert.Equal(Summary, peer.GetItemStatus());
                    if (Field == "CommunicationsExpander")
                        Assert.Contains("Communications targets require System defaults routing.", peer.GetHelpText(), StringComparison.Ordinal);
                }

                model.SelectedSection = RoutineEditorSection.Actions;
                Layout(window, 564, 620);

                var volume = (Expander)window.FindName("VolumeTargetsExpander");
                var header = (ToggleButton)volume.Template.FindName("HeaderToggle", volume);
                var volumePeer = UIElementAutomationPeer.CreatePeerForElement(header)!;
                model.OutputVolumePercentText = "65";
                Layout(window, 564, 620);
                Assert.Equal("Volume, mute & monitoring", volumePeer.GetName());
                Assert.Equal(model.VolumeTargetsSummary, volumePeer.GetItemStatus());
                Assert.Contains("65", volumePeer.GetItemStatus(), StringComparison.Ordinal);

                var plain = new Expander { Header = "Plain section", Style = (Style)Application.Current.Resources["AppExpanderStyle"] };
                plain.ApplyTemplate();
                var plainHeader = (ToggleButton)plain.Template.FindName("HeaderToggle", plain);
                Assert.Equal("Plain section", UIElementAutomationPeer.CreatePeerForElement(plainHeader)!.GetName());
                WpfVisualAssertions.NoBindingErrors((FrameworkElement)window.Content);
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        }));

    private static readonly string[] FooterNames = ["CheckRoutineButton", "SaveRoutineButton", "RoutineSummaryText"];

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public async Task EditableComboBoxes_KeepTheEndOfLongTextAccessible(AppTheme theme)
    {
        await SharedStaDispatcherHost.RunAsync(() => WithResources(theme, () =>
        {
            var combo = new ComboBox
            {
                IsEditable = true,
                Height = 32,
                FontSize = 13,
                Text = "A deliberately long network name that still needs to remain fully editable"
            };
            var window = new Window { Content = combo };
            try
            {
                Layout(window, 240, 32);
                var input = (TextBox)combo.Template.FindName("PART_EditableTextBox", combo);
                input.CaretIndex = input.Text.Length;
                input.ScrollToHorizontalOffset(10000);
                Layout(window, 240, 32);
                Rect last = input.GetRectFromCharacterIndex(input.Text.Length);
                Assert.False(last.IsEmpty);
                Assert.InRange(last.Left, 0, input.ActualWidth);
                Assert.True(input.HorizontalOffset > 0);
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        }));
    }

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public async Task RequirementsShowTheResolvedAppWithoutChangingItsIdentity(AppTheme theme)
    {
        await SharedStaDispatcherHost.RunAsync(() => WithResources(theme, () =>
        {
            using var model = CreateModel();
            var window = new RoutineEditorWindow(model);
            try
            {
                TestPrivateAccess.SetField(window, "_hasQueuedPackagedAppsPreload", true);
                model.RequiredApplicationPath = "Example.Media_1234567890abc!Player";
                model.SetPackagedApplicationDisplayNames([new("Music Player", model.RequiredApplicationPath, "Example.Media_1234567890abc", "Player")]);
                model.SelectedSection = RoutineEditorSection.Conditions;
                Layout(window, 564, 620);
                var expander = (Expander)window.FindName("ConditionsExpander");
                expander.IsExpanded = true;
                Layout(window, 564, 620);
                Assert.True(expander.IsExpanded, $"Requirement expansion reset; view-model value={model.IsConditionsExpanded}");
                var picker = (AudioPilot.Controls.AppTargetPickerControl)window.FindName("RequiredApplicationPicker");
                var text = picker.ResolvedAppTextBlock;
                var name = picker.ResolvedAppNameRun;
                Assert.Equal(Visibility.Visible, text.Visibility);
                Assert.True(text.ActualHeight > 0);
                Assert.Equal("Music Player", name.Text);
                Assert.Contains("Running: Music Player", model.ConditionsSummary, StringComparison.Ordinal);
                Assert.Equal(((SolidColorBrush)Application.Current.Resources["AccentTextBrush"]).Color, ((SolidColorBrush)name.Foreground).Color);
                Assert.Equal("Example.Media_1234567890abc!Player", model.BuildRoutine().Conditions.ApplicationPath);
                text.BringIntoView();
                window.Dispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
                WpfVisualAssertions.NoBindingErrors((FrameworkElement)window.Content);
                Capture((FrameworkElement)window.Content, $"routine-requirements-{theme}.png");
                model.RequiredApplicationPath = string.Empty;
                Layout(window, 564, 620);
                Assert.Equal(Visibility.Collapsed, text.Visibility);
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        }));
    }

    [Theory]
    [InlineData(AppTheme.Dark, 13)]
    [InlineData(AppTheme.Light, 13)]
    [InlineData(AppTheme.Dark, 16)]
    [InlineData(AppTheme.Light, 16)]
    public async Task SingleLineInputs_DoNotScrollVerticallyOrClipTheirText(AppTheme theme, double fontSize)
    {
        await SharedStaDispatcherHost.RunAsync(() => WithResources(theme, () =>
        {
            var input = new TextBox { Height = 32, FontSize = fontSize, Text = @"C:\Apps\An example application with a deliberately long folder name\Player.exe" };
            var window = new Window { Content = input };
            try
            {
                Layout(window, 280, 32);
                var host = (ScrollViewer)input.Template.FindName("PART_ContentHost", input);
                Assert.InRange(host.ScrollableHeight, 0, .25);
                input.ScrollToVerticalOffset(100);
                Layout(window, 280, 32);
                Assert.Equal(0, input.VerticalOffset);
                Rect character = input.GetRectFromCharacterIndex(0);
                Assert.False(character.IsEmpty);
                Assert.InRange(character.Top, 0, input.ActualHeight);
                Assert.InRange(character.Bottom, 0, input.ActualHeight);
                Assert.InRange((character.Top + character.Bottom) / 2, input.ActualHeight / 2 - 1, input.ActualHeight / 2 + 1);
                input.ScrollToHorizontalOffset(100);
                Layout(window, 280, 32);
                Assert.True(input.HorizontalOffset > 0);
                input.AcceptsReturn = true;
                input.TextWrapping = TextWrapping.Wrap;
                input.VerticalScrollBarVisibility = ScrollBarVisibility.Auto;
                input.Height = 80;
                input.Text = string.Join('\n', Enumerable.Repeat("Multiline diagnostics report", 12));
                Layout(window, 280, 80);
                input.ScrollToEnd();
                Layout(window, 280, 80);
                Assert.True(input.VerticalOffset > 0);
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        }));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task ValidationNavigatesToTheReportedErrorWhenSeveralSectionsAreInvalid(bool testRun) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, async () =>
        {
            using var model = CreateModel();
            model.Name = "";
            model.RequireTimeWindow = true;
            model.ConditionStart = "invalid";
            var window = new RoutineEditorWindow(model, checkRoutine: (_, _) => throw new InvalidOperationException(),
                testRoutine: (_, _) => throw new InvalidOperationException());
            try
            {
                Assert.Equal("RoutineName", model.ValidationIssues[0].FieldKey);
                var button = testRun ? window.TestRoutineButton : window.CheckRoutineButton;
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await window.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle);
                Assert.Equal(RoutineEditorSection.Conditions, model.SelectedSection);
                Assert.Equal(model.Validate(), window.ReadinessText.Text);
                string warning = LocalizationContext.GetService(window)["Routine_ValidationIssuesHeading"];
                var tab = UIElementAutomationPeer.CreatePeerForElement(window.ConditionsSectionTab)!;
                var hint = Assert.Single(Microsoft.Xaml.Behaviors.Interaction.GetBehaviors(window.ConditionsSectionTab)
                    .OfType<AudioPilot.Behaviors.HoverInfoPopupBehavior>());
                Assert.Equal(warning, tab.GetItemStatus());
                Assert.Equal(warning, hint.Text);
                Assert.Empty(tab.GetHelpText());
                model.RequireTimeWindow = false;
                button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await window.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle);
                Assert.Empty(tab.GetItemStatus());
                Assert.True(string.IsNullOrEmpty(hint.Text));
                Assert.Equal(warning, AutomationProperties.GetItemStatus(window.ActionsSectionTab));
                Assert.Equal(RoutineEditorSection.Actions, model.SelectedSection);
                Assert.Equal(model.Validate(), window.ReadinessText.Text);
            }
            finally { window.Close(); }
        }));

    [Fact]
    public async Task PresentationMetadataDoesNotInvalidateRoutineReadiness()
    {
        await SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, async () =>
        {
            using var model = CreateModel();
            var pending = new TaskCompletionSource<RoutineReadinessResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            var window = new RoutineEditorWindow(model, checkRoutine: (_, _) => pending.Task);
            try
            {
                ((Button)window.FindName("CheckRoutineButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await model.RefreshNetworksAsync(true);
                TestPrivateAccess.SetField(window, "_hasQueuedPackagedAppsPreload", true);
                model.AddAutomaticTrigger();
                model.CancelTriggerEdit();
                await window.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle);
                Assert.False(((Button)window.FindName("CheckRoutineButton")).IsEnabled);
                pending.SetResult(new(DateTimeOffset.UtcNow, true, "app-running-audio-not-checked",
                    [new("application-routing", "ready", "routine-target-app-running", "Routing may still wait for its audio session.")]));
                await TestExecutionGuards.WaitUntilAsync(() => !TestPrivateAccess.GetField<bool>(window, "_isCheckingRoutine"),
                    "Readiness check did not finish", TimeSpan.FromSeconds(10));
                var text = (TextBlock)window.FindName("ReadinessText");
                Assert.Contains("Ready to run now", text.Text, StringComparison.Ordinal);
                Assert.Contains("audio session", text.Text, StringComparison.Ordinal);
                await model.RefreshNetworksAsync(true);
                Assert.Contains("Ready to run now", text.Text, StringComparison.Ordinal);
                model.Name = "Edited name";
                Assert.Contains("Routine changed", text.Text, StringComparison.Ordinal);
            }
            finally { pending.TrySetResult(new(DateTimeOffset.UtcNow, true, "not-required", [])); window.Close(); }
        }));
    }

    [Fact]
    public async Task ClosingTheEditor_ReleasesReadinessAndIgnoresLateFaults()
    {
        await SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, async () =>
        {
            using var model = CreateModel();
            var pending = new TaskCompletionSource<RoutineReadinessResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            CancellationToken captured = default;
            var window = new RoutineEditorWindow(model, checkRoutine: (_, token) => { captured = token; return pending.Task; });
            try
            {
                ((Button)window.FindName("CheckRoutineButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                window.Close();
                await TestExecutionGuards.WaitUntilAsync(() => !TestPrivateAccess.GetField<bool>(window, "_isCheckingRoutine"),
                    "Closing did not release the readiness check", TimeSpan.FromSeconds(10));
                Assert.True(captured.IsCancellationRequested);
                Assert.False(pending.Task.IsCompleted);
                var text = (TextBlock)window.FindName("ReadinessText");
                string before = text.Text;
                pending.SetException(new InvalidOperationException("Late check failure"));
                await window.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle);
                Assert.Equal(before, text.Text);
            }
            finally { pending.TrySetResult(new(DateTimeOffset.UtcNow, true, "not-required", [])); window.Close(); }
        }));
    }

    [Fact]
    public async Task PackagedAppRefreshFailures_PreserveTheLatestSuccessfulInventory()
    {
        await SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, async () =>
        {
            using var model = CreateModel();
            var window = new RoutineEditorWindow(model);
            var old = new TaskCompletionSource<IReadOnlyList<AudioDeviceHelper.PackagedAppIdentity>>(TaskCreationOptions.RunContinuationsAsynchronously);
            IReadOnlyList<AudioDeviceHelper.PackagedAppIdentity> latest = [new("Music Player", "Music!App", "Music", "App")];
            try
            {
                TestPrivateAccess.SetField(window, "_packagedAppsTask", old.Task);
                TestPrivateAccess.SetField(window, "_packagedAppsTaskStartedAt", Environment.TickCount64);
                Task<IReadOnlyList<AudioDeviceHelper.PackagedAppIdentity>> obsolete = TestPrivateAccess.InvokeNonPublicTask<IReadOnlyList<AudioDeviceHelper.PackagedAppIdentity>>(window, "LoadPackagedAppsAsync", false);
                TestPrivateAccess.SetField(window, "_packagedAppsTask", Task.FromResult(latest));
                await TestPrivateAccess.InvokeNonPublicTask(window, "LoadPackagedAppsAsync", false);
                old.SetException(new InvalidOperationException("Obsolete read failed"));
                Assert.Same(latest, await obsolete);
                Assert.Same(latest, TestPrivateAccess.GetField<IReadOnlyList<AudioDeviceHelper.PackagedAppIdentity>>(window, "_packagedApps"));

                var failed = new TaskCompletionSource<IReadOnlyList<AudioDeviceHelper.PackagedAppIdentity>>(TaskCreationOptions.RunContinuationsAsynchronously);
                TestPrivateAccess.SetField(window, "_packagedAppsTask", failed.Task);
                Task current = TestPrivateAccess.InvokeNonPublicTask(window, "LoadPackagedAppsAsync", false);
                failed.SetException(new InvalidOperationException("Current read failed"));
                await Assert.ThrowsAsync<InvalidOperationException>(() => current);
                Assert.Same(latest, TestPrivateAccess.GetField<IReadOnlyList<AudioDeviceHelper.PackagedAppIdentity>>(window, "_packagedApps"));
            }
            finally { old.TrySetResult([]); window.Close(); }
        }));
    }

    [Fact]
    public async Task ClosingTheEditor_ReleasesPendingPackagedAppDiscovery()
    {
        await SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, async () =>
        {
            using var model = CreateModel();
            var window = new RoutineEditorWindow(model);
            var pending = new TaskCompletionSource<IReadOnlyList<AudioDeviceHelper.PackagedAppIdentity>>(TaskCreationOptions.RunContinuationsAsynchronously);
            try
            {
                TestPrivateAccess.SetField(window, "_packagedAppsTask", pending.Task);
                TestPrivateAccess.SetField(window, "_packagedAppsTaskStartedAt", Environment.TickCount64);
                Task reading = TestPrivateAccess.InvokeNonPublicTask(window, "LoadPackagedAppsAsync", false);
                window.Close();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => reading.WaitAsync(TimeSpan.FromSeconds(5), TestContext.Current.CancellationToken));
                Assert.False(pending.Task.IsCompleted);
            }
            finally { pending.TrySetException(new InvalidOperationException("Late inventory failure")); window.Close(); }
        }));
    }

    [VisualIntegrationFact]
    [Trait(TestCategories.Name, TestCategories.Integration)]
    [Trait(TestCategories.Name, TestCategories.VisualWpf)]
    public Task CancellingAnInlineTriggerReturnsFocusToAddTrigger() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, async () =>
        {
            using var model = CreateModel();
            var window = new RoutineEditorWindow(model);
            try
            {
                TestWindowFactory.ShowWindowForFocusTest(window);
                model.SelectedSection = RoutineEditorSection.Triggers;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.True(window.NewTriggerButton.Focus());
                window.NewTriggerButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                var panel = Assert.IsType<AudioPilot.Controls.RoutineTriggerEditorPanel>(window.InlineTriggerEditorCard.Child);
                Assert.True(panel.TriggerTypeBox.IsKeyboardFocusWithin);
                Assert.True(panel.CancelTriggerButton.Focus());
                panel.CancelTriggerButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.False(model.IsEditingAutomaticTrigger);
                Assert.True(window.NewTriggerButton.IsKeyboardFocused);
            }
            finally { window.Close(); }
        }));

    [VisualIntegrationTheory]
    [Trait("Category", "Integration")]
    [Trait("Category", "VisualWpf")]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public async Task LiveEditor_UsesAnOwnedTriggerDialogAndReturnsToTheRoutine(AppTheme theme)
    {
        await SharedStaDispatcherHost.RunAsync(() => WithResources(theme, () =>
        {
            using var model = CreateModel();
            RoutineEditorWindow? window = null;
            try
            {
                window = new RoutineEditorWindow(model, presentTriggerEditor: dialog =>
                    DialogWindowHelper.ShowOwnedDialog(dialog, window, () =>
                    {
                        try
                        {
                            Assert.Same(window, dialog.Owner);
                            Assert.True(dialog.TriggerEditorPanel.TriggerTypeBox.IsKeyboardFocusWithin);
                            AssertTriggerLayout(dialog);
                        }
                        finally { dialog.DialogResult = false; }
                    }));
                window.Show();
                window.Dispatcher.Invoke(static () => { }, DispatcherPriority.ApplicationIdle);
                ((Button)window.FindName("NewTriggerButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.False(model.IsEditingAutomaticTrigger);
                Assert.True(window.IsVisible);
                Assert.Null(window.ResultRoutine);
            }
            finally { window?.Close(); }
            return Task.CompletedTask;
        }));
    }

    [Theory]
    [InlineData(AppTheme.Dark, 424, 442)]
    [InlineData(AppTheme.Light, 424, 442)]
    [InlineData(AppTheme.Dark, 572, 642)]
    [InlineData(AppTheme.Light, 572, 642)]
    public async Task RoutineFooter_RemainsVisibleWithLongFeedbackAndTracksCollapsedSummaries(AppTheme theme, double width, double height)
    {
        await SharedStaDispatcherHost.RunAsync(() => WithResources(theme, () =>
        {
            using var model = CreateModel();
            var window = new RoutineEditorWindow(model, checkRoutine: (_, _) => throw new InvalidOperationException("Not used"));
            try
            {
                Layout(window, width, height);
                var viewer = (ScrollViewer)window.FindName("RoutineEditorScrollViewer");
                Assert.Equal(0, viewer.VerticalOffset);
                AssertFieldsWithin((FrameworkElement)viewer.Content, viewer);
                foreach (string name in FooterNames)
                {
                    var control = (FrameworkElement)window.FindName(name);
                    Assert.False(viewer.IsAncestorOf(control));
                }
                var readiness = (ScrollViewer)window.FindName("ReadinessPanel");
                readiness.Visibility = Visibility.Visible;
                ((TextBlock)window.FindName("ReadinessText")).Text = string.Join("\n", Enumerable.Repeat("A current requirement needs attention.", 30));
                Layout(window, width, height);
                Assert.InRange(readiness.ActualHeight, 1, 90);
                var content = (FrameworkElement)window.Content;
                foreach (string name in FooterNames)
                {
                    var control = (FrameworkElement)window.FindName(name);
                    Rect bounds = control.TransformToAncestor(content).TransformBounds(new Rect(control.RenderSize));
                    Assert.InRange(bounds.Top, 0, content.ActualHeight);
                    Assert.InRange(bounds.Bottom, 0, content.ActualHeight + 1);
                    Assert.InRange(bounds.Right, 0, content.ActualWidth + 1);
                }
                readiness.Visibility = Visibility.Collapsed;
                model.IsVolumeTargetsExpanded = false;
                ((Expander)window.FindName("VolumeTargetsExpander")).IsExpanded = false;
                model.OutputVolumePercentText = "35";
                Layout(window, width, height);
                var volume = (Expander)window.FindName("VolumeTargetsExpander");
                var summary = Assert.Single(WpfVisualTree.Descendants(volume).OfType<TextBlock>(), text => text.Text == model.VolumeTargetsSummary);
                Assert.Equal(Visibility.Visible, summary.Visibility);
                volume.IsExpanded = true;
                Layout(window, width, height);
                Assert.Equal(Visibility.Collapsed, summary.Visibility);
                WpfVisualAssertions.NoBindingErrors(content);
                Capture(content, $"routine-editor-{theme}-{width}.png");
                Assert.False(window.IsVisible);
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        }));
    }

    [Theory]
    [InlineData(AppTheme.Dark, 360, 360)]
    [InlineData(AppTheme.Light, 360, 360)]
    [InlineData(AppTheme.Dark, 480, 540)]
    [InlineData(AppTheme.Light, 480, 540)]
    public async Task TriggerDialog_FitsEveryTriggerTypeAndCancelDiscardsTheDraft(AppTheme theme, double width, double height)
    {
        await SharedStaDispatcherHost.RunAsync(() => WithResources(theme, () =>
        {
            using var model = CreateModel();
            model.AddAutomaticTrigger();
            var dialog = new RoutineTriggerEditorWindow(model, (_, _, _) => { }, (_, _, _) => Task.CompletedTask);
            try
            {
                foreach (string kind in RoutineEditorViewModel.AvailableTriggerModes)
                {
                    model.SelectedTriggerMode = kind;
                    if (kind == "Application")
                    {
                        model.TriggerAppPath = "Example.MediaSuite_1234567890abc!Player";
                        model.SetResolvedPackagedAppDisplayName("Music Player");
                    }
                    Layout(dialog, width, height);
                    AssertTriggerLayout(dialog);
                    if (kind == "Application")
                    {
                        var picker = dialog.TriggerEditorPanel.TriggerApplicationPicker;
                        var name = picker.ResolvedAppNameRun;
                        Assert.Equal("Music Player", name.Text);
                        Assert.Equal(((SolidColorBrush)Application.Current.Resources["AccentTextBrush"]).Color, ((SolidColorBrush)name.Foreground).Color);
                        var input = picker.TargetTextBox;
                        var buttons = picker.PickerButtonsPanel;
                        Point bottom = input.TranslatePoint(new Point(0, input.ActualHeight), buttons);
                        Assert.InRange(-bottom.Y, 11.5, 12.5);
                    }
                    WpfVisualAssertions.NoBindingErrors((FrameworkElement)dialog.Content);
                    Capture((FrameworkElement)dialog.Content, $"routine-trigger-{theme}-{width}-{kind.Replace(' ', '-')}.png");
                }
                model.SelectedTriggerMode = "Application";
                model.TriggerAppPath = string.Empty;
                ((Button)dialog.FindName("ConfirmTriggerButton")).RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(model.IsEditingAutomaticTrigger);
                Assert.NotNull(model.TriggerEditorError);
                Assert.False(dialog.IsVisible);
            }
            finally { dialog.Close(); }
            Assert.False(model.IsEditingAutomaticTrigger);
            Assert.True(model.CanSaveRoutine);
            Assert.Empty(model.TriggerEntries);
            model.AddAutomaticTrigger();
            Assert.True(model.IsEditingAutomaticTrigger);
            model.CancelTriggerEdit();
            return Task.CompletedTask;
        }));
    }

    [Fact]
    public async Task RoutineButtons_CommitOnlyConfirmedTriggersAndCloseTheirDialogOnOwnerShutdown()
    {
        await SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, () =>
        {
            using var model = CreateModel();
            RoutineEditorWindow? window = null;
            RoutineTriggerEditorWindow? lastDialog = null;
            Action<RoutineTriggerEditorWindow> edit = _ => { };
            window = new RoutineEditorWindow(model, presentTriggerEditor: dialog => { lastDialog = dialog; edit(dialog); });
            try
            {
                var add = (Button)window.FindName("NewTriggerButton");
                edit = _ => { model.SelectedTriggerMode = "Device change"; Assert.True(model.ConfirmTriggerEdit()); };
                add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var first = Assert.Single(model.TriggerEntries);
                Assert.True(lastDialog!.IsClosed);
                edit = _ => { model.SelectedTriggerMode = "Scheduled"; model.ScheduleTime = new(17, 45); Assert.True(model.ConfirmTriggerEdit()); };
                add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(2, model.TriggerEntries.Count);
                model.SelectedSection = RoutineEditorSection.Triggers;
                Layout(window, 424, 442);
                var items = (ItemsControl)window.FindName("AutomaticTriggersItems");
                var buttons = WpfVisualTree.Descendants(items).OfType<Button>().Where(button => Equals(button.Content, "Edit")).ToArray();
                edit = _ => { Assert.Equal(0, model.SelectedTriggerIndex); model.SelectedTriggerMode = "Network"; model.TriggerNetworkName = "Discarded"; };
                buttons[0].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Same(first, model.TriggerEntries[0]);
                Assert.Equal(RoutineTriggerKind.DeviceChange, first.Trigger.Kind);
                edit = dialog =>
                {
                    Assert.Equal(1, model.SelectedTriggerIndex);
                    Layout(dialog, 360, 360);
                    Assert.Equal(45, Assert.Single(WpfVisualTree.Descendants((FrameworkElement)dialog.Content).OfType<ComboBox>(),
                        box => System.Windows.Automation.AutomationProperties.GetName(box) == "Scheduled minute").SelectedIndex);
                    Assert.True(model.ConfirmTriggerEdit());
                };
                buttons[1].RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(new TimeOnly(17, 45), model.BuildRoutine().Triggers[1].Time);
                Assert.True(model.CanSaveRoutine);
                edit = dialog => { window.Close(); Assert.True(dialog.IsClosed); };
                add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.False(model.IsEditingAutomaticTrigger);
                Assert.Equal(2, model.TriggerEntries.Count);
                Assert.Null(window.ResultRoutine);
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        }));
    }

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public async Task NetworkFields_KeepIndependentSelectionsAndRecoverPermissionWarningsAcrossWindows(AppTheme theme)
    {
        await SharedStaDispatcherHost.RunAsync(() => WithResources(theme, async () =>
        {
            IReadOnlyList<string> networks = ["Home", "Office"];
            bool denied = true;
            string warning = new WifiScanResult([], 5).Warning!;
            using var model = CreateModel(_ => Task.FromResult(new NetworkDiscoveryResult(networks, denied ? warning : null)));
            var parent = new RoutineEditorWindow(model);
            model.AddAutomaticTrigger();
            model.SelectedTriggerMode = "Network";
            var child = new RoutineTriggerEditorWindow(model, (_, _, _) => { }, (_, _, _) => Task.CompletedTask);
            try
            {
                model.SelectedSection = RoutineEditorSection.Conditions;
                Layout(parent, 424, 442); Layout(child, 360, 360);
                await model.RefreshNetworksAsync(true);
                var required = (ComboBox)parent.FindName("RequiredNetworkBox");
                var trigger = child.TriggerEditorPanel.TriggerNetworkBox;
                required.SelectedItem = "Office"; trigger.SelectedItem = "Home";
                networks = ["Guest"];
                await model.RefreshNetworksAsync(true);
                Assert.Equal("Office", required.Text); Assert.Equal("Home", trigger.Text);
                foreach (TextBlock message in new[] { (TextBlock)parent.FindName("NetworkDiscoveryWarningText"), child.TriggerEditorPanel.NetworkDiscoveryWarningText })
                {
                    Assert.Equal(warning, message.Text);
                    Assert.Equal(Visibility.Visible, message.Visibility);
                    Assert.Equal(((SolidColorBrush)Application.Current.Resources["MutedTextBrush"]).Color, ((SolidColorBrush)message.Foreground).Color);
                }
                var refresh = child.TriggerEditorPanel.TriggerNetworkRefreshButton;
                Assert.Same(model.RefreshNetworksCommand, refresh.Command);
                refresh.ApplyTemplate(); refresh.UpdateLayout();
                Assert.False(Assert.Single(WpfVisualTree.Descendants(refresh).OfType<System.Windows.Shapes.Path>(), path => path.Name == "RefreshArrow").Data.Bounds.IsEmpty);
                denied = false;
                networks = ["Home", "Office"];
                await model.RefreshNetworksAsync(true);
                Assert.Equal(Visibility.Collapsed, child.TriggerEditorPanel.NetworkDiscoveryWarningText.Visibility);
                Assert.Equal(Visibility.Collapsed, ((TextBlock)parent.FindName("NetworkDiscoveryWarningText")).Visibility);
                Assert.True(model.ConfirmTriggerEdit());
                Assert.Equal("Office", model.BuildRoutine().Conditions.ConnectedNetwork);
                Assert.Equal("Home", model.BuildRoutine().Triggers[0].NetworkName);
            }
            finally { child.Close(); parent.Close(); }
        }));
    }

    [Fact]
    public async Task ClosingATrigger_CancelsThePendingPickerAndPreservesTheOriginalRestorationSetting()
    {
        await SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, async () =>
        {
            using var model = CreateModel();
            model.AddAutomaticTrigger(); model.TriggerAppPath = @"C:\Apps\Original.exe";
            Assert.True(model.ConfirmTriggerEdit());
            model.RestorePreviousAudioOnDeactivate = true;
            var original = Assert.Single(model.TriggerEntries);
            model.EditAutomaticTrigger(original);
            CancellationToken pendingToken = default;
            var finished = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            var child = new RoutineTriggerEditorWindow(model, (_, _, _) => { }, async (_, _, token) =>
            {
                pendingToken = token;
                try { await Task.Delay(Timeout.InfiniteTimeSpan, token); }
                finally { finished.TrySetResult(); }
            });
            try
            {
                Layout(child, 360, 360);
                model.TriggerAppPath = @"C:\Apps\Discarded.exe";
                Assert.Single(WpfVisualTree.Descendants((FrameworkElement)child.Content).OfType<Button>(), button => Equals(button.Content, "Store apps"))
                    .RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(pendingToken.CanBeCanceled);
                child.Close();
                await finished.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
                await child.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle);
                Assert.True(pendingToken.IsCancellationRequested);
                Assert.False(model.IsEditingAutomaticTrigger);
                Assert.True(model.RestorePreviousAudioOnDeactivate);
                Assert.Equal(@"C:\Apps\Original.exe", original.Trigger.AppPath);
                Assert.Same(original, Assert.Single(model.TriggerEntries));
                model.AddAutomaticTrigger(); Assert.True(model.IsEditingAutomaticTrigger); model.CancelTriggerEdit();
            }
            finally { if (!child.IsClosed) child.Close(); }
        }));
    }

    [Theory]
    [InlineData(AppTheme.Dark, "en", 880, 720)]
    [InlineData(AppTheme.Dark, "es", 880, 720)]
    [InlineData(AppTheme.Light, "en", 880, 720)]
    [InlineData(AppTheme.Light, "es", 880, 720)]
    [InlineData(AppTheme.Dark, "en", 440, 480)]
    [InlineData(AppTheme.Dark, "es", 440, 480)]
    [InlineData(AppTheme.Light, "en", 440, 480)]
    [InlineData(AppTheme.Light, "es", 440, 480)]
    [InlineData(AppTheme.Light, "es", 816, 570)]
    [InlineData(AppTheme.Dark, "es", 832, 570)]
    [InlineData(AppTheme.Dark, "de", 832, 570)]
    [InlineData(AppTheme.Light, "fr", 832, 570)]
    [InlineData(AppTheme.Dark, "pt-BR", 832, 570)]
    [InlineData(AppTheme.Light, "zh-Hans", 832, 570)]
    [InlineData(AppTheme.Light, "de", 440, 480)]
    [InlineData(AppTheme.Dark, "fr", 440, 480)]
    [InlineData(AppTheme.Light, "pt-BR", 440, 480)]
    [InlineData(AppTheme.Dark, "zh-Hans", 440, 480)]
    [InlineData(AppTheme.Dark, "ru", 832, 570)]
    [InlineData(AppTheme.Light, "ru", 440, 480)]
    [InlineData(AppTheme.Light, "ja", 832, 570)]
    [InlineData(AppTheme.Dark, "ja", 440, 480)]
    [InlineData(AppTheme.Dark, "ar", 440, 480)]
    [InlineData(AppTheme.Light, "ar", 832, 570)]
    [InlineData(AppTheme.Dark, "it", 832, 570)]
    [InlineData(AppTheme.Light, "it", 440, 480)]
    [InlineData(AppTheme.Dark, "ko", 440, 480)]
    [InlineData(AppTheme.Light, "ko", 832, 570)]
    [InlineData(AppTheme.Dark, "tr", 832, 570)]
    [InlineData(AppTheme.Dark, "pl", 832, 570)]
    [InlineData(AppTheme.Dark, "zh-Hant", 832, 570)]
    [InlineData(AppTheme.Dark, "th", 832, 570)]
    [InlineData(AppTheme.Dark, "hi", 832, 570)]
    [InlineData(AppTheme.Dark, "id", 832, 570)]
    [InlineData(AppTheme.Dark, "uk", 832, 570)]
    [InlineData(AppTheme.Light, "tr", 440, 480)]
    [InlineData(AppTheme.Light, "pl", 440, 480)]
    [InlineData(AppTheme.Light, "zh-Hant", 440, 480)]
    [InlineData(AppTheme.Light, "th", 440, 480)]
    [InlineData(AppTheme.Light, "hi", 440, 480)]
    [InlineData(AppTheme.Light, "id", 440, 480)]
    [InlineData(AppTheme.Light, "uk", 440, 480)]
    public Task QuickStartUsesCurrentEditorAndKeepsCancellationAndResetSafe(AppTheme theme, string language, int width, int height) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(theme, async () =>
        {
            using var model = new RoutineEditorViewModel([], [], suggestedName: "New", preloadNetworks: false);
            var dialogs = new RecordingAppDialogService { YesNoResponse = AppDialogResult.Declined };
            var call = RoutinePreset.Call.Create("Call", slot => $@"C:\Apps\Local{slot.Index}.exe", _ => throw new InvalidOperationException());
            var window = new RoutineEditorWindow(model, dialogService: dialogs, localization: new LocalizationService(language),
                checkRoutine: (_, _) => throw new InvalidOperationException(),
                testRoutine: (_, _) => throw new InvalidOperationException(),
                reviewPreset: (_, action) => Task.FromResult(action == "Call" ? call : null));
            try
            {
                window.UpdateResponsiveLayout(width);
                Layout(window, width, height);
                Assert.Equal(Visibility.Visible, window.StarterTemplatesBar.Visibility);
                Assert.Equal(Visibility.Visible, window.ImportPresetButton.Visibility);
                if (width == 440)
                {
                    // Check both sides of the footer breakpoint with every secondary action available.
                    ReadOnlySpan<int> clientWidths = [573, 653];
                    foreach (int clientWidth in clientWidths)
                    {
                        Layout(window, clientWidth, 491);
                        var actions = window.RoutineActions;
                        var footer = window.FooterButtonsGrid;
                        var bounds = actions.TransformToAncestor(footer).TransformBounds(new Rect(actions.RenderSize));
                        double left = Grid.GetRow(actions) == 0 ? window.FooterSecondaryActions.ActualWidth : 0;
                        Assert.InRange(bounds.Left, left - 1, footer.ActualWidth);
                        Assert.True(bounds.Right <= footer.ActualWidth + 1);
                    }
                    foreach (Button button in new[] { window.CheckRoutineButton, window.TestRoutineButton })
                    {
                        Assert.Equal(Visibility.Visible, button.Visibility);
                        var icon = Assert.Single(WpfVisualTree.Descendants(button).OfType<System.Windows.Shapes.Path>());
                        Assert.Same(button.Tag, icon.Data);
                        Assert.Equal(button.Content, new ButtonAutomationPeer(button).GetName());
                    }
                    // At 100% scaling, window chrome leaves a 424 × 441 client area.
                    Layout(window, 424, 441);
                    Assert.Equal(Visibility.Collapsed, window.EditorIntroduction.Visibility);
                    Assert.True(window.SectionTabsPanel.ActualHeight < 45);
                    Assert.True(window.RoutineEditorScrollViewer.ActualHeight >= 70);
                    Assert.Equal(0, window.EditorViewport.ScrollableHeight);
                    Layout(window, 424, 273);
                    Assert.True(window.EditorViewport.ScrollableHeight > 0);
                    Assert.True(window.RoutineEditorScrollViewer.ActualHeight >= 50);
                    window.EditorViewport.ScrollToBottom();
                    window.EditorViewport.UpdateLayout();
                    var bottom = window.SaveRoutineButton.TranslatePoint(
                        new Point(0, window.SaveRoutineButton.ActualHeight), window.EditorViewport);
                    Assert.InRange(bottom.Y, window.SaveRoutineButton.ActualHeight, window.EditorViewport.ActualHeight + 1);
                    Layout(window, width, height);
                    Assert.Equal(0, window.EditorViewport.ScrollableHeight);
                }
                var visible = window.MoreStartersButton.ContextMenu.Items.OfType<MenuItem>()
                    .Count(item => item.Visibility == Visibility.Visible);
                // All six buttons should fit on one row whenever the shortcuts are shown.
                Assert.True(window.StarterTemplatesBar.ActualHeight < 60);
                Assert.Equal(width < 832 ? 11 : 7, visible);
                var menu = window.MoreStartersButton.ContextMenu;
                menu.Measure(new Size(500, 900));
                menu.Arrange(new Rect(menu.DesiredSize));
                menu.UpdateLayout();
                var items = menu.Items.OfType<MenuItem>().ToList();
                var labels = new LocalizationService(language);
                Assert.Equal(labels["Routine_TemplateConversation"], Assert.Single(items, i => Equals(i.Tag, "Conversation")).Header);
                Assert.Equal(labels["Routine_TemplateSpeaking"], Assert.Single(items, i => Equals(i.Tag, "Speaking")).Header);
                Assert.Equal(labels["Preset_HeadsetDisconnected"], Assert.Single(items, i => Equals(i.Tag, "HeadsetDisconnected")).Header);
                Assert.Equal(labels["Preset_MuteOnLock"], Assert.Single(items, i => Equals(i.Tag, "MuteOnLock")).Header);
                Assert.Equal(labels["Routine_TemplateNight"], window.StarterNightItem.Header);
                Assert.Equal(width < 832 ? Visibility.Collapsed : Visibility.Visible, window.StarterShortcuts.Visibility);
                Assert.True(window.RoutineEditorScrollViewer.ActualHeight >= 60);
                Capture((FrameworkElement)window.Content, $"quick-start-{theme}-{language}-{width}.png");

                model.Name = "Unfinished";
                await window.StartFromPresetAsync("ImportRoutine");
                Assert.Empty(dialogs.Requests);
                model.InputMuteAction = RoutineMuteAction.Unmute;
                await window.StartFromPresetAsync("SteamBigPicture");
                Assert.Equal("Unfinished", model.Name);
                Assert.Equal(RoutineMuteAction.Unmute, model.InputMuteAction);
                Assert.Single(dialogs.Requests);
                dialogs.Requests.Clear();
                await window.StartFromPresetAsync("Call");
                Assert.Equal(LocalizationService.English["Dialog_ReplaceRoutineDraft"], Assert.Single(dialogs.Requests).Message);
                Assert.Equal("Unfinished", model.Name);
                Assert.True(model.ShowStarterTemplates);

                dialogs.YesNoResponse = AppDialogResult.Confirmed;
                await window.StartFromPresetAsync("SteamBigPicture");
                var steam = model.BuildRoutine();
                Assert.Equal(RoutineTriggerKind.SteamBigPicture, Assert.Single(steam.Triggers).Kind);
                Assert.False(steam.Enabled);
                Assert.Equal(RoutineMuteAction.Unchanged, steam.InputMuteAction);
                Assert.True(await window.ConfirmAndResetAsync());
                await window.StartFromPresetAsync("PerAppRouting");
                Assert.True(model.RouteToApplication);
                Assert.Empty(model.TriggerEntries);
                Assert.True(await window.ConfirmAndResetAsync());
                await window.StartFromPresetAsync("Call");
                Layout(window, width, height);
                Assert.False(model.IsEditingExistingRoutine);
                Assert.False(model.ShowStarterTemplates);
                Assert.True(model.HasUnsavedChanges);
                Assert.Null(window.ResultRoutine);
                var routine = model.BuildRoutine();
                Assert.Equal("Call", routine.Name);
                Assert.False(routine.Enabled);
                Assert.True(routine.RestorePreviousAudioOnDeactivate);
                Assert.Equal(ApplicationTriggerMode.CaptureActive, Assert.Single(routine.Triggers).ApplicationMode);
                Assert.True(Assert.Single(routine.AppAudioRules!).Duck);
                Assert.True(await window.ConfirmAndResetAsync());
                Assert.True(model.ShowStarterTemplates);
                Assert.Equal("New", model.Name);
                Assert.Empty(model.TriggerEntries);
                Assert.False(model.HasAppAudioRules);
                Assert.False(model.HasUnsavedChanges);
            }
            finally { window.Close(); }
        }));

    [Theory]
    [InlineData("en", "Call", "Routine_RecordingApp")]
    [InlineData("es", "Headset", "Routine_HeadsetPlayback")]
    [InlineData("en", "HeadsetDisconnected", "Routine_FallbackOutput")]
    [InlineData("es", "HeadsetDisconnected", "Routine_FallbackMic")]
    public Task QuickStartShowsLocalChoicesWithSpecificFieldNames(string locale, string starter, string field) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, () =>
        {
            var language = new LocalizationService(locale);
            var template = starter switch
            {
                "Call" => RoutinePreset.Call,
                "HeadsetDisconnected" => RoutinePreset.HeadsetDisconnected,
                _ => RoutinePreset.Headset,
            };
            string name = language["Preset_" + starter];
            var window = new PresetReviewWindow(new(1, template), name, language, [], [], 0, starter);
            try
            {
                Layout(window, 392, 360);
                Assert.Equal(name, window.Title);
                Assert.Equal(language["Routine_UseTemplate"], window.Approve.Content);
                Assert.Contains(WpfVisualTree.Descendants(window.Fields).OfType<Control>(),
                    control => AutomationProperties.GetName(control) == language[field]);
                Capture((FrameworkElement)window.Content, $"starter-{locale}.png");
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        }));

    [Fact]
    public Task QuickStartImportsSchedulesInLocalTimeAndNeverReplacesAnExistingRoutine() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Light, async () =>
        {
            var local = RoutinePreset.Night.Create("Night", _ => throw new InvalidOperationException(), _ => throw new InvalidOperationException());
            var otherZone = TimeZoneInfo.Local.Id == "UTC" ? "Pacific Standard Time" : "UTC";
            using var model = new RoutineEditorViewModel([], [], scheduleTimeZoneId: otherZone, preloadNetworks: false);
            var dialogs = new RecordingAppDialogService();
            var window = new RoutineEditorWindow(model, dialogService: dialogs, reviewPreset: (_, _) => Task.FromResult<AudioRoutine?>(local));
            try
            {
                await window.StartFromPresetAsync("ImportRoutine");
                Assert.Empty(dialogs.Requests);
                var built = model.BuildRoutine();
                Assert.Equal(TimeZoneInfo.Local.Id, Assert.Single(built.Triggers).TimeZoneId);
                Assert.Equal(20m, built.OutputVolumePercent);
                Assert.False(built.Enabled);
            }
            finally { window.Close(); }

            using var existing = CreateModel();
            existing.ApplyReviewedPreset(local);
            Assert.Equal("Desk", existing.Name);
            Assert.False(existing.ShowStarterTemplates);
        }));

    [Theory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public Task HeadsetStarterOffersPlaybackWithoutAnInputDevice(AppTheme theme) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(theme, () =>
        {
            foreach (var option in LocalizationService.Languages)
            {
                if (option.Code == "System") continue;
                var language = new LocalizationService(option.Code);
                CycleDevice headset = new() { Id = "usb", Name = "USB Headphones" };
                var review = new PresetReviewWindow(new(1, RoutinePreset.Headset), language["Preset_Headset"],
                    language, [headset], [], 0, "Headset");
                try
                {
                    var boxes = review.Fields.Children.OfType<ComboBox>().ToArray();
                    Assert.Equal(2, boxes.Length);
                    boxes[0].SelectedItem = headset;
                    Assert.Equal(0, boxes[1].SelectedIndex);
                    Assert.Equal(language["RoutineChoice_LeaveUnchanged"], Assert.IsType<CycleDevice>(boxes[1].SelectedItem).Name);
                    Layout(review, 392, 360);
                    WpfVisualAssertions.NoBindingErrors((FrameworkElement)review.Content);
                    Layout(review, 460, 360);
                    Capture((FrameworkElement)review.Content, $"headset-{theme}-{option.Code}.png");
                }
                finally { review.Close(); }
            }
            return Task.CompletedTask;
        }));

    [VisualIntegrationTheory]
    [Trait("Category", "Integration")]
    [Trait("Category", "VisualWpf")]
    [InlineData(AppTheme.Dark, "en", false, true)]
    [InlineData(AppTheme.Dark, "es", true, true)]
    [InlineData(AppTheme.Light, "en", true, true)]
    [InlineData(AppTheme.Light, "es", false, true)]
    [InlineData(AppTheme.Dark, "en", false, false)]
    [InlineData(AppTheme.Light, "es", true, false)]
    public Task HeadsetStartersKeepTheMicOptionalAndRequireADistinctFallback(AppTheme theme, string locale, bool switchMic, bool disconnect) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(theme, () =>
        {
            var language = new LocalizationService(locale);
            CycleDevice headset = new() { Id = "headset", Name = "Headphones" };
            CycleDevice speakers = new() { Id = "speakers", Name = "Speakers" };
            CycleDevice mic = new() { Id = "mic", Name = "Microphone" };
            using var model = new RoutineEditorViewModel([headset, speakers], [mic], preloadNetworks: false);
            var editor = new RoutineEditorWindow(model, localization: language, dialogService: new RecordingAppDialogService());
            try
            {
                editor.Show();
                string starter = disconnect ? "HeadsetDisconnected" : "Headset";
                var review = new PresetReviewWindow(new(1, disconnect ? RoutinePreset.HeadsetDisconnected : RoutinePreset.Headset),
                    language["Preset_" + starter], language, [headset, speakers], [mic], 0, starter);
                bool? accepted = DialogWindowHelper.ShowOwnedDialog(review, editor, () =>
                {
                    try
                    {
                        var boxes = review.Fields.Children.OfType<ComboBox>().ToArray();
                        Assert.Equal(disconnect ? 3 : 2, boxes.Length);
                        Assert.Equal(0, boxes[^1].SelectedIndex);
                        boxes[0].SelectedItem = headset;
                        if (disconnect)
                        {
                            boxes[1].SelectedItem = headset;
                            review.Approve.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            Assert.Equal(language["Routine_DifferentFallback"], review.Error.Text);
                            Assert.Null(review.Routine);
                            boxes[1].SelectedItem = speakers;
                        }
                        if (switchMic) boxes[^1].SelectedItem = mic;
                        review.Approve.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    }
                    finally { if (review.IsVisible) review.DialogResult = false; }
                });
                Assert.True(accepted);
                model.ApplyReviewedPreset(Assert.IsType<AudioRoutine>(review.Routine));
                var saved = model.BuildRoutine();
                var trigger = Assert.Single(saved.Triggers);
                Assert.False(saved.Enabled);
                Assert.Equal(disconnect ? DeviceAvailabilityTransition.Disconnected : DeviceAvailabilityTransition.Connected, trigger.DeviceTransition);
                Assert.Equal(headset.Id, trigger.Device!.Id);
                Assert.Equal(disconnect ? speakers.Id : headset.Id, saved.OutputDeviceId);
                Assert.Equal(switchMic ? mic.Id : string.Empty, saved.InputDeviceId);
                Assert.Equal(RoutineMuteAction.Unchanged, saved.InputMuteAction);
            }
            finally
            {
                model.ResetToInitialState();
                editor.Close();
            }
            return Task.CompletedTask;
        }));

    [Fact]
    public Task ConfirmDiscardChangesPromptsOnlyWhenDirty() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, async () =>
        {
            using var model = new RoutineEditorViewModel([], [], new AudioRoutine { Name = "Desk", OutputVolumePercent = 40 }, preloadNetworks: false);
            var dialogs = new RecordingAppDialogService { YesNoResponse = AppDialogResult.Declined };
            var window = new RoutineEditorWindow(model, dialogService: dialogs);
            try
            {
                Assert.True(await window.ConfirmDiscardChangesAsync());
                Assert.Empty(dialogs.Requests);

                model.Name = "Edited desk";
                Assert.False(await window.ConfirmDiscardChangesAsync());
                var request = Assert.Single(dialogs.Requests);
                Assert.Equal(DialogText.Captions.UnsavedChanges, request.Caption);

                dialogs.YesNoResponse = AppDialogResult.Confirmed;
                Assert.True(await window.ConfirmDiscardChangesAsync());
                Assert.Equal(2, dialogs.Requests.Count);
            }
            finally { window.Close(); }
        }));

    [Fact]
    public Task ResponsiveLayoutInlineTriggerEditingAndReadinessRail_WorkInWindow() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, async () =>
        {
            using var model = new RoutineEditorViewModel([], [], new AudioRoutine { Name = "Desk", OutputVolumePercent = 50 }, preloadNetworks: false);
            var window = new RoutineEditorWindow(model, checkRoutine: (_, _) => Task.FromResult(new RoutineReadinessResult(
                DateTimeOffset.UtcNow,
                true,
                "not-required",
                [new RoutineReadinessItem("enabled", "ready", "routine-enabled", "The routine is enabled.")])));
            try
            {
                window.UpdateResponsiveLayout(880);
                Assert.Equal(Visibility.Visible, window.PreviewRailBorder.Visibility);
                Assert.Equal(Visibility.Collapsed, window.RoutineSummaryText.Visibility);

                window.UpdateResponsiveLayout(520);
                Assert.Equal(Visibility.Collapsed, window.PreviewRailBorder.Visibility);
                Assert.Equal(Visibility.Visible, window.RoutineSummaryText.Visibility);

                window.UpdateResponsiveLayout(880);
                window.NewTriggerButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(model.IsEditingAutomaticTrigger);
                Assert.Equal(Visibility.Visible, window.InlineTriggerEditorCard.Visibility);

                model.ActiveTriggerDraft!.SelectedTriggerMode = "Device change";
                var panel = Assert.IsType<AudioPilot.Controls.RoutineTriggerEditorPanel>(window.InlineTriggerEditorCard.Child);
                panel.ConfirmTriggerButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.False(model.IsEditingAutomaticTrigger);
                Assert.Equal(Visibility.Collapsed, window.InlineTriggerEditorCard.Visibility);
                Assert.Single(model.TriggerEntries);

                window.CheckRoutineButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await TestExecutionGuards.WaitUntilAsync(
                    () => window.RailReadinessCard.Visibility == Visibility.Visible && window.RailReadinessChecksList.ItemsSource != null,
                    "Readiness rail did not populate",
                    TimeSpan.FromSeconds(5));
                Layout(window, 880, 650);
                WpfVisualAssertions.RowNames(window.RailReadinessChecksList, "Readiness check");

                model.RequireDevice = true;
                var issue = Assert.Single(model.ValidationIssues, static i => i.FieldKey == "RequiredDevice");
                window.NavigateToValidationIssue(issue);
                Assert.Equal(RoutineEditorSection.Conditions, model.SelectedSection);
                Assert.True(window.ConditionsExpander.IsExpanded);
            }
            finally { window.Close(); }
        }));

    [Theory]
    [InlineData("en", AppTheme.Dark)]
    [InlineData("es", AppTheme.Light)]
    public Task EditorReusesValidationAndRefreshesTheActualPreviewAfterRenaming(string language, AppTheme theme) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(theme, async () =>
        {
            using var model = new RoutineEditorViewModel([], [], new AudioRoutine { Name = "Desk", OutputVolumePercent = 55 }, preloadNetworks: false);
            var window = new RoutineEditorWindow(model, localization: new(language));
            try
            {
                Layout(window, 900, 650);
                int summaries = 0;
                model.PropertyChanged += (_, e) =>
                {
                    if (e.PropertyName == nameof(model.EditorSummary)) summaries++;
                    if (e.PropertyName == nameof(model.ValidationIssues))
                        Assert.Same(model.ValidationIssues, model.ValidationIssues);
                };
                Assert.True(ApplicationCommands.Save.CanExecute(null, window));
                var savePeer = UIElementAutomationPeer.CreatePeerForElement(window.SaveRoutineButton)!;
                Assert.DoesNotContain('\r', savePeer.GetAccessKey());
                Assert.Equal("Ctrl+S", savePeer.GetAcceleratorKey());
                model.Name = "Studio";
                Assert.True(model.HasUnsavedChanges);
                Assert.True(window.ResetRoutineButton.IsEnabled);
                model.Name = " ";
                Assert.Contains(model.ValidationIssues, item => item.FieldKey == "RoutineName");
                model.Name = "Desk";
                Assert.False(model.HasUnsavedChanges);
                Assert.False(model.HasValidationIssues);
                Assert.Equal(0, summaries);
                model.OutputVolumePercentText = "74";
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.DataBind);
                Assert.Contains("74%", window.PreviewThenText.Text);
                Assert.Contains("74%", window.RoutineSummaryText.Text);
                model.AddAutomaticTrigger();
                Assert.False(ApplicationCommands.Save.CanExecute(null, window));
            }
            finally { window.Close(); }
        }));

    [Theory]
    [InlineData("en", false)]
    [InlineData("es", true)]
    public Task EditingDuringATestRunCannotReportSuccessForTheNewDraft(string language, bool narrow) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Light, async () =>
        {
            var pending = new TaskCompletionSource<RoutineExecutionResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            using var model = new RoutineEditorViewModel([], [], new AudioRoutine { Name = "Desk", OutputVolumePercent = 55 }, preloadNetworks: false);
            var loc = new LocalizationService(language);
            var window = new RoutineEditorWindow(model, localization: loc, testRoutine: (_, _) => pending.Task);
            try
            {
                window.UpdateResponsiveLayout(narrow ? 480 : 900);
                window.TestRoutineButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.False(ApplicationCommands.Save.CanExecute(null, window));
                model.OutputVolumePercentText = "71";
                pending.SetResult(new(true, AudioChanged: true));
                await TestExecutionGuards.WaitUntilAsync(() => window.TestRoutineButton.IsEnabled, "Test did not complete", TimeSpan.FromSeconds(5));
                Assert.Equal(loc["Routine_TestRunChanged"], window.RailReadinessSummaryText.Text);
                Assert.Equal(loc["Routine_TestRunChanged"], window.ReadinessText.Text);
                Assert.True(ApplicationCommands.Save.CanExecute(null, window));
            }
            finally { window.Close(); }
        }));

    [Theory]
    [InlineData(true, "Routine_Skipped")]
    [InlineData(false, "Routine_TestRunPartial")]
    public Task TestRunDistinguishesSkippedAndPartiallyAppliedActions(bool skipped, string messageKey) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, () =>
        {
            using var model = new RoutineEditorViewModel([], [], new AudioRoutine { Name = "Desk", OutputVolumePercent = 55 }, preloadNetworks: false);
            RoutineExecutionResult result = skipped ? new(true, Skipped: true)
                : new(false, Output: new(Succeeded: true), Input: new(Succeeded: false));
            var loc = new LocalizationService("es");
            var window = new RoutineEditorWindow(model, localization: loc, testRoutine: (_, _) => Task.FromResult(result));
            try
            {
                window.TestRoutineButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(loc[messageKey], window.RailReadinessSummaryText.Text);
                Assert.Equal(loc[messageKey], window.ReadinessText.Text);
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        }));

    [Theory]
    [InlineData("en", AppTheme.Light)]
    [InlineData("es", AppTheme.Dark)]
    public Task RuleActionsMatchTheCurrentDraftAndClearOnlyThePendingRule(string language, AppTheme theme) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(theme, async () =>
        {
            var loc = new LocalizationService(language);
            using var model = new RoutineEditorViewModel([], [], new AudioRoutine
            {
                Name = "Calls",
                AppAudioRules = [new() { AppPath = @"C:\Apps\Music.exe", VolumePercent = 25 }],
            }, preloadNetworks: false);
            var window = new RoutineEditorWindow(model, localization: loc);
            try
            {
                Layout(window, 900, 650);
                model.Name = "Studio";
                model.NewAppAudioRuleDuck = true;
                model.NewAppAudioRuleFade = "200";
                Assert.True(window.CancelAppAudioRuleEditButton.IsEnabled);
                Assert.Equal(loc["Ui_Clear"], window.CancelAppAudioRuleEditButton.Content);
                model.CancelAppAudioRuleEditCommand.Execute(null);
                Assert.False(model.HasPendingAppAudioRuleDraft);
                Assert.Equal("Studio", model.Name);
                Assert.False(window.CancelAppAudioRuleEditButton.IsEnabled);
                model.EditAppAudioRule(Assert.Single(model.AppAudioRules));
                await window.Dispatcher.InvokeAsync(() => { }, DispatcherPriority.DataBind);
                Assert.Equal(loc["Routine_AppAudioRuleUpdate"], window.AddAppAudioRuleButton.Content);
                Assert.Equal(loc["Ui_Cancel"], window.CancelAppAudioRuleEditButton.Content);
                model.CancelAppAudioRuleEdit();
                Assert.Equal(loc["Ui_AddText"], window.AddAppAudioRuleButton.Content);
                Assert.Single(model.AppAudioRules);
            }
            finally { window.Close(); }
        }));

    [Fact]
    public Task TestRunButton_ExecutesDraftWithoutClosingOrSavingEditor() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, async () =>
        {
            AudioRoutine? tested = null;
            using var model = new RoutineEditorViewModel([], [], new AudioRoutine { Name = "Desk", OutputVolumePercent = 55 }, preloadNetworks: false);
            var window = new RoutineEditorWindow(
                model,
                testRoutine: (draft, _) =>
                {
                    tested = draft;
                    return Task.FromResult(new RoutineExecutionResult(true, Output: new(DeviceName: "Speakers"), AudioChanged: true));
                });
            try
            {
                Assert.Equal(Visibility.Visible, window.TestRoutineButton.Visibility);
                window.TestRoutineButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await TestExecutionGuards.WaitUntilAsync(
                    () => tested != null && window.RailReadinessCard.Visibility == Visibility.Visible,
                    "Test run did not complete",
                    TimeSpan.FromSeconds(5));

                Assert.Equal("Desk", tested!.Name);
                Assert.Equal(55m, tested.OutputVolumePercent);
                Assert.Null(window.ResultRoutine);
                Assert.Equal(Visibility.Collapsed, window.ReadinessPanel.Visibility);
                Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(window.RailReadinessSummaryText));
                Assert.Contains("Test run applied", window.RailReadinessSummaryText.Text, StringComparison.Ordinal);

                window.UpdateResponsiveLayout(500);
                Assert.Equal(Visibility.Visible, window.ReadinessPanel.Visibility);
                Assert.Equal(Visibility.Collapsed, window.RailReadinessCard.Visibility);
                Assert.Equal(AutomationLiveSetting.Polite, AutomationProperties.GetLiveSetting(window.ReadinessText));
                Assert.Contains("Test run applied", window.ReadinessText.Text, StringComparison.Ordinal);
            }
            finally { window.Close(); }
        }));

    [Fact]
    public Task DefaultHeightFitsVolumeExpanderWithoutClippingAndResetWorks() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, async () =>
        {
            var dialogService = new RecordingAppDialogService { YesNoResponse = AppDialogResult.Declined };
            using var model = new RoutineEditorViewModel(
                [new CycleDevice { Id = "out-1", Name = "Speakers" }],
                [new CycleDevice { Id = "in-1", Name = "Mic" }],
                suggestedName: "Routine 1",
                preloadNetworks: false);

            var window = new RoutineEditorWindow(model, dialogService: dialogService);
            try
            {
                Layout(window, window.Width - 16, window.Height - 39);

                Assert.True(window.VolumeTargetsExpander.ActualHeight > 0);
                Assert.True(window.RoutineEditorScrollViewer.ViewportHeight > 0);
                Point expanderBottom = window.VolumeTargetsExpander.TranslatePoint(
                    new Point(0, window.VolumeTargetsExpander.ActualHeight),
                    window.RoutineEditorScrollViewer);
                Assert.True(
                    expanderBottom.Y <= window.RoutineEditorScrollViewer.ViewportHeight + 0.5,
                    $"Expected VolumeTargetsExpander bottom ({expanderBottom.Y:F1}) to fit inside ScrollViewer viewport ({window.RoutineEditorScrollViewer.ViewportHeight:F1}).");

                Assert.Equal(Visibility.Collapsed, window.ValidationIssuesCard.Visibility);
                Assert.False(window.ResetRoutineButton.IsEnabled);
                model.NewAppAudioRuleFade = "250";
                Assert.True(window.ResetRoutineButton.IsEnabled);
                model.NewAppAudioRuleFade = string.Empty;
                Assert.False(window.ResetRoutineButton.IsEnabled);
                model.NewAppAudioRuleDuck = true;
                Assert.True(window.ResetRoutineButton.IsEnabled);
                model.NewAppAudioRuleDuck = false;
                Assert.False(window.ResetRoutineButton.IsEnabled);

                model.ApplyStarterTemplate(RoutineStarterTemplate.SteamBigPicture);
                Assert.True(window.ResetRoutineButton.IsEnabled);

                Assert.False(await window.ConfirmAndResetAsync());
                Assert.Equal("Steam Big Picture", model.Name);

                dialogService.YesNoResponse = AppDialogResult.Confirmed;
                Assert.True(await window.ConfirmAndResetAsync());
                Assert.Equal("Routine 1", model.Name);
                Assert.True(model.ShowStarterTemplates);
                Assert.False(window.ResetRoutineButton.IsEnabled);
            }
            finally { window.Close(); }
        }));

    [Fact]
    public Task RoutineEditorWindow_ShowsAppAudioControlsAndDelayPresetsCleanly() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, () =>
        {
            using var model = new RoutineEditorViewModel([], [], preloadNetworks: false)
            {
                Name = "Spotify Duck",
            };
            var window = new RoutineEditorWindow(model);

            try
            {
                Assert.Equal(nameof(RoutineEditorViewModel.RouteToApplication), System.Windows.Data.BindingOperations.GetBinding(window.AppAudioTargetsPanel, UIElement.VisibilityProperty)?.Path.Path);
                Assert.Equal(nameof(RoutineEditorViewModel.HasAutomaticTriggers), System.Windows.Data.BindingOperations.GetBinding(window.TriggerDelayPanel, UIElement.VisibilityProperty)?.Path.Path);
                Assert.False(model.RouteToApplication);
                Assert.False(model.HasAutomaticTriggers);

                model.SwitchToApplicationRouting();
                model.TargetAppPath = @"C:\Apps\Spotify.exe";
                model.SetAppVolumeEnabled = true;
                model.AppVolumePercentText = "35";
                model.AppMuteAction = RoutineMuteAction.Unmute;

                Assert.True(model.RouteToApplication);
                Assert.Null(model.Validate());
                Assert.Contains("App 35%", model.VolumeTargetsSummary, StringComparison.Ordinal);

                model.AddAutomaticTrigger();
                model.ActiveTriggerDraft!.SelectedTriggerMode = "Steam Big Picture";
                Assert.True(model.ConfirmTriggerEdit());
                Assert.True(model.HasAutomaticTriggers);

                window.DelayPreset5Button.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(5, model.TriggerDelaySeconds);

                AudioRoutine built = model.BuildRoutine();
                Assert.Equal(35m, built.AppVolumePercent);
                Assert.Equal(RoutineMuteAction.Unmute, built.AppMuteAction);
                Assert.Equal(5, built.TriggerDelaySeconds);

                // Validation jump navigates directly to AppVolume and TriggerDelay fields.
                model.AppVolumePercentText = "150";
                var appVolIssue = Assert.Single(model.ValidationIssues, static i => i.FieldKey == "AppVolume");
                window.NavigateToValidationIssue(appVolIssue);
                Assert.Equal(RoutineEditorSection.Actions, model.SelectedSection);
                Assert.True(window.VolumeTargetsExpander.IsExpanded);

                model.TriggerDelaySecondsText = "99";
                var delayIssue = Assert.Single(model.ValidationIssues, static i => i.FieldKey == "TriggerDelay");
                window.NavigateToValidationIssue(delayIssue);
                Assert.Equal(RoutineEditorSection.Triggers, model.SelectedSection);

                // Switching back to System routing clears per-app audio targets on save.
                model.SwitchToSystemRouting();
                Assert.False(model.RouteToApplication);
                AudioRoutine systemBuilt = model.BuildRoutine();
                Assert.Null(systemBuilt.AppVolumePercent);
                Assert.Equal(RoutineMuteAction.Unchanged, systemBuilt.AppMuteAction);
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        }));

    [VisualIntegrationFact]
    [Trait(TestCategories.Name, TestCategories.Integration)]
    [Trait(TestCategories.Name, TestCategories.VisualWpf)]
    public Task RemovingRulesFocusesEditOrTheDraftWithoutArmingAnotherRemoval() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, async () =>
        {
            var routine = new AudioRoutine
            {
                Name = "Example",
                AppAudioRules = [.. Enumerable.Range(1, 3).Select(i => new RoutineAppAudioRule { AppPath = $@"C:\Apps\Player{i}.exe", VolumePercent = 40 })],
            };
            using var model = new RoutineEditorViewModel([], [], routine, preloadNetworks: false);
            var window = new RoutineEditorWindow(model);
            try
            {
                window.AppAudioRulesExpander.IsExpanded = true;
                TestWindowFactory.ShowWindowForFocusTest(window);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                async Task RemoveFirst()
                {
                    var remove = WpfVisualTree.Descendants(window.AppAudioRulesList).OfType<Button>()
                        .First(button => button.Command == model.RemoveAppAudioRuleCommand);
                    Assert.True(remove.Focus());
                    var invoke = Assert.IsType<IInvokeProvider>(UIElementAutomationPeer.CreatePeerForElement(remove)!.GetPattern(PatternInterface.Invoke), exactMatch: false);
                    invoke.Invoke();
                    await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                }
                await RemoveFirst();
                Assert.Same(model.EditAppAudioRuleCommand, Assert.IsType<Button>(Keyboard.FocusedElement).Command);
                model.NewAppAudioRuleVolumeText = "35";
                await RemoveFirst();
                Assert.Single(model.AppAudioRules);
                Assert.Equal("35", model.NewAppAudioRuleVolumeText);
                Assert.True(window.AppAudioRuleTargetPicker.TargetTextBox.IsKeyboardFocused);
            }
            finally { window.Close(); }
        }));

    [Fact]
    public Task ClosedActionSelectorsExposeTheirLabelsWithoutDeviceIdsOrActionKeys() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, async () =>
        {
            using var model = new RoutineEditorViewModel([new() { Name = "Studio speakers", Id = "device-id" }],
                [], new AudioRoutine { Name = "Example", OutputVolumePercent = 50 }, preloadNetworks: false);
            var window = new RoutineEditorWindow(model);
            try
            {
                TestWindowFactory.ShowWindowForLayoutTest(window);
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                WpfVisualAssertions.SelectedOptionName(window.OutputDeviceBox, "Leave unchanged");
                WpfVisualAssertions.SelectedOptionName(window.OutputMuteActionBox, "Leave unchanged");
                model.SelectedOutputIndex = 1;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                WpfVisualAssertions.SelectedOptionName(window.OutputDeviceBox, "Studio speakers");
                Assert.Equal("Studio speakers", window.OutputDeviceBox.Text);
                model.SelectedOutputIndex = 0;
                await Dispatcher.Yield(DispatcherPriority.ApplicationIdle);
                Assert.Equal("Leave unchanged", window.OutputDeviceBox.Text);
            }
            finally
            {
                window.AllowCloseWithoutPrompt();
                window.Close();
            }
        }));

    [Fact]
    public Task RuleAndTriggerRowPeersExposeLocalizedRolesInsteadOfModelTypes() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, () =>
        {
            var routine = new AudioRoutine
            {
                Name = "Example",
                AppAudioRules = [new() { AppPath = @"C:\Apps\Player.exe", VolumePercent = 40 }],
                Triggers = [new() { Kind = RoutineTriggerKind.SessionUnlock }],
            };
            using var model = new RoutineEditorViewModel([], [], routine, preloadNetworks: false);
            var window = new RoutineEditorWindow(model);
            try
            {
                window.AppAudioRulesExpander.IsExpanded = true;
                Layout(window, 700, 600);
                WpfVisualAssertions.RowNames(window.AppAudioRulesList, "Application");
                model.SelectedSection = RoutineEditorSection.Triggers;
                Layout(window, 700, 600);
                WpfVisualAssertions.RowNames(window.AutomaticTriggersItems, "Automatic trigger");
                model.Name = " ";
                Layout(window, 700, 600);
                WpfVisualAssertions.RowNames(window.ValidationIssuesList, "Needs attention");
                window.UpdateResponsiveLayout(420);
                Layout(window, 420, 560);
                WpfVisualAssertions.RowNames(Assert.IsType<ItemsControl>(window.NarrowValidationBanner.Child), "Needs attention");
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        }));

    [Fact]
    public Task RoutineSectionKeysPreserveBindingsAndRespectRecordedShortcuts() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, () =>
        {
            using var model = new RoutineEditorViewModel([], [], preloadNetworks: false);
            var window = new RoutineEditorWindow(model);
            try
            {
                Layout(window, 700, 600);
                var tabs = new[] { window.ActionsSectionTab, window.TriggersSectionTab, window.ConditionsSectionTab };
                foreach (var tab in tabs)
                {
                    var label = Assert.IsType<TextBlock>(Assert.IsType<StackPanel>(tab.Content).Children[0]);
                    Assert.False(string.IsNullOrWhiteSpace(label.Text));
                    Assert.Equal(label.Text, UIElementAutomationPeer.CreatePeerForElement(tab)!.GetName());
                }
                Assert.False(window.AutomaticTriggersItems.IsTabStop);
                Assert.False(window.AppAudioRulesList.IsTabStop);
                var key = new KeyEventArgs(Keyboard.PrimaryDevice, new TestKeyboardSource(), 0, Key.Tab)
                { RoutedEvent = Keyboard.KeyDownEvent, Source = window.ActionsSectionTab };
                Assert.True(SectionNavigation.Select(key, ModifierKeys.Control, tabs));
                Assert.True(model.IsTriggersSectionSelected);
                model.SelectedSection = RoutineEditorSection.Conditions;
                Assert.False(window.TriggersSectionTab.IsChecked);
                Assert.True(window.ConditionsSectionTab.IsChecked);
                Assert.False(SectionNavigation.Select(key, ModifierKeys.Control, tabs));
                Assert.True(model.IsConditionsSectionSelected);
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        }));

    private static RoutineEditorViewModel CreateModel(Func<CancellationToken, Task<NetworkDiscoveryResult>>? load = null) => new([], [],
        new AudioRoutine { Name = "Desk", OutputVolumePercent = 45, ShowInTrayMenu = true },
        loadAvailableNetworkNamesAsync: load ?? (_ => Task.FromResult(new NetworkDiscoveryResult(["Home"]))), preloadNetworks: false);

    private static void AssertTriggerLayout(RoutineTriggerEditorWindow dialog)
    {
        var viewer = (ScrollViewer)dialog.FindName("TriggerEditorScrollViewer");
        var content = (FrameworkElement)dialog.Content;
        AssertFieldsWithin((FrameworkElement)viewer.Content, viewer);
        var confirm = (Button)dialog.FindName("ConfirmTriggerButton");
        Assert.True(confirm.IsDefault);
        Assert.False(viewer.IsAncestorOf(confirm));
        Rect bounds = confirm.TransformToAncestor(content).TransformBounds(new Rect(confirm.RenderSize));
        Assert.InRange(bounds.Bottom, 0, content.ActualHeight + 1);
    }
}
