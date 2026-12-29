using System.Windows.Input;
using AudioPilot.Models;

namespace AudioPilot.Services.Hotkeys
{
    public readonly record struct HotkeyMainInput
    {
        private HotkeyMainInput(
            HotkeyMainInputKind kind,
            Key key,
            MouseButton mouseButton,
            int wheelDirection,
            GamepadButtons gamepadButtons = GamepadButtons.None,
            MidiTrigger midiTrigger = default)
        {
            Kind = kind;
            Key = key;
            MouseButton = mouseButton;
            WheelDirection = wheelDirection;
            GamepadButtons = gamepadButtons;
            MidiTrigger = midiTrigger;
        }

        public HotkeyMainInputKind Kind { get; }

        public Key Key { get; }

        public MouseButton MouseButton { get; }

        public int WheelDirection { get; }

        public GamepadButtons GamepadButtons { get; }

        public MidiTrigger MidiTrigger { get; }

        public bool HasValue => Kind != HotkeyMainInputKind.None;

        public bool CanUseOsRegistration => Kind == HotkeyMainInputKind.Keyboard;

        public bool IsMouseInput => Kind is HotkeyMainInputKind.MouseButton or HotkeyMainInputKind.MouseWheel;

        public bool IsGamepadInput => Kind == HotkeyMainInputKind.Gamepad;

        public bool IsMidiInput => Kind == HotkeyMainInputKind.Midi;

        public bool AllowsStandaloneWithoutModifier => Kind switch
        {
            HotkeyMainInputKind.Keyboard => IsStandaloneKeyboardKeyAllowed(Key),
            HotkeyMainInputKind.MouseButton => MouseButton is MouseButton.XButton1 or MouseButton.XButton2,
            HotkeyMainInputKind.Gamepad => GamepadButtons != GamepadButtons.None,
            HotkeyMainInputKind.Midi => MidiTrigger.HasValue,
            _ => false,
        };

        public bool IsSupportedModifierCount(int modifierCount) => Kind switch
        {
            HotkeyMainInputKind.Gamepad => modifierCount == 0 && GamepadButtons != GamepadButtons.None,
            HotkeyMainInputKind.Midi => modifierCount == 0 && MidiTrigger.HasValue,
            _ => modifierCount > 0 || AllowsStandaloneWithoutModifier,
        };

        public string SerializationToken => Kind switch
        {
            HotkeyMainInputKind.Keyboard => FormatKeyboardToken(Key),
            HotkeyMainInputKind.MouseButton => MouseButton switch
            {
                MouseButton.Left => "MouseLeft",
                MouseButton.Right => "MouseRight",
                MouseButton.Middle => "MouseMiddle",
                MouseButton.XButton1 => "MouseX1",
                MouseButton.XButton2 => "MouseX2",
                _ => string.Empty,
            },
            HotkeyMainInputKind.MouseWheel => WheelDirection switch
            {
                1 => "WheelUp",
                -1 => "WheelDown",
                -2 => "WheelLeft",
                2 => "WheelRight",
                _ => string.Empty,
            },
            HotkeyMainInputKind.Gamepad => GamepadButtons == GamepadButtons.None
                ? string.Empty
                : $"{HotkeySyntax.GamepadPrefix}{GamepadChordSyntax.Format(GamepadButtons)}",
            HotkeyMainInputKind.Midi => !MidiTrigger.HasValue
                ? string.Empty
                : $"{HotkeySyntax.MidiPrefix}{MidiTriggerSyntax.Format(MidiTrigger)}",
            _ => string.Empty,
        };

        public string DisplayText => Kind switch
        {
            HotkeyMainInputKind.Keyboard => HotkeyDisplayFormatter.FormatMainInput(FormatKeyboardToken(Key)),
            HotkeyMainInputKind.MouseButton or HotkeyMainInputKind.MouseWheel =>
                HotkeyDisplayFormatter.FormatMainInput(SerializationToken),
            HotkeyMainInputKind.Gamepad or HotkeyMainInputKind.Midi => HotkeyDisplayFormatter.FormatSpaced(SerializationToken),
            _ => string.Empty,
        };

        public uint KeyboardVirtualKey => Kind == HotkeyMainInputKind.Keyboard && Key != Key.None
            ? (uint)KeyInterop.VirtualKeyFromKey(Key)
            : 0;

        public static HotkeyMainInput None => default;

        public static HotkeyMainInput FromKeyboard(Key key) =>
            key == Key.None ? None : new HotkeyMainInput(HotkeyMainInputKind.Keyboard, key, default, 0);

        public static HotkeyMainInput FromMouseButton(MouseButton mouseButton) =>
            new(HotkeyMainInputKind.MouseButton, Key.None, mouseButton, 0);

        public static HotkeyMainInput FromGamepad(GamepadButtons buttons) =>
            buttons == GamepadButtons.None ? None : new HotkeyMainInput(HotkeyMainInputKind.Gamepad, Key.None, default, 0, buttons);

        public static HotkeyMainInput FromMidi(MidiTrigger trigger) =>
            !trigger.HasValue ? None : new HotkeyMainInput(HotkeyMainInputKind.Midi, Key.None, default, 0, GamepadButtons.None, trigger);

        public static HotkeyMainInput WheelUp => new(HotkeyMainInputKind.MouseWheel, Key.None, default, 1);

        public static HotkeyMainInput WheelDown => new(HotkeyMainInputKind.MouseWheel, Key.None, default, -1);

        public static HotkeyMainInput WheelLeft => new(HotkeyMainInputKind.MouseWheel, Key.None, default, -2);

        public static HotkeyMainInput WheelRight => new(HotkeyMainInputKind.MouseWheel, Key.None, default, 2);

        public static bool TryParse(string token, out HotkeyMainInput input)
        {
            if (string.IsNullOrWhiteSpace(token))
            {
                input = None;
                return false;
            }

            if (HotkeySyntax.TryParseMainInput(token, out HotkeySyntaxMainInput syntaxInput))
            {
                input = FromSyntax(syntaxInput);
                return input.HasValue;
            }

            input = None;
            return false;
        }

        internal HotkeySyntaxMainInput ToSyntax() => Kind switch
        {
            HotkeyMainInputKind.Keyboard => HotkeySyntaxMainInput.FromKeyboard((HotkeyKey)Key),
            HotkeyMainInputKind.MouseButton => HotkeySyntaxMainInput.FromMouseButton((HotkeyMouseButton)MouseButton),
            HotkeyMainInputKind.MouseWheel => WheelDirection switch
            {
                1 => HotkeySyntaxMainInput.WheelUp,
                -1 => HotkeySyntaxMainInput.WheelDown,
                -2 => HotkeySyntaxMainInput.WheelLeft,
                2 => HotkeySyntaxMainInput.WheelRight,
                _ => HotkeySyntaxMainInput.None,
            },
            HotkeyMainInputKind.Gamepad => HotkeySyntaxMainInput.FromGamepad(GamepadButtons),
            HotkeyMainInputKind.Midi => HotkeySyntaxMainInput.FromMidi(MidiTrigger),
            _ => HotkeySyntaxMainInput.None,
        };

        internal static HotkeyMainInput FromSyntax(HotkeySyntaxMainInput syntax) => syntax.Kind switch
        {
            HotkeyMainInputKind.Keyboard => FromKeyboard((Key)syntax.Key),
            HotkeyMainInputKind.MouseButton => FromMouseButton((MouseButton)syntax.MouseButton),
            HotkeyMainInputKind.MouseWheel => syntax.WheelDirection switch
            {
                1 => WheelUp,
                -1 => WheelDown,
                -2 => WheelLeft,
                2 => WheelRight,
                _ => None,
            },
            HotkeyMainInputKind.Gamepad => FromGamepad(syntax.GamepadButtons),
            HotkeyMainInputKind.Midi => FromMidi(syntax.MidiTrigger),
            _ => None,
        };

        private static string FormatKeyboardToken(Key key) =>
            HotkeySyntax.FormatKeyboardToken((HotkeyKey)key);

        private static bool IsStandaloneKeyboardKeyAllowed(Key key) =>
            HotkeySyntax.IsStandaloneKeyboardKeyAllowed((HotkeyKey)key);
    }
}
