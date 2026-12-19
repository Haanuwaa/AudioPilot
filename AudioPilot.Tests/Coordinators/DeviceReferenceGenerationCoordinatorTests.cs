using AudioPilot.Coordinators;
using AudioPilot.Models;

namespace AudioPilot.Tests.Coordinators;

public sealed class DeviceReferenceGenerationCoordinatorTests
{
    [Fact]
    public async Task HashedMode_RetiresPlaintextBeforeReadingAndRetriesOnlyFailedCleanup()
    {
        using var gate = new SemaphoreSlim(1, 1);
        Func<CancellationToken, Task>? queued = null;
        DeviceReferenceFileMode mode = DeviceReferenceFileMode.Hashed;
        int cleanups = 0;
        int reads = 0;
        int writes = 0;
        var coordinator = new DeviceReferenceGenerationCoordinator(work => queued = work,
            _ =>
            {
                Assert.Equal(1, gate.CurrentCount);
                Assert.True(cleanups > 0);
                if (++reads == 1) throw new IOException("No audio service");
                return Task.FromResult((new List<CycleDevice>(), new List<CycleDevice>()));
            }, () => mode, (_, _, _) => writes++, gate, () => false,
            removePlaintextReferences: () =>
            {
                Assert.Equal(0, gate.CurrentCount);
                return ++cleanups > 1;
            });

        await Assert.ThrowsAsync<IOException>(Refresh);
        Assert.Equal(1, cleanups);
        Assert.Equal(0, writes);
        await Refresh();
        await Refresh();
        Assert.Equal(2, cleanups);
        mode = DeviceReferenceFileMode.Plaintext;
        await Refresh();
        mode = DeviceReferenceFileMode.Hashed;
        await Refresh();
        Assert.Equal(3, cleanups);
        Assert.Equal(4, writes);

        Task Refresh()
        {
            coordinator.Request();
            return queued!(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task SupersededHashedRequest_CannotDeleteNewPlaintextExport()
    {
        using var gate = new SemaphoreSlim(0, 1);
        Func<CancellationToken, Task>? queued = null;
        DeviceReferenceFileMode mode = DeviceReferenceFileMode.Hashed;
        int cleanups = 0;
        var coordinator = new DeviceReferenceGenerationCoordinator(work => queued = work,
            _ => throw new InvalidOperationException("Superseded request should not read inventory."),
            () => mode, (_, _, _) => throw new InvalidOperationException("Unexpected write."), gate, () => false,
            removePlaintextReferences: () => { cleanups++; return true; });
        coordinator.Request();
        Task stale = queued!(TestContext.Current.CancellationToken);
        Assert.False(stale.IsCompleted);
        mode = DeviceReferenceFileMode.Plaintext;
        coordinator.Request();
        gate.Release();
        await stale;
        Assert.Equal(0, cleanups);
        Assert.Equal(1, gate.CurrentCount);
    }

    [Fact]
    public async Task Requests_QueueWorkAndSkipSupersededRequestsBeforeReadingInventory()
    {
        using var gate = new SemaphoreSlim(1, 1);
        List<Func<CancellationToken, Task>> queued = [];
        int reads = 0;
        List<CycleDevice> fresh = [new() { Id = "fresh", Name = "Fresh endpoint", StableId = " Opaque " }];
        List<CycleDevice>? exported = null;
        var coordinator = new DeviceReferenceGenerationCoordinator(queued.Add,
            _ => { reads++; return Task.FromResult((fresh, new List<CycleDevice>())); },
            () => DeviceReferenceFileMode.Plaintext, (outputs, _, _) => exported = outputs, gate, () => false);

        coordinator.Request();
        coordinator.Request();
        Assert.Equal(0, reads);
        Assert.Null(exported);
        await queued[0](TestContext.Current.CancellationToken);
        Assert.Equal(0, reads);
        await queued[1](TestContext.Current.CancellationToken);
        Assert.Equal(1, reads);
        Assert.Same(fresh, exported);
    }

    [Theory]
    [InlineData(DeviceReferenceFileMode.Off)]
    [InlineData(DeviceReferenceFileMode.Hashed)]
    [InlineData(DeviceReferenceFileMode.Plaintext)]
    public async Task ModeChange_DiscardsOldInventoryAndOnlyWritesLatestRequest(DeviceReferenceFileMode nextMode)
    {
        using var gate = new SemaphoreSlim(1, 1);
        List<Func<CancellationToken, Task>> queued = [];
        var pending = new TaskCompletionSource<(List<CycleDevice>, List<CycleDevice>)>(TaskCreationOptions.RunContinuationsAsynchronously);
        DeviceReferenceFileMode mode = DeviceReferenceFileMode.Plaintext;
        int reads = 0;
        List<(string Id, bool Hashed)> writes = [];
        var coordinator = new DeviceReferenceGenerationCoordinator(queued.Add,
            _ => ++reads == 1 ? pending.Task : Task.FromResult((new List<CycleDevice> { new() { Id = "fresh" } }, new List<CycleDevice>())),
            () => mode, (outputs, _, hashed) => writes.Add((outputs[0].Id, hashed)), gate, () => false);

        coordinator.Request();
        Task first = queued[0](TestContext.Current.CancellationToken);
        mode = nextMode;
        coordinator.Request();
        pending.SetResult(([new() { Id = "old" }], []));
        await first;
        Assert.Empty(writes);
        if (nextMode == DeviceReferenceFileMode.Off) Assert.Single(queued);
        else
        {
            await queued[1](TestContext.Current.CancellationToken);
            Assert.Equal(("fresh", nextMode == DeviceReferenceFileMode.Hashed), Assert.Single(writes));
        }
    }

    [Theory]
    [InlineData("hashed")]
    [InlineData("off")]
    [InlineData("cancel")]
    [InlineData("stop")]
    public async Task CommitWait_RechecksModeAndLifetimeAfterSettingsWriteGate(string change)
    {
        using var gate = new SemaphoreSlim(0, 1);
        using var lifetime = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        Func<CancellationToken, Task>? queued = null;
        DeviceReferenceFileMode mode = DeviceReferenceFileMode.Plaintext;
        bool stopping = false;
        List<bool> writes = [];
        var coordinator = new DeviceReferenceGenerationCoordinator(work => queued = work,
            _ => Task.FromResult((new List<CycleDevice>(), new List<CycleDevice>())),
            () => mode, (_, _, hashed) => writes.Add(hashed), gate, () => stopping);
        coordinator.Request();
        Task work = queued!(lifetime.Token);
        Assert.False(work.IsCompleted);
        if (change == "cancel") lifetime.Cancel();
        else if (change == "stop") stopping = true;
        else mode = change == "off" ? DeviceReferenceFileMode.Off : DeviceReferenceFileMode.Hashed;
        gate.Release();
        if (change == "cancel") await Assert.ThrowsAnyAsync<OperationCanceledException>(() => work);
        else await work;
        if (change == "hashed") Assert.True(Assert.Single(writes));
        else Assert.Empty(writes);
        Assert.Equal(1, gate.CurrentCount);
    }

    [Fact]
    public async Task InventoryFailure_DoesNotWriteAndNextRequestCanRecover()
    {
        using var gate = new SemaphoreSlim(1, 1);
        Func<CancellationToken, Task>? queued = null;
        bool fail = true;
        int writes = 0;
        var coordinator = new DeviceReferenceGenerationCoordinator(work => queued = work,
            _ => fail ? Task.FromException<(List<CycleDevice>, List<CycleDevice>)>(new IOException("Inventory unavailable"))
                : Task.FromResult((new List<CycleDevice>(), new List<CycleDevice>())),
            () => DeviceReferenceFileMode.Hashed, (_, _, _) => writes++, gate, () => false);
        coordinator.Request();
        await Assert.ThrowsAsync<IOException>(() => queued!(TestContext.Current.CancellationToken));
        Assert.Equal(0, writes);
        fail = false;
        coordinator.Request();
        await queued!(TestContext.Current.CancellationToken);
        Assert.Equal(1, writes);
        Assert.Equal(1, gate.CurrentCount);
    }

    [Fact]
    public async Task ModeOff_InvokesDeleteReferenceUnderSettingsWriteGate()
    {
        using var gate = new SemaphoreSlim(1, 1);
        Func<CancellationToken, Task>? queued = null;
        int deletes = 0;
        var coordinator = new DeviceReferenceGenerationCoordinator(
            work => queued = work,
            _ => throw new InvalidOperationException("Mode Off must not read audio inventory."),
            () => DeviceReferenceFileMode.Off,
            (_, _, _) => throw new InvalidOperationException("Mode Off must not write reference file."),
            gate,
            () => false,
            deleteReference: () => { deletes++; return true; });

        coordinator.Request();
        Assert.NotNull(queued);
        await queued!(TestContext.Current.CancellationToken);
        Assert.Equal(1, deletes);
        Assert.Equal(1, gate.CurrentCount);
    }

    [Fact]
    public async Task ModeOff_SkipsDeleteWhenNoReferenceExists_AndDeletesAfterGenerate()
    {
        using var gate = new SemaphoreSlim(1, 1);
        Func<CancellationToken, Task>? queued = null;
        DeviceReferenceFileMode mode = DeviceReferenceFileMode.Off;
        bool hasFile = false;
        int writes = 0;
        int deletes = 0;
        var coordinator = new DeviceReferenceGenerationCoordinator(
            work => queued = work,
            _ => Task.FromResult((new List<CycleDevice>(), new List<CycleDevice>())),
            () => mode,
            (_, _, _) => { writes++; hasFile = true; },
            gate,
            () => false,
            deleteReference: () => { deletes++; hasFile = false; return true; },
            hasReference: () => hasFile);

        coordinator.Request();
        Assert.Null(queued);
        Assert.Equal(0, deletes);

        mode = DeviceReferenceFileMode.Plaintext;
        coordinator.Request();
        Assert.NotNull(queued);
        await queued!(TestContext.Current.CancellationToken);
        Assert.Equal(1, writes);

        queued = null;
        mode = DeviceReferenceFileMode.Off;
        coordinator.Request();
        Assert.NotNull(queued);
        await queued!(TestContext.Current.CancellationToken);
        Assert.Equal(1, deletes);

        queued = null;
        coordinator.Request();
        Assert.Null(queued);
        Assert.Equal(1, deletes);
    }

    [Theory]
    [InlineData(DeviceReferenceFileMode.Off)]
    [InlineData(DeviceReferenceFileMode.Hashed)]
    public async Task FailedCleanup_WarnsOnceRetriesAndClearsAfterRecovery(DeviceReferenceFileMode mode)
    {
        using var gate = new SemaphoreSlim(1, 1);
        Func<CancellationToken, Task>? queued = null;
        int attempts = 0;
        int changes = 0;
        bool Cleanup()
        {
            Assert.Equal(0, gate.CurrentCount);
            return ++attempts >= 3;
        }
        var coordinator = new DeviceReferenceGenerationCoordinator(work => queued = work,
            _ => Task.FromResult((new List<CycleDevice>(), new List<CycleDevice>())),
            () => mode, (_, _, _) => { }, gate, () => false,
            deleteReference: Cleanup, hasReference: () => attempts == 0,
            removePlaintextReferences: Cleanup, cleanupStatusChanged: () => changes++);

        await Refresh();
        await Refresh();
        Assert.True(coordinator.CleanupPending);
        Assert.Equal(1, changes);
        await Refresh();
        Assert.False(coordinator.CleanupPending);
        Assert.Equal(2, changes);
        Assert.Equal(3, attempts);

        async Task Refresh()
        {
            queued = null;
            coordinator.Request();
            Assert.NotNull(queued);
            await queued!(TestContext.Current.CancellationToken);
        }
    }

    [Fact]
    public async Task CleanupLockTimeout_WarnsUntilPlaintextIsRequestedAgain()
    {
        using var gate = new SemaphoreSlim(1, 1);
        Func<CancellationToken, Task>? queued = null;
        var mode = DeviceReferenceFileMode.Off;
        var coordinator = new DeviceReferenceGenerationCoordinator(work => queued = work,
            _ => Task.FromResult((new List<CycleDevice>(), new List<CycleDevice>())),
            () => mode, (_, _, _) => { }, gate, () => false,
            deleteReference: () => throw new IOException("Settings lock timeout"));
        coordinator.Request();
        await Assert.ThrowsAsync<IOException>(() => queued!(TestContext.Current.CancellationToken));
        Assert.True(coordinator.CleanupPending);
        mode = DeviceReferenceFileMode.Plaintext;
        coordinator.Request();
        await queued!(TestContext.Current.CancellationToken);
        Assert.False(coordinator.CleanupPending);
        Assert.Equal(1, gate.CurrentCount);
    }
}
