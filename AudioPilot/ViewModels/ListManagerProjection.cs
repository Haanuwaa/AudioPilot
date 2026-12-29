using System.Globalization;
using AudioPilot.Localization;
using AudioPilot.Models;
using NAudio.CoreAudioApi;

namespace AudioPilot.ViewModels;

internal enum ListManagerMode { Output, Input, Routines }

internal sealed record ListManagerDeviceInventory(
    IReadOnlyList<CycleDevice> Active, IReadOnlyDictionary<Role, string> Defaults, IReadOnlyList<Role> UnreadableRoles,
    bool IsComplete = true);

internal sealed record ListManagerRow(object Item, string Id, string Name, int? Position, string Status, string Summary,
    bool? Connected = null, bool NeedsAttention = false, int? DuplicateOfPosition = null, string? DefaultRoles = null,
    string? ResolvedDeviceId = null, decimal? MaxVolumePercent = null, int? StereoBalancePercent = null)
{
    public string Title => Position is { } position ? $"{position}. {Name}" : Name;
    public string Subtitle => string.IsNullOrEmpty(DefaultRoles) ? Summary : $"Default for {DefaultRoles}";
    public Func<LocalizationService, string> TitlePresentation => FormatTitle;
    public Func<LocalizationService, string> NameWithBadgesPresentation => FormatNameWithBadges;
    public Func<LocalizationService, string> SubtitlePresentation => FormatSubtitle;
    public Func<LocalizationService, string> RowPresentation => FormatRow;
    public Func<LocalizationService, string> StatusPresentation => FormatStatus;

    private string FormatTitle(LocalizationService localization) => AddBadges(Title, localization);

    private string FormatNameWithBadges(LocalizationService localization) => AddBadges(Name, localization);

    private string AddBadges(string baseTitle, LocalizationService localization)
    {
        if (!Position.HasValue || (!MaxVolumePercent.HasValue && !StereoBalancePercent.HasValue))
        {
            return baseTitle;
        }

        List<string> badges = [];
        if (MaxVolumePercent is decimal cap)
        {
            badges.Add(localization.FormatKey("Device_VolumeCapBadge", VolumePercent.Format(cap)));
        }

        if (StereoBalancePercent is int balance && balance != 0)
        {
            badges.Add(localization.FormatKey(balance < 0 ? "Device_StereoBalanceLeftBadge" : "Device_StereoBalanceRightBadge", Math.Abs(balance)));
        }

        return badges.Count > 0 ? $"{baseTitle} ({string.Join(", ", badges)})" : baseTitle;
    }

    internal string FormatStatus(LocalizationService localization)
    {
        if (Item is AudioRoutine routine)
        {
            string status = routine.StatusPresentation(localization);
            return NeedsAttention ? localization.FormatKey("Manage_RoutineAttention", status) : status;
        }
        return localization[DuplicateOfPosition.HasValue ? "Manage_Duplicate" : Connected switch
        {
            true => "Manage_ConnectedRow",
            false => "Manage_DisconnectedRow",
            _ => "Manage_StatusUnavailable",
        }];
    }

    private string FormatSubtitle(LocalizationService localization) =>
        Item is AudioRoutine routine ? routine.TriggerPresentation(localization)
            : DuplicateOfPosition is int duplicate ? localization.FormatKey("Manage_EntryMatch", duplicate)
            : string.IsNullOrEmpty(DefaultRoles) ? string.Empty : localization.FormatKey("Manage_DefaultFor", FormatRoles(DefaultRoles, localization));

    private string FormatRow(LocalizationService localization)
    {
        string status = FormatStatus(localization);
        string summary = FormatSubtitle(localization);
        return string.IsNullOrEmpty(summary) ? status : $"{status} · {summary}";
    }

    internal static string FormatRoles(string roles, LocalizationService localization) => string.Join(", ",
        roles.Split(", ", StringSplitOptions.RemoveEmptyEntries).Select(role => role switch
        {
            nameof(Role.Communications) => localization["Ui_Communications"],
            nameof(Role.Console) => localization["Ui_Console"],
            nameof(Role.Multimedia) => localization["Picker_MultimediaRole"],
            _ => role,
        }));

}

internal static class ListManagerProjection
{
    internal const int AttentionFilter = 3;

    private static readonly LocalizationService[] AdditionalSearchLanguages = [.. LocalizationService.Languages
        .Where(static option => option.Code is not ("System" or "en"))
        .Select(static option => new LocalizationService(option.Code))];

    internal static ListManagerRow[] BuildDeviceRows(IReadOnlyList<CycleDevice> configured, ListManagerDeviceInventory? inventory, bool includeOutputPolicy = true)
    {
        Dictionary<string, CycleDevice> active = PersistedAudioDeviceResolver.IndexAvailableDevices(inventory?.Active ?? []);
        CycleDevice?[] matches = PersistedAudioDeviceResolver.MatchConfiguredDevices(configured, active,
            exactOnly: inventory?.IsComplete == false, reportDuplicates: true);
        var resolvedPositions = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        for (int index = 0; index < matches.Length; index++)
        {
            if (matches[index] is not { } endpoint) continue;
            bool exact = string.Equals(endpoint.Id, configured[index].Id, StringComparison.OrdinalIgnoreCase);
            if (!resolvedPositions.TryGetValue(endpoint.Id, out int previous)
                || (exact && !string.Equals(endpoint.Id, configured[previous].Id, StringComparison.OrdinalIgnoreCase)))
                resolvedPositions[endpoint.Id] = index;
        }

        var defaultRoles = inventory?.Defaults.ToLookup(static pair => pair.Value, static pair => pair.Key, StringComparer.OrdinalIgnoreCase);
        var rows = new List<ListManagerRow>(configured.Count + active.Count);
        for (int index = 0; index < configured.Count; index++)
        {
            CycleDevice item = configured[index];
            CycleDevice? match = matches[index];
            decimal? maxVolumePercent = includeOutputPolicy ? Services.Audio.OutputVolumeCapPolicy.NormalizeCap(item.MaxVolumePercent) : null;
            int? stereoBalancePercent = includeOutputPolicy ? Services.Audio.OutputStereoBalancePolicy.NormalizeBalance(item.StereoBalancePercent) : null;
            if (match != null && resolvedPositions[match.Id] != index)
            {
                int position = resolvedPositions[match.Id] + 1;
                rows.Add(new(item, item.Id, item.Name, index + 1, "Duplicate", $"Same device as entry {position}", DuplicateOfPosition: position,
                    MaxVolumePercent: maxVolumePercent,
                    StereoBalancePercent: stereoBalancePercent));
                continue;
            }
            bool? connected = match != null ? true : inventory is { IsComplete: true } ? false : null;
            string status = connected switch { true => "Connected", false => "Disconnected", _ => "Status unavailable" };
            rows.Add(new(item, item.Id, match?.Name ?? item.Name, index + 1, status, string.Empty, connected,
                DefaultRoles: match == null ? null : string.Join(", ", defaultRoles![match.Id]), ResolvedDeviceId: match?.Id,
                MaxVolumePercent: maxVolumePercent,
                StereoBalancePercent: stereoBalancePercent));
        }
        foreach (CycleDevice item in active.Values)
            if (!resolvedPositions.ContainsKey(item.Id))
                rows.Add(new(item, item.Id, item.Name, null, "Connected", string.Empty, true, DefaultRoles: string.Join(", ", defaultRoles![item.Id]), ResolvedDeviceId: item.Id));
        return [.. rows];
    }

    internal static ListManagerRow BuildRoutineRow(AudioRoutine routine)
    {
        bool issue = RoutineReviewState.Capture(routine).NeedsAttention();
        string status = issue ? $"{routine.StatusLabel} · Needs attention" : routine.StatusLabel;
        return new(routine, routine.Id, routine.Name, routine.DisplayOrder, status, routine.TriggerSummary, NeedsAttention: issue);
    }

    internal static ListManagerRow[] GetVisibleRows(IEnumerable<ListManagerRow> all, ListManagerMode mode, string search, int filter, int sort,
        Dictionary<AudioRoutine, string[]>? routineSummaries = null)
    {
        string query = search.Trim();
        IEnumerable<ListManagerRow> rows = mode == ListManagerMode.Routines
            ? all.Where(row => filter switch
            {
                1 => ((AudioRoutine)row.Item).Enabled,
                2 => !((AudioRoutine)row.Item).Enabled,
                AttentionFilter => row.NeedsAttention,
                _ => true,
            })
            : all.Where(row => filter == 3 ? row.Position == null : row.Position != null && (filter switch
            {
                1 => row.Connected == true,
                2 => row.Connected == false,
                _ => true,
            }));
        if (query.Length != 0)
        {
            CompareInfo compare = CultureInfo.CurrentCulture.CompareInfo;
            bool Contains(string text) => compare.IndexOf(text, query, CompareOptions.IgnoreCase | CompareOptions.IgnoreNonSpace) >= 0;
            rows = rows.Where(row =>
            {
                if (Contains(row.Name)) return true;
                if (row.Item is CycleDevice device) return Contains(device.Name);
                if (row.Item is not AudioRoutine routine) return false;
                if (Contains(routine.Hotkey) || Contains(row.Subtitle)) return true;
                // Format only as far as the first match. Later refinements can reuse
                // those entries until the list projection changes or the query clears.
                bool conditions = routine.HasConditions;
                // Only the primary schedule and routine options can make the detailed
                // trigger different from the compact subtitle. Avoid formatting it twice.
                bool details = routine.TriggerKind == RoutineTriggerKind.Scheduled || routine.HasRoutineDetailsOptions;
                int length = (conditions ? 4 : 3) * (1 + AdditionalSearchLanguages.Length) - 1;
                if (routineSummaries == null || !routineSummaries.TryGetValue(routine, out string[]? summaries) || summaries.Length != length)
                {
                    summaries = new string[length];
                    routineSummaries?[routine] = summaries;
                }
                if (Contains(summaries[0] ??= routine.TargetSummary)
                    || details && Contains(summaries[1] ??= routine.RoutineDetailsTriggerSummary)
                    || conditions && Contains(summaries[2] ??= routine.ConditionsSummary)) return true;
                int index = conditions ? 3 : 2;
                foreach (var language in AdditionalSearchLanguages)
                {
                    if (language.ContainsForSearch(summaries[index] ??= routine.BuildTriggerSummary(true, language), query)
                        || details && language.ContainsForSearch(summaries[index + 1] ??= routine.BuildTriggerSummary(false, language), query)
                        || language.ContainsForSearch(summaries[index + 2] ??= routine.BuildTargetSummary(Environment.NewLine, language), query)
                        || conditions && language.ContainsForSearch(summaries[index + 3] ??= routine.Conditions.BuildSummary(localization: language), query)) return true;
                    index += conditions ? 4 : 3;
                }
                return false;
            });
        }
        return sort switch
        {
            1 => [.. rows.OrderBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase)],
            2 => [.. rows.OrderBy(row => row.Status, StringComparer.CurrentCultureIgnoreCase).ThenBy(row => row.Name, StringComparer.CurrentCultureIgnoreCase)],
            _ => [.. rows.OrderBy(row => row.Position).ThenBy(row => row.Position == null ? row.Name : string.Empty, StringComparer.CurrentCultureIgnoreCase)],
        };
    }
}
