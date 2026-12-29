using System.Collections.Immutable;
using System.Diagnostics;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using AudioPilot.Models;
using AudioPilot.Platform;
using AudioPilot.Services.Audio.Metering;
using NAudio.CoreAudioApi;

namespace AudioPilot.Benchmarks;

// Explicitly opt-in hardware probe. No playback, capture stream, setter, routing,
// default-device change, microphone ownership, or user configuration is involved.
internal static class MeteringProbe
{
    internal static int Run(string outputDirectory, int seconds)
    {
        Directory.CreateDirectory(outputDirectory);
        var (Complete, Values) = ComThreadingHelper.RunOnCoreAudioThread(ReadControls);
        var native = new List<object>();
        foreach (int frequency in new[] { 10, 20, 30, 60 })
            native.Add(Measure(() => new CoreAudioMeterBackend(), frequency, seconds));
        // A read-only comparison for the additional control getters. Compare costs
        // only when source inventories match the normal 60 Hz case.
        object peakOnly = Measure(() => new CoreAudioMeterBackend(includeOutputSessionControls: false), 60, seconds);

        var synthetic = new List<object>();
        foreach (int count in new[] { 8, 64, 256 })
            synthetic.Add(Measure(() => new SyntheticBackend(count), 20, seconds));

        using var sampler = new AudioMeterSampler();
        // Warm native/runtime/JIT caches before the repeated-open resource comparison.
        OpenAndClose(sampler);
        using var process = Process.GetCurrentProcess();
        var before = ReadResources(process, collect: true);
        var reopen = Stopwatch.StartNew();
        for (int index = 0; index < 20; index++) OpenAndClose(sampler);
        reopen.Stop();
        var immediate = ReadResources(process, collect: false);
        Stop(sampler);
        var stopped = ReadResources(process, collect: true);
        // Preserve the dual-mode stress case above. Quick Mixer itself opens one tab at a time.
        var outputTab = MeasureTabReopens(AudioMixerMode.Output);
        var inputTab = MeasureTabReopens(AudioMixerMode.Input);
        var after = ComThreadingHelper.RunOnCoreAudioThread(ReadControls);
        bool controlsUnchanged = Complete && after.Complete && Values.SequenceEqual(after.Values);
        var report = new
        {
            CapturedUtc = DateTimeOffset.UtcNow,
            Architecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
            SecondsPerCase = seconds,
            Native = native,
            PeakOnly60Hz = peakOnly,
            Synthetic = synthetic,
            Reopen = new
            {
                Cycles = 20, ElapsedMs = reopen.Elapsed.TotalMilliseconds,
                HandlesBefore = before.Handles, HandlesAfter = immediate.Handles,
                PrivateBytesBefore = before.PrivateBytes, PrivateBytesAfter = immediate.PrivateBytes,
                ManagedBytesBefore = before.ManagedBytes, ManagedBytesAfter = immediate.ManagedBytes,
                GcCommittedBytesBefore = before.GcCommittedBytes, GcCommittedBytesAfter = immediate.GcCommittedBytes,
                AfterStopAndCollection = stopped
            },
            TabReopen = new { Output = outputTab, Input = inputTab },
            Controls = new { BeforeComplete = Complete, AfterComplete = after.Complete, ObservedUnchanged = controlsUnchanged },
            Notes = "Read-only peak API; source maxima are raw peaks, while Output UI also applies session volume/mute. Endpoint peaks precede endpoint attenuation. Software meters may report zero in exclusive mode. Per-app Input support requires an existing capture session. Source identifiers are hashed; no names, PIDs, PCM or paths are exported. " +
                "CPU includes polling and excludes shutdown. Median and p95 cover observed reads after the first. Steady allocations exclude discovery, failed, incomplete and truncated reads. " +
                "Reopen collects before timing and again after worker shutdown. After is immediate and may include garbage. Private bytes include spare capacity. GC commit reflects the most recent collection."
        };
        string path = Path.Combine(outputDirectory, "metering.json");
        File.WriteAllText(path, JsonSerializer.Serialize(report, IpcBenchmarkSession.ReportJson));
        Console.WriteLine($"Read-only metering report: {Path.GetFullPath(path)}");
        Console.WriteLine($"Endpoint volumes, mute and Windows defaults observed unchanged: {controlsUnchanged}");
        return controlsUnchanged ? 0 : 1;
    }

    private static object Measure(Func<IAudioMeterBackend> factory, int frequency, int seconds)
    {
        using var sampler = new AudioMeterSampler(factory, interval: TimeSpan.FromSeconds(1d / frequency));
        using var process = Process.GetCurrentProcess();
        var durations = new List<double>();
        var allocations = new List<long>();
        var steadyAllocations = new List<double>();
        var sources = new Dictionary<AudioMeterSource, SourceStats>();
        long lastTimestamp = -1;
        int failed = 0, incomplete = 0, truncated = 0;
        TimeSpan cpuBefore = process.TotalProcessorTime;
        var elapsed = Stopwatch.StartNew();
        using var output = sampler.AcquireVisibility(AudioMixerMode.Output);
        using var input = sampler.AcquireVisibility(AudioMixerMode.Input);
        while (elapsed.Elapsed < TimeSpan.FromSeconds(seconds))
        {
            if (sampler.Completion.IsCompleted) sampler.Completion.GetAwaiter().GetResult();
            if (sampler.TryGetLatest(AudioMixerMode.Output, out AudioMeterSnapshot? snapshot) && snapshot!.SampleStarted != lastTimestamp)
            {
                lastTimestamp = snapshot.SampleStarted;
                durations.Add(snapshot.ReadDuration.TotalMilliseconds);
                allocations.Add(snapshot.AllocatedBytes);
                if (!snapshot.IncludesDiscovery && snapshot.ErrorCode == null &&
                    snapshot.Batch.CompleteModes == AudioMeterModes.Both && !snapshot.Batch.Truncated)
                    steadyAllocations.Add(snapshot.AllocatedBytes);
                if (snapshot.ErrorCode.HasValue) failed++;
                if (snapshot.Batch.CompleteModes != AudioMeterModes.Both) incomplete++;
                if (snapshot.Batch.Truncated) truncated++;
                foreach (AudioMeterReading reading in snapshot.Batch.Readings)
                {
                    if (!sources.TryGetValue(reading.Source, out SourceStats? stats)) sources.Add(reading.Source, stats = new());
                    if (reading.Status == AudioMeterStatus.Available) { stats.Available++; stats.Maximum = Math.Max(stats.Maximum, reading.Peak!.Value); }
                    else if (reading.Status == AudioMeterStatus.Unsupported) stats.Unsupported++;
                    else stats.Unavailable++;
                }
            }
            Thread.Sleep(2);
        }
        elapsed.Stop();
        TimeSpan cpu = process.TotalProcessorTime - cpuBefore;
        Stop(sampler);
        if (durations.Count == 0) throw new InvalidOperationException("The metering worker produced no current snapshots.");
        double cold = durations[0];
        double[] subsequent = [.. durations.Skip(1).Order()];
        if (subsequent.Length == 0) throw new InvalidOperationException("The metering probe produced no subsequent samples.");
        double median = BenchmarkStatistics.Percentile(subsequent, .5);
        double p95 = BenchmarkStatistics.Percentile(subsequent, .95);
        Console.WriteLine($"{frequency} Hz: {durations.Count} frames; median {median:F3} ms, p95 {p95:F3} ms; {sources.Count} sources");
        return new
        {
            Frequency = frequency,
            Samples = durations.Count,
            FirstReadMs = cold,
            MedianReadMs = median,
            P95ReadMs = p95,
            MaximumReadMs = durations.Max(),
            MeanWorkerReadAllocatedBytes = allocations.Average(),
            SteadySamples = steadyAllocations.Count,
            MedianSteadyWorkerReadAllocatedBytes = steadyAllocations.Count == 0 ? (double?)null : BenchmarkStatistics.Percentile([.. steadyAllocations.Order()], .5),
            CpuPercentOfOneCore = cpu.TotalSeconds / elapsed.Elapsed.TotalSeconds * 100,
            FailedFrames = failed,
            IncompleteFrames = incomplete,
            TruncatedFrames = truncated,
            Sources = sources.Select(pair => new
            {
                Mode = pair.Key.Mode.ToString(),
                Kind = pair.Key.IsEndpoint ? "Endpoint" : "Session",
                Id = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes($"{pair.Key.Mode}\0{pair.Key.EndpointId}\0{pair.Key.SessionInstanceId}")))[..12],
                pair.Value.Available,
                pair.Value.Unsupported,
                pair.Value.Unavailable,
                pair.Value.Maximum
            }).ToArray()
        };
    }

    private readonly record struct Resources(int Handles, long PrivateBytes, long ManagedBytes, long GcCommittedBytes);

    private static Resources ReadResources(Process process, bool collect)
    {
        if (collect)
        {
            GC.Collect();
            GC.WaitForPendingFinalizers();
            GC.Collect();
        }
        process.Refresh();
        return new(process.HandleCount, process.PrivateMemorySize64, GC.GetTotalMemory(false), GC.GetGCMemoryInfo().TotalCommittedBytes);
    }

    private static object MeasureTabReopens(AudioMixerMode mode)
    {
        const int cycles = 20;
        using var sampler = new AudioMeterSampler();
        var expected = mode == AudioMixerMode.Output ? AudioMeterModes.Output : AudioMeterModes.Input;
        var durations = new List<double>(cycles);
        var allocations = new List<double>(cycles);
        HashSet<AudioMeterSource>? sources = null;
        int missed = 0, incomplete = 0, changed = 0;
        for (int i = 0; i <= cycles; i++)
        {
            AudioMeterSnapshot? snapshot = null;
            using (sampler.AcquireVisibility(mode))
            {
                WaitUntil(() => sampler.TryGetLatest(mode, out snapshot));
            }
            WaitUntil(() => sampler.IsIdle);
            if (i == 0) continue; // Warm up the worker before sampling reopens.
            // Polling can miss the discovery frame. Never substitute a cheaper steady read.
            if (!snapshot!.IncludesDiscovery) { missed++; continue; }
            var batch = snapshot.Batch;
            if (snapshot.ErrorCode != null || batch.CompleteModes != expected || batch.Truncated || batch.NeedsRediscovery)
            {
                incomplete++;
                continue;
            }
            sources ??= [.. batch.Readings.Select(r => r.Source)];
            if (!sources.SetEquals(batch.Readings.Select(r => r.Source))) changed++;
            durations.Add(snapshot.ReadDuration.TotalMilliseconds);
            allocations.Add(snapshot.AllocatedBytes);
        }
        Stop(sampler);
        return new
        {
            Cycles = cycles,
            DiscoverySamples = durations.Count,
            MissedDiscoveryFrames = missed,
            IncompleteDiscoveries = incomplete,
            InitialSourceCount = sources?.Count,
            ChangedInventories = changed,
            MedianDiscoveryReadMs = durations.Count == 0 ? (double?)null : BenchmarkStatistics.Percentile([.. durations.Order()], .5),
            MedianDiscoveryWorkerReadAllocatedBytes = allocations.Count == 0 ? (double?)null : BenchmarkStatistics.Percentile([.. allocations.Order()], .5)
        };
    }

    private static void OpenAndClose(AudioMeterSampler sampler)
    {
        using (sampler.AcquireVisibility(AudioMixerMode.Output))
        using (sampler.AcquireVisibility(AudioMixerMode.Input))
        {
            WaitUntil(() => sampler.TryGetLatest(AudioMixerMode.Input, out _));
        }
        WaitUntil(() => sampler.IsIdle);
    }

    private static void WaitUntil(Func<bool> completed)
    {
        var wait = Stopwatch.StartNew();
        while (!completed())
        {
            if (wait.Elapsed > TimeSpan.FromSeconds(10)) throw new TimeoutException("Metering probe did not settle.");
            Thread.Sleep(1);
        }
    }

    private static void Stop(AudioMeterSampler sampler)
    {
        using var deadline = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        sampler.StopAsync(deadline.Token).GetAwaiter().GetResult();
    }

    private static (bool Complete, string[] Values) ReadControls()
    {
        using var enumerator = new MMDeviceEnumerator();
        var values = new List<string>();
        bool complete = true;
        foreach (DataFlow flow in new[] { DataFlow.Render, DataFlow.Capture })
        {
            using var devices = enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active);
            for (int index = 0; index < devices.Count; index++)
            {
                try
                {
                    using var device = devices[index];
                    values.Add(FormattableString.Invariant($"{device.ID}:{device.AudioEndpointVolume.MasterVolumeLevelScalar:R}:{device.AudioEndpointVolume.Mute}"));
                }
                catch { complete = false; }
            }
            foreach (Role role in new[] { Role.Console, Role.Multimedia, Role.Communications })
            {
                if (!enumerator.HasDefaultAudioEndpoint(flow, role)) { values.Add($"{flow}:{role}:none"); continue; }
                using var device = enumerator.GetDefaultAudioEndpoint(flow, role);
                values.Add($"{flow}:{role}:{device.ID}");
            }
        }
        return (complete, values.Order(StringComparer.Ordinal).ToArray());
    }

    private sealed class SourceStats
    {
        internal int Available, Unavailable, Unsupported;
        internal float Maximum;
    }

    private sealed class SyntheticBackend(int count) : IAudioMeterBackend
    {
        private readonly ImmutableArray<AudioMeterReading> _readings = [.. Enumerable.Range(0, count).Select(index => AudioMeterReading.FromPeak(new(index % 2 == 0 ? AudioMixerMode.Output : AudioMixerMode.Input, $"synthetic-{index}", $"session-{index}", (uint)index + 1), .25f))];
        public AudioMeterBatch Read(AudioMeterModes modes, bool refresh, CancellationToken cancellationToken)
        {
            var readings = ImmutableArray.CreateBuilder<AudioMeterReading>(_readings.Length);
            foreach (var reading in _readings) { cancellationToken.ThrowIfCancellationRequested(); readings.Add(reading); }
            return new(readings.MoveToImmutable(), modes);
        }
        public void Dispose() { }
    }
}
