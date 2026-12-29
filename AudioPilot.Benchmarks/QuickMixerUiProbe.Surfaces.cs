using System.Collections.ObjectModel;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Markup;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using System.Xml.Linq;
using AudioPilot.Controls;
using AudioPilot.Helpers;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Services.Audio.Metering;
using AudioPilot.ViewModels;
using AudioPilot.Views;

namespace AudioPilot.Benchmarks;

internal static partial class QuickMixerUiProbe
{
    internal static int RunSurfaces(string output)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try
            {
                var app = CreateApplication();
                try { CaptureSurfaces(app, Path.GetFullPath(output)); }
                finally
                {
                    WindowThemeResolver.SetApplicationThemeProvider(null);
                    app.Shutdown();
                }
            }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start();
        thread.Join();
        if (failure != null) throw new InvalidOperationException("Surface probe failed.", failure);
        return 0;
    }

    private static void CaptureSurfaces(Application app, string output)
    {
        Directory.CreateDirectory(output);
        var cases = new List<object>();
        foreach (var theme in new[] { AppTheme.Dark, AppTheme.Light })
        {
            var template = LoadMixerTemplate(app, theme);
            foreach (var language in new[] { "en", "es" })
                foreach (var mode in new[] { AudioMixerMode.Output, AudioMixerMode.Input })
                    foreach (string surface in new[] { "MainMixer", "QuickMixer", "DeviceOrder", "QuickPicker", "DeviceOrderStandard", "QuickPickerStandard" })
                        foreach (int count in new[] { 8, 64, 256 })
                        {
                            if (surface.EndsWith("Standard", StringComparison.Ordinal) && count != 256) continue;
                            string name = $"{surface}-{mode}-{theme}-{language}-{count}";
                            Console.Write($"{name} ");
                            var result = MeasureSurface(surface, mode, count, language, template,
                                count == 8 ? Path.Combine(output, name + ".png") : null);
                            cases.Add(new { Surface = surface, Mode = mode.ToString(), Theme = theme.ToString(), Language = language, Count = count, Result = result });
                            Console.WriteLine($"{result.TopRows}/{result.BottomRows} rows, {result.Reorder.MedianMs:F2} ms reorder");
                            DrainAndCollect();
                        }
        }
        File.WriteAllText(Path.Combine(output, "surface-ui.json"), JsonSerializer.Serialize(new
        {
            CapturedUtc = DateTimeOffset.UtcNow,
            Runtime = Environment.Version.ToString(),
            OperatingSystem = Environment.OSVersion.VersionString,
            Notes = "Synthetic offscreen WPF, 460x500 DIP. Per UI operation, 2 warmups then median of 6, except FirstScroll (single) and JumpScroll. " +
                "Dispatcher drain and GC between cases are outside the measurements. " +
                "Rebound counts surviving containers rebound to different items on the first top-to-bottom jump. " +
                "AfterSweepRows adds seven intermediate jumps for 256 rows. Standard suffix disables recycling for comparison. " +
                "StepScroll moves 48 DIPs per step or one item with logical scrolling on lists of at least 64 entries. " +
                "JumpScroll visits all eight interior ninths once to warm up, then reports the median of three full sweeps (24 jumps). " +
                "DeviceChange removes and restores the third picker device.",
            Cases = cases,
        }, IpcBenchmarkSession.ReportJson));
    }

    // Keep the disposed visual tree off the stack during collection. Otherwise work from earlier
    // controls can inflate the next case's UI-thread allocations when WPF processes layout.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static SurfaceResult MeasureSurface(string surface, AudioMixerMode mode, int count, string language,
        DataTemplate template, string? png)
    {
        using var scenario = new SurfaceScenario(surface, mode, count, new(language), template);
        return scenario.Measure(png);
    }

    // Run a small layout and refresh check in verify-app, without timing thresholds or native audio.
    private static void ValidateSurfaces(Application app, AppTheme theme)
    {
        var template = LoadMixerTemplate(app, theme);
        foreach (var mode in new[] { AudioMixerMode.Output, AudioMixerMode.Input })
            foreach (string surface in new[] { "MainMixer", "QuickMixer", "DeviceOrder", "QuickPicker" })
            {
                using var scenario = new SurfaceScenario(surface, mode, 8, new("en"), template);
                scenario.ValidateRefresh();
            }
    }

    // The main window cannot be instantiated without the runtime host. Load only the mixer and
    // its local styles from the production XAML embedded at build time. No user XAML is read.
    private static DataTemplate LoadMixerTemplate(Application app, AppTheme theme)
    {
        app.Resources.MergedDictionaries.Clear();
        PrepareTheme(theme);
        // The device panels depend on this application resource. Standalone Quick
        // Mixer probes should resolve their own template resources.
        app.Resources["InverseBoolToVisibilityConverter"] = new InverseBooleanToVisibilityConverter();
        static XElement Read(string resource)
        {
            using Stream source = typeof(QuickMixerUiProbe).Assembly.GetManifestResourceStream("Surface." + resource + ".xaml")!;
            return XElement.Load(source);
        }
        XNamespace p = "http://schemas.microsoft.com/winfx/2006/xaml/presentation";
        XNamespace x = "http://schemas.microsoft.com/winfx/2006/xaml";
        var main = Read("MainWindow");
        var application = Read("App");
        string Parseable(XElement fragment)
        {
            foreach (var attr in main.Attributes().Where(a => a.IsNamespaceDeclaration && a.Name.LocalName != "xmlns"))
            {
                fragment.SetAttributeValue(attr.Name, attr.Value);
            }
            // Keep xmlns prefixes on custom controls and attached properties, qualifying
            // local namespaces explicitly since the reader runs in the benchmark assembly.
            var markup = fragment.ToString();
            foreach (var ns in fragment.Attributes().Where(a => a.IsNamespaceDeclaration))
            {
                string name = ns.Value;
                if (name.StartsWith("clr-namespace:", StringComparison.Ordinal) && !name.Contains(';'))
                    markup = markup.Replace(name, name + ";assembly=AudioPilot", StringComparison.Ordinal);
            }
            return markup.Replace("http://schemas.microsoft.com/xaml/behaviors", "clr-namespace:Microsoft.Xaml.Behaviors;assembly=Microsoft.Xaml.Behaviors", StringComparison.Ordinal);
        }
        var styles = new XElement(p + "ResourceDictionary",
            application.Descendants().Single(e => (string?)e.Attribute(x + "Key") == "CycleDeviceListBoxItemStyle"),
            main.Descendants().Where(e => (string?)e.Attribute(x + "Key") is "MixerApplicationNameButtonStyle" or "MixerSelectionFocusVisualStyle" or "MixerMuteButtonStyle"));
        app.Resources.MergedDictionaries.Add((ResourceDictionary)XamlReader.Parse(Parseable(styles)));
        // Match the real menu keys as actions evolve. The offscreen fixture uses
        // shareable placeholders because a Path can have only one visual parent.
        foreach (var path in application.Descendants(p + "Path"))
            if ((string?)path.Attribute(x + "Key") is { } key &&
                key.StartsWith("AppMenu", StringComparison.Ordinal) && key.EndsWith("Icon", StringComparison.Ordinal))
                app.Resources[key] = new DrawingImage();
        var viewport = main.Descendants().Single(e => (string?)e.Attribute(x + "Name") == "MixerViewport");
        viewport.Attribute("ScrollOwner")!.Remove();
        viewport.DescendantsAndSelf().Attributes().Where(a => a.Name.LocalName is
            "Click" or "Closed" or "ContextMenuOpening" or "PreviewMouseWheel" or "SelectionChanged" or "PreviewMouseLeftButtonDown" or "PreviewKeyDown").Remove();
        return (DataTemplate)XamlReader.Parse(Parseable(new XElement(p + "DataTemplate", viewport)));
    }

    private readonly record struct Sample(double MedianMs, long MedianBytes);
    private sealed record SurfaceResult(int TopRows, int BottomRows, int Rebound, bool ReachedEnd, string VirtualizationMode,
        Sample Unchanged, Sample Refresh, Sample Reorder, Sample FirstScroll, Sample Scroll, int AfterSweepRows, Sample? StepScroll, Sample? JumpScroll, Sample? DeviceChange);

    private sealed class SurfaceScenario : IDisposable
    {
        private readonly FrameworkElement _root;
        private readonly ListBox _list;
        private readonly ScrollViewer _scroll;
        private readonly Fixture? _fixture;
        private readonly Window? _window;
        private readonly AudioMeterSampler? _meters;
        private readonly QuickMixerPage? _page;
        private readonly Action<int> _unchanged;
        private readonly Action<int> _refresh;
        private readonly Action<int> _reorder;
        private readonly Action<int>? _deviceChange;
        private readonly Size _size = new(460, 500);

        internal SurfaceScenario(string surface, AudioMixerMode mode, int count, LocalizationService language, DataTemplate template)
        {
            bool output = mode == AudioMixerMode.Output;
            if (surface is "MainMixer" or "QuickMixer")
            {
                _fixture = new(mode, count);
                var mixer = _fixture.Mixer;
                if (surface == "QuickMixer")
                {
                    _meters = new(() => throw new InvalidOperationException("No native metering in this probe."));
                    _page = new(mixer, Dispatcher.CurrentDispatcher);
                    var window = new QuickMixerWindow(_ => mixer, _ => new Lease(), (_, _, _) => Task.CompletedTask, _meters, 0, mode, language);
                    _window = window;
                    _list = window.SessionList;
                    window.BindInteractionPage(_page);
                    _root = (FrameworkElement)window.Content;
                }
                else
                {
                    var viewport = (VirtualizedMixerViewport)template.LoadContent();
                    _list = (ListBox)viewport.Child;
                    var panel = new StackPanel();
                    panel.Children.Add(viewport);
                    _scroll = new() { Content = panel, VerticalScrollBarVisibility = ScrollBarVisibility.Auto, HorizontalScrollBarVisibility = ScrollBarVisibility.Disabled };
                    viewport.ScrollOwner = _scroll;
                    _root = Frame(_scroll);
                    _root.DataContext = new { ActiveMixer = mixer, IsEditorTabsActive = true, SelectedSettingsTabIndex = output ? 0 : 1 };
                }
                var rows = mixer.Sessions.Where(row => row.IsApplication).ToArray();
                _unchanged = _ =>
                {
                    foreach (var row in rows) row.SetVolumeFromSystem(row.Volume);
                };
                _refresh = tick =>
                {
                    for (int i = 0; i < rows.Length; i++) rows[i].SetVolumeFromSystem(25 + (i + tick) % 50);
                };
                _reorder = tick =>
                {
                    int first = 1, last = count;
                    int from = tick % 2 == 0 ? first : last, to = tick % 2 == 0 ? last : first;
                    if (_page != null) _page.Rows.Move(from, to);
                    else mixer.Sessions.Move(from, to);
                };
            }
            else
            {
                var devices = Enumerable.Range(1, count).Select(i => new CycleDevice
                {
                    Name = $"{(output ? "Speakers" : "Microphone")} {i:D3} · USB Audio",
                    Id = $"test-{mode}-{i}", DisplayOrder = i,
                }).ToArray();
                if (surface.StartsWith("QuickPicker", StringComparison.Ordinal))
                {
                    var picker = new QuickDevicePickerWindow(_ => throw new InvalidOperationException("Unexpected hardware request."),
                        _ => throw new InvalidOperationException("Unexpected switch."), 0, output, localization: language);
                    _window = picker;
                    _root = (FrameworkElement)picker.Content;
                    _list = picker.DeviceList;
                    var model = (QuickDevicePickerViewModel)picker.DataContext;
                    model.Output = output;
                    var original = devices.Select((d, i) => new QuickDevicePickerItem(d.Id, d.Name, null, output, true, i == 0, false,
                        output ? AudioEndpointFormFactor.Speakers : AudioEndpointFormFactor.Microphone)).ToArray();
                    var switched = original.Select((d, i) => d with { Current = i == 1 }).ToArray();
                    QuickDevicePickerItem[] moved = [.. original.Skip(1), original[0]];
                    QuickDevicePickerItem[] missing = [.. original.Take(2), .. original.Skip(3)];
                    model.Update(original);
                    _deviceChange = tick => model.Update(tick % 2 == 0 ? missing : original);
                    var identical = original.Select(d => d with { }).ToArray();
                    _unchanged = _ => model.Update(identical);
                    _refresh = tick => model.Update(tick % 2 == 0 ? switched : original);
                    _reorder = tick => model.Update(tick % 2 == 0 ? moved : original);
                }
                else
                {
                    var order = new ObservableCollection<CycleDevice>(devices);
                    UserControl panel = output ? new OutputDevicePanel() : new InputDevicePanel();
                    _list = (ListBox)panel.FindName("SwitchOrderListBox");
                    var height = (WindowListHeightConverter)panel.Resources["DeviceListHeightConverter"];
                    _list.Height = (double)height.Convert(_size.Height, typeof(double), null!, System.Globalization.CultureInfo.InvariantCulture);
                    _root = Frame(panel);
                    _root.DataContext = new DeviceContext(order);
                    _unchanged = _ =>
                    {
                        for (int i = 0; i < count; i++) order[i].DisplayOrder = i + 1;
                    };
                    _refresh = tick => order[0] = tick % 2 == 0 ? new CycleDevice { Id = devices[0].Id, Name = devices[0].Name + " HD" } : devices[0];
                    _reorder = tick =>
                    {
                        order.Move(tick % 2 == 0 ? 0 : count - 1, tick % 2 == 0 ? count - 1 : 0);
                        for (int i = 0; i < count; i++) order[i].DisplayOrder = i + 1;
                    };
                }
            }
            if (surface.EndsWith("Standard", StringComparison.Ordinal))
                VirtualizingPanel.SetVirtualizationMode(_list, VirtualizationMode.Standard);
            LocalizationContext.SetService(_root, language);
            Settle();
            _scroll ??= Descendants(_list).OfType<ScrollViewer>().First();
            if (_list.Items.Count < count) throw new InvalidOperationException($"Bound {_list.Items.Count} rows instead of {count}.");
        }

        private sealed class DeviceContext(ObservableCollection<CycleDevice> order)
        {
            public object AudioTesting { get; } = new { IsInputTestPanelVisible = false, IsOutputTestStatusVisible = false };
            public string[] AvailableOutputDeviceNames { get; } = [.. order.Select(d => d.Name)];
            public string[] AvailableInputDeviceNames => AvailableOutputDeviceNames;
            public int SelectedAvailableInputIndex { get; set; } = -1;
            public int SelectedAvailableOutputIndex { get; set; } = -1;
            public ObservableCollection<CycleDevice> OutputCycleDevices => order;
            public ObservableCollection<CycleDevice> InputCycleDevices => order;
            public ObservableCollection<CycleDevice> SelectedOutputCycleDevices { get; } = [];
            public ObservableCollection<CycleDevice> SelectedInputCycleDevices { get; } = [];
            public int SelectedOutputCycleIndex { get; set; } = 0;
            public int SelectedInputCycleIndex { get; set; } = 0;
        }

        private static Border Frame(FrameworkElement child) => new()
        {
            Background = (Brush)Application.Current.FindResource("WindowBackgroundBrush"),
            Child = child, Padding = new(12),
        };

        private void Settle()
        {
            _root.Measure(_size);
            _root.Arrange(new Rect(_size));
            _root.UpdateLayout();
            Dispatcher.CurrentDispatcher.Invoke(static () => { }, DispatcherPriority.ContextIdle);
            _root.UpdateLayout();
        }

        internal void ValidateRefresh()
        {
            int count = _list.Items.Count;
            _refresh(0);
            Settle();
            _refresh(1);
            _reorder(0);
            Settle();
            if (_list.Items.Count != count || Realized().Count == 0)
                throw new InvalidOperationException("Refreshing the surface lost its bound rows.");
        }

        internal SurfaceResult Measure(string? png)
        {
            var top = Realized();
            if (png != null)
            {
                var bitmap = new RenderTargetBitmap(460, 500, 96, 96, PixelFormats.Pbgra32);
                bitmap.Render(_root);
                var encoder = new PngBitmapEncoder();
                encoder.Frames.Add(BitmapFrame.Create(bitmap));
                using var stream = File.Create(png);
                encoder.Save(stream);
            }
            var unchanged = Measure(_unchanged);
            var refresh = Measure(_refresh);
            var reorder = Measure(_reorder);
            var before = Realized().ToDictionary(item => item, item => item.DataContext);
            long startBytes = GC.GetAllocatedBytesForCurrentThread();
            long start = Stopwatch.GetTimestamp();
            _scroll.ScrollToEnd();
            Settle();
            var first = new Sample(Stopwatch.GetElapsedTime(start).TotalMilliseconds, GC.GetAllocatedBytesForCurrentThread() - startBytes);
            var bottom = Realized();
            int rebound = bottom.Count(item => before.TryGetValue(item, out object? prior) && !ReferenceEquals(item.DataContext, prior));
            bool reachedEnd = bottom.Any(item => ReferenceEquals(item.DataContext, _list.Items[^1]));
            if (top.Count == 0 || !reachedEnd) throw new InvalidOperationException("Layout did not reach the final row.");
            var scroll = Measure(tick => { if (tick % 2 == 0) _scroll.ScrollToTop(); else _scroll.ScrollToEnd(); });
            // Visit unique positions to expose cache growth hidden by repeated top/bottom jumps.
            if (_list.Items.Count >= 256)
            {
                for (int step = 1; step < 8; step++)
                {
                    _scroll.ScrollToVerticalOffset(_scroll.ScrollableHeight * step / 8);
                    Settle();
                }
            }
            int afterSweep = Realized().Count;
            Sample? stepScroll = null;
            if (_list.Items.Count >= 64)
            {
                // Sequential short scrolls bring in far fewer rows than alternating between distant endpoints.
                _scroll.ScrollToTop();
                Settle();
                double step = _scroll.CanContentScroll && VirtualizingPanel.GetScrollUnit(_list) == ScrollUnit.Item ? 1 : 48;
                stepScroll = Measure(tick => _scroll.ScrollToVerticalOffset(step * (tick + 1)));
                if (_scroll.VerticalOffset < step * 7) throw new InvalidOperationException("Sequential scrolling did not advance.");
            }
            Sample? jumpScroll = null;
            if (_list.Items.Count >= 64)
            {
                // Warm up a complete sweep so every position is equally represented in the sample.
                const int positions = 8;
                jumpScroll = Measure(tick => _scroll.ScrollToVerticalOffset(
                    _scroll.ScrollableHeight * (tick % positions + 1) / (positions + 1)),
                    warmups: positions, samples: 3 * positions);
            }
            Sample? deviceChange = null;
            if (_deviceChange != null)
            {
                _scroll.ScrollToTop();
                Settle();
                deviceChange = Measure(_deviceChange);
            }
            return new(top.Count, bottom.Count, rebound, reachedEnd, VirtualizingPanel.GetVirtualizationMode(_list).ToString(),
                unchanged, refresh, reorder, first, scroll, afterSweep, stepScroll, jumpScroll, deviceChange);
        }

        private List<ListBoxItem> Realized() => [.. Descendants(_list).OfType<ListBoxItem>()
            .Where(item => _list.ItemContainerGenerator.ItemFromContainer(item) != DependencyProperty.UnsetValue)];

        private Sample Measure(Action<int> apply, int warmups = 2, int samples = 6)
        {
            var times = new double[samples];
            var bytes = new long[samples];
            for (int tick = 0; tick < warmups + samples; tick++)
            {
                long startBytes = GC.GetAllocatedBytesForCurrentThread();
                long start = Stopwatch.GetTimestamp();
                apply(tick);
                Settle();
                if (tick < warmups) continue;
                times[tick - warmups] = Stopwatch.GetElapsedTime(start).TotalMilliseconds;
                bytes[tick - warmups] = GC.GetAllocatedBytesForCurrentThread() - startBytes;
            }
            Array.Sort(times);
            Array.Sort(bytes);
            return new(BenchmarkStatistics.Percentile(times, .5), (bytes[(samples - 1) / 2] + bytes[samples / 2]) / 2);
        }

        public void Dispose()
        {
            _list.ItemsSource = null;
            _window?.Close();
            _page?.Dispose();
            _meters?.Dispose();
            _fixture?.Dispose();
        }
    }
}
