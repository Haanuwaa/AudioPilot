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
        Assert.Equal(8, status.EnumerateObject().Count());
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
}
