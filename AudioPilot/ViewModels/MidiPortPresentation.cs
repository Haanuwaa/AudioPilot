using AudioPilot.Localization;
using AudioPilot.Models;

namespace AudioPilot.ViewModels;

/// <summary>Keeps physical ports for the summary and distinct names for the filter picker.</summary>
internal sealed class MidiPortPresentation
{
    private string[]? _ports;
    private bool _failed;
    private bool _hasOfferedSelection;
    private MidiPortScan _outputs;

    internal bool HasScan => _ports != null;
    internal IReadOnlyList<string> Inputs { get; private set; } = [];

    // An output-only refresh must update the summary without rebinding the input picker.
    internal bool Update(MidiPortScan inputs, MidiPortScan outputs, string? selected, out string? nextSelection)
    {
        _outputs = outputs;
        string[] ports = [.. inputs.Ports.Where(static name => !string.IsNullOrWhiteSpace(name)).Select(static name => name.Trim())];
        bool failed = inputs.Error != null;
        if (_ports != null && _failed == failed && _ports.AsSpan().SequenceEqual(ports))
        {
            nextSelection = selected;
            return false;
        }

        _failed = failed;
        _ports = ports;
        Inputs = failed ? [] : ports.Distinct(StringComparer.OrdinalIgnoreCase).ToArray();
        // Only the first nonempty scan can choose a default. A disconnect or failed scan
        // must not redirect a pending Include or Ignore action to another controller.
        if (!_hasOfferedSelection && Inputs.Count > 0)
        {
            _hasOfferedSelection = true;
            nextSelection = Inputs[0];
        }
        else
        {
            nextSelection = Inputs.FirstOrDefault(p => string.Equals(p, selected, StringComparison.OrdinalIgnoreCase));
        }
        return true;
    }

    internal bool CanAddRule(string? port, IReadOnlyList<string> included, IReadOnlyList<string> excluded, bool ignore)
    {
        var rules = ignore ? excluded : included;
        return port is { Length: > 0 and <= MidiPortFilter.MaxPatternLength } &&
            !port.AsSpan().ContainsAny(',', '\r', '\n') && rules.Count < MidiPortFilter.MaxPatterns &&
            Inputs.Contains(port, StringComparer.Ordinal) &&
            !rules.Contains(port, StringComparer.OrdinalIgnoreCase) &&
            MidiPortFilter.ShouldOpenPort(port, null, excluded);
    }

    internal string Format(LocalizationService language, IReadOnlyList<string> included, IReadOnlyList<string> excluded, int busyPorts)
    {
        if (_ports == null) return string.Empty;

        string summary;
        if (_failed)
        {
            summary = language["Ui_MidiDiscoveryUnavailable"];
        }
        else if (_ports.Length == 0)
        {
            summary = language["Ui_MidiNoPortsDetected"];
        }
        else
        {
            string filteredTag = language["Ui_MidiPortFilteredTag"];
            string formattedPorts = string.Join(", ", _ports.Select(port => MidiPortFilter.ShouldOpenPort(port, included, excluded)
                ? port
                : $"{port} ({filteredTag})"));
            summary = language.FormatKey("Ui_MidiDetectedPorts", formattedPorts);
            if (busyPorts > 0)
                summary += " " + language.FormatKey("Ui_MidiDetectedPortsBusyNote", busyPorts);
        }

        if (_outputs.Ports is { Count: > 0 } outputs)
            summary += Environment.NewLine + language.FormatKey("Ui_MidiOutputPorts", string.Join(", ", outputs));
        if (_outputs.Error != null)
            summary += Environment.NewLine + language["Ui_MidiOutputDiscoveryUnavailable"];
        return summary;
    }
}
