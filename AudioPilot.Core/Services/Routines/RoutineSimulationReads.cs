using AudioPilot.Logging;
using AudioPilot.Models;
using NAudio.CoreAudioApi;

namespace AudioPilot.Services.Routines;

internal readonly record struct RoutineEndpointLevel(decimal Volume, bool Muted, decimal? Cap = null);
internal readonly record struct RoutineSessionLevel(uint ProcessId, string Key, decimal? Volume, bool? Muted);

/// <summary>Only these snapshot queries are available to the routine simulator.</summary>
internal sealed record RoutineSimulationReads
{
    internal Func<bool, Role, CycleDevice?>? GetRole { get; init; }
    internal Func<bool, string, RoutineEndpointLevel?>? GetLevel { get; init; }
    internal Func<uint, bool, ApplicationDevicePreference>? GetRoute { get; init; }
    internal Func<string, InputListenPropertiesSnapshot>? GetMonitoring { get; init; }
    internal Func<HashSet<uint>, string?, IReadOnlyList<RoutineSessionLevel>>? GetSessions { get; init; }

    internal static RoutineSimulationReads Create(Func<AudioDeviceService> getAudio, Logger logger) => new()
    {
        GetRole = (playback, role) => ComThreadingHelper.RunOnCoreAudioThread(() =>
        {
            var audio = getAudio();
            using var device = playback ? audio.GetDefaultPlaybackDevice(role) : audio.GetDefaultRecordingDevice(role);
            return device == null ? null : new CycleDevice { Id = device.ID, Name = device.FriendlyName };
        }),
        GetLevel = (playback, id) => ComThreadingHelper.RunOnCoreAudioThread<RoutineEndpointLevel?>(() =>
        {
            var audio = getAudio();
            using var device = playback ? audio.TryGetPlaybackDeviceForRoutine(id) : audio.TryGetRecordingDeviceForRoutine(id);
            if (device == null) return null;
            using var level = device.AudioEndpointVolume;
            return new RoutineEndpointLevel((decimal)level.MasterVolumeLevelScalar * 100m, level.Mute,
                playback ? audio.GetOutputVolumeCap(device) : null);
        }),
        GetRoute = (pid, playback) => ComThreadingHelper.RunOnCoreAudioThread(() => getAudio().ReadApplicationPreference(pid, playback)),
        GetMonitoring = id => ComThreadingHelper.RunOnCoreAudioThread(() => getAudio().ReadInputListenSnapshot(id)),
        GetSessions = (pids, output) => RoutineAppSessionAudioService.ReadLevels(getAudio(), pids, logger, output),
    };
}
