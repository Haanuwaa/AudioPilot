using AudioPilot.Models;

namespace AudioPilot.Tests.TestDoubles;

internal sealed class RecordingOverlayPresenter : OverlayService.IOverlayPresenter
{
    public OverlayIcon Icon { get; private set; }
    public void SetIcon(OverlayIcon icon) => Icon = icon;
    public List<SwitchHint> SwitchHints { get; } = [];
    public void SetSwitchHint(SwitchHint hint) => SwitchHints.Add(hint);

    public int StackAdvancePixels { get; set; } = 100;
    public int DisposeCount { get; private set; }
    public int MessageUpdateCount { get; private set; }
    public int ActionUpdateCount { get; private set; }
    public int DeviceUpdateCount { get; private set; }
    public int RoutineUpdateCount { get; private set; }
    public int RoutinePartialUpdateCount { get; private set; }
    public int MediaUpdateCount { get; private set; }
    public int ShowCount { get; private set; }
    public int ApplyDisplayOptionsCount { get; private set; }
    public double DurationSeconds { get; private set; }
    public List<int?> StackOffsets { get; } = [];
    public List<(OverlayDeviceKind? kind, string header, string? deviceName)> Messages { get; } = [];
    public List<(OverlayActionStateKind stateKind, string message)> ActionMessages { get; } = [];
    public List<string?> ActionDetails { get; } = [];
    public List<(string header, string title, string? artist, string? detail)> MediaMessages { get; } = [];
    public List<(string? title, string? artist, string? sourceAppUserModelId, string? albumTitle)> MediaArtworkRequests { get; } = [];
    public List<AudioStatusSnapshot> AudioStatusSnapshots { get; } = [];

    public void UpdateAudioStatusContent(AudioStatusSnapshot snapshot) => AudioStatusSnapshots.Add(snapshot);

    public void UpdateContent(string message)
    {
        MessageUpdateCount++;
        Messages.Add((null, message, null));
    }

    public void UpdateContent(OverlayActionStateKind stateKind, string message, string? detail = null)
    {
        ActionUpdateCount++;
        ActionMessages.Add((stateKind, message));
        ActionDetails.Add(detail);
    }

    public void UpdateContent(OverlayDeviceKind kind, string header, string deviceName, OverlayActionStateKind? headerState = null, bool verbatim = false)
    {
        DeviceUpdateCount++;
        Messages.Add((kind, header, deviceName));
    }

    public void UpdateForegroundAppContent(string header, string appName, OverlayActionStateKind? headerState, ForegroundProcessTarget target) =>
        UpdateContent(OverlayDeviceKind.Output, header, appName, headerState);

    public void UpdateRoutineContent(string header, string? outputDeviceName, string? inputDeviceName)
    {
        RoutineUpdateCount++;
        Messages.Add((null, header, outputDeviceName ?? inputDeviceName));
    }

    public void UpdateRoutinePartialContent(string header, string? outputDeviceName, string? inputDeviceName, string? failedOutputDeviceName, string? failedInputDeviceName)
    {
        RoutinePartialUpdateCount++;
        Messages.Add((null, header, outputDeviceName ?? inputDeviceName ?? failedOutputDeviceName ?? failedInputDeviceName));
    }

    public void UpdateContent(string header, string title, string? artist, string? detail, bool reserveArtworkSpace, string? sourceAppUserModelId, string? albumTitle)
    {
        MediaUpdateCount++;
        Messages.Add((null, header, title));
        MediaMessages.Add((header, title, artist, detail));
    }

    public void LoadMediaArtwork(global::Windows.Storage.Streams.IRandomAccessStreamReference artwork, Func<bool>? isCurrent, string? title = null, string? artist = null, string? sourceAppUserModelId = null, string? albumTitle = null)
        => MediaArtworkRequests.Add((title, artist, sourceAppUserModelId, albumTitle));

    public OverlayMonitorMode LastMonitorMode { get; private set; } = OverlayMonitorMode.Cursor;

    public void ApplyDisplayOptions(OverlayPosition position, double durationSeconds, int stackIndex, int? stackOffsetPixels = null, OverlayMonitorMode monitorMode = OverlayMonitorMode.Cursor)
    {
        ApplyDisplayOptionsCount++;
        DurationSeconds = durationSeconds;
        LastMonitorMode = monitorMode;
        StackOffsets.Add(stackOffsetPixels);
    }

    public void ShowOverlay()
    {
        ShowCount++;
    }

    public void Dispose()
    {
        DisposeCount++;
    }
}
