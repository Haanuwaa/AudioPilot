namespace AudioPilot.Cli
{
    public sealed partial class CliCommand
    {
        private static bool TryParseConfigCommand(string[] tokens, string[] args, out CliCommand command, out string? error)
        {
            command = new CliCommand();
            error = null;

            if (tokens.Length >= 2 && IsHelpToken(tokens[1]))
            {
                command = new CliCommand { Action = CliAction.Help, Key = "config" };
                return true;
            }

            if (tokens.Length < 2)
            {
                error = $"Missing config arguments. Use: {CliCommandHelpMetadata.GetParserUsage(CliCommandHelpMetadata.ParserUsageId.Config)}";
                return false;
            }

            if (tokens[1] == "list")
            {
                if (!CliOutputFlagParser.TryParse(tokens, args, 2, out bool jsonOutput, out _, out error))
                {
                    return false;
                }

                command = new CliCommand
                {
                    Action = CliAction.ConfigList,
                    JsonOutput = jsonOutput,
                };
                return true;
            }

            if (tokens[1] == "get")
            {
                if (!HasRequiredValue(args, 2))
                {
                    error = $"Missing config key. Use: {CliCommandHelpMetadata.GetParserUsage(CliCommandHelpMetadata.ParserUsageId.ConfigGet)}";
                    return false;
                }

                if (!CliOutputFlagParser.TryParse(tokens, args, 3, out bool jsonOutput, out bool redactOutput, out error))
                {
                    return false;
                }

                command = new CliCommand
                {
                    Action = CliAction.ConfigGet,
                    Key = args[2],
                    JsonOutput = jsonOutput,
                    RedactOutput = redactOutput,
                };
                return true;
            }

            if (tokens[1] == "set")
            {
                if (!HasRequiredValue(args, 2) || args.Length <= 3 || tokens[3].StartsWith("--", StringComparison.Ordinal))
                {
                    error = $"Missing config value. Use: {CliCommandHelpMetadata.GetParserUsage(CliCommandHelpMetadata.ParserUsageId.ConfigSet)}";
                    return false;
                }

                if (!TryParseSettingValue(tokens, args, out string value, out bool jsonOutput, out bool redactOutput, out error))
                {
                    return false;
                }

                command = new CliCommand
                {
                    Action = CliAction.ConfigSet,
                    Key = args[2],
                    Value = value,
                    JsonOutput = jsonOutput,
                    RedactOutput = redactOutput,
                };
                return true;
            }

            if (tokens[1] == "export")
            {
                if (!HasRequiredValue(args, 2))
                {
                    error = $"Missing export path. Use: {CliCommandHelpMetadata.GetParserUsage(CliCommandHelpMetadata.ParserUsageId.ConfigExport)}";
                    return false;
                }

                if (!CliOutputFlagParser.TryParse(
                    tokens,
                    args,
                    3,
                    CliOutputFlagOptions.AllowAnyPath,
                    out CliOutputFlagParseResult flags,
                    out error))
                {
                    if (!string.IsNullOrWhiteSpace(error) && error.StartsWith("Unknown flag '", StringComparison.Ordinal))
                    {
                        error = error.Replace("Unknown flag", "Unknown export flag", StringComparison.Ordinal);
                        error += " Use --json, --redact, or --allow-any-path.";
                    }

                    return false;
                }

                command = new CliCommand
                {
                    Action = CliAction.ConfigExport,
                    Key = args[2],
                    JsonOutput = flags.JsonOutput,
                    AllowAnyPath = flags.AllowAnyPath,
                    RedactOutput = flags.RedactOutput,
                };
                return true;
            }

            if (tokens[1] == "import")
            {
                return TryParseConfigImportCommand(tokens, args, out command, out error);
            }

            if (tokens[1] == "validate")
            {
                string? path = null;
                bool allowAnyPath = false;
                bool jsonOutput = false;
                bool redactOutput = false;
                for (int index = 2; index < tokens.Length; index++)
                {
                    switch (tokens[index])
                    {
                        case "--file":
                            if (path != null || !HasRequiredValue(args, index + 1))
                            {
                                error = "Specify one file path after --file.";
                                return false;
                            }
                            path = args[++index];
                            break;
                        case "--json":
                            if (jsonOutput) { error = "Duplicate --json flag."; return false; }
                            jsonOutput = true;
                            break;
                        case "--redact":
                            if (redactOutput) { error = "Duplicate --redact flag."; return false; }
                            redactOutput = true;
                            break;
                        case "--allow-any-path":
                            if (allowAnyPath) { error = "Duplicate --allow-any-path flag."; return false; }
                            allowAnyPath = true;
                            break;
                        default:
                            error = "Use config validate [--file <path.json|path.zip>] [--json] [--redact] [--allow-any-path].";
                            return false;
                    }
                }
                if (allowAnyPath && path == null)
                {
                    error = "--allow-any-path requires --file.";
                    return false;
                }
                command = new CliCommand
                {
                    Action = CliAction.ConfigValidate,
                    Key = path,
                    JsonOutput = jsonOutput,
                    RedactOutput = redactOutput,
                    AllowAnyPath = allowAnyPath,
                };
                return true;
            }

            error = CliSuggestionHelper.BuildUnknownValueError("config command", args[1], ["list", "get", "set", "validate", "export", "import"], "config list|get|set|validate|export|import ...");
            return false;
        }

        private static bool TryParseRuntimeCommand(string[] tokens, string[] args, out CliCommand command, out string? error)
        {
            command = new CliCommand();
            error = null;

            if (tokens.Length >= 2 && IsHelpToken(tokens[1]))
            {
                command = new CliCommand { Action = CliAction.Help, Key = "runtime" };
                return true;
            }

            if (tokens.Length < 2)
            {
                error = $"Missing runtime arguments. Use: {CliCommandHelpMetadata.GetParserUsage(CliCommandHelpMetadata.ParserUsageId.Runtime)}";
                return false;
            }

            if (tokens[1] == "list")
            {
                if (!CliOutputFlagParser.TryParse(tokens, args, 2, out bool jsonOutput, out _, out error))
                {
                    return false;
                }

                command = new CliCommand
                {
                    Action = CliAction.RuntimeList,
                    JsonOutput = jsonOutput,
                };
                return true;
            }

            if (tokens[1] is "get" or "reset")
            {
                bool reset = tokens[1] == "reset";
                if (!HasRequiredValue(args, 2))
                {
                    var usage = reset ? CliCommandHelpMetadata.ParserUsageId.RuntimeReset : CliCommandHelpMetadata.ParserUsageId.RuntimeGet;
                    error = $"Missing runtime key. Use: {CliCommandHelpMetadata.GetParserUsage(usage)}";
                    return false;
                }

                if (!CliOutputFlagParser.TryParse(tokens, args, 3, out bool jsonOutput, out bool redactOutput, out error))
                {
                    return false;
                }

                command = new CliCommand
                {
                    Action = reset ? CliAction.RuntimeReset : CliAction.RuntimeGet,
                    Key = args[2],
                    JsonOutput = jsonOutput,
                    RedactOutput = redactOutput,
                };
                return true;
            }

            if (tokens[1] == "set")
            {
                if (!HasRequiredValue(args, 2) || !HasRequiredValue(args, 3))
                {
                    error = $"Missing runtime value. Use: {CliCommandHelpMetadata.GetParserUsage(CliCommandHelpMetadata.ParserUsageId.RuntimeSet)}";
                    return false;
                }

                if (!TryParseSettingValue(tokens, args, out string value, out bool jsonOutput, out bool redactOutput, out error))
                {
                    return false;
                }

                command = new CliCommand
                {
                    Action = CliAction.RuntimeSet,
                    Key = args[2],
                    Value = value,
                    JsonOutput = jsonOutput,
                    RedactOutput = redactOutput,
                };
                return true;
            }

            error = CliSuggestionHelper.BuildUnknownValueError("runtime command", args[1], ["list", "get", "set", "reset"], "runtime list|get|set|reset ...");
            return false;
        }

        private static bool TryParseSettingValue(string[] tokens, string[] args, out string value, out bool jsonOutput, out bool redactOutput, out string? error)
        {
            int flagIndex = Array.FindIndex(tokens, 3, static token => token.StartsWith("--", StringComparison.Ordinal));
            if (flagIndex < 0) flagIndex = args.Length;
            value = string.Join(" ", args[3..flagIndex]);
            jsonOutput = false;
            redactOutput = false;
            if (flagIndex == 3)
            {
                error = "Missing setting value. Place the value before any output flags.";
                return false;
            }

            return CliOutputFlagParser.TryParse(tokens, args, flagIndex, out jsonOutput, out redactOutput, out error);
        }

        private static bool TryParseConfigImportCommand(string[] tokens, string[] args, out CliCommand command, out string? error)
        {
            command = new CliCommand();

            if (!HasRequiredValue(args, 2))
            {
                error = $"Missing import path. Use: {CliCommandHelpMetadata.GetParserUsage(CliCommandHelpMetadata.ParserUsageId.ConfigImport)}";
                return false;
            }

            bool replaceImport = false;
            bool sawMerge = false;
            bool sawReplace = false;
            bool dryRun = false;
            List<string> sharedFlagTokens = [];
            List<string> sharedFlagArgs = [];
            for (int i = 3; i < tokens.Length; i++)
            {
                if (tokens[i] == "--dry-run")
                {
                    if (dryRun) { error = "Duplicate --dry-run flag."; return false; }
                    dryRun = true;
                    continue;
                }

                if (tokens[i] == "--replace")
                {
                    if (sawReplace) { error = "Duplicate --replace flag."; return false; }
                    replaceImport = true;
                    sawReplace = true;
                    continue;
                }

                if (tokens[i] == "--merge")
                {
                    if (sawMerge) { error = "Duplicate --merge flag."; return false; }
                    replaceImport = false;
                    sawMerge = true;
                    continue;
                }

                sharedFlagTokens.Add(tokens[i]);
                sharedFlagArgs.Add(args[i]);
            }

            if (!CliOutputFlagParser.TryParse(
                [.. sharedFlagTokens],
                [.. sharedFlagArgs],
                0,
                CliOutputFlagOptions.AllowAnyPath,
                out CliOutputFlagParseResult flags,
                out error))
            {
                return false;
            }

            if (flags.ReplaceImport || (sawMerge && sawReplace))
            {
                error = "Use either --merge or --replace, not both.";
                return false;
            }

            command = new CliCommand
            {
                // Forward a distinct action so a receiver that ignores unknown flags cannot apply a dry run.
                Action = dryRun ? CliAction.ConfigImportPreview : CliAction.ConfigImport,
                Key = args[2],
                ReplaceImport = replaceImport,
                JsonOutput = flags.JsonOutput,
                RedactOutput = flags.RedactOutput,
                AllowAnyPath = flags.AllowAnyPath,
            };

            return true;
        }
    }
}
