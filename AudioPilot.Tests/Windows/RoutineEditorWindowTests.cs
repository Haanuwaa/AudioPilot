using System.Windows;
using System.Windows.Automation;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.TestDoubles;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.Windows;

[Collection("WpfApplicationIsolation")]
public sealed class RoutineEditorWindowTests
{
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
                model.SelectedTriggerMode = RoutineEditorViewModel.AvailableTriggerModes[7];
            }
            else { model.RequireDevice = true; model.IsConditionsExpanded = true; model.SelectedSection = RoutineEditorSection.Conditions; }
            Window window = triggerEditor
                ? new RoutineTriggerEditorWindow(model, (_, _, _) => { }, (_, _, _) => Task.CompletedTask)
                : new RoutineEditorWindow(model);
            try
            {
                Layout(window, 564, 620);
                string property = triggerEditor ? nameof(model.SelectedAvailabilityDevice) : nameof(model.SelectedRequiredDevice);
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
            model.MasterVolumePercentText = "65";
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
                    Assert.Equal("65", model.MasterVolumePercentText);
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
                model.MasterVolumePercentText = "65";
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

    private static readonly string[] MenuIconNames = ["Undo", "Redo", "Cut", "Copy", "Paste", "Delete", "SelectAll"];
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
                Assert.Equal("Example.Media_1234567890abc!Player", model.BuildRoutine().Conditions.RunningAppPath);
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
                model.MasterVolumePercentText = "35";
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

    [Fact]
    public Task ConfirmDiscardChangesPromptsOnlyWhenDirty() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, async () =>
        {
            using var model = new RoutineEditorViewModel([], [], new AudioRoutine { Name = "Desk", MasterVolumePercent = 40 }, preloadNetworks: false);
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
            using var model = new RoutineEditorViewModel([], [], new AudioRoutine { Name = "Desk", MasterVolumePercent = 50 }, preloadNetworks: false);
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
                window.InlineTriggerEditorPanel.ConfirmTriggerButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.False(model.IsEditingAutomaticTrigger);
                Assert.Equal(Visibility.Collapsed, window.InlineTriggerEditorCard.Visibility);
                Assert.Single(model.TriggerEntries);

                window.CheckRoutineButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                await TestExecutionGuards.WaitUntilAsync(
                    () => window.RailReadinessCard.Visibility == Visibility.Visible && window.RailReadinessChecksList.ItemsSource != null,
                    "Readiness rail did not populate",
                    TimeSpan.FromSeconds(5));

                model.RequireDevice = true;
                var issue = Assert.Single(model.ValidationIssues, static i => i.FieldKey == "RequiredDevice");
                window.NavigateToValidationIssue(issue);
                Assert.Equal(RoutineEditorSection.Conditions, model.SelectedSection);
                Assert.True(window.ConditionsExpander.IsExpanded);
            }
            finally { window.Close(); }
        }));

    [Fact]
    public Task TestRunButton_ExecutesDraftWithoutClosingOrSavingEditor() =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, async () =>
        {
            AudioRoutine? tested = null;
            using var model = new RoutineEditorViewModel([], [], new AudioRoutine { Name = "Desk", MasterVolumePercent = 55 }, preloadNetworks: false);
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
                Assert.Equal(55m, tested.MasterVolumePercent);
                Assert.Null(window.ResultRoutine);
                Assert.Equal(Visibility.Collapsed, window.ReadinessPanel.Visibility);
                Assert.Contains("Test run applied", window.RailReadinessSummaryText.Text, StringComparison.Ordinal);

                window.UpdateResponsiveLayout(500);
                Assert.Equal(Visibility.Visible, window.ReadinessPanel.Visibility);
                Assert.Equal(Visibility.Collapsed, window.RailReadinessCard.Visibility);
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

                model.ApplyStarterTemplate(RoutineStarterTemplate.GamingHeadset);
                Assert.True(window.ResetRoutineButton.IsEnabled);

                Assert.False(await window.ConfirmAndResetAsync());
                Assert.Equal("Gaming headset", model.Name);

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

    private static RoutineEditorViewModel CreateModel(Func<CancellationToken, Task<NetworkDiscoveryResult>>? load = null) => new([], [],
        new AudioRoutine { Name = "Desk", MasterVolumePercent = 45, ShowInTrayMenu = true },
        loadAvailableNetworkNamesAsync: load ?? (_ => Task.FromResult(new NetworkDiscoveryResult(["Home"]))), preloadNetworks: false);

    private static async Task WithResources(AppTheme theme, Func<Task> action)
    {
        Application app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        ResourceDictionary previous = app.Resources;
        Window? previousMain = app.MainWindow;
        var resources = new ResourceDictionary
        {
            ["BoolToVisibilityConverter"] = new BooleanToVisibilityConverter(),
            ["InverseBoolToVisibilityConverter"] = new InverseBooleanToVisibilityConverter(),
        };
        resources.MergedDictionaries.Add(new ResourceDictionary { Source = new Uri($"/AudioPilot;component/Themes/{theme}Theme.xaml", UriKind.Relative) });
        foreach (string name in MenuIconNames) resources[$"AppMenu{name}Icon"] = new DrawingImage();
        app.Resources = resources;
        try { await action(); }
        finally { app.Resources = previous; app.MainWindow = previousMain; }
    }

    private static void Layout(Window window, double width, double height)
    {
        var content = (FrameworkElement)window.Content;
        content.Measure(new Size(width, height)); content.Arrange(new Rect(0, 0, width, height)); content.UpdateLayout();
        window.Dispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
    }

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

    private static void AssertFieldsWithin(FrameworkElement body, ScrollViewer viewer)
    {
        foreach (FrameworkElement field in WpfVisualTree.Descendants(body).OfType<FrameworkElement>()
            .Where(element => element is TextBox or ComboBox or CheckBox && element.ActualWidth > 0 && element.ActualHeight > 0))
        {
            Rect bounds = field.TransformToAncestor(body).TransformBounds(new Rect(field.RenderSize));
            Assert.True(bounds.Left >= -1 && bounds.Right <= viewer.ViewportWidth + 1, $"{field.GetType().Name}: {bounds}, viewport={viewer.ViewportWidth}");
        }
    }

    private static void Capture(FrameworkElement content, string name)
    {
        if (Environment.GetEnvironmentVariable("AUDIOPILOT_TEST_CAPTURE_DIR") is not { Length: > 0 } directory) return;
        Directory.CreateDirectory(directory);
        int width = (int)Math.Ceiling(content.ActualWidth + content.Margin.Left + content.Margin.Right);
        int height = (int)Math.Ceiling(content.ActualHeight + content.Margin.Top + content.Margin.Bottom);
        var bitmap = new RenderTargetBitmap(width, height, 96, 96, PixelFormats.Pbgra32);
        var background = new DrawingVisual();
        using (DrawingContext drawing = background.RenderOpen())
            drawing.DrawRectangle((Brush)content.FindResource("WindowBackgroundBrush"), null, new Rect(0, 0, width, height));
        bitmap.Render(background);
        bitmap.Render(content);
        var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
        using var file = File.Create(Path.Combine(directory, name)); encoder.Save(file);
    }
}
