# Measurements of decoded audio: spectrum, cutoff, levels and loudness

Status: approved by the project lead on 2026-10-26 with every recommendation of [Decisions](#decisions) as listed; steps 1 to 5 of the [Rollout](#rollout) are built (see [As built: step 1](#as-built-step-1), [step 2](#as-built-step-2), [step 3](#as-built-step-3), [step 4](#as-built-step-4) and [step 5](#as-built-step-5)), the rest is not. It was revised after two independent reviews. Two throwaway prototypes outside the repository measured the costs and the numerical behavior (see [Performance and budget](#performance-and-budget) and [Determinism](#determinism)); the second was written for the review and replaced the first's cutoff method and its table; nothing of either is committed. The claims that no source read for this design confirms are marked **unverified**; figures worked out rather than measured are marked **estimate**. The public specifications were read for the revision (ITU-R BS.1770-5, EBU R 128, EBU Tech 3341 and 3342; see [Sources](#sources)).

- It designs the "host-side PCM analyses" that [decoders.md](decoders.md) leaves for later ([The PCM path](decoders.md#the-pcm-path), now [Measurements of the decoded audio](decoders.md#measurements-of-the-decoded-audio)): waveform, spectrogram and lowpass detection, and the level and loudness figures that the same pass can give.
- It keeps the decoder contract as approved and built: no parser, decoder or session changes for the measurements themselves. The PCM route of WAV, Wave64 and AIFF (step 3) adds a decoder, one record (`PcmCoding`) and one property of `DecodeSetup` to `Core.Abstractions`; the sink, the session and the router do not change.
- It fits the approved [parallel decoding](parallel-decoding.md) design (deferred, still approved and ready to build), which calls the sink on the analysis thread in stream order.
- One name for the concept from here on: **measurements**. A measurement is a figure the host computes from decoded PCM; [decoders.md](decoders.md#measurements-of-the-decoded-audio)'s "host-side PCM analyses" are these, and its section is renamed with the first pull request (decision 2). Its benchmark section "The measurements", which clashed with the name, is already renamed "The work-unit timings". The sample peak, RMS, DC offset, clipping, digital silence and bit-depth figures are one group, the **levels** (`--measure levels`), a name that does not collide with `NodeKind.Statistics` and `--hide statistics`. A figure the file states about itself (the BWF `bext` loudness values, ReplayGain, iTunNORM, USAC `loudnessInfo`) is **stated**; one this design computes is **measured**, and the two are never mixed under one name in a sentence (see [Descriptions, topics and articles](#descriptions-topics-and-articles)).

## Scope

- **In:**
  - the measurement framework on the PCM path: options, the host's fan-out from the sink, the result on `StreamInfo`, the writers, the budget, the exception boundary;
  - the measurements: the average spectrum and the spectral cutoff, the spectrogram and waveform grids, the levels (sample peak, RMS, DC offset, clipping runs, digital silence, bit-depth usage), loudness and loudness range (ITU-R BS.1770, EBU R 128), true peak;
  - a PCM route for WAV, Wave64 and AIFF, which had no decoder (built in step 3);
  - the CLI and GUI behavior, fixtures, cross-checks and the rollout.
- **Out, and why:**
  - decoders for lossy codings (MP3, AAC, Vorbis, Opus and the others): the plan kept them under "Later"; since 2026-11-08 they are milestones 0.3 to 0.5 of the [plan](../plan.md#milestones). This design only makes sure they plug in without a contract change (see [Lossy formats later](#lossy-formats-later));
  - the TTA, ALAC and WMA Lossless decoders, which decision 5 of [decoders.md](decoders.md) moved to "Later";
  - DSD (WavPack DSD now, DSF and DSDIFF later): the decoders write the DSD bytes (`SampleFormat.Dsd`) and the host's converter, on the measurer's side, makes PCM of them for the measurements ([dsd-to-pcm.md](dsd-to-pcm.md)); the converter is host code under the rules of the measurements;
  - playback, and any quality verdict (the plan's non-goals).

## The design in short

- The host's sink, which every decoder writes its PCM to (`DecodeContext.DeclareOutput`), forwards each block to a measurer of the stream as well as to the front end's sink. The measurer is host code; parsers and decoders do not change.
- Measuring is asked for in `DecodeOptions.Measure`, so one decode pass serves verification and measurement: measuring implies decoding, and decoding always compares the checksums over decoded audio. Measuring changes no verification and no `decode.*` finding.
- Off by default everywhere: the library measures only when asked; the CLI with `--measure`; the GUI in the detail window when the user decodes; the file list only when asked ("Decode Listed Files", "Decode Again").
- The result is a typed record on the stream, `StreamInfo.Measurements`, attached by the host after the format parser returns, as [decoders.md](decoders.md) fixes it, for every session of a measured analysis, including those that produce no PCM (they carry a status). It adds figures, never nodes, so the tree is the same with or without measuring.
- Reports stay byte-identical on every platform: double-precision arithmetic with no fused multiply-add, own trigonometric tables, logarithm and power function instead of the platform's math library, fixed summation order, element-wise vectors only, no `*Native` or `*Estimate` API, subnormals flushed. The first prototype measured bit-identical spectra under JIT and NativeAOT, x86-64-v2 and v3, and with every vector extension turned off.
- Measurements report figures with units and their basis, never a verdict: "spectral cutoff 17,054 Hz, a step of 60.4 dB, in 644 of 644 frames with signal", not "lossy source".
- A work budget of their own, counted like the decoders' and as large, bounds their time; their memory is bounded per stream whatever the stream's length, and per-channel figures are capped at 32 channels.
- First step: the framework with the average spectrum, the spectral cutoff and the grids, on the decoders that exist (see [Rollout](#rollout)).

## Goal and user value

### What a user learns

- **Spectrogram:** level over time and frequency. It shows a lowpass as a flat ceiling, band-limited sections, inserted segments of another source, noise, hum and tones, clipped passages as vertical streaks, and lossy coders' marks (holes, bands that switch on and off, replicated high bands).
- **Average spectrum and spectral cutoff:** where the energy of the whole stream ends, with how steep an edge and how consistently over time. This is the prime use case: a lossless file made from a lossy encode keeps the encoder's lowpass, which the second prototype shows as a step of 34 to 69 dB, from the start of the transition to the edge in 130 to 1,260 Hz, in every frame with signal (see [Lossless files from lossy encodes](#lossless-files-from-lossy-encodes)).
- **Waveform:** the envelope of each channel over time; clipping, silence, fades, gaps and level changes.
- **Levels:** sample peak, RMS, DC offset, runs of clipped samples, digital silence at the start, the end and in total, and bit-depth usage (low bits that are always zero, as in 16-bit audio padded to 24 bits; float samples that are all 16- or 24-bit values).
- **Loudness, loudness range and true peak:** the figures of ITU-R BS.1770 and EBU R 128 that mastering and delivery are judged by.

### Evidence, not verdicts

- The plan's non-goal "quality verdicts" and [CLAUDE.md](../../CLAUDE.md)'s rules on observations apply to every figure, message and article here.
- The analyzer reports what it measured and how: a cutoff's frequency, the size of the step, the width of the transition, and the share of frames that show it. It never says "transcoded", "fake", "upsampled" or "lossy source".
- The measured signature is not unique to lossy coding. The prototype's 16 kHz brickwall filter applied to the lossless source gives the same kind of figures as LAME at 128 kbps (a 67.5 dB step in 645 of 645 frames, against 60.4 dB in 644 of 644; see the table below). Mastering filters, sample rate conversion, old analog sources and deliberate band limits do the same. The `spectral-cutoff` article says so.
- The absence of a cutoff is no evidence either: LAME 3.100 at `-V 0` and oggenc at `-q 8` leave none in the prototype's input (largest step 2.4 dB, the source's own 2.3 dB), and a quiet lossy decode under strong dither can hide one (see [Spectral cutoff](#spectral-cutoff)).
- Articles may state encoder behavior only as observations backed by committed fixtures, with encoder versions and settings, scoped to "Encspect's test files", and saying that the analyzer does not name an encoder from them (see [Lossless files from lossy encodes](#lossless-files-from-lossy-encodes)).

### The analyses weighed

| Analysis | What it gives | Cost per sample of a channel (prototype) | How it is checked | Step |
| --- | --- | --- | --- | --- |
| Average spectrum, spectral cutoff | the prime use case | window, FFT and power 11.2 ns (4,096 points, hop 2,048, 128-bit vectors) and the frame counters 1.6 ns for each channel and for the combined spectrum, about 13.6 ns for stereo (second prototype, JIT; the first, NativeAOT, read 12.2 ns for the FFT) | lossy-derived fixtures against the encoders' stated lowpass; synthetic band-limited noise | 1 |
| Spectrogram and waveform grids | the GUI panels | grid sums on top of the FFT: under 1 ns (**estimate**) | synthetic sweeps and tones at known times | 1 |
| Sample peak, RMS, DC offset | basic levels | 2.0 ns for all the levels together (first prototype) | exact, from integer samples | 2 |
| Clipping runs | runs at the extreme codes | in the 2.0 ns | exact | 2 |
| Digital silence | leading, trailing and total zero samples | in the 2.0 ns | exact | 2 |
| Bit-depth usage | padded or reduced depth | in the 2.0 ns | exact | 2 |
| Loudness, loudness range | BS.1770 integrated loudness, EBU loudness range, maximum momentary and short-term | 4.6 ns (K-weighting and mean square; first prototype) | EBU test set, libebur128 as a black-box tool, FFmpeg's ebur128 | 5 |
| True peak | BS.1770 Annex 2 | 23.1 ns (12.5 ns in the x86-64-v3 build; first prototype) | synthetic overs, libebur128 and FFmpeg's ebur128 with their tolerances | 5 |
| Dynamic range | EBU loudness range covers it | none beyond loudness | as loudness | 5 |
| Upsampling | the edge of the content below Nyquist | none beyond the spectrum | needs a bandwidth figure the step finder does not give (see [Spectral cutoff](#spectral-cutoff)) | later |
| Mid/side spectra, holes, replicated bands | lossy coders' finer marks | mid/side from the complex bins, no further FFT (**estimate**: about 1 ns) | needs fixtures that show each mark | 7 (mid/side, holes), 9 (replicated bands) |

- **Why the spectrum first:** it is the prime use case, it needs the FFT, the grids and the determinism rules that everything else reuses, and it is where the risks are (cost, determinism, wording).
- **Why the levels second and small:** they are exact on integer samples, so their fixtures are exact too, and they cost almost nothing; they could also join step 1 (decision 1).
- **Why loudness and true peak later:** they need the BS.1770 filters at every sample rate, the gating, and their own cross-check set; true peak is the most expensive measurement.
- **Dynamic range:** EBU Tech 3342's loudness range is the standardized figure. The "DR" value of the Pleasurize Music Foundation's meter has no open specification this design found (**unverified**), so it is not offered.

## Which formats

### Decoded lossless formats

- **FLAC** (native and in Ogg), **WavPack** (PCM and floats, lossless and hybrid), **Monkey's Audio** (integers and floats), **TrueHD and MLP**: every stream whose decoder calls `DeclareOutput` is measured.
- **WavPack hybrid without its correction file:** the decoded audio is the lossy stream, as for verification (`DecodeSetup.IsLossy`). The measurements are of that lossy audio; the text and the GUI say "(lossy stream)" after the measured duration, as the verification line does.
- **TrueHD:** the decoder outputs the highest presentation it decodes (substreams 0 to 2); a Dolby Atmos substream is not decoded. Positions are untrimmed ([decoders.md](decoders.md#the-pcm-path), "The PCM path"); the decoder writes no sample that an end of stream marker drops, so there is nothing to trim. Where a stream's own syntax states a trimmed range (Opus, Vorbis, Speex, Musepack, WMA), the measurer measures that range and counts the rest as trimmed samples ([lossy-decoders.md](lossy-decoders.md), decision 8).

### WAV, Wave64 and AIFF: a PCM decoder

The samples are the data, so these formats need no reconstruction, only a route from the parser's data chunk to the sink.

- **(a) A "pcm" decoder, recommended.** `Encspect.Formats.Wav.Decoding` gets a decoder with the codec ID `pcm`, registered in `DefaultParsers.Decoders` next to the others. The WAV, Wave64 and AIFF parsers start a session with it (`StartDecoding("pcm", setup)`) and, only while the session `IsDecoding`, read the data chunk in slices of whole sample frames (64 KiB, **estimate** to tune) and hand each as a `CodedFrame`. The decoder declares no checksum.
  - The AIFF parser names the codec by ID only, so it does not reference the WAV project; parsers never reference each other, and the host routes by ID.
  - Later containers of PCM (MP4 `lpcm`, `sowt`, `twos`; Matroska `A_PCM/*`; CAF) use the same ID.
  - The unpacking code lives in the WAV project's `Decoding` namespace; if a second format project ever needs it as code, it moves to `Core.Abstractions` next to `CanonicalPcm`.
  - **Work:** `DecodeWork.ForSample` per sample of each channel, as every decoder charges; nothing per tap.
- **The descriptor.** `DecodeSetup.Format` is a WAVEFORMATEX, which cannot say big-endian, and AIFF's Common Chunk is not a WAVEFORMATEX and cannot be read with the WAV project's code. So the parser states the layout in a neutral record in `Core.Abstractions`, carried by one new property, `DecodeSetup.Pcm` (`Configuration` stays null and `Format` unused by this decoder):

```csharp
public enum PcmEncoding { SignedInteger, UnsignedInteger, Float, ALaw, MuLaw }

public sealed record PcmCoding
{
    public required PcmEncoding Encoding { get; init; }

    public required bool IsBigEndian { get; init; }

    // Bits one sample takes in the data, a whole number of bytes: 8, 16, 24 or 32 for integers, 32 or 64 for floats, 8 for
    // A-law and mu-law.
    public required int ContainerBits { get; init; }
}
```

- **What the decoder outputs:** integers of 8 to 32 bits as `Integer` blocks of `ContainerBits` (unsigned 8-bit minus 128), 32-bit floats as `Float32`, 64-bit floats as `Float64`, A-law and mu-law expanded to 16-bit `Integer` (the G.711 tables are format data; the scaling to 16 bits is checked against FFmpeg's decoded MD5, **unverified** until step 3, which checked all 256 codes: see [As built: step 3](#as-built-step-3)). `DecodeSetup.BitsPerSample` is the output width, so the per-sample charge follows it.
- **The cases the parsers map:**
  - WAV: little-endian, or big-endian for RIFX; 8-bit is unsigned, wider integers signed; IEEE float of 32 and 64 bits; A-law and mu-law.
  - AIFF: big-endian signed integers; AIFF-C `NONE` and `twos` the same; `sowt` little-endian signed; `in24` and `in32` big-endian 24 and 32 bits; `raw ` unsigned 8-bit; `fl32` and `fl64` big-endian floats; `alaw` and `ulaw` (the type table is `AifcTypes.cs`, with its sources).
  - Valid bits smaller than the container (`wValidBitsPerSample` of 20 in 24 bits; AIFF's sample size of 12 in 16 bits): the decoder outputs the container's value as stored and ignores the valid-bit count, which the parsers keep as a figure of the file. If the file pads at the low end, the bit-depth usage shows the unused low bits. Whether the specifications place the valid bits at the top of the container is **unverified** here (the WAV parser's descriptions do not say, and the AIFF text was not read for this design); fixtures of a 20-in-24 WAV and a 12-bit AIFF, decoded by FFmpeg, settle what a decoder must do (they did, in step 3: the container's value, see [As built: step 3](#as-built-step-3)).
  - Integers of 33 bits or more other than 64 (a WAV container of 40, 48 or 56 bits): `PcmBlock` holds 32-bit integers, so the decoder refuses the setup, `decode.not-possible` (info) and status `NotPossible`; the measurements' record says so too. Integers of 64 bits are output as their top 32 bits (the sample shifted right by 32), so that a 64-bit WAV file decodes at the width the output holds (the WAVE decoder test pack's `01_valid-pcm64_2ch`). 64-bit floats stay.
- **Data that is not PCM stays out.** The parser starts the session only where it reports a PCM stream whose coding `PcmCoding` can describe. `DataChunks.AddStream` also runs for IMA ADPCM, Microsoft ADPCM, GSM 6.10 and unknown codings: the three codings have the decoders `adpcm` and `gsm610` ([lossy-decoders.md](lossy-decoders.md#as-built-adpcm-and-gsm-610)) and measurements as the lossy codings have; the unknown ones start no session and get no `Verification`, so the GUI caption for them is the neutral one of [GUI](#gui). A-law or mu-law declared with other than 8 bits (the fixture `built-alaw-16-bits.wav`, finding `wav.companded-bits`) is not describable either: the parser starts no session, and the stream is reported as it is today. The parser also starts none for a data chunk handed to a codec parser (by format tag or sub-format GUID), for DTS in 16-bit stereo samples, and for IEC 61937 bursts, recognized or not, so none of these starts a `pcm` session, so their bytes are never measured as PCM; their codec parsers' streams have their own decoders, where there is one.
- **Slices have no node of their own.** A slice is not a unit of the parser's tree. `CodedFrame.NodeName` is the data chunk's node name and `Bytes` the slice, and the decoder raises no finding about a slice (every bit pattern is a sample); `CodedFrame.Node` carries the data chunk's node, so a host finding about a slice would point to it. The session's findings (`decode.limit`, `decode.stopped`) point to the stream.
- **What changes in reports** (decision 15 gives the alternatives):
  - the WAV, Wave64 and AIFF parsers start the `pcm` session in every analysis, as TTA's parser starts one to finish it with its tallies, and finish it with an empty list of checksums. The stream then carries a `Verification` in the model, with `Decoding` `NotRequested` or `Decoded`, and no checksums, so `IsVerified` stays null and the CSV's `IsVerified` stays empty;
  - **the JSON writer leaves out a verification that declares no checksum**, as the text writer does, so the documented contract holds (`ReportJsonWriter.cs` lines 14 and 15, [cli.md](../cli.md): `verification` is written for a stream of a coding that stores checksums) and the `.report.json` goldens of WAV, Wave64 and AIFF do not change. The model keeps the object for the GUI;
  - **`--verify` alone does not decode PCM.** A decoder that declares no checksum is opened only when `Measure` or `Output` is set (a flag on the decoder, or on the session's setup, read by the router); otherwise the session stays `NotRequested` and the data chunk is not read, so `--verify` costs a WAV folder nothing and the JSON never claims `decoding: decoded` with nothing compared. The GUI's Decode Audio sets `Measure`, so it decodes;
  - the text output and `DetailViewModel.VerificationText` (which lists every non-null verification today) leave the "Verified:" line out where a verification declares no checksum, so a WAV file's text does not change;
  - `--verify` raises no `decode.no-decoder` for these formats, and did not before: their parsers never started a session ([decoders.md](decoders.md#as-built-in-step-3-wav-and-aiff), "As built in step 3: WAV and AIFF", and [cli.md](../cli.md) were corrected for this). Only the router raises it, for a session whose codec ID has no decoder (TTA until its decoder came);
  - without decoding nothing is read: the parser still reads no samples, which `MemoryTests.TheSamplesOfAWaveFileCostNothing` keeps holding. The `.decode.json` goldens of these fixtures change only where `Measure` or `Output` is set; the `.report.json` ones do not change.
- **Tests:** `pcm` joins `DecoderWorkTests` (a case of integers and one of floats, with its time per unit) and the decoder-list assertion of `DecodeRouteTests` (`["flac", "wavpack", "monkeys-audio", "truehd", "mlp", "pcm"]`); a cross-check compares the MD5 of the decoded samples with FFmpeg's for the WAV, AIFF and Wave64 fixtures (`ffmpeg -i f -c:a pcm_<format> -f md5 -`, the format being the canonical layout of the decoder's output), including the 12-bit, 20-in-24, `sowt`, `in24`, `raw `, A-law and mu-law cases.
- **(b) The host reads the samples itself.** The host would need to know where a WAV file's samples are and how they are laid out, which is the parser's knowledge; it breaks the layering the plan keeps.
- **(c) No measurement for PCM files.** WAV and AIFF are where many lossless-from-lossy files live, so this loses much of the use case.
- **Decision 4.**

### TTA

- TTA is measured since its decoder was built ([decoders.md](decoders.md#as-built-the-tta-decoder)): clean-room as [decoders.md](decoders.md)'s decision 10 requires, because libtta-c and FFmpeg's `tta.c` are LGPL. One agent read libtta-c and wrote the format description without code ([`tta-format.md`](tta-format.md), as [`truehd-format.md`](truehd-format.md) was); another agent who had not read it implemented from that description, with libtta-c's `tta -d` and FFmpeg as black-box cross-checks of the decoded PCM, bit for bit.
- TTA stores only CRC-32s over coded data, so the decoder adds no verification; its correctness rests on the fixtures' decoded MD5 from libtta-c and FFmpeg.
- **Recommendation:** leave TTA out of this design's steps; its decoder is a change of its own (under "Later" then, in 0.2 since 2026-11-08), and its streams are measured once it lands, with no further work here (decision 12).

### Channels, rates, widths and DSD

- **Multichannel:** every channel is measured on its own (spectrum, levels, peaks). The combined spectrum, the spectrogram and the stream's cutoff use the mean power of the channels other than the LFE (`Speaker.LowFrequency` and `Speaker.LowFrequency2`), which are band-limited by design; a stream without a layout (`ChannelLayout` null) uses all channels and says so in its description.
- **At most 32 channels are measured.** A WAV header may declare 65,535 channels; measured in full that is about 2 GiB of overlap buffers, 1 GiB of average spectra and about 200 MB of per-channel JSON (**estimate**, from the sizes). The measurer takes the first 32 channels of a block (the combined figures cover those), the record says how many channels the stream has and how many were measured (`Channels`, `ChannelsMeasured`), and `measure.channels-limited` (info) says so. Each stream's state is sized from its format, before anything is allocated, against the analysis's memory bound (see [Memory](#memory)).
- **Sample rates:** the FFT size follows the rate so that a frame lasts 85 to 170 ms: the smallest power of two that is at least 0.085 s of samples, at least 1,024 and at most 32,768 points. At the common rates that is 85 or 93 ms with bins of about 10.8 to 11.7 Hz: 2,048 points at 22.05 and 24 kHz, 4,096 at 44.1 and 48 kHz, 8,192 at 88.2 and 96 kHz, 16,384 at 176.4 and 192 kHz, 32,768 at 352.8 and 384 kHz and at every higher rate, where frames get shorter (65,536 points at 768 kHz would break the memory and weight tables, and a header may state 4 GHz). Others get longer frames: 128 ms at 8, 16 and 32 kHz (1,024, 2,048 and 4,096 points), 93 ms at 11.025 kHz (1,024). The spectrum costs a little more per sample as the size grows (measured, see [Measured](#measured); decision 10).
- **Rates the measurements do not take:** a rate of 0 Hz (a header that states none) gives status `NotPossible` for the whole record. Below 8,000 Hz the spectrum and the grids, the levels and the true peak are measured, the spectral cutoff is not searched and loudness is `NotPossible` ("needs a sample rate of 8,000 Hz or more", see [Loudness and loudness range](#loudness-and-loudness-range)). Fixtures at 2 kHz, 8 kHz and 0 Hz hold these edges.
- **192 kHz and the grid:** the spectrogram's 512 rows cover 0 Hz to Nyquist, 187.5 Hz a row at 192 kHz. The GUI can show the range up to 24 kHz from the same rows; finer rows above need a later option.
- **Widths:** integers of 1 to 32 bits are scaled by 2^-(bits - 1) to full scale ±1; floats are taken as they are. The levels on integer samples (peaks, DC, clipping, silence, bit usage) are computed on the integers, exactly.
- **Floats:** samples above full scale are counted ("Samples Over Full Scale"), not clipped. Non-finite samples (NaN, infinities) are counted, measured as 0, and raise `measure.non-finite-samples` (decision 6). **Large finite floats** are clamped to ±1,024 times full scale (+60.2 dB) before anything else, because 1e300 would overflow to infinity and then NaN in the butterflies and filters; a clamped sample counts as over full scale, and the record says some were clamped (`HasClampedSamples`), so a peak that reads +60.2 dBFS is the clamp, not the file.
- **Gaps:** a decoder that lost frames makes the next block's `Position` jump (the parser then sets `CodedFrame.FollowsGap`). The measurer measures the samples it gets and handles the jump so that nothing spans it:
  - no FFT frame, K-weighting state, gating block or true-peak history crosses a gap: the overlap is dropped and the filter states are reset at the first sample after it, and gating blocks that would span it are not formed;
  - the grids follow the stream's positions, not the count of measured samples: the columns a gap covers hold no data (a cell of 0 is "no data", see [dB scale and quantization](#db-scale-and-quantization)), and a gap of any size is a few arithmetic steps, not a loop over its hops (a crafted position of 2^40 costs the same as a small one);
  - runs do not span it: a clipping run ends at the gap, the trailing digital silence starts again after it, and the samples inside it are neither silent nor clipped but unknown; `Samples` counts the samples measured and `LostSamples` the positions skipped (`Gaps` their number). The positions of a lost first or last unit are among them (below);
  - **A lost first or last unit** lies outside the blocks, so the host gives the measurer the span of the units the parser handed to the decoding, lost ones included (`CodedFrame.FirstSample` and `Samples`, the least start and the greatest end; units of 0 samples add nothing), and the measurer counts the positions between that start and the first block, and between the last block and that end, in `LostSamples`, each as one gap, and apart in `LeadingLostSamples` and `TrailingLostSamples` (written to the JSON above 0). `FirstPosition` stays the first block's, which the grids start from. It is done only for a stream whose decoding reached its end (status `Complete` or `Incomplete`): a stream that was stopped has unmeasured samples, which are not lost ones. Without the span `SampleLocator` would put every frame's mark early by the lost tail;
  - a block whose `Position` is below the next expected one (overlapping or backward) is not a bug: the positions come from the file (FLAC frame numbers in `State.cs`, WavPack's `BlockIndex` in `DecodeFeed.cs`), so a spliced or crafted file has them, and `measure.failed` (an error that fails the fuzzer) would be wrong. The measurer ends with status `Stopped` and the info `measure.positions-jump` ("the stream's positions went back at sample N"); the figures cover what came before. `measure.failed` stays for real exceptions.
- **A gap without a jump:** where the container left audio out and no samples are counted as lost (an MP4 track's samples of another sample description), the positions run on. A decoder that does not withhold anything after such a `FollowsGap` (PCM, FLAC, ALAC) calls `DecodeContext.BreakMeasurements(position)` before it writes the block: the measurer counts one gap, with no lost or withheld samples, and restarts as after a jump.
- **Format changes:** `PcmBlock` carries its own channel count and sample format, and the contract says only that `DeclareOutput` is called once, so nothing in the types stops a decoder from writing a block that differs from the declared output. The review suspected TrueHD, whose `Write` takes `m = LastMatrixChannel + 1` from the state at every access unit (`Decoding/StreamDecoder.cs`, line 472, after the declaration at line 483). It is guarded today: lines 156 to 158 compare that same substream's channel count with the count the stream was opened with and throw `InvalidDataException` (reported as `decode.frame-invalid`, the unit not decoded, so the next block's position jumps and the gap rules apply) before `Write` runs. So no decoder of today changes format; the measurer checks anyway, as a guard for the contract and for the decoders to come: it compares every block's channel count and sample format with the declared output, and on a difference ends with status `FormatChanged` and the info `measure.format-changed`, the figures covering what came before. Verification and the front end's sink are not affected.
- **DSD:** WavPack's DSD decoder declares an output of `SampleFormat.Dsd` (one element a byte of eight samples; the rate is the bit rate over 8). The measurer converts it to `Float32` at 176.4 kHz (192 kHz for the 48 kHz family) and measures that, with the figures of the sections that follow read as [dsd-to-pcm.md](dsd-to-pcm.md#as-built) says: the searched figures stop at the passband's edge (row 463), bit-depth usage and clipping runs are left out, and the record carries the conversion. A DSD rate that does not convert is "not measured" with the reason (status `NotPossible`), without a finding.

### Lossy formats later

Nothing here blocks lossy decoders:

- they write `Float32` blocks through the same sink, and every measurement reads floats;
- their priming and padding samples are measured as decoded, since positions are untrimmed; a later change can let the host skip what the stream reports (`edit-lists-and-priming`, the LAME tag's delay and padding);
- for a lossy stream the spectral cutoff can sit next to the coded bandwidth the parsers already report ([coding-graphs.md](coding-graphs.md#coded-bandwidth), "Coded bandwidth") and the LAME tag's lowpass, three figures the articles keep apart;
- decoders whose reconstruction is floating point must be deterministic themselves for the goldens; that is their design's concern.
- Candidate sources, by license, for that later work: minimp3 (CC0, already in `third_party` as a test tool), libvorbis and libopus (BSD-3-Clause, **unverified** here), libmpcdec (BSD, whose notice the Musepack parser already carries). faad2 is GPL and excluded.

## Where it runs

### On the decoder hook

- `DecodeRun.OpenSink` creates, for each stream whose session declares output, the front end's target (as now) and, where `DecodeOptions.Measure` is set, a `StreamMeasurer` (internal to `Encspect.Host`). `GuardedSink.Write` passes each block to both; `EndByHost` ends both.
- **The decoder contract stays:** the sink never throws to the decoder. The measurer catches its own exceptions (see [Cancellation and the exception boundary](#cancellation-and-the-exception-boundary)); it does not throw on cancellation either: it stops working, remembers that it did, and leaves the throw to the decoder's next check of its token, which is linked to the analysis's.
- **No parser changes** beyond the PCM route of WAV, Wave64 and AIFF, which is a parser handing frames to a decoder as every decoded format does.
- **Attaching the result:** the measurer is created at `OpenSink`, which only a session that declares output reaches, so the record cannot hang on the sink. The host attaches one `StreamMeasurements` to **every session of a measured analysis**, when the session closes, as [decoders.md](decoders.md) fixes it and as it sets `NodePaths`: the stream whose first node is the session's `DecodeSetup.Stream` gets it (a routed codec's stream, FLAC in Ogg, is matched the same way). Its content comes from what the session did:
  - a measurer that ran: its figures and status (`Complete`, `Stopped`, `FormatChanged`, `Failed`);
  - a session with `DecodeStatus.NoDecoder` (a codec ID no decoder has; TTA until its decoder came, and no coding today), `NotPossible` (a refused configuration), or one whose decoder never declared output (WavPack's DSD, which `DecodeSetup.IsDsd` states, so also when decoding stopped before its first block): status `NotPossible` with the reason as text ("no decoder for <codec>", "the stream decodes to DSD"), no finding of its own;
  - a session that decoded nothing because the stream stopped or the budget ran out before the first block, status `Stopped`, no figures; a session whose frames were all lost or refused: `NotPossible`, "every frame's data were lost", with the lost samples. (A stream whose setup states 0 samples and which was handed no frame, with no stop to explain it, is `NotPossible`, "the stream holds no samples"; step 3.)
  - A stream without any session (MPEG audio, AAC and the other formats whose parsers start none) gets no record at all, as it has no `Verification`. The front ends read that absence as "no decoder" (see [GUI](#gui)).
- **Order:** the measurer gets the block before the front end's sink. Both see the same span, valid only during the call; the measurer copies what it keeps (the window's overlap).

### One decode pass with verification

- Measuring implies decoding with the same `DecodeOptions` (stop, budget, sink). The checksums over decoded audio are compared as with `--verify`, at a cost that is small next to the measurements (FLAC's MD5 is about 28% of its decoding step, [decoders.md](decoders.md#as-built-the-second-speed-pass) "As built: the second speed pass").
- So `--measure` implies `--verify`, and a measured stream always has its verdict. A decoder option to skip the checksums would change the decoder contract for a small gain; it is not proposed (decision 3).
- A stream measured to its end with a frame that was not decoded (`decode.frame-invalid`) is `Incomplete`, not `Stopped`: a decoder may have written blocks of that frame before it failed, so the figures cover what the decoder delivered. The reason gives the count, and both sample figures where they differ ("1 frame was not decoded, and the decoder delivered 114,688 samples against the 73,728 it counted as decoded"); the text line and the GUI caption carry it. A stop or a budget makes it `Stopped` whatever else.
- `decode.limit` and `decode.stopped` end the measurements with the decoding: the measurements then cover the samples decoded, status `Stopped`, and the text says how much was measured.
- **Nothing the decoder or the verification does depends on measuring.** The checksums compared, `IsVerified` and every `decode.*` finding are equal with and without `--measure`, also when `measure.limit` stops the measurements first, because the measurer's budget is counted apart from the decoders' (decision 5) and the measurer never throws. A test holds it for every decoded fixture (see [Tests](#tests)).

### Options in the host API

```csharp
public sealed class DecodeOptions
{
    // ... Stop, Output, MaxWork as now.

    // Null (the default): nothing is measured. Set: every decoded stream is measured as it is decoded, and the figures go
    // to StreamInfo.Measurements. Measuring needs decoding, so a caller sets AnalysisOptions.Decoding to measure.
    public MeasureOptions? Measure { get; init; }
}

public sealed class MeasureOptions
{
    // Which measurements run; null (the default) means every one the library has when the code runs. (An `All` member of the
    // flags enum would be a constant compiled into the caller, and a caller built against an older library would keep
    // asking for the kinds that library had.)
    public MeasurementKinds? Include { get; init; }

    // The measurements' work budget in work units, counted apart from the decoders' (see "The work budget"); null for
    // the default. Tests and the fuzzer lower it. An option of the call, not a setting.
    public long? MaxWork { get; init; } // negative: ArgumentOutOfRangeException from Analyze, as for the decoders' budget
}

[Flags]
public enum MeasurementKinds
{
    None = 0,
    Spectrum = 1,           // average spectrum, spectral cutoff, spectrogram and waveform grids
    Levels = 2,             // peak, RMS, DC offset, clipping runs, digital silence, bit-depth usage
    Loudness = 4,           // BS.1770 integrated loudness, loudness range, maximum momentary and short-term loudness
    TruePeak = 8,
}

// The kinds the library has, as a property so that it is read when it runs (never a const or a field initializer in a caller).
public static class MeasurementSets
{
    public static MeasurementKinds All => MeasurementKinds.Spectrum | MeasurementKinds.Levels | MeasurementKinds.Loudness | MeasurementKinds.TruePeak;
}
```

- The enum is `MeasurementKinds` because `StreamInfo.Measurements` already names the record, and a type of the same name next to a property of that name would read as one thing in two places. `--measure`'s names (`spectrum`, `levels`, `loudness`, `true-peak`) map one to one onto its members.
- The flags grow with the rollout; `MeasurementSets.All` is what the library has at the time.
- The grids are always computed with the spectrum (they cost little beyond the FFT) and kept in the report; the JSON writer writes them only when asked (below).
- No setting, cache or console output below the front ends: all of this is an option of the call ("A library others could use").

### CLI

- `--measure`: decode, verify and measure every stream with a decoder; `--measure spectrum,levels` picks measurements by name (`spectrum`, `levels`, `loudness`, `true-peak`).
- `--measure-grids`: also write the spectrogram and waveform grids into JSON (implies `--measure`). Text and CSV never hold them.
- `--hide measurements` hides the measurement lines of the text tree, as `--hide statistics` does, and the `measurements` object of the JSON, as `--hide` leaves sections out of the JSON too (decision 17).
- **Text:** lines under the stream's first node, after the "Verified:" line. The figure names are those the BWF `bext` chunk already uses for the loudness values it *states* (`Chunks.cs`: "Integrated Loudness", "Loudness Range", "Maximum True Peak Level", "Maximum Momentary Loudness", "Maximum Short-Term Loudness"); the measured ones sit under "Measured:", the stated ones under the `bext` chunk, and both read the same way:

```
      Coding: lossless coding
        Spectral Cutoff: 17,054 Hz (a step of 60.4 dB, transition from 16,559 Hz, in 644 of 644 frames with signal), measured from the decoded audio
      Verified: yes (the decoded audio matches the stored checksums; frame header CRC-8 3230 of 3230, frame CRC-16 3230 of 3230, STREAMINFO MD5 1 of 1)
      Measured: 300.0 s of 2 channels
        Sample Peak: -0.3 dBFS (front left -0.3, front right -0.5)
        Integrated Loudness: -9.8 LUFS
        Loudness Range: 5.2 LU
        Maximum True Peak Level: +0.4 dBTP (front left +0.4, front right -0.1)
```

  - No cutoff: `Spectral Cutoff: none found (largest step 2.3 dB, at 2,003 Hz)`.
  - A silent channel reads `-inf dBFS`; text shows tenths with a sign for the peaks, and a value of -0.0 is written 0.0.
  - With `--explain`, each line's description and topic, as for nodes.
- **JSON:** `measurements` in the stream, after `verification` (see [JSON](#json)). A field is added and none changes meaning, so `schemaVersion` stays 1.
- **CSV:** five columns at the end, named with their units as the existing ones are (`Duration (s)`, `Sample Rate (Hz)`): `Spectral Cutoff (Hz)`, `Sample Peak (dBFS)`, `Maximum True Peak Level (dBTP)`, `Integrated Loudness (LUFS)`, `Loudness Range (LU)`, from the first audio stream (peaks the highest over its channels), empty without `--measure`, so a folder export never mixes measured and unmeasured rows. `IsVerified` is filled with `--measure` too.
  - **Negative numbers.** `ReportCsvWriter.Field` puts an apostrophe before a value that starts with `=`, `+`, `-`, `@` or a control character, so every negative loudness or peak would be written as `'-0.3`. The formula guard is for text that comes from files. The writer's numeric fields (the ones it formats from numbers: counts, `Fixed`, these five) skip the guard; a test writes a measured file with negative values and reads them back as numbers. A numeric field cannot start a formula: its first character is a digit or a minus sign followed by a digit.
- **Exit codes:** unchanged; `--fail-on` sees only the host's `measure.*` findings.

### GUI

- **Detail window:** decoding stays a command, as [decoders.md](decoders.md) decided for verification. The one command analyzes the file again with `AnalysisOptions.Decoding` and `DecodeOptions.Measure` set, so it decodes, verifies and measures in one pass and a file is decoded once; its label is **Decode Audio** (decision 8), which replaces Verify Audio. The analysis then shows:
  - under the graphs a heading "Audio", with "Waveform", "Spectrogram", "Spectrum" and, from step 5, "Loudness", drawn from the stream's measurements;
  - the cutoff as a line on the spectrogram and the spectrum, with its figures in the hover text;
  - hovering the spectrogram shows time, frequency and level; clicking it selects the frame that holds that time, as clicking a graph point does now. The GUI finds frames by byte offset today (`FrameLocator`), so finding one by sample position is new GUI code, designed here and not tried.
- **When the command is enabled, and the captions before decoding.** Today `DetailViewModel.CanVerifyAudio` is true only while a stream has `Verification is { Decoding: DecodeStatus.NotRequested }`, and a PCM stream has no `Verification`, so the command would stay disabled for WAV, AIFF and Wave64. Decision 15 fixes that by giving PCM streams a session, hence a `Verification` with a decoding status, in every analysis. The rule then reads:
  - **Between step 3 and step 4** the button is still "Verify Audio", and PCM streams would enable it with nothing to show. So step 3 adds the filter of `VerificationText` and keeps `CanVerifyAudio` requiring a declared checksum (`Verification is { Decoding: NotRequested, Checksums.Count: > 0 }`); step 4 drops that extra condition together with the rename. (The alternative, moving the rename into step 3, makes step 3 carry GUI work with no panel to justify it.)
  - **Enabled** (renamed `CanDecodeAudio`): a report is shown, nothing is loading or decoding, and some stream has `Verification.Decoding == NotRequested`. The expression is the present one; what changes is that PCM streams satisfy it.
  - **Caption of a stream before decoding**, one line under the heading "Audio" (sentence case):
    - `NotRequested`: "Decode the audio to see its waveform and spectrogram." with the command;
    - `Verification` null or `NoDecoder`: "The audio of this stream is not decoded here." with the codec's name when it has one, and no claim that no decoder exists: a FLAC, WavPack or TrueHD stream in Matroska or MP4 (`external-ffmpeg-flac.mka`, `external-ffmpeg-truehd.mka`, `external-ffmpeg-wavpack.mka`, `mp4/ffmpeg-cenc-flac.mp4`) is reported with no verification, because the container does not hand it to its codec parser (`matroska.codec-not-analyzed`), although a decoder for the coding exists. This is the plan's "appear only for formats that have a decoder and otherwise say so", worded as what is true. The invariant that a test holds is narrower: every stream a parser reports through a codec route (`ParseStream`, `ParsePackets`) or as its own format, with a registered decoder's codec ID, starts a session in every analysis. The test walks the fixtures of each registered decoder ID that are not in the not-analyzed list;
    - `NotPossible`: "The audio cannot be decoded: <reason>." (a refused configuration; a DSD rate that does not convert: "the DSD rate does not convert to a whole output rate");
    - decoded, with a measurements record whose status is `NotPossible`, `FormatChanged`, `Stopped` or `Failed`: the panels it has and a line with the status text.
- **Drawing:** the spectrogram is the grid's bytes through a fixed 256-entry color ramp into an Avalonia `WriteableBitmap`, scaled to the panel; no charting library and no new dependency. The ramp is matplotlib's magma (or viridis), whose 256 entries are format data: the table in `BIDS/colormap`'s `colormaps.py` carries the header "released under the CC0 license / public domain dedication" and asks for credit, which [`THIRD-PARTY-NOTICES.md`](../../THIRD-PARTY-NOTICES.md) gives (read on 2026-10-26 from that file; the text is the source of the claim, no other copy of the license was read).
- **File list and summary cache:** the summary cache never holds a measurement; the list measures a file only when asked ("Decode Listed Files", "Decode Again") ([file-list-columns.md](file-list-columns.md#decoding-the-listed-files)).
- **Folder parallelism:** the list analyzes `Parallelism` files at once without decoding; a decode in the detail window runs beside it with the degree [parallel-decoding.md](parallel-decoding.md)'s decision 2 gives, and the measurer adds at most one thread (below).
- **Everything the rename touches** (decision 8; one pull request, step 4):
  - `DetailViewModel`: `CanVerifyAudio` to `CanDecodeAudio`, `VerifyAudioAsync` and its cancel, `IsVerifying`, the comments that say "Verify Audio" (lines 442 and 461), and the error text "Not verified: " to "Not decoded: " (line 558);
  - `DetailWindow.axaml`: the button (`VerifyAudioButton`, content "Verify Audio" to "Decode Audio") and its tooltip (which today says to compare the checksums; it also names the measurements), and the tooltip of the verification line, which says "choose Verify Audio" (line 19);
  - `DetailWindow.axaml.cs`: the macOS File menu entry (`Shortcuts.Item(this, "Verify Audio", ...)`, line 162);
  - `tests/Encspect.Gui.Tests/VerifyAudioTests.cs`: renamed with the tests, including the one that asserts `StartsWith("Not verified: ")`; `CapitalizationTests` reads the labels from the windows, and "Decode Audio" is Title Case (both words capitalized, no function word), so it passes unchanged;
  - [`docs/gui.md`](../gui.md) lines 87 to 90 (the command, its enabling, the failure text "Not verified: …", the macOS menu), which will also say that the CLI's `--verify` and `--measure` and the GUI's one command run the same decode;
  - the four format docs that name the command: [`docs/formats/flac.md`](../formats/flac.md), [`wavpack.md`](../formats/wavpack.md), [`monkeys-audio.md`](../formats/monkeys-audio.md) and [`truehd.md`](../formats/truehd.md);
  - the approved texts that say "Verify Audio": [decoders.md](decoders.md) (lines 45, 822, 1274, 1327, 1339) and [parallel-decoding.md](parallel-decoding.md) (lines 36, 450, 552, 622, 627), edited with the first implementation pull request as their status lines allow, and noted as renamed;
  - the comment in `DecodeContext.cs` ("later to the host's PCM analyses") and [decoders.md](decoders.md#measurements-of-the-decoded-audio)'s "Host-side PCM analyses, later", which become the measurements.

## The result model

### Measurements on the stream

```csharp
// In Encspect.Core (Core.Abstractions), plain data like StreamVerification; computed by the host.
public sealed record StreamMeasurements
{
    public required MeasurementStatus Status { get; init; }      // Complete, Stopped, NotPossible, FormatChanged, Failed

    // Why less than was asked was measured, as text for the front ends ("the DSD rate does not convert to a whole output rate", "no decoder for <codec>",
    // "loudness needs a sample rate of 8,000 Hz or more"); null where everything asked was measured.
    public string? Reason { get; init; }

    // Samples per channel measured (not counting gaps), the position of the first one (untrimmed, as PcmBlock.Position),
    // and what the gaps skipped.
    public long Samples { get; init; }

    public long FirstPosition { get; init; }

    public long LostSamples { get; init; }

    // Of LostSamples, the positions before the first block and after the last that the units of the stream cover.
    public long LeadingLostSamples { get; init; }

    public long TrailingLostSamples { get; init; }

    public int Gaps { get; init; }

    public int SampleRate { get; init; }

    // The channels measured, in the stream's order; the speakers where the decoder stated them.
    public IReadOnlyList<Speaker>? ChannelLayout { get; init; }

    // The stream's channels, and how many were measured (at most 32).
    public int Channels { get; init; }

    public int ChannelsMeasured { get; init; }

    // True where a float sample beyond 1,024 times full scale was clamped to that.
    public bool HasClampedSamples { get; init; }

    public SpectrumFigures? Spectrum { get; init; }

    public SpectrogramGrid? Spectrogram { get; init; }

    public WaveformGrid? Waveform { get; init; }

    public LevelFigures? Levels { get; init; }

    public LoudnessFigures? Loudness { get; init; }

    public TruePeakFigures? TruePeak { get; init; }
}

public enum MeasurementStatus
{
    Complete,

    // Decoding ended before the stream did (the front end's stop, the decoders' budget, the measurer's own budget); the
    // figures cover what was measured.
    Stopped,

    // Nothing, or less than asked, can be measured: no decoder, a DSD rate that does not convert, a rate of 0 Hz, a configuration the decoder refused.
    NotPossible,

    // A block's channels or format differed from the declared output (no decoder does this today; see "Format changes").
    FormatChanged,

    // A measurement's bug (measure.failed); the figures are dropped.
    Failed,
}

public sealed record SpectrumFigures
{
    public required int FftSize { get; init; }

    // The average level of each of the 512 rows (0 Hz to Nyquist) in tenths of a dB, combined (all channels but the LFE)
    // and per channel. A row with no power at all holds short.MinValue.
    public required ReadOnlyMemory<short> Combined { get; init; }

    public required IReadOnlyList<ReadOnlyMemory<short>> PerChannel { get; init; }

    public required SpectralCutoff Cutoff { get; init; }

    public IReadOnlyList<SpectralCutoff> ChannelCutoffs { get; init; } = [];
}

public sealed record SpectralCutoff
{
    public bool IsFound { get; init; }

    public int Frequency { get; init; }            // Hz, the cutoff: the edge, where the frames' own steps end (see Spectral cutoff); 0 where none is found

    public int TransitionStart { get; init; }      // Hz, where the transition to the edge starts; 0 where none is found

    public int StepFrequency { get; init; }        // Hz, where the largest step lies (found or not)

    public int StepTenthsOfDb { get; init; }       // the largest step, in 0.1 dB (found or not)

    public int FramesShowing { get; init; }

    public int FramesWithSignal { get; init; }
}
```

- **"The cutoff" is the edge:** `Frequency`, the highest row at which half of the frames with signal show an own step, less the band's width (see [Spectral cutoff](#spectral-cutoff) and "As built: step 1"). The start of the transition and the position of the step are separate figures, and the text prints the cutoff first. The cutoff is never below the step and equals it on a sharp edge (LAME `-b 64` in Encspect's mono fixture: transition from 16,538 Hz, step and cutoff at 16,796 Hz).
- Every figure is an integer in a fixed unit (whole hertz, tenths of a dB, samples), so the JSON and the goldens hold no floating-point text (see [Determinism](#determinism)). A level that is minus infinity (a silent channel's peak) is `int.MinValue` in tenths, `short.MinValue` in a row; writers print `-inf` in text, `null` in JSON and nothing in CSV. The writers turn the integers into `NodeValue` decimals with their units ("dBFS", "dBTP", "LUFS", "LU", "Hz", "dB", "%"), as node values are written, by placing the decimal point (604 is 60.4), never by formatting a double.
- `LevelFigures`, `LoudnessFigures` and `TruePeakFigures` hold per-channel arrays and the stream's figure the same way; their fields follow the measurements listed under [Algorithms](#algorithms). Loudness uses the BWF `bext` chunk's names for its figures ("Integrated Loudness", "Loudness Range", "Maximum True Peak Level", "Maximum Momentary Loudness", "Maximum Short-Term Loudness"), as `Chunks.cs` has them.
- **Why not `StreamInfo.Series`:** a series is numbers over a time or offset axis, owned by the parser. A spectrum is over frequency and a spectrogram is a grid. The loudness over time (short-term loudness) is a `Series` with the `Seconds` axis, kept in `LoudnessFigures` and bounded like the grids (below), so the parser's series stay the parser's; the `Series` class is reused, with its `Description`.
- **Why no nodes:** [decoders.md](decoders.md)'s rule is "decoding never changes the parser's nodes", and the tree must be the same with or without decoding (`AnalysisOptions.Decoding`'s contract, `DecoderFixtureTests`). A host node "Measurements" would break both.

### The time-frequency grid

- **Bounded whatever the length:** the spectrogram has 512 rows (linear, 0 Hz to Nyquist; each row the mean power of its bins) and between 512 and 1,024 columns. A column starts as one FFT hop; whenever the columns would pass 1,024, adjacent pairs are merged and each column then covers twice the hops. So a stream of any length ends with 512 to 1,024 columns of 2^k hops each, the last one partial. A stream of up to 1,024 hops (about 47 s at 44.1 kHz and 4,096 points) keeps one column per hop; merging starts with the 1,025th.
- **The partial last column** holds the mean over the hops it has: each cell keeps the power sum and the count of hops it summed, so a partial column is not understated by empty hops. The waveform's last column holds the extremes of the samples it has.
- The merge needs no stated length, so it works for streams whose length is unknown (a WAV file with a placeholder size) and gives the same grid wherever the length is known.
- **Gaps:** columns follow positions. A gap leaves its columns without data (cells of 0), and a gap longer than the columns left advances the clock by arithmetic (merging empty columns), not by a loop over the hops.
- **Waveform:** the same columns, with each channel's smallest and largest sample, scaled to 16-bit integers (the smallest rounded down and the largest up of the value times 32,768, clamped to -32,768 and 32,767).
- **Accumulation:** each cell sums power in single precision while it is open (2 MiB for 1,024 × 512 cells), in a fixed order; rounding to single precision is deterministic. Finished cells keep the sums for merging and are quantized only when the stream ends.

### dB scale and quantization

- **Reference:** 0 dB is the power of the bin a full-scale sine is centered on (the window's coherent gain taken out, as Heinzel et al. normalize amplitude spectra). A row is the mean power of its bins, so the sine itself reads lower in its row. The Hann window shares its power over the center bin and the two neighbors as 1 : 0.25 : 0.25 (1.5 in all, against the center bin's 1). Where both neighbors are in the row the sine reads 10 log10(1.5 / binsPerRow) dB: -4.3 dB at 4 bins a row (4,096 points, 44.1 and 48 kHz), -7.3 at 8 (96 kHz), -10.3 at 16 (192 kHz), -13.3 at 32 (352.8 kHz); where one neighbor is in the next row (the sine's bin at the row's edge, and always at 2 bins a row) 10 log10(1.25 / binsPerRow): -2.0 dB at 2 bins (22.05 kHz, `sine-bin-22050`), -5.1 at 4; with 1 bin a row (1,024 points, 8 kHz) 0 dB (the row's bin is the center). **Chosen basis, and why:** the mean keeps a row a power per bin, which is what noise and a lossy coder's floor are, comparable between rows and between files of one rate; a sum over the row would make a sine comparable across rates but noise would then climb 3 dB each time the rate doubles. Figures across sample rates are therefore comparable for the shape of a spectrum and for noise at equal bin width, not for a tone's absolute level. Noise reads lower per bin as the FFT size grows (10 log10 of the bin width), which the `spectrogram` article says.
- **Grid cells:** whole dB, offset by 200 and clamped to 1 to 220, so a cell is a byte (-199 to +20 dB); 0 means no data. The quietest 24-bit quantization noise per bin is about -177 dB at 4,096 points (**estimate**: -144 dBFS spread over 2,048 bins), inside the range.
- **Spectrum rows and figures:** tenths of a dB, as `short`.
- **Rounding, one rule for every figure:** to the nearest, halves up: `floor(x * scale + 0.5)` with scale 1 for grid cells and 10 for tenths, where x comes from the deterministic logarithm (below), then clamped. Flooring would show a peak of 32,767 in 16 bits (20 log10(32,767 / 32,768) = -0.0003 dB) as -0.1 dBFS; rounded to the nearest tenth it reads 0.0. Quantization is for size and reading, not to hide differences between platforms; the arithmetic is made deterministic instead.

### JSON

```json
"measurements": {
  "status": "complete", "samples": 13230000, "firstPosition": 0, "lostSamples": 0, "gaps": 0,
  "sampleRate": 44100, "channels": 2, "channelsMeasured": 2,
  "spectrum": { "fftSize": 4096, "rows": 512, "binsPerRow": 4,
    "rows": { "unit": "dB", "valuesPerUnit": 10, "combined": [-412, -398, …], "perChannel": [[-410, …], [-415, …]] },
    "cutoff": { "isFound": true,
                "frequency": { "value": 17054, "unit": "Hz" }, "transitionStart": { "value": 16559, "unit": "Hz" },
                "stepFrequency": { "value": 16753, "unit": "Hz" }, "step": { "value": 60.4, "unit": "dB" },
                "framesShowing": 644, "framesWithSignal": 644 } },
  "levels": { "samplePeak": { "value": -0.3, "unit": "dBFS", "perChannel": [-0.3, -0.5] }, … },
  "spectrogram": { "columns": 1000, "rows": 512, "hopsPerColumn": 8, "hopSamples": 2048, "unit": "dB", "valueOffset": 200, "noData": 0,
                   "power": "<base64, column by column>" },
  "waveform": { "columns": 1000, "unit": "16-bit sample codes", "minimum": "<base64 of int16 little-endian, channel by channel>", "maximum": "…" }
}
```

- **One shape per figure:** a single value is `{ "value", "unit" }` (null for minus infinity), the same figure per channel adds `"perChannel": [...]` in that unit, and `isFound`-style booleans and plain counts (`samples`, `framesShowing`) are bare. No figure carries its unit in a sibling key.
- **Arrays state their scale:** the spectrum rows (`spectrum.rows`) are integers with `unit` and `valuesPerUnit` (10 values per dB), so a reader divides by it; the grid states its `valueOffset`. Neither uses a floating-point number to say what a row or a column is.
- **No doubles for geometry:** the row spacing is `sampleRate * binsPerRow / fftSize` hertz (43.06640625 Hz at 44,100 Hz, 4,096 points and 4 bins a row) and the time of a column is `hopsPerColumn * hopSamples / sampleRate` seconds (0.371519… s here); the JSON gives the integers, never the quotient (the hop is half the FFT size, `hopSamples`).
- `spectrogram` and `waveform` are written only with `--measure-grids` (decision 7). A grid of 1,024 × 512 bytes is 512 KiB, 683 KiB in base64; the waveform of 8 channels about 43 KiB.
- **Sizes without grids:** about 3 KB per channel for the spectrum (a few more with the cutoff) and well under 1 KB for the other figures (**estimate**), so a measured stereo stream adds under 10 KB, and a 32-channel stream about 100 KB; channels beyond 32 add nothing.

### Text and CSV

As under [CLI](#cli). The text never prints the spectrum rows or the grids, as it never prints per-frame series.

### Descriptions, topics and articles

- Measurements are not nodes, but every figure the writers print carries a description and a topic, as nodes do: constant strings in the host (`MeasurementText`, as `VerificationText` holds the verification's), one or two sentences on what the figure is, citing the specification section where there is one, without verdicts. `--explain` prints them; the GUI shows them as hover text. A test walks the measurements of every measured fixture and fails on a figure without a description or with a topic that does not exist, as `DescriptionTests` does for nodes.
- The loudness series carries its `Description`, as every series does.
- **Stated and measured stay apart.** Loudness appears in files as stated values: the BWF `bext` chunk's (`Integrated Loudness` and the others), ReplayGain's, iTunNORM, USAC's `loudnessInfo`, AC-3's dialogue normalization. The measured figures use the `bext` names on purpose (one concept, one name), so each description and article says which kind it is: a measured figure is "computed from the decoded audio", a stated one "written by the file's creator, not checked here". Neither text compares them or calls a difference an error.
- **Articles,** each 100 to 300 words, from checkable sources only (the specifications, the literature, the tool cross-checks, committed fixtures):
  - `measurements`: what is measured, from which samples (decoded, untrimmed, the presentation TrueHD decodes, the lossy stream of a WavPack hybrid file), stated against measured, the budget, determinism and quantization;
  - `spectrogram`: the short-time Fourier transform, window, frame and hop, the dB reference, why noise reads lower in finer bins, how the grid is bounded;
  - `spectral-cutoff`: the measurement, its figures, what a sharp edge is consistent with (an encoder's lowpass, a mastering filter, resampling, an anti-alias filter), what its absence does not show (a quiet decode under dither, mixed content), and the observations the committed fixtures back;
  - `sample-peak-and-true-peak`: inter-sample peaks, BS.1770 Annex 2, dBTP;
  - `loudness`: BS.1770 K-weighting, channel weights, gating, LUFS and LKFS, EBU R 128's target;
  - `loudness-range`: EBU Tech 3342;
  - `dc-offset`, `clipping`, `digital-silence`, `bit-depth-usage` (linked with `wasted-bits`);
  - updated: `lowpass`, `coded-bandwidth`, `verification` (one decode pass), `pcm-samples`, `wasted-bits`, and the articles that name a stated loudness, `bwf-broadcast-extension` and `replaygain` first (then `usac`, `itunes-metadata` and `dialogue-normalization` where they name one), each with a sentence that the measured loudness is another figure.
- **The `lowpass` article's rework.** Today it calls the encoder's setting "a cutoff frequency" and "its cutoff" ("LAME records its cutoff in the LAME tag's Lowpass field"), which collides with the measured spectral cutoff, and it says "A low cutoff at a high bitrate can point to audio that was encoded more than once", an inference no fixture backs. The rework:
  - calls the encoder's setting the **lowpass frequency** throughout, and "cutoff" only for the measured edge, linked to `spectral-cutoff`;
  - drops "the analyzer does not decode the audio, so it cannot measure the cutoff of other files" (it can, with decoding) and says that a spectral cutoff is measured from decoded audio and may match, or not, the lowpass frequency a tag states;
  - removes the "encoded more than once" sentence; what an edge does and does not show goes into `spectral-cutoff`, only as far as committed fixtures back it.
- **One concept, one name:** "spectral cutoff" is the measured edge; "lowpass frequency" is the encoder's setting (the LAME tag's Lowpass); "coded bandwidth" stays the figure the coded data states. The three articles link each other and never use one name for another.

### Findings

- **Recommendation:** measurements raise no finding about the audio. A cutoff, a clipped run, a padded bit depth or a loudness is a figure; a finding would read as a verdict and, through `--fail-on info`, act like one (decision 6).
- **The one exception proposed:** `measure.non-finite-samples`, a warning, for float samples that are NaN or infinite: the file holds something no reader can play as written, which is the plan's definition of a warning. It points to the stream's node.
- **The host's own:**
  - `measure.limit`, info: "Measuring stopped after 1,234.5 s of the stream: its work passed the budget of 34,359,738,368 work units that the stream's coded bytes allow."
  - `measure.failed`, error: a measurement's bug, with the exception's type and message; that stream's measurements are dropped (status `Failed`) and the analysis carries on. The fuzzer fails on it, as on `decode.failed`.
  - `measure.streams-limited`, info: more streams than the measurement memory bound allows (below); the rest are not measured.
  - `measure.channels-limited`, info: more than 32 channels; the first 32 are measured.
  - `measure.positions-jump`, info: a block's position was below the next expected one; measuring stopped there.
  - `measure.format-changed`, info: a block's channels or format differed from the declared output; the figures cover what came before.
- Each code gets its row in the finding-coverage test.

### Units whose checksum fails

- A unit whose per-unit checksum fails is decoded and written, but its positions are left out of every figure ([damaged-units.md](damaged-units.md)).
- The decode session passes the span (`CodedFrame.FailsChecksum`, `DecodeContext.WithholdFromMeasurements`) to the measurer before the decoder writes it. The measurer keeps up to `MaxPendingSpans` of them, cuts the part of each written block that lies inside one out of it, and handles the parts before and after as blocks of their own.
- The cut part is withheld with the reason "checksum failed" (`WithheldCounts.ChecksumFailed`, JSON `withheldReasons.checksumFailed`), so the next measured sample follows a jump that is withheld whole: the levels, the loudness and the true peak resume after it, a stretch of digital silence ends at it and `Gaps` counts it once for a run of failed units. A failed first or last unit is leading or trailing withheld.
- A stream in which every unit fails measures nothing: `samples` is 0 and the withheld figure holds the whole stream, with no finding.
- A failed unit the decoder could not decode writes nothing, so its positions are lost, as before.

## Algorithms

### FFT

- **In-house, recommended (decision 9):** a radix-2 real FFT through a complex FFT of half the size, with the split step of Sorensen et al. (1987), in double precision. The prototype's version is about 150 lines; its optimized form (per-stage contiguous twiddles, split real and imaginary arrays, no bounds checks, an optional `Vector128` butterfly loop) is bit-identical to the plain one.
- **Candidates for following a permissive implementation,** their license texts read for this design (fetched from each project's repository on 2026-10-26):
  - KISS FFT (Mark Borgerding): BSD-3-Clause (`COPYING` and `LICENSES/BSD-3-Clause`);
  - PocketFFT (Max-Planck-Society; the C++ version's `LICENSE.md`): BSD-3-Clause;
  - PFFFT (Julien Pommier, with UCAR's FFTPACK-derived code; marton78's fork `LICENSE.txt`): a BSD-like license that asks for its notices in source and binary distributions;
  - muFFT (Hans-Kristian Arntzen): MIT;
  - Math.NET Numerics: MIT, but a library dependency, which "no third-party audio libraries" and the plan's habit of writing its own code argue against.
  - Excluded: FFTW (GPL) and FFmpeg's FFT code (LGPL).
- **Why in-house:** the transform is short, the determinism rules (no FMA, own tables, fixed order) are easier to hold in code written for them than in a port, and a power-of-two radix-2 transform is textbook (Cooley and Tukey 1965). Following KISS FFT or PocketFFT with its notice is the alternative if a mixed-radix or faster transform is wanted later.

### Window, size and hop

- **Window:** periodic Hann. Its highest sidelobe is -31.5 dB and its sidelobes fall 18 dB an octave (Harris 1978, Table 1), so 1 kHz away from a strong component (about 90 bins at 4,096 points and 44.1 kHz) its leakage is far below 16-bit quantization noise (**estimate** from those figures); the prototype's steps of 34 to 69 dB down to the quantization floor of about -129 dB confirm it in practice. Blackman-Harris would buy a cleaner stopband near the edge at twice the main lobe, which widens the measured transition; not needed.
- **Size:** by sample rate, 85 to 170 ms, 10.8 to 11.7 Hz a bin at the common rates (see [Channels, rates, widths and DSD](#channels-rates-widths-and-dsd); decision 10).
- **Hop:** half the frame. The sum of Hann windows shifted by half a frame is constant (1), so every sample's *amplitude* is weighted fully across the two frames it falls in; the sum of their *squares*, which is what a power spectrum averages, is not constant but runs from 0.5 (where the two windows are equal) to 1, so a short event is weighted between half and fully in the averaged power depending on where it falls. Averaging follows Welch (1967). A hop of a whole frame halves the cost (6.1 against 12.2 ns a sample, first prototype) but weights the samples at frame edges near zero, so short events between frames are missed; decision 10 keeps half.

### Channels

- Each channel is transformed on its own; power is averaged across channels for the combined spectrum and the grid, never computed from a downmix, which would cancel content in antiphase.
- The LFE (`Speaker.LowFrequency` and `Speaker.LowFrequency2`) is left out of the combined figures (above).
- **Mid/side, later:** the mid and side spectra are (X_L ± X_R) / 2 from the complex bins of the two channels already transformed, with no further FFT. They show where a joint stereo coder cut the side channel lower than the mid. They wait for fixtures that show it.

### Spectral cutoff

The method, as prototyped in the second prototype (the first prototype's frame share kept every frame's levels, which grows with the stream; the bounded method below replaces it, and the thresholds and the table are the new method's):

1. **Average spectrum:** the mean power of each bin over all frames, per channel and combined, in dB.
2. **Step search:** for each candidate bin k from 2 kHz to Nyquist less 1 %, the mean level of a band of 1 kHz under k against the mean level of a band of the same width above k + 2 bins, clipped at the top of the search. The largest difference is the step (the lowest k on a tie). Candidates also stop at the last row that still has a row above it (row 505 of 512), so the row counters of step 4 cover every candidate. Rates below 8,000 Hz are not searched (status text "not searched: the sample rate is below 8,000 Hz").
   - **Why from 2 kHz and not 1 kHz:** a start at 1 kHz was tried in the second prototype. From 1 kHz the largest step of the plain pink noise source is 6.2 dB, of brown noise 10.4 dB and of LAME `-V 0` 6.2 dB, all at the first candidate (1,001 Hz): a spectral slope, not an edge, and it would be printed as "largest step 6.2 dB, at 1,001 Hz". From 2 kHz they are 2.3, 4.6 and 2.4 dB. A real bass-heavy recording can have a steeper slope than brown noise (**unverified**: no music was in the prototype's inputs), which the 25 dB threshold below keeps clear of.
3. **Edge and transition start:** *as built (the prototype's rule was the highest bin more than 6 dB above the mean level of everything above the step, on the average spectrum; see "As built: step 1")*: the highest candidate row above the step's at which at least half of the frames with signal show their own step (the counters of step 4, read at that row), moved down by W - 1 rows (W the band's width in rows: the first row of the band under it); that is the reported cutoff frequency (**the edge**). **Transition start:** the lowest bin, from the step downward, still more than 3 dB below the band under it.
4. **Consistency over time, in one bounded pass.** The edge is known only at the end of the stream, so the frames cannot be classified by it, and "the loudest frame" is known only at the end too. So the host counts, for every candidate row, how many frames show a step there, and at what level:
   - **Per frame,** for each channel and for the combined power, the bins are reduced to 512 rows of mean power and sums are taken over the rows from the top down (suffix sums), so that a band near the edge is not added to the bass: with 24-bit and float sources the bass is up to 1e16 times the power near the edge, and a prefix sum from row 0 would lose the band's low digits (**estimate**, not prototyped; the second prototype used prefix sums). For each candidate row r the band under it has W rows (W = 1 kHz in rows, 23 at 44.1 kHz and 4,096 points) and the band above it W rows from r + 1, clipped at the top of the search. The frame's **own step at r reaches T** when the mean power under is at least 10^(T/10) times the mean power above: a comparison of products, no logarithm. (This is the mean of power in each band; step 2 uses the mean of dB, a different mean, so a frame's own step and the average step are not the same quantity and T is not the step threshold.)
   - **Counters:** a histogram of 512 rows by 72 levels, two 32-bit counters per cell: `all` (frames) and `show` (frames whose own step reaches T). The level axis is the binary exponent of the mean power under r, read from the bits of the double (one bin per factor of 2, 3.01 dB; exponents -64 to +7, clamped): exact, deterministic, no logarithm. That is 295 KB for the combined spectrum and for each channel measured.
   - **T = 15 dB.**
   - **At the end,** for the step's row r\*: the reference level is the highest exponent that at least 1 % of the frames at that row reach (read from the same histogram, from the top), not the single loudest frame. **Frames with signal** are those at most 10 exponents (30.1 dB) below it; **frames showing the edge** are those of them counted in `show[r*]`. A frame whose under-band is more than 30 dB below the reference is counted as without signal, so a silent passage does not count against the edge (LAME `-b 128` for 20 s and then 10 s of digital silence: 431 of 431). One click cannot move the reference (a full-scale noise burst of 4,096 samples in a 30 s file took 2 of 644 frames out with the single-loudest-frame rule and 0 with the 1 % rule, second prototype).
   - **Cost:** 1.6 ns per sample of the channel it serves at 4,096 points (0.7 to 2.4 ns from 2,048 to 32,768 points, 5.1 ns at 1,024), added to the FFT's (see [Measured](#measured)).
5. **Found or not:** a cutoff is reported as found where the step is at least 25 dB and at least half the frames with signal show it. Otherwise the report says "none found" and gives the largest step and its frequency. Both thresholds come from the second prototype's table below and are fixed by the fixtures in the first pull request.

**The second prototype's table** (30 s of stereo pink noise with a 330 Hz tone, quantized to 16 bits; FFT of 4,096 points at 44.1 and 48 kHz, 2,048 at 22.05 kHz and 1,024 at 8 kHz, Hann, hop half; the step, its frequency, the cutoff (edge), the start of the transition and the frames of step 4 at T = 15 dB; the first prototype's code is gone, so its table is not reproduced and the figures below differ from it in the last digits of the edge and in the step, since the source, the edge rule and the band edges were rewritten):

| Input | Largest step | At | Cutoff (edge) | Transition from | Frames showing, of those with signal | Found |
| --- | --- | --- | --- | --- | --- | --- |
| LAME `-b 128` | 60.4 dB | 16,753 Hz | 17,054 Hz | 16,559 Hz | 644 of 644 | yes |
| LAME `-b 192` | 61.0 dB | 18,820 Hz | 19,121 Hz | 18,659 Hz | 644 of 644 | yes |
| LAME `-b 320` | 62.7 dB | 20,209 Hz | 20,424 Hz | 20,037 Hz | 644 of 644 | yes |
| LAME `-V 2` | 60.8 dB | 18,831 Hz | 19,121 Hz | 18,626 Hz | 644 of 644 | yes |
| LAME `-V 5` | 58.1 dB | 16,731 Hz | 16,979 Hz | 16,538 Hz | 644 of 644 | yes |
| LAME `-V 0` | 2.4 dB | 2,003 Hz | none |  | 0 of 644 | no |
| LAME `-b 128`, 48 kHz | 59.4 dB | 16,734 Hz | 17,062 Hz | 16,523 Hz | 702 of 702 | yes |
| oggenc `-q 2` | 69.0 dB | 16,591 Hz | 16,731 Hz | 16,548 Hz | 644 of 644 | yes |
| oggenc `-q 5` | 53.0 dB | 20,618 Hz | 20,973 Hz | 20,349 Hz | 644 of 644 | yes |
| oggenc `-q 8` | 2.4 dB | 2,003 Hz | none |  | 0 of 644 | no |
| FFmpeg `aac` 96 kbps | 42.1 dB | 15,913 Hz | 17,119 Hz | 15,859 Hz | 644 of 645 | yes |
| FFmpeg `aac` 128 kbps | 68.5 dB | 17,280 Hz | 17,367 Hz | 17,237 Hz | 645 of 645 | yes |
| FFmpeg `aac` 192 kbps | 64.2 dB | 19,348 Hz | 19,703 Hz | 19,305 Hz | 645 of 645 | yes |
| libopus 96 kbps (48 kHz) | 48.8 dB | 20,367 Hz | 20,906 Hz | 20,039 Hz | 702 of 702 | yes |
| LAME `-b 64`, 22.05 kHz | 64.1 dB | 10,099 Hz | 10,218 Hz | 9,981 Hz | 644 of 644 | yes |
| LAME `-b 32`, 8 kHz | 44.5 dB | 3,938 Hz | 3,953 Hz | 3,812 Hz | 467 of 467 | yes |
| brickwall 11 kHz on the lossless source | 68.9 dB | 11,068 Hz | 11,208 Hz | 10,993 Hz | 645 of 645 | yes |
| brickwall 16 kHz on the lossless source | 67.5 dB | 16,064 Hz | 16,204 Hz | 15,988 Hz | 645 of 645 | yes |
| brickwall 16 kHz, TPDF dither | 63.5 dB | 16,064 Hz | 16,161 Hz | 15,988 Hz | 645 of 645 | yes |
| natural rolloff, one 2-pole 16 kHz lowpass | 19.1 dB | 21,781 Hz | none |  | 644 of 644 | no |
| natural rolloff, two cascaded | 21.9 dB | 20,586 Hz | none |  | 644 of 644 | no |
| natural rolloff, four cascaded | 21.0 dB | 18,938 Hz | none |  | 644 of 644 | no |
| LAME `-b 128`, shibata noise shaping | 60.4 dB | 16,753 Hz | 17,054 Hz | 16,559 Hz | 644 of 644 | yes |
| LAME `-b 128`, -30 dB, TPDF dither | 33.5 dB | 16,613 Hz | 16,721 Hz | 16,538 Hz | 644 of 644 | yes |
| LAME `-b 128`, -45 dB, TPDF dither | 20.1 dB | 16,559 Hz | none |  | 630 of 644 | no |
| LAME `-b 128`, -60 dB, TPDF dither | 6.7 dB | 16,527 Hz | none |  | 0 of 644 | no |
| source resampled 44.1 to 48 kHz | 7.6 dB | 22,746 Hz | none |  | 0 of 702 | no |
| the 16-bit source (pink noise and a 330 Hz tone) | 2.3 dB | 2,003 Hz | none |  | 0 of 644 | no |
| white noise | 0.1 dB | 2,132 Hz | none |  | 0 of 644 | no |
| brown noise | 4.6 dB | 2,003 Hz | none |  | 0 of 644 | no |
| LAME `-b 128` for 6 s, then the source (20 % lossy) | 2.3 dB | 2,003 Hz | none |  | 0 of 644 | no |
| LAME `-b 128` for 15 s, then the source (50 %) | 3.2 dB | 16,527 Hz | none |  | 291 of 644 | no |
| LAME `-b 128` for 24 s, then the source (80 %) | 7.2 dB | 16,538 Hz | none |  | 513 of 644 | no |
| LAME `-b 128` for 20 s, then 10 s of digital silence | 49.3 dB | 16,688 Hz | 16,904 Hz | 16,548 Hz | 431 of 431 | yes |

For an input where nothing is found, the frames column counts the frames of step 4 at the row of the largest step.

- **Margins of the thresholds:** every input with a lowpass has a step of 33.5 dB or more (the lowest is LAME `-b 128` lowered by 30 dB and dithered; the first prototype read 26.6 dB for it), and every input without one 21.9 dB or less (the highest is the natural rolloff of two cascaded lowpass sections). 25 dB sits between them, 3.1 dB above the rolloff and 8.5 dB below the dithered case. The frame share does not separate them: the rolloff cases show a step in every frame because they have one in the average too.
- **LAME's own statements** (the tag's Lowpass byte and the band `--verbose` prints): `-b 128` and `-V 5` tag 17,000 Hz, band 16,538 to 17,071 Hz; `-b 192` tag 18,600 Hz, band 18,671 to 19,205 Hz; `-b 320` tag 20,500 Hz, band 20,094 to 20,627 Hz; `-V 2` tag 18,500 Hz, same band as `-b 192`; `-V 0` tag 22,100 Hz, filter disabled; `-b 128` at 48 kHz tag 17,000 Hz, band 16,452 to 17,032 Hz. Every cutoff lies inside the printed band except the 48 kHz one, 30 Hz above it (three bins); every transition starts within 75 Hz of the band's lower end (0 to 71 Hz). The tag's value is a rounded setting, not the edge.
- **Quiet passages:** the average is dominated by loud frames, and the frame share counts only frames with signal. LAME at 128 kbps decoded, lowered by 30 dB and dithered with TPDF still gives a step of 33.5 dB in 644 of 644 frames.
- **Noise and dither:** TPDF dither lifts the floor above the edge. At -45 dB the step falls to 20.1 dB and at -60 dB to 6.7 dB: no cutoff is found. Noise-shaped dither (FFmpeg's `shibata`) at full level leaves 60.4 dB. Strong dither on a quiet recording can hide an edge, which is a missed edge, never an invented one; the `spectral-cutoff` article says so.
- **Intentionally band-limited masters:** a 16 kHz brickwall (FFmpeg's `firequalizer`) on the lossless source gives 67.5 dB in 645 of 645 frames, the signature of a lossy encode; with TPDF dither 63.5 dB. The report cannot tell them apart and does not try.
- **Natural rolloff:** a 16 kHz digital lowpass of 2 poles gives a step of 19.1 dB, two sections 21.9 dB and four 21.0 dB (the first prototype's four cascaded sections gave 18.1 dB), all below 25 dB and so not found, although every frame shows them. The steps come largely from the digital filter's zero at Nyquist; this is the weakest margin of the method and the reason the step threshold is not lower.
- **Mixed content:** half or more of a file from a lossy source and the rest not is not found: LAME `-b 128` for 15 s and then the source gives a step of 3.2 dB, for 24 s (80 %) 7.2 dB, although 291 of 644 and 513 of 644 frames show an own step of 15 dB at the step's row. The average spectrum's power mean is lifted above the edge by the frames that have content there. Finding such an edge from the counters (the row with the most frames showing) would use data the pass already holds; it is not built, because a sparse real spectrum (a solo instrument) would also show own steps in many frames (**unverified**, no music in the prototype).
- **22.05 versus 24 kHz Nyquist, low rates:** the search is relative to Nyquist, so it works at 22.05, 44.1 and 48 kHz (LAME at 128 kbps: 17,054 Hz at 44.1 kHz, 17,062 Hz at 48 kHz) and at 8 kHz (LAME `-b 32`: 3,953 Hz of Nyquist 4,000 Hz). An edge just below Nyquist is often an anti-alias or resampling filter; no fixture backs a figure for that yet, so the article says only that such filters exist.
- **Upsampling:** the source resampled from 44.1 to 48 kHz by FFmpeg's default resampler gave only a 7.6 dB step at 22,746 Hz in 0 of 702 frames: pink noise has little energy near 22 kHz, so the step finder does not see where the content ends. Reporting upsampling needs a second figure, the highest frequency whose level stays a set distance above the noise floor, which is left for later with its own fixtures.
- **No lowpass:** LAME `-V 0` (its lowpass disabled) and oggenc `-q 8` give no step above 2.4 dB, as the source itself (2.3 dB).

### Levels

Exact on integer samples; floats in double. The sums are wider than 64 bits where they must be: the sum of squares of full-scale 24-bit samples passes `long.MaxValue` after 131,071 samples (about 3 s), that of 32-bit samples after 2, and the DC sum of 32-bit samples after about 2^32. So each block adds its squares in a 64-bit partial sum (or `UInt128` where the width needs it) that is folded into an `Int128`/`UInt128` accumulator before it can overflow; peaks, ORs and run counts stay 64-bit. The 2.0 ns of the first prototype was measured with 64-bit sums; timed again with these accumulators in step 2 it is about 2.0 ns, 1.7 to 2.3 over three runs (see [As built: step 2](#as-built-step-2)):

- **Sample peak:** the largest magnitude per channel, in dBFS (the most negative integer counts as full scale), rounded to the nearest tenth (see [dB scale and quantization](#db-scale-and-quantization)). A channel whose samples are all 0 has no peak: minus infinity, printed `-inf`.
- **RMS:** per channel, in dBFS, a full-scale square wave reading 0 dB (the convention is stated in the article; AES17's sine-referenced convention reads 3.01 dB higher, **unverified** which the tools use).
- **DC offset:** the mean per channel, in percent of full scale and dBFS.
- **Clipping runs:** runs of at least 3 consecutive samples at the extreme codes (integers) or at or beyond full scale (floats), per channel: the number of runs, the samples in them, the longest. Three is a convention of this design, not a specification's; the article says so. A run ends at a gap, and a run at one extreme followed at once by the other is two runs. Built as the extremes of the bits in use, not of the declared bits: see [Step 6](#step-6-silence-stretches-and-clipping-at-the-bits-in-use).
- **Digital silence:** samples that are exactly 0 in every channel at the start, at the end and in total; not counted across a gap. Built as stretches of at least 10 ms, with the start and end only where they reach that length: see [Step 6](#step-6-silence-stretches-and-clipping-at-the-bits-in-use).
- **Bit-depth usage:** for integers, the OR of every sample gives the low bits that are never set ("Low Bits Unused: 8 of 24") and the highest magnitude reached; for floats, two booleans, `HasOnly16BitValues` and `HasOnly24BitValues`: whether every sample is a whole multiple of 2^-15 (2^-23) in [-1, 1). They are figures, not labels; the text writes them as "HasOnly16BitValues: yes". FLAC's per-subframe wasted bits (`wasted-bits`) are the coded counterpart. The same count over spans of 32 samples (`LowBitsSpanFigures`, the `low-bits-per-span` topic) is designed in [lossywav-detection.md](lossywav-detection.md).

### Loudness and loudness range

- **ITU-R BS.1770-5** (11/2023; its text was read for this revision from itu.int; earlier revisions were not compared), Annex 1:
  - **K-weighting,** a high-shelf pre-filter and a highpass (the "RLB" filter). The Recommendation gives the coefficients for 48 kHz only (Tables 1 and 2) and says that other rates "will require different coefficient values, which should be chosen to provide the same frequency response that the specified filter provides at 48 kHz". At **48,000 Hz the Recommendation's published coefficients are used**, as written; at every other rate the coefficients are derived from the filters' analog parameters, as libebur128 does (decision 13). The derived coefficients at 48 kHz differ from the published ones by 1.8 × 10^-15 in the cascaded polynomial (second prototype), so the choice changes no figure, but the published ones keep the EBU test set exact by definition. **The passband gain is restored at every other rate (0.4):** the highpass's numerator is 1, -2, 1 and only its denominator is divided by d = 1 + k/Q + k², so its passband gain is d, which moves with the rate (1.004994 at 48 kHz, +0.0433 dB, part of BS.1770's filter); libebur128 and FFmpeg leave that as it is, so their levels carry a broadband offset of 20 log10(d(fs)/d(48 kHz)) against the response the Recommendation asks for. The derived filter multiplies the shelf's numerator by d(48 kHz)/d(fs) (the two sections multiply, so it is the same cascade), and the passband gain at every rate is the 48 kHz filter's. The offsets that libebur128 and FFmpeg have against it, in dB for the response from 20 Hz to 1 kHz and in LU for pink noise (the audit of 2026-11-23): 8 kHz +0.214 and +0.244, 11.025 kHz +0.144 and +0.167, 16 kHz +0.086 and +0.098, 22.05 kHz +0.051 and +0.057, 32 kHz +0.022 and +0.024, 44.1 kHz +0.004 and +0.004, 88.2 kHz -0.020 and -0.021, 96 kHz -0.022 and -0.023, 192 kHz -0.032 and -0.034. What is left of the difference to the 48 kHz response is the bilinear transform's warping of the two sections (measured from 20 Hz to 1 kHz: 0.198 dB at 8 kHz, 0.046 at 16 kHz, 0.004 at 96 kHz), which no choice of coefficients from the same analog filter removes.
  - **The derivation,** from libebur128's source (MIT; read on 2026-10-26): shelf f0 = 1681.974450955533 Hz, Q = 0.7071752369554196, gain G = 3.999843853973347 dB, Vh = 10^(G/20), Vb = Vh^0.4996667741545416, K = tan(π f0 / fs), a bilinear transform with K; highpass f0 = 38.13547087602444 Hz, Q = 0.5003270373238773. Inverting the bilinear transform of the Recommendation's 48 kHz coefficients, from the Recommendation alone, gives f0 1681.97445095553 Hz, Q 0.7071752369554184, G 3.9998438539733447 dB and exponent 0.4996667741545441 for the shelf, and f0 38.13547087611304 Hz, Q 0.5003270373250421 for the highpass: the same to 11 to 14 digits (second prototype). So the parameters are recoverable without an implementation, which is option (b) of decision 13.
  - **Lowest rate: 8,000 Hz.** The derivation is unstable below fs = 2 f0 = 3,364 Hz, where tan(π f0 / fs) turns negative (the largest pole radius is 1.31 at 3 kHz and 1.98 at 2 kHz, 0.94 at 4 kHz; second prototype). Above that it is stable but its response drifts from the 48 kHz one, over 20 Hz to 0.45 of the rate: 1.4 dB at 4 kHz, 0.50 dB at 8 kHz, 0.29 dB at 11.025 kHz, 0.15 dB at 16 kHz, 0.08 dB at 22.05 kHz and under 0.05 dB from 32 kHz up. Loudness is measured from 8,000 Hz (a choice of this design: the drift stays at or under 0.5 dB); below it the status is `NotPossible` with the reason "loudness needs a sample rate of 8,000 Hz or more".
  - **Gating blocks:** 400 ms to the nearest sample (libebur128: `(rate + 5) / 10` samples per 100 ms, four of them), overlapping by 75 %, so a block every 100 ms; the interval ends at the end of a gating block and an incomplete block at the end is not used. A stream shorter than 400 ms has no integrated loudness ("none: shorter than 400 ms"). Blocks never span a gap (see [Channels, rates, widths and DSD](#channels-rates-widths-and-dsd)).
  - **Channel weights.** BS.1770-5 Annex 1 gives 1.0 for left, right and center, 1.41 for the surround channels and leaves the LFE out; Annex 3 (Table 4, read) gives the rule by position for every layout: with an elevation under 30 degrees, 1.00 for an azimuth under 60 degrees, **1.41 for 60 to 120 degrees (both included)** and 1.00 from over 120 degrees to 180; at 30 degrees of elevation or more, 1.00. Table 5 lists it per loudspeaker: M±060, M±090 and M±110 1.41; M±135, M±180, M±030, M+000 and every height and bottom position 1.00. Applied to `Speaker` by the layout the stream states:
    - `FrontLeft`, `FrontRight`, `FrontCenter`, `FrontLeftOfCenter`, `FrontRightOfCenter`, `BackCenter`: 1.0;
    - `SideLeft`, `SideRight`: 1.41 (azimuth ±90);
    - `BackLeft`, `BackRight`: **by the layout.** With a `SideLeft` and `SideRight` in the layout they are the rear pair of a 7.1 (M±135): 1.0. Without them they are the surround pair (M±110, as 5.0, 5.1 and quadraphonic have it, the `Speaker` comment's convention): 1.41;
    - `TopFrontLeft`, `TopFrontCenter`, `TopFrontRight`, `TopBackLeft`, `TopBackCenter`, `TopBackRight`, `TopCenter`, `TopSideLeft`, `TopSideRight`, `BottomFrontLeft`, `BottomFrontCenter`, `BottomFrontRight`: 1.0 (elevation of 30 degrees or more);
    - `FrontLeftWide`, `FrontRightWide`: 1.41 (azimuth ±60 degrees, elevation 0): ISO/IEC 23091-3:2018/Amd 1:2022, Table 4 (LoudspeakerGeometry) gives the nominal positions of the loudspeaker indexes 15 (left wide front, FLw) and 16 (right wide front, FRw) as 60 and -60 degrees at 0 degrees of elevation, and Table 4 of BS.1770-5 weights 1.41 from 60 to 120 degrees. Until 2026-12-07 they were weighted 1.0 as an assumption, since no source for their azimuth was at hand; the change raises a stream's loudness by up to 1.5 dB where they carry the signal. The positions are nominal (the Amendment omits tolerances on purpose), so every format's wide pair is weighted 1.41 by this position;
    - `LowFrequency` and `LowFrequency2`: left out, as Annex 3 says of "the LFE channels".
    - **No layout (`ChannelLayout` null) and a `Discrete` channel:** mono is one channel of weight 1.0 (a full-scale 997 Hz sine in the left, center or right input reads -3.01 LKFS, Annex 1); two channels without a layout are left and right, both 1.0; with three or more channels and no stated positions (or a `Discrete` among them) loudness is `NotPossible` ("the channel positions are not stated"), since a weight would be a guess (decision 18).
  - **What the tools do** (black-box; FFmpeg 6.1.1's `ebur128` filter with a 997 Hz sine in one channel at a time; libebur128's source for its map): FFmpeg weights 1.41 every channel at a side or rear position, including the rear pair of a 7.1, `BC` of a 6.1 and `TBL` of a 7.1.4, which Table 4 weights 1.0; its mono, stereo, center and front channels read 1.0, its LFE is left out. libebur128 weights 1.41 only M±060, M±090 and M±110, as the Recommendation does, and its default map leaves channels above the sixth unused, so a cross-check of a 7.1 sets its map explicitly (`Mp135` and `Mm135` for the rear pair). So the FFmpeg cross-check is asserted on mono, stereo, 3.0, 5.0 and 5.1 (back or side surrounds) and quadraphonic, where the three agree; for 7.1, 6.1 and layouts with top-back channels it compares FFmpeg's figure with the one computed from FFmpeg's observed weights, and libebur128 carries the assertion. Only FFmpeg 6.1.1 ran for this; the CI image's version was not run (**unverified**).
  - **Gating:** an absolute gate at -70 LKFS, then a relative gate 10 LU below the loudness of the blocks above the absolute one; the integrated loudness is -0.691 + 10 log10 of the weighted mean over the blocks that pass (equations 4 to 7, read).
- **EBU R 128 and Tech 3341:** momentary loudness (400 ms, rectangular) and short-term loudness (3 s), reported as their maxima; the loudness unit is LUFS, one name for what BS.1770 calls LKFS, which the article mentions once. A stream shorter than 3 s has no short-term maximum.
- **EBU Tech 3342:** loudness range from short-term values taken at least 10 times a second (an overlap of 2.9 s or more; here every 100 ms), absolute gate -70 LUFS, relative gate 20 LU below the power mean of the values above the absolute gate, the spread between the 10th and the 95th percentile (the document's reference code picks `sorted[round((n - 1) p / 100 + 1)]`, p = 10 and 95).
- **Bounded memory, exact gates (as built after Gate 3):** the energy of each gating block and of each short-term value that passes the absolute gate is kept, up to 131,072 of each (2^17: 1 MiB of doubles each, 3.6 hours at 10 a second), and the integrated loudness and the loudness range are computed from them exactly: BS.1770-5 equation 7 keeps or drops each block on its own against the relative gate, and so does Tech 3342 each short-term value. Sums run in the order the values were kept, which depends only on the length of the stream; the percentiles come from the values sorted in place (a sort of at most 131,072 doubles, charged with the first block as part of `LoudnessMeter.AllocationUnits`: `SortUnits` = 2^25 units, **measured:** 131,072 uniform random doubles sorted in 11 ms in the fix run and in 20 to 30 ms in the review's runs, at the reference's time per unit of about 1 ns, so 2^25 units (about 34 ms) is 1.1 to 3 times the sort; `TheSortOfTheLoudnessRangeTakesNoMoreThanItsCharge` times the sort against its charge with the bound of the other work tests, 2). The per-stream estimate covers the lists with the room a growing array needs. Until the cap the lists grow with the stream (8 bytes a block and a short-term value, doubling), so `MemoryTests.DecodingAndMeasuringALongWaveFileHoldsNothingPerSlice` allows that growth (81.7 bytes a slice of 64 KiB of stereo 44.1 kHz noise, measured) on top of its bound for other retention. **Beyond 131,072 values of either kind** (a stream of more than about 3.6 hours) the gates work on histograms of 0.01 LU bins from -70 to +80 LUFS (15,000 bins, each holding the count and the sum of its values' energies; 240 KB each, one for the gating blocks and one for the short-term values), filled for every stream, and `LoudnessFigures.IsGatedExactly` is false; the text report and the JSON (`gatingBlocks.isGatedExactly: false`) say so. **Why +80:** samples are limited to 1,024 times full scale (+60.2 dBFS); with the largest channel weights and the K-weighting gain a block stays under about +78.7 LUFS (**estimate**: 32 channels, each at +60.2 dBFS, at the weight 1.41 and a K-weighting gain of up to 4 dB), so no block reaches the top bin, which also takes anything louder, its energy sum exact. (The first version stopped at +30 LUFS, took a gate above it into the top bin, and read +42.2 LUFS for a stream at +45.0: `top-bin.wav`.)
  - **Error bound of the histogram path.** The relative gate lies in one bin; the bin's values are taken whole when their mean energy is above the gate and left out whole otherwise. If p is the share of the passing values that lie in that bin, the mean energy changes by at most the factor 1 / (1 - p), so the integrated loudness is wrong by less than -10 log10(1 - p) LU (not 4.34 p LU, which the first design stated and which holds only for small p). With p of 0.91, as in `gate-straddle-2.wav` (a quiet segment of one level at the gate), that is almost 10 LU: the whole-bin method read -19.0 LUFS where the exact value is -9.9, and FFmpeg's histogram does the same. A smooth distribution puts about 0.05 % of the blocks in one bin, 0.002 LU. The loudness range, whose percentiles come from the bins, is at 0.01 LU resolution in this path and its gate is subject to the same bound.
  - **The short-term series is bounded** like the grids: the values at 100 ms go into the histogram for the loudness range and into a series of at most 1,024 points, merging adjacent pairs as the stream grows (each point the energy mean of the 100 ms values it covers, in LUFS; the maximum short-term loudness is kept exactly, apart). One value each second for the whole stream would grow with its length.
  - The loudness range takes its percentiles from the sorted short-term values (the histogram's bins, at 0.01 LU, beyond 131,072 values), against Tech 3342's ±1 LU; the range is rounded to a tenth from the energies' own levels.
- **Rates other than 48 kHz:** the filters run at the stream's rate; 44.1 kHz and the high rates are tested against the cross-checks.

### True peak

- **BS.1770-5 Annex 2** (read): oversample, take the largest magnitude, report in dBTP. The Annex presumes 48 kHz and a 4× oversampling (a 48-tap, 4-phase FIR, whose 48 coefficients it lists as "one set that would satisfy the requirements"); it says that "incoming signals at higher sampling rates require proportionately less over-sampling (e.g. for an incoming signal at 96 kHz sample rate a 2× over-sampling would be sufficient)" and that meters with an oversampled rate of at least 192 kHz may indicate dB TP. So the factor is 4 below 96 kHz, 2 from 96 kHz up to 192 kHz and 1 (the sample peak) from 192 kHz, the same as libebur128's (read in its source). At 44.1 kHz the 4× rate is 176.4 kHz, below the Annex's 192 kHz for indicating dB TP; libebur128 does the same, and so does this design. The Annex gives no 2× filter; this design takes phases 0 and 2 of the 4× filter (the positions 0 and 1/2 of the same prototype lowpass), **unverified** against any reference until step 5 checks it against libebur128 and the Tech 3341 tolerance.
- **Prototype check of the 4× filter** (the Annex's coefficients, 48 kHz, second prototype): a stereo sine at fs/4 with amplitude 0.5 and phase 45° reads -5.98 dBTP (Tech 3341 signal 16 expects -6.0 +0.2/-0.4), fs/6 at 60° -6.32 (signal 17), fs/8 at 67.5° -6.03 (18), fs/4 at 1.41 amplitude +3.03 (19, expects +3.0). FFmpeg 6.1.1's `ebur128=peak=true`, whose true peak is resampler-based, reads -5.4, -6.0, -6.0 and +3.6 on the same files, 0.6 dB over the first and last, outside the tolerance, so the FFmpeg cross-check of true peak allows +0.7/-0.1 dB against our figure (measured on 6.1.1; asserted again with the CI's version) and the assertions on the synthetic overs rest on the Annex's expected values, not on FFmpeg. On the LAME `-b 128` decode FFmpeg reads -9.3 and the Annex's filter -9.25 dBTP.
- **Cost:** 48 multiply-adds a sample of a channel; 23.1 ns with the four phases in vector lanes (x86-64-v2), 12.5 ns where the x86-64-v3 build has 256-bit vectors (first prototype).
- **Skipping (estimate):** an interpolated value cannot exceed the sum of the filter's absolute taps times the largest sample magnitude among its 12 inputs. A window is skipped only where that bound, multiplied by 1 + 2^-46 (the rounding error of a sum of 12 products is about 2^-49.3 relative, so 2^-50 would not cover it), is below the peak found so far; the result is the same, and in music with an early loud peak most windows are skipped. Not prototyped.

## Determinism

Reports are compared byte for byte in the goldens on all six CI platforms and between the JIT and the NativeAOT build (`scripts/check_aot.sh`). Floating-point code can differ between machines for these reasons, and the design closes each:

### What can differ

- **Fused multiply-add:** `a * b + c` rounded once instead of twice. .NET is expected to emit it only for `Math.FusedMultiplyAdd` and the vector `FusedMultiplyAdd` methods (**unverified** as a general statement); the prototype found no automatic contraction on x64, in the JIT or in NativeAOT for x86-64-v3, which may use FMA instructions (below). Arm64 is not measured here (**unverified**); the goldens on the two Arm runners hold it. **The ban rests on the hash test, not on the language:** the C# and CLI specifications let an implementation compute floating-point intermediates at higher precision than their type (quoted from memory, **unverified** here), so nothing in the language promises two roundings; the rule is kept because a platform that contracts fails `MeasurementDeterminismTests` before it fails a golden.
- **The math library:** `Math.Sin`, `Math.Cos`, `Math.Tan`, `Math.Log10`, `Math.Exp` and `Math.Pow` call the platform's C library, whose results may differ in the last bit between glibc, macOS and Windows (**unverified** for .NET 10's current implementations; not measurable on one machine). `Math.Sqrt`, +, -, * and / are correctly rounded IEEE operations everywhere.
- **Vector width and horizontal sums:** `Vector<T>` is 256 bits on AVX2 and 128 on Arm, and a sum across lanes adds in an order that depends on the width. The BCL's vectorized reductions (`TensorPrimitives`) choose their own order and width and may change with the runtime.
- **NaN and out-of-range semantics of conversions, minimum and maximum.** Measured on .NET 10.0.401, x64 (second prototype):
  - `(int)NaN` is 0, a double-to-integer cast saturates (`(int)1e300` is 2,147,483,647, `(long)-1e300` is long.MinValue), and `Vector128.ConvertToInt64` does the same (NaN gives 0, 1e300 gives long.MaxValue);
  - `Vector128.ConvertToInt64Native` returns **long.MinValue** for both NaN and 1e300: the `*Native` variants give the hardware's answer;
  - `Vector128.Max(NaN, 1)` is NaN, in either operand order; `Vector128.MaxNative(NaN, 1)` is 1 and `MaxNative(1, NaN)` is NaN: the native variant returns an operand, as the x86 instruction does, and Arm's returns NaN (**unverified** on Arm).
  So the same call differs between its plain and its `*Native` form on one machine, and the `*Native` forms are what a platform is free to differ on. The plain forms are defined by the runtime and are the ones allowed.
- **Subnormals:** not a difference in value but in time; a recursive filter whose input has gone to silence can sit in the subnormal range, and every operation on a subnormal is slow (below).
- **Summation order:** parallel or reordered sums give different roundings.

### What was measured

The prototype computed the power spectra of 2^20 samples of a test signal (two integer-phase triangle tones and noise from a linear congruential generator), 511 frames of 4,096 points, 1,047,039 values, and hashed the raw doubles:

- **Identical** (SHA-256 prefix EDDB28414F3D2326 in every case): the JIT build with its defaults on this machine (AVX-512), with `DOTNET_EnableHWIntrinsic=0`, `DOTNET_EnableAVX=0`, `DOTNET_EnableAVX512F=0`, `DOTNET_TieredCompilation=0` and `DOTNET_TC_QuickJitForLoops=0`; the NativeAOT build for x86-64-v2 and for x86-64-v3 (which may use FMA instructions); and the optimized scalar and `Vector128` transforms against the plain one.
- **What breaking a rule does,** against that baseline:

| Variant | Raw values that differ | Largest relative difference | Cells that differ at 1 dB | At 0.1 dB |
| --- | --- | --- | --- | --- |
| `Math.FusedMultiplyAdd` in the butterflies | 95.89 % | 1.6 × 10^-9 | 0 | 0 |
| Twiddles and window from `Math.Cos` instead of the polynomial table (2,980 of 4,096 entries differ in the last bits) | 99.54 % | 9.8 × 10^-9 | 0 | 0 |
| `Math.Log10` for the dB values instead of the own logarithm | (same powers) | | 0 | 0 |
| Input rounded to single precision (a stand-in for a float FFT) | 100 % | 0.22 | 1,038 | 10,513 |

- **Reading it:** a last-bit difference changes almost every raw value but, here, no quantized cell. It still can: a value within 10^-8 dB of a step boundary flips, and over the grids of all fixtures on six platforms a flip somewhere is a matter of time. So quantization alone is not the guarantee; identical arithmetic is. Single precision is not an option for the spectra.

### The rules

They go into [`CLAUDE.md`](../../CLAUDE.md) with the first pull request:

- **No fused multiply-add** in measurement code: no `Math.FusedMultiplyAdd`, no vector `FusedMultiplyAdd` or `MultiplyAddEstimate`.
- **No platform math library:** trigonometric tables come from a polynomial evaluated with + and * only (the prototype's Taylor series on the first octant, with symmetry), logarithms from the exponent bits and a series (the prototype's `Log10Det`). `Math.Sqrt` is allowed. **Own `Tan` and `Pow` too,** for the K-weighting derivation of decision 13 (`tan(π f0 / fs)`, `10^(G/20)` and `Vh^0.4996…`): `Tan` from the same sine and cosine polynomials with range reduction, `Pow` and `Exp` from the exponent bits and a polynomial. The derivation runs once per stream, so its speed does not matter; a hash test over the coefficients of every rate that the tests use holds it.
- **No `*Native` and no `*Estimate` API:** neither `ConvertToInt64Native`, `MaxNative`, `MinNative` and the other `*Native` methods, nor `ReciprocalEstimate`, `ReciprocalSqrtEstimate`, `MultiplyAddEstimate` and the other `*Estimate` ones: their results for NaN, out-of-range values and rounding are platform-defined (measured above). A test over the compiled `Encspect.Host` and `Core.Abstractions` assemblies' measurement namespace fails on a call of one, as `DecodingBoundaryTests` checks its boundary.
- **No BCL vectorized reductions:** no `TensorPrimitives`, and no `System.Linq` or other BCL sum, dot product, maximum or average over floating-point spans.
- **Fixed order:** every sum runs in an order that depends only on the data's length; channels are combined in channel order; parallel work (below) never changes it.
- **Vectors element-wise only:** `Vector128` (and `Vector256`, which runs as two 128-bit halves where 256 bits are not available) for lane-independent operations, never `Vector<T>`, never a horizontal sum; lanes are combined in scalar code in a fixed order.
- **No NaN and no huge value reaches the arithmetic:** non-finite inputs are counted and replaced with 0, and finite floats beyond 1,024 times full scale are clamped to that and counted, before anything else (a Float64 WAV holding 1e300 would give infinity and then NaN in the butterflies and filters).
- **Subnormals are flushed:** every recursive state (the K-weighting biquads, any later filter) is set to 0 where its magnitude is below 1e-30, at fixed stream positions (where `Position % 4096 == 0`) and at gaps and discontinuities, never at the end of a decoder's block, whose size would make the result depend on how the decoder cuts blocks (the chunking-independence test). Measured (second prototype, JIT with tiering off, the 48 kHz K-weighting in transposed direct form II, 20 million samples): zeros 134 ms (6.7 ns a sample); an impulse and then zeros **4,056 ms (203 ns a sample)**, because the states go subnormal after 4,517 samples (0.09 s at 48 kHz) and stay at ±4.9 × 10^-324 and ±2.6 × 10^-322 for good; the same with the flush every 4,096 samples 136 ms (6.8 ns), and with a flush every sample 140 ms. A review had measured 1,621 ms against 81 ms in another filter form; the effect is a factor of 20 to 30 either way, so a crafted file of one click and then silence would cost thirty times the time the work budget charges. 1e-30 is -600 dB, far below any figure. `MeasurementWorkTests` times the case "an impulse, then silence" against the case of zeros and fails on a ratio above 2.
- **Integers where exact:** peaks, sums for DC, clipping, silence and bit usage on integer samples are integer arithmetic.
- **Outputs on fixed grids:** figures are integers in fixed units (whole hertz, tenths of a dB), so no writer formats a double.
- **The kernels are compiled optimized:** each kernel method carries `[MethodImpl(MethodImplOptions.AggressiveOptimization)]`, so the JIT compiles it fully optimized at its first call, bypassing tiering. Otherwise the hash test could run the unoptimized tier-0 code for its short input while the real analysis, after tiering up, runs tier-1 code (and the JIT is free to choose different instructions in each). The attribute is ignored by NativeAOT, which compiles optimized anyway.

### How it is held

- `MeasurementDeterminismTests`: the raw spectra of a synthetic signal hash to a constant committed in the test, on every platform; the same for the K-weighting filter's output (including an impulse followed by silence, after the flush), the true-peak interpolation and the derived coefficients for each rate. A platform that differs fails this test before any golden. The kernels it runs are the ones the analysis runs, optimized (above).
- The `.measure.json` goldens (below) on all six platforms, and `check_aot.sh` with `--measure`.
- The vector paths are tested against the scalar ones with `DOTNET_EnableHWIntrinsic=0`, as the decoders' are ("Vector paths of the decoders" in [development.md](../development.md)).

### Rejected alternatives

- **Fixed-point FFT:** deterministic by construction, but 24- and 32-bit input needs 64-bit products with 128-bit intermediates or block scaling, which is more code and likely slower (**estimate**); the double path is shown deterministic where it was measured.
- **Tolerances instead of byte equality:** the goldens would compare grids within a tolerance and stop being literal; kept only as the fallback of decision 11 if an Arm platform turns out to differ for a reason no rule can remove.
- **Leaving raw spectra out of the goldens:** they are already left out (only quantized values are reported); the risk is in the quantized values, which must stay.

## Performance and budget

### Measured

- **Machine:** the build machine of the earlier steps (Intel Xeon at 2.80 GHz, 4 vCPUs, AVX-512, Linux 6.18, .NET 10.0.401), one pinned core (`taskset -c 1`), under the machine lock, load average 0.7 to 1.4; minimum of 7 rounds for the prototype, of 5 runs for the CLI.
- **The prototype, per sample of one channel:**

| Kernel | NativeAOT x86-64-v2 | NativeAOT x86-64-v3 | JIT (AVX-512) |
| --- | --- | --- | --- |
| FFT, plain first version (bounds checks, masked table), 4,096 points, hop 2,048 | 56.9 ns | 48.9 ns | 40.5 ns |
| FFT, optimized scalar, 2,048 / 4,096 / 8,192 points, hop half | 15.2 / 17.3 / 19.1 ns | 12.9 / 14.5 / 18.4 ns | 13.7 / 15.9 / 19.0 ns |
| FFT, `Vector128` butterflies, 2,048 / 4,096 / 8,192 points, hop half | 11.2 / 12.2 / 15.6 ns | 10.4 / 10.7 / 15.2 ns | 10.8 / 12.9 / 16.1 ns |
| FFT, `Vector128`, 4,096 points, hop whole | 6.1 ns | 5.4 ns | 6.5 ns |
| K-weighting (two biquads) and mean square | 4.6 ns | 4.4 ns | 4.8 ns |
| True peak, 4 × 12 taps, plain loop | 49.0 ns | 46.6 ns | 53.7 ns |
| True peak, the four phases in `Vector256` lanes | 23.1 ns | 12.5 ns | not run |
| Levels on integers (peak, sums, OR, clipping runs) | 2.0 ns | 2.3 ns | 2.2 ns |

  The JIT figures of the optimized FFT rows come from a run outside the machine lock, the rest of the JIT column from the first locked run; the CLI is released as NativeAOT, so its columns count.
- **The second prototype (written for the review), per sample of one channel,** the same machine, one pinned core under the machine lock (`flock -x`, load average 0.3 to 0.6), JIT with `DOTNET_TieredCompilation=0`, minimum of 7 rounds, a real FFT of N points through a complex FFT of N/2 (split step), double precision, Hann window, hop N/2, `Vector128` butterflies, no fused multiply-add. "Window, FFT and power" includes the window multiply, the bit reversal and the power accumulation; "frame counters" are those of step 4 of [Spectral cutoff](#spectral-cutoff) for the one spectrum they serve. The scalar column has no vectors.

| Points | Window, FFT and power, `Vector128` | Window, FFT and power, scalar | Frame counters (one spectrum) | Stereo: FFT + 1.5 counter sets | Weight in work units (ns / 0.6, rounded up) |
| --- | --- | --- | --- | --- | --- |
| 1,024 | 9.8 ns | not run | 5.1 ns | 17.4 ns | 29 |
| 2,048 | 10.4 ns | 13.4 ns | 2.4 ns | 14.0 ns | 24 |
| 4,096 | 11.2 ns | 14.5 ns | 1.6 ns | 13.6 ns | 23 |
| 8,192 | 14.6 ns | 17.8 ns | 1.1 ns | 16.2 ns | 27 |
| 16,384 | 15.1 ns | 19.4 ns | 0.7 ns | 16.2 ns | 27 |
| 32,768 | 16.5 ns | 20.8 ns | 0.7 to 1.3 ns | 17.5 ns | 30 |

  - "1.5 counter sets" is one set per channel plus one for the combined spectrum, shared by two channels. The first prototype read 12.2 ns at 4,096 points (NativeAOT x86-64-v2); the JIT reads within 10 % of it.
  - The cost does not grow with log2 N alone: 8,192 points cost 1.3 times 4,096 (14.6 against 11.2 ns), the step where the working set (twiddles, window, two arrays of N/2 doubles) stops fitting the first-level cache; from 8,192 to 32,768 it grows by 13 % (**unverified** as the cause; one machine).
  - The cost of a larger FFT at high rates is measured, not extrapolated: 16,384 points cost 16.2 ns against 13.6 at 4,096, 1.2 times; at 96 kHz (8,192 points) also 1.2 times. Per second of stereo audio that is 1.2 ms at 44.1 kHz, 3.1 ms at 96 kHz (2.6 times) and 6.2 ms at 192 kHz (5.2 times).
  - K-weighting in a plain loop (two biquads in transposed direct form II, the flush check, and the mean square) took 6.7 ns a sample here against 4.6 ns in the first prototype; the weights are set by the test from the built kernel, not from either.
- **The real decoder, same machine and build (NativeAOT x86-64-v2 of c517387):** a 300 s file of stereo 16-bit 44.1 kHz pink noise with a 440 Hz tone, FLAC `-5` (18.5 MB): analysis 0.132 s, `--verify` 0.390 s, so decoding costs **9.75 ns a sample of a channel**. The same audio as WAV (52.9 MB) analyzes in 0.061 s.

### Cost relative to decoding

**Estimates,** adding the kernels (the first prototype's NativeAOT figures, except the spectrum's, from the second prototype), for that 300 s stereo file (26.46 million samples of a channel):

| Measurements | Per sample of a channel | Added to the file's 0.39 s of `--verify` |
| --- | --- | --- |
| Spectrum (FFT, counters, grids) | about 14.5 ns | about 0.38 s |
| and levels | about 16.5 ns | about 0.44 s |
| and loudness and true peak (all) | about 44 ns | about 1.2 s |

- So the spectrum costs about 1.5 times FLAC's decoding, and everything about 4.5 times; against Monkey's Audio at insane or WavPack `-hh`, whose decoding costs 5 to 30 times FLAC's ([decoders.md](decoders.md)'s tables), measuring is a small addition.
- A 300 s stereo file is measured in about 1.6 s in all; a 24-bit 96 kHz file costs about 2.6 times per second of audio (twice the samples, a larger FFT).

### The work budget

- **Why a budget:** measurements cost per decoded sample, and decoding a crafted file amplifies bytes into samples (a 49-byte FLAC frame codes more than 2 MB of PCM). The decoders' budget bounds the samples, so the measurements are bounded too, but only by about four times the decoders' time, since they cost more per sample than the cheapest decoding.
- **(a) A count of their own, as large as the decoders', recommended (decision 5):** the measurer charges work units per block before it does the work, at weights per sample of a channel in the decoders' unit (about 0.6 ns):
  - **spectrum: by the FFT size,** 29, 24, 23, 27, 27 and 30 for 1,024, 2,048, 4,096, 8,192, 16,384 and 32,768 points (the table above: the cost per sample is not independent of N, and 8,192 points cost 1.3 times 4,096, so one weight for every size would be wrong);
  - 5 for the levels (4 in the first estimate; see Measured), 8 for loudness, 38 for true peak at 4 times, 30 at 2 times and 4 without oversampling (**estimate** from the kernels; a test sets them).
  - The charge is per sample of a measured channel, so a block of 32 channels costs 32 times; channels beyond the cap are not charged because they are not measured.
  - **A fixed charge per block and measured channel,** `StreamMeasurer.BlockUnitsPerChannel` (700 units, besides the per-sample weights), for every block that has samples to measure. A piece costs a fixed time (the scans of the silence and clipping state, the branches, the call into each measurement) that a block of 1 to 16 samples would otherwise cost without being charged; the smallest FLAC frame is 16 samples.
    - Measured with `StreamMeasurer.Write` on 16-bit stereo noise, one core, tiering off, best of 5. Before the charge, levels only: 0.75 ns per charged unit at blocks of 4,096 samples, 7.4 ns at 16 and 16.9 ns at 4; all measurements: 0.66, 1.35 and 2.53 ns.
    - With 500 units (the first try): levels 0.68, 0.94, 1.06, 0.64 and 0.14 ns per unit at blocks of 4,096, 64, 16, 4 and 1; all measurements 0.67, 0.75, 0.92, 1.00 and 0.34 ns. The bound is 1.2 ns (twice the decoders' 0.6 ns), and 1.06 left too little room, so the charge is 700 (1.1 % to 3.4 % more units at blocks of 4,096, for 1 to 2 channels).
    - `MeasurementWorkTests` times blocks of 1, 4 and 16 samples, for levels and for every measurement, for 1 and 2 channels, against the same bound of twice the reference.
  - The bound is the decoders' (see [decoders.md](decoders.md#how-the-host-counts-and-bounds-it)): the larger of 2^35 units and an allowance that each session adds for its own coded bytes (its decoder's `WorkPerInputByte` times the bytes of each unit it is handed), counted apart, so a stream of one coding does not earn the allowance of another's. Past it, measuring stops (`measure.limit`) and decoding and verification go on.
  - Worst case: at most the decoders' time again (about 21 s for a small crafted file, 1.2 s per MB beyond 16 MiB).
  - Legitimate files: an hour of CD audio is 317.5 million samples of a channel, 2.2 × 10^10 units for everything, under the floor of 2^35 (3.4 × 10^10), so it is measured in full at any size; an hour of 8 channels at 24 bits and 192 kHz (5.5 × 10^9 samples, 3.9 × 10^11 units) needs a file of 190 MB, and such a file is several GB.
- **(b) Shared with the decoders:** simpler, but turning measurement on would make some files stop decoding earlier, so whether a stream verifies would depend on whether it was measured.
- **(c) None:** the decoders' budget bounds samples, and measurement time is at most about four times the decoding time it follows. Acceptable, but a crafted file then costs up to about 90 s more instead of 21 s (**estimate**: 2^35 units at 16 a sample is 2.1 × 10^9 samples, at 43 ns each).
- **The floor of the charge,** as for decoders: after each block the measurer has charged at least its weights times the samples it measured; a measurement that forgets to charge is `measure.failed` in every test.
- **`MeasurementWorkTests`,** in the `ComplexityTests` collection like `DecoderWorkTests`: each measurement's time per unit at most twice the FLAC reference's, in the nightly run, for every FFT size and for the case "an impulse, then silence" (see [Determinism](#determinism)). In `Compare` (the spectrum, levels, loudness and true peak cases) each timed run lasts at least 0.15 s or 16 passes of the signal, whichever comes first (the 192 kHz true peak and the levels reach only about 0.1 s at 16 passes), since a run of a few milliseconds, as the levels' are, is decided by one scheduler pause or collection. `RunDoubles`, the impulse case and the levels-on-spectrum case still time single passes.

### Memory

Per measured stream, independent of its length and sized from the declared format before anything is allocated (**estimates** from the sizes; C measured channels, at most 32; N the FFT size):

- the overlap buffer: one frame of samples per channel in doubles (C × N × 8 B);
- FFT scratch, twiddles and window: 6 arrays of the frame size in doubles (48 N B, shared);
- average spectra: (C + 1) × (N/2 + 1) doubles;
- the frame counters of the cutoff: (C + 1) × 512 × 72 × 2 counters of 4 B, 295 KB each (the combined spectrum and each channel);
- the spectrogram's cells in single precision (2 MiB) and the kept bytes (512 KiB);
- the waveform (1,024 columns × C × 2 × 2 B);
- the loudness histograms (10,000 bins × 16 B, twice: 320 KB), the 1,024-point short-term series and the true-peak filter state;

| Stream | Total |
| --- | --- |
| 2 channels, 4,096 points (CD) | 4.0 MiB |
| 6 channels, 8,192 points (5.1 at 96 kHz) | 5.8 MiB |
| 8 channels, 4,096 points | 6.0 MiB |
| 8 channels, 32,768 points (8 channels at 384 kHz) | 10.0 MiB |
| 32 channels (the cap), 32,768 points | 25.9 MiB |

Under 6 MiB holds only for up to 8 channels at 4,096 points; 32,768 points need about 7.5 MiB without the frame counters. The report keeps the figures, the 512-row spectra and the grids: under 1 MiB per stream.

- **A bound per analysis:** at most 64 MiB of measurement state; a stream's state is sized from its format when its output is declared and reserved from that bound, so two streams of the largest size fit and a third is not measured (`measure.streams-limited`); a stream whose own size is above the bound cannot occur at 32 channels (26 MiB). Decoded streams of one file are few today (Matroska's later routes may bring more).
- **A bound per stream on channels:** 32 (see [Channels, rates, widths and DSD](#channels-rates-widths-and-dsd)); the format's channel count, which a header can set to 65,535, never sizes an allocation.
- `MemoryTests`: a long stream measured, heap read from inside the last `Write`, growth per further block bounded, as `DecodingManyFlacFramesHoldsNothingPerFrame` does for decoders; a WAV that declares 65,535 channels stays within the bound.
- No `ArrayPool<T>.Shared`, for the reason [decoders.md](decoders.md) gives.

### Cancellation and the exception boundary

- **Cancellation:** the measurer checks the analysis's token every 64 KiB samples of a channel and at every block. When it is canceled, the measurer stops working and returns, and **remembers that it stopped**; the decoder's next check of its own token (linked to the analysis's) throws, as [decoders.md](decoders.md)'s contract has it. So the sink never throws, and the latency is at most one block (a WavPack set of up to 2^24 samples, measured in chunks with the check inside).
- **The last block.** A cancel that arrives while the last block is measured, with no later check by the decoder, would end the decode normally and leave a record that says `Complete` over figures cut short. So: a measurer that stopped on the token ends with status `Stopped`, never `Complete`, whatever the decoder does next; and at the end, before the host attaches any record, it checks the token once more and, if it is canceled, throws `OperationCanceledException` from the host's own boundary (not from the sink), as it does for every cancel of the analysis.
- **Stop:** `DecodeOptions.Stop` ends decoding, so the measurements end with status `Stopped`, covering what was decoded.
- **Exceptions:** the measurer catches every exception of its own code. An `OperationCanceledException` from the analysis's token cannot arise (it never throws on cancellation), so any exception is a bug: `measure.failed` (error), the stream's measurements are dropped, measuring of that stream stops, decoding goes on. Measurement code throws nothing on purpose: malformed PCM does not exist at this level (every bit pattern is a sample), non-finite floats are counted and large ones clamped.
- `OutOfMemoryException` passes through, as everywhere in the host.

### Streaming

- Nothing is loaded whole: the measurer sees blocks in stream order and keeps one frame of overlap.
- The PCM route of WAV and AIFF reads the data chunk in slices through `ByteReader`, as the other parsers read frames.

### Parallel decoding and the GUI

- [parallel-decoding.md](parallel-decoding.md) (approved, deferred by the owner on 2026-10-26 in favor of new formats and deeper analysis such as this) calls the sink in the commit, on the analysis thread, in stream order. The measurer would then add to the serial part: about 14 to 44 ns a sample of a channel next to commits of a few nanoseconds, which would eat most of the gain for WavPack (whose serial share is already 12 to 25 %).
- **So:** with parallel decoding, the measurer runs on a thread of its own that takes copied blocks from a bounded queue and processes them in stream order, with back-pressure on the commit when the queue is full. The queue is **bounded in samples, not in blocks**: at most 2^21 sample values (channels × samples; 8 MiB as 32-bit values, 16 MiB as doubles), in chunks of whole sample frames, so a block of a WavPack set of 2^24 samples or of many channels is split on the way in instead of copied whole (two blocks of the largest size would be 2 × 64 MiB of copies, **estimate**). The copy costs about 1 ns a sample (**estimate**); the result is the same bits, since the order of every operation is unchanged. The channels of a block can be transformed on several threads, with the combined sums still added in channel order.
- Without parallel decoding, the measurer runs inline in the sink, which is simplest and what step 1 builds.
- The GUI's folder view decodes only after its analysis, so its parallelism is untouched; a decode in the detail window takes the degree [parallel-decoding.md](parallel-decoding.md)'s decision 2 gives, plus the measurer's thread.

## Verification

### Synthetic fixtures

Hand-built with the standard library (`make_measurement_fixtures.py`), regenerated and compared in CI, as FLAC files (`flac` 1.5.0 in CI, the decoder route) in step 1, and as WAV files too once the PCM route exists (step 3; see [Rollout](#rollout)), each with a manifest from an independent model (`measurement_model.py`: its own DFT and filters, written from the specifications, not from the C# code):

- integer-phase sines at bin centers and between bins, at known levels;
- a logarithmic sweep, for the spectrogram's columns and rows;
- noise band-limited exactly at 11, 16, 19 and 20.5 kHz, as sums of sines with fixed random phases at bin centers, at 44.1 kHz (the 16 kHz one also at 48 kHz); the same with TPDF dither, and quiet (-30, -45 and -60 dB, which the lossy-derived table shows go from found to hidden);
- natural rolloff (cascaded biquads: one, two and four sections), which must give no cutoff;
- mixed content (part band-limited, part not), which must give no cutoff, and a band-limited passage followed by digital silence, which must give one;
- clipping runs of 1, 2, 3 and 100 samples at both extremes, in integers and floats;
- DC offsets of known size; leading, trailing and inner digital silence; **silence after an impulse** (the subnormal case of [Determinism](#determinism), at 48 kHz and at 44.1 kHz);
- 16-bit audio padded to 24 bits, and floats that hold 16-bit values;
- true-peak overs: a sine at a quarter of the sample rate with a phase of 45°, whose samples peak at -3.01 dB of its true peak;
- 5.1 with an LFE that must not set the cutoff, and 7.1 with a rear pair (weight 1.0) against the same signal in a 5.1 with a surround pair (1.41); mono and stereo without a layout, and 5.0 without one (loudness `NotPossible`);
- 32-bit integers; floats with NaN and infinities; **floats of 1e300** (clamped, counted, no NaN in any figure); 192 kHz; **rates of 2 kHz, 8 kHz and 0 Hz**; a stream shorter than one frame; a stream longer than 1,024 hops, so columns merge;
- **many channels:** a WAV that declares 65,535 channels with a short data chunk (measured as 32, `measure.channels-limited`, within the memory bound), and one of 33 channels;
- **gaps:** a FLAC stream with frames removed (the router's `FollowsGap`), a WAV-sized stream whose positions jump, and a jump of 2^40 samples (the grid advances by arithmetic); the expected `Samples`, `LostSamples` and `Gaps`, columns without data, and no frame, gating block or run across the gap;
- **format change:** a scripted decoder (as `DecodeRouteTests` has) that writes a block with another channel count or sample format after `DeclareOutput`: status `FormatChanged`, `measure.format-changed`, the figures up to the change, verification unchanged; and a TrueHD stream whose channel count changes between access units, which must keep giving `decode.frame-invalid` for the unit and a gap in the measurements, not `FormatChanged` (it holds the guard above);
- Expected: exact for the integer figures, within a stated tolerance for spectral figures (bin width for frequencies, 0.1 dB for levels) against the model, and exact against the golden.

### Lossless files from lossy encodes

`make_external_measurement_fixtures.py` encodes a pinned input (generated, a few seconds of stereo pink noise with a tone, at a level that keeps the FLAC files small) with pinned tools, decodes each with the encoder's own decoder where it has one, and commits the FLAC files (about 4 s each, a few MB in all, **estimate**). The manifest records the encoder's stated lowpass: LAME's tag Lowpass and the transition band its `--verbose` output prints; for oggenc and FFmpeg's encoders, the values their sources give (read and cited in that pull request; **unverified** here).

The second prototype's runs on 30 s inputs are the table under [Spectral cutoff](#spectral-cutoff) (LAME 3.100, vorbis-tools 1.4.2, FFmpeg 6.1.1, 16-bit quantization). The 4 s fixtures have about a seventh of the frames, so the tests assert the thresholds, not the frame counts.

- These are the prototype's runs on throwaway files; the articles may state them only once committed fixtures reproduce them, worded as "in Encspect's test files, LAME 3.100 at `-b 128` and 44.1 kHz leaves a spectral cutoff inside the transition band it prints; the analyzer does not name an encoder from a cutoff".
- The tests assert, per fixture, the cutoff within the stated band (LAME) or within a tolerance of the manifest's value, and "none found" where the encoder applies no lowpass.

### Cross-checks

Black-box, in a CI job on Ubuntu 26.04 (`crosscheck_measurement_fixtures.py`), with each tool's version asserted (`tool_versions.py`):

- **libebur128 as a tool,** not only its expected values: built from the pinned source (MIT; `COPYING` read) with a driver of about 60 lines that reads float PCM and prints the integrated loudness, the loudness range, the maximum momentary and short-term loudness, and the sample and true peak, with an explicit channel map. Its source is neither committed nor followed; it is a program the job runs, as `mp3guessenc` is. It carries the 7.1, 6.1 and height layouts, where FFmpeg's weights differ from Table 4 (see [Loudness and loudness range](#loudness-and-loudness-range)), and every rate.
- **FFmpeg `ebur128`** (`peak=true+sample`): integrated loudness, loudness range, sample and true peak, within EBU Tech 3341's and 3342's tolerances (±0.1 LU, ±1 LU) on mono, stereo, 3.0, 5.0, 5.1 and quadraphonic. **True peak:** Tech 3341 gives +0.2/-0.4 dBTP for its signals 15 to 23 (read), but FFmpeg 6.1.1's resampler-based true peak read 0.6 dB over the Annex 2 filter on a quarter-rate sine (see [True peak](#true-peak)), so against FFmpeg the check allows +0.7/-0.1 dB of our figure and the synthetic overs are asserted against the expected values with Tech 3341's tolerance. Both are re-measured with the CI's FFmpeg.
- **FFmpeg `astats`:** peak level, RMS level, DC offset, and its "Bit depth" (bits used), against the levels.
- **sox `stats`** where the package is installed (**unverified** in the CI image): the same figures from a second tool;
- **sox `spectrogram`** and FFmpeg `showspectrumpic`: pictures for a person's review of the synthetic sweeps, not asserted;
- **the EBU loudness test set** (Tech 3341 and 3342 cases) and **libebur128's test expectations** (MIT): fetched at pinned SHA-256 and never committed, as the ISO conformance streams are, since the set's readme allows its use "only for technical testing purposes"; the expected values of each case come from the EBU documents (Tech 3341's Table 1 and Tech 3342's cases, read).
- **The decoded samples of WAV, AIFF and Wave64** against FFmpeg's MD5 (see [WAV, Wave64 and AIFF: a PCM decoder](#wav-wave64-and-aiff-a-pcm-decoder)).
- Differences fail the job until explained, as in every cross-check.

### Tests

- `MeasurementFixtureTests`: every measured fixture against its manifest, and a small `<name>.measure.json` golden of what measuring adds (the measurements with the grids replaced by their SHA-256), rewritten with `ENCSPECT_UPDATE_GOLDEN=1`, as the `.decode.json` goldens are; the tree must equal the one without measuring.
- **Chunking independence:** the same audio as FLAC at two block sizes, as WavPack, as Monkey's Audio and, from step 3, as WAV gives identical measurements (the figures and the grids' hashes), since the measurer must not depend on how the decoder cuts blocks (a FFT frame spanning two blocks, a gating block, a true-peak window).
- **Measuring changes nothing else:** verification and every `decode.*` finding are equal with and without `--measure` on every decoded fixture, and also with the measurer's budget lowered so that `measure.limit` fires first.
- `MeasurementDeterminismTests` (above), `MeasurementWorkTests` (above), `MemoryTests` (above).
- **CSV:** a test writes a measured file whose peaks and loudness are negative and reads the row back, expecting `-0.3` and not `'-0.3`, and one whose title starts with `=`, expecting the guard.
- **The decoder invariant of the GUI:** every stream of a fixture of a registered decoder ID has a `Verification` in a default analysis (see [GUI](#gui)).
- Description and topic tests over the measurements; `FindingCoverageTests` for every `measure.*` code.
- Cancellation: a cancel inside a large WavPack set and inside a long WAV data chunk ends the analysis promptly; Stop ends measuring with status `Stopped`; a cancel in the last block never leaves `Complete`.
- `CorruptFiles` and the fuzzer analyze with `--measure` and lowered `MaxWork` for both budgets, and fail on `measure.failed`.
- **`check_aot.sh` with `--measure`:** the script's reports are about 870 MB already, and the measurements add the grids' hashes and spectra to each, and the time of the measurer (about 4.5 times the decoding's for everything) on top of the verification's; the first implementation pull request times the script with and without `--measure` and decides whether it measures every fixture or the measured ones only.
- The vector paths run again with `DOTNET_EnableHWIntrinsic=0` in the `rest` shard.
- GUI: headless tests of the panels, `CapitalizationTests` for their labels.
- A milestone review of step 1 by an independent agent, as [CLAUDE.md](../../CLAUDE.md) requires.

## Rollout

Each step is its own pull request, with fixtures, goldens, articles and documentation ([`docs/cli.md`](../cli.md), [`docs/gui.md`](../gui.md), [`docs/development.md`](../development.md)):

1. **Framework and spectrum:** `DecodeOptions.Measure`, `MeasureOptions`, `MeasurementKinds`, the sink's fan-out, `StreamMeasurements` attached to every session and its writers (text, JSON, CSV with the numeric-field exemption), `--measure`, `--measure-grids`, `--hide measurements`; the deterministic kernel (tables, logarithm, `Tan`, `Pow`, FFT, window), the average spectrum, the spectral cutoff with its frame counters, the spectrogram and waveform grids; gaps, format changes and the 32-channel cap; the budget, the memory bound, the boundary, the findings; the determinism, work, memory, fixture and fuzz tests; the synthetic and lossy-derived fixtures **as FLAC files only**; the articles `measurements`, `spectrogram`, `spectral-cutoff` and the updates to `lowpass`, `coded-bandwidth`, `verification`, `bwf-broadcast-extension` and `replaygain`; the [`CLAUDE.md`](../../CLAUDE.md) rules; [decoders.md](decoders.md)'s section renamed.
   - **Why FLAC only:** fixtures as WAV files would go "through the PCM route", which arrives with step 3. Step 1 measures the streams that have decoders (FLAC, and the WavPack, Monkey's Audio and TrueHD fixtures the chunking test needs); the WAV twins of the synthetic fixtures are added in step 3 with the route, and its goldens.
   - **The alternative** is to move the PCM route (and decision 15's `Verification` for PCM streams) into step 1, so that WAV fixtures are measured from the start; it makes step 1 larger (a decoder, a descriptor, three parsers' goldens). Decision 1 covers it.
2. **Levels:** peak, RMS, DC offset, clipping runs, digital silence, bit-depth usage, with their articles and cross-checks (`astats`). Built; see [As built: step 2](#as-built-step-2).
3. **The PCM route** (built; see [As built: step 3](#as-built-step-3)): the `pcm` decoder in the WAV project, `PcmCoding` and `DecodeSetup.Pcm`; the WAV, Wave64 and AIFF parsers start the session and hand their data chunks; the `verification` in the model, with the writers' and `VerificationText`'s filter, the router's rule that a checksum-free decoder opens only with `Measure` or `Output`, and the button still requiring a declared checksum; the decode goldens of those fixtures change; the WAV twins of the synthetic fixtures; the FFmpeg MD5 cross-check; `DecoderWorkTests` and the decoder-list test.
4. **GUI panels:** Waveform, Spectrogram and Spectrum in the detail window, the decode command and everything its rename touches (decision 8, [GUI](#gui)), the captions before decoding. Built; see [As built: step 4](#as-built-step-4).
5. **Loudness and true peak:** K-weighting at every rate from 8 kHz, gating, loudness range, maxima, the loudness series, true peak; the EBU set, libebur128 and FFmpeg cross-checks; the Loudness panel. Built; see [As built: step 5](#as-built-step-5).
6. **Later, each its own change:** the measurer on its own thread with parallel decoding (deferred with it); mid/side spectra and spectral holes; the bandwidth figure for upsampled content; a cutoff for mixed content from the frame counters; for the levels, a minimum length for the stretches that count as silence and clipping at the extremes of the bits in use (16-bit audio padded to 24 bits tops out at 0x7FFF00, so only its negative runs count today), designed in [Step 6: silence stretches and clipping at the bits in use](#step-6-silence-stretches-and-clipping-at-the-bits-in-use); the spectral items drafted in [Step 7](#step-7-spectral-bandwidth-partial-cutoff-midside-spectra-and-spectral-holes); the TTA decoder (clean-room), which then needs nothing here.

- **[plan.md](../plan.md), with step 1** ([`docs/plan.md`](../plan.md)): the architecture diagram's arrow `Host -.-> GUI` labeled "decoded PCM for waveform, spectrogram" becomes "measurements of the decoded audio" (the PCM stays in the host; the GUI receives figures and grids); the Decoding row of "Decisions so far" (line 38) names the measurements; the GUI list's "Waveform and spectrogram panels that need decoded audio" (line 804) becomes the Waveform, Spectrogram, Spectrum and Loudness panels drawn from a decode, with the caption for formats without a decoder; "Later" loses "Decoders for waveform and spectrogram, format by format" in its present wording (it becomes the lossy decoders that the measurements wait for) and gains nothing else.
- **Why this order:** step 1 carries the use case and every risk (determinism, cost, wording), so it is reviewed first; steps 2 and 3 widen what is measured at little risk; the GUI follows once the data are settled, so its panels are drawn from a stable model; loudness and true peak have their own references and come once the framework is proven.
- **Alternative:** the GUI panels right after step 1, so users see the spectrogram sooner, before WAV files are measured. Decision 1.

## Decisions

The project lead approved the recommendation of each decision below on 2026-10-26: 1(a), 2(a), 3(a), 4(a), 5(a), 6(a), 7(a), 8(a), 9(a), 10(a), 11(a), 12(a), 13(a), 14(a), 15(a), 16(b), 17(a), 18(a) and 19(a). The options are kept for the record.

Each has its options and a recommendation; 15 to 19 are new with the revision.

1. **The first step's scope.**
   - (a) Framework, average spectrum, spectral cutoff and the grids, on the streams that have decoders, with FLAC fixtures (the rollout above).
   - (b) As (a) with the levels, which are cheap and exact.
   - (c) The framework with the levels only, the spectrum second.
   - (d) As (a) with the PCM route moved into step 1, so that WAV fixtures are measured from the start.
   - **Recommendation: (a).** It is the prime use case and carries the risks; (b) is acceptable if the pull request stays reviewable; (d) adds a decoder, a descriptor and three parsers' goldens to the riskiest step.
2. **The name.**
   - (a) "Measurements": `DecodeOptions.Measure`, `StreamInfo.Measurements`, `MeasurementKinds`, `--measure`, `measure.*` codes, the `measurements` article, the group "levels"; [decoders.md](decoders.md#measurements-of-the-decoded-audio)'s "host-side PCM analyses" renamed.
   - (b) "PCM analysis": `--pcm-analysis`, `StreamInfo.PcmAnalysis`.
   - **Recommendation: (a).** "Analysis" already names the whole report (`Analyzer`, `AnalysisOptions`), so a second "analysis" would blur one concept into two; "levels" avoids "statistics", which names `NodeKind.Statistics` and `--hide statistics`.
3. **Does measuring imply verification?**
   - (a) Yes: one decode pass, the checksums compared as with `--verify`.
   - (b) No: a decoder option to skip the checksums while measuring.
   - **Recommendation: (a).** No contract change, and the verdict comes almost free.
4. **The PCM route for WAV, Wave64 and AIFF.**
   - (a) A `pcm` decoder in the WAV project, by codec ID for every container of PCM, with a neutral `PcmCoding` descriptor in `Core.Abstractions` carried by `DecodeSetup.Pcm`.
   - (b) The host reads the samples.
   - (c) No measurements for PCM files.
   - **Recommendation: (a)** (see [WAV, Wave64 and AIFF: a PCM decoder](#wav-wave64-and-aiff-a-pcm-decoder)).
5. **The budget.**
   - (a) A count of its own, as large as the decoders', `measure.limit` stopping only the measurements, the spectrum's weight by FFT size.
   - (b) Shared with the decoders.
   - (c) None beyond the decoders'.
   - **Recommendation: (a).** Verification never depends on whether a file was measured, and the worst case stays within twice today's.
6. **Findings.**
   - (a) None about the audio but `measure.non-finite-samples` (warning); the host's `measure.limit`, `measure.failed`, `measure.streams-limited`, `measure.channels-limited` and `measure.format-changed`.
   - (b) Also infos for a found cutoff, clipping runs or unused low bits.
   - **Recommendation: (a).** Figures are not verdicts, and an info through `--fail-on info` would act as one.
7. **Grids in JSON.**
   - (a) Only with `--measure-grids`, as base64 bytes; the default JSON has the figures and the 512-row spectra.
   - (b) Always.
   - (c) Never; the GUI reads them from the library.
   - **Recommendation: (a).** A grid is 683 KiB of base64 per stream, too much for every report, and other programs that read the JSON need a way to get it.
8. **The GUI's decode command.**
   - (a) One command that decodes, verifies and measures, labeled "Decode Audio", replacing "Verify Audio", enabled while a stream's `Verification.Decoding` is `NotRequested` (decision 15 makes that true of PCM streams), with the captions of [GUI](#gui) and the rename list there.
   - (b) Keep "Verify Audio" as the label and let it measure too.
   - (c) Decode automatically in the detail window for files under a size (say 200 MB).
   - **Recommendation: (a).** One decode, one command, and a label that is true for a WAV file, which has nothing to verify; (c) contradicts [decoders.md](decoders.md)'s decision to keep decoding off everywhere and would decode while the user only browses.
9. **The FFT's source.**
   - (a) Written in-house from the literature (radix-2, real split).
   - (b) Following KISS FFT or PocketFFT (BSD-3-Clause), with the notice.
   - **Recommendation: (a)** (see [FFT](#fft)).
10. **Frame size and hop.**
    - (a) The size by sample rate (the smallest power of two that is at least 0.085 s of samples, from 1,024 to 32,768 points; 4,096 at 44.1 and 48 kHz), hop half a frame.
    - (b) 4,096 points at every rate, hop half.
    - (c) As (a) with a whole-frame hop, at half the cost.
    - **Recommendation: (a).** The same time and frequency resolution at every common rate, for about 1.2 times the cost of 4,096 points at 96 and 192 kHz (measured, see [Measured](#measured)).
11. **If an Arm platform's spectra differ.**
    - (a) Find the operation and fix it under the rules (the expected case: a missed FMA or a library call).
    - (b) Compare grids within a tolerance in the goldens.
    - **Recommendation: (a)**, with (b) decided only then, for the one platform and with the cause named.
12. **TTA.**
    - (a) Out of these steps; its clean-room decoder stays under "Later" and is measured when it lands.
    - (b) Its decoder as a step of this rollout.
    - **Recommendation: (a).** It is a decoder's work with its own clean-room split, and the TTA use case is small next to FLAC and WAV.
13. **K-weighting at rates other than 48 kHz.**
    - (a) Derive the coefficients as libebur128 does (MIT), with its parameters and its notice: `scripts/release/licenses/libebur128.txt` (its `COPYING`, MIT, Copyright (c) 2011 Jan Kokemüller), fetched and checked by `make_notices.py` at a pinned SHA-256 as libmpcdec's are, a row in [`THIRD-PARTY-NOTICES.md`](../../THIRD-PARTY-NOTICES.md)'s table and its section, and the notice in the source file.
    - (b) Derive them from the Recommendation alone: BS.1770-5 Annex 1 says other rates "should be chosen to provide the same frequency response that the specified filter provides at 48 kHz", and inverting the bilinear transform of its Tables 1 and 2 recovers the analog parameters (the second prototype reproduces libebur128's to 11 to 14 digits), which are then re-applied at the other rate. No implementation is followed, so no notice is needed.
    - **Recommendation: (a)**, as the most cross-checked derivation, with the notice, as the owner asked for; (b) is the choice if the notice is to be avoided, with libebur128 as the black-box cross-check either way. Both use the Recommendation's own coefficients at 48 kHz and the own `Tan` and `Pow` of [Determinism](#determinism).
    - **Decided in 0.4 (the lead, 2026-11-23): (a)'s parameters with the highpass's passband gain restored to the 48 kHz filter's**, which BS.1770-5's "same frequency response" asks and neither libebur128 nor FFmpeg does: at 8 to 16 kHz their loudness reads 0.1 to 0.25 LU above, and at 96 and 192 kHz 0.02 to 0.03 LU below, what the derived filter gives (the offsets are in the K-weighting paragraph above). The loudness cross-check pins each rate's offset against both tools (`LOUDNESS_RATE_OFFSET_LU` in `crosscheck_measurement_fixtures.py`) instead of loosening its tolerance. 48 kHz is unchanged. Largest remaining differences in the cross-check after the offsets (libebur128 v1.2.6, FFmpeg 6.1.1, 2026-11-23): 0.08 LU (libebur128 integrated), 0.07 (maximum momentary), 0.05 (maximum short-term, FFmpeg integrated), all within the 0.1 LU tolerance; the rest is the warping of the two sections, which differs per signal frequency.
14. **Dynamic range.**
    - (a) EBU loudness range only.
    - (b) Also the "DR" value of the Pleasurize Music Foundation's meter.
    - **Recommendation: (a).** No open specification of (b) was found.
15. **How a PCM stream states its decoding status** (without a `Verification`, which PCM streams have not today, "Decode Audio" would stay disabled for WAV, AIFF and Wave64, and the GUI could not tell a decodable stream with nothing to verify from one that is not decoded).
    - (a) The PCM parsers start the `pcm` session in every analysis and finish it with no checksums, so the model carries `Verification { Decoding, Checksums: [] }`; the text and JSON writers and `VerificationText` leave a verification with no declared checksum out, so reports and `.report.json` goldens do not change; a decoder that declares no checksum is opened only when `Measure` or `Output` is set, so `--verify` alone reads no PCM; in step 3 the button still requires a declared checksum (see [GUI](#gui)).
    - (a2) As (a) with the JSON writing the object (`decoding`, `decodedSamples`, empty `checksums`) and `--verify` decoding PCM to compare nothing: it changes the documented JSON contract (`ReportJsonWriter.cs` lines 14 and 15, [cli.md](../cli.md) "verification is written for a stream of a coding that stores checksums"), every WAV, AIFF and Wave64 golden, and the I/O of folder runs and `check_aot.sh`.
    - (b) A new field on `StreamInfo` for the decoding status of streams that have a decoder.
    - (c) The GUI treats a missing `Verification` of a PCM format as decodable, by a list of format names.
    - **Recommendation: (a).** It reuses the one status mechanism (TTA's parser already starts a session only to finish it with its tallies), needs no second source of truth for `DecodeStatus`, leaves the enabling expression as it is and changes no report. (a2) is (a) without the two guards; (b) duplicates the status next to `Verification` and every parser would still have to fill it; (c) puts parser knowledge in the GUI, which the plan keeps out. A stream that a container does not hand to a codec parser has no session under any option, and the GUI says only that its audio is not decoded here.
16. **Do A-law and mu-law count as `IsLossy`?** (`DecodeSetup.IsLossy` puts "(lossy stream)" after the measured duration.)
    - (a) Yes: companded 8-bit audio is a lossy coding of the signal, and measurements of it describe a coarser signal than the original.
    - (b) No: the stream stores its samples as they are, and the flag means that the audio a checksum vouches for is a lossy coding's output.
    - **Recommendation: (b).** (a) would change the meaning `StreamVerification.IsLossy` has in [decoders.md](decoders.md) (a WavPack hybrid file without its correction file); the article on companding explains why such a recording has a high noise floor and a low bit depth.
17. **`--hide measurements` in JSON.**
    - (a) It leaves `measurements` out of the JSON too, as `--hide` leaves sections out of text and JSON ([docs/cli.md](../cli.md)).
    - (b) Text only; measured JSON always has them.
    - **Recommendation: (a)**, for one rule; `--measure-grids` still decides the grids.
18. **Loudness when channel positions are not stated** (`ChannelLayout` null, or a `Discrete` channel).
    - (a) One channel and two channels get weight 1.0; three or more are `NotPossible`.
    - (b) Assume the WAVE channel mask's order (front left, front right, front center, LFE, back left, back right, …) from the channel count.
    - (c) Always weight 1.0.
    - **Recommendation: (a).** A weight would be a guess for (b) and (c), and BS.1770 weights by position.
19. **How many channels are measured.**
    - (a) At most 32, `measure.channels-limited` above.
    - (b) No cap beyond the memory bound.
    - (c) At most 8.
    - **Recommendation: (a).** 32 channels cost 26 MiB at the largest FFT size and cover every layout the project reads (22.2 has 24); a header may declare 65,535.

## Unverified claims and estimates

- The costs of the full measurer, the per-stream memory, the JSON sizes and the work weights are sums of the prototypes' kernels and the sizes of the arrays, not measurements of a built measurer. The weights by FFT size and the frame counters' cost are the second prototype's, JIT with tiering off; the other kernels' are the first prototype's, NativeAOT.
- The prototypes' FFT and timings ran on one x64 machine. Arm64, macOS and Windows were not measured: neither their speed nor whether their spectra are bit-identical. Whether .NET's Arm64 JIT ever contracts a multiply and an add on its own is **unverified**; so is whether `Math.Cos` and `Math.Log10` differ between the platforms' libraries (the design avoids them either way), and how the `*Native` and `Max` forms behave on Arm. The C# and CLI statements about intermediate precision are quoted from memory.
- **The cutoff method** was measured on synthetic inputs only: 34 files of pink noise, white and brown noise, and their lossy decodes and filters. No music was among them, so the 2 kHz search start, the 25 dB threshold (3.1 dB above the natural rolloff, 8.5 dB below the weakest lossy case), the behavior on sparse spectra (a solo instrument) and on bass-heavy recordings, and the mixed-content limit are **unverified** on real recordings; the fixtures and a set of real files set them in the first pull request. The true-peak skipping and the row counters at 32 channels are designed, not prototyped.
- The lowpass of oggenc and FFmpeg's encoders was measured, not read from their sources.
- **Read for this revision:** BS.1770-5 (Annexes 1 to 3, equations, Tables 1 to 5), EBU R 128, Tech 3341 (Table 1, 2.6) and Tech 3342 (3.1 and the reference code), libebur128's `ebur128.c` and `ebur128.h` (the filter parameters, the channel map, the weights, the histogram, the oversampling factors) and the `colormaps.py` header of BIDS/colormap. **Still unread or unverified:** earlier revisions of BS.1770; the azimuth of the wide channels in ISO/IEC 23091-3; the G.711 scaling to 16 bits and the placement of valid bits in WAVEFORMATEXTENSIBLE and AIFF; the 2× true-peak filter (the Annex gives none); FFmpeg 8's weights and true peak; the CI image's sox; the DR meter's specification.
- The 24-bit noise floor per bin and Hann's leakage at 1 kHz from an edge are worked out from formulas.
- Bounds computed rather than measured: the loudest block (+19 LUFS for 24 channels, about +11 for 5.0), the gate-bin error 4.34 p LU, the channel-count memory of a 65,535-channel header, the two 64 MiB copies of the parallel queue.

## Sources

- The code at c517387: `Pcm.cs`, `DecodeContext.cs`, `DecodeSetup.cs`, `StreamInfo.cs`, `CategorySeries.cs`, `StreamVerification.cs`, the host's `DecodeSession`, `DecodeRun`, `DecodeOptions`, `AnalysisOptions`, `ParserRouter`, `VerificationText`, `ReportCsvWriter`, the four decoders' `DeclareOutput` calls (TrueHD's `Decoding/StreamDecoder.cs`), the WAV (`DataChunks.cs`, `Chunks.cs`'s `bext` reading, `FormatTags.cs`), AIFF (`AifcTypes.cs`) and TTA parsers, the topic [`lowpass.md`](../../src/Encspect.Host/Topics/lowpass.md), and the GUI's `GraphView`, `DetailViewModel`, `DetailWindow.axaml(.cs)`, `CapitalizationTests` and `VerifyAudioTests`.
- [decoders.md](decoders.md), [parallel-decoding.md](parallel-decoding.md), [coding-graphs.md](coding-graphs.md), the [plan](../plan.md), [cli.md](../cli.md), [gui.md](../gui.md), [development.md](../development.md).
- ITU-R BS.1770-5 (11/2023), "Algorithms to measure audio programme loudness and true-peak audio level", Annex 1 (K-weighting, Tables 1 to 3, gating, equations 1 to 7), Annex 2 (true peak, the 48-tap filter) and Annex 3 (Tables 4 and 5, position weights), read from itu.int on 2026-10-26.
- EBU R 128, EBU Tech 3341 (loudness metering, "EBU Mode": Table 1 tolerances, 2.6 true peak) and Tech 3342 (2023: loudness range, 3.1 and the reference code), read from tech.ebu.ch on 2026-10-26; the EBU loudness test set itself was not read.
- libebur128 (Jan Kokemüller, MIT): `ebur128/ebur128.c`, `ebur128.h` and `COPYING` of the master branch, read on 2026-10-26.
- BIDS/colormap `colormaps.py` (Nathaniel J. Smith, Stefan van der Walt and Eric Firing; the header releases it under CC0), read on 2026-10-26.
- J. W. Cooley and J. W. Tukey, "An algorithm for the machine calculation of complex Fourier series", Mathematics of Computation 19 (1965).
- H. V. Sorensen, D. L. Jones, M. T. Heideman and C. S. Burrus, "Real-valued fast Fourier transform algorithms", IEEE Transactions on Acoustics, Speech, and Signal Processing 35(6) (1987).
- F. J. Harris, "On the use of windows for harmonic analysis with the discrete Fourier transform", Proceedings of the IEEE 66(1) (1978).
- P. D. Welch, "The use of fast Fourier transform for the estimation of power spectra", IEEE Transactions on Audio and Electroacoustics 15(2) (1967).
- G. Heinzel, A. Rüdiger and R. Schilling, "Spectrum and spectral density estimation by the Discrete Fourier transform (DFT)", Max-Planck-Institut für Gravitationsphysik (2002).
- License texts read on 2026-10-26: KISS FFT (`COPYING`, `LICENSES/BSD-3-Clause`), PocketFFT (`LICENSE.md`), PFFFT (`LICENSE.txt` of marton78/pffft), muFFT (`COPYING`), Math.NET Numerics (`LICENSE.md`), libebur128 (`COPYING`); minimp3's CC0 from `third_party/minimp3`.
- The tools of the prototypes: LAME 3.100, vorbis-tools 1.4.2, FFmpeg 6.1.1 (Ubuntu's 6.1.1-3ubuntu5), flac 1.4.3, .NET 10.0.401.

## As built: step 1

Step 1 (framework and spectrum) follows the design; where it was ambiguous or wrong against the code, the reading closest to the intent was taken, and each is listed here. Nothing departs from the architecture.

### Departures and readings

- **The search runs on the 512 rows, and a frequency is a row's upper edge.** The prototype searched bins; the design's later text (rows, 505, the counters) is on rows, so the step search, the edge and the transition work on the average spectrum's rows with integer sums, in thousandths of a dB (0.4: the rows in tenths were rounded again in every band mean and difference, so a step, a floor or a fall read 0.1 dB off in 5 to 10 % of the cases, and a threshold could flip within 0.01 dB; the figures are now rounded to tenths once, at the end, and the thresholds are tested on the unrounded values, so a step that rounds to 25.0 dB can still be "not found" and is reported as 25.0 with `isFound` false). The reported frequencies are whole hertz at the upper edge of a row (43 Hz wide at 44.1 and 48 kHz): the step is the boundary above its row, the cutoff the upper edge of the edge row, the transition start the lower edge of its row. A row with no power counts as -200 dB in the search. The figures differ from the prototype's table in the last row.
- **The bands above a candidate stop at row 506**, the last row that starts below 99 % of Nyquist (the design's "top of the search"), so the candidate row 505 still has one row above it. With the bands running to row 511 the notch that digital filters have at Nyquist gave pink noise through a 16 kHz lowpass steps of 29 and 26 dB; stopping at row 506 gives 18.5, 22.3 and 21.0 dB, as the design's prototype (19.1, 21.9, 21.0).
- **The level of a frame at a row** (the counters' axis) is the binary exponent of the mean power under the row, taken as `under * (1 / W)`; the own-step comparison is `under * above_rows >= 10^1.5 * W * over`, which is a product comparison as designed.
- **The record is smaller than the design's.** `StreamMeasurements` has no `Levels`, `Loudness` or `TruePeak` (steps 2 and 5 add them); `MeasurementKinds` has `Spectrum` only (`None` and `Spectrum`), and `--measure` takes only `spectrum`. Added: `SpectrumFigures.Frames`, `SpectralCutoff.IsSearched` (false under 8,000 Hz), `StreamMeasurements.NonFiniteSamples`, and the constants of `MeasurementLimits` (a static class: a type named `Measurements` would have read as the property of `StreamInfo` it is next to).
- **JSON.** The design's example has two keys `rows` in `spectrum`; the count is `rowCount` and `rows` holds the arrays. Added: `reason`, `channelLayout`, `hasClampedSamples`, `nonFiniteSamples`, `channelCutoffs` (a cutoff for each measured channel), and `isSearched: false`. `--measure-grids` is carried to the JSON writers by `ReportFilter.WritesGrids`, so no writer signature changed.
- **CSV.** Only `Spectral Cutoff (Hz)` is added (empty where no cutoff is found); the columns for peaks and loudness come with the steps that compute them. The numeric exemption is in place and tested (`ReportCsvWriter.Cell`), but no step-1 column is negative.
- **Columns.** A frame belongs to the column of the hop where it starts; a column without a frame holds 0 in the spectrogram and 0 and 0 in the waveform. A stream shorter than one frame is measured as one frame padded with zeros (the design left it open); frames never cross a gap, so a stretch between gaps shorter than a frame has none.
- **Status of a record.** A decoder that failed or stopped early gives `Stopped`; a session whose decoder declared no output and decoded samples is `NotPossible` ("the decoder wrote no audio to measure"); a session whose decoder withheld every unit it decoded (so it never declared an output) is `NotPossible` with `measure.all-withheld` and keeps the withheld and lost counts, so that the samples of the stream still add up; a stream refused for the memory bound is `NotPossible` with `measure.streams-limited`.
- **Cancellation** uses the decode run's token (the analysis's, the front end's stop and the decoders' budget), so a stop also stops the measuring. The final check is in `Analyze`, before any record is attached.
- **The memory bound covers the records.** A record stays in the report after its stream ends, so the host keeps its share (the grids and rows, `StreamMeasurer.RecordBytes`, up to about 0.6 MiB) reserved until the analysis ends and releases only the working state; a stream that no longer fits is `NotPossible` with `measure.streams-limited` (the design's alternative of dropping its grids was not taken). `MeasurementRouteTests` runs 600 streams in one analysis and holds their grids under the bound.
- **The grid's time origin** is the hop the stream's first sample falls in, not position 0, so frame numbers that start late (a FLAC at sample 2^24) do not fill the grid with empty columns.
- **The exception boundary** also covers making the measurer (inside `DeclareOutput`, which the decoder calls) and making the figures (at the close): a bug there is the stream's `measure.failed` with status `Failed`, never `parse.failed` or `decode.failed`. `MeasureOptions.Probe` (internal) raises one at `open`, `block` or `result`.
- **Allocation.** The grid's cells and the cutoff counters (about 2.3 MiB and 0.3 MiB a channel) are allocated with the first frame and charged 2^21 units for it, so a stream that never fills a frame, or the thousands of streams of a crafted Ogg file, cost nothing in memory or time. The memory bound's estimate (`StreamMeasurer.EstimateBytes`) is held by a test against the allocation of a 65,535-channel stream.
- **Tests.** The block-size independence of the real decoders is tested by keeping the PCM of FLAC, WavPack, Monkey's Audio and TrueHD fixtures and measuring it cut four ways, not by twin files; the committed twin is the 16 kHz FLAC at two block sizes. `MeasureOptions.Probe` is an internal seam that lets a test raise the exception of a measurement bug.
- **Fixtures.** FLAC cannot hold floats, more than 8 channels or a rate of 0, so those cases are scripted decoders (`MeasurementTests`, `MeasurementRouteTests`). The lines fixtures are dithered but one, because a signal that repeats with the frame's period has a quantization error that repeats too, a floor of lines that does not average over frames (the edge then jumps to a random high row); the natural rolloff is pink noise (white noise gave steps over 25 dB). `lines-16000-44100-quiet-45` finds its cutoff (32.7 dB) where the prototype's lossy decode at -45 dB did not (20.1 dB): the fixtures' observations are the ones the articles state. The lossy-derived files are 1 s of mono (the design had 3 to 4 s of stereo) with half the design's bitrates, for the size of the repository: 50 files and 3.0 MB in all, 35 of them synthetic. The bitrates were halved because mono at the stereo bitrates left FFmpeg's aac with no cutoff and gave the LAME files the same lowpass; at the halved rates LAME `-b 64` has the stereo `-b 128` lowpass, so the files are not the design's but the same kind. Lost coverage: `-b 96` and `-b 160` share the 20.5 kHz lowpass, so they test one setting twice.
- **The synthetic list departs from the design's** in dropping the 48 kHz twins of the lines at 11, 19 and 20.5 kHz (the 16 kHz lines remain at both rates), for the size of the repository; 48 kHz stays covered by the 16 kHz pair, the impulse fixture and `lame-b64-48000`.
- **The edge uses the frames' own steps (changed after review).** The first build took the design's rule: the highest row more than 6 dB above the mean level above the step, on the average spectrum. It depended on the share of transition frames: "lines then silence" (a brickwall at 16 kHz, then digital silence) read 17,140 Hz because the splatter of the cut inside a frame lifts a few frames' rows, and the fixture's tolerance had grown from 1,000 to 1,500 Hz. The edge now comes from the counters the consistency test uses (the figure is built from the frame counters, not from the average spectrum). From the step's row, walk up while at least half of the frames with signal show their own step of 15 dB at the row, and stop at the first row that does not (a tone above the edge cannot set it: a 19 kHz tone at -70 dBFS over a 16 kHz FIR read 19,035 Hz when the walk came down from row 505). The edge is the last showing row less W - 1 rows, W being the band's width in rows: the lowest row of the band under it, because a frame shows a step at a row while the band under it still reaches its signal.
  - **What the figure means.** The cutoff is never below the step. It equals the step on a sharp edge and lies up to a few hundred Hz above it on a gentle slope (`lines-slope-15000-17000`: step 15,848 Hz, cutoff 16,193 Hz, between the pass edge at 15 kHz and the stop edge at 17 kHz). The shift of W - 1 rows is exact only for a brickwall with a flat, deep stopband; elsewhere the clamp to the step's row decides: for an edge within W rows of row 505 (the walk ends at the last candidate), for the skirts that Hann leakage puts around a strong component, and where the frames' steps are weak.
  - **Results.** Every fixture stayed inside its tolerance (the construction, and the printed band of every LAME file with one); "lines then silence" reads 16,021 Hz with the default tolerance; the lossy files' cutoffs lie 0 to 43 Hz above their step (the first rule read 43 to 1,593 Hz above it). The model, the manifests, the goldens, the articles and the description were updated. `CutoffFinderTests` pins a tone above the edge, an edge within W of row 505 and one splatter frame.
  - **Limits that remain.** Whether a cutoff is found at all still depends on the average step, so broadband clicks can hide one: clicks every 0.5 s on a 16 kHz lowpass brought the step to 23.3 dB. The frames with signal are those within 30 dB of the level 1 % of the frames reach, so with signal in under 1 % of the frames silence counts as signal and no cutoff is found: 0.3 s of signal in 60 s found none.
  - **Order of findings.** A failure while sizing the record (`bytes`) or making the figures (`result`) adds its `measure.failed` after the findings `Finish` has added for the stream (`measure.limit`, `measure.channels-limited`); both paths do the same, and findings without a node keep the order they were added in, so the order is consistent: the failure comes last.
- **Cross-check.** `crosscheck_measurement_fixtures.py` (flac, FFmpeg, ffprobe decode the same samples as the model) runs in the FLAC job; FFmpeg's `showspectrum` and `astats` are not needed in step 1. It ran here with flac 1.4.3 and FFmpeg 6.1.1 (the script asserts the 26.04 versions): 49 files, no difference.
- **`check_aot.sh`** (passes) runs with `--measure` over every fixture: JIT 19.0 s with `--verify`, 19.6 s with `--measure`, so it measures all of them.
- **Not done in step 1:** the PCM route, levels, loudness, true peak, the GUI and the TTA decoder (steps 2 to 5 and decision 12).

### Measured

- **Time**, interleaved with the FLAC reference per round (`MeasurementWorkTests`, median of five): two channels 13.9 ns a sample of a channel at 44.1 kHz (4,096 points), 15.2 at 22.05 kHz, 17.4 at 8 kHz (1,024 points), 16.3, 15.1 and 18.0 at 88.2, 176.4 and 352.8 kHz; one channel 14.7, 19.3, 18.8, 16.7, 17.7 and 16.3; with the cutoff counters and both grids, against the design's 13.6 for the second prototype. The ratios to the reference's time per unit are 1.03 to 1.45 with the design's weights, so they stay (a mono case at 2,048 points is the highest). A single stereo round under load has read 16.2 ns at 4,096 points. The window, FFT and power alone cost 11 to 12 ns. The figures at the end of a stream (the grid's 524,288 logarithms) cost about 20 ms and are not timed.
- **Memory:** `MeasuringManyFlacFramesHoldsNothingPerFrame` reads 0.27 bytes per further frame; the report keeps the rows and grids (under 1 MiB). `MeasuringManyChainedStreamsStaysWithinTheBound` (400 chained Ogg FLAC streams of 33 s at 8 kHz, two minutes): 232 are measured, their grids hold 61.8 MB, and measuring adds 63.0 MB to what the report keeps and 62.5 MB to the peak, under the bound of 64 MiB; the other 168 say `measure.streams-limited`.
- **Determinism:** the pinned hashes and the grids' hashes of 50 fixtures agree with the JIT defaults, `DOTNET_EnableHWIntrinsic=0`, `DOTNET_EnableAVX2=0`, `DOTNET_EnableAVX512F=0`, `DOTNET_TieredCompilation=0` and `DOTNET_TieredPGO=0` on x64; the NativeAOT build (published for linux-x64 here) passes `scripts/check_aot.sh` with `--measure` on all 8,006 inputs, and its `--measure-grids --json` output over the measurement fixtures (every grid) is byte-identical to the JIT build's, also with `DOTNET_EnableHWIntrinsic=0`.

## As built: step 2

Step 2 (levels) follows the design; where the text left something open or was ambiguous against the code, the reading closest to the intent was taken and each is listed here. Nothing departs from the architecture, and no finding code is new: the levels raise none (decision 6) but the existing `measure.non-finite-samples`, which they share with the spectrum.

### Departures and readings

- **The record.** `LevelFigures` (in `StreamMeasurements.Levels`) has `Format`, `BitsPerSample` (0 for floats), `Stream` and `Channels`, the last two being the same record, `ChannelLevels`. Every figure is an integer in a fixed unit: a level in tenths of a dB (`MeasurementLimits.NoLevel`, `int.MinValue`, for minus infinity), counts in samples, the DC offset in millionths of a percent of full scale (`DcOffsetMicropercent`, signed, so one least significant bit of 24-bit audio, 12 millionths of a percent, still shows) with its magnitude as a level in tenths.
- **The stream's figures** were left open by the design and are: the sample peak of the highest channel; the RMS level of all measured channels together (the square root of the mean of all their squares, in channel order); the DC offset of the channel with the largest one; clipping runs and samples added up over the channels and the longest run the longest of any; digital silence of the sample frames in which every measured channel is 0 (the design's "in every channel"), with the same three counts per channel besides, so that a dead channel shows; the low bits that no sample of any channel has set (the OR of the channels' ORs) and the highest magnitude of any.
- **Clipping runs** are runs of at least `MeasurementLimits.MinimumClippingRun` (3) consecutive samples at the same extreme: the most positive code or the most negative code (a run of the maximum followed by the minimum is two short runs), floats at or beyond +1.0 or -1.0. The extreme codes are those of the declared bits (`2^(bits - 1) - 1` and `-2^(bits - 1)`). A run is counted when it ends (a sample that is not the same extreme, a gap, the end of the stream); one that spans pieces or blocks is carried in the state. Because the extremes are those of the declared bits, audio with low bits unused is asymmetric: 16-bit audio padded to 24 bits tops out at 0x7FFF00, never at 0x7FFFFF, so only its negative runs count; clipping at the extremes of the bits in use is on the step 6 list.
- **Digital silence** has two figures (changed after review): the stretches that start and end the measured samples (`SilentAtStart`, `SilentAtEnd`, the text `Digital Silence`), and the count of every sample frame that is exactly 0 in all channels (`ZeroSamples`, the text `Zero Samples`, JSON `levels.zeroSamples`, a figure of its own beside `digitalSilence`; the design's "in total"). The count includes the zeros of quiet audio and of a sine's zero crossings (5,122 in `synthetic-lines-16000-44100-quiet-60`, 173 in `synthetic-sine-24-bits`), which a figure named silence would mislead about, so it is named for what it counts. The start is the run of zero frames before the first frame that is not 0, and it also ends at a gap; the end is the run after the last frame that is not 0, and it starts again after a gap; a stream that is 0 throughout has the start, the end and the count equal. The design gives no minimum length for the count; a minimum stretch is on the step 6 list.
- **Bit-depth usage.** Integers: `LowBitsUnused` is the number of trailing zero bits of the OR of every sample, `null` (not "24 of 24") where every sample is 0, and `HighestMagnitude` the largest magnitude as a code (the most negative code is 2^(bits - 1)). Floats: `HasOnly16BitValues` and `HasOnly24BitValues`, true when every sample is a whole multiple of 2^-15 (2^-23) in [-1, 1), so a +1.0 sample makes both false and a stream of zeros has both true; 16-bit values are 24-bit values, so the first being true makes the second true. They are the stream's, the AND over the channels.
- **Floats** go through the stream measurer's conversion that the spectrum uses (NaN and infinity counted and measured as 0, magnitudes over 1,024 clamped and flagged, so a peak of +60.2 dBFS is the clamp), once, whatever kinds are asked for; the sums are made sample by sample in double, with no compensation and no vector, in the order of the samples, so the figures are the same for every cutting of blocks. The text reports `HasOnly16BitValues` and `HasOnly24BitValues` for them and no `Low Bits Unused`.
- **Exact sums.** Squares are added in a 64-bit partial sum per piece of at most `2^(66 - 2 bits) - 1` samples (262,143 at 24 bits, so a whole piece of 16,384; 4,095 at 27 bits) and the partial is folded into a `UInt128`; from 31 bits on, where the fold would come every 15 samples or less, each square goes into the `UInt128` directly. The sum of a piece (at most 16,384 samples of at most 2^31 each, under 2^45) is a `long` folded into an `Int128`. The DC offset in millionths of a percent is `(2 * |sum| * 10^8 + n * fullScale) / (2 * n * fullScale)` in `UInt128`, the mean rounded half away from zero, and the double conversion for the dB figures splits the `UInt128` into four exact 32-bit parts added in a fixed order (`LevelsMeter.ToDouble`), so it rounds the same on every platform. `SumsWiderThan64BitsAreExact` holds it: 400,000 samples of -2^23 and 100,000 of -2^31 read 0.0 dBFS, 0.0 dBFS peak and -100 percent exactly.
- **Pieces.** The levels take a block in pieces of at most 16,384 samples of a channel (the largest hop), the pieces of the spectrum when the spectrum runs, so the scratch arrays (the OR of the channels, the zero flags of a float channel; 64 KiB each) are fixed and allocated when first needed (one for streams of several channels, one more for floats). `StreamMeasurer.EstimateBytes` counts them and 256 bytes for each channel and the record; `TheMemoryEstimateCoversWhatTheLevelsAllocateEvenForAHeaderOf65535Channels` holds the estimate against the allocation for integers and floats, alone and with the spectrum.
- **A stream without a rate** (0 Hz) has its levels, which need none; the spectrum is not measured.
- **The work weight** is 5 units for each sample of each measured channel for integers (4 until the nightly of 7a27989, see Measured), added to the spectrum's weight (or alone), so the levels are 5 of 28 units with the spectrum; the design's weight stands for integers (see Measured). Floats are 14 units (changed after review): they are converted safely first and checked against the bit-depth grids, and doubles of any magnitude, subnormal ones included, took 7.5 to 10.6 ns a sample, 3.4 to 4.5 times the reference at 4 units and 1.0 to 1.3 at 14. **Neumaier sums (0.4):** the float sum and the sum of squares are Neumaier (Kahan-Babuska) sums, the total being the running sum plus the compensation, with both in the channel's state (so the result does not depend on how the decoder cuts blocks), because one sequential double sum over up to 1.7 × 10^10 samples (24 hours at 192 kHz) read the DC of a steady 0.1 as 10,000,001 micropercent at 48 kHz and 9,999,998 at 192 kHz; plain Kahan, whose error is relative to the sum of the magnitudes, read the DC of a sine that cancels to near 0 wrong (-409.4 dB for `synthetic-pcm-float32-sine` against an exact -372.4), and Neumaier's is relative to the magnitude of the result's own terms. No floor is added: the figure states the samples' true mean. The weight stays 14 (re-measured: 1.09 to 1.19 times the reference's time per unit for doubles around 0.5, 1e-160 and 1e-310).
- **Names.** Text: `Sample Peak` (the design's), `RMS Level` (the abbreviation RMS is a spec acronym), `DC Offset`, `Clipping`, `Digital Silence`, `Zero Samples`, `Low Bits Unused` (the design's), and `HasOnly16BitValues` and `HasOnly24BitValues` (the design's). JSON: `samplePeak`, `rms`, `dcOffset` (in `%`) and `dcOffsetLevel` (in dBFS) as `{value, unit, perChannel}` (a single-channel stream has no `perChannel`), `clipping`, `digitalSilence` and `bitDepth` as objects of counts with `perChannel` arrays of objects. The design's `levels` example showed `samplePeak` only.
- **Text,** one line per figure, with the figure of each channel in parentheses for a stream of several channels (by speaker where the stream states distinct ones, else `channel 1`); counts are grouped (`1,000 samples`), seconds appear from a tenth of a second.
- **CSV.** One column is added, `Sample Peak (dBFS)`, after `Spectral Cutoff (Hz)` (the design's other columns come with their steps): the highest over the channels of the first audio stream, one decimal, empty for silence and without `--measure`. It is the first negative number the writer's numeric exemption writes; `TheCsvFillsIsVerifiedAndTheCutoffOnlyWithMeasure` and `TheCsvWritesANegativePeakAsANumberAndGuardsAFormulaInAName` read it back as `-8.7`, not `'-8.7`. Every test that counts the CSV's columns changed (ObjectAudio, Protection, CommandLine, TypedData and Ogg tests).
- **`--measure` kinds.** `levels` is a name; `--measure levels` runs the levels alone (about 2 ns a sample against about 15 with the spectrum), and `--measure` alone runs both.
- **Articles.** New: `levels` (sample peak and RMS level, the dBFS convention, exactness), `clipping`, `dc-offset`, `digital-silence`, `bit-depth-usage`; updated: `measurements`, `wasted-bits`. The design's `sample-peak-and-true-peak` article comes with true peak (step 5), and `pcm-samples` with the PCM route (step 3), where WAV and AIFF samples are first measured. The articles state observations only about Encspect's test files (the levels fixtures), none about an encoder.
- **Fixtures.** Eleven synthetic FLAC files (61 FLAC files and 3.2 MB in all): `levels-sine-full-scale`, `-most-negative-8-bits`, `-square-full-scale`, `-dc-offset`, `-clipping-runs`, `-silence-positions`, `-silence-stereo`, `-low-bits-24-in-16`, `-silent`, `-gaps` and `-full-scale-32-bits`; a float stream, which FLAC cannot hold, and the 65,535-channel header are scripted decoders in `MeasurementLevelsTests`. The design's "a stream longer than..." cases are step 1's. Every manifest and golden gained the levels; the other fixtures' numbers did not change.
- **The model's levels** are independent of the analyzer: `levels_of` works on Python integers from the decoded samples (see [development.md](../development.md)). The model works the tenths of a dB out in 60 decimal digits and the analyzer's must equal them; counts and the DC offset in millionths of a percent are compared exactly too.
- **Cross-check.** `astats` and `silencedetect` ([development.md](../development.md#measurements), "Measurements"): peak, RMS and DC offset to the convention of astats' sample scale (it divides by 2^(B - 1) - 1, Encspect by 2^(B - 1)), bit depth and samples with `astats`, the long stretches of silence with `silencedetect`. The design's "sox stats where the package is installed" was not done: sox is not on this machine. The design's open question of which RMS convention the tools use is answered for FFmpeg's astats: a full-scale square wave reads 0 dB and a full-scale sine -3.010045 dB, as here.
- **`scripts/check_aot.sh`** (the path is `scripts/`, not `scripts/ci/`) measures all fixtures with `--measure`, now including the levels.
- **Not done in step 2:** the PCM route, the GUI's panels (the levels have no panel yet), loudness and true peak, `sox`.

- **Changes after the independent review:**
  - **Samples beyond the declared bits.** A decoder that does not clamp (FLAC's restore on a corrupt frame) can write a sample outside the declared width, which would wrap the 64-bit partial sum sized from the width (ten samples of -2^31 in a 16-bit stream read +89.3 dB instead of +96.3). A piece whose smallest or largest sample is outside the range goes into the `UInt128` square by square.
  - **Floats under 1e-30** are kept for the levels (a sample that is not 0, a finite peak) and flushed to 0 only in the spectrum's buffers, after the levels have read them. The waveform's minimum and maximum read the flushed values, as before.
  - **Subnormal cost.** Samples under 1e-30 reach the levels, and a Float64 stream can carry subnormal numbers, on which every operation costs 20 to 30 times a normal one (a microbenchmark of the first form read 3.1 ns a sample on normal values and 49.9 ns on subnormal ones, at a charge of 4 units). Rule: a float sample with a magnitude under 1e-150 takes part in no arithmetic. Its square (under 1e-300; the smallest normal double is 2.2e-308, so 1e-150 leaves headroom for the squares and for their sum) would be near the subnormal range, and a subnormal input would be added to the DC sum; so the sums take 0 instead and the comparisons (peak, zero samples, silence, clipping, `Has Only` checks, where such a sample is not a multiple of 2^-23) use the raw value. The cost is figures under 1e-300 left out of a sum: a stream of such samples has a finite peak and no RMS level or DC offset (`-inf`). `TheLevelsOfDoublesOfAnyMagnitudeTakeAtMostTwiceTheFlacReferencesTimePerUnit` times streams around 1e-310, 1e-160 and 0.5 against the reference.
  - **JSON.** `zeroSamples` is a figure of the levels beside `digitalSilence` (`{value, unit: samples, perChannel}`), since it is not part of the silence.
  - **The stream's DC offset** picks the channel by the size of its sum, not by the rounded figure, so a channel with no level never beats one with an offset.
  - **The gaps fixture** now removes the second, fourth and sixth blocks, so that the stretch at the start ends at a gap, the stretch at the end starts after one, and two samples before a gap and one after it would make a run of three; the old one passed every test with the resets removed. Planted removals now fail: `state.EndRun()` in `Gap()` 4 tests (one unit, three on the fixture), `state.Silence.Gap()` 5 (two unit, three on the fixture), `_joint.Gap()` 1 (the stereo unit test; a mono stream has no joint state).
  - **The model** works the tenths of a dB out in 60 decimal digits and the tests compare them exactly.
  - **The cross-check** treats every field that `astats` or `silencedetect` does not print, and a file for which nothing was compared, as a failure; `astats` also reads the gap files.
  - **The CSV's** `IsNumber` accepts only an optional minus sign, digits and a fraction.

### Measured

Same machine as step 1 (Xeon at 2.80 GHz, 4 vCPUs, .NET 10.0.401, JIT), one pinned core, `MeasurementWorkTests` interleaved with the FLAC reference; the machine was shared with other sessions, so the load average read 1.3 to 2.9 during the runs (the design's limit is 1.5) and each figure below is the median of five rounds of one run.

- **The levels with the 128-bit accumulators: about 2.0 ns a sample of a channel** at 16, 24 and 32 bits, for noise, one channel or two (1.7 to 2.3 ns over four runs; the first test of a process reads up to 3.7 ns). The first prototype's 2.0 ns, measured with 64-bit sums, stands: the 128-bit partial sums cost nothing measurable (24-bit samples fold every 2^18 samples; 32-bit samples add each square to the `UInt128`, 1.8 to 1.9 ns). The ratio to the reference's time per unit is 0.9 to 1.1 with the weight of 4 units, so the weight stays.
  - **The worst cases:** a full-scale square wave, which makes every piece scan for runs, 3.4 ns before the scan counted a run inside the loop with one comparison (the first build kept its counters in the state) and 2.8 ns after (ratio 1.38); digital silence, 2.9 to 4.2 ns in the first two tests of a process before the work tests warmed up three times and 2.6 ns after (ratio 1.08), because the library's vector routine that looks for a sample other than 0 starts as precompiled code.
  - **The square wave on Linux ARM (nightly of e85cc17):** `TheLevelsTakeAtMostTwiceTheFlacReferencesTimePerUnit` failed for 16-bit stereo square with a ratio of 2.12 (the other levels cases passed). Measured on x64 in alternating isolated runs, the square wave was the slowest levels case: 2.2 to 2.9 ns a sample against 1.5 to 2.1 for noise, ratio 1.33 to 1.57 (noise 0.7 to 1.2, but up to 1.66 once for 32-bit noise on a loaded machine), so it had the least margin even on x64 and the x64 intrinsics hid part of the gap. The cause is the scalar clipping scan, which walks every sample of a run. The weight stays at 4 units and the bound at 2: the kernel is faster instead. A run of 16 or more samples is now skipped with `IndexOfAnyExcept` (the library's vectorized integer search, which also has an ARM path); shorter runs stay in the loop. Same machine, builds alternated twice: square 1.97 and 2.07 ns a sample, ratio 1.00 and 1.14, against 2.18 and 2.29 ns, ratio 1.37 and 1.29, before; noise unchanged. `ARunOfAnyLengthIsCountedOnceWhereverItEnds` holds the counts around the switch and across pieces. Not measured on ARM here: if the nightly of that platform still reads close to 2 for this case, the next step is a weight of 5 for integers, not a looser bound.
  - **32-bit stereo noise on Windows ARM (nightly of 7a27989, run 41611292497):** the same test failed with a ratio of 2.01 (3.06 ns a sample of a channel, 0.766 ns a unit, so the reference ran at 0.38 ns a unit, against the 0.6 ns the weights assume). That run's other levels cases on the platform, from its test results: 16-bit stereo noise 1.78, 24-bit 1.69, 16-bit stereo square 1.88, 24-bit stereo zeros 1.35, mono 1.16 to 1.50. Stereo costs more per sample of a channel than mono on that platform (2.6 to 3.1 ns against 1.8 to 2.3), and the 32-bit path, which adds each square to the `UInt128`, costs the most. The weight of 4 units was a margin of 0.5 percent there, so the weight is now 5 and the bound stays 2: 3.06 ns at 5 units is a ratio of 1.61 on that platform, and on x64 the ratios of 0.9 to 1.4 become 0.7 to 1.1. Passing tests keep no output in the CI logs, so no other platform's ratio for this case could be read; only a failure's results are uploaded.
  - **With the spectrum** the levels add 0.6 to 3 ns to the 13.2 to 14.7 ns of the spectrum at 44.1 kHz stereo (two runs; the cases that run first in a process read higher), and the whole stays at 16.6 to 20.0 ns at every FFT size, ratios 1.02 to 1.22 (table in [development.md](../development.md)).
- **Kernels compiled optimized:** every method that loops over samples carries `AggressiveOptimization`. Without it the 32-bit case read 6.4 ns (3.5 times the reference) in the first test of a run, from tier-0 code of the per-sample 128-bit loop.
- **An impulse, then silence** against zeros, the fastest of five alternating rounds each: 0.062 s against 0.061 s (ratio 1.02). The first form of the test, one run of each, read 1.96 to 2.11 whichever came first, so it was changed.
- **Memory:** `MeasuringTheLevelsOfManyFlacFramesHoldsNothingPerFrame` holds the growth per further frame under the bound of the decoders' test and makes the report keep under 100 KB more; the levels' state is 256 bytes a channel plus a scratch array of 64 KiB for streams of several channels, one more for floats, and 128 KiB of doubles for floats measured without the spectrum.
- **Determinism:** `TheLevelsOfSyntheticStreamsHashToConstants` (16-bit with a gap, 24-bit, floats with NaN and a huge sample) and the 11 new goldens agree under the JIT defaults and `DOTNET_EnableHWIntrinsic=0` (3,054 measurement and description tests); `scripts/check_aot.sh` (NativeAOT for linux-x64 against the JIT) reports the same on 8,033 inputs with `--json --measure`.
- **`check_aot.sh` time:** the JIT run over the corpus takes 15.5 to 16.1 s with `--verify` and 16.9 s with `--measure` (spectrum and levels), so it still measures every fixture.
- **`--json` without `--measure`** is byte-identical to `main`'s over all of `tests/fixtures` (8,033 inputs, the new fixtures included; the version line aside).

## As built: step 3

Step 3 (the PCM route) follows the design; where the text left something open or was ambiguous against the code, the reading closest to the intent was taken and each is listed here. Nothing departs from the architecture; the contract grew by one record (`PcmCoding`), one property of `DecodeSetup` (`Pcm`), one member of `IDecoder` (`DeclaresChecksums`), one property of `StreamVerification` (`HasChecksums`) and one helper of `Core.Abstractions` (`PcmFeed`). No finding code is new.

### Departures and readings

- **`PcmCoding` carries the sample rate and the speakers besides the design's three fields.** The design's record has the encoding, the byte order and the container bits, and says `Configuration` and `Format` stay unused; but the decoder must call `DeclareOutput` with a `PcmFormat`, whose sample rate and channel layout (the LFE the combined spectrum leaves out, and later the loudness weights) only the container knows. So `PcmCoding.SampleRate` (0 where the container states none, `int.MaxValue` for a WAV rate above it) and `PcmCoding.ChannelLayout` (null where it states none) travel in it, and `Format` stays unused. `PcmCoding.OutputBits` (16 for A-law and mu-law) is what the parsers put in `DecodeSetup.BitsPerSample`.
- **The router's rule is a property of the decoder.** The design leaves "a flag on the decoder, or on the session's setup" open; it is `IDecoder.DeclaresChecksums`, a default interface member that is true, false for `pcm`. `ParserRouter.StartDecoding` returns a `NotRequested` session for such a decoder unless `DecodeOptions.Measure` or `Output` is set, so `--verify` alone opens no PCM session, reads no byte of the samples and costs a folder of WAV files nothing. The decoder wrappers of the tests (`CountingDecoder`, `HollowDecoder`) forward it.
- **`StreamVerification.HasChecksums`** (false when the list of checksums is empty) is what the text writer, the JSON writer, `DetailViewModel.VerificationText` and `CanVerifyAudio` read to leave out a verification that declares none. It is not tied to PCM: a verification with no checksum from any other source would be left out too, and none exists today (every stream of every fixture reports its verification as before; see "Measured" for the records that differ). `CanVerifyAudio` is `Verification is { Decoding: NotRequested, HasChecksums: true }`; step 4 drops the extra condition with the rename.
- **The feed is shared code.** `PcmFeed.Run` in `Core.Abstractions` (the design allowed moving the unpacking there only for a second project; the feed is not the unpacking) reads the data chunk in slices into one reused buffer and hands each as a `CodedFrame`, for the WAV, Wave64 and AIFF parsers alike. A slice is 64 KiB of whole sample frames, or one sample frame where that is larger (65,535 channels of 64-bit floats take 512 KB); the frames are clamped to the bytes the file holds, so a data chunk cut short or a size that is a placeholder never reads past the end. The unpacking itself stays in the WAV project's `Decoding` namespace.
- **Which streams get a session.**
  - WAV and Wave64 (one path, `DataChunks.AddStream`): linear codings with a width the coding has (integers of any byte width, floats of 32 and 64 bits, A-law and mu-law of 8), a block alignment that is not a wider slot for each channel than the bytes of a sample (24-bit samples in slots of 4 bytes are not decoded: no specification read places them), at least one channel, and the first data chunk outside a `wavl` list with no `slnt` silence. Not the codings that route data to a codec parser, DTS in PCM samples, IEC 61937 bursts (recognized or not), and the widths and alignments the findings `wav.float-bits`, `wav.companded-bits` and `wav.bits-per-sample-zero` or the alignment finding report; those streams are reported as before, with no `Verification`.
  - Integers of 40 bits and wider start a session, whose decoder refuses them (`decode.not-possible`, info, status `NotPossible`, the record's reason the finding's text). A width over 64 bits is refused by the router before the decoder (it states the channels and bits).
  - AIFF: the types that store samples one after another (`NONE`, `twos`, `sowt`, `in24`, `in32`, `raw `, `fl32`, `fl64`, `alaw`, `ulaw`), with a Sound Data Chunk and a sample size the type follows (a sample size of 1 or more where the type states no width). The sound data starts at the chunk's offset field's end; the frames are the stream's count (the Common Chunk's, cut to the sound data). A sample size over 32 bits starts a session the decoder refuses, as for WAV (`decode.not-possible`); a size of 0, the packed codings and an unlisted type start none. `sowt` is read at the stated width.
  - A data chunk with no whole sample frame starts a session that declares no output: verification `Decoded` with 0 samples, and, new in this step, the record `NotPossible` with the reason "the stream holds no samples", only where the setup states 0 samples, no frame was handed or failed and nothing stopped the decoding (the first version also fired on streams that hold samples but decoded no frame, 4 of 7 changed records wrongly; those and a stop or the budget before the first block stay `Stopped`, as on main, which a test pins over the 7 fixtures).
- **The container's value is the sample, whatever the valid bits.** The 20-in-24 fixture and the 12-bit WAV and AIFF fixtures decode to the container's value as FFmpeg does (the MD5 cross-check), so the design's open question has the answer it needed: nothing is narrowed or shifted. Where the bits sit is settled by sources read for this: AIFF 1.3, "Sample Points" (left-justified in the bytes, the rest zero) and Microsoft's Multimedia Programming Interface and Data Specifications 1.0, "Data Packing for PCM WAVE Files" (the amplitude bits in the most significant bits of the integer, the rest zero; a plain PCM `fmt ` chunk states them in `wBitsPerSample`, the extensible form also in `wValidBitsPerSample`); the decoder relies on neither and outputs the container's value.
- **A-law and mu-law are not lossy streams (decision 16(b))**, and the 16-bit scaling is verified: all 256 codes of each, in `built-alaw-all-codes.wav` and `built-mulaw-all-codes.wav`, decode to the MD5 of FFmpeg's decoder. The expansion is built from the segment formulas (no table), documented in [development.md](../development.md).
- **Findings:** none new. `decode.not-possible` is the one a PCM file can raise; the sink never fails, and the decoder raises none for a slice (every bit pattern is a sample).
- **The decode goldens.** No WAV or AIFF fixture had a `.decode.json`: the design's "goldens change" is read as "the PCM fixtures get them". Every fixture the decoder takes (150 WAV and Wave64 files and 103 AIFF files) has one (the status, the samples decoded, no checksum), beside the manifest's new `stream.pcm` (the samples and the MD5 of the canonical layout, from `pcm_model.py`), which `DecodedAudioMatchesManifest` holds the analyzer to. The `.report.json` goldens did not change, as the design says.
- **The WAV twins.** 22 of the synthetic FLAC fixtures as WAV files (the widths 8, 24 and 32 bits, 192 kHz in 24 bits, the 5.1 with its LFE, 2 and 8 kHz, a stream shorter than a frame, and the levels fixtures but the gap one), a Wave64 and two AIFF twins of the sines, and six fixtures only WAV can hold (floats of 32 and 64 bits, NaN and infinities, 1e300 and a subnormal, 33 channels, a header of 65,535). A twin shares its FLAC file's manifest and golden: `MeasurementPcmTests` asserts that the golden of its measurements (grids hashed) and its decoded MD5 equal the FLAC file's. The design's list had more twins (every synthetic fixture, the 48 s file); the repository takes 2.0 MB for these, and the rest add widths, rates and layouts the 22 already cover. The design's 5.1 versus 7.1 comparison and "5.0 without a layout" belong to loudness (step 5).
- **The cross-checks.** `crosscheck_wav_fixtures.py` compares FFmpeg's decoded MD5 with the manifest's on 161 fixtures; the differences it explains are the files FFmpeg refuses or reads as another coding (`pcm_f24le`, AC-3 bursts), the AIFF sound data beyond the frame count, and RIFX, where FFmpeg 6.1.1 reads the samples as little-endian (skipped, not asserted: 8.0.1 may differ). `crosscheck_measurement_fixtures.py` compares the 30 PCM files of the measurement directory with FFmpeg; only the header of 65,535 channels is skipped (FFmpeg refuses it). Both ran here with FFmpeg 6.1.1, the versions' assertions bypassed; CI runs 8.0.1.
- **Corrupt files.** `CorruptFiles` decodes and measures every variant of the WAV, Wave64 and AIFF fixtures (as for FLAC), with both budgets lowered; `PcmMalformedInputTests` adds the named cases: a data chunk cut short or of an odd size, a block alignment that disagrees, 65,535 channels (also of 64-bit floats), widths no coding has, a sample rate of 4 billion, a sound data offset past the end or of 4 billion, and every truncation of a file. The fuzzer already ran with `Measure`, so it reaches the decoder; no fuzz-regression file was needed, since nothing failed.
- **Not done in step 3:** the GUI (the command stays "Verify Audio" and PCM streams do not enable it), loudness and true peak, `sox`, and the TTA decoder.

### Measured

- **Time of the decoder**, `DecoderWorkTests` (five cases, each charging 2^29 units, interleaved with the FLAC reference, load 1.3 to 1.4, the nightly run on this machine): 0.08 to 0.11 ns a unit against the reference's 0.50 to 0.63, ratios 0.14 to 0.17, decoding 66 to 86 percent of the analysis with decoding on (three runs). In ns a sample of a channel that is 1.4 (A-law), 1.5 (16-bit), 1.9 (24-bit, 6 channels, big-endian), 2.2 (32-bit floats) and 3.1 (64-bit floats), the read of the file's bytes included. The weight is the fixed `DecodeWork.ForSample`, and it is six times what the time asks; it stays, since the floor of the charge fixes it and a lower one would break the budget's meaning for no use. All 96 cases of `DecoderWorkTests` and `MeasurementWorkTests` passed in 10 minutes, the measurements' ratios as in step 2.
- **A whole file** (`--measure` of 120 s of 16-bit stereo noise, 21 MB, load 4, three runs): 0.26 s with `--verify` (the samples are not read, so this is the start-up and the structure), 0.38 s with `--measure levels` and 0.62 to 0.69 s with `--measure`, which is 34 ns a sample of a channel for everything above the start-up, the JIT of the kernels included (the work tests give 14 to 17 ns without the start-up).
- **Memory:** `DecodingAndMeasuringALongWaveFileHoldsNothingPerSlice` reads 0.00 bytes a further slice of 64 KiB (10 MiB against 40 MiB) with decoding and with measuring; the report keeps 7.8 KB with decoding and 345 KB with measuring (the grids and rows), and `ALongWaveFileAllocatesNoBufferPerSlice` 192 bytes allocated a slice (the mapped bytes and the host's bookkeeping; the buffer, the planar arrays and the measurer's state are reused).
- **Corrupt files:** `CorruptWavFileTests`, `CorruptWavBuiltFileTests` and `CorruptAiffFileTests` (363 fixtures, about 1,300 variants each) decode and measure every variant: 4 minutes of wall time on a loaded 4-core machine for the three together. The path filter, `shards.json`'s note and the shard assignment (`corrupt-c`) are as before.
- **Determinism:** the 3,200 measurement and description tests (the WAV twins' goldens among them) agree with `DOTNET_EnableHWIntrinsic=0`; `scripts/check_aot.sh` (NativeAOT for linux-x64 against the JIT) reports the same on 8,086 inputs with `--json --measure`.
- **`--json` without `--measure` or `--verify`:** byte-identical to `main`'s (e8f51bc) for every fixture of `tests/fixtures`, the new ones included, in the text tree, `--json`, `--csv` and with `--verify` too; so no fixture's output changed without `--measure`. With `--measure` the WAV, Wave64 and AIFF fixtures that the decoder takes gain `measurements`, which is the point; their `verification` is not written.
- **`--measure --ndjson` against `main`'s over all 8,357 inputs of `tests/fixtures` (the review's comparison, after its fix):** 288 records differ, all of WAV, Wave64 and AIFF files (153 in `wav`, 104 in `aiff`, 31 in `measurement`) and no other format's. Each gains `measurements`: 280 `complete`; 4 `notPossible` with "not measured: the sample rate is not stated" (AIFF files whose rate is 0); 2 `notPossible` for integers wider than 32 bits (`wav/built-pcm-40-bit.wav`, `aiff/built-sample-size-33.aiff`, which also gain `decode.not-possible`); 2 `notPossible` with "the stream holds no samples" (`wav/built-empty-data.wav`, `aiff/built-sound-offset-past-end.aiff`). Three more gain a finding of the measurements besides: `synthetic-pcm-channels-33.wav` and `-65535.wav` (`measure.channels-limited`) and `synthetic-pcm-float32-non-finite.wav` (`measure.non-finite-samples`). The 7 FLAC, WavPack and Monkey's Audio records that the first build changed from `stopped` are `stopped` again.
- **Tests:** the full `Encspect.Tests` suite of a pull request (everything but the nightly trait) passed on 30,019 tests and failed two, `ReportMatchesGoldenFile` of the two all-codes fixtures, whose goldens did not exist yet (added after the first golden run, then created and passing); the 96 nightly tests pass; `Encspect.Gui.Tests` pass (330).

## As built: step 4

Step 4 (the GUI's panels) follows the design: the command, the captions, the three panels with the cutoff, the hover, the click, the keys and the automation text, and everything the rename touches. Where the design was silent or the code said otherwise, the reading closest to its intent was taken, and each is listed here. Nothing departs from the architecture: the GUI reads `StreamInfo.Measurements` and the host's `MeasurementText` and adds no type to the host or the core.

### Departures and readings

- **The command.** "Decode Audio" replaces "Verify Audio" in every place the design lists (`CanDecodeAudio`, `DecodeAudioAsync`, `StopDecoding`, `IsDecoding`, the button, the tooltips, the macOS File menu entry, "Not decoded: ", `DecodeAudioTests`, [`docs/gui.md`](../gui.md), the four format docs, [`decoders.md`](decoders.md) and [`parallel-decoding.md`](parallel-decoding.md), which carry a note that says so). The command analyzes again with `Decoding = new DecodeOptions { Measure = new MeasureOptions() }` (every kind the library has). `CanDecodeAudio` is `Verification is { Decoding: NotRequested }` for some stream, with the extra condition on declared checksums dropped, so WAV, Wave64 and AIFF streams enable it. A second button of the same command sits under the caption of the heading "Audio" while a stream says `NotRequested`; it is enabled by `GraphsViewModel.CanDecode`, which the detail model sets wherever it raises `CanDecodeAudio`.
- **What opens after the command.** When the decode that the command started ends, the first stream with panels shows its spectrogram (a reload, or showing another file, keeps the entry chosen before, as the other graphs do). The command does not change the tab.
- **The heading "Audio"** is the last of `GraphHeadings` and every audio stream has it: with panels, or with its caption only. So the list of a file has a stream choice entry for each audio stream and a WAV file, which has no series, has a Graphs tab; "No graphs: …" shows only for a file with no audio stream. `GraphsViewModel.DecoderNote` ("Waveform and spectrogram need a decoder, which … does not have yet") is gone; the caption replaces it, and where a stream has no entry at all the caption fills the chart's place (`EmptyNote`).
- **The panels' entries:** "Waveform", "Spectrogram", "Spectrum" (with the forms "Combined" and, for a stream of several channels, "Per Channel") and "Figures". They exist for the grids and figures the record has, so a record whose status is `Stopped` or `FormatChanged` lists what it holds and a `Failed` one none. "Figures" is the design's silence on where the levels and the cutoff figures sit in the window: a fourth panel that lists the lines `MeasurementText.Lines` gives the command line (the "Measured" line, "Spectral Cutoff", "Sample Peak", "RMS Level", "DC Offset", "Clipping", "Digital Silence", "Zero Samples", "Low Bits Unused"), each with its description as hover text and a name in the automation tree. Step 5's loudness lines will appear in it with no change; its own "Loudness" panel will be another entry.
- **Captions,** worded as the design words them, with the cases it leaves open filled by the status:
  - `NotRequested`: "Decode the audio to see its waveform and spectrogram." and the command.
  - `Verification` null or `NoDecoder` with no record: "The audio of this {codec} stream is not decoded here." with `StreamInfo.Codec` ("FLAC", "MPEG-1 Layer III"), and no command. It says nothing about whether a decoder exists. A TTA stream says `NoDecoder` in every analysis, so the command is not enabled for it and the caption stays this one (the record "no decoder for TTA" exists only in a measured analysis, which the GUI cannot ask for a stream that says `NoDecoder`).
  - A record of status `NotPossible`: "The audio cannot be decoded: {reason}." with the record's reason, the first letter lowercased where the second is lowercase too (a decoder's refusal starts with a capital; "DSD" and "TTA" keep theirs): "…: the DSD rate does not convert to a whole output rate." A `Verification` of `NotPossible` with no record reads "…: the stream cannot be decoded." and cannot happen in the GUI, since a session is opened only when decoding is asked for.
  - `Stopped`: "Decoding stopped after 1.5 s of audio; the figures cover what was measured." (or "…before any audio was measured."), `FormatChanged`: "Measuring stopped where the format of the decoded blocks changed; the figures cover what came before.", `Failed`: "The measuring failed, so the audio has no figures.", and a decoded stream with no record: "The audio was decoded, but not measured."; each stands under the heading with the panels the record has.
  - A `Complete` record has no caption.
- **The invariant test** (`DecoderSessionInvariantTests`): it analyzes every fixture of `flac`, `wavpack`, `monkeys-audio`, `truehd`, `wav`, `aiff`, `matroska`, `mp4`, `ogg`, `measurement` and `tta` without decoding and asks that each stream whose codec name belongs to a registered decoder (the names the parsers report: "FLAC", "WavPack lossless", "WavPack hybrid", "WavPack lossy", "Monkey's Audio", "Dolby TrueHD", "MLP", "PCM", "PCM (floating-point)", "A-law", "Mu-law") has `Verification.Decoding == NotRequested`, unless the file's report has a `*.codec-not-analyzed` finding for it or the file is on a short list with its reason. The findings are counted as a budget of streams: a container states one for each stream it does not hand over, at the track's sample entry, which no node of the stream covers, so a file with more streams without a session than findings fails, and one finding does not excuse the other streams of its file. The list holds the thirteen PCM fixtures the `pcm` session is not started for because `PcmCoding` cannot describe them (a block alignment that does not fit, a float of 16 bits, a 14-byte format chunk, a list of wave data, a sample size of 0, a missing or empty data chunk, A-law with 16 bits or in a 14-byte format chunk, which states no width: `built-alaw-16-bits.wav` and `built-format-14-bytes-alaw.wav`, both malformed), which the design's "Data that is not PCM stays out" fixes; the test also holds that each of them still has no session, and that every registered decoder was seen on a stream of its own. A theory holds the four files the design names (`external-ffmpeg-flac.mka`, `external-ffmpeg-truehd.mka`, `external-ffmpeg-wavpack.mka`, `mp4/ffmpeg-cenc-flac.mp4`): no verification and a `codec-not-analyzed` finding.
- **The spectrogram's colors.** The grid's byte goes through a table of 256 entries (`GraphView.RampColors`, one per byte): 0 is no data (black on the bitmap, as a level of -160 dB or less), 1 to 220 are levels of -199 to +20 dB, and a level maps to the ramp's entry `round((dB + 160) / 160 × 255)` clamped to 0 to 255, so the ramp covers -160 dB (the entry 0, nearly black) to 0 dB (the entry 255, pale yellow). That range is a reading of the design, which leaves it open: music sits between -40 and -120 dB and the quantization noise of 16 bits at -130 dB per bin (4,096 points), so it shows. The ramp is the magma of matplotlib: 256 entries of `colormaps.py` of BIDS/colormap (the file's license comment, "released under the CC0 license / public domain dedication … We would appreciate credit", was read from the file on 2026-10-28), each value times 255 rounded to the nearest, halves up. [`THIRD-PARTY-NOTICES.md`](../../THIRD-PARTY-NOTICES.md) carries the credit and the license comment; `make_notices.py` generates it from `scripts/release/licenses/matplotlib-colormaps.txt` (`--fetch` pins the file by SHA-256), and `--check` passes.
- **Colors beyond the ramp: none,** so the validator was not run again. The cutoff line and the marks on the spectrogram are white strokes on a dark halo (neutral), the waveform and the single spectrum line take the accent color as the line graphs do, the per-channel spectrum takes the six validated hues of the category charts (gray beyond six), and the cutoff line of the spectrum is the text color.
- **The cutoff** is a dashed line on the spectrogram (horizontal, labeled with its frequency) and on the spectrum (vertical, labeled), at `SpectralCutoff.Frequency` of the combined spectrum; its figures are in the hover when the pointer is within two rows of it (`MeasurementText.Cutoff`, the text the command line prints, after "Spectral cutoff: ").
- **Finding a frame by time (`SampleLocator`).**
  - **Why not exact.** No node, series or record holds the sample position of a frame; the tree has byte offsets. The design asks for new GUI code, so the lookup uses what a stream reports: the byte offsets of its frames (the first per-frame series' x values), its sample count (`StreamInfo.Samples`) and the measured positions.
  - **Where the frames start.** The frames cover `Total` = `StreamInfo.Samples` samples from `Base`, the end of what the units cover (first position, samples and the samples the gaps skipped, those of a lost last unit included and those of a lost first unit left out) less that count: 4,096 for the cut `flac/built-first-frame-removed-md5-zero.flac`, 0 for `monkeys-audio/built-seek-first-entry-off.ape`, whose first frame failed to decode, and 2^24 for a fragment cut there. Where the measuring stopped early the end is not the stream's, so `Base` is the first measured position; a stream that states no sample count takes the measured samples and the gaps. A first version spread the end over the frames from position 0, which put every click of a late stream on the last frame.
  - **The reading** is that frames last equally long, but the last, as the per-second graphs already assume: position p of N frames and T samples is in frame floor((p - Base) × N / T). With the true length F, (N − 1)F < T ≤ NF, so (p - Base) × N / T exceeds (p - Base) / F by less than 1: the answer is exact where the last frame is full and otherwise the true frame or the next one, never an earlier one. A stream of frames of different lengths (FLAC's variable block size) can be off by more.
  - **Gaps** lie inside the span, since the measured positions count the samples a gap skipped, so a gap moves no frame and the bound holds across it, as it does for the rest of the stream. It holds only where the stream's sample count includes the samples of the frames the decoder lost.
  - **A frame's mark.** The estimate of a frame's first sample is never later than the true one and less than one frame earlier, so the mark of a frame selected in the tree can be a column early. A frame selected by a click on the panel keeps the clicked column as its mark, so the picture shows where the pointer was. The tests hold both bounds over every position of streams of 25 frames with each length of the last, a late origin (4,096 and 2^24), a gap, the stop, edges, clamping, the inverse (`PositionOfFrame` of a frame's offset leads back to the frame), 128-bit arithmetic for 2^42 samples, and the case of no frames.
  - **A column's time** is the middle of its samples: the grid's origin is the first position rounded down to a whole hop (the measurer's own rule), a column covers `HopsPerColumn × HopSamples` samples. The mark of a selected frame is the column that holds the frame's first sample.
  - **PCM** (WAV, Wave64, AIFF) has no frames: the panels draw and hover, a click selects nothing. A byte position would be exact there (data start and block alignment), but the stream does not state where its data starts, and the tree would need the data chunk's node.
  - **Not done:** an exact lookup would need the frame's first sample in the report (the session's `CodedFrame.FirstSample` has it); it is a change of the model, for a later step if the one-frame bound is found to matter.
- **Rounding and text.** Times in the hover are in tenths of a second, truncated ("0:00.5"); frequencies are the middle of a row to the nearest hertz (43.07 Hz rows at 44.1 kHz); levels of the spectrogram are whole dB, of the spectrum tenths. The y axis of the spectrum is a multiple of 20 dB above the loudest row and below the quietest (at least 60 dB between), the x axis of the spectrogram and the waveform nice steps from 0.1 s to hours.
- **Keyboard and automation:** as the design says and the existing graphs do (see [`docs/gui.md`](../gui.md#audio-panels), "Audio panels"); the spectrogram's cursor starts on the cutoff's row. The graph's help text lists the axes, the cutoff and what the cursor is on, which a test reads.
- **Not changed:** the JSON, the text and CSV writers, the host, the core, the parsers, [`CLAUDE.md`](../../CLAUDE.md). [`docs/plan.md`](../plan.md)'s GUI list names the panels and the captions; the README mentions the panels.

### Measured

- **The drawing,** in the headless test with software drawing on this machine, over grids of 1,024 columns and 512 rows (8 channels for the waveform and the per-channel spectrum): 58 ms for a frame of the spectrogram and 49 ms for a pointer move (which draws one), 33 and 32 ms for the waveform, 17 and 11 ms for the spectrum. The tests hold a frame to the 500 ms of the other graphs and a move, which draws one frame, to 250 ms, the design's speed target for a pointer move.
- **Tests:** `Encspect.Gui.Tests` pass in full; the new tests are `AudioPanelTests` (the captions, the panels, the hover, the click, the keys, the automation text, the ramp, the drawing and its speed), `SampleLocatorTests`, the renamed `DecodeAudioTests`, a case in `CapitalizationTests` for the Audio labels, and `ScreenshotTests.RendersTheAudioPanels` (before decoding, the spectrogram with its cutoff hovered and a frame selected, the spectrum, the waveform, the figures, the waveform and the spectrum of six channels, and a sweep, in light and dark mode); `Encspect.Tests.Decoding.DecoderSessionInvariantTests` holds the invariant.
- **Not done in step 4:** loudness and true peak (step 5, with the "Loudness" panel), `sox`, the TTA decoder, a locator exact for streams of frames of different lengths, and a run of the dataviz validator (no color was added).

## As built: step 5

Step 5 (loudness and true peak) follows the design; where the text left something open, was ambiguous against the code or was wrong, the reading closest to the intent was taken and each is listed here. Nothing departs from the architecture; no finding code is new.

### Departures and readings

- **The maximum momentary loudness is taken every 20 ms.** The design says blocks every 100 ms, and Tech 3341's test 13 (a burst of 400 ms that starts at every multiple of 20 ms, maximum M = -23.0 +-0.1 LUFS for each of 20 files) cannot be met with a window that slides in steps of 100 ms: a burst 50 ms off the grid reads 0.58 dB low. So the meter sums squares in granules of a fifth of 100 ms (`(k * ((rate + 5) / 10) + 2) / 5` samples from the start of a run, so that every fifth boundary is a multiple of the step the Recommendation's blocks use), and the momentary loudness is read after each granule from the last 20. The gating blocks (400 ms, 75 % overlap), the short-term values of the loudness range, the series and the maximum short-term loudness stay on the 100 ms grid. The maximum momentary loudness of a stream can therefore read higher than a meter that reads it every 100 ms (FFmpeg's `ebur128`, libebur128 polled once a block) by up to 0.58 dB on a short burst; on the lossy-derived files and the synthetic ones the cross-check finds 0.05 LU at most against libebur128 polled at the same 20 ms.
- **Nothing but a ring of 150 granules is kept.** The design's histograms of 0.01 LU (two, 160 KB each, a count and an energy sum a bin) and the series of at most 1,024 points are as designed; the filtered audio and the blocks are not kept, only the weighted sums of squares of the last 150 granules (3 s). The histograms are made with the first block of 400 ms, and the work of making them (2^18 units) is charged with the stream's first samples, as the spectrum's big arrays are.
- **The record.** `LoudnessFigures` and `TruePeakFigures` (in `Measurements.cs`) hold tenths of a LUFS, of a LU and of a dBTP (`NoLevel` for minus infinity), the channel weights in hundredths, `LoudnessAbsence` for a figure without a value (`TooShort`: fewer than 400 ms or 3 s between gaps; `BelowGate`: blocks, none above -70 LUFS), the numbers of gating blocks (all, above the absolute gate, above both) and, besides the design's figures, the 10th and 95th percentile of the loudness range in LUFS. `NotMeasured` carries the reason that the design puts in a `NotPossible` status: it belongs to the loudness or the true peak and not to the record, whose other figures are measured: below 8,000 Hz (`loudness needs a sample rate of 8,000 Hz or more`), at 0 Hz (`the sample rate is not stated`, for the true peak too), and for three or more channels without stated positions (`the channel positions are not stated`; one channel and two channels without positions are measured as mono and as left and right, a stream of LFE alone has `the stream holds no channel that loudness includes`).
- **The short-term series** has the end of the 3 s window of the first value a point covers as its x (the first point is at 3.0 s), seconds from the first measured sample; a silent stretch reads -70 LUFS (a series cannot hold minus infinity); a point after a gap starts a new point (two values across a gap are never averaged while the series is still unmerged). It is kept as a `Series` of `LoudnessFigures`, with its description, and the JSON writes it as `x` and `values` arrays.
- **Rounding.** All loudness figures are tenths, rounded to the nearest, halves up, from the deterministic logarithm: `floor(100 log10 z - 6.91 + 0.5)`. The loudness range is rounded once, to the nearest tenth, from the ratio of the two percentile energies: `floor(100 log10(high / low) + 0.5)` (the first version rounded each energy to hundredths and the difference again: 10th percentile -19.997 LUFS and 95th -14.951 LUFS are 5.046 LU apart and read 5.1; one rounding reads 5.0). Past the cap of values, on the histogram, the energies are the percentile bins' mean energies (sum over count), so the range is not rounded to the 0.01 LU of a bin first, and the low and high values reported with it are the same mean energies, as on the exact path.
- **True peak.** The sample peak is always part of it (libebur128 does the same): the Annex's 48-tap filter has its output instants at 1/8, 3/8, 5/8 and 7/8 of a sample from the input's, so the original samples are not among them. The 2 times oversampling takes phases 0 and 2, positions 1/8 and 5/8; the design's open question is answered by the Tech 3341 signals 15 to 19 at 96 kHz (see Measured). A window of 128 outputs is skipped when the largest of the 11 + 128 samples it reads times 2.03 (the largest sum of absolute taps rounded up, 2.0228) and a margin of 2^-46 cannot exceed the peak found so far; the result is identical, which a test holds against the scalar loop that skips nothing. At 192 kHz and above the figure is the sample peak and no filter runs.
- **Weights.** The channel weights are `LoudnessWeights` as the design reads Table 4, with one addition the design left open: two channels that state a `Discrete` speaker are left and right (1.0), as two channels with no layout are; three or more with a `Discrete` among them are not measured.
- **Work.** Loudness 8 units a sample of a measured channel (an LFE is charged and not filtered); true peak 38 units at 4 times, 30 at 2 times (it was 22: see Measured) and 4 at no oversampling (the design's 1 for the sample peak did not cover the conversion to doubles and the scan: 3.3 to 3.8 times the reference's time per unit; the weight of 4 gives 0.8). The first block of a stream also charges 2^18 units for the histograms.
- **Text.** The lines follow the order of the Broadcast Wave `bext` chunk's loudness fields (integrated loudness, loudness range, maximum true peak level, maximum momentary and maximum short-term loudness); the true peak has a sign on a positive value and the figure of each channel in parentheses; `Loudness: not measured (...)` stands for the first two and the maxima. The design's example showed three lines.
- **CSV and JSON.** The three columns are as designed (`Maximum True Peak Level (dBTP)`, `Integrated Loudness (LUFS)`, `Loudness Range (LU)`, in tenths with one decimal, empty where the stream has no figure) and are numeric fields, so they are never guarded. JSON `loudness` and `truePeak` are described in [cli.md](../cli.md).
- **The GUI's Loudness panel** (`LoudnessGraph`, `GraphView.Loudness.cs`) is one line of the short-term series over time with the integrated loudness as a dashed line and a header of the figures; it is offered for a stream of 3 s or more (the others have the figures in "Figures", which lists the five new lines too). Its points are placed by their times (the middle of the stretch each covers), so a stretch lost to a gap shows as a longer step of the line; a gap is not marked otherwise. See [gui.md](../gui.md).
- **The EBU set:** `tech.ebu.ch` serves the test-set zip to a browser and answers scripted requests with 403 (the Tech 3341 PDF downloads), so the project lead downloaded version 5 (30 March 2016, 70 WAV files) once, and its only address in CI is the private repository's copy, pinned by SHA-256 in `check_ebu_loudness_set.py`. Its readme allows the material to be used "only for technical testing purposes", so it is never committed. The script runs the analyzer on the real files in the measurement cross-check job: 71 figures of every case in the set, all within the documents' tolerances on the first run, the authentic programs included (Tech 3341 case 7 and Tech 3342 case 5 read -23.0 LUFS and 5.0 LU, case 8 and Tech 3342 case 6 -23.0 LUFS and 15.0 LU). The Tech 3341 and 3342 signals of the documents' Tables 1 are also generated in the tests (cases 1 to 6, 9, 10, 12, 13, 15 to 23, and the per-reading cases 11 and 14 as one stream for each reading), so the tests hold them without the token. Tech 3341 case 6's 5-channel file has no channel mask in its WAV header, so by decision 18 it is `not measured`; the 6-channel WAVE_FORMAT_EXTENSIBLE file is the case that is checked.
- **Cross-check tolerances** differ from the design's in two places, both measured: FFmpeg's true peak (one decimal; the difference is compared in whole tenths, both limits included, and printed for every fixture with FFmpeg's version) may lie 0.3 dB under the analyzer's (the design allowed 0.1: the Annex 2 filter's ripple lifts the analyzer's figure for a sine at 4.3 kHz of -6.02 dBFS to -5.8, where FFmpeg's resampler reads -6.0), and libebur128's true peak is held to 0.7 dB (its 49-tap windowed sinc differs from the Annex filter by 0.58 dB on wideband noise); the loudness range is compared only from 40 short-term values on (four files reach it: the two added in review, `loudness-range-steps-8000` and `loudness-range-gates-8000`, are 30 s and 45 s long, the second so that its range does not depend on the sampling of the short-term loudness), since libebur128 takes them once a second and FFmpeg's start with a window that is not yet full.
- **Licenses.** `KWeighting.Derive` follows libebur128 v1.2.6's `ebur128_init_filter` (the parameters of the two filters and the bilinear transforms, with `DetMath`'s tangent and power in place of the C library's); the source file, [`THIRD-PARTY-NOTICES.md`](../../THIRD-PARTY-NOTICES.md) and `scripts/release/licenses/libebur128.txt` carry its MIT notice, and `make_notices.py --fetch` checks the `COPYING` at the pinned tag by SHA-256. The gating, the histograms' layout (0.01 LU bins from -70 to +30 LUFS, a count and an energy sum, against libebur128's 0.1 LU bins of counts), the granules and the true peak are written from the Recommendation and the EBU documents. FFmpeg's source was not read.
- **Articles.** New: `loudness`, `loudness-range`, `sample-peak-and-true-peak`; updated: `measurements`, `levels`, `bwf-broadcast-extension`, `replaygain`, `dialogue-normalization`, `itunes-metadata` and `usac`, each with a sentence that a measured loudness is another figure than the stated one.
- **Not done in step 5:** `sox` (not installed), a run of the CI image's FFmpeg 8.0.1 (the cross-check ran with 6.1.1), the NativeAOT comparison on all fixtures is in Measured.

### Review fixes

An independent review of step 5 found the following; each is fixed with a test, and the tests that guard a bug were run against the planted bug.

- **Tests that catch what they claim to.** The skipping of the true peak is held to the scalar loop on the interpolated peak alone (`InterpolatedPeak`, not the sample peak that hid a late click), on bursts of an fs/4 sine at 45 degrees after quiet noise and silence, at 4 and 2 times oversampling, 15 offsets, 3 silences, 3 burst lengths and 4 block sizes (540 cases a factor); planting "skip the next window too" fails it. The flush of the loudness filter is held by `TheRawGranuleSumsOfAnImpulseAndSilenceDoNotDependOnTheBlocksAndHashToAConstant`: the raw doubles of every granule's weighted sum and of the maximum momentary energy, for noise, an impulse and silence at 48 and 44.1 kHz, hash equal for blocks of 4,096, 777, 1,000, 5,000 and 16,384 samples and to a pinned constant; planting a flush at the start of each block fails it.
- **Wording.** The maximum momentary loudness is taken every 20 ms in the description, the record's comment and everywhere else (the article, [cli.md](../cli.md) and [gui.md](../gui.md) were right); a stream that a stop or a budget ended early says "the part of the stream that was measured is shorter than 400 ms" (or 3 s), not that the stream is shorter; the range's text for values under the gate says "every short-term value".
- **The absolute gate** is `energy > AbsoluteGate` at both places (BS.1770-5 and Tech 3342 both say "above"); the short-term values used `>=` before. `IsAboveAbsoluteGate` is tested at the gate and one ulp either side.
- **The top of the histograms.** Superseded by exact gating (Gate 3): the values are kept and compared on their own, so a loudness above +30 LUFS is gated and ranked like any other; the histograms (used past 131,072 values) run to +80 LUFS, above anything the samples can reach. A test measures a sine at +40 dBFS and the Gate 3 input `top-bin.wav`.
- **The loudness range is compared with the other tools on four files** (`synthetic-long-bursts-48-seconds`, `loudness-steps-8000`, and the new `loudness-range-steps-8000` of 30 s with a range of 15 LU and `loudness-range-gates-8000` of 45 s with both gates at work); the gates fixture has a 20 s plateau at its low end because libebur128 takes the short-term loudness once a second, and a range across short steps depends on that sampling (a first version of it read 12.0 against the model's 14.7 in libebur128). Differences: 0.50 LU (libebur128), 0.10 LU (FFmpeg 6.1.1).
- **The FFmpeg true-peak limits** are compared in whole tenths (-3 to +7), both included, and the script prints for each fixture FFmpeg's version, both figures, the difference and the margin. The worst case, +0.7 dB on `synthetic-white-44100`, sits on the limit; FFmpeg 8.0.1 has not been run, the tolerance is unchanged, and the CI log shows the margin.
- **The EBU set** is pinned (see above); without a pin the job would print a `::warning::` and build nothing. The script's file name patterns are checked against version 5 of the set.
- **The memory test of chained streams** bounds two figures: the report keeps 61.8 MB more with measuring (14.7 MB without), under 64 MiB of records and 4 MiB of other state, and the analysis holds 0 bytes above the heap it starts and ends with, under 8 MiB of working state. It first bounded the peak less the peak without measuring, which could not hold: each peak is read from the heap before its analysis, which the leftovers of earlier work make differ between runs, so the plain peak read 15.3 MB on the build machine and 1.1 MB on ubuntu-26.04 (below the 14.7 MB its own report keeps), and the same 76.8 MB peak passed here and failed in CI (the earlier 76.7 MB reading was the same). The histograms stay allocated with the first block: it saves 320 KB for every stream shorter than 400 ms (many short chained streams), at the price of one condition.
- **The WAVE memory test (`DecodingAndMeasuringALongWaveFileHoldsNothingPerSlice`) failed on three CI runners** at 8.95 to 26.25 bytes per further slice (macOS, ubuntu-arm and ubuntu x64), with `isMeasuring: False` never failing. Nothing in the measuring path is held in proportion to the length.
  - **Evidence:** the state held at the last slice (`Live` read inside the sink, less the heap with the report alive) was 3,655,632 bytes at 160 slices and 3,655,280 at 640, 3,655,216 at 1,280 and 3,655,184 at 2,560 (-0.19 per further slice), the same in 16 consecutive readings under a load of three spinning processes and with `TieredCompilation` off or call counting never starting. Consecutive collections in one reading differ by about 100 bytes.
  - **Phase:** at other ratios the bounded structures are in other phases: the held state is 3.48 to 3.83 MB between 40 and 960 slices and what is kept (what the report takes over from the measurers) moves the other way, held plus kept being 4.01 MB at every length. At 160 against 640 (a factor of 4) the phases are the same, so a phase is not the cause of the CI figures.
  - **Cause:** the reading, not the code. A bound of 8 bytes over 480 further slices is 3.8 KB, below the 8 KB of an allocation context and far below the 64 KB to which `Live` makes two collections agree; the CI figures are 4 to 13 KB. The mechanism of that residue on the runners was not reproduced locally (4 processors; load; tiering).
  - **Change:** the test reads at 160 and 2,560 slices (a factor of 16, the same phase), where 8 bytes a slice is 19 KB, and also bounds the held state alone (5 MB measuring, 0.5 MB without; 3.66 MB and 0.2 MB measured). A list that gains 8 bytes in `StreamMeasurer.Write` reads 13.07 per further slice (3,656,656 and 3,688,016 bytes) and fails it; the plant is reverted.
- **Articles.** `loudness-range` no longer says that DR has no open specification, nor that the range "can read misleadingly high"; `replaygain` no longer says that a ReplayGain peak is a sample peak.
- **The Loudness panel** places its points by time (the middle of the stretch each covers), so a gap is a longer step of the line, and finds the point under the pointer by time; a test covers a gap, and the panel is in the screenshot tests (light and dark).

### Measured

Same machine as the earlier steps (Xeon at 2.80 GHz, 4 vCPUs, .NET 10.0.401, JIT), under the machine lock (`flock -x`), `MeasurementWorkTests` interleaved with the FLAC reference, median of five rounds.

- **Loudness alone:** 3.6 to 4.7 ns a sample of a channel at every rate from 8 to 192 kHz and for noise, a square wave, zeros and an impulse (the design's prototype: 4.6 ns); the ratio to the reference's time per unit at the weight of 8 is 1.2 to 1.6.
- **True peak alone,** noise and a full-scale square wave, where nothing can be skipped: 10.3 to 12.4 ns a sample of a channel at 4 times (22.4 ns/12.5 ns in the design's prototype for x86-64-v2/v3 with 256-bit lanes; 128-bit lanes here, by the rules), 8.3 to 8.7 ns at 2 times, 1.3 to 1.5 ns at no oversampling; ratios 0.7 to 0.95 at 38 units, 0.8 at 4. At 2 times the filter was one chain of 12 dependent additions and cost as much per sample as the 4 times loop; the weight of 22 gave ratios of 1.0 to 1.4 (2.11 in the nightly run on a macOS Intel machine). The 2 times loop now computes two outputs at a time (same sums, same figures) and takes 57 to 70 % of the 4 times loop's time per sample (two measurements, 8.3 to 9.5 ns against 11.3 to 12.3 ns); the weight is 30, which gives ratios of 0.72 to 0.81.
- **Everything together** at 44.1 kHz in stereo, noise: 27.7 ns a sample of a channel (the spectrum 11 to 13, the levels 1.5 to 2, loudness 4.5, true peak 10), ratio 0.93 at the sum of the weights (23 + 5 + 8 + 38 units; 23 + 4 + 8 + 38 before the levels' weight became 5); the design's estimate was about 44 ns.
- **Determinism:** the pinned hashes (the K-weighting coefficients of 12 rates, the loudness of three streams of 12 s at 48, 44.1 and 11.025 kHz with an impulse and silence, the raw true peak after each piece of 777 samples at the three oversamplings) agree under the JIT defaults, `DOTNET_EnableHWIntrinsic=0`, `DOTNET_EnableAVX2=0` and `DOTNET_TieredCompilation=0` (204 measurement tests, goldens and model comparisons included), and `scripts/check_aot.sh` (NativeAOT for linux-x64 against the JIT, `--json --measure`) reports the same on 8,399 inputs; the vector loop, the scalar loop and the skipping give the same bits. The 68 manifests of the cross-check were compared to libebur128 and FFmpeg: largest differences 0.05 LU (integrated, maxima), 0.50 LU (loudness range against libebur128, 0.10 against FFmpeg, on the 4 files that have 40 short-term values), 0.0 dB (sample peak), 0.58 dB (true peak against libebur128) and -0.2/+0.7 dB (against FFmpeg 6.1.1).
- **The EBU cases** (generated, 48 kHz): every one of Tech 3341 cases 1 to 6, 9 to 14 and 15 to 23 and Tech 3342 cases 1 to 4 is within its tolerance; the true peaks read -6.0, -6.0, -6.3, -6.0 and +3.0 dBTP for signals 15 to 19 (at 44.1, 48 and 96 kHz alike) against -6.0, -6.0, -6.0, -6.0 and +3.0 +0.2/-0.4, and -0.2, -0.1, -0.3 and -0.1 for signals 20 to 23 (the synthesis of the burst, a Kaiser-windowed sinc lowpass at 0.45 of the rate, is this test's own; signal 22 has 0.1 dB of margin).

## Step 6: silence stretches and clipping at the bits in use

Status: built (milestone 0.2, item 5 of [plan.md](../plan.md#02-lossless-complete); the lead took all four recommendations on 2026-11-10; see [As built: step 6 levels](#as-built-step-6-levels)). It completes two figures of [Levels](#levels) that step 2 left open (see [As built: step 2](#as-built-step-2)): a minimum length for the stretches that count as digital silence, and clipping at the extremes of the bits in use. Both stay in `LevelsMeter`, need no decoder or parser change and raise no finding (decision 6). The open decisions are at the end of the section, each with a recommendation.

### What is wrong today

- **Silence.** `SilentAtStart` and `SilentAtEnd` count any run of zero frames, however short: 24 of the 98 measured goldens read "1 sample at the start" or "at the end", a sine that starts at phase 0. Silence inside the stream has no figure at all; `ZeroSamples` counts every zero frame, a sine's zero crossings included, which is why it is not called silence.
- **Clipping.** The extremes are those of the declared width. The most negative code, -2^(B - 1), has every low bit 0, so it is the same at any number of bits in use; the most positive code is 2^(B - 1) - 2^k with k low bits unused. 16-bit audio in 24-bit samples clips at 0x7FFF00, which today is not an extreme, so only its negative runs count. The same holds for 8-bit audio in 16 bits, a 20-bit WAV whose low 4 bits are 0, a 12-bit AIFF, and float streams whose every sample is a 16-bit or 24-bit value (they top out at 32,767/32,768, never at 1.0).

### (a) Digital silence: stretches of at least 10 ms

- **The definition:** digital silence is a stretch of consecutive sample frames that are exactly 0 in every measured channel (per channel: samples that are 0) and that lasts at least the minimum. One definition for every figure under the name: the stretch at the start, the stretch at the end and the stretches anywhere.
- **The minimum: 10 ms, as samples from the stream's rate,** `MinimumSilentStretch = (rate + 99) / 100` in integers (the ceiling of rate / 100): 80 at 8 kHz, 221 at 22.05 kHz, 441 at 44.1 kHz, 480 at 48 kHz, 1,920 at 192 kHz. The figures state it in samples (`minimumLength`), as clipping states `minimumRunLength`.
  - **Why time and not samples:** a fixed count would mean 64 ms at 8 kHz and 2.7 ms at 192 kHz for 512 samples, so the same edit would read differently at different rates.
  - **Why 10 ms:** a tone rounds to 0 for about 1 / (2π f A) seconds around each zero crossing, A being its amplitude in least significant bits. At 20 Hz that is 10 ms for A = 0.8, so no tone of 20 Hz or more that reaches one least significant bit makes a stretch; what remains is a signal below the format's resolution, which is digital silence in the samples. 1 ms would count the crossings of a 20 Hz tone up to about 8 least significant bits (-72 dBFS in 16 bits); 100 ms would miss a stretch as long as one lossy frame (1,152 samples, 26 ms at 44.1 kHz) once lossy decoders arrive in 0.3. It also matches the cross-check already in place: `silencedetect` runs with `d=0.01`.
  - It is a convention of this design, not a specification's; the `digital-silence` article says so, as `clipping` says of its 3 samples.
- **Start and end (decision L1):** the stretch at the start counts when it reaches the minimum, otherwise it reads 0; the same at the end. The 24 goldens with 1 sample then read none. The alternative is to keep them exact (every leading zero frame); see L1.
- **New figures,** per channel and for the stream (frames in which every measured channel is 0), named like the clipping runs:
  - `SilentStretches`: the stretches of at least the minimum, those at the start and end included;
  - `SilentSamples`: the frames in them, the design's "in total";
  - `LongestSilentStretch`: the longest, in samples.
  - `SilentAtStart`, `SilentAtEnd` and `ZeroSamples` keep their names and places; `ZeroSamples` keeps counting every zero frame without a minimum.
- **Short zero runs inside music** are not counted apart: `ZeroSamples` less `SilentSamples` is that count, and a figure of its own would only restate it. The article says how to read the two.
- **Gaps:** a stretch ends at a gap, as a clipping run does, and each part must reach the minimum on its own (the samples lost in the gap are not known to be 0). The stretch at the start ends at the first gap and the one at the end starts after the last, as built. Trimmed and withheld positions are not measured, as for every level.
- **A stream without a rate** (0 Hz, which has its levels) has no time for the minimum: its stretch figures, the start and the end are not measured (`null` in JSON, "not measured, the stream states no sample rate" in the text); `ZeroSamples` is. Today such a stream reads its start and end; nothing legitimate has a rate of 0.
- **A measurement that stops** (`Stopped`) ends the open stretch where it stopped, as the end today.
- **How it is counted, in one pass and exact:** any run of m or more consecutive samples covers an index that is a multiple of m. Per piece, the stretch carried from the last piece is extended with `IndexOfAnyExcept(0)` (the piece's leading zeros, computed today); inside the piece only every m-th sample is read, and where it is 0 the run around it is found with `LastIndexOfAnyExcept(0)` and `IndexOfAnyExcept(0)` and counted if it reaches m; the trailing zeros (computed today) stay open into the next piece. The reads beyond today's are 1 in m samples (at most 1.25% at 8 kHz) and one pair of searches per probe that lands on a zero, which quiet audio with half its samples 0 makes at most once in 2m samples. The joint stretches use the OR of the channels (`_any`), floats their zero flags, as today.

### (b) Clipping at the extremes of the bits in use

- **The bits in use** are the declared width less the stream's Low Bits Unused (the trailing zeros of the OR of every sample of every measured channel), the figure step 2 reports; for floats, 16 where `HasOnly16BitValues` holds for the stream, 24 where `HasOnly24BitValues` does, and none otherwise. The extremes are then -2^(B - 1) and 2^(B - 1) - 2^k for integers (k the low bits unused), and -1.0 and 1 - 2^-15 (or 1 - 2^-23) for floats; without a grid, floats keep "at or beyond ±1.0".
- **The floor: at least 8 bits in use (decision L2).** With fewer, the trailing zeros come from the signal more often than from padding: a square wave between +16,384 and -16,384 in 16 bits has 14 low bits unused, and its +16,384 would be "the extreme of 2 bits in use". Below 8 bits in use the extremes stay the declared width's, as today. With 8 or more, the positive extreme is within 0.07 dB of full scale (20 log10(1 - 2^-7)), so nothing far from full scale can count as clipped.
- **Known only at the end, measured in one pass, exact.** A positive extreme 2^(B - 1) - 2^j has exactly j trailing zeros, so it can only be the extreme of the bits in use when the stream's final Low Bits Unused is j. The meter keeps the stream's running OR (one OR per piece and channel, which `Scan` computes already) and counts positive runs at the extreme of its current trailing zeros:
  - the running trailing zeros only fall; when they fall (at most once per bit of width, and in practice within the first samples), the positive runs counted so far and the open positive runs of every channel are dropped: they were at a code that is no longer an extreme;
  - nothing is missed: before the fall every sample had more trailing zeros than the new extreme has, so none was at it;
  - the negative runs are untouched, since -2^(B - 1) is the extreme at every shift;
  - the counters are kept per sign per channel (three more longs each), and the figures add them up as today;
  - floats do the same with the stream's running `HasOnly16BitValues` and `HasOnly24BitValues`, which also only fall: 1 - 2^-23 is not a 16-bit value and 1.0 is neither, so the same argument holds.
  - The order of channels and pieces does not matter, since only "has any earlier sample fewer trailing zeros" does, and the result is the same for every cutting of blocks, which the tests check.
- **Rejected:**
  - **Tracking runs at every candidate shift and picking at the end:** also exact, but 3 × 32 counters per channel and a power-of-two test per sample near full scale, for the same result.
  - **The declared valid bits** (`wValidBitsPerSample`, AIFF's sample size): a claim of the file that the decoders ignore (see [WAV, Wave64 and AIFF](#wav-wave64-and-aiff-a-pcm-decoder)) and that FLAC and the other lossless formats do not have; the measured bits in use cover padded audio whatever the header says.
  - **The low bits per span of 32 samples** ([lossywav-detection.md](lossywav-detection.md#the-measurement)): a run of one constant value sets its own span's count (a span of 0x400000 has 22 low bits unused, so it would be "clipped"), the problem the thin-span rule of that design exists for.
- **Mixed shifts across a stream** (lossyWAV zeroes a different number of low bits per block): the stream's bits in use are those of the block with the fewest zeroed bits, so a block with more zeroed bits clips below the stream's positive extreme and is not counted there. Whether lossyWAV keeps a clipped input at the block's largest code is **unverified**; the `clipping` article and [wav.md](../formats/wav.md) name it under what is not covered.
- **G.711:** A-law and µ-law decode to codes from a table whose largest magnitude is set by the table, not by the bits in use; their clipping is not covered (their scaling to 16 bits is **unverified** here; see [Unverified claims and estimates](#unverified-claims-and-estimates)).
- **Reported:**
  - JSON: `clipping.bitsInUse`, beside `minimumRunLength`, for every stream: the declared width where nothing is padded, the bits in use otherwise, `null` for floats without a grid. Always written, so the shape does not depend on the audio.
  - Text: where runs exist and the bits in use differ from the width, "at the extremes of the 16 bits in use" replaces "at full scale"; "none" stays "none", since the Low Bits Unused line follows.
  - The description (`ClippingDescription`) says which extremes are counted.

### Cost, memory and determinism

- **Work:** the weights stay 5 units an integer sample and 14 a float one. The clipping scan is entered for pieces that reach the positive extreme of the bits in use, as a 24-bit stream reaching 0x7FFFFF enters it today; the silence adds the strided probe. `MeasurementWorkTests` gains three cases: quiet noise with half its samples 0 in runs of 1 to m - 1, stretches of exactly m alternating with single samples, and a 16-in-24 square wave at 0x7FFF00 and -0x800000.
- **Memory:** per channel and for the joint silence, the stretch counters and per channel the split clipping counters (under 100 bytes each); no array, nothing per stretch. `StreamMeasurer.EstimateBytes` adds them; the 65,535-channel header test holds the estimate.
- **Determinism:** integers and exact comparisons only (the float extremes are exact doubles compared with `==` and `>=`); counts in samples. `TheLevelsOfSyntheticStreamsHashToConstants` gets new constants in the same change, and the cases of `ARunOfAnyLengthIsCountedOnceWhereverItEnds` run again at a shifted extreme and for stretches across pieces of 16,384.

### Model, goldens, CSV, GUI, docs

- **The model** (`levels_of` in `measurement_model.py`) works both figures out from the final OR and the decoded samples directly, with no running state, so it checks the analyzer's dropping of runs from a different path.
- **Goldens:** every file with measured levels changes in JSON (`clipping.bitsInUse`, `digitalSilence.minimumLength`, `stretches`, `samples`, `longestStretch`): the 98 measure goldens and their manifests. The text changes where a stretch or a start or end changes, the 24 with 1 sample included. No other figure may change; a script compares old and new goldens with the new fields removed and the 24 known values set.
- **CSV (decision L3):** `Clipping Runs` and `Digital Silence Stretches`, the stream's counts of the first audio stream, after `Sample Peak (dBFS)` and before `Changes of Low Bits Unused`, so the level figures stand together; numbers, empty without `--measure`. Every test that counts the CSV's columns changes. **Gate 0.2:** the true peak moved next to the sample peak, then `Clipping Runs`, then the two loudness columns, then the silence and low-bits columns, so each figure stands beside its related figures.
- **GUI:** no new panel or control. "Figures" shows the text lines, so the new wording arrives there; `CapitalizationTests` is unaffected (the line names do not change).
- **Text:** "Digital Silence: 3 stretches of 10 ms or more, 1.5 s in all, the longest 1.0 s; 0.5 s at the start, none at the end", and "none" where there is no stretch; `Zero Samples` unchanged.
- **Articles,** each under 400 words: `digital-silence` rewritten around the minimum (why 10 ms, the start, the end and the stretches, zero samples against silence, gaps, the new fixture's figures); `clipping` replaces its "Low bits unused" paragraph with the extremes of the bits in use, the floor and what is not covered (lossyWAV's blocks, G.711); `bit-depth-usage` gains one sentence defining the bits in use and a link to `clipping`.
- **Docs:** [cli.md](../cli.md) (the lines and the CSV columns), [gui.md](../gui.md) (nothing beyond the example line, if any), [development.md](../development.md) (fixtures, the model, the cross-check), and an "As built: step 6 levels" section here; [plan.md](../plan.md) marks item 5 done.

### Fixtures and tests

- **Synthetic FLAC files with WAV twins,** made by `make_measurement_fixtures.py` like the step 2 ones:
  - `levels-clipping-16-in-24`: 24-bit stereo, 16-bit noise shifted left by 8, with runs at 0x7FFF00 (3 and 50 samples, one across a block boundary) and at -0x800000 (4), a run of 2 at 0x7FFF00 (not a run) and one of 3 at 0x7FFE00 (not an extreme): both signs count, `bitsInUse` 16.
  - `levels-clipping-bits-in-use-falls`: 24-bit mono, first 16-in-24 with a run of 5 at 0x7FFF00, then 20-in-24 with a run of 5 at 0x7FFFF0, then one odd sample: the bits in use end at 24, neither positive run counts, the negative ones do.
  - `levels-clipping-20-in-24`: the same without the odd sample: the bits in use end at 20 and only the run at 0x7FFFF0 counts.
  - `levels-silence-stretches`: 22,050 Hz stereo, two tones with an envelope and a quiet undithered passage whose zero crossings make runs under the minimum; frame stretches of 220 and 221 samples (the ceiling: only the second counts), 1 zero frame at the start (reads none), 1,000 at the end; a stretch of 2,000 in the left channel only (per channel, not the stream).
  - `levels-silence-stretches-gaps`: 44.1 kHz noise in blocks of 1,024 with two removed: 300 zero frames end the block before the first gap and 300 start the block after it (two parts under the minimum: no stretch), 500 end the block before the second gap (a stretch). A stretch at the start that ends at a gap under the minimum needs a block shorter than it, so a unit test covers it.
  - The existing `levels-silence-positions` (1,000, 500 and 2,000 at 44.1 kHz) then reads 3 stretches; `levels-low-bits-24-in-16` keeps 0 runs with `bitsInUse` 16.
- **Unit tests** (scripted decoders in `MeasurementLevelsTests`): the floor (+32,512/-32,768 in 16 bits counts both signs at 8 bits in use; +16,384/-16,384 counts nothing); floats on the 16-bit grid with runs at 32,767/32,768 and -1.0, then a 24-bit value, then a value of 1.0 or more; a rate of 0; 8 kHz (minimum 80); every cutting of one stream into blocks and pieces giving the same figures; a naive count of stretches and runs against the meter on random streams.
- **Cross-check:** `crosscheck_measurement_fixtures.py` compares `silencedetect`'s stretches of 0.01 s or more with the new stretch figures (its stretches lie between the analyzer's and those of magnitude 1 or less, as for the start and end today); clipping stays checked by the model.

### Pull request

- **One pull request** for both figures: the same meter, the same writers, one regeneration of the goldens and one review. Two would regenerate every levels golden twice.
- It also brings the articles, the docs, the model, the cross-check and the "As built" section; the checks are those of [CLAUDE.md](../../CLAUDE.md) for the host and the measurement tests, golden, description and finding-coverage tests included.

### Decisions for the lead

The lead took all four recommendations on 2026-11-10: (L1) one definition, the minimum applies at the start and end too; (L2) 10 ms, and clipping at the bits in use from 8 bits in use; (L3) the two CSV columns; (L4) floats in the same change.


- **L1. The start and end under the minimum.** (a) Recommended: one definition, so a leading or trailing run shorter than 10 ms reads none (the 24 goldens' "1 sample" go); the exact count of leading zeros is lost below 10 ms. (b) Keep the start and end exact and apply the minimum only to the stretches: more detail at the edges, but "digital silence" then means two things.
- **L2. The minimum and the floor.** Recommended: 10 ms, and clipping at the bits in use only from 8 bits in use. Alternatives: 1 ms or 100 ms (see above); a floor of 4 bits in use, which would admit extremes 1.2 dB below full scale.
- **L3. CSV columns.** Recommended: add `Clipping Runs` and `Digital Silence Stretches` after `Sample Peak (dBFS)`, for scans of a library. Alternative: no CSV change in this item.
- **L4. Floats.** Recommended: the 16- and 24-bit grids for floats in the same change, since the concept is the same ([CLAUDE.md](../../CLAUDE.md)'s rule on a statistic for every format that has the concept). Alternative: integers only, floats queued.

## As built: step 6 levels

Step 6 (silence stretches and clipping at the bits in use) follows the design and the four decisions as taken. No finding code is new; no decoder or parser changed. Where the text left something open or was wrong, the reading taken is listed here.

### Departures and readings

- **The soundness of the running OR needs one more sentence.** The design says the order of channels and pieces does not matter because only "an earlier sample with fewer trailing zeros" does. The meter sees a piece one channel at a time, so a sample of channel 0 that comes after a sample of channel 1 in position is scanned before it. What makes the count exact is that `AddIntegers` folds the piece's own OR into the stream's running OR before it scans the piece: a sample at the final positive extreme has the final trailing zeros itself, so the running trailing zeros are already the final ones when its piece is scanned, and a run of such samples is never dropped. A run counted at an extreme that later moves is dropped at the move, in every channel (`DropPositiveRuns`), including the open run. `RunsAtAnExtremeThatTheBitsInUseLeaveAreDroppedWhateverTheOrderOfPiecesAndChannels` holds it for blocks of 1, 17 and 4,096 samples with the falling sample in the second channel of the same piece.
- **The extreme moves up and down with the floor.** With the floor of 8 bits in use the shift is the trailing zeros while at least 8 bits are in use and 0 before, so the positive extreme can first fall (the trailing zeros fall below the point where 8 bits are in use: 32,767 becomes 32,512) as well as rise; the drop of the positive runs at every move is exact either way, since a sample at the new extreme has the trailing zeros that made it the extreme.
- **Floats** keep two flags for the stream (`_only16`, `_only24`), cleared in the sample loop at the sample that breaks a grid, with the sample classified after the clearing; the positive threshold is 1 - 2^-15, 1 - 2^-23 or 1.0 by the flags. Per-channel `HasOnly16BitValues` and `HasOnly24BitValues` are unchanged. The stream's `ClippingBitsInUse` is 16 or 24 where the stream's own flags hold, `null` otherwise.
- **The record.** `LevelFigures` gains `ClippingBitsInUse` (`int?`) and `MinimumSilentStretch` (`int`, 0 where the stream states no rate); `ChannelLevels` gains `SilentStretches`, `SilentSamples` and `LongestSilentStretch`; `MeasurementLimits.MinimumBitsInUse` is the floor. The clipping counters are kept per sign in the channel state; the figures add them up.
- **The silent stretches** keep `_open` (the zero frames open at the end of the last piece) in the state and count a stretch when a non-zero sample, a gap or `Complete` (at the end, on a copy, so `Build` can run twice) ends it. Inside a piece, a probe at every m-th index starting after the first non-zero sample, with `LastIndexOfAnyExcept` and `IndexOfAnyExcept` around a probe that lands on 0; the search only runs when the piece's span between its first and last non-zero sample is longer than m. A stream without a rate keeps the zero samples only; `Stretches`, `Samples`, `Longest`, `Leading` and `Trailing` stay 0 and the writers print `null` and "not measured".
- **Memory.** The per-channel estimate in `LevelsMeter.EstimateBytes` went from 256 to 384 bytes plus 128 for the joint state (the channel record has six clipping counters and three silence ones more); `TheMemoryEstimateCoversWhatTheLevelsAllocateEvenForAHeaderOf65535Channels` holds it.
- **Text.** `Clipping: 4 runs of 3 or more samples at the extremes of the 16 bits in use, 60 samples, the longest 50` and `Digital Silence: 2 stretches of 10 ms or more (221 samples), 1,221 samples in all, the longest 1,000 samples; none at the start, 1,000 samples at the end`; the times appear from a tenth of a second as before, so a short total reads in samples only.
- **JSON.** `clipping.bitsInUse` (beside `minimumRunLength`, always written, `null` for a float stream off the grids), and `digitalSilence.minimumLength` (a constant of the stream) with `stretches`, `samples`, `longestStretch`, `atStart` and `atEnd` for the stream and each channel; all `null` for a stream without a rate.
- **CSV.** `Clipping Runs` and `Digital Silence Stretches` after `Sample Peak (dBFS)`, numeric, empty without `--measure` (and the stretches for a stream without a rate). The CSV tests that count columns changed (Ogg, object audio, protection, typed data and the command line).
- **Goldens.** The 98 measurement goldens changed and 7 were added (the 5 new FLAC fixtures and 2 WAV-only ones); 27 of the 98 have a stretch at the start or the end that is now 0 (22 at the start, 2 at the end, and the channels': a sine that starts at 0, and files that end in a decayed tail of 21 zeros). `scripts/ci/golden_additions.py` had no way to say that: a step of a measurement path that names an array now goes into each element, and a `changed` entry with `"scope": "measurement"`, `fields`, `to`, `"below": "minimumLength"` and `goldens` lets those fields differ, but only to the stated value and only where the old value was under the golden's minimum length (`test_golden_additions.py` covers all three). One change file, `tests/fixtures/measurement/golden-changes.json`, covers the measurement goldens and the 95 ALAC, 27 TTA and 5 Matroska ones that gained the same figures (also regenerated); the earlier change files in those folders are untouched.
- **Fixtures** are as the design lists them, with these particulars: `levels-clipping-16-in-24` also has a run of 3 at 0x7FFF00 in the right channel; `levels-silence-stretches` has the 1,000 zeros at the end and 2,000 zeros in the left channel only, and the model gives 2 stretches for the stream, 3 for the left channel and 2 for the right; the two float files are `pcm-float32-16-bit-grid` and `pcm-float32-24-bit-grid`. The existing `levels-silence-positions` reads 3 stretches, `levels-silent` one, `levels-gaps` two (its parts of 200 and 300 between gaps are under the minimum) and `levels-low-bits-24-in-16` keeps 0 runs with 16 bits in use.
- **The model** (`levels_of`) takes the rate, works the extreme out from the OR of the whole stream and the stretches from the maximal runs of each segment; it agrees with the analyzer on all 96 manifests of FLAC files, the new constructions included.
- **The cross-check** (`crosscheck_measurement_fixtures.py`) takes the minimum from the manifest, requires every stretch of exact zeros of more than that minimum to lie inside one of `silencedetect`'s, every one it prints to lie inside the samples of magnitude 1 or less, and holds the count, the samples and the longest of the stretches of exact zeros to the manifest. It could be run here for the `synthetic-levels-*` files without gaps (FFmpeg 6.1.1, 9 files; `astats` on the 5 new ones as well) with no difference; the whole script needs `flac` and the libebur128 driver, which this machine does not have, so CI runs it. `synthetic-levels-silence-stretches-gaps` is skipped with the other gap files.
- **Articles.** `digital-silence` and `clipping` are rewritten (`clipping` is 408 words with its front matter), `bit-depth-usage` gains the definition of the bits in use.
- **Not done:** lossyWAV streams with mixed shifts and G.711 are not covered by the clipping figure (the `clipping` article and [wav.md](../formats/wav.md) say so); the lossyWAV behavior in the design's Unverified claims stays unverified.

### Measured

Same machine and method as the earlier steps (`MeasurementWorkTests` under `flock -x`, median of the rounds, ratio to the FLAC reference's time per unit at 5 units a sample of a channel).

- **The new work cases:** quiet audio with half its samples 0 in runs of 1 to 440, 16-bit stereo, 3.1 ns a sample of a channel, ratio 1.10; stretches of exactly 441 between single samples, 16-bit mono, 2.1 ns, ratio 0.74; a 24-bit stereo square wave at 0x7FFF00 and -0x800000, 2.8 ns, ratio 1.04. The older cases are unchanged: noise 2.1 to 3.1 ns (ratios 0.72 to 1.03), the full-scale square wave 2.9 ns (1.01), zeros 2.7 ns (0.87). The weights stay 5 and 14.
- **Determinism:** `TheLevelsOfSyntheticStreamsHashToConstants` hashes the new figures too and two streams more (16-in-24 audio with runs at both extremes and a silent stretch, and floats on the 16-bit grid); the constant was re-pinned.
- **Checks run:** the Release build, the tests of the measurement, golden, description, topic, CSV, command-line and GUI areas, `MemoryTests` and `MeasurementWorkTests` under `flock -x`, `scripts/ci/check_docs.py`, `check_shards.py`, `golden_additions.py`, `test_*.py`, and the formatting check.

## Step 7: spectral bandwidth, partial cutoff, mid/side spectra and spectral holes

Status: approved by the lead on 2026-11-14, every decision as recommended (S1 to S10). It designs the spectral items of item 2 of [plan.md, 0.3](../plan.md#03-lossy-formats-measured): the bandwidth figure for upsampled content, a cutoff for mixed content from the frame counters, and the mid/side spectra and spectral holes that lossy coders leave. All four are host code in the measurer (`StreamMeasurer`, `CutoffFinder`, `FftPlan`); no parser, decoder or session changes, and no finding (decision 6). The decisions are at the end of the section, each with options and a recommendation.

- **What exists:** the average spectrum (512 rows, combined and per channel), the cutoff from the largest step and the frame counters (`CutoffCounters.All` and `Show`, 512 rows by 72 levels), and the grids (see [Spectral cutoff](#spectral-cutoff)).
- **What step 1 left open,** in its own words: upsampling "needs a second figure, the highest frequency whose level stays a set distance above the noise floor"; mixed content "is not found" although the counters hold it; mid/side and holes "wait for fixtures that show it".
- **Examples of text** below show the format only; their numbers are not measured.

### What is wrong today

- **Upsampled content.** The step finder compares 1 kHz bands, so it finds a steep edge well below Nyquist (`synthetic-lines-20000-192000`: 20,063 Hz, a step of 111.3 dB), but not a gentle one near it: the second prototype's pink noise resampled from 44.1 to 48 kHz by FFmpeg's default resampler gave a step of 7.6 dB at 22,746 Hz, in 0 of 702 frames. Why that resampler's output gives so small a step is not recorded (**unverified**).
- **Mixed content.** A stream whose lossy part is half or less reads "none found": `synthetic-mixed-half-and-half` (half a second of 16 kHz lines, then white noise) gives a largest step of 4.1 dB at 16,021 Hz, with 10 of 20 frames showing their own step there. The average's power mean is lifted above the edge by the frames that have content there.
- **The counters alone do not answer it.** `Show` counts a frame whose band under a row is 15 dB above the 1 kHz band over it. A gradual rolloff passes that test in every frame: `synthetic-rolloff-2` shows it in 20 of 20 frames at 20,715 Hz. So "the row with the most frames showing" would read a rolloff as a partial cutoff.
- **Mid/side and holes** have no figure. No committed fixture can show a mid/side mark: the `lossy-*` measurement fixtures are 1 s of mono pink noise ([`make_external_measurement_fixtures.py`](../../scripts/fixtures/make_external_measurement_fixtures.py)). Whether any of them shows holes is **unverified**.

### (a) Spectral bandwidth

- **The figure:** the highest frequency at which the combined average spectrum stands at least 20 dB above a flat floor that reaches the top of the search (row 506, 99 % of Nyquist) and is at least 1 kHz wide. It is a second figure beside the cutoff: the cutoff measures an edge (a step between two bands), the bandwidth measures where the spectrum meets a floor, steep or gentle.
- **How, on the 512 quantized rows,** at the end of the stream, in integer thousandths of a dB as `CutoffFinder` works (a row without power is -200 dB):
  1. **The floor** is the mean level of the band of W rows (1 kHz, the cutoff's band) that ends at row 506.
  2. **The floor's run:** walking down from row 506, the run goes on while the band of W rows that ends at the row has a mean within 3 dB of the floor; where it stops, the run's lowest row is the band's lowest row, the same shift by W - 1 rows that the cutoff's edge makes.
  3. **Found** where the run is at least W rows long and the band of W rows under it has a mean at least 20 dB above the floor; the bandwidth is the frequency of the run's lower edge. Otherwise "none found", with the reason: the floor's run is shorter than 1 kHz (the spectrum reaches the top of the search), or the level under it is less than 20 dB above it (a slope, not a floor).
  - Every comparison is between sums of W integers (`sum ≤ floorSum + 30 W`), so it is exact. No per-frame work, no memory beyond the rows.
- **Why a band mean and not a row:** a single tone above the content (a pilot tone, a whistle) lifts the mean of a band of 23 rows by a twenty-third of its height in dB, so it does not end the floor's run; a row test would stop at it.
- **Why a flat run and not "the level at the top":** a sloping spectrum is not a floor. Pink noise falls about 3 dB an octave, so 2 kHz is about 10 dB above 21.8 kHz (**estimate**, 10 log10 of the ratio); "10 dB above the top" would put its bandwidth at 2 kHz. The run within 3 dB covers pink noise's top octave and the 20 dB test then fails.
- **What it is consistent with** (the article says so, without a verdict): content upsampled from a lower rate (the old Nyquist less the resampler's transition), a lowpass in an encoder or a mastering chain (then the cutoff is usually found too), an anti-alias filter, or a recording whose content meets its noise floor there.
- **Combined and per channel,** as the cutoff; mid and side do not get one (their cutoffs cover what they show).
- **The thresholds (3 dB, 20 dB, 1 kHz) are estimates,** fixed by the fixtures below as the cutoff's were (decision S2).

### (b) Partial cutoff: an edge in part of the stream

- **The figure:** the frequency at which the most frames with signal show a ceiling of their own, and how many: "Partial Cutoff: 16,021 Hz, in 10 of 20 frames with signal". It answers mixed content (lossy tracks joined with others, a lossy intro) that the average hides.
- **A ceiling test per frame, new:** a frame shows a **ceiling** at row r where the mean power of the band of W rows under r is at least 30 dB (a factor of 10^3; 25 dB in the draft, changed by the lead on 2026-11-14, see S4) above the mean power of every row from r + 1 to row 506. Against everything above, not 1 kHz above, so a rolloff, whose level keeps falling over the whole top, and a sparse spectrum with harmonics above r do not pass;  Whether `synthetic-rolloff-1`, `-2` and `-4` stay clear of it is **unverified** until the model is run on them; they are the test.
- **Counted like `Show`:** a third array `Ceiling` of 512 rows by 72 levels, at the same cell as `All` (the level of the band under r), on the combined spectrum only (decision S4). The suffix sums of `Count` already hold the power above r, so the test is one multiply and one compare per candidate row and frame.
- **At the end:** for each candidate row, the frames with signal and those of them showing a ceiling, by the rule of the cutoff's `Frames` (the reference level that 1 % of the row's frames reach, frames at most 30.1 dB below it). The row with the most frames showing is taken (the lowest on a tie); the partial cutoff is then the lowest row below it, walking down, whose count stays at least half of that maximum, so the figure lands on the edge and not up to W - 1 rows above it, as the cutoff's walk does.
- **Found** where at least 10 % of the frames (20 % in the draft, changed on 2026-11-14, see S5) with signal at that row show it (an **estimate**, decision S5); otherwise "none found", with the row and the count that came closest, as the cutoff gives its largest step.
- **Beside the cutoff:** where the cutoff is found, the partial cutoff usually lies at the same frequency; the text prints it only where the cutoff is not found or lies elsewhere by more than one band (W rows). JSON always holds it.
- **Not given: where in time.** Keeping the first and last frame per row and level would cost 512 × 72 × 16 B (590 KB) for a figure the spectrogram already shows; the article points to the spectrogram.

### (c) Mid/side spectra

- **The pair:** the channels the layout names front left and front right, or channels 0 and 1 of a two-channel stream without a layout. One pair per stream; a stream without one has no mid/side figures. Other pairs (surround pairs, which AAC and Vorbis can couple too) are not measured.
- **From the complex bins, no further FFT:** `FftPlan` gains a method that writes the bins X[k] (k from 0 to N/2 - 1) before they are summed into rows, and the rows are summed from the stored bins in the same order and with the same operations as `SplitRows` today, so the left and right rows stay bit for bit what they are (the hash of the raw spectra in `MeasurementDeterminismTests` must not change). The mid bin is (X_L + X_R) × 0.5 and the side bin (X_L - X_R) × 0.5 (the scaling by 0.5 is exact), and their powers are summed into rows as any channel's.
  - **Why per bin and not from the rows:** |X_L ± X_R|² = |X_L|² + |X_R|² ± 2 Re(X_L X_R*) could be kept per row with one cross-spectrum row set, but the side of two near-identical channels would then be a difference of two large sums, with a rounding error of about 10^-16 of the channels' power (**estimate**); per bin, identical channels give a side of exactly 0 (a row without power).
- **Reported for each of mid and side:** the 512 rows of the average, a cutoff (the same `CutoffFinder` with counters of their own, so the frames with signal are the side's own) and the holes of (d). The side's cutoff below the mid's, or holes in the side alone, is what a joint stereo coder that codes the side with fewer bits can leave (**unverified** for any encoder until the fixtures below are made).
- **Not in the combined figures:** mid and side are views of the pair, not channels; the combined spectrum, the grids and the levels are unchanged.
- **In the Spectrum kind** (decision S6): measured whenever the spectrum is, for streams with a pair.

### (d) Spectral holes

- **The figure:** how often a row reads far below both of its neighbors while the frame has signal there: "Spectral Holes: 2.4 % of the cells with signal from 2,003 to 16,021 Hz". Lossy coders quantize bands to zero when the bits run short; decoded and stored losslessly, such a band reads at the quantization floor between bands that have content.
- **A hole per frame:** row r is a hole in a frame where its power, times 10^3 (30 dB), is at most the mean power of the W rows under it (r - W to r - 1) and at most the mean power of the W rows over it (r + 1 up, clipped at row 506). Both sides, so the floor above a lowpass is not a hole. From the suffix sums, two multiplies and two compares per candidate row.
- **Counted like `Show`:** an array `Holes` of 512 rows by 72 levels at the cell of `All`, so the frames with signal at a row are the cutoff's.
- **At the end:** per row, the share of frames with signal in which it is a hole (512 values, tenths of a percent, for the JSON and a later GUI view), and one figure: hole cells over cells with signal, summed from the first candidate row (2 kHz) to the cutoff's edge where it is found, else to the spectral bandwidth where it is found, else to row 505. Above the edge every row is floor and would dilute the share.
- **On the combined, mid and side spectra** (decision S7). Per channel would cost 147 KB per channel (4.5 MiB at the 32-channel cap).
- **Limits, which the article states:**
  - **Time resolution:** a frame is 85 to 170 ms (4,096 points at 44.1 kHz: 93 ms), longer than the unit a coder quantizes in (a granule of 576 samples in MPEG audio Layer III, a frame of 1,024 in AAC LC); a band zeroed in only some of the coder frames inside one FFT frame is filled by the others, so only holes that last most of an FFT frame are counted. A shorter transform for holes alone would cost about another FFT per sample (the 1,024-point row of [Measured](#measured): 9.8 ns); not proposed.
  - **Width:** the Hann main lobe reaches 2 bins, so a row next to content reads about 9 to 12 dB under it even where the coder left nothing (**estimate** from the window's shape at 4 bins a row); a hole is counted only in its inner rows, so a band of one or two rows (43 to 86 Hz at 44.1 kHz) is not seen.
  - **Sparse spectra:** the gaps between a pure tone's harmonics are holes by this definition; a real instrument's gaps hold noise, and how deep they are is **unverified**. The figure counts what the audio shows and says nothing about where it came from.
- **Rejected for now: bands that switch on and off** (a row that drops by 30 dB from the frame before and comes back in the frame after). A second mark of the same coders, but it needs the rows of the last frame per spectrum and a definition of its own; it can follow with its own fixtures if holes prove too coarse.

### Cost, memory and determinism

- **Work (estimates from [Measured](#measured); `MeasurementWorkTests` sets the weights):**
  - the bandwidth and the end of the partial cutoff: none per sample;
  - the ceiling and hole tests: about a third of today's counters each (one or two compares and an increment per candidate row against the counters' 1.6 ns a sample at 4,096 points), on the combined spectrum only for the ceiling;
  - the pair: storing and combining the bins about 1 ns a sample of each channel of the pair (the analyses table's estimate), plus two counter sets (mid and side) with their holes, about 2 ns a sample of each channel of the pair.
  - For CD stereo that is about 13.6 to 17 ns a sample of a channel (+25 %), so the spectrum weights (23 units at 4,096 points) rise by about 6 units for the channels of a pair and 1 for the others; the weights stay one table per FFT size, charged per sample of a measured channel, plus the pair's addition.
- **Memory** (C measured channels, N the FFT size):
  - `Ceiling` on the combined spectrum: 147 KB; `Holes` on the combined spectrum: 147 KB;
  - the pair: the stored bins of two channels (16 N B: 64 KiB at 4,096 points, 512 KiB at 32,768), the mid and side averages and rows (16 KiB), and their counters with holes (2 × 442 KB);
  - in all about 1.2 MB plus 16 N B: CD stereo goes from 4.0 to about 5.2 MiB, the 32-channel cap at 32,768 points from 25.9 to about 27.5 MiB, so two streams of the largest size still fit the bound of 64 MiB. With holes per channel too (decision S7, option b) the cap reaches about 32 MiB, two such streams no longer fit, and the bound would have to rise to 72 MiB.
  - `StreamMeasurer.EstimateBytes` adds each, and the 65,535-channel header test holds the estimate.
- **Determinism:** comparisons of products of doubles (exact IEEE operations, no logarithm per frame), integer counters, and the end figures in integer tenths of a dB; the pair's bins in a fixed order, element-wise `Vector128` at most, no fused multiply-add. `MeasurementDeterminismTests` keeps the hash of the raw spectra unchanged (the refactor of `SplitRows` must not move a bit) and adds hashes of the mid and side rows and of the three new counter arrays for its synthetic stereo signal.
- **Cancellation, the budget's stop and the exception boundary** are unchanged: the new work runs inside `ProcessFrame` and is charged with the block.

### Model, goldens, CSV, GUI, docs

- **The record:** `SpectrumFigures` gains `Bandwidth` (`SpectralBandwidth`: `IsFound`, `Frequency`, `FloorTenthsOfDb`, and a `Reason` code for none found), `PartialCutoff` (`IsFound`, `Frequency`, `FramesShowing`, `FramesWithSignal`), `Holes` (`HoleCells`, `CellsWithSignal`, `FromFrequency`, `ToFrequency`, the 512 shares) and `ChannelBandwidths`; a new `MidSideFigures` holds the pair's channel indices, the mid and side rows, cutoffs and holes, `null` without a pair.
- **JSON:** `spectrum.bandwidth`, `spectrum.partialCutoff`, `spectrum.holes` and `spectrum.midSide`, each always written where the spectrum is (with `isFound` false or `null` for no pair), so the shape does not depend on the audio; frequencies as `{ "value", "unit": "Hz" }`, the share as `{ "value", "unit": "%" }` from integer tenths, the per-row shares with `unit` and `valuesPerUnit` as the spectrum rows.
- **Text,** as lines after "Spectral Cutoff": `Spectral Bandwidth: 22,050 Hz, 20 dB or more above a floor of -128.4 dB from there to the top`; `Partial Cutoff: 16,021 Hz, in 10 of 20 frames with signal` (as said in (b)); `Mid/Side: mid cutoff 16,021 Hz (step 60.4 dB, 644 of 644 frames), side cutoff 11,025 Hz (step 48.2 dB, 640 of 644 frames)`; `Spectral Holes: 2.4 % of the cells with signal from 2,003 to 16,021 Hz; mid 1.1 %, side 9.8 %`.
- **The model** (`measurement_model.py`) works each figure out from the decoded samples in its own code (numpy's FFT, not a port of the analyzer's), as it does for the cutoff; the fixtures' manifests hold its figures, and the tests hold the analyzer to them where the arithmetic allows (frequencies exact, shares within one cell).
- **Goldens:** every measurement golden gains the new fields; no existing figure may change, which `golden_additions.py` checks with the new fields listed as additions.
- **CSV (decision S8):** `Spectral Bandwidth (Hz)` and `Partial Cutoff (Hz)` after `Spectral Cutoff (Hz)`, numeric, empty where none is found or nothing is measured.
- **GUI (decision S9):** the Figures lines arrive with the text; the Spectrum panel draws the mid and side averages beside the channels where the stream has a pair; the per-row hole shares are not drawn.
- **Descriptions and articles,** each under 400 words, from the specifications, the fixtures and the model only:
  - new `spectral-bandwidth`: the floor, the run, the thresholds, what a floor below Nyquist is consistent with (upsampling, a lowpass, an anti-alias filter, a recording's own noise floor), and that it is not the coded bandwidth or an encoder's lowpass frequency;
  - new `spectral-holes`: the definition, the time and width limits, sparse spectra, and the observations the committed fixtures back;
  - `spectral-cutoff` gains the partial cutoff and mixed content; `mid-side-stereo` and `joint-stereo` gain a paragraph on the measured mid and side spectra; `spectrogram` links the new articles; `coded-bandwidth` and `lowpass` name the spectral bandwidth as a third figure (one concept, one name: coded bandwidth, lowpass frequency, spectral cutoff, spectral bandwidth).
- **Docs:** [cli.md](../cli.md) (lines, JSON, CSV), [gui.md](../gui.md) (the Spectrum panel), [development.md](../development.md) (fixtures, model), an "As built: step 7" section here, and [plan.md](../plan.md) marks item 2's parts done.

### Fixtures and tests

What each mark needs, against what is committed (names under `tests/fixtures/measurement` unless a folder is given):

- **Spectral bandwidth:**
  - committed, expected to check it (the model gives the figures when the change is built): `synthetic-lines-*` (the bandwidth at the lines' edge), `synthetic-lines-20000-192000` (a floor from 20 kHz to 95 kHz), `synthetic-white-44100` (none: the spectrum reaches the top), `synthetic-rolloff-1`, `-2` and `-4` (a slope; whether one of them reaches a 3 dB floor is **unverified**), the `lossy-*` files (near their cutoffs; `lossy-lame-v0` and `lossy-oggenc-q8`, which have no cutoff, are the open cases);
  - to make (synthetic, `make_measurement_fixtures.py`, its own windowed-sinc resampler so the files are exact): the pink source upsampled from 44.1 to 48 kHz, from 44.1 to 96 kHz and from 22.05 to 44.1 kHz, 16-bit with TPDF dither, and one at 24 bits;
  - to make (external, `make_external_measurement_fixtures.py`, committed with the tool's version): the same source resampled from 44.1 to 48 kHz by FFmpeg's default resampler, the prototype's case that the step finder misses.
- **Partial cutoff:**
  - committed: `synthetic-mixed-half-and-half` (expected near 16 kHz in about 10 of 20 frames), `synthetic-lines-16000-then-silence` (the same frequency as the cutoff), the rolloff files (none expected, the test of the 25 dB ceiling);
  - to make: 16 kHz lines for 20 % and for 80 % of a stream and white noise for the rest (synthetic); LAME `-b 128` for half of a 2 s mono stream and the source for the rest (external, the prototype's mixed case); two sparse negatives, a harmonic tone of 440 Hz with harmonics up to 20 kHz (no ceiling) and one whose harmonics end at 8 kHz (a ceiling at 8 kHz in every frame, found by the cutoff as well: what an instrument's own band looks like).
- **Mid/side:**
  - committed: none shows a mark (the `lossy-*` files are mono). The encoder-written stereo streams that 0.3's decoders decode can be measured directly and get measurement goldens: `mpeg-audio/layer3/external-lame-joint-music.mp3`, `external-lame-stereo-music.mp3`, `external-lame-forced-ms.mp3`, `external-shine-joint.mp3`, and `ac3/external-ffmpeg-stereo-192k.ac3`, which has one already; what they show is **unverified**;
  - to make (synthetic): mid lines to 16 kHz and side lines to 11 kHz at -10 dB (a mid cutoff of 16 kHz and a side cutoff of 11 kHz, exact); identical channels (a side without power); independent noise in each channel (mid and side alike);
  - to make (external, 2 s of stereo, a pink mid and a pink side 12 dB lower, from independent generators): LAME `-m j -b 64` and `-m j -b 128`, LAME `-m s -b 128` (no mid/side coding, the counterpart), oggenc `-q 0`, FFmpeg's `aac` at 64 kbps, opusenc at 48 kbps, each decoded by its own decoder and stored as FLAC, as the `lossy-*` files are. Which of them shows a side cutoff below the mid's is what the build records; the articles state only that.
- **Spectral holes:**
  - committed: the low-rate `lossy-*` files (`lossy-aac-48k`, `lossy-lame-b32-22050`, `lossy-lame-b64`, `lossy-oggenc-q2`) are the candidates; that any shows holes is **unverified**;
  - to make (synthetic): white noise with bands removed in every frame, 2, 4, 8 and 16 rows wide at known frequencies (holes in the inner rows only, which checks the width limit), and one band removed in half of the frames (a share of one half at its rows); the 440 Hz harmonic tone above (its gaps are holes);
  - the external stereo files above at 64 kbps and below are the lossy cases.
- **Unit tests** (scripted decoders, as `MeasurementLevelsTests`): the bandwidth's three outcomes on hand-made rows; ties and the walk of the partial cutoff; a pair from the layout, from two channels without one, and none for mono and for a layout without front left and right; identical channels give a side of no power; the rows of every channel unchanged by the pair; every cutting of one stream into blocks giving the same figures.
- **Work and memory:** `MeasurementWorkTests` gains the stereo case with a pair for every FFT size and a case of 32 channels with a pair; `MemoryTests` holds the estimate.

### Pull requests and order

- **Recommended: two changes, as item 2's two bullets** (decision S1):
  1. **The spectral bandwidth and the partial cutoff:** end-of-stream figures of the existing spectrum and one new counter array; synthetic fixtures and two external ones; one regeneration of the measurement goldens.
  2. **Mid/side spectra and spectral holes:** the `FftPlan` change, the pair, two counter arrays per spectrum, the encoder-made stereo fixtures and the lossy streams' measurement goldens, the new weights, the GUI's mid and side curves; a second regeneration of the goldens.
- **Why this order:** the first is the smaller risk (no change to the transform, no new encoder fixtures) and its bandwidth bounds the holes' range in the second; the second needs the encoder-made stereo fixtures, which take the longest to make and check.
- Each brings its articles, docs, model and "As built" notes, and runs the checks of [CLAUDE.md](../../CLAUDE.md) for the host and the measurement tests (golden, description, topic, CSV and finding-coverage tests included).

### Decisions for the lead

The lead approved the recommendation of each decision on 2026-11-14: S1(a) to S10(a). The options are kept for the record.

- **S1. Changes and order.** (a) Recommended: two changes, the spectral bandwidth with the partial cutoff first, then mid/side with holes; two regenerations of the goldens. (b) Four changes, one per figure: four regenerations and four reviews. (c) One change: one regeneration, but the largest review, and the encoder-made fixtures hold back the figures that do not need them.
- **S2. The bandwidth's floor.** (a) Recommended: the band at the top of the search, a run within 3 dB of it at least 1 kHz wide, and 20 dB above it under the run (thresholds fixed by the fixtures). (b) The quietest 1 kHz band anywhere above 2 kHz as the floor: finds a floor that does not reach the top, but a notch in mid-band would then be the floor. (c) A floor from the bit depth (the quantization noise of 16 or 24 bits): fails for floats, dither and noise shaping.
- **S3. The bandwidth's name and scope.** (a) Recommended: "spectral bandwidth", for the combined spectrum and each channel, beside "spectral cutoff". (b) "Content bandwidth" or "signal bandwidth": "signal" already names the frames with signal, and "bandwidth" alone collides with the coded bandwidth and with the bandwidth Opus states in its packets.
- **S4. The partial cutoff's test.** (a) Recommended: a new ceiling counter (25 dB against everything above) on the combined spectrum, 147 KB. (b) The existing `Show` counters only, no new cost: reads a rolloff as a partial cutoff (`synthetic-rolloff-2`: 20 of 20 frames). (c) The ceiling per channel too: 147 KB per channel, for a figure the combined spectrum already gives. **Amended 2026-11-14 (the lead): 30 dB** in place of 25 dB: at 25 dB the natural rolloffs showed a ceiling in 5, 2 and 8 of 20 frames; at 30 dB, 0, 0 and 0.
- **S5. When the partial cutoff is found.** (a) Recommended: at 20 % or more of the frames with signal at its row (fixed by the 20 %, 50 % and 80 % fixtures), printed only where the cutoff is not found or differs by more than a band. (b) 10 %: finds a shorter lossy part, with more room for sparse spectra. (c) No threshold: always print the row with the most frames and the count. **Amended 2026-11-14 (the lead): 10 %** in place of 20 %: the 20 % file shows a ceiling in 3 of 20 frames (15 %). A share near 100 % means the stream's content ends there in every frame, which the step finder misses for sparse spectra.
- **S6. Mid/side.** (a) Recommended: one pair (front left and right, or the two channels of a stream without a layout), measured with the spectrum. (b) Its own kind (`--measure mid-side`), so the 25 % more spectrum cost of stereo is optional. (c) Every coupled pair a layout names (surround pairs too): more memory and text for marks no fixture shows yet.
- **S7. Holes: depth and spectra.** (a) Recommended: 30 dB under both 1 kHz neighbors, frames with signal as the cutoff's, on the combined, mid and side spectra. (b) Per channel too: 4.5 MiB more at the cap and the memory bound raised to 72 MiB. (c) A depth of 20 dB: more holes found, and more of the gaps of sparse spectra.
- **S8. CSV.** (a) Recommended: `Spectral Bandwidth (Hz)` and `Partial Cutoff (Hz)` after `Spectral Cutoff (Hz)`, in the first change. (b) Also `Side Cutoff (Hz)` in the second. (c) No CSV change.
- **S9. GUI.** (a) Recommended: the Figures lines, and the mid and side averages in the Spectrum panel in the second change; hole shares not drawn, to be revisited if the shares prove useful in the goldens of real lossy streams. (b) A hole strip under the spectrum as well. (c) No GUI change beyond the Figures lines.
- **S10. The marks outside item 2.** The analyses table also names replicated bands (SBR, E-AC-3's spectral extension, CELT's folding), and the pair's bins would give the inter-channel coherence that shows intensity stereo above its bound (which the parsers' "Intensity Stereo Bound" could then cross-check). (a) Recommended: replicated bands into 0.5 with the HE-AAC decoder, whose fixtures would show them; coherence under "Not planned", brought back when a user or a review asks for a figure of intensity stereo in decoded audio. (b) Both into 0.5. (c) Both under "Not planned". The lead changed the second half on 2026-11-14: coherence is item 13 of 0.4 in [plan.md](../plan.md#04-free-decoders-and-routes-complete), not "Not planned".

## As built: step 7, first change

The spectral bandwidth and the partial cutoff of [Step 7](#step-7-spectral-bandwidth-partial-cutoff-midside-spectra-and-spectral-holes) (a) and (b), with S2, S3, S4, S5, S8 and the Figures lines of S9. Mid/side spectra and spectral holes are the second change. **The lead decided on 2026-11-14 (after the first run at the design's values): the ceiling is 30 dB, the found share 10 %, the rest as designed (3 dB, 20 dB, 1 kHz). The figures in the table below are at those values; the decisions are at the end.**

### Departures and readings

- **The bandwidth's reasons are two:** `ReachesTop` where the run's lowest row lies below the first candidate (2 kHz) or leaves no band under it (the spectrum is flat from the top down: white noise, a rate where the floor is the whole search), and `Slope` where the band under the run is less than 20 dB above the floor. The design's "the floor's run is shorter than 1 kHz" cannot occur: the floor is itself a band of W rows, so the run has at least W rows; the reading that gives the first reason a meaning is the run's reach to the start of the search.
- **"Within 3 dB" is two-sided** (the band's sum against the floor's, either way, in sums of W integers); a row without power reads -200 dB; the floor's level is rounded to a tenth, halves up.
- **The bandwidth is the lower edge of the run's lowest row** (`geometry.Hertz(row)`), where the cutoff and the partial cutoff are the upper edge of a row; the text and the article say so.
- **The partial cutoff's count is the maximum, its frequency the walk's row.** Read literally ("the lowest row below it, walking down, whose count stays at least half of that maximum", counted "at that row") the figure gave half the frames: for 16 kHz lines in half the stream the plateau of 10 frames starts at row 371 and row 370 holds 5 (the straddling frame), so the walk stopped there and printed 5 of 20. The count is therefore the maximum (10 of 20), found where it is 10 % of the frames with signal at the row that has it, and the walk only moves the frequency (15,978 Hz, a row under the cutoff's 16,021 Hz; the walk is the design's, kept).
- **The ceiling counter** is `CutoffCounters.Ceiling` (147,456 B), allocated for the combined spectrum only; a frame counts where `under > 0` and `under * (506 - r) >= 10^3 * W * sfx[r + 1]`, in doubles, the same cell as `All`.
- **The text** prints `Partial Cutoff` where the partial cutoff is searched and the cutoff is not found, or both are found and differ by more than W rows (1 kHz); `Spectral Bandwidth` is always printed where the spectrum is. Order: after `Spectral Cutoff`. JSON: `spectrum.bandwidth`, `channelBandwidths` (one for each channel measured) and `partialCutoff`, always written; `reason` is `reachesTop` or `slope`. CSV: `Spectral Bandwidth (Hz)` and `Partial Cutoff (Hz)` after `Spectral Cutoff (Hz)`, empty where none is found.
- **Articles:** new `spectral-bandwidth`; `spectral-cutoff` gains the partial cutoff; `lowpass`, `coded-bandwidth`, `spectrogram` and `measurements` link it. The mid/side and holes articles wait for the second change.
- **Work and memory:** the estimate rises by `CutoffCounters.CeilingBytes` (147,456 B); the ceiling test is one multiply and one compare per candidate row of the combined spectrum, so the weights are unchanged: `MeasurementWorkTests` (one and two channels, 8,000 to 352,800 Hz) read 0.80 to 0.95 times the reference's time per unit, at most 2.0 allowed, on a machine with a load average of about 11 (the absolute times, 21 to 43 ns a sample of a channel, are inflated by it).
- **Determinism:** `MeasurementDeterminismTests.TheCountersAndTheBandwidthAndPartialCutoffOfASyntheticSignalHashToConstants` pins the hash of the combined counters (`All`, `Show`, `Ceiling`) and the three figures for the synthetic signal, and holds them equal across two block sizes; the raw-rows hashes did not change.

### Measured

Model and analyzer agree on every fixture (`MeasurementFixtureTests`). The figures at the design's thresholds, frames showing a ceiling / frames with signal at the best row (the model's `partial_cutoff`):

| Input | Cutoff (step) | Bandwidth (floor) | Partial cutoff |
| --- | --- | --- | --- |
| `lines-16000-44100` (exact brickwall) | 16,021 Hz (81.6 dB) | 16,021 Hz (-130.0 dB) | 20/20, 16,021 Hz |
| `lines-11000`, `-19000`, `-20500` | 11,025 / 19,035 / 20,543 Hz | 11,025 / 18,992 / 20,543 Hz | 20/20 at the edge (11,025 / 19,035 / 20,543 Hz) |
| `lines-20000-192000` | 20,063 Hz (111.3 dB) | 20,063 Hz (-179.2 dB) | 6/6, 20,063 Hz |
| `lines-16000-then-silence` | 16,021 Hz (39.0 dB) | none: slope (the frame at the cut splatters) | 10/11, 16,021 Hz |
| `lines-16000-44100-quiet-45` (dithered) | 16,021 Hz (32.7 dB) | 15,978 Hz | 20/20 |
| `lines-16000-44100-quiet-60` | none (17.9 dB) | none: slope | 0/20 |
| `upsampled-44100-to-48000`, `-to-96000`, `22050-to-44100`, `-24-bit` | 21,516 / 21,563 / 10,293 / 21,750 Hz | 21,516 / 21,563 / 10,250 / 21,797 Hz | 22/22, 22/22, 20/20, 22/22, at 21,281 / 21,094 / 10,078 / 21,281 Hz |
| `resampled-ffmpeg-44100-to-48000` | none (7.8 dB) | **none: slope** | 0/22 |
| `white-44100` | none (0.4 dB) | none: reaches the top | 0/20 |
| `mixed-lines-20-percent` / `-half-and-half` / `-80-percent` | none (1.6 / 4.1 / 9.4 dB) | none | 3/20 (15 %, found at 10 %) / 10/20 / 16/20 |
| `lossy-lame-b64-then-source` (2 s) | none (2.6 dB) | none | 20/42, 16,408 Hz |
| `rolloff-1` / `-2` / `-4` | none (18.5 / 22.3 / 21.0 dB) | none: slope / 20,672 Hz / 19,380 Hz | 0/20 for all three (at 25 dB: 5, 2 and 8 of 20) |
| `harmonic-440-20000` | none (18.4 dB) | none: slope | 20/20 at 19,854 Hz (found) |
| `harmonic-440-8000` | **none (24.6 dB)** | 7,967 Hz | 20/20 at 7,967 Hz |
| `lossy-*` with a cutoff (13 files) | 8,398 to 20,758 Hz | -43 to +141 Hz of the cutoff in 10 files, +732 Hz for `aac-96k`, none for `aac-48k` and `aac-64k` (slope) | every frame, at the cutoff or up to 820 Hz under it (where the transition starts); 20 of 42 for the 2 s mixed file |
| `lossy-lame-v0`, `lossy-oggenc-q8` | none | none: slope (pink noise) | 0/20 |

### The thresholds against the fixtures (decided by the lead, 2026-11-14)

With the ceiling at 25 dB and the share at 20 % (the first run) the fixtures contradicted the draft, and the lead decided:

1. **Ceiling 30 dB.** At 25 dB pink noise through one and four lowpass sections showed a ceiling in 5 and 8 of 20 frames (found); in an offline sweep at 28, 30, 33 and 36 dB the three rolloffs read 1, 0, 0 (28) and 0, 0, 0 (30 and above), while the mixed files (3, 10, 16 of 20), the 2 s mixed file (20 of 42) and every `lossy-*` file kept their counts to 36 dB. At 30 dB the model gives 0 of 20 for all three rolloffs, for white noise, `lossy-lame-v0` and `lossy-oggenc-q8`; `lines-16000-then-silence` reads 10 of 11 (11 at 25 dB); `lines-16000-44100-quiet-45` 20 of 20.
2. **Share 10 %.** The 20 % file (16 kHz lines in the first 20 % of one second) shows a ceiling in 3 of 20 frames: a frame that reaches the white noise has none, so only the whole frames of the lossy part count; it is found at 10 % (15 %). The 50 % and 80 % files read 10 and 16 of 20. No fixture without an edge shows a ceiling in 10 % of its frames at 30 dB.
3. **Sparse and band-limited spectra keep the figure and its count.** `harmonic-440-20000` (ceiling in 20 of 20 frames at 19,854 Hz, the last harmonic; its cutoff step is 18.4 dB, not found), `harmonic-440-8000` (20 of 20 at 7,967 Hz; step 24.6 dB, **no cutoff**) and the bass-heavy `lowbits-*` files (20 of 20, or 18 for `lossywav-joined`, at 2,024 Hz) show a ceiling in (nearly) every frame. The article says that a share near 100 % means the stream's content ends there in every frame, which the step finder misses for sparse spectra.
4. **FFmpeg's gentle resampler reads "none found (slope)".** FFmpeg 6.1.1's default 44.1 to 48 kHz resampler leaves a spectrum that falls about 16 dB from 21 to 23.9 kHz and is still falling at row 504 (-77 dB): no flat floor, so no bandwidth (and a cutoff step of 7.8 dB, no cutoff). The article says that gentle resamplers read as a slope. A figure for slopes is queued in [plan.md](../plan.md) (0.3, item 2) with its own design decision.
5. **The AAC files at 48 and 64 kbps and `lines-16000-then-silence` read "none found: slope"** although they have a cutoff: their spectra above the edge are not flat within 3 dB (FFmpeg's aac decoder output; the splatter of the one frame that holds the cut).

## As built: step 7, second change

The mid/side spectra and the spectral holes of [Step 7](#step-7-spectral-bandwidth-partial-cutoff-midside-spectra-and-spectral-holes) (c) and (d), with S6, S7 and S9 as approved (S6 (a): one pair, measured with the spectrum; S7 (a): 30 dB, on the combined, mid and side spectra; S9 (a): the Figures lines and the mid and side curves). The thresholds are the design's (30 dB, 1 kHz bands); nothing was re-chosen. The left and right rows are bit for bit what they were: the hash of the raw rows did not move.

### Departures and readings

- **The pair** is `StreamMeasurer.FindPair`: the first channels the layout names front left and front right among the measured channels, else channels 0 and 1 of a stream of exactly two channels without a layout; none for mono, for a layout without both, for `Discrete, Discrete` (MPEG dual channel) and for more than two channels without a layout.
- **The transform** is split in `FftPlan`: `Transform` (window, bit reversal, stages), `Split` (one bin of the split step) and three consumers. `Rows` is as before; `Bins` writes the bins X[k] (k below N / 2) of a channel of the pair, `RowsFromBins` sums them in bin order with the same operations as `SplitRows` (so the pair's left and right rows are the same bits; a test holds it for every FFT size), and `MidSideRows` forms (L + R) × 0.5 and (L - R) × 0.5 per bin and sums their powers into rows. Identical channels give a mid that is the channel's rows to the bit and a side of exactly 0, which a difference of the rows' sums would not (the design's reason).
- **The counters:** the mid and the side spectrum have a `CutoffCounters` of their own (`All`, `Show`, `Holes`; no `Ceiling`), after the channels' and the combined one. `Holes` (512 × 72, at the cell of `All`) is kept for the combined, mid and side spectra only (S7 (a)). A hole at a row from `FirstHoleRow` (the first candidate row, at least W, so that the band under it exists) to row 505: `own × 1000 × W ≤ mean sum of the W rows under` and `own × 1000 × (rows over) ≤ sum of the rows over`, the rows over being the W rows from r + 1 up, clipped at row 506 (the `over` the own-step test already holds), each sum greater than 0 (a row between rows without power is no hole). Doubles, one multiply and one compare each side.
- **Frames with signal for the holes** are the cutoff's (`Frames`: the 1 % reference level and ten levels below it) with one difference: a row whose reference level is the lowest cell (no power, or less than 2^-63) has none (`countsSilence: false`), so the side of identical channels has 0 cells with signal and not all its frames. The cutoff and the partial cutoff keep counting such frames, so no earlier figure changed.
- **The range of the figure:** from the first hole row to the cutoff's edge row where the spectrum's own cutoff is found, else to the last row of its spectral bandwidth's content (the row under its lower edge) where one is found, else to row 505; for the mid and the side spectrum the bandwidth is computed for this range only (the design gives them none as a figure). The rows come back from the frequencies (`RowOfUpperEdge`, exact: a row is at least 7 Hz wide). A range with no row reads 0 cells, no share and `fromFrequency` and `toFrequency` of 0.
- **The shares:** per row, hole cells over frames with signal in tenths of a percent, rounded to the nearest with halves up (`(2000 × holes + frames) / (2 × frames)`); `MeasurementLimits.NoPower` (`null` in the JSON) for a row that is not tested or has no frame with signal. The figure is hole cells over cells with signal over the range, in tenths of a percent, the same rounding.
- **Output.** Text: `Mid/Side: mid cutoff 16,882 Hz (step 69.8 dB, 53 of 53 frames), side cutoff 16,925 Hz (step 69.8 dB, 52 of 52 frames)` where there is a pair, and `Spectral Holes: 0.0 % of the cells with signal from 1,981 to 16,882 Hz; mid 0.1 %, side 0.4 %` (without `; mid …` for mono) wherever the spectrum is searched; both after `Spectral Bandwidth` and `Partial Cutoff`. JSON: `spectrum.holes` always, `spectrum.midSide` an object or `null` (with the cutoffs in the shape of `cutoff`, the rows with `unit` and `valuesPerUnit`). **CSV (S8, the brief's reading): `Side Cutoff (Hz)` and `Spectral Holes (%)` after `Partial Cutoff (Hz)`;** S8 (b) had only the side cutoff, and the holes share, the one figure that says how much, was added with it; the mid cutoff stays out (it is the combined cutoff in every file seen). The summary (`ReportSummary`) has `SideCutoff` and `SpectralHolesTenths`.
- **The GUI:** a third form of the Spectrum panel, "Mid/Side", offered where the stream has a pair: two lines (hues of the category charts, legend "mid" and "side"), each with its own cutoff as a dashed line in its hue (the combined cutoff's line is not drawn in this form), the hover text naming the level of each line and the cutoff near its line, dots on both lines; the shares of the holes are not drawn (S9).
- **Articles:** new `spectral-holes` and `mid-side-spectra`. The design put a paragraph into `mid-side-stereo` and `joint-stereo`; both articles are at 390 words, next to the bound of 400, so they link the new article through `related` and the paragraph is its own article. `spectrogram`, `spectral-cutoff` and `spectral-bandwidth` link both.
- **Work and memory.** `SpectrumWeights` rise by 1 for every measured channel (the hole test on the combined spectrum) and the pair adds `PairWeight` = 6 per channel of it, charged per sample (`StreamMeasurer.PairWeight`; the stored bins, the mid and side rows and their counters). `MeasurementWorkTests` (one, two and 32 channels with a pair, 8,000 to 352,800 Hz; the machine's load average was 3 to 4): 0.86 to 1.10 times the reference's time per unit for one and two channels, 1.00 to 1.26 for 32 channels with a pair, at most 2.0 allowed; the pair makes a stereo run 0.97 to 1.03 times as slow as the same stream with an unpaired layout (it is within the weights, the +1 per channel carrying the rest). `EstimateBytes` adds the holes of the combined spectrum (147,456 B), and with a pair 16 N bytes of bins, the rows and averages of mid and side (32 KiB) and two counter sets with holes (884,736 B): CD stereo estimates 988,160 B more than the same stream unpaired (the design said 1.2 MB with the combined holes counted apart); the 32-channel pair at 352.8 kHz allocates less than its estimate, which is under 64 MiB (`TheMemoryEstimateHoldsForAPairOf32ChannelsAtTheLargestFftSize`).
- **Determinism.** `MeasurementDeterminismTests.TheRowsFromTheStoredBinsKeepTheRawRowsHashAndTheMidAndSideRowsHashToAConstant` (the rows from stored bins hash to `RowsHash` itself; the mid and side rows to their own constant) and `TheMidAndSideCountersAndTheHoleCountersOfASyntheticStereoSignalHashToConstants` (the counters of mid and side and the hole arrays of the three spectra, equal across two block sizes, with a figure hash). No banned call; the new kernels carry `AggressiveOptimization`.
- **Goldens:** every measurement golden gains `spectrum.holes` and `spectrum.midSide` (`null` without a pair); `golden_additions.py` checks 248 goldens and finds no other change (`tests/fixtures/measurement/golden-changes.json` now lists these two keys). New goldens: the five synthetic and six encoder-made fixtures, and the four MPEG audio stereo files (`MpegDecoderFixtureTests.MeasuringAddsWhatTheMeasureGoldenHolds`; `ac3/external-ffmpeg-stereo-192k` had one).

### Measured

The model (`measurement_model.py`, its own FFT, mid and side from the full-frame complex bins) and the analyzer agree on every fixture: the rows within a tenth of a dB, the cutoffs as before, the hole cells within 3 % (6 % for the pure tones), the range exact.

| Input | Combined cutoff | Mid cutoff (frames) | Side cutoff (frames) | Holes: combined, mid, side |
| --- | --- | --- | --- | --- |
| `synthetic-stereo-mid-16000-side-11000` | 16,021 Hz | 16,021 Hz (20/20) | 11,025 Hz (20/20) | 0.0, 0.0, 0.0 % |
| `synthetic-stereo-identical-channels` | none | none (0 of 20) | side without power in all 512 rows, 0 cells with signal | 0.0 %, 0.0 %, no cells |
| `synthetic-stereo-independent-noise` | none | none | none (the test allows 6 dB between the rows at a row and 0.5 dB on average) | 0.0, 0.0, 0.0 % |
| `lossy-stereo-lame-j-b64` (LAME 3.100 `-m j -b 64`, tag Lowpass 11,000 Hz, decoded at 24,000 Hz) | 11,016 Hz | 11,016 Hz (45/45, step 67.3 dB) | **10,875 Hz** (33/33, 49.7 dB) | 0.0, 0.0, **12.2 %** (2,013 of 16,449 cells) |
| `lossy-stereo-lame-j-b128` (`-m j -b 128`, tag Lowpass 17,000 Hz) | 16,839 Hz | 16,839 Hz (42/42) | **16,451 Hz** (41/41, 49.7 dB) | 0.0, 0.0, **3.2 %** (458 of 14,108) |
| `lossy-stereo-lame-s-b128` (`-m s -b 128`) | 16,839 Hz | 16,839 Hz (42/42) | 16,796 Hz (42/42) | 0.0, 0.0, 0.0 % |
| `lossy-stereo-oggenc-q0` (oggenc 1.4.2) | 15,246 Hz | 15,246 Hz (42/42) | 15,202 Hz (42/42) | 0.1, 0.1, 0.9 % (116 of 12,705) |
| `lossy-stereo-aac-64k` (FFmpeg 6.1.1) | 12,489 Hz | 12,489 Hz (42/42) | 12,489 Hz (42/42) | 0.0, 0.0, 0.7 % (75 of 10,248) |
| `lossy-stereo-opus-48k` (opusenc 0.2, libopus 1.4) | 20,203 Hz | 20,250 Hz (45/45) | **20,063 Hz** (31/36, 25.2 dB) | 0.0, 0.0, 0.0 % |
| **Side as loud as the mid** (`lossy-stereo-equal-*`, same runs): LAME `-m j -b 64` (decoded at 24,000 Hz) | 10,992 Hz | 10,992 Hz (45/45) | 10,992 Hz (45/45) | 0.5, 2.4, **2.7 %** (472 of 17,264) |
| LAME `-m j -b 128` | 16,839 Hz | 16,839 Hz (42/42) | 16,839 Hz (42/42) | 0.0, 0.0, 0.1 % |
| LAME `-m s -b 128` | 16,839 Hz | 16,839 Hz | 16,839 Hz | 0.0, 0.0, 0.0 % |
| oggenc `-q 0` | 15,246 Hz | 15,246 Hz | 15,202 Hz (42/42, 51.6 dB) | 0.1, 0.1, 0.7 % (89 of 12,850) |
| FFmpeg aac 64k | 12,489 Hz | 12,489 Hz | 12,489 Hz | 0.0, 0.0, 0.0 % |
| opusenc 48k | 20,250 Hz | 20,250 Hz (45/45) | **none found** (step 23.8 dB, 24 of 31 frames) | 0.0, 0.0, 0.0 % |

- **Which encoder showed a side cutoff under the mid's, by the side's level:** with the side 12 dB under the mid: LAME's joint stereo (141 Hz at 64 kbps, 388 Hz at 128 kbps) and opusenc (187 Hz, a step of 25.2 dB just over the threshold); with the side as loud as the mid: LAME's joint stereo has the same cutoff in both spectra and opusenc's side has none found (23.8 dB, just under). oggenc is 44 Hz (a row) under at both levels, LAME's forced stereo and FFmpeg's aac 0 to 43 Hz at both. So the quiet side's lower cutoff followed its level (the side meeting the floor sooner) for LAME and opusenc; only oggenc's row is at both levels. Holes in the side spectrum: with the quiet side LAME `-m j` 12.2 and 3.2 %, oggenc 0.9 %, aac 0.7 %; with the equal side LAME `-m j -b 64` 2.4 % in the mid and 2.7 % in the side spectrum, `-b 128` 0.1 %, oggenc 0.7 %, the rest 0.0 %. The holes of the first set followed the side's level too, and the equal set shows LAME's at 64 kbps in the mid as well. The articles state what both sets show, as observed in one file of each setting and level, with the versions; the analyzer does not use them.
- **The synthetic holes files:** `holes-bands-2-4-8-16` reads 0, 2, 6 and 14 inner rows at 100 % (440 hole cells, 5.3 % of 8,380 from 1,981 to 20,026 Hz) and no hole in the rows next to content; `holes-band-in-half-of-the-frames` 45.0 % at the 6 inner rows (9 of 20 frames lie in the second half), 54 hole cells. The width limit of the design holds as estimated: the window leaves the rows beside content 12 dB under it, so a band of 2 rows has no hole.
- **Sparse spectra:** `harmonic-440-20000` reads 71.7 % (6,600 of 9,200) and `harmonic-440-8000` 79.1 % (2,200 of 2,780 to 7,967 Hz): the gaps between a tone's harmonics are holes by the definition, as the design said; the pure sines read 74 to 75 %.
- **The committed mono lossy files:** 0.0 % for LAME `-b 96`, `-b 160`, `-V 2` and `-V 0`, oggenc, FFmpeg's aac and opusenc; LAME 3.100 `-b 64` 0.3 %, `-V 5` 0.2 %, `-b 64` at 48 kHz 0.8 % and `-b 32` at 22.05 kHz 0.5 % (the design left whether any shows holes **unverified**: four do, a few cells each). White noise, the rolloffs, the lines and `lossy-lame-v0` and `lossy-oggenc-q8` read 0.0 % (at most 0.5 %, `ContinuousSpectraHaveNoHoles`).
- **The committed stereo streams** (goldens): `external-lame-joint-music` (LAME 3.100 `-m j -b 128`, 6 s): cutoff 16,882 Hz, mid 16,882 Hz and side 16,925 Hz (53 and 52 frames), holes 0.0 % (mid 0.1 %, side 0.4 %); `external-lame-stereo-music` (`-m s`): mid 16,925, side 16,882 Hz, 0.0 % everywhere; `external-lame-forced-ms` (`-m f` on 0.5 s of a 440/660 Hz tone): no cutoff in any spectrum, holes 27.7 % (mid 34.0 %, side 26.9 %), the gaps between a tone's partials, not a coder's; `external-shine-joint` (shineenc `-j -b 160`): no cutoff in any spectrum (largest steps 2.4, 3.3 and 0.9 dB), 0.0 % holes; `ac3/external-ffmpeg-stereo-192k`: mid and side 20,766 Hz (72.9 and 73.0 dB, 6/6), 0.0 %.

### Decided by the lead (2026-11-15)

- **CSV:** `Side Cutoff (Hz)` and `Spectral Holes (%)` stay.
- **A second set of encoder files** with the side as loud as the mid was asked for and made (`lossy-stereo-equal-*`, the same six runs, goldens, the articles and these notes rewritten to state both sets).
- **The article for mid/side** stays its own (`mid-side-spectra`).
- **Both hole rules stay:** the range of each spectrum (its own cutoff, else its own bandwidth, else row 505) and silent rows counting as "no signal" for holes only.

## Step 7b: spectral slope

Status: built ([as built](#as-built-step-7b)); decided by the lead (2026-11-15), S11 to S17 as recommended, each with options and a recommendation (numbered after step 7's S1 to S10). It designs the follow-up queued in [plan.md, 0.3](../plan.md#03-lossy-formats-measured) item 2: a figure for what the [spectral bandwidth](#a-spectral-bandwidth) reads as "none found: slope". Host code: one function in `CutoffFinder` on the existing rows and the report's output; no parser, decoder or session change, no finding, no new counter.

- **Where the numbers come from:** the rule below, run in integers by a script of the draft (not committed) on the model's average rows in the committed manifests (`*.expected.json`), which the analyzer matches (`MeasurementFixtureTests`). The analyzer does not compute the figure yet, so every figure here is the model's until the change is built. The FFmpeg runs (6.1.1 of Ubuntu 24.04, as a black box, on the pink source of [`make_external_measurement_fixtures.py`](../../scripts/fixtures/make_external_measurement_fixtures.py)) were made for this draft and are not committed; its 44.1 to 48 kHz run reproduces the committed file's figures exactly.
- **Examples of text** below use the measured figures.

### What is wrong today

- **A fall that reaches the top reads "none found" three times.** FFmpeg's default resampler from 44.1 to 48 kHz (`resampled-ffmpeg-44100-to-48000`) gives no cutoff (largest step 7.8 dB), no bandwidth (slope) and no partial cutoff (0 of 22 frames). The report says nothing about the top of its spectrum, although its 1 kHz bands fall from -57.1 dB at 20.0 kHz to -61.1 at 22.0, -66.6 at 23.1 and -72.2 dB in the top band (22.8 to 23.8 kHz), still falling where the search ends.
- **The same for a lowpass whose response falls to the top.** `synthetic-rolloff-1` (pink noise through one second-order lowpass section at 16 kHz) has no cutoff (18.5 dB) and no bandwidth (slope); its bands fall from -59.2 dB at 16.0 kHz to -97.1 dB in the top band.
- **"Slope" names two shapes.** The bandwidth's reason `slope` means that the band under the floor's run is less than 20 dB above it. That holds for a spectrum still falling at the top (above), and for a skirt above an edge that flattens toward the floor without being flat within 3 dB: `lossy-aac-48k` (from -112.5 dB at 17.6 kHz to -128.4 dB in the top band), `lossy-aac-64k`, `lossy-stereo-equal-aac-64k`, and `lines-16000-then-silence` (the splatter of the frame that holds the cut: -94.7 dB at 17.6 kHz to -108.8 dB in the top band). The second shape has its cutoff found (16,667, 17,313, 12,489 and 16,021 Hz), which states the edge.
- **What a figure must not read as a slope:** content's own tilt (pink noise falls 3 dB an octave, about 0.2 dB per kHz at 20 kHz, **estimate**: 3 / (20 × ln 2)) and the small falls that some synthetic files show in their top 1 kHz without any filter: 2.1 to 4.5 dB in 14 files (tones, A-law content, a DC offset, the 8 kHz loudness files, the splatter above; listed under [Beside the other figures](#beside-the-other-figures)), why is **unverified**.

### The figure

- **The figure:** where the average spectrum is still falling at the top of the search, how far it falls and from where: "Spectral Slope: falls 13.3 dB from 21,328 to 23,766 Hz, 6.8 dB per kHz". The slope is found wherever the spectrum still falls at the top, whether or not the cutoff or the bandwidth is found (a fall that ends in a floor less than 2 kHz wide, at least the top band and short of the band under it, has both); the text line shows it only where no cutoff is found.
- **How, on the 512 quantized rows,** at the end of the stream, in integer thousandths of a dB as `FindBandwidth` works (a row without power is -200 dB), with bands of W rows (1 kHz, the cutoff's band):
  1. **The top band** is the band of W rows that ends at row 506, the bandwidth's floor band.
  2. **Found** where the band of W rows under it is at least 5 dB above it (`S(506 - W) - S(506) ≥ 50 W`, S the sum of the band that ends at a row). Otherwise "none found", with that difference as the **top step** (signed, rounded halves up), as the cutoff gives its largest step.
  3. **The run** starts at row 506 - W and walks down one row at a time while the step at the row (the band that ends at it against the W rows over it, the cutoff's step) is at least 3 dB, and stops at the first candidate (2 kHz). Its lowest row r is the slope's start.
  4. **Reported:** `from`, the upper edge of row r (`Hertz(r + 1)`, the boundary the step at r tests); `to`, the top of the search (`Hertz(507)`); the **fall**, the mean of the band that ends at r less the mean of the top band, in tenths rounded halves up; and the **slope**, the fall divided by the distance from `from` to the middle of the top band, (2 (506 - r) - W) × rate / 2,048,000 kHz (a row is rate / 1,024 Hz wide), in tenths of a dB per kHz rounded halves up.
- **Why from the top and not anywhere:** a run that may start anywhere would find every edge again (the cutoff's) and every steep stretch of content. Anchored at the top it answers one question: is the spectrum still falling where the search ends.
- **Why two thresholds, 5 dB to start and 3 dB to go on** (decision S12): 5 dB clears the incidental falls of 2.1 to 4.5 dB in the top band (the highest, 4.5 dB, is the sine at a quarter of 192 kHz) and finds FFmpeg's resampler (7.8 dB) and the first rolloff (16.4 dB). Going on at 3 dB (the bandwidth's tolerance per 1 kHz band) lets the run follow the fall down to where it is gentler than 3 dB per kHz: the start is then 21,328 Hz for FFmpeg's resampler; with 5 dB to go on as well the run would stop higher.
- **Why the band fall and the slope from it, not a fit over the rows** (decision S11): on the synthetic slopes below a least-squares line over the run's rows gives the construction exactly (6.9, 10.0 and 5.9 dB per kHz for 6.9, 10.0 and 6.0) where the band slope gives 6.7, 9.5 and 6.0; but on a sparse spectrum the rows alternate between lines and floor, and the fit reads the gaps: `levels-square-full-scale` (a full-scale square wave) falls 10.2 dB over its run and fits 0.4 dB per kHz, where the band slope reads 16.4. The band figures use the same band means as the cutoff and the bandwidth, so the three agree on what a band is. The fall matches the construction's level at the middle of the top band (15.6, 33.4 and 7.9 dB); the slope is lower than the construction's by the knee's share of the run.
- **What it is consistent with** (the article says so, without a verdict): a resampler whose transition reaches the top of the search, a lowpass whose response keeps falling to half the sample rate (the rolloff fixtures' sections, `biquad_lowpass` in the fixture script, have a double zero there), an edge within about 2 kHz of the top (then the cutoff is found as well and lies inside the run), or content's own fall at a low rate (at 8 kHz the search ends at 3,961 Hz, where 12 dB an octave is about 4 dB per kHz, **estimate**). It cannot tell them apart and is not the "spectral slope" of music information retrieval (a line fitted over the whole spectrum); decision S13 is the name.
- **Combined and per channel,** as the bandwidth; mid and side do not get one (S13).

### Beside the other figures

The committed fixtures by the draft's rule (the model's rows; cutoff and bandwidth as committed):

| Input | Cutoff | Bandwidth | Spectral slope |
| --- | --- | --- | --- |
| `resampled-ffmpeg-44100-to-48000` | none (7.8 dB) | none: slope | **13.3 dB from 21,328 to 23,766 Hz, 6.8 dB/kHz** |
| `rolloff-1` / `-2` | none (18.5 / 22.3 dB) | none: slope / 20,672 Hz | **35.7 dB from 17,140 Hz, 8.5 dB/kHz / 65.7 dB from 15,504 Hz, 11.3 dB/kHz** (to 21,835 Hz) |
| `rolloff-4` | none (21.0 dB) | 19,380 Hz | none (top step -0.1 dB: it meets the floor first) |
| `levels-square-full-scale` | none | none: slope | 10.2 dB from 20,715 Hz, 16.4 dB/kHz |
| An edge within 2 kHz of the top (12 files: LAME `-b 96` and `-b 160`, oggenc `-q 5`, FFmpeg's aac at 96 kbps, LAME's joint stereo at 64 kbps in both sets, `lines-20500`, `-3200-8000`, `-4400-11025`, the sweep, both holes files) | found | found | 40.1 to 86.6 dB, 18.1 to 51.3 dB/kHz, from 0.9 to 2.0 kHz under the cutoff (the run includes the edge) |
| `lossy-aac-48k`, `-64k`, `lossy-stereo-equal-aac-64k` | 16,667 / 17,313 / 12,489 Hz | none: slope | none (0.6 / 0.6 / -0.1 dB: the skirt) |
| `lines-16000-then-silence` | 16,021 Hz | none: slope | none (2.1 dB) |
| `upsampled-44100-to-48000-24-bit` | 21,750 Hz | 21,797 Hz | none (2.7 dB) |
| `white-44100`, `lossy-lame-v0`, `lossy-oggenc-q8`, the mixed files, `harmonic-*`, `lines-16000-44100-quiet-60` | none | none | none (-0.4 to 0.6 dB) |
| Every other measurement fixture at 8 kHz or more | | | none (at most 4.5 dB) |

- **106 of the 123 fixtures with a spectrum read none, 16 found, 1 is below 8 kHz.** Only four files are found without a cutoff: FFmpeg's resampler, the two rolloffs and the square wave.
- **The incidental top steps** that the 5 dB start keeps out: `truepeak-fs4-192000` 4.5, `truepeak-fs4-96000` 3.2, `levels-dc-offset` and `loudness-gate-straddle-8000` 3.1, `lowbits-alaw-b64-44100`, `-b512-44100`, `sine-bin-center` and three 8 kHz loudness files 3.0, `loudness-range-gates-8000` and the 24-bit upsampled file 2.7, `sine-24-bits` 2.3, `lines-16000-then-silence` 2.1 dB. At 3 dB to start, six of them would be found.
- **FFmpeg runs here (not committed):** the same resampler from 48 to 44.1 kHz reads none: its top band is only 3.7 dB under the band below (it falls 4.4 dB from 20.5 kHz to the top), and it has no cutoff and no bandwidth either; it is the case the 5 dB start gives up (S12). From 44.1 to 96 and to 88.2 kHz the same resampler meets a floor (slope none, cutoffs 25,406 and 25,495 Hz, bandwidths 25,594 and 25,668 Hz: above the old Nyquist rate, as from 32 and 22.05 kHz to 44.1 kHz, 18,346 and 12,705 Hz). Its soxr engine (`-af aresample=resampler=soxr`) from 44.1 to 48 kHz gives a cutoff of 21,703 Hz and no slope; from 48 to 44.1 kHz a cutoff of 21,792 Hz and a slope that holds it (20.5 dB from 20,327 Hz).

### Cost, memory and determinism

- **Work:** none per sample. At the end of the stream, for the combined spectrum and each channel, at most 506 steps of two band sums from the prefix sums `FindBandwidth` already builds. The weights, `MeasurementWorkTests` and `StreamMeasurer.EstimateBytes` do not change.
- **Memory:** none beyond the stack's prefix sums (513 longs, as `FindBandwidth`); no counter, so nothing per frame.
- **Determinism:** integers only (the rows' levels in thousandths come from `DetMath.Log10` once per row at the end of the stream, as the tenths did; the finders take them as integers). The sums of the rows' thousandths are longs; the rows are thousandths of a dB clamped at ±2,000,000 and the largest product, a band sum (at most W × 2,000,000, about 2.6 × 10^8 for W at most 128) times 2,048,000 (the slope's cross-multiplication, times the 2 and 100 of the rounding: about 5 × 10^14), is under 2^49; no floating point at all, so nothing for the scan of banned calls. `MeasurementDeterminismTests` adds the slope of the combined spectrum and of each channel of its synthetic signal to a new figure hash, so the existing constants do not move.
- **Cancellation, the budget's stop and the exception boundary** are unchanged: the figure is made with the others at the close.

### Model, goldens, CSV, GUI, docs

- **The record:** `SpectrumFigures` gains `Slope` (`SpectralSlope`: `IsSearched`, `IsFound`, `FromFrequency`, `ToFrequency`, `FallTenthsOfDb`, `TenthsOfDbPerKilohertz`, `TopStepTenthsOfDb`) and `ChannelSlopes`. No reason code: "none found" has one cause, and the top step says how far it was.
- **JSON:** `spectrum.slope` and `spectrum.channelSlopes`, always written where the spectrum is: `isFound`, `fromFrequency` and `toFrequency` as `{ "value", "unit": "Hz" }`, `fall` and `topStep` in `dB`, `slope` in `dB/kHz`, each with one decimal as the cutoff's `step`; `fromFrequency`, `toFrequency`, `fall` and `slope` 0 where none is found, so the shape does not depend on the audio.
- **Text (decision S14),** after `Spectral Bandwidth`: `Spectral Slope: falls 13.3 dB from 21,328 to 23,766 Hz, 6.8 dB per kHz`, or `Spectral Slope: none found (the top 1 kHz band is 0.6 dB under the band below it)`; printed where the cutoff is not found, since a cutoff inside the run is the same fall seen as an edge (every found slope with a cutoff in the table above has its cutoff inside the run).
- **CSV (S14):** `Spectral Slope (dB/kHz)` after `Spectral Bandwidth (Hz)`, numeric, empty where none is found or nothing is measured; the start frequency and the fall stay in the text and the JSON.
- **GUI (S15):** the Figures line arrives with the text; the Spectrum panel draws nothing new.
- **The model** (`measurement_model.py`) works the figure out in its own code from its own rows, as for the bandwidth; the manifests gain `slope` and `channel_slopes`, and the tests hold the analyzer to them exactly (integers on the same rows).
- **Goldens:** every measurement golden gains the two keys; no existing figure may change, which `golden_additions.py` checks with them listed in `golden-changes.json`. One regeneration.
- **Articles,** each under 400 words, from the fixtures and the model only:
  - new `spectral-slope` (about 250 words): the problem (a spectrum that falls to the top of the search, which neither the cutoff nor the bandwidth describes), how it works (the top band, the 5 dB start, the 3 dB run, the fall and the slope), what it shows and what it cannot tell apart (a resampler's transition, a lowpass that falls to half the sample rate, an edge near the top, steep content at low rates), that it is not a fit over the whole spectrum, and the observations the committed fixtures back (FFmpeg 6.1.1's default resampler from 44.1 to 48 kHz; the rolloffs; FFmpeg's aac at 48 and 64 kbps reading none, their skirt flattening out; the new fixtures' figures);
  - `spectral-bandwidth` (390 words, so a swap and not an addition): its sentence "gentle resamplers read as a slope" becomes a link to the slope, and "None found says why" names it; `spectral-cutoff`, `spectrogram` and `measurements` link it.
- **Docs:** [cli.md](../cli.md) (the line, JSON, CSV), [gui.md](../gui.md) (the Figures line), [development.md](../development.md) (the fixtures), an "As built: step 7b" section here, and [plan.md](../plan.md) marks the queued follow-up built.

### Fixtures and tests

- **Committed, checking it:** the table above. The found cases without a cutoff (`resampled-ffmpeg-44100-to-48000`, `rolloff-1`, `-2`, `levels-square-full-scale`), the skirts that read none (`lossy-aac-48k`, `-64k`, `lossy-stereo-equal-aac-64k`, `lines-16000-then-silence`), the incidental top steps (above, the test of the 5 dB start), and every edge and floor.
- **To make, synthetic** (`make_measurement_fixtures.py`, the `lines()` generator with its `slope` argument, 1 s of mono, 16 bits with TPDF dither; the model's figures, run here):
  - `lines-slope-21000-23900-48000`: flat to 21 kHz, -20 dB at 23.9 kHz (6.9 dB per kHz), the shape of the resampler: 15.6 dB from 20,953 to 23,766 Hz, 6.7 dB/kHz;
  - `lines-slope-18000-22000-44100`: flat to 18 kHz, -40 dB at 22 kHz (10 dB per kHz): 33.4 dB from 17,829 to 21,835 Hz, 9.5 dB/kHz;
  - `lines-slope-20000-22000-44100`: flat to 20 kHz, -12 dB at 22 kHz (6 dB per kHz), a fall that starts 2 kHz under the top: 7.9 dB from 20,026 Hz, 6.0 dB/kHz;
  - `lines-slope-19000-22000-44100`: -6 dB at 22 kHz (2 dB per kHz), under the start: none (top step 1.8 dB).
  - None of the four has a cutoff (largest steps 2.3 to 10.2 dB) or a bandwidth (slope).
- **To make, external** (`make_external_measurement_fixtures.py`, FFmpeg as a black box, committed with its version as `resampled-ffmpeg-44100-to-48000` is; about 80 to 170 KB each, **estimate** from the committed file's 77,516 B):
  - `resampled-ffmpeg-48000-to-44100`: the other direction, none (3.7 dB), the case S12 (a) gives up, so the article can state it;
  - `resampled-ffmpeg-44100-to-96000`: the same resampler meeting a floor above the old Nyquist rate (cutoff 25,406 Hz, slope none);
  - `resampled-ffmpeg-soxr-44100-to-48000`: the steep engine on the same input (cutoff 21,703 Hz, slope none), the counterpart.
- **Unit tests** (`CutoffFinderTests`, hand-made rows): a flat top, a linear fall from a knee (exact fall and slope), a fall that starts at 5.0 dB exactly and at 4.9, a run that dips under 3 dB and resumes (the run stops at the dip), a run that reaches the first candidate, a skirt that flattens, a rise at the top (a negative top step), an edge within 1 kHz of the top, every FFT size, and a rate under 8,000 Hz (not searched). `MeasurementFixtureTests` holds the four found cases and the skirts to the manifests.

### Pull request

- **One change:** the figure for the combined spectrum and each channel, the model, the seven fixtures, one regeneration of the goldens, the article and the docs, with the checks of [CLAUDE.md](../../CLAUDE.md) for the host and the measurement tests (golden, topic, CSV and determinism tests included). No change to the weights or the memory bound.

### Decided by the lead (2026-11-15)

All seven as recommended, option (a) each; S12 after the trade-off was explained (FFmpeg's default 48 to 44.1 kHz resampling stays "none found" with its top step of 3.7 dB, and its fixture records that).

- **S11. What the figure is.** (a) Recommended: a run from the top band down by 1 kHz steps, with its start, its fall between band means and the fall per kHz to the middle of the top band; robust on sparse spectra (the square wave: 16.4 dB/kHz). (b) The same run, with a least-squares line over its rows for the slope: exact on dense spectra (6.9, 10.0, 5.9 dB/kHz on the synthetic slopes), but 0.4 dB/kHz on the square wave for a fall of 10.2 dB. (c) The frequency where the average falls X dB under a reference band: no reference works across contents and rates (the highest frequency at which FFmpeg's resampled pink noise stands 20 dB above its top band is 7,219 Hz, because pink noise rises toward the bass; a band an octave under the top lies in the floor of content upsampled from half the rate).
- **S12. The thresholds.** (a) Recommended: 5 dB between the top band and the band under it to start, 3 dB a band to go on: no incidental top step (at most 4.5 dB) is found, FFmpeg's 48 to 44.1 kHz resampling (3.7 dB) is not. (b) 3 dB for both: finds the 48 to 44.1 kHz case, and six files whose top band is 3.0 to 4.5 dB under (two A-law files, a DC offset, an 8 kHz loudness tone, the true-peak sines at 96 and 192 kHz), so the figure would be printed for tones. (c) 5 dB for both: the run stops higher (FFmpeg's from 22,031 Hz, 11.4 dB, in an earlier run of the draft), further from where the fall begins.
- **S13. Name and scope.** (a) Recommended: "spectral slope", beside spectral cutoff and spectral bandwidth, for the combined spectrum and each channel; the article says it is measured at the top of the search, not over the whole spectrum. (b) "Top slope": no clash with the information-retrieval meaning, but it breaks the family of names. (c) "Rolloff": the fixtures already use it for natural rolloff, and in information retrieval it names a share of the power, a different figure.
- **S14. Output.** (a) Recommended: JSON always; the text line where the cutoff is not found; CSV `Spectral Slope (dB/kHz)` after `Spectral Bandwidth (Hz)`. (b) The text line always, as the bandwidth's: a line on every report that mostly reads "none found". (c) No CSV column: the text and the JSON hold it.
- **S15. GUI.** (a) Recommended: the Figures line only. (b) The run drawn on the Spectrum panel, a segment from `from` to the top at the fall's levels. (c) The top step drawn as well.
- **S16. The bandwidth's reason `slope`.** (a) Recommended: unchanged; the articles explain that it covers a fall to the top (the slope then says how) and a skirt above an edge (the cutoff then says where). (b) Split it into `slope` and `skirt`: it changes the reason of committed goldens (13 files read `slope` with a cutoff found), which `golden_additions.py` would have to allow. (c) Let the floor's run follow a sloping floor, so `lossy-aac-48k` and `-64k` would find a bandwidth: it changes committed figures and needs its own thresholds; a later design if a user asks.
- **S17. Fixtures.** (a) Recommended: the four synthetic slopes and the three FFmpeg files above. (b) The synthetic files only: the article then has no observation for the other direction or the steep engine. (c) (a) and FFmpeg's default from 32 and 22.05 kHz to 44.1 kHz too, for an observation in the bandwidth's article that this resampler leaves content above the old Nyquist rate (18,346 and 12,705 Hz here).

## As built: step 7b

The spectral slope of [Step 7b](#step-7b-spectral-slope), S11 to S17 as decided (option (a) each).

### Departures and readings

- **Code:** `CutoffFinder.FindSlope` on the same prefix sums as `FindBandwidth`, integers only (the largest product is under 2^49), once at the close of the stream for the combined spectrum and for each channel. `SpectralSlope` and `SpectrumFigures.Slope` and `ChannelSlopes`; `StreamMeasurer.EstimateBytes` counts 32 bytes more for each. No counter, weight or memory change.
- **Rounding:** the fall is the band means' difference from rows in thousandths, rounded to tenths once, the slope is worked out from the unrounded sum difference (`fall × 2,048,000 / (W × distance × rate)`), both rounded to the nearest with halves up, as the design states. The run's loop condition is the design's: the lowest row stays at or above the first candidate.
- **Output:** the JSON writes `slope` and `channelSlopes` always (`isFound`, `fromFrequency`, `toFrequency`, `fall`, `topStep`, `slope`; with `--explain` the description and the topic `spectral-slope` on `slope`); the text line `Spectral Slope` follows `Spectral Bandwidth` where the cutoff is not found (`MeasurementFigure.SpectralSlope`); the CSV column `Spectral Slope (dB/kHz)` follows `Spectral Bandwidth (Hz)`, with one decimal, empty where none is found. The GUI's Figures line takes the line from `MeasurementText.Lines`; nothing is drawn.
- **The model** (`find_slope` in `measurement_model.py`) is its own code from the design's text, on its own rows; it also computes its figures in integers. `MeasurementFixtureTests` holds the analyzer to it: found or not and the frequencies exactly, the fall, the slope and the top step within two tenths, since the two sets of rows differ by a tenth of a dB. The unit tests (`CutoffFinderTests`) hold `FindSlope` to a loop-based reference exactly, on twelve shapes at every FFT size.
- **Fixtures:** the four synthetic files are named `synthetic-lines-slope-21000-23900-48000`, `-18000-22000-44100`, `-20000-22000-44100` and `-19000-22000-44100` (76 to 83 KB; the `synthetic-` prefix is every synthetic file's) with `no_cutoff` in their construction, seed 31 and dither seed 32; the three external ones are `resampled-ffmpeg-48000-to-44100`, `resampled-ffmpeg-44100-to-96000` and `resampled-ffmpeg-soxr-44100-to-48000` (72, 94 and 77 KB), made by FFmpeg 6.1.1-3ubuntu5 as a black box with flac 1.4.3. The committed `resampled-ffmpeg-44100-to-48000` regenerates byte for byte.
- **Articles:** new `spectral-slope` (381 words with its front matter); `spectral-bandwidth` keeps its 390 by trading words (its "none found" sentence and the resampler remark link the slope); `spectral-cutoff`, `spectrogram` and `measurements` link it in `related`.
- **Determinism:** `MeasurementDeterminismTests.TheSpectralSlopeOfTheSlopeFixturesHashesToAConstant` hashes the integer figures of six fixtures (`SlopeHash`); the existing constants did not move. The kernel has no floating point.
- **Goldens:** every measurement golden (and the ALAC, TTA, Matroska, AC-3 and MPEG audio ones) gains `spectrum.slope` and `spectrum.channelSlopes`; `golden_additions.py` checks 269 goldens and finds no other change (`golden-changes.json`).

### Measured

The model and the analyzer agree on every fixture, and every figure of the table in Step 7b stands: 13.3 dB from 21,328 to 23,766 Hz, 6.8 dB per kHz for FFmpeg's default resampler from 44.1 to 48 kHz; 15.6 dB from 20,953 Hz at 6.7 dB per kHz, 33.4 dB from 17,829 Hz at 9.5 and 7.9 dB from 20,026 Hz at 6.0 for the synthetic slopes, none (top step 1.8 dB) for the fourth; none for `resampled-ffmpeg-48000-to-44100` (top step 3.7 dB), `-44100-to-96000` (cutoff 25,406 Hz, bandwidth 25,594 Hz) and the soxr file (cutoff 21,703 Hz, bandwidth 21,750 Hz, top step 1.0 dB).

## Step 8: inter-channel coherence

Status: signed off by the lead, 2026-11-23, every decision as recommended (S18 to S26, numbered after step 7b's S11 to S17), with S20's 0.85 confirmed on the committed and new fixtures in the implementation (the margin is thin, see [As built: step 8](#as-built-step-8)); built. It designs item 13 of [plan.md, 0.4](../plan.md#04-free-decoders-and-routes-complete), which replaced decision S10's "Not planned" for coherence. Host code in the measurer, on the pair of [Step 7](#c-midside-spectra) (`StreamMeasurer.FindPair`, `FftPlan.Bins`); no parser, decoder or session change, and no finding about the audio (decision 6).

- **Where the numbers come from:** a throwaway prototype of this draft (numpy, its own FFT and the rules below, not committed), run on:
  - three 6 s stereo pink noise inputs at 44.1 and 48 kHz, 16 bits: independent channels, and a pink mid with an independent pink side 4.8 dB and 12 dB under it (the source's own coherence 0.00, 0.31 and 0.81 in every band);
  - their encodes by TwoLAME 0.4.0 (`-m j -b 64` to `-b 192`, `-m s -b 128`), FFmpeg 6.1.1's `aac` (48 to 96 kbps, with its defaults and with `-aac_pns 0`), opusenc 0.2 with libopus 1.4 (24 to 64 kbps) and LAME 3.100 (`-m j -b 128`), decoded by FFmpeg 6.1.1 (opusdec for Opus) to floats;
  - the committed `mpeg-audio/layer3/external-xing-mpeg2`, `external-xing-joint`, `external-fhg-acm19-mpeg2` and `external-fhg-acm34-mpeg2`, decoded by FFmpeg, and the committed `measurement/lossy-stereo-*` FLAC files;
  - the stated bounds are the analyzer's own "Intensity Stereo Bound" series of each encode (the CLI built at 1ae45c1b8). No music was among the inputs.
- **Examples of text** below show the format; their numbers are the prototype's.

### What the figure can and cannot show

- **Magnitude-squared coherence** of two channels x and y at a frequency f is γ²(f) = |S_xy(f)|² / (S_xx(f) S_yy(f)), from the averaged cross-spectrum and the two averaged power spectra (Welch 1967; Carter, Knapp and Nuttall 1973). It runs from 0 to 1. It is 1 where one channel is the other through a filter that stays the same over the averaging (a gain, a sign, a delay), and 0 where no such filter relates them. Read as a share: the part of one channel's power at f that a fixed linear filter from the other channel predicts.
- **Intensity stereo** codes one signal above a bound and rebuilds both channels from it, each scaled by its own factor per band and coding unit:
  - Layers I and II: above the bound subband the samples are coded once and each channel keeps its own scale factors (ISO/IEC 11172-3 2.4.2.3, read: "In Layer I and II the joint-stereo mode is intensity-stereo"), so the factor changes every 384 samples (one scale factor part);
  - Layer III: an intensity position per scale factor band and granule of 576 samples (2.4.3.4.9.3); a position of 0 or 6 in MPEG-1 silences one channel there;
  - AAC: a position per band and frame, with a sign from codebook 14 or 15 and ms_used (ISO/IEC 14496-3 4.6.8.2.3, as [coding-graphs.md](coding-graphs.md) cites it);
  - Opus: bands from the `intensity` band up are coded with one shape for both channels (`compute_theta` sets `qn = 1`, so the angle is 0), each channel scaled by its own band energy per CELT frame, with an `inv` flag per band that flips the sign where the band has bits for it (libopus 1.5.2 `celt/bands.c`, BSD-3-Clause, read for this draft).
- **So the coherence is near 1 only where the factor holds over the FFT frame.** A frame lasts 85 to 170 ms and spans several coding units, so a factor that changes inside it lowers the coherence, and a sign that flips inside it cancels the cross-spectrum. In the prototype, above the stated bound and under the encoder's lowpass:
  - TwoLAME `-m j -b 128` and `-b 192`: 0.89 to 0.92 on independent channels, 0.94 to 0.96 with the side 12 dB under the mid;
  - libopus at 24 kbps: 0.91 to 0.95 on independent channels, 0.96 to 0.99 with the side 12 dB under; at 48 kbps on independent channels the stated bound is 3,200 Hz but the coherence rises only at 12,000 Hz (0.61 to 0.76) and 15,600 Hz (0.99): below, the bands have the bits to code `inv`, whose sign follows the noise from one CELT frame to the next (**inference** from the source, not traced in the stream);
  - FFmpeg 6.1.1's `aac` at 64 and 96 kbps: no band between its stated bound (median 5,685 to 9,647 Hz) and its lowpass reaches 0.86, with or without perceptual noise substitution; at 48 kbps only the band at the lowpass does, for one source, and no run is found. Noise substitution decorrelates on its own: at 64 kbps the side-12 dB source falls from 0.86 at 3 kHz to 0.01 at 12 kHz with it, from 0.95 at 4 kHz to 0.20 at 12 kHz without. Why there is no rise is **unverified**: the stated figure is the lowest band of codebook 14 or 15, so the bands above it need not all be intensity coded, and the signs may change per frame.
- **Coherence near 1 has other causes,** which the figure cannot tell apart and the article names:
  - mono or near-mono content, one source panned between the channels, a mono bass;
  - a side channel that mid/side coding quantized to nothing (LAME 3.100 `-m j -b 128` writes no intensity stereo, yet the side-12 dB source reads 0.85 or more from 10,853 Hz; the committed `lossy-stereo-lame-j-b128` from 11,456 Hz, where step 7 measured the side cutoff under the mid's);
  - libopus at 64 kbps on the side-12 dB source: coherent from the lowest band, the bands under the intensity bound coded with a narrow angle;
  - libvorbis's channel coupling at low quality: the committed `lossy-stereo-oggenc-q0` reads 0.85 or more from 689 Hz, `lossy-stereo-equal-oggenc-q0` from 5,168 Hz (the Vorbis parser states no bound; the mechanism is **unverified**, libvorbis not read).
- **Real stereo recordings are not assumed to stay low.** The plan's draft said they "stay well below it"; the prototype's source with a side 12 dB under the mid reads 0.81 in every band, and a near-mono recording reads near 1. The figure therefore looks for a **rise**: coherent above a frequency, less coherent under it.
- **A delay between the channels** keeps each bin's coherence but turns the cross-spectrum's phase across a band, so the band sums below cancel: a delay of 1 ms turns the phase once around per kHz (**estimate**). The figure measures scaled copies without delay, which is what intensity stereo leaves; spaced microphones read low.

### What is computed

- **The pair** is step 7's: front left and front right, or the two channels of a stream without a layout (decision S18). No pair, no coherence.
- **Per frame, the cross-spectrum rows:** from the bins `FftPlan.Bins` already stores for the pair, per bin X_L X_R\* = (Lr Rr + Li Ri) + i (Li Rr − Lr Ri), summed per row in bin order and scaled by the plan's `_scale`, as `RowsFromBins` sums the powers. The two power rows are the pair's channel rows, which exist.
- **Over the stream:** the real and imaginary sums of each row over every frame (512 complex accumulators, 8 KiB), beside the pair's power sums that `_average` already holds. The averaging is the spectrum's: every frame of the periodic Hann window, 85 to 170 ms, hop half, the same frames as every spectral figure, so gaps and withheld spans are left out as there.
- **Bands:** the figure tests the band of W rows (1 kHz, the cutoff's band) under a row r, from the sums of its rows: 80 to 128 bins (92 at 44.1 kHz and 4,096 points, 84 at 48 kHz, 128 at 8 kHz, 80 at 192 kHz).
- **Rows for the report:** each row's coherence from the stream sums of its own bins, for the JSON and the GUI; a row where either channel has no power has none.

### The estimator's bias and the minimum count

- **Independent averages:** adjacent Hann bins correlate with an amplitude coefficient of 2/3, and bins two apart with 1/6 (worked out from the window's squared Fourier series), so B adjacent bins count as about B / 1.94 independent averages: 41 to 66 for a band in one frame. Frames overlapped by half add about 0.8 each (half-overlapped Hann windows correlate as 1/3; Welch 1967). **Estimates** from the window, checked at zero coherence below.
- **Bias and spread** with n_d averages (Bendat and Piersol; Carter, Knapp and Nuttall; quoted, **unverified** against a copy here): at zero true coherence the estimate averages 1 / n_d; in general it is biased up by about (1 − γ²)² / n_d, with a random error of about √2 (1 − γ²) / (|γ| √n_d) of γ².
  - **Checked at zero:** independent channels read a median band coherence per frame of 0.013 to 0.021 (1 / 47 = 0.021 is the mean), and row coherences over 128 frames of 0.002 to 0.004 (1 / 216 = 0.005).
- **What that gives:**
  - one frame's band test is usable on its own: with no true coherence it cannot reach 0.85 (the chance is about 0.15^40); with a true 0.81 its error is about 0.035, so roughly one frame in eight passes 0.85 (**estimate**);
  - the stream's band coherence over 10 frames has an error of about 0.012 at a true 0.81, so 0.85 is 3.3 errors away; **at least 10 frames** (about 0.5 s at 44.1 kHz) are needed for the figure, "none found: fewer than 10 frames" otherwise;
  - the rows of the report (2 to 8 bins each) have a bias of about 1 / (1.6 F) at zero for F frames: 0.03 at 20 frames, 0.005 at 128. The JSON gives the frame count beside them; the figure never reads a single row.

### The figure

- **Near 1 is 0.85** (decision S20): `20 |S_xy|² ≥ 17 S_xx S_yy` over the band, in doubles, both powers above 0. The basis, from the prototype: the highest band coherence of an input without intensity stereo is 0.81 (the side-12 dB source), the lowest of a band inside an intensity stereo run 0.85 to 0.89 (Xing's `external-xing-joint`, TwoLAME on independent channels). The margin is thin; the fixtures fix it, as the cutoff's thresholds were fixed.
- **The range** is the holes' (see [As built: step 7, second change](#as-built-step-7-second-change)): from the band ending at the combined spectrum's cutoff edge where found, else at the last row of its spectral bandwidth's content, else at row 505. Above an encoder's lowpass every frame has "signal" against the floor of its own row, and the floor is incoherent, so the search must end at the content's edge.
- **The run ("stays"):** walking down from the top of the range one row at a time, while the stream's band of W rows under the row is coherent; the run's lowest band starts at the **start frequency**, the lower edge of that band's lowest row. Every band of the run is coherent; there are no exceptions.
- **Found** where the stream has at least 10 frames, the run is at least W rows (1 kHz) long, and it stops above 0 Hz (a band under it is not coherent: the rise). Otherwise none found, with a reason:
  - `notCoherent`: the top band is not coherent; the text gives its coherence;
  - `reachesStart`: every band down to 0 Hz is coherent (near-mono content, identical channels, or intensity stereo from below 1 kHz);
  - `tooShort`, `tooFewFrames`.
- **The share of frames that show it:** per frame and candidate row r, the same test on that frame's own band under r, counted in a counter set of the pair (`All` at the level of the pair's mean power under r, as the cutoff's counters; `Coherent` beside it, 2 × 147,456 B). At the end, for each row, the frames with signal by the cutoff's rule (the level 1 % of the row's frames reach, ten exponents under it) and those of them coherent: 512 shares in tenths of a percent. The figure's frames are those of the run's first full band (the band of W rows that starts at the start frequency): "in 123 of 128 frames with signal".
- **Why the stream sums decide the frequency and the frames give the share** (decision S19): the stream's sums average over every frame, so their error is the smallest; the frame test counts where the factor held within one frame. A walk on the per-row shares (at least half the frames coherent) finds intensity stereo used in part of the stream or with factors that change between frames, which the stream sums dilute: libopus at 24 kbps on independent channels 8,203 Hz against 9,375 Hz from the stream sums (stated 8,000), at 48 kbps 11,953 against 15,281 Hz.
- **Unit** (decision S22): coherence in percent, tenths in the integers, as the holes' shares are (`unit` "%", `valuesPerUnit` 10): 85 % is 0.85.
- **Text,** after `Mid/Side`, where the stream has a pair and the spectrum is searched:
  - `Inter-Channel Coherence: 85 % or more from 2,756 to 17,270 Hz, in 123 of 128 frames with signal`;
  - `Inter-Channel Coherence: none found (the top band reads 3.2 %)`, `… none found (85 % or more at every frequency from 0 Hz)`;
  - for a stream whose parser states a bound, the comparison follows (below).

### Beside the stated bound

- **What the parsers state:** "Intensity Stereo Bound" per unit, as a series with that quantity (MPEG audio all layers, AAC, Opus), in Hz at the units that have one: the bound subband's lower edge (Layers I and II), the lowest line of the intensity positions over the frame's granules (Layer III), the lowest band of codebook 14 or 15 (AAC), the first intensity band (Opus).
- **What the host reads:** the stream's series of that quantity, never a node name; its values sorted, the lower median (the value at (n − 1) / 2), and n. A constant for the quantity in `Core.Abstractions`, which the three parsers and the host share, replaces the three string literals (decision S21).
- **What is reported:** the measured start, the stated median and its count, and their difference in Hz (measured minus stated), all as figures:
  - `Inter-Channel Coherence: 85 % or more from 2,756 to 17,270 Hz, in 123 of 128 frames with signal; the stated intensity stereo bound has a median of 2,756 Hz over 230 frames, 0 Hz apart`;
  - `Inter-Channel Coherence: none found (the top band reads 2.1 %); the stated intensity stereo bound has a median of 842 Hz over 57 frames`.
- **No finding, no word that judges** (decision S21): not "agrees", "mismatch" or "fake". A difference has known causes that the article lists with the fixtures that show them:
  - the bound stated in frames with little above it: `external-fhg-acm34-mpeg2` states 842 Hz in 57 of its 80 frames, all in its tone and chord sections, whose only content above 1 kHz is a 3,300 Hz tone in both channels; its noise section states no bound, and there the decoded audio (the analyzer's decoder: side as loud as the mid in step 7's rows) is not coherent;
  - content coherent under the bound: `external-xing-mpeg2` reads 2,347 Hz against a median of 3,216 Hz, its 3,300 Hz tone being in both channels; TwoLAME on the side-12 dB source 2,239 against 2,756 Hz;
  - factors or signs that change inside an FFT frame (Opus's `inv`, above), or a stated figure that is only the lowest intensity band (AAC);
  - frames that state 0 Hz (`external-xing-*`: frames 58 to 60 of 74, in the pause of the signal, by their position), which the median passes over.
- **Decoded lossless streams** have no stated bound: the line is the measurement alone, worded as the spectral cutoff is ("measured from the decoded audio"), and the article says what it is consistent with (intensity stereo, a side quantized to nothing by mid/side coding, near-mono content) and that the analyzer names no encoder from it.

### The prototype's table

At 0.85, W rows of 1 kHz, the range end crudely set at the last row within 60 dB of the loudest (the build uses the holes' range); "stated" is the median of the analyzer's per-unit series and the units that have one:

| Input | Frames | Start (stream sums) | Start (shares, at least half) | Frames at the first full band | Stated |
| --- | --- | --- | --- | --- | --- |
| the three sources, TwoLAME `-m s -b 128`, LAME `-m j` on independent channels | 128 | none | none | | none |
| TwoLAME `-m j -b 128`, independent / side 12 dB under | 128 | 2,756 / 2,239 Hz | 2,713 / 2,196 Hz | 123 / 128 of 128 | 2,756 Hz, 230 of 230 frames |
| TwoLAME `-m j -b 192`, independent / side 12 dB under | 128 | 11,025 / 10,767 Hz | 10,982 / 10,724 Hz | 123 / 125 of 128 | 11,025 Hz (8,269 to 11,025), 230 / 227 frames |
| LAME 3.100 `-m j -b 128`, side 12 dB under | 128 | 10,853 Hz | 10,724 Hz | 83 of 128 | none |
| opusenc 24 kbps, independent / side 12 dB under | 139 | 9,375 / 7,594 Hz | 8,203 / 7,594 Hz | 127 / 139 of 139 | 8,000 Hz, 301 of 301 packets |
| opusenc 48 kbps, independent / side 12 dB under | 139 | 15,281 / 7,312 Hz | 11,953 / 7,312 Hz | 139 of 139 | 3,200 / 8,000 Hz |
| opusenc 64 kbps, independent / side 12 dB under | 139 | 15,562 Hz / reaches 0 Hz | 15,516 Hz / reaches 0 Hz | 139 of 139 | 5,600 Hz |
| FFmpeg `aac` 64 kbps, defaults and `-aac_pns 0`, both sources | 128 | none | none | | 5,685 to 8,958 Hz, 113 to 259 of 260 frames |
| `external-xing-mpeg2` (tompg 3.0, MPEG-2, 22.05 kHz) | 40 | 2,347 Hz | 2,606 Hz | 21 of 21 | 3,216 Hz, 74 of 74 frames |
| `external-xing-joint` (tompg 3.0, MPEG-1, 44.1 kHz) | 40 | 4,307 Hz | 2,326 Hz | 15 of 18 | 2,833 Hz, 74 of 74 |
| `external-fhg-acm19-mpeg2` (l3codeca 1.9, MPEG-2) | 41 | 2,326 Hz | 2,304 Hz | 33 of 33 | 2,680 Hz, 40 of 74 |
| `external-fhg-acm34-mpeg2` (l3codecp 3.4, MPEG-2) | 44 | none | none | | 842 Hz, 57 of 80 |
| `lossy-stereo-opus-48k` / `-equal-opus-48k` (FLAC) | 45 | 7,406 / 15,562 Hz | 7,359 / 15,516 Hz | 45 of 45 | (lossless) |
| `lossy-stereo-oggenc-q0` / `-equal-oggenc-q0` | 42 | 689 / 5,168 Hz | 646 / 4,996 Hz | 42 of 42 | (lossless) |
| `lossy-stereo-lame-j-b128` / `-j-b64` (24 kHz) | 42 / 45 | 11,456 / 5,367 Hz | 11,413 / 4,758 Hz | 29 of 42 / 26 of 45 | (lossless) |
| `lossy-stereo-aac-64k`, `-equal-*` but oggenc and opus, `lossy-stereo-lame-s-b128` | 42 to 45 | none | none | | (lossless) |

- **At 0.80** the side-12 dB source reaches 0 Hz (no rise, not found), TwoLAME on it starts at 1,981 Hz and LAME's joint stereo at 7,020 Hz; **at 0.90** TwoLAME on independent channels starts at 14,470 Hz (its bands read 0.89 to 0.92) and `external-xing-joint` at 12,618 Hz. Hence 0.85 (S20).

### Cost, memory and determinism

- **Work (estimates; `MeasurementWorkTests` sets them):** per frame the cross rows (two products and an add for each part, and the row sums: about as much as `MidSideRows`), the stream sums (1,024 adds), and per candidate row of the frame four band sums, three products and a compare, then one counter increment: about 1 ns a sample of each channel of the pair, so `PairWeight` rises from 6 to about 8 units. Nothing at the end beyond 512 rows and one walk.
- **Memory** per stream with a pair: the stream sums 8 KiB, the frame's cross rows 8 KiB, four suffix arrays 16 KiB, the counter set 294,912 B, the record's rows and shares 2 KiB: about 330 KB, so CD stereo goes from about 5.2 to 5.5 MiB and the 32-channel pair at 32,768 points from about 27.5 to 27.8 MiB; two of the largest still fit the bound of 64 MiB. `StreamMeasurer.EstimateBytes` adds each, and the 65,535-channel header test holds the estimate.
- **Determinism:**
  - the products are formed as written, two roundings each, never fused; the parts of a bin are added in bin order, the rows over frames in frame order (the stream's order), the band sums from suffix sums from row 506 down, as `Count` forms them; `Vector128` element-wise at most;
  - no logarithm, no trigonometry, nothing from `DetMath` but what the FFT already uses; the tests compare products (`20 |C|² ≥ 17 S_xx S_yy`), and the reported coherence is one IEEE division per row, `floor(1000 γ² + 0.5)` in tenths of a percent, halves up;
  - inputs are already clamped and cleaned of non-finite values, and there is no recursive state, so nothing to flush;
  - `MeasurementDeterminismTests` keeps every existing constant (the rows of the pair do not change) and adds hashes of the cross rows, the stream sums and the counter set for its synthetic stereo signal, equal across two block sizes.
- **Cancellation, the budget's stop and the exception boundary** are unchanged: the work runs in `ProcessFrame` and is charged with the block.

### Model, goldens, CSV, GUI, docs

- **The record:** `SpectrumFigures.Coherence` (`CoherenceFigures`, null without a pair): the pair's channel indices, `Rows` (512, tenths of a percent, `NoPower` where a channel has none), `Frames`, `IsSearched`, `IsFound`, `Reason`, `FromFrequency`, `ToFrequency`, `TopBandTenths`, `FramesShowing`, `FramesWithSignal`, `Shares` (512, tenths of a percent), and `Stated` (median, units, difference; null without a stated series).
- **JSON:** `spectrum.coherence`, an object or `null`, always written where the spectrum is; frequencies as `{ "value", "unit": "Hz" }`, the rows and shares with `unit` and `valuesPerUnit`, `stated` an object or `null`.
- **Text:** as above. **CSV (decision S24):** `Inter-Channel Coherence from (Hz)` after `Side Cutoff (Hz)`, empty where none is found; the stated median stays in the text and the JSON.
- **GUI (decision S23):** the Figures line, and a "Coherence" form of the Spectrum panel where the stream has a pair: the rows from 0 to 100 %, the per-row share of frames as a second line, the start as a dashed line, and the parser's stated median as a second dashed line in another hue where there is one.
- **The model** (`measurement_model.py`) computes the figure in its own code, as the prototype did; the tests hold the analyzer to it: frequencies exact, rows and shares within one tenth.
- **Goldens:** every measurement golden gains `spectrum.coherence` (`null` without a pair); `golden_additions.py` lists it, and no existing figure may change. One regeneration.
- **Articles,** under 400 words, from the specifications, the fixtures and the model:
  - new `inter-channel-coherence`: the estimate, the band and the frames, the 85 %, what a rise is consistent with (intensity stereo, a side quantized to nothing, near-mono content) and what lowers it (factors and signs that change inside a frame, delays), the comparison with the stated bound and its known causes, and the observations the committed fixtures back, with versions and settings;
  - `intensity-stereo` (417 words already: a swap, not an addition) and `mid-side-spectra` (400) link it through `related`.
- **Docs:** [cli.md](../cli.md), [gui.md](../gui.md), [development.md](../development.md) (fixtures, model), the formats' "What is reported" where they state the bound ([mpeg-audio.md](../formats/mpeg-audio.md), [aac.md](../formats/aac.md), [opus.md](../formats/opus.md)), an "As built: step 8" section here, and [plan.md](../plan.md) marks item 13.

### Fixtures and tests

- **Committed, lossy, measured through the analyzer's decoders** (each gains a `.measure.json` golden where it has none):
  - `mpeg-audio/layer3/external-xing-mpeg2` and `external-xing-joint` (tompg 3.0) and `external-fhg-acm19-mpeg2`: a start near the stated median (above);
  - `external-fhg-acm34-mpeg2`: a stated bound and no figure, the first known cause of a difference;
  - the Opus fixtures that state a bound (`ogg/external-opusenc-*`, `external-libopus-stereo-*`): measured; what they show is **unverified**;
  - the stereo files that have measurement goldens (`external-lame-joint-music`, `-stereo-music`, `-forced-ms`, `external-shine-joint`): no stated bound, the figure as measured.
- **Committed, lossless:** the twelve `measurement/lossy-stereo-*` files of step 7 (above): Opus and Vorbis show a rise, LAME's joint stereo too (its side), FFmpeg's `aac` and the left/right counterparts do not.
- **To make, external** (`make_external_measurement_fixtures.py`, 2 s of stereo, the step 7 source with the side 12 dB under the mid, and a new one with independent channels; each lossy stream also committed under its format's folder for the comparison, and decoded to FLAC by its own decoder or FFmpeg as a black box):
  - **Layer II:** TwoLAME 0.4.0 `-m j -b 128` and `-b 192` (bounds 2,756 and 11,025 Hz in the prototype) and `-m s -b 128`, the counterpart; the plan's first fixture;
  - **Opus:** opusenc at 24 kbps on both sources (a start at the stated 8,000 Hz), and at 48 kbps on independent channels (the `inv` case);
  - **AAC:** FFmpeg's `aac` at 64 kbps (`-aac_is 1`, its default, and `-aac_pns 0`) on both sources, the stated bound without a rise; FAAC through `faac_tool.py` on both, to find an AAC encoder whose intensity stereo shows a rise (**unverified**: not run here). FAAC 1.40.0's streams are measured through the analyzer's AAC decoder; FFmpeg's `aac` streams are measured through their FLAC decodes, without a stated bound.
- **To make, synthetic** (`make_measurement_fixtures.py`, exact by construction): independent channels (none); a side 12 dB under the mid (0.81 everywhere, none); identical channels (reaches 0 Hz); independent noise under 4 kHz and the right channel half the left above it (a start at 4 kHz, coherence 1); the same with the factor changing every 384 samples (Layer II's part) and every 1,152 samples, and with the sign flipping every 960 samples (the `inv` case, none); the right channel the left delayed by 1 ms (none); 16-bit TPDF dither in each case.
- **Unit tests** (scripted decoders, as `MeasurementLevelsTests`): each reason, ties of the walk, the 10-frame minimum, a row where one channel is silent, the pair's rows unchanged, every cutting of a stream into blocks giving the same figures, and the stated median (odd and even counts, a stream without the series).
- **Work and memory:** `MeasurementWorkTests` with a pair at every FFT size and 32 channels with a pair; `MemoryTests` holds the estimate.

### Pull request

- **One change:** the figure, the comparison, the quantity constant in the three parsers (their goldens do not change), the model, the fixtures, one regeneration of the goldens, the article and the docs, with the checks of [CLAUDE.md](../../CLAUDE.md) for the host, the measurement tests and the MPEG audio, Opus and AAC tests.

### Decisions for the lead

The lead took the recommendation of each decision on 2026-11-23: S18(a) to S26(a); S20's 0.85 is confirmed on the committed and new fixtures in the implementation pull request and comes back to the lead if it does not hold. The options are kept for the record.

- **S18. Which channels.** (a) Recommended: step 7's one pair (front left and right, or the two channels without a layout). (b) Every pair a layout names, surround pairs too: AAC and Opus can code those in intensity stereo, but no fixture shows it, and each pair costs about 330 KB and a text line. **Taken: (a), 2026-11-23.**
- **S19. What decides the frequency.** (a) Recommended: the stream's band sums (the plan's running cross-spectrum), with the frames' share at the run's first band beside it; the smallest error, but intensity stereo used in part of the stream, or with signs that flip between frames, is diluted (libopus at 48 kbps on independent channels: 15,281 Hz). (b) The per-row shares, a run where at least half the frames are coherent: follows partial use (11,953 Hz there) but rests on one-frame tests with an error of about 0.035. (c) Both, as two figures: more text for a difference the shares already hold in the JSON. **Taken: (a), 2026-11-23.**
- **S20. Near 1.** (a) Recommended: 0.85, between the side-12 dB source's 0.81 and the lowest band of an intensity stereo run, 0.85 to 0.89; fixed by the fixtures. (b) 0.90: TwoLAME on independent channels and `external-xing-joint` start 9 to 12 kHz above their bound. (c) 0.80: content coherent at 0.80 to 0.85 under a bound pulls the start down (TwoLAME on the side-12 dB source: 1,981 Hz against 2,756). **Taken: (a), 2026-11-23,** to be confirmed on the fixtures in the implementation pull request.
- **S21. The comparison with the stated bound.** (a) Recommended: the stated median, its count and the difference as figures beside the measured start, no finding, the host reading the series by a shared quantity constant. (b) As (a) with an info finding `measure.intensity-bound-differs` beyond 1 kHz: through `--fail-on info` it acts as a verdict, and the known causes (acm34's frames without content, content coherent under the bound) are not errors of the file. (c) No comparison: the reader sets the parser's series beside the figure. **Taken: (a), 2026-11-23.**
- **S22. The unit.** (a) Recommended: percent, in tenths, as the holes' shares: the writers and the CSV handle it, and 85 % reads as the share of one channel's power the other predicts. (b) A number from 0 to 1 in thousandths, as the literature writes coherence: a figure without a unit, which no writer has yet. **Taken: (a), 2026-11-23.**
- **S23. GUI.** (a) Recommended: the Figures line and a Coherence form of the Spectrum panel (rows, shares, the start and the stated median as lines). (b) The Figures line only. **Taken: (a), 2026-11-23.**
- **S24. CSV.** (a) Recommended: `Inter-Channel Coherence from (Hz)` after `Side Cutoff (Hz)`. (b) No column. **Taken: (a), 2026-11-23.**
- **S25. The name.** (a) Recommended: "inter-channel coherence", the plan's and the literature's term (`inter-channel-coherence`). (b) "Stereo coherence": shorter, but the pair can be the front pair of a surround stream. (c) "Channel correlation": correlation is another measure (signed, at zero lag, over all frequencies). **Taken: (a), 2026-11-23.**
- **S26. AAC fixtures.** (a) Recommended: FFmpeg's `aac` as the case of a stated bound without a rise, and FAAC tried for one with a rise in the pull request, its lossy streams compared once the AAC decoder lands. (b) Leave AAC to the AAC decoder's pull request in 0.5. **Taken: (a), 2026-11-23.**

### Amendments after the review (2026-11-27)

The independent review (`notes/2026-11-27/replicated-bands/review.md` of the private repository, B1 and B2) found false finds the first trial did not count, and the lead decided both fixes.

- **S28, amended: a frame counts for a band only where the band is new** (B1). Where the band's fine structure correlates at 1/2 or more (`4 S_tp² ≥ S_tt S_pp`, `S_tp > 0`) with the same rows in the previous frame used, the frame counts for no pair of that band: neither as a frame with signal nor as a match. A stationary signal's frames are one trial, not many, and with 250 to 500 shifts per band one of them correlates by chance in every frame. The first frame, a band without signal in the previous frame and the first frame after a band without signal count as before. Cost: one more correlation per band and frame (about 6,000 multiplies), and 512 doubles of state (`_previous`); the counters and the weights stand.
- **S27, amended: a band is the rows of 1 kHz, but at least 21 rows** (B2). `ReplicatedBandsCounters.RowsOf` is `max(CutoffGeometry.BandRows, 21)`, with the grid step `max(1, W / 4)`: 23 rows at 44.1 kHz and 21 at 48 kHz as before, 21 rows (1.8, 2.0, 3.6 and 3.9 kHz) at 88.2, 96, 176.4 and 192 kHz instead of 12, 11, 6 and 5, and wider than 21 below 44.1 kHz as before. Rows are fs / 1,024 at every rate, so a correlation of 1/2 over 5 to 12 rows happens by chance among the offsets tested; at 21 rows the thresholds are those the trial fixed. The shifts of 1 kHz or more and the periodicity check "under 1 kHz" become W rows. The other measurements keep their band of 1 kHz. Bands, shifts and counters are fewer at high rates (the same 93 bands at every rate from 44.1 kHz up).
- **S28, amended again: at least 20 counted frames for a band to pass** (F1 of the fix review; the lead, 2026-11-27). The gate leaves a short stream with few frames per band, and 5 matches among about 250 offsets pass by chance at 50 %: `external-opusenc-speech.opus` (SILK-only, no folding) read found with 10 counted frames. `MinimumReplicatedBandFramesCounted` is 20; the 10-frame minima of the stream and of the reasons stay. The 4 s Opus files use 46 frames, the HE-AAC passing bands had 29 to 36 in the first trial.
- **A reason for a steady signal** (F2): `Steady` ("none found (no band changes in 10 frames: the signal is steady)") where bands have signal in 10 frames, counted before the gate, but too few frames count for any band after it; `NoSignal` is now only the case of no signal. The model and the JSON (`steady`) follow.
- **Scope, amended: CELT folding is not detected** (the lead, 2026-11-27). The design named folding beside SBR and spectral extension. The reason (corrected 2026-12-27, [step 9, continued](#step-9-continued-celt-folding)): the copy is nearly exact, but only on CELT's own frames and transform lines. This spectrum spans several CELT frames, whose sources and signs differ (**inference**), so a fold does not reach a correlation of 0.5 in half of the frames; in the second trial 0 of 42 Opus files with CELT frames are found (the harmonic files read stretches below the top before the gate and none after). The figure's text, the article and the documentation of Opus and of the command line say so. Whether the band energy envelopes, which folding preserves, separate folded from unfolded bands was left to a design with a trial; [it does not](#step-9-continued-celt-folding).
- **The share stays at 50 %** (the lead, 2026-11-27), on the second trial's margins below.
- **The second trial** (scripts and outputs in `notes/2026-11-27/replicated-bands/trial2/` of the private repository; the earlier 344-file list restricted to audio files, plus 3 s of white noise at 96 and 192 kHz, three seeds each: 241 files). The first run of the trial counted the JSON sidecars of the sample kit as files (117 of its 291 "files without replication"); the counts below are of audio files. Truth: 29 replicated files (the SBR files, those whose golden names a "Start Frequency"; `eac3-signal-spx-long`; the synthetic copy, two patches, narrow patch and blend 50); 42 Opus files with CELT frames (folding possible, counted apart; the stream and its decode); 170 without replication (SILK-only Opus included, noise included).

| rule | replicated found of 29 | Opus (CELT) found of 42 | false finds of 170 |
|---|---|---|---|
| first rule, 50 % | 25 | 1 (`external-opusenc-16-harmonic`, run apart) | 17 (`synthetic-lines-*`, `synthetic-holes-*`, `synthetic-stereo-mid-16000-side-11000`, `resampled-ffmpeg-44100-to-96000`; the review: white noise at 192 kHz found in 3 of 3) |
| gate and 21 rows, 50 % | 25 | 0 | 1 (`external-opusenc-speech`, SILK-only) |
| gate, 21 rows and 20 counted frames, 50 % | 25 | 0 | **0** (noise at 96 and 192 kHz included) |
| gate and 21 rows, 45 % (before the 20-frame minimum) | 29 | 0 | 1 (the same file) |

  - The four replicated files missed at 50 % are Nero's: `external-nero-rom-aac-mono-cbr32` and the `neroAacEnc` HE-AAC v2 files of 1002, 1070 and 1330, whose top bands read 48.5 to 48.6 %.
  - **Margins at 50 %, with the minimum:** the weakest passing bands read 50.0 % (`eac3-signal-spx-long`, iTunes HE-AAC 48, the neroAacEnc HE mono files); the strongest failing non-periodic band (with 20 counted frames) of a file without replication reads 48.1 % (`synthetic-replicated-glide`), then 25.0 % (`synthetic-replicated-offset-changes`), 23.8 % and 20.0 %. A missed Nero file reads 1.4 points under the threshold. Before the minimum, SILK-only Opus bands read 46.2 to 63.6 % with 10 to 19 counted frames.
  - **At 45 %** every replicated file was found, but the glide's strongest band read 44.8 %, 0.2 points under it, and the speech file was found; 45 % was not rerun with the minimum.
  - **The first trial's statements** "no file without replication is found at either threshold" and its counts of 42 files found were wrong as written (17 of the 42 were false finds); the choice of (a) over (c) stands on the HE-AAC files it lost (qaac, Winamp, iTunes), which the second trial does not change.
  - Not repeated: (c) under the gate.

### Unverified claims and estimates

- The prototype ran on synthetic noise only; how music behaves (panned sources, reverberation, a mono bass), and so the margin of 0.85, is **unverified** until fixtures with music are measured.
- The cost and memory figures are estimates from the arrays and from the mid/side work of step 7; the bias formulas beyond zero coherence are quoted from the literature, not checked against a copy here; the effect of a delay is worked out, not measured.
- Why FFmpeg's `aac` shows no rise above its stated bound, and how libvorbis couples its channels at low quality, are not established; libopus's `inv` is an inference from its source.

### Sources for this step

- ISO/IEC 11172-3:1993 2.4.2.3 (the mode and mode_extension, read); 2.4.3.4.9.3 and ISO/IEC 14496-3 4.6.8.2.3 as [coding-graphs.md](coding-graphs.md) and the parsers cite them; libopus 1.5.2 `celt/bands.c` (`compute_theta`, `quant_band_stereo`) and `celt/rate.c` (the intensity parameter), BSD-3-Clause, read on 2026-11-23.
- P. D. Welch (1967), above; G. C. Carter, C. H. Knapp and A. H. Nuttall, "Estimation of the magnitude-squared coherence function via overlapped fast Fourier transform processing", IEEE Transactions on Audio and Electroacoustics 21(4) (1973); J. S. Bendat and A. G. Piersol, "Random Data: Analysis and Measurement Procedures" (Wiley), its coherence error formulas; the last two not read for this draft.
- The tools of the prototype: TwoLAME 0.4.0, FFmpeg 6.1.1 (Ubuntu's 6.1.1-3ubuntu5), opus-tools 0.2 with libopus 1.4, LAME 3.100, numpy 2.5.3; `lame --longhelp` for LAME's modes and `ffmpeg -h encoder=aac` for `-aac_is` and `-aac_pns` (both on by default).

## As built: step 8

The inter-channel coherence of [Step 8](#step-8-inter-channel-coherence), S18 to S26 as decided (option (a) each), with S20's 0.85 confirmed on the fixtures below.

### Departures and readings

- **Code:**
  - `FftPlan.CrossRows` (the cross-spectrum of the pair per row, from the stored bins, two products and an add for each part, never fused, scaled as the power rows are);
  - `StreamMeasurer` adds the frame's cross rows to the stream's sums (1,024 doubles) and counts the frame in a `CoherenceCounters` set (`All` and `Coherent`, 2 × 147,456 B) from the first full band of 1 kHz (row W - 1) to row 505, with the test `20 |C|² ≥ 17 Sxx Syy` in `CoherenceFinder.IsCoherent`, shared with the stream's walk;
  - `CoherenceFinder.Find` does the walk on the suffix sums of the stream's power and cross rows, once at the close of the stream; `CutoffFinder.Frames` (now `internal`, on the `All` array) gives the frames with signal;
  - `PairWeight` is 8 (was 6), and `EstimateBytes` and `RecordBytes` add the arrays (about 330 KB);
  - `SpectrumFigures.Coherence` (`CoherenceFigures`), `CoherenceReason`, `StatedIntensityBound`, `MeasurementLimits.CoherenceThresholdTenths` and `MinimumCoherenceFrames`.
- **The range** is the holes' (the combined cutoff's edge, else the bandwidth's content, else row 505). The top band is the band of W rows that ends at its last row; `tooShort` is a range without a full band.
- **The reasons** are tested in this order: `tooFewFrames` (under 10 frames), `tooShort`, `notCoherent` (the top band), `reachesStart` (the walk reaches the first full band, row W - 1, with every band coherent).
- **The frames of the figure** are those of the run's first full band (the band of W rows that starts at the start frequency), counted from the counters at the row where that band ends. The design's prototype table gave 21 of 21, 33 of 33 and 15 of 18 for `external-xing-mpeg2`, `external-fhg-acm19-mpeg2` and `external-xing-joint`; the build reads 18 of 33, 17 of 33 and 14 of 19. The frames with signal agree for the second; the per-frame test is the design's, and `external-fhg-acm19-mpeg2` has 16 coherent frames (its tone and chord sections) against 17 of noise-section frames that are not (checked frame by frame in numpy).
- **The stated bound** is attached by the host (`StatedBound.Attach`, at the two places the report's measurements are set): the lower median of the values of the series whose `Quantity` is `SeriesQuantities.IntensityStereoBound`, rounded to whole hertz (halves up), over the series' values, and the difference to the start where one is found.
- **Output:**
  - text line `Inter-Channel Coherence` after `Mid/Side` (the design's wording; the stated clause counts "units", the word that covers a frame and an Opus packet);
  - JSON `spectrum.coherence` (an object, `null` without a pair; `rows` and `shares` with `unit` "%" and `valuesPerUnit` 10; `stated` an object or `null`; with `--explain` the description and the topic `inter-channel-coherence`);
  - CSV `Inter-Channel Coherence from (Hz)` after `Side Cutoff (Hz)`;
  - the GUI's Figures line and a "Coherence" form of the Spectrum panel (the rows and the shares as two lines from 0 to 100 %, the start and the stated median dashed).
- **The model** (`find_coherence`, `count_coherence` in `measurement_model.py`) is its own code from the design's text on its own bins; `MeasurementFixtureTests` holds the analyzer to it (frequencies, reason and frame counts exact, the 512 rows and shares within a tenth of a percent, rows under the levels' rounding noise left out).
- **Determinism:** `MeasurementDeterminismTests` keeps every existing constant and adds `CrossRowsHash` (the raw cross rows) and `CoherenceHash` (the counter set, the stream's cross sums and the figures, equal for blocks of 4,096 and of 7,777 samples).
- **Goldens:** every measurement golden (and the ALAC, TTA, Matroska, AC-3, MPEG audio, Ogg, FLAC, Musepack, Monkey's Audio, TAK, TrueHD and WavPack ones) gains `spectrum.coherence`; `golden_additions.py` checks 365 goldens and finds no other change. The goldens of `external-xing-*`, `external-fhg-acm19-mpeg2` and `external-fhg-acm34-mpeg2` and of five Opus fixtures are new (`MpegDecoderFixtureTests`, `OpusDecoderFixtureTests`).
- **Article:** new `inter-channel-coherence`; `intensity-stereo` and `mid-side-spectra` link it in `related`, with no words added.

### S20's threshold on the fixtures

The measurement through the analyzer's own decoders and the numpy prototype of the design agree on every start (2,347, 4,307 and 2,326 Hz for the three MPEG streams, and the starts of the `lossy-stereo-*` files below). Band coherence, 1 kHz bands (23 rows at 44.1 kHz, 46 at 22.05 kHz):

| Input | The run's lowest band, and the band under it | Start |
| --- | --- | --- |
| the sources: side 12 dB under the mid, 44.1 and 48 kHz | no run: 0.8065 and 0.8031, the highest band of each | none |
| `external-xing-mpeg2` (tompg 3.0) | 0.8553, 0.8485 | 2,347 Hz (stated median 3,216) |
| `external-xing-joint` (tompg 3.0) | 0.8508, 0.8493 (0.849 to 0.851 only from 4.2 to 4.4 kHz, a slow rise around it) | 4,307 Hz (stated 2,833) |
| `external-fhg-acm19-mpeg2` | 0.9249, 0.5072 | 2,326 Hz (stated 2,680) |
| `lossy-stereo-twolame-j-b128`, `-equal-` | 0.8518, 0.8415; 0.8712, 0.8309 | 2,283; 2,756 Hz |
| `lossy-stereo-twolame-j-b192`, `-equal-` | 0.8582, 0.8419; 0.8736, 0.8434 | 10,810; 11,025 Hz |
| `lossy-stereo-opus-24k`, `-equal-` | 0.8509, 0.8324; 0.8666, 0.8373 | 7,688; 9,422 Hz |
| `lossy-stereo-opus-48k`, `-equal-` | 0.8649, 0.8483; 0.9020, 0.8424 | 7,406; 15,563 Hz |
| `lossy-stereo-oggenc-q0`, `-equal-` | 0.8502, 0.8428; 0.8526, 0.8413 | 689; 5,168 Hz |
| `lossy-stereo-lame-j-b128`, `-j-b64` (side 12 dB under) | 0.8507, 0.8446; 0.8524, 0.8500 | 11,456; 5,367 Hz |
| `lossy-stereo-twolame-s-b128`, `-lame-s-b128`, `-aac-64k` and `-aac-64k-nopns` (both sources), `-equal-lame-j-*` | no run: top bands of 0.0 to 34.8 % | none |

- **The margin is thin where the coherence rises slowly through the threshold.** The side-12 dB source stays under 0.81, and every run's lowest band reads 0.8502 or more (`lossy-stereo-lame-j-b64` has 0.8500 under its run: a band of 0.85 either side of the threshold), but `external-xing-joint` rises slowly through the threshold (0.823 at 3.4 kHz, 0.841 at 3.9 kHz, 0.849 to 0.851 only for the bands from 4.2 to 4.4 kHz, 0.858 at 4.6 kHz and 0.861 at 5 kHz; its factor changes inside the frames), so its start moves with the threshold: 3,747 Hz at 0.83, 4,307 Hz at 0.85, 4,996 Hz at 0.86 and 12,317 Hz at 0.88 (the stated median is 2,833 Hz). At 0.80 the start of `external-xing-joint` is 2,326 Hz. Where a run's band readings are this close to the threshold, the start frequency is a reading of the band, not an edge: it is approximate where the rise is slow, and the threshold decides found versus none, not the exact start. The share of frames and the stated median stand beside it for that reason. The lead kept 0.85 on 2026-11-23 with this caveat.
- **The larger corpus** (every MPEG audio and Opus fixture of the repository, 266 files, measured once): a run is found in `external-lame-v0-replaygain`, `-vbr-v2`, `external-ffmpeg-remux` and `-vbr` (one or two frames with signal at 12.6 to 16.2 kHz, test signals with the same tones in both channels), in the fhg surround files (947 Hz, a base stereo of a surround stream) and in `external-m3e-*`; no other file without a stated bound has one, and 24 files report none for fewer than 10 frames. The Opus files that state a bound start within 187 to 328 Hz of it (`external-opusenc-music-5ms` 11,813 against 12,000 Hz, `external-opusenc-cvbr` 5,344 against 5,600 Hz, `external-opusenc-96` 11,672 against 12,000 Hz), and four start 2.2 to 9.8 kHz under it (`external-ffmpeg-opus`, `external-libopus-stereo-hybrid-20ms`, `external-opusenc-hard-cbr`, `external-libopus-stereo-celt-lowdelay`): the known cause of content coherent under the bound.
- **The lossy streams of TwoLAME and opusenc** are committed under their formats' folders, from the same pink-noise sources as the FLAC decodes (`make_external_mpeg_fixtures.py`, `make_external_vorbis_opus_fixtures.py`; each with its manifest and goldens, and a `.measure.json`): `mpeg-audio/layer2/external-twolame-joint-pink-b128`, `-b192`, `-pink-side-12-db-b128` and `-b192` (32 and 48 KB), `ogg/external-opusenc-24-pink-equal` and `-pink-side-12-db` (6 KB). The measured start beside the stated median:

  | Stream | Start | Stated median | Difference |
  | --- | --- | --- | --- |
  | TwoLAME 0.4.0 `-m j -b 128`, uncorrelated channels / side 12 dB under | 2,756 / 2,283 Hz | 2,756 Hz over 77 frames | 0 / -473 Hz |
  | TwoLAME 0.4.0 `-m j -b 192`, uncorrelated channels / side 12 dB under | 11,025 / 10,810 Hz | 11,025 Hz over 77 frames | 0 / -215 Hz |
  | opusenc 0.2 `--bitrate 24`, uncorrelated channels / side 12 dB under | 9,422 / 7,688 Hz | 8,000 Hz over 101 units | +1,422 / -312 Hz |
  | FAAC 1.40.0 `-b 64`, uncorrelated channels / side 12 dB under | none / 431 Hz | 689 Hz over 88 units | none / -258 Hz |
- **FAAC** (`faac_tool.py`, 1.40.0 and 2.2.0 built from their pinned commits) was tried on the same two sources at 64 kbit/s, decoded by FFmpeg 6.1.1 (FAAC 1.40.0's two streams are measured through the analyzer's own decoder since 0.5, see the table and the last bullet below). FAAC 1.40.0 states an "Intensity Stereo Bound" of 689 Hz in all 88 frames of both files. On the side-12 dB source its decode reads 85 % or more from 431 Hz to 11,886 Hz, in 30 of 42 frames with signal (a start 258 Hz under the stated bound, with the stated median 689 Hz over 88 frames): the AAC case of a stated bound with a start near it that S26 asked for, though the source itself reads none (79.3 % at the top band), so the decode is more coherent than the source (the committed `aac/faac-1.40-pink-side-12-db-adts`). On the uncorrelated source the decode reads none (the top band reads 1.1 %), with the same stated bound. FAAC 2.2.0 (HE-AAC) shows none on either source (top bands of 0.2 and 3.2 %) and states 2,067 Hz in two and three units. FFmpeg's `aac` shows none with and without noise substitution (top bands of 14.7 % and 0.0 %). The two FAAC 1.40.0 streams are committed (`aac/faac-1.40-pink-equal-adts`, `aac/faac-1.40-pink-side-12-db-adts`, with manifests and goldens).
  - **Through the analyzer's decoder** (`aac/faac-1.40-pink-equal-adts` and `-pink-side-12-db-adts`, goldens `.measure.json` through `AacDecoderFixtureTests`; the measurer and its rules are unchanged): 43 frames in place of FFmpeg's 42, with the same stated bound (689 Hz in 88 units). The side-12 dB stream reads from 431 Hz (the same start, 258 Hz under the stated bound) to 12,059 Hz (FFmpeg's decode: 11,886 Hz), in 28 of 43 frames with signal (FFmpeg's: 30 of 42), and its top band reads 99.8 %; the uncorrelated stream reads none, its top band 0.4 % (FFmpeg's: 1.1 %). The case S26 asked for, a stated bound with a start near it, stands. The differences from the FFmpeg decodes have two causes: the analyzer measures all 90,112 decoded samples, the 1,024 priming samples included (an ADTS stream states no delay), where FFmpeg drops them, so there is one more frame and every frame sits half a hop off; and both streams code noise substitution, which each decoder fills with its own noise.

## Step 9: replicated bands

Status: signed off by the lead, 2026-11-26, every decision as recommended (S27 to S35, numbered after step 8's S18 to S26). It designs the measurement of item 2 of [plan.md, 0.5](../plan.md#05-aac-and-wma), which the lead split from the HE-AAC pull request on 2026-11-26: HE-AAC merges without it, and this measurement follows as a pull request of its own once this design is signed off (decision S10 put it into 0.5 with the HE-AAC decoder, whose fixtures show it). Host code in the measurer, on the combined spectrum's rows (`StreamMeasurer.ProcessFrame`); no parser, decoder or session change, and no finding about the audio (decision 6). What the parsers could state about the same mechanisms (the SBR patch layout) is a coding figure, kept apart ([below](#beside-the-coded-data)).

- **Where the numbers come from:** a throwaway prototype of this draft (numpy, its own FFT and the method below, not committed; the script and its output are in the private notes of 2026-11-26), run on:
  - the committed HE-AAC files that hold content above the SBR start: ten of `aac/sample-kit` (qaac 3.07, Winamp's aacPlus 1.3 and Fraunhofer encoders, neroAacEnc 1.5.4.0, iTunes 12.13, Nero Burning ROM; the sample kit's synthetic 10 s `music-44k-stereo.wav`) and `aac/apple-he-m4a-cbr-st44`; the stated SBR start is the "Start Frequency" node of each file's golden report;
  - counterparts without replication: AAC LC (`external-nero-rom-aac-cbr128`, `external-itunes-aac-lc-128-tagged`), MP3 (`external-itunes-mp3-cbr128-joint`, and `external-nero-rom-mp3pro-cbr64`, whose SBR part FFmpeg does not decode), and the step 1 files `measurement/lossy-lame-b64`, `-oggenc-q2`, `-aac-48k` and `-opus-48k`;
  - Opus: `ogg/external-opusenc-24-mono`, `-24-pink-equal`, `-hard-cbr`, `-96` and `-speech`;
  - E-AC-3 with spectral extension: the committed `ac3/derived-ffmpeg-eac3-mono-48k-spx-delta` (11 frames), and `csi_miami_stereo_128_spx.eac3` (Dolby's encoder, 20.9 s), which `check_eac3_samples.py` downloads in CI and which is not committed;
  - synthetic 4 s inputs at 44.1 kHz: a sawtooth at 220 Hz, a sawtooth gliding up one octave, white noise, and white noise whose 3 to 8 kHz is copied 5 kHz up in each block of 2,048 samples (FFT domain, the same shift in every block);
  - every lossy file decoded by FFmpeg 6.1.1 as a black box (the analyzer's HE-AAC decoder is on its branch). No real music was among the inputs.
- **Examples of text** below show the format; their numbers are the prototype's.

### What a replicated band is

- **SBR** (ISO/IEC 14496-3 4.6.18, as the HE-AAC decoder cites it): the decoder splits the core's output into 32 QMF bands, builds the high band from the crossover band kx up by copying low bands up patch by patch (4.6.18.6.3), filters each copied band with the inverse filter of its noise floor band (4.6.18.6), scales it to the transmitted envelope, adds noise and sinusoids (4.6.18.7) and synthesizes 64 bands at twice the core's rate.
  - A patch copies QMF band k − s into band k. In the analyzer's decoder (`SbrLayout`, after libxaac) the stride s is even, so the offset is a multiple of fs / 64 at the output rate: 689 Hz at 44.1 kHz, 16 rows of the spectrum (a row is fs / 1,024).
  - In the decoded spectrum the detail inside the envelope above kx repeats the detail of the band s × fs / 128 lower, within each SBR frame, under a smooth gain, flattened in part by the inverse filter and diluted by the added noise and sinusoids.
- **E-AC-3's spectral extension** (A/52:2018 Annex E 3.6.4, as [ac3.md](../formats/ac3.md#decoding) and the decoder cite it): the transform coefficients from the copy start up to the begin bin are copied above the begin bin band by band, wrapping back to the copy start when the copy region runs out; each band is blended with noise by its position (the higher the band, the more noise) and scaled by its coordinate.
  - The offset is the begin bin minus the copy start in bins of fs / 512 (93.75 Hz at 48 kHz, 2 rows), larger after each wrap, so the bands of one block can have two or three offsets.
- **CELT's folding** (RFC 6716 5.3.4.3: a band without at least half a bit per sample gets no bits "and folding is used instead"; the decoding is `quant_partition` of libopus 1.6.1 `celt/bands.c`, BSD-3-Clause, which the analyzer's `CeltBands` follows): a band without pulses is filled with the normalized coefficients of the bins just under the folding band's start, plus or minus 1/256 per bin, renormalized and scaled by the band's coded energy.
  - Without a folding source (the lowest bands, or `spread` aggressive on long blocks without a time-frequency change) the band is filled with noise from the generator instead, or left empty.
  - The offset is set per band and frame by the allocation (`lowband_offset`), in bins of fs / 1,920 at 20 ms (25 Hz at 48 kHz), so it can change from band to band and frame to frame.
- **What the three share:** within a coding frame, the fine structure of a band (its detail under the smooth envelope) is a copy of the fine structure of a lower band at a fixed offset in Hz. A natural spectrum has no such relation, except a periodic one: a harmonic sound repeats its fine structure every f0, at every multiple of it.

### What the figure can and cannot show

- **It shows** a stretch of frequencies near the top of the content whose rows, frame after frame, match the rows a fixed offset lower, with the offsets, and the share of frames that show it.
- **It cannot tell the mechanisms apart,** nor name an encoder: SBR, spectral extension and folding read alike, and so would any process that copies spectrum upward. The article says which coders do it and what each looks like in the committed fixtures.
- **Periodic content matches too:** in the prototype a sawtooth at a constant 220 Hz matches at every multiple of 220 Hz in every band (100 % of the frames). The periodicity check ([The figure](#the-figure-2)) rejects such bands, and with them a replicated band whose source is a sustained harmonic sound, which then reads as not found.
- **What lowers the match:** the noise SBR adds and its inverse filter, spectral extension's blend (stronger toward the top: Dolby's `csi_miami_stereo_128_spx.eac3` reads 50 to 52 %, at the threshold), CELT offsets that change from frame to frame, and frames whose band holds little (they count as frames with signal that do not match).
- **Where the content is too short or too low:** `aac/fdkaac-he` and `aac/faac-2.2-he` (1.5 s) hold nothing above 1 kHz louder than -106 dB, so no band has signal; their streams read "none found".

### What is computed

- **The basis** (decision S27): the combined spectrum's 512 rows of each frame (fs / 1,024 each: 43.1 Hz at 44.1 kHz), which every stream with a spectrum already has. No further FFT, no bins, no per-channel work: the patches of SBR and spectral extension are the same in every channel, and the combined spectrum keeps the pattern. In the prototype, bins (10.8 Hz) correlated less than rows over the same bands (qaac's first patch: 0.49 to 0.56 against 0.53 to 0.67; Dolby's file: 0.31 to 0.40 against 0.35 to 0.51), at about 16 times the work.
- **Which frames** (decision S30): every second frame of the spectrum (an even hop index from the stream's origin, so the frames do not overlap and the choice depends on stream positions alone), with the spectrum's gaps and withheld spans left out as there.
- **The fine structure:** per frame, x[r] = ln P[r] (`DetMath.Ln`; a row under 10^-30 counts as 10^-30) minus the mean of x over the rows within 150 Hz on each side (H rows, H = round(150 / row width), at least 2), from row 0 to 511.
- **Bands and shifts:** a band is W rows (1 kHz, as step 8: 23 rows at 44.1 kHz, 21 at 48 kHz), starting on a grid of G = max(1, W / 4) rows from 1 kHz up; a shift d is every whole number of rows from round(150 Hz / row width) up to the band's start minus 1 (the source band starts at row 1 or higher).
- **The frame test** (decision S28): per frame, band b and shift d, the sums S_tt, S_ss and S_ts of the target's rows, the source's rows and their products; the band **matches** at d when S_ts > 0 and 4 S_ts² ≥ S_tt S_ss (a correlation of at least 0.5), both bands with signal. The products are summed through prefix sums of x[r] x[r − d] per shift and of x² (one pass per shift), so a band costs three subtractions.
- **Signal:** a band has signal in a frame when the sum of its rows is at least W × 10^-10 (-100 dB of a full-scale sine, in the rows' own scale). The prototype also tried a threshold relative to each band's loudest frames (its 99th percentile minus 30 dB): the HE-AAC shares rose by about 0.1 and so did the counterparts' content matches (to 0.41), so the absolute floor alone keeps the wider margin.
- **Counters over the stream:** per grid band and shift, the frames with signal in both bands and the frames that match (two `int` per pair). Nothing else is kept per pair: the periodicity check reads the match counts (below).

### The figure

- **The band's shift:** at the end, each grid band's shift is the one of at least 1 kHz with the most matching frames (ties to the smaller shift); its **share** is those frames over the frames with signal at that shift, in tenths of a percent.
- **The periodicity check** (decision S29): a band is **periodic** where some shift under 1 kHz matches in at least half as many frames as its shift does. Periodic bands do not pass.
  - In the prototype (with the frames' mean correlation in place of the counts, to be confirmed with the counts in the build): the constant sawtooth reads 0.90 to 0.98 under 1 kHz in every band, the gliding one 0.33 to 0.85, every passing HE-AAC band at most 0.25.
- **A band passes** where it has at least 10 frames with signal, its share is at least 50 %, and it is not periodic.
- **Stretches:** the rows covered by passing bands, joined across gaps shorter than half a band (W / 2 rows), which bridges the edge between two patches: there the bands straddle two shifts, and the QMF bands overlap by about half a band, so the bands within it fail (Winamp's aacPlus HE v2: a gap from 12,016 to 12,317 Hz between offsets of 5,512 and 9,647 Hz).
- **The range** is the holes' and the coherence's (see [As built: step 7, second change](#as-built-step-7-second-change)): up to the band ending at the combined spectrum's cutoff edge where found, else at the last row of its spectral bandwidth's content, else at row 505.
- **Found** where the highest stretch ends within one band (W rows) of the range's top, is at least one band long, and the stream has at least 10 frames used. Its lower edge is the **start frequency**, its offsets are listed from low to high, with the stretch of each. Otherwise none found, with a reason:
  - `notMatching`: the top band does not pass; the text gives its share and, where it is periodic, says so;
  - `notAtTop`: stretches exist, but none reaches the top of the range (the prototype's `external-nero-rom-aac-mono-cbr32`: 3,919 to 8,355 Hz in two stretches, the range ending at 10,724 Hz);
  - `tooFewFrames`, `noSignal` (no band has 10 frames with signal).
- **Why the top:** every mechanism above fills the spectrum from a start up to the top of the coded content, and a match in the middle of the spectrum alone is more often content (the counterparts' best bands, at 2 to 3 kHz with offsets near 2 kHz, are the synthetic source's own pattern).
- **Unit** (decision S33): frequencies and offsets in Hz (whole rows, rounded to whole hertz); shares in percent, tenths in the integers, as the holes' and the coherence's.
- **Text,** after `Inter-Channel Coherence`, where the spectrum is searched:
  - `Replicated Bands: from 9,518 to 20,413 Hz, matching the rows 6,202 and 11,025 Hz lower, in 53 to 90 % of the frames with signal`;
  - `Replicated Bands: none found (the top band matches in 12.3 % of the frames with signal)`; `… none found (the top band is periodic)`; `… none found (from 3,919 to 8,355 Hz, below the top of the content)`;
  - measured from the decoded audio, as the spectral cutoff is worded; no word that judges.

### The prototype's table

At the rules above (rows, every frame of the prototype's own framing, W / 4 grid, the absolute floor); "stated" is the "Start Frequency" node of the golden report:

| Input | Frames | Stretches and offsets | Shares | Stated SBR start |
| --- | --- | --- | --- | --- |
| qaac 3.07 `--he -c 64` | 216 | 9,518 to 20,413 Hz: 6,202, then 11,025 Hz | 53 to 90 % | 9,647 Hz (QMF band 28) |
| Winamp aacPlus 1.3, HE 64 kbit/s (ADTS) | 218 | 9,518 to 20,198 Hz: 6,202, 11,025 Hz | 62 to 88 % | 9,647 Hz |
| Winamp aacPlus 1.3, HE v2 32 kbit/s | 214 | 6,503 to 12,016 Hz (5,512) and 12,317 to 16,107 Hz (9,647; one band 4,134), joined across 301 Hz | 50 to 77 % | 6,546 Hz |
| Winamp's Fraunhofer encoder, HE v2 32 kbit/s | 215 | 6,503 to 16,107 Hz: 5,512, 9,647 Hz | 51 to 82 % | 6,546 Hz |
| neroAacEnc 1.5.4.0, HE mono / HE v2 32 kbit/s | 215 / 216 | 8,656 to 16,107 Hz (6,891, 8,958) / 8,656 to 13,954 Hz (6,891), the range ending at 16,322 Hz | 50 to 75 % | 7,235 Hz |
| iTunes 12.13 HE 48 kbit/s | 215 | 8,441 to 18,906 Hz: 8,269, 10,336 Hz | 50 to 87 % | 8,613 Hz |
| Nero Burning ROM AAC 64 kbit/s (HE by the program's choice) | 215 | 9,518 to 16,322 Hz: 6,891 Hz | 53 to 89 % | 9,647 Hz |
| Nero Burning ROM AAC mono 32 kbit/s | 215 | 3,919 to 6,202 and 7,364 to 8,355 Hz: 2,756 Hz; the range ends at 10,724 Hz | 51 to 52 % | 3,445 Hz |
| Winamp aacPlus 1.3, HE mono 8 kbit/s (output 16 kHz) | 163 | 3,000 to 4,500 Hz (2,500) and 5,250 to 7,250 Hz (4,750), 750 Hz apart | 51 to 65 % | 2,875 Hz |
| `aac/apple-he-m4a-cbr-st44` (1.2 s) | 22 | 9,518 to 20,413 Hz: 6,202, 11,025 Hz (one band 4,823) | 53 to 100 % | 9,647 Hz |
| AAC LC, MP3, Vorbis, FFmpeg's `aac`, Opus at 48 kbit/s (the counterparts above) | 20 to 216 | none (best band 10 to 27 %) | | |
| Opus `external-opusenc-24-mono` (tones and clicks, 16 kHz input) | 34 | 3,375 to 7,406 Hz: 1,969 to 2,062 Hz | 50 to 100 % | |
| Opus `-hard-cbr` (64 kbit/s) / `-96` | 34 | 13,219 to 17,250 Hz, the range ending at 17,953 Hz (four offsets, 1,219 to 6,047) / 16,734 to 17,953 Hz (6,094, 11,953), the range ending at 19,594 Hz, so not at the top; lower stretches besides in both | 50 to 100 % | |
| Opus `-24-pink-equal` (pink noise) and `-speech` | 45 / 34 | none (best 2 and 26 %) | | |
| `csi_miami_stereo_128_spx.eac3` (downloaded) | 487 | 12,516 to 13,734 Hz: 10,125 Hz, the range ending at 14,672 Hz (found, at the threshold) | 50 to 52 % | spectral extension from bin 133 (12,469 Hz), copied from bin 25: 108 bins, 10,125 Hz |
| `ac3/derived-ffmpeg-eac3-mono-48k-spx-delta` | 11 | 7,125 to 8,109 Hz (3,375), not at the top | 50 % | |
| synthetic: copy 5 kHz up / white noise / sawtooth 220 Hz / glide | 85 | 7,795 to 13,092 Hz (4,996) / none / none (periodic) / none (periodic) | 87 to 100 % | |

- **Against the stated start:** the start reads 43 to 172 Hz under the stated one in seven of the eleven HE-AAC files (within a grid step and the QMF bands' overlap), 1,421 Hz over it in both neroAacEnc 1.5.4.0 files (their first 1.4 kHz of SBR band do not pass; why is **unverified**), and the two mono files at low rates split into stretches. Dolby's E-AC-3 file reads 47 Hz over its begin frequency (12,469 Hz, the analyzer's own report of `spx_begin_subbnd`), and its offset equals the begin bin minus the copy start bin exactly.
- **Every offset is an even number of QMF bands** of the output rate: 6,202 Hz is 18 bands of 344.5 Hz, 11,025 Hz 32, 5,512 Hz 16, 9,647 Hz 28, 6,891 Hz 20, 8,269 Hz 24; at 16 kHz output, 2,500 Hz is 20 bands of 125 Hz and 4,750 Hz 38. That is what `SbrLayout`'s even strides predict; the patch layout of each stream is not traced here.
- **Opus:** the offsets of the 24 kbit/s mono file are near 2 kHz throughout; the higher-rate files show several offsets and stretches, as per-band folding sources predict. Not traced in the stream (**unverified**). Pink noise shows none: on noise-like input the encoder's spreading decision may choose `spread` aggressive, which turns folding into noise filling (**inference** from `quant_band`'s condition, not traced).

### Beside the coded data

- **Coding figures, not this measurement:** the parsers read what each mechanism states, and could report it per unit, as [coding-graphs.md](coding-graphs.md#the-survey) collects such figures:
  - AAC: the SBR crossover (kx, from the header in force) and the patch layout (each patch's first band, width and offset, from the frequency tables as `SbrLayout` builds them, which the parser would then build itself);
  - E-AC-3: spectral extension's copy start, begin and end frequencies per block (`spx_start_subbnd`, `spx_begin_subbnd`, `spx_end_subbnd`; "Coded Bandwidth" already uses the begin);
  - Opus: the bands filled by folding and by noise per CELT frame (from the integers `CeltSyntax` stores).
- **The comparison** with them (decision S32) reads as step 8's with the stated bound (S21), built with the first of the figures (0.6): the measured start of "Replicated Bands" beside the lower median of the stream's "SBR Crossover" or "Spectral Extension Crossover" series and its count, the difference in Hz, in the text and as `spectrum.replicatedBands.stated` in the JSON; no finding.

### What is not covered

- **Formats not decoded yet:** mp3PRO's band replication (the time-boxed item after HE-AAC; FFmpeg decodes only the MP3 core, and `external-nero-rom-mp3pro-cbr64` reads none), USAC's SBR and the ER AAC tools (items 3 and 4 of 0.5). Their decoded audio is measured the same way once they decode.
- **Other tools that fill bands:** noise substitution (AAC, Musepack, WMA) and spectral extension's noise part fill bands with noise, which matches nothing; parametric stereo and intensity stereo derive channels, not bands (the coherence of [Step 8](#step-8-inter-channel-coherence) measures those).
- **Offsets that change faster than a frame** of 85 to 170 ms, and copies narrower than a band (1 kHz), match too little to pass; the article says so.
- **Each channel apart** (decision S27): a stream whose channels are replicated from different offsets shows only what the combined spectrum keeps.

### Cost, memory and determinism

- **Work (estimates; `MeasurementWorkTests` sets them):** per frame used, with R ≤ 506 rows in reach:
  - the logarithms and the envelope: 512 `DetMath.Ln` and the moving sums;
  - the products and prefix sums of every shift: about R² ≈ 256,000 multiplies and adds;
  - the tests of every grid band and shift: about R² / (2G) ≈ 26,000 pairs at 44.1 kHz (G = 5), ten operations each, and one or two counter increments;
  - about 520,000 operations a frame used: on every second frame (4,096 samples at 44.1 kHz) about 125 a sample of the stream, 35 to 60 ns at 0.3 to 0.5 ns an operation (**estimate**), so a `ReplicationWeight` of about 60 to 100 units per sample of the stream (not per channel), charged with the block as the pair's work is. The whole spectrum of a stereo stream costs about 27 ns a sample of the stream; this is about 1.3 to 2.2 times that, and 3 to 6 times the pair's work.
  - **Cheaper, if the build reads above 60 units** (decision S30): candidate shifts per frame from the frame's own autocorrelation of x over all rows (one transform of 1,024 points and its inverse), and the band tests at the eight highest only: about 75,000 operations a frame, but a frame whose content peaks elsewhere can miss the replication's shift (**unverified**: not prototyped).
- **Memory** per stream with a spectrum: the two counters per grid band and shift, 2 × (512 / G) × 506 × 4 bytes: about 0.4 MB at 44.1 and 48 kHz (W = 23 and 21, G = 5), up to 2.1 MB where a band is under 4 rows wide (G = 1: 192 kHz and above); the frame's x, envelope and prefix rows, about 20 KiB. CD stereo goes from about 5.5 to 5.9 MiB; the 32-channel stream at 32,768 points from about 27.8 to 29.9 MiB, and two of the largest still fit the bound of 64 MiB (59.8 MiB). `StreamMeasurer.EstimateBytes` adds it, and the 65,535-channel header test holds the estimate.
- **Determinism:**
  - `DetMath.Ln`, no platform logarithm; the moving sums, the prefix sums and the products in row order, products formed as written and never fused, `Vector128` element-wise at most (the products of one shift);
  - the frame test compares products (`4 S_ts² ≥ S_tt S_ss`), the signal test a sum against a constant; nothing is divided until the shares, which are integers formed as `(2000 k + n) / (2 n)` in tenths, halves up;
  - the inputs are the combined rows, already cleaned of non-finite values; there is no recursive state, so nothing to flush;
  - `MeasurementDeterminismTests` keeps every constant and adds hashes of x, the counters and the figure for its synthetic signals, equal across two block sizes.
- **Cancellation, the budget's stop and the exception boundary** are unchanged: the work runs in `ProcessFrame` and is charged with the block.

### Model, goldens, CSV, GUI, docs

- **The kind** (decision S31): `MeasurementKinds.ReplicatedBands` (`--measure replicated-bands`), in `MeasurementSets.All`, so a caller can leave out its cost; asked alone it runs the spectrum's transform without reporting the spectrum's figures.
- **The record:** `SpectrumFigures.ReplicatedBands` (`ReplicatedBandsFigures`, null where the kind is not measured): `FramesUsed`, `IsSearched`, `IsFound`, `Reason`, `FromFrequency`, `ToFrequency`, the stretches (from, to, offset, lowest and highest share), the top band's share and whether it is periodic, and per grid band its start row, offset, share and periodic flag (at most 512 entries).
- **JSON:** `spectrum.replicatedBands`, an object or `null`; frequencies and offsets as `{ "value", "unit": "Hz" }`, shares with `unit` and `valuesPerUnit`; `stated` (decision S32) `null` or `{ "figure", "median", "units", "difference" }`, `difference` `null` where no start is found.
- **Text:** as above. **CSV (decision S33):** `Replicated Bands from (Hz)` after `Inter-Channel Coherence from (Hz)`, empty where none is found.
- **GUI (decision S33):** the Figures line, and a "Replicated Bands" form of the Spectrum panel: each grid band's share from 0 to 100 % at its offset (the offset in the hover text), the start as a dashed line.
- **The model** (`measurement_model.py`) computes the figure in its own code, as the prototype did; the tests hold the analyzer to it: frequencies and offsets exact, shares within one tenth.
- **Goldens:** every measurement golden gains `spectrum.replicatedBands`; `golden_additions.py` lists it, and no existing figure may change. One regeneration.
- **Articles,** under 400 words, from the specifications, the fixtures and the model:
  - new `replicated-bands`: the fine structure, the match and its threshold, the offsets, the periodicity check and what it leaves out, the top of the content, what lowers the match, and the observations the committed fixtures back, with encoders and settings;
  - `sbr` and `eac3-spectral-extension` link it through `related`; CELT's folding has no article yet, and one (`celt-folding`, from RFC 6716 and libopus as read) comes with it, as every concept a format brings has one.
- **Docs:** [cli.md](../cli.md), [gui.md](../gui.md), [development.md](../development.md) (fixtures, model), the "What is reported" of [aac.md](../formats/aac.md), [ac3.md](../formats/ac3.md) and [opus.md](../formats/opus.md), an "As built: step 9" section here, and [plan.md](../plan.md) marks the item.

### Fixtures and tests

- **Committed, lossy, measured through the analyzer's decoders** (each gains a `.measure.json` golden where it has none): the eleven HE-AAC files of the table, `aac/fdkaac-he` and `aac/faac-2.2-he` (none found, no signal above 1 kHz), the AAC LC and MP3 counterparts, and the five Opus files. `ac3/derived-ffmpeg-eac3-mono-48k-spx-delta` and the hand-built `eac3-signal-spx` files have 11 and 8 frames, 6 and 4 used: too few.
- **Committed, lossless:** the step 1 and step 7 `measurement/lossy-*` files (none expected but where the prototype says otherwise).
- **To make, external** (`make_external_measurement_fixtures.py`, 4 s of the step 7 stereo source and of a harmonic source whose pitch changes every 0.5 s; each lossy stream committed under its format's folder, and its decode to FLAC under `measurement/`, decoded by FFmpeg as a black box, which is the use case of a lossless file made from a lossy one):
  - **HE-AAC:** FDK AAC through `fdk_tool.py` (HE-AAC at 48 kbit/s and HE-AAC v2 at 32 kbit/s) and FAAC 2.2 HE through `faac_tool.py`, with their stated starts;
  - **Opus:** opusenc at 16 and 32 kbit/s on both sources, for folding on content that is not pure noise.
- **E-AC-3 (decision S35):** no committed file comes from an encoder that writes spectral extension (the two FFmpeg encodes checked, `external-ffmpeg-eac3-stereo-96k` and `-mono-48k`, state "Blocks with Spectral Extension" 0 of 96), and the hand-built ones are 8 to 11 frames of decoder test patterns. `make_ac3_signal_fixtures.py` gains a 2 s file with noise-like mantissas and one spectral extension layout throughout (a found case by construction), and `csi_miami_stereo_128_spx.eac3` is measured in `check_eac3_samples.py`'s CI run (the weak case at the threshold), not committed.
- **To make, synthetic** (`make_measurement_fixtures.py`, exact by construction, 16-bit TPDF dither): white noise copied 5 kHz up (found from 8 kHz); two patches with two offsets (found, two stretches joined); a patch narrower than a band (its gap); the copy blended with noise at 50 % (lower shares); the copy with an offset that changes every frame (none); white noise (none); a constant sawtooth (periodic); a glide (periodic).
- **Unit tests** (scripted decoders, as `MeasurementLevelsTests`): each reason, the ties of the shift, the joining of gaps, the 10-frame minima, the even-hop frames whatever the cutting into blocks, a stream of fewer rows in reach (8 kHz), and the kind asked alone.
- **Work and memory:** `MeasurementWorkTests` at every FFT size; `MemoryTests` holds the estimate.

### Pull request

- **One change, right after HE-AAC's** ([plan.md](../plan.md#05-aac-and-wma), the lead's split of 2026-11-26): the figure, the kind, the model, the fixtures, one regeneration of the goldens, the articles and the docs, with the checks of [CLAUDE.md](../../CLAUDE.md) for the host and the measurement tests, and the AAC, AC-3 and Opus fixture tests for the new goldens. The coding figures of [Beside the coded data](#beside-the-coded-data) are not in it (decision S32).

### Decisions for the lead

The lead approved the recommendation of each decision on 2026-11-26: S27(a) to S35(a). The options are kept for the record.

- **S27. The basis.** (a) Recommended: the combined spectrum's rows, every channel together: no new transform, and in the prototype the rows matched better than bins. (b) The pair's bins (10.8 Hz): finer offsets for CELT's 25 Hz bins, but about 16 times the work, the pair only, and lower per-frame correlation in the prototype. (c) Each channel's rows: one counter set per channel (0.7 MB each) for the case where channels are replicated differently, which no fixture shows.
- **S28. The frame test and the share.** (a) Recommended: a correlation of at least 0.5 in a frame, in at least 50 % of the frames with signal, signal being -100 dB per band: the counterparts' best bands read 10 to 27 %, the HE-AAC stretches 50 to 100 %, but the lowest passing bands sit at 50 to 53 %, so the fixtures fix the thresholds, as the cutoff's were. (b) 40 %: Dolby's spectral extension file and more of the first and last bands pass, nearer the counterparts' 27 %. (c) The stream's correlation sums at the shift instead of the share of frames: one number per band, but frames with a peaky fine structure weigh more (in the prototype, the source's 15 kHz burst, 3 % of its length, made two of qaac's bands read periodic: **inference**).
- **S29. The periodicity check.** (a) Recommended: a band is periodic where a shift under 1 kHz matches in at least half as many frames as its own, and the reported shift is at least 1 kHz: rejects the sawtooth and the glide, and costs nothing beyond the counters. (b) No check: a sustained harmonic sound reads as replicated over its whole range. (c) A check at the half and the double of the shift: catches periods above 1 kHz too, but a copy whose source is itself periodic is rejected the same, and the double is often out of range.
- **S30. The method and its frames.** (a) Recommended: every shift tested on every second frame (non-overlapping), about 60 to 100 units a sample of the stream (**estimate**); if the build measures more than 60, the pull request comes back with (c). (b) Every frame: about twice that, for frames that overlap by half and so add little. (c) Candidate shifts per frame from an autocorrelation (about a sixth of the work, a new inverse transform in `FftPlan`, and the risk of a missed shift).
- **S31. Its own kind.** (a) Recommended: `replicated-bands`, in the default set, so its cost can be left out as true peak's can. (b) Part of `spectrum`, as the mid/side spectra and the coherence are: simpler, but its cost is above theirs.
- **S32. The coded data.** (a) Recommended: this pull request measures only; the coding figures (SBR crossover and patch layout, spectral extension's frequencies, CELT's folded bands) go into the survey of [coding-graphs.md](coding-graphs.md#the-survey) as queued rows of 0.5 item 2's follow-ups, and the comparison as S21's comes with the first of them. (b) Bring the SBR crossover series and the comparison into this pull request: the start's check on every HE-AAC fixture at once, but a parser change in a measurement change, which the lead's split keeps apart.
  - With 0.5 released, those queued rows were built in 0.6 (#659, #660).
- **S33. Output.** (a) Recommended: the Figures line, `Replicated Bands from (Hz)` after `Inter-Channel Coherence from (Hz)`, and the "Replicated Bands" form of the Spectrum panel. (b) The Figures line and the JSON only.
- **S34. The name.** (a) Recommended: "replicated bands" (`replicated-bands`), the plan's and S10's term, which names what is measured, not a coder. (b) "Spectral band replication": SBR's own name, wrong for spectral extension and folding. (c) "Bandwidth extension": the family's name in the literature, but it reads as a claim about how the file was made.
- **S35. E-AC-3 fixtures.** (a) Recommended: a hand-built 2 s spectral extension file (found by construction) and Dolby's downloaded file measured in CI (the weak case), since no free encoder writes spectral extension. (b) The hand-built file only. (c) Leave E-AC-3 to a later fixture from a real encoder: the article then states spectral extension from the specification alone.

### Amendments after the build (2026-11-27)

The lead decided S30 after the first build read above 60 units, with a time-boxed trial of (c) and of a lower share threshold. **The counts below were taken before the review and are superseded where [the amendments after the review](#amendments-after-the-review-2026-11-27) say so:** 17 of the 42 files found were files without replication (stationary or high-rate signals), and the trial counted hits only. Both outcomes, measured on 344 files (every file of `tests/fixtures/measurement`, the sample kits' HE-AAC files, the Opus files, the E-AC-3 files and the files of the first probe), through the analyzer's own decoders:

- **S30, amended: (a) stays, at about 100 units a sample.**
  - Measured by `MeasurementWorkTests` (stereo noise, units a sample of the stream): 222 at 8 kHz, 139 at 22.05 kHz, 97 at 44.1 kHz, 59 at 88.2 kHz, 94.5 at 176.4 kHz, 18 at 352.8 kHz. The weights are set from these (rounded up), per transform size.
  - What brought it from 258 to 97 units at 44.1 kHz: the products laid out by shift with four prefix chains running side by side, and a branchless test.
  - **(c) was tried and does not find the same things.** Candidate shifts per frame from the autocorrelation of the fine structure over all rows (the peaks only; the counts of frames with signal kept for every shift, so a share keeps its denominator):
    - 8 candidates: 10 files found of the 42 that (a) finds; 8 candidates and their neighbors at one row: 16; 16 candidates: 20.
    - It loses the qaac, Winamp and iTunes HE-AAC files whose patches are the clearest (qaac's 9,388 to 20,284 Hz becomes "not at top"), and finds stretches (a) does not at other starts (the Nero HE-AAC files at 11,111 and 14,341 Hz against 8,742 Hz).
    - A frame's autocorrelation over all rows is dominated by the content outside the patch, which holds a quarter or less of the rows, so the shift the patch needs is often not among the peaks taken (**inference**: the candidates were not traced per frame).
    - So the saving (about a sixth of the work) is not worth a different answer on the files that matter; (c) is not built.
- **S28, amended: the share stays at 50 %; 45 % was tried and not taken.**
  - At 45 %, 45 files are found against 42: `external-neroaacenc-1002-hev2-cbr32.m4a` and `-1070-hev2` (one band at 14,987 Hz, at 2,067 Hz offset where the same encoder's 1540 file reads 8,958 Hz, 45.9 %) and `external-nero-rom-aac-mono-cbr32.m4a` (47.1 %), and the start of `external-neroaacenc-1330-he-mono-cbr32.m4a` moves from 8,742 to 7,235 Hz.
  - Files without replication come too close to it: the strongest non-periodic band outside the passing ones reads 46.9 % (`synthetic-replicated-glide`), 46.7 % (`external-libopus-mono-silk-60ms-fec.opus`), 45.5 % (`synthetic-upsampled-44100-to-96000`, which at 45 % gets stretches and the reason "not at top"), 43.8 % (`external-opusenc-speech.opus`), 40.0 % (`lossy-lame-b64`, `-b96`, `-v2`), then 36.4 % and lower; the LC and MP3 files of the sample kit read 26.2 and 21.4 %.
  - **At 50 %** the weakest passing band is 50.0 % (`synthetic-replicated-blend-50`, built at half, and the Nero HE-AAC files), the strongest failing one 46.9 %: 3.1 points, a frame or two of 10 to 30.
  - Dolby's `csi_miami_stereo_128_spx.eac3` read 48.3 % at 10,125 Hz (48.5 % under the gated rule), so it stays "not found" at 50 %, a real case of spectral extension that the threshold does not reach.
- **Known limit, found by the 344 files:** stationary signals read as found; fixed by the frame gate of the amendments after the review.

### Unverified claims and estimates

- The prototype ran on synthetic sources only (the sample kit's "music" is synthetic too); how music behaves (vibrato, reverberation, dense harmonics) and so the margins of S28 and S29 are **unverified** until fixtures with music are measured.
- The memory is an estimate from the counters' sizes; the work is measured (see the amendments), and the candidate method of S30 (c) was tried and rejected.
- Why neroAacEnc 1.5.4.0's first 1.4 kHz of SBR band do not pass, how libopus decides folding on the Opus fixtures, and the patch layouts behind the measured offsets are not traced in the streams.
- The prototype decoded with FFmpeg; the analyzer's HE-AAC decoder agrees with it to 0.0 to 1.3 % RMS for SBR ([aac.md](../formats/aac.md#decoding) on the HE-AAC branch), which should not move a correlation test, but the build measures through the analyzer's own decoders.

### Sources for this step

- ISO/IEC 14496-3 4.6.18 (4.6.18.6, 4.6.18.6.3, 4.6.18.7) as the HE-AAC decoder cites them, and its `SbrLayout` (after libxaac, Apache 2.0); A/52:2018 Annex E 3.6.4 as [ac3.md](../formats/ac3.md) and `Eac3Substream.SpectralExtension` cite and implement it; RFC 6716 4.3.4 and 5.3.4.3 (read for this draft) and libopus 1.5.2 `celt/bands.c` (`quant_partition`, `quant_band`) through the analyzer's `CeltBands` and `CeltSyntax`.
- The tools of the prototype: FFmpeg 6.1.1 (Ubuntu's 6.1.1-3ubuntu5) as a decoder, numpy 2.5.3; the golden reports' "Start Frequency" nodes for the stated SBR starts; `tests/conformance/eac3-samples.json` for the Dolby file's address and SHA-256.

## As built: step 9

Built on `feat/replicated-bands`, 2026-11-27, with the lead's decisions on S30 and S28 ([Amendments after the build](#amendments-after-the-build-2026-11-27)). Where the build differs from the design above:

- **Where it lives** (`src/Encspect.Host/Measurement/ReplicatedBandsFinder.cs`): `ReplicatedBandsCounters` (the frame's fine structure, the prefix sums and the two counters per grid band and shift) and `ReplicatedBandsFinder.Find` (the figure from the counters, in integers). The records are in `Measurements.cs` (`ReplicatedBandsFigures`, `ReplicatedBand`, `ReplicatedStretch`, `ReplicatedOffset`, `ReplicatedBandsReason`), the kind `MeasurementKinds.ReplicatedBands` (the CLI's `replicated-bands`, in the default set) is wired in `StreamMeasurer`, and the Spectrum panel's "Replicated Bands" form is `GraphForm.ReplicatedBands`.
- **The counters** are laid out by shift, then band (`Cell(band, shift)`), so that the bands of one shift lie together; four shifts run their prefix sums side by side, which brought the cost from 258 to 97 units a sample at 44.1 kHz. `Frames` counts the frames with signal in both bands that are new for the target band (the gate of the amendments after the review), `Matches` those that match.
- **A sixth reason**, `TooShort`: the range of the stream ends under the first band (no grid band ends within it, bands of at least 21 rows), beside the design's four and `notAtTop`.
- **The periodicity check runs only where a band would pass** (at least 10 frames with signal and a share of 50 %): on noise, where nothing would pass, a shift under 1 kHz matches by chance as often as any, and every band would read periodic. A periodic band is then one that would pass but has an offset under 1 kHz at half its matches or more.
- **The offsets of a stretch** are the runs of consecutive passing bands whose shifts lie within one row of the run's first; a run of one band lends its rows to its neighbor (an offset seen once is the noise of a patch's edge more often than a patch of its own).
- **The weights** (`StreamMeasurer.ReplicationWeights`, per transform size from 1,024 to 32,768 points): 190, 145, 100, 65, 30 and 15 units a sample of the stream, from the measured 175, 129, 92, 51, 25 and 13 at the worst rate of each size (8, 24, 48, 96, 192 and 352.8 kHz) after the bands became at least 21 rows (N2 of the review; before it, 222, 139, 97, 59, 94.5 and 18); `MeasurementWorkTests` holds the measured time to the charge.
- **Output:** the Figures line `Replicated Bands: from 9,388 to 20,284 Hz, matching the rows 6,202 and 11,025 Hz lower, in 51.5 to 93.9 % of the frames with signal` (or `none found`, with the reason), the JSON `replicatedBands` with the bands as parallel arrays, and the CSV column `Replicated Bands from (Hz)` after `Inter-Channel Coherence from (Hz)`.
- **Memory:** `StreamMeasurer.EstimateBytes` adds the counters (0.38 MB at 44.1 kHz) and the frame's rows; the long-WAV bound of `MemoryTests` rose by 0.4 MB.
- **Determinism:** `MeasurementDeterminismTests` pins the hash of the fine structure of eight frames of pseudo-random rows (`ReplicatedFineHash`) and of the counters and the figure of a copied signal, equal for blocks of 4,096 and 7,777 samples (`ReplicatedCountersHash`); the assembly scan covers the new code.
- **The model:** `measurement_model.py` has `find_replicated` and the counters in Python, written from the design's text; `MeasurementFixtureTests` holds the analyzer's figure to it for every fixture with a manifest.

### Fixtures and measured figures

- **Synthetic** (`make_measurement_fixtures.py`, 3 s mono each, 32 frames used): `synthetic-replicated-copy-5000` (found from 7,666 Hz, offset 4,996 Hz, 84.4 to 100 %), `-two-patches` (7,881 Hz, offsets 5,986 and 9,991 Hz), `-narrow-patch` (10,250 Hz, offset 7,494 Hz), `-blend-50` (11,757 Hz, at 50.0 %), `-offset-changes`, `-white-noise` (best band 12.5 %), `-sawtooth-220` and `-glide` (periodic bands; none found).
- **E-AC-3:** the hand-built `ac3/eac3-signal-spx-long.eac3` (2 s, 63 frames) reads 6,609 to 15,094 Hz at offsets of 3,375 and 5,625 Hz, 50.0 to 87 %. Dolby's `csi_miami_stereo_128_spx.eac3`, which CI fetches, reads none found: its best band is 48.5 %; `check_eac3_samples.py` holds that (not found, strongest band 45.0 to 49.9 %).
- **Opus** (`ogg/external-opusenc-16-*` and `-32-*`, 4 s, 46 frames used, and their decodes `measurement/lossy-opusenc-*`): the harmonic source reads stretches that do not reach the top of the range (16 kbit/s: 9,656 to 10,875 and 17,859 to 18,844 Hz; 32 kbit/s: 12,938 to 13,922 Hz), where the first rule found 19,500 to 20,484 Hz at 16 kbit/s (the gate drops the frames of a pitch held 0.5 s); the pink noise reads none. The FLAC decodes (`lossy-opusenc-*`, by opusdec, whose floor is at about -106 dB: **inference**, its default dither) read differently from the streams (16 kbit/s: stretches 9,656 to 10,875 and 17,391 to 18,844 Hz; 32 kbit/s: 12,938 to 13,922 Hz, the top band periodic), so the two are not interchangeable. The 1.5 s files of the other Opus fixtures hold too few frames with signal.
- **HE-AAC** (the sample kit): Winamp's aacPlus and Fraunhofer (43 Hz under their stated start), iTunes 12.13 (86 Hz) and Nero ROM (43 Hz) read starts within 130 Hz of their SBR header; qaac 3.07 reads 259 Hz under (`external-qaac-he-cbr64`: 9,388 Hz against 9,647 Hz, to 20,284 Hz at offsets 6,202 and 11,025 Hz, 51.6 to 93.8 %) and 234 Hz under in `external-qaac-51-he-cbr160`; the neroAacEnc 1.5.4.0 HE mono file starts 1,507 Hz above its stated start (8,742 against 7,235 Hz), and its HE-AAC v2 file is an exception: a single band from 14,556 Hz, 7.3 kHz above its start (51.5 to 53.1 %). `aac/fdkaac-he` and `aac/faac-2.2-he` hold no signal above 1 kHz: none found.
- **Counterparts without replication** read none: the AAC LC and MP3 files (best band 26.2 and 21.4 %), `lossy-lame-*` (best 40.0 %), `lossy-oggenc-*`, the Opus files at 48 kbit/s and white noise at 96 and 192 kHz.
- **Not done:** FDK AAC and FAAC HE encodes of the 4 s sources (no encoder here that writes them; `fdk_tool.py` and `faac_tool.py` build them elsewhere), and a trace in the streams of why the Nero files' first 1.4 kHz of SBR band do not pass and of how libopus decides folding (the **unverified** of the design stand).

## Step 9, continued: CELT folding

Status: decided 2026-12-27: not built. The gate of S47 failed: the detector takes HE-AAC's band replication for folding. This step designs the plan's item "CELT folding detection" ([plan.md](../plan.md#06-stated-loudness-and-the-mp3-extensions)): whether decoded audio alone shows where CELT filled bands by folding.

**The answer:** not from band energies, as the plan assumed. The lines of CELT's own transform do show folding (first trial: 24 of 30 music encodes, none of 682 files without Opus), but on 30 new recordings the frozen detector also found 26 of 56 HE-AAC files ([the gate](#the-gate-30-new-recordings)). In an Opus stream, the coded figures of decision S32 say which bands are folded, exactly.

### What folding leaves in the audio

- **Not the energy.** CELT codes the energy of every band, folded or not (RFC 6716 4.3.2), and scales the filled shape to it. The copy is normalized, so a folded band's energy over time says nothing about its source's.
- **The lines, almost exactly.** `quant_partition` (libopus 1.5.2 `celt/bands.c`, BSD) copies the source's normalized lines, adds or subtracts 1/256 and normalizes again. No rotation follows: `spread` only chooses between folding and noise (aggressive, long block, no time-frequency change: noise).
- **Why step 9's figure misses it:** the copy is strong, but on CELT's frames and lines only. Step 9's spectrum spans several CELT frames, whose sources and signs differ (**inference**). [The amendments](#amendments-after-the-review-2026-11-27) had blamed spreading; corrected.
- **The distances are few.** The source is the band's own width of lines just under the start of an earlier band (`lowband_offset`), so at 20 ms the 13 bands of 16 lines or more have 120 possible pairs of band and source in all.
- **What weakens it:**
  - the pitch post-filter (median correlation 0.93 with it, 0.99 without, music, joint stereo);
  - a coded side signal in stereo bands below the intensity band;
  - noise over the band: 16-bit dither hides folds of quiet bands.
- **What the others leave:** noise filling and coded bands have no such copy. SBR's copy lasts over time, so it shows on any frame grid, and at 48 kHz one of its distances is also one of CELT's (see the gate).

### The statistics compared

Truth per frame and band came from libopus 1.5.2 with a dump added, on its float output. Both columns are long 20 ms frames and bands of 32 lines or more. Folded bands are compared with coded ones at the source the allocation names for both. AUC is the chance that a folded band reads higher than a coded one; 0.5 separates nothing.

| Statistic | Opus fixtures: 835 folded, 2,157 coded | Music: 12,569 folded, 16,576 coded |
|---|---|---|
| A. band energies over 9 frames, band against source | 0.27 | 0.39 |
| B. envelope inside the frame, the frame known | 0.80 | 0.98 |
| B, half a frame off | 0.74 | 0.94 |
| C. lines, the frame known | 0.98 | 1.00 |
| C, half a frame off (complex lines) | 0.92 | 0.97 |

- **A fails:** under 0.5, so folded bands follow their source less than coded ones do.
- **B is weaker than C,** though it needs the frame less exactly: at 1 % false it finds 6 % of the fixtures' folded bands, against C's 93 %.
- **C is the statistic.** A correlation of 0.7 or more holds for 87 to 99.5 % of the music's folded bands (joint and mono, both with the post-filter) and for 0.5 to 1.8 % of the coded ones.

### The detector tried

1. **Input:** 48 kHz only, up to two channels, 8 s. The de-emphasis is undone (x[n] = y[n] - 0.85 y[n-1]).
2. **Lines:** the frame's MDCT with CELT's window (120 samples of overlap), and its sine part for the search. Each channel's bands are scaled to equal energy and the channels added, which gives the mid that CELT folds.
3. **Match:** a band of 16 lines or more matches where it correlates at 0.7 or more with one of its possible sources, both spread over at least 6 lines' worth of energy ((Σx²)² > 6 Σx⁴, which drops single tones), and the band is 10 dB over the 16-bit dither.
4. **The frame grid:** 60 frames at 16 positions 60 samples apart. The complex correlation's phase, π d δ / N for a distance of d lines, gives the offset δ between them; the real lines then choose among the grids 120 samples apart, which the phase cannot tell apart.
5. **Found** where the matches H on that grid, over all frames, exceed the median C of seven other grids by 50 and are at least three times it. The other grids are the measure of chance in the same file: tones match on every grid.

### Results

16-bit decodes (opusdec; the test vectors by the libopus of the truth, with TPDF dither), the first 1,234 samples cut so that the grid was unknown. The committed music is one recording, `mpeg-audio/music/external-lame-magic-flute-v4.mp3` (48 kHz), in 9 s passages.

| Files | Found, 20 ms grid only | Found, also 10 and 5 ms |
|---|---|---|
| Music in Opus, 16 to 128 kbit/s, 2 passages | 14 of 18 | 15 of 18 |
| **Hold-out:** 3 other passages, 20 to 80 kbit/s | 10 of 12 | 11 of 12 |
| Opus test vectors with CELT (RFC 8251) | 4 of 9 | 5 of 9 |
| Committed Opus fixtures with CELT, from encoders | 2 of 26 | 2 of 26 |
| Committed FLAC decodes of Opus (`measurement/lossy-opus*`, `lossy-stereo-*opus*`) | 0 of 9 | 0 of 9 |
| Without Opus: `measurement` | 0 of 186 | 0 of 186 |
| Without Opus: lossy formats, containers | 0 of 318 | 2 of 318 |
| **Hold-out:** other files of these formats | 0 of 138 | 1 of 138 |
| **Hold-out:** 8 music passages, WAV and four lossy coders | 0 of 40 | 0 of 40 |

- **The hold-out sets** were run after the rule was fixed. Leaving out 10 and 5 ms was decided after them.
- **Files without Opus were read as if at 48 kHz;** 160 of the 682 are. None of 160 bounds the false rate at 48 kHz only to about 2 % (95 %), and many share a source. The largest H - C at 48 kHz was 36 (Musepack), and 9 in the music passages.
- **Per band, the grid known,** in the two music sets: 18,695 of 29,481 folded bands match at their true source (63 %), and 35 of 106,372 others match anywhere (0.03 %).
- **By bitrate** (20 ms rule): all 17 up to 56 kbit/s, 4 of 6 at 64 (three frame sizes) and 3 of 7 from 80 up. The six misses have few folds (3, 4 and 41), folds mostly under the dither (two), or a C just too high (269 against 94).
- **Why the fixtures fail:** many are 1.5 s of tones. Of those traced, five have folds whose median lies 5 to 9 dB under the dither, `external-opusenc-16-harmonic` codes 184 of 201 frames as short blocks, and tones raise its C (422 against 161). Pink noise is filled with noise, not folded (85 % of the lines at 24 kbit/s).
- **It survives** (24 and 48 kbit/s, one passage) a gain of -3.7 dB, a 6 dB equalizer, LAME at 192 kbit/s, and 48 to 44.1 to 48 kHz. **It does not** survive staying at 44.1 kHz.
- **The three false finds of the 10 and 5 ms grids** are WMA Voice at 16 kHz (one encode in two containers) and a Nero HE-AAC file at 44.1 kHz, which the 48 kHz condition leaves out too.

### Beside the coded figures

| | S32's coded figures | The detector |
|---|---|---|
| Opus stream | every band of every frame, exact, noise and folding apart | some of them, nothing new |
| WAV, FLAC or other file made from Opus | nothing | that folds are there, and in which bands |
| Cost | integers `CeltSyntax` already stores | a transform, a search and a fixed second or so per stream |

- S32's CELT figures stay in 0.6 whatever is decided here, and come first: they give the detector's tests their truth.
- For Opus streams the detector should not run (decision S46).

### The gate: 30 new recordings

Detector and thresholds were committed before any recording was fetched, and nothing was changed after.

- **Material:** 33 freely licensed recordings from archive.org, media.xiph.org and the EARS speech set, one excerpt each (20 s; the two speech files 12 and 15 s), 20 native at 48 kHz and 10 resampled (from 96 kHz, one from 44.1). Three were left out before the run for a cutoff at 19 or 20 kHz that suggests a lossy history.
- **Files:** Opus at six bitrates, decoded to 16 and 24 bits; without Opus the original at both depths and eleven lossy or resampled versions (ten for mono) of each.

Found, of the 16-bit decodes:

| Kind (recordings) | 24 | 32 | 48 | 64 | 96 | 128 kbit/s |
|---|---|---|---|---|---|---|
| Orchestra, choir, solo voice, solo violin (4) | 4 | 4 | 4 | 4 | 4 | 3 |
| Piano, with strings in one (3) | 3 | 2 | 2 | 1 | 1 | 2 |
| Drums, rock, pop, folk (6) | 6 | 6 | 6 | 4 | 4 | 4 |
| Electronic (5) | 5 | 4 | 4 | 3 | 3 | 2 |
| Film sound (4) | 4 | 4 | 4 | 4 | 3 | 3 |
| Very tonal (2) | 2 | 2 | 1 | 1 | 0 | 1 |
| Noise-like (2) | 0 | 0 | 1 | 1 | 0 | 0 |
| Quiet (2) | 0 | 0 | 0 | 0 | 0 | 0 |
| Speech, one whispered (2) | 0 | 0 | 0 | 0 | 0 | 0 |
| **All (30)** | **24** | **22** | **22** | **18** | **15** | **15** |

- **In all** 116 of 180, and 117 of 180 at 24 bits. The rule keeps its floor of 10 dB over the 16-bit dither for both.
- **The misses are mostly files without much to find:** with 200 or more folded bands in the 8 s read, 91 of 103 are found; with 1 to 199, 25 of 54; with none, 0 of 23. Speech and noise are mostly coded without folding at these settings.

False finds at 48 kHz (the bound is the exact one-sided 95 % limit, counting files as independent):

| Without Opus | Found | Bound |
|---|---|---|
| Original at 24 and at 16 bits | 0 of 60 | 4.9 % |
| AAC LC (two encoders), Extended HE-AAC (two settings), Vorbis, MP3, AC-3, E-AC-3 | 0 of 240 | 1.2 % |
| Resampled to 44.1 kHz and back | 0 of 30 | 9.5 % |
| **All of these** | **0 of 330** | **0.9 %** (9.5 % by recordings, 0 of 30) |
| HE-AAC (FDK), 56 kbit/s stereo | 0 of 26 | 10.9 % |
| HE-AAC (FDK), 32 kbit/s mono | **3 of 4** | |
| HE-AAC v2 (FDK), 32 kbit/s stereo | **23 of 26** | |
| **All files** | **26 of 386** | 9.2 % |

- **What a false find looks like:** in all 26 most of the matches are one pair, the band from 12 kHz (16) with the lines 240 lower, 6,000 Hz. That is SBR's copy over 16 of its 375 Hz bands. HE-AAC stereo at 40 kbit/s, run after the gate, reads the same in 23 of 26.
- **Why the rule lets it pass:** the seven other grids should have shown a copy that lasts over time. For a distance of 240 lines the correlation turns with the grid every 8 samples, and all seven grids happen to lie where it is 0.71 of its value or negative, just under the threshold of 0.7.
- **Why the first trial missed it:** it held three HE-AAC files at 48 kHz, none with this distance.

Opus decodes coded or resampled again (16-bit, 30 recordings):

| After Opus at | 32 | 64 | 96 kbit/s |
|---|---|---|---|
| nothing | 22 | 18 | 15 |
| MP3 (LAME, 192 kbit/s) | 22 | 11 | 5 |
| AAC LC (FDK, 128 kbit/s) | 22 | 3 | 0 |
| resampled to 44.1 kHz and back | 23 | 18 | 15 |
| resampled to 44.1 kHz | not searched | not searched | not searched |

**What a repair would take:**

- **Not a threshold:** the false finds read as many matches as true ones (H up to 382 in 399 frames).
- **Not better control grids alone:** where Opus folds one band from the same source in every frame, as at 96 kbit/s, that copy lasts over time too. Looked at by the size of the complex correlation half a frame off, `film-sintel` reads 306 matches against 317 on the grid from Opus, and 362 against 354 from HE-AAC v2.
- **Possible:** leaving out the distances that are multiples of 120 lines (3,000 Hz, whole SBR bands and whole CELT steps of 8 lines). **Unverified,** as is what it loses. HE-AAC made at 44.1 kHz and resampled to 48 has other distances, near 400 lines for one, and needs a test of its own.
- **The cost:** these 30 recordings are used up. A second gate needs a new frozen rule, at least 20 other recordings, and HE-AAC and HE-AAC v2 at 24 to 64 kbit/s from more than one encoder, also resampled from 44.1 kHz. This gate took a little over two hours from the first download, most of it the single-threaded run.

### If built

Kept for a second attempt; the thresholds and the match need the repair above first.


- **Where:** `CeltFoldingFinder` in `src/Encspect.Host/Measurement`, a kind of its own (`--measure folded-bands`), run at the end of the stream; streams at 48 kHz that are not Opus.
- **Samples kept:** eight stretches of 1 s at stream positions chosen by doubling the spacing as the stream grows, 3 MB for two channels in single precision. The trial read the first 8 s instead, and the gate read both: 116 of 180 found from the first 8 s and 122 from the stretches, with 26 and 25 false finds.
- **Cost, fixed per stream** (**estimate**, operations counted from the trial's sizes): 1,440 transforms for the search and 3,200 for the eight grids, per channel, and about 0.2 billion operations for the products; for stereo about 1.2 billion, 0.4 to 0.6 s. No work grows with the length but the copying. The Python trial took 2.5 s of processor time a file for all three frame sizes.
- **Transform:** 1,920 points, which needs a factor of 15 that the measurement's radix-2 FFT may lack; own code under the determinism rules, twiddles from `DetMath`.
- **Thresholds:** 0.7, 6 lines, 10 dB, 50 matches and three times C, as frozen for the gate. Outside HE-AAC the largest H - C without Opus was 29 in the gate and 36 in the first trial.
- **Report wording,** a figure with its basis and no origin:
  - (the counts are `flute150-48`'s, the range is made up) `Folded Bands: found, 7,800 to 20,000 Hz, 602 matches in 399 frames (98 on other frame positions)`;
  - `Folded Bands: none found (12 matches in 399 frames, 9 on other frame positions)`; `not searched (44,100 Hz)`.
  - The article says that CELT's decoder leaves such copies, that none found is no sign that a file was never Opus, and what defeats the search.
- **Fixtures:** three music passages through opusenc at 24, 48 and 96 kbit/s decoded to FLAC, the same passages without Opus and through LAME, one at 44.1 kHz, a synthetic fold by construction, and a sawtooth.
- **Tests:** the model in Python written from this section, each reason, block sizes, `MeasurementDeterminismTests`, `MeasurementWorkTests`, `MemoryTests`; and the match per band against S32's figures on the Opus stream.

### Not built

The entry for [Not planned](../plan.md#not-planned):

> **CELT folding detected in decoded audio** ([spectral-analysis.md](spectral-analysis.md#step-9-continued-celt-folding)): visible on CELT's own transform (116 of 180 Opus encodes of 30 recordings found), but the detector takes HE-AAC's band replication for it (26 of 56 HE-AAC files; none of 330 others), and an Opus stream states its folded bands exactly. **Trigger:** a user asks what a 48 kHz lossless file was made from, or another measurement needs a codec's frame grid; then a repaired rule and a second gate first.

### Decisions (2026-12-27)

- **S45. Not built.** S47's condition, no file without Opus found, is not met. S32's CELT figures stay in 0.6 and lose nothing by it.
- **S46. 48 kHz only, not Opus itself,** if it is ever built.
- **S47. A gate before the code:** run, and failed on HE-AAC.
- **S48. 20 ms frames only:** no false find at any rate in the first trial, and 5 ms encodes were found all the same.

### Sources and limits of this step

- RFC 6716 4.3.2, 4.3.4 and 5.3.4.3; libopus 1.5.2 `celt/bands.c` (`quant_all_bands`, `quant_band`, `quant_partition`) and `celt/celt_decoder.c`; `CeltSyntax` for the same integers.
- Scripts and outputs: `notes/celt-folding/` of the private repository (`truth.py`, `envelopes.py`, `aligned.py`, `blind.py`, `rule.py`; for the gate `frozen.py`, `gate_run.py`, `gate-sources.json` with addresses, licenses and SHA-256, `gate-table.txt`, `gate-look-all.txt`, `gate-far.txt`). Tools: opus-tools and FFmpeg of Ubuntu, FDK AAC, libxaac, numpy.
- **Not tried:** short blocks (skipped), 2.5 ms frames, more than two channels, E-AC-3 with spectral extension at 48 kHz in the gate, HE-AAC from encoders other than FDK, and files joined from parts with different frame grids.

## Step 10: an edge at a lower rate's Nyquist frequency

Status: signed off by the lead, 2026-11-27, every decision as recommended (S36 to S44, numbered after step 9's S27 to S35). It designs item 14 of [plan.md, 0.5](../plan.md#05-aac-and-wma) (the lead, 2026-11-26, from HydrogenAudio's sample rate conversion comparison): a figure beside the spectral cutoff that says when the content ends in a steep edge at the Nyquist frequency of a lower common sample rate, and the level of the band above that edge against the band it mirrors. Host code at the end of the stream, in `CutoffFinder`, on the combined spectrum's rows and the cutoff's frame counters, which every searched stream already has; no parser, decoder or session change, and no finding (decision 6).

- **Where the numbers come from:** a throwaway prototype of this draft (numpy; the analyzer's rows, Hann window, hop and FFT size by rate, the cutoff's counters with the 1 % reference and the 30 dB signal range; not committed; the scripts and their output are in the private notes of 2026-11-27), run on:
  - three sources, 8 s each, quantized to 16 bits with TPDF dither at their own rate before resampling: pink noise with a 330 Hz tone (-20 dBFS RMS, the step 1 source), a linear sweep from 20 Hz to 99.9 % of the source's Nyquist frequency (-6 dBFS), and a synthetic "music" source (decaying harmonic notes with partials up to the Nyquist frequency and noise hits, tilted down 6 dB an octave above 4 kHz, -18 dBFS RMS);
  - resampled as black boxes by SoX 14.4.2 (Ubuntu 24.04; `rate` at `-q`, `-l`, `-m`, `-h`, `-v`, `-v -s`, `-v -b 99.7` and `-v -b 90 -a`), by r8brain-free-src (MIT; commit `5792291` of github.com/avaneev/r8brain-free-src, through a 20-line front end calling `CDSPResampler::oneshot`) with transition bands of 0.5, 2, 4 and 10 % and attenuations of 206.91, 206.91, 136 and 100 dB, and by FFmpeg 6.1.1's `aresample` with its default resampler and with `resampler=soxr`, in floating point, then quantized to the target's 16 or 24 bits with TPDF dither;
  - at 44.1 to 48 kHz (16 and 24 bits), 44.1 to 88.2, 96 and 192 kHz and 48 to 88.2 kHz (24 bits), and 22.05 to 44.1 and 48 kHz, 24 to 48, 32 to 48, 16 to 44.1, 11.025 to 48 and 8 to 44.1 kHz (16 bits): 228 resampled files;
  - the same sources generated at the target rates without resampling (18 files), brickwall lowpasses at 11,025, 16,000 and 22,050 Hz (FFT domain), a 4-pole rolloff at 20 kHz, lossy encodes decoded by FFmpeg (LAME 3.100 `-b 128`, `-b 320`, `-V 0`; FFmpeg's `aac` at 96 and 256 kbit/s, `wmav2` at 128 kbit/s and `mp2` at 192 kbit/s; oggenc 1.4.2 `-q 0` and `-q 6`; opusenc 0.2 at 128 kbit/s; each at 44.1 and 48 kHz), and every committed `measurement/` fixture (131 files, decoded by FFmpeg).
  - No real music was among the inputs (the repository has none; the "music" source is synthetic).
- **Examples of text** below show the format; their numbers are the prototype's.

### What is wrong today

- **The cutoff and the bandwidth give a frequency, not its relation to a rate.** Pink noise resampled by SoX `-v` from 44.1 to 48 kHz reads a spectral cutoff near 21.5 kHz (the prototype's reading of the cutoff's rule), and the reader has to know that 22,050 Hz is the Nyquist frequency of 44.1 kHz and that a resampler's transition ends there.
- **The cutoff reports the largest step only.** Where a stream has two edges (an encoder's lowpass, and above it the quantization floor of a 16-bit source that ends at a lower rate's Nyquist frequency, over the floor of the stream's 24 bits), the smaller is not reported.
- **The spectral bandwidth needs a flat floor** within 3 dB from the top of the search down to the edge. At 24 bits, what SoX's and r8brain's stopbands leave, and the Hann window's leakage of the content just under the edge, stand above the 24-bit floor near the edge and fall away from it (pink noise from 44.1 to 48 kHz through r8brain at 0.5 %: -136 dB in the first row above 22,050 Hz, -147 dB at 22.2 kHz, -166 dB at 22.6 kHz). The prototype's reading of the step 7 rule then puts the bandwidth above the Nyquist frequency (22,312 Hz for SoX `-v -s`, 22,406 Hz for r8brain at 0.5 %, 22,219 Hz for r8brain at 2 % to 96 kHz) or reads a slope (SoX `-l` and r8brain at 10 % to 96 and 192 kHz).
- **Nothing looks at the band above the edge,** where a resampler's images of the content under the edge land.

### What resampling leaves

- **Upsampling from a rate r** puts no content above r / 2 into the output: the converter's lowpass (the anti-imaging filter) passes the band under r / 2 and stops what lies above it. What it does not stop above r / 2 is an image: the content at r / 2 - x lands at r / 2 + x (the HydrogenAudio comparison's "Nyquist Filter" and "Imaging" tests: for 44.1 to 48 kHz, "anything between 22.05 and 24 kHz is an image").
- **Where the transition lies** is the converter's setting:
  - SoX 14.4.2's `rate` states its presets in `sox --help-effect rate`: band widths of 80 % (`-l`), 95 % (`-m`, `-h`, `-v`; `-h` is the default) and 99 % (`-s`), rejections of 100, 125 and 175 dB, `-a` to allow aliasing above the pass band, and `-q` with no band width (about 30 dB of rejection);
  - r8brain's `CDSPResampler` takes the transition band in percent of the input's spectral space between the filter's -3 dB point and the Nyquist frequency (2 by default, 0.5 to 2 called "extremely greedy" and 3 to 4 "relaxed" in its header) and the stopband attenuation in dB;
  - FFmpeg's default resampler is a Kaiser-windowed sinc (`filter_type` kaiser, `filter_size` 32, `kaiser_beta` 9 in its option list).
- **What the prototype measured,** pink noise from 44.1 to 48 kHz at 16 bits, the rows around 22,050 Hz:
  - SoX `-v`: flat to about 20.7 kHz, -62 dB at 20,953 Hz, the 16-bit floor (-125 dB) from 21.8 kHz; `-v -s`, `-v -b 99.7` and r8brain at 0.5 %: flat to within 0.2 kHz of 22,050 Hz, the floor by 22.2 kHz;
  - r8brain at 10 % with 100 dB: already 14 dB down at 20.7 kHz, the floor from 21.9 kHz; SoX `-l`: -94 dB at 20.7 kHz, the floor from 21.7 kHz;
  - FFmpeg's default: -61 dB at 20.7 kHz, -66 dB at 22,078 Hz, -71 dB at 22.9 kHz, still falling at the top: the stopband does not start at 22,050 Hz, and the band above it holds images;
  - SoX `-q`: flat at -66 dB across 22,050 Hz (images at the content's level), `-v -b 90 -a`: falling from 20.7 to 22.9 kHz across 22,050 Hz.

### The rates tested

- **The candidates** (decision S36): the Nyquist frequencies of 8,000, 11,025, 12,000, 16,000, 22,050, 24,000, 32,000, 44,100, 48,000, 88,200, 96,000, 176,400 and 192,000 Hz, the rates of PCM and of MPEG audio (12,000 and 24,000 are MPEG-2 and MPEG-2.5 rates). 11,025 Hz gives 5,512.5 Hz, so the arithmetic keeps the rate and compares twice a frequency with it.
- **Which are tested in a stream:** those under the stream's own rate whose Nyquist frequency N is at least 2 kHz (the cutoff's first candidate) and leaves at least half a band (W / 2 rows, W the cutoff's 1 kHz in rows) between N and the top of the search (row 506). A 44.1 kHz stream tests 4,000 to 16,000 Hz (seven candidates), a 48 kHz stream up to 22,050 Hz, a 96 kHz stream up to 44,100 Hz, a 192 kHz stream up to 88,200 Hz. A stream under 8,000 Hz is not searched, as the cutoff.

### The edge test

For each candidate N, on the combined spectrum's rows in thousandths of a dB, as `CutoffFinder` works:

1. **The window** (decision S37): every row boundary from N × (1 - 3 %) up to the first boundary above N (22,050 Hz at 48 kHz: the 15 boundaries from 21,422 to 22,078 Hz; at 192 kHz, 4). A boundary's step is the cutoff's: the mean of the W rows under it against the mean of the W rows over it, clipped at row 506.
2. **The step** is the largest in the window, the lowest boundary on a tie, and it must be at least 25 dB, the cutoff's threshold.
3. **A local maximum:** the step at the boundary under it and at the boundary over it, both computed even where they lie outside the window, must be smaller (under) and not larger (over). So the step's peak lies inside the window: content that ends lower, or a slope that goes on above N, peaks outside it and is not taken.
4. **No further fall above N:** the mean of the W rows from the first row above N falls by at most a quarter of the step to the mean of the next W rows (clipped at row 506). An edge whose fall goes on beyond N is not at N.
5. **The frames:** at least half of the frames with signal show their own step at the boundary, from the cutoff's counters at that row, as the cutoff counts them.

The candidate is found where all five hold. Every comparison is of integer sums or of fractions compared by cross products, as the cutoff's step is.

- **Why the window is under N:** a converter's stopband starts at N or above it, so its transition lies under N; the step's peak is the middle of the fall over 1 kHz bands, which in the prototype lay from 628 Hz under N to 28 Hz over it for every converter whose stopband starts at N (SoX `-m`, `-h`, `-v`, `-v -s`, `-v -b 99.7`; r8brain at 0.5 to 4 %; FFmpeg's soxr), at most 2.85 % under (SoX `-v` on the music source at 16 bits: 21,422 Hz).
- **Why 3 %** (decision S37): at 5 %, r8brain at 10 % and some SoX `-l` files are found too (169 against 146 of the resampled files), but so is oggenc 1.4.2 `-q 0`'s lowpass at 15,246 Hz in a 44.1 kHz file (committed `measurement/lossy-stereo-oggenc-q0`, 4.7 % under 16,000 Hz). Every lossy lowpass that lands in a window reads as an edge at that rate, and the wider window takes more of them.
- **Why a local maximum:** without it, the prototype's false readings were all of one kind: a gentle transition whose fall ends just above another candidate. FFmpeg's default resampler from 22,050 Hz to 44.1 and 48 kHz has a step of 28.7 to 31.4 dB at 12,016 to 12,047 Hz, in the window of 12,000 Hz (24 kHz), and from 11,025 Hz to 48 kHz 47.9 to 50.9 dB at 6,047 Hz (12 kHz); r8brain at 10 % from 24 to 48 kHz has 33 dB at 11,062 Hz, in the window of 11,025 Hz. Each step grows beyond the window's edge, and none is found with the rule. Two candidates close together (11,025 and 12,000 Hz, 5,512.5 and 6,000 Hz, 22,050 and 24,000 Hz) are separated by it too: content that ends at 11,025 Hz has its peak at the bottom of 12,000 Hz's window and is not taken there.
- **Why the fall above N:** a lowpass that slopes across N (the committed `synthetic-lines-slope-15000-17000`, from 15 to 17 kHz) has its step's peak at 15,848 Hz, inside 16,000 Hz's window, and falls 12.4 dB more over the next 1 kHz, 29 % of its 43.3 dB step. At 24 bits the window's leakage and the converters' stopbands fall 10.5 to 15.1 dB over that band after steps of 97.8 to 106.3 dB (10 to 15 %), so the bound is relative; a fixed 10 dB lost the 24-bit SoX `-v -b 99.7` and r8brain 0.5 % files and every 24-bit sweep through r8brain.
- **Why the frames:** as for the cutoff, an edge in the average that a minority of the frames make is not an edge of the stream. In the prototype every found edge showed in every frame with signal but three sweeps through SoX `-l` (9 of 10); the music source has 73 to 171 frames with signal at the step's row, of 171 to 186.
- **The edge's frequency** is the step's boundary, not the cutoff's walk over the frames: at 24 bits the walk climbs one to three rows above N on the window's leakage (r8brain at 0.5 %: 22,172 Hz), and the step's boundary stays in the window by construction.

### The level above the edge

- **The figure** (decision S39): the mean level of the W rows from the first row above N (clipped at row 506), minus the mean level of as many rows mirrored about N (the rows whose span lies under the mirror of that band's lower edge, from the highest down), in tenths of a dB. An image of the content at N - x lands at N + x, so the band above holds the images of the band it is compared with.
- **It is an upper bound on the images,** worded as one: the band above holds the images, the quantization floor and the window's leakage alike, and the figure says how far under its mirror the sum of them is. In the prototype it read -19.5 to -108 dB for found edges: SoX `-v` -30.9 dB at 16 bits and -72.7 dB at 24 bits on pink noise, r8brain at 2 % -93.0 dB from 44.1 to 96 kHz at 24 bits on the music source; each of these is the floor or the leakage, not an image.
- **Why no more:** the prototype tried telling images from the floor by the correlation over time of the two bands' per-frame levels (an image follows its source, a floor does not). On the music source through r8brain at 10 % with 100 dB at 24 bits it read 0.58 to 0.73 (images over the floor, by inference: the band above stood 50 to 60 dB under its mirror, well over the 24-bit floor), but the window's leakage correlates the same way (the 24-bit sweeps through r8brain at 2 %, 0.83 to 0.87), and stationary noise hardly at all (pink noise through FFmpeg's default from 8 and 11.025 kHz, whose band above N stands 29 to 41 dB under its mirror: 0.18 to 0.31). A converter whose images stand above the floor near N mostly has no edge to find (FFmpeg's default, SoX `-q` and `-a`).

### Cases that look alike

The figure states where a step lies and which rate's Nyquist frequency is there; whatever made the step reads the same. Measured:

- **A lowpass at that frequency in mastering or synthesis:** brickwalls at 11,025, 16,000 and 22,050 Hz are found at their frequencies (steps of 48.3 to 66.7 dB, 21 to 43 Hz above N, within the first boundary above it). Ten committed synthetic fixtures whose lines end at 16 kHz (`synthetic-lines-16000-*`, the two gap fixtures, `synthetic-stereo-mid-16000-side-11000`) read 16,000 Hz (32 kHz), and `synthetic-lines-11000-44100` reads 11,025 Hz. `synthetic-harmonic-440-8000` (harmonics of 440 Hz up to 8 kHz) has 24.6 dB at 8,000 Hz, just under the threshold: a sparse spectrum that ends at a candidate is a look-alike too.
- **An encoder's lowpass:**
  - LAME 3.100 `-m j -b 64` (committed `lossy-stereo-lame-j-b64` and `lossy-stereo-equal-lame-j-b64`, decoded at 24,000 Hz; LAME prints a transition band of 10,935 to 11,226 Hz): steps of 65.2 and 66.0 dB at 11,016 and 10,992 Hz, found at 11,025 Hz (22,050 Hz);
  - FFmpeg's `wmav2` at 128 kbit/s and 48 kHz: 48.6 and 60.7 dB at 21,891 Hz (the music source and pink noise), found at 22,050 Hz (44.1 kHz);
  - oggenc 1.4.2 `-q 0` at 48 kHz: 64.2 and 43.6 dB at 15,844 Hz, found at 16,000 Hz (32 kHz); at 44.1 kHz its step's peak lies under the 3 % window (15,246 Hz in the committed stereo files);
  - not found: LAME `-b 128`, `-b 320` and `-V 0`, FFmpeg's `aac` at 96 and 256 kbit/s, `mp2` at 192 kbit/s, oggenc `-q 6` and opusenc at 128 kbit/s, at 44.1 and 48 kHz.
- **A band-limited source:** the 4-pole rolloff at 20 kHz and the committed `synthetic-rolloff-*` files are not found (largest steps in a window 6.9 dB and less). A source whose content ends at 15 kHz lies 6.25 % under 16,000 Hz, outside the window (**arithmetic**, no fixture).
- **A gentle converter's skirt near another rate's Nyquist frequency:** rejected by the local maximum (above); FFmpeg's default from 8 kHz to 44.1 kHz also (its 40.6 dB step at 4,005 Hz grows above the window, and the band above falls 32.1 dB more): its images reach past 4 kHz, so its content does not end in an edge at N.
- **The quantization floor of a lower rate's samples:** a 16-bit source converted to a 24-bit file keeps its 16-bit noise up to N and the 24-bit floor above it, so a step between two floors would read as an edge even where the music ends lower (**unverified**: the one prototype case, LAME `-b 128` decoded in floating point by FFmpeg and converted to 96 kHz, had no 16-bit floor and read none).

The article says all of this, and that the figure names a coincidence of frequency, not where the audio came from.

### What it does not find

- **Gentle converters:** FFmpeg 6.1.1's default resampler at every ratio tried (44.1 to 48, 88.2, 96 and 192 kHz, 48 to 88.2 kHz, and the lower rates), SoX `-q`, and SoX `-v -b 90 -a` (23.5 dB at 22,050 Hz). They leave a slope, which the [spectral slope](#step-7b-spectral-slope) describes where it reaches the top.
- **Relaxed settings** at 3 %: r8brain at 10 % with 100 dB (11 of 28 files found) and SoX `-l` (13 of 35).
- **Content with nothing near N:** an encoder's lowpass under the window and a float decode resampled (LAME `-b 128` converted by SoX `-v` to 96 kHz: none).
- **Downsampling,** whose edge is at the stream's own Nyquist frequency, above the search.
- **Noise-shaped dither of the output,** which lifts the floor above N toward the content's level (**unverified**: not prototyped).

### The prototype's table

At 3 % (decision S37), the step, its frequency, its distance from N, the level above against its mirror, and the frames showing of those with signal; the last column the reading at 5 %.

| Input | Step | At | From N | Above, against its mirror | Frames | Found (3 %) | At 5 % |
| --- | --- | --- | --- | --- | --- | --- | --- |
| pink, 44.1 to 48 kHz, 16 bits, SoX `-v` | 52.2 dB | 21,516 Hz | -534 Hz | -30.9 dB | 186 of 186 | 22,050 Hz | same |
| the same, SoX `-h` | 50.7 dB | 21,609 Hz | -441 Hz | -35.5 dB | 186 of 186 | 22,050 Hz | same |
| the same, SoX `-v -s` | 62.2 dB | 21,938 Hz | -112 Hz | -62.3 dB | 186 of 186 | 22,050 Hz | same |
| the same, SoX `-l` | 22.1 dB | (best in the window) | | | | none | 25.8 dB at 21,047 Hz |
| the same, SoX `-q` | 1.2 dB | | | | | none | none |
| the same, SoX `-v -b 90 -a` | 23.5 dB | | | | | none | none |
| the same, r8brain 0.5 % | 63.3 dB | 22,031 Hz | -19 Hz | -64.8 dB | 186 of 186 | 22,050 Hz | same |
| the same, r8brain 2 % | 60.1 dB | 21,844 Hz | -206 Hz | -53.4 dB | 186 of 186 | 22,050 Hz | same |
| the same, r8brain 4 %, 136 dB | 53.5 dB | 21,656 Hz | -394 Hz | -41.4 dB | 186 of 186 | 22,050 Hz | same |
| the same, r8brain 10 %, 100 dB | 37.0 dB | 21,422 Hz | | | | none (not a local maximum) | 21,375 Hz |
| the same, FFmpeg default | 5.2 dB | | | | | none | none |
| the same, FFmpeg soxr | 50.8 dB | 21,609 Hz | -441 Hz | -35.6 dB | 186 of 186 | 22,050 Hz | same |
| pink, 44.1 to 48 kHz, 24 bits, SoX `-v` | 87.5 dB | 21,703 Hz | -347 Hz | -72.7 dB | 186 of 186 | 22,050 Hz | same |
| the same, r8brain 0.5 % | 98.7 dB | 22,031 Hz | -19 Hz | -102.2 dB | 186 of 186 | 22,050 Hz | same |
| music, 44.1 to 48 kHz, 16 bits, SoX `-v` | 40.6 dB | 21,422 Hz | -628 Hz | -19.5 dB | 80 of 80 | 22,050 Hz | same |
| music, 44.1 to 96 kHz, 24 bits, SoX `-v` | 79.0 dB | 21,656 Hz | -394 Hz | -67.7 dB | 81 of 81 | 22,050 Hz | same |
| the same, r8brain 2 % | 91.2 dB | 21,938 Hz | -112 Hz | -93.0 dB | 81 of 81 | 22,050 Hz | same |
| the same, FFmpeg default | 14.8 dB | | | | | none | none |
| music, 44.1 to 192 kHz, 24 bits, r8brain 2 % | 93.4 dB | 21,938 Hz | -112 Hz | -96.6 dB | 80 of 80 | 22,050 Hz | same |
| music, 48 to 88.2 kHz, 24 bits, SoX `-v` | 76.0 dB | 23,600 Hz | -400 Hz | -56.9 dB | 80 of 80 | 24,000 Hz | same |
| the same, r8brain 2 % | 89.0 dB | 23,859 Hz | -141 Hz | -85.0 dB | 86 of 86 | 24,000 Hz | same |
| sweep, 44.1 to 96 kHz, 24 bits, r8brain 2 % | 102.8 dB | 21,938 Hz | -112 Hz | -108.1 dB | 8 of 8 | 22,050 Hz | same |
| pink, 22.05 to 44.1 kHz, SoX `-v` | 61.5 dB | 10,767 Hz | -258 Hz | -49.1 dB | 171 of 171 | 11,025 Hz | same |
| the same, FFmpeg default | 30.7 dB | 12,016 Hz | | | | none (not a local maximum) | none |
| pink, 32 to 48 kHz, SoX `-v` | 56.7 dB | 15,609 Hz | -391 Hz | -42.7 dB | 186 of 186 | 16,000 Hz | same |
| pink, 8 to 44.1 kHz, SoX `-v` | 70.9 dB | 3,919 Hz | -81 Hz | -69.9 dB | 171 of 171 | 4,000 Hz | same |
| pink, music and sweep at 44.1, 48, 88.2, 96 and 192 kHz, not resampled | 0.0 to 4.0 dB | | | | | none | none |
| brickwall 22,050 Hz, pink at 48 kHz | 63.5 dB | 22,078 Hz | +28 Hz | -63.6 dB | 186 of 186 | 22,050 Hz | same |
| FFmpeg `wmav2` 128 kbit/s, pink at 48 kHz | 60.7 dB | 21,891 Hz | -159 Hz | -59.5 dB | 186 of 186 | 22,050 Hz | same |

- **In all,** at 3 %: 146 of the 228 resampled files found at their source's rate and none at another; the 82 not found are FFmpeg's default (35), SoX `-l` (22), r8brain at 10 % (17), SoX `-q` (4) and SoX `-v -b 90 -a` (4). At 5 %: 169 found, none at another rate; the 59 not found are FFmpeg's default, SoX `-l` (16), `-q` and `-a`. No stream without resampling or a lowpass is found at either.

### Model, goldens, CSV, GUI, docs

- **The record** (decision S40): `SpectrumFigures.NyquistEdges`, a list of `NyquistEdge` (empty where none is found or the stream is not searched), highest first: `LowerRate` (Hz, whose half is the Nyquist frequency), `StepFrequency` (Hz, the step's boundary, as `SpectralCutoff.StepFrequency`), `StepTenthsOfDb`, `AboveTenthsOfDb` (the band above against its mirror), `FramesShowing`, `FramesWithSignal`; and `SpectrumFigures.IsNyquistEdgeSearched` (false under 8,000 Hz). Only the combined spectrum (decision S43): a converter treats every channel alike.
- **The name** (decision S41): "Nyquist edge", the text label `Nyquist Edge`, the article `nyquist-edge`; it names where the step lies, not how it got there.
- **Text** (decision S42), after `Spectral Bandwidth`, only where one is found, one line for each:
  - `Nyquist Edge: a step of 52.2 dB at 21,516 Hz, 534 Hz under 22,050 Hz (the Nyquist frequency of 44,100 Hz), in 186 of 186 frames with signal; the band above 22,050 Hz is 30.9 dB under its mirror below`;
  - for 11,025 Hz, `… under 5,512.5 Hz (the Nyquist frequency of 11,025 Hz) …`.
- **JSON:** `spectrum.nyquistEdges`, always written (`[]` where none), each edge with `lowerRate`, `nyquistFrequency`, `stepFrequency` and `step` as `{ "value", "unit" }` (hertz with one decimal place only for 5,512.5 Hz), `above` in dB, and the frames.
- **CSV:** `Nyquist Edge Rate (Hz)` after `Spectral Bandwidth (Hz)`, the highest edge's lower rate, empty where none is found; a numeric column.
- **GUI:** the Figures line, and in the Spectrum panel a dashed vertical line at each edge's Nyquist frequency labeled with the rate, the step in the hover text.
- **The model** (`measurement_model.py`) computes the figure in its own code from the design's text, on its own rows and counters; `MeasurementFixtureTests` holds the analyzer to it: rates and frequencies exact, levels within one tenth.
- **Goldens:** every measurement golden (and the other formats' measured goldens, as for the coherence) gains `spectrum.nyquistEdges`; `golden_additions.py` lists it, and no existing figure may change. One regeneration.
- **Articles,** under 400 words: new `nyquist-edge` (what a converter's lowpass leaves, the window and the four tests, the level above and why it is a bound, the cases that look alike with the committed fixtures' observations, scoped to Encspect's test files with tool versions and settings, and that the analyzer names no history from it); `spectral-cutoff`, `spectral-bandwidth`, `spectral-slope` and `lowpass` link it through `related`.
- **Docs:** [cli.md](../cli.md), [gui.md](../gui.md), [development.md](../development.md) (the fixtures, the tools and their pins), an "As built: step 10" section here, and [plan.md](../plan.md) marks the item.

### Cost, memory and determinism

- **Work:** at the end of the stream only, once per stream: at most 13 candidates, each with a window of about 2 to 16 boundaries (3 % of N in rows) and their two neighbors, each step three subtractions of prefix sums, and one read of the counters (72 levels) at the step's row. Under 2,000 operations a stream (**estimate**), nothing per frame or per sample: no weight changes, and `MeasurementWorkTests` is unchanged.
- **Memory:** none kept; a prefix array of 513 `long` on the stack, as `FindBandwidth` has. The counters it reads exist for the cutoff. `StreamMeasurer.EstimateBytes` does not change.
- **Determinism:** the rows in thousandths of a dB are the cutoff's integers; sums are `long`, steps are fractions compared by cross products as the cutoff's are, the quarter test is `4 × fall × stepDenominator ≤ stepNumerator × fallDenominator`, the window's lower bound is `200 × (k + 1) × BinsPerRow × SampleRate ≥ 97 × rate × FftSize` in integers, and the level above is rounded to tenths once, halves up, by the cutoff's `Tenths`. No floating point, no logarithm, no state. `MeasurementDeterminismTests` adds the figure of its synthetic signal to the hash and holds it across two block sizes.
- **Cancellation, the budget and the exception boundary** are unchanged: the figure is computed with the cutoff.

### Fixtures and tests

- **To make, external** (decision S44), in `make_external_measurement_fixtures.py`, 1 s each (the lossy fixtures' length, for the repository's size), committed as FLAC with manifests from the model:
  - **SoX** (Ubuntu 24.04's 14.4.2, run as a black box; `tool_versions.py` records it): `rate -h` (the default), `-v`, `-v -s`, `-l` and `-q`;
  - **r8brain** (MIT): a new `r8brain_tool.py` builds the pinned commit with a front end of its own (`r8brain_resample.cpp`: raw doubles in, `CDSPResampler::oneshot`, raw doubles out), at transition bands of 0.5, 2, 4 and 10 % (206.91, 206.91, 136 and 100 dB); `check_sources.py` checks the commit;
  - **sources:** the lossy fixtures' pink noise at 44.1 kHz, a 1 s linear sweep, and step 9's harmonic source whose pitch changes every 0.5 s;
  - **rates:** 44.1 to 48 kHz at 16 and 24 bits (every setting), 44.1 to 96 kHz and 48 to 88.2 kHz at 24 bits, 22.05 to 44.1 kHz, 32 to 48 kHz and 8 to 44.1 kHz at 16 bits (SoX `-v`, r8brain 2 %, and FFmpeg's default as the case not found);
  - **look-alikes:** FFmpeg's `wmav2` at 128 kbit/s and oggenc `-q 0` at 48 kHz, decoded by FFmpeg and oggdec;
  - about 40 files, about 4 MB (**estimate**: noise at 24 bits compresses little).
- **Committed already:** `resampled-ffmpeg-44100-to-48000`, `-to-96000` and `-48000-to-44100` (none), `resampled-ffmpeg-soxr-44100-to-48000` (found), the `synthetic-upsampled-44100-*` files of the fixture script's windowed sinc (found: 21,469 and 21,609 Hz, 2.6 and 2.0 % under N; `synthetic-upsampled-22050-to-44100`, whose filter's cutoff is 1 kHz or 9 % under N, is not), the LAME `-b 64` files at 24 kHz and the 16 kHz lines (look-alikes), the rolloffs (none).
- **To make, synthetic** (`make_measurement_fixtures.py`, exact by construction): the same pink noise generated at 48 and 96 kHz (the content not resampled: none), a brickwall at 22,050 Hz in a 48 kHz file (found, a look-alike by construction), two candidates' edges in one stream (16,000 Hz in a 44.1 kHz source taken to 96 kHz at 24 bits with the 16-bit floor kept: S40's list), and a lowpass sloping across 22,050 Hz at 48 kHz (the fall above N: none).
- **Unit tests** on rows and counters: the window's bounds at every FFT size and at 5,512.5 Hz, the local maximum at both ends of the window, the quarter test, the frames, adjacent candidates, the top of the search (22,050 Hz at 48 kHz), a rate under 8,000 Hz, and the order of several edges.

### Pull request

- **One change,** after step 9's: the figure, the model, the fixtures and their tools, one regeneration of the goldens, the article and the docs, with the checks of [CLAUDE.md](../../CLAUDE.md) for the host and the measurement tests.

### Decisions for the lead

The lead approved the recommendation of each decision on 2026-11-27: S36(a) to S44(a). The options are kept for the record.

- **S36. The rates tested.** (a) Recommended: 8,000, 11,025, 12,000, 16,000, 22,050, 24,000, 32,000, 44,100, 48,000, 88,200, 96,000, 176,400 and 192,000 Hz, the PCM and MPEG audio rates. (b) (a) and the rarer ones (37,800, 47,250, 50,000 and 64,000 Hz): more coincidences with encoders' lowpasses for streams that seldom come from them. (c) Only 32,000, 44,100, 48,000 and their multiples: no 11,025 Hz edge for a 22.05 kHz source and no MPEG-2 rates.
- **S37. The tolerance.** (a) Recommended: the step's peak within 3 % under N: every converter whose stopband starts at N was found (SoX `-m`, `-h`, `-v`, `-s`, r8brain to 4 %, soxr), with fewer lossy lowpasses in reach. (b) 5 %: r8brain at 10 % and more of SoX `-l` too, and oggenc `-q 0`'s lowpass at 44.1 kHz. (c) 2 %: SoX's default `-h` at 95 % band width is near its edge (2.0 to 2.9 % in the prototype) and would be lost in part.
- **S38. How steep counts.** (a) Recommended: the cutoff's 25 dB step at a local maximum in the window, a fall of at most a quarter of the step over the next 1 kHz, and half the frames with signal. (b) The step 7 spectral bandwidth at the edge (a flat floor above): misses SoX and r8brain at 24 bits, whose floor is not flat near N. (c) A step over narrower bands (500 Hz): sharper, but the 2 % to 4 % transitions then fall across two bands and read smaller (**unverified**, not prototyped).
- **S39. The level above the edge.** (a) Recommended: the band above N against its mirror under N, worded as a bound on the images. (b) (a) and a per-frame correlation to say when images stand above the floor: in the prototype the window's leakage correlates as images do and stationary noise not at all, so it would claim images it cannot tell apart. (c) Leave it out: the plan asks for it "where measurable".
- **S40. Several edges.** (a) Recommended: a list, every candidate found, highest first (the prototype never found two in one stream; a 16-bit floor over a lower edge could give two). (b) The highest only.
- **S41. The name.** (a) Recommended: "Nyquist edge" (`Nyquist Edge`, `nyquist-edge`): where the step lies. (b) "Lower-rate edge": names the rate but not what of it. (c) "Upsampling edge": reads as a claim about how the file was made.
- **S42. Output.** (a) Recommended: the Figures line only where an edge is found, the JSON always, `Nyquist Edge Rate (Hz)` after `Spectral Bandwidth (Hz)`, and the dashed line in the Spectrum panel. (b) As (a) without the GUI line. (c) The Figures line always, with "none found".
- **S43. Channels.** (a) Recommended: the combined spectrum only, as the holes and the replicated bands. (b) Each channel too: one more list per channel for a case (channels converted differently) that no fixture shows.
- **S44. Fixtures.** (a) Recommended: SoX and r8brain at the settings above on three sources at six rate pairs, 1 s each, with the look-alikes, about 4 MB. (b) Only 44.1 to 48 and 44.1 to 96 kHz on pink noise, about 1 MB: the low rates' candidates and the music source go untested. (c) Generate them in CI instead of committing: SoX's output depends on the distribution's version, which CI's Ubuntu 26.04 does not pin.

### Unverified claims and estimates

- The prototype ran on synthetic sources only; real recordings (their energy near 20 kHz, noise-shaped dither of CD masters, a 16-bit floor kept under a lower edge) can move the steps, the frames and the margins of S37 and S38.
- The prototype's step and frames are numpy floats on the analyzer's geometry, not the integer rows; a boundary on a tie can differ by one row.
- The cost is an operation count, not a measurement.
- The HydrogenAudio pages were read for their test descriptions; their plots were not read.

### Sources for this step

- HydrogenAudio, "Sample Rate Conversion Comparison", upsampling results for 44.1 to 48 kHz of foobar2000 x64 with SoX Extreme 64 at 99.95 % (`foo_dsp_sox_resampler` 1.0.16) and with r8brain Highest quality at 99.95 % (`foo_dsp_r8brain_resampler` 0.1.8), the lead's PDF copies (2026-11-26): the descriptions of the "Imaging", "Nyquist Filter", "Impulse Transition" and "Image Rejection" tests.
- SoX 14.4.2 `sox --help-effect rate` (Ubuntu 24.04); r8brain-free-src commit `5792291` (MIT): `CDSPResampler.h`'s documentation of `ReqTransBand` and `ReqAtten`, `LICENSE`; FFmpeg 6.1.1 `ffmpeg -h filter=aresample` (the option list only).
- The tools of the prototype: SoX 14.4.2, r8brain-free-src `5792291` with g++ 13, FFmpeg 6.1.1 (Ubuntu's 6.1.1-3ubuntu5), LAME 3.100, vorbis-tools 1.4.2, opus-tools 0.2, numpy 2.5.3.

## As built: step 10

- **Code:** `NyquistEdgeFinder` (`src/Encspect.Host/Measurement`) runs once per stream at the end, from the combined spectrum's rows and the cutoff's counters, in integers as the design says; `SpectrumFigures.NyquistEdges` and `IsNyquistEdgeSearched`, the record `NyquistEdge` (`LowerRate`, `StepFrequency`, `StepTenthsOfDb`, `AboveTenthsOfDb`, `FramesShowing`, `FramesWithSignal`). No parser, decoder or session change, no finding, nothing per sample: `MeasurementWorkTests` and `StreamMeasurer.EstimateBytes` are unchanged. `CutoffFinder.Tenths` became internal for it.
- **Output:** the text line `Nyquist Edge` after `Spectral Bandwidth` for each edge (`MeasurementText.NyquistEdgeText`), `spectrum.nyquistEdges` always in the JSON (`isNyquistEdgeSearched: false` beside it under 8,000 Hz), the CSV column `Nyquist Edge Rate (Hz)` after `Spectral Bandwidth (Hz)`, the article `nyquist-edge`, and in the Spectrum panel's combined and per-channel views a finely dashed line at each edge's Nyquist frequency, labeled "Nyquist of 44,100 Hz", with the edge's text in the hover.
- **Window bound:** a boundary is in the window where `200 f >= 97 rate` and `f` is at most one row over N, both as integers; where N lies exactly on a boundary (5,512.5 Hz at 22.05 kHz) the boundary over it is in.
- **Fixtures:** 39 `resampled-<converter>-<source>-<from>-to-<to>-<bits>` files (SoX `rate -h`, `-v`, `-v -s`, `-l`, `-q`; r8brain at 0.5, 2, 4 and 10 %; FFmpeg's default for the rates under 44.1 kHz), two look-alikes (`lossy-wmav2-b128-48000`, `lossy-oggenc-q0-48000`) and six synthetic `nyquist-*` files (the three sources at 48 kHz and pink noise at 96 kHz not resampled, lines to 22,050 Hz at 48 kHz, and the two-edge file). r8brain is built by `r8brain_tool.py` from its pinned commit (a git pin, as lossyWAV's, not a SHA-256: the sandbox could not download a GitHub archive to hash). The harmonic source of step 9 was not on this branch: the music source is the prototype's (a note every quarter second).
- **The slope across 22,050 Hz was not made:** the committed `synthetic-lines-slope-21000-23900-48000` crosses it but is rejected by the 25 dB threshold (6.9 dB); `synthetic-lines-slope-15000-17000` (16,000 Hz) stands in for the fall rule on a committed fixture, and `NyquistEdgeFinderTests` holds it at 48 kHz.
- **Differences from the prototype:** r8brain at 10 % is found at its window's lowest boundary in the two 1 s pink files (38.4 and 61.4 dB), where the prototype's 8 s files were not found; the fixtures do not claim it either way.
- **An independent model** (with 0.6): the Python model of the edge follows the C# line by line, so it catches slips of translation but not a wrong rule. `nyquist_edge_model.py` was written from this design alone by an agent that had not read the C#, and the fixtures' manifests are checked against it too; they agree. It takes these readings where the text above leaves a rule open: W is 1 kHz in rows rounded to the nearest; a frequency is rounded to whole hertz, halves up; "the first row above N" is the first whose lower edge is at or over N; where no row of the next band lies at or under row 506, the fall test holds; the half band between N and the top of the search is at least half of W rows, rounded up, from the first row above N through row 506.

## As built: Ultrasonic Band Power and converted DSD

- **Ultrasonic Band Power** (`SpectrumFigures.UltrasonicBandPower`, [dsd-to-pcm.md](dsd-to-pcm.md#as-built), decision 6a), for every measured stream whose search reaches a band, in every format:
  - the sum, over the rows of 20 to 40 kHz and of 40 to 80 kHz, of each row's mean power over the frames (the average spectrum the measurer already keeps) times the row's bins (`BinsPerRow`) over 1.5, each row counted with the part of it inside the band; so it is a band power, 0 dB being the power of a full-scale sine (a row is the mean of its bins, and the Hann window spreads a sine over three bins in the ratio 1 : 0.25 : 0.25), and does not depend on the size of the transform: the same signal reads the same at 96 and 192 kHz;
  - in tenths of a dB (`DetMath.Tenths` of the sum), for the combined spectrum and for each measured channel, `NoLevel` where a band holds no power;
  - a band is given where the top of the search reaches its upper edge: the upper edge of the top row (row 506) for a stream that is not converted, so every stream of 88.2 kHz or more has the first band and every stream of 176.4 kHz or more both; the passband's edge for converted DSD;
  - the text line "Ultrasonic Band Power", the JSON object `ultrasonicBandPower`; the CSV has no column for it;
  - the article `ultrasonic-band-power`.
- **The top of the search** is `CutoffGeometry.SearchTop`: row 506, or for converted DSD the last row wholly under the passband's edge (row 463 at 176.4 and at 192 kHz); `SearchLast` is the row under it. Every figure of the table in [dsd-to-pcm.md](dsd-to-pcm.md#what-the-measurements-must-know) reads these instead of the constants, which stay as the defaults.
- **Levels:** for a converted stream `LevelFigures.HasBitDepthAndClipping` is false and the clipping and bit-depth fields hold nothing; the writers leave them out. Loudness and the true peak are the measurer's own, at the output rate.

