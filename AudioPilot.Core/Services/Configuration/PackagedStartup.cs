using Windows.ApplicationModel;

namespace AudioPilot.Services.Configuration;

// The package manifest owns this task. Never create a Run entry or a scheduled task
// pointing into a version-specific WindowsApps folder.
internal static class PackagedStartup
{
    private const string TaskId = "AudioPilotStartup";

    private static StartupTask GetTask() => StartupTask.GetAsync(TaskId).AsTask().GetAwaiter().GetResult();

    internal static bool Enabled => IsEnabled(GetTask().State);

    private static bool IsEnabled(StartupTaskState state) =>
        state is StartupTaskState.Enabled or StartupTaskState.EnabledByPolicy;

    internal static void Apply(bool enabled, Action? persistSettings)
    {
        StartupTask task = GetTask();
        Apply(enabled, task.State, requested =>
        {
            if (requested) return task.RequestEnableAsync().AsTask().GetAwaiter().GetResult();
            task.Disable();
            return task.State;
        }, persistSettings);
    }

    internal static void Apply(bool enabled, StartupTaskState before,
        Func<bool, StartupTaskState> change, Action? persistSettings)
    {
        bool previous = IsEnabled(before);
        if (enabled == previous)
        {
            persistSettings?.Invoke();
            return;
        }
        if (before is not (StartupTaskState.Enabled or StartupTaskState.Disabled)
            || IsEnabled(change(enabled)) != enabled)
            throw new InvalidOperationException("Windows did not allow this startup change.");
        try { persistSettings?.Invoke(); }
        catch (Exception saveError)
        {
            try
            {
                if (IsEnabled(change(previous)) != previous)
                    throw new InvalidOperationException("Windows did not restore the startup task.");
            }
            catch (Exception restoreError) { throw new AggregateException(saveError, restoreError); }
            throw;
        }
    }
}
