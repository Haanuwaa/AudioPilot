using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using AudioPilot.Tests.Helpers;

namespace AudioPilot.Tests.Services.UI;

[Collection("WpfApplicationIsolation")]
public sealed partial class AppShellWindowIdentityTests
{
    [LibraryImport("shell32.dll")]
    private static partial int SHGetPropertyStoreForWindow(nint window, in Guid interfaceId, out nint propertyStore);

    [Fact]
    public void PortableTraySenderIsScopedToTheMessageWindowAndRemovedOnDisposal()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            const string scopedId = "Haanuwaa.AudioPilot.Portable.1234ABCD";
            using var main = new HwndSource(new HwndSourceParameters("AudioPilot main") { WindowStyle = 0 });
            using var tray = new HwndSource(new HwndSourceParameters("AudioPilot tray") { ParentWindow = new nint(-3) });
            AppShellIntegration.SetWindowIdentity(main.Handle, @"C:\Portable\AudioPilot.exe", scopedId);

            Assert.True(AppShellIntegration.SetTraySender(tray.Handle));
            Assert.Equal("AudioPilot", ReadProperty(tray.Handle, 5));
            Assert.Null(ReadProperty(tray.Handle, 2));
            Assert.Equal(scopedId, ReadProperty(main.Handle, 5));

            Assert.True(AppShellIntegration.SetTraySender(tray.Handle, clear: true));
            Assert.Null(ReadProperty(tray.Handle, 5));
            Assert.Equal(scopedId, ReadProperty(main.Handle, 5));
        });
    }

    private static string? ReadProperty(nint handle, uint id)
    {
        Guid interfaceId = typeof(IPropertyStoreNativeInterop).GUID;
        Assert.True(SHGetPropertyStoreForWindow(handle, in interfaceId, out nint pointer) >= 0);
        Assert.True(NativeAudioInteropHelper.ComActivator.TryWrapTyped<IPropertyStoreNativeInterop>(
            pointer, out var store, out _));
        using (store)
        {
            NativePropertyKey key = new(new Guid("9F4C2855-9F79-4B39-A8D0-E1D42DE1D5F3"), id);
            Assert.True(store.Interface.GetValue(ref key, out NativePropVariant value) >= 0);
            try { return value.TryGetString(out string? text) ? text : null; }
            finally { value.Dispose(); }
        }
    }

    [Fact]
    public void WindowRelaunchMetadataUsesCurrentExecutableAndRoundTripsUnicodeAndSpaces()
    {
        TestExecutionGuards.RunOnSharedSta(() =>
        {
            const string executable = @"C:\Audio utilities\音声\AudioPilot.exe";
            var window = new Window();
            try
            {
                nint handle = new WindowInteropHelper(window).EnsureHandle();
                AppShellIntegration.SetWindowIdentity(handle, executable);
                Assert.Equal($"\"{executable}\"", ReadProperty(handle, 2));
                Assert.Equal(executable + ",0", ReadProperty(handle, 3));
                Assert.Equal("AudioPilot", ReadProperty(handle, 4));
                Assert.Equal(AppShellIntegration.ApplicationId, ReadProperty(handle, 5));
            }
            finally { window.Close(); }
        });
    }
}
