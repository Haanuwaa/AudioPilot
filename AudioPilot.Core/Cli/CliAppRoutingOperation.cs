using System.Diagnostics;
using System.Globalization;
using System.Reflection;
using AudioPilot.Logging;
using AudioPilot.Models;
using NAudio.CoreAudioApi;
using NAudio.CoreAudioApi.Interfaces;

namespace AudioPilot.Cli;

/// <summary>Applies the mixer's process-scoped device preferences in either CLI host.</summary>
internal static partial class CliAppRoutingOperation
{
    internal sealed record Target(uint ProcessId, string ProcessName, long StartedTicks);
    internal sealed record ProcessCandidate(Target Target, string? IdentityKey, bool HasMainWindow);

    internal static async Task<CliExecutionResult> ExecuteAsync(CliCommand command, ApplicationRoutingOperations routing,
        CancellationToken token, Func<uint, bool, Func<Task<ApplicationRoutingChange>>, CancellationToken, Task<ApplicationRoutingChange>>? manualScope = null,
        Func<string, Target>? resolveProcess = null,
        InspectMixer? inspectMixer = null)
    {
        var (operation, direction) = command.Action switch
        {
            CliAction.AppRouteListOutput => ("list", "output"),
            CliAction.AppRouteListInput => ("list", "input"),
            CliAction.AppRouteGetOutput => ("get", "output"),
            CliAction.AppRouteGetInput => ("get", "input"),
            CliAction.AppRouteSetOutput => ("set", "output"),
            CliAction.AppRouteSetInput => ("set", "input"),
            CliAction.AppRouteClearOutput => ("clear", "output"),
            CliAction.AppRouteClearInput => ("clear", "input"),
            _ => (string.Empty, string.Empty),
        };
        if (!Validate(command, operation, direction))
            return Error(command, 2, "app-route-invalid-command", "Invalid application routing command. See help app.");

        bool submitted = false;
        try
        {
            token.ThrowIfCancellationRequested();
            bool output = direction == "output";
            if (operation == "list")
            {
                if (routing.ByDevice == null) throw new InvalidOperationException();
                var snapshot = await routing.ByDevice(output, token);
                VoicemeeterReport? mixer = null;
                if (command.IncludeVoicemeeter)
                {
                    // Reuse the playback scan, so the Windows and mixer sections agree on active processes.
                    Func<bool, CancellationToken, Task<DeviceRoutingSnapshot>> playback = output
                        ? (_, _) => Task.FromResult(snapshot) : routing.ByDevice;
                    mixer = await (inspectMixer ?? VoicemeeterInspection.ReadAsync)(playback, token);
                }
                return ListDevices(command, snapshot, mixer);
            }
            Target target = resolveProcess != null
                ? await Task.Run(() => resolveProcess(command.Key!), token)
                : await ResolveProcessAsync(command.Key!, output, operation == "get" && command.Value != null, token);
            if (operation == "get" && command.Value != null)
            {
                if (routing.Check == null) throw new InvalidOperationException();
                var report = await routing.Check(target.ProcessId, output, target.StartedTicks, token);
                var mixer = command.IncludeVoicemeeter
                    ? await (inspectMixer ?? VoicemeeterInspection.ReadAsync)(routing.ByDevice, token) : null;
                return Explain(command, report, mixer);
            }
            ApplicationRoutingInventory inventory = await routing.Read(target.ProcessId, output, target.StartedTicks, token);
            if (operation == "get")
                return Result(command, target, direction, inventory, inventory.Preference, null, null);

            string? deviceId = null;
            if (operation == "set")
            {
                var resolved = CliDeviceSelectorResolver.ResolveExact(inventory.Devices, command.Value);
                if (!resolved.Success)
                    return Error(command, 5, resolved.Ambiguous ? "app-route-device-ambiguous"
                        : inventory.IsComplete ? "app-route-device-unavailable" : "app-route-inventory-incomplete",
                        resolved.Ambiguous ? "Several active devices match that name. Use --device-id."
                            : inventory.IsComplete ? "No active device matches the requested direction and selector. Use devices list."
                            : "Some devices could not be read. Retry or use devices list.");
                deviceId = resolved.Device!.Id;
            }

            Task<ApplicationRoutingChange> Apply()
            {
                token.ThrowIfCancellationRequested();
                submitted = true;
                return routing.Change(target.ProcessId, output, target.StartedTicks, deviceId, token);
            }
            var change = manualScope != null ? await manualScope(target.ProcessId, output, Apply, token) : await Apply();
            if (change.TargetUnavailable)
                return Error(command, 5, "app-route-device-unavailable", "The selected device is no longer available. Use devices list and try again.");
            return Result(command, target, direction, inventory, change.Preference, change, deviceId);
        }
        catch (OperationCanceledException) when (!submitted) { throw; }
        catch (AmbiguousMatchException) when (!submitted)
        {
            return Error(command, 5, "app-route-process-ambiguous", "Several running processes match. Select one --pid.");
        }
        catch (ArgumentException) when (!submitted)
        {
            return Error(command, 5, "app-route-process-unavailable", "The selected process is no longer running.");
        }
        catch (Exception ex)
        {
            Logger.Instance.Warning("AppRouting", $"app-route-unavailable | submitted={submitted} error={ex.GetType().Name} hresult=0x{ex.HResult:X8}");
            return Error(command, 3, submitted ? "app-route-result-unknown" : "app-route-unavailable",
                submitted ? "The routing request may have applied. Read its preference before retrying."
                    : "Could not inspect the application or its device preferences. No routing change was sent.");
        }
    }

    private static bool Validate(CliCommand command, string operation, string direction)
    {
        if (operation.Length == 0) return false;
        if (command.IncludeVoicemeeter && !CliCommand.SupportsVoicemeeter(command.Action, command.Value)) return false;
        if (operation == "list") return command.Key == null && command.Value is null or "include-idle";
        string[] args = ["app", "route", operation, direction];
        if (command.Key?.StartsWith("pid:", StringComparison.Ordinal) == true) args = [.. args, "--pid", command.Key[4..]];
        else if (command.Key?.StartsWith("name:", StringComparison.Ordinal) == true) args = [.. args, "--process", command.Key[5..]];
        else return false;
        if (operation == "set")
        {
            var query = CliDeviceSelectorResolver.Decode(command.Value);
            if (query.Kind == CliDeviceSelectorKind.Raw) return false;
            args = [.. args, query.Kind == CliDeviceSelectorKind.ExactId ? "--device-id" : "--device", query.Value];
        }
        else if (operation == "get" && command.Value != null)
            args = [.. args, "--explain", "--role", command.Value];
        else if (command.Value != null) return false;
        return CliCommand.TryParse(args, out var parsed, out _) && parsed.Action == command.Action
            && parsed.Key == command.Key && parsed.Value == command.Value;
    }

    private static async Task<Target> ResolveProcessAsync(string selector, bool output, bool explain, CancellationToken token)
    {
        if (selector.StartsWith("pid:", StringComparison.Ordinal))
        {
            return await Task.Run(() =>
            {
                using var process = Process.GetProcessById(int.Parse(selector.AsSpan(4), CultureInfo.InvariantCulture));
                return Capture(process);
            }, token);
        }

        List<ProcessCandidate> candidates = await Task.Run(() => CaptureCandidatesByName(selector[5..], explain), token);
        if (candidates.Count == 0)
        {
            throw new ArgumentException("Process not found.", nameof(selector));
        }

        if (candidates.Count == 1)
        {
            return candidates[0].Target;
        }

        HashSet<uint> activeSessionPids = await CollectActiveSessionProcessIdsAsync(output ? DataFlow.Render : DataFlow.Capture, explain, token);
        return ResolveProcessFromCandidates(candidates, activeSessionPids, explain);
    }

    internal static Target ResolveProcessFromCandidates(
        IReadOnlyList<ProcessCandidate> candidates,
        IReadOnlySet<uint> activeSessionProcessIds, bool requireOneActive = false)
    {
        if (candidates.Count == 0)
        {
            throw new ArgumentException("Process not found.", nameof(candidates));
        }

        if (candidates.Count == 1)
        {
            return candidates[0].Target;
        }

        List<ProcessCandidate> activeAudioMatches = [.. candidates.Where(c => activeSessionProcessIds.Contains(c.Target.ProcessId))];
        if (activeAudioMatches.Count == 1)
        {
            return activeAudioMatches[0].Target;
        }

        // A representative PID works for shared preferences, but cannot stand in for a live stream.
        if (requireOneActive) throw new AmbiguousMatchException();

        string? sharedIdentity = candidates[0].IdentityKey;
        bool allSameExecutable = !string.IsNullOrEmpty(sharedIdentity)
            && candidates.All(c => string.Equals(c.IdentityKey, sharedIdentity, StringComparison.Ordinal));
        if (!allSameExecutable)
        {
            throw new AmbiguousMatchException();
        }

        List<ProcessCandidate> preferredPool = activeAudioMatches.Count > 0 ? activeAudioMatches : [.. candidates];
        return preferredPool
            .OrderByDescending(static c => c.HasMainWindow)
            .ThenBy(static c => c.Target.StartedTicks)
            .ThenBy(static c => c.Target.ProcessId)
            .First()
            .Target;
    }

    private static List<ProcessCandidate> CaptureCandidatesByName(string processName, bool explain)
    {
        Process[] matches = Process.GetProcessesByName(processName);
        var candidates = new List<ProcessCandidate>(matches.Length);
        try
        {
            foreach (Process process in matches)
            {
                try
                {
                    Target target = Capture(process);
                    // Live comparisons require a unique stream owner. They never use the
                    // shared-preference fallback, so skip executable and window lookups.
                    if (explain || matches.Length == 1)
                    {
                        candidates.Add(new ProcessCandidate(target, null, false));
                        continue;
                    }
                    (_, string? identityKey) = ProcessEnumerationHelper.TryGetMixerAppIdentity(target.ProcessId);
                    bool hasMainWindow = false;
                    try { hasMainWindow = process.MainWindowHandle != nint.Zero; }
                    catch (Exception) { }
                    candidates.Add(new ProcessCandidate(target, identityKey, hasMainWindow));
                }
                catch (ArgumentException)
                {
                    // Process exited during enumeration; skip it.
                }
            }
        }
        finally
        {
            foreach (Process process in matches)
            {
                process.Dispose();
            }
        }

        return candidates;
    }

    private static async Task<HashSet<uint>> CollectActiveSessionProcessIdsAsync(DataFlow flow, bool activeOnly, CancellationToken token)
    {
        try
        {
            return await ComThreadingHelper.RunOnCoreAudioThreadAsync(() =>
            {
                var processIds = new HashSet<uint>();
                using var enumerator = new MMDeviceEnumerator();
                using MMDeviceCollection devices = enumerator.EnumerateAudioEndPoints(flow, DeviceState.Active);
                int deviceCount = devices.Count;
                for (int d = 0; d < deviceCount; d++)
                {
                    token.ThrowIfCancellationRequested();
                    using MMDevice device = devices[d];
                    try
                    {
                        using var manager = device.AudioSessionManager;
                        using SessionCollection sessions = manager.Sessions;
                        int sessionCount = sessions.Count;
                        for (int index = 0; index < sessionCount; index++)
                        {
                            token.ThrowIfCancellationRequested();
                            using AudioSessionControl session = sessions[index];
                            if ((activeOnly ? session.State != AudioSessionState.AudioSessionStateActive : session.State == AudioSessionState.AudioSessionStateExpired)
                                || session.IsSystemSoundsSession)
                            {
                                continue;
                            }

                            uint pid = session.GetProcessID;
                            if (pid != 0)
                            {
                                processIds.Add(pid);
                            }
                        }
                    }
                    catch (OperationCanceledException) when (token.IsCancellationRequested)
                    {
                        throw;
                    }
                    catch (Exception)
                    {
                        if (activeOnly) return [];
                        // Best-effort narrowing; ignore inaccessible endpoints.
                    }
                }

                return processIds;
            }, token);
        }
        catch (OperationCanceledException) when (token.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception)
        {
            return [];
        }
    }

    private static Target Capture(Process process)
    {
        if (process.HasExited) throw new ArgumentException("Process exited.", nameof(process));
        long started;
        string processName;
        try
        {
            started = process.StartTime.ToUniversalTime().Ticks;
            processName = process.ProcessName;
        }
        catch (InvalidOperationException) when (process.HasExited)
        {
            throw new ArgumentException("Process exited.", nameof(process));
        }

        if (process.HasExited) throw new ArgumentException("Process exited.", nameof(process));
        return new(checked((uint)process.Id), processName, started);
    }

    private static CliExecutionResult Result(CliCommand command, Target target, string direction, ApplicationRoutingInventory inventory,
        ApplicationDevicePreference preference, ApplicationRoutingChange? change, string? requestedDevice)
    {
        ProcessAudioRoutingResult? applied = change?.Result;
        bool rejected = applied == ProcessAudioRoutingResult.Failed && change?.MayHaveWritten == false;
        bool confirmed = preference.Available && !preference.Mixed && string.Equals(preference.DeviceId, requestedDevice, StringComparison.OrdinalIgnoreCase);
        bool success = applied.HasValue ? applied != ProcessAudioRoutingResult.Failed && confirmed : preference.Available;
        string code = rejected ? "app-route-not-applied" : applied == ProcessAudioRoutingResult.Failed ? "app-route-partial"
            : !success ? "app-route-unconfirmed" : applied.HasValue ? "app-route-saved" : "app-route-read";
        string state = !preference.Available ? "unknown" : preference.Mixed ? "mixed" : preference.DeviceId == null ? "default" : "device";
        string? deviceId = state == "device" ? preference.DeviceId : null;
        CycleDevice? device = deviceId == null ? null : inventory.Devices.FirstOrDefault(item => string.Equals(item.Id, deviceId, StringComparison.OrdinalIgnoreCase));
        string message = rejected ? "Windows rejected the routing request before accepting any audio roles."
            : applied == ProcessAudioRoutingResult.Failed ? "Could not apply all audio roles. Some changes may have applied; read the preference before retrying."
            : !success ? "The preference could not be confirmed. Read it again before retrying a change."
            : !applied.HasValue ? "Current application device preference."
            : applied == ProcessAudioRoutingResult.DeferredNoAudio ? "Preference saved; waiting for app audio."
            : "Preference saved. Some apps need to restart audio.";
        string? Display(string? value) => value == null ? null : command.RedactOutput ? LogPrivacy.RedactedLabel(value) : value;
        string processName = Display(target.ProcessName)!;
        string? displayedId = Display(deviceId), deviceName = Display(device?.Name);
        string displayedPreference = state switch
        {
            "default" => "Windows default",
            "device" => deviceName == null ? displayedId! : $"{deviceName} ({displayedId})",
            "mixed" => "different devices across audio roles",
            _ => "unknown",
        };
        var payload = new
        {
            Success = success,
            DiagCode = code,
            ProcessId = command.RedactOutput ? (uint?)null : target.ProcessId,
            ProcessName = processName,
            Direction = direction,
            PreferenceState = state,
            DeviceId = displayedId,
            DeviceName = deviceName,
            DeviceAvailable = deviceId == null || (device == null && !inventory.IsComplete) ? (bool?)null : device != null,
            Deferred = applied == ProcessAudioRoutingResult.DeferredNoAudio,
            Message = message,
        };
        if (!command.JsonOutput && !CliMessages.IsEnglish)
        {
            var language = CliLanguage.Localization;
            string value = state switch
            {
                "default" => language["Mixer_WindowsDefault"],
                "mixed" => language["Mix_Different"],
                "unknown" => language["Diag_Unknown"],
                _ => displayedPreference,
            };
            string status = rejected ? $"Windows: {CliMessages.Rejected}"
                : applied == ProcessAudioRoutingResult.Failed ? $"{CliMessages.Partial} {CliMessages.Uncertain} (app route get)"
                : !success ? $"{CliMessages.Uncertain} (app route get)"
                : !applied.HasValue ? ""
                : applied == ProcessAudioRoutingResult.DeferredNoAudio ? language["Mixer_PreferenceSavedWaitingForAppAudio"]
                : CliMessages.SavedAudio;
            return new(success ? 0 : 3, $"[diag-code:{code}] {processName}: {language[direction == "output" ? "Common_Output" : "Common_Input"]} · {language["Routing_Preference"]} = {value}. {status}".TrimEnd());
        }
        string text = command.JsonOutput
            ? (success
                ? CliOutputFormatter.SerializeCliJson(payload)
                : CliOutputFormatter.SerializeCliErrorJson(payload, 3, code, message))
            : $"[diag-code:{code}] {processName}: {direction} preference = {displayedPreference}. {message}";
        return new(success ? 0 : 3, text);
    }

    private static CliExecutionResult Error(CliCommand command, int exitCode, string code, string message) =>
        CliCommandExecutor.BuildExecutionFailureResult(exitCode, code, message, command.JsonOutput);
}
