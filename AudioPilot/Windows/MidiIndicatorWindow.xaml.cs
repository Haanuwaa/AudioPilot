using System.Globalization;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.ViewModels;

namespace AudioPilot;

internal partial class MidiIndicatorWindow : Window
{
    private sealed record Choice(string Label, MidiIndicatorState State, string? RoutineId = null);
    private sealed record Row(string Label, string Address, int Index);

    private readonly LocalizationService _language;
    private readonly IReadOnlyList<MidiVolumeMapping> _mappings;
    private readonly List<Choice> _choices;
    private readonly List<MidiIndicator> _items;
    private bool _closed;
    internal IReadOnlyList<MidiIndicator> Indicators => _items;

    internal MidiIndicatorWindow(LocalizationService language, IReadOnlyList<MidiIndicator> indicators,
        IReadOnlyList<MidiVolumeMapping> mappings, IReadOnlyList<AudioRoutine> routines)
    {
        _language = language;
        _mappings = mappings;
        _items = [.. indicators];
        _choices =
        [
            new(language["Hardware_Paused"], MidiIndicatorState.AutomaticPaused),
            new(language["Hardware_Deafen"], MidiIndicatorState.Deafen),
        ];
        for (int i = 0; i < routines.Count; i++)
        {
            var routine = routines[i];
            if (routine.HasStatefulTriggers)
                _choices.Add(new($"#{i + 1} · {routine.Name}", MidiIndicatorState.Routine, routine.Id));
        }
        LocalizationContext.SetService(this, language);
        InitializeComponent();
        MainWindowInteractionHelper.AttachBackgroundFocusReset(this);
        SourceChoice.ItemsSource = _choices;
        SourceChoice.SelectedIndex = 0;
        Channel.ItemsSource = Enumerable.Range(1, 16).ToArray();
        Channel.SelectedIndex = 0;
        RefreshRows();
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        DialogWindowHelper.ApplyOwnerOrMainWindowTheme(this);
    }

    private void RefreshRows()
    {
        Summary.Text = _language.FormatKey("Hardware_IndicatorCount", _items.Count);
        Rows.ItemsSource = _items.Select((item, index) =>
        {
            if (item == null) return new Row(_language["Hardware_Invalid"], "", index);
            var source = _choices.Find(choice => choice.State == item.State
                && string.Equals(choice.RoutineId, item.RoutineId, StringComparison.OrdinalIgnoreCase));
            return new Row(source?.Label ?? _language["Hardware_Missing"], _language.FormatKey("Hardware_Address", item.Port, item.Channel, item.Note), index);
        }).ToArray();
        Error.Text = MidiIndicator.ValidSet(_items, _mappings) ? "" : _language["Hardware_Unique"];
    }

    private async void Scan_Click(object sender, RoutedEventArgs e)
    {
        Scan.IsEnabled = false;
        var focus = Keyboard.FocusedElement;
        var output = await SettingsEditorViewModel.OutputDiscovery.ScanAsync();
        if (_closed) return;
        Scan.IsEnabled = true;
        ShowDetectedPorts(output, focus);
    }

    internal void ShowDetectedPorts(MidiPortScan output, IInputElement? focus)
    {
        var names = output.Ports.GroupBy(name => name, StringComparer.OrdinalIgnoreCase)
            .Where(group => group.Count() == 1).Select(group => group.Key).ToArray();
        Detected.ItemsSource = names;
        Detected.Visibility = names.Length == 0 ? Visibility.Collapsed : Visibility.Visible;
        Error.Text = output.Error != null ? _language["Ui_MidiOutputDiscoveryUnavailable"]
            : names.Length == 0 ? _language["Hardware_NoOutput"] : "";
        // Discovery can finish after the user has moved on to another field or window.
        if (names.Length > 0 && IsActive && Keyboard.FocusedElement == focus) Detected.IsDropDownOpen = true;
    }

    private void Port_Changed(object sender, TextChangedEventArgs e)
    {
        if (Detected?.SelectedItem is string selected && !string.Equals(selected, Port.Text, StringComparison.OrdinalIgnoreCase))
            Detected.SelectedIndex = -1;
    }

    private void Port_Selected(object sender, SelectionChangedEventArgs e)
    {
        if (Detected.SelectedItem is string name) Port.Text = name;
    }

    private void Note_KeyDown(object sender, KeyEventArgs e)
    {
        if (e.Key != Key.Enter || Keyboard.Modifiers != ModifierKeys.None) return;
        e.Handled = true;
        if (!e.IsRepeat) AddIndicator();
    }

    private void Add_Click(object sender, RoutedEventArgs e) => AddIndicator();

    private void AddIndicator()
    {
        if (SourceChoice.SelectedItem is not Choice source) { Invalid(SourceChoice); return; }
        if (string.IsNullOrWhiteSpace(Port.Text)) { Invalid(Port); return; }
        if (Channel.SelectedItem is not int channel) { Invalid(Channel); return; }
        if (!int.TryParse(NumericDraft.Normalize(Note.Text.Trim()), NumberStyles.None, CultureInfo.InvariantCulture, out int note)
            || note is < 0 or > 127)
        {
            Invalid(Note);
            return;
        }
        var next = new MidiIndicator(Port.Text.Trim(), channel, note, source.State, source.RoutineId);
        if (!MidiIndicator.ValidSet([.. _items, next], _mappings))
        {
            Error.Text = _language["Hardware_Unique"];
            return;
        }
        _items.Add(next);
        Note.Clear();
        RefreshRows();
        Note.Focus();

        void Invalid(Control field)
        {
            Error.Text = _language["Hardware_Invalid"];
            field.Focus();
        }
    }

    private void Remove_Click(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: Row row } button) return;
        if ((uint)row.Index >= (uint)_items.Count || !ReferenceEquals(Rows.Items[row.Index], row)) return;
        if (button.IsKeyboardFocused) Note.Focus();
        _items.RemoveAt(row.Index);
        RefreshRows();
    }

    private void Done_Click(object sender, RoutedEventArgs e)
    {
        if (!string.IsNullOrWhiteSpace(Note.Text))
        {
            Error.Text = _language["Hardware_Pending"];
            Note.Focus();
            return;
        }
        if (!MidiIndicator.ValidSet(_items, _mappings))
        {
            Error.Text = _language["Hardware_Unique"];
            return;
        }
        DialogResult = true;
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        base.OnClosed(e);
    }
}
