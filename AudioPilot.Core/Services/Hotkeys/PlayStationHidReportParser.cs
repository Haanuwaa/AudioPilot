namespace AudioPilot.Services.Hotkeys;

/// <summary>Recognized Sony PlayStation HID controller families.</summary>
public enum PlayStationControllerKind
{
    None = 0,
    DualShock4 = 1,
    DualSense = 2,
    DualSenseEdge = 3,
}

/// <summary>
/// Pure, allocation-free HID input report parser for Sony DualShock 4, DualSense, and DualSense Edge
/// controllers across USB and Bluetooth (both simple 0x01 and enhanced 0x11 / 0x31 reports).
/// </summary>
public static class PlayStationHidReportParser
{
    public const ushort SonyVendorId = 0x054C;

    public const ushort DualShock4V1ProductId = 0x05C4;
    public const ushort DualShock4V2ProductId = 0x09CC;
    public const ushort DualShock4UsbAdapterProductId = 0x0BA0;
    public const ushort DualSenseProductId = 0x0CE6;
    public const ushort DualSenseEdgeProductId = 0x0DF2;

    private const byte TriggerPressThreshold = 128;

    private const byte ReportIdStandard = 0x01;
    private const byte ReportIdDualShock4Bluetooth = 0x11;
    private const byte ReportIdDualSenseBluetooth = 0x31;

    private const byte FaceSquare = 0x10;
    private const byte FaceCross = 0x20;
    private const byte FaceCircle = 0x40;
    private const byte FaceTriangle = 0x80;

    private const byte ButtonL1 = 0x01;
    private const byte ButtonR1 = 0x02;
    private const byte ButtonL2Digital = 0x04;
    private const byte ButtonR2Digital = 0x08;
    private const byte ButtonShareOrCreate = 0x10;
    private const byte ButtonOptions = 0x20;
    private const byte ButtonL3 = 0x40;
    private const byte ButtonR3 = 0x80;

    private const byte ExtraPsButton = 0x01;
    private const byte ExtraTouchpadClick = 0x02;
    private const byte ExtraMicMute = 0x04;
    private const byte ExtraEdgeFn1 = 0x10;
    private const byte ExtraEdgeFn2 = 0x20;
    private const byte ExtraEdgeLeftPaddle = 0x40;
    private const byte ExtraEdgeRightPaddle = 0x80;

    public static PlayStationControllerKind IdentifyController(uint vendorId, uint productId)
    {
        if (vendorId != SonyVendorId)
        {
            return PlayStationControllerKind.None;
        }

        return productId switch
        {
            DualShock4V1ProductId or DualShock4V2ProductId or DualShock4UsbAdapterProductId => PlayStationControllerKind.DualShock4,
            DualSenseProductId => PlayStationControllerKind.DualSense,
            DualSenseEdgeProductId => PlayStationControllerKind.DualSenseEdge,
            _ => PlayStationControllerKind.None,
        };
    }

    public static bool IsBluetoothDevicePath(string? devicePath)
    {
        if (string.IsNullOrWhiteSpace(devicePath))
        {
            return false;
        }

        return devicePath.Contains("BTHENUM", StringComparison.OrdinalIgnoreCase)
            || devicePath.Contains("{00001124-0000-1000-8000-00805F9B34FB}", StringComparison.OrdinalIgnoreCase)
            || devicePath.Contains("VID&0002054C", StringComparison.OrdinalIgnoreCase);
    }

    public static bool IsDualShock4WirelessAdapterDisconnected(ReadOnlySpan<byte> report)
    {
        if (report.Length < 10 || report[0] != ReportIdStandard)
        {
            return false;
        }

        // Official Sony DS4 USB Wireless Adaptor (0x0BA0) sets bit 2 on byte 31 when no controller is linked,
        // and may emit zeroed idle 0x01 payloads where buttons0 == 0x00 (which would otherwise decode as DPadUp).
        if (report.Length >= 32 && (report[31] & 0x04) != 0)
        {
            return true;
        }

        for (int i = 1; i < 10; i++)
        {
            if (report[i] != 0)
            {
                return false;
            }
        }

        return true;
    }

    public static bool TryParseReport(
        PlayStationControllerKind kind,
        bool isBluetooth,
        ReadOnlySpan<byte> report,
        out GamepadButtons buttons) =>
        TryParseReport(kind, isBluetooth, report, out buttons, isWirelessAdapter: false);

    public static bool TryParseReport(
        PlayStationControllerKind kind,
        bool isBluetooth,
        ReadOnlySpan<byte> report,
        out GamepadButtons buttons,
        bool isWirelessAdapter)
    {
        buttons = GamepadButtons.None;
        if (kind == PlayStationControllerKind.None || report.Length < 10)
        {
            return false;
        }

        byte reportId = report[0];
        if (kind == PlayStationControllerKind.DualShock4)
        {
            if (isWirelessAdapter && IsDualShock4WirelessAdapterDisconnected(report))
            {
                return false;
            }

            if (reportId == ReportIdDualShock4Bluetooth)
            {
                if (report.Length < 12)
                {
                    return false;
                }

                buttons = DecodeButtons(report[7], report[8], report[9], report[10], report[11], hasMicMuteButton: false);
                return true;
            }

            if (reportId == ReportIdStandard)
            {
                buttons = DecodeButtons(report[5], report[6], report[7], report[8], report[9], hasMicMuteButton: false);
                return true;
            }

            return false;
        }

        if (kind is PlayStationControllerKind.DualSense or PlayStationControllerKind.DualSenseEdge)
        {
            bool hasEdgeButtons = kind == PlayStationControllerKind.DualSenseEdge;
            if (reportId == ReportIdDualSenseBluetooth)
            {
                if (report.Length < 12)
                {
                    return false;
                }

                buttons = DecodeButtons(report[9], report[10], report[11], report[6], report[7], hasMicMuteButton: true, hasEdgeButtons: hasEdgeButtons);
                return true;
            }

            if (reportId == ReportIdStandard)
            {
                // DualSense over Bluetooth starts in compatibility report 0x01 (10 bytes, or padded by Windows hidbth
                // to 78 bytes with bytes 10..77 zeroed: buttons at 5..7, triggers at 8..9, bits 2..7 of byte 7 are a
                // 6-bit packet counter, not Mic Mute or DualSense Edge paddles). Over USB, report 0x01 is strictly
                // 64 bytes with triggers at 5..6 and buttons at 8..10 (including Mic Mute on bit 2 and Edge Fn/paddles on bits 4..7).
                if (isBluetooth || report.Length != 64)
                {
                    buttons = DecodeButtons(report[5], report[6], report[7], report[8], report[9], hasMicMuteButton: false, hasEdgeButtons: false);
                    return true;
                }

                buttons = DecodeButtons(report[8], report[9], report[10], report[5], report[6], hasMicMuteButton: true, hasEdgeButtons: hasEdgeButtons);
                return true;
            }
        }

        return false;
    }

    private static GamepadButtons DecodeButtons(
        byte buttons0,
        byte buttons1,
        byte buttons2,
        byte leftTrigger,
        byte rightTrigger,
        bool hasMicMuteButton,
        bool hasEdgeButtons = false)
    {
        GamepadButtons mapped = (buttons0 & 0x0F) switch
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

        if ((buttons0 & FaceSquare) != 0) mapped |= GamepadButtons.X;
        if ((buttons0 & FaceCross) != 0) mapped |= GamepadButtons.A;
        if ((buttons0 & FaceCircle) != 0) mapped |= GamepadButtons.B;
        if ((buttons0 & FaceTriangle) != 0) mapped |= GamepadButtons.Y;

        if ((buttons1 & ButtonL1) != 0) mapped |= GamepadButtons.LB;
        if ((buttons1 & ButtonR1) != 0) mapped |= GamepadButtons.RB;
        // On real DS4/DualSense hardware, the digital L2/R2 bits assert at ~1-2% trigger travel.
        // Always honor TriggerPressThreshold when analog travel is reported; only fall back to the digital
        // flag when analog value is 0 (e.g. digital-only third-party controllers).
        if (leftTrigger >= TriggerPressThreshold || (leftTrigger == 0 && (buttons1 & ButtonL2Digital) != 0)) mapped |= GamepadButtons.LT;
        if (rightTrigger >= TriggerPressThreshold || (rightTrigger == 0 && (buttons1 & ButtonR2Digital) != 0)) mapped |= GamepadButtons.RT;
        if ((buttons1 & ButtonShareOrCreate) != 0) mapped |= GamepadButtons.Back;
        if ((buttons1 & ButtonOptions) != 0) mapped |= GamepadButtons.Start;
        if ((buttons1 & ButtonL3) != 0) mapped |= GamepadButtons.LS;
        if ((buttons1 & ButtonR3) != 0) mapped |= GamepadButtons.RS;

        if ((buttons2 & ExtraPsButton) != 0) mapped |= GamepadButtons.Guide;
        if ((buttons2 & ExtraTouchpadClick) != 0) mapped |= GamepadButtons.Touchpad;
        if (hasMicMuteButton && (buttons2 & ExtraMicMute) != 0) mapped |= GamepadButtons.Mute;
        if (hasEdgeButtons)
        {
            if ((buttons2 & ExtraEdgeLeftPaddle) != 0) mapped |= GamepadButtons.L4;
            if ((buttons2 & ExtraEdgeRightPaddle) != 0) mapped |= GamepadButtons.R4;
            if ((buttons2 & ExtraEdgeFn1) != 0) mapped |= GamepadButtons.L5;
            if ((buttons2 & ExtraEdgeFn2) != 0) mapped |= GamepadButtons.R5;
        }

        return mapped;
    }
}
