namespace AudioPilot.Services.Routines;

/// <summary>Reuses process discovery only within one read-only request.</summary>
internal sealed class RoutineProcessSnapshotScope(IRoutineProcessSnapshotProvider source,
    RoutineProcessSnapshotCaptureOptions requiredOptions) : IRoutineProcessSnapshotProvider
{
    private readonly Lock _sync = new();
    private readonly Dictionary<RoutineProcessSnapshotCaptureOptions, Lazy<RoutineProcessSnapshot[]>> _snapshots = [];

    public RoutineProcessSnapshot? TryCapture(int processId, RoutineProcessSnapshotCaptureOptions options = RoutineProcessSnapshotCaptureOptions.Full)
        => source.TryCapture(processId, options);

    public List<RoutineProcessSnapshot> CaptureAll(RoutineProcessSnapshotCaptureOptions options = RoutineProcessSnapshotCaptureOptions.Full)
    {
        options |= requiredOptions;
        Lazy<RoutineProcessSnapshot[]>? snapshots = null;
        lock (_sync)
        {
            if (!_snapshots.TryGetValue(options, out snapshots))
            {
                foreach (KeyValuePair<RoutineProcessSnapshotCaptureOptions, Lazy<RoutineProcessSnapshot[]>> entry in _snapshots)
                {
                    if ((entry.Key & options) == options)
                    {
                        snapshots = entry.Value;
                        break;
                    }
                }

                if (snapshots == null)
                {
                    RoutineProcessSnapshotCaptureOptions captureOptions = options;
                    snapshots = new(() => [.. source.CaptureAll(captureOptions)]);
                    _snapshots[captureOptions] = snapshots;
                }
            }
        }

        return [.. snapshots.Value];
    }
}
