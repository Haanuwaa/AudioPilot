using System.Globalization;
using System.Text.Json.Serialization;

namespace AudioPilot.Models;

/// <summary>Continuous MIDI message kinds supported for volume faders and rotary knobs.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MidiContinuousKind>))]
public enum MidiContinuousKind : byte
{
    None = 0,
    ControlChange = 1,
    PitchBend = 2,
}

/// <summary>Audio volume targets controllable by a MIDI fader or rotary knob.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MidiVolumeTargetKind>))]
public enum MidiVolumeTargetKind
{
    MainOutput,
    MainInput,
    ForegroundApp,
    Application,
    ApplicationGroup,
    MixBalance,
}

/// <summary>Value interpretation mode for a MIDI fader or rotary encoder.</summary>
[JsonConverter(typeof(JsonStringEnumConverter<MidiVolumeControlMode>))]
public enum MidiVolumeControlMode
{
    /// <summary>Maps full travel (0..127 for CC, 0..16383 for Pitch Bend) linearly to MinPercent..MaxPercent.</summary>
    Absolute,

    /// <summary>Endless encoder using 2's complement (1..63 = up, 65..127 = down).</summary>
    RelativeTwosComplement,

    /// <summary>Endless encoder using binary offset around 64 (65..127 = up, 63..1 = down).</summary>
    RelativeBinaryOffset,

    /// <summary>Endless encoder using sign-bit magnitude (1..63 = up, 65..127 = down as -(value - 64); 0 and 64 = no-op).</summary>
    RelativeSignBit,
}

/// <summary>
/// Represents a continuous MIDI control binding (Control Change 0-127 or 14-bit Pitch Bend) on a specific
/// MIDI channel (1-16) or any channel (<see cref="Channel"/> == 0).
/// </summary>
public readonly record struct MidiContinuousControl(MidiContinuousKind Kind, byte Channel, byte Number)
{
    public bool HasValue => Kind switch
    {
        MidiContinuousKind.ControlChange => Channel <= MidiTriggerSyntax.MaxChannel && Number <= MidiTriggerSyntax.MaxDataNumber,
        MidiContinuousKind.PitchBend => Channel <= MidiTriggerSyntax.MaxChannel && Number == 0,
        _ => false,
    };

    public bool IsAnyChannel => Channel == MidiTriggerSyntax.AnyChannel;

    public bool Matches(MidiContinuousKind kind, byte channel, byte number) =>
        HasValue
        && Kind == kind
        && Number == number
        && channel is >= MidiTriggerSyntax.MinChannel and <= MidiTriggerSyntax.MaxChannel
        && (Channel == MidiTriggerSyntax.AnyChannel || Channel == channel);
}

/// <summary>Persisted mapping from a MIDI CC fader/knob or Pitch Bend fader to an AudioPilot volume target.</summary>
public sealed class MidiVolumeMapping
{
    public MidiVolumeMapping() : this(Guid.NewGuid().ToString("N")) { }

    internal MidiVolumeMapping(string id) => Id = id;

    public string Id { get; set; }
    public string Name { get; set; } = string.Empty;
    public bool Enabled { get; set; } = true;
    public string Control { get; set; } = string.Empty;
    public MidiVolumeTargetKind TargetKind { get; set; } = MidiVolumeTargetKind.MainOutput;
    public string TargetAppName { get; set; } = string.Empty;
    public MidiVolumeControlMode Mode { get; set; } = MidiVolumeControlMode.Absolute;
    public float MinPercent { get; set; }
    public float MaxPercent { get; set; } = 100f;
    public float RelativeStepPercent { get; set; } = 2f;

    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingDefault)]
    public bool SoftTakeover { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public string? FeedbackPort { get; set; }
    [JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    public int? MuteNote { get; set; }

    internal bool ValidFeedback()
    {
        bool output = !string.IsNullOrWhiteSpace(FeedbackPort);
        if (MuteNote != null && (!output || MuteNote is < 0 or > 127)) return false;
        if (!SoftTakeover && !output) return true;
        if (Mode != MidiVolumeControlMode.Absolute || TargetKind is not (MidiVolumeTargetKind.MainOutput or MidiVolumeTargetKind.MainInput)) return false;
        return !output || (FeedbackPort!.Length <= 31 && !FeedbackPort.Any(char.IsControl)
            && MidiContinuousControlSyntax.TryParse(Control, out var binding) && !binding.IsAnyChannel
            && (binding.Kind != MidiContinuousKind.ControlChange || binding.Number < 120));
    }

    internal bool ConflictsWithFeedback(MidiVolumeMapping other)
    {
        return Enabled && other.Enabled
            && MidiContinuousControlSyntax.TryParse(Control, out var left)
            && MidiContinuousControlSyntax.TryParse(other.Control, out var right)
            && FeedbackOverlaps(left, FeedbackPort, MuteNote, right, other.FeedbackPort, other.MuteNote);
    }

    internal static bool FeedbackOverlaps(
        MidiContinuousControl left, string? leftPort, int? leftNote,
        MidiContinuousControl right, string? rightPort, int? rightNote)
    {
        return left.Channel == right.Channel && (left == right || (leftNote.HasValue && leftNote == rightNote))
            && !string.IsNullOrWhiteSpace(leftPort)
            && leftPort.AsSpan().Trim().Equals(rightPort.AsSpan().Trim(), StringComparison.OrdinalIgnoreCase);
    }

    public MidiVolumeMapping Clone() => new(Id)
    {
        Name = Name,
        Enabled = Enabled,
        Control = Control,
        TargetKind = TargetKind,
        TargetAppName = TargetAppName,
        Mode = Mode,
        MinPercent = MinPercent,
        MaxPercent = MaxPercent,
        SoftTakeover = SoftTakeover,
        FeedbackPort = FeedbackPort,
        MuteNote = MuteNote,
        RelativeStepPercent = RelativeStepPercent,
    };
}

/// <summary>
/// Parses, normalizes, formats, and decodes continuous MIDI controls (<c>Midi:Ch1:CC7</c>, <c>Midi:Any:CC1</c>,
/// <c>Midi:Ch1:PitchBend</c>, <c>Midi:Any:PitchBend</c>).
/// </summary>
public static class MidiContinuousControlSyntax
{
    public const int MaxControlChangeValue = 127;
    public const int MaxPitchBendValue = 16383;

    public static bool TryParse(string? raw, out MidiContinuousControl control)
    {
        control = default;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        ReadOnlySpan<char> trimmed = raw.AsSpan().Trim();
        if (trimmed.StartsWith(HotkeySyntax.MidiPrefix, StringComparison.OrdinalIgnoreCase))
        {
            trimmed = trimmed[HotkeySyntax.MidiPrefix.Length..].Trim();
        }

        if (trimmed.Length == 0 || trimmed.Contains('+'))
        {
            return false;
        }

        int colonIndex = trimmed.IndexOf(':');
        byte channel;
        ReadOnlySpan<char> controlPart;

        if (colonIndex < 0)
        {
            channel = MidiTriggerSyntax.AnyChannel;
            controlPart = trimmed;
        }
        else
        {
            if (trimmed[(colonIndex + 1)..].Contains(':'))
            {
                return false;
            }

            ReadOnlySpan<char> channelPart = trimmed[..colonIndex].Trim();
            controlPart = trimmed[(colonIndex + 1)..].Trim();
            if (!TryParseChannel(channelPart, out channel))
            {
                return false;
            }
        }

        if (controlPart.Equals("PitchBend", StringComparison.OrdinalIgnoreCase)
            || controlPart.Equals("Pitch", StringComparison.OrdinalIgnoreCase)
            || controlPart.Equals("PB", StringComparison.OrdinalIgnoreCase))
        {
            control = new MidiContinuousControl(MidiContinuousKind.PitchBend, channel, 0);
            return control.HasValue;
        }

        ReadOnlySpan<char> digits;
        if (controlPart.StartsWith("Control", StringComparison.OrdinalIgnoreCase))
        {
            digits = controlPart[7..];
        }
        else if (controlPart.StartsWith("CC", StringComparison.OrdinalIgnoreCase))
        {
            digits = controlPart[2..];
        }
        else
        {
            return false;
        }

        if (!TryParseUnsignedByte(digits, out byte ccNumber) || ccNumber > MidiTriggerSyntax.MaxDataNumber)
        {
            return false;
        }

        control = new MidiContinuousControl(MidiContinuousKind.ControlChange, channel, ccNumber);
        return control.HasValue;
    }

    /// <summary>Formats a valid continuous control with the <c>Midi:</c> prefix (e.g. <c>Midi:Ch1:CC7</c>, <c>Midi:Ch1:PitchBend</c>).</summary>
    public static string Format(MidiContinuousControl control)
    {
        if (!control.HasValue)
        {
            return string.Empty;
        }

        string channelText = control.IsAnyChannel
            ? "Any"
            : $"Ch{control.Channel.ToString(CultureInfo.InvariantCulture)}";
        string controlText = control.Kind == MidiContinuousKind.PitchBend
            ? "PitchBend"
            : $"CC{control.Number.ToString(CultureInfo.InvariantCulture)}";
        return $"{HotkeySyntax.MidiPrefix}{channelText}:{controlText}";
    }

    /// <summary>Formats a valid continuous control for UI display (e.g. <c>MIDI: Ch1 CC 7</c>, <c>MIDI: Ch1 Pitch Bend</c>).</summary>
    public static string FormatDisplay(MidiContinuousControl control)
    {
        if (!control.HasValue)
        {
            return string.Empty;
        }

        string channelText = control.IsAnyChannel
            ? "Any"
            : $"Ch{control.Channel.ToString(CultureInfo.InvariantCulture)}";
        string controlText = control.Kind == MidiContinuousKind.PitchBend
            ? "Pitch Bend"
            : $"CC {control.Number.ToString(CultureInfo.InvariantCulture)}";
        return $"MIDI: {channelText} {controlText}";
    }

    public static bool TryNormalize(string? raw, out string normalized)
    {
        if (TryParse(raw, out MidiContinuousControl control))
        {
            normalized = Format(control);
            return normalized.Length > 0;
        }

        normalized = string.Empty;
        return false;
    }

    /// <summary>
    /// Decodes a packed 24-bit WinMM MIDI short message into a continuous CC (0..127) or 14-bit Pitch Bend (0..16383) reading.
    /// </summary>
    public static bool TryDecodeMessage(
        uint rawMessage,
        out MidiContinuousKind kind,
        out byte channel,
        out byte number,
        out int rawValue,
        out float normalizedValue)
    {
        kind = MidiContinuousKind.None;
        channel = 0;
        number = 0;
        rawValue = 0;
        normalizedValue = 0f;

        byte status = (byte)(rawMessage & 0xFF);
        if (status is < 0x80 or >= 0xF0 || (rawMessage & 0x00808000u) != 0)
        {
            return false;
        }

        byte command = (byte)(status & 0xF0);
        byte ch = (byte)((status & 0x0F) + 1);
        byte data1 = (byte)((rawMessage >> 8) & 0x7F);
        byte data2 = (byte)((rawMessage >> 16) & 0x7F);

        if (command == 0xB0) // Control Change
        {
            kind = MidiContinuousKind.ControlChange;
            channel = ch;
            number = data1;
            rawValue = data2;
            normalizedValue = data2 / (float)MaxControlChangeValue;
            return true;
        }

        if (command == 0xE0) // 14-bit Pitch Bend (LSB = data1, MSB = data2)
        {
            kind = MidiContinuousKind.PitchBend;
            channel = ch;
            number = 0;
            rawValue = data1 | (data2 << 7);
            normalizedValue = rawValue / (float)MaxPitchBendValue;
            return true;
        }

        return false;
    }

    /// <summary>Decodes a 7-bit relative CC value into signed step count (+up, -down, 0 = no-op).</summary>
    public static int DecodeRelativeSteps(MidiVolumeControlMode mode, int rawCcValue)
    {
        if (rawCcValue is < 0 or > MaxControlChangeValue)
        {
            return 0;
        }

        return mode switch
        {
            MidiVolumeControlMode.RelativeTwosComplement => rawCcValue switch
            {
                0 => 0,
                <= 63 => rawCcValue,
                >= 65 => rawCcValue - 128,
                _ => 0,
            },
            MidiVolumeControlMode.RelativeBinaryOffset => rawCcValue switch
            {
                64 => 0,
                > 64 => rawCcValue - 64,
                > 0 => rawCcValue - 64,
                _ => 0,
            },
            MidiVolumeControlMode.RelativeSignBit => rawCcValue switch
            {
                0 or 64 => 0,
                <= 63 => rawCcValue,
                _ => -(rawCcValue - 64),
            },
            _ => 0,
        };
    }

    private static bool TryParseChannel(ReadOnlySpan<char> token, out byte channel)
    {
        channel = 0;
        if (token.IsEmpty)
        {
            return false;
        }

        if (token.Equals("Any", StringComparison.OrdinalIgnoreCase) || token.Equals("*", StringComparison.Ordinal))
        {
            channel = MidiTriggerSyntax.AnyChannel;
            return true;
        }

        ReadOnlySpan<char> digits;
        if (token.StartsWith("Ch", StringComparison.OrdinalIgnoreCase))
        {
            digits = token[2..];
        }
        else if (token.Length > 1 && (token[0] == 'C' || token[0] == 'c'))
        {
            digits = token[1..];
        }
        else
        {
            return false;
        }

        if (!TryParseUnsignedByte(digits, out byte parsed) || parsed is < MidiTriggerSyntax.MinChannel or > MidiTriggerSyntax.MaxChannel)
        {
            return false;
        }

        channel = parsed;
        return true;
    }

    private static bool TryParseUnsignedByte(ReadOnlySpan<char> digits, out byte value)
    {
        value = 0;
        if (digits.IsEmpty || digits.Length > 3)
        {
            return false;
        }

        for (int i = 0; i < digits.Length; i++)
        {
            if (!char.IsAsciiDigit(digits[i]))
            {
                return false;
            }
        }

        return byte.TryParse(digits, NumberStyles.None, CultureInfo.InvariantCulture, out value);
    }
}
