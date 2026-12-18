using AudioPilot.Logging;

namespace AudioPilot.Services.Hotkeys;

/// <summary>Represents a registered hotkey bound to a MIDI trigger (Note or Control Change).</summary>
public readonly record struct MidiHotkeyBinding(
    int Id,
    MidiTrigger Trigger,
    Action Callback,
    string Description = "",
    bool AllowRepeat = false,
    bool IsMicrophoneHold = false,
    bool HoldMutes = false);

/// <summary>
/// Listens to USB and virtual MIDI controllers to dispatch registered MIDI Note/CC triggers,
/// hold-to-mute / push-to-talk actions, repeating volume/seek holds, and live UI shortcut capture.
/// Stays completely dormant (zero threads, zero open MIDI ports, zero timers) when unused.
/// </summary>
public sealed class MidiHotkeyService : IDisposable
{
    internal static readonly TimeSpan RepeatInitialDelay = TimeSpan.FromMilliseconds(400);
    internal static readonly TimeSpan RepeatInterval = TimeSpan.FromMilliseconds(120);

    private readonly record struct PressedKey(int PortId, MidiTriggerKind Kind, byte Channel, byte Number);

    private readonly record struct ActiveHold(int Id, MidiTrigger Trigger, bool Muted);

    private readonly record struct RepeatState(MidiHotkeyBinding Binding);

    private readonly bool _ownsBackend;
    private readonly IMidiInputBackend _backend;
    private readonly Logger _logger;
    private readonly TimeProvider _timeProvider;
    private readonly Func<bool> _isDispatchSuspended;
    private readonly Func<bool>? _isInputDesktopActive;
    private readonly Lock _sync = new();
    private readonly Lock _backendActivationSync = new();
    private readonly HashSet<PressedKey> _pressedKeys = [];

    private MidiHotkeyBinding[] _bindings = [];
    private bool _disposed;
    private bool _desiredBackendActive;
    private bool _backendActive;
    private bool _reportedBackendActive;
    private ITimer? _repeatTimer;

    private ActiveHold? _activePttHold;
    private ActiveHold? _activeHoldToMute;
    private RepeatState? _repeatState;

    private Action<MidiTrigger>? _captureCommit;
    private bool _captureContinuous;

    public MidiHotkeyService(
        IMidiInputBackend? backend = null,
        Logger? logger = null,
        TimeProvider? timeProvider = null,
        Func<bool>? isDispatchSuspended = null,
        Func<bool>? isInputDesktopActive = null)
    {
        _ownsBackend = backend == null;
        _backend = backend ?? new WinMmMidiInputBackend(logger);
        _logger = logger ?? Logger.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _isDispatchSuspended = isDispatchSuspended ?? (static () => false);
        _isInputDesktopActive = isInputDesktopActive;

        _backend.ShortMessageReceived += OnShortMessageReceived;
        _backend.PortClosed += OnPortClosed;
    }

    public event Action<MidiHotkeyBinding>? BindingTriggered;
    public event Action<bool, Func<bool>>? MicrophoneHoldStarted;
    public event Action? MicrophoneHoldReleased;

    public bool IsActive
    {
        get { lock (_sync) return !_disposed && _reportedBackendActive; }
    }

    public bool HasActiveBindings => ActiveBindingCount > 0;

    internal int ActiveBindingCount
    {
        get { lock (_sync) return _disposed ? 0 : _bindings.Length; }
    }

    /// <summary>Reads cached MIDI host status without opening ports or waking a dormant backend.</summary>
    public (bool Active, int BindingCount, int? OpenPortCount, int BusyPortCount) CapturePassiveStatus()
    {
        bool active;
        int bindingCount;
        lock (_sync)
        {
            if (_disposed)
            {
                return (false, 0, null, 0);
            }

            active = _reportedBackendActive;
            bindingCount = _bindings.Length;
        }

        if (!active || _backend.State != MidiInputState.Running)
        {
            return (false, bindingCount, null, 0);
        }

        (int openPorts, int busyPorts) = _backend.CapturePassiveStatus();
        return (true, bindingCount, openPorts, busyPorts);
    }

    public void UpdateBindings(IReadOnlyList<MidiHotkeyBinding>? bindings)
    {
        bool shouldReleaseHold = false;

        lock (_sync)
        {
            if (_disposed) return;

            _bindings = BuildBindings(bindings);

            if (_activePttHold.HasValue && !HasMatchingHoldBindingLocked(_activePttHold.Value))
            {
                _activePttHold = null;
                shouldReleaseHold = true;
            }

            if (_activeHoldToMute.HasValue && !HasMatchingHoldBindingLocked(_activeHoldToMute.Value))
            {
                _activeHoldToMute = null;
                shouldReleaseHold = true;
            }

            shouldReleaseHold |= ReleaseUnheldStatesLocked();
            ClearRepeatStateLocked();

            bool needActive = _bindings.Length > 0 || _captureCommit != null;
            _desiredBackendActive = needActive;
            if (!needActive)
            {
                _pressedKeys.Clear();
            }
        }

        SyncBackendActivation();

        if (shouldReleaseHold)
        {
            NotifyHoldReleased();
        }
    }

    public void CancelActiveInput()
    {
        bool shouldReleaseHold = false;
        lock (_sync)
        {
            if (_disposed) return;
            if (_pressedKeys.Count == 0 && !_activePttHold.HasValue && !_activeHoldToMute.HasValue && !_repeatState.HasValue)
            {
                return;
            }

            _pressedKeys.Clear();
            ClearRepeatStateLocked();

            if (_activePttHold.HasValue)
            {
                _activePttHold = null;
                shouldReleaseHold = true;
            }

            if (_activeHoldToMute.HasValue)
            {
                _activeHoldToMute = null;
                shouldReleaseHold = true;
            }
        }

        if (shouldReleaseHold)
        {
            NotifyHoldReleased();
        }
    }

    public void BeginCapture(Action<MidiTrigger> onTriggerCaptured, bool continuous = false)
    {
        ArgumentNullException.ThrowIfNull(onTriggerCaptured);
        bool shouldReleaseHold = false;

        lock (_sync)
        {
            if (_disposed) return;
            _captureCommit = onTriggerCaptured;
            _captureContinuous = continuous;
            _desiredBackendActive = true;
            ClearRepeatStateLocked();

            if (_activePttHold.HasValue)
            {
                _activePttHold = null;
                shouldReleaseHold = true;
            }

            if (_activeHoldToMute.HasValue)
            {
                _activeHoldToMute = null;
                shouldReleaseHold = true;
            }
        }

        SyncBackendActivation();

        if (shouldReleaseHold)
        {
            NotifyHoldReleased();
        }
    }

    public void EndCapture()
    {
        lock (_sync)
        {
            if (_disposed) return;
            _captureCommit = null;
            _captureContinuous = false;
            _desiredBackendActive = _bindings.Length > 0;
            if (!_desiredBackendActive)
            {
                _pressedKeys.Clear();
            }
        }

        SyncBackendActivation();
    }

    public void Dispose()
    {
        ITimer? repeatTimer;
        bool shouldReleaseHold = false;

        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _desiredBackendActive = false;
            _bindings = [];
            _pressedKeys.Clear();
            _captureCommit = null;
            _captureContinuous = false;
            _repeatState = null;
            repeatTimer = _repeatTimer;
            _repeatTimer = null;

            if (_activePttHold.HasValue)
            {
                _activePttHold = null;
                shouldReleaseHold = true;
            }

            if (_activeHoldToMute.HasValue)
            {
                _activeHoldToMute = null;
                shouldReleaseHold = true;
            }
        }

        _backend.ShortMessageReceived -= OnShortMessageReceived;
        _backend.PortClosed -= OnPortClosed;
        repeatTimer?.Dispose();
        SyncBackendActivation();

        if (_ownsBackend)
        {
            _backend.Dispose();
        }

        if (shouldReleaseHold)
        {
            NotifyHoldReleased();
        }
    }

    private void OnShortMessageReceived(int portId, uint rawMessage)
    {
        if (!MidiShortMessageParser.TryDecode(rawMessage, out MidiTriggerKind kind, out byte channel, out byte number, out bool isPressed))
        {
            return;
        }

        Action<MidiTrigger>? captureCallback = null;
        MidiTrigger capturedTrigger = default;
        bool deactivateBackendAfterCapture = false;
        List<MidiHotkeyBinding>? bindingsToTrigger = null;
        List<(bool Muted, Func<bool> IsHeld)>? holdsToStart = null;
        bool releaseHold = false;

        lock (_sync)
        {
            if (_disposed || (!_desiredBackendActive && _captureCommit == null))
            {
                return;
            }

            var pressedKey = new PressedKey(portId, kind, channel, number);
            if (!isPressed)
            {
                if (_pressedKeys.Remove(pressedKey))
                {
                    releaseHold = ReleaseUnheldStatesLocked();
                }

                goto Dispatch;
            }

            // Edge-trigger only: continuous CC changes above threshold (e.g. fader/knob 65 -> 127) must not re-fire.
            if (!_pressedKeys.Add(pressedKey))
            {
                return;
            }

            if (_captureCommit != null)
            {
                captureCallback = _captureCommit;
                capturedTrigger = new MidiTrigger(kind, channel, number);
                if (!_captureContinuous)
                {
                    _captureCommit = null;
                    _desiredBackendActive = _bindings.Length > 0;
                    deactivateBackendAfterCapture = !_desiredBackendActive;
                }

                goto Dispatch;
            }

            if (_isInputDesktopActive != null && !_isInputDesktopActive())
            {
                _pressedKeys.Clear();
                ClearRepeatStateLocked();
                if (_activePttHold.HasValue)
                {
                    _activePttHold = null;
                    releaseHold = true;
                }

                if (_activeHoldToMute.HasValue)
                {
                    _activeHoldToMute = null;
                    releaseHold = true;
                }

                goto Dispatch;
            }

            if (_isDispatchSuspended() || _bindings.Length == 0)
            {
                return;
            }

            // Prefer exact-channel bindings when present; otherwise fall back to wildcard ("Any") bindings.
            bool matchedExact = false;
            for (int i = 0; i < _bindings.Length; i++)
            {
                MidiHotkeyBinding binding = _bindings[i];
                if (!binding.Trigger.IsAnyChannel && binding.Trigger.Matches(kind, channel, number))
                {
                    matchedExact = true;
                    ActivateBindingLocked(binding, ref bindingsToTrigger, ref holdsToStart);
                }
            }

            if (!matchedExact)
            {
                for (int i = 0; i < _bindings.Length; i++)
                {
                    MidiHotkeyBinding binding = _bindings[i];
                    if (binding.Trigger.IsAnyChannel && binding.Trigger.Matches(kind, channel, number))
                    {
                        ActivateBindingLocked(binding, ref bindingsToTrigger, ref holdsToStart);
                    }
                }
            }
        }

    Dispatch:
        if (captureCallback != null)
        {
            InvokeCapture(captureCallback, capturedTrigger);
        }

        if (deactivateBackendAfterCapture)
        {
            // Marshal deactivation off the WinMM worker callback thread to prevent self-join stalls and AB-BA deadlocks.
            ThreadPool.UnsafeQueueUserWorkItem(static svc => svc.SyncBackendActivation(), this, preferLocal: false);
        }

        if (releaseHold)
        {
            NotifyHoldReleased();
        }

        if (holdsToStart != null)
        {
            for (int i = 0; i < holdsToStart.Count; i++)
            {
                (bool muted, Func<bool> isHeld) = holdsToStart[i];
                SafeInvoke(() => MicrophoneHoldStarted?.Invoke(muted, isHeld), nameof(MicrophoneHoldStarted));
            }
        }

        if (bindingsToTrigger != null)
        {
            for (int i = 0; i < bindingsToTrigger.Count; i++)
            {
                MidiHotkeyBinding binding = bindingsToTrigger[i];
                InvokeBinding(binding);
            }
        }
    }

    private void OnPortClosed(int portId)
    {
        bool releaseHold = false;
        lock (_sync)
        {
            if (_disposed || _pressedKeys.Count == 0)
            {
                return;
            }

            int removed = _pressedKeys.RemoveWhere(key => key.PortId == portId);
            if (removed > 0)
            {
                releaseHold = ReleaseUnheldStatesLocked();
            }
        }

        if (releaseHold)
        {
            NotifyHoldReleased();
        }
    }

    private void OnRepeatTimerTick(object? state)
    {
        MidiHotkeyBinding? bindingToRepeat = null;
        bool releaseHold = false;

        lock (_sync)
        {
            if (_disposed || _repeatState is not RepeatState repeat)
            {
                ClearRepeatStateLocked();
                return;
            }

            bool desktopUnavailable = _isInputDesktopActive != null && !_isInputDesktopActive();
            if (desktopUnavailable)
            {
                _pressedKeys.Clear();
                ClearRepeatStateLocked();
                if (_activePttHold.HasValue)
                {
                    _activePttHold = null;
                    releaseHold = true;
                }

                if (_activeHoldToMute.HasValue)
                {
                    _activeHoldToMute = null;
                    releaseHold = true;
                }
            }
            else if (_captureCommit != null || _isDispatchSuspended() || !AnyPressedMatchesLocked(repeat.Binding.Trigger))
            {
                ClearRepeatStateLocked();
            }
            else
            {
                bindingToRepeat = repeat.Binding;
            }
        }

        if (releaseHold)
        {
            NotifyHoldReleased();
        }

        if (bindingToRepeat is MidiHotkeyBinding binding)
        {
            InvokeBinding(binding);
        }
    }

    private void ActivateBindingLocked(
        MidiHotkeyBinding binding,
        ref List<MidiHotkeyBinding>? bindingsToTrigger,
        ref List<(bool Muted, Func<bool> IsHeld)>? holdsToStart)
    {
        if (binding.IsMicrophoneHold)
        {
            ActiveHold hold = new(binding.Id, binding.Trigger, binding.HoldMutes);
            if (binding.HoldMutes)
            {
                _activeHoldToMute = hold;
            }
            else
            {
                _activePttHold = hold;
            }

            holdsToStart ??= [];
            holdsToStart.Add((hold.Muted, () => IsHoldStillPressed(hold.Id, hold.Trigger, hold.Muted)));
            return;
        }

        bindingsToTrigger ??= [];
        bindingsToTrigger.Add(binding);
        if (binding.AllowRepeat)
        {
            ArmRepeatTimerLocked(binding);
        }
    }

    private bool IsHoldStillPressed(int id, MidiTrigger trigger, bool muted)
    {
        if (_isInputDesktopActive != null && !_isInputDesktopActive())
        {
            CancelActiveInput();
            return false;
        }

        lock (_sync)
        {
            ActiveHold? currentHold = muted ? _activeHoldToMute : _activePttHold;
            return !_disposed
                && _captureCommit == null
                && !_isDispatchSuspended()
                && currentHold is ActiveHold hold
                && hold.Id == id
                && hold.Trigger == trigger
                && AnyPressedMatchesLocked(trigger);
        }
    }

    private bool ReleaseUnheldStatesLocked()
    {
        bool releaseHold = false;
        if (_activePttHold is ActiveHold pttHold && !AnyPressedMatchesLocked(pttHold.Trigger))
        {
            _activePttHold = null;
            releaseHold = true;
        }

        if (_activeHoldToMute is ActiveHold muteHold && !AnyPressedMatchesLocked(muteHold.Trigger))
        {
            _activeHoldToMute = null;
            releaseHold = true;
        }

        if (_repeatState is RepeatState repeat && !AnyPressedMatchesLocked(repeat.Binding.Trigger))
        {
            ClearRepeatStateLocked();
        }

        return releaseHold;
    }

    private bool AnyPressedMatchesLocked(MidiTrigger trigger)
    {
        foreach (PressedKey key in _pressedKeys)
        {
            // A press routed to an exact-channel shortcut cannot keep a fallback hold or repeat alive.
            if (trigger.Matches(key.Kind, key.Channel, key.Number) &&
                (!trigger.IsAnyChannel || !HasExactBindingLocked(key)))
            {
                return true;
            }
        }

        return false;
    }

    private bool HasExactBindingLocked(PressedKey key)
    {
        foreach (ref readonly var binding in _bindings.AsSpan())
        {
            if (!binding.Trigger.IsAnyChannel && binding.Trigger.Matches(key.Kind, key.Channel, key.Number))
                return true;
        }
        return false;
    }

    private bool HasMatchingHoldBindingLocked(ActiveHold hold)
    {
        for (int i = 0; i < _bindings.Length; i++)
        {
            MidiHotkeyBinding binding = _bindings[i];
            if (binding.IsMicrophoneHold && binding.Id == hold.Id && binding.Trigger == hold.Trigger && binding.HoldMutes == hold.Muted)
            {
                return true;
            }
        }

        return false;
    }

    private void ArmRepeatTimerLocked(MidiHotkeyBinding binding)
    {
        _repeatState = new RepeatState(binding);
        if (_repeatTimer == null)
        {
            _repeatTimer = _timeProvider.CreateTimer(OnRepeatTimerTick, null, RepeatInitialDelay, RepeatInterval);
        }
        else
        {
            _repeatTimer.Change(RepeatInitialDelay, RepeatInterval);
        }
    }

    private void ClearRepeatStateLocked()
    {
        _repeatState = null;
        _repeatTimer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
    }

    private void SyncBackendActivation()
    {
        lock (_backendActivationSync)
        {
            bool shouldBeActive;
            lock (_sync)
            {
                shouldBeActive = !_disposed && _desiredBackendActive;
            }

            if (_backendActive == shouldBeActive)
            {
                return;
            }

            try
            {
                _backend.SetActive(shouldBeActive);
                _backendActive = shouldBeActive;
                lock (_sync)
                {
                    _reportedBackendActive = !_disposed && shouldBeActive;
                }
            }
            catch (Exception ex)
            {
                _logger.Warning("MidiHotkeyService", () => $"midi-backend-activation-failed | active={shouldBeActive} error={ex.GetType().Name}", nameof(SyncBackendActivation), ex);
            }
        }
    }

    private void InvokeBinding(MidiHotkeyBinding binding)
    {
        SafeInvoke(() =>
        {
            if (BindingTriggered != null)
            {
                BindingTriggered(binding);
            }
            else
            {
                binding.Callback();
            }
        }, nameof(BindingTriggered));
    }

    private void InvokeCapture(Action<MidiTrigger> callback, MidiTrigger value) =>
        SafeInvoke(() => callback(value), nameof(BeginCapture));

    private void NotifyHoldReleased() =>
        SafeInvoke(() => MicrophoneHoldReleased?.Invoke(), nameof(MicrophoneHoldReleased));

    private void SafeInvoke(Action callback, string operation)
    {
        try
        {
            callback();
        }
        catch (Exception ex)
        {
            _logger.Warning("MidiHotkeyService", $"midi-callback-failed | operation={operation} error={ex.GetType().Name}", operation, ex);
        }
    }

    private static MidiHotkeyBinding[] BuildBindings(IReadOnlyList<MidiHotkeyBinding>? bindings)
    {
        if (bindings == null || bindings.Count == 0)
        {
            return [];
        }

        List<MidiHotkeyBinding> valid = [with(bindings.Count)];
        for (int i = 0; i < bindings.Count; i++)
        {
            MidiHotkeyBinding binding = bindings[i];
            if (binding.Trigger.HasValue)
            {
                valid.Add(binding);
            }
        }

        return [.. valid];
    }
}
