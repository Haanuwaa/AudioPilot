using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.ViewModels;

[Trait(TestCategories.Execution, TestCategories.Pure)]
public sealed class MidiPortPresentationTests
{
    [Fact]
    public void OutputOnlyRefreshKeepsPickerAndRefreshesTheLocalizedSummary()
    {
        var ports = new MidiPortPresentation();
        var scan = new MidiPortScan([" Keys ", "keys", " ", "Pads"]);
        Assert.True(ports.Update(scan, new(["Out"]), null, out var selected));
        Assert.Equal("Keys", selected);
        var inputs = ports.Inputs;
        Assert.Equal(["Keys", "Pads"], inputs);
        Assert.False(ports.Update(scan, new([], "timeout"), "Pads", out selected));
        Assert.Same(inputs, ports.Inputs);
        Assert.Equal("Pads", selected);

        var language = new LocalizationService("fr");
        string physical = $"Keys, keys, Pads ({language["Ui_MidiPortFilteredTag"]})";
        string expected = language.FormatKey("Ui_MidiDetectedPorts", physical)
            + " " + language.FormatKey("Ui_MidiDetectedPortsBusyNote", 2)
            + Environment.NewLine + language["Ui_MidiOutputDiscoveryUnavailable"];
        Assert.Equal(expected, ports.Format(language, [], ["pad"], 2));
    }

    [Fact]
    public void RefreshKeepsAnExistingNameAndNeverRedirectsADisappearingSelection()
    {
        var ports = new MidiPortPresentation();
        ports.Update(new(["Keys", "Pads"]), default, null, out _);
        Assert.True(ports.Update(new(["New", "PADS"]), default, "Pads", out var selected));
        Assert.Equal("PADS", selected);
        Assert.True(ports.Update(new(["New"]), default, selected, out var removed));
        Assert.Null(removed);
        Assert.False(ports.CanAddRule("PADS", [], [], ignore: false));
        Assert.True(ports.Update(new(["New"], "timeout"), new(["Out"]), null, out _));
        Assert.Empty(ports.Inputs);
        var language = new LocalizationService("en");
        Assert.Equal(language["Ui_MidiDiscoveryUnavailable"] + Environment.NewLine + language.FormatKey("Ui_MidiOutputPorts", "Out"),
            ports.Format(language, [], [], 1));
    }

    [Fact]
    public void AnEmptyScanDoesNotRearmAutomaticSelectionAfterAControllerDisappears()
    {
        var ports = new MidiPortPresentation();
        ports.Update(new([]), default, null, out var selected);
        Assert.Null(selected);
        ports.Update(new(["Pads"]), default, null, out selected);
        Assert.Equal("Pads", selected);
        ports.Update(new([]), default, selected, out var missing);
        Assert.Null(missing);
        ports.Update(new(["Keys"]), default, missing, out var replacement);
        Assert.Null(replacement);
        Assert.False(ports.CanAddRule(replacement, [], [], ignore: true));
    }

    [Fact]
    public void RuleEligibilityRespectsExclusionPrecedenceAndPatternBoundaries()
    {
        var ports = new MidiPortPresentation();
        ports.Update(new(["Keys", "Bus 2", "Port, A"]), default, null, out _);
        Assert.False(ports.CanAddRule("Keys", ["KEYS"], [], ignore: false));
        Assert.True(ports.CanAddRule("Keys", ["KEYS"], [], ignore: true));
        Assert.False(ports.CanAddRule("Bus 2", [], ["bus"], ignore: false));
        Assert.False(ports.CanAddRule("Port, A", [], [], ignore: true));
        string[] full = [.. Enumerable.Range(1, MidiPortFilter.MaxPatterns).Select(i => $"Port {i}")];
        Assert.False(ports.CanAddRule("Keys", full, [], ignore: false));
    }
}
