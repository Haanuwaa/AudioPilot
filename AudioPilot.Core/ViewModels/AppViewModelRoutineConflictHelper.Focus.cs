using AudioPilot.Localization;
using AudioPilot.Models;

namespace AudioPilot.ViewModels;

internal static partial class AppViewModelRoutineConflictHelper
{
    internal const string OverlapWarning = "These routines can be active together. Changes may overlap or affect restoration.";

    internal sealed record ConflictPeer(AudioRoutine Routine, IReadOnlyList<string> ReasonKeys)
    {
        internal string Describe(LocalizationService language) =>
            language.FormatKey("Routine_ConflictWithPeer", Routine.Name, string.Join(", ", ReasonKeys.Select(key => language[key])));
    }

    // The editor checks its unsaved snapshot. Do not compare every pair of saved routines on each edit.
    internal static IReadOnlyList<ConflictPeer> FindConflictPeers(AudioRoutine draft, IReadOnlyList<AudioRoutine> routines, IReadOnlyList<AudioRoutine>? expandedPeers = null)
    {
        if (!draft.Enabled || !draft.HasExecutionTarget || draft.Triggers.Count == 0 || routines.Count == 0) return [];
        var scan = new ConflictScan(draft.Id);
        expandedPeers ??= Expand(routines.Where(routine => !string.Equals(routine.Id, draft.Id, StringComparison.OrdinalIgnoreCase)));
        List<AudioRoutine> triggers = [.. draft.ExpandAutomaticTriggers(), .. expandedPeers];
        Analyze(triggers, static () => DateTime.UtcNow, scan);
        List<ConflictPeer> peers = [];
        foreach (AudioRoutine routine in routines)
        {
            if (scan.Reasons.TryGetValue(routine.Id, out List<string>? reasons))
                peers.Add(new ConflictPeer(routine, reasons));
        }
        return peers;
    }

    private sealed class ConflictScan(string? focusId = null, bool includeOverlaps = true, LocalizationService? language = null)
    {
        internal LocalizationService Text { get; } = language ?? LocalizationService.English;
        internal Dictionary<string, string> Summaries { get; } = [with(StringComparer.OrdinalIgnoreCase)];
        internal Dictionary<string, List<string>> Reasons { get; } = [with(StringComparer.OrdinalIgnoreCase)];
        internal bool IsFocused => focusId != null;
        internal bool IncludeOverlaps => includeOverlaps;
        internal bool ComparingOverlaps { get; set; }
        internal HashSet<string>? CompoundingRoutines { get; private set; }

        internal void RecordCompounding(AudioRoutine routine, AudioRoutine peer)
        {
            // Equal reductions still stack when both run on the same event. Keep this informational,
            // in line with reductions applied by independently active routines.
            if (IsFocused) RecordPeer(peer, "Routine_ConflictDuck");
            else (CompoundingRoutines ??= [with(StringComparer.OrdinalIgnoreCase)]).Add(NormalizeRoutineId(routine.Id));
        }

        internal bool Includes(AudioRoutine routine) => focusId == null || string.Equals(focusId, routine.Id, StringComparison.OrdinalIgnoreCase);
        internal bool IncludesGroup(List<AudioRoutine> group) => !IsFocused || group.Exists(Includes);
        internal int FirstPeerIndex(int current) => IsFocused ? 0 : current + 1;

        internal void RecordPeer(AudioRoutine peer, string key)
        {
            if (!IsFocused) return;
            if (!Reasons.TryGetValue(peer.Id, out var reasons)) Reasons.Add(peer.Id, reasons = []);
            if (!reasons.Contains(key)) reasons.Add(key);
        }

        private Dictionary<AudioRoutine, HashSet<string>>? _focusTitles;

        internal void IndexFocusTitles(List<AudioRoutine> triggers)
        {
            static bool Exact(AudioRoutine trigger) => trigger.IsProcessFocusMode &&
                trigger.ApplicationTriggerTitleMatchMode == ApplicationTriggerTitleMatchMode.Exact &&
                !string.IsNullOrWhiteSpace(trigger.ApplicationTriggerTitlePattern);

            if (!triggers.Exists(Exact)) return;
            // Action comparisons keep one projection per routine. Keep all its OR alternatives
            // for this executable, and only rule out overlap when every title is exact.
            foreach (var group in triggers.GroupBy(static trigger => trigger.Id, StringComparer.OrdinalIgnoreCase))
            {
                if (!group.All(Exact)) continue;
                var titles = group.Select(static trigger => trigger.ApplicationTriggerTitlePattern).ToHashSet(StringComparer.OrdinalIgnoreCase);
                _focusTitles ??= [with(ReferenceEqualityComparer.Instance)];
                foreach (var trigger in group) _focusTitles[trigger] = titles;
            }
        }

        private HashSet<string>? _mixedSources;

        private static bool SameSource(AudioRoutine left, AudioRoutine right) =>
            left.TriggerKind == right.TriggerKind && left.TriggerKind switch
            {
                RoutineTriggerKind.SteamBigPicture or RoutineTriggerKind.Scheduled => true,
                RoutineTriggerKind.ObsStudio => left.RuntimeTrigger.Obs == right.RuntimeTrigger.Obs ||
                    left.RuntimeTrigger.Obs == ObsActivity.Either || right.RuntimeTrigger.Obs == ObsActivity.Either,
                RoutineTriggerKind.DeviceActivity => left.RuntimeTrigger.Activity?.IdentityKey == right.RuntimeTrigger.Activity?.IdentityKey,
                _ => left.TriggerWebsite == right.TriggerWebsite &&
                    string.Equals(left.TriggerAppPath, right.TriggerAppPath, StringComparison.OrdinalIgnoreCase),
            };

        internal List<AudioRoutine> StatefulRepresentatives(List<AudioRoutine> triggers)
        {
            List<AudioRoutine> result = [];
            Dictionary<string, int> indices = [with(StringComparer.OrdinalIgnoreCase)];
            foreach (var item in triggers)
            {
                if (!item.IsStatefulTrigger) continue;
                if (indices.TryAdd(item.Id, result.Count))
                {
                    result.Add(item);
                    continue;
                }
                int index = indices[item.Id];
                if (!SameSource(result[index], item))
                    (_mixedSources ??= [with(StringComparer.OrdinalIgnoreCase)]).Add(item.Id);
                if (result[index].IsProcessFocusMode && !item.IsProcessFocusMode) result[index] = item;
            }
            return result;
        }

        internal bool CanCompete(AudioRoutine left, AudioRoutine right)
        {
            if (ComparingOverlaps)
            {
                // Same-source pairs have a dedicated pass, including actual schedule intersections.
                // A second source on either routine can still overlap independently.
                if (SameSource(left, right) && _mixedSources?.Contains(left.Id) != true && _mixedSources?.Contains(right.Id) != true)
                    return false;
                if (left.ApplicationTriggerMode == ApplicationTriggerMode.ProcessFocus &&
                    right.ApplicationTriggerMode == ApplicationTriggerMode.ProcessFocus) return false;
            }
            else if (_focusTitles != null && _focusTitles.TryGetValue(left, out var leftTitles) &&
                _focusTitles.TryGetValue(right, out var rightTitles) && !leftTitles.Overlaps(rightTitles)) return false;
            return !AreConditionsMutuallyExclusive(left.Conditions, right.Conditions);
        }
    }

    private static void ApplyPossibleOverlaps(List<AudioRoutine> triggers, ConflictScan scan)
    {
        // One projection per routine. Multiple OR triggers share the same actions and restoration state.
        var stateful = scan.StatefulRepresentatives(triggers);
        scan.ComparingOverlaps = true;
        if (scan.CompoundingRoutines != null)
        {
            foreach (string id in scan.CompoundingRoutines) MergeSummary(scan, id, OverlapWarning);
        }
        if (stateful.Count < 2) return;
        ApplyTriggerGroupConflicts(stateful, scan, string.Empty);
    }
}
