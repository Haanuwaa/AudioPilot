using System.IO;
using System.Text.Json;
using AudioPilot.Cli;
using AudioPilot.Coordinators;
using AudioPilot.Models;
using AudioPilot.Services.Routines;

namespace AudioPilot.ViewModels
{
    public partial class AppViewModel
    {
        public IReadOnlyList<AudioRoutine> GetRoutinesSnapshotForCli()
        {
            Settings settings = CurrentSettings ?? _settings.LoadSettings();
            return CloneRoutines(settings.Routines.Items);
        }

        public async Task<CliExecutionResult> RunRoutineFromCliAsync(string selector, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ShutdownToken);
            Settings settings = CurrentSettings ?? _settings.LoadSettings();
            var coordinator = new CliRoutineCommandCoordinator(
                _routineRuntime.ProcessSnapshots,
                (routine, processId) => ExecuteRoutineForResolvedProcessAsync(routine, processId ?? 0, showOverlay: true, executionSource: "cli", cancellationToken: linked.Token, trackLifetime: false),
                RecordExecutionHistory);
            return await coordinator.RunAsync(CloneRoutines(settings.Routines.Items), selector, jsonOutput, redactOutput).ConfigureAwait(false);
        }

        public async Task<CliExecutionResult> CheckRoutineFromCliAsync(string selector, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ShutdownToken);
            Settings settings = CurrentSettings ?? _settings.LoadSettingsReadOnly();
            return await CliRoutineCheckCoordinator.CheckAsync(CloneRoutines(settings.Routines.Items), selector,
                () => new(RoutineReadOperations.Create(_audio, _logger, _routineRuntime.ProcessSnapshots) with
                {
                    GetMuteBlockReason = GetRoutineMuteBlockReason,
                    GetListenMonitorOutput = GetConfiguredListenMonitorOutputForReadiness,
                }, _routineRuntime.ProcessSnapshots),
                jsonOutput, redactOutput, linked.Token).ConfigureAwait(false);
        }

        public CliExecutionResult SetRoutineEnabledFromCli(string selector, bool enabled, bool jsonOutput, bool redactOutput = false)
        {
            Settings previous = CurrentSettings ?? _settings.LoadSettings();
            Settings settings = previous.Clone();
            CliRoutineResolutionResult resolution = CliRoutineResolver.Resolve(settings.Routines.Items, selector);
            if (resolution.Status != CliRoutineResolutionStatus.Success || resolution.Routine == null)
            {
                return CliRoutineCommandCoordinator.BuildErrorResult(5, resolution.ErrorCode, resolution.Message, jsonOutput, redactOutput: redactOutput);
            }

            AudioRoutine routine = resolution.Routine;
            bool updated = routine.Enabled != enabled;
            if (!updated)
            {
                return new CliExecutionResult(0, CliOutputFormatter.FormatRoutineStateChange(routine, enabled, updated: false, jsonOutput, redactOutput));
            }

            routine.Enabled = enabled;

            if (enabled && !SettingsCommitValidator.TryValidateRoutineStateMutation(previous, settings, out string? validationError))
            {
                return BuildCliRoutineMutationError(5, "routine-invalid", validationError!, jsonOutput, redactOutput);
            }

            try
            {
                ValidateCliDraftConflicts(previous, settings);
                _settings.SaveSettings(settings);
                PublishCliPersistedSettings(settings);
                return new CliExecutionResult(0, CliOutputFormatter.FormatRoutineStateChange(routine, enabled, updated, jsonOutput, redactOutput));
            }
            catch (CliDraftConflictException ex)
            {
                return BuildCliRoutineMutationError(5, "gui-draft-conflict", ex.Message, jsonOutput, redactOutput);
            }
            catch (Exception ex)
            {
                _logger.Error("AppViewModel", "cli-routine-set-failed", nameof(SetRoutineEnabledFromCli), ex);
                return CliRoutineCommandCoordinator.BuildErrorResult(3, "routine-update-failed", $"Failed to update routine '{routine.Name}'.", jsonOutput, routine, redactOutput: redactOutput);
            }
        }

        public async Task<CliExecutionResult> SetRoutineEnabledFromCliAsync(string selector, bool enabled, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ShutdownToken);
            AudioRoutine? selectedRoutine = null;
            try
            {
                CliSettingsMutationOutcome<CliExecutionResult> outcome = await AppCliSettingsMutationCoordinator.ExecuteAsync(
                    GetCachedSettingsSnapshot,
                    () => Task.Run(_settings.LoadSettings),
                    settings =>
                    {
                        Settings? previous = enabled ? settings.Clone() : null;
                        CliRoutineResolutionResult resolution = CliRoutineResolver.Resolve(settings.Routines.Items, selector);
                        if (resolution.Status != CliRoutineResolutionStatus.Success || resolution.Routine == null)
                        {
                            return new CliSettingsMutationDecision<CliExecutionResult>(
                                CliRoutineCommandCoordinator.BuildErrorResult(5, resolution.ErrorCode, resolution.Message, jsonOutput, redactOutput: redactOutput),
                                Persist: false);
                        }

                        selectedRoutine = resolution.Routine;
                        bool updated = selectedRoutine.Enabled != enabled;
                        selectedRoutine.Enabled = enabled;
                        if (enabled && updated && !SettingsCommitValidator.TryValidateRoutineStateMutation(previous!, settings, out string? validationError))
                        {
                            return new CliSettingsMutationDecision<CliExecutionResult>(
                                BuildCliRoutineMutationError(5, "routine-invalid", validationError!, jsonOutput, redactOutput),
                                Persist: false);
                        }

                        return new CliSettingsMutationDecision<CliExecutionResult>(
                            new CliExecutionResult(0, CliOutputFormatter.FormatRoutineStateChange(selectedRoutine, enabled, updated, jsonOutput, redactOutput)),
                            Persist: updated);
                    },
                    settings => Task.Run(() => _settings.SaveSettings(settings), linked.Token),
                    PublishCliPersistedSettings,
                    _settingsWriteSemaphore,
                    ValidateCliDraftConflicts, linked.Token);

                return outcome.Result;
            }
            catch (OperationCanceledException) when (linked.Token.IsCancellationRequested)
            {
                throw;
            }
            catch (CliDraftConflictException ex)
            {
                return BuildCliRoutineMutationError(5, "gui-draft-conflict", ex.Message, jsonOutput, redactOutput);
            }
            catch (Exception ex)
            {
                _logger.Error("AppViewModel", "cli-routine-set-failed", nameof(SetRoutineEnabledFromCliAsync), ex);
                return CliRoutineCommandCoordinator.BuildErrorResult(3, "routine-update-failed", $"Failed to update routine '{selectedRoutine?.Name ?? selector}'.", jsonOutput, selectedRoutine, redactOutput: redactOutput);
            }
        }

        public CliExecutionResult CreateRoutineFromCli(string path, bool allowAnyPath, bool jsonOutput, bool redactOutput = false)
        {
            if (!TryLoadRoutineDraftForCli(path, allowAnyPath, out string? fullPath, out AudioRoutine? draft, out CliExecutionResult errorResult, jsonOutput, redactOutput))
            {
                return errorResult;
            }

            Settings settings = (CurrentSettings ?? _settings.LoadSettings()).Clone();
            RoutineMutationCoordinator.RoutineMutationResult mutation = RoutineMutationCoordinator.Create(settings, draft!);
            if (!mutation.Success)
            {
                return BuildCliRoutineMutationError(mutation.ExitCode, mutation.ErrorCode, mutation.Message, jsonOutput, redactOutput);
            }

            try
            {
                PersistCliSettingsMutation(settings);
                return new CliExecutionResult(0, CliOutputFormatter.FormatRoutineMutationResult(mutation.Routine!, mutation.ErrorCode, "Created", jsonOutput, redactOutput));
            }
            catch (InvalidDataException ex)
            {
                return BuildCliRoutineMutationError(3, "settings-invalid-data", ex.Message, jsonOutput, redactOutput);
            }
            catch (CliDraftConflictException ex)
            {
                return BuildCliRoutineMutationError(5, "gui-draft-conflict", ex.Message, jsonOutput, redactOutput);
            }
            catch (Exception ex)
            {
                _logger.Error("AppViewModel", "cli-routine-create-failed", nameof(CreateRoutineFromCli), ex);
                return BuildCliRoutineMutationError(3, "routine-create-failed", $"Failed to create routine from {CliOutputFormatter.FormatPath(fullPath!, redactOutput)}.", jsonOutput, redactOutput);
            }
        }

        public async Task<CliExecutionResult> CreateRoutineFromCliAsync(string path, bool allowAnyPath, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ShutdownToken);
            (bool Loaded, string? FullPath, AudioRoutine? Draft, CliExecutionResult Error) = await Task.Run(() =>
            {
                bool success = TryLoadRoutineDraftForCli(path, allowAnyPath, out string? fullPath, out AudioRoutine? draft, out CliExecutionResult errorResult, jsonOutput, redactOutput);
                return (success, fullPath, draft, errorResult);
            }, linked.Token);
            if (!Loaded)
            {
                return Error;
            }

            return await ExecuteRoutineSettingsMutationFromCliAsync(
                settings => RoutineMutationCoordinator.Create(settings, Draft!),
                mutation => new CliExecutionResult(0, CliOutputFormatter.FormatRoutineMutationResult(mutation.Routine!, mutation.ErrorCode, "Created", jsonOutput, redactOutput)),
                () => BuildCliRoutineMutationError(3, "routine-create-failed", $"Failed to create routine from {CliOutputFormatter.FormatPath(FullPath!, redactOutput)}.", jsonOutput, redactOutput),
                "cli-routine-create-failed",
                nameof(CreateRoutineFromCliAsync),
                jsonOutput, redactOutput, linked.Token);
        }

        public CliExecutionResult UpdateRoutineFromCli(string selector, string path, bool allowAnyPath, bool jsonOutput, bool redactOutput = false)
        {
            if (!TryLoadRoutineDraftForCli(path, allowAnyPath, out string? fullPath, out AudioRoutine? draft, out CliExecutionResult errorResult, jsonOutput, redactOutput))
            {
                return errorResult;
            }

            Settings settings = (CurrentSettings ?? _settings.LoadSettings()).Clone();
            RoutineMutationCoordinator.RoutineMutationResult mutation = RoutineMutationCoordinator.Update(settings, selector, draft!);
            if (!mutation.Success)
            {
                return BuildCliRoutineMutationError(mutation.ExitCode, mutation.ErrorCode, mutation.Message, jsonOutput, redactOutput);
            }

            try
            {
                PersistCliSettingsMutation(settings);
                return new CliExecutionResult(0, CliOutputFormatter.FormatRoutineMutationResult(mutation.Routine!, mutation.ErrorCode, "Updated", jsonOutput, redactOutput));
            }
            catch (InvalidDataException ex)
            {
                return BuildCliRoutineMutationError(3, "settings-invalid-data", ex.Message, jsonOutput, redactOutput);
            }
            catch (CliDraftConflictException ex)
            {
                return BuildCliRoutineMutationError(5, "gui-draft-conflict", ex.Message, jsonOutput, redactOutput);
            }
            catch (Exception ex)
            {
                _logger.Error("AppViewModel", "cli-routine-update-failed", nameof(UpdateRoutineFromCli), ex);
                return BuildCliRoutineMutationError(3, "routine-update-failed", $"Failed to update routine from {CliOutputFormatter.FormatPath(fullPath!, redactOutput)}.", jsonOutput, redactOutput);
            }
        }

        public async Task<CliExecutionResult> UpdateRoutineFromCliAsync(string selector, string path, bool allowAnyPath, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ShutdownToken);
            (bool Loaded, string? FullPath, AudioRoutine? Draft, CliExecutionResult Error) = await Task.Run(() =>
            {
                bool success = TryLoadRoutineDraftForCli(path, allowAnyPath, out string? fullPath, out AudioRoutine? draft, out CliExecutionResult errorResult, jsonOutput, redactOutput);
                return (success, fullPath, draft, errorResult);
            }, linked.Token);
            if (!Loaded)
            {
                return Error;
            }

            return await ExecuteRoutineSettingsMutationFromCliAsync(
                settings => RoutineMutationCoordinator.Update(settings, selector, Draft!),
                mutation => new CliExecutionResult(0, CliOutputFormatter.FormatRoutineMutationResult(mutation.Routine!, mutation.ErrorCode, "Updated", jsonOutput, redactOutput)),
                () => BuildCliRoutineMutationError(3, "routine-update-failed", $"Failed to update routine from {CliOutputFormatter.FormatPath(FullPath!, redactOutput)}.", jsonOutput, redactOutput),
                "cli-routine-update-failed",
                nameof(UpdateRoutineFromCliAsync),
                jsonOutput, redactOutput, linked.Token);
        }

        public CliExecutionResult DeleteRoutineFromCli(string selector, bool jsonOutput, bool redactOutput = false)
        {
            Settings settings = (CurrentSettings ?? _settings.LoadSettings()).Clone();
            RoutineMutationCoordinator.RoutineMutationResult mutation = RoutineMutationCoordinator.Delete(settings, selector);
            if (!mutation.Success)
            {
                return BuildCliRoutineMutationError(mutation.ExitCode, mutation.ErrorCode, mutation.Message, jsonOutput, redactOutput);
            }

            try
            {
                PersistCliSettingsMutation(settings);
                return new CliExecutionResult(0, CliOutputFormatter.FormatRoutineMutationResult(mutation.Routine!, mutation.ErrorCode, "Deleted", jsonOutput, redactOutput));
            }
            catch (InvalidDataException ex)
            {
                return BuildCliRoutineMutationError(3, "settings-invalid-data", ex.Message, jsonOutput, redactOutput);
            }
            catch (CliDraftConflictException ex)
            {
                return BuildCliRoutineMutationError(5, "gui-draft-conflict", ex.Message, jsonOutput, redactOutput);
            }
            catch (Exception ex)
            {
                _logger.Error("AppViewModel", "cli-routine-delete-failed", nameof(DeleteRoutineFromCli), ex);
                return BuildCliRoutineMutationError(3, "routine-delete-failed", "Failed to delete routine.", jsonOutput, redactOutput);
            }
        }

        public Task<CliExecutionResult> DeleteRoutineFromCliAsync(string selector, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default)
        {
            return ExecuteRoutineSettingsMutationFromCliAsync(
                settings => RoutineMutationCoordinator.Delete(settings, selector),
                mutation => new CliExecutionResult(0, CliOutputFormatter.FormatRoutineMutationResult(mutation.Routine!, mutation.ErrorCode, "Deleted", jsonOutput, redactOutput)),
                () => BuildCliRoutineMutationError(3, "routine-delete-failed", "Failed to delete routine.", jsonOutput, redactOutput),
                "cli-routine-delete-failed",
                nameof(DeleteRoutineFromCliAsync),
                jsonOutput, redactOutput, cancellationToken);
        }

        public CliExecutionResult ImportRoutinesFromCli(string path, bool replaceImport, bool allowAnyPath, bool jsonOutput, bool redactOutput = false)
        {
            if (!TryLoadRoutineCollectionForCli(path, allowAnyPath, out string? fullPath, out List<AudioRoutine>? routines, out CliExecutionResult errorResult, jsonOutput, redactOutput))
            {
                return errorResult;
            }

            Settings settings = (CurrentSettings ?? _settings.LoadSettings()).Clone();
            RoutineMutationCoordinator.RoutineMutationResult mutation = RoutineMutationCoordinator.Import(settings, routines!, replaceImport);
            if (!mutation.Success)
            {
                return BuildCliRoutineMutationError(mutation.ExitCode, mutation.ErrorCode, mutation.Message, jsonOutput, redactOutput);
            }

            try
            {
                PersistCliSettingsMutation(settings);
                return new CliExecutionResult(0, CliOutputFormatter.FormatRoutineImportResult(mutation.ImportedCount, replaceImport, jsonOutput));
            }
            catch (InvalidDataException ex)
            {
                return BuildCliRoutineMutationError(3, "settings-invalid-data", ex.Message, jsonOutput, redactOutput);
            }
            catch (CliDraftConflictException ex)
            {
                return BuildCliRoutineMutationError(5, "gui-draft-conflict", ex.Message, jsonOutput, redactOutput);
            }
            catch (Exception ex)
            {
                _logger.Error("AppViewModel", "cli-routine-import-failed", nameof(ImportRoutinesFromCli), ex);
                return BuildCliRoutineMutationError(3, "routine-import-failed", $"Failed to import routines from {CliOutputFormatter.FormatPath(fullPath!, redactOutput)}.", jsonOutput, redactOutput);
            }
        }

        public async Task<CliExecutionResult> ImportRoutinesFromCliAsync(string path, bool replaceImport, bool allowAnyPath, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ShutdownToken);
            (bool Loaded, string? FullPath, List<AudioRoutine>? Routines, CliExecutionResult Error) loaded = await Task.Run(() =>
            {
                bool success = TryLoadRoutineCollectionForCli(path, allowAnyPath, out string? fullPath, out List<AudioRoutine>? routines, out CliExecutionResult errorResult, jsonOutput, redactOutput);
                return (success, fullPath, routines, errorResult);
            }, linked.Token);
            if (!loaded.Loaded)
            {
                return loaded.Error;
            }

            return await ExecuteRoutineSettingsMutationFromCliAsync(
                settings => RoutineMutationCoordinator.Import(settings, loaded.Routines!, replaceImport),
                mutation => new CliExecutionResult(0, CliOutputFormatter.FormatRoutineImportResult(mutation.ImportedCount, replaceImport, jsonOutput)),
                () => BuildCliRoutineMutationError(3, "routine-import-failed", $"Failed to import routines from {CliOutputFormatter.FormatPath(loaded.FullPath!, redactOutput)}.", jsonOutput, redactOutput),
                "cli-routine-import-failed",
                nameof(ImportRoutinesFromCliAsync),
                jsonOutput, redactOutput, linked.Token);
        }

        private static CliExecutionResult BuildCliRoutineMutationError(int exitCode, string errorCode, string message, bool jsonOutput, bool redactOutput)
        {
            if (redactOutput) message = CliOutputFormatter.RedactRoutineMutationMessage(message);
            return jsonOutput
                ? new CliExecutionResult(exitCode, CliCommandExecutor.BuildJsonErrorPayload(exitCode, errorCode, message))
                : new CliExecutionResult(exitCode, $"[diag-code:{errorCode}] {message}");
        }

        private bool TryLoadRoutineDraftForCli(string path, bool allowAnyPath, out string? fullPath, out AudioRoutine? draft, out CliExecutionResult errorResult, bool jsonOutput, bool redactOutput)
        {
            if (!CliRoutineTransferHelper.TryLoadRoutineDraft(
                path,
                _settings.GetSettingsPath(),
                allowAnyPath,
                out fullPath,
                out draft,
                out string? errorCode,
                out string? errorMessage))
            {
                string resolvedCode = errorCode ?? "routine-import-invalid";
                int exitCode = resolvedCode == "routine-import-file-unavailable" ? 3 : 5;
                errorResult = BuildCliRoutineMutationError(exitCode, resolvedCode, errorMessage ?? "Failed to load routine.", jsonOutput, redactOutput);
                return false;
            }

            errorResult = default;
            return true;
        }

        private bool TryLoadRoutineCollectionForCli(string path, bool allowAnyPath, out string? fullPath, out List<AudioRoutine>? routines, out CliExecutionResult errorResult, bool jsonOutput, bool redactOutput)
        {
            if (!CliRoutineTransferHelper.TryLoadRoutineCollection(
                path,
                _settings.GetSettingsPath(),
                allowAnyPath,
                out fullPath,
                out routines,
                out string? errorCode,
                out string? errorMessage))
            {
                string resolvedCode = errorCode ?? "routine-import-invalid";
                int exitCode = resolvedCode == "routine-import-file-unavailable" ? 3 : 5;
                errorResult = BuildCliRoutineMutationError(exitCode, resolvedCode, errorMessage ?? "Failed to load routines.", jsonOutput, redactOutput);
                return false;
            }

            errorResult = default;
            return true;
        }

        private void PersistCliSettingsMutation(Settings settings)
        {
            ValidateCliDraftConflicts(CurrentSettings ?? _settings.LoadSettings(), settings);
            _settings.SaveSettings(settings);
            PublishCliPersistedSettings(settings);
        }

        private async Task<CliExecutionResult> ExecuteRoutineSettingsMutationFromCliAsync(
            Func<Settings, RoutineMutationCoordinator.RoutineMutationResult> mutation,
            Func<RoutineMutationCoordinator.RoutineMutationResult, CliExecutionResult> buildSuccess,
            Func<CliExecutionResult> buildPersistenceFailure,
            string failureEvent,
            string methodName,
            bool jsonOutput,
            bool redactOutput, CancellationToken cancellationToken = default)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ShutdownToken);
            try
            {
                CliSettingsMutationOutcome<CliExecutionResult> outcome = await AppCliSettingsMutationCoordinator.ExecuteAsync(
                    GetCachedSettingsSnapshot,
                    () => Task.Run(_settings.LoadSettings),
                    settings =>
                    {
                        RoutineMutationCoordinator.RoutineMutationResult result = mutation(settings);
                        CliExecutionResult cliResult = result.Success
                            ? buildSuccess(result)
                            : BuildCliRoutineMutationError(result.ExitCode, result.ErrorCode, result.Message, jsonOutput, redactOutput);
                        return new CliSettingsMutationDecision<CliExecutionResult>(cliResult, Persist: result.Success);
                    },
                    settings => Task.Run(() => _settings.SaveSettings(settings), linked.Token),
                    PublishCliPersistedSettings,
                    _settingsWriteSemaphore,
                    ValidateCliDraftConflicts, linked.Token);

                return outcome.Result;
            }
            catch (OperationCanceledException) when (linked.Token.IsCancellationRequested)
            {
                throw;
            }
            catch (InvalidDataException ex)
            {
                return BuildCliRoutineMutationError(3, "settings-invalid-data", ex.Message, jsonOutput, redactOutput);
            }
            catch (CliDraftConflictException ex)
            {
                return BuildCliRoutineMutationError(5, "gui-draft-conflict", ex.Message, jsonOutput, redactOutput);
            }
            catch (Exception ex)
            {
                _logger.Error("AppViewModel", failureEvent, methodName, ex);
                return buildPersistenceFailure();
            }
        }

        public (bool Success, string Output) ExportRoutinesFromCli(string path, bool allowAnyPath, bool jsonOutput, bool redactOutput = false)
        {
            try
            {
                Settings settings = (CurrentSettings ?? _settings.LoadSettings()).Clone();
                if (!CliPathPolicy.TryResolveConfigPath(path, _settings.GetSettingsPath(), allowAnyPath, out string fullPath, out string? pathError))
                {
                    return (false, CliOutputFormatter.FormatCommandError(3, "routine-export-path-blocked", pathError ?? "Export path is not allowed.", jsonOutput));
                }

                if (!string.Equals(Path.GetExtension(fullPath), ".json", StringComparison.OrdinalIgnoreCase))
                {
                    const string extensionError = "Routine export file must use the .json extension.";
                    return (false, CliOutputFormatter.FormatCommandError(3, "routine-export-failed", extensionError, jsonOutput));
                }

                if (SettingsTransferService.IsSameActiveSettingsPath(fullPath, _settings.GetSettingsPath()))
                {
                    const string liveSettingsError = "Routine export cannot overwrite the active settings.json file.";
                    return (false, CliOutputFormatter.FormatCommandError(3, "routine-export-path-blocked", liveSettingsError, jsonOutput));
                }

                string? directory = Path.GetDirectoryName(fullPath);
                if (!string.IsNullOrWhiteSpace(directory))
                {
                    Directory.CreateDirectory(directory);
                }

                List<AudioRoutine> routines = settings.Routines.Items;

                string payload = JsonSerializer.Serialize(new
                {
                    SchemaVersion = Settings.CurrentSchemaVersion,
                    Routines = routines,
                }, SettingsJson.Options);

                SettingsTransferService.EnsureTransferTextSizeAllowed(payload);
                AtomicFileWriter.WriteAllText(fullPath, payload);
                return (true, CliOutputFormatter.FormatRoutineExportResult(fullPath, routines.Count, jsonOutput, redactOutput));
            }
            catch (Exception ex)
            {
                _logger.Error("AppViewModel", "cli-routine-export-failed", nameof(ExportRoutinesFromCli), ex);
                string message = ex is InvalidDataException ? ex.Message : "Failed to export routines.";
                return (false, CliOutputFormatter.FormatCommandError(3, "routine-export-failed", message, jsonOutput));
            }
        }

        public async Task<(bool Success, string Output)> ExportRoutinesFromCliAsync(string path, bool allowAnyPath, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default)
        {
            using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ShutdownToken);
            try
            {
                Settings settings = (GetCachedSettingsSnapshot() ?? await Task.Run(_settings.LoadSettings)).Clone();
                if (!CliPathPolicy.TryResolveConfigPath(path, _settings.GetSettingsPath(), allowAnyPath, out string fullPath, out string? pathError))
                {
                    return (false, CliOutputFormatter.FormatCommandError(3, "routine-export-path-blocked", pathError ?? "Export path is not allowed.", jsonOutput));
                }

                if (!string.Equals(Path.GetExtension(fullPath), ".json", StringComparison.OrdinalIgnoreCase))
                {
                    const string extensionError = "Routine export file must use the .json extension.";
                    return (false, CliOutputFormatter.FormatCommandError(3, "routine-export-failed", extensionError, jsonOutput));
                }

                if (SettingsTransferService.IsSameActiveSettingsPath(fullPath, _settings.GetSettingsPath()))
                {
                    const string liveSettingsError = "Routine export cannot overwrite the active settings.json file.";
                    return (false, CliOutputFormatter.FormatCommandError(3, "routine-export-path-blocked", liveSettingsError, jsonOutput));
                }

                List<AudioRoutine> routines = settings.Routines.Items;
                string payload = JsonSerializer.Serialize(new
                {
                    SchemaVersion = Settings.CurrentSchemaVersion,
                    Routines = routines,
                }, SettingsJson.Options);

                SettingsTransferService.EnsureTransferTextSizeAllowed(payload);
                await Task.Run(() => AtomicFileWriter.WriteAllText(fullPath, payload), linked.Token);
                return (true, CliOutputFormatter.FormatRoutineExportResult(fullPath, routines.Count, jsonOutput, redactOutput));
            }
            catch (OperationCanceledException) when (linked.Token.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.Error("AppViewModel", "cli-routine-export-failed", nameof(ExportRoutinesFromCliAsync), ex);
                string message = ex is InvalidDataException ? ex.Message : "Failed to export routines.";
                return (false, CliOutputFormatter.FormatCommandError(3, "routine-export-failed", message, jsonOutput));
            }
        }
    }
}
