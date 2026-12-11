using System.IO.Compression;
using System.Reflection.PortableExecutable;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text;
using System.Text.Json;
using AudioPilot.Updater;
using AudioPilot.Updater.Trust;

namespace AudioPilot.Tests.Services;

public sealed class WindowsUpdatePublisherTests : IDisposable
{
    private const string Publisher = "BB7EE30CA7475E632C3DC74B25E00364AF0DFECE3E317C3738D7ABF2BB5E0371";
    internal static readonly string[] RequiredEntries =
    [
        "AudioPilot.exe", "AudioPilot.dll", "AudioPilot.Core.dll", "AudioPilot.Ui.Shared.dll", "AudioPilot.WinRT.dll",
        "AudioPilot.Cli.exe", "AudioPilot.Cli.dll", "AudioPilot.Updater.exe",
        "AudioPilot.Updater.dll", "AudioPilot.Updater.Core.dll",
        "AudioPilot.UpdateProtocol.dll", "AudioPilot.TufBridge.exe"
    ];
    private readonly string _root = Path.Combine(Path.GetTempPath(), "AudioPilot-signatures-" + Guid.NewGuid().ToString("N"));

    [Fact]
    public void PinnedSelfSignedPolicyVerifiesActualDigestAndPublisherWithoutTrustStoreChanges()
    {
        string path = WriteFixture();
        WindowsUpdatePublisher.VerifyFile(path, new(Publisher, true));
        Assert.Throws<CryptographicException>(() => WindowsUpdatePublisher.VerifyFile(path, new(new string('A', 64), true)));
        Assert.Throws<CryptographicException>(() => WindowsUpdatePublisher.VerifyFile(path, new(Publisher, false)));
        byte[] tampered = File.ReadAllBytes(path);
        using (var pe = new PEReader(new MemoryStream(tampered))) tampered[pe.PEHeaders.SectionHeaders[0].PointerToRawData + 16] ^= 1;
        File.WriteAllBytes(path, tampered);
        Assert.Throws<CryptographicException>(() => WindowsUpdatePublisher.VerifyFile(path, new(Publisher, true)));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task PortablePublisherCheckRequiresEveryEntryPointAndReleasesTemporaryFiles(bool missing)
    {
        string fixture = WriteFixture();
        using var cert = CreateCodeSigningCertificate("CN=AudioPilot");
        string certHash = cert.GetCertHashString(HashAlgorithmName.SHA256);
        var workspace = new OwnedWorkspace(Path.Combine(_root, "work"));
        string zip = Path.Combine(_root, "payload.zip");
        string payloadDir = Path.Combine(_root, "payload-dir");
        Directory.CreateDirectory(payloadDir);
        foreach (string name in RequiredEntries.Where(name => !missing || name != "AudioPilot.TufBridge.exe"))
        {
            File.Copy(fixture, Path.Combine(payloadDir, name));
        }

        WriteSignedManifest(payloadDir, cert);
        ZipFile.CreateFromDirectory(payloadDir, zip);

        var work = WindowsUpdatePublisher.VerifyPackageAsync(
            workspace,
            zip,
            "portable",
            new(certHash, true),
            static (filePath, _) => WindowsUpdatePublisher.VerifyFile(filePath, new(Publisher, true)),
            TestContext.Current.CancellationToken);
        if (missing) await Assert.ThrowsAsync<InvalidDataException>(() => work);
        else await work;
        Assert.Empty(Directory.EnumerateDirectories(workspace.Resolve("publisher-check")));
    }

    [Fact]
    public async Task PortableSignedManifestCoversRuntimeThirdPartyAndSatelliteFiles()
    {
        Directory.CreateDirectory(_root);
        using var cert = CreateCodeSigningCertificate("CN=AudioPilot");
        string certHash = cert.GetCertHashString(HashAlgorithmName.SHA256);
        var policy = new WindowsPublisherPolicy(certHash, PinnedSelfSigned: true);
        var workspace = new OwnedWorkspace(Path.Combine(_root, "work-manifest"));
        string payloadDir = Path.Combine(_root, "full-payload");
        Directory.CreateDirectory(Path.Combine(payloadDir, "es"));
        foreach (string name in RequiredEntries)
        {
            File.WriteAllBytes(Path.Combine(payloadDir, name), Encoding.UTF8.GetBytes("binary:" + name));
        }

        File.WriteAllBytes(Path.Combine(payloadDir, "es", "AudioPilot.Core.resources.dll"), "satellite-es"u8.ToArray());
        File.WriteAllBytes(Path.Combine(payloadDir, "coreclr.dll"), "runtime-coreclr"u8.ToArray());
        File.WriteAllBytes(Path.Combine(payloadDir, "AudioPilot.deps.json"), "{}"u8.ToArray());
        WriteSignedManifest(payloadDir, cert);

        // Staged directories may legitimately contain .updater-owned.json; directory verification skips it.
        File.WriteAllText(Path.Combine(payloadDir, UpdateStorage.Marker), "{}");
        var verifiedBinaries = new System.Collections.Concurrent.ConcurrentDictionary<string, byte>(StringComparer.OrdinalIgnoreCase);
        WindowsUpdatePublisher.VerifyPortableDirectory(
            payloadDir,
            policy,
            (filePath, _) => verifiedBinaries.TryAdd(Path.GetRelativePath(payloadDir, filePath).Replace('\\', '/'), 0),
            TestContext.Current.CancellationToken);
        Assert.True(verifiedBinaries.ContainsKey("es/AudioPilot.Core.resources.dll"));
        Assert.Equal(RequiredEntries.Length + 1, verifiedBinaries.Count);

        // Portable update ZIPs must reject .updater-owned.json instead of silently skipping it.
        string zipWithMarker = Path.Combine(_root, "with-marker.zip");
        ZipFile.CreateFromDirectory(payloadDir, zipWithMarker);
        await Assert.ThrowsAsync<InvalidDataException>(() => WindowsUpdatePublisher.VerifyPackageAsync(
            workspace, zipWithMarker, "portable", policy, static (_, _) => { }, TestContext.Current.CancellationToken));

        File.Delete(Path.Combine(payloadDir, UpdateStorage.Marker));
        string zip = Path.Combine(_root, "full-payload.zip");
        ZipFile.CreateFromDirectory(payloadDir, zip);
        await WindowsUpdatePublisher.VerifyPackageAsync(
            workspace,
            zip,
            "portable",
            policy,
            static (_, _) => { },
            TestContext.Current.CancellationToken);

        // Tampering with an unsigned runtime DLL must fail both directory and ZIP verification.
        File.WriteAllBytes(Path.Combine(payloadDir, "coreclr.dll"), "tampered-coreclr"u8.ToArray());
        Assert.Throws<InvalidDataException>(() => WindowsUpdatePublisher.VerifyPortableDirectory(
            payloadDir, policy, static (_, _) => { }, TestContext.Current.CancellationToken));

        string tamperedZip = Path.Combine(_root, "tampered-runtime.zip");
        ZipFile.CreateFromDirectory(payloadDir, tamperedZip);
        await Assert.ThrowsAsync<InvalidDataException>(() => WindowsUpdatePublisher.VerifyPackageAsync(
            workspace, tamperedZip, "portable", policy, static (_, _) => { }, TestContext.Current.CancellationToken));

        // Restoring coreclr.dll and injecting an undeclared extra DLL must also fail.
        File.WriteAllBytes(Path.Combine(payloadDir, "coreclr.dll"), "runtime-coreclr"u8.ToArray());
        File.WriteAllBytes(Path.Combine(payloadDir, "rogue.dll"), "evil"u8.ToArray());
        Assert.Throws<InvalidDataException>(() => WindowsUpdatePublisher.VerifyPortableDirectory(
            payloadDir, policy, static (_, _) => { }, TestContext.Current.CancellationToken));

        // Wrong publisher pin must fail cryptographically.
        File.Delete(Path.Combine(payloadDir, "rogue.dll"));
        Assert.Throws<CryptographicException>(() => WindowsUpdatePublisher.VerifyPortableDirectory(
            payloadDir, new(new string('A', 64), true), static (_, _) => { }, TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task PortableSignedManifestRejectsMissingDomainSeparationNonCodeSigningCertAndUnsafeZipEntries()
    {
        Directory.CreateDirectory(_root);
        using var cert = CreateCodeSigningCertificate("CN=AudioPilot");
        string certHash = cert.GetCertHashString(HashAlgorithmName.SHA256);
        var policy = new WindowsPublisherPolicy(certHash, PinnedSelfSigned: true);
        var workspace = new OwnedWorkspace(Path.Combine(_root, "work-hardening"));
        string payloadDir = Path.Combine(_root, "hardening-payload");
        Directory.CreateDirectory(payloadDir);
        foreach (string name in RequiredEntries)
        {
            File.WriteAllBytes(Path.Combine(payloadDir, name), Encoding.UTF8.GetBytes("bin:" + name));
        }

        WriteSignedManifest(payloadDir, cert);

        // Signing raw manifest bytes without the domain-separation prefix must be rejected.
        byte[] manifestBytes = File.ReadAllBytes(Path.Combine(payloadDir, WindowsUpdatePublisher.PayloadManifestFileName));
        using (RSA rsa = cert.GetRSAPrivateKey()!)
        {
            byte[] rawSig = rsa.SignData(manifestBytes, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            byte[] sigJson = JsonSerializer.SerializeToUtf8Bytes(new
            {
                schema = 1,
                certificateDerBase64 = Convert.ToBase64String(cert.RawData),
                algorithm = "RS256",
                signatureBase64 = Convert.ToBase64String(rawSig)
            });
            File.WriteAllBytes(Path.Combine(payloadDir, WindowsUpdatePublisher.PayloadManifestSignatureFileName), sigJson);
        }
        Assert.Throws<CryptographicException>(() => WindowsUpdatePublisher.VerifyPortableDirectory(
            payloadDir, policy, static (_, _) => { }, TestContext.Current.CancellationToken));

        // Re-sign properly and verify ZIP rejects backslash and directory entries.
        WriteSignedManifest(payloadDir, cert);
        string dirEntryZip = Path.Combine(_root, "dir-entry.zip");
        using (var archive = ZipFile.Open(dirEntryZip, ZipArchiveMode.Create))
        {
            foreach (string file in Directory.EnumerateFiles(payloadDir))
            {
                archive.CreateEntryFromFile(file, Path.GetFileName(file));
            }
            archive.CreateEntry("empty-dir/");
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => WindowsUpdatePublisher.VerifyPackageAsync(
            workspace, dirEntryZip, "portable", policy, static (_, _) => { }, TestContext.Current.CancellationToken));

        string backslashZip = Path.Combine(_root, "backslash.zip");
        using (var archive = ZipFile.Open(backslashZip, ZipArchiveMode.Create))
        {
            foreach (string file in Directory.EnumerateFiles(payloadDir))
            {
                archive.CreateEntryFromFile(file, Path.GetFileName(file));
            }
            using var entryStream = archive.CreateEntry(@"es\AudioPilot.Core.resources.dll").Open();
            entryStream.Write("x"u8);
        }
        await Assert.ThrowsAsync<InvalidDataException>(() => WindowsUpdatePublisher.VerifyPackageAsync(
            workspace, backslashZip, "portable", policy, static (_, _) => { }, TestContext.Current.CancellationToken));

        // Certificate without Code Signing EKU must be rejected even if pinned.
        using var noEkuCert = CreateCodeSigningCertificate("CN=AudioPilot", includeCodeSigningEku: false);
        WriteSignedManifest(payloadDir, noEkuCert);
        Assert.Throws<CryptographicException>(() => WindowsUpdatePublisher.VerifyPortableDirectory(
            payloadDir,
            new(noEkuCert.GetCertHashString(HashAlgorithmName.SHA256), true),
            static (_, _) => { },
            TestContext.Current.CancellationToken));
    }

    internal static X509Certificate2 CreateCodeSigningCertificate(string subject, bool includeCodeSigningEku = true)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest(subject, rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        if (includeCodeSigningEku)
        {
            request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension(
                [new Oid("1.3.6.1.5.5.7.3.3")], critical: false));
        }
        request.CertificateExtensions.Add(new X509KeyUsageExtension(X509KeyUsageFlags.DigitalSignature, critical: false));
        DateTimeOffset now = DateTimeOffset.UtcNow;
        return request.CreateSelfSigned(now.AddMinutes(-5), now.AddDays(1));
    }

    internal static void WriteSignedManifest(string directory, X509Certificate2 cert)
    {
        var files = Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
            .Select(path => (Relative: Path.GetRelativePath(directory, path).Replace('\\', '/'), Full: path))
            .Where(item => !item.Relative.Equals(WindowsUpdatePublisher.PayloadManifestFileName, StringComparison.OrdinalIgnoreCase)
                && !item.Relative.Equals(WindowsUpdatePublisher.PayloadManifestSignatureFileName, StringComparison.OrdinalIgnoreCase)
                && !item.Relative.Equals(UpdateStorage.Marker, StringComparison.OrdinalIgnoreCase))
            .OrderBy(item => item.Relative, StringComparer.Ordinal)
            .Select(item =>
            {
                byte[] bytes = File.ReadAllBytes(item.Full);
                return new
                {
                    path = item.Relative,
                    length = (long)bytes.Length,
                    sha256 = Convert.ToHexString(SHA256.HashData(bytes))
                };
            })
            .ToArray();

        byte[] manifestBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = 1,
            format = WindowsUpdatePublisher.PayloadManifestFormat,
            files
        });
        File.WriteAllBytes(Path.Combine(directory, WindowsUpdatePublisher.PayloadManifestFileName), manifestBytes);

        byte[] signedPayload = WindowsUpdatePublisher.BuildSignedManifestPayload(manifestBytes);
        using RSA rsa = cert.GetRSAPrivateKey()!;
        byte[] signature = rsa.SignData(signedPayload, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        byte[] sigBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = 1,
            certificateDerBase64 = Convert.ToBase64String(cert.RawData),
            algorithm = "RS256",
            signatureBase64 = Convert.ToBase64String(signature)
        });
        File.WriteAllBytes(Path.Combine(directory, WindowsUpdatePublisher.PayloadManifestSignatureFileName), sigBytes);
    }

    [Fact]
    public void VerifyPortableDirectory_AcceptsValidEcdsaEs256Manifest()
    {
        using var ecdsa = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var request = new CertificateRequest("CN=AudioPilot ECDSA Test", ecdsa, HashAlgorithmName.SHA256);
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.3")], critical: false));
        using X509Certificate2 cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));

        string dir = Path.Combine(_root, "es256-payload");
        Directory.CreateDirectory(dir);
        foreach (string name in RequiredEntries)
        {
            File.WriteAllBytes(Path.Combine(dir, name), Encoding.UTF8.GetBytes("bin:" + name));
        }
        File.WriteAllBytes(Path.Combine(dir, "runtime.dll"), "hello-es256"u8.ToArray());

        var files = Directory.EnumerateFiles(dir, "*", SearchOption.AllDirectories)
            .Select(path => (Relative: Path.GetRelativePath(dir, path).Replace('\\', '/'), Full: path))
            .OrderBy(item => item.Relative, StringComparer.Ordinal)
            .Select(item =>
            {
                byte[] bytes = File.ReadAllBytes(item.Full);
                return new { path = item.Relative, length = (long)bytes.Length, sha256 = Convert.ToHexString(SHA256.HashData(bytes)) };
            })
            .ToArray();

        byte[] manifestBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = 1,
            format = WindowsUpdatePublisher.PayloadManifestFormat,
            files
        });
        File.WriteAllBytes(Path.Combine(dir, WindowsUpdatePublisher.PayloadManifestFileName), manifestBytes);
        byte[] sig = ecdsa.SignData(WindowsUpdatePublisher.BuildSignedManifestPayload(manifestBytes), HashAlgorithmName.SHA256, DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        byte[] sigBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = 1,
            certificateDerBase64 = Convert.ToBase64String(cert.RawData),
            algorithm = "ES256",
            signatureBase64 = Convert.ToBase64String(sig)
        });
        File.WriteAllBytes(Path.Combine(dir, WindowsUpdatePublisher.PayloadManifestSignatureFileName), sigBytes);

        var policy = new WindowsPublisherPolicy(Convert.ToHexString(SHA256.HashData(cert.RawData)), PinnedSelfSigned: true);
        WindowsUpdatePublisher.VerifyPortableDirectory(dir, policy, static (_, _) => { }, TestContext.Current.CancellationToken);
    }

    [Theory]
    [InlineData("HS256", 1, WindowsUpdatePublisher.PayloadManifestFormat, "runtime.dll")]
    [InlineData("RS256", 2, WindowsUpdatePublisher.PayloadManifestFormat, "runtime.dll")]
    [InlineData("RS256", 1, "wrong-format", "runtime.dll")]
    [InlineData("RS256", 1, WindowsUpdatePublisher.PayloadManifestFormat, "../escape.dll")]
    [InlineData("RS256", 1, WindowsUpdatePublisher.PayloadManifestFormat, "CON.dll")]
    public void VerifyPortableDirectory_RejectsInvalidAlgorithmSchemaFormatOrPath(string algorithm, int schema, string format, string manifestPath)
    {
        using var rsa = RSA.Create(2048);
        var request = new CertificateRequest("CN=AudioPilot Negative Test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        request.CertificateExtensions.Add(new X509EnhancedKeyUsageExtension([new Oid("1.3.6.1.5.5.7.3.3")], critical: false));
        using X509Certificate2 cert = request.CreateSelfSigned(DateTimeOffset.UtcNow.AddDays(-1), DateTimeOffset.UtcNow.AddDays(30));

        string dir = Path.Combine(_root, $"neg-{Guid.NewGuid():N}");
        Directory.CreateDirectory(dir);
        byte[] appBytes = "payload"u8.ToArray();
        File.WriteAllBytes(Path.Combine(dir, "runtime.dll"), appBytes);

        byte[] manifestBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema,
            format,
            files = new[]
            {
                new { path = manifestPath, length = (long)appBytes.Length, sha256 = Convert.ToHexString(SHA256.HashData(appBytes)) }
            }
        });
        File.WriteAllBytes(Path.Combine(dir, WindowsUpdatePublisher.PayloadManifestFileName), manifestBytes);
        byte[] sig = rsa.SignData(WindowsUpdatePublisher.BuildSignedManifestPayload(manifestBytes), HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        byte[] sigBytes = JsonSerializer.SerializeToUtf8Bytes(new
        {
            schema = 1,
            certificateDerBase64 = Convert.ToBase64String(cert.RawData),
            algorithm,
            signatureBase64 = Convert.ToBase64String(sig)
        });
        File.WriteAllBytes(Path.Combine(dir, WindowsUpdatePublisher.PayloadManifestSignatureFileName), sigBytes);

        var policy = new WindowsPublisherPolicy(Convert.ToHexString(SHA256.HashData(cert.RawData)), PinnedSelfSigned: true);
        Exception error = Assert.ThrowsAny<Exception>(() => WindowsUpdatePublisher.VerifyPortableDirectory(dir, policy, static (_, _) => { }, TestContext.Current.CancellationToken));
        Assert.True(error is InvalidDataException or CryptographicException, $"Unexpected exception type: {error.GetType().Name}");
    }

    private string WriteFixture()
    {
        Directory.CreateDirectory(_root);
        string path = Path.Combine(_root, "publisher.dll");
        using var input = typeof(WindowsUpdatePublisherTests).Assembly.GetManifestResourceStream("AudioPilot.Tests.Fixtures.Updater.publisher.dll")!;
        using var output = File.Create(path);
        input.CopyTo(output);
        return path;
    }

    public void Dispose() { if (Directory.Exists(_root)) Directory.Delete(_root, true); }
}
