using System.Reflection;
using AudioPilot.Constants;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using AudioPilot.Tests.TestDoubles;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace AudioPilot.Tests.Services.Audio;

public sealed partial class AudioDeviceServiceSessionCreatedTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SessionCreated_NoLeaseDoesNotQueueOrNotify(bool acquisitionThrows)
    {
        using var logger = TestLoggerScope.CreateInMemory("session-acquire.log");
        using var service = new AudioDeviceService(new FakeInputListenPropertyWriter(), logger: logger.Logger);
        var session = new UnrestorableSession(AudioSessionState.AudioSessionStateActive, 42)
        {
            NoLease = true,
            AcquisitionFailure = acquisitionThrows ? new InvalidOperationException("acquire-failed") : null,
        };
        int notifications = 0;
        service.AudioSessionCreated += _ => notifications++;

        InvokeSessionCreated(service, AudioMixerMode.Output, session);

        Assert.Empty(service.BackgroundTasksForTests);
        Assert.Equal(0, notifications);
        Assert.Equal(1, session.AcquireCount);
        Assert.Equal(0, session.LeaseDisposeCount);
        Assert.Equal(0, session.SessionDisposeCount);
        string log = logger.DisposeAndReadLogText();
        Assert.Equal(acquisitionThrows, log.Contains("Error in OnSessionCreated handler", StringComparison.Ordinal));
        if (acquisitionThrows) Assert.Contains(LogPrivacy.RedactedLabel("acquire-failed"), log);
    }

    [Theory]
    [InlineData(AudioMixerMode.Output, true)]
    [InlineData(AudioMixerMode.Input, true)]
    [InlineData(AudioMixerMode.Output, false)]
    [InlineData(AudioMixerMode.Input, false)]
    public async Task SessionCreated_RestorePropertyFailuresOnlyAffectPlayback(AudioMixerMode mode, bool stateFails)
    {
        using var logger = TestLoggerScope.CreateInMemory("session-property.log");
        using var service = new AudioDeviceService(new FakeInputListenPropertyWriter(), logger: logger.Logger);
        var session = new UnrestorableSession(AudioSessionState.AudioSessionStateActive, 42)
        {
            StateFailure = stateFails ? new InvalidOperationException("state-failed") : null,
            ProcessIdFailure = stateFails ? null : new InvalidOperationException("pid-failed"),
        };
        int notifications = 0;
        service.AudioSessionCreated += _ => notifications++;

        InvokeSessionCreated(service, mode, session);
        await session.Released.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(1, session.LeaseDisposeCount);
        Assert.Equal(0, session.SessionDisposeCount);
        Assert.Equal(mode == AudioMixerMode.Input ? 1 : 0, notifications);
        string log = logger.DisposeAndReadLogText();
        if (mode == AudioMixerMode.Input)
        {
            Assert.Equal(0, session.NativeCallbackCount);
            Assert.DoesNotContain("Error handling new session", log);
        }
        else
        {
            Assert.Contains("Error handling new session", log);
            Assert.Contains(LogPrivacy.RedactedLabel(stateFails ? "state-failed" : "pid-failed"), log);
        }
    }

    [Fact]
    public async Task SessionCreated_ShutdownDuringPlaybackInitializationReleasesLeaseWithoutError()
    {
        using var logger = TestLoggerScope.CreateInMemory("session-shutdown.log");
        var delayEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        using var service = new AudioDeviceService(new FakeInputListenPropertyWriter(), logger: logger.Logger,
            waitForSessionInitializationAsync: token =>
            {
                delayEntered.TrySetResult();
                return Task.Delay(Timeout.Infinite, token);
            });
        var session = new UnrestorableSession(AudioSessionState.AudioSessionStateActive, 42);
        int notifications = 0;
        service.AudioSessionCreated += _ => notifications++;

        InvokeSessionCreated(service, AudioMixerMode.Output, session);
        await delayEntered.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);
        service.Dispose();
        await session.Released.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal(1, session.LeaseDisposeCount);
        Assert.Equal(0, session.NativeCallbackCount);
        Assert.Equal(0, notifications);
        Assert.DoesNotContain("Error handling new session", logger.DisposeAndReadLogText());
    }

    [Fact]
    public async Task SessionCreated_CaptureDoesNotWaitForPlaybackInitializationAndReleasesItsLease()
    {
        using var logger = TestLoggerScope.CreateInMemory("capture-session-created.log");
        await using var service = new AudioDeviceService(new FakeInputListenPropertyWriter(), logger: logger.Logger,
            waitForSessionInitializationAsync: _ => throw new InvalidOperationException("Playback delay ran for capture."));
        var session = new UnrestorableSession(AudioSessionState.AudioSessionStateActive, 42);
        List<AudioMixerMode> notifications = [];
        service.AudioSessionCreated += notifications.Add;

        InvokeSessionCreated(service, AudioMixerMode.Input, session);
        await session.Released.Task.WaitAsync(TimeSpan.FromSeconds(10), TestContext.Current.CancellationToken);

        Assert.Equal([AudioMixerMode.Input], notifications);
        Assert.Equal(0, session.NativeCallbackCount);
        Assert.Equal(1, session.LeaseDisposeCount);
        Assert.Equal(0, session.DisplayNameReadCount);
        Assert.DoesNotContain("Error handling new session", logger.DisposeAndReadLogText());
    }

    [Fact]
    public async Task SessionCreated_MonitorReleaseDuringDelayedRestoreKeepsNativeSessionAliveUntilWorkFinishes()
    {
        using var logger = TestLoggerScope.CreateInMemory("session-delayed-restore.log");
        var delayEntered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var finishDelay = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        await using var service = new AudioDeviceService(new FakeInputListenPropertyWriter(), logger: logger.Logger,
            deviceCacheAccessor: static () => null,
            waitForSessionInitializationAsync: token =>
            {
                delayEntered.TrySetResult();
                return finishDelay.Task.WaitAsync(token);
            });
        Type contract = typeof(AudioSessionControl).Assembly.GetType("NAudio.CoreAudioApi.Interfaces.IAudioSessionControl", throwOnError: true)!;
        var proxy = DispatchProxy.Create(contract, typeof(DelayedRestoreSessionProxy));
        var control = (AudioSessionControl)Activator.CreateInstance(typeof(AudioSessionControl),
            BindingFlags.Instance | BindingFlags.NonPublic, null, [proxy], null)!;
        using var session = new CoreAudioSessionMonitorSession(control);
        List<AudioMixerMode> notifications = [];
        service.AudioSessionCreated += notifications.Add;
        TimeSpan timeout = TimeSpan.FromSeconds(10);
        CancellationToken cancellation = TestContext.Current.CancellationToken;

        InvokeSessionCreated(service, AudioMixerMode.Output, session);
        await delayEntered.Task.WaitAsync(timeout, cancellation);
        Task restoration = Assert.Single(service.BackgroundTasksForTests).Value;

        session.Dispose();
        Assert.Equal(AudioSessionState.AudioSessionStateExpired, control.State);

        finishDelay.SetResult();
        await restoration.WaitAsync(timeout, cancellation);

        Assert.Equal([AudioMixerMode.Output], notifications);
        Assert.Throws<ObjectDisposedException>(() => control.State);
        using ISessionMonitorSessionLease? remainingLease = session.TryAcquireLease();
        Assert.Null(remainingLease);
    }

    public class DelayedRestoreSessionProxy : DispatchProxy
    {
        protected override object Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod?.Name != "GetState")
            {
                throw new InvalidOperationException(targetMethod?.Name);
            }
            args![0] = AudioSessionState.AudioSessionStateExpired;
            return 0;
        }
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SessionCreated_RejectedQueueReleasesLease(bool saturated)
    {
        using var logger = TestLoggerScope.CreateInMemory("session-rejected.log");
        using var service = new AudioDeviceService(new FakeInputListenPropertyWriter(), logger: logger.Logger);
        var session = new UnrestorableSession(AudioSessionState.AudioSessionStateActive, 42);
        int notifications = 0;
        service.AudioSessionCreated += _ => notifications++;
        if (saturated)
        {
            for (int i = 0; i < AppConstants.Limits.MaxConcurrentBackgroundTasks; i++)
                service.BackgroundTasksForTests[i] = Task.CompletedTask;
        }
        else TestPrivateAccess.GetField<CancellationTokenSource>(service, "_backgroundWorkCts").Cancel();
        try
        {
            InvokeSessionCreated(service, AudioMixerMode.Output, session);
            Assert.Equal(1, session.LeaseDisposeCount);
            Assert.Equal(0, session.NativeCallbackCount);
            Assert.Equal(0, notifications);
            Assert.Equal(0, session.SessionDisposeCount);
        }
        finally { service.BackgroundTasksForTests.Clear(); }
        string log = logger.DisposeAndReadLogText();
        Assert.Equal(saturated, log.Contains("queue-saturated", StringComparison.Ordinal));
        Assert.DoesNotContain("Error handling new session", log);
    }

    private static void InvokeSessionCreated(AudioDeviceService service, AudioMixerMode mode, ISessionMonitorSession session)
    {
        MethodInfo? method = typeof(AudioDeviceService).GetMethod("OnSessionCreated", BindingFlags.Instance | BindingFlags.NonPublic);
        Assert.NotNull(method);
        method.CreateDelegate<Action<AudioMixerMode, string, ISessionMonitorSession>>(service)(mode, "endpoint-a", session);
    }
}
