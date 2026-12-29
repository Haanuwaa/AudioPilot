using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Services.Browser;
using AudioPilot.Services.Routines;
using TitleMode = AudioPilot.Models.ApplicationTriggerTitleMatchMode;

namespace AudioPilot.ViewModels;

internal sealed partial class RoutineEditorViewModel
{
    private RoutineDeviceReference? _selectedRequiredDevice;
    private bool _requireDevice;
    private RoutineDeviceReference? _selectedRequiredInput;
    private bool _inputFirst;
    private RoutineDeviceActivity _selectedRequiredActivity = AnyMicrophone;
    internal static RoutineDeviceActivity AnyMicrophone { get; } = new();
    private static readonly RoutineDeviceActivity[] StandardActivityChoices =
    [
        AnyMicrophone, new() { DefaultOnly = true },
        new() { Playback = true }, new() { Playback = true, DefaultOnly = true },
    ];
    private bool _requiredNetworkConnected = true;
    private string _requiredApplicationPath = string.Empty;
    private string _requiredNetworkName = string.Empty;
    private bool _updatingDeviceChoices;
    public IReadOnlyList<RoutineDeviceReference> RoutineDeviceChoices { get; private set; } = [];
    public IReadOnlyList<RoutineDeviceReference> OutputRequirementChoices { get; private set; } = [];
    public IReadOnlyList<RoutineDeviceReference> InputRequirementChoices { get; private set; } = [];
    public IReadOnlyList<RoutineDeviceActivity> ActivityChoices { get; private set; } = StandardActivityChoices;
    public bool IsConditionsExpanded { get; set; }
    public RoutineDeviceReference? SelectedAvailabilityDevice
    {
        get => CurrentTriggerDraft.SelectedAvailabilityDevice;
        set => CurrentTriggerDraft.SelectedAvailabilityDevice = value;
    }
    public DeviceAvailabilityTransition DeviceTransition
    {
        get => CurrentTriggerDraft.DeviceTransition;
        set => CurrentTriggerDraft.DeviceTransition = value;
    }
    public bool RequireDevice
    {
        get => _requireDevice;
        set { if (_requireDevice == value) return; _requireDevice = value; OnPropertyChanged(); }
    }
    public static IReadOnlyList<string> DeviceRequirementStates { get; } = ["Available", "Unavailable", "Current default", "Communications default"];
    public static IReadOnlyList<string> MuteRequirementStates { get; } = ["Muted", "Unmuted"];
    public static IReadOnlyList<string> OptionalMuteRequirementStates { get; } = ["Any mute state", .. MuteRequirementStates];
    public static IReadOnlyList<string> WebsiteAudioStates { get; } = ["Playing audio", "Not playing audio"];
    public static IReadOnlyList<string> ApplicationRequirementStates { get; } =
    [
        "Running", "Not running", "Playing audio", "Not playing audio", "Recording audio",
        "Not recording audio", "In foreground", "Not in foreground",
    ];
    public static IReadOnlyList<string> NetworkRequirementStates { get; } = ["Connected", "Not connected"];
    public static IReadOnlyList<string> PowerRequirementStates { get; } = ["Plugged in", "On battery"];
    public static IReadOnlyList<string> ActivityRequirementStates { get; } = ["In use", "Not in use"];

    public int RequiredApplicationStateIndex
    {
        get;
        set
        {
            if (field == value || value < 0 || value >= ApplicationRequirementStates.Count) return;
            field = value;
            OnPropertyChanged();
            RaiseRawPropertyChanged(nameof(ShowForegroundTitle));
        }
    }

    public bool ShowForegroundTitle => RequiredApplicationStateIndex / 2 == (int)RoutineApplicationState.Foreground;
    public Func<LocalizationService, string> ForegroundTitleHint => localization =>
        localization[RequiredApplicationStateIndex % 2 == 0 ? "Routine_ForegroundTitleHint" : "Routine_NegativeForegroundTitleHint"];

    public string ForegroundTitlePattern
    {
        get;
        set
        {
            value ??= string.Empty;
            if (field == value) return;
            field = value;
            _invalidTitlePattern = null;
            OnPropertyChanged();
        }
    } = string.Empty;

    public int ForegroundTitleMatchIndex
    {
        get;
        set
        {
            if (value < 0 || value >= ApplicationTriggerTitleMatchModeOptions.Count || field == value) return;
            field = value;
            _invalidTitlePattern = null;
            OnPropertyChanged();
        }
    } = (int)TitleMode.Contains;

    // The preview, field validation and collapsed summary all read the same draft.
    private bool? _invalidTitlePattern;
    private bool InvalidForegroundTitle => ShowForegroundTitle &&
        (_invalidTitlePattern ??= !RoutineTitleMatcher.TryPrepare(ForegroundTitlePattern.Trim(), (TitleMode)ForegroundTitleMatchIndex, out _));

    public int RequiredNetworkStateIndex
    {
        get => _requiredNetworkConnected ? 0 : 1;
        set { bool connected = value != 1; if (_requiredNetworkConnected == connected) return; _requiredNetworkConnected = connected; OnPropertyChanged(); }
    }
    public int RequiredDeviceStateIndex
    {
        get;
        set
        {
            if (field == value || value < 0 || value >= DeviceRequirementStates.Count) return;
            field = value;
            OnPropertyChanged();
            RaiseRawPropertyChanged(nameof(CanCheckOutputMute));
        }
    }
    public int RequiredInputStateIndex
    {
        get;
        set
        {
            if (field == value || value < 0 || value >= DeviceRequirementStates.Count) return;
            field = value;
            OnPropertyChanged();
            RaiseRawPropertyChanged(nameof(CanCheckInputMute));
        }
    }
    public bool CanCheckOutputMute => RequiredDeviceStateIndex != 1;
    public bool CanCheckInputMute => RequiredInputStateIndex != 1;
    public int RequiredDeviceMuteIndex
    {
        get;
        set { if (field == value || value is < 0 or > 2) return; field = value; OnPropertyChanged(); }
    }
    public int RequiredInputMuteIndex
    {
        get;
        set { if (field == value || value is < 0 or > 2) return; field = value; OnPropertyChanged(); }
    }
    public bool RequireDefaultOutputMute
    {
        get;
        set { if (field == value) return; field = value; OnPropertyChanged(); }
    }
    public bool RequireDefaultInputMute
    {
        get;
        set { if (field == value) return; field = value; OnPropertyChanged(); }
    }
    public int DefaultOutputMuteIndex
    {
        get;
        set { if (field == value || value is < 0 or > 1) return; field = value; OnPropertyChanged(); }
    }
    public int DefaultInputMuteIndex
    {
        get;
        set { if (field == value || value is < 0 or > 1) return; field = value; OnPropertyChanged(); }
    }
    public bool RequireWebsite
    {
        get;
        set { if (field == value) return; field = value; OnPropertyChanged(); }
    }
    public string RequiredWebsite
    {
        get;
        set { if (field == value) return; field = value ?? string.Empty; OnPropertyChanged(); }
    } = string.Empty;
    public int RequiredWebsiteStateIndex
    {
        get;
        set { if (field == value || value is < 0 or > 1) return; field = value; OnPropertyChanged(); }
    }
    private string NormalizedWebsite => RequiredWebsite.Trim().ToLowerInvariant();
    private bool InvalidRequiredWebsite => RequireWebsite && !BrowserHub.IsValidSite(NormalizedWebsite);

    private string? ConflictingDefaultMuteField =>
        RequireDefaultOutputMute && RequireDevice && RequiredDeviceStateIndex == 2 &&
            RequiredDeviceMuteIndex != 0 && RequiredDeviceMuteIndex != DefaultOutputMuteIndex + 1 ? "DefaultOutputMute"
        : RequireDefaultInputMute && RequireInputDevice && RequiredInputStateIndex == 2 &&
            RequiredInputMuteIndex != 0 && RequiredInputMuteIndex != DefaultInputMuteIndex + 1 ? "DefaultInputMute" : null;

    public bool RequireInputDevice
    {
        get;
        set { if (field == value) return; field = value; OnPropertyChanged(); }
    }
    public bool RequireActivity
    {
        get;
        set { if (field == value) return; field = value; OnPropertyChanged(); }
    }
    public static IReadOnlyList<ObsRequirement> ObsRequirements { get; } = Enum.GetValues<ObsRequirement>();
    public bool RequireObs
    {
        get;
        set { if (field == value) return; field = value; OnPropertyChanged(); }
    }
    public ObsRequirement RequiredObs
    {
        get;
        set { if (field == value) return; field = value; OnPropertyChanged(); }
    }
    public bool RequirePower
    {
        get;
        set { if (field == value) return; field = value; OnPropertyChanged(); }
    }
    public int RequiredPowerIndex
    {
        get;
        set { if (field == value || value is < 0 or > 1) return; field = value; OnPropertyChanged(); }
    }
    public int RequiredActivityStateIndex
    {
        get;
        set { if (field == value || value is < 0 or > 1) return; field = value; OnPropertyChanged(); }
    }
    public RoutineDeviceReference? SelectedRequiredInput
    {
        get => _selectedRequiredInput;
        set { if (_updatingDeviceChoices || value == _selectedRequiredInput) return; _selectedRequiredInput = value; OnPropertyChanged(); }
    }
    public RoutineDeviceActivity SelectedRequiredActivity
    {
        get => _selectedRequiredActivity;
        set { if (_updatingDeviceChoices || value == null || value == _selectedRequiredActivity) return; _selectedRequiredActivity = value; OnPropertyChanged(); }
    }
    private bool MissingRequiredApplication => RequiredApplicationStateIndex != 0 && string.IsNullOrWhiteSpace(RequiredApplicationPath);
    internal bool InputRequirementFirst => RequireInputDevice && (!RequireDevice || _inputFirst);
    private bool MissingRequiredDevice => RequireDevice && SelectedRequiredDevice == null || RequireInputDevice && SelectedRequiredInput == null;

    public RoutineDeviceReference? SelectedRequiredDevice
    {
        get => _selectedRequiredDevice;
        set { if (_updatingDeviceChoices || _selectedRequiredDevice == value) return; _selectedRequiredDevice = value; OnPropertyChanged(); }
    }
    public string RequiredApplicationPath
    {
        get => _requiredApplicationPath;
        set
        {
            if (_requiredApplicationPath == value) return;
            _requiredApplicationPath = value ?? string.Empty;
            OnPropertyChanged();
            OnPropertyChanged(nameof(ResolvedRequiredApplicationName));
            OnPropertyChanged(nameof(HasResolvedRequiredApplication));
        }
    }
    private string? _selectedRequiredNetworkName;
    public string? SelectedRequiredNetworkName
    {
        get => _selectedRequiredNetworkName;
        set
        {
            if (_updatingNetworkChoices || _selectedRequiredNetworkName == value) return;
            _selectedRequiredNetworkName = value;
            OnPropertyChanged();
            if (!string.IsNullOrWhiteSpace(value)) RequiredNetworkName = value;
        }
    }
    private void SyncSelectedRequiredNetworkName()
    {
        string? match = AvailableNetworkNames.FirstOrDefault(name => string.Equals(name, RequiredNetworkName, StringComparison.Ordinal));
        if (_selectedRequiredNetworkName == match) return;
        _selectedRequiredNetworkName = match;
        OnPropertyChanged(nameof(SelectedRequiredNetworkName));
    }
    public string RequiredNetworkName
    {
        get => _requiredNetworkName;
        set { if (_updatingNetworkChoices || _requiredNetworkName == value) return; _requiredNetworkName = value ?? string.Empty; OnPropertyChanged(); SyncSelectedRequiredNetworkName(); }
    }

    private void LoadRequirements(RoutineConditions? conditions)
    {
        // Keep the original order when an imported pair has the microphone first.
        _inputFirst = conditions?.Device is { Playback: false };
        _selectedRequiredDevice = _inputFirst ? conditions?.SecondDevice : conditions?.Device;
        _selectedRequiredInput = _inputFirst ? conditions?.Device : conditions?.SecondDevice;
        _requireDevice = _selectedRequiredDevice != null;
        RequireInputDevice = _selectedRequiredInput != null;
        int first = conditions?.DeviceMustBeCommunicationsDefault == true ? 3 : conditions?.DeviceMustBeDefault == true ? 2 : conditions?.DeviceAvailable == false ? 1 : 0;
        int second = conditions?.SecondDeviceMustBeCommunicationsDefault == true ? 3 : conditions?.SecondDeviceMustBeDefault == true ? 2 : conditions?.SecondDeviceAvailable == false ? 1 : 0;
        RequiredDeviceStateIndex = _inputFirst ? second : first;
        RequiredInputStateIndex = _inputFirst ? first : second;
        RequiredDeviceMuteIndex = MuteIndex(_inputFirst ? conditions?.SecondDeviceMuted : conditions?.DeviceMuted);
        RequiredInputMuteIndex = MuteIndex(_inputFirst ? conditions?.DeviceMuted : conditions?.SecondDeviceMuted);
        RequireDefaultOutputMute = conditions?.DefaultOutputMuted != null;
        RequireDefaultInputMute = conditions?.DefaultInputMuted != null;
        DefaultOutputMuteIndex = conditions?.DefaultOutputMuted == false ? 1 : 0;
        DefaultInputMuteIndex = conditions?.DefaultInputMuted == false ? 1 : 0;
        RequireWebsite = conditions?.Website != null;
        RequiredWebsite = conditions?.Website ?? string.Empty;
        RequiredWebsiteStateIndex = conditions?.WebsiteAudioRequired == false ? 1 : 0;
        _selectedRequiredActivity = conditions?.Activity ?? AnyMicrophone;
        RequireActivity = conditions?.Activity != null;
        RequiredActivityStateIndex = conditions?.ActivityRequired == false ? 1 : 0;
        RequireObs = conditions?.Obs != null;
        RequiredObs = conditions?.Obs ?? ObsRequirement.Streaming;
        RequirePower = conditions is { PowerSource: not RoutinePowerSource.Any };
        RequiredPowerIndex = conditions?.PowerSource == RoutinePowerSource.Battery ? 1 : 0;
        RequiredApplicationStateIndex = 2 * (int)(conditions?.ApplicationState ?? RoutineApplicationState.Running)
            + (conditions?.ApplicationStateRequired == false ? 1 : 0);
        ForegroundTitlePattern = conditions?.ForegroundTitlePattern ?? string.Empty;
        ForegroundTitleMatchIndex = conditions != null && Enum.IsDefined(conditions.ForegroundTitleMatchMode)
            ? (int)conditions.ForegroundTitleMatchMode : (int)TitleMode.Contains;
        _requiredNetworkConnected = conditions?.NetworkMustBeConnected ?? true;

        static int MuteIndex(bool? muted) => muted switch { true => 1, false => 2, null => 0 };
    }

    private RoutineConditions BuildConditions()
    {
        var output = RequireDevice ? SelectedRequiredDevice ?? new RoutineDeviceReference() : null;
        var input = RequireInputDevice ? SelectedRequiredInput ?? new RoutineDeviceReference { Playback = false } : null;
        // An unavailable endpoint has no observable mute state. Retain the draft choice only.
        bool? outputMute = output != null && CanCheckOutputMute && RequiredDeviceMuteIndex > 0 ? RequiredDeviceMuteIndex == 1 : null;
        bool? inputMute = input != null && CanCheckInputMute && RequiredInputMuteIndex > 0 ? RequiredInputMuteIndex == 1 : null;
        bool inputFirst = InputRequirementFirst;
        string title = ShowForegroundTitle ? ForegroundTitlePattern.Trim() : string.Empty;
        int first = inputFirst ? RequiredInputStateIndex : RequireDevice ? RequiredDeviceStateIndex : 0;
        int second = input != null && output != null ? inputFirst ? RequiredDeviceStateIndex : RequiredInputStateIndex : 0;
        return new()
        {
            TimeWindow = RequireTimeWindow ? BuildTimeWindow() : null,
            Device = inputFirst ? input : output,
            DeviceAvailable = first != 1,
            DeviceMustBeDefault = first == 2,
            DeviceMustBeCommunicationsDefault = first == 3,
            DeviceMuted = inputFirst ? inputMute : outputMute,
            SecondDevice = inputFirst ? output : input,
            SecondDeviceAvailable = second != 1,
            SecondDeviceMustBeDefault = second == 2,
            SecondDeviceMustBeCommunicationsDefault = second == 3,
            SecondDeviceMuted = inputFirst ? outputMute : inputMute,
            DefaultOutputMuted = RequireDefaultOutputMute ? DefaultOutputMuteIndex == 0 : null,
            DefaultInputMuted = RequireDefaultInputMute ? DefaultInputMuteIndex == 0 : null,
            Website = RequireWebsite ? NormalizedWebsite : null,
            WebsiteAudioRequired = !RequireWebsite || RequiredWebsiteStateIndex == 0,
            Activity = RequireActivity ? SelectedRequiredActivity : null,
            ActivityRequired = !RequireActivity || RequiredActivityStateIndex == 0,
            Obs = RequireObs ? RequiredObs : null,
            PowerSource = !RequirePower ? RoutinePowerSource.Any : RequiredPowerIndex == 0 ? RoutinePowerSource.PluggedIn : RoutinePowerSource.Battery,
            ApplicationPath = AudioPilot.Helpers.RoutineTriggerPathHelper.NormalizeTriggerTarget(RequiredApplicationPath),
            ApplicationState = (RoutineApplicationState)(RequiredApplicationStateIndex / 2),
            ApplicationStateRequired = RequiredApplicationStateIndex % 2 == 0,
            ForegroundTitlePattern = title,
            ForegroundTitleMatchMode = title.Length == 0 ? TitleMode.Contains : (TitleMode)ForegroundTitleMatchIndex,
            ConnectedNetwork = RequiredNetworkName,
            NetworkMustBeConnected = _requiredNetworkConnected || string.IsNullOrWhiteSpace(RequiredNetworkName),
        };
    }

    private void RefreshRoutineDeviceChoices()
    {
        var devices = _sourceOutputDevices.Select(static device => new RoutineDeviceReference { Id = device.Id, StableId = device.StableId, Name = device.Name })
            .Concat(_sourceInputDevices.Select(static device => new RoutineDeviceReference { Id = device.Id, StableId = device.StableId, Name = device.Name, Playback = false })).ToList();
        int selected = IncludeSelection(_selectedTriggerDraft?.SelectedAvailabilityDevice);
        int active = IncludeSelection(_activeTriggerDraft?.SelectedAvailabilityDevice);
        int required = IncludeSelection(_selectedRequiredDevice);
        int requiredInput = IncludeSelection(_selectedRequiredInput);
        int conditionActivity = IncludeSelection(_selectedRequiredActivity.Device);
        int selectedActivity = IncludeSelection(_selectedTriggerDraft?.SelectedActivity.Device);
        int activeActivity = IncludeSelection(_activeTriggerDraft?.SelectedActivity.Device);
        _selectedRequiredDevice = required < 0 ? null : devices[required];
        _selectedRequiredInput = requiredInput < 0 ? null : devices[requiredInput];
        bool wasLoadingTrigger = _loadingTrigger;
        _updatingDeviceChoices = true;
        _loadingTrigger = true;
        try
        {
            RoutineDeviceChoices = devices;
            OutputRequirementChoices = devices.FindAll(static d => d.Playback);
            InputRequirementChoices = devices.FindAll(static d => !d.Playback);
            ActivityChoices = [.. StandardActivityChoices, .. devices.Select(static d => new RoutineDeviceActivity { Device = d, Playback = d.Playback })];
            _selectedRequiredActivity = ResolveActivity(conditionActivity, _selectedRequiredActivity);
            RaiseRawPropertyChanged(nameof(OutputRequirementChoices));
            RaiseRawPropertyChanged(nameof(InputRequirementChoices));
            RaiseRawPropertyChanged(nameof(ActivityChoices));
            RaiseRawPropertyChanged(nameof(SelectedRequiredActivity));
            RaiseRawPropertyChanged(nameof(SelectedRequiredInput));
            RaiseRawPropertyChanged(nameof(RoutineDeviceChoices));
            RaiseRawPropertyChanged(nameof(SelectedRequiredDevice));
            _selectedTriggerDraft?.NotifyDeviceChoicesUpdated(selected < 0 ? null : devices[selected],
                ResolveActivity(selectedActivity, _selectedTriggerDraft.SelectedActivity));
            _activeTriggerDraft?.NotifyDeviceChoicesUpdated(active < 0 ? null : devices[active],
                ResolveActivity(activeActivity, _activeTriggerDraft.SelectedActivity));
        }
        finally
        {
            _loadingTrigger = wasLoadingTrigger;
            _updatingDeviceChoices = false;
        }

        RoutineDeviceActivity ResolveActivity(int index, RoutineDeviceActivity current) =>
            index < 0 ? current : ActivityChoices[StandardActivityChoices.Length + index];

        int IncludeSelection(RoutineDeviceReference? choice)
        {
            if (choice == null) return -1;
            // A rename must not create a second entry. Keep disconnected targets available
            // for editing and preserve a known stable ID when Windows omits it on refresh.
            for (int i = 0; i < devices.Count; i++)
            {
                var device = devices[i];
                if (device.Playback != choice.Playback) continue;
                if (string.IsNullOrWhiteSpace(choice.Id) ? device != choice
                    : !string.Equals(device.Id, choice.Id, StringComparison.OrdinalIgnoreCase)) continue;
                if (string.IsNullOrEmpty(device.StableId) && !string.IsNullOrEmpty(choice.StableId))
                    devices[i] = device with { StableId = choice.StableId };
                return i;
            }
            devices.Add(choice);
            return devices.Count - 1;
        }
    }
}
