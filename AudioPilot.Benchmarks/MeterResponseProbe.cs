using System.Diagnostics;
using System.Text.Json;
using System.Windows.Threading;
using AudioPilot.Models;
using AudioPilot.Services.Audio.Metering;
using AudioPilot.ViewModels;

namespace AudioPilot.Benchmarks;

internal static class MeterResponseProbe
{
    private const int StepIntervalMs = 137;
    private const int StepCount = 29;

    internal static int Run(string outputDirectory)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                Directory.CreateDirectory(outputDirectory);
                object[] cases = [Measure(50, 50), Measure(16, 16), Measure(16, 33)];
                File.WriteAllText(Path.Combine(outputDirectory, "meter-response.json"), JsonSerializer.Serialize(new
                {
                    CapturedUtc = DateTimeOffset.UtcNow,
                    Cases = cases,
                    Notes = $"Synthetic steps every {StepIntervalMs} ms through the production sampler, a WPF dispatcher timer and QuickMixerRow. Latency covers observed changes only. CPU includes both sampling and UI projection. Device periods, GPU rendering and desktop input are excluded."
                }, IpcBenchmarkSession.ReportJson));
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA); thread.Start(); thread.Join();
        if (failure != null) throw new InvalidOperationException("Meter response probe failed.", failure);
        return 0;
    }

    private static object Measure(int sampleMs, int displayMs)
    {
        using var fixture = new QuickMixerUiProbe.Fixture(AudioMixerMode.Output, 1);
        using var row = new QuickMixerRow(fixture.Mixer, fixture.Mixer.Sessions.Single(item => item.IsApplication));
        using var process = Process.GetCurrentProcess();
        long epoch = 0;
        using var sampler = new AudioMeterSampler(() => new Steps(epoch), interval: TimeSpan.FromMilliseconds(sampleMs));
        var latencies = new List<double>(StepCount);
        int lastStep = -1, projections = 0;
        var frame = new DispatcherFrame();
        var timer = new DispatcherTimer(DispatcherPriority.Render) { Interval = TimeSpan.FromMilliseconds(displayMs) };
        timer.Tick += (_, _) =>
        {
            if (sampler.TryGetLatest(AudioMixerMode.Output, out var snapshot))
            {
                row.UpdateMeter(snapshot, AudioMixerMode.Output);
                if (!row.MeterAvailable) throw new InvalidOperationException("The synthetic session did not reach its meter.");
                projections++;
                int step = (int)Math.Round(snapshot!.Batch.Readings[0].Peak!.Value * 100) - 1;
                if (step > lastStep)
                {
                    if (step > 0) latencies.Add(Stopwatch.GetElapsedTime(epoch).TotalMilliseconds - step * StepIntervalMs);
                    lastStep = step;
                }
            }
            // Give the last transition a full sampling interval, even on the slowest display timer.
            if (Stopwatch.GetElapsedTime(epoch).TotalMilliseconds >= (StepCount + 1) * StepIntervalMs) frame.Continue = false;
        };
        TimeSpan cpuBefore = process.TotalProcessorTime;
        epoch = Stopwatch.GetTimestamp();
        using var visible = sampler.AcquireVisibility(AudioMixerMode.Output);
        timer.Start();
        double cpuPercent;
        try
        {
            Dispatcher.PushFrame(frame);
            TimeSpan elapsed = Stopwatch.GetElapsedTime(epoch);
            cpuPercent = (process.TotalProcessorTime - cpuBefore).TotalSeconds / elapsed.TotalSeconds * 100;
        }
        finally
        {
            timer.Stop();
            using var stop = new CancellationTokenSource(TimeSpan.FromSeconds(5));
            sampler.StopAsync(stop.Token).GetAwaiter().GetResult();
        }
        if (latencies.Count < 20) throw new InvalidOperationException("Insufficient meter response observations.");
        double[] sorted = [.. latencies.Order()];
        double median = BenchmarkStatistics.Percentile(sorted, .5), p95 = BenchmarkStatistics.Percentile(sorted, .95);
        Console.WriteLine($"Sample/display {sampleMs}/{displayMs} ms: response median {median:F1} ms, p95 {p95:F1} ms ({latencies.Count}/{StepCount} steps)");
        return new
        {
            SamplingIntervalMs = sampleMs,
            DisplayIntervalMs = displayMs,
            Steps = latencies.Count,
            MissedSteps = StepCount - latencies.Count,
            Projections = projections,
            MedianResponseMs = median,
            P95ResponseMs = p95,
            CpuPercentOfOneCore = cpuPercent
        };
    }

    private sealed class Steps(long epoch) : IAudioMeterBackend
    {
        private readonly AudioMeterSource _source = new(AudioMixerMode.Output, "synthetic-output", "session-Output-1", 1);
        public AudioMeterBatch Read(AudioMeterModes modes, bool refresh, CancellationToken cancellationToken)
        {
            int step = Math.Min(StepCount, (int)(Stopwatch.GetElapsedTime(epoch).TotalMilliseconds / StepIntervalMs));
            return new([AudioMeterReading.FromPeak(_source, (step + 1) / 100f)], modes);
        }
        public void Dispose() { }
    }
}
