using System.IO;
using System.Text;
using System.Text.Json;
using System.Windows;
using AudioPilot.Constants;
using AudioPilot.Models;
using Microsoft.Win32;

namespace AudioPilot.ViewModels;

public partial class AppViewModel
{
    private const string PresetExtension = ".audiopilot.json";
    private bool _presetBusy;

    internal async Task<AudioRoutine?> OpenPresetAsync(Window owner, string action, MidiVolumeMappingDraftViewModel? row = null, AudioRoutine? routine = null)
    {
        if (!CanEditManagedList || _presetBusy) return null;
        _presetBusy = true;
        try
        {
            var token = ShutdownToken;
            if (action == "ImportMidi" && !SettingsEditor.CanAddMidiVolumeControl)
            {
                await _dialogs.ShowErrorAsync(Localization["Preset_Full"], Localization["Preset_Review"]);
                return null;
            }
            if (action is "ExportRoutine" or "ExportMidi" or "ExportAllMidi")
            {
                SharedPreset export;
                if (action == "ExportRoutine")
                {
                    if (routine == null || !Routines.Contains(routine)) return null;
                    export = new(1, RoutinePreset.From(routine));
                }
                else
                {
                    // A detached or recycled row must never turn a single-mapping export into a full layout.
                    if (action == "ExportMidi" && (row == null || !SettingsMidiVolumeControlsDraft.Contains(row))) return null;
                    if (action == "ExportAllMidi") row = null;
                    if (!(row?.CanExport ?? SettingsEditor.CanExportAllMidi))
                        throw new InvalidDataException();
                    export = SharedPreset.FromMidi(row == null
                        ? SettingsMidiVolumeControlsDraft.Select(draft => draft.ToModel()) : [row.ToModel()]);
                }
                byte[] bytes = export.Export();
                var dialog = new SaveFileDialog
                {
                    Title = Localization["Preset_Export"],
                    Filter = Localization["Preset_Filter"],
                    DefaultExt = PresetExtension,
                    AddExtension = true,
                    FileName = (export.Midi == null ? "routine" : "midi") + PresetExtension,
                    OverwritePrompt = true,
                };
                if (dialog.ShowDialog(owner) != true || token.IsCancellationRequested) return null;
                string path = dialog.FileName;
                if (!path.EndsWith(PresetExtension, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException();
                string settingsPath = GetSettingsPath();
                await Task.Run(() =>
                {
                    SettingsTransferService.EnsureNotActiveSettingsPath(path, settingsPath);
                    AtomicFileWriter.WriteAllText(path, Encoding.UTF8.GetString(bytes));
                }, token);
                if (!token.IsCancellationRequested)
                    await _dialogs.ShowSuccessAsync(Localization["Preset_Exported"], Localization["Preset_Export"], cancellationToken: token);
                return null;
            }

            SharedPreset preset;
            string name;
            if (action is "ImportMidi" or "ImportRoutine")
            {
                var dialog = new OpenFileDialog
                {
                    Title = Localization["Preset_Import"],
                    Filter = Localization["Preset_Filter"],
                    CheckFileExists = true,
                };
                if (dialog.ShowDialog(owner) != true || token.IsCancellationRequested) return null;
                string path = dialog.FileName;
                preset = await Task.Run(() => ReadPreset(path, action == "ImportMidi"), token);
                name = BuildNextRoutineName();
            }
            else
            {
                (RoutinePreset template, name) = action switch
                {
                    "Conversation" => (RoutinePreset.Conversation, Localization["Routine_TemplateConversation"]),
                    "Speaking" => (RoutinePreset.Speaking, Localization["Routine_TemplateSpeaking"]),
                    "Call" => (RoutinePreset.Call, Localization["Preset_Call"]),
                    "Night" => (RoutinePreset.Night, Localization["Preset_Night"]),
                    "Headset" => (RoutinePreset.Headset, Localization["Preset_Headset"]),
                    "HeadsetDisconnected" => (RoutinePreset.HeadsetDisconnected, Localization["Preset_HeadsetDisconnected"]),
                    "MuteOnLock" => (RoutinePreset.MuteOnLock, Localization["Preset_MuteOnLock"]),
                    _ => throw new InvalidDataException(),
                };
                preset = new(1, template);
                if (Routines.Any(r => r.Name.Equals(name, StringComparison.OrdinalIgnoreCase)))
                    name = BuildDuplicateRoutineName(name, Routines.Select(r => r.Name), BuildNextRoutineName, Localization);
            }
            if (token.IsCancellationRequested || !CanEditManagedList || !owner.IsLoaded) return null;

            // Resolve against the same device snapshot as the open editor.
            if (action is "Night" or "MuteOnLock")
                return preset.Routine!.Create(name, _ => throw new InvalidDataException(), _ => throw new InvalidDataException());
            var review = new PresetReviewWindow(preset, name, Localization,
                AvailableRoutineOutputDevices, AvailableRoutineInputDevices,
                AppConstants.Limits.MaxMidiVolumeControls - SettingsMidiVolumeControlsDraft.Count,
                starter: action is "Call" or "Conversation" or "Speaking" or "Headset" or "HeadsetDisconnected" ? action : null,
                groups: GetCachedSettingsSnapshot()?.Hotkeys.Volume.SpecificApps);
            if (DialogWindowHelper.ShowOwnedDialog(review, owner) != true ||
                token.IsCancellationRequested || !CanEditManagedList || !owner.IsLoaded) return null;
            if (review.Routine != null) return review.Routine;
            SettingsEditor.ImportMidiDrafts(review.Mappings);
        }
        catch (OperationCanceledException) when (IsRuntimeShutdownRequested) { }
        catch (Exception ex) when (ex is IOException or InvalidDataException or UnauthorizedAccessException
            or JsonException or ArgumentException or NotSupportedException or System.Security.SecurityException)
        {
            if (!IsRuntimeShutdownRequested)
                await _dialogs.ShowErrorAsync(Localization["Preset_Failed"], Localization["Preset_Review"]);
        }
        finally { _presetBusy = false; }
        return null;
    }

    private static SharedPreset ReadPreset(string path, bool midi)
    {
        using var stream = File.OpenRead(path);
        long length = stream.Length;
        if (length is <= 0 or > SharedPreset.MaximumBytes) throw new InvalidDataException();
        byte[] bytes = new byte[length];
        stream.ReadExactly(bytes);
        return SharedPreset.Parse(bytes, midi);
    }
}
