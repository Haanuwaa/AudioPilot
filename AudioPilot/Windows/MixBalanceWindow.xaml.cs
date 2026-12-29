using System.Windows;
using System.Windows.Automation;
using System.Windows.Input;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.ViewModels;

namespace AudioPilot;

internal partial class MixBalanceWindow : Window
{
    private sealed record Choice(string Value, string Label, string Detail);
    private readonly Func<MixBalanceSettings?, MixBalanceSettings?, Task<string?>> _save;
    private readonly Action<int> _apply;
    private readonly Action<HotkeyViewModel, int>? _refreshWarning;
    private readonly HotkeyViewModel _left = new(), _right = new(), _reset = new();
    private readonly List<SpecificAppHotkeys>? _groups;
    private MixBalanceSettings? _saved;
    private bool _sync;
    private int _offset;

    internal MixBalanceWindow(LocalizationService language, Settings settings, IEnumerable<string> apps, int offset,
        Func<MixBalanceSettings?, MixBalanceSettings?, Task<string?>> save, Action<int> apply,
        Action<HotkeyViewModel, int>? refreshWarning = null, (string? First, string? Second)? selection = null)
    {
        LocalizationContext.SetService(this, language);
        InitializeComponent();
        MainWindowInteractionHelper.AttachBackgroundFocusReset(this);
        _save = save;
        _apply = apply;
        _refreshWarning = refreshWarning;
        _groups = settings.Hotkeys.Volume.SpecificApps;
        _saved = settings.Hotkeys.Volume.MixBalance;
        var choices = new List<Choice>();
        foreach (var group in _groups ?? [])
            if (group.Members != null && group.HasValidTarget())
                choices.Add(new("id:" + group.GroupId, group.Target + " (" + group.Members.Value.Length + ")", group.Target));
        var targets = apps.ToList();
        if (_saved != null) targets.AddRange([_saved.Left, _saved.Right]);
        foreach (string target in targets.Where(value => MixBalanceSettings.IsTarget(value) && !MixBalanceSettings.IsGroup(value))
            .Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase))
            choices.Add(new(target, RoutineTriggerPathHelper.GetTriggerDisplayName(target, language), target));
        First.ItemsSource = Second.ItemsSource = choices;
        // The initial status predates focus. Explain empty choices once, on the first selector.
        if (choices.Count == 0)
            LocalizationContext.SetText(First, AutomationProperties.HelpTextProperty, new("Groups_Empty"));
        Choice? Find(string? target) => choices.Find(c => StringComparer.OrdinalIgnoreCase.Equals(c.Value, target));
        if (_saved != null)
        {
            First.SelectedItem = Find(_saved.Left);
            Second.SelectedItem = Find(_saved.Right);
        }
        else if (selection is { } pair && Find(pair.First) is { } left && Find(pair.Second) is { } right && left != right)
        {
            First.SelectedItem = left;
            Second.SelectedItem = right;
        }
        FavorLeft.Hotkey = _left;
        FavorRight.Hotkey = _right;
        ResetKey.Hotkey = _reset;
        _left.LoadFromString(_saved?.FavorLeft);
        _right.LoadFromString(_saved?.FavorRight);
        _reset.LoadFromString(_saved?.Reset);
        RefreshShortcutWarnings();
        First.SelectionChanged += (_, _) => Refresh();
        Second.SelectionChanged += (_, _) => Refresh();
        foreach (var shortcut in new[] { _left, _right, _reset })
            shortcut.PropertyChanged += (_, _) => Refresh();
        Balance.ValueChanged += (_, _) =>
        {
            if (_sync || !Balance.IsEnabled) return;
            int value = (int)Balance.Value;
            Amount.Text = FormatOffset(value);
            _apply(value);
        };
        Shortcuts.Expanded += (_, _) =>
        {
            if (IsLoaded && WindowState == WindowState.Normal) Height = Math.Max(Height, Math.Min(600, SystemParameters.WorkArea.Height));
        };
        KeyDown += (_, e) =>
        {
            if (e.Key == System.Windows.Input.Key.Escape && !FavorLeft.IsKeyboardFocusWithin && !FavorRight.IsKeyboardFocusWithin && !ResetKey.IsKeyboardFocusWithin &&
                !First.IsDropDownOpen && !Second.IsDropDownOpen) Close();
        };
        UpdateOffset(offset, "applied");
    }

    internal static string FormatOffset(int offset) => offset switch
    {
        < 0 => $"← {-offset}%",
        > 0 => $"{offset}% →",
        _ => "0%"
    };

    private MixBalanceSettings? Draft => First.SelectedItem is Choice first && Second.SelectedItem is Choice second
        ? new(first.Value, second.Value, _left.ToHotkeyString(), _right.ToHotkeyString(), _reset.ToHotkeyString()) : null;

    internal void SyncStoppedBalance()
    {
        // A routine can take ownership outside the panel. Keep any existing warning.
        if (_offset != 0) UpdateOffset(0, "changed");
    }

    internal void UpdateOffset(int value, string code)
    {
        _offset = value;
        _sync = true;
        Balance.Value = value;
        Amount.Text = FormatOffset(value);
        _sync = false;
        Refresh(code switch { "applied" => null, "changed" => "Balance_Changed", _ => "Balance_Unavailable" });
    }

    private void RefreshShortcutWarnings()
    {
        _refreshWarning?.Invoke(_left, -1);
        _refreshWarning?.Invoke(_right, 1);
        _refreshWarning?.Invoke(_reset, 0);
    }

    private void Refresh(string? error = null)
    {
        var draft = Draft;
        bool valid = draft?.TryResolve(_groups, out _, out _) == true;
        // IsEnabled also reflects the temporary window lock while saving.
        bool canAdjust = valid && draft == _saved;
        bool canSave = valid && !canAdjust;
        Save.IsEnabled = canSave;
        Clear.IsEnabled = _saved != null;
        Balance.IsEnabled = canAdjust;
        Balance.Opacity = canAdjust ? 1 : 0.5;
        Center.IsEnabled = _offset != 0;
        if (canAdjust && _offset == 0 && (_left.WarningKind != HotkeyWarningKind.None ||
            _right.WarningKind != HotkeyWarningKind.None || _reset.WarningKind != HotkeyWarningKind.None))
            error ??= "Diag_RoutineShortcutWarning";
        string? message = error ?? (First.Items.Count == 0 ? "Groups_Empty" :
            !valid ? "Mix_Invalid" : canSave ? "Balance_Save" : null);
        Status.SetResourceReference(ForegroundProperty, error == null ? "MutedTextBrush" : "DialogWarningBrush");
        if (message != null)
            LocalizationContext.SetText(Status, System.Windows.Controls.TextBlock.TextProperty, new(message));
        else if (_offset != 0 && (_offset < 0 ? Second : First).SelectedItem is Choice lowered)
            LocalizationContext.SetText(Status, System.Windows.Controls.TextBlock.TextProperty,
                new("Balance_Level", lowered.Label, 100 - Math.Abs(_offset)));
        else Status.Text = string.Empty;
    }

    internal bool Matches(HotkeysVolumeSettings? current)
    {
        if (_saved == null || _saved != current?.MixBalance) return false;
        return _saved.TryResolve(_groups, out var oldLeft, out var oldRight)
            && _saved.TryResolve(current.SpecificApps, out var left, out var right)
            && oldLeft.SetEquals(left) && oldRight.SetEquals(right);
    }

    private void Center_Click(object sender, RoutedEventArgs e) => _apply(0);
    private void Close_Click(object sender, RoutedEventArgs e) => Close();
    private async void Clear_Click(object sender, RoutedEventArgs e) => await PersistAsync(null);
    private async void Save_Click(object sender, RoutedEventArgs e)
    {
        if (Draft is { } draft) await PersistAsync(draft);
    }

    private async Task PersistAsync(MixBalanceSettings? value)
    {
        var focus = FocusManager.GetFocusedElement(this);
        IsEnabled = false;
        try
        {
            string? error = await _save(_saved, value);
            if (error != null) { Refresh(error); return; }
            _saved = value;
            if (value == null)
            {
                First.SelectedItem = Second.SelectedItem = null;
                _left.Reset();
                _right.Reset();
                _reset.Reset();
            }
            RefreshShortcutWarnings();
            UpdateOffset(0, "applied");
            focus = value == null ? First : Balance;
        }
        catch (Exception) { Refresh("Mix_Failed"); }
        finally
        {
            IsEnabled = true;
            if (focus is UIElement { IsEnabled: true }) FocusManager.SetFocusedElement(this, focus);
        }
    }
}
