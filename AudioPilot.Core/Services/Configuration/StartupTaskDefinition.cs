using System.Security.Principal;
using System.Xml;
using System.Xml.Linq;

namespace AudioPilot.Services.Configuration;

/// <summary>
/// Defines the interactive, normal-priority logon task used for earlier startup.
/// </summary>
internal static class StartupTaskDefinition
{
    private static readonly XNamespace TaskNamespace = "http://schemas.microsoft.com/windows/2004/02/mit/task";

    internal static string Create(string executablePath, string userSid, bool enabled = true) =>
        BuildTask(executablePath, userSid, enabled).ToString(SaveOptions.DisableFormatting);

    private static XElement BuildTask(string executablePath, string userSid, bool enabled)
    {
        XNamespace ns = TaskNamespace;
        return new XElement(ns + "Task", new XAttribute("version", "1.2"),
            new XElement(ns + "RegistrationInfo", new XElement(ns + "Description", "Starts AudioPilot shortly after this user signs in.")),
            new XElement(ns + "Triggers", new XElement(ns + "LogonTrigger",
                new XElement(ns + "Enabled", true), new XElement(ns + "UserId", userSid), new XElement(ns + "Delay", "PT0S"))),
            new XElement(ns + "Principals", new XElement(ns + "Principal", new XAttribute("id", "CurrentUser"),
                new XElement(ns + "UserId", userSid), new XElement(ns + "LogonType", "InteractiveToken"), new XElement(ns + "RunLevel", "LeastPrivilege"))),
            new XElement(ns + "Settings",
                new XElement(ns + "MultipleInstancesPolicy", "IgnoreNew"),
                new XElement(ns + "DisallowStartIfOnBatteries", false), new XElement(ns + "StopIfGoingOnBatteries", false),
                new XElement(ns + "StartWhenAvailable", false), new XElement(ns + "RunOnlyIfNetworkAvailable", false),
                new XElement(ns + "Enabled", enabled), new XElement(ns + "Hidden", false),
                new XElement(ns + "RunOnlyIfIdle", false), new XElement(ns + "WakeToRun", false),
                new XElement(ns + "ExecutionTimeLimit", "PT0S"), new XElement(ns + "Priority", 4)),
            new XElement(ns + "Actions", new XAttribute("Context", "CurrentUser"), new XElement(ns + "Exec",
                new XElement(ns + "Command", executablePath), new XElement(ns + "Arguments", "-startup"),
                new XElement(ns + "WorkingDirectory", Path.GetDirectoryName(executablePath)))));
    }

    private static bool IsEnabled(XElement task) =>
        ReadEnabled(task.Element(TaskNamespace + "Settings")?.Element(TaskNamespace + "Enabled"))
        && ReadEnabled(task.Element(TaskNamespace + "Triggers")?.Element(TaskNamespace + "LogonTrigger")?.Element(TaskNamespace + "Enabled"));

    private static bool ReadEnabled(XElement? element) => element == null || XmlConvert.ToBoolean(element.Value.Trim());

    internal static bool Matches(string? xml, string executablePath, string userSid, bool includeDisabled) =>
        Matches(xml, executablePath, userSid, includeDisabled, out _);

    internal static bool Matches(string? xml, string executablePath, string userSid, bool includeDisabled, out bool enabled)
    {
        enabled = false;
        if (xml == null)
        {
            return false;
        }

        XElement actual = Parse(xml);
        enabled = IsEnabled(actual);
        XElement expected = BuildTask(executablePath, userSid, enabled: true);
        XNamespace ns = TaskNamespace;
        if (actual.Name != expected.Name || (!includeDisabled && !enabled))
        {
            return false;
        }

        foreach (string section in new[] { "Triggers", "Principals", "Actions" })
        {
            XElement? actualSection = actual.Element(ns + section);
            XElement expectedSection = expected.Element(ns + section)!;
            if (actualSection == null || actualSection.Elements().Count() != 1)
            {
                return false;
            }

            XElement actualEntry = actualSection.Elements().Single();
            XElement expectedEntry = expectedSection.Elements().Single();
            if (actualEntry.Name != expectedEntry.Name)
            {
                return false;
            }

            foreach (XElement value in expectedEntry.Elements())
            {
                string name = value.Name.LocalName;
                string? actualValue = actualEntry.Element(value.Name)?.Value;
                if (name == "Enabled" && includeDisabled)
                {
                    continue;
                }
                if (name == "UserId")
                {
                    if (!IsSameUser(actualValue, userSid)) return false;
                    continue;
                }
                actualValue ??= name switch
                {
                    "Enabled" => "true",
                    "RunLevel" => "LeastPrivilege",
                    "Delay" => "PT0S",
                    _ => null,
                };
                StringComparison comparison = value.Name.LocalName is "Command" or "WorkingDirectory"
                    ? StringComparison.OrdinalIgnoreCase : StringComparison.Ordinal;
                if (!ValuesMatch(actualValue, value.Value, comparison))
                {
                    return false;
                }
            }

            if (section == "Triggers" && actualEntry.Elements().Any(element => element.Name.LocalName is "Repetition" or "StartBoundary" or "EndBoundary"))
            {
                return false;
            }

            if (section == "Triggers" && actualEntry.Element(ns + "ExecutionTimeLimit") is { } triggerLimit
                && XmlConvert.ToTimeSpan(triggerLimit.Value.Trim()) != TimeSpan.Zero)
            {
                return false;
            }
        }

        XElement? actualSettings = actual.Element(ns + "Settings");
        return expected.Element(ns + "Settings")!.Elements()
            .Where(element => element.Name.LocalName != "Enabled")
            .All(element => ValuesMatch(actualSettings?.Element(element.Name)?.Value ?? DefaultSettingValue(element.Name.LocalName), element.Value));
    }

    private static bool ValuesMatch(string? actual, string expected, StringComparison comparison = StringComparison.Ordinal) =>
        expected is "true" or "false"
            ? actual != null && XmlConvert.ToBoolean(actual.Trim()) == XmlConvert.ToBoolean(expected)
            : string.Equals(actual, expected, comparison);

    /// <summary>
    /// Task Scheduler omits schema defaults and resolves the logon trigger's SID to an account name on registration.
    /// Compare the effective values so a valid task does not get rewritten at every launch.
    /// </summary>
    private static string? DefaultSettingValue(string name) => name switch
    {
        "StartWhenAvailable" or "RunOnlyIfNetworkAvailable" or "Hidden" or "RunOnlyIfIdle" or "WakeToRun" => "false",
        "MultipleInstancesPolicy" => "IgnoreNew",
        _ => null,
    };

    private static bool IsSameUser(string? value, string userSid)
    {
        if (string.Equals(value, userSid, StringComparison.OrdinalIgnoreCase)) return true;
        if (string.IsNullOrWhiteSpace(value) || value.StartsWith("S-1-", StringComparison.OrdinalIgnoreCase)) return false;
        try
        {
            return new NTAccount(value).Translate(typeof(SecurityIdentifier)).Value == userSid;
        }
        catch (IdentityNotMappedException)
        {
            return false;
        }
    }

    private static XElement Parse(string xml)
    {
        using var reader = XmlReader.Create(new StringReader(xml), new XmlReaderSettings
        {
            DtdProcessing = DtdProcessing.Prohibit,
            XmlResolver = null,
            MaxCharactersInDocument = 128 * 1024,
        });
        return XElement.Load(reader);
    }
}
