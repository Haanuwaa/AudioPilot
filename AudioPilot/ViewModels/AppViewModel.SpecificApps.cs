using System.Windows;
using System.Windows.Threading;
using AudioPilot.Views;

namespace AudioPilot.ViewModels;

public partial class AppViewModel
{
    internal async Task EditSpecificAppShortcutsAsync(string target)
    {
        if (!await ShowWindowAsync(MainWindowOpenTarget.Settings, cancellationToken: ShutdownToken) || IsRuntimeShutdownRequested) return;
        if (Application.Current?.MainWindow is not MainWindow main || !ReferenceEquals(main.DataContext, this)) return;
        await main.Dispatcher.InvokeAsync(() =>
        {
            if (!IsSettingsTabActive || IsRuntimeShutdownRequested || main.DeviceTabControl.SelectedContent is not SettingsPage page) return;
            page.EnsureComplete();
            page.Children.OfType<SettingsShortcutsPanel>().Single().FocusSpecificApp(SettingsEditor.EditSpecificApp(target));
        }, DispatcherPriority.Loaded);
    }
}
