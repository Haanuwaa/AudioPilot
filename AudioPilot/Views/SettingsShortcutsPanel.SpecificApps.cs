using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;
using AudioPilot.Controls;
using AudioPilot.Localization;
using AudioPilot.ViewModels;
using Microsoft.Win32;

namespace AudioPilot.Views;

public partial class SettingsShortcutsPanel
{
    private void AddSpecificApp_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not AppViewModel vm || Window.GetWindow(this) is not { } owner) return;
        SpecificError.Visibility = Visibility.Collapsed;
        try
        {
            string target;
            if (sender == SpecificBrowse || sender is FrameworkElement { Tag: "MidiBrowse" })
            {
                var picker = new OpenFileDialog
                {
                    Title = vm.Localization["Routine_ExecutableTitle"],
                    Filter = vm.Localization["Routine_ExecutableFilter"],
                    CheckFileExists = true,
                    RestoreDirectory = true,
                };
                if (picker.ShowDialog(owner) != true) return;
                target = picker.FileName;
            }
            else if (sender == SpecificRunning || sender is FrameworkElement { Tag: "MidiRunning" })
            {
                var picker = new RunningAppPickerWindow(new RunningAppPickerViewModel([]),
                    token => Task.Run(() => RunningApplicationDiscovery.Discover(), token), loadOnOpen: true);
                LocalizationContext.SetService(picker, vm.Localization);
                if (DialogWindowHelper.ShowOwnedDialog(picker, owner) != true) return;
                target = picker.SelectedTargetPath;
            }
            else
            {
                var picker = new PackagedAppPickerWindow(new PackagedAppPickerViewModel([]),
                    () => Task.Run(() =>
                    {
                        AudioDeviceHelper.ClearPackagedAppInventoryCache();
                        return AudioDeviceHelper.GetInstalledPackagedApps();
                    }), initialLoad: () => Task.Run(AudioDeviceHelper.GetInstalledPackagedApps));
                LocalizationContext.SetService(picker, vm.Localization);
                if (DialogWindowHelper.ShowOwnedDialog(picker, owner) != true) return;
                target = picker.SelectedAppUserModelId;
            }
            if (sender is FrameworkElement { DataContext: MidiVolumeMappingDraftViewModel midi })
            {
                if (midi.IsApplicationTarget) midi.TargetAppName = target;
            }
            else FocusSpecificApp(vm.SettingsEditor.EditSpecificApp(target));
        }
        catch (Exception)
        {
            LocalizationContext.SetText(SpecificError, TextBlock.TextProperty, new("Ui_SpecificPickerError"));
            SpecificError.Visibility = Visibility.Visible;
            LiveStatus.Announce(SpecificError);
        }
    }

    internal void FocusSpecificApp(SpecificAppShortcutDraft? row)
    {
        SpecificAppsExpander.SetCurrentValue(Expander.IsExpandedProperty, true);
        if (row == null)
        {
            LocalizationContext.SetText(SpecificError, TextBlock.TextProperty, new("Validation_SpecificApps", SpecificAppBinding.MaxApps));
            SpecificError.Visibility = Visibility.Visible;
            SpecificError.BringIntoView();
            LiveStatus.Announce(SpecificError);
            return;
        }
        SpecificError.Visibility = Visibility.Collapsed;
        _ = Dispatcher.BeginInvoke(() =>
        {
            if (!IsVisible || SpecificRows.ItemContainerGenerator.ContainerFromItem(row) is not ContentPresenter presenter) return;
            presenter.ApplyTemplate();
            presenter.BringIntoView();
            if (SpecificRows.ItemTemplate.FindName("SpecificUp", presenter) is HotkeyCaptureBox capture)
                capture.CaptureTextBox.Focus();
        }, DispatcherPriority.Input);
    }

    private void RemoveSpecificApp_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not AppViewModel vm || sender is not Button { DataContext: SpecificAppShortcutDraft row }) return;
        vm.SettingsEditor.RemoveSpecificApp(row);
        SpecificError.Visibility = Visibility.Collapsed;
        SpecificRunning.Focus();
    }
}
