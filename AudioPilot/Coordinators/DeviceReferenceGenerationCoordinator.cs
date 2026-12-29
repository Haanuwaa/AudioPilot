using AudioPilot.Models;

namespace AudioPilot.Coordinators;

/// <summary>Queues fresh inventory exports and prevents superseded work from committing after settings change or shutdown.</summary>
internal sealed class DeviceReferenceGenerationCoordinator(
    Action<Func<CancellationToken, Task>> queueBackgroundWork,
    Func<CancellationToken, Task<(List<CycleDevice> OutputDevices, List<CycleDevice> InputDevices)>> readInventory,
    Func<DeviceReferenceFileMode> getMode,
    Action<List<CycleDevice>, List<CycleDevice>, bool> writeReference,
    SemaphoreSlim settingsWriteGate,
    Func<bool> isStopping,
    Func<bool>? deleteReference = null,
    Func<bool>? hasReference = null,
    Func<bool>? removePlaintextReferences = null,
    Action? cleanupStatusChanged = null)
{
    private long _revision;
    private int _hasPendingOrWrittenReference;
    private bool _checkForPlaintext = true;
    private volatile bool _cleanupPending;

    internal bool CleanupPending => _cleanupPending;

    internal void Request()
    {
        long revision = Interlocked.Increment(ref _revision);
        if (isStopping()) return;
        if (!IsEnabled(getMode()))
        {
            if (deleteReference != null && (_cleanupPending || Volatile.Read(ref _hasPendingOrWrittenReference) != 0 || hasReference == null || hasReference()))
            {
                queueBackgroundWork(token => DeleteAsync(revision, token));
            }
            return;
        }
        Volatile.Write(ref _hasPendingOrWrittenReference, 1);
        queueBackgroundWork(token => GenerateAsync(revision, token));
    }

    private async Task DeleteAsync(long revision, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (isStopping() || revision != Volatile.Read(ref _revision) || IsEnabled(getMode())) return;
        await settingsWriteGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            if (isStopping() || revision != Volatile.Read(ref _revision) || IsEnabled(getMode())) return;
            if (RetireReferences(deleteReference!)) Volatile.Write(ref _hasPendingOrWrittenReference, 0);
        }
        finally { settingsWriteGate.Release(); }
    }

    private async Task GenerateAsync(long revision, CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (isStopping() || revision != Volatile.Read(ref _revision) || !IsEnabled(getMode())) return;
        // Retire plaintext on startup or a privacy change even if Core Audio is unavailable.
        // Do not remove an existing hashed export or rescan it on every refresh.
        if (_cleanupPending || (removePlaintextReferences != null && getMode() == DeviceReferenceFileMode.Hashed
            && Volatile.Read(ref _checkForPlaintext)))
        {
            await settingsWriteGate.WaitAsync(token).ConfigureAwait(false);
            try
            {
                token.ThrowIfCancellationRequested();
                if (isStopping() || revision != Volatile.Read(ref _revision)) return;
                if (getMode() == DeviceReferenceFileMode.Hashed && removePlaintextReferences != null)
                    Volatile.Write(ref _checkForPlaintext, !RetireReferences(removePlaintextReferences));
                else if (getMode() == DeviceReferenceFileMode.Plaintext)
                    SetCleanupPending(false);
                else return;
            }
            finally { settingsWriteGate.Release(); }
        }
        var (outputDevices, inputDevices) = await readInventory(token).ConfigureAwait(false);
        await settingsWriteGate.WaitAsync(token).ConfigureAwait(false);
        try
        {
            token.ThrowIfCancellationRequested();
            if (isStopping() || revision != Volatile.Read(ref _revision)) return;
            DeviceReferenceFileMode mode = getMode();
            if (!IsEnabled(mode)) return;
            if (mode == DeviceReferenceFileMode.Plaintext) Volatile.Write(ref _checkForPlaintext, true);
            writeReference(outputDevices, inputDevices, mode == DeviceReferenceFileMode.Hashed);
        }
        finally { settingsWriteGate.Release(); }
    }

    // A failed file removal or settings-lock timeout must remain visible until a successful retry.
    private bool RetireReferences(Func<bool> remove)
    {
        bool succeeded = false;
        try
        {
            succeeded = remove();
            return succeeded;
        }
        finally { SetCleanupPending(!succeeded); }
    }

    private void SetCleanupPending(bool pending)
    {
        if (_cleanupPending == pending) return;
        _cleanupPending = pending;
        cleanupStatusChanged?.Invoke();
    }

    private static bool IsEnabled(DeviceReferenceFileMode mode) => mode is DeviceReferenceFileMode.Plaintext or DeviceReferenceFileMode.Hashed;
}
