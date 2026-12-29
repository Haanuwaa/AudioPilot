using AudioPilot.Constants;
using AudioPilot.Logging;
using AudioPilot.UpdateProtocol;

namespace AudioPilot.Services.Configuration
{
    internal readonly record struct StartupRegistrationSnapshot(
        bool RunExists, bool RunMatches, bool TaskExists, bool TaskMatches, bool TaskEnabled, bool Available)
    {
        internal bool Matches(bool useScheduledTask) => useScheduledTask ? TaskMatches && !RunExists : RunMatches;
        internal bool HasOtherTarget => (RunExists && !RunMatches) || (TaskExists && !TaskMatches);
    }

    internal enum StartupRegistrationOutcome
    {
        Applied,
        SchedulerUnavailable,
    }

    public class StartupService
    {
        private const int MaxRunCommandLength = 260;
        private static readonly Lock RegistrationLock = new();
        private readonly IStartupTaskStore _taskStore;
        private readonly Logger _logger;
        private readonly IUserRegistryAccessor _registry;
        private readonly string _startupRegistryPath;
        private readonly string _startupValueName;
        private readonly string? _startupExecutablePath;

        public StartupService()
            : this(AppConstants.Registry.StartupPath, AppConstants.Identity.AppName)
        {
        }

        internal StartupService(string startupRegistryPath, string startupValueName)
            : this(startupRegistryPath, startupValueName, logger: null)
        {
        }

        internal StartupService(string startupRegistryPath, string startupValueName, Logger? logger)
            : this(startupRegistryPath, startupValueName, logger, CurrentUserRegistryAccessor.Instance)
        {
        }

        internal StartupService(
            string startupRegistryPath,
            string startupValueName,
            Logger? logger,
            IUserRegistryAccessor registry,
            string? startupExecutablePath = null,
            IStartupTaskStore? taskStore = null)
        {
            _logger = logger ?? Logger.Instance;
            _registry = registry;
            _startupRegistryPath = startupRegistryPath;
            _startupValueName = startupValueName;
            _startupExecutablePath = startupExecutablePath;
            _taskStore = taskStore ?? new WindowsStartupTaskStore(startupValueName);
        }

        internal static StartupService CreateForExecutable(string startupExecutablePath)
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(startupExecutablePath);
            return new StartupService(
                AppConstants.Registry.StartupPath,
                AppConstants.Identity.AppName,
                logger: null,
                CurrentUserRegistryAccessor.Instance,
                startupExecutablePath);
        }

        public void AddToStartup(string? startupRegistryOpId = null, bool useScheduledTask = false, bool preserveDisabledTask = false)
        {
            ApplyRegistration(true, useScheduledTask, startupRegistryOpId: startupRegistryOpId, preserveDisabledTask: preserveDisabledTask);
        }

        public void RemoveFromStartup(string? startupRegistryOpId = null)
        {
            if (ApplyRegistration(false, false, startupRegistryOpId: startupRegistryOpId, allowIncompleteDisable: true)
                == StartupRegistrationOutcome.SchedulerUnavailable)
            {
                throw new InvalidOperationException("The Windows Run entry is off, but AudioPilot could not check or remove its scheduled task.");
            }
        }

        /// <summary>
        /// Changes startup registration and optionally persists settings. When <paramref name="allowIncompleteDisable"/>
        /// is set, disabling can remove a verified Run entry and save the preference even if Task Scheduler is
        /// unavailable. In that case <see cref="StartupRegistrationOutcome.SchedulerUnavailable"/> means a task may remain.
        /// </summary>
        /// <exception cref="AggregateException">Registration or persistence failed and at least one rollback step also failed.</exception>
        internal StartupRegistrationOutcome ApplyRegistration(bool enabled, bool useScheduledTask, Action? persistSettings = null,
            string? startupRegistryOpId = null, bool preserveDisabledTask = false, bool allowIncompleteDisable = false,
            bool automaticRepair = false)
        {
            if (DiagnosticSession.IsActive)
            {
                if (enabled) throw new InvalidOperationException("Startup registration is disabled in diagnostic sessions.");
                persistSettings?.Invoke();
                return StartupRegistrationOutcome.Applied;
            }
            string opId = startupRegistryOpId ?? $"startup:{Guid.NewGuid():N}";
            lock (RegistrationLock)
            {
                if (AppDataPaths.IsPackagedDeployment())
                {
                    if (enabled && useScheduledTask)
                        throw new InvalidOperationException("Packaged startup is managed by Windows.");
                    PackagedStartup.Apply(enabled, persistSettings);
                    return StartupRegistrationOutcome.Applied;
                }
                object? previousRun = null;
                string? previousTask = null;
                Exception? schedulerFailure = null;
                bool runTouched = false;
                bool taskTouched = false;
                try
                {
                    string? executable = enabled ? GetStartupExecutablePath() : null;
                    previousRun = _registry.GetValue(_startupRegistryPath, _startupValueName);
                    bool CanDisableRunIndependently() =>
                        !enabled && allowIncompleteDisable && (previousRun == null || RunMatchesExecutable(previousRun));
                    try { previousTask = _taskStore.Read(); }
                    catch (Exception ex) when (CanDisableRunIndependently()) { schedulerFailure = ex; }
                    // Another copy can register between startup planning and this transaction.
                    // Only an explicit enable may take over an occupied registration.
                    if (automaticRepair && enabled)
                    {
                        preserveDisabledTask = true;
                        if ((previousRun != null && !RunMatchesExecutable(previousRun)) ||
                            (previousTask != null && !StartupTaskDefinition.Matches(previousTask, executable!, _taskStore.UserSid,
                                includeDisabled: useScheduledTask)))
                            throw new InvalidOperationException("The startup registration changed before it could be repaired.");
                    }
                    if (enabled && useScheduledTask)
                    {
                        string sid = _taskStore.UserSid;
                        if (!StartupTaskDefinition.Matches(previousTask, executable!, sid, preserveDisabledTask, out bool wasEnabled))
                        {
                            bool taskEnabled = !preserveDisabledTask || previousTask == null || wasEnabled;
                            string definition = StartupTaskDefinition.Create(executable!, sid, taskEnabled);
                            taskTouched = true;
                            _taskStore.Write(definition);
                        }
                        if (previousRun != null)
                        {
                            runTouched = true;
                            _registry.DeleteValue(_startupRegistryPath, _startupValueName);
                        }
                    }
                    else
                    {
                        if (enabled)
                        {
                            _logger.Info("StartupService", () => $"add-startup-start | opId={opId}");
                            _logger.Trace("StartupService", () => $"{AppConstants.Audio.LogEvents.Startup.AddStartupPath} | opId={opId} exeFile={Path.GetFileName(executable)}");
                            string command = BuildStartupCommand(executable!);
                            if (!string.Equals(previousRun as string, command, StringComparison.Ordinal))
                            {
                                runTouched = true;
                                _registry.SetValue(_startupRegistryPath, _startupValueName, command);
                            }
                        }
                        // A portable copy can own one entry while an installed copy owns the other.
                        if (previousTask != null && (enabled ||
                            StartupTaskDefinition.Matches(previousTask, GetStartupExecutablePath(), _taskStore.UserSid, includeDisabled: true)))
                        {
                            taskTouched = true;
                            try { _taskStore.Delete(); }
                            catch (Exception ex) when (CanDisableRunIndependently()) { schedulerFailure = ex; }
                        }
                        if (!enabled && previousRun != null && RunMatchesExecutable(previousRun))
                        {
                            runTouched = true;
                            _registry.DeleteValue(_startupRegistryPath, _startupValueName);
                        }
                    }
                    persistSettings?.Invoke();
                    if (schedulerFailure != null)
                    {
                        _logger.Warning("StartupService", () => $"startup-disable-incomplete | opId={opId} reason=task-scheduler-unavailable",
                            nameof(ApplyRegistration), schedulerFailure);
                        return StartupRegistrationOutcome.SchedulerUnavailable;
                    }
                    _logger.Info("StartupService", () => $"startup-registration-applied | opId={opId} enabled={enabled} mode={(!enabled ? "disabled" : useScheduledTask ? "scheduled-task" : "run-key")}");
                    return StartupRegistrationOutcome.Applied;
                }
                catch (Exception ex)
                {
                    List<Exception> failures = [ex];
                    if (taskTouched)
                    {
                        try
                        {
                            if (previousTask == null) _taskStore.Delete();
                            else _taskStore.Write(previousTask);
                        }
                        catch (Exception rollbackException) { failures.Add(rollbackException); }
                    }
                    if (runTouched)
                    {
                        try
                        {
                            if (previousRun == null) _registry.DeleteValue(_startupRegistryPath, _startupValueName);
                            else _registry.SetValue(_startupRegistryPath, _startupValueName, previousRun);
                        }
                        catch (Exception rollbackException) { failures.Add(rollbackException); }
                    }
                    _logger.Error("StartupService", () => $"startup-registration-failed | opId={opId} rollbackSucceeded={failures.Count == 1}", nameof(ApplyRegistration), ex);
                    if (failures.Count > 1) throw new AggregateException("Startup registration and restoration failed.", failures);
                    throw;
                }
            }
        }

        internal StartupRegistrationSnapshot ReadRegistration(bool skipTaskIfRunMatches, string? startupRegistryOpId)
        {
            if (DiagnosticSession.IsActive) return new(false, false, false, false, false, Available: true);

            lock (RegistrationLock)
            {
                try
                {
                    if (AppDataPaths.IsPackagedDeployment())
                    {
                        bool enabledByWindows = PackagedStartup.Enabled;
                        return new(enabledByWindows, enabledByWindows, false, false, false, Available: true);
                    }
                    object? run = _registry.GetValue(_startupRegistryPath, _startupValueName);
                    bool runMatches = run != null && RunMatchesExecutable(run);
                    if (skipTaskIfRunMatches && runMatches)
                        return new(true, true, false, false, false, Available: true);

                    string? task = _taskStore.Read();
                    if (task == null) return new(run != null, runMatches, false, false, false, Available: true);
                    bool taskMatches = StartupTaskDefinition.Matches(task, GetStartupExecutablePath(), _taskStore.UserSid, includeDisabled: true, out bool enabled);
                    return new(run != null, runMatches, true, taskMatches, enabled, Available: true);
                }
                catch (Exception ex)
                {
                    _logger.Warning("StartupService", () => $"startup-registration-check-failed | opId={startupRegistryOpId}", nameof(ReadRegistration), ex);
                    return default;
                }
            }
        }

        public bool IsInStartup(string? startupRegistryOpId = null)
        {
            if (DiagnosticSession.IsActive) return false;
            try
            {
                if (AppDataPaths.IsPackagedDeployment()) return PackagedStartup.Enabled;
                return _registry.GetValue(_startupRegistryPath, _startupValueName) != null || _taskStore.Read() != null;
            }
            catch (Exception ex)
            {
                _logger.Error("StartupService", () => $"startup-registration-check-failed | opId={startupRegistryOpId}", nameof(IsInStartup), ex);
                return false;
            }
        }

        public bool IsInStartupWithValidPath(string? startupRegistryOpId = null, bool? useScheduledTask = null, bool includeDisabled = false)
        {
            if (DiagnosticSession.IsActive) return false;
            try
            {
                if (AppDataPaths.IsPackagedDeployment()) return useScheduledTask != true && PackagedStartup.Enabled;
                if (!useScheduledTask.HasValue)
                {
                    // Status is about this copy. Another copy's Run value cannot turn off our task.
                    return IsInStartupWithValidPath(startupRegistryOpId, false, includeDisabled)
                        || StartupTaskDefinition.Matches(_taskStore.Read(), GetStartupExecutablePath(), _taskStore.UserSid, includeDisabled);
                }
                if (useScheduledTask.Value)
                {
                    return StartupTaskDefinition.Matches(_taskStore.Read(), GetStartupExecutablePath(), _taskStore.UserSid, includeDisabled)
                        && _registry.GetValue(_startupRegistryPath, _startupValueName) == null;
                }
                object? value = _registry.GetValue(_startupRegistryPath, _startupValueName);
                if (value == null) return false;
                bool matches = RunMatchesExecutable(value);
                if (!matches)
                {
                    _logger.Warning("StartupService", () => $"{AppConstants.Audio.LogEvents.Startup.IsInStartupValidPath} | {FormatStartupRegistryOpIdPrefix(startupRegistryOpId)}result=false reason=path-mismatch");
                }
                return matches;
            }
            catch (Exception ex)
            {
                _logger.Error("StartupService", "Failed to validate startup registration", nameof(IsInStartupWithValidPath), ex);
                return false;
            }
        }

        private bool RunMatchesExecutable(object value)
        {
            if (value is not string command || command.Length > MaxRunCommandLength ||
                !TryParseStartupCommand(command, out string path) || !Path.IsPathFullyQualified(path))
            {
                return false;
            }

            try
            {
                return string.Equals(Path.GetFullPath(path), GetStartupExecutablePath(), StringComparison.OrdinalIgnoreCase);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                return false;
            }
        }

        private static bool TryParseStartupCommand(string registryValue, out string executablePath)
        {
            executablePath = string.Empty;
            string trimmed = registryValue.Trim();
            string arguments;

            if (trimmed.StartsWith('"'))
            {
                int endQuote = trimmed.IndexOf('\"', 1);
                if (endQuote <= 1 || endQuote + 1 >= trimmed.Length || trimmed[endQuote + 1] is not (' ' or '\t'))
                {
                    return false;
                }

                executablePath = trimmed[1..endQuote];
                arguments = trimmed[(endQuote + 1)..].Trim();
                return string.Equals(arguments, "-startup", StringComparison.OrdinalIgnoreCase);
            }

            int spaceIndex = trimmed.IndexOf(' ');
            if (spaceIndex <= 0)
            {
                return false;
            }

            executablePath = trimmed[..spaceIndex];
            arguments = trimmed[(spaceIndex + 1)..].Trim();
            return string.Equals(arguments, "-startup", StringComparison.OrdinalIgnoreCase);
        }

        public void ValidateAndUpdateStartupPath(string? startupRegistryOpId = null, bool useScheduledTask = false)
        {
            if (AppDataPaths.IsPackagedDeployment()) return;
            StartupRegistrationSnapshot registration = ReadRegistration(!useScheduledTask, startupRegistryOpId);
            if (!registration.Available || registration.Matches(useScheduledTask) || (!registration.RunExists && !registration.TaskExists)) return;

            _logger.Info("StartupService", () => $"validate-startup-path-update | opId={startupRegistryOpId}");
            _logger.Trace("StartupService", () => $"{AppConstants.Audio.LogEvents.Startup.ValidateStartupPathValues} | opId={startupRegistryOpId}");
            AddToStartup(startupRegistryOpId, useScheduledTask, preserveDisabledTask: true);
        }

        private string GetStartupExecutablePath()
        {
            string? path = _startupExecutablePath ?? Environment.ProcessPath;

            if (string.IsNullOrWhiteSpace(path))
            {
                throw new InvalidOperationException("The AudioPilot startup executable path is unavailable.");
            }

            string fullPath = System.IO.Path.GetFullPath(path);
            if (fullPath.Contains('"', StringComparison.Ordinal))
            {
                throw new InvalidOperationException("The AudioPilot startup executable path contains an invalid quote character.");
            }

            if (_startupExecutablePath != null && !File.Exists(fullPath))
            {
                throw new FileNotFoundException("The AudioPilot startup executable does not exist.", fullPath);
            }

            return PortableLayout.GetLaunchExecutable(fullPath);
        }

        private static string BuildStartupCommand(string executablePath)
        {
            string command = $"\"{executablePath}\" -startup";
            if (command.Length > MaxRunCommandLength)
                throw new PathTooLongException("The Windows Run command exceeds 260 characters. Use Task Scheduler or a shorter installation path.");
            return command;
        }

        private static string FormatStartupRegistryOpIdPrefix(string? startupRegistryOpId)
        {
            return string.IsNullOrWhiteSpace(startupRegistryOpId)
                ? string.Empty
                : $"opId={startupRegistryOpId} ";
        }
    }
}
