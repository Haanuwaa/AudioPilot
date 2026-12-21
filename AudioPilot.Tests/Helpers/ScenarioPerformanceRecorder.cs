using System.Diagnostics;
using System.Reflection;
using System.Runtime.InteropServices;
using System.Text.Json;
using AudioPilot.Benchmarks;

namespace AudioPilot.Tests.Helpers;

/// <summary>Writes optional post-warm-up latency and resource trends without enforcing machine-dependent thresholds.</summary>
internal sealed class ScenarioPerformanceRecorder(string scenario, int sampleInterval = 20)
{
    private readonly string? _directory = Environment.GetEnvironmentVariable("AUDIOPILOT_TEST_CAPTURE_DIR");
    private readonly List<double> _durations = [];
    private readonly List<object> _samples = [];
    private readonly long _started = Stopwatch.GetTimestamp();
    private readonly long _allocated = GC.GetTotalAllocatedBytes();

    internal static string TestConfiguration =>
        typeof(ScenarioPerformanceRecorder).Assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()!.Configuration;

    internal static bool FocusedMeasurement =>
        Environment.GetEnvironmentVariable("AUDIOPILOT_TEST_FOCUSED_MEASUREMENT") == "1";

    internal static bool TelemetryOptOut =>
        IsOptedOut("TESTINGPLATFORM_TELEMETRY_OPTOUT") || IsOptedOut("DOTNET_CLI_TELEMETRY_OPTOUT");

    private static bool IsOptedOut(string name)
    {
        string? value = Environment.GetEnvironmentVariable(name);
        return value == "1" || string.Equals(value, "true", StringComparison.OrdinalIgnoreCase);
    }

    internal void Record(long started)
    {
        if (string.IsNullOrWhiteSpace(_directory)) return;
        _durations.Add(Stopwatch.GetElapsedTime(started).TotalMilliseconds);
        if (_durations.Count <= 4 || _durations.Count % sampleInterval != 0) return;
        using var process = Process.GetCurrentProcess();
        _samples.Add(new
        {
            Cycle = _durations.Count,
            ElapsedSeconds = Stopwatch.GetElapsedTime(_started).TotalSeconds,
            ManagedBytes = GC.GetTotalMemory(false),
            CommittedGcBytes = GC.GetGCMemoryInfo().TotalCommittedBytes,
            PrivateBytes = process.PrivateMemorySize64,
            Handles = process.HandleCount,
            AllocatedBytes = GC.GetTotalAllocatedBytes() - _allocated,
            Gen2Collections = GC.CollectionCount(2)
        });
    }

    internal void WriteReport()
    {
        if (string.IsNullOrWhiteSpace(_directory) || _durations.Count == 0) return;
        int warmups = Math.Min(20, _durations.Count / 4);
        double[] measured = [.. _durations.Skip(warmups).Order()];
        Directory.CreateDirectory(_directory);
        File.WriteAllText(Path.Combine(_directory, $"{scenario}.json"), JsonSerializer.Serialize(new
        {
            SchemaVersion = 1,
            Scenario = scenario,
            WorkloadVersion = 2,
            ScenarioPerformanceRecorder.TestConfiguration,
            ScenarioPerformanceRecorder.TelemetryOptOut,
            ScenarioPerformanceRecorder.FocusedMeasurement,
            Architecture = RuntimeInformation.ProcessArchitecture.ToString(),
            Runtime = RuntimeInformation.FrameworkDescription,
            Iterations = _durations.Count,
            WarmupIterations = warmups,
            SampleInterval = sampleInterval,
            Scope = "Synthetic lifecycle timings. Resources are process-wide, including both directions in the concurrent role-switch test.",
            MedianMs = BenchmarkStatistics.Percentile(measured, .5),
            P95Ms = BenchmarkStatistics.Percentile(measured, .95),
            Samples = _samples,
        }));
    }
}
