using System.Text.Json.Nodes;
using System.Xml.Linq;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Policy;

public sealed class ReadmeTextPolicyTests
{
    [Fact]
    public void ThirdPartyNotices_CoverLockedAppAndCliDependencies()
    {
        string repositoryRoot = TestRepository.Root;
        string notices = File.ReadAllText(Path.Combine(repositoryRoot, "THIRD-PARTY-NOTICES.txt"));
        foreach (string project in new[] { "AudioPilot", "AudioPilot.Core", "AudioPilot.Ui.Shared", "AudioPilot.CliHost", "AudioPilot.WinRT" })
        {
            JsonObject dependencies = (JsonObject)JsonNode.Parse(File.ReadAllText(Path.Combine(repositoryRoot, project, "packages.lock.json")))!["dependencies"]!;
            foreach (var package in dependencies.SelectMany(target => target.Value!.AsObject()))
            {
                if (package.Value!["resolved"]?.GetValue<string>() is string version)
                {
                    Assert.Contains($"Component: {package.Key}/{version}", notices, StringComparison.Ordinal);
                }
            }
        }
    }

    [Fact]
    public void ReleaseMetadata_UsesVersionPropsAndMatchesChangelog()
    {
        string repositoryRoot = TestRepository.Root;
        XDocument versionDocument = XDocument.Load(Path.Combine(repositoryRoot, "Version.props"));
        string version = GetProperty(versionDocument, "AudioPilotVersion");
        string releaseDate = GetProperty(versionDocument, "AudioPilotReleaseDate");
        string changelog = File.ReadAllText(Path.Combine(repositoryRoot, "docs", "CHANGELOG.md"));

        Assert.True(DateOnly.TryParseExact(releaseDate, "yyyy-MM-dd", out _));
        Assert.Contains($"## [{version}] - {releaseDate}", changelog, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadmeText_IsGeneratedForBuildAndPublishOutputs()
    {
        string repositoryRoot = TestRepository.Root;
        string project = File.ReadAllText(Path.Combine(repositoryRoot, "AudioPilot", "AudioPilot.csproj"));

        Assert.Contains("Name=\"GenerateReadmeText\"", project, StringComparison.Ordinal);
        Assert.Contains("BeforeTargets=\"PrepareForBuild\"", project, StringComparison.Ordinal);
        Assert.Contains("README.template.txt", project, StringComparison.Ordinal);
        Assert.Contains("Include=\"$(IntermediateOutputPath)README.txt\"", project, StringComparison.Ordinal);
        Assert.Contains("CopyToOutputDirectory=\"PreserveNewest\"", project, StringComparison.Ordinal);
        Assert.Contains("CopyToPublishDirectory=\"PreserveNewest\"", project, StringComparison.Ordinal);
    }

    [Fact]
    public void ReadmeText_ListsEveryCurrentGlobalHotkeyActionAndDefaultBinding()
    {
        IReadOnlyList<string> lines = ReadReadmeLines();
        var defaults = new Settings();

        static string FormatDefaultBinding(string binding) => string.IsNullOrWhiteSpace(binding)
            ? "Unassigned"
            : HotkeyDisplayFormatter.FormatCompact(binding);

        string seekSteps = defaults.Hotkeys.Media.SeekCycleSteps.Replace(";", ",", StringComparison.Ordinal);
        string[] expectedLines =
        [
            $"- Show or hide AudioPilot: {FormatDefaultBinding(defaults.Hotkeys.App.ToggleAppVisibility)}",
            $"- Show audio status: {FormatDefaultBinding(defaults.Hotkeys.App.ShowAudioStatus)}",
            $"- Device picker: {FormatDefaultBinding(defaults.Hotkeys.App.QuickDevicePicker)} (choose from saved switch orders or all available devices)",
            $"- Quick Mixer: {FormatDefaultBinding(defaults.Hotkeys.App.VolumeMixer)} (also available from the taskbar Jump List)",
            "- Switch to next output device: Unassigned",
            "- Switch to previous output device: Unassigned",
            "- Switch to next input device: Unassigned",
            "- Switch to previous input device: Unassigned",
            $"- Show current track: {FormatDefaultBinding(defaults.Hotkeys.Media.ShowCurrentTrack)}",
            $"- Now playing: {FormatDefaultBinding(defaults.Hotkeys.Media.NowPlaying)}",
            $"- Cycle media player: {FormatDefaultBinding(defaults.Hotkeys.Media.CyclePlayer)} (changes the target for this session)",
            $"- Cycle seek step: {FormatDefaultBinding(defaults.Hotkeys.Media.CycleSeekStep)} (session only, default steps {seekSteps})",
            $"- Play or pause media: {FormatDefaultBinding(defaults.Hotkeys.Media.PlayPause)}",
            $"- Next track: {FormatDefaultBinding(defaults.Hotkeys.Media.NextTrack)}",
            $"- Previous track: {FormatDefaultBinding(defaults.Hotkeys.Media.PreviousTrack)}",
            $"- Seek forward or backward: Unassigned (shared step defaults to {defaults.Hotkeys.Media.SeekStepSeconds} seconds)",
            "- Mute or unmute input: Unassigned",
            "- Mute or unmute output: Unassigned",
            "- Deafen or undeafen: Unassigned",
            "- Toggle Listen to this device: Unassigned",
            "- Raise output volume: Unassigned",
            "- Lower output volume: Unassigned",
            "- Raise input volume: Unassigned",
            "- Lower input volume: Unassigned",
            $"- Raise or lower foreground app volume: Unassigned (step defaults to {defaults.Hotkeys.Volume.ForegroundVolumeStepPercent} percentage points)",
            "- Mute or unmute foreground app: Unassigned",
            "- Push-to-talk: Off and unassigned (mute between presses when enabled)",
            "- Hold-to-mute: Unassigned (restore the previous microphone mute state on release)",
            "- Run a routine: Optional individual hotkey, or a shared hotkey for a named cycle group",
        ];

        foreach (string expectedLine in expectedLines)
        {
            Assert.Contains(expectedLine, lines);
        }
    }

    [Fact]
    public void ReadmeText_ExplainsFriendlyDisplayNamesWithoutChangingCanonicalConfiguration()
    {
        IReadOnlyList<string> lines = ReadReadmeLines();

        Assert.Contains(
            "Display labels use familiar key names such as Num *, Num +, Enter, Page Up, Backspace, Print Screen, and Next Track. Runtime punctuation, number-row, international-key, and numpad-decimal labels follow the active Windows keyboard layout; saved and CLI values remain canonical.",
            lines);
    }

    [Fact]
    public void ReadmeText_ListsImplementedInWindowKeyboardCommands()
    {
        IReadOnlyList<string> lines = ReadReadmeLines();
        string[] expectedGestures =
        [
            "- F1:",
            "- Ctrl+1, Ctrl+2, Ctrl+3, or Ctrl+4:",
            "- Esc:",
            "- Ctrl+Tab:",
            "- Ctrl+S:",
            "- Ctrl+N:",
            "- Ctrl+P:",
            "- Enter on the focused routine list:",
            "- Ctrl+F in a searchable picker:",
            "- F5:",
            "- Ctrl+A:",
            "- Ctrl+W or Delete:",
            "- Alt+Up or Alt+Down:",
            "- Left or Right:",
            "- Space:",
            "- Delete:",
            "- Shift+F10 or the Menu key:",
            "- Enter or Esc in an editor or picker:",
        ];

        foreach (string gesture in expectedGestures)
        {
            Assert.Contains(lines, line => line.StartsWith(gesture, StringComparison.Ordinal));
        }
    }

    private static string[] ReadReadmeLines()
    {
        string templatePath = Path.Combine(TestRepository.Root, "packaging", "README.template.txt");
        return File.ReadAllLines(templatePath);
    }

    private static string GetProperty(XDocument document, string propertyName)
    {
        return document
            .Descendants()
            .Single(element => element.Name.LocalName == propertyName)
            .Value;
    }
}
