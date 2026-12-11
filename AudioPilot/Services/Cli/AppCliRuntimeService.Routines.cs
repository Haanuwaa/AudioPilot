using System.IO;
using AudioPilot.Cli;
using AudioPilot.Coordinators;
using AudioPilot.Models;
using AudioPilot.Services.Routines;

namespace AudioPilot.Services.Cli;

internal sealed partial class AppCliRuntimeService
{
    internal IReadOnlyList<AudioRoutine> GetRoutinesSnapshot()
    {
        Settings settings = CurrentSettings ?? _settings.LoadSettings();
        return SettingsCommitValidator.CloneRoutines(settings.Routines.Items);
    }

    internal async Task<CliExecutionResult> RunRoutineAsync(string selector, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ShutdownToken);
        Settings settings = CurrentSettings ?? _settings.LoadSettings();
        var coordinator = new CliRoutineCommandCoordinator(
            _routineRuntime.ProcessSnapshots,
            (routine, processId) => _callbacks.RoutinesAndDiagnostics.ExecuteRoutineForResolvedProcessAsync(routine, processId ?? 0, linked.Token),
            _callbacks.RoutinesAndDiagnostics.RecordExecutionHistory);
        return await coordinator.RunAsync(SettingsCommitValidator.CloneRoutines(settings.Routines.Items), selector, jsonOutput, redactOutput).ConfigureAwait(false);
    }

    internal async Task<CliExecutionResult> CheckRoutineAsync(string selector, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ShutdownToken);
        Settings settings = CurrentSettings ?? _settings.LoadSettingsReadOnly();
        return await CliRoutineCheckCoordinator.CheckAsync(
            SettingsCommitValidator.CloneRoutines(settings.Routines.Items),
            selector,
            () => new(RoutineReadOperations.Create(_audio, _logger, _routineRuntime.ProcessSnapshots) with
            {
                GetMuteBlockReason = _callbacks.RoutinesAndDiagnostics.GetRoutineMuteBlockReason,
                GetListenMonitorOutput = () => RoutineReadOperations.GetConfiguredListenMonitorOutput(settings),
            }, _routineRuntime.ProcessSnapshots),
            jsonOutput,
            redactOutput,
            linked.Token).ConfigureAwait(false);
    }

    internal CliExecutionResult SetRoutineEnabled(string selector, bool enabled, bool jsonOutput, bool redactOutput = false)
    {
        Settings previous = CurrentSettings ?? _settings.LoadSettings();
        Settings settings = previous.Clone();
        var (persist, routine, result) = CliRoutineTransferHelper.EvaluateSetEnabled(previous, settings, selector, enabled, jsonOutput, redactOutput);
        if (!persist)
        {
            return result;
        }

        try
        {
            _callbacks.Settings.ValidateDraftConflicts(previous, settings);
            _settings.SaveSettings(settings);
            _callbacks.Settings.PublishPersistedSettings(settings);
            return result;
        }
        catch (InvalidDataException ex)
        {
            return CliRoutineTransferHelper.BuildMutationError(3, "settings-invalid-data", ex.Message, jsonOutput, redactOutput);
        }
        catch (CliDraftConflictException ex)
        {
            return CliRoutineTransferHelper.BuildMutationError(5, "gui-draft-conflict", ex.Message, jsonOutput, redactOutput);
        }
        catch (Exception ex)
        {
            _logger.Error("AppViewModel", "cli-routine-set-failed", nameof(SetRoutineEnabled), ex);
            return CliRoutineCommandCoordinator.BuildErrorResult(3, "routine-update-failed", $"Failed to update routine '{routine?.Name ?? selector}'.", jsonOutput, routine, redactOutput: redactOutput);
        }
    }

    internal async Task<CliExecutionResult> SetRoutineEnabledAsync(string selector, bool enabled, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ShutdownToken);
        AudioRoutine? selectedRoutine = null;
        try
        {
            CliSettingsMutationOutcome<CliExecutionResult> outcome = await AppCliSettingsMutationCoordinator.ExecuteAsync(
                _callbacks.Settings.GetCachedSettings,
                () => Task.Run(_settings.LoadSettings, linked.Token),
                settings =>
                {
                    Settings previous = settings.Clone();
                    var (persist, routine, result) = CliRoutineTransferHelper.EvaluateSetEnabled(previous, settings, selector, enabled, jsonOutput, redactOutput);
                    selectedRoutine = routine;
                    return new CliSettingsMutationDecision<CliExecutionResult>(result, Persist: persist);
                },
                settings => Task.Run(() => _settings.SaveSettings(settings), linked.Token),
                _callbacks.Settings.PublishPersistedSettings,
                _settingsWriteSemaphore,
                _callbacks.Settings.ValidateDraftConflicts,
                linked.Token);

            return outcome.Result;
        }
        catch (OperationCanceledException) when (linked.Token.IsCancellationRequested)
        {
            throw;
        }
        catch (InvalidDataException ex)
        {
            return CliRoutineTransferHelper.BuildMutationError(3, "settings-invalid-data", ex.Message, jsonOutput, redactOutput);
        }
        catch (CliDraftConflictException ex)
        {
            return CliRoutineTransferHelper.BuildMutationError(5, "gui-draft-conflict", ex.Message, jsonOutput, redactOutput);
        }
        catch (Exception ex)
        {
            _logger.Error("AppViewModel", "cli-routine-set-failed", nameof(SetRoutineEnabledAsync), ex);
            return CliRoutineCommandCoordinator.BuildErrorResult(3, "routine-update-failed", $"Failed to update routine '{selectedRoutine?.Name ?? selector}'.", jsonOutput, selectedRoutine, redactOutput: redactOutput);
        }
    }

    internal CliExecutionResult CreateRoutine(string path, bool allowAnyPath, bool jsonOutput, bool redactOutput = false)
    {
        if (!CliRoutineTransferHelper.TryLoadRoutineDraftResult(path, _settings.GetSettingsPath(), allowAnyPath, jsonOutput, redactOutput, out string? fullPath, out AudioRoutine? draft, out CliExecutionResult errorResult))
        {
            return errorResult;
        }

        return ExecuteRoutineSettingsMutation(
            settings => RoutineMutationCoordinator.Create(settings, draft!),
            mutation => new CliExecutionResult(0, CliOutputFormatter.FormatRoutineMutationResult(mutation.Routine!, mutation.ErrorCode, "Created", jsonOutput, redactOutput)),
            () => CliRoutineTransferHelper.BuildMutationError(3, "routine-create-failed", $"Failed to create routine from {CliOutputFormatter.FormatPath(fullPath!, redactOutput)}.", jsonOutput, redactOutput),
            "cli-routine-create-failed",
            nameof(CreateRoutine),
            jsonOutput,
            redactOutput);
    }

    internal async Task<CliExecutionResult> CreateRoutineAsync(string path, bool allowAnyPath, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ShutdownToken);
        (bool loaded, string? fullPath, AudioRoutine? draft, CliExecutionResult error) = await Task.Run(() =>
        {
            bool success = CliRoutineTransferHelper.TryLoadRoutineDraftResult(path, _settings.GetSettingsPath(), allowAnyPath, jsonOutput, redactOutput, out string? resolvedPath, out AudioRoutine? parsedDraft, out CliExecutionResult errorResult);
            return (success, resolvedPath, parsedDraft, errorResult);
        }, linked.Token);
        if (!loaded)
        {
            return error;
        }

        return await ExecuteRoutineSettingsMutationAsync(
            settings => RoutineMutationCoordinator.Create(settings, draft!),
            mutation => new CliExecutionResult(0, CliOutputFormatter.FormatRoutineMutationResult(mutation.Routine!, mutation.ErrorCode, "Created", jsonOutput, redactOutput)),
            () => CliRoutineTransferHelper.BuildMutationError(3, "routine-create-failed", $"Failed to create routine from {CliOutputFormatter.FormatPath(fullPath!, redactOutput)}.", jsonOutput, redactOutput),
            "cli-routine-create-failed",
            nameof(CreateRoutineAsync),
            jsonOutput,
            redactOutput,
            linked.Token);
    }

    internal CliExecutionResult UpdateRoutine(string selector, string path, bool allowAnyPath, bool jsonOutput, bool redactOutput = false)
    {
        if (!CliRoutineTransferHelper.TryLoadRoutineDraftResult(path, _settings.GetSettingsPath(), allowAnyPath, jsonOutput, redactOutput, out string? fullPath, out AudioRoutine? draft, out CliExecutionResult errorResult))
        {
            return errorResult;
        }

        return ExecuteRoutineSettingsMutation(
            settings => RoutineMutationCoordinator.Update(settings, selector, draft!),
            mutation => new CliExecutionResult(0, CliOutputFormatter.FormatRoutineMutationResult(mutation.Routine!, mutation.ErrorCode, "Updated", jsonOutput, redactOutput)),
            () => CliRoutineTransferHelper.BuildMutationError(3, "routine-update-failed", $"Failed to update routine from {CliOutputFormatter.FormatPath(fullPath!, redactOutput)}.", jsonOutput, redactOutput),
            "cli-routine-update-failed",
            nameof(UpdateRoutine),
            jsonOutput,
            redactOutput);
    }

    internal async Task<CliExecutionResult> UpdateRoutineAsync(string selector, string path, bool allowAnyPath, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ShutdownToken);
        (bool loaded, string? fullPath, AudioRoutine? draft, CliExecutionResult error) = await Task.Run(() =>
        {
            bool success = CliRoutineTransferHelper.TryLoadRoutineDraftResult(path, _settings.GetSettingsPath(), allowAnyPath, jsonOutput, redactOutput, out string? resolvedPath, out AudioRoutine? parsedDraft, out CliExecutionResult errorResult);
            return (success, resolvedPath, parsedDraft, errorResult);
        }, linked.Token);
        if (!loaded)
        {
            return error;
        }

        return await ExecuteRoutineSettingsMutationAsync(
            settings => RoutineMutationCoordinator.Update(settings, selector, draft!),
            mutation => new CliExecutionResult(0, CliOutputFormatter.FormatRoutineMutationResult(mutation.Routine!, mutation.ErrorCode, "Updated", jsonOutput, redactOutput)),
            () => CliRoutineTransferHelper.BuildMutationError(3, "routine-update-failed", $"Failed to update routine from {CliOutputFormatter.FormatPath(fullPath!, redactOutput)}.", jsonOutput, redactOutput),
            "cli-routine-update-failed",
            nameof(UpdateRoutineAsync),
            jsonOutput,
            redactOutput,
            linked.Token);
    }

    internal CliExecutionResult DeleteRoutine(string selector, bool jsonOutput, bool redactOutput = false) =>
        ExecuteRoutineSettingsMutation(
            settings => RoutineMutationCoordinator.Delete(settings, selector),
            mutation => new CliExecutionResult(0, CliOutputFormatter.FormatRoutineMutationResult(mutation.Routine!, mutation.ErrorCode, "Deleted", jsonOutput, redactOutput)),
            () => CliRoutineTransferHelper.BuildMutationError(3, "routine-delete-failed", "Failed to delete routine.", jsonOutput, redactOutput),
            "cli-routine-delete-failed",
            nameof(DeleteRoutine),
            jsonOutput,
            redactOutput);

    internal Task<CliExecutionResult> DeleteRoutineAsync(string selector, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default) =>
        ExecuteRoutineSettingsMutationAsync(
            settings => RoutineMutationCoordinator.Delete(settings, selector),
            mutation => new CliExecutionResult(0, CliOutputFormatter.FormatRoutineMutationResult(mutation.Routine!, mutation.ErrorCode, "Deleted", jsonOutput, redactOutput)),
            () => CliRoutineTransferHelper.BuildMutationError(3, "routine-delete-failed", "Failed to delete routine.", jsonOutput, redactOutput),
            "cli-routine-delete-failed",
            nameof(DeleteRoutineAsync),
            jsonOutput,
            redactOutput,
            cancellationToken);

    internal CliExecutionResult ImportRoutines(string path, bool replaceImport, bool allowAnyPath, bool jsonOutput, bool redactOutput = false)
    {
        if (!CliRoutineTransferHelper.TryLoadRoutineCollectionResult(path, _settings.GetSettingsPath(), allowAnyPath, jsonOutput, redactOutput, out string? fullPath, out List<AudioRoutine>? routines, out CliExecutionResult errorResult))
        {
            return errorResult;
        }

        return ExecuteRoutineSettingsMutation(
            settings => RoutineMutationCoordinator.Import(settings, routines!, replaceImport),
            mutation => new CliExecutionResult(0, CliOutputFormatter.FormatRoutineImportResult(mutation.ImportedCount, replaceImport, jsonOutput)),
            () => CliRoutineTransferHelper.BuildMutationError(3, "routine-import-failed", $"Failed to import routines from {CliOutputFormatter.FormatPath(fullPath!, redactOutput)}.", jsonOutput, redactOutput),
            "cli-routine-import-failed",
            nameof(ImportRoutines),
            jsonOutput,
            redactOutput);
    }

    internal async Task<CliExecutionResult> ImportRoutinesAsync(string path, bool replaceImport, bool allowAnyPath, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ShutdownToken);
        (bool loaded, string? fullPath, List<AudioRoutine>? routines, CliExecutionResult error) = await Task.Run(() =>
        {
            bool success = CliRoutineTransferHelper.TryLoadRoutineCollectionResult(path, _settings.GetSettingsPath(), allowAnyPath, jsonOutput, redactOutput, out string? resolvedPath, out List<AudioRoutine>? parsedRoutines, out CliExecutionResult errorResult);
            return (success, resolvedPath, parsedRoutines, errorResult);
        }, linked.Token);
        if (!loaded)
        {
            return error;
        }

        return await ExecuteRoutineSettingsMutationAsync(
            settings => RoutineMutationCoordinator.Import(settings, routines!, replaceImport),
            mutation => new CliExecutionResult(0, CliOutputFormatter.FormatRoutineImportResult(mutation.ImportedCount, replaceImport, jsonOutput)),
            () => CliRoutineTransferHelper.BuildMutationError(3, "routine-import-failed", $"Failed to import routines from {CliOutputFormatter.FormatPath(fullPath!, redactOutput)}.", jsonOutput, redactOutput),
            "cli-routine-import-failed",
            nameof(ImportRoutinesAsync),
            jsonOutput,
            redactOutput,
            linked.Token);
    }

    internal (bool Success, string Output) ExportRoutines(string path, bool allowAnyPath, bool jsonOutput, bool redactOutput = false) =>
        CliRoutineTransferHelper.Export(
            (CurrentSettings ?? _settings.LoadSettings()).Clone().Routines.Items,
            path,
            _settings.GetSettingsPath(),
            allowAnyPath,
            jsonOutput,
            redactOutput,
            _logger,
            "AppViewModel",
            nameof(ExportRoutines));

    internal async Task<(bool Success, string Output)> ExportRoutinesAsync(string path, bool allowAnyPath, bool jsonOutput, bool redactOutput = false, CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ShutdownToken);
        return await CliRoutineTransferHelper.ExportAsync(
            async () => (_callbacks.Settings.GetCachedSettings() ?? await Task.Run(_settings.LoadSettings, linked.Token)).Clone().Routines.Items,
            path,
            _settings.GetSettingsPath(),
            allowAnyPath,
            jsonOutput,
            redactOutput,
            _logger,
            "AppViewModel",
            nameof(ExportRoutinesAsync),
            linked.Token).ConfigureAwait(false);
    }

    private CliExecutionResult ExecuteRoutineSettingsMutation(
        Func<Settings, RoutineMutationCoordinator.RoutineMutationResult> mutation,
        Func<RoutineMutationCoordinator.RoutineMutationResult, CliExecutionResult> buildSuccess,
        Func<CliExecutionResult> buildPersistenceFailure,
        string failureEvent,
        string methodName,
        bool jsonOutput,
        bool redactOutput)
    {
        Settings previous = CurrentSettings ?? _settings.LoadSettings();
        Settings settings = previous.Clone();
        RoutineMutationCoordinator.RoutineMutationResult result = mutation(settings);
        if (!result.Success)
        {
            return CliRoutineTransferHelper.BuildMutationError(result.ExitCode, result.ErrorCode, result.Message, jsonOutput, redactOutput);
        }

        try
        {
            _callbacks.Settings.ValidateDraftConflicts(previous, settings);
            _settings.SaveSettings(settings);
            _callbacks.Settings.PublishPersistedSettings(settings);
            return buildSuccess(result);
        }
        catch (InvalidDataException ex)
        {
            return CliRoutineTransferHelper.BuildMutationError(3, "settings-invalid-data", ex.Message, jsonOutput, redactOutput);
        }
        catch (CliDraftConflictException ex)
        {
            return CliRoutineTransferHelper.BuildMutationError(5, "gui-draft-conflict", ex.Message, jsonOutput, redactOutput);
        }
        catch (Exception ex)
        {
            _logger.Error("AppViewModel", failureEvent, methodName, ex);
            return buildPersistenceFailure();
        }
    }

    private async Task<CliExecutionResult> ExecuteRoutineSettingsMutationAsync(
        Func<Settings, RoutineMutationCoordinator.RoutineMutationResult> mutation,
        Func<RoutineMutationCoordinator.RoutineMutationResult, CliExecutionResult> buildSuccess,
        Func<CliExecutionResult> buildPersistenceFailure,
        string failureEvent,
        string methodName,
        bool jsonOutput,
        bool redactOutput,
        CancellationToken cancellationToken = default)
    {
        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken, ShutdownToken);
        try
        {
            CliSettingsMutationOutcome<CliExecutionResult> outcome = await AppCliSettingsMutationCoordinator.ExecuteAsync(
                _callbacks.Settings.GetCachedSettings,
                () => Task.Run(_settings.LoadSettings, linked.Token),
                settings =>
                {
                    RoutineMutationCoordinator.RoutineMutationResult result = mutation(settings);
                    CliExecutionResult cliResult = result.Success
                        ? buildSuccess(result)
                        : CliRoutineTransferHelper.BuildMutationError(result.ExitCode, result.ErrorCode, result.Message, jsonOutput, redactOutput);
                    return new CliSettingsMutationDecision<CliExecutionResult>(cliResult, Persist: result.Success);
                },
                settings => Task.Run(() => _settings.SaveSettings(settings), linked.Token),
                _callbacks.Settings.PublishPersistedSettings,
                _settingsWriteSemaphore,
                _callbacks.Settings.ValidateDraftConflicts,
                linked.Token);

            return outcome.Result;
        }
        catch (OperationCanceledException) when (linked.Token.IsCancellationRequested)
        {
            throw;
        }
        catch (InvalidDataException ex)
        {
            return CliRoutineTransferHelper.BuildMutationError(3, "settings-invalid-data", ex.Message, jsonOutput, redactOutput);
        }
        catch (CliDraftConflictException ex)
        {
            return CliRoutineTransferHelper.BuildMutationError(5, "gui-draft-conflict", ex.Message, jsonOutput, redactOutput);
        }
        catch (Exception ex)
        {
            _logger.Error("AppViewModel", failureEvent, methodName, ex);
            return buildPersistenceFailure();
        }
    }
}
