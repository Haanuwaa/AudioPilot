using AudioPilot.Logging;
using NAudio.CoreAudioApi;

namespace AudioPilot.Services.Audio;

// Extra reads are optional. If a driver cannot verify a write, discard the entire
// receipt without suppressing, repeating or rolling back the requested mute.
internal sealed class MuteEditCapture
{
    private readonly List<MuteEdit> _changes = [];
    private bool _complete = true;

    internal void WriteOutput(MMDevice device, AudioEndpointVolume volume, bool muted)
    {
        bool before = false;
        if (_complete)
        {
            try { before = volume.Mute; }
            catch (Exception) { _complete = false; }
        }
        volume.Mute = muted;
        if (!_complete || before == muted) return;
        try { Add(0, device.ID, muted, volume.Mute, volume.MasterVolumeLevelScalar); }
        catch (Exception) { _complete = false; }
    }

    internal bool WriteSession(Logger logger, AudioSessionControl session, bool muted)
    {
        bool before = false;
        if (_complete)
        {
            try { before = session.SimpleAudioVolume.Mute; }
            catch (Exception) { _complete = false; }
        }
        if (!AudioDeviceHelper.TrySetSessionMute(logger, session, muted))
        {
            _complete = false;
            return false;
        }
        if (_complete && before != muted)
        {
            try
            {
                var volume = session.SimpleAudioVolume;
                Add(session.GetProcessID, session.GetSessionInstanceIdentifier, muted, volume.Mute, volume.Volume);
            }
            catch (Exception) { _complete = false; }
        }
        return true;
    }

    internal void Add(uint pid, string instance, bool requested, bool actual, float level)
    {
        if (!_complete || requested != actual || _changes.Count >= 128) { _complete = false; return; }
        _changes.Add(new(pid, instance, actual, level));
    }

    internal void Discard() => _complete = false;

    internal void Commit(AudioChangeJournal journal, AudioEditKind kind, AudioEditSource source)
    {
        if (_complete && _changes.Count != 0) journal.Record(new(kind, true, Source: source, Mutes: [.. _changes]));
    }
}
