using System.Globalization;
using AudioPilot.Services.Updates;
using AudioPilot.UpdateProtocol;

namespace AudioPilot.Cli;

public static partial class CliOutputFormatter
{
    internal static CliExecutionResult FormatUpdateControl(string operation, UpdaterControlReply control, bool jsonOutput)
    {
        if (control.Accepted)
        {
            return new(0, jsonOutput ? SerializeCliJson(control) : string.Format(CultureInfo.InvariantCulture,
                Result("UpdateAccepted"), operation, UpdatePhase(control.Phase)));
        }

        string code = control.Error ?? "update-command-rejected";
        string message = string.Format(CultureInfo.InvariantCulture,
            jsonOutput ? EnglishResult("UpdateRejected") : Result("UpdateRejected"),
            operation, jsonOutput ? control.Phase : UpdatePhase(control.Phase));
        return new(3, jsonOutput ? SerializeCliErrorJson(control, 3, code, message) : $"[diag-code:{code}] {message}");
    }

    internal static string FormatUpdateStatus(string installed, string releaseUrl, bool available,
        UpdateCheckSnapshot? snapshot, UpdaterControlReply? job, bool activeJob, string? jobError)
    {
        string uncheckedValue = Ui("not checked", "Update_NotChecked");
        string mode = !AppUpdateLauncher.IsAvailable ? Ui("disabled", "Update_Disabled")
            : UpdateClientPolicy.Current?.PublicUpdatesEnabled == true ? Ui("enabled, approval required", "Update_EnabledApprovalRequired")
            : Ui("opt-in", "Update_OptInHTTPSPilot");
        string download = Localized ? CliLanguage.Localization.FormatKey("Update_ManualDownloadsDetail", releaseUrl)
            : $"Manual release: {releaseUrl}";
        string text = $"{Ui("Installed", "Ui_Installed")}: {installed}\n{Result("UpdateLatest")}: {snapshot?.LatestVersion ?? uncheckedValue}\n" +
            $"{Ui("Release available", "Update_UpdateAvailable")}: {Flag(available)}\n{Result("UpdateIntegrated")}: {mode}\n" +
            $"{Result("UpdateLastCheck")}: {snapshot?.LastCheckedUtc?.ToString("u") ?? uncheckedValue}\n{download}";
        if (snapshot?.ErrorCode != null)
            text += $"\n{Ui("Check error", "Update_CouldNotCheckForUpdates")}: {snapshot.ErrorCode}";
        if (jobError != null)
            text += "\n" + Result("UpdateUnavailable");
        if (job != null)
        {
            string none = Ui("none", "Update_None");
            text += $"\n{Result(activeJob ? "UpdateActiveJob" : "UpdateLastJob")}: {UpdatePhase(job.Phase)}; " +
                $"{Ui("version", "BuildInfo_Version")}={job.Version ?? none}; {Result("UpdateBytes")}={job.Bytes}; {Result("Reason")}={job.Error ?? job.Reason ?? none}";
        }
        return text;
    }

    private static string UpdatePhase(string phase) => Localized ? CliLanguage.Localization["Enum_UpdateJobPhase_" + phase] : phase;
}
