using System.Collections.ObjectModel;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.Services.Speech;
using AudioPilot.Tests.Helpers;
using AudioPilot.ViewModels;
using static AudioPilot.Tests.Helpers.WpfWindowLayout;

namespace AudioPilot.Tests.Windows;

public sealed partial class RoutineEditorWindowTests
{
    [Theory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public Task SchedulePreviewNamesFollowLanguageAndKeepVisibleTimes(AppTheme theme) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(theme, () =>
        {
            var routine = new AudioRoutine
            {
                Name = "Studio",
                Triggers = [new() { Kind = RoutineTriggerKind.Scheduled, Time = new(22, 15), EndTime = new(7, 5), TimeZoneId = "UTC" }],
                Conditions = new() { TimeWindow = new() { Start = new(0, 0), End = new(12, 0), TimeZoneId = "UTC" } },
            };
            using var model = new RoutineEditorViewModel([], [], routine, preloadNetworks: false);
            var language = new LocalizationService("ar");
            var window = new RoutineEditorWindow(model, localization: language);
            try
            {
                foreach (var locale in SchedulePreviewLocaleSequence)
                {
                    language.SetLanguage(locale);
                    Layout(window, 880, 720);
                    Check(window.PreviewWhenText, "من 10:15 مساءً إلى 7:05 صباحًا في اليوم التالي", model.PreviewWhenPresentation);
                    Check(window.PreviewOnlyIfText, "من منتصف الليل إلى الظهر", model.PreviewOnlyIfPresentation);
                }

                model.RemoveAutomaticTrigger(Assert.Single(model.TriggerEntries));
                model.RequireTimeWindow = false;
                Layout(window, 880, 720);
                foreach (var block in new[] { window.PreviewWhenText, window.PreviewOnlyIfText })
                {
                    Assert.NotEmpty(block.Text);
                    Assert.Equal(block.Text, UIElementAutomationPeer.CreatePeerForElement(block)!.GetName());
                }
            }
            finally { window.AllowCloseWithoutPrompt(); window.Close(); }

            void Check(TextBlock block, string phrase, Func<LocalizationService, string> presentation)
            {
                Assert.False(block.Focusable);
                Assert.Equal(presentation(language), block.Text);
                string name = UIElementAutomationPeer.CreatePeerForElement(block)!.GetName();
                Assert.Equal(presentation(language.Speech), name);
                Assert.DoesNotContain("–", name);
                if (language.EffectiveLanguage == "ar")
                {
                    Assert.Contains(phrase, name);
                    Assert.DoesNotContain(phrase, block.Text);
                }
                else Assert.Contains("–", block.Text);
            }
            return Task.CompletedTask;
        }));

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task MonitoringNoticeFollowsEnableAndWrapsInEveryLanguage(AppTheme theme) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(theme, () =>
        {
            using var model = CreateModel();
            var language = new LocalizationService("en");
            var window = new RoutineEditorWindow(model, localization: language);
            try
            {
                model.SelectedSection = RoutineEditorSection.Actions;
                model.IsVolumeTargetsExpanded = true;
                window.UpdateResponsiveLayout(440);
                Layout(window, 440, 600);
                Assert.Equal(Visibility.Collapsed, window.InputMonitoringNotice.Visibility);
                model.InputMonitoringAction = RoutineInputMonitoringAction.Enable;
                CheckEditorLanguages(window, language, "Ui_RoutineEditor", _ =>
                {
                    Layout(window, 440, 600);
                    var notice = window.InputMonitoringNotice;
                    Assert.Equal(Visibility.Visible, notice.Visibility);
                    Assert.True(notice.ActualHeight > 0);
                    Assert.Equal(language["Listen_Persistence"], notice.Text);
                    Assert.Equal(notice.Text, System.Windows.Automation.AutomationProperties.GetHelpText(window.InputMonitoringActionBox));
                    AssertFieldsWithin(window.VolumeTargetsExpander, window.RoutineEditorScrollViewer);
                });
                model.InputMonitoringAction = RoutineInputMonitoringAction.Disable;
                Layout(window, 440, 600);
                Assert.Equal(Visibility.Collapsed, window.InputMonitoringNotice.Visibility);
            }
            finally { window.AllowCloseWithoutPrompt(); window.Close(); }
            return Task.CompletedTask;
        }));

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task MixerDraftAndPlaybackMaximumAreEditableInEveryLanguage(AppTheme theme) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(theme, () =>
        {
            foreach (var option in LocalizationService.Languages.Where(o => o.Code != "System"))
            {
                var language = new LocalizationService(option.Code);
                using var model = new RoutineEditorViewModel([], [], preloadNetworks: false);
                model.ApplyStarterTemplate(RoutineStarterTemplate.NightVolume, language);
                model.SelectedSection = RoutineEditorSection.Actions;
                var window = new RoutineEditorWindow(model, localization: language);
                try
                {
                    window.UpdateResponsiveLayout(440);
                    Layout(window, 440, 600);
                    Assert.Equal(1, window.OutputVolumeModeBox.SelectedIndex);
                    Assert.True(window.OutputVolumeModeBox.ActualWidth > 0);
                    AssertFieldsWithin(window.VolumeTargetsExpander, window.RoutineEditorScrollViewer);
                    window.UpdateResponsiveLayout(780);
                    Layout(window, 780, 700);
                    var scroll = window.RoutineEditorScrollViewer;
                    scroll.ScrollToVerticalOffset(window.VolumeTargetsExpander.TranslatePoint(new Point(), scroll).Y - 8);
                    Layout(window, 780, 700);
                    Capture((FrameworkElement)window.Content, $"maximum-{theme}-{option.Code}.png", "AUDIOPILOT_FEATURE_SHOTS");
                    WpfVisualAssertions.NoBindingErrors((FrameworkElement)window.Content);
                }
                finally { window.AllowCloseWithoutPrompt(); window.Close(); }
            }
            using var draft = new RoutineEditorViewModel([], [], preloadNetworks: false);
            draft.ApplyReviewedPreset(AppViewModel.CreateMixerDraft(MixerAppAction.Lower, @"C:\Apps\Music.exe", "Music", 55));
            draft.SelectedSection = RoutineEditorSection.Triggers;
            draft.EditAutomaticTrigger(Assert.Single(draft.TriggerEntries));
            var lower = new RoutineEditorWindow(draft);
            try
            {
                Layout(lower, 780, 700);
                Assert.Equal(Visibility.Visible, lower.InlineTriggerEditorCard.Visibility);
                Assert.Equal(ApplicationTriggerMode.CaptureActive, draft.ApplicationTriggerMode);
                Assert.False(draft.CanSaveRoutine);
            }
            finally { lower.AllowCloseWithoutPrompt(); lower.Close(); }
            return Task.CompletedTask;
        }));

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task ScheduledRangesDeviceActivityPowerAndRequirementsFitTheEditor(AppTheme theme) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(theme, async () =>
        {
            var language = new LocalizationService("en");
            using var model = new RoutineEditorViewModel([new() { Id = "usb", Name = "USB DAC" }],
                [new() { Id = "mic", Name = "Studio Mic" }], new AudioRoutine
                {
                    Name = "Studio",
                    OutputVolumePercent = 35,
                    Triggers = [new() { Kind = RoutineTriggerKind.Scheduled, Time = new(22, 0), EndTime = new(7, 0) }],
                    RestorePreviousAudioOnDeactivate = true,
                }, preloadNetworks: false);
            model.EditAutomaticTrigger(Assert.Single(model.TriggerEntries));
            var draft = model.ActiveTriggerDraft!;
            var child = new RoutineTriggerEditorWindow(model, (_, _, _) => { }, (_, _, _) => Task.CompletedTask);
            LocalizationContext.SetService(child, language);
            try
            {
                Assert.True(draft.EndsNextDay);
                // The first locale can render before the asynchronous zone list has arrived.
                Layout(child, 510, 700);
                var zone = Assert.Single(WpfVisualTree.Descendants((FrameworkElement)child.Content).OfType<ComboBox>(),
                    box => box.Name == "ScheduleTimeZoneComboBox");
                await TestExecutionGuards.WaitUntilAsync(() => zone.SelectedItem != null, "Time zone did not load", TimeSpan.FromSeconds(5));
                Assert.Equal(draft.ScheduleTimeZoneId, zone.SelectedValue);
                CheckTrigger("range", 700, () => Assert.True(child.TriggerEditorPanel.ScheduleRangeBox.IsChecked));
                draft.SelectedTriggerMode = "Audio device activity";
                CheckTrigger("activity", 430, () => Assert.Equal(model.ActivityChoices[0], child.TriggerEditorPanel.ActivityDeviceBox.SelectedItem));
                draft.SelectedTriggerMode = "Power source";
                draft.PowerSourceIndex = 2;
                CheckTrigger("power", 430, () => Assert.Equal(2, child.TriggerEditorPanel.PowerSourceBox.SelectedIndex));
            }
            finally { child.Close(); }

            void CheckTrigger(string feature, int height, Action assertChoice) => CheckEditorLanguages(child, language, "Ui_EditTrigger", code =>
            {
                Layout(child, 360, 430);
                AssertTriggerLayout(child);
                Layout(child, 510, height);
                AssertTriggerLayout(child);
                WpfVisualAssertions.NoBindingErrors((FrameworkElement)child.Content);
                assertChoice();
                Capture((FrameworkElement)child.Content, $"{feature}-{theme}-{code}.png");
            });

            model.SelectedSection = RoutineEditorSection.Conditions;
            model.RequireDevice = true;
            model.SelectedRequiredDevice = Assert.Single(model.OutputRequirementChoices);
            model.RequireInputDevice = true;
            model.SelectedRequiredInput = Assert.Single(model.InputRequirementChoices);
            model.RequirePower = true;
            model.RequireActivity = true;
            model.RequiredActivityStateIndex = 1;
            model.RequiredApplicationPath = @"C:\Apps\Music.exe";
            model.RequiredApplicationStateIndex = 2;
            var window = new RoutineEditorWindow(model, localization: language);
            try
            {
                CheckEditorLanguages(window, language, "Ui_RoutineEditor", code =>
                {
                    foreach (int width in InlineTriggerWidths)
                    {
                        window.UpdateResponsiveLayout(width);
                        Layout(window, width, 710);
                        AssertFieldsWithin(window.ConditionsSectionPanel, window.RoutineEditorScrollViewer);
                        AssertDeviceConditionLabels(window, language);
                    }
                    window.UpdateResponsiveLayout(880);
                    Layout(window, 880, 1120);
                    Assert.Equal(5, model.ConfiguredConditionsCount);
                    Assert.Equal(model.SelectedRequiredInput, window.RequiredInputBox.SelectedItem);
                    Assert.Equal(model.SelectedRequiredDevice, window.RequiredDeviceBox.SelectedItem);
                    WpfVisualAssertions.NoBindingErrors((FrameworkElement)window.Content);
                    Capture((FrameworkElement)window.Content, $"requirements-{theme}-{code}.png");
                });
                model.RequiredInputStateIndex = 1;
                Layout(window, 880, 710);
                Assert.Equal(Visibility.Collapsed, ConditionLabel(window.RequiredInputMuteBox).Visibility);
                Assert.Equal(Visibility.Visible, ConditionLabel(window.RequiredDeviceMuteBox).Visibility);
                model.RequiredInputStateIndex = 0;
                model.RequiredDeviceStateIndex = 1;
                Layout(window, 880, 710);
                Assert.Equal(Visibility.Visible, ConditionLabel(window.RequiredInputMuteBox).Visibility);
                Assert.Equal(Visibility.Collapsed, ConditionLabel(window.RequiredDeviceMuteBox).Visibility);
            }
            finally { window.Close(); }
        }));

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task WebsiteTriggerKeepsItsDomainVisibleAtBothEditorWidths(AppTheme theme) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(theme, () =>
        {
            var language = new LocalizationService("en");
            using var model = new RoutineEditorViewModel([], [], suggestedName: "Studio", preloadNetworks: false);
            model.AddAutomaticTrigger();
            var draft = model.ActiveTriggerDraft!;
            draft.SelectedApplicationTriggerMode = "While a website plays audio";
            draft.Website = "meet.google.com";
            var child = new RoutineTriggerEditorWindow(model, (_, _, _) => { }, (_, _, _) => Task.CompletedTask);
            LocalizationContext.SetService(child, language);
            try
            {
                CheckEditorLanguages(child, language, "RoutineChoice_NewTrigger", code =>
                {
                    Layout(child, 360, 430);
                    AssertTriggerLayout(child);
                    Layout(child, 510, 440);
                    AssertTriggerLayout(child);
                    var box = child.TriggerEditorPanel.WebsiteBox;
                    Assert.True(box.ActualWidth > 0);
                    Assert.Equal(draft.Website, box.Text);
                    WpfVisualAssertions.NoBindingErrors((FrameworkElement)child.Content);
                    Capture((FrameworkElement)child.Content, $"website-{theme}-{code}.png", "AUDIOPILOT_BROWSER_ROUTINE_SHOTS");
                });
            }
            finally { child.Close(); }
            return Task.CompletedTask;
        }));

    // Reuse only a fixed draft inside one test. The window, service and view model
    // never cross a test or theme boundary.
    private static void CheckEditorLanguages(Window window, LocalizationService language, string titleKey, Action<string> check)
    {
        foreach (LanguageOption option in LocalizationService.Languages)
        {
            if (option.Code == "System") continue;
            var previous = window.FlowDirection;
            language.SetLanguage(option.Code);
            RemeasureIfMirrored((FrameworkElement)window.Content, previous);
            check(option.Code);
            Assert.Equal(option.Code, language.Language);
            Assert.Equal(language[titleKey], window.Title);
            Assert.Equal(option.Code == "ar" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight, window.FlowDirection);
        }
    }

    private static readonly int[] InlineTriggerWidths = [424, 712];
    private static readonly string[] SchedulePreviewLocaleSequence = ["ar", "en", "ja", "ar"];
    private static readonly string[] SpeechTemplateNames = ["Conversation", "Speaking"];

    [Theory]
    [InlineData(AppTheme.Light, "fr", "Wildcard (e.g., '* - Google Chrome')")]
    [InlineData(AppTheme.Dark, "ru", "Regex (e.g., '.*Chrome.*')")]
    public Task InlineTriggerChoicesFitWhenThePreviewFirstAppears(AppTheme theme, string locale, string titleMode) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(theme, () =>
        {
            using var model = CreateModel();
            var window = new RoutineEditorWindow(model, localization: new LocalizationService(locale));
            try
            {
                model.SelectedSection = RoutineEditorSection.Triggers;
                window.NewTriggerButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var draft = model.ActiveTriggerDraft!;
                draft.SelectedTriggerMode = "Application";
                draft.SelectedApplicationTriggerMode = "While application plays audio";
                CheckChoice(RoutineTriggerDraftViewModel.ApplicationTriggerModeOptions);
                draft.SelectedApplicationTriggerMode = "When application window is focused";
                draft.SelectedApplicationTriggerTitleMatchMode = titleMode;
                CheckChoice(RoutineTriggerDraftViewModel.ApplicationTriggerTitleMatchModeOptions);

                void CheckChoice(IReadOnlyList<string> choices)
                {
                    Layout(window, 712, 620);
                    Assert.Equal(Visibility.Visible, window.PreviewRailBorder.Visibility);
                    var picker = Assert.Single(WpfVisualTree.Descendants(window.InlineTriggerEditorCard).OfType<ComboBox>(),
                        box => box.ItemsSource == choices);
                    var site = (ContentPresenter)picker.Template.FindName("ContentSite", picker);
                    var text = Assert.Single(WpfVisualTree.Descendants(site).OfType<TextBlock>());
                    Assert.False(string.IsNullOrWhiteSpace(text.Text));
                    Assert.InRange(text.ActualWidth, 1, picker.ActualWidth - site.Margin.Left - site.Margin.Right + 1);
                    Assert.InRange(text.ActualHeight, 1, picker.ActualHeight - site.Margin.Top - site.Margin.Bottom + 1);
                }
            }
            finally { window.Close(); }
            return Task.CompletedTask;
        }));

    public static IEnumerable<TheoryDataRow<AppTheme, string>> WifiPickerCases()
    {
        foreach (var language in LocalizationService.Languages)
        {
            if (language.Code == "System") continue;
            yield return new(AppTheme.Dark, language.Code);
            yield return new(AppTheme.Light, language.Code);
        }
    }

    [Theory]
    [MemberData(nameof(WifiPickerCases))]
    public Task WifiPickerStatesPreserveExactInputAndSelection(AppTheme theme, string locale) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(theme, async () =>
        {
            var language = new LocalizationService(locale);
            var pending = new TaskCompletionSource<NetworkDiscoveryResult>(TaskCreationOptions.RunContinuationsAsynchronously);
            IReadOnlyList<string> names = ["Home", "home", "Home office", "Studio"];
            uint? error = null;
            bool wait = false;
            using var model = CreateModel(_ => wait ? pending.Task
                : Task.FromResult(new NetworkDiscoveryResult(names, new WifiScanResult([], error).Warning)));
            var parent = new RoutineEditorWindow(model, localization: language);
            model.AddAutomaticTrigger();
            model.SelectedTriggerMode = "Network";
            var child = new RoutineTriggerEditorWindow(model, (_, _, _) => { }, (_, _, _) => Task.CompletedTask);
            LocalizationContext.SetService(child, language);
            try
            {
                model.SelectedSection = RoutineEditorSection.Conditions;
                model.IsConditionsExpanded = true;
                void Render()
                {
                    Layout(parent, 440, 620);
                    Layout(child, 360, 430);
                }

                Render();
                var required = (ComboBox)parent.FindName("RequiredNetworkBox");
                var trigger = child.TriggerEditorPanel.TriggerNetworkBox;
                var status = child.TriggerEditorPanel.NetworkDiscoveryWarningText;
                var conditionStatus = (TextBlock)parent.FindName("NetworkDiscoveryWarningText");
                foreach (ComboBox picker in new[] { required, trigger })
                {
                    var bindings = ((Grid)picker.Parent).InputBindings.OfType<KeyBinding>();
                    Assert.Same(model.RefreshNetworksCommand, Assert.Single(bindings, b => b.Key == Key.F5).Command);
                }
                Assert.True(required.IsTextSearchCaseSensitive);
                Assert.True(trigger.IsTextSearchCaseSensitive);
                required.SelectedItem = "home";
                trigger.SelectedItem = "Studio";

                wait = true;
                Task scan = model.RefreshNetworksAsync(true);
                Assert.False(model.RefreshNetworksCommand.CanExecute(null));
                Render();
                Assert.False(child.TriggerEditorPanel.TriggerNetworkRefreshButton.IsEnabled);
                Assert.Equal(language["Ui_ScanningNetworks"], status.Text);
                Assert.Equal(status.Text, conditionStatus.Text);
                Capture((FrameworkElement)child.Content, $"wifi-scanning-{theme}-{locale}.png");

                var input = (TextBox)trigger.Template.FindName("PART_EditableTextBox", trigger);
                input.Text = "Hom";
                Render();
                Assert.Equal("Hom", model.TriggerNetworkName);
                Assert.Equal("Hom", trigger.Text);
                names = ["Guest", "Home", "home", "Home office"];
                pending.SetResult(new(names));
                await scan;
                Assert.True(model.RefreshNetworksCommand.CanExecute(null));
                Render();
                Assert.True(child.TriggerEditorPanel.TriggerNetworkRefreshButton.IsEnabled);
                Assert.Equal("home", required.SelectedItem);
                Assert.Equal("Hom", trigger.Text);
                Assert.Equal("Hom", model.TriggerNetworkName);
                Assert.Equal(Visibility.Collapsed, status.Visibility);

                wait = false;
                foreach (var (code, key) in new (uint, string)[]
                {
                    (5, "Message_WiFiScanningWasDeniedCheckLocation"),
                    (1460, "Message_WifiIncomplete"),
                    (1062, "Message_WifiUnavailable"),
                    (0x80342002, "Message_WifiOff"),
                })
                {
                    error = code;
                    await model.RefreshNetworksAsync(true);
                    Render();
                    Assert.Equal(language[key], status.Text);
                    Assert.Equal(status.Text, conditionStatus.Text);
                    Assert.Equal(Visibility.Visible, status.Visibility);
                    Assert.Equal("Hom", trigger.Text);
                    Assert.Equal("home", required.Text);
                    AssertTriggerLayout(child);
                }
                Capture((FrameworkElement)child.Content, $"wifi-off-{theme}-{locale}.png");
                conditionStatus.BringIntoView();
                Render();
                Capture((FrameworkElement)parent.Content, $"wifi-conditions-{theme}-{locale}.png");
                WpfVisualAssertions.NoBindingErrors((FrameworkElement)child.Content);
                WpfVisualAssertions.NoBindingErrors((FrameworkElement)parent.Content);
            }
            finally { pending.TrySetCanceled(); child.Close(); parent.Close(); }
        }));

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task AppRulesHaveAnIndependentAccessibleSection(AppTheme theme) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(theme, () =>
        {
            foreach (LanguageOption option in LocalizationService.Languages)
            {
                string locale = option.Code;
                if (locale == "System") continue;
                var language = new LocalizationService(locale);
                using var model = new RoutineEditorViewModel([], [], suggestedName: "Studio", preloadNetworks: false,
                    captureCurrentAudioSetup: () => null);
                var window = new RoutineEditorWindow(model, localization: language,
                    checkRoutine: (_, _) => throw new InvalidOperationException(),
                    testRoutine: (_, _) => throw new InvalidOperationException(),
                    reviewPreset: (_, _) => throw new InvalidOperationException());
                try
                {
                    var content = (FrameworkElement)window.Content;
                    window.UpdateResponsiveLayout(864);
                    Layout(window, 864, 681);
                    Assert.False(window.AppAudioRulesExpander.IsExpanded);
                    Assert.False(window.VolumeTargetsExpander.IsExpanded);
                    Capture(content, $"actions-{theme}-{locale}.png");
                    var viewer = window.RoutineEditorScrollViewer;
                    double bottom = window.AppAudioRulesExpander.TranslatePoint(new Point(0, window.AppAudioRulesExpander.ActualHeight), viewer).Y;
                    Assert.True(bottom <= viewer.ViewportHeight + 1, $"{locale} app rules header bottom {bottom} exceeds {viewer.ViewportHeight}.");

                    Assert.True(viewer.ScrollableHeight == 0, $"{locale} initial actions overflow by {viewer.ScrollableHeight} DIPs.");
                    model.SwitchToApplicationRouting();
                    model.TargetAppPath = @"C:\Apps\Chat.exe";
                    foreach (int width in VolumeEditorWidths)
                    {
                        window.UpdateResponsiveLayout(width);
                        Layout(window, width, 760);
                        AssertFieldsWithin(window.ActionsSectionPanel, viewer);
                        Assert.Equal("• " + language["Routine_RunManually"], window.PreviewWhenText.Text);
                        Capture(content, $"primary-app-{width}-{theme}-{locale}.png");
                    }
                    model.SwitchToSystemRouting();
                    model.ApplyReviewedPreset(new AudioRoutine
                    {
                        Name = "Studio",
                        TriggerKind = RoutineTriggerKind.SteamBigPicture,
                        AppAudioRules = [new()
                        {
                            AppPath = @"C:\Apps\Music.exe",
                            VolumePercent = 40,
                            RouteOnLaunch = true,
                            Output = new() { Id = "headset", Name = "USB Headset" },
                        }],
                    });
                    Assert.True(window.AppAudioRulesExpander.IsExpanded);
                    Assert.False(window.VolumeTargetsExpander.IsExpanded);
                    Layout(window, 864, 681);
                    window.RoutineEditorScrollViewer.ScrollToBottom();
                    Layout(window, 864, 681);
                    Capture(content, $"configured-{theme}-{locale}.png");
                    window.UpdateResponsiveLayout(440);
                    Layout(window, 440, 660);
                    Assert.Equal("1 / 16", System.Windows.Automation.AutomationProperties.GetItemStatus(window.AppAudioRulesExpander));
                    Assert.Equal(Visibility.Collapsed, window.RuleOnLaunchBox.Visibility);
                    model.EditAppAudioRule(Assert.Single(model.AppAudioRules));
                    Assert.Equal(1, model.ConfiguredActionsCount);
                    Assert.Equal(language["Routine_AppAudioRulePendingEdit"], model.PreviewThenPresentation(language));
                    Assert.StartsWith(language["Routine_AppAudioRulePendingEdit"], model.EditorSummaryPresentation(language));
                    ReadOnlySpan<int> widths = [864, 440];
                    foreach (int width in widths)
                    {
                        window.UpdateResponsiveLayout(width);
                        Layout(window, width, 660);
                        var optionBox = window.RuleOnLaunchBox;
                        Assert.Equal(Visibility.Visible, optionBox.Visibility);
                        Assert.True(optionBox.IsChecked);
                        Assert.Equal(language["Routine_RouteOnLaunch"], System.Windows.Automation.AutomationProperties.GetName(optionBox));
                        viewer.ScrollToVerticalOffset(viewer.VerticalOffset + optionBox.TranslatePoint(new Point(), viewer).Y - (width == 440 ? 145 : 235));
                        Layout(window, width, 660);
                        var label = Assert.IsType<TextBlock>(optionBox.Content);
                        var bounds = label.TransformToAncestor(viewer).TransformBounds(new Rect(label.RenderSize));
                        Assert.True(bounds.Top >= 0 && bounds.Left >= 0);
                        Assert.InRange(bounds.Right, 1, viewer.ActualWidth + 1);
                        Assert.InRange(bounds.Bottom, 1, viewer.ActualHeight + 1);
                        Assert.True(label.ActualHeight >= label.DesiredSize.Height - 1);
                        WpfVisualAssertions.NoBindingErrors(content);
                        Capture(content, $"route-launch-{width}-{theme}-{locale}.png");
                    }
                    window.AppAudioRulesExpander.SetCurrentValue(Expander.IsExpandedProperty, false);
                    Layout(window, 440, 660);
                    Assert.Equal("1 / 16", model.AppAudioRuleCount);
                    Assert.NotNull(model.PendingAppAudioRuleHint);
                    model.MarkValidationAttempted();
                    window.NavigateToValidationIssue(Assert.Single(model.ValidationIssues, issue => issue.FieldKey == "AppAudioRules"));
                    Assert.True(window.AppAudioRulesExpander.IsExpanded);
                    Assert.False(window.VolumeTargetsExpander.IsExpanded);
                    model.CancelAppAudioRuleEdit();
                    Assert.Null(model.PendingAppAudioRuleHint);
                    Assert.False(model.CanRouteOnLaunch);
                    Assert.Single(model.AppAudioRules);
                    window.RoutineEditorScrollViewer.ScrollToBottom();
                    Layout(window, 440, 660);
                    Assert.True(window.NewAppAudioRuleFadeBox.ActualWidth > 0);
                    foreach (var (box, label) in new[] { (window.RuleOutputDeviceBox, "Ui_PlaybackTarget"), (window.RuleInputDeviceBox, "Ui_MicrophoneTarget") })
                    {
                        Assert.True(box.ActualWidth > 100);
                        Assert.Equal(0, box.SelectedIndex);
                        Assert.Equal(language[label], System.Windows.Automation.AutomationProperties.GetName(box));
                    }
                    WpfVisualAssertions.NoBindingErrors(content);
                    Capture(content, $"app-rules-{theme}-{locale}.png");
                    model.ResetToInitialState();
                    Assert.False(window.AppAudioRulesExpander.IsExpanded);
                }
                finally { window.Close(); }
            }
            return Task.CompletedTask;
        }));

    private sealed class SpeechTestLease(bool conversation = false) : IDisposable
    {
        internal Action<SpeechPreviewReport> Report { get; private set; } = null!;
        internal int DisposeCount { get; private set; }

        internal SpeechTestLease Start(string? app, SpeechSettings settings, Action<SpeechPreviewReport> report)
        {
            if (conversation)
            {
                Assert.Equal(@"C:\Apps\Voice.exe", app);
                Assert.Equal(SpeechSource.Conversation, settings.Source);
                Assert.True(settings.RequireAppCapture);
                Assert.Null(settings.MicrophoneId);
            }
            else
            {
                Assert.True(string.IsNullOrEmpty(app));
                Assert.Equal(SpeechSource.Microphone, settings.Source);
                Assert.Equal("test-endpoint", settings.MicrophoneId);
            }
            Report = report;
            return this;
        }

        public void Dispose() => DisposeCount++;
    }

    [Fact]
    public Task SpeechPreviewStopsForSourceAndConsentChangesButNotUnrelatedDeviceRefresh()
    {
        Assert.SkipUnless(SpeechAnalysis.IsAvailable, "The speech model is unavailable.");
        return SharedStaDispatcherHost.RunAsync(() => WithResources(AppTheme.Dark, () =>
        {
            var inputs = new ObservableCollection<CycleDevice> { new() { Name = "Headset", Id = "test-endpoint" } };
            using var editor = new RoutineEditorViewModel([], inputs, preloadNetworks: false);
            editor.AddAutomaticTrigger();
            var speech = new SpeechSettings { Source = SpeechSource.Microphone, MicrophoneId = "test-endpoint" };
            var draft = editor.ActiveTriggerDraft!;
            draft.Load(new() { ApplicationMode = ApplicationTriggerMode.PlaybackActive, Speech = speech });
            var child = new RoutineTriggerEditorWindow(editor, (_, _, _) => { }, (_, _, _) => Task.CompletedTask);
            var panel = child.TriggerEditorPanel;
            var language = new LocalizationService("en");
            LocalizationContext.SetService(child, language);
            try
            {
                Layout(child, 510, 790);
                panel.AttachSpeechPreview();
                panel.StartSpeechPreview(static (_, _, _) => throw new InvalidOperationException("Missing permission"));
                panel.SpeechConsent.IsChecked = true;
                panel.SpeechConsent.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.True(SpeechAnalysis.IsAuthorized(null, speech));
                var calibration = new SpeechCalibration();
                var pending = new SpeechTestLease();
                panel.StartSpeechPreview(pending.Start, calibration);
                for (int i = 0; i < 165; i++) calibration.Observe(0);
                calibration.BeginSpeaking();
                FinishSpeaking(calibration, .4f);
                pending.Report(new(null, false, Stage: calibration.Stage));
                Layout(child, 510, 790);
                Assert.Equal(Visibility.Visible, panel.CalibrationApply.Visibility);
                SpeechAnalysis.StopAll();
                SpeechAnalysis.Authorize(null, speech);
                panel.CalibrationApply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                Assert.Equal(Visibility.Collapsed, panel.CalibrationApply.Visibility);
                Assert.Equal(speech, draft.CaptureSpeech());
                Assert.Equal(1, pending.DisposeCount);
                var first = new SpeechTestLease();
                panel.StartSpeechPreview(first.Start);
                first.Report(new(null, null));
                Layout(child, 510, 790);
                Assert.Equal(language["Routine_SpeechNoSource"], panel.SpeechReading.Text);
                first.Report(new(null, null, ShowSourceHints: true));
                Layout(child, 360, 430);
                Assert.Equal(language["Routine_SpeechCheckMic"], panel.SpeechReading.Text);
                inputs.Add(new() { Name = "Webcam", Id = "other" });
                first.Report(new(null, true));
                Layout(child, 510, 790);
                Assert.Equal(0, first.DisposeCount);
                Assert.Equal(language["Routine_SpeechDetected"], panel.SpeechReading.Text);
                language.SetLanguage("ja");
                Layout(child, 510, 790);
                Assert.Equal(language["Routine_SpeechDetected"], panel.SpeechReading.Text);

                // Revoking and granting the same endpoint before the UI pumps must
                // still invalidate any old preview and its queued events.
                first.Report(new(null, false, Input: new("Stale", -50, true)));
                SpeechAnalysis.StopAll();
                SpeechAnalysis.Authorize(null, speech);
                Layout(child, 510, 790);
                Assert.Equal(1, first.DisposeCount);
                Assert.Empty(panel.SpeechReading.Text);
                Assert.Empty(panel.SpeechInputName.Text);
                Assert.True(panel.SpeechTestButton.IsEnabled);

                draft.SpeechSensitivityIndex = (int)SpeechSensitivity.Sensitive;
                var second = new SpeechTestLease();
                panel.StartSpeechPreview(second.Start);
                second.Report(new(null, true, Input: new("Headset", -18, false)));
                second.Report(new(null, false, Input: new("Headset", -50, true)));
                first.Report(new(null, true, Input: new("Stale", -20, false)));
                Layout(child, 510, 790);
                Assert.Equal(language["Routine_SpeechWaiting"], panel.SpeechReading.Text);
                Assert.Equal("Headset", panel.SpeechInputName.Text);
                Assert.Equal(language["Routine_SpeechQuietSensitive"], panel.SpeechInputHint.Text);
                inputs.RemoveAt(0);
                Assert.Equal(1, second.DisposeCount);
                Assert.Empty(panel.SpeechInputName.Text);
                Assert.False(panel.SpeechTestButton.IsEnabled);
                Assert.True(draft.SelectedSpeechMicrophone?.IsMissing);
                Assert.Equal(language["Routine_SpeechCheckMic"], panel.SpeechReading.Text);
                inputs.Add(new() { Name = "Headset", Id = "test-endpoint" });
                Assert.True(panel.SpeechTestButton.IsEnabled);
                var unavailable = new SpeechTestLease();
                panel.StartSpeechPreview(unavailable.Start);
                unavailable.Report(new(null, null, Unavailable: true));
                Layout(child, 510, 790);
                Assert.Equal(1, unavailable.DisposeCount);
                Assert.Equal(language["Routine_SpeechUnavailable"], panel.SpeechReading.Text);
                Assert.Equal(Visibility.Visible, panel.SpeechTestButton.Visibility);
                var third = new SpeechTestLease();
                panel.StartSpeechPreview(third.Start);
                Assert.Empty(panel.SpeechReading.Text);
                draft.SelectedSpeechMicrophone = draft.SpeechMicrophones[0];
                Assert.Equal(1, third.DisposeCount);
                Assert.False(panel.SpeechConsent.IsChecked);
                Assert.False(panel.SpeechTestButton.IsEnabled);
                draft.SelectedSpeechMicrophone = draft.SpeechMicrophones.Single(x => x.Id == speech.MicrophoneId);
                var fourth = new SpeechTestLease();
                panel.StartSpeechPreview(fourth.Start);
                draft.DetectionIndex = 0;
                Assert.Equal(1, fourth.DisposeCount);
                Assert.False(SpeechAnalysis.IsAnalyzing);
            }
            finally
            {
                panel.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
                child.Close();
                SpeechAnalysis.StopAll();
            }
            return Task.CompletedTask;
        }));
    }

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task SpeechPermissionAndAvailabilityFeedbackFitsLocalizedWindows(AppTheme theme) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(theme, () =>
        {
            foreach (LanguageOption option in LocalizationService.Languages)
            {
                string locale = option.Code;
                if (locale == "System") continue;
                var language = new LocalizationService(locale);
                var diagnostics = new DiagnosticsWindow(() => new(new(DateTimeOffset.UtcNow, "gui", "inactive", null, null, null, 0), ""),
                    static _ => throw new InvalidOperationException(), TestContext.Current.CancellationToken, localization: language);
                try
                {
                    diagnostics.AutomationTab.IsChecked = true;
                    SpeechAnalysis.SetRoutineNotices(SpeechNotice.SourceLimit);
                    Layout(diagnostics, 460, 460);
                    Assert.Equal(language["Routine_SpeechSourceLimit"], diagnostics.SpeechStatus.Text);
                    SpeechAnalysis.SetRoutineNotices(SpeechNotice.Unavailable);
                    Layout(diagnostics, 460, 460);
                    Assert.Equal(language["Routine_SpeechUnavailable"], diagnostics.SpeechStatus.Text);
                    SpeechAnalysis.SetRoutineNotices(SpeechNotice.PermissionRequired);
                    Layout(diagnostics, 460, 460);
                    Assert.Equal(Visibility.Visible, diagnostics.SpeechGroup.Visibility);
                    Assert.Equal(Visibility.Collapsed, diagnostics.StopSpeech.Visibility);
                    Assert.Equal(language["Routine_SpeechPending"], diagnostics.SpeechStatus.Text);
                    WpfVisualAssertions.NoBindingErrors((FrameworkElement)diagnostics.Content);
                    CaptureSpeech(diagnostics, 660, 560, $"speech-pending-{theme}-{locale}.png");

                    // Grant an inert, synthetic endpoint. Preview reports are simulated without capture.
                    if (!SpeechAnalysis.IsAvailable) continue;
                    var speech = new SpeechSettings { Source = SpeechSource.Microphone, MicrophoneId = "test-endpoint" };
                    SpeechAnalysis.Authorize(null, speech);
                    SpeechAnalysis.SetRoutineNotices(SpeechNotice.PermissionRequired | SpeechNotice.Unavailable);
                    Layout(diagnostics, 460, 460);
                    Assert.Equal(string.Join(Environment.NewLine, language["Routine_SpeechAllowed"],
                        language["Routine_SpeechPending"], language["Routine_SpeechUnavailable"]), diagnostics.SpeechStatus.Text);
                    SpeechAnalysis.SetRoutineNotices(SpeechNotice.None);
                    diagnostics.Dispatcher.Invoke(static () => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                    Layout(diagnostics, 460, 460);
                    Assert.Equal(language["Routine_SpeechAllowed"], diagnostics.SpeechStatus.Text);
                    Assert.Equal(Visibility.Visible, diagnostics.StopSpeech.Visibility);
                    Assert.True(diagnostics.StopSpeech.ActualWidth > 0);
                    Assert.InRange(diagnostics.StopSpeech.ActualWidth, 1, diagnostics.AutomationScrollViewer.ViewportWidth);
                    CaptureSpeech(diagnostics, 660, 560, $"speech-allowed-{theme}-{locale}.png");
                    using var editor = new RoutineEditorViewModel([], [new() { Name = "Headset", Id = "test-endpoint" }], preloadNetworks: false);
                    editor.AddAutomaticTrigger();
                    editor.ActiveTriggerDraft!.Load(new() { ApplicationMode = ApplicationTriggerMode.PlaybackActive, Speech = speech });
                    var child = new RoutineTriggerEditorWindow(editor, (_, _, _) => { }, (_, _, _) => Task.CompletedTask);
                    try
                    {
                        LocalizationContext.SetService(child, language);
                        Layout(child, 360, 430);
                        AssertTriggerLayout(child);
                        Assert.True(child.TriggerEditorPanel.SpeechConsent.IsChecked);
                        Assert.True(child.TriggerEditorPanel.SpeechTestButton.IsEnabled);
                        Assert.False(SpeechAnalysis.IsAnalyzing);
                        CaptureSpeech(child, 510, 790, $"speech-authorized-{theme}-{locale}.png");

                        var panel = child.TriggerEditorPanel;
                        panel.AttachSpeechPreview();
                        var draft = editor.ActiveTriggerDraft!;
                        VerifyCalibration(child, draft, language, theme, locale, conversation: false);
                        var lease = new SpeechTestLease();
                        panel.StartSpeechPreview(lease.Start);
                        lease.Report(new(null, null, SourceLimit: true));
                        child.Dispatcher.Invoke(static () => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                        Layout(child, 360, 430);
                        Assert.Equal(language["Routine_SpeechSourceLimit"], panel.SpeechReading.Text);
                        AssertTriggerLayout(child);
                        lease.Report(new(null, true, Input: new("Headset", -18, false)));
                        child.Dispatcher.Invoke(static () => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                        Layout(child, 360, 430);
                        AssertTriggerLayout(child);
                        Assert.Equal(language["Routine_SpeechDetected"], panel.SpeechReading.Text);
                        Assert.Equal(Visibility.Visible, panel.SpeechInputPanel.Visibility);
                        Assert.Equal("Headset", panel.SpeechInputName.Text);
                        Assert.Equal("-18 dBFS", panel.SpeechInputDb.Text);
                        Assert.Equal(70, panel.SpeechInputMeter.Level);
                        Assert.Equal(Visibility.Collapsed, panel.SpeechInputHint.Visibility);
                        AssertSpeechHint(child, panel.SpeechInputName);
                        AssertSpeechHint(child, panel.SpeechInputDb);
                        var viewer = (ScrollViewer)child.FindName("TriggerEditorScrollViewer");
                        foreach (FrameworkElement field in new FrameworkElement[] { panel.SpeechStopButton, panel.SpeechRevokeButton, panel.SpeechReading })
                        {
                            Rect bounds = field.TransformToAncestor(viewer).TransformBounds(new Rect(field.RenderSize));
                            Assert.InRange(bounds.Width, 1, viewer.ViewportWidth + 1);
                            Assert.InRange(bounds.Right, bounds.Width - 1, viewer.ViewportWidth + 1);
                        }
                        Assert.Equal(Visibility.Visible, panel.SpeechStopButton.Visibility);
                        Assert.Equal(Visibility.Collapsed, panel.SpeechTestButton.Visibility);
                        CaptureSpeech(child, 510, 870, $"speech-preview-{theme}-{locale}.png");
                        lease.Report(new(null, false, Input: new("Headset", -47, true)));
                        Layout(child, 360, 430);
                        Assert.Equal(language["Routine_SpeechQuiet"], panel.SpeechInputHint.Text);
                        AssertSpeechHint(child, panel.SpeechInputHint);
                        AssertTriggerLayout(child);
                        CaptureSpeech(child, 510, 870, $"speech-quiet-{theme}-{locale}.png");
                        panel.SpeechStopButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.Equal(1, lease.DisposeCount);
                        Assert.Equal(Visibility.Collapsed, panel.SpeechInputPanel.Visibility);
                        Assert.Empty(panel.SpeechInputName.Text);
                        Assert.Equal(0, panel.SpeechInputMeter.Level);
                        Assert.True(SpeechAnalysis.HasPermission);
                        editor.ActiveTriggerDraft!.SpeechSensitivityIndex = (int)SpeechSensitivity.Sensitive;
                        var sensitive = new SpeechTestLease();
                        panel.StartSpeechPreview(sensitive.Start);
                        sensitive.Report(new(null, false, Input: new("Headset", -50, true)));
                        child.Dispatcher.Invoke(static () => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
                        Layout(child, 360, 430);
                        Assert.Equal(language["Routine_SpeechQuietSensitive"], panel.SpeechInputHint.Text);
                        AssertSpeechHint(child, panel.SpeechInputHint);
                        viewer.ScrollToBottom();
                        Layout(child, 360, 430);
                        Rect hint = panel.SpeechInputHint.TransformToAncestor(viewer).TransformBounds(new Rect(panel.SpeechInputHint.RenderSize));
                        Assert.InRange(hint.Bottom, hint.Height, viewer.ViewportHeight + 1);
                        Capture((FrameworkElement)child.Content, $"speech-sensitive-{theme}-{locale}.png", "AUDIOPILOT_SPEECH_SHOTS");
                        panel.StopSpeechPreview(expired: true);
                        Assert.Empty(panel.SpeechInputName.Text);
                        Assert.Equal(Visibility.Collapsed, panel.SpeechInputPanel.Visibility);
                        diagnostics.StopSpeech.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Layout(child, 360, 430);
                        Assert.Equal(language["Routine_SpeechPermissionEnded"], panel.SpeechReading.Text);
                        Assert.True(panel.SpeechConsent.IsEnabled);
                        Assert.False(panel.SpeechTestButton.IsEnabled);
                        AssertTriggerLayout(child);
                        AssertSpeechHint(child, panel.SpeechReading);
                        CaptureSpeech(child, 510, 790, $"speech-ended-{theme}-{locale}.png");
                        panel.SpeechConsent.IsChecked = true;
                        panel.SpeechConsent.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.Empty(panel.SpeechReading.Text);
                        panel.SpeechRevokeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.Equal(language["Routine_SpeechPermissionEnded"], panel.SpeechReading.Text);
                    }
                    finally
                    {
                        child.TriggerEditorPanel.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
                        child.Close();
                    }

                    Layout(diagnostics, 460, 460);
                    Assert.False(SpeechAnalysis.HasPermission);
                    Assert.Equal(Visibility.Collapsed, diagnostics.SpeechGroup.Visibility);
                }
                finally
                {
                    diagnostics.Close();
                    SpeechAnalysis.StopAll();
                    SpeechAnalysis.SetRoutineNotices(SpeechNotice.None);
                }
            }
            return Task.CompletedTask;
        }));

    private static void AssertSpeechHint(RoutineTriggerEditorWindow child, TextBlock field)
    {
        var viewer = (ScrollViewer)child.FindName("TriggerEditorScrollViewer");
        Rect bounds = field.TransformToAncestor(viewer).TransformBounds(new Rect(field.RenderSize));
        Assert.InRange(bounds.Width, 1, viewer.ViewportWidth + 1);
        Assert.InRange(bounds.Right, bounds.Width - 1, viewer.ViewportWidth + 1);
        Assert.True(field.ActualHeight > 0 && field.ActualHeight + 1 >= field.DesiredSize.Height - field.Margin.Top - field.Margin.Bottom);
    }

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task SpeechTriggerControlsFitInlineAndInTheDialog(AppTheme theme) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(theme, () =>
        {
            foreach (LanguageOption option in LocalizationService.Languages)
            {
                string locale = option.Code;
                if (locale == "System") continue;
                var language = new LocalizationService(locale);
                using var model = new RoutineEditorViewModel([], [], suggestedName: "Studio", preloadNetworks: false);
                var parent = new RoutineEditorWindow(model, localization: language,
                    reviewPreset: static (_, _) => Task.FromResult<AudioRoutine?>(null));
                parent.NewTriggerButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var draft = model.ActiveTriggerDraft!;
                draft.SelectedTriggerMode = "Application";
                draft.SelectedApplicationTriggerMode = "While application plays audio";
                draft.TriggerAppPath = @"C:\Apps\Voice.exe";
                draft.DetectionIndex = 2;
                draft.SpeechSourceIndex = (int)SpeechSource.Conversation;
                var child = new RoutineTriggerEditorWindow(model, (_, _, _) => { }, (_, _, _) => Task.CompletedTask);
                LocalizationContext.SetService(child, language);
                try
                {
                    Layout(child, 360, 430);
                    AssertTriggerLayout(child);
                    var panel = child.TriggerEditorPanel;
                    Assert.Equal(2, panel.DetectionBox.SelectedIndex);
                    Assert.True(panel.SpeechMicrophoneBox.ActualWidth > 0);
                    Assert.Equal(0, panel.SpeechMicrophoneBox.SelectedIndex);
                    Assert.False(panel.SpeechConsent.IsChecked);
                    Assert.Equal(OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348) && SpeechAnalysis.IsAvailable,
                        panel.SpeechConsent.IsEnabled);
                    Assert.False(panel.SpeechTestButton.IsEnabled);
                    Assert.Equal(Visibility.Collapsed, panel.SignalPanel.Visibility);
                    Assert.False(panel.SignalTimingOptions.IsExpanded);
                    Layout(child, 510, 995);
                    AssertTriggerLayout(child);
                    WpfVisualAssertions.NoBindingErrors((FrameworkElement)child.Content);
                    Capture((FrameworkElement)child.Content, $"speech-{theme}-{locale}.png", "AUDIOPILOT_SPEECH_SHOTS");
                    panel.SignalTimingOptions.IsExpanded = true;
                    Layout(child, 360, 430);
                    AssertTriggerLayout(child);
                    Assert.True(panel.SignalQuietBox.ActualWidth > 0);
                    CaptureSpeech(child, 510, 1060, $"speech-timing-{theme}-{locale}.png");
                    panel.SignalTimingOptions.IsExpanded = false;

                    var inline = Assert.IsType<AudioPilot.Controls.RoutineTriggerEditorPanel>(parent.InlineTriggerEditorCard.Child);
                    foreach (int width in InlineTriggerWidths)
                    {
                        parent.UpdateResponsiveLayout(width);
                        Layout(parent, width, 720);
                        Assert.True(inline.SpeechSourceBox.ActualWidth > 0);
                        WpfVisualAssertions.NoBindingErrors(inline);
                        var viewer = parent.RoutineEditorScrollViewer;
                        AssertFieldsWithin((FrameworkElement)viewer.Content, viewer);
                    }

                    CheckSpeechConversation(child, draft, language, theme, locale);
                    panel.SpeechSourceBox.SelectedIndex = (int)SpeechSource.Microphone;
                    Layout(child, 510, 790);
                    Assert.Equal(Visibility.Collapsed, panel.TriggerApplicationPicker.Visibility);
                    AssertTriggerLayout(child);
                    WpfVisualAssertions.NoBindingErrors((FrameworkElement)child.Content);
                    Capture((FrameworkElement)child.Content, $"speech-mic-{theme}-{locale}.png", "AUDIOPILOT_SPEECH_SHOTS");
                    Assert.True(model.ConfirmTriggerEdit());
                    var trigger = Assert.Single(model.TriggerEntries).Trigger;
                    Assert.Equal(SpeechSource.Microphone, trigger.Speech?.Source);
                    Assert.Empty(trigger.AppPath);
                    Assert.True(model.RestorePreviousAudioOnDeactivate);

                    model.ApplyReviewedPreset(RoutinePreset.Conversation.Create("Studio", slot =>
                        slot.Index == 1 ? @"C:\Apps\Voice.exe" : @"C:\Apps\Music.exe", _ => throw new InvalidOperationException()));
                    Assert.Equal(RoutineEditorSection.Triggers, model.SelectedSection);
                    parent.UpdateResponsiveLayout(880);
                    Layout(parent, 880, 760);
                    string notice = language[OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348) && SpeechAnalysis.IsAvailable
                        ? "Routine_SpeechPending" : "Routine_SpeechUnavailable"];
                    Assert.Contains(WpfVisualTree.Descendants(parent.AutomaticTriggersItems).OfType<TextBlock>(),
                        item => item.Visibility == Visibility.Visible && item.Text == notice);
                    WpfVisualAssertions.NoBindingErrors((FrameworkElement)parent.Content);
                    Capture((FrameworkElement)parent.Content, $"speech-editor-{theme}-{locale}.png", "AUDIOPILOT_SPEECH_SHOTS");
                    parent.UpdateResponsiveLayout(424);
                    Layout(parent, 424, 640);
                    AssertFieldsWithin((FrameworkElement)parent.RoutineEditorScrollViewer.Content, parent.RoutineEditorScrollViewer);
                    Capture((FrameworkElement)parent.Content, $"speech-compact-{theme}-{locale}.png", "AUDIOPILOT_SPEECH_SHOTS");

                    var entry = Assert.Single(model.TriggerEntries);
                    if (SpeechAnalysis.CanAuthorize(entry.Trigger.AppPath, entry.Trigger.Speech!))
                    {
                        try
                        {
                            SpeechAnalysis.Authorize(entry.Trigger.AppPath, entry.Trigger.Speech!);
                            model.RefreshSpeechNotices();
                            Layout(parent, 424, 640);
                            Assert.DoesNotContain(WpfVisualTree.Descendants(parent.AutomaticTriggersItems).OfType<TextBlock>(),
                                item => item.Visibility == Visibility.Visible && item.Text == notice);
                            Assert.False(SpeechAnalysis.IsAnalyzing);
                        }
                        finally { SpeechAnalysis.StopAll(); }
                        model.RefreshSpeechNotices();
                        Layout(parent, 424, 640);
                        Assert.Contains(WpfVisualTree.Descendants(parent.AutomaticTriggersItems).OfType<TextBlock>(),
                            item => item.Visibility == Visibility.Visible && item.Text == notice);
                    }
                }
                finally
                {
                    child.Close();
                    parent.Close();
                }
                foreach (string name in SpeechTemplateNames)
                {
                    var template = name == "Conversation" ? RoutinePreset.Conversation : RoutinePreset.Speaking;
                    var review = new PresetReviewWindow(new(1, template), language["Routine_Template" + name], language, [], [], 8, starter: name);
                    try
                    {
                        Layout(review, 412, review.Height);
                        WpfVisualAssertions.NoBindingErrors((FrameworkElement)review.Content);
                        Capture((FrameworkElement)review.Content, $"speech-{name}-{theme}-{locale}.png", "AUDIOPILOT_SPEECH_SHOTS");
                    }
                    finally { review.Close(); }
                }
            }
            return Task.CompletedTask;
        }));

    private static void CaptureSpeech(Window window, int width, int height, string fileName)
    {
        const string variable = "AUDIOPILOT_SPEECH_SHOTS";
        if (Environment.GetEnvironmentVariable(variable) is not { Length: > 0 }) return;
        Layout(window, width, height);
        Capture((FrameworkElement)window.Content, fileName, variable);
    }

    private static void FinishSpeaking(SpeechCalibration check, float score)
    {
        for (int ms = 0; ms < 15_000 && check.Stage == CalibrationStage.Speaking; ms += 32)
            check.Observe(score);
        Assert.Equal(CalibrationStage.Complete, check.Stage);
    }

    private static void VerifyCalibration(RoutineTriggerEditorWindow child, RoutineTriggerDraftViewModel draft,
        LocalizationService language, AppTheme theme, string locale, bool conversation)
    {
        var panel = child.TriggerEditorPanel;
        var check = new SpeechCalibration();
        var lease = new SpeechTestLease(conversation);
        var initial = draft.CaptureSpeech()!;
        Assert.True(panel.SpeechCalibrateButton.IsEnabled);
        Assert.Equal(Visibility.Visible, panel.SpeechCalibrateButton.Visibility);
        panel.StartSpeechPreview(lease.Start, check);
        Assert.Equal(language["Routine_CalibrateQuiet"], panel.CalibrationMessage.Text);
        void Report()
        {
            lease.Report(new(null, false, Input: new("Headset", -24, false), Stage: check.Stage, Progress: check.Reading.Percent));
            child.Dispatcher.Invoke(static () => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            Layout(child, 360, 430);
            AssertSpeechHint(child, panel.CalibrationMessage);
            AssertTriggerLayout(child);
        }
        for (int i = 0; i < 165; i++) check.Observe(0);
        Report();
        Assert.Equal(CalibrationStage.Speaking, check.Stage);
        Assert.Equal(language["Routine_CalibrateSpeak"], panel.CalibrationMessage.Text);
        Assert.Equal(Visibility.Visible, panel.CalibrationProgress.Visibility);
        Assert.Equal(40, panel.CalibrationProgress.Value);
        Assert.Equal(FlowDirection.LeftToRight, panel.SpeechInputDb.FlowDirection);
        Assert.Equal(FlowDirection.LeftToRight, panel.SignalReading.FlowDirection);
        if (!conversation)
            CaptureSpeech(child, 535, locale == "en" ? 770 : 875, $"mic-speaking-{theme}-{locale}.png");
        FinishSpeaking(check, conversation ? .6f : .4f);
        Report();
        Assert.Equal(Visibility.Collapsed, panel.CalibrationProgress.Visibility);
        Assert.Equal(1, lease.DisposeCount);
        Assert.Equal(initial, draft.CaptureSpeech());
        Assert.Equal(Visibility.Visible, panel.CalibrationApply.Visibility);
        Assert.Contains(language[conversation ? "Routine_SpeechBalanced" : "Routine_SpeechSensitive"], panel.CalibrationMessage.Text);
        if (!conversation)
            CaptureSpeech(child, 535, locale == "en" ? 770 : 875, $"mic-check-{theme}-{locale}.png");
        panel.CalibrationApply.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
        Assert.Equal(Visibility.Collapsed, panel.CalibrationApply.Visibility);
        if (conversation)
        {
            Assert.Equal(initial with { MicrophoneSensitivity = SpeechSensitivity.Balanced }, draft.CaptureSpeech());
            draft.SpeechMicrophoneSensitivityIndex = (int)SpeechSensitivity.Strict + 1;
        }
        else
        {
            Assert.Equal(initial with { Sensitivity = SpeechSensitivity.Sensitive }, draft.CaptureSpeech());
            draft.SpeechSensitivityIndex = (int)initial.Sensitivity;
        }
        Assert.Equal(initial, draft.CaptureSpeech());
    }

    private static void CheckSpeechConversation(RoutineTriggerEditorWindow child, RoutineTriggerDraftViewModel draft,
        LocalizationService language, AppTheme theme, string locale)
    {
        var panel = child.TriggerEditorPanel;
        Assert.False(panel.SpeechMicTuning.IsExpanded);
        Assert.False(panel.SpeechRequireCapture.IsChecked);
        draft.IsMicrophoneTuningExpanded = true;
        draft.RequireAppCapture = true;
        Layout(child, 360, 430);
        Assert.True(panel.SpeechMicTuning.IsExpanded);
        Assert.True(panel.SpeechRequireCapture.IsChecked);
        Assert.Equal(0, panel.SpeechMicSensitivityBox.SelectedIndex);
        Assert.Empty(panel.SpeechMicMinimumBox.Text);
        AssertTriggerLayout(child);
        panel.SpeechMicSensitivityBox.SelectedIndex = 3;
        panel.SpeechMicMinimumBox.Text = "160";
        Layout(child, 360, 430);
        AssertTriggerLayout(child);
        Assert.Equal(SpeechSensitivity.Strict, draft.CaptureSpeech()?.MicrophoneSensitivity);
        Assert.Equal(160, draft.CaptureSpeech()?.MicrophoneMinimumActiveMilliseconds);
        if (!SpeechAnalysis.IsAvailable || !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348)) return;
        panel.AttachSpeechPreview();
        try
        {
            panel.SpeechConsent.IsChecked = true;
            panel.SpeechConsent.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            VerifyCalibration(child, draft, language, theme, locale, conversation: true);
            var waiting = new SpeechTestLease(conversation: true);
            panel.StartSpeechPreview(waiting.Start, new SpeechCalibration());
            waiting.Report(new(null, null, WaitingForCapture: true));
            Layout(child, 360, 430);
            Assert.Equal(1, waiting.DisposeCount);
            Assert.Equal(Visibility.Collapsed, panel.CalibrationProgress.Visibility);
            AssertSpeechHint(child, panel.CalibrationMessage);
            Assert.Equal(language["Routine_CalibrateApp"], panel.CalibrationMessage.Text);
            Assert.Equal(Visibility.Visible, panel.CalibrationMessage.Visibility);
            var preview = new SpeechTestLease(conversation: true);
            panel.StartSpeechPreview(preview.Start);
            preview.Report(new(null, null, WaitingForCapture: true));
            Layout(child, 360, 430);
            Assert.Equal(0, preview.DisposeCount);
            Assert.Equal(language["Routine_SpeechWaitCapture"], panel.SpeechReading.Text);
            Assert.Equal(Visibility.Collapsed, panel.SpeechConversationReadings.Visibility);
            CaptureSpeech(child, 510, 1180, $"speech-paused-{theme}-{locale}.png");
            preview.Report(new(true, false, Input: new("Microphone (USB Audio Interface for Studio Headphones)", -47, true)));
            child.Dispatcher.Invoke(static () => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            Layout(child, 360, 430);
            AssertTriggerLayout(child);
            Assert.Equal(Visibility.Visible, panel.SpeechConversationReadings.Visibility);
            Assert.Equal(Visibility.Collapsed, panel.SpeechReading.Visibility);
            Assert.Equal(language["Routine_SpeechDetected"], panel.SpeechAppReading.Text);
            Assert.Equal(language["Routine_SpeechWaiting"], panel.SpeechMicReading.Text);
            AssertSpeechHint(child, panel.SpeechInputName);
            AssertSpeechHint(child, panel.SpeechInputHint);
            Assert.Equal(language["Routine_SpeechQuiet"], panel.SpeechInputHint.Text);
            preview.Report(new(true, false, Input: new("Microphone (USB Audio)", -48, true)));
            Assert.InRange(panel.SpeechConversationReadings.ActualWidth, 1, panel.ActualWidth);
            Layout(child, 510, 1320);
            Assert.Equal("Microphone (USB Audio)", panel.SpeechInputName.Text);
            WpfVisualAssertions.NoBindingErrors((FrameworkElement)child.Content);
            Capture((FrameworkElement)child.Content, $"speech-combined-{theme}-{locale}.png", "AUDIOPILOT_SPEECH_SHOTS");
            preview.Report(new(null, null, WaitingForCapture: true));
            Layout(child, 360, 430);
            Assert.Equal(Visibility.Collapsed, panel.SpeechInputPanel.Visibility);
            Assert.Empty(panel.SpeechInputName.Text);
            preview.Report(new(null, true));
            Layout(child, 360, 430);
            Assert.Equal(language["Routine_SpeechNoSource"], panel.SpeechAppReading.Text);
            Assert.Equal(language["Routine_SpeechDetected"], panel.SpeechMicReading.Text);
            preview.Report(new(null, false, ShowSourceHints: true));
            Layout(child, 360, 430);
            Assert.Equal(language["Routine_SpeechCheckApp"], panel.SpeechAppReading.Text);
            Assert.Equal(language["Routine_SpeechWaiting"], panel.SpeechMicReading.Text);
            AssertTriggerLayout(child);
            panel.StopSpeechPreview(expired: true);
            Assert.Equal(language["Routine_SpeechCheckApp"], panel.SpeechReading.Text);
            Assert.Equal(Visibility.Collapsed, panel.SpeechConversationReadings.Visibility);
            Assert.Equal(1, preview.DisposeCount);
            var missing = new SpeechTestLease(conversation: true);
            panel.StartSpeechPreview(missing.Start);
            missing.Report(new(null, null, ShowSourceHints: true));
            child.Dispatcher.Invoke(static () => { }, System.Windows.Threading.DispatcherPriority.ContextIdle);
            Layout(child, 360, 430);
            panel.StopSpeechPreview(expired: true);
            AssertSpeechHint(child, panel.SpeechAppReading);
            AssertSpeechHint(child, panel.SpeechMicReading);
            Assert.Equal(language["Routine_SpeechCheckMic"], panel.SpeechMicReading.Text);
            CaptureSpeech(child, 510, 1240, $"speech-missing-{theme}-{locale}.png");
            var active = new SpeechTestLease(conversation: true);
            panel.StartSpeechPreview(active.Start);
            Assert.Equal(Visibility.Collapsed, panel.SpeechConversationReadings.Visibility);
            draft.RequireAppCapture = false;
            Assert.Equal(1, active.DisposeCount);
            Assert.False(panel.SpeechConsent.IsChecked);
            Assert.False(panel.SpeechTestButton.IsEnabled);
            panel.SpeechRevokeButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
            Assert.Equal(Visibility.Collapsed, panel.SpeechRevokeButton.Visibility);
            Assert.False(SpeechAnalysis.IsAnalyzing);
        }
        finally
        {
            panel.RaiseEvent(new RoutedEventArgs(FrameworkElement.UnloadedEvent));
            SpeechAnalysis.StopAll();
        }
    }

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task SignalThresholdsAndReturnFadeFitAndSaveWithTheRoutine(AppTheme theme) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(theme, () =>
        {
            foreach (LanguageOption option in LocalizationService.Languages)
            {
                string locale = option.Code;
                if (locale == "System") continue;
                var language = new LocalizationService(locale);
                using var model = new RoutineEditorViewModel([], [], suggestedName: "Studio", preloadNetworks: false);
                var parent = new RoutineEditorWindow(model, localization: language,
                    reviewPreset: static (_, _) => Task.FromResult<AudioRoutine?>(null));
                parent.NewTriggerButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                var draft = model.ActiveTriggerDraft!;
                draft.SelectedTriggerMode = "Application";
                draft.SelectedApplicationTriggerMode = "While application plays audio";
                draft.TriggerAppPath = @"C:\Apps\Voice.exe";
                draft.DetectionIndex = 1;
                draft.SignalThreshold = -32;
                draft.SignalCooldown = "1200";
                var child = new RoutineTriggerEditorWindow(model, (_, _, _) => { }, (_, _, _) => Task.CompletedTask);
                LocalizationContext.SetService(child, language);
                try
                {
                    Layout(child, 360, 430);
                    AssertTriggerLayout(child);
                    Layout(child, 510, 730);
                    var panel = child.TriggerEditorPanel;
                    Assert.True(panel.SignalThresholdSlider.ActualWidth > 0);
                    panel.DisplayPreview(new(-26, SignalStage.Active, 1));
                    Layout(child, 510, 730);
                    AssertTriggerLayout(child);
                    WpfVisualAssertions.NoBindingErrors((FrameworkElement)child.Content);
                    Capture((FrameworkElement)child.Content, $"signal-{theme}-{locale}.png", "AUDIOPILOT_FEATURE_SHOTS");
                    Assert.Equal(language["Routine_LevelActive"], panel.SignalStageLabel.Text);
                    Assert.False(panel.SignalTimingOptions.IsExpanded);
                    panel.SignalTimingOptions.IsExpanded = true;
                    Assert.False(panel.SignalReleaseOptions.IsExpanded);
                    Assert.Equal(-35, draft.SignalReleaseThreshold);
                    panel.SignalReleaseOptions.IsExpanded = true;
                    panel.AutomaticReleaseBox.IsChecked = false;
                    panel.SignalReleaseSlider.Value = -40;
                    draft.SignalThreshold = -50;
                    Assert.Equal(-51, draft.SignalReleaseThreshold);
                    panel.AutomaticReleaseBox.IsChecked = true;
                    Assert.Null(draft.CaptureSignal()?.ReleaseThresholdDb);
                    draft.SignalThreshold = -32;
                    Assert.Equal(-35, draft.SignalReleaseThreshold);
                    panel.AutomaticReleaseBox.IsChecked = false;
                    panel.SignalReleaseSlider.Value = -44;
                    Assert.Equal(-44, draft.CaptureSignal()?.ReleaseThresholdDb);
                    panel.DisplayPreview(new(-47, SignalStage.Release, .6));
                    Layout(child, 360, 430);
                    AssertTriggerLayout(child);
                    Layout(child, 510, 820);
                    AssertTriggerLayout(child);
                    Assert.Equal(language["Routine_LevelRelease"], panel.SignalStageLabel.Text);
                    Assert.Equal(.6, panel.SignalStageProgress.Value);
                    WpfVisualAssertions.NoBindingErrors((FrameworkElement)child.Content);
                    Capture((FrameworkElement)child.Content, $"release-{theme}-{locale}.png", "AUDIOPILOT_FEATURE_SHOTS");
                    panel.DisplayPreview(new(-26, SignalStage.Attack, .45));
                    Layout(child, 510, 820);
                    Assert.Equal(language["Routine_LevelAttack"], panel.SignalStageLabel.Text);
                    Capture((FrameworkElement)child.Content, $"attack-{theme}-{locale}.png", "AUDIOPILOT_FEATURE_SHOTS");
                    var inline = Assert.IsType<AudioPilot.Controls.RoutineTriggerEditorPanel>(parent.InlineTriggerEditorCard.Child);
                    var viewer = parent.RoutineEditorScrollViewer;
                    draft.IsSignalTimingExpanded = false;
                    draft.SignalQuiet = "99";
                    inline.ConfirmTriggerButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.NotNull(draft.TriggerEditorErrorText);
                    Assert.True(inline.SignalTimingOptions.IsExpanded);
                    foreach (int width in InlineTriggerWidths)
                    {
                        parent.UpdateResponsiveLayout(width);
                        Layout(parent, width, 720);
                        // Manual shortcuts follow the automatic trigger card. Keep the
                        // validation message and the editor buttons in the screenshot.
                        var confirm = inline.ConfirmTriggerButton;
                        var content = (FrameworkElement)viewer.Content;
                        double bottom = confirm.TranslatePoint(new Point(0, confirm.ActualHeight), content).Y;
                        viewer.ScrollToVerticalOffset(Math.Max(0, bottom + 12 - viewer.ViewportHeight));
                        inline.DisplayPreview(new(-26, SignalStage.Invalid, 0));
                        Layout(parent, width, 720);
                        Assert.True(inline.TriggerValidationMessage.TranslatePoint(new Point(), viewer).Y >= 0);
                        Assert.True(confirm.TranslatePoint(new Point(0, confirm.ActualHeight), viewer).Y <= viewer.ActualHeight + 1);
                        Capture((FrameworkElement)parent.Content, $"inline-{width}-{theme}-{locale}.png", "AUDIOPILOT_FEATURE_SHOTS");
                        WpfVisualAssertions.NoBindingErrors(inline);
                        AssertFieldsWithin((FrameworkElement)viewer.Content, viewer);
                        Assert.True(inline.SignalThresholdSlider.ActualWidth > 0);
                        Assert.True(inline.CancelTriggerButton.TranslatePoint(new Point(inline.CancelTriggerButton.ActualWidth, 0), inline).X <= inline.ActualWidth + 1);
                    }
                    draft.SignalQuiet = "750";
                    inline.ConfirmTriggerButton.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                    Assert.False(model.IsEditingAutomaticTrigger);
                    model.SelectedSection = RoutineEditorSection.Actions;
                    model.RestorePreviousAudioOnDeactivate = true;
                    model.IsAppAudioRulesExpanded = true;
                    parent.AppAudioRulesExpander.IsExpanded = true;
                    model.NewAppAudioRulePath = @"C:\Apps\Music.exe";
                    model.NewAppAudioRuleVolumeText = "60";
                    model.NewAppAudioRuleDuck = true;
                    model.NewAppAudioRuleFade = "150";
                    model.NewAppAudioRuleReturnFade = "500";
                    parent.UpdateResponsiveLayout(864);
                    Layout(parent, 864, 681);
                    parent.RoutineEditorScrollViewer.ScrollToBottom();
                    Layout(parent, 864, 681);
                    Assert.True(parent.NewAppAudioRuleReturnFadeBox.ActualWidth > 0);
                    Capture((FrameworkElement)parent.Content, $"fade-{theme}-{locale}.png", "AUDIOPILOT_FEATURE_SHOTS");
                    parent.UpdateResponsiveLayout(440);
                    Layout(parent, 440, 660);
                    AssertFieldsWithin((FrameworkElement)parent.RoutineEditorScrollViewer.Content, parent.RoutineEditorScrollViewer);
                    WpfVisualAssertions.NoBindingErrors((FrameworkElement)parent.Content);
                    Assert.True(model.AddAppAudioRule());
                    var routine = model.BuildRoutine();
                    Assert.Equal(1200, Assert.Single(routine.Triggers).PlaybackSignal?.CooldownMilliseconds);
                    Assert.Equal(-44, Assert.Single(routine.Triggers).PlaybackSignal?.ReleaseThresholdDb);
                    var preset = new PresetReviewWindow(new(1, RoutinePreset.From(routine)), "Studio", language, [], [], 8);
                    try
                    {
                        Layout(preset, 376, 455);
                        var labels = preset.Fields.Children.OfType<TextBlock>().Select(label => label.Text).ToArray();
                        Assert.Contains(labels, value => value.Contains("≥ -32 / < -44 dBFS", StringComparison.Ordinal));
                        Assert.Contains(labels, value => value.Contains("150 → 500 ms", StringComparison.Ordinal));
                        WpfVisualAssertions.NoBindingErrors((FrameworkElement)preset.Content);
                        Capture((FrameworkElement)preset.Content, $"preset-{theme}-{locale}.png", "AUDIOPILOT_FEATURE_SHOTS");
                    }
                    finally { preset.Close(); }
                }
                finally
                {
                    child.Close();
                    parent.Close();
                }
            }
            return Task.CompletedTask;
        }));

    private static readonly int[] VolumeEditorWidths = [880, 440];

    [Theory]
    [InlineData(AppTheme.Dark, "en")]
    [InlineData(AppTheme.Dark, "es")]
    [InlineData(AppTheme.Light, "en")]
    [InlineData(AppTheme.Light, "es")]
    [InlineData(AppTheme.Dark, "fr")]
    [InlineData(AppTheme.Light, "fr")]
    public Task RoutineAndPresetSurfacesFitThemeAndLanguage(AppTheme theme, string locale) =>
        SharedStaDispatcherHost.RunAsync(() => WithResources(theme, () =>
        {
            var language = new LocalizationService(locale);
            void Render(Window window, string surface, int width, int height)
            {
                Layout(window, width, height);
                var content = (FrameworkElement)window.Content;
                WpfVisualAssertions.NoBindingErrors(content);
                Capture(content, $"{surface}-{theme}-{locale}-{width}.png");
            }

            var routine = RoutinePreset.Call.Create("Podcast", slot => slot.Index == 1 ? @"C:\Programs\Recorder.exe" : @"C:\Programs\Music.exe",
                _ => throw new InvalidOperationException());
            using var model = new RoutineEditorViewModel([], [], routine, preloadNetworks: false);
            var editor = new RoutineEditorWindow(model, localization: language);
            try
            {
                model.NewAppAudioRulePath = @"C:\Programs\Browser.exe";
                model.NewAppAudioRuleVolumeText = "50";
                model.NewAppAudioRuleDuck = true;
                model.NewAppAudioRuleFade = "250";
                foreach (int width in VolumeEditorWidths)
                {
                    editor.UpdateResponsiveLayout(width);
                    Layout(editor, width, 760);
                    Assert.True(editor.AppAudioRulesExpander.IsExpanded);
                    editor.RoutineEditorScrollViewer.ScrollToBottom();
                    Render(editor, "volume", width, 760);
                    Assert.True(editor.NewAppAudioRuleFadeBox.ActualWidth > 0);
                }

                model.SelectedSection = RoutineEditorSection.Triggers;
                int clientWidth = (int)editor.MinWidth - 16;
                editor.UpdateResponsiveLayout(clientWidth);
                Layout(editor, clientWidth, (int)editor.MinHeight - 44);
                var tray = Assert.Single(WpfVisualTree.Descendants(editor.TriggersSectionPanel).OfType<CheckBox>(),
                    box => System.Windows.Automation.AutomationProperties.GetName(box) == language["Ui_ShowThisRoutineInTheTrayMenu"]);
                var label = Assert.IsType<TextBlock>(tray.Content);
                Assert.Equal(language["Ui_ShowThisRoutineInTheTrayMenu"], label.Text);
                Assert.True(label.ActualWidth > 0);
                if (System.Windows.Controls.Primitives.LayoutInformation.GetLayoutClip(label) is { } clip)
                {
                    // Fractional scaling can round the content and its presenter to adjacent pixels.
                    Rect visible = clip.Bounds;
                    visible.Inflate(1, 1);
                    Assert.True(visible.Contains(new Rect(label.RenderSize)), locale);
                }
            }
            finally { editor.Close(); }

            using var triggers = new RoutineEditorViewModel([], [], preloadNetworks: false);
            triggers.AddAutomaticTrigger();
            var draft = triggers.ActiveTriggerDraft!;
            draft.SelectedTriggerMode = "Application";
            draft.TriggerAppPath = @"C:\Programs\Recorder.exe";
            var trigger = new RoutineTriggerEditorWindow(triggers, (_, _, _) => { }, (_, _, _) => Task.CompletedTask);
            LocalizationContext.SetService(trigger, language);
            try
            {
                foreach (var mode in new[] { ApplicationTriggerMode.PlaybackActive, ApplicationTriggerMode.CaptureActive })
                {
                    draft.SelectedApplicationTriggerMode = RoutineTriggerDraftViewModel.ApplicationTriggerModeOptions[(int)mode];
                    Render(trigger, mode.ToString(), 360, 360);
                    AssertTriggerLayout(trigger);
                    Render(trigger, mode.ToString(), 480, 480);
                    AssertTriggerLayout(trigger);
                }
            }
            finally { trigger.Close(); }

            var midi = SharedPreset.FromMidi([
                new MidiVolumeMapping { Control = "Midi:Ch2:CC7", SoftTakeover = true, FeedbackPort = "Fader", MuteNote = 42 },
                new MidiVolumeMapping { Control = "Midi:Ch2:CC8", TargetKind = MidiVolumeTargetKind.Application, Mode = MidiVolumeControlMode.RelativeBinaryOffset },
            ]);
            var output = new CycleDevice { Name = "Headphones (Studio USB audio interface)", Id = "out" };
            var input = new CycleDevice { Name = "Microphone (Studio USB audio interface)", Id = "in" };
            foreach (var (surface, preset) in new (string, SharedPreset)[]
            {
                ("Call", new(1, RoutinePreset.Call)), ("Headset", new(1, RoutinePreset.Headset)),
                ("RoutineImport", new(1, RoutinePreset.Call)), ("MidiImport", midi),
            })
            {
                string? starter = surface is "Call" or "Headset" ? surface : null;
                var window = new PresetReviewWindow(preset, "Podcast", language, [output], [input], 8, starter);
                try
                {
                    foreach (var picker in window.Fields.Children.OfType<ComboBox>()) picker.SelectedIndex = 0;
                    Render(window, surface, (int)window.Width, (int)window.Height);
                    Render(window, surface, 392, 360);
                    Assert.True(window.Approve.ActualWidth >= 100);
                    if (preset.Midi != null)
                    {
                        var rows = WpfVisualTree.Descendants(window.Fields).OfType<CheckBox>().ToArray();
                        var fields = WpfVisualTree.Descendants(window.Fields).OfType<TextBox>().ToArray();
                        Assert.Equal(2, rows.Length);
                        Assert.Equal(2, fields.Length);
                        rows[0].IsChecked = false;
                        Assert.False(fields[0].IsEnabled);
                        Assert.True(fields[1].IsEnabled);
                        rows[1].IsChecked = false;
                        window.Approve.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.Equal(language.FormatKey("Preset_Selection", 8), window.Error.Text);
                        Assert.Empty(window.Mappings);
                    }
                }
                finally { window.Close(); }
            }
            return Task.CompletedTask;
        }));
}
