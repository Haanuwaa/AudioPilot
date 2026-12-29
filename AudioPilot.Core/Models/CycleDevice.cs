using System.ComponentModel;
using System.Runtime.CompilerServices;
using System.Text.Json.Serialization;
using AudioPilot.Localization;

namespace AudioPilot.Models
{
    public class CycleDevice : INotifyPropertyChanged
    {
        public string Id { get; set; } = "";
        public string Name { get; set; } = "";
        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public string? StableId { get; set; }

        private decimal? _maxVolumePercent;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public decimal? MaxVolumePercent
        {
            get => _maxVolumePercent;
            set
            {
                if (_maxVolumePercent == value && _maxVolumePercent?.Scale == value?.Scale) return;
                _maxVolumePercent = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasVolumeCap));
                OnPropertyChanged(nameof(DisplayName));
            }
        }

        [JsonIgnore]
        public bool HasVolumeCap => _maxVolumePercent.HasValue;

        private int? _stereoBalancePercent;

        [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
        public int? StereoBalancePercent
        {
            get => _stereoBalancePercent;
            set
            {
                if (_stereoBalancePercent == value) return;
                _stereoBalancePercent = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(HasStereoBalance));
                OnPropertyChanged(nameof(DisplayName));
            }
        }

        [JsonIgnore]
        public bool HasStereoBalance => _stereoBalancePercent is int balance && balance != 0;

        private int _displayOrder = 1;

        [JsonIgnore]
        public int DisplayOrder
        {
            get => _displayOrder;
            set
            {
                if (_displayOrder == value) return;
                _displayOrder = value;
                OnPropertyChanged();
                OnPropertyChanged(nameof(DisplayName));
            }
        }

        [JsonIgnore]
        public string DisplayName => FormatDisplayName(LocalizationService.Default);

        [JsonIgnore]
        public Func<LocalizationService, string> DisplayNamePresentation => FormatDisplayName;

        // List automation peers already expose the position within the switch order.
        [JsonIgnore]
        public Func<LocalizationService, string> NameWithBadgesPresentation => FormatNameWithBadges;

        internal string FormatDisplayName(LocalizationService localization) => $"{DisplayOrder}. {FormatNameWithBadges(localization)}";

        private string FormatNameWithBadges(LocalizationService localization)
        {
            string? capBadge = _maxVolumePercent is decimal cap
                ? localization.FormatKey("Device_VolumeCapBadge", VolumePercent.Format(OutputVolumeCapPolicy.NormalizeCap(cap)!.Value))
                : null;
            string? balanceBadge = _stereoBalancePercent is int rawBalance
                && OutputStereoBalancePolicy.NormalizeBalance(rawBalance) is int balance
                ? localization.FormatKey(balance < 0 ? "Device_StereoBalanceLeftBadge" : "Device_StereoBalanceRightBadge", Math.Abs(balance))
                : null;

            if (capBadge != null && balanceBadge != null)
            {
                return $"{Name} ({capBadge}, {balanceBadge})";
            }

            if (capBadge != null)
            {
                return $"{Name} ({capBadge})";
            }

            if (balanceBadge != null)
            {
                return $"{Name} ({balanceBadge})";
            }

            return Name;
        }

        internal void RefreshDisplayName() => OnPropertyChanged(nameof(DisplayName));

        [JsonIgnore]
        public bool IsUnavailableMonitorOutput { get; set; }

        // Closed WPF selectors use the primary text for type-ahead and value change events.
        [JsonIgnore]
        public string ChoiceText => LocalizationService.Default.FormatValue(ChoiceLabel);

        [JsonIgnore]
        public object ChoiceLabel
        {
            get
            {
                if (string.IsNullOrWhiteSpace(Name) && (Id.Length != 0 || !string.IsNullOrEmpty(StableId)))
                    return new LocalizedText("Mixer_UnavailableDevice");
                if (Id.Length == 0)
                {
                    return Name switch
                    {
                        "Leave unchanged" => new LocalizedText("RoutineChoice_LeaveUnchanged"),
                        "Default output" => new LocalizedText("Device_DefaultOutput"),
                        _ => Name,
                    };
                }

                return IsUnavailableMonitorOutput ? new LocalizedText("Device_ConfiguredOutputUnavailable", Name) : Name;
            }
        }

        public CycleDevice Clone()
        {
            return new CycleDevice
            {
                Id = Id,
                Name = Name,
                StableId = StableId,
                MaxVolumePercent = MaxVolumePercent,
                StereoBalancePercent = StereoBalancePercent,
                DisplayOrder = DisplayOrder,
                IsUnavailableMonitorOutput = IsUnavailableMonitorOutput,
            };
        }

        public event PropertyChangedEventHandler? PropertyChanged;
        private void OnPropertyChanged([CallerMemberName] string? propertyName = null)
            => PropertyChanged?.Invoke(this, new PropertyChangedEventArgs(propertyName));
    }
}
