using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AudioPilot.ViewModels;

namespace AudioPilot.Views;

public partial class SettingsShortcutsPanel : UserControl
{
    private Window? _hostWindow;

    public SettingsShortcutsPanel()
    {
        InitializeComponent();
        Loaded += OnLoaded;
        Unloaded += OnUnloaded;
        IsVisibleChanged += OnIsVisibleChanged;
    }

    private async void PlayerSection_IsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is true && DataContext is AppViewModel vm)
            await vm.SettingsEditor.RefreshPlayersAsync();
    }

    private async void RefreshPlayers_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is AppViewModel vm)
            await vm.SettingsEditor.RefreshPlayersAsync();
    }

    private void IncludeMidiPort_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is AppViewModel vm) vm.SettingsEditor.AddMidiInputRule(ignore: false);
    }

    private void IgnoreMidiPort_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is AppViewModel vm) vm.SettingsEditor.AddMidiInputRule(ignore: true);
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        DetachHostWindow();
        _hostWindow = Window.GetWindow(this);
        if (_hostWindow != null)
        {
            _hostWindow.Deactivated += OnHostWindowDeactivated;
            _hostWindow.PreviewKeyDown += OnHostWindowPreviewKeyDown;
        }
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        DetachHostWindow();
        CancelMidiVolumeLearn();
    }

    private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (e.NewValue is false)
        {
            CancelMidiVolumeLearn();
        }
    }

    private void OnHostWindowDeactivated(object? sender, EventArgs e) => CancelMidiVolumeLearn();

    private void OnHostWindowPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.Escape && Keyboard.Modifiers == ModifierKeys.None
            && DataContext is AppViewModel appVm && appVm.SettingsEditor.IsMidiVolumeLearning)
        {
            appVm.SettingsEditor.CancelMidiVolumeLearn();
            e.Handled = true;
        }
    }

    private void Indicators_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is AppViewModel vm && Window.GetWindow(this) is { } owner)
            vm.EditMidiIndicators(owner);
    }

    private async void Preset_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is AppViewModel vm && sender is Button { Tag: string action } button && Window.GetWindow(this) is { } owner)
            await vm.OpenPresetAsync(owner, action, button.DataContext as MidiVolumeMappingDraftViewModel);
    }

    private void MidiMappings_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        var list = (ListBox)sender;
        if (list.SelectedItem != null)
        {
            list.ScrollIntoView(list.SelectedItem);
        }
        else if (e.RemovedItems.Count > 0 && list.Items.Contains(e.RemovedItems[0]))
        {
            // Ctrl-click should not leave an existing mapping without an editor.
            list.SetCurrentValue(ListBox.SelectedItemProperty, e.RemovedItems[0]);
        }
    }

    private void OnMidiControlLostFocus(object sender, RoutedEventArgs e)
    {
        if (sender is FrameworkElement { DataContext: MidiVolumeMappingDraftViewModel draft })
        {
            draft.NormalizeControl();
        }
    }

    private void DetachHostWindow()
    {
        if (_hostWindow != null)
        {
            _hostWindow.Deactivated -= OnHostWindowDeactivated;
            _hostWindow.PreviewKeyDown -= OnHostWindowPreviewKeyDown;
            _hostWindow = null;
        }
    }

    private void CancelMidiVolumeLearn()
    {
        if (DataContext is AppViewModel appVm)
        {
            appVm.SettingsEditor.CancelMidiVolumeLearn();
        }
    }
}
