using AudioPilot.Models;
using AudioPilot.Services.Routines;
using NAudio.CoreAudioApi;

namespace AudioPilot.Services.Audio;

internal readonly record struct ApplicationDevicePreference(bool Available, bool Mixed, string? DeviceId)
{
    internal bool AwaitingAudio { get; init; }
}
internal sealed record ApplicationRoutingInventory(ApplicationDevicePreference Preference, IReadOnlyList<CycleDevice> Devices, long ProcessStartedTicks)
{
    internal bool IsComplete => Devices is not AudioDeviceInventory { IsComplete: false };
}

internal readonly record struct ApplicationRoutingChange(ProcessAudioRoutingResult Result, ApplicationDevicePreference Preference, bool? MayHaveWritten = null, bool TargetUnavailable = false)
{
    internal bool OverridesRoutine => MayHaveWritten ?? Result != ProcessAudioRoutingResult.Failed;
}

internal sealed record ApplicationRoutingOperations(
    Func<uint, bool, long?, CancellationToken, Task<ApplicationRoutingInventory>> Read,
    Func<uint, bool, long, string?, CancellationToken, Task<ApplicationRoutingChange>> Change,
    Func<uint, bool, long?, CancellationToken, Task<ApplicationRoutingCheck>>? Check = null,
    Func<bool, CancellationToken, Task<DeviceRoutingSnapshot>>? ByDevice = null);

public partial class AudioDeviceService
{
    internal event Action<DataFlow>? ApplicationRoutingChanged;

    private void NotifyApplicationRoutingChanged(DataFlow flow)
    {
        try { ApplicationRoutingChanged?.Invoke(flow); }
        catch (Exception ex) { _logger.Warning("AudioDeviceService", $"routing-notification-failed | error={ex.GetType().Name}"); }
    }

    private static readonly Role[] ApplicationPreferenceRoles = [Role.Console, Role.Multimedia, Role.Communications];

    internal Task<RoutineMixSnapshot> ReadMixOutputsAsync(RoutineMixSnapshot mix, CancellationToken token) =>
        RunApplicationPreferenceWorkAsync(() => mix.WithOutputs(pid => ReadApplicationPreference(pid, true),
            () => ReadActiveDeviceInventory(true),
            static (pid, expected) => ProcessEnumerationHelper.TryGetRunningStartTimeUtcTicks(pid, out long actual, out _) && actual == expected,
            token), token);

    internal Task<ApplicationRoutingInventory> ReadApplicationRoutingAsync(uint processId, bool playback, long? expectedStartTicks,
        CancellationToken cancellationToken) => RunApplicationPreferenceWorkAsync(() =>
        {
            long started = ValidateApplicationProcess(processId, expectedStartTicks);
            var devices = ReadActiveDeviceInventory(playback);
            return new ApplicationRoutingInventory(ReadApplicationPreference(processId, playback), devices, started);
        }, cancellationToken);

    internal Task<ApplicationRoutingChange> ChangeApplicationRoutingAsync(uint processId, bool playback, long expectedStartTicks,
        string? deviceId, CancellationToken cancellationToken) =>
        ChangeApplicationRoutingAsync(processId, playback, expectedStartTicks, deviceId, null, cancellationToken);

    internal Task<ApplicationRoutingChange> ChangeApplicationRoutingAsync(uint processId, bool playback, long expectedStartTicks,
        string? deviceId, ApplicationRoutingCheck? reviewed, CancellationToken cancellationToken) => RunApplicationPreferenceWorkAsync(() =>
        {
            ValidateApplicationProcess(processId, expectedStartTicks);
            DataFlow flow = playback ? DataFlow.Render : DataFlow.Capture;
            if (deviceId != null)
            {
                using var target = playback ? TryGetPlaybackDeviceById(deviceId) : TryGetCaptureDeviceById(deviceId);
                if (target?.State != DeviceState.Active)
                    return new ApplicationRoutingChange(ProcessAudioRoutingResult.Failed, default, MayHaveWritten: false, TargetUnavailable: true);
                deviceId = target.ID;
            }
            ApplicationDevicePreference previous = default;
            if (playback)
            {
                try { previous = ReadApplicationPreference(processId, true); }
                catch (Exception ex) { _logger.Debug("AudioDeviceService", () => $"route-baseline-unavailable | error={ex.GetType().Name}"); }
            }
            if (reviewed != null)
            {
                if (!reviewed.CanChange || reviewed.Process.Id != processId || reviewed.Process.Started != expectedStartTicks ||
                    reviewed.Output != playback || !reviewed.Roles.SequenceEqual(ReadRoutingRoles(processId, playback)))
                    return new ApplicationRoutingChange(ProcessAudioRoutingResult.Failed, default, MayHaveWritten: false);
                ValidateApplicationProcess(processId, expectedStartTicks);
                cancellationToken.ThrowIfCancellationRequested();
            }
            var write = _processAudioRouter.WriteProcessPreference(processId, flow, ApplicationPreferenceRoles, deviceId);
            _logger.Info("AudioDeviceService", $"application-routing-change | flow={flow} result={write.Result}");
            if (write.MayHaveWritten)
            {
                _routineRoutes.Forget(processId, playback);
                _sessionService.InvalidateRecentMixerSnapshotState();
            }
            var change = new ApplicationRoutingChange(write.Result, ReadApplicationPreference(processId, playback), write.MayHaveWritten);
            if (write.MayHaveWritten && write.Result != ProcessAudioRoutingResult.Failed
                && previous is { Available: true, Mixed: false } && change.Preference is { Available: true, Mixed: false }
                && change.Preference.DeviceId == deviceId && previous.DeviceId != deviceId)
                RecentChanges.Record(new(AudioEditKind.Route, true, deviceId, ProcessId: processId, Started: expectedStartTicks, Previous: previous.DeviceId));
            if (write.MayHaveWritten) NotifyApplicationRoutingChanged(flow);
            return change;
        }, cancellationToken);

    internal ApplicationDevicePreference ReadApplicationPreference(uint processId, bool playback) =>
        _processAudioRouter.ReadProcessPreference(processId, playback ? DataFlow.Render : DataFlow.Capture, ApplicationPreferenceRoles);

    private static long ValidateApplicationProcess(uint processId, long? expectedStartTicks)
    {
        if (!ProcessEnumerationHelper.TryGetRunningStartTimeUtcTicks(processId, out long started, out bool accessDenied))
        {
            if (accessDenied)
                throw new System.ComponentModel.Win32Exception(5);
            throw new InvalidOperationException("The application has exited or restarted. Refresh the mixer and try again.");
        }
        if (expectedStartTicks.HasValue && expectedStartTicks.Value != started)
            throw new InvalidOperationException("The application has exited or restarted. Refresh the mixer and try again.");
        return started;
    }

    /// <summary>Keeps on-demand preference reads and writes within the audio service's shutdown ownership.</summary>
    private Task<T> RunApplicationPreferenceWorkAsync<T>(Func<T> operation, CancellationToken cancellationToken)
    {
        var completion = new TaskCompletionSource<T>(TaskCreationOptions.RunContinuationsAsynchronously);
        bool queued = TryRunBackgroundWork(async shutdownToken =>
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(shutdownToken, cancellationToken);
            try
            {
                T result = await ComThreadingHelper.RunOnCoreAudioThreadAsync(() =>
                {
                    ObjectDisposedException.ThrowIf(_disposed, this);
                    return operation();
                }, linked.Token).ConfigureAwait(false);
                completion.TrySetResult(result);
            }
            catch (OperationCanceledException ex) { completion.TrySetCanceled(ex.CancellationToken); }
            catch (Exception ex) { completion.TrySetException(ex); }
        }, nameof(RunApplicationPreferenceWorkAsync));
        if (!queued) completion.TrySetException(new ObjectDisposedException(nameof(AudioDeviceService)));
        return completion.Task;
    }
}
