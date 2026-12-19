using AudioPilot.Benchmarks;

namespace AudioPilot.Tests.Helpers;

public sealed class BenchmarkStatisticsTests
{
    [Fact]
    public void Percentile_InterpolatesBetweenOrderedSamples()
    {
        Assert.Equal(3, BenchmarkStatistics.Percentile([3], .95));
        Assert.Equal(5, BenchmarkStatistics.Percentile([1, 5, 10], .5));
        Assert.Equal(6, BenchmarkStatistics.Percentile([1, 2, 10, 15], .5));
        Assert.Equal(14.25, BenchmarkStatistics.Percentile([1, 2, 10, 15], .95), 8);
        Assert.Equal(15, BenchmarkStatistics.Percentile([1, 2, 10, 15], 1));
    }

    [Fact]
    public void Percentile_RejectsMissingSamplesAndInvalidFractions()
    {
        Assert.Throws<ArgumentException>(() => BenchmarkStatistics.Percentile([], .5));
        Assert.Throws<ArgumentOutOfRangeException>(() => BenchmarkStatistics.Percentile([1], double.NaN));
        Assert.Throws<ArgumentOutOfRangeException>(() => BenchmarkStatistics.Percentile([1], 1.01));
    }
}
