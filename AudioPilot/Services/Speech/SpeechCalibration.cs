using AudioPilot.Models;

namespace AudioPilot.Services.Speech;

internal enum CalibrationStage { Quiet, Prompt, Speaking, Complete, Interrupted }
internal enum CalibrationOutcome { Keep, Suggest, WeakSpeech, Background, Timing, Interrupted }
internal readonly record struct CalibrationResult(CalibrationOutcome Outcome,
    SpeechSensitivity Sensitivity = default, int MinimumMilliseconds = 0);

/// <summary>One optional microphone check. Keeps run lengths, never audio or a history of scores.</summary>
internal sealed class SpeechCalibration
{
    private const int WarmupFrames = 40; // Let capture settle before sampling the room.
    private const int PromptGraceFrames = 8; // Keep replies that start promptly after the cue.
    private const int QuietFrames = 125;
    private const int SpeakingFrames = 234; // About 7.5 s for natural pauses, leaving 2 s of startup slack in the 15 s preview.
    private readonly Lock _sync = new();
    private readonly Evidence[] _bands = new Evidence[3];
    private int _frames;
    private CalibrationStage _stage;

    internal CalibrationStage Stage { get { lock (_sync) return _stage; } }

    internal (CalibrationStage Stage, int Percent) Reading
    {
        get
        {
            lock (_sync)
            {
                const int first = WarmupFrames + QuietFrames;
                const int total = first + PromptGraceFrames + SpeakingFrames;
                int frames = _stage is CalibrationStage.Speaking or CalibrationStage.Complete ? first + _frames : _frames;
                return (_stage, frames * 100 / total);
            }
        }
    }

    // The dispatcher acknowledges the prompt. Never classify the quiet interval as
    // speech just because rendering fell behind the capture thread.
    internal void BeginSpeaking()
    {
        lock (_sync)
        {
            if (_stage != CalibrationStage.Prompt) return;
            _stage = CalibrationStage.Speaking;
            _frames = 0;
        }
    }

    internal void Interrupt()
    {
        lock (_sync)
        {
            if (_frames != 0 || _stage != CalibrationStage.Quiet) _stage = CalibrationStage.Interrupted;
        }
    }

    internal void Observe(float score)
    {
        lock (_sync)
        {
            if (_stage is not (CalibrationStage.Quiet or CalibrationStage.Speaking)) return;
            bool quiet = _stage == CalibrationStage.Quiet;
            int grace = quiet ? WarmupFrames : PromptGraceFrames;
            if (++_frames <= grace) return;
            for (int i = 0; i < _bands.Length; i++)
                _bands[i].Observe(score, SpeechGate.Threshold((SpeechSensitivity)i), quiet);
            if (_frames == grace + (quiet ? QuietFrames : SpeakingFrames))
                _stage = quiet ? CalibrationStage.Prompt : CalibrationStage.Complete;
        }
    }

    internal CalibrationResult Evaluate(SpeechSettings microphone)
    {
        lock (_sync)
        {
            if (_stage != CalibrationStage.Complete) return new(CalibrationOutcome.Interrupted);
            int minimum = microphone.MinimumActiveMilliseconds;
            var current = microphone.Sensitivity;
            int quiet = microphone.QuietMilliseconds;
            ref readonly var baseline = ref _bands[(int)current];
            if (baseline.Separates(minimum, quiet, margin: 0)) return new(CalibrationOutcome.Keep);

            // Keep a deliberate minimum. Only extend a short attack by enough to
            // filter a brief transient, never hide sustained noise behind a long delay.
            CalibrationResult best = new(!_bands[0].HasSpeech ? CalibrationOutcome.WeakSpeech
                : quiet > QuietFrames * 32 || !_bands[0].SupportsMinimum(minimum, 32)
                    ? CalibrationOutcome.Timing : CalibrationOutcome.Background);
            int bestCost = int.MaxValue;
            for (int i = 0; i < _bands.Length; i++)
            {
                ref readonly var band = ref _bands[i];
                int candidate = minimum;
                if (band.NoiseRun >= Math.Max(1, minimum))
                    candidate = band.NoiseRun + 64;
                if (candidate > Math.Max(192, minimum) || !band.Separates(candidate, quiet, margin: 32)) continue;
                int cost = Math.Abs(i - (int)current) * 64 + candidate - minimum;
                if (cost >= bestCost) continue;
                bestCost = cost;
                best = new(CalibrationOutcome.Suggest, (SpeechSensitivity)i, candidate);
            }
            return best;
        }
    }

    private struct Evidence
    {
        private int _noise, _release, _voice;
        private int _releaseRun, _voiceRun;
        private int _frames, _first, _last, _hits;
        internal int NoiseRun;

        internal void Observe(float score, float threshold, bool quiet)
        {
            if (quiet)
            {
                _noise = score >= threshold ? _noise + 32 : 0;
                _release = score < threshold - SpeechGate.ReleaseMargin ? _release + 32 : 0;
                NoiseRun = Math.Max(NoiseRun, _noise);
                _releaseRun = Math.Max(_releaseRun, _release);
                return;
            }
            _voice = score >= threshold ? _voice + 32 : 0;
            _frames++;
            if (_voice > 0)
            {
                if (_hits++ == 0) _first = _frames;
                _last = _frames;
            }
            _voiceRun = Math.Max(_voiceRun, _voice);
        }

        // One isolated cough or click is poor evidence for changing a preset.
        internal readonly bool HasSpeech => _hits >= 12 && _last - _first >= 32 && _voiceRun >= 96;
        internal readonly bool SupportsMinimum(int minimum, int margin) => _voiceRun >= minimum + margin;

        // A background below the opening threshold can still prevent release.
        internal readonly bool Separates(int minimum, int quiet, int margin) =>
            NoiseRun < Math.Max(1, minimum) && _releaseRun >= Math.Max(1, quiet) &&
            HasSpeech && SupportsMinimum(minimum, margin);
    }
}
