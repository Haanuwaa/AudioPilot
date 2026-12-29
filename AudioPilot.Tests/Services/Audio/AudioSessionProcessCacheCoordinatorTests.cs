using System.Reflection;
using System.Runtime.InteropServices;
using AudioPilot.Constants;
using AudioPilot.Logging;
using AudioPilot.Tests.Helpers;
using NAudio.CoreAudioApi;

namespace AudioPilot.Tests.Services.Audio;

public sealed class AudioSessionProcessCacheCoordinatorTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void ClearingOrDisposingDuringMetadataRead_DoesNotRepopulateCache(bool dispose)
    {
        using var coordinator = new AudioSessionProcessCacheCoordinator(Logger.Instance, TimeSpan.FromMinutes(1),
            processIdentityProvider: _ => 1);

        bool completed = coordinator.TryGetOrAddEntry(42, () =>
        {
            if (dispose) coordinator.Dispose();
            else coordinator.Clear();
            return AudioSessionProcessCacheCoordinator.CacheEntry.Create("Old", "Old", null);
        }, out _);

        Assert.Equal(!dispose, completed);
        Assert.Equal(0, coordinator.ProcessCacheCount);
        Assert.Null(coordinator.GetCachedProcessInfo(42));
        if (!dispose)
        {
            Assert.True(coordinator.TryGetOrAddEntry(42,
                () => AudioSessionProcessCacheCoordinator.CacheEntry.Create("New", "New", null), out var replacement));
            Assert.Equal("New", replacement.DisplayName);
        }
        else
        {
            Assert.False(coordinator.TryGetOrAddEntry(42, () => throw new InvalidOperationException("Disposed cache must reject work."), out _));
        }
    }

    [Theory]
    [InlineData(200L)]
    [InlineData(null)]
    public void ReusedOrUnverifiablePid_DoesNotInheritCachedMetadata(long? replacementIdentity)
    {
        long? identity = 100;
        string name = "Player A";
        using var coordinator = new AudioSessionProcessCacheCoordinator(Logger.Instance, TimeSpan.FromMinutes(1),
            processIdentityProvider: _ => identity);
        int reads = 0;
        AudioSessionProcessCacheCoordinator.CacheEntry? ReadMetadata()
        {
            reads++;
            return AudioSessionProcessCacheCoordinator.CacheEntry.Create(name, name, null);
        }
        Assert.True(coordinator.TryGetOrAddEntry(42, ReadMetadata, out _));
        Assert.Equal("Player A", coordinator.GetCachedProcessInfo(42)?.DisplayName);

        identity = replacementIdentity;
        name = "Player B";
        Assert.Null(coordinator.GetCachedProcessInfo(42));
        Assert.True(coordinator.TryGetOrAddEntry(42, ReadMetadata, out var replacement));
        Assert.Equal("Player B", replacement.DisplayName);
        Assert.Equal(2, reads);
        Assert.Equal(replacementIdentity.HasValue ? 1 : 0, coordinator.ProcessCacheCount);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public void SessionMetadata_FallsBackWhenOptionalNameReadFailsAndCachesResult(bool failNameRead)
    {
        Type contract = typeof(AudioSessionControl).Assembly.GetType("NAudio.CoreAudioApi.Interfaces.IAudioSessionControl", throwOnError: true)!;
        var proxy = (SessionNameProxy)DispatchProxy.Create(contract, typeof(SessionNameProxy));
        proxy.FailNameRead = failNameRead;
        using var session = (AudioSessionControl)Activator.CreateInstance(typeof(AudioSessionControl),
            BindingFlags.Instance | BindingFlags.Public | BindingFlags.NonPublic, null, [proxy], null)!;
        using var coordinator = new AudioSessionProcessCacheCoordinator(Logger.Instance, TimeSpan.FromMinutes(1));
        var windows = new AudioSessionService.DeferredWindowPidMap(() => new Dictionary<IntPtr, uint>());

        Assert.True(coordinator.TryGetSessionProcessMetadata((uint)Environment.ProcessId, session, windows, out var metadata));
        Assert.False(string.IsNullOrWhiteSpace(metadata.ProcessName));
        Assert.False(string.IsNullOrWhiteSpace(metadata.DisplayName));
        if (!failNameRead) Assert.Equal("Friendly Player", metadata.DisplayName);
        Assert.True(coordinator.TryGetSessionProcessMetadata((uint)Environment.ProcessId, session, windows, out var cached));
        Assert.Equal(metadata, cached);
        Assert.Equal(1, proxy.NameReads);
    }

    public class SessionNameProxy : DispatchProxy
    {
        public bool FailNameRead { get; set; }
        public int NameReads { get; private set; }

        protected override object? Invoke(MethodInfo? targetMethod, object?[]? args)
        {
            if (targetMethod!.Name == "GetDisplayName")
            {
                NameReads++;
                if (FailNameRead) throw new COMException("Optional session name unavailable", unchecked((int)0x80004005));
                args![0] = "Friendly Player";
            }
            return 0;
        }
    }

    [Fact]
    public void ExpiryIsArmedOnPublicationAndStopsWhenTheLastEntryAgesOut()
    {
        using var clock = new ManualTimeProvider();
        using var cache = new AudioSessionProcessCacheCoordinator(Logger.Instance, TimeSpan.FromSeconds(15),
            clock, _ => 1);
        Assert.False(clock.HasActiveTimer);
        Assert.False(cache.TryGetOrAddEntry(42, () => null, out _));
        Assert.False(clock.HasActiveTimer);
        Assert.True(cache.TryGetOrAddEntry(42, Metadata, out _));
        Assert.True(clock.HasActiveTimer);
        var interval = TimeSpan.FromMilliseconds(AppConstants.Timing.CacheCleanupIntervalMs);
        clock.Advance(interval - TimeSpan.FromSeconds(1));
        Assert.Null(cache.GetCachedProcessInfo(42));
        Assert.True(cache.TryGetOrAddEntry(43, Metadata, out _));
        clock.Advance(TimeSpan.FromSeconds(1));
        Assert.Equal(1, cache.ProcessCacheCount);
        Assert.NotNull(cache.GetCachedProcessInfo(43));
        Assert.True(clock.HasActiveTimer);
        clock.Advance(interval);
        Assert.Equal(0, cache.ProcessCacheCount);
        Assert.False(clock.HasActiveTimer);

        Assert.True(cache.TryGetOrAddEntry(42, Metadata, out _));
        Assert.True(clock.HasActiveTimer);
        cache.Dispose();
        Assert.False(clock.HasActiveTimer);
        Assert.Equal(0, cache.ProcessCacheCount);
        cache.SetCacheActive(true);
        Assert.False(cache.TryGetOrAddEntry(42, Metadata, out _));
        Assert.False(clock.HasActiveTimer);
    }

    [Fact]
    public void HiddenReadsServeTheCallerWithoutRetainingProcessTitlesOrSchedulingExpiry()
    {
        using var clock = new ManualTimeProvider();
        using var cache = new AudioSessionProcessCacheCoordinator(Logger.Instance, TimeSpan.FromMinutes(1),
            clock, _ => 1);
        Assert.True(cache.TryGetOrAddEntry(42, Metadata, out _));
        cache.SetCacheActive(false);
        Assert.False(clock.HasActiveTimer);
        Assert.Equal(0, cache.ProcessCacheCount);
        Assert.True(cache.TryGetOrAddEntry(42, Metadata, out var entry));
        Assert.Equal("Tab", entry.MainWindowTitle);
        Assert.Equal(0, cache.ProcessCacheCount);
        Assert.False(clock.HasActiveTimer);

        Assert.True(cache.TryGetOrAddEntry(42, () =>
        {
            cache.SetCacheActive(true);
            return Metadata();
        }, out _));
        Assert.Equal(0, cache.ProcessCacheCount);
        Assert.False(clock.HasActiveTimer);
        Assert.True(cache.TryGetOrAddEntry(42, Metadata, out _));
        cache.SetCacheActive(true);
        Assert.Equal(1, cache.ProcessCacheCount);
        Assert.True(clock.HasActiveTimer);
        cache.Clear();
        Assert.False(clock.HasActiveTimer);
    }

    private static AudioSessionProcessCacheCoordinator.CacheEntry? Metadata() =>
        AudioSessionProcessCacheCoordinator.CacheEntry.Create("Player", "Player", "Tab");

    [Fact]
    public void TrimProcessCacheForTests_TrimsToConfiguredLimit()
    {
        long now = 10_000_000;
        using var coordinator = new AudioSessionProcessCacheCoordinator(
            Logger.Instance,
            TimeSpan.FromMinutes(10));

        for (int index = 0; index < AppConstants.Limits.MaxProcessCacheEntries + 5; index++)
        {
            coordinator.AddProcessCacheEntryForTests(
                (uint)index + 1,
                $"proc-{index}",
                $"Display {index}",
                null,
                now - TimeSpan.FromMinutes(index).Ticks);
        }

        coordinator.TrimProcessCacheForTests();

        Assert.True(coordinator.ProcessCacheCount <= AppConstants.Limits.MaxProcessCacheEntries);
    }

    [Fact]
    public void TryGetOrAddEntry_ExpiresAgainstMonotonicTimestamp()
    {
        using var clock = new ManualTimeProvider();
        using var coordinator = new AudioSessionProcessCacheCoordinator(
            Logger.Instance,
            TimeSpan.FromSeconds(5),
            clock,
            processIdentityProvider: _ => 1);
        int factoryCalls = 0;

        Assert.True(coordinator.TryGetOrAddEntry(
            42,
            () =>
            {
                factoryCalls++;
                return AudioSessionProcessCacheCoordinator.CacheEntry.Create("first", "First", null);
            },
            out _));

        clock.Advance(TimeSpan.FromMilliseconds(4_999));
        Assert.True(coordinator.TryGetOrAddEntry(
            42,
            () =>
            {
                factoryCalls++;
                return AudioSessionProcessCacheCoordinator.CacheEntry.Create("unexpected", "Unexpected", null);
            },
            out AudioSessionProcessCacheCoordinator.CacheEntry cached));
        Assert.Equal("first", cached.ProcessName);

        clock.Advance(TimeSpan.FromMilliseconds(2));
        Assert.True(coordinator.TryGetOrAddEntry(
            42,
            () =>
            {
                factoryCalls++;
                return AudioSessionProcessCacheCoordinator.CacheEntry.Create("second", "Second", null);
            },
            out AudioSessionProcessCacheCoordinator.CacheEntry refreshed));

        Assert.Equal(2, factoryCalls);
        Assert.Equal("second", refreshed.ProcessName);
    }
}
