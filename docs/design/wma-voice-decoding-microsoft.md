# Windows Media Audio Voice: Microsoft's output against the decoding supplement

The details behind "What Microsoft's output showed" in [wma-voice-decoding.md](wma-voice-decoding.md#what-microsofts-output-showed). Written on 2026-11-30 by the author of that supplement, from run 46400567394 of `windows-wma-decode.yml` (branch `ci/wma-voice-pcm`, commit 09f224dba).

## The run

- Windows Server 2025 (build 26100.33828), Media Foundation's Source Reader with `WMSPDMOD.DLL` 10.0.26100.33438 ("WMSpeech Decoder DMO"), the probe of `scripts/fixtures/windows/WmaDecodeProbe`.
- **PCM:** the Source Reader's samples of the six `external-windows-wmavoice-*.wma` fixtures and of `voice-config-denoise.asf`, written as floats. The decoder's own output type is 16-bit PCM: every value is a multiple of 1/32,768, and the 16 kbit/s speech fixture has 75 samples at full scale where FFmpeg's output reaches 1.13.
- **Records:** what the Source Reader and the decoder used directly (fed one media object at a time) did with all 35 Voice fixtures.
- **Alignment:** every read starts at time 0 with sample 0, and there is no priming. The comparisons below take the lag of the highest correlation within ±600 samples; it is 0 for ffmpeg 6.1.1's output on all six fixtures.

## The six Windows fixtures

Signal-to-difference ratio of Microsoft's output against three decodes, and the difference's RMS and peak in units of 1/32,768 (LSB):

| Fixture | FFmpeg 6.1.1 (ffmpeg binary) | 5.1.4 reading of the denoise filter | no postfilter |
| --- | --- | --- | --- |
| 16 kbit/s, 16 kHz, speech | 23.2 dB, RMS 518, peak 7,485 | 19.1 dB, RMS 825, peak 7,286 | 20.1 dB, RMS 739, peak 10,762 |
| 16 kbit/s, 16 kHz, tones | 22.5 dB, RMS 600, peak 5,292 | 19.6 dB (lag −1), RMS 835, peak 10,980 | 20.8 dB, RMS 730, peak 6,053 |
| 4 kbit/s, 8 kHz, speech | 15.1 dB, RMS 703, peak 5,844 | 11.3 dB, RMS 1,096, peak 8,040 | 14.3 dB, RMS 770, peak 6,861 |
| 5 kbit/s, 8 kHz, speech | 19.2 dB, RMS 441, peak 5,493 | 14.2 dB, RMS 785, peak 6,352 | 17.1 dB, RMS 566, peak 6,726 |
| 5 kbit/s, 8 kHz, tones | 18.1 dB, RMS 955, peak 12,302 | 17.0 dB (lag −1), RMS 1,087, peak 14,433 | 16.6 dB, RMS 1,128, peak 6,392 |
| 8 kbit/s, 8 kHz, speech | 18.6 dB, RMS 477, peak 5,471 | 15.0 dB, RMS 717, peak 5,025 | 19.5 dB, RMS 428, peak 6,822 |

- The second and third columns are the supplement's throwaway decoder (which matches ffmpeg 6.1.1 at 60 to 116 dB on these files) with the 5.1.4 reading, and with the postfilter left out.
- **The 5.1.4 reading is farther from Microsoft's output than the 6.1.1 reading on every fixture,** by 1.1 to 5.0 dB. The 6.1.1 reading is the closest on five of the six; on the 8 kbit/s fixture (the one with tilt correction) leaving the postfilter out is 0.9 dB closer.
- **No reading matches.** The best is 15 to 23 dB. The first samples of each file agree to about 10⁻⁴ (−0.0013, 0.0031, −0.0032 against −0.0014, 0.0031, −0.0031 at the start of the 16 kHz tone fixture), and the outputs diverge within the first frame.
- **By frame type** (the 16 kHz speech fixture; the 5 kbit/s speech fixture in brackets): hardcoded frames 22.2 dB (25.1) with FFmpeg 6.1.1 against 23.7 (28.4) without the postfilter; frames with a block pitch and pulse sets 23.2 (13 to 16) against 20.1 (13 to 15); frames with a frame pitch 9 to 25 (5 kbit/s, by type) against 10 to 18.
- **By band:** the difference is broadband, 18.6 to 24.7 dB in every band up to 8 kHz on the 16 kHz speech fixture; on the 8 kbit/s fixture 21 to 22 dB below 500 Hz and 7 to 9 dB above 2 kHz with the postfilter, 15 to 16 dB without.
- **Not a postfilter alone:** a linear filter of 41 taps fitted anew for each superframe (by least squares, from FFmpeg's unfiltered synthesis output to Microsoft's) reaches only 22.5 dB (16 kHz speech) and 24.7 dB (8 kbit/s). A difference confined to a postfilter that is linear over a superframe would fit far better, so part of it lies in the excitation or the synthesis. Which part is not determined.
- **The denoise filter's own effect** in the 6.1.1 reading is 18.6 to 23.8 dB (the output with and without it); removing it moves the distance to Microsoft's output by at most 0.1 dB on the 8 kbit/s and 16 kHz speech fixtures and 1.3 dB on the 5 kbit/s speech fixture.

## The denoise strength of 12

`voice-config-denoise.asf` (8 kHz, DC level 9, random excitation fields, strength 12, which FFmpeg refuses): Microsoft outputs 2,880 samples. Against the throwaway decoder with strengths 0, 6 and 11 the ratio is 2.7 to 3.0 dB (correlation 0.69 to 0.72), without the denoise filter 3.2 dB, without the postfilter 5.3 dB (correlation 0.84). On a stream of random fields the decoders diverge too far for the strength's gains to show; which gains Microsoft uses is not determined.

## Records of the other fixtures

The Source Reader stops at the first failed read; the decoder fed directly goes on with the next media object.

| Fixture | Microsoft's decoder | ffmpeg (9.0.2, the run's) |
| --- | --- | --- |
| `voice-11k-two-blocks`, `voice-16k-independent`, `voice-8k-residual`, `voice-config-unreachable`, `voice-superframe-exact-fill` | decoded whole, the same sample counts | the same |
| `voice-config-denoise` | decoded (strength 12) | refused |
| `voice-config-overlap` (four types in a group) | refused at the input type (0x80004005) | decoded, 5,760 samples |
| `voice-config-align`, `-extra`, `-rate`, `-rate-low`, `-size`, `-table` | refused at the input type (0x80004005; `-size` 0x80040205) | refused |
| `voice-lsp-flag-changes` (a valid stream whose packets change the residual LSP flag) | objects 3, 5 and 7 fail, the others decode: 8,460 samples | 11,340 |
| `voice-invalid-superframes` | objects 1, 3 and 5 fail: 7,680 | 10,080 |
| `voice-spillover` | object 4 fails: 7,200 | 7,200 |
| `voice-cache-overflow` | object 2 fails, object 1 gives 1,504 samples: 8,224 | 5,280 |
| `voice-object-dropped` | object 1 fails: 7,200 | 7,680 |
| `voice-object-dropped-blocks` | object 1 fails: 3,840 | 6,240 |
| `voice-object-not-whole` | object 5 fails: 7,680 | 7,680 |
| `voice-object-short` | objects 3 to 12 fail: 1,920 | 8,160 |
| `voice-object-remainder-first` | objects 1 to 5 fail: 1,440 | 8,160 |
| `voice-object-headerless-start` | every object fails: 0 | 4,800 |
| `voice-object-skip-kept` | objects 2 and 3 fail: 480 | 960 |
| `voice-object-start-in-lead`, `-superframe-in-lead` | objects after the first fail: 960 | 2,880 |
| `voice-packet-header` | every object fails: 0 | stops with an error, nothing |
| `voice-truncated` | the cut last object gives nothing: 10,760 | 10,760 |

- Where Microsoft's decoder fails an object, it outputs nothing for it and decodes the next object; it never outputs part of an object that fails.
- On `voice-lsp-flag-changes` the residual LSP flag differs from the packet before in objects 1, 3, 4, 5, 7, 9, 10 and 11; Microsoft's decoder fails 3, 5 and 7 and decodes the others. What makes those three fail is not determined from the counts.
- These are the walk's questions, which [wma-voice-format.md](wma-voice-format.md) covers; the plan's damaged-input item takes them from these records.

## The probes

Written on 2026-12-06 from two runs of `windows-wma-decode.yml` on branch `feat/wma-voice-microsoft` with its inputs `probes` and `round`: run 47698829764 (round 1, 43 streams) and run 47699792636 (round 2, 25 streams). Microsoft's decoder is used as a black box through the Source Reader; only its samples were read (Windows Server 2025, `WMSPDMOD.DLL` 10.0.26100.33438).

- **The streams:** `scripts/fixtures/make_voice_probes.py` writes them on the runner (they are not fixtures: 8 kHz mono, every field stated and nothing random, frames with their own 10 LSPs, three LSP sets L0, L1 and L2, one stage at a time: silence frames, hardcoded blocks, pulse sets with and without the adaptive codebook, each pulse set type between silence frames, the postfilter off and on, denoise strengths 0 to 15, DC levels 8 and 9, the tilt flag). `scripts/fixtures/compare_voice_probes.py` compares the samples per frame of 160. `voice_model.probe_frame` writes a frame from stated fields.
  - **What the runs used:** the generator of the two runs did not check field widths, and `p-per-block-*` wrote block pitches of 100 + 20 n for n up to 26, so 16 of its 24 frames wrapped in the 8-bit field (260 became 4). Both decoders read the same bits, so the comparison holds, but those streams are not what the script said. The script now refuses a value its field cannot hold, keeps those pitches under 256, and names the streams `p-one-frame-*` (they were `p-impulse-*`: five pulses and silence frames, no impulse) and drops `p-fixed-only-*` (the same bytes). The two runs' files are not regenerated, and the figures below are of the runs' files; the other streams are byte for byte what the current script writes. `p-denoise-05` is the same stream as `p-adaptive-on`.
  - The analyzer agrees with ffmpeg 6.1.1 at 99 to 137 dB on the 64 streams both decode; neither decodes the strengths 12 to 15 (FFmpeg refuses them and the analyzer follows).
- **`wmav_8.wma`** (public, not committed) was decoded on the runner and only figures left it (`wmav8_figures.py`).
  - Microsoft's decoder writes 115,515 samples: the container's 14.4 s (115,200) and the last superframe's 315. The analyzer decodes 54,555, starting at sample 16,800 (35 superframes before it: 24 music superframes, as [asf-wma.md](../formats/asf-wma.md) and the format description count them, and 11 withheld after the gap).
  - Aligned by the RMS of blocks of 480 samples, the analyzer's first block is Microsoft's block 127 (correlation 0.999, 0.08 at the blocks on either side), so Microsoft's output before it is 60,960 samples where the analyzer's timeline has 16,800; why is not determined.
  - The RMS of Microsoft's blocks is 30 in the first three, 263 in the fourth and 9,047 at the highest (block 115); that Microsoft writes the music superframes' samples is an inference from the figures, not shown.

### What the runs showed

Signal-to-difference ratios of the analyzer against Microsoft's samples (Microsoft's are whole 16-bit steps; how far rounding alone limits a ratio depends on the level of the stream).

- **Silence frames agree with Microsoft's** to within 2 LSB with the postfilter off: 66.1 dB on `p-silence-off` (0.77 LSB RMS, at most 1.87 LSB, where rounding the analyzer's output alone would give 74.7 dB at its RMS of 1,541 LSB), 59.4 dB for gains of 10 to 90 and 55 dB with LSPs that change every frame. The LSP dequantization, the interpolation, the synthesis filter, the silence codebook and its gain agree to that. Microsoft's output of a silence stream is identical with the postfilter on and off.
- **The postfilter flag changes Microsoft's output after the first 480 samples** on every stream with sound, by an amount that depends on the frame type (Microsoft's own on against off from sample 480 on):
  - hardcoded frames 47.7 dB (at most 65 LSB), type 3 pulse sets 61.6 dB (at most 29 LSB);
  - types 4 to 7 29.1 dB (at most 772 LSB), a mix of types 20.3 dB, types 8 to 16 11.3 dB (at most 4,026 LSB);
  - only streams that are silent after their first frame are identical.
  - What the flag switches in Microsoft's decoder is not determined.
- **Denoise strength, DC level and tilt flag, on one stream:** on a stream of type 3 frames with the L0 LSPs and the postfilter on, the samples of the strengths 0 to 15 (12 to 15 included, which Microsoft decodes), of DC levels 8 and 9 and of the tilt flag are bit for bit those of strength 5. On that stream these fields switch nothing. No other stream was run with them, and the flag's effect on the other types (above) means that they cannot stand in for it: whether the fields matter on types 4 to 16 is open (answered by [round 3](#round-3-impulse-probes): they do not).
- **Frames that are not silence are filtered:** from the third frame on, Microsoft's samples of hardcoded frames and of type 3 frames equal the analyzer's output convolved with a filter fitted to them, times a fade-in, at 51 to 71 dB (scored on the samples the filter was fitted on), against 21 to 22 dB for the analyzer's output as it is.
  - The filter is a fit of about 16 taps (more add under 1 dB: hardcoded 42.6, 48.2, 52.5, 56.1, 56.4, 56.6 and 56.9 dB at 4, 8, 12, 16, 24, 32 and 48 taps; type 3 43.6 to 67.3 dB; taps after the twelfth are at most 0.007): 0.7599, 0.2089, 0.1016, −0.0391, −0.0637, … for L0. Its response is 1.0 up to about 0.3 of the Nyquist frequency and 0.55 to 0.7 above. The silence frames bypass it.
  - It differs with the LSPs: fitted to the streams of L1 and L2 the taps are 0.945, −0.022, −0.051, … and 0.833, −0.015, 0.050, 0.117, … (sums 0.78 and 0.996; fits of 44.3 and 45.8 dB), and the L0 fit predicts them at 8.0 and 12.8 dB.
  - It resembles the decoder's denoise filter in shape: the ratio of the second tap to the first is 0.28 for the L0 fit, 0.22 for the denoise filter at strength 5 and 0.39 at strength 11, and the strengths nearest the fits are 4 to 5; the decoder's denoise filter at any strength, with the best constant factor, reaches 24 to 31 dB, so it is not what the fits describe.
- **A fade-in, as fitted:** over the first 1,280 samples the samples equal the filtered output times μ with μ = 0.99 μ + g per sample, g fitted per half frame of 80 samples at 0.0098 to 0.0115 (hardcoded) and 0.0100 to 0.0112 (type 3), and 0.0100 from the fourth half on. μ starts at 0 at the start of the stream, also with the postfilter flag off (the decoder has its fade-in only with the flag on). With the postfilter on the fitted g of the first halves is 0.0033, 0.0247, 0.0062, 0.0071 and then 0.0100 on the hardcoded stream.
  - **Across silence μ is kept** as fitted and not applied to the silence frames: on the round-2 stream of sound, silence and sound, keeping μ gives 30.0 dB over the stream against 14.2 dB with μ reset or decaying in the silence (the frames after the silence 43 to 58 dB); after 18 silence frames, sound starts at 48.1 dB. Those streams were not in the fit; the filter was the L0 one.
  - The first frames after a silence are at 20 to 40 dB until the third frame, which the model does not explain.
- **Pulse set types:** with the L0 fit and μ, between silence frames, types 4, 5, 6, 7, 8, 9 and 10 do not settle within their six sound frames but rise from 21 to 38 dB in the second of them to 43 to 54 dB in the last; types 11 to 16 (four and eight blocks with a pitch per block) stay at 11 to 17 dB, so a second difference lies in them.
- **No closed form was found for the filter** (it differs with the LSPs, and its sum is not constant), so none was written into the decoder.
- **A classic formant postfilter did not fit** (an offline test on the same samples, 2026-12-06, no new run): A(z/γn)/A(z/γd) with a tilt term (1 − β z⁻¹), with the LPC of the streams estimated from the analyzer's excitation by least squares (not the decoder's own interpolated LPC), fitted up to a gain to the 48-tap fits of L0, L1 and L2. One parameter set for all three (γn 0.675, γd 0.751, β −0.055) matches their impulse responses at 20.2, 23.5 and 20.2 dB; each set alone at 21.2, 33.2 and 26.0 dB (γn 0.72 to 0.75, γd 0.78 to 0.81, β −0.14 to 0.03), against 44 to 46 dB for the free fits, so this form was not tried in the decoder. A gain control that follows the input-to-output energy ratio did not fit either: the fitted g is 0.01 in steady state while the fits' sums differ (the form that fits is the ratio of the sums of magnitudes over each half frame, [round 3](#round-3-impulse-probes)).

## Round 3: impulse probes

Written on 2026-12-07 from run 47732999855 of `windows-wma-decode.yml` (branch `feat/wma-voice-impulse-probes`, `probes` and `round` 3: 603 streams, all decoded; Windows Server 2025, `WMSPDMOD.DLL` 10.0.26100.33438). Run 47732686415 failed before Microsoft's decoder saw a stream (numpy missing on the runner) and measured nothing. Black box as before: only Microsoft's samples and ffmpeg 6.1.1's decode of the same streams with the postfilter flag off (the known stages) were read.

- **Reproducing the figures:** `scripts/fixtures/analyze_voice_impulse.py <archive> equality` and `filter` print every figure below. The archive is an .npz of Microsoft's 16-bit samples of the four probe runs (runs 47698829764, 47699792636, 47732999855 and 47734579833, keys `r1/` to `r4/` and the stream's name), kept in the project's private notes because the runs' artifacts expire after seven days; its SHA-256 is `dfd3362468b3a6f19ac03dd2c37902e53e84e927bac6c6f1f0b0ae37a12a6abb`. The streams themselves are what `make_voice_probes.py` writes; rounds 1 and 2 differ in the three streams that [the probes](#the-probes) names.

### Method

- **Streams** (`make_voice_probes.py` round 3, `voice_lsp.py` for the LSP stage indexes):
  - `r3-sweep-<base>-<k>-<n>-<off|on>` and `r3-base-*`: three base LSP sets with LSP k moved by one of six offsets (stage indexes found by a greedy search in the tables; [round 4](#round-4-clean-sweeps) counts what that gives), type 3 frames in every frame;
  - `r3-impulse-*`: one type 3 frame of five pulses (three position patterns, four LSP sets), alone or after 9 frames of sound, between silence frames (those of the streams with no sound before have the L0 LSPs; only `r3-impulse-b1-p0-v0-off` was used, for the fade-in, whose first samples the padding does not affect);
  - `r3-type-<t>-dn<s>|dc<d>|tilt-<on|off>`: frame types 1, 3, 5, 7, 9, 12 and 16, the denoise strengths 0 to 15, DC levels 0, 8, 9, 16 and 31 and the tilt flag.
- **What went wrong in the design:** the type 3 sweeps and the type streams of types 3 to 16 use gain indexes of 60 to 110 with random pulse positions, so the level builds up and Microsoft's 16-bit output clips: 21.7, 7.8, 28.8 and 4.9 percent of the samples of the type 3, 5, 7 and 16 streams are at full scale (type 1: 0.0, type 9: 0.0, type 12: 0.1). The sweeps were not analyzed. The impulse streams put all five pulses within 12 samples of the first frame, so they measure the fade-in (y over x for the first samples of `r3-impulse-b1-p0-v0-off` is 0.010, 0.019, 0.028, 0.033, 0.044, 0.053, against 1 − 0.99^(n+1) = 0.010, 0.020, 0.030, 0.039, 0.049, 0.059) and no filter. No step response was written in this round.

### What the run showed

- **Denoise strength, DC level and tilt flag change nothing in the samples that are not clipped:** on each of the frame types 1, 3, 5, 7, 9, 12 and 16, Microsoft's samples for the strengths 0 to 15 (12 to 15 included), the DC levels 0, 8, 9, 16 and 31 and the tilt flag are identical to those of strength 5 (largest difference 0 LSB, clipped samples included, so where they are at full scale the equality says nothing), with the postfilter flag on; the strengths 0, 12 and 15 and the tilt flag are also identical to strength 5 with it off. At a clean level the result holds on types 1, 9 and 12 (at most 0.1 percent at full scale); on types 3, 5, 7 and 16 it holds for the 71 to 95 percent of samples below full scale. These fields do not reach the filter below.
- **On the hardcoded type 1 stream (L0 LSPs, ffmpeg RMS 1,320, postfilter off) the filter is linear and constant:** a 32-tap FIR fit gives 59.8 dB, with the taps 0.762, 0.209, 0.102, −0.039, −0.065, 0.017.
- **The gain follows the supplement's half-frame gain control:** with y = μ (c * x), μ = 0.99 μ + g per sample and g = 0.01 Σ|x| / Σ|c * x| over each half frame of 80 samples (μ starting at 0, c fitted with 47 taps and scaled to Σc² = 4), the fit on that stream rises from 59.8 to 65.4 dB (rounding alone limits it to about 73 dB, `levels` prints it). The taps of c are 1.902, 0.527, 0.253, −0.099, −0.161, 0.044, 0.005, 0.010, 0.050, −0.044, 0.012, −0.017; the taps from the 17th on are at most 0.002, so 47 is the fit's length and not a property of the decoder. The zeros of the first 16 taps are inside the unit circle (largest radius 0.77): the fitted c is minimum phase. Its magnitude |C| is 2.50 at bin 0 of 64, 2.49 at bin 20, 1.38 at bin 42 and 1.57 on average at the bins 54 to 64.
- **The postfilter flag on this stream:** the same c fits at 57.0 dB (65.4 off); the model with the flag-off c gives 56.7 dB on the flag-on output; the RMS of the flag-on output over the flag-off output is 1.253, 0.866, 0.984, 0.996, 1.000 and 1.000 in the first six frames, and from sample 480 the two outputs are 56.2 dB apart. On this frame type the flag changes the start-up and little else.

### Verdict

**Partly feasible.**

- **Confirmed on encodes:** the use of the tilt flag, which the decoder made until it was removed, cost 2 to 14 dB on the 8 kbit/s files ([development.md](../development.md#where-our-samples-differ-from-microsofts), rule 3).
- **Settled (type 1 at a clean level, the other types as above):** the denoise strength, DC level and tilt flag do not affect Microsoft's output, the strengths 12 to 15 included: a decoder that follows Microsoft's output uses the same filter whatever the strength (which is the answer to the lead's decision on those strengths; round 4 shows that the filter depends on the LSPs).
- **Shown on hardcoded frames only:** Microsoft's output equals a model of a filter (fitted with 47 taps, minimum phase, of the denoise filter's family) followed by the supplement's half-frame gain control, at 61 to 75 dB with the postfilter flag off (round 4), and at 57.0 dB on the one stream tried with it on (round 3). Frames of pulse sets were not fitted at a clean level in this round, the earlier runs' pulse-set fits were worse (type 3 at 13.7 to 41.1 dB in round 4 with the base c, types 11 to 16 at 11 to 17 dB with the first round's fit), and the flag changes types 4 to 16 by 11 to 29 dB in the first rounds; the model is not shown for them.
- **Not recovered:** the rule from the LSPs to the taps. Round 3 had the taps of three LSP sets; round 4 repeats the fit on 82 distinct sets and finds the best power table row to be 2, not the 4 to 6 that the three sets' fits suggested, so the strength 5 of round 3's three-set comparison does not hold.
- **What a further run would need** (done as round 4): the sweeps redone with the hardcoded type 1, one LSP at a time.

## Round 4: clean sweeps

Written on 2026-12-07 from run 47734579833 (`probes`, `round` 4: 212 streams, all decoded; the fourth probe run of the investigation's four, which are its timebox). `make_voice_probes.py` round 4 writes hardcoded type 1 frames whose gain index `tune_voice_gains.py` chose per stream (`voice_round4_gains.json`) so that ffmpeg's decode peaks under 12,000 (largest peak 11,977.8; the sweeps' RMS in ffmpeg's decode is 2,109.5 to 3,705.6; Microsoft's largest absolute sample over the 212 streams is 12,017, so none is at full scale; `levels` prints these):

- `r4-base-<b>-<off|on>`: four LSP sets; `r4-sweep-<b>-<k>-<n>-off`: three bases (b0 to b2), LSP k moved by one of six offsets (180 streams);
- `r4-impulse-<b>-v<0|1|2>-<off|on>`: 9 hardcoded frames (the fade-in settled after 1,440 samples), then one frame of five pulses (v0 mixed signs, v1 spread, v2 five positive pulses in a row, the step), then silence frames of the same LSPs.

`analyze_voice_impulse.py <archive> round4` prints every figure below, and `levels` the peaks, RMS and rounding limit.

### What the sweeps are

- **They are fewer than they look:** the greedy search of stage indexes (`voice_lsp.quantize`) returns the base set's own indexes for 91 of the 180 sweep streams (b0 24, b1 37, b2 30), so the 184 off streams give **82 distinct LSP sets** (the four bases included). Every statistic below is over the 82 sets, not the streams (the row and κ search uses 28 of them, every third).
- **They do not move one LSP alone:** where a sweep differs from its base (89 streams), LSP k moves by 0.021 to 0.174 radian, not the nominal offsets, and the other nine LSPs move by up to 0.081 radian (stage indexes are shared by several LSPs).

### What the run showed

- **The model of round 3 holds on the hardcoded streams of every distinct set:** y = μ (c * x) with the half-frame gain control fits the 82 sets at 60.9 to 74.6 dB (median 71.4), each with its own c (47 taps fitted); unfiltered the same streams are 18.6 to 26.3 dB (median 21.6) from Microsoft's samples. The zeros of the first 16 taps are inside the unit circle for all 82 (largest radius 0.81).
- **The taps are not fixed:** one c for all sets (the mean over the 82) is 12.5 to 16.9 dB from each set's c, and as the filter it gives 16.7 to 32.5 dB (median 21.4) against 21.6 dB for no filter; it is worse than no filter on 34 of the 82 sets. The first four taps already differ (b0 1.902, 0.527, 0.253, −0.099; b1 1.991, −0.047, −0.109, 0.006; b2 1.968, −0.034, 0.118, 0.278; b3 1.982, −0.032, 0.028, 0.247).
- **The taps change smoothly with the LSPs:** for the 59 sets that differ from their base by at most 0.1 radian in every LSP (by 0.042 to 0.100), c is 26.1 to 39.1 dB (signal to difference) from the base's c.
- **The magnitude of c follows the supplement's denoise construction up to a residual:** over the 65 bins, log10 |C| (offset free per set) against the construction's gain (the power table row indexed by the bin's rank in the tilt-free inverse filter's log power, scaled by the log-power range ρ and κ): the best of the rows 0 to 11, both κ (5/13 and 5/14.7) and the tilt factors 0, 0.35 and 0.7 is row 2 with κ = 5/14.7 and no tilt, at 0.0102 (rms, log10); row 5 with κ = 5/13 gives 0.0707, so the strength 5 that round 3's three sets suggested does not hold on 82. A free 64-value table in place of a row gives 0.0099, so the table is not what limits it; the per-set residual correlates with ρ (0.85; ρ is 1.49 to 5.99).
- **A table fitted on 65 of the sets reproduces the 17 held-out sets only partly:** a minimum-phase filter from the free table gives c at 25.4 to 34.5 dB (median 32.3) from the set's own c, and the outputs through the gain-control model at 30.0 to 37.0 dB (median 32.5), against 71.4 dB with each set's own c. That is an error of about 2 to 3 percent of the signal at the sweeps' level.
- **Impulse and step streams (the pulse frame after the fade-in):** the base set's c on the pulse frame of type 3 gives 41.1, 39.2 and 31.4 dB (b0; v0, v1, v2), 25.4, 24.8 and 26.9 (b1), 33.0, 31.6 and 28.1 (b2), 23.2, 17.1 and 13.7 (b3); a c of 16 taps fitted on the frame's 160 samples gives 43.4 down to 14.6 dB (b1 25.1 to 27.4), so a further effect acts in a frame of pulses; it was not determined.
- **Silence frames bypass the filter and its tail:** the first silence frame after the pulse frame (RMS 386 to 2,682 in ffmpeg's decode, the synthesis ringing) is 57.5 to 66.2 dB from ffmpeg's output, so the 46-sample tail of the filter is not added.

### Verdict after round 4

**Partly feasible; no rule that reproduces Microsoft within a few LSB was found, and a fixed filter is excluded.**

- **Fixed taps:** rejected (median 21.4 dB for the mean c against 21.6 dB for no filter and 71.4 dB for each set's own c).
- **Shown on hardcoded frames (type 1) only:** Microsoft's output equals a minimum-phase filter fitted with 47 taps, followed by the supplement's half-frame gain control, at 61 to 75 dB on the 82 sets, with the filter changing smoothly with the LSPs. Frames of pulse sets fit worse (13.7 to 43.4 dB on the pulse frame of type 3) and the earlier rounds put the flag's effect on types 4 to 16 at 11 to 29 dB, so the model is not shown for them.
- **A rule from the LSPs:** the structure is the supplement's denoise filter (tilt-free inverse filter spectrum, gains from a power table, minimum phase) followed by the gain control; its constants are not recovered. The table version reaches a median 32.5 dB on held-out sets, 11 dB more than no filter, and the unexplained residual (about 2 percent in magnitude, growing with ρ) stands between this and a match.
- **What would decide it:** reading c off the streams at many LSP sets is possible (72 dB per set), so a decoder could carry c as a function of the LSPs by an interpolated table, but that is a fit to Microsoft's outputs at the probed sets, not a rule from the format, and the pulse frames' extra effect is unexplained. The decoder stays unchanged.

## Round 5: the patent's postfilter

Written on 2026-12-07, offline: no new Windows run, only the samples of the four probe runs and ffmpeg 6.1.1's decode of the same streams with the postfilter flag off (as in [round 3](#round-3-impulse-probes)). The question: is the filter of Microsoft's expired US 6,941,263 B2 ("Frequency domain postfiltering for quality enhancement of coded speech", filed 2001-06-29) the filter that Microsoft's decoder applies to hardcoded (type 1) frames? The patent does not mention Windows Media; the only link is its constants (the supplement's κ of 5/13 for a hardcoded frame and 5/14.7 for the others is 1/(2c) for c = 1.3 and 1.47).

- **Reproducing the figures:** `scripts/fixtures/analyze_voice_patent.py <archive> round5` (needs ffmpeg 6.1.1 and numpy; the archive is round 3's, SHA-256 in [round 3](#round-3-impulse-probes)) prints every figure below; `voice_patent.py` is the filter, pure Python.

### The filter as written

`voice_patent.patent_filter(a, gamma, c, sign, tilt, offset, width, taps)` for the LPC of a frame, step by step with the patent's column and line:

- **Tilt removal** (col. 6, l. 36 to 64): μ = R(1)/R(0) over the coefficients, a′ᵢ = aᵢ − 0.7 μ aᵢ₋₁ for i = 1 to p and a′ₚ₊₁ = −0.7 μ aₚ (the supplement's τ₁).
- **Spectrum** (col. 6, l. 65 to col. 7, l. 12): 128-point DFT of the zero-padded coefficients, H(k) the inverse magnitude in dB.
- **Normalization** (col. 7, l. 13 to 18): Ĥ = (H − Hmin)/(Hmax − Hmin) + 0.1, so 0.1 to 1.1.
- **Magnitude** (col. 7, l. 19 to 34 and l. 53 to 64): L = 10^(q Ĥ^γ) with q = (Hmax − Hmin)/(20 c); γ = 0.25, c = 1.47 voiced and 1.3 unvoiced.
- **Phase** (col. 7, l. 40 to 52): the patent multiplies T = ln L by j in the time domain, which is not a Hilbert transform by itself (the sign split of the two halves is not stated), so the phase is the real cepstrum's minimum phase, and its sign is a parameter (+1 minimum phase, −1 maximum phase).
- **Truncation and energy** (col. 8, l. 1 to 18): f(n) kept for n = 0 to N − M with N = 128 and M = 80, WMA Voice's half frame (the patent leaves M open), which gives 49 taps, scaled to unit energy.

### What the run showed

- **Set-up:** the 82 distinct LSP sets of [round 4](#round-4-clean-sweeps), the LPC of each from the stage indexes (`voice_lsp.py`), the taps fitted from Microsoft's output (47 taps, scaled to norm 2, the fits that reached 61 to 75 dB; their output median is 71.4 dB and no filter 21.6 dB). A candidate is scored by the signal over the difference between its taps and the fit (first 47 taps, norm 2) and by its output (filter, then the half-frame gain control, from sample 480) against Microsoft's. The parameters are fitted globally, on the 65 training sets (every set whose index in the sorted stream names is not a multiple of 5), by the mean tap agreement or by the mean output signal-to-difference ratio (each fit below names its objective), and scored on the other 17, round 4's split.
- **The patent's own values do not reproduce the filter:** γ = 0.25, tilt 0.7, 0.1 to 1.1, minimum phase: taps 4.0 to 17.8 dB from the fits (median 8.1) with c = 1.3 and 5.3 to 19.2 dB (median 9.6) with c = 1.47; the output is 8.8 to 19.5 dB (median 10.9, c = 1.3) and 10.1 to 21.0 dB (median 12.3, c = 1.47), against 21.6 dB for no filter, so it is worse than none. The first four taps of base b0 are 1.365, 0.946, 0.997, 0.307 against the fit's 1.902, 0.527, 0.253, −0.099. With the phase sign −1 the filter is a unit pulse (the energy lies at the end of the 128 points and the truncation drops it), so it equals no filter (median 21.6 to 21.7 dB).
- **Only γ/c matters at small γ:** for small γ, Ĥ^γ ≈ 1 + γ ln Ĥ, so after the unit-energy scaling L is a power of the normalized inverse spectrum whose exponent depends on γ/c alone: γ and c are not separately constrained, and the fits below are best read as a fit of the ratio γ/c (the patent's own values give 0.19 for c = 1.3 and 0.17 for c = 1.47).
- **Hardcoded frames with a fixed γ and c = 1.3, whatever the denoise strength:** the strength independence of [round 3](#round-3-impulse-probes) is what such a filter would give, but the values do not fit. Fitted globally on the training sets, minimum phase, held-out medians:
  - tap objective, γ and c (γ = 0.049, c = 0.988, γ/c 0.050): taps 30.7 dB, output 30.0 dB (24.9 to 40.6);
  - tap objective with γ fixed at 0.25 (c = 4.144): output 28.1 dB;
  - output objective (the mean output signal-to-difference ratio of the training sets), γ and c (γ = 0.030, c = 0.773, γ/c 0.039): taps 27.3 dB, output 30.9 dB (27.6 to 35.8); c alone at γ = 0.03 gives the same (c = 0.775);
  - output objective with the tilt factor 0 as well (c = 0.741, γ/c 0.041, training mean output 33.0 dB): taps 27.8 dB, output 32.9 dB (27.0 to 38.3).
- **With the tilt factor and the normalization as parameters:**
  - tap objective (γ = 0.050, c = 0.977, tilt 0.115, offset 0.105, width 1.102; the patent's are 0.7, 0.1 and 1.0): training taps median 32.3 dB, held-out taps 33.1 dB (22.4 to 42.4), held-out output 29.7 dB (23.8 to 43.7); the first four taps of the four bases are within 0.03 of the fits except b0's third and fourth (0.351 and −0.045 against 0.253 and −0.099; b0 is a held-out set, b1 to b3 are training sets); per-stream tap agreement of the 17 held-out sets is 22.4 to 24.6 dB for seven of them and 31.8 to 42.4 dB for the others;
  - output objective at γ = 0.03 (c = 0.824, tilt 0.170, offset 0.084, width 1.414): taps 29.7 dB, output 32.7 dB (27.4 to 39.2).
- **The figures next to the earlier ones.** Held-out medians of the taps, in dB: the patent form with its constants fitted 27.3 to 33.1 (by objective and parameters); [round 4's](#round-4-clean-sweeps) table fitted on the same 65 sets 32.3. Held-out medians of the output: the patent form 28.1 to 32.9 (28.1 with γ fixed at 0.25, 30.0 with the tap objective's γ and c; of the output-objective fits, the training sets rank the four-parameter fit first, 32.7, and tilt 0 alone gives 32.9); round 4's table 32.5. Medians over all 82 sets: the patent's own values 10.9 dB (12.3 with c = 1.47); each set's own c 71.4 dB; no filter 21.6 dB, which is also the decoder's figure on these flag-off streams (the decoder applies no postfilter to them). The decoder's 15.1 to 23.2 dB on the six Windows fixtures ([the six Windows fixtures](#the-six-windows-fixtures)) is on other streams, with the postfilter on, and is context only.
- **Pulse frames do not move:** on the pulse frame of type 3 of the 12 impulse streams the patent's filter gives 11.4 to 19.3 dB (c = 1.3; 11.9 to 20.5 with c = 1.47) and the tap-objective fit with the tilt factor and the normalization as parameters 13.7 to 30.7 dB (median 27.1), against 13.7 to 41.1 dB (median 27.5) for the base set's own fitted c. The pulse frames' extra effect of round 4 stays unexplained.

### Verdict after round 5

**The patent's filter is the same family but not the same filter.**

- **Rejected:** the patent's own constants (γ = 0.25, c = 1.3 or 1.47, tilt 0.7, 0.1 to 1.1) give 10.9 dB, worse than no filter. The hypothesis of a fixed γ with c = 1.3 on hardcoded frames is not supported: with γ fixed at the patent's 0.25 the fitted c is 4.144, not 1.3, and the free fits put γ/c at 0.04 to 0.05 against the patent's 0.19.
- **What the search found:** the patent's form with fitted constants reaches 28.1 to 32.9 dB (output; 32.7 dB for the fit the training sets select) and 27.3 to 33.1 dB (taps) on the held-out sets, about as far as round 4's table (32.5 and 32.3 dB), and far from the 71.4 dB of a fit per LSP set. This is what a coarse grid with local refinement found, not a global optimum; the objective (taps or output) changes the figures by a few dB.
- **What the fit keeps:** a minimum-phase filter whose magnitude is a compressed function of the normalized inverse spectrum, which is the structure of the patent and of the supplement's denoise filter; the constants and the compression law are not the patent's.
- **The decoder:** it cannot follow the patent's constants on hardcoded frames (they are farther from Microsoft's output than no filter). A patent-form filter with fitted constants would be at about the level of the table model, 8 to 11 dB above no filter (21.6 dB, the decoder's figure on these streams), and still far from Microsoft's output. Nothing was changed in the decoder.
- **Open:** the compression law between the normalized spectrum and the gain (the residual of about 2 percent in magnitude growing with the log-power range, round 4); the pulse frames; and whether the patent's continuation (US 7,124,077 B2, same specification) or the pitch filter and gain controller of its FIG. 3, whose parameters the patent does not give (col. 4), contribute.

## Round 6: where the difference lies and the pulse frames

Written on 2026-12-14 for the plan's item "WMA Voice: the filter of Microsoft's decoder". One Windows run of `windows-wma-decode.yml` (49259786235, `probes`, `round` 5, branch `research/wma-voice-filter`; the run's probe round is `make_voice_probes.py` round 5, which this section calls round 6 of the investigation, because the document's round 5 is the offline patent analysis) also wrote the Source Reader's samples of the six Windows fixtures again, whose first run's artifact had expired. The archive of both (int16; keys `fx/<fixture>` and `r5/<stream>`) is private, SHA-256 `82590edb064a3c149dd6dc8e4d0e006d6c48ecf74202619a1d5db4ed51791c9f`. `analyze_voice_filter.py` prints every figure below. One of the item's two runs is used.

### Where the difference lies (the item's first step)

- **By frame type** (Microsoft's samples against the decoder's, in dB; frames in brackets): hardcoded frames (type 1) 22.2 (16 kHz speech), 24.8 (4 kbit/s), 25.1 (5 kbit/s speech) and 6.6 (8 kbit/s speech, the file with the tilt flag; 88 frames); the other types 8.8 to 24.6, the lowest on type 3 (9.3 and 8.8, five frames each) and types 2, 7, 11 to 16 at 13 to 15. The overall figures are those of [the six Windows fixtures](#the-six-windows-fixtures) (15.1 to 23.2).
- **Measurement figures** (the host's `--measure` of Microsoft's samples and of the decoder's, as 16-bit WAV files):
  - no spectral cutoff is found in either on any fixture; the bandwidth reason is the same in five of six (the 8 kbit/s speech file differs: "reaches the top" against "slope");
  - RMS level within 0.2 dB, integrated loudness within 0.2 LU, loudness range within 0.5 LU;
  - sample peak and true peak differ by up to 3.3 dB (5 kbit/s tones -5.2 against -1.9 dBFS; 8 kbit/s speech -2.5 against -4.2);
  - the average spectrum, Microsoft minus decoder: mean 0.2 to 1.3 dB, rms 0.5 to 2.4 dB, largest bin 3.6 to 9.0 dB.
  - So the figures a user reads (levels, loudness, cutoff, average spectrum) agree closely, the peaks and the fine spectrum less; the waveforms do not (15 to 23 dB).
- **The pitch-direction variants** (branch `exp/wma-voice-pitch-direction`, `ENCSPECT_PITCH_VARIANT` 0 to 5; the variants reverse the interpolation of the block pitch (1), swap the frame pitch and the previous one (2), both (3), reverse the pitch per sample (4) and with the block pitch (5)):
  - only the 4 and 5 kbit/s speech files change at all (the others have no frame whose pitch moves in a way a variant sees); variant 1 changes only the 4 kbit/s file: 15.1 to 13.6 dB (type 2 frames 14.1 to 12.0; the spectrum rms 0.70 to 0.99 dB), the loudness range 0.7 LU against Microsoft's 0.2 (0.4 with the variant);
  - variants 2 to 5 fall to 6.5 to 7.0 dB on those two files;
  - on the 880 probe streams of rounds 1 to 4, variant 1 equals the decoder to 0.1 dB (the probes have no pitch-adaptive window frame, type 2) and variants 2 to 5 are 8 dB or more worse on types 3, 5 and 7 and equal elsewhere.
  - None improves on the decoder; the direction of the decoder is not contradicted (see [The direction of the pitch contour](#the-direction-of-the-pitch-contour)).
- **Verdict of the step:** the measurement figures agree except for peaks (up to 3.3 dB) and the fine spectrum, while the waveform differences stay; the gate's "figures already agree" is a judgment for the lead (see the plan item), not applied here.

### Hardcoded frames (the item's second step, offline)

Over round 4's 82 LSP sets (the free-table model of [round 4](#round-4-clean-sweeps), 0.0099 rms in log10 of the filter's magnitude, 32.3 dB held out):

- **The filter is 17 taps long:** the fitted taps from the 18th on are at most 0.0002 (median; 0.0018 largest) and the 17th at most 0.026.
- **Same LSPs, other excitation, same filter:** the fit of `r3-type-01` (L0, other gains and positions) and that of `r4-base-b0` differ by 51.4 dB; so the filter is a function of the LSPs, and about 50 dB is the floor of what the fits resolve, which is close to the 45 dB aimed at.
- **Tested without effect** (free-table residual in log10 rms; 0.0099 is the model's): the index rounding (floor, ceiling, offsets -1 to 1: 0.0098 to 0.0101), 32 to 256 levels (0.0107 to 0.0094), interpolating the table (0.0098 to 0.0094), a second power of the log-power range (0.0092 held out), bandwidth expansion of the LPC (0.9 to 0.98: best 0.0090), smoothing of the spectrum (0.0095), a clamp of the log-power range (low end -3.5 to -4: 0.0097), a spectrum on a grid offset by a quarter bin (worse, 0.0109), the tilt removal of 0.1 to 0.35 (worse), a 64-point grid with 17 taps and a nonlinear fit of the table through the minimum-phase construction (32.3 dB held out, as before). The residual correlates with the highest log power (0.94), not with the table's resolution.
- **A linear map from the LPC's cepstrum** (24 by 24 values, 576 parameters) reaches 36.8 dB held out; it is a fit, not a rule from the format.
- **Verdict:** a rule reaching 45 dB is not found; no fixed-point variant tested (quantized indexes, clamps, grid, 17-tap truncation) moves the 32 dB. The decoder stays unchanged.

### Pulse frames and the postfilter flag (the item's third step)

38 streams (`make_voice_probes.py` round 5): nine hardcoded frames, five type 3 or type 5 frames of one pulse pattern with a fixed frame pitch (lag 30 or 70) and a gain index giving an adaptive codebook gain of 0.05, 0.2, 0.4, 0.6, 0.8 or 1.0, then silence frames, on the L1 set (L0 and L2 at one gain), the flag on and off. All decode in ffmpeg; no sample clips (peaks 9,120 to 11,236 in the lead-in).

- **Microsoft's flag changes the pulse frames of type 3 by 23 to 40 dB** (on against off, signal to difference) at gains 0.05 to 0.8, by 53 to 60 dB at gain 1.0 and by 71 to 77 dB on type 5; the silence frames after them are identical; the hardcoded lead-in differs by 46 to 56 dB (the fade-in of earlier rounds).
- **The flag switches no long-term filter** (round 7 finds one that acts with the flag on and off): a filter fitted from Microsoft's off output to its on output over the pulse frames (taps from -lag-4 to 2 lag + 4) has its main tap at 0.95 to 1.03 and its taps at the lag and twice the lag at most 0.038 (0.001 at gain 1.0), without a consistent sign; per half frame the on output is the off output scaled by 0.92 to 1.02 (not a pure scale: 28 to 41 dB). A comb at the pitch lag of any size above a few percent does not act, whatever the pitch gain.
- **The pulse frames' extra effect is present with the flag off and depends on the adaptive codebook gain:** Microsoft's off output against the model of the hardcoded frames (the set's own filter and the half-frame gain control) is 53.8 dB in the steady state at gain 0.05, 28.5 at 0.2 (lag 70), 14 to 20 at 0.4 to 0.8 and 35 at 1.0; unfiltered 14 to 26 dB. The peaks per pitch period agree with the decoder's within a few percent, so the excitation's level is right; what differs is time varying inside a period (a 17-tap fit on the pulse frames reaches only 15 to 35 dB).
- **Verdict:** the flag's effect on pulse frames is a few percent and not a postfilter at the pitch lag; the extra effect of round 4 belongs to the adaptive codebook's contribution, whichever stage of Microsoft's decoder it lies in; it does not follow the flag. The postfilter flag item's question is answered (the flag switches no long-term postfilter; round 7 finds one that acts with the flag on and off); why the difference grows with the adaptive gain is open.

### Verdict of the item after the first run

Superseded in part by [round 7](#round-7-the-pitch-postfilter): the second Windows run was used (49263339190), and the lead closed the item on 2026-12-14.

- **No rule from the format reaching about 40 dB on the real fixtures** (their figures are 15 to 23 dB; hardcoded frames fit at 32 dB held out by tables). The decoder stays unchanged and the second Windows run is not used.
- **What would still decide it:** the adaptive-codebook dependence of the pulse frames, probed with gain 0.4 to 0.8 and flag off in streams with the pitch lag as the one variable (not planned).

## Round 7: the pitch postfilter

Written on 2026-12-14 from the data of the two runs (49259786235, round 5 above, and 49263339190, `make_voice_probes.py` round 6: 92 streams, the second and last run of the item; the samples are private, SHA-256 of the second archive `58c7f9880f630dc0e4201b52ae75ea6823f2b549995fec20bcf3480ea49a548e`). `analyze_voice_filter.py round6` prints the figures. It answers the open question of round 6: the pulse frames' extra effect.

- **The excitation is right.** Deconvolving Microsoft's output by the set's filter and the gain control and applying the LPC's inverse gives an excitation equal to the decoder's (correlation 0.99 to 1.0 per pitch period, level ratio within a few percent).
- **A long-term filter acts on Microsoft's output, with the postfilter flag off as well as on.** On a block f (the decoder's output after the set's filter) with the frame's pitch lag T: y = (f + β f(n − T)) / (1 + β), fitted per block of 80 samples.
  - Steady periodic pulse frames (adaptive codebook gain 0.99, 12 frames): β = 0.59 to 0.60 at every lag tested (20, 25, 40, 50, 70, 100 and 130; two-term fit 60 to 76 dB against -1 dB for f alone), with the weights 0.626 and 0.372 (sum 0.998).
  - On the 82 LSP sets of round 4: β 0.54 to 0.62; the model (the set's filter, this filter, the half-frame gain control) is 60.4 dB median (28.2 lowest) from Microsoft's samples against 26.3 dB without the long-term filter.
  - The gain follows how periodic the block is: β falls to 0 where the block's pitch gain g = <f, f_T> / <f_T, f_T> falls to 0.03 to 0.1 (adaptive gain 0.4 streams: 0); between, β is about 0.6 (g - 0.1) / 0.9 (the best of 192 laws tried on the gain streams and eight sets, over a block of 80, with the correlation of f or of the unfiltered output; 52, 33 and 31 dB on the gain streams of 0.4, 0.6 and 0.8, against 52, 22 and 22 without; a plain 0.6 g gives 34, 28 and 26 dB).
- **Not explained:** `p-adaptive-off` of round 1 (L0, adaptive gain about 1.05, frame pitch fields 20, 22 and 24 changing from frame to frame, measured g 0.6 to 0.75) has no such component (66 dB without it, 14 dB with). A guess to test, not a result: the filter acts only where the pitch repeats from the frame before. The law's shape between g 0.1 and 1 is only roughly fixed (the gain streams stay at 31 to 33 dB), and the filter's place in time (per block of 80 or of 40, with or without the frame's pitch interpolation) is not determined.
- **The decoder's smoothing is the same kind of filter.** The supplement's postfilter pulls the excitation toward its value one lag back (`Smooth`: weight energy / (energy + 0.6 best), so β = 0.6 g, lag searched within 3 of the frame's pitch), only with the postfilter flag set. Microsoft's decoder applies the same kind of filter with the flag off as well; the six fixtures have it on, so the shipped decoder already has it where they need it.
  - On round 5's flag-on streams the shipped decoder is 24.6 to 32.2 dB from Microsoft's samples at adaptive gains 0.6 to 1.0 (pulse frames of type 3, lags 30 and 70), 28 to 32 dB with the smoothing and no extra filter; without the smoothing 15 to 31 dB.

### The experiment on the six fixtures

A research copy of the decoder (a local patch, `ltp-experiment.patch` in the private notes; never in `src`) adds y = (f + β f(n − T)) / (1 + β) on every denoised half of 80 samples, with β = 0.6 (g − 0.1) / 0.9 (g as above, from 0.1; also 0), T the half's first block pitch, optionally only where T equals the pitch of the block before ("repeats"), with the supplement's smoothing on and off. Samples against Microsoft's (run 49259786235), dB:

- **Overall mean of the six files:** shipped decoder 19.4; without the smoothing 18.9; without the smoothing plus the filter 17.9 (every half), 18.6 (only where the pitch repeats), 17.8 and 18.6 with the threshold 0; with the smoothing and the filter 17.5 (every half) and 18.9 (repeats only).
- **Per file** (shipped; best variant): 16 kHz tones 22.5 (22.5), 16 kHz speech 23.2 (22.6), 4 kbit/s speech 15.1 (14.9), 5 kbit/s tones 18.1 (18.7 without smoothing), 5 kbit/s speech 19.2 (18.5), 8 kbit/s speech 18.6 (19.3 without smoothing).
- **Per frame type** the filter and the smoothing move single types by up to 5 dB either way (4 kbit/s speech type 3, 5 kbit/s type 13: +3), none consistently; hardcoded frames (type 1) are unchanged by construction.
- **Verdict:** no rule from the format reaches 40 dB on the fixtures; the reach stays at 15 to 23 dB (mean 19.4). The long-term filter is already in the decoder where the fixtures have it. What caps the fixtures is the formant filter (the 17-tap filter that follows the LSPs, 32 dB held out on hardcoded frames, [round 4](#round-4-clean-sweeps)), which the decoder replaces with the supplement's denoise filter, and the rest of the frame types' differences. No proposal for the decoder; the decoder stays unchanged.
- **The item is closed** (the lead, 2026-12-14): the decoder stays as it is and follows the decoding supplement. It used both Windows runs and 72 minutes of real time.
- Microsoft's decoder is compared by its output ([plan.md, "Decisions"](../plan.md#decisions)).

## The direction of the pitch contour

Checked on 2026-12-23. The author of FFmpeg's decoder wrote in 2010 that the codec has a bug FFmpeg's decoder does not have: within a frame, the pitch slides back from the current frame's to the last frame's instead of the other way round ("WMAVoice codec dissection", blogs.gnome.org/rbultje, 25 January 2010; its text only, not its code, was read). The article marks the word bug with a question mark of its own and does not say which version of Microsoft's decoder it means. The pitch-direction variants above had already tried both directions on the same fixtures and on 880 probe streams (8 dB or more worse on frame types 3, 5 and 7 with the frame pitch backward); this check repeats that on a later run and adds the comparison with the original signals.

- **Test:** a throwaway copy of the decoder ran the contour backward, in the adaptive codebook, in the block pitches, and in both, over the six Windows fixtures. Its output was compared with Microsoft's (run 51063797803, Windows Server 2025).
- **Microsoft's current decoder does not run it backward.** Only the 4 and 5 kbit/s speech fixtures have frames where it matters. There the decoder as it is stands at 15.1 and 19.2 dB from Microsoft's output, and with the adaptive codebook's contour backward at 6.7 and 6.5 dB. With only the block pitches backward it is 13.6 dB on the first and unchanged on the second, so the block pitches' direction rests on the first file's type 2 frames and no others.
- **Against the signals the files were encoded from** (`wma_signals.py`), neither decoder is clearly closer: the waveforms match the originals about equally badly (0.3 to 3.3 dB, about 15 dB on the 16 kHz tones; the two decoders within 0.7 dB of each other), so this comparison decides little. The mean spectral distance is 0.1 to 0.8 dB lower for Microsoft's decoder on the four speech files and 0.1 to 0.3 dB lower for this decoder on the two tone files. So the remaining difference between the two decoders is not an error the originals can assign to one of them.
- **Windows Media 9 does not run it backward either** ([Older versions of Windows](#older-versions-of-windows)). With the postfilter flag off, the 4 and 5 kbit/s speech encodes stand at 16.2 and 22.6 dB from its output as the decoder is, at 6.5 and 6.3 dB with the adaptive codebook's contour backward, and at 14.1 and 22.6 dB with only the block pitches backward. No version of Microsoft's decoder examined here shows the bug.

## Older versions of Windows

Run on 2026-12-23 and 2026-12-24. The question: did an older decoder of Microsoft use the settings in the codec data (denoise strength, tilt correction, DC level) that today's ignores?

- **Program:** `scripts/fixtures/windows/WmfSyncDecode/wmfdecode.c` decodes a folder of files with the synchronous reader of the Windows Media Format runtime (`IWMSyncReader`), which every Windows since XP has or can have. Microsoft's decoders ran as black boxes.
- **Files:** 1,171, by `scripts/fixtures/windows/make_xp_voice_set.py`: the 1,011 probe streams of `make_voice_probes.py`, and 160 copies of eight encodes of Microsoft's encoder with changed flags (bits 0 and 1 in all four combinations, each as it is, with the denoise strengths 0 and 15, the tilt flag inverted and the DC level 8).
- **Versions of `WMSPDMOD.DLL`:** 9.0.0.4503, 10.0.0.3802 and 11.0.5721.5145 on Windows XP SP3 (run by the lead), and today's on Windows Server 2025 (`windows-xp-voice.yml`, run 51461811799; build 26100.33438). Every version opens all files without an error; 27 probe streams of frame type 16 give no sample in versions 9 and 10 and 3,840 in the others.

### Two decoders

- **Versions 9 and 10 are one decoder:** identical in 1,124 files (the 27 without samples among them) and within 1 LSB in the other 47.
- **Version 11 and today's are another:** 54 to 92 dB apart on the 8 and 11 kHz encodes. On the two 16 kHz encodes they are 24 to 36 dB apart, below about 700 Hz; the cause is not known.
- Between the two, the encodes with their own denoise strength, DC level and tilt flag are 11 to 34 dB apart. Versions 9 and 10 also write fewer samples of most probe streams.

### The flags

| Setting | Versions 9 and 10 | Version 11 and today |
| --- | --- | --- |
| Denoise strength (0 and 15 against the file's own) | used with the postfilter flag, up to 8,869 LSB | no sample changes |
| Tilt correction | used with the postfilter flag, up to 1,517 LSB | no sample changes |
| DC level | used with the postfilter flag, above 8 (see below) | no sample changes |
| Postfilter (bit 0) | changes every encode | depends on bit 1 |

- **The DC level in versions 9 and 10:** on the probe streams of the frame types 1, 3, 5, 7, 9 and 12, the levels 0 and 8 give the samples of level 3, and the levels 9 and 15 others (by 1,390 to 16,843 LSB). The encodes were run with level 8 only, which changes nothing in them. This fits FFmpeg's reading, whose DC filter runs above level 8 only.
- **Bit 1 of the flags** (no name is known) does nothing where bit 0 is clear, in any version. With bit 0 set, in version 11 and today's:
  - at 8 and 11 kHz the output with bit 1 set is that with the postfilter off, to the sample;
  - at 16 kHz it differs from it by up to 1,026 and 1,509 LSB (today's), less than with bit 1 clear (3,770 and 9,387).
- Versions 9 and 10 filter with bit 1 set as well, with another result than with it clear.
- **Microsoft's encoder** sets both bits in the five 8 kHz encodes, and bit 0 alone in the 11 and 16 kHz ones. The probe streams of the rounds above set bit 0 alone at 8 kHz, so their figures with the flag on are not those of Windows' own 8 kHz files; the figures with the flag off are.

### Our decoder against version 9

Signal to difference, both rounded to 16 bits, with the postfilter flag off:

| Encode | Version 9 | Today's |
| --- | --- | --- |
| 11 kHz, 10 kbit/s, noise | 74.6 dB | 23.7 dB |
| 8 kHz, 8 kbit/s, noise | 70.8 dB | 20.7 dB |
| 8 kHz, 8 kbit/s, speech | 57.3 dB | 19.5 dB |
| 16 kHz, 16 kbit/s, speech | 39.9 dB | 21.0 dB |
| 16 kHz, 16 kbit/s, tones | 27.7 dB | 21.6 dB |
| 8 kHz, 5 kbit/s, speech | 22.6 dB | 17.1 dB |
| 8 kHz, 5 kbit/s, tones | 20.1 dB | 16.6 dB |
| 8 kHz, 4 kbit/s, speech | 16.2 dB | 14.3 dB |

- So the excitation, the filters and the gains of this decoder are those of versions 9 and 10 in the frame types of the first three encodes. What separates it from today's decoder there is what version 11 changed, with the flag off too. Only whole outputs were compared, so this does not say at which stage.
- At 4 and 5 kbit/s single frames differ from version 9 as well (37 to 121 of 150 to 300 are below 20 dB); the cause is open.
- With the postfilter flag on, the decoder is 12 to 23 dB from version 9 with the files' own settings: its postfilter is not that version's.
- Not reading bit 1 costs little now: on the five 8 kHz encodes, where today's decoder does not filter, this decoder's output with its postfilter is 0.8 to 2.2 dB closer to today's than without it on four, and 0.5 dB farther on the noise.

### Decision

- **The reference stays the latest behavior** (the lead, 2026-12-24): version 11 and today's Windows, as for mp3PRO, since that is what a listener hears now. The tilt correction flag stays ignored, and the strengths change nothing.
- What the older decoder adds is a way to separate two causes: where the decoder agrees with version 9, it reads the format as that version did, and its distance to today's is what version 11 changed.
