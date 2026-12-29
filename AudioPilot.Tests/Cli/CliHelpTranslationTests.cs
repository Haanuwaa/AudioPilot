using AudioPilot.Cli;
using AudioPilot.Localization;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Cli;

[Trait(TestCategories.Execution, TestCategories.Pure)]
public sealed class CliHelpTranslationTests
{
    [Fact]
    public void AllLanguagesTranslateHelpAndKeepSyntaxExamplesAndGeneratedReferenceInvariant()
    {
        using var english = CliLanguage.Use("en");
        string overview = CliCommand.GetHelpText(null);
        string usage = CliCommand.UsageText;
        Assert.Contains("--lang <code>", usage, StringComparison.Ordinal);
        var topics = CliCommandHelpMetadata.Topics.ToDictionary(topic => topic, CliCommand.GetHelpText);
        string reference = CliDocumentationMarkdownGenerator.GenerateCommandsSection();

        foreach (var language in LocalizationService.Languages.Where(language => language.Code is not ("en" or "System")))
        {
            using var scope = CliLanguage.Use(language.Code);
            string localized = CliCommand.GetHelpText(null);
            Assert.NotEqual(overview, localized);
            Assert.Contains("--lang <code>", localized, StringComparison.Ordinal);
            Assert.Contains("--redact", localized, StringComparison.Ordinal);
            Assert.Contains("help all", localized, StringComparison.Ordinal);
            Assert.Equal(CommandLines(overview), CommandLines(localized));

            string all = CliCommand.GetHelpText("all");
            Assert.NotEqual(usage, all);
            Assert.Contains("--lang <code>", all, StringComparison.Ordinal);
            Assert.Contains("zh-Hant", all, StringComparison.Ordinal);
            Assert.Contains("update status", string.Join(' ', CliCommand.GetHelpText("update").Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries)), StringComparison.Ordinal);
            string volume = CliLanguage.Reference!.GetString("notes.volume")!;
            Assert.Contains("output", volume, StringComparison.Ordinal);
            Assert.Contains("input", volume, StringComparison.Ordinal);
            string target = CliLanguage.Reference!.GetString("notes.target")!;
            Assert.Contains("target mute output", target, StringComparison.Ordinal);
            Assert.Contains("mute output", target.Replace("target mute output", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
            Assert.Contains("target mute input", target, StringComparison.Ordinal);
            Assert.Contains("mute input", target.Replace("target mute input", string.Empty, StringComparison.Ordinal), StringComparison.Ordinal);
            string watch = CliCommand.GetHelpText("watch");
            Assert.Contains("snapshot", watch, StringComparison.Ordinal);
            Assert.Contains("--events", watch, StringComparison.Ordinal);
            Assert.Contains("--redact", watch, StringComparison.Ordinal);
            Assert.Contains("Ctrl+C", watch, StringComparison.Ordinal);
            Assert.Equal(CommandLines(usage), CommandLines(all));
            Assert.Equal(usage, CliCommand.UsageText);
            Assert.Equal(reference, CliDocumentationMarkdownGenerator.GenerateCommandsSection());
            foreach ((string topic, string original) in topics)
            {
                string help = CliCommand.GetHelpText(topic);
                string summary = help.Split('\n')[1].Trim();
                Assert.NotEmpty(summary);
                Assert.NotEqual(original.Split('\n')[1].Trim(), summary);
                Assert.Contains($"  {topic,-12} {summary}", localized, StringComparison.Ordinal);
                Assert.Contains("  - ", help, StringComparison.Ordinal);
                Assert.Equal(CommandLines(original), CommandLines(help));
                Assert.True(CliCommandHelpMetadata.TryGetUsageLinesForTopic(topic, out var syntax));
                Assert.True(CommandLines(help).Length > syntax!.Count, topic);
            }
        }

        Assert.Equal(overview, CliCommand.GetHelpText(null));
    }

    [Theory]
    [InlineData("help statuz", "status")]
    [InlineData("help exiit", "exit")]
    [InlineData("help aall", "all")]
    [InlineData("media opne", "open")]
    public void TypoSuggestionsIncludeCommandsAndHelpAliases(string input, string expected)
    {
        Assert.False(CliCommand.TryParse(input.Split(' '), out _, out var error));
        Assert.Contains($"Did you mean '{expected}'?", error, StringComparison.Ordinal);
    }

    private static string[] CommandLines(string help) =>
        [.. help.Split('\n', StringSplitOptions.TrimEntries).Where(line => line.StartsWith("AudioPilot.Cli.exe ", StringComparison.Ordinal))];
}
