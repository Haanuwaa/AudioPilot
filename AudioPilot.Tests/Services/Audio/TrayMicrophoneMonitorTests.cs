using System.Windows.Threading;
using AudioPilot.Localization;
using AudioPilot.Logging;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Services.Audio;

[Collection("CoreAudioWorkerIsolation")]
public sealed class TrayMicrophoneMonitorTests
{
    [Fact]
    public void OnlyOneVerifiedDefaultAcrossAllRolesCanShowMute()
    {
        Assert.Null(TrayMicrophoneMonitor.CheckDefaults("usb", "USB", "usb"));
        Assert.Equal(TrayMicrophoneState.Split, TrayMicrophoneMonitor.CheckDefaults("usb", "usb", "calls"));
        Assert.Equal(TrayMicrophoneState.Split, TrayMicrophoneMonitor.CheckDefaults("usb", "media", "usb"));
        Assert.Equal(TrayMicrophoneState.Unavailable, TrayMicrophoneMonitor.CheckDefaults("usb", null, "usb"));
    }

    [Fact]
    public void IndicatorTracksConfirmedReadsAndDiscardsStaleCallbacks()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            Dispatcher dispatcher = Dispatcher.CurrentDispatcher;
            var states = new List<TrayMicrophoneState>();
            var sources = new List<Source>();
            var recovered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            bool registered = false;
            var monitor = new TrayMicrophoneMonitor(dispatcher, Logger.Instance, state =>
            {
                states.Add(state);
                if (state == TrayMicrophoneState.Unmuted) recovered.TrySetResult();
            }, () => registered, changed =>
            {
                var source = new Source(changed);
                sources.Add(source);
                return source;
            });
            void Drain()
            {
                TestPrivateAccess.RunTaskOnDispatcher(ComThreadingHelper.QueueOnCoreAudioThreadAsync(static () => { }));
                TestPrivateAccess.RunTaskOnDispatcher(dispatcher.InvokeAsync(static () => { }, DispatcherPriority.ContextIdle).Task);
            }
            try
            {
                monitor.Refresh();
                Drain();
                Assert.Empty(states);
                monitor.SetEnabled(true);
                Drain();
                Assert.Empty(sources);
                Assert.Equal(TrayMicrophoneState.Unverified, states[^1]);
                registered = true;
                monitor.Refresh();
                Drain();
                Source first = Assert.Single(sources);
                Assert.Equal(TrayMicrophoneState.Muted, states[^1]);
                first.State = TrayMicrophoneState.Unmuted;
                int beforeRejection = states.Count;
                TestPrivateAccess.RunTaskOnDispatcher(CoreAudioWorkerIsolationCollection.WithFullQueueAsync(() =>
                {
                    first.Notify();
                    return Task.CompletedTask;
                }));
                // The final notification was rejected. Recovery must not need another change.
                TestPrivateAccess.RunTaskOnDispatcher(recovered.Task, TimeSpan.FromSeconds(4));
                Assert.Equal(TrayMicrophoneState.Unverified, states[beforeRejection]);
                Assert.Equal(TrayMicrophoneState.Unmuted, states[^1]);
                first.State = null;
                first.Notify();
                Drain();
                Assert.Equal(TrayMicrophoneState.Unverified, states[^1]);
                monitor.Refresh();
                Drain();
                Assert.True(first.Disposed);
                Assert.Equal(TrayMicrophoneState.Muted, states[^1]);
                int count = states.Count;
                first.Notify();
                Drain();
                Assert.Equal(count, states.Count);
                monitor.SetEnabled(false);
                Drain();
                Assert.True(sources[^1].Disposed);
                Assert.Equal(TrayMicrophoneState.Off, states[^1]);
                monitor.SetEnabled(true);
                Drain();
                Assert.False(sources[^1].Disposed);
                TestPrivateAccess.RunTaskOnDispatcher(CoreAudioWorkerIsolationCollection.WithFullQueueAsync(
                    () => monitor.DisposeAsync().AsTask()));
                Assert.True(sources[^1].Disposed);
            }
            finally { TestPrivateAccess.RunTaskOnDispatcher(monitor.DisposeAsync().AsTask()); }
            Assert.All(sources, source => Assert.True(source.Disposed));
        });
    }

    [Fact]
    public void RejectedRegistration_RecoversOnlyForTheCurrentGeneration()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            var registered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
            int subscriptions = 0;
            var monitor = new TrayMicrophoneMonitor(Dispatcher.CurrentDispatcher, Logger.Instance, state =>
            {
                if (state == TrayMicrophoneState.Muted) registered.TrySetResult();
            }, () => true, changed =>
            {
                Interlocked.Increment(ref subscriptions);
                return new Source(changed);
            });
            try
            {
                TestPrivateAccess.RunTaskOnDispatcher(CoreAudioWorkerIsolationCollection.WithFullQueueAsync(() =>
                {
                    monitor.SetEnabled(true);
                    monitor.Refresh();
                    return Task.CompletedTask;
                }));
                TestPrivateAccess.RunTaskOnDispatcher(registered.Task, TimeSpan.FromSeconds(4));
            }
            finally { TestPrivateAccess.RunTaskOnDispatcher(monitor.DisposeAsync().AsTask()); }
            Assert.Equal(1, subscriptions);
        });
    }

    private sealed class Source(Action notify) : TrayMicrophoneMonitor.ISubscription
    {
        public TrayMicrophoneState? State = TrayMicrophoneState.Muted;
        public bool Disposed;
        public void Notify() => notify();
        public TrayMicrophoneState Read() => State ?? throw new InvalidOperationException();
        public void Dispose() => Disposed = true;
    }

    [Fact]
    public void LocalizedTooltipsFitTheShellAndPreserveSpeechAndPushToTalk()
    {
        foreach (var option in LocalizationService.Languages)
        {
            var text = new LocalizationService(option.Code);
            foreach (var state in Enum.GetValues<TrayMicrophoneState>())
            {
                string alone = TrayMicrophoneIcon.Describe(text, state, null, false);
                foreach (bool registered in new[] { false, true })
                {
                    string tooltip = TrayMicrophoneIcon.Describe(text, state, registered, true);
                    Assert.InRange(tooltip.Length, 1, 127);
                    Assert.StartsWith(alone, tooltip, StringComparison.Ordinal);
                    Assert.Contains(text["Routine_SpeechActive"], tooltip, StringComparison.Ordinal);
                    Assert.True(tooltip.Contains(text[registered ? "Tray_PushToTalkRegistered" : "Tray_PushToTalkUnavailable"], StringComparison.Ordinal)
                        || tooltip.Contains(text[registered ? "Tray_PttRegisteredShort" : "Tray_PttUnavailableShort"], StringComparison.Ordinal));
                }
            }
        }
    }
}
