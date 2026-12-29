using System.Collections.ObjectModel;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows.Media;
using System.Windows.Threading;
using AudioPilot.Controls;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Services.Audio.Metering;

namespace AudioPilot.ViewModels;

internal sealed class QuickMixerRows : ObservableCollection<QuickMixerRow>
{
    internal QuickMixerRow? MovingRow { get; private set; }

    protected override void MoveItem(int oldIndex, int newIndex)
    {
        MovingRow = this[oldIndex];
        try { base.MoveItem(oldIndex, newIndex); }
        finally { MovingRow = null; }
    }
}

internal sealed class QuickMixerPage : INotifyPropertyChanged, IDisposable
{
    private readonly MixerViewModel _mixer;
    private readonly Dispatcher _dispatcher;
    private readonly Func<bool>? _isOrderHeld;
    private readonly Action<QuickMixerRow>? _togglePin;
    private readonly TimeProvider _timeProvider;
    private QuickMixerPreferences _preferences = QuickMixerPreferences.Default;
    private Dictionary<uint, QuickMixerRow>? _playbackRows;
    private AudioMeterSnapshot? _lastPlaybackSample;
    private AudioMeterSnapshot? _indexedMeterSnapshot;
    private AudioMixerMode _indexedMeterMode;
    private readonly List<AudioMeterReading> _indexedEndpointReadings = [];
    private readonly Dictionary<uint, List<AudioMeterReading>> _indexedPidReadings = [];
    private readonly Stack<List<AudioMeterReading>> _sparePidReadings = [];
    private readonly List<AudioMeterReading> _indexedNonAppReadings = [];
    private HashSet<AudioSessionItem>? _selected;
    private bool _recalledGroup;
    private AudioSessionItem? _groupAnchor;
    private Dictionary<AudioSessionItem, float>? _groupVolumes;
    private MixerViewModel.RoutingPanel? _routing;
    private bool _queued;
    private bool _orderPending;
    private bool _hideSectionDivider;
    private bool _disposed;
    public QuickMixerRows Rows { get; } = [];
    public bool CanGroupApplications => _mixer.CanGroupApplications;
    public bool HasApplications { get; private set; }
    public bool ShowSelectAppsButton => CanGroupApplications && HasApplications;
    public bool IsSelectingApplications { get; private set; }
    public bool HasSelectedApplications => SelectedApplicationCount > 0;
    public int SelectedApplicationCount => _selected?.Count ?? 0;
    public LocalizedText SelectionModeLabel => new(IsSelectingApplications ? "Mixer_Done" : "Mixer_SelectApps");
    public event PropertyChangedEventHandler? PropertyChanged;
    internal Dispatcher Dispatcher => _dispatcher;
    internal AudioMixerMode Mode => _mixer.MixerMode;
    internal double ScrollOffset { get; set; }
    internal bool WasAtBottom { get; set; }
    internal string? SelectedIdentity { get; set; }

    internal QuickMixerPage(MixerViewModel mixer, Dispatcher dispatcher, QuickMixerPreferences? preferences = null,
        Func<bool>? isOrderHeld = null, TimeProvider? timeProvider = null, Action<QuickMixerRow>? togglePin = null)
    {
        _mixer = mixer;
        _dispatcher = dispatcher;
        _isOrderHeld = isOrderHeld;
        _togglePin = togglePin;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _preferences = preferences ?? QuickMixerPreferences.Default;
        mixer.Sessions.CollectionChanged += SessionsChanged;
        Synchronize();
    }

    private void SessionsChanged(object? sender, NotifyCollectionChangedEventArgs e)
    {
        if (_disposed || _queued) return;
        _queued = true;
        _ = _dispatcher.BeginInvoke(DispatcherPriority.DataBind, new Action(() => { if (!_disposed && _queued) Synchronize(); }));
    }

    internal void Synchronize()
    {
        _queued = false;
        var desired = _mixer.Sessions.Where(row => Mode == AudioMixerMode.Output ? !row.IsInputEndpoint : row.IsInputEndpoint || row.IsApplication).ToArray();
        var retained = desired.ToHashSet();
        for (int index = Rows.Count - 1; index >= 0; index--)
        {
            var row = Rows[index];
            if (retained.Contains(row.Source)) continue;
            _routing?.Remove(row.Source);
            if (_selected?.Remove(row.Source) == true)
            {
                if (ReferenceEquals(_groupAnchor, row.Source) || _selected.Count < 2) EndVolumeEdit();
                else _groupVolumes?.Remove(row.Source);
                if (_selected.Count == 0) SetSelectionMode(false);
                NotifySelection();
            }
            row.Dispose();
            Rows.RemoveAt(index);
        }
        var known = Rows.Select(row => row.Source).ToHashSet();
        foreach (var source in desired)
        {
            if (!known.Add(source)) continue;
            var row = new QuickMixerRow(_mixer, source, page: this) { IsPinnedApp = IsPinned(source) };
            if (source.IsEndpoint) Rows.Insert(0, row);
            else if (source.IsSystemSounds) Rows.Insert(Rows.Count > 0 && Rows[0].Source.IsEndpoint ? 1 : 0, row);
            else Rows.Add(row);
        }
        _playbackRows = null;
        UpdateApplicationPresence();
        RequestOrder();
        ApplyPendingOrder();
        UpdateSectionDividers();
    }

    private void UpdateApplicationPresence()
    {
        bool hasApps = Rows.Any(row => row.Source.IsApplication);
        if (HasApplications == hasApps) return;
        HasApplications = hasApps;
        if (!hasApps) SetSelectionMode(false);
        PropertyChanged?.Invoke(this, new(nameof(HasApplications)));
        PropertyChanged?.Invoke(this, new(nameof(ShowSelectAppsButton)));
    }

    internal void SetPreferences(QuickMixerPreferences preferences)
    {
        _preferences = preferences;
        if (!SortByPlayback) ResetPlaybackOrder();
        foreach (var row in Rows) row.IsPinnedApp = IsPinned(row.Source);
        RequestOrder();
    }

    private bool IsPinned(AudioSessionItem source) => source.MixerPinKey is { } key && _preferences.PinnedApps.Contains(key);
    private bool SortByPlayback => Mode == AudioMixerMode.Output && _preferences.PlayingFirst;

    internal void UpdateRowMeter(QuickMixerRow row, AudioMeterSnapshot? snapshot)
    {
        if (_disposed) return;
        IReadOnlyList<AudioMeterReading>? candidates = GetMeterReadingCandidates(row, snapshot);
        row.UpdateMeter(snapshot, Mode, candidates);
    }

    private IReadOnlyList<AudioMeterReading>? GetMeterReadingCandidates(QuickMixerRow row, AudioMeterSnapshot? snapshot)
    {
        if (snapshot is not { ErrorCode: null })
        {
            return null;
        }

        EnsureMeterIndex(snapshot);
        if (row.Source.IsEndpoint)
        {
            return _indexedEndpointReadings;
        }

        if (row.Source.IsApplication)
        {
            return row.Source.ProcessId is uint pid && _indexedPidReadings.TryGetValue(pid, out List<AudioMeterReading>? pidReadings)
                ? pidReadings
                : [];
        }

        return _indexedNonAppReadings.Count > 0 ? _indexedNonAppReadings : snapshot.Batch.Readings;
    }

    private void EnsureMeterIndex(AudioMeterSnapshot snapshot)
    {
        if (ReferenceEquals(_indexedMeterSnapshot, snapshot) && _indexedMeterMode == Mode)
        {
            return;
        }

        _indexedMeterSnapshot = snapshot;
        _indexedMeterMode = Mode;
        _indexedEndpointReadings.Clear();
        _indexedNonAppReadings.Clear();
        // Keep active groups, even for processes with many sessions. Recycle a list only
        // after a full frame without that PID so stale entries cannot accumulate.
        const int maxSpareProcesses = 256;
        const int maxSpareSessionsPerProcess = 16;
        foreach (var (pid, bucket) in _indexedPidReadings)
        {
            if (bucket.Count != 0)
            {
                bucket.Clear();
                continue;
            }

            _indexedPidReadings.Remove(pid);
            if (_sparePidReadings.Count < maxSpareProcesses && bucket.Capacity <= maxSpareSessionsPerProcess)
                _sparePidReadings.Push(bucket);
        }

        foreach (AudioMeterReading reading in snapshot.Batch.Readings)
        {
            if (reading.Source.Mode != Mode) continue;
            if (reading.Source.IsEndpoint)
            {
                _indexedEndpointReadings.Add(reading);
            }
            else if (reading.Source.ProcessId is uint pid && pid != 0)
            {
                if (!_indexedPidReadings.TryGetValue(pid, out List<AudioMeterReading>? bucket))
                {
                    bucket = _sparePidReadings.TryPop(out var spare) ? spare : [];
                    _indexedPidReadings[pid] = bucket;
                }

                bucket.Add(reading);
            }
            else
            {
                _indexedNonAppReadings.Add(reading);
            }
        }
    }

    internal void UpdatePlaybackOrder(AudioMeterSnapshot? sample)
    {
        if (_disposed || !SortByPlayback) return;
        if (_playbackRows == null)
        {
            _playbackRows = [];
            foreach (var row in Rows)
                if (row.Source.IsApplication && row.Source.ProcessId is uint pid) _playbackRows.TryAdd(pid, row);
        }
        if (sample is { ErrorCode: null } && !ReferenceEquals(_lastPlaybackSample, sample))
        {
            foreach (var reading in sample.Batch.Readings)
            {
                if (reading.Source.Mode != AudioMixerMode.Output || reading.Source.IsEndpoint || reading.Source.ProcessId is not uint pid
                    || !_playbackRows.TryGetValue(pid, out var row)) continue;
                row.CollectPlaybackSample(reading);
            }
        }
        _lastPlaybackSample = sample;
        long now = _timeProvider.GetTimestamp();
        foreach (var row in _playbackRows.Values)
            if (row.UpdatePlaybackState(now, _timeProvider) && !row.IsPinnedApp) RequestOrder();
    }

    internal void RequestOrder() => _orderPending = true;

    // Passive reordering (Playing first, new sessions) waits for edits, group selection and the
    // pointer or focus resting on an app row; an explicit request such as pinning applies at once.
    internal void ApplyPendingOrder(bool force = false)
    {
        if (_disposed || !_orderPending || IsChoosingDevice) return;
        if (!force && (IsSelectingApplications || HasSelectedApplications || _isOrderHeld?.Invoke() == true)) return;
        _orderPending = false;
        var ordered = Rows.OrderBy(OrderCategory).ThenBy(row => row.Source.DisplayName, StringComparer.OrdinalIgnoreCase).ToArray();
        for (int first = 0, last = ordered.Length - 1; first < last;)
        {
            if (ReferenceEquals(Rows[first], ordered[first])) { first++; continue; }
            if (ReferenceEquals(Rows[last], ordered[last])) { last--; continue; }
            // Moving an app down should not shift every row it used to precede individually.
            if (ReferenceEquals(Rows[first], ordered[last])) Rows.Move(first, last--);
            else Rows.Move(Rows.IndexOf(ordered[first]), first++);
        }
        UpdateSectionDividers();
    }

    internal void SetSectionDividerSuppressed(bool suppressed)
    {
        if (_hideSectionDivider == suppressed) return;
        _hideSectionDivider = suppressed;
        UpdateSectionDividers();
    }

    internal void UpdateSectionDividers()
    {
        bool seenFixed = false;
        bool dividerAssigned = false;
        foreach (var row in Rows)
        {
            if (!row.Source.IsApplication)
            {
                seenFixed = true;
                row.ShowSectionDivider = false;
            }
            else
            {
                row.ShowSectionDivider = !_hideSectionDivider && seenFixed && !dividerAssigned;
                dividerAssigned = true;
            }
        }
    }

    internal void TogglePin(QuickMixerRow row)
    {
        if (!_disposed && row.Source.MixerPinKey != null && Rows.Contains(row))
        {
            _togglePin?.Invoke(row);
        }
    }

    private int OrderCategory(QuickMixerRow row) => row.Source.IsEndpoint ? 0 : row.Source.IsSystemSounds ? 1
        : row.IsPinnedApp ? 2 : SortByPlayback && row.IsPlaying ? 3 : 4;

    private void ResetPlaybackOrder()
    {
        _playbackRows = null;
        _lastPlaybackSample = null;
        foreach (var row in Rows) row.ResetPlayback();
    }

    internal void ToggleSelectionMode()
    {
        if (!_disposed && CanGroupApplications) SetSelectionMode(!IsSelectingApplications);
    }

    private void SetSelectionMode(bool value)
    {
        if (IsSelectingApplications == value) return;
        IsSelectingApplications = value;
        PropertyChanged?.Invoke(this, new(nameof(IsSelectingApplications)));
        PropertyChanged?.Invoke(this, new(nameof(SelectionModeLabel)));
    }

    private void NotifySelection()
    {
        PropertyChanged?.Invoke(this, new(nameof(SelectedApplicationCount)));
        PropertyChanged?.Invoke(this, new(nameof(HasSelectedApplications)));
    }

    internal void SelectApplication(QuickMixerRow row, bool extend)
    {
        if (_disposed || !CanGroupApplications || !row.Source.IsApplication || !Rows.Contains(row)
            || !_mixer.IsCurrentInteractionRow(row.Source)) return;
        EndVolumeEdit();
        _recalledGroup = false;
        _selected ??= [];
        bool added = _selected.Add(row.Source);
        if (!added) _selected.Remove(row.Source);
        row.IsGroupSelected = added;
        if (added && !extend) SetSelectionMode(true);
        else if (!added && _selected.Count == 0) SetSelectionMode(false);
        NotifySelection();
    }

    internal bool ClearSelection()
    {
        _recalledGroup = false;
        EndVolumeEdit();
        bool changed = HasSelectedApplications || IsSelectingApplications;
        if (_selected is { Count: > 0 })
        {
            foreach (var row in Rows)
                if (row.IsGroupSelected) row.IsGroupSelected = false;
            _selected.Clear();
            NotifySelection();
        }
        SetSelectionMode(false);
        return changed;
    }

    internal bool RecallGroup(IReadOnlySet<AudioSessionItem> members)
    {
        if (_disposed || !CanGroupApplications) return false;
        var live = Rows.Where(row => members.Contains(row.Source) && row.Source.IsApplication &&
            !row.Source.IsInputRow && _mixer.IsCurrentInteractionRow(row.Source)).ToArray();
        if (live.Length == 0) return false;
        ClearSelection();
        _selected = [.. live.Select(static row => row.Source)];
        foreach (var row in live) row.IsGroupSelected = true;
        _recalledGroup = true;
        SetSelectionMode(true);
        NotifySelection();
        return true;
    }

    internal void BeginVolumeEdit(AudioSessionItem anchor)
    {
        EndVolumeEdit();
        if (!CanGroupApplications || _disposed) return;
        if (_selected?.Contains(anchor) != true) { ClearSelection(); return; }
        if (_selected.Count < 2) return;
        _groupAnchor = anchor;
        _groupVolumes = _mixer.CaptureGroupVolumes(_selected);
    }

    internal void EndVolumeEdit(AudioSessionItem? anchor = null)
    {
        if (anchor != null && !ReferenceEquals(anchor, _groupAnchor)) return;
        _groupAnchor = null;
        _groupVolumes = null;
    }

    internal void SetVolume(AudioSessionItem item, float volume) =>
        _mixer.SetPresentationVolume(item, volume, ReferenceEquals(_groupAnchor, item) ? _groupVolumes : null);

    internal void ToggleMute(AudioSessionItem item) => _mixer.TogglePresentationMute(item, _selected, _recalledGroup);

    internal void ToggleRouting(QuickMixerRow row)
    {
        if (_disposed || !row.Source.IsApplication || !Rows.Contains(row)) return;
        (_routing ??= _mixer.CreateQuickRoutingPanel(SetRoutingDetails)).Toggle(row.Source);
    }

    private void SetRoutingDetails(AudioSessionItem item, ApplicationRoutingDetails? details)
    {
        foreach (var row in Rows)
        {
            if (!ReferenceEquals(row.Source, item)) continue;
            row.RoutingDetails = details;
            break;
        }
    }

    internal bool IsChoosingDevice => _routing?.IsChoosingDevice == true;
    internal bool CloseDeviceChoice() => _routing?.CloseChoice() == true;
    internal void RefreshRoutingOnActivation() => _routing?.RefreshOnActivation();
    internal Task RefreshRoutingAsync() => _routing?.RefreshAsync() ?? Task.CompletedTask;

    internal void SuspendInteractions()
    {
        ClearSelection();
        _routing?.Close();
        ResetPlaybackOrder();
        RequestOrder();
    }

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _mixer.Sessions.CollectionChanged -= SessionsChanged;
        ClearSelection();
        if (_routing is { } routing) _mixer.ReleaseQuickRoutingPanel(routing);
        _routing = null;
        foreach (var row in Rows) row.Dispose();
        Rows.Clear();
        _playbackRows = null;
        _lastPlaybackSample = null;
        _indexedMeterSnapshot = null;
        _indexedEndpointReadings.Clear();
        _indexedPidReadings.Clear();
        _sparePidReadings.Clear();
        _indexedNonAppReadings.Clear();
        SelectedIdentity = null;
    }
}

internal sealed class QuickMixerRow : INotifyPropertyChanged, IDisposable
{
    private const double MeterDisplayEpsilon = 0.05;
    private static readonly PropertyChangedEventArgs LevelChangedArgs = new(nameof(Level));
    private static readonly PropertyChangedEventArgs PeakChangedArgs = new(nameof(Peak));
    private static readonly PropertyChangedEventArgs MeterAvailableChangedArgs = new(nameof(MeterAvailable));
    private static readonly PropertyChangedEventArgs MeterHelpChangedArgs = new(nameof(MeterHelp));
    private readonly MixerViewModel _mixer;
    private readonly QuickMixerPage? _page;
    private bool _disposed;
    private bool _selected;
    private bool _showSectionDivider;
    private bool _pinned, _playbackExact, _playbackSignal;
    private long? _lastPlaybackSignal;
    private ApplicationRoutingDetails? _routingDetails;
    private RelayCommand? _selectApplication, _toggleSelection, _toggleRouting, _togglePin;
    private bool _meterAvailable;
    private double _level, _peak;
    private float _rawPeak;
    private float _postVolumePeak;
    private float? _pendingVolume;
    private long _pendingVolumeUntil, _volumeEditRevision;
    private bool? _pendingMute;
    private long _pendingMuteUntil, _muteEditRevision;
    private bool _hasSessionControls;
    private bool _sessionUnmuted, _sessionAudible;
    private int _sessionControlHash;
    private AudioMeterSnapshot? _lastMeterSnapshot;
    private AudioMixerMode _lastMeterMode;
    private int _lastMeterSessionCount;
    private string? _lastMeterEndpointId;
    private ImageSource? _icon;
    private CancellationTokenSource? _iconWait;
    private long _iconRetryAt;
    private readonly TimeProvider _timeProvider;
    private readonly AudioLevelEnvelope _levelEnvelope;
    private readonly AudioPeakEnvelope _peakEnvelope;
    public AudioSessionItem Source { get; }
    public bool IsPinnedApp
    {
        get => _pinned;
        internal set
        {
            if (_pinned == value) return;
            _pinned = value;
            Changed(nameof(IsPinnedApp));
            Changed(nameof(PinLabel));
        }
    }
    public bool CanPinApp => Source.MixerPinKey != null;
    public LocalizedText PinLabel => new(IsPinnedApp ? "QuickMixer_UnpinApp" : "QuickMixer_PinApp");
    public bool ShowSectionDivider { get => _showSectionDivider; internal set { if (_showSectionDivider == value) return; _showSectionDivider = value; Changed(nameof(ShowSectionDivider)); } }
    internal bool IsPlaying => _lastPlaybackSignal.HasValue;
    public bool IsGroupSelected { get => _selected; internal set { if (_selected == value) return; _selected = value; Changed(nameof(IsGroupSelected)); } }
    public bool CanGroupApplications => _page?.CanGroupApplications == true;
    public ApplicationRoutingDetails? RoutingDetails
    {
        get => _routingDetails;
        internal set { if (ReferenceEquals(_routingDetails, value)) return; _routingDetails = value; Changed(nameof(RoutingDetails)); Changed(nameof(IsRoutingExpanded)); }
    }
    public bool IsRoutingExpanded => _routingDetails != null;
    public RelayCommand SelectApplicationCommand => _selectApplication ??= new(() => SelectApplication(extend: false));
    public RelayCommand ToggleApplicationSelectionCommand => _toggleSelection ??= new(() => SelectApplication(extend: true));
    public RelayCommand ToggleRoutingCommand => _toggleRouting ??= new(() => { if (!_disposed) _page?.ToggleRouting(this); });
    public RelayCommand TogglePinCommand => _togglePin ??= new(() => { if (!_disposed) _page?.TogglePin(this); });
    internal string Identity => Source.IsEndpoint ? Source.IsInputEndpoint ? "input" : "output" : Source.IsSystemSounds ? "system"
        : $"{Source.ProcessId}:{Source.ProcessStartedTicks?.ToString(System.Globalization.CultureInfo.InvariantCulture) ?? Source.SessionInstanceId}";
    public float Volume
    {
        get => Source.Volume;
        set
        {
            if (_disposed) return;
            if (_page != null) _page.SetVolume(Source, value);
            else _mixer.SetPresentationVolume(Source, value);
            if (Math.Abs(Source.Volume - value) >= 0.01f)
            {
                // When clamped by an output volume cap (or rejected while updating), push the actual
                // value back to WPF's TwoWay Slider binding after the current UpdateSource completes.
                Dispatcher? dispatcher = _page?.Dispatcher ?? Dispatcher.FromThread(Thread.CurrentThread);
                if (dispatcher != null && !dispatcher.HasShutdownStarted)
                {
                    _ = dispatcher.BeginInvoke(() => { if (!_disposed) Changed(nameof(Volume)); }, DispatcherPriority.DataBind);
                }
                else
                {
                    Changed(nameof(Volume));
                }
            }
        }
    }
    public RelayCommand ToggleMuteCommand { get; }
    // Recording apps on the Input tab mute a capture stream, so they share the microphone glyph.
    private bool UsesInputGlyph => Source.IsInputEndpoint || Source.IsApplication && _mixer.MixerMode == AudioMixerMode.Input;
    public Geometry MuteGlyph => UsesInputGlyph
        ? Source.IsMuted ? AppMenuGlyphs.InputMuted : AppMenuGlyphs.Input
        : Source.IsMuted ? AppMenuGlyphs.OutputMuted : AppMenuGlyphs.Output;
    public Geometry FallbackGlyph => Source.IsApplication ? AppMenuGlyphs.Window : Source.IsInputEndpoint ? AppMenuGlyphs.Input : AppMenuGlyphs.Output;
    public LocalizedText MuteLabel => new(Source.IsMuted ? "QuickMixer_Unmute" : "QuickMixer_Mute", Source.DisplayLabel);
    public bool MeterAvailable => _meterAvailable;
    public LocalizedText MeterHelp => new(!_meterAvailable ? "QuickMixer_MeterUnavailableHelp" : UsesInputGlyph ? "QuickMixer_InputMeterHelp" : "QuickMixer_MeterHelp");
    public double Level => _level;
    public double Peak => _peak;
    public ImageSource? Icon { get => _icon; internal set { if (_disposed || ReferenceEquals(_icon, value)) return; _icon = value; Changed(nameof(Icon)); Changed(nameof(HasIcon)); } }
    public bool HasIcon => Icon != null;
    internal bool IconRequested { get; set; }
    internal bool CanRequestIcon => !_disposed && !IconRequested && _timeProvider.GetTimestamp() >= _iconRetryAt;
    internal void DeferIconRequest()
    {
        IconRequested = false;
        _iconRetryAt = _timeProvider.GetTimestamp() + _timeProvider.TimestampFrequency / 4;
    }

    internal async Task WaitForIconAsync(Task<ImageSource?> pending)
    {
        if (pending.IsCompletedSuccessfully)
        {
            Icon = pending.Result;
            return;
        }

        // The provider can finish and cache this icon even when the row stops waiting.
        using var wait = new CancellationTokenSource();
        _iconWait = wait;
        try
        {
            var icon = await pending.WaitAsync(wait.Token);
            if (ReferenceEquals(_iconWait, wait)) Icon = icon;
        }
        catch (OperationCanceledException) when (wait.IsCancellationRequested) { }
        finally { if (ReferenceEquals(_iconWait, wait)) _iconWait = null; }
    }

    internal void ReleaseIcon()
    {
        var wait = _iconWait;
        _iconWait = null;
        wait?.Cancel();
        IconRequested = false;
        Icon = null;
    }
    public event PropertyChangedEventHandler? PropertyChanged;

    internal QuickMixerRow(MixerViewModel mixer, AudioSessionItem source, TimeProvider? timeProvider = null, QuickMixerPage? page = null)
    {
        _mixer = mixer;
        _page = page;
        Source = source;
        _muteEditRevision = source.MuteEditRevision;
        _volumeEditRevision = source.VolumeEditRevision;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _levelEnvelope = new(_timeProvider.TimestampFrequency);
        _peakEnvelope = new(_timeProvider.TimestampFrequency);
        ToggleMuteCommand = new(() =>
        {
            if (_disposed) return;
            if (_page != null) _page.ToggleMute(Source);
            else _mixer.TogglePresentationMute(Source);
        });
        source.PropertyChanged += SourceChanged;
    }

    internal void BeginVolumeEdit() { if (!_disposed) _page?.BeginVolumeEdit(Source); }
    internal void EndVolumeEdit() => _page?.EndVolumeEdit(Source);
    internal void SelectApplication(bool extend) { if (!_disposed) _page?.SelectApplication(this, extend); }

    private void SourceChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName == nameof(AudioSessionItem.SessionInstanceId))
        {
            ReleaseIcon(); _iconRetryAt = 0; _pendingVolume = null; _pendingMute = null; UpdateMeter(null, _mixer.MixerMode);
            // Keep the existing playback grace period while the sampler discovers the replacement session.
        }
        if (e.PropertyName == nameof(AudioSessionItem.DisplayName)) _page?.RequestOrder();
        if (e.PropertyName == nameof(AudioSessionItem.IsMuted))
        {
            long revision = Source.MuteEditRevision;
            if (revision != _muteEditRevision)
            {
                _muteEditRevision = revision;
                _pendingMute = Source.IsMuted;
                _pendingMuteUntil = _timeProvider.GetTimestamp() + _timeProvider.TimestampFrequency / 4;
            }
            else if (_pendingMute != Source.IsMuted) _pendingMute = null;
        }
        if (e.PropertyName == nameof(AudioSessionItem.Volume))
        {
            long revision = Source.VolumeEditRevision;
            if (revision != _volumeEditRevision)
            {
                _volumeEditRevision = revision;
                _pendingVolume = Source.Volume;
                _pendingVolumeUntil = _timeProvider.GetTimestamp() + _timeProvider.TimestampFrequency / 4;
            }
            else if (_pendingVolume != Source.Volume) _pendingVolume = null;
            Changed(nameof(Volume));
        }
        if (e.PropertyName is nameof(AudioSessionItem.Volume) or nameof(AudioSessionItem.IsMuted))
        {
            _levelEnvelope.Reset();
            _peakEnvelope.Reset();
            UpdateSignalPresentation();
        }
        if (e.PropertyName is nameof(AudioSessionItem.IsMuted) or nameof(AudioSessionItem.DisplayName))
        { Changed(nameof(MuteGlyph)); Changed(nameof(MuteLabel)); }
    }

    internal void CollectPlaybackSample(AudioMeterReading reading)
    {
        if (!TryMatchMeterReading(reading.Source, out bool exact)) return;
        _playbackExact |= exact;
        if (reading.Status != AudioMeterStatus.Available || reading.Peak is not float peak || (reading.IsMuted ?? Source.IsMuted)) return;
        _playbackSignal |= peak * (reading.VolumeScalar ?? Source.Volume / 100f) > .0001f;
    }

    private bool TryMatchMeterReading(AudioMeterSource source, out bool exact)
    {
        exact = false;
        if (source.IsEndpoint != Source.IsEndpoint || (Source.IsApplication && source.ProcessId != Source.ProcessId)) return false;
        exact = string.Equals(source.EndpointId, Source.EndpointId, StringComparison.OrdinalIgnoreCase)
            && (source.IsEndpoint || string.Equals(source.SessionInstanceId, Source.SessionInstanceId, StringComparison.Ordinal));
        return exact || (Source.IsApplication && Source.SessionCount > 1);
    }

    internal bool UpdatePlaybackState(long now, TimeProvider timeProvider)
    {
        bool wasPlaying = IsPlaying;
        if (_playbackExact && _playbackSignal) _lastPlaybackSignal = now;
        else if (_lastPlaybackSignal is long last && timeProvider.GetElapsedTime(last, now) >= TimeSpan.FromSeconds(2)) _lastPlaybackSignal = null;
        _playbackExact = _playbackSignal = false;
        return wasPlaying != IsPlaying;
    }

    internal void ResetPlayback()
    {
        _lastPlaybackSignal = null;
        _playbackExact = _playbackSignal = false;
    }

    internal void UpdateMeter(AudioMeterSnapshot? snapshot, AudioMixerMode mode)
        => UpdateMeter(snapshot, mode, snapshot is { ErrorCode: null } ? snapshot.Batch.Readings : null);

    internal void UpdateMeter(AudioMeterSnapshot? snapshot, AudioMixerMode mode, IReadOnlyList<AudioMeterReading>? candidateReadings)
    {
        if (_disposed) return;
        if (snapshot != null && ReferenceEquals(_lastMeterSnapshot, snapshot) && _lastMeterMode == mode
            && _lastMeterSessionCount == Source.SessionCount
            && string.Equals(_lastMeterEndpointId, Source.EndpointId, StringComparison.OrdinalIgnoreCase))
        {
            if (_level > 0 || _peak > 0 || _pendingVolume.HasValue || _pendingMute.HasValue)
            {
                UpdateSignalPresentation();
            }
            return;
        }

        bool endpointChanged = !string.Equals(_lastMeterEndpointId, Source.EndpointId, StringComparison.OrdinalIgnoreCase);
        _lastMeterSnapshot = snapshot;
        _lastMeterMode = mode;
        _lastMeterSessionCount = Source.SessionCount;
        _lastMeterEndpointId = Source.EndpointId;
        if (endpointChanged)
        {
            _levelEnvelope.Reset();
            _peakEnvelope.Reset();
        }

        bool available = false, incomplete = false, exact = false;
        bool hasControls = false, allHaveControls = true, controlsMatchVolume = true, controlsMatchMute = true;
        bool sessionUnmuted = false, sessionAudible = false;
        var controlHash = new HashCode();
        float maximum = 0;
        float postVolumeMaximum = 0;
        int contributors = 0;
        if (snapshot is { ErrorCode: null } && candidateReadings != null)
        {
            for (int i = 0; i < candidateReadings.Count; i++)
            {
                AudioMeterReading reading = candidateReadings[i];
                if (reading.Source.Mode != mode || !TryMatchMeterReading(reading.Source, out bool exactReading)) continue;
                contributors++;
                exact |= exactReading;
                if (reading.Status == AudioMeterStatus.Available && reading.Peak is float value) { maximum = Math.Max(maximum, value); available = true; }
                else incomplete = true;
                if (mode == AudioMixerMode.Output && !Source.IsEndpoint)
                {
                    if (reading.VolumeScalar is float scalar && float.IsFinite(scalar) && reading.IsMuted is bool muted && reading.Peak is float raw)
                    {
                        hasControls = true;
                        sessionUnmuted |= !muted;
                        sessionAudible |= !muted && scalar > 0;
                        postVolumeMaximum = Math.Max(postVolumeMaximum, muted ? 0 : raw * scalar);
                        controlHash.Add(reading.Source); controlHash.Add(scalar); controlHash.Add(muted);
                        controlsMatchVolume &= !_pendingVolume.HasValue || Math.Abs(scalar - _pendingVolume.Value / 100f) < .0005f;
                        controlsMatchMute &= !_pendingMute.HasValue || muted == _pendingMute.Value;
                    }
                    else
                    {
                        allHaveControls = false;
                        if (reading.VolumeScalar.HasValue || reading.IsMuted.HasValue) incomplete = true;
                    }
                }
            }
            if (Source.IsApplication && (snapshot.Batch.Truncated ||
                (snapshot.Batch.CompleteModes & (mode == AudioMixerMode.Output ? AudioMeterModes.Output : AudioMeterModes.Input)) == 0
                || contributors < Source.SessionCount)) incomplete = true;
        }
        available &= !incomplete && exact && (!hasControls || allHaveControls);
        int nextHash = controlHash.ToHashCode();
        if (hasControls && (!_hasSessionControls || nextHash != _sessionControlHash))
        {
            _levelEnvelope.Reset();
            _peakEnvelope.Reset();
        }
        _hasSessionControls = hasControls;
        _sessionUnmuted = sessionUnmuted;
        _sessionAudible = sessionAudible;
        _sessionControlHash = nextHash;
        _postVolumePeak = available ? postVolumeMaximum : 0;
        if (available && hasControls && controlsMatchVolume) _pendingVolume = null;
        if (available && hasControls && controlsMatchMute) _pendingMute = null;
        if (_meterAvailable != available)
        {
            _meterAvailable = available;
            PropertyChanged?.Invoke(this, MeterAvailableChangedArgs);
            PropertyChanged?.Invoke(this, MeterHelpChangedArgs);
        }
        _rawPeak = available ? maximum : 0;
        UpdateSignalPresentation();
    }

    private void UpdateSignalPresentation()
    {
        bool output = _mixer.MixerMode == AudioMixerMode.Output;
        long now = _timeProvider.GetTimestamp();
        bool pendingExpired = false;
        if (_pendingVolume.HasValue && now >= _pendingVolumeUntil) { _pendingVolume = null; pendingExpired = true; }
        if (_pendingMute.HasValue && now >= _pendingMuteUntil) { _pendingMute = null; pendingExpired = true; }
        if (pendingExpired)
        {
            _levelEnvelope.Reset();
            _peakEnvelope.Reset();
        }
        bool useSessionControls = _hasSessionControls && !_pendingVolume.HasValue && !_pendingMute.HasValue;
        bool muted = _pendingMute ?? (_hasSessionControls ? !_sessionUnmuted : Source.IsMuted);
        bool audible = useSessionControls ? _sessionAudible : !muted && Source.Volume > 0;
        double signal = !output ? _rawPeak : useSessionControls ? _postVolumePeak
            : muted ? 0 : _rawPeak * Math.Clamp(Source.Volume / 100d, 0, 1);
        bool showSignal = _meterAvailable && (!output || audible);
        double signalDb = showSignal ? AudioMeterPresentation.ToDb(signal) : AudioMeterPresentation.FloorDb;
        double levelDb = showSignal ? _levelEnvelope.Update(signalDb, now) : AudioMeterPresentation.FloorDb;
        double heldDb = showSignal ? _peakEnvelope.Update(signalDb, now) : AudioMeterPresentation.FloorDb;
        if (!showSignal)
        {
            _levelEnvelope.Reset();
            _peakEnvelope.Reset();
        }
        double level = !showSignal || levelDb <= AudioMeterPresentation.FloorDb ? 0 : AudioMeterPresentation.DbToPercent(levelDb);
        double peak = !showSignal || heldDb <= AudioMeterPresentation.FloorDb ? 0 : AudioMeterPresentation.DbToPercent(heldDb);
        if (ShouldUpdateMeterValue(_level, level)) { _level = level; PropertyChanged?.Invoke(this, LevelChangedArgs); }
        if (ShouldUpdateMeterValue(_peak, peak)) { _peak = peak; PropertyChanged?.Invoke(this, PeakChangedArgs); }
    }

    private static bool ShouldUpdateMeterValue(double current, double next) =>
        current != next && (next == 0 || current == 0 || Math.Abs(current - next) >= MeterDisplayEpsilon);

    private void Changed(string name) => PropertyChanged?.Invoke(this, new(name));

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        Source.PropertyChanged -= SourceChanged;
        ToggleMuteCommand.Dispose();
        _selectApplication?.Dispose();
        _toggleSelection?.Dispose();
        _toggleRouting?.Dispose();
        _togglePin?.Dispose();
        ReleaseIcon();
        _icon = null;
    }
}
