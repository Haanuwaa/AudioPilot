using System.IO;
using System.Text.Json;
using AudioPilot.Coordinators;
using AudioPilot.Localization;
using AudioPilot.Models;
using Microsoft.Win32;

namespace AudioPilot.ViewModels
{
    public partial class AppViewModel
    {
        internal readonly record struct SettingsExportDialogOptions(string InitialDirectory, string FileName);
        internal readonly record struct SettingsImportDialogOptions(string InitialDirectory);
        internal static Func<SettingsExportDialogOptions, (bool Accepted, string FileName)>? ExportSettingsDialogForTests { get; set; }
        internal static Func<SettingsImportDialogOptions, (bool Accepted, string FileName)>? ImportSettingsDialogForTests { get; set; }
        internal Func<SettingsExportDialogOptions, (bool Accepted, string FileName)>? ExportSettingsDialogOverrideForTests { get; set; }

        internal static void ResetSettingsTransferDialogsForTests()
        {
            ExportSettingsDialogForTests = null;
            ImportSettingsDialogForTests = null;
        }

        private async Task ExportSettingsAsync()
        {
            if (IsExportingSettings || IsResettingPerAppAudio || IsResettingSettings || _isApplyingSettings || _isSaving || IsSavingRoutines || _isCleaningUp || IsRuntimeShutdownRequested)
            {
                return;
            }

            IsExportingSettings = true;
            CancellationToken token = GetDialogShutdownToken();
            string selectedFileName = string.Empty;
            try
            {
                Func<SettingsExportDialogOptions, (bool Accepted, string FileName)>? exportDialogOverride =
                    ExportSettingsDialogOverrideForTests ?? ExportSettingsDialogForTests;
                if (HasPendingLocalEditsForRefresh())
                {
                    var request = new AppDialogRequest(
                        Localization["Dialog_ExportUnsavedEditsMessage"],
                        DialogText.Captions.ExportSettings,
                        AppDialogKind.Warning,
                        [
                            new AppDialogAction(Localization["Dialog_ExportAnyway"], AppDialogResult.Confirmed, AppDialogActionStyle.Primary)
                            {
                                LabelText = new("Dialog_ExportAnyway"),
                            },
                            new AppDialogAction("_Cancel", AppDialogResult.Cancelled, AppDialogActionStyle.Secondary, isDefault: true, isCancel: true),
                        ])
                    {
                        MessagePresentation = language => language["Dialog_ExportUnsavedEditsMessage"],
                    };
                    if (await _dialogs.ShowAsync(request, token) != AppDialogResult.Confirmed || IsRuntimeShutdownRequested || _isCleaningUp)
                    {
                        return;
                    }
                }

                string initialDirectory = await Task.Run(() => AppSettingsTransferCoordinator.ResolveInitialDirectory(GetSettingsPath()), token);
                if (IsRuntimeShutdownRequested || token.IsCancellationRequested || _isCleaningUp) return;
                string fileName = AppSettingsTransferCoordinator.BuildDefaultExportFileName(DateTime.Now);

                (bool Accepted, string FileName) = exportDialogOverride != null
                    ? exportDialogOverride(new SettingsExportDialogOptions(initialDirectory, fileName))
                    : ShowExportSettingsDialog(initialDirectory, fileName);

                if (!Accepted || IsRuntimeShutdownRequested || token.IsCancellationRequested || _isCleaningUp)
                {
                    return;
                }

                selectedFileName = FileName;
                await AppSettingsTransferCoordinator.ExportAsync(_settings, CurrentSettings, selectedFileName);
                await _dialogs.ShowSuccessAsync(
                    DialogText.Messages.BuildSettingsExportedSuccessfully(selectedFileName),
                    DialogText.Captions.ExportSettings,
                    cancellationToken: token);
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (Exception ex)
            {
                _logger.Error("AppViewModel", "export-settings-failed", nameof(ExportSettingsAsync), ex);
                if (!IsRuntimeShutdownRequested && !_isCleaningUp)
                {
                    await _dialogs.ShowAsync(AppDialogRequest.Acknowledge(
                        SettingsFailure.ForDialog(ex, new("Message_FailedToExportSettingsTo0", selectedFileName), includeContext: true),
                        DialogText.Captions.ExportSettings, AppDialogKind.Error), token);
                }
            }
            finally
            {
                IsExportingSettings = false;
            }
        }

        private async Task ImportSettingsAsync()
        {
            if (IsExportingSettings || IsResettingPerAppAudio || IsResettingSettings || _isApplyingSettings || _isSaving || IsSavingRoutines || _isCleaningUp || IsRuntimeShutdownRequested) return;

            using var activeSave = BeginActiveSettingsSave();
            IsApplyingSettings = true;
            CancellationToken token = ShutdownToken;
            string fileName = string.Empty;

            try
            {
                var importDialogOverride = ImportSettingsDialogForTests;
                using var suppression = SuppressAutoSave();
                AppDebouncedBackgroundWorkCoordinator.CancelAndDetach(ref _autoSaveDebounceCts)?.Dispose();
                string initialDirectory = await Task.Run(() => AppSettingsTransferCoordinator.ResolveInitialDirectory(GetSettingsPath()), token);
                if (IsRuntimeShutdownRequested || token.IsCancellationRequested || _isCleaningUp) return;
                var (accepted, selectedFileName) = importDialogOverride != null
                    ? importDialogOverride(new SettingsImportDialogOptions(initialDirectory))
                    : ShowImportSettingsDialog(initialDirectory);
                if (!accepted || IsRuntimeShutdownRequested || token.IsCancellationRequested || _isCleaningUp) return;
                fileName = selectedFileName;
                Settings ReadBaseline() => _settings.SettingsFileExists()
                    ? _settings.LoadSettingsReadOnly()
                    : (GetCachedSettingsSnapshot() ?? _settings.LoadSettingsReadOnly()).Clone();
                var (previewBaseline, prepared) = await Task.Run(() => (ReadBaseline(),
                    AppSettingsTransferCoordinator.PrepareImport(
                        SettingsTransferService.ReadImportText(fileName, _settings.ReadTextFileWithSettingsLock), null, replaceImport: true)), token);
                var selection = new SettingsImportSelection();
                bool settingsChanged = false;
                while (!_isCleaningUp && !IsRuntimeShutdownRequested)
                {
                    var describeImport = await Task.Run(() => AppSettingsTransferCoordinator.DescribeImport(previewBaseline, prepared, out _, selection: selection), token);
                    token.ThrowIfCancellationRequested();
                    if (selection.Available.Count == 0)
                    {
                        // A no-op must not overwrite unrecognized local fields or discard unsaved edits.
                        await _dialogs.ShowAsync(AppDialogRequest.Acknowledge(new LocalizedText("Message_NoSavedSettingsWillChange"),
                            DialogText.Captions.ImportSettings, AppDialogKind.Information), token);
                        return;
                    }

                    bool hasUnsavedEdits = HasPendingLocalEditsForRefresh();
                    bool refreshedPreview = settingsChanged;
                    var confirmation = new LocalizedText("Import_SelectGroups", Path.GetFileName(fileName));
                    string PresentImport(LocalizationService language) => (hasUnsavedEdits ? language["Message_YouAlsoHaveUnsavedLocalEditsContinuing"] + "\n\n" : "")
                        + (refreshedPreview ? language["Import_SettingsChangedReviewAgain"] + "\n\n" : "")
                        + describeImport(language);
                    var request = AppDialogRequest.Confirm(
                        PresentImport(LocalizationService.English),
                        DialogText.Captions.ImportSettings,
                        AppDialogKind.Warning,
                        "_Import",
                        "_Cancel",
                        AppDialogActionStyle.Destructive) with
                    {
                        SummaryResource = confirmation,
                        MessagePresentation = PresentImport,
                        Choices = [.. selection.Available.Select(group => new AppDialogChoice(
                            new($"Import_Group_{group}"), selection.IsSelected(group), selected => selection.SetSelected(group, selected)))],
                    };
                    if (await _dialogs.ShowAsync(request, token) != AppDialogResult.Confirmed || IsRuntimeShutdownRequested) return;

                    if (!selection.Available.Any(selection.IsSelected)) return;
                    if (!hasUnsavedEdits && HasPendingLocalEditsForRefresh()) continue;
                    Settings approved;
                    try
                    {
                        approved = await Task.Run(() => selection.Prepare(previewBaseline, prepared), token);
                    }
                    catch (InvalidDataException ex) when (selection.Available.Any(group => !selection.IsSelected(group)))
                    {
                        // Give the user a chance to resolve dependencies without rereading the file.
                        await ShowImportFailureAsync(ex, fileName);
                        continue;
                    }
                    StartupRegistrationOutcome startupOutcome = StartupRegistrationOutcome.Applied;
                    Settings? changedBaseline = await AppSettingsTransferCoordinator.CommitPreparedImportAsync(
                        previewBaseline, approved, ReadBaseline, _settingsWriteSemaphore,
                        settings => startupOutcome = SaveSettingsWithStartupRegistration(settings, savedBaseline: previewBaseline),
                        settings =>
                        {
                            ApplyExternallyReloadedSettings(settings);
                            UpdateLastSettingsWriteTime();
                        }, token);
                    if (changedBaseline == null)
                    {
                        if (startupOutcome == StartupRegistrationOutcome.Applied)
                        {
                            await _dialogs.ShowSuccessAsync(
                                DialogText.Messages.BuildSettingsImportedSuccessfully(fileName), DialogText.Captions.ImportSettings,
                                cancellationToken: token);
                        }
                        else
                        {
                            await _dialogs.ShowWarningAsync(
                                $"{DialogText.Messages.BuildSettingsImportedSuccessfully(fileName)}\n\n{AudioPilot.Cli.CliConfigTransferOperation.IncompleteStartupDisableMessage}",
                                DialogText.Captions.ImportSettings,
                                cancellationToken: token);
                        }

                        return;
                    }
                    previewBaseline = changedBaseline;
                    settingsChanged = true;
                }
            }
            catch (OperationCanceledException) when (token.IsCancellationRequested) { }
            catch (JsonException ex)
            {
                _logger.Error("AppViewModel", "import-settings-json-invalid", nameof(ImportSettingsAsync), ex);
                await ShowImportFailureAsync(ex, fileName);
            }
            catch (InvalidDataException ex)
            {
                _logger.Error("AppViewModel", "import-settings-archive-invalid", nameof(ImportSettingsAsync), ex);
                await ShowImportFailureAsync(ex, fileName);
            }
            catch (NotSupportedException ex)
            {
                _logger.Error("AppViewModel", "import-settings-format-unsupported", nameof(ImportSettingsAsync), ex);
                await ShowImportFailureAsync(ex, fileName);
            }
            catch (Exception ex)
            {
                _logger.Error("AppViewModel", "import-settings-failed", nameof(ImportSettingsAsync), ex);
                await ShowImportFailureAsync(ex, fileName);
            }
            finally
            {
                IsApplyingSettings = false;
                if (!_isCleaningUp && !IsRuntimeShutdownRequested && IsPersistedAutoSaveEnabled() && HasPendingLocalEditsForRefresh())
                {
                    QueueAutoSave(nameof(ImportSettingsAsync));
                }
            }
        }

        private Task<AppDialogResult> ShowImportFailureAsync(Exception error, string fileName) =>
            _isCleaningUp || IsRuntimeShutdownRequested
                ? Task.FromResult(AppDialogResult.Cancelled)
                : _dialogs.ShowAsync(
                    AppDialogRequest.Acknowledge(SettingsFailure.ForDialog(error,
                        error is JsonException ? new("Validation_ImportJsonInvalid") : new("Message_FailedToImportSettingsFrom0", fileName)),
                        DialogText.Captions.ImportSettings, AppDialogKind.Error), ShutdownToken);

        private (bool Accepted, string FileName) ShowExportSettingsDialog(string initialDirectory, string fileName)
        {
            var dialog = new SaveFileDialog
            {
                Title = Localization["Dialog_ExportSettings"],
                Filter = Localization["Dialog_SettingsTransferFilter"],
                FilterIndex = 1,
                DefaultExt = ".zip",
                AddExtension = true,
                OverwritePrompt = true,
                CheckPathExists = true,
                InitialDirectory = initialDirectory,
                FileName = fileName,
            };

            var owner = Helpers.DialogWindowHelper.ResolveVisibleOwner();
            return ((owner != null ? dialog.ShowDialog(owner) : dialog.ShowDialog()) == true, dialog.FileName);
        }

        private (bool Accepted, string FileName) ShowImportSettingsDialog(string initialDirectory)
        {
            var dialog = new OpenFileDialog
            {
                Title = Localization["Dialog_ImportSettings"],
                Filter = Localization["Dialog_SettingsTransferFilter"],
                FilterIndex = 1,
                CheckFileExists = true,
                CheckPathExists = true,
                Multiselect = false,
                InitialDirectory = initialDirectory,
            };

            var owner = Helpers.DialogWindowHelper.ResolveVisibleOwner();
            return ((owner != null ? dialog.ShowDialog(owner) : dialog.ShowDialog()) == true, dialog.FileName);
        }
    }
}
