using System.Runtime.InteropServices;
using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Data;
using System.Windows.Media;
using System.Windows.Shapes;
using AudioPilot.Controls;
using AudioPilot.Localization;

namespace AudioPilot.Services.UI
{
    internal static partial class AppTrayMenuBuilder
    {
        private const uint MonitorDefaultToNearest = 2;
        private const double DefaultTrayMenuMaxHeight = 560d;
        private const double MinimumUsableTrayMenuHeight = 48d;
        private const double TrayMenuWorkAreaMargin = 24d;
        private const uint DefaultDpi = 96;

        [LibraryImport("user32.dll")]
        private static partial nint MonitorFromPoint(TrayMenuPoint point, uint flags);

        [LibraryImport("user32.dll", EntryPoint = "GetMonitorInfoW", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool GetMonitorInfo(nint monitor, ref TrayMenuMonitorInfo monitorInfo);

        [LibraryImport("user32.dll", SetLastError = true)]
        [return: MarshalAs(UnmanagedType.Bool)]
        private static partial bool GetCursorPos(out TrayMenuPoint point);

        [LibraryImport("shcore.dll")]
        private static partial int GetDpiForMonitor(nint monitor, MonitorDpiType dpiType, out uint dpiX, out uint dpiY);

        internal readonly record struct TrayRoutine(string Id, string Name, string Hotkey);

        // Entry equality includes the child list identity. Share only the immutable
        // command descriptions so unchanged submenus keep their existing WPF items.
        private static readonly IReadOnlyList<TrayMenuEntry> WindowsAudioCommands =
        [
            new(TrayMenuEntryKind.WindowsSoundSettings, "Sound settings"),
            new(TrayMenuEntryKind.WindowsVolumeMixer, "Volume mixer"),
            new(TrayMenuEntryKind.MicrophonePrivacy, "Microphone permissions"),
            new(TrayMenuEntryKind.WindowsBluetoothSettings, "Open Bluetooth settings"),
        ];

        private static readonly IReadOnlyList<TrayMenuEntry> PauseCommands =
        [
            new(TrayMenuEntryKind.PauseAutomatic15, "Pause for 15 minutes"),
            new(TrayMenuEntryKind.PauseAutomatic30, "Pause for 30 minutes"),
            new(TrayMenuEntryKind.PauseAutomatic60, "Pause for 1 hour"),
            new(TrayMenuEntryKind.PauseAutomaticCustom, "Custom duration…"),
            new(TrayMenuEntryKind.PauseAutomatic, "Pause until resumed"),
        ];

        private static readonly IReadOnlyList<TrayMenuEntry> ResumeCommands =
        [
            new(TrayMenuEntryKind.ResumeAutomatic, "Resume automatic routines"),
            new(TrayMenuEntryKind.PauseAutomaticCustom, "Change pause duration…"),
        ];

        private static readonly IReadOnlyList<TrayMenuEntry> TimedResumeCommands =
        [
            .. ResumeCommands,
            new(TrayMenuEntryKind.PauseAutomatic, "Pause until resumed"),
        ];

        internal static IReadOnlyList<TrayMenuEntry> BuildTrayMenuEntries(
            bool isWindowVisible,
            string? toggleAppVisibilityHotkey,
            bool hasOutputCycle,
            string? outputDeviceName,
            string? outputSwitchHotkey,
            bool hasInputCycle,
            string? inputDeviceName,
            string? inputSwitchHotkey,
            IReadOnlyList<TrayRoutine>? routines,
            bool automaticPaused = false,
            bool hasAutomaticRoutines = false,
            string? quickMixerHotkey = null,
            string? quickDevicePickerHotkey = null,
            DateTimeOffset? automaticResumeUtc = null,
            string? nowPlayingHotkey = null)
        {
            List<TrayMenuEntry> entries =
            [
                new(
                    isWindowVisible ? TrayMenuEntryKind.HideWindow : TrayMenuEntryKind.ShowWindow,
                    isWindowVisible ? "Hide AudioPilot" : "Show AudioPilot",
                    GestureText: FormatTrayMenuGesture(toggleAppVisibilityHotkey)),
                new(
                    TrayMenuEntryKind.QuickMixer,
                    "Quick Mixer",
                    GestureText: FormatTrayMenuGesture(quickMixerHotkey)),
                new(
                    TrayMenuEntryKind.QuickDevicePicker,
                    "Device picker",
                    GestureText: FormatTrayMenuGesture(quickDevicePickerHotkey)),
                new(TrayMenuEntryKind.NowPlaying, "Now playing", GestureText: FormatTrayMenuGesture(nowPlayingHotkey)),
            ];

            if (hasOutputCycle || hasInputCycle)
            {
                entries.Add(TrayMenuEntry.Separator);
                if (hasOutputCycle)
                {
                    entries.Add(new TrayMenuEntry(
                        TrayMenuEntryKind.SwitchOutput,
                        "Switch output",
                        outputDeviceName?.Trim(),
                        FormatTrayMenuGesture(outputSwitchHotkey),
                        LocalizedDetail: string.IsNullOrWhiteSpace(outputDeviceName) ? new("Tray_Unavailable") : null));
                }

                if (hasInputCycle)
                {
                    entries.Add(new TrayMenuEntry(
                        TrayMenuEntryKind.SwitchInput,
                        "Switch input",
                        inputDeviceName?.Trim(),
                        FormatTrayMenuGesture(inputSwitchHotkey),
                        LocalizedDetail: string.IsNullOrWhiteSpace(inputDeviceName) ? new("Tray_Unavailable") : null));
                }
            }

            if (routines is { Count: > 0 })
            {
                bool hasRoutineEntry = false;
                foreach (TrayRoutine routine in routines)
                {
                    if (string.IsNullOrWhiteSpace(routine.Id))
                    {
                        continue;
                    }

                    if (!hasRoutineEntry)
                    {
                        entries.Add(TrayMenuEntry.Separator);
                        hasRoutineEntry = true;
                    }

                    entries.Add(new TrayMenuEntry(
                        TrayMenuEntryKind.Routine,
                        routine.Name?.Trim() ?? string.Empty,
                        GestureText: FormatTrayMenuGesture(routine.Hotkey),
                        RoutineId: routine.Id));
                }
            }

            entries.Add(TrayMenuEntry.Separator);
            entries.Add(new TrayMenuEntry(TrayMenuEntryKind.WindowsAudioSettings, "Windows audio settings", Children: WindowsAudioCommands));
            LocalizedText? pauseUntilDetail = automaticPaused && automaticResumeUtc is { } resumeUtc
                ? new("Diag_PauseUntil", resumeUtc.ToLocalTime())
                : null;
            if (hasAutomaticRoutines)
            {
                var automationChildren = !automaticPaused ? PauseCommands
                    : automaticResumeUtc.HasValue ? TimedResumeCommands : ResumeCommands;
                entries.Add(new TrayMenuEntry(TrayMenuEntryKind.Automation, automaticPaused ? "Automatic routines (paused)" : "Automatic routines",
                    Children: automationChildren, LocalizedDetail: pauseUntilDetail));
            }
            else if (automaticPaused)
            {
                entries.Add(new TrayMenuEntry(TrayMenuEntryKind.ResumeAutomatic, "Resume automatic routines", LocalizedDetail: pauseUntilDetail));
            }
            if (Speech.SpeechAnalysis.HasPermission)
                entries.Add(new TrayMenuEntry(TrayMenuEntryKind.StopSpeech, "Stop all speech analysis",
                    LocalizedDetail: new(Speech.SpeechAnalysis.IsAnalyzing ? "Routine_SpeechActive" : "Routine_SpeechAllowed")));
            entries.Add(new TrayMenuEntry(TrayMenuEntryKind.Settings, "Settings"));
            entries.Add(new TrayMenuEntry(TrayMenuEntryKind.ResetWindowLayout, "Reset window layout"));
            entries.Add(new TrayMenuEntry(TrayMenuEntryKind.Exit, "Exit"));
            return entries;
        }

        internal static bool ShouldShowSwitchMenuItem(int cycleDeviceCount, bool hotkeysEnabled) =>
            hotkeysEnabled && cycleDeviceCount > 0;

        internal static double CalculateTrayMenuMaxHeight(int workAreaHeightPx, uint dpiY)
        {
            if (workAreaHeightPx <= 0 || dpiY == 0)
            {
                return DefaultTrayMenuMaxHeight;
            }

            double workAreaHeightDip = workAreaHeightPx * (double)DefaultDpi / dpiY;
            double availableHeight = Math.Max(MinimumUsableTrayMenuHeight, workAreaHeightDip - TrayMenuWorkAreaMargin);
            return Math.Min(DefaultTrayMenuMaxHeight, availableHeight);
        }

        internal static double ResolveTrayMenuMaxHeightForRuntime(Point? anchor = null)
        {
            TrayMenuPoint cursorPoint;
            if (anchor is Point point)
            {
                cursorPoint = new TrayMenuPoint { X = (int)point.X, Y = (int)point.Y };
            }
            else if (!GetCursorPos(out cursorPoint))
            {
                return DefaultTrayMenuMaxHeight;
            }

            nint monitor = MonitorFromPoint(cursorPoint, MonitorDefaultToNearest);
            if (monitor == nint.Zero)
            {
                return DefaultTrayMenuMaxHeight;
            }

            TrayMenuMonitorInfo monitorInfo = new() { Size = (uint)Marshal.SizeOf<TrayMenuMonitorInfo>() };
            if (!GetMonitorInfo(monitor, ref monitorInfo))
            {
                return DefaultTrayMenuMaxHeight;
            }

            uint dpiY = DefaultDpi;
            if (GetDpiForMonitor(monitor, MonitorDpiType.Effective, out _, out uint resolvedDpiY) == 0 && resolvedDpiY > 0)
            {
                dpiY = resolvedDpiY;
            }

            return CalculateTrayMenuMaxHeight(monitorInfo.WorkArea.Bottom - monitorInfo.WorkArea.Top, dpiY);
        }

        internal static void UpdateMenuItems(ContextMenu menu, IReadOnlyList<TrayMenuEntry> entries, Action<MenuItem, TrayMenuEntry> attachAction)
        {
            // Reuse only identical actions at the same position. A changed routine ID needs a new click handler.
            while (menu.Items.Count > entries.Count) menu.Items.RemoveAt(menu.Items.Count - 1);
            for (int i = 0; i < entries.Count; i++)
            {
                TrayMenuEntry entry = entries[i];
                if (i < menu.Items.Count && menu.Items[i] is FrameworkElement { Tag: TrayMenuEntry previous } && previous == entry)
                    continue;

                FrameworkElement element;
                if (entry.Kind == TrayMenuEntryKind.Separator)
                {
                    Separator separator = new();
                    separator.SetResourceReference(FrameworkElement.StyleProperty, "AppTrayMenuSeparatorStyle");
                    element = separator;
                }
                else
                {
                    MenuItem item = CreateTrayMenuItem(entry);
                    if (entry.Children is { } children)
                    {
                        foreach (TrayMenuEntry child in children)
                        {
                            MenuItem childItem = CreateTrayMenuItem(child);
                            attachAction(childItem, child);
                            item.Items.Add(childItem);
                        }
                    }
                    else attachAction(item, entry);
                    element = item;
                }
                element.Tag = entry;
                if (i == menu.Items.Count) menu.Items.Add(element);
                else menu.Items[i] = element;
            }
        }

        internal static MenuItem CreateTrayMenuItem(TrayMenuEntry entry)
        {
            MenuItem menuItem = new()
            {
                Header = CreateTrayMenuHeader(entry),
                Icon = CreateTrayMenuGlyph(GetGlyphGeometry(entry.Kind)),
                InputGestureText = entry.GestureText ?? string.Empty,
            };
            menuItem.SetResourceReference(FrameworkElement.StyleProperty, "AppTrayMenuItemStyle");
            if (GetLabel(entry) is { } label)
                LocalizationContext.SetText(menuItem, AutomationProperties.NameProperty, label);
            else
                AutomationProperties.SetName(menuItem, entry.Label);
            if (entry.Kind is TrayMenuEntryKind.SwitchInput or TrayMenuEntryKind.SwitchOutput)
            {
                LocalizationContext.SetText(menuItem, AutomationProperties.HelpTextProperty,
                    new("Tray_CurrentDevice", (object?)entry.LocalizedDetail ?? entry.Detail));
            }
            else if (entry.LocalizedDetail is { } localizedDetail)
            {
                LocalizationContext.SetPresentation(menuItem, AutomationProperties.HelpTextProperty,
                    text => text.Speech.Format(localizedDetail));
            }

            return menuItem;
        }

        private static StackPanel CreateTrayMenuHeader(TrayMenuEntry entry)
        {
            StackPanel panel = new()
            {
                HorizontalAlignment = HorizontalAlignment.Stretch,
                Orientation = Orientation.Vertical,
            };
            TextBlock primaryText = new() { TextTrimming = TextTrimming.CharacterEllipsis };
            if (GetLabel(entry) is { } label)
                LocalizationContext.SetText(primaryText, TextBlock.TextProperty, label);
            else
                primaryText.Text = entry.Label;
            primaryText.SetBinding(TextBlock.ForegroundProperty, CreateMenuItemForegroundBinding());
            panel.Children.Add(primaryText);
            if (entry.LocalizedDetail != null || !string.IsNullOrWhiteSpace(entry.Detail))
            {
                TextBlock secondaryText = new()
                {
                    FontSize = 11d,
                    Opacity = 0.72d,
                    TextTrimming = TextTrimming.CharacterEllipsis,
                };
                if (entry.LocalizedDetail is { } localizedDetail)
                    LocalizationContext.SetText(secondaryText, TextBlock.TextProperty, localizedDetail);
                else
                    secondaryText.Text = entry.Detail;
                secondaryText.SetBinding(TextBlock.ForegroundProperty, CreateMenuItemForegroundBinding());
                panel.Children.Add(secondaryText);
            }

            return panel;
        }

        private static LocalizedText? GetLabel(TrayMenuEntry entry) => entry.Kind switch
        {
            TrayMenuEntryKind.HideWindow => new("Tray_HideAudioPilot"),
            TrayMenuEntryKind.ShowWindow => new("Tray_ShowAudioPilot"),
            TrayMenuEntryKind.NowPlaying => new("Ui_NowPlaying"),
            TrayMenuEntryKind.QuickMixer => new("QuickMixer_Title"),
            TrayMenuEntryKind.QuickDevicePicker => new("Picker_Title"),
            TrayMenuEntryKind.SwitchOutput => new("Tray_SwitchOutput"),
            TrayMenuEntryKind.SwitchInput => new("Tray_SwitchInput"),
            TrayMenuEntryKind.WindowsAudioSettings => new("Tray_WindowsAudioSettings"),
            TrayMenuEntryKind.WindowsSoundSettings => new("Tray_SoundSettings"),
            TrayMenuEntryKind.WindowsVolumeMixer => new("Tray_VolumeMixer"),
            TrayMenuEntryKind.StopSpeech => new("Routine_SpeechRevoke"),
            TrayMenuEntryKind.MicrophonePrivacy => new("Tray_MicrophonePermissions"),
            TrayMenuEntryKind.WindowsBluetoothSettings => new("Tray_OpenBluetoothSettings"),
            TrayMenuEntryKind.PauseAutomatic15 => new("Tray_PauseFor15Minutes"),
            TrayMenuEntryKind.PauseAutomatic30 => new("Tray_PauseFor30Minutes"),
            TrayMenuEntryKind.PauseAutomatic60 => new("Tray_PauseFor1Hour"),
            TrayMenuEntryKind.PauseAutomatic => new("Tray_PauseUntilResumed"),
            TrayMenuEntryKind.ResumeAutomatic => new("Tray_ResumeAutomaticRoutines"),
            TrayMenuEntryKind.Settings => new("Common_Settings"),
            TrayMenuEntryKind.ResetWindowLayout => new("Ui_ResetWindowLayout"),
            TrayMenuEntryKind.Exit => new("Tray_Exit"),
            TrayMenuEntryKind.Unavailable => new("Tray_AudioPilotMenuUnavailable"),
            TrayMenuEntryKind.Automation when entry.Label == "Automatic routines (paused)" => new("Tray_AutomaticRoutinesPaused"),
            TrayMenuEntryKind.Automation => new("Tray_AutomaticRoutines"),
            TrayMenuEntryKind.PauseAutomaticCustom when entry.Label == "Change pause duration…" => new("Tray_ChangePauseDuration"),
            TrayMenuEntryKind.PauseAutomaticCustom => new("Tray_CustomDuration"),
            TrayMenuEntryKind.Routine when entry.Label.Length == 0 => new("Tray_UnnamedRoutine"),
            _ => null,
        };

        private static Path CreateTrayMenuGlyph(Geometry geometry)
        {
            Path path = new()
            {
                Data = geometry,
                Fill = Brushes.Transparent,
                Height = 16d,
                IsHitTestVisible = false,
                SnapsToDevicePixels = true,
                Stretch = Stretch.Uniform,
                StrokeThickness = 1.35d,
                Width = 16d,
            };
            path.SetBinding(Shape.StrokeProperty, CreateMenuItemForegroundBinding());
            return path;
        }

        private static Binding CreateMenuItemForegroundBinding() => new(nameof(Control.Foreground))
        {
            RelativeSource = new RelativeSource(RelativeSourceMode.FindAncestor, typeof(MenuItem), 1),
        };

        private static Geometry GetGlyphGeometry(TrayMenuEntryKind kind) => kind switch
        {
            TrayMenuEntryKind.ShowWindow or TrayMenuEntryKind.HideWindow => AppMenuGlyphs.Window,
            TrayMenuEntryKind.NowPlaying => AppMenuGlyphs.Media,
            TrayMenuEntryKind.QuickMixer => AppMenuGlyphs.QuickMixer,
            TrayMenuEntryKind.QuickDevicePicker => AppMenuGlyphs.Headphones,
            TrayMenuEntryKind.SwitchOutput or TrayMenuEntryKind.WindowsSoundSettings => AppMenuGlyphs.Output,
            TrayMenuEntryKind.SwitchInput => AppMenuGlyphs.Input,
            TrayMenuEntryKind.WindowsAudioSettings => AppMenuGlyphs.WindowsAudio,
            TrayMenuEntryKind.WindowsVolumeMixer => AppMenuGlyphs.VolumeMixer,
            TrayMenuEntryKind.MicrophonePrivacy or TrayMenuEntryKind.StopSpeech => AppMenuGlyphs.MicrophonePrivacy,
            TrayMenuEntryKind.WindowsBluetoothSettings => AppMenuGlyphs.Bluetooth,
            TrayMenuEntryKind.Routine or TrayMenuEntryKind.ResumeAutomatic => AppMenuGlyphs.Routine,
            TrayMenuEntryKind.Automation => AppMenuGlyphs.Workflow,
            TrayMenuEntryKind.PauseAutomatic or TrayMenuEntryKind.PauseAutomatic15 or TrayMenuEntryKind.PauseAutomatic30 or TrayMenuEntryKind.PauseAutomatic60 or TrayMenuEntryKind.PauseAutomaticCustom => AppMenuGlyphs.Pause,
            TrayMenuEntryKind.Settings => AppMenuGlyphs.Settings,
            TrayMenuEntryKind.ResetWindowLayout => AppMenuGlyphs.RestoreWindow,
            TrayMenuEntryKind.Exit => AppMenuGlyphs.Exit,
            TrayMenuEntryKind.Unavailable => AppMenuGlyphs.Warning,
            _ => AppMenuGlyphs.Window,
        };

        private static string? FormatTrayMenuGesture(string? gesture)
        {
            string formatted = HotkeyDisplayFormatter.FormatCompact(gesture);
            return formatted.Length == 0 ? null : formatted;
        }

        internal static string? ResolveDefaultDeviceName(Func<string?> getDeviceName)
        {
            try
            {
                return getDeviceName();
            }
            catch
            {
                return null;
            }
        }

        internal enum TrayMenuEntryKind
        {
            Separator,
            ShowWindow,
            HideWindow,
            NowPlaying,
            QuickMixer,
            QuickDevicePicker,
            SwitchOutput,
            SwitchInput,
            WindowsAudioSettings,
            WindowsSoundSettings,
            WindowsVolumeMixer,
            MicrophonePrivacy,
            StopSpeech,
            WindowsBluetoothSettings,
            Routine,
            Automation,
            PauseAutomatic15,
            PauseAutomatic30,
            PauseAutomatic60,
            PauseAutomaticCustom,
            PauseAutomatic,
            ResumeAutomatic,
            Settings,
            ResetWindowLayout,
            Exit,
            Unavailable,
        }

        internal readonly record struct TrayMenuEntry(
            TrayMenuEntryKind Kind,
            string Label,
            string? Detail = null,
            string? GestureText = null,
            string? RoutineId = null,
            IReadOnlyList<TrayMenuEntry>? Children = null,
            LocalizedText? LocalizedDetail = null)
        {
            internal static TrayMenuEntry Separator => new(TrayMenuEntryKind.Separator, string.Empty);
        }

        private enum MonitorDpiType { Effective }

        [StructLayout(LayoutKind.Sequential)]
        private struct TrayMenuPoint { internal int X; internal int Y; }

        [StructLayout(LayoutKind.Sequential)]
        private struct TrayMenuRect { internal int Left; internal int Top; internal int Right; internal int Bottom; }

        [StructLayout(LayoutKind.Sequential)]
        private struct TrayMenuMonitorInfo
        {
            internal uint Size;
            internal TrayMenuRect Monitor;
            internal TrayMenuRect WorkArea;
            internal uint Flags;
        }
    }
}
