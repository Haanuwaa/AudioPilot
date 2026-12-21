using System.Diagnostics;
using AudioPilot.Models;
using AudioPilot.Services.Speech;
using AudioPilot.Tests.Helpers;
using NAudio.CoreAudioApi;

namespace AudioPilot.Tests.Services.Audio;

[Trait(TestCategories.Name, TestCategories.Integration)]
[Collection("AudioHardwareStressIsolation")]
public sealed class SpeechHardwareTests
{
    [AudioHardwareFact]
    public async Task SyntheticPlayerSpeechIsDetectedInTheSelectedProcessOnly()
    {
        if (!TestExecutionGuards.RequireAudioHardwareEnabled(nameof(SyntheticPlayerSpeechIsDetectedInTheSelectedProcessOnly)) ||
            !OperatingSystem.IsWindowsVersionAtLeast(10, 0, 20348) || !SpeechAnalysis.IsAvailable ||
            !TestExecutionGuards.RequireDefaultAudioEndpoints(nameof(SyntheticPlayerSpeechIsDetectedInTheSelectedProcessOnly),
                (DataFlow.Render, Role.Multimedia))) return;
        // One disposable child with a known PID. Never enumerate or subscribe to other players.
        string executable = Path.Combine(Environment.SystemDirectory, @"WindowsPowerShell\v1.0\powershell.exe");
        using var player = Process.Start(new ProcessStartInfo(executable)
        {
            UseShellExecute = false,
            CreateNoWindow = true,
            WindowStyle = ProcessWindowStyle.Hidden,
            ArgumentList =
            {
                "-NoProfile", "-NonInteractive", "-Command",
                "$ErrorActionPreference='Stop'; $voice=New-Object -ComObject SAPI.SpVoice; $voice.Volume=25; Start-Sleep -Milliseconds 1400; " +
                "$null=$voice.Speak('Audio Pilot is testing speech detection. The volume will remain unchanged.'); Start-Sleep -Seconds 2"
            }
        });
        Assert.NotNull(player);
        SpeechSettings settings = new();
        try
        {
            long? started = SpeechInput.Resolve(executable, player.Id);
            Assert.NotNull(started);
            Assert.Null(SpeechAnalysis.Subscribe(executable, settings, player.Id, started));
            SpeechAnalysis.Authorize(executable, settings);
            using var lease = SpeechAnalysis.Subscribe(executable, settings, player.Id, started);
            Assert.NotNull(lease);
            bool detected = false;
            bool received = false;
            var timeout = Stopwatch.StartNew();
            while (!player.HasExited && timeout.Elapsed < TimeSpan.FromSeconds(12))
            {
                if (lease.State is { } state) { detected |= state; received = true; }
                await Task.Delay(32, TestContext.Current.CancellationToken);
            }
            if (player.HasExited) Assert.True(player.ExitCode == 0, $"Synthetic speech player failed with exit code {player.ExitCode}.");
            Assert.True(received, "Process loopback did not supply a complete analysis frame.");
            Assert.True(detected, "The synthetic sentence was not detected.");
            SpeechAnalysis.StopAll();
            Assert.Null(lease.State);
        }
        finally { SpeechAnalysis.StopAll(); }
    }

    [AudioHardwareFact]
    public async Task DefaultMicrophoneProducesFramesWithoutChangingMuteOrLevel()
    {
        if (!TestExecutionGuards.RequireAudioHardwareEnabled(nameof(DefaultMicrophoneProducesFramesWithoutChangingMuteOrLevel)) ||
            !SpeechAnalysis.IsAvailable ||
            !TestExecutionGuards.RequireDefaultAudioEndpoints(nameof(DefaultMicrophoneProducesFramesWithoutChangingMuteOrLevel),
                (DataFlow.Capture, Role.Console))) return;
        using var devices = new MMDeviceEnumerator();
        using var mic = devices.GetDefaultAudioEndpoint(DataFlow.Capture, Role.Console);
        var volume = mic.AudioEndpointVolume;
        bool muted = volume.Mute;
        float level = volume.MasterVolumeLevelScalar;
        SpeechSettings settings = new() { Source = SpeechSource.Microphone };
        try
        {
            SpeechAnalysis.Authorize(null, settings);
            using var lease = SpeechAnalysis.Subscribe(null, settings, 0, null);
            Assert.NotNull(lease);
            bool received = false;
            var time = Stopwatch.StartNew();
            while (time.Elapsed < TimeSpan.FromSeconds(9.8))
            {
                received |= lease.State.HasValue;
                await Task.Delay(40, TestContext.Current.CancellationToken);
            }
            SpeechAnalysis.StopAll();
            Assert.Null(lease.State);
            Assert.Equal(muted, volume.Mute);
            Assert.Equal(level, volume.MasterVolumeLevelScalar, 4);
            Assert.Equal(!muted, received);
        }
        finally { SpeechAnalysis.StopAll(); }
    }
}
