using System.Globalization;
using AudioPilot.Models;

namespace AudioPilot.Cli
{
    public static partial class CliOutputFormatter
    {
        internal static double NormalizeJsonPercent(float percent)
        {
            if (!float.IsFinite(percent))
            {
                return 0d;
            }

            double rounded = Math.Round(Math.Clamp(percent, 0f, 100f), 3);
            return rounded == 0d ? 0d : rounded;
        }

        internal static string FormatVolumeAdjustment(string kind, float previousPercent, float percent, bool muted, bool jsonOutput, string? deviceId, bool redactOutput)
        {
            return jsonOutput
                ? SerializeCliJson(new
                {
                    Success = true,
                    Kind = kind,
                    DeviceId = FormatOptionalDeviceId(deviceId, redactOutput),
                    PreviousPercent = NormalizeJsonPercent(previousPercent),
                    Percent = NormalizeJsonPercent(percent),
                    Muted = muted,
                    DiagCode = "volume-adjust-success",
                })
                : FormatVolumeResult(kind, percent, muted, false, "volume-adjust-success", deviceId, redactOutput);
        }

        public static string FormatMuteStatus(string target, bool enabled, bool jsonOutput)
        {
            string diagCode = GetMuteStatusDiagCode(target);

            if (jsonOutput)
            {
                return SerializeCliJson(new
                {
                    Success = true,
                    Target = target,
                    Enabled = enabled,
                    DiagCode = diagCode,
                });
            }

            return $"[diag-code:{diagCode}] {GetMuteStatusLabel(target)} {(enabled ? Ui("enabled", "Ui_Enabled") : Ui("disabled", "Ui_Disabled"))}.";
        }

        public static string FormatVolumeResult(string kind, float percent, bool muted, bool jsonOutput, string diagCode, string? deviceId = null, bool redactOutput = false)
        {
            deviceId = FormatOptionalDeviceId(deviceId, redactOutput);
            double displayedPercent = NormalizeJsonPercent(percent);

            if (jsonOutput)
            {
                return SerializeCliJson(new
                {
                    Success = true,
                    Kind = kind,
                    DeviceId = deviceId,
                    Percent = displayedPercent,
                    Muted = muted,
                    DiagCode = diagCode,
                });
            }

            string textPercent = VolumePercent.Format(percent, CultureInfo.InvariantCulture);
            string state = muted ? Ui("muted", "Overlay_Muted") : Ui("unmuted", "Overlay_Unmuted");
            string device = string.IsNullOrWhiteSpace(deviceId) ? string.Empty :
                Localized ? $" · {CliLanguage.Localization["Manage_OneDevice"]}: '{deviceId}'" : $" for device '{deviceId}'";
            return $"[diag-code:{diagCode}] {GetVolumeLabel(kind)} {textPercent}% ({state}){device}.";

        }

        public static string FormatVolumeError(string kind, string diagCode, string message, bool jsonOutput, string? deviceId = null, bool redactOutput = false)
        {
            deviceId = FormatOptionalDeviceId(deviceId, redactOutput);
            if (redactOutput)
            {
                message = RedactWarnings([message], redactOutput)[0];
            }

            return FormatCommandError(new { Kind = kind, DeviceId = deviceId }, 3, diagCode, message, jsonOutput);
        }
    }
}
