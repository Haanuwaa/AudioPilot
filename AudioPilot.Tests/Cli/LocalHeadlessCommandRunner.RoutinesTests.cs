using System.Runtime.InteropServices;
using System.Text.Json.Nodes;
using AudioPilot.Cli;
using AudioPilot.CliHost;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Tests.TestDoubles;
using NRole = NAudio.CoreAudioApi.Role;

namespace AudioPilot.Tests.Cli;

public sealed partial class LocalHeadlessCommandRunnerTests
{
    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task MixedVolumeOutcomeIsReportedAsPartialInHeadlessExecution(bool json)
    {
        using var scope = new HeadlessRunnerScope(new Settings
        {
            Routines = new()
            {
                Items = [new()
        { Id = "mixed", MasterVolumePercent = 20, MicVolumePercent = 40 }]
            }
        },
            audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(GetDefaultPlaybackMute: () => false, GetDefaultCaptureMute: () => false,
                TrySetPlaybackVolume: percent => (false, percent, false), TrySetCaptureVolume: percent => (true, percent, false)));
        var result = await scope.Runner.ExecuteAsync(new CliCommand { Action = CliAction.RoutineRun, Key = "mixed", JsonOutput = json });
        Assert.Equal(3, result.ExitCode);
        if (json)
        {
            JsonObject root = JsonNode.Parse(result.Output!)!.AsObject();
            Assert.False(root["ok"]!.GetValue<bool>());
            Assert.Equal("routine-run-failed", root["error"]!["code"]!.GetValue<string>());
            JsonNode details = root["data"]!;
            Assert.True(details["partialFailure"]!.GetValue<bool>());
            Assert.True(details["micVolumeSucceeded"]!.GetValue<bool>());
            Assert.False(details["masterVolumeSucceeded"]!.GetValue<bool>());
        }
        else Assert.Contains("Partial result: succeeded microphone volume; failed master volume.", result.Output!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task UncertainApplicationStateDoesNotInitializeHeadlessAudioOrClaimTheAppIsAbsent()
    {
        using var workspace = new Helpers.TestSettingsWorkspace(nameof(LocalHeadlessCommandRunnerTests));
        var settingsService = new SettingsService(workspace.PrimaryDir, workspace.FallbackDir);
        settingsService.SaveSettings(new Settings
        {
            Routines = new()
            {
                Items = [new()
        { Id = "unknown", RouteToApplication = true, TargetAppPath = @"C:\Apps\Player.exe", OutputDeviceId = "out" }]
            }
        });
        var provider = new FakeRoutineProcessSnapshotProvider();
        provider.CaptureAllSnapshots.Add(new(42, string.Empty, ProcessName: "Player", IdentityUnavailable: true));
        using var runner = new LocalHeadlessCommandRunner(new LocalHeadlessCommandRunner.RuntimeServiceFactories(
            CreateSettingsService: () => settingsService, CreateRoutineProcessSnapshotProvider: () => provider,
            CreateAudioService: () => throw new InvalidOperationException("Audio must not be initialized.")));
        var result = await runner.RunRoutineAsync("unknown", jsonOutput: true, redactOutput: false);
        Assert.Equal(3, result.ExitCode);
        JsonObject root = JsonNode.Parse(result.Output!)!.AsObject();
        Assert.False(root["ok"]!.GetValue<bool>());
        Assert.Equal(CliRoutineExecutionPolicy.TargetAppUnavailableCode, root["error"]!["code"]!.GetValue<string>());
        var entries = JsonNode.Parse(runner.GetDiagnosticsHistory(true, 10, "routine", false))!["data"]!["entries"]!.AsArray();
        Assert.Equal(CliRoutineExecutionPolicy.TargetAppUnavailableCode, Assert.Single(entries)!["diagCode"]!.GetValue<string>());
    }

    [Theory]
    [InlineData(true, true, true)]
    [InlineData(true, false, true)]
    [InlineData(false, true, true)]
    [InlineData(false, false, true)]
    [InlineData(true, true, false)]
    [InlineData(true, false, false)]
    [InlineData(false, true, false)]
    [InlineData(false, false, false)]
    public void ImportFailure_HonorsRedactionForUnknownProperties(bool routineImport, bool jsonOutput, bool redactOutput)
    {
        using var scope = new HeadlessRunnerScope(new Settings());
        string path = Path.Combine(Path.GetTempPath(), $"AudioPilot-privacy-{Guid.NewGuid():N}.json");
        try
        {
            File.WriteAllText(path, routineImport ? "{\"Routines\": [], \"PrivateProperty\": true}" : "{\"PrivateProperty\": true}");
            string output;
            if (routineImport)
            {
                CliExecutionResult result = scope.Runner.ImportRoutines(path, false, true, jsonOutput, redactOutput);
                Assert.NotEqual(0, result.ExitCode);
                Assert.NotNull(result.Output);
                output = result.Output;
            }
            else
            {
                var (Success, Output) = scope.Runner.ImportConfig(path, false, true, jsonOutput, redactOutput);
                Assert.False(Success);
                output = Output;
            }
            Assert.Equal(!redactOutput, output.Contains("PrivateProperty", StringComparison.Ordinal));
            Assert.Contains("unsupported", output, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(false, true)]
    [InlineData(true, false)]
    [InlineData(false, false)]
    public void RoutineMutationError_HonorsRedaction(bool jsonOutput, bool redactOutput)
    {
        using var scope = new HeadlessRunnerScope(new Settings());
        CliExecutionResult result = scope.Runner.DeleteRoutine("Owner's Private Routine", jsonOutput, redactOutput);
        Assert.NotEqual(0, result.ExitCode);
        if (redactOutput)
            Assert.DoesNotContain("Private", result.Output, StringComparison.Ordinal);
        else
            Assert.Contains("Private", result.Output, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task RoutineCommunicationsFailure_IdentifiesFailedFlow(bool playback)
    {
        using var scope = new HeadlessRunnerScope(new Settings
        {
            DeviceSwitching = new() { BluetoothReconnectEnabled = false },
            Routines = new()
            {
                Items = [new()
            {
                Id = "calls", Name = "Calls",
                CommunicationsOutput = playback ? new() { Id = "out" } : null,
                CommunicationsInput = playback ? null : new() { Id = "in", Playback = false },
            }]
            },
        }, audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
            GetDefaultPlaybackMute: () => false, GetDefaultCaptureMute: () => false,
            SwitchAudioDeviceAsync: (_, _, _, _, _, _) => (false, null),
            SwitchInputDeviceToAsync: (_, _, _) => (false, null)));
        var result = await scope.Runner.ExecuteAsync(new CliCommand { Action = CliAction.RoutineRun, Key = "calls" });
        Assert.Equal(3, result.ExitCode);
        Assert.Contains(playback ? "communications-output" : "communications-input", result.Output);
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task DefaultRequirementsUseTheSameInjectedEndpointsForCheckAndRun(bool matches)
    {
        int writes = 0;
        var routine = new AudioRoutine
        {
            Id = "studio",
            Name = "Studio",
            MasterVolumePercent = 30,
            Conditions = new()
            {
                Device = new() { Id = "speakers" },
                DeviceMustBeDefault = true,
                SecondDevice = new() { Id = "mic", Playback = false },
                SecondDeviceMustBeDefault = true,
            },
        };
        using var scope = new HeadlessRunnerScope(new Settings { Routines = new() { Items = [routine] } },
            audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
                GetDefaultPlaybackMute: () => false, GetDefaultCaptureMute: () => false,
                GetActiveOutputDeviceInfos: () => [new() { Id = "speakers" }],
                GetActiveInputDeviceInfos: () => [new() { Id = "mic" }, new() { Id = "other" }],
                GetCurrentOutputDeviceId: () => "speakers", GetCurrentInputDeviceId: () => matches ? "mic" : "other",
                TrySetPlaybackVolume: percent => { writes++; return (true, percent, false); }));

        var preview = await scope.Runner.CheckRoutineAsync(routine.Id, jsonOutput: true, redactOutput: false);
        Assert.Equal(matches ? 0 : 5, preview.ExitCode);
        Assert.Equal(0, writes);
        var run = await scope.Runner.RunRoutineAsync(routine.Id, jsonOutput: true, redactOutput: false);
        Assert.Equal(preview.ExitCode, run.ExitCode);
        Assert.Equal(matches ? 1 : 0, writes);
    }

    [Fact]
    public async Task InjectedInventoryCannotProveSilenceOrAbsenceByQueryingRealHardware()
    {
        using var workspace = new Helpers.TestSettingsWorkspace(nameof(LocalHeadlessCommandRunnerTests));
        var settingsService = new SettingsService(workspace.PrimaryDir, workspace.FallbackDir);
        var routine = new AudioRoutine
        {
            Id = "quiet",
            Name = "Quiet",
            OutputDeviceId = "speakers",
            Conditions = new()
            {
                Device = new() { Id = "missing", Playback = false },
                DeviceAvailable = false,
                Activity = new() { Playback = true },
                ActivityRequired = false,
            },
        };
        settingsService.SaveSettings(new Settings { Routines = new() { Items = [routine] } });
        int audioRequests = 0;
        using var runner = new LocalHeadlessCommandRunner(
            new LocalHeadlessCommandRunner.RuntimeServiceFactories(
                CreateSettingsService: () => settingsService,
                CreateAudioService: () => { audioRequests++; throw new InvalidOperationException("Unexpected audio request."); }),
            new LocalHeadlessCommandRunner.AudioOverrides(GetActiveOutputDeviceInfos: () => [new() { Id = "speakers" }]));

        var result = await runner.CheckRoutineAsync(routine.Id, jsonOutput: true, redactOutput: false);
        Assert.Equal(3, result.ExitCode);
        var checks = JsonNode.Parse(result.Output!)!["data"]!["checks"]!.AsArray();
        Assert.Equal(2, checks.Count(check => check!["code"]!.GetValue<string>() == "routine-condition-unavailable"));
        Assert.Equal(0, audioRequests);
    }

    [Fact]
    public async Task RoutineConditionFailure_ReturnsPreconditionCodeWithoutVolumeWrites()
    {
        int writes = 0;
        using var scope = new HeadlessRunnerScope(new Settings
        {
            Routines = new RoutinesSettings
            {
                Items = [new()
            { Id = "conditional", Name = "Conditional", MasterVolumePercent = 30,
                Conditions = new() { Device = new() { Id = "missing", Playback = false } } }]
            }
        },
            audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
                GetDefaultPlaybackMute: () => false, GetDefaultCaptureMute: () => false,
                GetActiveInputDeviceInfos: () => [],
                TrySetPlaybackVolume: _ => { writes++; return (true, 30, false); }));
        var result = await scope.Runner.ExecuteAsync(new CliCommand { Action = CliAction.RoutineRun, Key = "conditional", JsonOutput = true });
        Assert.Equal(5, result.ExitCode);
        Assert.Contains("routine-condition-device-unavailable", result.Output);
        Assert.Equal(0, writes);
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task ExecuteAsync_RoutineRun_AppliesVolumeOnlyRoutine_AndReportsFailure(bool playback, bool applySuccess)
    {
        int writes = 0;
        (bool Success, float Percent, bool Muted) Apply(float percent)
        {
            writes++;
            Assert.Equal(35f, percent);
            return (applySuccess, percent, false);
        }
        using var scope = new HeadlessRunnerScope(new Settings
        {
            Routines = new RoutinesSettings
            {
                Items = [new AudioRoutine
                {
                    Id = "volume-only", Name = "Quiet", Enabled = true,
                    MasterVolumePercent = playback ? 35 : null,
                    MicVolumePercent = playback ? null : 35,
                }]
            }
        }, audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
            GetDefaultPlaybackMute: () => false, GetDefaultCaptureMute: () => false,
            TrySetPlaybackVolume: Apply, TrySetCaptureVolume: Apply));

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand { Action = CliAction.RoutineRun, Key = "Quiet" });

        Assert.Equal(1, writes);
        Assert.Equal(applySuccess ? 0 : 3, result.ExitCode);
        if (!applySuccess)
            Assert.Contains(playback ? "Master volume could not be applied." : "Microphone volume could not be applied.", result.Output, StringComparison.Ordinal);
        JsonNode history = JsonNode.Parse(scope.Runner.GetDiagnosticsHistory(jsonOutput: true, limit: 1, type: "routine", redactOutput: false))!;
        JsonNode entry = Assert.Single(history["data"]!["entries"]!.AsArray())!;
        Assert.Equal(applySuccess, entry["success"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData(true, true)]
    [InlineData(true, false)]
    [InlineData(false, true)]
    [InlineData(false, false)]
    public async Task ExecuteAsync_RoutineRun_AssignsAllRoles_WhenDefaultMissingOrOnlyOneRoleMatches(bool output, bool missingDefault)
    {
        const string targetId = "routine-role-target";
        NRole[] roles = [NRole.Console, NRole.Multimedia, NRole.Communications];
        var assignments = roles.ToDictionary(role => role, role =>
            missingDefault ? null : role == NRole.Multimedia ? targetId : $"old-{role}");
        var appliedRoles = new List<NRole>();
        string? ReadDefault(NRole role) => assignments[role]
            ?? throw new COMException("No default endpoint", unchecked((int)0x80070490));
        void ApplyRole(string target, NRole role)
        {
            appliedRoles.Add(role);
            assignments[role] = target;
        }
        (bool Success, string? DeviceName) SwitchRoles(string target, string? opId)
        {
            Assert.Equal(targetId, target);
            Task<bool> operation = output
                ? DeviceRoleSwitchEngine.TrySwitchOutputRolesAsync(target, roles, ApplyRole, ReadDefault,
                    Logger.Instance, opId!, nameof(ExecuteAsync_RoutineRun_AssignsAllRoles_WhenDefaultMissingOrOnlyOneRoleMatches), cancellationToken: TestContext.Current.CancellationToken)
                : DeviceRoleSwitchEngine.TrySwitchInputRolesAsync(target, "Target", roles, ApplyRole, ReadDefault,
                    Logger.Instance, opId!, nameof(ExecuteAsync_RoutineRun_AssignsAllRoles_WhenDefaultMissingOrOnlyOneRoleMatches),
                    emitVerifyRetryWarning: false, traceComRetry: false, cancellationToken: TestContext.Current.CancellationToken);
            return (operation.GetAwaiter().GetResult(), "Target");
        }

        using var scope = new HeadlessRunnerScope(new Settings
        {
            DeviceSwitching = new DeviceSwitchingSettings { BluetoothReconnectEnabled = false, PreserveAudioLevels = false },
            Routines = new RoutinesSettings
            {
                Items = [new AudioRoutine
                {
                    Id = "routine-roles", Name = "Desk", Enabled = true,
                    OutputDeviceId = output ? targetId : string.Empty,
                    InputDeviceId = output ? string.Empty : targetId,
                }]
            }
        }, audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
            GetDefaultPlaybackDeviceSnapshot: () => (assignments[NRole.Multimedia], "Target"),
            GetDefaultPlaybackMute: () => false, GetDefaultCaptureMute: () => false,
            SwitchAudioDeviceAsync: (target, _, _, _, _, opId) => SwitchRoles(target, opId),
            SwitchInputDeviceToAsync: (target, _, opId) => SwitchRoles(target, opId)));

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand { Action = CliAction.RoutineRun, Key = "Desk" });

        Assert.Equal(0, result.ExitCode);
        Assert.Equal(roles, appliedRoles);
        Assert.All(assignments.Values, value => Assert.Equal(targetId, value));
        JsonNode history = JsonNode.Parse(scope.Runner.GetDiagnosticsHistory(jsonOutput: true, limit: 10, type: "routine", redactOutput: false))!;
        JsonNode entry = Assert.Single(history["data"]!["entries"]!.AsArray())!;
        Assert.True(entry[output ? "outputSucceeded" : "inputSucceeded"]!.GetValue<bool>());
    }

    [Theory]
    [InlineData(true)]
    [InlineData(false)]
    public async Task ExecuteAsync_RoutineRun_ReportsSwitchFailure_EvenWhenDetectionRoleAlreadyMatches(bool output)
    {
        int switchCalls = 0;
        (bool Success, string? DeviceName) FailSwitch()
        {
            switchCalls++;
            return (false, null);
        }
        using var scope = new HeadlessRunnerScope(new Settings
        {
            DeviceSwitching = new DeviceSwitchingSettings { BluetoothReconnectEnabled = false },
            Routines = new RoutinesSettings
            {
                Items = [new AudioRoutine
                {
                    Id = "routine-roles", Name = "Desk", Enabled = true,
                    OutputDeviceId = output ? "target" : string.Empty,
                    InputDeviceId = output ? string.Empty : "target",
                }]
            }
        }, audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
            GetDefaultPlaybackDeviceSnapshot: () => ("target", "Target"),
            GetDefaultPlaybackMute: () => false, GetDefaultCaptureMute: () => false,
            SwitchAudioDeviceAsync: (_, _, _, _, _, _) => FailSwitch(),
            SwitchInputDeviceToAsync: (_, _, _) => FailSwitch()));

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand { Action = CliAction.RoutineRun, Key = "Desk" });

        Assert.Equal(1, switchCalls);
        Assert.Equal(3, result.ExitCode);
        Assert.Contains(output ? "Output failure:" : "Input failure:", result.Output, StringComparison.Ordinal);
    }


    [Fact]
    public void FormatRoutineRunResult_TrayOnlyUsesManualTriggerLabel()
    {
        var routine = new AudioRoutine { ShowInTrayMenu = true, MasterVolumePercent = 50 };
        JsonObject root = JsonNode.Parse(CliOutputFormatter.FormatRoutineRunResult(routine, null, null, jsonOutput: true))!.AsObject();
        Assert.Equal("Manual", root["data"]?["triggerMode"]?.GetValue<string>());
        Assert.Equal("Tray menu", root["data"]?["triggerSummary"]?.GetValue<string>());
    }

    [Fact]
    public async Task ExecuteAsync_RoutineExport_WritesJsonFile()
    {
        string exportPath = Path.Combine(Path.GetTempPath(), $"audiopilot-routines-{Guid.NewGuid():N}.json");

        try
        {
            using var scope = new HeadlessRunnerScope(
                new Settings
                {
                    Routines = new RoutinesSettings
                    {
                        Items =
                        [
                            new AudioRoutine
                            {
                                Id = "routine-1",
                                Name = "Desk",
                                OutputDeviceId = "out-1",
                                OutputDeviceName = "Speakers",
                            },
                        ]
                    }
                });

            CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand
            {
                Action = CliAction.RoutineExport,
                Key = exportPath,
                AllowAnyPath = true,
                JsonOutput = true,
            });

            Assert.Equal(0, result.ExitCode);
            Assert.True(File.Exists(exportPath));

            JsonObject parsed = JsonNode.Parse(result.Output!)!.AsObject();
            Assert.True(parsed["data"]?["success"]?.GetValue<bool>());
            Assert.Equal(1, parsed["data"]?["routineCount"]?.GetValue<int>());

            JsonObject exported = JsonNode.Parse(File.ReadAllText(exportPath))!.AsObject();
            Assert.Equal(Settings.CurrentSchemaVersion, exported["SchemaVersion"]?.GetValue<string>());
            Assert.Equal("routine-1", exported["Routines"]?.AsArray().FirstOrDefault()?["Id"]?.GetValue<string>());
        }
        finally
        {
            if (File.Exists(exportPath))
            {
                File.Delete(exportPath);
            }
        }
    }


    [Fact]
    public async Task ExecuteAsync_RoutineRun_WithAmbiguousName_ReturnsPreconditionFailure()
    {
        using var scope = new HeadlessRunnerScope(new Settings
        {
            Routines = new RoutinesSettings
            {
                Items =
            [
                new AudioRoutine
                {
                    Id = "routine-1",
                    Name = "Desk",
                    Enabled = true,
                    OutputDeviceId = "out-1",
                    OutputDeviceName = "Speakers"
                },
                new AudioRoutine
                {
                    Id = "routine-2",
                    Name = "Desk",
                    Enabled = true,
                    OutputDeviceId = "out-2",
                    OutputDeviceName = "Headset"
                }
            ]
            }
        });

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.RoutineRun,
            Key = "Desk",
        });

        Assert.Equal(5, result.ExitCode);
        Assert.Equal("[diag-code:routine-selector-ambiguous] Multiple routines match 'Desk'. Use the routine id instead.", result.Output);
    }


    [Fact]
    public async Task ExecuteAsync_RoutineRun_WhenRoutineDisabled_ReturnsPreconditionFailure()
    {
        using var scope = new HeadlessRunnerScope(new Settings
        {
            Routines = new RoutinesSettings
            {
                Items =
            [
                new AudioRoutine
                {
                    Id = "routine-1",
                    Name = "Desk",
                    Enabled = false,
                    OutputDeviceId = "out-1",
                    OutputDeviceName = "Speakers"
                }
            ]
            }
        });

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.RoutineRun,
            Key = "Desk",
        });

        Assert.Equal(5, result.ExitCode);
        Assert.Equal("[diag-code:routine-disabled] Routine 'Desk' is disabled.", result.Output);
    }


    [Fact]
    public async Task ExecuteAsync_RoutineRun_WhenRoutineHasNoTargets_ReturnsPreconditionFailure()
    {
        using var scope = new HeadlessRunnerScope(new Settings
        {
            Routines = new RoutinesSettings
            {
                Items =
            [
                new AudioRoutine
                {
                    Id = "routine-1",
                    Name = "Desk",
                    Enabled = true
                }
            ]
            }
        });

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.RoutineRun,
            Key = "Desk",
        });

        Assert.Equal(5, result.ExitCode);
        Assert.Equal("[diag-code:routine-has-no-targets] Routine 'Desk' has no configured targets.", result.Output);
    }


    [Fact]
    public async Task ExecuteAsync_RoutineRun_WhenAppStartRoutineTargetNotRunning_ReturnsPreconditionFailure()
    {
        using var scope = new HeadlessRunnerScope(new Settings
        {
            Routines = new RoutinesSettings
            {
                Items =
            [
                new AudioRoutine
                {
                    Id = "routine-1",
                    Name = "Spotify",
                    Enabled = true,
                    OutputDeviceId = "out-1",
                    OutputDeviceName = "Speakers",
                    UsesApplicationTrigger = true,
                    TriggerAppPath = @"C:\DefinitelyMissing\MissingApp.exe",
                    RouteToApplication = true,
                }
            ]
            }
        });

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.RoutineRun,
            Key = "Spotify",
        });

        Assert.Equal(5, result.ExitCode);
        Assert.Equal("[diag-code:routine-target-app-not-running] Routine 'Spotify' requires the target application 'MissingApp' to be running.", result.Output);
    }


    [Fact]
    public async Task ExecuteAsync_RoutineRun_WhenAppStartRoutineTargetNotRunning_JsonIncludesRoutineMetadata()
    {
        using var scope = new HeadlessRunnerScope(new Settings
        {
            Routines = new RoutinesSettings
            {
                Items =
            [
                new AudioRoutine
                {
                    Id = "routine-1",
                    Name = "Spotify",
                    Enabled = true,
                    OutputDeviceId = "out-1",
                    OutputDeviceName = "Speakers",
                    UsesApplicationTrigger = true,
                    TriggerAppPath = @"C:\DefinitelyMissing\MissingApp.exe",
                    RouteToApplication = true,
                }
            ]
            }
        });

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.RoutineRun,
            Key = "Spotify",
            JsonOutput = true,
        });

        Assert.Equal(5, result.ExitCode);
        Assert.NotNull(result.Output);

        JsonObject root = JsonNode.Parse(result.Output!)!.AsObject();
        Assert.False(root["ok"]?.GetValue<bool>());
        Assert.Equal("routine-target-app-not-running", root["error"]?["code"]?.GetValue<string>());
        JsonObject data = Assert.IsType<JsonObject>(root["data"]);
        Assert.Equal("routine-1", data["routineId"]?.GetValue<string>());
        Assert.Equal("Spotify", data["routineName"]?.GetValue<string>());
        Assert.Equal("Application launch", data["triggerMode"]?.GetValue<string>());
        Assert.Equal("MissingApp", data["targetApplicationName"]?.GetValue<string>());
        Assert.True(data["requiresRunningTargetApplication"]?.GetValue<bool>());
    }


    [Fact]
    public async Task ExecuteAsync_RoutineRun_AttemptsInputReconnect_AfterOutputFailure()
    {
        var fakeReconnectService = new FakeBluetoothReconnectService { NextResult = false };
        using var scope = new HeadlessRunnerScope(new Settings
        {
            DeviceSwitching = new DeviceSwitchingSettings
            {
                BluetoothReconnectEnabled = true
            },
            Routines = new RoutinesSettings
            {
                Items =
            [
                new AudioRoutine
                {
                    Id = "routine-1",
                    Name = "Desk",
                    Enabled = true,
                    OutputDeviceId = "missing-output-device",
                    OutputDeviceName = "Bluetooth Headset",
                    InputDeviceId = "missing-input-device",
                    InputDeviceName = "Bluetooth Microphone",
                }
            ]
            }
        }, fakeReconnectService);

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.RoutineRun,
            Key = "Desk",
        });

        Assert.Equal(3, result.ExitCode);
        Assert.Contains("[diag-code:routine-run-failed] Failed to run routine 'Desk'.", result.Output, StringComparison.Ordinal);
        Assert.Contains("Output failure:", result.Output, StringComparison.Ordinal);
        Assert.Contains("Input failure:", result.Output, StringComparison.Ordinal);
        Assert.Equal(2, fakeReconnectService.Calls);
        Assert.Equal(["output", "input"], fakeReconnectService.Kinds);
    }


    [Fact]
    public async Task ExecuteAsync_RoutineRun_IncludesOutputExceptionFailureDetail()
    {
        using var scope = new HeadlessRunnerScope(
            new Settings
            {
                Routines = new RoutinesSettings
                {
                    Items =
                    [
                        new AudioRoutine
                        {
                            Id = "routine-1",
                            Name = "Desk",
                            Enabled = true,
                            OutputDeviceId = "out-2",
                            OutputDeviceName = "Headset"
                        }
                    ]
                }
            },
            audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
                GetDefaultPlaybackDeviceSnapshot: static () => ("out-1", "Speakers"),
                SwitchAudioDeviceAsync: static (_, _, _, _, _, _) => throw new InvalidOperationException("boom")));

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.RoutineRun,
            Key = "Desk",
        });

        Assert.Equal(3, result.ExitCode);
        Assert.Equal("[diag-code:routine-run-failed] Failed to run routine 'Desk'. Output failure: Output switch threw InvalidOperationException.", result.Output);
    }


    [Fact]
    public async Task ExecuteAsync_RoutineRun_IncludesInputExceptionFailureDetail()
    {
        using var scope = new HeadlessRunnerScope(
            new Settings
            {
                Routines = new RoutinesSettings
                {
                    Items =
                    [
                        new AudioRoutine
                        {
                            Id = "routine-1",
                            Name = "Desk",
                            Enabled = true,
                            InputDeviceId = "in-2",
                            InputDeviceName = "Microphone"
                        }
                    ]
                }
            },
            audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
                SwitchInputDeviceToAsync: static (_, _, _) => throw new InvalidOperationException("boom")));

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.RoutineRun,
            Key = "Desk",
        });

        Assert.Equal(3, result.ExitCode);
        Assert.Equal("[diag-code:routine-run-failed] Failed to run routine 'Desk'. Input failure: Input switch threw InvalidOperationException.", result.Output);
    }

    [Fact]
    public async Task ExecuteAsync_RoutineRun_PartialFailureHistory_UsesPartialDiagCode()
    {
        using var scope = new HeadlessRunnerScope(
            new Settings
            {
                Routines = new RoutinesSettings
                {
                    Items =
                    [
                        new AudioRoutine
                        {
                            Id = "routine-1",
                            Name = "Desk",
                            Enabled = true,
                            OutputDeviceId = "out-2",
                            OutputDeviceName = "Headset",
                            InputDeviceId = "in-2",
                            InputDeviceName = "Microphone"
                        }
                    ]
                }
            },
            audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
                GetDefaultPlaybackDeviceSnapshot: static () => ("out-1", "Speakers"),
                SwitchAudioDeviceAsync: static (_, _, _, _, _, _) => (true, "Headset"),
                SwitchInputDeviceToAsync: static (_, _, _) => throw new InvalidOperationException("boom")));

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.RoutineRun,
            Key = "Desk",
        });

        Assert.Equal(3, result.ExitCode);

        string historyJson = scope.Runner.GetDiagnosticsHistory(jsonOutput: true, limit: 10, type: "routine", redactOutput: false);
        JsonObject history = JsonNode.Parse(historyJson)!.AsObject();
        JsonNode entry = Assert.IsType<JsonObject>(Assert.Single(Assert.IsType<JsonArray>(history["data"]?["entries"])));
        Assert.Equal("routine-run-partial", entry["diagCode"]?.GetValue<string>());
        Assert.True(entry["outputSucceeded"]?.GetValue<bool>());
        Assert.False(entry["inputSucceeded"]?.GetValue<bool>());
    }


    [Fact]
    public async Task ExecuteAsync_RoutineRun_IncludesPerAppDeferredFailureDetail()
    {
        string currentProcessPath = Environment.ProcessPath ?? throw new InvalidOperationException("Current process path is unavailable.");

        using var scope = new HeadlessRunnerScope(
            new Settings
            {
                Routines = new RoutinesSettings
                {
                    Items =
                    [
                        new AudioRoutine
                        {
                            Id = "routine-1",
                            Name = "Desk",
                            Enabled = true,
                            UsesApplicationTrigger = true,
                            TriggerAppPath = currentProcessPath,
                            RouteToApplication = true,
                            OutputDeviceId = "out-2",
                            OutputDeviceName = "Headset"
                        }
                    ]
                }
            },
            audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
                SwitchApplicationOutputDeviceDetailedAsync: static (_, _, _, _) => new ProcessAudioDeviceSwitchResult(ProcessAudioRoutingResult.DeferredNoAudio, null)));

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.RoutineRun,
            Key = "Desk",
        });

        Assert.Equal(3, result.ExitCode);
        Assert.Equal("[diag-code:routine-run-failed] Failed to run routine 'Desk'. Output failure: Per-app output routing is pending until the application produces audio.", result.Output);
    }


    [Fact]
    public void FormatRoutineError_Json_IncludesPartialSuccessMetadata()
    {
        var routine = new AudioRoutine
        {
            Id = "routine-desk",
            Name = "Desk",
            Enabled = true,
            OutputDeviceId = "out-1",
            OutputDeviceName = "Speakers",
            InputDeviceId = "in-1",
            InputDeviceName = "Microphone",
        };

        string json = CliOutputFormatter.FormatRoutineError(
            3,
            "routine-run-failed",
            "Failed to run routine 'Desk'.",
            jsonOutput: true,
            routine: routine,
            execution: new(false, Output: new(Succeeded: true, DeviceName: "Speakers"), Input: new(Succeeded: false)));

        JsonObject parsed = JsonNode.Parse(json)!.AsObject();
        Assert.False(parsed["ok"]?.GetValue<bool>());
        Assert.Equal("routine-run-failed", parsed["error"]?["code"]?.GetValue<string>());
        JsonNode details = Assert.IsType<JsonObject>(parsed["data"]);
        Assert.True(details["partialFailure"]?.GetValue<bool>());
        Assert.True(details["outputSucceeded"]?.GetValue<bool>());
        Assert.Equal("Speakers", details["appliedOutputDeviceName"]?.GetValue<string>());
        Assert.False(details["inputSucceeded"]?.GetValue<bool>());
        Assert.Null(details["appliedInputDeviceName"]?.GetValue<string>());
    }


    [Fact]
    public void FormatRoutineError_Text_IncludesPartialSuccessMetadata()
    {
        var routine = new AudioRoutine
        {
            Id = "routine-desk",
            Name = "Desk",
            Enabled = true,
            OutputDeviceId = "out-1",
            OutputDeviceName = "Speakers",
            InputDeviceId = "in-1",
            InputDeviceName = "Microphone",
        };

        string text = CliOutputFormatter.FormatRoutineError(
            3,
            "routine-run-failed",
            "Failed to run routine 'Desk'.",
            jsonOutput: false,
            routine: routine,
            execution: new(false, Output: new(Succeeded: true, DeviceName: "Speakers"), Input: new(Succeeded: false)));

        Assert.Equal("[diag-code:routine-run-failed] Failed to run routine 'Desk'. Partial result: succeeded output 'Speakers'; failed input 'Microphone'.", text);
    }


    [Fact]
    public void FormatRoutineError_Json_IncludesFailureDetails()
    {
        var routine = new AudioRoutine
        {
            Id = "routine-desk",
            Name = "Desk",
            Enabled = true,
            OutputDeviceId = "out-1",
            OutputDeviceName = "Speakers",
            InputDeviceId = "in-1",
            InputDeviceName = "Microphone",
        };

        string json = CliOutputFormatter.FormatRoutineError(
            3,
            "routine-run-failed",
            "Failed to run routine 'Desk'.",
            jsonOutput: true,
            routine: routine,
            execution: new(false,
                Output: new(Succeeded: false, FailureDetail: "Per-app output routing is pending until the application produces audio."),
                Input: new(Succeeded: false, FailureDetail: "Input switch threw InvalidOperationException.")));

        JsonObject parsed = JsonNode.Parse(json)!.AsObject();
        Assert.False(parsed["ok"]?.GetValue<bool>());
        Assert.Equal("routine-run-failed", parsed["error"]?["code"]?.GetValue<string>());
        JsonNode details = Assert.IsType<JsonObject>(parsed["data"]);
        Assert.Equal("Per-app output routing is pending until the application produces audio.", details["outputFailureDetail"]?.GetValue<string>());
        Assert.Equal("Input switch threw InvalidOperationException.", details["inputFailureDetail"]?.GetValue<string>());
    }


    [Fact]
    public void FormatRoutineError_Text_IncludesFailureDetails()
    {
        string text = CliOutputFormatter.FormatRoutineError(
            3,
            "routine-run-failed",
            "Failed to run routine 'Desk'.",
            jsonOutput: false,
            execution: new(false,
                Output: new(FailureDetail: "Per-app output routing is pending until the application produces audio."),
                Input: new(FailureDetail: "Input switch threw InvalidOperationException.")));

        Assert.Equal("[diag-code:routine-run-failed] Failed to run routine 'Desk'. Output failure: Per-app output routing is pending until the application produces audio. Input failure: Input switch threw InvalidOperationException.", text);
    }


    [Fact]
    public void FormatRoutineError_Text_Redact_ReplacesSensitiveValues()
    {
        var routine = new AudioRoutine
        {
            Id = "routine-desk",
            Name = "Desk",
            Enabled = true,
            OutputDeviceId = "out-1",
            OutputDeviceName = "Speakers",
            InputDeviceId = "in-1",
            InputDeviceName = "Microphone",
            UsesApplicationTrigger = true,
            TriggerAppPath = @"C:\Apps\Discord\Discord.exe",
        };

        string text = CliOutputFormatter.FormatRoutineError(
            3,
            "routine-run-failed",
            "Failed to run routine 'Desk'.",
            jsonOutput: false,
            routine: routine,
            targetApplicationName: "Discord",
            redactOutput: true,
            execution: new(false, Output: new(Succeeded: true, DeviceName: "Speakers"), Input: new(Succeeded: false)));

        Assert.DoesNotContain("Desk", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Speakers", text, StringComparison.Ordinal);
        Assert.DoesNotContain("Discord", text, StringComparison.Ordinal);
        Assert.Contains("routine[", text);
        Assert.Contains("device[", text);
    }


    [Fact]
    public async Task ExecuteAsync_RoutineListJson_IncludesTriggerMetadata()
    {
        using var scope = new HeadlessRunnerScope(new Settings
        {
            Routines = new RoutinesSettings
            {
                Items =
            [
                new AudioRoutine
                {
                    Id = "routine-discord",
                    Name = "Discord",
                    Enabled = true,
                    OutputDeviceId = "out-1",
                    OutputDeviceName = "Headset",
                    UsesApplicationTrigger = true,
                    TriggerAppPath = @"C:\Apps\Discord\Discord.exe",
                    RouteToApplication = true,
                    ShowInTrayMenu = true,
                },
                new AudioRoutine
                {
                    Id = "routine-discord-alt",
                    Name = "Discord Alt",
                    Enabled = true,
                    OutputDeviceId = "out-2",
                    OutputDeviceName = "Speakers",
                    UsesApplicationTrigger = true,
                    RouteToApplication = true,
                    TriggerAppPath = @"C:\Apps\Discord\Discord.exe",
                }
            ]
            }
        });

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.RoutineList,
            JsonOutput = true,
        });

        Assert.Equal(0, result.ExitCode);
        Assert.NotNull(result.Output);

        JsonObject parsed = JsonNode.Parse(result.Output!)!.AsObject();
        JsonArray routines = Assert.IsType<JsonArray>(parsed["data"]?["routines"]);
        JsonNode routine = Assert.IsType<JsonObject>(routines.Single(static item => string.Equals(item?["id"]?.GetValue<string>(), "routine-discord", StringComparison.Ordinal)));
        Assert.Equal("routine-discord", routine["id"]?.GetValue<string>());
        Assert.Equal("Application launch", routine["triggerMode"]?.GetValue<string>());
        Assert.True(routine["usesApplicationTrigger"]?.GetValue<bool>());
        Assert.Equal(@"C:\Apps\Discord\Discord.exe", routine["triggerAppPath"]?.GetValue<string>());
        Assert.True(routine["routeToApplication"]?.GetValue<bool>());
        Assert.True(routine["showInTrayMenu"]?.GetValue<bool>());
        Assert.Equal("Application launch: Discord | App device routing | Tray menu", routine["triggerSummary"]?.GetValue<string>());
        AssertRoutineTimingFieldsOmitted((JsonObject)routine);
        Assert.Contains("conflicts with 1 other enabled routine", routine["conflictSummary"]?.GetValue<string>(), StringComparison.Ordinal);
    }


    [Fact]
    public void FormatRoutineRunResult_Json_IncludesTriggerMetadata()
    {
        var routine = new AudioRoutine
        {
            Id = "routine-desk",
            Name = "Desk",
            Enabled = true,
            OutputDeviceId = "out-1",
            OutputDeviceName = "Speakers",
            TriggerKind = RoutineTriggerKind.DeviceChange,
            ShowInTrayMenu = true,
        };

        string json = CliOutputFormatter.FormatRoutineRunResult(routine, "Speakers", null, jsonOutput: true);

        JsonObject parsed = JsonNode.Parse(json)!.AsObject();
        JsonNode data = Assert.IsType<JsonObject>(parsed["data"]);
        Assert.Equal("routine-desk", data["id"]?.GetValue<string>());
        Assert.Equal("Audio device change", data["triggerMode"]?.GetValue<string>());
        Assert.False(data["usesApplicationTrigger"]?.GetValue<bool>());
        Assert.Equal(string.Empty, data["triggerAppPath"]?.GetValue<string>());
        Assert.False(data["restorePreviousAudioOnDeactivate"]?.GetValue<bool>());
        Assert.False(data["routeToApplication"]?.GetValue<bool>());
        Assert.True(data["showInTrayMenu"]?.GetValue<bool>());
        Assert.Equal("Any audio device changed | Tray menu", data["triggerSummary"]?.GetValue<string>());
        AssertRoutineTimingFieldsOmitted((JsonObject)data);
        Assert.Equal("Speakers", data["appliedOutputDeviceName"]?.GetValue<string>());
        Assert.Equal("routine-run-success", data["diagCode"]?.GetValue<string>());
    }

    private static void AssertRoutineTimingFieldsOmitted(JsonObject data)
    {
        Assert.False(data.ContainsKey("executionDelayMs"));
        Assert.False(data.ContainsKey("cooldownSeconds"));
        Assert.False(data.ContainsKey("triggerAppStableForMs"));
        Assert.False(data.ContainsKey("timingPreset"));
        Assert.False(data.ContainsKey("timingSummary"));
    }


    [Fact]
    public void FormatRoutineList_Text_IncludesConflictSummary()
    {
        List<AudioRoutine> routines =
        [
            new()
            {
                Id = "routine-1",
                Name = "Desk",
                Enabled = true,
                OutputDeviceId = "out-1",
                OutputDeviceName = "Speakers",
                TriggerKind = RoutineTriggerKind.DeviceChange,
                ShowInTrayMenu = true,
            },
            new()
            {
                Id = "routine-2",
                Name = "Headset",
                Enabled = true,
                OutputDeviceId = "out-2",
                OutputDeviceName = "Headset",
                TriggerKind = RoutineTriggerKind.DeviceChange,
                ShowInTrayMenu = true,
            }
        ];

        string text = CliOutputFormatter.FormatRoutineList(routines, jsonOutput: false);

        Assert.DoesNotContain("Timing:", text, StringComparison.Ordinal);
        Assert.Contains("Conflict: Audio device change conflicts with 1 other enabled routine: different output targets.", text, StringComparison.Ordinal);
    }


    [Fact]
    public void FormatRoutineRunResult_Text_OmitsTimingSummary()
    {
        AudioRoutine routine = new()
        {
            Id = "routine-1",
            Name = "Desk",
            Enabled = true,
            OutputDeviceId = "out-1",
            OutputDeviceName = "Speakers",
        };

        string text = CliOutputFormatter.FormatRoutineRunResult(routine, "Speakers", null, jsonOutput: false);

        Assert.DoesNotContain("Timing:", text, StringComparison.Ordinal);
    }


    [Fact]
    public async Task ExecuteAsync_RoutineListJson_Redact_RedactsNamesAndPaths()
    {
        using var scope = new HeadlessRunnerScope(new Settings
        {
            Routines = new RoutinesSettings
            {
                Items =
            [
                new AudioRoutine
                {
                    Id = "routine-discord",
                    Name = "Discord",
                    Enabled = true,
                    OutputDeviceId = "out-1",
                    OutputDeviceName = "Headset",
                    UsesApplicationTrigger = true,
                    TriggerAppPath = @"C:\Apps\Discord\Discord.exe",
                    RouteToApplication = true,
                    ShowInTrayMenu = true,
                }
            ]
            }
        });

        CliExecutionResult result = await scope.Runner.ExecuteAsync(new CliCommand
        {
            Action = CliAction.RoutineList,
            JsonOutput = true,
            RedactOutput = true,
        });

        Assert.Equal(0, result.ExitCode);
        JsonObject parsed = JsonNode.Parse(result.Output!)!.AsObject();
        JsonNode routine = Assert.IsType<JsonObject>(Assert.Single(Assert.IsType<JsonArray>(parsed["data"]?["routines"])));
        Assert.StartsWith("routine-id[", routine["id"]?.GetValue<string>(), StringComparison.Ordinal);
        Assert.StartsWith("routine[", routine["name"]?.GetValue<string>(), StringComparison.Ordinal);
        Assert.StartsWith("path[", routine["triggerAppPath"]?.GetValue<string>(), StringComparison.Ordinal);
        Assert.StartsWith("device[", routine["outputDeviceName"]?.GetValue<string>(), StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CheckRoutineAsync_ListenMonitoringRoutine_ChecksConfiguredMonitorOutput(bool monitorConnected)
    {
        List<CycleDevice> activeOutputs = monitorConnected
            ? [new CycleDevice { Id = "monitor-out", Name = "Monitor Headphones" }]
            : [new CycleDevice { Id = "other-out", Name = "Desk Speakers" }];
        List<CycleDevice> activeInputs = [new CycleDevice { Id = "mic-1", Name = "Desk Mic" }];

        using var scope = new HeadlessRunnerScope(new Settings
        {
            Hotkeys = new HotkeysSettings
            {
                Listen = new HotkeysListenSettings
                {
                    MonitorOutputDeviceId = "monitor-out",
                    MonitorOutputDeviceName = "Monitor Headphones",
                }
            },
            Routines = new RoutinesSettings
            {
                Items =
                [
                    new AudioRoutine
                    {
                        Id = "listen-check",
                        Name = "Listen Check",
                        Enabled = true,
                        InputDeviceId = "mic-1",
                        InputDeviceName = "Desk Mic",
                        InputMonitoringAction = RoutineInputMonitoringAction.Enable,
                    }
                ]
            }
        }, audioOverrides: new LocalHeadlessCommandRunner.AudioOverrides(
            GetActiveOutputDeviceInfos: () => activeOutputs,
            GetActiveInputDeviceInfos: () => activeInputs));

        CliExecutionResult result = await scope.Runner.CheckRoutineAsync("listen-check", jsonOutput: true, redactOutput: false);

        Assert.Equal(monitorConnected ? 0 : 5, result.ExitCode);
        JsonObject root = JsonNode.Parse(result.Output!)!.AsObject();
        Assert.Equal(monitorConnected, root["data"]!["ready"]!.GetValue<bool>());
        JsonArray checks = root["data"]!["checks"]!.AsArray();
        JsonObject monitorCheck = Assert.Single(checks, node => string.Equals(node?["area"]?.GetValue<string>(), "input-monitoring-output", StringComparison.Ordinal))!.AsObject();
        Assert.Equal(monitorConnected ? "ready" : "blocked", monitorCheck["status"]!.GetValue<string>());
    }

    [Fact]
    public async Task CheckRoutineAsync_DoesNotInitializeAudioServiceWhenOverridden()
    {
        using var workspace = new Helpers.TestSettingsWorkspace(nameof(LocalHeadlessCommandRunnerTests));
        var settingsService = new SettingsService(workspace.PrimaryDir, workspace.FallbackDir);
        settingsService.SaveSettings(new Settings
        {
            Routines = new RoutinesSettings
            {
                Items =
                [
                    new AudioRoutine
                    {
                        Id = "lazy-check",
                        Name = "Lazy Check",
                        Enabled = true,
                        OutputDeviceId = "out-1",
                        OutputDeviceName = "Desk Speakers",
                    }
                ]
            }
        });
        using var runner = new LocalHeadlessCommandRunner(
            new LocalHeadlessCommandRunner.RuntimeServiceFactories(
                CreateSettingsService: () => settingsService,
                CreateAudioService: () => throw new InvalidOperationException("AudioService should remain lazy.")),
            new LocalHeadlessCommandRunner.AudioOverrides(
                GetActiveOutputDeviceInfos: () => [new CycleDevice { Id = "out-1", Name = "Desk Speakers" }]));

        CliExecutionResult result = await runner.CheckRoutineAsync("lazy-check", jsonOutput: true, redactOutput: false);

        Assert.Equal(0, result.ExitCode);
        Assert.True(JsonNode.Parse(result.Output!)!["data"]!["ready"]!.GetValue<bool>());
    }

}
