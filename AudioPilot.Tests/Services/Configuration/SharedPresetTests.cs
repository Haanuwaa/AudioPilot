using System.Text;
using System.Text.Json;
using System.Windows;
using System.Windows.Controls;
using System.Windows.Input;
using AudioPilot.Cli;
using AudioPilot.Localization;
using AudioPilot.Models;
using AudioPilot.Tests.Helpers;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.Services.Configuration;

[Collection("WpfApplicationIsolation")]
public sealed class SharedPresetTests
{
    private static CycleDevice Device(PresetSlot slot) => new()
    {
        Id = $"new-{slot.Kind}-{slot.Index}",
        StableId = $"stable-{slot.Kind}-{slot.Index}",
        Name = "Local",
    };

    private static string Value(PresetSlot slot) => slot.Kind switch
    {
        PresetSlotKind.Application => $@"C:\Apps\Local{slot.Index}.exe",
        PresetSlotKind.Network => "New network",
        _ => "New title",
    };

    [Fact]
    public void LowerOnlySettingsAndPresetsAreExplicitAndRejectMixedModes()
    {
        var original = new AudioRoutine
        {
            Name = "Late",
            OutputVolumePercent = 25,
            AppVolumePercent = 40,
            RouteToApplication = true,
            TargetAppPath = @"C:\Apps\Voice.exe",
            AppAudioRules = [new() { AppPath = @"C:\Apps\Music.exe", VolumePercent = 20 }],
        };
        string legacy = JsonSerializer.Serialize(original, SettingsJson.Options);
        Assert.DoesNotContain("LowerOnly", legacy, StringComparison.Ordinal);
        Assert.False(JsonSerializer.Deserialize<AudioRoutine>(legacy, SettingsJson.Options)!.OutputVolumeLowerOnly);

        original.OutputVolumeLowerOnly = original.AppVolumeLowerOnly = original.AppAudioRules[0].LowerOnly = true;
        var settings = new Settings { Routines = new() { Items = [original] } };
        SettingsValidationService.Normalize(settings);
        var preset = RoutinePreset.From(Assert.Single(settings.Routines.Items));
        byte[] bytes = new SharedPreset(1, preset).Export();
        var restored = SharedPreset.Parse(bytes, midi: false).Routine!.Create("Late", Value, Device);
        Assert.True(restored.OutputVolumeLowerOnly && restored.AppVolumeLowerOnly);
        Assert.True(Assert.Single(restored.AppAudioRules!).LowerOnly);
        foreach (bool redact in new[] { false, true })
        {
            string text = CliOutputFormatter.FormatRoutineDetails(restored, false, redact);
            Assert.Contains("lower to at most 25%", text, StringComparison.Ordinal);
            Assert.Contains("lower to at most 40%", text, StringComparison.Ordinal);
            Assert.Contains("≤ 20%", text, StringComparison.Ordinal);
            string json = CliOutputFormatter.FormatRoutineRunResult(restored, null, null, true, redact);
            Assert.Contains("OutputVolumeLowerOnly", json, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("AppVolumeLowerOnly", json, StringComparison.OrdinalIgnoreCase);
        }

        Assert.Throws<InvalidDataException>(() => new SharedPreset(1, preset with { OutputVolume = null }).Export());
        Assert.Throws<InvalidDataException>(() => new SharedPreset(1, preset with { Rules = [preset.Rules[0] with { Duck = true }] }).Export());
    }

    [Fact]
    public void MissingIdleAndQuietTargetsCannotBecomeUnrestrictedRoutines()
    {
        foreach (bool activity in new[] { true, false })
        {
            var conditions = new RoutineConditions { ActivityRequired = !activity, WebsiteAudioRequired = activity };
            var routine = new AudioRoutine { OutputVolumePercent = 30, Conditions = conditions };
            Assert.True(conditions.RequiresRepair);
            Assert.NotNull(conditions.ValidateMessage());
            Assert.Throws<InvalidDataException>(() => RoutinePreset.From(routine));
            var invalid = RoutinePreset.Night with { ActivityRequired = !activity, WebsiteAudioRequired = activity };
            Assert.Throws<InvalidDataException>(() => new SharedPreset(1, invalid).Export());
        }
    }

    [Fact]
    public void ExportCannotDiscardADeviceConditionThatOnlyHasADisplayName()
    {
        var missing = new RoutineDeviceReference { Name = "Headset", Playback = false };
        var routine = new AudioRoutine { OutputVolumePercent = 30, Conditions = new() { Device = missing } };
        Assert.NotNull(routine.Conditions.ValidateMessage());
        Assert.Throws<InvalidDataException>(() => new SharedPreset(1, RoutinePreset.From(routine)).Export());
        routine.Conditions = new() { Device = new() { Id = "out" }, SecondDevice = missing };
        Assert.Throws<InvalidDataException>(() => new SharedPreset(1, RoutinePreset.From(routine)).Export());

        routine.Conditions = routine.Conditions with { SecondDevice = missing with { StableId = "private-stable-id" } };
        byte[] bytes = new SharedPreset(1, RoutinePreset.From(routine)).Export();
        Assert.DoesNotContain("private-stable-id", Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
        var mapped = SharedPreset.Parse(bytes, midi: false).Routine!.Create("Review", Value, Device);
        Assert.False(mapped.Conditions.SecondDevice!.Playback);
        Assert.StartsWith("new-Input-", mapped.Conditions.SecondDevice.Id, StringComparison.Ordinal);
    }

    [Fact]
    public void MissingUnavailableDeviceOrNetworkSlotsCannotBecomeUnrestrictedPresets()
    {
        Assert.Throws<InvalidDataException>(() => new SharedPreset(1, RoutinePreset.Night with { Available = false }).Export());
        Assert.Throws<InvalidDataException>(() => new SharedPreset(1, RoutinePreset.Night with { SecondAvailable = false }).Export());
        Assert.Throws<InvalidDataException>(() => new SharedPreset(1, RoutinePreset.Night with { Connected = false }).Export());
    }

    [Fact]
    public void DeviceChangeFiltersSurviveExportWithoutRequiringAnEndpoint()
    {
        var change = new RoutineDeviceChange(DeviceChangeScope.Input, DeviceAvailabilityTransition.Disconnected);
        var original = new AudioRoutine
        {
            OutputVolumePercent = 30,
            Triggers = [new() { Kind = RoutineTriggerKind.DeviceChange, DeviceChange = change }]
        };
        byte[] bytes = new SharedPreset(1, RoutinePreset.From(original)).Export();
        var result = SharedPreset.Parse(bytes, midi: false).Routine!.Create("Review", Value, _ => throw new InvalidOperationException());
        Assert.Equal(change, Assert.Single(result.Triggers).DeviceChange);
    }

    [Fact]
    public void ActivityTargetsAndBothDeviceRequirementsAreRemappedWithoutLeakingNames()
    {
        var input = new RoutineDeviceReference { Id = "Secret mic", Playback = false };
        var output = new RoutineDeviceReference { Id = "Secret speakers" };
        var original = new AudioRoutine
        {
            OutputVolumePercent = 30,
            Triggers = [new() { Kind = RoutineTriggerKind.DeviceActivity, Activity = new() { Device = input } }],
            Conditions = new()
            {
                Device = output,
                SecondDevice = input,
                Activity = new() { Device = output, Playback = true },
                ApplicationState = RoutineApplicationState.Playback,
                ApplicationStateRequired = false,
                ApplicationPath = @"C:\Secret\Music.exe",
            },
        };
        byte[] bytes = new SharedPreset(1, RoutinePreset.From(original)).Export();
        Assert.DoesNotContain("Secret", Encoding.UTF8.GetString(bytes), StringComparison.OrdinalIgnoreCase);
        var result = SharedPreset.Parse(bytes, midi: false).Routine!.Create("Review", Value, Device);
        Assert.Equal(result.Conditions.SecondDevice, Assert.Single(result.Triggers).Activity?.Device);
        Assert.Equal(result.Conditions.Device, result.Conditions.Activity?.Device);
        Assert.Equal(RoutineApplicationState.Playback, result.Conditions.ApplicationState);
        Assert.False(result.Conditions.ApplicationStateRequired);
        Assert.StartsWith("new-Input-", result.Conditions.SecondDevice!.Id, StringComparison.Ordinal);
        Assert.StartsWith("new-Output-", result.Conditions.Device!.Id, StringComparison.Ordinal);
    }

    [Fact]
    public void LevelTriggerAndReturnFadeUseSeparateAnonymousSlots()
    {
        var original = new AudioRoutine
        {
            Triggers = [new()
            {
                Kind = RoutineTriggerKind.Application, ApplicationMode = ApplicationTriggerMode.PlaybackActive,
                AppPath = @"C:\Secret\Voice.exe", PlaybackSignal = new() { ThresholdDb = -28, CooldownMilliseconds = 200 },
            }],
            RestorePreviousAudioOnDeactivate = true,
            AppAudioRules = [new() { AppPath = @"C:\Secret\Music.exe", VolumePercent = 45, Duck = true, FadeMilliseconds = 70, ReturnFadeMilliseconds = 360 }],
        };
        byte[] bytes = new SharedPreset(1, RoutinePreset.From(original)).Export();
        Assert.DoesNotContain("Secret", Encoding.UTF8.GetString(bytes), StringComparison.OrdinalIgnoreCase);
        var preset = SharedPreset.Parse(bytes, midi: false).Routine!;
        var created = preset.Create("Review", Value, Device);
        Assert.Equal(original.PlaybackSignal, Assert.Single(created.Triggers).PlaybackSignal);
        Assert.Equal(360, Assert.Single(created.AppAudioRules!).ReturnFadeMilliseconds);
        Assert.Throws<InvalidDataException>(() => preset.Create("Review", _ => @"C:\Apps\Both.exe", Device));
    }

    [Fact]
    public void ExportCannotSilentlyDropAWrongDirectionRouteFromAVolumeRule()
    {
        var routine = new AudioRoutine
        {
            AppAudioRules = [new() { AppPath = @"C:\Apps\Music.exe", VolumePercent = 45, Output = new() { Id = "mic", Playback = false } }],
        };
        Assert.Throws<InvalidDataException>(() => RoutinePreset.From(routine));
    }

    [Fact]
    public void RouteOnlyRulesExportDeviceSlotsWithoutLocalIdentities()
    {
        var routine = new AudioRoutine
        {
            OutputDeviceId = "Secret speakers",
            TriggerKind = RoutineTriggerKind.SteamBigPicture,
            AppAudioRules = [new()
            {
                AppPath = @"C:\Secret\Chat.exe",
                RouteOnLaunch = true,
                Output = new() { Id = "Secret headset", StableId = "Secret headset ID" },
                Input = new() { Id = "Secret mic", Playback = false },
            }],
        };
        byte[] bytes = new SharedPreset(1, RoutinePreset.From(routine)).Export();
        Assert.DoesNotContain("Secret", Encoding.UTF8.GetString(bytes), StringComparison.OrdinalIgnoreCase);
        var preset = SharedPreset.Parse(bytes, midi: false).Routine!;
        Assert.Equal(4, preset.Slots().Count);
        var mapped = preset.Create("Review", Value, Device);
        Assert.Equal("new-Output-1", mapped.OutputDeviceId);
        var rule = Assert.Single(mapped.AppAudioRules!);
        Assert.True(rule.RouteOnLaunch);
        Assert.Equal("new-Output-2", rule.Output?.Id);
        Assert.Equal("new-Input-1", rule.Input?.Id);
    }

    [Fact]
    public void RoutineSharesOnlyNumberedSlotsAndReviewStartsDisabled()
    {
        var original = new AudioRoutine
        {
            Name = "Secret routine",
            Id = "Secret ID",
            Hotkey = "Ctrl+F12",
            HotkeyCycleGroup = "Secret group",
            ShowInTrayMenu = true,
            Enabled = true,
            OutputDeviceId = "Secret endpoint",
            OutputDeviceName = "Secret label",
            OutputDeviceStableId = "Secret stable",
            OutputVolumePercent = 32.5m,
            AppAudioRules = [new() { AppPath = @"C:\Secret\Game.exe", VolumePercent = 30 }],
            Triggers = [
                new()
                {
                    Kind = RoutineTriggerKind.Application, ApplicationMode = ApplicationTriggerMode.ProcessFocus,
                    AppPath = @"C:\Secret\Game.exe", TitlePattern = "Secret title", Id = "Secret trigger",
                },
                new() { Kind = RoutineTriggerKind.Network, NetworkName = "Secret network" },
            ],
            RestorePreviousAudioOnDeactivate = true,
            Conditions = new()
            {
                Device = new() { Playback = true, Id = "Secret endpoint" },
                ApplicationPath = @"C:\Secret\Chat.exe",
                ConnectedNetwork = "Secret network",
            },
        };
        byte[] bytes = new SharedPreset(1, RoutinePreset.From(original)).Export();
        var json = Encoding.UTF8.GetString(bytes);
        Assert.DoesNotContain("Secret", json, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("F12", json, StringComparison.Ordinal);
        var preset = SharedPreset.Parse(bytes, midi: false).Routine!;
        Assert.Equal(5, preset.Slots().Count);
        var created = preset.Create("Review", Value, Device);
        Assert.False(created.Enabled);
        Assert.False(created.ShowInTrayMenu);
        Assert.True(created.RestorePreviousAudioOnDeactivate);
        Assert.NotEqual(original.Id, created.Id);
        Assert.Equal(32.5m, created.OutputVolumePercent);
        Assert.Empty(created.Hotkey);
        Assert.Equal("new-Output-1", created.OutputDeviceId);
        Assert.Equal(created.OutputDeviceId, created.Conditions.Device?.Id);
        Assert.Equal("stable-Output-1", created.OutputDeviceStableId);
        Assert.Equal("New network", created.Triggers[1].NetworkName);
        Assert.Equal("New title", created.Triggers[0].TitlePattern);
        Assert.Equal(created.Triggers[0].AppPath, Assert.Single(created.AppAudioRules!).AppPath);
        Assert.NotEqual(created.Triggers[0].AppPath, created.Conditions.ApplicationPath);
        Assert.True(original.Enabled);
    }

    [Fact]
    public void DeviceSlotsKeepStableIdsDistinctFromEachOtherAndEndpointIds()
    {
        var routine = new AudioRoutine
        {
            Name = "Headset",
            OutputDeviceId = "endpoint",
            CommunicationsOutput = new() { Id = "ENDPOINT" },
            Triggers = [new() { Kind = RoutineTriggerKind.DeviceAvailability, Device = new() { StableId = "endpoint" } }],
            Conditions = new() { Device = new() { StableId = "ENDPOINT" } },
        };

        var bytes = new SharedPreset(1, RoutinePreset.From(routine)).Export();
        var preset = SharedPreset.Parse(bytes, midi: false).Routine!;
        Assert.Equal(3, preset.Slots().Count);
        Assert.Equal(preset.Output, preset.CommunicationsOutput);
        int trigger = Assert.Single(preset.Triggers).Output;
        Assert.NotEqual(preset.Output, trigger);
        Assert.NotEqual(preset.Output, preset.RequiredOutput);
        Assert.NotEqual(trigger, preset.RequiredOutput);
    }

    [Fact]
    public void TemplatesReopenWithLocalBindingsAndNoAutomaticActivation()
    {
        var call = RoutinePreset.Call.Create("Call", Value, Device);
        Assert.False(call.Enabled);
        Assert.Equal(ApplicationTriggerMode.CaptureActive, Assert.Single(call.Triggers).ApplicationMode);
        var rule = Assert.Single(call.AppAudioRules!);
        Assert.True(rule.Duck);
        Assert.Equal(300, rule.FadeMilliseconds);
        Assert.Equal(70m, rule.VolumePercent);
        Assert.NotEqual(call.Triggers[0].AppPath, rule.AppPath);
        var imported = SharedPreset.Parse(new SharedPreset(1, RoutinePreset.From(call)).Export(), false);
        Assert.Equal(rule.FadeMilliseconds, Assert.Single(imported.Routine!.Rules).FadeMilliseconds);

        var headset = RoutinePreset.Headset.Create("Headset", Value, Device);
        Assert.False(headset.Enabled);
        Assert.Equal(headset.OutputDeviceId, Assert.Single(headset.Triggers).Device!.Id);
        Assert.NotEqual(headset.InputDeviceId, headset.OutputDeviceId);
        var disconnected = RoutinePreset.HeadsetDisconnected.Create("Return", Value, Device);
        Assert.False(disconnected.Enabled);
        var unplug = Assert.Single(disconnected.Triggers);
        Assert.Equal(RoutineTriggerKind.DeviceAvailability, unplug.Kind);
        Assert.Equal(DeviceAvailabilityTransition.Disconnected, unplug.DeviceTransition);
        Assert.NotEqual(disconnected.OutputDeviceId, unplug.Device!.Id);
        Assert.Equal(RoutineMuteAction.Unchanged, disconnected.InputMuteAction);
        var onLock = RoutinePreset.MuteOnLock.Create("Lock", Value, Device);
        Assert.False(onLock.Enabled);
        Assert.False(onLock.RestorePreviousAudioOnDeactivate);
        Assert.Equal(RoutineTriggerKind.SessionLock, Assert.Single(onLock.Triggers).Kind);
        Assert.Equal(RoutineMuteAction.Mute, onLock.InputMuteAction);
        Assert.Equal(RoutineMuteAction.Unchanged, onLock.OutputMuteAction);
        Assert.Empty(RoutinePreset.MuteOnLock.Slots());
        var night = RoutinePreset.Night.Create("Evening", Value, Device);
        Assert.False(night.Enabled);
        Assert.True(night.OutputVolumeLowerOnly);
        Assert.Equal(new TimeOnly(22, 0), Assert.Single(night.Triggers).Time);
        Assert.Equal(TimeZoneInfo.Local.Id, night.Triggers[0].TimeZoneId);
    }

    [Fact]
    public void MidiKeepsControllerParametersAndRemapsLocalTargets()
    {
        var mapping = new MidiVolumeMapping
        {
            Control = "Midi:Ch1:CC7",
            Name = "Private",
            Enabled = true,
            TargetKind = MidiVolumeTargetKind.MainOutput,
            SoftTakeover = true,
            FeedbackPort = "Private output",
            MuteNote = 10,
            MinPercent = 100,
            MaxPercent = 0,
        };
        byte[] bytes = SharedPreset.FromMidi([mapping, new()
        {
            Control = "Midi:Ch2:CC9", TargetKind = MidiVolumeTargetKind.Application, TargetAppName = "Private player",
        }]).Export();
        Assert.DoesNotContain("Private", Encoding.UTF8.GetString(bytes), StringComparison.Ordinal);
        var preset = SharedPreset.Parse(bytes, true).Midi!;
        Assert.Equal(2, preset.Length);
        var draft = preset[0].Create("", "Local port");
        Assert.False(draft.Enabled);
        Assert.NotEqual(mapping.Id, draft.Id);
        Assert.Equal(100, draft.MinPercent);
        Assert.True(draft.SoftTakeover);
        Assert.Equal(10, draft.MuteNote);
        Assert.Equal("Local port", draft.FeedbackPort);
        Assert.Throws<InvalidDataException>(() => preset[0].Create("", ""));
        Assert.Throws<InvalidDataException>(() => preset[1].Create("", ""));
        Assert.Equal("player", preset[1].Create("player", "").TargetAppName);
    }

    private static void AssertActivitySlotLabels(LocalizationService language)
    {
        var mic = new RoutineDeviceReference { Id = "mic", Playback = false };
        var original = new AudioRoutine
        {
            OutputVolumePercent = 30,
            Triggers = [new() { Kind = RoutineTriggerKind.DeviceActivity, Activity = new() { Device = mic } }],
            Conditions = new()
            {
                Device = new() { Id = "output" },
                SecondDevice = mic,
                Activity = new() { Device = new() { Id = "other-mic", Playback = false } },
            },
        };
        var window = new PresetReviewWindow(new(1, RoutinePreset.From(original)), "Studio", language, [], [], 1);
        try
        {
            var names = window.Fields.Children.OfType<ComboBox>().Select(System.Windows.Automation.AutomationProperties.GetName).ToArray();
            Assert.Contains(language.FormatKey("Preset_Output", 1) + language["Preset_AsCondition"], names);
            Assert.Contains(language.FormatKey("Preset_Input", 1) + language["Preset_AsTrigger"] + language["Preset_AsCondition"], names);
            Assert.Contains(language.FormatKey("Preset_Input", 2) + language["Preset_AsCondition"], names);
        }
        finally { window.Close(); }
    }

    [Theory]
    [InlineData("en", AppTheme.Light)]
    [InlineData("en", AppTheme.Dark)]
    [InlineData("es", AppTheme.Light)]
    [InlineData("es", AppTheme.Dark)]
    public Task OffscreenReviewRejectsMissingBindingsAndEditorsPreserveTemplate(string locale, AppTheme theme) =>
        SharedStaDispatcherHost.RunAsync(() =>
        {
            Application app = Application.Current ?? new Application { ShutdownMode = ShutdownMode.OnExplicitShutdown };
            var resources = app.Resources;
            var main = app.MainWindow;
            try
            {
                app.Resources = new ResourceDictionary
                {
                    ["BoolToVisibilityConverter"] = new BooleanToVisibilityConverter(),
                    MergedDictionaries = { new ResourceDictionary { Source = new Uri($"/AudioPilot;component/Themes/{theme}Theme.xaml", UriKind.Relative) } },
                };
                var language = new LocalizationService(locale);
                AssertActivitySlotLabels(language);
                var routine = RoutinePreset.Call.Create("Call", Value, Device);
                using var editor = new RoutineEditorViewModel([], [], routine, preloadNetworks: false);
                var reviewed = editor.BuildRoutine();
                Assert.False(reviewed.Enabled);
                Assert.True(reviewed.RestorePreviousAudioOnDeactivate);
                Assert.Equal(ApplicationTriggerMode.CaptureActive, Assert.Single(reviewed.Triggers).ApplicationMode);
                var rule = Assert.Single(reviewed.AppAudioRules!);
                Assert.True(rule.Duck);
                Assert.Equal(300, rule.FadeMilliseconds);

                var midi = SharedPreset.FromMidi([
                    new() { Control = "Midi:Ch1:CC7", TargetKind = MidiVolumeTargetKind.Application },
                    new() { Control = "Midi:Ch1:CC8" },
                ]);
                var call = new SharedPreset(1, RoutinePreset.Call with
                {
                    TargetApp = 3,
                    AppVolume = 35,
                    AppMute = RoutineMuteAction.Unmute,
                });
                foreach (var preset in new[] { midi, call, new(1, RoutinePreset.Headset) })
                {
                    var window = new PresetReviewWindow(preset, "Call", language, [], [], 1);
                    try
                    {
                        var panel = (FrameworkElement)window.Content;
                        panel.Measure(new Size(392, 360));
                        panel.Arrange(new Rect(0, 0, 392, 360));
                        panel.UpdateLayout();
                        var initial = FocusManager.GetFocusedElement(window);
                        if (preset.Midi != null)
                        {
                            var choices = WpfVisualTree.Descendants(window.Fields).OfType<CheckBox>().ToArray();
                            Assert.Equal(2, choices.Length);
                            Assert.Same(choices[0], initial);
                            FocusManager.SetFocusedElement(window, window.Approve);
                            window.Approve.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            Assert.Equal(language.FormatKey("Preset_Selection", 1), window.Error.Text);
                            Assert.Same(choices[1], FocusManager.GetFocusedElement(window));
                            choices[0].IsChecked = choices[1].IsChecked = false;
                            FocusManager.SetFocusedElement(window, window.Approve);
                            window.Approve.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                            Assert.Same(choices[0], FocusManager.GetFocusedElement(window));
                            choices[0].IsChecked = true;
                        }
                        else if (preset == call)
                        {
                            Assert.IsType<TextBox>(initial);
                            Assert.Contains(window.Fields.Children.OfType<TextBlock>(), label =>
                                label.Text.EndsWith($"35% · {language.FormatValue(RoutineMuteAction.Unmute)}", StringComparison.Ordinal));
                        }
                        else
                            Assert.IsType<ComboBox>(initial);
                        window.Approve.RaiseEvent(new RoutedEventArgs(Button.ClickEvent));
                        Assert.Equal(language["Preset_Incomplete"], window.Error.Text);
                        Assert.Empty(window.Mappings);
                        Assert.Null(window.Routine);
                    }
                    finally { window.Close(); }
                }
            }
            finally
            {
                app.Resources = resources;
                app.MainWindow = main;
            }
            return Task.CompletedTask;
        });

    [Fact]
    public void RequiredMappingFieldsCannotDefaultToMainOutputOrAnInvertedRange()
    {
        var mapping = new MidiVolumeMapping { Control = "Midi:Ch2:CC1", MinPercent = 90, MaxPercent = 10 };
        byte[] bytes = SharedPreset.FromMidi([mapping]).Export();
        foreach (string key in new[] { "Control", "Target", "Minimum", "Maximum", "Mode" })
        {
            var root = System.Text.Json.Nodes.JsonNode.Parse(bytes)!.AsObject();
            Assert.True(root["Midi"]![0]!.AsObject().Remove(key));
            byte[] damaged = JsonSerializer.SerializeToUtf8Bytes(root);
            Assert.Throws<JsonException>(() => SharedPreset.Parse(damaged, midi: true));
        }

        var item = Assert.Single(SharedPreset.Parse(bytes, midi: true).Midi!);
        var application = item with { Target = MidiVolumeTargetKind.Application };
        Assert.Throws<InvalidDataException>(() => application.Create(".exe", ""));
        Assert.Throws<InvalidDataException>(() => application.Create("Bad*Name", ""));
        Assert.Equal(@"C:\Apps\Player.exe", application.Create(@"C:\Apps\Player.exe", "").TargetAppName);
    }

    [Fact]
    public void GroupEncodersStripIdsAndRequireLocalReplacement()
    {
        var source = new MidiVolumeMapping
        {
            Control = "Midi:Ch2:CC8",
            TargetKind = MidiVolumeTargetKind.ApplicationGroup,
            Mode = MidiVolumeControlMode.RelativeBinaryOffset,
            TargetAppName = Guid.NewGuid().ToString("N"),
        };
        byte[] bytes = SharedPreset.FromMidi([source]).Export();
        Assert.DoesNotContain(source.TargetAppName, System.Text.Encoding.UTF8.GetString(bytes));
        var item = Assert.Single(SharedPreset.Parse(bytes, midi: true).Midi!);
        Assert.Throws<InvalidDataException>(() => item.Create("Group name", ""));
        string local = Guid.NewGuid().ToString("N");
        Assert.Equal(local, item.Create(local, "").TargetAppName);
        Assert.Throws<InvalidDataException>(() => (item with { Mode = MidiVolumeControlMode.Absolute }).Create(local, ""));
    }

    [Fact]
    public void MuteOnlyRuleAndExactNetworkNameSurviveTheReview()
    {
        var source = new AudioRoutine
        {
            AppAudioRules = [new() { AppPath = @"C:\Apps\Music.exe", MuteAction = RoutineMuteAction.Mute }],
            Triggers = [new() { Kind = RoutineTriggerKind.Network, NetworkName = "Private" }],
            Conditions = new() { ConnectedNetwork = "Private" },
        };
        byte[] bytes = new SharedPreset(1, RoutinePreset.From(source)).Export();
        var preset = SharedPreset.Parse(bytes, midi: false).Routine!;
        Assert.Single(preset.Slots(), slot => slot.Kind == PresetSlotKind.Network);
        var imported = preset.Create("Muted on Wi-Fi", slot => slot.Kind == PresetSlotKind.Network ? " Cafe " : Value(slot), Device);
        Assert.Equal(" Cafe ", Assert.Single(imported.Triggers).NetworkName);
        Assert.Equal(" Cafe ", imported.Conditions.ConnectedNetwork);
        var rule = Assert.Single(imported.AppAudioRules!);
        Assert.Null(rule.VolumePercent);
        Assert.Equal(RoutineMuteAction.Mute, rule.MuteAction);
        Assert.False(imported.Enabled);
    }

    [Fact]
    public void RejectsRestoreWithoutStatefulTriggersAndConflictingActionsBeforeReview()
    {
        var call = RoutinePreset.Call;
        var exit = call.Triggers[0] with { Mode = ApplicationTriggerMode.AppExit };
        Assert.Throws<InvalidDataException>(() => new SharedPreset(1, call with { Triggers = [exit] }).Export());
        Assert.Throws<InvalidDataException>(() => new SharedPreset(1, RoutinePreset.Night with { Restore = true }).Export());
        Assert.Throws<InvalidDataException>(() => new SharedPreset(1, call with { TargetApp = 2, AppVolume = 30 }).Export());
        Assert.Throws<InvalidDataException>(() => new SharedPreset(1, call with { TargetApp = 2, AppMute = RoutineMuteAction.Mute }).Export());

        // A route without volume or mute may still share a target with a rule.
        var valid = call with { TargetApp = 2, Output = 1, Triggers = [exit, call.Triggers[0]] };
        var mapped = SharedPreset.Parse(new SharedPreset(1, valid).Export(), false).Routine!.Create("Call", Value, Device);
        Assert.Equal(mapped.TargetAppPath, Assert.Single(mapped.AppAudioRules!).AppPath);
        Assert.True(mapped.RestorePreviousAudioOnDeactivate);
    }

    [Fact]
    public void RejectsUnsupportedOptionsAndDanglingReferencesBeforeReview()
    {
        var night = RoutinePreset.Night;
        var schedule = Assert.Single(night.Triggers);
        foreach (var bad in new[]
        {
            schedule with { Kind = (RoutineTriggerKind)999 },
            schedule with { Mode = (ApplicationTriggerMode)999 },
            schedule with { Days = [DayOfWeek.Monday, DayOfWeek.Monday] },
            schedule with { Days = [(DayOfWeek)8] },
            schedule with { Time = new TimeOnly(20, 30, 15) },
            schedule with { Application = 3 },
            schedule with { WindowTitle = 1 },
        })
            Assert.Throws<InvalidDataException>(() => new SharedPreset(1, night with { Triggers = [bad] }).Export());

        Assert.Throws<InvalidDataException>(() => new SharedPreset(1, new RoutinePreset()).Export());
        var route = new RoutinePreset { TargetApp = 1, Output = 1 };
        Assert.Throws<InvalidDataException>(() => route.Create("Invalid", _ => "bogus", Device));
        Assert.Throws<InvalidDataException>(() => route.Create("Missing", _ => " ", Device));
        var rule = Assert.Single(RoutinePreset.Call.Rules);
        Assert.Throws<InvalidDataException>(() => new SharedPreset(1, RoutinePreset.Call with { Rules = [rule, rule] }).Export());
        Assert.Throws<InvalidDataException>(() => new SharedPreset(1, RoutinePreset.Call with
        {
            Rules = [new(2, null, RoutineMuteAction.Unchanged, false, 0)]
        }).Export());
    }

    [Fact]
    public void RejectsInvalidAndOversizedInputsBeforeAddingDrafts()
    {
        Assert.Throws<JsonException>(() => SharedPreset.Parse("""{"AudioPilotPreset":1,"AudioPilotPreset":1}"""u8, false));
        Assert.Throws<JsonException>(() => SharedPreset.Parse("""{"AudioPilotPreset":1,"Routine":{"Hotkey":"F1"}}"""u8, false));
        Assert.Throws<InvalidDataException>(() => SharedPreset.Parse(new byte[SharedPreset.MaximumBytes + 1], false));
        Assert.Throws<InvalidDataException>(() => new SharedPreset(2, RoutinePreset.Night).Export());
        Assert.Throws<InvalidDataException>(() => SharedPreset.Parse(new SharedPreset(1, RoutinePreset.Night).Export(), true));
        Assert.Throws<InvalidDataException>(() => new SharedPreset(1, RoutinePreset.Night, []).Export());
        Assert.Throws<InvalidDataException>(() => new SharedPreset(1, RoutinePreset.Call with { Output = 65 }).Export());
        Assert.Throws<InvalidDataException>(() => new SharedPreset(1, RoutinePreset.Night with { OutputVolume = 101 }).Export());
        Assert.Throws<InvalidDataException>(() => SharedPreset.FromMidi([new() { Control = "invalid" }]));
        Assert.Throws<InvalidDataException>(() => SharedPreset.FromMidi([new() { Control = "Midi:Any:PitchBend", Mode = MidiVolumeControlMode.RelativeBinaryOffset }]).Export());
    }
}
