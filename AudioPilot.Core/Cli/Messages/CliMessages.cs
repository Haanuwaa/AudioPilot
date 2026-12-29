using System.Globalization;
using AudioPilot.Localization;

namespace AudioPilot.Cli;

/// <summary>Presentation boundary for the invariant parser, execution errors and forwarded diagnostics.</summary>
internal static partial class CliMessages
{
    private static LocalizationService Ui => CliLanguage.Localization;
    internal static bool IsEnglish => CliLanguage.Code == "en";

    internal static string MoreHelp(string command) => $"{More}: {command}";

    // Raw key values, completion scripts and lists may contain arbitrary user text; never translate them.
    internal static string LocalizeSuccess(CliAction action, string text)
    {
        if (IsEnglish) return text;
        return action switch
        {
            CliAction.ConfigSet when text == "Config updated." => $"config: {Updated}",
            CliAction.RuntimeSet when text == "Runtime updated." => $"runtime: {Updated}",
            CliAction.RuntimeReset when Between(text, "Reset all ", " runtime settings.") is { } count && Number(count) => $"runtime: {Reset} ({count})",
            CliAction.StartupOpen when text == "Opened startup settings." => Opened,
            CliAction.MediaPlay or CliAction.MediaPause => text switch
            {
                "Playback is already paused." => $"{Already}: {Ui["Enum_UpdateJobPhase_Paused"]}",
                "Playback is already playing." => $"{Already}: {Playing}",
                "Playback paused." => Ui["Enum_UpdateJobPhase_Paused"],
                "Playback playing." => Playing,
                "Playback confirmed." => Confirmed,
                "Playback request accepted." => Accepted,
                "Play request accepted; playback state has not been confirmed." or
                "Pause request accepted; playback state has not been confirmed." => $"{Accepted}. {Uncertain}",
                _ => text,
            },
            _ => text,
        };
    }

    internal static string Localize(string text)
    {
        if (IsEnglish || text.Length == 0) return text;
        // Keep machine-readable error codes stable across UI languages.
        int end = text.StartsWith("[diag-code:", StringComparison.Ordinal) ? text.IndexOf("] ", StringComparison.Ordinal) : -1;
        if (end > 11)
        {
            string message = text[(end + 2)..];
            string translated = Translate(message);
            return translated == message ? text : text[..(end + 2)] + translated;
        }
        return Translate(text);
    }

    private static string Translate(string text) => text switch
    {
        "AudioPilot CLI failed unexpectedly." => Unexpected,
        "Invalid controller command." => BadCommand,
        "AudioPilot is busy." => Busy,
        "Windows manages updates for this package." => Ui["Update_PackageManaged"],
        "An exact version and --approve are required." => $"update apply/resume · {Requires}: --version <version> + --approve.",
        "Integrated updates are disabled in this build. Use the manual release link." => Ui["Update_IntegrationDisabled"],
        "The updater command could not be confirmed. Check status before retrying." => $"update: {Uncertain} (update status)",
        "Scheduled startup is unavailable for this package." => $"{Ui["Settings_Scheduler"]}: {Ui["Tray_Unavailable"]}",
        "Playback target unavailable or partially adjusted." => $"target: {Ui["Tray_Unavailable"]}. {Partial}",
        "Check Mix balance and active playback." => $"{Ui["Balance_Title"]}: {Ui["Balance_Unavailable"]}",
        "AudioPilot watch disconnected. Start the desktop app first." => $"watch: {Disconnected} {Start}",
        "A running AudioPilot instance and an available target are required." => $"{Start} {Ui["NowPlaying_Empty"]}",
        "App is not ready." or "Saved settings are not available yet." => NotReady,
        "No running UI host instance is available to execute this command." or
        "Runtime changes require a running AudioPilot instance." or
        "Start AudioPilot to use session seek steps." or
        "Now playing requires a running desktop app." => Start,
        "Runtime changes require a running AudioPilot instance. Start AudioPilot first, or use config set for supported persistent settings." =>
            $"{Start} {MoreHelp("help config")}",
        "AudioPilot could not check whether another instance is running." => Ui["Message_AudioPilotCouldNotCheckWhetherAnotherInstanceText"],
        "The running AudioPilot UI host is not responding." => Unresponsive,
        "The running AudioPilot UI host returned an invalid forwarding response." => $"{BadReply} {Uncertain}",
        "The running AudioPilot instance uses an incompatible CLI forwarding protocol." => Protocol,
        "The request may have reached AudioPilot, but no result was received. Its outcome is unknown; check current state before retrying." => Uncertain,
        "The command exceeds the 64 KiB forwarding limit. No command was sent." => $"{TooLarge} {NotSent}",
        "Could not verify that AudioPilot is in this Windows session. No command was sent." => $"{Session} {NotSent}",
        "Command forwarding failed (existing instance unreachable)." => $"{Disconnected} {NotSent}",
        "Forwarded command failed." => Failed,
        "Headless command execution failed due to access restrictions." => Denied,
        "Headless command execution failed while reading or writing required files." => File,
        "Headless command execution failed because configuration data could not be parsed." => InvalidConfig,
        "Headless command execution failed while accessing Windows platform services." => Platform,
        "Refresh command failed." => $"{Failed}: refresh",
        "Failed to scan networks." => $"{Failed}: network list",
        "AudioPilot could not display its main window." => $"{Failed}: show",
        "AudioPilot could not hide its main window." => $"{Failed}: hide",
        "Failed to enable startup." => $"{Failed}: startup enable",
        "Failed to disable startup." => $"{Failed}: startup disable",
        "Failed to open startup settings." => $"{Failed}: startup open",
        "Failed to enable input listen state." or "Failed to disable input listen state." or "Failed to toggle input listen state." => $"{Failed}: listen",
        "Failed to set input mute." or "Failed to toggle input mute." => $"{Ui["RoutinePreview_InputMute"]}: {Failed} (mute input)",
        "Failed to set output mute." or "Failed to toggle output mute." => $"{Ui["RoutinePreview_OutputMute"]}: {Failed} (mute output)",
        "Failed to set deafen. The input and output may have changed independently. Check both before retrying." or
        "Failed to toggle deafen. The input and output may have changed independently. Check both before retrying." =>
            $"{Failed}: mute deafen. {Partial} {Ui["Common_Input"]} + {Ui["Common_Output"]}: {Uncertain}",
        "Failed to update config value." or "Failed to persist config value." => $"{Failed}: config set",
        "Failed to update runtime value." => $"{Failed}: runtime set",
        "Could not reset runtime tuning." => $"{Failed}: runtime reset",
        "Failed to import config." => $"{Failed}: config import",
        "Failed to export config." => $"{Failed}: config export",
        "Failed to export routines." => $"{Failed}: routine export",
        "Failed to delete routine." => $"{Failed}: routine delete",
        "Failed to export diagnostic bundle." => $"{Failed}: diagnostics export-bundle",
        "Failed to export log archive." => $"{Failed}: diagnostics export-logs",
        "The file is not a valid settings import." or "The file is not a supported replacement settings import." or
        "Imported config is not valid JSON." or "Imported config file is empty." => InvalidConfig,
        "Import path is not allowed." or "Export path is not allowed." or "Routine path is not allowed." => Blocked,
        "The file path is not allowed. Use an allowed directory or --allow-any-path." or
        "Path is outside allowed roots. Use current directory or settings directory, or pass --allow-any-path." => $"{Blocked} (--allow-any-path)",
        "Path cannot be empty." or "Path is not valid." => $"{Invalid}: <path>",
        "Only .zip diagnostic bundle exports are supported." or "Only .zip log exports are supported." => $"{Requires}: .zip",
        "Routine export file must use the .json extension." => $"{Requires}: .json",
        "Routine is disabled." or "The routine is disabled." => Ui["History_Disabled"],
        "Routine has no configured targets." or "The routine has no configured targets." => Ui["History_NoTargets"],
        "Target application is not running." => Ui["Message_RoutineAppMissing"],
        "Some devices could not be read. Retry or use devices list." => $"{Ui["Mixer_DeviceInventoryIncomplete"]} {Usage}: devices list",
        "Routine conditions were not met." => $"{Ui["Routine_SectionConditions"]}: {Ui["Diag_Failed"]}. {Usage}: routine check",
        "The routine file could not be read." or "The settings file could not be read." => File,
        "Window placement is unavailable." => $"window: {Ui["Tray_Unavailable"]}",
        "Update controls are unavailable." => $"update: {Ui["Tray_Unavailable"]}",
        "Failed to read output volume." => $"{Ui["Ui_OutputVolume"]}: {Ui["Overlay_VolumeUnavailable"]}",
        "Failed to read input volume." => $"{Ui["Ui_InputVolume"]}: {Ui["Overlay_VolumeUnavailable"]}",
        "Failed to set output volume." or "Failed to adjust output volume." => Ui["History_LevelFailed"],
        "Failed to set input volume." or "Failed to adjust input volume." => Ui["History_InputLevelFailed"],
        "No default input device is available." => $"{Ui["Common_Input"]}: {Ui["Overlay_NoDefaultDevice"]}",
        "No default output device is available." => $"{Ui["Common_Output"]}: {Ui["Overlay_NoDefaultDevice"]}",
        "No routine matches the selector." => $"{NotFound}: {Ui["Routine_DefaultName"]}",
        "Multiple routines match the selector. Use the routine id instead." => $"{Ambiguous}. {Requires}: <routine-id>",
        "No unique saved group matches that name or ID." => $"{Invalid}: {Ui["Enum_MidiVolumeTargetKind_ApplicationGroup"]}. {MoreHelp("help app")}",
        "No active device matches the requested direction and selector. Use devices list." or
        "The selected device is no longer available. Use devices list and try again." => $"{Ui["Picker_NoMatch"]} {Usage}: devices list",
        "Could not inspect input sessions." => $"{RecordingSessions}: {Failed}",
        "No playback sessions match. Use app list to find current playback processes." => $"{NoSessions} {Usage}: app list",
        "Several playback processes match. Use app list and select one --pid." or
        "Several running processes match. Select one --pid." => $"{Ambiguous}. {Requires}: --pid. {Usage}: app list",
        "Several active devices match that name. Use --device-id." => $"{Ambiguous}. {Requires}: --device-id",
        "Process not found." or "The selected process is no longer running." => $"{NotFound}: --pid / --process",
        "A playback process or session ended. List the sessions again." => $"{NoSessions} {Usage}: app list",
        "Some playback sessions could not be inspected. No application audio changes were made; list the sessions again." =>
            $"{Incomplete} {NoChanges}. {Usage}: app list",
        "Some playback sessions could not be inspected. The requested process may be unavailable or inaccessible." =>
            $"{Incomplete} {Ui["Tray_Unavailable"]}: --pid / --process",
        "Current input device does not match --require-current value." => $"{Ui["Common_Input"]} ≠ --require-current",
        "Current output device does not match --require-current value." => $"{Ui["Common_Output"]} ≠ --require-current",
        "The routing request may have applied. Read its preference before retrying." => $"{Uncertain} {Usage}: app route get",
        "Could not inspect the application or its device preferences. No routing change was sent." => $"{Ui["Routing_Incomplete"]} {NotSent}",
        "No media session detected." => Ui["Overlay_NoMediaSessionDetected"],
        "Preferred player unavailable." or "Preferred player unavailable" => Ui["Overlay_PreferredPlayerUnavailable"],
        "Browser command unavailable" => Ui["Browser_Unavailable"],
        "Windows has not designated an unambiguous media session." => $"Windows · media: {Ambiguous}",
        "Playback request canceled." => $"media: {Ui["Enum_UpdateJobPhase_Cancelled"]}",
        CliConfigTransferOperation.IncompleteStartupDisableMessage => Ui["Message_IncompleteStartupDisable"],
        "A previous playback request is still pending." => Busy,
        "Playback request submitted. Its outcome is unknown." or "Playback request canceled after submission; its outcome is unknown." or
        "Playback request failed after submission; its outcome is unknown." or "Playback request timed out after submission; its outcome is unknown." => Uncertain,
        "The media session rejected the play request." => $"{Rejected}: media play",
        "The media session rejected the pause request." => $"{Rejected}: media pause",
        "The selected media session does not support explicit play." => $"{Unsupported}: media play",
        "The selected media session does not support explicit pause." => $"{Unsupported}: media pause",
        "Playback request failed." or "Media command send failed." => $"{Failed}: media",
        _ => ParseMessage(text) ?? DynamicMessage(text) ?? text,
    };

    private static string? DynamicMessage(string text)
    {
        if (Between(text, "Command finished with exit code ", ", but its output could not be delivered. Check current state before retrying.") is { } exit && Number(exit))
            return $"{OutputLost}: {exit}";
        if (Between(text, "Headless command execution failed for '", "'.") is { } action)
            return $"{Failed}: {action}";
        if (text.StartsWith("Import file not found: ", StringComparison.Ordinal))
            return $"{NotFound}: {text["Import file not found: ".Length..]}";
        if (text.StartsWith("Routine file not found: ", StringComparison.Ordinal))
            return $"{NotFound}: {text["Routine file not found: ".Length..]}";
        if (Between(text, "No routine matches '", "'.") is { } routine)
            return $"{Ui["Routine_DefaultName"]} · {NotFound}: '{routine}'";
        if (Between(text, "Multiple routines match '", "'. Use the routine id instead.") is { } matches)
            return $"{Ambiguous}: '{matches}'. {Requires}: <routine-id>";
        if (Between(text, "Routine '", "' has no configured targets.") is { } empty)
            return $"{Ui["History_NoTargets"]} '{empty}'";
        if (Between(text, "Failed to run routine '", "'.") is { } failed)
            return $"{Failed}: routine run '{failed}'";
        if (Between(text, "Failed to update routine '", "'.") is { } update)
            return $"{Failed}: routine update '{update}'";
        if (Between(text, "Routine '", "' is disabled.") is { } disabled)
            return $"{Ui["History_Disabled"]} '{disabled}'";
        if (Between(text, "No active input device matched '", "'.") is { } input)
            return $"{Ui["Common_Input"]} · {Ui["Picker_NoMatch"]} '{input}'";
        if (Between(text, "No active output device matched '", "'.") is { } output)
            return $"{Ui["Common_Output"]} · {Ui["Picker_NoMatch"]} '{output}'";
        if (Between(text, "Active device '", "' was not found.") is { } device)
            return $"{Ui["Picker_NoMatch"]} '{device}'";
        if (Between(text, "Failed to switch the ", " device. It may have disconnected or another switch may be in progress.") is { } flow && flow is "input" or "output")
            return $"{Failed}: switch {flow}. {SwitchFailure}";
        if (Between(text, "Failed to switch the ", " device.") is { } kind && kind is "input" or "output")
            return $"{Failed}: switch {kind}";
        return null;
    }

    private static bool Number(string value) =>
        int.TryParse(value, NumberStyles.AllowLeadingSign, CultureInfo.InvariantCulture, out _);

    private static string? Between(string text, string start, string end) =>
        text.Length >= start.Length + end.Length &&
        text.StartsWith(start, StringComparison.Ordinal) && text.EndsWith(end, StringComparison.Ordinal)
            ? text[start.Length..^end.Length] : null;
}
