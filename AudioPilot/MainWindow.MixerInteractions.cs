using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using AudioPilot.Models;
using AudioPilot.ViewModels;

namespace AudioPilot;

public partial class MainWindow
{
    private AudioSessionItem? _audioMenuItem;

    private async void MixerBalance_Click(object sender, RoutedEventArgs e) =>
        await _appVm.ShowMixBalanceAsync([.. _appVm.Mixer.Sessions.Where(static row => row.IsGroupSelected)]);

    private async void MixerGroups_Click(object sender, RoutedEventArgs e) => await _appVm.ShowAppGroupsAsync(this);

    private void VolumeMixer_MenuOpening(object sender, ContextMenuEventArgs e)
    {
        _audioMenuItem = e.OriginalSource is DependencyObject origin
            ? (ItemsControl.ContainerFromElement(VolumeMixer, origin) as ListBoxItem)?.Content as AudioSessionItem : null;
        if (e.CursorLeft < 0) _audioMenuItem ??= VolumeMixer.SelectedItem as AudioSessionItem;
        if (_audioMenuItem == null) { e.Handled = true; return; }
        MixerDeviceRouting.Visibility = _audioMenuItem.IsEndpoint ? Visibility.Visible : Visibility.Collapsed;
        MixerRoutine.Visibility = MixerActionSeparator.Visibility = _audioMenuItem.IsApplication ? Visibility.Visible : Visibility.Collapsed;
        MixerShortcuts.Visibility = MixerLower.Visibility = MixerStartingVolume.Visibility =
            _audioMenuItem is { IsApplication: true, IsInputRow: false } ? Visibility.Visible : Visibility.Collapsed;
        Localization.LocalizationContext.SetService(MixerAudioMenu, _appVm.Localization);
    }

    private async void MixerAction_Click(object sender, RoutedEventArgs e)
    {
        var item = _audioMenuItem;
        MixerAudioMenu.IsOpen = false;
        if (item != null) await _appVm.OpenMixerActionAsync(item,
            sender == MixerRoute ? MixerAppAction.Route : sender == MixerLower ? MixerAppAction.Lower :
            sender == MixerCycle ? MixerAppAction.Cycle : sender == MixerStartingVolume ? MixerAppAction.StartingVolume : MixerAppAction.Shortcuts);
    }

    internal void FocusTrayClicks()
    {
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (!_appVm.IsSettingsTabActive || DeviceTabControl.SelectedContent is not Views.SettingsPage page ||
                page.Children.OfType<Views.SettingsGeneralPanel>().FirstOrDefault() is not { } general) return;
            _appVm.SettingsTrayClicksExpanded = true;
            general.UpdateLayout();
            general.SettingsTrayLeftClickComboBox.BringIntoView();
            general.SettingsTrayLeftClickComboBox.Focus();
        }, DispatcherPriority.Loaded);
    }

    private void MixerAudioMenu_Closed(object sender, RoutedEventArgs e) => _audioMenuItem = null;
    private void MixerExplain_Click(object sender, RoutedEventArgs e) => ReviewMixerAudio(false);
    private void MixerChanges_Click(object sender, RoutedEventArgs e) => ReviewMixerAudio(true);
    private void MixerDeviceRouting_Click(object sender, RoutedEventArgs e) => ReviewMixerAudio(false, checkRouting: true);

    private void CheckRoutingExecuted(object sender, ExecutedRoutedEventArgs e)
    {
        if (e.Parameter is AudioSessionItem { IsApplication: true } item)
            _appVm.ShowAudioState(this, item, checkRouting: true);
    }

    private void ReviewMixerAudio(bool changes, bool checkRouting = false)
    {
        var item = _audioMenuItem;
        MixerAudioMenu.IsOpen = false;
        if (item != null) _appVm.ShowAudioState(this, item, changes, checkRouting: checkRouting);
    }

    private void VolumeMixer_UndoKey(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Z || Keyboard.Modifiers != ModifierKeys.Control || e.OriginalSource is not DependencyObject origin
            || origin is TextBox || ItemsControl.ContainerFromElement(VolumeMixer, origin) is not ListBoxItem { Content: AudioSessionItem row }) return;
        e.Handled = true;
        if (!e.IsRepeat) _appVm.ShowAudioState(this, row, true);
    }

    protected override void OnActivated(EventArgs e)
    {
        base.OnActivated(e);
        if (IsVisible && WindowState != WindowState.Minimized) _appVm.RefreshOpenMixerRoutingOnActivation();
    }

    private void MixerRoutingExpand_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not FrameworkElement { DataContext: AudioSessionItem item } button
            || item.IsRoutingExpanded || Dispatcher.HasShutdownStarted) return;
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (!_allowCloseForRuntimeShutdown && button.IsLoaded && button.IsVisible
                && ReferenceEquals(button.DataContext, item) && item.IsRoutingExpanded)
                (ItemsControl.ContainerFromElement(VolumeMixer, button) as FrameworkElement)?.BringIntoView();
        }, DispatcherPriority.Loaded);
    }

    private void MixerClearSelection_Click(object sender, RoutedEventArgs e)
    {
        RestoreMixerHeaderFocus();
    }

    private void MixerSelectionCheckBox_Click(object sender, RoutedEventArgs e)
    {
        if (_allowCloseForRuntimeShutdown || Dispatcher.HasShutdownStarted) return;
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (!_allowCloseForRuntimeShutdown && !_appVm.ActiveMixer.IsSelectingApplications)
                RestoreMixerHeaderFocus();
        }, DispatcherPriority.Input);
    }

    private void RestoreMixerHeaderFocus()
    {
        if (_allowCloseForRuntimeShutdown || VolumeMixer == null || !VolumeMixer.IsVisible) return;
        Button? target = FindVisualDescendant<Button>(VolumeMixer, static button => button.Name == "MixerSelectAppsButton" && button.IsVisible && button.IsEnabled);
        target?.Focus();
    }

    private static T? FindVisualDescendant<T>(DependencyObject root, Func<T, bool> predicate) where T : DependencyObject
    {
        int count = System.Windows.Media.VisualTreeHelper.GetChildrenCount(root);
        for (int i = 0; i < count; i++)
        {
            DependencyObject child = System.Windows.Media.VisualTreeHelper.GetChild(root, i);
            if (child is T match && predicate(match)) return match;
            if (FindVisualDescendant(child, predicate) is { } nested) return nested;
        }
        return null;
    }

    private void MixerApplicationName_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
    {
        if ((Keyboard.Modifiers & ModifierKeys.Control) == 0 || !_appVm.ActiveMixer.CanGroupApplications || sender is not FrameworkElement { DataContext: AudioSessionItem item }) return;
        _appVm.ActiveMixer.ToggleApplicationSelection(item);
        e.Handled = true;
    }

    private void MixerApplicationName_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Space || (Keyboard.Modifiers & ModifierKeys.Control) == 0 || !_appVm.ActiveMixer.CanGroupApplications || sender is not FrameworkElement { DataContext: AudioSessionItem item }) return;
        if (!e.IsRepeat) _appVm.ActiveMixer.ToggleApplicationSelection(item);
        e.Handled = true;
    }

    internal Func<ModifierKeys> ReadEscapeModifiers { get; set; } = static () => Keyboard.Modifiers;

    protected override void OnKeyDown(KeyEventArgs e)
    {
        base.OnKeyDown(e);
        if (e.Handled || e.Key != Key.Escape || ReadEscapeModifiers() != ModifierKeys.None) return;

        if (_appVm.AudioTesting.StopCommand.CanExecute(null))
        {
            _appVm.AudioTesting.StopCommand.Execute(null);
            e.Handled = true;
            return;
        }

        if (_appVm.ClearMixerSelectionIfAny())
        {
            e.Handled = true;
            return;
        }

        if (_appVm.MinimizeCommand.CanExecute(null))
        {
            _appVm.MinimizeCommand.Execute(null);
            e.Handled = true;
        }
    }
}
