using NAudio.CoreAudioApi;

namespace AudioPilot.Tests.Services.Audio;

public sealed class RoutingHintTests
{
    [Fact]
    public void OnePassIgnoresInactiveStreamsAndChecksEachCandidateOnlyOnce()
    {
        int scans = 0;
        List<uint> reads = [];
        List<Role> defaults = [];
        bool observed = AudioDeviceService.HasStreamOnPreviousDevice("old", "new",
            visit =>
            {
                scans++;
                visit("old", 0, true);
                visit("old", 1, false);
                visit("new", 2, true);
                visit("old", 3, true);
                visit("OLD", 3, true);
                visit("new", 4, false);
                visit("old", 4, true);
                return true;
            },
            _ => 42, pid => { reads.Add(pid); return new(true, false, pid == 3 ? "old" : null); },
            role => { defaults.Add(role); return "NEW"; }, TestContext.Current.CancellationToken);

        Assert.True(observed);
        Assert.Equal(1, scans);
        Assert.Equal([3u, 4u], reads);
        Assert.Equal([Role.Console, Role.Multimedia, Role.Communications], defaults);
    }

    [Theory]
    [InlineData("", "new")]
    [InlineData("old", " ")]
    [InlineData("old", "OLD")]
    public void InvalidOrUnchangedEndpointsSkipInspection(string previous, string target)
    {
        Assert.False(AudioDeviceService.HasStreamOnPreviousDevice(previous, target, _ => throw new InvalidOperationException(),
            _ => 42, _ => default, _ => target, TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public void AmbiguousOrIncompleteSessionScanSkipsPreferences(bool otherFirst, bool otherLast)
    {
        Assert.False(AudioDeviceService.HasStreamOnPreviousDevice("old", "new", visit =>
        {
            if (otherFirst) visit("new", 1, true);
            visit("old", 1, true);
            if (otherLast) visit("third", 1, true);
            return otherFirst || otherLast;
        }, _ => 42, _ => throw new InvalidOperationException(), _ => "new", TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(false, false, null)]
    [InlineData(true, true, null)]
    [InlineData(true, false, "old")]
    [InlineData(true, false, "new")]
    [InlineData(true, false, "third")]
    public void UnknownMixedAndExplicitWindowsRoutesStayQuiet(bool available, bool mixed, string? destination)
    {
        Assert.False(AudioDeviceService.HasStreamOnPreviousDevice("old", "new", ActiveStream,
            _ => 42, _ => new(available, mixed, destination), _ => throw new InvalidOperationException(), TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(Role.Multimedia, "old")]
    [InlineData(Role.Console, null)]
    [InlineData(Role.Communications, "third")]
    public void EveryDefaultMustStillMatch(Role changed, string? device)
    {
        Assert.False(AudioDeviceService.HasStreamOnPreviousDevice("old", "new", ActiveStream,
            _ => 42, _ => new(true, false, null), role => role == changed ? device : "new", TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(null, null)]
    [InlineData(42L, null)]
    [InlineData(42L, 43L)]
    public void ExitedOrReusedProcessCannotProduceAHint(long? initial, long? final)
    {
        int reads = 0;
        Assert.False(AudioDeviceService.HasStreamOnPreviousDevice("old", "new", ActiveStream,
            _ => reads++ == 0 ? initial : final, _ => new(true, false, null), _ => "new", TestContext.Current.CancellationToken));
    }

    [Fact]
    public void SupersededSwitchStopsBeforeReadingPreferences()
    {
        using var cancellation = new CancellationTokenSource();
        Assert.Throws<OperationCanceledException>(() => AudioDeviceService.HasStreamOnPreviousDevice("old", "new", visit =>
        {
            ActiveStream(visit);
            cancellation.Cancel();
            return true;
        }, _ => 42, _ => throw new InvalidOperationException(), _ => "new", cancellation.Token));
    }

    private static bool ActiveStream(Action<string, uint, bool> visit)
    {
        visit("old", 1, true);
        return true;
    }
}
