using System.Globalization;
using System.Runtime.CompilerServices;
using AudioPilot.Models;

namespace AudioPilot.ViewModels;

internal sealed partial class RoutineTriggerDraftViewModel
{
    private static readonly PlaybackSignalSettings DefaultSignal = new();
    public bool IsPlaybackSelected => IsApplicationTriggerSelected && ApplicationTriggerMode == ApplicationTriggerMode.PlaybackActive;
    public bool ShowSignalSettings => IsPlaybackSelected && DetectionIndex == 1;
    public bool ShowSpeechSettings => IsPlaybackSelected && DetectionIndex == 2;
    public bool ShowSpeechMicrophone => ShowSpeechSettings && SpeechSourceIndex != (int)SpeechSource.Application;
    public bool ShowSpeechConversation => ShowSpeechSettings && SpeechSourceIndex == (int)SpeechSource.Conversation;
    public bool ShowSignalTiming => ShowSignalSettings || ShowSpeechSettings;
    public bool ShowLifetimeDescription => !ShowSignalTiming;

    public int DetectionIndex
    {
        get;
        set
        {
            if (field == value || value is < 0 or > 2) return;
            field = value;
            SignalChanged();
            NotifySignalVisibility();
            NotifyTiming();
        }
    }

    public int SpeechSourceIndex
    {
        get;
        set
        {
            if (field == value || !Enum.IsDefined((SpeechSource)value)) return;
            field = value;
            SignalChanged();
            OnPropertyChanged(nameof(ShowSpeechMicrophone));
            OnPropertyChanged(nameof(ShowSpeechConversation));
            OnPropertyChanged(nameof(ShowApplicationTriggerPathInput));
        }
    }

    public int SpeechSensitivityIndex
    {
        get;
        set
        {
            if (field == value || !Enum.IsDefined((SpeechSensitivity)value)) return;
            field = value;
            SignalChanged();
        }
    } = (int)SpeechSensitivity.Balanced;

    public bool RequireAppCapture
    {
        get;
        set { if (field != value) { field = value; SignalChanged(); } }
    }

    // Inherit each setting independently. An empty minimum follows later app edits
    // and remains distinct from an explicit zero (immediate activation).
    public int SpeechMicrophoneSensitivityIndex
    {
        get;
        set
        {
            if (field == value || (value != 0 && !Enum.IsDefined((SpeechSensitivity)(value - 1)))) return;
            field = value;
            SignalChanged();
        }
    }

    public string SpeechMicrophoneMinimum
    {
        get;
        set { if (field != value) { field = value; SignalChanged(); } }
    } = "";

    public bool IsMicrophoneTuningExpanded
    {
        get;
        set { if (field != value) { field = value; OnPropertyChanged(nameof(IsMicrophoneTuningExpanded)); } }
    }

    private string _microphoneId = string.Empty;
    private List<SpeechMicrophoneChoice>? _speechMicrophones;

    internal sealed record SpeechMicrophoneChoice(string Id, string? Name)
    {
        public bool IsDefault => Id.Length == 0;
        public bool IsMissing => !IsDefault && Name == null;
    }

    public IReadOnlyList<SpeechMicrophoneChoice> SpeechMicrophones
    {
        get
        {
            if (_speechMicrophones != null) return _speechMicrophones;
            List<SpeechMicrophoneChoice> choices = [new(string.Empty, null)];
            foreach (var device in RoutineDeviceChoices)
                if (!device.Playback && !string.IsNullOrWhiteSpace(device.Id)) choices.Add(new(device.Id, device.Name));
            // A disconnected microphone must never silently switch to the default.
            if (_microphoneId.Length != 0 && !choices.Exists(IsSelectedMicrophone)) choices.Add(new(_microphoneId, null));
            return _speechMicrophones = choices;
        }
    }

    private bool IsSelectedMicrophone(SpeechMicrophoneChoice device) =>
        string.Equals(device.Id, _microphoneId, StringComparison.OrdinalIgnoreCase);

    public SpeechMicrophoneChoice? SelectedSpeechMicrophone
    {
        get => SpeechMicrophones.FirstOrDefault(IsSelectedMicrophone);
        set
        {
            if (_updatingDeviceChoices || value == null || IsSelectedMicrophone(value)) return;
            _microphoneId = value.Id;
            SignalChanged();
        }
    }

    private void RefreshSpeechMicrophones()
    {
        _speechMicrophones = null;
        OnPropertyChanged(nameof(SpeechMicrophones));
        OnPropertyChanged(nameof(SelectedSpeechMicrophone));
    }

    public int SignalThreshold
    {
        get;
        set
        {
            if (field == value) return;
            field = value;
            if (_releaseDb >= value) _releaseDb = MaximumReleaseDb;
            SignalChanged();
            OnPropertyChanged(nameof(MaximumReleaseDb));
            OnPropertyChanged(nameof(SignalReleaseThreshold));
        }
    } = DefaultSignal.ThresholdDb;

    private int? _releaseDb;
    public int MaximumReleaseDb => Math.Max(SignalThreshold, PlaybackSignalSettings.MinimumThresholdDb) - 1;
    public bool IsReleaseExpanded
    {
        get;
        set { if (field != value) { field = value; OnPropertyChanged(nameof(IsReleaseExpanded)); } }
    }

    public bool AutomaticRelease
    {
        get => _releaseDb == null;
        set
        {
            if (value == AutomaticRelease) return;
            _releaseDb = value ? null : SignalReleaseThreshold;
            SignalChanged();
            OnPropertyChanged(nameof(SignalReleaseThreshold));
        }
    }

    public int SignalReleaseThreshold
    {
        get => _releaseDb ?? SignalThreshold - PlaybackSignalSettings.HysteresisDb;
        set
        {
            // A change to the activation slider also coerces the release slider.
            // That binding must not turn automatic tracking into a manual value.
            if (AutomaticRelease) return;
            int next = Math.Clamp(value, PlaybackSignalSettings.MinimumReleaseThresholdDb, MaximumReleaseDb);
            if (_releaseDb == next) return;
            _releaseDb = next;
            SignalChanged();
        }
    }

    // Retain both timing drafts when the user compares level and speech detection.
    private sealed class Timing(int quiet, int minimum, int cooldown)
    {
        public string Quiet = quiet.ToString(CultureInfo.CurrentCulture);
        public string Minimum = minimum.ToString(CultureInfo.CurrentCulture);
        public string Cooldown = cooldown.ToString(CultureInfo.CurrentCulture);
        public bool Expanded;
    }

    private static readonly SpeechSettings DefaultSpeech = new();
    private Timing _levelTiming = new(DefaultSignal.QuietMilliseconds, DefaultSignal.MinimumActiveMilliseconds, DefaultSignal.CooldownMilliseconds);
    private Timing _speechTiming = new(DefaultSpeech.QuietMilliseconds, DefaultSpeech.MinimumActiveMilliseconds, DefaultSpeech.CooldownMilliseconds);
    private Timing CurrentTiming => DetectionIndex == 2 ? _speechTiming : _levelTiming;

    public bool IsSignalTimingExpanded
    {
        get => CurrentTiming.Expanded;
        set
        {
            if (CurrentTiming.Expanded == value) return;
            CurrentTiming.Expanded = value;
            OnPropertyChanged(nameof(IsSignalTimingExpanded));
        }
    }

    public string SignalQuiet
    {
        get => CurrentTiming.Quiet;
        set { if (CurrentTiming.Quiet != value) { CurrentTiming.Quiet = value; SignalChanged(); } }
    }

    public string SignalMinimum
    {
        get => CurrentTiming.Minimum;
        set { if (CurrentTiming.Minimum != value) { CurrentTiming.Minimum = value; SignalChanged(); } }
    }

    public string SignalCooldown
    {
        get => CurrentTiming.Cooldown;
        set { if (CurrentTiming.Cooldown != value) { CurrentTiming.Cooldown = value; SignalChanged(); } }
    }

    private void NotifyTiming()
    {
        OnPropertyChanged(nameof(IsSignalTimingExpanded));
        OnPropertyChanged(nameof(SignalQuiet));
        OnPropertyChanged(nameof(SignalMinimum));
        OnPropertyChanged(nameof(SignalCooldown));
    }

    private void SignalChanged([CallerMemberName] string? name = null)
    {
        ClearErrorIfSet();
        OnPropertyChanged(name);
    }

    private void NotifySignalVisibility()
    {
        OnPropertyChanged(nameof(IsPlaybackSelected));
        OnPropertyChanged(nameof(ShowSignalSettings));
        OnPropertyChanged(nameof(ShowLifetimeDescription));
        OnPropertyChanged(nameof(ShowSpeechSettings));
        OnPropertyChanged(nameof(ShowSpeechMicrophone));
        OnPropertyChanged(nameof(ShowSpeechConversation));
        OnPropertyChanged(nameof(ShowSignalTiming));
        OnPropertyChanged(nameof(ShowStreamReleaseDelay));
        OnPropertyChanged(nameof(ShowApplicationTriggerPathInput));
    }

    private void LoadSignal(PlaybackSignalSettings? signal, SpeechSettings? speech)
    {
        DetectionIndex = speech != null ? 2 : signal != null ? 1 : 0;
        signal ??= DefaultSignal;
        speech ??= DefaultSpeech;
        SignalThreshold = signal.ThresholdDb;
        _releaseDb = signal.ReleaseThresholdDb;
        IsReleaseExpanded = _releaseDb != null;
        OnPropertyChanged(nameof(AutomaticRelease));
        OnPropertyChanged(nameof(SignalReleaseThreshold));
        SpeechSourceIndex = (int)speech.Source;
        SpeechSensitivityIndex = (int)speech.Sensitivity;
        RequireAppCapture = speech.RequireAppCapture;
        SpeechMicrophoneSensitivityIndex = speech.MicrophoneSensitivity is { } sensitivity ? (int)sensitivity + 1 : 0;
        SpeechMicrophoneMinimum = speech.MicrophoneMinimumActiveMilliseconds?.ToString(CultureInfo.CurrentCulture) ?? "";
        IsMicrophoneTuningExpanded = SpeechMicrophoneSensitivityIndex != 0 || SpeechMicrophoneMinimum.Length != 0;
        _microphoneId = speech.MicrophoneId ?? string.Empty;
        RefreshSpeechMicrophones();
        _levelTiming = new(signal.QuietMilliseconds, signal.MinimumActiveMilliseconds, signal.CooldownMilliseconds)
        {
            Expanded = signal.QuietMilliseconds != DefaultSignal.QuietMilliseconds ||
                signal.MinimumActiveMilliseconds != DefaultSignal.MinimumActiveMilliseconds || signal.CooldownMilliseconds != DefaultSignal.CooldownMilliseconds,
        };
        _speechTiming = new(speech.QuietMilliseconds, speech.MinimumActiveMilliseconds, speech.CooldownMilliseconds)
        {
            Expanded = speech.QuietMilliseconds != DefaultSpeech.QuietMilliseconds ||
                speech.MinimumActiveMilliseconds != DefaultSpeech.MinimumActiveMilliseconds || speech.CooldownMilliseconds != DefaultSpeech.CooldownMilliseconds,
        };
        NotifyTiming();
    }

    private static int ParseTiming(string text) => RoutineDuration.TryMilliseconds(text, out int value) ? value : -1;

    internal PlaybackSignalSettings? CaptureSignal() => ShowSignalSettings ? new()
    {
        ThresholdDb = SignalThreshold,
        ReleaseThresholdDb = _releaseDb,
        QuietMilliseconds = ParseTiming(SignalQuiet),
        MinimumActiveMilliseconds = ParseTiming(SignalMinimum),
        CooldownMilliseconds = ParseTiming(SignalCooldown),
    } : null;

    internal SpeechSettings? CaptureSpeech() => ShowSpeechSettings ? new()
    {
        Source = (SpeechSource)SpeechSourceIndex,
        Sensitivity = (SpeechSensitivity)SpeechSensitivityIndex,
        RequireAppCapture = SpeechSourceIndex != (int)SpeechSource.Microphone && RequireAppCapture,
        MicrophoneSensitivity = ShowSpeechConversation && SpeechMicrophoneSensitivityIndex > 0
            ? (SpeechSensitivity)(SpeechMicrophoneSensitivityIndex - 1) : null,
        MicrophoneMinimumActiveMilliseconds = ShowSpeechConversation && SpeechMicrophoneMinimum.Length > 0
            ? ParseTiming(SpeechMicrophoneMinimum) : null,
        MicrophoneId = ShowSpeechMicrophone && _microphoneId.Length > 0 ? _microphoneId : null,
        QuietMilliseconds = ParseTiming(SignalQuiet),
        MinimumActiveMilliseconds = ParseTiming(SignalMinimum),
        CooldownMilliseconds = ParseTiming(SignalCooldown),
    } : null;
}
