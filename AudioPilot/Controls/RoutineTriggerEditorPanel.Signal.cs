using System.Windows.Threading;
using AudioPilot.Services.Routines;
using AudioPilot.ViewModels;

namespace AudioPilot.Controls;

public partial class RoutineTriggerEditorPanel
{
    private DispatcherTimer? _previewTimer;
    private PlaybackSignalPreview? _preview;
    private RoutineTriggerDraftViewModel? _previewDraft;
    private System.Windows.Window? _previewOwner;
    private string? _previewTarget;
    private int? _displayedDb;
    private SignalStage _displayedStage;

    private void UpdatePreviewVisibility()
    {
        StopPreview();
        if (!IsLoaded || !SignalPanel.IsVisible || SignalPanel.DataContext is not RoutineTriggerDraftViewModel) return;
        _previewDraft = (RoutineTriggerDraftViewModel)SignalPanel.DataContext;
        _previewDraft.PropertyChanged += OnPreviewDraftChanged;
        _previewOwner = System.Windows.Window.GetWindow(this);
        _previewOwner?.StateChanged += OnPreviewOwnerChanged;
        UpdatePreviewTarget();
    }

    private void OnPreviewOwnerChanged(object? sender, EventArgs args) => UpdatePreviewTarget();

    private void OnPreviewDraftChanged(object? sender, System.ComponentModel.PropertyChangedEventArgs args)
    {
        if (args.PropertyName == nameof(RoutineTriggerDraftViewModel.TriggerAppPath)) UpdatePreviewTarget();
        else if (_preview != null && args.PropertyName is nameof(RoutineTriggerDraftViewModel.SignalThreshold)
            or nameof(RoutineTriggerDraftViewModel.SignalReleaseThreshold)
            or nameof(RoutineTriggerDraftViewModel.SignalQuiet)
            or nameof(RoutineTriggerDraftViewModel.SignalMinimum)
            or nameof(RoutineTriggerDraftViewModel.SignalCooldown))
            _preview.Configure(_previewDraft?.CaptureSignal());
    }

    private void StopPreview()
    {
        _previewDraft?.PropertyChanged -= OnPreviewDraftChanged;
        _previewOwner?.StateChanged -= OnPreviewOwnerChanged;
        _previewDraft = null;
        _previewOwner = null;
        UpdatePreviewTarget();
    }

    private void UpdatePreviewTarget()
    {
        if (_previewTimer != null)
        {
            _previewTimer.Stop();
            _previewTimer.Tick -= RefreshPreview;
        }

        _preview?.Dispose();
        _preview = null;
        _previewTarget = null;
        DisplayPreview(default);
        if (_previewDraft == null || _previewOwner?.WindowState == System.Windows.WindowState.Minimized) return;
        string target = RoutineTriggerPathHelper.NormalizeTriggerTarget(_previewDraft.TriggerAppPath);
        if (!RoutineTriggerPathHelper.LooksLikeSupportedStartupTarget(target)) return;
        // Debounce typing and start discovery only for a valid target in a visible editor.
        _previewTarget = target;
        _previewTimer ??= new(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(100) };
        _previewTimer.Tick += RefreshPreview;
        _previewTimer.Start();
    }

    private void RefreshPreview(object? sender, EventArgs args)
    {
        if (_previewTarget == null || _previewDraft?.ShowSignalSettings != true)
        {
            StopPreview();
            return;
        }

        _preview ??= new PlaybackSignalPreview(_previewTarget, _previewDraft.CaptureSignal());
        DisplayPreview(_preview.Read());
    }

    internal void DisplayPreview(SignalPreviewReading reading)
    {
        if (_displayedStage != reading.Stage)
        {
            _displayedStage = reading.Stage;
            SignalStageLabel.Tag = reading.Stage.ToString();
        }
        if (SignalStageProgress.Value != reading.Progress) SignalStageProgress.Value = reading.Progress;
        float? level = reading.Level;
        int? db = level.HasValue ? (int)MathF.Round(level.Value) : null;
        if (_displayedDb == db) return;
        _displayedDb = db;
        DisplayLevel(SignalMeter, SignalReading, db);
    }
}
