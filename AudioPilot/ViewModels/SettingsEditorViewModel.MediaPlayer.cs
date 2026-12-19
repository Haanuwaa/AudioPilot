using System.Collections.ObjectModel;
using System.ComponentModel;
using AudioPilot.Localization;
using AudioPilot.Logging;

namespace AudioPilot.ViewModels;

public sealed class MediaPlayerOption(string id, string name, bool missing = false) : INotifyPropertyChanged
{
    public string Id { get; } = id;
    public string Name { get; private set; } = name;
    public bool Missing { get; private set; } = missing;
    public event PropertyChangedEventHandler? PropertyChanged;

    internal static string NameFor(string id)
    {
        if (id.StartsWith(BrowserMedia.SitePrefix, StringComparison.OrdinalIgnoreCase)) return id[BrowserMedia.SitePrefix.Length..];
        if (id.Equals("MSEdge", StringComparison.OrdinalIgnoreCase)) return "Microsoft Edge";
        if (id.StartsWith("SpotifyAB.SpotifyMusic_", StringComparison.OrdinalIgnoreCase)) return "Spotify";
        return id.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) ? System.IO.Path.GetFileNameWithoutExtension(id) : id;
    }

    internal void Update(string displayName, bool unavailable)
    {
        if (Name == displayName && Missing == unavailable) return;
        Name = displayName;
        Missing = unavailable;
        PropertyChanged?.Invoke(this, new(nameof(DisplayPresentation)));
    }

    public Func<LocalizationService, string> DisplayPresentation => localization => Id.Length == 0
        ? localization["Ui_PlayerAutomatic"]
        : Missing ? localization.FormatKey("Ui_PlayerMissing", Name) : Name;

    public override string ToString() => DisplayPresentation(LocalizationService.Default);
}

public sealed partial class SettingsEditorViewModel
{
    private readonly ObservableCollection<MediaPlayerOption> _players = [new("", "")];
    private bool _refreshingPlayers;

    public IReadOnlyList<MediaPlayerOption> PlayerOptions => _players;
    public bool HasPreferredPlayer => SettingsPreferredPlayerDraft.Length != 0 &&
        !SettingsPreferredPlayerDraft.StartsWith(BrowserMedia.SitePrefix, StringComparison.OrdinalIgnoreCase);

    public string SettingsPreferredPlayerDraft
    {
        get;
        set
        {
            if (value == null || field == value) return;
            // WPF matches SelectedValue exactly, while Windows app IDs are compared without case.
            var option = _players.FirstOrDefault(item => string.Equals(item.Id, value, StringComparison.OrdinalIgnoreCase));
            field = option?.Id ?? value;
            if (option == null)
                _players.Add(new(value, MediaPlayerOption.NameFor(value), true));
            OnPropertyChanged(nameof(SettingsPreferredPlayerDraft));
            OnPropertyChanged(nameof(HasPreferredPlayer));
        }
    } = "";

    public bool SettingsAllowPlayerFallbackDraft
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            OnPropertyChanged(nameof(SettingsAllowPlayerFallbackDraft));
        }
    }

    public bool PlayerDiscoveryFailed { get; private set; }

    private void SyncPlayer(string? previous, string next)
    {
        if (previous != null && !string.Equals(previous, SettingsPreferredPlayerDraft, StringComparison.OrdinalIgnoreCase)) return;
        SettingsPreferredPlayerDraft = next;
        // Settings can be changed externally many times while the panel stays closed.
        for (int i = _players.Count - 1; i > 0; i--)
            if (_players[i].Missing && _players[i].Id != SettingsPreferredPlayerDraft)
                _players.RemoveAt(i);
    }

    internal void UpdatePlayerOptions(IEnumerable<MediaPlayerOption> available)
    {
        // Keep the selected item attached to the ComboBox even when its session goes away.
        // Replacing ItemsSource can leave SelectionBoxItem blank while the bound ID stays set.
        var discovered = available.ToDictionary(item => item.Id, StringComparer.OrdinalIgnoreCase);
        for (int i = _players.Count - 1; i > 0; i--)
        {
            var option = _players[i];
            if (discovered.Remove(option.Id, out var current))
                option.Update(current.Name, false);
            else if (option.Id == SettingsPreferredPlayerDraft)
                option.Update(option.Name, true);
            else
                _players.RemoveAt(i);
        }
        foreach (var option in discovered.Values)
            _players.Add(option);
    }

    internal async Task RefreshPlayersAsync()
    {
        if (_refreshingPlayers) return;
        _refreshingPlayers = true;
        try
        {
            using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(3));
            var token = deadline.Token;
            var players = await Task.Run(() => DiscoverPlayersAsync(token), token).WaitAsync(token);
            UpdatePlayerOptions(WithSites(players));
            PlayerDiscoveryFailed = false;
        }
        catch (Exception ex)
        {
            UpdatePlayerOptions(WithSites([]));
            PlayerDiscoveryFailed = true;
            Logger.Instance?.Debug("Settings", $"media-player-discovery-failed | error={ex.GetType().Name}");
        }
        finally
        {
            _refreshingPlayers = false;
            OnPropertyChanged(nameof(PlayerDiscoveryFailed));
        }
    }

    private static IEnumerable<MediaPlayerOption> WithSites(IEnumerable<MediaPlayerOption> players) =>
        players.Concat(Services.Browser.BrowserHub.Tabs.Select(t => t.Site).Distinct(StringComparer.OrdinalIgnoreCase)
            .Order().Select(site => new MediaPlayerOption(BrowserMedia.SitePrefix + site, site)));

    private static async Task<MediaPlayerOption[]> DiscoverPlayersAsync(CancellationToken token)
    {
        var manager = await MediaKeyHelper.GetSharedSessionManagerAsync(token).ConfigureAwait(false);
        var ids = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        IReadOnlyList<Windows.Media.Control.GlobalSystemMediaTransportControlsSession> sessions;
        try
        {
            sessions = manager.GetSessions();
        }
        catch
        {
            MediaKeyHelper.InvalidateSharedSessionManager(manager);
            throw;
        }
        foreach (var session in sessions)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                string id = session.SourceAppUserModelId;
                if (MediaPlayerPreference.IsValid(id)) ids.Add(id);
            }
            catch (System.Runtime.InteropServices.COMException)
            {
                // A player can disappear between enumeration and reading its app ID.
            }
        }

        // Gecko browsers can expose a hash. Resolve the window identity without reading titles.
        Dictionary<string, string>? browsers = null;
        var players = new List<MediaPlayerOption>(ids.Count);
        foreach (string id in ids)
        {
            token.ThrowIfCancellationRequested();
            string name = MediaPlayerOption.NameFor(id);
            if (id.Length == 16 && id.All(Uri.IsHexDigit))
            {
                if (browsers == null)
                {
                    browsers = [with(StringComparer.OrdinalIgnoreCase)];
                    AudioDeviceHelper.GetRunningBrowserMediaSourceIds(browsers);
                }
                if (browsers.TryGetValue(id, out string? browser))
                    name = browser.Equals("floorp", StringComparison.OrdinalIgnoreCase) ? "Floorp" : browser;
            }
            players.Add(new(id, name));
        }
        token.ThrowIfCancellationRequested();
        return [.. players.OrderBy(item => item.Name, StringComparer.CurrentCultureIgnoreCase)];
    }
}
