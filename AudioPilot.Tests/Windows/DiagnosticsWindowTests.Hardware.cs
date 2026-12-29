using System.Windows;
using System.Windows.Automation;
using System.Windows.Controls;
using System.Windows.Input;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AudioPilot.Behaviors;
using AudioPilot.Localization;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using Microsoft.Xaml.Behaviors;

namespace AudioPilot.Tests;

public sealed partial class DiagnosticsWindowTests
{
    [Theory]
    [InlineData(AppTheme.Dark)]
    [InlineData(AppTheme.Light)]
    public Task HardwareDialogsShowFilteredPortsAndStageOnlyValidAddresses(AppTheme theme) =>
        SharedStaDispatcherHost.RunAsync(() =>
        {
            var app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var previous = app.Resources;
            var previousMain = app.MainWindow;
            try
            {
                app.Resources = CreateResources(theme);
                foreach (LanguageOption option in LocalizationService.Languages)
                {
                    string locale = option.Code;
                    if (locale == "System") continue;
                    var language = new LocalizationService(locale);
                    var capture = new HotkeyCaptureSession(_ => false);
                    HardwareStatus status = new(
                        new(true, false, false, 5, true, false, false, [], GamepadPollingActive: true,
                            GamepadBindingCount: 2, GamepadConnectedSlotCount: 1, MidiState: MidiInputState.Running,
                            MidiBindingCount: 2, MidiOpenPortCount: 1, MidiVolumeMappingCount: 1,
                            GamepadConnectedControllers: ["XInput #1"]),
                        new() { Indicators = [new("Studio", 1, 49, MidiIndicatorState.Deafen)], ExcludedPorts = ["Keys"] }, false);
                    bool? history = null;
                    var overview = new DiagnosticsWindow(() => new(new RuntimeHealthSnapshot(DateTimeOffset.UtcNow, "gui", "inactive",
                        null, status.Hotkeys, new RoutineWorkSnapshot(true, false, 0, 0, []), 0,
                        new AudioHealthSnapshot("Available", "Available", false, false, false),
                        Settings: new(true, false, false, DateTimeOffset.UtcNow, true, null, false),
                        Logging: new("Info", true, 0, null, null, null)), "",
                        Operations: [DiagnosticsOperation.FromEntry(new("sample", DateTimeOffset.UtcNow, ExecutionHistoryKind.Switch,
                            "picker", "switch-output-device", false, false))]),
                        _ => Task.FromResult(new DiagnosticBundleSaveResult(true)), TestContext.Current.CancellationToken, localization: language)
                    {
                        ReviewAudioState = (changes, _) => history = changes,
                        ReadHardware = () => status,
                    };
                    try
                    {
                        Render(overview, "overview", locale);
                        var links = WpfVisualTree.Descendants(overview.HealthRows).OfType<Button>().ToList();
                        Assert.NotEmpty(links);
                        Assert.Equal(overview.HealthRows.Items.Count, links.Count);
                        Assert.All(links, link =>
                        {
                            var row = Assert.IsType<DiagnosticsWindow.HealthRow>(link.DataContext);
                            string action = language.FormatKey("Diag_ShowDetails", row.Key);
                            Assert.Equal(action, AutomationProperties.GetName(link));
                            Assert.Equal(row.Value, AutomationProperties.GetHelpText(link));
                            Assert.Equal(action, Assert.Single(Interaction.GetBehaviors(link).OfType<HoverInfoPopupBehavior>()).Text);
                        });
                        overview.ExplainAudio.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.False(history);
                        overview.RecentChanges.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.True(history);
                    }
                    finally { overview.Close(); }
                    var details = new ControllerDetailsWindow(language, () => status, capture);
                    try
                    {
                        var running = status;
                        status = running with { Hotkeys = running.Hotkeys with { MidiState = MidiInputState.Failed, MidiOpenPortCount = null } };
                        NavigationCommands.Refresh.Execute(null, details);
                        Assert.Equal(language["Diag_MidiHostFailed"], details.Midi.Text);
                        Assert.Contains("F5", details.Midi.Text, StringComparison.Ordinal);
                        Render(details, "midi-unavailable", locale);
                        status = running with { Hotkeys = running.Hotkeys with { MidiState = MidiInputState.Starting, MidiOpenPortCount = null } };
                        NavigationCommands.Refresh.Execute(null, details);
                        Assert.Equal(language["Diag_MidiHostStarting"], details.Midi.Text);
                        status = running with { Hotkeys = running.Hotkeys with { MidiState = MidiInputState.Failed, MidiOpenPortCount = null } };
                        details.RetryMidiInput = () => { status = running; return Task.CompletedTask; };
                        details.Midi.Text = "";
                        NavigationCommands.Refresh.Execute(null, details);
                        Assert.Equal(language.FormatKey("Diag_MidiHostActive", 3, 1), details.Midi.Text);
                        Assert.Empty(details.Ports.Text);
                        Assert.Equal(Visibility.Collapsed, details.Ports.Visibility);
                        Assert.Equal(Visibility.Collapsed, details.Input.Visibility);
                        details.ShowPorts(new(["Studio", "Keys"]), new(["Studio"]));
                        Assert.Equal(Visibility.Visible, details.Ports.Visibility);
                        Assert.Contains(language["Ui_MidiPortFilteredTag"], details.Ports.Text, StringComparison.Ordinal);
                        Render(details, "hardware", locale);
                        details.Test.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.True(capture.IsActive);
                        Assert.Equal(Visibility.Visible, details.Input.Visibility);
                        details.Test.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.Equal(Visibility.Collapsed, details.Input.Visibility);
                        details.Test.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.True(capture.IsActive);
                    }
                    finally { details.Close(); }
                    Assert.False(capture.IsActive);

                    var editor = new MidiIndicatorWindow(language, status.Policy.Indicators!, [],
                    [
                        new AudioRoutine
                        {
                            Id = "studio", Name = "Studio",
                            Triggers = [new() { Kind = RoutineTriggerKind.Application,
                                ApplicationMode = ApplicationTriggerMode.PlaybackActive, AppPath = @"C:\Apps\Voice.exe" }],
                        },
                    ]);
                    try
                    {
                        editor.SourceChoice.SelectedIndex = 2;
                        Assert.False(editor.IsActive);
                        editor.ShowDetectedPorts(new(["Studio", "Duplicate", "duplicate"]), Keyboard.FocusedElement);
                        Assert.False(editor.Detected.IsDropDownOpen);
                        Assert.Equal(Visibility.Visible, editor.Detected.Visibility);
                        Assert.Equal(language["Hardware_DetectedPorts"], AutomationProperties.GetName(editor.Detected));
                        Assert.Single(editor.Detected.Items.Cast<string>());
                        editor.Detected.SelectedIndex = 0;
                        Assert.Equal("Studio", editor.Port.Text);
                        editor.Port.Text = "Other";
                        Assert.Equal(-1, editor.Detected.SelectedIndex);
                        editor.Detected.SelectedIndex = 0;
                        Assert.Equal("Studio", editor.Port.Text);
                        editor.Note.Text = "49";
                        editor.Accept.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.Equal(language["Hardware_Pending"], editor.Error.Text);
                        Assert.Same(editor.Content, editor.Error.Parent);
                        Assert.Equal(Visibility.Visible, editor.Error.Visibility);
                        editor.Add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.Single(editor.Indicators);
                        Assert.Equal(language["Hardware_Unique"], editor.Error.Text);
                        editor.Note.Text = locale switch
                        {
                            "ja" or "zh-Hans" or "zh-Hant" => "５０",
                            "ar" => "٥٠",
                            "th" => "๕๐",
                            "hi" => "५०",
                            _ => "50"
                        };
                        editor.Add.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.Equal(2, editor.Indicators.Count);
                        Assert.Equal("studio", editor.Indicators[1].RoutineId);
                        Assert.Single(status.Policy.Indicators!);
                        Render(editor, "indicators", locale);
                        Assert.Equal(Visibility.Collapsed, editor.Error.Visibility);
                        var buttons = WpfVisualTree.Descendants(editor.Rows).OfType<Button>().ToArray();
                        Assert.Equal(2, buttons.Length);
                        for (int index = 0; index < buttons.Length; index++)
                        {
                            var address = language.FormatKey("Hardware_Address", "Studio", 1, 49 + index);
                            Assert.Equal(language.FormatKey("Hardware_RemoveNamed", address), AutomationProperties.GetName(buttons[index]));
                        }
                    }
                    finally { editor.Close(); }
                }
            }
            finally { app.Resources = previous; app.MainWindow = previousMain; }
            return Task.CompletedTask;

            void Render(Window window, string prefix, string locale)
            {
                var content = (FrameworkElement)window.Content;
                int width = (int)window.Width - 16, height = (int)window.Height - 39;
                double narrow = window.MinWidth - 16;
                double shortHeight = window.MinHeight - 39;
                content.Measure(new Size(narrow, shortHeight));
                content.Arrange(new Rect(0, 0, narrow, shortHeight));
                content.UpdateLayout();
                window.Dispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
                var compact = window is DiagnosticsWindow diagnostics ? diagnostics.HealthScrollViewer :
                    Assert.IsType<ScrollViewer>(((Grid)content).Children[0]);
                Assert.Equal(0, compact.ScrollableWidth);
                Assert.True(compact.ViewportHeight > 0);
                WpfVisualAssertions.NoBindingErrors(content);
                content.Measure(new Size(width, height));
                content.Arrange(new Rect(0, 0, width, height));
                content.UpdateLayout();
                window.Dispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
                Assert.InRange(content.DesiredSize.Width, 1, width);
                if (window is DiagnosticsWindow overview)
                {
                    foreach (var button in new[] { overview.ExplainAudio, overview.RecentChanges })
                    {
                        Assert.True(button.ActualWidth > 0);
                        Rect bounds = button.TransformToAncestor(compact).TransformBounds(new Rect(button.RenderSize));
                        Assert.InRange(bounds.Right, 1, compact.ViewportWidth + 1);
                        Assert.InRange(bounds.Bottom, 1, compact.ViewportHeight + 1);
                    }
                }
                else Assert.Equal(0, compact.ScrollableHeight);
                Assert.Equal(0, compact.ScrollableWidth);
                if (Environment.GetEnvironmentVariable("AUDIOPILOT_FEATURE_SHOTS") is not { Length: > 0 } directory) return;
                Directory.CreateDirectory(directory);
                int scale = window is DiagnosticsWindow ? 2 : 1;
                var bitmap = new RenderTargetBitmap(width * scale, height * scale, 96 * scale, 96 * scale, PixelFormats.Pbgra32);
                var background = new DrawingVisual();
                using (var drawing = background.RenderOpen())
                    drawing.DrawRectangle((Brush)content.FindResource("WindowBackgroundBrush"), null, new Rect(0, 0, width, height));
                bitmap.Render(background);
                bitmap.Render(content);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var file = File.Create(Path.Combine(directory, $"{prefix}-{theme}-{locale}.png"));
                encoder.Save(file);
            }
        });
}
