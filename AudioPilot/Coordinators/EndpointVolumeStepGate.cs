using AudioPilot.Models;

namespace AudioPilot.Coordinators
{
    internal sealed class EndpointVolumeStepGate
    {
        private readonly Lock _playbackLock = new();
        private readonly Lock _recordingLock = new();

        internal T Execute<T>(AudioMixerMode mode, Func<T> operation)
        {
            ArgumentNullException.ThrowIfNull(operation);
            Lock targetLock = mode == AudioMixerMode.Input ? _recordingLock : _playbackLock;
            lock (targetLock)
            {
                return operation();
            }
        }
    }
}
