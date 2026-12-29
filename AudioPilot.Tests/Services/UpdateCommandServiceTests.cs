using System.Net;
using AudioPilot.Cli;
using AudioPilot.Constants;
using AudioPilot.Localization;
using AudioPilot.Logging;
using AudioPilot.Services.Updates;
using AudioPilot.Tests.Helpers;
using AudioPilot.UpdateProtocol;

namespace AudioPilot.Tests.Services;

public sealed class UpdateCommandServiceTests
{
    private sealed class FixedCheck(UpdateCheckSnapshot snapshot) : IUpdateCheckController
    {
        public UpdateCheckSnapshot Snapshot => snapshot;
        public Task<UpdateCheckSnapshot> CheckNowAsync(CancellationToken token) => Task.FromResult(snapshot);
    }

    [Theory]
    [InlineData("status", 0)]
    [InlineData("check", 3)]
    public async Task StatusAndFailureLocalizeLabelsOnly(string operation, int exitCode)
    {
        Assert.Null(UpdateClientPolicy.Current);
        var checks = new FixedCheck(new("1.0.0", "9.0.0", "unused", true, false,
            DateTimeOffset.UnixEpoch, "update-check-failed", null));
        Assert.True(CliCommand.TryParse(["update", operation], out var command, out _));
        Assert.True(CliCommand.TryParse(["update", operation, "--json"], out var json, out _));
        var token = TestContext.Current.CancellationToken;
        var baseline = await UpdateCommandService.ExecuteAsync(json, checks, token);
        Assert.Equal(exitCode, baseline.ExitCode);
        foreach (var language in LocalizationService.Languages.Where(option => option.Code != "System"))
        {
            using var scope = CliLanguage.Use(language.Code);
            var result = await UpdateCommandService.ExecuteAsync(command, checks, token);
            Assert.Equal(exitCode, result.ExitCode);
            Assert.StartsWith(CliLanguage.Localization["Ui_Installed"] + ": ", result.Output, StringComparison.Ordinal);
            Assert.Contains("1970-01-01 00:00:00Z", result.Output, StringComparison.Ordinal);
            Assert.Contains(AppConstants.Links.RepositoryUrl + "/releases/tag/v9.0.0", result.Output, StringComparison.Ordinal);
            Assert.Contains("update-check-failed", result.Output, StringComparison.Ordinal);
            Assert.DoesNotContain("Text unavailable.", result.Output, StringComparison.Ordinal);
            Assert.Equal(baseline, await UpdateCommandService.ExecuteAsync(json, checks, token));
        }
    }

    [Fact]
    public void JobDetailsAndControlsPreserveCommandsCodesAndEnglishJson()
    {
        var job = new UpdaterControlReply(1, true, "Staging", "2.3.4", 1234);
        var rejected = job with { Accepted = false, Error = "update-busy" };
        var baseline = CliOutputFormatter.FormatUpdateControl("resume", rejected, true);
        Assert.Equal(3, baseline.ExitCode);
        Assert.Contains("Update resume was not accepted (Staging).", baseline.Output, StringComparison.Ordinal);
        foreach (var language in LocalizationService.Languages.Where(option => option.Code != "System"))
        {
            using var scope = CliLanguage.Use(language.Code);
            string phase = language.Code == "en" ? "Staging" : CliLanguage.Localization["Enum_UpdateJobPhase_Staging"];
            string details = CliOutputFormatter.FormatUpdateStatus("1.0.0", "link", false, null, job, true, null);
            Assert.Contains(phase, details, StringComparison.Ordinal);
            Assert.Contains("2.3.4", details, StringComparison.Ordinal);
            Assert.Contains("1234", details, StringComparison.Ordinal);
            Assert.DoesNotContain("Text unavailable.", details, StringComparison.Ordinal);
            var accepted = CliOutputFormatter.FormatUpdateControl("resume", job, false);
            Assert.Equal(0, accepted.ExitCode);
            Assert.Contains("update resume", accepted.Output, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("update status", accepted.Output, StringComparison.Ordinal);
            Assert.Contains(phase, accepted.Output, StringComparison.Ordinal);
            var failure = CliOutputFormatter.FormatUpdateControl("resume", rejected, false);
            Assert.Equal(3, failure.ExitCode);
            Assert.StartsWith("[diag-code:update-busy] ", failure.Output, StringComparison.Ordinal);
            Assert.Contains(phase, failure.Output, StringComparison.Ordinal);
            Assert.Equal(baseline, CliOutputFormatter.FormatUpdateControl("resume", rejected, true));
        }
    }

    [Fact]
    public async Task HeadlessCheckRespectsServerCooldownAndPreservesKnownReleaseOnFailure()
    {
        int reads = 0;
        var known = new UpdateCheckSnapshot("1.0.0", "9.0.0", AppConstants.Links.RepositoryUrl + "/releases/latest", true, false, DateTimeOffset.UtcNow, null, null);
        var failed = await UpdateCommandService.CheckHeadlessAsync(known, TestContext.Current.CancellationToken,
            _ => { reads++; throw new ReleaseCheckException(HttpStatusCode.TooManyRequests, TimeSpan.FromDays(9)); },
            () => false, _ => { });
        Assert.Equal(known.LatestVersion, failed.LatestVersion);
        Assert.Equal(known.LastCheckedUtc, failed.LastCheckedUtc);
        Assert.Equal("update-check-failed", failed.ErrorCode);
        Assert.True(failed.RetryAfterUtc > DateTimeOffset.UtcNow.AddDays(8));
        Assert.Same(failed, await UpdateCommandService.CheckHeadlessAsync(failed, TestContext.Current.CancellationToken,
            _ => { reads++; throw new InvalidOperationException("A server cooldown must prevent this call."); }, () => false, _ => { }));
        Assert.Equal(1, reads);
    }

    [Fact]
    public async Task PublicApplyCannotStartAHelperOrEnableTheDisabledPolicy()
    {
        Assert.Null(UpdateClientPolicy.Current);
        Assert.True(CliCommand.TryParse(["update", "apply", "--version", "9.0.0", "--approve", "--json"], out var command, out _));
        var result = await UpdateCommandService.ExecuteAsync(command, null, TestContext.Current.CancellationToken);
        Assert.Equal(3, result.ExitCode);
        Assert.Contains("public-updates-disabled", result.Output);
    }

    [Fact]
    public void SavedCheckFeedbackRejectsCorruptOrDuplicateState()
    {
        using var directory = new TestScopedDirectory(nameof(UpdateCommandServiceTests));
        string path = Path.Combine(directory.Root, "update-check.json");
        var state = new UpdateCheckSnapshot("1.0.0", "2.0.0", "https://github.com/Haanuwaa/AudioPilot/releases/latest", true, false, DateTimeOffset.UtcNow, null, null);
        UpdateCheckSnapshotStore.Save(state, Logger.Instance, path);
        Assert.Equal(state, UpdateCheckSnapshotStore.Read(path));
        File.WriteAllText(path, "{\"InstalledVersion\":\"1.0.0\",\"InstalledVersion\":\"2.0.0\"}");
        Assert.Null(UpdateCheckSnapshotStore.Read(path));
    }

    [Fact]
    public async Task ControlWireRejectsDuplicateApprovalBeforeDispatch()
    {
        await using var stream = new MemoryStream();
        byte[] body = System.Text.Encoding.UTF8.GetBytes("{\"Schema\":1,\"Operation\":\"apply\",\"Approve\":false,\"Approve\":true}");
        byte[] size = new byte[4];
        System.Buffers.Binary.BinaryPrimitives.WriteInt32LittleEndian(size, body.Length);
        stream.Write(size); stream.Write(body); stream.Position = 0;
        await Assert.ThrowsAsync<System.Text.Json.JsonException>(() => UpdaterControlWire.ReadAsync<UpdaterControlRequest>(stream, TestContext.Current.CancellationToken));
    }
}
