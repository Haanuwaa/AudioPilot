using System.Text.Json;
using AudioPilot.Logging;
using AudioPilot.Models;

namespace AudioPilot.Cli;

/// <summary>Shared CLI config set/export/import formatting, validation, and error-mapping helpers.</summary>
internal static class CliConfigTransferOperation
{
    internal const string IncompleteStartupDisableMessage =
        "Startup was disabled in settings, but AudioPilot could not check or remove its scheduled task.";

    internal static bool IsForcedStartupConfigKey(string? key, Settings settings)
    {
        string trimmedKey = (key ?? string.Empty).Trim();
        return trimmedKey.Equals("run-at-startup", StringComparison.OrdinalIgnoreCase)
            || (settings.Startup.Enabled && trimmedKey.Equals("use-scheduled-startup", StringComparison.OrdinalIgnoreCase));
    }

    internal static bool TryApplyConfigSet(Settings previous, Settings candidate, string key, string value, out string? error)
    {
        if (!CliConfigManager.TrySet(candidate, key, value, out error))
        {
            return false;
        }

        if (!SettingsCommitValidator.TryValidateConfigMutation(previous, candidate, out string? validationError))
        {
            error = validationError;
            return false;
        }

        error = null;
        return true;
    }

    internal static (bool Success, string Output) Export(
        Settings settings,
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
            if (!CliPathPolicy.TryResolveConfigPath(path, settingsPath, allowAnyPath, out string fullPath, out string? pathError))
            {
                return (false, CliOutputFormatter.FormatCommandError(3, "config-export-path-blocked", pathError ?? "Export path is not allowed.", jsonOutput));
            }

            SettingsTransferService.EnsureNotActiveSettingsPath(fullPath, settingsPath);
            SettingsTransferService.ExportSettings(settings, fullPath);
            return FormatExportSuccess(fullPath, jsonOutput, redactOutput);
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidDataException)
        {
            logger.Error(logComponent, "cli-config-export-failed", memberName, ex);
            return (false, CliOutputFormatter.FormatCommandError(3, "config-export-failed", ex.Message, jsonOutput));
        }
        catch (Exception ex)
        {
            logger.Error(logComponent, "cli-config-export-failed", memberName, ex);
            return (false, CliOutputFormatter.FormatCommandError(3, "config-export-failed", "Failed to export config.", jsonOutput));
        }
    }

    internal static async Task<(bool Success, string Output)> ExportAsync(
        Func<Task<Settings>> loadSettingsAsync,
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
            Settings settings = (await loadSettingsAsync().ConfigureAwait(false)).Clone();
            if (!CliPathPolicy.TryResolveConfigPath(path, settingsPath, allowAnyPath, out string fullPath, out string? pathError))
            {
                return (false, CliOutputFormatter.FormatCommandError(3, "config-export-path-blocked", pathError ?? "Export path is not allowed.", jsonOutput));
            }

            SettingsTransferService.EnsureNotActiveSettingsPath(fullPath, settingsPath);
            await Task.Run(() => SettingsTransferService.ExportSettings(settings, fullPath), cancellationToken).ConfigureAwait(false);
            return FormatExportSuccess(fullPath, jsonOutput, redactOutput);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex) when (ex is NotSupportedException or InvalidDataException)
        {
            logger.Error(logComponent, "cli-config-export-failed", memberName, ex);
            return (false, CliOutputFormatter.FormatCommandError(3, "config-export-failed", ex.Message, jsonOutput));
        }
        catch (Exception ex)
        {
            logger.Error(logComponent, "cli-config-export-failed", memberName, ex);
            return (false, CliOutputFormatter.FormatCommandError(3, "config-export-failed", "Failed to export config.", jsonOutput));
        }
    }

    internal static bool TryResolveImportPath(
        string path,
        string settingsPath,
        bool allowAnyPath,
        bool jsonOutput,
        bool redactOutput,
        out string fullPath,
        out string? errorOutput)
    {
        if (!CliPathPolicy.TryResolveConfigPath(path, settingsPath, allowAnyPath, out fullPath, out string? pathError))
        {
            errorOutput = CliOutputFormatter.FormatCommandError(3, "config-import-path-blocked", pathError ?? "Import path is not allowed.", jsonOutput);
            return false;
        }

        if (!File.Exists(fullPath))
        {
            string displayPath = CliOutputFormatter.FormatPath(fullPath, redactOutput);
            errorOutput = CliOutputFormatter.FormatCommandError(new { Path = displayPath }, 3, "config-import-file-missing", $"Import file not found: {displayPath}", jsonOutput);
            return false;
        }

        errorOutput = null;
        return true;
    }

    internal static string FormatImportSuccessOutput(string fullPath, bool replaceImport, bool jsonOutput, bool redactOutput)
    {
        string mode = replaceImport ? "replace" : "merge";
        string displayPath = CliOutputFormatter.FormatPath(fullPath, redactOutput);
        return jsonOutput
            ? CliOutputFormatter.SerializeCliJson(new { Success = true, Mode = mode, DiagCode = "config-import-success", Path = displayPath })
            : !CliMessages.IsEnglish ? $"[diag-code:config-import-success] {CliMessages.Imported} ({mode}): {displayPath}"
            : $"[diag-code:config-import-success] Imported config from {displayPath} using {mode} mode.";
    }

    internal static void EnsureNonEmptyImportJson(string importJson)
    {
        if (string.IsNullOrWhiteSpace(importJson))
        {
            throw new InvalidDataException("Imported config file is empty.");
        }
    }

    internal static (bool Success, string Output) BuildImportFailure(string diagCode, string message, bool jsonOutput, bool redactOutput)
    {
        if (redactOutput)
        {
            message = CliOutputFormatter.RedactDiagnosticText(message, redactOutput: true);
        }

        return (false, CliOutputFormatter.FormatCommandError(3, diagCode, message, jsonOutput));
    }

    internal static (bool Success, string Output) MapImportException(
        Exception ex,
        Logger logger,
        string logComponent,
        string memberName,
        bool jsonOutput,
        bool redactOutput)
    {
        logger.Error(logComponent, "cli-config-import-failed", memberName, ex);
        return ex switch
        {
            InvalidDataException or NotSupportedException =>
                BuildImportFailure("config-import-invalid-data", ex.Message, jsonOutput, redactOutput),
            JsonException =>
                BuildImportFailure("config-import-invalid-json", "Imported config is not valid JSON.", jsonOutput, redactOutput),
            _ => (false, CliOutputFormatter.FormatCommandError(3, "config-import-failed", "Failed to import config.", jsonOutput)),
        };
    }

    private static (bool Success, string Output) FormatExportSuccess(string fullPath, bool jsonOutput, bool redactOutput)
    {
        string displayPath = CliOutputFormatter.FormatPath(fullPath, redactOutput);
        return jsonOutput
            ? (true, CliOutputFormatter.SerializeCliJson(new { Success = true, ExportPath = displayPath, DiagCode = "config-export-success" }))
            : !CliMessages.IsEnglish ? (true, $"[diag-code:config-export-success] {CliMessages.Exported}: {displayPath}")
            : (true, $"[diag-code:config-export-success] Exported config to {displayPath}.");
    }
}
