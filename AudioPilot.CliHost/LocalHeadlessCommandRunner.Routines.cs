using AudioPilot.Cli;
using AudioPilot.Coordinators;
using AudioPilot.Helpers;
using AudioPilot.Models;
using AudioPilot.Services.Routines;

namespace AudioPilot.CliHost
{
    internal sealed partial class LocalHeadlessCommandRunner
    {
        public IReadOnlyList<AudioRoutine> GetRoutinesSnapshot()
        {
            Settings settings = LoadSettings();
            return SettingsCommitValidator.CloneRoutines(settings.Routines?.Items ?? []);
        }

        public Task<CliExecutionResult> RunRoutineAsync(string routineSelector, bool jsonOutput, bool redactOutput)
        {
            Settings settings = LoadSettings();
            List<AudioRoutine> routines = SettingsCommitValidator.CloneRoutines(settings.Routines?.Items ?? []);
            var coordinator = new CliRoutineCommandCoordinator(
                _routineProcessSnapshotProvider,
                async (routine, processId) =>
                {
                    AudioService.KeepMuteStateWhenSwitching = settings.DeviceSwitching.KeepMuteStateWhenSwitching;
                    bool muteInput = TryGetDefaultCaptureMute() ?? false;
                    bool muteOutput = TryGetDefaultPlaybackMute() ?? false;
                    RoutineExecutionResult result = await CreateRoutineExecutionService(settings).ExecuteAsync(
                        routine, new RoutineExecutionOptions(settings.DeviceSwitching.PreserveAudioLevels, muteInput, muteOutput,
                            Deafen: false, AllowDeferredRouting: false), processId, GetLifetimeToken());
                    _executionHistory.Record(ExecutionHistoryEntry.RoutineRun(routine, "cli", result, $"cli-routine-run:{Guid.NewGuid():N}"));
                    return result;
                },
                _executionHistory.Record);
            return coordinator.RunAsync(routines, routineSelector, jsonOutput, redactOutput);
        }

        public Task<CliExecutionResult> CheckRoutineAsync(string routineSelector, bool jsonOutput, bool redactOutput)
        {
            Settings settings = LoadSettings(readOnly: true);
            return CliRoutineCheckCoordinator.CheckAsync(settings.Routines.Items, routineSelector,
                () => new(CreateRoutineReadOperations(settings), _routineProcessSnapshotProvider),
                jsonOutput, redactOutput, GetLifetimeToken());
        }

        private RoutineReadOperations CreateRoutineReadOperations(Settings settings)
        {
            RoutineReadOperations reads = RoutineReadOperations.Create(() => GetConfiguredAudioService(settings), _logger, _routineProcessSnapshotProvider) with
            {
                GetListenMonitorOutput = () => RoutineReadOperations.GetConfiguredListenMonitorOutput(settings),
            };
            if (_audioOverrides == null)
            {
                return reads;
            }

            // Do not combine a simulated inventory with live device, session or power readings.
            return reads with
            {
                Simulation = null,
                CreateStateReader = null,
                GetPowerSource = null,
                GetCommunicationsDefaultDevice = null,
                GetDeviceMuted = null,
                IsWebsitePlaying = null,
                GetActiveDevices = ReadInjectedRoutineInventory,
                GetDefaultDevice = ReadInjectedRoutineDefault,
            };
        }

        private IReadOnlyList<CycleDevice> ReadInjectedRoutineInventory(bool playback)
        {
            var get = playback ? _audioOverrides?.GetActiveOutputDeviceInfos : _audioOverrides?.GetActiveInputDeviceInfos;
            return get == null ? new AudioDeviceInventory([], isComplete: false) : get();
        }

        private CycleDevice? ReadInjectedRoutineDefault(bool playback)
        {
            var get = playback ? _audioOverrides?.GetCurrentOutputDeviceId : _audioOverrides?.GetCurrentInputDeviceId;
            string? id = get?.Invoke();
            if (string.IsNullOrWhiteSpace(id)) return null;
            return ReadInjectedRoutineInventory(playback).FirstOrDefault(device => string.Equals(device.Id, id, StringComparison.OrdinalIgnoreCase))
                ?? new CycleDevice { Id = id, Name = id };
        }

        public CliExecutionResult SetRoutineEnabled(string routineSelector, bool enabled, bool jsonOutput, bool redactOutput)
        {
            Settings previous = LoadSettings();
            Settings settings = previous.Clone();
            var (persist, routine, result) = CliRoutineTransferHelper.EvaluateSetEnabled(previous, settings, routineSelector, enabled, jsonOutput, redactOutput);
            if (!persist)
            {
                return result;
            }

            try
            {
                SettingsService.SaveSettings(settings);
                return result;
            }
            catch (InvalidDataException ex)
            {
                return CliRoutineTransferHelper.BuildMutationError(3, "settings-invalid-data", ex.Message, jsonOutput, redactOutput);
            }
            catch
            {
                return CliRoutineCommandCoordinator.BuildErrorResult(3, "routine-update-failed", $"Failed to update routine '{routine?.Name ?? routineSelector}'.", jsonOutput, routine, redactOutput: redactOutput);
            }
        }

        public CliExecutionResult CreateRoutine(string path, bool allowAnyPath, bool jsonOutput, bool redactOutput)
        {
            if (!CliRoutineTransferHelper.TryLoadRoutineDraftResult(path, SettingsService.GetSettingsPath(), allowAnyPath, jsonOutput, redactOutput, out string? fullPath, out AudioRoutine? draft, out CliExecutionResult errorResult))
            {
                return errorResult;
            }

            return ExecuteRoutineMutation(
                settings => RoutineMutationCoordinator.Create(settings, draft!),
                mutation => new CliExecutionResult(0, CliOutputFormatter.FormatRoutineMutationResult(mutation.Routine!, mutation.ErrorCode, "Created", jsonOutput, redactOutput)),
                () => CliRoutineTransferHelper.BuildMutationError(3, "routine-create-failed", $"Failed to create routine from {CliOutputFormatter.FormatPath(fullPath!, redactOutput)}.", jsonOutput, redactOutput),
                jsonOutput,
                redactOutput);
        }

        public CliExecutionResult UpdateRoutine(string routineSelector, string path, bool allowAnyPath, bool jsonOutput, bool redactOutput)
        {
            if (!CliRoutineTransferHelper.TryLoadRoutineDraftResult(path, SettingsService.GetSettingsPath(), allowAnyPath, jsonOutput, redactOutput, out string? fullPath, out AudioRoutine? draft, out CliExecutionResult errorResult))
            {
                return errorResult;
            }

            return ExecuteRoutineMutation(
                settings => RoutineMutationCoordinator.Update(settings, routineSelector, draft!),
                mutation => new CliExecutionResult(0, CliOutputFormatter.FormatRoutineMutationResult(mutation.Routine!, mutation.ErrorCode, "Updated", jsonOutput, redactOutput)),
                () => CliRoutineTransferHelper.BuildMutationError(3, "routine-update-failed", $"Failed to update routine from {CliOutputFormatter.FormatPath(fullPath!, redactOutput)}.", jsonOutput, redactOutput),
                jsonOutput,
                redactOutput);
        }

        public CliExecutionResult DeleteRoutine(string routineSelector, bool jsonOutput, bool redactOutput) =>
            ExecuteRoutineMutation(
                settings => RoutineMutationCoordinator.Delete(settings, routineSelector),
                mutation => new CliExecutionResult(0, CliOutputFormatter.FormatRoutineMutationResult(mutation.Routine!, mutation.ErrorCode, "Deleted", jsonOutput, redactOutput)),
                () => CliRoutineTransferHelper.BuildMutationError(3, "routine-delete-failed", "Failed to delete routine.", jsonOutput, redactOutput),
                jsonOutput,
                redactOutput);

        public CliExecutionResult ImportRoutines(string path, bool replaceImport, bool allowAnyPath, bool jsonOutput, bool redactOutput)
        {
            if (!CliRoutineTransferHelper.TryLoadRoutineCollectionResult(path, SettingsService.GetSettingsPath(), allowAnyPath, jsonOutput, redactOutput, out string? fullPath, out List<AudioRoutine>? routines, out CliExecutionResult errorResult))
            {
                return errorResult;
            }

            return ExecuteRoutineMutation(
                settings => RoutineMutationCoordinator.Import(settings, routines!, replaceImport),
                mutation => new CliExecutionResult(0, CliOutputFormatter.FormatRoutineImportResult(mutation.ImportedCount, replaceImport, jsonOutput)),
                () => CliRoutineTransferHelper.BuildMutationError(3, "routine-import-failed", $"Failed to import routines from {CliOutputFormatter.FormatPath(fullPath!, redactOutput)}.", jsonOutput, redactOutput),
                jsonOutput,
                redactOutput);
        }

        public (bool Success, string Output) ExportRoutines(string path, bool allowAnyPath, bool jsonOutput, bool redactOutput) =>
            CliRoutineTransferHelper.Export(
                SettingsCommitValidator.CloneRoutines(LoadSettings().Routines?.Items ?? []),
                path,
                SettingsService.GetSettingsPath(),
                allowAnyPath,
                jsonOutput,
                redactOutput,
                _logger,
                "LocalHeadlessCommandRunner",
                nameof(ExportRoutines));

        private CliExecutionResult ExecuteRoutineMutation(
            Func<Settings, RoutineMutationCoordinator.RoutineMutationResult> mutation,
            Func<RoutineMutationCoordinator.RoutineMutationResult, CliExecutionResult> buildSuccess,
            Func<CliExecutionResult> buildPersistenceFailure,
            bool jsonOutput,
            bool redactOutput)
        {
            Settings settings = LoadSettings().Clone();
            RoutineMutationCoordinator.RoutineMutationResult result = mutation(settings);
            if (!result.Success)
            {
                return CliRoutineTransferHelper.BuildMutationError(result.ExitCode, result.ErrorCode, result.Message, jsonOutput, redactOutput);
            }

            try
            {
                SettingsService.SaveSettings(settings);
                return buildSuccess(result);
            }
            catch (InvalidDataException ex)
            {
                return CliRoutineTransferHelper.BuildMutationError(3, "settings-invalid-data", ex.Message, jsonOutput, redactOutput);
            }
            catch
            {
                return buildPersistenceFailure();
            }
        }

        private RoutineExecutionService CreateRoutineExecutionService(Settings settings)
        {
            RoutineExecutionOperations native = RoutineExecutionOperations.Create(AudioService, () => BluetoothReconnectCoordinator,
                BluetoothReconnectOptions.FromSettings(settings), _logger, processSnapshots: _routineProcessSnapshotProvider,
                getMonitorOutput: () => (settings.Hotkeys.Listen.MonitorOutputDeviceId, settings.Hotkeys.Listen.MonitorOutputDeviceName, settings.Hotkeys.Listen.MonitorOutputDeviceStableId));
            if (_audioOverrides != null)
            {
                bool injectedDevices = _audioOverrides.GetActiveOutputDeviceInfos != null || _audioOverrides.GetActiveInputDeviceInfos != null;
                native = native with
                {
                    CreateStateReader = null,
                    GetPowerSource = null,
                    GetCommunicationsDefaultDevice = null,
                    GetDeviceMuted = null,
                    IsWebsitePlaying = null,
                    GetDefaultDevice = ReadInjectedRoutineDefault,
                    GetActiveDevices = injectedDevices ? ReadInjectedRoutineInventory : native.GetActiveDevices,
                    FindActiveDevice = injectedDevices
                        ? (playback, target) => PersistedAudioDeviceResolver.TryResolveMatch(target, ReadInjectedRoutineInventory(playback))
                        : native.FindActiveDevice,
                };
            }
            RoutineExecutionOperations operations = native with
            {
                OwnsRoleRestoration = _audioOverrides == null && native.OwnsRoleRestoration,
                OwnsVolumeRestoration = _audioOverrides == null && native.OwnsVolumeRestoration,
                WaitForReconnectAsync = async (playback, target, result, opId, cancellationToken) =>
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await WaitForReconnectReadinessAsync(() => native.FindActiveDevice(playback, target) != null, result, opId, cancellationToken);
                    cancellationToken.ThrowIfCancellationRequested();
                },
                SwitchRolesAsync = request =>
                {
                    if (request.Playback && _audioOverrides?.SwitchAudioDeviceAsync is { } outputSwitch)
                    {
                        (bool success, string? name) = outputSwitch(request.Target.Id, request.Options.MuteInput, request.Options.MuteOutput,
                            request.Options.Deafen, request.Options.PreserveAudioLevels, request.OperationId);
                        return ValueTask.FromResult(new RoutineRoleSwitchResult(success, name));
                    }
                    if (!request.Playback && _audioOverrides?.SwitchInputDeviceToAsync is { } inputSwitch)
                    {
                        (bool success, string? name) = inputSwitch(request.Target.Id, request.Target.Name, request.OperationId);
                        return ValueTask.FromResult(new RoutineRoleSwitchResult(success, name));
                    }
                    return native.SwitchRolesAsync(request);
                },
                SwitchApplicationAsync = request =>
                {
                    var handler = request.Playback ? _audioOverrides?.SwitchApplicationOutputDeviceDetailedAsync : _audioOverrides?.SwitchApplicationInputDeviceDetailedAsync;
                    return handler != null ? ValueTask.FromResult(handler(request.ProcessId, request.Target.Id, request.Target.Name, request.OperationId))
                        : native.SwitchApplicationAsync(request);
                },
                ApplyVolume = request => _audioOverrides == null
                    ? native.ApplyVolume(request)
                    : new(TrySetEndpointVolume(request.Playback, request.DeviceId, (float)request.Percent, out _, out _)),
            };
            return new RoutineExecutionService(operations, _logger);
        }
    }
}
