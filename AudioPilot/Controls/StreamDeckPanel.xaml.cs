using System.ComponentModel;
using System.Diagnostics;
using System.IO;
using System.Windows;
using System.Windows.Controls;
using AudioPilot.Localization;

namespace AudioPilot.Controls;

public partial class StreamDeckPanel : UserControl
{
    private const string Package = "com.haanuwaa.audiopilot.streamDeckPlugin";
    private static string PackagePath => Path.Combine(AppContext.BaseDirectory, Package);
    private StreamDeckSetup? _setup;
    private StreamDeckSetup.State? _shown;

    public StreamDeckPanel() => InitializeComponent();

    private void OnExpanded(object sender, RoutedEventArgs e) => Refresh(sender, e);

    private void Refresh(object sender, RoutedEventArgs e)
    {
        Open.IsEnabled = File.Exists(PackagePath);
        PackageError.Visibility = Open.IsEnabled ? Visibility.Collapsed : Visibility.Visible;
        _setup ??= new StreamDeckSetup(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData),
            AppContext.BaseDirectory, Environment.GetEnvironmentVariable("AUDIOPILOT_CLI"));
        ShowState(_setup.Read());
        LiveStatus.Announce(PackageError.IsVisible ? PackageError : Status);
    }

    internal void ShowState(StreamDeckSetup.State state)
    {
        _shown = state;
        Location.Text = state.Path;
        Location.Visibility = state.Path.Length > 0 ? Visibility.Visible : Visibility.Collapsed;
        LocalizationContext.SetText(Status, TextBlock.TextProperty, new(state.Message));
        Link.Visibility = state.CanLink ? Visibility.Visible : Visibility.Collapsed;
        Undo.Visibility = state.CanUndo ? Visibility.Visible : Visibility.Collapsed;
    }

    private void ChangeLink(object sender, RoutedEventArgs e)
    {
        if (_setup == null || _shown == null) return;
        bool hadFocus = sender is Button { IsKeyboardFocused: true };
        ShowState(_setup.Change(_shown, sender == Link));
        if (hadFocus && _shown.CanUndo) Undo.Focus();
        else if (hadFocus && _shown.CanLink) Link.Focus();
        LiveStatus.Announce(Status);
    }

    private void OpenPackage(object sender, RoutedEventArgs e)
    {
        try
        {
            bool folder = sender == Folder;
            if (!folder && !File.Exists(PackagePath)) { Refresh(sender, e); return; }
            Process.Start(new ProcessStartInfo(folder ? AppContext.BaseDirectory : PackagePath) { UseShellExecute = true })?.Dispose();
            Refresh(sender, e);
        }
        catch (Exception ex) when (ex is Win32Exception or InvalidOperationException or IOException or UnauthorizedAccessException)
        {
            PackageError.Visibility = Visibility.Visible;
            LiveStatus.Announce(PackageError);
        }
    }
}
