using System.Runtime.InteropServices;

namespace AudioPilot.Services.Hotkeys;

/// <summary>Cached HID report capabilities extracted once per generic HID gamepad/joystick device.</summary>
public readonly record struct GenericHidGamepadDescriptor(
    int InputReportByteLength,
    bool HasButtons,
    bool HasHatSwitch,
    int HatLogicalMin,
    int HatLogicalMax,
    ushort HatBitSize,
    bool HasBrakeTrigger,
    int BrakeLogicalMin,
    int BrakeLogicalMax,
    ushort BrakeBitSize,
    bool HasAcceleratorTrigger,
    int AcceleratorLogicalMin,
    int AcceleratorLogicalMax,
    ushort AcceleratorBitSize,
    ulong AllowedReportIdsMask = 0,
    bool HasUnmaskedReportId = true)
{
    public bool HasSupportedInput =>
        InputReportByteLength > 0 && (HasButtons || HasHatSwitch || HasBrakeTrigger || HasAcceleratorTrigger);

    public bool MatchesReportId(byte reportId) =>
        HasUnmaskedReportId
        || (reportId < 64 && (AllowedReportIdsMask & (1ul << reportId)) != 0);
}

/// <summary>
/// Pure, passive, zero-allocation (on report path) Windows HID parser (<c>hid.dll</c> <c>HidP_*</c>)
/// for generic DirectInput / Switch / Android / third-party HID gamepads and joysticks, including
/// extra back paddle buttons (<see cref="GamepadButtons.L4"/>–<see cref="GamepadButtons.R5"/>).
/// </summary>
public static partial class GenericHidGamepadReportParser
{
    internal const ushort UsagePageGenericDesktop = 0x01;
    internal const ushort UsagePageSimulation = 0x02;
    internal const ushort UsagePageButton = 0x09;
    internal const ushort UsagePageConsumer = 0x0C;

    internal const ushort UsageHatSwitch = 0x39;
    internal const ushort UsageDPadUp = 0x90;
    internal const ushort UsageDPadDown = 0x91;
    internal const ushort UsageDPadRight = 0x92;
    internal const ushort UsageDPadLeft = 0x93;

    internal const ushort UsageSimulationAccelerator = 0xC4;
    internal const ushort UsageSimulationBrake = 0xC5;

    internal const ushort UsageConsumerAcHome = 0x0223;
    internal const ushort UsageConsumerAcBack = 0x0224;

    private const int HidpReportTypeInput = 0;
    private const int HidpStatusSuccess = 0x00110000;
    private const int HidpStatusBufferTooSmall = unchecked((int)0xC0110007);
    private const int HidpStatusIncompatibleReportId = unchecked((int)0xC011000A);

    private const int MaxSupportedReportLength = 4096;
    private const int MaxButtonCapsCount = 256;
    private const int MaxValueCapsCount = 256;
    private const int MaxSimultaneousUsages = 64;

    /// <summary>
    /// Returns true when a Windows HID device path belongs to an XInput controller (<c>&amp;IG_xx</c> / <c>#IG_xx</c>),
    /// which is handled exclusively by <see cref="XInputGamepadReader"/> to avoid duplicate slots.
    /// </summary>
    public static bool IsXInputDevicePath(string? devicePath)
    {
        if (string.IsNullOrWhiteSpace(devicePath))
        {
            return false;
        }

        ReadOnlySpan<char> span = devicePath.AsSpan();
        int searchStart = 0;
        while (searchStart < span.Length)
        {
            int idx = span[searchStart..].IndexOf("IG_", StringComparison.OrdinalIgnoreCase);
            if (idx < 0)
            {
                return false;
            }

            int pos = searchStart + idx;
            bool validPrefix = pos > 0 && span[pos - 1] is '&' or '#';
            bool validDigits = pos + 4 < span.Length
                && Uri.IsHexDigit(span[pos + 3])
                && Uri.IsHexDigit(span[pos + 4])
                && (pos + 5 == span.Length || span[pos + 5] is '&' or '#' or '\\');
            if (validPrefix && validDigits)
            {
                return true;
            }

            searchStart = pos + 3;
        }

        return false;
    }

    /// <summary>Maps a single pressed HID (UsagePage, Usage) pair to its canonical <see cref="GamepadButtons"/> flag.</summary>
    public static GamepadButtons MapButtonUsage(ushort usagePage, ushort usage)
    {
        if (usagePage == UsagePageButton)
        {
            return usage switch
            {
                1 => GamepadButtons.A,
                2 => GamepadButtons.B,
                3 => GamepadButtons.X,
                4 => GamepadButtons.Y,
                5 => GamepadButtons.LB,
                6 => GamepadButtons.RB,
                7 => GamepadButtons.LT,
                8 => GamepadButtons.RT,
                9 => GamepadButtons.Back,
                10 => GamepadButtons.Start,
                11 => GamepadButtons.LS,
                12 => GamepadButtons.RS,
                13 => GamepadButtons.Guide,
                14 => GamepadButtons.Touchpad,
                15 => GamepadButtons.L4,
                16 => GamepadButtons.R4,
                17 => GamepadButtons.L5,
                18 => GamepadButtons.R5,
                _ => GamepadButtons.None,
            };
        }

        if (usagePage == UsagePageConsumer)
        {
            return usage switch
            {
                UsageConsumerAcHome => GamepadButtons.Guide,
                UsageConsumerAcBack => GamepadButtons.Back,
                _ => GamepadButtons.None,
            };
        }

        if (usagePage == UsagePageGenericDesktop)
        {
            return usage switch
            {
                UsageDPadUp => GamepadButtons.DPadUp,
                UsageDPadDown => GamepadButtons.DPadDown,
                UsageDPadRight => GamepadButtons.DPadRight,
                UsageDPadLeft => GamepadButtons.DPadLeft,
                _ => GamepadButtons.None,
            };
        }

        return GamepadButtons.None;
    }

    /// <summary>Decodes an 8-way (0..7 / 1..8) or 4-way (0..3 / 1..4) HID Hat Switch value into D-Pad flags.</summary>
    public static GamepadButtons DecodeHatSwitch(uint rawValue, int logicalMin, int logicalMax, ushort bitSize = 0)
    {
        long range = (long)logicalMax - logicalMin;
        if (range <= 0)
        {
            return GamepadButtons.None;
        }

        long signedValue = DecodeLogicalValue(rawValue, logicalMin, bitSize);
        if (signedValue < logicalMin || signedValue > logicalMax)
        {
            return GamepadButtons.None;
        }

        long normalized = signedValue - logicalMin;
        if (range == 7)
        {
            return normalized switch
            {
                0 => GamepadButtons.DPadUp,
                1 => GamepadButtons.DPadUp | GamepadButtons.DPadRight,
                2 => GamepadButtons.DPadRight,
                3 => GamepadButtons.DPadDown | GamepadButtons.DPadRight,
                4 => GamepadButtons.DPadDown,
                5 => GamepadButtons.DPadDown | GamepadButtons.DPadLeft,
                6 => GamepadButtons.DPadLeft,
                7 => GamepadButtons.DPadUp | GamepadButtons.DPadLeft,
                _ => GamepadButtons.None,
            };
        }

        if (range == 3)
        {
            return normalized switch
            {
                0 => GamepadButtons.DPadUp,
                1 => GamepadButtons.DPadRight,
                2 => GamepadButtons.DPadDown,
                3 => GamepadButtons.DPadLeft,
                _ => GamepadButtons.None,
            };
        }

        return GamepadButtons.None;
    }

    /// <summary>Returns true when a Simulation Brake/Accelerator analog trigger value reaches at least 50% travel.</summary>
    public static bool IsTriggerPressed(uint rawValue, int logicalMin, int logicalMax, ushort bitSize = 0)
    {
        long span = (long)logicalMax - logicalMin;
        if (span <= 0)
        {
            return false;
        }

        long signedValue = DecodeLogicalValue(rawValue, logicalMin, bitSize);
        if (signedValue <= logicalMin)
        {
            return false;
        }

        if (signedValue >= logicalMax)
        {
            return true;
        }

        long travel = signedValue - logicalMin;
        return travel * 2 >= span;
    }

    internal static long DecodeLogicalValue(uint rawValue, int logicalMin, ushort bitSize)
    {
        if (logicalMin < 0)
        {
            if (bitSize is > 0 and < 32)
            {
                uint signBit = 1u << (bitSize - 1);
                if ((rawValue & signBit) != 0)
                {
                    return unchecked((int)(rawValue | (~0u << bitSize)));
                }
            }
            else if (bitSize == 32)
            {
                return unchecked((int)rawValue);
            }
        }

        return rawValue;
    }

    /// <summary>Inspects HID preparsed data once during device arrival to extract supported button, hat, and trigger metadata.</summary>
    public static unsafe bool TryInspectPreparsedData(ReadOnlySpan<byte> preparsedData, out GenericHidGamepadDescriptor descriptor)
    {
        descriptor = default;
        if (preparsedData.IsEmpty)
        {
            return false;
        }

        fixed (byte* ppdPtr = preparsedData)
        {
            if (HidP_GetCaps(ppdPtr, out HidpCaps caps) != HidpStatusSuccess
                || caps.InputReportByteLength == 0
                || caps.InputReportByteLength > MaxSupportedReportLength)
            {
                return false;
            }

            bool hasButtons = false;
            ulong primaryButtonReportIdsMask = 0;
            bool primaryHasUnmaskedReportId = false;
            ulong fallbackButtonReportIdsMask = 0;
            bool fallbackHasUnmaskedReportId = false;

            int buttonCapsCount = Math.Min((int)caps.NumberInputButtonCaps, MaxButtonCapsCount);
            if (buttonCapsCount > 0)
            {
                HidpButtonCaps[] buttonCaps = new HidpButtonCaps[buttonCapsCount];
                ushort length = (ushort)buttonCapsCount;
                fixed (HidpButtonCaps* capsPtr = buttonCaps)
                {
                    if (HidP_GetButtonCaps(HidpReportTypeInput, capsPtr, ref length, ppdPtr) == HidpStatusSuccess)
                    {
                        int count = Math.Min((int)length, buttonCapsCount);
                        for (int i = 0; i < count; i++)
                        {
                            if (ButtonCapsHasMappedUsage(in buttonCaps[i]))
                            {
                                hasButtons = true;
                                // Bind primary report ID from standard gamepad buttons (or fall back to the first mapped
                                // button page only when no UsagePageButton caps exist) so secondary Consumer-only report
                                // IDs listed earlier in the descriptor cannot pollute primary report filtering.
                                if (buttonCaps[i].UsagePage == UsagePageButton)
                                {
                                    RecordAllowedReportId(buttonCaps[i].ReportId, ref primaryButtonReportIdsMask, ref primaryHasUnmaskedReportId);
                                }
                                else if (fallbackButtonReportIdsMask == 0 && !fallbackHasUnmaskedReportId)
                                {
                                    RecordAllowedReportId(buttonCaps[i].ReportId, ref fallbackButtonReportIdsMask, ref fallbackHasUnmaskedReportId);
                                }
                            }
                        }
                    }
                }
            }

            ulong allowedReportIdsMask = primaryButtonReportIdsMask != 0 || primaryHasUnmaskedReportId
                ? primaryButtonReportIdsMask
                : fallbackButtonReportIdsMask;
            bool hasUnmaskedReportId = primaryButtonReportIdsMask != 0 || primaryHasUnmaskedReportId
                ? primaryHasUnmaskedReportId
                : fallbackHasUnmaskedReportId;

            bool hasHat = false;
            int hatMin = 0;
            int hatMax = 0;
            ushort hatBitSize = 0;

            bool hasBrake = false;
            int brakeMin = 0;
            int brakeMax = 0;
            ushort brakeBitSize = 0;

            bool hasAccelerator = false;
            int accelMin = 0;
            int accelMax = 0;
            ushort accelBitSize = 0;

            int valueCapsCount = Math.Min((int)caps.NumberInputValueCaps, MaxValueCapsCount);
            if (valueCapsCount > 0)
            {
                HidpValueCaps[] valueCaps = new HidpValueCaps[valueCapsCount];
                ushort length = (ushort)valueCapsCount;
                fixed (HidpValueCaps* capsPtr = valueCaps)
                {
                    if (HidP_GetValueCaps(HidpReportTypeInput, capsPtr, ref length, ppdPtr) == HidpStatusSuccess)
                    {
                        int count = Math.Min((int)length, valueCapsCount);
                        for (int i = 0; i < count; i++)
                        {
                            ref readonly HidpValueCaps vc = ref valueCaps[i];
                            if (vc.LogicalMax <= vc.LogicalMin)
                            {
                                continue;
                            }

                            if (!hasHat && ValueCapsMatchesUsage(in vc, UsagePageGenericDesktop, UsageHatSwitch))
                            {
                                hasHat = true;
                                hatMin = vc.LogicalMin;
                                hatMax = vc.LogicalMax;
                                hatBitSize = vc.BitSize;
                                RecordAllowedReportId(vc.ReportId, ref allowedReportIdsMask, ref hasUnmaskedReportId);
                            }

                            if (!hasBrake && ValueCapsMatchesUsage(in vc, UsagePageSimulation, UsageSimulationBrake))
                            {
                                hasBrake = true;
                                brakeMin = vc.LogicalMin;
                                brakeMax = vc.LogicalMax;
                                brakeBitSize = vc.BitSize;
                                RecordAllowedReportId(vc.ReportId, ref allowedReportIdsMask, ref hasUnmaskedReportId);
                            }

                            if (!hasAccelerator && ValueCapsMatchesUsage(in vc, UsagePageSimulation, UsageSimulationAccelerator))
                            {
                                hasAccelerator = true;
                                accelMin = vc.LogicalMin;
                                accelMax = vc.LogicalMax;
                                accelBitSize = vc.BitSize;
                                RecordAllowedReportId(vc.ReportId, ref allowedReportIdsMask, ref hasUnmaskedReportId);
                            }
                        }
                    }
                }
            }

            descriptor = new GenericHidGamepadDescriptor(
                caps.InputReportByteLength,
                hasButtons,
                hasHat,
                hatMin,
                hatMax,
                hatBitSize,
                hasBrake,
                brakeMin,
                brakeMax,
                brakeBitSize,
                hasAccelerator,
                accelMin,
                accelMax,
                accelBitSize,
                allowedReportIdsMask,
                hasUnmaskedReportId);

            return descriptor.HasSupportedInput;
        }
    }

    /// <summary>Parses a single raw HID input report into <see cref="GamepadButtons"/> without heap allocation.</summary>
    public static unsafe bool TryParseReport(
        ReadOnlySpan<byte> preparsedData,
        in GenericHidGamepadDescriptor descriptor,
        ReadOnlySpan<byte> report,
        out GamepadButtons buttons)
    {
        buttons = GamepadButtons.None;
        if (preparsedData.IsEmpty
            || !descriptor.HasSupportedInput
            || report.Length != descriptor.InputReportByteLength
            || !descriptor.MatchesReportId(report[0]))
        {
            return false;
        }

        GamepadButtons parsed = GamepadButtons.None;
        bool anyFieldRead = false;

        fixed (byte* ppdPtr = preparsedData)
        fixed (byte* reportPtr = report)
        {
            if (descriptor.HasButtons)
            {
                HidUsageAndPage* usages = stackalloc HidUsageAndPage[MaxSimultaneousUsages];
                uint usageCount = MaxSimultaneousUsages;
                int status = HidP_GetUsagesEx(
                    HidpReportTypeInput,
                    0,
                    usages,
                    ref usageCount,
                    ppdPtr,
                    reportPtr,
                    (uint)report.Length);

                if (status == HidpStatusIncompatibleReportId)
                {
                    // Ignore secondary report IDs (e.g. battery/status reports) so held buttons are not cleared.
                    return false;
                }

                if (status == HidpStatusBufferTooSmall && usageCount is > MaxSimultaneousUsages and <= 512)
                {
                    HidUsageAndPage[] overflow = new HidUsageAndPage[usageCount];
                    uint retryCount = usageCount;
                    fixed (HidUsageAndPage* overflowPtr = overflow)
                    {
                        status = HidP_GetUsagesEx(
                            HidpReportTypeInput,
                            0,
                            overflowPtr,
                            ref retryCount,
                            ppdPtr,
                            reportPtr,
                            (uint)report.Length);
                    }

                    if (status != HidpStatusSuccess)
                    {
                        return false;
                    }

                    anyFieldRead = true;
                    int count = (int)Math.Min(retryCount, (uint)overflow.Length);
                    for (int i = 0; i < count; i++)
                    {
                        parsed |= MapButtonUsage(overflow[i].UsagePage, overflow[i].Usage);
                    }
                }
                else if (status == HidpStatusSuccess)
                {
                    anyFieldRead = true;
                    int count = (int)Math.Min(usageCount, MaxSimultaneousUsages);
                    for (int i = 0; i < count; i++)
                    {
                        parsed |= MapButtonUsage(usages[i].UsagePage, usages[i].Usage);
                    }
                }
                else if (status == HidpStatusBufferTooSmall)
                {
                    return false;
                }
            }

            if (descriptor.HasHatSwitch)
            {
                int hatStatus = HidP_GetUsageValue(
                    HidpReportTypeInput,
                    UsagePageGenericDesktop,
                    0,
                    UsageHatSwitch,
                    out uint rawHat,
                    ppdPtr,
                    reportPtr,
                    (uint)report.Length);

                if (hatStatus == HidpStatusSuccess)
                {
                    anyFieldRead = true;
                    parsed |= DecodeHatSwitch(rawHat, descriptor.HatLogicalMin, descriptor.HatLogicalMax, descriptor.HatBitSize);
                }
            }

            if (descriptor.HasBrakeTrigger)
            {
                int brakeStatus = HidP_GetUsageValue(
                    HidpReportTypeInput,
                    UsagePageSimulation,
                    0,
                    UsageSimulationBrake,
                    out uint rawBrake,
                    ppdPtr,
                    reportPtr,
                    (uint)report.Length);

                if (brakeStatus == HidpStatusSuccess)
                {
                    anyFieldRead = true;
                    if (IsTriggerPressed(rawBrake, descriptor.BrakeLogicalMin, descriptor.BrakeLogicalMax, descriptor.BrakeBitSize))
                    {
                        parsed |= GamepadButtons.LT;
                    }
                }
            }

            if (descriptor.HasAcceleratorTrigger)
            {
                int accelStatus = HidP_GetUsageValue(
                    HidpReportTypeInput,
                    UsagePageSimulation,
                    0,
                    UsageSimulationAccelerator,
                    out uint rawAccel,
                    ppdPtr,
                    reportPtr,
                    (uint)report.Length);

                if (accelStatus == HidpStatusSuccess)
                {
                    anyFieldRead = true;
                    if (IsTriggerPressed(rawAccel, descriptor.AcceleratorLogicalMin, descriptor.AcceleratorLogicalMax, descriptor.AcceleratorBitSize))
                    {
                        parsed |= GamepadButtons.RT;
                    }
                }
            }
        }

        if (!anyFieldRead)
        {
            return false;
        }

        buttons = parsed;
        return true;
    }

    internal static void RecordAllowedReportId(byte reportId, ref ulong mask, ref bool hasUnmasked)
    {
        if (reportId < 64)
        {
            mask |= 1ul << reportId;
        }
        else
        {
            hasUnmasked = true;
        }
    }

    internal static bool ValueCapsMatchesUsage(in HidpValueCaps caps, ushort usagePage, ushort usage)
    {
        if (caps.UsagePage != usagePage)
        {
            return false;
        }

        return caps.IsRange != 0
            ? caps.UsageMax >= caps.UsageMin && usage >= caps.UsageMin && usage <= caps.UsageMax
            : caps.Usage == usage;
    }

    private static bool ButtonCapsHasMappedUsage(in HidpButtonCaps caps)
    {
        if (caps.IsRange != 0)
        {
            ushort min = caps.UsageMin;
            ushort max = caps.UsageMax;
            if (max < min)
            {
                return false;
            }

            if (caps.UsagePage == UsagePageButton)
            {
                return min <= 18 && max >= 1;
            }

            if (caps.UsagePage == UsagePageGenericDesktop)
            {
                return min <= UsageDPadLeft && max >= UsageDPadUp;
            }

            if (caps.UsagePage == UsagePageConsumer)
            {
                return min <= UsageConsumerAcBack && max >= UsageConsumerAcHome;
            }

            return false;
        }

        return MapButtonUsage(caps.UsagePage, caps.Usage) != GamepadButtons.None;
    }

    [StructLayout(LayoutKind.Sequential)]
    internal struct HidUsageAndPage
    {
        public ushort Usage;
        public ushort UsagePage;
    }

    [StructLayout(LayoutKind.Explicit, Size = 64)]
    internal struct HidpCaps
    {
        [FieldOffset(0)] public ushort Usage;
        [FieldOffset(2)] public ushort UsagePage;
        [FieldOffset(4)] public ushort InputReportByteLength;
        [FieldOffset(6)] public ushort OutputReportByteLength;
        [FieldOffset(8)] public ushort FeatureReportByteLength;
        [FieldOffset(44)] public ushort NumberLinkCollectionNodes;
        [FieldOffset(46)] public ushort NumberInputButtonCaps;
        [FieldOffset(48)] public ushort NumberInputValueCaps;
        [FieldOffset(50)] public ushort NumberInputDataIndices;
    }

    [StructLayout(LayoutKind.Explicit, Size = 72)]
    internal struct HidpButtonCaps
    {
        [FieldOffset(0)] public ushort UsagePage;
        [FieldOffset(2)] public byte ReportId;
        [FieldOffset(3)] public byte IsAlias;
        [FieldOffset(4)] public ushort BitField;
        [FieldOffset(6)] public ushort LinkCollection;
        [FieldOffset(8)] public ushort LinkUsage;
        [FieldOffset(10)] public ushort LinkUsagePage;
        [FieldOffset(12)] public byte IsRange;
        [FieldOffset(13)] public byte IsStringRange;
        [FieldOffset(14)] public byte IsDesignatorRange;
        [FieldOffset(15)] public byte IsAbsolute;
        [FieldOffset(16)] public ushort ReportCount;
        [FieldOffset(56)] public ushort UsageMin;
        [FieldOffset(58)] public ushort UsageMax;
        [FieldOffset(56)] public ushort Usage;
    }

    [StructLayout(LayoutKind.Explicit, Size = 72)]
    internal struct HidpValueCaps
    {
        [FieldOffset(0)] public ushort UsagePage;
        [FieldOffset(2)] public byte ReportId;
        [FieldOffset(3)] public byte IsAlias;
        [FieldOffset(4)] public ushort BitField;
        [FieldOffset(6)] public ushort LinkCollection;
        [FieldOffset(8)] public ushort LinkUsage;
        [FieldOffset(10)] public ushort LinkUsagePage;
        [FieldOffset(12)] public byte IsRange;
        [FieldOffset(13)] public byte IsStringRange;
        [FieldOffset(14)] public byte IsDesignatorRange;
        [FieldOffset(15)] public byte IsAbsolute;
        [FieldOffset(16)] public byte HasNull;
        [FieldOffset(18)] public ushort BitSize;
        [FieldOffset(20)] public ushort ReportCount;
        [FieldOffset(40)] public int LogicalMin;
        [FieldOffset(44)] public int LogicalMax;
        [FieldOffset(56)] public ushort UsageMin;
        [FieldOffset(58)] public ushort UsageMax;
        [FieldOffset(56)] public ushort Usage;
    }

    [LibraryImport("hid.dll")]
    private static unsafe partial int HidP_GetCaps(byte* preparsedData, out HidpCaps capabilities);

    [LibraryImport("hid.dll")]
    private static unsafe partial int HidP_GetButtonCaps(
        int reportType,
        HidpButtonCaps* buttonCaps,
        ref ushort buttonCapsLength,
        byte* preparsedData);

    [LibraryImport("hid.dll")]
    private static unsafe partial int HidP_GetValueCaps(
        int reportType,
        HidpValueCaps* valueCaps,
        ref ushort valueCapsLength,
        byte* preparsedData);

    [LibraryImport("hid.dll")]
    private static unsafe partial int HidP_GetUsagesEx(
        int reportType,
        ushort linkCollection,
        HidUsageAndPage* buttonList,
        ref uint usageLength,
        byte* preparsedData,
        byte* report,
        uint reportLength);

    [LibraryImport("hid.dll")]
    private static unsafe partial int HidP_GetUsageValue(
        int reportType,
        ushort usagePage,
        ushort linkCollection,
        ushort usage,
        out uint usageValue,
        byte* preparsedData,
        byte* report,
        uint reportLength);
}
