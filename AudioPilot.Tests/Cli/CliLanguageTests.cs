using System.Globalization;
using System.Text.Json.Nodes;
using AudioPilot.Cli;
using AudioPilot.Localization;
using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.TestDoubles;

namespace AudioPilot.Tests.Cli;

[Trait(TestCategories.Execution, TestCategories.Pure)]
public sealed class CliLanguageTests
{
    [Theory]
    [InlineData(true, "status", "uk", 1)]
    [InlineData(false, "status", "en", 0)]
    [InlineData(true, "status --json", "en", 0)]
    [InlineData(true, "status --json --lang hi", "en", 0)]
    [InlineData(true, "status --lang en", "en", 0)]
    [InlineData(false, "help --lang ZH-HANT", "zh-Hant", 0)]
    [InlineData(false, "watch help --LANG system", "System", 0)]
    [InlineData(false, "media play --require-running --lang hi", "hi", 0)]
    [InlineData(false, "routine get night--lang", "en", 0)]
    public void SelectionKeepsDataAndAvoidsReadingUnneededProfiles(bool interactive, string line, string expected, int reads)
    {
        string[] args = line.Split(' ');
        int calls = 0;
        Assert.True(CliLanguage.TrySelect(ref args, interactive, () => { calls++; return "uk"; }, out string actual));
        Assert.Equal(reads, calls);
        Assert.Equal(expected, actual);
        int suffix = line.IndexOf(" --lang ", StringComparison.OrdinalIgnoreCase);
        Assert.Equal(suffix < 0 ? line : line[..suffix], string.Join(' ', args));
    }

    [Fact]
    public async Task ConcurrentLanguagesAndNestedScopesNeverChangeDesktopCulture()
    {
        var culture = CultureInfo.CurrentCulture;
        var uiCulture = CultureInfo.CurrentUICulture;
        string desktop = LocalizationService.Default.EffectiveLanguage;
        await Task.WhenAll(LocalizationService.Languages.Skip(1).Select(async option =>
        {
            using var scope = CliLanguage.Use(option.Code);
            await Task.Yield();
            Assert.Equal(option.Code, CliLanguage.Code);
            using (CliLanguage.Use("en"))
            {
                Assert.Equal("en", CliLanguage.Code);
                await Task.Yield();
            }
            Assert.Equal(option.Code, CliLanguage.Code);
            Assert.Same(culture, CultureInfo.CurrentCulture);
            Assert.Same(uiCulture, CultureInfo.CurrentUICulture);
        }));
        Assert.Equal("en", CliLanguage.Code);
        Assert.Equal(desktop, LocalizationService.Default.EffectiveLanguage);
    }

    [Fact]
    public void AllLanguagesDescribeEveryKeyWithoutChangingJsonOrMetadata()
    {
        foreach ((string kind, IReadOnlyList<CliKeyMetadata> details) in new[]
        {
            ("config", CliConfigManager.GetKeyMetadata()), ("runtime", CliRuntimeManager.GetKeyMetadata()),
        })
        {
            string[] keys = [.. details.Select(key => key.Key)];
            string json = CliOutputFormatter.FormatSupportedKeyList(kind, keys, true);
            foreach (var option in LocalizationService.Languages.Skip(1))
            {
                using var scope = CliLanguage.Use(option.Code);
                Assert.Equal(json, CliOutputFormatter.FormatSupportedKeyList(kind, keys, true));
                string display = CliOutputFormatter.FormatSupportedKeyList(kind, keys, false);
                foreach (var detail in details)
                {
                    string text = CliKeyMetadataFactory.DescribeForDisplay(detail);
                    Assert.Contains(detail.Key, display, StringComparison.Ordinal);
                    Assert.Contains(text, display, StringComparison.Ordinal);
                    Assert.DoesNotContain("Text unavailable.", text, StringComparison.Ordinal);
                    Assert.DoesNotContain("{0", text, StringComparison.Ordinal);
                    if (option.Code != "en")
                        Assert.True(detail.Description != text, $"{option.Code}: {detail.Key}");
                }
            }
        }
    }

    [Fact]
    public void PipeValidatesLanguageAndOmitsItForAutomation()
    {
        var command = new CliCommand { Action = CliAction.Status };
        string original = command.ToPipePayload();
        Assert.DoesNotContain("language", original, StringComparison.Ordinal);
        using var scope = CliLanguage.Use("hi");
        Assert.True(CliCommand.TryFromPipePayload(original, out var previous));
        Assert.Null(previous.Language);
        string localized = command.ToPipePayload();
        Assert.True(CliCommand.TryFromPipePayload(localized, out var parsed));
        Assert.Equal("hi", parsed.Language);
        Assert.DoesNotContain("language", new CliCommand { Action = CliAction.Status, JsonOutput = true }.ToPipePayload(), StringComparison.Ordinal);
        JsonObject bad = JsonNode.Parse(localized)!.AsObject();
        bad["language"] = "../hi";
        Assert.False(CliCommand.TryFromPipePayload(bad.ToJsonString(), out _));

        JsonObject native = JsonNode.Parse(CliCommand.ToArgvPipePayload(["status"]))!.AsObject();
        native["language"] = "App";
        Assert.True(CliCommand.TryFromPipePayload(native.ToJsonString(), out var interactive));
        Assert.Equal(LocalizationService.Default.EffectiveLanguage, interactive.Language);
        native["language"] = "invalid";
        Assert.False(CliCommand.TryFromPipePayload(native.ToJsonString(), out _));
    }

    [Fact]
    public async Task ForwardedRequestRendersInTheClientLanguageThenRestoresTheOuterScope()
    {
        string request;
        var list = new CliCommand { Action = CliAction.RuntimeList };
        string expected;
        using (CliLanguage.Use("uk"))
        {
            request = list.ToPipePayload();
            expected = CliOutputFormatter.FormatSupportedKeyList("runtime", CliRuntimeManager.GetKnownKeys(), false);
        }
        Assert.True(CliCommand.TryFromPipePayload(request, out var forwarded));
        using var outer = CliLanguage.Use("hi");
        var result = await CliCommandExecutor.ExecuteAsync(forwarded, new FakeRuntime());
        Assert.Equal(0, result.ExitCode);
        Assert.Equal(expected, result.Output);
        Assert.Equal("hi", CliLanguage.Code);
    }

    [Theory]
    [InlineData("open")]
    [InlineData("mix")]
    [InlineData("target")]
    [InlineData("browser")]
    [InlineData("watch")]
    public void InvalidCommandsGiveOneHelpHintInEachLanguage(string topic)
    {
        Assert.Equal(topic, CliHostUtilities.InferHelpTopic([topic]));
        foreach (var option in LocalizationService.Languages.Skip(1))
        {
            using var scope = CliLanguage.Use(option.Code);
            using var writer = new StringWriter();
            CliHostUtilities.WriteCliError(writer, 2, "invalid-usage", $"Invalid command. See help {topic}.",
                false, false, topic, "AudioPilot.Cli.exe");
            string output = writer.ToString();
            Assert.Contains($"AudioPilot.Cli.exe help {topic}", output, StringComparison.Ordinal);
            Assert.Equal(output.IndexOf("help " + topic, StringComparison.Ordinal), output.LastIndexOf("help " + topic, StringComparison.Ordinal));
        }
    }

    [Theory]
    [InlineData("bash")]
    [InlineData("powershell")]
    public void CompletionUsesInvariantSyntaxAndRegisteredLanguages(string shell)
    {
        var script = CliShellCompletionGenerator.GetScript(shell);
        using var scope = CliLanguage.Use("tr");
        Assert.Equal(script, CliShellCompletionGenerator.GetScript(shell));
        Assert.Contains("--lang", script, StringComparison.Ordinal);
        Assert.Contains("zh-Hant", script, StringComparison.Ordinal);
        Assert.Contains("pt-BR", script, StringComparison.Ordinal);
    }
}
