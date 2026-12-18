using AudioPilot.Cli;
using AudioPilot.Coordinators;
using AudioPilot.Logging;
using AudioPilot.Models;
using NAudio.CoreAudioApi;

namespace AudioPilot.Services.Routines;

/// <summary>Read-only boundaries shared by execution requirements and readiness checks.</summary>
internal sealed record RoutineReadOperations(Func<bool, IReadOnlyList<CycleDevice>> GetActiveDevices)
{
    internal RoutineSimulationReads? Simulation { get; init; }
    internal Func<DateTimeOffset> UtcNow { get; init; } = static () => DateTimeOffset.UtcNow;
    internal Func<string, bool?>? IsApplicationRunning { get; init; }
    internal IRoutineProcessSnapshotProvider? ProcessSnapshots { get; init; }
    internal Func<IReadOnlyCollection<string>?>? GetConnectedNetworks { get; init; }
    internal Func<bool, CycleDevice?>? GetDefaultDevice { get; init; }
    internal Func<bool, bool, string?>? GetMuteBlockReason { get; init; }
    internal Func<CycleDevice?>? GetListenMonitorOutput { get; init; }

    internal static CycleDevice? GetConfiguredListenMonitorOutput(Settings? settings)
    {
        HotkeysListenSettings? listen = settings?.Hotkeys?.Listen;
        if (listen == null || (string.IsNullOrWhiteSpace(listen.MonitorOutputDeviceId)
            && string.IsNullOrWhiteSpace(listen.MonitorOutputDeviceName)
            && string.IsNullOrEmpty(listen.MonitorOutputDeviceStableId)))
        {
            return null;
        }

        return new CycleDevice
        {
            Id = listen.MonitorOutputDeviceId ?? string.Empty,
            Name = listen.MonitorOutputDeviceName ?? string.Empty,
            StableId = listen.MonitorOutputDeviceStableId,
        };
    }

    internal static RoutineReadOperations Create(AudioDeviceService audio, Logger logger, IRoutineProcessSnapshotProvider processSnapshots) =>
        Create(() => audio, logger, processSnapshots);

    internal static RoutineReadOperations Create(Func<AudioDeviceService> getAudio, Logger logger, IRoutineProcessSnapshotProvider processSnapshots) => new(
        playback => getAudio().ReadActiveDeviceInventory(playback))
    {
        ProcessSnapshots = processSnapshots,
        Simulation = RoutineSimulationReads.Create(getAudio, logger),
        IsApplicationRunning = target => RoutineApplicationRouting.GetApplicationPresence(target,
            processSnapshots.CaptureAll(CliRoutineExecutionPolicy.GetCaptureOptionsForTriggerTarget(target))),
        GetConnectedNetworks = () =>
        {
            using var monitor = new WinRtNetworkMonitor(logger);
            return monitor.TryGetConnectedNetworkNames(out var networks) ? networks : null;
        },
        GetDefaultDevice = playback => ComThreadingHelper.RunOnCoreAudioThread(() =>
        {
            AudioDeviceService audio = getAudio();
            using MMDevice? device = playback ? audio.TryGetPlaybackDeviceForRoutine(null) : audio.TryGetRecordingDeviceForRoutine(null);
            return device == null ? null : new CycleDevice { Id = device.ID, Name = device.FriendlyName };
        }),
    };
}
