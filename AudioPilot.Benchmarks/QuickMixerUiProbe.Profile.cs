using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Threading;
using AudioPilot.Models;
using AudioPilot.Services.Audio.Metering;
using AudioPilot.ViewModels;

namespace AudioPilot.Benchmarks;

internal static partial class QuickMixerUiProbe
{
    private readonly record struct ReorderSample(int Apps, int Sample, double MoveMs, double LayoutMs,
        double TotalMs, long MoveBytes, long LayoutBytes, int Collections);

    private static void Profile(string output, int batches)
    {
        var trace = new List<ReorderSample>(400);
        var closed = new List<WeakReference>(24);
        var meter = new List<object>();
        foreach (int apps in new[] { 64, 65, 256 })
            meter.Add(ProfileMeterIndex(apps));
        foreach (int apps in new[] { 64, 256 })
        {
            DrainAndCollect();
            MeasurePlayingFirst(apps, 200, closed, trace);
        }

        DrainAndCollect();
        var memory = new List<object>(batches + 1);
        using var process = Process.GetCurrentProcess();
        for (int batch = 0; batch <= batches; batch++)
        {
            closed.Clear();
            OpenAndCloseBatch(closed);
            DrainAndCollect();
            process.Refresh();
            int alive = closed.Count(reference => reference.IsAlive);
            memory.Add(new
            {
                Batch = batch,
                Opened = closed.Count,
                Alive = alive,
                ManagedBytes = GC.GetTotalMemory(false),
                CommittedGcBytes = GC.GetGCMemoryInfo().TotalCommittedBytes,
                process.PrivateMemorySize64,
                process.WorkingSet64,
                Handles = process.HandleCount,
                Threads = process.Threads.Count
            });
            Console.WriteLine($"Batch {batch}: {alive}/{closed.Count} reachable, {process.HandleCount} handles");
        }
        File.WriteAllText(Path.Combine(output, "quick-mixer-profile.json"), JsonSerializer.Serialize(new
        {
            CapturedUtc = DateTimeOffset.UtcNow,
            Notes = "Offscreen WPF. One reorder warmup per app count. Move includes synchronous collection observers. " +
                "Allocation counters cover the UI thread. GC counts are process-wide. Batch zero warms the open/close loop.",
            Meter = meter,
            Reorders = trace,
            Memory = memory
        }, IpcBenchmarkSession.ReportJson));
    }

    private static object ProfileMeterIndex(int apps)
    {
        using var fixture = new Fixture(AudioMixerMode.Output, apps);
        using var page = new QuickMixerPage(fixture.Mixer, Dispatcher.CurrentDispatcher);
        // Alternate prebuilt snapshots so each frame rebuilds the PID index without charging sample construction.
        var frames = new AudioMeterSnapshot[2];
        for (int i = 0; i < frames.Length; i++)
            frames[i] = new(0, i, new(fixture.Readings, AudioMeterModes.Output), TimeSpan.Zero, 0, false);
        const int samples = 1000;
        long bytes = 0;
        int allocatingFrames = 0;
        int? firstAllocatingFrame = null;
        long largestFrameBytes = 0;
        long start = 0;
        for (int tick = -100; tick < samples; tick++)
        {
            if (tick == 0) start = Stopwatch.GetTimestamp();
            long before = GC.GetAllocatedBytesForCurrentThread();
            for (int row = 0; row < 6; row++) page.UpdateRowMeter(page.Rows[row], frames[tick & 1]);
            long delta = GC.GetAllocatedBytesForCurrentThread() - before;
            if (tick < 0 || delta == 0) continue;
            firstAllocatingFrame ??= tick + 1;
            allocatingFrames++;
            largestFrameBytes = Math.Max(largestFrameBytes, delta);
            bytes += delta;
        }
        double micros = Stopwatch.GetElapsedTime(start).TotalMicroseconds / samples;
        for (int row = 0; row < 6; row++)
            if (!page.Rows[row].MeterAvailable) throw new InvalidOperationException("Meter index profiling missed a synthetic row.");
        double allocated = bytes / (double)samples;
        Console.WriteLine($"{apps} apps: {allocated:F2} bytes/frame, {allocatingFrames}/{samples} allocating, max {largestFrameBytes} bytes, {micros:F2} us/frame");
        return new
        {
            Apps = apps,
            Samples = samples,
            BytesPerFrame = allocated,
            AllocatingFrames = allocatingFrames,
            FirstAllocatingFrame = firstAllocatingFrame,
            LargestFrameBytes = largestFrameBytes,
            MicrosecondsPerFrame = micros
        };
    }

    [MethodImpl(MethodImplOptions.NoInlining)]
    private static void OpenAndCloseBatch(List<WeakReference> closed)
    {
        for (int i = 0; i < 24; i++)
        {
            using var fixture = new Fixture(AudioMixerMode.Output, 256);
            using var meters = new AudioMeterSampler(() => throw new InvalidOperationException("Unexpected native audio read."));
            using var page = new QuickMixerPage(fixture.Mixer, Dispatcher.CurrentDispatcher);
            var window = new QuickMixerWindow(_ => fixture.Mixer, _ => new Lease(), (_, _, _) => Task.CompletedTask,
                meters, 0, AudioMixerMode.Output);
            closed.Add(new(window));
            try
            {
                window.BindInteractionPage(page);
                Layout((FrameworkElement)window.Content);
            }
            finally { window.Close(); }
        }
    }
}
