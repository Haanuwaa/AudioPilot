# AudioPilot performance

AudioPilot can start in the tray without opening the mixer. If you're checking memory, compare
a fresh tray launch with another fresh launch. Opening the main window loads additional UI resources,
some of which stay resident after the window closes.

The December 18–26, 2026 measurements come from one PC running AudioPilot 1.0.0 Release x64,
.NET 11.0.1 and Windows 11 build 26300 on an AMD Ryzen 7 5700X (8 cores, 16 logical processors).
Workload, drivers and power settings can change the results. CI has no timing thresholds for them.
The [December 22 mixer comparison](#december-22-mixer-comparison) uses a separate set of runs.

Background activity, including a game, may have overlapped the December 20 full run. A separate
11-case repeat started with 1.5% system CPU usage averaged over six seconds. Decoding the same
256 KiB ASCII message took 57.65 µs in the full run and 41.07 µs in the repeat. The tests cannot
isolate the cause of the timing difference. The mixer and export allocation results below were
consistent across both runs.

## Memory

**How much RAM does AudioPilot use on its own?** Start with the private working set.
A total working set around 200 MiB after opening the mixer includes shared pages.

| Counter | What Windows counts |
| --- | --- |
| Private working set | Pages in RAM exclusive to this process |
| Total working set | Resident pages, including private pages and pages that can be shared |
| Private committed memory | Private memory backed by Windows, including pages that may be outside RAM |

The counters overlap. Adding them together double-counts memory. See Microsoft's
[working set overview](https://learn.microsoft.com/en-us/windows/win32/memory/working-set) and
[process counter definitions](https://learn.microsoft.com/en-us/windows/win32/api/psapi/ns-psapi-process_memory_counters_ex2).

### Fresh tray launch

Two new processes started in the tray using `-startup` and isolated settings. The main window
stayed closed. Each run used normal Info logging, no configured shortcuts or routines and no speech
analysis. Sampling began ten seconds after launch and ran once per second for one minute.

| Run | Private working set | Total working set | Private committed memory |
| --- | ---: | ---: | ---: |
| 1 | 40.4–41.4 MiB | 140.3–141.2 MiB | 69.6–70.2 MiB |
| 2 | 40.5–41.5 MiB | 140.4–141.3 MiB | 69.8–70.4 MiB |

Average CPU stayed below 0.01% of total processor capacity in both runs. One 60-second run
recorded no change in the process CPU counter. Small amounts of work can fall below its resolution.

To check an already running instance, leave it in the tray and run the command below.
Pass `-TargetProcessId` if several instances are running. The profiler samples from another process.

```powershell
./scripts/profile-runtime.ps1 -DurationSeconds 60 -SampleIntervalSeconds 1
```

In the CSV, `PrivateWorkingSetMiB` is blank when Windows cannot provide the extended counter.
`PrivateMemoryMiB` is private commit. A change in either value can reflect runtime caches or garbage
collection. To investigate growth, repeat the same actions and compare settled samples over several cycles.

### After using the main window

The earlier December 19 run used an isolated profile with trace
logging, no configured shortcuts or routines, no speech analysis and eight playback sessions.
After five show, refresh and hide cycles, the same process spent a minute in each state.
Sampling started five seconds after each transition and ran once per second.

| State | Average CPU, whole PC capacity | Working set | Private committed memory |
| --- | ---: | ---: | ---: |
| Tray after use | 0.0553% | 203.4–208.3 MiB | 112.9–113.6 MiB |
| Main window open, idle | 0.0033% | 202.3–212.2 MiB | 107.2–117.2 MiB |

CPU is elapsed process CPU time divided by elapsed wall time and logical processor count. Brief wakeups
can dominate a short average. This earlier run did not record the private working set.
The two setups differ in logging, active sessions and window history. Subtracting the fresh tray
numbers would not isolate the memory cost of opening the mixer.

### Main window on an isolated desktop

A separate instrumented run sampled the same process before opening the main window,
six seconds after showing the output mixer and about twelve seconds after hiding it.
The private column gives a better estimate of the RAM exclusive to AudioPilot.

| State | Private working set | Total working set |
| --- | ---: | ---: |
| Tray before first use | 42.4 MiB | 142.2 MiB |
| Output mixer open | 73.3 MiB | 205.6 MiB |
| Back in the tray | 73.1 MiB | 207.3 MiB |

Hiding keeps the main window available for reuse. A separate test of 30 show and hide cycles
reused a single window. Quick Mixer and the device picker close instead. After 30 launches of
each, a collection check found no surviving panel windows.

This run used normal Info logging, a temporary profile and a separate Windows desktop without
Explorer. The test build simulated tray registration so the missing taskbar would not force the
window open at startup. These three readings preceded any forced garbage collection.
An idle control also varied over time, so small differences between snapshots are inconclusive.

## Mixer refresh and device switching

The main mixer completed 11 refreshes in 13.8 to 82.8 ms (median 66.3 ms). This covers session discovery,
comparison and UI updates. It excludes startup and display presentation. To repeat the desktop test,
leave the window untouched while the
[smoke scenario](DEVELOPER_GUIDE.md#full-application-smoke-and-performance-trends) runs.

```powershell
./scripts/test-application-smoke.ps1 -Iterations 1 -Cycles 5 -ProfileSeconds 60 -AllowDesktopInteraction
```

The script writes `tray.csv` and `visible.csv` in the report folder. Profiling adds one extra show and
hide on the last iteration. Omit `-ProfileSeconds` for timing comparisons.

A separate live test alternated headphones and a monitor output five times each with AudioPilot running.
Each measurement started before launching the CLI and ended on its successful exit. All three playback
roles were checked independently after each command, outside the timer. The median was 140.4 ms
(range 100.2 to 300.6 ms, including the first switch). Both devices were connected. Level and mute
preservation were disabled in the test profile. The original roles, levels and mute states were verified
afterward. This measures command completion, excluding Bluetooth reconnection and audible handoff.
The smoke script never switches devices.

## Component measurements

| Scenario | Median | 95th percentile | What was measured |
| --- | ---: | ---: | --- |
| Command round trip | 0.329 ms | 0.394 ms | 500 calls to a warmed, same-process named-pipe peer after 20 warmups |
| CLI launch to exit | 32.67 ms | 35.43 ms | 30 fresh framework-dependent `AudioPilot.Cli.exe status --json` processes after 3 warmups |
| Quick Mixer open and layout | 50.1 to 77.5 ms | 59.2 to 85.5 ms | 24 offscreen cases, 5 timed opens per case per run after warmup |
| Quick Mixer meter display | 0.005 to 0.051 ms | 0.006 to 0.060 ms | 100 warmed updates per case per run, including layout |
| Windows audio meter read | 1.010 ms | 1.212 ms | 25 live sources, 60 Hz requested, 273 observed frames in 5 seconds |

The table shows the December 19 run. Both command tests use a synthetic peer and exclude real
status collection. The launch test includes process startup and shutdown with normal OS caching.
Repeating the command tests on December 20 gave a median of 0.330 ms for a round trip and 24.68 ms
for CLI launch to exit. The variation between launches is a reason to compare multiple runs with
the same packaging and machine load before attributing a difference to code.

Quick Mixer ranges cover the individual case results across two runs with playback and recording, both
themes, English and Spanish, and 8, 64 and 256 simulated apps. The 95th percentile of five opens is
sensitive to a single slow sample. The 460 by 500 viewport created six visible rows in every case.

![Quick Mixer opening times overlap across all three app counts](images/quick-mixer-layout.svg)

Each row groups 16 case medians by app count
(2 runs × 2 themes × 2 languages × 2 mixer modes). The middle value is the median of those medians.
The overlapping ranges show why small differences between list sizes are inconclusive.

| Simulated apps | Lowest case median | Middle | Highest case median |
| ---: | ---: | ---: | ---: |
| 8 | 54.4 ms | 62.0 ms | 65.7 ms |
| 64 | 50.1 ms | 61.7 ms | 68.0 ms |
| 256 | 56.6 ms | 64.3 ms | 77.5 ms |

The two runs recorded no UI-thread allocations during 4,800 warmed meter updates. After the dispatcher
drained and garbage collection ran, none of the 146 closed windows per run remained reachable.
This checks window retention only.
The test excludes hardware enumeration, icon extraction, GPU presentation and cold process startup.

For live metering at 60 Hz, the first read took 11.03 ms. The table reports subsequent reads.
Median worker allocation was 1,128 bytes per steady read.
No frames failed or returned incomplete or truncated data. The handle count was 306 before and after 20 reopen
cycles. Source counts and drivers can change these results.

On December 24, the same five-second check at a requested 60 Hz saw 53 sources
(25 endpoints and 28 sessions), up from 25 (9 endpoints and 16 sessions) on December 19.
Across 253 frames, the median read after the first was 2.385 ms and the 95th percentile was
2.619 ms. Median steady worker allocation was 2,248 bytes per read. All frames were complete.
Each read creates a snapshot with one entry per source. Compare runs with similar device and
session counts before attributing a change in time or allocation to a code change.

### Repeated meter discovery

On December 26, a separate stress test reopened both meter modes 12,000 times in about five
minutes. It used the Windows backend with the same 25 endpoints and 28 sessions throughout.
Each cycle waited for a complete reading, released both modes and waited for the backend to
close. This isolates discovery and cleanup. It excludes window construction and rendering.

| Checkpoint | Process private commit | Private working set | Managed memory estimate |
| --- | ---: | ---: | ---: |
| After 40 warmup cycles and collection | 18.68 MiB | 16.02 MiB | 0.78 MiB |
| After 6,000 measured cycles | 87.33 MiB | 83.80 MiB | 56.36 MiB |
| After 12,000 measured cycles | 139.85 MiB | 135.89 MiB | 90.70 MiB |
| After two diagnostic cleanup passes | 49.40 MiB | 45.59 MiB | 0.78 MiB |

Each diagnostic pass collected garbage, waited for finalizers and collected again. The passes
were 500 ms apart. The runtime still held 26.17 MiB more committed GC capacity than at baseline.
The counters cannot identify every remaining native allocation. AudioPilot itself does not
force these collections when the mixer closes.

After 35 seconds hidden and another collection, the same process kept both meters open for
five minutes. Private RAM ranged from 44.78 to 45.94 MiB at five-second intervals over
15,817 additional reads. This measures continuous use in an already warmed process.

### December 22 mixer comparison

This repeat compared the December 20 baseline (`76e4a11`) with a December 22 local build on the
same PC. Each build ran twice in fresh processes, in the order local, baseline, baseline, local.
System CPU usage averaged 1.54% in the five seconds before the first run.

| Work measured | Baseline | Dec 22 build |
| --- | ---: | ---: |
| Quick Mixer output, construction and layout | 52.11 ms | 47.69 ms |
| Quick Mixer input, construction and layout | 53.60 ms | 48.96 ms |
| Main mixer output, scrollbar jump | 10.02 ms | 7.55 ms |
| Main mixer input, scrollbar jump | 7.21 ms | 6.66 ms |
| Quick Mixer output, scrollbar jump | 5.69 ms | 4.87 ms |
| Quick Mixer input, scrollbar jump | 4.39 ms | 4.61 ms |

**The Quick Mixer layouts did different amounts of work.** At 460 × 500 device-independent pixels,
the baseline created six app rows and the newer layout created five. Output construction and
layout allocated 4.52 MB and 3.97 MB respectively on the UI thread. Input allocated 4.66 MB and
4.10 MB. The row count can explain part of the difference. The main mixer created 15 rows in both
builds for the scrollbar cases. With only two runs per build, small differences such as the
0.22 ms increase for Quick Mixer input are inconclusive.

The table averages the two run medians for each build. Each run took the median of the case medians
across both themes and English and Spanish. Construction used 8, 64 and 256 simulated apps with
one warmup and five timed rounds. Scrollbar jumps used 256 apps, two warmups and six timed jumps.
The current `surface-ui` probe warms up all eight interior positions and measures three complete sweeps
(24 jumps per case). Compare builds using the same probe. The earlier six-sample measurements omitted
the first two positions from the timed result.

These offscreen tests exclude audio discovery, icon extraction, GPU presentation and process startup.
They cannot predict the delay from a tray click to the first visible frame.

After dispatcher drain and forced collection, none of the 292 closed Quick Mixer windows in the two
newer runs remained reachable. This check covers those windows only.

### Mixer operations

With 100 simulated sessions, changing the selected group's volume took a mean of 10.94 µs
on December 19 and 5.49 µs on December 20. Managed allocations per operation fell from
18,200 to 3,128 bytes. Applying an unchanged session snapshot went from 42.65 to 36.43 µs
and from 5,944 to 2,016 bytes. These tests measure mixer logic without Windows audio writes
or rendering. The separate Quick Mixer measurements above include layout.

### Speech detection and support bundles

On December 19 the speech detector took a mean of 46.9 µs per 32 ms tone frame, or 11.6 µs for digital silence.
The queue, detector and gate together took 49.3 µs per operation. All three measured zero managed
bytes allocated per operation after warmup. These component tests exclude capture, model startup,
native memory and the rest of the application.

The December 20 rerun measured redaction with reusable buffers against the December 19 baseline.
The fixture exports synthetic current and backup logs and checks for incomplete exports and
unredacted test markers. File caches were not flushed. Each date represents one full run on the same PC.

| Synthetic logs | Mean export time, Dec 19 | Mean export time, Dec 20 | Managed allocations, Dec 19 | Managed allocations, Dec 20 |
| --- | --- | --- | --- | --- |
| 1 MiB | 21.1 ms | 19.3 ms | 3.26 MiB | 784 KiB |
| 10 MiB | 144 ms | 134 ms | 27.08 MiB | 789 KiB |
| 50 MiB | 678 ms | 640 ms | 132.38 MiB | 813 KiB |

Allocations count all managed memory allocated during one export. Short-lived buffers can be
collected or reused. For the 50 MiB case, the benchmark process peaked at 76 MiB and 71 MiB
total working set respectively, including setup and validation. Actual costs depend on log contents,
line lengths, disk activity and how much of the input is already cached.

## Reproduce the component tests

Run the following separately on an idle Windows machine. The final command reads live Windows peak meters
and compares volume, mute and default devices before and after. It does not open a recording stream.

```powershell
pwsh ./scripts/benchmark.ps1 -Mode Transport
pwsh ./scripts/benchmark.ps1 -Mode Startup -BuildCliFixture
dotnet restore AudioPilot.Benchmarks/AudioPilot.Benchmarks.csproj --locked-mode
dotnet build AudioPilot.Benchmarks/AudioPilot.Benchmarks.csproj -c Release --no-restore
$bench = 'AudioPilot.Benchmarks/bin/Release/net11.0-windows10.0.19041.0/AudioPilot.Benchmarks.dll'
dotnet $bench verify-app
dotnet $bench quick-mixer-ui artifacts/benchmarks/quick-mixer/local
dotnet $bench surface-ui artifacts/benchmarks/surfaces/local
dotnet $bench metering artifacts/benchmarks/metering/local 5
```

The standard `metering` probe runs 20 dual-mode reopens. In `metering.json`, compare the warm
`Before` readings with `Reopen.AfterStopAndCollection`. The immediate `After` readings include
objects awaiting collection. The GC commit figure reflects the last collection. Both diagnostic
collections are outside the timed loop. The longer stress test above used a separate harness.

## Compare runs

For the full set of BenchmarkDotNet cases plus CLI startup and transport, run
`pwsh ./scripts/benchmark.ps1 -Mode All -BuildCliFixture`. The offscreen and Windows meter probes
above are separate. See the [benchmark script guide](../scripts/README.md) for filters and shorter runs.

- Keep build configuration, architecture, runtime, inputs and power settings the same. Close other
  workloads and repeat noisy cases. Compare short runs separately from full runs.
- Report allocation per operation separately from retained memory. A million bytes allocated and
  promptly collected have a different effect from a million bytes kept alive every cycle.
- Compare latency at the same boundary. A pipe round trip, a CLI launch and a physical output
  switch exercise different work. A percentile across five samples is especially sensitive to outliers.
- Use the [focused CI scenarios](DEVELOPER_GUIDE.md#full-application-smoke-and-performance-trends)
  to investigate changes over time. Coverage and broad test runs are useful for correctness checks
  but can affect timing and memory measurements.
