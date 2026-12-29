using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Interop;
using System.Windows.Media;

namespace AudioPilot.Helpers;

internal static partial class QuickPanelPlacement
{
    internal static void Position(Window window, nint previousWindow, double width, double height)
    {
        var info = new MonitorInfo { Size = (uint)Marshal.SizeOf<MonitorInfo>() };
        if (!GetMonitorInfo(MonitorFromWindow(previousWindow, 2), ref info)) return;
        nint handle = new WindowInteropHelper(window).Handle;
        bool wasLoaded = window.IsLoaded;
        for (int pass = 0; pass < 2; pass++)
        {
            double scale = VisualTreeHelper.GetDpi(window).DpiScaleX;
            (double clampedWidth, double clampedHeight, int x, int y, int pixelsWide, int pixelsHigh) =
                ComputeCenteredPlacement(info.Work.Left, info.Work.Top, info.Work.Right, info.Work.Bottom, width, height, scale);
            // Sizing during SourceInitialized can run Loaded synchronously. Both panels
            // perform their final placement there, possibly with a newly measured height.
            window.Width = clampedWidth;
            if (!wasLoaded && window.IsLoaded) return;
            window.Height = clampedHeight;
            if (!wasLoaded && window.IsLoaded) return;
            _ = SetWindowPos(handle, 0, x, y, pixelsWide, pixelsHigh, 0x0014);
            if ((!wasLoaded && window.IsLoaded) || VisualTreeHelper.GetDpi(window).DpiScaleX == scale) break;
        }
    }

    internal static (double Width, double Height, int X, int Y, int PixelsWide, int PixelsHigh) ComputeCenteredPlacement(
        int workLeft, int workTop, int workRight, int workBottom,
        double requestedWidth, double requestedHeight, double dpiScale)
    {
        double scale = dpiScale > 0 && double.IsFinite(dpiScale) ? dpiScale : 1d;
        int workWidth = Math.Max(0, workRight - workLeft);
        int workHeight = Math.Max(0, workBottom - workTop);
        double clampedWidth = Math.Min(requestedWidth, Math.Max(1d, workWidth / scale - 24d));
        double clampedHeight = Math.Min(requestedHeight, Math.Max(1d, workHeight / scale - 24d));
        int pixelsWide = (int)Math.Round(clampedWidth * scale);
        int pixelsHigh = (int)Math.Round(clampedHeight * scale);
        int x = workLeft + (workWidth - pixelsWide) / 2;
        int y = workTop + (workHeight - pixelsHigh) / 2;
        return (clampedWidth, clampedHeight, x, y, pixelsWide, pixelsHigh);
    }

    [StructLayout(LayoutKind.Sequential)]
    private struct Rect { public int Left, Top, Right, Bottom; }
    [StructLayout(LayoutKind.Sequential)]
    private struct MonitorInfo { public uint Size; public Rect Monitor, Work; public uint Flags; }
    [LibraryImport("user32.dll")]
    private static partial nint MonitorFromWindow(nint window, uint flags);
    [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool GetMonitorInfo(nint monitor, ref MonitorInfo info);
    [LibraryImport("user32.dll")]
    [return: MarshalAs(UnmanagedType.Bool)]
    private static partial bool SetWindowPos(nint window, nint after, int x, int y, int width, int height, uint flags);
}
