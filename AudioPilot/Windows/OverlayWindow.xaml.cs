using System.ComponentModel;
using System.Globalization;
using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Documents;
using System.Windows.Interop;
using System.Windows.Media;
using System.Windows.Media.Animation;
using System.Windows.Threading;
using AudioPilot.Constants;
using AudioPilot.Localization;
using AudioPilot.Logging;
using AudioPilot.Models;
using Microsoft.Win32;

namespace AudioPilot
{
    public partial class OverlayWindow : Window
    {
        internal readonly record struct OverlayPixelPlacement(int Left, int Top, int Width, int Height);

        private const uint MonitorDefaultToPrimary = 1;
        private const uint MonitorDefaultToNearest = 2;
        private const int WmMouseActivate = 0x0021;
        private const int MaNoActivate = 3;
        private const int ExtendedWindowStyleIndex = -20;
        private const int WsExToolWindow = 0x00000080;
        private const int WsExNoActivate = 0x08000000;
        private const int WsExTransparent = 0x00000020;
        private const nint HwndTopMost = -1;
        private const int UserDefaultScreenDpi = 96;
        private const int MdtEffectiveDpi = 0;
        private const uint SwpNoSize = 0x0001;
        private const uint SwpNoZOrder = 0x0004;
        private const uint SwpNoActivate = 0x0010;
        private const uint SwpNoOwnerZOrder = 0x0200;
        private static readonly Logger _logger = Logger.Instance;
        private readonly DispatcherTimer _closeTimer;
        private readonly Storyboard? _fadeOutStoryboard;
        private readonly OverlayInlineBuilder _inlineBuilder;
        private readonly ColorEmojiImageSourceFactory _emojiImageSourceFactory;
        private readonly double _baseOverlayTextFontSize;
        private readonly double _baseStructuredHeaderTextFontSize;
        private readonly double _baseStructuredRowTextFontSize;
        private readonly double _baseMediaHeaderTextFontSize;
        private readonly double _baseMediaTitleTextFontSize;
        private readonly double _baseMediaArtistTextFontSize;
        private readonly double _baseMinHeightDip;
        private int _structuredOverlayRowCount;
        private OverlayPosition _position = OverlayPosition.TopRight;
        private OverlayMonitorMode _monitorMode = OverlayMonitorMode.Cursor;
        private int _stackIndex;
        private int? _stackOffsetPixels;
        private int _stackAdvancePixels = 1;
        private double _durationSeconds = AudioPilot.Constants.AppConstants.Timing.OverlayAutoHideSeconds;
        private bool _repositionQueued;
        private bool _refreshTargetMonitorQueued;
        private HwndSource? _hwndSource;
        private nint _overlayWindowHandle;
        private nint _targetMonitor;
        private string _targetMonitorSource = "none";
        private bool _isFadeInRunning;
        private DoubleAnimation? _fadeInAnimation;
        private bool _isFadeInCompletionHooked;
        private bool _isFadeOutCompletionHooked;

        [LibraryImport("user32.dll")]
        private static partial nint GetForegroundWindow();

        [LibraryImport("user32.dll", EntryPoint = "GetWindowLongW", SetLastError = true)]
        private static partial int GetWindowLong(nint hwnd, int index);

        [LibraryImport("user32.dll", EntryPoint = "SetWindowLongW", SetLastError = true)]
        private static partial int SetWindowLong(nint hwnd, int index, int value);

        [LibraryImport("user32.dll")]
        private static partial nint MonitorFromWindow(nint hwnd, uint dwFlags);

        [LibraryImport("user32.dll")]
        private static partial nint MonitorFromPoint(POINT pt, uint dwFlags);

        [LibraryImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool GetCursorPos(out POINT lpPoint);

        [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool GetMonitorInfo(nint hMonitor, ref MONITORINFO lpmi);

        [LibraryImport("Shcore.dll")]
        private static partial int GetDpiForMonitor(nint hmonitor, int dpiType, out uint dpiX, out uint dpiY);

        [LibraryImport("user32.dll")]
        private static partial uint GetDpiForWindow(nint hwnd);

        [LibraryImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool SetWindowPos(nint hWnd, nint hWndInsertAfter, int x, int y, int cx, int cy, uint uFlags);

        public OverlayWindow(string text) : this(text, foregroundAppIcons: null) { }

        private readonly bool _ownsForegroundAppIcons;

        internal OverlayWindow(string text, MixerAppIconProvider? foregroundAppIcons)
        {
            InitializeComponent();
            _foregroundAppIcons = foregroundAppIcons;
            _ownsForegroundAppIcons = foregroundAppIcons == null;
            IsVisibleChanged += (_, _) =>
            {
                if (!IsVisible)
                {
                    ResetOverlayImages();
                    _emojiImageSourceFactory?.ReleaseNativeFactories();
                    if (_ownsForegroundAppIcons && _foregroundAppIcons != null)
                    {
                        _foregroundAppIcons.Dispose();
                        _foregroundAppIcons = null;
                    }
                }
            };

            ShowActivated = false;
            _emojiImageSourceFactory = new ColorEmojiImageSourceFactory();
            _inlineBuilder = new OverlayInlineBuilder(_emojiImageSourceFactory);
            MediaTitleText.SetEmojiImageSourceFactory(_emojiImageSourceFactory);
            MediaArtistText.SetEmojiImageSourceFactory(_emojiImageSourceFactory);
            SetOverlayText(text);

            Opacity = 1.0;

            _closeTimer = new DispatcherTimer
            {
                Interval = TimeSpan.FromSeconds(_durationSeconds)
            };
            _closeTimer.Tick += OnCloseTimerTick;

            _fadeOutStoryboard = Resources["FadeOutStoryboard"] as Storyboard;
            _baseOverlayTextFontSize = OverlayText.FontSize;
            _baseStructuredHeaderTextFontSize = StructuredHeaderText.FontSize;
            _baseStructuredRowTextFontSize = StructuredRow1ValueText.FontSize;
            _baseMediaHeaderTextFontSize = MediaHeaderText.FontSize;
            _baseMediaTitleTextFontSize = MediaTitleText.FontSize;
            _baseMediaArtistTextFontSize = MediaArtistText.FontSize;
            _baseMinHeightDip = MinHeight;

            SourceInitialized += OnSourceInitialized;
            SystemEvents.DisplaySettingsChanged += OnDisplaySettingsChanged;
        }

        private void OnSourceInitialized(object? sender, EventArgs e)
        {
            _overlayWindowHandle = new WindowInteropHelper(this).Handle;
            _hwndSource = _overlayWindowHandle != nint.Zero ? HwndSource.FromHwnd(_overlayWindowHandle) : null;
            _hwndSource?.AddHook(WndProc);
            if (_overlayWindowHandle != nint.Zero)
            {
                int style = GetWindowLong(_overlayWindowHandle, ExtendedWindowStyleIndex);
                Marshal.SetLastPInvokeError(0);
                if (SetWindowLong(_overlayWindowHandle, ExtendedWindowStyleIndex, style | WsExNoActivate | WsExTransparent | WsExToolWindow) == 0
                    && Marshal.GetLastPInvokeError() is int error and not 0)
                {
                    _logger.Warning("OverlayWindow", "overlay-input-transparency-failed", nameof(OnSourceInitialized), new Win32Exception(error));
                }
            }
        }

        private IntPtr WndProc(IntPtr hwnd, int msg, IntPtr wParam, IntPtr lParam, ref bool handled)
        {
            if (msg == WmMouseActivate)
            {
                handled = true;
                return (nint)MaNoActivate;
            }

            try
            {
                if (DialogWorkAreaLifetime.IsDpiOrWorkAreaChange(msg, wParam))
                {
                    QueueReposition();
                }
            }
            catch (Exception ex)
            {
                TryLogPositioningFailure("display-metrics-change", ex);
            }

            return IntPtr.Zero;
        }

        private void OnDisplaySettingsChanged(object? sender, EventArgs e)
        {
            if (AppDispatcherHelper.IsDispatcherUnavailable(Dispatcher))
            {
                return;
            }

            try
            {
                _ = Dispatcher.BeginInvoke(() => QueueReposition(refreshTargetMonitor: true), DispatcherPriority.Loaded);
            }
            catch (InvalidOperationException) when (AppDispatcherHelper.IsDispatcherUnavailable(Dispatcher))
            {
            }
        }

        private void QueueReposition(bool refreshTargetMonitor = false)
        {
            if (refreshTargetMonitor)
            {
                _refreshTargetMonitorQueued = true;
            }

            if (!IsVisible || _repositionQueued)
            {
                return;
            }

            _repositionQueued = true;
            if (AppDispatcherHelper.IsDispatcherUnavailable(Dispatcher))
            {
                _repositionQueued = false;
                return;
            }

            try
            {
                _ = Dispatcher.BeginInvoke(() =>
                {
                    _repositionQueued = false;
                    try
                    {
                        if (!IsVisible)
                        {
                            return;
                        }

                        if (_refreshTargetMonitorQueued)
                        {
                            _refreshTargetMonitorQueued = false;
                            RefreshTargetMonitor();
                        }

                        PositionWindow();
                    }
                    catch (Exception ex)
                    {
                        _refreshTargetMonitorQueued = false;
                        TryLogPositioningFailure("queued-reposition", ex);
                    }
                }, DispatcherPriority.Loaded);
            }
            catch (InvalidOperationException ex) when (AppDispatcherHelper.IsDispatcherUnavailable(Dispatcher))
            {
                _repositionQueued = false;
                TryLogQueueRepositionShutdown(ex);
            }
        }

        private static void TryLogPositioningFailure(string stage, Exception exception)
        {
            try
            {
                _logger.Warning(
                    "OverlayWindow",
                    () => $"overlay-positioning-failed | stage={stage} exceptionType={exception.GetType().Name}");
            }
            catch (Exception)
            {
            }
        }

        private void TryLogQueueRepositionShutdown(Exception ex)
        {
            const string message = "Skipping queued reposition because dispatcher shutdown is in progress";

            try
            {
                _logger.Trace("OverlayWindow", $"{message} | error={ex.GetType().Name}", nameof(QueueReposition));
            }
            catch (Exception loggingEx)
            {
                LifecycleFallbackDiagnostics.Write("OverlayWindow", message, nameof(QueueReposition), ex, loggingEx);
            }
        }

        private void RefreshTargetMonitor()
        {
            if (TryGetTargetMonitor(out nint monitor, out string source))
            {
                _targetMonitor = monitor;
                _targetMonitorSource = source;
            }
        }

        public void UpdateContent(string text)
        {
            SetOverlayText(text);
            Opacity = 1.0;
            StopFadeOut();
            if (!DeferLayoutUntilShow) UpdateLayout();
        }

        public void UpdateContent(OverlayActionStateKind stateKind, string text, string? detail = null)
        {
            string brushKey = stateKind switch
            {
                OverlayActionStateKind.Enabled => "OverlaySuccessTextBrush",
                OverlayActionStateKind.Neutral => "OverlayPrimaryTextBrush",
                _ => "OverlayErrorDeviceBrush"
            };

            if (detail == null)
            {
                ResetOverlayText();
                AppendHeading(OverlayText, text, FontWeights.Bold, brushKey);
            }
            else
            {
                ShowStructuredOverlay(text);
                AddStructuredOverlayRow(label: null, detail, brushKey, localizeValue: true);
            }

            Opacity = 1.0;
            StopFadeOut();
            if (!DeferLayoutUntilShow) UpdateLayout();
        }

        internal bool DeferLayoutUntilShow { get; set; }

        internal int StackAdvancePixels => _stackAdvancePixels;

        public void ApplyDisplayOptions(OverlayPosition position, double durationSeconds, int stackIndex, int? stackOffsetPixels = null, OverlayMonitorMode monitorMode = OverlayMonitorMode.Cursor)
        {
            bool anchorChanged = _position != position;
            bool monitorModeChanged = _monitorMode != monitorMode;
            _position = position;
            _monitorMode = monitorMode;
            _stackIndex = Math.Max(0, stackIndex);
            _stackOffsetPixels = stackOffsetPixels.HasValue
                ? Math.Max(0, stackOffsetPixels.Value)
                : null;
            _durationSeconds = Math.Clamp(durationSeconds, 0.5, 10.0);
            _closeTimer.Interval = TimeSpan.FromSeconds(_durationSeconds);
            if (anchorChanged || monitorModeChanged) QueueReposition(refreshTargetMonitor: monitorModeChanged);
        }

        public void UpdateContent(OverlayDeviceKind kind, string header, string deviceName, OverlayActionStateKind? headerState = null, bool verbatim = false) =>
            UpdateDeviceContent(kind, header, deviceName, headerState, verbatim: verbatim);

        internal void UpdateForegroundAppContent(string header, string appName, OverlayActionStateKind? headerState, ForegroundProcessTarget target)
        {
            Task<ImageSource?>? icon = target is { ProcessId: > 0, StartedUtcTicks: > 0 }
                ? (_foregroundAppIcons ??= new()).GetProcessIconAsync((uint)target.ProcessId, target.StartedUtcTicks)
                : null;
            if (icon is { IsCompletedSuccessfully: true, Result: null }) icon = null;
            UpdateDeviceContent(OverlayDeviceKind.Output, header, BoundForegroundAppName(appName), headerState, icon);
        }

        private static string BoundForegroundAppName(string name)
        {
            // The name occupies at most three lines. Bound the input before WPF creates all the inlines.
            const int maxLength = 256;
            if (name.Length <= maxLength) return name;

            // Include the code point beyond the cutoff to detect a text element that crosses it.
            ReadOnlySpan<char> prefix = name.AsSpan(0, maxLength + 1);
            int length = 0;
            while (length < maxLength - 1)
            {
                int next = length + StringInfo.GetNextTextElementLength(prefix[length..]);
                if (next >= maxLength) break;
                length = next;
            }
            return string.Concat(prefix[..length], "…");
        }

        private void UpdateDeviceContent(OverlayDeviceKind kind, string header, string deviceName, OverlayActionStateKind? headerState,
            Task<ImageSource?>? foregroundIcon = null, bool verbatim = false)
        {
            string deviceBrushKey = kind switch
            {
                OverlayDeviceKind.Input => "OverlayInputDeviceBrush",
                OverlayDeviceKind.Error => "OverlayErrorDeviceBrush",
                _ => "OverlayOutputDeviceBrush"
            };

            ShowStructuredOverlay(header, headerState switch
            {
                OverlayActionStateKind.Enabled => "OverlaySuccessTextBrush",
                OverlayActionStateKind.Disabled => "OverlayErrorDeviceBrush",
                _ => "OverlayPrimaryTextBrush",
            }, verbatim);
            SetIcon(kind switch { OverlayDeviceKind.Input => OverlayIcon.Microphone, OverlayDeviceKind.Error => OverlayIcon.Warning, _ => OverlayIcon.Speaker });

            if (kind == OverlayDeviceKind.Input &&
                deviceName.Contains('\n', StringComparison.Ordinal) &&
                TrySplitListenOverlayDeviceLines(deviceName, out string inputLine, out string outputLine))
            {
                AddStructuredOverlayRow(label: null, inputLine, "OverlayInputDeviceBrush");
                AddStructuredOverlayRow("To: ", outputLine[4..], "OverlayOutputDeviceBrush");
            }
            else
            {
                bool isMessage = header is "Shortcut unavailable" or "Mute change partially applied" or "Could not change mute state"
                    or "No connected input devices" or "No connected output devices" or "Monitor output unavailable"
                    or "Input listen unavailable" or "Could not change input listen"
                    or "Routine skipped" or "Routine action unavailable" or "Routine failed";
                AddStructuredOverlayRow(label: null, deviceName, deviceBrushKey, localizeValue: !verbatim && isMessage);
            }

            if (foregroundIcon != null)
            {
                double gutter = ForegroundAppIcon.Width + ForegroundAppIcon.Margin.Right;
                StructuredOverlayPanel.Margin = new Thickness(gutter, 0, gutter, 0);
                _pendingForegroundAppIcon = foregroundIcon;
                ForegroundAppIcon.Visibility = Visibility.Hidden;
            }

            Opacity = 1.0;
            StopFadeOut();
            if (!DeferLayoutUntilShow) UpdateLayout();
        }

        public void UpdateAudioStatusContent(AudioStatusSnapshot snapshot)
        {
            ShowStructuredOverlay("Audio status");
            AddEndpoint("Output: ", snapshot.Output, "OverlayOutputDeviceBrush", Controls.AppMenuGlyphs.Output);
            AddEndpoint("Mic: ", snapshot.Input, "OverlayInputDeviceBrush", Controls.AppMenuGlyphs.Input);
            Opacity = 1.0;
            StopFadeOut();
            if (!DeferLayoutUntilShow) UpdateLayout();

            void AddEndpoint(string label, AudioEndpointStatus endpoint, string brushKey, Geometry geometry)
            {
                string name = endpoint.Kind switch
                {
                    AudioEndpointStatusKind.NoDevice => "No default device",
                    AudioEndpointStatusKind.Unavailable => "Status unavailable",
                    _ => string.IsNullOrWhiteSpace(endpoint.DeviceName) ? "Unknown device" : endpoint.DeviceName,
                };
                AddStructuredOverlayRow(label, name, endpoint.Kind == AudioEndpointStatusKind.Available ? brushKey : "OverlayPrimaryTextBrush",
                    localizeValue: endpoint.Kind != AudioEndpointStatusKind.Available || string.IsNullOrWhiteSpace(endpoint.DeviceName));
                var labelText = GetStructuredOverlayRow(_structuredOverlayRowCount).LabelText;
                var glyph = new System.Windows.Shapes.Path
                {
                    Data = geometry,
                    Width = 16,
                    Height = 16,
                    Stretch = Stretch.Uniform,
                    StrokeThickness = 1.5,
                    Margin = new Thickness(0, 0, 5, 0),
                    Focusable = false,
                    IsHitTestVisible = false,
                };
                glyph.SetResourceReference(System.Windows.Shapes.Shape.StrokeProperty, "OverlayPrimaryTextBrush");
                labelText.Inlines.InsertBefore(labelText.Inlines.FirstInline,
                    new InlineUIContainer(glyph) { BaselineAlignment = BaselineAlignment.Center });
                if (endpoint.Kind == AudioEndpointStatusKind.Available)
                {
                    object volume = endpoint.VolumePercent is float percent && float.IsFinite(percent)
                        ? $"{VolumePercent.Format(percent)}%"
                        : new LocalizedText("Overlay_VolumeUnavailable");
                    var mute = new LocalizedText(endpoint.Muted switch
                    {
                        true => "Overlay_Muted",
                        false => "Overlay_Unmuted",
                        _ => "Overlay_MuteStateUnavailable",
                    });
                    string statusBrushKey = endpoint.Muted switch
                    {
                        true => "OverlayErrorDeviceBrush",
                        false => "OverlaySuccessTextBrush",
                        _ => "OverlayPrimaryTextBrush",
                    };
                    AddStructuredOverlayRow(label: null, string.Empty, statusBrushKey, valueResource: new("Overlay_EndpointStatus", volume, mute));
                }
            }
        }

        public void UpdateRoutineContent(string header, string? outputDeviceName, string? inputDeviceName)
        {
            ShowStructuredOverlay(header);

            if (!string.IsNullOrWhiteSpace(outputDeviceName))
            {
                AddStructuredOverlayRow(label: null, outputDeviceName, "OverlayOutputDeviceBrush");
            }

            if (!string.IsNullOrWhiteSpace(inputDeviceName))
            {
                AddStructuredOverlayRow(label: null, inputDeviceName, "OverlayInputDeviceBrush");
            }

            Opacity = 1.0;
            StopFadeOut();
            if (!DeferLayoutUntilShow) UpdateLayout();
        }

        public void UpdateRoutinePartialContent(string header, string? outputDeviceName, string? inputDeviceName, string? failedOutputDeviceName, string? failedInputDeviceName)
        {
            ShowStructuredOverlay(header);

            if (!string.IsNullOrWhiteSpace(outputDeviceName))
            {
                AddStructuredOverlayRow("Output: ", outputDeviceName, "OverlayOutputDeviceBrush");
            }

            if (!string.IsNullOrWhiteSpace(failedOutputDeviceName))
            {
                AddStructuredOverlayRow("Output failed: ", failedOutputDeviceName, "OverlayErrorDeviceBrush");
            }

            if (!string.IsNullOrWhiteSpace(inputDeviceName))
            {
                AddStructuredOverlayRow("Input: ", inputDeviceName, "OverlayInputDeviceBrush");
            }

            if (!string.IsNullOrWhiteSpace(failedInputDeviceName))
            {
                AddStructuredOverlayRow("Input failed: ", failedInputDeviceName, "OverlayErrorDeviceBrush");
            }

            Opacity = 1.0;
            StopFadeOut();
            if (!DeferLayoutUntilShow) UpdateLayout();
        }

        private static bool TrySplitListenOverlayDeviceLines(string deviceName, out string inputLine, out string outputLine)
        {
            inputLine = string.Empty;
            outputLine = string.Empty;

            string[] parts = deviceName.Split('\n', 2, StringSplitOptions.None);
            if (parts.Length != 2)
            {
                return false;
            }

            inputLine = parts[0];
            outputLine = parts[1];

            return !string.IsNullOrWhiteSpace(inputLine) &&
                   outputLine.StartsWith("To: ", StringComparison.OrdinalIgnoreCase);
        }

        internal void SetIcon(OverlayIcon icon)
        {
            foreach (var glyph in new[] { PlainGlyph, StructuredGlyph, MediaGlyph })
            {
                glyph.Data = null;
                glyph.Visibility = Visibility.Collapsed;
            }
            var target = MediaOverlayPanel.Visibility == Visibility.Visible ? MediaGlyph
                : StructuredOverlayPanel.Visibility == Visibility.Visible ? StructuredGlyph : PlainGlyph;
            target.Data = icon switch
            {
                OverlayIcon.Speaker => Controls.AppMenuGlyphs.Output,
                OverlayIcon.SpeakerMuted => Controls.AppMenuGlyphs.OutputMuted,
                OverlayIcon.Microphone => Controls.AppMenuGlyphs.Input,
                OverlayIcon.MicrophoneMuted => Controls.AppMenuGlyphs.InputMuted,
                OverlayIcon.Play => Controls.AppMenuGlyphs.Routine,
                OverlayIcon.Pause => Controls.AppMenuGlyphs.Pause,
                OverlayIcon.Next => Controls.AppMenuGlyphs.Next,
                OverlayIcon.Previous => Controls.AppMenuGlyphs.Previous,
                OverlayIcon.SeekForward => Controls.AppMenuGlyphs.SeekForward,
                OverlayIcon.SeekBackward => Controls.AppMenuGlyphs.SeekBackward,
                OverlayIcon.Media => Controls.AppMenuGlyphs.Media,
                OverlayIcon.Information => Controls.AppMenuGlyphs.Information,
                OverlayIcon.Warning => Controls.AppMenuGlyphs.Warning,
                _ => null,
            };
            target.Visibility = target.Data == null ? Visibility.Collapsed : Visibility.Visible;
        }

        private void SetOverlayText(string text)
        {
            ResetOverlayText();
            AppendHeading(OverlayText, text, FontWeights.Normal);
        }

        private void ResetOverlayText()
        {
            ResetOverlayImages();
            SetIcon(OverlayIcon.None);
            MediaOverlayPanel.Visibility = Visibility.Collapsed;
            StructuredOverlayPanel.Visibility = Visibility.Collapsed;
            OverlayText.Visibility = Visibility.Visible;
            PlainHeadingPanel.Visibility = Visibility.Visible;
            OverlayText.Inlines.Clear();
            ClearStructuredOverlay();
        }

        private void AppendHeading(TextBlock target, string text, FontWeight weight, string? brush = null)
        {
            string? key = OverlayLabels.FindKey(text);
            if (key == null && !AppMessages.CanTranslateOverlayHeading(text))
            {
                _inlineBuilder.Append(target, text, weight, brush);
                return;
            }

            var run = new Run { FontWeight = weight };
            if (brush != null) run.SetResourceReference(TextElement.ForegroundProperty, brush);
            // Attach first so the initial binding reads this window's language.
            target.Inlines.Add(run);
            if (key == null) LocalizationContext.SetMessage(run, Run.TextProperty, text);
            else LocalizationContext.SetText(run, Run.TextProperty, new(key));
        }

        private void ShowStructuredOverlay(string header, string headerBrushKey = "OverlayPrimaryTextBrush", bool verbatim = false)
        {
            ResetOverlayText();
            OverlayText.Visibility = Visibility.Collapsed;
            PlainHeadingPanel.Visibility = Visibility.Collapsed;
            StructuredOverlayPanel.Visibility = Visibility.Visible;
            if (verbatim)
            {
                _inlineBuilder.Append(StructuredHeaderText, header, FontWeights.Bold, headerBrushKey);
                return;
            }

            // Keep the routine's name (including emoji and earlier separators) outside translation.
            int separator = header.LastIndexOf(" - ", StringComparison.Ordinal);
            string? suffix = separator <= 0 ? null : header.AsSpan(separator + 3) switch
            {
                "Output" => "Common_Output",
                "Input" => "Common_Input",
                "Output/Input" => "Overlay_RoutineCombined",
                "Partial" => "Overlay_RoutinePartial",
                _ => null,
            };
            if (suffix == null)
            {
                AppendHeading(StructuredHeaderText, header, FontWeights.Bold, headerBrushKey);
                return;
            }
            _inlineBuilder.Append(StructuredHeaderText, header[..(separator + 3)], FontWeights.Bold, headerBrushKey);
            var run = new Run { FontWeight = FontWeights.Bold };
            run.SetResourceReference(TextElement.ForegroundProperty, headerBrushKey);
            StructuredHeaderText.Inlines.Add(run);
            LocalizationContext.SetText(run, Run.TextProperty, new(suffix));
        }

        private void AddStructuredOverlayRow(string? label, string value, string valueBrushKey, bool localizeValue = false,
            LocalizedText? valueResource = null)
        {
            if (_structuredOverlayRowCount >= 4)
            {
                return;
            }

            _structuredOverlayRowCount++;
            (Grid row, TextBlock labelText, TextBlock valueText) = GetStructuredOverlayRow(_structuredOverlayRowCount);
            row.Visibility = Visibility.Visible;

            if (string.IsNullOrWhiteSpace(label))
            {
                labelText.Visibility = Visibility.Collapsed;
                valueText.TextAlignment = TextAlignment.Center;
            }
            else
            {
                labelText.Visibility = Visibility.Visible;
                AppendHeading(labelText, label, FontWeights.SemiBold, "OverlayPrimaryTextBrush");
                valueText.TextAlignment = TextAlignment.Left;
            }

            if (valueResource != null)
            {
                var run = new Run { FontWeight = FontWeights.Bold };
                run.SetResourceReference(TextElement.ForegroundProperty, valueBrushKey);
                valueText.Inlines.Add(run);
                LocalizationContext.SetText(run, Run.TextProperty, valueResource);
            }
            else if (localizeValue)
            {
                // Routine execution can join failures from multiple endpoints in one detail.
                // Keep complete catalog entries intact and bind each known sentence separately.
                int end;
                while ((end = value.IndexOf(". ", StringComparison.Ordinal)) > 0
                    && !AppMessages.CanTranslateOverlayHeading(value))
                {
                    string sentence = value[..(end + 1)];
                    if (!AppMessages.CanTranslateOverlayHeading(sentence)) break;
                    AppendHeading(valueText, sentence, FontWeights.Bold, valueBrushKey);
                    _inlineBuilder.Append(valueText, " ", FontWeights.Bold, valueBrushKey);
                    value = value[(end + 2)..];
                }
                AppendHeading(valueText, value, FontWeights.Bold, valueBrushKey);
            }
            else _inlineBuilder.Append(valueText, value, FontWeights.Bold, valueBrushKey);
        }

        private (Grid Row, TextBlock LabelText, TextBlock ValueText) GetStructuredOverlayRow(int rowNumber)
        {
            return rowNumber switch
            {
                1 => (StructuredRow1, StructuredRow1LabelText, StructuredRow1ValueText),
                2 => (StructuredRow2, StructuredRow2LabelText, StructuredRow2ValueText),
                3 => (StructuredRow3, StructuredRow3LabelText, StructuredRow3ValueText),
                _ => (StructuredRow4, StructuredRow4LabelText, StructuredRow4ValueText)
            };
        }

        internal bool CanUpdateSwitchHint => IsVisible && _closeTimer.IsEnabled;

        internal void SetSwitchHint(SwitchHint hint)
        {
            LocalizationContext.SetText(SwitchHintText, TextBlock.TextProperty, new(hint switch
            {
                SwitchHint.CommunicationsExcluded => "Overlay_SwitchCommunicationsExcluded",
                SwitchHint.Playback => "Overlay_SwitchOtherPlayback",
                SwitchHint.Recording => "Overlay_SwitchOtherRecording",
                _ => throw new ArgumentOutOfRangeException(nameof(hint))
            }));
            SwitchHintPanel.Visibility = Visibility.Visible;
            // Changing the height of an already visible result must preserve its anchor and original timer.
            if (hint != SwitchHint.CommunicationsExcluded) QueueReposition();
        }

        private void ClearStructuredOverlay()
        {
            if (SwitchHintPanel.Visibility == Visibility.Visible)
            {
                SwitchHintPanel.Visibility = Visibility.Collapsed;
                SwitchHintText.ClearValue(TextBlock.TextProperty);
            }
            StructuredHeaderText.Inlines.Clear();
            // Only rows populated by the previous notification have content to detach.
            while (_structuredOverlayRowCount > 0)
            {
                var (row, labelText, valueText) = GetStructuredOverlayRow(_structuredOverlayRowCount--);
                row.Visibility = Visibility.Collapsed;
                labelText.Visibility = Visibility.Collapsed;
                valueText.TextAlignment = TextAlignment.Center;
                labelText.Inlines.Clear();
                valueText.Inlines.Clear();
            }
        }

        public void UpdateContent(string header, string title, string? artist, string? detail = null, bool reserveArtworkSpace = false,
            string? sourceAppUserModelId = null, string? albumTitle = null)
        {
            ResetOverlayImages(reserveArtworkSpace, title, artist, sourceAppUserModelId, albumTitle);
            OverlayText.Visibility = Visibility.Collapsed;
            PlainHeadingPanel.Visibility = Visibility.Collapsed;
            OverlayText.Inlines.Clear();
            StructuredOverlayPanel.Visibility = Visibility.Collapsed;
            ClearStructuredOverlay();

            MediaHeaderText.Inlines.Clear();
            AppendHeading(MediaHeaderText, header, FontWeights.Bold, "OverlayPrimaryTextBrush");
            SetMediaOverlayText(MediaTitleText, title, FontWeights.Bold, "OverlayOutputDeviceBrush");
            SetMediaOverlayText(MediaArtistText, artist ?? string.Empty, FontWeights.Bold, "OverlayInputDeviceBrush");
            MediaArtistText.Visibility = string.IsNullOrWhiteSpace(artist)
                ? Visibility.Collapsed
                : Visibility.Visible;
            MediaDetailText.Text = detail ?? string.Empty;
            MediaDetailText.Visibility = string.IsNullOrWhiteSpace(detail) ? Visibility.Collapsed : Visibility.Visible;
            MediaOverlayPanel.Visibility = Visibility.Visible;
            SetIcon(OverlayIcon.Media);

            Opacity = 1.0;
            StopFadeOut();
            if (!DeferLayoutUntilShow) UpdateLayout();
        }

        private static void SetMediaOverlayText(MediaOverlayInlineTextBlock target, string text, FontWeight fontWeight, string brushKey)
        {
            target.Text = text;
            target.FontWeight = fontWeight;
            target.SetResourceReference(MediaOverlayInlineTextBlock.ForegroundProperty, brushKey);
        }

        private void OnCloseTimerTick(object? sender, EventArgs e)
        {
            _closeTimer.Stop();
            BeginFadeOutAndClose();
        }

        private void StopFadeOut()
        {
            if (_fadeInAnimation != null && _isFadeInCompletionHooked)
            {
                _fadeInAnimation.Completed -= OnFadeInCompleted;
                _isFadeInCompletionHooked = false;
            }

            _fadeInAnimation = null;

            if (_fadeOutStoryboard != null && _isFadeOutCompletionHooked)
            {
                _fadeOutStoryboard.Completed -= OnFadeCompleted;
                _isFadeOutCompletionHooked = false;
                _fadeOutStoryboard.Stop(this);
                _fadeOutStoryboard.Remove(this);
            }

            BeginAnimation(OpacityProperty, null);
            _isFadeInRunning = false;
        }

        private void BeginFadeIn()
        {
            _isFadeInRunning = true;

            _fadeInAnimation = new DoubleAnimation
            {
                From = 0,
                To = 1,
                Duration = TimeSpan.FromMilliseconds(AppConstants.Overlay.FadeInDurationMs),
                FillBehavior = FillBehavior.Stop
            };

            _fadeInAnimation.Completed += OnFadeInCompleted;
            _isFadeInCompletionHooked = true;

            BeginAnimation(OpacityProperty, _fadeInAnimation, HandoffBehavior.SnapshotAndReplace);
        }

        private void OnFadeInCompleted(object? sender, EventArgs e)
        {
            if (_fadeInAnimation != null && _isFadeInCompletionHooked)
            {
                _fadeInAnimation.Completed -= OnFadeInCompleted;
                _isFadeInCompletionHooked = false;
            }

            _fadeInAnimation = null;
            _isFadeInRunning = false;
            BeginAnimation(OpacityProperty, null);
            Opacity = 1.0;
        }

        private void BeginFadeOutAndClose()
        {
            CancelOverlayImage();
            if (_fadeOutStoryboard != null)
            {
                if (!_isFadeOutCompletionHooked)
                {
                    _fadeOutStoryboard.Completed += OnFadeCompleted;
                    _isFadeOutCompletionHooked = true;
                }

                _fadeOutStoryboard.Begin(this, HandoffBehavior.SnapshotAndReplace, isControllable: true);
            }
            else
            {
                Hide();
            }
        }

        private void OnFadeCompleted(object? sender, EventArgs e)
        {
            if (_fadeOutStoryboard != null && _isFadeOutCompletionHooked)
            {
                _fadeOutStoryboard.Completed -= OnFadeCompleted;
                _isFadeOutCompletionHooked = false;
                _fadeOutStoryboard.Remove(this);
            }

            Hide();
        }

        private void PositionWindow(bool reassertTopMost = false)
        {
            nint overlayWindowHandle = _overlayWindowHandle;
            if (overlayWindowHandle == nint.Zero)
            {
                return;
            }

            if (_targetMonitor == nint.Zero)
            {
                RefreshTargetMonitor();
            }

            nint monitor = _targetMonitor;
            string source = _targetMonitorSource;

            if (!TryGetMonitorRectsPixels(monitor, out Rect workAreaPixels, out Rect monitorBoundsPixels))
            {
                RefreshTargetMonitor();
                monitor = _targetMonitor;
                source = _targetMonitorSource;
                if (!TryGetMonitorRectsPixels(monitor, out workAreaPixels, out monitorBoundsPixels))
                {
                    return;
                }
            }

            if (MonitorFromWindow(overlayWindowHandle, MonitorDefaultToNearest) != monitor)
            {
                if (!SetWindowPos(overlayWindowHandle, nint.Zero,
                    (int)Math.Round(workAreaPixels.Left), (int)Math.Round(workAreaPixels.Top), 0, 0,
                    SwpNoSize | SwpNoZOrder | SwpNoActivate | SwpNoOwnerZOrder))
                {
                    TryLogPositioningFailure("move-to-monitor", new Win32Exception(Marshal.GetLastPInvokeError()));
                    return;
                }
            }

            if (!TryGetMonitorScale(monitor, overlayWindowHandle, out double targetScaleX, out double targetScaleY))
            {
                return;
            }

            OverlayText.FontSize = _baseOverlayTextFontSize;
            StructuredHeaderText.FontSize = _baseStructuredHeaderTextFontSize;
            StructuredRow1LabelText.FontSize = _baseStructuredRowTextFontSize;
            StructuredRow1ValueText.FontSize = _baseStructuredRowTextFontSize;
            StructuredRow2LabelText.FontSize = _baseStructuredRowTextFontSize;
            StructuredRow2ValueText.FontSize = _baseStructuredRowTextFontSize;
            StructuredRow3LabelText.FontSize = _baseStructuredRowTextFontSize;
            StructuredRow3ValueText.FontSize = _baseStructuredRowTextFontSize;
            StructuredRow4LabelText.FontSize = _baseStructuredRowTextFontSize;
            StructuredRow4ValueText.FontSize = _baseStructuredRowTextFontSize;
            MediaHeaderText.FontSize = _baseMediaHeaderTextFontSize;
            MediaTitleText.FontSize = _baseMediaTitleTextFontSize;
            MediaArtistText.FontSize = _baseMediaArtistTextFontSize;
            MinHeight = _baseMinHeightDip;

            double workLeftPx = workAreaPixels.Left;
            double workTopPx = workAreaPixels.Top;
            double workRightPx = workAreaPixels.Right;
            double workBottomPx = workAreaPixels.Bottom;
            int workWidthPx = Math.Max(0, (int)Math.Round(workAreaPixels.Width));
            int workHeightPx = Math.Max(0, (int)Math.Round(workAreaPixels.Height));
            if (workWidthPx <= 0 || workHeightPx <= 0)
            {
                return;
            }

            double monitorLeftPx = monitorBoundsPixels.Left;
            double monitorTopPx = monitorBoundsPixels.Top;
            double monitorRightPx = monitorBoundsPixels.Right;
            double monitorBottomPx = monitorBoundsPixels.Bottom;
            int monitorWidthPx = Math.Max(0, (int)Math.Round(monitorBoundsPixels.Width));
            int monitorHeightPx = Math.Max(0, (int)Math.Round(monitorBoundsPixels.Height));
            if (monitorWidthPx <= 0 || monitorHeightPx <= 0)
            {
                return;
            }

            int overlayMarginPxX = Math.Max(1, (int)Math.Round(AppConstants.Overlay.MarginDip * targetScaleX));
            int overlayMarginPxY = Math.Max(1, (int)Math.Round(AppConstants.Overlay.MarginDip * targetScaleY));
            int overlayStackGapPx = Math.Max(1, (int)Math.Round(AppConstants.Overlay.StackGapDip * targetScaleY));
            overlayMarginPxX = Math.Min(overlayMarginPxX, Math.Max(0, (workWidthPx - 1) / 2));
            overlayMarginPxY = Math.Min(overlayMarginPxY, Math.Max(0, (workHeightPx - 1) / 2));

            int availableWidthPx = Math.Max(1, workWidthPx - (overlayMarginPxX * 2));
            int availableHeightPx = Math.Max(1, workHeightPx - (overlayMarginPxY * 2));
            int targetWidthPx = ApplyLayoutConstraints(availableWidthPx, availableHeightPx, targetScaleX, targetScaleY);
            UpdateLayout();

            double measuredHeightDip = ActualHeight > 0 ? ActualHeight : Math.Max(MinHeight, 1d);
            int measuredHeightPx = Math.Max(1, (int)Math.Ceiling(measuredHeightDip * targetScaleY));
            int targetHeightPx = Math.Min(Math.Max(1, measuredHeightPx), availableHeightPx);

            OverlayPixelPlacement placement = CalculateOverlayPlacement(
                workAreaPixels,
                targetWidthPx,
                targetHeightPx,
                overlayMarginPxX,
                overlayMarginPxY,
                overlayStackGapPx,
                _position,
                _stackIndex,
                _stackOffsetPixels);
            targetWidthPx = placement.Width;
            targetHeightPx = placement.Height;
            int finalLeftPx = placement.Left;
            int finalTopPx = placement.Top;
            _stackAdvancePixels = checked(placement.Height + overlayStackGapPx);

            bool changingMonitor = MonitorFromWindow(overlayWindowHandle, MonitorDefaultToNearest) != monitor;
            uint posFlags = reassertTopMost
                ? SwpNoActivate | SwpNoOwnerZOrder
                : SwpNoZOrder | SwpNoActivate | SwpNoOwnerZOrder;
            if (!SetWindowPos(
                overlayWindowHandle,
                reassertTopMost ? HwndTopMost : nint.Zero,
                finalLeftPx,
                finalTopPx,
                targetWidthPx,
                targetHeightPx,
                posFlags))
            {
                TryLogPositioningFailure("set-window-pos", new Win32Exception(Marshal.GetLastPInvokeError()));
            }
            else if (changingMonitor)
            {
                QueueReposition();
            }

            if (_logger.IsEnabled(LogLevel.Trace))
            {
                _logger.Trace(
                    "OverlayWindow",
                    $"{AppConstants.Audio.LogEvents.Overlay.Position} | source={source} anchor={_position} monitor=0x{monitor.ToInt64():X} dpiScale={targetScaleX:F2},{targetScaleY:F2} monitorPx={monitorLeftPx:F0},{monitorTopPx:F0},{monitorWidthPx},{monitorHeightPx} workPx={workLeftPx:F0},{workTopPx:F0},{workWidthPx},{workHeightPx} windowPx={targetWidthPx}x{targetHeightPx} finalPx={finalLeftPx},{finalTopPx}",
                    nameof(PositionWindow));
            }
        }

        internal int ApplyLayoutConstraints(int availableWidthPx, int availableHeightPx, double scaleX, double scaleY)
        {
            MaxWidth = availableWidthPx / scaleX;
            MaxHeight = availableHeightPx / scaleY;
            MinHeight = Math.Min(_baseMinHeightDip, MaxHeight);
            double widthDip = Math.Min(AppConstants.Overlay.TargetWidthDip, MaxWidth);
            Width = widthDip;
            return Math.Max(1, (int)Math.Round(widthDip * scaleX));
        }

        internal static OverlayPixelPlacement CalculateOverlayPlacement(
            Rect workAreaPixels,
            int desiredWidthPx,
            int desiredHeightPx,
            int marginPxX,
            int marginPxY,
            int stackGapPx,
            OverlayPosition position,
            int stackIndex,
            int? stackOffsetPx = null)
        {
            int workWidthPx = Math.Max(1, (int)Math.Round(workAreaPixels.Width));
            int workHeightPx = Math.Max(1, (int)Math.Round(workAreaPixels.Height));
            int effectiveMarginPxX = Math.Min(Math.Max(0, marginPxX), Math.Max(0, (workWidthPx - 1) / 2));
            int effectiveMarginPxY = Math.Min(Math.Max(0, marginPxY), Math.Max(0, (workHeightPx - 1) / 2));
            int availableWidthPx = Math.Max(1, workWidthPx - (effectiveMarginPxX * 2));
            int availableHeightPx = Math.Max(1, workHeightPx - (effectiveMarginPxY * 2));
            int widthPx = Math.Min(Math.Max(1, desiredWidthPx), availableWidthPx);
            int heightPx = Math.Min(Math.Max(1, desiredHeightPx), availableHeightPx);
            double workLeftPx = workAreaPixels.Left;
            double workTopPx = workAreaPixels.Top;
            double workRightPx = workAreaPixels.Right;
            double workBottomPx = workAreaPixels.Bottom;

            double leftPx = position switch
            {
                OverlayPosition.TopLeft or OverlayPosition.BottomLeft => workLeftPx + effectiveMarginPxX,
                OverlayPosition.TopCenter or OverlayPosition.BottomCenter or OverlayPosition.Center =>
                    workLeftPx + ((workWidthPx - widthPx) / 2.0),
                _ => workRightPx - widthPx - effectiveMarginPxX,
            };
            double topPx = position switch
            {
                OverlayPosition.TopLeft or OverlayPosition.TopCenter or OverlayPosition.TopRight => workTopPx + effectiveMarginPxY,
                OverlayPosition.Center => workTopPx + ((workHeightPx - heightPx) / 2.0),
                _ => workBottomPx - heightPx - effectiveMarginPxY,
            };

            double effectiveStackOffsetPx = stackOffsetPx.HasValue
                ? Math.Max(0, stackOffsetPx.Value)
                : Math.Max(0, stackIndex) * (heightPx + Math.Max(0, stackGapPx));
            bool anchorFromBottom = position is OverlayPosition.BottomLeft or OverlayPosition.BottomCenter or OverlayPosition.BottomRight;
            topPx = anchorFromBottom ? topPx - effectiveStackOffsetPx : topPx + effectiveStackOffsetPx;

            double minLeftPx = workLeftPx + effectiveMarginPxX;
            double maxLeftPx = workRightPx - widthPx - effectiveMarginPxX;
            double minTopPx = workTopPx + effectiveMarginPxY;
            double maxTopPx = workBottomPx - heightPx - effectiveMarginPxY;
            return new OverlayPixelPlacement(
                (int)Math.Round(ClampToRange(leftPx, minLeftPx, maxLeftPx)),
                (int)Math.Round(ClampToRange(topPx, minTopPx, maxTopPx)),
                widthPx,
                heightPx);
        }

        private static bool TryGetMonitorScale(nint monitor, nint overlayWindowHandle, out double scaleX, out double scaleY)
        {
            scaleX = 1.0;
            scaleY = 1.0;

            if (overlayWindowHandle != nint.Zero
                && MonitorFromWindow(overlayWindowHandle, MonitorDefaultToNearest) == monitor)
            {
                uint currentDpi = GetDpiForWindow(overlayWindowHandle);
                if (currentDpi > 0)
                {
                    scaleX = currentDpi / (double)UserDefaultScreenDpi;
                    scaleY = scaleX;
                    return true;
                }
            }

            if (GetDpiForMonitor(monitor, MdtEffectiveDpi, out uint dpiX, out uint dpiY) == 0 && dpiX > 0 && dpiY > 0)
            {
                scaleX = dpiX / (double)UserDefaultScreenDpi;
                scaleY = dpiY / (double)UserDefaultScreenDpi;
                return true;
            }

            if (overlayWindowHandle != nint.Zero)
            {
                uint windowDpi = GetDpiForWindow(overlayWindowHandle);
                if (windowDpi > 0)
                {
                    scaleX = windowDpi / (double)UserDefaultScreenDpi;
                    scaleY = windowDpi / (double)UserDefaultScreenDpi;
                    return true;
                }
            }

            return false;
        }

        private static double ClampToRange(double value, double min, double max)
        {
            if (max < min)
            {
                return min;
            }

            return Math.Min(Math.Max(value, min), max);
        }

        internal static (nint Monitor, string Source) ResolveTargetMonitor(
            OverlayMonitorMode mode,
            Func<nint> getCursorMonitor,
            Func<nint> getForegroundMonitor,
            Func<nint> getPrimaryMonitor,
            Func<nint> getOverlayWindowMonitor)
        {
            nint monitor;
            switch (mode)
            {
                case OverlayMonitorMode.Primary:
                    if ((monitor = getPrimaryMonitor()) != nint.Zero) return (monitor, "primary");
                    if ((monitor = getOverlayWindowMonitor()) != nint.Zero) return (monitor, "overlay-window");
                    if ((monitor = getCursorMonitor()) != nint.Zero) return (monitor, "cursor");
                    return (nint.Zero, "none");

                case OverlayMonitorMode.ActiveWindow:
                    if ((monitor = getForegroundMonitor()) != nint.Zero) return (monitor, "foreground-window");
                    if ((monitor = getCursorMonitor()) != nint.Zero) return (monitor, "cursor");
                    if ((monitor = getOverlayWindowMonitor()) != nint.Zero) return (monitor, "overlay-window");
                    if ((monitor = getPrimaryMonitor()) != nint.Zero) return (monitor, "primary-fallback");
                    return (nint.Zero, "none");

                default:
                    if ((monitor = getCursorMonitor()) != nint.Zero) return (monitor, "cursor");
                    if ((monitor = getForegroundMonitor()) != nint.Zero) return (monitor, "foreground-window");
                    if ((monitor = getOverlayWindowMonitor()) != nint.Zero) return (monitor, "overlay-window");
                    if ((monitor = getPrimaryMonitor()) != nint.Zero) return (monitor, "origin-fallback");
                    return (nint.Zero, "none");
            }
        }

        private bool TryGetTargetMonitor(out nint monitor, out string source)
        {
            nint overlayWindowHandle = _overlayWindowHandle;
            (monitor, source) = ResolveTargetMonitor(
                _monitorMode,
                getCursorMonitor: () => GetCursorPos(out POINT cursorPoint)
                    ? MonitorFromPoint(cursorPoint, MonitorDefaultToNearest)
                    : nint.Zero,
                getForegroundMonitor: () =>
                {
                    nint foregroundWindow = GetForegroundWindow();
                    return foregroundWindow != nint.Zero && foregroundWindow != overlayWindowHandle
                        ? MonitorFromWindow(foregroundWindow, MonitorDefaultToNearest)
                        : nint.Zero;
                },
                getPrimaryMonitor: () => MonitorFromPoint(new POINT { x = 0, y = 0 }, MonitorDefaultToPrimary),
                getOverlayWindowMonitor: () => overlayWindowHandle != nint.Zero
                    ? MonitorFromWindow(overlayWindowHandle, MonitorDefaultToNearest)
                    : nint.Zero);
            return monitor != nint.Zero;
        }

        private static bool TryGetMonitorRectsPixels(nint monitor, out Rect workArea, out Rect monitorBounds)
        {
            workArea = Rect.Empty;
            monitorBounds = Rect.Empty;

            if (monitor == nint.Zero)
            {
                return false;
            }

            MONITORINFO info = new()
            {
                cbSize = (uint)Marshal.SizeOf<MONITORINFO>()
            };

            if (!GetMonitorInfo(monitor, ref info))
            {
                return false;
            }

            double workWidth = info.rcWork.right - info.rcWork.left;
            double workHeight = info.rcWork.bottom - info.rcWork.top;
            if (workWidth <= 0 || workHeight <= 0)
            {
                return false;
            }

            double monitorWidth = info.rcMonitor.right - info.rcMonitor.left;
            double monitorHeight = info.rcMonitor.bottom - info.rcMonitor.top;
            if (monitorWidth <= 0 || monitorHeight <= 0)
            {
                return false;
            }

            workArea = new Rect(info.rcWork.left, info.rcWork.top, workWidth, workHeight);
            monitorBounds = new Rect(info.rcMonitor.left, info.rcMonitor.top, monitorWidth, monitorHeight);
            return true;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct POINT
        {
            public int x;
            public int y;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct RECT
        {
            public int left;
            public int top;
            public int right;
            public int bottom;
        }

        [StructLayout(LayoutKind.Sequential)]
        private struct MONITORINFO
        {
            public uint cbSize;
            public RECT rcMonitor;
            public RECT rcWork;
            public uint dwFlags;
        }

        public void ShowOverlay()
        {
            _closeTimer?.Stop();
            StopFadeOut();
            RefreshTargetMonitor();

            bool wasHidden = !IsVisible || Visibility != Visibility.Visible;

            if (wasHidden)
            {
                Opacity = 0.0;
            }

            if (!IsVisible)
            {
                Show();
            }
            else if (Visibility != Visibility.Visible)
            {
                Visibility = Visibility.Visible;
            }

            PositionWindow(reassertTopMost: true);

            if (wasHidden && !_isFadeInRunning)
            {
                BeginFadeIn();
            }
            else if (!wasHidden)
            {
                Opacity = 1.0;
            }

            _closeTimer?.Start();
            _ = LoadPendingForegroundAppIconAsync();
        }

        public void Cleanup()
        {
            bool onDispatcher = Dispatcher.CheckAccess();
            if (onDispatcher) ResetOverlayImages();
            _foregroundAppIcons?.Dispose();
            _emojiImageSourceFactory.Dispose();
            SourceInitialized -= OnSourceInitialized;
            SystemEvents.DisplaySettingsChanged -= OnDisplaySettingsChanged;
            _hwndSource?.RemoveHook(WndProc);
            _hwndSource = null;

            if (_closeTimer != null)
            {
                _closeTimer.Stop();
                _closeTimer.Tick -= OnCloseTimerTick;
            }

            if (onDispatcher)
            {
                StopFadeOut();
            }
        }

        protected override void OnClosed(EventArgs e)
        {
            Cleanup();
            base.OnClosed(e);
        }
    }
}
