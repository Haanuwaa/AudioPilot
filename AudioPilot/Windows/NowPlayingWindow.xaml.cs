using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using AudioPilot.Controls;
using AudioPilot.Localization;
using AudioPilot.Services.Browser;
using AudioPilot.ViewModels;

namespace AudioPilot;

internal partial class NowPlayingWindow : Window
{
    private readonly NowPlayingSource _source = new();
    private readonly CancellationTokenSource _lifetime = new();
    private readonly DispatcherTimer _refresh;
    private readonly Func<MediaPlayerPreference> _preference;
    private readonly Func<decimal> _step;
    private readonly LocalizationService _text;
    private PlayerView? _view;
    private long? _choiceRevision;
    private bool _updating, _reading, _sending, _closing;
    private long _feedbackUntil;
    private int _generation;
    private decimal _shownStep;

    internal NowPlayingWindow(LocalizationService text, Func<MediaPlayerPreference> preference, Func<decimal> step)
    {
        _preference = preference;
        _step = step;
        _text = text;
        LocalizationContext.SetService(this, text);
        InitializeComponent();
        _refresh = new(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromSeconds(1) };
        _refresh.Tick += Refresh;
        Players.DropDownClosed += (_, _) => { if (_view == null) Refresh(null, EventArgs.Empty); };
        var previous = QuickDevicePickerWindow.GetForegroundWindow();
        SourceInitialized += (_, _) => QuickPanelPlacement.Position(this, previous, 386, 284);
        Loaded += (_, _) =>
        {
            if (_closing) return;
            _refresh.Start();
            Refresh(null, EventArgs.Empty);
        };
        Deactivated += OnWindowDeactivated;
        Closed += (_, _) =>
        {
            _closing = true;
            _refresh.Stop();
            _refresh.Tick -= Refresh;
            _lifetime.Cancel();
            _lifetime.Dispose();
        };
        Render(null);
        Track.Text = text["NowPlaying_Loading"];
    }

    internal bool IsPinned => KeepOpen.IsChecked == true;

    protected override void OnClosing(System.ComponentModel.CancelEventArgs e)
    {
        // Destroying an active HWND can deactivate it before Closed. Never re-enter Close.
        _closing = true;
        base.OnClosing(e);
        if (e.Cancel) _closing = false;
    }

    private void OnWindowDeactivated(object? sender, EventArgs e)
    {
        if (_closing || IsPinned) return;
        if (!Players.IsDropDownOpen) { Close(); return; }
        // Let the popup finish handling the click before deciding whether focus left the panel.
        _ = Dispatcher.InvokeAsync(() =>
        {
            if (!_closing && !IsActive && !IsPinned && !Players.IsDropDownOpen) Close();
        }, DispatcherPriority.Background);
    }

    protected override void OnPreviewKeyDown(KeyEventArgs e)
    {
        if (!_closing && !Players.IsDropDownOpen)
        {
            if (e.Key == Key.Escape)
            {
                e.Handled = true;
                if (!e.IsRepeat && !InfoPopupService.Instance.TryDismissKeyboardHelp(this)) Close();
                return;
            }
            if (e.Key == Key.P && Keyboard.Modifiers == ModifierKeys.Control)
            {
                e.Handled = true;
                if (!e.IsRepeat) KeepOpen.IsChecked = !IsPinned;
                return;
            }
        }
        base.OnPreviewKeyDown(e);
    }

    private void Dismiss(object sender, RoutedEventArgs e)
    {
        if (!_closing) Close();
    }

    private void DragHeader(object sender, MouseButtonEventArgs e)
    {
        if (e.LeftButton == MouseButtonState.Pressed) DragMove();
    }

    // Keep the displayed target stable between button press and release.
    private bool IsInteracting => Players.IsDropDownOpen || Toggle.IsPressed || Previous.IsPressed ||
        Next.IsPressed || Back.IsPressed || Forward.IsPressed;

    private async void Refresh(object? sender, EventArgs e)
    {
        if (_closing || _reading || _sending || !IsVisible || IsInteracting || _lifetime.IsCancellationRequested) return;
        _reading = true;
        int generation = _generation;
        var token = _lifetime.Token;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(2000);
            var preference = _preference();
            var deadline = limit.Token;
            var view = await Task.Run(() => NowPlayingSource.ReadAsync(preference, deadline), deadline).WaitAsync(deadline);
            if (!token.IsCancellationRequested && generation == _generation && !IsInteracting)
                Render(view);
        }
        catch (Exception)
        {
            if (!token.IsCancellationRequested && generation == _generation && !IsInteracting) Render(null);
        }
        finally { _reading = false; }
    }

    private sealed record Choice(string? Id, string Label)
    {
        public override string ToString() => Label;
    }

    // Windows IDs are case-insensitive. Browser tab tokens are not.
    private static bool SamePlayer(string? left, string? right) =>
        left == right || (left?.StartsWith("app:", StringComparison.Ordinal) == true &&
            string.Equals(left, right, StringComparison.OrdinalIgnoreCase));

    internal void Render(PlayerView? view)
    {
        // A cancelled or timed-out read must not imply that the session pin was cleared.
        if (view == null && BrowserHub.CapturePin() is (string currentPin, var revision))
            view = new(revision, currentPin, [], null);
        _view = view;
        _choiceRevision = view?.Revision;
        var card = view?.Card;
        var pin = view?.Pin;
        var choices = new List<Choice> { new(null, _text["NowPlaying_Default"]) };
        string source = "";
        if (view != null)
        {
            foreach (var option in view.Choices)
            {
                choices.Add(new(option.Id, option.Name));
                if (card?.Source.StartsWith("app:", StringComparison.Ordinal) == true && SamePlayer(option.Id, card.Source))
                    source = option.Name;
            }
        }
        if (source.Length == 0 && card?.Source.StartsWith("app:", StringComparison.Ordinal) == true)
            source = MediaPlayerOption.NameFor(card.Source[4..]);
        int selected = choices.FindIndex(c => SamePlayer(c.Id, pin));
        if (pin != null && selected < 0)
        {
            selected = choices.Count;
            choices.Add(new(pin, SamePlayer(card?.Source, pin) && source.Length > 0 ? source : _text["NowPlaying_Missing"]));
        }
        _updating = true;
        if (Players.ItemsSource is not List<Choice> current || !current.SequenceEqual(choices)) Players.ItemsSource = choices;
        Players.SelectedIndex = selected;
        _updating = false;
        Track.Text = card == null ? _text[pin == null ? "NowPlaying_Empty" : "NowPlaying_Missing"]
            : card.Title.Length > 0 ? card.Title : source.Length > 0 ? source : card.Artist;
        string artist = card?.Artist ?? "";
        if (artist == Track.Text || artist == source) artist = "";
        if (source == Track.Text) source = "";
        Artist.Text = card == null ? _text["NowPlaying_Target"]
            : artist.Length == 0 ? source : source.Length == 0 ? artist : $"{artist} · {source}";
        Cover.Source = card?.Artwork;
        bool timed = card is { Duration: > 0 and < 864000, Position: >= 0 } && card.Position <= card.Duration;
        Elapsed.Text = timed ? Clock(card!.Position) : "";
        LengthText.Text = timed ? Clock(card!.Duration) : "";
        Timeline.Visibility = timed ? Visibility.Visible : Visibility.Hidden;
        Timeline.Value = timed ? card!.Position / card.Duration : 0;
        var controls = card?.Controls ?? BrowserControls.None;
        bool playing = card?.Playing == true;
        ToggleGlyph.Data = playing ? AppMenuGlyphs.Pause : AppMenuGlyphs.Play;
        AutomationProperties.SetName(Toggle, _text[playing ? "Ui_Pause" : "NowPlaying_Play"]);
        Toggle.IsEnabled = controls.HasFlag(BrowserControls.Playback);
        Previous.IsEnabled = controls.HasFlag(BrowserControls.Previous);
        Next.IsEnabled = controls.HasFlag(BrowserControls.Next);
        Back.IsEnabled = Forward.IsEnabled = controls.HasFlag(BrowserControls.Seek);
        _shownStep = _step();
        if (_feedbackUntil <= Environment.TickCount64)
            Feedback.Text = Back.IsEnabled ? _text.FormatKey("NowPlaying_Step", _shownStep.ToString("0.#")) : "";
    }

    private static string Clock(double seconds)
    {
        long whole = (long)seconds;
        return whole >= 3600 ? $"{whole / 3600}:{whole / 60 % 60:00}:{whole % 60:00}" : $"{whole / 60}:{whole % 60:00}";
    }

    private void Choose(object sender, SelectionChangedEventArgs e)
    {
        if (_closing || _updating || Players.SelectedItem is not Choice choice || _choiceRevision is not long revision || _sending) return;
        _generation++;
        bool selected = choice.Id == null
            ? BrowserHub.TrySetTabPin(revision, null)
            : BrowserHub.TryCycle(revision, choice.Id, _lifetime.Token);
        // Keep accepting arrow keys while metadata loads. Advance only for our own
        // successful pin change so an intervening external selection still wins.
        if (selected) _choiceRevision = revision + 1;
        _view = null;
        Toggle.IsEnabled = Next.IsEnabled = Previous.IsEnabled = Back.IsEnabled = Forward.IsEnabled = false;
        Track.Text = _text["NowPlaying_Loading"];
        Artist.Text = Elapsed.Text = LengthText.Text = Feedback.Text = "";
        ShowResult(selected);
        Cover.Source = null;
        Timeline.Visibility = Visibility.Hidden;
        Refresh(null, EventArgs.Empty);
    }

    private async void Transport(object sender, RoutedEventArgs e)
    {
        if (_closing || _sending || _view is not { } shown || _lifetime.IsCancellationRequested) return;
        var action = sender == Toggle ? BrowserControls.Playback : sender == Previous ? BrowserControls.Previous :
            sender == Next ? BrowserControls.Next : BrowserControls.Seek;
        decimal offset = sender == Back ? -_shownStep : _shownStep;
        _generation++;
        _sending = true;
        Players.IsEnabled = false;
        var token = _lifetime.Token;
        bool ok = false;
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(token);
            limit.CancelAfter(2500);
            var deadline = limit.Token;
            ok = await Task.Run(() => _source.SendAsync(shown, action, offset, deadline), deadline).WaitAsync(deadline);
        }
        catch (Exception) { /* No retries after an unknown command outcome. */ }
        finally { _sending = false; Players.IsEnabled = true; }
        if (token.IsCancellationRequested) return;
        ShowResult(ok);
        Refresh(null, EventArgs.Empty);
    }

    private void ShowResult(bool confirmed)
    {
        if (!confirmed) Feedback.Text = _text["NowPlaying_Failed"];
        _feedbackUntil = confirmed ? 0 : Environment.TickCount64 + 3000;
    }
}
