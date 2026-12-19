using System.Xml.Linq;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Policy;

public sealed class KeyboardShortcutPolicyTests
{
    [Fact]
    public void MainWindow_DeclaresHelpTabsNewRoutineAndRoutineEditShortcuts()
    {
        XDocument document = LoadXaml("AudioPilot", "MainWindow.xaml");
        XElement[] bindings = GetKeyBindings(document);

        AssertKeyBinding(bindings, "F1", "ApplicationCommands.Help");
        for (int i = 1; i <= 4; i++)
        {
            string target = (i - 1).ToString(System.Globalization.CultureInfo.InvariantCulture);
            AssertKeyBinding(bindings, $"D{i}", "{Binding SelectSettingsTabCommand}", "Control", target);
            AssertKeyBinding(bindings, $"NumPad{i}", "{Binding SelectSettingsTabCommand}", "Control", target);
        }
        AssertKeyBinding(bindings, "N", "{Binding AddRoutineCommand}", "Control");

        XDocument routinesPanel = LoadXaml("AudioPilot", "Views", "RoutinesPanel.xaml");
        AssertKeyBinding(GetKeyBindings(routinesPanel), "Enter", "{Binding EditRoutineCommand}");
    }

    [Theory]
    [InlineData("PackagedAppPickerWindow.xaml")]
    [InlineData("RunningAppPickerWindow.xaml")]
    [InlineData("ListManagerWindow.xaml")]
    public void SearchableLists_DeclareSearchRefreshAndHelpShortcuts(string file)
    {
        XDocument document = LoadXaml("AudioPilot", "Windows", file);
        XElement[] bindings = GetKeyBindings(document);

        AssertKeyBinding(bindings, "F", "ApplicationCommands.Find", "Control");
        AssertKeyBinding(bindings, "F1", "ApplicationCommands.Help");
        AssertKeyBinding(bindings, "F5", "NavigationCommands.Refresh");
    }

    [Theory]
    [InlineData("DeviceVolumeCapWindow.xaml", "CapTextBox")]
    [InlineData("PauseDurationWindow.xaml", "Minutes")]
    public void NumericDialogs_DeclareInitialFocusOnWindowAndSupportConfirmAndCancel(string file, string field)
    {
        XDocument document = LoadXaml("AudioPilot", "Windows", file);
        Assert.Equal($"{{Binding ElementName={field}}}", GetAttribute(document.Root!, "FocusManager.FocusedElement"));
        Assert.Single(document.Descendants(), element => GetAttribute(element, "IsDefault") == "True");
        Assert.Single(document.Descendants(), element => GetAttribute(element, "IsCancel") == "True");
    }

    [Theory]
    [InlineData("RoutineEditorWindow.xaml")]
    [InlineData("RoutineTriggerEditorWindow.xaml")]
    public void RoutineEditors_DeclareHelpShortcut(string file)
    {
        XDocument document = LoadXaml("AudioPilot", "Windows", file);

        AssertKeyBinding(GetKeyBindings(document), "F1", "ApplicationCommands.Help");
    }

    [Fact]
    public void SecondaryWindows_DeclareHelpAndRefreshShortcuts()
    {
        AssertKeyBinding(GetKeyBindings(LoadXaml("AudioPilot", "Windows", "AboutWindow.xaml")), "F1", "ApplicationCommands.Help");
        AssertKeyBinding(GetKeyBindings(LoadXaml("AudioPilot", "Windows", "DeviceVolumeCapWindow.xaml")), "F1", "ApplicationCommands.Help");
        AssertKeyBinding(GetKeyBindings(LoadXaml("AudioPilot", "Windows", "QuickMixerWindow.xaml")), "F1", "ApplicationCommands.Help");
        AssertKeyBinding(GetKeyBindings(LoadXaml("AudioPilot", "Windows", "QuickDevicePickerWindow.xaml")), "F1", "ApplicationCommands.Help");

        XElement[] diagnosticsBindings = GetKeyBindings(LoadXaml("AudioPilot", "Windows", "DiagnosticsWindow.xaml"));
        AssertKeyBinding(diagnosticsBindings, "F1", "ApplicationCommands.Help");
        AssertKeyBinding(diagnosticsBindings, "F5", "NavigationCommands.Refresh");
    }

    private static void AssertKeyBinding(
        IEnumerable<XElement> bindings,
        string key,
        string command,
        string? modifiers = null,
        string? commandParameter = null)
    {
        Assert.Contains(
            bindings,
            binding =>
                GetAttribute(binding, "Key") == key &&
                GetAttribute(binding, "Command") == command &&
                GetAttribute(binding, "Modifiers") == modifiers &&
                GetAttribute(binding, "CommandParameter") == commandParameter);
    }

    private static XElement[] GetKeyBindings(XDocument document)
    {
        return
        [
            .. document.Descendants().Where(static element => element.Name.LocalName == "KeyBinding"),
        ];
    }

    private static string? GetAttribute(XElement element, string name)
    {
        return element.Attributes().SingleOrDefault(attribute => attribute.Name.LocalName == name)?.Value;
    }

    private static XDocument LoadXaml(params string[] pathParts)
    {
        return XDocument.Load(Path.Combine([TestRepository.Root, .. pathParts]));
    }
}
