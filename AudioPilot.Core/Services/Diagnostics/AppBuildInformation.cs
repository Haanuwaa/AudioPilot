using System.Reflection;
using System.Runtime.InteropServices;
using AudioPilot.Localization;

namespace AudioPilot.Services.Diagnostics;

/// <summary>Process-wide application and runtime identity shared by Diagnostics and support bundles; contains no user paths or settings.</summary>
internal sealed record AppBuildInformation(
    string Version,
    string InformationalVersion,
    string? Revision,
    string Configuration,
    string OperatingSystem,
    string OSArchitecture,
    string ProcessArchitecture,
    string Framework,
    string Deployment = "Not recorded")
{
    internal static AppBuildInformation Current { get; } = Capture();

    internal IReadOnlyList<KeyValuePair<string, string>> GetAboutSummaryRows(LocalizationService? language = null)
    {
        var localization = language ?? LocalizationService.English;
        string shortCommit = Revision is { Length: > 7 } ? Revision[..7] : (Revision ?? localization["Diag_NotRecorded"]);
        string deploymentSummary = $"{AppMessages.Translate(Deployment, localization)} ({ProcessArchitecture.ToLowerInvariant()})";
        return
        [
            new(localization["BuildInfo_Commit"], shortCommit),
            new(localization["Ui_Deployment"], deploymentSummary),
            new(localization["BuildInfo_BuildConfiguration"], AppMessages.Translate(Configuration, localization)),
            new(localization["BuildInfo_NETRuntime"], Framework),
        ];
    }

    internal IReadOnlyList<KeyValuePair<string, string>> GetDisplayRows(LocalizationService? language = null)
    {
        var localization = language ?? LocalizationService.English;
        return
        [
        new(localization["BuildInfo_Version"], Version),
        new(localization["BuildInfo_RecordedRevision"], Revision ?? localization["Diag_NotRecorded"]),
        new(localization["BuildInfo_BuildConfiguration"], AppMessages.Translate(Configuration, localization)),
        new(localization["Ui_Deployment"], AppMessages.Translate(Deployment, localization)),
        new(localization["BuildInfo_AppArchitecture"], ProcessArchitecture.ToLowerInvariant()),
        new(localization["BuildInfo_OSArchitecture"], OSArchitecture.ToLowerInvariant()),
        new(localization["BuildInfo_NETRuntime"], Framework),
        new(localization["BuildInfo_WindowsVersion"], OperatingSystem),
        ];
    }

    internal string ToDisplayText() => "AudioPilot build information" + Environment.NewLine
        + string.Join(Environment.NewLine, GetDisplayRows().Select(static row => $"{row.Key}: {row.Value}"));

    private static AppBuildInformation Capture()
    {
        Assembly assembly = typeof(AppBuildInformation).Assembly;
        string informational = assembly.GetCustomAttribute<AssemblyInformationalVersionAttribute>()?.InformationalVersion
            ?? assembly.GetName().Version?.ToString(3) ?? "Unknown";
        string[] parts = informational.Split('+', 2);
        string? revision = parts.Length == 2 && parts[1].Length is >= 7 and <= 64 && parts[1].All(char.IsAsciiHexDigit)
            ? parts[1] : null;
        string deployment = AppDataPaths.IsPackagedDeployment() ? "MSIX" : ReadDeploymentType(Assembly.GetEntryAssembly())
            ?? ReadDeploymentType(assembly)
            ?? "Not recorded";
        return new(parts[0], informational, revision,
            assembly.GetCustomAttribute<AssemblyConfigurationAttribute>()?.Configuration ?? "Not recorded",
            RuntimeInformation.OSDescription, RuntimeInformation.OSArchitecture.ToString(),
            RuntimeInformation.ProcessArchitecture.ToString(), RuntimeInformation.FrameworkDescription,
            deployment);
    }

    private static string? ReadDeploymentType(Assembly? assembly) =>
        assembly?.GetCustomAttributes<AssemblyMetadataAttribute>()
            .FirstOrDefault(static item => item.Key == "DeploymentType")?.Value;
}
