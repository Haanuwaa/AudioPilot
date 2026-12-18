using AudioPilot.Models;

namespace AudioPilot.ViewModels;

internal sealed partial class RoutineEditorViewModel
{
    private readonly AudioRoutine[] _otherRoutines;
    private string _hotkeyCycleGroup;
    private string? _hotkeyBeforeAutoAdopt;
    private string? _autoAdoptedGroupHotkey;
    public IReadOnlyList<string> HotkeyCycleGroups => [.. _otherRoutines.Select(static routine => routine.HotkeyCycleGroup)
        .Where(static group => group.Length > 0).Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.OrdinalIgnoreCase)];
    public bool IsHotkeyCyclingExpanded { get; set; }
    public string HotkeyCycleGroup
    {
        get => _hotkeyCycleGroup;
        set
        {
            string normalized = value ?? string.Empty;
            if (_hotkeyCycleGroup == normalized) return;
            _hotkeyCycleGroup = normalized;
            OnPropertyChanged();
            string trimmed = _hotkeyCycleGroup.Trim();
            var member = trimmed.Length == 0
                ? null
                : _otherRoutines.FirstOrDefault(routine => string.Equals(routine.HotkeyCycleGroup, trimmed, StringComparison.OrdinalIgnoreCase));
            if (member != null && !string.IsNullOrWhiteSpace(member.Hotkey))
            {
                string currentHotkey = EditorHotkey.ToHotkeyString();
                if (!string.Equals(currentHotkey, member.Hotkey, StringComparison.OrdinalIgnoreCase))
                {
                    if (_autoAdoptedGroupHotkey == null || !string.Equals(currentHotkey, _autoAdoptedGroupHotkey, StringComparison.OrdinalIgnoreCase))
                    {
                        _hotkeyBeforeAutoAdopt = currentHotkey;
                    }

                    _autoAdoptedGroupHotkey = member.Hotkey;
                    EditorHotkey.LoadFromString(member.Hotkey);
                }

                return;
            }

            if (_autoAdoptedGroupHotkey != null)
            {
                string? restoreHotkey = _hotkeyBeforeAutoAdopt;
                string expectedAdopted = _autoAdoptedGroupHotkey;
                _hotkeyBeforeAutoAdopt = null;
                _autoAdoptedGroupHotkey = null;
                if (restoreHotkey != null && string.Equals(EditorHotkey.ToHotkeyString(), expectedAdopted, StringComparison.OrdinalIgnoreCase))
                {
                    EditorHotkey.LoadFromString(restoreHotkey);
                }
            }
        }
    }
}
