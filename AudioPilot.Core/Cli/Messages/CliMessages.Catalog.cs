using System.Globalization;
using System.Resources;

namespace AudioPilot.Cli;

internal static partial class CliMessages
{
    private static readonly ResourceManager Resources = new("AudioPilot.Cli.Messages.CliDiagnostics", typeof(CliMessages).Assembly);

    private static string Get(string key) => Resources.GetString(key, CultureInfo.GetCultureInfo(CliLanguage.Code)) ?? key;

    internal static string Usage => Get(nameof(Usage));
    internal static string More => Get(nameof(More));
    internal static string UnknownCommand => Get(nameof(UnknownCommand));
    internal static string UnknownOption => Get(nameof(UnknownOption));
    internal static string UnknownKey => Get(nameof(UnknownKey));
    internal static string Suggest => Get(nameof(Suggest));
    internal static string Duplicate => Get(nameof(Duplicate));
    internal static string MissingCommand => Get(nameof(MissingCommand));
    internal static string Missing => Get(nameof(Missing));
    internal static string Extra => Get(nameof(Extra));
    internal static string Invalid => Get(nameof(Invalid));
    internal static string BadCommand => Get(nameof(BadCommand));
    internal static string Allowed => Get(nameof(Allowed));
    internal static string Integer => Get(nameof(Integer));
    internal static string Positive => Get(nameof(Positive));
    internal static string One => Get(nameof(One));
    internal static string Requires => Get(nameof(Requires));
    internal static string Unsupported => Get(nameof(Unsupported));
    internal static string Failed => Get(nameof(Failed));
    internal static string Unexpected => Get(nameof(Unexpected));
    internal static string Start => Get(nameof(Start));
    internal static string Disconnected => Get(nameof(Disconnected));
    internal static string Unresponsive => Get(nameof(Unresponsive));
    internal static string Uncertain => Get(nameof(Uncertain));
    internal static string NotSent => Get(nameof(NotSent));
    internal static string NotReady => Get(nameof(NotReady));
    internal static string Protocol => Get(nameof(Protocol));
    internal static string BadReply => Get(nameof(BadReply));
    internal static string Session => Get(nameof(Session));
    internal static string Denied => Get(nameof(Denied));
    internal static string File => Get(nameof(File));
    internal static string InvalidConfig => Get(nameof(InvalidConfig));
    internal static string Platform => Get(nameof(Platform));
    internal static string Blocked => Get(nameof(Blocked));
    internal static string NotFound => Get(nameof(NotFound));
    internal static string Ambiguous => Get(nameof(Ambiguous));
    internal static string Changed => Get(nameof(Changed));
    internal static string Updated => Get(nameof(Updated));
    internal static string Reset => Get(nameof(Reset));
    internal static string Opened => Get(nameof(Opened));
    internal static string Imported => Get(nameof(Imported));
    internal static string Exported => Get(nameof(Exported));
    internal static string Preview => Get(nameof(Preview));
    internal static string NoChanges => Get(nameof(NoChanges));
    internal static string ActiveOnly => Get(nameof(ActiveOnly));
    internal static string IncludeIdle => Get(nameof(IncludeIdle));
    internal static string ActiveOn => Get(nameof(ActiveOn));
    internal static string Shared => Get(nameof(Shared));
    internal static string Sessions => Get(nameof(Sessions));
    internal static string RecordingSessions => Get(nameof(RecordingSessions));
    internal static string NoSessions => Get(nameof(NoSessions));
    internal static string Incomplete => Get(nameof(Incomplete));
    internal static string Partial => Get(nameof(Partial));
    internal static string ActiveProcesses => Get(nameof(ActiveProcesses));
    internal static string SavedAudio => Get(nameof(SavedAudio));
    internal static string Rejected => Get(nameof(Rejected));
    internal static string Accepted => Get(nameof(Accepted));
    internal static string Confirmed => Get(nameof(Confirmed));
    internal static string Playing => Get(nameof(Playing));
    internal static string Already => Get(nameof(Already));
    internal static string Busy => Get(nameof(Busy));
    internal static string OutputLost => Get(nameof(OutputLost));
    internal static string TooLarge => Get(nameof(TooLarge));
    internal static string Bundle => Get(nameof(Bundle));
    internal static string SwitchFailure => Get(nameof(SwitchFailure));
    internal static string ProcessName => Get(nameof(ProcessName));
}
