using System.ComponentModel;
using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Data;
using System.Windows.Input;
using System.Windows.Threading;
using AudioPilot.Constants;
using AudioPilot.Controls;
using AudioPilot.Coordinators;
using AudioPilot.Localization;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Speech;
using AudioPilot.ViewModels;
using Microsoft.Win32;

namespace AudioPilot
{
    public partial class RoutineEditorWindow : Window
    {
        private readonly ILogger _logger;
        private readonly RoutineEditorViewModel _viewModel;
        private readonly IAppDialogService _dialogs;
        private Task<IReadOnlyList<AudioDeviceHelper.PackagedAppIdentity>>? _packagedAppsTask;
        private Task<IReadOnlyList<AudioDeviceHelper.PackagedAppIdentity>>? _lastLoggedPackagedAppsLoadTask;
        private long _packagedAppsTaskStartedAt;
        private IReadOnlyList<AudioDeviceHelper.PackagedAppIdentity> _packagedApps = [];
        private bool _hasQueuedPackagedAppsPreload;
        private DispatcherOperation? _pendingPackagedAppsPreload;
        private enum AppTargetSlot
        {
            Trigger,
            RoutingTarget,
            RequiredCondition,
            AppAudioRule,
        }

        private bool _isClosed;
        private bool _isCapturingSetup;
        private bool _isOpeningPackagedAppPicker;
        private bool _isOpeningRunningAppPicker;
        private bool _allowCloseWithoutPrompt;
        private bool _isConfirmingDiscardClose;
        private bool _isConfirmingReset;
        private readonly Func<Window, string, Task<AudioRoutine?>>? _reviewPreset;
        private bool _isReviewingPreset;
        private InputLanguageManager? _inputLanguageManager;
        private bool _userPreferenceHandlerRegistered;
        private readonly Func<AudioRoutine, CancellationToken, Task<Services.Routines.RoutineReadinessResult>>? _checkRoutine;
        private readonly Func<AudioRoutine, CancellationToken, Task<RoutineExecutionResult>>? _testRoutine;
        private readonly CancellationTokenSource _checkLifetime = new();
        private int _editRevision;
        private (string Name, bool Enabled, string Definition, string Triggers)? _readinessState;
        private bool _isCheckingRoutine;
        private bool _isTestingRoutine;
        private bool _isWideLayout = true;
        private readonly DispatcherTimer? _conflictTimer;
        private bool _hasDraftConflicts;
        private bool _hasReadinessOrTestStatus;
        private sealed record ReadinessCheckRow(string Status,
            Func<LocalizationService, string> DescriptionPresentation, string? Area = null, string? Code = null)
        {
            public RoutineIndicator Indicator => Status switch
            {
                "ready" => RoutineIndicator.Succeeded,
                "blocked" => RoutineIndicator.Failed,
                "waiting" => RoutineIndicator.Waiting,
                "preview" or "preview-heading" => RoutineIndicator.None,
                _ => RoutineIndicator.Warning,
            };

            public (RoutineEditorSection Section, string Field)? Destination => Status is "blocked" or "unknown" or "waiting" ? Area switch
            {
                "enabled" => (RoutineEditorSection.Actions, "Enabled"),
                "actions" when Code == "routine-invalid-communications" => (RoutineEditorSection.Actions, "Communications"),
                "actions" when Code is "routine-invalid-app-audio-rules" or "routine-duplicate-app-audio-rules"
                    => (RoutineEditorSection.Actions, "AppAudioRules"),
                "actions" when Code == "routine-invalid-input-monitoring" => (RoutineEditorSection.Actions, "InputMonitoring"),
                "actions" when Code == "routine-invalid-mute" => (RoutineEditorSection.Actions, "OutputMute"),
                "actions" when Code is "routine-has-no-targets" or "routine-app-audio-only-missing-target"
                    => (RoutineEditorSection.Actions, "OutputDevice"),
                "requirements" => (RoutineEditorSection.Conditions, "Requirements"),
                "output" => (RoutineEditorSection.Actions, "OutputDevice"),
                "input" => (RoutineEditorSection.Actions, "InputDevice"),
                "communications-output" => (RoutineEditorSection.Actions, "Communications"),
                "communications-input" => (RoutineEditorSection.Actions, "CommunicationsInput"),
                "output-mute" => (RoutineEditorSection.Actions, "OutputMute"),
                "input-mute" => (RoutineEditorSection.Actions, "InputMute"),
                "input-monitoring-output" or "input-monitoring-default-input" or "input-monitoring-default-output"
                    => (RoutineEditorSection.Actions, "InputMonitoring"),
                "application-routing" => (RoutineEditorSection.Actions, "TargetApp"),
                "time" => (RoutineEditorSection.Conditions, "TimeCondition"),
                "required-device" => (RoutineEditorSection.Conditions, "RequiredDevice"),
                "required-app" => (RoutineEditorSection.Conditions, "RequiredApplication"),
                "required-network" => (RoutineEditorSection.Conditions, "RequiredNetwork"),
                _ => null,
            } : null;

            public bool CanNavigate => Destination.HasValue;
        }

        private const double WideLayoutThreshold = 680d;
        private const double StackedFooterThreshold = 620d;
        // Measured inside the editor margins. Allow the Spanish shortcuts and import button to share one row.
        private const double StarterShortcutsThreshold = 800d;
        private bool? _compactStarters;
        private RoutineTriggerEditorWindow? _triggerEditor;
        private readonly Action<RoutineTriggerEditorWindow>? _presentTriggerEditorOverride;
        private Button? _inlineTriggerReturnFocus;
        private bool _statusIsTestRun;

        internal RoutineEditorWindow(RoutineEditorViewModel viewModel, ILogger? logger = null, IAppDialogService? dialogService = null,
            Func<AudioRoutine, CancellationToken, Task<Services.Routines.RoutineReadinessResult>>? checkRoutine = null,
            Action<RoutineTriggerEditorWindow>? presentTriggerEditor = null, LocalizationService? localization = null,
            Func<AudioRoutine, CancellationToken, Task<RoutineExecutionResult>>? testRoutine = null,
            Func<Window, string, Task<AudioRoutine?>>? reviewPreset = null)
        {
            _checkRoutine = checkRoutine;
            _testRoutine = testRoutine;
            _reviewPreset = reviewPreset;
            _presentTriggerEditorOverride = presentTriggerEditor;
            _logger = logger ?? Logger.Instance;
            _viewModel = viewModel;
            _dialogs = dialogService ?? AppDialogServiceProvider.Current;
            if (localization != null) LocalizationContext.SetService(this, localization);
            InitializeComponent();
            if (reviewPreset == null)
                MoreStartersButton.Visibility = ImportPresetButton.Visibility = Visibility.Collapsed;
            else
                // A context menu has its own visual tree. Follow the editor's language scope.
                MoreStartersButton.ContextMenu.SetBinding(LocalizationContext.ServiceProperty,
                    new Binding { Source = this, Path = new PropertyPath("(0)", LocalizationContext.ServiceProperty) });
            PreviewKeyDown += RoutineEditorWindow_PreviewKeyDown;
            // Bubble after the recorder has handled keys intended for shortcut capture.
            KeyDown += RoutineEditorWindow_KeyDown;
            MainWindowInteractionHelper.AttachBackgroundFocusReset(this);
            CheckRoutineButton.Visibility = checkRoutine == null ? Visibility.Collapsed : Visibility.Visible;
            TestRoutineButton.Visibility = testRoutine == null ? Visibility.Collapsed : Visibility.Visible;
            DialogWindowHelper.Initialize(this, viewModel);
            UpdateResponsiveLayout(Width);
            UpdateReadinessButton();
            if (viewModel.HasOtherRoutines)
            {
                _conflictTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher) { Interval = TimeSpan.FromMilliseconds(180) };
                _conflictTimer.Tick += RefreshDraftConflicts;
                RefreshDraftConflicts(null, EventArgs.Empty);
            }
            _viewModel.PropertyChanged += ViewModel_PropertyChanged;
            SystemEvents.UserPreferenceChanged += OnUserPreferenceChanged;
            _userPreferenceHandlerRegistered = true;
            _inputLanguageManager = InputLanguageManagerHelper.TryGetCurrent();
            _inputLanguageManager?.InputLanguageChanged += OnInputLanguageChanged;

            QueuePackagedAppsPreloadIfNeeded();
        }

        private void RoutineEditorWindow_SizeChanged(object sender, SizeChangedEventArgs e)
        {
            UpdateResponsiveLayout(e.NewSize.Width);
            EditorIntroduction.Visibility = e.NewSize.Height < 510 ? Visibility.Collapsed : Visibility.Visible;
            // Keep the form usable at minimum height even with warnings and a long preview.
            NarrowEditorStatus.MaxHeight = Math.Clamp(e.NewSize.Height - 410, 40, 120);
            ReadinessPanel.MaxHeight = Math.Clamp(e.NewSize.Height - 410, 38, 90);
        }

        internal void UpdateResponsiveLayout(double availableWidth)
        {
            bool compact = _reviewPreset != null && availableWidth < StarterShortcutsThreshold;
            if (_compactStarters != compact)
            {
                _compactStarters = compact;
                StarterShortcuts.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
                StarterGamingItem.Visibility = StarterWorkItem.Visibility = StarterNightItem.Visibility =
                    StarterPerAppItem.Visibility = StarterSeparator.Visibility = compact ? Visibility.Visible : Visibility.Collapsed;
                LocalizationContext.SetText(MoreStartersButton, ContentControl.ContentProperty,
                    new(compact ? "Routine_AllStarters" : "Routine_MoreStarters"));
            }

            bool wide = availableWidth >= WideLayoutThreshold;
            _isWideLayout = wide;
            PreviewRailColumn.Width = wide ? new GridLength(300) : new GridLength(0);
            PreviewRailSpacerColumn.Width = wide ? new GridLength(14) : new GridLength(0);
            PreviewRailBorder.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
            RoutineSummaryText.Visibility = wide ? Visibility.Collapsed : Visibility.Visible;
            UpdateNarrowValidationVisibility();
            if (_hasReadinessOrTestStatus)
            {
                ReadinessPanel.Visibility = wide ? Visibility.Collapsed : Visibility.Visible;
                RailReadinessCard.Visibility = wide ? Visibility.Visible : Visibility.Collapsed;
            }

            bool stackFooter = availableWidth < StackedFooterThreshold;
            QuickStartLabel.Visibility = compact && stackFooter ? Visibility.Collapsed : Visibility.Visible;
            // Keep translated tabs on one row when the footer already needs two.
            var tabPadding = new Thickness(stackFooter ? 5 : 12, 6, stackFooter ? 5 : 12, 6);
            ActionsSectionTab.Padding = TriggersSectionTab.Padding = ConditionsSectionTab.Padding = tabPadding;
            Grid.SetRow(RoutineActions, stackFooter ? 1 : 0);
            Grid.SetColumn(RoutineActions, stackFooter ? 0 : 1);
            Grid.SetColumnSpan(RoutineActions, stackFooter ? 2 : 1);
            Grid.SetColumnSpan(FooterSecondaryActions, stackFooter ? 2 : 1);
            RoutineActions.Margin = stackFooter ? new Thickness(0, 0, 0, 4) : new Thickness(8, 0, 0, 4);
        }

        private void UpdateNarrowValidationVisibility()
        {
            NarrowConflictBanner.Visibility = !_isWideLayout && _hasDraftConflicts ? Visibility.Visible : Visibility.Collapsed;
            NarrowValidationBanner.Visibility = !_isWideLayout && _viewModel.HasValidationIssues
                ? Visibility.Visible
                : Visibility.Collapsed;
            PendingTriggerEditFooterHint.Visibility = _viewModel.IsEditingAutomaticTrigger
                && NarrowValidationBanner.Visibility != Visibility.Visible
                ? Visibility.Visible
                : Visibility.Collapsed;
        }

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            DialogWindowHelper.ApplyOwnerOrMainWindowTheme(this);
            SpeechAnalysis.Changed += OnSpeechPermissionChanged;
            _viewModel.RefreshSpeechNotices();
        }

        private void OnSpeechPermissionChanged()
        {
            if (Dispatcher.HasShutdownStarted) return;
            _ = Dispatcher.InvokeAsync(() =>
            {
                if (!_isClosed) _viewModel.RefreshSpeechNotices();
            });
        }

        private void OpenHelp_Executed(object sender, ExecutedRoutedEventArgs e)
        {
            AppHelpTopic topic = Keyboard.FocusedElement is DependencyObject target ? AppHelp.GetTopic(target) : AppHelpTopic.None;
            _ = AppHelp.TryOpen(_logger, "RoutineEditorWindow", topic == AppHelpTopic.None ? AppHelpTopic.Routines : topic);
            e.Handled = true;
        }

        public AudioRoutine? ResultRoutine { get; private set; }

        internal void AllowCloseWithoutPrompt() => _allowCloseWithoutPrompt = true;

        protected override void OnClosing(CancelEventArgs e)
        {
            base.OnClosing(e);
            if (e.Cancel || _isClosed || _allowCloseWithoutPrompt || App.IsSessionEnding || DialogResult == true || !IsVisible)
            {
                return;
            }

            if (!_viewModel.HasUnsavedChanges && !_viewModel.IsEditingAutomaticTrigger && !_viewModel.HasPendingAppAudioRuleDraft)
            {
                return;
            }

            e.Cancel = true;
            if (_isConfirmingDiscardClose)
            {
                return;
            }

            _ = ConfirmDiscardChangesAndCloseAsync();
        }

        internal async Task<bool> ConfirmDiscardChangesAsync(bool replacingDraft = false)
        {
            if (_isClosed || (!_viewModel.HasUnsavedChanges && !_viewModel.IsEditingAutomaticTrigger && !_viewModel.HasPendingAppAudioRuleDraft))
            {
                return true;
            }

            AppDialogResult result = await _dialogs.ShowAsync(AppDialogRequest.ConfirmDiscardRoutineChanges(this, replacingDraft));
            return result == AppDialogResult.Confirmed;
        }

        private async Task ConfirmDiscardChangesAndCloseAsync()
        {
            _isConfirmingDiscardClose = true;
            try
            {
                if (await ConfirmDiscardChangesAsync() && !_isClosed)
                {
                    _allowCloseWithoutPrompt = true;
                    Close();
                }
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _logger.Warning("RoutineEditorWindow", "confirm-discard-close-failed", nameof(ConfirmDiscardChangesAndCloseAsync), ex);
            }
            finally
            {
                _isConfirmingDiscardClose = false;
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            _isClosed = true;
            PreviewKeyDown -= RoutineEditorWindow_PreviewKeyDown;
            KeyDown -= RoutineEditorWindow_KeyDown;
            _triggerEditor?.Close();
            _checkLifetime.Cancel();
            _checkLifetime.Dispose();
            if (_userPreferenceHandlerRegistered)
            {
                SystemEvents.UserPreferenceChanged -= OnUserPreferenceChanged;
                _userPreferenceHandlerRegistered = false;
            }

            _inputLanguageManager?.InputLanguageChanged -= OnInputLanguageChanged;
            _inputLanguageManager = null;

            if (_conflictTimer != null)
            {
                _conflictTimer.Stop();
                _conflictTimer.Tick -= RefreshDraftConflicts;
            }
            SpeechAnalysis.Changed -= OnSpeechPermissionChanged;
            _viewModel.PropertyChanged -= ViewModel_PropertyChanged;
            _viewModel.Dispose();
            ResetPackagedAppsForClose();
            base.OnClosed(e);
        }

        private void OnUserPreferenceChanged(object sender, UserPreferenceChangedEventArgs e)
        {
            if (_isClosed || (e.Category != UserPreferenceCategory.General && e.Category != UserPreferenceCategory.Locale))
            {
                return;
            }

            if (!Dispatcher.CheckAccess())
            {
                if (AppDispatcherHelper.IsDispatcherUnavailable(Dispatcher))
                {
                    return;
                }

                try
                {
                    _ = Dispatcher.BeginInvoke(
                        DispatcherPriority.Background,
                        new Action(() => OnUserPreferenceChanged(sender, e)));
                }
                catch (InvalidOperationException) when (AppDispatcherHelper.IsDispatcherUnavailable(Dispatcher))
                {
                }

                return;
            }

            _viewModel.RefreshSystemTimeFormat();
            _viewModel.RefreshHotkeyDisplayLabels();
        }

        private void OnInputLanguageChanged(object sender, InputLanguageEventArgs e)
        {
            if (!_isClosed)
            {
                _viewModel.RefreshHotkeyDisplayLabels();
            }
        }

        internal void ResetPackagedAppsForClose()
        {
            _pendingPackagedAppsPreload?.Abort();
            _pendingPackagedAppsPreload = null;
            _packagedAppsTask = null;
            _lastLoggedPackagedAppsLoadTask = null;
            _packagedAppsTaskStartedAt = 0;
            _packagedApps = [];
            _hasQueuedPackagedAppsPreload = false;
            AudioDeviceHelper.ClearPackagedAppInventoryCache(waitForDiscovery: false);
        }

        private async Task PreloadPackagedAppsAsync()
        {
            if (_isClosed)
            {
                return;
            }

            if (_logger.IsEnabled(LogLevel.Debug))
            {
                _logger.Debug("RoutineEditorWindow", "routine-packaged-apps-preload-start | forceRefresh=false", nameof(PreloadPackagedAppsAsync));
            }

            try
            {
                await LoadPackagedAppsAsync(forceRefresh: false);
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                if (!_isClosed)
                {
                    _logger.Warning(
                        "RoutineEditorWindow",
                        "routine-packaged-apps-preload-failed | result=failure forceRefresh=false",
                        nameof(PreloadPackagedAppsAsync),
                        ex);
                }
            }
        }

        private void QueuePackagedAppsPreloadIfNeeded()
        {
            if (_hasQueuedPackagedAppsPreload || !(_viewModel.IsApplicationTriggerSelected ||
                _viewModel.HasPackagedAppTrigger ||
                RoutineTriggerPathHelper.LooksLikePackagedAppId(_viewModel.RequiredApplicationPath) ||
                RoutineTriggerPathHelper.LooksLikePackagedAppId(_viewModel.TargetAppPath) ||
                RoutineTriggerPathHelper.LooksLikePackagedAppId(_viewModel.NewAppAudioRulePath) ||
                _viewModel.AppAudioRules.Any(static item => RoutineTriggerPathHelper.LooksLikePackagedAppId(item.Rule.AppPath))))
            {
                return;
            }

            _hasQueuedPackagedAppsPreload = true;
            if (_logger.IsEnabled(LogLevel.Trace))
            {
                _logger.Trace("RoutineEditorWindow", "routine-packaged-apps-preload-queued | reason=app-start-trigger", nameof(QueuePackagedAppsPreloadIfNeeded));
            }
            _pendingPackagedAppsPreload = Dispatcher.InvokeAsync(() =>
            {
                _pendingPackagedAppsPreload = null;
                _ = PreloadPackagedAppsAsync();
            }, DispatcherPriority.ApplicationIdle);
        }

        private Task<IReadOnlyList<AudioDeviceHelper.PackagedAppIdentity>> GetPackagedAppsTask(bool forceRefresh)
        {
            _hasQueuedPackagedAppsPreload = true;
            long now = Environment.TickCount64;
            bool reuseTask = ShouldReusePackagedAppsTask(forceRefresh, _packagedAppsTask, _packagedAppsTaskStartedAt, now);
            if (_logger.IsEnabled(LogLevel.Debug))
            {
                _logger.Debug(
                    "RoutineEditorWindow",
                    () => $"routine-packaged-apps-task | action={(reuseTask ? "reuse" : "create")} forceRefresh={forceRefresh} currentCompleted={_packagedAppsTask?.IsCompleted == true} ageMs={Math.Max(0, now - _packagedAppsTaskStartedAt)}",
                    nameof(GetPackagedAppsTask));
            }

            if (!reuseTask)
            {
                CancellationToken lifetimeToken = _isClosed
                    ? new CancellationToken(canceled: true)
                    : (_checkLifetime?.Token ?? CancellationToken.None);
                _packagedAppsTask = Task.Run(() =>
                {
                    if (lifetimeToken.IsCancellationRequested)
                    {
                        return (IReadOnlyList<AudioDeviceHelper.PackagedAppIdentity>)[];
                    }

                    if (forceRefresh)
                    {
                        AudioDeviceHelper.ClearPackagedAppInventoryCache();
                    }

                    IReadOnlyList<AudioDeviceHelper.PackagedAppIdentity> result = AudioDeviceHelper.GetInstalledPackagedApps();
                    if (lifetimeToken.IsCancellationRequested)
                    {
                        AudioDeviceHelper.ClearPackagedAppInventoryCache(waitForDiscovery: false);
                        return [];
                    }

                    return result;
                }, lifetimeToken);
                _packagedAppsTaskStartedAt = now;
            }

            return _packagedAppsTask!;
        }

        private async Task<IReadOnlyList<AudioDeviceHelper.PackagedAppIdentity>> LoadPackagedAppsAsync(bool forceRefresh)
        {
            if (_isClosed) return _packagedApps;
            CancellationToken token = _checkLifetime.Token;
            Task<IReadOnlyList<AudioDeviceHelper.PackagedAppIdentity>> loadTask = GetPackagedAppsTask(forceRefresh);
            if (_logger.IsEnabled(LogLevel.Debug))
            {
                _logger.Debug("RoutineEditorWindow", () => $"routine-packaged-apps-load-start | forceRefresh={forceRefresh}", nameof(LoadPackagedAppsAsync));
            }

            try
            {
                IReadOnlyList<AudioDeviceHelper.PackagedAppIdentity> loadedApps = await loadTask.WaitAsync(token);
                if (!ShouldApplyPackagedAppsResult(_isClosed, ReferenceEquals(_packagedAppsTask, loadTask)))
                {
                    if (_logger.IsEnabled(LogLevel.Debug))
                    {
                        _logger.Debug("RoutineEditorWindow", () => $"routine-packaged-apps-load-abort | forceRefresh={forceRefresh} reason=stale-or-closed", nameof(LoadPackagedAppsAsync));
                    }
                    return _packagedApps;
                }

                _packagedApps = loadedApps;
                _viewModel.SetPackagedApplicationDisplayNames(loadedApps);
                if (!ReferenceEquals(_lastLoggedPackagedAppsLoadTask, loadTask))
                {
                    _lastLoggedPackagedAppsLoadTask = loadTask;
                    _logger.Info(
                        "RoutineEditorWindow",
                        () => $"routine-packaged-apps-load-complete | result=success forceRefresh={forceRefresh} appCount={loadedApps.Count}",
                        nameof(LoadPackagedAppsAsync));
                }
                else if (_logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.Debug(
                        "RoutineEditorWindow",
                        () => $"routine-packaged-apps-load-complete | result=success forceRefresh={forceRefresh} appCount={loadedApps.Count} source=cached-task",
                        nameof(LoadPackagedAppsAsync));
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                _ = loadTask.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                throw;
            }
            catch (Exception ex)
            {
                if (!ShouldApplyPackagedAppsResult(_isClosed, ReferenceEquals(_packagedAppsTask, loadTask))) return _packagedApps;
                _packagedAppsTask = null;
                _logger.Warning(
                    "RoutineEditorWindow",
                    () => $"routine-packaged-apps-load-failed | result=failure forceRefresh={forceRefresh}",
                    nameof(LoadPackagedAppsAsync),
                    ex);
                throw;
            }

            return _packagedApps;
        }

        internal static bool ShouldApplyPackagedAppsResult(bool isClosed, bool isCurrentTask)
        {
            return !isClosed && isCurrentTask;
        }

        internal static bool ShouldReusePackagedAppsTask(
            bool forceRefresh,
            Task<IReadOnlyList<AudioDeviceHelper.PackagedAppIdentity>>? currentTask,
            long taskStartedAt,
            long now)
        {
            if (forceRefresh ||
                currentTask == null ||
                currentTask.IsCanceled ||
                currentTask.IsFaulted)
            {
                return false;
            }

            if (!currentTask.IsCompleted)
            {
                return true;
            }

            long age = now - taskStartedAt;
            long maxAge = (long)TimeSpan.FromMinutes(AppConstants.Timing.PackagedAppInventoryCacheMinutes).TotalMilliseconds;
            return age < maxAge;
        }

        internal static bool TryGetExecutableDialogSeed(string triggerAppPath, out string initialDirectory, out string fileName)
        {
            initialDirectory = string.Empty;
            fileName = string.Empty;

            if (!RoutineTriggerPathHelper.LooksLikeExecutablePath(triggerAppPath) ||
                string.IsNullOrWhiteSpace(triggerAppPath) ||
                triggerAppPath.StartsWith(@"\\", StringComparison.Ordinal))
            {
                return false;
            }

            try
            {
                string? candidateDirectory = Path.GetDirectoryName(triggerAppPath);
                string candidateFileName = Path.GetFileName(triggerAppPath);
                if (string.IsNullOrWhiteSpace(candidateDirectory) || string.IsNullOrWhiteSpace(candidateFileName))
                {
                    return false;
                }

                fileName = candidateFileName;
                initialDirectory = ResolveExecutableDialogInitialDirectory(candidateDirectory);
                return true;
            }
            catch (Exception ex)
            {
                Logger.Instance.Warning(
                    "RoutineEditorWindow",
                    "routine-executable-dialog-seed-failed | result=failure",
                    nameof(TryGetExecutableDialogSeed),
                    ex);
                initialDirectory = string.Empty;
                fileName = string.Empty;
                return false;
            }
        }

        internal static string ResolveExecutableDialogInitialDirectory(string candidateDirectory)
        {
            if (string.IsNullOrWhiteSpace(candidateDirectory) ||
                candidateDirectory.StartsWith(@"\\", StringComparison.Ordinal))
            {
                return string.Empty;
            }

            try
            {
                string? root = Path.GetPathRoot(candidateDirectory);
                if (string.IsNullOrWhiteSpace(root) ||
                    root.Length < 2 ||
                    root[1] != ':')
                {
                    return string.Empty;
                }

                var drive = new DriveInfo(root);
                if (drive.DriveType != DriveType.Fixed || !Directory.Exists(candidateDirectory))
                {
                    return string.Empty;
                }

                return candidateDirectory;
            }
            catch (Exception ex)
            {
                Logger.Instance.Warning(
                    "RoutineEditorWindow",
                    "routine-executable-dialog-initial-directory-failed | result=failure",
                    nameof(ResolveExecutableDialogInitialDirectory),
                    ex);
                return string.Empty;
            }
        }

        private void RefreshDraftConflicts(object? sender, EventArgs e)
        {
            _conflictTimer?.Stop();
            if (_isClosed) return;

            var peers = _viewModel.FindDraftConflicts();
            _hasDraftConflicts = peers.Count != 0;
            ConflictPreviewCard.Visibility = _hasDraftConflicts ? Visibility.Visible : Visibility.Collapsed;
            UpdateNarrowValidationVisibility();
            if (!_hasDraftConflicts)
            {
                ConflictPreviewText.Text = NarrowConflictText.Text = string.Empty;
                return;
            }

            string advice = peers.Any(static peer => peer.ReasonKeys.Contains("Routine_ConflictDuck"))
                ? "Routine_ConflictDuckAdvice" : "Routine_ConflictAdvice";

            string Describe(LocalizationService language)
            {
                const int limit = 3;
                var names = string.Join(Environment.NewLine, peers.Take(limit).Select(peer => peer.Describe(language)));
                if (peers.Count > limit) names += Environment.NewLine + language.FormatKey("Routine_ConflictMore", peers.Count - limit);
                return names + Environment.NewLine + language[advice];
            }

            LocalizationContext.SetPresentation(ConflictPreviewText, TextBlock.TextProperty, Describe);
            LocalizationContext.SetPresentation(NarrowConflictText, TextBlock.TextProperty,
                language => language.FormatKey("Routine_ConflictShort", Describe(language)));
            NarrowEditorStatus.ScrollToTop();
        }

        private async void InspectConflict_Click(object sender, RoutedEventArgs e)
        {
            if (_isClosed || sender is not Button button) return;
            // A click can arrive before the debounced preview catches up to the last edit.
            var peers = _viewModel.FindDraftConflicts();
            if (peers.Count == 0) return;
            if (peers.Count == 1)
            {
                await ShowConflictAsync(peers[0]);
                return;
            }

            var menu = new ContextMenu { PlacementTarget = button, Placement = PlacementMode.Bottom };
            menu.SetResourceReference(StyleProperty, "AppContextMenuStyle");
            LocalizationService language = LocalizationContext.GetService(this);
            foreach (var peer in peers)
            {
                string description = peer.Describe(language);
                var item = new MenuItem { Header = new TextBlock { Text = description, TextWrapping = TextWrapping.Wrap } };
                AutomationProperties.SetName(item, description);
                item.SetResourceReference(StyleProperty, "AppContextMenuItemStyle");
                item.Click += async (_, _) => await ShowConflictAsync(peer);
                menu.Items.Add(item);
            }
            menu.IsOpen = true;
        }

        private async Task ShowConflictAsync(AppViewModelRoutineConflictHelper.ConflictPeer peer)
        {
            if (_isClosed) return;
            string Describe(LocalizationService language)
            {
                var routine = peer.Routine;
                return string.Join(Environment.NewLine, peer.Describe(language),
                    "", language["Routine_SectionTriggers"], routine.TriggerPresentation(language),
                    "", language["Ui_Actions"], routine.TargetPresentation(language),
                    "", language["Routine_SectionConditions"],
                    routine.Conditions.HasRequirements ? routine.ConditionsPresentation(language) : language["Routine_NoRequirements"]);
            }

            var english = LocalizationService.English;
            await _dialogs.ShowAsync(AppDialogRequest.Acknowledge(Describe(english), english["EditorNav_ConflictDetails"],
                AppDialogKind.Information, this) with
            {
                CaptionResource = new("EditorNav_ConflictDetails"),
                MessagePresentation = Describe,
            });
        }

        private void ViewModel_PropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (_isClosed) return;
            if (_conflictTimer != null && e.PropertyName == nameof(RoutineEditorViewModel.EditorSummary))
            {
                _conflictTimer.Stop();
                _conflictTimer.Start();
            }
            if (e.PropertyName is nameof(RoutineEditorViewModel.HasValidationIssues) or nameof(RoutineEditorViewModel.IsEditingAutomaticTrigger))
            {
                UpdateNarrowValidationVisibility();
            }
            if (e.PropertyName is null or "" or nameof(RoutineEditorViewModel.CanSaveRoutine) or nameof(RoutineEditorViewModel.CanResetChanges)
                or nameof(RoutineEditorViewModel.IsEditingAutomaticTrigger) or nameof(RoutineEditorViewModel.HasPendingAppAudioRuleDraft))
            {
                UpdateReadinessButton();
            }
            if (!_viewModel.IsUpdatingNetworkChoices && _readinessState is { } checkedState &&
                RoutineEditorViewModel.AffectsReadinessOrSummary(e.PropertyName) &&
                ((!_viewModel.IsEditingAutomaticTrigger && _viewModel.ValidateMessage() != null) || CaptureReadinessState(_viewModel.BuildRoutine()) != checkedState))
            {
                _readinessState = null;
                _editRevision++;
                LocalizedText staleMessage = new(_statusIsTestRun ? "Routine_TestRunChanged" : "Routine_ReadinessChanged");
                if (!string.IsNullOrEmpty(ReadinessText.Text)) LocalizationContext.SetText(ReadinessText, TextBlock.TextProperty, staleMessage);
                ReadinessText.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");
                ReadinessCheckedText.Visibility = Visibility.Collapsed;
                LocalizationContext.SetText(RailReadinessSummaryText, TextBlock.TextProperty, staleMessage);
                RailReadinessSummaryText.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");
                RailReadinessChecksList.ItemsSource = NarrowReadinessChecksList.ItemsSource = null;
                RailReadinessCheckedText.Visibility = Visibility.Collapsed;
            }

            if (e.PropertyName == nameof(RoutineEditorViewModel.IsEditingAutomaticTrigger) && !_viewModel.IsEditingAutomaticTrigger)
            {
                InlineTriggerEditorCard.Visibility = Visibility.Collapsed;
            }

            if (e.PropertyName == nameof(RoutineEditorViewModel.TriggerAppPath) ||
                e.PropertyName == nameof(RoutineEditorViewModel.SelectedTriggerMode) ||
                e.PropertyName == nameof(RoutineEditorViewModel.RequiredApplicationPath) ||
                e.PropertyName == nameof(RoutineEditorViewModel.TargetAppPath) ||
                e.PropertyName == nameof(RoutineEditorViewModel.NewAppAudioRulePath))
            {
                QueuePackagedAppsPreloadIfNeeded();
            }
        }

        private static (string Name, bool Enabled, string Definition, string Triggers) CaptureReadinessState(AudioRoutine routine) =>
            (routine.Name, routine.Enabled, AppRoutineStatefulCoordinator.CreateRoutineConfigurationFingerprint(routine), routine.TriggerFingerprint);

        private void UpdateReadinessButton()
        {
            bool busy = _isClosed || _isCheckingRoutine || _isTestingRoutine || !_viewModel.CanSaveRoutine;
            CheckRoutineButton.IsEnabled = !busy && _checkRoutine != null;
            TestRoutineButton.IsEnabled = !busy && _testRoutine != null;
            ResetRoutineButton.IsEnabled = !_isClosed && !_isCheckingRoutine && !_isTestingRoutine && !_isConfirmingReset && _viewModel.CanResetChanges;
        }

        private async void ResetRoutine_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                await ConfirmAndResetAsync();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _logger.Warning("RoutineEditorWindow", "routine-reset-click-failed", nameof(ResetRoutine_Click), ex);
            }
        }

        internal async Task<bool> ConfirmAndResetAsync()
        {
            if (_isClosed || _isConfirmingReset || _isCheckingRoutine || _isTestingRoutine || !_viewModel.CanResetChanges)
            {
                return false;
            }

            _isConfirmingReset = true;
            UpdateReadinessButton();
            try
            {
                AppDialogResult result = await _dialogs.ShowAsync(AppDialogRequest.ConfirmResetRoutineChanges(this));
                if (result != AppDialogResult.Confirmed || _isClosed)
                {
                    return false;
                }

                _viewModel.ResetToInitialState();
                RefreshReplacedDraft();
                return true;
            }
            catch (OperationCanceledException)
            {
                return false;
            }
            finally
            {
                _isConfirmingReset = false;
                if (!_isClosed) UpdateReadinessButton();
            }
        }

        private void RefreshReplacedDraft()
        {
            InlineTriggerEditorCard.Visibility = Visibility.Collapsed;
            _inlineTriggerReturnFocus = null;
            _readinessState = null;
            _hasReadinessOrTestStatus = false;
            _editRevision++;
            ReadinessPanel.Visibility = Visibility.Collapsed;
            ReadinessText.Text = string.Empty;
            ReadinessCheckedText.Visibility = Visibility.Collapsed;
            RailReadinessCard.Visibility = Visibility.Collapsed;
            RailReadinessChecksList.ItemsSource = NarrowReadinessChecksList.ItemsSource = null;
            RailReadinessCheckedText.Visibility = Visibility.Collapsed;
            UpdateNarrowValidationVisibility();
            RoutineEditorScrollViewer.ScrollToTop();
            RoutineNameTextBox.Focus();
        }

        private void MoreStarters_Click(object sender, RoutedEventArgs e)
        {
            MoreStartersButton.ContextMenu.PlacementTarget = MoreStartersButton;
            MoreStartersButton.ContextMenu.IsOpen = true;
        }

        private async void StartFromPreset_Click(object sender, RoutedEventArgs e)
        {
            if (sender is not FrameworkElement { Tag: string action }) return;
            try
            {
                await StartFromPresetAsync(action);
            }
            catch (OperationCanceledException) { }
            catch (Exception ex)
            {
                _logger.Warning("RoutineEditorWindow", "routine-preset-failed", nameof(StartFromPreset_Click), ex);
                if (!_isClosed) await _dialogs.ShowErrorAsync(LocalizationContext.GetService(this)["Preset_Failed"],
                    LocalizationContext.GetService(this)["Preset_Review"]);
            }
        }

        internal async Task StartFromPresetAsync(string action)
        {
            if (_isClosed || _isReviewingPreset || _isConfirmingReset || _isCheckingRoutine || _isTestingRoutine ||
                _isCapturingSetup || _isConfirmingDiscardClose || !_viewModel.ShowStarterTemplates) return;
            _isReviewingPreset = true;
            try
            {
                if (Enum.TryParse<RoutineStarterTemplate>(action, out var starter) && Enum.IsDefined(starter))
                {
                    if (!await ConfirmDiscardChangesAsync(replacingDraft: true) || _isClosed || !_viewModel.ShowStarterTemplates) return;
                    _viewModel.ApplyStarterTemplate(starter, LocalizationContext.GetService(this));
                    RefreshReplacedDraft();
                    if (starter == RoutineStarterTemplate.PerAppRouting)
                    {
                        RoutingTargetApplicationPicker.TargetTextBox.Focus();
                        RoutingTargetApplicationPicker.BringIntoView();
                    }
                    return;
                }
                if (_reviewPreset == null) return;
                AudioRoutine? preset = await _reviewPreset(this, action);
                if (preset == null || _isClosed || !_viewModel.ShowStarterTemplates ||
                    !await ConfirmDiscardChangesAsync(replacingDraft: true) || _isClosed) return;
                _viewModel.ApplyReviewedPreset(preset);
                RefreshReplacedDraft();
                QueuePackagedAppsPreloadIfNeeded();
            }
            finally { _isReviewingPreset = false; }
        }

        private void ConditionDayOfWeekPicker_PresetSelected(object? _, DaySelectionPreset preset)
        {
            if (!_isClosed) _viewModel.ApplyConditionDayPreset(preset);
        }

        private void DismissStarterTemplates_Click(object sender, RoutedEventArgs e)
        {
            if (!_isClosed) _viewModel.DismissStarterTemplates();
        }

        private static void ObserveLateFault(Task? source)
        {
            if (source != null) _ = source.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
        }

        private async void TestRoutine_Click(object sender, RoutedEventArgs e)
        {
            if (_testRoutine == null || _isClosed || _isTestingRoutine || _isCheckingRoutine) return;
            if (_viewModel.ValidateMessage() is { } error)
            {
                _viewModel.MarkValidationAttempted();
                if (_viewModel.ValidationIssues is [var firstIssue, ..])
                {
                    NavigateToValidationIssue(firstIssue);
                }
                _readinessState = null;
                _hasReadinessOrTestStatus = true;
                ReadinessPanel.Visibility = _isWideLayout ? Visibility.Collapsed : Visibility.Visible;
                LocalizationContext.SetText(ReadinessText, TextBlock.TextProperty, error);
                ReadinessText.SetResourceReference(TextBlock.ForegroundProperty, "DialogWarningBrush");
                ReadinessCheckedText.Visibility = Visibility.Collapsed;
                UpdateRailReadiness(null, error, stale: false);
                return;
            }

            AudioRoutine snapshot = _viewModel.BuildRoutine();
            _readinessState = CaptureReadinessState(snapshot);
            int revision = _editRevision;
            _statusIsTestRun = true;
            CancellationToken token = _checkLifetime.Token;
            Task<RoutineExecutionResult>? source = null;
            _isTestingRoutine = true;
            UpdateReadinessButton();
            LocalizationContext.SetText(TestRoutineButton, ContentControl.ContentProperty, new("Routine_Testing"));
            try
            {
                source = _testRoutine(snapshot, token);
                RoutineExecutionResult result = await source.WaitAsync(token);
                if (_isClosed) return;

                bool stale = revision != _editRevision;
                string status = result switch
                {
                    _ when stale => "Routine_TestRunChanged",
                    { Skipped: true } when string.IsNullOrWhiteSpace(result.SkipReason) => "Routine_Skipped",
                    { Skipped: true } => "Routine_TestRunSkipped",
                    { Success: true } => "Routine_TestRunSucceeded",
                    { HasPartialSuccess: true } => "Routine_TestRunPartial",
                    _ => "Routine_TestRunFailed",
                };
                string? reason = result.SkipReason;
                string StatusPresentation(LocalizationService localization) => status == "Routine_TestRunSkipped"
                    ? localization.FormatKey(status, AppMessages.Translate(reason!, localization)) : localization[status];
                string brushKey = stale ? "MutedTextBrush" : result.Success && !result.Skipped ? "DialogSuccessBrush" : "DialogWarningBrush";

                _hasReadinessOrTestStatus = true;
                ReadinessPanel.Visibility = _isWideLayout ? Visibility.Collapsed : Visibility.Visible;
                LocalizationContext.SetPresentation(ReadinessText, TextBlock.TextProperty, StatusPresentation);
                ReadinessText.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
                ReadinessCheckedText.Visibility = Visibility.Collapsed;

                LocalizationContext.SetText(RailReadinessHeading, TextBlock.TextProperty, new("Routine_TestRunHeading"));
                RailReadinessCard.Visibility = _isWideLayout ? Visibility.Visible : Visibility.Collapsed;
                LocalizationContext.SetPresentation(RailReadinessSummaryText, TextBlock.TextProperty, StatusPresentation);
                RailReadinessSummaryText.SetResourceReference(TextBlock.ForegroundProperty, brushKey);
                RailReadinessChecksList.ItemsSource = NarrowReadinessChecksList.ItemsSource = null;
                RailReadinessCheckedText.Visibility = Visibility.Collapsed;
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                ObserveLateFault(source);
            }
            catch (Exception ex)
            {
                _logger.Warning("RoutineEditorWindow", "routine-test-run-failed", nameof(TestRoutine_Click), ex);
                if (!_isClosed)
                {
                    LocalizedText failed = new("Routine_TestRunFailed");
                    _hasReadinessOrTestStatus = true;
                    ReadinessPanel.Visibility = _isWideLayout ? Visibility.Collapsed : Visibility.Visible;
                    LocalizationContext.SetText(ReadinessText, TextBlock.TextProperty, failed);
                    ReadinessText.SetResourceReference(TextBlock.ForegroundProperty, "DialogWarningBrush");
                    ReadinessCheckedText.Visibility = Visibility.Collapsed;
                    UpdateRailReadiness(null, failed, stale: false);
                    _statusIsTestRun = true;
                    LocalizationContext.SetText(RailReadinessHeading, TextBlock.TextProperty, new("Routine_TestRunHeading"));
                }
            }
            finally
            {
                _isTestingRoutine = false;
                if (!_isClosed)
                {
                    LocalizationContext.SetText(TestRoutineButton, ContentControl.ContentProperty, new("Routine_TestRun"));
                    UpdateReadinessButton();
                }
            }
        }

        private void NetworkPicker_DropDownOpened(object sender, EventArgs e)
        {
            if (!_isClosed && !_viewModel.IsScanningNetworks) _ = _viewModel.RefreshNetworksAsync();
        }

        private async void CaptureCurrentSetup_Click(object sender, RoutedEventArgs e)
        {
            if (_isClosed || _isCapturingSetup) return;
            _isCapturingSetup = true;
            CaptureCurrentSetupButton.IsEnabled = false;
            try
            {
                await _viewModel.CaptureCurrentAudioSetupAsync();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _logger.Warning("RoutineEditorWindow", "capture-current-setup-failed", nameof(CaptureCurrentSetup_Click), ex);
            }
            finally
            {
                _isCapturingSetup = false;
                if (!_isClosed)
                {
                    CaptureCurrentSetupButton.IsEnabled = true;
                }
            }
        }

        private void SystemRoutingOption_Click(object sender, RoutedEventArgs e)
        {
            if (!_isClosed) _viewModel.SwitchToSystemRouting();
        }

        private void ApplicationRoutingOption_Click(object sender, RoutedEventArgs e)
        {
            if (!_isClosed) _viewModel.SwitchToApplicationRouting();
        }

        private void TriggerDelayPreset_Click(object sender, RoutedEventArgs e)
        {
            if (!_isClosed && sender is Button { Tag: string tag } && int.TryParse(tag, out int seconds))
            {
                _viewModel.TriggerDelaySeconds = seconds;
            }
        }

        private void ValidationIssue_Click(object sender, RoutedEventArgs e)
        {
            if (!_isClosed && sender is Button { DataContext: RoutineValidationIssue issue })
            {
                NavigateToValidationIssue(issue);
            }
        }

        private void ReadinessIssue_Click(object sender, RoutedEventArgs e)
        {
            if (!_isClosed && sender is Button { DataContext: ReadinessCheckRow { Destination: { } destination } })
                NavigateToField(destination.Section, destination.Field);
        }

        internal void NavigateToValidationIssue(RoutineValidationIssue issue) => NavigateToField(issue.Section, issue.FieldKey);

        private void NavigateToField(RoutineEditorSection section, string field)
        {
            _viewModel.SelectedSection = section;
            FrameworkElement? target = null;
            bool selectAll = false;
            switch (field)
            {
                case "Enabled":
                    target = RoutineEnabledCheckBox;
                    break;
                case "InputDevice":
                    target = InputDeviceBox;
                    break;
                case "CommunicationsInput":
                    CommunicationsExpander.IsExpanded = true;
                    target = CommunicationsInputBox;
                    break;
                case "OutputMute":
                case "InputMute":
                case "InputMonitoring":
                    VolumeTargetsExpander.IsExpanded = true;
                    target = field == "InputMute" ? InputMuteActionBox : field == "OutputMute" ? OutputMuteActionBox : InputMonitoringActionBox;
                    break;
                case "RequiredNetwork":
                    ConditionsExpander.IsExpanded = true;
                    target = RequiredNetworkBox;
                    break;
                case "RoutineName":
                    target = RoutineNameTextBox;
                    selectAll = true;
                    break;
                case "Volume":
                case "MasterVolume":
                    VolumeTargetsExpander.IsExpanded = true;
                    target = MasterVolumeTextBox;
                    break;
                case "MicVolume":
                    VolumeTargetsExpander.IsExpanded = true;
                    target = MicVolumeTextBox;
                    break;
                case "AppVolume":
                    VolumeTargetsExpander.IsExpanded = true;
                    target = AppVolumeTextBox;
                    break;
                case "RestorePreviousAudio":
                    target = RestorePreviousAudioCheckBox;
                    break;
                case "PlayCompletionSound":
                    target = PlayCompletionSoundCheckBox;
                    break;
                case "AppAudioRules":
                    AppAudioRulesExpander.IsExpanded = true;
                    target = AppAudioRuleTargetPicker.TargetTextBox;
                    break;
                case "TargetApp":
                    target = RoutingTargetApplicationPicker.TargetTextBox;
                    break;
                case "OutputDevice":
                    target = OutputDeviceBox;
                    break;
                case "Communications":
                    CommunicationsExpander.IsExpanded = true;
                    target = CommunicationsOutputBox;
                    break;
                case "Hotkey":
                    target = RoutineHotkeyBox.CaptureTextBox;
                    break;
                case "HotkeyCycleGroup":
                    HotkeyCyclingExpander.IsExpanded = true;
                    target = HotkeyCycleGroupBox;
                    break;
                case "TriggerDelay":
                    target = TriggerDelayTextBox;
                    break;
                case "TriggerEditor":
                    if (InlineTriggerEditorCard.Visibility == Visibility.Visible)
                    {
                        _ = Dispatcher.BeginInvoke(() =>
                        {
                            if (_isClosed) return;
                            InlineTriggerEditorCard.BringIntoView();
                            InlineTriggerEditorPanel.FocusTriggerType();
                        }, DispatcherPriority.Loaded);
                    }
                    else
                    {
                        target = NewTriggerButton;
                    }
                    break;
                case "Requirements":
                    ConditionsExpander.IsExpanded = true;
                    target = ConditionsExpander;
                    break;
                case "TimeCondition":
                    ConditionsExpander.IsExpanded = true;
                    target = RequireTimeWindowBox;
                    break;
                case "RequiredDevice":
                    ConditionsExpander.IsExpanded = true;
                    target = RequiredDeviceBox;
                    break;
                case "RequiredApplication":
                    ConditionsExpander.IsExpanded = true;
                    target = RequiredApplicationPicker.TargetTextBox;
                    break;
            }

            if (target == null) return;
            _ = Dispatcher.BeginInvoke(() =>
            {
                if (_isClosed) return;
                target.BringIntoView();
                target.Focus();
                if (selectAll && target is TextBox box) box.SelectAll();
            }, DispatcherPriority.Loaded);
        }

        private void AddTrigger_Click(object sender, RoutedEventArgs e)
        {
            if (_isClosed || _triggerEditor != null || sender is not Button button) return;
            _viewModel.SelectedSection = RoutineEditorSection.Triggers;
            _viewModel.AddAutomaticTrigger();
            ShowTriggerEditor(button);
        }

        private void EditTrigger_Click(object sender, RoutedEventArgs e)
        {
            if (!_isClosed && _triggerEditor == null && sender is Button { DataContext: RoutineEditorViewModel.TriggerEntry entry } button)
            {
                _viewModel.SelectedSection = RoutineEditorSection.Triggers;
                _viewModel.EditAutomaticTrigger(entry);
                ShowTriggerEditor(button);
            }
        }

        private void TriggerRow_MouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            if (e.ClickCount == 2 && !_isClosed && _triggerEditor == null && !_viewModel.IsEditingAutomaticTrigger
                && sender is Border { DataContext: RoutineEditorViewModel.TriggerEntry entry })
            {
                _viewModel.SelectedSection = RoutineEditorSection.Triggers;
                _viewModel.EditAutomaticTrigger(entry);
                ShowTriggerEditor(NewTriggerButton);
                e.Handled = true;
            }
        }

        private RoutineTriggerEditorPanel InlineTriggerEditorPanel => (RoutineTriggerEditorPanel)InlineTriggerEditorCard.Child;

        private void ShowTriggerEditor(Button returnFocus)
        {
            if (!_viewModel.IsEditingAutomaticTrigger) return;
            if (_presentTriggerEditorOverride == null)
            {
                _inlineTriggerReturnFocus = returnFocus;
                InlineTriggerEditorCard.Child ??= (RoutineTriggerEditorPanel)
                    ((DataTemplate)InlineTriggerEditorCard.Resources["TriggerEditorTemplate"]).LoadContent();
                InlineTriggerEditorCard.Visibility = Visibility.Visible;
                _ = Dispatcher.BeginInvoke(() =>
                {
                    if (_isClosed || InlineTriggerEditorCard.Visibility != Visibility.Visible) return;
                    InlineTriggerEditorCard.BringIntoView();
                    InlineTriggerEditorPanel.FocusTriggerType();
                }, DispatcherPriority.Loaded);
                return;
            }

            try
            {
                _triggerEditor = new RoutineTriggerEditorWindow(
                    _viewModel,
                    (owner, button, token) => BrowseExecutable(owner, EditorTarget(AppTargetSlot.Trigger), token),
                    (owner, button, token) => PickPackagedAppAsync(owner, EditorTarget(AppTargetSlot.Trigger), button, token),
                    (owner, button, token) => PickRunningAppAsync(owner, EditorTarget(AppTargetSlot.Trigger), button, token));
                LocalizationContext.SetService(_triggerEditor, LocalizationContext.GetService(this));
                _presentTriggerEditorOverride(_triggerEditor);
            }
            finally
            {
                if (_triggerEditor is { IsClosed: false } dialog) dialog.Close();
                _triggerEditor = null;
                if (!_isClosed)
                {
                    _viewModel.CancelTriggerEdit();
                    if (IsActive && returnFocus.IsVisible && returnFocus.IsEnabled) returnFocus.Focus();
                }
            }
        }

        private void InlineTrigger_ConfirmRequested(object sender, RoutedEventArgs e)
        {
            if (_isClosed) return;
            if (_viewModel.ConfirmTriggerEdit())
            {
                InlineTriggerEditorCard.Visibility = Visibility.Collapsed;
                if (_inlineTriggerReturnFocus is { IsVisible: true, IsEnabled: true } focus) focus.Focus();
                _inlineTriggerReturnFocus = null;
            }
        }

        private void EditAppAudioRule_Click(object sender, RoutedEventArgs e)
        {
            if (_isClosed || Dispatcher.HasShutdownStarted) return;
            _ = Dispatcher.BeginInvoke(() =>
            {
                if (!_isClosed && NewAppAudioRuleVolumeTextBox.IsVisible)
                {
                    NewAppAudioRuleVolumeTextBox.Focus();
                    NewAppAudioRuleVolumeTextBox.SelectAll();
                }
            }, DispatcherPriority.Input);
        }

        private void RoutineEditorWindow_KeyDown(object sender, KeyEventArgs e)
        {
            if (!_isClosed && _triggerEditor == null)
                SectionNavigation.Select(e, Keyboard.Modifiers, ActionsSectionTab, TriggersSectionTab, ConditionsSectionTab);
        }

        private void RoutineEditorWindow_PreviewKeyDown(object sender, KeyEventArgs e)
        {
            if (e.Key != Key.Escape || Keyboard.Modifiers != ModifierKeys.None
                || _isClosed || _triggerEditor != null || !_viewModel.IsEditingAutomaticTrigger)
            {
                return;
            }

            if (InfoPopupService.Instance.TryDismissKeyboardHelp(this))
            {
                e.Handled = true;
                return;
            }

            if (MainWindowInteractionHelper.IsAnyComboBoxDropDownOpen(this))
            {
                return;
            }

            if (e.OriginalSource is TextBox textBox
                && Microsoft.Xaml.Behaviors.Interaction.GetBehaviors(textBox).OfType<Behaviors.HotkeyCaptureBehavior>().Any())
            {
                return;
            }

            if (!e.IsRepeat) InlineTrigger_CancelRequested(this, new RoutedEventArgs());
            e.Handled = true;
        }

        private void InlineTrigger_CancelRequested(object sender, RoutedEventArgs e)
        {
            if (_isClosed) return;
            _viewModel.CancelTriggerEdit();
            InlineTriggerEditorCard.Visibility = Visibility.Collapsed;
            if (_inlineTriggerReturnFocus is { IsVisible: true, IsEnabled: true } focus) focus.Focus();
            _inlineTriggerReturnFocus = null;
        }

        private void InlineTrigger_BrowseRequested(object sender, AppTargetPickerActionEventArgs e)
        {
            if (!_isClosed) BrowseExecutable(this, EditorTarget(AppTargetSlot.Trigger), _checkLifetime.Token);
        }

        private async void InlineTrigger_RunningAppRequested(object sender, AppTargetPickerActionEventArgs e)
        {
            if (!_isClosed) await RunPickerSafelyAsync(() => PickRunningAppAsync(this, EditorTarget(AppTargetSlot.Trigger), e.SourceButton, _checkLifetime.Token), nameof(InlineTrigger_RunningAppRequested));
        }

        private async void InlineTrigger_PackagedAppRequested(object sender, AppTargetPickerActionEventArgs e)
        {
            if (!_isClosed) await RunPickerSafelyAsync(() => PickPackagedAppAsync(this, EditorTarget(AppTargetSlot.Trigger), e.SourceButton, _checkLifetime.Token), nameof(InlineTrigger_PackagedAppRequested));
        }

        private void RemoveTrigger_Click(object sender, RoutedEventArgs e)
        {
            if (sender is Button { DataContext: RoutineEditorViewModel.TriggerEntry entry }) _viewModel.RemoveAutomaticTrigger(entry);
        }

        private void UpdateRailReadiness(Services.Routines.RoutineReadinessResult? result, LocalizedText? error, bool stale)
        {
            _statusIsTestRun = false;
            LocalizationContext.SetText(RailReadinessHeading, TextBlock.TextProperty, new("Routine_ReadinessHeading"));
            RailReadinessCard.Visibility = _isWideLayout ? Visibility.Visible : Visibility.Collapsed;
            if (error != null)
            {
                LocalizationContext.SetText(RailReadinessSummaryText, TextBlock.TextProperty, error);
                RailReadinessSummaryText.SetResourceReference(TextBlock.ForegroundProperty, "DialogWarningBrush");
                RailReadinessChecksList.ItemsSource = NarrowReadinessChecksList.ItemsSource = null;
                RailReadinessCheckedText.Visibility = Visibility.Collapsed;
                return;
            }

            if (result == null)
            {
                RailReadinessCard.Visibility = Visibility.Collapsed;
                return;
            }

            if (stale)
            {
                LocalizationContext.SetText(RailReadinessSummaryText, TextBlock.TextProperty, new("Routine_ReadinessChanged"));
                RailReadinessSummaryText.SetResourceReference(TextBlock.ForegroundProperty, "MutedTextBrush");
                RailReadinessChecksList.ItemsSource = NarrowReadinessChecksList.ItemsSource = null;
                RailReadinessCheckedText.Visibility = Visibility.Collapsed;
                return;
            }

            string headingKey = result.Unavailable ? "Routine_ReadinessUnavailable" : result.Ready ? "Routine_Ready" : "Routine_NotReady";
            LocalizationContext.SetText(RailReadinessSummaryText, TextBlock.TextProperty, new(headingKey));
            RailReadinessSummaryText.SetResourceReference(TextBlock.ForegroundProperty, result.Ready ? "DialogSuccessBrush" : "DialogWarningBrush");

            var rows = result.Checks.Select(check =>
            {
                string Presentation(LocalizationService loc)
                {
                    string text = check.UiMessage == null ? AppMessages.Translate(check.Message, loc) : loc.Format(check.UiMessage);
                    return string.IsNullOrWhiteSpace(check.Target) ? text : $"{text} ({check.Target})";
                }
                return new ReadinessCheckRow(check.Status, Presentation, check.Area, check.Code);
            }).ToList();

            if (result.Changes.Count > 0)
            {
                rows.Add(new ReadinessCheckRow("preview-heading", loc => loc["RoutinePreview_Heading"]));
                foreach (var change in result.Changes)
                    rows.Add(new ReadinessCheckRow("preview", change.Format));
            }
            RailReadinessChecksList.ItemsSource = rows;
            // The compact ready summary already includes simulation results. Only build a second
            // set of controls when a failed check needs an actionable link.
            NarrowReadinessChecksList.ItemsSource = result.Ready ? null
                : rows.Where(static row => row.Status != "ready" || row.Area == "application-routing").ToArray();
            ReadinessPanel.ScrollToTop();
            LocalizationContext.SetText(RailReadinessCheckedText, TextBlock.TextProperty, new("Routine_ReadinessChecked", result.CheckedUtc.ToLocalTime()));
            RailReadinessCheckedText.Visibility = Visibility.Visible;
        }

        private async void CheckRoutine_Click(object sender, RoutedEventArgs e)
        {
            if (_checkRoutine == null || _isClosed || _isCheckingRoutine || _isTestingRoutine) return;
            if (_viewModel.ValidateMessage() is { } error)
            {
                _viewModel.MarkValidationAttempted();
                if (_viewModel.ValidationIssues is [var firstIssue, ..])
                {
                    NavigateToValidationIssue(firstIssue);
                }
                _hasReadinessOrTestStatus = true;
                ReadinessPanel.Visibility = _isWideLayout ? Visibility.Collapsed : Visibility.Visible;
                LocalizationContext.SetText(ReadinessText, TextBlock.TextProperty, error);
                ReadinessText.SetResourceReference(TextBlock.ForegroundProperty, "DialogWarningBrush");
                ReadinessCheckedText.Visibility = Visibility.Collapsed;
                UpdateRailReadiness(null, error, stale: false);
                return;
            }
            AudioRoutine snapshot = _viewModel.BuildRoutine();
            _readinessState = CaptureReadinessState(snapshot);
            int revision = _editRevision;
            _statusIsTestRun = false;
            CancellationToken token = _checkLifetime.Token;
            Task<Services.Routines.RoutineReadinessResult>? source = null;
            _isCheckingRoutine = true;
            UpdateReadinessButton();
            try
            {
                source = _checkRoutine(snapshot, token);
                Task<Services.Routines.RoutineReadinessResult> pending = source.WaitAsync(token);
                if (!pending.IsCompleted && await Task.WhenAny(pending, Task.Delay(200, token)) != pending && !_isClosed)
                    LocalizationContext.SetText(CheckRoutineButton, ContentControl.ContentProperty, new("Routine_Checking"));
                var result = await pending;
                if (_isClosed) return;
                bool stale = revision != _editRevision;
                _hasReadinessOrTestStatus = true;
                ReadinessPanel.Visibility = _isWideLayout ? Visibility.Collapsed : Visibility.Visible;
                ReadinessText.SetResourceReference(TextBlock.ForegroundProperty, stale ? "MutedTextBrush" : result.Ready ? "DialogSuccessBrush" : "DialogWarningBrush");
                if (stale)
                {
                    LocalizationContext.SetText(ReadinessText, TextBlock.TextProperty, new("Routine_ReadinessChanged"));
                }
                else
                {
                    if (result.Ready)
                        LocalizationContext.SetPresentation(ReadinessText, TextBlock.TextProperty, result.FormatForUi);
                    else
                        LocalizationContext.SetText(ReadinessText, TextBlock.TextProperty,
                            new(result.Unavailable ? "Routine_ReadinessUnavailable" : "Routine_NotReady"));
                }
                LocalizationContext.SetText(ReadinessCheckedText, TextBlock.TextProperty, new("Routine_ReadinessChecked", result.CheckedUtc.ToLocalTime()));
                ReadinessCheckedText.Visibility = stale ? Visibility.Collapsed : Visibility.Visible;
                UpdateRailReadiness(result, null, stale);
                if (_isWideLayout && !stale && (!result.Ready || result.Changes.Count > 0))
                {
                    _ = Dispatcher.BeginInvoke(() =>
                    {
                        if (!_isClosed && _isWideLayout && revision == _editRevision)
                            RailReadinessCard.BringIntoView();
                    }, DispatcherPriority.Loaded);
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                ObserveLateFault(source);
            }
            catch (Exception ex)
            {
                _logger.Warning("RoutineEditorWindow", "routine-readiness-check-failed", nameof(CheckRoutine_Click), ex);
                if (!_isClosed)
                {
                    _hasReadinessOrTestStatus = true;
                    ReadinessPanel.Visibility = _isWideLayout ? Visibility.Collapsed : Visibility.Visible;
                    LocalizationContext.SetText(ReadinessText, TextBlock.TextProperty, new("Routine_ReadinessFailed"));
                    ReadinessText.SetResourceReference(TextBlock.ForegroundProperty, "DialogWarningBrush");
                    ReadinessCheckedText.Visibility = Visibility.Collapsed;
                    UpdateRailReadiness(null, new("Routine_ReadinessFailed"), stale: false);
                }
            }
            finally
            {
                _isCheckingRoutine = false;
                if (!_isClosed)
                {
                    LocalizationContext.SetText(CheckRoutineButton, ContentControl.ContentProperty, new("Ui_CheckRoutine"));
                    UpdateReadinessButton();
                }
            }
        }

        private void ApplyDraft_CanExecute(object sender, CanExecuteRoutedEventArgs e)
        {
            e.CanExecute = !_isClosed && !_isTestingRoutine && !_isCapturingSetup && !_isConfirmingReset
                && !_isConfirmingDiscardClose && !_isReviewingPreset && _viewModel.CanSaveRoutine
                && !RoutineHotkeyBox.IsKeyboardFocusWithin && SaveRoutineButton.IsEnabled;
            e.Handled = true;
        }

        private async void Save_Click(object sender, RoutedEventArgs e)
        {
            try
            {
                if (!DialogWindowHelper.TryGetViewModel(this, out RoutineEditorViewModel? viewModel, setDialogResultOnFailure: true))
                {
                    return;
                }

                if (viewModel.ValidateMessage() is { } validationMessage)
                {
                    viewModel.MarkValidationAttempted();
                    if (viewModel.ValidationIssues is [var firstIssue, ..])
                    {
                        NavigateToValidationIssue(firstIssue);
                    }
                    await _dialogs.ShowAsync(AppDialogRequest.Acknowledge(validationMessage, DialogText.Captions.InvalidSettings, AppDialogKind.Warning, this));
                    return;
                }

                ResultRoutine = viewModel.BuildRoutine();
                DialogResult = true;
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _logger.Warning("RoutineEditorWindow", "routine-save-click-failed", nameof(Save_Click), ex);
            }
        }

        private void RoutingTargetApp_BrowseRequested(object sender, AppTargetPickerActionEventArgs e)
        {
            if (!_isClosed) BrowseExecutable(this, EditorTarget(AppTargetSlot.RoutingTarget), _checkLifetime.Token);
        }

        private async void RoutingTargetApp_RunningAppRequested(object sender, AppTargetPickerActionEventArgs e)
        {
            if (!_isClosed) await RunPickerSafelyAsync(() => PickRunningAppAsync(this, EditorTarget(AppTargetSlot.RoutingTarget), e.SourceButton, _checkLifetime.Token), nameof(RoutingTargetApp_RunningAppRequested));
        }

        private async void RoutingTargetApp_PackagedAppRequested(object sender, AppTargetPickerActionEventArgs e)
        {
            if (!_isClosed) await RunPickerSafelyAsync(() => PickPackagedAppAsync(this, EditorTarget(AppTargetSlot.RoutingTarget), e.SourceButton, _checkLifetime.Token), nameof(RoutingTargetApp_PackagedAppRequested));
        }

        private void RequiredConditionApp_BrowseRequested(object sender, AppTargetPickerActionEventArgs e)
        {
            if (!_isClosed) BrowseExecutable(this, EditorTarget(AppTargetSlot.RequiredCondition), _checkLifetime.Token);
        }

        private async void RequiredConditionApp_RunningAppRequested(object sender, AppTargetPickerActionEventArgs e)
        {
            if (!_isClosed) await RunPickerSafelyAsync(() => PickRunningAppAsync(this, EditorTarget(AppTargetSlot.RequiredCondition), e.SourceButton, _checkLifetime.Token), nameof(RequiredConditionApp_RunningAppRequested));
        }

        private async void RequiredConditionApp_PackagedAppRequested(object sender, AppTargetPickerActionEventArgs e)
        {
            if (!_isClosed) await RunPickerSafelyAsync(() => PickPackagedAppAsync(this, EditorTarget(AppTargetSlot.RequiredCondition), e.SourceButton, _checkLifetime.Token), nameof(RequiredConditionApp_PackagedAppRequested));
        }

        private void AppAudioRule_BrowseRequested(object sender, AppTargetPickerActionEventArgs e)
        {
            if (!_isClosed) BrowseExecutable(this, EditorTarget(AppTargetSlot.AppAudioRule), _checkLifetime.Token);
        }

        private async void AppAudioRule_RunningAppRequested(object sender, AppTargetPickerActionEventArgs e)
        {
            if (!_isClosed) await RunPickerSafelyAsync(() => PickRunningAppAsync(this, EditorTarget(AppTargetSlot.AppAudioRule), e.SourceButton, _checkLifetime.Token), nameof(AppAudioRule_RunningAppRequested));
        }

        private async void AppAudioRule_PackagedAppRequested(object sender, AppTargetPickerActionEventArgs e)
        {
            if (!_isClosed) await RunPickerSafelyAsync(() => PickPackagedAppAsync(this, EditorTarget(AppTargetSlot.AppAudioRule), e.SourceButton, _checkLifetime.Token), nameof(AppAudioRule_PackagedAppRequested));
        }

        private async Task RunPickerSafelyAsync(Func<Task> action, string operation)
        {
            try
            {
                await action();
            }
            catch (OperationCanceledException)
            {
            }
            catch (Exception ex)
            {
                _logger.Warning("RoutineEditorWindow", "app-target-picker-failed", operation, ex);
            }
        }

        private readonly record struct PickerTarget(string Path, Action<string, bool, string?> Apply);

        private PickerTarget EditorTarget(AppTargetSlot slot)
        {
            string previous = GetAppTargetPath(_viewModel, slot);
            return new(previous, (path, packaged, name) =>
            {
                ApplyAppTargetPath(_viewModel, slot, path, packaged, name);
                if (slot != AppTargetSlot.RoutingTarget || !string.IsNullOrWhiteSpace(previous)
                    || _viewModel.IsEditingExistingRoutine || _viewModel.SelectedOutputIndex > 0 || _viewModel.SelectedInputIndex > 0
                    || !string.IsNullOrWhiteSpace(_viewModel.AppVolumePercentText) || _viewModel.AppMuteAction != RoutineMuteAction.Unchanged) return;

                // After a successful first choice, move past the picker buttons to the
                // routing controls. Typing a path and cancelling a picker keep their focus.
                _ = Dispatcher.InvokeAsync(() =>
                {
                    if (_isClosed || !IsActive || !OutputDeviceBox.IsVisible || !_viewModel.RouteToApplication) return;
                    OutputDeviceBox.Focus();
                    OutputDeviceBox.BringIntoView();
                }, DispatcherPriority.Loaded);
            });
        }

        // The review owns the temporary paths. Do not edit the underlying routine until
        // all fields are valid and the user has accepted the replacement draft.
        internal void ConnectPresetPicker(PresetReviewWindow review, AppTargetPickerControl picker)
        {
            PickerTarget Destination() => new(picker.TargetPath, (path, _, name) =>
            {
                picker.TargetPath = path;
                picker.ResolvedAppName = name ?? string.Empty;
                picker.HasResolvedApp = !string.IsNullOrWhiteSpace(name);
            });

            picker.BrowseRequested += (_, _) =>
            {
                if (!_isClosed) BrowseExecutable(review, Destination(), _checkLifetime.Token);
            };
            picker.RunningAppRequested += async (_, args) =>
            {
                if (!_isClosed) await RunPickerSafelyAsync(() => PickRunningAppAsync(review, Destination(), args.SourceButton,
                    _checkLifetime.Token), nameof(PickRunningAppAsync));
            };
            picker.PackagedAppRequested += async (_, args) =>
            {
                if (!_isClosed) await RunPickerSafelyAsync(() => PickPackagedAppAsync(review, Destination(), args.SourceButton,
                    _checkLifetime.Token), nameof(PickPackagedAppAsync));
            };
        }

        private static string GetAppTargetPath(RoutineEditorViewModel viewModel, AppTargetSlot slot) => slot switch
        {
            AppTargetSlot.RoutingTarget => viewModel.TargetAppPath,
            AppTargetSlot.RequiredCondition => viewModel.RequiredApplicationPath,
            AppTargetSlot.AppAudioRule => viewModel.NewAppAudioRulePath,
            _ => viewModel.TriggerAppPath,
        };

        private static void ApplyAppTargetPath(RoutineEditorViewModel viewModel, AppTargetSlot slot, string targetPath, bool isPackagedApp, string? displayName = null)
        {
            if (isPackagedApp)
            {
                if (slot == AppTargetSlot.RequiredCondition) viewModel.RequiredApplicationPath = targetPath;
                else if (slot == AppTargetSlot.RoutingTarget) viewModel.TargetAppPath = targetPath;
                else if (slot == AppTargetSlot.AppAudioRule) viewModel.NewAppAudioRulePath = targetPath;
                else viewModel.ApplyPackagedAppId(targetPath);

                viewModel.SetResolvedPackagedAppDisplayName(displayName, targetPath);
                return;
            }

            string normalized = RoutineTriggerPathHelper.NormalizeExecutablePath(targetPath);
            if (slot == AppTargetSlot.RequiredCondition) viewModel.RequiredApplicationPath = normalized;
            else if (slot == AppTargetSlot.RoutingTarget) viewModel.TargetAppPath = normalized;
            else if (slot == AppTargetSlot.AppAudioRule) viewModel.NewAppAudioRulePath = normalized;
            else viewModel.ApplyExecutablePath(normalized);
        }

        private void BrowseExecutable(Window owner, PickerTarget target, CancellationToken cancellationToken)
        {
            if (_isClosed || cancellationToken.IsCancellationRequested) return;
            if (!DialogWindowHelper.TryGetViewModel(this, out RoutineEditorViewModel? _))
            {
                return;
            }

            var dialog = new OpenFileDialog
            {
                Title = LocalizationContext.GetService(this)["Routine_ExecutableTitle"],
                Filter = LocalizationContext.GetService(this)["Routine_ExecutableFilter"],
                CheckFileExists = true,
                Multiselect = false,
                RestoreDirectory = true,
            };

            if (TryGetExecutableDialogSeed(target.Path, out string initialDirectory, out string fileName))
            {
                dialog.FileName = fileName;
                if (!string.IsNullOrWhiteSpace(initialDirectory))
                {
                    dialog.InitialDirectory = initialDirectory;
                }
            }

            if (dialog.ShowDialog(owner) != true || _isClosed || cancellationToken.IsCancellationRequested)
            {
                return;
            }

            target.Apply(dialog.FileName, false, null);
        }

        private async Task PickRunningAppAsync(Window owner, PickerTarget target, Button pickButton, CancellationToken cancellationToken)
        {
            if (_isClosed || _isOpeningRunningAppPicker ||
                cancellationToken.IsCancellationRequested ||
                !DialogWindowHelper.TryGetViewModel(this, out RoutineEditorViewModel? _))
            {
                return;
            }

            _isOpeningRunningAppPicker = true;
            bool pickerShown = false;
            pickButton.IsEnabled = false;
            try
            {
                string preferredTargetPath = target.Path;
                var picker = new RunningAppPickerWindow(
                    new RunningAppPickerViewModel([]),
                    token => Task.Run(() => RunningApplicationDiscovery.Discover(), token),
                    _logger,
                    _dialogs,
                    loadOnOpen: true,
                    preferredTargetPath: preferredTargetPath);
                LocalizationContext.SetService(picker, LocalizationContext.GetService(this));

                pickerShown = true;
                if (DialogWindowHelper.ShowOwnedDialog(picker, owner) == true && !_isClosed && !cancellationToken.IsCancellationRequested
                    && !string.IsNullOrWhiteSpace(picker.SelectedTargetPath))
                {
                    target.Apply(picker.SelectedTargetPath, picker.SelectedIsPackagedApp, picker.SelectedDisplayName);
                }
            }
            catch (Exception ex)
            {
                if (_isClosed || cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                _logger.Warning("RoutineEditorWindow", "routine-running-app-picker-open-failed | result=failure", nameof(PickRunningAppAsync), ex);
                try
                {
                    await _dialogs.ShowInformationAsync("The running app list could not be loaded right now.", DialogText.Captions.Warning, owner, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
            }
            finally
            {
                _isOpeningRunningAppPicker = false;
                if (!_isClosed && !cancellationToken.IsCancellationRequested)
                {
                    pickButton.IsEnabled = true;
                    if (pickerShown && owner.IsActive) pickButton.Focus();
                }
            }
        }

        private async Task PickPackagedAppAsync(Window owner, PickerTarget target, Button pickButton, CancellationToken cancellationToken)
        {
            if (_isClosed || _isOpeningPackagedAppPicker ||
                cancellationToken.IsCancellationRequested ||
                !DialogWindowHelper.TryGetViewModel(this, out RoutineEditorViewModel? _))
            {
                return;
            }

            _isOpeningPackagedAppPicker = true;
            bool pickerShown = false;
            pickButton.IsEnabled = false;
            try
            {
                string preferredAppUserModelId = target.Path;
                var picker = new PackagedAppPickerWindow(new PackagedAppPickerViewModel([]), RefreshPackagedAppsForPickerAsync, _logger, _dialogs,
                    initialLoad: () => LoadPackagedAppsAsync(forceRefresh: false), preferredAppUserModelId: preferredAppUserModelId);
                LocalizationContext.SetService(picker, LocalizationContext.GetService(this));

                pickerShown = true;
                if (DialogWindowHelper.ShowOwnedDialog(picker, owner) == true && !_isClosed && !cancellationToken.IsCancellationRequested
                    && !string.IsNullOrWhiteSpace(picker.SelectedAppUserModelId))
                {
                    target.Apply(picker.SelectedAppUserModelId, true, picker.SelectedAppDisplayName);
                }
            }
            catch (Exception ex)
            {
                if (_isClosed || cancellationToken.IsCancellationRequested)
                {
                    return;
                }

                _logger.Warning(
                    "RoutineEditorWindow",
                    "routine-packaged-app-picker-open-failed | result=failure forceRefresh=false",
                    nameof(PickPackagedAppAsync),
                    ex);
                try
                {
                    await _dialogs.ShowInformationAsync("The packaged app list could not be loaded right now.", DialogText.Captions.Warning, owner, cancellationToken);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { }
            }
            finally
            {
                _isOpeningPackagedAppPicker = false;
                if (!_isClosed && !cancellationToken.IsCancellationRequested)
                {
                    pickButton.IsEnabled = true;
                    if (pickerShown && owner.IsActive) pickButton.Focus();
                }
            }
        }

        private Task<IReadOnlyList<AudioDeviceHelper.PackagedAppIdentity>> RefreshPackagedAppsForPickerAsync()
        {
            return LoadPackagedAppsAsync(forceRefresh: true);
        }
    }
}
