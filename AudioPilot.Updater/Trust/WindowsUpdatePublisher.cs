using System.IO.Compression;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json.Serialization;
using AudioPilot.UpdateProtocol;

namespace AudioPilot.Updater.Trust;

// The detached payload manifest keeps its own pinned certificate even when Windows files use rotating Azure leaves.
internal sealed record WindowsPublisherPolicy(string CertificateSha256, string? ArtifactSigningProfileSha256);

/// <summary>Checks embedded signatures. Azure checks can contact Windows certificate and revocation services.</summary>
internal static partial class WindowsUpdatePublisher
{
    private const int UntrustedRoot = unchecked((int)0x800B0109);
    private const string CodeSigningEkuOid = "1.3.6.1.5.5.7.3.3";
    internal const string PayloadManifestFileName = "AudioPilot.payload-manifest.json";
    internal const string PayloadManifestSignatureFileName = "AudioPilot.payload-manifest.sig.json";
    internal const string PayloadManifestFormat = "AudioPilot.PortablePayloadManifest.v1";
    private static readonly byte[] PayloadManifestSignatureDomainPrefix = Encoding.UTF8.GetBytes(PayloadManifestFormat + "\n");
    private const int MaxPayloadManifestBytes = 2 * 1024 * 1024;
    private const int MaxPayloadManifestSignatureBytes = 64 * 1024;

    [Flags]
    private enum TrustFlags : uint { RevocationCheckNone = 0x10, RevocationCheckChainExcludeRoot = 0x80, CacheOnlyUrlRetrieval = 0x1000, DisableMd2Md4 = 0x2000 }

    private sealed record PortablePayloadManifest(
        [property: JsonPropertyName("schema")] int Schema,
        [property: JsonPropertyName("format")] string Format,
        [property: JsonPropertyName("files")] PortablePayloadManifestFile[] Files);

    private sealed record PortablePayloadManifestFile(
        [property: JsonPropertyName("path")] string Path,
        [property: JsonPropertyName("length")] long Length,
        [property: JsonPropertyName("sha256")] string Sha256);

    private sealed record PortablePayloadManifestSignature(
        [property: JsonPropertyName("schema")] int Schema,
        [property: JsonPropertyName("certificateDerBase64")] string CertificateDerBase64,
        [property: JsonPropertyName("algorithm")] string Algorithm,
        [property: JsonPropertyName("signatureBase64")] string SignatureBase64);

    private static readonly string[] RequiredPortableFiles =
    [
        "AudioPilot.exe", "AudioPilot.dll", "AudioPilot.Core.dll", "AudioPilot.Ui.Shared.dll", "AudioPilot.WinRT.dll", "AudioPilot.Cli.exe", "AudioPilot.Cli.dll",
        "AudioPilot.Updater.exe", "AudioPilot.Updater.dll", "AudioPilot.Updater.Core.dll",
        "AudioPilot.UpdateProtocol.dll", "AudioPilot.TufBridge.exe"
    ];

    internal static byte[] BuildSignedManifestPayload(ReadOnlySpan<byte> manifestBytes)
    {
        byte[] payload = new byte[PayloadManifestSignatureDomainPrefix.Length + manifestBytes.Length];
        PayloadManifestSignatureDomainPrefix.CopyTo(payload, 0);
        manifestBytes.CopyTo(payload.AsSpan(PayloadManifestSignatureDomainPrefix.Length));
        return payload;
    }

    internal static Task VerifyPackageAsync(OwnedWorkspace workspace, string path, string kind, WindowsPublisherPolicy policy, CancellationToken token)
        => VerifyPackageAsync(workspace, path, kind, policy, VerifyFile, token);

    internal static async Task VerifyPackageAsync(
        OwnedWorkspace workspace,
        string path,
        string kind,
        WindowsPublisherPolicy policy,
        Action<string, WindowsPublisherPolicy> verifyAuthenticode,
        CancellationToken token)
    {
        token.ThrowIfCancellationRequested();
        if (kind == "msi") { verifyAuthenticode(path, policy); return; }
        if (kind != "portable") throw new InvalidDataException("Unsupported Windows signature package.");
        string relative = Path.Combine("publisher-check", Guid.NewGuid().ToString("N"));
        _ = UpdateStorage.CreateDirectory(workspace, relative, "publisher-check");
        try
        {
            OwnedWorkspace.CheckAncestors(path);
            using var archiveStream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
            UpdateFileIdentity.RequireUnlinked(archiveStream);
            using var zip = new ZipArchive(archiveStream, ZipArchiveMode.Read);
            if (zip.Entries.Count is 0 or > 4096) throw new InvalidDataException("Invalid signed payload entry count.");
            string prefix = zip.GetEntry("AudioPilot/AudioPilot.exe") == null ? "" : "AudioPilot/";
            var allEntries = new Dictionary<string, ZipArchiveEntry>(StringComparer.Ordinal);
            var seenCaseInsensitive = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            var firstPartyFiles = new HashSet<string>(StringComparer.Ordinal);
            ZipArchiveEntry? manifestEntry = null;
            ZipArchiveEntry? signatureEntry = null;
            long total = 0;
            foreach (var entry in zip.Entries)
            {
                if (entry.Length < 0) throw new InvalidDataException("Invalid signed payload entry length.");
                total = checked(total + entry.Length);
                if (total > 1024L * 1024 * 1024) throw new InvalidDataException("Expanded package is too large.");
                if (entry.FullName.Contains('\\') || !entry.FullName.StartsWith(prefix, StringComparison.Ordinal))
                    throw new InvalidDataException("Unsafe or mixed signed payload layouts.");
                if (((entry.ExternalAttributes >> 16) & 0xf000) == 0xa000 ||
                    (entry.ExternalAttributes & (int)FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Unsafe signed payload entry.");
                string entryPath = entry.FullName[prefix.Length..];
                if (entryPath.EndsWith('/') || !IsSafeRelativePayloadPath(entryPath))
                    throw new InvalidDataException("Unsafe signed payload entry.");
                if (!seenCaseInsensitive.Add(entryPath))
                    throw new InvalidDataException("Duplicate signed payload entry.");
                if (entryPath.Equals(UpdateStorage.Marker, StringComparison.OrdinalIgnoreCase))
                    throw new InvalidDataException("Portable update package cannot contain workspace ownership metadata.");
                if (entryPath.Equals(PayloadManifestFileName, StringComparison.OrdinalIgnoreCase))
                {
                    if (!entryPath.Equals(PayloadManifestFileName, StringComparison.Ordinal))
                        throw new InvalidDataException("Non-canonical payload manifest entry name.");
                    manifestEntry = entry;
                    continue;
                }
                if (entryPath.Equals(PayloadManifestSignatureFileName, StringComparison.OrdinalIgnoreCase))
                {
                    if (!entryPath.Equals(PayloadManifestSignatureFileName, StringComparison.Ordinal))
                        throw new InvalidDataException("Non-canonical payload manifest signature entry name.");
                    signatureEntry = entry;
                    continue;
                }

                allEntries.Add(entryPath, entry);
                if (IsFirstPartyBinary(entryPath))
                {
                    firstPartyFiles.Add(entryPath);
                }
            }

            if (manifestEntry == null || signatureEntry == null)
                throw new InvalidDataException("The portable payload is missing its signed file manifest.");
            if (RequiredPortableFiles.Any(name => !firstPartyFiles.Contains(name)))
                throw new InvalidDataException("The signed updater payload is incomplete.");

            byte[] manifestBytes = await ReadBoundedEntryBytesAsync(manifestEntry, MaxPayloadManifestBytes, token).ConfigureAwait(false);
            byte[] signatureBytes = await ReadBoundedEntryBytesAsync(signatureEntry, MaxPayloadManifestSignatureBytes, token).ConfigureAwait(false);
            Dictionary<string, PortablePayloadManifestFile> manifestFiles = VerifyAndParseManifest(manifestBytes, signatureBytes, policy);
            if (manifestFiles.Count != allEntries.Count)
                throw new InvalidDataException("Portable package file list differs from its signed payload manifest.");

            byte[] buffer = new byte[65536];
            foreach (var (name, entry) in allEntries)
            {
                token.ThrowIfCancellationRequested();
                if (!manifestFiles.TryGetValue(name, out var expected) || entry.Length != expected.Length)
                    throw new InvalidDataException("Portable package entry does not match its signed payload manifest.");

                bool isFirstParty = firstPartyFiles.Contains(name);
                if (isFirstParty && entry.Length is <= 0 or > 128 * 1024 * 1024)
                    throw new InvalidDataException("Invalid signed payload entry.");

                using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
                string? extractedTarget = null;
                FileStream? output = null;
                try
                {
                    if (isFirstParty)
                    {
                        extractedTarget = workspace.Resolve(Path.Combine(relative, name.Replace('/', Path.DirectorySeparatorChar)));
                        string targetParent = Path.GetDirectoryName(extractedTarget)!;
                        OwnedWorkspace.CheckAncestors(targetParent);
                        Directory.CreateDirectory(targetParent);
                        OwnedWorkspace.CheckAncestors(extractedTarget);
                        output = new FileStream(extractedTarget, FileMode.CreateNew, FileAccess.Write, FileShare.None, 65536, FileOptions.Asynchronous);
                    }

                    await using var input = entry.Open();
                    long length = 0;
                    int count;
                    while ((count = await input.ReadAsync(buffer, token).ConfigureAwait(false)) != 0)
                    {
                        length += count;
                        if (length > entry.Length) throw new InvalidDataException("Signed payload entry exceeds its declared length.");
                        hash.AppendData(buffer, 0, count);
                        if (output != null)
                        {
                            await output.WriteAsync(buffer.AsMemory(0, count), token).ConfigureAwait(false);
                        }
                    }

                    if (length != entry.Length) throw new InvalidDataException("Signed payload entry is truncated.");
                }
                finally
                {
                    if (output != null)
                    {
                        await output.DisposeAsync().ConfigureAwait(false);
                    }
                }

                if (!Convert.ToHexString(hash.GetHashAndReset()).Equals(expected.Sha256, StringComparison.Ordinal))
                    throw new InvalidDataException("Portable package file digest differs from its signed payload manifest.");
                if (extractedTarget != null)
                {
                    verifyAuthenticode(extractedTarget, policy);
                }
            }
        }
        finally
        {
            UpdateStorage.Trim(workspace, "publisher-check", "publisher-check", []);
        }
    }

    internal static void VerifyPortableDirectory(string directory, WindowsPublisherPolicy policy, CancellationToken token)
        => VerifyPortableDirectory(directory, policy, VerifyFile, token);

    internal static void VerifyPortableDirectory(
        string directory,
        WindowsPublisherPolicy policy,
        Action<string, WindowsPublisherPolicy> verifyAuthenticode,
        CancellationToken token)
    {
        OwnedWorkspace.CheckAncestors(directory);
        string manifestPath = Path.Combine(directory, PayloadManifestFileName);
        string signaturePath = Path.Combine(directory, PayloadManifestSignatureFileName);
        if (!File.Exists(manifestPath) || !File.Exists(signaturePath))
            throw new InvalidDataException("The staged portable payload is missing its signed file manifest.");

        byte[] manifestBytes = ReadBoundedFileBytes(manifestPath, MaxPayloadManifestBytes);
        byte[] signatureBytes = ReadBoundedFileBytes(signaturePath, MaxPayloadManifestSignatureBytes);
        Dictionary<string, PortablePayloadManifestFile> manifestFiles = VerifyAndParseManifest(manifestBytes, signatureBytes, policy);

        var actualFiles = new Dictionary<string, string>(StringComparer.Ordinal);
        var pending = new Stack<string>();
        pending.Push(directory);
        int directories = 0;
        while (pending.TryPop(out string? current))
        {
            token.ThrowIfCancellationRequested();
            foreach (string entryPath in Directory.EnumerateFileSystemEntries(current))
            {
                FileAttributes attributes = File.GetAttributes(entryPath);
                if ((attributes & FileAttributes.ReparsePoint) != 0)
                    throw new InvalidDataException("Redirected portable payload path.");
                if ((attributes & FileAttributes.Directory) != 0)
                {
                    if (++directories > 4096) throw new InvalidDataException("Too many portable payload directories.");
                    pending.Push(entryPath);
                    continue;
                }

                string relative = Path.GetRelativePath(directory, entryPath).Replace('\\', '/');
                if (relative.Equals(PayloadManifestFileName, StringComparison.OrdinalIgnoreCase) ||
                    relative.Equals(PayloadManifestSignatureFileName, StringComparison.OrdinalIgnoreCase) ||
                    relative.Equals(UpdateStorage.Marker, StringComparison.OrdinalIgnoreCase))
                {
                    continue;
                }

                if (!IsSafeRelativePayloadPath(relative) || actualFiles.Count >= 4096 || !actualFiles.TryAdd(relative, entryPath))
                    throw new InvalidDataException("Invalid staged portable payload file.");
            }
        }

        if (actualFiles.Count != manifestFiles.Count)
            throw new InvalidDataException("Staged portable file set differs from its signed payload manifest.");
        if (RequiredPortableFiles.Any(name => !actualFiles.ContainsKey(name)))
            throw new InvalidDataException("The signed updater payload is incomplete.");

        int maxDegree = Math.Clamp(Environment.ProcessorCount, 2, 8);
        try
        {
            Parallel.ForEach(actualFiles, new ParallelOptions { MaxDegreeOfParallelism = maxDegree, CancellationToken = token }, entry =>
            {
                token.ThrowIfCancellationRequested();
                string relative = entry.Key;
                string filePath = entry.Value;
                if (!manifestFiles.TryGetValue(relative, out var expected))
                    throw new InvalidDataException("Staged portable directory contains a file outside its signed manifest.");

                OwnedWorkspace.CheckAncestors(filePath);
                using (var stream = new FileStream(filePath, FileMode.Open, FileAccess.Read, FileShare.Read))
                {
                    UpdateFileIdentity.RequireUnlinked(stream);
                    if (stream.Length != expected.Length ||
                        !Convert.ToHexString(SHA256.HashData(stream)).Equals(expected.Sha256, StringComparison.Ordinal))
                    {
                        throw new InvalidDataException("Staged portable file does not match its signed payload manifest.");
                    }
                }

                if (IsFirstPartyBinary(relative))
                {
                    verifyAuthenticode(filePath, policy);
                }
            });
        }
        catch (AggregateException error)
        {
            token.ThrowIfCancellationRequested();
            System.Runtime.ExceptionServices.ExceptionDispatchInfo.Capture(error.Flatten().InnerExceptions[0]).Throw();
        }
    }

    internal static void VerifyFile(string path, WindowsPublisherPolicy policy)
    {
        if (!UpdateTrustMetadata.IsDigest(policy.CertificateSha256)) throw new InvalidDataException("Missing Windows publisher pin.");
#if AUDIOPILOT_UPDATE_ENGINEERING
        if (policy.ArtifactSigningProfileSha256 == null)
        {
            VerifyAuthenticode(path, policy.CertificateSha256, fixture: true);
            return;
        }
#endif
        VerifyArtifactFile(path, policy.ArtifactSigningProfileSha256);
    }

    internal static void VerifyArtifactFile(string path, string? profile)
    {
        if (profile == null || !UpdateTrustMetadata.IsDigest(profile)) throw new InvalidDataException("Missing Artifact Signing profile pin.");
        VerifyAuthenticode(path, profile, fixture: false);
    }

    private static void VerifyAuthenticode(string path, string pin, bool fixture)
    {
        OwnedWorkspace.CheckAncestors(path);
        using var input = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        UpdateFileIdentity.RequireUnlinked(input);
        nint name = Marshal.StringToCoTaskMemUni(Path.GetFullPath(path));
        nint filePointer = Marshal.AllocCoTaskMem(Marshal.SizeOf<TrustFile>());
        var action = new Guid("00AAC56B-CD44-11D0-8CC2-00C04FC295EE");
        var file = new TrustFile { Size = (uint)Marshal.SizeOf<TrustFile>(), Path = name };
        Marshal.StructureToPtr(file, filePointer, false);
        var data = new TrustData
        {
            Size = (uint)Marshal.SizeOf<TrustData>(),
            Ui = 2,
            Choice = 1,
            File = filePointer,
            StateAction = 1,
            Revocation = fixture ? 0u : 1u, // WTD_REVOKE_WHOLECHAIN
            Flags = (uint)(TrustFlags.DisableMd2Md4 | (fixture ? TrustFlags.CacheOnlyUrlRetrieval | TrustFlags.RevocationCheckNone :
                TrustFlags.RevocationCheckChainExcludeRoot))
        };
        try
        {
            int result = WinVerifyTrust(new nint(-1), ref action, ref data);
#if AUDIOPILOT_UPDATE_ENGINEERING
            if (fixture && result == UntrustedRoot) result = 0;
#endif
            if (result != 0)
                throw new CryptographicException($"Windows signature verification failed (0x{result:X8}).");
            nint provider = WTHelperProvDataFromStateData(data.State);
            nint signer = provider == 0 ? 0 : WTHelperGetProvSignerFromChain(provider, 0, false, 0);
            nint chain = signer == 0 ? 0 : WTHelperGetProvCertFromChain(signer, 0);
            if (chain == 0) throw new CryptographicException("Windows did not return a verified signer.");
            var certificate = Marshal.PtrToStructure<ProviderCertificate>(chain);
            if (certificate.Certificate == 0) throw new CryptographicException("Windows did not return a signing certificate.");
            var context = Marshal.PtrToStructure<CertificateContext>(certificate.Certificate);
            if (context.Length is 0 or > 65536) throw new CryptographicException("Invalid Windows signing certificate.");
            byte[] encoded = new byte[context.Length];
            Marshal.Copy(context.Encoded, encoded, 0, encoded.Length);
            using var leaf = X509CertificateLoader.LoadCertificate(encoded);
#if AUDIOPILOT_UPDATE_ENGINEERING
            if (fixture)
            {
                ValidatePinnedCertificate(leaf, pin);
                return;
            }
#endif
            RequireTimestamp(provider);
            RequireArtifactProfile(leaf, pin);
        }
        finally
        {
            data.StateAction = 2;
            _ = WinVerifyTrust(new nint(-1), ref action, ref data);
            Marshal.FreeCoTaskMem(filePointer);
            Marshal.FreeCoTaskMem(name);
        }
    }

    private static Dictionary<string, PortablePayloadManifestFile> VerifyAndParseManifest(
        byte[] manifestBytes,
        byte[] signatureBytes,
        WindowsPublisherPolicy policy)
    {
        if (!UpdateTrustMetadata.IsDigest(policy.CertificateSha256))
            throw new InvalidDataException("Missing Windows publisher pin.");

        PortablePayloadManifestSignature signatureDoc;
        try
        {
            signatureDoc = UpdateTrustMetadata.Decode<PortablePayloadManifestSignature>(signatureBytes, MaxPayloadManifestSignatureBytes);
        }
        catch (Exception ex) when (ex is not InvalidDataException)
        {
            throw new InvalidDataException("Invalid portable payload manifest signature metadata.", ex);
        }

        if (signatureDoc.Schema != 1 ||
            string.IsNullOrWhiteSpace(signatureDoc.CertificateDerBase64) ||
            string.IsNullOrWhiteSpace(signatureDoc.Algorithm) ||
            string.IsNullOrWhiteSpace(signatureDoc.SignatureBase64))
        {
            throw new InvalidDataException("Invalid portable payload manifest signature metadata.");
        }

        byte[] certDer;
        byte[] rawSignature;
        try
        {
            certDer = Convert.FromBase64String(signatureDoc.CertificateDerBase64);
            rawSignature = Convert.FromBase64String(signatureDoc.SignatureBase64);
        }
        catch (FormatException ex)
        {
            throw new CryptographicException("Invalid base64 encoding in portable payload manifest signature.", ex);
        }

        if (certDer.Length is 0 or > 65536 || rawSignature.Length is 0 or > 4096)
            throw new CryptographicException("Invalid portable payload manifest signature size.");

        using var leaf = X509CertificateLoader.LoadCertificate(certDer);
        ValidatePinnedCertificate(leaf, policy.CertificateSha256);

        byte[] signedPayload = BuildSignedManifestPayload(manifestBytes);
        bool verified;
        if (signatureDoc.Algorithm == "RS256")
        {
            using RSA? rsa = leaf.GetRSAPublicKey();
            verified = rsa != null && rsa.VerifyData(signedPayload, rawSignature, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        }
        else if (signatureDoc.Algorithm == "ES256")
        {
            using ECDsa? ecdsa = leaf.GetECDsaPublicKey();
            verified = ecdsa != null && ecdsa.VerifyData(signedPayload, rawSignature, HashAlgorithmName.SHA256);
        }
        else
        {
            throw new CryptographicException("Unsupported portable payload manifest signature algorithm.");
        }

        if (!verified)
            throw new CryptographicException("Portable payload manifest signature verification failed.");

        PortablePayloadManifest manifest;
        try
        {
            manifest = UpdateTrustMetadata.Decode<PortablePayloadManifest>(manifestBytes, MaxPayloadManifestBytes);
        }
        catch (Exception ex) when (ex is not InvalidDataException)
        {
            throw new InvalidDataException("Invalid portable payload manifest.", ex);
        }

        if (manifest.Schema != 1 ||
            !string.Equals(manifest.Format, PayloadManifestFormat, StringComparison.Ordinal) ||
            manifest.Files.Length is 0 or > 4096)
        {
            throw new InvalidDataException("Portable payload manifest is empty or unsupported.");
        }

        var entries = new Dictionary<string, PortablePayloadManifestFile>(manifest.Files.Length, StringComparer.Ordinal);
        var seenCaseInsensitive = new HashSet<string>(manifest.Files.Length, StringComparer.OrdinalIgnoreCase);
        foreach (var file in manifest.Files)
        {
            if (file == null ||
                !IsSafeRelativePayloadPath(file.Path) ||
                file.Path.Equals(PayloadManifestFileName, StringComparison.OrdinalIgnoreCase) ||
                file.Path.Equals(PayloadManifestSignatureFileName, StringComparison.OrdinalIgnoreCase) ||
                file.Path.Equals(UpdateStorage.Marker, StringComparison.OrdinalIgnoreCase) ||
                file.Length < 0 ||
                !UpdateTrustMetadata.IsDigest(file.Sha256) ||
                !seenCaseInsensitive.Add(file.Path))
            {
                throw new InvalidDataException("Invalid entry in portable payload manifest.");
            }

            entries.Add(file.Path, file);
        }

        return entries;
    }

    // WinVerifyTrust can accept an unexpired, untimestamped file. Require the countersigner
    // from that same verification state. Do not rebuild an expired Azure leaf at today's date.
    private static void RequireTimestamp(nint provider)
    {
        const uint TimestampSigner = 0x10; // SGNR_TYPE_TIMESTAMP
        nint counter = WTHelperGetProvSignerFromChain(provider, 0, true, 0);
        if (counter == 0 || Marshal.ReadInt32(counter) < Marshal.SizeOf<ProviderSigner>() ||
            Marshal.PtrToStructure<ProviderSigner>(counter) is not { Type: TimestampSigner, Error: 0, CertificateCount: > 0 })
            throw new CryptographicException("Missing or invalid Authenticode timestamp.");
    }

    // Called only after Windows has verified the chain and timestamp. The shared Public Trust
    // marker alone belongs to every subscriber, so require exactly one matching profile EKU.
    internal static void RequireArtifactProfile(X509Certificate2 leaf, string expectedProfile)
    {
        const string AzurePrefix = "1.3.6.1.4.1.311.97.";
        const string PublicTrust = AzurePrefix + "1.0";
        bool hasPublicTrust = false;
        string? profile = null;
        foreach (var extension in leaf.Extensions.OfType<X509EnhancedKeyUsageExtension>())
        {
            foreach (Oid oid in extension.EnhancedKeyUsages)
            {
                if (oid.Value == PublicTrust) hasPublicTrust = true;
                else if (oid.Value is { } value && value.StartsWith(AzurePrefix, StringComparison.Ordinal))
                {
                    if (profile != null || value.AsSpan(AzurePrefix.Length).Count('.') != 3)
                        throw new CryptographicException("Unexpected Artifact Signing profile identifiers.");
                    profile = value;
                }
            }
        }

        if (!hasPublicTrust || profile == null || !HasCodeSigningEku(leaf) ||
            UpdateTrustMetadata.Digest(Encoding.ASCII.GetBytes(profile)) != expectedProfile)
            throw new CryptographicException("The Windows signer differs from the approved Artifact Signing profile.");
    }

    private static void ValidatePinnedCertificate(X509Certificate2 leaf, string certificateSha256)
    {
        if (!leaf.GetCertHashString(HashAlgorithmName.SHA256).Equals(certificateSha256, StringComparison.OrdinalIgnoreCase))
            throw new CryptographicException("The Windows signer differs from the approved publisher.");

        if (!HasCodeSigningEku(leaf))
            throw new CryptographicException("The publisher signing certificate lacks the code-signing EKU.");

        if (!leaf.SubjectName.RawData.AsSpan().SequenceEqual(leaf.IssuerName.RawData))
            throw new CryptographicException("The pinned certificate must be self-signed.");
        using var trust = new X509Chain();
        trust.ChainPolicy.TrustMode = X509ChainTrustMode.CustomRootTrust;
        trust.ChainPolicy.CustomTrustStore.Add(leaf);
        trust.ChainPolicy.RevocationMode = X509RevocationMode.NoCheck;
        trust.ChainPolicy.DisableCertificateDownloads = true;
        trust.ChainPolicy.ApplicationPolicy.Add(new Oid(CodeSigningEkuOid));
        if (!trust.Build(leaf))
            throw new CryptographicException("The pinned certificate is invalid or expired.");
    }

    private static bool HasCodeSigningEku(X509Certificate2 certificate)
    {
        foreach (X509Extension extension in certificate.Extensions)
        {
            if (extension is X509EnhancedKeyUsageExtension eku)
            {
                foreach (Oid oid in eku.EnhancedKeyUsages)
                {
                    if (string.Equals(oid.Value, CodeSigningEkuOid, StringComparison.Ordinal))
                    {
                        return true;
                    }
                }
            }
        }

        return false;
    }

    private static bool IsSafeRelativePayloadPath(string relativePath)
    {
        if (string.IsNullOrEmpty(relativePath) || relativePath.Contains(':') || relativePath.Contains('\\') || Path.IsPathRooted(relativePath))
            return false;

        foreach (string segment in relativePath.Split('/'))
        {
            if (segment is "" or "." or ".." || segment.EndsWith(' ') || segment.EndsWith('.') || PortableDeployment.IsDeviceName(segment))
                return false;
        }

        return true;
    }

    private static bool IsFirstPartyBinary(string relativePath)
    {
        string fileName = Path.GetFileName(relativePath);
        return fileName.StartsWith("AudioPilot", StringComparison.OrdinalIgnoreCase) &&
               (fileName.EndsWith(".exe", StringComparison.OrdinalIgnoreCase) || fileName.EndsWith(".dll", StringComparison.OrdinalIgnoreCase));
    }

    private static async Task<byte[]> ReadBoundedEntryBytesAsync(ZipArchiveEntry entry, int maxBytes, CancellationToken token)
    {
        if (entry.Length <= 0 || entry.Length > maxBytes)
            throw new InvalidDataException("Signed payload manifest size is invalid.");

        byte[] result = new byte[entry.Length];
        await using var stream = entry.Open();
        int offset = 0;
        while (offset < result.Length)
        {
            int read = await stream.ReadAsync(result.AsMemory(offset, result.Length - offset), token).ConfigureAwait(false);
            if (read == 0) throw new InvalidDataException("Signed payload manifest is truncated.");
            offset += read;
        }

        byte[] trailing = new byte[1];
        if (await stream.ReadAsync(trailing, token).ConfigureAwait(false) != 0)
            throw new InvalidDataException("Signed payload manifest exceeds its declared length.");
        return result;
    }

    private static byte[] ReadBoundedFileBytes(string path, int maxBytes)
    {
        OwnedWorkspace.CheckAncestors(path);
        using var stream = new FileStream(path, FileMode.Open, FileAccess.Read, FileShare.Read);
        if (stream.Length <= 0 || stream.Length > maxBytes)
            throw new InvalidDataException("Signed payload manifest size is invalid.");
        byte[] result = new byte[stream.Length];
        stream.ReadExactly(result);
        return result;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct TrustFile { public uint Size; public nint Path, Handle, Subject; }
    [StructLayout(LayoutKind.Sequential)]
    private struct TrustData
    {
        public uint Size;
        public nint Policy, Sip;
        public uint Ui, Revocation, Choice;
        public nint File;
        public uint StateAction;
        public nint State, Url;
        public uint Flags, Context;
        public nint SignatureSettings;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ProviderSigner
    {
        public uint Size;
        public System.Runtime.InteropServices.ComTypes.FILETIME VerifyAsOf;
        public uint CertificateCount;
        public nint Certificates;
        public uint Type;
        public nint Signer;
        public uint Error;
    }
    [StructLayout(LayoutKind.Sequential)]
    private struct ProviderCertificate { public uint Size; public nint Certificate; }
    [StructLayout(LayoutKind.Sequential)]
    private struct CertificateContext { public uint Encoding; public nint Encoded; public uint Length; public nint Info, Store; }
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("wintrust.dll")] private static partial int WinVerifyTrust(nint window, ref Guid action, ref TrustData data);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("wintrust.dll")] private static partial nint WTHelperProvDataFromStateData(nint state);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("wintrust.dll")] private static partial nint WTHelperGetProvSignerFromChain(nint provider, uint index, [MarshalAs(UnmanagedType.Bool)] bool counterSigner, uint counterIndex);
    [DefaultDllImportSearchPaths(DllImportSearchPath.System32)]
    [LibraryImport("wintrust.dll")] private static partial nint WTHelperGetProvCertFromChain(nint signer, uint index);
}
