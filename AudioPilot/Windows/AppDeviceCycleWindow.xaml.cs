using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Windows;
using System.Windows.Controls;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.ViewModels;

namespace AudioPilot;

internal partial class AppDeviceCycleWindow : Window
{
    internal sealed class Choice(CycleDevice device, string label) : INotifyPropertyChanged
    {
        public string Label => label;
        internal CycleDevice Device => device;
        public bool Selected
        {
            get;
            set
            {
                if (field == value) return;
                field = value;
                PropertyChanged?.Invoke(this, new(nameof(Selected)));
            }
        }
        public bool CanMoveUp { get; private set; }
        public bool CanMoveDown { get; private set; }
        public int Position { get; private set; }
        public int Count { get; private set; }
        public event PropertyChangedEventHandler? PropertyChanged;

        internal void SetPosition(int index, int count)
        {
            if (Position == index + 1 && Count == count) return;
            Position = index + 1;
            Count = count;
            CanMoveUp = index > 0;
            CanMoveDown = index < count - 1;
            PropertyChanged?.Invoke(this, new(nameof(Position)));
            PropertyChanged?.Invoke(this, new(nameof(Count)));
            PropertyChanged?.Invoke(this, new(nameof(CanMoveUp)));
            PropertyChanged?.Invoke(this, new(nameof(CanMoveDown)));
        }
    }

    private readonly string _target;
    private readonly bool _output;
    private readonly List<AudioRoutine> _existing;
    private readonly HashSet<string> _reserved;
    private readonly List<MidiContinuousControl> _midi;
    internal ObservableCollection<Choice> Choices { get; } = [];
    internal HotkeyViewModel Shortcut { get; } = new();
    internal AudioRoutine[] Drafts { get; private set; } = [];

    internal AppDeviceCycleWindow(LocalizationService language, string target, bool output,
        IReadOnlyList<CycleDevice> inventory, Settings settings)
    {
        _target = target;
        _output = output;
        _existing = settings.Routines.Items;
        _reserved = AppViewModel.BuildAssignedHotkeyKeySet(settings);
        _midi = SettingsEditorViewModel.BuildAssignedMidiVolumeCcControls(settings);
        LocalizationContext.SetService(this, language);
        InitializeComponent();
        MainWindowInteractionHelper.AttachBackgroundFocusReset(this);
        AppName.Text = RoutineTriggerPathHelper.GetTriggerDisplayName(target, language);
        AppName.DataContext = target;
        LocalizationContext.SetText(Direction, TextBlock.TextProperty, new(output ? "Ui_OutputSwitchOrder" : "Ui_InputSwitchOrder"));
        var devices = inventory.Where(d => !string.IsNullOrWhiteSpace(d.Id) && !string.IsNullOrWhiteSpace(d.Name))
            .DistinctBy(d => d.Id, StringComparer.OrdinalIgnoreCase).ToArray();
        var labels = ApplicationRoutingCheck.CreateDeviceLabels(devices);
        foreach (var device in devices)
        {
            var choice = new Choice(device, labels[device.Id]);
            choice.PropertyChanged += DraftChanged;
            Choices.Add(choice);
        }
        UpdatePositions();
        Rows.ItemsSource = Choices;
        Missing.Visibility = devices.Length < 2 ? Visibility.Visible : Visibility.Collapsed;
        Capture.Hotkey = Shortcut;
        Shortcut.PropertyChanged += DraftChanged;
        ValidateSelection();
    }

    private void DraftChanged(object? sender, PropertyChangedEventArgs e)
    {
        if (sender == Shortcut || e.PropertyName == nameof(Choice.Selected)) ValidateSelection();
    }

    protected override void OnClosed(EventArgs e)
    {
        // A cached collection view can outlive this dialog.
        foreach (var choice in Choices) choice.PropertyChanged -= DraftChanged;
        Shortcut.PropertyChanged -= DraftChanged;
        base.OnClosed(e);
    }

    private void ValidateSelection()
    {
        var error = RoutineEditorViewModel.ValidateRoutineHotkey(Shortcut, _reserved, _midi, [], string.Empty);
        Conflict.Visibility = error == null ? Visibility.Collapsed : Visibility.Visible;
        if (error != null) LocalizationContext.SetText(Conflict, TextBlock.TextProperty, error);
        Add.IsEnabled = error == null && Shortcut.HasMainInput && Choices.Count(c => c.Selected) >= 2;
    }

    private void MoveUp_Click(object sender, RoutedEventArgs e) => MoveFromButton((Button)sender, -1);
    private void MoveDown_Click(object sender, RoutedEventArgs e) => MoveFromButton((Button)sender, 1);

    private void MoveFromButton(Button button, int step)
    {
        if (button.DataContext is not Choice row) return;
        int index = Choices.IndexOf(row);
        if (index < 0 || index + step < 0 || index + step >= Choices.Count) return;
        bool focused = button.IsKeyboardFocused;
        Choices.Move(index, index + step);
        UpdatePositions();
        Rows.RefreshOrder();

        // Moving an item can leave focus on the unnamed ItemsControl. Keep the same
        // action available for repeated moves, or return to the device at an edge.
        if (!focused || Rows.ItemContainerGenerator.ContainerFromItem(row) is not ContentPresenter presenter) return;
        bool canRepeat = step < 0 ? row.CanMoveUp : row.CanMoveDown;
        (Rows.ItemTemplate.FindName(canRepeat ? button.Name : "Device", presenter) as Control)?.Focus();
    }

    private void UpdatePositions()
    {
        for (int i = 0; i < Choices.Count; i++) Choices[i].SetPosition(i, Choices.Count);
    }

    internal AudioRoutine[] CreateDrafts()
    {
        ValidateSelection();
        if (!Add.IsEnabled) return [];
        string hotkey = RoutineHotkeyGroups.NormalizeHotkey(Shortcut.ToHotkeyString());
        if (hotkey.Length == 0) return [];
        var groups = _existing.Select(r => r.HotkeyCycleGroup).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var names = _existing.Select(r => r.Name).ToHashSet(StringComparer.OrdinalIgnoreCase);
        var language = LocalizationContext.GetService(this);
        string group = Unique($"{AppName.Text} · {language[_output ? "Common_Output" : "Common_Input"]}", groups, 40);
        return [.. Choices.Where(c => c.Selected).Select((row, index) => new AudioRoutine
        {
            Name = Unique($"{group} · {row.Label}", names, AudioRoutine.MaxNameLength),
            DisplayOrder = _existing.Count + index + 1,
            Hotkey = hotkey,
            HotkeyCycleGroup = group,
            RouteToApplication = true,
            TargetAppPath = _target,
            OutputDeviceId = _output ? row.Device.Id : string.Empty,
            OutputDeviceName = _output ? row.Device.Name : string.Empty,
            OutputDeviceStableId = _output ? row.Device.StableId : null,
            InputDeviceId = !_output ? row.Device.Id : string.Empty,
            InputDeviceName = !_output ? row.Device.Name : string.Empty,
            InputDeviceStableId = !_output ? row.Device.StableId : null,
        })];
    }

    private static string Unique(string basis, HashSet<string> used, int limit)
    {
        for (int i = 1; ; i++)
        {
            string suffix = i == 1 ? string.Empty : $" ({i})";
            string name = TextElementLimit.Truncate(basis, limit - suffix.Length).Trim() + suffix;
            if (used.Add(name)) return name;
        }
    }

    private void Add_Click(object sender, RoutedEventArgs e)
    {
        Drafts = CreateDrafts();
        if (Drafts.Length >= 2) DialogResult = true;
    }
}
