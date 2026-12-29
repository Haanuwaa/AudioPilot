using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using AudioPilot.Localization;
using AudioPilot.Models;
using NAudio.CoreAudioApi;

namespace AudioPilot.ViewModels;

internal enum AudioEndpointFormFactor
{
    RemoteNetworkDevice, Speakers, LineLevel, Headphones, Microphone, Headset, Handset,
    UnknownDigitalPassthrough, Spdif, DigitalAudioDisplayDevice, UnknownFormFactor
}

internal sealed record QuickDevicePickerItem(string Id, string Name, string? StableId, bool Output, bool Available, bool Current, bool CanReconnect,
    AudioEndpointFormFactor? FormFactor = null, bool Configured = true, bool AvailabilityUnknown = false,
    (Role First, Role? Second)? PartialDefaultRoles = null, decimal? MaxVolumePercent = null, int? StereoBalancePercent = null)
{
    public LocalizedText StatusText => (AvailabilityUnknown, Current, PartialDefaultRoles) switch
    {
        (true, _, _) => new("Manage_StatusUnavailable"),
        (_, true, _) => new("Picker_Current"),
        (_, _, (var first, Role second)) => new("Picker_CurrentForTwoRoles", RoleLabel(first), RoleLabel(second)),
        (_, _, (var first, null)) => new("Picker_CurrentForRole", RoleLabel(first)),
        _ => new(Available ? "Picker_Available" : CanReconnect ? "Picker_Reconnect" : "Picker_Disconnected"),
    };

    private static LocalizedText RoleLabel(Role role) => new(role switch
    {
        Role.Multimedia => "Picker_MultimediaRole",
        Role.Communications => "Ui_Communications",
        Role.Console => "Ui_Console",
        _ => throw new ArgumentOutOfRangeException(nameof(role), role, null),
    });

    public string Status => LocalizationService.Default.Format(StatusText);
    public string Glyph => FormFactor switch
    {
        AudioEndpointFormFactor.Speakers => "\uE7F5",
        AudioEndpointFormFactor.Headphones => "\uE7F6",
        AudioEndpointFormFactor.Headset => "\uE95B",
        AudioEndpointFormFactor.Microphone => "\uE720",
        AudioEndpointFormFactor.DigitalAudioDisplayDevice => "\uE7F4",
        AudioEndpointFormFactor.Handset => "\uE717",
        AudioEndpointFormFactor.RemoteNetworkDevice => "\uE968",
        AudioEndpointFormFactor.LineLevel or AudioEndpointFormFactor.Spdif or AudioEndpointFormFactor.UnknownDigitalPassthrough => "\uE703",
        _ => Output ? "\uE767" : "\uE720",
    };
    public LocalizedText DeviceTypeText => new(FormFactor switch
    {
        AudioEndpointFormFactor.Speakers => "DeviceType_Speakers",
        AudioEndpointFormFactor.Headphones => "DeviceType_Headphones",
        AudioEndpointFormFactor.Headset => "DeviceType_Headset",
        AudioEndpointFormFactor.Microphone => "DeviceType_Microphone",
        AudioEndpointFormFactor.DigitalAudioDisplayDevice => "DeviceType_Display",
        AudioEndpointFormFactor.Handset => "DeviceType_Handset",
        AudioEndpointFormFactor.RemoteNetworkDevice => "DeviceType_Network",
        AudioEndpointFormFactor.LineLevel => "DeviceType_Line",
        AudioEndpointFormFactor.Spdif => "DeviceType_Spdif",
        AudioEndpointFormFactor.UnknownDigitalPassthrough => "DeviceType_Digital",
        _ => Output ? "DeviceType_Output" : "DeviceType_Input",
    });
    public LocalizedText? PolicyText
    {
        get
        {
            if (!Output) return null;
            LocalizedText? capBadge = MaxVolumePercent is decimal cap
                ? new("Device_VolumeCapBadge", VolumePercent.Format(cap))
                : null;
            LocalizedText? balanceBadge = StereoBalancePercent is int balance && balance != 0
                ? new(balance < 0 ? "Device_StereoBalanceLeftBadge" : "Device_StereoBalanceRightBadge", Math.Abs(balance))
                : null;
            return (capBadge, balanceBadge) switch
            {
                ({ } c, { } b) => new("Picker_PolicyTwo", c, b),
                ({ } c, null) => c,
                (null, { } b) => b,
                _ => null,
            };
        }
    }

    public LocalizedText StatusLineText => PolicyText is { } policy
        ? new("Picker_StatusWithPolicy", StatusText, policy)
        : StatusText;
    public LocalizedText HelpMessage => new("Picker_Help", DeviceTypeText, StatusLineText);
    public LocalizedText HoverMessage => new("Picker_Hover", Name, HelpMessage);
    public string DeviceType => LocalizationService.Default.Format(DeviceTypeText);
    public string HelpText => LocalizationService.Default.Format(HelpMessage);
    public string HoverText => LocalizationService.Default.Format(HoverMessage);
    public bool CanSelect => !AvailabilityUnknown && (Available || CanReconnect);
    public CycleDevice ToDevice() => new() { Id = Id, Name = Name, StableId = StableId, MaxVolumePercent = MaxVolumePercent, StereoBalancePercent = StereoBalancePercent };

    internal static List<QuickDevicePickerItem> BuildInventory(IReadOnlyList<CycleDevice> configured,
        IReadOnlyList<CycleDevice> available, bool output, IReadOnlyList<(Role Role, string? DeviceId)> defaults, Func<CycleDevice, bool> canReconnect)
    {
        List<QuickDevicePickerItem> items = [];
        Dictionary<string, CycleDevice> activeById = PersistedAudioDeviceResolver.IndexAvailableDevices(available);
        bool incomplete = available is AudioDeviceInventory { IsComplete: false };
        CycleDevice?[] matches = PersistedAudioDeviceResolver.MatchConfiguredDevices(configured, activeById, exactOnly: incomplete);
        HashSet<string> included = [with(StringComparer.OrdinalIgnoreCase)];
        for (int index = 0; index < configured.Count; index++)
        {
            CycleDevice target = configured[index];
            if (string.IsNullOrWhiteSpace(target.Id)) continue;
            CycleDevice? resolved = matches[index];
            CycleDevice device = resolved ?? target;
            if (!included.Add(device.Id)) continue;
            items.Add(CreateItem(device, resolved != null, target,
                reconnect: resolved == null && !incomplete && canReconnect(target), availabilityUnknown: resolved == null && incomplete,
                maxVolumePercent: output ? Services.Audio.OutputVolumeCapPolicy.NormalizeCap(target.MaxVolumePercent) : null,
                stereoBalancePercent: output ? Services.Audio.OutputStereoBalancePolicy.NormalizeBalance(target.StereoBalancePercent) : null));
        }
        foreach (CycleDevice device in activeById.Values.OrderBy(device => device.Name, StringComparer.CurrentCultureIgnoreCase)
            .ThenBy(device => device.Id, StringComparer.OrdinalIgnoreCase))
        {
            if (!included.Add(device.Id)) continue;
            items.Add(CreateItem(device, available: true));
        }
        return items;

        QuickDevicePickerItem CreateItem(CycleDevice device, bool available, CycleDevice? target = null, bool reconnect = false, bool availabilityUnknown = false,
            decimal? maxVolumePercent = null, int? stereoBalancePercent = null)
        {
            Role? first = null;
            Role? second = null;
            int matched = 0;
            if (available)
            {
                foreach (var (role, deviceId) in defaults)
                {
                    if (!string.Equals(deviceId, device.Id, StringComparison.OrdinalIgnoreCase)) continue;
                    // A partial match can contain at most two of the three Windows roles.
                    if (first == null) first = role;
                    else second ??= role;
                    matched++;
                }
            }
            bool current = matched > 0 && matched == defaults.Count;
            string? stableId = device.StableId;
            if (string.IsNullOrEmpty(stableId) && target != null && string.Equals(device.Id, target.Id, StringComparison.OrdinalIgnoreCase))
                stableId = target.StableId;
            return new(device.Id, device.Name, stableId, output, available, current, reconnect,
                Configured: target != null, AvailabilityUnknown: availabilityUnknown,
                PartialDefaultRoles: !current && first is Role firstRole ? (firstRole, second) : null,
                MaxVolumePercent: maxVolumePercent,
                StereoBalancePercent: stereoBalancePercent);
        }
    }
}

internal sealed record QuickDevicePickerSnapshot(IReadOnlyList<QuickDevicePickerItem> Items,
    Exception? OutputError = null, Exception? InputError = null, bool OutputIncomplete = false, bool InputIncomplete = false)
{
    /// <summary>Reads each direction independently, without treating failed discovery as an empty device list.</summary>
    internal static QuickDevicePickerSnapshot Capture(Func<bool, (IReadOnlyList<QuickDevicePickerItem> Items, bool Incomplete)> read, CancellationToken token)
    {
        List<QuickDevicePickerItem> items = [];
        Exception? outputError = null;
        Exception? inputError = null;
        bool outputIncomplete = false, inputIncomplete = false;
        for (int index = 0; index < 2; index++)
        {
            token.ThrowIfCancellationRequested();
            try
            {
                var (direction, incomplete) = read(index == 0);
                items.AddRange(direction);
                if (index == 0) outputIncomplete = incomplete;
                else inputIncomplete = incomplete;
            }
            catch (OperationCanceledException) { throw; }
            catch (Exception ex) when (!token.IsCancellationRequested)
            {
                if (index == 0) outputError = ex;
                else inputError = ex;
            }
        }
        token.ThrowIfCancellationRequested();
        return new(items, outputError, inputError, outputIncomplete, inputIncomplete);
    }
}

internal sealed class QuickDevicePickerViewModel : INotifyPropertyChanged
{
    private IReadOnlyList<QuickDevicePickerItem> _snapshot = [];
    private string _search = string.Empty;
    private bool _output = true;
    private bool _busy;
    private LocalizedText _message = new("Picker_Loading");
    private LocalizedText? _switchMessage;
    private QuickDevicePickerItem? _selected;
    private bool _hasSnapshot;
    private bool _showAllDevices;
    private bool _outputFailed;
    private bool _inputFailed;
    private bool _outputIncomplete;
    private bool _inputIncomplete;
    private bool _filtering;

    private ObservableCollection<QuickDevicePickerItem> _items = [];

    public event PropertyChangedEventHandler? PropertyChanged;
    internal bool IsRefreshingRows { get; private set; }
    public IReadOnlyList<QuickDevicePickerItem> Items => _items;
    public QuickDevicePickerItem? Selected
    {
        get => _selected;
        set
        {
            if (Equals(_selected, value)) return;
            _selected = value;
            Changed();
            Changed(nameof(CanSwitch));
            if (!_filtering && !Busy) SetSwitchMessage(null);
        }
    }
    public string Search
    {
        get => _search;
        set
        {
            if (_search == value) return;
            _search = value;
            Changed();
            Filter();
            SetSwitchMessage(null);
        }
    }
    public bool Output
    {
        get => _output;
        set
        {
            if (_output == value) return;
            _output = value;
            Selected = null;
            Changed();
            Filter();
            SetSwitchMessage(null);
        }
    }
    public bool Busy { get => _busy; set { _busy = value; Changed(); Changed(nameof(CanSwitch)); Changed(nameof(CanBrowse)); } }
    public bool CanBrowse => !Busy;
    public bool ShowAllDevices
    {
        get => _showAllDevices;
        set
        {
            if (_showAllDevices == value) return;
            _showAllDevices = value;
            Changed();
            Filter();
            SetSwitchMessage(null);
        }
    }
    public int DeviceCount => _snapshot.Count(IsInScope);
    public bool CanSwitch => !Busy && !DiscoveryFailed && Selected?.CanSelect == true;
    public LocalizedText MessageText => _switchMessage ?? _message;
    public string Message => LocalizationService.Default.Format(MessageText);

    internal void SetMessage(string key)
    {
        _message = new(key);
        if (_switchMessage == null) NotifyMessageChanged();
    }

    internal void SetSwitchMessage(string? key)
    {
        if (_switchMessage?.Key == key) return;
        _switchMessage = key == null ? null : new(key);
        NotifyMessageChanged();
    }

    private void NotifyMessageChanged()
    {
        Changed(nameof(MessageText));
        Changed(nameof(Message));
    }

    internal bool Update(IReadOnlyList<QuickDevicePickerItem> snapshot, bool force = false, bool outputFailed = false, bool inputFailed = false,
        bool outputIncomplete = false, bool inputIncomplete = false)
    {
        if (!force && _hasSnapshot && _outputFailed == outputFailed && _inputFailed == inputFailed
            && _outputIncomplete == outputIncomplete && _inputIncomplete == inputIncomplete && _snapshot.SequenceEqual(snapshot)) return false;
        _hasSnapshot = true;
        _outputFailed = outputFailed;
        _inputFailed = inputFailed;
        _outputIncomplete = outputIncomplete;
        _inputIncomplete = inputIncomplete;
        _snapshot = snapshot;
        Filter();
        return true;
    }

    internal void Move(int direction)
    {
        if (Items.Count == 0 || Busy) return;
        int index = -1;
        for (int i = 0; i < Items.Count; i++)
        {
            if (Items[i] == Selected) { index = i; break; }
        }
        Selected = Items[Math.Clamp(index + direction, 0, Items.Count - 1)];
    }

    private void Filter()
    {
        string? selectedId = Selected?.Id;
        string search = Search.Trim();
        QuickDevicePickerItem[] nextItems = [.. _snapshot.Where(item => IsInScope(item) && item.Name.Contains(search, StringComparison.OrdinalIgnoreCase))];
        // WPF can clear the two-way selection as soon as the selected row is replaced.
        // Keep the previous device ID and switch feedback across that notification.
        _filtering = true;
        try
        {
            PublishItems(nextItems);
            Selected = FindSelection(selectedId, search);
        }
        finally
        {
            IsRefreshingRows = false;
            _filtering = false;
        }
        Changed(nameof(DeviceCount));
        if (_hasSnapshot && !Busy) SetMessage(DiscoveryFailed ? (Output ? "Picker_ReadOutputFailed" : "Picker_ReadInputFailed")
            : (Output ? _outputIncomplete : _inputIncomplete) ? "Picker_PartialRead"
            : Items.Count > 0 ? "Common_Empty" : DeviceCount > 0
            ? "Picker_NoMatch" : ShowAllDevices ? (Output ? "Picker_NoOutput" : "Picker_NoInput")
            : Output ? "Picker_ConfigureOutput" : "Picker_ConfigureInput");
    }

    private void PublishItems(QuickDevicePickerItem[] next)
    {
        if (!TryAlignDevices(next))
        {
            _items = [.. next];
            Changed(nameof(Items));
            return;
        }

        for (int i = 0; i < next.Length; i++)
            if (_items[i] != next[i]) _items[i] = next[i];
    }

    // Strip the common prefix and suffix, then apply at most one collection edit.
    // Check IDs before mutating so a more complex inventory change can safely rebuild.
    private bool TryAlignDevices(QuickDevicePickerItem[] next)
    {
        if (Math.Abs(_items.Count - next.Length) > 1) return false;
        int first = 0;
        while (first < _items.Count && first < next.Length && Matches(first, first)) first++;
        if (first == _items.Count && first == next.Length)
        {
            IsRefreshingRows = true;
            return true;
        }

        int oldLast = _items.Count - 1, newLast = next.Length - 1;
        while (oldLast >= first && newLast >= first && Matches(oldLast, newLast))
        {
            oldLast--;
            newLast--;
        }

        if (oldLast < first) _items.Insert(first, next[first]);
        else if (newLast < first) _items.RemoveAt(first);
        else if (oldLast != newLast) return false;
        else if (Matches(first, newLast) && RangeMatches(first + 1, first)) _items.Move(first, newLast);
        else if (Matches(oldLast, first) && RangeMatches(first, first + 1)) _items.Move(oldLast, first);
        else return false;
        return true;

        bool Matches(int from, int to) => _items[from].Output == next[to].Output &&
            string.Equals(_items[from].Id, next[to].Id, StringComparison.OrdinalIgnoreCase);

        bool RangeMatches(int from, int to)
        {
            for (int i = 0; i < oldLast - first; i++)
                if (!Matches(from + i, to + i)) return false;
            return true;
        }
    }

    private QuickDevicePickerItem? FindSelection(string? selectedId, string search)
    {
        QuickDevicePickerItem? selection = Items.FirstOrDefault(item => item.Id.Equals(selectedId, StringComparison.OrdinalIgnoreCase));
        if (selection == null && Items.Count > 0)
        {
            int currentIndex = -1;
            if (search.Length == 0)
            {
                for (int i = 0; i < Items.Count; i++)
                {
                    if (Items[i].Current) { currentIndex = i; break; }
                }
            }
            for (int offset = 1; offset <= Items.Count; offset++)
            {
                QuickDevicePickerItem candidate = Items[(currentIndex + offset) % Items.Count];
                if (candidate.CanSelect) { selection = candidate; break; }
            }
            selection ??= Items[0];
        }
        return selection;
    }

    private bool DiscoveryFailed => Output ? _outputFailed : _inputFailed;

    private bool IsInScope(QuickDevicePickerItem item) => !DiscoveryFailed && item.Output == Output && (ShowAllDevices ? item.Available : item.Configured);

    private void Changed([CallerMemberName] string? property = null) => PropertyChanged?.Invoke(this, new(property));
}
