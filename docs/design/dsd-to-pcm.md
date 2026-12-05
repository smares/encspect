# DSD to PCM: a conversion for the measurements

Status: approved by the project lead on 2026-12-01, with every decision of [Decisions](#decisions) as recommended (decision 8: levels, loudness and true peak over the full passband, as for every other hi-res file), after an independent review the same day (two blocking findings, fourteen others, all taken in). It is built on the branch `feat/dsd-to-pcm` (see [As built](#as-built), which lists where the build departs from this text). The item "DSD to PCM" of the [plan](../plan.md) (item 9, "Decoding limits that need no new source"), designed first as [wavpack.md](../formats/wavpack.md#not-covered) asks. Claims about the code were checked at 58d983d05 (main).

- **Users:** WavPack DSD now; the DSF and DSDIFF parsers later ([planned.md](../formats/planned.md#5-dsf-and-dsdiff), item 5, with DST-compressed DSDIFF named and measured); HXLC's DSD mode (its plan item 19, in a change not yet on main).
- **What it is for:** the measurements of [spectral-analysis.md](spectral-analysis.md) read PCM; today a DSD stream gets "not measured: the stream decodes to DSD". This conversion gives them PCM. It is never playback or an export.
- **What it needs no new source for:** the decoders already produce the 1-bit samples (WavPack's `DsdBlockDecoder`); the conversion is a decimation filter, designed from textbooks and papers, checked against permissively licensed code run as a black box.

## Decisions

Each with options and a recommendation; the body gives the reasons.

1. **How DSD reaches the measurements.**
   - (a) **Recommended:** the decoders write the DSD bytes to the sink as a new `SampleFormat.Dsd`, and the host converts them for the measurer, on the measurer's side of its queue, only when the analysis measures. One converter for every format, under the measurements' budget and determinism rules; the front end's sink can get the exact decoded DSD.
     - This reverses a line of [spectral-analysis.md](spectral-analysis.md) ("a DSD-to-PCM conversion, which is a decoder's job, not a measurement's", in its scope); the implementation amends it.
     - One unit for a `Dsd` stream: the byte of eight samples of one channel, for the rate, the positions, the lengths and the spans (`SampleRate` is the bit rate over 8, `BitsPerSample` 8, as `DecodeSetup.BitsPerSample` already is for WavPack DSD).
     - A library API change: a new `SampleFormat` value reaches the `IPcmSink` of library users ([library.md](../library.md): semantic versioning, an API-compatibility check). Recommended within (a): opt-in, `DecodeOptions.WriteDsd` (default off), so a sink that does not ask gets no `Dsd` blocks and no caller breaks; the alternative is a stated breaking change in the release notes.
   - (b) A converter in `Core.Abstractions` that each decoder calls, writing `Float32` PCM to the sink. No new sample format, but every decoder pays for the conversion also when only verifying, on the decoder's thread; the front end gets converted PCM instead of what the file holds; each decoder maps its byte positions to PCM positions itself.
2. **The output rate.**
   - (a) **Recommended:** 176.4 kHz for DSD rates that are multiples of 44.1 kHz and 192 kHz for those of 48 kHz, from DSD64 to DSD1024, so that a DSD64 and a DSD256 file are measured on one grid and the band where the modulator puts its noise is in view.
   - (b) 88.2 or 96 kHz: less work (about 40 % less, a rough **estimate** from the tap counts), but only the start of the noise rise of DSD64 shows, and almost none of DSD128 and above.
   - (c) The DSD rate over 8, as libwavpack's `OPEN_DSD_AS_PCM` gives (352.8 kHz for DSD64, 2,822.4 kHz for DSD512): bit-exact with `wvunpack --raw-pcm`, but the rate and the cost grow with the DSD rate, and above 384 kHz the measurements' frames get shorter than 85 ms.
   - (d) A rate that scales with the DSD rate (DSD64 at 176.4 kHz, DSD128 at 352.8 kHz, ...): keeps each modulator's noise band in view at a cost that grows with the rate.
3. **The filter.**
   - (a) **Recommended:** a multistage FIR designed for this purpose: a first stage of 8m taps on the 1-bit samples, decimating by 8, then halfband stages; the passband to 80 kHz at 176.4 kHz (0.4535 of the output rate, 87.07 kHz at 192 kHz), no aliasing into the passband, stopbands of at least 140 dB.
     - 8m taps (an even, symmetric first stage, as libwavpack's 56 are): the pattern 0x55 converts to exactly 0, the filter's center falls in the middle of a byte, so its delay is removed exactly, and no lookup table is part empty.
     - The first stage's integer taps at 2^29 (2^26, the sample scale, would hold its stopband near 134 dB, below the aim), its output rounded once to 2^26; every stage's integer taps sum exactly to its scale (decision 4).
   - (b) The same at 120 dB: about 15 % fewer taps (the prototype below), aliases of the shaped noise 20 dB closer to the in-band floor.
   - (c) libwavpack's 56-term filter as the first stage, then halfbands: the first stage is then bit-exact with `wvunpack --raw-pcm`, but it falls 2.7 dB by 50 kHz and 7.0 dB by 80 kHz (computed from its taps, below), so the ultrasonic figures would read low unless corrected.
4. **The arithmetic.**
   - (a) **Recommended:** integers throughout, exact: the first stage sums integer taps by table lookup, the halfbands multiply integer taps in 64-bit sums; the result is rounded once to `Float32` at full scale ±1.0.
   - (b) Doubles under the measurement rules of [`CLAUDE.md`](../../CLAUDE.md): deterministic too, but with more to hold (summation order, no fused multiply-add) and no exact expected values for the tests.
5. **The outputs whose filter reaches over samples that are not there.**
   - (a) **Recommended:** after a gap, `AfterGap` ("after a gap"), which is already defined as output that depends on a filter's history after a gap; next to a unit whose checksum failed, "checksum failed", on both sides, since they depend on it; and a sixth reason, `FilterEdge` ("filter edge", JSON `filterEdge`), only for the outputs before a gap and at the stream's two ends, which follow no gap. About 50 outputs at 176.4 kHz on each side of each (0.3 ms), so every DSD report carries about 100 filter-edge samples.
   - (b) `AfterGap` for every such output, also before a gap and at the ends: no new reason, but "after a gap" would then name outputs that precede a gap or follow none.
   - (c) The edges computed from a history of 0x55 (which converts to exactly 0), as libwavpack's `decimate_dsd_reset` primes it: no withheld outputs, but those outputs would come from samples the file does not hold.
6. **The DSD figure.**
   - (a) **Recommended:** "Ultrasonic Band Power": the power of the average spectrum summed over the rows of 20 to 40 kHz and of 40 to 80 kHz (band power, not mean power per row, so it does not depend on the row width), in dB on the spectrum's scale, per channel and combined, for **every** measured stream whose search reaches a band's top (a 96 kHz FLAC file gets the first band); and the conversion itself on the record (source rate, output rate, passband edge, stopband, filter version). For all formats in the same change, or for the PCM formats as a queued follow-up if the change grows too large, as [`CLAUDE.md`](../../CLAUDE.md) allows.
   - (b) As (a), plus the frequency where the noise floor rises a set distance above its level from 2 to 20 kHz: a threshold of this design's choosing, which no fixture backs yet.
   - (c) No new figure: the spectrum, the grid and the searched figures only.
7. **The searched figures and the levels that would describe the converter.**
   - (a) **Recommended:** for converted DSD, the top of the search (row 506 of 512 today, 99 % of Nyquist) becomes the last row wholly under the passband edge (row 463 at 176.4 and at 192 kHz), one rule in the measurer for every figure that searches toward Nyquist or clips at that row: the spectral cutoff, the partial cutoff, the spectral bandwidth, the spectral slope, the spectral holes, the edge at a lower rate's Nyquist frequency, the mid/side figures, inter-channel coherence and replicated bands (the table in [What the measurements must know](#what-the-measurements-must-know)). Bit-depth usage and clipping runs are left out, since they would describe the converter's rounding; digital silence is measured, since only runs of 0x55 (or 0xAA) convert to exact zeros, which describes the file.
   - (b) Every figure as for PCM, with the articles explaining what the converter does to each: figures such as the spectral slope would then always report the converter's own fall.
   - (c) Every searched figure left out for converted DSD: safe, but the edge at 22.05 kHz of DSD made from 44.1 kHz PCM would go unreported.
8. **Levels, loudness and true peak over the passband.** The modulator's noise lies in the passband up to 80 kHz, and BS.1770's K-weighting does not cut it (its shelf runs to Nyquist).
   - (a) **Recommended:** measured over the whole passband, as BS.1770-5 measures any stream at its rate and as a 176.4 kHz PCM file with the same content is measured; Ultrasonic Band Power stands beside them, and the `dsd-to-pcm` article says how much the noise can add. One rule for every format.
   - (b) Measured on a copy band-limited to 20 kHz: closer to what is audible, but a figure no other stream gets, and a second lowpass at the output rate to pay for.
   - (c) Both, the band-limited ones as extra figures beside the standard ones.
   - **Measured on the WavPack DSD modulator** (below): on `external-dsd-64-md5.wv` the full passband reads 0.02 LU louder (an ungated mean: the file is 0.19 s, shorter than a gating block), the sample peak 0.15 dB higher; the same first-order modulator run for 3 s reads 0.07 LU louder; 40 dB quieter it reads **6.8 LU** louder (−34.81 against −41.60 LUFS), RMS 6.4 dB and sample peak 11.3 dB higher. So the effect is small at full level and large in quiet passages, for this modulator; a real encoder's higher-order modulator is not measured yet (**unverified**).

## Scope

- **In:** the sample format by which decoders hand DSD on, the host's converter, what the measurer does differently for converted DSD, the figure added, the checks and fixtures, and the WavPack decoder's change from no output to DSD output.
- **Out:** the DSF, DSDIFF and DST parsers and decoders (each writes DSD to the sink as below, in its own pull request), HXLC, playback and export, and the SACD disc format.

## Purpose

- **What the PCM is for:** the figures of [spectral-analysis.md](spectral-analysis.md) on a DSD stream: the spectrum and its grid, the searched figures (the spectral cutoff, the edge at a lower rate's Nyquist frequency, which DSD made from 44.1 kHz PCM can show at 22.05 kHz, and the rest), levels, loudness and true peak.
- **What DSD brings of its own:** a sigma-delta modulator puts its quantization noise above the audio band by noise shaping (Schreier and Temes, chapter 1; for DSD, Reefman and Janssen 2002 and Lipshitz and Vanderkooy 2001). Where the noise lies and how loud it is depends on the modulator, so it is a figure worth reporting (decision 6), with a unit and a basis and no verdict.
- **Never:** playback, a PCM file, or a verdict ("converted from PCM", "fake DSD"). An edge at 22.05 kHz is reported as the existing edge figure reports any edge.

## Where the conversion lives

### The sample format on the sink (decision 1)

- **`SampleFormat.Dsd`,** a new value. One unit throughout: the byte of eight 1-bit samples of one channel.
  - `PcmFormat.SampleRate` is the bytes a second of a channel, the bit rate over 8 (352,800 for DSD64), and `BitsPerSample` is 8, as `DecodeSetup.BitsPerSample` is for WavPack DSD today ([decoders.md](decoders.md#as-built-in-step-3-wavpack), "PCM format"), so `DecodeSession`'s canonical layout and every count agree. The bit rate is the rate times 8, and only the conversion's record and the descriptions name it.
  - A block's `Integers` hold one byte per element, 0 to 255, with **the first sample in time in the most significant bit**; `Length`, `Position`, `Stride`, `End`, `Withhold` and `WithholdFromMeasurements` count bytes, as WavPack's `CodedFrame.FirstSample` and `DecodeSetup.Samples` already do.
  - The int planes the WavPack decoder already fills carry the bytes, so no new span type enters `PcmBlock`.
  - The first sample in the most significant bit is libwavpack's own order: its decimator weights term i by the bit `0x80 >> (i & 7)` of history byte `i >> 3` (`unpack_dsd.c`, `decimate_dsd_init`, 5.6.0), and the WavPack decoder reverses the bits only for the MD5 of a source stored least significant bit first (`AudioDigest.cs`, the comment at lines 9-10 and lines 146-153). A DSF decoder reverses its bytes before writing them.
  - `PcmFormat.ChannelLayout` as for PCM: WavPack's channel mask, DSF's channel type and DSDIFF's channel IDs once their parsers exist; the LFE stays out of the combined spectrum, as for every stream.
- **A stream whose length is not whole bytes:** a DSF file states its sample count per channel in bits and fills its last block to 4,096 bytes with zero bytes (the fixture script writes the count as `bytes_per_channel * 8` and pads with zeros, `wavpack_signal.py` lines 133-139; Sony's specification is for the DSF design to read). The decoder writes whole bytes only: a last partial byte is not written (its bits feed only trailing filter-edge outputs), and padding past the count is never written, since a zero byte converts to −1.0, full negative modulation.
- **Opt-in (decision 1):** with `DecodeOptions.WriteDsd` off, the host's `GuardedSink` passes `Dsd` blocks to the converter only and not to the front end's sink; the CLI's and the tests' sinks turn it on. With it on, a sink accepts `Dsd` blocks or refuses the stream; the test hashing sink hashes them in the canonical layout of DSD (interleaved bytes, first sample in the most significant bit), so `decoded_pcm_md5` becomes defined for DSD fixtures.
- **What changes in the code:**
  - WavPack's `StreamDecoder.Complete` declares a `Dsd` output and writes the set's planes, as it does for PCM (`if (!_isDsd)` at line 462 goes).
  - `DecodeSession` stops reporting "the stream decodes to DSD, which is not measured" (line 473); `DecodeSetup.IsDsd` keeps saying the setup's unit is bytes.
- **Option (b) of decision 1** puts the converter in `Core.Abstractions`, where every decoder can call it, and the decoders write `Float32`. It remains possible later without a change to the filter.

### The host's converter

- **`DsdConverter`,** internal to `Encspect.Host`, belongs to the measurer of a stream whose declared output is `Dsd`. It exists only where `DecodeOptions.Measure` is set.
- **On the measurer's side of the queue:** with parallel decoding the measurer runs on a thread of its own and takes copied blocks from a bounded queue ([spectral-analysis.md](spectral-analysis.md#parallel-decoding-and-the-gui)); the queue carries the `Dsd` bytes, an eighth of the samples at DSD64's first output rate, and the converter runs after it, so the decoder's thread does not pay for the conversion. Without parallel decoding both run on the analysis thread, as the measurer does today.
- It turns each `Dsd` block into `Float32` blocks at the output rate, maps the positions and spans from bytes to output samples, and hands the measurer a `PcmFormat` of the output rate with the conversion's description (below).
- One converter instance per stream, created with the measurer; the tap tables are immutable and shared, so no per-call state sits in a shared instance.

## The decimation

### Rates (decision 2)

| Name | Bit rate | Output (2a) | Total decimation M | Stages after the first |
| --- | --- | --- | --- | --- |
| DSD64 | 2,822,400 Hz | 176,400 Hz | 16 | 1 halfband |
| DSD128 | 5,644,800 Hz | 176,400 Hz | 32 | 2 |
| DSD256 | 11,289,600 Hz | 176,400 Hz | 64 | 3 |
| DSD512 | 22,579,200 Hz | 176,400 Hz | 128 | 4 |
| DSD1024 | 45,158,400 Hz | 176,400 Hz | 256 | 5 |
| DSD64, 48 kHz family | 3,072,000 Hz | 192,000 Hz | 16 | 1 |

- The names are the bit rate over 44.1 kHz (or 48 kHz); the WavPack fixtures hold DSD64 and DSD128 (`make_external_wavpack_fixtures.py`, lines 109-115, DSF sources at 2,822,400 and 5,644,800 Hz).
- **The rule for any bit rate R:** the output rate is R / M for the M = 2^k, k from 4 to 8, that puts it in the half-open range from 128 kHz to under 256 kHz, and R / M must be a whole number of Hz. A rate with no such M is not measured: status `NotPossible`, "the DSD rate does not convert to a whole output rate" (also below 2,048,000 Hz, DSD32 and lower), or, above M = 256 (above DSD1024, which WavPack's rate field allows up to 2^31 − 1 Hz, `Reader.NativeRate`), "the DSD rate is above the highest the conversion takes".
- **The tables depend only on M:** every frequency of the specification is a fraction of the rate (the passband edge 0.4535 of the output rate), so the 44.1 and 48 kHz families share the tables of each M, and five sets cover M = 16 to 256.
- **Other output rates:** a rate in the range that is neither 176.4 nor 192 kHz (132.3 kHz from 4,233,600 Hz, 96 times 44.1 kHz) gets the same tables, a passband edge of 0.4535 of its rate (60 kHz there), and only the bands of decision 6 that fit under it; such a stream is not on the common grid of decision 2.

### Stages (decision 3)

- **First stage, on the 1-bit samples, decimating by 8:** one output per input byte, at R / 8. An FIR on samples of ±1 is a sum of ±c_i, so it is computed by table lookup, eight taps at a time: for each byte of the history, a table of 256 sums of its eight signed taps. libwavpack does exactly this (`decimate_dsd_init`, `decimate_dsd_run`, 5.6.0, BSD 3-clause; the technique also in Gesemann's dsd2pcm, described downstream as BSD-licensed, whose original license text this draft could not read).
  - **8m taps:** with an even, symmetric first stage, the sum of (−1)^i c_i is exactly 0, in integers too (the taps pair off), so 0x55 and 0xAA convert to exactly 0, and every later stage keeps 0 exact. The center falls between bits 4m − 1 and 4m, the middle of a byte, so the delay of the chain is a whole number of output samples and is removed exactly. An odd first stage of the same length gives a small constant for 0x55 (−4 at the 2^26 scale in the review's check) and a center that falls on a bit.
- **Halfband stages, each decimating by 2,** on the integer output of the stage before, down to the output rate. A halfband filter has every other tap 0 but the center, so it costs about half its length (Vaidyanathan 1993, chapter 4; Mintzer 1982). Odd and symmetric, so it is centered on a sample and adds no fraction to the delay.
- **Why this split:** a multistage decimator needs far fewer operations than one filter at the full rate, since the early stages may have wide transition bands (Crochiere and Rabiner 1975; 1983, chapter 5); the first stage on 1-bit samples costs one lookup per eight taps, so it can be long.
- **Specification of each stage,** with fp the passband edge (80 kHz at 176.4 kHz) and fo the output rate:
  - passband 0 to fp, ripple under 0.001 dB;
  - stopband from (its output rate) − fp: every band that folds into 0 to fp at that stage's output is attenuated by the stopband, and what folds between fp and fo / 2 is removed by the next stage or lies beyond fp at the end (the standard multistage argument, Crochiere and Rabiner 1975). So the output is free of aliasing from 0 to fp, and the band from fp to fo / 2 holds the last stage's transition and the aliases mirrored from fo / 2 to fo − fp (80 to 88.2 kHz holds what lay at 88.2 to 96.4 kHz): the measurements treat it as outside the passband (decision 7);
  - linear phase (symmetric taps) and the chain's delay removed, so that output sample n stands for the middle of byte n × M / 8, the grids and the sample locators keep the file's time, and the channels stay aligned.
- **Design method:** the Kaiser window (Kaiser 1974; Oppenheim and Schafer, chapter 7), whose length and shape follow in closed form from the attenuation and transition width, so a script reproduces it without an optimizer. Parks-McClellan (Parks and McClellan 1972) needs fewer taps for the same specification and can replace it in the implementation if the tap counts matter; either way the tables are format data of this project, not ported code.
- **The prototype** (numpy, Kaiser window, coefficients rounded to integers; not committed, reproducible from the method below): the taps of each stage, and the worst passband ripple and stopband on a grid of 40,001 to 60,001 points. The first table is the draft's, at fp = 0.45 fo with an odd first stage; the review reproduced its tap counts and absolute-tap sums. The last row is the revised design at fp = 80 kHz with an 8m first stage:

| Source | Stopband aimed at | First stage | Halfbands (taps, nonzero) | Ripple | Stopband reached |
| --- | --- | --- | --- | --- | --- |
| DSD64 | 140 dB | 135 taps (17 lookups) | 185, 93 at 352.8 kHz | 2.5 × 10^-6 dB | 137.6 dB (the review: 137.4) |
| DSD128 | 140 dB | 97 (13) | 35, 19; 185, 93 | not evaluated | not evaluated |
| DSD512 | 140 dB | 79 (10) | 23, 13; 25, 13; 35, 19; 185, 93 | 3.4 × 10^-6 dB | 133.5 dB (the review: 138.1, composite) |
| DSD64 | 120 dB | 115 (15) | 159, 81 | 2.1 × 10^-5 dB | 118.6 dB |
| DSD64, revised | 140 dB | 136 (17) | 199, 101 | not evaluated | first stage 138.8 dB at 2^29 (134.1 dB at 2^26); halfband 138.7 dB at 2^30 |

  - Each stage: length N = ceil((A − 7.95) / (14.36 Δf)) + 1, with A the attenuation in dB and Δf the transition width over the stage's input rate, made odd for a halfband and a multiple of 8 for the first stage; β = 0.1102 (A − 8.7); the cutoff in the middle of the transition (Oppenheim and Schafer, chapter 7). A halfband's cutoff falls at a quarter of its input rate, so every other tap is 0.
  - Kaiser's length formula falls 1 to 7 dB short of the aim; the implementation adds taps (8 at a time in the first stage) until every stage reaches it at its integer scale, and a test holds it (below). The precision of the taps is not a length question: at 2^26 the first stage stays near 134 dB whatever its length, hence its scale of 2^29.
- **libwavpack's filter (option 3c),** its 56 taps evaluated at 2,822,400 Hz (`unpack_dsd.c` lines 474-486; its comment says "< 0.5 dB down at 20 kHz, > 100 dB stopband attenuation (fs/12)"): −0.42 dB at 20 kHz, −2.68 dB at 50 kHz, −6.98 dB at 80 kHz, −39.2 dB at 176.4 kHz, and at most −100.5 dB from 235.2 kHz (R / 12) up. It is made for an output at R / 8 heard up to 20 kHz, not for measuring the ultrasonic band.

### Scale

- **Full scale is 100 % modulation:** a run of ones converts to +1.0 and a run of zeros to −1.0, exactly (every stage's taps sum exactly to its scale), so the sample peak in dBFS is the peak modulation.
- A filter with negative taps can overshoot ±1.0 (the halfband's absolute taps sum to 1.94); the output is `Float32` and never clipped, so the measurements count it as over full scale, as they count a lossy decoder's overs.
- Whether SACD's reference level lies below 100 % modulation is stated in the Scarlet Book, which is not public; nothing in the figures or articles depends on it, and the article leaves it out until a citable source says it.

## Determinism (decision 4)

- **Integers, exact:**
  - samples: full scale (100 % modulation) is 2^26 between stages, 2 bits more than `Float32` keeps;
  - first stage: integer taps at 2^29, which sum to exactly 2^29; a table entry is a sum of eight of them with signs, so a stage output is an exact `int` below 1.53 × 2^29 in magnitude; it is rounded once to 2^26 by adding 2^2 and shifting right 3 (nearest, halves up), rounding noise about 167 dB under full scale;
  - halfbands: integer taps at 2^30, which sum to exactly 2^30 (after rounding, the taps nearest the center take the difference, symmetrically; the prototype's rounded halfband summed to 2^30 + 4), products summed in `long`, then rounded back to 2^26 by adding 2^29 and shifting right 30;
  - the worst case: a stage's output is at most its input bound times the sum of its absolute taps, under 7 times full scale over the longest chain of the prototype (1.29 × 1.26 × 1.29 × 1.40 × 1.94 at DSD512), so samples stay below 2^29 and a halfband's sum below 2^29 × 1.94 × 2^30, under 2^61. The implementation computes the bound of its own tables in a test and drives the chain with the input that reaches it (the signs of the composite taps);
  - the result divided by 2^26 into `Float32` through `double` (`(float)(double)value`), one correctly rounded step on every platform: a value below 2^53 converts to `double` exactly.
- So the output does not depend on the platform, the JIT or NativeAOT, block sizes or vector width. The rules of [`CLAUDE.md`](../../CLAUDE.md) for measurement code still apply: no `ArrayPool<T>.Shared`, `Vector128` element-wise only, each kernel `[MethodImpl(MethodImplOptions.AggressiveOptimization)]`. There is no recursive state to flush.
- **Fixed positions:** each output's inputs are fixed by its position in the stream, never by where a block starts; the converter keeps each stage's history across blocks.
- **The taps** are integer tables in the source, written by a design script in `scripts/` from the parameters above; [development.md](../development.md) names the script as their source and the test below as their check, as it does for other tables. They are not recomputed at run time, so no `DetMath` is needed; the first stage's lookup tables are built from the integer taps by integer sums.
- **Held by:** `MeasurementDeterminismTests` pins hashes of the converter's raw output on the DSD fixtures and scans the host assembly as now.

## Work and memory

- **Charged to the measurements' budget,** counted apart from the decoders' ([spectral-analysis.md](spectral-analysis.md#the-work-budget)), per input byte of each converted channel, before the work: the first stage's lookups per byte at 2 units each, plus each halfband's nonzero taps divided by the bytes per output of that stage, plus a fixed part per block and channel as the measurer has.
  - With the revised prototype, at one unit a lookup, that is about 68 units a byte at DSD64 (17 + 101 / 2); with the draft's tables about 28 at DSD512 (10 + 13 / 2 + 13 / 4 + 19 / 8 + 93 / 16), a little more with the last halfband of 101 nonzero taps. **Estimates** from the tap counts; `MeasurementWorkTests` times the converter against the reference's time per unit, as for every measurement.
- **What a lookup costs:** the first stage's lookups are charged 2 units each, a halfband's nonzero taps 1. A lookup is a load from a 1 KiB table that the data picks, which costs about twice a halfband tap's multiply and add. Fitted to the converter's time per byte at the five DSD rates on linux-x64, a lookup took 0.89 ns, a halfband unit 0.49 ns and the rest of a byte (copies, the output) about nothing. At one unit a lookup, the chains of DSD512 and DSD1024 (11 lookups of about 30 units a byte) took 2.31 and 2.30 times the reference's time per unit on macOS 15 Intel in the nightly (run 47002801138), over the limit of 2; the weight of 2 brings that to about 1.7 at DSD512 and 1.6 at DSD1024 (**estimates**, scaled by the charge: 41.3 against 30.3 and 38.2 against 27.2 units a byte). Linux read 1.5 to 1.8 before. The fit does not show the lookups, rather than the taps, to be what is slow on macOS Intel; on linux-x64 a lookup costs about two taps, and the nightly's ratios per platform show whether the weight holds.
- **What a file costs (estimates, at 0.6 ns a unit, so they follow the charge, not the converter's speed, which the weight does not change; from the linux-x64 fit the conversion itself takes about 107 s for an hour of stereo DSD64):** an hour of stereo DSD64 is 2.54 × 10^9 bytes of channels, about 2.3 × 10^11 units, about 140 s; an hour of stereo DSD512, eight times the bytes at about 41 units, about 8.4 × 10^11 units, about 500 s, 3.7 times DSD64; DSD1024 about twice DSD512. The measurements at 176.4 kHz come on top and are the same for every DSD rate. Option 2b roughly halves the last stage and the measurements' samples. Verification alone (`--verify` without measuring) costs nothing more, under decision 1a.
- **The bound** is the measurements' as it stands: the larger of 2^35 units and the decoder's `WorkPerInputByte` times the coded bytes. A DSF or DSDIFF decoder declares a `WorkPerInputByte` that covers the conversion and the measurements of a byte (at least about 150 units; the default 2,048 does).
  - **Checked with the weights above:** the conversion charges at most 89.5 units a byte of a channel (DSD64) and the measurements at 176.4 kHz at most about 55 more at DSD64 (with the default measurement set, an output of each channel costs about 103 units in stereo and 110 in mono: the spectrum 28, the float levels 14, the loudness 8, the true peak at 2x 30, the pair 8, the replicated bands 15 to 30; one output for every two bytes), less at higher rates. The default allowance is 2,048 units a coded byte, so a stream is measured in full while it codes each byte of a channel in more than about 0.07 coded bytes (about 145 / 2,048); WavPack's DSD coding is far above that. The allowance holds for long files too (an hour of stereo DSD64 is about 2.3 × 10^11 units for the conversion, against an allowance of about 2.6 × 10^12 for its coded bytes at 2:1).
- **Memory per stream, bounded whatever its length:** for each converted channel the first stage's history (at most 17 bytes) and each halfband's delay line (at most 199 `long`s), under 4 KiB a channel, for at most the 32 channels the measurer measures; the lookup tables are static, one set per M (about 35 KiB at M = 16, under 200 KiB for the five). The measurer's own state at 176.4 kHz is that of a 16,384-point stream, reserved from the 64 MiB bound as now.
- **Cancellation:** the converter checks the token with the measurer's checks (every 64 Ki samples and every block) and never throws to the decoder.

## Damage, gaps and ends (decision 5)

- **Positions:** a span of bytes [a, b) maps to output samples by where each output's inputs lie. Output n stands for the middle of byte n × M / 8; its inputs reach about half the chain's support on each side (about 0.3 ms, 50 outputs at DSD64 with the prototype).
- **A gap** (a jump of `Position`, a lost unit): the outputs that stand for bytes inside the gap are lost samples, counted as the measurer counts a jump. The converter resets its histories at the first byte after it. The outputs after the gap whose inputs reach back into it are withheld as `AfterGap`, those before it whose inputs reach into it as `FilterEdge`.
- **A withheld unit** (`WithholdFromMeasurements`, "checksum failed"): the outputs that stand for its bytes, and those on either side whose inputs reach into it, are withheld as "checksum failed": the output that depends on a failed unit, as [damaged-units.md](damaged-units.md#what-is-withheld-and-the-gap-after-it) has it. Measuring resumes after them as after a jump.
  - For WavPack this is the set the decoder already withholds when any block of it fails (a block CRC, the block checksum, an extended CRC, a muted block of 0x55): the set's bytes and about 50 outputs on each side.
  - DSF stores no per-unit check; DSDIFF and DST are for their own designs to survey. A format with none is measured as it is decoded ([damaged-units.md](damaged-units.md#units-with-no-check)).
- **The stream's two ends:** the first and last outputs whose inputs reach before the first byte or past the last are withheld as `FilterEdge` (decision 5), about 50 at each end. `FilterEdge` is the sixth `WithholdReason` (text "filter edge", JSON `filterEdge`, a field in `WithheldCounts`), reported by the converter itself.
- **A cut last unit or a byte count that does not fill the last output:** the leftover bytes feed only filter-edge outputs.

## What the measurements must know

- **The record:** `StreamMeasurements` gains a `Conversion` (null for every other stream): the source format and bit rate, the output rate, the passband edge, the stopband attenuation reached and the filter's version ("dsd-pcm 1"), so a figure's basis is in the report and a later filter changes the version and the goldens together. The text line reads like "converted from DSD64 to 176.4 kHz, passband to 80 kHz".
- **Samples, lost and withheld** are counted at the output rate; the parser's figures keep counting bits.
- **The top of the search (decision 7):** for converted DSD it is the last row wholly under the passband edge (row 463 of 512: 79,933 Hz at 176.4 kHz, 87,000 Hz at 192 kHz) instead of row 506. One rule in the measurer, which each figure reads:

| Figure ([spectral-analysis.md](spectral-analysis.md)) | What it searches or clips today | For converted DSD |
| --- | --- | --- |
| Spectral cutoff (step search, frame counters) | candidates to row 505, bands clipped at row 506 | candidates to the row under the top, bands clipped at the top |
| Partial cutoff (step 7) | a frame's ceiling against every row up to 506 | against every row up to the top |
| Spectral bandwidth (step 7) | the floor band that ends at row 506 | the floor band that ends at the top; otherwise it would read the converter's transition as the floor |
| Spectral holes (step 7) | upper neighbors clipped at 506 | clipped at the top |
| Spectral slope (step 7b) | the top band that ends at row 506 | the top band that ends at the top; otherwise it would always report the converter's fall |
| Mid/side spectra (step 7) | the cutoff's finder and holes | as the cutoff and holes |
| Inter-channel coherence (step 8) | bands of W rows over the rows | bands wholly under the top |
| Replicated bands (step 9) | target and source bands over the rows | bands wholly under the top |
| Edge at a lower rate's Nyquist frequency (step 10) | rates leaving half a band under row 506, bands clipped there | under the top: at 176.4 kHz the candidates up to 48,000 Hz (the Nyquist frequency of 96 kHz) are tested, 88,200 Hz is not |

  - The spectrum, the spectrogram's 512 rows and the per-row JSON keep every row up to Nyquist; the descriptions say where the passband ends and that the rows above it hold the converter's transition and its mirrored aliases.
  - A test asserts, for each searched figure, that no row above the top is read on a converted stream.
- **Left out (decision 7):** bit-depth usage ("Low Bits Unused", `HasOnly16BitValues`, `HasOnly24BitValues`) and clipping runs, which would describe the converter's rounding and scale. The record says they do not apply to converted DSD.
- **Digital silence is measured:** with an 8m-tap first stage only a run of 0x55 or 0xAA converts to exact zeros (any other repeating byte converts to its own constant or tone), so a stretch of 10 ms or more of zeros describes the file. WavPack's muted blocks of 0x55 are withheld whole before they reach it ([wavpack.md](../formats/wavpack.md#decoding)).
- **Levels, loudness and true peak (decision 8):** measured as for any stream at the output rate (peak as peak modulation, RMS, DC; BS.1770-5 with coefficients derived for the rate, as now). True peak follows the existing rule: 2 times oversampling at 176.4 kHz, none at 192 kHz (the sample peak, from 192 kHz up).
- **Ultrasonic Band Power (decision 6a):** from the average spectrum the measurer already keeps, the power summed over the rows of 20 to 40 kHz and of 40 to 80 kHz (each row counted with the part of it inside the band), in dB on the spectrum's own scale ([spectral-analysis.md](spectral-analysis.md#db-scale-and-quantization)), per channel and combined, at 0.1 dB. A band is reported where the top of the search reaches its upper edge: every measured stream at 88.2 kHz or more gets the first band, every stream at 176.4 kHz or more both; a converted DSD stream at another output rate gets those that fit under its passband.
- **Articles:** `dsd-to-pcm` (what the conversion does, its passband and what lies beyond it, which figures stop at the passband edge and why, how much the shaped noise can add to the levels) and `ultrasonic-band-power`; the WavPack `wavpack-dsd` article links to the first.

## Checks

- **Closed-form signals, exact:** with integer arithmetic the expected output is computable in the test, digit for digit:
  - all ones and all zeros: exactly +1.0 and −1.0;
  - the alternating patterns 0x55 and 0xAA: exactly 0;
  - one bit flipped in an alternating stream: the composite impulse response, which pins the taps, the bit order and the delay removal (the peak at the output that stands for that bit's byte);
  - a periodic pattern of a few bytes: a periodic output computed independently with `BigInteger` sums.
- **The filters' specification,** from the integer tables: every stage's taps sum exactly to its scale; passband ripple and the stopband over every band that folds into the passband, evaluated in double in the test (test code, not under the determinism rules), against the stated figures; the overflow bound driven by its worst input.
- **A known modulator's input:** a fixture script with a sigma-delta modulator of the project's own code (a fifth-order structure as Schreier and Temes, chapter 4, describe it, its output committed so platforms cannot differ) over known signals: a 1 kHz sine at −6 dB of full modulation, two tones, a 20 kHz-band-limited noise, the same 40 dB quieter, and a stretch of 0x55. The converted output, against the input band-limited to the same passband, must match in level within 0.01 dB and in phase at zero lag, with the error power at least 100 dB below the signal in 20 Hz to 20 kHz (a threshold the implementation sets from the modulator's in-band noise). The existing WavPack DSD fixtures come from a first-order modulator over 300 and 600 Hz tones with a 3 Hz envelope (`wavpack_signal.py`, `dsf`), which already gives the expected frequencies and envelope.
- **libwavpack as a black box (BSD 3-clause, already pinned by `wavpack_tool.py`):** `wvunpack --raw-pcm` (5.6.0 `cli/wvunpack.c`, line 175; `OPEN_DSD_AS_PCM`, 24-bit PCM at R / 8) on the WavPack DSD fixtures, against the analyzer's first-stage kernel loaded in a test with libwavpack's 56 taps, its scaling and its history primed with 0x55: bit-exact after its first 6 outputs, which `extrapolate_pcm` replaces (`unpack_dsd.c` lines 628-666). This checks the lookup kernel, the bit order, the channel planes and the positions apart from the taps.
- **FFmpeg as a black box** (no source read): its DSD decoding of the same files, compared by the level of the tones and their frequencies within a tolerance, since its filter differs; what rate it outputs is observed in the cross-check, not assumed here.
- **Fixtures:** the 15 WavPack DSD files exist (`tests/fixtures/wavpack/*dsd*`), but the longest lasts 0.19 s, under one 400 ms gating block. New: a WavPack DSD64 and DSD128 file of about 2 s from the modulator above (written by `wavpack` from a DSF the script builds, as now), and a DSD64 file with one block's CRC changed, for the withheld set and its edges. DSF and DSDIFF fixtures wait for their parsers; their decoders then reuse every check through the same converter.
- **Goldens:** the `.measure.json` of the WavPack DSD fixtures change from "not measured" to figures; the conversion record and the withheld counts (about 100 filter-edge samples each) are in them. Ultrasonic Band Power changes the goldens of every measured stream at 88.2 kHz or more.
- **Review:** one independent review of the implementation pull request, as for every implementation.

### The loudness effect, measured (decision 8)

- **How:** a throwaway script (numpy, not committed): the bits of `external-dsd-64-md5.wv` regenerated with `wavpack_signal.dsf(2822400, 2, 65536)` (the MD5 of the regenerated DSF data equals the one the fixture stores), converted with the revised DSD64 prototype in double precision; the same compared with a copy cut at 20 kHz by an FFT brickwall; K-weighting from libebur128's analog parameters as [spectral-analysis.md](spectral-analysis.md#loudness-and-loudness-range) quotes them, gating per BS.1770-5; the peak at 4 times by FFT interpolation, not the Annex's filter.
- **Results** (full passband against the copy to 20 kHz):

| Signal | Power above 20 kHz | Loudness | RMS | Sample peak | Peak at 4 times |
| --- | --- | --- | --- | --- | --- |
| the fixture, 0.185 s | 0.17 % | −10.58 against −10.60 LUFS (ungated mean), +0.02 LU | +0.01 dB | −7.78 against −7.93 dBFS, +0.15 dB | +0.22 dB |
| the same modulator, 3 s | 0.48 % | −12.84 against −12.91 LUFS (integrated), +0.07 LU | +0.03 dB | +0.15 dB | +0.22 dB |
| the same, 40 dB quieter, 3 s | 77 % | −34.81 against −41.60 LUFS, **+6.79 LU** | +6.41 dB | −23.96 against −35.24 dBFS, +11.3 dB | +11.4 dB |

- **Reading:** a first-order modulator's noise has a fixed level, so it matters in proportion as the signal is quiet. Real encoders use higher-order modulators with other noise spectra, which no fixture has yet; the new modulator fixtures measure it.

## Rollout

- **One pull request:** `SampleFormat.Dsd`, `DecodeOptions.WriteDsd` and `WithholdReason.FilterEdge`, the WavPack decoder's DSD output, the converter, the measurer's top of the search and its left-out figures, Ultrasonic Band Power (for every format, or the PCM formats queued as a follow-up), the design script and its tables, the fixtures, tests, goldens, articles and docs: [wavpack.md](../formats/wavpack.md), [spectral-analysis.md](spectral-analysis.md) (the scope line on "a decoder's job" and "Channels, rates, widths and DSD"), [library.md](../library.md) (the new option and sample format), [development.md](../development.md).
- **[THIRD-PARTY-NOTICES.md](../../THIRD-PARTY-NOTICES.md):** the libwavpack row (BSD 3-clause, already listed) names the test's copy of the 56-term table, and the converter's lookup kernel where it follows `decimate_dsd_run` closely.
- **Later, in their own items:** the DSF and DSDIFF decoders write `Dsd` blocks (DSF's bytes reversed to the first sample in the most significant bit, its 4,096-byte blocks per channel into planes, its partial last byte and padding not written); a DST decoder (ISO/IEC 14496-3, subpart 10, "lossless coding of oversampled audio") writes them too; HXLC's DSD mode likewise.

## Not covered

- Playback and any PCM output to the user: the converted PCM reaches only the measurements.
- DSD over PCM (DoP), which carries DSD bits inside 24-bit PCM samples of a WAV or FLAC file: such a file is measured as the PCM it is. Recognizing it is a later item, from the DoP open standard, once a fixture shows it.
- Stated SACD levels and any statement about how loud DSD "should" be (no public source).
- A DSD rate that does not convert to a whole output rate, one below 2,048,000 Hz (DSD32 and lower), a total decimation above 256 (above DSD1024), and channels beyond the measurer's 32.
- The last partial byte of a stream whose bit count is not whole bytes.
- Any verdict on the source of the DSD (PCM made into DSD, a modulator named): the edge, the band power and the spectrum are figures.
- HXLC 1.4's player source is GPL and was not read; nothing here comes from it or from any GPL or LGPL code.

## Sources

- **Read for this draft:**
  - libwavpack 5.6.0 (SHA-256 8cbfa159…, BSD 3-clause): `src/unpack_dsd.c` lines 450-666 (the decimation filter, its taps at 474-486, the tables, reset and `extrapolate_pcm` at 628-666), `src/open_utils.c` lines 199-215 (`OPEN_DSD_AS_PCM`: 24-bit output), `include/wavpack.h` lines 244-247 and 324-326, `cli/wvunpack.c` lines 175 and 1584-1587.
  - The repository: [wavpack.md](../formats/wavpack.md), the WavPack decoder (`StreamDecoder.cs`, `DsdBlockDecoder.cs`, `AudioDigest.cs`, `DecodeFeed.cs`, `Reader.NativeRate`), `wavpack_signal.py` and `make_external_wavpack_fixtures.py`, [decoders.md](decoders.md) (the PCM path, work units, WavPack as built), [lossy-decoders.md](lossy-decoders.md) (output and determinism, withheld output), [spectral-analysis.md](spectral-analysis.md) (rates, widths and DSD; cutoff; levels; loudness; true peak; budget and memory; parallel decoding; steps 7 to 10 for the top of the search), [damaged-units.md](damaged-units.md), [architecture.md](../architecture.md), [library.md](../library.md) (semantic versioning).
  - The ISO catalogue entry for ISO/IEC 14496-3:2001/Amd 6:2005, "Lossless coding of oversampled audio" (subpart 10, DST), found by search; the standard's text was not read.
  - The independent review of the first draft (e61879547), which recomputed libwavpack's response, the prototype's tap counts and the integer precision.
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

- The tap counts, ripple and attenuation are from the uncommitted prototype, not from committed tables; the DSD512 composite stopband differs between the draft (133.5 dB) and the review (138.1 dB) and is settled by the implementation's test.
- The work per byte and the costs of an hour are estimates from tap counts at 0.6 ns a unit.
- The effect of the shaped noise on RMS, loudness and true peak is measured on a first-order modulator only; a higher-order modulator's is not.
- Whether the spectral cutoff search finds an edge at 22.05 kHz in DSD made from 44.1 kHz PCM, where the shaped noise rises right above it, is not tried; a fixture of the modulator over a 20 kHz-band-limited noise answers it.
- DSF's padding and its sample count in bits are read from the fixture script, not yet from Sony's specification.
- The original license of dsd2pcm; FFmpeg's output rate for DSD.

## As built

What the implementation does, and where it departs from or reads this design. Items marked **decision** were taken by the implementer and are open for the lead.

### What was built

- **The sample format and the option:** `SampleFormat.Dsd`, `PcmBlock.FromDsd`, the canonical layout of DSD (`CanonicalPcm`: interleaved bytes), `DecodeOptions.WriteDsd` (off by default: `GuardedSink` gives a front end's sink no `Dsd` block, and `Output` is not called for the stream), `WithholdReason.FilterEdge` (text "filter edge", JSON `filterEdge`, a sixth count of `WithheldCounts`; a decoder may not use it, as it may not use `ChecksumFailed` with `Withhold`).
- **The decoder:** WavPack's `StreamDecoder.Complete` declares `Dsd` (the rate is the stream's rate times its rate step, which is the bit rate over 8) and writes the set's planes. `DecodeSession` no longer says "the stream decodes to DSD"; a decoder that declares no output after decoding samples is `NotPossible`, "the decoder wrote no audio to measure".
- **The converter** (`Measurement/DsdConverter.cs`, `DsdPlan`, `DsdChain`): internal to the host, owned by the `StreamMeasurer` of a `Dsd` stream, which measures the converted `Float32` format. It runs in the measurer's `Write`, on the thread the measurer runs on (the host has no queue yet), in chunks of 4,096 bytes of a channel.
  - **Plan:** the rule of [Rates](#rates-decision-2) (`TryCreate`), with the refusals worded as designed; the table of each total decimation is built once (the first stage's lookup table is 256 sums for each byte of its window).
  - **Segments:** a segment is a run of consecutive bytes; the stages keep their history within it and start empty at its start. A jump of positions ends it (its last outputs are `FilterEdge`) and the next begins with `AfterGap`; a failed unit (`WithholdFromMeasurements`) ends it with `ChecksumFailed` on both sides and withholds the outputs of its own bytes as `ChecksumFailed`; the stream's start and end are `FilterEdge`. The outputs that stand for bytes in a gap are lost samples, as for PCM. Each output stands for the middle of byte n times the bytes an output takes, so the positions, the spans and the coded range are mapped with a ceiling division.
  - **Arithmetic:** as designed (integers, the first stage rounded once to 2^26 by `(x + 4) >> 3`, the halfbands in `long` rounded by `(x + 2^29) >> 30`, the result to `Float32` through `double`). `DsdConverterTests` compares it with a direct bit-by-bit computation of the same taps.
- **The tables** are written by `scripts/dsd_filters.py` and checked in CI (see [development.md](../development.md#dsd-to-pcm)). The specification is the one above with the passband edge at 200/441 of the output rate; every stage reaches 140 dB at its integer scale, and so does the composite:

| M | First stage (taps, lookups) | Halfband stages (taps) | Composite stopband | Worst ripple | Support each side |
| --- | --- | --- | --- | --- | --- |
| 16 | 152, 19 | 203 | 140.1 dB | under 2 x 10^-6 dB | 110 bytes, 55 outputs |
| 32 | 104, 13 | 39, 203 | 140.2 dB | under 2 x 10^-6 dB | 227 bytes, 57 outputs |
| 64 | 88, 11 | 27, 39, 203 | 140.6 dB | under 2 x 10^-6 dB | 460 bytes, 58 outputs |
| 128 | 88, 11 | 23, 27, 39, 203 | 140.1 dB | under 4 x 10^-6 dB | 926 bytes, 58 outputs |
| 256 | 88, 11 | 23, 23, 27, 39, 203 | 140.6 dB | under 4 x 10^-6 dB | 1,858 bytes, 58 outputs |

- **Work** is charged per chunk before it is done, to the measurements' budget: for each byte of each channel the first stage's lookups (2 units each) plus each halfband's nonzero taps over the bytes an output of that stage takes: 89.5 units at DSD64, 62.3 at DSD128, 47.6 at DSD256, 41.3 at DSD512 and 38.2 at DSD1024 (70.5 to 27.2 with a lookup at one unit; the design estimated 68 and 28 at one unit a lookup), rounded up per chunk and channel. `MeasurementWorkTests` times the converter against the reference.
- **Memory:** a channel keeps the first stage's window (at most 18 bytes of history) and, in each halfband, the samples its center still reads (at most 202 `int`s), besides the chunk buffers of 4,096 bytes; `EstimateBytes` reserves the state of every converted channel (about 100 KiB a channel at most, which is more than the design's 4 KiB a channel because of the chunk buffers; the history alone is under 4 KiB) and the converter allocates nothing while it runs.
- **The measurer:** `CutoffGeometry.SearchTop` and `SearchLast` (row 463 for converted DSD; 506 and 505 otherwise) replace the constants in every figure of the table of [What the measurements must know](#what-the-measurements-must-know); `StreamMeasurements.Conversion` is the record (source bit rate, output rate, decimation, passband edge, stopband, filter version); the text line is "converted from DSD64 to 176.4 kHz, passband to 80 kHz"; bit-depth usage and clipping runs are left out (`LevelFigures.HasBitDepthAndClipping` false); digital silence, levels, loudness and true peak are measured as for any stream at the output rate.
- **Ultrasonic Band Power** (corrected after the review) multiplies each row by its bins per row and divides by 1.5, so that 0 dB is the power of a full-scale sine and a signal reads alike at every sample rate; it is built for every format in this change ([spectral-analysis.md](spectral-analysis.md#as-built-ultrasonic-band-power-and-converted-dsd)); the goldens of every measured stream of 88.2 kHz or more changed with it.
- **Articles:** `dsd-to-pcm` and `ultrasonic-band-power`; `wavpack-dsd` links to the first.

### Departures and readings

- **The first stage keeps m odd** (decision): the design states 8m taps and that the center falls in the middle of a byte, which holds only for odd m, and says to add taps 8 at a time; the script adds 16 (two lookups) so that the delay stays a whole number of bytes. The first stage of DSD64 is 152 taps (19 lookups), where the prototype had 136 (17), whose stopband is 138.8 dB at 2^29.
- **The passband edge is 200/441 of the output rate** (decision), which is 80,000 Hz at 176.4 kHz and 87,075 Hz at 192 kHz: the design's "0.4535" is 79,997 Hz at 176.4 kHz, which would leave the 40 to 80 kHz band of Ultrasonic Band Power 3 Hz outside the passband.
- **The final halfband has 203 taps (103 nonzero)** where the prototype had 199 (101): every stage is made to reach 140 dB at its integer scale, with the length found by a search in steps of 0.25 dB of the Kaiser attenuation. The DSD512 composite is 140.1 dB, not the draft's 133.5 or the review's 138.1.
- **Where the converter runs:** the host has no queue between the decoder and the measurer, so the conversion runs in `StreamMeasurer.Write` on the thread that calls it, as the measurer does; the design's queue ("Parallel decoding and the GUI") is not built.
- **The test modulator** is an error-feedback structure with a Chebyshev type II noise transfer function (80 dB stopband, maximum gain 1.31: one with gain 1.54 and a 100 dB stopband went unstable at some phases of a sine at half of full modulation), not Schreier and Temes's feedback-form coefficients, whose design toolbox is not available here; the check is the same (level within 0.01 dB, phase at zero lag, error in 20 Hz to 20 kHz at least 90 dB under the signal, where the design asked 100 dB from a threshold to be set from the modulator's in-band noise: 90 dB is what its noise leaves).
- **The decoders' spans** (`Withhold`, `Trim`, `TrimInner`) are mapped from bytes to outputs by a ceiling division; no DSD decoder uses them yet and a test for them waits for one that does.
- **The CLI** passes no sink, so there is no CLI sink to turn `WriteDsd` on.
- **Cross-checks:** `crosscheck_wavpack_dsd_pcm.py` (in CI) holds `wvunpack --raw-pcm` and FFmpeg to a 1 kHz sine within 0.005 dB of its amplitude, the stretch of 0x55 under -120 dBFS and the rms in 0 to 20 kHz within 0.1 dB of the analyzer's (measured 0.001 dB, exact zeros and 0.02 dB). **Not done:** the bit-exact comparison with libwavpack's 56 taps against the first-stage kernel; the check of an edge at 22.05 kHz in DSD made from 44.1 kHz PCM (the new fixtures' last 0.5 s is 39 tones from 500 Hz to 19.5 kHz, not band-limited noise, and their 20 to 40 kHz band reads the modulator's shaped noise, not the signal); the THIRD-PARTY-NOTICES row is unchanged, since the first stage's lookup is the project's own code from the design, not a close follow of `decimate_dsd_run`.
