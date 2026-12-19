using System.Runtime.InteropServices;
using System.Text;
using System.Text.RegularExpressions;
using AudioPilot.Constants;
using AudioPilot.Logging;
using Windows.ApplicationModel;
using Windows.Devices.Enumeration;

namespace AudioPilot.Services.Bluetooth
{
    public interface IBluetoothReconnectService
    {
        Task<bool> TryReconnectPairedAudioDeviceAsync(string deviceName, string opId, string kind, CancellationToken cancellationToken);
        Task<bool> TryReconnectPairedAudioDeviceAsync(string deviceName, string audioEndpointId, string opId, string kind, CancellationToken cancellationToken)
            => TryReconnectPairedAudioDeviceAsync(deviceName, opId, kind, cancellationToken);
        Task<bool> TryReconnectPairedAudioDeviceAsync(string deviceName, CancellationToken cancellationToken);
        Task<bool> TryReconnectUsingAudioEndpointControlAsync(string deviceName, string opId, string kind, CancellationToken cancellationToken);
        Task<bool> TryReconnectUsingAudioEndpointControlAsync(string deviceName, string audioEndpointId, string opId, string kind, CancellationToken cancellationToken)
            => TryReconnectUsingAudioEndpointControlAsync(deviceName, opId, kind, cancellationToken);
    }

    public sealed partial class BluetoothReconnectService : IBluetoothReconnectService
    {
        internal static readonly string[] RequestedProperties =
        [
            "System.Devices.Aep.IsPaired",
            "System.Devices.Aep.IsConnected",
            "System.Devices.Aep.ContainerId"
        ];

        private static readonly string[] MatchNormalizationNoiseTokens =
        [
            "(r)",
            "bluetooth",
            "hands-free ag audio",
            "hands free ag audio",
            "hands-free",
            "hands free",
            "stereo",
            "headset",
            "headphones",
            "speaker",
            "audio",
            "output",
            "input",
            "microphone",
            "\"",
            "'"
        ];

        private readonly Logger _logger;
        private readonly IBluetoothAudioEndpointReconnectFallback _audioEndpointFallback;
        private readonly IBluetoothAssociationEndpointSource _associationEndpointSource;
        private readonly RememberedBluetoothEndpointCache _rememberedAssociationEndpoints = new();
        private readonly Func<string, Guid?> _getContainerId;

        public BluetoothReconnectService()
            : this(Logger.Instance, new BluetoothAudioEndpointReconnectFallback(Logger.Instance), new BluetoothAssociationEndpointSource(Logger.Instance))
        {
        }

        public BluetoothReconnectService(Logger logger)
            : this(logger, new BluetoothAudioEndpointReconnectFallback(logger), new BluetoothAssociationEndpointSource(logger))
        {
        }

        internal BluetoothReconnectService(
            Logger logger,
            IBluetoothAudioEndpointReconnectFallback audioEndpointFallback,
            IBluetoothAssociationEndpointSource? associationEndpointSource = null,
            Func<string, Guid?>? getContainerId = null)
        {
            _logger = logger;
            _audioEndpointFallback = audioEndpointFallback;
            _associationEndpointSource = associationEndpointSource ?? new BluetoothAssociationEndpointSource(logger);
            _getContainerId = getContainerId ?? AudioEndpointIdentity.TryGetContainerId;
        }

        public Task<bool> TryReconnectPairedAudioDeviceAsync(string deviceName, CancellationToken cancellationToken)
        {
            return TryReconnectPairedAudioDeviceAsync(deviceName, opId: "n/a", kind: "unknown", cancellationToken);
        }

        public async Task<bool> TryReconnectPairedAudioDeviceAsync(string deviceName, string opId, string kind, CancellationToken cancellationToken)
        {
            return await TryReconnectPairedAudioDeviceAsync(deviceName, string.Empty, opId, kind, cancellationToken);
        }

        public async Task<bool> TryReconnectPairedAudioDeviceAsync(string deviceName, string audioEndpointId, string opId, string kind, CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return await TryReconnectPairedAudioDeviceAsync(deviceName, audioEndpointId, opId, kind,
                    string.IsNullOrWhiteSpace(deviceName) ? null : ReadContainerId(audioEndpointId), cancellationToken);
            }
            catch (BluetoothDiscoveryException)
            {
                // Keep the public Try contract. The coordinator uses the detailed overload for fallback diagnostics.
                return false;
            }
        }

        internal Guid? ReadContainerId(string endpointId) => _getContainerId(endpointId);

        internal void StopDriverWorker() => (_audioEndpointFallback as BluetoothAudioEndpointReconnectFallback)?.Dispose();

        internal async Task<bool> TryReconnectPairedAudioDeviceAsync(string deviceName, string audioEndpointId, string opId, string kind,
            Guid? containerId, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(deviceName))
            {
                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.Debug("BluetoothReconnect", () => $"{AppConstants.Audio.LogEvents.BluetoothReconnect.Skip} | opId={opId} kind={kind} reason=empty-device-name");
                }

                return false;
            }

            string normalizedExpectedName = NormalizeForMatch(deviceName);
            string rememberedDeviceKey = string.IsNullOrWhiteSpace(audioEndpointId)
                ? ResolveRememberedDeviceKey(deviceName)
                : $"endpoint:{audioEndpointId.Trim()}";
            string rememberedEndpointId = _rememberedAssociationEndpoints.TryGetEndpointId(rememberedDeviceKey, out string cachedEndpointId)
                ? cachedEndpointId
                : string.Empty;

            string? attemptedEndpointId = null;
            bool checkedRememberedId = containerId.HasValue && !string.IsNullOrWhiteSpace(rememberedEndpointId);
            if (checkedRememberedId)
            {
                var (connected, attempted) = await TryReconnectLastSuccessfulAssociationEndpointAsync(
                    deviceName, normalizedExpectedName, rememberedDeviceKey, rememberedEndpointId, opId, kind, containerId, cancellationToken);
                if (connected) return true;
                if (attempted) attemptedEndpointId = rememberedEndpointId;
            }

            IReadOnlyList<BluetoothAssociationEndpointCandidate> devices = checkedRememberedId
                ? await _associationEndpointSource.RefreshAssociationEndpointsAsync(opId, kind, cancellationToken)
                : await _associationEndpointSource.GetAssociationEndpointsAsync(opId, kind, cancellationToken);

            List<BluetoothAssociationEndpointCandidate>? pairedDevices = _logger.IsEnabled(LogLevel.Trace) ? new(devices.Count) : null;
            int pairedCount = 0;
            var candidates = new List<(BluetoothAssociationEndpointCandidate Device, string MatchReason)>();
            for (int index = 0; index < devices.Count; index++)
            {
                BluetoothAssociationEndpointCandidate device = devices[index];
                if (!device.IsPaired) continue;
                pairedCount++;
                pairedDevices?.Add(device);
                if (containerId.HasValue && device.ContainerId != containerId) continue;
                string reason = containerId.HasValue
                    ? "container-id"
                    : ResolveMatchReason(device.Name, deviceName, normalizedExpectedName);
                if (!string.IsNullOrWhiteSpace(reason))
                {
                    candidates.Add((device, reason));
                }
            }

            if (_logger.IsEnabled(LogLevel.Debug))
            {
                _logger.Debug(
                    "BluetoothReconnect",
                    () => $"{AppConstants.Audio.LogEvents.BluetoothReconnect.Candidates} | opId={opId} kind={kind} expected={LogPrivacy.Device(deviceName)} normalizedExpected={LogPrivacy.Label(normalizedExpectedName)} pairedDevices={pairedCount} matched={candidates.Count}");
            }

            if (pairedDevices != null)
            {
                _logger.Trace(
                    "BluetoothReconnect",
                    () => $"{AppConstants.Audio.LogEvents.BluetoothReconnect.Candidates} | opId={opId} kind={kind} pairedNames={BuildCandidateSummary(pairedDevices)} matchedNames={BuildMatchedSummary(candidates)}");
            }

            if (candidates.Count == 0)
            {
                return false;
            }

            List<(BluetoothAssociationEndpointCandidate Candidate, string MatchReason)> prioritizedCandidates =
                candidates.Count == 1 ? candidates : OrderCandidatesByMatchPriority(candidates);
            if (prioritizedCandidates.Count == 0)
            {
                return false;
            }

            int topRank = GetMatchRank(prioritizedCandidates[0].MatchReason);
            int topRankCount = 0;
            for (int index = 0; index < prioritizedCandidates.Count; index++)
            {
                if (GetMatchRank(prioritizedCandidates[index].MatchReason) != topRank)
                {
                    break;
                }

                topRankCount++;
            }

            if (topRankCount > 1)
            {
                if (TryResolveDualModeSameContainerCandidate(prioritizedCandidates, topRankCount, out (BluetoothAssociationEndpointCandidate Candidate, string MatchReason) resolvedDualMode))
                {
                    prioritizedCandidates = [resolvedDualMode];
                    topRankCount = 1;
                }
                else
                {
                    _logger.Warning(
                        "BluetoothReconnect",
                        () => $"{AppConstants.Audio.LogEvents.BluetoothReconnect.Match} | opId={opId} kind={kind} candidate=multiple reason=ambiguous-top-rank matched={candidates.Count} topRank={topRank} topRankCount={topRankCount}");
                    return false;
                }
            }

            cancellationToken.ThrowIfCancellationRequested();
            (BluetoothAssociationEndpointCandidate selected, string selectedReason) = prioritizedCandidates[0];
            if (selected.IsConnected || string.Equals(selected.Id, attemptedEndpointId, StringComparison.OrdinalIgnoreCase)) return false;
            _logger.Debug("BluetoothReconnect", () => $"{AppConstants.Audio.LogEvents.BluetoothReconnect.Match} | opId={opId} kind={kind} candidate={LogPrivacy.Device(selected.Name)} reason={selectedReason}");
            return await TryPairAssociationEndpointCandidateAsync(selected, rememberedDeviceKey, opId, kind, allowRememberedIdUpdate: true, cancellationToken);
        }

        internal static bool TryResolveDualModeSameContainerCandidate(
            IReadOnlyList<(BluetoothAssociationEndpointCandidate Candidate, string MatchReason)> prioritizedCandidates,
            int topRankCount,
            out (BluetoothAssociationEndpointCandidate Candidate, string MatchReason) resolved)
        {
            resolved = default;
            if (topRankCount <= 1 || topRankCount > prioritizedCandidates.Count)
            {
                return false;
            }

            Guid? sharedContainerId = prioritizedCandidates[0].Candidate.ContainerId;
            if (!sharedContainerId.HasValue || sharedContainerId.Value == Guid.Empty)
            {
                return false;
            }

            int classicIndex = -1;
            int classicCount = 0;
            int leCount = 0;
            for (int index = 0; index < topRankCount; index++)
            {
                BluetoothAssociationEndpointCandidate candidate = prioritizedCandidates[index].Candidate;
                if (candidate.ContainerId != sharedContainerId || string.IsNullOrWhiteSpace(candidate.Id))
                {
                    return false;
                }

                if (IsBluetoothLeAssociationEndpointId(candidate.Id))
                {
                    leCount++;
                }
                else
                {
                    classicCount++;
                    classicIndex = index;
                }
            }

            if (classicCount == 1 && leCount >= 1)
            {
                resolved = prioritizedCandidates[classicIndex];
                return true;
            }

            return false;
        }

        private static bool IsBluetoothLeAssociationEndpointId(string? id) =>
            !string.IsNullOrWhiteSpace(id)
            && id.StartsWith("BluetoothLE#", StringComparison.OrdinalIgnoreCase);

        private async Task<(bool Connected, bool Attempted)> TryReconnectLastSuccessfulAssociationEndpointAsync(
            string expectedDeviceName,
            string normalizedExpectedName,
            string rememberedDeviceKey,
            string endpointId,
            string opId,
            string kind,
            Guid? containerId,
            CancellationToken cancellationToken)
        {
            BluetoothAssociationEndpointCandidate? cachedCandidate = await _associationEndpointSource.TryGetAssociationEndpointByIdAsync(
                endpointId,
                opId,
                kind,
                cancellationToken);
            if (cachedCandidate == null)
            {
                _rememberedAssociationEndpoints.ForgetEndpointId(rememberedDeviceKey);
                if (_logger.IsEnabled(LogLevel.Trace))
                {
                    _logger.Trace(
                        "BluetoothReconnect",
                        () => $"{AppConstants.Audio.LogEvents.BluetoothReconnect.Match} | opId={opId} kind={kind} candidate=none reason=cached-id-miss endpointId={LogPrivacy.Id(endpointId)} action=fallback-snapshot");
                }

                return (false, false);
            }

            if (!cachedCandidate.IsPaired || cachedCandidate.IsConnected || cachedCandidate.ContainerId != containerId)
            {
                _rememberedAssociationEndpoints.ForgetEndpointId(rememberedDeviceKey);
                return (false, false);
            }

            string cachedMatchReason = ResolveMatchReason(cachedCandidate.Name, expectedDeviceName, normalizedExpectedName);
            if (!ShouldReuseRememberedAssociationEndpoint(cachedMatchReason))
            {
                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.Debug(
                        "BluetoothReconnect",
                        () => $"{AppConstants.Audio.LogEvents.BluetoothReconnect.Match} | opId={opId} kind={kind} candidate={LogPrivacy.Device(cachedCandidate.Name)} reason=cached-id-rejected matchReason={(string.IsNullOrWhiteSpace(cachedMatchReason) ? "none" : cachedMatchReason)}");
                }

                _rememberedAssociationEndpoints.ForgetEndpointId(rememberedDeviceKey);
                return (false, false);
            }

            if (_logger.IsEnabled(LogLevel.Debug))
            {
                _logger.Debug(
                    "BluetoothReconnect",
                    () => $"{AppConstants.Audio.LogEvents.BluetoothReconnect.Match} | opId={opId} kind={kind} candidate={LogPrivacy.Device(cachedCandidate.Name)} reason=cached-id matchReason={cachedMatchReason}");
            }

            bool connected = await TryPairAssociationEndpointCandidateAsync(cachedCandidate, rememberedDeviceKey, opId, kind, allowRememberedIdUpdate: false, cancellationToken);
            if (connected)
            {
                _rememberedAssociationEndpoints.RememberEndpointId(rememberedDeviceKey, cachedCandidate.Id);
                return (true, true);
            }

            _rememberedAssociationEndpoints.ForgetEndpointId(rememberedDeviceKey);
            return (false, true);
        }

        private async Task<bool> TryObserveAssociationEndpointConnectedAsync(
            BluetoothAssociationEndpointCandidate candidate,
            string opId,
            string kind,
            CancellationToken cancellationToken)
        {
            int probeAttempts = RuntimeTuningConfig.BluetoothReconnectCachedEndpointVisibilityProbeAttempts;
            int probeDelayMs = RuntimeTuningConfig.BluetoothReconnectCachedEndpointVisibilityProbeDelayMs;

            for (int attempt = 1; attempt <= probeAttempts; attempt++)
            {
                cancellationToken.ThrowIfCancellationRequested();

                BluetoothAssociationEndpointCandidate? refreshedCandidate = await _associationEndpointSource.TryGetAssociationEndpointByIdAsync(
                    candidate.Id,
                    opId,
                    kind,
                    cancellationToken);

                cancellationToken.ThrowIfCancellationRequested();
                if (refreshedCandidate?.IsPaired == true && refreshedCandidate.IsConnected
                    && (!candidate.ContainerId.HasValue || refreshedCandidate.ContainerId == candidate.ContainerId))
                {
                    if (_logger.IsEnabled(LogLevel.Debug))
                    {
                        _logger.Debug("BluetoothReconnect", () => $"{AppConstants.Audio.LogEvents.BluetoothReconnect.PairResult} | opId={opId} kind={kind} candidate={LogPrivacy.Device(candidate.Name)} connected=true source=post-pair-observation checks={attempt}");
                    }

                    return true;
                }

                if (attempt < probeAttempts)
                {
                    await Task.Delay(probeDelayMs, cancellationToken);
                }
            }

            return false;
        }

        private async Task<bool> TryPairAssociationEndpointCandidateAsync(
            BluetoothAssociationEndpointCandidate candidate,
            string rememberedDeviceKey,
            string opId,
            string kind,
            bool allowRememberedIdUpdate,
            CancellationToken cancellationToken)
        {
            try
            {
                BluetoothAssociationEndpointPairAttempt result = await candidate.TryPairAsync(cancellationToken);
                cancellationToken.ThrowIfCancellationRequested();

                if (result.Connected)
                {
                    if (allowRememberedIdUpdate && !string.IsNullOrWhiteSpace(rememberedDeviceKey))
                    {
                        _rememberedAssociationEndpoints.RememberEndpointId(rememberedDeviceKey, candidate.Id);
                    }

                    if (_logger.IsEnabled(LogLevel.Debug))
                    {
                        _logger.Debug("BluetoothReconnect", () => $"{AppConstants.Audio.LogEvents.BluetoothReconnect.PairResult} | opId={opId} kind={kind} candidate={LogPrivacy.Device(candidate.Name)} status={result.Status} connected={result.Connected}");
                    }

                    return true;
                }

                if ((string.Equals(result.Status, DevicePairingResultStatus.AlreadyPaired.ToString(), StringComparison.OrdinalIgnoreCase)
                        || string.Equals(result.Status, DevicePairingResultStatus.Paired.ToString(), StringComparison.OrdinalIgnoreCase))
                    && await TryObserveAssociationEndpointConnectedAsync(candidate, opId, kind, cancellationToken))
                {
                    if (allowRememberedIdUpdate && !string.IsNullOrWhiteSpace(rememberedDeviceKey))
                    {
                        _rememberedAssociationEndpoints.RememberEndpointId(rememberedDeviceKey, candidate.Id);
                    }

                    return true;
                }

                if (_logger.IsEnabled(LogLevel.Debug))
                {
                    _logger.Debug("BluetoothReconnect", () => $"{AppConstants.Audio.LogEvents.BluetoothReconnect.PairResult} | opId={opId} kind={kind} candidate={LogPrivacy.Device(candidate.Name)} status={result.Status} connected={result.Connected} hresult=0x{result.HResult:X8} exceptionType={result.ExceptionType ?? "none"}");
                }
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.Warning(
                    "BluetoothReconnect",
                    () => $"{AppConstants.Audio.LogEvents.BluetoothReconnect.PairResult} | opId={opId} kind={kind} candidate={LogPrivacy.Device(candidate.Name)} status=exception exceptionType={ex.GetType().Name} hresult=0x{ex.HResult:X8}",
                    nameof(TryPairAssociationEndpointCandidateAsync),
                    ex);
            }

            return false;
        }

        public async Task<bool> TryReconnectUsingAudioEndpointControlAsync(string deviceName, string opId, string kind, CancellationToken cancellationToken)
            => await TryReconnectUsingAudioEndpointControlAsync(deviceName, string.Empty, opId, kind, cancellationToken);

        public async Task<bool> TryReconnectUsingAudioEndpointControlAsync(string deviceName, string audioEndpointId, string opId, string kind, CancellationToken cancellationToken)
        {
            if (string.IsNullOrWhiteSpace(deviceName))
            {
                return false;
            }

            try
            {
                return await _audioEndpointFallback.TryReconnectAsync(deviceName, audioEndpointId, opId, kind, cancellationToken);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception ex)
            {
                _logger.Warning(
                    "BluetoothReconnect",
                    () => $"{AppConstants.Audio.LogEvents.BluetoothReconnect.FallbackResult} | opId={opId} kind={kind} result=exception",
                    nameof(TryReconnectUsingAudioEndpointControlAsync),
                    ex);
                return false;
            }
        }

        internal static string ResolveMatchReason(string? discoveredName, string expectedName, string normalizedExpected, string? normalizedDiscovered = null)
        {
            if (string.IsNullOrWhiteSpace(discoveredName))
            {
                return string.Empty;
            }

            string discoveredTrimmed = discoveredName.Trim();

            if (string.Equals(discoveredTrimmed, expectedName.Trim(), StringComparison.OrdinalIgnoreCase))
            {
                return "exact";
            }

            if (discoveredTrimmed.Contains(expectedName, StringComparison.OrdinalIgnoreCase)
                || expectedName.Contains(discoveredTrimmed, StringComparison.OrdinalIgnoreCase))
            {
                return "contains";
            }

            normalizedDiscovered ??= NormalizeForMatch(discoveredTrimmed);
            if (string.IsNullOrWhiteSpace(normalizedDiscovered)
                || string.IsNullOrWhiteSpace(normalizedExpected))
            {
                return string.Empty;
            }

            if (string.Equals(normalizedDiscovered, normalizedExpected, StringComparison.OrdinalIgnoreCase))
            {
                return "normalized-equal";
            }

            if (normalizedDiscovered.Contains(normalizedExpected, StringComparison.OrdinalIgnoreCase)
                || normalizedExpected.Contains(normalizedDiscovered, StringComparison.OrdinalIgnoreCase))
            {
                return "normalized-contains";
            }

            return string.Empty;
        }

        internal static string ResolveRememberedDeviceKey(string? value)
        {
            string normalized = NormalizeForMatch(value);
            if (!string.IsNullOrWhiteSpace(normalized))
            {
                return normalized;
            }

            return value?.Trim().ToLowerInvariant() ?? string.Empty;
        }

        internal static int GetMatchRank(string matchReason)
        {
            return matchReason switch
            {
                "exact" => 4,
                "container-id" => 5,
                "endpoint-id" => 6,
                "contains" => 3,
                "normalized-equal" => 2,
                "normalized-contains" => 1,
                _ => 0,
            };
        }

        internal static bool ShouldReuseRememberedAssociationEndpoint(string matchReason)
        {
            return GetMatchRank(matchReason) >= GetMatchRank("normalized-equal");
        }

        internal static bool TrySelectBestUniqueMatch<T>(
            IReadOnlyList<(T Candidate, string MatchReason)> candidates,
            out (T Candidate, string MatchReason)? selected)
        {
            selected = null;
            if (candidates == null || candidates.Count == 0)
            {
                return false;
            }

            int bestRank = 0;
            int topRankCount = 0;
            int bestCandidateIndex = -1;

            for (int index = 0; index < candidates.Count; index++)
            {
                string matchReason = candidates[index].MatchReason;
                int candidateRank = GetMatchRank(matchReason);
                if (candidateRank <= 0)
                {
                    continue;
                }

                if (candidateRank > bestRank)
                {
                    bestRank = candidateRank;
                    topRankCount = 1;
                    bestCandidateIndex = index;
                }
                else if (candidateRank == bestRank)
                {
                    topRankCount++;
                }
            }

            if (bestCandidateIndex < 0 || topRankCount != 1)
            {
                return false;
            }

            selected = candidates[bestCandidateIndex];
            return true;
        }

        internal static List<(T Candidate, string MatchReason)> OrderCandidatesByMatchPriority<T>(
            IReadOnlyList<(T Candidate, string MatchReason)> candidates)
        {
            if (candidates == null || candidates.Count == 0)
            {
                return [];
            }

            var rankedCandidates = new List<(T Candidate, string MatchReason, int Rank, int Index)>(candidates.Count);
            for (int index = 0; index < candidates.Count; index++)
            {
                (T candidate, string matchReason) = candidates[index];
                int rank = GetMatchRank(matchReason);
                if (rank <= 0)
                {
                    continue;
                }

                rankedCandidates.Add((candidate, matchReason, rank, index));
            }

            rankedCandidates.Sort(static (left, right) =>
            {
                int rankComparison = right.Rank.CompareTo(left.Rank);
                if (rankComparison != 0)
                {
                    return rankComparison;
                }

                return left.Index.CompareTo(right.Index);
            });

            return [.. rankedCandidates.Select(static candidate => (candidate.Candidate, candidate.MatchReason))];
        }

        internal static string NormalizeForMatch(string? value)
        {
            if (string.IsNullOrWhiteSpace(value))
            {
                return string.Empty;
            }

            string normalized = value.Trim().ToLowerInvariant();
            foreach (string token in MatchNormalizationNoiseTokens)
            {
                normalized = normalized.Replace(token, string.Empty, StringComparison.Ordinal);
            }

            normalized = SeparatorRegex().Replace(normalized, string.Empty);
            normalized = WhitespaceRegex().Replace(normalized, " ").Trim();

            return normalized;
        }

        private static string BuildCandidateSummary(IEnumerable<BluetoothAssociationEndpointCandidate> candidates)
        {
            StringBuilder builder = new();
            foreach (BluetoothAssociationEndpointCandidate candidate in candidates)
            {
                if (builder.Length > 0)
                {
                    builder.Append(';');
                }

                builder.Append(LogPrivacy.Device(candidate.Name));
            }

            return builder.ToString();
        }

        private static string BuildMatchedSummary(IEnumerable<(BluetoothAssociationEndpointCandidate Candidate, string MatchReason)> matches)
        {
            StringBuilder builder = new();
            foreach ((BluetoothAssociationEndpointCandidate candidate, string reason) in matches)
            {
                if (builder.Length > 0)
                {
                    builder.Append(';');
                }

                builder.Append(LogPrivacy.Device(candidate.Name));
                builder.Append('(');
                builder.Append(reason);
                builder.Append(')');
            }

            return builder.ToString();
        }

        internal static string GetPackageIdentityContext()
        {
            try
            {
                Package package = Package.Current;
                return package?.Id?.Name ?? "packaged-unknown";
            }
            catch
            {
                return "unpackaged";
            }
        }

        internal static bool IsPropertyKeySyntaxFailure(COMException exception)
        {
            const int TypeElementNotFoundHResult = unchecked((int)0x8002802B);
            return exception.HResult == TypeElementNotFoundHResult;
        }

        [GeneratedRegex("[\\(\\)\\[\\]{}._,:/\\\\+-]", RegexOptions.CultureInvariant)]
        private static partial Regex SeparatorRegex();

        [GeneratedRegex("\\s+", RegexOptions.CultureInvariant)]
        private static partial Regex WhitespaceRegex();

        internal static bool IsPaired(DeviceInformation device)
        {
            return TryReadBoolean(device, "System.Devices.Aep.IsPaired")
                ?? device.Pairing?.IsPaired
                ?? false;
        }

        internal static bool IsConnected(DeviceInformation device)
        {
            return TryReadBoolean(device, "System.Devices.Aep.IsConnected") ?? false;
        }

        internal static bool? TryReadBoolean(DeviceInformation device, string propertyName)
        {
            if (!device.Properties.TryGetValue(propertyName, out object? value) || value == null)
            {
                return null;
            }

            if (value is bool boolValue)
            {
                return boolValue;
            }

            if (value is IConvertible convertible)
            {
                try
                {
                    return convertible.ToBoolean(System.Globalization.CultureInfo.InvariantCulture);
                }
                catch
                {
                    return null;
                }
            }

            return null;
        }
    }
}
