using AudioPilot.Logging;
using AudioPilot.Models;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace AudioPilot.Services.Audio;

/// <summary>
/// Applies coalesced MIDI volume updates onto Windows Core Audio endpoints and application playback sessions
/// on the dedicated Core Audio COM thread while respecting volume caps, stereo balance, and mute ownership.
/// </summary>
internal sealed class CoreAudioMidiVolumeApplier(
    AudioDeviceService audio,
    Logger logger,
    Func<bool> isDeafened,
    Action<AudioMixerMode, string, float, bool>? onEndpointVolumeApplied = null,
    Func<int, string?>? resolveProcessName = null,
    Func<string, SpecificAppHotkeys?>? resolveGroup = null,
    Action<bool, float>? applyMixBalance = null) : IMidiVolumeTargetApplier, IMidiEndpointReader
{
    public MidiEndpointState? ReadEndpoint(bool playback) => ComThreadingHelper.RunOnCoreAudioThread<MidiEndpointState?>(() =>
    {
        using MMDevice? device = playback ? audio.TryGetDefaultPlaybackDevice() : audio.GetDefaultRecordingDevice();
        if (device == null || !EndpointVolumeOperations.TryGetEndpointVolumeState(logger, device, "midi-feedback", out float level, out bool muted))
            return null;
        return new MidiEndpointState(device.ID, level, muted);
    });

    private const long ProcessNameCacheTtlMs = 2000;
    private const int ProcessNameCacheMaxEntries = 128;

    private readonly Dictionary<int, (string NormalizedName, long ExpiresTick64)> _processNameCache = [];

    public void ApplyBatch(ReadOnlySpan<MidiVolumeWrite> writes, Action<MidiVolumeWrite, Exception>? onError = null)
    {
        if (writes.IsEmpty)
        {
            return;
        }

        MidiVolumeWrite[] batch = writes.ToArray();
        ComThreadingHelper.RunOnCoreAudioThread(() => ApplyBatchOnCoreAudioThread(batch, onError));
    }

    public void ApplyAbsoluteVolume(MidiVolumeTargetKind targetKind, string targetAppName, float percent) =>
        ApplyBatch([new MidiVolumeWrite(targetKind, targetAppName, IsRelative: false, Math.Clamp(percent, 0f, 100f), 0f, 100f)]);

    public void ApplyRelativeVolume(MidiVolumeTargetKind targetKind, string targetAppName, float deltaPercent, float minPercent, float maxPercent)
    {
        float min = Math.Clamp(Math.Min(minPercent, maxPercent), 0f, 100f);
        float max = Math.Clamp(Math.Max(minPercent, maxPercent), 0f, 100f);
        ApplyBatch([new MidiVolumeWrite(targetKind, targetAppName, IsRelative: true, deltaPercent, min, max)]);
    }

    private void ApplyBatchOnCoreAudioThread(MidiVolumeWrite[] batch, Action<MidiVolumeWrite, Exception>? onError)
    {
        List<SessionWriteOperation>? sessionWrites = null;
        ForegroundTargetMatcher? foregroundMatcher = null;
        bool foregroundEvaluated = false;
        long nowTick64 = 0;

        for (int i = 0; i < batch.Length; i++)
        {
            MidiVolumeWrite write = batch[i];
            try
            {
                float min = Math.Clamp(Math.Min(write.MinPercent, write.MaxPercent), 0f, 100f);
                float max = Math.Clamp(Math.Max(write.MinPercent, write.MaxPercent), 0f, 100f);
                float value = write.IsRelative ? write.ValuePercent : Math.Clamp(write.ValuePercent, 0f, 100f);

                switch (write.TargetKind)
                {
                    case MidiVolumeTargetKind.MainOutput:
                        if (write.IsRelative) ApplyEndpointRelative(playback: true, value, min, max);
                        else ApplyEndpointAbsolute(playback: true, value);
                        break;
                    case MidiVolumeTargetKind.MainInput:
                        if (write.IsRelative) ApplyEndpointRelative(playback: false, value, min, max);
                        else ApplyEndpointAbsolute(playback: false, value);
                        break;
                    case MidiVolumeTargetKind.ForegroundApp:
                        if (!foregroundEvaluated)
                        {
                            foregroundEvaluated = true;
                            foregroundMatcher = TryCreateForegroundMatcher();
                        }

                        if (foregroundMatcher != null)
                        {
                            sessionWrites ??= [with(batch.Length)];
                            sessionWrites.Add(new SessionWriteOperation(
                                ForegroundMatcher: foregroundMatcher,
                                NormalizedAppName: null,
                                IsRelative: write.IsRelative,
                                TargetScalar: value / 100f,
                                MinScalar: min / 100f,
                                MaxScalar: max / 100f));
                        }
                        break;
                    case MidiVolumeTargetKind.MixBalance:
                        applyMixBalance?.Invoke(write.IsRelative, BalanceValue(write.IsRelative, value));
                        break;
                    case MidiVolumeTargetKind.ApplicationGroup:
                        if (write.IsRelative && resolveGroup?.Invoke(write.TargetAppName)?.Members is { } members)
                        {
                            sessionWrites ??= [with(batch.Length)];
                            sessionWrites.Add(new SessionWriteOperation(null, null, true,
                                value / 100f, min / 100f, max / 100f, new SpecificAppTarget(members, DateTime.UtcNow.Ticks)));
                        }
                        break;
                    case MidiVolumeTargetKind.Application:
                        string normalizedTarget = MidiVolumeControlService.NormalizeAppName(write.TargetAppName);
                        if (normalizedTarget.Length > 0)
                        {
                            if (nowTick64 == 0)
                            {
                                nowTick64 = Environment.TickCount64;
                            }

                            sessionWrites ??= [with(batch.Length)];
                            bool verified = RoutineTriggerPathHelper.LooksLikeSupportedStartupTarget(normalizedTarget);
                            sessionWrites.Add(new SessionWriteOperation(
                                ForegroundMatcher: null,
                                NormalizedAppName: verified ? null : normalizedTarget,
                                IsRelative: write.IsRelative,
                                TargetScalar: value / 100f,
                                MinScalar: min / 100f,
                                MaxScalar: max / 100f,
                                Verified: verified ? new SpecificAppTarget(normalizedTarget, DateTime.UtcNow.Ticks) : null));
                        }
                        break;
                }
            }
            catch (Exception ex) when (onError != null)
            {
                onError(write, ex);
            }
        }

        if (sessionWrites is { Count: > 0 })
        {
            ApplyBatchToPlaybackSessions(sessionWrites, nowTick64 == 0 ? Environment.TickCount64 : nowTick64);
        }
    }

    private void ApplyEndpointAbsolute(bool playback, float percent)
    {
        using MMDevice? device = playback ? audio.TryGetDefaultPlaybackDevice() : audio.GetDefaultRecordingDevice();
        if (device == null)
        {
            return;
        }

        ApplyToEndpoint(device, playback, percent);
    }

    private void ApplyEndpointRelative(bool playback, float deltaPercent, float minPercent, float maxPercent)
    {
        using MMDevice? device = playback ? audio.TryGetDefaultPlaybackDevice() : audio.GetDefaultRecordingDevice();
        if (device == null)
        {
            return;
        }

        if (!EndpointVolumeOperations.TryGetEndpointVolumeState(logger, device, "midi-volume-read", out float currentPercent, out _))
        {
            return;
        }

        float nextPercent = Math.Clamp(currentPercent + deltaPercent, minPercent, maxPercent);
        ApplyToEndpoint(device, playback, nextPercent);
    }

    private void ApplyToEndpoint(MMDevice device, bool playback, float percent)
    {
        if (!AudioDeviceHelper.TryGetEndpointVolume(logger, device, out AudioEndpointVolume? endpoint, "midi-volume") || endpoint == null)
        {
            return;
        }

        bool deafen = isDeafened();
        decimal? cap = playback ? audio.GetOutputVolumeCap(device) : null;
        int? balance = playback ? audio.GetOutputStereoBalance(device) : null;
        uint? speakerMask = playback && balance is int sb && sb != 0
            ? AudioEndpointIdentity.TryGetPhysicalSpeakerMask(device)
            : null;

        // Never auto-mute at 0% or auto-unmute above 0%: moving a MIDI knob/fader must preserve manual mute,
        // Push-to-Talk/Hold-to-Mute ownership, and Deafen state consistently with the Mixer sliders.
        bool applied = EndpointVolumeOperations.TryApplyEndpointVolume(
            endpoint,
            percent,
            muteAtZero: false,
            unmuteAboveZero: false,
            out float appliedPercent,
            maxVolumePercent: cap,
            stereoBalancePercent: balance,
            physicalSpeakerMask: speakerMask);

        if (deafen && !endpoint.Mute)
        {
            endpoint.Mute = true;
        }

        if (applied)
        {
            onEndpointVolumeApplied?.Invoke(
                playback ? AudioMixerMode.Output : AudioMixerMode.Input,
                device.ID,
                appliedPercent,
                endpoint.Mute);
        }
    }

    private sealed class ForegroundTargetMatcher(ForegroundProcessTarget target)
    {
        private readonly Dictionary<int, bool> _processMatches = [];
        private readonly Dictionary<int, int> _parentIds = [];
        private readonly Dictionary<int, long?> _startTimes = [];

        public bool Matches(int pid)
        {
            if (!_processMatches.TryGetValue(pid, out bool matches))
            {
                matches = ForegroundAudioControlService.BelongsToTarget(pid, target, Parent, Started);
                _processMatches[pid] = matches;
            }

            return matches;
        }

        private int Parent(int pid)
        {
            if (!_parentIds.TryGetValue(pid, out int parent))
            {
                _parentIds[pid] = parent = AudioDeviceHelper.GetParentPid(pid);
            }

            return parent;
        }

        private long? Started(int pid)
        {
            if (!_startTimes.TryGetValue(pid, out long? started))
            {
                _startTimes[pid] = started = pid > 0 ? ProcessEnumerationHelper.TryGetStartTimeUtcTicks((uint)pid) : null;
            }

            return started;
        }
    }

    private readonly record struct SessionWriteOperation(
        ForegroundTargetMatcher? ForegroundMatcher,
        string? NormalizedAppName,
        bool IsRelative,
        float TargetScalar,
        float MinScalar,
        float MaxScalar,
        SpecificAppTarget? Verified = null);

    internal static float BalanceValue(bool relative, float percent) => relative ? percent : percent * 2f - 100f;

    private static ForegroundTargetMatcher? TryCreateForegroundMatcher()
    {
        ForegroundProcessTarget? captured = ForegroundAudioControlService.CaptureTarget();
        if (captured is not { } target)
        {
            return null;
        }

        if (!ForegroundAudioControlService.TryResolveTarget(ref target, out _, resolveName: false))
        {
            return null;
        }

        return new ForegroundTargetMatcher(target);
    }

    private void ApplyBatchToPlaybackSessions(List<SessionWriteOperation> writes, long nowTick64)
    {
        MMDeviceEnumerator? ownedEnumerator = null;
        try
        {
            MMDeviceEnumerator enumerator;
            if (ComThreadingHelper.TryGetWorkerDeviceEnumerator(out MMDeviceEnumerator? workerEnumerator) && workerEnumerator != null)
            {
                enumerator = workerEnumerator;
            }
            else
            {
                ownedEnumerator = new MMDeviceEnumerator();
                enumerator = ownedEnumerator;
            }

            using MMDeviceCollection devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, DeviceState.Active);

            int deviceCount = devices.Count;
            for (int d = 0; d < deviceCount; d++)
            {
                using MMDevice device = devices[d];
                try
                {
                    using AudioSessionManager? manager = device.AudioSessionManager;
                    using SessionCollection? sessions = manager?.Sessions;
                    if (sessions == null)
                    {
                        continue;
                    }

                    int count = sessions.Count;
                    for (int i = 0; i < count; i++)
                    {
                        using AudioSessionControl? session = TryGetSession(sessions, i);
                        if (session == null)
                        {
                            continue;
                        }

                        uint rawPid;
                        try
                        {
                            if (session.IsSystemSoundsSession || session.State == AudioSessionState.AudioSessionStateExpired)
                            {
                                continue;
                            }

                            rawPid = session.GetProcessID;
                        }
                        catch
                        {
                            continue;
                        }

                        if (rawPid == 0 || rawPid > int.MaxValue)
                        {
                            continue;
                        }

                        int pid = (int)rawPid;
                        string? cachedNormalizedName = null;
                        bool nameResolved = false;

                        for (int w = 0; w < writes.Count; w++)
                        {
                            SessionWriteOperation op = writes[w];
                            bool matches;
                            if (op.ForegroundMatcher != null)
                            {
                                matches = op.ForegroundMatcher.Matches(pid);
                            }
                            else if (op.Verified != null)
                            {
                                matches = op.Verified.Matches(pid);
                            }
                            else
                            {
                                if (!nameResolved)
                                {
                                    cachedNormalizedName = GetCachedNormalizedProcessName(pid, nowTick64);
                                    nameResolved = true;
                                }

                                matches = string.Equals(cachedNormalizedName, op.NormalizedAppName, StringComparison.OrdinalIgnoreCase);
                            }

                            if (!matches)
                            {
                                continue;
                            }

                            try
                            {
                                SimpleAudioVolume volume = session.SimpleAudioVolume;
                                float current = volume.Volume;
                                float next = ComputeNextSessionScalar(current, op.IsRelative, op.TargetScalar, op.MinScalar, op.MaxScalar);
                                if (ShouldWriteSessionScalar(current, next) && (op.Verified == null || op.Verified.IsCurrent(pid)))
                                {
                                    volume.Volume = next;
                                    string? processName = nameResolved
                                        ? cachedNormalizedName
                                        : GetCachedNormalizedProcessName(pid, nowTick64);
                                    if (!nameResolved)
                                    {
                                        cachedNormalizedName = processName;
                                        nameResolved = true;
                                    }

                                    string? displayName = !string.IsNullOrWhiteSpace(processName) ? processName : op.NormalizedAppName;
                                    string? cacheProcessName = !string.IsNullOrWhiteSpace(processName) ? processName : op.NormalizedAppName;
                                    audio.UpdateSessionVolumeCache(displayName, cacheProcessName, next * 100f, AudioMixerMode.Output, rawPid);
                                }
                            }
                            catch (Exception ex)
                            {
                                logger.Debug("MidiVolumeControl", () => $"midi-session-volume-failed | error={ex.GetType().Name}");
                            }
                        }
                    }
                }
                catch (Exception ex)
                {
                    logger.Debug("MidiVolumeControl", () => $"midi-session-enum-failed | error={ex.GetType().Name}");
                }
            }
        }
        catch (Exception ex)
        {
            ComThreadingHelper.ResetWorkerDeviceEnumeratorIfComFailure(ex);
            logger.Debug("MidiVolumeControl", () => $"midi-endpoint-enum-failed | error={ex.GetType().Name}");
        }
        finally
        {
            ownedEnumerator?.Dispose();
        }
    }

    internal static float ComputeNextSessionScalar(float current, bool isRelative, float targetScalar, float minScalar, float maxScalar) =>
        isRelative
            ? Math.Clamp(current + targetScalar, minScalar, maxScalar)
            : Math.Clamp(targetScalar, 0f, 1f);

    internal static bool ShouldWriteSessionScalar(float current, float next) =>
        Math.Abs(next - current) >= 0.001f || (next is 0f or 1f && next != current);

    internal string GetCachedNormalizedProcessName(int pid, long nowTick64)
    {
        if (_processNameCache.TryGetValue(pid, out (string NormalizedName, long ExpiresTick64) entry)
            && entry.ExpiresTick64 > nowTick64)
        {
            return entry.NormalizedName;
        }

        if (_processNameCache.Count >= ProcessNameCacheMaxEntries)
        {
            _processNameCache.Clear();
        }

        string? rawName = resolveProcessName != null
            ? resolveProcessName(pid)
            : AudioDeviceHelper.TryGetProcessName(pid, out string? name) ? name : null;
        string resolved = !string.IsNullOrWhiteSpace(rawName)
            ? MidiVolumeControlService.NormalizeAppName(rawName)
            : string.Empty;
        _processNameCache[pid] = (resolved, nowTick64 + ProcessNameCacheTtlMs);
        return resolved;
    }

    private static AudioSessionControl? TryGetSession(SessionCollection sessions, int index)
    {
        try
        {
            return sessions[index];
        }
        catch
        {
            return null;
        }
    }
}
