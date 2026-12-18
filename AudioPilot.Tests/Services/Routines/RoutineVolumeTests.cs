using AudioPilot.Logging;
using AudioPilot.Services.Routines;

namespace AudioPilot.Tests.Services.Routines;

public sealed class RoutineVolumeTests
{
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
            .ExecuteAsync(new() { MasterVolumePercent = 30 }, new(CaptureAudioRestoration: true), cancellationToken: cancellation.Token));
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

    private sealed class Endpoint : IRoutineVolumeEndpoint, IRoutineMuteEndpoint
    {
        private float _volume;
        private bool _mute;
        private event Action<Guid, float>? VolumeChanged;
        private event Action<Guid, bool>? MuteChanged;
        public string Id { get; } = Guid.NewGuid().ToString();
        public Guid NotificationGuid { get; set; }
        public float Volume { get => _volume; set { _volume = value; Notify(NotificationGuid); } }
        public bool Mute { get => _mute; set { _mute = value; Notify(NotificationGuid); } }
        public int Subscribers => (VolumeChanged?.GetInvocationList().Length ?? 0) + (MuteChanged?.GetInvocationList().Length ?? 0);
        event Action<Guid, float>? IRoutineVolumeEndpoint.Changed { add => VolumeChanged += value; remove => VolumeChanged -= value; }
        event Action<Guid, bool>? IRoutineMuteEndpoint.Changed { add => MuteChanged += value; remove => MuteChanged -= value; }
        internal void ExternalVolume(float value) { _volume = value; Notify(Guid.Empty); }
        private void Notify(Guid context) { VolumeChanged?.Invoke(context, _volume); MuteChanged?.Invoke(context, _mute); }
        public void Dispose() { }
    }
}
