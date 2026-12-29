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
    internal Func<RoutinePowerSource?>? GetPowerSource { get; init; }
    internal Func<RoutineStateReader>? CreateStateReader { get; init; }
    internal Func<string, bool?>? IsApplicationRunning { get; init; }
    internal IRoutineProcessSnapshotProvider? ProcessSnapshots { get; init; }
    internal Func<IReadOnlyCollection<string>?>? GetConnectedNetworks { get; init; }
    internal Func<bool, CycleDevice?>? GetCommunicationsDefaultDevice { get; init; }
    internal Func<bool, string, bool?>? GetDeviceMuted { get; init; }
    internal Func<Obs.ObsSnapshot>? ReadObs { get; init; }
    internal Func<string, bool?>? IsWebsitePlaying { get; init; }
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
        GetPowerSource = RoutineStateReader.GetPowerSource,
        CreateStateReader = () => new(getAudio, processSnapshots),
        Simulation = RoutineSimulationReads.Create(getAudio, logger),
        IsApplicationRunning = target => RoutineApplicationRouting.GetApplicationPresence(target,
            processSnapshots.CaptureAll(CliRoutineExecutionPolicy.GetCaptureOptionsForTriggerTarget(target))),
        GetConnectedNetworks = () =>
        {
            using var monitor = new WinRtNetworkMonitor(logger);
            return monitor.TryGetConnectedNetworkNames(out var networks) ? networks : null;
        },
        GetDefaultDevice = playback => ReadDefaultDevice(getAudio(), playback, false),
        GetCommunicationsDefaultDevice = playback => ReadDefaultDevice(getAudio(), playback, true),
        GetDeviceMuted = (playback, id) => ComThreadingHelper.RunOnCoreAudioThread<bool?>(() =>
        {
            var audio = getAudio();
            using var device = playback ? audio.TryGetPlaybackDeviceForRoutine(id) : audio.TryGetRecordingDeviceForRoutine(id);
            if (device == null || !string.Equals(device.ID, id, StringComparison.OrdinalIgnoreCase)) return null;
            using var level = device.AudioEndpointVolume;
            return level.Mute;
        }),
        ReadObs = static () => Obs.ObsIntegration.Current,
        IsWebsitePlaying = Browser.BrowserHub.ReadSiteActivity,
    };

    internal static CycleDevice? ReadDefaultDevice(AudioDeviceService audio, bool playback, bool communications) =>
        ComThreadingHelper.RunOnCoreAudioThread(() =>
        {
            using MMDevice? device = communications
                ? playback ? audio.TryGetDefaultPlaybackDevice(Role.Communications) : audio.GetDefaultRecordingDevice(Role.Communications)
                : playback ? audio.TryGetPlaybackDeviceForRoutine(null) : audio.TryGetRecordingDeviceForRoutine(null);
            return device == null ? null : new CycleDevice { Id = device.ID, Name = device.FriendlyName };
        });
}
