using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Threading;
using AudioPilot.Behaviors;
using AudioPilot.Localization;
using AudioPilot.Services.Diagnostics;
using Microsoft.Xaml.Behaviors;

namespace AudioPilot;

public partial class MainWindow
{
    private static readonly TimeSpan HiddenTabTrimGraceDelay = TimeSpan.FromSeconds(45);
    private SettingsFindController? _settingsFind;
    private FrameworkElement? _settingsFindScope;
    private DispatcherOperation? _settingsFindWork;
    private DispatcherTimer? _hiddenTabTrimTimer;
    private bool _settingsFindDisposed;
    private bool _settingsFindHighlightDismissed;

    internal void ReviewDiagnosticSetting(DiagnosticReviewTarget target)
    {
        if (_settingsFindDisposed || _appVm.IsRuntimeShutdownRequested || Dispatcher.HasShutdownStarted || target.TabIndex is < 0 or > 3) return;
        _appVm.SelectedSettingsTabIndex = target.TabIndex;
        bool reviewRoutine = target.TabIndex == 2 && target.RoutineId != null && _appVm.SelectRoutineForReview(target.RoutineId);
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (_settingsFindDisposed || _appVm.IsRuntimeShutdownRequested || _appVm.SelectedSettingsTabIndex != target.TabIndex) return;
            if (target is { TabIndex: 2, NeedsAttention: true })
            {
                _appVm.ManageListCommand.Execute("RoutineAttention");
                return;
            }
            if (reviewRoutine && DeviceTabControl.SelectedContent is Views.RoutinesPanel panel &&
                _appVm.SelectedRoutine is { } selected && string.Equals(selected.Id, target.RoutineId, StringComparison.OrdinalIgnoreCase))
            {
                panel.SavedRoutinesListBox.ScrollIntoView(selected);
                panel.RecentRoutineActivity.Focus();
                panel.RecentRoutineActivity.BringIntoView(new Rect(0, 0, 1, 48));
                return;
            }
            MainContentScrollViewer.ScrollToTop();
            if (target.TabIndex == 3)
            {
                _settingsFindHighlightDismissed = false;
                SettingsSearchBox.Text = ResolveDiagnosticSearchQuery(target.SearchQuery, _appVm.Localization);
                ScheduleSettingsFind();
                SettingsSearchBox.Focus();
                SettingsSearchBox.SelectAll();
            }
        }, DispatcherPriority.Loaded);
    }

    internal static string ResolveDiagnosticSearchQuery(string? searchQuery, LocalizationService localization)
    {
        if (HotkeyDescriptors.TryGetBySearchQuery(searchQuery, out HotkeyDescriptor? descriptor) && descriptor!.SearchLabelUiKey != null)
        {
            string localized = localization[descriptor.SearchLabelUiKey];
            return descriptor.TrimSearchLabelColon ? localized.TrimEnd(':') : localized;
        }

        return searchQuery switch
        {
            "Global shortcuts" => localization["Ui_GlobalHotkeys"],
            "Log level" => localization["Settings_LogLabel"].TrimEnd(':'),
            "Redact sensitive log content" => localization["Settings_Redaction"],
            _ => searchQuery ?? string.Empty,
        };
    }

    private void FindSettings_CanExecute(object sender, CanExecuteRoutedEventArgs e)
    {
        var box = e.OriginalSource as TextBox ?? Keyboard.FocusedElement as TextBox;
        e.CanExecute = !_settingsFindDisposed && (box == null
            || !Interaction.GetBehaviors(box).OfType<HotkeyCaptureBehavior>().Any());
        e.Handled = true;
    }

    private void FindSettings_Executed(object sender, ExecutedRoutedEventArgs e)
    {
        _appVm.SelectedSettingsTabIndex = 3;
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (_settingsFindDisposed || !_appVm.IsSettingsTabActive) return;
            SettingsSearchBox.Focus();
            SettingsSearchBox.SelectAll();
        }, DispatcherPriority.Input);
        e.Handled = true;
    }

    private void SettingsSearch_TextChanged(object sender, TextChangedEventArgs e)
    {
        _settingsFindHighlightDismissed = false;
        ScheduleSettingsFind();
    }

    private void ScheduleSettingsFind()
    {
        _settingsFindWork?.Abort();
        _settingsFindWork = null;
        if (_settingsFindDisposed || Dispatcher.HasShutdownStarted) return;
        _settingsFindWork = Dispatcher.BeginInvoke(() =>
        {
            _settingsFindWork = null;
            ExecuteSettingsFind(revealMatch: !_settingsFindHighlightDismissed);
        }, DispatcherPriority.Loaded);
    }

    private void ExecuteSettingsFind(bool revealMatch)
    {
        if (_settingsFindDisposed || !_appVm.IsSettingsTabActive || DeviceTabControl.SelectedContent is not Views.SettingsPage scope) return;
        if (!string.IsNullOrWhiteSpace(SettingsSearchBox.Text)) scope.EnsureComplete();
        if (!ReferenceEquals(_settingsFindScope, scope))
        {
            _settingsFind?.Dispose();
            _settingsFind = new SettingsFindController(scope, MainContentScrollViewer);
            _settingsFindScope = scope;
        }
        _settingsFind!.Search(SettingsSearchBox.Text, revealMatch: revealMatch);
        UpdateSettingsFindStatus();
    }

    private void UpdateSettingsFindStatus()
    {
        SettingsSearchStatus.Text = string.IsNullOrWhiteSpace(SettingsSearchBox.Text) ? string.Empty
            : _settingsFind?.Status ?? _appVm.Localization["Settings_FindNoMatches"];
        PreviousSettingButton.IsEnabled = NextSettingButton.IsEnabled = _settingsFind?.HasMatches == true;
    }

    private void PreviousSetting_Click(object sender, RoutedEventArgs e) => MoveSettingsMatch(-1);
    private void NextSetting_Click(object sender, RoutedEventArgs e) => MoveSettingsMatch(1);

    private void MoveSettingsMatch(int direction)
    {
        if (_settingsFindDisposed || !_appVm.IsSettingsTabActive) return;
        _settingsFindHighlightDismissed = false;
        if (_settingsFindWork != null)
        {
            _settingsFindWork.Abort();
            _settingsFindWork = null;
            ExecuteSettingsFind(revealMatch: false);
        }
        _settingsFind?.Move(direction);
        UpdateSettingsFindStatus();
    }

    private void SettingsFind_UserInput(object sender, RoutedEventArgs e)
    {
        // Navigation needs the full tab order and scroll range, even on the first frame.
        if (!_settingsFindDisposed && DeviceTabControl?.SelectedContent is Views.SettingsPage { IsComplete: false } page
            && NeedsSettingsLayout(e))
            page.EnsureComplete();
        if (_settingsFindDisposed || _settingsFindHighlightDismissed
            || (_settingsFindWork == null && _settingsFind?.HasMatches != true)) return;
        for (DependencyObject? source = e.OriginalSource as DependencyObject; source != null;
            source = source is Visual ? VisualTreeHelper.GetParent(source) : LogicalTreeHelper.GetParent(source))
        {
            if (ReferenceEquals(source, SettingsSearchBox) || ReferenceEquals(source, PreviousSettingButton)
                || ReferenceEquals(source, NextSettingButton)) return;
        }
        _settingsFindHighlightDismissed = true;
        _settingsFind?.DismissHighlight();
    }

    private static bool NeedsSettingsLayout(RoutedEventArgs e) => e switch
    {
        MouseWheelEventArgs => true,
        MouseButtonEventArgs { OriginalSource: Visual source } => FindVisualAncestor<ScrollBar>(source) != null,
        KeyEventArgs { Key: Key.Tab } => (Keyboard.Modifiers & ModifierKeys.Control) == 0,
        KeyEventArgs { Key: Key.Down or Key.Up or Key.PageDown or Key.PageUp or Key.Home or Key.End } => true,
        _ => false,
    };

    private void SettingsSearch_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && SettingsSearchBox.Text.Length > 0)
        {
            SettingsSearchBox.Clear();
            e.Handled = true;
        }
        else if (e.Key is Key.Enter or Key.F3)
        {
            MoveSettingsMatch(Keyboard.Modifiers.HasFlag(ModifierKeys.Shift) ? -1 : 1);
            e.Handled = true;
        }
    }

    private void ResetSettingsFindForTabChange()
    {
        _settingsFindHighlightDismissed = true;
        _settingsFindWork?.Abort();
        _settingsFindWork = null;
        _settingsFind?.Clear();
        if (_appVm.IsSettingsTabActive)
        {
            if (!string.IsNullOrWhiteSpace(SettingsSearchBox.Text))
            {
                ScheduleSettingsFind();
            }

            if (!AppDataPaths.IsPortableDeployment())
            {
                Services.Updates.AppUpdateLauncher.WarmStageInBackground();
            }
        }
    }

    private void DisposeSettingsFind()
    {
        _settingsFindDisposed = true;
        CancelPendingHiddenTabTrim();
        _languagePresentationWork?.Abort();
        ReleaseSettingsFindResources();
    }

    private void ScheduleHiddenTabTrim()
    {
        CancelPendingHiddenTabTrim();
        if (_settingsFindDisposed || _allowCloseForRuntimeShutdown || Dispatcher.HasShutdownStarted)
        {
            return;
        }

        _hiddenTabTrimTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
        {
            Interval = HiddenTabTrimGraceDelay,
        };
        _hiddenTabTrimTimer.Tick += OnHiddenTabTrimTimerTick;
        _hiddenTabTrimTimer.Start();
    }

    private void OnHiddenTabTrimTimerTick(object? sender, EventArgs e)
    {
        CancelPendingHiddenTabTrim();
        if (!_settingsFindDisposed && !IsVisible)
        {
            _appVm.DiscardParkedMixerRows();
            TrimHiddenSettingsTab();
        }
    }

    private void CancelPendingHiddenTabTrim()
    {
        if (_hiddenTabTrimTimer == null) return;
        _hiddenTabTrimTimer.Stop();
        _hiddenTabTrimTimer.Tick -= OnHiddenTabTrimTimerTick;
        _hiddenTabTrimTimer = null;
    }

    private void ReleaseSettingsFindResources()
    {
        _settingsFindWork?.Abort();
        _settingsFindWork = null;
        _settingsFind?.Dispose();
        _settingsFind = null;
        _settingsFindScope = null;
    }

    internal void TrimHiddenSettingsTab()
    {
        CancelPendingHiddenTabTrim();
        if (_settingsFindDisposed) return;
        int selectedIndex = DeviceTabControl.SelectedIndex;
        // Preserve the active tab so hiding to tray while working in a tab keeps scroll/find state and instant restore.
        if (selectedIndex != 3)
        {
            ReleaseSettingsFindResources();
        }

        // Unload all inactive deferred tabs (Input=1, Routines=2, Settings=3) to reclaim visual trees while parked in tray.
        for (int index = 1; index <= 3 && index < DeviceTabControl.Items.Count; index++)
        {
            if (index != selectedIndex && DeviceTabControl.Items[index] is TabItem deferredTab)
            {
                DeferredTabContentBehavior.UnloadContent(deferredTab);
            }
        }
    }

    internal void RestoreVisibleDeferredTabs()
    {
        if (_settingsFindDisposed) return;
        if (DeviceTabControl.SelectedItem is TabItem selectedTab)
        {
            DeferredTabContentBehavior.EnsureContentLoaded(selectedTab);
        }
        if (_appVm.IsSettingsTabActive && !string.IsNullOrWhiteSpace(SettingsSearchBox.Text))
        {
            ScheduleSettingsFind();
        }
    }

    private DispatcherOperation? _languagePresentationWork;

    private void RefreshLocalizedSettingsPresentation()
    {
        _languagePresentationWork?.Abort();
        if (_settingsFindDisposed || Dispatcher.HasShutdownStarted) return;
        double offset = MainContentScrollViewer.VerticalOffset;
        bool atBottom = MainContentScrollViewer.ScrollableHeight > 0 && Math.Abs(offset - MainContentScrollViewer.ScrollableHeight) <= 1;
        int tab = _appVm.SelectedSettingsTabIndex;
        _settingsFindHighlightDismissed = true;
        if (_appVm.IsSettingsTabActive)
        {
            ScheduleSettingsFind();
            if (!AppDataPaths.IsPortableDeployment())
            {
                Services.Updates.AppUpdateLauncher.WarmStageInBackground();
            }
        }
        _languagePresentationWork = Dispatcher.BeginInvoke(() =>
        {
            _languagePresentationWork = null;
            if (_settingsFindDisposed || tab != _appVm.SelectedSettingsTabIndex) return;
            MainContentScrollViewer.UpdateLayout();
            MainContentScrollViewer.ScrollToVerticalOffset(atBottom ? MainContentScrollViewer.ScrollableHeight : Math.Min(offset, MainContentScrollViewer.ScrollableHeight));
        }, DispatcherPriority.Loaded);
    }
}
