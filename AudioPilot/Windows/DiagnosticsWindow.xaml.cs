using System.ComponentModel;
using System.Text;
using System.Windows;
using System.Windows.Controls;
using AudioPilot.Cli;
using AudioPilot.Localization;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Diagnostics;
using AudioPilot.Services.Speech;
using Microsoft.Win32;

namespace AudioPilot;

/// <summary>UI-safe snapshots and recent history already redacted by the shared formatter.</summary>
internal sealed record DiagnosticsReport(RuntimeHealthSnapshot Health, string History, DateTime? SettingsLastWritten = null,
    RuntimeProcessSnapshot? Process = null, IReadOnlyList<DiagnosticsOperation>? Operations = null, IReadOnlyList<DiagnosticsRoutine>? Routines = null);

internal sealed record DiagnosticsFolderActions(Func<(string Settings, string? Logs)> ReadLocations, Action<string> OpenFolder);
internal sealed record DiagnosticsAudioDefaultsCheck(DateTimeOffset CheckedUtc, AudioStatusSnapshot Status);

internal readonly record struct DiagnosticBundleSaveResult(bool Success, bool PartialExport = false, bool ExpectedMissingLogs = false)
{
    internal static DiagnosticBundleSaveResult FromExport(DiagnosticBundleExportResult result, bool loggingDisabled)
    {
        var missing = result.Entries.Where(static entry => entry.Status != "exported").ToArray();
        bool expected = loggingDisabled && result.CollectionIssues is not { Count: > 0 } && missing.Length > 0 && missing.All(static entry =>
            entry.SourceKind is "logs" or "current-log" or "backup-log" && entry.Status is "missing" or "missing-at-export");
        return new(true, result.PartialExport, expected);
    }
}

/// <summary>Collects a bounded, redacted diagnostic report only when requested by the user.</summary>
public partial class DiagnosticsWindow : Window
{
    private readonly Func<DiagnosticsReport> _capture;
    private readonly Func<string, CancellationToken, Task<DiagnosticBundleSaveResult>> _export;
    private readonly LocalizationService _localization;
    private readonly AppBuildInformation _buildInformation = AppBuildInformation.Current;
    private readonly Action<string> _copyText;
    private readonly Func<bool> _openHelp;
    private readonly DiagnosticsFolderActions? _folderActions;
    private readonly Func<string?> _chooseExportPath;
    private readonly Action<DiagnosticReviewTarget>? _reviewSetting;
    private readonly Func<CancellationToken, Task<ProcessMonitorDiagnosticResult>>? _testProcessMonitor;
    private readonly Func<CancellationToken, Task<DiagnosticsAudioDefaultsCheck>>? _checkAudioDefaults;
    private readonly CancellationTokenSource _lifetime;
    private readonly CancellationTokenRegistration _shutdown;
    private bool _closed;
    private bool _testingMonitor;
    private bool _checkingAudioDefaults;
    private bool _exporting;
    private bool _refreshing;
    private DiagnosticsReport? _lastReport;
    private DiagnosticsAudioDefaultsCheck? _lastAudioDefaultsCheck;

    internal DiagnosticsWindow(Func<DiagnosticsReport> capture, Func<string, Task<DiagnosticBundleSaveResult>> export, CancellationToken shutdownToken,
        Action<string>? copyText = null,
        Func<CancellationToken, Task<ProcessMonitorDiagnosticResult>>? testProcessMonitor = null, Func<string?>? chooseExportPath = null,
        Action<DiagnosticReviewTarget>? reviewSetting = null, DiagnosticsFolderActions? folderActions = null,
        Func<CancellationToken, Task<DiagnosticsAudioDefaultsCheck>>? checkAudioDefaults = null, LocalizationService? localization = null,
        Func<string, CancellationToken, Task<DiagnosticBundleSaveResult>>? exportWithCancellation = null, Func<bool>? openHelp = null, Logger? liveLogger = null)
    {
        _liveLogger = liveLogger ?? Logger.Instance;
        _capture = capture;
        _export = exportWithCancellation ?? ((path, _) => export(path));
        _copyText = copyText ?? Clipboard.SetText;
        _testProcessMonitor = testProcessMonitor;
        _checkAudioDefaults = checkAudioDefaults;
        _reviewSetting = reviewSetting;
        _folderActions = folderActions;
        _chooseExportPath = chooseExportPath ?? ChooseExportPath;
        _openHelp = openHelp ?? (() => AppHelp.TryOpen(Logger.Instance, nameof(DiagnosticsWindow), AppHelpTopic.Diagnostics));
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken);
        _localization = localization ?? LocalizationService.Default;
        LocalizationContext.SetService(this, _localization);
        InitializeComponent();
        OperationsMode.IsChecked = true;
        OverviewTab.IsChecked = true;
        MainWindowInteractionHelper.AttachBackgroundFocusReset(this);
        PropertyChangedEventManager.AddHandler(_localization, LanguageChanged, nameof(LocalizationService.Revision));
        BuildRows.ItemsSource = _buildInformation.GetDisplayRows(_localization);
        TestProcessMonitorButton.IsEnabled = testProcessMonitor != null;
        CheckAudioDefaultsButton.IsEnabled = checkAudioDefaults != null;
        _shutdown = shutdownToken.Register(() =>
        {
            if (AppDispatcherHelper.IsDispatcherUnavailable(Dispatcher)) return;
            try { _ = Dispatcher.BeginInvoke(new Action(() => { if (!_closed) Close(); })); }
            catch (InvalidOperationException) when (AppDispatcherHelper.IsDispatcherUnavailable(Dispatcher)) { }
        });
        Services.Speech.SpeechAnalysis.StatusChanged += SpeechStatusChanged;
        RefreshSpeech();
        RefreshReport();
        RefreshFolders();
    }

    private void SpeechStatusChanged()
    {
        if (!Dispatcher.HasShutdownStarted) _ = Dispatcher.InvokeAsync(RefreshSpeech);
    }

    private void RefreshSpeech()
    {
        if (_closed) return;
        bool allowed = SpeechAnalysis.HasPermission;
        SpeechNotice notices = SpeechAnalysis.RoutineNotices;
        SpeechGroup.Visibility = allowed || notices != SpeechNotice.None ? Visibility.Visible : Visibility.Collapsed;
        StopSpeech.Visibility = allowed ? Visibility.Visible : Visibility.Collapsed;
        string status = SpeechAnalysis.ActiveSourceKey is { } source
            ? _localization["Routine_SpeechActive"] + " · " + _localization[source]
            : allowed ? _localization["Routine_SpeechAllowed"] : "";
        if (notices.HasFlag(SpeechNotice.PermissionRequired)) Append("Routine_SpeechPending");
        if (notices.HasFlag(SpeechNotice.Unavailable)) Append("Routine_SpeechUnavailable");
        if (notices.HasFlag(SpeechNotice.SourceLimit)) Append("Routine_SpeechSourceLimit");
        SpeechStatus.Text = status;

        void Append(string key) => status = status.Length == 0 ? _localization[key] : status + Environment.NewLine + _localization[key];
    }

    private void StopSpeech_Click(object sender, RoutedEventArgs e) => Services.Speech.SpeechAnalysis.StopAll();

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        DialogWindowHelper.ApplyOwnerOrMainWindowTheme(this);
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        Services.Speech.SpeechAnalysis.StatusChanged -= SpeechStatusChanged;
        StopLiveLog();
        _sectionFind?.Dispose();
        PropertyChangedEventManager.RemoveHandler(_localization, LanguageChanged, nameof(LocalizationService.Revision));
        _lastReport = null;
        _previousResources = null;
        _resourceComparisonBaseline = null;
        RecentIssues.ItemsSource = null;
        OperationsList.ItemsSource = null;
        RoutineActivityList.ItemsSource = null;
        AdviceRows.ItemsSource = null;
        OperationAdvice.Content = null;
        _lifetime.Cancel();
        _shutdown.Dispose();
        _lifetime.Dispose();
        base.OnClosed(e);
    }

    private void SetStatus(LocalizedText text) => LocalizationContext.SetText(Status, TextBlock.TextProperty, text);

    private void LanguageChanged(object? sender, PropertyChangedEventArgs args)
    {
        if (_closed) return;
        RefreshLiveView();
        RefreshSpeech();
        var viewer = CurrentSectionViewer;
        double offset = viewer.VerticalOffset;
        bool atBottom = viewer.ScrollableHeight > 0 && offset >= viewer.ScrollableHeight - 1;
        if (_lastReport is { } report)
        {
            PopulateReport(report, languageChanged: true);
            ApplyHistoryFilter();
        }
        else BuildRows.ItemsSource = _buildInformation.GetDisplayRows(_localization);
        if (_lastAudioDefaultsCheck is { } check)
            ShowAudioDefaultsResult(check);
        viewer.UpdateLayout();
        RefreshSectionSearch();
        if (atBottom) viewer.ScrollToBottom();
        else viewer.ScrollToVerticalOffset(offset);
    }

    private async void Refresh_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || _lifetime.IsCancellationRequested || _refreshing) return;
        _refreshing = true;
        try { if (RetryMidiInput != null) await RetryMidiInput(); }
        finally { _refreshing = false; }
        if (_closed || _lifetime.IsCancellationRequested) return;
        RefreshReport(userInitiated: true);
        RefreshSectionSearch();
        RefreshFolders();
    }

    private void RefreshFolders()
    {
        SettingsFolderButton.Visibility = LogsFolderButton.Visibility = Visibility.Collapsed;
        if (_folderActions == null || _closed) return;
        try
        {
            var (settings, logs) = _folderActions.ReadLocations();
            bool shared = logs != null && string.Equals(System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(settings)),
                System.IO.Path.TrimEndingDirectorySeparator(System.IO.Path.GetFullPath(logs)), StringComparison.OrdinalIgnoreCase);
            LocalizationContext.SetText(SettingsFolderButton, ContentControl.ContentProperty, new(shared ? "Ui_OpenDataFolder" : "Ui_OpenSettingsFolder"));
            SettingsFolderButton.IsEnabled = true;
            LogsFolderButton.IsEnabled = logs != null;
            SettingsFolderButton.Visibility = Visibility.Visible;
            LogsFolderButton.Visibility = logs != null && !shared ? Visibility.Visible : Visibility.Collapsed;
        }
        catch (Exception ex)
        {
            Logger.Instance.Warning("DiagnosticsWindow", "storage-locations-unavailable", nameof(RefreshFolders), ex);
        }
    }

    private void OpenFolder_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || _lifetime.IsCancellationRequested || _folderActions == null) return;
        try
        {
            var (settings, logs) = _folderActions.ReadLocations();
            string? path = ReferenceEquals(sender, LogsFolderButton) ? logs : settings;
            if (path == null) { SetStatus(new("Diag_NoActiveLogFolderIsAvailable")); return; }
            _folderActions.OpenFolder(path);
            SetStatus(new("Diag_FolderOpened"));
            RefreshFolders();
        }
        catch (Exception ex)
        {
            Logger.Instance.Warning("DiagnosticsWindow", "storage-folder-open-failed", nameof(OpenFolder_Click), ex);
            SetStatus(new("Diag_TheFolderCouldNotBeOpenedCheck"));
        }
    }

    private void CopyBuildInfo_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || _lifetime.IsCancellationRequested) return;
        try
        {
            _copyText(_buildInformation.ToDisplayText());
            SetStatus(new("Diag_BuildInformationCopied"));
        }
        catch (Exception ex)
        {
            Logger.Instance.Warning("DiagnosticsWindow", "build-info-copy-failed", nameof(CopyBuildInfo_Click), ex);
            SetStatus(new("Diag_BuildInformationCouldNotBeCopiedTry"));
        }
    }

    private void CopyDiagnostics_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || _lifetime.IsCancellationRequested || _lastReport is not { } report) return;
        try
        {
            var text = new StringBuilder(_buildInformation.ToDisplayText());
            text.AppendLine().AppendLine($"Snapshot: {report.Health.CapturedUtc:O}");
            text.AppendLine().AppendLine("Runtime health");
            foreach (HealthRow row in HealthRows.Items)
                text.Append(row.Key).Append(": ").AppendLine(row.Value);
            AppendRows("Hotkey registration (not a delivery test)", DetailRows);
            AppendRows("Automation and process monitor", AutomationRows);
            if (report.Routines != null)
            {
                foreach (var routine in report.Routines)
                    text.Append(routine.Title(_localization)).Append(": ").AppendLine(routine.Description(_localization));
            }
            AppendRows("Audio defaults (cached)", AudioRows);
            if (_lastAudioDefaultsCheck is { } check)
                text.AppendLine().AppendLine($"Audio defaults checked {check.CheckedUtc:O}").AppendLine(DescribeAudioDefaults(check.Status));
            else if (AudioDefaultsCheckStatus.Visibility == Visibility.Visible)
                text.AppendLine().AppendLine(AudioDefaultsCheckStatus.Text);
            AppendRows("Settings", SettingsRows);
            AppendRows("Logging", LoggingRows);
            AppendRows("Sleep/resume recovery", RecoveryRows);
            text.AppendLine().AppendLine("What to check");
            foreach (DiagnosticAdvice advice in AdviceRows.Items)
                text.AppendLine(advice.Summary).AppendLine(advice.NextStep);
            AppendRows("Process resources", ProcessRows);
            if (report.Process != null) text.AppendLine().AppendLine("Exact process counters").AppendLine(CliOutputFormatter.SerializeCliJson(report.Process));
            if (_resourceComparisonBaseline != null && !string.IsNullOrWhiteSpace(ResourceComparison.Text))
                text.AppendLine(ResourceComparison.Text);
            text.AppendLine().AppendLine("Process monitor test").AppendLine(ProcessMonitorReport.Text);
            text.AppendLine().AppendLine("Recent operations (redacted)").Append(report.History);
            _copyText(text.ToString());
            SetStatus(new("Diag_RedactedDiagnosticsCopiedReviewBeforeSharing"));

            void AppendRows(string heading, ItemsControl control)
            {
                text.AppendLine().AppendLine(heading);
                foreach (var row in control.Items.Cast<KeyValuePair<string, string>>())
                    text.Append(row.Key).Append(": ").AppendLine(row.Value);
            }
        }
        catch (Exception ex)
        {
            Logger.Instance.Warning("DiagnosticsWindow", "diagnostics-copy-failed", nameof(CopyDiagnostics_Click), ex);
            SetStatus(new("Diag_DiagnosticsCouldNotBeCopiedTryAgain"));
        }
    }

    private void ShowAudioDefaultsResult(DiagnosticsAudioDefaultsCheck check) =>
        AudioDefaultsCheckStatus.Text = _localization.FormatKey("Diag_CheckedResult", check.CheckedUtc.ToLocalTime(), DescribeAudioDefaults(check.Status));

    private async void CheckAudioDefaults_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || _checkingAudioDefaults || _checkAudioDefaults == null || _lifetime.IsCancellationRequested) return;
        CancellationToken token = _lifetime.Token;
        _checkingAudioDefaults = true;
        CheckAudioDefaultsButton.IsEnabled = false;
        AudioDefaultsCheckStatus.Visibility = Visibility.Visible;
        LocalizationContext.SetText(AudioDefaultsCheckStatus, TextBox.TextProperty, new("Diag_CheckingWindowsAudioDefaults"));
        // A retry supersedes the previous probe, including its advice and copied result.
        if (_lastAudioDefaultsCheck != null)
        {
            _lastAudioDefaultsCheck = null;
            if (_lastReport is { } cached) PopulateOverview(cached.Health);
        }
        Task<DiagnosticsAudioDefaultsCheck>? pending = null;
        try
        {
            pending = _checkAudioDefaults(token);
            var check = await pending.WaitAsync(token);
            if (_closed || token.IsCancellationRequested) return;
            _lastAudioDefaultsCheck = check;
            ShowAudioDefaultsResult(check);
            if (_lastReport is { } report) PopulateOverview(report.Health);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (pending != null) _ = pending.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        catch (Exception ex)
        {
            Logger.Instance.Warning("DiagnosticsWindow", "audio-defaults-check-failed", nameof(CheckAudioDefaults_Click), ex);
            if (!_closed && !token.IsCancellationRequested)
                LocalizationContext.SetText(AudioDefaultsCheckStatus, TextBox.TextProperty, new("Diag_TheAudioDefaultsCheckCouldNotBe"));
        }
        finally
        {
            _checkingAudioDefaults = false;
            if (!_closed && !token.IsCancellationRequested)
            {
                CheckAudioDefaultsButton.IsEnabled = true;
                if (AutomationTab.IsChecked != true) RefreshSectionSearch();
            }
        }
    }

    private async void TestProcessMonitor_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || _testingMonitor || _testProcessMonitor == null || _lifetime.IsCancellationRequested) return;
        CancellationToken token = _lifetime.Token;
        _testingMonitor = true;
        TestProcessMonitorButton.IsEnabled = false;
        LocalizationContext.SetText(TestProcessMonitorButton, ContentControl.ContentProperty, new("Diag_TestingMonitor"));
        LocalizationContext.SetText(ProcessMonitorReport, TextBox.TextProperty, new("Diag_CheckingTemporaryWMISubscriptionsAndEventDelivery"));
        Task<ProcessMonitorDiagnosticResult>? pending = null;
        try
        {
            pending = _testProcessMonitor(token);
            ProcessMonitorDiagnosticResult result = await pending.WaitAsync(token);
            if (_closed || token.IsCancellationRequested) return;
            LocalizationContext.SetText(ProcessMonitorReport, TextBox.TextProperty,
                new("Diag_CheckedResult", DateTime.Now, CliOutputFormatter.FormatProcessMonitorDiagnostic(result, jsonOutput: false)));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (pending != null) _ = pending.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        catch (Exception ex)
        {
            Logger.Instance.Warning("DiagnosticsWindow", "process-monitor-test-failed", nameof(TestProcessMonitor_Click), ex);
            if (!_closed) LocalizationContext.SetText(ProcessMonitorReport, TextBox.TextProperty, new("Diag_TheProcessMonitorTestCouldNotBe"));
        }
        finally
        {
            _testingMonitor = false;
            if (!_closed)
            {
                LocalizationContext.SetText(TestProcessMonitorButton, ContentControl.ContentProperty, new("Ui_TestProcessMonitor"));
                TestProcessMonitorButton.IsEnabled = true;
                if (AutomationTab.IsChecked == true) RefreshSectionSearch();
            }
        }
    }

    private void OpenHelp_Executed(object sender, RoutedEventArgs e)
    {
        e.Handled = true;
        if (_closed || _lifetime.IsCancellationRequested) return;
        try
        {
            if (!_openHelp())
            {
                SetStatus(new("Ui_HelpCouldNotBeOpened"));
            }
        }
        catch (Exception ex)
        {
            Logger.Instance.Warning("DiagnosticsWindow", "help-open-failed", nameof(OpenHelp_Executed), ex);
            SetStatus(new("Ui_HelpCouldNotBeOpened"));
        }
    }

    private void RefreshReport(bool userInitiated = false)
    {
        if (_closed || _lifetime.IsCancellationRequested) return;
        try
        {
            DiagnosticsReport report = _capture();
            PopulateReport(report, userInitiated: userInitiated);
        }
        catch (Exception ex)
        {
            Logger.Instance.Warning("DiagnosticsWindow", "diagnostics-capture-failed", nameof(RefreshReport), ex);
            SetStatus(new("Diag_DiagnosticsCouldNotBeCollectedTryRefresh"));
        }
    }

    private async void Export_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || _exporting || _lifetime.IsCancellationRequested) return;
        CancellationToken token = _lifetime.Token;
        Task<DiagnosticBundleSaveResult>? pending = null;
        _exporting = true;
        ExportButton.IsEnabled = false;
        try
        {
            string? path = _chooseExportPath();
            if (string.IsNullOrWhiteSpace(path) || _closed || token.IsCancellationRequested) return;
            LocalizationContext.SetText(ExportButton, ContentControl.ContentProperty, new("Diag_Saving"));
            SetStatus(new("Diag_SavingRedactedSupportBundle"));
            pending = _export(path, token);
            DiagnosticBundleSaveResult result = await pending.WaitAsync(token);
            if (!_closed && !token.IsCancellationRequested) SetStatus(new(!result.Success
                ? "Diag_TheSupportBundleCouldNotBeSaved"
                : result.PartialExport && result.ExpectedMissingLogs
                    ? "Diag_RedactedSupportBundleSavedLoggingIsDisabled"
                    : result.PartialExport ? "Diag_RedactedSupportBundleSavedSomeDiagnosticData"
                    : "Diag_RedactedSupportBundleSavedReviewItsContents"));
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            if (pending != null) _ = pending.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }
        catch (Exception ex)
        {
            Logger.Instance.Warning("DiagnosticsWindow", "diagnostics-export-failed", nameof(Export_Click), ex);
            if (!_closed && !token.IsCancellationRequested) SetStatus(new("Diag_TheSupportBundleCouldNotBeSavedText"));
        }
        finally
        {
            _exporting = false;
            if (!_closed && !token.IsCancellationRequested)
            {
                LocalizationContext.SetText(ExportButton, ContentControl.ContentProperty, new("Ui_SaveSupportBundle"));
                ExportButton.IsEnabled = true;
            }
        }
    }

    private string? ChooseExportPath()
    {
        var dialog = new SaveFileDialog
        {
            Title = _localization["Diag_SaveRedactedSupportBundle"],
            Filter = _localization["Diag_ZipArchiveFilter"],
            DefaultExt = ".zip",
            AddExtension = true,
            FileName = $"AudioPilot-support-{DateTime.Now:yyyyMMdd-HHmmss}.zip"
        };
        return dialog.ShowDialog(this) == true ? dialog.FileName : null;
    }
}
