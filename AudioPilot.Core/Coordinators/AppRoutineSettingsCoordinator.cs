using AudioPilot.Models;
using AudioPilot.ViewModels;

namespace AudioPilot.Coordinators
{
    internal static class AppRoutineSettingsCoordinator
    {
        internal static Settings BuildSavedRoutineSettings(
            Settings cachedSettings,
            IEnumerable<AudioRoutine> routines,
            IReadOnlyList<CycleDevice> availableOutputDevices,
            IReadOnlyList<CycleDevice> availableInputDevices)
        {
            ArgumentNullException.ThrowIfNull(cachedSettings);

            return cachedSettings.CloneWithRoutines(ReconcileRoutines(routines, availableOutputDevices, availableInputDevices));
        }

        internal static List<AudioRoutine> ReconcileRoutines(
            IEnumerable<AudioRoutine>? routines,
            IReadOnlyList<CycleDevice> availableOutputDevices,
            IReadOnlyList<CycleDevice> availableInputDevices)
        {
            List<AudioRoutine> reconciled = SettingsCommitValidator.CloneRoutines(routines);
            foreach (AudioRoutine routine in reconciled)
            {
                CycleDevice resolvedOutput = AppViewModelDeviceCycleHelper.ReconcilePersistedDevice(
                    new CycleDevice { Id = routine.OutputDeviceId, Name = routine.OutputDeviceName, StableId = routine.OutputDeviceStableId },
                    availableOutputDevices);
                routine.OutputDeviceId = resolvedOutput.Id;
                routine.OutputDeviceName = resolvedOutput.Name;
                routine.OutputDeviceStableId = string.IsNullOrWhiteSpace(resolvedOutput.Id) ? null : resolvedOutput.StableId;

                CycleDevice resolvedInput = AppViewModelDeviceCycleHelper.ReconcilePersistedDevice(
                    new CycleDevice { Id = routine.InputDeviceId, Name = routine.InputDeviceName, StableId = routine.InputDeviceStableId },
                    availableInputDevices);
                routine.InputDeviceId = resolvedInput.Id;
                routine.InputDeviceName = resolvedInput.Name;
                routine.InputDeviceStableId = string.IsNullOrWhiteSpace(resolvedInput.Id) ? null : resolvedInput.StableId;

                routine.CommunicationsOutput = ReconcileDeviceReference(routine.CommunicationsOutput, availableOutputDevices);
                routine.CommunicationsInput = ReconcileDeviceReference(routine.CommunicationsInput, availableInputDevices);
                RoutineDeviceReference? Resolve(RoutineDeviceReference? item) =>
                    ReconcileDeviceReference(item, item?.Playback == true ? availableOutputDevices : availableInputDevices, allowNameMatch: false);
                RoutineDeviceActivity? ResolveActivity(RoutineDeviceActivity? activity) =>
                    activity?.Device == null ? activity : activity with { Device = Resolve(activity.Device) };
                if (routine.AppAudioRules != null)
                {
                    foreach (var rule in routine.AppAudioRules)
                    {
                        if (rule == null) continue;
                        rule.Output = Resolve(rule.Output);
                        rule.Input = Resolve(rule.Input);
                    }
                }
                if (routine.Conditions is { } conditions && (conditions.Device != null || conditions.Activity?.Device != null))
                {
                    routine.Conditions = routine.Conditions with
                    {
                        Device = Resolve(conditions.Device),
                        SecondDevice = Resolve(conditions.SecondDevice),
                        Activity = ResolveActivity(conditions.Activity),
                    };
                }

                for (int i = 0; i < routine.Triggers.Count; i++)
                {
                    if (routine.Triggers[i] is { Activity.Device: not null } observed)
                        routine.Triggers[i] = observed with { Activity = ResolveActivity(observed.Activity) };
                    if (routine.Triggers[i] is { Kind: RoutineTriggerKind.DeviceAvailability, Device: { } triggerDevice } trigger)
                    {
                        routine.Triggers[i] = trigger with
                        {
                            Device = Resolve(triggerDevice),
                        };
                    }
                }
            }

            return reconciled;
        }

        private static RoutineDeviceReference? ReconcileDeviceReference(
            RoutineDeviceReference? reference,
            IReadOnlyList<CycleDevice> availableDevices, bool allowNameMatch = true)
        {
            if (reference == null || !reference.IsValid)
            {
                return reference;
            }

            var (matched, ambiguous) = reference.Resolve(availableDevices);
            if (matched != null)
            {
                return reference with
                {
                    Id = matched.Id,
                    Name = matched.Name,
                    StableId = matched.StableId ?? reference.StableId,
                };
            }

            if (!allowNameMatch || ambiguous || string.IsNullOrWhiteSpace(reference.Id))
            {
                return reference;
            }

            CycleDevice resolved = AppViewModelDeviceCycleHelper.ReconcilePersistedDevice(
                new CycleDevice { Id = reference.Id, Name = reference.Name, StableId = reference.StableId },
                availableDevices);
            return reference with
            {
                Id = resolved.Id,
                Name = resolved.Name,
                StableId = resolved.StableId ?? reference.StableId,
            };
        }
    }
}
