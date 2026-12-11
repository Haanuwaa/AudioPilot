using System.Runtime.InteropServices;
using System.Runtime.InteropServices.Marshalling;

namespace AudioPilot.Platform;

/// <summary>
/// Reads the shell's effective window identity, including process-level IDs used by portable browsers.
/// The Windows shell resolver is optional and undocumented; activation or lookup failure leaves other discovery paths available.
/// </summary>
internal sealed partial class BrowserWindowIdentity : IDisposable
{
    private const int CoInitMultithreaded = 0x0;
    private const int SOk = 0;
    private const int SFalse = 1;
    private const int RpcEChangedMode = unchecked((int)0x80010106);

    [LibraryImport("ole32.dll")]
    private static partial int CoInitializeEx(nint pvReserved, int dwCoInit);

    [LibraryImport("ole32.dll")]
    private static partial void CoUninitialize();

    private readonly IActivatedNativeComObject<IApplicationResolverNativeInterop>? _resolver;
    private bool _ownsComInit;
    private bool _disposed;

    internal BrowserWindowIdentity()
    {
        int hr = CoInitializeEx(0, CoInitMultithreaded);
        _ownsComInit = hr is SOk or SFalse;
        if (_ownsComInit || hr == RpcEChangedMode)
        {
            NativeAudioInteropHelper.ComActivator.TryCreateTyped(
                new Guid("660B90C8-73A9-4B58-8CAE-355B7F55341B"), typeof(IApplicationResolverNativeInterop).GUID, 1,
                out _resolver, out _);
        }
    }

    internal string? GetAppId(nint window, uint processId)
    {
        if (_disposed || _resolver == null) { return null; }
        nint text = 0;
        try
        {
            int result = _resolver.Interface.GetAppIDForWindow(window, out text, 0, 0, 0);
            if (result < 0 || text == 0)
            {
                Marshal.FreeCoTaskMem(text);
                text = 0;
                result = _resolver.Interface.GetAppIDForProcess(processId, out text, 0, 0, 0);
            }
            return result >= 0 && text != 0 ? Marshal.PtrToStringUni(text) : null;
        }
        finally
        {
            Marshal.FreeCoTaskMem(text);
        }
    }

    public void Dispose()
    {
        if (_disposed) { return; }
        _disposed = true;
        _resolver?.Dispose();
        if (_ownsComInit)
        {
            _ownsComInit = false;
            CoUninitialize();
        }
    }
}

/// <summary>Projects the Windows 8+ resolver IID; the shortcut methods preserve the native vtable slots.</summary>
[GeneratedComInterface]
[Guid("DE25675A-72DE-44B4-9373-05170450C140")]
internal partial interface IApplicationResolverNativeInterop
{
    [PreserveSig]
    int GetAppIDForShortcut(nint shellItem, out nint appId);
    [PreserveSig]
    int GetAppIDForShortcutObject(nint shellLink, nint shellItem, out nint appId);
    [PreserveSig]
    int GetAppIDForWindow(nint window, out nint appId, nint pinningPrevented, nint explicitAppId, nint embeddedShortcutValid);
    [PreserveSig]
    int GetAppIDForProcess(uint processId, out nint appId, nint pinningPrevented, nint explicitAppId, nint embeddedShortcutValid);
}
