using System.Text.Json;
using System.Text.Json.Serialization;
using AudioPilot.Constants;
using AudioPilot.Models;
using AudioPilot.Services.Browser;
using AudioPilot.Services.Routines;

namespace AudioPilot.Services.Configuration;

// Explicit allowlist. No free-form names, paths, identifiers, network names, history or hotkeys
// can leak into a preset when a new field is added to a settings model.
internal sealed record SharedPreset(int AudioPilotPreset, RoutinePreset? Routine = null, MidiPreset[]? Midi = null)
{
    internal const int MaximumBytes = 64 * 1024;
    private static readonly JsonSerializerOptions Options = new()
    {
        MaxDepth = 12,
        WriteIndented = true,
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        RespectNullableAnnotations = true,
        // Never fill omitted mapping targets, range endpoints or trigger modes with enum/numeric zeroes.
        RespectRequiredConstructorParameters = true,
    };

    internal static SharedPreset Parse(ReadOnlySpan<byte> bytes, bool midi)
    {
        if (bytes.Length > MaximumBytes) throw new InvalidDataException();
        if (bytes.StartsWith(System.Text.Encoding.UTF8.Preamble)) bytes = bytes[3..];
        var preset = JsonSerializer.Deserialize<SharedPreset>(bytes, Options) ?? throw new InvalidDataException();
        if (preset.AudioPilotPreset != 1 || (preset.Midi != null) != midi || (preset.Routine != null) == midi)
            throw new InvalidDataException();
        if (preset.Midi != null)
        {
            if (preset.Midi.Length is 0 or > AppConstants.Limits.MaxMidiVolumeControls) throw new InvalidDataException();
            foreach (var item in preset.Midi)
                (item ?? throw new InvalidDataException()).Create("00000000000000000000000000000001", "port");
        }
        else preset.Routine!.Validate();
        return preset;
    }

    internal byte[] Export()
    {
        byte[] bytes = JsonSerializer.SerializeToUtf8Bytes(this, Options);
        Parse(bytes, Midi != null);
        return bytes;
    }

    internal static SharedPreset FromMidi(IEnumerable<MidiVolumeMapping> controls) =>
        new(1, Midi: [.. controls.Select(m => new MidiPreset(
            MidiContinuousControlSyntax.TryNormalize(m.Control, out string control) ? control : throw new InvalidDataException(),
            m.TargetKind, m.Mode, m.MinPercent, m.MaxPercent, m.RelativeStepPercent, m.SoftTakeover,
            !string.IsNullOrWhiteSpace(m.FeedbackPort), m.MuteNote))]);
}

internal sealed record MidiPreset(string Control, MidiVolumeTargetKind Target, MidiVolumeControlMode Mode,
    float Minimum, float Maximum, float Step, bool Pickup, bool Feedback, int? MuteNote = null)
{
    internal MidiVolumeMapping Create(string application, string port)
    {
        string app = MidiVolumeControlService.NormalizeTarget(Target, application);
        if (string.IsNullOrEmpty(Control) || Control.Length > 32 || !MidiContinuousControlSyntax.TryParse(Control, out var control)
            || !string.Equals(Control, MidiContinuousControlSyntax.Format(control), StringComparison.Ordinal)
            || !Enum.IsDefined(Target) || !Enum.IsDefined(Mode)
            || Mode != MidiVolumeControlMode.Absolute && control.Kind != MidiContinuousKind.ControlChange
            || !float.IsFinite(Minimum) || !float.IsFinite(Maximum) || !float.IsFinite(Step)
            || Minimum is < 0 or > 100 || Maximum is < 0 or > 100 || Step is < 0.5f or > 25f
            || Mode == MidiVolumeControlMode.Absolute && Math.Abs(Minimum - Maximum) < 0.01f
            || Target == MidiVolumeTargetKind.Application && app.Length == 0
            || Target == MidiVolumeTargetKind.ApplicationGroup &&
                (Mode == MidiVolumeControlMode.Absolute || !SpecificAppHotkeys.ValidGroupId(app))
            || Feedback && string.IsNullOrWhiteSpace(port))
            throw new InvalidDataException();
        var result = new MidiVolumeMapping
        {
            Enabled = false,
            Control = MidiContinuousControlSyntax.Format(control),
            TargetKind = Target,
            TargetAppName = app,
            Mode = Mode,
            MinPercent = Minimum,
            MaxPercent = Maximum,
            RelativeStepPercent = Step,
            SoftTakeover = Pickup,
            FeedbackPort = Feedback ? port.Trim() : null,
            MuteNote = MuteNote,
        };
        if (!result.ValidFeedback()) throw new InvalidDataException();
        return result;
    }
}

internal enum PresetSlotKind { Application, Output, Input, Network, WindowTitle, Website }
internal readonly record struct PresetSlot(PresetSlotKind Kind, int Index);

internal sealed record PresetRule(int Application,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.Never)] decimal? Volume,
    RoutineMuteAction Mute, bool Duck, int FadeMilliseconds, int? ReturnFadeMilliseconds = null, int Output = 0, int Input = 0, bool RouteOnLaunch = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)] bool LowerOnly = false);
internal sealed record PresetSpeech(SpeechSource Source, SpeechSensitivity Sensitivity, int QuietMilliseconds,
    int MinimumActiveMilliseconds, int CooldownMilliseconds, int Microphone, bool RequireAppCapture = false,
    SpeechSensitivity? MicrophoneSensitivity = null, int? MicrophoneMinimumActiveMilliseconds = null)
{
    internal static PresetSpeech From(SpeechSettings s, int input) =>
        new(s.Source, s.Sensitivity, s.QuietMilliseconds, s.MinimumActiveMilliseconds, s.CooldownMilliseconds, input,
            s.RequireAppCapture, s.MicrophoneSensitivity, s.MicrophoneMinimumActiveMilliseconds);

    internal SpeechSettings Create(string? input) => new()
    {
        Source = Source,
        Sensitivity = Sensitivity,
        QuietMilliseconds = QuietMilliseconds,
        MinimumActiveMilliseconds = MinimumActiveMilliseconds,
        CooldownMilliseconds = CooldownMilliseconds,
        MicrophoneId = input,
        RequireAppCapture = RequireAppCapture,
        MicrophoneSensitivity = MicrophoneSensitivity,
        MicrophoneMinimumActiveMilliseconds = MicrophoneMinimumActiveMilliseconds,
    };
}
internal sealed record PresetTrigger(RoutineTriggerKind Kind, int Application, ApplicationTriggerMode Mode,
    int WindowTitle, ApplicationTriggerTitleMatchMode MatchMode, int Output, int Input, DeviceAvailabilityTransition Transition,
    int Network, NetworkTriggerDirection Direction, TimeOnly Time, DayOfWeek[] Days, bool Notify,
    PlaybackSignalSettings? PlaybackSignal = null, PresetSpeech? Speech = null, int Website = 0,
    TimeOnly? EndTime = null, PresetActivity? Activity = null, RoutinePowerSource PowerSource = RoutinePowerSource.Any, int ReleaseDelaySeconds = 0,
    RoutineDeviceChange? DeviceChange = null,
    [property: JsonConverter(typeof(OptionalChoiceJsonConverter<ObsActivity>))] ObsActivity? Obs = null);
internal sealed record PresetActivity(bool Playback, bool DefaultOnly, int Slot);
internal sealed record PresetWindow(TimeOnly Start, TimeOnly End, bool AllDay, DayOfWeek[] Days);

internal sealed record RoutinePreset
{
    public int Output { get; init; }
    public int Input { get; init; }
    public int CommunicationsOutput { get; init; }
    public int CommunicationsInput { get; init; }
    public decimal? OutputVolume { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool OutputVolumeLowerOnly { get; init; }
    public decimal? InputVolume { get; init; }
    public RoutineMuteAction OutputMute { get; init; }
    public RoutineMuteAction InputMute { get; init; }
    public RoutineInputMonitoringAction Monitoring { get; init; }
    public int TargetApp { get; init; }
    public decimal? AppVolume { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool AppVolumeLowerOnly { get; init; }
    public RoutineMuteAction AppMute { get; init; }
    public PresetRule[] Rules { get; init; } = [];
    public PresetTrigger[] Triggers { get; init; } = [];
    public int DelaySeconds { get; init; }
    public bool Restore { get; init; }
    public bool PlaySound { get; init; }
    public int RequiredInput { get; init; }
    public int RequiredOutput { get; init; }
    public bool Available { get; init; } = true;
    public bool DefaultDevice { get; init; }
    public int SecondOutput { get; init; }
    public int SecondInput { get; init; }
    public bool SecondAvailable { get; init; } = true;
    public bool SecondDefaultDevice { get; init; }
    public RoutinePowerSource PowerSource { get; init; }
    [JsonConverter(typeof(OptionalChoiceJsonConverter<ObsRequirement>))]
    public ObsRequirement? Obs { get; init; }
    public int RequiredWebsite { get; init; }
    public bool DeviceMustBeCommunicationsDefault { get; init; }
    public bool SecondDeviceMustBeCommunicationsDefault { get; init; }
    public bool? DeviceMuted { get; init; }
    public bool? SecondDeviceMuted { get; init; }
    public bool? DefaultOutputMuted { get; init; }
    public bool? DefaultInputMuted { get; init; }
    public bool WebsiteAudioRequired { get; init; } = true;
    public PresetActivity? Activity { get; init; }
    public bool ActivityRequired { get; init; } = true;
    public int RequiredApp { get; init; }
    public RoutineApplicationState ApplicationState { get; init; }
    public bool ApplicationStateRequired { get; init; } = true;
    public int RequiredTitle { get; init; }
    public ApplicationTriggerTitleMatchMode RequiredTitleMode { get; init; } = ApplicationTriggerTitleMatchMode.Contains;
    public int RequiredNetwork { get; init; }
    public bool Connected { get; init; } = true;
    public PresetWindow? Window { get; init; }

    internal static RoutinePreset From(AudioRoutine source)
    {
        // Validate before anonymizing. A malformed reference could otherwise become
        // slot zero, silently removing a condition or leaving a route unchanged.
        if (source.Conditions.ValidateMessage() != null
            || source.AppAudioRules?.Exists(static rule => rule is not { ValidRoutes: true }) == true)
            throw new InvalidDataException();
        var groups = new Dictionary<PresetSlotKind, Dictionary<string, int>>();
        int Slot(PresetSlotKind kind, string? raw)
        {
            if (string.IsNullOrWhiteSpace(raw)) return 0;
            if (!groups.TryGetValue(kind, out var entries))
                groups[kind] = entries = [with(kind == PresetSlotKind.Application
                    ? StringComparer.OrdinalIgnoreCase : StringComparer.Ordinal)];
            if (!entries.TryGetValue(raw, out var index)) entries[raw] = index = entries.Count + 1;
            return index;
        }
        int App(string? key) => Slot(PresetSlotKind.Application, key);
        int Network(string? key) => Slot(PresetSlotKind.Network, key);
        int Endpoint(bool output, string? id, string? stableId = null)
        {
            // Windows endpoint IDs ignore case. Stable IDs are opaque and have their own namespace.
            string? key = !string.IsNullOrWhiteSpace(id) ? "id:" + id.ToUpperInvariant()
                : !string.IsNullOrEmpty(stableId) ? "stable:" + stableId : null;
            return Slot(output ? PresetSlotKind.Output : PresetSlotKind.Input, key);
        }
        int Device(RoutineDeviceReference? device, bool output) => device?.Playback == output
            ? Endpoint(output, device.Id, device.StableId) : 0;

        PresetActivity? Share(RoutineDeviceActivity? activity) => activity switch
        {
            null => null,
            { IsValid: true } => new(activity.Playback, activity.DefaultOnly, Device(activity.Device, activity.Playback)),
            _ => throw new InvalidDataException(),
        };
        var c = source.Conditions;
        return new()
        {
            Output = Endpoint(true, source.OutputDeviceId),
            Input = Endpoint(false, source.InputDeviceId),
            CommunicationsOutput = Device(source.CommunicationsOutput, true),
            CommunicationsInput = Device(source.CommunicationsInput, false),
            OutputVolume = source.OutputVolumePercent,
            OutputVolumeLowerOnly = source.OutputVolumeLowerOnly,
            InputVolume = source.InputVolumePercent,
            OutputMute = source.OutputMuteAction,
            InputMute = source.InputMuteAction,
            Monitoring = source.InputMonitoringAction,
            TargetApp = source.RouteToApplication ? App(source.TargetAppPath) : 0,
            AppVolume = source.AppVolumePercent,
            AppVolumeLowerOnly = source.AppVolumeLowerOnly,
            AppMute = source.AppMuteAction,
            Restore = source.RestorePreviousAudioOnDeactivate,
            PlaySound = source.PlaySoundAfterApplying,
            DelaySeconds = source.TriggerDelaySeconds,
            Triggers = [.. source.Triggers.Select(t => t.Normalize()).Select(t => new PresetTrigger(t.Kind, App(t.AppPath), t.ApplicationMode,
                Slot(PresetSlotKind.WindowTitle, t.TitlePattern), t.TitleMatchMode, Device(t.Device, true), Device(t.Device, false),
                t.DeviceTransition, Network(t.NetworkName), t.NetworkDirection, t.Time, [.. t.Days.Order()], t.NotifyBeforeRun, t.PlaybackSignal,
                t.Speech is { } speech ? PresetSpeech.From(speech, Endpoint(false, speech.MicrophoneId)) : null,
                Slot(PresetSlotKind.Website, t.Website), t.EndTime, Share(t.Activity), t.PowerSource, t.ReleaseDelaySeconds, t.DeviceChange, t.Obs))],
            Rules = [.. (source.AppAudioRules ?? []).Select(r => new PresetRule(App(r.AppPath), r.VolumePercent, r.MuteAction, r.Duck, r.FadeMilliseconds, r.ReturnFadeMilliseconds,
                Device(r.Output, true), Device(r.Input, false), r.RouteOnLaunch, r.LowerOnly))],
            RequiredOutput = Device(c.Device, true),
            RequiredInput = Device(c.Device, false),
            Available = c.DeviceAvailable,
            DefaultDevice = c.DeviceMustBeDefault,
            SecondOutput = Device(c.SecondDevice, true),
            SecondInput = Device(c.SecondDevice, false),
            SecondAvailable = c.SecondDeviceAvailable,
            SecondDefaultDevice = c.SecondDeviceMustBeDefault,
            ApplicationState = c.ApplicationState,
            Activity = Share(c.Activity),
            ActivityRequired = c.ActivityRequired,
            RequiredWebsite = Slot(PresetSlotKind.Website, c.Website),
            DeviceMustBeCommunicationsDefault = c.DeviceMustBeCommunicationsDefault,
            SecondDeviceMustBeCommunicationsDefault = c.SecondDeviceMustBeCommunicationsDefault,
            DeviceMuted = c.DeviceMuted,
            SecondDeviceMuted = c.SecondDeviceMuted,
            DefaultOutputMuted = c.DefaultOutputMuted,
            DefaultInputMuted = c.DefaultInputMuted,
            WebsiteAudioRequired = c.WebsiteAudioRequired,
            PowerSource = c.PowerSource,
            Obs = c.Obs,
            RequiredApp = App(c.ApplicationPath),
            RequiredTitle = Slot(PresetSlotKind.WindowTitle, c.ForegroundTitlePattern),
            RequiredTitleMode = c.ForegroundTitleMatchMode,
            ApplicationStateRequired = c.ApplicationStateRequired,
            RequiredNetwork = Network(c.ConnectedNetwork),
            Connected = c.NetworkMustBeConnected,
            Window = c.TimeWindow is { } w ? new(w.Start, w.End, w.AllDay, [.. w.Days]) : null,
        };
    }

    internal IReadOnlyList<PresetSlot> Slots()
    {
        var slots = new List<PresetSlot>();
        void Add(PresetSlotKind kind, int number)
        {
            if (number is < 0 or > 64) throw new InvalidDataException();
            var key = new PresetSlot(kind, number);
            if (number != 0 && !slots.Contains(key)) slots.Add(key);
        }
        Add(PresetSlotKind.Output, Output);
        Add(PresetSlotKind.Input, Input);
        Add(PresetSlotKind.Output, CommunicationsOutput);
        Add(PresetSlotKind.Input, CommunicationsInput);
        Add(PresetSlotKind.Application, TargetApp);
        foreach (var t in Triggers)
        {
            if (t.Activity is { } source) Add(source.Playback ? PresetSlotKind.Output : PresetSlotKind.Input, source.Slot);
            Add(PresetSlotKind.Application, t.Application);
            Add(PresetSlotKind.Output, t.Output);
            Add(PresetSlotKind.Input, t.Input);
            if (t.Speech != null) Add(PresetSlotKind.Input, t.Speech.Microphone);
            Add(PresetSlotKind.Network, t.Network);
            Add(PresetSlotKind.Website, t.Website);
            Add(PresetSlotKind.WindowTitle, t.WindowTitle);
        }
        foreach (var r in Rules)
        {
            Add(PresetSlotKind.Application, r.Application);
            Add(PresetSlotKind.Output, r.Output);
            Add(PresetSlotKind.Input, r.Input);
        }
        Add(PresetSlotKind.Input, RequiredInput);
        Add(PresetSlotKind.Output, RequiredOutput);
        Add(PresetSlotKind.Output, SecondOutput);
        Add(PresetSlotKind.Input, SecondInput);
        Add(PresetSlotKind.Website, RequiredWebsite);
        if (Activity is { } required) Add(required.Playback ? PresetSlotKind.Output : PresetSlotKind.Input, required.Slot);
        Add(PresetSlotKind.Application, RequiredApp);
        Add(PresetSlotKind.WindowTitle, RequiredTitle);
        Add(PresetSlotKind.Network, RequiredNetwork);
        return slots;
    }

    internal void Validate()
    {
        static bool Invalid(decimal? level) => level.HasValue && !VolumePercent.IsValidLevel(level.Value);
        static bool InvalidDays(DayOfWeek[]? days) => days == null || days.Length > 7
            || days.Any(day => !Enum.IsDefined(day)) || days.Distinct().Count() != days.Length;
        static bool InvalidActivity(PresetActivity? activity) => activity is { Slot: < 0 } or { DefaultOnly: true, Slot: not 0 };
        static bool InvalidTrigger(PresetTrigger? t) =>
            t == null || !Enum.IsDefined(t.Kind) || t.Kind == RoutineTriggerKind.Hotkey
            || !Enum.IsDefined(t.Mode) || !Enum.IsDefined(t.MatchMode) || !Enum.IsDefined(t.Transition) || !Enum.IsDefined(t.Direction)
            || !RoutineTrigger.IsValidReleaseDelay(t.ReleaseDelaySeconds, t.Kind, t.Mode, t.Speech != null || t.PlaybackSignal != null)
            || t.DeviceChange != null && (t.Kind != RoutineTriggerKind.DeviceChange || !t.DeviceChange.IsValid)
            || (t.Kind == RoutineTriggerKind.DeviceActivity) != (t.Activity != null) || InvalidActivity(t.Activity)
            || !RoutineTrigger.IsValidObsOption(t.Kind, t.Obs)
            || !Enum.IsDefined(t.PowerSource) || t.Kind != RoutineTriggerKind.PowerSource && t.PowerSource != RoutinePowerSource.Any
            || t.EndTime is { } end && (t.Kind != RoutineTriggerKind.Scheduled || end == t.Time || end.Ticks % TimeSpan.TicksPerMinute != 0)
            || t.PlaybackSignal != null && (t.Kind != RoutineTriggerKind.Application || t.Mode != ApplicationTriggerMode.PlaybackActive || !t.PlaybackSignal.IsValid)
            || t.Speech is { } s && (t.Kind != RoutineTriggerKind.Application || t.Mode != ApplicationTriggerMode.PlaybackActive
                || t.PlaybackSignal != null || !s.Create(null).IsValid || s.Source == SpeechSource.Application && s.Microphone != 0)
            || (t.Kind == RoutineTriggerKind.Application && t.Mode == ApplicationTriggerMode.WebsiteActive) != (t.Website != 0)
            || InvalidDays(t.Days) || (t.Kind == RoutineTriggerKind.Application && t.Website == 0 && t.Speech?.Source != SpeechSource.Microphone) != (t.Application != 0)
            || (t.WindowTitle != 0 && (t.Kind != RoutineTriggerKind.Application || t.Mode != ApplicationTriggerMode.ProcessFocus))
            || (t.Kind == RoutineTriggerKind.DeviceAvailability) != (t.Output != 0 || t.Input != 0) || t.Output != 0 && t.Input != 0
            || (t.Kind == RoutineTriggerKind.Network ? t.Network == 0 && t.Direction != NetworkTriggerDirection.Disconnect : t.Network != 0)
            || (t.Kind == RoutineTriggerKind.Scheduled ? t.Time.Ticks % TimeSpan.TicksPerMinute != 0 : t.Days.Length != 0 || t.Notify);

        if (Invalid(OutputVolume) || Invalid(InputVolume) || Invalid(AppVolume)
            || OutputVolumeLowerOnly && OutputVolume == null || AppVolumeLowerOnly && AppVolume == null
            || !Enum.IsDefined(OutputMute) || !Enum.IsDefined(InputMute) || !Enum.IsDefined(Monitoring)
            || !Enum.IsDefined(AppMute) || DelaySeconds is < 0 or > AudioRoutine.MaxTriggerDelaySeconds
            || TargetApp == 0 && (AppVolume != null || AppMute != RoutineMuteAction.Unchanged)
            || TargetApp != 0 && Output == 0 && Input == 0 && AppVolume == null && AppMute == RoutineMuteAction.Unchanged
            || Obs.HasValue && !Enum.IsDefined(Obs.Value)
            || !Enum.IsDefined(PowerSource) || !Enum.IsDefined(ApplicationState) || InvalidActivity(Activity)
            || !ActivityRequired && Activity == null || !WebsiteAudioRequired && RequiredWebsite == 0
            || !Connected && RequiredNetwork == 0
            || !Available && RequiredInput == 0 && RequiredOutput == 0
            || !SecondAvailable && SecondInput == 0 && SecondOutput == 0
            || (!ApplicationStateRequired || ApplicationState != RoutineApplicationState.Running) && RequiredApp == 0
            || !Enum.IsDefined(RequiredTitleMode) || RequiredTitle != 0 && ApplicationState != RoutineApplicationState.Foreground
            || SecondInput != 0 && RequiredOutput == 0 || SecondOutput != 0 && RequiredInput == 0
            || (DefaultDevice || DeviceMustBeCommunicationsDefault || DeviceMuted.HasValue)
                && (!Available || DefaultDevice && DeviceMustBeCommunicationsDefault || RequiredInput == 0 && RequiredOutput == 0)
            || (SecondDefaultDevice || SecondDeviceMustBeCommunicationsDefault || SecondDeviceMuted.HasValue)
                && (!SecondAvailable || SecondDefaultDevice && SecondDeviceMustBeCommunicationsDefault || SecondInput == 0 && SecondOutput == 0)
            || RequiredOutput != 0 && RequiredInput != 0
            || TargetApp != 0 && (CommunicationsOutput != 0 || CommunicationsInput != 0)
            || Rules == null || Triggers == null || Rules.Length > AudioRoutine.MaxAppAudioRules || Triggers.Length > AudioRoutine.MaxAutomaticTriggers
            || Rules.Any(r => r == null || r.Application <= 0 || Invalid(r.Volume) || !Enum.IsDefined(r.Mute)
                || r.RouteOnLaunch && (r.Output == 0 && r.Input == 0 || !Triggers.Any(static t => t != null && RoutineTrigger.IsStatefulMode(t.Kind, t.Mode, t.EndTime)))
                || r.LowerOnly && (r.Duck || r.Volume == null)
                || r.FadeMilliseconds is < 0 or > 2000 || r.ReturnFadeMilliseconds is < 0 or > 2000
                || r.Volume == null && ((r.Mute == RoutineMuteAction.Unchanged && r.Output == 0 && r.Input == 0) || r.Duck || r.FadeMilliseconds != 0 || r.ReturnFadeMilliseconds.HasValue))
            || Rules.Select(r => r.Application).Distinct().Count() != Rules.Length
            || Rules.Any(r => r.Application == TargetApp && (AppVolume != null || AppMute != RoutineMuteAction.Unchanged || r.Output != 0 || r.Input != 0))
            || Triggers.Any(InvalidTrigger)
            || Obs is { } requirement && Triggers.Length != 0 && Triggers.All(t => RoutineTrigger.ConflictsWithObsRequirement(t.Obs, requirement))
            || !Restore && Triggers.Any(t => t.Website != 0 || t.Obs != null) && Rules.Any(r => r.Duck)
            || Triggers.Any(t => t.Speech != null) && (!Restore || PlaySound || Rules.Length == 0 || Output != 0 || Input != 0
                || CommunicationsOutput != 0 || CommunicationsInput != 0 || OutputVolume != null || InputVolume != null
                || OutputMute != RoutineMuteAction.Unchanged || InputMute != RoutineMuteAction.Unchanged
                || Monitoring != RoutineInputMonitoringAction.Unchanged || TargetApp != 0
                || Rules.Any(r => r.Output != 0 || r.Input != 0 || !r.Duck || r.Volume is not > 0 || r.Mute != RoutineMuteAction.Unchanged))
            || Triggers.Any(t => (t.PlaybackSignal != null || t.Speech != null) && t.Application != 0 && (t.Application == TargetApp
                || Rules.Any(r => r.Application == t.Application || r.Duck && !Restore)))
            || Restore && !Triggers.Any(static t => RoutineTrigger.IsStatefulMode(t.Kind, t.Mode, t.EndTime))
            || Window is { } w && (InvalidDays(w.Days) || !w.AllDay && (w.Start == w.End
                || w.Start.Ticks % TimeSpan.TicksPerMinute != 0 || w.End.Ticks % TimeSpan.TicksPerMinute != 0)))
            throw new InvalidDataException();
        // No device or application selection can make an actionless preset executable.
        if (Output == 0 && Input == 0 && CommunicationsOutput == 0 && CommunicationsInput == 0
            && OutputVolume == null && InputVolume == null && OutputMute == RoutineMuteAction.Unchanged
            && InputMute == RoutineMuteAction.Unchanged && Monitoring == RoutineInputMonitoringAction.Unchanged
            && TargetApp == 0 && Rules.Length == 0)
            throw new InvalidDataException();
        _ = Slots();
    }

    internal AudioRoutine Create(string name, Func<PresetSlot, string> text, Func<PresetSlot, CycleDevice> device)
    {
        Validate();
        string Resolve(PresetSlotKind kind, int n)
        {
            if (n == 0) return "";
            string value = text(new(kind, n));
            if (string.IsNullOrWhiteSpace(value) || value.Any(char.IsControl) ||
                kind == PresetSlotKind.Website && !BrowserHub.IsValidSite(value.ToLowerInvariant()) ||
                kind == PresetSlotKind.Application && !RoutineTriggerPathHelper.LooksLikeSupportedStartupTarget(value))
                throw new InvalidDataException();
            return value;
        }
        string App(int n) => Resolve(PresetSlotKind.Application, n);
        string Network(int n) => Resolve(PresetSlotKind.Network, n);
        RoutineDeviceReference? Map(int output, int input)
        {
            if (output == 0 && input == 0) return null;
            var d = output > 0 ? device(new(PresetSlotKind.Output, output)) : device(new(PresetSlotKind.Input, input));
            if (string.IsNullOrWhiteSpace(d.Id)) throw new InvalidDataException();
            return new() { Playback = output > 0, Id = d.Id, Name = d.Name, StableId = d.StableId };
        }
        RoutineDeviceActivity? ResolveActivity(PresetActivity? activity) => activity == null ? null : new()
        {
            Playback = activity.Playback,
            DefaultOnly = activity.DefaultOnly,
            Device = activity.Playback ? Map(activity.Slot, 0) : Map(0, activity.Slot),
        };
        var playback = Map(Output, 0);
        var recording = Map(0, Input);
        var routine = new AudioRoutine
        {
            Name = name,
            Enabled = false,
            ShowInTrayMenu = false,
            OutputDeviceId = playback?.Id ?? "",
            OutputDeviceName = playback?.Name ?? "",
            OutputDeviceStableId = playback?.StableId,
            InputDeviceId = recording?.Id ?? "",
            InputDeviceName = recording?.Name ?? "",
            InputDeviceStableId = recording?.StableId,
            CommunicationsOutput = Map(CommunicationsOutput, 0),
            CommunicationsInput = Map(0, CommunicationsInput),
            OutputVolumePercent = OutputVolume,
            OutputVolumeLowerOnly = OutputVolumeLowerOnly,
            InputVolumePercent = InputVolume,
            OutputMuteAction = OutputMute,
            InputMuteAction = InputMute,
            InputMonitoringAction = Monitoring,
            TargetAppPath = App(TargetApp),
            RouteToApplication = TargetApp > 0,
            AppVolumePercent = AppVolume,
            AppVolumeLowerOnly = AppVolumeLowerOnly,
            AppMuteAction = AppMute,
            PlaySoundAfterApplying = PlaySound,
            Triggers = [.. Triggers.Select(t => new RoutineTrigger
            {
                Kind = t.Kind, AppPath = App(t.Application), ApplicationMode = t.Mode, PlaybackSignal = t.PlaybackSignal,
                Speech = t.Speech?.Create(Map(0, t.Speech.Microphone)?.Id),
                Website = t.Website == 0 ? null : Resolve(PresetSlotKind.Website, t.Website).ToLowerInvariant(),
                TitlePattern = Resolve(PresetSlotKind.WindowTitle, t.WindowTitle), TitleMatchMode = t.MatchMode,
                Device = Map(t.Output, t.Input), DeviceTransition = t.Transition,
                NetworkName = Network(t.Network), NetworkDirection = t.Direction,
                EndTime = t.EndTime, Activity = ResolveActivity(t.Activity), PowerSource = t.PowerSource, Obs = t.Obs,
                ReleaseDelaySeconds = t.ReleaseDelaySeconds,
                DeviceChange = t.DeviceChange,
                Time = t.Time, Days = [.. t.Days], TimeZoneId = TimeZoneInfo.Local.Id, NotifyBeforeRun = t.Notify,
            })],
            RestorePreviousAudioOnDeactivate = Restore,
            TriggerDelaySeconds = DelaySeconds,
            AppAudioRules = [.. Rules.Select(r => new RoutineAppAudioRule
            {
                Output = Map(r.Output, 0), Input = Map(0, r.Input), RouteOnLaunch = r.RouteOnLaunch,
                AppPath = App(r.Application), VolumePercent = r.Volume, MuteAction = r.Mute,
                Duck = r.Duck, LowerOnly = r.LowerOnly, FadeMilliseconds = r.FadeMilliseconds, ReturnFadeMilliseconds = r.ReturnFadeMilliseconds,
            })],
            Conditions = new()
            {
                Device = Map(RequiredOutput, RequiredInput),
                DeviceAvailable = Available,
                DeviceMustBeDefault = DefaultDevice,
                SecondDevice = Map(SecondOutput, SecondInput),
                SecondDeviceAvailable = SecondAvailable,
                SecondDeviceMustBeDefault = SecondDefaultDevice,
                Activity = ResolveActivity(Activity),
                ActivityRequired = ActivityRequired,
                Website = RequiredWebsite == 0 ? null : Resolve(PresetSlotKind.Website, RequiredWebsite).ToLowerInvariant(),
                DeviceMustBeCommunicationsDefault = DeviceMustBeCommunicationsDefault,
                SecondDeviceMustBeCommunicationsDefault = SecondDeviceMustBeCommunicationsDefault,
                DeviceMuted = DeviceMuted,
                SecondDeviceMuted = SecondDeviceMuted,
                DefaultOutputMuted = DefaultOutputMuted,
                DefaultInputMuted = DefaultInputMuted,
                WebsiteAudioRequired = WebsiteAudioRequired,
                ApplicationState = ApplicationState,
                PowerSource = PowerSource,
                Obs = Obs,
                ApplicationPath = App(RequiredApp),
                ForegroundTitlePattern = Resolve(PresetSlotKind.WindowTitle, RequiredTitle),
                ForegroundTitleMatchMode = RequiredTitleMode,
                ApplicationStateRequired = ApplicationStateRequired,
                ConnectedNetwork = Network(RequiredNetwork),
                NetworkMustBeConnected = Connected,
                TimeWindow = Window == null ? null : new()
                {
                    Start = Window.Start,
                    End = Window.End,
                    AllDay = Window.AllDay,
                    Days = [.. Window.Days],
                    TimeZoneId = TimeZoneInfo.Local.Id,
                },
            },
        };
        if (!routine.HasExecutionTarget || routine.ValidateTriggersMessage() != null
            || routine.Conditions.ValidateMessage() != null || routine.ValidateCommunicationsTargetsMessage() != null
            || !RoutineValidator.ValidateAppAudioRules(routine.AppAudioRules, RoutineValidator.GetPrimaryAppAudioTargetKey(routine)).IsValid)
            throw new InvalidDataException();
        return routine;
    }

    internal static RoutinePreset Call => new()
    {
        Triggers = [new(RoutineTriggerKind.Application, 1, ApplicationTriggerMode.CaptureActive, 0, default,
            0, 0, default, 0, default, default, [], false)],
        Rules = [new(2, 70, RoutineMuteAction.Unchanged, true, 300)],
        Restore = true,
    };

    internal static RoutinePreset Conversation => SpeechDucking(SpeechSource.Conversation);
    internal static RoutinePreset Speaking => SpeechDucking(SpeechSource.Microphone);

    private static RoutinePreset SpeechDucking(SpeechSource source)
    {
        int app = source == SpeechSource.Microphone ? 0 : 1;
        return new()
        {
            Triggers = [new(RoutineTriggerKind.Application, app, ApplicationTriggerMode.PlaybackActive, 0, default,
                0, 0, default, 0, default, default, [], false, Speech: PresetSpeech.From(new() { Source = source }, 0))],
            Rules = [new(app + 1, 65, RoutineMuteAction.Unchanged, true, 100, 450)],
            Restore = true,
        };
    }

    internal static RoutinePreset Night => new()
    {
        Triggers = [new(RoutineTriggerKind.Scheduled, 0, default, 0, default,
            0, 0, default, 0, default, new(22, 0), [], false)],
        OutputVolume = 20,
        OutputVolumeLowerOnly = true,
    };

    internal static RoutinePreset Headset => new()
    {
        Output = 1,
        Input = 1,
        Triggers = [new(RoutineTriggerKind.DeviceAvailability, 0, default, 0, default,
            1, 0, DeviceAvailabilityTransition.Connected, 0, default, default, [], false)],
    };

    internal static RoutinePreset HeadsetDisconnected => new()
    {
        // The headset being watched and the replacement output are separate local choices.
        Output = 1,
        Input = 1,
        Triggers = [new(RoutineTriggerKind.DeviceAvailability, 0, default, 0, default,
            2, 0, DeviceAvailabilityTransition.Disconnected, 0, default, default, [], false)],
    };

    internal static RoutinePreset MuteOnLock => new()
    {
        InputMute = RoutineMuteAction.Mute,
        Triggers = [new(RoutineTriggerKind.SessionLock, 0, default, 0, default,
            0, 0, default, 0, default, default, [], false)],
    };
}
