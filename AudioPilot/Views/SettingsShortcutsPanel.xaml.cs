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
