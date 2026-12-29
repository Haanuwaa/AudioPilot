using System.Collections.Immutable;
using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Media;
using System.Windows.Media.Imaging;
using System.Windows.Threading;
using AudioPilot.Helpers;
using AudioPilot.Localization;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Platform;
using AudioPilot.Services.Audio.Metering;
using AudioPilot.Services.UI;
using AudioPilot.ViewModels;

namespace AudioPilot.Benchmarks;

internal static partial class QuickMixerUiProbe
{
    internal static int Run(string outputDirectory, bool interactive, int profileBatches = 0)
    {
        Exception? failure = null;
        var thread = new Thread(() =>
        {
            try { RunOnSta(Path.GetFullPath(outputDirectory), interactive, profileBatches); }
            catch (Exception ex) { failure = ex; }
        });
        thread.SetApartmentState(ApartmentState.STA);
        thread.Start(); thread.Join();
        if (failure != null) throw new InvalidOperationException("Quick Mixer UI probe failed.", failure);
        return 0;
    }

    private static void RunOnSta(string output, bool interactive, int profileBatches)
    {
        Directory.CreateDirectory(output);
        var app = CreateApplication();
        if (profileBatches > 0)
        {
            try { Profile(output, profileBatches); }
            finally { app.Shutdown(); }
            return;
        }
        if (interactive)
        {
            using var layoutLogger = Logger.CreateInMemoryForTests();
            var layouts = new QuickPanelLayoutStore(Path.Combine(output, QuickPanelLayoutStore.FileName), layoutLogger);
            if (!File.Exists(Path.Combine(output, QuickPanelLayoutStore.FileName)))
                layouts.SaveAsync(QuickPanelKind.Mixer, new(true, false, null)).GetAwaiter().GetResult();
            using var outputFixture = new Fixture(AudioMixerMode.Output, 64);
            using var inputFixture = new Fixture(AudioMixerMode.Input, 16);
            using var sampler = new AudioMeterSampler(() => new MeterBackend(outputFixture, inputFixture));
            var window = new QuickMixerWindow(mode => mode == AudioMixerMode.Output ? outputFixture.Mixer : inputFixture.Mixer,
                _ => new Lease(), (_, _, _) => Task.CompletedTask, sampler, QuickDevicePickerWindow.GetForegroundWindow(), dismissOnDeactivate: false, layouts: layouts)
            {
                Title = "AudioPilot Quick Mixer - test data",
                ShowInTaskbar = true
            };
            window.Closed += async (_, _) => { await layouts.FlushAsync(); app.Shutdown(); };
            app.Run(window);
            sampler.StopAsync(CancellationToken.None).GetAwaiter().GetResult();
            return;
        }

        var (results, playingFirst, closedWindows) = CaptureWindows(output);
        DrainAndCollect();
        int surviving = closedWindows.Count(window => window.IsAlive);
        Console.WriteLine($"Closed windows still reachable after dispatcher drain and GC: {surviving}/{closedWindows.Count}");
        File.WriteAllText(Path.Combine(output, "quick-mixer-ui.json"), JsonSerializer.Serialize(new
        {
            CapturedUtc = DateTimeOffset.UtcNow,
            Architecture = System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
            ClosedWindowCount = closedWindows.Count,
            ClosedWindowsAliveAfterGc = surviving,
            Notes = "Synthetic rows, real WPF controls, off-screen 460x500 DIP viewport. No native audio, icon extraction, GPU frame-pacing or cold-process startup is measured. Theme selection precedes timing. Each app uses one active endpoint. One warmup per layout case, then five rounds with rotating case order. " +
                "Dispatcher drain and GC between windows, outside timing. Two meter warmups per window then 100 measured updates per case. " +
                "UI-thread allocations exclude visual-tree inspection and synthetic frame construction. Images use WPF RenderTargetBitmap, not Windows capture.",
            Cases = results,
            PlayingFirst = playingFirst
        }, IpcBenchmarkSession.ReportJson));
        app.Shutdown();
    }

    private static void DrainAndCollect()
    {
        var drain = new DispatcherFrame();
        _ = Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.ApplicationIdle, new Action(() => drain.Continue = false));
        Dispatcher.PushFrame(drain);
        GC.Collect(); GC.WaitForPendingFinalizers(); GC.Collect();
    }

    private static Application CreateApplication()
    {
        UiSharedRegistration.Initialize();
        var app = new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
        app.Resources["BoolToVisibilityConverter"] = new BooleanToVisibilityConverter();
        app.Resources.MergedDictionaries.Add(new() { Source = new Uri("pack://application:,,,/AudioPilot;component/Themes/DarkTheme.xaml") });
        return app;
    }

    // The runtime host supplies the configured theme before a flyout opens.
    // Otherwise its constructor can switch to the system palette in the timed region.
    private static void PrepareTheme(AppTheme theme)
    {
        WindowThemeResolver.SetApplicationThemeProvider(() => theme);
        WindowThemeResolver.ApplyApplicationTheme(theme);
    }

    internal static void ValidatePlayingFirst()
    {
        var app = CreateApplication();
        try
        {
            foreach (AppTheme theme in new[] { AppTheme.Dark, AppTheme.Light })
            {
                ValidateSurfaces(app, theme);
                var mode = AudioMixerMode.Output;
                using var fixture = new Fixture(mode, 8);
                using var meters = new AudioMeterSampler(() => throw new InvalidOperationException("Unexpected native audio read."));
                var window = new QuickMixerWindow(_ => fixture.Mixer, _ => new Lease(), (_, _, _) => Task.CompletedTask,
                    meters, 0, mode, new LocalizationService("en"));
                try
                {
                    Layout((FrameworkElement)window.Content);
                }
                finally { window.Close(); }
            }
            MeasurePlayingFirst(64, 2, []);
        }
        finally
        {
            WindowThemeResolver.SetApplicationThemeProvider(null);
            app.Shutdown();
        }
    }

    // Let all strong references in the layout loops leave the stack before measuring retention.
    [MethodImpl(MethodImplOptions.NoInlining)]
    private static (List<object> Cases, object[] PlayingFirst, List<WeakReference> ClosedWindows) CaptureWindows(string output)
    {
        var cases = new List<LayoutCase>();
        var closedWindows = new List<WeakReference>();
        foreach (int count in new[] { 8, 64, 256 })
            foreach (AudioMixerMode mode in Enum.GetValues<AudioMixerMode>())
                foreach (AppTheme theme in new[] { AppTheme.Dark, AppTheme.Light })
                    foreach (string language in new[] { "en", "es" })
                        cases.Add(new(count, mode, theme, language));

        // Warm every case before recording any. Rotate by five of the 24 cases per round so
        // one list size doesn't always get the coldest code or the busiest part of a run.
        try
        {
            for (int sample = 0; sample < 6; sample++)
            {
                for (int index = 0; index < cases.Count; index++)
                {
                    cases[(index + sample * 5) % cases.Count].MeasureWindow(output, sample, closedWindows);
                    DrainAndCollect();
                }
            }
        }
        finally { WindowThemeResolver.SetApplicationThemeProvider(null); }

        var first = MeasurePlayingFirst(64, 12, closedWindows);
        DrainAndCollect();
        var second = MeasurePlayingFirst(256, 12, closedWindows);
        return (cases.Select(item => item.Summarize()).ToList(), [first, second], closedWindows);
    }

    private sealed class LayoutCase(int count, AudioMixerMode mode, AppTheme theme, string language)
    {
        private readonly List<double> _construction = [with(capacity: 6)];
        private readonly List<double> _layoutOnly = [with(capacity: 6)];
        private readonly List<double> _layouts = [with(capacity: 6)];
        private readonly List<long> _allocated = [with(capacity: 6)];
        private readonly List<double> _updates = [with(capacity: 100)];
        private readonly List<double> _updateBytes = [with(capacity: 100)];
        private int _realized;

        internal object Summarize()
        {
            double[] warm = [.. _layouts.Skip(1).Order()];
            double[] meterTimes = [.. _updates.Order()];
            double median = BenchmarkStatistics.Percentile(warm, .5);
            Console.WriteLine($"{mode}/{theme}/{language}, {count} apps: {median:F2} ms open/layout, {_realized} realized rows");
            return new
            {
                Apps = count,
                Mode = mode.ToString(),
                Theme = theme.ToString(),
                Language = language,
                RealizedRows = _realized,
                FirstConstructionLayoutMs = _layouts[0],
                MedianConstructionMs = BenchmarkStatistics.Percentile([.. _construction.Skip(1).Order()], .5),
                MedianFirstLayoutMs = BenchmarkStatistics.Percentile([.. _layoutOnly.Skip(1).Order()], .5),
                MedianConstructionLayoutMs = median,
                P95ConstructionLayoutMs = BenchmarkStatistics.Percentile(warm, .95),
                MedianConstructionLayoutAllocatedBytes = _allocated.Skip(1).Order().ElementAt(2),
                MedianMeterProjectionLayoutMs = BenchmarkStatistics.Percentile(meterTimes, .5),
                P95MeterProjectionLayoutMs = BenchmarkStatistics.Percentile(meterTimes, .95),
                MedianMeterProjectionLayoutAllocatedBytes = BenchmarkStatistics.Percentile([.. _updateBytes.Order()], .5),
                AllocatingMeterFrames = _updateBytes.Count(value => value > 0)
            };
        }

        // Release every reference to the closed visual tree before draining the dispatcher.
        [MethodImpl(MethodImplOptions.NoInlining)]
        internal void MeasureWindow(string output, int sample, List<WeakReference> closedWindows)
        {
            PrepareTheme(theme);
            using var fixture = new Fixture(mode, count);
            using var meters = new AudioMeterSampler(() => throw new InvalidOperationException("Off-screen profiling must not read native audio."));
            using var page = new QuickMixerPage(fixture.Mixer, Dispatcher.CurrentDispatcher);
            var locale = new LocalizationService(language);
            var frames = new AudioMeterSnapshot[2];
            for (int i = 0; i < frames.Length; i++)
            {
                var readings = fixture.Readings.Select(reading => reading with
                {
                    Peak = i == 0 ? .2f : .65f,
                    VolumeScalar = mode == AudioMixerMode.Output && !reading.Source.IsEndpoint ? (25 + reading.Source.ProcessId!.Value % 50) / 100f : null,
                    IsMuted = mode == AudioMixerMode.Output && !reading.Source.IsEndpoint ? false : null
                }).ToImmutableArray();
                frames[i] = new(0, i, new(readings, AudioMeterModes.Both), TimeSpan.Zero, 0, false);
            }
            long bytes = GC.GetAllocatedBytesForCurrentThread();
            long started = Stopwatch.GetTimestamp();
            var window = new QuickMixerWindow(_ => fixture.Mixer, _ => new Lease(), (_, _, _) => Task.CompletedTask,
                meters, 0, mode, locale);
            try
            {
                window.BindInteractionPage(page);
                var root = (FrameworkElement)window.Content;
                long bound = Stopwatch.GetTimestamp();
                Layout(root);
                long end = Stopwatch.GetTimestamp();
                _allocated.Add(GC.GetAllocatedBytesForCurrentThread() - bytes);
                _construction.Add(Stopwatch.GetElapsedTime(started, bound).TotalMilliseconds);
                _layoutOnly.Add(Stopwatch.GetElapsedTime(bound, end).TotalMilliseconds);
                _layouts.Add(Stopwatch.GetElapsedTime(started, end).TotalMilliseconds);

                closedWindows.Add(new(window));
                var containers = Descendants(root).OfType<ListBoxItem>().ToArray();
                if (containers.Length is < 1 or > 12) throw new InvalidOperationException($"Unexpected realization count: {containers.Length} of {count}.");
                // Prime each new page before timing recurring updates, including its first PID index.
                for (int tick = -2; tick < 20; tick++)
                {
                    var frame = frames[tick & 1];
                    bytes = GC.GetAllocatedBytesForCurrentThread();
                    started = Stopwatch.GetTimestamp();
                    foreach (var container in containers) page.UpdateRowMeter((QuickMixerRow)container.Content, frame);
                    root.UpdateLayout();
                    end = Stopwatch.GetTimestamp();
                    if (sample == 0 || tick < 0) continue;
                    _updateBytes.Add(GC.GetAllocatedBytesForCurrentThread() - bytes);
                    _updates.Add(Stopwatch.GetElapsedTime(started, end).TotalMilliseconds);
                }
                if (containers.Any(item => !((QuickMixerRow)item.Content).MeterAvailable))
                    throw new InvalidOperationException("A realized row did not receive a synthetic meter reading.");
                if (sample == 1 && count == 8)
                {
                    window.SessionList.SelectedItem = page.Rows[1];
                    root.UpdateLayout();
                    var bitmap = new RenderTargetBitmap(460, 500, 96, 96, PixelFormats.Pbgra32);
                    bitmap.Render(root);
                    var encoder = new PngBitmapEncoder(); encoder.Frames.Add(BitmapFrame.Create(bitmap));
                    using var stream = File.Create(Path.Combine(output, $"{mode}-{theme}-{language}.png")); encoder.Save(stream);
                }
                _realized = Math.Max(_realized, containers.Length);
            }
            finally { window.Close(); }
        }
    }

    private static object MeasurePlayingFirst(int count, int samples, List<WeakReference> closedWindows, List<ReorderSample>? trace = null)
    {
        using var fixture = new Fixture(AudioMixerMode.Output, count);
        using var meters = new AudioMeterSampler(() => throw new InvalidOperationException("Off-screen profiling must not read native audio."));
        var window = new QuickMixerWindow(_ => fixture.Mixer, _ => new Lease(), (_, _, _) => Task.CompletedTask, meters, 0);
        closedWindows.Add(new(window));
        try
        {
            const string pinKey = "fixture:pinned";
            fixture.Mixer.Sessions.Single(row => row.ProcessId == count - 1).MixerPinKey = pinKey;
            Slider? heldSlider = null;
            var preferences = new QuickMixerPreferences(true, [pinKey]);
            using var page = new QuickMixerPage(fixture.Mixer, Dispatcher.CurrentDispatcher, preferences,
                () => window.IsOrderHeldForInput(heldSlider, null));
            window.BindInteractionPage(page);
            var root = (FrameworkElement)window.Content;
            Layout(root);
            var scroll = Descendants(window.SessionList).OfType<ScrollViewer>().First();
            var heldTimes = new List<double>(samples);
            var releasedTimes = new List<double>(samples);
            uint retired = (uint)count;
            var originalReadings = fixture.Readings.Where(reading => reading.Source.ProcessId != retired)
                .Select(reading => reading with { Peak = 0 }).ToImmutableArray();
            for (int sample = 0; sample <= samples; sample++)
            {
                uint active = (uint)(count + 1 + sample);
                string session = $"replacement-{active}";
                Fixture.ApplyRows(fixture.Mixer, [$"pid:{retired}"],
                    [($"pid:{active}", new("Replacement app", 55, false, false, processId: active, sessionInstanceId: session, endpointId: "synthetic-output"))]);
                retired = active;
                page.Synchronize();
                scroll.ScrollToEnd();
                root.UpdateLayout();
                heldSlider = Descendants(window.SessionList).OfType<Slider>().First(slider => window.IsOrderHeldForInput(slider, null));
                double offset = scroll.VerticalOffset;
                var playing = page.Rows.Single(row => row.Source.ProcessId == active);
                var snapshot = new AudioMeterSnapshot(0, Stopwatch.GetTimestamp(), new(originalReadings.Add(
                    AudioMeterReading.FromPeak(new(AudioMixerMode.Output, "synthetic-output", session, active), .6f, .55f, false)),
                    AudioMeterModes.Output), TimeSpan.Zero, 0, false);

                long started = Stopwatch.GetTimestamp();
                page.UpdatePlaybackOrder(snapshot);
                page.ApplyPendingOrder();
                root.UpdateLayout();
                double heldMs = Stopwatch.GetElapsedTime(started).TotalMilliseconds;
                if (!playing.IsPlaying || !ReferenceEquals(playing, page.Rows[^1]) || scroll.ScrollableHeight <= 0 ||
                    scroll.ScrollableHeight - offset > 1 || scroll.VerticalOffset != offset || !page.Rows[1].IsPinnedApp)
                    throw new InvalidOperationException("Playing first did not preserve the pin, bottom position and held order.");

                heldSlider = null;
                int collections = GC.CollectionCount(0);
                long before = GC.GetAllocatedBytesForCurrentThread();
                started = Stopwatch.GetTimestamp();
                page.ApplyPendingOrder();
                long moved = Stopwatch.GetTimestamp();
                long afterMove = GC.GetAllocatedBytesForCurrentThread();
                root.UpdateLayout();
                long end = Stopwatch.GetTimestamp();
                double releasedMs = Stopwatch.GetElapsedTime(started, end).TotalMilliseconds;
                if (sample > 0 && trace != null)
                    trace.Add(new(count, sample, Stopwatch.GetElapsedTime(started, moved).TotalMilliseconds,
                        Stopwatch.GetElapsedTime(moved, end).TotalMilliseconds, releasedMs, afterMove - before,
                        GC.GetAllocatedBytesForCurrentThread() - afterMove, GC.CollectionCount(0) - collections));
                if (!page.Rows[1].IsPinnedApp || !ReferenceEquals(playing, page.Rows[2]) || page.Rows.Count != count + 1 ||
                    Descendants(window.SessionList).OfType<ListBoxItem>().Count() is < 1 or > 12)
                    throw new InvalidOperationException("Playing first did not promote the replacement below the pin with bounded realization.");

                if (sample == 0) continue;
                heldTimes.Add(heldMs);
                releasedTimes.Add(releasedMs);
            }
            double[] held = [.. heldTimes.Order()];
            double[] released = [.. releasedTimes.Order()];
            double heldP95 = BenchmarkStatistics.Percentile(held, .95);
            double releasedP95 = BenchmarkStatistics.Percentile(released, .95);
            Console.WriteLine($"Playing first, {count} apps: held p95 {heldP95:F2} ms, released p95 {releasedP95:F2} ms");
            return new
            {
                Apps = count,
                Samples = samples,
                MedianHeldMeterOrderLayoutMs = BenchmarkStatistics.Percentile(held, .5),
                P95HeldMeterOrderLayoutMs = heldP95,
                MedianReleasedReorderLayoutMs = BenchmarkStatistics.Percentile(released, .5),
                P95ReleasedReorderLayoutMs = releasedP95,
                Notes = "Pinned app, replacement session signal, bottom scroll and synthetic slider pointer. Session mutation and scrolling are outside timing."
            };
        }
        finally { window.Close(); }
    }

    private static void Layout(FrameworkElement root) { root.Measure(new Size(460, 500)); root.Arrange(new Rect(0, 0, 460, 500)); root.UpdateLayout(); }
    private static IEnumerable<DependencyObject> Descendants(DependencyObject parent)
    {
        for (int index = 0; index < VisualTreeHelper.GetChildrenCount(parent); index++)
        {
            var child = VisualTreeHelper.GetChild(parent, index); yield return child;
            foreach (var nested in Descendants(child)) yield return nested;
        }
    }

    private sealed class Lease : IDisposable { public void Dispose() { } }

    internal sealed class Fixture : IDisposable
    {
        private readonly Logger _logger = Logger.CreateInMemoryForTests();
        private readonly DeviceCacheHelper _cache;
        internal MixerViewModel Mixer { get; }
        internal ImmutableArray<AudioMeterReading> Readings { get; }
        internal Fixture(AudioMixerMode mode, int count)
        {
            _logger.MinimumLevel = LogLevel.None;
            _cache = new(null!, new DeviceCacheHelperRuntime
            {
                CaptureSnapshotsAsync = () => throw new InvalidOperationException("No native discovery."),
                MaterializeDeviceById = _ => null,
                GetFallbackPlaybackDevice = (_, _) => null,
                GetFallbackRecordingDevice = (_, _) => null,
                ProbeMuteState = (_, _, _) => null,
                RunRefreshWorkAsync = work => work()
            }, _logger);
            Mixer = new(null!, Dispatcher.CurrentDispatcher, mode, _logger, _cache);
            bool input = mode == AudioMixerMode.Input;
            string endpoint = input ? "synthetic-input" : "synthetic-output";
            var rows = new List<(string, AudioSessionItem)>
            {
                (input ? "input:primary" : "output:primary", new(input ? "Input Volume" : "Output Volume", 70, !input, input,
                    endpointId: endpoint, endpointName: input ? "Synthetic microphone" : "Synthetic speakers"))
            };
            rows.AddRange(Enumerable.Range(1, count).Select(index => ($"pid:{index}", new AudioSessionItem($"Application {index:D3}", 25 + index % 50,
                false, false, processId: (uint)index, sessionInstanceId: $"session-{mode}-{index}", endpointId: endpoint))));
            // All synthetic apps produce readings on this endpoint. A missing device
            // would benchmark the recording status message instead of the controls.
            foreach (var (_, row) in rows)
                if (row.IsApplication) row.UpdateActiveDeviceUse(AudioSessionDeviceUse.One);
            ApplyRows(Mixer, null, rows);
            Readings = [.. rows.Select(pair => AudioMeterReading.FromPeak(new(mode, endpoint, pair.Item2.IsEndpoint ? null : pair.Item2.SessionInstanceId, pair.Item2.ProcessId), .3f))];
        }

        internal static void ApplyRows(MixerViewModel mixer, List<string>? removed, List<(string Id, AudioSessionItem Item)> rows)
        {
            Task<bool> apply = mixer.ApplyRefreshResultsAsync(0, removed, rows, null, CancellationToken.None);
            var frame = new DispatcherFrame();
            Dispatcher.CurrentDispatcher.BeginInvoke(DispatcherPriority.Background, new Action(() => frame.Continue = false)); Dispatcher.PushFrame(frame);
            if (!apply.GetAwaiter().GetResult()) throw new InvalidOperationException("Synthetic projection did not apply.");
            foreach (var (id, row) in rows) mixer.DetachOwnedVolumeChangedHandler(id, row);
        }
        public void Dispose() { Mixer.Cleanup(); _cache.Dispose(); _logger.Dispose(); }
    }

    private sealed class MeterBackend(Fixture output, Fixture input) : IAudioMeterBackend
    {
        public AudioMeterBatch Read(AudioMeterModes modes, bool refresh, CancellationToken cancellationToken)
        {
            double pulse = (Math.Sin(Stopwatch.GetTimestamp() / (double)Stopwatch.Frequency * 3) + 1) / 2;
            return new([.. output.Readings.AddRange(input.Readings).Select(reading => reading with { Peak = (float)(pulse * .7) })], modes);
        }
        public void Dispose() { }
    }
}
