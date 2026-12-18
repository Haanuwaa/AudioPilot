using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using AudioPilot.Localization;
using AudioPilot.Logging;
using AudioPilot.ViewModels;

namespace AudioPilot
{
    public partial class PackagedAppPickerWindow : Window
    {
        private readonly ILogger _logger;
        private readonly Func<Task<IReadOnlyList<AudioDeviceHelper.PackagedAppIdentity>>> _refreshAppsAsync;
        private readonly IAppDialogService _dialogs;
        private readonly CancellationTokenSource _refreshLifetime = new();
        private bool _isRefreshing;
        private bool _isClosed;

        internal PackagedAppPickerWindow(
            PackagedAppPickerViewModel viewModel,
            Func<Task<IReadOnlyList<AudioDeviceHelper.PackagedAppIdentity>>> refreshAppsAsync,
            ILogger? logger = null,
            IAppDialogService? dialogService = null,
            Func<Task<IReadOnlyList<AudioDeviceHelper.PackagedAppIdentity>>>? initialLoad = null,
            string? preferredAppUserModelId = null)
        {
            ArgumentNullException.ThrowIfNull(refreshAppsAsync);

            _logger = logger ?? Logger.Instance;
            _refreshAppsAsync = refreshAppsAsync;
            _dialogs = dialogService ?? AppDialogServiceProvider.Current;
            InitializeComponent();
            MainWindowInteractionHelper.AttachBackgroundFocusReset(this);
            DialogWindowHelper.Initialize(this, viewModel);
            if (initialLoad != null)
            {
                InitialLoadingPanel.Visibility = Visibility.Visible;
                RefreshButton.IsEnabled = false;
                Loaded += LoadInitialApps;
            }

            async void LoadInitialApps(object sender, RoutedEventArgs e)
            {
                Loaded -= LoadInitialApps;
                await LoadAppsAsync(initialLoad!, isInitialLoad: true, preferredAppUserModelId);
            }
        }

        internal string SelectedAppUserModelId =>
            DialogWindowHelper.TryGetViewModel(this, out PackagedAppPickerViewModel? viewModel)
                ? viewModel.ConfirmedAppUserModelId
                : string.Empty;

        internal string SelectedAppDisplayName =>
            DialogWindowHelper.TryGetViewModel(this, out PackagedAppPickerViewModel? viewModel)
                ? viewModel.ConfirmedDisplayName
                : string.Empty;

        protected override void OnSourceInitialized(EventArgs e)
        {
            base.OnSourceInitialized(e);
            DialogWindowHelper.ApplyOwnerOrMainWindowTheme(this);
        }

        protected override void OnClosed(EventArgs e)
        {
            _isClosed = true;
            _refreshLifetime.Cancel();
            _refreshLifetime.Dispose();
            ResetAppIcons();
            if (DialogWindowHelper.TryGetViewModel(this, out PackagedAppPickerViewModel? viewModel))
            {
                viewModel.ReplaceApps([]);
            }
            base.OnClosed(e);
        }

        private void Select_Click(object sender, RoutedEventArgs e)
        {
            TryConfirmSelection();
        }

        private void AppsList_MouseDoubleClick(object sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left &&
                e.OriginalSource is DependencyObject source &&
                ItemsControl.ContainerFromElement(AppsList, source) is ListBoxItem { IsSelected: true })
            {
                TryConfirmSelection();
                e.Handled = true;
            }
        }

        private void SearchTextBox_PreviewKeyDown(object sender, KeyEventArgs e)
            => SearchListNavigation.HandleKey(SearchTextBox, AppsList, e, _isRefreshing);

        private void FocusSearch_Executed(object sender, ExecutedRoutedEventArgs e)
        {
            if (!SearchTextBox.IsEnabled)
            {
                return;
            }

            SearchTextBox.Focus();
            SearchTextBox.SelectAll();
            e.Handled = true;
        }

        private void OpenHelp_Executed(object sender, ExecutedRoutedEventArgs e)
        {
            _ = AppHelp.TryOpen(_logger, "PackagedAppPickerWindow", AppHelpTopic.PackagedApps);
            e.Handled = true;
        }

        private void TryConfirmSelection()
        {
            if (_isClosed || _isRefreshing ||
                !DialogWindowHelper.TryGetViewModel(this, out PackagedAppPickerViewModel? viewModel) ||
                !viewModel.ConfirmSelection())
            {
                return;
            }

            DialogResult = true;
        }

        private async void Refresh_Executed(object sender, ExecutedRoutedEventArgs e)
        {
            e.Handled = true;
            await LoadAppsAsync(_refreshAppsAsync);
        }

        private async Task LoadAppsAsync(Func<Task<IReadOnlyList<AudioDeviceHelper.PackagedAppIdentity>>> read,
            bool isInitialLoad = false, string? preferredAppUserModelId = null)
        {
            if (_isClosed)
            {
                return;
            }
            if (_isRefreshing)
            {
                if (_logger.IsEnabled(LogLevel.Trace))
                {
                    _logger.Trace("PackagedAppPickerWindow", "packaged-app-picker-refresh-skip | reason=already-refreshing", nameof(Refresh_Executed));
                }
                return;
            }

            if (!DialogWindowHelper.TryGetViewModel(this, out PackagedAppPickerViewModel? viewModel))
            {
                if (_logger.IsEnabled(LogLevel.Trace))
                {
                    _logger.Trace("PackagedAppPickerWindow", "packaged-app-picker-refresh-skip | reason=viewmodel-unavailable", nameof(Refresh_Executed));
                }
                return;
            }

            _isRefreshing = true;
            CancellationToken token = _refreshLifetime.Token;
            Task<IReadOnlyList<AudioDeviceHelper.PackagedAppIdentity>>? pending = null;
            bool restoreListFocus = AppsList.IsKeyboardFocusWithin;
            SetRefreshingState(true);
            double? preservedScrollOffset = isInitialLoad ? null : SearchListNavigation.FindScrollViewer(AppsList)?.VerticalOffset;
            string originalQuery = viewModel.SearchText;
            _logger.Debug(
                "PackagedAppPickerWindow",
                () => $"packaged-app-picker-refresh-start | restoreListFocus={restoreListFocus} preserveScroll={preservedScrollOffset.HasValue}",
                nameof(Refresh_Executed));

            try
            {
                pending = read();
                IReadOnlyList<AudioDeviceHelper.PackagedAppIdentity> apps = await pending.WaitAsync(token);
                if (_isClosed)
                {
                    if (_logger.IsEnabled(LogLevel.Debug))
                    {
                        _logger.Debug("PackagedAppPickerWindow", "packaged-app-picker-refresh-abort | reason=window-closed", nameof(Refresh_Executed));
                    }
                    return;
                }

                viewModel.ReplaceApps(apps);
                if (isInitialLoad) viewModel.TrySelectAppUserModelId(preferredAppUserModelId);

                bool restoreScroll = preservedScrollOffset.HasValue && originalQuery == viewModel.SearchText;
                if (restoreScroll)
                {
                    SearchListNavigation.RestoreOffset(AppsList, preservedScrollOffset.GetValueOrDefault(),
                        () => !_isClosed && !_isRefreshing && originalQuery == SearchTextBox.Text);
                }
                else if (viewModel.SelectedApp.HasValue)
                {
                    AppsList.ScrollIntoView(viewModel.SelectedApp.Value);
                }

                _logger.Info(
                    "PackagedAppPickerWindow",
                    () => $"packaged-app-picker-refresh-complete | result=success appCount={apps.Count} restoreListFocus={restoreListFocus} restoreScroll={restoreScroll}",
                    nameof(Refresh_Executed));
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested)
            {
                if (pending != null) _ = pending.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
                    TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            }
            catch (Exception ex)
            {
                if (_isClosed)
                {
                    return;
                }

                _logger.Warning(
                    "PackagedAppPickerWindow",
                    "packaged-app-picker-refresh-failed | result=failure",
                    nameof(Refresh_Executed),
                    ex);
                try
                {
                    await _dialogs.ShowInformationAsync(isInitialLoad
                        ? "The packaged app list could not be loaded right now."
                        : "The packaged app list could not be refreshed right now.", DialogText.Captions.Warning, this, token);
                }
                catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            }
            finally
            {
                _isRefreshing = false;
                if (!_isClosed)
                {
                    InitialLoadingPanel.Visibility = Visibility.Collapsed;
                    SetRefreshingState(false);
                    if (restoreListFocus && IsActive && !SearchTextBox.IsKeyboardFocusWithin && !CancelButton.IsKeyboardFocusWithin)
                    {
                        if (AppsList.HasItems) AppsList.Focus();
                        else SearchTextBox.Focus();
                    }
                }
            }
        }

        private void SetRefreshingState(bool isRefreshing)
        {
            RefreshButton.IsEnabled = !isRefreshing;
            LocalizationContext.SetText(RefreshButton, ContentControl.ContentProperty, new(isRefreshing ? "PackagedApp_Refreshing" : "Ui_Refresh"));
            AppsList.IsEnabled = !isRefreshing;
        }

        private void Window_PreviewMouseLeftButtonDown(object sender, MouseButtonEventArgs e)
        {
            DependencyObject? source = e.OriginalSource as DependencyObject;
            while (source != null && !ReferenceEquals(source, AppsFrame))
            {
                if (source is ListBoxItem or ScrollBar)
                {
                    return;
                }

                source = source switch
                {
                    Visual visual => VisualTreeHelper.GetParent(visual),
                    System.Windows.Media.Media3D.Visual3D visual3D => VisualTreeHelper.GetParent(visual3D),
                    _ => LogicalTreeHelper.GetParent(source)
                };
            }

            if (ReferenceEquals(source, AppsFrame))
            {
                AppsList.UnselectAll();
            }
        }
    }
}
