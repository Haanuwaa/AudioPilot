using System.Text.Json;
using AudioPilot.Cli;
using AudioPilot.CliHost;
using AudioPilot.Services.Browser;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Cli;

[Trait(TestCategories.Execution, TestCategories.Pure)]
public sealed class CliBrowserTests
{
    [Theory]
    [InlineData("browser status")]
    [InlineData("BROWSER STATUS --json --redact")]
    public void StatusRequiresTheRunningHostAndRoundTrips(string args)
    {
        Assert.True(CliCommand.TryParse(args.Split(' '), out var command, out var error), error);
        Assert.True(CliCommand.TryFromPipePayload(command.ToPipePayload(), out var forwarded));
        Assert.Equal(CliAction.BrowserStatus, forwarded.Action);
        Assert.True(CliHostUtilities.IsUiOnlyAction(forwarded.Action));
        Assert.False(CliHostRuntime.RequiresMutationLease(forwarded));
        Assert.Equal(args.Contains("--json", StringComparison.Ordinal), forwarded.JsonOutput);
        Assert.Equal(args.Contains("--redact", StringComparison.Ordinal), forwarded.RedactOutput);
    }

    [Theory]
    [InlineData("browser")]
    [InlineData("browser enable")]
    [InlineData("browser status --sites")]
    [InlineData("browser status example.org")]
    public void RejectsPermissionChangesAndSiteQueries(string args) =>
        Assert.False(CliCommand.TryParse(args.Split(' '), out _, out _));

    [Fact]
    public void OutputContainsOnlyAggregateState()
    {
        using var result = JsonDocument.Parse(CliOutputFormatter.FormatBrowserStatus(
            BrowserConnection.Enabled, new(true, 2, 35, 1, BrowserPinState.MissingTab), false, true));
        var status = result.RootElement.GetProperty("data");
        Assert.Equal(9, status.EnumerateObject().Count());
        Assert.Equal(JsonValueKind.Null, status.GetProperty("pinnedControls").ValueKind);
        Assert.Equal("missing-tab", status.GetProperty("pinState").GetString());
        Assert.Equal("enabled", status.GetProperty("registration").GetString());
        Assert.True(status.GetProperty("listening").GetBoolean());
        Assert.False(status.GetProperty("elevated").GetBoolean());
        Assert.Equal(2, status.GetProperty("connections").GetInt32());
        Assert.Equal(35, status.GetProperty("sharedDocuments").GetInt32());
        Assert.Equal(32, status.GetProperty("documentLimitPerConnection").GetInt32());
        Assert.Equal(1, status.GetProperty("fullConnections").GetInt32());
        Assert.Contains("not-managed", CliOutputFormatter.FormatBrowserStatus(
            BrowserConnection.Hidden, default, false, false), StringComparison.Ordinal);
    }

    [Fact]
    public void PinReportsOnlyExplicitPlayerControls()
    {
        var snapshot = new BrowserStatus(true, 1, 1, 0, BrowserPinState.Tab)
        {
            PinnedControls = BrowserControls.Playback | BrowserControls.Next,
        };
        using var result = JsonDocument.Parse(CliOutputFormatter.FormatBrowserStatus(
            BrowserConnection.Enabled, snapshot, false, true));
        var data = result.RootElement.GetProperty("data");
        Assert.Equal(9, data.EnumerateObject().Count());
        var controls = data.GetProperty("pinnedControls");
        Assert.Equal(4, controls.EnumerateObject().Count());
        Assert.True(controls.GetProperty("playPause").GetBoolean());
        Assert.True(controls.GetProperty("next").GetBoolean());
        Assert.False(controls.GetProperty("previous").GetBoolean());
        Assert.False(controls.GetProperty("seek").GetBoolean());
        Assert.Contains("tab mute only", CliOutputFormatter.FormatBrowserStatus(BrowserConnection.Enabled,
            snapshot with { PinnedControls = BrowserControls.None }, false, false), StringComparison.Ordinal);
    }
}
