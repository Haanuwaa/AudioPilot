using AudioPilot.Localization;
using AudioPilot.Models;

namespace AudioPilot.Services.Routines;

internal static class RoutineConditionEvaluator
{
    internal static (string Code, string Reason)? Evaluate(RoutineConditions conditions, RoutineExecutionOperations operations, CancellationToken cancellationToken)
        => Evaluate(conditions, new RoutineReadOperations(operations.GetActiveDevices)
        {
            UtcNow = operations.UtcNow,
            GetPowerSource = operations.GetPowerSource,
            CreateStateReader = operations.CreateStateReader,
            IsApplicationRunning = operations.IsApplicationRunning,
            GetConnectedNetworks = operations.GetConnectedNetworks,
            GetCommunicationsDefaultDevice = operations.GetCommunicationsDefaultDevice,
            GetDeviceMuted = operations.GetDeviceMuted,
            ReadObs = operations.ReadObs,
            IsWebsitePlaying = operations.IsWebsitePlaying,
            GetDefaultDevice = operations.GetDefaultDevice,
        }, cancellationToken);

    internal static (string Code, string Reason)? Evaluate(RoutineConditions conditions, RoutineReadOperations operations, CancellationToken cancellationToken)
    {
        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (conditions.ValidateMessage(out TimeZoneInfo? resolvedTimeZone, out var titleRegex) is { } error)
                return ("routine-condition-invalid", LocalizationService.English.Format(error));
            if (conditions.TimeWindow is { } window && !window.Contains(operations.UtcNow(), resolvedTimeZone!))
                return ("routine-condition-outside-time-window", "The current day or time is outside this routine’s allowed window.");
            if (conditions.PowerSource != RoutinePowerSource.Any)
            {
                var power = operations.GetPowerSource?.Invoke();
                if (power is not (RoutinePowerSource.Battery or RoutinePowerSource.PluggedIn))
                    return ("routine-condition-unavailable", "The power source could not be determined.");
                if (conditions.PowerSource != power)
                    return ("routine-condition-power", "The current power source does not match the requirement.");
            }
            if (conditions.Device is { } device &&
                CheckDevice(device, conditions.DeviceMustBeDefault, conditions.DeviceMustBeCommunicationsDefault,
                    conditions.DeviceMuted, conditions.DeviceAvailable, operations) is { } first) return first;
            cancellationToken.ThrowIfCancellationRequested();
            if (conditions.SecondDevice is { } second &&
                CheckDevice(second, conditions.SecondDeviceMustBeDefault, conditions.SecondDeviceMustBeCommunicationsDefault,
                    conditions.SecondDeviceMuted, conditions.SecondDeviceAvailable, operations) is { } other) return other;
            cancellationToken.ThrowIfCancellationRequested();
            if (conditions.DefaultOutputMuted is bool output && CheckMute(true, operations.GetDefaultDevice?.Invoke(true)?.Id, output, operations) is { } outputError)
                return outputError;
            if (conditions.DefaultInputMuted is bool input && CheckMute(false, operations.GetDefaultDevice?.Invoke(false)?.Id, input, operations) is { } inputError)
                return inputError;
            if (conditions.Obs is { } requirement)
            {
                if (operations.ReadObs?.Invoke().Meets(requirement) is not bool meets)
                    return ("routine-condition-unavailable", "OBS Studio activity could not be confirmed.");
                if (!meets)
                    return ("routine-condition-obs", "OBS Studio does not meet this routine’s requirement.");
            }
            if (conditions.Website is { } site)
            {
                if (operations.IsWebsitePlaying?.Invoke(site) is not bool playing)
                    return ("routine-condition-unavailable", "Audio in shared tabs could not be confirmed.");
                if (playing != conditions.WebsiteAudioRequired)
                    return ("routine-condition-website", "Shared tab audio does not match the requirement.");
            }
            RoutineStateReader? reader = null;
            if (conditions.Activity != null)
            {
                reader = operations.CreateStateReader?.Invoke();
                bool? active = reader?.IsDeviceActive(conditions.Activity);
                if (!active.HasValue) return ("routine-condition-unavailable", "Audio device activity could not be determined.");
                if (active.Value != conditions.ActivityRequired)
                    return conditions.ActivityRequired ? ("routine-condition-device-idle", "The required audio device is idle.")
                        : ("routine-condition-device-busy", "The required audio device is in use.");
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (!string.IsNullOrWhiteSpace(conditions.ApplicationPath))
            {
                bool? matches = conditions.ApplicationState == RoutineApplicationState.Running
                    ? operations.IsApplicationRunning?.Invoke(conditions.ApplicationPath)
                    : (reader ?? operations.CreateStateReader?.Invoke())?.IsApplicationActive(conditions.ApplicationPath,
                        conditions.ApplicationState, conditions.ForegroundTitlePattern, conditions.ForegroundTitleMatchMode, titleRegex);
                if (!matches.HasValue) return ("routine-condition-unavailable", "The application state could not be determined reliably.");
                if (matches.Value != conditions.ApplicationStateRequired)
                    return conditions.ApplicationState switch
                    {
                        RoutineApplicationState.Playback => ("routine-condition-app-playback", "The application does not meet the playback requirement."),
                        RoutineApplicationState.Recording => ("routine-condition-app-recording", "The application does not meet the recording requirement."),
                        RoutineApplicationState.Foreground => ("routine-condition-app-foreground", "The application does not meet the foreground requirement."),
                        _ => conditions.ApplicationStateRequired ? ("routine-condition-app-not-running", "The required application is not running.")
                            : ("routine-condition-app-running", "The application required to be stopped is running."),
                    };
            }
            cancellationToken.ThrowIfCancellationRequested();
            if (!string.IsNullOrWhiteSpace(conditions.ConnectedNetwork))
            {
                var networks = operations.GetConnectedNetworks?.Invoke();
                if (networks == null) return ("routine-condition-unavailable", "The required network could not be checked.");
                if (ContainsOrdinal(networks, conditions.ConnectedNetwork) != conditions.NetworkMustBeConnected)
                    return conditions.NetworkMustBeConnected ? ("routine-condition-network-disconnected", "The required network is not connected.")
                        : ("routine-condition-network-connected", "The network required to be disconnected is connected.");
            }
            cancellationToken.ThrowIfCancellationRequested();
            return null;
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested) { throw; }
        catch (Exception) { return ("routine-condition-unavailable", "A required state could not be checked reliably."); }
    }

    private static (string Code, string Reason)? CheckDevice(RoutineDeviceReference device, bool mustBeDefault, bool communications, bool? muted, bool availableRequired,
        RoutineReadOperations operations)
    {
        if (mustBeDefault || communications)
        {
            var current = (communications ? operations.GetCommunicationsDefaultDevice : operations.GetDefaultDevice)?.Invoke(device.Playback);
            if (current == null || string.IsNullOrEmpty(current.Id)) return ("routine-condition-unavailable", "The current default device could not be checked.");
            if (string.IsNullOrEmpty(device.Id) || !string.Equals(device.Id, current.Id, StringComparison.OrdinalIgnoreCase))
            {
                var inventory = operations.GetActiveDevices(device.Playback);
                var (resolved, ambiguous) = device.Resolve(inventory);
                if (resolved == null && inventory is AudioDeviceInventory { IsComplete: false })
                    return ("routine-condition-unavailable", "The required audio device could not be checked reliably.");
                if (ambiguous) return ("routine-condition-unavailable", "The required audio device could not be identified uniquely.");
                if (resolved == null || !string.Equals(resolved.Id, current.Id, StringComparison.OrdinalIgnoreCase))
                    return communications ? ("routine-condition-device-not-communications-default", "The required device is not the communications default.")
                        : ("routine-condition-device-not-default", "The required audio device is not the current default.");
            }
            if (muted.HasValue) return CheckMute(device.Playback, current.Id, muted.Value, operations);
        }
        else
        {
            var inventory = operations.GetActiveDevices(device.Playback);
            var (resolved, ambiguous) = device.Resolve(inventory);
            if (resolved == null)
            {
                if (inventory is AudioDeviceInventory { IsComplete: false })
                    return ("routine-condition-unavailable", "The required audio device could not be checked reliably.");
                if (ambiguous)
                    return ("routine-condition-unavailable", "The required audio device could not be identified uniquely.");
            }
            bool available = resolved != null;
            if (available != availableRequired)
                return availableRequired
                    ? ("routine-condition-device-unavailable", "The required audio device is unavailable.")
                    : ("routine-condition-device-available", "The audio device required to be unavailable is available.");
            if (muted.HasValue) return CheckMute(device.Playback, resolved?.Id, muted.Value, operations);
        }
        return null;
    }

    private static (string Code, string Reason)? CheckMute(bool playback, string? id, bool muted, RoutineReadOperations operations)
    {
        if (string.IsNullOrWhiteSpace(id) || operations.GetDeviceMuted?.Invoke(playback, id) is not bool actual)
            return ("routine-condition-unavailable", "The device mute state could not be read.");
        return actual == muted ? null : ("routine-condition-device-mute", "The device mute state does not match the requirement.");
    }

    private static bool ContainsOrdinal(IReadOnlyCollection<string> networks, string target)
    {
        if (networks is HashSet<string> set && ReferenceEquals(set.Comparer, StringComparer.Ordinal))
        {
            return set.Contains(target);
        }

        if (networks is IReadOnlyList<string> list)
        {
            for (int i = 0; i < list.Count; i++)
            {
                if (string.Equals(list[i], target, StringComparison.Ordinal))
                {
                    return true;
                }
            }

            return false;
        }

        foreach (string network in networks)
        {
            if (string.Equals(network, target, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }
}
