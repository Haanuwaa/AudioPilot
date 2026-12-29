using System.ComponentModel;
using System.Windows.Threading;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.ViewModels;

[Collection("AppDialogServiceIsolation")]
public sealed class AppViewModelMuteInteractionTests
{
    [Fact]
    public Task CliReportsEffectiveMuteAndRejectsIndependentUnmuteDuringDeafen() => SharedStaDispatcherHost.RunAsync(async () =>
    {
        using var workspace = new TestSettingsWorkspace(nameof(AppViewModelMuteInteractionTests));
        using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
        var model = harness.ViewModel;
        var mic = new List<bool>();
        var sound = new List<bool>();
        AudioDeviceService.SetMicrophoneMuteOverrideForTests = mic.Add;
        AudioDeviceService.SetPlaybackMuteOverrideForTests = sound.Add;
        void AssertStatus(string target, bool muted) =>
            Assert.Equal(AudioPilot.Cli.CliOutputFormatter.FormatMuteStatus(target, muted, true), model.GetMuteStatusFromCli(target, true));

        try
        {
            model.PushToTalkOwnsInput = true;
            Assert.False(await model.ToggleMuteInputFromCliAsync());
            Assert.False(await model.SetMuteInputFromCliAsync(false));
            Assert.Empty(mic);
            model.PushToTalkOwnsInput = false;

            Assert.True(await model.SetDeafenFromCliAsync(true));
            var explanation = System.Text.Json.Nodes.JsonNode.Parse(model.ExplainAudioFromCli(null, true, true).Output!)!["data"]!;
            Assert.True(explanation["outputMuted"]!.GetValue<bool>());
            Assert.True(explanation["inputMuted"]!.GetValue<bool>());
            Assert.Equal("muted", explanation["outputMuteState"]!.GetValue<string>());
            Assert.Equal("muted", explanation["inputMuteState"]!.GetValue<string>());
            AssertStatus("input", true);
            AssertStatus("output", true);
            Assert.False(await model.SetMuteInputFromCliAsync(false));
            Assert.False(await model.SetMuteOutputFromCliAsync(false));
            Assert.False(await model.ToggleMuteInputFromCliAsync());
            Assert.False(await model.ToggleMuteOutputFromCliAsync());
            Assert.True(await model.SetMuteInputFromCliAsync(true));
            Assert.True(await model.SetMuteOutputFromCliAsync(true));
            Assert.True(model.Deafen);
            Assert.Equal([true], mic);
            Assert.Equal([true], sound);
            Assert.True(await model.SetDeafenFromCliAsync(false));
            AssertStatus("input", false);
            AssertStatus("output", false);
            Assert.Equal([true, false], mic);
            Assert.Equal([true, false], sound);
        }
        finally
        {
            await model.CleanupAsync();
            AudioDeviceService.ResetTestHooks();
        }
    });

    [Fact]
    public Task FailedOutputStillAllowsReleaseOfOwnedMicrophone() => SharedStaDispatcherHost.RunAsync(async () =>
    {
        using var workspace = new TestSettingsWorkspace(nameof(AppViewModelMuteInteractionTests));
        using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
        var model = harness.ViewModel;
        var mic = new List<bool>();
        AudioDeviceService.SetMicrophoneMuteOverrideForTests = mic.Add;
        AudioDeviceService.SetPlaybackMuteOverrideForTests = static _ => throw new InvalidOperationException("output unavailable");
        try
        {
            Assert.False(await model.SetDeafenFromCliAsync(true));
            Assert.True(model.Deafen);
            Assert.True(model.DeafenPartial);
            Assert.Equal(AudioPilot.Cli.CliOutputFormatter.FormatMuteStatus("output", false, true),
                model.GetMuteStatusFromCli("output", true));
            Assert.False(await model.ToggleMuteOutputFromCliAsync());
            Assert.False(await model.SetMuteInputFromCliAsync(false));
            Assert.True(await model.ToggleDeafenFromCliAsync());
            Assert.False(model.DeafenPartial);
            Assert.False(model.Deafen);
            Assert.Equal([true, false], mic);
        }
        finally
        {
            await model.CleanupAsync();
            AudioDeviceService.ResetTestHooks();
        }
    });

    [Fact]
    public Task ExplicitOutputStateRechecksWindowsDuringPendingMicWrite() => SharedStaDispatcherHost.RunAsync(async () =>
    {
        using var workspace = new TestSettingsWorkspace(nameof(AppViewModelMuteInteractionTests));
        using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        var sound = new List<bool>();
        AudioDeviceService.SetPlaybackMuteOverrideForTests = sound.Add;
        AudioDeviceService.SetMicrophoneMuteOverrideForTests = _ => { entered.TrySetResult(); release.Wait(); };
        var model = harness.ViewModel;
        try
        {
            Assert.False(model.MuteOutput);
            Assert.True(harness.Audio.SetPlaybackMute(true).FullySucceeded); // Stale UI.
            var mic = model.SetMuteInputFromCliAsync(true);
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
            var output = model.SetMuteOutputFromCliAsync(false);
            release.Set();
            await mic;
            Assert.True(await output);
            Assert.True(model.MuteInput);
            Assert.False(model.MuteOutput);
            Assert.True(await model.SetMuteOutputFromCliAsync(false));
            Assert.Equal([true, false], sound);
        }
        finally
        {
            release.Set();
            await model.CleanupAsync();
            AudioDeviceService.ResetTestHooks();
        }
    });

    [Fact]
    public Task IndependentMuteCommandsOnlyWriteTheirOwnEndpoint() => SharedStaDispatcherHost.RunAsync(async () =>
    {
        using var workspace = new TestSettingsWorkspace(nameof(AppViewModelMuteInteractionTests));
        using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
        var model = harness.ViewModel;
        var mic = new List<bool>();
        var sound = new List<bool>();
        AudioDeviceService.SetMicrophoneMuteOverrideForTests = mic.Add;
        AudioDeviceService.SetPlaybackMuteOverrideForTests = sound.Add;
        try
        {
            Assert.True(await model.SetMuteOutputFromCliAsync(true));
            Assert.Empty(mic);
            Assert.Equal([true], sound);
            Assert.True(await model.SetMuteInputFromCliAsync(true));
            Assert.Equal([true], mic);
            Assert.Equal([true], sound);
            Assert.False(model.Deafen);
            Assert.True(await model.ToggleMuteOutputFromCliAsync());
            Assert.True(model.MuteInput);
            Assert.False(model.MuteOutput);
            Assert.True(await model.SetDeafenFromCliAsync(true));
            Assert.True(await model.SetDeafenFromCliAsync(false));
            Assert.True(model.MuteInput); // Muted before Deafen, so no ownership or release write.
            Assert.Equal([true], mic);
            Assert.Equal([true, false, true, false], sound);
        }
        finally
        {
            await model.CleanupAsync();
            AudioDeviceService.ResetTestHooks();
        }
    });

    [Theory]
    [InlineData("input", true)]
    [InlineData("input", false)]
    [InlineData("output", true)]
    [InlineData("output", false)]
    [InlineData("deafen", true)]
    [InlineData("deafen", false)]
    public Task CliMuteWaitsForFailedWrites_AndJoinsAnIdenticalPendingRequest(string target, bool toggle) => SharedStaDispatcherHost.RunAsync(async () =>
    {
        using var workspace = new TestSettingsWorkspace(nameof(AppViewModelMuteInteractionTests));
        using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
        using var release = new ManualResetEventSlim();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        void FailWrite(bool _)
        {
            entered.TrySetResult();
            release.Wait();
            throw new InvalidOperationException("write failed");
        }
        AudioDeviceService.SetMicrophoneMuteOverrideForTests = FailWrite;
        AudioDeviceService.SetPlaybackMuteOverrideForTests = FailWrite;
        var model = harness.ViewModel;
        Task<bool> command = (target, toggle) switch
        {
            ("input", true) => model.ToggleMuteInputFromCliAsync(),
            ("input", false) => model.SetMuteInputFromCliAsync(true),
            ("output", true) => model.ToggleMuteOutputFromCliAsync(),
            ("output", false) => model.SetMuteOutputFromCliAsync(true),
            ("deafen", true) => model.ToggleDeafenFromCliAsync(),
            _ => model.SetDeafenFromCliAsync(true),
        };
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
            Assert.False(command.IsCompleted);
            Task<bool> joined = target switch
            {
                "input" => model.SetMuteInputFromCliAsync(true),
                "output" => model.SetMuteOutputFromCliAsync(true),
                _ => model.SetDeafenFromCliAsync(true),
            };
            Assert.False(joined.IsCompleted);
            Task<bool>? micDuringDeafen = target == "deafen" ? model.SetMuteInputFromCliAsync(true) : null;
            if (micDuringDeafen != null) Assert.False(micDuringDeafen.IsCompleted);
            release.Set();
            Assert.False(await command);
            Assert.False(await joined);
            if (micDuringDeafen != null) Assert.False(await micDuringDeafen);
        }
        finally
        {
            release.Set();
            await model.CleanupAsync();
            AudioDeviceService.ResetTestHooks();
        }
    });

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public Task CliMuteDoesNotReportSuccessAfterCancellationOrSupersession(bool cancel) => SharedStaDispatcherHost.RunAsync(async () =>
    {
        using var workspace = new TestSettingsWorkspace(nameof(AppViewModelMuteInteractionTests));
        using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
        using var release = new ManualResetEventSlim();
        using var cancellation = new CancellationTokenSource();
        var entered = new TaskCompletionSource(TaskCreationOptions.RunContinuationsAsynchronously);
        AudioDeviceService.SetMicrophoneMuteOverrideForTests = _ => { entered.TrySetResult(); release.Wait(); };
        AudioDeviceService.SetPlaybackMuteOverrideForTests = static _ => { };
        var model = harness.ViewModel;
        Task<bool> command = model.SetMuteInputFromCliAsync(true, cancellation.Token);
        try
        {
            await entered.Task.WaitAsync(TimeSpan.FromSeconds(20), TestContext.Current.CancellationToken);
            if (cancel)
            {
                cancellation.Cancel();
                await Assert.ThrowsAnyAsync<OperationCanceledException>(() => command);
            }
            else
            {
                model.MuteInput = false;
                release.Set();
                Assert.False(await command);
            }
        }
        finally
        {
            release.Set();
            await model.CleanupAsync();
            AudioDeviceService.ResetTestHooks();
        }
    });

    [Fact]
    public Task HotkeyAndCliMuteHistoryUsesCompletedWritesAndDoesNotDuplicateCliEntries() => SharedStaDispatcherHost.RunAsync(async () =>
    {
        using var workspace = new TestSettingsWorkspace(nameof(AppViewModelMuteInteractionTests));
        using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher, allowBackgroundWork: true);
        var nativeTraces = new List<string?>();
        AudioDeviceService.SetMicrophoneMuteOverrideForTests = _ =>
        {
            nativeTraces.Add(OperationTrace.CurrentId);
            throw new InvalidOperationException("private device details");
        };
        AudioDeviceService.SetPlaybackMuteOverrideForTests = static _ => { };
        try
        {
            var outcome = await harness.ViewModel.ChangeMuteStateAsync(() => harness.ViewModel.MuteInput = true);
            Assert.False(outcome.Succeeded);
            Assert.False(await harness.ViewModel.ToggleMuteInputFromCliAsync());
            string json = harness.ViewModel.GetDiagnosticsHistoryFromCli(true, 30, "mute", redactOutput: true);
            var entries = System.Text.Json.Nodes.JsonNode.Parse(json)!["data"]!["entries"]!.AsArray();
            Assert.Equal(2, entries.Count);
            Assert.Single(entries, entry => entry!["source"]!.GetValue<string>() == "hotkey");
            Assert.Single(entries, entry => entry!["source"]!.GetValue<string>() == "cli");
            Assert.All(entries, entry => Assert.False(entry!["success"]!.GetValue<bool>()));
            Assert.All(entries, entry => Assert.Contains(entry!["traceId"]!.GetValue<string>(), nativeTraces));
            Assert.Equal(2, nativeTraces.Distinct().Count());
            Assert.Null(OperationTrace.CurrentId);
            Assert.DoesNotContain("private device details", json, StringComparison.Ordinal);
            Assert.True(await harness.ViewModel.SetMuteInputFromCliAsync(false));
            var noChange = System.Text.Json.Nodes.JsonNode.Parse(harness.ViewModel.GetDiagnosticsHistoryFromCli(true, 30, "mute", redactOutput: true))!["data"]!["entries"]!.AsArray();
            Assert.Equal(3, noChange.Count);
            Assert.True(noChange[0]!["skipped"]!.GetValue<bool>());
            await harness.ViewModel.CleanupAsync();
        }
        finally
        {
            AudioDeviceService.ResetTestHooks();
        }
    });

    [Theory]
    [InlineData(AudioMixerMode.Output)]
    [InlineData(AudioMixerMode.Input)]
    public void EndpointNotification_PreservesExplicitDeafenUntilAnEndpointIsUnmuted(AudioMixerMode first)
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var workspace = new TestSettingsWorkspace(nameof(AppViewModelMuteInteractionTests));
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(workspace, Dispatcher.CurrentDispatcher);
            TestPrivateAccess.SetField(harness.ViewModel, "_deafenBackingField", true);
            AudioMixerMode second = first == AudioMixerMode.Output ? AudioMixerMode.Input : AudioMixerMode.Output;
            harness.ViewModel.ProjectEndpointVolumeStateFromCommand(first, "endpoint", 50, true);
            Assert.True(harness.ViewModel.Deafen);
            harness.ViewModel.ProjectEndpointVolumeStateFromCommand(second, "endpoint", 50, true);
            Assert.True(harness.ViewModel.Deafen);
            Assert.False(harness.ViewModel.MuteInput);
            Assert.False(harness.ViewModel.MuteOutput);
            harness.ViewModel.ProjectEndpointVolumeStateFromCommand(first, "endpoint", 50, false);
            Assert.False(harness.ViewModel.Deafen);
            harness.ViewModel.ProjectEndpointVolumeStateFromCommand(first, "endpoint", 50, true);
            Assert.False(harness.ViewModel.Deafen);
            Assert.True(harness.ViewModel.MuteInput);
            Assert.True(harness.ViewModel.MuteOutput);
        });
    }

    [Fact]
    public void MuteApplyFailures_RollBackAllThreePropertiesOnTheUiDispatcher()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var workspace = new TestSettingsWorkspace(nameof(AppViewModelMuteInteractionTests));
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(
                workspace,
                Dispatcher.CurrentDispatcher,
                allowBackgroundWork: true);
            int dispatcherThreadId = Environment.CurrentManagedThreadId;

            try
            {
                AssertRollbackOnDispatcher(
                    harness.ViewModel,
                    nameof(harness.ViewModel.MuteOutput),
                    setValue: () => harness.ViewModel.MuteOutput = true,
                    configureFailure: () => AudioDeviceService.SetPlaybackMuteOverrideForTests = static _ => throw new InvalidOperationException("playback-failure"),
                    getValue: () => harness.ViewModel.MuteOutput,
                    dispatcherThreadId);

                AssertRollbackOnDispatcher(
                    harness.ViewModel,
                    nameof(harness.ViewModel.MuteInput),
                    setValue: () => harness.ViewModel.MuteInput = true,
                    configureFailure: () => AudioDeviceService.SetMicrophoneMuteOverrideForTests = static _ => throw new InvalidOperationException("microphone-failure"),
                    getValue: () => harness.ViewModel.MuteInput,
                    dispatcherThreadId);

                AssertRollbackOnDispatcher(
                    harness.ViewModel,
                    nameof(harness.ViewModel.Deafen),
                    setValue: () => harness.ViewModel.Deafen = true,
                    configureFailure: () =>
                    {
                        AudioDeviceService.SetMicrophoneMuteOverrideForTests = static _ => throw new InvalidOperationException("deafen-input-failure");
                        AudioDeviceService.SetPlaybackMuteOverrideForTests = static _ => throw new InvalidOperationException("deafen-output-failure");
                    },
                    getValue: () => harness.ViewModel.Deafen,
                    dispatcherThreadId);
            }
            finally
            {
                AudioDeviceService.ResetTestHooks();
            }
        });
    }

    [Fact]
    public void StaleMuteFailure_DoesNotOverwriteNewerDeafenIntent()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var workspace = new TestSettingsWorkspace(nameof(AppViewModelMuteInteractionTests));
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(
                workspace,
                Dispatcher.CurrentDispatcher,
                allowBackgroundWork: true);
            using var firstPlaybackStarted = new ManualResetEventSlim(false);
            using var releaseFirstPlayback = new ManualResetEventSlim(false);
            int playbackCalls = 0;

            AudioDeviceService.SetMicrophoneMuteOverrideForTests = static _ => { };
            AudioDeviceService.SetPlaybackMuteOverrideForTests = _ =>
            {
                if (Interlocked.Increment(ref playbackCalls) != 1)
                {
                    return;
                }

                firstPlaybackStarted.Set();
                Assert.True(releaseFirstPlayback.Wait(TimeSpan.FromSeconds(5)));
                throw new InvalidOperationException("stale-playback-failure");
            };

            try
            {
                harness.ViewModel.MuteOutput = true;
                Assert.True(firstPlaybackStarted.Wait(TimeSpan.FromSeconds(5)));

                harness.ViewModel.Deafen = true;
                releaseFirstPlayback.Set();
                TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.WaitForQueuedBackgroundTasksForTestsAsync());

                Assert.True(harness.ViewModel.Deafen);
                Assert.False(harness.ViewModel.MuteInput);
                Assert.False(harness.ViewModel.MuteOutput);
                Assert.Equal(2, playbackCalls);
            }
            finally
            {
                releaseFirstPlayback.Set();
                TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.WaitForQueuedBackgroundTasksForTestsAsync());
                AudioDeviceService.ResetTestHooks();
            }
        });
    }

    [Fact]
    public void RapidMuteChanges_AreSerializedAndLatestIntentWins()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var workspace = new TestSettingsWorkspace(nameof(AppViewModelMuteInteractionTests));
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(
                workspace,
                Dispatcher.CurrentDispatcher,
                allowBackgroundWork: true);
            using var firstPlaybackStarted = new ManualResetEventSlim(false);
            using var releaseFirstPlayback = new ManualResetEventSlim(false);
            var appliedPlaybackStates = new List<bool>();

            AudioDeviceService.SetMicrophoneMuteOverrideForTests = static _ => { };
            AudioDeviceService.SetPlaybackMuteOverrideForTests = mute =>
            {
                lock (appliedPlaybackStates)
                {
                    appliedPlaybackStates.Add(mute);
                }

                if (mute)
                {
                    firstPlaybackStarted.Set();
                    Assert.True(releaseFirstPlayback.Wait(TimeSpan.FromSeconds(5)));
                }
            };

            try
            {
                harness.ViewModel.MuteOutput = true;
                Assert.True(firstPlaybackStarted.Wait(TimeSpan.FromSeconds(5)));

                harness.ViewModel.MuteOutput = false;
                releaseFirstPlayback.Set();
                TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.WaitForQueuedBackgroundTasksForTestsAsync());

                Assert.Equal([true, false], appliedPlaybackStates);
                Assert.False(harness.ViewModel.MuteOutput);
                Assert.False(harness.ViewModel.Deafen);
            }
            finally
            {
                releaseFirstPlayback.Set();
                TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.WaitForQueuedBackgroundTasksForTestsAsync());
                AudioDeviceService.ResetTestHooks();
            }
        });
    }

    [Fact]
    public void MuteOutput_ProjectsToInitializedMixerBeforeDeviceWriteCompletes()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var workspace = new TestSettingsWorkspace(nameof(AppViewModelMuteInteractionTests));
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(
                workspace,
                Dispatcher.CurrentDispatcher,
                allowBackgroundWork: true);
            using var playbackWriteStarted = new ManualResetEventSlim(false);
            using var releasePlaybackWrite = new ManualResetEventSlim(false);
            MixerViewModel mixer = harness.ViewModel.Mixer;
            var master = new AudioSessionItem("Output Volume", 50f, isOutputEndpoint: true, isInputEndpoint: false);
            mixer.Sessions.Add(master);

            AudioDeviceService.SetMicrophoneMuteOverrideForTests = static _ => { };
            AudioDeviceService.SetPlaybackMuteOverrideForTests = _ =>
            {
                playbackWriteStarted.Set();
                Assert.True(releasePlaybackWrite.Wait(TimeSpan.FromSeconds(5)));
            };

            try
            {
                harness.ViewModel.MuteOutput = true;

                Assert.True(master.IsMuted);
                Assert.True(playbackWriteStarted.Wait(TimeSpan.FromSeconds(5)));
                Assert.True(master.IsMuted);
            }
            finally
            {
                releasePlaybackWrite.Set();
                TestPrivateAccess.RunTaskOnDispatcher(harness.ViewModel.WaitForQueuedBackgroundTasksForTestsAsync());
                AudioDeviceService.ResetTestHooks();
            }
        });
    }

    [Fact]
    public void EndpointVolumeCommand_ProjectsVolumeAndMuteWithoutDeviceWriteBack()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            EnsureApplication();
            using var workspace = new TestSettingsWorkspace(nameof(AppViewModelMuteInteractionTests));
            using var harness = AppViewModelHarnessBuilder.CreateInteractionHarness(
                workspace,
                Dispatcher.CurrentDispatcher,
                allowBackgroundWork: true);
            var mixer = new MixerViewModel(harness.Audio, Dispatcher.CurrentDispatcher, deviceCache: harness.DeviceCache);
            TestPrivateAccess.SetField(harness.ViewModel, "_mixer", mixer);
            var master = new AudioSessionItem("Output Volume", 50f, isOutputEndpoint: true, isInputEndpoint: false, endpointId: "playback-primary");
            TestPrivateAccess.GetField<System.Collections.Concurrent.ConcurrentDictionary<string, AudioSessionItem>>(mixer, "_sessionsById")["output:primary"] = master;
            int writeBacks = 0;
            master.VolumeChanged += _ => writeBacks++;
            master.MuteChanged += _ => writeBacks++;
            mixer.Sessions.Add(master);

            harness.ViewModel.ProjectEndpointVolumeStateFromCommand(
                AudioMixerMode.Output,
                "playback-primary",
                72f,
                isMuted: true);

            Assert.Equal(72f, master.Volume);
            Assert.True(master.IsMuted);
            Assert.True(harness.ViewModel.MuteOutput);
            Assert.False(harness.ViewModel.Deafen);
            Assert.Equal(0, writeBacks);
        });
    }

    private static void AssertRollbackOnDispatcher(
        AppViewModel viewModel,
        string propertyName,
        Action setValue,
        Action configureFailure,
        Func<bool> getValue,
        int dispatcherThreadId)
    {
        AudioDeviceService.ResetTestHooks();
        configureFailure();
        var notificationThreads = new List<int>();

        void handler(object? _, PropertyChangedEventArgs args)
        {
            if (string.Equals(args.PropertyName, propertyName, StringComparison.Ordinal))
            {
                notificationThreads.Add(Environment.CurrentManagedThreadId);
            }
        }

        viewModel.PropertyChanged += handler;
        try
        {
            setValue();
            TestPrivateAccess.RunTaskOnDispatcher(viewModel.WaitForQueuedBackgroundTasksForTestsAsync());
        }
        finally
        {
            viewModel.PropertyChanged -= handler;
        }

        Assert.False(getValue());
        Assert.Equal(2, notificationThreads.Count);
        Assert.All(notificationThreads, threadId => Assert.Equal(dispatcherThreadId, threadId));
    }

    private static void EnsureApplication()
    {
        TestExecutionGuards.EnsureSharedWpfApplication();
    }
}
