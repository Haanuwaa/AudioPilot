using AudioPilot.Benchmarks;
using BenchmarkDotNet.Running;

if (args is ["meter-response", var responseOutput]) return MeterResponseProbe.Run(responseOutput);

if (args is ["surface-ui", var surfaceOutput]) return QuickMixerUiProbe.RunSurfaces(surfaceOutput);

if (args is ["quick-mixer-profile", var profileOutput]) return QuickMixerUiProbe.Run(profileOutput, false, profileBatches: 12);
if (args is ["quick-mixer-profile", var extendedOutput, var batches])
{
    if (int.TryParse(batches, out int count) && count is >= 1 and <= 100)
        return QuickMixerUiProbe.Run(extendedOutput, false, profileBatches: count);
    Console.Error.WriteLine("Specify 1 to 100 batches of 24 windows.");
    return 1;
}

if (args is ["quick-mixer-ui", var quickMixerOutput]) return QuickMixerUiProbe.Run(quickMixerOutput, false);
if (args is ["quick-mixer-preview", var previewOutput]) return QuickMixerUiProbe.Run(previewOutput, true);

if (args is ["metering", var meterOutput, var meterSeconds] && int.TryParse(meterSeconds, out int seconds) && seconds is >= 3 and <= 60)
{
    return MeteringProbe.Run(meterOutput, seconds);
}

if (args is ["startup", var cliPath, var outputDirectory, var iterations, var warmupIterations] &&
    int.TryParse(iterations, out int sampleCount) && sampleCount is >= 3 and <= 200 &&
    int.TryParse(warmupIterations, out int warmups) && warmups is >= 0 and <= 20)
{
    StartupBenchmark.Run(cliPath, outputDirectory, sampleCount, warmups);
    return 0;
}

if (args is ["codec", .. var codecOptions])
{
    return RunBenchmarks([typeof(CodecBenchmarks)], codecOptions);
}

if (args is ["settings", .. var settingsOptions])
{
    return RunBenchmarks([typeof(SettingsComparisonBenchmarks)], settingsOptions);
}

if (args is ["comparisons" or "app" or "smoke", .. var suiteOptions])
{
    Type[] comparisons = [typeof(CodecBenchmarks), typeof(SettingsComparisonBenchmarks)];
    Type[] app =
    [
        typeof(MixerBenchmarks),
        typeof(SupportBundleBenchmarks),
        typeof(AudioDspBenchmarks),
        typeof(SpeechDetectorBenchmarks),
        typeof(InputHotPathBenchmarks),
        typeof(RoutineHotPathBenchmarks),
    ];
    return RunBenchmarks(args[0] switch
    {
        "comparisons" => comparisons,
        "app" => app,
        _ => [.. comparisons, .. app],
    }, suiteOptions);
}

if (args is ["mixer", .. var mixerOptions])
{
    return RunBenchmarks([typeof(MixerBenchmarks)], mixerOptions);
}

if (args is ["export", .. var exportOptions])
{
    return RunBenchmarks([typeof(SupportBundleBenchmarks)], exportOptions);
}

if (args is ["dsp", .. var dspOptions])
{
    return RunBenchmarks([typeof(AudioDspBenchmarks), typeof(SpeechDetectorBenchmarks)], dspOptions);
}

if (args is ["input", .. var inputOptions])
{
    return RunBenchmarks([typeof(InputHotPathBenchmarks)], inputOptions);
}

if (args is ["routines", .. var routineOptions])
{
    return RunBenchmarks([typeof(RoutineHotPathBenchmarks)], routineOptions);
}

if (args is ["verify-app"])
{
    Exception? failure = null;
    var thread = new Thread(() =>
    {
        try
        {
            MixerBenchmarks.ValidateCases();
            QuickMixerUiProbe.ValidatePlayingFirst();
        }
        catch (Exception ex) { failure = ex; }
    });
    thread.SetApartmentState(ApartmentState.STA);
    thread.Start();
    thread.Join();
    if (failure != null) throw new InvalidOperationException("Mixer fixture verification failed.", failure);
    SupportBundleBenchmarks.ValidateCases();
    AudioDspBenchmarks.ValidateCases();
    InputHotPathBenchmarks.ValidateCases();
    RoutineHotPathBenchmarks.ValidateCases();
    Console.WriteLine("Synthetic mixer, audio DSP, input hot-path, routine hot-path, and redacted support-bundle fixtures passed.");
    return 0;
}

if (args is ["transport", var output, var transportIterations, var transportWarmups] &&
    int.TryParse(transportIterations, out int transportSamples) && transportSamples is >= 20 and <= 100_000 &&
    int.TryParse(transportWarmups, out int warmupCount) && warmupCount is >= 0 and <= 1_000)
{
    TransportBenchmark.Run(output, transportSamples, warmupCount);
    return 0;
}

if (args is ["verify", var reportDirectory])
{
    CodecBenchmarks.WriteCaseManifest(reportDirectory);
    SettingsComparisonBenchmarks.ValidateCases();
    Console.WriteLine("Codec and settings benchmark fixtures passed.");
    return 0;
}

Console.Error.WriteLine("Usage: codec|settings|comparisons|smoke|mixer|export|dsp|input|routines|app [BenchmarkDotNet options] | startup <cli-executable> <output-directory> <samples> <warmups> | transport <output-directory> <samples> <warmups> | metering <output-directory> <seconds-per-case> (read-only hardware probe) | meter-response <output-directory> | quick-mixer-ui <output-directory> | surface-ui <output-directory> | quick-mixer-profile <output-directory> [batches] | quick-mixer-preview <output-directory> (interactive synthetic controls) | verify <output-directory> | verify-app");
return 2;

static int RunBenchmarks(Type[] types, string[] options)
{
    using var buildLock = AcquireBuildLock();
    var summaries = BenchmarkSwitcher.FromTypes(types).Run(options).ToArray();
    return summaries.Length > 0 && summaries.All(summary => !summary.HasCriticalValidationErrors &&
        summary.Reports.Length > 0 && summary.Reports.All(report => report.Success)) ? 0 : 1;
}

static FileStream AcquireBuildLock()
{
    // The runner starts in the benchmark project, where BenchmarkDotNet keeps its generated projects.
    // Isolated builds of the benchmark DLL still share that generated-project directory.
    string buildDirectory = Path.GetFullPath(".bdn");
    Directory.CreateDirectory(buildDirectory);
    string path = Path.Combine(buildDirectory, "audiopilot-build.lock");
    var wait = System.Diagnostics.Stopwatch.StartNew();
    while (true)
    {
        try { return new FileStream(path, FileMode.OpenOrCreate, FileAccess.ReadWrite, FileShare.None); }
        catch (IOException ex) when ((ex.HResult & 0xffff) is 32 or 33 && wait.Elapsed < TimeSpan.FromMinutes(10))
        {
            Thread.Sleep(100);
        }
    }
}
