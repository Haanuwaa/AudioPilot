using System.Reflection;
using System.Runtime.InteropServices;
using System.Text;

namespace AudioPilot.Tests.Platform;

public sealed class NativeWifiScannerTests
{
    [Fact]
    public void NotificationCallbackBoundary_ContainsManagedFailures()
    {
        bool succeeded = NativeWifiScanner.ExecuteNotificationCallbackForTests(
            static () => throw new InvalidOperationException("injected callback failure"));

        Assert.False(succeeded);
    }

    [Fact]
    public async Task CanceledScan_DoesNotStartNativeDiscovery()
    {
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => NativeWifiScanner.GetAvailableSsidsAsync(cancellationToken: new CancellationToken(canceled: true)));
    }

    [Fact]
    public void WlanInterfaceInfo_UsesNativeUnicodeLayout()
    {
        Type interfaceInfoType = typeof(NativeWifiScanner).GetNestedType("WLAN_INTERFACE_INFO", BindingFlags.NonPublic)!;

        Assert.NotNull(interfaceInfoType);
        Assert.Equal(532, Marshal.SizeOf(interfaceInfoType));
    }

    [Fact]
    public void NativeRowsPreserveExactNamesAndIgnoreUnrepresentableOrMalformedSsids()
    {
        Type row = typeof(NativeWifiScanner).GetNestedType("WLAN_AVAILABLE_NETWORK", BindingFlags.NonPublic)!;
        Assert.Equal(628, Marshal.SizeOf(row));
        Assert.Equal(512, Marshal.OffsetOf(row, "SsidLength").ToInt32());
        Assert.Equal(516, Marshal.OffsetOf(row, "Ssid").ToInt32());

        const string full = "abcdefghijklmnopqrstuvwxyz123456";
        byte[][] names = [[], "   "u8.ToArray(), "café"u8.ToArray(), "Cafe"u8.ToArray(), "cafe"u8.ToArray(),
            "Cafe "u8.ToArray(), "Cafe"u8.ToArray(), "bad\nrow"u8.ToArray(), [0xff], Encoding.UTF8.GetBytes(full), new byte[33]];
        byte[] block = new byte[8 + names.Length * 628];
        BitConverter.GetBytes(names.Length).CopyTo(block, 0);
        for (int i = 0; i < names.Length; i++)
        {
            int offset = 8 + i * 628 + 512;
            BitConverter.GetBytes(names[i].Length).CopyTo(block, offset);
            names[i].AsSpan(0, Math.Min(names[i].Length, 32)).CopyTo(block.AsSpan(offset + 4));
        }

        IntPtr buffer = Marshal.AllocHGlobal(block.Length);
        try
        {
            Marshal.Copy(block, 0, buffer, block.Length);
            HashSet<string> result = [with(StringComparer.Ordinal)];
            NativeWifiScanner.ReadNetworkList(buffer, result, TestContext.Current.CancellationToken);
            Assert.True(result.SetEquals(["café", "Cafe", "cafe", "Cafe ", full]));
            Assert.Throws<OperationCanceledException>(() => NativeWifiScanner.ReadNetworkList(buffer, result, new CancellationToken(true)));
        }
        finally { Marshal.FreeHGlobal(buffer); }
    }

    [Fact]
    public async Task AdapterWaitHandlesEarlyDuplicateAndUnrelatedNotifications()
    {
        using var batch = new NativeWifiScanner.WlanScanNotificationRegistration(0, null);
        Guid first = Guid.NewGuid(), second = Guid.NewGuid(), removed = Guid.NewGuid();
        batch.BeginScanWait(first);
        batch.Complete(first, true);
        batch.Complete(first, false);
        batch.BeginScanWait(second);
        batch.BeginScanWait(removed);
        batch.CancelPendingScanWait(removed);
        var pending = batch.WaitAsync(TestContext.Current.CancellationToken);
        batch.Complete(removed, true);
        Assert.False(pending.IsCompleted);
        batch.Complete(second, true);
        Assert.Null(await pending);
    }

    [Fact]
    public async Task AdapterWaitDistinguishesTimeoutFailureAndCancellation()
    {
        using var batch = new NativeWifiScanner.WlanScanNotificationRegistration(0, null);
        Guid id = Guid.NewGuid();
        batch.BeginScanWait(id);
        Assert.Equal(1460u, await batch.WaitAsync(TestContext.Current.CancellationToken, timeoutMs: 0));
        using var cancel = new CancellationTokenSource();
        var wait = batch.WaitAsync(cancel.Token);
        await cancel.CancelAsync();
        await Assert.ThrowsAnyAsync<OperationCanceledException>(() => wait);
        batch.Complete(id, false);
        Assert.Equal(31u, await batch.WaitAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public void ConnectedProfilesMergeWithPartialWifiResultsWithoutLosingCaseOrSpaces()
    {
        var result = NetworkDiscovery.Merge(new WifiScanResult(["Cafe", "Cafe "], 5), ["Cafe", "cafe", "Ethernet", "line\nbreak", ""]);
        Assert.Equal(["Cafe", "Cafe ", "Ethernet", "cafe"], result.Names);
        Assert.Contains("Location", result.Warning);
    }
}
