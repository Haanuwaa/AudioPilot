using AudioPilot.Localization;
using AudioPilot.Models;

namespace AudioPilot.ViewModels
{
    internal static partial class AppViewModelRoutineConflictHelper
    {
        public static IReadOnlyList<string> BuildDistinctConflictWarnings(IEnumerable<AudioRoutine>? routines, LocalizationService? language = null)
        {
            // Possible overlaps are informational. Only matching-trigger conflicts require a confirmation.
            var scan = new ConflictScan(includeOverlaps: false, language: language);
            Analyze(Expand(routines), static () => DateTime.UtcNow, scan);
            return
            [
                .. scan.Summaries.Values
                    .Where(static summary => !string.IsNullOrWhiteSpace(summary))
                    .Distinct(StringComparer.Ordinal)
                    .OrderBy(static summary => summary, StringComparer.Ordinal)
            ];
        }

        public static IReadOnlyDictionary<string, string> BuildConflictSummaries(IEnumerable<AudioRoutine>? routines)
        {
            return BuildConflictSummaries(routines, () => DateTime.UtcNow);
        }

        internal static IReadOnlyDictionary<string, string> BuildConflictSummaries(IEnumerable<AudioRoutine>? routines, Func<DateTime> nowProvider, LocalizationService? language = null)
        {
            var scan = new ConflictScan(language: language);
            Analyze(Expand(routines), nowProvider, scan);
            return scan.Summaries;
        }

        internal static List<AudioRoutine> Expand(IEnumerable<AudioRoutine>? routines) =>
            routines == null ? [] :
            [
                .. routines.Where(static routine => routine.Enabled && routine.HasExecutionTarget)
                    .SelectMany(static routine => routine.ExpandAutomaticTriggers())
            ];

        private static void Analyze(List<AudioRoutine> enabledRoutines, Func<DateTime> nowProvider, ConflictScan scan)
        {
            foreach (IGrouping<string, AudioRoutine> group in enabledRoutines
                .Where(static routine => routine.TriggerKind == RoutineTriggerKind.Application && routine.HasApplicationTrigger &&
                    routine.ApplicationTriggerMode != ApplicationTriggerMode.WebsiteActive)
                .GroupBy(static routine => RoutineTriggerPathHelper.NormalizeTriggerTarget(routine.TriggerAppPath), StringComparer.OrdinalIgnoreCase))
            {
                // A singleton app cannot have matching triggers. Stateful overlaps are checked separately below.
                if (group.Count() < 2 || (scan.IsFocused && !group.Any(scan.Includes))) continue;
                foreach (var edge in group.GroupBy(static routine => routine.ApplicationTriggerMode == ApplicationTriggerMode.AppExit))
                {
                    List<AudioRoutine> triggers = [.. edge];
                    if (!edge.Key && triggers.Count > 1) scan.IndexFocusTitles(triggers);
                    ApplyTriggerGroupConflicts(triggers, scan, group.Key.Length == 0
                        ? scan.Text["Routine_SpeechMicrophone"]
                        : scan.Text.FormatKey(edge.Key ? "Routine_ConflictAppExit" : "Routine_ConflictAppOpen", RoutineTriggerPathHelper.GetTriggerDisplayName(group.Key)));
                }
            }

            foreach (var group in enabledRoutines
                .Where(static routine => routine.ApplicationTriggerMode == ApplicationTriggerMode.WebsiteActive)
                .GroupBy(static routine => routine.TriggerWebsite, StringComparer.Ordinal))
            {
                if (group.Count() > 1)
                    ApplyTriggerGroupConflicts([.. group], scan, scan.Text["Routine_WebsiteActive"]);
            }

            List<AudioRoutine> audioPilotStartupRoutines =
            [
                .. enabledRoutines.Where(static routine => routine.TriggerKind == RoutineTriggerKind.AudioPilotStartup)
            ];
            ApplyTriggerGroupConflicts(audioPilotStartupRoutines, scan, scan.Text["Routine_AudioPilotStartup"]);
            ApplyTriggerGroupConflicts([.. enabledRoutines.Where(static routine => routine.TriggerKind is RoutineTriggerKind.SessionUnlock or RoutineTriggerKind.SystemResume)], scan, scan.Text["Routine_ConflictUnlockResume"]);
            ApplyTriggerGroupConflicts([.. enabledRoutines.Where(static routine => routine.TriggerKind == RoutineTriggerKind.SessionLock)], scan, scan.Text["Routine_WindowsLock"]);

            List<AudioRoutine> deviceChangeRoutines =
            [
                .. enabledRoutines.Where(static routine => routine.TriggerKind == RoutineTriggerKind.DeviceChange)
            ];
            if (deviceChangeRoutines.Count > 1)
            {
                if (deviceChangeRoutines.All(static r => r.RuntimeTrigger.DeviceChange == null))
                    ApplyTriggerGroupConflicts(deviceChangeRoutines, scan, scan.Text["Routine_DeviceChange"]);
                else
                    foreach (bool playback in new[] { true, false })
                        foreach (var transition in new[] { DeviceAvailabilityTransition.Connected, DeviceAvailabilityTransition.Disconnected })
                            ApplyTriggerGroupConflicts([.. deviceChangeRoutines.Where(r =>
                                r.RuntimeTrigger.DeviceChange?.Matches(playback, transition) != false)], scan, scan.Text["Routine_DeviceChange"]);
            }

            foreach (var deviceGroup in enabledRoutines
                .Where(static routine => routine.TriggerKind == RoutineTriggerKind.DeviceAvailability && routine.TriggerDevice != null)
                .GroupBy(static routine => (routine.TriggerDevice!.Playback, Identity: GetCommunicationsIdentity(routine.TriggerDevice))))
            {
                foreach (DeviceAvailabilityTransition transition in new[] { DeviceAvailabilityTransition.Connected, DeviceAvailabilityTransition.Disconnected })
                {
                    List<AudioRoutine> matching = [.. deviceGroup.Where(routine => routine.DeviceTransition == transition || routine.DeviceTransition == DeviceAvailabilityTransition.Both)];
                    if (matching.Count == 0) continue;
                    matching.AddRange(deviceChangeRoutines.Where(r =>
                        r.RuntimeTrigger.DeviceChange?.Matches(deviceGroup.Key.Playback, transition) != false));
                    string label = transition == DeviceAvailabilityTransition.Connected ? "Routine_ConflictAvailable" : "Routine_ConflictUnavailable";
                    ApplyTriggerGroupConflicts(matching, scan, scan.Text.FormatKey(label, deviceGroup.First().TriggerDevice!.DisplayName));
                }
                foreach (var group in deviceGroup.Where(static routine => routine.DeviceTransition > DeviceAvailabilityTransition.Both)
                    .GroupBy(static routine => routine.DeviceTransition))
                    ApplyTriggerGroupConflicts([.. group], scan, scan.Text["Enum_DeviceAvailabilityTransition_" + group.Key]);
            }

            List<AudioRoutine> steamBigPictureRoutines =
            [
                .. enabledRoutines.Where(static routine => routine.TriggerKind == RoutineTriggerKind.SteamBigPicture)
            ];
            foreach (var group in enabledRoutines.Where(static routine => routine.TriggerKind == RoutineTriggerKind.DeviceActivity)
                .GroupBy(static routine => routine.RuntimeTrigger.Activity?.IdentityKey, StringComparer.Ordinal))
                ApplyTriggerGroupConflicts([.. group], scan, scan.Text["RoutineChoice_DeviceActivity"]);
            // Either can activate with either output. Streaming and recording can also
            // overlap independently, which the stateful overlap pass handles.
            if (enabledRoutines.Any(static routine => routine.TriggerKind == RoutineTriggerKind.ObsStudio))
            {
                foreach (var output in new[] { ObsActivity.Streaming, ObsActivity.Recording })
                    ApplyTriggerGroupConflicts([.. enabledRoutines.Where(routine => routine.TriggerKind == RoutineTriggerKind.ObsStudio &&
                        (routine.RuntimeTrigger.Obs == ObsActivity.Either || routine.RuntimeTrigger.Obs == output))],
                        scan, scan.Text["Obs_Studio"]);
            }
            foreach (var power in new[] { RoutinePowerSource.PluggedIn, RoutinePowerSource.Battery })
                ApplyTriggerGroupConflicts([.. enabledRoutines.Where(routine => routine.TriggerKind == RoutineTriggerKind.PowerSource &&
                    (routine.RuntimeTrigger.PowerSource == RoutinePowerSource.Any || routine.RuntimeTrigger.PowerSource == power))],
                    scan, scan.Text["RoutineChoice_PowerSource"]);

            ApplyTriggerGroupConflicts(steamBigPictureRoutines, scan, "Steam Big Picture");

            List<AudioRoutine> scheduledRoutines =
            [
                .. enabledRoutines.Where(static routine => routine.TriggerKind == RoutineTriggerKind.Scheduled)
            ];
            ApplyScheduleTimeConflicts(scheduledRoutines, scan, nowProvider);

            foreach (IGrouping<string, AudioRoutine> group in enabledRoutines
                .Where(static routine =>
                    routine.TriggerKind == RoutineTriggerKind.Network &&
                    routine.NetworkTriggerDirection is NetworkTriggerDirection.Connect or NetworkTriggerDirection.Both &&
                    !string.IsNullOrWhiteSpace(routine.TriggerNetworkName))
                .GroupBy(static routine => NetworkHelper.NormalizeNetworkName(routine.TriggerNetworkName), StringComparer.Ordinal))
            {
                ApplyTriggerGroupConflicts([.. group], scan, scan.Text.FormatKey("Routine_ConflictConnect", group.Key));
            }

            List<AudioRoutine> disconnectAnyNetworkRoutines =
            [
                .. enabledRoutines.Where(static routine =>
                    routine.TriggerKind == RoutineTriggerKind.Network &&
                    routine.NetworkTriggerDirection == NetworkTriggerDirection.Disconnect &&
                    string.IsNullOrWhiteSpace(routine.TriggerNetworkName))
            ];

            foreach (IGrouping<string, AudioRoutine> group in enabledRoutines
                .Where(static routine =>
                    routine.TriggerKind == RoutineTriggerKind.Network &&
                    routine.NetworkTriggerDirection is NetworkTriggerDirection.Both or NetworkTriggerDirection.Disconnect &&
                    !string.IsNullOrWhiteSpace(routine.TriggerNetworkName))
                .GroupBy(static routine => NetworkHelper.NormalizeNetworkName(routine.TriggerNetworkName), StringComparer.Ordinal))
            {
                ApplyTriggerGroupConflicts([.. group, .. disconnectAnyNetworkRoutines], scan, scan.Text.FormatKey("Routine_ConflictDisconnect", group.Key));
            }

            ApplyTriggerGroupConflicts(disconnectAnyNetworkRoutines, scan, scan.Text["Routine_ConflictAnyDisconnect"]);

            if (scan.IncludeOverlaps) ApplyPossibleOverlaps(enabledRoutines, scan);
        }

        private static void ApplyTriggerGroupConflicts(
            List<AudioRoutine> routines,
            ConflictScan scan,
            string triggerLabel)
        {
            if (routines.Count < 2 || !scan.IncludesGroup(routines))
            {
                return;
            }

            ApplyEndpointActionConflicts(routines, scan, triggerLabel);
            ApplyScopedDeviceConflicts(routines, scan, triggerLabel,
                static routine => GetCommunicationsIdentity(routine.CommunicationsOutput),
                static routine => GetCommunicationsIdentity(routine.CommunicationsInput));
            foreach (var scopeGroup in routines.GroupBy(GetRoutingScope, StringComparer.OrdinalIgnoreCase))
            {
                ApplyScopedDeviceConflicts([.. scopeGroup], scan, triggerLabel,
                    static routine => GetDeviceIdentity(routine.OutputDeviceId, routine.OutputDeviceStableId),
                    static routine => GetDeviceIdentity(routine.InputDeviceId, routine.InputDeviceStableId));
            }
        }

        private static void ApplyScopedDeviceConflicts(
            List<AudioRoutine> scopedRoutines,
            ConflictScan scan,
            string triggerLabel,
            Func<AudioRoutine, (bool Stable, string Id)?> outputSelector,
            Func<AudioRoutine, (bool Stable, string Id)?> inputSelector)
        {
            Dictionary<string, HashSet<string>> outputPeersByRoutine = BuildFlowConflictPeers(scopedRoutines, outputSelector, scan, "Routine_ConflictOutput");
            Dictionary<string, HashSet<string>> inputPeersByRoutine = BuildFlowConflictPeers(scopedRoutines, inputSelector, scan, "Routine_ConflictInput");

            if (scan.IsFocused || scan.ComparingOverlaps) return;
            foreach (AudioRoutine routine in scopedRoutines)
            {
                string routineId = NormalizeRoutineId(routine.Id);
                bool hasOutputConflict = outputPeersByRoutine.TryGetValue(routineId, out HashSet<string>? outputPeers) && outputPeers.Count > 0;
                bool hasInputConflict = inputPeersByRoutine.TryGetValue(routineId, out HashSet<string>? inputPeers) && inputPeers.Count > 0;
                if (!hasOutputConflict && !hasInputConflict)
                {
                    continue;
                }

                HashSet<string> allPeers = [with(StringComparer.OrdinalIgnoreCase)];
                if (outputPeers != null) allPeers.UnionWith(outputPeers);
                if (inputPeers != null) allPeers.UnionWith(inputPeers);
                int otherCount = Math.Max(1, allPeers.Count);
                MergeSummary(scan, routineId, BuildConflictSummary(scan.Text, triggerLabel, hasOutputConflict, hasInputConflict, otherCount));
            }
        }

        private static void ApplyEndpointActionConflicts(IReadOnlyList<AudioRoutine> routines, ConflictScan scan, string triggerLabel)
        {
            Report(true, static routine => routine.OutputVolumePercent, "Routine_ConflictOutputVolume", compareLowerOnly: true);
            Report(false, static routine => routine.InputVolumePercent, "Routine_ConflictInputVolume");
            Report(true, static routine => routine.OutputMuteAction == RoutineMuteAction.Unchanged ? null : (int?)routine.OutputMuteAction, "Routine_ConflictOutputMute");
            Report(false, static routine => routine.InputMuteAction == RoutineMuteAction.Unchanged ? null : (int?)routine.InputMuteAction, "Routine_ConflictInputMute");
            Report(false, static routine => routine.InputMonitoringAction == RoutineInputMonitoringAction.Unchanged ? null : (int?)routine.InputMonitoringAction, "Routine_ConflictMonitoring", monitoring: true);
            ReportPerAppAudio(static target => target.VolumePercent, "Routine_ConflictAppVolume", compareMode: true);
            ReportPerAppAudio(static target => target.MuteAction == RoutineMuteAction.Unchanged ? null : (int?)target.MuteAction, "Routine_ConflictAppMute");

            if (routines.Any(static r => r.AppAudioRules?.Exists(static rule => rule is { HasRoute: true }) == true))
            {
                var routes = routines.SelectMany(r => EnumeratePerAppAudioTargets(r).Select(t => (Routine: r, Target: t)));
                foreach (var group in routes.GroupBy(static item => item.Target.AppKey, StringComparer.OrdinalIgnoreCase))
                {
                    if (group.Count() < 2 || !group.Any(static item => item.Target.IsRule)) continue;
                    ReportCompetingPairs(group.Where(static item => item.Target.Output.HasValue)
                        .Select(static item => (item.Routine, item.Target.Output)).ToArray(), scan, triggerLabel, "Routine_ConflictOutputTargets");
                    ReportCompetingPairs(group.Where(static item => item.Target.Input.HasValue)
                        .Select(static item => (item.Routine, item.Target.Input)).ToArray(), scan, triggerLabel, "Routine_ConflictInputTargets");
                }
            }

            void Report(bool playback, Func<AudioRoutine, decimal?> value, string description, bool monitoring = false, bool compareLowerOnly = false)
            {
                foreach (var target in routines.Where(routine => value(routine).HasValue)
                    .GroupBy(routine => monitoring ? GetMonitoringTarget(routine) : GetEndpointActionTarget(routine, playback)))
                {
                    if (target.Count() > 1) ReportGroups(target, value, description, compareLowerOnly);
                }
            }

            void ReportPerAppAudio(Func<AppTarget, decimal?> value, string description, bool compareMode = false)
            {
                var entries = new List<(string AppKey, AudioRoutine Routine, (decimal, bool, bool) Value)>();
                foreach (AudioRoutine routine in routines)
                {
                    foreach (var target in EnumeratePerAppAudioTargets(routine))
                    {
                        if (value(target) is decimal targetValue)
                        {
                            entries.Add((target.AppKey, routine, (targetValue, compareMode && target.Duck, compareMode && target.LowerOnly)));
                        }
                    }
                }

                foreach (var target in entries.GroupBy(static entry => entry.AppKey, StringComparer.OrdinalIgnoreCase))
                {
                    if (target.Count() < 2) continue;
                    ReportCompetingPairs(
                        target.DistinctBy(static entry => entry.Routine.Id, StringComparer.OrdinalIgnoreCase)
                            .Select(static entry => (entry.Routine, entry.Value)).ToArray(),
                        scan,
                        triggerLabel,
                        description,
                        static pair => pair.Item2 && pair.Item1 is > 0 and < 100);
                }
            }

            void ReportGroups(IEnumerable<AudioRoutine> group, Func<AudioRoutine, decimal?> value, string description, bool compareLowerOnly)
            {
                var distinctEntries = group
                    .DistinctBy(static routine => routine.Id, StringComparer.OrdinalIgnoreCase)
                    .Select(routine => (Routine: routine, Value: value(routine)))
                    .Where(static entry => entry.Value.HasValue)
                    .Select(entry => (entry.Routine, (entry.Value!.Value, compareLowerOnly && entry.Routine.OutputVolumeLowerOnly)))
                    .ToArray();
                ReportCompetingPairs(distinctEntries, scan, triggerLabel, description);
            }
        }

        private static void ReportCompetingPairs<T>(
            (AudioRoutine Routine, T Value)[] entries,
            ConflictScan scan,
            string triggerLabel,
            string description,
            Func<T, bool>? compounds = null)
        {
            if (entries.Length < 2) return;
            for (int i = 0; i < entries.Length; i++)
            {
                if (!scan.Includes(entries[i].Routine)) continue;
                int others = 0;
                for (int j = 0; j < entries.Length; j++)
                {
                    if (i == j) continue;
                    bool equal = EqualityComparer<T>.Default.Equals(entries[i].Value, entries[j].Value);
                    bool stacking = compounds != null && compounds(entries[i].Value) && compounds(entries[j].Value);
                    if (equal && (!stacking || !scan.IncludeOverlaps)) continue;
                    if (!scan.CanCompete(entries[i].Routine, entries[j].Routine)) continue;
                    if (equal && !scan.ComparingOverlaps)
                    {
                        scan.RecordCompounding(entries[i].Routine, entries[j].Routine);
                        continue;
                    }
                    scan.RecordPeer(entries[j].Routine, stacking ? "Routine_ConflictDuck" : description);
                    others++;
                    if (scan.ComparingOverlaps && !scan.IsFocused) break;
                }

                if (others > 0 && !scan.IsFocused)
                {
                    MergeSummary(scan, NormalizeRoutineId(entries[i].Routine.Id), DescribeConflict(scan.Text, triggerLabel, others, description));
                }
            }
        }

        private static (bool Stable, string Id)? GetEndpointActionTarget(AudioRoutine routine, bool playback)
        {
            string? stableId = playback ? routine.OutputDeviceStableId : routine.InputDeviceStableId;
            string id = playback ? routine.OutputDeviceId : routine.InputDeviceId;
            return GetDeviceIdentity(id, stableId);
        }

        // App routing changes the app's input preference but monitors the system default microphone.
        private static (bool Stable, string Id)? GetMonitoringTarget(AudioRoutine routine) =>
            routine.RouteToApplication ? null : GetEndpointActionTarget(routine, playback: false);

        private static bool HaveCompetingEndpointActions(AudioRoutine left, AudioRoutine right, bool includeOverlaps)
        {
            bool output = GetEndpointActionTarget(left, true) == GetEndpointActionTarget(right, true);
            bool input = GetEndpointActionTarget(left, false) == GetEndpointActionTarget(right, false);
            return (output && ((left.OutputVolumePercent.HasValue && right.OutputVolumePercent.HasValue &&
                (left.OutputVolumePercent != right.OutputVolumePercent || left.OutputVolumeLowerOnly != right.OutputVolumeLowerOnly)) ||
                (left.OutputMuteAction != RoutineMuteAction.Unchanged && right.OutputMuteAction != RoutineMuteAction.Unchanged && left.OutputMuteAction != right.OutputMuteAction))) ||
                (input && ((left.InputVolumePercent.HasValue && right.InputVolumePercent.HasValue && left.InputVolumePercent != right.InputVolumePercent) ||
                (left.InputMuteAction != RoutineMuteAction.Unchanged && right.InputMuteAction != RoutineMuteAction.Unchanged && left.InputMuteAction != right.InputMuteAction))) ||
                (left.InputMonitoringAction != RoutineInputMonitoringAction.Unchanged && right.InputMonitoringAction != RoutineInputMonitoringAction.Unchanged &&
                 left.InputMonitoringAction != right.InputMonitoringAction && GetMonitoringTarget(left) == GetMonitoringTarget(right)) ||
                HaveCompetingPerAppAudioActions(left, right, includeOverlaps);
        }

        private readonly record struct AppTarget(string AppKey, decimal? VolumePercent, RoutineMuteAction MuteAction, bool Duck,
            (bool Stable, string Id)? Output, (bool Stable, string Id)? Input, bool IsRule = true, bool LowerOnly = false);

        private static IEnumerable<AppTarget> EnumeratePerAppAudioTargets(AudioRoutine routine)
        {
            if (routine.RouteToApplication)
            {
                string key = RoutineTriggerPathHelper.NormalizeTriggerTarget(routine.TargetAppPath);
                if (!string.IsNullOrWhiteSpace(key))
                {
                    yield return new(key, routine.AppVolumePercent, routine.AppMuteAction, false, GetEndpointActionTarget(routine, true), GetEndpointActionTarget(routine, false), IsRule: false, LowerOnly: routine.AppVolumeLowerOnly);
                }
            }

            foreach (RoutineAppAudioRule rule in routine.EnumerateValidAppAudioRules())
            {
                // Reducing by zero leaves the level alone. Reducing by 100 always sets the level to zero.
                if (rule.Duck && rule.VolumePercent is 0 or 100)
                    yield return new(rule.NormalizedTargetKey, rule.VolumePercent == 0 ? null : 0m, rule.MuteAction, false, GetCommunicationsIdentity(rule.Output), GetCommunicationsIdentity(rule.Input));
                else
                    yield return new(rule.NormalizedTargetKey, rule.VolumePercent, rule.MuteAction, rule.Duck, GetCommunicationsIdentity(rule.Output), GetCommunicationsIdentity(rule.Input), LowerOnly: rule.LowerOnly);
            }
        }

        private static bool HaveCompetingPerAppAudioActions(AudioRoutine left, AudioRoutine right, bool includeOverlaps)
        {
            if ((!left.RouteToApplication && !left.HasAppAudioRules) || (!right.RouteToApplication && !right.HasAppAudioRules))
            {
                return false;
            }

            foreach (var leftTarget in EnumeratePerAppAudioTargets(left))
            {
                foreach (var rightTarget in EnumeratePerAppAudioTargets(right))
                {
                    if (!string.Equals(leftTarget.AppKey, rightTarget.AppKey, StringComparison.OrdinalIgnoreCase))
                    {
                        continue;
                    }

                    if (HasConflictingTarget(leftTarget.Output, rightTarget.Output)
                        || HasConflictingTarget(leftTarget.Input, rightTarget.Input)
                        || (leftTarget.VolumePercent.HasValue && rightTarget.VolumePercent.HasValue && (leftTarget.VolumePercent != rightTarget.VolumePercent || leftTarget.Duck != rightTarget.Duck || leftTarget.LowerOnly != rightTarget.LowerOnly
                        || (includeOverlaps && leftTarget.Duck && rightTarget.Duck)))
                        || (leftTarget.MuteAction != RoutineMuteAction.Unchanged && rightTarget.MuteAction != RoutineMuteAction.Unchanged && leftTarget.MuteAction != rightTarget.MuteAction))
                    {
                        return true;
                    }
                }
            }

            return false;
        }

        private static string GetRoutingScope(AudioRoutine routine) => routine.RouteToApplication
            ? "app:" + RoutineTriggerPathHelper.NormalizeTriggerTarget(routine.TargetAppPath) : "system";

        private static void ApplyScheduleTimeConflicts(
            List<AudioRoutine> scheduledRoutines,
            ConflictScan scan,
            Func<DateTime> nowProvider)
        {
            if (scheduledRoutines.Count < 2 || !scan.IncludesGroup(scheduledRoutines))
            {
                return;
            }

            DateTime nowUtc = RoutineScheduleCalculator.NormalizeToUtc(nowProvider());
            DateTime horizonStartUtc = RoutineScheduleCalculator.TruncateToMinute(nowUtc);
            DateTime horizonEndUtc = horizonStartUtc.AddDays(8);
            // Each expanded trigger is its own projection. Reference keys avoid ambiguous concatenated
            // routine/trigger IDs and a second lookup table for the editor's focused scan.
            Dictionary<AudioRoutine, ScheduleConflictAccumulator> conflicts = [with(ReferenceEqualityComparer.Instance)];
            Dictionary<AudioRoutine, IReadOnlyList<ScheduleConflictOccurrence>> occurrenceCache = [with(ReferenceEqualityComparer.Instance)];

            for (int i = 0; i < scheduledRoutines.Count; i++)
            {
                AudioRoutine left = scheduledRoutines[i];
                if (!scan.Includes(left)) continue;
                IReadOnlyList<ScheduleConflictOccurrence> leftOccurrences = GetOrCreateOccurrences(
                    occurrenceCache,
                    left,
                    horizonStartUtc,
                    horizonEndUtc);

                for (int j = scan.FirstPeerIndex(i); j < scheduledRoutines.Count; j++)
                {
                    AudioRoutine right = scheduledRoutines[j];
                    if (string.Equals(left.Id, right.Id, StringComparison.OrdinalIgnoreCase)) continue;
                    if (AreConditionsMutuallyExclusive(left.Conditions, right.Conditions)) continue;
                    bool sameRoutingScope = string.Equals(GetRoutingScope(left), GetRoutingScope(right), StringComparison.OrdinalIgnoreCase);
                    bool hasCommsOutputConflict = HasConflictingTarget(GetCommunicationsIdentity(left.CommunicationsOutput), GetCommunicationsIdentity(right.CommunicationsOutput));
                    bool hasCommsInputConflict = HasConflictingTarget(GetCommunicationsIdentity(left.CommunicationsInput), GetCommunicationsIdentity(right.CommunicationsInput));
                    if (!sameRoutingScope && !hasCommsOutputConflict && !hasCommsInputConflict && !HaveCompetingEndpointActions(left, right, scan.IncludeOverlaps)) continue;
                    IReadOnlyList<ScheduleConflictOccurrence> rightOccurrences = GetOrCreateOccurrences(
                        occurrenceCache,
                        right,
                        horizonStartUtc,
                        horizonEndUtc);

                    if (!TryGetScheduleOverlap(leftOccurrences, rightOccurrences, out HashSet<DayOfWeek> leftOverlapDays, out HashSet<DayOfWeek> rightOverlapDays))
                    {
                        continue;
                    }

                    ApplyEndpointActionConflicts([left, right], scan, scan.Text["RoutineChoice_Scheduled"]);
                    bool hasOutputConflict = hasCommsOutputConflict || (sameRoutingScope && HasConflictingTarget(GetDeviceIdentity(left.OutputDeviceId, left.OutputDeviceStableId), GetDeviceIdentity(right.OutputDeviceId, right.OutputDeviceStableId)));
                    bool hasInputConflict = hasCommsInputConflict || (sameRoutingScope && HasConflictingTarget(GetDeviceIdentity(left.InputDeviceId, left.InputDeviceStableId), GetDeviceIdentity(right.InputDeviceId, right.InputDeviceStableId)));

                    scan.RecordPeer(right, "Routine_ConflictSchedule");
                    if (hasOutputConflict) scan.RecordPeer(right, "Routine_ConflictOutput");
                    if (hasInputConflict) scan.RecordPeer(right, "Routine_ConflictInput");
                    if (scan.IsFocused) continue;
                    AddScheduleConflict(conflicts, left, right.Id, leftOverlapDays, hasOutputConflict, hasInputConflict);
                    AddScheduleConflict(conflicts, right, left.Id, rightOverlapDays, hasOutputConflict, hasInputConflict);
                }
            }

            foreach ((AudioRoutine routine, ScheduleConflictAccumulator accumulator) in conflicts)
            {
                if (accumulator.HasOutputConflict || accumulator.HasInputConflict)
                {
                    MergeSummary(scan, NormalizeRoutineId(routine.Id), BuildConflictSummary(scan.Text, scan.Text["RoutineChoice_Scheduled"], accumulator.HasOutputConflict, accumulator.HasInputConflict, accumulator.OtherRoutineIds.Count));
                }

                bool overlapsDaily = routine.ScheduleDays.Count == 0 && accumulator.OverlapDays.Count == 7;
                string summary = BuildScheduleConflictSummary(scan.Text, accumulator.OtherRoutineIds.Count, overlapsDaily, accumulator.OverlapDays, routine.ScheduleTime);
                MergeSummary(scan, NormalizeRoutineId(routine.Id), summary);
            }
        }

        private static IReadOnlyList<ScheduleConflictOccurrence> GetOrCreateOccurrences(
            Dictionary<AudioRoutine, IReadOnlyList<ScheduleConflictOccurrence>> occurrenceCache,
            AudioRoutine routine,
            DateTime horizonStartUtc,
            DateTime horizonEndUtc)
        {
            if (occurrenceCache.TryGetValue(routine, out IReadOnlyList<ScheduleConflictOccurrence>? cached))
            {
                return cached;
            }

            if (!RoutineScheduleCalculator.TryResolveRoutineTimeZone(routine.ScheduleTimeZoneId, out var routineTimeZone))
                return occurrenceCache[routine] = [];
            DateOnly startDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(horizonStartUtc, routineTimeZone));
            if (routine.RuntimeTrigger.EndTime < routine.ScheduleTime && startDate != DateOnly.MinValue)
                startDate = startDate.AddDays(-1);
            DateOnly endDate = DateOnly.FromDateTime(TimeZoneInfo.ConvertTimeFromUtc(horizonEndUtc, routineTimeZone));
            List<ScheduleConflictOccurrence> occurrences = [];

            for (DateOnly localDate = startDate; localDate <= endDate; localDate = localDate.AddDays(1))
            {
                if (routine.ScheduleDays.Count > 0 && !routine.ScheduleDays.Contains(localDate.DayOfWeek))
                {
                    continue;
                }

                DateTime occurrenceUtc;
                DateTime end;
                if (routine.RuntimeTrigger.EndTime.HasValue)
                {
                    if (!RoutineScheduleCalculator.TryGetRange(routine.RuntimeTrigger, localDate, routineTimeZone, out occurrenceUtc, out end))
                        continue;
                }
                else
                {
                    if (!RoutineScheduleCalculator.TryCreateScheduledOccurrenceUtc(localDate, routine.ScheduleTime, routineTimeZone, out occurrenceUtc))
                        continue;
                    end = occurrenceUtc.AddTicks(1);
                }
                if (end <= horizonStartUtc || occurrenceUtc > horizonEndUtc) continue;
                occurrences.Add(new ScheduleConflictOccurrence(occurrenceUtc, end, localDate.DayOfWeek));
            }

            occurrenceCache[routine] = occurrences;
            return occurrences;
        }

        private static Dictionary<string, HashSet<string>> BuildFlowConflictPeers(
            IReadOnlyList<AudioRoutine> routines,
            Func<AudioRoutine, (bool Stable, string Id)?> getTargetId,
            ConflictScan scan,
            string reason)
        {
            Dictionary<string, HashSet<string>> peersByRoutine = [with(StringComparer.OrdinalIgnoreCase)];
            var targeted = routines
                .Select(routine => (Routine: routine, Target: getTargetId(routine)))
                .Where(static entry => entry.Target.HasValue)
                .ToArray();
            for (int i = 0; i < targeted.Length; i++)
            {
                if (!scan.Includes(targeted[i].Routine)) continue;
                for (int j = scan.FirstPeerIndex(i); j < targeted.Length; j++)
                {
                    if (string.Equals(targeted[i].Routine.Id, targeted[j].Routine.Id, StringComparison.OrdinalIgnoreCase)) continue;
                    if (!HasConflictingTarget(targeted[i].Target, targeted[j].Target)) continue;
                    if (!scan.CanCompete(targeted[i].Routine, targeted[j].Routine)) continue;

                    scan.RecordPeer(targeted[j].Routine, reason);
                    if (scan.IsFocused) continue;
                    string leftId = NormalizeRoutineId(targeted[i].Routine.Id);
                    string rightId = NormalizeRoutineId(targeted[j].Routine.Id);
                    if (scan.ComparingOverlaps)
                    {
                        MergeSummary(scan, leftId, OverlapWarning);
                        MergeSummary(scan, rightId, OverlapWarning);
                        continue;
                    }
                    if (!peersByRoutine.TryGetValue(leftId, out HashSet<string>? leftPeers))
                    {
                        leftPeers = [with(StringComparer.OrdinalIgnoreCase)];
                        peersByRoutine[leftId] = leftPeers;
                    }
                    if (!peersByRoutine.TryGetValue(rightId, out HashSet<string>? rightPeers))
                    {
                        rightPeers = [with(StringComparer.OrdinalIgnoreCase)];
                        peersByRoutine[rightId] = rightPeers;
                    }

                    leftPeers.Add(rightId);
                    rightPeers.Add(leftId);
                }
            }

            return peersByRoutine;
        }

        internal static bool AreConditionsMutuallyExclusive(RoutineConditions? left, RoutineConditions? right)
        {
            if (left == null || right == null || !left.HasRequirements || !right.HasRequirements)
            {
                return false;
            }

            if (left.Obs.HasValue && right.Obs.HasValue &&
                (Excludes(left.Obs.Value, right.Obs.Value) || Excludes(right.Obs.Value, left.Obs.Value))) return true;

            static bool Excludes(ObsRequirement active, ObsRequirement other) => active switch
            {
                ObsRequirement.Streaming => other is ObsRequirement.Idle or ObsRequirement.NotStreaming,
                ObsRequirement.Recording => other is ObsRequirement.Idle or ObsRequirement.NotRecording,
                ObsRequirement.Either => other == ObsRequirement.Idle,
                _ => false,
            };

            if (left.PowerSource != RoutinePowerSource.Any && right.PowerSource != RoutinePowerSource.Any && left.PowerSource != right.PowerSource)
                return true;
            if (left.Activity != null && right.Activity != null && left.ActivityRequired != right.ActivityRequired &&
                left.Activity.IdentityKey == right.Activity.IdentityKey) return true;

            if (!string.IsNullOrWhiteSpace(left.ConnectedNetwork) && !string.IsNullOrWhiteSpace(right.ConnectedNetwork))
            {
                string leftNetwork = NetworkHelper.NormalizeNetworkName(left.ConnectedNetwork);
                string rightNetwork = NetworkHelper.NormalizeNetworkName(right.ConnectedNetwork);
                if (string.Equals(leftNetwork, rightNetwork, StringComparison.Ordinal)
                    && left.NetworkMustBeConnected != right.NetworkMustBeConnected)
                {
                    return true;
                }
            }

            if (!string.IsNullOrWhiteSpace(left.ApplicationPath) && !string.IsNullOrWhiteSpace(right.ApplicationPath))
            {
                string leftApp = RoutineTriggerPathHelper.NormalizeTriggerTarget(left.ApplicationPath);
                string rightApp = RoutineTriggerPathHelper.NormalizeTriggerTarget(right.ApplicationPath);
                if (string.Equals(leftApp, rightApp, StringComparison.OrdinalIgnoreCase))
                {
                    bool opposite = left.ApplicationStateRequired != right.ApplicationStateRequired;
                    var positive = left.ApplicationStateRequired ? left : right;
                    var negative = left.ApplicationStateRequired ? right : left;
                    if (left.ApplicationState == RoutineApplicationState.Foreground && right.ApplicationState == RoutineApplicationState.Foreground)
                    {
                        // Excluding one window does not exclude every window of that application.
                        if (opposite && (negative.ForegroundTitlePattern.Length == 0 ||
                            positive.ForegroundTitleMatchMode == negative.ForegroundTitleMatchMode &&
                            string.Equals(positive.ForegroundTitlePattern, negative.ForegroundTitlePattern,
                                positive.ForegroundTitleMatchMode == ApplicationTriggerTitleMatchMode.Regex
                                    ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase))) return true;
                        if (!opposite && left.ApplicationStateRequired &&
                            left.ForegroundTitleMatchMode == ApplicationTriggerTitleMatchMode.Exact &&
                            right.ForegroundTitleMatchMode == ApplicationTriggerTitleMatchMode.Exact &&
                            left.ForegroundTitlePattern.Length > 0 && right.ForegroundTitlePattern.Length > 0 &&
                            !string.Equals(left.ForegroundTitlePattern, right.ForegroundTitlePattern, StringComparison.OrdinalIgnoreCase)) return true;
                    }
                    else if (opposite && (left.ApplicationState == right.ApplicationState ||
                        negative.ApplicationState == RoutineApplicationState.Running)) return true;
                }
            }

            if (left.Website != null && left.Website == right.Website && left.WebsiteAudioRequired != right.WebsiteAudioRequired)
                return true;
            static bool Opposite(bool? a, bool? b) => a.HasValue && b.HasValue && a != b;
            if (Opposite(left.DefaultInputMuted, right.DefaultInputMuted) || Opposite(left.DefaultOutputMuted, right.DefaultOutputMuted))
                return true;

            static bool DeviceConflict(RoutineDeviceReference? a, bool availableA, bool defaultA, bool communicationsA, bool? mutedA,
                RoutineDeviceReference? b, bool availableB, bool defaultB, bool communicationsB, bool? mutedB)
            {
                if (a is not { IsValid: true } || b is not { IsValid: true } || a.Playback != b.Playback) return false;
                if (GetCommunicationsIdentity(a) is not { } idA || GetCommunicationsIdentity(b) is not { } idB) return false;
                return idA == idB ? availableA != availableB || Opposite(mutedA, mutedB)
                    : idA.Stable == idB.Stable && (defaultA && defaultB || communicationsA && communicationsB);
            }

            static bool ConflictsWith(RoutineDeviceReference? item, bool available, bool normal, bool communications, bool? muted, RoutineConditions other) =>
                normal && item != null && Opposite(muted, item.Playback ? other.DefaultOutputMuted : other.DefaultInputMuted)
                || DeviceConflict(item, available, normal, communications, muted, other.Device, other.DeviceAvailable, other.DeviceMustBeDefault,
                    other.DeviceMustBeCommunicationsDefault, other.DeviceMuted)
                || DeviceConflict(item, available, normal, communications, muted, other.SecondDevice, other.SecondDeviceAvailable,
                    other.SecondDeviceMustBeDefault, other.SecondDeviceMustBeCommunicationsDefault, other.SecondDeviceMuted);

            static bool Conflicts(RoutineConditions a, RoutineConditions b) =>
                ConflictsWith(a.Device, a.DeviceAvailable, a.DeviceMustBeDefault, a.DeviceMustBeCommunicationsDefault, a.DeviceMuted, b)
                || ConflictsWith(a.SecondDevice, a.SecondDeviceAvailable, a.SecondDeviceMustBeDefault, a.SecondDeviceMustBeCommunicationsDefault, a.SecondDeviceMuted, b);

            if (Conflicts(left, right) || Conflicts(right, left)) return true;

            if (left.TimeWindow != null && right.TimeWindow != null
                && AreTimeWindowsDisjoint(left.TimeWindow, right.TimeWindow))
            {
                return true;
            }

            return false;
        }

        private static bool AreTimeWindowsDisjoint(RoutineTimeWindow left, RoutineTimeWindow right)
        {
            if (!string.Equals(left.TimeZoneId, right.TimeZoneId, StringComparison.OrdinalIgnoreCase))
            {
                return false;
            }

            List<(int Start, int End)>[] leftByDay = BuildWeeklyMinuteIntervals(left);
            List<(int Start, int End)>[] rightByDay = BuildWeeklyMinuteIntervals(right);
            for (int day = 0; day < 7; day++)
            {
                foreach ((int leftStart, int leftEnd) in leftByDay[day])
                {
                    foreach ((int rightStart, int rightEnd) in rightByDay[day])
                    {
                        if (leftStart < rightEnd && rightStart < leftEnd)
                        {
                            return false;
                        }
                    }
                }
            }

            return true;
        }

        private static List<(int Start, int End)>[] BuildWeeklyMinuteIntervals(RoutineTimeWindow window)
        {
            var result = new List<(int Start, int End)>[7];
            for (int day = 0; day < 7; day++)
            {
                result[day] = [];
            }

            bool[] activeDays = new bool[7];
            if (window.Days.IsDefaultOrEmpty)
            {
                Array.Fill(activeDays, true);
            }
            else
            {
                foreach (DayOfWeek day in window.Days)
                {
                    int idx = (int)day;
                    if (idx is >= 0 and < 7) activeDays[idx] = true;
                }
            }

            int startMin = (window.Start.Hour * 60) + window.Start.Minute;
            int endMin = (window.End.Hour * 60) + window.End.Minute;
            for (int day = 0; day < 7; day++)
            {
                if (!activeDays[day]) continue;
                if (window.AllDay)
                {
                    result[day].Add((0, 1440));
                }
                else if (endMin > startMin)
                {
                    result[day].Add((startMin, endMin));
                }
                else
                {
                    result[day].Add((startMin, 1440));
                    if (endMin > 0)
                    {
                        result[(day + 1) % 7].Add((0, endMin));
                    }
                }
            }

            return result;
        }

        private static string BuildConflictSummary(LocalizationService text, string triggerLabel, bool hasOutputConflict, bool hasInputConflict, int otherCount)
        {
            string key = (hasOutputConflict, hasInputConflict) switch
            {
                (true, true) => "Routine_ConflictBothTargets",
                (true, false) => "Routine_ConflictOutputTargets",
                _ => "Routine_ConflictInputTargets",
            };
            return DescribeConflict(text, triggerLabel, otherCount, key);
        }

        private static string DescribeConflict(LocalizationService text, string triggerLabel, int otherCount, string key) =>
            text.FormatKey(otherCount == 1 ? "Routine_ConflictOne" : "Routine_ConflictMany", triggerLabel, otherCount, text[key]);

        private static string BuildScheduleConflictSummary(LocalizationService text, int otherCount, bool overlapsDaily, HashSet<DayOfWeek> overlapDays, TimeOnly scheduleTime)
        {
            string overlapLabel = overlapsDaily
                ? text["Routine_ConflictDaily"]
                : string.Join(", ", overlapDays.OrderBy(static day => (int)day).Select(day => text.FormatValue(day)));

            return text.FormatKey(otherCount == 1 ? "Routine_ConflictTimeOne" : "Routine_ConflictTimeMany",
                otherCount, text.FormatScheduleTime(scheduleTime), overlapLabel);
        }

        private static void MergeSummary(ConflictScan scan, string routineId, string summary)
        {
            if (scan.IsFocused) return;
            string normalized = scan.ComparingOverlaps || summary == OverlapWarning ? scan.Text["Routine_ConflictOverlap"] : summary.Trim();
            if (string.IsNullOrWhiteSpace(normalized))
            {
                return;
            }

            if (!scan.Summaries.TryGetValue(routineId, out string? existing) || string.IsNullOrWhiteSpace(existing))
            {
                scan.Summaries[routineId] = normalized;
                return;
            }

            if (existing.Contains(normalized, StringComparison.Ordinal))
            {
                return;
            }

            scan.Summaries[routineId] = scan.ComparingOverlaps ? $"{existing}\n{normalized}" : $"{existing} {normalized}";
        }

        private static bool TryGetScheduleOverlap(
            IReadOnlyList<ScheduleConflictOccurrence> leftOccurrences,
            IReadOnlyList<ScheduleConflictOccurrence> rightOccurrences,
            out HashSet<DayOfWeek> leftOverlapDays,
            out HashSet<DayOfWeek> rightOverlapDays)
        {
            leftOverlapDays = [];
            rightOverlapDays = [];

            if (leftOccurrences.Count == 0 || rightOccurrences.Count == 0)
            {
                return false;
            }

            // The eight-day horizon contains at most a handful of occurrences per trigger.
            // Avoid building a dictionary of lists for every pair on each edit.
            for (int i = 0; i < leftOccurrences.Count; i++)
            {
                var left = leftOccurrences[i];
                for (int j = 0; j < rightOccurrences.Count; j++)
                {
                    var right = rightOccurrences[j];
                    if (left.UtcTime >= right.EndUtc || right.UtcTime >= left.EndUtc) continue;
                    leftOverlapDays.Add(left.LocalDay);
                    rightOverlapDays.Add(right.LocalDay);
                }
            }

            return leftOverlapDays.Count > 0 && rightOverlapDays.Count > 0;
        }

        private static void AddScheduleConflict(
            Dictionary<AudioRoutine, ScheduleConflictAccumulator> conflicts,
            AudioRoutine routine,
            string otherRoutineId,
            HashSet<DayOfWeek> overlapDays,
            bool hasOutputConflict,
            bool hasInputConflict)
        {
            if (!conflicts.TryGetValue(routine, out ScheduleConflictAccumulator? accumulator))
            {
                accumulator = new ScheduleConflictAccumulator();
                conflicts[routine] = accumulator;
            }

            accumulator.OtherRoutineIds.Add(otherRoutineId);
            accumulator.OverlapDays.UnionWith(overlapDays);
            accumulator.HasOutputConflict |= hasOutputConflict;
            accumulator.HasInputConflict |= hasInputConflict;
        }

        private static (bool Stable, string Id)? GetDeviceIdentity(string? id, string? stableId) =>
            !string.IsNullOrEmpty(stableId) ? (true, stableId) : !string.IsNullOrWhiteSpace(id) ? (false, id.ToUpperInvariant()) : null;

        private static (bool Stable, string Id)? GetCommunicationsIdentity(RoutineDeviceReference? target) =>
            target == null ? null : GetDeviceIdentity(target.Id, target.StableId);

        private static bool HasConflictingTarget((bool Stable, string Id)? leftTargetId, (bool Stable, string Id)? rightTargetId)
        {
            return leftTargetId.HasValue && rightTargetId.HasValue && leftTargetId != rightTargetId;
        }

        private sealed class ScheduleConflictAccumulator
        {
            public HashSet<string> OtherRoutineIds { get; } = [with(StringComparer.OrdinalIgnoreCase)];
            public HashSet<DayOfWeek> OverlapDays { get; } = [];
            public bool HasOutputConflict { get; set; }
            public bool HasInputConflict { get; set; }
        }

        private readonly record struct ScheduleConflictOccurrence(DateTime UtcTime, DateTime EndUtc, DayOfWeek LocalDay);

        private static string NormalizeRoutineId(string? routineId)
        {
            return string.IsNullOrWhiteSpace(routineId)
                ? "unknown"
                : routineId.Trim();
        }
    }
}
