using System.Text.Json;

namespace AudioPilot.Cli
{
    public enum CliAction
    {
        None = 0,
        Completion,
        Show,
        Hide,
        SwitchOutput,
        SwitchInput,
        Refresh,
        StartupEnable,
        StartupDisable,
        StartupStatus,
        StartupOpen,
        Help,
        Version,
        Status,
        DevicesListOutput,
        DevicesListInput,
        DevicesListMidi,
        DevicesGetOutput,
        DevicesGetInput,
        DevicesFindOutput,
        DevicesFindInput,
        CycleShowOutput,
        CycleShowInput,
        CycleValidateOutput,
        CycleValidateInput,
        CycleTestOutput,
        CycleTestInput,
        CycleAddOutput,
        CycleAddInput,
        CycleRemoveOutput,
        CycleRemoveInput,
        CycleReorderOutput,
        CycleReorderInput,
        CycleSetCapOutput,
        CycleSetBalanceOutput,
        MediaPlayPause,
        MediaNextTrack,
        MediaPreviousTrack,
        MediaStatus,
        MuteInputToggle,
        MuteInputOn,
        MuteInputOff,
        MuteOutputToggle,
        MuteOutputOn,
        MuteOutputOff,
        DeafenToggle,
        DeafenOn,
        DeafenOff,
        NetworkList,
        ConfigGet,
        ConfigSet,
        RuntimeGet,
        RuntimeSet,
        ConfigValidate,
        ConfigExport,
        ConfigImport,
        WaitForDevice,
        ListenToggle,
        ListenOn,
        ListenOff,
        VolumeGetOutput,
        VolumeGetInput,
        VolumeSetOutput,
        VolumeSetInput,
        DiagnosticsStatus,
        DiagnosticsTestProcessMonitor,
        DiagnosticsHistory,
        DiagnosticsHistoryDetail,
        DiagnosticsExportLogs,
        DiagnosticsExportBundle,
        DiagnosticsResetPerAppAudio,
        RoutineList,
        RoutineRun,
        RoutineCheck,
        RoutineEnable,
        RoutineDisable,
        RoutineCreate,
        RoutineUpdate,
        RoutineDelete,
        RoutineImport,
        RoutineExport,
        ConfigList,
        RuntimeList,
        RoutineGet,
        RoutineNext,
        MediaSeek,
        MediaPlay,
        MediaPause,
        VolumeAdjustOutput,
        VolumeAdjustInput,
        SwitchOutputToDevice,
        SwitchInputToDevice,
        AppList,
        AppVolumeGet,
        AppVolumeSet,
        AppVolumeAdjust,
        AppMuteOn,
        AppMuteOff,
        AppMuteToggle,
        RoutinePause,
        RoutineResume,
        AppRouteGetOutput,
        AppRouteGetInput,
        AppRouteSetOutput,
        AppRouteSetInput,
        AppRouteClearOutput,
        AppRouteClearInput,
        AppListInput,
        Exit,
        WindowStatus,
        WindowSet,
        WindowReset,
        Update,
        ConfigImportPreview,
        FallbackStatus,
        ReferencesCheck,
        AudioExplain,
        AppExplain,
        RuntimeReset,
        MediaCycle,
        MediaUnpin,
        BrowserStatus,
        MediaSeekStep,
        AppRouteListOutput,
        AppRouteListInput,
        MediaOpen,
        AppGroupList,
        AppGroupGet,
        AppGroupAdjust,
        AppGroupMute,
        MixGet,
        MixSet,
        MixAdjust,
        MixReset,
        TargetAdjust,
        TargetMute,
        OpenPanel,
    }

    public enum CliDiagnosticsExportDetailLevel
    {
        Summary = 0,
        Manifest,
    }

    public sealed partial class CliCommand
    {
        private static bool HasRequiredValue(string[] args, int index) =>
            index < args.Length && !string.IsNullOrWhiteSpace(args[index])
            && !args[index].TrimStart().StartsWith("--", StringComparison.Ordinal);

        private const int PipeProtocolVersion = 1;
        private const string PipeEnvelopeKind = "cli-command";
        internal const string PipeArgvEnvelopeKind = "cli-argv";
        internal const string CliArgvFallbackErrorCode = "cli-argv-fallback";
        private const int MaxPipeArgvCount = 256;
        private static readonly Serialization.AudioPilotPipeRequestJsonContext PipeRequestContext = new(new JsonSerializerOptions
        {
            PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            AllowDuplicateProperties = false,
        });

        internal sealed class PipePayloadEnvelope
        {
            [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
            public Models.WindowLayoutChange? WindowLayout { get; init; }
            [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
            public string? Language { get; init; }
            public required string Kind { get; init; }
            public required int ProtocolVersion { get; init; }
            public string Action { get; init; } = CliAction.None.ToString();
            public bool Reverse { get; init; }
            public bool MuteInput { get; init; }
            public bool MuteOutput { get; init; }
            public bool Deafen { get; init; }
            public bool JsonOutput { get; init; }
            public bool DryRun { get; init; }
            public bool ApproveUpdate { get; init; }
            public bool WaitOutputOnly { get; init; }
            public bool WaitInputOnly { get; init; }
            public bool ReplaceImport { get; init; }
            public bool ShowPaths { get; init; }
            public bool AllowAnyPath { get; init; }
            public bool RedactOutput { get; init; }
            [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingDefault)]
            public bool IncludeVoicemeeter { get; init; }
            public bool IncludeSensitive { get; init; }
            public string? Key { get; init; }
            public string? Value { get; init; }
            public required string WorkingDirectory { get; init; }
            public int? Limit { get; init; }
            public string DiagnosticsExportDetailLevel { get; init; } = CliDiagnosticsExportDetailLevel.Summary.ToString().ToLowerInvariant();
            [System.Text.Json.Serialization.JsonIgnore(Condition = System.Text.Json.Serialization.JsonIgnoreCondition.WhenWritingNull)]
            public string[]? Args { get; init; }
        }

        public CliAction Action { get; init; } = CliAction.None;
        public Models.WindowLayoutChange? WindowLayout { get; init; }
        public bool Reverse { get; init; }
        public bool MuteInput { get; init; }
        public bool MuteOutput { get; init; }
        public bool Deafen { get; init; }
        public bool JsonOutput { get; init; }
        public bool DryRun { get; init; }
        public bool ApproveUpdate { get; init; }
        public bool WaitOutputOnly { get; init; }
        public bool WaitInputOnly { get; init; }
        public bool ReplaceImport { get; init; }
        public bool ShowPaths { get; init; }
        public bool AllowAnyPath { get; init; }
        public bool RedactOutput { get; init; }
        internal bool IncludeVoicemeeter { get; init; }
        public bool IncludeSensitive { get; init; }
        public CliDiagnosticsExportDetailLevel DiagnosticsExportDetailLevel { get; init; } = CliDiagnosticsExportDetailLevel.Summary;
        public string? Key { get; init; }
        public string? Value { get; init; }
        public string? WorkingDirectory { get; internal set; }

        public int? Limit { get; init; }

        internal string? Language { get; private set; }

        public bool IsNoOpLaunch => Action == CliAction.None;
        internal bool IsLogonLaunch { get; private init; }

        public string ToPipePayload()
        {
            return JsonSerializer.Serialize(
                new PipePayloadEnvelope
                {
                    Kind = PipeEnvelopeKind,
                    Language = JsonOutput || CliLanguage.Code == "en" ? null : CliLanguage.Code,
                    ProtocolVersion = PipeProtocolVersion,
                    Action = Action.ToString(),
                    WindowLayout = WindowLayout,
                    Reverse = Reverse,
                    MuteInput = MuteInput,
                    MuteOutput = MuteOutput,
                    Deafen = Deafen,
                    JsonOutput = JsonOutput,
                    DryRun = DryRun,
                    ApproveUpdate = ApproveUpdate,
                    WaitOutputOnly = WaitOutputOnly,
                    WaitInputOnly = WaitInputOnly,
                    ReplaceImport = ReplaceImport,
                    ShowPaths = ShowPaths,
                    AllowAnyPath = AllowAnyPath,
                    RedactOutput = RedactOutput,
                    IncludeVoicemeeter = IncludeVoicemeeter,
                    IncludeSensitive = IncludeSensitive,
                    Key = Key,
                    Value = Value,
                    WorkingDirectory = WorkingDirectory ?? Environment.CurrentDirectory,
                    Limit = Limit,
                    DiagnosticsExportDetailLevel = DiagnosticsExportDetailLevel.ToString().ToLowerInvariant(),
                },
                PipeRequestContext.PipePayloadEnvelope);
        }

        internal static string ToArgvPipePayload(string[] args, string? workingDirectory = null)
        {
            ArgumentNullException.ThrowIfNull(args);
            return JsonSerializer.Serialize(
                new PipePayloadEnvelope
                {
                    Kind = PipeArgvEnvelopeKind,
                    ProtocolVersion = PipeProtocolVersion,
                    Args = args,
                    WorkingDirectory = workingDirectory ?? Environment.CurrentDirectory,
                },
                PipeRequestContext.PipePayloadEnvelope);
        }

        // The wire format uses one name. Enum.TryParse alone also accepts numbers and
        // combines comma-separated names, even for an enum without Flags.
        internal static bool TryParsePipeAction(string? token, out CliAction action) =>
            Enum.TryParse(token, ignoreCase: true, out action) &&
            token.AsSpan().Trim().Equals(Enum.GetName(action), StringComparison.OrdinalIgnoreCase);

        public static bool TryFromPipePayload(string payload, out CliCommand command)
        {
            return TryFromPipePayload(payload, out command, out _, out _);
        }

        internal static bool TryFromPipePayload(string payload, out CliCommand command, out string? failureReason, out int? protocolVersion)
        {
            command = new();
            protocolVersion = null;

            if (string.IsNullOrWhiteSpace(payload))
            {
                failureReason = "empty-payload";
                return false;
            }

            string trimmedPayload = payload.TrimStart();
            if (!trimmedPayload.StartsWith('{'))
            {
                failureReason = "invalid-envelope-format";
                return false;
            }

            return TryFromPipeEnvelopePayload(trimmedPayload, out command, out failureReason, out protocolVersion);
        }

        private static bool TryFromPipeEnvelopePayload(string payload, out CliCommand command, out string? failureReason, out int? protocolVersion)
        {
            command = new();
            failureReason = null;
            protocolVersion = null;

            PipePayloadEnvelope? envelope;
            try
            {
                envelope = JsonSerializer.Deserialize(payload, PipeRequestContext.PipePayloadEnvelope);
            }
            catch (JsonException)
            {
                failureReason = "invalid-json-envelope";
                return false;
            }

            if (envelope == null)
            {
                failureReason = "missing-envelope";
                return false;
            }

            protocolVersion = envelope.ProtocolVersion;
            bool isArgvEnvelope = string.Equals(envelope.Kind, PipeArgvEnvelopeKind, StringComparison.OrdinalIgnoreCase);
            if (!isArgvEnvelope && !string.Equals(envelope.Kind, PipeEnvelopeKind, StringComparison.OrdinalIgnoreCase))
            {
                failureReason = "invalid-envelope-kind";
                return false;
            }

            if (envelope.ProtocolVersion != PipeProtocolVersion)
            {
                failureReason = "unsupported-protocol-version";
                return false;
            }

            if (envelope.Language != null && (isArgvEnvelope
                ? envelope.Language != "App"
                : Localization.LocalizationService.FindRegisteredCode(envelope.Language) == null))
            {
                failureReason = "invalid-language";
                return false;
            }

            if (isArgvEnvelope)
            {
                return TryFromPipeArgvEnvelope(envelope, out command, out failureReason);
            }

            if (!TryParsePipeAction(envelope.Action, out CliAction action))
            {
                failureReason = "invalid-action";
                return false;
            }
            if (action == CliAction.ConfigImport && envelope.DryRun)
            {
                failureReason = "invalid-import-mode";
                return false;
            }
            if (envelope.IncludeVoicemeeter && !SupportsVoicemeeter(action, envelope.Value))
            {
                failureReason = "invalid-voicemeeter-request";
                return false;
            }

            if (!TryParseDiagnosticsExportDetailLevel(envelope.DiagnosticsExportDetailLevel, out CliDiagnosticsExportDetailLevel diagnosticsExportDetailLevel))
            {
                failureReason = "invalid-diagnostics-export-detail-level";
                return false;
            }

            if (action == CliAction.WindowSet ? envelope.WindowLayout == null || envelope.WindowLayout.Reset : envelope.WindowLayout != null)
            {
                failureReason = "invalid-window-layout";
                return false;
            }
            try
            {
                if (action == CliAction.WindowSet) Helpers.WindowPlacementHelper.ValidateLayoutChange(envelope.WindowLayout!);
            }
            catch (ArgumentException) { failureReason = "invalid-window-layout"; return false; }

            string workingDirectory = envelope.WorkingDirectory;
            try
            {
                if (string.IsNullOrEmpty(workingDirectory) || !Path.IsPathFullyQualified(workingDirectory))
                {
                    failureReason = "invalid-working-directory";
                    return false;
                }

                workingDirectory = Path.GetFullPath(workingDirectory);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                failureReason = "invalid-working-directory";
                return false;
            }

            if (action == CliAction.Update ? !ValidateUpdateValues(envelope.Key, envelope.Value, envelope.ApproveUpdate) : envelope.ApproveUpdate)
            { failureReason = "invalid-update-command"; return false; }

            command = new CliCommand
            {
                Action = action,
                WindowLayout = envelope.WindowLayout,
                Reverse = envelope.Reverse,
                MuteInput = envelope.MuteInput,
                MuteOutput = envelope.MuteOutput,
                Deafen = envelope.Deafen,
                JsonOutput = envelope.JsonOutput,
                Language = envelope.JsonOutput ? null : envelope.Language,
                DryRun = envelope.DryRun,
                ApproveUpdate = envelope.ApproveUpdate,
                WaitOutputOnly = envelope.WaitOutputOnly,
                WaitInputOnly = envelope.WaitInputOnly,
                ReplaceImport = envelope.ReplaceImport,
                ShowPaths = envelope.ShowPaths,
                AllowAnyPath = envelope.AllowAnyPath,
                RedactOutput = envelope.RedactOutput,
                IncludeVoicemeeter = envelope.IncludeVoicemeeter,
                IncludeSensitive = envelope.IncludeSensitive,
                Key = envelope.Key,
                Value = envelope.Value,
                WorkingDirectory = workingDirectory,
                Limit = envelope.Limit,
                DiagnosticsExportDetailLevel = diagnosticsExportDetailLevel,
            };

            return true;
        }

        private static bool TryFromPipeArgvEnvelope(PipePayloadEnvelope envelope, out CliCommand command, out string? failureReason)
        {
            command = new();
            failureReason = null;

            string workingDirectory = envelope.WorkingDirectory;
            try
            {
                if (string.IsNullOrEmpty(workingDirectory) || !Path.IsPathFullyQualified(workingDirectory))
                {
                    failureReason = "invalid-working-directory";
                    return false;
                }

                workingDirectory = Path.GetFullPath(workingDirectory);
            }
            catch (Exception ex) when (ex is ArgumentException or NotSupportedException or PathTooLongException)
            {
                failureReason = "invalid-working-directory";
                return false;
            }

            if (envelope.Args == null || envelope.Args.Length > MaxPipeArgvCount)
            {
                failureReason = "invalid-argv-envelope";
                return false;
            }

            if (envelope.Args.Length == 0)
            {
                failureReason = CliArgvFallbackErrorCode;
                return false;
            }

            for (int index = 0; index < envelope.Args.Length; index++)
            {
                if (envelope.Args[index] == null)
                {
                    failureReason = "invalid-argv-envelope";
                    return false;
                }
            }

            if (!TryParse(envelope.Args, out CliCommand parsed, out _)
                || parsed.Action is CliAction.None or CliAction.Help or CliAction.Version or CliAction.Completion or CliAction.ConfigList)
            {
                failureReason = CliArgvFallbackErrorCode;
                return false;
            }

            if (envelope.Language == "App" && !parsed.JsonOutput)
                parsed.Language = Localization.LocalizationService.Default.EffectiveLanguage;
            parsed.WorkingDirectory = workingDirectory;
            command = parsed;
            return true;
        }

        public static bool TryParse(string[] args, out CliCommand command, out string? error)
            => TryParseForDelivery(args, out command, out error, out _);

        internal static bool TryParseForDelivery(string[] args, out CliCommand command, out string? error, out bool requireRunning)
        {
            command = new CliCommand();
            error = null;
            requireRunning = false;

            if (args.Length == 0)
            {
                return true;
            }

            string[] tokens = new string[args.Length];
            for (int index = 0; index < args.Length; index++)
            {
                tokens[index] = NormalizeToken(args[index]);
            }
            string verb = tokens[0];

            // Native argv forwarding already runs in the desktop. Only the local host needs
            // this constraint, so keep it out of the serialized command.
            if (verb is "media" or "mute" or "volume")
            {
                // Accept the guard on either side of output flags. Never consume a positional
                // argument or splice a device selector together with an unrelated value.
                int index = tokens.Length - 1;
                while (index >= 2 && tokens[index] is "--json" or "--redact") index--;
                if (index >= 2 && tokens[index] == "--require-running")
                {
                    requireRunning = true;
                    tokens = [.. tokens.AsSpan(0, index), .. tokens.AsSpan(index + 1)];
                    args = [.. args.AsSpan(0, index), .. args.AsSpan(index + 1)];
                }
            }

            if (tokens.Length == 2
                && IsHelpToken(tokens[1])
                && TryNormalizeHelpTopic(verb, out string? normalizedHelpTopic))
            {
                command = new CliCommand { Action = CliAction.Help, Key = normalizedHelpTopic };
                return true;
            }

            if (verb == "-startup")
            {
                command = new() { IsLogonLaunch = true };
                return true;
            }

            switch (verb)
            {
                case "completion":
                    return TryParseCompletionCommand(tokens, args, out command, out error);
                case "help" or "--help" or "-h":
                    return TryParseHelpCommand(tokens, args, out command, out error);
                case "version" or "--version" or "-v":
                    return TryParseArgumentlessCoreCommand(tokens, CliAction.Version, "version", out command, out error);
                case "show":
                    return TryParseArgumentlessCoreCommand(tokens, CliAction.Show, "show", out command, out error);
                case "update":
                    return TryParseUpdateCommand(tokens, args, out command, out error);
                case "window":
                    return TryParseWindowCommand(tokens, args, out command, out error);
                case "hide":
                    return TryParseArgumentlessCoreCommand(tokens, CliAction.Hide, "hide", out command, out error);
                case "exit":
                    return TryParseExitCommand(tokens, args, out command, out error);
                case "refresh":
                    return TryParseRefreshCommand(tokens, args, out command, out error);
                case "diagnostics":
                    return TryParseDiagnosticsCommand(tokens, args, out command, out error);
                case "mix":
                case "open":
                case "target":
                    return TryParseCreatorCommand(tokens, args, out command, out error);
                case "media":
                    return TryParseMediaCommand(tokens, args, out command, out error);
                case "mute":
                    return TryParseMuteCommand(tokens, args, out command, out error);
                case "listen":
                    return TryParseListenCommand(tokens, args, out command, out error);
                case "app":
                    return TryParseAppCommand(tokens, args, out command, out error);
                case "volume":
                    return TryParseVolumeCommand(tokens, args, out command, out error);
                case "routine":
                    return TryParseRoutineCommand(tokens, args, out command, out error);
                case "config":
                    return TryParseConfigCommand(tokens, args, out command, out error);
                case "runtime":
                    return TryParseRuntimeCommand(tokens, args, out command, out error);
                case "watch":
                    error = "Live streaming requires AudioPilot.Cli.exe watch --json.";
                    return false;
                case "wait":
                    return TryParseWaitCommand(tokens, args, out command, out error);
                case "audio":
                    if (tokens.Length < 2 || tokens[1] != "explain")
                    {
                        error = "Use: audio explain [--json] [--redact]";
                        return false;
                    }
                    if (!CliOutputFlagParser.TryParse(tokens, args, 2, out bool explainJson, out bool explainRedact, out error)) return false;
                    command = new() { Action = CliAction.AudioExplain, JsonOutput = explainJson, RedactOutput = explainRedact };
                    return true;
                case "references":
                    if (tokens.Length < 2 || tokens[1] != "check")
                    {
                        error = "Use: references check [--json] [--redact]";
                        return false;
                    }
                    if (!CliOutputFlagParser.TryParse(tokens, args, 2, out bool referenceJson, out bool referenceRedact, out error)) return false;
                    command = new() { Action = CliAction.ReferencesCheck, JsonOutput = referenceJson, RedactOutput = referenceRedact };
                    return true;
                case "browser":
                case "fallback":
                    if (tokens.Length < 2 || tokens[1] != "status")
                    {
                        error = $"Use: {verb} status [--json] [--redact]";
                        return false;
                    }
                    if (!CliOutputFlagParser.TryParse(tokens, args, 2, out bool json, out bool redact, out error)) return false;
                    command = new()
                    {
                        Action = verb == "browser" ? CliAction.BrowserStatus : CliAction.FallbackStatus,
                        JsonOutput = json,
                        RedactOutput = redact,
                    };
                    return true;
                case "startup":
                    return TryParseStartupCommand(tokens, args, out command, out error);
                case "status":
                    return TryParseStatusCommand(tokens, args, out command, out error);
                case "devices":
                    return TryParseDevicesCommand(tokens, args, out command, out error);
                case "cycle":
                    return TryParseCycleCommand(tokens, args, out command, out error);
                case "switch":
                    return TryParseSwitchCommand(tokens, args, out command, out error);
                case "network":
                    return TryParseNetworkCommand(tokens, args, out command, out error);
            }

            string[] verbs = [.. CliCommandHelpMetadata.Topics.Where(topic => topic != "core"),
                .. CliCommandHelpMetadata.CoreCommands, "help"];
            error = CliSuggestionHelper.BuildUnknownValueError("command", args[0], verbs, string.Join('|', verbs));
            return false;
        }

        private static bool TryParseNetworkCommand(string[] tokens, string[] args, out CliCommand command, out string? error)
        {
            command = new CliCommand();
            error = null;

            if (tokens.Length >= 2 && IsHelpToken(tokens[1]))
            {
                error = null;
                command = new CliCommand { Action = CliAction.Help, Key = "network" };
                return true;
            }

            if (tokens.Length < 2)
            {
                error = $"Missing network command. Use: {CliCommandHelpMetadata.GetParserUsage(CliCommandHelpMetadata.ParserUsageId.Network)}";
                return false;
            }

            if (tokens[1] == "list")
            {
                if (!CliOutputFlagParser.TryParse(tokens, args, 2, out bool jsonOutput, out bool redactOutput, out error))
                {
                    return false;
                }

                command = new CliCommand
                {
                    Action = CliAction.NetworkList,
                    JsonOutput = jsonOutput,
                    RedactOutput = redactOutput,
                };
                return true;
            }

            error = CliSuggestionHelper.BuildUnknownValueError("network command", args[1], ["list"], CliCommandHelpMetadata.GetParserUsage(CliCommandHelpMetadata.ParserUsageId.Network));
            return false;
        }

        public static string UsageText => CliCommandHelpMetadata.BuildUsageText(null);

        public static string GetHelpText(string? topic)
        {
            if (!TryNormalizeHelpTopic(topic, out string? normalizedTopic))
            {
                return CliCommandHelpMetadata.BuildOverviewHelp();
            }

            return CliCommandHelpMetadata.TryGetHelpText(normalizedTopic!, out string? helpText)
                ? helpText!
                : CliCommandHelpMetadata.BuildOverviewHelp();
        }

        private static bool TryNormalizeHelpTopic(string? topic, out string? normalizedTopic)
        {
            return CliCommandHelpMetadata.TryNormalizeTopic(topic, out normalizedTopic);
        }

        private static bool IsHelpToken(string token)
        {
            return token is "help" or "--help" or "-h";
        }

        private static bool TryParseArgumentlessCoreCommand(
            string[] tokens,
            CliAction action,
            string usage,
            out CliCommand command,
            out string? error)
        {
            command = new CliCommand();
            if (tokens.Length != 1)
            {
                error = $"Too many arguments for {usage} command. Use: {usage}";
                return false;
            }

            command = new CliCommand { Action = action };
            error = null;
            return true;
        }

        private static string NormalizeToken(string token) => token.Trim().ToLowerInvariant();
    }
}
