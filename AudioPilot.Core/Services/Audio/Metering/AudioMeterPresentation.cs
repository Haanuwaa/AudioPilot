namespace AudioPilot.Services.Audio.Metering;

internal static class AudioMeterPresentation
{
    internal static readonly TimeSpan RefreshInterval = TimeSpan.FromMilliseconds(16);
    internal const double FloorDb = -60;
    // Shared ballistics for every segmented meter, so peak markers read the same everywhere.
    internal const double PeakHoldSeconds = 0.35;
    internal const double PeakDecayDbPerSecond = 55;
    internal const double LevelReleaseDbPerSecond = 48;

    internal static double ToDb(double linear) => linear <= 0 || !double.IsFinite(linear)
        ? FloorDb : Math.Clamp(20 * Math.Log10(linear), FloorDb, 0);
    internal static double DbToPercent(double db) => Math.Clamp((db - FloorDb) / -FloorDb * 100, 0, 100);
    internal static double ToPercent(double linear) => DbToPercent(ToDb(linear));
}

// A short peak marker remains readable without slowing the live level. Decay is
// elapsed-time based, so delayed/repeated UI ticks do not change its speed.
internal sealed class AudioPeakEnvelope
{
    private readonly long _holdTicks;
    private readonly double _decayPerTick;
    private double _heldDb = AudioMeterPresentation.FloorDb;
    private long _holdUntil, _lastUpdate;
    private bool _initialized;

    internal AudioPeakEnvelope(long timestampFrequency, double holdSeconds = AudioMeterPresentation.PeakHoldSeconds,
        double decayDbPerSecond = AudioMeterPresentation.PeakDecayDbPerSecond)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timestampFrequency);
        ArgumentOutOfRangeException.ThrowIfNegative(holdSeconds);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(decayDbPerSecond);
        _holdTicks = (long)Math.Round(timestampFrequency * holdSeconds);
        _decayPerTick = decayDbPerSecond / timestampFrequency;
    }

    internal double Update(double db, long now)
    {
        if (!_initialized || db >= _heldDb)
        {
            _heldDb = db;
            _holdUntil = now + _holdTicks;
            _initialized = true;
        }
        else if (now > _holdUntil)
        {
            long elapsed = Math.Max(0, now - Math.Max(_holdUntil, _lastUpdate));
            _heldDb = Math.Max(db, _heldDb - elapsed * _decayPerTick);
        }
        _lastUpdate = now;
        return _heldDb;
    }

    internal double Peek(long now)
    {
        if (!_initialized) return AudioMeterPresentation.FloorDb;
        if (now <= _holdUntil) return _heldDb;
        long elapsed = Math.Max(0, now - Math.Max(_holdUntil, _lastUpdate));
        return Math.Max(AudioMeterPresentation.FloorDb, _heldDb - elapsed * _decayPerTick);
    }

    internal void Reset()
    {
        _initialized = false;
        _heldDb = AudioMeterPresentation.FloorDb;
    }
}

// Instant-attack, elapsed-time release envelope for live meter bars so transients
// appear immediately while silence gaps fall smoothly without frame-rate jitter.
internal sealed class AudioLevelEnvelope
{
    private readonly double _releasePerTick;
    private double _levelDb = AudioMeterPresentation.FloorDb;
    private long _lastUpdate;
    private bool _initialized;

    internal AudioLevelEnvelope(long timestampFrequency, double releaseDbPerSecond = AudioMeterPresentation.LevelReleaseDbPerSecond)
    {
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(timestampFrequency);
        ArgumentOutOfRangeException.ThrowIfNegativeOrZero(releaseDbPerSecond);
        _releasePerTick = releaseDbPerSecond / timestampFrequency;
    }

    internal double Update(double db, long now)
    {
        if (!_initialized || db >= _levelDb)
        {
            _levelDb = db;
            _initialized = true;
        }
        else
        {
            long elapsed = Math.Max(0, now - _lastUpdate);
            _levelDb = Math.Max(db, _levelDb - elapsed * _releasePerTick);
        }
        _lastUpdate = now;
        return _levelDb;
    }

    internal void Reset()
    {
        _initialized = false;
        _levelDb = AudioMeterPresentation.FloorDb;
    }
}
