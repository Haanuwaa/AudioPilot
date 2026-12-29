using System.Globalization;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using AudioPilot.Localization;
using AudioPilot.Services.Obs;

namespace AudioPilot.Controls;

public partial class ObsConnectionPanel : UserControl
{
    private bool _busy;
    private ObsStatus? _lastStatus;

    public ObsConnectionPanel() => InitializeComponent();

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        ObsIntegration.Changed -= OnChanged;
        ObsIntegration.Changed += OnChanged;
        Refresh();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        ObsIntegration.Changed -= OnChanged;
        Password.Clear();
    }

    private void PasswordVisibilityChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (!(bool)e.NewValue) Password.Clear();
    }

    private void OnChanged() => Dispatcher.InvokeAsync(() =>
    {
        if (IsLoaded && !_busy) Refresh();
    });

    private void Refresh() => ShowConnection(ObsIntegration.Current, ObsIntegration.Port, ObsIntegration.Remembered);

    internal void ShowConnection(ObsSnapshot snapshot, int port, bool remembered)
    {
        bool enabled = snapshot.Status != ObsStatus.Disabled;
        bool connected = snapshot.Status == ObsStatus.Connected;
        bool configure = !enabled || snapshot.Status == ObsStatus.AuthenticationFailed;
        bool retry = enabled && !configure && !connected && snapshot.Status != ObsStatus.Connecting;
        string? status = snapshot.StatusKey;
        if (_lastStatus != snapshot.Status)
        {
            ShowText(Status, status);
            Error.Visibility = Visibility.Collapsed;
            Password.Clear();
            Port.Text = port.ToString(CultureInfo.InvariantCulture);
            Remember.IsChecked = remembered;
        }
        _lastStatus = snapshot.Status;
        ShowText(StreamState, !connected ? null : snapshot.Reconnecting ? "Obs_Reconnecting" : snapshot.Streaming ? "Obs_Streaming" : null);
        ShowText(RecordingState, !connected ? null : snapshot.Paused ? "Obs_Paused" : snapshot.Recording ? "Obs_Recording" : null);
        Setup.Visibility = Fields.Visibility = Connect.Visibility = configure ? Visibility.Visible : Visibility.Collapsed;
        Retry.Visibility = retry ? Visibility.Visible : Visibility.Collapsed;
        Disconnect.Visibility = enabled || remembered ? Visibility.Visible : Visibility.Collapsed;
        LocalizationContext.SetText(Disconnect, ContentProperty, new(remembered ? "Obs_Forget" : "Obs_Disconnect"));
    }

    private static void ShowText(TextBlock target, string? key)
    {
        if (key != null && target.Visibility == Visibility.Visible && target.Text == LocalizationContext.GetService(target)[key]) return;
        target.Visibility = key == null ? Visibility.Collapsed : Visibility.Visible;
        if (key == null) return;
        LocalizationContext.SetText(target, TextBlock.TextProperty, new(key));
        if (target.IsVisible && UIElementAutomationPeer.FromElement(target) is { } peer)
            peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private void FieldsKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None || e.IsRepeat ||
            (!Port.IsKeyboardFocused && !Password.IsKeyboardFocused)) return;
        e.Handled = true;
        ChangeConnection(Connect, e);
    }

    internal static bool TryPort(string text, out int port) =>
        int.TryParse(NumericDraft.Normalize(text), NumberStyles.None, CultureInfo.InvariantCulture, out port)
        && port is >= 1 and <= 65535;

    private Task? ConnectAsync()
    {
        if (!TryPort(Port.Text, out int port))
        {
            ShowText(Error, "Obs_InvalidPort");
            Port.Focus();
            Port.SelectAll();
            return null;
        }
        // Never bind the password or put it into the settings draft, including for validation.
        string password = Password.Password;
        Password.Clear();
        if (password.Length is 0 or > 1024 || password.Contains('\0'))
        {
            ShowText(Error, "Obs_InvalidPassword");
            Password.Focus();
            return null;
        }
        return ObsIntegration.ConnectAsync(port, password, Remember.IsChecked == true);
    }

    private async void ChangeConnection(object sender, RoutedEventArgs e)
    {
        if (_busy) return;
        ShowText(Error, null);
        _busy = true;
        bool credentialError = false;
        try
        {
            Task? operation = sender == Connect ? ConnectAsync()
                : sender == Retry ? ObsIntegration.RetryAsync() : ObsIntegration.DisconnectAsync();
            if (operation == null) return;
            if (!operation.IsCompleted) Fields.IsEnabled = Actions.IsEnabled = false;
            await operation;
        }
        catch (Exception ex) when (ex is InvalidOperationException or TypeInitializationException)
        {
            credentialError = true;
        }
        finally
        {
            _busy = false;
            Fields.IsEnabled = Actions.IsEnabled = true;
            if (IsLoaded) Refresh();
            if (credentialError) ShowText(Error, "Obs_CredentialError");
        }
    }
}
