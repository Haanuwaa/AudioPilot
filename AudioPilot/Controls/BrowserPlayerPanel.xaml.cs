using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AudioPilot.Localization;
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

    private int _pending;
    private bool _busy;
    private bool _presentedTabs;
    private string? _lastPin;
    private long _revision;
    private BrowserControls? _shownControls;
    public bool Compact { get; set; }

    internal event Action<bool>? SharingChanged;
    internal Action? FocusFallback { get; set; }

    public BrowserPlayerPanel() => InitializeComponent();

    private void OnLoaded(object sender, RoutedEventArgs e)
    {
        BrowserHub.Changed -= OnChanged;
        BrowserHub.Changed += OnChanged;
        if (Compact) Body.Margin = new Thickness(0, 6, 0, 5);
        Help.Visibility = Compact ? Visibility.Collapsed : Visibility.Visible;
        Refresh();
    }

    private void OnUnloaded(object sender, RoutedEventArgs e)
    {
        BrowserHub.Changed -= OnChanged;
        Targets.ItemsSource = null;
        TargetName.Text = "";
        _lastPin = null;
        _presentedTabs = false;
        Error.Visibility = Visibility.Collapsed;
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

    private void Refresh()
    {
        var tabs = BrowserHub.Tabs;
        var (pin, revision) = BrowserHub.CapturePin();
        _revision = revision;
        // Move focus before WPF hides the old target. Never redirect a keystroke to a mute or pin action.
        if (Body.IsKeyboardFocusWithin)
        {
            if (tabs.Count == 0 && pin == null) FocusFallback?.Invoke();
            else if (tabs.Count == 0 && (Targets.IsKeyboardFocusWithin || PinButton.IsKeyboardFocused ||
                MuteButton.IsKeyboardFocused || UnmuteButton.IsKeyboardFocused))
                Section.MoveFocus(new TraversalRequest(FocusNavigationDirection.First));
            else if (pin == null && ClearButton.IsKeyboardFocused) Targets.Focus();
        }
        Body.Visibility = tabs.Count == 0 && pin == null ? Visibility.Collapsed : Visibility.Visible;
        ClearButton.Visibility = pin == null ? Visibility.Collapsed : Visibility.Visible;
        Targets.Visibility = tabs.Count == 0 ? Visibility.Collapsed : Visibility.Visible;
        bool pinChanged = _lastPin != pin;
        string? selected = pinChanged && pin != null ? pin : (Targets.SelectedItem as Option)?.Id;
        _lastPin = pin;
        var options = Targets.ItemsSource as Option[] ?? [];
        if ((options.Length > 0) != (tabs.Count > 0)) SharingChanged?.Invoke(tabs.Count > 0);
        bool initial = !_presentedTabs && pin == null;
        _presentedTabs |= tabs.Count > 0;
        // Position reports do not require rebuilding the dropdown or dropping keyboard focus.
        if (options.Length != tabs.Count || LabelsChanged(options, tabs))
        {
            options = [.. tabs.Select(tab => new Option(tab.Id, tab.Site, tab.Title, tab.Browser))];
            Targets.ItemsSource = options;
        }
        var match = options.FirstOrDefault(x => x.Id == pin);
        bool native = pin?.StartsWith("app:", StringComparison.Ordinal) == true;
        Unavailable.Visibility = !native && match == null ? Visibility.Visible : Visibility.Collapsed;
        if (!native) TargetName.Text = match?.Label ?? "";
        else if (pinChanged)
        {
            string id = pin![4..];
            TargetName.Text = ViewModels.MediaPlayerOption.NameFor(id);
            if (BrowserMediaSourceResolver.IsOpaquePlayerId(id) &&
                BrowserMediaSourceResolver.Installed.InstallationName(id, allowDiscovery: false) == null)
                _ = ResolvePinnedBrowserAsync(pin, id);
        }
        int index = Array.FindIndex(options, item => item.Id == selected);
        // A vanished selection must not silently redirect the next mute or pin click.
        Targets.SelectedIndex = initial && options.Length != 0 ? 0 : index;
        UpdateButtons();
    }

    private async Task ResolvePinnedBrowserAsync(string pin, string id)
    {
        // A media shortcut can pin a Windows player before Settings or Now playing has discovered its name.
        try
        {
            var name = await Task.Run(() => BrowserMediaSourceResolver.Installed.InstallationName(id, allowDiscovery: true))
                .WaitAsync(TimeSpan.FromSeconds(2));
            if (name != null && IsLoaded && _lastPin == pin) TargetName.Text = name;
        }
        catch (TimeoutException) { /* Retain the abbreviated label. */ }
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
        if (tab?.Controls != _shownControls)
        {
            _shownControls = tab?.Controls;
            PlayerControls.Visibility = _shownControls == null ? Visibility.Collapsed : Visibility.Visible;
            if (_shownControls is { } controls)
                LocalizationContext.SetPresentation(PlayerControls, TextBlock.TextProperty, loc =>
                {
                    if (controls == BrowserControls.None) return loc["Browser_MuteOnly"];
                    List<string> items = [loc["Browser_PlayPause"]];
                    if (controls.HasFlag(BrowserControls.Seek)) items.Add(loc["Ui_Seek"]);
                    if (controls.HasFlag(BrowserControls.Previous)) items.Add(loc["Overlay_PreviousTrack"]);
                    if (controls.HasFlag(BrowserControls.Next)) items.Add(loc["Overlay_NextTrack"]);
                    return string.Join(" · ", items);
                });
        }
        string? pin = BrowserHub.Pin;
        bool selectedPin = tab != null && tab.Id == pin;
        if ((PinButton.IsKeyboardFocused && (tab == null || selectedPin)) ||
            (MuteButton.IsKeyboardFocused && (_busy || tab?.Muted != false)) ||
            (UnmuteButton.IsKeyboardFocused && (_busy || tab?.Muted != true)))
            Targets.Focus();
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
