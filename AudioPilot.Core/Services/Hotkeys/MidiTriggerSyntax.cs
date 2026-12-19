using System.Globalization;

namespace AudioPilot.Services.Hotkeys;

/// <summary>MIDI channel message kinds supported as shortcut triggers.</summary>
public enum MidiTriggerKind : byte
{
    None = 0,
    Note = 1,
    ControlChange = 2,
}

/// <summary>
/// Represents a single MIDI shortcut trigger (Note or Control Change) on a specific MIDI channel (1-16)
/// or any channel (<see cref="Channel"/> == 0).
/// </summary>
public readonly record struct MidiTrigger(MidiTriggerKind Kind, byte Channel, byte Number)
{
    /// <summary>Indicates whether this trigger represents a valid MIDI Note or Control Change binding.</summary>
    public bool HasValue => Kind is MidiTriggerKind.Note or MidiTriggerKind.ControlChange
        && Channel <= MidiTriggerSyntax.MaxChannel
        && Number <= MidiTriggerSyntax.MaxDataNumber;

    /// <summary>Indicates whether this trigger matches messages on any MIDI channel (1-16).</summary>
    public bool IsAnyChannel => Channel == MidiTriggerSyntax.AnyChannel;

    /// <summary>Returns true when an incoming MIDI message matches this trigger.</summary>
    public bool Matches(MidiTriggerKind kind, byte channel, byte number) =>
        HasValue
        && Kind == kind
        && Number == number
        && channel is >= MidiTriggerSyntax.MinChannel and <= MidiTriggerSyntax.MaxChannel
        && (Channel == MidiTriggerSyntax.AnyChannel || Channel == channel);
}

/// <summary>
/// Parses, validates, normalizes, and formats MIDI shortcut triggers (e.g. Ch1:Note36, Ch10:CC64, Any:Note36).
/// </summary>
public static class MidiTriggerSyntax
{
    public const byte AnyChannel = 0;
    public const byte MinChannel = 1;
    public const byte MaxChannel = 16;
    public const byte MaxDataNumber = 127;

    /// <summary>
    /// Parses a MIDI trigger payload without the <c>Midi:</c> prefix (e.g. <c>Ch1:Note36</c>, <c>Ch10:CC64</c>, <c>Any:Note36</c>, or <c>Note36</c>).
    /// </summary>
    public static bool TryParse(string? raw, out MidiTrigger trigger)
    {
        trigger = default;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string trimmed = raw.Trim();
        if (trimmed.Contains('+', StringComparison.Ordinal))
        {
            return false;
        }

        int colonIndex = trimmed.IndexOf(':', StringComparison.Ordinal);
        byte channel;
        ReadOnlySpan<char> controlPart;

        if (colonIndex < 0)
        {
            channel = AnyChannel;
            controlPart = trimmed.AsSpan();
        }
        else
        {
            if (trimmed.IndexOf(':', colonIndex + 1) >= 0)
            {
                return false;
            }

            ReadOnlySpan<char> channelPart = trimmed.AsSpan(0, colonIndex).Trim();
            controlPart = trimmed.AsSpan(colonIndex + 1).Trim();
            if (!TryParseChannel(channelPart, out channel))
            {
                return false;
            }
        }

        if (!TryParseControl(controlPart, out MidiTriggerKind kind, out byte number))
        {
            return false;
        }

        trigger = new MidiTrigger(kind, channel, number);
        return trigger.HasValue;
    }

    /// <summary>Formats a valid MIDI trigger into canonical token form without the <c>Midi:</c> prefix.</summary>
    public static string Format(MidiTrigger trigger)
    {
        if (!trigger.HasValue)
        {
            return string.Empty;
        }

        string channelText = trigger.IsAnyChannel
            ? "Any"
            : $"Ch{trigger.Channel.ToString(CultureInfo.InvariantCulture)}";
        string controlText = trigger.Kind == MidiTriggerKind.Note
            ? $"Note{trigger.Number.ToString(CultureInfo.InvariantCulture)}"
            : $"CC{trigger.Number.ToString(CultureInfo.InvariantCulture)}";
        return $"{channelText}:{controlText}";
    }

    /// <summary>Formats a valid MIDI trigger for display in the UI (e.g. <c>MIDI: Ch1 Note 36</c>, <c>MIDI: Ch10 CC 64</c>).</summary>
    public static string FormatDisplay(MidiTrigger trigger)
    {
        if (!trigger.HasValue)
        {
            return string.Empty;
        }

        string channelText = trigger.IsAnyChannel
            ? "Any"
            : $"Ch{trigger.Channel.ToString(CultureInfo.InvariantCulture)}";
        string controlText = trigger.Kind == MidiTriggerKind.Note
            ? $"Note {trigger.Number.ToString(CultureInfo.InvariantCulture)}"
            : $"CC {trigger.Number.ToString(CultureInfo.InvariantCulture)}";
        return $"MIDI: {channelText} {controlText}";
    }

    /// <summary>Parses and normalizes a MIDI trigger payload without the <c>Midi:</c> prefix.</summary>
    public static bool TryNormalize(string? raw, out string normalized)
    {
        if (TryParse(raw, out MidiTrigger trigger))
        {
            normalized = Format(trigger);
            return normalized.Length > 0;
        }

        normalized = string.Empty;
        return false;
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
            channel = AnyChannel;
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

        if (!TryParseUnsignedByte(digits, out byte parsed) || parsed is < MinChannel or > MaxChannel)
        {
            return false;
        }

        channel = parsed;
        return true;
    }

    private static bool TryParseControl(ReadOnlySpan<char> token, out MidiTriggerKind kind, out byte number)
    {
        kind = MidiTriggerKind.None;
        number = 0;
        if (token.IsEmpty)
        {
            return false;
        }

        ReadOnlySpan<char> digits;
        if (token.StartsWith("Note", StringComparison.OrdinalIgnoreCase))
        {
            kind = MidiTriggerKind.Note;
            digits = token[4..];
        }
        else if (token.Length > 1 && (token[0] == 'N' || token[0] == 'n'))
        {
            kind = MidiTriggerKind.Note;
            digits = token[1..];
        }
        else if (token.StartsWith("Control", StringComparison.OrdinalIgnoreCase))
        {
            kind = MidiTriggerKind.ControlChange;
            digits = token[7..];
        }
        else if (token.StartsWith("CC", StringComparison.OrdinalIgnoreCase))
        {
            kind = MidiTriggerKind.ControlChange;
            digits = token[2..];
        }
        else
        {
            return false;
        }

        if (!TryParseUnsignedByte(digits, out byte parsed) || parsed > MaxDataNumber)
        {
            kind = MidiTriggerKind.None;
            return false;
        }

        number = parsed;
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

/// <summary>Decodes packed 24-bit Windows WinMM MIDI short messages into trigger press/release edges.</summary>
public static class MidiShortMessageParser
{
    public const byte ControlChangePressThreshold = 64;

    /// <summary>
    /// Decodes a packed WinMM MIDI short message (<c>status | (data1 &lt;&lt; 8) | (data2 &lt;&lt; 16)</c>).
    /// Note On with velocity &gt; 0 is a press; Note On with velocity 0 or Note Off is a release.
    /// Control Change with value &gt;= 64 is a press; value &lt; 64 is a release.
    /// System real-time, SysEx, aftertouch, program change, and pitch bend messages return <c>false</c>.
    /// </summary>
    public static bool TryDecode(
        uint rawMessage,
        out MidiTriggerKind kind,
        out byte channel,
        out byte number,
        out bool isPressed)
    {
        kind = MidiTriggerKind.None;
        channel = 0;
        number = 0;
        isPressed = false;

        byte status = (byte)(rawMessage & 0xFF);
        if (status is < 0x80 or >= 0xF0)
        {
            return false;
        }

        // Standard MIDI data bytes always have bit 7 cleared (0..127).
        if ((rawMessage & 0x00808000u) != 0)
        {
            return false;
        }

        byte command = (byte)(status & 0xF0);
        byte ch = (byte)((status & 0x0F) + 1);
        byte data1 = (byte)((rawMessage >> 8) & 0x7F);
        byte data2 = (byte)((rawMessage >> 16) & 0x7F);

        switch (command)
        {
            case 0x90: // Note On (velocity 0 == Note Off)
                kind = MidiTriggerKind.Note;
                channel = ch;
                number = data1;
                isPressed = data2 > 0;
                return true;

            case 0x80: // Note Off
                kind = MidiTriggerKind.Note;
                channel = ch;
                number = data1;
                isPressed = false;
                return true;

            case 0xB0: // Control Change
                kind = MidiTriggerKind.ControlChange;
                channel = ch;
                number = data1;
                isPressed = data2 >= ControlChangePressThreshold;
                return true;

            default:
                return false;
        }
    }
}
