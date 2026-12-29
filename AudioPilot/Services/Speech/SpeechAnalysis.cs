using AudioPilot.Models;
using NAudio.CoreAudioApi;

namespace AudioPilot.Services.Speech;

internal readonly record struct SpeechPreviewReport(bool? App, bool? Microphone, bool WaitingForCapture = false,
    bool Unavailable = false, bool ShowSourceHints = false, MicrophoneReading? Input = null, bool SourceLimit = false,
    CalibrationStage? Stage = null, int Progress = 0);

[Flags]
internal enum SpeechNotice { None = 0, PermissionRequired = 1, Unavailable = 2, SourceLimit = 4 }

internal interface ISpeechLease : IDisposable
{
    bool Current { get; }
    bool? State { get; }
}

/// <summary>Session-only capability. Configuration, presets and the CLI cannot grant access.</summary>
internal static class SpeechAnalysis
{
    // Discovery normally runs once per second. Allow one missed interval, even
    // when an audio driver or a return fade blocks the observer.
    internal static readonly TimeSpan RecordingLifetime = TimeSpan.FromSeconds(2);
    private readonly record struct Grant(SpeechSource Source, string App, string Mic, bool RequireAppCapture);
    private static readonly Lock Sync = new();
    private static readonly HashSet<Grant> Grants = [];
    private static readonly Dictionary<SpeechInput, SpeechCapture> Workers = [];
    private static int _generation;
    private static int _routineNotices;
    internal static SpeechNotice RoutineNotices => (SpeechNotice)Volatile.Read(ref _routineNotices);

    internal static void SetRoutineNotices(SpeechNotice notices)
    {
        if (Interlocked.Exchange(ref _routineNotices, (int)notices) != (int)notices) StatusChanged?.Invoke();
    }
    internal static bool IsAvailable => SpeechDetector.IsAvailable;
    internal static event Action? Changed;
    internal static event Action? StatusChanged;
    internal static int Generation => Volatile.Read(ref _generation);
    internal static bool HasPermission { get { lock (Sync) return Grants.Count != 0; } }
    internal static bool IsAnalyzing => ActiveSourceKey != null;
    internal static string? ActiveSourceKey
    {
        get
        {
            lock (Sync)
            {
                bool mic = false, app = false;
                foreach (var worker in Workers.Values)
                {
                    if (!worker.Capturing) continue;
                    if (worker.Input.Pid == 0) mic = true;
                    else app = true;
                }
                return mic && app ? "Routine_SpeechBoth" : mic ? "Routine_SpeechMic" : app ? "Routine_SpeechApp" : null;
            }
        }
    }

    internal static void CaptureChanged() => StatusChanged?.Invoke();

    private static Grant? Identify(string? app, SpeechSettings settings)
    {
        if (!settings.IsValid || !IsAvailable) return null;
        string target = "";
        if (settings.Source != SpeechSource.Microphone &&
            (!OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348) ||
             !RoutineTriggerPathHelper.TryClassifyTriggerTarget(app, out target, out _))) return null;
        return new(settings.Source, target.ToUpperInvariant(), settings.MicrophoneId ?? "", settings.RequireAppCapture);
    }

    internal static bool CanAuthorize(string? appPath, SpeechSettings settings) => Identify(appPath, settings) != null;

    internal static SpeechNotice GetNotice(string? appPath, SpeechSettings settings)
    {
        if (Identify(appPath, settings) is not { } grant) return SpeechNotice.Unavailable;
        lock (Sync) return Grants.Contains(grant) ? SpeechNotice.None : SpeechNotice.PermissionRequired;
    }

    internal static bool IsAuthorized(string? appPath, SpeechSettings settings) =>
        GetNotice(appPath, settings) == SpeechNotice.None;

    internal static void Authorize(string? appPath, SpeechSettings settings)
    {
        if (Identify(appPath, settings) is not { } grant) return;
        lock (Sync) if (!Grants.Add(grant)) return;
        Changed?.Invoke();
        StatusChanged?.Invoke();
    }

    internal static void StopAll()
    {
        lock (Sync)
        {
            if (Grants.Count == 0 && Workers.Count == 0) return;
            Interlocked.Increment(ref _generation);
            Grants.Clear();
            foreach (var worker in Workers.Values) worker.Stop();
            Workers.Clear();
        }
        Changed?.Invoke();
        StatusChanged?.Invoke();
    }

    internal static Lease? Subscribe(string? appPath, SpeechSettings settings, int pid, long? started, Action? wake = null) =>
        Subscribe(appPath, settings, pid, started, wake, Generation, CancellationToken.None);

    internal static Lease? Subscribe(string? appPath, SpeechSettings settings, int pid, long? started, Action? wake,
        int generation, CancellationToken cancellation, bool meter = false) =>
        Subscribe(appPath, settings, pid, started, wake, generation, cancellation, out _, meter);

    internal static Lease? Subscribe(string? appPath, SpeechSettings settings, int pid, long? started, Action? wake,
        int generation, CancellationToken cancellation, out bool sourceLimit, bool meter = false, SpeechCalibration? calibration = null)
    {
        sourceLimit = false;
        if (Identify(appPath, settings) is not { } grant || pid < 0 ||
            (pid == 0 ? settings.Source == SpeechSource.Application : settings.Source == SpeechSource.Microphone || started == null)) return null;
        SpeechInput input = pid == 0 ? new("", 0, 0, grant.Mic) : new(grant.App, pid, started!.Value, "");
        Lease lease;
        bool created;
        lock (Sync)
        {
            if (generation != Generation || cancellation.IsCancellationRequested || !Grants.Contains(grant)) return null;
            created = !Workers.TryGetValue(input, out var worker);
            if (created)
            {
                // Bound CPU and capture buffers even with many matching helper processes.
                if (Workers.Count >= 8)
                {
                    sourceLimit = true;
                    return null;
                }
                Workers[input] = worker = new(input);
            }
            lease = new(worker!, settings, wake, Generation, meter && pid == 0, pid == 0 ? calibration : null);
            worker!.Add(lease.Gate);
            if (created) worker.Start();
        }
        if (cancellation.CanBeCanceled) lease.CancelWith(cancellation);
        if (created) StatusChanged?.Invoke();
        return lease;
    }

    internal sealed class Lease(SpeechCapture worker, SpeechSettings settings, Action? wake, int generation, bool meter,
        SpeechCalibration? calibration = null) : ISpeechLease
    {
        private int _disposed;
        private CancellationTokenRegistration _registration;
        // Preview enumeration can block inside Core Audio. End its leases at the deadline
        // even if the enumeration loop cannot reach its finally block yet.
        internal void CancelWith(CancellationToken token) =>
            _registration = token.UnsafeRegister(static lease => ((Lease)lease!).Release(), this);
        internal SpeechGate Gate { get; } = new(settings.ForSource(worker.Input.Pid == 0), wake)
        {
            Meter = meter ? new() : null,
            Calibration = calibration,
        };
        public bool Current => generation == Generation && Volatile.Read(ref _disposed) == 0;
        public bool? State => Current ? Gate.Read(Environment.TickCount64) : null;
        public void Dispose()
        {
            _registration.Unregister();
            Release();
        }

        private void Release()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            lock (Sync)
            {
                if (!worker.RemoveLast(Gate) || generation != Generation) return;
                Workers.Remove(worker.Input);
                worker.Stop();
            }
            StatusChanged?.Invoke();
        }
    }

    internal static IDisposable StartTest(string? appPath, SpeechSettings settings, Action<SpeechPreviewReport> report) =>
        StartTest(appPath, settings, report, null);

    internal static IDisposable StartTest(string? appPath, SpeechSettings settings, Action<SpeechPreviewReport> report,
        SpeechCalibration? calibration)
    {
        var cancellation = new CancellationTokenSource(TimeSpan.FromSeconds(15));
        int generation = Generation;
        var token = cancellation.Token;
        if ((calibration == null || settings.Source != SpeechSource.Application) && IsAuthorized(appPath, settings))
            _ = Task.Run(() => PreviewAsync(appPath, settings, report, generation, calibration, token));
        else report(new(null, null, Unavailable: true));
        return new Preview(cancellation);
    }

    private sealed class Preview(CancellationTokenSource source) : IDisposable
    {
        private int _disposed;
        public void Dispose()
        {
            if (Interlocked.Exchange(ref _disposed, 1) != 0) return;
            source.Cancel();
            source.Dispose();
        }
    }

    private static bool IsCapturing(string appPath)
    {
        using var enumerator = new MMDeviceEnumerator();
        using var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Capture, NAudio.CoreAudioApi.DeviceState.Active);
        foreach (int pid in Routines.RoutineRuntimeCoordinator.ActiveStreamPids(devices))
            if (SpeechInput.Resolve(appPath, pid) != null) return true;
        return false;
    }

    private static async Task PreviewAsync(string? appPath, SpeechSettings settings, Action<SpeechPreviewReport> report,
        int generation, SpeechCalibration? calibration, CancellationToken token)
    {
        Dictionary<int, Lease> leases = [];
        using var restriction = settings.RequireAppCapture ? CancellationTokenSource.CreateLinkedTokenSource(token) : null;
        CancellationToken leaseToken = restriction?.Token ?? token;
        bool sourceLimit = false;
        try
        {
            long refresh = 0;
            long proofExpires = long.MaxValue;
            long? started = null;
            while (!token.IsCancellationRequested && generation == Generation)
            {
                if (Environment.TickCount64 >= refresh)
                {
                    long scanStarted = Environment.TickCount64;
                    refresh = scanStarted + 1000;
                    sourceLimit = false;
                    if (settings.RequireAppCapture && !IsCapturing(appPath!))
                    {
                        foreach (var lease in leases.Values) lease.Dispose();
                        leases.Clear();
                        restriction?.CancelAfter(Timeout.Infinite);
                        proofExpires = long.MaxValue;
                        started = null;
                        if (!token.IsCancellationRequested && generation == Generation) report(new(null, null, true));
                        // Calibration needs over 13 of the 15 preview seconds. A late
                        // app start would cut the speaking prompt short. Only the
                        // live detection preview can wait for capture to resume.
                        if (calibration != null) return;
                        await Task.Delay(500, token).ConfigureAwait(false);
                        refresh = 0;
                        continue;
                    }
                    if (restriction != null)
                    {
                        // A late timer callback must not renew a proof that already expired during discovery.
                        long verified = Environment.TickCount64;
                        if (verified >= proofExpires) break;
                        proofExpires = scanStarted + (long)RecordingLifetime.TotalMilliseconds;
                        long remaining = proofExpires - verified;
                        if (remaining <= 0 || leaseToken.IsCancellationRequested) break;
                        restriction.CancelAfter((int)remaining);
                    }
                    if (settings.Source != SpeechSource.Application && !leases.ContainsKey(0) &&
                        Subscribe(appPath, settings, 0, null, null, generation, leaseToken, out sourceLimit, meter: true, calibration: calibration) is { } mic)
                        leases.Add(0, mic);
                    // Use the exact existing grant, including the input-use restriction, but never
                    // subscribe to playback just to check the conversation microphone.
                    if (calibration == null && settings.Source != SpeechSource.Microphone) RefreshPlayback();
                }
                if (leaseToken.IsCancellationRequested || Environment.TickCount64 >= proofExpires) break;
                bool? app = null;
                foreach (var (pid, lease) in leases)
                    if (pid != 0 && lease.State is { } open) { app = open; if (open) break; }
                // Let capture start before suggesting troubleshooting. Null means no
                // usable frames, while false means the source is available and quiet.
                long now = Environment.TickCount64;
                started ??= now;
                if (!token.IsCancellationRequested && generation == Generation)
                {
                    var (microphone, input) = leases.GetValueOrDefault(0) is { Current: true } active
                        ? active.Gate.ReadPreview(now) : default;
                    var reading = calibration?.Reading;
                    report(new(app, microphone, ShowSourceHints: now - started.Value >= 1500, Input: input,
                        SourceLimit: sourceLimit, Stage: reading?.Stage, Progress: reading?.Percent ?? 0));
                    if (reading?.Stage is CalibrationStage.Interrupted or CalibrationStage.Complete) return;
                }
                await Task.Delay(100, token).ConfigureAwait(false);
            }

            if (!token.IsCancellationRequested && generation == Generation) report(new(null, null, Unavailable: true));

            void RefreshPlayback()
            {
                using var enumerator = new MMDeviceEnumerator();
                using var devices = enumerator.EnumerateAudioEndPoints(DataFlow.Render, NAudio.CoreAudioApi.DeviceState.Active);
                var streams = Routines.RoutineRuntimeCoordinator.ActiveStreamPids(devices);
                foreach (int pid in leases.Keys)
                    if (pid != 0 && !streams.Contains(pid)) { leases[pid].Dispose(); leases.Remove(pid); }
                foreach (int pid in streams)
                {
                    if (leaseToken.IsCancellationRequested || generation != Generation) return;
                    if (leases.ContainsKey(pid) || SpeechInput.Resolve(appPath!, pid) is not { } started) continue;
                    if (Subscribe(appPath, settings, pid, started, null, generation, leaseToken, out bool full) is { } lease)
                        leases.Add(pid, lease);
                    sourceLimit |= full;
                }
            }
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested) { }
        catch (Exception)
        {
            if (!token.IsCancellationRequested && generation == Generation) report(new(null, null, Unavailable: true));
        }
        finally { foreach (var lease in leases.Values) lease.Dispose(); }
    }
}

/// <summary>Unlike launch automation, sample access must never expand to a different executable.</summary>
internal readonly record struct SpeechInput(string App, int Pid, long Started, string MicrophoneId)
{
    internal static long? Resolve(string app, int pid)
    {
        if (pid <= 0 || pid == Environment.ProcessId ||
            !RoutineTriggerPathHelper.TryClassifyTriggerTarget(app, out string target, out bool executable)) return null;
        var snapshot = new RoutineProcessSnapshotProvider().TryCapture(pid, executable
            ? RoutineProcessSnapshotCaptureOptions.None : RoutineProcessSnapshotCaptureOptions.IncludeAppUserModelId);
        return snapshot is { IdentityUnavailable: false } identity &&
            string.Equals(executable ? identity.ExecutablePath : identity.AppUserModelId, target, StringComparison.OrdinalIgnoreCase)
            ? identity.StartTimeUtcTicks : null;
    }
}
