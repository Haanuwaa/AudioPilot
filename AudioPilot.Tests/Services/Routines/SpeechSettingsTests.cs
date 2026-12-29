using System.Text;
using System.Text.Json;
using AudioPilot.Cli;
using AudioPilot.Models;
using AudioPilot.Services.Routines;

namespace AudioPilot.Tests.Services.Routines;

public sealed class SpeechSettingsTests
{
    private const string Chat = @"C:\Private\Voice.exe";
    private const string Music = @"C:\Private\Music.exe";
    private const string Input = "Private-Microphone-123";

    private static AudioRoutine Create(SpeechSource source = SpeechSource.Conversation) => new()
    {
        Name = "Speech",
        Triggers = [new()
        {
            Kind = RoutineTriggerKind.Application,
            ApplicationMode = ApplicationTriggerMode.PlaybackActive,
            AppPath = source == SpeechSource.Microphone ? "" : Chat,
            Speech = new() { Source = source, MicrophoneId = source == SpeechSource.Application ? null : Input },
        }],
        RestorePreviousAudioOnDeactivate = true,
        AppAudioRules = [new() { AppPath = Music, Duck = true, VolumePercent = 65 }],
    };

    [Theory]
    [InlineData(SpeechSource.Application)]
    [InlineData(SpeechSource.Microphone)]
    [InlineData(SpeechSource.Conversation)]
    public void SpeechRoundTripsAndRetainsItsOwnFingerprint(SpeechSource source)
    {
        var original = Create(source);
        string json = JsonSerializer.Serialize(original, SettingsJson.Options);
        var restored = JsonSerializer.Deserialize<AudioRoutine>(json, SettingsJson.ImportOptions)!;
        var mapped = Assert.Single(restored.Clone().ExpandAutomaticTriggers());
        Assert.True(mapped.HasApplicationTrigger);
        Assert.Equal(original.Speech, mapped.Speech);
        Assert.Null(mapped.ValidateTriggers());
        Assert.Equal(original.TriggerFingerprint, restored.TriggerFingerprint);
        var diagnostics = new List<SettingsDiagnostic>();
        RoutineValidator.AddDiagnostics([restored], diagnostics);
        Assert.Empty(diagnostics);
        restored.Speech = restored.Speech! with { QuietMilliseconds = 1250 };
        Assert.NotEqual(original.TriggerFingerprint, restored.TriggerFingerprint);
        restored.ApplicationTriggerMode = ApplicationTriggerMode.CaptureActive;
        Assert.Null(restored.Speech);
        Assert.DoesNotContain("\"Speech\":", JsonSerializer.Serialize(restored, SettingsJson.Options));
    }

    [Fact]
    public void CliImportAndDetailsUseDocumentedSpeechNames()
    {
        const string json = """
            {
              "Name": "Speech",
              "Triggers": [{
                "Kind": "Application",
                "ApplicationMode": "PlaybackActive",
                "AppPath": "C:\\Apps\\Chat.exe",
                "Speech": {
                  "Source": "Conversation",
                  "Sensitivity": "Balanced",
                  "MicrophoneSensitivity": "Strict",
                  "RequireAppCapture": true
                }
              }],
              "RestorePreviousAudioOnDeactivate": true,
              "AppAudioRules": [{ "AppPath": "C:\\Apps\\Music.exe", "Duck": true, "VolumePercent": 65 }]
            }
            """;
        var routine = RoutineTransferService.ParseSingleRoutine(json);
        Assert.Null(routine.ValidateTriggers());
        Assert.Equal(SpeechSource.Conversation, routine.Speech!.Source);
        Assert.Equal(SpeechSensitivity.Balanced, routine.Speech.Sensitivity);
        Assert.Equal(SpeechSensitivity.Strict, routine.Speech.MicrophoneSensitivity);
        Assert.True(routine.Speech.RequireAppCapture);
        using var details = JsonDocument.Parse(CliOutputFormatter.FormatRoutineDetails(routine, true, true));
        var speech = details.RootElement.GetProperty("data").GetProperty("triggers")[0].GetProperty("speech");
        Assert.Equal("Conversation", speech.GetProperty("source").GetString());
        Assert.Equal("Balanced", speech.GetProperty("sensitivity").GetString());
        Assert.Equal("Strict", speech.GetProperty("microphoneSensitivity").GetString());
    }

    [Fact]
    public void ExplicitMicrophoneCanBeRepairedAndSurvivesImportAndConcurrentSave()
    {
        var settings = new Settings();
        var original = Create(SpeechSource.Microphone);
        settings.Routines.Items = [original];
        var repair = new ReferenceRepair([], [new() { Id = "NewInput", Name = "USB" }], _ => true);
        var issue = Assert.Single(repair.Scan(settings));
        Assert.Equal(ReferenceKind.Input, issue.Kind);
        var candidate = Assert.IsType<Settings>(repair.Prepare(settings, issue, "NewInput"));
        Assert.Equal(Input, original.Speech!.MicrophoneId);
        Assert.Empty(repair.Scan(candidate));
        var restored = SettingsTransferService.ParseImportedSettings(SettingsTransferService.SerializeSettings(candidate), settings, true);
        var patch = SettingsSavePatch.Capture(settings, restored);
        var latest = settings.Clone();
        latest.App.Language = "ja";
        var merged = patch.Apply(latest);
        Assert.Equal("ja", merged.App.Language);
        var changed = Assert.Single(merged.Routines.Items);
        Assert.Equal("NewInput", changed.Speech!.MicrophoneId);
        Assert.NotEqual(original.TriggerFingerprint, changed.TriggerFingerprint);
    }

    [Fact]
    public void SharedSpeechPresetsAndRedactedCliHideLocalIds()
    {
        var routine = Create();
        routine.Speech = routine.Speech! with
        {
            RequireAppCapture = true,
            MicrophoneSensitivity = SpeechSensitivity.Strict,
            MicrophoneMinimumActiveMilliseconds = 224,
        };
        var bytes = new SharedPreset(1, RoutinePreset.From(routine)).Export();
        Assert.DoesNotContain("Private", Encoding.UTF8.GetString(bytes));
        var preset = SharedPreset.Parse(bytes, midi: false).Routine!;
        var mapped = preset.Create("Test", slot => $@"C:\Apps\Local{slot.Index}.exe", slot =>
        {
            Assert.Equal(PresetSlotKind.Input, slot.Kind);
            return new() { Id = "NewInput" };
        });
        Assert.False(mapped.Enabled);
        Assert.Equal(routine.Speech! with { MicrophoneId = "NewInput" }, mapped.Speech);
        foreach (bool json in new[] { false, true })
        {
            string text = CliOutputFormatter.FormatRoutineDetails(routine, json, true);
            Assert.DoesNotContain("Private", text);
            Assert.Contains("Speech", text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(json ? "RequireAppCapture" : "while this app uses an input", text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains(json ? "MicrophoneSensitivity" : "Microphone: Strict", text, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("224", text, StringComparison.Ordinal);
            Assert.Contains(Input, CliOutputFormatter.FormatRoutineDetails(routine, json, false));
        }
    }

    [Fact]
    public void MicrophoneOverridesAreIndependentAndInvalidatePreviousGates()
    {
        var routine = Create();
        var settings = routine.Speech!;
        Assert.Same(settings, settings.ForSource(microphone: true));
        Assert.False(settings.RequireAppCapture);
        var keys = new HashSet<string> { routine.TriggerFingerprint };
        foreach (var changed in new[]
        {
            settings with { RequireAppCapture = true },
            settings with { MicrophoneMinimumActiveMilliseconds = 0 },
            settings with { MicrophoneSensitivity = SpeechSensitivity.Sensitive },
        })
        {
            routine.Speech = changed;
            Assert.True(keys.Add(routine.TriggerFingerprint));
            Assert.Null(routine.ValidateTriggers());
            var saved = JsonSerializer.Serialize(routine, SettingsJson.Options);
            var restored = JsonSerializer.Deserialize<AudioRoutine>(saved, SettingsJson.ImportOptions)!;
            Assert.Equal(changed, Assert.Single(restored.ExpandAutomaticTriggers()).Speech);
            Assert.Same(changed, changed.ForSource(microphone: false));
            var mic = changed.ForSource(microphone: true);
            Assert.Equal(changed.MicrophoneSensitivity ?? settings.Sensitivity, mic.Sensitivity);
            Assert.Equal(changed.MicrophoneMinimumActiveMilliseconds ?? settings.MinimumActiveMilliseconds, mic.MinimumActiveMilliseconds);
            Assert.Equal(changed.RequireAppCapture, mic.RequireAppCapture);
        }
    }

    [Theory]
    [InlineData(SpeechSource.Application)]
    [InlineData(SpeechSource.Microphone)]
    public void SingleSourceSpeechCannotOverrideTheMicrophone(SpeechSource source)
    {
        var routine = Create(source);
        var settings = routine.Speech!;
        Assert.Equal(source == SpeechSource.Application, (settings with { RequireAppCapture = true }).IsValid);
        foreach (var invalid in new[]
        {
            settings with { MicrophoneMinimumActiveMilliseconds = 32 },
            settings with { MicrophoneSensitivity = SpeechSensitivity.Strict },
        })
        {
            routine.Speech = invalid;
            Assert.NotNull(routine.ValidateTriggers());
            Assert.Empty(routine.ExpandAutomaticTriggers());
            Assert.Throws<InvalidDataException>(() => RoutinePreset.From(routine).Validate());
        }
    }

    [Fact]
    public void SpeechStartersAreDisabledAndRequireOnlyLocalAppChoices()
    {
        foreach (var preset in new[] { RoutinePreset.Speaking, RoutinePreset.Conversation })
        {
            var routine = preset.Create("Test", slot => $@"C:\Apps\Local{slot.Index}.exe", _ => throw new InvalidOperationException());
            Assert.False(routine.Enabled);
            Assert.True(routine.RestorePreviousAudioOnDeactivate);
            Assert.Null(routine.Speech!.MicrophoneId);
            Assert.True(Assert.Single(routine.AppAudioRules!).Duck);
            Assert.Null(routine.ValidateTriggers());
            Assert.Equal(routine.Speech.Source == SpeechSource.Microphone, string.IsNullOrEmpty(routine.TriggerAppPath));
        }
    }

    [Fact]
    public void InvalidSpeechNeverBecomesPlainPlayback()
    {
        var routine = Create();
        var settings = routine.Speech!;
        foreach (var invalid in new[]
        {
            settings with { QuietMilliseconds = 99 },
            settings with { QuietMilliseconds = 10001 },
            settings with { MinimumActiveMilliseconds = -1 },
            settings with { MinimumActiveMilliseconds = 5001 },
            settings with { CooldownMilliseconds = -1 },
            settings with { CooldownMilliseconds = 30001 },
            settings with { Source = (SpeechSource)99 },
            settings with { Sensitivity = (SpeechSensitivity)99 },
            settings with { MicrophoneSensitivity = (SpeechSensitivity)99 },
            settings with { MicrophoneMinimumActiveMilliseconds = -1 },
            settings with { MicrophoneMinimumActiveMilliseconds = 5001 },
            settings with { MicrophoneId = "control\u0000" },
            settings with { MicrophoneId = " " },
            settings with { Source = SpeechSource.Application },
        })
        {
            routine.Speech = invalid;
            Assert.NotNull(routine.ValidateTriggers());
            Assert.Empty(routine.ExpandAutomaticTriggers());
        }
        routine.Triggers[0] = routine.Triggers[0] with { Speech = settings, PlaybackSignal = new() };
        Assert.NotNull(routine.ValidateTriggers());
        Assert.Empty(routine.ExpandAutomaticTriggers());
        Assert.Throws<InvalidDataException>(() => RoutinePreset.From(routine).Validate());
    }

    [Fact]
    public void ManuallyEditedInvalidReductionsCannotRequestSpeechAnalysis()
    {
        var routine = Create();
        routine.AppAudioRules!.Add(new() { AppPath = Music.ToUpperInvariant(), Duck = true, VolumePercent = 30 });
        Assert.Empty(routine.ExpandAutomaticTriggers());
        routine.AppAudioRules.RemoveAt(1);
        routine.AppAudioRules[0].FadeMilliseconds = -1;
        Assert.Empty(routine.ExpandAutomaticTriggers());
        routine.AppAudioRules[0].FadeMilliseconds = 0;
        routine.AppAudioRules[0].AppPath = "";
        Assert.Empty(routine.ExpandAutomaticTriggers());
    }

    [Fact]
    public void SpeechOnlyPermitsReversibleReductionsOnOtherApplications()
    {
        Action<AudioRoutine>[] edits =
        [
            r => r.RestorePreviousAudioOnDeactivate = false,
            r => r.AppAudioRules![0].AppPath = Chat,
            r => r.AppAudioRules![0].MuteAction = RoutineMuteAction.Mute,
            r => r.AppAudioRules![0].Duck = false,
            r => r.AppAudioRules![0].VolumePercent = 0,
            r => r.AppAudioRules = null,
            r => r.InputMuteAction = RoutineMuteAction.Unmute,
            r => r.OutputVolumePercent = 75,
            r => r.OutputDeviceId = "output",
            r => r.PlaySoundAfterApplying = true,
        ];
        foreach (var edit in edits)
        {
            var routine = Create();
            edit(routine);
            Assert.NotNull(routine.ValidateTriggers());
            Assert.Empty(routine.ExpandAutomaticTriggers());
            Assert.Throws<InvalidDataException>(() => RoutinePreset.From(routine).Validate());
        }
    }
}
