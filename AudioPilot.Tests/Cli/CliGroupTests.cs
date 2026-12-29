using System.Text.Json;
using AudioPilot.Cli;
using AudioPilot.Logging;
using AudioPilot.Models;

namespace AudioPilot.Tests.Cli;

public sealed class CliGroupTests
{
    [Theory]
    [InlineData("app group adjust Studio 0")]
    [InlineData("app group adjust Studio 101")]
    [InlineData("app group mute Studio")]
    [InlineData("app group mute Studio maybe")]
    [InlineData("app group get --redact")]
    [InlineData("app group list extra")]
    public void RejectIncompleteCommands(string args) =>
        Assert.False(CliCommand.TryParse(args.Split(' '), out _, out _));

    [Theory]
    [InlineData("app group adjust Studio -5", CliAction.AppGroupAdjust)]
    [InlineData("app group mute Studio off", CliAction.AppGroupMute)]
    [InlineData("app group get Studio", CliAction.AppGroupGet)]
    [InlineData("media open", CliAction.MediaOpen)]
    public void ParseDesktopActions(string args, CliAction expected)
    {
        Assert.True(CliCommand.TryParse(args.Split(' '), out var cmd, out var error), error);
        Assert.Equal(expected, cmd.Action);
    }

    [Theory]
    [InlineData("failed")]
    [InlineData("cancelled")]
    [InlineData("partial")]
    public void UnconfirmedWritesDoNotReportAnInventedLevelOrMuteState(string code)
    {
        var group = new SpecificAppHotkeys("Studio", Members: [@"C:\One.exe", @"C:\Two.exe"]);
        var result = new ForegroundAudioResult(code, group.Target, Changed: code == "partial" ? 1 : 0,
            Failed: 1, Muted: code == "partial", AvailableMembers: 2, TotalMembers: 2);
        Assert.True(CliCommand.TryParse(["app", "group", "mute", "Studio", "on", "--json", "--redact"], out var cmd, out _));
        var reply = CliGroupOperation.FormatResult(cmd, group, result);
        Assert.Equal(5, reply.ExitCode);
        Assert.DoesNotContain("Studio", reply.Output);
        using var json = JsonDocument.Parse(reply.Output!);
        var data = json.RootElement.GetProperty("data");
        Assert.Equal("unavailable", data.GetProperty("mute").GetString());
        Assert.Equal(JsonValueKind.Null, data.GetProperty("maximumPercent").ValueKind);
        Assert.Equal(result.Changed, data.GetProperty("changed").GetInt32());
        Assert.True(CliCommand.TryParse(["app", "group", "mute", "Studio", "on"], out var plain, out _));
        var text = CliGroupOperation.FormatResult(plain, group, result);
        Assert.Contains("unavailable", text.Output);
        Assert.DoesNotContain("max ", text.Output);
    }

    [Fact]
    public void PartialInspectionStillReportsVerifiedAvailableSessions()
    {
        var group = new SpecificAppHotkeys("Studio", Members: [@"C:\One.exe", @"C:\Two.exe"]);
        var result = new ForegroundAudioResult("partial", group.Target, Volume: 0.75f, MixedMute: true,
            AvailableMembers: 1, TotalMembers: 2);
        Assert.True(CliCommand.TryParse(["app", "group", "get", "Studio"], out var cmd, out _));
        var reply = CliGroupOperation.FormatResult(cmd, group, result);
        Assert.Equal(0, reply.ExitCode);
        Assert.Contains("mixed", reply.Output);
        Assert.Contains("max 75%", reply.Output);
    }

    [Fact]
    public async Task ListingDoesNotExposeSavedMembersOrRedactedNames()
    {
        SpecificAppHotkeys[] saved = [new("PrivateGroup", Members: [@"C:\One.exe", @"C:\Two.exe"]), new(@"C:\Music.exe")];
        Assert.True(CliCommand.TryParse(["app", "group", "list", "--json", "--redact"], out var cmd, out var error), error);
        var reply = await CliGroupOperation.ExecuteAsync(cmd, saved, new(Logger.Instance), () => true, TestContext.Current.CancellationToken);
        Assert.Equal(0, reply.ExitCode);
        Assert.DoesNotContain("PrivateGroup", reply.Output);
        Assert.DoesNotContain(saved[0].GroupId!, reply.Output);
        Assert.True(CliCommand.TryParse(["app", "group", "list", "--json"], out var list, out error), error);
        var full = await CliGroupOperation.ExecuteAsync(list, saved, new(Logger.Instance), () => true, TestContext.Current.CancellationToken);
        Assert.Contains(saved[0].GroupId!, full.Output);
        Assert.DoesNotContain(".exe", full.Output);
        Assert.DoesNotContain(".exe", reply.Output);
        Assert.Contains("group[", reply.Output);
    }
}
