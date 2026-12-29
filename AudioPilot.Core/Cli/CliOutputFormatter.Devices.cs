using System.Text;
using AudioPilot.Models;

namespace AudioPilot.Cli
{
    public static partial class CliOutputFormatter
    {
        public static string FormatSwitchPreview(string kind, string? currentDeviceId, CycleDevice target, bool jsonOutput, bool redactOutput)
        {
            string targetId = FormatDeviceId(target.Id, redactOutput);
            string targetName = FormatDeviceName(target.Name, redactOutput);
            return jsonOutput
                ? SerializeCliJson(new
                {
                    Kind = kind,
                    DryRun = true,
                    CurrentDeviceId = FormatOptionalDeviceId(currentDeviceId, redactOutput),
                    TargetDeviceId = targetId,
                    TargetDeviceName = targetName,
                    DiagCode = "switch-dry-run",
                })
                : Localized ? $"[diag-code:switch-dry-run] {Result("Preview")} · {Direction(kind)}: '{targetName}' ({targetId})."
                : $"[diag-code:switch-dry-run] {kind} switch would target '{targetName}' ({targetId}).";
        }

        public static string FormatDeviceWaitResult(string deviceId, bool found, string scope, long elapsedMs, int timeoutMs, bool jsonOutput, bool redactOutput)
        {
            string displayDeviceId = FormatDeviceId(deviceId, redactOutput);
            if (found)
            {
                return jsonOutput
                    ? SerializeCliJson(new { DeviceId = displayDeviceId, Found = true, Scope = scope, ElapsedMs = elapsedMs, DiagCode = "wait-device-found" })
                    : Localized ? $"[diag-code:wait-device-found] {CliLanguage.Localization["Picker_Available"]}: '{displayDeviceId}'."
                    : $"[diag-code:wait-device-found] Device '{displayDeviceId}' is available.";
            }

            string timeoutMessage = !jsonOutput && Localized
                ? $"{Result("Timeout")}: '{displayDeviceId}' ({timeoutMs} ms)."
                : $"Timed out waiting for device '{displayDeviceId}' after {timeoutMs}ms.";
            return jsonOutput
                ? SerializeCliErrorJson(
                    new { DeviceId = displayDeviceId, Found = false, Scope = scope, ElapsedMs = elapsedMs, TimeoutMs = timeoutMs, DiagCode = "wait-device-timeout" },
                    5,
                    "wait-device-timeout",
                    timeoutMessage)
                : $"[diag-code:wait-device-timeout] {timeoutMessage}";
        }

        public static string FormatDeviceList(string kind, IReadOnlyList<CycleDevice> devices, bool jsonOutput, bool redactOutput = false)
        {
            var items = new List<CliDeviceItem>(devices.Count);
            for (int index = 0; index < devices.Count; index++)
            {
                var device = devices[index];
                items.Add(new CliDeviceItem(FormatDeviceId(device.Id, redactOutput), FormatDeviceName(device.Name, redactOutput)));
            }

            items.Sort(static (left, right) =>
            {
                int byName = StringComparer.OrdinalIgnoreCase.Compare(left.Name, right.Name);
                if (byName != 0)
                {
                    return byName;
                }

                return StringComparer.OrdinalIgnoreCase.Compare(left.Id, right.Id);
            });

            if (jsonOutput)
            {
                return SerializeCliJson(new CliDeviceListSnapshot(kind, items));
            }

            if (items.Count == 0)
            {
                return Localized ? $"{Direction(kind)}: {CliLanguage.Localization["Update_None"]}"
                    : $"No active {kind} devices found.";
            }

            var builder = new StringBuilder();
            for (int index = 0; index < items.Count; index++)
            {
                builder.Append(index + 1);
                builder.Append(". ");
                builder.AppendLine(items[index].Name);
            }

            return builder.ToString().TrimEnd();
        }

        public static string FormatMidiPortList(
            IReadOnlyList<string> portNames,
            IReadOnlyList<string>? includedPorts,
            IReadOnlyList<string>? excludedPorts,
            bool jsonOutput,
            bool redactOutput = false)
        {
            List<string> normalizedIncluded = MidiPortFilter.NormalizePatterns(includedPorts);
            List<string> normalizedExcluded = MidiPortFilter.NormalizePatterns(excludedPorts);
            var items = new List<object>(portNames.Count);
            var displayRows = new List<(int Index, string Name, bool Allowed)>(portNames.Count);

            for (int index = 0; index < portNames.Count; index++)
            {
                string rawName = portNames[index];
                bool allowed = MidiPortFilter.ShouldOpenPort(rawName, normalizedIncluded, normalizedExcluded);
                string displayName = FormatDeviceName(rawName, redactOutput);
                displayRows.Add((index + 1, displayName, allowed));
                items.Add(new
                {
                    Index = index + 1,
                    Name = displayName,
                    Allowed = allowed,
                });
            }

            if (jsonOutput)
            {
                return SerializeCliJson(new
                {
                    Kind = "midi",
                    Ports = items,
                    IncludedPorts = redactOutput ? RedactDeviceNames(normalizedIncluded, redactOutput: true) : normalizedIncluded,
                    ExcludedPorts = redactOutput ? RedactDeviceNames(normalizedExcluded, redactOutput: true) : normalizedExcluded,
                });
            }

            if (displayRows.Count == 0)
            {
                return Ui("No active MIDI input ports found.", "Ui_MidiNoPortsDetected");
            }

            var builder = new StringBuilder();
            for (int index = 0; index < displayRows.Count; index++)
            {
                var row = displayRows[index];
                builder.Append(row.Index);
                builder.Append(". ");
                builder.Append(row.Name);
                if (!row.Allowed)
                {
                    builder.Append(" (").Append(Ui("filtered", "Ui_MidiPortFilteredTag")).Append(')');
                }

                builder.AppendLine();
            }

            return builder.ToString().TrimEnd();
        }

        public static string FormatDeviceGetResult(string kind, CycleDevice device, bool jsonOutput, bool redactOutput = false)
        {
            string name = FormatDeviceName(device.Name, redactOutput);
            if (jsonOutput)
            {
                return SerializeCliJson(new
                {
                    Kind = kind,
                    Device = new CliDeviceItem(FormatDeviceId(device.Id, redactOutput), name),
                    DiagCode = "device-get-success",
                });
            }

            return $"[diag-code:device-get-success] {(Localized ? Direction(kind) : kind + " device")} '{name}' ({FormatDeviceId(device.Id, redactOutput)}).";
        }

        public static string FormatDeviceGetError(string kind, string diagCode, string message, bool jsonOutput, bool redactOutput = false)
        {
            string formattedMessage = redactOutput ? RedactWarnings([message], redactOutput)[0] : message;
            return FormatCommandError(new { Kind = kind }, 5, diagCode, formattedMessage, jsonOutput);
        }

        public static string FormatDeviceFindResult(string kind, string query, IReadOnlyList<CycleDevice> devices, bool jsonOutput, bool redactOutput = false)
        {
            var items = new List<CliDeviceItem>(devices.Count);
            for (int index = 0; index < devices.Count; index++)
            {
                items.Add(new CliDeviceItem(FormatDeviceId(devices[index].Id, redactOutput), FormatDeviceName(devices[index].Name, redactOutput)));
            }

            string formattedQuery = FormatDeviceName(query, redactOutput);
            if (jsonOutput)
            {
                if (items.Count == 0)
                {
                    return SerializeCliErrorJson(
                        new
                        {
                            Kind = kind,
                            Query = formattedQuery,
                            Devices = items,
                            DiagCode = "device-find-none",
                        },
                        5,
                        "device-find-none",
                        $"No {kind} devices matched '{formattedQuery}'.");
                }

                return SerializeCliJson(new
                {
                    Kind = kind,
                    Query = formattedQuery,
                    Devices = items,
                    DiagCode = "device-find-success",
                });
            }

            if (items.Count == 0)
            {
                return Localized ? $"[diag-code:device-find-none] {Direction(kind)} · {CliLanguage.Localization["Settings_FindNoMatches"]}: '{formattedQuery}'."
                    : $"[diag-code:device-find-none] No {kind} devices matched '{formattedQuery}'.";
            }

            var builder = new StringBuilder();
            string heading = Localized ? $"{Direction(kind)} · {Result("Matches")}: " : $"Matching {kind} devices for ";
            builder.Append("[diag-code:device-find-success] ").Append(heading).Append('\'').Append(formattedQuery).AppendLine("':");

            for (int index = 0; index < items.Count; index++)
            {
                builder.Append(index + 1);
                builder.Append(". ");
                builder.Append(items[index].Name);
                builder.Append(" (");
                builder.Append(items[index].Id);
                builder.AppendLine(")");
            }

            return builder.ToString().TrimEnd();
        }

        public static string FormatCycleList(string kind, IReadOnlyList<CycleDevice> cycleDevices, bool jsonOutput, bool redactOutput = false)
        {
            bool isOutput = string.Equals(kind, "output", StringComparison.OrdinalIgnoreCase);
            var cycle = new List<CliCycleItem>(cycleDevices.Count);
            for (int index = 0; index < cycleDevices.Count; index++)
            {
                var device = cycleDevices[index];
                decimal? maxCap = isOutput ? OutputVolumeCapPolicy.NormalizeCap(device.MaxVolumePercent) : null;
                int? balance = isOutput ? OutputStereoBalancePolicy.NormalizeBalance(device.StereoBalancePercent) : null;
                cycle.Add(new CliCycleItem(index + 1, FormatDeviceId(device.Id, redactOutput), FormatDeviceName(device.Name, redactOutput), maxCap, balance));
            }

            if (jsonOutput)
            {
                return SerializeCliJson(new CliCycleSnapshot(kind, cycle));
            }

            if (cycle.Count == 0)
            {
                return Localized ? $"{Cycle(kind)}: {CliLanguage.Localization["Update_None"]}"
                    : $"No configured {kind} cycle devices.";
            }

            var builder = new StringBuilder();
            foreach (var item in cycle)
            {
                builder.Append(item.Order);
                builder.Append(". ");
                builder.Append(item.Name);
                string policySuffix = FormatCyclePolicySuffix(item.MaxVolumePercent, item.StereoBalancePercent);
                if (policySuffix.Length > 0)
                {
                    builder.Append(' ');
                    builder.Append(policySuffix);
                }

                builder.AppendLine();
            }

            return builder.ToString().TrimEnd();
        }

        private static string FormatCyclePolicySuffix(decimal? maxVolumePercent, int? stereoBalancePercent)
        {
            if (!maxVolumePercent.HasValue && !stereoBalancePercent.HasValue)
            {
                return string.Empty;
            }

            List<string> parts = [];
            if (maxVolumePercent is decimal cap)
            {
                parts.Add(CliLanguage.Localization.FormatKey("Device_VolumeCapBadge", VolumePercent.Format(cap, System.Globalization.CultureInfo.InvariantCulture)));
            }

            if (stereoBalancePercent is int balance && balance != 0)
            {
                parts.Add(CliLanguage.Localization.FormatKey(balance < 0 ? "Device_StereoBalanceLeftBadge" : "Device_StereoBalanceRightBadge", Math.Abs(balance)));
            }

            return parts.Count > 0 ? $"({string.Join(", ", parts)})" : string.Empty;
        }

        public static string FormatCycleValidation(
            string kind,
            IReadOnlyList<string> duplicateDeviceNames,
            IReadOnlyList<string> disconnectedDeviceNames,
            bool jsonOutput,
            bool redactOutput = false)
        {
            var snapshot = new CliCycleValidationSnapshot(
                kind,
                RedactDeviceNames(duplicateDeviceNames, redactOutput),
                RedactDeviceNames(disconnectedDeviceNames, redactOutput),
                duplicateDeviceNames.Count == 0 && disconnectedDeviceNames.Count == 0);

            if (jsonOutput)
            {
                return snapshot.IsValid
                    ? SerializeCliJson(snapshot)
                    : SerializeCliErrorJson(snapshot, 5, "cycle-validation-failed", $"{kind} cycle has issues.");
            }

            if (snapshot.IsValid)
            {
                return Localized ? $"{Cycle(kind)}: {Result("Valid")}."
                    : $"{kind} cycle is valid.";
            }

            var lines = new List<string> { Localized ? $"{Cycle(kind)}: {CliLanguage.Localization["Enum_LogLevel_Error"]}:" : $"{kind} cycle has issues:" };
            if (snapshot.DuplicateDeviceNames.Count > 0)
            {
                lines.Add($"- {Result("Duplicates")}: {string.Join(", ", snapshot.DuplicateDeviceNames)}");
            }

            if (snapshot.DisconnectedDeviceNames.Count > 0)
            {
                lines.Add($"- {Result("Disconnected")}: {string.Join(", ", snapshot.DisconnectedDeviceNames)}");
            }

            return string.Join(Environment.NewLine, lines);
        }

        public static string FormatCycleTest(
            string kind,
            int configuredCount,
            int connectedConfiguredCount,
            bool hasDefaultInputDevice,
            IReadOnlyList<string> reasons,
            bool jsonOutput,
            bool redactOutput = false)
        {
            bool canSwitch = reasons.Count == 0;
            var snapshot = new CliCycleTestSnapshot(
                kind,
                configuredCount,
                connectedConfiguredCount,
                hasDefaultInputDevice,
                canSwitch,
                redactOutput ? RedactQuotedLiteralList(reasons) : reasons);

            if (jsonOutput)
            {
                return snapshot.CanSwitch
                    ? SerializeCliJson(snapshot)
                    : SerializeCliErrorJson(snapshot, 5, "cycle-test-failed", $"{kind} cycle test failed: {string.Join(", ", snapshot.Reasons)}");
            }

            if (snapshot.CanSwitch)
            {
                return Localized ? $"{Cycle(kind)} · {Result("Test")}: {CliLanguage.Localization["Diag_Succeeded"]}."
                    : $"{kind} cycle test passed.";
            }

            return Localized ? $"{Cycle(kind)} · {Result("Test")}: {CliLanguage.Localization["Diag_Failed"]} · {string.Join(", ", snapshot.Reasons.Select(CliMessages.Localize))}"
                    : $"{kind} cycle test failed: {string.Join(", ", snapshot.Reasons)}";
        }

        public static string FormatCycleMutationResult(
            string kind,
            string action,
            string diagCode,
            IReadOnlyList<CycleDevice> cycleDevices,
            string? deviceId,
            string? deviceName,
            bool jsonOutput,
            bool redactOutput = false)
        {
            bool isOutput = string.Equals(kind, "output", StringComparison.OrdinalIgnoreCase);
            var cycle = new List<CliCycleItem>(cycleDevices.Count);
            for (int index = 0; index < cycleDevices.Count; index++)
            {
                var device = cycleDevices[index];
                decimal? maxCap = isOutput ? OutputVolumeCapPolicy.NormalizeCap(device.MaxVolumePercent) : null;
                int? balance = isOutput ? OutputStereoBalancePolicy.NormalizeBalance(device.StereoBalancePercent) : null;
                cycle.Add(new CliCycleItem(index + 1, FormatDeviceId(device.Id, redactOutput), FormatDeviceName(device.Name, redactOutput), maxCap, balance));
            }

            if (jsonOutput)
            {
                return SerializeCliJson(new
                {
                    Success = true,
                    Kind = kind,
                    Action = action,
                    DiagCode = diagCode,
                    DeviceId = FormatOptionalDeviceId(deviceId, redactOutput),
                    DeviceName = FormatOptionalDeviceName(deviceName, redactOutput),
                    Cycle = cycle,
                });
            }

            string actionText = Localized ? DescribeCycleChange(kind, action, deviceName, redactOutput) : action switch
            {
                "add" => $"Added '{FormatDeviceName(deviceName, redactOutput)}' to {kind} cycle.",
                "remove" => $"Removed '{FormatDeviceName(deviceName, redactOutput)}' from {kind} cycle.",
                "reorder" => $"Reordered {kind} cycle.",
                "set-cap" => $"Updated volume cap for '{FormatDeviceName(deviceName, redactOutput)}' in {kind} cycle.",
                "set-balance" => $"Updated stereo balance for '{FormatDeviceName(deviceName, redactOutput)}' in {kind} cycle.",
                _ => $"Updated {kind} cycle.",
            };

            return $"[diag-code:{diagCode}] {actionText}{Environment.NewLine}{FormatCycleList(kind, cycleDevices, jsonOutput: false, redactOutput)}";
        }

        private static string Direction(string kind) => kind switch
        {
            "output" => CliLanguage.Localization["Ui_OutputTarget"],
            "input" => CliLanguage.Localization["Ui_InputTarget"],
            _ => kind,
        };

        private static string Cycle(string kind) => kind switch
        {
            "output" => CliLanguage.Localization["Ui_OutputSwitchOrder"],
            "input" => CliLanguage.Localization["Ui_InputSwitchOrder"],
            _ => kind,
        };

        private static string DescribeCycleChange(string kind, string action, string? name, bool redact)
        {
            string change = action switch
            {
                "add" => Result("Added"),
                "remove" => Result("Removed"),
                "set-cap" => $"{Result("Updated")} · {Result("Cap")}",
                "set-balance" => $"{Result("Updated")} · {CliLanguage.Localization["Manage_StereoBalance"]}",
                _ => Result("Updated"),
            };
            return string.IsNullOrWhiteSpace(name) ? $"{Cycle(kind)}: {change}." : $"{Cycle(kind)}: {change} · '{FormatDeviceName(name, redact)}'.";
        }
    }
}
