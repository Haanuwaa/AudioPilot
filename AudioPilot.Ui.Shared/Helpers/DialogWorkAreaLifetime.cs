using System.Windows;
using System.Windows.Interop;
using System.Windows.Threading;

namespace AudioPilot.Helpers;

/// <summary>Refits an owned dialog after display or DPI changes, without moving it on ordinary layout updates.</summary>
internal sealed class DialogWorkAreaLifetime : IDisposable
{
    private const int WmDisplayChange = 0x007E;
    private const int WmDpiChanged = 0x02E0;
    private const int WmSettingChange = 0x001A;
    private const int SpiSetWorkArea = 0x002F;
    private readonly Window _dialog;
    private readonly int _margin;
    private HwndSource? _source;
    private DispatcherOperation? _pending;
    private bool _fitDeferred;
    private bool _disposed;

    internal DialogWorkAreaLifetime(Window dialog, int margin = DialogWindowHelper.DefaultWorkAreaMargin)
    {
        _dialog = dialog;
        _margin = margin;
        dialog.SourceInitialized += OnSourceInitialized;
        dialog.Closed += OnClosed;
        dialog.StateChanged += OnStateChanged;
        dialog.IsVisibleChanged += OnVisibilityChanged;
        AttachSource();
    }

    private void OnSourceInitialized(object? sender, EventArgs args) => AttachSource();

    private void AttachSource()
    {
        if (_source != null) return;
        nint handle = new WindowInteropHelper(_dialog).Handle;
        if (handle == 0) return;
        _source = HwndSource.FromHwnd(handle);
        _source?.AddHook(OnMessage);
    }

    // Taskbar and app-bar changes can resize the usable desktop without changing resolution.
    internal static bool IsDpiOrWorkAreaChange(int message, nint wParam) =>
        message == WmDpiChanged || (message == WmSettingChange && wParam == SpiSetWorkArea);

    private nint OnMessage(nint hwnd, int message, nint wParam, nint lParam, ref bool handled)
    {
        if (message == WmDisplayChange || IsDpiOrWorkAreaChange(message, wParam)) QueueFit();
        return 0;
    }

    private void OnStateChanged(object? sender, EventArgs args) => ResumeDeferredFit();

    private void OnVisibilityChanged(object sender, DependencyPropertyChangedEventArgs args) => ResumeDeferredFit();

    private void ResumeDeferredFit()
    {
        if (_fitDeferred && _dialog.IsVisible && _dialog.WindowState == WindowState.Normal) QueueFit();
    }

    private void QueueFit()
    {
        if (_disposed || _pending is { Status: DispatcherOperationStatus.Pending }) return;
        _pending = _dialog.Dispatcher.InvokeAsync(() =>
        {
            _pending = null;
            if (_disposed) return;
            // Windows can change scale or lose a monitor while the app is in the tray or maximized.
            _fitDeferred = !_dialog.IsVisible || _dialog.WindowState != WindowState.Normal;
            if (!_fitDeferred) _ = DialogWindowHelper.TryFitToWorkArea(_dialog, null, center: false, margin: _margin);
        }, DispatcherPriority.Loaded);
    }

    private void OnClosed(object? sender, EventArgs args) => Dispose();

    public void Dispose()
    {
        if (_disposed) return;
        _disposed = true;
        _pending?.Abort();
        _pending = null;
        _dialog.SourceInitialized -= OnSourceInitialized;
        _dialog.Closed -= OnClosed;
        _dialog.StateChanged -= OnStateChanged;
        _dialog.IsVisibleChanged -= OnVisibilityChanged;
        if (_source is { IsDisposed: false }) _source.RemoveHook(OnMessage);
        _source = null;
    }
}
