using AudioPilot.Logging;

namespace AudioPilot.Services.Hotkeys;

/// <summary>Represents a registered hotkey bound to a gamepad button chord.</summary>
public readonly record struct GamepadHotkeyBinding(
    int Id,
    GamepadButtons Buttons,
    Action Callback,
    string Description = "",
    bool AllowRepeat = false,
    bool IsMicrophoneHold = false,
    bool HoldMutes = false);

/// <summary>
/// Polls XInput, PlayStation (DualShock 4 / DualSense / DualSense Edge), and generic HID/DirectInput controllers
/// adaptively to dispatch registered gamepad hotkey chords and support live UI chord capture.
/// Stays completely dormant (zero timers, zero threads, zero polling) when no gamepad hotkeys are registered and capture is inactive.
/// </summary>
public sealed class GamepadChordService : IDisposable
{
    internal static readonly TimeSpan ConnectedPollInterval = TimeSpan.FromMilliseconds(25);
    internal static readonly TimeSpan CaptureDisconnectedPollInterval = TimeSpan.FromMilliseconds(400);
    internal static readonly TimeSpan DisconnectedPollInterval = TimeSpan.FromMilliseconds(1500);
    internal static readonly TimeSpan RepeatInitialDelay = TimeSpan.FromMilliseconds(400);
    internal static readonly TimeSpan RepeatInterval = TimeSpan.FromMilliseconds(120);
    internal static readonly TimeSpan SubsetDisambiguationDelay = TimeSpan.FromMilliseconds(75);

    private readonly record struct RegisteredBinding(GamepadHotkeyBinding Binding, int ButtonCount, bool IsStrictSubset);

    private readonly record struct ActiveHold(int Id, GamepadButtons Buttons, bool Muted);

    private readonly record struct RepeatState(GamepadHotkeyBinding Binding, long Started, TimeSpan Delay);

    private readonly record struct PendingSubsetBinding(GamepadHotkeyBinding Binding, long Started);

    private readonly bool _ownsReader;
    private readonly IGamepadInputReader _reader;
    private readonly Logger _logger;
    private readonly TimeProvider _timeProvider;
    private readonly Func<bool> _isDispatchSuspended;
    private readonly Func<bool>? _isInputDesktopActive;
    private readonly Lock _sync = new();
    private readonly Lock _readerActivationSync = new();
    private readonly GamepadButtons[] _previousButtons;
    private readonly GamepadButtons[] _currentButtons;
    private readonly bool[] _connected;

    private RegisteredBinding[] _bindings = [];
    private bool _disposed;
    private bool _pollingActive;
    private bool _desiredReaderActive;
    private bool _readerActive;
    private int _bindingsSyncDepth;
    private const int PollStateIdle = 0;
    private const int PollStateActive = 1;
    private const int PollStateDirty = 2;

    private TimeSpan _currentInterval = Timeout.InfiniteTimeSpan;
    private ITimer? _timer;
    private int _pollState;

    public GamepadChordService(
        IGamepadInputReader? reader = null,
        Logger? logger = null,
        TimeProvider? timeProvider = null,
        Func<bool>? isDispatchSuspended = null,
        Func<bool>? isInputDesktopActive = null)
    {
        _ownsReader = reader == null;
        _reader = reader ?? CompositeGamepadInputReader.CreateDefault(logger);
        _logger = logger ?? Logger.Instance;
        _timeProvider = timeProvider ?? TimeProvider.System;
        _isDispatchSuspended = isDispatchSuspended ?? (static () => false);
        _isInputDesktopActive = isInputDesktopActive;
        int slotCount = ResolveSlotCount(reader);
        _previousButtons = new GamepadButtons[slotCount];
        _currentButtons = new GamepadButtons[slotCount];
        _connected = new bool[slotCount];
        _reader.StateChanged += OnReaderStateChanged;
    }

    private ActiveHold? _activePttHold;
    private ActiveHold? _activeHoldToMute;
    private RepeatState? _repeatState;
    private List<PendingSubsetBinding>? _pendingSubsets;

    private Action<GamepadButtons>? _captureCommit;
    private Action<GamepadButtons>? _capturePreview;
    private bool _captureContinuous;
    private bool _capturePreparing;
    private long _captureSequence;
    private GamepadButtons _capturePeakButtons;
    private int _captureSlot = -1;
    private bool _captureWaitingForInitialRelease;

    public event Action<GamepadHotkeyBinding>? BindingTriggered;
    public event Action<bool, Func<bool>>? MicrophoneHoldStarted;
    public event Action? MicrophoneHoldReleased;

    public bool IsPollingActive
    {
        get { lock (_sync) return !_disposed && _pollingActive; }
    }

    public bool HasActiveBindings
    {
        get { lock (_sync) return !_disposed && _bindings.Length > 0; }
    }

    /// <summary>Reads cached gamepad host state without polling hardware or waking a dormant reader.</summary>
    public (bool PollingActive, int BindingCount, int? ConnectedSlotCount) CapturePassiveStatus()
    {
        lock (_sync)
        {
            if (_disposed)
            {
                return (false, 0, null);
            }

            if (!_pollingActive)
            {
                return (false, _bindings.Length, null);
            }

            int connected = 0;
            for (int i = 0; i < _connected.Length; i++)
            {
                if (_connected[i])
                {
                    connected++;
                }
            }

            return (true, _bindings.Length, connected);
        }
    }

    /// <summary>Returns cached connected controller descriptions when polling is active, or null while dormant.</summary>
    public IReadOnlyList<string>? CapturePassiveControllers()
    {
        lock (_sync)
        {
            if (_disposed || !_pollingActive)
            {
                return null;
            }
        }

        try
        {
            return _reader.DescribeConnectedControllers();
        }
        catch
        {
            return [];
        }
    }

    public void UpdateBindings(IReadOnlyList<GamepadHotkeyBinding>? bindings)
    {
        bool shouldReleaseHold = false;
        bool needHardwareSync = false;

        lock (_sync)
        {
            if (_disposed) return;

            _bindings = BuildBindings(bindings);

            if (_activePttHold.HasValue && !HasMatchingHoldBinding(_activePttHold.Value))
            {
                _activePttHold = null;
                shouldReleaseHold = true;
            }

            if (_activeHoldToMute.HasValue && !HasMatchingHoldBinding(_activeHoldToMute.Value))
            {
                _activeHoldToMute = null;
                shouldReleaseHold = true;
            }

            _repeatState = null;
            _pendingSubsets = null;

            bool needActive = _bindings.Length > 0 || _captureCommit != null;
            _desiredReaderActive = needActive;
            if (!needActive)
            {
                UpdatePollingTimerLocked(anyConnectedHint: null);
            }
            else
            {
                _bindingsSyncDepth++;
                needHardwareSync = true;
            }
        }

        bool syncDepthDecremented = false;
        try
        {
            SyncReaderActivation();

            if (needHardwareSync)
            {
                lock (_sync)
                {
                    if (!_disposed && (_bindings.Length > 0 || _captureCommit != null))
                    {
                        SyncPreviousButtonsFromHardwareLocked();
                        UpdatePollingTimerLocked(anyConnectedHint: null);
                    }

                    if (_bindingsSyncDepth > 0)
                    {
                        _bindingsSyncDepth--;
                    }

                    syncDepthDecremented = true;
                }
            }
        }
        finally
        {
            if (needHardwareSync && !syncDepthDecremented)
            {
                lock (_sync)
                {
                    if (_bindingsSyncDepth > 0)
                    {
                        _bindingsSyncDepth--;
                    }
                }
            }
        }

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
            if (!_pollingActive && !_activePttHold.HasValue && !_activeHoldToMute.HasValue && !_repeatState.HasValue && (_pendingSubsets == null || _pendingSubsets.Count == 0))
            {
                return;
            }

            _repeatState = null;
            _pendingSubsets = null;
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

            if (_pollingActive)
            {
                SyncPreviousButtonsFromHardwareLocked();
            }
        }

        if (shouldReleaseHold)
        {
            NotifyHoldReleased();
        }
    }

    public void BeginCapture(
        Action<GamepadButtons> onChordCaptured,
        Action<GamepadButtons>? onPreviewChanged = null,
        bool continuous = false)
    {
        ArgumentNullException.ThrowIfNull(onChordCaptured);
        bool shouldReleaseHold = false;
        long captureSequence;

        lock (_sync)
        {
            if (_disposed) return;
            captureSequence = ++_captureSequence;
            _captureCommit = onChordCaptured;
            _capturePreview = onPreviewChanged;
            _captureContinuous = continuous;
            _capturePreparing = true;
            _capturePeakButtons = GamepadButtons.None;
            _captureSlot = -1;
            _captureWaitingForInitialRelease = false;
            _desiredReaderActive = true;
            _repeatState = null;
            _pendingSubsets = null;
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

        SyncReaderActivation();

        lock (_sync)
        {
            if (!_disposed && _captureSequence == captureSequence && _captureCommit != null)
            {
                bool anyConnected = ProbeInitialCaptureStateLocked(out GamepadButtons initialButtons);
                _capturePeakButtons = GamepadButtons.None;
                _captureSlot = -1;
                _captureWaitingForInitialRelease = initialButtons != GamepadButtons.None;
                _capturePreparing = false;
                UpdatePollingTimerLocked(anyConnectedHint: anyConnected);
            }
        }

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
            _captureSequence++;
            _captureCommit = null;
            _capturePreview = null;
            _captureContinuous = false;
            _capturePreparing = false;
            _capturePeakButtons = GamepadButtons.None;
            _captureSlot = -1;
            _captureWaitingForInitialRelease = false;
            _desiredReaderActive = _bindings.Length > 0;
            if (_desiredReaderActive)
            {
                SyncPreviousButtonsFromHardwareLocked();
            }

            UpdatePollingTimerLocked(anyConnectedHint: null);
        }

        SyncReaderActivation();
    }

    internal void PollOnceForTests() => PollTick();

    private void OnTimerTick(object? state) => PollTick();

    private void OnReaderStateChanged()
    {
        lock (_sync)
        {
            if (_disposed || (!_pollingActive && _captureCommit == null))
            {
                return;
            }
        }

        // Single-flight atomic state machine: Idle -> Active (queue once), Active -> Dirty (re-drain in flight), Dirty -> Dirty (coalesced).
        while (true)
        {
            int state = Volatile.Read(ref _pollState);
            if (state == PollStateDirty)
            {
                return;
            }

            if (state == PollStateIdle)
            {
                if (Interlocked.CompareExchange(ref _pollState, PollStateActive, PollStateIdle) == PollStateIdle)
                {
                    ThreadPool.UnsafeQueueUserWorkItem(static service => service.DrainPollQueue(), this, preferLocal: false);
                    return;
                }
            }
            else if (Interlocked.CompareExchange(ref _pollState, PollStateDirty, PollStateActive) == PollStateActive)
            {
                return;
            }
        }
    }

    private void PollTick()
    {
        if (Interlocked.CompareExchange(ref _pollState, PollStateActive, PollStateIdle) != PollStateIdle)
        {
            return;
        }

        DrainPollQueue();
    }

    private void DrainPollQueue()
    {
        const int maxDrainPasses = 8;
        bool requeueContinuation = false;
        try
        {
            for (int pass = 0; pass < maxDrainPasses; pass++)
            {
                Interlocked.Exchange(ref _pollState, PollStateActive);
                PollTickOnce();

                if (Interlocked.CompareExchange(ref _pollState, PollStateIdle, PollStateActive) == PollStateActive)
                {
                    return;
                }

                if (pass == maxDrainPasses - 1)
                {
                    Interlocked.Exchange(ref _pollState, PollStateActive);
                    requeueContinuation = true;
                    return;
                }
            }
        }
        catch
        {
            Interlocked.Exchange(ref _pollState, PollStateIdle);
            throw;
        }
        finally
        {
            if (requeueContinuation)
            {
                bool active;
                lock (_sync)
                {
                    active = !_disposed && (_pollingActive || _captureCommit != null);
                }

                if (active)
                {
                    ThreadPool.UnsafeQueueUserWorkItem(static service => service.DrainPollQueue(), this, preferLocal: false);
                }
                else
                {
                    Interlocked.Exchange(ref _pollState, PollStateIdle);
                }
            }
        }
    }

    private void PollTickOnce()
    {
        List<GamepadHotkeyBinding>? bindingsToTrigger = null;
        List<(bool Muted, Func<bool> IsHeld)>? holdsToStart = null;
        bool releaseHold = false;
        Action<GamepadButtons>? previewCallback = null;
        GamepadButtons previewButtons = GamepadButtons.None;
        Action<GamepadButtons>? commitCallback = null;
        GamepadButtons commitButtons = GamepadButtons.None;
        bool syncActivationAfterPoll = false;

        lock (_sync)
        {
            if (_disposed || (!_pollingActive && _captureCommit == null))
            {
                return;
            }

            bool anyConnected = false;
            int firstPressedSlot = -1;
            for (int slot = 0; slot < _currentButtons.Length; slot++)
            {
                bool connected = TryReadSlotSafe(slot, out GamepadButtons buttons);
                _connected[slot] = connected;
                _currentButtons[slot] = connected ? buttons : GamepadButtons.None;
                if (connected)
                {
                    anyConnected = true;
                    if (firstPressedSlot < 0 && buttons != GamepadButtons.None) firstPressedSlot = slot;
                }
            }

            if (_captureCommit != null)
            {
                if (!_capturePreparing)
                {
                    if (_captureWaitingForInitialRelease)
                    {
                        _captureWaitingForInitialRelease = firstPressedSlot >= 0;
                    }
                    else if (_captureSlot >= 0 || firstPressedSlot >= 0)
                    {
                        // Dispatch requires simultaneous buttons on a single slot. Keep the largest
                        // chord actually observed there, even if another pad is pressed mid-capture.
                        if (_captureSlot < 0) _captureSlot = firstPressedSlot;
                        GamepadButtons current = _currentButtons[_captureSlot];
                        int count = GamepadChordSyntax.CountButtons(current);
                        if (!_connected[_captureSlot] || count > GamepadChordSyntax.MaxButtonsPerChord)
                        {
                            // Losing the controller is not a release. Clear any preview and rearm.
                            previewCallback = _capturePreview;
                        }
                        else if (current == GamepadButtons.None)
                        {
                            commitCallback = _captureCommit;
                            commitButtons = _capturePeakButtons;
                            if (!_captureContinuous)
                            {
                                _captureCommit = null;
                                _capturePreview = null;
                                _desiredReaderActive = _bindings.Length > 0;
                                syncActivationAfterPoll = !_desiredReaderActive;
                            }
                        }
                        else if (count > GamepadChordSyntax.CountButtons(_capturePeakButtons))
                        {
                            _capturePeakButtons = current;
                            previewCallback = _capturePreview;
                            previewButtons = current;
                        }

                        if (current == GamepadButtons.None || count > GamepadChordSyntax.MaxButtonsPerChord)
                        {
                            _captureSlot = -1;
                            _capturePeakButtons = GamepadButtons.None;
                            _captureWaitingForInitialRelease = firstPressedSlot >= 0;
                        }
                    }
                }

                for (int slot = 0; slot < _previousButtons.Length; slot++)
                {
                    _previousButtons[slot] = _currentButtons[slot];
                }

                UpdatePollingTimerLocked(anyConnected);
            }
            else
            {
                bool hasActiveInputState = firstPressedSlot >= 0
                    || _activePttHold.HasValue
                    || _activeHoldToMute.HasValue
                    || _repeatState.HasValue
                    || (_pendingSubsets != null && _pendingSubsets.Count > 0);
                bool desktopUnavailable = hasActiveInputState && _isInputDesktopActive != null && !_isInputDesktopActive();
                if (desktopUnavailable)
                {
                    _reader.ClearPressedState();
                    Array.Clear(_currentButtons);
                    Array.Clear(_previousButtons);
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

                    _repeatState = null;
                    _pendingSubsets = null;
                    UpdatePollingTimerLocked(anyConnected);
                }
                else
                {
                    bool dispatchSuspended = _isDispatchSuspended();
                    bool syncInProgress = _bindingsSyncDepth > 0;
                    long now = _timeProvider.GetTimestamp();

                    if (dispatchSuspended || syncInProgress)
                    {
                        _pendingSubsets = null;
                    }

                    if (_activePttHold is ActiveHold pttHold
                        && (dispatchSuspended || !AnyConnectedSlotHoldsLocked(pttHold.Buttons)))
                    {
                        _activePttHold = null;
                        releaseHold = true;
                    }

                    if (_activeHoldToMute is ActiveHold muteHold
                        && (dispatchSuspended || !AnyConnectedSlotHoldsLocked(muteHold.Buttons)))
                    {
                        _activeHoldToMute = null;
                        releaseHold = true;
                    }

                    if (_repeatState is RepeatState activeRepeat &&
                        (dispatchSuspended || !AnyConnectedSlotHoldsLocked(activeRepeat.Binding.Buttons)))
                    {
                        _repeatState = null;
                    }

                    if (!dispatchSuspended && !syncInProgress && _bindings.Length > 0)
                    {
                        for (int slot = 0; slot < _currentButtons.Length; slot++)
                        {
                            GamepadButtons current = _currentButtons[slot];
                            GamepadButtons previous = _previousButtons[slot];
                            if (current == previous)
                            {
                                continue;
                            }

                            List<GamepadButtons>? matchedMasks = null;
                            for (int i = 0; i < _bindings.Length; i++)
                            {
                                RegisteredBinding registered = _bindings[i];
                                GamepadHotkeyBinding binding = registered.Binding;
                                if ((current & binding.Buttons) != binding.Buttons)
                                {
                                    continue;
                                }

                                bool wasActiveOnAnySlot = AnyPreviousSlotHeldLocked(binding.Buttons);
                                bool overlapsLongerActive = false;
                                if (matchedMasks != null)
                                {
                                    for (int m = 0; m < matchedMasks.Count; m++)
                                    {
                                        if ((matchedMasks[m] & binding.Buttons) == binding.Buttons)
                                        {
                                            overlapsLongerActive = true;
                                            break;
                                        }
                                    }
                                }

                                matchedMasks ??= [];
                                matchedMasks.Add(binding.Buttons);
                                if (wasActiveOnAnySlot || overlapsLongerActive)
                                {
                                    continue;
                                }

                                CancelPendingSubsetsCoveredByLocked(binding.Buttons);

                                if (registered.IsStrictSubset)
                                {
                                    EnqueuePendingSubsetLocked(binding, now);
                                }
                                else
                                {
                                    ActivateBindingLocked(binding, now, allowRepeatStart: true, ref bindingsToTrigger, ref holdsToStart);
                                }
                            }
                        }

                        ProcessPendingSubsetsLocked(now, ref bindingsToTrigger, ref holdsToStart);

                        // Resolve any longer chord before emitting a repeat due on the same poll.
                        if (_repeatState is RepeatState repeat && _timeProvider.GetElapsedTime(repeat.Started, now) >= repeat.Delay)
                        {
                            bindingsToTrigger ??= [];
                            bindingsToTrigger.Add(repeat.Binding);
                            _repeatState = new RepeatState(repeat.Binding, now, RepeatInterval);
                        }
                    }

                    for (int slot = 0; slot < _previousButtons.Length; slot++)
                    {
                        _previousButtons[slot] = _currentButtons[slot];
                    }

                    UpdatePollingTimerLocked(anyConnected);
                }
            }
        }

        if (previewCallback != null)
        {
            InvokeCapture(previewCallback, previewButtons);
        }

        if (commitCallback != null)
        {
            InvokeCapture(commitCallback, commitButtons);
        }

        if (syncActivationAfterPoll)
        {
            SyncReaderActivation();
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
                GamepadHotkeyBinding binding = bindingsToTrigger[i];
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
        }
    }

    private bool IsHoldStillPressed(int id, GamepadButtons buttons, bool muted)
    {
        lock (_sync)
        {
            ActiveHold? currentHold = muted ? _activeHoldToMute : _activePttHold;
            return !_disposed
                && _captureCommit == null
                && !_isDispatchSuspended()
                && currentHold is ActiveHold hold
                && hold.Id == id
                && hold.Buttons == buttons
                && AnyConnectedSlotHoldsLocked(buttons);
        }
    }

    private bool AnyConnectedSlotHoldsLocked(GamepadButtons buttons)
    {
        for (int slot = 0; slot < _currentButtons.Length; slot++)
        {
            if (_connected[slot] && (_currentButtons[slot] & buttons) == buttons)
            {
                return true;
            }
        }

        return false;
    }

    private bool AnyPreviousSlotHeldLocked(GamepadButtons buttons, bool requireStillConnected = false)
    {
        for (int slot = 0; slot < _previousButtons.Length; slot++)
        {
            if ((!requireStillConnected || _connected[slot]) && (_previousButtons[slot] & buttons) == buttons)
            {
                return true;
            }
        }

        return false;
    }

    private bool TryReadSlotSafe(int slot, out GamepadButtons buttons)
    {
        try
        {
            return _reader.TryReadButtons(slot, out buttons);
        }
        catch (Exception ex)
        {
            _logger.Warning("GamepadChordService", $"gamepad-read-failed | slot={slot} error={ex.GetType().Name}", nameof(TryReadSlotSafe), ex);
            buttons = GamepadButtons.None;
            return false;
        }
    }

    private void InvokeCapture(Action<GamepadButtons> callback, GamepadButtons value) =>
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
            _logger.Warning("GamepadChordService", $"gamepad-callback-failed | operation={operation} error={ex.GetType().Name}", operation, ex);
        }
    }

    private void SyncPreviousButtonsFromHardwareLocked()
    {
        for (int slot = 0; slot < _previousButtons.Length; slot++)
        {
            try
            {
                bool connected = _reader.TryReadButtons(slot, out GamepadButtons buttons);
                _connected[slot] = connected;
                GamepadButtons state = connected ? buttons : GamepadButtons.None;
                _currentButtons[slot] = state;
                _previousButtons[slot] = state;
            }
            catch
            {
                _previousButtons[slot] = _currentButtons[slot];
            }
        }
    }

    private bool ProbeInitialCaptureStateLocked(out GamepadButtons combinedButtons)
    {
        bool anyConnected = false;
        combinedButtons = GamepadButtons.None;
        for (int slot = 0; slot < _currentButtons.Length; slot++)
        {
            try
            {
                bool connected = _reader.TryReadButtons(slot, out GamepadButtons buttons);
                _connected[slot] = connected;
                GamepadButtons state = connected ? buttons : GamepadButtons.None;
                _currentButtons[slot] = state;
                _previousButtons[slot] = state;
                if (connected)
                {
                    anyConnected = true;
                    combinedButtons |= buttons;
                }
            }
            catch
            {
            }
        }

        return anyConnected;
    }

    private void SyncReaderActivation()
    {
        lock (_readerActivationSync)
        {
            bool shouldBeActive;
            lock (_sync)
            {
                shouldBeActive = !_disposed && _desiredReaderActive;
            }

            if (_readerActive == shouldBeActive)
            {
                return;
            }

            try
            {
                _reader.SetActive(shouldBeActive);
                _readerActive = shouldBeActive;
            }
            catch (Exception ex)
            {
                _logger.Warning("GamepadChordService", () => $"gamepad-reader-activation-failed | active={shouldBeActive} error={ex.GetType().Name}", nameof(SyncReaderActivation), ex);
            }
        }
    }

    private static int ResolveSlotCount(IGamepadInputReader? reader) =>
        Math.Max(1, reader?.SlotCount ?? (XInputGamepadReader.MaxUserCount + PlayStationRawInputGamepadReader.MaxDeviceCount));

    private static bool ContainsBindingId(List<GamepadHotkeyBinding> list, int id)
    {
        for (int i = 0; i < list.Count; i++)
        {
            if (list[i].Id == id)
            {
                return true;
            }
        }

        return false;
    }

    private bool HasMatchingHoldBinding(ActiveHold hold)
    {
        for (int i = 0; i < _bindings.Length; i++)
        {
            GamepadHotkeyBinding binding = _bindings[i].Binding;
            if (binding.IsMicrophoneHold && binding.Id == hold.Id && binding.Buttons == hold.Buttons && binding.HoldMutes == hold.Muted)
            {
                return true;
            }
        }

        return false;
    }

    private void UpdatePollingTimerLocked(bool? anyConnectedHint)
    {
        bool needPolling = !_disposed && (_captureCommit != null || _bindings.Length > 0);
        if (!needPolling)
        {
            _pollingActive = false;
            _currentInterval = Timeout.InfiniteTimeSpan;
            _timer?.Change(Timeout.InfiniteTimeSpan, Timeout.InfiniteTimeSpan);
            return;
        }

        bool anyConnected = anyConnectedHint ?? _connected.Any(static c => c);
        TimeSpan desiredInterval = anyConnected
            ? ConnectedPollInterval
            : _captureCommit != null
                ? CaptureDisconnectedPollInterval
                : DisconnectedPollInterval;

        _pollingActive = true;
        if (_timer == null)
        {
            _currentInterval = desiredInterval;
            _timer = _timeProvider.CreateTimer(OnTimerTick, null, desiredInterval, desiredInterval);
            return;
        }

        if (_currentInterval != desiredInterval)
        {
            _currentInterval = desiredInterval;
            _timer.Change(desiredInterval, desiredInterval);
        }
    }

    private void ActivateBindingLocked(
        GamepadHotkeyBinding binding,
        long now,
        bool allowRepeatStart,
        ref List<GamepadHotkeyBinding>? bindingsToTrigger,
        ref List<(bool Muted, Func<bool> IsHeld)>? holdsToStart)
    {
        if (!binding.AllowRepeat && _repeatState is RepeatState activeRepeat
            && (binding.Buttons & activeRepeat.Binding.Buttons) == activeRepeat.Binding.Buttons)
        {
            _repeatState = null;
        }

        if (binding.IsMicrophoneHold)
        {
            ActiveHold? existing = binding.HoldMutes ? _activeHoldToMute : _activePttHold;
            if (existing is ActiveHold existingHold && existingHold.Id == binding.Id)
            {
                return;
            }

            int capturedId = binding.Id;
            GamepadButtons capturedButtons = binding.Buttons;
            bool capturedMuted = binding.HoldMutes;
            var hold = new ActiveHold(capturedId, capturedButtons, capturedMuted);
            if (capturedMuted)
            {
                _activeHoldToMute = hold;
            }
            else
            {
                _activePttHold = hold;
            }

            holdsToStart ??= [];
            holdsToStart.Add((capturedMuted, () => IsHoldStillPressed(capturedId, capturedButtons, capturedMuted)));
            return;
        }

        bindingsToTrigger ??= [];
        if (!ContainsBindingId(bindingsToTrigger, binding.Id))
        {
            bindingsToTrigger.Add(binding);
        }

        if (binding.AllowRepeat)
        {
            if (allowRepeatStart && !(_repeatState is RepeatState existingRepeat && existingRepeat.Binding.Id == binding.Id))
            {
                _repeatState = new RepeatState(binding, now, RepeatInitialDelay);
            }
        }
    }

    private void EnqueuePendingSubsetLocked(GamepadHotkeyBinding binding, long now)
    {
        _pendingSubsets ??= [];
        for (int i = 0; i < _pendingSubsets.Count; i++)
        {
            if (_pendingSubsets[i].Binding.Id == binding.Id)
            {
                return;
            }
        }

        _pendingSubsets.Add(new PendingSubsetBinding(binding, now));
    }

    private void CancelPendingSubsetsCoveredByLocked(GamepadButtons supersetButtons)
    {
        if (_pendingSubsets == null || _pendingSubsets.Count == 0)
        {
            return;
        }

        for (int i = _pendingSubsets.Count - 1; i >= 0; i--)
        {
            GamepadButtons candidate = _pendingSubsets[i].Binding.Buttons;
            if (candidate != supersetButtons && (supersetButtons & candidate) == candidate)
            {
                _pendingSubsets.RemoveAt(i);
            }
        }
    }

    private bool AnyActiveSupersetHeldLocked(GamepadButtons subsetButtons)
    {
        for (int i = 0; i < _bindings.Length; i++)
        {
            GamepadButtons candidate = _bindings[i].Binding.Buttons;
            if (candidate != subsetButtons
                && (candidate & subsetButtons) == subsetButtons
                && AnyConnectedSlotHoldsLocked(candidate))
            {
                return true;
            }
        }

        return false;
    }

    private void ProcessPendingSubsetsLocked(
        long now,
        ref List<GamepadHotkeyBinding>? bindingsToTrigger,
        ref List<(bool Muted, Func<bool> IsHeld)>? holdsToStart)
    {
        if (_pendingSubsets == null || _pendingSubsets.Count == 0)
        {
            return;
        }

        for (int i = _pendingSubsets.Count - 1; i >= 0; i--)
        {
            PendingSubsetBinding pending = _pendingSubsets[i];
            if (AnyActiveSupersetHeldLocked(pending.Binding.Buttons))
            {
                _pendingSubsets.RemoveAt(i);
                continue;
            }

            bool stillHeld = AnyConnectedSlotHoldsLocked(pending.Binding.Buttons);
            if (!stillHeld)
            {
                _pendingSubsets.RemoveAt(i);
                // Only an observed button release qualifies as a quick tap. A lost controller
                // or failed read must not trigger a pending shortcut.
                if (!pending.Binding.IsMicrophoneHold && AnyPreviousSlotHeldLocked(pending.Binding.Buttons, requireStillConnected: true))
                {
                    ActivateBindingLocked(pending.Binding, now, allowRepeatStart: false, ref bindingsToTrigger, ref holdsToStart);
                }

                continue;
            }

            if (_timeProvider.GetElapsedTime(pending.Started, now) >= SubsetDisambiguationDelay)
            {
                _pendingSubsets.RemoveAt(i);
                ActivateBindingLocked(pending.Binding, now, allowRepeatStart: true, ref bindingsToTrigger, ref holdsToStart);
            }
        }
    }

    private static RegisteredBinding[] BuildBindings(IReadOnlyList<GamepadHotkeyBinding>? bindings)
    {
        if (bindings == null || bindings.Count == 0)
        {
            return [];
        }

        List<RegisteredBinding> list = [with(bindings.Count)];
        for (int i = 0; i < bindings.Count; i++)
        {
            GamepadHotkeyBinding binding = bindings[i];
            if (binding.Buttons == GamepadButtons.None)
            {
                continue;
            }

            list.Add(new RegisteredBinding(binding, GamepadChordSyntax.CountButtons(binding.Buttons), IsStrictSubset: false));
        }

        list.Sort(static (left, right) => right.ButtonCount.CompareTo(left.ButtonCount));
        for (int i = 0; i < list.Count; i++)
        {
            GamepadButtons candidate = list[i].Binding.Buttons;
            for (int j = 0; j < i; j++)
            {
                if (list[j].ButtonCount > list[i].ButtonCount
                    && (list[j].Binding.Buttons & candidate) == candidate)
                {
                    list[i] = list[i] with { IsStrictSubset = true };
                    break;
                }
            }
        }

        return [.. list];
    }

    public void Dispose()
    {
        ITimer? timerToDispose;
        bool hadHold;
        lock (_sync)
        {
            if (_disposed) return;
            _disposed = true;
            _pollingActive = false;
            _desiredReaderActive = false;
            _bindings = [];
            _captureCommit = null;
            _capturePreview = null;
            _captureContinuous = false;
            _capturePreparing = false;
            hadHold = _activePttHold.HasValue || _activeHoldToMute.HasValue;
            _activePttHold = null;
            _activeHoldToMute = null;
            _repeatState = null;
            _pendingSubsets = null;
            timerToDispose = _timer;
            _timer = null;
        }

        timerToDispose?.Dispose();
        _reader.StateChanged -= OnReaderStateChanged;
        SyncReaderActivation();
        if (_ownsReader && _reader is IDisposable disposableReader)
        {
            disposableReader.Dispose();
        }

        if (hadHold)
        {
            NotifyHoldReleased();
        }
    }
}
