using AudioPilot.Models;

namespace AudioPilot.Helpers
{
    internal static class PersistedAudioDeviceResolver
    {
        public static CycleDevice? TryResolveMatch(CycleDevice? configuredDevice, IReadOnlyList<CycleDevice>? availableDevices)
            => ResolveMatch(configuredDevice, availableDevices).Device;

        internal static (CycleDevice? Device, bool Ambiguous) ResolveMatch(CycleDevice? configuredDevice, IReadOnlyList<CycleDevice>? availableDevices)
        {
            if (configuredDevice == null || string.IsNullOrWhiteSpace(configuredDevice.Id) || availableDevices == null)
            {
                return (null, false);
            }

            if (TryFindById(availableDevices, configuredDevice.Id) is CycleDevice exactMatch)
            {
                return (exactMatch, false);
            }

            if (availableDevices is AudioDeviceInventory { IsComplete: false }) return (null, false);

            CycleDevice? match = TryFindByStableId(configuredDevice.StableId, availableDevices, out bool ambiguous);
            if (match != null || ambiguous) return (match, ambiguous);

            CycleDevice? named = TryResolveUniqueBestNameMatch(configuredDevice.Name, availableDevices, out ambiguous, configuredDevice.StableId);
            return (named, ambiguous);
        }

        internal static CycleDevice? TryFindByStableId(string? stableId, IReadOnlyList<CycleDevice> availableDevices)
            => TryFindByStableId(stableId, availableDevices, out _);

        private static CycleDevice? TryFindByStableId(string? stableId, IReadOnlyList<CycleDevice> availableDevices, out bool ambiguous)
        {
            ambiguous = false;
            if (availableDevices is AudioDeviceInventory { IsComplete: false } || string.IsNullOrEmpty(stableId)) return null;
            CycleDevice? match = null;
            for (int i = 0; i < availableDevices.Count; i++)
            {
                CycleDevice candidate = availableDevices[i];
                if (!string.Equals(candidate.StableId, stableId, StringComparison.Ordinal)) continue;
                if (match != null)
                {
                    ambiguous = true;
                    return null;
                }
                match = candidate;
            }
            return match;
        }

        internal static Dictionary<string, CycleDevice> IndexAvailableDevices(IReadOnlyList<CycleDevice> available)
        {
            Dictionary<string, CycleDevice> active = [with(available.Count, StringComparer.OrdinalIgnoreCase)];
            for (int i = 0; i < available.Count; i++)
            {
                CycleDevice device = available[i];
                if (!string.IsNullOrWhiteSpace(device?.Id)) active.TryAdd(device.Id, device);
            }
            return active;
        }

        // Reserve all exact matches before any recovery. Only the list editor needs duplicate
        // references so it can identify which saved row already owns the connected endpoint.
        internal static CycleDevice?[] MatchConfiguredDevices(IReadOnlyList<CycleDevice> configured,
            Dictionary<string, CycleDevice> activeById, bool exactOnly, bool reportDuplicates = false)
        {
            CycleDevice?[] matches = new CycleDevice?[configured.Count];
            if (activeById.Count == 0 || configured.Count == 0) return matches;
            HashSet<string> reserved = [with(StringComparer.OrdinalIgnoreCase)];
            for (int i = 0; i < configured.Count; i++)
            {
                if (!string.IsNullOrWhiteSpace(configured[i].Id) && activeById.TryGetValue(configured[i].Id, out CycleDevice? exact))
                {
                    if (reserved.Add(exact.Id) || reportDuplicates) matches[i] = exact;
                }
            }
            if (exactOnly || reserved.Count == configured.Count) return matches;

            CycleDevice[] active = [.. activeById.Values];
            bool[]? blocked = null;
            for (int i = 0; i < configured.Count; i++)
            {
                CycleDevice target = configured[i];
                if (string.IsNullOrWhiteSpace(target.Id) || activeById.ContainsKey(target.Id)) continue;
                var stable = TryFindByStableId(target.StableId, active, out bool ambiguous);
                if (stable != null && (reserved.Add(stable.Id) || reportDuplicates)) matches[i] = stable;
                else if (ambiguous || stable != null) (blocked ??= new bool[configured.Count])[i] = true;
            }

            string[]? normalized = null;
            for (int i = 0; i < configured.Count && reserved.Count < active.Length; i++)
            {
                CycleDevice target = configured[i];
                if (matches[i] != null || blocked?[i] == true || string.IsNullOrWhiteSpace(target.Id)
                    || activeById.ContainsKey(target.Id) || string.IsNullOrWhiteSpace(target.Name)) continue;
                normalized ??= [.. active.Select(static device => BluetoothReconnectService.NormalizeForMatch(device.Name))];
                matches[i] = TryResolveUniqueBestNameMatch(target.Name, active, out _, target.StableId, reserved, normalized);
                if (matches[i] is { } named) reserved.Add(named.Id);
            }
            return matches;
        }

        public static CycleDevice? TryResolveUniqueBestNameMatch(string? expectedName, IReadOnlyList<CycleDevice>? availableDevices)
            => TryResolveUniqueBestNameMatch(expectedName, availableDevices, out _);

        internal static CycleDevice? TryResolveUniqueBestNameMatch(string? expectedName, IReadOnlyList<CycleDevice>? availableDevices,
            out bool ambiguous) => TryResolveUniqueBestNameMatch(expectedName, availableDevices, out ambiguous, null);

        internal static bool StableIdsConflict(string? first, string? second) =>
            !string.IsNullOrEmpty(first) && !string.IsNullOrEmpty(second) && !string.Equals(first, second, StringComparison.Ordinal);

        private static CycleDevice? TryResolveUniqueBestNameMatch(string? expectedName, IReadOnlyList<CycleDevice>? availableDevices,
            out bool ambiguous, string? stableId, HashSet<string>? reserved = null, string[]? normalized = null)
        {
            ambiguous = false;
            if (availableDevices is null or AudioDeviceInventory { IsComplete: false } || string.IsNullOrWhiteSpace(expectedName))
            {
                return null;
            }

            string normalizedExpectedName = BluetoothReconnectService.NormalizeForMatch(expectedName);
            CycleDevice? best = null;
            int bestRank = 0;

            for (int index = 0; index < availableDevices.Count; index++)
            {
                CycleDevice candidate = availableDevices[index];
                if (string.IsNullOrWhiteSpace(candidate.Id) || reserved?.Contains(candidate.Id) == true) continue;

                string matchReason = BluetoothReconnectService.ResolveMatchReason(candidate.Name, expectedName, normalizedExpectedName, normalized?[index]);
                int rank = BluetoothReconnectService.GetMatchRank(matchReason);
                if (rank > bestRank)
                {
                    best = candidate;
                    bestRank = rank;
                    ambiguous = false;
                }
                else if (rank > 0 && rank == bestRank) ambiguous = true;
            }

            // A name can compensate for a missing property, never override a known different identity.
            return ambiguous || StableIdsConflict(stableId, best?.StableId) ? null : best;
        }

        private static CycleDevice? TryFindById(IReadOnlyList<CycleDevice> availableDevices, string deviceId)
        {
            for (int index = 0; index < availableDevices.Count; index++)
            {
                CycleDevice candidate = availableDevices[index];
                if (string.Equals(candidate.Id, deviceId, StringComparison.OrdinalIgnoreCase))
                {
                    return candidate;
                }
            }

            return null;
        }
    }
}
