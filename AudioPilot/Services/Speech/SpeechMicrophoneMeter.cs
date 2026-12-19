namespace AudioPilot.Services.Speech;

internal readonly record struct MicrophoneReading(string? Name, int? Decibels, bool Quiet);

/// <summary>Preview-only peak accumulator. The owning speech gate serializes reads and writes.</summary>
internal sealed class SpeechMicrophoneMeter
{
    private string? _name;
    private float _peak;
    private int _quietFrames;
    private int _signalFrames;
    private bool _quiet;

    internal static float Peak(ReadOnlySpan<float> frame)
    {
        float peak = 0;
        foreach (float sample in frame) peak = Math.Max(peak, Math.Abs(sample));
        return peak;
    }

    internal void Reset()
    {
        _name = null;
        _peak = 0;
        _quietFrames = _signalFrames = 0;
        _quiet = false;
    }

    internal void Observe(string? name, float peak, bool detected)
    {
        _name = name;
        _peak = Math.Max(_peak, peak);
        // Require about two seconds below -40 dBFS, including at least 192 ms
        // above -65 dBFS. Silence alone and successful detections need no advice.
        if (detected || peak >= .01f)
        {
            _quietFrames = _signalFrames = 0;
            _quiet = false;
            return;
        }
        if (peak >= .00056234f) _signalFrames++;
        if (++_quietFrames >= 63)
        {
            _quiet = _signalFrames >= 6;
            _quietFrames = _signalFrames = 0;
        }
    }

    internal MicrophoneReading Take()
    {
        int? db = _peak > 0 ? (int)MathF.Round(20 * MathF.Log10(_peak)) : null;
        _peak = 0;
        return new(_name, db, _quiet);
    }
}
