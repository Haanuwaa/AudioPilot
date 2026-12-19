using System.Collections.ObjectModel;
using AudioPilot.Models;

namespace AudioPilot.ViewModels
{
    internal static class AppViewModelDeviceCycleHelper
    {
        public static List<CycleDevice> CloneCycleDevices(IEnumerable<CycleDevice>? devices)
        {
            List<CycleDevice> cloned = [];
            if (devices == null)
            {
                return cloned;
            }

            foreach (CycleDevice device in devices)
            {
                if (!IsUsableDevice(device))
                {
                    continue;
                }

                cloned.Add(CloneDevice(device));
            }

            return cloned;
        }

        public static int AddAllMissingDevices(IEnumerable<CycleDevice> availableDevices, ObservableCollection<CycleDevice> targetCycleDevices)
        {
            HashSet<string> seen = [with(StringComparer.OrdinalIgnoreCase)];
            foreach (CycleDevice device in targetCycleDevices)
            {
                if (IsUsableDevice(device)) seen.Add(device.Id);
            }

            List<CycleDevice> additions = [];
            foreach (CycleDevice device in availableDevices)
            {
                if (IsUsableDevice(device) && seen.Add(device.Id)) additions.Add(CloneDevice(device));
            }

            if (additions.Count > 1 && targetCycleDevices is SnapshotCollection<CycleDevice> snapshot)
            {
                snapshot.Replace([.. targetCycleDevices, .. additions]);
            }
            else
            {
                foreach (CycleDevice addition in additions) targetCycleDevices.Add(addition);
            }

            return additions.Count;
        }

        public static bool IsAllDevicesSelection(int selectedIndex)
        {
            return selectedIndex == 0;
        }

        public static int ToDeviceIndex(int selectedIndex)
        {
            return selectedIndex - 1;
        }

        public static int ToComboIndex(int deviceIndex)
        {
            return deviceIndex < 0 ? -1 : deviceIndex + 1;
        }

        public static bool CanAddAnyDevice(IEnumerable<CycleDevice> availableDevices, IEnumerable<CycleDevice> cycleDevices)
        {
            foreach (CycleDevice device in availableDevices)
            {
                if (IsUsableDevice(device) && !ContainsDevice(cycleDevices, device.Id))
                {
                    return true;
                }
            }

            return false;
        }

        public static bool ContainsDevice(IEnumerable<CycleDevice> cycleDevices, string deviceId)
        {
            foreach (CycleDevice device in cycleDevices)
            {
                if (HasMatchingId(device, deviceId))
                {
                    return true;
                }
            }

            return false;
        }

        public static int FindNextAvailableDeviceIndex(List<CycleDevice> availableDevices, IEnumerable<CycleDevice> cycleDevices, int currentSelection)
        {
            if (availableDevices.Count == 0)
            {
                return -1;
            }

            int start = currentSelection < 0 ? 0 : currentSelection + 1;

            for (int offset = 0; offset < availableDevices.Count; offset++)
            {
                int idx = (start + offset) % availableDevices.Count;
                CycleDevice candidate = availableDevices[idx];
                if (IsUsableDevice(candidate) && !ContainsDevice(cycleDevices, candidate.Id))
                {
                    return idx;
                }
            }

            return -1;
        }

        public static void ApplyCycleFromSettingsCore(ObservableCollection<CycleDevice> targetCycleDevices, IEnumerable<CycleDevice>? configuredDevices)
        {
            SyncCycleDevices(targetCycleDevices, configuredDevices);
        }

        public static List<CycleDevice> ReconcilePersistedCycleDevices(IEnumerable<CycleDevice>? configuredDevices, IReadOnlyList<CycleDevice>? availableDevices)
        {
            // Reserve exact endpoints across the entire cycle before recovering stale rows.
            // Per-row recovery followed by deduplication can discard a later row's audio policy.
            List<CycleDevice> reconciled = NormalizeDevices(configuredDevices);
            CycleDevice?[]? matches = availableDevices is { Count: > 0 } && reconciled.Count != 0
                ? PersistedAudioDeviceResolver.MatchConfiguredDevices(reconciled,
                    PersistedAudioDeviceResolver.IndexAvailableDevices(availableDevices),
                    exactOnly: availableDevices is AudioDeviceInventory { IsComplete: false })
                : null;
            for (int i = 0; i < reconciled.Count; i++)
            {
                reconciled[i] = CloneReconciledDevice(reconciled[i], matches?[i]);
            }

            return reconciled;
        }

        public static CycleDevice ReconcilePersistedDevice(CycleDevice? configuredDevice, IReadOnlyList<CycleDevice>? availableDevices)
        {
            if (configuredDevice == null)
            {
                return new CycleDevice();
            }

            if (!IsUsableDevice(configuredDevice))
            {
                return CloneDevice(configuredDevice);
            }

            return CloneReconciledDevice(configuredDevice, PersistedAudioDeviceResolver.TryResolveMatch(configuredDevice, availableDevices));
        }

        private static CycleDevice CloneReconciledDevice(CycleDevice configured, CycleDevice? match)
        {
            if (match == null) return CloneDevice(configured);
            CycleDevice resolved = CloneDevice(match);
            if (string.IsNullOrEmpty(resolved.StableId) && HasMatchingId(resolved, configured.Id))
                resolved.StableId = configured.StableId;
            resolved.MaxVolumePercent = configured.MaxVolumePercent;
            resolved.StereoBalancePercent = configured.StereoBalancePercent;
            return resolved;
        }

        public static bool SyncCycleDevices(ObservableCollection<CycleDevice> targetDevices, IEnumerable<CycleDevice>? sourceDevices)
        {
            List<CycleDevice> normalizedDevices = NormalizeDevices(sourceDevices);

            if (AreDeviceCollectionsEquivalent(targetDevices, normalizedDevices))
            {
                return false;
            }

            for (int index = 0; index < normalizedDevices.Count; index++)
            {
                CycleDevice next = normalizedDevices[index];
                normalizedDevices[index] = index < targetDevices.Count && AreEquivalent(targetDevices[index], next)
                    ? targetDevices[index]
                    : CloneDevice(next);
            }

            // A routine editor resolves its selection from each notification. Never expose a
            // partially reordered inventory or publish a switching snapshot for every row.
            if (targetDevices is SnapshotCollection<CycleDevice> snapshot)
            {
                snapshot.Replace(normalizedDevices);
                return true;
            }

            int sharedCount = Math.Min(targetDevices.Count, normalizedDevices.Count);
            for (int index = 0; index < sharedCount; index++)
            {
                if (!ReferenceEquals(targetDevices[index], normalizedDevices[index]))
                    targetDevices[index] = normalizedDevices[index];
            }

            while (targetDevices.Count > normalizedDevices.Count)
            {
                targetDevices.RemoveAt(targetDevices.Count - 1);
            }

            for (int index = targetDevices.Count; index < normalizedDevices.Count; index++)
            {
                targetDevices.Add(normalizedDevices[index]);
            }

            return true;
        }

        public static int LoadAvailableDevices(
            List<CycleDevice> targetDevices,
            ObservableCollection<object> targetNames,
            IReadOnlyList<CycleDevice> refreshedDevices,
            int previousSelectedIndex,
            object allDevicesOptionLabel,
            bool includeAllOption = false,
            CycleDevice? disconnectedSelection = null)
        {
            bool hadAllSelection = includeAllOption && IsAllDevicesSelection(previousSelectedIndex);

            int previousDeviceIndex = includeAllOption
                ? ToDeviceIndex(previousSelectedIndex)
                : previousSelectedIndex;

            CycleDevice? selectedDevice =
                previousDeviceIndex >= 0 && previousDeviceIndex < targetDevices.Count
                    ? targetDevices[previousDeviceIndex]
                    : previousSelectedIndex < 0 ? disconnectedSelection : null;

            if (!AreDeviceCollectionsEquivalent(targetDevices, refreshedDevices))
            {
                targetDevices.Clear();
                targetDevices.AddRange(refreshedDevices);
            }

            int nameCount = targetDevices.Count + (includeAllOption ? 1 : 0);
            for (int index = 0; index < nameCount; index++)
            {
                object name = includeAllOption && index == 0
                    ? allDevicesOptionLabel
                    : targetDevices[includeAllOption ? index - 1 : index].Name;
                if (index == targetNames.Count) targetNames.Add(name);
                else if (!Equals(targetNames[index], name)) targetNames[index] = name;
            }
            while (targetNames.Count > nameCount) targetNames.RemoveAt(targetNames.Count - 1);

            if (selectedDevice != null)
            {
                int selectedDevicePosition = FindDeviceIndexById(targetDevices, selectedDevice.Id);
                if (selectedDevicePosition < 0 && PersistedAudioDeviceResolver.TryFindByStableId(selectedDevice.StableId, refreshedDevices) is CycleDevice stableMatch)
                    selectedDevicePosition = FindDeviceIndexById(targetDevices, stableMatch.Id);
                if (selectedDevicePosition >= 0)
                {
                    return includeAllOption ? ToComboIndex(selectedDevicePosition) : selectedDevicePosition;
                }
                return -1;
            }

            if (hadAllSelection)
            {
                return 0;
            }

            int maxValidSelection = includeAllOption ? targetDevices.Count : targetDevices.Count - 1;
            if (previousSelectedIndex < 0)
            {
                return -1;
            }

            return previousSelectedIndex > maxValidSelection ? -1 : previousSelectedIndex;
        }

        public static void ReindexCycleDevices(ObservableCollection<CycleDevice> devices)
        {
            for (int i = 0; i < devices.Count; i++)
            {
                devices[i].DisplayOrder = i + 1;
            }
        }

        private static List<CycleDevice> NormalizeDevices(IEnumerable<CycleDevice>? devices)
        {
            if (devices == null) return [];
            int count = devices.TryGetNonEnumeratedCount(out int size) ? size : 0;
            List<CycleDevice> normalized = [with(count)];
            HashSet<string> seen = [with(count, StringComparer.OrdinalIgnoreCase)];
            foreach (CycleDevice device in devices)
            {
                if (!IsUsableDevice(device) || !seen.Add(device.Id))
                {
                    continue;
                }

                normalized.Add(device);
            }

            return normalized;
        }

        private static int FindDeviceIndexById(List<CycleDevice> devices, string? deviceId)
        {
            if (string.IsNullOrWhiteSpace(deviceId))
            {
                return -1;
            }

            for (int index = 0; index < devices.Count; index++)
            {
                if (HasMatchingId(devices[index], deviceId))
                {
                    return index;
                }
            }

            return -1;
        }

        private static bool HasMatchingId(CycleDevice device, string? deviceId)
        {
            return !string.IsNullOrWhiteSpace(deviceId)
                && string.Equals(device.Id, deviceId, StringComparison.OrdinalIgnoreCase);
        }

        private static bool IsUsableDevice(CycleDevice? device)
        {
            return device != null && !string.IsNullOrWhiteSpace(device.Id);
        }

        private static CycleDevice CloneDevice(CycleDevice device)
        {
            return new CycleDevice
            {
                Id = device.Id,
                Name = device.Name,
                StableId = device.StableId,
                MaxVolumePercent = device.MaxVolumePercent,
                StereoBalancePercent = device.StereoBalancePercent
            };
        }

        private static bool AreDeviceCollectionsEquivalent(IReadOnlyList<CycleDevice> current, IReadOnlyList<CycleDevice> next)
        {
            if (current.Count != next.Count)
            {
                return false;
            }

            for (int index = 0; index < current.Count; index++)
            {
                if (!AreEquivalent(current[index], next[index]))
                {
                    return false;
                }
            }

            return true;
        }

        private static bool AreEquivalent(CycleDevice current, CycleDevice next)
        {
            return string.Equals(current.Id, next.Id, StringComparison.OrdinalIgnoreCase)
                && string.Equals(current.Name, next.Name, StringComparison.Ordinal)
                && string.Equals(current.StableId, next.StableId, StringComparison.Ordinal)
                && current.MaxVolumePercent == next.MaxVolumePercent
                && current.StereoBalancePercent == next.StereoBalancePercent;
        }
    }
}
