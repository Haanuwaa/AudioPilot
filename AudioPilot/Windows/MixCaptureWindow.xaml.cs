using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using AudioPilot.Localization;
using AudioPilot.ViewModels;

namespace AudioPilot;

internal partial class MixCaptureWindow : Window
{
    private MixerAppIconProvider? _icons;

    internal MixCaptureWindow(LocalizationService language)
    {
        LocalizationContext.SetService(this, language);
        InitializeComponent();
        MainWindowInteractionHelper.AttachBackgroundFocusReset(this);
    }

    internal void ShowSelection(RoutineMixSelection? selection, Func<uint, long?, ImageSource?>? readIcon = null)
    {
        if (selection == null)
        {
            LocalizationContext.SetText(Status, TextBlock.TextProperty, new("Mix_Failed"));
            return;
        }
        DataContext = selection;
        Options.Visibility = Visibility.Visible;
        Status.Visibility = Visibility.Collapsed;
        DevicesExpander.IsExpanded = !selection.HasSelectableApps;
        if (selection.Apps.Any(static row => row.App.IconSource.HasValue))
        {
            _icons = new(readIcon);
            _ = LoadIconsAsync(selection, _icons);
        }
    }

    // Keep at most two requests outstanding, even when the snapshot exceeds the rule limit.
    private async Task LoadIconsAsync(RoutineMixSelection selection, MixerAppIconProvider provider)
    {
        int next = 0;
        await Task.WhenAll(ReadAsync(), ReadAsync());

        async Task ReadAsync()
        {
            while (next < selection.Apps.Count && _icons == provider)
            {
                var row = selection.Apps[next++];
                if (row.App.IconSource is not { } source) continue;
                var pending = provider.GetProcessIconAsync(source.Pid, source.Started);
                if (pending == null) continue;
                var icon = await pending;
                if (_icons == provider) row.Icon = icon;
            }
        }
    }

    protected override void OnClosed(EventArgs e)
    {
        _icons?.Dispose();
        _icons = null;
        base.OnClosed(e);
    }

    private void Footer_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        if (!e.WidthChanged) return;
        bool narrow = e.NewSize.Width < 450;
        DockPanel.SetDock(Count, narrow ? Dock.Top : Dock.Left);
        Count.Margin = narrow ? new Thickness(0, 0, 0, 6) : new Thickness(0, 0, 8, 0);
    }

    private void ToggleApps_Click(object sender, RoutedEventArgs e) =>
        (DataContext as RoutineMixSelection)?.ToggleApps();

    private void Review_Click(object sender, RoutedEventArgs e)
    {
        if (DataContext is RoutineMixSelection { CanContinue: true }) DialogResult = true;
    }
}
