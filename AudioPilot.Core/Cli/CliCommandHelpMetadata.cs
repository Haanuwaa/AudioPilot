namespace AudioPilot.Cli
{
    internal static partial class CliCommandHelpMetadata
    {
        private sealed record CommandFamilyHelpMetadata(string Topic, string[] UsageLines, string[] Notes, string Summary, string[]? Examples = null);

        internal enum ParserUsageId
        {
            Completion,
            Window,
            Update,
            Diagnostics,
            DiagnosticsHistory,
            DiagnosticsHistoryDetail,
            DiagnosticsExport,
            DiagnosticsBundleExport,
            DiagnosticsResetPerAppAudio,
            Media,
            Mute,
            Listen,
            Volume,
            VolumeGet,
            VolumeSet,
            VolumeAdjust,
            Config,
            ConfigGet,
            ConfigSet,
            ConfigExport,
            ConfigImport,
            Routine,
            RoutineCreate,
            RoutineUpdate,
            RoutineImport,
            RoutineExport,
            Runtime,
            RuntimeGet,
            RuntimeSet,
            RuntimeReset,
            Network,
            Devices,
            DevicesList,
            DevicesGet,
            DevicesFind,
            Cycle,
            CycleReorder,
            CycleSetCap,
            CycleSetBalance,
            CycleTest,
            CycleShowValidate,
            Switch,
            Wait,
            Startup,
            StartupAll,
        }

        internal enum ParserUsageTemplateId
        {
            RoutineSelector,
            CycleMutation,
        }

        private static readonly Dictionary<ParserUsageId, string> ParserUsages = new()
        {
            [ParserUsageId.Update] = "update status|check|pause|cancel [--json] | update apply|resume --version <version> --approve [--json]",
            [ParserUsageId.Window] = "window status|reset [--json] | window set [--x <pixels>] [--y <pixels>] [--width <pixels>] [--height <pixels>] [--json]",
            [ParserUsageId.Completion] = "completion powershell|bash",
            [ParserUsageId.Diagnostics] = "diagnostics refresh [--json] | diagnostics status [--json] [--redact] [--show-paths] | diagnostics test-process-monitor [--json] [--redact] | diagnostics history [--limit <n>] [--type routine|switch|media|mute] [--json] [--redact] | diagnostics history-detail <opId> [--json] [--redact] | diagnostics export-logs <path.zip> [--json] [--redact] [--detail summary|manifest] [--allow-any-path] | diagnostics export-bundle <path.zip> [--json] [--detail summary|manifest] [--allow-any-path] [--include-sensitive] | diagnostics reset-per-app-audio [--json]",
            [ParserUsageId.DiagnosticsHistory] = "diagnostics history [--limit <n>] [--type routine|switch|media|mute] [--json] [--redact]",
            [ParserUsageId.DiagnosticsHistoryDetail] = "diagnostics history-detail <opId> [--json] [--redact]",
            [ParserUsageId.DiagnosticsExport] = "diagnostics export-logs <path.zip> [--json] [--redact] [--detail summary|manifest] [--allow-any-path]",
            [ParserUsageId.DiagnosticsBundleExport] = "diagnostics export-bundle <path.zip> [--json] [--detail summary|manifest] [--allow-any-path] [--include-sensitive]",
            [ParserUsageId.DiagnosticsResetPerAppAudio] = "diagnostics reset-per-app-audio [--json]",
            [ParserUsageId.Media] = "media play-pause|next|previous; media play|pause|cycle|unpin|open [--json]; media status [--json] [--redact]; media seek forward|backward [duration] [--json]; media seek step|cycle|reset [--json]",
            [ParserUsageId.Mute] = "mute output|input|deafen [toggle|on|off] [--json] [--require-running]",
            [ParserUsageId.Listen] = "listen toggle|on|off [--json] [--redact]",
            [ParserUsageId.Volume] = "volume get|set|adjust output|input [percent|delta] [--device <name>|--device-id <id>] [--json] [--redact] [--require-running]",
            [ParserUsageId.VolumeGet] = "volume get output|input [--device <name>|--device-id <id>] [--json] [--redact] [--require-running]",
            [ParserUsageId.VolumeSet] = "volume set output|input <percent> [--device <name>|--device-id <id>] [--json] [--redact] [--require-running]",
            [ParserUsageId.VolumeAdjust] = "volume adjust output|input <delta> [--device <name>|--device-id <id>] [--json] [--redact] [--require-running]",
            [ParserUsageId.Config] = "config list [--json] | config get <key> [--json] [--redact] | config set <key> <value> [--json] [--redact] | config export <path.json|path.zip> [--json] [--redact] [--allow-any-path] | config import <path.json|path.zip> [--merge(default)|--replace] [--dry-run] [--json] [--redact] [--allow-any-path] | config validate [--file <path.json|path.zip>] [--json] [--redact] [--allow-any-path]",
            [ParserUsageId.ConfigGet] = "config get <key> [--json] [--redact]",
            [ParserUsageId.ConfigSet] = "config set <key> <value> [--json] [--redact]",
            [ParserUsageId.ConfigExport] = "config export <path.json|path.zip> [--json] [--redact] [--allow-any-path]",
            [ParserUsageId.ConfigImport] = "config import <path.json|path.zip> [--merge(default)|--replace] [--dry-run] [--json] [--redact] [--allow-any-path]",
            [ParserUsageId.Routine] = "routine pause [minutes] [--json] [--redact] | routine resume [--json] [--redact] | routine list [--json] [--redact] | routine get|next|run|enable|disable|delete <id|name> [--json] [--redact] | routine check <id|name>|--all [--json] [--redact] | routine create <path.json> [--json] [--redact] [--allow-any-path] | routine update <id|name> <path.json> [--json] [--redact] [--allow-any-path] | routine import <path.json> [--merge|--replace] [--json] [--redact] [--allow-any-path] | routine export <path.json> [--json] [--redact] [--allow-any-path]",
            [ParserUsageId.RoutineCreate] = "routine create <path.json> [--json] [--redact] [--allow-any-path]",
            [ParserUsageId.RoutineUpdate] = "routine update <id|name> <path.json> [--json] [--redact] [--allow-any-path]",
            [ParserUsageId.RoutineImport] = "routine import <path.json> [--merge(default)|--replace] [--json] [--redact] [--allow-any-path]",
            [ParserUsageId.RoutineExport] = "routine export <path.json> [--json] [--redact] [--allow-any-path]",
            [ParserUsageId.Runtime] = "runtime list [--json] | runtime get <key> [--json] [--redact] | runtime set <key> <value> [--json] [--redact] | runtime reset <key|all> [--json] [--redact]",
            [ParserUsageId.RuntimeGet] = "runtime get <key> [--json] [--redact]",
            [ParserUsageId.RuntimeReset] = "runtime reset <key|all> [--json] [--redact]",
            [ParserUsageId.RuntimeSet] = "runtime set <key> <value> [--json] [--redact]",
            [ParserUsageId.Network] = "network list [--json] [--redact]",
            [ParserUsageId.Devices] = "devices list output|input|midi ... | devices get|find output|input ...",
            [ParserUsageId.DevicesList] = "devices list output|input|midi [--json] [--redact]",
            [ParserUsageId.DevicesGet] = "devices get output|input <id|name> [--json] [--redact]",
            [ParserUsageId.DevicesFind] = "devices find output|input <text> [--json] [--redact]",
            [ParserUsageId.Cycle] = "cycle show|validate|test output|input [--json] [--redact] | cycle add|remove output|input <deviceId> [--json] [--redact] | cycle reorder output|input <deviceId...> [--json] [--redact] | cycle set-cap output <deviceId> <1..100|off> [--json] [--redact] | cycle set-balance output <deviceId> <-100..100|center> [--json] [--redact]",
            [ParserUsageId.CycleReorder] = "cycle reorder output|input <deviceId...> [--json] [--redact]",
            [ParserUsageId.CycleSetCap] = "cycle set-cap output <deviceId> <1..100|off> [--json] [--redact]",
            [ParserUsageId.CycleSetBalance] = "cycle set-balance output <deviceId> <-100..100|center> [--json] [--redact]",
            [ParserUsageId.CycleTest] = "cycle test output|input [--json] [--redact]",
            [ParserUsageId.CycleShowValidate] = "cycle show|validate output|input [--json] [--redact]",
            [ParserUsageId.Switch] = "switch output|input [flags] [--json] [--redact]",
            [ParserUsageId.Wait] = "wait --wait-for-device <deviceId> [--timeout <ms>] [--output|--input] [--json] [--redact]",
            [ParserUsageId.Startup] = "startup enable|disable|status [--json] [--redact] | startup open",
            [ParserUsageId.StartupAll] = "startup enable|disable|status [--json] [--redact] | startup open",
        };

        private static readonly string[] DiagnosticsUsageLines =
        [
            "AudioPilot.Cli.exe diagnostics refresh [--json]",
            "AudioPilot.Cli.exe diagnostics status [--json] [--redact] [--show-paths]",
            "AudioPilot.Cli.exe diagnostics test-process-monitor [--json] [--redact]",
            "AudioPilot.Cli.exe diagnostics history [--limit <n>] [--type routine|switch|media|mute] [--json] [--redact]",
            "AudioPilot.Cli.exe diagnostics history-detail <opId> [--json] [--redact]",
            "AudioPilot.Cli.exe diagnostics export-logs <path.zip> [--json] [--redact] [--detail summary|manifest] [--allow-any-path]",
            "AudioPilot.Cli.exe diagnostics export-bundle <path.zip> [--json] [--detail summary|manifest] [--allow-any-path] [--include-sensitive]",
            "AudioPilot.Cli.exe diagnostics reset-per-app-audio [--json]",
          ];

        private static readonly string[] CompletionUsageLines = ["AudioPilot.Cli.exe completion powershell|bash"];

        private static readonly string[] CoreUsageLines =
        [
            "AudioPilot.Cli.exe show",
            "AudioPilot.Cli.exe hide",
            "AudioPilot.Cli.exe refresh [--json]",
            "AudioPilot.Cli.exe status [--json] [--redact]",
            "AudioPilot.Cli.exe version",
            "AudioPilot.Cli.exe exit [--json]",
        ];

        private static readonly string[] WatchUsageLines =
        [
            "AudioPilot.Cli.exe " + WatchStream.Usage,
        ];

        private static readonly string[] BrowserUsageLines = ["AudioPilot.Cli.exe browser status [--json] [--redact]"];

        private static readonly string[] MediaUsageLines =
        [
            "AudioPilot.Cli.exe media play-pause|next|previous",
            "AudioPilot.Cli.exe media play|pause|cycle|unpin|open [--json]",
            "AudioPilot.Cli.exe media status [--json] [--redact]",
            "AudioPilot.Cli.exe media seek forward|backward [duration] [--json]",
            "AudioPilot.Cli.exe media seek step|cycle|reset [--json]",
        ];

        private static readonly string[] UpdateUsageLines =
        [
            "AudioPilot.Cli.exe update status|check|pause|cancel [--json]",
            "AudioPilot.Cli.exe update apply|resume --version <version> --approve [--json]",
        ];

        private static readonly string[] WindowUsageLines =
        [
            "AudioPilot.Cli.exe window status|reset [--json]",
            "AudioPilot.Cli.exe window set [--x <pixels>] [--y <pixels>] [--width <pixels>] [--height <pixels>] [--json]",
        ];

        private static readonly string[] MuteUsageLines = ["AudioPilot.Cli.exe mute output|input|deafen [toggle|on|off] [--json] [--require-running]"];

        private static readonly string[] ListenUsageLines = ["AudioPilot.Cli.exe listen toggle|on|off [--json] [--redact]"];

        private static readonly string[] VolumeUsageLines =
        [
            "AudioPilot.Cli.exe volume get output|input [--device <name>|--device-id <deviceId>] [--json] [--redact] [--require-running]",
            "AudioPilot.Cli.exe volume set output|input <percent> [--device <name>|--device-id <deviceId>] [--json] [--redact] [--require-running]",
            "AudioPilot.Cli.exe volume adjust output|input <delta> [--device <name>|--device-id <deviceId>] [--json] [--redact] [--require-running]",
        ];

        private static readonly string[] AudioUsageLines = ["AudioPilot.Cli.exe audio explain [--json] [--redact]"];

        private static readonly string[] MixUsageLines =
        ["AudioPilot.Cli.exe mix get|reset [--json] [--redact]", "AudioPilot.Cli.exe mix adjust|set <value> [--json] [--redact]"];

        private static readonly string[] TargetUsageLines =
        ["AudioPilot.Cli.exe target adjust <selector> <delta> [--json] [--redact]", "AudioPilot.Cli.exe target mute <selector> on|off|toggle [--json] [--redact]"];

        private static readonly string[] OpenUsageLines =
        ["AudioPilot.Cli.exe open mixer|picker|settings|routines|routing|mix"];

        private static readonly string[] AppUsageLines =
        [
            "AudioPilot.Cli.exe app list [--input] [--json] [--redact]",
            "AudioPilot.Cli.exe app explain --pid <id> [--json] [--redact]",
            "AudioPilot.Cli.exe app volume get [--pid <id>|--process <name>] [--json] [--redact]",
            "AudioPilot.Cli.exe app volume set <percent> [--pid <id>|--process <name>] [--json] [--redact]",
            "AudioPilot.Cli.exe app volume adjust <delta> [--pid <id>|--process <name>] [--json] [--redact]",
            "AudioPilot.Cli.exe app mute on|off|toggle [--pid <id>|--process <name>] [--json] [--redact]",
            "AudioPilot.Cli.exe app group list [--json] [--redact]",
            "AudioPilot.Cli.exe app group get <name> [--json] [--redact]",
            "AudioPilot.Cli.exe app group adjust <name> <delta> [--json] [--redact]",
            "AudioPilot.Cli.exe app group mute <name> on|off|toggle [--json] [--redact]",
            "AudioPilot.Cli.exe app route list output|input [--include-idle] [--voicemeeter] [--json] [--redact]",
            "AudioPilot.Cli.exe app route get output|input [--pid <id>|--process <name>] [--explain [--role communications|multimedia|console] [--voicemeeter]] [--json] [--redact]",
            "AudioPilot.Cli.exe app route set output|input [--pid <id>|--process <name>] [--device <name>|--device-id <deviceId>] [--json] [--redact]",
            "AudioPilot.Cli.exe app route clear output|input [--pid <id>|--process <name>] [--json] [--redact]",
        ];

        private static readonly string[] RoutineUsageLines =
        [
            "AudioPilot.Cli.exe routine pause [minutes] [--json] [--redact]",
            "AudioPilot.Cli.exe routine resume [--json] [--redact]",
            "AudioPilot.Cli.exe routine list [--json] [--redact]",
            "AudioPilot.Cli.exe routine get <id|name> [--json] [--redact]",
            "AudioPilot.Cli.exe routine next <id|name> [--json] [--redact]",
            "AudioPilot.Cli.exe routine check <id|name>|--all [--json] [--redact]",
            "AudioPilot.Cli.exe routine run|enable|disable|delete <id|name> [--json] [--redact]",
            "AudioPilot.Cli.exe routine create <path.json> [--json] [--redact] [--allow-any-path]",
            "AudioPilot.Cli.exe routine update <id|name> <path.json> [--json] [--redact] [--allow-any-path]",
            "AudioPilot.Cli.exe routine import <path.json> [--merge(default)|--replace] [--json] [--redact] [--allow-any-path]",
            "AudioPilot.Cli.exe routine export <path.json> [--json] [--redact] [--allow-any-path]",
        ];

        private static readonly string[] ConfigUsageLines =
        [
            "AudioPilot.Cli.exe config list [--json]",
            "AudioPilot.Cli.exe config get <key> [--json] [--redact]",
            "AudioPilot.Cli.exe config set <key> <value> [--json] [--redact]",
            "AudioPilot.Cli.exe config export <path.json|path.zip> [--json] [--redact] [--allow-any-path]",
            "AudioPilot.Cli.exe config import <path.json|path.zip> [--merge(default)|--replace] [--dry-run] [--json] [--redact] [--allow-any-path]",
            "AudioPilot.Cli.exe config validate [--file <path.json|path.zip>] [--json] [--redact] [--allow-any-path]",
        ];

        private static readonly string[] RuntimeUsageLines =
        [
            "AudioPilot.Cli.exe runtime list [--json]",
            "AudioPilot.Cli.exe runtime get <key> [--json] [--redact]",
            "AudioPilot.Cli.exe runtime set <key> <value> [--json] [--redact]",
            "AudioPilot.Cli.exe runtime reset <key|all> [--json] [--redact]",
        ];

        private static readonly string[] NetworkUsageLines = ["AudioPilot.Cli.exe network list [--json] [--redact]"];

        private static readonly string[] DevicesUsageLines =
        [
            "AudioPilot.Cli.exe devices list output|input|midi [--json] [--redact]",
            "AudioPilot.Cli.exe devices get output|input <id|name> [--json] [--redact]",
            "AudioPilot.Cli.exe devices find output|input <text> [--json] [--redact]",
        ];

        private static readonly string[] ReferencesUsageLines = ["AudioPilot.Cli.exe references check [--json] [--redact]"];

        private static readonly string[] FallbackUsageLines = ["AudioPilot.Cli.exe fallback status [--json] [--redact]"];

        private static readonly string[] CycleUsageLines =
        [
            "AudioPilot.Cli.exe cycle show|validate|test output|input [--json] [--redact]",
            "AudioPilot.Cli.exe cycle add|remove output|input <deviceId> [--json] [--redact]",
            "AudioPilot.Cli.exe cycle reorder output|input <deviceId...> [--json] [--redact]",
            "AudioPilot.Cli.exe cycle set-cap output <deviceId> <1..100|off> [--json] [--redact]",
            "AudioPilot.Cli.exe cycle set-balance output <deviceId> <-100..100|center> [--json] [--redact]",
        ];

        private static readonly string[] SwitchUsageLines =
        [
            "AudioPilot.Cli.exe switch output [--reverse|--device <name>|--device-id <deviceId>] [--mute-input] [--mute-output] [--deafen] [--dry-run] [--require-current <deviceId>] [--json] [--redact]",
            "AudioPilot.Cli.exe switch input [--reverse|--device <name>|--device-id <deviceId>] [--dry-run] [--require-current <deviceId>] [--json] [--redact]",
        ];

        private static readonly string[] WaitUsageLines = ["AudioPilot.Cli.exe wait --wait-for-device <deviceId> [--timeout <ms>] [--output|--input] [--json] [--redact]"];

        private static readonly string[] StartupUsageLines =
        [
            "AudioPilot.Cli.exe startup enable|disable|status [--json] [--redact]",
            "AudioPilot.Cli.exe startup open",
        ];

        private static readonly CommandFamilyHelpMetadata[] CommandFamilies =
        [
            new("core", CoreUsageLines, ["show, hide, and exit require a running AudioPilot instance. status can run headlessly. Use --json for structured results and --redact before sharing diagnostic values.",
                "exit requests normal shutdown, including pending autosave and microphone-hold cleanup. Exit code 0 and shutdown-accepted acknowledge the request; they do not confirm that the process has exited. Shutdown starts after the acknowledgement attempt finishes. An accepted exit is not undone if the client disconnects. No running GUI returns exit code 3; an unreachable instance returns a transport failure without force-killing it."], Summary: "Show, close, or inspect the app", Examples: ["AudioPilot.Cli.exe status --json --redact", "AudioPilot.Cli.exe exit --json"]),
            new("update", UpdateUsageLines,
                ["status reads update feedback and any active job. check reads stable release metadata without downloading a package. Automatic checks may stay off.",
                 "apply and resume require --approve and the exact numeric release version. They use the existing updater controller, preserve autosave and microphone guards, and require a running app to begin replacement. Exit code 0 confirms acceptance of the request. Use update status to check whether installation completed.",
                 "Integrated updating requires a packaged update policy; development builds without one retain manual installation. These commands cannot enable it. Pause/cancel do not interrupt an armed installation or recovery."],
                Summary: "Inspect or control approved updates", Examples: ["AudioPilot.Cli.exe update check --json"]),
            new("window", WindowUsageLines,
                ["Coordinates and dimensions use physical screen pixels, including the window frame. Status describes the normal restore bounds; state and visibility are reported separately.",
                 "Set accepts partial changes and restores a maximized window to normal. Sizes respect the app minimum and the selected monitor work area; positions are kept on screen. Omitted dimensions retain their logical size across DPI changes. Results report the applied bounds.",
                 "Reset restores the default size and centers on the visible window's monitor, or the pointer's monitor when hidden or stopped. Without a running GUI, commands read or update saved placement without opening a window. Layout changes apply immediately and are independent of settings auto-save."],
                Summary: "Inspect, resize, move, or reset the main window", Examples: ["AudioPilot.Cli.exe window status --json", "AudioPilot.Cli.exe window set --width 600 --height 500 --json", "AudioPilot.Cli.exe window reset"]),
            new("completion", CompletionUsageLines, ["Use completion powershell or completion bash to print a shell script generated from the centralized CLI metadata."], Summary: "Generate PowerShell or Bash completion", Examples: ["AudioPilot.Cli.exe completion powershell"]),
            new("diagnostics", DiagnosticsUsageLines, ["Use diagnostics history to inspect recent routine, switch, media, and mute outcomes for the current app session.", "Use diagnostics export-bundle to create a redacted support zip; pass --include-sensitive only for local private troubleshooting.", "Use --detail manifest when you want per-entry archive results in addition to the summary."], Summary: "Inspect health, history, and support bundles", Examples: ["AudioPilot.Cli.exe diagnostics status --json --redact"]),
            new("browser", BrowserUsageLines, ["Requires a running AudioPilot instance. Reports registration, listener and pin state along with connection and document counts. Omits site names, titles, paths and tab IDs. The document limit applies separately to each connection."], Summary: "Inspect browser companion status", Examples: ["AudioPilot.Cli.exe browser status --json --redact"]),
            new("media", MediaUsageLines, [
                "Use media status to check the selected player. Add --json --redact before sharing the result. Append --require-running to keep commands in the running desktop app.",
                "With AudioPilot running, media open shows Now playing. Choose a player there or use media cycle to pin the next player. Use media unpin to return to your saved preference. Closing the panel keeps the pin.",
                "media play-pause, next and previous send commands without waiting for playback confirmation.",
                "For automation, media play and media pause do nothing if the player is already in the requested state. They use a toggle only if direct control is unavailable and the opposite state is clear. Exit code 0 includes accepted requests whose state is still unconfirmed. These commands show no overlay.",
                "Seeking requires a seekable player. Specify a duration such as 100ms, 1.5s, 1.5m, 1m30s or 1:30. Omit it to use the session step or media-seek-step-seconds (default 10 seconds, range 0.1 seconds to 60 minutes).",
                "With AudioPilot running, use media seek step to read the step, media seek cycle to advance it or media seek reset to return to the saved step.",
            ], Summary: "Control playback and seeking", Examples: ["AudioPilot.Cli.exe media status --json --redact"]),
            new("mute", MuteUsageLines, [
                "Omitting the mode toggles mute. Pass --json to return the resulting state. Failed, partial or superseded writes return a nonzero exit code.",
                "By default, mute output follows selected output roles and mute input covers all default inputs. A mixed toggle mutes first.",
                "mute deafen requires the desktop app. It mutes all defaults and only restores changes it owns. Append --require-running to guard other commands.",
            ], Summary: "Mute output, input or both", Examples: ["AudioPilot.Cli.exe mute input on --json", "AudioPilot.Cli.exe mute deafen toggle --json --require-running"]),
            new("listen", ListenUsageLines, ["Specify on, off, or toggle. Use status to check input monitoring without changing it."], Summary: "Control input monitoring", Examples: ["AudioPilot.Cli.exe listen off --json"]),
            new("volume", VolumeUsageLines, ["Use output or input for the main device of that type. Use --device or --device-id to choose another device.", "set accepts 0 to 100, and adjust accepts -100 to +100 percentage points, both including decimals, clamping the result to 0-100% (and to any configured per-device output MaxVolumePercent cap while preserving StereoBalancePercent on stereo and surround outputs). Zero mutes and a positive result unmutes; an adjustment of 0 leaves volume and mute unchanged. JSON reports fractional percent (and previousPercent for adjust) rounded to up to 3 decimal places. In the running app, Deafen keeps endpoints muted and active microphone holds retain their mute state while volume changes. Append --require-running to avoid changing mute state through a standalone volume command if the desktop app closes."], Summary: "Read or change endpoint volume", Examples: ["AudioPilot.Cli.exe volume get output --json"]),
            new("audio", AudioUsageLines, ["Requires the running desktop app. Reports known audio safeguards and active routine ownership without changing audio."], Summary: "Explain the current audio state", Examples: ["AudioPilot.Cli.exe audio explain --json --redact"]),
            new("mix", MixUsageLines,
                ["Requires the running desktop app. Use whole percentages from -100 (favor left) to 100 (favor right). Reset returns to center."], Summary: "Control Mix balance", Examples: ["AudioPilot.Cli.exe mix get --json --redact"]),
            new("target", TargetUsageLines,
                ["Requires the running desktop app. Select output, input, foreground, a full executable path or a packaged app ID. For output and input, adjust preserves mute and takes signed steps of 0.1 to 100 percentage points with at most one decimal place. target mute output and target mute input affect only the main device. Use mute output or mute input for the configured scope."], Summary: "Control output, input or app audio", Examples: ["AudioPilot.Cli.exe target adjust foreground -2 --json", "AudioPilot.Cli.exe target mute output toggle --json", "AudioPilot.Cli.exe target adjust input -2 --json", "AudioPilot.Cli.exe target mute input on --json"]),
            new("open", OpenUsageLines, ["Requires the running desktop app."], Summary: "Open an AudioPilot panel", Examples: ["AudioPilot.Cli.exe open mixer"]),
            new("app", AppUsageLines, ["app explain requires --pid and the running desktop app. Group commands require the running desktop app and select saved playback groups by name or stable ID (id: followed by 32 hex digits). Other commands except list and route list require exactly one --pid or --process selector. Process names match exactly, ignoring case and an optional .exe suffix. For volume and mute, multiple matching PIDs require --pid. For app route, when multiple processes share a name, AudioPilot narrows to a unique active audio session or resolves multi-process apps sharing the same executable path; processes from different executables still require --pid.",
                "route list groups active app sessions by device and shows default roles. Add --include-idle to include idle sessions. Both route list and route get --explain show session settings for playback only. A partial scan retains readable results and sets observationComplete to false. Use --redact to hide app and device identities.",
                "Add --voicemeeter to route list or route get --explain to inspect assignments in a running mixer. Windows results remain available if the mixer cannot be read. No audio is captured or changed.",
                "app list shows output sessions by default. Use --input to list processes with input sessions. Both lists include active and idle sessions. Input discovery is read-only and returns process IDs, names and session counts. The percent and muted fields are null. It does not read or change input volume. The result's direction identifies the selected inventory.",
                "volume and mute control existing playback sessions for one exact PID across output devices, without changing device volume or input mute states. Process metadata failures retain readable sessions and mark discovery incomplete. Writes are rejected before any changes if relevant sessions could not be inspected (app-audio-discovery-incomplete). If a collected session expires or cannot be read, list/get keeps readable results and returns exit code 3 with failedSessions; treat the snapshot as incomplete.",
                "Volume set/adjust accept decimals and preserve mute. Adjust adds percentage points to each session separately and clamps to 0-100. Mute toggle mutes all selected sessions unless all are already muted. Readback reports the highest session volume (rounded to up to 3 decimal places in JSON) and whether all are muted. Partial failures return exit code 3 and may have changed some sessions; do not blindly retry adjust or toggle.",
                "app route reads or changes one running process's Output/Input device preference, even without an audio session. set requires exactly one active --device name or --device-id; duplicate names require an ID. clear restores Windows default for that direction without changing system defaults, volumes, or mute. Writes cover Console, Multimedia, and Communications roles and revalidate process identity and device availability.",
                "route get --explain compares active streams with the Communications default. Use --role multimedia or --role console to compare another default. The report includes all three roles. Use --pid if several processes match without a unique active one. Multiple or incomplete streams cannot identify a call. --redact hides app and device identities and uses generic guidance.",
                "route get distinguishes Windows default, an explicit device (including a disconnected one), mixed role preferences, and unavailable readback. Exit code 0 for a write confirms the saved preference, not immediate stream migration; some apps must restart audio. Partial, unknown, or unconfirmed writes return 3; inspect the preference before retrying. With AudioPilot running, manual routing takes priority over matching active routine routing for that direction. Standalone commands apply once, without monitoring future sessions."],
                Summary: "Inspect app audio and device preferences", Examples: ["AudioPilot.Cli.exe app list --json --redact", "AudioPilot.Cli.exe app route get input --pid 1234 --json", "AudioPilot.Cli.exe app route set output --process player --device \"Headphones\"", "AudioPilot.Cli.exe app route clear output --process player"]),
            new("routine", RoutineUsageLines, ["routine pause suspends automatic activations in the running app until resumed, or for 1 to 1440 whole minutes. Manual runs and active routine restoration continue. routine resume evaluates current conditions without replaying missed events. Both require a running app and are session-only.",
                "routine get inspects one routine without running it, including all triggers, conditions, and saved device identities. Use an id when names are ambiguous. In routine list, the application and schedule fields summarize the first matching trigger of each type; use routine get for all configured triggers.", "routine check inspects current manual-run requirements and targets without applying audio actions or attempting reconnects. Use --all instead of a selector to check every routine; exit code 3 means at least one check is unavailable, otherwise 5 means at least one routine is blocked, and 0 means all are ready (including an empty list).", "routine next previews the next scheduled occurrence; it does not run the routine or keep the app awake.", "routine import merges by default. Pass --replace to replace the full saved routine list."], Summary: "Inspect, check, run, or pause routines", Examples: ["AudioPilot.Cli.exe routine check --all --json --redact", "AudioPilot.Cli.exe routine pause 30 --json"]),
            new("config", ConfigUsageLines, ["config import merges by default. Pass --replace to replace the imported settings snapshot. Add --dry-run to validate the resulting configuration and preview which saved settings would change. config validate --file checks a JSON or ZIP replacement import offline, using import defaults and normalization without loading or changing saved settings. It does not check device availability. Without --file, config validate checks the current configuration and connected devices.", "config set accepts --json and --redact after the value. Quote values containing spaces. An explicit empty value (\"\") clears a shortcut or another setting that allows an empty value. For get/set, --redact masks the returned value; it does not change the stored value."], Summary: "Inspect, validate, or save settings", Examples: ["AudioPilot.Cli.exe config validate --json --redact"]),
            new("runtime", RuntimeUsageLines, ["runtime set and runtime reset require a running AudioPilot instance. Changes last until exit. Reset restores the saved value where supported or the built-in default. Use runtime reset all to clear every temporary override without saving settings. Use config set for supported persistent settings. Without a running app, runtime get/list report this CLI process's defaults."], Summary: "Inspect or change temporary runtime tuning", Examples: ["AudioPilot.Cli.exe runtime list --json"]),
            new("network", NetworkUsageLines, ["Lists currently visible network names for network-trigger routine setup. Use --redact before sharing output because network names can identify locations."], Summary: "Discover network names for routine setup", Examples: ["AudioPilot.Cli.exe network list --json --redact"]),
            new("devices", DevicesUsageLines, ["devices list midi queries Windows MIDI input ports on demand without opening them and reports whether each port matches the configured midi-included-ports and midi-excluded-ports filters.", "devices find accepts multi-word text and performs a case-insensitive substring search across ids and names."], Summary: "Find connected output, input, and MIDI devices", Examples: ["AudioPilot.Cli.exe devices list output --json --redact", "AudioPilot.Cli.exe devices list midi --json"]),
            new("references", ReferencesUsageLines, ["Checks saved device and application references without changing settings. Exit 5 means review is needed and 3 means the scan is incomplete."], Summary: "Find missing device and application references", Examples: ["AudioPilot.Cli.exe references check --json --redact"]),
            new("fallback", FallbackUsageLines, ["Shows saved policy and the desktop monitor's last settled observations. With the desktop app closed, only saved policy is available."], Summary: "Inspect automatic device fallback", Examples: ["AudioPilot.Cli.exe fallback status --json --redact"]),
            new("cycle", CycleUsageLines, ["cycle show output includes any configured MaxVolumePercent volume cap and StereoBalancePercent L/R balance on each saved output device.", "cycle set-cap output sets a per-device volume ceiling (1 to 100, or off to clear) and cycle set-balance output sets per-device L/R balance (-100 to 100, or center/0 to clear) on a configured output device, clamping active output audio immediately.", "cycle reorder expects the full current cycle device list in the new order; the parser rejects blank or duplicate ids, and execution verifies the configured cycle membership."], Summary: "Inspect or edit configured switch orders", Examples: ["AudioPilot.Cli.exe cycle show output --json --redact"]),
            new("switch", SwitchUsageLines, ["Without a device selector, switching cycles through the configured order. --device matches an exact name (case-insensitive); --device-id matches an exact ID. Direct targets must be active and need not be in a cycle. Duplicate names require an ID. Switching respects configured audio roles, Preserve Audio Levels, and Keep Mute State When Switching. Explicit mute flags override mute preservation.", "--reverse cannot be combined with a device selector. --dry-run previews without changing audio; --require-current checks the current device before switching.", "Input switching supports --reverse, --dry-run, and --require-current, but not --mute-input, --mute-output, or --deafen."], Summary: "Switch output or input devices", Examples: ["AudioPilot.Cli.exe switch output --dry-run --json --redact"]),
            new("watch", WatchUsageLines,
                ["watch --json streams a snapshot and changes while the desktop app is running. Press Ctrl+C to stop.",
                 "Filters limit which events trigger a record. Each record includes the full state.",
                 "Use --redact to mask device names and routine IDs, including temporary ducking, for this stream."],
                Summary: "Stream audio, routine, seek step and mix balance changes", Examples: ["AudioPilot.Cli.exe watch --json --redact --events volume,mute"]),
            new("wait", WaitUsageLines, ["Use --output or --input to scope the wait to one device class; the parser rejects passing both flags together, and omitting both lets either class satisfy the wait."], Summary: "Wait for a device to become available", Examples: ["AudioPilot.Cli.exe wait --wait-for-device device-id --timeout 5000 --output --json"]),
            new("startup", StartupUsageLines, ["startup open is UI-only and requires a running UI host instance."], Summary: "Inspect or change Windows startup registration", Examples: ["AudioPilot.Cli.exe startup status --json"]),
        ];

        internal static readonly string[] CoreCommands = ["show", "hide", "refresh", "status", "exit", "version"];
        private static readonly string[] TopicNames = [.. CommandFamilies.Select(static family => family.Topic)];

        private static readonly Dictionary<string, CommandFamilyHelpMetadata> CommandFamiliesByTopic =
            CommandFamilies.ToDictionary(static family => family.Topic, StringComparer.Ordinal);

        private static readonly string[] TopLevelUsageLines =
        [
            .. CompletionUsageLines,
            .. CoreUsageLines.Take(2),
            .. WindowUsageLines,
            .. UpdateUsageLines,
            .. SwitchUsageLines,
            .. WaitUsageLines,
            CoreUsageLines[2],
            .. DiagnosticsUsageLines,
            .. BrowserUsageLines,
            .. MediaUsageLines,
            .. MuteUsageLines,
            .. ListenUsageLines,
            .. VolumeUsageLines,
            .. AudioUsageLines,
            .. MixUsageLines,
            .. TargetUsageLines,
            .. OpenUsageLines,
            .. AppUsageLines,
            .. RoutineUsageLines,
            CoreUsageLines[3],
            .. WatchUsageLines,
            .. ConfigUsageLines,
            .. RuntimeUsageLines,
            .. NetworkUsageLines,
            .. DevicesUsageLines,
            .. ReferencesUsageLines,
            .. FallbackUsageLines,
            .. CycleUsageLines,
            .. StartupUsageLines,
            CoreUsageLines[4],
            CoreUsageLines[5],
        ];

        internal static string HelpTopicListForUsage => string.Join('|', TopicNames.Prepend("all"));

        internal static IReadOnlyList<string> Topics => TopicNames;

        internal static IReadOnlyList<string> UsageLines => TopLevelUsageLines;

        internal static bool TryGetUsageLinesForTopic(string topic, out IReadOnlyList<string>? usageLines)
        {
            if (!CommandFamiliesByTopic.TryGetValue(topic, out CommandFamilyHelpMetadata? family))
            {
                usageLines = null;
                return false;
            }

            usageLines = family.UsageLines;
            return true;
        }

        internal static bool TryGetNotesForTopic(string topic, out IReadOnlyList<string>? notes)
        {
            if (!CommandFamiliesByTopic.TryGetValue(topic, out CommandFamilyHelpMetadata? family))
            {
                notes = null;
                return false;
            }

            notes = family.Notes;
            return true;
        }

        internal static string GetParserUsage(ParserUsageId usageId)
        {
            return ParserUsages[usageId];
        }

        internal static string FormatParserUsage(ParserUsageTemplateId templateId, string value)
        {
            return templateId switch
            {
                ParserUsageTemplateId.RoutineSelector => $"routine {value} <id|name> [--json] [--redact]",
                ParserUsageTemplateId.CycleMutation => $"cycle {value} output|input <deviceId> [--json] [--redact]",
                _ => throw new ArgumentOutOfRangeException(nameof(templateId)),
            };
        }

        internal static bool TryNormalizeTopic(string? topic, out string? normalizedTopic)
        {
            normalizedTopic = null;
            if (string.IsNullOrWhiteSpace(topic))
            {
                return false;
            }

            string candidate = topic.Trim().ToLowerInvariant();
            if (candidate is "--version" or "-v" || CoreCommands.Contains(candidate)) candidate = "core";
            if (candidate != "all" && !CommandFamiliesByTopic.ContainsKey(candidate))
            {
                return false;
            }

            normalizedTopic = candidate;
            return true;
        }

        internal static bool TryGetHelpText(string topic, out string? helpText)
        {
            if (topic == "all")
            {
                helpText = BuildUsageText(CliLanguage.Reference);
                return true;
            }
            if (!CommandFamiliesByTopic.TryGetValue(topic, out CommandFamilyHelpMetadata? family))
            {
                helpText = null;
                return false;
            }

            helpText = BuildHelpText(family);
            return true;
        }

    }
}
