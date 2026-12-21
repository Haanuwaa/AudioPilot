using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Interop;
using System.Windows.Threading;
using AudioPilot.Constants;
using Microsoft.Xaml.Behaviors;

namespace AudioPilot.Behaviors
{
    public interface IHotkeySink
    {
        void Reset();
        void SetMain(HotkeyMainInput input);
        void AddModifier(Key key);
        void RemoveModifier(Key key);
        bool IsSupportedHotkey(HotkeyMainInput input, IReadOnlyList<Key> modifiers);
        void SetRejectedHotkey(HotkeyMainInput input, IReadOnlyList<Key> modifiers);
        void SetEditing(bool isEditing);
        string DisplayText { get; }
        uint MainVirtual { get; }
        bool HasMainInput { get; }
        List<Key> Modifiers { get; }
    }

    public sealed partial class HotkeyCaptureBehavior : Behavior<TextBox>
    {
        private const int WM_MOUSEHWHEEL = 0x020E;

        private INotifyPropertyChanged? _targetNotifier;
        private HwndSource? _horizontalWheelSource;
        private bool _startNewSequenceOnNextKey;
        private bool _isPreviewingModifiers;
        private bool _isPreviewingGamepad;
        private int _gamepadCaptureEpoch;
        private int _midiCaptureEpoch;
        private bool _suppressNextContextMenuOpen;
        private int _capturedSideButtonUps;
        private bool _wasReadOnly;
        private bool _wasReadOnlyCaretVisible;
        private bool _allowedDrop;

        private readonly HotkeyCaptureSession _captureSession;
        private readonly Func<nint> _getMessageExtraInfo;
        private readonly Func<Key, bool> _isKeyDown;
        private readonly Func<ModifierKeys> _getModifiers;
        private IDisposable? _captureLease;

        public HotkeyCaptureBehavior() : this(HotkeyCaptureSession.Shared, GetMessageExtraInfo) { }

        internal HotkeyCaptureBehavior(HotkeyCaptureSession captureSession, Func<nint> getMessageExtraInfo,
            Func<Key, bool>? isKeyDown = null, Func<ModifierKeys>? getModifiers = null)
        {
            _captureSession = captureSession;
            _getMessageExtraInfo = getMessageExtraInfo;
            _isKeyDown = isKeyDown ?? Keyboard.IsKeyDown;
            _getModifiers = getModifiers ?? (() => Keyboard.Modifiers);
        }

        [LibraryImport("user32.dll")]
        private static partial nint GetMessageExtraInfo();

        internal void ReleaseCapture()
        {
            _gamepadCaptureEpoch++;
            _midiCaptureEpoch++;
            if (_captureLease != null)
            {
                _captureSession.EndGamepadCapture(this);
                _captureSession.EndMidiCapture(this);
                _captureLease.Dispose();
                _captureLease = null;
            }
            ClearModifierOnlyState();
            if (_isPreviewingGamepad)
            {
                _isPreviewingGamepad = false;
                RefreshTextbox();
            }
            Target?.SetEditing(false);
        }

        internal void CancelPendingGamepadCapture()
        {
            _gamepadCaptureEpoch++;
            bool wasPreviewing = _isPreviewingGamepad;
            _isPreviewingGamepad = false;
            if (_captureLease != null)
            {
                StartGamepadChordCapture();
            }

            if (wasPreviewing)
            {
                RefreshTextbox();
            }
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            ReleaseCapture();
            DetachHorizontalWheelHook();
        }

        private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (AssociatedObject.IsVisible && AssociatedObject.IsKeyboardFocusWithin)
            {
                _captureLease ??= _captureSession.Acquire();
                Target?.SetEditing(true);
                StartGamepadCapture();
            }
            else if (!AssociatedObject.IsVisible)
                ReleaseCapture();
        }

        public IHotkeySink? Target
        {
            get => (IHotkeySink?)GetValue(TargetProperty);
            set => SetValue(TargetProperty, value);
        }

        public static readonly DependencyProperty TargetProperty =
            System.Windows.DependencyProperty.Register(
                nameof(Target),
                typeof(IHotkeySink),
                typeof(HotkeyCaptureBehavior),
                new PropertyMetadata(null, OnTargetChanged));

        private static void OnTargetChanged(DependencyObject d, DependencyPropertyChangedEventArgs e)
        {
            if (d is not HotkeyCaptureBehavior behavior)
                return;
            behavior._isPreviewingModifiers = false;
            behavior._isPreviewingGamepad = false;
            behavior._gamepadCaptureEpoch++;
            behavior._midiCaptureEpoch++;
            behavior._startNewSequenceOnNextKey = true;
            if (behavior._captureLease != null)
            {
                behavior.StartGamepadCapture();
            }
            (e.OldValue as IHotkeySink)?.SetEditing(false);
            (e.NewValue as IHotkeySink)?.SetEditing(behavior._captureLease != null);
            if (behavior._targetNotifier != null)
            {
                PropertyChangedEventManager.RemoveHandler(behavior._targetNotifier, behavior.OnTargetPropertyChanged, string.Empty);
                behavior._targetNotifier = null;
            }

            if (e.NewValue is INotifyPropertyChanged notifier)
            {
                behavior._targetNotifier = notifier;
                PropertyChangedEventManager.AddHandler(notifier, behavior.OnTargetPropertyChanged, string.Empty);
            }

            behavior.RefreshTextbox();
        }

        private void OnTargetPropertyChanged(object? sender, PropertyChangedEventArgs e)
        {
            if (e.PropertyName == nameof(IHotkeySink.DisplayText) || string.IsNullOrEmpty(e.PropertyName))
            {
                RefreshTextbox();
            }
        }

        protected override void OnAttached()
        {
            base.OnAttached();
            if (AssociatedObject == null) return;

            _wasReadOnly = AssociatedObject.IsReadOnly;
            _wasReadOnlyCaretVisible = AssociatedObject.IsReadOnlyCaretVisible;
            _allowedDrop = AssociatedObject.AllowDrop;
            AssociatedObject.SetCurrentValue(TextBoxBase.IsReadOnlyProperty, true);
            AssociatedObject.SetCurrentValue(TextBoxBase.IsReadOnlyCaretVisibleProperty, true);
            AssociatedObject.SetCurrentValue(UIElement.AllowDropProperty, false);
            _startNewSequenceOnNextKey = true;
            _isPreviewingModifiers = false;
            Target?.SetEditing(AssociatedObject.IsKeyboardFocusWithin);
            if (AssociatedObject.IsKeyboardFocusWithin)
            {
                _captureLease ??= _captureSession.Acquire();
                StartGamepadCapture();
            }

            AssociatedObject.Unloaded += OnUnloaded;
            AssociatedObject.IsVisibleChanged += OnIsVisibleChanged;
            AssociatedObject.PreviewKeyDown += OnPreviewKeyDown;
            AssociatedObject.PreviewKeyUp += OnPreviewKeyUp;
            AssociatedObject.PreviewTextInput += OnPreviewTextInput;
            AssociatedObject.PreviewMouseDown += OnPreviewMouseDown;
            AssociatedObject.GotKeyboardFocus += OnGotKeyboardFocus;
            AssociatedObject.LostKeyboardFocus += OnLostKeyboardFocus;
            AssociatedObject.PreviewMouseLeftButtonDown += OnPreviewMouseLeftButtonDown;
            AssociatedObject.PreviewMouseUp += OnPreviewMouseUp;
            AssociatedObject.PreviewMouseWheel += OnPreviewMouseWheel;
            AssociatedObject.MouseEnter += OnMouseEnter;
            AssociatedObject.MouseLeave += OnMouseLeave;
            AssociatedObject.ContextMenuOpening += OnContextMenuOpening;
        }

        protected override void OnDetaching()
        {
            ReleaseCapture();
            _capturedSideButtonUps = 0;
            DetachHorizontalWheelHook();
            if (_targetNotifier != null)
            {
                PropertyChangedEventManager.RemoveHandler(_targetNotifier, OnTargetPropertyChanged, string.Empty);
                _targetNotifier = null;
            }

            if (AssociatedObject != null)
            {
                AssociatedObject.Unloaded -= OnUnloaded;
                AssociatedObject.IsVisibleChanged -= OnIsVisibleChanged;
                AssociatedObject.PreviewKeyDown -= OnPreviewKeyDown;
                AssociatedObject.PreviewKeyUp -= OnPreviewKeyUp;
                AssociatedObject.PreviewTextInput -= OnPreviewTextInput;

                AssociatedObject.PreviewMouseDown -= OnPreviewMouseDown;
                AssociatedObject.GotKeyboardFocus -= OnGotKeyboardFocus;
                AssociatedObject.LostKeyboardFocus -= OnLostKeyboardFocus;
                AssociatedObject.PreviewMouseLeftButtonDown -= OnPreviewMouseLeftButtonDown;
                AssociatedObject.PreviewMouseUp -= OnPreviewMouseUp;
                AssociatedObject.PreviewMouseWheel -= OnPreviewMouseWheel;
                AssociatedObject.MouseEnter -= OnMouseEnter;
                AssociatedObject.MouseLeave -= OnMouseLeave;
                AssociatedObject.ContextMenuOpening -= OnContextMenuOpening;
                AssociatedObject.SetCurrentValue(TextBoxBase.IsReadOnlyProperty, _wasReadOnly);
                AssociatedObject.SetCurrentValue(TextBoxBase.IsReadOnlyCaretVisibleProperty, _wasReadOnlyCaretVisible);
                AssociatedObject.SetCurrentValue(UIElement.AllowDropProperty, _allowedDrop);
            }
            base.OnDetaching();
        }

        internal static bool ShouldSuppressContextMenuAfterMouseCapture(MouseButton button, ModifierKeys modifiers)
        {
            return button == MouseButton.Right && modifiers != ModifierKeys.None;
        }

        internal static bool ShouldMoveCaretToEnd(int selectionStart, int selectionLength, int textLength)
        {
            return selectionLength != 0 || selectionStart != textLength;
        }

        private static bool IsModifierKey(Key key)
        {
            return key == Key.LeftCtrl || key == Key.RightCtrl ||
                   key == Key.LeftShift || key == Key.RightShift ||
                   key == Key.LeftAlt || key == Key.RightAlt ||
                   key == Key.System || key == Key.LWin || key == Key.RWin;
        }

        private static bool TryNormalizeModifier(Key key, out Key norm)
        {
            switch (key)
            {
                case Key.LeftCtrl:
                case Key.RightCtrl:
                    norm = Key.LeftCtrl;
                    return true;

                case Key.LeftShift:
                case Key.RightShift:
                    norm = Key.LeftShift;
                    return true;

                case Key.LeftAlt:
                case Key.RightAlt:
                case Key.System:
                    norm = Key.LeftAlt;
                    return true;

                case Key.LWin:
                case Key.RWin:
                    norm = Key.LWin;
                    return true;

                default:
                    norm = Key.None;
                    return false;
            }
        }

        private bool HasAnyModifierAtTime()
        {
            return _isKeyDown(Key.LeftCtrl) || _isKeyDown(Key.RightCtrl) ||
                   _isKeyDown(Key.LeftShift) || _isKeyDown(Key.RightShift) ||
                   _isKeyDown(Key.LeftAlt) || _isKeyDown(Key.RightAlt) ||
                   _isKeyDown(Key.LWin) || _isKeyDown(Key.RWin);
        }

        private void TrackPressedModifiers()
        {
            ReadOnlySpan<Key> keys = [Key.LeftCtrl, Key.RightCtrl, Key.LeftShift, Key.RightShift, Key.LeftAlt, Key.RightAlt, Key.LWin, Key.RWin];
            foreach (Key key in keys)
            {
                if (_isKeyDown(key)) _captureSession.TrackKeyDown(KeyInterop.VirtualKeyFromKey(key));
            }
        }

        private List<Key> GetActiveModifiers()
        {
            var modifiers = new List<Key>(4);
            if (_isKeyDown(Key.LeftCtrl) || _isKeyDown(Key.RightCtrl)) modifiers.Add(Key.LeftCtrl);
            if (_isKeyDown(Key.LeftShift) || _isKeyDown(Key.RightShift)) modifiers.Add(Key.LeftShift);
            if (_isKeyDown(Key.LeftAlt) || _isKeyDown(Key.RightAlt)) modifiers.Add(Key.LeftAlt);
            if (_isKeyDown(Key.LWin) || _isKeyDown(Key.RWin)) modifiers.Add(Key.LWin);
            return modifiers;
        }

        internal static bool ShouldResetOnDelete(Key key, ModifierKeys modifiers)
        {
            return key == Key.Delete && modifiers == ModifierKeys.None;
        }

        internal static bool ShouldLeaveKeyDownForTextboxNavigation(Key key, ModifierKeys modifiers)
        {
            return (IsCaretNavKey(key) && modifiers == ModifierKeys.None)
                || (key == Key.A && modifiers == ModifierKeys.Control);
        }

        private static bool IsCaretNavKey(Key key)
        {
            return key is
                Key.Left or
                Key.Right or
                Key.Up or
                Key.Down or
                Key.Home or
                Key.End or
                Key.PageDown or
                Key.PageUp;
        }

        private static Key ResolveRawKey(KeyEventArgs e) =>
            ResolveRawKey(e.Key, e.SystemKey, e.ImeProcessedKey, e.DeadCharProcessedKey);

        internal static Key ResolveRawKey(Key key, Key systemKey, Key imeProcessedKey, Key deadCharProcessedKey)
        {
            Key effective = key == Key.System && systemKey != Key.None
                ? systemKey
                : (systemKey != Key.None && systemKey != Key.System ? systemKey : key);

            if (effective == Key.ImeProcessed && imeProcessedKey != Key.None)
            {
                return imeProcessedKey;
            }

            if (effective == Key.DeadCharProcessed && deadCharProcessedKey != Key.None)
            {
                return deadCharProcessedKey;
            }

            return effective is Key.System or Key.ImeProcessed or Key.DeadCharProcessed ? Key.None : effective;
        }

        private void OnPreviewKeyDown(object? sender, KeyEventArgs e)
        {
            if (_getMessageExtraInfo() == (nint)AppConstants.Hotkeys.SyntheticMediaInputMarker)
            {
                e.Handled = true;
                return;
            }
            if (Target is null) return;

            var rawKey = ResolveRawKey(e);
            ModifierKeys modifiers = _getModifiers();
            bool movesFocus = rawKey == Key.Tab && (modifiers == ModifierKeys.None || modifiers == ModifierKeys.Shift);
            bool navigatesText = ShouldLeaveKeyDownForTextboxNavigation(rawKey, modifiers);
            if (e.IsRepeat)
            {
                e.Handled = !movesFocus && !navigatesText;
                return;
            }
            _captureSession.TrackKeyDown(KeyInterop.VirtualKeyFromKey(rawKey));
            TrackPressedModifiers();

            if (movesFocus)
            {
                ClearModifierOnlyState();
                return;
            }

            if (rawKey == Key.Escape && modifiers == ModifierKeys.None)
            {
                e.Handled = true;
                CancelPendingGamepadCapture();
                ClearModifierOnlyState();
                _startNewSequenceOnNextKey = true;
                if (AssociatedObject != null && Window.GetWindow(AssociatedObject) is { } hostWindow)
                {
                    FocusManager.SetFocusedElement(hostWindow, hostWindow);
                    Keyboard.Focus(hostWindow);
                }
                else
                {
                    Keyboard.ClearFocus();
                }
                return;
            }

            if (navigatesText)
            {
                return;
            }

            e.Handled = true;
            CancelPendingGamepadCapture();
            if (ShouldResetOnDelete(rawKey, modifiers))
            {
                _isPreviewingModifiers = false;
                Target.Reset();
                _startNewSequenceOnNextKey = true;
                RefreshTextbox(revealCapturedInput: true);
                return;
            }

            if (rawKey == Key.None) return;

            if (IsModifierKey(rawKey) && !_isPreviewingModifiers &&
                (Target.HasMainInput || Target.DisplayText.Length != 0))
                return;

            if (_startNewSequenceOnNextKey)
            {
                Target.Reset();
                _startNewSequenceOnNextKey = false;
            }

            if (IsModifierKey(rawKey))
            {
                _isPreviewingModifiers = true;
                if (TryNormalizeModifier(rawKey, out var norm))
                {
                    Target.AddModifier(norm);
                    RefreshTextbox(revealCapturedInput: true);
                }
                return;
            }

            _isPreviewingModifiers = false;
            HotkeyMainInput mainInput = HotkeyMainInput.FromKeyboard(rawKey);
            List<Key> activeModifiers = GetActiveModifiers();
            if (!Target.IsSupportedHotkey(mainInput, activeModifiers))
            {
                _startNewSequenceOnNextKey = true;
                Target.SetRejectedHotkey(mainInput, activeModifiers);
                RefreshTextbox(revealCapturedInput: true);
                return;
            }

            SyncModifiersFromKeyboard();
            Target.SetMain(mainInput);
            RefreshTextbox(revealCapturedInput: true);
            _startNewSequenceOnNextKey = true;
        }

        private void OnPreviewKeyUp(object? sender, KeyEventArgs e)
        {
            if (_getMessageExtraInfo() == (nint)AppConstants.Hotkeys.SyntheticMediaInputMarker)
            {
                e.Handled = true;
                return;
            }
            if (Target is null) return;

            var rawKey = ResolveRawKey(e);
            _captureSession.TrackKeyUp(KeyInterop.VirtualKeyFromKey(rawKey));
            if (rawKey == Key.Tab &&
                (_getModifiers() == ModifierKeys.None || _getModifiers() == ModifierKeys.Shift))
            {
                return;
            }

            e.Handled = true;

            if (!IsModifierKey(rawKey)) return;

            if (!_isPreviewingModifiers || Target.HasMainInput || Target.Modifiers.Count == 0)
            {
                _isPreviewingModifiers = false;
                return;
            }

            SyncModifiersFromKeyboard();
            RefreshTextbox(revealCapturedInput: true);

            if (!HasAnyModifierAtTime())
            {
                _startNewSequenceOnNextKey = true;
                _isPreviewingModifiers = false;
            }
        }

        private void OnPreviewTextInput(object? sender, TextCompositionEventArgs e)
        {
            e.Handled = true;
            MoveCaretToEnd();
        }

        private void OnPreviewMouseDown(object? sender, MouseButtonEventArgs e)
        {
            if (e.ChangedButton == MouseButton.Left) return;
            // The preceding captured click may have been released outside the field.
            if (e.ChangedButton == MouseButton.Right) _suppressNextContextMenuOpen = false;
            if (TryCaptureMouseInput(HotkeyMainInput.FromMouseButton(e.ChangedButton), e)
                && e.ChangedButton is MouseButton.XButton1 or MouseButton.XButton2)
                _capturedSideButtonUps |= 1 << (int)e.ChangedButton;
        }

        private void OnGotKeyboardFocus(object? sender, KeyboardFocusChangedEventArgs e)
        {
            _captureLease ??= _captureSession.Acquire();
            Target?.SetEditing(true);
            _startNewSequenceOnNextKey = true;
            AttachHorizontalWheelHook();
            StartGamepadCapture();
        }

        private void StartGamepadCapture()
        {
            StartGamepadChordCapture();
            StartMidiTriggerCapture();
        }

        private void StartGamepadChordCapture()
        {
            if (AssociatedObject == null) return;
            Dispatcher dispatcher = AssociatedObject.Dispatcher;
            int epoch = ++_gamepadCaptureEpoch;
            _captureSession.BeginGamepadCapture(
                this,
                buttons => OnGamepadChordCaptured(dispatcher, epoch, buttons),
                buttons => OnGamepadChordPreview(dispatcher, epoch, buttons),
                continuous: true);
        }

        private void StartMidiTriggerCapture()
        {
            if (AssociatedObject == null) return;
            Dispatcher dispatcher = AssociatedObject.Dispatcher;
            int epoch = ++_midiCaptureEpoch;
            _captureSession.BeginMidiCapture(
                this,
                trigger => OnMidiTriggerCaptured(dispatcher, epoch, trigger),
                continuous: true);
        }

        private bool CanApplyGamepadCapture(int epoch) =>
            epoch == _gamepadCaptureEpoch
            && _captureLease != null
            && AssociatedObject != null
            && (!AssociatedObject.IsLoaded || (AssociatedObject.IsVisible && AssociatedObject.IsKeyboardFocusWithin));

        private bool CanApplyMidiCapture(int epoch) =>
            epoch == _midiCaptureEpoch
            && _captureLease != null
            && AssociatedObject != null
            && (!AssociatedObject.IsLoaded || (AssociatedObject.IsVisible && AssociatedObject.IsKeyboardFocusWithin));

        private void OnGamepadChordPreview(Dispatcher dispatcher, int epoch, GamepadButtons buttons)
        {
            if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
            {
                return;
            }

            _ = dispatcher.BeginInvoke(() =>
            {
                if (!CanApplyGamepadCapture(epoch) || AssociatedObject == null)
                {
                    return;
                }

                if (buttons == GamepadButtons.None)
                {
                    if (_isPreviewingGamepad)
                    {
                        _isPreviewingGamepad = false;
                        RefreshTextbox();
                    }
                    return;
                }

                _isPreviewingGamepad = true;
                AssociatedObject.SetCurrentValue(TextBox.TextProperty, HotkeyMainInput.FromGamepad(buttons).DisplayText);
                MoveCaretToEnd();
            });
        }

        private void OnGamepadChordCaptured(Dispatcher dispatcher, int epoch, GamepadButtons buttons)
        {
            if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
            {
                return;
            }

            _ = dispatcher.BeginInvoke(() =>
            {
                if (!CanApplyGamepadCapture(epoch) || Target == null)
                {
                    return;
                }

                HotkeyMainInput input = HotkeyMainInput.FromGamepad(buttons);
                if (!Target.IsSupportedHotkey(input, []))
                {
                    Target.SetRejectedHotkey(input, []);
                }
                else
                {
                    Target.Reset();
                    Target.SetMain(input);
                }

                _isPreviewingModifiers = false;
                _isPreviewingGamepad = false;
                _startNewSequenceOnNextKey = true;
                RefreshTextbox(revealCapturedInput: true);
            });
        }

        private void OnMidiTriggerCaptured(Dispatcher dispatcher, int epoch, MidiTrigger trigger)
        {
            if (dispatcher.HasShutdownStarted || dispatcher.HasShutdownFinished)
            {
                return;
            }

            _ = dispatcher.BeginInvoke(() =>
            {
                if (!CanApplyMidiCapture(epoch) || Target == null)
                {
                    return;
                }

                // Cancel any in-flight gamepad chord so releasing held gamepad buttons cannot overwrite this MIDI capture.
                _isPreviewingGamepad = false;
                StartGamepadChordCapture();

                HotkeyMainInput input = HotkeyMainInput.FromMidi(trigger);
                if (!Target.IsSupportedHotkey(input, []))
                {
                    Target.SetRejectedHotkey(input, []);
                }
                else
                {
                    Target.Reset();
                    Target.SetMain(input);
                }

                _isPreviewingModifiers = false;
                _startNewSequenceOnNextKey = true;
                RefreshTextbox(revealCapturedInput: true);
            });
        }

        private void OnLostKeyboardFocus(object? sender, KeyboardFocusChangedEventArgs e)
        {
            ReleaseCapture();
            DetachHorizontalWheelHookIfInactive();
        }

        private void OnMouseEnter(object sender, MouseEventArgs e) => AttachHorizontalWheelHook();

        private void OnMouseLeave(object sender, MouseEventArgs e) => DetachHorizontalWheelHookIfInactive();

        private void AttachHorizontalWheelHook()
        {
            if (AssociatedObject == null)
            {
                return;
            }

            HwndSource? source = PresentationSource.FromVisual(AssociatedObject) as HwndSource;
            if (ReferenceEquals(source, _horizontalWheelSource))
            {
                return;
            }

            DetachHorizontalWheelHook();
            _horizontalWheelSource = source;
            _horizontalWheelSource?.AddHook(OnWindowMessage);
        }

        private void DetachHorizontalWheelHook()
        {
            _horizontalWheelSource?.RemoveHook(OnWindowMessage);
            _horizontalWheelSource = null;
        }

        private void DetachHorizontalWheelHookIfInactive()
        {
            if (AssociatedObject?.IsKeyboardFocusWithin != true && AssociatedObject?.IsMouseOver != true)
            {
                DetachHorizontalWheelHook();
            }
        }

        private IntPtr OnWindowMessage(IntPtr hwnd, int message, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (message != WM_MOUSEHWHEEL || AssociatedObject?.IsMouseOver != true)
            {
                return IntPtr.Zero;
            }

            HotkeyMainInput input = ResolveHorizontalWheelInput(wParam);
            if (input.HasValue)
            {
                handled = TryCaptureMouseInput(input, null);
            }

            return IntPtr.Zero;
        }

        internal static HotkeyMainInput ResolveHorizontalWheelInput(IntPtr wParam)
        {
            short delta = unchecked((short)((wParam.ToInt64() >> 16) & ushort.MaxValue));
            return delta switch
            {
                > 0 => HotkeyMainInput.WheelRight,
                < 0 => HotkeyMainInput.WheelLeft,
                _ => HotkeyMainInput.None,
            };
        }

        private void OnPreviewMouseLeftButtonDown(object? sender, MouseButtonEventArgs e)
        {
            if (_getModifiers() != ModifierKeys.None)
            {
                e.Handled = true;
                AssociatedObject?.Focus();
                if (AssociatedObject?.IsKeyboardFocused == true)
                    TryCaptureMouseInput(HotkeyMainInput.FromMouseButton(MouseButton.Left), e);
                return;
            }

            _startNewSequenceOnNextKey = true;
        }

        private void OnPreviewMouseUp(object? sender, MouseButtonEventArgs e)
        {
            _captureSession.TrackKeyUp(MouseButtonVirtualKey(e.ChangedButton));
            int bit = 1 << (int)e.ChangedButton;
            if ((_capturedSideButtonUps & bit) != 0)
            {
                _capturedSideButtonUps &= ~bit;
                e.Handled = true;
            }
        }

        private void OnPreviewMouseWheel(object? sender, MouseWheelEventArgs e)
        {
            if (e.Delta != 0)
            {
                TryCaptureMouseInput(e.Delta > 0 ? HotkeyMainInput.WheelUp : HotkeyMainInput.WheelDown, e);
            }
        }

        private void OnContextMenuOpening(object? sender, ContextMenuEventArgs e)
        {
            if (!_suppressNextContextMenuOpen)
            {
                return;
            }

            _suppressNextContextMenuOpen = false;
            if (e.CursorLeft >= 0) e.Handled = true;
        }

        private void RefreshTextbox(bool revealCapturedInput = false)
        {
            if (AssociatedObject == null) return;

            var text = Target?.DisplayText ?? string.Empty;
            bool changed = !string.Equals(AssociatedObject.Text, text, StringComparison.Ordinal);
            if (changed) AssociatedObject.SetCurrentValue(TextBox.TextProperty, text);
            if (changed || revealCapturedInput) MoveCaretToEnd();
        }

        private void SyncModifiersFromKeyboard()
        {
            if (Target is null)
            {
                return;
            }

            var expected = new List<Key>();
            if (_isKeyDown(Key.LeftCtrl) || _isKeyDown(Key.RightCtrl)) expected.Add(Key.LeftCtrl);
            if (_isKeyDown(Key.LeftShift) || _isKeyDown(Key.RightShift)) expected.Add(Key.LeftShift);
            if (_isKeyDown(Key.LeftAlt) || _isKeyDown(Key.RightAlt)) expected.Add(Key.LeftAlt);
            if (_isKeyDown(Key.LWin) || _isKeyDown(Key.RWin)) expected.Add(Key.LWin);

            foreach (var existing in Target.Modifiers.ToArray())
            {
                Target.RemoveModifier(existing);
            }

            foreach (var modifier in expected)
            {
                Target.AddModifier(modifier);
            }
        }

        private void MoveCaretToEnd()
        {
            if (AssociatedObject == null) return;

            var len = AssociatedObject.Text?.Length ?? 0;
            if (!ShouldMoveCaretToEnd(AssociatedObject.SelectionStart, AssociatedObject.SelectionLength, len))
            {
                return;
            }

            AssociatedObject.SelectionLength = 0;
            AssociatedObject.SelectionStart = len;
            AssociatedObject.CaretIndex = len;
        }

        private void ClearModifierOnlyState()
        {
            bool ownsPreview = _isPreviewingModifiers;
            _isPreviewingModifiers = false;
            if (!ownsPreview || Target is null || Target.HasMainInput || Target.Modifiers.Count == 0)
            {
                return;
            }

            var modifiers = Target.Modifiers.ToArray();
            foreach (var modifier in modifiers)
            {
                Target.RemoveModifier(modifier);
            }

            _startNewSequenceOnNextKey = true;
            RefreshTextbox(revealCapturedInput: true);
        }

        private static int MouseButtonVirtualKey(MouseButton button) => button switch
        {
            MouseButton.Left => 0x01,
            MouseButton.Right => 0x02,
            MouseButton.Middle => 0x04,
            MouseButton.XButton1 => 0x05,
            MouseButton.XButton2 => 0x06,
            _ => 0,
        };

        private bool TryCaptureMouseInput(HotkeyMainInput input, InputEventArgs? e)
        {
            if (Target is null)
            {
                return false;
            }

            List<Key> activeModifiers = GetActiveModifiers();
            if (activeModifiers.Count == 0 && !input.AllowsStandaloneWithoutModifier)
            {
                return false;
            }

            AssociatedObject?.Focus();
            TrackPressedModifiers();
            if (input.Kind == HotkeyMainInputKind.MouseButton)
                _captureSession.TrackKeyDown(MouseButtonVirtualKey(input.MouseButton));
            e?.Handled = true;
            CancelPendingGamepadCapture();
            _isPreviewingModifiers = false;

            if (!Target.IsSupportedHotkey(input, activeModifiers))
            {
                _startNewSequenceOnNextKey = true;
                Target.SetRejectedHotkey(input, activeModifiers);
                RefreshTextbox(revealCapturedInput: true);
                return true;
            }

            if (_startNewSequenceOnNextKey)
            {
                Target.Reset();
                _startNewSequenceOnNextKey = false;
            }

            SyncModifiersFromKeyboard();
            Target.SetMain(input);
            if (e is MouseButtonEventArgs mouseButtonEventArgs &&
                ShouldSuppressContextMenuAfterMouseCapture(mouseButtonEventArgs.ChangedButton, _getModifiers()))
            {
                _suppressNextContextMenuOpen = true;
            }
            RefreshTextbox(revealCapturedInput: true);
            _startNewSequenceOnNextKey = true;
            return true;
        }
    }
}
