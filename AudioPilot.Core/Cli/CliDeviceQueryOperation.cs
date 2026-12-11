using AudioPilot.Coordinators;
using AudioPilot.Models;

namespace AudioPilot.Cli;

/// <summary>Shared CLI device, cycle, validation, and switch-preview queries used by GUI and headless runtimes.</summary>
internal static class CliDeviceQueryOperation
{
    internal static string GetDeviceList(bool output, IReadOnlyList<CycleDevice> activeDevices, bool jsonOutput, bool redactOutput) =>
        CliOutputFormatter.FormatDeviceList(output ? "output" : "input", activeDevices, jsonOutput, redactOutput);

    internal static string GetMidiPortList(
        IReadOnlyList<string> portNames,
        HotkeysMidiSettings? midiSettings,
        bool jsonOutput,
        bool redactOutput) =>
        CliOutputFormatter.FormatMidiPortList(
            portNames,
            midiSettings?.IncludedPorts,
            midiSettings?.ExcludedPorts,
            jsonOutput,
            redactOutput);

    internal static (bool Found, string Output) GetDevice(
        bool output,
        IReadOnlyList<CycleDevice> activeDevices,
        string selector,
        bool jsonOutput,
        bool redactOutput)
    {
        string kind = output ? "output" : "input";
        CliDeviceSelectorResolution resolution = CliDeviceSelectorResolver.ResolveExact(activeDevices, selector);
        if (resolution.Success && resolution.Device != null)
        {
            return (true, CliOutputFormatter.FormatDeviceGetResult(kind, resolution.Device, jsonOutput, redactOutput));
        }

        string message = resolution.Ambiguous
            ? CliDeviceSelectorResolver.BuildAmbiguousMessage(kind, resolution.Selector, resolution.Matches)
            : CliDeviceSelectorResolver.BuildNotFoundMessage(kind, resolution.Selector);
        return (false, CliOutputFormatter.FormatDeviceGetError(kind, resolution.Ambiguous ? "device-selector-ambiguous" : "device-not-found", message, jsonOutput, redactOutput));
    }

    internal static (bool Found, string Output) FindDevices(
        bool output,
        IReadOnlyList<CycleDevice> activeDevices,
        string query,
        bool jsonOutput,
        bool redactOutput)
    {
        string kind = output ? "output" : "input";
        IReadOnlyList<CycleDevice> matches = CliDeviceSelectorResolver.FindMatches(activeDevices, query);
        return (matches.Count > 0, CliOutputFormatter.FormatDeviceFindResult(kind, query, matches, jsonOutput, redactOutput));
    }

    internal static string GetCycle(bool output, IReadOnlyList<CycleDevice> cycleDevices, bool jsonOutput, bool redactOutput) =>
        CliOutputFormatter.FormatCycleList(output ? "output" : "input", cycleDevices, jsonOutput, redactOutput);

    internal static (bool IsValid, string Output) GetCycleValidation(
        bool output,
        IReadOnlyList<CycleDevice> cycleDevices,
        IReadOnlyList<CycleDevice> activeDevices,
        bool jsonOutput,
        bool redactOutput)
    {
        string kind = output ? "output" : "input";
        var result = SettingsValidationService.ValidateCycle(cycleDevices, activeDevices);
        string formatted = CliOutputFormatter.FormatCycleValidation(kind, result.DuplicateDeviceNames, result.DisconnectedDeviceNames, jsonOutput, redactOutput);
        return (result.IsValid, formatted);
    }

    internal static (bool CanSwitch, string Output) GetCycleTest(
        bool output,
        IReadOnlyList<CycleDevice> cycleDevices,
        IReadOnlyList<CycleDevice> activeDevices,
        bool hasDefaultInputDevice,
        bool jsonOutput,
        bool redactOutput)
    {
        string kind = output ? "output" : "input";
        var preflight = SettingsValidationService.EvaluateCycleSwitchPreflight(
            cycleDevices,
            activeDevices,
            hasDefaultInputDevice: hasDefaultInputDevice,
            output);

        return (
            preflight.CanSwitch,
            CliOutputFormatter.FormatCycleTest(
                kind,
                preflight.ConfiguredCount,
                preflight.ConnectedConfiguredCount,
                preflight.HasDefaultInputDevice,
                preflight.Reasons,
                jsonOutput,
                redactOutput));
    }

    internal static (bool CanSwitch, string Output) PreviewSwitch(
        bool output,
        IReadOnlyList<CycleDevice> cycleDevices,
        IReadOnlyList<CycleDevice> activeDevices,
        bool hasDefaultInputDevice,
        Func<string?> getCurrentDeviceId,
        bool reverse,
        bool jsonOutput,
        bool redactOutput)
    {
        string kind = output ? "output" : "input";
        var snapshot = AppSwitchCycleStateResolver.BuildCycleSnapshotState([.. cycleDevices], activeDevices);
        var resolvedCycle = snapshot.ConnectedCycle.Concat(snapshot.SkippedDevices).ToList();
        var preflight = SettingsValidationService.EvaluateCycleSwitchPreflight(
            resolvedCycle,
            activeDevices,
            hasDefaultInputDevice: hasDefaultInputDevice,
            output);

        if (!preflight.CanSwitch)
        {
            return (
                false,
                CliOutputFormatter.FormatCycleTest(
                    kind,
                    preflight.ConfiguredCount,
                    preflight.ConnectedConfiguredCount,
                    preflight.HasDefaultInputDevice,
                    preflight.Reasons,
                    jsonOutput,
                    redactOutput));
        }

        string? currentId = getCurrentDeviceId();
        int currentIndex = FindCycleDeviceIndex(snapshot.ConnectedCycle, currentId);
        int targetIndex = AppSwitchCycleStateResolver.ResolveCycleTargetIndex(currentIndex, snapshot.ConnectedCycle.Count, reverse);
        return (true, CliOutputFormatter.FormatSwitchPreview(kind, currentId, snapshot.ConnectedCycle[targetIndex], jsonOutput, redactOutput));
    }

    private static int FindCycleDeviceIndex(List<CycleDevice> cycleDevices, string? currentId)
    {
        if (string.IsNullOrWhiteSpace(currentId))
        {
            return -1;
        }

        for (int index = 0; index < cycleDevices.Count; index++)
        {
            if (string.Equals(cycleDevices[index].Id, currentId, StringComparison.OrdinalIgnoreCase))
            {
                return index;
            }
        }

        return -1;
    }
}
