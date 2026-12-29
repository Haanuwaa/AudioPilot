using System.Text;
using AudioPilot.Models;

namespace AudioPilot.Cli;

public static partial class CliOutputFormatter
{
    private sealed record FallbackDevice(string Id, string Name);
    private sealed record FallbackRole(string Role, FallbackDevice? Current, bool? Owned, string? LastAttempt);
    private sealed record FallbackDirection(bool Enabled, string State, string? GuardReason, int ConfiguredCount,
        FallbackDevice[]? Eligible, FallbackDevice? Preferred, FallbackRole[] Roles);

    internal static string FormatFallbackStatus(DeviceSwitchingSettings policy,
        DeviceFallbackCoordinator? monitor, bool jsonOutput, bool redactOutput)
    {
        var output = Describe(true, policy.Fallback.Output, policy.Output.CycleDevices, policy.Output.SwitchRoles);
        var input = Describe(false, policy.Fallback.Input, policy.Input.CycleDevices, policy.Input.SwitchRoles);
        if (jsonOutput)
            return SerializeCliJson(new
            {
                DesktopRunning = monitor != null,
                ReturnEnabled = policy.Fallback.ReturnOnReconnect,
                SkipRecording = policy.Fallback.SkipWhileRecording,
                policy.Fallback.IncludeCommunications,
                Output = output,
                Input = input,
            });

        var text = new StringBuilder(monitor == null
            ? Result("FallbackClosed")
            : Localized ? $"{CliLanguage.Localization["Priority_Title"]} ({Result("Settled")})"
            : "Automatic fallback (last settled device observation)");
        text.AppendLine().Append($"{Ui("Return", "Priority_Return")}: {Flag(policy.Fallback.ReturnOnReconnect)} | {Ui("Skip while recording", "Priority_Recording")}: {Flag(policy.Fallback.SkipWhileRecording)} | {Ui("Include communications", "Priority_Communications")}: {Flag(policy.Fallback.IncludeCommunications)}");
        Append(Ui("Output", "Common_Output"), output);
        Append(Ui("Input", "Common_Input"), input);
        return text.ToString();

        FallbackDirection Describe(bool playback, bool enabled, List<CycleDevice> order, List<string> configured)
        {
            var roles = AudioRoleConfiguration.GetFallbackRoles(configured, policy.Fallback.IncludeCommunications);
            var observation = enabled ? monitor?.CaptureStatus(playback) : null;
            var active = observation is { Suspended: false, Settling: false } ? observation.Active : null;
            FallbackDevice[]? eligible = active != null && observation?.Choices is { } choices
                ? [.. choices.OfType<CycleDevice>().Select(Device)] : null;
            string state = !enabled ? "disabled" : order.Count == 0 ? "empty" : roles.Length == 0 ? "no-roles"
                : observation == null ? "offline" : observation.Suspended ? "suspended" : observation.Settling ? "settling"
                : active == null ? "unavailable" : eligible is { Length: 0 } ? "no-match"
                : observation.GuardReason != null ? "guarded" : "monitoring";
            return new(enabled, state, observation?.GuardReason, order.Count, eligible, eligible?.FirstOrDefault(), [.. roles.Select(role =>
            {
                var observed = observation?.Roles.FirstOrDefault(item => item.Role == role);
                var current = observed?.Current is string id ? active?.GetValueOrDefault(id) : null;
                return new FallbackRole(role.ToString(), current == null ? null : Device(current),
                    current == null ? null : observed?.Owned, observed?.LastAttempt?.ToString().ToLowerInvariant());
            })]);
        }

        FallbackDevice Device(CycleDevice device) =>
            new(FormatDeviceId(device.Id, redactOutput), FormatDeviceName(device.Name, redactOutput));

        void Append(string label, FallbackDirection direction)
        {
            text.AppendLine().Append($"{label}: {direction.State} ({direction.ConfiguredCount}{(Localized ? string.Empty : " configured")})");
            if (!direction.Enabled) return;
            if (direction.GuardReason != null) text.Append($" | {Ui("Guard", "Diag_FallbackReason")}: {direction.GuardReason}");
            if (direction.Eligible is { Length: > 0 } devices)
                text.AppendLine().Append($"  {Result("Eligible")}: ").AppendJoin(" > ", devices.Select(Display));
            foreach (var role in direction.Roles)
            {
                text.AppendLine().Append($"  {role.Role}: ").Append(role.Current == null ? Ui("unknown", "Diag_Unknown") : Display(role.Current));
                if (role.Owned.HasValue) text.Append($" | {Result("Owned")}: {Flag(role.Owned.Value)}");
                if (role.LastAttempt != null) text.Append($" | {Result("LastAttempt")}: {role.LastAttempt}");
            }
        }

        static string Display(FallbackDevice device) => $"{device.Name} ({device.Id})";
    }
}
