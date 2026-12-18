using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AudioPilot.Constants;
using AudioPilot.Services.Browser;

namespace AudioPilot.Controls;

public partial class BrowserPlayerPanel : UserControl
{
    private sealed record Option(string Id, string Site, string Title, string Browser)
    {
        public string Label { get; } = Site + (Browser.Length == 0 ? "" : $" · {Browser}") + (Title.Length == 0 ? "" : $" · {Title}");
    }

    private static bool LabelsChanged(Option[] options, IReadOnlyList<BrowserTab> tabs)
    {
        for (int i = 0; i < options.Length; i++)
            if (options[i].Id != tabs[i].Id || options[i].Site != tabs[i].Site || options[i].Title != tabs[i].Title || options[i].Browser != tabs[i].Browser) return true;
        return false;
    }

    private BrowserConnection _connection;
    private bool _elevated;
    private int _pending;
    private bool _busy;
    private string? _lastPin;
    private long _revision;
    public bool Compact { get; set; }

    // Store availability can change independently of the installed app. Only an
    // explicit click opens setup. No remote configuration or browser profile scan.
    private static readonly Uri PrivacyNotice = new(AppConstants.Links.WebsiteUrl + "browser-privacy.html");
    private static readonly Uri ChromeSetup = new(AppConstants.Links.WebsiteUrl + "browser.html#chrome");
    private static readonly Uri FirefoxSetup = new(AppConstants.Links.WebsiteUrl + "browser.html#firefox");

    public BrowserPlayerPanel() => InitializeComponent();

    internal Uri? ExtensionLink(object sender) =>
        sender == Privacy ? PrivacyNotice :
        sender == ChromiumStore ? ChromeSetup :
        sender == FirefoxStore ? FirefoxSetup : null;

    private void LinkKeyDown(object sender, KeyEventArgs e) => MainWindow.HandleProjectLinkPreviewKeyDown(sender, e);

    private void OpenExtensionLink(object sender, RoutedEventArgs e)
    {
        if (!Setup.IsVisible || Window.GetWindow(this) is not MainWindow window || ExtensionLink(sender) is not { } link) return;
        LinkError.Visibility = window.OpenProjectLink(link) ? Visibility.Collapsed : Visibility.Visible;
    }

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        BrowserHub.Changed -= OnChanged;
        BrowserHub.Changed += OnChanged;
        if (Compact) Body.Margin = new Thickness(0, 6, 0, 5);
        else ShowConnection(BrowserRegistration.Current());
        Help.Visibility = Compact ? Visibility.Collapsed : Visibility.Visible;
        Refresh();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        BrowserHub.Changed -= OnChanged;
        Targets.ItemsSource = null;
        TargetName.Text = "";
        _lastPin = null;
    }

    private void OnChanged()
    {
        if (Interlocked.Exchange(ref _pending, 1) != 0) return;
        Dispatcher.InvokeAsync(() =>
        {
            Volatile.Write(ref _pending, 0);
            if (IsLoaded) Refresh();
        });
    }

    private void ChangeConnection(object sender, RoutedEventArgs e)
    {
        ShowConnection(BrowserRegistration.Current(sender == RefreshButton ? null : sender == EnableButton));
    }

    internal void ShowConnection(BrowserConnection state) =>
        ShowConnection(state, state == BrowserConnection.Enabled && SingleInstanceHelper.IsCurrentProcessElevated);

    internal void ShowConnection(BrowserConnection state, bool elevated)
    {
        _elevated = elevated;
        _connection = state;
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

    private void Refresh()
    {
        var tabs = BrowserHub.Tabs;
        if (_connection == BrowserConnection.Enabled) UpdateConnection(tabs.Count > 0);
        var (pin, revision) = BrowserHub.CapturePin();
        _revision = revision;
        Body.Visibility = tabs.Count == 0 && pin == null ? Visibility.Collapsed : Visibility.Visible;
        ClearButton.Visibility = pin == null ? Visibility.Collapsed : Visibility.Visible;
        Targets.Visibility = tabs.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        string? selected = _lastPin != pin && pin != null ? pin : (Targets.SelectedItem as Option)?.Id;
        _lastPin = pin;
        var options = Targets.ItemsSource as Option[] ?? [];
        bool initial = options.Length == 0 && pin == null;
        // Position reports do not require rebuilding the dropdown or dropping keyboard focus.
        if (options.Length != tabs.Count || LabelsChanged(options, tabs))
        {
            options = [.. tabs.Select(tab => new Option(tab.Id, tab.Site, tab.Title, tab.Browser))];
            Targets.ItemsSource = options;
        }
        var match = options.FirstOrDefault(x => x.Id == pin);
        bool native = pin?.StartsWith("app:", StringComparison.Ordinal) == true;
        Unavailable.Visibility = !native && match == null ? Visibility.Visible : Visibility.Collapsed;
        TargetName.Text = native ? ViewModels.MediaPlayerOption.NameFor(pin![4..]) : match?.Label ?? "";
        int index = Array.FindIndex(options, item => item.Id == selected);
        // A vanished selection must not silently redirect the next mute or pin click.
        Targets.SelectedIndex = initial && options.Length != 0 ? 0 : index;
        UpdateButtons();
    }

    private void OnExpansion(object sender, RoutedEventArgs e)
    {
        if (ReferenceEquals(e.OriginalSource, Section)) UpdateButtons();
    }

    private void OnSelection(object sender, SelectionChangedEventArgs e)
    {
        if (IsLoaded) { Error.Visibility = Visibility.Collapsed; UpdateButtons(); }
    }

    private BrowserTab? Selected => Targets.SelectedItem is Option item
        ? BrowserHub.Tabs.FirstOrDefault(tab => tab.Id == item.Id) : null;

    private void UpdateButtons()
    {
        var tab = Selected;
        string? pin = BrowserHub.Pin;
        bool selectedPin = tab != null && tab.Id == pin;
        bool showBadge = selectedPin && Section.IsExpanded;
        PinBadge.Visibility = showBadge ? Visibility.Visible : Visibility.Collapsed;
        Active.Visibility = pin == null || showBadge ? Visibility.Collapsed : Visibility.Visible;
        PinButton.Visibility = tab != null && !selectedPin ? Visibility.Visible : Visibility.Collapsed;
        MuteButton.Visibility = tab?.Muted == false ? Visibility.Visible : Visibility.Collapsed;
        UnmuteButton.Visibility = tab?.Muted == true ? Visibility.Visible : Visibility.Collapsed;
        MuteButton.IsEnabled = UnmuteButton.IsEnabled = !_busy;
    }

    private void PinClick(object sender, RoutedEventArgs e)
    {
        if (Selected is { } tab && !BrowserHub.TrySetTabPin(_revision, tab.Id)) Refresh();
    }

    private void ClearClick(object sender, RoutedEventArgs e)
    {
        if (!BrowserHub.TrySetTabPin(_revision, null)) Refresh();
    }

    private async void MuteClick(object sender, RoutedEventArgs e)
    {
        if (_busy || Selected is not { } tab) return;
        _busy = true;
        UpdateButtons();
        using var timeout = new CancellationTokenSource(2500);
        bool ok;
        try { ok = await BrowserHub.SendAsync(tab.Id, sender == MuteButton ? "mute" : "unmute", 0, timeout.Token); }
        catch (OperationCanceledException) { ok = false; }
        finally { _busy = false; }
        if (!IsLoaded) return;
        Refresh();
        Error.Visibility = !ok && Selected?.Id == tab.Id ? Visibility.Visible : Visibility.Collapsed;
    }
}
