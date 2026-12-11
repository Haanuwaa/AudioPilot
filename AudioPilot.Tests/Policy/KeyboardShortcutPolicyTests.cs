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
        AssertKeyBinding(bindings, "D1", "{Binding SelectSettingsTabCommand}", "Control", "0");
        AssertKeyBinding(bindings, "D2", "{Binding SelectSettingsTabCommand}", "Control", "1");
        AssertKeyBinding(bindings, "D3", "{Binding SelectSettingsTabCommand}", "Control", "2");
        AssertKeyBinding(bindings, "D4", "{Binding SelectSettingsTabCommand}", "Control", "3");
        AssertKeyBinding(bindings, "N", "{Binding AddRoutineCommand}", "Control");

        XDocument routinesPanel = LoadXaml("AudioPilot", "Views", "RoutinesPanel.xaml");
        AssertKeyBinding(GetKeyBindings(routinesPanel), "Enter", "{Binding EditRoutineCommand}");
    }

    [Fact]
    public void PackagedAppPicker_DeclaresSearchAndHelpShortcuts()
    {
        XDocument document = LoadXaml("AudioPilot", "Windows", "PackagedAppPickerWindow.xaml");
        XElement[] bindings = GetKeyBindings(document);

        AssertKeyBinding(bindings, "F", "ApplicationCommands.Find", "Control");
        AssertKeyBinding(bindings, "F1", "ApplicationCommands.Help");
    }

    [Fact]
    public void RoutineEditor_DeclaresHelpShortcut()
    {
        XDocument document = LoadXaml("AudioPilot", "Windows", "RoutineEditorWindow.xaml");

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
