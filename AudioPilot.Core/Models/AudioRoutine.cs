using System.ComponentModel;
using System.Globalization;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using AudioPilot.Localization;
using AudioPilot.ViewModels;

namespace AudioPilot.Models
{
    [JsonConverter(typeof(JsonStringEnumConverter<RoutineTriggerKind>))]
    public enum RoutineTriggerKind
    {
        Hotkey,
        Application,
        AudioPilotStartup,
        SteamBigPicture,
        DeviceChange,
        Scheduled,
        Network,
        DeviceAvailability,
        SessionUnlock,
        SystemResume,
        SessionLock,
        DeviceActivity,
        PowerSource,
        ObsStudio,
    }

    [JsonConverter(typeof(JsonStringEnumConverter<ApplicationTriggerMode>))]
    public enum ApplicationTriggerMode
    {
        AppLaunch,
        ProcessFocus,
        AppExit,
        PlaybackActive,
        CaptureActive,
        WebsiteActive,
    }

    [JsonConverter(typeof(JsonStringEnumConverter<ApplicationTriggerTitleMatchMode>))]
    public enum ApplicationTriggerTitleMatchMode
    {
        Exact,
        Contains,
        Wildcard,
        Regex,
    }

    [JsonConverter(typeof(JsonStringEnumConverter<NetworkTriggerDirection>))]
    public enum NetworkTriggerDirection
    {
        Connect,
        Disconnect,
        Both,
    }

    public enum RoutineLastRunState
    {
        Never,
        Succeeded,
        Failed,
        WaitingForApp,
        Skipped,
    }

    public sealed partial class AudioRoutine : INotifyPropertyChanged, IJsonOnDeserializing, IJsonOnDeserialized
    {
        public const int MaxNameLength = 64;

        private bool _isDeserializing;
        private string _id = Guid.NewGuid().ToString("N");
        private string _name = string.Empty;
        private bool _enabled = true;
        private int _displayOrder = 1;
        private string _outputDeviceId = string.Empty;
        private string _outputDeviceName = string.Empty;
        private string _inputDeviceId = string.Empty;
        private string _inputDeviceName = string.Empty;
        private bool _outputVolumeLowerOnly;
        private decimal? _outputVolumePercent;
        private decimal? _inputVolumePercent;
        private string _hotkey = string.Empty;
        private string _targetAppPath = string.Empty;
        private bool _routeToApplication;
        private bool _showInTrayMenu;
        private bool _playSoundAfterApplying;
        private bool _restorePreviousAudioOnDeactivate;

        private bool _hasConflict;
        private string _conflictSummary = string.Empty;
        private HotkeyWarningKind _hotkeyWarningKind;
        private string _hotkeyWarningSummary = string.Empty;
        private DateTimeOffset? _lastRunUtc;
        private RoutineLastRunState _lastRunState;
        private string _lastRunDetail = string.Empty;

        public string Id
        {
            get => _id;
            set => SetField(ref _id, value);
        }

        public string Name
        {
            get => _name;
            set
            {
                if (!SetField(ref _name, value))
                {
                    return;
                }

                OnPropertyChanged(nameof(DisplayName));
                OnPropertyChanged(nameof(TargetSummary));
            }
        }

        public bool Enabled
        {
            get => _enabled;
            set
            {
                if (!SetField(ref _enabled, value))
                {
                    return;
                }

                OnPropertyChanged(nameof(StatusLabel));
                OnPropertyChanged(nameof(ListItemStatus));
                OnPropertyChanged(nameof(HasLastRunBadge));
            }
        }

        [JsonIgnore]
        public int DisplayOrder
        {
            get => _displayOrder;
            set
            {
                if (!SetField(ref _displayOrder, value))
                {
                    return;
                }

                OnPropertyChanged(nameof(DisplayName));
            }
        }

        public string OutputDeviceId
        {
            get => _outputDeviceId;
            set
            {
                if (!SetField(ref _outputDeviceId, value))
                {
                    return;
                }

                OnPropertyChanged(nameof(HasOutputTarget));
                OnPropertyChanged(nameof(HasExecutionTarget));
                OnPropertyChanged(nameof(TargetKindBadgeText));
                OnPropertyChanged(nameof(TargetSummary));
                OnTriggerSummariesChanged();
            }
        }

        public string OutputDeviceName
        {
            get => _outputDeviceName;
            set
            {
                if (!SetField(ref _outputDeviceName, value))
                {
                    return;
                }

                OnPropertyChanged(nameof(TargetSummary));
            }
        }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? OutputDeviceStableId { get; set; }

        public string InputDeviceId
        {
            get => _inputDeviceId;
            set
            {
                if (!SetField(ref _inputDeviceId, value))
                {
                    return;
                }

                OnPropertyChanged(nameof(HasInputTarget));
                OnPropertyChanged(nameof(HasExecutionTarget));
                OnPropertyChanged(nameof(TargetKindBadgeText));
                OnPropertyChanged(nameof(TargetSummary));
                OnTriggerSummariesChanged();
            }
        }

        public string InputDeviceName
        {
            get => _inputDeviceName;
            set
            {
                if (!SetField(ref _inputDeviceName, value))
                {
                    return;
                }

                OnPropertyChanged(nameof(TargetSummary));
            }
        }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? InputDeviceStableId { get; set; }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool OutputVolumeLowerOnly
        {
            get => _outputVolumeLowerOnly;
            set { if (SetField(ref _outputVolumeLowerOnly, value)) OnPropertyChanged(nameof(TargetSummary)); }
        }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public decimal? OutputVolumePercent
        {
            get => _outputVolumePercent;
            set
            {
                decimal? normalized = value.HasValue ? VolumePercent.NormalizeLevel(value.Value) : null;
                if (!SetField(ref _outputVolumePercent, normalized))
                {
                    return;
                }

                OnPropertyChanged(nameof(HasOutputVolumeTarget));
                OnPropertyChanged(nameof(HasVolumeTarget));
                OnPropertyChanged(nameof(HasExecutionTarget));
                OnPropertyChanged(nameof(TargetKindBadgeText));
                OnPropertyChanged(nameof(TargetSummary));
            }
        }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public decimal? InputVolumePercent
        {
            get => _inputVolumePercent;
            set
            {
                decimal? normalized = value.HasValue ? VolumePercent.NormalizeLevel(value.Value) : null;
                if (!SetField(ref _inputVolumePercent, normalized))
                {
                    return;
                }

                OnPropertyChanged(nameof(HasInputVolumeTarget));
                OnPropertyChanged(nameof(HasVolumeTarget));
                OnPropertyChanged(nameof(HasExecutionTarget));
                OnPropertyChanged(nameof(TargetKindBadgeText));
                OnPropertyChanged(nameof(TargetSummary));
            }
        }

        private string _hotkeyCycleGroup = string.Empty;
        public string HotkeyCycleGroup
        {
            get => _hotkeyCycleGroup;
            set { if (SetField(ref _hotkeyCycleGroup, value?.Trim() ?? string.Empty)) OnTriggerSummariesChanged(); }
        }

        public string Hotkey
        {
            get => _hotkey;
            set
            {
                if (!SetField(ref _hotkey, value))
                {
                    return;
                }

                OnTriggerSummariesChanged();
            }
        }

        [JsonIgnore]
        public RoutineTriggerKind TriggerKind
        {
            get => CurrentTrigger.Kind;
            set
            {
                if (!SetTriggerField(CurrentTrigger.Kind, newValue => CurrentTrigger = CurrentTrigger with
                {
                    Kind = newValue,
                    Obs = newValue == RoutineTriggerKind.ObsStudio ? CurrentTrigger.Obs : null,
                    DeviceChange = newValue == RoutineTriggerKind.DeviceChange ? CurrentTrigger.DeviceChange : null,
                }, value))
                {
                    return;
                }

                if (value is not (RoutineTriggerKind.Application or RoutineTriggerKind.Hotkey) && CurrentTrigger.PlaybackSignal != null)
                    PlaybackSignal = null;
                if (value is not (RoutineTriggerKind.Application or RoutineTriggerKind.Hotkey) && CurrentTrigger.Speech != null)
                    Speech = null;
                NormalizeTriggerDependentState();

                if (!_isDeserializing && !HasStatefulTriggers)
                {
                    if (_restorePreviousAudioOnDeactivate)
                    {
                        _restorePreviousAudioOnDeactivate = false;
                        OnPropertyChanged(nameof(RestorePreviousAudioOnDeactivate));
                    }
                }

                OnPropertyChanged(nameof(UsesApplicationTrigger));
                OnPropertyChanged(nameof(HasApplicationTrigger));
                OnPropertyChanged(nameof(HasAudioPilotStartupTrigger));
                OnPropertyChanged(nameof(HasSteamBigPictureTrigger));
                OnPropertyChanged(nameof(HasDeviceChangeTrigger));
                OnPropertyChanged(nameof(HasNetworkTrigger));
                OnPropertyChanged(nameof(IsStatefulTrigger));
                OnTriggerSummariesChanged();
            }
        }

        /// <summary>
        /// Defers trigger-dependent normalization until every JSON property has been assigned.
        /// </summary>
        void IJsonOnDeserializing.OnDeserializing() => _isDeserializing = true;

        void IJsonOnDeserialized.OnDeserialized()
        {
            _isDeserializing = false;
            NormalizeTriggerDependentState();
            if (!HasInvalidPrimaryHotkeyTrigger())
            {
                ApplicationTriggerTitlePattern = CurrentTrigger.TitlePattern;
                ApplicationTriggerTitleMatchMode = CurrentTrigger.TitleMatchMode;
                NetworkTriggerDirection = CurrentTrigger.NetworkDirection;
            }
            RestorePreviousAudioOnDeactivate = _restorePreviousAudioOnDeactivate;
        }

        private bool HasInvalidPrimaryHotkeyTrigger() =>
            _triggers.Count > 0 && _triggers[0] is { Kind: RoutineTriggerKind.Hotkey };

        private void NormalizeTriggerDependentState()
        {
            if (_isDeserializing)
            {
                return;
            }

            // Preserve invalid deserialized Hotkey entries in Triggers so ValidateTriggersMessage rejects them
            // instead of CurrentTrigger.set silently removing Triggers[0].
            if (HasInvalidPrimaryHotkeyTrigger())
            {
                return;
            }

            if (CurrentTrigger.Kind != RoutineTriggerKind.Application && !string.IsNullOrWhiteSpace(CurrentTrigger.AppPath))
            {
                CurrentTrigger = CurrentTrigger with { AppPath = string.Empty };
                OnPropertyChanged(nameof(TriggerAppPath));
            }

            if (CurrentTrigger.Kind != RoutineTriggerKind.Application)
            {
                if (CurrentTrigger.ApplicationMode != ApplicationTriggerMode.AppLaunch)
                {
                    CurrentTrigger = CurrentTrigger with { ApplicationMode = ApplicationTriggerMode.AppLaunch, Website = null };
                    OnPropertyChanged(nameof(ApplicationTriggerMode));
                }

                if (!string.IsNullOrWhiteSpace(CurrentTrigger.TitlePattern))
                {
                    CurrentTrigger = CurrentTrigger with { TitlePattern = string.Empty };
                    OnPropertyChanged(nameof(ApplicationTriggerTitlePattern));
                }

                if (CurrentTrigger.TitleMatchMode != ApplicationTriggerTitleMatchMode.Contains)
                {
                    CurrentTrigger = CurrentTrigger with { TitleMatchMode = ApplicationTriggerTitleMatchMode.Contains };
                    OnPropertyChanged(nameof(ApplicationTriggerTitleMatchMode));
                }
            }


            if (CurrentTrigger.Kind != RoutineTriggerKind.Scheduled && CurrentTrigger.EndTime != null)
                CurrentTrigger = CurrentTrigger with { EndTime = null };
            if (CurrentTrigger.Kind != RoutineTriggerKind.DeviceActivity && CurrentTrigger.Activity != null)
                CurrentTrigger = CurrentTrigger with { Activity = null };
            if (CurrentTrigger.Kind != RoutineTriggerKind.PowerSource && CurrentTrigger.PowerSource != RoutinePowerSource.Any)
                CurrentTrigger = CurrentTrigger with { PowerSource = RoutinePowerSource.Any };

            if (CurrentTrigger.Kind == RoutineTriggerKind.Scheduled && CurrentTrigger.Days == null)
            {
                CurrentTrigger = CurrentTrigger with { Days = [] };
                OnPropertyChanged(nameof(ScheduleDays));
            }

            if (CurrentTrigger.Kind != RoutineTriggerKind.Scheduled)
            {
                NotifyBeforeScheduledRun = false;
                if (CurrentTrigger.Days == null)
                {
                    CurrentTrigger = CurrentTrigger with { Days = [] };
                    OnPropertyChanged(nameof(ScheduleDays));
                }
                else if (CurrentTrigger.Days.Count > 0)
                {
                    CurrentTrigger.Days.Clear();
                    OnPropertyChanged(nameof(ScheduleDays));
                }

                if (CurrentTrigger.Time != new TimeOnly(12, 0))
                {
                    CurrentTrigger = CurrentTrigger with { Time = new TimeOnly(12, 0) };
                    OnPropertyChanged(nameof(ScheduleTime));
                }
            }

            if (CurrentTrigger.Kind != RoutineTriggerKind.Network && !string.IsNullOrWhiteSpace(CurrentTrigger.NetworkName))
            {
                CurrentTrigger = CurrentTrigger with { NetworkName = string.Empty };
                OnPropertyChanged(nameof(TriggerNetworkName));
            }
        }

        [JsonIgnore]
        public bool UsesApplicationTrigger
        {
            get => TriggerKind == RoutineTriggerKind.Application;
            set
            {
                if (value)
                {
                    TriggerKind = RoutineTriggerKind.Application;
                    return;
                }

                if (TriggerKind == RoutineTriggerKind.Application)
                {
                    TriggerKind = RoutineTriggerKind.Hotkey;
                }
            }
        }

        [JsonIgnore]
        public string TriggerAppPath
        {
            get => CurrentTrigger.AppPath;
            set
            {
                string normalized = _isDeserializing || TriggerKind == RoutineTriggerKind.Application
                    ? RoutineTriggerPathHelper.NormalizeTriggerTarget(value)
                    : string.Empty;
                if (!SetTriggerField(CurrentTrigger.AppPath, newValue => CurrentTrigger = CurrentTrigger with { AppPath = newValue }, normalized))
                {
                    return;
                }

                PreserveApplicationTarget();
                OnTriggerSummariesChanged();
            }
        }

        public string TargetAppPath
        {
            get => _targetAppPath;
            set
            {
                if (!SetField(ref _targetAppPath, RoutineTriggerPathHelper.NormalizeTriggerTarget(value))) return;
                OnPropertyChanged(nameof(TargetSummary));
                OnTriggerSummariesChanged();
            }
        }

        // Prefill only on interactive changes. A persisted trigger never supplies a missing routing target.
        private void PreserveApplicationTarget()
        {
            if (!_isDeserializing && _routeToApplication && string.IsNullOrWhiteSpace(_targetAppPath) && !string.IsNullOrWhiteSpace(CurrentTrigger.AppPath))
                TargetAppPath = CurrentTrigger.AppPath;
        }

        public bool RouteToApplication
        {
            get => _routeToApplication;
            set
            {
                if (!SetField(ref _routeToApplication, value))
                {
                    return;
                }

                PreserveApplicationTarget();
                OnPropertyChanged(nameof(HasAppVolumeTarget));
                OnPropertyChanged(nameof(HasAppMuteTarget));
                OnPropertyChanged(nameof(HasAppAudioTarget));
                OnPropertyChanged(nameof(HasVolumeTarget));
                OnPropertyChanged(nameof(HasExecutionTarget));
                OnPropertyChanged(nameof(TargetKindBadgeText));
                OnPropertyChanged(nameof(TargetSummary));
                OnTriggerSummariesChanged();
            }
        }

        [JsonIgnore]
        public ApplicationTriggerMode ApplicationTriggerMode
        {
            get => CurrentTrigger.ApplicationMode;
            set
            {
                if (!SetTriggerField(CurrentTrigger.ApplicationMode, newValue => CurrentTrigger = CurrentTrigger with { ApplicationMode = newValue }, value))
                {
                    return;
                }

                if (value != ApplicationTriggerMode.WebsiteActive && CurrentTrigger.Website != null)
                    CurrentTrigger = CurrentTrigger with { Website = null };
                if (value != ApplicationTriggerMode.PlaybackActive && CurrentTrigger.PlaybackSignal != null) PlaybackSignal = null;
                if (value != ApplicationTriggerMode.PlaybackActive && CurrentTrigger.Speech != null) Speech = null;
                if (!_isDeserializing && CurrentTrigger.Kind == RoutineTriggerKind.Application && value != ApplicationTriggerMode.ProcessFocus)
                {
                    if (!string.IsNullOrWhiteSpace(CurrentTrigger.TitlePattern))
                    {
                        CurrentTrigger = CurrentTrigger with { TitlePattern = string.Empty };
                        OnPropertyChanged(nameof(ApplicationTriggerTitlePattern));
                    }

                    if (CurrentTrigger.TitleMatchMode != ApplicationTriggerTitleMatchMode.Contains)
                    {
                        CurrentTrigger = CurrentTrigger with { TitleMatchMode = ApplicationTriggerTitleMatchMode.Contains };
                        OnPropertyChanged(nameof(ApplicationTriggerTitleMatchMode));
                    }
                }

                OnPropertyChanged(nameof(IsProcessFocusMode));
                OnTriggerSummariesChanged();
            }
        }

        [JsonIgnore]
        public PlaybackSignalSettings? PlaybackSignal
        {
            get => CurrentTrigger.PlaybackSignal;
            set
            {
                if (value != null && CurrentTrigger.Speech != null) Speech = null;
                if (SetTriggerField(CurrentTrigger.PlaybackSignal, signal => CurrentTrigger = CurrentTrigger with { PlaybackSignal = signal }, value))
                    OnTriggerSummariesChanged();
            }
        }

        [JsonIgnore]
        public SpeechSettings? Speech
        {
            get => CurrentTrigger.Speech;
            set
            {
                if (value != null && CurrentTrigger.PlaybackSignal != null) PlaybackSignal = null;
                if (!SetTriggerField(CurrentTrigger.Speech, speech => CurrentTrigger = CurrentTrigger with { Speech = speech }, value)) return;
                OnPropertyChanged(nameof(HasApplicationTrigger));
                OnTriggerSummariesChanged();
            }
        }

        [JsonIgnore]
        public bool IsProcessFocusMode => ApplicationTriggerMode == ApplicationTriggerMode.ProcessFocus;

        [JsonIgnore]
        public string ApplicationTriggerTitlePattern
        {
            get => CurrentTrigger.TitlePattern;
            set
            {
                string normalized = _isDeserializing || (CurrentTrigger.Kind == RoutineTriggerKind.Application && CurrentTrigger.ApplicationMode == ApplicationTriggerMode.ProcessFocus)
                    ? value?.Trim() ?? string.Empty
                    : string.Empty;
                if (!SetTriggerField(CurrentTrigger.TitlePattern, newValue => CurrentTrigger = CurrentTrigger with { TitlePattern = newValue }, normalized))
                {
                    return;
                }

                OnTriggerSummariesChanged();
            }
        }

        [JsonIgnore]
        public ApplicationTriggerTitleMatchMode ApplicationTriggerTitleMatchMode
        {
            get => CurrentTrigger.TitleMatchMode;
            set
            {
                ApplicationTriggerTitleMatchMode normalized = _isDeserializing || (CurrentTrigger.Kind == RoutineTriggerKind.Application && CurrentTrigger.ApplicationMode == ApplicationTriggerMode.ProcessFocus)
                    ? value
                    : ApplicationTriggerTitleMatchMode.Contains;
                if (!SetTriggerField(CurrentTrigger.TitleMatchMode, newValue => CurrentTrigger = CurrentTrigger with { TitleMatchMode = newValue }, normalized))
                {
                    return;
                }

                OnTriggerSummariesChanged();
            }
        }

        public bool RestorePreviousAudioOnDeactivate
        {
            get => _restorePreviousAudioOnDeactivate;
            set
            {
                bool normalized = value && (_isDeserializing || HasStatefulTriggers);
                if (!SetField(ref _restorePreviousAudioOnDeactivate, normalized))
                {
                    return;
                }

                OnTriggerSummariesChanged();
            }
        }

        public bool ShowInTrayMenu
        {
            get => _showInTrayMenu;
            set
            {
                if (!SetField(ref _showInTrayMenu, value))
                {
                    return;
                }

                OnTriggerSummariesChanged();
                OnPropertyChanged(nameof(HasTrayMenuTrigger));
            }
        }

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
        public bool PlaySoundAfterApplying
        {
            get => _playSoundAfterApplying;
            set { if (SetField(ref _playSoundAfterApplying, value)) OnRoutineDetailsOptionsChanged(); }
        }

        [JsonIgnore]
        public bool HasOutputTarget => !string.IsNullOrWhiteSpace(OutputDeviceId);

        [JsonIgnore]
        public bool HasInputTarget => !string.IsNullOrWhiteSpace(InputDeviceId);

        [JsonIgnore]
        public bool HasOutputVolumeTarget => OutputVolumePercent.HasValue;

        [JsonIgnore]
        public bool HasInputVolumeTarget => InputVolumePercent.HasValue;

        [JsonIgnore]
        public bool HasVolumeTarget => HasOutputVolumeTarget || HasInputVolumeTarget || HasAppVolumeTarget || HasAnyAppVolumeRule;

        [JsonIgnore]
        public bool HasExecutionTarget => HasOutputTarget || HasInputTarget || HasVolumeTarget || HasMuteTarget || HasAppMuteTarget || HasAppAudioRules || HasCommunicationsTarget || HasInputMonitoringTarget;

        [JsonIgnore]
        public bool HasApplicationTrigger =>
            TriggerKind == RoutineTriggerKind.Application &&
            (ApplicationTriggerMode == ApplicationTriggerMode.WebsiteActive
                ? !string.IsNullOrWhiteSpace(CurrentTrigger.Website)
                : Speech?.Source == SpeechSource.Microphone || !string.IsNullOrWhiteSpace(TriggerAppPath));

        [JsonIgnore]
        internal string? TriggerWebsite => CurrentTrigger.Website;

        [JsonIgnore]
        public bool HasAudioPilotStartupTrigger => TriggerKind == RoutineTriggerKind.AudioPilotStartup;

        [JsonIgnore]
        public bool HasSteamBigPictureTrigger => TriggerKind == RoutineTriggerKind.SteamBigPicture;

        [JsonIgnore]
        public bool HasDeviceChangeTrigger => TriggerKind == RoutineTriggerKind.DeviceChange;

        [JsonIgnore]
        public bool HasScheduledTrigger => TriggerKind == RoutineTriggerKind.Scheduled;

        [JsonIgnore]
        public bool HasNetworkTrigger =>
            TriggerKind == RoutineTriggerKind.Network &&
            (NetworkTriggerDirection == NetworkTriggerDirection.Disconnect || !string.IsNullOrWhiteSpace(TriggerNetworkName));

        [JsonIgnore]
        public bool IsStatefulTrigger => CurrentTrigger.IsStateful;

        [JsonIgnore]
        internal RoutineTrigger RuntimeTrigger => CurrentTrigger;

        [JsonIgnore]
        public bool HasTrayMenuTrigger => ShowInTrayMenu;

        [JsonIgnore]
        public string DisplayName => $"{DisplayOrder}. {Name}";

        [JsonIgnore]
        public string StatusLabel => Enabled ? "Enabled" : "Disabled";

        [JsonIgnore]
        public string ListItemStatus => HasConflict ? $"{StatusLabel}, {ConflictSummary}" :
            HasHotkeyWarning ? $"{StatusLabel}, {HotkeyWarningSummary}" : $"{StatusLabel}, {LastRunStatusText}";

        [JsonIgnore]
        public bool HasConflict
        {
            get => _hasConflict;
            set => SetField(ref _hasConflict, value);
        }

        [JsonIgnore]
        public string ConflictSummary
        {
            get => _conflictSummary;
            set => SetField(ref _conflictSummary, value ?? string.Empty);
        }

        [JsonIgnore]
        public HotkeyWarningKind HotkeyWarningKind
        {
            get => _hotkeyWarningKind;
            set
            {
                if (!SetField(ref _hotkeyWarningKind, value))
                {
                    return;
                }

                OnPropertyChanged(nameof(HasHotkeyWarning));
            }
        }

        [JsonIgnore]
        public bool HasHotkeyWarning => HotkeyWarningKind != HotkeyWarningKind.None;

        [JsonIgnore]
        public string HotkeyWarningSummary
        {
            get => _hotkeyWarningSummary;
            set => SetField(ref _hotkeyWarningSummary, value ?? string.Empty);
        }

        [JsonIgnore]
        public DateTimeOffset? LastRunUtc
        {
            get => _lastRunUtc;
            set
            {
                if (!SetField(ref _lastRunUtc, value))
                {
                    return;
                }

                OnPropertyChanged(nameof(LastRunStatusText));
            }
        }

        [JsonIgnore]
        public RoutineLastRunState LastRunState
        {
            get => _lastRunState;
            set
            {
                if (!SetField(ref _lastRunState, value))
                {
                    return;
                }

                OnPropertyChanged(nameof(LastRunStatusText));
                OnPropertyChanged(nameof(HasLastRunStatus));
                OnPropertyChanged(nameof(HasLastRunBadge));
                OnPropertyChanged(nameof(LastRunBadgeText));
            }
        }

        [JsonIgnore]
        public string LastRunDetail
        {
            get => _lastRunDetail;
            set
            {
                string normalized = value ?? string.Empty;
                if (!SetField(ref _lastRunDetail, normalized))
                {
                    return;
                }

                OnPropertyChanged(nameof(LastRunStatusText));
            }
        }

        [JsonIgnore]
        internal string? LastRunSkipCode
        {
            get;
            set => SetField(ref field, value);
        }

        [JsonIgnore]
        public bool NotifyBeforeScheduledRun
        {
            get => CurrentTrigger.NotifyBeforeRun;
            set => SetTriggerField(CurrentTrigger.NotifyBeforeRun, newValue => CurrentTrigger = CurrentTrigger with { NotifyBeforeRun = newValue }, value);
        }

        [JsonIgnore]
        public TimeOnly ScheduleTime
        {
            get => CurrentTrigger.Time;
            set
            {
                if (!SetTriggerField(CurrentTrigger.Time, newValue => CurrentTrigger = CurrentTrigger with { Time = newValue }, value))
                {
                    return;
                }

                OnTriggerSummariesChanged();
            }
        }

        [JsonIgnore]
        public HashSet<DayOfWeek> ScheduleDays
        {
            get => CurrentTrigger.Days;
            set
            {
                HashSet<DayOfWeek> normalized = value ?? [];
                if (CurrentTrigger.Days.SetEquals(normalized))
                {
                    return;
                }

                CurrentTrigger = CurrentTrigger with { Days = normalized };
                OnPropertyChanged(nameof(ScheduleDays));
                OnTriggerSummariesChanged();
            }
        }

        [JsonIgnore]
        public string ScheduleTimeZoneId
        {
            get => CurrentTrigger.TimeZoneId;
            set
            {
                string normalized = string.IsNullOrWhiteSpace(value) ? TimeZoneInfo.Local.Id : value.Trim();
                if (string.Equals(CurrentTrigger.TimeZoneId, normalized, StringComparison.Ordinal))
                {
                    return;
                }

                CurrentTrigger = CurrentTrigger with { TimeZoneId = normalized };
                OnPropertyChanged(nameof(ScheduleTimeZoneId));
                OnPropertyChanged(nameof(ScheduleTimeZoneDisplay));
                OnPropertyChanged(nameof(ScheduleTimeZoneDetails));
                OnTriggerSummariesChanged();
            }
        }

        [JsonIgnore]
        public string TriggerNetworkName
        {
            get => CurrentTrigger.NetworkName;
            set
            {
                string normalized = _isDeserializing || TriggerKind == RoutineTriggerKind.Network
                    ? value ?? string.Empty
                    : string.Empty;
                if (!SetTriggerField(CurrentTrigger.NetworkName, newValue => CurrentTrigger = CurrentTrigger with { NetworkName = newValue }, normalized))
                {
                    return;
                }

                OnPropertyChanged(nameof(HasNetworkTrigger));
                OnTriggerSummariesChanged();
            }
        }

        [JsonIgnore]
        public NetworkTriggerDirection NetworkTriggerDirection
        {
            get => CurrentTrigger.NetworkDirection;
            set
            {
                NetworkTriggerDirection normalized = _isDeserializing || TriggerKind == RoutineTriggerKind.Network
                    ? value
                    : NetworkTriggerDirection.Connect;
                if (!SetTriggerField(CurrentTrigger.NetworkDirection, newValue => CurrentTrigger = CurrentTrigger with { NetworkDirection = newValue }, normalized))
                {
                    return;
                }

                OnTriggerSummariesChanged();
            }
        }

        [JsonIgnore]
        public string LastRunStatusText => BuildLastRunStatusText(DateTimeOffset.UtcNow, LocalizationService.English);

        [JsonIgnore]
        public bool HasLastRunStatus => LastRunState != RoutineLastRunState.Never;

        [JsonIgnore]
        public bool HasLastRunBadge => Enabled && LastRunState != RoutineLastRunState.Never;

        [JsonIgnore]
        public string LastRunBadgeText => LastRunState switch
        {
            RoutineLastRunState.Succeeded => "Ran",
            RoutineLastRunState.Failed => "Failed",
            RoutineLastRunState.WaitingForApp => "Waiting",
            RoutineLastRunState.Skipped => "Skipped",
            _ => string.Empty,
        };

        [JsonIgnore]
        public string ScheduleTimeZoneDisplay
        {
            get
            {
                if (!HasScheduledTrigger)
                {
                    return string.Empty;
                }

                return TimeZoneDisplayFormatter.FormatRoutineZone(ScheduleTimeZoneId);
            }
        }

        [JsonIgnore]
        public string ScheduleTimeZoneDetails
        {
            get
            {
                if (!HasScheduledTrigger)
                {
                    return string.Empty;
                }

                return TimeZoneDisplayFormatter.FormatRoutineZone(ScheduleTimeZoneId, details: true);
            }
        }

        [JsonIgnore]
        public string TriggerSummary
            => BuildTriggerSummary(true, LocalizationService.English);

        [JsonIgnore]
        public string RoutineDetailsTriggerSummary
            => BuildTriggerSummary(false, LocalizationService.English);

        [JsonIgnore]
        public bool HasRoutineDetailsOptions => HasApplicationDeviceRoutingOption || HasPerAppAudioOnlyOption || HasRestorePreviousAudioOption || PlaySoundAfterApplying || (HasTriggerDelay && Triggers.Count > 0);

        [JsonIgnore]
        public string RoutineDetailsOptionsSummary => BuildOptionsSummary(LocalizationService.English);

        internal string BuildOptionsSummary(LocalizationService localization)
        {
            List<string> options = [];
            if (HasApplicationDeviceRoutingOption) options.Add(localization["Routine_ApplicationAudioOnly"]);
            else if (HasPerAppAudioOnlyOption) options.Add(localization["Routine_PerAppAudioOption"]);
            if (HasTriggerDelay && Triggers.Count > 0) options.Add(localization.FormatKey("Routine_TriggerDelayOption", TriggerDelaySeconds));
            if (HasRestorePreviousAudioOption) options.Add(localization["Routine_RestorePreviousAudioOnDeactivate"]);
            if (PlaySoundAfterApplying) options.Add(localization["Routine_PlaySoundAfterApplying"]);
            return string.Join(" | ", options);
        }

        [JsonIgnore] public Func<LocalizationService, string> TriggerPresentation => localization => BuildTriggerSummary(true, localization);
        [JsonIgnore] public Func<LocalizationService, string> TriggerDetailsPresentation => localization => BuildTriggerSummary(false, localization);
        [JsonIgnore] public Func<LocalizationService, string> TargetPresentation => localization => BuildTargetSummary(Environment.NewLine, localization);
        [JsonIgnore] public Func<LocalizationService, string> TargetAppDisplayPresentation => localization => RoutineTriggerPathHelper.GetTriggerDisplayName(TargetAppPath, localization);
        [JsonIgnore] public Func<LocalizationService, string> OptionsPresentation => BuildOptionsSummary;
        [JsonIgnore] public Func<LocalizationService, string> ConditionsPresentation => localization => Conditions.BuildSummary(localization: localization);
        [JsonIgnore] public Func<LocalizationService, string> LastRunPresentation => localization => BuildLastRunStatusText(DateTimeOffset.UtcNow, localization);
        [JsonIgnore] public Func<LocalizationService, string> StatusPresentation => localization => localization[Enabled ? "Routine_Enabled" : "Routine_Disabled"];

        [JsonIgnore]
        public Func<LocalizationService, string> ListItemStatusPresentation => localization =>
        {
            // Match the visible row's priority and format relative time directly in the current language.
            string detail = HasConflict ? AppMessages.Translate(ConflictSummary, localization)
                : HasHotkeyWarning ? AppMessages.Translate(HotkeyWarningSummary, localization)
                : BuildLastRunStatusText(DateTimeOffset.UtcNow, localization);
            return $"{localization[Enabled ? "Routine_Enabled" : "Routine_Disabled"]}, {detail}";
        };

        private bool HasApplicationDeviceRoutingOption => RouteToApplication && (HasOutputTarget || HasInputTarget);

        private bool HasPerAppAudioOnlyOption => RouteToApplication && !HasOutputTarget && !HasInputTarget && HasAppAudioTarget;

        private bool HasRestorePreviousAudioOption => RestorePreviousAudioOnDeactivate && HasStatefulTriggers;

        internal string BuildTriggerSummary(bool includeRoutineOptions, LocalizationService localization, string separator = " | ")
        {
            var triggers = new List<string>();

            if (CurrentTrigger.FormatAutomaticSummary(localization, includeScheduleDetails: !includeRoutineOptions) is { } summary)
                triggers.Add(summary);
            bool includeRouting = includeRoutineOptions && HasApplicationDeviceRoutingOption;
            if (includeRouting && HasApplicationTrigger)
            {
                triggers.Add(localization["Routine_ApplicationAudioOnly"]);
                includeRouting = false;
            }
            for (int i = 1; i < Triggers.Count; i++)
            {
                var extra = Triggers[i];
                if (extra != null) triggers.Add(triggers.Count == 0 ? extra.FormatSummary(localization) : localization.FormatKey("Routine_Or", extra.FormatSummary(localization)));
            }
            if (includeRouting)
            {
                if (triggers.Count == 0 && string.IsNullOrWhiteSpace(Hotkey) && !HasTrayMenuTrigger)
                    triggers.Add(localization["Routine_RunManually"]);
                triggers.Add(localization["Routine_ApplicationAudioOnly"]);
            }
            if (includeRoutineOptions && HasTriggerDelay && Triggers.Count > 0)
            {
                triggers.Add(localization.FormatKey("Routine_TriggerDelaySummary", TriggerDelaySeconds));
            }
            if (!string.IsNullOrWhiteSpace(Hotkey))
            {
                triggers.Add(string.IsNullOrEmpty(HotkeyCycleGroup) ? localization.FormatKey("Routine_Hotkey", Hotkey) : localization.FormatKey("Routine_CycleGroup", HotkeyCycleGroup, Hotkey));
            }

            if (includeRoutineOptions && HasRestorePreviousAudioOption)
            {
                triggers.Add(localization["Routine_RestoreOnExit"]);
            }

            if (HasTrayMenuTrigger)
            {
                triggers.Add(localization["Routine_TrayMenu"]);
            }

            return triggers.Count > 0
                ? string.Join(separator, triggers)
                : localization["Routine_RunManually"];
        }

        [JsonIgnore]
        public string TargetKindBadgeText => HasCommunicationsTarget || AppAudioRules?.Exists(static r => r is { HasRoute: true }) == true ? "Devices" : (HasOutputTarget, HasInputTarget, HasVolumeTarget || HasMuteTarget || HasAppMuteTarget || HasAnyAppMuteRule || HasInputMonitoringTarget) switch
        {
            (true, true, _) => "Out + In",
            (true, false, _) => "Out",
            (false, true, _) => "In",
            (false, false, true) => HasVolumeTarget ? "Vol" : (HasMuteTarget || HasAppMuteTarget || HasAnyAppMuteRule) ? "Mute" : "Monitor",
            _ => string.Empty,
        };

        [JsonIgnore]
        public string TargetSummary => BuildTargetSummary(" | ", LocalizationService.English);

        [JsonIgnore]
        public string RoutineDetailsTargetSummary => BuildTargetSummary(Environment.NewLine, LocalizationService.English);

        internal string BuildTargetSummary(string separator, LocalizationService localization)
        {
            var parts = new List<string>();
            if (RouteToApplication) parts.Add(localization.FormatKey("Routine_App", RoutineTriggerPathHelper.GetTriggerDisplayName(TargetAppPath, localization)));

            if (HasOutputTarget)
            {
                parts.Add(localization.FormatKey("Routine_Output", OutputDeviceName));
            }

            if (HasInputTarget)
            {
                parts.Add(localization.FormatKey("Routine_Input", InputDeviceName));
            }

            if (HasAppVolumeTarget)
            {
                parts.Add(localization.FormatKey(AppVolumeLowerOnly ? "Routine_AppMaximum" : "Routine_AppLevel", AppVolumePercent.GetValueOrDefault().ToString("0.#", CultureInfo.CurrentCulture)));
            }

            if (HasAppMuteTarget)
            {
                parts.Add(localization.FormatKey("Routine_AppMuteTarget", localization.FormatValue(AppMuteAction)));
            }

            if (CommunicationsOutput != null) parts.Add(localization.FormatKey("Routine_CommsOutput", CommunicationsOutput.Name));
            if (CommunicationsInput != null) parts.Add(localization.FormatKey("Routine_CommsInput", CommunicationsInput.Name));

            if (HasOutputVolumeTarget)
            {
                parts.Add(localization.FormatKey(OutputVolumeLowerOnly ? "Routine_OutputMaximum" : "Routine_OutputLevel", OutputVolumePercent.GetValueOrDefault().ToString("0.#", CultureInfo.CurrentCulture)));
            }

            if (HasInputVolumeTarget)
            {
                parts.Add(localization.FormatKey("Routine_InputLevel", InputVolumePercent.GetValueOrDefault().ToString("0.#", CultureInfo.CurrentCulture)));
            }

            if (OutputMuteAction != RoutineMuteAction.Unchanged) parts.Add(localization.FormatKey("Routine_Output", localization.FormatValue(OutputMuteAction)));
            if (InputMuteAction != RoutineMuteAction.Unchanged) parts.Add(localization.FormatKey("Routine_Input", localization.FormatValue(InputMuteAction)));
            if (InputMonitoringAction != RoutineInputMonitoringAction.Unchanged)
                parts.Add(localization.FormatKey("Routine_InputMonitoringTarget", localization[InputMonitoringAction == RoutineInputMonitoringAction.Enable ? "RoutineChoice_Enable" : "RoutineChoice_Disable"]));
            if (AppAudioRules is { Count: > 0 })
            {
                foreach (RoutineAppAudioRule rule in EnumerateValidAppAudioRules())
                {
                    parts.Add(rule.FormatSummary(localization, RestorePreviousAudioOnDeactivate));
                }
            }
            return parts.Count > 0
                ? string.Join(separator, parts)
                : string.Empty;
        }

        public AudioRoutine Clone(bool includeTriggers = true)
        {
            return new AudioRoutine
            {
                Id = Id,
                Name = Name,
                Enabled = Enabled,
                OutputDeviceId = OutputDeviceId,
                CommunicationsOutput = CommunicationsOutput,
                CommunicationsInput = CommunicationsInput,
                OutputDeviceStableId = OutputDeviceStableId,
                OutputDeviceName = OutputDeviceName,
                InputDeviceId = InputDeviceId,
                InputDeviceStableId = InputDeviceStableId,
                InputDeviceName = InputDeviceName,
                OutputVolumePercent = OutputVolumePercent,
                OutputVolumeLowerOnly = OutputVolumeLowerOnly,
                InputVolumePercent = InputVolumePercent,
                AppVolumePercent = AppVolumePercent,
                AppVolumeLowerOnly = AppVolumeLowerOnly,
                AppMuteAction = AppMuteAction,
                AppAudioRules = AppAudioRules is { Count: > 0 } ? [.. AppAudioRules.Select(static rule => rule?.Clone()!)] : null,
                OutputMuteAction = OutputMuteAction,
                InputMuteAction = InputMuteAction,
                InputMonitoringAction = InputMonitoringAction,
                Hotkey = Hotkey,
                HotkeyCycleGroup = HotkeyCycleGroup,
                TriggerDelaySeconds = TriggerDelaySeconds,
                Triggers = includeTriggers ? [.. Triggers.Select(static trigger => trigger?.Copy()!)] : [],
                TriggerIdentity = TriggerIdentity,
                Conditions = Conditions,
                RouteToApplication = RouteToApplication,
                TargetAppPath = TargetAppPath,
                ShowInTrayMenu = ShowInTrayMenu,
                PlaySoundAfterApplying = PlaySoundAfterApplying,
                RestorePreviousAudioOnDeactivate = RestorePreviousAudioOnDeactivate,
                DisplayOrder = DisplayOrder,
                HotkeyWarningKind = HotkeyWarningKind,
                HotkeyWarningSummary = HotkeyWarningSummary,
            };
        }

        public void RefreshLastRunStatusText()
        {
            OnPropertyChanged(nameof(LastRunStatusText));
        }

        public event PropertyChangedEventHandler? PropertyChanged;

        private bool SetField<T>(ref T field, T value, [CallerMemberName] string? propertyName = null)
        {
            if (EqualityComparer<T>.Default.Equals(field, value))
            {
                return false;
            }

            field = value;
            OnPropertyChanged(propertyName);
            return true;
        }

        private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
        {
            if (propertyName is nameof(LastRunStatusText) or nameof(HasConflict) or nameof(ConflictSummary)
                or nameof(HasHotkeyWarning) or nameof(HotkeyWarningSummary))
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(ListItemStatus)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
            if (propertyName == nameof(RestorePreviousAudioOnDeactivate) && AppAudioRules?.Exists(static rule => rule?.ReturnFadeMilliseconds != null) == true)
                OnPropertyChanged(nameof(TargetSummary));
            if (propertyName == nameof(TargetSummary))
                PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(RoutineDetailsTargetSummary)));
        }

        private void OnTriggerSummariesChanged()
        {
            OnPropertyChanged(nameof(TriggerSummary));
            OnPropertyChanged(nameof(RoutineDetailsTriggerSummary));
            OnRoutineDetailsOptionsChanged();
        }

        private void OnRoutineDetailsOptionsChanged()
        {
            OnPropertyChanged(nameof(HasRoutineDetailsOptions));
            OnPropertyChanged(nameof(RoutineDetailsOptionsSummary));
        }

        private string BuildLastRunStatusText(DateTimeOffset now, LocalizationService localization)
        {
            return LastRunState switch
            {
                RoutineLastRunState.WaitingForApp => localization["Routine_LastRunWaitingForAppAudio"],
                RoutineLastRunState.Never => localization["Routine_LastRunNever"],
                _ => BuildCompletedLastRunStatusText(now, localization),
            };
        }

        private string BuildCompletedLastRunStatusText(DateTimeOffset now, LocalizationService localization)
        {
            string relativeTime = LastRunUtc.HasValue
                ? FormatRelativeTime(now - LastRunUtc.Value, localization)
                : localization["Routine_Recently"];
            string statusSuffix = LastRunState switch
            {
                RoutineLastRunState.Succeeded => string.Empty,
                RoutineLastRunState.Failed => localization["Diag_Failed"],
                RoutineLastRunState.Skipped => string.IsNullOrWhiteSpace(LastRunDetail) ? localization["Routine_Skipped"] : AppMessages.Translate(LastRunDetail, localization),
                _ => string.IsNullOrWhiteSpace(LastRunDetail) ? string.Empty : AppMessages.Translate(LastRunDetail, localization),
            };

            return string.IsNullOrWhiteSpace(statusSuffix)
                ? localization.FormatKey("Routine_LastRun", relativeTime)
                : localization.FormatKey("Routine_LastRunStatus", relativeTime, statusSuffix);
        }

        private static string FormatRelativeTime(TimeSpan elapsed, LocalizationService localization)
        {
            if (elapsed < TimeSpan.Zero)
            {
                elapsed = TimeSpan.Zero;
            }

            if (elapsed < TimeSpan.FromSeconds(5))
            {
                return localization["Routine_JustNow"];
            }

            if (elapsed < TimeSpan.FromMinutes(1))
            {
                return localization.FormatKey("Routine_AgoSeconds", Math.Max(1, (int)Math.Floor(elapsed.TotalSeconds)).ToString(CultureInfo.InvariantCulture));
            }

            if (elapsed < TimeSpan.FromHours(1))
            {
                return localization.FormatKey("Routine_AgoMinutes", Math.Max(1, (int)Math.Floor(elapsed.TotalMinutes)).ToString(CultureInfo.InvariantCulture));
            }

            if (elapsed < TimeSpan.FromDays(1))
            {
                return localization.FormatKey("Routine_AgoHours", Math.Max(1, (int)Math.Floor(elapsed.TotalHours)).ToString(CultureInfo.InvariantCulture));
            }

            return localization.FormatKey("Routine_AgoDays", Math.Max(1, (int)Math.Floor(elapsed.TotalDays)).ToString(CultureInfo.InvariantCulture));
        }
    }
}
