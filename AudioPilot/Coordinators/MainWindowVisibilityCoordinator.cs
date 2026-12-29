using System.Windows;
using AudioPilot.Logging;

namespace AudioPilot.Coordinators
{
    internal sealed class MainWindowVisibilityCoordinator(Logger logger)
    {
        private readonly Logger _logger = logger;
        private bool _autoScrollPending;
        private bool _taskbarMinimizeRestorePending;

        public void HandleWindowStateChanged(
            WindowState state,
            bool isWindowVisible,
            Action minimizeAppVm)
        {
            if (state != WindowState.Minimized || !isWindowVisible)
            {
                return;
            }

            _logger.Debug("MainWindow", "main-window-minimize-to-tray-redirect");
            minimizeAppVm();
        }

        public void HandleTaskbarMinimizeStateChanged(
            WindowState state,
            bool isWindowVisible,
            Func<bool> isEditorTabActive,
            Func<bool> isAutoScrollEnabled,
            Action scheduleScroll)
        {
            if (!isWindowVisible)
            {
                _taskbarMinimizeRestorePending = false;
                return;
            }

            if (state == WindowState.Minimized)
            {
                _taskbarMinimizeRestorePending = true;
                return;
            }

            if (!_taskbarMinimizeRestorePending)
            {
                return;
            }

            _taskbarMinimizeRestorePending = false;
            if (isEditorTabActive() && isAutoScrollEnabled()) scheduleScroll();
        }

        public void MarkPendingAutoScrollOnNextShow()
        {
            _autoScrollPending = true;
        }

        public void HandleVisibleChanged(
            bool isVisible,
            Func<bool> isEditorTabActive,
            Func<bool> isAutoScrollEnabled,
            Action scheduleScroll)
        {
            if (!isVisible)
            {
                _taskbarMinimizeRestorePending = false;
                return;
            }

            if (!_autoScrollPending)
            {
                return;
            }

            _autoScrollPending = false;
            if (isEditorTabActive() && isAutoScrollEnabled()) scheduleScroll();
        }
    }
}
