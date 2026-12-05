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

            Settings newSettings = AppSettingsWorkflowCoordinator.CloneSettings(cachedSettings);
            newSettings.Routines.Items = ReconcileRoutines(routines, availableOutputDevices, availableInputDevices);
            return newSettings;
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
                if (routine.Conditions?.Device is { } requiredDevice)
                {
                    routine.Conditions = routine.Conditions with
                    {
                        Device = ReconcileDeviceReference(requiredDevice, requiredDevice.Playback ? availableOutputDevices : availableInputDevices),
                    };
                }

                for (int i = 0; i < routine.Triggers.Count; i++)
                {
                    if (routine.Triggers[i] is { Kind: RoutineTriggerKind.DeviceAvailability, Device: { } triggerDevice } trigger)
                    {
                        routine.Triggers[i] = trigger with
                        {
                            Device = ReconcileDeviceReference(triggerDevice, triggerDevice.Playback ? availableOutputDevices : availableInputDevices),
                        };
                    }
                }
            }

            return reconciled;
        }

        private static RoutineDeviceReference? ReconcileDeviceReference(
            RoutineDeviceReference? reference,
            IReadOnlyList<CycleDevice> availableDevices)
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

            if (ambiguous || string.IsNullOrWhiteSpace(reference.Id))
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
