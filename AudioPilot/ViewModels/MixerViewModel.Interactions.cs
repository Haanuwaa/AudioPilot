using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Data;
using AudioPilot.Coordinators;
using AudioPilot.Localization;
using AudioPilot.Models;

namespace AudioPilot.ViewModels;

public partial class MixerViewModel
{
    private HashSet<AudioSessionItem>? _selectedApplications;
    private Dictionary<AudioSessionItem, float>? _groupDrag;
    private AudioSessionItem? _groupAnchor;
    private bool _propagatingGroup;
    private bool _selectingApplications;
    private bool _recalledGroup;
    private ListCollectionView? _groupedSessions;
    private RelayCommand? _applicationCommand, _expandApplicationCommand, _clearGroupCommand, _selectionModeCommand, _toggleAppSelectionCommand;
    public event PropertyChangedEventHandler? PropertyChanged;
    public ICollectionView GroupedSessions
    {
        get
        {
            if (_groupedSessions == null)
            {
                _groupedSessions = new(Sessions);
                _groupedSessions.GroupDescriptions.Add(new PropertyGroupDescription(nameof(AudioSessionItem.IsApplication)));
            }
            return _groupedSessions;
        }
    }
    public bool CanGroupApplications => _mixerMode == AudioMixerMode.Output;
    public int SelectedApplicationCount => _selectedApplications?.Count ?? 0;
    public bool HasSelectedApplications => SelectedApplicationCount > 0;
    public bool HasMultipleSelectedApplications => SelectedApplicationCount > 1;
    public string GroupSelectionText => $"· {SelectedApplicationCount} selected";
    public string SelectionModeText => IsSelectingApplications ? "Done" : "Select apps";
    public LocalizedText SelectionModeLabel => new(IsSelectingApplications ? "Mixer_Done" : "Mixer_SelectApps");
    public bool IsSelectingApplications { get => _selectingApplications; private set { _selectingApplications = value; InteractionChanged(); } }

    public RelayCommand ApplicationCommand => _applicationCommand ??= new(parameter =>
    {
        if (parameter is AudioSessionItem item) ToggleApplicationSelection(item, enterSelectionMode: true);
    });
    public RelayCommand ExpandApplicationCommand => _expandApplicationCommand ??= new(parameter => { if (parameter is AudioSessionItem item) ToggleApplicationDetails(item); });
    public RelayCommand ClearApplicationSelectionCommand => _clearGroupCommand ??= new(_ => ClearApplicationSelection());
    public RelayCommand ToggleApplicationSelectionCommand => _toggleAppSelectionCommand ??= new(parameter => { if (parameter is AudioSessionItem item) ToggleApplicationSelection(item); });
    public RelayCommand ToggleApplicationSelectionModeCommand => _selectionModeCommand ??= new(_ =>
    {
        if (CanGroupApplications && !_disposed)
        {
            IsSelectingApplications = !IsSelectingApplications;
            InteractionChanged(nameof(SelectionModeText));
            InteractionChanged(nameof(SelectionModeLabel));
        }
    });
    public void ToggleApplicationSelection(AudioSessionItem item) => ToggleApplicationSelection(item, enterSelectionMode: false);

    private void ToggleApplicationSelection(AudioSessionItem item, bool enterSelectionMode)
    {
        if (_disposed || !CanGroupApplications || !item.IsApplication || !IsCurrentInteractionRow(item)) return;
        EndGroupVolumeEdit();
        _recalledGroup = false;
        _selectedApplications ??= [];
        bool added = _selectedApplications.Add(item);
        if (!added) _selectedApplications.Remove(item);
        item.IsGroupSelected = added;
        if (added && enterSelectionMode && !IsSelectingApplications) IsSelectingApplications = true;
        else if (!added && _selectedApplications.Count == 0 && IsSelectingApplications) IsSelectingApplications = false;
        NotifySelectionChanged();
    }

    public void ClearApplicationSelection()
    {
        _recalledGroup = false;
        EndGroupVolumeEdit();
        if (_selectedApplications != null)
        {
            foreach (var item in _selectedApplications) item.IsGroupSelected = false;
            _selectedApplications.Clear();
        }
        IsSelectingApplications = false;
        NotifySelectionChanged();
    }

    internal bool RecallGroup(IReadOnlySet<AudioSessionItem> members)
    {
        if (_disposed || !CanGroupApplications) return false;
        var live = members.Where(item => item.IsApplication && !item.IsInputRow && IsCurrentInteractionRow(item)).ToHashSet();
        if (live.Count == 0) return false;
        ClearApplicationSelection();
        _selectedApplications = live;
        foreach (var item in live) item.IsGroupSelected = true;
        _recalledGroup = true;
        IsSelectingApplications = true;
        NotifySelectionChanged();
        return true;
    }

    public void BeginGroupVolumeEdit(AudioSessionItem anchor)
    {
        EndGroupVolumeEdit();
        if (!CanGroupApplications || !IsCurrentInteractionRow(anchor)) return;
        if (!anchor.IsGroupSelected) { ClearApplicationSelection(); return; }
        if (SelectedApplicationCount < 2) return;
        _groupAnchor = anchor;
        _groupDrag = CaptureGroupVolumes(_selectedApplications!);
    }

    internal Dictionary<AudioSessionItem, float> CaptureGroupVolumes(HashSet<AudioSessionItem> selection)
    {
        var volumes = new Dictionary<AudioSessionItem, float>(selection.Count);
        foreach (var item in selection)
            if (IsCurrentInteractionRow(item)) volumes.Add(item, item.Volume);
        return volumes;
    }

    public void EndGroupVolumeEdit(AudioSessionItem? anchor = null)
    {
        if (anchor != null && !ReferenceEquals(anchor, _groupAnchor)) return;
        _groupDrag = null; _groupAnchor = null;
    }

    internal void PropagateGroupVolume(AudioSessionItem anchor)
    {
        if (_propagatingGroup || !ReferenceEquals(_groupAnchor, anchor) || _groupDrag == null) return;
        _propagatingGroup = true;
        try { ApplyGroupVolumeOffsets(anchor, _groupDrag); }
        finally { _propagatingGroup = false; }
    }

    private void ApplyGroupVolumeOffsets(AudioSessionItem anchor, Dictionary<AudioSessionItem, float> originalVolumes)
    {
        if (!originalVolumes.TryGetValue(anchor, out float baseline)) return;
        float delta = anchor.Volume - baseline;
        foreach (var (item, volume) in originalVolumes)
            if (!ReferenceEquals(item, anchor) && IsCurrentInteractionRow(item)) item.Volume = Math.Clamp(volume + delta, 0f, 100f);
    }

    internal bool IsCurrentInteractionRow(AudioSessionItem item) => !_disposed && !HasParkedRows && IsRegisteredRow(item);

    private bool CanUnmuteMixerRow(AudioSessionItem item) =>
        (!item.IsEndpoint && !item.IsRecordingApplication) || _audio?.ResolveSwitchMuteOverride is not { } resolve || resolve(item.IsOutputEndpoint, false) == false;

    internal void SetPresentationVolume(AudioSessionItem item, float volume, Dictionary<AudioSessionItem, float>? originalVolumes = null)
    {
        if (!float.IsFinite(volume) || !item.CanEditLevel || !IsCurrentInteractionRow(item)) return;
        volume = Math.Clamp(volume, 0, 100);
        if (item.IsOutputEndpoint && _audio != null)
        {
            decimal? cap = _audio.GetOutputVolumeCap(item.EndpointId, stableId: item.EndpointStableId, deviceName: item.EndpointName);
            if (cap.HasValue)
            {
                volume = OutputVolumeCapPolicy.ClampPercent(volume, cap);
            }
        }
        if (Math.Abs(item.Volume - volume) < 0.01f) return;
        if (CanGroupApplications && item.IsApplication && originalVolumes is { Count: > 1 } && originalVolumes.ContainsKey(item))
        {
            ApplyGroupVolumeEdit(item, originalVolumes, volume);
            return;
        }
        bool wasPropagating = _propagatingGroup;
        _propagatingGroup = true;
        try { item.Volume = volume; }
        finally { _propagatingGroup = wasPropagating; }
    }

    internal void TogglePresentationMute(AudioSessionItem item, HashSet<AudioSessionItem>? selection = null, bool recalled = false)
    {
        if (!item.CanEditLevel || !IsCurrentInteractionRow(item)) return;
        if (CanGroupApplications && item.IsApplication && selection is { Count: > 1 } && selection.Contains(item))
            SetGroupMute(recalled ? selection.Any(static row => !row.IsMuted) : !item.IsMuted, selection);
        else if (!item.IsMuted || CanUnmuteMixerRow(item)) item.IsMuted = !item.IsMuted;
    }

    private static bool IsApplicationProcessCurrent(AudioSessionItem item)
    {
        if (!item.IsApplication || !item.ProcessStartedTicks.HasValue || !item.ProcessId.HasValue) return true;
        return ProcessEnumerationHelper.TryGetRunningStartTimeUtcTicks(item.ProcessId.Value, out long startedUtcTicks, out _)
            && startedUtcTicks == item.ProcessStartedTicks.Value;
    }

    private void NotifySelectionChanged()
    {
        InteractionChanged(nameof(SelectedApplicationCount)); InteractionChanged(nameof(HasSelectedApplications)); InteractionChanged(nameof(GroupSelectionText));
        InteractionChanged(nameof(SelectionModeText));
        InteractionChanged(nameof(SelectionModeLabel));
        InteractionChanged(nameof(HasMultipleSelectedApplications));
    }

    private void InteractionChanged([CallerMemberName] string? property = null) => PropertyChanged?.Invoke(this, new(property));

    private void RemoveInteractionRow(AudioSessionItem item)
    {
        if (_selectedApplications?.Remove(item) == true)
        {
            item.IsGroupSelected = false;
            if (ReferenceEquals(item, _groupAnchor) || _selectedApplications.Count < 2) EndGroupVolumeEdit();
            else _groupDrag?.Remove(item);
            if (_selectedApplications.Count == 0 && IsSelectingApplications) IsSelectingApplications = false;
            NotifySelectionChanged();
        }
        _mainRouting?.Remove(item);
        _quickRouting?.Remove(item);
    }

    public void ResetMixerInteractions(bool shutdown = false)
    {
        ClearApplicationSelection();
        _mainRouting?.Close();
        if (!shutdown) return;
        _quickRouting?.Close();
        AppDebouncedBackgroundWorkCoordinator.CancelAndDispose(ref _routingLifetimeCts);
    }
}
