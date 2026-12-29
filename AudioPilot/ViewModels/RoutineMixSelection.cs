using System.ComponentModel;
using System.Windows.Media;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Services.Routines;

namespace AudioPilot.ViewModels;

internal sealed class MixChoice(string label, bool available, Action changed, bool selected = false)
    : INotifyPropertyChanged
{
    private readonly Action<AudioRoutine>? _applyDevice;

    internal MixChoice(string label, Action<AudioRoutine> applyDevice, Action changed)
        : this(label, true, changed) => _applyDevice = applyDevice;

    public string Label { get; } = label;
    public bool Available => available;
    public bool Selected
    {
        get;
        set
        {
            if (!Available || field == value) return;
            field = value;
            PropertyChanged?.Invoke(this, new(nameof(Selected)));
            changed();
        }
    } = selected && available;

    internal void Apply(AudioRoutine draft)
    {
        if (Selected) _applyDevice?.Invoke(draft);
    }

    public event PropertyChangedEventHandler? PropertyChanged;
}

internal sealed class RoutineMixSelection : INotifyPropertyChanged
{
    internal sealed class Row(string name, RoutineMixApp app, MixChoice volume, MixChoice mute, MixChoice output) : INotifyPropertyChanged
    {
        public string Name { get; } = name;
        public RoutineMixApp App { get; } = app;
        public MixChoice Volume { get; } = volume;
        public MixChoice Mute { get; } = mute;
        public MixChoice Output { get; } = output;
        public string OutputName => $"{Name} · {Output.Label}";
        public ImageSource? Icon
        {
            get;
            internal set
            {
                if (field == value) return;
                field = value;
                PropertyChanged?.Invoke(this, new(nameof(Icon)));
            }
        }
        public event PropertyChangedEventHandler? PropertyChanged;
        public string VolumeName => $"{Name} · {Volume.Label}";
        public string MuteName => $"{Name} · {Mute.Label}";
        internal bool Selected => Volume.Selected || Mute.Selected || Output.Selected;
    }

    private readonly LocalizationService _language;
    private readonly bool _canSelectAll;
    private bool _selecting;

    internal RoutineMixSelection(RoutineMixSnapshot snapshot, RoutineAudioSetupSnapshot? setup, LocalizationService language)
    {
        _language = language;
        Skipped = snapshot.Skipped || setup == null;
        _canSelectAll = snapshot.Apps.Count(app => app.Volume.HasValue || app.Muted.HasValue) is > 0 and <= AudioRoutine.MaxAppAudioRules;
        List<Row> rows = [with(snapshot.Apps.Count)];
        foreach (var app in snapshot.Apps)
        {
            var volume = new MixChoice(app.Volume is decimal level ? VolumePercent.Format(level) + "%" : language["Mix_Different"],
                app.Volume.HasValue, Update, _canSelectAll);
            var mute = new MixChoice(app.Muted is bool muted ? language[muted ? "Ui_MutedStatus" : "Ui_UnmutedStatus"] : language["Mix_Different"],
                app.Muted.HasValue, Update, _canSelectAll);
            var output = new MixChoice(app.Output?.FormatDisplayName(language) ?? string.Empty, app.Output != null, Update);
            rows.Add(new(RoutineTriggerPathHelper.GetTriggerDisplayName(app.Target, language), app, volume, mute, output));
        }
        Apps = [.. rows.OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase)];
        AppCount = Apps.Count(row => row.Selected);
        HasMixed = Apps.Any(row => !row.Volume.Available || !row.Mute.Available);
        OutputsSkipped = Apps.Any(row => row.App.OutputSkipped);
        if (setup != null) AddDeviceChoices(setup);
    }

    public IReadOnlyList<Row> Apps { get; }
    public List<MixChoice> Devices { get; } = [];
    public bool HasApps => Apps.Count > 0;
    internal bool HasSelectableApps => Apps.Any(row => row.App.CanSelect);
    public bool HasDevices => Devices.Count > 0;
    public bool HasMixed { get; }
    public bool OutputsSkipped { get; }
    public bool Skipped { get; }
    internal int AppCount { get; private set; }
    public string DeviceCount => $"{Devices.Count(choice => choice.Selected)} / {Devices.Count}";
    public string CountLabel => _language.FormatKey("Mix_Count", AppCount, AudioRoutine.MaxAppAudioRules);
    public bool TooMany => AppCount > AudioRoutine.MaxAppAudioRules;
    public string Limit => _language.FormatKey("Validation_RoutineAppAudioRulesLimitGuidance", AudioRoutine.MaxAppAudioRules);
    public bool CanContinue => !TooMany && (AppCount > 0 || Devices.Exists(choice => choice.Selected));
    public bool CanToggle => _canSelectAll || AppCount != 0;
    public string ToggleLabel => _language[AppCount == 0 ? "Message_ClickToSelectAllApps" : "Ui_Clear"];

    internal void ToggleApps()
    {
        bool select = AppCount == 0;
        if (select && !_canSelectAll) return;
        _selecting = true;
        foreach (Row row in Apps)
        {
            row.Volume.Selected = select;
            row.Mute.Selected = select;
            if (!select) row.Output.Selected = false;
        }
        _selecting = false;
        Update();
    }

    internal AudioRoutine? CreateDraft(string name)
    {
        if (!CanContinue) return null;
        var draft = new AudioRoutine { Name = name, Enabled = true };
        List<RoutineAppAudioRule> rules = [];
        foreach (Row row in Apps)
        {
            if (!row.Selected) continue;
            RoutineMixApp app = row.App;
            rules.Add(new()
            {
                AppPath = app.Target,
                Output = row.Output.Selected ? app.Output : null,
                VolumePercent = row.Volume.Selected ? app.Volume : null,
                MuteAction = !row.Mute.Selected ? RoutineMuteAction.Unchanged
                    : app.Muted == true ? RoutineMuteAction.Mute : RoutineMuteAction.Unmute,
            });
        }
        draft.AppAudioRules = rules;
        foreach (MixChoice device in Devices) device.Apply(draft);
        return draft;
    }

    private void AddDeviceChoices(RoutineAudioSetupSnapshot setup)
    {
        if (!string.IsNullOrWhiteSpace(setup.OutputDeviceId))
            Devices.Add(new(_language.FormatKey("Routine_Output", setup.OutputDeviceName), draft =>
            {
                draft.OutputDeviceId = setup.OutputDeviceId;
                draft.OutputDeviceName = setup.OutputDeviceName ?? string.Empty;
                draft.OutputDeviceStableId = setup.OutputDeviceStableId;
            }, Update));
        if (!string.IsNullOrWhiteSpace(setup.InputDeviceId))
            Devices.Add(new(_language.FormatKey("Routine_Input", setup.InputDeviceName), draft =>
            {
                draft.InputDeviceId = setup.InputDeviceId;
                draft.InputDeviceName = setup.InputDeviceName ?? string.Empty;
                draft.InputDeviceStableId = setup.InputDeviceStableId;
            }, Update));
        if (!string.IsNullOrWhiteSpace(setup.CommunicationsOutputDeviceId))
            Devices.Add(new(_language.FormatKey("Routine_CommsOutput", setup.CommunicationsOutputDeviceName),
                draft => draft.CommunicationsOutput = new()
                {
                    Playback = true,
                    Id = setup.CommunicationsOutputDeviceId,
                    Name = setup.CommunicationsOutputDeviceName ?? string.Empty,
                    StableId = setup.CommunicationsOutputDeviceStableId,
                }, Update));
        if (!string.IsNullOrWhiteSpace(setup.CommunicationsInputDeviceId))
            Devices.Add(new(_language.FormatKey("Routine_CommsInput", setup.CommunicationsInputDeviceName),
                draft => draft.CommunicationsInput = new()
                {
                    Playback = false,
                    Id = setup.CommunicationsInputDeviceId,
                    Name = setup.CommunicationsInputDeviceName ?? string.Empty,
                    StableId = setup.CommunicationsInputDeviceStableId,
                }, Update));
        if (setup.OutputVolumePercent is decimal output)
            Devices.Add(new($"{_language["Ui_OutputVolume"]} · {VolumePercent.Format(output)}%", draft => draft.OutputVolumePercent = output, Update));
        if (setup.InputVolumePercent is decimal input)
            Devices.Add(new($"{_language["Ui_InputVolume"]} · {VolumePercent.Format(input)}%", draft => draft.InputVolumePercent = input, Update));
        if (setup.OutputMuteAction != RoutineMuteAction.Unchanged)
            Devices.Add(new(_language.FormatKey("Routine_Output", _language.FormatValue(setup.OutputMuteAction)),
                draft => draft.OutputMuteAction = setup.OutputMuteAction, Update));
        if (setup.InputMuteAction != RoutineMuteAction.Unchanged)
            Devices.Add(new(_language.FormatKey("Routine_Input", _language.FormatValue(setup.InputMuteAction)),
                draft => draft.InputMuteAction = setup.InputMuteAction, Update));
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    private void Update()
    {
        if (_selecting) return;
        AppCount = Apps.Count(row => row.Selected);
        PropertyChanged?.Invoke(this, new(nameof(DeviceCount)));
        PropertyChanged?.Invoke(this, new(nameof(CountLabel)));
        PropertyChanged?.Invoke(this, new(nameof(CanContinue)));
        PropertyChanged?.Invoke(this, new(nameof(TooMany)));
        PropertyChanged?.Invoke(this, new(nameof(ToggleLabel)));
        PropertyChanged?.Invoke(this, new(nameof(CanToggle)));
    }
}
