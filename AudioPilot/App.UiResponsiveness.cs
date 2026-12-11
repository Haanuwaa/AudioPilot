using System.Diagnostics;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Threading;

namespace AudioPilot;

public partial class App
{
    private UiResponsivenessMonitor? _uiResponsiveness;
    private Mutex? _uiRecoveryLease;
    private readonly HashSet<object> _visibleUiSurfaces = [];
    private int _hasVisibleUiSurface;
    private static int _uiSurfaceHandlersRegistered;

    internal Task StopUiResponsivenessMonitorAsync() => _uiResponsiveness?.DisposeAsync().AsTask() ?? Task.CompletedTask;

    internal void NotifyUiResponsivenessPowerMode(Microsoft.Win32.PowerModes mode) => _uiResponsiveness?.NotifyFallbackPowerModeChanged(mode);

    private void StartUiResponsivenessMonitor(AppRuntimeHost host)
    {
        RegisterUiSurfaceActivityHandlers();
        SeedVisibleUiSurfaces();

        using Process current = Process.GetCurrentProcess();
        var owner = new SingleInstanceOwnerIdentity(current.Id, current.StartTime.ToUniversalTime().Ticks);
        _uiResponsiveness = new UiResponsivenessMonitor(
            token => Dispatcher.InvokeAsync(static () => { }, DispatcherPriority.Input, token).Task,
            () => _startupCancellation.IsCancellationRequested || !IsRuntimeReady || Debugger.IsAttached
                || host.AppViewModel.IsRuntimeShutdownRequested || host.IsUpdateAdmissionBlocked
                || Dispatcher.HasShutdownStarted || Dispatcher.HasShutdownFinished,
            (_, token) =>
            {
                // Recheck immediately before launch; state may have changed since the heartbeat sample.
                token.ThrowIfCancellationRequested();
                if (_startupCancellation.IsCancellationRequested || Debugger.IsAttached
                    || host.AppViewModel.IsRuntimeShutdownRequested || host.IsUpdateAdmissionBlocked) throw new OperationCanceledException(token);
                using Process recovery = Process.Start(UiStallRecoveryLaunch.CreateStartInfo(Environment.ProcessPath!, owner))
                    ?? throw new InvalidOperationException("The recovery process did not start.");
            },
            _logger,
            subscribePowerChanges: SystemPowerNotifications.RegisterCallback,
            isIdle: () => Volatile.Read(ref _hasVisibleUiSurface) == 0);
        _uiResponsiveness.Start();
    }

    private static readonly System.Runtime.CompilerServices.ConditionalWeakTable<Window, object> TrackedWindows = [];
    private static readonly object TrackedMarker = new();

    private static void RegisterUiSurfaceActivityHandlers()
    {
        if (Interlocked.Exchange(ref _uiSurfaceHandlersRegistered, 1) != 0) return;
        EventManager.RegisterClassHandler(typeof(Window), FrameworkElement.LoadedEvent,
            new RoutedEventHandler(OnAnyWindowLoaded), handledEventsToo: true);
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.OpenedEvent,
            new RoutedEventHandler(OnAnyContextMenuOpened), handledEventsToo: true);
        EventManager.RegisterClassHandler(typeof(ContextMenu), ContextMenu.ClosedEvent,
            new RoutedEventHandler(OnAnyContextMenuClosed), handledEventsToo: true);
    }

    private void SeedVisibleUiSurfaces()
    {
        foreach (Window window in Windows)
        {
            AttachWindowVisibilityTracking(window);
            if (window.IsVisible) _visibleUiSurfaces.Add(window);
        }
        Volatile.Write(ref _hasVisibleUiSurface, _visibleUiSurfaces.Count > 0 ? 1 : 0);
    }

    private static void AttachWindowVisibilityTracking(Window window)
    {
        if (!TrackedWindows.TryAdd(window, TrackedMarker)) return;
        window.IsVisibleChanged += OnAnyWindowIsVisibleChanged;
        window.Closed += OnAnyWindowClosed;
    }

    private static void OnAnyWindowLoaded(object sender, RoutedEventArgs e)
    {
        if (sender is Window window)
        {
            AttachWindowVisibilityTracking(window);
            if (Current is App app && window.IsVisible)
            {
                app.UpdateVisibleUiSurface(window, visible: true);
            }
        }
    }

    private static void OnAnyWindowIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
    {
        if (Current is App app && sender is Window window)
        {
            app.UpdateVisibleUiSurface(window, e.NewValue is true);
        }
    }

    private static void OnAnyWindowClosed(object? sender, EventArgs e)
    {
        if (sender is Window window)
        {
            window.IsVisibleChanged -= OnAnyWindowIsVisibleChanged;
            window.Closed -= OnAnyWindowClosed;
            if (Current is App app)
            {
                app.UpdateVisibleUiSurface(window, visible: false);
            }
        }
    }

    private static void OnAnyContextMenuOpened(object sender, RoutedEventArgs e)
    {
        if (Current is App app && sender is ContextMenu menu)
        {
            app.UpdateVisibleUiSurface(menu, visible: true);
        }
    }

    private static void OnAnyContextMenuClosed(object sender, RoutedEventArgs e)
    {
        if (Current is App app && sender is ContextMenu menu)
        {
            app.UpdateVisibleUiSurface(menu, visible: false);
        }
    }

    private void UpdateVisibleUiSurface(object surface, bool visible)
    {
        bool hadVisible = _visibleUiSurfaces.Count > 0;
        if (visible) _visibleUiSurfaces.Add(surface);
        else _visibleUiSurfaces.Remove(surface);

        bool hasVisible = _visibleUiSurfaces.Count > 0;
        Volatile.Write(ref _hasVisibleUiSurface, hasVisible ? 1 : 0);
        if (!hadVisible && hasVisible)
        {
            _uiResponsiveness?.NotifyUiActivity();
        }
    }

    private bool TryEnterUiRecovery(SingleInstanceOwnerIdentity owner)
    {
        // Arguments grant no authority: verify path, Windows user/session, PID and creation time first.
        using ISingleInstanceRecoveryTarget? target = SingleInstanceProcessRecoveryHelper.TryOpen(owner, _logger);
        if (target is not { HasExited: false }) return false;
        var lease = new Mutex(false, SingleInstanceScope.Current.Qualify("AudioPilot.UiRecovery"), out bool created);
        if (!created) { lease.Dispose(); return false; }
        _uiRecoveryLease = lease;
        return true;
    }
}
