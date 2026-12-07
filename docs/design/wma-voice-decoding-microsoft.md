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
- **Denoise strength, DC level and tilt flag, on one stream:** on a stream of type 3 frames with the L0 LSPs and the postfilter on, the samples of the strengths 0 to 15 (12 to 15 included, which Microsoft decodes), of DC levels 8 and 9 and of the tilt flag are bit for bit those of strength 5. On that stream these fields switch nothing. No other stream was run with them, and the flag's effect on the other types (above) means that they cannot stand in for it: whether the fields matter on types 4 to 16 is open.
- **Frames that are not silence are filtered:** from the third frame on, Microsoft's samples of hardcoded frames and of type 3 frames equal the analyzer's output convolved with a filter fitted to them, times a fade-in, at 51 to 71 dB (scored on the samples the filter was fitted on), against 21 to 22 dB for the analyzer's output as it is.
  - The filter is a fit of about 16 taps (more add under 1 dB: hardcoded 42.6, 48.2, 52.5, 56.1, 56.4, 56.6 and 56.9 dB at 4, 8, 12, 16, 24, 32 and 48 taps; type 3 43.6 to 67.3 dB; taps after the twelfth are at most 0.007): 0.7599, 0.2089, 0.1016, −0.0391, −0.0637, … for L0. Its response is 1.0 up to about 0.3 of the Nyquist frequency and 0.55 to 0.7 above. The silence frames bypass it.
  - It differs with the LSPs: fitted to the streams of L1 and L2 the taps are 0.945, −0.022, −0.051, … and 0.833, −0.015, 0.050, 0.117, … (sums 0.78 and 0.996; fits of 44.3 and 45.8 dB), and the L0 fit predicts them at 8.0 and 12.8 dB.
  - It resembles the decoder's denoise filter in shape: the ratio of the second tap to the first is 0.28 for the L0 fit, 0.22 for the denoise filter at strength 5 and 0.39 at strength 11, and the strengths nearest the fits are 4 to 5; the decoder's denoise filter at any strength, with the best constant factor, reaches 24 to 31 dB, so it is not what the fits describe.
- **A fade-in, as fitted:** over the first 1,280 samples the samples equal the filtered output times μ with μ = 0.99 μ + g per sample, g fitted per half frame of 80 samples at 0.0098 to 0.0115 (hardcoded) and 0.0100 to 0.0112 (type 3), and 0.0100 from the fourth half on. μ starts at 0 at the start of the stream, also with the postfilter flag off (the decoder has its fade-in only with the flag on). With the postfilter on the fitted g of the first halves is 0.0033, 0.0247, 0.0062, 0.0071 and then 0.0100 on the hardcoded stream.
  - **Across silence μ is kept** as fitted and not applied to the silence frames: on the round-2 stream of sound, silence and sound, keeping μ gives 30.0 dB over the stream against 14.2 dB with μ reset or decaying in the silence (the frames after the silence 43 to 58 dB); after 18 silence frames, sound starts at 48.1 dB. Those streams were not in the fit; the filter was the L0 one.
  - The first frames after a silence are at 20 to 40 dB until the third frame, which the model does not explain.
- **Pulse set types:** with the L0 fit and μ, between silence frames, types 4, 5, 6, 7, 8, 9 and 10 do not settle within their six sound frames but rise from 21 to 38 dB in the second of them to 43 to 54 dB in the last; types 11 to 16 (four and eight blocks with a pitch per block) stay at 11 to 17 dB, so a second difference lies in them.
- **No closed form was found for the filter** (it differs with the LSPs, and its sum is not constant), so none was written into the decoder.
- **A classic formant postfilter did not fit** (an offline test on the same samples, 2026-12-06, no new run): A(z/γn)/A(z/γd) with a tilt term (1 − β z⁻¹), with the LPC of the streams estimated from the analyzer's excitation by least squares (not the decoder's own interpolated LPC), fitted up to a gain to the 48-tap fits of L0, L1 and L2. One parameter set for all three (γn 0.675, γd 0.751, β −0.055) matches their impulse responses at 20.2, 23.5 and 20.2 dB; each set alone at 21.2, 33.2 and 26.0 dB (γn 0.72 to 0.75, γd 0.78 to 0.81, β −0.14 to 0.03), against 44 to 46 dB for the free fits, so this form was not tried in the decoder. A gain control that follows the input-to-output energy ratio did not fit either: the fitted g is 0.01 in steady state while the fits' sums differ.

## Round 3: impulse probes

Written on 2026-12-07 from run 47732999855 of `windows-wma-decode.yml` (branch `feat/wma-voice-impulse-probes`, `probes` and `round` 3: 603 streams, all decoded; Windows Server 2025, `WMSPDMOD.DLL` 10.0.26100.33438). Run 47732686415 failed before Microsoft's decoder saw a stream (numpy missing on the runner) and measured nothing. Black box as before: only Microsoft's samples and ffmpeg 6.1.1's decode of the same streams with the postfilter flag off (the known stages) were read. The analysis is `scripts/fixtures/analyze_voice_impulse.py`.

### Method

- **Streams** (`make_voice_probes.py` round 3, `voice_lsp.py` for the LSP stage indexes):
  - `r3-sweep-<base>-<k>-<n>-<off|on>` and `r3-base-*`: three base LSP sets with one LSP moved by one of six offsets (stage indexes found by a greedy search in the tables), type 3 frames in every frame;
  - `r3-impulse-*`: one type 3 frame of five pulses (three position patterns, four LSP sets), alone or after 9 frames of sound, between silence frames of the same LSPs;
  - `r3-type-<t>-dn<s>|dc<d>|tilt-<on|off>`: frame types 1, 3, 5, 7, 9, 12 and 16, the denoise strengths 0 to 15, DC levels 0, 8, 9, 16 and 31 and the tilt flag.
- **What went wrong in the design:** the sweeps and the type streams of types 3 to 16 use gain indexes of 60 to 110 with random pulse positions, so the adaptive codebook builds the level up to an RMS of 13,000 to 58,000 (ffmpeg's unclipped output) and Microsoft's 16-bit output clips. Those streams cannot be fitted (a fit on the unclipped samples gives 20 dB); only the streams of type 1 (RMS 1,473) and the earlier runs' hardcoded streams are clean. The sweeps are therefore not analyzed. The impulse streams put all five pulses within 12 samples of the first frame, so they measure the fade-in (y over x is 0.010, 0.019, 0.028, 0.033, 0.044, 0.053 for the first samples, against 1 − 0.99^(n+1) = 0.010, 0.020, 0.030, 0.039, 0.049, 0.059) and no filter. No step response was written. The second Windows run was not used.

### What the run showed

- **Denoise strength, DC level and tilt flag change nothing:** on each of the frame types 1, 3, 5, 7, 9, 12 and 16, Microsoft's samples for the strengths 0 to 15 (12 to 15 included), the DC levels 0, 8, 9, 16 and 31 and the tilt flag are identical to the sample (largest difference 0 LSB), with the postfilter flag on; the strengths 0, 5, 12 and 15 and the tilt flag are also identical with it off. The figures are `analyze_voice_impulse.py`'s first lines. These fields do not reach the filter below, so a decoder that follows Microsoft's output does the same for strengths 12 to 15 as for 0 to 11.
- **The filter is linear and constant over a stream of constant LSPs, with a gain that follows the level:** on the hardcoded type 1 stream (L0 LSPs, RMS 1,473, postfilter off) a 32-tap FIR fit gives 59.8 dB, with the taps 0.762, 0.209, 0.102, −0.039, −0.065, 0.017 (the earlier runs' 0.760, 0.209, 0.102, −0.039, −0.064). A second hardcoded stream at a tenth of the level (RMS 32) gives the same taps (38 dB, limited by 16-bit rounding), one 30 dB louder (clipped) does not fit.
- **The gain is the half-frame gain control of the supplement:** with y = μ (c * x), μ = 0.99 μ + g per sample and g = 0.01 Σ|x| / Σ|c * x| over each half frame of 80 samples (μ starting at 0, c of 47 taps scaled to Σc² = 4), the fit rises from 59.8 to 65.4 dB (rounding alone limits it to about 74 dB). The taps of c are 1.902, 0.527, 0.253, −0.099, −0.161, 0.044, 0.005, 0.010, 0.050, −0.044, 0.012, −0.017, then at most 0.02 (and 0.002 from the 17th on); the zeros of the first 16 are inside the unit circle (largest radius 0.77), so c is minimum phase and short.
- **c has the shape of the supplement's denoise filter and not its taps:** its response (|C| from the DFT of c) is flat at 2.5 up to bin 20 of 64, falls to 1.4 at bin 42 and rises to 1.6 at 54 to 64, as the denoise filter's response does for these LSPs; the supplement's filter built from the tilted inverse filter of the LSPs reaches the right gain in a bin to within 5 to 10 percent with the strength 5 (the rows 4 to 6 of the power table fit the log gain best on the three hardcoded streams: 0.024, 0.005 and 0.019 in log10 units rms at row 5) and the tilt of the inverse filter left out. Against the 47 fitted taps no variant reaches more than 27 dB: the zero-phase reading with and without tilt, the 6.1.1 and the 5.1.4 reading, the strengths 0 to 11, both values of κ, the tilt correction, a minimum-phase filter from the same magnitudes, and a fit with 12 to 24 taps. Stated plainly: the structure is the denoise filter followed by the gain control, with strength 5 and no dependence on the fields; its taps are not reproduced.
- **Other frame types:** the earlier run's type 9 stream (between silence frames, RMS 530) gives the same FIR taps as type 1 (0.760, 0.206, 0.101, −0.037, −0.064); types 3, 4 and 5 give 0.756, 0.193, 0.110; 0.761, 0.177, 0.138; 0.812, 0.118, 0.058, 0.081 at 33 to 37 dB over 480 samples, which is within what a fit of that length on those levels leaves; type 12 fits at 16.6 dB.
- **Silence:** the frames after sound are Microsoft's synthesis output to 49 dB (rounding), so the denoise filter's tail of 46 samples is not added to a silence frame after sound (a model that adds it gives −12 dB in that frame); μ is kept across silence as before.
- **The postfilter flag on a hardcoded stream:** the same c and 57.0 dB with the model (65.4 off); the output differs from the flag-off output in the first three frames (RMS ratio 1.25, 0.87, 0.98) and equals it to about 57 dB after, so what the flag adds on this type is a start-up effect and small differences, not a second filter.

### Verdict

**Partly feasible.**

- **Settled:** the denoise strength, DC level and tilt flag do not affect Microsoft's output on seven frame types, the 12 to 15 included (a decoder follows Microsoft by using the same filter whatever the strength, which is also the answer to the lead's decision on those strengths; round 4 shows that the filter depends on the LSPs); Microsoft applies a filter of the denoise filter's family, with a half-frame gain control that is the supplement's, to every non-silence frame whatever the flag says; silence frames bypass it without its tail.
- **Not recovered:** the rule from the LSPs to the taps. The supplement's construction with strength 5 gets the gains within 5 to 10 percent and the taps to 27 dB (the output to 25 to 30 dB against 22 dB unfiltered, 29.5 dB over the whole hardcoded stream), far from a few LSB; the first 16 taps are known for three LSP sets only (the LSP sweeps did not give usable data), and what the postfilter flag adds on types 4 to 16 (the earlier runs' 11 to 29 dB) was not measured again at a clean level. A rule written by guessing the construction's constants would be fitted to three sets and is not offered.
- **What a further run would need:** the sweeps redone with the hardcoded type 1 (or pulse sets at a gain index of about 20 to 40, checked against ffmpeg's level before the run), one LSP at a time over at least the three bases, with the gain-control model of `analyze_voice_impulse.py`, which gives c to 65 dB and removes the level's time variation from the fit; with c known for some 60 LSP sets the magnitude map from the tilted inverse filter's log power to the gain (the table index and the energy table) could be fitted as a free 64-value function and tested against the minimum-phase shape.

## Round 4: clean sweeps

Written on 2026-12-07 from run 47734579833 (`probes`, `round` 4: 212 streams, all decoded; the second counted run, the last of the timebox). `make_voice_probes.py` round 4 writes hardcoded type 1 frames whose gain index `tune_voice_gains.py` chose per stream (`voice_round4_gains.json`) so that ffmpeg's decode peaks under 12,000 (no stream clips: largest peak 11,978, sweep RMS 2,066 to 4,000):

- `r4-base-<b>-<off|on>`: four LSP sets; `r4-sweep-<b>-<k>-<n>-off`: three bases, each of the 10 LSPs moved by six offsets (180 streams);
- `r4-impulse-<b>-v<0|1|2>-<off|on>`: 9 hardcoded frames (the fade-in settled after 1,440 samples), then one frame of five pulses (v0 mixed signs, v1 spread, v2 five positive pulses in a row, the step), then silence frames of the same LSPs.

### What the run showed

- **The model of round 3 holds on all clean streams:** y = μ (c * x) with the half-frame gain control fits 184 sweep and base streams at 60.9 to 74.6 dB (median 71.9), each with its own 47 taps c; unfiltered the same streams are 20.5 to 22.2 dB from Microsoft's samples.
- **The taps are not fixed:** one c for all streams (their mean) is 11.8 to 17.9 dB from each stream's c and gives 19.7 to 20.8 dB on the streams, worse than no filter (22 dB). The taps differ in the first taps already (first four: b0 1.902, 0.527, 0.253, −0.099; b1 1.991, −0.047, −0.109, 0.006; b2 1.968, −0.034, 0.118, 0.278; b3 1.982, −0.032, 0.028, 0.247).
- **The taps change smoothly with the LSPs:** moving one LSP by 0.04 to 0.1 radian changes c by 28 to 39 dB (signal to difference), so c is a continuous function of the LSPs; all 184 c are minimum phase.
- **The magnitude of c follows the supplement's denoise construction up to a residual:** log10 |C| over the 65 bins fits a function of the bin's rank in the tilt-free inverse filter's log power (the table index, scaled by the log-power range ρ), with the residual 0.0093 (log10, rms; free 64-value table) against 0.0098 with row 2 of the power table and κ = 5/14.7; row 5 is worse than on the three-set fits of round 3. The table index's rounding, an interpolated index, a bandwidth expansion of the LPC (0.9 to 1.0), the tilt factor, the 6.1.1 reading and a second table do not lower it below 0.008, and it grows with ρ (correlation 0.88). A minimum-phase filter built from that table reproduces c to a median 34.8 dB (minimum 30.4), held-out sets included; applied in the gain-control model it gives the outputs at 34.8 dB (median; minimum 30.4), against 71.9 dB with each stream's own c. That is an error of about 45 LSB RMS at the sweeps' level.
- **Impulse and step streams (after the fade-in):** the pulse frame of type 3 is filtered by about the same c as the hardcoded frames of its LSP set (the first six taps within 0.03 to 0.05), but a fit of c on the 160 samples of that frame reaches only 25 to 41 dB (step, v2: 28 to 31 dB; b3's pulse frames 13 to 23 dB with the base c), so something else acts in a frame of pulses. It was not determined.

### Verdict after round 4

**Partly feasible; no rule that reproduces Microsoft within a few LSB was found, and a fixed filter is excluded.**

- **Fixed taps:** rejected (19.7 dB against 22.2 dB for no filter, and 71.4 dB for each stream's own c on the same streams).
- **A rule from the LSPs:** the structure is the supplement's denoise filter (tilt-free inverse filter spectrum, gains from a power table, minimum phase) with the half-frame gain control, on every non-silence frame; its constants are not recovered. The table version reaches 34.8 dB on the clean streams, 13 dB more than no filter, and the unexplained residual (about 2 percent in magnitude, growing with ρ) is what stands between this and a match.
- **What would decide it:** reading the 47 taps of c off the streams at many LSP sets is possible (the fit is 72 dB), so a decoder could carry c as a function of the LSPs by an interpolated table, but that is a fit to Microsoft's outputs at the probed sets, not a rule from the format, and the pulse frames' extra effect is unexplained. The decoder stays unchanged.
