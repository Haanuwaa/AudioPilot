using AudioPilot.Logging;

namespace AudioPilot.Services.Hotkeys;

/// <summary>
/// Combines multiple <see cref="IGamepadInputReader"/> backends (default: Windows XInput + passive Raw Input HID for
/// Sony PlayStation DualShock 4 / DualSense / DualSense Edge and generic HID/DirectInput gamepads) behind a single
/// contiguous slot space.
/// </summary>
public sealed class CompositeGamepadInputReader : IGamepadInputReader, IDisposable
{
    private readonly IGamepadInputReader[] _readers;
    private readonly int[] _slotOffsets;
    private readonly int _totalSlots;
    private int _disposed;

    public event Action? StateChanged;

    public CompositeGamepadInputReader(params IGamepadInputReader[] readers)
    {
        ArgumentNullException.ThrowIfNull(readers);
        _readers = [.. readers.Where(static r => r != null)];
        _slotOffsets = new int[_readers.Length];
        int total = 0;
        for (int i = 0; i < _readers.Length; i++)
        {
            _slotOffsets[i] = total;
            total += Math.Max(0, _readers[i].SlotCount);
            _readers[i].StateChanged += OnChildStateChanged;
        }

        _totalSlots = total;
    }

    private void OnChildStateChanged()
    {
        if (Volatile.Read(ref _disposed) == 0)
        {
            StateChanged?.Invoke();
        }
    }

    public static CompositeGamepadInputReader CreateDefault(Logger? logger = null) =>
        new(new XInputGamepadReader(), new PlayStationRawInputGamepadReader(logger));

    public int SlotCount => _totalSlots;

    public bool TryReadButtons(int userIndex, out GamepadButtons buttons)
    {
        if (Volatile.Read(ref _disposed) != 0 || userIndex < 0 || userIndex >= _totalSlots)
        {
            buttons = GamepadButtons.None;
            return false;
        }

        for (int i = 0; i < _readers.Length; i++)
        {
            int localIndex = userIndex - _slotOffsets[i];
            int count = _readers[i].SlotCount;
            if (localIndex >= 0 && localIndex < count)
            {
                return _readers[i].TryReadButtons(localIndex, out buttons);
            }
        }

        buttons = GamepadButtons.None;
        return false;
    }

    public void SetActive(bool active)
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        for (int i = 0; i < _readers.Length; i++)
        {
            _readers[i].SetActive(active);
        }
    }

    public void ClearPressedState()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return;
        }

        for (int i = 0; i < _readers.Length; i++)
        {
            _readers[i].ClearPressedState();
        }
    }

    public IReadOnlyList<string> DescribeConnectedControllers()
    {
        if (Volatile.Read(ref _disposed) != 0)
        {
            return [];
        }

        List<string>? connected = null;
        for (int i = 0; i < _readers.Length; i++)
        {
            IReadOnlyList<string> descriptions = _readers[i].DescribeConnectedControllers();
            for (int j = 0; j < descriptions.Count; j++)
            {
                connected ??= [];
                connected.Add(descriptions[j]);
            }
        }

        return connected ?? (IReadOnlyList<string>)[];
    }

    public void Dispose()
    {
        if (Interlocked.Exchange(ref _disposed, 1) != 0)
        {
            return;
        }

        for (int i = 0; i < _readers.Length; i++)
        {
            _readers[i].StateChanged -= OnChildStateChanged;
            if (_readers[i] is IDisposable disposable)
            {
                disposable.Dispose();
            }
        }
    }
}
