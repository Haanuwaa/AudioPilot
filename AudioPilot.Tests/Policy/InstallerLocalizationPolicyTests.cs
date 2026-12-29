using System.Text.RegularExpressions;
using System.Xml.Linq;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Policy;

public sealed partial class InstallerLocalizationPolicyTests
{
    [Theory]
    [InlineData("es-ES", "3082")]
    [InlineData("pt-BR", "1046")]
    [InlineData("de-DE", "1031")]
    [InlineData("fr-FR", "1036")]
    [InlineData("zh-CN", "2052")]
    [InlineData("ru-RU", "1049")]
    [InlineData("ja-JP", "1041")]
    [InlineData("ar-SA", "1025")]
    [InlineData("it-IT", "1040")]
    [InlineData("ko-KR", "1042")]
    [InlineData("tr-TR", "1055")]
    [InlineData("pl-PL", "1045")]
    [InlineData("zh-TW", "1028")]
    [InlineData("th-TH", "1054")]
    [InlineData("hi-IN", "1081")]
    [InlineData("id-ID", "1057")]
    [InlineData("uk-UA", "1058")]
    public void InstallerLocalizationFiles_HaveIdenticalKeysAndCoverAllCustomPackageWxsReferences(string culture, string languageId)
    {
        string installerRoot = Path.Combine(TestRepository.Root, "AudioPilot.Installer");
        XDocument enDoc = XDocument.Load(Path.Combine(installerRoot, "Localization", "en-US.wxl"));
        XDocument localized = XDocument.Load(Path.Combine(installerRoot, "Localization", culture + ".wxl"));

        HashSet<string> enKeys = [.. enDoc.Descendants().Where(e => e.Name.LocalName == "String").Select(e => (string)e.Attribute("Id")!)];
        HashSet<string> localizedKeys = [.. localized.Descendants().Where(e => e.Name.LocalName == "String").Select(e => (string)e.Attribute("Id")!)];

        Assert.NotEmpty(enKeys);
        Assert.Equal(enKeys, localizedKeys);

        // The wizard only selects the program folder. Keep the command-line override visible in error 25001.
        foreach (XDocument catalog in new[] { enDoc, localized })
        {
            string guidance = catalog.Descendants().Single(e => (string?)e.Attribute("Id") == "InvalidDataFolder").Attribute("Value")!.Value;
            Assert.Contains("AUDIOPILOT_DATA_FOLDER", guidance, StringComparison.Ordinal);
            Assert.DoesNotContain("[AUDIOPILOT_DATA_FOLDER]", guidance, StringComparison.Ordinal);
        }

        string packageWxs = File.ReadAllText(Path.Combine(installerRoot, "Package.wxs"));
        foreach (Match match in WixLocReferenceRegex().Matches(packageWxs))
        {
            string key = match.Groups[1].Value;
            if (key.StartsWith("WixUI", StringComparison.Ordinal))
            {
                continue;
            }

            Assert.Contains(key, enKeys);
            Assert.Contains(key, localizedKeys);
        }

        // Both localization files must declare Culture explicitly so WiX resolves WixToolset.UI.wixext strings.
        Assert.Equal("en-US", (string?)enDoc.Root?.Attribute("Culture"));
        Assert.Equal(culture, (string?)localized.Root?.Attribute("Culture"));
        Assert.Equal("1033", enDoc.Descendants().Single(e => e.Name.LocalName == "String" && (string?)e.Attribute("Id") == "Language").Attribute("Value")?.Value);
        Assert.Equal(languageId, localized.Descendants().Single(e => e.Name.LocalName == "String" && (string?)e.Attribute("Id") == "Language").Attribute("Value")?.Value);
    }

    [GeneratedRegex(@"!\(loc\.([A-Za-z0-9_]+)\)")]
    private static partial Regex WixLocReferenceRegex();
}
