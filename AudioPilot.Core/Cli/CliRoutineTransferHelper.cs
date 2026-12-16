using System.Text.Json;
using AudioPilot.Logging;
using AudioPilot.Models;

namespace AudioPilot.Cli
{
    internal static class CliRoutineTransferHelper
    {
        internal static CliExecutionResult BuildMutationError(int exitCode, string errorCode, string message, bool jsonOutput, bool redactOutput)
        {
            if (redactOutput)
            {
                message = CliOutputFormatter.RedactRoutineMutationMessage(message);
            }

            return jsonOutput
                ? new CliExecutionResult(exitCode, CliCommandExecutor.BuildJsonErrorPayload(exitCode, errorCode, message))
                : new CliExecutionResult(exitCode, $"[diag-code:{errorCode}] {message}");
        }

        internal static (bool Persist, AudioRoutine? Routine, CliExecutionResult Result) EvaluateSetEnabled(
            Settings previous,
            Settings candidate,
            string selector,
            bool enabled,
            bool jsonOutput,
            bool redactOutput)
        {
            CliRoutineResolutionResult resolution = CliRoutineResolver.Resolve(candidate.Routines?.Items ?? [], selector);
            if (resolution.Status != CliRoutineResolutionStatus.Success || resolution.Routine == null)
            {
                return (false, null, CliRoutineCommandCoordinator.BuildErrorResult(5, resolution.ErrorCode, resolution.Message, jsonOutput, redactOutput: redactOutput));
            }

            AudioRoutine routine = resolution.Routine;
            bool updated = routine.Enabled != enabled;
            if (!updated)
            {
                return (false, routine, new CliExecutionResult(0, CliOutputFormatter.FormatRoutineStateChange(routine, enabled, updated: false, jsonOutput, redactOutput)));
            }

            routine.Enabled = enabled;
            if (enabled && !SettingsCommitValidator.TryValidateRoutineStateMutation(previous, candidate, out string? validationError))
            {
                return (false, routine, BuildMutationError(5, "routine-invalid", validationError!, jsonOutput, redactOutput));
            }

            return (true, routine, new CliExecutionResult(0, CliOutputFormatter.FormatRoutineStateChange(routine, enabled, updated: true, jsonOutput, redactOutput)));
        }

        internal static bool TryLoadRoutineDraftResult(
            string path,
            string settingsPath,
            bool allowAnyPath,
            bool jsonOutput,
            bool redactOutput,
            out string? fullPath,
            out AudioRoutine? draft,
            out CliExecutionResult errorResult)
        {
            if (!TryLoadRoutineDraft(path, settingsPath, allowAnyPath, out fullPath, out draft, out string? errorCode, out string? errorMessage))
            {
                string resolvedCode = errorCode ?? "routine-import-invalid";
                int exitCode = resolvedCode == "routine-import-file-unavailable" ? 3 : 5;
                errorResult = BuildMutationError(exitCode, resolvedCode, errorMessage ?? "Failed to load routine.", jsonOutput, redactOutput);
                return false;
            }

            errorResult = default;
            return true;
        }

        internal static bool TryLoadRoutineCollectionResult(
            string path,
            string settingsPath,
            bool allowAnyPath,
            bool jsonOutput,
            bool redactOutput,
            out string? fullPath,
            out List<AudioRoutine>? routines,
            out CliExecutionResult errorResult)
        {
            if (!TryLoadRoutineCollection(path, settingsPath, allowAnyPath, out fullPath, out routines, out string? errorCode, out string? errorMessage))
            {
                string resolvedCode = errorCode ?? "routine-import-invalid";
                int exitCode = resolvedCode == "routine-import-file-unavailable" ? 3 : 5;
                errorResult = BuildMutationError(exitCode, resolvedCode, errorMessage ?? "Failed to load routines.", jsonOutput, redactOutput);
                return false;
            }

            errorResult = default;
            return true;
        }

        internal static (bool Success, string Output) Export(
            IReadOnlyList<AudioRoutine> routines,
            string path,
            string settingsPath,
            bool allowAnyPath,
            bool jsonOutput,
            bool redactOutput,
            Logger logger,
            string logComponent,
            string memberName)
        {
            try
            {
                if (!TryPrepareExport(routines, path, settingsPath, allowAnyPath, jsonOutput, out string fullPath, out string payload, out string? errorOutput))
                {
                    return (false, errorOutput!);
                }

                WriteExportPayload(fullPath, payload);
                return (true, CliOutputFormatter.FormatRoutineExportResult(fullPath, routines.Count, jsonOutput, redactOutput));
            }
            catch (Exception ex)
            {
                logger.Error(logComponent, "cli-routine-export-failed", memberName, ex);
                string message = ex is InvalidDataException ? ex.Message : "Failed to export routines.";
                return (false, CliOutputFormatter.FormatCommandError(3, "routine-export-failed", message, jsonOutput));
            }
        }

        internal static async Task<(bool Success, string Output)> ExportAsync(
            Func<Task<IReadOnlyList<AudioRoutine>>> loadRoutinesAsync,
            string path,
            string settingsPath,
            bool allowAnyPath,
            bool jsonOutput,
            bool redactOutput,
            Logger logger,
            string logComponent,
            string memberName,
            CancellationToken cancellationToken)
        {
            try
            {
                cancellationToken.ThrowIfCancellationRequested();
                IReadOnlyList<AudioRoutine> routines = await loadRoutinesAsync().ConfigureAwait(false);
                if (!TryPrepareExport(routines, path, settingsPath, allowAnyPath, jsonOutput, out string fullPath, out string payload, out string? errorOutput))
                {
                    return (false, errorOutput!);
                }

                await Task.Run(() => WriteExportPayload(fullPath, payload), cancellationToken).ConfigureAwait(false);
                return (true, CliOutputFormatter.FormatRoutineExportResult(fullPath, routines.Count, jsonOutput, redactOutput));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception ex)
            {
                logger.Error(logComponent, "cli-routine-export-failed", memberName, ex);
                string message = ex is InvalidDataException ? ex.Message : "Failed to export routines.";
                return (false, CliOutputFormatter.FormatCommandError(3, "routine-export-failed", message, jsonOutput));
            }
        }

        private static bool TryPrepareExport(
            IReadOnlyList<AudioRoutine> routines,
            string path,
            string settingsPath,
            bool allowAnyPath,
            bool jsonOutput,
            out string fullPath,
            out string payload,
            out string? errorOutput)
        {
            payload = string.Empty;
            if (!CliPathPolicy.TryResolveConfigPath(path, settingsPath, allowAnyPath, out fullPath, out string? pathError))
            {
                errorOutput = CliOutputFormatter.FormatCommandError(3, "routine-export-path-blocked", pathError ?? "Export path is not allowed.", jsonOutput);
                return false;
            }

            if (!string.Equals(Path.GetExtension(fullPath), ".json", StringComparison.OrdinalIgnoreCase))
            {
                const string extensionError = "Routine export file must use the .json extension.";
                errorOutput = CliOutputFormatter.FormatCommandError(3, "routine-export-failed", extensionError, jsonOutput);
                return false;
            }

            if (SettingsTransferService.IsSameActiveSettingsPath(fullPath, settingsPath) || SettingsTransferService.IsProfileFile(fullPath))
            {
                const string liveSettingsError = "Routine export cannot overwrite settings.json or local AudioPilot state.";
                errorOutput = CliOutputFormatter.FormatCommandError(3, "routine-export-path-blocked", liveSettingsError, jsonOutput);
                return false;
            }

            payload = JsonSerializer.Serialize(new
            {
                SchemaVersion = Settings.CurrentSchemaVersion,
                Routines = routines,
            }, SettingsJson.Options);
            SettingsTransferService.EnsureTransferTextSizeAllowed(payload);
            errorOutput = null;
            return true;
        }

        private static void WriteExportPayload(string fullPath, string payload)
        {
            string? directory = Path.GetDirectoryName(fullPath);
            if (!string.IsNullOrWhiteSpace(directory))
            {
                Directory.CreateDirectory(directory);
            }

            AtomicFileWriter.WriteAllText(fullPath, payload);
        }

        internal static bool TryLoadRoutineDraft(
            string path,
            string settingsPath,
            bool allowAnyPath,
            out string? fullPath,
            out AudioRoutine? draft,
            out string? errorCode,
            out string? errorMessage)
        {
            draft = null;
            if (!TryResolveRoutinePath(path, settingsPath, allowAnyPath, out fullPath, out errorCode, out errorMessage))
            {
                return false;
            }

            try
            {
                string importJson = RoutineTransferService.ReadImportText(fullPath!);
                if (string.IsNullOrWhiteSpace(importJson))
                {
                    errorCode = "routine-import-invalid";
                    errorMessage = "Routine file is empty.";
                    return false;
                }

                draft = RoutineTransferService.ParseSingleRoutine(importJson);
                errorCode = null;
                errorMessage = null;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errorCode = "routine-import-file-unavailable";
                errorMessage = "The routine file could not be read.";
                return false;
            }
            catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or JsonException)
            {
                errorCode = "routine-import-invalid";
                errorMessage = ex.Message;
                return false;
            }
        }

        internal static bool TryLoadRoutineCollection(
            string path,
            string settingsPath,
            bool allowAnyPath,
            out string? fullPath,
            out List<AudioRoutine>? routines,
            out string? errorCode,
            out string? errorMessage)
        {
            routines = null;
            if (!TryResolveRoutinePath(path, settingsPath, allowAnyPath, out fullPath, out errorCode, out errorMessage))
            {
                return false;
            }

            try
            {
                string importJson = RoutineTransferService.ReadImportText(fullPath!);
                if (string.IsNullOrWhiteSpace(importJson))
                {
                    errorCode = "routine-import-invalid";
                    errorMessage = "Routine file is empty.";
                    return false;
                }

                routines = RoutineTransferService.ParseRoutineCollection(importJson);
                errorCode = null;
                errorMessage = null;
                return true;
            }
            catch (Exception ex) when (ex is IOException or UnauthorizedAccessException)
            {
                errorCode = "routine-import-file-unavailable";
                errorMessage = "The routine file could not be read.";
                return false;
            }
            catch (Exception ex) when (ex is InvalidDataException or NotSupportedException or JsonException)
            {
                errorCode = "routine-import-invalid";
                errorMessage = ex.Message;
                return false;
            }
        }

        internal static bool TryResolveRoutinePath(
            string path,
            string settingsPath,
            bool allowAnyPath,
            out string? fullPath,
            out string? errorCode,
            out string? errorMessage)
        {
            if (!CliPathPolicy.TryResolveConfigPath(path, settingsPath, allowAnyPath, out string resolvedPath, out string? pathError))
            {
                fullPath = null;
                errorCode = "routine-path-blocked";
                errorMessage = pathError ?? "Routine path is not allowed.";
                return false;
            }

            if (!File.Exists(resolvedPath))
            {
                fullPath = resolvedPath;
                errorCode = "routine-file-missing";
                errorMessage = $"Routine file not found: {resolvedPath}";
                return false;
            }

            fullPath = resolvedPath;
            errorCode = null;
            errorMessage = null;
            return true;
        }
    }
}
