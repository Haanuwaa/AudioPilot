using System.Text.Json;

namespace AudioPilot.UpdateProtocol;

public sealed record PortableLayoutDescriptor(int Schema, string DiagnosticId, bool Managed = false);

/// <summary>Recognizes only the explicitly isolated, versioned portable updater layout.</summary>
public static class PortableLayout
{
    public const string FileName = "portable-layout.json";
    public const string AppDirectoryName = "app";
    private static readonly JsonSerializerOptions Json = CreateJsonOptions();
    private static JsonSerializerOptions CreateJsonOptions()
    {
        var options = new JsonSerializerOptions { AllowDuplicateProperties = false };
        options.TypeInfoResolver = new UpdaterProtocolJsonContext(new JsonSerializerOptions(options));
        options.MakeReadOnly();
        return options;
    }

    public static string GetLaunchExecutable(string executable)
    {
        executable = Path.GetFullPath(executable);
        if (!Path.GetFileName(executable).Equals("AudioPilot.exe", StringComparison.OrdinalIgnoreCase)) return executable;
        string? data = GetDataRoot(Path.GetDirectoryName(executable)!, null);
        if (data == null) return executable;
        string launcher = Path.Combine(Path.GetDirectoryName(data)!, "AudioPilot.exe");
        if (!File.Exists(launcher)) throw new FileNotFoundException("The managed portable launcher is missing.", launcher);
        if (UpdatePathSecurity.IsReparsePoint(launcher)) throw new InvalidDataException("Redirected portable launcher.");
        return launcher;
    }

    public static string? GetDataRoot(string baseDirectory, string? diagnosticId)
    {
        var layout = FindLayout(baseDirectory, diagnosticId);
        if (layout == null) return null;
        string root = layout.Value.Workspace;
        string data = Path.Combine(layout.Value.Managed ? Path.GetDirectoryName(root)! : root, "data");
        if (UpdatePathSecurity.IsReparsePoint(data))
            throw new InvalidDataException("Redirected portable data.");
        return data;
    }

    public static string? GetWorkspaceRoot(string baseDirectory) => FindLayout(baseDirectory, null)?.Workspace;

    private static (string Workspace, bool Managed)? FindLayout(string baseDirectory, string? diagnosticId)
    {
        string generation = Path.TrimEndingDirectorySeparator(Path.GetFullPath(baseDirectory));
        string? versions = Path.GetDirectoryName(generation);
        if (versions == null || Path.GetFileName(versions) != "versions") return null;
        string root = Path.GetDirectoryName(versions)!;
        string manifest = Path.Combine(root, FileName);
        if (!File.Exists(manifest)) return null;
        if (UpdatePathSecurity.HasRedirectedAncestor(generation))
            throw new InvalidDataException("Redirected portable layout.");
        using var stream = File.OpenRead(manifest);
        if (stream.Length > 8192) throw new InvalidDataException("Oversized portable layout.");
        var descriptor = JsonSerializer.Deserialize<PortableLayoutDescriptor>(stream, Json);
        if (diagnosticId == null && descriptor?.Managed != true) return null;
        if (descriptor?.Schema != 1 || (diagnosticId == null ? !descriptor.Managed : descriptor.DiagnosticId != diagnosticId) ||
            !Guid.TryParseExact(descriptor.DiagnosticId, "N", out var id) || id == Guid.Empty)
            throw new InvalidDataException("Portable layout does not belong to this diagnostic session.");
        if (descriptor.Managed && !Path.GetFileName(root).Equals(AppDirectoryName, StringComparison.Ordinal))
            throw new InvalidDataException("The portable application directory must be named app.");
        return (root, descriptor.Managed);
    }
}
