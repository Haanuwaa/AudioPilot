using System.IO;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using AudioPilot.Controls;
using AudioPilot.Localization;
using AudioPilot.Models;

namespace AudioPilot;

public partial class PresetReviewWindow : Window
{
    private readonly LocalizationService _language;
    private readonly List<(MidiPreset Item, CheckBox Selected, Control? Application, TextBox? Port)> _controls = [];
    private readonly Dictionary<PresetSlot, Control> _fields = [];
    private readonly int _space;
    private readonly RoutinePreset? _routine;
    private readonly bool _headsetDisconnected;
    private readonly ComboBox? _optionalMicrophone;
    private readonly string _name;

    internal AudioRoutine? Routine { get; private set; }
    internal MidiVolumeMapping[] Mappings { get; private set; } = [];

    internal PresetReviewWindow(SharedPreset preset, string name, LocalizationService language,
        IEnumerable<CycleDevice> outputs, IEnumerable<CycleDevice> inputs, int space, string? starter = null,
        IEnumerable<SpecificAppHotkeys>? groups = null)
    {
        LocalizationContext.SetService(this, language);
        InitializeComponent();
        _name = name;
        _language = language;
        _space = space;
        _routine = preset.Routine;
        _headsetDisconnected = starter == "HeadsetDisconnected";
        if (preset.Midi is { } midi)
        {
            Intro.Text = language.FormatKey("Preset_MidiReview", space);
            Approve.Content = language["Preset_AddDrafts"];
            foreach (var item in midi)
            {
                var group = new StackPanel();
                Fields.Children.Add(new Border { Style = (Style)Resources["MappingCard"], Child = group });
                string heading = $"{item.Control}  ·  {language.FormatValue(item.Target)}";
                var selected = new CheckBox
                {
                    Content = new TextBlock { Text = heading, FontWeight = FontWeights.SemiBold, TextWrapping = TextWrapping.Wrap },
                    IsChecked = true,
                };
                AutomationProperties.SetName(selected, heading);
                group.Children.Add(selected);
                var details = new StackPanel { Margin = new Thickness(22, 2, 0, 0) };
                details.SetBinding(IsEnabledProperty, new System.Windows.Data.Binding(nameof(CheckBox.IsChecked)) { Source = selected });
                group.Children.Add(details);
                string range = item.Mode == MidiVolumeControlMode.Absolute
                    ? language.FormatKey("Preset_AbsoluteRange", item.Minimum, item.Maximum)
                    : language.FormatKey("Preset_Range", item.Minimum, item.Maximum, item.Step);
                Detail($"{language.FormatValue(item.Mode)}  ·  {range}");
                if (item.Pickup) Detail(language["Preset_Pickup"]);
                if (item.MuteNote is int note) Detail(language.FormatKey("Preset_MuteNote", note));
                _controls.Add((item, selected,
                    item.Target switch
                    {
                        MidiVolumeTargetKind.Application => TextField(details, language["Preset_Process"]),
                        MidiVolumeTargetKind.ApplicationGroup => GroupField(),
                        _ => null,
                    },
                    item.Feedback ? TextField(details, language["Preset_Port"]) : null));

                ComboBox GroupField()
                {
                    Detail(language["Groups_Title"]);
                    var field = new ComboBox();
                    foreach (var row in groups ?? [])
                        if (row.Members != null && row.HasValidTarget())
                            field.Items.Add(new ComboBoxItem { Content = row.Target, Tag = row.GroupId });
                    if (field.Items.Count == 0) Detail(language["Validation_MidiGroup"]);
                    AutomationProperties.SetName(field, language["Groups_Title"]);
                    details.Children.Add(field);
                    return field;
                }

                void Detail(string text)
                {
                    var line = new TextBlock { Text = text, TextWrapping = TextWrapping.Wrap, Margin = new(0, 2, 0, 0) };
                    line.SetResourceReference(ForegroundProperty, "MutedTextBrush");
                    details.Children.Add(line);
                }
            }
            if (_controls.Count > 0)
                FocusManager.SetFocusedElement(this, _controls[0].Selected);
            return;
        }

        var routine = preset.Routine!;
        if (starter != null)
        {
            Title = name;
            Width = 460;
            Height = starter switch { "Speaking" or "Headset" => 360, "HeadsetDisconnected" => 380, _ => 430 };
            Intro.Text = language[starter switch
            {
                "Speaking" => "Routine_SpeakingStarterHelp",
                "Conversation" => "Routine_ConversationStarterHelp",
                "Call" => "Routine_CallStarterHelp",
                "HeadsetDisconnected" => "Routine_DisconnectStarterHelp",
                _ => "Routine_HeadsetStarterHelp",
            }];
            Approve.Content = language["Routine_UseTemplate"];
        }
        else
        {
            Intro.Text = language["Preset_RoutineReview"];
            Approve.Content = language["Preset_Continue"];
            Label(language.FormatKey("Preset_Summary", routine.Triggers.Length, routine.Rules.Length));
            if (routine.OutputVolume is decimal outputLevel)
                Label(language.FormatKey(routine.OutputVolumeLowerOnly ? "Routine_OutputMaximum" : "Routine_OutputLevel", outputLevel.ToString("0.#")));
            foreach (var trigger in routine.Triggers)
                if (trigger.Obs is { } activity)
                    Label($"{language["Obs_Studio"]} · {language.FormatValue(activity)}{language["Preset_AsTrigger"]}");
                else if (trigger.Speech is { } speech)
                {
                    Label(language[speech.Source switch
                    {
                        SpeechSource.Application => "Routine_SpeechPlayback",
                        SpeechSource.Microphone => "Routine_SpeechMicrophone",
                        _ => "Routine_SpeechConversation",
                    }]);
                    if (speech.RequireAppCapture) Label(language["Routine_SpeechRequireCapture"]);
                }
            if (routine.Obs is { } condition)
                Label($"{language["Obs_Studio"]} · {language.FormatValue(condition)}{language["Preset_AsCondition"]}");
        }
        // Ask which headset to watch before asking where audio should go.
        var slots = _headsetDisconnected
            ? [new PresetSlot(PresetSlotKind.Output, routine.Triggers[0].Output),
                new(PresetSlotKind.Output, routine.Output), new(PresetSlotKind.Input, routine.Input)]
            : routine.Slots();
        foreach (var slot in slots)
        {
            string title = language.FormatKey(slot.Kind switch
            {
                PresetSlotKind.Output => "Preset_Output",
                PresetSlotKind.Input => "Preset_Input",
                PresetSlotKind.Network => "Preset_Network",
                PresetSlotKind.Website => "Routine_Website",
                PresetSlotKind.WindowTitle => "Preset_Title",
                _ => "Preset_Application",
            }, slot.Index);
            if (slot.Kind == PresetSlotKind.Application)
            {
                if (routine.Triggers.Any(t => t.Application == slot.Index))
                {
                    title += language["Preset_AsTrigger"];
                    foreach (var trigger in routine.Triggers)
                        if (trigger.Application == slot.Index && trigger.PlaybackSignal is { } signal)
                            title += $" · {language["Routine_PlaybackActive"]} {signal.LevelSummary}";
                }
                if (routine.TargetApp == slot.Index)
                {
                    title += language["Preset_AsTarget"];
                    if (routine.AppVolume is decimal level) title += $" · {(routine.AppVolumeLowerOnly ? "≤ " : "")}{level:0.#}%";
                    if (routine.AppMute != RoutineMuteAction.Unchanged) title += " · " + language.FormatValue(routine.AppMute);
                }
                foreach (var rule in routine.Rules.Where(r => r.Application == slot.Index))
                {
                    title += language["Preset_AsTarget"];
                    if (rule.Output != 0) title += " · " + language.FormatKey("Preset_Output", rule.Output);
                    if (rule.Input != 0) title += " · " + language.FormatKey("Preset_Input", rule.Input);
                    if (rule.RouteOnLaunch) title += " · " + language["Routine_RouteOnLaunchShort"];
                    if (rule.Volume is decimal level)
                    {
                        var action = new RoutineAppAudioRule { Duck = rule.Duck, LowerOnly = rule.LowerOnly, FadeMilliseconds = rule.FadeMilliseconds, ReturnFadeMilliseconds = rule.ReturnFadeMilliseconds };
                        title += " · " + action.FormatLevel(level, System.Globalization.CultureInfo.CurrentCulture, routine.Restore);
                    }
                    if (rule.Mute != RoutineMuteAction.Unchanged) title += " · " + language.FormatValue(rule.Mute);
                }
                if (routine.RequiredApp == slot.Index) title += language["Preset_AsCondition"];
            }
            if (slot.Kind == PresetSlotKind.WindowTitle)
            {
                if (routine.Triggers.Any(t => t.WindowTitle == slot.Index)) title += language["Preset_AsTrigger"];
                if (routine.RequiredTitle == slot.Index) title += language["Preset_AsCondition"];
            }
            if (slot.Kind == PresetSlotKind.Website)
            {
                title += $" {slot.Index}";
                if (routine.Triggers.Any(t => t.Website == slot.Index)) title += language["Preset_AsTrigger"];
                if (routine.RequiredWebsite == slot.Index) title += language["Preset_AsCondition"];
            }
            if (slot.Kind == PresetSlotKind.Network)
            {
                if (routine.Triggers.Any(t => t.Network == slot.Index)) title += language["Preset_AsTrigger"];
                if (routine.RequiredNetwork == slot.Index) title += language["Preset_AsCondition"];
            }
            if (starter == "Call")
                title = language[slot.Index == 1 ? "Routine_RecordingApp" : "Routine_QuietApp"];
            if (starter is "Speaking" or "Conversation")
                title = language[starter == "Conversation" && slot.Index == 1 ? "Routine_SpeechAppLabel" : "Routine_QuietApp"];
            if (slot.Kind is PresetSlotKind.Output or PresetSlotKind.Input)
            {
                bool output = slot.Kind == PresetSlotKind.Output;
                bool UsesDevice(PresetActivity? activity) => activity?.Playback == output && activity.Slot == slot.Index;
                if (routine.Triggers.Any(t => (output ? t.Output : t.Input) == slot.Index ||
                    UsesDevice(t.Activity) || !output && t.Speech?.Microphone == slot.Index))
                    title += language["Preset_AsTrigger"];
                if ((output ? routine.Output : routine.Input) == slot.Index ||
                    routine.Rules.Any(r => (output ? r.Output : r.Input) == slot.Index))
                    title += language["Preset_AsTarget"];
                if ((output ? routine.CommunicationsOutput : routine.CommunicationsInput) == slot.Index)
                    title += " · " + language["Ui_Communications"];
                if ((output ? routine.RequiredOutput : routine.RequiredInput) == slot.Index ||
                    (output ? routine.SecondOutput : routine.SecondInput) == slot.Index || UsesDevice(routine.Activity))
                    title += language["Preset_AsCondition"];
                bool headset = starter is "Headset" or "HeadsetDisconnected";
                if (headset)
                    title = language[!output ? "Routine_FallbackMic" : slot.Index == routine.Output
                        && _headsetDisconnected ? "Routine_FallbackOutput" : "Routine_HeadsetPlayback"];
                Label(title);
                var devices = (output ? outputs : inputs).Where(d => !string.IsNullOrWhiteSpace(d.Id)).ToList();
                bool optional = headset && !output;
                if (optional) devices.Insert(0, new CycleDevice { Name = language["RoutineChoice_LeaveUnchanged"] });
                var box = new ComboBox
                {
                    ItemsSource = devices,
                    SelectedIndex = optional ? 0 : -1,
                    Height = 32,
                    ItemTemplate = (DataTemplate)Resources["DeviceLabel"],
                };
                box.SetResourceReference(ItemsControl.ItemContainerStyleProperty, "NamedOptionItemStyle");
                if (optional) _optionalMicrophone = box;
                AutomationProperties.SetName(box, title);
                Fields.Children.Add(box);
                _fields.Add(slot, box);
            }
            else if (slot.Kind == PresetSlotKind.Application)
            {
                Label(title);
                var picker = new AppTargetPickerControl
                {
                    InputAutomationName = title,
                    InputHelpText = language["Ui_PasteAFullExePathOrPackagedApp"],
                    BrowseAutomationName = language["Ui_Browse"],
                    RunningAppsAutomationName = language["Ui_SelectRunningApp"],
                    PickAppAutomationName = language["Ui_PickApp"],
                    PlaceholderText = language["Ui_EGCAppsGameGameExe"],
                    ButtonRowTopMargin = new Thickness(0, 8, 0, 0),
                };
                picker.TargetTextBox.TextChanged += (_, _) => picker.HasResolvedApp = false;
                Fields.Children.Add(picker);
                _fields.Add(slot, picker.TargetTextBox);
            }
            else _fields.Add(slot, TextField(Fields, title));
            if (_fields.Count == 1)
                FocusManager.SetFocusedElement(this, _fields[slot]);
        }
    }

    private void Label(string text) => Fields.Children.Add(new TextBlock
    {
        Text = text,
        TextWrapping = TextWrapping.Wrap,
        Margin = new(0, 9, 0, 4),
    });

    private static TextBox TextField(Panel parent, string title)
    {
        var field = new TextBox { Height = 32 };
        var label = new TextBlock { Text = title, TextWrapping = TextWrapping.Wrap, Margin = new(0, 8, 0, 4) };
        AutomationProperties.SetLabeledBy(field, label);
        AutomationProperties.SetName(field, title);
        parent.Children.Add(label);
        parent.Children.Add(field);
        return field;
    }

    protected override void OnSourceInitialized(EventArgs e)
    {
        base.OnSourceInitialized(e);
        if (Owner is RoutineEditorWindow editor)
            foreach (var picker in Fields.Children.OfType<AppTargetPickerControl>())
                editor.ConnectPresetPicker(this, picker);
        DialogWindowHelper.ApplyOwnerOrMainWindowTheme(this);
    }

    private void Approve_Click(object sender, RoutedEventArgs e)
    {
        try
        {
            if (_routine != null)
            {
                var template = _routine;
                if (_headsetDisconnected)
                {
                    var headset = RequiredDevice((ComboBox)_fields[new(PresetSlotKind.Output, template.Triggers[0].Output)]);
                    var fallback = (ComboBox)_fields[new(PresetSlotKind.Output, template.Output)];
                    if (string.Equals(headset.Id, RequiredDevice(fallback).Id, StringComparison.OrdinalIgnoreCase))
                    {
                        Error.Text = _language["Routine_DifferentFallback"];
                        fallback.BringIntoView();
                        fallback.Focus();
                        return;
                    }
                }
                if (_optionalMicrophone?.SelectedIndex == 0)
                    template = template with { Input = 0 };
                Routine = template.Create(_name, slot => Required((TextBox)_fields[slot], trim: slot.Kind != PresetSlotKind.Network),
                    slot => RequiredDevice((ComboBox)_fields[slot]));
            }
            else
            {
                var selected = _controls.Where(row => row.Selected.IsChecked == true).ToList();
                if (selected.Count == 0 || selected.Count > _space)
                {
                    Error.Text = _language.FormatKey("Preset_Selection", _space);
                    if (_controls.Count > 0)
                    {
                        CheckBox target = selected.Count == 0 ? _controls[0].Selected : selected[Math.Max(0, _space)].Selected;
                        target.BringIntoView();
                        FocusManager.SetFocusedElement(this, target);
                    }
                    return;
                }
                Mappings = [.. selected.Select(row => row.Item.Create(
                    row.Application switch
                    {
                        ComboBox choices => RequiredGroup(choices),
                        TextBox field => Required(field),
                        _ => "",
                    },
                    row.Port == null ? "" : Required(row.Port)))];
            }
            DialogResult = true;
        }
        catch (InvalidDataException)
        {
            Error.Text = _language["Preset_Incomplete"];
        }
    }

    private static string RequiredGroup(ComboBox box)
    {
        if (box.SelectedItem is ComboBoxItem { Tag: string id }) return id;
        box.BringIntoView();
        box.Focus();
        throw new InvalidDataException();
    }

    private static CycleDevice RequiredDevice(ComboBox box)
    {
        if (box.SelectedItem is CycleDevice device) return device;
        box.BringIntoView();
        box.Focus();
        throw new InvalidDataException();
    }

    private static string Required(TextBox field, bool trim = true)
    {
        if (!string.IsNullOrWhiteSpace(field.Text)) return trim ? field.Text.Trim() : field.Text;
        field.BringIntoView();
        field.Focus();
        throw new InvalidDataException();
    }
}
