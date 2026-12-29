namespace AudioPilot.Logging;

internal sealed record LiveLogRow(long Sequence, DateTime Timestamp, LogLevel Level, string Source, string Message)
{
    internal int Size => Source.Length + Message.Length;
    public string Time => Timestamp.ToString("HH:mm:ss.fff");
    public string DisplayText => $"{Time} [{Level}] [{Source}] {Message}";
}

/// <summary>Bounded diagnostic view of policy-approved entries. No file reader or UI callbacks.</summary>
internal sealed class LiveLogSession : IDisposable
{
    internal const int Capacity = 1000;
    internal const int CharacterBudget = 256 * 1024;
    private readonly Logger _logger;
    private readonly Lock _sync = new();
    private readonly Queue<LiveLogRow> _rows = [];
    private Logger.PolicyStamp _policy;
    private long _sequence;
    private long _lastReset;
    private int _startGeneration;
    private int _characters;
    private volatile string? _lastCleanSource;
    private bool _disposed;

    internal LiveLogSession(Logger logger)
    {
        _logger = logger;
        lock (_sync)
        {
            logger.LiveEntry += OnEntry;
            _startGeneration = logger.AdvanceLiveGeneration();
            _policy = logger.CapturePolicy();
        }
    }

    private void OnEntry(Logger.LogEntry entry)
    {
        // Sanitize before retaining anything, even when the file permits raw values. Do not
        // truncate a raw field mid-frame or keep exception stacks in the interactive view.
        try
        {
            if (PredatesView(entry) || !_logger.CapturePolicy().AllowsEntry(entry)) return;
            // A burst usually comes from one component. Only reuse text already safe to display.
            string source = _lastCleanSource == entry.Category ? entry.Category : Clean(entry.Category);
            string message = entry.Message.Length > 4096 ? LogPrivacy.RedactedLabel(entry.Message) : Clean(entry.Message);
            lock (_sync)
            {
                CheckPolicy();
                if (_disposed || PredatesView(entry) || !_policy.AllowsEntry(entry)) return;
                var row = new LiveLogRow(++_sequence, entry.Timestamp, entry.Level, source, message);
                _rows.Enqueue(row);
                _lastCleanSource = source;
                _characters += row.Size;
                while (_rows.Count > Capacity || _characters > CharacterBudget)
                    _characters -= _rows.Dequeue().Size;
            }
        }
        catch (Exception)
        {
            // A failed redaction must neither expose the original text nor interrupt the log writer.
        }
    }

    // Other viewers can open or clear independently. Compare the distance across counter wrap.
    private bool PredatesView(Logger.LogEntry entry) =>
        unchecked(entry.Policy.LiveGeneration - Volatile.Read(ref _startGeneration)) < 0;

    private static string Clean(string value) =>
        LogContentRedactor.Sanitize(value).Replace('\r', ' ').Replace('\n', ' ');

    private void CheckPolicy()
    {
        var current = _logger.CapturePolicy();
        if (current.Level == _policy.Level && current.PrivacyVersion == _policy.PrivacyVersion) return;
        _policy = current;
        Reset();
    }

    private void Reset()
    {
        _rows.Clear();
        _lastCleanSource = null;
        _characters = 0;
        _lastReset = ++_sequence;
    }

    internal void Clear()
    {
        lock (_sync)
        {
            if (_disposed) return;
            Volatile.Write(ref _startGeneration, _logger.AdvanceLiveGeneration());
            Reset();
        }
    }

    // A paused viewer still checks the policy so turning logging off clears its frozen snapshot.
    internal LiveLogRow[]? ReadChanges(ref long cursor, bool paused, out LogLevel minimum)
    {
        lock (_sync)
        {
            CheckPolicy();
            minimum = _policy.Level.Minimum;
            if (cursor == _sequence) return null;
            if (paused && _rows.Count > 0 && cursor >= _lastReset) return null;
            if (paused)
            {
                cursor = _lastReset;
                return [];
            }
            cursor = _sequence;
            return [.. _rows];
        }
    }

    internal bool IsCurrent(long cursor)
    {
        lock (_sync)
        {
            CheckPolicy();
            return !_disposed && cursor >= _lastReset && _policy.Level.Minimum != LogLevel.None;
        }
    }

    public void Dispose()
    {
        _logger.LiveEntry -= OnEntry;
        lock (_sync)
        {
            _disposed = true;
            Reset();
        }
    }
}
