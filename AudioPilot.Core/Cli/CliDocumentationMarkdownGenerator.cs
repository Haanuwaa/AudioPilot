using System.Text;

namespace AudioPilot.Cli
{
    internal static class CliDocumentationMarkdownGenerator
    {
        private sealed record QuickReferenceGroup(string Heading, string[] Commands);
        private sealed record AutomationRecipe(string Title, string[] Lines);

        private static readonly QuickReferenceGroup[] QuickReferenceGroups =
        [
            new("Inspect state",
            [
                "AudioPilot.Cli.exe status --json",
                "AudioPilot.Cli.exe diagnostics status --json --redact",
                "AudioPilot.Cli.exe diagnostics history --limit 20 --json --redact",
                "AudioPilot.Cli.exe diagnostics history-detail <opId> --json --redact",
                "AudioPilot.Cli.exe diagnostics export-logs .\\artifacts\\logs.zip --json --redact --detail manifest",
                "AudioPilot.Cli.exe diagnostics export-bundle .\\artifacts\\support-bundle.zip --json --detail manifest",
                "AudioPilot.Cli.exe media status --json --redact",
            ]),
            new("Switch devices and listen state",
            [
                "AudioPilot.Cli.exe switch output",
                "AudioPilot.Cli.exe switch input --reverse",
                "AudioPilot.Cli.exe switch output --device \"Speakers\" --dry-run --json",
                "AudioPilot.Cli.exe switch output --device \"Speakers\"",
                "AudioPilot.Cli.exe switch input --device-id <recordingDeviceId>",
                "AudioPilot.Cli.exe listen toggle --json",
            ]),
            new("Work with volume",
            [
                "AudioPilot.Cli.exe volume get output --json",
                "AudioPilot.Cli.exe volume set input 25",
                "AudioPilot.Cli.exe volume adjust output +5",
                "AudioPilot.Cli.exe volume adjust input -10 --json",
                "AudioPilot.Cli.exe volume get output --device \"Speakers\"",
                "AudioPilot.Cli.exe volume get output --device-id <playbackDeviceId>",
                "AudioPilot.Cli.exe volume set input 15 --device-id <recordingDeviceId>",
            ]),
            new("Control application audio",
            [
                "AudioPilot.Cli.exe app list --json",
                "AudioPilot.Cli.exe app list --input --json",
                "AudioPilot.Cli.exe app volume get --process steam",
                "AudioPilot.Cli.exe app volume set 35 --pid 1234",
                "AudioPilot.Cli.exe app volume adjust -5 --pid 1234",
                "AudioPilot.Cli.exe app mute on --pid 1234 --json",
                "AudioPilot.Cli.exe app route get output --pid 1234 --json",
                "AudioPilot.Cli.exe app route set input --pid 1234 --device-id <recordingDeviceId>",
                "AudioPilot.Cli.exe app route clear output --pid 1234",
            ]),
            new("Resolve devices and cycle entries",
            [
                "AudioPilot.Cli.exe devices get output \"Speakers\" --json",
                "AudioPilot.Cli.exe devices find input usb --json",
                "AudioPilot.Cli.exe cycle test output --json",
                "AudioPilot.Cli.exe cycle add output <deviceId>",
            ]),
            new("Work with routines",
            [
                "AudioPilot.Cli.exe routine list --json",
                "AudioPilot.Cli.exe routine get routine-desk --json --redact",
                "AudioPilot.Cli.exe routine next routine-morning --json",
                "AudioPilot.Cli.exe network list --json --redact",
                "AudioPilot.Cli.exe routine create routine.json --allow-any-path",
                "AudioPilot.Cli.exe routine update routine-desk routine.json --allow-any-path",
                "AudioPilot.Cli.exe routine delete routine-desk",
                "AudioPilot.Cli.exe routine import routines.json --replace --allow-any-path",
                "AudioPilot.Cli.exe routine export routines.json --allow-any-path",
            ]),
            new("Persisted config and runtime tuning",
            [
                "AudioPilot.Cli.exe config list --json",
                "AudioPilot.Cli.exe runtime list --json",
                "AudioPilot.Cli.exe config get output-switch-hotkey --json",
                "AudioPilot.Cli.exe config get redact-log-content --json",
                "AudioPilot.Cli.exe config set overlay-position BottomCenter",
                "AudioPilot.Cli.exe config set play-app-sounds false",
                "AudioPilot.Cli.exe config set redact-log-content false",
            ]),
            new("Startup control",
            [
                "AudioPilot.Cli.exe startup status --json",
            ]),
            new("Request graceful shutdown",
            [
                "AudioPilot.Cli.exe exit --json",
            ]),
        ];

        private static readonly AutomationRecipe[] AutomationRecipes =
        [
            new("Switch Then Validate",
            [
                "AudioPilot.Cli.exe switch output --json | Out-Null",
                "if ($LASTEXITCODE -ne 0) {",
                "  throw \"Output switch failed\"",
                "}",
                string.Empty,
                "$status = AudioPilot.Cli.exe status --json | ConvertFrom-Json",
                "$status.data.availableOutputDevices",
            ]),
            new("Validate Automation Inputs",
            [
                "AudioPilot.Cli.exe config validate --file .\\backup\\settings-export.json --json",
                "if ($LASTEXITCODE -ne 0) {",
                "  throw \"Settings import validation failed\"",
                "}",
                string.Empty,
                "AudioPilot.Cli.exe routine check --all --json",
            ]),
            new("Back Up Config",
            [
                "# Export under the current working directory so no path override is needed",
                "# The file retains original settings; --redact only sanitizes this command's response",
                "AudioPilot.Cli.exe config export .\\backup\\settings-export.json --json --redact",
                string.Empty,
                "if ($LASTEXITCODE -ne 0) {",
                "  throw \"Config export failed\"",
                "}",
            ]),
            new("Run A Routine From PowerShell",
            [
                "$result = AudioPilot.Cli.exe routine run routine-desk --json --redact | ConvertFrom-Json",
                string.Empty,
                "if ($LASTEXITCODE -ne 0) {",
                "  throw \"Routine run failed\"",
                "}",
                string.Empty,
                "$result.data.id",
                "$result.data.appliedOutputDeviceName",
            ]),
        ];

        internal static string GenerateQuickReferenceSection()
        {
            var builder = new StringBuilder();
            builder.AppendLine("## Quick Reference");
            builder.AppendLine();
            builder.AppendLine("Common commands by task:");
            builder.AppendLine();
            builder.AppendLine("```powershell");

            for (int index = 0; index < QuickReferenceGroups.Length; index++)
            {
                QuickReferenceGroup group = QuickReferenceGroups[index];
                builder.AppendLine($"# {group.Heading}");
                foreach (string command in group.Commands)
                {
                    builder.AppendLine(command);
                }

                if (index < QuickReferenceGroups.Length - 1)
                {
                    builder.AppendLine();
                }
            }

            builder.AppendLine("```");
            builder.AppendLine();
            return builder.ToString().TrimEnd();
        }

        internal static string GenerateAutomationRecipesSection()
        {
            var builder = new StringBuilder();
            builder.AppendLine("## Common Automation Recipes");
            builder.AppendLine();
            builder.AppendLine("These examples are intentionally short end-to-end flows you can paste into a shell and adapt.");
            builder.AppendLine();

            for (int index = 0; index < AutomationRecipes.Length; index++)
            {
                AutomationRecipe recipe = AutomationRecipes[index];
                builder.AppendLine($"### {recipe.Title}");
                builder.AppendLine();
                builder.AppendLine("```powershell");
                foreach (string line in recipe.Lines)
                {
                    builder.AppendLine(line);
                }
                builder.AppendLine("```");

                if (index < AutomationRecipes.Length - 1)
                {
                    builder.AppendLine();
                }
            }

            return builder.ToString().TrimEnd();
        }

        internal static string GenerateHelpTopicsSection()
        {
            var builder = new StringBuilder();
            builder.AppendLine("## Help Topics");
            builder.AppendLine();
            builder.AppendLine("Use either `AudioPilot.Cli.exe help <topic>` or `AudioPilot.Cli.exe <topic> help` for grouped command help.");
            builder.AppendLine("For core commands, `help status`, `status help` and `help core` all display the same page.");
            builder.AppendLine("The [command reference](#commands) lists the full syntax. The notes below explain each topic's behavior.");
            builder.AppendLine();

            foreach (string topic in CliCommandHelpMetadata.Topics)
            {
                builder.AppendLine($"### {topic}");
                builder.AppendLine();
                builder.AppendLine($"`AudioPilot.Cli.exe help {topic}` or `AudioPilot.Cli.exe {topic} help`.");

                IReadOnlyList<string> notes = GetTopicNotes(topic);
                foreach (string note in notes)
                {
                    builder.AppendLine();
                    AppendWrappedNote(builder, note);
                }

                builder.AppendLine();
            }

            return builder.ToString().TrimEnd();
        }

        internal static string GenerateCommandsSection()
        {
            var builder = new StringBuilder();
            builder.AppendLine("## Commands");
            builder.AppendLine();

            AppendCommandGroup(
                builder,
                "UI And Lifecycle Commands",
                [
                    .. GetTopicUsageLines("completion"),
                    "AudioPilot.Cli.exe show",
                    "AudioPilot.Cli.exe hide",
                    "AudioPilot.Cli.exe exit [--json]",
                    .. GetTopicUsageLines("window"),
                    .. GetTopicUsageLines("update"),
                    .. GetTopicUsageLines("startup"),
                    $"AudioPilot.Cli.exe help [{CliCommandHelpMetadata.HelpTopicListForUsage}]",
                    "AudioPilot.Cli.exe version",
                ]);

            builder.AppendLine();
            builder.AppendLine("Grouped help is also available as `<topic> help`, for example `AudioPilot.Cli.exe diagnostics help` or");
            builder.AppendLine("`AudioPilot.Cli.exe volume help`.");
            builder.AppendLine("When a help topic or grouped subcommand is close to a known value, text-mode parse errors also include a");
            builder.AppendLine("`Did you mean ...?` suggestion.");
            builder.AppendLine();

            AppendCommandGroup(
                builder,
                "Switching, Refresh, And Direct Control",
                [
                    .. GetTopicUsageLines("switch"),
                    .. GetTopicUsageLines("wait"),
                    "AudioPilot.Cli.exe refresh [--json]",
                    .. GetTopicUsageLines("diagnostics"),
                    .. GetTopicUsageLines("browser"),
                    .. GetTopicUsageLines("media"),
                    .. GetTopicUsageLines("mute"),
                    .. GetTopicUsageLines("listen"),
                    .. GetTopicUsageLines("volume"),
                    .. GetTopicUsageLines("audio"),
                    .. GetTopicUsageLines("mix"),
                    .. GetTopicUsageLines("target"),
                    .. GetTopicUsageLines("open"),
                    .. GetTopicUsageLines("app"),
                ]);

            builder.AppendLine();
            AppendCommandGroup(builder, "Routine Commands", GetTopicUsageLines("routine"));
            builder.AppendLine();
            AppendCommandGroup(
                builder,
                "Status, Config, And Runtime Commands",
                [
                    .. GetTopicUsageLines("core").Where(line => line.StartsWith("AudioPilot.Cli.exe status ", StringComparison.Ordinal)),
                    .. GetTopicUsageLines("watch"),
                    .. GetTopicUsageLines("config"),
                    .. GetTopicUsageLines("runtime"),
                    .. GetTopicUsageLines("network"),
                ]);
            builder.AppendLine();
            AppendCommandGroup(
                builder,
                "Device And Cycle Commands",
                [
                    .. GetTopicUsageLines("devices"),
                    .. GetTopicUsageLines("references"),
                    .. GetTopicUsageLines("fallback"),
                    .. GetTopicUsageLines("cycle"),
                ]);

            return builder.ToString().TrimEnd();
        }

        private static void AppendWrappedNote(StringBuilder builder, string note)
        {
            const int lineLength = 120;
            while (note.Length > lineLength)
            {
                int boundary = note.LastIndexOf(' ', lineLength);
                if (boundary <= 0) break;
                builder.AppendLine(note[..boundary]);
                note = note[(boundary + 1)..];
            }
            builder.AppendLine(note);
        }

        private static void AppendCommandGroup(StringBuilder builder, string heading, IReadOnlyList<string> usageLines)
        {
            builder.AppendLine($"### {heading}");
            builder.AppendLine();
            builder.AppendLine("```powershell");
            foreach (string usageLine in usageLines)
            {
                builder.AppendLine(usageLine);
            }
            builder.AppendLine("```");
        }

        private static IReadOnlyList<string> GetTopicUsageLines(string topic)
        {
            return CliCommandHelpMetadata.TryGetUsageLinesForTopic(topic, out IReadOnlyList<string>? usageLines)
                ? usageLines!
                : throw new InvalidOperationException($"Missing CLI usage metadata for topic '{topic}'.");
        }

        private static IReadOnlyList<string> GetTopicNotes(string topic)
        {
            return CliCommandHelpMetadata.TryGetNotesForTopic(topic, out IReadOnlyList<string>? notes)
                ? notes!
                : throw new InvalidOperationException($"Missing CLI notes metadata for topic '{topic}'.");
        }

    }
}
