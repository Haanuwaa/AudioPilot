using System.Collections.Concurrent;
using System.Diagnostics;
using AudioPilot.Constants;
using AudioPilot.Logging;
using NAudio.CoreAudioApi;

namespace AudioPilot.Services.Audio
{
    internal sealed class AudioSessionProcessCacheCoordinator(
        Logger logger,
        TimeSpan cacheEntryTtl,
        TimeProvider? timeProvider = null,
        Func<uint, long?>? processIdentityProvider = null) : IDisposable
    {
        internal readonly record struct CacheEntry(
            string ProcessName,
            string? DisplayName,
            string? MainWindowTitle,
            long TimestampTicks,
            long? ProcessStartedUtcTicks = null)
        {
            public bool IsExpired(long nowTimestampTicks, long ttlTicks)
            {
                long elapsedTicks = nowTimestampTicks - TimestampTicks;
                return elapsedTicks < 0 || elapsedTicks > ttlTicks;
            }

            // Publication stamps the finished lookup, using the same clock as expiry.
            public static CacheEntry Create(string processName, string? displayName, string? mainWindowTitle) =>
                new(processName, displayName, mainWindowTitle, 0);
        }

        internal readonly record struct SessionProcessMetadata(
            string ProcessName,
            string DisplayName,
            string? MainWindowTitle);

        private readonly Logger _logger = logger;
        private readonly long _cacheEntryTtlTicks = Math.Max(0, cacheEntryTtl.Ticks);
        private readonly TimeProvider _clock = timeProvider ?? TimeProvider.System;
        private readonly Func<uint, long?> _processIdentityProvider = processIdentityProvider ?? ProcessEnumerationHelper.TryGetStartTimeUtcTicks;
        private readonly ConcurrentDictionary<uint, CacheEntry> _processCache = new();
        private readonly Lock _cachePublicationLock = new();
        private long _generation;
        private const int MaxProcessCacheEntries = AppConstants.Limits.MaxProcessCacheEntries;
        private static readonly TimeSpan CleanupInterval = TimeSpan.FromMilliseconds(AppConstants.Timing.CacheCleanupIntervalMs);
        private ITimer? _expiry;
        private bool _cacheActive = true;
        private volatile bool _disposed;

        internal int ProcessCacheCount => _processCache.Count;

        internal (string ProcessName, string? DisplayName, string? MainWindowTitle, long TimestampTicks)? GetCachedProcessInfo(uint pid)
        {
            if (!_disposed && _processCache.TryGetValue(pid, out var entry) &&
                !entry.IsExpired(GetMonotonicTimestampTicks(), _cacheEntryTtlTicks) &&
                entry.ProcessStartedUtcTicks is long started && _processIdentityProvider(pid) == started)
            {
                return (entry.ProcessName, entry.DisplayName, entry.MainWindowTitle, entry.TimestampTicks);
            }

            return null;
        }

        internal bool IsCacheEntryExpired(long timestampTicks) =>
            new CacheEntry(string.Empty, null, null, timestampTicks)
                .IsExpired(GetMonotonicTimestampTicks(), _cacheEntryTtlTicks);

        internal void AddProcessCacheEntryForTests(uint pid, string processName, string? displayName, string? mainWindowTitle, long timestampTicks)
        {
            _processCache[pid] = new CacheEntry(processName, displayName, mainWindowTitle, timestampTicks);
        }

        internal void TrimProcessCacheForTests()
        {
            TrimProcessCacheIfNeeded();
        }

        internal bool TryGetOrAddEntry(
            uint processId,
            Func<CacheEntry?> cacheEntryFactory,
            out CacheEntry entry)
        {
            if (_disposed)
            {
                entry = default;
                return false;
            }
            long generation = Volatile.Read(ref _generation);
            long? started = _processIdentityProvider(processId);
            if (_processCache.TryGetValue(processId, out var cachedEntry) &&
                started.HasValue && cachedEntry.ProcessStartedUtcTicks == started &&
                !cachedEntry.IsExpired(GetMonotonicTimestampTicks(), _cacheEntryTtlTicks))
            {
                entry = cachedEntry;
                return true;
            }

            CacheEntry? createdEntry = cacheEntryFactory();
            if (createdEntry == null)
            {
                entry = default;
                return false;
            }

            entry = createdEntry.Value with { TimestampTicks = GetMonotonicTimestampTicks(), ProcessStartedUtcTicks = started };
            lock (_cachePublicationLock)
            {
                if (_disposed)
                {
                    entry = default;
                    return false;
                }
                // A hidden mixer may still be queried by other features. Return the metadata for
                // that request without retaining a process title until the next window opens.
                if (!_cacheActive || generation != _generation) return true;
                if (started.HasValue)
                {
                    _processCache[processId] = entry;
                    _expiry ??= ScheduleExpiry(generation);
                }
                else if (_processCache.TryRemove(new KeyValuePair<uint, CacheEntry>(processId, cachedEntry)) && _processCache.IsEmpty)
                    StopExpiry();
            }
            if (started.HasValue) TrimProcessCacheIfNeeded();
            return true;
        }

        internal bool TryGetSessionProcessMetadata(
            uint processId,
            AudioSessionControl session,
            AudioSessionService.DeferredWindowPidMap windowPidMap,
            out SessionProcessMetadata metadata)
        {
            metadata = default;

            if (!TryGetOrAddEntry(
                processId,
                () =>
                {
                    (string processName, string? displayName, string? mainWindowTitle) = ResolveProcessInfoSync(processId, session, windowPidMap);
                    return processName == null
                        ? null
                        : CacheEntry.Create(processName, displayName, mainWindowTitle);
                },
                out var cacheEntry))
            {
                return false;
            }

            return TryProjectSessionProcessMetadata(cacheEntry, out metadata);
        }

        private (string processName, string? displayName, string? mainWindowTitle) ResolveProcessInfoSync(
            uint processId,
            AudioSessionControl session,
            AudioSessionService.DeferredWindowPidMap windowPidMap)
        {
            Process? process = null;
            try
            {
                if (!Process.TryGetProcessById((int)processId, out process)) return (null!, null, null);
                string processName = process.ProcessName;
                string? displayName = null;
                try
                {
                    displayName = session.DisplayName;
                }
                catch (Exception ex)
                {
                    _logger.Trace("AudioSessionService", () => $"Failed to get session display name for process {LogPrivacy.Id(processId.ToString())}: {ex.GetType().Name}");
                }
                string? mainWindowTitle = null;

                if (!string.IsNullOrWhiteSpace(displayName))
                {
                    return (AudioDeviceHelper.SanitizeProcessName(processName), displayName, mainWindowTitle);
                }

                try
                {
                    mainWindowTitle = process.MainWindowTitle;
                }
                catch (Exception ex)
                {
                    _logger.Trace("AudioSessionService", () => $"Failed to get MainWindowTitle for process {LogPrivacy.Id(processId.ToString())}: {ex.GetType().Name}");
                }

                if (!string.IsNullOrWhiteSpace(mainWindowTitle) &&
                    !AudioDeviceHelper.IsInternalWindowTitle(mainWindowTitle))
                {
                    displayName = mainWindowTitle;
                }

                if (!string.IsNullOrWhiteSpace(displayName))
                {
                    return (AudioDeviceHelper.SanitizeProcessName(processName), displayName, mainWindowTitle);
                }

                int parentPid = AudioDeviceHelper.GetParentPid((int)processId);
                bool isActualChild = parentPid != 0 && parentPid != (int)processId;
                bool isKnownHelper = AppConstants.Audio.KnownHelperProcesses
                    .Contains(processName);
                bool isChildProcess = isActualChild && isKnownHelper;

                if (isChildProcess)
                {
                    string? registeredName = AudioDeviceHelper.GetProcessRegisteredName((uint)parentPid, 0, windowPidMap.GetOrCreate());
                    if (!string.IsNullOrEmpty(registeredName))
                    {
                        processName = registeredName;
                    }
                    else
                    {
                        using var realAppProcess = AudioDeviceHelper.FindRealAppProcess(process);
                        processName = realAppProcess != null
                            ? AudioDeviceHelper.SanitizeProcessName(realAppProcess.ProcessName)
                            : AudioDeviceHelper.SanitizeProcessName(processName);
                        displayName = AudioDeviceHelper.CapitalizeName(processName);
                    }
                }
                else
                {
                    string? fileDesc = AudioDeviceHelper.GetFileDescription((int)processId);
                    processName = !string.IsNullOrEmpty(fileDesc)
                        ? fileDesc
                        : AudioDeviceHelper.SanitizeProcessName(processName);
                    if (string.IsNullOrEmpty(fileDesc)) displayName = AudioDeviceHelper.CapitalizeName(processName);
                }

                if (string.IsNullOrWhiteSpace(displayName))
                {
                    displayName = processName;
                }

                return (processName, displayName, mainWindowTitle);
            }
            catch (ArgumentException)
            {
                return (null!, null, null);
            }
            catch (InvalidOperationException)
            {
                return (null!, null, null);
            }
            finally
            {
                process?.Dispose();
            }
        }

        internal static bool TryProjectSessionProcessMetadata(
            string processName,
            string? displayName,
            string? mainWindowTitle,
            out SessionProcessMetadata metadata)
        {
            return TryProjectSessionProcessMetadata(CacheEntry.Create(processName, displayName, mainWindowTitle), out metadata);
        }

        internal static bool TryProjectSessionProcessMetadata(CacheEntry cacheEntry, out SessionProcessMetadata metadata)
        {
            string finalDisplayName = AudioDeviceHelper.GetSessionDisplayNameFromCache(
                cacheEntry.ProcessName,
                cacheEntry.DisplayName);

            if (AudioDeviceHelper.ShouldIgnoreSessionFromCache(finalDisplayName, cacheEntry.ProcessName))
            {
                metadata = default;
                return false;
            }

            metadata = new SessionProcessMetadata(
                cacheEntry.ProcessName,
                finalDisplayName,
                cacheEntry.MainWindowTitle);
            return true;
        }

        internal static bool ShouldSkipSelfSession(uint processId, int currentProcessId)
        {
            return processId != 0 && processId == (uint)currentProcessId;
        }

        internal void SetCacheActive(bool active)
        {
            lock (_cachePublicationLock)
            {
                if (_disposed || active == _cacheActive) return;
                _cacheActive = active;
                // Invalidate reads already in flight on either side of a visibility change.
                ClearLocked();
            }
        }

        internal void Clear()
        {
            lock (_cachePublicationLock) ClearLocked();
        }

        private void ClearLocked()
        {
            StopExpiry();
            _processCache.Clear();
        }

        private void StopExpiry()
        {
            _generation++;
            _expiry?.Dispose();
            _expiry = null;
        }

        private ITimer ScheduleExpiry(long generation) => _clock.CreateTimer(
            _ => CleanupExpiredEntries(generation), null, CleanupInterval, Timeout.InfiniteTimeSpan);

        private void CleanupExpiredEntries(long generation)
        {
            // A disposed timer may have an already queued callback. Never let it rearm a new cache.
            lock (_cachePublicationLock)
            {
                if (_generation != generation || _expiry == null) return;
                long now = GetMonotonicTimestampTicks();
                foreach (var kvp in _processCache)
                    if (kvp.Value.IsExpired(now, _cacheEntryTtlTicks)) _processCache.TryRemove(kvp);
                if (_processCache.IsEmpty) StopExpiry();
                else _expiry.Change(CleanupInterval, Timeout.InfiniteTimeSpan);
            }
        }

        private void TrimProcessCacheIfNeeded()
        {
            int count = _processCache.Count;
            if (count <= MaxProcessCacheEntries)
            {
                return;
            }

            var orderedEntries = _processCache.ToArray();
            Array.Sort(orderedEntries, static (left, right) => left.Value.TimestampTicks.CompareTo(right.Value.TimestampTicks));

            int entriesToRemove = count - MaxProcessCacheEntries;
            int removed = 0;
            for (int index = 0; index < orderedEntries.Length && removed < entriesToRemove; index++)
            {
                if (_processCache.TryRemove(orderedEntries[index]))
                {
                    removed++;
                }
            }

            if (removed > 0 && _logger.IsEnabled(LogLevel.Debug))
            {
                _logger.Debug("AudioSessionService", () => $"Trimmed process cache entries: removed={removed}, remaining={_processCache.Count}");
            }
        }

        private long GetMonotonicTimestampTicks() => _clock.GetElapsedTime(0, _clock.GetTimestamp()).Ticks;

        public void Dispose()
        {
            lock (_cachePublicationLock)
            {
                if (_disposed) return;
                _disposed = true;
                ClearLocked();
            }
        }
    }
}
