using System.Collections;
using System.Collections.Specialized;
using System.ComponentModel;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Threading;
using AudioPilot.Behaviors;
using AudioPilot.Constants;
using AudioPilot.Coordinators;
using AudioPilot.Localization;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.ViewModels;
using Microsoft.Xaml.Behaviors;
using NAudio.CoreAudioApi;

namespace AudioPilot;

internal sealed record ListManagerDetail(string Label, string Text, string TimeName = "");

public partial class ListManagerWindow : Window
{
    private static readonly DependencyPropertyKey ShowsConfiguredOrderPropertyKey =
        DependencyProperty.RegisterReadOnly(nameof(ShowsConfiguredOrder), typeof(bool), typeof(ListManagerWindow), new PropertyMetadata(false));
    public static readonly DependencyProperty ShowsConfiguredOrderProperty = ShowsConfiguredOrderPropertyKey.DependencyProperty;
    public bool ShowsConfiguredOrder => (bool)GetValue(ShowsConfiguredOrderProperty);

    internal static void OpenFromDeviceRow(ListBox list, MouseButtonEventArgs e, ListManagerMode mode)
    {
        if (e.ChangedButton != MouseButton.Left || Keyboard.Modifiers != ModifierKeys.None
            || e.OriginalSource is not DependencyObject origin || ListBoxReorderBehavior.IsInteractive(origin)
            || ItemsControl.ContainerFromElement(list, origin) is not ListBoxItem { DataContext: CycleDevice device }
            || list.DataContext is not AppViewModel app) return;

        e.Handled = true;
        app.ShowListManager(mode, device.Id);
    }

    private readonly AppViewModel _app;
    private readonly AudioDeviceService _audio;
    private readonly ListManagerMode _mode;
    private readonly CancellationTokenSource _lifetime;
    private readonly CancellationToken _token;
    private readonly INotifyCollectionChanged _source;
    private readonly Func<CancellationToken, Task<ListManagerDeviceInventory>> _readDevices;
    private readonly HashSet<AudioRoutine> _observedRoutines = [];
    private readonly HashSet<CycleDevice> _observedDevices = [];
    private readonly RelayCommand _reorder;
    private readonly ICommand _sourceReorder;
    private ListManagerDeviceInventory? _inventory;
    private string? _initialItemId;
    private DispatcherTimer? _routineDetailsTimer;
    private DispatcherOperation? _pendingProjection;
    private ListManagerRow[]? _sourceRows;
    private Dictionary<AudioRoutine, string[]>? _routineSearchSummaries;
    private ListManagerRow[] _displayed = [];
    private ListManagerDetail[] _details = [];
    private int _refreshRequested;
    private bool _reading;
    private bool _projecting;
    private bool _preserveFocusAfterReorder;
    private volatile bool _closed;
    private bool _checkingRoutine;
    private readonly Func<AudioRoutine, CancellationToken, Task<RoutineReadinessResult>> _checkRoutine;
    private (AudioRoutine Routine, string Name, bool Enabled, string Configuration, string Triggers)? _readinessState;
    private bool IsRoutineList => _mode == ListManagerMode.Routines;
    private bool IsOutput => _mode == ListManagerMode.Output;
    private IReadOnlyList<CycleDevice> Cycle => IsOutput ? _app.OutputCycleDevices : _app.InputCycleDevices;
    private IList SourceItems => IsRoutineList ? _app.Routines : IsOutput ? _app.OutputCycleDevices : _app.InputCycleDevices;
    private bool CanReorder => !_closed && !_token.IsCancellationRequested && _app.CanEditManagedList && ShowsConfiguredOrder;

    internal ListManagerWindow(AppViewModel app, AudioDeviceService audio, ListManagerMode mode, CancellationToken lifetime,
        string? initialDeviceId = null, Func<CancellationToken, Task<ListManagerDeviceInventory>>? readDevices = null,
        Func<AudioRoutine, CancellationToken, Task<RoutineReadinessResult>>? checkRoutine = null, bool needsAttention = false)
    {
        _app = app;
        _checkRoutine = checkRoutine ?? app.CheckRoutineDraftAsync;
        _audio = audio;
        _mode = mode;
        _initialItemId = mode == ListManagerMode.Routines
            ? !needsAttention && app.ShowSingleRoutineDetails ? app.SelectedRoutine?.Id : null
            : initialDeviceId;
        _readDevices = readDevices ?? (token => app.ReadListManagerDevicesAsync(IsOutput, token));
        _lifetime = CancellationTokenSource.CreateLinkedTokenSource(lifetime);
        _token = _lifetime.Token;
        _source = (INotifyCollectionChanged)SourceItems;
        _sourceReorder = IsRoutineList ? app.ReorderRoutinesCommand : IsOutput ? app.ReorderOutputCycleDevicesCommand : app.ReorderInputCycleDevicesCommand;
        _reorder = new RelayCommand(ExecuteReorder, request => CanReorder && _sourceReorder.CanExecute(request));
        LocalizationContext.SetService(this, _app.Localization);
        InitializeComponent();
        MainWindowInteractionHelper.AttachBackgroundFocusReset(this);
        PropertyChangedEventManager.AddHandler(_app.Localization, LanguageChanged, nameof(LocalizationService.Revision));

        LocalizedText heading = new(mode switch
        {
            ListManagerMode.Output => "Manage_Output",
            ListManagerMode.Input => "Manage_Input",
            _ => "Manage_Routines",
        });
        LocalizationContext.SetText(this, TitleProperty, heading);
        LocalizationContext.SetText(IntroText, TextBlock.TextProperty, new(IsRoutineList ? "Manage_RoutineIntro" : "Manage_DeviceIntro"));
        LocalizationContext.SetText(SearchBox, AutomationProperties.NameProperty, new(IsRoutineList ? "Manage_SearchRoutine" : "Manage_SearchDevice"));
        LocalizationContext.SetText(SearchBox, AutomationProperties.HelpTextProperty, new(IsRoutineList ? "Manage_RoutineHint" : "Manage_DeviceHint"));
        LocalizationContext.SetText(Rows, AutomationProperties.NameProperty, heading);
        LocalizedText[] filters = IsRoutineList
            ? [new("Manage_AllRoutines"), new("Manage_Enabled"), new("Manage_Disabled"), new("Manage_Attention")]
            : [new("Manage_SwitchOrder"), new("Manage_Connected"), new("Manage_Disconnected"), new("Manage_AvailableToAdd")];
        foreach (var filter in filters)
        {
            var option = new ComboBoxItem();
            LocalizationContext.SetText(option, ContentControl.ContentProperty, filter);
            FilterBox.Items.Add(option);
        }
        FilterBox.SelectedIndex = IsRoutineList && needsAttention ? ListManagerProjection.AttentionFilter : 0;
        SortBox.SelectedIndex = 0;
        LocalizationContext.SetService(MoreButton.ContextMenu, _app.Localization);
        LocalizationContext.SetService(MoveButton.ContextMenu, _app.Localization);
        ToggleRoutineItem.Visibility = ExportRoutineItem.Visibility = IsRoutineList ? Visibility.Visible : Visibility.Collapsed;
        WindowsDeviceSettingsItem.Visibility = IsRoutineList ? Visibility.Collapsed : Visibility.Visible;
        RunButton.Command = app.RunSelectedRoutineCommand;
        SaveButton.Command = IsRoutineList ? app.SaveRoutinesCommand : app.SaveSettingsCommand;
        LocalizationContext.SetText(SaveButton, ContentControl.ContentProperty, new(IsRoutineList ? "Manage_SaveRoutines" : "Manage_SaveSettings"));
        Interaction.GetBehaviors(Rows).OfType<ListBoxReorderBehavior>().Single().ReorderCommand = _reorder;
        _source.CollectionChanged += Source_CollectionChanged;
        _app.PropertyChanged += App_PropertyChanged;
        if (IsRoutineList) ObserveCurrentRoutines();
        else
        {
            ObserveCurrentDevices();
            _audio.DeviceStateChanged += RequestDeviceRefresh;
            _audio.DefaultRoleChanged += Audio_DefaultRoleChanged;
        }
        Closed += (_, _) => Detach();
        Loaded += (_, _) =>
        {
            if (!IsRoutineList) RequestDeviceRefresh();
            QueueProjection();
        };
    }

    private void SearchArea_SizeChanged(object sender, SizeChangedEventArgs e)
    {
        bool compact = e.NewSize.Width < 250;
        if (e.PreviousSize.Width > 0 && (e.PreviousSize.Width < 250) == compact) return;
        SearchLabel.Visibility = compact ? Visibility.Collapsed : Visibility.Visible;
        UpdateAddButton();
        LocalizationContext.SetText(SearchBox, TextBoxPlaceholderBehavior.TextProperty,
            new(compact ? "Ui_Search" : IsRoutineList ? "Manage_RoutineHint" : "Manage_DeviceHint"));
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        DialogWindowHelper.ApplyOwnerOrMainWindowTheme(this);
    }

    internal void Detach()
    {
        if (_closed) return;
        _closed = true;
        MoreButton.ContextMenu.IsOpen = false;
        _routineDetailsTimer?.Stop();
        PropertyChangedEventManager.RemoveHandler(_app.Localization, LanguageChanged, nameof(LocalizationService.Revision));
        _source.CollectionChanged -= Source_CollectionChanged;
        _app.PropertyChanged -= App_PropertyChanged;
        _app.RoutineHistoryChanged -= UpdateRoutineHistory;
        _audio.DeviceStateChanged -= RequestDeviceRefresh;
        _audio.DefaultRoleChanged -= Audio_DefaultRoleChanged;
        foreach (AudioRoutine routine in _observedRoutines) routine.PropertyChanged -= Routine_PropertyChanged;
        _observedRoutines.Clear();
        foreach (CycleDevice device in _observedDevices) device.PropertyChanged -= Device_PropertyChanged;
        _observedDevices.Clear();
        _pendingProjection?.Abort();
        _sourceRows = null;
        _routineSearchSummaries = null;
        _reorder.Dispose();
        _lifetime.Cancel();
        _lifetime.Dispose();
    }

    private void LanguageChanged(object? sender, PropertyChangedEventArgs e) => QueueProjection();

    private void Source_CollectionChanged(object? sender, NotifyCollectionChangedEventArgs e) => QueueProjection();

    private void App_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is nameof(AppViewModel.IsAutoSaveActive) or nameof(AppViewModel.IsSavingRoutines)
            or nameof(AppViewModel.IsRuntimeShutdownRequested)
            or nameof(AppViewModel.IsResettingSettings) or nameof(AppViewModel.AutomaticRoutinesPaused)
            or nameof(AppViewModel.OutputTabFeedbackText) or nameof(AppViewModel.InputTabFeedbackText)
            or nameof(AppViewModel.OutputDeviceSwitchFeedback) or nameof(AppViewModel.InputDeviceSwitchFeedback)
            or nameof(AppViewModel.RoutinesTabFeedbackText))
            QueueProjection();
    }

    private void ObserveCurrentRoutines()
    {
        foreach (AudioRoutine stale in _observedRoutines.Except(_app.Routines).ToArray())
        {
            stale.PropertyChanged -= Routine_PropertyChanged;
            _observedRoutines.Remove(stale);
        }
        foreach (AudioRoutine routine in _app.Routines)
            if (_observedRoutines.Add(routine)) routine.PropertyChanged += Routine_PropertyChanged;
    }

    private void Routine_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        // The main window raises these for every row on each relative-time tick.
        // Actual changes to the underlying run state still invalidate the projection.
        if (e.PropertyName is not (nameof(AudioRoutine.LastRunStatusText) or nameof(AudioRoutine.ListItemStatus)))
            QueueProjection();
    }

    private void TrackRoutineDetails(AudioRoutine? routine)
    {
        if (routine == null || routine.LastRunUtc == null && !routine.Triggers.Any(static t => t?.Kind == RoutineTriggerKind.Scheduled))
        {
            _routineDetailsTimer?.Stop();
            return;
        }
        // The full list can be opened from Diagnostics with the main tab's clock stopped.
        if (_routineDetailsTimer == null)
        {
            _routineDetailsTimer = new DispatcherTimer(DispatcherPriority.Background, Dispatcher)
            {
                Interval = TimeSpan.FromSeconds(AppConstants.Timing.RoutineLastRunRefreshIntervalSeconds),
            };
            _routineDetailsTimer.Tick += (_, _) =>
            {
                if (!_closed && Rows.SelectedItems.Count == 1 && Rows.SelectedItem is ListManagerRow { Item: AudioRoutine current })
                    ShowDetails(BuildRoutineDetails(current));
            };
        }
        if (!_routineDetailsTimer.IsEnabled) _routineDetailsTimer.Start();
    }

    private void ObserveCurrentDevices()
    {
        foreach (CycleDevice stale in _observedDevices.Except(Cycle).ToArray())
        {
            stale.PropertyChanged -= Device_PropertyChanged;
            _observedDevices.Remove(stale);
        }
        foreach (CycleDevice device in Cycle)
            if (_observedDevices.Add(device)) device.PropertyChanged += Device_PropertyChanged;
    }

    private void Device_PropertyChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (e.PropertyName is null or "" or nameof(CycleDevice.Id) or nameof(CycleDevice.StableId) or nameof(CycleDevice.MaxVolumePercent) or nameof(CycleDevice.StereoBalancePercent) or nameof(CycleDevice.Name) or nameof(CycleDevice.DisplayOrder))
        {
            QueueProjection();
        }
    }

    private void Audio_DefaultRoleChanged(DataFlow flow, Role role, string? endpointId)
    {
        if (flow == DataFlow.All || flow == (IsOutput ? DataFlow.Render : DataFlow.Capture)) RequestDeviceRefresh();
    }

    private void RequestDeviceRefresh()
    {
        if (_closed || _token.IsCancellationRequested || Dispatcher.HasShutdownStarted
            || Interlocked.Exchange(ref _refreshRequested, 1) != 0) return;
        _ = Dispatcher.InvokeAsync(StartDeviceRefresh, DispatcherPriority.Background);
    }

    private void StartDeviceRefresh()
    {
        Task refreshTask = RefreshDevicesAsync();
        _ = refreshTask.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
            TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
    }

    private async Task RefreshDevicesAsync()
    {
        if (_closed || _token.IsCancellationRequested || _reading) return;
        _reading = true;
        QueueProjection();
        try
        {
            while (!_closed && !_token.IsCancellationRequested && Interlocked.Exchange(ref _refreshRequested, 0) != 0)
            {
                try
                {
                    Task<ListManagerDeviceInventory> read = _readDevices(_token);
                    _ = read.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
                        TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
                    var inventory = await read.WaitAsync(_token);
                    if (!_closed && !_token.IsCancellationRequested) _inventory = inventory;
                }
                catch (OperationCanceledException) when (_token.IsCancellationRequested) { return; }
                catch (Exception ex)
                {
                    if (_closed || _token.IsCancellationRequested) return;
                    _inventory = null;
                    _app.ReportListManagerFailure(ex);
                }
            }
        }
        finally
        {
            _reading = false;
            QueueProjection();
        }
    }

    private void QueueProjection()
    {
        if (_closed || _token.IsCancellationRequested || !IsLoaded) return;
        _sourceRows = null;
        if (_pendingProjection?.Status == DispatcherOperationStatus.Pending) return;
        _pendingProjection = Dispatcher.InvokeAsync(ProjectRows, DispatcherPriority.Background);
    }

    private void ProjectRows()
    {
        if (_closed || _token.IsCancellationRequested) return;
        _routineSearchSummaries = null;
        if (IsRoutineList) ObserveCurrentRoutines();
        else ObserveCurrentDevices();
        _sourceRows = IsRoutineList
            ? [.. _app.Routines.Select(ListManagerProjection.BuildRoutineRow)]
            : ListManagerProjection.BuildDeviceRows(Cycle, _inventory, includeOutputPolicy: IsOutput);
        ApplyView(_sourceRows);
    }

    private void RefreshView()
    {
        if (!IsLoaded || _closed || _token.IsCancellationRequested) return;
        // A keystroke can arrive before a queued change to the draft or device inventory.
        if (_sourceRows != null) ApplyView(_sourceRows);
        else
        {
            _pendingProjection?.Abort();
            ProjectRows();
        }
    }

    private void ApplyView(ListManagerRow[] all)
    {
        // The view can change without replacing any rows. Keep their spoken positions in sync.
        bool hasSearch = !string.IsNullOrWhiteSpace(SearchBox.Text);
        SetValue(ShowsConfiguredOrderPropertyKey, !hasSearch && SortBox.SelectedIndex == 0 && FilterBox.SelectedIndex == 0);
        // Formatted summaries belong to this projection only. Reuse them while refining a query.
        if (IsRoutineList && hasSearch) _routineSearchSummaries ??= [];
        else _routineSearchSummaries = null;
        ListManagerRow[] visible = ListManagerProjection.GetVisibleRows(all, _mode, SearchBox.Text, FilterBox.SelectedIndex, SortBox.SelectedIndex,
            _routineSearchSummaries);
        if (!_displayed.SequenceEqual(visible))
        {
            // The projection runs after input. A user may already have tabbed away or pressed Ctrl+F.
            bool restoreFocus = _preserveFocusAfterReorder &&
                (Rows.IsKeyboardFocusWithin || MoveButton.IsKeyboardFocusWithin || MoveButton.ContextMenu.IsKeyboardFocusWithin);
            _preserveFocusAfterReorder = false;
            bool focusOnSelection = Rows.IsKeyboardFocusWithin || RemoveButton.IsKeyboardFocused;
            HashSet<string> selected = new(Rows.SelectedItems.OfType<ListManagerRow>().Select(static row => row.Id), StringComparer.OrdinalIgnoreCase);
            ListManagerRow? firstRestored = null;
            _projecting = true;
            try
            {
                _displayed = visible;
                Rows.ItemsSource = visible;
                foreach (ListManagerRow row in visible)
                {
                    if (selected.Contains(row.Id))
                    {
                        Rows.SelectedItems.Add(row);
                        firstRestored ??= row;
                    }
                }
            }
            finally { _projecting = false; }

            if (focusOnSelection && selected.Count > 0 && firstRestored == null)
            {
                // Leave the next row unselected so a repeated Delete cannot remove it.
                if (visible.Length == 0) SearchBox.Focus();
                else Rows.Focus();
            }
            else if (restoreFocus && firstRestored != null)
            {
                Rows.ScrollIntoView(firstRestored);
                Rows.UpdateLayout();
                if (Rows.ItemContainerGenerator.ContainerFromItem(firstRestored) is ListBoxItem container)
                {
                    _ = container.Focus();
                }
            }
        }
        else
        {
            _preserveFocusAfterReorder = false;
        }
        if (_initialItemId is { } initialItemId)
        {
            _initialItemId = null;
            if (visible.FirstOrDefault(row => row.Position != null && string.Equals(row.Id, initialItemId, StringComparison.OrdinalIgnoreCase)) is { } selected)
            {
                Rows.SelectedItem = selected;
                Rows.ScrollIntoView(selected);
            }
        }

        bool availableToAdd = !IsRoutineList && FilterBox.SelectedIndex == 3;
        int total = IsRoutineList ? all.Length : all.Count(row => (row.Position == null) == availableToAdd);
        string itemLabel = IsRoutineList ? (total == 1 ? "Manage_OneRoutine" : "Manage_ManyRoutines") : (total == 1 ? "Manage_OneDevice" : "Manage_ManyDevices");
        CountText.Text = _app.Localization.FormatKey("Manage_ItemCount", visible.Length, total, _app.Localization[itemLabel]);
        if (!IsRoutineList && _inventory == null)
            CountText.Text += _reading ? _app.Localization["Manage_CheckingDeviceStatus"] : _app.Localization["Manage_DeviceStatusUnavailable"];
        else if (!IsRoutineList && _inventory is { IsComplete: false })
            CountText.Text += _app.Localization["Manage_SomeDeviceStatusIsUnavailable"];
        RefreshStatusButton.Visibility = !IsRoutineList && !_reading && _inventory is not { IsComplete: true } ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Visibility = visible.Length == 0 ? Visibility.Visible : Visibility.Collapsed;
        EmptyText.Text = !IsRoutineList && _inventory == null && FilterBox.SelectedIndex > 0
            ? (_reading ? _app.Localization["Manage_CheckingForDevices"] : _app.Localization["Manage_DeviceStatusIsUnavailableSwitchBackTo"])
            : !IsRoutineList && _inventory is { IsComplete: false } && FilterBox.SelectedIndex > 0
            ? _app.Localization["Manage_SomeDevicesCouldNotBeCheckedRefresh"]
            : total == 0 ? (IsRoutineList ? _app.Localization["Ui_NoRoutinesYetClickAddToCreateOne"]
                : availableToAdd ? _app.Localization["Manage_NoDevicesAvailableToAdd"]
                : _app.Localization["Manage_NoDevicesInTheSwitchOrderChoose"])
            : IsRoutineList && FilterBox.SelectedIndex == ListManagerProjection.AttentionFilter && string.IsNullOrWhiteSpace(SearchBox.Text)
            ? _app.Localization["ListNav_NoAttention"]
            : _app.Localization["Manage_NoMatchesTryADifferentSearchOr"];
        UpdateSelection();
    }

    private void UpdateSelection()
    {
        if (_projecting || !IsLoaded || _closed) return;
        ListManagerRow[] selected = [.. Rows.SelectedItems.OfType<ListManagerRow>()];
        ListManagerRow? row = selected.Length == 1 ? selected[0] : null;
        AudioRoutine? routine = row?.Item as AudioRoutine;
        bool editable = !_token.IsCancellationRequested && _app.CanEditManagedList;
        AddButton.IsEnabled = editable && (IsRoutineList || (!_reading && (FilterBox.SelectedIndex != 3
            || (_inventory is { IsComplete: true } && selected.Length > 0 && selected.All(static item => item is { Position: null, Connected: true })))));
        UpdateAddButton();
        RemoveButton.IsEnabled = editable && selected.Length != 0 && selected.All(item => item.Position != null);
        int first = selected.Min(item => item.Position) ?? 0;
        int last = selected.Max(item => item.Position) ?? 0;
        bool canMove = CanReorder && first > 0;
        bool contiguous = last - first + 1 == selected.Length;
        MoveUpMenuItem.IsEnabled = canMove && contiguous && first > 1;
        MoveDownMenuItem.IsEnabled = canMove && contiguous && last < SourceItems.Count;
        MoveTopMenuItem.IsEnabled = canMove && last > selected.Length;
        MoveBottomMenuItem.IsEnabled = canMove && first <= SourceItems.Count - selected.Length;
        MoveButton.IsEnabled = MoveTopMenuItem.IsEnabled || MoveBottomMenuItem.IsEnabled;
        MoveButtonHelpBehavior.Text = _app.Localization[CanReorder ? "Ui_MoveSelectedEntries" : "Manage_MoveRequiresDefaultOrder"];
        RemoveButton.Visibility = MoveButton.Visibility = !IsRoutineList && FilterBox.SelectedIndex == 3 ? Visibility.Collapsed : Visibility.Visible;
        RoutineActions.Visibility = routine != null ? Visibility.Visible : Visibility.Collapsed;
        RoutineHistory.Visibility = RoutineActions.Visibility;
        if (RoutineHistory.IsExpanded) UpdateRoutineHistory();
        DeviceActions.Visibility = !IsRoutineList && row != null ? Visibility.Visible : Visibility.Collapsed;
        LocalizedText? switchFeedback = IsRoutineList ? null : IsOutput ? _app.OutputDeviceSwitchFeedback : _app.InputDeviceSwitchFeedback;
        DeviceSwitchFeedbackText.Text = switchFeedback == null ? string.Empty : _app.Localization.Format(switchFeedback);
        DeviceSwitchFeedbackText.Visibility = switchFeedback == null ? Visibility.Collapsed : Visibility.Visible;
        CycleDevice? resolvedDevice = ResolveActionDevice();
        TestButton.IsEnabled = SetDefaultButton.IsEnabled = resolvedDevice != null;
        bool canEditVolumeCap = IsOutput && editable && row is { Position: not null, Item: CycleDevice capDevice } && _app.OutputCycleDevices.Contains(capDevice);
        VolumeCapItem.Visibility = IsOutput && row?.Position != null ? Visibility.Visible : Visibility.Collapsed;
        VolumeCapItem.IsEnabled = canEditVolumeCap;
        CycleDevice? windowsSettingsTarget = resolvedDevice ?? (row?.Item as CycleDevice);
        WindowsDeviceSettingsItem.IsEnabled = windowsSettingsTarget != null && _app.OpenWindowsDeviceSettingsCommand.CanExecute(windowsSettingsTarget);
        RunButton.CommandParameter = routine;
        RunButton.IsEnabled = routine != null && _app.CanRunRoutineManually(routine);
        CheckButton.IsEnabled = editable && routine != null && !_checkingRoutine;
        if (_readinessState.HasValue && (routine == null || _readinessState.Value != CaptureReadinessState(routine)))
        {
            ReadinessText.Visibility = Visibility.Collapsed;
            _readinessState = null;
        }
        EditButton.IsEnabled = editable && routine != null;
        MoreButton.Visibility = row != null ? Visibility.Visible : Visibility.Collapsed;
        MoreButton.IsEnabled = IsRoutineList ? editable && routine != null : canEditVolumeCap || WindowsDeviceSettingsItem.IsEnabled;
        if (!MoreButton.IsEnabled) MoreButton.ContextMenu.IsOpen = false;
        MoreButtonHelp.Text = _app.Localization[IsRoutineList ? "Manage_MoreRoutineActions" : "Manage_MoreDeviceActions"];
        AutomationProperties.SetName(MoreButton, MoreButtonHelp.Text);
        if (routine != null)
        {
            ToggleRoutineItem.Header = _app.Localization[routine.Enabled ? "Manage_Disable" : "Ui_Enable"];
            ToggleRoutineItem.SetResourceReference(MenuItem.IconProperty, routine.Enabled ? "AppMenuPauseIcon" : "AppMenuEnableIcon");
        }
        DetailTitle.Text = row?.Name ?? (selected.Length == 0 ? _app.Localization["Manage_SelectAnItem"] : _app.Localization.FormatKey("Manage_SelectionCount", selected.Length));
        DetailStatus.Text = !IsRoutineList && row != null ? row.FormatStatus(_app.Localization) : string.Empty;
        DetailStatus.Visibility = !IsRoutineList && row != null && row.Connected != true ? Visibility.Visible : Visibility.Collapsed;
        ListManagerDetail[] details = row == null ? [] : routine == null ? BuildDeviceDetails(row) : BuildRoutineDetails(routine);
        if (IsRoutineList) TrackRoutineDetails(routine);
        ShowDetails(details);
        FooterText.Text = (IsRoutineList ? _app.RoutinesTabFeedbackPresentation
            : IsOutput ? _app.OutputTabFeedbackPresentation : _app.InputTabFeedbackPresentation)(_app.Localization);
    }

    private void ShowDetails(ListManagerDetail[] details)
    {
        if (!_details.SequenceEqual(details)) Details.ItemsSource = _details = details;
    }

    private ListManagerDetail[] BuildDeviceDetails(ListManagerRow row)
    {
        List<ListManagerDetail> details;
        if (row.DuplicateOfPosition is int position)
        {
            details = [new(_app.Localization["Manage_MatchingEntry"], _app.Localization.FormatKey("Manage_MatchingPosition", position))];
        }
        else
        {
            string defaults = _inventory == null || row.Connected == null ? _app.Localization["Manage_StatusUnavailable"] : string.IsNullOrEmpty(row.DefaultRoles)
                ? _app.Localization["Manage_NoConfirmedDefaultRole"] : ListManagerRow.FormatRoles(row.DefaultRoles, _app.Localization);
            if (_inventory?.UnreadableRoles is { Count: > 0 } unreadable) defaults += Environment.NewLine + _app.Localization.FormatKey("Manage_UnreadableRoles", ListManagerRow.FormatRoles(string.Join(", ", unreadable), _app.Localization));
            details = [new(_app.Localization["Manage_WindowsDefaultRoles"], defaults)];
        }

        if (IsOutput && row.Position != null && row.Item is CycleDevice outputDevice)
        {
            if (Services.Audio.OutputVolumeCapPolicy.NormalizeCap(outputDevice.MaxVolumePercent) is decimal cap)
            {
                string capText = _app.Localization.FormatKey("Device_VolumeCapBadge", VolumePercent.Format(cap));
                details.Add(new(_app.Localization["Manage_VolumeCap"], capText));
            }
            if (Services.Audio.OutputStereoBalancePolicy.NormalizeBalance(outputDevice.StereoBalancePercent) is int balance)
            {
                string balanceText = _app.Localization.FormatKey(balance < 0 ? "Device_StereoBalanceLeftBadge" : "Device_StereoBalanceRightBadge", Math.Abs(balance));
                details.Add(new(_app.Localization["Manage_StereoBalance"], balanceText));
            }
        }
        return [.. details];
    }

    private void RoutineHistory_Expanded(object sender, RoutedEventArgs e)
    {
        if (_closed) return;
        _app.RoutineHistoryChanged += UpdateRoutineHistory;
        UpdateRoutineHistory();
    }

    private void RoutineHistory_Collapsed(object sender, RoutedEventArgs e)
    {
        _app.RoutineHistoryChanged -= UpdateRoutineHistory;
        RoutineHistoryText.Clear();
    }

    private void UpdateRoutineHistory(string? id = null)
    {
        if (_closed || Rows.SelectedItems.Count != 1 || Rows.SelectedItem is not ListManagerRow { Item: AudioRoutine routine }) return;
        if (id != null && !string.Equals(id, routine.Id, StringComparison.OrdinalIgnoreCase)) return;
        RoutineHistoryText.Text = _app.GetRoutineHistory(routine.Id)(_app.Localization);
    }

    private ListManagerDetail[] BuildRoutineDetails(AudioRoutine routine)
    {
        List<ListManagerDetail> details = [];
        var text = _app.Localization;
        void AddSchedule(string label, Func<LocalizationService, string> presentation)
        {
            string value = presentation(text);
            if (!string.IsNullOrWhiteSpace(value))
                details.Add(new(text[label], value, presentation(text.Speech)));
        }

        if (routine.Triggers.Count != 0 || !string.IsNullOrWhiteSpace(routine.Hotkey) || routine.HasTrayMenuTrigger)
            AddSchedule("Ui_Triggers", routine.TriggerDetailsPresentation);
        if (routine.HasConditions) AddSchedule("Manage_Requirements", routine.ConditionsPresentation);
        AddSchedule("Ui_Schedule", RoutineScheduleCalculator.PreviewPresentation(routine, DateTime.UtcNow, _app.AutomaticRoutinesPaused));
        if (routine.LastRunUtc != null || routine.HasLastRunStatus)
        {
            string result = routine.LastRunPresentation(_app.Localization);
            string label = text["Manage_LastRunThisSession"];
            if (routine.LastRunUtc is { } timestamp)
            {
                var local = timestamp.ToLocalTime();
                details.Add(new(label, $"{text.FormatClockText(local.ToString("g"))}\n{result}",
                    $"{text.Speech.FormatLocalTimestamp(local.DateTime)}\n{result}"));
            }
            else details.Add(new(label, result));
        }
        if (routine.HasConflict) details.Add(new(_app.Localization["Manage_Conflict"], AppMessages.Translate(routine.ConflictSummary, _app.Localization)));
        if (routine.HasHotkeyWarning) details.Add(new(_app.Localization["Manage_Shortcut"], AppMessages.Translate(routine.HotkeyWarningSummary, _app.Localization)));
        if (routine.HasRoutineDetailsOptions) details.Add(new(_app.Localization["Ui_Options"], routine.OptionsPresentation(_app.Localization)));
        if (routine.RouteToApplication) details.Add(new(_app.Localization["Routine_TargetApplicationDetails"], routine.TargetAppDisplayPresentation(_app.Localization)));
        details.Insert(0, new(details.Count == 0 ? string.Empty : _app.Localization["Ui_Actions"], routine.TargetPresentation(_app.Localization)));
        return [.. details];
    }

    private void SearchBox_TextChanged(object sender, TextChangedEventArgs e)
    {
        RefreshView();
    }

    private void View_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        RefreshView();
    }
    private void Rows_SelectionChanged(object sender, SelectionChangedEventArgs e)
    {
        if (_projecting || _closed) return;
        MoreButton.ContextMenu.IsOpen = false;
        DetailViewport.ScrollToTop();
        UpdateSelection();
    }

    private void FocusSearch_Executed(object sender, ExecutedRoutedEventArgs e)
    {
        _ = SearchBox.Focus();
        SearchBox.SelectAll();
    }

    private void SaveList_CanExecute(object sender, CanExecuteRoutedEventArgs e)
    {
        e.CanExecute = SaveButton.Command?.CanExecute(null) == true;
        e.Handled = true;
    }

    private void SaveList_Executed(object sender, ExecutedRoutedEventArgs e)
    {
        if (SaveButton.Command?.CanExecute(null) == true)
        {
            SaveButton.Command.Execute(null);
        }
        e.Handled = true;
    }

    private void OpenHelp_Executed(object sender, ExecutedRoutedEventArgs e)
    {
        e.Handled = true;
        _ = AppHelp.TryOpen(Logger.Instance, nameof(ListManagerWindow), IsRoutineList ? AppHelpTopic.Routines : AppHelpTopic.AudioDevices);
    }

    private void RefreshStatus_CanExecute(object sender, CanExecuteRoutedEventArgs e) => e.CanExecute = !IsRoutineList && !_closed;
    private void RefreshStatus_Executed(object sender, ExecutedRoutedEventArgs e) => RequestDeviceRefresh();

    private void SearchBox_PreviewKeyDown(object sender, KeyEventArgs e)
        => SearchListNavigation.HandleKey(SearchBox, Rows, e);

    private void Rows_PreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key == Key.System && Keyboard.Modifiers == ModifierKeys.Alt)
        {
            if (e.SystemKey == Key.Up && MoveUpMenuItem.IsEnabled)
            {
                MoveUp_Click(sender, e);
                e.Handled = true;
            }
            else if (e.SystemKey == Key.Down && MoveDownMenuItem.IsEnabled)
            {
                MoveDown_Click(sender, e);
                e.Handled = true;
            }

            return;
        }

        if (((e.Key == Key.Delete && Keyboard.Modifiers == ModifierKeys.None)
            || (e.Key == Key.W && Keyboard.Modifiers == ModifierKeys.Control))
            && RemoveButton.IsEnabled)
        {
            Remove_Click(sender, e);
            e.Handled = true;
            return;
        }

        if (e.Key != Key.Enter) return;
        if (IsRoutineList && Rows.SelectedItems.Count == 1) Edit_Click(sender, e);
        else if (!IsRoutineList && FilterBox.SelectedIndex == 3 && AddButton.IsEnabled) Add_Click(sender, e);
        else return;
        e.Handled = true;
    }

    private void Rows_MouseDoubleClick(object sender, MouseButtonEventArgs e)
    {
        if (e.ChangedButton != MouseButton.Left || e.OriginalSource is not DependencyObject origin
            || ItemsControl.ContainerFromElement(Rows, origin) is not ListBoxItem || Rows.SelectedItems.Count != 1) return;
        if (IsRoutineList) Edit_Click(sender, e);
        else if (FilterBox.SelectedIndex == 3 && AddButton.IsEnabled) Add_Click(sender, e);
    }

    private void UpdateAddButton()
    {
        string label = _app.Localization[IsRoutineList ? "Ui_Add" : FilterBox.SelectedIndex == 3 ? "Manage_AddSelected" : "Manage_AddDevices"];
        bool compact = !IsRoutineList && FilterBox.SelectedIndex != 3 && SearchLabel.Visibility == Visibility.Collapsed;
        AddButton.Content = compact ? _app.Localization["Ui_Add"] + "…" : label;
        AutomationProperties.SetName(AddButton, label.Replace("_", string.Empty, StringComparison.Ordinal));
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        if (!_app.CanEditManagedList || _token.IsCancellationRequested) return;
        if (IsRoutineList) _app.AddRoutine(this);
        else if (FilterBox.SelectedIndex != 3)
        {
            FilterBox.SelectedIndex = 3;
            _ = SearchBox.Focus();
        }
        else if (!_reading && Volatile.Read(ref _refreshRequested) == 0 && _inventory is { IsComplete: true })
        {
            ListManagerRow[] candidates = [.. Rows.SelectedItems.OfType<ListManagerRow>().Where(static row => row is { Position: null, Connected: true })];
            if (candidates.Length == 0) return;

            int addedCount = 0;
            foreach (ListManagerRow candidate in candidates)
            {
                if (_inventory.Active.FirstOrDefault(device => string.Equals(device.Id, candidate.Id, StringComparison.OrdinalIgnoreCase)) is { } device
                    && _app.AddCycleDevice(device, IsOutput))
                {
                    addedCount++;
                }
            }

            if (addedCount == 0) return;
            ListManagerRow[] remaining = ListManagerProjection.BuildDeviceRows(Cycle, _inventory, includeOutputPolicy: IsOutput);
            if (!remaining.Any(static row => row.Position == null))
            {
                FilterBox.SelectedIndex = 0;
            }
            else
            {
                if (!string.IsNullOrEmpty(SearchBox.Text)
                    && ListManagerProjection.GetVisibleRows(remaining, _mode, SearchBox.Text, FilterBox.SelectedIndex, SortBox.SelectedIndex).Length == 0)
                {
                    SearchBox.Clear();
                }

                ProjectRows();
            }
        }
    }

    private async void ExportRoutine_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || !_app.CanEditManagedList || _token.IsCancellationRequested || Rows.SelectedItems.Count != 1 ||
            Rows.SelectedItem is not ListManagerRow { Item: AudioRoutine routine } || !_app.Routines.Contains(routine)) return;
        await _app.OpenPresetAsync(this, "ExportRoutine", routine: routine);
    }

    private void Edit_Click(object sender, RoutedEventArgs e)
    {
        if (!_app.CanEditManagedList || _token.IsCancellationRequested || Rows.SelectedItems.Count != 1
            || Rows.SelectedItem is not ListManagerRow { Item: AudioRoutine routine }) return;
        _app.EditRoutine(routine, this);
    }

    private CycleDevice? ResolveActionDevice()
    {
        if (_closed || _token.IsCancellationRequested || !_app.CanEditManagedList || IsRoutineList || _reading
            || Volatile.Read(ref _refreshRequested) != 0 || Rows.SelectedItems.Count != 1
            || Rows.SelectedItem is not ListManagerRow { Connected: true, DuplicateOfPosition: null, ResolvedDeviceId: { } id }
            || _inventory?.Active.FirstOrDefault(device => string.Equals(device.Id, id, StringComparison.OrdinalIgnoreCase)) is not { } target) return null;
        return target.Clone();
    }

    private void Test_Click(object sender, RoutedEventArgs e)
    {
        if (ResolveActionDevice() is not { } target) return;
        var command = IsOutput ? _app.AudioTesting.TestOutputCommand : _app.AudioTesting.TestInputCommand;
        if (!command.CanExecute(target)) return;
        _app.SelectedSettingsTabIndex = IsOutput ? 0 : 1;
        Close();
        command.Execute(target);
    }

    private void SetDefault_Click(object sender, RoutedEventArgs e)
    {
        if (ResolveActionDevice() is not { } target) return;
        ICommand command = IsOutput ? _app.SetDefaultOutputDeviceCommand : _app.SetDefaultInputDeviceCommand;
        if (command.CanExecute(target)) command.Execute(target);
    }

    private async void VolumeCap_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || _token.IsCancellationRequested || !_app.CanEditManagedList || !IsOutput || Rows.SelectedItems.Count != 1
            || Rows.SelectedItem is not ListManagerRow { Position: not null, Item: CycleDevice device } || !_app.OutputCycleDevices.Contains(device)) return;
        try
        {
            if (await _app.EditOutputDeviceVolumeCapAsync(device, this) && !_closed) ProjectRows();
        }
        catch (Exception ex)
        {
            _app.ReportListManagerFailure(ex, "edit-output-volume");
        }
    }

    private void OpenWindowsDeviceSettings_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || _token.IsCancellationRequested || IsRoutineList) return;
        CycleDevice? target = ResolveActionDevice() ?? (Rows.SelectedItems.Count == 1 && Rows.SelectedItem is ListManagerRow row ? row.Item as CycleDevice : null);
        if (target != null && _app.OpenWindowsDeviceSettingsCommand.CanExecute(target))
        {
            _app.OpenWindowsDeviceSettingsCommand.Execute(target);
        }
    }

    private static (AudioRoutine, string, bool, string, string) CaptureReadinessState(AudioRoutine routine) =>
        (routine, routine.Name, routine.Enabled, AppRoutineStatefulCoordinator.CreateRoutineConfigurationFingerprint(routine), routine.TriggerFingerprint);

    private async void Check_Click(object sender, RoutedEventArgs e)
    {
        if (_closed || _token.IsCancellationRequested || !_app.CanEditManagedList || _checkingRoutine || Rows.SelectedItems.Count != 1
            || Rows.SelectedItem is not ListManagerRow { Item: AudioRoutine routine } || !_app.Routines.Contains(routine)) return;
        var state = CaptureReadinessState(routine);
        _readinessState = state;
        _checkingRoutine = true;
        UpdateSelection();
        try
        {
            Task<RoutineReadinessResult> read = _checkRoutine(routine.Clone(), _token);
            _ = read.ContinueWith(static task => _ = task.Exception, CancellationToken.None,
                TaskContinuationOptions.OnlyOnFaulted | TaskContinuationOptions.ExecuteSynchronously, TaskScheduler.Default);
            RoutineReadinessResult result = await read.WaitAsync(_token);
            if (_closed || _token.IsCancellationRequested || _readinessState != state || Rows.SelectedItems.Count != 1
                || Rows.SelectedItem is not ListManagerRow { Item: AudioRoutine current }
                || state != CaptureReadinessState(current)) return;
            LocalizationContext.SetPresentation(ReadinessText, TextBlock.TextProperty, localization =>
                result.FormatForUi(localization) + Environment.NewLine + localization.FormatKey("Routine_ReadinessChecked", result.CheckedUtc.ToLocalTime()));
            ReadinessText.SetResourceReference(TextBlock.ForegroundProperty, result.Ready ? "DialogSuccessBrush" : "DialogWarningBrush");
            ReadinessText.Visibility = Visibility.Visible;
        }
        catch (OperationCanceledException) when (_token.IsCancellationRequested) { }
        catch (Exception ex)
        {
            _app.ReportListManagerFailure(ex, "routine-check");
            if (!_closed && _readinessState == state && Rows.SelectedItems.Count == 1
                && Rows.SelectedItem is ListManagerRow { Item: AudioRoutine current } && state == CaptureReadinessState(current))
            {
                LocalizationContext.SetText(ReadinessText, TextBlock.TextProperty, new("Routine_ReadinessUnavailable"));
                ReadinessText.SetResourceReference(TextBlock.ForegroundProperty, "DialogWarningBrush");
                ReadinessText.Visibility = Visibility.Visible;
            }
        }
        finally
        {
            _checkingRoutine = false;
            if (!_closed)
            {
                UpdateSelection();
                if (ReadinessText.Visibility == Visibility.Visible) DetailViewport.ScrollToTop();
            }
        }
    }

    private void SetEnabled_Click(object sender, RoutedEventArgs e)
    {
        if (!_app.CanEditManagedList || _token.IsCancellationRequested || Rows.SelectedItems.Count != 1
            || Rows.SelectedItem is not ListManagerRow { Item: AudioRoutine routine } || !_app.Routines.Contains(routine)) return;
        routine.Enabled = !routine.Enabled;
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (!_app.CanEditManagedList || _token.IsCancellationRequested) return;
        object[] selected = [.. Rows.SelectedItems.OfType<ListManagerRow>().Where(row => row.Position != null)
            .Select(row => row.Item).Where(SourceItems.Contains)];
        if (selected.Length == 0) return;
        if (IsRoutineList)
        {
            _app.SelectedRoutines.Clear();
            _app.SelectedRoutineIndex = _app.Routines.IndexOf((AudioRoutine)selected[0]);
            foreach (var routine in selected.Cast<AudioRoutine>())
                if (!_app.SelectedRoutines.Contains(routine)) _app.SelectedRoutines.Add(routine);
            _app.RemoveSelectedRoutine();
        }
        else
        {
            var selection = IsOutput ? _app.SelectedOutputCycleDevices : _app.SelectedInputCycleDevices;
            selection.Clear();
            var first = (CycleDevice)selected[0];
            if (IsOutput) _app.SelectedOutputCycleIndex = _app.OutputCycleDevices.IndexOf(first);
            else _app.SelectedInputCycleIndex = _app.InputCycleDevices.IndexOf(first);
            foreach (var device in selected.Cast<CycleDevice>())
                if (!selection.Contains(device)) selection.Add(device);
            (IsOutput ? _app.RemoveOutputCycleDeviceCommand : _app.RemoveInputCycleDeviceCommand).Execute(null);
        }
    }

    private void OpenActionsMenu_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { IsEnabled: true, ContextMenu: { } menu } button) return;
        menu.PlacementTarget = button;
        menu.IsOpen = true;
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e)
    {
        if (MoveUpMenuItem.IsEnabled && Rows.SelectedItems.OfType<ListManagerRow>().Min(row => row.Position) is int first)
            MoveSelection(first - 2);
    }

    private void MoveDown_Click(object sender, RoutedEventArgs e)
    {
        if (MoveDownMenuItem.IsEnabled && Rows.SelectedItems.OfType<ListManagerRow>().Max(row => row.Position) is int last)
            MoveSelection(last + 1);
    }

    private void MoveTop_Click(object sender, RoutedEventArgs e) => MoveSelection(0);
    private void MoveBottom_Click(object sender, RoutedEventArgs e) => MoveSelection(SourceItems.Count);

    private void MoveSelection(int destination)
    {
        if (!CanReorder) return;
        ExecuteReorder(new ListReorderRequest([.. Rows.SelectedItems.Cast<object>()], destination));
    }

    private void ExecuteReorder(object? parameter)
    {
        if (!CanReorder || parameter is not ListReorderRequest request || !_sourceReorder.CanExecute(request)) return;
        if (!_displayed.Select(row => row.Item).SequenceEqual(SourceItems.Cast<object>(), ReferenceEqualityComparer.Instance)) return;
        _preserveFocusAfterReorder = true;
        _sourceReorder.Execute(new ListReorderRequest([.. request.Items.Cast<ListManagerRow>().Select(row => row.Item)], request.InsertionIndex));
    }
}
