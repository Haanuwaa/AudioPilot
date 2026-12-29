using System.Text.Json;
using AudioPilot.Coordinators;
using AudioPilot.Localization;
using AudioPilot.Logging;
using AudioPilot.Models;
using AudioPilot.Services.Routines;
using AudioPilot.ViewModels;

namespace AudioPilot.Tests.Services.Audio;

public sealed class OutputVolumeCapTests
{
    [Theory]
    [InlineData(.35f, true)]
    [InlineData(.4f, true)]
    [InlineData(.41f, false)]
    [InlineData(float.NaN, false)]
    [InlineData(float.PositiveInfinity, false)]
    [InlineData(-.01f, false)]
    public void UnmuteRequiresAValidLevelWithinTheCap(float level, bool allowed) =>
        Assert.Equal(allowed, OutputVolumeCapPolicy.IsSafeToUnmute(level, 40m));

    [Theory]
    [InlineData("", true, null)]
    [InlineData("   ", true, null)]
    [InlineData("1", true, 1.0)]
    [InlineData("42.5", true, 42.5)]
    [InlineData("42,5", true, 42.5)]
    [InlineData("100", true, 100.0)]
    [InlineData("0", false, null)]
    [InlineData("0.5", false, null)]
    [InlineData("100.1", false, null)]
    [InlineData("-5", false, null)]
    [InlineData("42.55", false, null)]
    [InlineData("abc", false, null)]
    public void TryParseCap_ValidatesRangeAndDecimals(string input, bool expectedValid, double? expectedValue)
    {
        bool valid = OutputVolumeCapPolicy.TryParseCap(input, out decimal? parsed);
        Assert.Equal(expectedValid, valid);
        Assert.Equal(expectedValue.HasValue ? (decimal)expectedValue.Value : null, parsed);
    }

    [Fact]
    public void ResolveCap_MatchesByIdThenUniqueStableIdThenUniqueName()
    {
        CycleDevice[] devices =
        [
            new() { Id = "out-1", Name = "IEMs", StableId = "stable-iem", MaxVolumePercent = 35m },
            new() { Id = "out-2", Name = "Speakers", StableId = "stable-spk" },
            new() { Id = "out-3", Name = "USB Audio", StableId = "stable-dup", MaxVolumePercent = 50m },
            new() { Id = "out-4", Name = "USB Audio", StableId = "stable-dup", MaxVolumePercent = 70m },
        ];

        Assert.Equal(35m, OutputVolumeCapPolicy.ResolveCap(devices, "OUT-1"));
        Assert.Equal(35m, OutputVolumeCapPolicy.ResolveCap(devices, "renamed-id", stableId: "stable-iem"));
        Assert.Equal(35m, OutputVolumeCapPolicy.ResolveCap(devices, "other-id", deviceName: "iems"));
        Assert.Null(OutputVolumeCapPolicy.ResolveCap(devices, "out-2"));
        Assert.Null(OutputVolumeCapPolicy.ResolveCap(devices, "unknown-id", stableId: "stable-dup", deviceName: "USB Audio"));
    }

    [Fact]
    public void ComputeSteppedVolumePercent_EnforcesCapOnStepUpAndClampsAboveCap()
    {
        Assert.Equal(40f, EndpointVolumeOperations.ComputeSteppedVolumePercent(38f, 5m, increase: true, maxVolumePercent: 40m));
        Assert.Equal(40f, EndpointVolumeOperations.ComputeSteppedVolumePercent(40f, 5m, increase: true, maxVolumePercent: 40m));
        Assert.Equal(40f, EndpointVolumeOperations.ComputeSteppedVolumePercent(70f, 5m, increase: false, maxVolumePercent: 40m));
        Assert.Equal(35f, EndpointVolumeOperations.ComputeSteppedVolumePercent(40f, 5m, increase: false, maxVolumePercent: 40m));
    }

    [Fact]
    public void CycleDevice_MaxVolumePercent_ClonesDisplaysSerializesAndReconciles()
    {
        var uncapped = new CycleDevice { Id = "out-1", Name = "Speakers", DisplayOrder = 1 };
        Assert.Equal("1. Speakers", uncapped.DisplayName);
        string uncappedJson = JsonSerializer.Serialize(uncapped, SettingsJson.Options);
        Assert.DoesNotContain("MaxVolumePercent", uncappedJson, StringComparison.Ordinal);

        var capped = new CycleDevice { Id = "out-2", Name = "Headphones", StableId = "stable-hp", DisplayOrder = 2, MaxVolumePercent = 40.5m };
        Assert.Contains("40.5%", capped.DisplayName, StringComparison.Ordinal);
        CycleDevice cloned = capped.Clone();
        Assert.Equal(40.5m, cloned.MaxVolumePercent);

        string cappedJson = JsonSerializer.Serialize(capped, SettingsJson.Options);
        Assert.Contains("\"MaxVolumePercent\": 40.5", cappedJson, StringComparison.Ordinal);
        CycleDevice? roundTripped = JsonSerializer.Deserialize<CycleDevice>(cappedJson, SettingsJson.Options);
        Assert.NotNull(roundTripped);
        Assert.Equal(40.5m, roundTripped.MaxVolumePercent);

        CycleDevice activeInventoryMatch = new() { Id = "out-2", Name = "Headphones (Updated)", StableId = "stable-hp" };
        CycleDevice reconciled = AppViewModelDeviceCycleHelper.ReconcilePersistedDevice(capped, [activeInventoryMatch]);
        Assert.Equal("Headphones (Updated)", reconciled.Name);
        Assert.Equal(40.5m, reconciled.MaxVolumePercent);

        Assert.False(AppSettingsWorkflowCoordinator.AreCycleListsEquivalent([capped], [new CycleDevice { Id = "out-2", Name = "Headphones", MaxVolumePercent = 50m }]));
        Assert.True(AppSettingsWorkflowCoordinator.AreCycleListsEquivalent([capped], [capped.Clone()]));
    }

    [Fact]
    public void SettingsValidationAndCommitValidator_RejectInvalidOutputAndInputVolumeCaps()
    {
        var validSettings = new Settings();
        validSettings.DeviceSwitching.Output.CycleDevices =
        [
            new() { Id = "out-1", Name = "IEMs", MaxVolumePercent = 40.0m },
        ];
        SettingsValidationService.Normalize(validSettings);
        Assert.Equal("40", validSettings.DeviceSwitching.Output.CycleDevices[0].MaxVolumePercent!.Value.ToString(System.Globalization.CultureInfo.InvariantCulture));
        Assert.False(SettingsCommitValidator.Validate(validSettings).HasBlockingIssues);

        var invalidSettings = new Settings();
        invalidSettings.DeviceSwitching.Output.CycleDevices =
        [
            new() { Id = "out-1", Name = "IEMs", MaxVolumePercent = 0m },
            new() { Id = "out-2", Name = "Speakers", MaxVolumePercent = 42.55m },
        ];
        invalidSettings.DeviceSwitching.Input.CycleDevices =
        [
            new() { Id = "in-1", Name = "Mic", MaxVolumePercent = 50m },
        ];

        SettingsValidationService.Normalize(invalidSettings);
        SettingsDiagnosticsResult diagnostics = SettingsValidationService.EvaluateDiagnostics(invalidSettings, [], [], includeDeviceAvailability: false);
        Assert.Contains(diagnostics.Warnings, static warning => warning.Code == "invalid-output-volume-cap-0");
        Assert.Contains(diagnostics.Warnings, static warning => warning.Code == "invalid-output-volume-cap-1");
        Assert.Contains(diagnostics.Warnings, static warning => warning.Code == "invalid-input-volume-cap-0");

        SettingsCommitValidationResult commitResult = SettingsCommitValidator.Validate(invalidSettings);
        Assert.True(commitResult.HasBlockingIssues);
    }

    [Fact]
    public void ConfigureOutputVolumeCaps_RetainsUncappedDevicesSoDuplicateNamesDoNotInheritCap()
    {
        using var audio = new AudioDeviceService();
        audio.ConfigureOutputVolumeCaps(
        [
            new() { Id = "out-1", Name = "USB Audio", MaxVolumePercent = 40m },
            new() { Id = "out-2", Name = "USB Audio", MaxVolumePercent = null },
        ]);

        Assert.Equal(40m, audio.GetOutputVolumeCap("out-1", deviceName: "USB Audio"));
        Assert.Null(audio.GetOutputVolumeCap("out-2", deviceName: "USB Audio"));
        Assert.Null(audio.GetOutputVolumeCap("out-3", deviceName: "USB Audio"));
    }

    [Fact]
    public void RoutineEndpointVolumeService_EvaluatesLiveCapOnRestore()
    {
        decimal? liveCap = null;
        var endpoint = new FakeVolumeEndpoint { Volume = 0.8f };
        var result = RoutineEndpointVolumeService.Apply(
            () => endpoint,
            Logger.Instance,
            percent: 30m,
            captureRestore: true,
            operationId: "live-cap-routine-test",
            getMaxVolumePercent: () => liveCap);

        Assert.True(result.Success);
        Assert.Equal(0.3f, endpoint.Volume, 3);

        liveCap = 40m;
        using var change = result.Change!;
        change.Restore();
        Assert.Equal(0.4f, endpoint.Volume, 3);
    }

    [Fact]
    public void AppMessagesTranslate_TranslatesCappedOutputVolumeOverlayInSpanish()
    {
        var spanish = new LocalizationService("es");
        string translated = AppMessages.Translate("Output volume 40% (Max 40%)", spanish);
        Assert.Equal("Volumen de salida: 40% (Máx. 40%)", translated);
    }

    [Fact]
    public void RoutineEndpointVolumeService_ClampsAppliedAndRestoredVolumeToCap()
    {
        var endpoint = new FakeVolumeEndpoint { Volume = 0.8f };
        var result = RoutineEndpointVolumeService.Apply(
            () => endpoint,
            Logger.Instance,
            percent: 75m,
            captureRestore: true,
            operationId: "cap-routine-test",
            getMaxVolumePercent: () => 40m);

        Assert.True(result.Success);
        Assert.Equal(0.4f, endpoint.Volume, 3);
        using var change = result.Change!;
        change.Restore();
        Assert.Equal(0.4f, endpoint.Volume, 3);
    }

    private sealed class FakeVolumeEndpoint : IRoutineVolumeEndpoint
    {
        private float _volume;
        public string Id { get; } = "fake-output-cap-endpoint";
        public float Volume
        {
            get => _volume;
            set => _volume = value;
        }
        public Guid NotificationGuid { get; set; }
        public event Action<Guid, float>? Changed;
        public void RaiseChanged(Guid context, float volume) => Changed?.Invoke(context, volume);
        public void Dispose() { }
    }
}
