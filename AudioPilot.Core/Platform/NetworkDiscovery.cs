using AudioPilot.Logging;
using Windows.Networking.Connectivity;

namespace AudioPilot.Platform;

internal readonly record struct NetworkDiscoveryResult(IReadOnlyList<string> Names, string? Warning = null);

internal static class NetworkDiscovery
{
    internal static Task<NetworkDiscoveryResult> DiscoverAsync(Logger logger, CancellationToken cancellationToken)
    {
        // WLAN and WinRT both have synchronous entry points, including before the first await.
        return Task.Run(async () =>
        {
            var wifi = await NativeWifiScanner.GetAvailableSsidsAsync(logger, cancellationToken).ConfigureAwait(false);
            cancellationToken.ThrowIfCancellationRequested();
            var connected = GetAvailableNetworkNames(logger);
            cancellationToken.ThrowIfCancellationRequested();
            return Merge(wifi, connected);
        }, cancellationToken);
    }

    internal static NetworkDiscoveryResult Merge(WifiScanResult wifi, IEnumerable<string> connected)
    {
        foreach (string name in connected)
            if (IsDisplayable(name)) wifi.Ssids.Add(name);
        return new([.. wifi.Ssids.Order(StringComparer.Ordinal)], wifi.Warning);
    }

    internal static bool IsDisplayable(string name) =>
        !string.IsNullOrWhiteSpace(name) && !name.AsSpan().ContainsAnyInRange((char)0, (char)31);

    internal static void AddResolvedNetworkNames(ConnectionProfile? profile, HashSet<string> names)
    {
        if (profile == null || profile.GetNetworkConnectivityLevel() == NetworkConnectivityLevel.None) return;

        bool hasName = false;
        var profileNames = profile.GetNetworkNames();
        if (profileNames != null)
        {
            foreach (string name in profileNames)
            {
                if (string.IsNullOrWhiteSpace(name)) continue;
                names.Add(name);
                hasName = true;
            }
        }

        // This profile can share a name with an earlier one. A duplicate still counts.
        if (!hasName && profile.ProfileName is { } fallback && !string.IsNullOrWhiteSpace(fallback))
            names.Add(fallback);
    }

    private static HashSet<string> GetAvailableNetworkNames(Logger logger)
    {
        var networkNames = new HashSet<string>(StringComparer.Ordinal);

        try
        {
            foreach (ConnectionProfile profile in NetworkInformation.GetConnectionProfiles())
            {
                try { AddResolvedNetworkNames(profile, networkNames); }
                catch (Exception ex)
                {
                    // A disappearing adapter must not hide other suggestions. The live
                    // trigger monitor still rejects partial snapshots to avoid false disconnects.
                    logger.Debug("NetworkDiscovery", () => $"network-profile-unavailable | reason={ex.GetType().Name}");
                }
            }
        }
        catch (Exception ex)
        {
            logger.Warning("NetworkDiscovery", () => $"available-network-enumeration-failed | reason={ex.GetType().Name}", nameof(GetAvailableNetworkNames));
        }

        return networkNames;
    }
}
