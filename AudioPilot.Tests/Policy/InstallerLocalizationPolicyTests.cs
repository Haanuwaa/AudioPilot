using System.Text.RegularExpressions;
using System.Xml.Linq;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Policy;

public sealed partial class InstallerLocalizationPolicyTests
{
    [Fact]
    public void InstallerLocalizationFiles_HaveIdenticalKeysAndCoverAllCustomPackageWxsReferences()
    {
        string installerRoot = Path.Combine(TestRepository.Root, "AudioPilot.Installer");
        XDocument enDoc = XDocument.Load(Path.Combine(installerRoot, "Localization", "en-US.wxl"));
        XDocument esDoc = XDocument.Load(Path.Combine(installerRoot, "Localization", "es-ES.wxl"));

        HashSet<string> enKeys = [.. enDoc.Descendants().Where(e => e.Name.LocalName == "String").Select(e => (string)e.Attribute("Id")!)];
        HashSet<string> esKeys = [.. esDoc.Descendants().Where(e => e.Name.LocalName == "String").Select(e => (string)e.Attribute("Id")!)];

        Assert.NotEmpty(enKeys);
        Assert.Equal(enKeys, esKeys);

        string packageWxs = File.ReadAllText(Path.Combine(installerRoot, "Package.wxs"));
        foreach (Match match in WixLocReferenceRegex().Matches(packageWxs))
        {
            string key = match.Groups[1].Value;
            if (key.StartsWith("WixUI", StringComparison.Ordinal))
            {
                continue;
            }

            Assert.Contains(key, enKeys);
            Assert.Contains(key, esKeys);
        }

        // Both localization files must declare Culture explicitly so WiX resolves WixToolset.UI.wixext strings.
        Assert.Equal("en-US", (string?)enDoc.Root?.Attribute("Culture"));
        Assert.Equal("es-ES", (string?)esDoc.Root?.Attribute("Culture"));
        Assert.Equal("1033", enDoc.Descendants().Single(e => e.Name.LocalName == "String" && (string?)e.Attribute("Id") == "Language").Attribute("Value")?.Value);
        Assert.Equal("3082", esDoc.Descendants().Single(e => e.Name.LocalName == "String" && (string?)e.Attribute("Id") == "Language").Attribute("Value")?.Value);
    }

    [GeneratedRegex(@"!\(loc\.([A-Za-z0-9_]+)\)")]
    private static partial Regex WixLocReferenceRegex();
}
