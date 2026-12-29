using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.Services.Routines;

public sealed class RoutineVolumeTests
{
    [Fact]
    public async Task UnverifiedVolumeRetainsItsStatefulLifetimeWithoutClaimingSuccess()
    {
        var endpoint = new Endpoint { Volume = .8f };
        int writes = 0;
        endpoint.AfterWrite = () => endpoint.FailNextRead = ++writes == 1;
        var operations = new RoutineExecutionOperations(_ => [], (_, target) => target,
            (_, _, _, _, _) => Task.FromResult(default(BluetoothReconnectAttemptResult)),
            (_, _, _, _, _) => Task.CompletedTask, _ => throw new InvalidOperationException(),
            _ => throw new InvalidOperationException(),
            request => RoutineEndpointVolumeService.Apply(() => endpoint, Logger.Instance,
                request.Percent, request.CaptureRestoration, request.OperationId))
        {
            OwnsVolumeRestoration = true,
        };
        var routine = new AudioRoutine
        {
            TriggerKind = RoutineTriggerKind.Application,
            TriggerAppPath = "player.exe",
            RestorePreviousAudioOnDeactivate = true,
            OutputVolumePercent = 40
        };
        var service = new RoutineExecutionService(operations, Logger.Instance);
        var token = TestContext.Current.CancellationToken;
        bool registered = false;
        var activation = await AppViewModelRoutineStatefulActivationHelper.ExecuteAsync(routine, 12, false, "test",
            Logger.Instance, _ => null,
            async (target, _, _, _) => await service.ExecuteAsync(target, new(CaptureAudioRestoration: true), cancellationToken: token),
            (_, _, _) => registered = true, (_, _, _, _) => "", _ => "", cancellationToken: token);
        using var restoration = activation.Result.AudioRestoration!;
        Assert.False(activation.Result.Success);
        Assert.True(registered);
        Assert.Equal(1, writes);
        restoration.Complete(true);
        Assert.Equal(.8f, endpoint.Volume);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedReadAfterWriteDefersRestorationUntilRelease(bool manual)
    {
        var endpoint = new Endpoint { Volume = .8f };
        int writes = 0;
        endpoint.AfterWrite = () => endpoint.FailNextRead = ++writes == 1;
        var result = RoutineEndpointVolumeService.Apply(() => endpoint, Logger.Instance, 40, true, "unverified");
        using var change = result.Change!;
        Assert.False(result.Success);
        Assert.False(result.Changed);
        Assert.Equal(1, writes);
        Assert.Equal(.4f, endpoint.Volume);
        if (manual) endpoint.ExternalVolume(.2f);
        change.Restore();
        Assert.Equal(manual ? .2f : .8f, endpoint.Volume);
    }

    [Theory]
    [InlineData(float.NaN)]
    [InlineData(-.1f)]
    [InlineData(1.1f)]
    public void InvalidEndpointVolumeCannotBecomeARestoreValue(float invalid)
    {
        var endpoint = new Endpoint { Volume = invalid };
        int writes = 0;
        endpoint.AfterWrite = () => writes++;
        var result = RoutineEndpointVolumeService.Apply(() => endpoint, Logger.Instance, 40, true, "invalid");
        using var change = result.Change;
        Assert.Equal(0, writes);
        Assert.False(result.Success);
        Assert.Null(change);
        Assert.True(endpoint.Disposed);
    }

    [Theory]
    [InlineData(30, 0.3f)]
    [InlineData(12.5, 0.125f)]
    public void Restore_RemainsBoundToOriginalEndpointAndPreservesMute(double percent, float applied)
    {
        var original = new Endpoint { Volume = .8f, Mute = true };
        var other = new Endpoint { Volume = .9f };
        Endpoint currentDefault = original;
        var result = RoutineEndpointVolumeService.Apply(() => currentDefault, Logger.Instance, (decimal)percent, true, "volume");
        using var change = result.Change!;
        Assert.Equal(applied, original.Volume);
        Assert.True(original.Mute);
        currentDefault = other;
        change.Restore();
        Assert.Equal(.8f, original.Volume);
        Assert.Equal(.9f, other.Volume);
        Assert.True(original.Mute);
        change.Dispose();
        Assert.Equal(0, original.Subscribers);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ExternalVolumeChange_PreventsRestorationEvenWhenLevelReturns(bool returnToApplied)
    {
        var endpoint = new Endpoint { Volume = .8f };
        var result = RoutineEndpointVolumeService.Apply(() => endpoint, Logger.Instance, 30, true, "external");
        using var change = result.Change!;
        endpoint.ExternalVolume(.6f);
        if (returnToApplied) endpoint.ExternalVolume(.3f);
        change.Restore();
        Assert.Equal(returnToApplied ? .3f : .6f, endpoint.Volume);
    }

    [Fact]
    public void LowerOnlyReleasesEndpointWhenReadingTheCapFails()
    {
        var endpoint = new Endpoint { Volume = .8f };
        Assert.Throws<InvalidOperationException>(() => RoutineEndpointVolumeService.Apply(() => endpoint,
            Logger.Instance, 25, true, "night", () => throw new InvalidOperationException(), lowerOnly: true));
        Assert.True(endpoint.Disposed);
        Assert.Equal(.8f, endpoint.Volume);
    }

    [Fact]
    public void LowerOnlyDoesNotRestoreOverAnUnverifiableLevel()
    {
        var endpoint = new Endpoint { Volume = .8f };
        var result = RoutineEndpointVolumeService.Apply(() => endpoint, Logger.Instance, 25, true, "night", lowerOnly: true);
        using var change = result.Change!;
        endpoint.ExternalVolume(float.NaN);
        change.Restore();
        Assert.True(float.IsNaN(endpoint.Volume));
    }

    [Theory]
    [InlineData(.7f, .25f, true)]
    [InlineData(.25f, .25f, false)]
    [InlineData(.12f, .12f, false)]
    [InlineData(float.NaN, float.NaN, false)]
    public void LowerOnlyReadsFirstAndPreservesMute(float before, float after, bool changed)
    {
        var endpoint = new Endpoint { Volume = before, Mute = true };
        var result = RoutineEndpointVolumeService.Apply(() => endpoint, Logger.Instance, 25, true, "night", lowerOnly: true);
        using var change = result.Change;
        Assert.Equal(float.IsFinite(before), result.Success);
        Assert.Equal(changed, result.Changed);
        Assert.Equal(changed, change != null);
        Assert.Equal(after, endpoint.Volume);
        Assert.True(endpoint.Mute);
        endpoint.ExternalVolume(.4f);
        change?.Restore();
        Assert.Equal(.4f, endpoint.Volume);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public void LowerOnlyNoOpPreservesEarlierOwnerAndHonorsDeviceCap(bool reversible)
    {
        var endpoint = new Endpoint { Volume = .8f };
        decimal? cap = 15;
        var older = RoutineEndpointVolumeService.Apply(() => endpoint, Logger.Instance, 25, true, "night", () => cap, lowerOnly: true);
        using var change = older.Change!;
        Assert.Equal(.15f, endpoint.Volume);
        cap = 60;
        var overlap = RoutineEndpointVolumeService.Apply(() => endpoint, Logger.Instance, 30, reversible, "overlap", lowerOnly: true);
        Assert.Null(overlap.Change);
        change.Restore();
        Assert.Equal(.6f, endpoint.Volume);
    }

    [Fact]
    public void NewerNoOpVolumeAction_InvalidatesPreviousOwner()
    {
        var endpoint = new Endpoint { Volume = .8f };
        var older = RoutineEndpointVolumeService.Apply(() => endpoint, Logger.Instance, 30, true, "older");
        using var change = older.Change!;
        Assert.True(RoutineEndpointVolumeService.Apply(() => endpoint, Logger.Instance, 30, false, "newer").Success);
        var report = new RoutineRestoreReport();
        change.Restore(report);
        Assert.Equal(1, report.Changed);
        Assert.Equal(.3f, endpoint.Volume);
    }

    [Fact]
    public void OverlappingRestoringNoOpVolumeAction_PreservesEarlierOwner()
    {
        var endpoint = new Endpoint { Volume = .8f };
        var older = RoutineEndpointVolumeService.Apply(() => endpoint, Logger.Instance, 30, captureRestore: true, "older");
        using var change = older.Change!;
        var overlap = RoutineEndpointVolumeService.Apply(() => endpoint, Logger.Instance, 30, captureRestore: true, "overlap");
        Assert.True(overlap.Success);
        Assert.False(overlap.Changed);
        Assert.Null(overlap.Change);
        change.Restore();
        Assert.Equal(.8f, endpoint.Volume);
    }

    [Fact]
    public void CombinedVolumeAndMute_RestoreInReverseOrderWithoutInvalidatingEachOther()
    {
        var endpoint = new Endpoint { Volume = .8f };
        var volume = RoutineEndpointVolumeService.Apply(() => endpoint, Logger.Instance, 30, true, "volume");
        var mute = RoutineEndpointMuteService.Apply(() => endpoint, Logger.Instance, true, true, true, "mute");
        using var restoration = new RoutineAudioRestoration([volume.Change!, mute.Change!], Logger.Instance);
        Assert.True(endpoint.Mute);
        restoration.Complete(true);
        Assert.Equal(.8f, endpoint.Volume);
        Assert.False(endpoint.Mute);
        Assert.Equal(0, endpoint.Subscribers);
    }

    [Fact]
    public async Task CancellationAfterVolumeWrite_RestoresAndReleasesOwnedEndpoint()
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        var endpoint = new Endpoint { Volume = .8f };
        var operations = new RoutineExecutionOperations(_ => [], (_, target) => target,
            (_, _, _, _, _) => Task.FromResult(default(BluetoothReconnectAttemptResult)),
            (_, _, _, _, _) => Task.CompletedTask,
            _ => ValueTask.FromResult(new RoutineRoleSwitchResult(true, null)),
            _ => throw new InvalidOperationException("No routing expected"),
            request =>
            {
                var applied = RoutineEndpointVolumeService.Apply(() => endpoint, Logger.Instance, request.Percent, request.CaptureRestoration, request.OperationId);
                cancellation.Cancel();
                return applied;
            })
        {
            OwnsVolumeRestoration = true,
        };
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => new RoutineExecutionService(operations, Logger.Instance)
            .ExecuteAsync(new() { OutputVolumePercent = 30 }, new(CaptureAudioRestoration: true), cancellationToken: cancellation.Token));
        Assert.Equal(.8f, endpoint.Volume);
        Assert.Equal(0, endpoint.Subscribers);
    }

    [Fact]
    public void NoOpVolumeAction_ReleasesEndpointWithoutRetainingChange()
    {
        var endpoint = new Endpoint { Volume = .5f };
        var result = RoutineEndpointVolumeService.Apply(() => endpoint, Logger.Instance, 50, captureRestore: true, "noop");
        Assert.True(result.Success);
        Assert.False(result.Changed);
        Assert.Null(result.Change);
        Assert.Equal(0, endpoint.Subscribers);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void FailedTemporaryLevelWritePreservesNewerChanges(bool manual)
    {
        var endpoint = new Endpoint { Volume = .8f };
        endpoint.AfterWrite = () =>
        {
            endpoint.AfterWrite = null;
            if (manual) endpoint.ExternalVolume(.3f);
            throw new InvalidOperationException("Driver reported failure");
        };
        Assert.Throws<InvalidOperationException>(() =>
            RoutineEndpointVolumeService.Apply(() => endpoint, Logger.Instance, 40, true, "failed"));
        Assert.Equal(manual ? .3f : .8f, endpoint.Volume);
        Assert.Equal(0, endpoint.Subscribers);
    }

    private sealed class Endpoint : IRoutineVolumeEndpoint, IRoutineMuteEndpoint
    {
        private float _volume;
        private bool _mute;
        private event Action<Guid, float>? VolumeChanged;
        private event Action<Guid, bool>? MuteChanged;
        public string Id { get; } = Guid.NewGuid().ToString();
        public Guid NotificationGuid { get; set; }
        public Action? AfterWrite;
        public bool FailNextRead;
        public float Volume
        {
            get
            {
                if (!FailNextRead) return _volume;
                FailNextRead = false;
                throw new InvalidOperationException("Readback failed");
            }
            set { _volume = value; Notify(NotificationGuid); AfterWrite?.Invoke(); }
        }
        public bool Mute { get => _mute; set { _mute = value; Notify(NotificationGuid); } }
        public int Subscribers => (VolumeChanged?.GetInvocationList().Length ?? 0) + (MuteChanged?.GetInvocationList().Length ?? 0);
        event Action<Guid, float>? IRoutineVolumeEndpoint.Changed { add => VolumeChanged += value; remove => VolumeChanged -= value; }
        event Action<Guid, bool>? IRoutineMuteEndpoint.Changed { add => MuteChanged += value; remove => MuteChanged -= value; }
        internal void ExternalVolume(float value) { _volume = value; Notify(Guid.Empty); }
        private void Notify(Guid context) { VolumeChanged?.Invoke(context, _volume); MuteChanged?.Invoke(context, _mute); }
        internal bool Disposed { get; private set; }
        public void Dispose() => Disposed = true;
    }
}
