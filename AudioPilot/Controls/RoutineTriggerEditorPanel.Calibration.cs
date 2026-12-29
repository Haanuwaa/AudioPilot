using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Threading;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Services.Speech;

namespace AudioPilot.Controls;

public partial class RoutineTriggerEditorPanel
{
    private SpeechPreview? _calibrationSource;
    private CalibrationResult _suggestion;
    private string? _calibrationMessage;

    private void SpeechCalibrate_Click(object sender, RoutedEventArgs e)
    {
        var check = new SpeechCalibration();
        StartSpeechPreview((app, settings, report) => SpeechAnalysis.StartTest(app, settings, report, check), check);
    }

    private void ClearCalibration()
    {
        _calibrationSource = null;
        _suggestion = default;
        _calibrationMessage = null;
        CalibrationProgress.Visibility = Visibility.Collapsed;
        CalibrationProgress.Value = 0;
        CalibrationApply.Visibility = CalibrationMessage.Visibility = Visibility.Collapsed;
    }

    private void ShowCalibration(LocalizedText message)
    {
        if (_calibrationMessage == message.Key) return;
        _calibrationMessage = message.Key;
        LocalizationContext.SetText(CalibrationMessage, TextBlock.TextProperty, message);
        CalibrationMessage.Visibility = Visibility.Visible;
        if (CalibrationMessage.IsVisible && UIElementAutomationPeer.FromElement(CalibrationMessage) is { } peer)
            peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
        if (SpeechStopButton.IsKeyboardFocused || SpeechCalibrateButton.IsKeyboardFocused)
            CalibrationMessage.BringIntoView();
    }

    private void ShowCalibrationReading(SpeechPreview test, SpeechPreviewReport report)
    {
        var check = test.Calibration!;
        if (report.WaitingForCapture || report.Unavailable || report.SourceLimit || report.Stage == CalibrationStage.Interrupted)
        {
            StopSpeechPreview();
            _calibrationSource = test;
            if (report.SourceLimit) SpeechReading.Tag = "SourceLimit";
            else ShowCalibration(new(report.WaitingForCapture ? "Routine_CalibrateApp" : "Routine_CalibrateRetry"));
            return;
        }
        if (report is { Microphone: null, ShowSourceHints: true })
        {
            CalibrationProgress.Visibility = Visibility.Collapsed;
            CalibrationMessage.Visibility = Visibility.Collapsed;
            _calibrationMessage = null;
            SpeechReading.Tag = "CheckMic";
            return;
        }
        SpeechReading.Tag = null;
        CalibrationProgress.Value = report.Progress;
        CalibrationProgress.Visibility = Visibility.Visible;
        switch (report.Stage)
        {
            case CalibrationStage.Quiet:
                ShowCalibration(new("Routine_CalibrateQuiet"));
                break;
            case CalibrationStage.Prompt:
                ShowCalibration(new("Routine_CalibrateSpeak"));
                _ = Dispatcher.InvokeAsync(() =>
                {
                    if (_speechTest == test && test.Generation == SpeechAnalysis.Generation)
                        check.BeginSpeaking();
                }, DispatcherPriority.Loaded);
                break;
            case CalibrationStage.Complete:
                var result = check.Evaluate(test.Settings.ForSource(true));
                StopSpeechPreview();
                if (test.Generation != SpeechAnalysis.Generation || _speechDraft?.CaptureSpeech() != test.Settings ||
                    _speechDraft.TriggerAppPath != test.App) return;
                _calibrationSource = test;
                if (result.Outcome == CalibrationOutcome.Suggest)
                {
                    _suggestion = result;
                    ShowCalibration(new("Routine_CalibrateSuggest",
                        new LocalizedText($"Routine_Speech{result.Sensitivity}"), result.MinimumMilliseconds));
                    CalibrationApply.Visibility = Visibility.Visible;
                    if (SpeechCalibrateButton.IsKeyboardFocused) CalibrationApply.BringIntoView();
                }
                else ShowCalibration(new(result.Outcome switch
                {
                    CalibrationOutcome.Keep => "Routine_CalibrateKeep",
                    CalibrationOutcome.WeakSpeech => "Routine_CalibrateWeak",
                    CalibrationOutcome.Background => "Routine_CalibrateNoise",
                    CalibrationOutcome.Timing => "Routine_CalibrateTiming",
                    _ => "Routine_CalibrateRetry",
                }));
                break;
        }
    }

    private void CalibrationApply_Click(object sender, RoutedEventArgs e)
    {
        var draft = _speechDraft;
        var result = _suggestion;
        if (_calibrationSource is not { } source || result.Outcome != CalibrationOutcome.Suggest ||
            source.Generation != SpeechAnalysis.Generation || draft?.CaptureSpeech() != source.Settings ||
            draft.TriggerAppPath != source.App || !SpeechCalibrateButton.IsEnabled) return;

        // Keep inherited conversation settings inherited unless the suggestion actually changes them.
        var original = source.Settings.ForSource(true);
        bool conversation = original.Source == SpeechSource.Conversation;
        ClearCalibration();
        if (result.Sensitivity != original.Sensitivity)
        {
            if (conversation) draft.SpeechMicrophoneSensitivityIndex = (int)result.Sensitivity + 1;
            else draft.SpeechSensitivityIndex = (int)result.Sensitivity;
        }
        if (result.MinimumMilliseconds != original.MinimumActiveMilliseconds)
        {
            string minimum = result.MinimumMilliseconds.ToString(System.Globalization.CultureInfo.CurrentCulture);
            if (conversation) draft.SpeechMicrophoneMinimum = minimum;
            else draft.SignalMinimum = minimum;
        }
        if (conversation) draft.IsMicrophoneTuningExpanded = true;
        else if (result.MinimumMilliseconds != original.MinimumActiveMilliseconds) draft.IsSignalTimingExpanded = true;
        SpeechTestButton.Focus();
    }
}
