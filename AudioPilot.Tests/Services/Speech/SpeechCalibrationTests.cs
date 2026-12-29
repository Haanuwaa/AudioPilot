using AudioPilot.Models;
using AudioPilot.Services.Speech;

namespace AudioPilot.Tests.Services.Speech;

public sealed class SpeechCalibrationTests
{
    private static CalibrationResult Check(float background, float speech, int transient = 0, SpeechSettings? settings = null,
        int voiceFrames = 234)
    {
        var calibration = new SpeechCalibration();
        settings ??= new();
        var gate = new SpeechGate(settings, null) { Calibration = calibration };
        long tick = 0;
        void Frames(float score, int count)
        {
            for (int i = 0; i < count; i++) gate.Observe(score, tick += 32);
        }

        Frames(1, 40); // Startup sound must not contaminate the background.
        Frames(background, 125 - transient);
        Frames(1, transient);
        Assert.Equal(CalibrationStage.Prompt, calibration.Stage);
        Frames(1, 30); // A stalled dispatcher has not presented the speech prompt yet.
        Assert.Equal(CalibrationStage.Prompt, calibration.Stage);
        calibration.BeginSpeaking();
        Frames(1, 8);
        Frames(speech, voiceFrames);
        Frames(0, 234 - voiceFrames);
        Assert.Equal(CalibrationStage.Complete, calibration.Stage);
        return calibration.Evaluate(settings);
    }

    [Fact]
    public void ShortRepliesImmediatelyAfterThePromptCount()
    {
        var check = new SpeechCalibration();
        Assert.Equal((CalibrationStage.Quiet, 0), check.Reading);
        for (int i = 0; i < 165; i++) check.Observe(0);
        Assert.Equal((CalibrationStage.Prompt, 40), check.Reading);
        check.BeginSpeaking();
        Assert.Equal((CalibrationStage.Speaking, 40), check.Reading);
        // Two replies starting about 0.4s and 1.7s after the visual cue.
        for (int i = 0; i < 242; i++) check.Observe(i is >= 12 and < 23 or >= 52 and < 63 ? .85f : 0);
        Assert.Equal((CalibrationStage.Complete, 100), check.Reading);
        Assert.Equal(CalibrationOutcome.Keep, check.Evaluate(new()).Outcome);
    }

    [Fact]
    public void AllowsTimeToReadThePromptAndPauseBetweenReplies()
    {
        var check = new SpeechCalibration();
        for (int i = 0; i < 165; i++) check.Observe(0);
        check.BeginSpeaking();
        // The second phrase begins six seconds after the cue.
        for (int i = 0; i < 241; i++) check.Observe(i is >= 102 and < 114 or >= 188 and < 201 ? .85f : 0);
        Assert.Equal((CalibrationStage.Speaking, 99), check.Reading);
        check.Observe(0);
        Assert.Equal((CalibrationStage.Complete, 100), check.Reading);
        Assert.Equal(CalibrationOutcome.Keep, check.Evaluate(new()).Outcome);
    }

    [Fact]
    public void MarginalSpeechWithASilentBackgroundDoesNotBlameNoise()
    {
        var check = new SpeechCalibration();
        for (int i = 0; i < 165; i++) check.Observe(0);
        check.BeginSpeaking();
        for (int i = 0; i < 242; i++) check.Observe(i >= 40 && i % 20 < 5 ? .4f : 0);
        Assert.Equal(CalibrationOutcome.Timing, check.Evaluate(new() { MinimumActiveMilliseconds = 160 }).Outcome);
    }

    [Fact]
    public void KeepsGoodSettingsAndMakesNoGuessForSilenceOrOverlappingScores()
    {
        Assert.Equal(CalibrationOutcome.Keep, Check(.06f, .53f).Outcome);
        Assert.Equal(CalibrationOutcome.Keep, Check(.06f, .53f, 2).Outcome);
        Assert.Equal(CalibrationOutcome.WeakSpeech, Check(0, 0).Outcome);
        Assert.Equal(CalibrationOutcome.Background, Check(.9f, .95f).Outcome);
        Assert.Equal(CalibrationOutcome.Background, Check(.4f, .45f).Outcome);
    }

    [Fact]
    public void DoesNotTuneForOneShortBurstOrMislabelLongTimingsAsNoise()
    {
        Assert.Equal(CalibrationOutcome.WeakSpeech, Check(0, .4f, voiceFrames: 24).Outcome);
        Assert.Equal(CalibrationOutcome.Timing, Check(0, .9f, settings: new() { QuietMilliseconds = 4001 }).Outcome);
        Assert.Equal(CalibrationOutcome.Timing, Check(0, .9f, settings: new() { MinimumActiveMilliseconds = 5000 }, voiceFrames: 156).Outcome);
    }

    [Fact]
    public void ChecksReleaseAsWellAsOpeningAndPreservesDeliberateTiming()
    {
        Assert.Equal(new(CalibrationOutcome.Suggest, SpeechSensitivity.Sensitive, 96), Check(.02f, .4f));
        // A score of .4 cannot open Balanced, but can keep it open indefinitely.
        Assert.Equal(new(CalibrationOutcome.Suggest, SpeechSensitivity.Strict, 96), Check(.4f, .8f));
        Assert.Equal(new(CalibrationOutcome.Suggest, SpeechSensitivity.Balanced, 160), Check(0, .8f, 3));
        Assert.Equal(CalibrationOutcome.Background, Check(0, .8f, 6).Outcome);
        Assert.Equal(new(CalibrationOutcome.Suggest, SpeechSensitivity.Sensitive, 320),
            Check(0, .4f, settings: new() { MinimumActiveMilliseconds = 320 }));
    }

    [Theory]
    [InlineData(70)]
    [InlineData(165)]
    [InlineData(245)]
    public void DropsTheWholeComparisonOnAnyDiscontinuity(int frames)
    {
        var calibration = new SpeechCalibration();
        var gate = new SpeechGate(new(), null) { Calibration = calibration };
        for (int i = 0; i < frames; i++)
        {
            if (i == 165) calibration.BeginSpeaking();
            gate.Observe(0, i * 32);
        }
        gate.Observe(.9f, frames * 32 + 310);
        calibration.BeginSpeaking();
        Assert.Equal(CalibrationStage.Interrupted, calibration.Stage);
        Assert.Equal(CalibrationOutcome.Interrupted, calibration.Evaluate(new()).Outcome);
    }

    [Fact]
    public void RejectsApplicationOnlyCalibrationWithoutOpeningASource()
    {
        SpeechPreviewReport? latest = null;
        using var lease = SpeechAnalysis.StartTest(null, new(), report => latest = report, new());
        Assert.True(latest?.Unavailable);
    }
}
