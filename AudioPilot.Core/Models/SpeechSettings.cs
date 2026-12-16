using System.Text.Json.Serialization;

namespace AudioPilot.Models;

[JsonConverter(typeof(JsonStringEnumConverter<SpeechSource>))]
public enum SpeechSource { Application, Microphone, Conversation }

[JsonConverter(typeof(JsonStringEnumConverter<SpeechSensitivity>))]
public enum SpeechSensitivity { Sensitive, Balanced, Strict }

/// <summary>Speech detection preferences only. An imported routine never carries permission to capture audio.</summary>
public sealed record SpeechSettings
{
    public SpeechSource Source { get; init; } = SpeechSource.Application;
    public SpeechSensitivity Sensitivity { get; init; } = SpeechSensitivity.Balanced;
    public int QuietMilliseconds { get; init; } = 1000;
    public int MinimumActiveMilliseconds { get; init; } = 96;
    public int CooldownMilliseconds { get; init; }

    /// <summary>Only analyze while the selected application has an active capture stream.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool RequireAppCapture { get; init; }

    /// <summary>Conversation microphone overrides. Each omitted setting follows the playback value.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public SpeechSensitivity? MicrophoneSensitivity { get; init; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MicrophoneMinimumActiveMilliseconds { get; init; }

    /// <summary>Empty selects the default input. An explicit endpoint must never fall back to another device.</summary>
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? MicrophoneId { get; init; }

    [JsonIgnore]
    public bool IsValid => Enum.IsDefined(Source) && Enum.IsDefined(Sensitivity)
        && PlaybackSignalSettings.IsTimingValid(QuietMilliseconds, MinimumActiveMilliseconds, CooldownMilliseconds)
        && (!RequireAppCapture || Source != SpeechSource.Microphone)
        && (MicrophoneSensitivity == null || Source == SpeechSource.Conversation && Enum.IsDefined(MicrophoneSensitivity.Value))
        && (MicrophoneMinimumActiveMilliseconds == null || Source == SpeechSource.Conversation &&
            MicrophoneMinimumActiveMilliseconds is >= 0 and <= PlaybackSignalSettings.MaximumActiveMilliseconds)
        && (string.IsNullOrEmpty(MicrophoneId) || Source != SpeechSource.Application && MicrophoneId.Length <= 1024
            && MicrophoneId.Trim() == MicrophoneId && !MicrophoneId.Any(char.IsControl));

    internal SpeechSettings ForSource(bool microphone) =>
        microphone && Source == SpeechSource.Conversation &&
        (MicrophoneSensitivity != null || MicrophoneMinimumActiveMilliseconds != null)
            ? this with
            {
                Sensitivity = MicrophoneSensitivity ?? Sensitivity,
                MinimumActiveMilliseconds = MicrophoneMinimumActiveMilliseconds ?? MinimumActiveMilliseconds,
            }
            : this;

    internal string LabelKey => Source switch
    {
        SpeechSource.Microphone => "Routine_SpeechMicrophone",
        SpeechSource.Conversation => "Routine_SpeechConversation",
        _ => "Routine_SpeechPlayback",
    };
}
