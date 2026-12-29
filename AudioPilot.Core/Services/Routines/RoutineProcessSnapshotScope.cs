namespace AudioPilot.Services.Routines;

/// <summary>Reuses process discovery only within one read-only request.</summary>
internal sealed class RoutineProcessSnapshotScope(IRoutineProcessSnapshotProvider source,
    RoutineProcessSnapshotCaptureOptions requiredOptions) : IRoutineProcessSnapshotProvider
{
    private readonly Lock _sync = new();
    private readonly Dictionary<RoutineProcessSnapshotCaptureOptions, Lazy<IReadOnlyList<RoutineProcessSnapshot>>> _snapshots = [];
    private Dictionary<string, (RoutineProcessSnapshot? Process, bool Closed)>? _ruleProcesses;

    public RoutineProcessSnapshot? TryCapture(int processId, RoutineProcessSnapshotCaptureOptions options = RoutineProcessSnapshotCaptureOptions.Full)
        => source.TryCapture(processId, options);

    public List<RoutineProcessSnapshot> CaptureAll(RoutineProcessSnapshotCaptureOptions options = RoutineProcessSnapshotCaptureOptions.Full)
        => [.. ReadAll(options)];

    // A writable list is part of the provider contract. Read-only callers can
    // share the protected snapshot instead of copying every process per rule.
    internal IReadOnlyList<RoutineProcessSnapshot> ReadAll(RoutineProcessSnapshotCaptureOptions options)
    {
        options |= requiredOptions;
        Lazy<IReadOnlyList<RoutineProcessSnapshot>>? snapshots = null;
        lock (_sync)
        {
            if (!_snapshots.TryGetValue(options, out snapshots))
            {
                foreach (var entry in _snapshots)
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
                    snapshots = new(() => Array.AsReadOnly(source.CaptureAll(captureOptions).ToArray()));
                    _snapshots[captureOptions] = snapshots;
                }
            }
        }

        return snapshots.Value;
    }

    // Readiness and preview must agree on the same root. Only a definite
    // absence allows a closed app to be skipped.
    internal (RoutineProcessSnapshot? Process, bool Closed) ResolveRuleProcess(string appPath)
    {
        lock (_sync)
        {
            if (_ruleProcesses != null && _ruleProcesses.TryGetValue(appPath, out var cached)) return cached;
        }

        var all = ReadAll(RoutineProcessSnapshotCaptureOptions.IncludeParentProcessId
            | Cli.CliRoutineExecutionPolicy.GetCaptureOptionsForTriggerTarget(appPath));
        RoutineProcessSnapshot? process = RoutineApplicationRouting.FindRunningProcessId(appPath, all) is int pid
            ? all.First(p => p.ProcessId == pid) : null;
        bool closed = process == null && RoutineApplicationRouting.GetApplicationPresence(appPath, all) == false;
        lock (_sync)
        {
            _ruleProcesses ??= [with(StringComparer.OrdinalIgnoreCase)];
            return _ruleProcesses[appPath] = (process, closed);
        }
    }
}
