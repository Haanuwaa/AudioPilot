# Speech detector implementation

AudioPilot runs [Silero VAD v6.3][release] locally. The desktop assembly contains the original MIT-licensed
`silero_vad_16k_op15.onnx` file. The CLI and updater have no model dependency. See the
[third-party notices](../THIRD-PARTY-NOTICES.txt) for attribution.

## Runtime and packaging

- [SpeechDetector](../AudioPilot/Services/Speech/SpeechDetector.cs) implements this one graph in managed C#.
  There is no native inference runtime, GPU dependency, model downloader or dynamic graph interpreter.
- The desktop build embeds 1,250,932 bytes. A custom build with `-p:IncludeSpeechModel=false` omits the model.
  Official portable and installer profiles require exactly one copy of the pinned model in `AudioPilot.dll`.
  Checking availability uses assembly metadata. First use loads and verifies the shared weights.
- Each source owns its own detector. Feed 512 contiguous mono samples at 16 kHz per call. The model keeps
  64 prior samples and recurrent state between calls. Consecutive all-zero windows, including those prior
  samples, reuse the encoder's contribution to the LSTM gates. The recurrent state still advances on
  every frame. Reset on lost continuity and dispose
  when the source stops. Both operations clear the sample, feature and state buffers. Only weights are shared.
- The output is a speech score. Recorded dialogue, sung vocals and synthesized speech can all score highly.
  The model cannot identify a speaker, determine whether someone is live or distinguish individual browser tabs.

## Guided microphone check

The optional [check](../AudioPilot/Services/Speech/SpeechCalibration.cs) uses the existing microphone
preview and the same source permission. It never starts a second detector or subscribes to app audio.
It keeps counters for each preset, without retaining a recording or score history. After a 40-frame
startup period it measures four seconds of background. It waits for the editor to show the speaking
prompt and allows eight frames (256 ms) for the transition before measuring about 7.5 seconds of
speech. The example phrases are optional. Progress follows received frames, so a delay cannot count as speech or silence.

Background scores must never reach the opening threshold for the full activation time. They must also
fall below the lower release threshold for the configured quiet time. Speech must sustain the configured minimum
and have evidence spread over at least a second. A suggestion can extend a short minimum to filter
a brief spike, up to 192 ms. It cannot shorten the minimum. The check discards interrupted samples
and leaves ambiguous results for manual testing. It does not estimate a false-positive rate or test
cooldown, routine delays or fade timing.

## Updating the pin

The upstream [model file][model] is pinned to commit `63d4a2a7bfce8cd9bb39ed8fa0afcb5236d73e01`.
Expected SHA-256 is `59892301A48E373121FF29EF512598B4E5FF7EBBA1A461E05D490FB3C21B354B`.
The runtime and [release inventory](../scripts/lib/ReleaseDependencies.ps1) independently verify the embedded bytes.

A new ONNX export can change initializer positions, even if its tensors have identical shapes. Before changing
the pin, review the upstream graph and [streaming wrapper][wrapper]. Update the raw byte offsets used by
`Weights` only after verifying each initializer name, type, shape and order. This export uses:

| Stage | ONNX initializer | Expected shape |
| --- | --- | --- |
| STFT | `model.stft.forward_basis_buffer` | 258 × 1 × 256 |
| Encoder | `model.encoder.{0..3}.reparam_conv.weight` | 128 × 129 × 3, 64 × 128 × 3, 64 × 64 × 3, 128 × 64 × 3 |
| Encoder bias | `model.encoder.{0..3}.reparam_conv.bias` | 128, 64, 64, 128 |
| Recurrent weights | `model.decoder.rnn.weight_ih`, `weight_hh` | 512 × 128 each |
| Recurrent biases | `model.decoder.rnn.bias_ih`, `bias_hh` | 512 each |
| Output | `model.decoder.decoder.2.weight`, `bias` | 1 × 128 × 1 and 1 |

Update the SPDX package identity, license and tests along with the resource. Verify the release metadata with
`pwsh -File scripts/tests/test-release-metadata.ps1` and inspect the runtime dependency in the resulting SBOM.

## Validation

The [speech accuracy study](SPEECH_ACCURACY.md) compares sensitivities and minimum durations on
public speech, environmental recordings, music and mixtures.

[Detector tests](../AudioPilot.Tests/Services/Speech/SpeechDetectorTests.cs) compare an entirely synthetic
harmonic signal with reference ONNX Runtime CPU outputs across frames, interleaved streams and resets.
They require the default model-enabled build. The native Windows ARM64 job in [CI](../.github/workflows/ci.yml)
runs these tests as part of the unit suite. The score tolerance is 0.0002. This checks numerical behavior
across processor architectures. Microphone drivers and process loopback need separate hardware checks.
For a new model, regenerate reference values independently, using the exact same frame boundaries,
64-sample context, initial state and sample-rate tensor.

The DSP benchmark suite includes [SpeechDetectorBenchmarks](../AudioPilot.Benchmarks/SpeechDetectorBenchmarks.cs).
All cases use 32 ms frames and report managed allocations after initialization. `AnalyzeFrame` isolates
inference on a synthetic tone. `AnalyzeDigitalSilence` measures consecutive all-zero frames.
`QueueDetectAndGate` feeds the same tone through the bounded PCM queue in packets, converts it to floats,
clears the frame and updates one trigger. These benchmarks run without opening an audio device.
Windows format conversion can produce nonzero samples even when a process renders silence.
Measure live capture, driver conversion, worker scheduling and end-to-end ducking separately
before estimating CPU or battery savings.

[release]: https://github.com/snakers4/silero-vad/releases/tag/v6.3
[model]: https://github.com/snakers4/silero-vad/blob/v6.3/src/silero_vad/data/silero_vad_16k_op15.onnx
[wrapper]: https://github.com/snakers4/silero-vad/blob/v6.3/src/silero_vad/utils_vad.py
