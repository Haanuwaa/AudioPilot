using System.Globalization;
using System.Resources;
using AudioPilot.Cli;
using AudioPilot.Localization;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Cli;

[Trait(TestCategories.Execution, TestCategories.Pure)]
public sealed class CliMessageTranslationTests
{
    [Fact]
    public void EveryBundledLanguageHasTheCompleteDiagnosticCatalog()
    {
        var manager = new ResourceManager("AudioPilot.Cli.Messages.CliDiagnostics", typeof(CliMessages).Assembly);
        var baseline = manager.GetResourceSet(CultureInfo.InvariantCulture, true, false);
        Assert.NotNull(baseline);
        foreach (var locale in LocalizationService.Languages.Where(item => item.Code is not ("System" or "en")))
        {
            var resources = manager.GetResourceSet(CultureInfo.GetCultureInfo(locale.Code), true, false);
            Assert.NotNull(resources);
            foreach (System.Collections.DictionaryEntry phrase in baseline)
                Assert.False(string.IsNullOrWhiteSpace(resources.GetString((string)phrase.Key)), $"{locale.Code}: {phrase.Key}");
        }
    }

    [Fact]
    public void CommandsSuggestionsAndDiagnosticCodesSurviveTranslationAndRedaction()
    {
        using var english = CliLanguage.Use("en");
        string[] args = ["volum"];
        Assert.False(CliCommand.TryParse(args, out _, out var original));
        Assert.NotNull(original);
        Assert.Contains("Did you mean 'volume'?", original, StringComparison.Ordinal);
        const string secret = "private' {0} Use: private-substring";
        string[] hidden = [secret, "--redact"];
        Assert.False(CliCommand.TryParse(hidden, out _, out var privateError));
        string redacted = CliHostUtilities.FormatParseError(privateError, hidden);
        const string diagnostic = "[diag-code:ui-host-outcome-unknown] The request may have reached AudioPilot, but no result was received. Its outcome is unknown; check current state before retrying.";
        Assert.Equal(diagnostic, CliMessages.Localize(diagnostic));
        foreach (var locale in LocalizationService.Languages.Where(item => item.Code is not ("System" or "en")))
        {
            using var scope = CliLanguage.Use(locale.Code);
            string output = CliHostUtilities.FormatTextError("invalid-usage", original);
            Assert.StartsWith("[diag-code:invalid-usage] ", output, StringComparison.Ordinal);
            Assert.DoesNotContain("Unknown command", output, StringComparison.Ordinal);
            Assert.Contains("'volum'", output, StringComparison.Ordinal);
            Assert.Contains("'volume'", output, StringComparison.Ordinal);
            Assert.DoesNotContain("private", CliMessages.Localize(redacted), StringComparison.Ordinal);
            Assert.Equal("[diag-code:ui-host-outcome-unknown] " + CliMessages.Uncertain, CliMessages.Localize(diagnostic));
            Assert.Equal(output, CliMessages.Localize(output));
        }
    }

    [Theory]
    [InlineData("volume set output 120", "0–100%")]
    [InlineData("app explain --pid -2", "--pid")]
    [InlineData("media", "media")]
    [InlineData("listen --redact", "listen toggle|on|off")]
    [InlineData("switch output --require-current", "--require-current")]
    [InlineData("diagnostics export-bundle test.zip --redact", "--include-sensitive")]
    [InlineData("config get", "<key>")]
    [InlineData("devices list output --redact --redact", "--redact")]
    public void ParserGuidanceKeepsLiteralSyntax(string command, string literal)
    {
        using var scope = CliLanguage.Use("uk");
        Assert.False(CliCommand.TryParse(command.Split(' '), out _, out var error));
        Assert.NotNull(error);
        string localized = CliMessages.Localize(error);
        Assert.NotEqual(error, localized);
        Assert.Contains(literal, localized, StringComparison.Ordinal);
    }

    [Fact]
    public void LocalizedTextNeverChangesRawValuesOrJsonPayloads()
    {
        const string path = @"C:\private\Config updated.json";
        const string error = "App is not ready.";
        using var english = CliLanguage.Use("en");
        string json = CliConfigTransferOperation.FormatImportSuccessOutput(path, true, true, false);
        string failure = CliCommandExecutor.BuildRuntimeUnavailableResult(true).Output!;
        using var scope = CliLanguage.Use("id");
        Assert.Equal(json, CliConfigTransferOperation.FormatImportSuccessOutput(path, true, true, false));
        Assert.Equal(failure, CliCommandExecutor.BuildRuntimeUnavailableResult(true).Output);
        Assert.NotEqual(error, CliMessages.Localize(error));
        Assert.Equal("Config updated.", CliMessages.LocalizeSuccess(CliAction.ConfigGet, "Config updated."));
        Assert.Equal("Config updated.", CliMessages.Localize("Config updated."));
        Assert.NotEqual("Config updated.", CliMessages.LocalizeSuccess(CliAction.ConfigSet, "Config updated."));
        Assert.Equal("unrecognized platform error {0}", CliMessages.Localize("unrecognized platform error {0}"));
        string output = CliConfigTransferOperation.FormatImportSuccessOutput(path, true, false, false);
        Assert.Contains("[diag-code:config-import-success]", output, StringComparison.Ordinal);
        Assert.Contains(CliMessages.Imported, output, StringComparison.Ordinal);
        Assert.Contains(path, output, StringComparison.Ordinal);
        Assert.DoesNotContain("private", CliConfigTransferOperation.FormatImportSuccessOutput(path, true, false, true), StringComparison.Ordinal);
    }

    [Fact]
    public async Task AppRoutingOnlyLocalizesLabelsAndPreservesDeviceNamesAndPrivateData()
    {
        const string process = "PrivatePlayer";
        const string device = "Unknown command 'private' · Config updated.";
        var routing = new ApplicationRoutingOperations(
            (_, _, _, _) => Task.FromResult(new ApplicationRoutingInventory(
                new(true, false, "device-id"), [new() { Id = "device-id", Name = device }], 42)),
            (_, _, _, _, _) => throw new InvalidOperationException("Read-only test."));
        Task<CliExecutionResult> Read(params string[] flags)
        {
            Assert.True(CliCommand.TryParse(["app", "route", "get", "output", "--pid", "123", .. flags], out var command, out var error), error);
            return CliAppRoutingOperation.ExecuteAsync(command, routing, TestContext.Current.CancellationToken,
                resolveProcess: _ => new(123, process, 42));
        }

        using var english = CliLanguage.Use("en");
        var json = await Read("--json");
        var baseline = await Read();
        Assert.Equal(0, baseline.ExitCode);
        foreach (var locale in LocalizationService.Languages.Where(item => item.Code is not ("System" or "en")))
        {
            using var scope = CliLanguage.Use(locale.Code);
            Assert.Equal(json, await Read("--json"));
            var result = await Read();
            Assert.Equal(0, result.ExitCode);
            Assert.NotEqual(baseline.Output, result.Output);
            Assert.Contains(process, result.Output, StringComparison.Ordinal);
            Assert.Contains(device, result.Output, StringComparison.Ordinal);
            Assert.Contains(CliLanguage.Localization["Routing_Preference"], result.Output, StringComparison.Ordinal);
            Assert.DoesNotContain("private", (await Read("--redact")).Output, StringComparison.OrdinalIgnoreCase);
        }
    }
}
