using AudioPilot.Logging;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Logging;

[Collection("LogPrivacy")]
public sealed class LiveLogSessionTests
{
    [Fact]
    public async Task FileWriterPublishesOnlyRedactedCurrentRowsEvenWhenRawLoggingIsEnabled()
    {
        bool previous = LogPrivacy.IsRedactionEnabled;
        try
        {
            LogPrivacy.ApplyRedaction(false);
            using var scope = TestLoggerScope.CreateFileBacked("live", "live.log", LogLevel.Info);
            using var session = new LiveLogSession(scope.Logger);
            long cursor = 0;
            scope.Logger.Debug("Input", "filtered");
            scope.Logger.Warning("Input", $"opening {LogPrivacy.Label("private name")}\nC:\\Secret\\test.txt",
                exception: new InvalidOperationException("exception detail"));
            LiveLogRow[]? rows = null;
            await TestExecutionGuards.WaitUntilAsync(() => (rows = session.ReadChanges(ref cursor, false, out _)) != null,
                "The file writer never delivered the live entry.", TimeSpan.FromSeconds(10));
            var row = Assert.Single(rows!);
            Assert.Equal(LogLevel.Warning, row.Level);
            Assert.Contains("opening", row.DisplayText);
            Assert.DoesNotContain("private name", row.DisplayText);
            Assert.DoesNotContain("Secret", row.DisplayText);
            Assert.DoesNotContain("exception detail", row.DisplayText);
            Assert.DoesNotContain('\n', row.DisplayText);
            LogPrivacy.ApplyRedaction(true);
            Assert.False(session.IsCurrent(cursor));
            Assert.Empty(session.ReadChanges(ref cursor, true, out _)!);
        }
        finally { LogPrivacy.ApplyRedaction(previous); }
    }

    [Fact]
    public void PauseClearDisableAndDisposalDoNotReplayPreviousRows()
    {
        using var scope = TestLoggerScope.CreateInMemory("live.log");
        scope.Logger.Info("UI", "previous");
        using var session = new LiveLogSession(scope.Logger);
        long cursor = 0;
        Assert.Null(session.ReadChanges(ref cursor, false, out _));
        scope.Logger.Info("UI", "while paused");
        Assert.Null(session.ReadChanges(ref cursor, true, out _));
        Assert.Equal("while paused", Assert.Single(session.ReadChanges(ref cursor, false, out _)!).Message);
        Assert.Null(session.ReadChanges(ref cursor, false, out _));
        session.Clear();
        scope.Logger.Info("UI", "new");
        Assert.Empty(session.ReadChanges(ref cursor, true, out _)!);
        Assert.Equal("new", Assert.Single(session.ReadChanges(ref cursor, false, out _)!).Message);
        scope.Logger.MinimumLevel = LogLevel.None;
        Assert.False(session.IsCurrent(cursor));
        Assert.Empty(session.ReadChanges(ref cursor, true, out var minimum)!);
        Assert.Equal(LogLevel.None, minimum);
        scope.Logger.MinimumLevel = LogLevel.Info;
        scope.Logger.Info("UI", "after enabling");
        Assert.Single(session.ReadChanges(ref cursor, false, out _)!);
        session.Dispose();
        scope.Logger.Info("UI", "after closing");
        Assert.Empty(session.ReadChanges(ref cursor, false, out _)!);
        Assert.False(session.IsCurrent(cursor));
    }

    [Fact]
    public void OpenAndClearExcludeInFlightProducersWithoutResettingOtherViewers()
    {
        using var scope = TestLoggerScope.CreateInMemory("live.log");
        using var first = new LiveLogSession(scope.Logger);
        LiveLogSession? second = null;
        long firstCursor = 0, secondCursor = 0;
        scope.Logger.Info("UI", "initial");
        scope.Logger.Info("UI", () =>
        {
            second = new LiveLogSession(scope.Logger);
            return "before opening";
        });
        Assert.NotNull(second);
        using (second)
        {
            Assert.Null(second.ReadChanges(ref secondCursor, false, out _));
            scope.Logger.Info("UI", () =>
            {
                second.Clear();
                return "before clearing";
            });
            scope.Logger.Info("UI", "after clearing");
            Assert.Equal("after clearing", Assert.Single(second.ReadChanges(ref secondCursor, false, out _)!).Message);
            Assert.Equal(["initial", "before opening", "before clearing", "after clearing"],
                first.ReadChanges(ref firstCursor, false, out _)!.Select(row => row.Message));
        }
    }

    [Fact]
    public void LiveRowsRedactSourcesEmbeddedFramesAndOversizedMessages()
    {
        using var scope = TestLoggerScope.CreateInMemory("live.log");
        using var session = new LiveLogSession(scope.Logger);
        long cursor = 0;
        string raw = LogPrivacy.FormatRawValue("Private ] \" value\r\nPrivate continuation");
        scope.Logger.Info(raw, $"user={raw} path=C:\\Private\\audio.wav");
        scope.Logger.Info("Audio", new string('x', 4096) + "Private");
        var rows = session.ReadChanges(ref cursor, false, out _)!;
        Assert.Equal(2, rows.Length);
        Assert.All(rows, row => Assert.DoesNotContain("Private", row.DisplayText));
        Assert.DoesNotContain("raw:", rows[0].Source);
        Assert.Contains("len=", rows[1].Message);
    }

    [Theory]
    [InlineData(10)]
    [InlineData(3000)]
    public void BurstRetainsNewestRowsWithinBothBudgets(int length)
    {
        using var scope = TestLoggerScope.CreateInMemory("live.log");
        using var session = new LiveLogSession(scope.Logger);
        long cursor = 0;
        string message = new('x', length);
        for (int i = 0; i < 1200; i++) scope.Logger.Info("UI", message);
        var rows = session.ReadChanges(ref cursor, false, out _)!;
        Assert.Equal(Math.Min(LiveLogSession.Capacity, LiveLogSession.CharacterBudget / (length + 2)), rows.Length);
        Assert.Equal(1200, rows[^1].Sequence);
        Assert.Equal(1201 - rows.Length, rows[0].Sequence);
    }
}
