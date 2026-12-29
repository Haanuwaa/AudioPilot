using AudioPilot.Coordinators;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Audio.Testing;
using AudioPilot.Services.Routines;

namespace AudioPilot.Services.Cli;

internal sealed class CliDraftConflictException(string message) : Exception(message);

internal delegate ValueTask<bool> TrackDeviceSwitchAsyncDelegate(
    Func<ValueTask<bool>> switchOperation,
    bool output,
    bool reverse,
    string source,
    string? targetName,
    bool showFailureOverlay);

internal delegate ValueTask<bool> CliSwitchOutputAsyncDelegate(
    bool muteInput,
    bool muteOutput,
    bool deafen,
    bool reverse);

internal sealed record CliHostCallbacks(
    Func<CancellationToken> GetShutdownToken,
    Func<bool> IsUnavailable,
    Action ShowWindow,
    Func<Task> RefreshDevicesAsync);

internal sealed record CliSettingsCallbacks(
    Func<Settings?> GetCachedSettings,
    Func<Settings, bool, StartupRegistrationOutcome> SaveSettingsWithStartupRegistration,
    Action<Settings, Settings> ValidateDraftConflicts,
    Action<Settings> PublishPersistedSettings,
    Func<long> ReadLanguageEditRevision,
    Func<long> ReadThemeEditRevision,
    Action<Settings, long> PublishLanguage,
    Action<Settings, long> PublishTheme,
    Func<Settings, SettingsDiagnosticsResult> BuildSettingsDiagnostics);

internal sealed record CliDeviceSwitchCallbacks(
    Func<IReadOnlyList<CycleDevice>> GetOutputCycle,
    Func<IReadOnlyList<CycleDevice>> GetInputCycle,
    Func<List<CycleDevice>> GetActiveOutputDevices,
    Func<List<CycleDevice>> GetActiveInputDevices,
    TrackDeviceSwitchAsyncDelegate TrackDeviceSwitchAsync,
    Func<AudioEndpointTestStopReason, Task> StopAudioEndpointTestAsync,
    Action<string> ScheduleOutputPostSwitchRefresh,
    CliSwitchOutputAsyncDelegate SwitchOutputAsync,
    Func<bool, ValueTask<bool>> SwitchInputAsync);

internal sealed record CliAudioControlCallbacks(
    Func<bool> GetPreserveAudioLevels,
    Func<string, bool> GetMuteState,
    Func<string, string, bool, CancellationToken, Task<bool>> ApplyCliMuteAsync,
    Func<bool> IsMicrophoneHoldControlling,
    Action<AudioMixerMode, string, float, bool> ProjectEndpointVolumeState,
    Func<uint, bool, Func<Task<ApplicationRoutingChange>>, CancellationToken, Task<ApplicationRoutingChange>> RunManualApplicationRoutingAsync,
    Func<CancellationToken, Task<PerAppAudioRoutingResetResult>> ResetPerAppAudioRoutingCoreAsync);

internal sealed record CliRoutineAndDiagnosticsCallbacks(
    Func<AudioRoutine, int, CancellationToken, Task<RoutineExecutionResult>> ExecuteRoutineForResolvedProcessAsync,
    Action<ExecutionHistoryEntry> RecordExecutionHistory,
    Func<bool, bool, string?> GetRoutineMuteBlockReason,
    Func<RuntimeHealthSnapshot> CaptureRuntimeHealth,
    Func<CancellationToken, Task<ProcessMonitorDiagnosticResult>> RunProcessMonitorDiagnosticAsync,
    Func<bool, int?, string?, bool, string> GetDiagnosticsHistoryOutput,
    Func<string, bool, bool, (bool Found, string Output)> GetDiagnosticsHistoryDetailOutput);

internal sealed record AppCliRuntimeCallbacks(
    CliHostCallbacks Host,
    CliSettingsCallbacks Settings,
    CliDeviceSwitchCallbacks Devices,
    CliAudioControlCallbacks Audio,
    CliRoutineAndDiagnosticsCallbacks RoutinesAndDiagnostics);

/// <summary>Executes GUI-backed CLI commands on behalf of <see cref="ViewModels.AppViewModel"/>.</summary>
internal sealed partial class AppCliRuntimeService(
    SettingsService settings,
    StartupService startup,
    AudioDeviceService audio,
    OverlayService overlay,
    Logger logger,
    RoutineRuntimeCoordinator routineRuntime,
    Func<AppAudioCommandCoordinator> getAudioCommandCoordinator,
    SemaphoreSlim settingsWriteSemaphore,
    AppCliRuntimeCallbacks callbacks)
{
    private readonly SettingsService _settings = settings;
    private readonly StartupService _startup = startup;
    private readonly AudioDeviceService _audio = audio;
    private readonly OverlayService _overlay = overlay;
    private readonly Logger _logger = logger;
    private readonly RoutineRuntimeCoordinator _routineRuntime = routineRuntime;
    private readonly Func<AppAudioCommandCoordinator> _getAudioCommandCoordinator = getAudioCommandCoordinator;
    private readonly SemaphoreSlim _settingsWriteSemaphore = settingsWriteSemaphore;
    private readonly AppCliRuntimeCallbacks _callbacks = callbacks;

    private CancellationToken ShutdownToken => _callbacks.Host.GetShutdownToken();
    private Settings? CurrentSettings => _callbacks.Settings.GetCachedSettings();
    private AppAudioCommandCoordinator AudioCommandCoordinator => _getAudioCommandCoordinator();
}
