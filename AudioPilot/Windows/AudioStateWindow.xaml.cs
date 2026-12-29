using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.ViewModels;
using NAudio.CoreAudioApi;

namespace AudioPilot;

internal sealed record AudioStateRow(string Title, string Detail, AudioEdit? Edit = null)
{
    public bool CanUndo => Edit != null;
}

internal static class AudioStatePresentation
{
    internal static List<AudioStateRow> Describe(AudioStateSnapshot state, LocalizationService language, Func<uint, string> processName)
    {
        string Flag(bool value) => language[value ? "RoutinePreview_On" : "RoutinePreview_Off"];
        string Mute(bool value) => language[value ? "Overlay_Muted" : "Overlay_Unmuted"];
        string Scope(ScopeMute? scope, bool fallback) => scope switch
        {
            ScopeMute.Partial => language["Ui_PartiallyMutedStatus"],
            ScopeMute.Unavailable => language["Tray_Unavailable"],
            _ => Mute(scope.HasValue ? scope == ScopeMute.Muted : fallback)
        };
        List<AudioStateRow> rows = [];
        foreach (var routine in state.Routines)
        {
            List<string> detail = [.. routine.Triggers];
            foreach (var route in routine.Routes)
            {
                string destination = string.IsNullOrWhiteSpace(route.DeviceName) ? language["RoutinePreview_Unknown"] : route.DeviceName;
                detail.Add($"{processName(route.ProcessId)} · {language[route.Playback ? "Common_Output" : "Common_Input"]} · {destination}");
            }
            foreach (var level in routine.Levels)
            {
                string name = processName(level.ProcessId);
                if (level.Before is float before && level.Applied is float applied)
                {
                    string reduction = level.Reduction.HasValue ? $"  (−{level.Reduction:0.#}%)" : "";
                    detail.Add($"{name}    {LevelChange(language, before, applied)}{reduction}");
                }
                if (level.PreviousMute is bool previous && level.AppliedMute is bool mute)
                    detail.Add($"{name} · {language["RoutinePreview_AppMute"]}    {language.FormatTransition(Mute(previous), Mute(mute))}");
            }
            detail.Add(language[routine.Restore ? "AudioState_Restore" : "AudioState_NoRestore"]);
            rows.Add(new(routine.Name, string.Join(Environment.NewLine, detail)));
        }
        if (rows.Count == 0) rows.Add(new(language["AudioState_NoRoutine"], language["AudioState_Unknown"]));
        rows.Add(new(language["Ui_SystemAudio"], string.Join(Environment.NewLine,
            $"{language["Common_Output"]} · {Scope(state.OutputScope, state.OutputMuted)}",
            $"{language["Common_Input"]} · {Scope(state.InputScope, state.InputMuted)}",
            $"{language["Ui_Deafen"]} {(state.DeafenPartial ? language["Ui_PartiallyMutedStatus"] : Flag(state.Deafen))}",
            $"{language["AudioState_Hold"]} · {Flag(state.MicrophoneHold)}")));
        return rows;
    }

    private static string LevelChange(LocalizationService language, float before, float applied) =>
        language.FormatTransition($"{before * 100:0.#}%", $"{applied * 100:0.#}%");

    internal static AudioStateRow Change(AudioEdit edit, LocalizationService language, Func<uint, string> processName, Func<string, string> endpoint)
    {
        string Device(string? id) => id == null ? language["RoutinePreview_Default"] : endpoint(id);
        string RoleLabel(Role role) => language[role switch
        {
            Role.Console => "RoutinePreview_Console",
            Role.Multimedia => "RoutinePreview_Media",
            _ => "Ui_Communications",
        }];
        string title = edit.Kind switch
        {
            AudioEditKind.OutputMute => language["Common_Output"],
            AudioEditKind.AppMute => language["Routine_AppMute"],
            AudioEditKind.OutputVolume => language["Mixer_OutputVolume"],
            AudioEditKind.Sessions => language["RoutinePreview_AppVolume"],
            AudioEditKind.Route => processName(edit.ProcessId),
            _ => language[edit.Playback ? "Common_Output" : "Common_Input"],
        };
        string Muted(bool value) => language[value ? "Overlay_Muted" : "Overlay_Unmuted"];
        string details = edit.Kind switch
        {
            AudioEditKind.OutputMute or AudioEditKind.AppMute => string.Join(Environment.NewLine, edit.Mutes!.Select(mute =>
                $"{(mute.Pid == 0 ? Device(mute.Instance) : processName(mute.Pid))}    {language.FormatTransition(Muted(!mute.Applied), Muted(mute.Applied))}")),
            AudioEditKind.Route => language.FormatTransition(Device(edit.Previous), Device(edit.Destination)),
            AudioEditKind.Device => string.Join(Environment.NewLine, edit.Roles!.Select(role =>
                $"{RoleLabel(role.Role)} · {language.FormatTransition(Device(role.Previous), Device(edit.Destination))}")),
            _ => string.Join(Environment.NewLine, edit.Levels!.Select(level =>
                $"{(level.Pid == 0 ? Device(level.Instance) : processName(level.Pid))}    {LevelChange(language, level.Before, level.Applied)}")),
        };
        string? source = edit.Source switch
        {
            AudioEditSource.Mixer => language["Tray_VolumeMixer"],
            AudioEditSource.Shortcut or AudioEditSource.Controller => language["Manage_Shortcut"],
            AudioEditSource.Tray => language["History_Tray"],
            _ => null,
        };
        if (source != null) title = $"{title}  ·  {source}";
        return new($"{title}  ·  {language.FormatClockText(edit.At.ToString("T"))}", details, edit);
    }
}

internal partial class AudioStateWindow : Window
{
    private readonly RoutingReviewOperations _routing;
    private readonly LocalizationService _language;
    private readonly Func<AudioStateSnapshot> _capture;
    private readonly Func<AudioEdit[]> _history;
    private readonly Func<uint, string> _process;
    private readonly Func<AudioEdit, Task<AudioUndoResult>> _undo;
    private readonly AudioSessionItem? _item;
    private readonly string? _operation;
    private readonly Func<string, string> _endpoint;

    internal AudioStateWindow(LocalizationService language, Func<AudioStateSnapshot> capture, Func<AudioEdit[]> history,
        Func<uint, string> process,
        Func<AudioEdit, Task<AudioUndoResult>> undo, AudioSessionItem? item, bool changes, string? operation, Func<string, string> endpoint,
        RoutingReviewOperations routing, bool checkRouting = false)
    {
        _language = language;
        _capture = capture;
        _history = history;
        _process = process;
        _undo = undo;
        _item = item;
        _operation = operation;
        _endpoint = endpoint;
        LocalizationContext.SetService(this, language);
        InitializeComponent();
        MainWindowInteractionHelper.AttachBackgroundFocusReset(this);
        _routing = routing;
        (checkRouting ? Routing : changes ? History : Current).IsChecked = true;
        KeyDown += (_, e) => SectionNavigation.Select(e, Keyboard.Modifiers, Current, History, Routing);
        Closed += (_, _) => (RoutingContent.Content as RoutingReviewPanel)?.Stop();
    }

    private void ModeChanged(object sender, RoutedEventArgs e)
    {
        if (Rows == null) return;
        Scroller.ScrollToTop();
        Result.Visibility = Visibility.Collapsed;
        Render();
    }

    private void RefreshClick(object sender, RoutedEventArgs e)
    {
        if (!Refresh.IsEnabled) return;
        Result.Visibility = Visibility.Collapsed;
        Render();
    }

    private void Render()
    {
        bool checking = Routing.IsChecked == true;
        Heading.Visibility = Hint.Visibility = Rows.Visibility = checking ? Visibility.Collapsed : Visibility.Visible;
        RoutingContent.Visibility = checking ? Visibility.Visible : Visibility.Collapsed;
        if (checking)
        {
            var panel = (RoutingReviewPanel)(RoutingContent.Content ??= new RoutingReviewPanel(_language, _routing, _item));
            panel.Refresh();
            return;
        }
        (RoutingContent.Content as RoutingReviewPanel)?.Stop();
        if (History.IsChecked == true)
        {
            var edits = _history().Where(edit => _operation == null || edit.OperationId == _operation)
                .Select(edit => AudioStatePresentation.Change(edit, _language, _process, _endpoint)).ToArray();
            Heading.Text = edits.Length == 0 ? _language["AudioState_NoChanges"] : _language["AudioState_Changes"];
            Hint.Text = _language["AudioState_UndoHint"];
            Rows.ItemsSource = edits;
        }
        else
        {
            var label = _item switch
            {
                { IsInputEndpoint: true } => _language["Mixer_InputVolume"],
                { IsOutputEndpoint: true } => _language["Mixer_OutputVolume"],
                { IsSystemSounds: true } => _language["Mixer_SystemSounds"],
                _ => _item?.DisplayName,
            };
            Heading.Text = _item == null ? _language["AudioState_Title"] : $"{label} · {_item.Volume:0.#}%";
            Hint.Text = _language["AudioState_Hint"];
            Rows.ItemsSource = AudioStatePresentation.Describe(_capture(), _language, _process);
        }
    }

    private async void UndoClick(object sender, RoutedEventArgs e)
    {
        if (sender is not Button { DataContext: AudioStateRow { Edit: { } edit } } || !Rows.IsEnabled) return;
        Current.IsEnabled = History.IsEnabled = Routing.IsEnabled = Rows.IsEnabled = Refresh.IsEnabled = false;
        try
        {
            var result = await _undo(edit);
            if (!IsVisible) return;
            Render();
            Result.Text = _language[result switch
            {
                AudioUndoResult.Applied => "AudioState_Done",
                AudioUndoResult.Blocked => "AudioState_Blocked",
                AudioUndoResult.Superseded => "AudioState_Superseded",
                AudioUndoResult.MuteChanged => "AudioState_MuteChanged",
                _ => "AudioState_Stale",
            }];
            Result.Visibility = Visibility.Visible;
        }
        finally
        {
            Current.IsEnabled = History.IsEnabled = Routing.IsEnabled = Rows.IsEnabled = Refresh.IsEnabled = true;
            if (IsVisible) Refresh.Focus();
        }
    }
}
