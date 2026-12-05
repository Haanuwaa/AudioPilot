using System.Collections.Concurrent;
using System.Collections.Frozen;
using System.Diagnostics.CodeAnalysis;
using System.Runtime.InteropServices;
using AudioPilot.Constants;
using AudioPilot.Logging;

namespace AudioPilot.Platform
{
    public static partial class AudioDeviceHelper
    {
        public readonly record struct PackagedAppIdentity(
            string DisplayName,
            string AppUserModelId,
            string PackageFamilyName,
            string AppId)
        {
            internal Func<byte[]?>? LoadIconBytes { get; init; }
        }
        public readonly record struct VisibleWindowMetadata(string Title, string ClassName);
        public readonly record struct VisibleWindowHandleMetadata(nint WindowHandle, int ProcessId, string Title, string ClassName);

        private const int MAX_PARENT_DEPTH = 20;

        private static readonly NativePropertyKey PKEY_AppUserModel_ID = new(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), 5);

        [LibraryImport("shell32.dll")]
        private static partial int SHGetPropertyStoreForWindow(
            IntPtr hwnd,
            ref Guid riid,
            out IntPtr ppv);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool EnumWindows(EnumWindowsProc lpEnumFunc, IntPtr lParam);

        [LibraryImport("user32.dll")]
        private static partial uint GetWindowThreadProcessId(IntPtr hWnd, out uint lpdwProcessId);

        [LibraryImport("user32.dll", EntryPoint = "GetWindowTextW")]
        private static unsafe partial int GetWindowText(IntPtr hWnd, char* lpString, int nMaxCount);

        [LibraryImport("user32.dll", EntryPoint = "GetClassNameW")]
        private static unsafe partial int GetClassName(IntPtr hWnd, char* lpClassName, int nMaxCount);

        [LibraryImport("user32.dll", EntryPoint = "GetWindowTextLengthW")]
        private static partial int GetWindowTextLength(IntPtr hWnd);

        [LibraryImport("user32.dll")]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool IsWindowVisible(IntPtr hWnd);

        private delegate bool EnumWindowsProc(IntPtr hWnd, IntPtr lParam);

        private static readonly FrozenDictionary<int, string> HResultLookup =
            new Dictionary<int, string>
            {
                { unchecked((int)0x80070490), "Element not found (ERROR_NOT_FOUND)" },
                { unchecked((int)0x80070005), "Access denied (E_ACCESSDENIED)" },
                { unchecked((int)0x8007000E), "Out of memory (E_OUTOFMEMORY)" },
                { unchecked((int)0x800706BA), "RPC server unavailable (RPC_S_SERVER_UNAVAILABLE)" },
                { unchecked((int)0x800706BF), "RPC call failed (RPC_S_CALL_FAILED)" },
                { unchecked((int)0x80040154), "Class not registered (REGDB_E_CLASSNOTREG)" },
                { unchecked((int)0x800401F0), "Not initialized (CO_E_NOTINITIALIZED)" },
                { unchecked((int)0x800401F3), "Invalid class string (CO_E_CLASSSTRING)" },
                { unchecked((int)0x800401F5), "Object not registered (CO_E_OBJNOTREG)" },
                { unchecked((int)0x8007048F), "Device not connected (ERROR_DEVICE_NOT_CONNECTED)" },
                { unchecked((int)0x800704A6), "System shutdown scheduled (ERROR_SHUTDOWN_IS_SCHEDULED)" },
                { unchecked((int)0x8007045B), "System shutdown (ERROR_SHUTDOWN_IN_PROGRESS)" },
                { unchecked((int)0x88890001), "Client not initialized (AUDCLNT_E_NOT_INITIALIZED)" },
                { unchecked((int)0x88890002), "Client already initialized (AUDCLNT_E_ALREADY_INITIALIZED)" },
                { unchecked((int)0x88890003), "Wrong endpoint type (AUDCLNT_E_WRONG_ENDPOINT_TYPE)" },
                { unchecked((int)0x88890004), "Device invalidated (AUDCLNT_E_DEVICE_INVALIDATED)" },
                { unchecked((int)0x88890006), "Buffer size error (AUDCLNT_E_BUFFER_SIZE_ERROR)" },
                { unchecked((int)0x8889000A), "Device in use (AUDCLNT_E_DEVICE_IN_USE)" },
                { unchecked((int)0x8889000F), "Endpoint creation failed (AUDCLNT_E_ENDPOINT_CREATE_FAILED)" },
                { unchecked((int)0x88890010), "Audio service not running (AUDCLNT_E_SERVICE_NOT_RUNNING)" },
                { unchecked((int)0x88890017), "CPU usage exceeded (AUDCLNT_E_CPUUSAGE_EXCEEDED)" },
                { unchecked((int)0x88890021), "Invalid stream flag (AUDCLNT_E_INVALID_STREAM_FLAG)" }
            }.ToFrozenDictionary();

        private readonly record struct CacheEntry(string? Value, long Expiry, long? ProcessStartedUtcTicks = null);
        private readonly record struct ProcessNameResolution(string? Name, ProcessNameResolutionSource Source);

        private enum ProcessNameResolutionSource
        {
            Window,
            FileDescription,
            SanitizedProcessName,
        }

        private static readonly long CacheExpiryTicks =
            (long)TimeSpan.FromMinutes(AppConstants.Timing.CacheEntryExpiryMinutes).TotalMilliseconds;
        private static readonly long FileDescriptionCacheExpiryTicks =
            (long)TimeSpan.FromSeconds(AppConstants.Timing.ProcessCacheTtlSeconds).TotalMilliseconds;

        private static readonly long WindowPidMapCacheDuration =
            (long)TimeSpan.FromSeconds(AppConstants.Timing.SessionCacheShortTtlSeconds).TotalMilliseconds;
        private static readonly long PackagedAppInventoryCacheDuration =
            (long)TimeSpan.FromMinutes(AppConstants.Timing.PackagedAppInventoryCacheMinutes).TotalMilliseconds;
        private const int MaxWindowPidMapCacheEntries = AppConstants.Limits.MaxPidProcessMapEntries;
        private const int MaxPackagedAppInventoryCacheEntries = AppConstants.Limits.MaxPackagedAppInventoryEntries;
        private const int MaxFileDescriptionCacheEntries = AppConstants.Limits.MaxFileDescriptionCacheEntries;
        private const int MaxAumidCacheEntries = AppConstants.Limits.MaxAumidCacheEntries;
        private const int CacheTrimIntervalMask = 0x3F;

        private static ConcurrentDictionary<int, CacheEntry> FileDescriptionCache = new();
        private static ConcurrentDictionary<string, CacheEntry> AumidCache = new();
        private static Dictionary<IntPtr, uint>? WindowPidMapCache;
        private static IReadOnlyList<PackagedAppIdentity>? PackagedAppInventoryCache;
        private static readonly Lock WindowPidMapCacheLock = new();
        private static readonly Lock PackagedAppInventoryLock = new();
        private static long WindowPidMapCacheExpiry;
        private static long PackagedAppInventoryCacheExpiry;
        private static int CacheTrimCounter;

        internal static IReadOnlyDictionary<IntPtr, uint>? WindowPidMapCacheForTests => WindowPidMapCache;
        internal static long WindowPidMapCacheExpiryForTests => Volatile.Read(ref WindowPidMapCacheExpiry);
        internal static IReadOnlyList<PackagedAppIdentity>? PackagedAppInventoryCacheForTests => PackagedAppInventoryCache;
        internal static long PackagedAppInventoryCacheExpiryForTests => Volatile.Read(ref PackagedAppInventoryCacheExpiry);

        internal static void SeedFileDescriptionCacheForTests(int pid, string? value, long expiry, long? processStartedUtcTicks = null)
        {
            FileDescriptionCache[pid] = new CacheEntry(value, expiry, processStartedUtcTicks);
        }

        internal static bool TryGetFileDescriptionCacheEntryForTests(int pid, out string? value, out long expiry)
        {
            if (FileDescriptionCache.TryGetValue(pid, out CacheEntry entry))
            {
                value = entry.Value;
                expiry = entry.Expiry;
                return true;
            }

            value = null;
            expiry = 0;
            return false;
        }

        internal static void SeedAumidCacheForTests(string aumid, string? value, long expiry)
        {
            AumidCache[aumid] = new CacheEntry(value, expiry);
        }

        internal static bool TryGetAumidCacheEntryForTests(string aumid, out string? value, out long expiry)
        {
            if (AumidCache.TryGetValue(aumid, out CacheEntry entry))
            {
                value = entry.Value;
                expiry = entry.Expiry;
                return true;
            }

            value = null;
            expiry = 0;
            return false;
        }

        internal static void SeedWindowPidMapCacheForTests(IReadOnlyDictionary<IntPtr, uint> cache, long expiry)
        {
            WindowPidMapCache = cache.ToDictionary(static pair => pair.Key, static pair => pair.Value);
            Volatile.Write(ref WindowPidMapCacheExpiry, expiry);
        }

        internal static void SeedPackagedAppInventoryCacheForTests(IReadOnlyList<PackagedAppIdentity> cache, long expiry)
        {
            PackagedAppInventoryCache = cache;
            Volatile.Write(ref PackagedAppInventoryCacheExpiry, expiry);
        }

        private static void Trace(string message)
        {
            var logger = Logger.Instance;
            if (!logger.IsEnabled(LogLevel.Trace))
                return;

            logger.Trace("AudioDeviceHelper", message);
        }

        private static void Trace(Func<string> messageFactory)
        {
            var logger = Logger.Instance;
            if (!logger.IsEnabled(LogLevel.Trace))
                return;

            logger.Trace("AudioDeviceHelper", messageFactory());
        }

        private static void StoreCacheEntry<TKey>(
            ConcurrentDictionary<TKey, CacheEntry> cache,
            TKey key,
            string? value,
            long now,
            long cacheDuration,
            long? processStartedUtcTicks = null)
            where TKey : notnull
        {
            cache[key] = new CacheEntry(value, now + Math.Max(0, cacheDuration), processStartedUtcTicks);
            TrimCachesIfNeeded(now);
        }

        private static bool TryGetCachedValue<TKey>(ConcurrentDictionary<TKey, CacheEntry> cache, TKey key, long now, out string? value,
            long? processStartedUtcTicks = null)
            where TKey : notnull
        {
            if (cache.TryGetValue(key, out CacheEntry cached) && cached.Expiry > now && cached.ProcessStartedUtcTicks == processStartedUtcTicks)
            {
                value = cached.Value;
                return true;
            }

            cache.TryRemove(new KeyValuePair<TKey, CacheEntry>(key, cached));
            value = null;
            return false;
        }

        private static string? StoreCachedLookupResult<TKey>(ConcurrentDictionary<TKey, CacheEntry> cache, TKey key, string? value, long now)
            where TKey : notnull
        {
            return StoreCachedLookupResult(cache, key, value, now, CacheExpiryTicks);
        }

        private static string? StoreCachedLookupResult<TKey>(
            ConcurrentDictionary<TKey, CacheEntry> cache,
            TKey key,
            string? value,
            long now,
            long cacheDuration,
            long? processStartedUtcTicks = null)
            where TKey : notnull
        {
            StoreCacheEntry(cache, key, value, now, cacheDuration, processStartedUtcTicks);
            return value;
        }

        private static bool TryGetExpiringSnapshot<T>(T? cachedValue, long expiry, long now, [NotNullWhen(true)] out T? value)
            where T : class
        {
            if (cachedValue != null && expiry > now)
            {
                value = cachedValue;
                return true;
            }

            value = null;
            return false;
        }

        private static T PublishExpiringSnapshot<T>(ref T? cache, ref long expiry, T value, long duration, long now)
            where T : class
        {
            Interlocked.Exchange(ref cache, value);
            Interlocked.Exchange(ref expiry, now + duration);
            return value;
        }

        private static long PackagedAppInventoryGeneration;

        public static void ClearCaches(bool waitForPackagedAppDiscovery = true)
        {
            Interlocked.Exchange(ref FileDescriptionCache, new ConcurrentDictionary<int, CacheEntry>());
            Interlocked.Exchange(ref AumidCache, new ConcurrentDictionary<string, CacheEntry>());
            ClearWindowPidMapCache();
            ClearPackagedAppInventoryCache(waitForDiscovery: waitForPackagedAppDiscovery);
            Logger.Instance.Info("AudioDeviceHelper", "All caches cleared");
        }

        internal static void ClearPackagedAppInventoryCache(bool waitForDiscovery = true)
        {
            Interlocked.Increment(ref PackagedAppInventoryGeneration);
            if (!waitForDiscovery)
            {
                Interlocked.Exchange(ref PackagedAppInventoryCache, null);
                Interlocked.Exchange(ref PackagedAppInventoryCacheExpiry, 0);
                return;
            }

            PackagedAppInventoryLock.Enter();
            try
            {
                Interlocked.Exchange(ref PackagedAppInventoryCache, null);
                Interlocked.Exchange(ref PackagedAppInventoryCacheExpiry, 0);
            }
            finally { PackagedAppInventoryLock.Exit(); }
        }

        private static void ClearWindowPidMapCache()
        {
            lock (WindowPidMapCacheLock)
            {
                Interlocked.Exchange(ref WindowPidMapCache, null);
                Interlocked.Exchange(ref WindowPidMapCacheExpiry, 0);
            }
        }

        internal static void TrimCachesForHiddenMode()
        {
            long now = Environment.TickCount64;
            TrimCache(FileDescriptionCache, MaxFileDescriptionCacheEntries, now);
            TrimCache(AumidCache, MaxAumidCacheEntries, now);
            ClearWindowPidMapCache();
            ClearPackagedAppInventoryCache(waitForDiscovery: false);
        }

        private static void TrimCachesIfNeeded(long now)
        {
            if ((Interlocked.Increment(ref CacheTrimCounter) & CacheTrimIntervalMask) != 0)
                return;

            TrimCache(FileDescriptionCache, MaxFileDescriptionCacheEntries, now);
            TrimCache(AumidCache, MaxAumidCacheEntries, now);
        }

        private static void TrimCache<TKey>(ConcurrentDictionary<TKey, CacheEntry> cache, int maxEntries, long now)
            where TKey : notnull
        {
            if (cache.Count <= maxEntries)
                return;

            foreach (var kvp in cache)
            {
                if (kvp.Value.Expiry <= now)
                    cache.TryRemove(kvp);
            }

            int countAfterExpiryTrim = cache.Count;
            if (countAfterExpiryTrim <= maxEntries)
                return;

            int overflow = countAfterExpiryTrim - maxEntries;
            var oldestByExpiry = new List<KeyValuePair<TKey, CacheEntry>>(countAfterExpiryTrim);
            foreach (var kvp in cache)
            {
                oldestByExpiry.Add(kvp);
            }

            oldestByExpiry.Sort(static (left, right) => left.Value.Expiry.CompareTo(right.Value.Expiry));
            int removals = Math.Min(overflow, oldestByExpiry.Count);
            for (int i = 0; i < removals; i++)
            {
                cache.TryRemove(oldestByExpiry[i]);
            }
        }

        public static void LogComException(ILogger logger, string methodName, COMException ex)
        {
            logger.Error(
                "AudioDeviceService",
                () => $"COM Exception - HRESULT: 0x{ex.ErrorCode:X8}, Type: {ex.GetType().Name}",
                methodName,
                ex);

            if (HResultLookup.TryGetValue(ex.ErrorCode, out var message))
                logger.Trace("AudioDeviceService", () => $"  -> {message}", methodName);
            else
                logger.Trace(
                    "AudioDeviceService",
                    "  -> Unknown HRESULT - You may need to look up this code",
                    methodName);
        }

        public static void LogException(ILogger logger, string methodName, Exception ex)
        {
            logger.Error(
                "AudioDeviceService",
                () => $"Exception - Type: {ex.GetType().Name}",
                methodName,
                ex);

            if (ex.InnerException != null)
            {
                logger.Trace(
                    "AudioDeviceService",
                    () => $"  -> Inner Exception: {ex.InnerException.GetType().Name}",
                    methodName);
            }
        }

    }
}
