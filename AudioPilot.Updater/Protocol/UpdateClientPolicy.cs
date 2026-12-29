using System.ComponentModel;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Principal;
using System.Text.Json;
using System.Text.Json.Serialization;
using Microsoft.Win32.SafeHandles;

namespace AudioPilot.UpdateProtocol;

/// <summary>Build-time feed and publisher pins. Stable public access stays disabled until rollout is explicitly enabled.</summary>
public sealed partial record UpdateClientPolicy(int Schema, string? CandidateVersion, string BootstrapRoot, string PublisherSha256,
    string Channel, string? BootstrapSha256 = null, bool PublicUpdatesEnabled = false,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ArtifactSigningProfileSha256 = null)
{
    public const string Origin = "https://github.com/Haanuwaa/AudioPilot/releases/download/updater-staging-feed/";
    public const string RootSha256 = "EBE9BF4BDABE5FC7A1E8D26E39DD4FCFC0D6329D584FDA97AC99E89301E87B39";
    public const string StableOrigin = "https://github.com/Haanuwaa/AudioPilot/releases/download/updater-stable-feed/";
    [JsonIgnore]
    public string RootPin => Channel == "stable" ? BootstrapSha256! : RootSha256;
    [JsonIgnore]
    public bool IsEnabled => Channel == "staging" || PublicUpdatesEnabled || Environment.UserName.Equals("WDAGUtilityAccount", StringComparison.OrdinalIgnoreCase);
    private const string ResourceName = "AudioPilot.UpdateProtocol.PilotPolicy.json";
    private static readonly UpdaterProtocolJsonContext JsonContext = new(new JsonSerializerOptions
    {
        AllowDuplicateProperties = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
        RespectRequiredConstructorParameters = true,
        RespectNullableAnnotations = true
    });
    private static readonly Lazy<UpdateClientPolicy?> Embedded = new(ReadEmbedded);
    public static UpdateClientPolicy? Current => Embedded.Value;
    public static string RuntimeRoot => Path.Combine(Environment.GetFolderPath(Environment.SpecialFolder.LocalApplicationData), "AudioPilot", Current?.Channel == "stable" ? "updater" : "updater-pilot", "runtime");

    public static bool IsHelperPath(string path)
    {
        if (Current?.IsEnabled != true || !Path.IsPathFullyQualified(path)) return false;
        string relative = Path.GetRelativePath(RuntimeRoot, path);
        string[] parts = relative.Split(Path.DirectorySeparatorChar);
        if (parts.Length != 2 || !Guid.TryParseExact(parts[0], "N", out _) || parts[1] != "AudioPilot.Updater.exe") return false;
        if (UpdatePathSecurity.HasRedirectedAncestor(path)) return false;
        return File.Exists(path);
    }

    public static UpdateClientPolicy Parse(ReadOnlySpan<byte> bytes)
    {
        if (bytes.Length is < 1 or > 98304) throw new InvalidDataException("Invalid update policy length.");
        var policy = JsonSerializer.Deserialize(bytes, JsonContext.UpdateClientPolicy) ?? throw new InvalidDataException("Missing update policy.");
        return Validate(policy);
    }

    public static UpdateClientPolicy Validate(UpdateClientPolicy policy)
    {
        ArgumentNullException.ThrowIfNull(policy);
        bool validCandidate = policy.Channel == "staging" && Version.TryParse(policy.CandidateVersion, out var version) &&
            version.Revision == -1 && version.Build >= 0 && version.ToString(3) == policy.CandidateVersion;
        if (policy.Schema != 1 || policy.PublicUpdatesEnabled && policy.Channel != "stable" || policy.Channel is not ("stable" or "staging") ||
            (policy.Channel == "stable" ? policy.CandidateVersion != null || !IsDigest(policy.BootstrapSha256) : !validCandidate || policy.BootstrapSha256 != null) ||
            (policy.Channel == "stable" ? !ValidStableProfile(policy) : policy.ArtifactSigningProfileSha256 != null) ||
            !IsDigest(policy.PublisherSha256))
            throw new InvalidDataException("Invalid update policy or channel activation.");
        byte[] root;
        try { root = Convert.FromBase64String(policy.BootstrapRoot); }
        catch (FormatException error) { throw new InvalidDataException("Invalid updater bootstrap.", error); }
        if (root.Length > 65536 || Convert.ToHexString(SHA256.HashData(root)) != policy.RootPin)
            throw new InvalidDataException("The updater bootstrap differs from the independent root pin.");
        return policy with { PublisherSha256 = policy.PublisherSha256.ToUpperInvariant() };
    }

    private static bool ValidStableProfile(UpdateClientPolicy policy)
    {
#if AUDIOPILOT_UPDATE_ENGINEERING
        if (!policy.PublicUpdatesEnabled && policy.ArtifactSigningProfileSha256 == null) return true;
#endif
        return IsDigest(policy.ArtifactSigningProfileSha256);
    }

    public string Target(string kind) => Channel == "staging" && kind is "portable" or "msi"
        ? $"AudioPilot-{CandidateVersion}-win-x64.{(kind == "msi" ? "msi" : "zip")}" : throw new InvalidDataException("Unsupported pilot deployment.");

    public static void RequirePackaged()
    {
        if (Current == null) throw new InvalidOperationException("This build has no packaged updater policy.");
    }

    public static void RequireConfigured()
    {
        if (Current?.IsEnabled != true) throw new InvalidOperationException("Updates are disabled in this build outside isolated validation.");
    }

    public static void RequireUnelevated()
    {
        using var identity = WindowsIdentity.GetCurrent();
        const int tokenElevation = 20;
        if (!GetTokenInformation(identity.AccessToken, tokenElevation, out int elevated, sizeof(int), out _))
            throw new Win32Exception(Marshal.GetLastPInvokeError(), "Could not verify the updater's Windows elevation level.");
        if (elevated != 0)
            throw new InvalidOperationException("Open AudioPilot without administrator privileges to use the updater.");
    }

    [LibraryImport("advapi32.dll", SetLastError = true)]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetTokenInformation(SafeAccessTokenHandle token, int informationClass, out int information, int length, out int returnedLength);

    private static bool IsDigest(string? value) => value is { Length: 64 } && value.All(c => char.IsAsciiDigit(c) || c is >= 'A' and <= 'F');

    private static UpdateClientPolicy? ReadEmbedded()
    {
        using var input = typeof(UpdateClientPolicy).Assembly.GetManifestResourceStream(ResourceName);
        if (input == null) return null;
        if (input.Length > 98304) throw new InvalidDataException("Oversized embedded updater policy.");
        byte[] bytes = new byte[checked((int)input.Length)];
        input.ReadExactly(bytes);
        return Parse(bytes);
    }
}
