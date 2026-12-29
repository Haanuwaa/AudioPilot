using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AudioPilot.Constants;
using AudioPilot.Localization;
using AudioPilot.Services.Browser;

namespace AudioPilot.Controls;

public partial class BrowserConnectionPanel : UserControl
{
    private BrowserConnection _connection;
    private bool _elevated;

    public BrowserConnectionPanel()
    {
        InitializeComponent();
        Players.FocusFallback = FocusConnection;
        Players.SharingChanged += sharing =>
        {
            if (_connection != BrowserConnection.Enabled) return;
            bool wasConnected = Connected.Visibility == Visibility.Visible;
            if (sharing && Setup.IsKeyboardFocusWithin) FocusConnection();
            UpdateConnection(sharing);
            if (sharing != wasConnected) LiveStatus.Announce(sharing ? Connected : Waiting);
        };
    }

    private void FocusConnection()
    {
        if (RefreshButton.IsVisible) RefreshButton.Focus();
        else if (Connection.IsVisible) Connection.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
    }

    private void OnLoaded(object sender, RoutedEventArgs e) => ShowConnection(BrowserRegistration.Current());

    // Store availability can change independently of the installed app. Only an
    // explicit click opens setup. No remote configuration or browser profile scan.
    internal Uri? ExtensionLink(object sender)
    {
        string? page = sender == Privacy ? "browser-privacy.html" :
            sender == ChromiumStore ? "browser.html#chrome" :
            sender == FirefoxStore ? "browser.html#firefox" : null;
        return page == null ? null : new Uri(AppConstants.Links.WebsiteFor(LocalizationContext.GetService(this)) + page);
    }

    private void LinkKeyDown(object sender, KeyEventArgs e) => MainWindow.HandleProjectLinkPreviewKeyDown(sender, e);

    private void OpenExtensionLink(object sender, RoutedEventArgs e)
    {
        if (!Setup.IsVisible || Window.GetWindow(this) is not MainWindow window || ExtensionLink(sender) is not { } link) return;
        LinkError.Visibility = window.OpenProjectLink(link) ? Visibility.Collapsed : Visibility.Visible;
        LiveStatus.Announce(LinkError);
    }

    private void ChangeConnection(object sender, RoutedEventArgs e)
    {
        bool hadFocus = sender is Button { IsKeyboardFocused: true };
        ShowConnection(BrowserRegistration.Current(sender == RefreshButton ? null : sender == EnableButton));
        if (hadFocus && sender is Button { IsVisible: false })
            (EnableButton.IsVisible ? EnableButton : DisableButton.IsVisible ? DisableButton : RefreshButton).Focus();
        LiveStatus.Announce(_connection switch
        {
            BrowserConnection.Enabled => Connected.IsVisible ? Connected : ElevationWarning.IsVisible ? ElevationWarning : Waiting,
            BrowserConnection.Off => Off,
            BrowserConnection.Partial => Incomplete,
            BrowserConnection.Conflict or BrowserConnection.Mixed => Conflict,
            _ => Failed,
        });
    }

    internal void ShowConnection(BrowserConnection state) =>
        ShowConnection(state, state == BrowserConnection.Enabled && SingleInstanceHelper.IsCurrentProcessElevated);

    internal void ShowConnection(BrowserConnection state, bool elevated)
    {
        _elevated = elevated;
        _connection = state;
        PortableHelp.Visibility = state == BrowserConnection.Hidden && AppDataPaths.IsPortableDeployment()
            ? Visibility.Visible : Visibility.Collapsed;
        Connection.Visibility = state == BrowserConnection.Hidden ? Visibility.Collapsed : Visibility.Visible;
        if (state == BrowserConnection.Hidden)
        {
            LinkError.Visibility = Visibility.Collapsed;
            ElevationWarning.Visibility = Visibility.Collapsed;
            return;
        }
        bool canEnable = state is BrowserConnection.Off or BrowserConnection.Partial;
        bool canDisable = state is BrowserConnection.Enabled or BrowserConnection.Partial or BrowserConnection.Mixed or BrowserConnection.Damaged;
        Off.Visibility = state == BrowserConnection.Off ? Visibility.Visible : Visibility.Collapsed;
        Incomplete.Visibility = state == BrowserConnection.Partial ? Visibility.Visible : Visibility.Collapsed;
        Conflict.Visibility = state is BrowserConnection.Conflict or BrowserConnection.Mixed ? Visibility.Visible : Visibility.Collapsed;
        Failed.Visibility = state is BrowserConnection.Unavailable or BrowserConnection.Damaged ? Visibility.Visible : Visibility.Collapsed;
        Consent.Visibility = EnableButton.Visibility = canEnable ? Visibility.Visible : Visibility.Collapsed;
        DisableButton.Visibility = canDisable ? Visibility.Visible : Visibility.Collapsed;
        UpdateConnection(BrowserHub.Tabs.Count > 0);
    }

    private void UpdateConnection(bool sharing)
    {
        bool enabled = _connection == BrowserConnection.Enabled;
        Waiting.Visibility = enabled && !sharing ? Visibility.Visible : Visibility.Collapsed;
        Connected.Visibility = enabled && sharing ? Visibility.Visible : Visibility.Collapsed;
        ElevationWarning.Visibility = enabled && !sharing && _elevated ? Visibility.Visible : Visibility.Collapsed;
        bool waiting = enabled && !sharing && !_elevated;
        bool showSetup = waiting || _connection == BrowserConnection.Off;
        // Explain sharing before opt-in and pinning only once the host is ready.
        Instructions.Visibility = waiting ? Visibility.Visible : Visibility.Collapsed;
        Permissions.Visibility = !waiting && DisableButton.Visibility == Visibility.Visible ? Visibility.Visible : Visibility.Collapsed;
        Setup.Visibility = showSetup ? Visibility.Visible : Visibility.Collapsed;
        if (!showSetup) LinkError.Visibility = Visibility.Collapsed;
    }
}
