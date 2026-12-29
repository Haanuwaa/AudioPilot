namespace AudioPilot.Tests.Helpers;

[CollectionDefinition("AudioDeviceHelperCacheIsolation", DisableParallelization = true)]
public sealed class AudioDeviceHelperCacheIsolationCollection
{
}

[CollectionDefinition("AudioHardwareStressIsolation", DisableParallelization = true)]
public sealed class AudioHardwareStressIsolationCollection
{
}

[CollectionDefinition("BackgroundTaskHelperDelayIsolation", DisableParallelization = true)]
public sealed class BackgroundTaskHelperDelayIsolationCollection
{
}

[CollectionDefinition("DeviceCacheHelperIsolation", DisableParallelization = true)]
public sealed class DeviceCacheHelperIsolationCollection
{
}

[CollectionDefinition("LoggerFileIsolation", DisableParallelization = true)]
public sealed class LoggerFileIsolationCollection
{
}

[CollectionDefinition("AppDialogServiceIsolation", DisableParallelization = true)]
public sealed class AppDialogServiceIsolationCollection
{
}

[CollectionDefinition("MediaKeyHelperIsolation", DisableParallelization = true)]
public sealed class MediaKeyHelperIsolationCollection
{
}

// RoutineRoleRestoration tracks one owner per flow and role across the process.
// Serialize only the fixtures that claim those same roles.
[CollectionDefinition("RoutineRoleOwnership")]
public sealed class RoutineRoleOwnershipCollection
{
}

[CollectionDefinition("RuntimeTuningConfigIsolation", DisableParallelization = true)]
public sealed class RuntimeTuningConfigIsolationCollection
{
}

[CollectionDefinition("CoreAudioWorkerIsolation", DisableParallelization = true)]
public sealed class CoreAudioWorkerIsolationCollection
{
    // Only for tests in this non-parallel collection. Always drain before returning.
    internal static async Task WithFullQueueAsync(Func<Task> exercise)
    {
        var started = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var release = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var timeout = TimeSpan.FromSeconds(5);
        var token = TestContext.Current.CancellationToken;
        var accepted = new List<Task>();
        try
        {
            accepted.Add(ComThreadingHelper.QueueOnCoreAudioThreadAsync(() =>
            {
                started.TrySetResult();
                release.Task.GetAwaiter().GetResult();
            }));
            await started.Task.WaitAsync(timeout, token).ConfigureAwait(false);
            var health = ComThreadingHelper.CaptureRuntimeHealth();
            for (int i = health.QueuedEntries; i < health.QueueCapacity; i++)
                accepted.Add(ComThreadingHelper.QueueOnCoreAudioThreadAsync(static () => { }));
            Assert.Equal(health.QueueCapacity, ComThreadingHelper.CaptureRuntimeHealth().QueuedEntries);
            await exercise().WaitAsync(timeout, token).ConfigureAwait(false);
        }
        finally
        {
            release.TrySetResult();
            await Task.WhenAll(accepted).WaitAsync(timeout, token).ConfigureAwait(false);
        }
    }
}

[CollectionDefinition("WpfApplicationIsolation", DisableParallelization = true)]
public sealed class WpfApplicationIsolationCollection
{
}
