using System.Windows;
using System.Windows.Controls;
using System.Windows.Controls.Primitives;
using System.Windows.Input;
using System.Windows.Media;
using AudioPilot.Constants;
using AudioPilot.Logging;

namespace AudioPilot.Behaviors
{
    /// <summary>Provides themed, read-only hover content through WPF's disabled-control hit testing.</summary>
    internal sealed class DisabledToolTipSupport : IDisposable
    {
        private readonly FrameworkElement _target;
        private readonly Func<string?> _getText;
        private ToolTip? _toolTip;
        private Window? _mouseWindow;
        private List<(DependencyProperty Property, object Value)>? _overrides;
        private bool _unloaded;
        private bool _disposed;

        internal DisabledToolTipSupport(FrameworkElement target, Func<string?> getText)
        {
            _target = target;
            _getText = getText;
            target.IsEnabledChanged += OnIsEnabledChanged;
            target.IsVisibleChanged += OnIsVisibleChanged;
            target.Loaded += OnLoaded;
            target.Unloaded += OnUnloaded;
            target.ToolTipOpening += OnToolTipOpening;
        }

        internal bool Refresh()
        {
            if (_disposed || _unloaded || _target.IsEnabled)
            {
                RemoveToolTip();
                return false;
            }

            if (_toolTip == null)
            {
                if (_target.ReadLocalValue(FrameworkElement.ToolTipProperty) != DependencyProperty.UnsetValue || _target.ToolTip != null) return false;
                _toolTip = new ToolTip
                {
                    Focusable = false,
                    IsHitTestVisible = false,
                    Placement = PlacementMode.Relative,
                    PlacementTarget = _target,
                    Content = new TextBlock
                    {
                        FontFamily = new FontFamily("Segoe UI"),
                        FontSize = 12,
                        FontWeight = FontWeights.Normal,
                        TextWrapping = TextWrapping.Wrap,
                        MaxWidth = 300,
                    },
                };
                _toolTip.Opened += OnToolTipOpened;
                _toolTip.Closed += OnToolTipClosed;
                SetDefault(ToolTipService.ShowOnDisabledProperty, true);
                SetDefault(ToolTipService.InitialShowDelayProperty, AppConstants.Timing.TooltipHoverDelayMs);
                SetDefault(ToolTipService.ShowDurationProperty, int.MaxValue);
                _target.ToolTip = _toolTip;
            }

            if (!ReferenceEquals(_target.ToolTip, _toolTip)) return false;
            string? text = null;
            try
            {
                text = _getText();
            }
            catch (Exception ex)
            {
                Logger.Instance.Warning("DisabledToolTipSupport", "disabled-tooltip-content-failed", nameof(Refresh), ex);
            }
            ((TextBlock)_toolTip.Content).Text = text ?? string.Empty;
            if (!string.IsNullOrWhiteSpace(text)) return true;
            _toolTip.IsOpen = false;
            return false;
        }

        internal void InvalidateContent()
        {
            if (_toolTip == null) return;
            _toolTip.IsOpen = false;
            // Opening refreshes the binding after the new data context has settled.
            ((TextBlock)_toolTip.Content).Text = string.Empty;
        }

        public void Dispose()
        {
            if (_disposed) return;
            _disposed = true;
            _target.IsEnabledChanged -= OnIsEnabledChanged;
            _target.IsVisibleChanged -= OnIsVisibleChanged;
            _target.Loaded -= OnLoaded;
            _target.Unloaded -= OnUnloaded;
            _target.ToolTipOpening -= OnToolTipOpening;
            RemoveToolTip();
        }

        private void OnIsEnabledChanged(object sender, DependencyPropertyChangedEventArgs e) => Refresh();

        private void OnIsVisibleChanged(object sender, DependencyPropertyChangedEventArgs e)
        {
            if (e.NewValue is true) Refresh();
            else RemoveToolTip();
        }

        private void OnLoaded(object sender, RoutedEventArgs e)
        {
            _unloaded = false;
            Refresh();
        }

        private void OnUnloaded(object sender, RoutedEventArgs e)
        {
            _unloaded = true;
            RemoveToolTip();
        }

        private void OnToolTipOpening(object sender, ToolTipEventArgs e)
        {
            if (_toolTip != null && ReferenceEquals(e.OriginalSource, _target) && ReferenceEquals(_target.ToolTip, _toolTip)
                && (Window.GetWindow(_target) is { IsActive: false } || !Refresh()))
            {
                e.Handled = true;
            }
        }

        private void SetDefault(DependencyProperty property, object value)
        {
            if (_target.ReadLocalValue(property) != DependencyProperty.UnsetValue) return;
            _target.SetValue(property, value);
            (_overrides ??= []).Add((property, value));
        }

        private void OnToolTipOpened(object sender, RoutedEventArgs e)
        {
            StopMouseTracking();
            if (Window.GetWindow(_target) is not { IsActive: true } window)
            {
                _toolTip?.IsOpen = false;
                return;
            }
            _mouseWindow = window;
            window.AddHandler(Mouse.PreviewMouseMoveEvent, new MouseEventHandler(OnMouseMove), handledEventsToo: true);
            window.Deactivated += OnWindowUnavailable;
            window.MouseLeave += OnWindowUnavailable;
            UpdatePosition(Mouse.GetPosition(_target));
        }

        private void OnToolTipClosed(object sender, RoutedEventArgs e) => StopMouseTracking();

        private void OnWindowUnavailable(object? sender, EventArgs e)
        {
            _toolTip?.IsOpen = false;
            StopMouseTracking();
        }

        private void OnMouseMove(object sender, MouseEventArgs e) => UpdatePosition(e.GetPosition(_target));

        private void UpdatePosition(Point position)
        {
            if (_toolTip == null) return;
            if (!_toolTip.IsOpen) { StopMouseTracking(); return; }
            if (_disposed || _unloaded || _target.IsEnabled || !_target.IsVisible || !ReferenceEquals(_target.ToolTip, _toolTip))
            {
                _toolTip.IsOpen = false;
                StopMouseTracking();
                return;
            }
            double horizontal = position.X + 12;
            double vertical = position.Y + 12;
            if (Math.Abs(_toolTip.HorizontalOffset - horizontal) >= 0.25) _toolTip.HorizontalOffset = horizontal;
            if (Math.Abs(_toolTip.VerticalOffset - vertical) >= 0.25) _toolTip.VerticalOffset = vertical;
        }

        private void StopMouseTracking()
        {
            if (_mouseWindow == null) return;
            _mouseWindow.RemoveHandler(Mouse.PreviewMouseMoveEvent, new MouseEventHandler(OnMouseMove));
            _mouseWindow.Deactivated -= OnWindowUnavailable;
            _mouseWindow.MouseLeave -= OnWindowUnavailable;
            _mouseWindow = null;
        }

        private void RemoveToolTip()
        {
            if (_toolTip == null) return;
            _toolTip.IsOpen = false;
            StopMouseTracking();
            _toolTip.Opened -= OnToolTipOpened;
            _toolTip.Closed -= OnToolTipClosed;
            if (ReferenceEquals(_target.ToolTip, _toolTip)) _target.ClearValue(FrameworkElement.ToolTipProperty);
            _toolTip = null;
            if (_overrides == null) return;
            foreach (var (property, value) in _overrides)
            {
                if (Equals(_target.ReadLocalValue(property), value)) _target.ClearValue(property);
            }
            _overrides.Clear();
        }
    }
}
