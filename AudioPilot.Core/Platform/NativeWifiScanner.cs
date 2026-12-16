using System.Collections.Concurrent;
using System.Runtime.InteropServices;
using System.Text;
using AudioPilot.Logging;

namespace AudioPilot.Platform;

internal readonly record struct WifiScanResult(HashSet<string> Ssids, uint? ErrorCode = null)
{
    public string? Warning => ErrorCode switch
    {
        5 => "Wi-Fi scanning was denied. Check Location permissions in Windows Settings and your organization's policies. Connected network names are still listed; you can also type a network name.",
        NativeWifiScanner.ERROR_NDIS_DOT11_POWER_STATE_INVALID => "Wi-Fi is turned off. Turn it on and refresh, or type a network name.",
        NativeWifiScanner.ERROR_TIMEOUT or NativeWifiScanner.ERROR_GEN_FAILURE => "Wi-Fi scanning did not finish. Results may be out of date. Refresh or type a network name.",
        null => null,
        _ => "Wi-Fi scanning was unavailable. Refresh or type a network name.",
    };
}

internal static partial class NativeWifiScanner
{
    private const uint WLAN_CLIENT_VERSION_V2 = 2;
    private const uint WLAN_NOTIFICATION_SOURCE_NONE = 0;
    private const uint WLAN_NOTIFICATION_SOURCE_ACM = 0x00000008;
    private const int ERROR_SUCCESS = 0;
    internal const int ERROR_GEN_FAILURE = 31;
    internal const int ERROR_TIMEOUT = 1460;
    private const int ERROR_NOT_FOUND = 1168;
    private const int ERROR_SERVICE_NOT_ACTIVE = 1062;
    private const int ERROR_ACCESS_DENIED = 5;
    internal const uint ERROR_NDIS_DOT11_POWER_STATE_INVALID = 0x80342002;
    private const int WLAN_NOTIFICATION_ACM_SCAN_COMPLETE = 7;
    private const int WLAN_NOTIFICATION_ACM_SCAN_FAIL = 8;
    private const int DEFAULT_SCAN_WAIT_TIMEOUT_MS = 4000;

    [LibraryImport("wlanapi.dll")]
    private static partial uint WlanOpenHandle(
        uint clientVersion,
        IntPtr pReserved,
        out uint negotiatedVersion,
        out IntPtr clientHandle);

    [LibraryImport("wlanapi.dll")]
    private static partial uint WlanCloseHandle(IntPtr clientHandle, IntPtr pReserved);

    [LibraryImport("wlanapi.dll")]
    private static partial uint WlanEnumInterfaces(
        IntPtr clientHandle,
        IntPtr pReserved,
        out IntPtr ppInterfaceList);

    [LibraryImport("wlanapi.dll")]
    private static partial uint WlanScan(
        IntPtr clientHandle,
        in Guid pInterfaceGuid,
        IntPtr pDot11Ssid,
        IntPtr pIeData,
        IntPtr pReserved);

    [LibraryImport("wlanapi.dll")]
    private static partial uint WlanGetAvailableNetworkList(
        IntPtr clientHandle,
        in Guid pInterfaceGuid,
        uint dwFlags,
        IntPtr pReserved,
        out IntPtr ppAvailableNetworkList);

    [LibraryImport("wlanapi.dll")]
    private static partial void WlanFreeMemory(IntPtr pMemory);

    [LibraryImport("wlanapi.dll")]
    private static partial uint WlanRegisterNotification(
        IntPtr clientHandle,
        uint dwNotifSource,
        [MarshalAs(UnmanagedType.Bool)] bool bIgnoreDuplicate,
        WlanNotificationCallbackDelegate? funcCallback,
        IntPtr pCallbackContext,
        IntPtr pReserved,
        out uint pdwPrevNotifSource);

    [UnmanagedFunctionPointer(CallingConvention.Winapi)]
    private delegate void WlanNotificationCallbackDelegate(IntPtr notificationData, IntPtr callbackContext);

    // Keep the fixed-size native buffers inline. Only the GUID and SSID are consumed.
    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct WLAN_INTERFACE_INFO
    {
        public Guid InterfaceGuid;
        public fixed char InterfaceDescription[256];
        public uint State;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WLAN_LIST_HEADER
    {
        public uint Count;
        public uint Index;
    }

    [StructLayout(LayoutKind.Sequential)]
    private unsafe struct WLAN_AVAILABLE_NETWORK
    {
        public fixed char ProfileName[256];
        public uint SsidLength;
        public fixed byte Ssid[32];
        public uint BssType;
        public uint BssidCount;
        public int NetworkConnectable;
        public uint NotConnectableReason;
        public uint PhyTypeCount;
        public fixed uint PhyTypes[8];
        public int MorePhyTypes;
        public uint SignalQuality;
        public int SecurityEnabled;
        public uint AuthAlgorithm;
        public uint CipherAlgorithm;
        public uint Flags;
        public uint Reserved;
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct WLAN_NOTIFICATION_DATA
    {
        public uint NotificationSource;
        public uint NotificationCode;
        public Guid InterfaceGuid;
        public uint dwDataSize;
        public IntPtr pData;
    }

    internal static unsafe void ReadNetworkList(IntPtr list, HashSet<string> ssids, CancellationToken token)
    {
        var header = (WLAN_LIST_HEADER*)list;
        var rows = new ReadOnlySpan<WLAN_AVAILABLE_NETWORK>(header + 1, checked((int)header->Count));
        // Reserve only a bounded number of entries, even on unusually dense scans.
        ssids.EnsureCapacity(Math.Min(rows.Length, 256));
        foreach (ref readonly var row in rows)
        {
            token.ThrowIfCancellationRequested();
            if (row.SsidLength is 0 or > 32) continue;
            // An SSID is a byte sequence. Lossy UTF-8 replacement could merge distinct names.
            fixed (byte* bytes = row.Ssid)
            {
                var value = new ReadOnlySpan<byte>(bytes, (int)row.SsidLength);
                if (!System.Text.Unicode.Utf8.IsValid(value)) continue;
                string name = Encoding.UTF8.GetString(value);
                if (NetworkDiscovery.IsDisplayable(name))
                    ssids.Add(name);
            }
        }
    }

    private static unsafe Guid[] ReadInterfaces(IntPtr list)
    {
        var header = (WLAN_LIST_HEADER*)list;
        var rows = (WLAN_INTERFACE_INFO*)(header + 1);
        var interfaces = new Guid[checked((int)header->Count)];
        for (int i = 0; i < interfaces.Length; i++) interfaces[i] = rows[i].InterfaceGuid;
        return interfaces;
    }

    public static async Task<WifiScanResult> GetAvailableSsidsAsync(Logger? logger = null, CancellationToken cancellationToken = default)
    {
        var ssids = new HashSet<string>(StringComparer.Ordinal);
        uint? scanError = null;

        try
        {
            cancellationToken.ThrowIfCancellationRequested();
            uint result = WlanOpenHandle(WLAN_CLIENT_VERSION_V2, IntPtr.Zero, out _, out IntPtr clientHandle);
            if (result != ERROR_SUCCESS)
            {
                logger?.Warning("NativeWifiScanner", () => GetErrorMessage(result, "Failed to open WLAN handle"));
                return new(ssids, result);
            }

            try
            {
                result = WlanEnumInterfaces(clientHandle, IntPtr.Zero, out IntPtr interfaceListPtr);
                if (result != ERROR_SUCCESS)
                {
                    logger?.Warning("NativeWifiScanner", () => GetErrorMessage(result, "Failed to enumerate WLAN interfaces"));
                    return new(ssids, result);
                }

                Guid[] interfaces;
                try { interfaces = ReadInterfaces(interfaceListPtr); }
                finally { WlanFreeMemory(interfaceListPtr); }
                if (interfaces.Length == 0) return new(ssids);

                using var registration = WlanScanNotificationRegistration.TryCreate(clientHandle, logger);
                List<Guid> started = [];
                foreach (Guid id in interfaces)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    // Arm the callback before WlanScan, including drivers that complete synchronously.
                    registration?.BeginScanWait(id);
                    uint error = WlanScan(clientHandle, in id, IntPtr.Zero, IntPtr.Zero, IntPtr.Zero);
                    if (error == ERROR_SUCCESS)
                    {
                        started.Add(id);
                        continue;
                    }

                    registration?.CancelPendingScanWait(id);
                    RecordError(error);
                    logger?.Debug("NativeWifiScanner", () => $"WLAN scan unavailable interface={FormatInterfaceId(id)} error={error}");
                }

                // All adapters scan concurrently under one notification deadline.
                if (started.Count > 0)
                {
                    if (registration == null)
                    {
                        // The driver may return old results. Keep suggestions but don't mark them fresh.
                        await Task.Delay(DEFAULT_SCAN_WAIT_TIMEOUT_MS, cancellationToken).ConfigureAwait(false);
                        RecordError(ERROR_TIMEOUT);
                    }
                    else if (await registration.WaitAsync(cancellationToken).ConfigureAwait(false) is uint waitError)
                        RecordError(waitError);
                }

                bool readAnyAdapter = false;
                foreach (Guid id in started)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    // Do not include saved hidden profiles that are out of range.
                    uint error = WlanGetAvailableNetworkList(clientHandle, in id, 0, IntPtr.Zero, out IntPtr networkList);
                    if (error != ERROR_SUCCESS)
                    {
                        RecordError(error);
                        logger?.Warning("NativeWifiScanner", () => GetErrorMessage(error, $"Failed to get available network list interface={FormatInterfaceId(id)}"));
                        continue;
                    }
                    try
                    {
                        ReadNetworkList(networkList, ssids, cancellationToken);
                        readAnyAdapter = true;
                    }
                    finally { WlanFreeMemory(networkList); }
                }

                // A second radio being off does not mean Wi-Fi is off for this PC.
                if (readAnyAdapter && scanError == ERROR_NDIS_DOT11_POWER_STATE_INVALID) scanError = null;

                void RecordError(uint error)
                {
                    if (scanError == null || error == ERROR_ACCESS_DENIED || scanError == ERROR_NDIS_DOT11_POWER_STATE_INVALID)
                        scanError = error;
                }
            }
            finally
            {
                uint closeResult = WlanCloseHandle(clientHandle, IntPtr.Zero);
                if (closeResult != ERROR_SUCCESS)
                {
                    logger?.Warning("NativeWifiScanner", () => $"Failed to close WLAN handle: error {closeResult}");
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (UnauthorizedAccessException ex)
        {
            scanError = ERROR_ACCESS_DENIED;
            logger?.Warning("NativeWifiScanner", () => $"WiFi scan denied reason={ex.GetType().Name} locationPermissionMayBeRequired=true");
        }
        catch (Exception ex)
        {
            scanError = ex.HResult == unchecked((int)0x80070005) ? ERROR_ACCESS_DENIED : scanError ?? unchecked((uint)ex.HResult);
            logger?.Warning("NativeWifiScanner", () => $"Failed to scan WiFi networks reason={ex.GetType().Name}");
        }

        return new(ssids, scanError);
    }

    private static string GetErrorMessage(uint errorCode, string context)
    {
        return errorCode switch
        {
            ERROR_NOT_FOUND => $"{context}: No WLAN interfaces found",
            ERROR_SERVICE_NOT_ACTIVE => $"{context}: WLAN service is not active",
            ERROR_ACCESS_DENIED => $"{context}: Access denied - check Windows location privacy settings and access policies",
            _ => $"{context}: error {errorCode}"
        };
    }

    private static string FormatInterfaceId(Guid interfaceGuid)
    {
        return LogPrivacy.Id(interfaceGuid.ToString());
    }

    internal static bool ExecuteNotificationCallbackForTests(Action callback)
        => WlanScanNotificationRegistration.ExecuteNotificationCallbackForTests(callback);

    internal sealed class WlanScanNotificationRegistration(IntPtr clientHandle, Logger? logger) : IDisposable
    {
        private static readonly ConcurrentDictionary<IntPtr, WlanScanNotificationRegistration> Registrations = new();
        private static readonly WlanNotificationCallbackDelegate Callback = HandleNotification;
        private static int _nextId;

        private readonly Lock _lock = new();
        private readonly Dictionary<Guid, TaskCompletionSource<bool>> _pending = [];
        private IntPtr _id;

        public static WlanScanNotificationRegistration? TryCreate(IntPtr clientHandle, Logger? logger)
        {
            var registration = new WlanScanNotificationRegistration(clientHandle, logger);
            // A non-reused callback token keeps late notifications away from the next scan.
            IntPtr id;
            do { id = Interlocked.Increment(ref _nextId); }
            while (id == 0 || !Registrations.TryAdd(id, registration));

            try
            {
                uint result = WlanRegisterNotification(clientHandle, WLAN_NOTIFICATION_SOURCE_ACM,
                    false, Callback, id, IntPtr.Zero, out _);
                if (result == ERROR_SUCCESS)
                {
                    registration._id = id;
                    return registration;
                }
                logger?.Debug("NativeWifiScanner", () => $"WLAN notifications unavailable error={result} action=timed-wait");
                return null;
            }
            finally
            {
                if (registration._id == 0) Registrations.TryRemove(id, out _);
            }
        }

        public void BeginScanWait(Guid id)
        {
            lock (_lock) _pending[id] = new(TaskCreationOptions.RunContinuationsAsynchronously);
        }

        public void CancelPendingScanWait(Guid id)
        {
            lock (_lock) _pending.Remove(id);
        }

        internal void Complete(Guid id, bool success)
        {
            lock (_lock)
            {
                if (_pending.TryGetValue(id, out var pending)) pending.TrySetResult(success);
            }
        }

        internal async Task<uint?> WaitAsync(CancellationToken token, int timeoutMs = DEFAULT_SCAN_WAIT_TIMEOUT_MS)
        {
            token.ThrowIfCancellationRequested();
            Task<bool[]> scans;
            lock (_lock) scans = Task.WhenAll(_pending.Values.Select(static source => source.Task));
            try
            {
                bool[] results = await scans.WaitAsync(TimeSpan.FromMilliseconds(timeoutMs), token).ConfigureAwait(false);
                if (!results.Contains(false)) return null;
                logger?.Warning("NativeWifiScanner", "WLAN scan reported failure");
                return ERROR_GEN_FAILURE;
            }
            catch (TimeoutException)
            {
                logger?.Debug("NativeWifiScanner", "WLAN scan timed out");
                return ERROR_TIMEOUT;
            }
        }

        public void Dispose()
        {
            IntPtr id = Interlocked.Exchange(ref _id, 0);
            if (id == 0) return;
            Registrations.TryRemove(id, out _);
            _ = WlanRegisterNotification(clientHandle, WLAN_NOTIFICATION_SOURCE_NONE, false,
                null, IntPtr.Zero, IntPtr.Zero, out _);
        }

        private static void HandleNotification(IntPtr notificationData, IntPtr callbackContext)
        {
            ExecuteNotificationCallbackSafely(() =>
            {
                if (notificationData == IntPtr.Zero || callbackContext == IntPtr.Zero)
                {
                    return;
                }

                if (Registrations.TryGetValue(callbackContext, out WlanScanNotificationRegistration? registration))
                {
                    registration.OnNotificationReceived(notificationData);
                }
            });
        }

        internal static bool ExecuteNotificationCallbackForTests(Action callback)
            => ExecuteNotificationCallbackSafely(callback);

        private static bool ExecuteNotificationCallbackSafely(Action callback)
        {
            try
            {
                callback();
                return true;
            }
            catch (Exception ex)
            {
                try
                {
                    Logger.Instance.Error(
                        "NativeWifiScanner",
                        () => $"wlan-notification-callback-failed | exceptionType={ex.GetType().Name}");
                }
                catch (Exception)
                {
                }

                return false;
            }
        }

        private void OnNotificationReceived(IntPtr notificationData)
        {
            WLAN_NOTIFICATION_DATA data = Marshal.PtrToStructure<WLAN_NOTIFICATION_DATA>(notificationData);
            if ((data.NotificationSource & WLAN_NOTIFICATION_SOURCE_ACM) == 0)
            {
                return;
            }

            if (data.NotificationCode != WLAN_NOTIFICATION_ACM_SCAN_COMPLETE && data.NotificationCode != WLAN_NOTIFICATION_ACM_SCAN_FAIL)
            {
                return;
            }

            Complete(data.InterfaceGuid, data.NotificationCode == WLAN_NOTIFICATION_ACM_SCAN_COMPLETE);
        }
    }
}
