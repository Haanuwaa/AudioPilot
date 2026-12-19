namespace AudioPilot.Benchmarks;

internal static class BenchmarkStatistics
{
    // Match the ReadyToRun and IPC reports, including even-sized samples.
    internal static double Percentile(ReadOnlySpan<double> sorted, double percentile)
    {
        if (sorted.IsEmpty) throw new ArgumentException("At least one measurement is required.", nameof(sorted));
        if (percentile is not (>= 0 and <= 1)) throw new ArgumentOutOfRangeException(nameof(percentile));
        double position = (sorted.Length - 1) * percentile;
        int lower = (int)position;
        return sorted[lower] + (sorted[(int)Math.Ceiling(position)] - sorted[lower]) * (position - lower);
    }
}
