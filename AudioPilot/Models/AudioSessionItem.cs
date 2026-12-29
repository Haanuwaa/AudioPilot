using System.ComponentModel;
using AudioPilot.Localization;

namespace AudioPilot.Models
{
    public class AudioSessionItem(
        string displayName,
        float volume,
        bool isOutputEndpoint,
        bool isInputEndpoint,
        bool isSystemSounds = false,
        uint? processId = null,
        bool isMuted = false,
        string? processName = null,
        string sessionInstanceId = "",
        string endpointId = "",
        int sessionCount = 1,
        string endpointName = "",
        NAudio.CoreAudioApi.Role? endpointRole = null,
        string? endpointStableId = null) : INotifyPropertyChanged
    {
        private static readonly PropertyChangedEventArgs VolumeChangedArgs = new(nameof(Volume));
        private static readonly PropertyChangedEventArgs MuteChangedArgs = new(nameof(IsMuted));
        private static readonly PropertyChangedEventArgs ActiveDeviceUseChangedArgs = new(nameof(ActiveDeviceUse));
        private float _volume = volume;
        private bool _isMuted = isMuted;
        private bool _suppressVolumeChanged;
        private bool _suppressMuteChanged;
        private long _volumeEditRevision;
        private long _muteEditRevision;
        private long _pendingVolumeRevision = -1;
        private long _pendingMuteRevision = -1;
        private bool _isGroupSelected;
        private ApplicationRoutingDetails? _routingDetails;

        public bool IsApplication => ProcessId.GetValueOrDefault() != 0 && !IsOutputEndpoint && !IsInputEndpoint && !IsSystemSounds;
        public bool IsGroupSelected { get => _isGroupSelected; internal set { if (_isGroupSelected == value) return; _isGroupSelected = value; PropertyChanged?.Invoke(this, new(nameof(IsGroupSelected))); } }
        public bool IsRoutingExpanded => _routingDetails != null;
        public ApplicationRoutingDetails? RoutingDetails
        {
            get => _routingDetails;
            internal set { _routingDetails = value; PropertyChanged?.Invoke(this, new(nameof(RoutingDetails))); PropertyChanged?.Invoke(this, new(nameof(IsRoutingExpanded))); }
        }
        internal long? ProcessStartedTicks { get; set; }
        internal string? MixerPinKey { get; set; }
        internal bool IsRecordingApplication { get; set; }
        public bool IsInputRow => IsInputEndpoint || IsRecordingApplication;
        public bool CanEditLevel => !IsRecordingApplication || ActiveDeviceUse == AudioSessionDeviceUse.One && !string.IsNullOrWhiteSpace(EndpointId);
        public LocalizedText? RecordingStatus => CanEditLevel ? null : new(ActiveDeviceUse == AudioSessionDeviceUse.Multiple ? "Mixer_MultipleInputs" : "Mixer_NoActiveInput");

        internal bool MatchesEndpointEdit(string queuedId, string currentId) =>
            !string.IsNullOrWhiteSpace(queuedId)
            && string.Equals(queuedId, currentId, StringComparison.OrdinalIgnoreCase)
            && string.Equals(queuedId, EndpointId, StringComparison.OrdinalIgnoreCase);

        internal bool CanEditRecordingEndpoint(string endpointId) => IsRecordingApplication && CanEditLevel
            && string.Equals(EndpointId, endpointId, StringComparison.OrdinalIgnoreCase);

        internal AudioSessionDeviceUse ActiveDeviceUse { get; private set; }
        public bool SharesInput { get; private set; }
        public Func<LocalizationService, string> VolumeHelp => SharesInput
            ? static loc => $"{loc["Mixer_SharedInputHelp"]} {loc["Ui_RightClickTheSliderKnobOrPressSpace"]}"
            : static loc => loc["Ui_RightClickTheSliderKnobOrPressSpace"];

        internal void UpdateActiveDeviceUse(AudioSessionDeviceUse use, bool sharesInput = false)
        {
            bool shared = use == AudioSessionDeviceUse.One && sharesInput;
            if (SharesInput != shared)
            {
                SharesInput = shared;
                PropertyChanged?.Invoke(this, new(nameof(SharesInput)));
                PropertyChanged?.Invoke(this, new(nameof(VolumeHelp)));
            }
            if (ActiveDeviceUse == use) return;
            ActiveDeviceUse = use;
            PropertyChanged?.Invoke(this, ActiveDeviceUseChangedArgs);
            if (IsRecordingApplication)
            {
                PropertyChanged?.Invoke(this, new(nameof(CanEditLevel)));
                PropertyChanged?.Invoke(this, new(nameof(RecordingStatus)));
            }
        }

        internal long VolumeEditRevision => Interlocked.Read(ref _volumeEditRevision);
        internal long MuteEditRevision => Interlocked.Read(ref _muteEditRevision);
        internal bool HasPendingVolumeEdit => Interlocked.Read(ref _pendingVolumeRevision) >= 0;
        internal bool HasPendingMuteEdit => Interlocked.Read(ref _pendingMuteRevision) >= 0;

        internal void BeginVolumeEdit(long revision) => Interlocked.Exchange(ref _pendingVolumeRevision, revision);
        internal void BeginMuteEdit(long revision) => Interlocked.Exchange(ref _pendingMuteRevision, revision);
        internal void CompleteVolumeEdit(long revision) => Interlocked.CompareExchange(ref _pendingVolumeRevision, -1, revision);
        internal void CompleteMuteEdit(long revision) => Interlocked.CompareExchange(ref _pendingMuteRevision, -1, revision);

        public string DisplayName { get; private set; } = displayName;
        private string? _routeName;
        private bool _multipleDevices;
        public object MixerLabel => _multipleDevices
            ? new LocalizedText("Mixer_WithRoute", DisplayName, new LocalizedText(IsInputRow ? "Mixer_MultipleInputs" : "Mixer_MultipleOutputs"))
            : _routeName != null ? new LocalizedText("Mixer_WithRoute", DisplayName, _routeName) : DisplayName;

        internal void UpdateRouteCue(string? defaultId)
        {
            bool multiple = ActiveDeviceUse == AudioSessionDeviceUse.Multiple;
            string? name = ActiveDeviceUse == AudioSessionDeviceUse.One && !string.IsNullOrWhiteSpace(defaultId)
                && !string.IsNullOrWhiteSpace(EndpointId) && !string.IsNullOrWhiteSpace(EndpointName)
                && !string.Equals(defaultId, EndpointId, StringComparison.OrdinalIgnoreCase) ? EndpointName : null;
            if (_multipleDevices == multiple && _routeName == name) return;
            _multipleDevices = multiple;
            _routeName = name;
            PropertyChanged?.Invoke(this, new(nameof(MixerLabel)));
        }
        public object DisplayLabel => DisplayName switch
        {
            "Output Volume" when IsOutputEndpoint => new LocalizedText("Mixer_OutputVolume"),
            "Input Volume" when IsInputEndpoint => new LocalizedText("Mixer_InputVolume"),
            "System Sounds" when IsSystemSounds => new LocalizedText("Mixer_SystemSounds"),
            _ => DisplayName,
        };
        public bool IsOutputEndpoint { get; } = isOutputEndpoint;
        public bool IsInputEndpoint { get; } = isInputEndpoint;
        public bool IsSystemSounds { get; } = isSystemSounds;
        public uint? ProcessId { get; } = processId;
        public string? ProcessName { get; private set; } = processName;
        public string SessionInstanceId { get; private set; } = sessionInstanceId;
        public string EndpointId { get; private set; } = endpointId;
        public string? EndpointStableId { get; private set; } = endpointStableId;
        public int SessionCount { get; private set; } = sessionCount;
        public bool IsEndpoint => IsOutputEndpoint || IsInputEndpoint;
        public string EndpointName { get; private set; } = endpointName;
        public NAudio.CoreAudioApi.Role? EndpointRole { get; private set; } = endpointRole;
        public object EndpointLabel => string.IsNullOrWhiteSpace(EndpointName) ? new LocalizedText("Mixer_DeviceUnavailable") : EndpointName;
        public object EndpointDescription
        {
            get
            {
                if (!IsEndpoint) return DisplayLabel;
                object description = EndpointRole is { } role
                    ? new LocalizedText("Mixer_RoleDevice", role switch
                    {
                        NAudio.CoreAudioApi.Role.Communications => new LocalizedText("Ui_Communications"),
                        NAudio.CoreAudioApi.Role.Console => new LocalizedText("Ui_Console"),
                        _ => new LocalizedText("Picker_MultimediaRole"),
                    }, EndpointLabel) : EndpointLabel;
                return IsInputEndpoint ? new LocalizedText("Mixer_InputVolumeHelp", description) : description;
            }
        }

        public float Volume
        {
            get => _volume;
            set
            {
                if (Math.Abs(_volume - value) < 0.01f) return;
                if (!_suppressVolumeChanged) Interlocked.Increment(ref _volumeEditRevision);
                _volume = value;
                PropertyChanged?.Invoke(this, VolumeChangedArgs);
                if (!_suppressVolumeChanged)
                {
                    VolumeChanged?.Invoke(this);
                }
            }
        }

        public bool IsMuted
        {
            get => _isMuted;
            set
            {
                if (_isMuted == value) return;
                if (!_suppressMuteChanged) Interlocked.Increment(ref _muteEditRevision);
                _isMuted = value;
                PropertyChanged?.Invoke(this, MuteChangedArgs);
                if (!_suppressMuteChanged)
                {
                    MuteChanged?.Invoke(this);
                }
            }
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        public event Action<AudioSessionItem>? VolumeChanged;
        public event Action<AudioSessionItem>? MuteChanged;

        internal void SetDisplayNameFromSystem(string value)
        {
            if (string.Equals(DisplayName, value, StringComparison.Ordinal))
            {
                return;
            }

            DisplayName = value;
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayName)));
            PropertyChanged?.Invoke(this, new(nameof(MixerLabel)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(DisplayLabel)));
            PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(nameof(EndpointDescription)));
        }

        public void UpdateRoutingMetadataFromSystem(string? processName, string sessionInstanceId, string endpointId, int sessionCount = 1,
            string? endpointName = null, NAudio.CoreAudioApi.Role? endpointRole = null, string? endpointStableId = null)
        {
            if (endpointName != null || !string.Equals(EndpointId, endpointId, StringComparison.OrdinalIgnoreCase))
            {
                string name = endpointName ?? string.Empty;
                if (!string.Equals(EndpointName, name, StringComparison.Ordinal) || EndpointRole != endpointRole)
                {
                    EndpointName = name;
                    EndpointRole = endpointRole;
                    PropertyChanged?.Invoke(this, new(nameof(EndpointLabel)));
                    PropertyChanged?.Invoke(this, new(nameof(EndpointDescription)));
                }
            }
            if (endpointStableId != null || !string.Equals(EndpointId, endpointId, StringComparison.OrdinalIgnoreCase))
            {
                EndpointStableId = endpointStableId;
            }
            ProcessName = processName;
            bool sessionChanged = !string.Equals(SessionInstanceId, sessionInstanceId, StringComparison.Ordinal);
            SessionInstanceId = sessionInstanceId;
            bool couldEdit = CanEditLevel;
            EndpointId = endpointId;
            if (couldEdit != CanEditLevel)
            {
                PropertyChanged?.Invoke(this, new(nameof(CanEditLevel)));
                PropertyChanged?.Invoke(this, new(nameof(RecordingStatus)));
            }
            SessionCount = sessionCount;
            if (sessionChanged) PropertyChanged?.Invoke(this, new(nameof(SessionInstanceId)));
        }

        public void SetVolumeFromSystem(float value)
        {
            if (Math.Abs(_volume - value) < 0.01f)
            {
                return;
            }

            _suppressVolumeChanged = true;
            try
            {
                Volume = value;
            }
            finally
            {
                _suppressVolumeChanged = false;
            }
        }

        public void SetMuteFromSystem(bool value)
        {
            if (_isMuted == value)
            {
                return;
            }

            _suppressMuteChanged = true;
            try
            {
                IsMuted = value;
            }
            finally
            {
                _suppressMuteChanged = false;
            }
        }

        public void SetStateFromSystem(float volume, bool isMuted)
        {
            bool volumeChanged = Math.Abs(_volume - volume) >= 0.01f;
            bool muteChanged = _isMuted != isMuted;
            if (!volumeChanged && !muteChanged)
            {
                return;
            }

            _suppressVolumeChanged = true;
            _suppressMuteChanged = true;
            try
            {
                if (volumeChanged)
                {
                    Volume = volume;
                }

                if (muteChanged)
                {
                    IsMuted = isMuted;
                }
            }
            finally
            {
                _suppressMuteChanged = false;
                _suppressVolumeChanged = false;
            }
        }
    }
}
