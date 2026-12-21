using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using AudioPilot.Services.Browser;

namespace AudioPilot.Controls;

public partial class RoutineTriggerEditorPanel : UserControl
{
    private static void DisplayLevel(AudioLevelMeter meter, TextBlock label, int? db)
    {
        label.Text = db.HasValue ? $"{db} dBFS" : "– dBFS";
        meter.Level = db.HasValue ? Math.Clamp((db.Value + 60) * 100d / 60, 0, 100) : 0;
    }

    public static readonly DependencyProperty ShowActionButtonsProperty = DependencyProperty.Register(
        nameof(ShowActionButtons),
        typeof(bool),
        typeof(RoutineTriggerEditorPanel),
        new PropertyMetadata(true));

    public static readonly RoutedEvent ConfirmRequestedEvent = EventManager.RegisterRoutedEvent(
        nameof(ConfirmRequested), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(RoutineTriggerEditorPanel));

    public static readonly RoutedEvent CancelRequestedEvent = EventManager.RegisterRoutedEvent(
        nameof(CancelRequested), RoutingStrategy.Bubble, typeof(RoutedEventHandler), typeof(RoutineTriggerEditorPanel));

    public static readonly RoutedEvent BrowseApplicationRequestedEvent = EventManager.RegisterRoutedEvent(
        nameof(BrowseApplicationRequested), RoutingStrategy.Bubble, typeof(EventHandler<AppTargetPickerActionEventArgs>), typeof(RoutineTriggerEditorPanel));

    public static readonly RoutedEvent RunningApplicationRequestedEvent = EventManager.RegisterRoutedEvent(
        nameof(RunningApplicationRequested), RoutingStrategy.Bubble, typeof(EventHandler<AppTargetPickerActionEventArgs>), typeof(RoutineTriggerEditorPanel));

    public static readonly RoutedEvent PackagedApplicationRequestedEvent = EventManager.RegisterRoutedEvent(
        nameof(PackagedApplicationRequested), RoutingStrategy.Bubble, typeof(EventHandler<AppTargetPickerActionEventArgs>), typeof(RoutineTriggerEditorPanel));

    public RoutineTriggerEditorPanel()
    {
        InitializeComponent();
        PreviewKeyDown += OnPanelPreviewKeyDown;
        SignalPanel.IsVisibleChanged += (_, _) => UpdatePreviewVisibility();
        SignalPanel.DataContextChanged += (_, _) => UpdatePreviewVisibility();
        SpeechPanel.IsVisibleChanged += (_, _) => UpdateSpeechVisibility();
        SpeechPanel.DataContextChanged += (_, _) => UpdateSpeechVisibility();
        Loaded += (_, _) =>
        {
            UpdatePreviewVisibility();
            UpdateSpeechVisibility();
        };
        Unloaded += (_, _) =>
        {
            StopPreview();
            DetachSpeechPreview();
        };
    }

    private void OnPanelPreviewKeyDown(object sender, KeyEventArgs e)
    {
        if (!ShowActionButtons)
        {
            return;
        }

        if (e.Key == Key.Escape)
        {
            if (FindAncestorComboBox(e.OriginalSource as DependencyObject) is { IsDropDownOpen: true })
            {
                return;
            }

            e.Handled = true;
            RaiseEvent(new RoutedEventArgs(CancelRequestedEvent, this));
            return;
        }

        if (e.Key == Key.Enter)
        {
            if (e.OriginalSource is Button || FindAncestorComboBox(e.OriginalSource as DependencyObject) is { IsDropDownOpen: true })
            {
                return;
            }

            e.Handled = true;
            RaiseEvent(new RoutedEventArgs(ConfirmRequestedEvent, this));
        }
    }

    private static ComboBox? FindAncestorComboBox(DependencyObject? source)
    {
        DependencyObject? current = source;
        while (current != null)
        {
            if (current is ComboBox comboBox)
            {
                return comboBox;
            }

            if (current is ComboBoxItem comboBoxItem
                && ItemsControl.ItemsControlFromItemContainer(comboBoxItem) is ComboBox parentComboBox)
            {
                return parentComboBox;
            }

            current = current is Visual or System.Windows.Media.Media3D.Visual3D
                ? VisualTreeHelper.GetParent(current) ?? LogicalTreeHelper.GetParent(current)
                : LogicalTreeHelper.GetParent(current);
        }

        return null;
    }

    public bool ShowActionButtons
    {
        get => (bool)GetValue(ShowActionButtonsProperty);
        set => SetValue(ShowActionButtonsProperty, value);
    }

    public event RoutedEventHandler ConfirmRequested
    {
        add => AddHandler(ConfirmRequestedEvent, value);
        remove => RemoveHandler(ConfirmRequestedEvent, value);
    }

    public event RoutedEventHandler CancelRequested
    {
        add => AddHandler(CancelRequestedEvent, value);
        remove => RemoveHandler(CancelRequestedEvent, value);
    }

    public event EventHandler<AppTargetPickerActionEventArgs> BrowseApplicationRequested
    {
        add => AddHandler(BrowseApplicationRequestedEvent, value);
        remove => RemoveHandler(BrowseApplicationRequestedEvent, value);
    }

    public event EventHandler<AppTargetPickerActionEventArgs> RunningApplicationRequested
    {
        add => AddHandler(RunningApplicationRequestedEvent, value);
        remove => RemoveHandler(RunningApplicationRequestedEvent, value);
    }

    public event EventHandler<AppTargetPickerActionEventArgs> PackagedApplicationRequested
    {
        add => AddHandler(PackagedApplicationRequestedEvent, value);
        remove => RemoveHandler(PackagedApplicationRequestedEvent, value);
    }

    public event EventHandler? NetworkDropDownOpened;

    public void FocusTriggerType() => TriggerTypeBox.Focus();

    private void ConfirmTriggerButton_Click(object sender, RoutedEventArgs e) =>
        RaiseEvent(new RoutedEventArgs(ConfirmRequestedEvent, this));

    private void CancelTriggerButton_Click(object sender, RoutedEventArgs e) =>
        RaiseEvent(new RoutedEventArgs(CancelRequestedEvent, this));

    private void TriggerApp_BrowseRequested(object sender, AppTargetPickerActionEventArgs e) =>
        RaiseEvent(new AppTargetPickerActionEventArgs(BrowseApplicationRequestedEvent, e.SourceButton));

    private void TriggerApp_RunningAppRequested(object sender, AppTargetPickerActionEventArgs e) =>
        RaiseEvent(new AppTargetPickerActionEventArgs(RunningApplicationRequestedEvent, e.SourceButton));

    private void TriggerApp_PackagedAppRequested(object sender, AppTargetPickerActionEventArgs e) =>
        RaiseEvent(new AppTargetPickerActionEventArgs(PackagedApplicationRequestedEvent, e.SourceButton));

    private void WebsitePicker_DropDownOpened(object sender, EventArgs e) => RefreshWebsitePicker(WebsiteBox);

    internal static void RefreshWebsitePicker(ComboBox box)
    {
        // Request only the current list on demand. Keep manually typed hosts intact.
        string text = box.Text;
        box.ItemsSource = BrowserHub.Tabs.Select(static tab => tab.Site).Distinct().Order(StringComparer.Ordinal).ToArray();
        box.SetCurrentValue(ComboBox.TextProperty, text);
    }

    private void NetworkPicker_DropDownOpened(object sender, EventArgs e) =>
        NetworkDropDownOpened?.Invoke(this, e);

    private void ScheduleDayOfWeekPicker_PresetSelected(object? _, ViewModels.DaySelectionPreset preset)
    {
        if (DataContext is ViewModels.RoutineTriggerDraftViewModel draft)
        {
            draft.ApplyScheduleDayPreset(preset);
        }
    }
}
