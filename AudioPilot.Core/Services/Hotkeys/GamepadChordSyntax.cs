using System.Numerics;

namespace AudioPilot.Services.Hotkeys;

/// <summary>Controller buttons and triggers supported in gamepad shortcut chords (XInput, PlayStation DualShock 4 / DualSense / DualSense Edge, and generic HID gamepads).</summary>
[Flags]
public enum GamepadButtons : uint
{
    None = 0,
    DPadUp = 1u << 0,
    DPadDown = 1u << 1,
    DPadLeft = 1u << 2,
    DPadRight = 1u << 3,
    Start = 1u << 4,
    Back = 1u << 5,
    LS = 1u << 6,
    RS = 1u << 7,
    LB = 1u << 8,
    RB = 1u << 9,
    A = 1u << 10,
    B = 1u << 11,
    X = 1u << 12,
    Y = 1u << 13,
    LT = 1u << 14,
    RT = 1u << 15,
    Touchpad = 1u << 16,
    Mute = 1u << 17,
    Guide = 1u << 18,
    L4 = 1u << 19,
    R4 = 1u << 20,
    L5 = 1u << 21,
    R5 = 1u << 22,
}

/// <summary>Parses, validates, normalizes, and formats gamepad button chords (e.g., Back+RB, LB+DPadUp, Mute, Touchpad+RB).</summary>
public static class GamepadChordSyntax
{
    public const int MaxButtonsPerChord = 4;

    private static readonly (GamepadButtons Flag, string Canonical)[] OrderedButtons =
    [
        (GamepadButtons.Guide, "Guide"),
        (GamepadButtons.Back, "Back"),
        (GamepadButtons.Start, "Start"),
        (GamepadButtons.Touchpad, "Touchpad"),
        (GamepadButtons.Mute, "Mute"),
        (GamepadButtons.L4, "L4"),
        (GamepadButtons.R4, "R4"),
        (GamepadButtons.L5, "L5"),
        (GamepadButtons.R5, "R5"),
        (GamepadButtons.LB, "LB"),
        (GamepadButtons.RB, "RB"),
        (GamepadButtons.LT, "LT"),
        (GamepadButtons.RT, "RT"),
        (GamepadButtons.LS, "LS"),
        (GamepadButtons.RS, "RS"),
        (GamepadButtons.DPadUp, "DPadUp"),
        (GamepadButtons.DPadDown, "DPadDown"),
        (GamepadButtons.DPadLeft, "DPadLeft"),
        (GamepadButtons.DPadRight, "DPadRight"),
        (GamepadButtons.A, "A"),
        (GamepadButtons.B, "B"),
        (GamepadButtons.X, "X"),
        (GamepadButtons.Y, "Y"),
    ];

    private static readonly Dictionary<string, GamepadButtons> TokenMap = new(StringComparer.OrdinalIgnoreCase)
    {
        ["Guide"] = GamepadButtons.Guide,
        ["PS"] = GamepadButtons.Guide,
        ["PlayStation"] = GamepadButtons.Guide,
        ["Home"] = GamepadButtons.Guide,
        ["Back"] = GamepadButtons.Back,
        ["Select"] = GamepadButtons.Back,
        ["View"] = GamepadButtons.Back,
        ["Share"] = GamepadButtons.Back,
        ["Create"] = GamepadButtons.Back,
        ["Start"] = GamepadButtons.Start,
        ["Menu"] = GamepadButtons.Start,
        ["Options"] = GamepadButtons.Start,
        ["Touchpad"] = GamepadButtons.Touchpad,
        ["Touch"] = GamepadButtons.Touchpad,
        ["Pad"] = GamepadButtons.Touchpad,
        ["TouchpadClick"] = GamepadButtons.Touchpad,
        ["Mute"] = GamepadButtons.Mute,
        ["MicMute"] = GamepadButtons.Mute,
        ["PSMute"] = GamepadButtons.Mute,
        ["L4"] = GamepadButtons.L4,
        ["LeftPaddle"] = GamepadButtons.L4,
        ["LeftPaddle1"] = GamepadButtons.L4,
        ["BackLeft"] = GamepadButtons.L4,
        ["R4"] = GamepadButtons.R4,
        ["RightPaddle"] = GamepadButtons.R4,
        ["RightPaddle1"] = GamepadButtons.R4,
        ["BackRight"] = GamepadButtons.R4,
        ["L5"] = GamepadButtons.L5,
        ["LeftPaddle2"] = GamepadButtons.L5,
        ["FnL"] = GamepadButtons.L5,
        ["Fn1"] = GamepadButtons.L5,
        ["R5"] = GamepadButtons.R5,
        ["RightPaddle2"] = GamepadButtons.R5,
        ["FnR"] = GamepadButtons.R5,
        ["Fn2"] = GamepadButtons.R5,
        ["LB"] = GamepadButtons.LB,
        ["L1"] = GamepadButtons.LB,
        ["LeftShoulder"] = GamepadButtons.LB,
        ["RB"] = GamepadButtons.RB,
        ["R1"] = GamepadButtons.RB,
        ["RightShoulder"] = GamepadButtons.RB,
        ["LT"] = GamepadButtons.LT,
        ["L2"] = GamepadButtons.LT,
        ["LeftTrigger"] = GamepadButtons.LT,
        ["RT"] = GamepadButtons.RT,
        ["R2"] = GamepadButtons.RT,
        ["RightTrigger"] = GamepadButtons.RT,
        ["LS"] = GamepadButtons.LS,
        ["L3"] = GamepadButtons.LS,
        ["LeftThumb"] = GamepadButtons.LS,
        ["RS"] = GamepadButtons.RS,
        ["R3"] = GamepadButtons.RS,
        ["RightThumb"] = GamepadButtons.RS,
        ["DPadUp"] = GamepadButtons.DPadUp,
        ["Up"] = GamepadButtons.DPadUp,
        ["DPadDown"] = GamepadButtons.DPadDown,
        ["Down"] = GamepadButtons.DPadDown,
        ["DPadLeft"] = GamepadButtons.DPadLeft,
        ["Left"] = GamepadButtons.DPadLeft,
        ["DPadRight"] = GamepadButtons.DPadRight,
        ["Right"] = GamepadButtons.DPadRight,
        ["A"] = GamepadButtons.A,
        ["Cross"] = GamepadButtons.A,
        ["B"] = GamepadButtons.B,
        ["Circle"] = GamepadButtons.B,
        ["X"] = GamepadButtons.X,
        ["Square"] = GamepadButtons.X,
        ["Y"] = GamepadButtons.Y,
        ["Triangle"] = GamepadButtons.Y,
    };

    public static bool TryParse(string? raw, out GamepadButtons buttons)
    {
        buttons = GamepadButtons.None;
        if (string.IsNullOrWhiteSpace(raw))
        {
            return false;
        }

        string[] parts = raw.Split('+');
        if (parts.Length == 0 || parts.Length > MaxButtonsPerChord)
        {
            return false;
        }

        GamepadButtons parsed = GamepadButtons.None;
        for (int i = 0; i < parts.Length; i++)
        {
            string token = parts[i].Trim();
            if (token.Length == 0 || !TokenMap.TryGetValue(token, out GamepadButtons flag))
            {
                return false;
            }

            if ((parsed & flag) != 0)
            {
                return false;
            }

            parsed |= flag;
        }

        if (parsed == GamepadButtons.None || BitOperations.PopCount((uint)parsed) > MaxButtonsPerChord)
        {
            return false;
        }

        buttons = parsed;
        return true;
    }

    public static bool IsValidOrEmpty(string? raw) =>
        string.IsNullOrWhiteSpace(raw) || TryParse(raw, out _);

    public static bool TryNormalize(string? raw, out string normalized)
    {
        if (string.IsNullOrWhiteSpace(raw))
        {
            normalized = string.Empty;
            return true;
        }

        if (!TryParse(raw, out GamepadButtons buttons))
        {
            normalized = string.Empty;
            return false;
        }

        normalized = Format(buttons);
        return true;
    }

    public static string NormalizeOrRaw(string? raw) =>
        TryNormalize(raw, out string normalized) ? normalized : raw?.Trim() ?? string.Empty;

    public static string Format(GamepadButtons buttons)
    {
        if (buttons == GamepadButtons.None)
        {
            return string.Empty;
        }

        List<string> parts = [with(MaxButtonsPerChord)];
        for (int i = 0; i < OrderedButtons.Length; i++)
        {
            if ((buttons & OrderedButtons[i].Flag) != 0)
            {
                parts.Add(OrderedButtons[i].Canonical);
            }
        }

        return string.Join("+", parts);
    }

    public static int CountButtons(GamepadButtons buttons) =>
        BitOperations.PopCount((uint)buttons);
}
