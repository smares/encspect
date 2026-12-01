# DSD to PCM: a conversion for the measurements

Status: draft for the lead's decisions, 2026-12-01. Nothing of it is built. The item "DSD to PCM" of the [plan](../plan.md) (item 9, "Decoding limits that need no new source"), designed first as [wavpack.md](../formats/wavpack.md#not-covered) asks. Claims about the code were checked at 58d983d05 (main).

- **Users:** WavPack DSD now; the DSF and DSDIFF parsers later ([planned.md](../formats/planned.md#5-dsf-and-dsdiff), item 5, with DST-compressed DSDIFF named and measured); HXLC's DSD mode (its plan item 19, in a change not yet on main).
- **What it is for:** the measurements of [spectral-analysis.md](spectral-analysis.md) read PCM; today a DSD stream gets "not measured: the stream decodes to DSD". This conversion gives them PCM. It is never playback or an export.
- **What it needs no new source for:** the decoders already produce the 1-bit samples (WavPack's `DsdBlockDecoder`); the conversion is a decimation filter, designed from textbooks and papers, checked against permissively licensed code run as a black box.

## Decisions

Each with options and a recommendation; the body gives the reasons.

1. **How DSD reaches the measurements.**
   - (a) **Recommended:** the decoders write the DSD bytes to the sink as a new `SampleFormat.Dsd`, and the host converts them in the measurement path, before the measurer. One converter for every format, under the measurements' budget and determinism rules, run only when the analysis measures; the front end's sink gets the exact decoded DSD.
   - (b) A converter in `Core.Abstractions` that each decoder calls, writing `Float32` PCM to the sink. No new sample format, but every decoder pays for the conversion also when only verifying, the front end gets converted PCM instead of what the file holds, and each decoder maps its byte positions to PCM positions itself.
2. **The output rate.**
   - (a) **Recommended:** 176.4 kHz for the rates that are multiples of 44.1 kHz (DSD64 to DSD512) and 192 kHz for those of 48 kHz, the same for every DSD rate, so that the figures of a DSD64 and a DSD256 file are on one grid and the band where the modulator puts its noise is in view.
   - (b) 88.2 or 96 kHz: less work (about 40 % less, a rough **estimate** from the tap counts), but only the start of the noise rise of DSD64 shows, and almost none of DSD128 and above.
   - (c) The DSD rate over 8, as libwavpack's `OPEN_DSD_AS_PCM` gives (352.8 kHz for DSD64, 2,822.4 kHz for DSD512): bit-exact with `wvunpack --raw-pcm`, but the rate and the cost grow with the DSD rate, and above 384 kHz the measurements' frames get shorter than 85 ms.
   - (d) A rate that scales with the DSD rate (DSD64 at 176.4 kHz, DSD128 at 352.8 kHz, ...): keeps each modulator's noise band in view at a cost that grows with the rate.
3. **The filter.**
   - (a) **Recommended:** a multistage FIR designed for this purpose: a first stage on the 1-bit samples to the DSD rate over 8, then halfband stages; the passband to 80 kHz at 176.4 kHz (0.4535 of the output rate, 87.07 kHz at 192 kHz), no aliasing into the passband, stopbands of at least 140 dB.
   - (b) The same at 120 dB: about 15 % fewer taps (the prototype below), aliases of the shaped noise 20 dB closer to the in-band floor.
   - (c) libwavpack's 56-term filter as the first stage, then halfbands: the first stage is then bit-exact with `wvunpack --raw-pcm`, but it falls 2.7 dB by 50 kHz and 7.0 dB by 80 kHz (computed from its taps, below), so the ultrasonic figures would read low unless corrected.
4. **The arithmetic.**
   - (a) **Recommended:** integers throughout, exact: the first stage sums integer coefficients by table lookup, the halfbands multiply integer coefficients in 64-bit sums; the result is rounded once to `Float32` at full scale ±1.0.
   - (b) Doubles under the measurement rules of [`CLAUDE.md`](../../CLAUDE.md): deterministic too, but with more to hold (summation order, no fused multiply-add, flushing) and no exact expected values for the tests.
5. **The outputs next to a gap, a withheld unit and the stream's ends,** whose filter reaches over samples that are not there.
   - (a) **Recommended:** withheld with a sixth reason, "filter edge" (JSON `filterEdge`); next to a unit whose checksum failed they are withheld as "checksum failed", since they depend on it. About 50 outputs at 176.4 kHz on each side (0.3 ms, prototype).
   - (b) Withheld as "after a gap" next to gaps, and the stream's ends computed from a history of the idle pattern 0x55, as libwavpack's `decimate_dsd_reset` primes it: no new reason, but the ends are then computed from samples the file does not hold.
   - (c) Every edge computed from such a history: no withheld outputs, but a part of every figure would come from invented samples.
6. **The DSD figures.**
   - (a) **Recommended:** "Ultrasonic Band Levels", the power of the average spectrum in 20 to 40 kHz and 40 to 80 kHz, per channel and combined, for **every** measured stream whose passband covers a band (a 96 kHz FLAC file gets the first band), and the conversion itself on the record (source rate, output rate, passband edge, stopband, filter version).
   - (b) As (a), plus the frequency where the noise floor rises a set distance above its level from 2 to 20 kHz: a threshold of this design's choosing, which no fixture backs yet.
   - (c) No new figure: the spectrum, the grid and the cutoff only.
7. **The existing figures on converted DSD.**
   - (a) **Recommended:** left out where they describe the converter and not the file: bit-depth usage ("Low Bits Unused", `HasOnly16BitValues`, `HasOnly24BitValues`), digital silence and clipping runs; the spectral cutoff is searched up to the passband edge only. Everything else is measured as for any stream.
   - (b) Everything measured as for PCM, with the articles explaining what the converter does to each.

## Scope

- **In:** the sample format by which decoders hand DSD on, the host's converter, what the measurer does differently for converted DSD, the figures added, the checks and fixtures, and the WavPack decoder's change from no output to DSD output.
- **Out:** the DSF, DSDIFF and DST parsers and decoders (each writes DSD to the sink as below, in its own pull request), HXLC, playback and export, and the SACD disc format.

## Purpose

- **What the PCM is for:** the figures of [spectral-analysis.md](spectral-analysis.md) on a DSD stream: the spectrum and its grid, the spectral cutoff and the edge at another rate's Nyquist frequency (DSD made from 44.1 kHz PCM can show an edge at 22.05 kHz), levels, loudness and true peak.
- **What DSD brings of its own:** a sigma-delta modulator puts its quantization noise above the audio band by noise shaping (Schreier and Temes, chapter 1 on noise shaping; for DSD, Reefman and Janssen 2002 and Lipshitz and Vanderkooy 2001). Where the noise lies and how loud it is depends on the modulator, so it is a figure worth reporting (decision 6), with a unit and a basis and no verdict.
- **Never:** playback, a PCM file, or a verdict ("converted from PCM", "fake DSD"). An edge at 22.05 kHz is reported as the existing edge figure reports any edge.

## Where the conversion lives

### The sample format on the sink (decision 1)

- **`SampleFormat.Dsd`,** a new value. `PcmFormat.SampleRate` is the bit rate of a channel in Hz (2,822,400 for DSD64), `BitsPerSample` 1. A block's `Integers` hold one byte per element, 0 to 255, eight 1-bit samples with **the first in time in the most significant bit**; `Length`, `Position` and `Stride` count bytes per channel.
  - Bytes, not bits, because every unit a DSD parser hands over is whole bytes per channel: WavPack's `CodedFrame.FirstSample` and `DecodeSetup.Samples` already count the bytes the decoder returns ([decoders.md](decoders.md#as-built-in-step-3-wavpack), "PCM format"), and DSF and DSDIFF store bytes.
  - The int planes the WavPack decoder already fills carry the bytes, so no new span type enters `PcmBlock`.
  - The first bit in the most significant bit is libwavpack's own order: its decimator weights term i by the bit `0x80 >> (i & 7)` of history byte `i >> 3` (`unpack_dsd.c`, `decimate_dsd_init`, 5.6.0), and the WavPack decoder reverses the bits only for the MD5 of a source stored least significant bit first (`AudioDigest.cs`, the comment at lines 9-10 and lines 146-153). A DSF decoder reverses its bytes before writing them.
- **The rest of the contract stays:** `DeclareOutput` once, `Write` in stream order, `WithholdFromMeasurements` and `Withhold` in bytes, `End` in bytes.
- **What changes:**
  - WavPack's `StreamDecoder.Complete` declares a `Dsd` output and writes the set's planes, as it does for PCM (`if (!_isDsd)` at line 462 goes).
  - `DecodeSession` stops reporting "the stream decodes to DSD, which is not measured" (line 473); `DecodeSetup.IsDsd` keeps saying the setup's unit is bytes.
  - Every `IPcmSink` of the front ends and tests accepts `Dsd` blocks or refuses the stream: the test hashing sink hashes them in the canonical layout of DSD (interleaved bytes, first bit in the most significant bit), so `decoded_pcm_md5` becomes defined for DSD fixtures.
- **Option (b) of decision 1** puts the converter in `Core.Abstractions`, where every decoder can call it, and the decoders write `Float32`. Rejected in the recommendation for the reasons in the decision; it remains possible later without a change to the filter.

### The host's converter

- **`DsdConverter`,** internal to `Encspect.Host`, sits between `GuardedSink` and `StreamMeasurer` for a stream whose declared output is `Dsd`. It exists only where `DecodeOptions.Measure` is set, as the measurer does.
- It turns each `Dsd` block into `Float32` blocks at the output rate, maps the positions and spans from bytes to output samples, and hands the measurer a `PcmFormat` of the output rate with the conversion's description (below).
- The measurer then works as for any `Float32` stream, with the differences of [What the measurements must know](#what-the-measurements-must-know).
- One converter instance per stream, created with the measurer; the coefficient tables are immutable and shared, so no per-call state sits in a shared instance.

## The decimation

### Rates (decision 2)

| Name | Bit rate | Output (2a) | Total decimation | Stages after the first |
| --- | --- | --- | --- | --- |
| DSD64 | 2,822,400 Hz | 176,400 Hz | 16 | 1 halfband |
| DSD128 | 5,644,800 Hz | 176,400 Hz | 32 | 2 |
| DSD256 | 11,289,600 Hz | 176,400 Hz | 64 | 3 |
| DSD512 | 22,579,200 Hz | 176,400 Hz | 128 | 4 |
| DSD64, 48 kHz family | 3,072,000 Hz | 192,000 Hz | 16 | 1 |

- The names are the bit rate over 44.1 kHz (or 48 kHz); the WavPack fixtures hold DSD64 and DSD128 (`make_external_wavpack_fixtures.py`, lines 109-115, DSF sources at 2,822,400 and 5,644,800 Hz).
- **The rule for any rate R:** the output rate is R / 2^k for the k ≥ 3 that puts it in 128 to 256 kHz; R / 2^k must be a whole number of Hz, and k = 3 is the least (the first stage decimates by 8). A rate that has no such k (below 1,024,000 Hz, or not divisible) is not measured: status `NotPossible`, "the DSD rate does not convert to a whole output rate". WavPack's rates are the stored rate times 2^power times 8 (`Reader.NativeRate`), so the standard ones all have it.

### Stages (decision 3)

- **First stage, on the 1-bit samples, decimating by 8:** one output per input byte, at R / 8. An FIR on samples of ±1 is a sum of ±c_i, so it is computed by table lookup, eight taps at a time: for each byte of the history, a table of 256 sums of its eight signed coefficients. libwavpack does exactly this (`decimate_dsd_init`, `decimate_dsd_run`, 5.6.0, BSD 3-clause; the technique also in Gesemann's dsd2pcm, described downstream as BSD-licensed, whose original license text this draft could not read).
- **Halfband stages, each decimating by 2,** on the integer output of the stage before, down to the output rate. A halfband filter has every other coefficient 0 but the center, so it costs about half its length (Vaidyanathan 1993, chapter 4; Mintzer 1982).
- **Why this split:** a multistage decimator needs far fewer operations than one filter at the full rate, since the early stages may have wide transition bands (Crochiere and Rabiner 1975; 1983, chapter 5); the first stage on 1-bit samples costs one lookup per eight taps, so it can be long.
- **Specification of each stage,** with fp the passband edge (80 kHz at 176.4 kHz) and fo the output rate:
  - passband 0 to fp, ripple under 0.001 dB;
  - stopband from (its output rate) − fp: every band that folds into 0 to fp at that stage's output is attenuated by the stopband, and what folds between fp and fo / 2 is removed by the next stage or lies beyond fp at the end (the standard multistage argument, Crochiere and Rabiner 1975). So the output is free of aliasing from 0 to fp, and the band from fp to fo / 2 holds the last stage's transition and its aliases: the measurements treat it as outside the passband;
  - linear phase (symmetric taps), and the chain's delay removed, so that output sample n stands for the time of byte n × 2^(k−3), the grids and the sample locators keep the file's time, and the channels stay aligned.
- **Design method:** the Kaiser window (Kaiser 1974; Oppenheim and Schafer, chapter 7), whose length and shape follow in closed form from the attenuation and transition width, so a script reproduces it without an optimizer. Parks-McClellan (Parks and McClellan 1972) needs fewer taps for the same specification and can replace it in the implementation if the tap counts matter; either way the tables are format data of this project, not ported code.
- **The prototype** (numpy, Kaiser window, fp = 0.45 fo, coefficients rounded to 2^-30; not committed, and reproducible from the method below): the taps of each stage and the worst passband ripple and stopband found on a grid of 40,001 points:

| Source | Stopband aimed at | First stage | Halfbands (taps, nonzero) | Ripple | Stopband reached |
| --- | --- | --- | --- | --- | --- |
| DSD64 | 140 dB | 135 taps (17 lookups) | 185, 93 at 352.8 kHz | 2.5 × 10^-6 dB | 137.6 dB |
| DSD128 | 140 dB | 97 (13) | 35, 19; 185, 93 | not evaluated | not evaluated |
| DSD512 | 140 dB | 79 (10) | 23, 13; 25, 13; 35, 19; 185, 93 | 3.4 × 10^-6 dB | 133.5 dB |
| DSD64 | 120 dB | 115 (15) | 159, 81 | 2.1 × 10^-5 dB | 118.6 dB |

  - Each stage: length N = ceil((A − 7.95) / (14.36 Δf)) + 1, made odd, with A the attenuation in dB and Δf the transition width over the stage's input rate; β = 0.1102 (A − 8.7); the cutoff in the middle of the transition (Oppenheim and Schafer, chapter 7). A halfband's cutoff falls at a quarter of its input rate, so every other tap is 0.
  - Kaiser's length formula falls 2 to 7 dB short of the aim; the implementation adds taps until every stage reaches it, and a test holds it (below). The 80 kHz edge (0.4535 fo) adds a few taps to the last halfband.
- **libwavpack's filter (option 3c),** its 56 taps evaluated at 2,822,400 Hz (`unpack_dsd.c` lines 470-482; its comment says "< 0.5 dB down at 20 kHz, > 100 dB stopband attenuation (fs/12)"): −0.42 dB at 20 kHz, −2.68 dB at 50 kHz, −6.98 dB at 80 kHz, −39.2 dB at 176.4 kHz, and at most −100.5 dB from 235.2 kHz (R / 12) up. It is made for an output at R / 8 heard up to 20 kHz, not for measuring the ultrasonic band.

### Scale

- **Full scale is 100 % modulation:** a run of ones converts to +1.0 and a run of zeros to −1.0, so the sample peak in dBFS is the peak modulation.
- A filter with negative taps can overshoot ±1.0 (the prototype's halfband has a sum of absolute taps of 1.94); the output is `Float32` and never clipped, so the measurements count it as over full scale, as they count a lossy decoder's overs.
- Whether SACD's reference level lies below 100 % modulation is stated in the Scarlet Book, which is not public; nothing in the figures or articles depends on it, and the article leaves it out until a citable source says it.

## Determinism (decision 4)

- **Integers, exact:**
  - samples: full scale (100 % modulation) is 2^26 at every stage, 2 bits more than `Float32` keeps;
  - first stage: integer coefficients scaled so that their sum is 2^26; a table entry is a sum of eight of them with signs, so the stage's output is an exact `int`;
  - halfbands: coefficients rounded to integers at 2^30, products summed in `long`, then rounded back to 2^26 by adding 2^29 and shifting right 30 (nearest, halves up);
  - the worst case: a stage's output is at most its input bound times the sum of its absolute taps, under 7 times full scale over the prototype's longest chain (1.29 × 1.26 × 1.29 × 1.40 × 1.94 at DSD512), so samples stay below 2^29 and a halfband's sum below 2^29 × 2^30 × 1.94, under 2^61. The implementation computes the bound of its own tables in a test and drives the chain with the input that reaches it (the signs of the composite taps);
  - the result divided by 2^26 into `Float32` through `double` (`(float)(double)value`), one correctly rounded step on every platform: a value below 2^53 converts to `double` exactly.
- So the output does not depend on the platform, the JIT or NativeAOT, block sizes or vector width. The float rules of [`CLAUDE.md`](../../CLAUDE.md) still apply to the code (it is measurement code): no `ArrayPool<T>.Shared`, `Vector128` element-wise only, each kernel `[MethodImpl(MethodImplOptions.AggressiveOptimization)]`. There is no recursive state to flush.
- **Fixed positions:** each output's inputs are fixed by its position in the stream (byte n × 2^(k−3) and its neighbors), never by where a block starts; the converter keeps each stage's history across blocks.
- **The coefficients** are integer tables in the source, written by a design script in `scripts/` from the parameters above; [development.md](../development.md) names the script as their source and the test below as their check, as it does for other tables. The tables are not recomputed at run time, so no `DetMath` is needed; the first stage's lookup tables are built from the integer coefficients by integer sums.
- **Held by:** `MeasurementDeterminismTests` pins hashes of the converter's raw output on the DSD fixtures and scans the host assembly as now.

## Work and memory

- **Charged to the measurements' budget,** counted apart from the decoders' ([spectral-analysis.md](spectral-analysis.md#the-work-budget)), per input byte of each converted channel, before the work: the first stage's lookups per byte, plus each halfband's nonzero taps divided by the bytes per output of that stage, plus a fixed part per block and channel as the measurer has. With the 140 dB prototype that is about 64 units a byte at DSD64 (17 + 93 / 2) and 28 at DSD512 (10 + 13 / 2 + 13 / 4 + 19 / 8 + 93 / 16): **estimates** from the tap counts; `MeasurementWorkTests` times the converter against the reference's time per unit, as for every measurement.
- **What a file costs (estimate):** an hour of stereo DSD64 is 2.54 × 10^9 bytes of channels, about 1.6 × 10^11 units, about 100 s at 0.6 ns a unit, plus the measurements at 176.4 kHz. Option 2b roughly halves the last stage and the measurements' samples. Verification alone (`--verify` without measuring) costs nothing more, under decision 1a.
- **The bound** is the measurements' as it stands: the larger of 2^35 units and the decoder's `WorkPerInputByte` times the coded bytes. A DSF or DSDIFF decoder declares a `WorkPerInputByte` that covers the conversion and the measurements of a byte (at least about 150 units; the default 2,048 does).
- **Memory per stream, bounded whatever its length:** for each converted channel the first stage's history (at most 17 bytes) and each halfband's delay line (at most 185 `long`s), under 4 KiB a channel, for at most the 32 channels the measurer measures; the lookup tables are static, one set per first stage (about 35 KiB at DSD64, at most about 140 KiB for the four). The measurer's own state at 176.4 kHz is that of a 16,384-point stream, reserved from the 64 MiB bound as now.
- **Cancellation:** the converter checks the token with the measurer's checks (every 64 Ki samples and every block) and never throws to the decoder.

## Damage, gaps and ends (decision 5)

- **Positions:** a span of bytes [a, b) maps to output samples by where each output's inputs lie. Output n stands for byte n × 2^(k−3); its inputs reach about half the chain's support on each side (about 0.3 ms, 50 outputs at DSD64 with the prototype).
- **A gap** (a jump of `Position`, a lost unit): the outputs that stand for bytes inside the gap are lost samples, counted as the measurer counts a jump. The converter resets its histories at the first byte after it.
- **A withheld unit** (`WithholdFromMeasurements`, "checksum failed"): the outputs that stand for its bytes, and those whose inputs reach into it, are withheld as "checksum failed": the output that depends on a failed unit, as [damaged-units.md](damaged-units.md#what-is-withheld-and-the-gap-after-it) has it. Measuring resumes after them as after a jump.
  - For WavPack this is the set the decoder already withholds when any block of it fails (a block CRC, the block checksum, an extended CRC, a muted block of 0x55): the set's bytes and about 50 outputs on each side.
  - DSF stores no per-unit check; DSDIFF and DST are for their own designs to survey. A format with none is measured as it is decoded ([damaged-units.md](damaged-units.md#units-with-no-check)).
- **The outputs next to a gap and at the stream's ends** have inputs that are not there: decision 5. Recommended, a sixth `WithholdReason`, `FilterEdge` ("filter edge", JSON `filterEdge`, a field in `WithheldCounts`), reported by the converter itself; the edge next to a withheld unit counts as "checksum failed" instead.
- **A cut last unit or a byte count that does not fill the last output:** the leftover bytes feed only edge outputs.

## What the measurements must know

- **The record:** `StreamMeasurements` gains a `Conversion` (null for every other stream): the source format and bit rate, the output rate, the passband edge, the stopband attenuation reached and the filter's version ("dsd-pcm 1"), so a figure's basis is in the report and a later filter changes the version and the goldens together. The text line reads like "converted from DSD64 to 176.4 kHz, passband to 80 kHz".
- **Samples, lost and withheld** are counted at the output rate; the parser's figures keep counting bits.
- **Spectral cutoff:** searched from 2 kHz up to the passband edge instead of Nyquist less 1 %, and the status text says so; the converter's own transition from fp to fo / 2 is never searched, so it cannot be reported as the audio's. The edge at another rate's Nyquist frequency is searched within the same range.
- **Spectrum and grid:** computed to Nyquist (88.2 kHz) as for any stream; the descriptions say that the band above the passband edge holds the converter's transition.
- **Left out (decision 7):** bit-depth usage, digital silence and clipping runs, which would describe the converter (a run of 0x55 bytes, the idle pattern libwavpack mutes to, converts to the filter's response at R / 2, not to 0). The record says they do not apply to converted DSD.
- **Measured as for any stream:** levels (peak as peak modulation, RMS, DC), loudness (BS.1770-5 at 176.4 kHz, with coefficients derived for that rate as now), true peak (2 times oversampling from 96 kHz up to 192 kHz, as now). BS.1770's K-weighting does not cut ultrasonic power, so shaped noise adds to RMS and loudness; how much, on real files, is not measured yet (**unverified**), and the article says that the band levels show the power above 20 kHz.
- **Ultrasonic Band Levels (decision 6a):** from the average spectrum the measurer already keeps, the mean power in 20 to 40 kHz and in 40 to 80 kHz, in dB on the spectrum's own scale ([spectral-analysis.md](spectral-analysis.md#db-scale-and-quantization)), per channel and combined, at 0.1 dB. A band is reported where the stream's passband (Nyquist less 1 % for PCM, the passband edge for converted DSD) reaches its top, so every measured stream at 88.2 kHz or more gets the first band and every stream at 176.4 kHz or more both. A new figure for all formats in one change, as [`CLAUDE.md`](../../CLAUDE.md) asks of a concept that is not one format's.
- **Articles:** `dsd-to-pcm` (what the conversion does, its passband and what lies beyond it, why some figures are left out) and `ultrasonic-band-levels`; the WavPack `wavpack-dsd` article links to the first.

## Checks

- **Closed-form signals, exact:** with integer arithmetic the expected output is computable in the test, digit for digit:
  - all ones and all zeros: the sum of the composite coefficients, +1.0 and −1.0 after the scale;
  - the alternating pattern 0x55 (and 0xAA): the chain's response at R / 2, a constant;
  - one bit flipped in an alternating stream: the composite impulse response, which pins the taps, the bit order and the delay removal (the peak at the output that stands for that bit's byte);
  - a periodic pattern of a few bytes: a periodic output computed independently with `BigInteger` sums.
- **The filters' specification,** from the integer tables: passband ripple and the stopband over every band that folds into the passband, evaluated in double in the test (test code, not under the determinism rules), against the stated figures.
- **A known modulator's input:** a fixture script with a sigma-delta modulator of the project's own code (a fifth-order structure as Schreier and Temes, chapter 4, describe it, its output committed so platforms cannot differ) over known signals: a 1 kHz sine at −6 dB of full modulation, two tones, a 20 kHz-band-limited noise and a stretch of the idle pattern. The converted output, against the input band-limited to the same passband, must match in level within 0.01 dB and in phase at zero lag, with the error power at least 100 dB below the signal in 20 Hz to 20 kHz (a threshold the implementation sets from the modulator's in-band noise). The existing WavPack DSD fixtures come from a first-order modulator over 300 and 600 Hz tones with a 3 Hz envelope (`wavpack_signal.py`, `dsf`), which already gives the expected frequencies and envelope.
- **libwavpack as a black box (BSD 3-clause, already pinned by `wavpack_tool.py`):** `wvunpack --raw-pcm` (5.6.0 `cli/wvunpack.c`, line 175; `OPEN_DSD_AS_PCM`, 24-bit PCM at R / 8) on the WavPack DSD fixtures, against the analyzer's first-stage kernel loaded in a test with libwavpack's 56 coefficients, its scaling and its history primed with 0x55: bit-exact after its first 6 outputs, which `extrapolate_pcm` replaces (`unpack_dsd.c` lines 621-660). This checks the lookup kernel, the bit order, the channel planes and the positions apart from the coefficients.
- **FFmpeg as a black box** (no source read): its DSD decoding of the same files, compared by the level of the tones and their frequencies within a tolerance, since its filter differs; what rate it outputs is observed in the cross-check, not assumed here.
- **Fixtures:** the 15 WavPack DSD files exist (`tests/fixtures/wavpack/*dsd*`), but the longest lasts 0.19 s, under one 400 ms gating block. New: a WavPack DSD64 and DSD128 file of about 2 s from the modulator above (written by `wavpack` from a DSF the script builds, as now), and a DSD64 file with one block's CRC changed, for the withheld set and its edges. DSF and DSDIFF fixtures wait for their parsers; their decoders then reuse every check through the same converter.
- **Goldens:** the `.measure.json` of the WavPack DSD fixtures change from "not measured" to figures; the conversion record and the withheld counts are in them.
- **Review:** one independent review of the design's implementation pull request, as for every implementation.

## Rollout

- **One pull request:** `SampleFormat.Dsd` and `WithholdReason.FilterEdge`, the WavPack decoder's DSD output, the converter, the measurer's changes, Ultrasonic Band Levels for every format, the design script and its tables, the fixtures, tests, goldens, articles and docs ([wavpack.md](../formats/wavpack.md), [spectral-analysis.md](spectral-analysis.md)'s "Channels, rates, widths and DSD", [development.md](../development.md)).
- **Later, in their own items:** the DSF and DSDIFF decoders write `Dsd` blocks (DSF's bytes reversed to the first bit in the most significant bit, its 4,096-byte blocks per channel into planes); a DST decoder (ISO/IEC 14496-3, subpart 10, "lossless coding of oversampled audio") writes them too; HXLC's DSD mode likewise.

## Not covered

- Playback and any PCM output to the user: the converted PCM reaches only the measurements.
- DSD over PCM (DoP), which carries DSD bits inside 24-bit PCM samples of a WAV or FLAC file: such a file is measured as the PCM it is. Recognizing it is a later item, from the DoP open standard, once a fixture shows it.
- Stated SACD levels and any statement about how loud DSD "should" be (no public source).
- A DSD rate that does not convert to a whole output rate, and channels beyond the measurer's 32.
- Any verdict on the source of the DSD (PCM made into DSD, a modulator named): the edge, band levels and spectrum are figures.
- HXLC 1.4's player source is GPL and was not read; nothing here comes from it or from any GPL or LGPL code.

## Sources

- **Read for this draft:**
  - libwavpack 5.6.0 (SHA-256 8cbfa159…, BSD 3-clause): `src/unpack_dsd.c` lines 450-660 (the decimation filter, its tables, reset and extrapolation), `src/open_utils.c` lines 199-215 (`OPEN_DSD_AS_PCM`: 24-bit output), `include/wavpack.h` lines 244-247 and 324-326, `cli/wvunpack.c` lines 175 and 1584-1587.
  - The repository: [wavpack.md](../formats/wavpack.md), the WavPack decoder (`StreamDecoder.cs`, `DsdBlockDecoder.cs`, `AudioDigest.cs`, `DecodeFeed.cs`, `Reader.NativeRate`), [decoders.md](decoders.md) (the PCM path, work units, WavPack as built), [lossy-decoders.md](lossy-decoders.md) (output and determinism, withheld output), [spectral-analysis.md](spectral-analysis.md) (rates, widths and DSD; cutoff; levels; loudness; true peak; budget and memory), [damaged-units.md](damaged-units.md), [architecture.md](../architecture.md).
  - The ISO catalogue entry for ISO/IEC 14496-3:2001/Amd 6:2005, "Lossless coding of oversampled audio" (subpart 10, DST), found by search; the standard's text was not read.
- **Cited for methods, not reread for this draft** (the implementation reads the sections it follows):
  - J. F. Kaiser, "Nonrecursive digital filter design using the I0-sinh window function", Proc. IEEE ISCAS, 1974.
  - A. V. Oppenheim, R. W. Schafer, *Discrete-Time Signal Processing*, 3rd ed., Pearson, 2010, chapter 7 (the Kaiser window method).
  - T. W. Parks, J. H. McClellan, "Chebyshev approximation for nonrecursive digital filters with linear phase", IEEE Trans. Circuit Theory 19(2), 1972.
  - R. E. Crochiere, L. R. Rabiner, "Optimum FIR digital filter implementations for decimation, interpolation, and narrow-band filtering", IEEE Trans. ASSP 23(5), 1975; and *Multirate Digital Signal Processing*, Prentice Hall, 1983.
  - F. Mintzer, "On half-band, third-band, and Nth-band FIR filters and their design", IEEE Trans. ASSP 30(5), 1982; P. P. Vaidyanathan, *Multirate Systems and Filter Banks*, Prentice Hall, 1993.
  - R. Schreier, G. C. Temes, *Understanding Delta-Sigma Data Converters*, Wiley-IEEE Press, 2005.
  - D. Reefman, E. Janssen, "Signal processing for Direct Stream Digital: a tutorial for digital sigma delta modulation and 1-bit digital audio", Philips Research, 2002; S. P. Lipshitz, J. Vanderkooy, "Why 1-bit sigma-delta conversion is unsuitable for high-quality applications", AES 110th Convention, 2001, preprint 5395. Background on noise shaping only; no figure here comes from them.
- **Not used:** FFmpeg's DSD code (LGPL; its dsd2pcm derivative included), HXLC 1.4's source (GPL), and dsd2pcm itself until its original license text is read.

## Unverified claims and estimates

- The tap counts, ripple and attenuation are from the uncommitted prototype (Kaiser designs at fp = 0.45 fo), not from committed tables.
- The work per byte and the hour's cost are estimates from tap counts at 0.6 ns a unit.
- The effect of the shaped noise on RMS, loudness and true peak of real DSD files is not measured.
- Whether the spectral cutoff search finds an edge at 22.05 kHz in DSD made from 44.1 kHz PCM, where the shaped noise rises right above it, is not tried; a fixture of the modulator over a 20 kHz-band-limited noise answers it.
- The original license of dsd2pcm; FFmpeg's output rate for DSD.
