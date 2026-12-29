using AudioPilot.Models;
using AudioPilot.Services.Routines;

namespace AudioPilot.ViewModels;

public enum RoutineIndicator { None, Active, Waiting, Warning, Failed, Skipped, Restoring, Restored, Succeeded, Disabled }

/// <summary>Shared by the Diagnostics snapshot and the full list's Needs attention filter.</summary>
internal static class RoutineReviewState
{
    internal static RoutineActivity Capture(AudioRoutine routine)
    {
        var state = RoutineActivity.None;
        if (routine.HasConflict) state |= RoutineActivity.Conflict;
        if (routine.HasHotkeyWarning) state |= RoutineActivity.ShortcutWarning;
        return state | (routine.LastRunState switch
        {
            RoutineLastRunState.Failed => RoutineActivity.LastFailed,
            RoutineLastRunState.Skipped when routine.LastRunSkipCode is "routine-condition-invalid"
                or "routine-condition-unavailable" or Cli.CliRoutineExecutionPolicy.TargetAppUnavailableCode
                => RoutineActivity.LastSkipped | RoutineActivity.BlockedSkip,
            RoutineLastRunState.Skipped => RoutineActivity.LastSkipped,
            _ => RoutineActivity.None,
        });
    }

    internal static bool NeedsAttention(this RoutineActivity state) =>
        (state & (RoutineActivity.Conflict | RoutineActivity.LastFailed | RoutineActivity.ShortcutWarning | RoutineActivity.BlockedSkip)) != 0;
}
