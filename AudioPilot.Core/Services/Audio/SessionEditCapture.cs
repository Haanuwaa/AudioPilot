using AudioPilot.Logging;
using NAudio.CoreAudioApi;

namespace AudioPilot.Services.Audio;

// Capture mixer and foreground shortcut writes. A failed optional read must never block the user's edit.
internal sealed class SessionEditCapture(Logger logger)
{
    private readonly List<VolumeEdit> _levels = [];
    private bool _complete = true;

    internal bool Write(AudioSessionControl session, float scalar)
    {
        float before = 0;
        if (_levels.Count >= 128) _complete = false;
        if (_complete)
        {
            try { before = session.SimpleAudioVolume.Volume; }
            catch (Exception) { _complete = false; }
        }
        if (!AudioDeviceHelper.TrySetSessionVolume(logger, session, scalar)) return false;
        if (_complete)
        {
            try
            {
                float applied = session.SimpleAudioVolume.Volume;
                if (Math.Abs(applied - scalar) > 0.0001f) _complete = false;
                else _levels.Add(new(session.GetProcessID, session.GetSessionInstanceIdentifier, before, applied));
            }
            catch (Exception) { _complete = false; }
        }
        return true;
    }

    internal void Commit(AudioChangeJournal history, AudioEditSource source = AudioEditSource.Mixer)
    {
        if (_complete && _levels.Count > 0) history.Record(new(AudioEditKind.Sessions, true, Levels: [.. _levels], Source: source));
    }
}
