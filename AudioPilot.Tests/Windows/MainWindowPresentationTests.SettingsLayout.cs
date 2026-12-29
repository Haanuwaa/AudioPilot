using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AudioPilot.Behaviors;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using AudioPilot.ViewModels;
using AudioPilot.Views;
using Microsoft.Xaml.Behaviors;

namespace AudioPilot.Tests;

public sealed partial class MainWindowPresentationTests
{
    private static readonly string[] DirectionSwitchSequence = ["ar", "ko", "it", "ar", "tr", "pl", "zh-Hant", "ar", "th", "uk", "id", "ar", "hi", "en"];

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task LanguageSwitchMirrorsOpenSettingsAndPreservesNumericDraft(AppTheme theme) =>
        WithWindow(theme, async (window, model) =>
        {
            model.SettingsOverlayDurationSecondsDraft = "٢٫٥";
            var tabs = (TabControl)window.FindName("DeviceTabControl");
            tabs.SelectedIndex = 3;
            foreach (string code in DirectionSwitchSequence)
            {
                model.SettingsLanguageDraft = code;
                await Layout(window, 484, 480);
                var expected = code == "ar" ? FlowDirection.RightToLeft : FlowDirection.LeftToRight;
                Assert.Equal(expected, window.FlowDirection);
                Assert.Equal(expected, tabs.FlowDirection);
                var language = Assert.Single(WpfVisualTree.Descendants((FrameworkElement)tabs.SelectedContent)
                    .OfType<ComboBox>(), box => box.Name == "LanguageSelector");
                Assert.Equal(expected, language.FlowDirection);
                Assert.Equal("٢٫٥", model.SettingsOverlayDurationSecondsDraft);
            }
        });

    [Theory]
    [InlineData("1. Speakers (USB Audio)", FlowDirection.LeftToRight)]
    [InlineData("2. سماعات (USB)", FlowDirection.RightToLeft)]
    [InlineData("Studio (المكتب)", FlowDirection.LeftToRight)]
    public void DeviceNamesUseTheirOwnReadingOrder(string label, FlowDirection expected)
    {
        var direction = AudioPilot.Localization.NameDirectionExtension.GetBidiDirection(label) ?? FlowDirection.LeftToRight;
        Assert.Equal(expected, direction);
    }

    private static readonly double[] SettingsLayoutWidths = [414d, 484d, 704d];
    private static readonly string[] BehaviorCheckboxOrder = [nameof(AppViewModel.SettingsAutoSaveEnabledDraft), nameof(AppViewModel.SettingsPlayAppSoundsDraft), nameof(AppViewModel.SettingsAutoScrollToMixerOnRestoreDraft)];

    [Theory]
    [InlineData(Key.Tab)]
    [InlineData(Key.End)]
    public Task EarlySettingsNavigationCanReachEverySection(Key key) => WithWindow(AppTheme.Dark, async (window, model) =>
    {
        TestWindowFactory.ShowWindowForLayoutTest(window);
        var tabs = (TabControl)window.FindName("DeviceTabControl");
        tabs.SelectedIndex = 3;
        window.UpdateLayout();
        var page = Assert.IsType<SettingsPage>(tabs.SelectedContent);
        Assert.Single(page.Children.OfType<SettingsGeneralPanel>());
        Assert.Empty(page.Children.OfType<SettingsRoutinesPanel>());
        Assert.Empty(page.Children.OfType<SettingsSystemPanel>());
        var selector = Assert.Single(WpfVisualTree.Descendants(page).OfType<ComboBox>(), box => box.Name == "LanguageSelector");
        selector.RaiseEvent(new KeyEventArgs(Keyboard.PrimaryDevice, PresentationSource.FromVisual(window)!, 0, key)
        {
            RoutedEvent = Keyboard.PreviewKeyDownEvent
        });
        Assert.Single(page.Children.OfType<SettingsSystemPanel>());
        await window.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ApplicationIdle);
        int devices = page.Children.IndexOf(Assert.Single(page.Children.OfType<SettingsDeviceSwitchingPanel>()));
        int routines = page.Children.IndexOf(Assert.Single(page.Children.OfType<SettingsRoutinesPanel>()));
        int shortcuts = page.Children.IndexOf(Assert.Single(page.Children.OfType<SettingsShortcutsPanel>()));
        Assert.True(devices < routines && routines < shortcuts);
        Assert.Single(page.Children.OfType<SettingsSystemPanel>());
        Assert.True(page.IsAncestorOf(selector));
        Assert.Equal(TabSaveState.None, model.SettingsTabSaveState);
    });

    [Fact]
    public Task SettingsSearchUsesCurrentLanguageBetweenPreparationAndAttachment() => WithWindow(AppTheme.Dark, async (window, model) =>
    {
        model.SettingsLanguageDraft = "en";
        string initialLabel = model.Localization["Settings_LogLabel"];
        TestWindowFactory.ShowWindowForLayoutTest(window);
        var tabs = (TabControl)window.FindName("DeviceTabControl");
        tabs.SelectedIndex = 3;
        window.UpdateLayout();
        var page = Assert.IsType<SettingsPage>(tabs.SelectedContent);
        // Queue behind preparation, ahead of the attachment it schedules.
        await window.Dispatcher.InvokeAsync(() =>
        {
            Assert.False(page.IsComplete);
            model.SettingsLanguageDraft = "es";
            window.ReviewDiagnosticSetting(new(3, "Log level"));
        }, DispatcherPriority.Background);
        await window.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ApplicationIdle);

        string label = model.Localization["Settings_LogLabel"];
        Assert.NotEqual(initialLabel, label);
        var language = Assert.Single(WpfVisualTree.Descendants(page).OfType<ComboBox>(), box => box.Name == "LanguageSelector");
        WpfVisualAssertions.SelectedOptionName(language, model.Localization["Language_Spanish"]);
        Assert.Equal(label.TrimEnd(':'), ((TextBox)window.FindName("SettingsSearchBox")).Text);
        Assert.True(((Button)window.FindName("NextSettingButton")).IsEnabled);
        var system = Assert.Single(page.Children.OfType<SettingsSystemPanel>());
        Assert.Contains(WpfVisualTree.Descendants(system).OfType<Label>(), item => Equals(item.Content, label));
        Assert.Equal(TabSaveState.Unsaved, model.SettingsTabSaveState);
    });

    [Fact]
    public Task UpdatesShortcutRevealsTheDeferredCheckButtonOnFirstVisit() => WithWindow(AppTheme.Dark, async (window, _) =>
    {
        TestWindowFactory.ShowWindowForLayoutTest(window);
        window.NavigateTo(AudioPilot.Services.UI.MainWindowOpenTarget.SettingsUpdates);
        await window.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ApplicationIdle);
        var viewer = (ScrollViewer)window.FindName("MainContentScrollViewer");
        var button = Assert.Single(WpfVisualTree.Descendants(viewer).OfType<Button>(), item => item.Name == "CheckNowButton");
        Assert.True(viewer.VerticalOffset > 0);
        AssertVisible(button, viewer);
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task InterruptedSettingsLoadPreservesDraftsAndRestoresBottomAfterTrim(bool afterPreparation) => WithWindow(AppTheme.Light, async (window, model) =>
    {
        TestWindowFactory.ShowWindowForLayoutTest(window);
        var tabs = (TabControl)window.FindName("DeviceTabControl");
        var viewer = (ScrollViewer)window.FindName("MainContentScrollViewer");
        tabs.SelectedIndex = 3;
        window.UpdateLayout();
        var first = Assert.IsType<SettingsPage>(tabs.SelectedContent);
        model.SettingsPlayPauseHotkeyDraft = "Ctrl+Alt+P";
        var shortcut = model.SettingsPlayPauseHotkeyDraftCapture;
        if (afterPreparation)
            await window.Dispatcher.InvokeAsync(() => { tabs.SelectedIndex = 0; }, DispatcherPriority.Background);
        else
            tabs.SelectedIndex = 0;
        await Settle();
        Assert.Empty(first.Children.OfType<SettingsSystemPanel>());
        tabs.SelectedIndex = 3;
        await Settle();
        Assert.Same(first, tabs.SelectedContent);
        Assert.Single(first.Children.OfType<SettingsSystemPanel>());
        viewer.ScrollToBottom();
        await Settle();
        Assert.True(viewer.VerticalOffset > 0);
        tabs.SelectedIndex = 0;
        await Settle();
        window.TrimHiddenSettingsTab();
        tabs.SelectedIndex = 3;
        await Settle();
        Assert.NotSame(first, tabs.SelectedContent);
        Assert.InRange(Math.Abs(viewer.VerticalOffset - viewer.ScrollableHeight), 0, 1);
        Assert.Same(shortcut, model.SettingsPlayPauseHotkeyDraftCapture);
        Assert.Equal("Ctrl+Alt+P", model.SettingsPlayPauseHotkeyDraft.Replace(" ", string.Empty, StringComparison.Ordinal));
        Assert.Equal(TabSaveState.Unsaved, model.SettingsTabSaveState);

        async Task Settle()
        {
            window.UpdateLayout();
            await window.Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ApplicationIdle);
        }
    });

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task DetectedInputsAppendRulesWithoutReplacingManualFilters(AppTheme theme) => WithWindow(theme, async (window, model) =>
    {
        model.SettingsMidiPortFilterExpanded = true;
        await Layout(window, 414, 600);
        var editor = model.SettingsEditor;
        var root = (FrameworkElement)window.Content;
        var picker = Assert.Single(WpfVisualTree.Descendants(root).OfType<ComboBox>(), box => box.Name == "DetectedMidiInput");
        Assert.False(editor.HasDetectedMidiInputs);
        editor.SettingsMidiIncludedPortsDraft = "Unplugged";
        editor.SettingsMidiExcludedPortsDraft = "Bus";
        editor.ApplyDetectedMidiPorts(new([" Keys ", "keys", "Bus 2", "Pads", "Port, A"]), new(["Output"]));
        await Layout(window, 414, 600);
        Assert.Equal(4, picker.Items.Count);
        Assert.Equal("Keys", picker.SelectedItem);
        Assert.True(editor.CanIncludeMidiInput);
        editor.AddMidiInputRule(false);
        editor.AddMidiInputRule(false);
        Assert.Equal("Unplugged, Keys", editor.SettingsMidiIncludedPortsDraft);
        picker.SelectedItem = "Bus 2";
        Assert.False(editor.CanIncludeMidiInput);
        picker.SelectedItem = "Port, A";
        Assert.False(editor.CanIgnoreMidiInput);
        picker.SelectedItem = "Pads";
        editor.AddMidiInputRule(true);
        Assert.Equal("Bus, Pads", editor.SettingsMidiExcludedPortsDraft);
        editor.ApplyDetectedMidiPorts(new(["New", "Pads"]), default);
        Assert.Equal("Pads", picker.SelectedItem);
        Assert.False(editor.CanIncludeMidiInput);
        var items = picker.ItemsSource;
        editor.ApplyDetectedMidiPorts(new(["New", "Pads"]), default);
        Assert.Same(items, picker.ItemsSource);
        editor.ApplyDetectedMidiPorts(new(["New"]), default);
        Assert.True(editor.HasDetectedMidiInputs);
        Assert.Null(picker.SelectedItem);
        Assert.False(editor.CanIncludeMidiInput);
        Assert.False(editor.CanIgnoreMidiInput);
        editor.AddMidiInputRule(true);
        Assert.Equal("Bus, Pads", editor.SettingsMidiExcludedPortsDraft);
        picker.SelectedItem = "New";
        Assert.True(editor.CanIncludeMidiInput);
        editor.ApplyDetectedMidiPorts(new([], "unavailable"), default);
        Assert.False(editor.HasDetectedMidiInputs);
        Assert.Null(editor.SelectedMidiInput);
        editor.ApplyDetectedMidiPorts(new(["Other"]), default);
        await Layout(window, 414, 600);
        Assert.Null(picker.SelectedItem);
        Assert.False(editor.CanIncludeMidiInput);
        editor.AddMidiInputRule(false);
        Assert.Equal("Unplugged, Keys", editor.SettingsMidiIncludedPortsDraft);
        WpfVisualAssertions.NoBindingErrors(root);
    }, initialTab: 3);

    [Theory]
    [InlineData("Pacific Standard Time", "(UTC-08:00) Pacific Time", "pacific standard")]
    [InlineData("Argentina Standard Time", "(UTC-03:00) Buenos Aires", "aires")]
    [InlineData("E. South America Standard Time", "(UTC-03:00) Brasília", "brasilia")]
    [InlineData("Tokyo Standard Time", "(UTC+09:00) 東京", "+09:00")]
    public void TimeZoneSearchFindsDisplayNamesOffsetsAndWindowsIds(string id, string label, string query)
    {
        var zone = new ScheduleTimeZoneOption(id, label);
        Assert.True(AudioPilot.Controls.TimeZoneComboBox.Matches(zone, label, query));
        Assert.False(AudioPilot.Controls.TimeZoneComboBox.Matches(zone, label, "unrelated"));
    }

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task StreamDeckSeekStepsCanBeEditedWithoutAssigningADesktopShortcut(AppTheme theme) => WithWindow(theme, async (window, model) =>
    {
        model.SettingsSeekControlsExpanded = true;
        await Layout(window, 414, 600);
        var root = (FrameworkElement)window.Content;
        var toggle = Assert.Single(WpfVisualTree.Descendants(root).OfType<ToggleButton>(), button => button.Name == "ShowSeekSteps");
        var picker = Assert.Single(WpfVisualTree.Descendants(root).OfType<AudioPilot.Controls.SeekStepPicker>());
        Assert.Equal(Visibility.Visible, toggle.Visibility);
        Assert.Equal(Visibility.Collapsed, picker.Visibility);
        toggle.IsChecked = true;
        await Layout(window, 414, 600);
        Assert.Equal(Visibility.Visible, picker.Visibility);
        var button = Assert.Single(picker.Choices.Children.OfType<ToggleButton>(), item => Equals(item.Tag, 15m));
        button.IsChecked = true;
        button.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        toggle.IsChecked = false;
        await Layout(window, 414, 600);
        Assert.Equal(Visibility.Collapsed, picker.Visibility);
        var input = model.SettingsEditor.BuildAppliedSettingsInput(false, false, 2, 5, 2, 2, 2);
        Assert.Empty(input.Hotkeys.CycleSeekStep);
        Assert.Equal("5s; 10s; 15s; 30s; 1m", input.Hotkeys.SeekCycleSteps);

        model.SettingsCycleSeekStepHotkeyDraft = "Ctrl+Alt+S";
        await Layout(window, 414, 600);
        Assert.Equal(Visibility.Collapsed, toggle.Visibility);
        Assert.Equal(Visibility.Visible, picker.Visibility);
        Assert.True(button.IsChecked);
    }, initialTab: 3);

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task SeekPickerIncludesSavedStepAndCommitsOnlyCompleteChoices(AppTheme theme) => WithWindow(theme, async (window, model) =>
    {
        model.SettingsSeekControlsExpanded = true;
        model.SettingsCycleSeekStepHotkeyDraft = "Ctrl+Alt+S";
        model.SettingsSeekStepSecondsDraft = "12s";
        await Layout(window, 414, 600);
        var picker = Assert.Single(WpfVisualTree.Descendants((FrameworkElement)window.Content).OfType<AudioPilot.Controls.SeekStepPicker>());
        ToggleButton Choice(decimal seconds) =>
            Assert.Single(picker.Choices.Children.OfType<ToggleButton>(), button => Equals(button.Tag, seconds));

        Assert.True(Choice(12).IsChecked);
        Assert.False(Choice(12).IsEnabled);
        Assert.False(Choice(15).IsChecked);
        Assert.Equal(MediaSeekStep.DefaultCycle, model.SettingsSeekCycleStepsDraft);

        picker.Custom.IsChecked = true;
        picker.Duration.Text = "0:12";
        Assert.False(picker.AddStep.IsEnabled);
        picker.Duration.Text = "invalid";
        Assert.False(picker.AddStep.IsEnabled);
        Assert.False(model.SettingsEditor.HasErrors);
        picker.Duration.Text = "２，５";
        Assert.True(picker.AddStep.IsEnabled);
        picker.AddStep.RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.Equal("2.5s; 5s; 10s; 30s; 1m", model.SettingsSeekCycleStepsDraft);
        Assert.Equal(Visibility.Collapsed, picker.CustomRow.Visibility);
        Assert.True(Choice(2.5m).IsChecked);

        Choice(5).IsChecked = false;
        Choice(5).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.Equal("2.5s; 10s; 30s; 1m", model.SettingsSeekCycleStepsDraft);
        model.SettingsSeekStepSecondsDraft = "20s";
        await Layout(window, 414, 600);
        Assert.True(Choice(20).IsChecked);
        Assert.DoesNotContain(picker.Choices.Children.OfType<ToggleButton>(), button => Equals(button.Tag, 12m));

        model.SettingsSeekStepSecondsDraft = "12s";
        model.SettingsSeekCycleStepsDraft = "5s; 12s";
        await Layout(window, 414, 600);
        Assert.False(Choice(5).IsEnabled);
        Assert.True(Choice(10).IsEnabled);
        model.SettingsSeekCycleStepsDraft = "1s; 2s; 3s; 4s; 5s; 6s; 7s; 8s";
        await Layout(window, 414, 600);
        Assert.True(Choice(12).IsChecked);
        Assert.False(picker.Custom.IsEnabled);
        Assert.False(Choice(10).IsEnabled);
        Assert.True(Choice(5).IsEnabled);

        Choice(5).IsChecked = false;
        Choice(5).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.True(picker.Custom.IsEnabled);
        Assert.True(Choice(10).IsEnabled);
        Choice(10).IsChecked = true;
        Choice(10).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.Equal("1s; 2s; 3s; 4s; 6s; 7s; 8s; 10s", model.SettingsSeekCycleStepsDraft);
        Assert.True(Choice(12).IsChecked);

        model.SettingsSeekCycleStepsDraft = "5s; 10s";
        await Layout(window, 414, 600);
        Choice(5).IsChecked = false;
        Choice(5).RaiseEvent(new RoutedEventArgs(ButtonBase.ClickEvent));
        Assert.Equal("10s; 12s", model.SettingsSeekCycleStepsDraft);
        Assert.False(Choice(10).IsEnabled);
    }, initialTab: 3);

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task PreferredPlayerKeepsSelectionAndFitsCompactSettings(AppTheme theme) => WithWindow(theme, async (window, model) =>
    {
        var root = (FrameworkElement)window.Content;
        var media = WpfVisualTree.Descendants(root).OfType<Expander>().Single(group => group.Name == "MediaShortcutsExpander");
        ExpanderScrollBehavior.SetExpandedWithoutScrolling(media, true);
        await Layout(window, 414, 570);
        var picker = Assert.Single(WpfVisualTree.Descendants(media).OfType<ComboBox>());
        var fallback = Assert.Single(WpfVisualTree.Descendants(media).OfType<CheckBox>());
        Assert.Equal(Visibility.Collapsed, fallback.Visibility);
        model.SettingsEditor.UpdatePlayerOptions([new("MSEdge", "Microsoft Edge")]);
        picker.SetCurrentValue(Selector.SelectedIndexProperty, 1);
        await Layout(window, 414, 570);
        Assert.Equal("MSEdge", model.SettingsEditor.SettingsPreferredPlayerDraft);
        Assert.Equal(Visibility.Visible, fallback.Visibility);
        model.SettingsEditor.UpdatePlayerOptions([]);
        await Layout(window, 414, 570);
        Assert.True(Assert.IsType<MediaPlayerOption>(picker.SelectedItem).Missing);
        Assert.Equal(1, picker.SelectedIndex);
        Assert.Same(picker.SelectedItem, picker.SelectionBoxItem);
        model.SettingsEditor.UpdatePlayerOptions([new("MSEdge", "Microsoft Edge")]);
        foreach (var language in AudioPilot.Localization.LocalizationService.Languages)
        {
            if (language.Code == "System") continue;
            model.SettingsLanguageDraft = language.Code;
            await Layout(window, 414, 570);
            Assert.Equal("MSEdge", Assert.IsType<MediaPlayerOption>(picker.SelectedItem).Id);
            Assert.Equal(1, picker.SelectedIndex);
            Assert.Same(picker.SelectedItem, picker.SelectionBoxItem);
            Assert.Contains(WpfVisualTree.Descendants(picker).OfType<TextBlock>(), text => text.Text == "Microsoft Edge" && text.ActualWidth > 0);
            AssertVisible(picker, media);
            AssertVisible(fallback, media);
            Assert.True(picker.ActualWidth >= 140);
        }
        picker.SetCurrentValue(Selector.SelectedIndexProperty, 0);
        await Layout(window, 414, 570);
        Assert.Empty(model.SettingsEditor.SettingsPreferredPlayerDraft);
        Assert.Equal(Visibility.Collapsed, fallback.Visibility);
        WpfVisualAssertions.NoBindingErrors(media);
    }, initialTab: 3);

    [Theory]
    [InlineData("UTC")]
    [InlineData("")]
    public Task SettingsTimeZoneListPreservesTheExistingDraftOnFirstOpenAndReturn(string initial) => WithWindow(AppTheme.Dark, async (window, model) =>
    {
        model.SettingsDefaultScheduleTimeZoneIdDraft = initial;
        model.SelectedSettingsTabIndex = 3;
        await Layout(window, 484, 396);
        var scope = (FrameworkElement)((TabControl)window.FindName("DeviceTabControl")).SelectedContent;
        var zones = Assert.Single(WpfVisualTree.Descendants(scope).OfType<ComboBox>(),
            field => field.Name == "SettingsScheduleTimeZoneComboBox");
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        while (zones.Items.Count == 0) await Task.Delay(10, deadline.Token);
        await Layout(window, 484, 396);
        Assert.Equal(initial, Assert.IsType<ScheduleTimeZoneOption>(zones.SelectedItem).Id);
        Assert.Equal(initial, zones.SelectedValue);
        Assert.Equal(initial, model.SettingsDefaultScheduleTimeZoneIdDraft);
        Assert.Contains(TimeZoneInfo.Local.DisplayName, AutomationProperties.GetHelpText(zones), StringComparison.Ordinal);
        model.RefreshScheduleClock("Test zone after wake", afterWake: true);
        await Layout(window, 484, 396);
        Assert.Contains("Test zone after wake", AutomationProperties.GetHelpText(zones), StringComparison.Ordinal);
        Assert.Equal(initial, model.SettingsDefaultScheduleTimeZoneIdDraft);
        Assert.Equal(initial, zones.SelectedValue);
        model.RefreshScheduleClock(TimeZoneInfo.Local.DisplayName, afterWake: false);
        zones.SetCurrentValue(Selector.SelectedIndexProperty, 0);
        Assert.Empty(model.SettingsDefaultScheduleTimeZoneIdDraft);
        model.SelectedSettingsTabIndex = 0;
        await Layout(window, 484, 396);
        model.SettingsDefaultScheduleTimeZoneIdDraft = "UTC";
        model.SelectedSettingsTabIndex = 3;
        await Layout(window, 484, 396);
        Assert.Equal("UTC", zones.SelectedValue);
        WpfVisualAssertions.NoBindingErrors(scope);
    });

    [Theory]
    [InlineData(AppTheme.Light)]
    [InlineData(AppTheme.Dark)]
    public Task NamedShortcutsAndTrayStatusFitAllLanguages(AppTheme theme) => WithWindow(theme, async (window, model) =>
    {
        var viewer = (ScrollViewer)window.FindName("MainContentScrollViewer");
        var page = Assert.IsType<SettingsPage>(window.DeviceTabControl.SelectedContent);
        page.EnsureComplete();
        var shortcuts = Assert.Single(page.Children.OfType<SettingsShortcutsPanel>());
        var general = Assert.Single(page.Children.OfType<SettingsGeneralPanel>());
        var row = model.SettingsEditor.EditSpecificApp(@"C:\Apps\Music.exe")!;
        row.Up.LoadFromString("Ctrl+Alt+Up");
        row.Down.LoadFromString("Ctrl+Alt+Down");
        row.Mute.LoadFromString("Ctrl+Alt+M");
        shortcuts.FocusSpecificApp(row);
        foreach (var option in AudioPilot.Localization.LocalizationService.Languages.Where(o => o.Code != "System"))
        {
            model.SettingsLanguageDraft = option.Code;
            await Layout(window, 414, 560);
            Assert.True(shortcuts.SpecificAppsExpander.IsExpanded);
            Assert.Equal(model.Localization.FormatKey("Settings_AssignedMany", 3), model.SettingsEditor.SpecificAppsSummary);
            Assert.Single(shortcuts.SpecificRows.Items);
            Assert.False(TrimmedTextPopupBehavior.IsTextTrimmed(Assert.IsType<TextBlock>(general.SettingsShowTrayInputStatus.Content)));
            Assert.True(shortcuts.SpecificRows.ActualWidth > 0);
            Assert.True(shortcuts.SpecificRows.ActualWidth <= viewer.ViewportWidth);
            await Layout(window, 500, 580);
            foreach (var (name, control) in new (string, FrameworkElement)[] {
                ("shortcuts", shortcuts.SpecificAppsExpander), ("tray", general.TrayClicksExpander) })
            {
                viewer.ScrollToVerticalOffset(viewer.VerticalOffset + control.TranslatePoint(new Point(), viewer).Y - 8);
                await Layout(window, 500, 580);
                AssertVisible(name == "shortcuts" ? shortcuts.SpecificRows : general.SettingsShowTrayInputStatus, viewer);
                WpfWindowLayout.Capture((FrameworkElement)window.Content, $"{name}-{theme}-{option.Code}.png", "AUDIOPILOT_FEATURE_SHOTS");
            }
        }
    }, initialTab: 3);

    [Theory]
    [InlineData(AppTheme.Dark, 414)]
    [InlineData(AppTheme.Light, 414)]
    [InlineData(AppTheme.Dark, 484)]
    [InlineData(AppTheme.Light, 484)]
    public Task CompactSettingsKeepsBehaviorOptionsAboveTheFooter(AppTheme theme, int width) => WithWindow(theme, async (window, model) =>
    {
        var viewer = (ScrollViewer)window.FindName("MainContentScrollViewer");
        var general = Assert.Single(WpfVisualTree.Descendants(viewer).OfType<SettingsGeneralPanel>());
        var sections = Assert.IsType<StackPanel>(general.Content);
        var windowAndTray = Assert.Single(sections.Children.OfType<TextBlock>(), heading => heading.Text == model.Localization["Settings_WindowAndTray"]);
        var timeZone = Assert.Single(WpfVisualTree.Descendants(viewer).OfType<SettingsRoutinesPanel>()).SettingsScheduleTimeZoneComboBox;
        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        deadline.CancelAfter(TimeSpan.FromSeconds(5));
        while (timeZone.Items.Count == 0) await Task.Delay(10, deadline.Token);
        foreach (var language in AudioPilot.Localization.LocalizationService.Languages)
        {
            if (language.Code == "System") continue;
            var previous = window.FlowDirection;
            model.SettingsLanguageDraft = language.Code;
            WpfWindowLayout.RemeasureIfMirrored((FrameworkElement)window.Content, previous);
            await Layout(window, width, 396);
            var languageLabel = Assert.Single(WpfVisualTree.Descendants(viewer).OfType<Label>(),
                label => label.Target is ComboBox { Name: "LanguageSelector" });
            var choice = Assert.Single(WpfVisualTree.Descendants(timeZone).OfType<TextBlock>(),
                text => text.Text == model.Localization["Settings_ScheduleTimeZoneAuto"] && text.ActualWidth > 0);
            Assert.False(TrimmedTextPopupBehavior.IsTextTrimmed(choice), language.Code);
            var media = window.TaskbarItemInfo.ThumbButtonInfos;
            Assert.Equal(model.Localization["Ui_PreviousTrack"].TrimEnd(':'), media[0].Description);
            Assert.Equal(model.Localization["Ui_PlayPause"].TrimEnd(':'), media[1].Description);
            Assert.Equal(model.Localization["Ui_NextTrack"].TrimEnd(':'), media[2].Description);
            Assert.DoesNotContain("/", Assert.IsType<string>(languageLabel.Content), StringComparison.Ordinal);
            AssertVisible(languageLabel, viewer);
            var options = WpfVisualTree.Descendants(general).OfType<CheckBox>().Where(check =>
                BehaviorCheckboxOrder.Contains(BindingOperations.GetBinding(check, ToggleButton.IsCheckedProperty)?.Path.Path ?? string.Empty)).ToArray();
            Assert.Equal(3, options.Length);
            Assert.All(options, check => AssertVisible(check, viewer));
            AssertCheckboxHitArea(options[2]);
            Assert.True(windowAndTray.TranslatePoint(new Point(), viewer).Y >= viewer.ActualHeight);
            Capture((FrameworkElement)window.Content, $"compact-{theme}-{language.Code}-{width}", width, 396);

            var overlay = Assert.Single(sections.Children.OfType<TextBlock>(), title => title.Text == model.Localization["Settings_Overlay"]);
            viewer.ScrollToVerticalOffset(viewer.VerticalOffset + overlay.TranslatePoint(new Point(), viewer).Y - 5);
            await Layout(window, width, 396);
            var routing = general.SettingsCheckRoutingAfterSwitch;
            AssertVisible(routing, viewer);
            Assert.False(TrimmedTextPopupBehavior.IsTextTrimmed(Assert.IsType<TextBlock>(routing.Content)));
            if (width == 484 && !string.IsNullOrEmpty(Environment.GetEnvironmentVariable("AUDIOPILOT_FEATURE_SHOTS")))
            {
                // Overlay is the last group in General. The next panel can change with settings order.
                double extra = general.TranslatePoint(new Point(0, general.ActualHeight), viewer).Y - viewer.ViewportHeight;
                await Layout(window, width, 396 + Math.Round(extra));
                WpfWindowLayout.Capture((FrameworkElement)window.Content, $"settings-{theme}-{language.Code}.png", "AUDIOPILOT_FEATURE_SHOTS");
            }
            viewer.ScrollToTop();
            await Layout(window, width, 396);
        }
    }, initialTab: 3);

    private static void AssertCheckboxHitArea(CheckBox check)
    {
        var label = Assert.IsType<TextBlock>(check.Content);
        double middle = check.ActualHeight / 2;
        double end = label.TranslatePoint(new Point(label.ActualWidth, 0), check).X;
        Assert.NotNull(VisualTreeHelper.HitTest(check, new Point(8, middle)));
        Assert.NotNull(VisualTreeHelper.HitTest(check, new Point(end - 2, middle)));
        Assert.Null(VisualTreeHelper.HitTest(check, new Point(end + 8, middle)));
        Assert.True(check.ActualWidth + 8 < LayoutInformation.GetLayoutSlot(check).Width);
    }

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task SettingsFormColumnsAndMaintenanceFitDuringLiveLanguageChanges(AppTheme theme) => WithWindow(theme, async (window, model) =>
    {
        var scope = (FrameworkElement)((TabControl)window.FindName("DeviceTabControl")).SelectedContent;
        model.SettingsCloseButtonBehaviorDraft = CloseButtonBehavior.HideToTray;
        model.SettingsMinimizeButtonBehaviorDraft = MinimizeButtonBehavior.MinimizeToTaskbar;
        model.SettingsTrayLeftClickActionDraft = TrayLeftClickAction.Deafen;
        model.SettingsOverlayMonitorModeDraft = OverlayMonitorMode.ActiveWindow;
        model.SettingsStartInTrayDraft = StartupTrayBehavior.WindowsStartupOnly;
        foreach (Expander expander in WpfVisualTree.Descendants(scope).OfType<Expander>())
            ExpanderScrollBehavior.SetExpandedWithoutScrolling(expander, true);
        await Layout(window, 414, 600);
        var picker = Assert.Single(WpfVisualTree.Descendants(scope).OfType<AudioPilot.Controls.SeekStepPicker>());
        Assert.Equal(Visibility.Collapsed, picker.Visibility);
        model.SettingsCycleSeekStepHotkeyDraft = "Ctrl+Alt+S";
        foreach (string language in LiveLanguageSequence)
            foreach (double width in SettingsLayoutWidths)
            {
                var previous = window.FlowDirection;
                model.SettingsLanguageDraft = language;
                WpfWindowLayout.RemeasureIfMirrored((FrameworkElement)window.Content, previous);
                await Layout(window, width, 600);
                Control[] fields = [.. WpfVisualTree.Descendants(scope).OfType<Control>()
                    .Where(field => (field is TextBox or ComboBox or AudioPilot.Controls.HotkeyCaptureBox) && field.Width == 190)];
                Assert.Equal(Visibility.Visible, picker.Visibility);
                Assert.True(fields.Length >= 25);
                double column = fields[0].TransformToAncestor(scope).Transform(new Point()).X;
                foreach (Control field in fields)
                {
                    Assert.InRange(Math.Abs(field.TransformToAncestor(scope).Transform(new Point()).X - column), 0, 1);
                    Assert.InRange(field.ActualWidth, 189.5, 190.5);
                    Assert.True(field.TransformToAncestor(scope).Transform(new Point(field.ActualWidth, 0)).X <= scope.ActualWidth + 1);
                    if (field is ComboBox { SelectedItem: Enum } choice)
                    {
                        var presenter = (ContentPresenter)choice.Template.FindName("ContentSite", choice);
                        var caption = Assert.Single(WpfVisualTree.Descendants(presenter).OfType<TextBlock>());
                        AssertVisible(caption, choice);
                        double right = caption.TranslatePoint(new Point(caption.ActualWidth, 0), choice).X;
                        Assert.True(right <= choice.ActualWidth - presenter.Margin.Right + 1,
                            $"{language} '{caption.Text}' extends into the dropdown arrow.");
                    }
                }
                Assert.All(WpfVisualTree.Descendants(scope).OfType<Expander>(), expander =>
                    Assert.False(string.IsNullOrWhiteSpace(AutomationProperties.GetName(expander))));
                var roles = WpfVisualTree.Descendants(scope).OfType<WrapPanel>()
                    .Where(panel => panel.Children.OfType<ToggleButton>().Count() == 3).ToArray();
                Assert.Equal(2, roles.Length);
                Assert.All(roles, panel => Assert.Equal(HorizontalAlignment.Left, panel.HorizontalAlignment));
                CheckBox[] behavior = [.. WpfVisualTree.Descendants(scope).OfType<CheckBox>().Where(check =>
                    BehaviorCheckboxOrder.Contains(BindingOperations.GetBinding(check, ToggleButton.IsCheckedProperty)?.Path.Path ?? string.Empty))];
                Assert.Equal(BehaviorCheckboxOrder, behavior.Select(check => BindingOperations.GetBinding(check, ToggleButton.IsCheckedProperty)!.Path.Path));
                Assert.Equal(0, Grid.GetRow(behavior[0]));
                Assert.Equal(0, Grid.GetRow(behavior[1]));
                Assert.Equal(1, Grid.GetRow(behavior[2]));
                var checkRouting = Assert.Single(WpfVisualTree.Descendants(scope).OfType<CheckBox>(), box => box.Name == "SettingsCheckRoutingAfterSwitch");
                Assert.Equal(model.Localization["Settings_CheckRoutingAfterSwitch"], AutomationProperties.GetName(checkRouting));
                Assert.Equal(model.Localization["Settings_CheckRoutingAfterSwitchHelp"], AutomationProperties.GetHelpText(checkRouting));
                AssertVisible(Assert.IsType<TextBlock>(checkRouting.Content), checkRouting);
                var startupPanel = Assert.Single(WpfVisualTree.Descendants(scope).OfType<SettingsSystemPanel>());
                Assert.Single(WpfVisualTree.Descendants(startupPanel).OfType<CheckBox>(),
                    check => check.Name == "SuppressDeviceStartupWarningsCheckBox");
                Button[] maintenance = [.. WpfVisualTree.Descendants(scope).OfType<Button>().Where(button =>
                    ReferenceEquals(button.Command, model.OpenDiagnosticsCommand) || ReferenceEquals(button.Command, model.ResetWindowLayoutCommand) ||
                    ReferenceEquals(button.Command, model.ResetPerAppAudioRoutingCommand) || ReferenceEquals(button.Command, model.ResetToDefaultsCommand))];
                Assert.Equal(4, maintenance.Length);
                foreach (Button button in maintenance)
                {
                    var caption = new TextBlock { Text = Assert.IsType<string>(button.Content), FontFamily = button.FontFamily, FontSize = button.FontSize };
                    caption.Measure(new Size(double.PositiveInfinity, double.PositiveInfinity));
                    double available = button.ActualWidth - button.Padding.Left - button.Padding.Right - button.BorderThickness.Left - button.BorderThickness.Right;
                    Assert.True(caption.DesiredSize.Width <= available + 1, $"Maintenance caption '{caption.Text}' needs {caption.DesiredSize.Width:F1}, available {available:F1}.");
                    var row = Assert.IsType<WrapPanel>(VisualTreeHelper.GetParent(button));
                    TextBlock description = Assert.Single(row.Children.OfType<TextBlock>());
                    Point start = description.TransformToAncestor(row).Transform(new Point());
                    Assert.True(start.X + description.ActualWidth <= row.ActualWidth + 1);
                    if (width == 414) Assert.True(start.Y >= button.ActualHeight);
                }
                WpfVisualAssertions.NoBindingErrors((FrameworkElement)window.Content);
            }
    }, initialTab: 3);

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task SpecificApp_EditorUsesOneRowPerAppAcrossLanguages(AppTheme theme) => WithWindow(theme, async (window, model) =>
    {
        var page = Assert.IsType<SettingsPage>(window.DeviceTabControl.SelectedContent);
        page.EnsureComplete();
        var panel = Assert.Single(page.Children.OfType<SettingsShortcutsPanel>());
        var first = model.SettingsEditor.EditSpecificApp(@"C:\Player\Music.exe");
        Assert.NotNull(first);
        Assert.True(first.Down.LoadFromString("Ctrl+Alt+F20"));
        panel.FocusSpecificApp(model.SettingsEditor.EditSpecificApp(@"C:\Second\Music.exe"));
        foreach (string language in LiveLanguageSequence)
        {
            model.SettingsLanguageDraft = language;
            await Layout(window, 414, 500);
            Assert.True(panel.SpecificAppsExpander.IsExpanded);
            Assert.Equal(2, panel.SpecificRows.Items.Count);
            WpfVisualAssertions.RowNames(panel.SpecificRows, first.Name);
            var captures = WpfVisualTree.Descendants(panel.SpecificRows).OfType<AudioPilot.Controls.HotkeyCaptureBox>().ToArray();
            Assert.Equal(6, captures.Length);
            var down = Assert.Single(captures, capture => ReferenceEquals(capture.Hotkey, first.Down));
            Assert.Equal(model.Localization.FormatKey("Ui_SpecificDown", first.Name), down.FieldName);
            Assert.All(captures, capture => Assert.True(capture.ActualWidth > 50));
            Assert.Equal("Ctrl+Alt+F20", first.Down.ToHotkeyString());
            WpfVisualAssertions.NoBindingErrors((FrameworkElement)window.Content);
        }
        Assert.Equal(TabSaveState.Unsaved, model.SettingsTabSaveState);
    }, initialTab: 3);

    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task SettingsShortcutSearchAndRegroupingPreserveDraftsExpansionAndScroll(AppTheme theme) => WithWindow(theme, async (window, model) =>
    {
        var tabs = (TabControl)window.FindName("DeviceTabControl");
        var scope = (FrameworkElement)tabs.SelectedContent;
        var media = WpfVisualTree.Descendants(scope).OfType<Expander>().Single(control => control.Name == "MediaShortcutsExpander");
        var viewer = (ScrollViewer)window.FindName("MainContentScrollViewer");
        var search = (TextBox)window.FindName("SettingsSearchBox");
        Assert.Empty(WpfVisualTree.Descendants(media).OfType<AudioPilot.Controls.HotkeyCaptureBox>());
        TabSaveState beforeExpansion = model.SettingsTabSaveState;
        ExpanderScrollBehavior.SetExpandedWithoutScrolling(media, true);
        ExpanderScrollBehavior.SetExpandedWithoutScrolling(media, false);
        Assert.Equal(beforeExpansion, model.SettingsTabSaveState);
        model.OutputCycleDevices.Add(new CycleDevice { Id = "pending-output", Name = "Pending output" });
        CycleDevice output = Assert.Single(model.OutputCycleDevices);
        model.SettingsPlayPauseHotkeyDraft = "Ctrl+Alt+P";
        object shortcut = model.SettingsPlayPauseHotkeyDraftCapture;
        await Layout(window, 484, 500);
        search.Text = "mute microphone";
        await Layout(window, 484, 500);
        var find = TestPrivateAccess.GetField<SettingsFindController>(window, "_settingsFind");
        var firstMatch = find.CurrentMatch;
        Assert.NotNull(firstMatch);
        while (find.CurrentMatch is not AudioPilot.Controls.SettingsHotkeyRow { SearchAliasKey: "DeviceType_Microphone" })
        {
            find.Move(1);
            Assert.NotSame(firstMatch, find.CurrentMatch);
        }
        await Layout(window, 484, 500);
        Assert.Contains(WpfVisualTree.Descendants(scope).OfType<Expander>(),
            expander => expander.Name == "MuteShortcutsExpander" && expander.IsExpanded);
        search.Clear();
        search.Text = model.Localization["Ui_PlayPause"].TrimEnd(':');
        await Layout(window, 484, 500);
        Assert.True(media.IsExpanded);
        Assert.Contains(WpfVisualTree.Descendants(media).OfType<AudioPilot.Controls.HotkeyCaptureBox>(),
            field => ReferenceEquals(field.Hotkey, shortcut));
        search.Clear();
        await Layout(window, 484, 500);
        Assert.False(media.IsExpanded);
        ExpanderScrollBehavior.SetExpandedWithoutScrolling(media, true);
        var startup = WpfVisualTree.Descendants(scope).OfType<CheckBox>().Single(control => control.Name == "SettingsRunAtStartupCheckBox");
        startup.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
        Assert.True(model.SettingsRunAtStartupDraft);
        Assert.True(model.RunAtStartup);
        viewer.ScrollToBottom();
        await Layout(window, 484, 500);
        model.SettingsLanguageDraft = "es";
        await Layout(window, 484, 500);
        Assert.Same(scope, tabs.SelectedContent);
        Assert.Same(shortcut, model.SettingsPlayPauseHotkeyDraftCapture);
        Assert.Same(output, Assert.Single(model.OutputCycleDevices));
        Assert.Equal("Ctrl+Alt+P", model.SettingsPlayPauseHotkeyDraft.Replace(" ", string.Empty, StringComparison.Ordinal));
        Assert.True(media.IsExpanded);
        Assert.True(startup.IsChecked);
        Assert.InRange(Math.Abs(viewer.VerticalOffset - viewer.ScrollableHeight), 0, 1);
        Assert.Equal(TabSaveState.Unsaved, model.OutputTabSaveState);
        Assert.Equal(TabSaveState.Unsaved, model.SettingsTabSaveState);
        WpfVisualAssertions.NoBindingErrors((FrameworkElement)window.Content);
    }, initialTab: 3);

    [Fact]
    public Task SettingsDecimalInputsAndOptionalValidation_WorkAcrossLocalesAndDisabledStates() => WithWindow(AppTheme.Dark, async (window, model) =>
    {
        var tabs = (TabControl)window.FindName("DeviceTabControl");
        var scope = Assert.IsType<FrameworkElement>(tabs.SelectedContent, exactMatch: false);

        // Volume step fields attach NumericOnlyBehavior (allowing fractional 0.1..100 input, not IntegerOnlyBehavior).
        foreach (Expander expander in WpfVisualTree.Descendants(scope).OfType<Expander>())
        {
            ExpanderScrollBehavior.SetExpandedWithoutScrolling(expander, true);
        }
        await Layout(window, 484, 500);
        TextBox[] volumeStepBoxes =
        [
            .. WpfVisualTree.Descendants(scope).OfType<TextBox>().Where(static box =>
                BindingOperations.GetBinding(box, TextBox.TextProperty)?.Path.Path is
                    nameof(AppViewModel.SettingsOutputVolumeStepPercentDraft) or
                    nameof(AppViewModel.SettingsInputVolumeStepPercentDraft) or
                    nameof(AppViewModel.SettingsForegroundVolumeStepPercentDraft)),
        ];
        Assert.Equal(3, volumeStepBoxes.Length);
        foreach (TextBox box in volumeStepBoxes)
        {
            var behaviors = Interaction.GetBehaviors(box);
            Assert.Contains(behaviors, static behavior => behavior is NumericOnlyBehavior);
            Assert.DoesNotContain(behaviors, static behavior => behavior is IntegerOnlyBehavior);
        }

        // Overlay duration accepts both decimal comma and dot regardless of Windows locale.
        model.SettingsOverlayEnabledDraft = true;
        model.SettingsOverlayDurationSecondsDraft = "2,5";
        Assert.False(model.HasErrors);
        model.SettingsOverlayDurationSecondsDraft = "2.5";
        Assert.False(model.HasErrors);

        var checkRouting = Assert.Single(WpfVisualTree.Descendants(scope).OfType<CheckBox>(), box => box.Name == "SettingsCheckRoutingAfterSwitch");
        Assert.True(checkRouting.IsEnabled);
        Assert.False(checkRouting.IsChecked);
        checkRouting.SetCurrentValue(ToggleButton.IsCheckedProperty, true);
        Assert.True(model.SettingsCheckRoutingAfterSwitchDraft);

        // Disabled overlay duration and unused foreground volume step do not block Apply settings.
        model.SettingsOverlayEnabledDraft = false;
        model.SettingsOverlayDurationSecondsDraft = string.Empty;
        Assert.False(checkRouting.IsEnabled);
        Assert.True(checkRouting.IsChecked);
        model.SettingsForegroundVolumeUpHotkeyDraft = string.Empty;
        model.SettingsForegroundVolumeDownHotkeyDraft = string.Empty;
        model.SettingsForegroundVolumeStepPercentDraft = string.Empty;
        Assert.False(model.HasErrors);

        var apply = Assert.IsType<RelayCommand>(model.ApplySettingsCommand);
        apply.Execute(null);
        await apply.LastExecutionTaskForTests;
        Assert.Equal(TabSaveState.Saved, model.SettingsTabSaveState);

        // Clearing an optional disabled overlay duration or unset foreground volume step must not mark Settings dirty.
        model.SettingsOverlayDurationSecondsDraft = string.Empty;
        model.SettingsForegroundVolumeStepPercentDraft = string.Empty;
        Assert.False(TestPrivateAccess.InvokeNonPublic<bool>(model, "HasPendingLocalEditsForRefresh"));

        // Exporting with unsaved local edits warns before opening the file picker.
        model.SettingsPlayAppSoundsDraft = !model.SettingsPlayAppSoundsDraft;
        var dialogs = Assert.IsType<TestDoubles.RecordingAppDialogService>(TestPrivateAccess.GetField<IAppDialogService>(model, "_dialogs"));
        dialogs.YesNoResponse = AppDialogResult.Cancelled;
        bool exportDialogOpened = false;
        model.ExportSettingsDialogOverrideForTests = _ => { exportDialogOpened = true; return (false, string.Empty); };
        var export = Assert.IsType<RelayCommand>(model.ExportSettingsCommand);
        export.Execute(null);
        await export.LastExecutionTaskForTests;
        Assert.False(exportDialogOpened);
        Assert.Contains(dialogs.Requests, static req => req.Message.Contains("unsaved changes", StringComparison.OrdinalIgnoreCase));
    }, initialTab: 3);

    [Fact]
    public Task Pass2Polish_ReverseTabCycling_SpanishCompactLayout_RoleSearch_AndLocalizedChrome() => WithWindow(AppTheme.Dark, async (window, model) =>
    {
        // Ctrl+Shift+Tab cycles backward cleanly from Output (0) -> Settings (3) -> Routines (2) -> Input (1) -> Output (0).
        Assert.Equal(0, model.SelectedSettingsTabIndex);
        model.PreviousSettingsTabCommand.Execute(null);
        Assert.Equal(3, model.SelectedSettingsTabIndex);
        model.PreviousSettingsTabCommand.Execute(null);
        Assert.Equal(2, model.SelectedSettingsTabIndex);
        model.PreviousSettingsTabCommand.Execute(null);
        Assert.Equal(1, model.SelectedSettingsTabIndex);
        model.PreviousSettingsTabCommand.Execute(null);
        Assert.Equal(0, model.SelectedSettingsTabIndex);

        // Switch to Spanish and verify taskbar thumb descriptions, MixerGlobalMuteControls WrapPanel fit at compact width, All Devices translation without touching real device names, and routine clipboard text.
        model.Localization.SetLanguage("es");
        model.AvailableOutputDeviceNames.Clear();
        model.AvailableOutputDeviceNames.Add(AppViewModel.AllDevicesOptionLabel);
        model.AvailableOutputDeviceNames.Add("All Devices");
        model.SelectedAvailableOutputIndex = 0;
        await Layout(window, 414, 440);
        Assert.Equal(model.Localization["Ui_PlayPause"].TrimEnd(':'), window.TaskbarItemInfo.ThumbButtonInfos[1].Description);
        var outputPanel = Assert.IsType<FrameworkElement>(window.FindName("OutputDevicePanel"), exactMatch: false);
        var availableCombo = Assert.IsType<ComboBox>(outputPanel.FindName("AvailableDevicesComboBox"));
        var renderedAll = Assert.IsType<TextBlock>(WpfVisualTree.Descendants(availableCombo).OfType<TextBlock>().First());
        Assert.Equal(model.Localization["Ui_AllDevices"], renderedAll.Text);
        model.SelectedAvailableOutputIndex = 1;
        await Layout(window, 414, 440);
        var renderedRealDevice = Assert.IsType<TextBlock>(WpfVisualTree.Descendants(availableCombo).OfType<TextBlock>().First());
        Assert.Equal("All Devices", renderedRealDevice.Text);
        Assert.InRange(window.MixerGlobalMuteControls.ActualWidth, 1, 414);
        var routine = new AudioRoutine { Name = "Juego", Enabled = true };
        string clipboard = AppViewModel.BuildRoutineClipboardText(routine, model.Localization);
        Assert.Contains("Rutina: Juego", clipboard, StringComparison.Ordinal);
        Assert.Contains("Estado:", clipboard, StringComparison.Ordinal);

        // Settings role pills are searchable via SettingsFindController, have distinct Output/Input automation names, and UpdaterPilotButton only shows "Opening..." when IsOpeningUpdater is true.
        model.SelectedSettingsTabIndex = 3;
        await Layout(window, 414, 440);
        var scope = Assert.IsType<FrameworkElement>(((TabControl)window.FindName("DeviceTabControl")).SelectedContent, exactMatch: false);
        var updaterButton = WpfVisualTree.Descendants(scope).OfType<Button>().Single(static button => button.Name == "UpdaterPilotButton");
        updaterButton.IsEnabled = false;
        Assert.Equal(model.Localization["Ui_OpenUpdater"], updaterButton.Content);
        updaterButton.ClearValue(UIElement.IsEnabledProperty);
        model.SetOpeningUpdater(true);
        Assert.False(updaterButton.IsEnabled);
        Assert.Equal(model.Localization["Ui_Opening"], updaterButton.Content);
        model.SetOpeningUpdater(false);
        var scroller = (ScrollViewer)window.FindName("MainContentScrollViewer");
        using var find = new SettingsFindController(scope, scroller);
        find.Search(model.Localization["Picker_MultimediaRole"], revealMatch: false);
        Assert.True(find.HasMatches);
        var rolePills = WpfVisualTree.Descendants(scope).OfType<ToggleButton>()
            .Where(static button => !string.IsNullOrEmpty(AutomationProperties.GetName(button))
                && AutomationProperties.GetName(button).Contains("Rol ", StringComparison.Ordinal))
            .Select(AutomationProperties.GetName)
            .ToArray();
        Assert.Equal(6, rolePills.Distinct(StringComparer.Ordinal).Count());
        WpfVisualAssertions.NoBindingErrors((FrameworkElement)window.Content);
    }, initialTab: 0);
}
