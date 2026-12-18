# Speech detection accuracy study

**Balanced with 96 ms minimum speech is a reasonable starting point.** Try Strict with 128 ms if brief sounds
keep lowering the music. Try Sensitive if quiet replies often fail to register. A longer minimum can miss
short words and always delays the earliest possible response.

These offline checks use the [managed detector](SPEECH_MODEL.md) and the production
[SpeechGate](../AudioPilot/Services/Speech/SpeechCapture.cs). The first study uses 400 original public
recordings, including speech in eight languages. The [continuous study](#continuous-speech-pauses-and-handoffs)
tests how detector state affects the next turn. Follow-up studies cover [meetings and quiet replies](#meetings-quiet-replies-and-timing)
and [singing and speech over music](#singing-and-speech-over-music). These tests used public recordings
without opening a microphone or joining a call.

## Results

Each number counts clips that opened the gate at least once. A higher count is desirable for speech
and undesirable for environmental sounds or instrumental music. The first pass reset both detector and
gate before each clip. All clips used the same 1,000 ms quiet time and zero cooldown.

| Sensitivity | Minimum | Sentences / 96 | Words / 200 | Words at −40 dBFS / 200 | Words at −50 dBFS / 200 | Environment / 96 | Instrumentals / 7 |
| --- | ---: | ---: | ---: | ---: | ---: | ---: | ---: |
| Sensitive | 96 ms | 96 | 199 | 194 | 160 | 19 | 3 |
| Balanced | 64 ms | 96 | 199 | 191 | 136 | 18 | 3 |
| Balanced | 96 ms | 96 | 199 | 188 | 124 | 14 | 3 |
| Balanced | 128 ms | 96 | 199 | 181 | 116 | 11 | 1 |
| Balanced | 160 ms | 96 | 197 | 179 | 101 | 9 | 1 |
| Balanced | 256 ms | 96 | 187 | 159 | 59 | 2 | 1 |
| Strict | 96 ms | 96 | 198 | 171 | 63 | 11 | 1 |
| Strict | 128 ms | 96 | 196 | 165 | 52 | 6 | 1 |

At Balanced and 96 ms, each language had 12 of 12 sentence detections in every condition below.
Long sentences offer many opportunities to trigger. The one-word clips expose the trade-offs more clearly.

| Speech condition | Sentences / 96 | English words / 200 |
| --- | ---: | ---: |
| Original | 96 | 199 |
| Peak normalized to −40 dBFS | 96 | 188 |
| Peak normalized to −50 dBFS | 96 | 124 |
| Vacuum cleaner at +10 dB speech-to-noise ratio | 96 | 198 |
| Vacuum cleaner at 0 dB | 96 | 191 |
| Drum and bass instrumental at 0 dB | 96 | 196 |

### What activated unexpectedly

- At Balanced and 96 ms, 6 of 8 coughs, 3 of 8 laughs, 3 of 8 sneezes and 2 of 8 dog clips triggered.
  The other eight environmental categories had no triggers in this pass.
- The three instrumental examples that triggered were `nutcracker`, `sweetwaltz` and `vibeace`.
  Increasing Balanced to 128 ms left only `vibeace`. The separate vocal track `fishin` also triggered.
  The detector can respond to singing or recorded speech, including speech in another tab of a shared browser.
- An already open stream can behave differently. After 32 silent frames (1,024 ms) before each clip,
  Balanced at 96 ms triggered on 198 words, 21 environmental clips and three instrumentals. Those 21 included
  one breathing and one vacuum clip. Strict at 128 ms triggered on 197 words, 11 environmental clips and
  one instrumental. Keyboard, click, knock and alarm clips stayed closed at Balanced and 96 ms in both passes.

## Reproduction

The run used Windows x64, .NET SDK 11.0.101 and FFmpeg 9.1. Obtain recordings from their respective publishers
under their terms. The repository does not include the recordings.

1. **Sentences.** From Google's [FLEURS test archives][fleurs] at revision
   `70bb2e84b976b7e960aa89f1c648e09c59f894dd`, take the first 12 WAV files in tar order from each
   `data/<locale>/audio/test.tar.gz`. Use `cmn_hans_cn`, `de_de`, `en_us`, `es_419`, `fr_fr`, `ja_jp`,
   `pt_br` and `ru_ru`. These are read utterances in Mandarin, German, English, Latin American Spanish,
   French, Japanese, Brazilian Portuguese and Russian.
2. **Words.** Use the [TensorFlow mini Speech Commands archive][commands] described in the
   [keyword tutorial][tutorial]. Select the first 25 WAV filenames in ordinal order for each of
   `down`, `go`, `left`, `no`, `right`, `stop`, `up` and `yes`. This sample spans 57 speaker identifiers.
   Archive SHA-256 is `49650F2341B26D886B46B3F4FB8FED59E30300B17550F1EE4A768B3106CF93A0`.
3. **Environmental clips.** Use [ESC-50][esc] by Karol J. Piczak (CC BY-NC), revision
   `33c8ce9eb2cf0b1c2f8bcf322eb349b6be34dbb6`. For each category in `meta/esc50.csv`, sort by filename
   and take the first eight. The selected categories are `breathing`, `clock_alarm`, `coughing`, `dog`,
   `door_wood_knock`, `keyboard_typing`, `laughing`, `mouse_click`, `rain`, `sneezing`, `vacuum_cleaner`
   and `washing_machine`.
4. **Music.** Use the [librosa 0.11.0 example registry][music] with the standard `.ogg` files for
   `brahms`, `choice`, `nutcracker`, `pistachio`, `sweetwaltz`, `trumpet`, `vibeace` and `fishin`.
   Check each download against `registry.txt`.

Decode each clip with `ffmpeg -i INPUT -map 0:a:0 -ac 1 -ar 16000 -c:a pcm_s16le -f s16le OUT`.
For each speech set sorted by locale or word, then filename, cycle through the eight vacuum recordings in filename
order. Start the background track at sample zero, repeat as needed and trim to the exact speech length. The music
mixes use `choice` instead. For a target ratio of `r` dB, multiply the background by
`RMS(speech) / RMS(background) × 10^(-r/20)`, including pauses in both RMS calculations. Add and peak-normalize
the mixture to −3 dBFS. Create quiet variants independently from original speech. Round adjusted samples to the
nearest signed 16-bit value.

For each full 512-sample frame, divide samples by 32,768, call `SpeechDetector.Process`, then pass the score
to `SpeechGate.Observe` and read the gate at the same simulated timestamp. Advance 32 ms per frame. Ignore incomplete
tails. Test 64, 96, 128, 160 and 256 ms at all three sensitivities. Repeat with 32 silent frames before each clip.
The release boundary is 0.15 below the activation score (0.35 Sensitive, 0.50 Balanced, 0.70 Strict).

## Continuous speech, pauses and handoffs

**Keep 1,000 ms of quiet time as the starting point.** In a continuous two-source conversation,
750 ms let the gate close during more short pauses. At 1,250 ms the improvement was small and music or
other sounds mixed with speech more often kept the gate open well after a reply. Try 1,250 ms if a
clean conversation repeatedly fades in and out between speakers. For a noisy source, first try isolating
the voice application from the music.

These tests used 496 public recordings. The detector kept its state across the entire track, including
silence and background sound. The conversation timings were scripted. The tests used neither live calls
nor human annotations of the exact moments when speech started or ended.

### Handoffs

In each word track, 200 pairs of short utterances lasted 16 minutes 41 seconds including pauses. A shared
track fed both voices into one detector. A split track used independent detectors and gates for each side.
The split result was open whenever either gate was open.

| Clean split track, Balanced, 96 ms | Short handoffs without a break | Long pauses that allowed release |
| --- | ---: | ---: |
| 750 ms quiet | 63/73 | 59/59 |
| 1,000 ms quiet | 72/73 | 59/59 |
| 1,250 ms quiet | 73/73 | 59/59 |

Short intervals ran from 128 ms of overlap to 608 ms of silence. Long pauses ranged from 1,504 to 3,008 ms.
The fractions count only pairs where both sides registered. At 1,000 ms, 199/200 opening words and 190/200
replies registered in the split test. Of 80 short pairs, seven lacked coverage on at least one side and
one more had a break. On a shared track 79/80 short pairs registered on both sides with no break. A shared gate
already open for the first voice can cover the reply even when the model misses the second voice.

The multilingual sentence track lasted 18 minutes 35 seconds. All 48 pairs registered on both sides, but
only 13/20 short split handoffs and 17/20 short shared handoffs had no break at 1,000 ms. Longer utterances
can contain pauses near the clip boundaries. The scripted intervals only describe the spacing between clips.

### Speech with continuous background sound

Each row uses the same 200 word pairs on a shared track. Background sound runs through the gaps. **Fresh**
counts first turns with the gate closed just before the turn and open for at least one frame during it.
**Late activity** counts pairs with any gate activity in the final 960 ms of a 2,880 ms post-reply pause.
This can be a lingering activation or a new one.

| Background | Balanced 96 ms fresh | Strict 128 ms fresh | Balanced late activity | Strict late activity |
| --- | ---: | ---: | ---: | ---: |
| None | 199 | 196 | 0 | 0 |
| Room sounds | 186 | 184 | 5 | 1 |
| Instrumental music | 166 | 157 | 26 | 10 |
| Nonverbal human sounds | 161 | 148 | 32 | 19 |

All four columns use 1,000 ms quiet time. With music and Balanced at 96 ms, changing quiet time to 750 ms
reduced late activity to 15/200. Increasing it to 1,250 ms raised late activity to 42/200. A fresh opening
can also come from the background. This is a test of how the gate behaves during playback.

### Continuous controls

These tracks concatenate the original files directly, without added pauses. Each cell gives the number of
openings and percentage of track time with the gate open. The song contains vocals and is reported separately.

| Control | Duration | Balanced 96 ms | Strict 128 ms |
| --- | ---: | ---: | ---: |
| Room sounds | 480 s | 0 / 0% | 0 / 0% |
| Dog and siren | 120 s | 0 / 0% | 0 / 0% |
| Nonverbal human sounds | 360 s | 7 / 3.0% | 5 / 2.2% |
| Instrumentals | 377.5 s | 2 / 1.4% | 1 / 0.4% |
| Vocal song | 133 s | 11 / 60.4% | 12 / 51.5% |

I also tested the three background tracks looped at the same level and duration as the word mixtures, with
the spoken words removed. Balanced opened zero times for room sounds, five times for instrumentals and
20 times for nonverbal sounds. Those inputs alone explain some of the difficulty of mixed audio.

### Reproducing the continuous tracks

Use the same sources and PCM conversion as above, with these changes.

1. Reuse the 96 FLEURS sentences and eight music files. Take Speech Commands entries 26 through 50 per word
   and ESC-50 entries 9 through 20 per category in the same sorted order. Add the categories `clapping`,
   `crying_baby`, `engine` and `siren`. The new sets contain different files, though speakers and recording
   origins can overlap with the first study.
2. Concatenate controls by ordinal category or music key, then filename. Room sounds are keyboard, mouse,
   clock alarm, knock, engine, rain, vacuum and washing machine. Nonverbal sounds are breathing, clapping,
   coughing, crying, laughing and sneezing. The other two categories form the dog and siren control.
3. For each speech clip find the first and last full 10 ms blocks within 24 dB of its strongest block by RMS.
   Keep the range between them plus 20 ms at each end where available. Scale to RMS 2,000 in 16-bit sample
   units and zero-pad to the next whole 32 ms frame.
4. Sort speech by word or locale and filename. For each set of `2N` clips use first-side index `i` from zero
   through `N − 1` and reply index `N + (13i + 11p + 17) mod N`. Use passes `p = 0, 1` for words and
   `p = 0` for sentences. Start with 80 silent frames. Between turns insert the gap in frames at zero-based
   index `(i + 5p) mod 10` from `[-4, 4, 11, 19, 25, 31, 38, 47, 63, 94]`. Negative gaps overlap. Allow 90
   silent frames after each pair. Shared tracks sum both channels with signed 16-bit saturation.
5. For the three background trials, scale the entire corresponding control to RMS 2,000, loop from its start
   and add to the shared track with saturation. Local speech-to-background ratios vary throughout.
6. Score every full frame with the production detector and gate, starting fresh only between tracks.
   A side registers if its gate is open during any frame of that turn. A handoff has no break if the combined
   gate stays open from the last first-turn frame, or reply start if earlier, through the first covered reply
   frame. This measures classifier and gate behavior. Actual fades, routing, scheduling and capture are excluded.

## Meetings, quiet replies and timing

On four English [AMI meetings][ami], the default gate was open for **97.81% of annotated word time**.
That measures how much conversation the gate covered, including the one-second quiet delay.
It does not mean the detector independently recognized that percentage of words.

| Headset mix | Word time covered | Time open in longer gaps | Median opening offset |
| --- | ---: | ---: | ---: |
| Original | 97.81% | 5.25% | 128 ms |
| Opus, 16 kbit/s | 97.76% | 4.72% | 128 ms |
| 8 kHz µ-law | 97.52% | 4.22% | 128 ms |
| Original attenuated 30 dB | 78.31% | 1.90% | 576 ms |

The formats reuse the same 92 minutes of recorded meetings. They simulate codec changes without
network losses, echo cancellation or real device transitions. A gap in the annotations can include
laughter or untranscribed speech.

**Method.** Use [AMI Consortium][ami] manual annotations 1.6.2 and the original mono 16 kHz
`Mix-Headset.wav` files for EN2002a, ES2004a, IS1009a and TS3003a, available from this
[pinned mirror][ami-mirror]. Credit Jean Carletta et al., *The AMI Meeting Corpus: A Pre-announcement*,
MLMI 2005. The recordings and annotations are [CC BY 4.0](https://creativecommons.org/licenses/by/4.0/).
For codec passes, use FFmpeg with `libopus -b:a 16k -application voip` or `-ar 8000 -c:a pcm_mulaw`
and decode back to 16 kHz. For the quiet pass, multiply each original sample by 10 to the power of −1.5
and round to signed 16-bit. Preserve detector state throughout each meeting.

Mark each completed 32 ms frame whose end falls within any positive-length, non-punctuation word
interval across all speakers. Longer gaps exclude the first 63 frames after a marked frame and the
last seven before the next one. Group words across pauses shorter than 47 unmarked frames, retaining
groups with at least three marked frames. This gave 210 groups. The offset measures the time from the
first marked frame to an opening during that group, excluding groups already open or missed.
The original had 183 fresh openings and 17 groups already open. The quiet pass had 143 and six.
Reported offsets exclude capture latency, routine scheduling and volume fades.

### Experimental detection changes

These offline alternatives are outside the shipped detector. The trials used Balanced, 96 ms minimum
speech, 1,000 ms quiet and zero cooldown.

- **Early activation.** Allow two consecutive scores of at least 0.95 to open the gate in 64 ms.
  On the original meetings this advanced 42 matching openings by one frame. Word coverage reached
  97.89%. It also bypasses the configured 96 ms minimum, so users who want a faster response should
  explicitly choose a shorter minimum.
- **Bounded gain.** Multiply only the analysis samples by up to four. The peak envelope takes the
  larger of the current absolute frame peak and 95% of the previous envelope. Below 0.00016 use unity
  gain. Otherwise target 0.025 divided by the envelope, clamped to 1 through 4. Start at unity and
  limit increases to 0.5 per frame. The quiet meeting coverage rose to 80.91%, with 2.71% of gap time
  open. Sensitive without gain reached 85.40% and 4.43% respectively.

For a short-word check, use files 51 through 100 per command in the original Speech Commands ordering.
Play all 400 consecutively in 96-frame slots. Insert each file after 32 silent frames and count any
opening in the next 31 frames. Normalize each file separately for the quiet passes. Detector history
and the file selection differ from the original isolated-clip study.

| Level | Balanced | Sensitive | Experimental bounded gain |
| --- | ---: | ---: | ---: |
| Original | 368 | 380 | 372 |
| Peak −40 dBFS | 318 | 361 | 367 |
| Peak −50 dBFS | 63 | 163 | 295 |
| Peak −60 dBFS | 0 | 2 | 45 |

The gain trade-off also appeared on new environmental examples. Use ESC-50 clips 21 through 28
from each of the 16 continuous-study categories. On 128 individually reset clips with peaks set to
−50 dBFS, gain raised openings from 4 to 9. With the same clips in 224-frame slots after 64 silent
frames each, openings rose from 6 to 10. The early activation rule alone kept both counts unchanged.
A gain limit based on the quietest frame in the preceding second still produced 10 openings after silence.

[ami]: https://groups.inf.ed.ac.uk/ami/download/
[ami-mirror]: https://huggingface.co/datasets/FluidInference/ami-corpus-mirror/tree/722d8891643e1e4dc62cfd0d198fa05a1646c3cc/sdm

## Singing and speech over music

At a peak of −8 dBFS, Balanced opened on 116 of 119 solo singing examples and all 20 spoken
examples from [VocalSet](https://zenodo.org/records/1442513). Strict at 128 ms still opened on
111 singing examples. A stricter threshold cannot reliably separate speech from singing.

| Material at −8 dBFS peak | Balanced openings | Balanced time open | Strict openings |
| --- | ---: | ---: | ---: |
| Full song excerpts | 18/42 | 21.44% | 11/42 |
| Isolated vocal stems | 40/42 | 77.11% | 35/42 |
| Backing stems | 2/42 | 1.10% | 1/42 |

These comparisons use the same 42 excerpts, with each stem combination normalized separately.
The vocal stem can include spoken material. For the explicitly sung VocalSet examples at −48 dBFS
peak, experimental gain raised openings from 44 to 100 of 119.

**Reproduction.** Take the 60 straight, 59 vibrato and 20 spoken files in VocalSet 1.2 under
`data_by_singer/*/excerpts/`. Use the 42 tracks marked CC BY-NC-SA from the seven-second
[MUSDB18 STEMS examples](https://github.com/sigsep/sigsep-mus-db/releases/tag/v0.4.0).
Use stream zero for the mix, stream four for vocals and sum streams one through three for the backing.
Decode to 16 kHz mono floats, normalize peaks, round to signed 16-bit and reset between tracks.

For mixtures use files 51 through 71 per command. At each file index, take the eight commands in the
order listed above. Assign four successive words to each track in
[track list order](https://github.com/sigsep/website/blob/master/content/datasets/assets/tracklist.csv).
Insert one word per trial at frame 63 over the mix or backing at 0 or +10 dB relative to the
background RMS during the one-second word file. Scale both the mixture and its background-only
control using the larger of their two peaks. Exclude a trial if any tested setting opened on the
control in frame 62 or the next 31 frames. Compare Balanced, Strict, Sensitive, bounded gain,
early activation and both experimental changes together. The two experimental changes use Balanced.

With peaks set to −8 dBFS, Balanced opened during 546 of the 559 qualifying trials. Early activation
advanced 154 of those by 32 ms. At −48 dBFS, Balanced opened in 326 of 664 trials, Sensitive in 465
and bounded gain in 567. The 168 words overlap the short-word study. Excluding controls that already
triggered favors easier backgrounds, so the mixture counts should be read alongside the music-only results.

## Interpretation limits

Outside the AMI study, the labels describe whole clips. Meeting word timestamps approximate when people
spoke. Environmental recordings can contain other sounds, and a gate opening on a mixture may come from
either source. These counts cannot establish frame accuracy, speaker identity or performance on a live call.
The selection is small and deterministic. Variants reuse recordings. The codec tests do not measure real
capture, driver conversion, packet loss, echo cancellation or the time to complete a volume fade.

[fleurs]: https://huggingface.co/datasets/google/fleurs
[commands]: https://storage.googleapis.com/download.tensorflow.org/data/mini_speech_commands.zip
[tutorial]: https://www.tensorflow.org/tutorials/audio/simple_audio
[esc]: https://github.com/karoldvl/ESC-50
[music]: https://github.com/librosa/librosa/tree/0.11.0/librosa/util/example_data
