using System.ComponentModel;
using System.Windows;
using System.Windows.Threading;
using AudioPilot.Models;
using AudioPilot.Services.Speech;
using AudioPilot.ViewModels;

namespace AudioPilot.Controls;

public partial class RoutineTriggerEditorPanel
{
    private RoutineTriggerDraftViewModel? _speechDraft;
    private Window? _speechOwner;
    private SpeechPreview? _speechTest;
    private DispatcherTimer? _speechTimeout;

    private sealed class SpeechPreview(string? app, SpeechSettings settings)
    {
        public string? App { get; } = app;
        public SpeechSettings Settings { get; } = settings;
        public int Generation { get; } = SpeechAnalysis.Generation;
        public IDisposable? Lease { get; set; }
    }

    // Opening the editor never requests a capture lease. Only the explicit test
    // gesture can start a preview, after a separate source-specific authorization.
    private void UpdateSpeechVisibility()
    {
        DetachSpeechPreview();
        // The initial binding pass can happen before the window is loaded.
        // Never retain an offscreen editor through the session-wide event.
        if (IsLoaded && SpeechPanel.IsVisible) AttachSpeechPreview();
        else RefreshSpeechAccess();
    }

    internal void AttachSpeechPreview()
    {
        if (_speechDraft != null || SpeechPanel.DataContext is not RoutineTriggerDraftViewModel draft) return;
        _speechDraft = draft;
        draft.PropertyChanged += OnSpeechDraftChanged;
        _speechOwner = Window.GetWindow(this);
        _speechOwner?.StateChanged += OnSpeechOwnerChanged;
        SpeechAnalysis.Changed += OnSpeechPermissionChanged;
        RefreshSpeechAccess();
    }

    private void DetachSpeechPreview()
    {
        if (_speechDraft == null) return;
        SpeechAnalysis.Changed -= OnSpeechPermissionChanged;
        _speechOwner?.StateChanged -= OnSpeechOwnerChanged;
        _speechDraft.PropertyChanged -= OnSpeechDraftChanged;
        _speechDraft = null;
        _speechOwner = null;
        StopSpeechPreview();
    }

    private void OnSpeechOwnerChanged(object? sender, EventArgs args)
    {
        if (_speechOwner?.WindowState == WindowState.Minimized) StopSpeechPreview();
    }

    private void OnSpeechDraftChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (args.PropertyName is nameof(RoutineTriggerDraftViewModel.TriggerAppPath)
            or nameof(RoutineTriggerDraftViewModel.ShowSpeechSettings)
            or nameof(RoutineTriggerDraftViewModel.SpeechSourceIndex)
            or nameof(RoutineTriggerDraftViewModel.SelectedSpeechMicrophone)
            or nameof(RoutineTriggerDraftViewModel.SpeechSensitivityIndex)
            or nameof(RoutineTriggerDraftViewModel.RequireAppCapture)
            or nameof(RoutineTriggerDraftViewModel.SpeechMicrophoneSensitivityIndex)
            or nameof(RoutineTriggerDraftViewModel.SpeechMicrophoneMinimum)
            or nameof(RoutineTriggerDraftViewModel.SignalMinimum)
            or nameof(RoutineTriggerDraftViewModel.SignalQuiet)
            or nameof(RoutineTriggerDraftViewModel.SignalCooldown))
        {
            RefreshSpeechAccess();
        }
    }

    private void OnSpeechPermissionChanged()
    {
        if (Dispatcher.HasShutdownStarted) return;
        if (Dispatcher.CheckAccess()) UpdatePermission();
        else _ = Dispatcher.InvokeAsync(UpdatePermission);

        void UpdatePermission()
        {
            if (_speechDraft == null) return;
            bool revoked = SpeechConsent.IsChecked == true && !SpeechAnalysis.HasPermission;
            RefreshSpeechAccess();
            if (revoked && SpeechConsent.IsEnabled) SpeechReading.Tag = "PermissionEnded";
        }
    }

    private void RefreshSpeechAccess()
    {
        if (SpeechPanel.DataContext is not RoutineTriggerDraftViewModel draft || draft.CaptureSpeech() is not { } settings)
        {
            if (_speechTest != null) StopSpeechPreview();
            return;
        }
        SpeechNotice notice = SpeechAnalysis.GetNotice(draft.TriggerAppPath, settings);
        bool authorized = notice == SpeechNotice.None;
        bool missing = draft.ShowSpeechMicrophone && draft.SelectedSpeechMicrophone is not { IsMissing: false };
        // Refreshing the device list can rebind the same selection. Only stop when
        // the requested source, detector settings or permission actually changed.
        if (_speechTest is { } test && (!authorized || missing || test.Generation != SpeechAnalysis.Generation ||
            test.Settings != settings || test.App != draft.TriggerAppPath))
            StopSpeechPreview();
        SpeechConsent.IsChecked = authorized;
        SpeechConsent.IsEnabled = !missing && notice == SpeechNotice.PermissionRequired;
        SpeechTestButton.IsEnabled = authorized && !missing;
        SpeechRevokeButton.Visibility = SpeechAnalysis.HasPermission ? Visibility.Visible : Visibility.Collapsed;
        if (_speechTest == null)
        {
            SpeechConversationReadings.Visibility = Visibility.Collapsed;
            SpeechReading.Tag = !SpeechAnalysis.IsAvailable ||
                (settings.Source != SpeechSource.Microphone && !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348))
                ? "Unavailable" : missing ? "CheckMic" : null;
        }
    }

    private void SpeechConsent_Click(object sender, RoutedEventArgs e)
    {
        if (SpeechConsent.IsChecked == true && _speechDraft?.CaptureSpeech() is { IsValid: true } settings)
            SpeechAnalysis.Authorize(_speechDraft.TriggerAppPath, settings);
        RefreshSpeechAccess();
    }

    private void SpeechRevoke_Click(object sender, RoutedEventArgs e) => SpeechAnalysis.StopAll();

    private void SpeechTest_Click(object sender, RoutedEventArgs e) => StartSpeechPreview(SpeechAnalysis.StartTest);

    internal void StartSpeechPreview(Func<string?, SpeechSettings, Action<SpeechPreviewReport>, IDisposable> start)
    {
        if (_speechDraft?.CaptureSpeech() is not { IsValid: true } settings || _speechTest != null ||
            !SpeechTestButton.IsEnabled || !SpeechAnalysis.IsAuthorized(_speechDraft.TriggerAppPath, settings)) return;
        var test = new SpeechPreview(_speechDraft.TriggerAppPath, settings);
        _speechTest = test;
        SpeechReading.Tag = null;
        SpeechConversationReadings.Visibility = Visibility.Collapsed;
        SpeechTestButton.Visibility = Visibility.Collapsed;
        SpeechStopButton.Visibility = Visibility.Visible;
        SpeechStopButton.Focus();
        // Focus transfer can commit an edit that invalidates this source.
        if (_speechTest != test) return;
        _speechTimeout = new DispatcherTimer(DispatcherPriority.Normal, Dispatcher) { Interval = TimeSpan.FromSeconds(15) };
        _speechTimeout.Tick += SpeechTestExpired;
        _speechTimeout.Start();
        // Keep only the latest reading when the UI thread is busy.
        SpeechPreviewReport? last = null;
        bool queued = false;
        test.Lease = start(test.App, settings, report =>
        {
            lock (test)
            {
                if (last == report || Dispatcher.HasShutdownStarted) return;
                last = report;
                if (queued) return;
                queued = true;
            }
            _ = Dispatcher.InvokeAsync(RenderLatest);
        });

        void RenderLatest()
        {
            SpeechPreviewReport report;
            lock (test)
            {
                report = last!.Value;
                queued = false;
            }
            if (_speechTest == test && test.Generation == SpeechAnalysis.Generation)
                ShowSpeechReading(test, report);
        }
    }

    private void ShowSpeechReading(SpeechPreview test, SpeechPreviewReport report)
    {
        var settings = test.Settings;
        var source = settings.Source;
        string Status(bool? active, bool microphone) => active switch
        {
            true => "Detected",
            false => "Waiting",
            null when report.ShowSourceHints => microphone ? "CheckMic" : "CheckApp",
            null => "NoSource",
        };

        if (!report.Unavailable && !report.WaitingForCapture && source != SpeechSource.Application &&
            report.Microphone.HasValue && report.Input is { } input)
        {
            bool firstReading = SpeechInputPanel.Visibility != Visibility.Visible;
            SpeechInputName.Text = string.IsNullOrWhiteSpace(input.Name)
                ? SpeechMicCaption.Text : input.Name;
            if (firstReading || _microphoneDb != input.Decibels)
            {
                _microphoneDb = input.Decibels;
                DisplayLevel(SpeechInputMeter, SpeechInputDb, _microphoneDb);
            }
            bool wasQuiet = SpeechInputHint.Tag != null;
            SpeechInputHint.Tag = input.Quiet && report.Microphone == false
                ? (settings.MicrophoneSensitivity ?? settings.Sensitivity) == SpeechSensitivity.Sensitive
                    ? "QuietSensitive" : "Quiet"
                : null;
            SpeechInputPanel.Visibility = Visibility.Visible;
            // A compact editor may have room for the button but not the new rows.
            // Never take focus or follow every meter tick while the user scrolls.
            if (firstReading || (!wasQuiet && SpeechInputHint.Tag != null))
                _ = Dispatcher.InvokeAsync(() =>
                {
                    if (_speechTest == test && SpeechStopButton.IsKeyboardFocused && SpeechInputPanel.IsVisible)
                        SpeechInputPanel.BringIntoView();
                }, DispatcherPriority.Loaded);
        }
        else ClearMicrophoneReading();

        if (report.Unavailable)
        {
            StopSpeechPreview();
            SpeechReading.Tag = "Unavailable";
        }
        else if (source == SpeechSource.Conversation && !report.WaitingForCapture)
        {
            SpeechReading.Tag = report.SourceLimit ? "SourceLimit" : null;
            SpeechAppReading.Tag = Status(report.App, false);
            SpeechMicReading.Tag = Status(report.Microphone, true);
            SpeechConversationReadings.Visibility = Visibility.Visible;
        }
        else
        {
            SpeechConversationReadings.Visibility = Visibility.Collapsed;
            SpeechReading.Tag = report.WaitingForCapture ? "Capture"
                : report.SourceLimit ? "SourceLimit"
                : source == SpeechSource.Microphone ? Status(report.Microphone, true) : Status(report.App, false);
        }
    }

    private int? _microphoneDb;

    private void ClearMicrophoneReading()
    {
        if (SpeechInputPanel.Visibility == Visibility.Collapsed) return;
        SpeechInputPanel.Visibility = Visibility.Collapsed;
        SpeechInputName.Text = SpeechInputDb.Text = "";
        SpeechInputMeter.Level = 0;
        SpeechInputHint.Tag = null;
        _microphoneDb = null;
    }

    private void SpeechTestExpired(object? sender, EventArgs args) => StopSpeechPreview(expired: true);
    private void SpeechStop_Click(object sender, RoutedEventArgs e) => StopSpeechPreview();

    internal void StopSpeechPreview(bool expired = false)
    {
        var test = _speechTest;
        _speechTest = null;
        ClearMicrophoneReading();
        test?.Lease?.Dispose();
        if (_speechTimeout != null)
        {
            _speechTimeout.Stop();
            _speechTimeout.Tick -= SpeechTestExpired;
            _speechTimeout = null;
        }
        // A timeout may leave troubleshooting advice, never a stale speech reading.
        bool keepHints = expired && test != null && test.Generation == SpeechAnalysis.Generation;
        bool combined = SpeechConversationReadings.Visibility == Visibility.Visible;
        bool checkApp = keepHints && (combined ? SpeechAppReading.Tag : SpeechReading.Tag) is "CheckApp";
        bool checkMic = keepHints && (combined ? SpeechMicReading.Tag : SpeechReading.Tag) is "CheckMic";
        if (!checkApp || !checkMic)
        {
            SpeechReading.Tag = checkApp ? "CheckApp" : checkMic ? "CheckMic" : null;
            SpeechAppReading.Tag = null;
            SpeechMicReading.Tag = null;
            SpeechConversationReadings.Visibility = Visibility.Collapsed;
        }
        bool restoreFocus = SpeechStopButton.IsKeyboardFocused;
        SpeechStopButton.Visibility = Visibility.Collapsed;
        SpeechTestButton.Visibility = Visibility.Visible;
        if (restoreFocus && _speechDraft != null) SpeechTestButton.Focus();
    }
}
