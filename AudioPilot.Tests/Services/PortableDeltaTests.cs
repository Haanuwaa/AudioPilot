using System.IO.Compression;
using System.Security.Cryptography;
using AudioPilot.Updater;
using AudioPilot.Updater.Trust;

namespace AudioPilot.Tests.Services;

public sealed class PortableDeltaTests
{
    [Fact]
    public async Task PreparedDeltaReusesVerifiedFilesAndUsesExistingRollback()
    {
        using var fixture = new Fixture();
        CancellationToken token = TestContext.Current.CancellationToken;
        await fixture.CreateAsync(token);
        var portable = new PortableDeployment(fixture.Workspace);
        var original = await portable.ApplyAsync(fixture.Baseline, new FileInfo(fixture.Baseline).Length, Hash(fixture.Baseline),
            "1.0.0", (_, _) => Task.FromResult(true), token);
        string originalDirectory = fixture.Workspace.Resolve("versions/" + original.Current);
        await PortableDelta.StageAsync(fixture.Workspace, originalDirectory, fixture.Generation, fixture.Delta, fixture.Authorization, "1.0.0", token);
        Assert.Equal(original.Current, portable.ReadState().Current);
        Assert.Equal("before", File.ReadAllText(Path.Combine(originalDirectory, "AudioPilot.exe")));
        using var lease = await PortableDelta.OpenVerifiedAsync(fixture.Delta, fixture.Authorization.Delta!, token);
        using var prepared = new VerifiedLocalUpdate(() => fixture.Authorization, fixture.Authorization, fixture.Delta, lease,
            preparedGeneration: fixture.Generation, baseVersion: "1.0.0");
        var rollback = await portable.ApplyAsync(prepared, (folder, _) =>
        {
            Assert.Equal("after", File.ReadAllText(Path.Combine(folder, "AudioPilot.exe")));
            Assert.Equal("keep", File.ReadAllText(Path.Combine(folder, "nested", "reuse.txt")));
            Assert.False(File.Exists(Path.Combine(folder, "obsolete.txt")));
            Assert.True(portable.ReadState().PendingHealth);
            return Task.FromResult(false);
        }, token);
        Assert.True(rollback.Recovered);
        Assert.Equal(original.Current, portable.ReadState().Current);
        Assert.Equal("before", File.ReadAllText(Path.Combine(originalDirectory, "AudioPilot.exe")));
    }

    [Fact]
    public async Task DeltaRejectsModifiedBaselineEvenWhenThatFileWouldBeReplaced()
    {
        using var fixture = new Fixture();
        CancellationToken token = TestContext.Current.CancellationToken;
        await fixture.CreateAsync(token);
        string baseline = fixture.Workspace.Resolve("baseline");
        ZipFile.ExtractToDirectory(fixture.Baseline, baseline);
        File.WriteAllText(Path.Combine(baseline, "AudioPilot.exe"), "edited");
        await Assert.ThrowsAsync<InvalidDataException>(() => PortableDelta.StageAsync(fixture.Workspace, baseline, fixture.Generation,
            fixture.Delta, fixture.Authorization, "1.0.0", token));
        Assert.Equal("edited", File.ReadAllText(Path.Combine(baseline, "AudioPilot.exe")));
    }

    [Fact]
    public async Task PreparedDeltaRejectsChangedFilesBeforeThePointerCanSwitch()
    {
        using var fixture = new Fixture();
        CancellationToken token = TestContext.Current.CancellationToken;
        await fixture.CreateAsync(token);
        var portable = new PortableDeployment(fixture.Workspace);
        var baseline = await portable.ApplyAsync(fixture.Baseline, new FileInfo(fixture.Baseline).Length, Hash(fixture.Baseline),
            "1.0.0", (_, _) => Task.FromResult(true), token);
        await PortableDelta.StageAsync(fixture.Workspace, fixture.Workspace.Resolve("versions/" + baseline.Current),
            fixture.Generation, fixture.Delta, fixture.Authorization, "1.0.0", token);
        File.WriteAllText(fixture.Workspace.Resolve($"job-delta/{fixture.Generation}/AudioPilot.exe"), "edited");
        using var lease = await PortableDelta.OpenVerifiedAsync(fixture.Delta, fixture.Authorization.Delta!, token);
        using var prepared = new VerifiedLocalUpdate(() => fixture.Authorization, fixture.Authorization, fixture.Delta, lease,
            preparedGeneration: fixture.Generation, baseVersion: "1.0.0");
        await Assert.ThrowsAsync<InvalidDataException>(() => portable.ApplyAsync(prepared,
            (_, _) => throw new InvalidOperationException("Unverified candidate launched."), token));
        Assert.Equal(baseline.Current, portable.ReadState().Current);
        Assert.False(Directory.Exists(fixture.Workspace.Resolve("versions/" + fixture.Generation)));
    }

    [Fact]
    public async Task PortableDeltaTransfersAndVerifiesSignedPayloadManifest()
    {
        CancellationToken token = TestContext.Current.CancellationToken;
        string root = Path.Combine(Path.GetTempPath(), "AudioPilot-signed-delta-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(root);
        try
        {
            using var cert = WindowsUpdatePublisherTests.CreateCodeSigningCertificate("CN=AudioPilot");
            string certHash = cert.GetCertHashString(HashAlgorithmName.SHA256);
            var policy = new WindowsPublisherPolicy(certHash, PinnedSelfSigned: true);

            string baseDir = Path.Combine(root, "base");
            string targetDir = Path.Combine(root, "target");
            Directory.CreateDirectory(Path.Combine(baseDir, "es"));
            Directory.CreateDirectory(Path.Combine(targetDir, "es"));
            foreach (string name in WindowsUpdatePublisherTests.RequiredEntries)
            {
                File.WriteAllText(Path.Combine(baseDir, name), "base:" + name);
                File.WriteAllText(Path.Combine(targetDir, name), "target:" + name);
            }
            File.WriteAllText(Path.Combine(baseDir, "es", "AudioPilot.Core.resources.dll"), "es-v1");
            File.WriteAllText(Path.Combine(targetDir, "es", "AudioPilot.Core.resources.dll"), "es-v2");
            File.WriteAllText(Path.Combine(baseDir, "coreclr.dll"), "shared-runtime");
            File.WriteAllText(Path.Combine(targetDir, "coreclr.dll"), "shared-runtime");
            WindowsUpdatePublisherTests.WriteSignedManifest(baseDir, cert);
            WindowsUpdatePublisherTests.WriteSignedManifest(targetDir, cert);

            string baseZip = Path.Combine(root, "base.zip");
            string targetZip = Path.Combine(root, "target.zip");
            string deltaZip = Path.Combine(root, PortableDelta.Name("target.zip", "1.0.0"));
            ZipFile.CreateFromDirectory(baseDir, baseZip);
            ZipFile.CreateFromDirectory(targetDir, targetZip);
            await PortableDelta.CreateAsync(baseZip, targetZip, "1.0.0", deltaZip, token);

            var workspace = new OwnedWorkspace(Path.Combine(root, "work"));
            var portable = new PortableDeployment(workspace);
            var baseline = await portable.ApplyAsync(baseZip, new FileInfo(baseZip).Length, Hash(baseZip),
                "1.0.0", (_, _) => Task.FromResult(true), token);

            UpdateArtifact targetArtifact = new("target.zip", "portable", "win-x64", "self-contained", new FileInfo(targetZip).Length, Hash(targetZip));
            var unsignedAuth = new AuthorizedUpdate("1.0.1", targetArtifact,
                Delta: targetArtifact with { FileName = Path.GetFileName(deltaZip), Length = new FileInfo(deltaZip).Length, Sha256 = Hash(deltaZip) });
            string generation = "1.0.1_" + Guid.NewGuid().ToString("N");
            await PortableDelta.StageAsync(workspace, workspace.Resolve("versions/" + baseline.Current),
                generation, deltaZip, unsignedAuth, "1.0.0", token);

            string staged = workspace.Resolve(Path.Combine(PortableDelta.DirectoryName, generation));
            WindowsUpdatePublisher.VerifyPortableDirectory(staged, policy, static (_, _) => { }, token);

            // Tampering with an unchanged reused runtime DLL in the staged delta generation must fail manifest verification.
            File.WriteAllText(Path.Combine(staged, "coreclr.dll"), "tampered-runtime");
            Assert.Throws<InvalidDataException>(() =>
                WindowsUpdatePublisher.VerifyPortableDirectory(staged, policy, static (_, _) => { }, token));

            // Staging with a publisher policy when the delta lacks a manifest must fail closed.
            File.Delete(Path.Combine(staged, WindowsUpdatePublisher.PayloadManifestFileName));
            Assert.Throws<InvalidDataException>(() =>
                WindowsUpdatePublisher.VerifyPortableDirectory(staged, policy, static (_, _) => { }, token));
        }
        finally
        {
            OwnedWorkspace.CheckAncestors(root);
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task OpenVerifiedAsync_RejectsTamperedDeltaArchive()
    {
        using var fixture = new Fixture();
        CancellationToken token = TestContext.Current.CancellationToken;
        await fixture.CreateAsync(token);
        UpdateArtifact expected = fixture.Authorization.Delta!;

        // Append a byte so length & hash mismatch the TUF artifact metadata.
        await File.AppendAllTextAsync(fixture.Delta, "x", token);
        await Assert.ThrowsAsync<InvalidDataException>(() => PortableDelta.OpenVerifiedAsync(fixture.Delta, expected, token));
    }

    [Fact]
    public async Task StageAsync_RejectsMissingOrExtraBaselineFiles()
    {
        using var fixture = new Fixture();
        CancellationToken token = TestContext.Current.CancellationToken;
        await fixture.CreateAsync(token);
        string baseline = fixture.Workspace.Resolve("baseline");
        ZipFile.ExtractToDirectory(fixture.Baseline, baseline);

        File.WriteAllText(Path.Combine(baseline, "unexpected.txt"), "extra");
        await Assert.ThrowsAsync<InvalidDataException>(() => PortableDelta.StageAsync(
            fixture.Workspace, baseline, fixture.Generation, fixture.Delta, fixture.Authorization, "1.0.0", token));

        File.Delete(Path.Combine(baseline, "unexpected.txt"));
        File.Delete(Path.Combine(baseline, "obsolete.txt"));
        await Assert.ThrowsAsync<InvalidDataException>(() => PortableDelta.StageAsync(
            fixture.Workspace, baseline, fixture.Generation, fixture.Delta, fixture.Authorization, "1.0.0", token));
    }

    [Theory]
    [InlineData("missing-manifest")]
    [InlineData("traversal-entry")]
    public async Task StageAsync_RejectsMalformedOrUnsafeDeltaArchives(string scenario)
    {
        using var fixture = new Fixture();
        CancellationToken token = TestContext.Current.CancellationToken;
        await fixture.CreateAsync(token);
        string baseline = fixture.Workspace.Resolve("baseline");
        ZipFile.ExtractToDirectory(fixture.Baseline, baseline);

        string badDelta = fixture.Workspace.Resolve($"{scenario}.delta.zip");
        using (var fs = File.Create(badDelta))
        using (var zip = new ZipArchive(fs, ZipArchiveMode.Create))
        {
            string entryName = scenario == "traversal-entry" ? "../escape.txt" : "files/AudioPilot.exe";
            using var writer = new StreamWriter(zip.CreateEntry(entryName).Open());
            writer.Write("bad");
        }

        UpdateArtifact badArtifact = fixture.Authorization.Delta! with
        {
            FileName = Path.GetFileName(badDelta),
            Length = new FileInfo(badDelta).Length,
            Sha256 = Hash(badDelta),
        };
        AuthorizedUpdate badAuth = fixture.Authorization with { Delta = badArtifact };

        await Assert.ThrowsAsync<InvalidDataException>(() => PortableDelta.StageAsync(
            fixture.Workspace, baseline, fixture.Generation, badDelta, badAuth, "1.0.0", token));
    }

    private static string Hash(string path) { using var stream = File.OpenRead(path); return Convert.ToHexString(SHA256.HashData(stream)); }

    private sealed class Fixture : IDisposable
    {
        private readonly string _root = Path.Combine(Path.GetTempPath(), "AudioPilot-delta-" + Guid.NewGuid().ToString("N"));
        public OwnedWorkspace Workspace { get; }
        public string Baseline => Path.Combine(_root, "baseline.zip");
        private string Target => Path.Combine(_root, "target.zip");
        public string Delta => Path.Combine(_root, PortableDelta.Name("target.zip", "1.0.0"));
        public string Generation { get; } = "1.0.1_" + Guid.NewGuid().ToString("N");
        public AuthorizedUpdate Authorization
        {
            get
            {
                UpdateArtifact target = new("target.zip", "portable", "win-x64", "self-contained", new FileInfo(Target).Length, Hash(Target));
                return new("1.0.1", target, Delta: target with { FileName = Path.GetFileName(Delta), Length = new FileInfo(Delta).Length, Sha256 = Hash(Delta) });
            }
        }
        public Fixture()
        {
            Directory.CreateDirectory(_root);
            Workspace = new(Path.Combine(_root, "work"));
        }
        public async Task CreateAsync(CancellationToken token)
        {
            Write(Baseline, ("AudioPilot.exe", "before"), ("nested/reuse.txt", "keep"), ("obsolete.txt", "delete"));
            Write(Target, ("AudioPilot.exe", "after"), ("nested/reuse.txt", "keep"));
            await PortableDelta.CreateAsync(Baseline, Target, "1.0.0", Delta, token);
        }
        private static void Write(string path, params (string Name, string Text)[] files)
        {
            using var bytes = File.Create(path);
            using var archive = new ZipArchive(bytes, ZipArchiveMode.Create);
            foreach (var (name, text) in files)
            {
                using var writer = new StreamWriter(archive.CreateEntry(name).Open());
                writer.Write(text);
            }
        }
        public void Dispose()
        {
            OwnedWorkspace.CheckAncestors(_root);
            Directory.Delete(_root, recursive: true);
        }
    }
}
