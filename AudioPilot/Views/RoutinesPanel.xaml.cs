using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.ViewModels;

namespace AudioPilot.Views;

public partial class RoutinesPanel : UserControl
{
    public RoutinesPanel() => InitializeComponent();

    private void ReviewConflict_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is not AppViewModel { HasSingleSelectedRoutine: true, SelectedRoutine: { } selected } vm) return;
        var peers = AppViewModelRoutineConflictHelper.FindConflictPeers(selected, vm.Routines);
        if (peers.Count == 0) return;
        if (peers.Count == 1)
        {
            SelectPeer(peers[0].Routine);
            return;
        }

        var menu = new ContextMenu { PlacementTarget = ReviewConflictButton, Placement = PlacementMode.Bottom };
        menu.SetResourceReference(StyleProperty, "AppContextMenuStyle");
        LocalizationService language = LocalizationContext.GetService(this);
        foreach (var peer in peers)
        {
            string description = peer.Describe(language);
            var item = new MenuItem { Header = new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap } };
            AutomationProperties.SetName(item, description);
            item.SetResourceReference(StyleProperty, "AppContextMenuItemStyle");
            item.Click += (_, _) => SelectPeer(peer.Routine);
            menu.Items.Add(item);
        }
        menu.IsOpen = true;
    }

    private void SelectPeer(AudioRoutine peer)
    {
        if (!SavedRoutinesListBox.Items.Contains(peer)) return;
        SavedRoutinesListBox.SetCurrentValue(ListBox.SelectedItemProperty, peer);
        SavedRoutinesListBox.ScrollIntoView(peer);
        SavedRoutinesListBox.Focus();
    }

    private async void ExportRoutine_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is AppViewModel { HasSingleSelectedRoutine: true, SelectedRoutine: { } routine } vm &&
            Window.GetWindow(this) is { } owner)
            await vm.OpenPresetAsync(owner, "ExportRoutine", routine: routine);
    }

    private void SavedRoutinesListBox_PreviewMouseRightButtonDown(object sender, MouseButtonEventArgs e)
    {
        if (MainWindow.TryGetRoutineListItemFromEventSource(e.OriginalSource, out ListBoxItem? item))
        {
            MainWindow.SelectRoutineListItem(item);
        }
    }

    private void SavedRoutinesListBox_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left
            || !MainWindow.TryGetRoutineListItemFromEventSource(e.OriginalSource, out ListBoxItem? item)
            || item?.DataContext is not AudioRoutine routine
            || sender is not ListBox { SelectedItems.Count: 1 }
            || DataContext is not AppViewModel viewModel
            || !viewModel.CanEditManagedList)
        {
            return;
        }

        viewModel.EditRoutine(routine, Window.GetWindow(this));
        e.Handled = true;
    }
}
