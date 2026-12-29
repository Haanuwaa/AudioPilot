using System.IO;
using AudioPilot.UpdateProtocol;

namespace AudioPilot.Services.UI;

internal sealed class StreamDeckSetup(string local, string root, string? environmentOverride)
{
    internal sealed record State(string Message, string Path, bool CanLink = false, bool CanUndo = false);
    private const string Cli = "AudioPilot.Cli.exe";
    private static readonly State Unavailable = new("Deck_Unavailable", "");
    private string LinkFile => Path.Combine(local, "AudioPilot.StreamDeck", "cli.txt");

    // Never search PATH or modify the user's environment. A moved portable copy
    // is disconnected until the user explicitly removes the previous selection.
    internal State Read()
    {
        // Neither a virtualized link nor a versioned package path is usable by the external plugin.
        if (AppDataPaths.IsPackagedDeployment()) return Unavailable;
        try
        {
            if (!string.IsNullOrEmpty(environmentOverride)) return new("Deck_Override", "");
            if (!IsLocal(local) || UpdatePathSecurity.HasRedirectedAncestor(LinkFile)) return Unavailable;
            var file = new FileInfo(LinkFile);
            if (file.Exists)
            {
                string selected = file.Length <= 32768 ? File.ReadAllText(LinkFile) : "";
                if (!IsLocal(selected) || !string.Equals(Path.GetFileName(selected), Cli, StringComparison.OrdinalIgnoreCase))
                    return new("Deck_Unavailable", "", CanUndo: true);
                return new(Usable(selected) ? "Deck_Selected" : "Deck_Unavailable", selected, CanUndo: true);
            }
            string? workspace = PortableLayout.GetWorkspaceRoot(root);
            string path = Path.Combine(workspace == null ? root : Path.GetDirectoryName(workspace)!, Cli);
            if (!Usable(path)) return Unavailable;
            return string.Equals(path, Path.Combine(local, "AudioPilot", Cli), StringComparison.OrdinalIgnoreCase)
                ? new("Deck_Default", path) : new("Deck_Custom", path, CanLink: true);
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or ArgumentException or InvalidDataException or System.Text.Json.JsonException) { return Unavailable; }
    }

    internal State Change(State shown, bool link)
    {
        try
        {
            var current = Read();
            if (shown != current || !(link ? current.CanLink : current.CanUndo)) return current;
            if (link)
            {
                string directory = Path.GetDirectoryName(LinkFile)!;
                Directory.CreateDirectory(directory);
                if (UpdatePathSecurity.HasRedirectedAncestor(directory)) return Unavailable;
                string temporary = Path.Combine(directory, Path.GetRandomFileName());
                try
                {
                    File.WriteAllText(temporary, current.Path);
                    File.Move(temporary, LinkFile);
                }
                finally { File.Delete(temporary); }
            }
            else File.Delete(LinkFile);
            return Read();
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException) { return Unavailable; }
    }

    private static bool Usable(string path) => IsLocal(path) && File.Exists(path) && !UpdatePathSecurity.HasRedirectedAncestor(path);
    private static bool IsLocal(string path) => path.Length > 3 && char.IsAsciiLetter(path[0]) && path[1..3] == @":\" &&
        path.AsSpan(2).IndexOfAny(":\r\n\0") < 0 && Path.GetFullPath(path) == path;
}
