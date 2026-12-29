using AudioPilot.Models;
using AudioPilot.Platform;
using AudioPilot.Services.Routines;
using BenchmarkDotNet.Attributes;

namespace AudioPilot.Benchmarks;

[MemoryDiagnoser]
public class RoutineHotPathBenchmarks
{
    private const int LaunchBurstLength = 16;

    [Params(10, 50, 100)]
    public int RoutineCount { get; set; }

    private List<AudioRoutine> _watchedRoutines = null!;
    private RoutineProcessSnapshot[] _launchBurst = null!;
    private RoutineConditions[] _conditions = null!;
    private RoutineReadOperations _readOperations = null!;

    [GlobalSetup]
    public void SetUp()
    {
        _watchedRoutines = [];
        _watchedRoutines.EnsureCapacity(RoutineCount);
        _conditions = new RoutineConditions[RoutineCount];

        var utcNow = new DateTimeOffset(2026, 12, 9, 15, 30, 0, TimeSpan.Zero);
        var activeOutputs = new AudioDeviceInventory(
            [
                new CycleDevice { Id = "{0.0.0.00000000}.{11111111-1111-1111-1111-111111111111}", Name = "Studio Headphones", StableId = "stable-headphones" },
                new CycleDevice { Id = "{0.0.0.00000000}.{22222222-2222-2222-2222-222222222222}", Name = "Desk Speakers", StableId = "stable-speakers" },
                new CycleDevice { Id = "{0.0.0.00000000}.{33333333-3333-3333-3333-333333333333}", Name = "HDMI Monitor", StableId = "stable-hdmi" },
            ],
            isComplete: true);
        var activeInputs = new AudioDeviceInventory(
            [
                new CycleDevice { Id = "{0.0.1.00000000}.{44444444-4444-4444-4444-444444444444}", Name = "USB Condenser Mic", StableId = "stable-mic" },
            ],
            isComplete: true);
        var connectedNetworks = new[] { "StudioEthernet", "HomeWiFi-5G" };
        var runningProcessSnapshots = new List<RoutineProcessSnapshot>
        {
            new(1001, @"C:\Windows\System32\svchost.exe", 500),
            new(1002, @"C:\Program Files\Google\Chrome\Application\chrome.exe", 1000),
            new(1003, @"C:\Program Files\Discord\Discord.exe", 1000),
            new(1004, @"C:\Games\SampleGame\Game00.exe", 1000),
        };

        _readOperations = new RoutineReadOperations(playback => playback ? activeOutputs : activeInputs)
        {
            UtcNow = () => utcNow,
            GetDefaultDevice = playback => playback ? activeOutputs[0] : activeInputs[0],
            IsApplicationRunning = target => RoutineApplicationRouting.GetApplicationPresence(target, runningProcessSnapshots),
            GetConnectedNetworks = () => connectedNetworks,
        };

        const string systemTimeZoneId = "Eastern Standard Time";
        var weekdayWindow = new RoutineTimeWindow
        {
            Start = new TimeOnly(8, 0),
            End = new TimeOnly(22, 0),
            Days = [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday],
            TimeZoneId = systemTimeZoneId,
        };
        var nightWindow = new RoutineTimeWindow
        {
            Start = new TimeOnly(22, 0),
            End = new TimeOnly(6, 0),
            Days = [DayOfWeek.Monday, DayOfWeek.Tuesday, DayOfWeek.Wednesday, DayOfWeek.Thursday, DayOfWeek.Friday],
            TimeZoneId = systemTimeZoneId,
        };

        for (int i = 0; i < RoutineCount; i++)
        {
            bool packaged = (i % 5) == 4;
            string triggerTarget = packaged
                ? $"Vendor.PackagedApp{i:D2}_8wekyb3d8bbwe!App"
                : $@"C:\Games\SampleGame\Game{i:D2}.exe";

            _watchedRoutines.Add(new AudioRoutine
            {
                Id = $"routine-{i:D3}",
                Name = $"Routine {i:D3}",
                Enabled = true,
                TriggerKind = RoutineTriggerKind.Application,
                TriggerAppPath = triggerTarget,
                OutputDeviceId = activeOutputs[i % activeOutputs.Count].Id,
                OutputDeviceName = activeOutputs[i % activeOutputs.Count].Name,
                RouteToApplication = (i % 2) == 0,
            });

            bool shouldPass = (i % 3) != 2;
            bool useStableIdFallback = (i % 4) == 1;
            _conditions[i] = new RoutineConditions
            {
                TimeWindow = shouldPass ? weekdayWindow : nightWindow,
                Device = new RoutineDeviceReference
                {
                    Id = useStableIdFallback ? "{0.0.0.00000000}.{99999999-9999-9999-9999-999999999999}" : activeOutputs[0].Id,
                    Name = activeOutputs[0].Name,
                    StableId = activeOutputs[0].StableId,
                    Playback = true,
                },
                DeviceAvailable = true,
                DeviceMustBeDefault = (i % 2) == 0,
                ApplicationPath = @"C:\Program Files\Discord\Discord.exe",
                ApplicationStateRequired = true,
                ConnectedNetwork = "HomeWiFi-5G",
                NetworkMustBeConnected = true,
            };
        }

        _launchBurst = new RoutineProcessSnapshot[LaunchBurstLength];
        for (int i = 0; i < LaunchBurstLength; i++)
        {
            _launchBurst[i] = (i & 3) switch
            {
                0 => new RoutineProcessSnapshot(10_000 + i, $@"C:\Games\SampleGame\Game{(((i / 4) * 5) % RoutineCount):D2}.exe", 1000),
                1 => new RoutineProcessSnapshot(10_000 + i, @"C:\Windows\System32\svchost.exe", 500),
                2 => new RoutineProcessSnapshot(10_000 + i, @"C:\Program Files\WindowsApps\App\Host.exe", 1000, AppUserModelId: "Vendor.PackagedApp04_8wekyb3d8bbwe!App"),
                _ => new RoutineProcessSnapshot(10_000 + i, $@"C:\Users\User\AppData\Local\Temp\worker{i}.exe", 2000),
            };
        }
    }

    [Benchmark(OperationsPerInvoke = LaunchBurstLength)]
    public int MatchProcessLaunchBurst()
    {
        int totalMatches = 0;
        for (int i = 0; i < _launchBurst.Length; i++)
        {
            totalMatches += RoutineApplicationRouting.EvaluateRoutineAppStartMatchesForProcess(_watchedRoutines, _launchBurst[i]).Count;
        }

        return totalMatches;
    }

    [Benchmark]
    public int EvaluateRoutineConditions()
    {
        int passed = 0;
        RoutineConditions[] conditions = _conditions;
        for (int i = 0; i < conditions.Length; i++)
        {
            if (RoutineConditionEvaluator.Evaluate(conditions[i], _readOperations, CancellationToken.None) == null)
            {
                passed++;
            }
        }

        return passed;
    }

    internal static void ValidateCases()
    {
        foreach (int count in new[] { 10, 50, 100 })
        {
            var benchmark = new RoutineHotPathBenchmarks { RoutineCount = count };
            benchmark.SetUp();

            int matches = benchmark.MatchProcessLaunchBurst();
            int passed = benchmark.EvaluateRoutineConditions();
            int expectedPassed = count - (count / 3);
            if (matches != 8 || passed != expectedPassed)
            {
                throw new InvalidOperationException(
                    $"Routine hot-path benchmark fixture validation failed for {count} routines: matches={matches} passed={passed} expectedPassed={expectedPassed}.");
            }
        }
    }
}
