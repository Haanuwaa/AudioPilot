using System.ComponentModel;
using System.Windows;
using System.Windows.Automation.Peers;
using System.Windows.Controls;
using System.Windows.Input;
using AudioPilot.Localization;
using AudioPilot.Models;

namespace AudioPilot;

internal partial class AppGroupWindow : Window
{
    private static readonly StringComparer Compare = StringComparer.OrdinalIgnoreCase;
    private readonly LocalizationService _language;
    private readonly Func<SpecificAppHotkeys?, SpecificAppHotkeys?, Task<string?>> _save;
    private readonly Func<SpecificAppHotkeys, Task<bool>> _recall;
    private readonly List<SpecificAppHotkeys> _groups;
    private readonly HashSet<string> _available;
    private readonly HashSet<string> _selection;
    // Drafts live only for this dialog. Use the saved identity, never the editable name.
    private readonly Dictionary<string, (string Name, HashSet<string> Members)> _drafts = [with(Compare)];
    private string _loadedKey = string.Empty;
    private readonly int _otherApps;
    private bool _confirmDelete;
    private bool _loading;
    private bool _saving;
    private bool _closed;

    private sealed class Choice(string target, bool selected, bool available) : INotifyPropertyChanged
    {
        public string Name { get; } = RoutineTriggerPathHelper.GetTriggerDisplayName(target);
        public string Target { get; } = target;
        public event PropertyChangedEventHandler? PropertyChanged;
        public bool Selected
        {
            get;
            set
            {
                if (field == value) return;
                field = value;
                PropertyChanged?.Invoke(this, new(nameof(Selected)));
            }
        } = selected;
        public Visibility Unavailable { get; } = available ? Visibility.Collapsed : Visibility.Visible;
    }

    internal string? EditShortcuts { get; private set; }
    private SpecificAppHotkeys? Current => Saved.SelectedItem as SpecificAppHotkeys;

    internal AppGroupWindow(LocalizationService language, IReadOnlyList<SpecificAppHotkeys> rows,
        IEnumerable<string> available, HashSet<string> selection,
        Func<SpecificAppHotkeys?, SpecificAppHotkeys?, Task<string?>> save, Func<SpecificAppHotkeys, Task<bool>> recall)
    {
        _language = language;
        _groups = [.. rows.Where(static row => row.Members != null)];
        _otherApps = rows.Count - _groups.Count;
        _available = new(available, Compare);
        _selection = selection;
        _save = save;
        _recall = recall;
        LocalizationContext.SetService(this, language);
        InitializeComponent();
        MainWindowInteractionHelper.AttachBackgroundFocusReset(this);
        GroupName.MaxLength = SpecificAppHotkeys.MaxGroupName;
        TextElementLimit.ProtectName(GroupName);
        ShowGroups(selection.Count < 2 ? _groups.FirstOrDefault() : null);
        FocusEditor();
    }

    private void FocusEditor() => FocusManager.SetFocusedElement(this, Current == null ? GroupName : Saved);

    private void ShowGroups(SpecificAppHotkeys? selected)
    {
        // Resetting the source and selecting a row can each fire SelectionChanged.
        _loading = true;
        try
        {
            Saved.ItemsSource = _groups.OrderBy(static row => row.Target, Compare).ToArray();
            Saved.IsEnabled = _groups.Count > 0;
            Saved.SelectedItem = selected;
        }
        finally { _loading = false; }
        LoadGroup();
    }

    private void Saved_Changed(object sender, SelectionChangedEventArgs e)
    {
        if (_loading) return;
        _drafts[_loadedKey] = (GroupName.Text, Build().Members!.Value.ToHashSet(Compare));
        LoadGroup();
    }

    private void New_Click(object sender, RoutedEventArgs e)
    {
        Saved.SelectedIndex = -1;
        GroupName.Focus();
    }

    private void LoadGroup()
    {
        _loadedKey = Current?.Target ?? string.Empty;
        var original = Current?.Members is { } members ? members.ToHashSet(Compare) : _selection;
        var (name, selected) = _drafts.GetValueOrDefault(_loadedKey, (_loadedKey, original));
        GroupName.Text = name;
        NewLabel.Visibility = Current == null ? Visibility.Visible : Visibility.Collapsed;
        var choices = original.Union(_available, Compare)
            .Select(target => new Choice(target, selected.Contains(target), _available.Contains(target)))
            .OrderByDescending(static entry => entry.Selected).ThenBy(static entry => entry.Name, Compare).ToArray();
        DetachChoices();
        foreach (var choice in choices) choice.PropertyChanged += ChoiceChanged;
        Choices.ItemsSource = choices;
        AppScroll.ScrollToHome();
        UpdateButtons();
    }

    private void DetachChoices()
    {
        // WPF can cache a collection view after its window closes or the group changes.
        if (Choices.ItemsSource is Choice[] choices)
            foreach (var choice in choices) choice.PropertyChanged -= ChoiceChanged;
    }

    private void Choices_PreviewMouseWheel(object sender, MouseWheelEventArgs e)
    {
        AppScroll.ScrollToVerticalOffset(MainWindowInteractionHelper.ClampMouseWheelOffset(
            AppScroll.VerticalOffset, AppScroll.ScrollableHeight, e.Delta, SystemParameters.WheelScrollLines));
        e.Handled = true;
    }

    private SpecificAppHotkeys Build() => (Current ?? new SpecificAppHotkeys("")) with
    {
        Target = GroupName.Text.Trim(),
        Members = [.. Choices.Items.Cast<Choice>().Where(static entry => entry.Selected).Select(static entry => entry.Target)],
    };

    private void ChoiceChanged(object? sender, PropertyChangedEventArgs e) => UpdateButtons();
    private void Name_Changed(object sender, TextChangedEventArgs e)
    {
        if (Choices != null) UpdateButtons();
    }

    private void UpdateButtons()
    {
        var draft = Build();
        var members = draft.Members!.Value;
        int count = members.Count(_available.Contains);
        bool clean = Current is { Members: { } saved } row && row.Target == draft.Target &&
            saved.Length == members.Length && saved.ToHashSet(Compare).SetEquals(members);
        Available.Text = _language.FormatKey("Groups_Available", count, members.Length);
        Recall.IsEnabled = clean && count > 0;
        Shortcuts.IsEnabled = clean;
        Delete.IsEnabled = Current != null;
        Save.IsEnabled = !clean;
        Error.Text = "";
        _confirmDelete = false;
    }

    private async void Recall_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } row || _saving) return;
        await RunAsync(async () => await _recall(row) ? null : "Repair_Stale", Close);
    }

    private void Shortcuts_Click(object sender, RoutedEventArgs e)
    {
        EditShortcuts = Current?.Target;
        Close();
    }

    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        var draft = Build();
        var original = Current;
        if (original == null) draft = draft with { GroupId = Guid.NewGuid().ToString("N") };
        if (!draft.HasValidTarget() || original == null && _groups.Count + _otherApps >= SpecificAppBinding.MaxApps ||
            _groups.Any(group => group != original && Compare.Equals(group.Target, draft.Target)))
        {
            ShowError(_language["Groups_Invalid"]);
            return;
        }
        await RunAsync(() => _save(original, draft), () =>
        {
            _drafts.Remove(_loadedKey);
            if (original != null) _groups.Remove(original);
            _groups.Add(draft);
            ShowGroups(draft);
            FocusManager.SetFocusedElement(this, Recall.IsEnabled ? Recall : Saved);
        });
    }

    private async void Delete_Click(object sender, RoutedEventArgs e)
    {
        if (Current is not { } row) return;
        if (!_confirmDelete)
        {
            ShowError(_language.FormatKey("Groups_Delete", row.Target));
            _confirmDelete = true;
            return;
        }
        await RunAsync(() => _save(row, null), () =>
        {
            _drafts.Remove(_loadedKey);
            _groups.Remove(row);
            ShowGroups(_groups.FirstOrDefault());
            FocusEditor();
        });
    }

    private void ShowError(string message)
    {
        Error.Text = message;
        if (Error.IsVisible && UIElementAutomationPeer.FromElement(Error) is { } peer)
            peer.RaiseAutomationEvent(AutomationEvents.LiveRegionChanged);
    }

    private async Task RunAsync(Func<Task<string?>> operation, Action success)
    {
        if (_saving) return;
        _saving = true;
        var previous = FocusManager.GetFocusedElement(this);
        Body.IsEnabled = false;
        string? error;
        try { error = await operation(); }
        catch (Exception) { error = "Message_FailedToSaveSettings"; }
        finally { _saving = false; Body.IsEnabled = true; }
        if (_closed) return;
        if (error == null) success();
        else
        {
            if (previous is Control { IsEnabled: true }) FocusManager.SetFocusedElement(this, previous);
            ShowError(_language[error]);
        }
    }

    protected override void OnClosing(CancelEventArgs e)
    {
        base.OnClosing(e);
        if (_saving) e.Cancel = true;
    }

    protected override void OnClosed(EventArgs e)
    {
        _closed = true;
        DetachChoices();
        base.OnClosed(e);
    }
}
