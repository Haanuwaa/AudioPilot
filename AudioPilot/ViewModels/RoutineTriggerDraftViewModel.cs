using System.Collections.ObjectModel;
using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Windows.Input;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Services.Browser;
using AudioPilot.Services.Routines;

namespace AudioPilot.ViewModels;

public enum DaySelectionPreset
{
    EveryDay,
    Weekdays,
    Weekends,
}

internal sealed partial class RoutineTriggerDraftViewModel : INotifyPropertyChanged
{
    internal sealed record TriggerModeOption(string Label, string Group);

    public static IReadOnlyList<TriggerModeOption> TriggerModeChoices { get; } =
    [
        new("Application", "Applications and audio"),
        new("Device change", "Applications and audio"),
        new("Audio device activity", "Applications and audio"),
        new("OBS Studio", "Applications and audio"),
        new("Steam Big Picture", "Applications and audio"),
        new("Scheduled", "Time and environment"),
        new("Network", "Time and environment"),
        new("Power source", "Time and environment"),
        new("AudioPilot startup", "System events"),
        new("Windows lock", "System events"),
        new("Windows unlock", "System events"),
        new("Resume from sleep", "System events"),
    ];

    internal static readonly IReadOnlyList<string> AutomaticTriggerModeLabels = [.. TriggerModeChoices.Select(option => option.Label)];

    internal static readonly List<string> ApplicationTriggerModeLabels =
    [
        "When application launches",
        "When application window is focused",
        "When application exits",
        "While application plays audio",
        "While application records audio",
        "While a website plays audio",
    ];

    internal static readonly List<string> ApplicationTriggerTitleMatchModeLabels =
    [
        "Exact match (e.g., 'My App Window')",
        "Contains (e.g., 'Chrome')",
        "Wildcard (e.g., '* - Google Chrome')",
        "Regex (e.g., '.*Chrome.*')",
    ];

    private static readonly DayOfWeek[] s_allDays =
    [
        DayOfWeek.Sunday,
        DayOfWeek.Monday,
        DayOfWeek.Tuesday,
        DayOfWeek.Wednesday,
        DayOfWeek.Thursday,
        DayOfWeek.Friday,
        DayOfWeek.Saturday,
    ];

    private readonly RoutineEditorViewModel _owner;
    private readonly bool _isNewTrigger;
    private string _selectedTriggerMode = "Manual";
    private string _triggerAppPath = string.Empty;
    private ApplicationTriggerMode _applicationTriggerMode = ApplicationTriggerMode.AppLaunch;
    private string _applicationTriggerTitlePattern = string.Empty;
    private ApplicationTriggerTitleMatchMode _applicationTriggerTitleMatchMode = ApplicationTriggerTitleMatchMode.Contains;
    private TimeOnly _scheduleTime = new(12, 0);
    private int _scheduleHour = 12;
    private int _scheduleMinute;
    private string _scheduleAmPm = "PM";
    private HashSet<DayOfWeek> _scheduleDays = [];
    private string _scheduleTimeZoneId;
    private bool _notifyBeforeScheduledRun;
    private string _triggerNetworkName = string.Empty;
    private string? _selectedAvailableNetworkName;
    private NetworkTriggerDirection _networkTriggerDirection = NetworkTriggerDirection.Connect;
    private RoutineDeviceReference? _selectedAvailabilityDevice;
    private DeviceAvailabilityTransition _deviceTransition = DeviceAvailabilityTransition.Both;
    private bool _updatingNetworkChoices;
    private bool _updatingDeviceChoices;
    private LocalizedText? _errorText;

    internal RoutineTriggerDraftViewModel(
        RoutineEditorViewModel owner,
        string scheduleTimeZoneId,
        bool isNewTrigger = false)
    {
        _owner = owner;
        _isNewTrigger = isNewTrigger;
        _scheduleTimeZoneId = string.IsNullOrWhiteSpace(scheduleTimeZoneId) ? TimeZoneInfo.Local.Id : scheduleTimeZoneId;
        UpdateScheduleComponentsFromTime(notify: false);
    }

    public event PropertyChangedEventHandler? PropertyChanged;

    public string TriggerEditorHeading => _isNewTrigger ? "New trigger" : "Edit trigger";
    public string TriggerEditorConfirmText => _isNewTrigger ? "Add trigger" : "Save trigger";

    public static IReadOnlyList<string> ApplicationTriggerModeOptions => ApplicationTriggerModeLabels;
    public static IReadOnlyList<string> ApplicationTriggerTitleMatchModeOptions => ApplicationTriggerTitleMatchModeLabels;
    private static readonly DeviceAvailabilityTransition[] DeviceTransitions = Enum.GetValues<DeviceAvailabilityTransition>();

    public static IReadOnlyList<KeyValuePair<NetworkTriggerDirection, string>> NetworkTriggerDirectionOptions =>
    [
        new KeyValuePair<NetworkTriggerDirection, string>(NetworkTriggerDirection.Connect, "Connect to specific network"),
        new KeyValuePair<NetworkTriggerDirection, string>(NetworkTriggerDirection.Disconnect, "Disconnect from network"),
        new KeyValuePair<NetworkTriggerDirection, string>(NetworkTriggerDirection.Both, "Both connect and disconnect"),
    ];

    public IReadOnlyList<string> HourOptions => _owner.HourOptions;
    public IReadOnlyList<string> MinuteOptions => _owner.MinuteOptions;
    public IReadOnlyList<string> AmPmOptions => _owner.AmPmOptions;
    public bool Is24HourFormat => _owner.Is24HourFormat;
    public IReadOnlyList<ScheduleTimeZoneOption> AvailableTimeZones => _owner.AvailableTimeZones;
    public ObservableCollection<string> AvailableNetworkNames => _owner.AvailableNetworkNames;
    public bool IsScanningNetworks => _owner.IsScanningNetworks;
    public string NetworkDiscoveryWarning => _owner.NetworkDiscoveryWarning;
    public ICommand RefreshNetworksCommand => _owner.RefreshNetworksCommand;
    public IReadOnlyList<RoutineDeviceReference> RoutineDeviceChoices => _owner.RoutineDeviceChoices;

    public string? TriggerEditorError => _errorText is { } message ? LocalizationService.English.Format(message) : null;
    public LocalizedText? TriggerEditorErrorText => _errorText;

    public string SelectedTriggerMode
    {
        get => _selectedTriggerMode;
        set
        {
            string normalized = string.IsNullOrWhiteSpace(value) ? "Manual" : value.Trim();
            if (_selectedTriggerMode == normalized)
            {
                return;
            }

            _selectedTriggerMode = normalized;
            ClearErrorIfSet();
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsHotkeyTriggerSelected));
            OnPropertyChanged(nameof(IsApplicationTriggerSelected));
            OnPropertyChanged(nameof(IsAudioPilotStartupTriggerSelected));
            OnPropertyChanged(nameof(IsDeviceChangeTriggerSelected));
            OnPropertyChanged(nameof(IsSteamBigPictureTriggerSelected));
            OnPropertyChanged(nameof(IsDeviceAvailabilityTriggerSelected));
            OnPropertyChanged(nameof(IsSystemEventTriggerSelected));
            OnPropertyChanged(nameof(SystemEventTriggerDescription));
            OnPropertyChanged(nameof(IsScheduledTriggerSelected));
            OnPropertyChanged(nameof(IsDeviceActivityTriggerSelected));
            OnPropertyChanged(nameof(IsObsTriggerSelected));
            OnPropertyChanged(nameof(IsPowerSourceTriggerSelected));
            OnPropertyChanged(nameof(IsNetworkTriggerSelected));
            OnPropertyChanged(nameof(IsStateful));
            OnPropertyChanged(nameof(HasResolvedTriggerAppTarget));
            OnPropertyChanged(nameof(ResolvedTriggerAppTargetDisplayName));
            OnPropertyChanged(nameof(ShowApplicationTriggerPathInput));
            OnPropertyChanged(nameof(IsWebsiteSelected));
            OnPropertyChanged(nameof(ApplicationTriggerLifetimeDescription));
            NotifySignalVisibility();
            OnPropertyChanged(nameof(IsAppLaunchModeSelected));
            OnPropertyChanged(nameof(IsProcessFocusModeSelected));
            OnPropertyChanged(nameof(ShowApplicationTriggerTitlePatternInput));

            if (IsNetworkTriggerSelected)
            {
                _owner.EnsureNetworkListForTrigger(this);
            }
        }
    }

    public bool IsHotkeyTriggerSelected => string.Equals(SelectedTriggerMode, "Manual", StringComparison.Ordinal);
    public bool IsApplicationTriggerSelected => string.Equals(SelectedTriggerMode, "Application", StringComparison.Ordinal);
    public bool IsAudioPilotStartupTriggerSelected => string.Equals(SelectedTriggerMode, "AudioPilot startup", StringComparison.Ordinal);
    public bool IsDeviceChangeTriggerSelected => string.Equals(SelectedTriggerMode, "Device change", StringComparison.Ordinal);
    public bool IsScheduledTriggerSelected => string.Equals(SelectedTriggerMode, "Scheduled", StringComparison.Ordinal);
    public bool IsNetworkTriggerSelected => string.Equals(SelectedTriggerMode, "Network", StringComparison.Ordinal);
    public bool IsSteamBigPictureTriggerSelected => string.Equals(SelectedTriggerMode, "Steam Big Picture", StringComparison.Ordinal);
    public bool IsDeviceAvailabilityTriggerSelected => IsDeviceChangeTriggerSelected && _selectedScope == null;
    public bool IsSystemEventTriggerSelected => SelectedTriggerMode == "Windows unlock"
        || SelectedTriggerMode == "Resume from sleep"
        || SelectedTriggerMode == "Windows lock";

    public Func<LocalizationService, string> SystemEventTriggerDescription => SelectedTriggerMode switch
    {
        "Windows unlock" => static text => text["Ui_RunsWhenYouUnlockWindowsUnlockAnd"],
        "Windows lock" => static text => text["Ui_RunsWhenYouLockWindows"],
        _ => static text => text["Ui_RunsAfterWindowsResumesAndAudioRecovery"],
    };

    public bool IsAppLaunchModeSelected => IsApplicationTriggerSelected && _applicationTriggerMode == ApplicationTriggerMode.AppLaunch;
    public bool IsProcessFocusModeSelected => IsApplicationTriggerSelected && _applicationTriggerMode == ApplicationTriggerMode.ProcessFocus;
    public bool IsStateful => RoutineTrigger.IsStatefulMode(TriggerKind, _applicationTriggerMode, IsScheduleRange ? ScheduleEnd : null);
    public bool IsWebsiteSelected => IsApplicationTriggerSelected && _applicationTriggerMode == ApplicationTriggerMode.WebsiteActive;
    public string Website
    {
        get;
        set
        {
            if (field == value) return;
            field = value ?? string.Empty;
            ClearErrorIfSet();
            OnPropertyChanged();
        }
    } = string.Empty;

    public bool ShowApplicationTriggerPathInput => IsApplicationTriggerSelected && !IsWebsiteSelected &&
        (!ShowSpeechSettings || SpeechSourceIndex != (int)SpeechSource.Microphone);
    public bool ShowApplicationTriggerTitlePatternInput => IsProcessFocusModeSelected;

    public string TriggerAppPath
    {
        get => _triggerAppPath;
        set
        {
            string updatedValue = value ?? string.Empty;
            if (_triggerAppPath == updatedValue)
            {
                return;
            }

            _triggerAppPath = updatedValue;
            ClearErrorIfSet();
            OnPropertyChanged();
            OnPropertyChanged(nameof(HasResolvedTriggerAppTarget));
            OnPropertyChanged(nameof(ResolvedTriggerAppTargetDisplayName));
        }
    }

    public string ResolvedTriggerAppTargetDisplayName => IsApplicationTriggerSelected ? _owner.ResolveApplicationDisplayName(TriggerAppPath) : string.Empty;
    public bool HasResolvedTriggerAppTarget => !string.IsNullOrWhiteSpace(ResolvedTriggerAppTargetDisplayName);

    public string SelectedApplicationTriggerMode
    {
        get => ApplicationTriggerModeLabels[(int)_applicationTriggerMode];
        set
        {
            int index = ApplicationTriggerModeLabels.IndexOf(value);
            if (index < 0 || (ApplicationTriggerMode)index == _applicationTriggerMode)
            {
                return;
            }

            _applicationTriggerMode = (ApplicationTriggerMode)index;
            ClearErrorIfSet();
            OnPropertyChanged();
            OnPropertyChanged(nameof(ApplicationTriggerLifetimeDescription));
            NotifySignalVisibility();
            OnPropertyChanged(nameof(IsAppLaunchModeSelected));
            OnPropertyChanged(nameof(IsProcessFocusModeSelected));
            OnPropertyChanged(nameof(IsStateful));
            OnPropertyChanged(nameof(ShowApplicationTriggerPathInput));
            OnPropertyChanged(nameof(IsWebsiteSelected));
            OnPropertyChanged(nameof(ShowApplicationTriggerTitlePatternInput));
        }
    }

    public ApplicationTriggerMode ApplicationTriggerMode => _applicationTriggerMode;

    public string ApplicationTriggerLifetimeDescription => _applicationTriggerMode switch
    {
        ApplicationTriggerMode.WebsiteActive => "Active while an authorized tab plays audio.",
        ApplicationTriggerMode.PlaybackActive => "Active while a playback stream is running, even during silence.",
        ApplicationTriggerMode.CaptureActive => "Active while a recording stream is running. AudioPilot does not record sound.",
        ApplicationTriggerMode.ProcessFocus => "Active while the application has focus.",
        ApplicationTriggerMode.AppExit => "Runs once after the last matching instance exits. Applications already absent at startup do not trigger it.",
        _ => "Active until the application exits.",
    };

    public string SelectedApplicationTriggerTitleMatchMode
    {
        get => ApplicationTriggerTitleMatchModeLabels[(int)_applicationTriggerTitleMatchMode];
        set
        {
            int index = ApplicationTriggerTitleMatchModeLabels.IndexOf(value);
            if (index < 0 || (ApplicationTriggerTitleMatchMode)index == _applicationTriggerTitleMatchMode)
            {
                return;
            }

            _applicationTriggerTitleMatchMode = (ApplicationTriggerTitleMatchMode)index;
            ClearErrorIfSet();
            OnPropertyChanged();
        }
    }

    public ApplicationTriggerTitleMatchMode ApplicationTriggerTitleMatchMode => _applicationTriggerTitleMatchMode;

    public string ApplicationTriggerTitlePattern
    {
        get => _applicationTriggerTitlePattern;
        set
        {
            if (_applicationTriggerTitlePattern == value)
            {
                return;
            }

            _applicationTriggerTitlePattern = value ?? string.Empty;
            ClearErrorIfSet();
            OnPropertyChanged();
        }
    }

    private sealed record DeviceScopeChoice(DeviceChangeScope Scope)
    {
        public Func<LocalizationService, string> DisplayLabel => text => text["Enum_DeviceChangeScope_" + Scope];
    }

    private static readonly DeviceScopeChoice[] ChangeScopes =
        [new(DeviceChangeScope.Any), new(DeviceChangeScope.Output), new(DeviceChangeScope.Input)];
    private static readonly DeviceAvailabilityTransition[] ConnectionTransitions =
        [DeviceAvailabilityTransition.Connected, DeviceAvailabilityTransition.Disconnected, DeviceAvailabilityTransition.Both];
    private DeviceScopeChoice? _selectedScope = ChangeScopes[0];
    private IReadOnlyList<object>? _deviceChangeChoices;

    // Keep scope choices local to this picker. Actions and conditions require real endpoints.
    public IReadOnlyList<object> DeviceChangeChoices => _deviceChangeChoices ??= [.. ChangeScopes, .. RoutineDeviceChoices];
    public IReadOnlyList<DeviceAvailabilityTransition> AvailableDeviceTransitions =>
        _selectedScope != null ? ConnectionTransitions : DeviceTransitions;

    public object? SelectedChangeTarget
    {
        get => (object?)SelectedAvailabilityDevice ?? _selectedScope;
        set
        {
            if (value is DeviceScopeChoice or RoutineDeviceReference)
                SelectChangeTarget(value as DeviceScopeChoice, value as RoutineDeviceReference);
        }
    }

    public RoutineDeviceReference? SelectedAvailabilityDevice
    {
        get => _selectedAvailabilityDevice;
        set => SelectChangeTarget(null, value);
    }

    private void SelectChangeTarget(DeviceScopeChoice? scope, RoutineDeviceReference? device)
    {
        if (_updatingDeviceChoices || (_selectedScope == scope && _selectedAvailabilityDevice == device)) return;
        bool changedRange = (_selectedScope == null) != (scope == null);
        _selectedScope = scope;
        _selectedAvailabilityDevice = device;
        if (scope != null && IsDefaultTransition) DeviceTransition = DeviceAvailabilityTransition.Both;
        ClearErrorIfSet();
        if (changedRange) OnPropertyChanged(nameof(AvailableDeviceTransitions));
        OnPropertyChanged(nameof(IsDeviceAvailabilityTriggerSelected));
        OnPropertyChanged(nameof(SelectedChangeTarget));
        OnPropertyChanged(nameof(SelectedAvailabilityDevice));
    }

    public bool IsDefaultTransition => DeviceTransition is DeviceAvailabilityTransition.BecomesDefault
        or DeviceAvailabilityTransition.StopsBeingDefault or DeviceAvailabilityTransition.BecomesCommunicationsDefault
        or DeviceAvailabilityTransition.StopsBeingCommunicationsDefault;

    public DeviceAvailabilityTransition DeviceTransition
    {
        get => _deviceTransition;
        set
        {
            if (_deviceTransition == value)
            {
                return;
            }

            _deviceTransition = value;
            ClearErrorIfSet();
            OnPropertyChanged();
            OnPropertyChanged(nameof(IsDefaultTransition));
        }
    }

    public string ScheduleTimeZoneId
    {
        get => _scheduleTimeZoneId;
        set
        {
            string normalized = RoutineEditorViewModel.NormalizeTimeZoneIdPreservingInvalid(value, TimeZoneInfo.Local.Id);
            if (string.Equals(_scheduleTimeZoneId, normalized, StringComparison.Ordinal))
            {
                return;
            }

            _scheduleTimeZoneId = normalized;
            ClearErrorIfSet();
            OnPropertyChanged();
            OnPropertyChanged(nameof(ScheduleTimeZoneDisplayName));
            OnPropertyChanged(nameof(ScheduleTimeZoneDetails));
            OnPropertyChanged(nameof(ScheduleTimeZoneDetailsPresentation));
        }
    }

    public string ScheduleTimeZoneDisplayName => TimeZoneDisplayFormatter.FormatRoutineZone(_scheduleTimeZoneId);
    public string ScheduleTimeZoneDetails => TimeZoneDisplayFormatter.FormatRoutineZone(_scheduleTimeZoneId, details: true);
    public Func<LocalizationService, string> ScheduleTimeZoneDetailsPresentation => localization => TimeZoneDisplayFormatter.FormatRoutineZone(_scheduleTimeZoneId, details: true, localization);

    public bool NotifyBeforeScheduledRun
    {
        get => _notifyBeforeScheduledRun;
        set
        {
            if (_notifyBeforeScheduledRun == value)
            {
                return;
            }

            _notifyBeforeScheduledRun = value;
            ClearErrorIfSet();
            OnPropertyChanged();
        }
    }

    public TimeOnly ScheduleTime
    {
        get => _scheduleTime;
        set
        {
            if (_scheduleTime == value)
            {
                return;
            }

            _scheduleTime = value;
            ClearErrorIfSet();
            UpdateScheduleComponentsFromTime(notify: true);
            OnPropertyChanged(nameof(EndsNextDay));
            OnPropertyChanged();
        }
    }

    public string ScheduleAmPm
    {
        get => _scheduleAmPm;
        set
        {
            if (_scheduleAmPm == value)
            {
                return;
            }

            _scheduleAmPm = value;
            ClearErrorIfSet();
            UpdateScheduleTimeFromComponents();
            OnPropertyChanged();
        }
    }

    public int ScheduleHourIndex
    {
        get => Is24HourFormat ? _scheduleHour : (_scheduleHour == 12 ? 0 : (_scheduleHour == 0 ? 0 : _scheduleHour));
        set
        {
            int maxExclusive = Is24HourFormat ? 24 : 12;
            if (ScheduleHourIndex == value || value < 0 || value >= maxExclusive)
            {
                return;
            }

            _scheduleHour = Is24HourFormat ? value : (value == 0 ? 12 : value);
            ClearErrorIfSet();
            UpdateScheduleTimeFromComponents();
            OnPropertyChanged();
        }
    }

    public int ScheduleMinuteIndex
    {
        get => _scheduleMinute;
        set
        {
            if (_scheduleMinute == value || value < 0 || value > 59)
            {
                return;
            }

            _scheduleMinute = value;
            ClearErrorIfSet();
            UpdateScheduleTimeFromComponents();
            OnPropertyChanged();
        }
    }

    public int ScheduleAmPmIndex
    {
        get => _scheduleAmPm == "AM" ? 0 : 1;
        set
        {
            if (ScheduleAmPmIndex == value || value < 0 || value > 1)
            {
                return;
            }

            _scheduleAmPm = value == 0 ? "AM" : "PM";
            ClearErrorIfSet();
            UpdateScheduleTimeFromComponents();
            OnPropertyChanged();
        }
    }

    public HashSet<DayOfWeek> ScheduleDays
    {
        get => _scheduleDays;
        set
        {
            _scheduleDays = value ?? [];
            ClearErrorIfSet();
            OnPropertyChanged();
            NotifyAllDaySelectionProperties();
            OnPropertyChanged(nameof(IsDailySchedule));
        }
    }

    public bool IsDailySchedule => _scheduleDays.Count == 0;
    public bool IsSundaySelected { get => _scheduleDays.Contains(DayOfWeek.Sunday); set => SetDaySelected(DayOfWeek.Sunday, value); }
    public bool IsMondaySelected { get => _scheduleDays.Contains(DayOfWeek.Monday); set => SetDaySelected(DayOfWeek.Monday, value); }
    public bool IsTuesdaySelected { get => _scheduleDays.Contains(DayOfWeek.Tuesday); set => SetDaySelected(DayOfWeek.Tuesday, value); }
    public bool IsWednesdaySelected { get => _scheduleDays.Contains(DayOfWeek.Wednesday); set => SetDaySelected(DayOfWeek.Wednesday, value); }
    public bool IsThursdaySelected { get => _scheduleDays.Contains(DayOfWeek.Thursday); set => SetDaySelected(DayOfWeek.Thursday, value); }
    public bool IsFridaySelected { get => _scheduleDays.Contains(DayOfWeek.Friday); set => SetDaySelected(DayOfWeek.Friday, value); }
    public bool IsSaturdaySelected { get => _scheduleDays.Contains(DayOfWeek.Saturday); set => SetDaySelected(DayOfWeek.Saturday, value); }

    public void ApplyScheduleDayPreset(DaySelectionPreset preset)
    {
        ScheduleDays = preset switch
        {
            DaySelectionPreset.Weekdays => [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday],
            DaySelectionPreset.Weekends => [DayOfWeek.Saturday, DayOfWeek.Sunday],
            _ => [],
        };
    }

    public string TriggerNetworkName
    {
        get => _triggerNetworkName;
        set
        {
            string normalized = value ?? string.Empty;
            if (_updatingNetworkChoices || _owner.IsUpdatingNetworkChoices || _triggerNetworkName == normalized)
            {
                return;
            }

            _triggerNetworkName = normalized;
            ClearErrorIfSet();
            OnPropertyChanged();
            SyncSelectedNetworkFromTriggerName();
        }
    }

    public string? SelectedAvailableNetworkName
    {
        get => _selectedAvailableNetworkName;
        set
        {
            if (_updatingNetworkChoices || _owner.IsUpdatingNetworkChoices || string.Equals(_selectedAvailableNetworkName, value, StringComparison.Ordinal))
            {
                return;
            }

            _selectedAvailableNetworkName = value;
            ClearErrorIfSet();
            OnPropertyChanged();

            if (!string.IsNullOrWhiteSpace(value) && !string.Equals(_triggerNetworkName, value, StringComparison.Ordinal))
            {
                TriggerNetworkName = value;
            }
        }
    }

    public NetworkTriggerDirection NetworkTriggerDirection
    {
        get => _networkTriggerDirection;
        set
        {
            if (_networkTriggerDirection == value)
            {
                return;
            }

            _networkTriggerDirection = value;
            ClearErrorIfSet();
            OnPropertyChanged();
        }
    }

    public RoutineTriggerKind TriggerKind => SelectedTriggerMode == "Windows unlock" ? RoutineTriggerKind.SessionUnlock
        : SelectedTriggerMode == "Resume from sleep" ? RoutineTriggerKind.SystemResume
        : SelectedTriggerMode == "Windows lock" ? RoutineTriggerKind.SessionLock
        : IsDeviceActivityTriggerSelected ? RoutineTriggerKind.DeviceActivity
        : IsObsTriggerSelected ? RoutineTriggerKind.ObsStudio
        : IsPowerSourceTriggerSelected ? RoutineTriggerKind.PowerSource
        : IsDeviceAvailabilityTriggerSelected ? RoutineTriggerKind.DeviceAvailability
        : IsApplicationTriggerSelected ? RoutineTriggerKind.Application
        : IsAudioPilotStartupTriggerSelected ? RoutineTriggerKind.AudioPilotStartup
        : IsScheduledTriggerSelected ? RoutineTriggerKind.Scheduled
        : IsNetworkTriggerSelected ? RoutineTriggerKind.Network
        : IsDeviceChangeTriggerSelected ? RoutineTriggerKind.DeviceChange
        : IsSteamBigPictureTriggerSelected ? RoutineTriggerKind.SteamBigPicture
        : RoutineTriggerKind.Hotkey;

    internal void Load(RoutineTrigger trigger)
    {
        SelectedTriggerMode = MapKindToLabel(trigger.Kind);
        // A broken saved endpoint must require a selection, never widen to all devices.
        if (trigger.Kind == RoutineTriggerKind.DeviceAvailability)
            SelectedAvailabilityDevice = trigger.Device;
        else if (trigger.DeviceChange is { } filter)
            SelectChangeTarget(ChangeScopes.FirstOrDefault(c => c.Scope == filter.Scope), null);
        else
            SelectChangeTarget(ChangeScopes[0], null);
        SelectedActivity = trigger.Activity ?? RoutineEditorViewModel.AnyMicrophone;
        // A missing activity is invalid. Keep the selection empty until the user repairs it.
        SelectedObsActivity = trigger.Kind == RoutineTriggerKind.ObsStudio ? trigger.Obs : ObsActivity.Streaming;
        PowerSourceIndex = (int)trigger.PowerSource;
        DeviceTransition = trigger.Kind == RoutineTriggerKind.DeviceAvailability
            ? trigger.DeviceTransition : trigger.DeviceChange?.Transition ?? DeviceAvailabilityTransition.Both;
        ReleaseDelaySeconds = trigger.ReleaseDelaySeconds;
        TriggerAppPath = trigger.AppPath;
        Website = trigger.Website ?? string.Empty;
        LoadSignal(trigger.PlaybackSignal, trigger.Speech);
        SelectedApplicationTriggerMode = ApplicationTriggerModeLabels[Enum.IsDefined(trigger.ApplicationMode) ? (int)trigger.ApplicationMode : 0];
        SelectedApplicationTriggerTitleMatchMode = ApplicationTriggerTitleMatchModeLabels[Enum.IsDefined(trigger.TitleMatchMode) ? (int)trigger.TitleMatchMode : 0];
        ApplicationTriggerTitlePattern = trigger.TitlePattern;
        ScheduleTime = trigger.Time;
        ScheduleEnd = trigger.EndTime ?? ScheduleTime.AddHours(1);
        IsScheduleRange = trigger.EndTime.HasValue;
        ScheduleDays = trigger.Days == null ? [] : [.. trigger.Days];
        ScheduleTimeZoneId = trigger.TimeZoneId;
        NotifyBeforeScheduledRun = trigger.NotifyBeforeRun;
        TriggerNetworkName = trigger.NetworkName;
        NetworkTriggerDirection = trigger.NetworkDirection;
        SetError(null);
    }

    internal RoutineTrigger Capture(string? existingId = null) => new()
    {
        Id = string.IsNullOrWhiteSpace(existingId) ? Guid.NewGuid().ToString("N") : existingId,
        Kind = TriggerKind,
        Activity = IsDeviceActivityTriggerSelected ? SelectedActivity : null,
        ReleaseDelaySeconds = ShowStreamReleaseDelay ? ReleaseDelaySeconds : 0,
        Obs = IsObsTriggerSelected ? SelectedObsActivity : null,
        PowerSource = IsPowerSourceTriggerSelected ? (RoutinePowerSource)PowerSourceIndex : RoutinePowerSource.Any,
        EndTime = IsScheduledTriggerSelected && IsScheduleRange ? ScheduleEnd : null,
        DeviceChange = IsDeviceChangeTriggerSelected && _selectedScope is { } choice &&
            (choice.Scope != DeviceChangeScope.Any || DeviceTransition != DeviceAvailabilityTransition.Both)
            ? new(choice.Scope, DeviceTransition) : null,
        Device = IsDeviceAvailabilityTriggerSelected ? SelectedAvailabilityDevice : null,
        DeviceTransition = IsDeviceAvailabilityTriggerSelected ? DeviceTransition : DeviceAvailabilityTransition.Connected,
        Website = IsWebsiteSelected ? Website.Trim().ToLowerInvariant() : null,
        AppPath = ShowApplicationTriggerPathInput ? RoutineTriggerPathHelper.NormalizeTriggerTarget(TriggerAppPath) : string.Empty,
        PlaybackSignal = CaptureSignal(),
        Speech = CaptureSpeech(),
        ApplicationMode = IsApplicationTriggerSelected ? _applicationTriggerMode : ApplicationTriggerMode.AppLaunch,
        TitlePattern = IsProcessFocusModeSelected ? _applicationTriggerTitlePattern : string.Empty,
        TitleMatchMode = _applicationTriggerTitleMatchMode,
        Time = IsScheduledTriggerSelected ? ScheduleTime : new TimeOnly(12, 0),
        Days = IsScheduledTriggerSelected ? [.. ScheduleDays] : [],
        TimeZoneId = _scheduleTimeZoneId,
        NotifyBeforeRun = IsScheduledTriggerSelected && NotifyBeforeScheduledRun,
        NetworkName = IsNetworkTriggerSelected ? TriggerNetworkName : string.Empty,
        NetworkDirection = IsNetworkTriggerSelected ? NetworkTriggerDirection : NetworkTriggerDirection.Connect,
    };

    internal LocalizedText? ValidateCurrentFields()
    {
        if (IsWebsiteSelected && !BrowserHub.IsValidSite(Website.Trim().ToLowerInvariant()))
            return new("Routine_WebsiteInvalid");
        if (ShowApplicationTriggerPathInput && !RoutineTriggerPathHelper.LooksLikeSupportedStartupTarget(TriggerAppPath))
        {
            return new("Message_ApplicationTriggerRequiresAFullExePath");
        }

        if (CaptureSignal() is { IsValid: false } || CaptureSpeech() is { IsValid: false }) return new("Routine_SignalInvalid");

        if (IsProcessFocusModeSelected && !RoutineTitleMatcher.TryPrepare(ApplicationTriggerTitlePattern, ApplicationTriggerTitleMatchMode, out _))
            return new("Message_TitlePatternRegexIsInvalid");

        if (IsNetworkTriggerSelected && NetworkTriggerDirection != NetworkTriggerDirection.Disconnect && string.IsNullOrWhiteSpace(TriggerNetworkName))
        {
            return new("Message_NetworkTriggerRequiresANetworkNameWhen");
        }

        return null;
    }

    internal void SetError(LocalizedText? error)
    {
        _errorText = error;
        OnPropertyChanged(nameof(TriggerEditorError));
        OnPropertyChanged(nameof(TriggerEditorErrorText));
    }

    private void ClearErrorIfSet()
    {
        if (_errorText != null)
        {
            SetError(null);
        }
    }

    internal void NotifyTimeFormatChanged()
    {
        UpdateScheduleComponentsFromTime(notify: true);
        NotifyScheduleEnd();
        OnPropertyChanged(nameof(Is24HourFormat));
        OnPropertyChanged(nameof(HourOptions));
        OnPropertyChanged(nameof(AmPmOptions));
    }

    internal void NotifyResolvedApplicationNamesChanged()
    {
        OnPropertyChanged(nameof(ResolvedTriggerAppTargetDisplayName));
        OnPropertyChanged(nameof(HasResolvedTriggerAppTarget));
    }

    internal void NotifyNetworkDiscoveryUpdated()
    {
        _updatingNetworkChoices = true;
        try
        {
            SyncSelectedNetworkFromTriggerName();
            NotifyNetworkWarningChanged();
            OnPropertyChanged(nameof(SelectedAvailableNetworkName));
            OnPropertyChanged(nameof(TriggerNetworkName));
        }
        finally
        {
            _updatingNetworkChoices = false;
        }
    }

    internal void NotifyNetworkWarningChanged() => OnPropertyChanged(nameof(NetworkDiscoveryWarning));

    internal void NotifyScanningNetworksChanged() => OnPropertyChanged(nameof(IsScanningNetworks));

    internal void NotifyDeviceChoicesUpdated(RoutineDeviceReference? selection, RoutineDeviceActivity activity)
    {
        _selectedAvailabilityDevice = selection;
        _selectedActivity = activity;
        _updatingDeviceChoices = true;
        try
        {
            _deviceChangeChoices = null;
            OnPropertyChanged(nameof(DeviceChangeChoices));
            OnPropertyChanged(nameof(SelectedChangeTarget));
            OnPropertyChanged(nameof(RoutineDeviceChoices));
            OnPropertyChanged(nameof(ActivityChoices));
            OnPropertyChanged(nameof(SelectedActivity));
            RefreshSpeechMicrophones();
            OnPropertyChanged(nameof(SelectedAvailabilityDevice));
        }
        finally
        {
            _updatingDeviceChoices = false;
        }
    }

    internal static string MapKindToLabel(RoutineTriggerKind kind) => kind switch
    {
        RoutineTriggerKind.Application => "Application",
        RoutineTriggerKind.AudioPilotStartup => "AudioPilot startup",
        RoutineTriggerKind.DeviceChange => "Device change",
        RoutineTriggerKind.Scheduled => "Scheduled",
        RoutineTriggerKind.Network => "Network",
        RoutineTriggerKind.SteamBigPicture => "Steam Big Picture",
        RoutineTriggerKind.DeviceAvailability => "Device change",
        RoutineTriggerKind.SessionUnlock => "Windows unlock",
        RoutineTriggerKind.SystemResume => "Resume from sleep",
        RoutineTriggerKind.SessionLock => "Windows lock",
        RoutineTriggerKind.DeviceActivity => "Audio device activity",
        RoutineTriggerKind.ObsStudio => "OBS Studio",
        RoutineTriggerKind.PowerSource => "Power source",
        _ => "Manual",
    };

    private void SetDaySelected(DayOfWeek day, bool value)
    {
        if (value == _scheduleDays.Contains(day))
        {
            return;
        }

        if (value)
        {
            _scheduleDays.Add(day);
        }
        else
        {
            _scheduleDays.Remove(day);
        }

        ClearErrorIfSet();
        OnPropertyChanged(nameof(ScheduleDays));
        NotifyAllDaySelectionProperties();
        OnPropertyChanged(nameof(IsDailySchedule));
    }

    private void NotifyAllDaySelectionProperties()
    {
        foreach (DayOfWeek day in s_allDays)
        {
            OnPropertyChanged(GetDayPropertyName(day));
        }
    }

    private static string GetDayPropertyName(DayOfWeek day) => day switch
    {
        DayOfWeek.Sunday => nameof(IsSundaySelected),
        DayOfWeek.Monday => nameof(IsMondaySelected),
        DayOfWeek.Tuesday => nameof(IsTuesdaySelected),
        DayOfWeek.Wednesday => nameof(IsWednesdaySelected),
        DayOfWeek.Thursday => nameof(IsThursdaySelected),
        DayOfWeek.Friday => nameof(IsFridaySelected),
        DayOfWeek.Saturday => nameof(IsSaturdaySelected),
        _ => throw new ArgumentOutOfRangeException(nameof(day), day, null),
    };

    private void UpdateScheduleComponentsFromTime(bool notify)
    {
        int hour = _scheduleTime.Hour;
        _scheduleMinute = _scheduleTime.Minute;

        if (Is24HourFormat)
        {
            _scheduleHour = hour;
        }
        else
        {
            _scheduleAmPm = hour >= 12 ? "PM" : "AM";
            _scheduleHour = hour == 0 ? 12 : (hour > 12 ? hour - 12 : hour);
        }

        if (!notify)
        {
            return;
        }

        OnPropertyChanged(nameof(ScheduleAmPm));
        OnPropertyChanged(nameof(ScheduleHourIndex));
        OnPropertyChanged(nameof(ScheduleMinuteIndex));
        OnPropertyChanged(nameof(ScheduleAmPmIndex));
    }

    private void UpdateScheduleTimeFromComponents()
    {
        int hour = _scheduleHour;
        if (!Is24HourFormat)
        {
            if (_scheduleAmPm == "PM" && hour != 12)
            {
                hour += 12;
            }
            else if (_scheduleAmPm == "AM" && hour == 12)
            {
                hour = 0;
            }
        }

        _scheduleTime = new TimeOnly(hour, _scheduleMinute);
        OnPropertyChanged(nameof(EndsNextDay));
        OnPropertyChanged(nameof(ScheduleTime));
    }

    private void SyncSelectedNetworkFromTriggerName()
    {
        string? matchedNetwork = AvailableNetworkNames.FirstOrDefault(existing =>
            string.Equals(existing, _triggerNetworkName, StringComparison.Ordinal));

        if (string.Equals(_selectedAvailableNetworkName, matchedNetwork, StringComparison.Ordinal))
        {
            return;
        }

        _selectedAvailableNetworkName = matchedNetwork;
        OnPropertyChanged(nameof(SelectedAvailableNetworkName));
    }

    private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
    {
        PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
