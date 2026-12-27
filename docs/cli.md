# Command line

```sh
encspect [options] [--] <file-or-folder>...
```

The output is a text tree by default; `encspect --help` lists the options.

- **One model, two front ends:** the rule that both are views over the same report is in [architecture.md, "Overview"](architecture.md#overview).
- **What it does:** one file, several files or a folder tree; text, JSON or CSV; exit codes by finding severity; sections to show or hide; descriptions and background articles (`--explain`, `--learn`).

## Inputs

- Each folder is analyzed with its subfolders, hidden files and folders included, in the order of their paths. Output starts with the first file.
- A symbolic link to a folder is followed only when it leads outside the folder named on the command line and not above it, so every folder is analyzed once and link loops end.
- Anything that is not a regular file (a FIFO, a device, a socket, or a file of a kernel pseudo-file system such as `/proc` or `/sys`) is reported without being opened, so a FIFO cannot block the run.
- Standard input is not read: `-` is wrong usage, and a file named `-` is given as `./-`. After `--`, every argument is a file or folder, even one that starts with a dash.
- A correction file is found beside its main file: `encspect x.wv` or `encspect x.ofs` looks for `x.wvc` or `x.ofc` in the folder of the input, as [correction-files.md](design/correction-files.md) says, and reports the pair (see [The correction file of a stream](#the-correction-file-of-a-stream)). `encspect x.wvc` reports the correction file alone, as a file of its own.
  - A folder walk analyzes every file, so `x.ofc` also gets its own report; the pair is analyzed once, from the main file.
  - `--fail-on` counts the findings of the correction file in a pair, and so do the counts of the CSV.
- On Linux, a file or folder whose name is not valid UTF-8 cannot be opened: .NET decodes such names lossily, so the name it lists no longer leads to the file. It is reported as unreadable.

## Output formats

- **Text tree:** the default.
- `--json`: one JSON array of reports.
- `--ndjson`: one compact report per line, which stays usable line by line if a long run stops early.
- `--csv`: one summary row per file.
  - The `Tags` column lists the tags found, each with its version where the tag is parsed (`ID3v2`, `ID3v1`, `APEv2`, `Lyrics3 v2`); the GUI's Tags column shows the same values.

Reports are written as each file is analyzed. All output is UTF-8 without a byte order mark, text from files included; JSON writes non-ASCII characters as they are, not as `\u` escapes. A CSV field that starts with `=`, `+`, `-` or `@` gets a leading apostrophe, so a spreadsheet does not run it as a formula; the columns the writer formats from numbers (the counts, duration, samples, bitrate, sample rate, `JOC Object Count`, the stated columns but `Stated Gain Reference`, and the measured columns) skip the guard, as a number cannot start one. Against version 0.1.0 the CSV has thirty-five more columns (58 in all, 23 before). `Lost Samples` stands directly after `Samples`; `Processor`, `Processor Confidence`, `Lossy Part` and `Lossy Part Confidence` stand after `Writer Confidence`; `Correction File` and `Extension Bitstream` stand after `Lossy Part Confidence`; `Is Verified` stands after `DRM Systems`; and the measured columns come last, in the order of their meaning, with the nine stated columns among them: the spectral figures (`Spectral Cutoff (Hz)`, `Spectral Bandwidth (Hz)`, `Nyquist Edge Rate (Hz)`, `Spectral Slope (dB/kHz)`, `Partial Cutoff (Hz)`, `Side Cutoff (Hz)`, `Inter-Channel Coherence From (Hz)`, `Replicated Bands From (Hz)` and `Spectral Holes (%)`), then the stated columns, then the level figures `Sample Peak (dBFS)`, `Maximum True Peak Level (dBTP)` and `Clipping Runs`, then `Integrated Loudness (LUFS)` and `Loudness Range (LU)`, then `Digital Silence Stretches`, `Changes of Low Bits Unused` and `Grid of the Changes (samples)`. The columns are grouped by meaning, so one moved against earlier versions: `Is Verified` was between `Is Protected` and `Protection Scheme`. `Coding Class` stands directly after `Codec`, so every column after `Codec` is one further on than in 0.3.0. The nine stated columns (see "Stated gain and loudness") came before `Sample Peak (dBFS)`, so the level and loudness columns after them are nine further on than in 0.5.x. A reader that addresses columns by index must be changed.

## Options

### `--offsets`

Adds the byte offset and length of each node, and of the node each finding points to, to the text tree: `[0x1A, 4 bytes]`.

- **Bit fields:** a field that does not cover whole bytes, such as an MPEG header or side-information field, shows:
  - its first byte;
  - the bit within that byte where it starts, counted from the most significant bit (0 to 7);
  - its width in bits.

  `[0x1+3, 2 bits]` is two bits starting at the fourth bit of byte 0x1.
- **Least significant bit first:** Vorbis packs its fields from the least significant bit, so its bit fields count from there and run on into the next byte's least significant bit: `[0x1+3, 2 bits, LSB first]`. JSON adds `"bitOrder": "leastSignificantFirst"`.
- **Split nodes:** a node whose bytes are not contiguous in the file, such as a packet that spans the pages of a container, shows the range that covers them and then each range. `[0x1A, 40 bytes in 0x1A 2 bytes, 0x40 2 bytes]` spans 40 bytes from 0x1A but holds only 0x1A to 0x1B and 0x40 to 0x41.
- **Other formats:** JSON always has these (`offset` and `length`, plus `bitOffset` and `bitLength` for a bit field and `ranges` for a split node), and CSV has none. So `--offsets` with `--json`, `--ndjson` or `--csv` is wrong usage.

### `--hide tags,frames,side-info,statistics,measurements,stated`

Leaves those sections out of the text tree and JSON; of them only `stated` applies to `--csv`, whose stated columns it empties (another section with `--csv` is wrong usage). Sections are recognized by the kind the parser gives a node, not by its name, so an APEv1 or APEv2 item named `Frame` stays.

- **Paths in JSON** index the tree as written. With sections hidden, a finding's `path` and the paths in a stream's `nodes` count the siblings that are kept, so following them through the written `children` arrays reaches the node they name.
- **`frames`** also hides a frame's extension data listed apart from the frames, such as mp3PRO's SBR elements, MP3+V's PlusV frames and the MP3 Surround elements (`FrameExtension`).
- **`measurements`** hides the measurement lines of the text tree and the `measurements` object of the JSON (see `--measure`); it is not a kind of node.
- **`stated`** hides the Stated block of the text tree, the `statedLevels` and `statedLevelsOmitted` of the JSON and the values of the CSV's stated columns (see "Stated gain and loudness"). `--hide measurements` and `--hide tags` keep them: a value a tag states is part of the stream's claims, not of the tag's section.
- **A path to a hidden node,** or through one, names no node of the output: the finding has no `path` (its `offset` and `length` stay), and the entry in `nodes` is `null`.

### `--explain`

Says what each node is: its description, as the parser that read it gives it, and the background topic it belongs to.

- **Text tree:** indented under each node and wrapped at 100 columns (`[topic:mid-side-stereo]`). Each share line of a category series (see "Shares over time") is followed by the description of its category.
- **JSON:** `description` and `topic`, with a `description` for each series and, for a category series, a `description` and `topic` for it and for each of its categories.
- **CSV:** does not apply.

Without it, the output is unchanged.

### `--verify`

Decodes each file's audio while reading it and compares the checksums that cover decoded audio, for the codings that have a decoder (an MD5 over all samples, a CRC over the samples of a frame). Without it, only the checksums over coded data are compared, so a stream whose checksum over decoded audio was not compared says so.

- **Cost:** decoding runs in the same pass over the file and costs time for every sample, much more than the structure analysis alone. Each decoder counts the work it does in work units (one unit is a predictor or filter tap on one sample of one channel, about 0.6 ns on the machines it was measured on), and decoding stops with an info finding (`decode.limit`) past the larger of 2^35 units, about 21 seconds, and the bytes of the units each stream is given times the units a byte of its coding: 2,048, about 1.2 seconds a megabyte, and 16,384 for Monkey's Audio, ALAC and TAK, about 9.8 seconds a megabyte. A stream that stops is verified as unknown unless a checksum compared before the stop failed, which makes it "no"; the structure analysis carries on.
- **DSD:** WavPack's DSD is converted to PCM at 176.4 kHz (192 kHz for the 48 kHz family of DSD rates) for the measurements ([dsd-to-pcm.md](design/dsd-to-pcm.md)): `Measured:` says "converted from DSD64 to 176.4 kHz, passband to 80 kHz", the searched figures stop at the passband's edge, bit-depth usage and clipping runs are not measured, the first and last 0.3 ms and the outputs next to a gap or a failed block are withheld ("filter edge"), and the JSON has a `conversion` object. A DSD rate that does not convert to a whole output rate is `not measured` with the reason. `Ultrasonic Band Power:` (the JSON `ultrasonicBandPower`) is given for every stream whose search reaches 40 kHz or more.
- **Formats without a decoder:** the report is the same as without `--verify`.
  - FLAC (native and in Ogg), WavPack, Monkey's Audio, TrueHD and MLP, and TAK (its MD5, where the stream has one) have decoders that compare checksums; `--verify` decodes every TAK stream. WAV, Wave64 and AIFF have the `pcm` decoder, ALAC the `alac` decoder, TTA the `tta` decoder, MPEG audio (Layers I, II and III) the `mpeg-audio` decoder, Vorbis (in Ogg and Matroska) the `vorbis` decoder, Opus the `opus` decoder, AC-3 and E-AC-3 their decoders, Musepack the `musepack` decoder, Speex the `speex` decoder, the DTS core the `dts` decoder, AAC the `aac` decoder (LC, HE-AAC and HE-AAC v2, Main, LTP, and ER AAC LC, LTP, LD and ELD; every AAC stream has a session, and the decoder refuses SSR, USAC and the other object types with `decode.not-possible`), and Windows Media Audio the `wma` (versions 1 and 2), `wma-pro`, `wma-lossless` and `wma-voice` decoders, whose streams store no checksum over the decoded audio (TTA's CRC-32s, MPEG audio's CRC-16s, ADTS's CRC-16s and AC-3's and E-AC-3's CRCs cover the coded bytes or the headers, which the parser compares; Vorbis, Opus, Speex and Windows Media Audio store none; Musepack SV8's header CRC-32 covers the header only): `--verify` alone opens no session for them, reads none of the samples (so it costs a folder of WAV, ALAC, TTA, MP3, Vorbis, Opus, AC-3 or Musepack files nothing) and adds nothing to the report, and the verification says the decoding was not asked for; `--measure` decodes them.
  - `decode.no-decoder` (info) is raised only where a parser starts a decode session for a codec ID that no decoder has. No format does today; WAV, Wave64 and AIFF never did.
  - Formats whose parsers start no session (the others) get neither the finding nor a `verification`. MPEG audio streams have a `verification` in every report: the frame CRC-16 is a header checksum (it covers no sample), so the stream reads "unknown", with the CRC counts where the stream stores them and that it stores none where it does not, and "no" where a CRC fails. MPEG audio is a lossy coding: `isLossy` is true in the verification.
  - Streams a container does not hand to a codec parser (the protected FLAC and TrueHD tracks of MP4 today, `mp4.codec-not-analyzed`) get no verification either, although a decoder for the coding exists (MP4 and Matroska route FLAC and TrueHD, Matroska also WavPack).
- **Findings:** a stored checksum that differs is a warning, so `--fail-on warning` fails the run. A decoder that fails (`decode.failed`) is an error and a bug.
- **Output:** the text tree, JSON and CSV carry the verdict (see below). Without `--verify` the tree and every other field are the same.

### `--measure [spectrum,levels,loudness,true-peak,replicated-bands]`

Decodes, verifies and measures each file's audio, for the codings that have a decoder, in the same pass: the average spectrum, the spectral cutoff, the spectral bandwidth, the Nyquist edge, the spectral slope, the partial cutoff, the mid and side spectra, the inter-channel coherence of the pair, the replicated bands and the spectral holes of the decoded samples with the spectrogram and waveform grids behind them, the levels: sample peak, RMS level, DC offset, clipping runs, digital silence and bit-depth usage, the loudness of ITU-R BS.1770-5 and EBU R 128 (integrated loudness, loudness range, the maxima of the momentary and short-term loudness) and the true peak (`encspect --learn measurements`, `--learn levels`, `--learn loudness`, `--learn loudness-range`, `--learn sample-peak-and-true-peak`). It implies `--verify`: the checksums over decoded audio are compared as with `--verify`, and measuring changes neither the verdict nor a `decode.*` finding.

- **Kinds:** a list after the option (`--measure spectrum,levels`, or `--measure=levels`) picks measurements by name: `spectrum`, `levels`, `loudness`, `true-peak` and `replicated-bands`; without a list every kind the program has is measured. A value that is not a kind is taken for a path.
- **Cost:** about 16 to 21 ns for each sample of each channel for everything on the machine the work weights were measured on (`MeasurementWorkTests` prints them), of which the levels are about 2 ns at 16 and 24 bits (`--measure levels` alone), counted in work units of its own, apart from the decoders': past the larger of 2^35 units and the allowance the decoding earns (the bytes of the units each stream is given times the units a byte of its coding), measuring stops with an info finding (`measure.limit`) and decoding and verification go on. The state of the measurements of one file is bounded at 64 MiB, and at most 32 channels are measured.
- **PCM files:** WAV, Wave64 and AIFF (including AIFF-C `sowt`, `in24`, `in32`, `raw `, `fl32`, `fl64`, `alaw` and `ulaw`) are decoded by the `pcm` decoder for the measurements, which read the container's samples as stored (see [wav.md](formats/wav.md#decoding)). A file of integers wider than 32 bits says `not measured` with the reason, and the stream has `decode.not-possible` (info).
- **Formats without a decoder:** the stream says why it has no figures (`not measured (no decoder for <codec>)`, for a parser that starts a decode session for a codec no decoder has, which no format does today); the other formats whose parsers start no decode session get no measurements at all, and so do WAV and AIFF streams that are not PCM and have no decoder (a codec parser's data, IEC 61937 bursts, the codings other than Microsoft ADPCM, IMA ADPCM and GSM 6.10; those three are decoded). PCM streams whose layout the file does not state consistently also get no session and no record, and no reason, among them: a block alignment that is not the channels times the width, data in a `wavl` list, 0 channels, 0 bits per sample, floats of other than 32 or 64 bits, A-law or mu-law of other than 8 bits, and an AIFF sample size of 0. Integers wider than 32 bits, in WAV and in AIFF, are refused with `decode.not-possible`.
- **Text tree:** lines under the stream's first node, after the `Verified:` line. `Spectral Cutoff:` and `Low Bits Unused:` stand beside the `Coding:` line instead (each with its basis, `measured from the decoded audio`, then `measuring stopped early`, `measuring stopped where the format of the decoded blocks changed` or `some frames were not decoded or delivered in part` where that is so; where a figure is not there, `Measured:` says why, and the one thing it does not say is added: `Low Bits Unused: not defined for floating-point samples`) where the stream has one ("The coding class of a stream").

      Coding: lossless coding
        Spectral Cutoff: 16,796 Hz (a step of 59.1 dB, transition from 16,538 Hz, in 20 of 20 frames with signal), measured from the decoded audio
        Low Bits Unused: 0 of 16, the highest magnitude 12,090, measured from the decoded audio
      Measured: 1.0 s of 1 channel
        Spectral Bandwidth: 16,882 Hz, 20 dB or more above a floor of -129.4 dB from there to the top
        Spectral Holes: 0.3 % of the cells with signal from 1,981 to 16,796 Hz
        Sample Peak: -8.7 dBFS
        RMS Level: -20.1 dBFS
        DC Offset: 0.570796% of full scale (-44.9 dBFS)
        Clipping: none
        Digital Silence: none
        Zero Samples: 6 samples
        Low Bits Unused per Span: 0 bits in 1,379 spans
        Spans Above the Stream's Low Bits Unused: 0.0% (0 of 1,379 spans)
        Changes of Low Bits Unused: 0 changes (at 0 moments)
        Grid of the Changes: none (fewer than 20 moments with a change)
        Integrated Loudness: -20.4 LUFS
        Loudness Range: none (the stream is shorter than 3 s)
        Maximum True Peak Level: -8.6 dBTP
        Maximum Momentary Loudness: -20.3 LUFS
        Maximum Short-Term Loudness: none (the stream is shorter than 3 s)

  - `Measured:` gives the audio measured, `(lossy stream)` after the duration where the verification says so, the channels measured where a stream has more than 32, the gaps skipped (a jump that was withheld whole shows as `1 gap, 500 samples withheld (after a gap)`), the samples a decoder withheld with their reasons (`1,056 samples withheld (after a gap)`; with several reasons each with its count; `4,096 samples withheld (checksum failed)` for the positions of a unit whose checksum failed, which is decoded and written all the same; `4,096 samples withheld (start-up filter)` for xHE-AAC audio that may depend on the stand-in filter of the start of decoding, written too), the samples the stream's syntax trims (`42 samples trimmed`), and why measuring stopped early.
  - `Spectral Cutoff: none found (largest step 2.3 dB, at 2,003 Hz)` where no cutoff is found, and `not searched (the sample rate is below 8,000 Hz)` under 8,000 Hz.
  - `Spectral Bandwidth` is the lowest frequency of the flat floor that reaches the top of the search (99 % of Nyquist) where the spectrum stands 20 dB or more above it, with the floor's level: `none found (the spectrum reaches the top of the search)` where the spectrum is flat down to 2 kHz, `none found (the level under the floor is less than 20 dB above it: a slope, not a floor)` where it falls without a flat run; `not searched` under 8,000 Hz. The floor is the mean level of the 1 kHz band that ends at the top; the run goes down while the 1 kHz band that ends at each row has a mean within 3 dB of it.
  - `Nyquist Edge: a step of 54.1 dB at 21,516 Hz, 534 Hz under 22,050 Hz (the Nyquist frequency of 44,100 Hz), in 22 of 22 frames with signal; the band above 22,050 Hz is 33.1 dB under its mirror below` is a step of the combined spectrum at the Nyquist frequency of a lower common sample rate (8,000, 11,025, 12,000, 16,000, 22,050, 24,000, 32,000, 44,100, 48,000, 88,200, 96,000, 176,400 or 192,000 Hz under the stream's own), printed only where one is found, one line for each, the highest first (`... under 5,512.5 Hz (the Nyquist frequency of 11,025 Hz) ...` for 11,025 Hz; `a step of 70.0 dB at 16,000 Hz, the Nyquist frequency of 32,000 Hz, in ...` where the step is at that frequency). The step is the cutoff's (the mean level of the 1 kHz of rows under a boundary against the 1 kHz over it) and is found where all of these hold: its peak lies from 3 % under the Nyquist frequency up to the first row boundary over it; it is 25 dB or more; it is a local maximum (smaller at the boundary under it, not larger at the boundary over it); the next 1 kHz above the frequency falls by at most a quarter of the step; and at least half of the frames with signal show their own step at its row, counted as for the cutoff. The last clause is the level of the 1 kHz band above the frequency against the band it mirrors under it: an upper bound on what the band above holds of images, which holds the quantization floor and the analysis window's leakage as well. The line names a coincidence of frequency: a converter's lowpass, an encoder's and a mastering lowpass at that frequency read the same, and it says nothing about where the audio came from. It is measured on the combined spectrum only, with no further transform and no work per sample.
  - `Partial Cutoff: 16,021 Hz, in 10 of 20 frames with signal` is the frequency at which the most frames with signal show a ceiling of their own (the band of 1 kHz under it at least 30 dB above the mean power of everything above it, up to the top of the search), found from 10 % of the frames with signal. The text prints it only where the cutoff is not found or lies more than 1 kHz away; where none is found it reads `none found (most frames: 3 of 20 frames with signal, at 16,021 Hz)` or `none found (no frame shows a ceiling)`. The JSON always has it.
  - `Mid/Side: mid cutoff 16,882 Hz (step 69.8 dB, 53 of 53 frames), side cutoff 16,925 Hz (step 69.8 dB, 52 of 52 frames)` is the spectral cutoff of the mid signal, (left + right) / 2, and of the side signal, (left - right) / 2, of the pair of channels the layout names front left and front right, or of the two channels of a stream without a layout (`none found (largest step 21.8 dB)` where one has no cutoff). The bins of the two channels' transforms are combined for each frame, so the mid and side spectra cost no further transform, and identical channels give a side without power. A stream without a pair (mono, a layout without front left and right, more than two channels without a layout) has no `Mid/Side` line. The mid and side spectra are not channels: the combined spectrum, the grids and the levels do not include them.
  - `Inter-Channel Coherence: 85 % or more from 2,347 to 10,142 Hz, in 18 of 33 frames with signal; the stated intensity stereo bound has a median of 3,216 Hz over 74 units, 869 Hz apart` is the lowest frequency from which the magnitude-squared coherence of the same pair stays at 85 % or more up to the end of the content (the range of the spectral holes), the frames in which the band of 1 kHz at that frequency is coherent on its own, among those with signal there (counted as for the cutoff), and, where the stream's parser states an "Intensity Stereo Bound" (MPEG audio, AAC, Opus), the median of the stated values over the units that state one (frames, or packets for Opus) and the distance of the start from it, as figures and no finding. The coherence is the cross-spectrum of the two channels averaged over every frame, squared, over the product of their two power spectra: the share of one channel's power that a fixed filter from the other predicts. It reads near 100 % for intensity stereo, for a side signal that mid/side coding quantized to nothing and for nearly mono content alike, so it names no cause; it is also lowered by a gain that changes inside a frame, a sign that flips and a delay between the channels. `none found (the top band reads 3.2 %)` says the top band of the range is under 85 %, `none found (85 % or more at every frequency from 0 Hz)` that no band under the run is less coherent, `none found (fewer than 10 frames)` that the stream is too short, and a stream without a pair has no line (`encspect --learn inter-channel-coherence`). Where the coherence rises slowly through 85 % (`external-xing-joint` reads 82 % at 3.4 kHz and 86 % at 5 kHz, and its start is 3,747 Hz at 83 %, 4,307 Hz at 85 %, 4,996 Hz at 86 % and 12,317 Hz at 88 %), the start is approximate there: the threshold decides found versus none, not the exact start.
  - `Spectral Slope: falls 13.3 dB from 21,328 to 23,766 Hz, 6.8 dB per kHz` is where the average spectrum is still falling at the top of the search, printed where the cutoff is not found: `none found (the top 1 kHz band is 0.6 dB under the band below it)` where it is not. The top 1 kHz band (ending at 99 % of Nyquist) must stand at least 5 dB under the band below it to start a run; the run goes down while each 1 kHz band stands at least 3 dB above the 1 kHz over it, down to 2 kHz at the lowest. The start is the upper edge of the run's lowest row, the fall the mean of the band that ends there less the top band's, and the slope that fall over the distance from the start to the middle of the top band. It is measured at the top of the search, not over the whole spectrum; `not searched` under 8,000 Hz.
  - `Replicated Bands: from 9,388 to 20,284 Hz, matching the rows 6,202 and 11,025 Hz lower, in 51.5 to 93.9 % of the frames with signal` is a stretch of frequencies, from its lower edge up to the top of the content (the range of the spectral holes), whose fine structure repeats that of the band a fixed offset lower, frame after frame, and the share of the frames with signal in which it does (a figure of the decoded audio). The fine structure of a frame is the logarithm of each row's power less the mean of the logarithms within 150 Hz on each side; a band of 1 kHz (started every quarter of a band from 1 kHz up, of at least 21 rows, so wider above 48 kHz) matches the band an offset lower in a frame where the two fine structures correlate at 0.5 or more, and a band passes where it matches in at least half of the frames with signal at the offset where it matches most often (an offset of at least the band's width, 1 kHz or more, in at least 20 frames counted for the band, each band at least -100 dB), unless it is periodic: an offset under the band's width (1 kHz at 44.1 kHz) at which it matches in at least half as many frames rejects it, as a sustained harmonic sound repeats itself at every multiple of its pitch. Passing bands join into stretches across gaps shorter than half a band; the figure is the highest stretch, found where it ends within one band of the top of the content, with its offsets from low to high. Every second frame of the spectrum is tested (frames that do not overlap), and a frame counts for a band only where the band differs from the previous frame tested (a correlation of 0.5 or more with itself means it repeated, as in a steady tone or chord), so a stream needs at least 10 such frames, about 1 s at 44.1 kHz. Spectral band replication (HE-AAC) and spectral extension (E-AC-3) copy spectrum upward like this, and so would any other process that does; the figure cannot tell them apart and names no encoder. CELT's folding (Opus) is not detected: it normalizes and spreads the folded band, so its fine structure correlates too weakly with the source, and no Opus file of the tests reads found. `none found (the top band matches in 12.3 % of the frames with signal)` or `(the top band is periodic)` says the top band does not pass, `none found (from 3,919 to 8,355 Hz, below the top of the content)` that stretches pass but none reaches the top, `none found (fewer than 10 frames used)` that the stream is too short, `none found (no band has signal in 10 frames)` that no band is loud enough for long enough, `none found (no band changes in 10 frames: the signal is steady)` that bands have signal but each repeats the previous frame used (a held tone or chord, whose frames count once), and `none found (no band with an offset of at least its width in the range)` that the content ends too low. There is no line for a stream under 8,000 Hz. With `--measure replicated-bands` alone the spectrum's own figures are not reported (the transform runs for it). Offsets that change faster than a frame (85 to 170 ms) or copies narrower than a band match too little to pass. `--learn replicated-bands` explains it.
  - `Spectral Holes: 2.4 % of the cells with signal from 2,003 to 16,021 Hz; mid 1.1 %, side 9.8 %` is the share of the cells (a row in a frame with signal at that row, counted as for the cutoff) in which the row's power is at most a thousandth (30 dB) of the mean power of the 1 kHz of rows under it and of the 1 kHz over it, from 2 kHz up to the cutoff's edge, else up to where the spectral bandwidth's floor starts, else up to 99 % of Nyquist; `mid` and `side` follow where there is a pair, each over its own cutoff. A spectrum with no cell with signal in that range reads `no cells with signal in the range searched` (`none with signal` for mid or side), and a stream under 8,000 Hz has no line.
  - The frequencies are those of the upper edge of a row of the spectrum (43 Hz wide at 44,100 Hz), the bandwidth's and the holes' start that of the lower edge of its lowest row; the figures are measurements, never verdicts.
  - **Levels,** each with the figure of each channel in parentheses (named by its speaker where the stream states distinct ones, else `channel 1`, `channel 2`) for a stream of several channels. Levels are in dBFS, tenths with a sign, `-inf` for a channel whose samples are all 0, and a value of -0.0 is written 0.0.
    - `Sample Peak` is the highest of the channels, the most negative integer code counting as full scale (a float's full scale is 1.0); `RMS Level` covers all channels together, a full-scale square wave reading 0 dBFS (a full-scale sine reads -3.01 dBFS). `DC Offset` is the mean as a percentage of full scale (up to six decimals, signed) with its level in dBFS, the stream's being that of the channel with the largest one.
    - `Clipping` counts runs of 3 or more consecutive samples at the same extreme: the runs, the samples in them and the longest; three is a convention of this analysis. The extremes are those of the bits in use: -2^(B - 1) and 2^(B - 1) less 2^k for the B declared bits less the k low bits that no sample of any channel has set, from 8 bits in use on (with fewer, and for the declared width of an unpadded stream, the extremes are the most negative and the most positive code); a float stream whose samples are all 16-bit or all 24-bit values (whole multiples of 2^-15 or 2^-23 in [-1, 1)) has those of that grid, and any other float counts at or beyond full scale. Where runs exist and the bits in use differ from the width, the line reads `at the extremes of the 16 bits in use` (`of the 16-bit grid` for floats) instead of `at full scale`. `none` where there is no run.
    - `Digital Silence` counts the stretches of sample frames in which every channel is exactly 0 that last at least 10 ms (the sample rate divided by 100, rounded up, in samples: 441 at 44.1 kHz, 80 at 8 kHz): `3 stretches of 10 ms or more (441 samples), 66,150 samples (1.5 s) in all, the longest 44,100 samples (1 s); 22,050 samples (0.5 s) at the start, none at the end`. The stretch at the start and the one at the end follow the same rule, so a run of zeros shorter than 10 ms there reads `none`; a stretch ends at a gap, and each part must reach the minimum on its own. Times appear from a tenth of a second. `none` where there is no stretch; `not measured` for a stream that states no sample rate. `Zero Samples` counts all the sample frames in which every channel is 0, wherever they are and without a minimum, with the count of each channel where the channels differ; it includes the zeros of quiet audio and a sine's zero crossings, so it is a count of samples and not a stretch of silence, and `Zero Samples` less the samples in stretches is the zeros that are not silence.
    - `Low Bits Unused` is the low bits that no sample of any channel has set, out of the declared bits, with the highest magnitude reached (and the count of each channel where they differ); `not defined (every sample is 0)` for silence. A float stream has `Has Only 16-Bit Values` and `Has Only 24-Bit Values` instead: whether every sample is a whole multiple of 2^-15 (2^-23) in [-1, 1).
    - **Low bits unused per span** (integers only; the `low-bits-per-span` topic) cuts each channel into spans of 32 samples on the stream's positions that are multiples of 32 and counts the low bits that are 0 in all the samples of a span. A span of silence has no count and is listed apart; a short span (fewer than 32 samples: the end of the stream, a gap, withheld output) and a thin span (fewer than 4 bits of magnitude above its count) are counted but take no part in the changes. Five more lines follow `Low Bits Unused`:
      - `Low Bits Unused per Span` gives the number of spans for each count (`8 bits in 458 spans`), all channels together, then the silent and thin spans;
      - `Spans Above the Stream's Low Bits Unused` gives their share (one decimal, from the counts) and the counts;
      - `Changes of Low Bits Unused` counts the spans whose count differs from the same channel's previous span that takes part, with the moments they fall at;
      - `Grid of the Changes` gives the largest power of two from 256 to 65,536 samples such that at least 95% of the moments (span positions at which some channel's count changes, however many channels change there) fall within one span of the phase with the most moments, with the moments on it, or `none` (with fewer than 20 moments, or when no grid holds 95%);
      - `Channels with Equal Low Bits Unused`, for several channels only, gives the share of the times at which no channel's span is silent and all channels have the same count.
    - No run and no silent stretch is counted across a gap in the decoded blocks, and no change between spans.
  - **Loudness and true peak,** worded as the Broadcast Wave `bext` chunk names the loudness values a file states (these are measured, from the decoded audio; see `encspect --learn loudness`), in the order of the chunk's fields. Loudness is in LUFS and LU with one decimal, the true peak in dBTP with a sign on a positive value and the figure of each channel in parentheses for a stream of several channels.
    - `Integrated Loudness` is the gated loudness of the whole stream, `Loudness Range` the spread between the 10th and the 95th percentile of the short-term loudness (EBU Tech 3342), `Maximum Momentary Loudness` the highest loudness of 400 ms (taken every 20 ms) and `Maximum Short-Term Loudness` the highest of 3 s (every 100 ms). Where a stream has no figure the line says why: `none (the stream is shorter than 400 ms)` or `3 s` (`no stretch between gaps lasts` that long where there are gaps), or `none (every block is below the absolute gate of -70 LUFS)`; digital silence has a maximum of `-inf LUFS`.
    - `Loudness: not measured (loudness needs a sample rate of 8,000 Hz or more)` under 8,000 Hz, `(the sample rate is not stated)` at 0 Hz, and `(the channel positions are not stated)` for three or more channels without stated positions (channel weights follow the loudspeaker positions, BS.1770-5 Table 4: 1.41 for the surround positions, the LFE left out). One channel and two channels without positions are measured as mono and as left and right.
    - `Maximum True Peak Level` is measured by oversampling 4 times below 96 kHz and 2 times from 96 kHz (`; oversampled 2 times`), and from 192 kHz it is the sample peak (`; the sample peak, as the rate is 192,000 Hz or more`); it is never below the sample peak. At 0 Hz it is `not measured`.
    - No block of the loudness and no window of the true peak spans a gap in the decoded blocks.
  - `--explain` adds each line's description and topic.
- **JSON:** `measurements` in the stream, after `verification`: `status` (`complete`, `stopped`, `incomplete`, `notPossible`, `formatChanged` or `failed`), `reason`, `samples`, `firstPosition`, `lostSamples`, `leadingLostSamples` and `trailingLostSamples` (only above 0; the part of `lostSamples` before the first and after the last decoded block, where the stream's first or last unit was lost), `withheldSamples` (only above 0, with `leadingWithheldSamples` and `trailingWithheldSamples` likewise, and `withheldReasons`: the samples for each of `afterGap`, `emptyFrame`, `mainDataUnavailable`, `modeTransition`, `checksumFailed`, `noSbrHeader`, `startUpFilter`, `noFatBlock`, `noSurroundElement`, `otherExtension` and `damagedFrame` that is above 0), `trimmedSamples` (only above 0), `gaps`, `sampleRate`, `channels`, `channelsMeasured`, `channelLayout`, the `spectrum`, the `levels`, the `loudness` and the `truePeak`. A field is added and none changes meaning, so `schemaVersion` stays 1.
  - `lostSamples`, `withheldSamples` and `trimmedSamples` are three figures: lost positions are those of units that could not be read or decoded, withheld ones belong to units that were decoded but whose output a decoder held back, or wrote and left out of the measurements, because it depends on state a lost or damaged unit took with it (see the topic "Withheld samples"), and trimmed ones (with `innerTrimmedSamples`, those of them inside the measured stream, where there are any) were written by the decoder but lie outside the range the stream's own syntax trims to, so they are in no figure. The withheld and trimmed fields are additive, so `schemaVersion` stays 1; the lossy decoders report them (MPEG audio, Vorbis, Opus, AC-3 and E-AC-3 withhold output after a gap, FLAC and TTA withhold the frames whose checksum fails, and the stream's syntax trims the start and end of Vorbis and Opus).
  - `spectrum` has `fftSize`, `frames`, `rowCount` (512), `binsPerRow`, `rows` (integers in tenths of a dB: `unit`, `valuesPerUnit`, `combined` and `perChannel`, `null` for a row with no power), `cutoff`, `channelCutoffs`, `bandwidth`, `channelBandwidths`, `slope`, `channelSlopes`, `partialCutoff`, `holes`, `midSide` and `nyquistEdges`.
  - A cutoff has `isFound`, and where found `frequency` and `transitionStart` as `{value, unit}` in whole hertz, then `stepFrequency`, `step` (`value` in dB with one decimal) and the counts `framesShowing` and `framesWithSignal`; `isSearched: false` under 8,000 Hz.
  - A bandwidth (`bandwidth`, and each element of `channelBandwidths`) has `isFound`, and where found `frequency` (`{value, unit}` in whole hertz) and `floor` (`{value, unit}` in dB with one decimal), else `reason`: `reachesTop` or `slope`; `isSearched: false` under 8,000 Hz. A slope (`slope`, and each element of `channelSlopes`) always has `isFound`, `fromFrequency` and `toFrequency` (`{value, unit}` in whole hertz), `fall` and `topStep` (`{value, unit}` in dB with one decimal; `topStep` is signed and says how far the top band is under the band below it) and `slope` (`{value, unit}` in dB/kHz with one decimal), with `fromFrequency`, `toFrequency`, `fall` and `slope` 0 where none is found, so the shape does not depend on the audio; `isSearched: false` under 8,000 Hz. `partialCutoff` has `isFound`, `frequency` (0 where no frame shows a ceiling), `framesShowing` and `framesWithSignal`.
  - `nyquistEdges` (always written, `[]` where none is found; `isNyquistEdgeSearched: false` beside it under 8,000 Hz) lists the Nyquist edges of the combined spectrum, highest first, each with `lowerRate`, `nyquistFrequency` (`{value, unit}` in hertz, with one decimal place only for 5,512.5 Hz), `stepFrequency` (`{value, unit}` in whole hertz), `step` and `above` (`{value, unit}` in dB with one decimal; `above` is the band above the Nyquist frequency against its mirror, usually negative) and the counts `framesShowing` and `framesWithSignal`.
  - `holes` (always written) has `holeCells` and `cellsWithSignal` (counts), `share` (`{value, unit: "%"}` with one decimal, absent where there is no cell with signal), `fromFrequency` and `toFrequency` (`{value, unit}` in whole hertz, 0 where no row is counted) and `rowShares`: `unit`, `valuesPerUnit` (10) and `values`, 512 integers in tenths of a percent, `null` for a row that is not tested or has no frame with signal; `isSearched: false` under 8,000 Hz. `midSide` is `null` for a stream without a pair, else `leftChannel` and `rightChannel` (indices), `rows` (`unit`, `valuesPerUnit`, `mid` and `side` as the spectrum's rows), `midCutoff` and `sideCutoff` (cutoffs as above) and `midHoles` and `sideHoles` (as `holes`).
  - `levels` has `format` (`integer`, `float32` or `float64`), `bitsPerSample` (integers), and the figures, each with the stream's value and, for a stream of several channels, the same by channel:
    - `samplePeak`, `rms`, `dcOffset` (in `%`, the value placed from millionths of a percent), `dcOffsetLevel` and `zeroSamples` (in `samples`) as `{value, unit, perChannel}`, with `null` for minus infinity;
    - `clipping` (`minimumRunLength`, `bitsInUse`: the bits whose extremes the runs are counted at, which is the declared width less `lowBitsUnused` only from 8 bits in use on (a 16-bit stream with 14 low bits unused reads 16), and 16 or 24 for a float stream on that grid, `null` for any other float stream; `runs`, `samples`, `longestRun`), `digitalSilence` (`minimumLength`, the 10 ms in samples; `stretches`, `samples` in them, `longestStretch`, in samples, all `null` for a stream that states no sample rate; `atStart` and `atEnd`, in samples, always numbers, as before the stretch figures, 0 for such a stream) and `bitDepth` (`lowBitsUnused`, `null` where every sample is 0, and `highestMagnitude` as an integer code; for floats `hasOnly16BitValues` and `hasOnly24BitValues`) as counts, with a `perChannel` array of objects of the same fields;
    - `lowBitsPerSpan` (integers only, once for the stream, all channels together): `spanLength` (32), `spans`, `silentSpans`, `thinSpans`, `shortSpans`, `distribution` (`[{lowBitsUnused, spans}]` for the counts that occur), `spansAboveLowBitsUnused` and, for several channels, `channelsWithEqualLowBitsUnused` (each `{count, of, unit, percent}`, the percent from the counts to one decimal), `changes` (`count` and `moments`) and `grid` (`samples`, `null` where none, `momentsOnGrid` and `moments`).
  - `loudness` has `channelWeights` (1.0, 1.41 or 0), then `integratedLoudness`, `loudnessRange` (with `low` and `high`, the two percentiles in LUFS), `maximumMomentaryLoudness` and `maximumShortTermLoudness` as `{value, unit}` (`null` for minus infinity) or, where the stream has none, `{unit, absence}` with `absence` `tooShort` or `belowAbsoluteGate`; `gatingBlocks` (`total`, `aboveAbsoluteGate`, `aboveRelativeGate`, and `isGatedExactly`, written only when it is `false`: the stream had more than 131,072 blocks or short-term values to gate, about 3.6 hours, and the gates worked on a histogram of 0.01 LU bins); and `shortTerm`: `unit`, `stepsPerPoint` (a power of 2), `x` (seconds since the first measured sample, at the end of the 3 s window of the first value a point covers) and `values` in LUFS, at most 1,024 points, merged in pairs as the stream grows. `notMeasured` with the reason replaces them where loudness was not measured.
  - `truePeak` has `oversampling` (4, 2 or 1) and `maximumTruePeakLevel` as `{value, unit, perChannel}` in dBTP, or `notMeasured`.
  - No number is a floating-point quotient: the row spacing is `sampleRate * binsPerRow / fftSize` hertz and the time of a column is `hopsPerColumn * hopSamples / sampleRate` seconds, from integers the report gives. Column 0 starts at sample `floor(firstPosition / hopSamples) * hopSamples`, so the time of column `c` is `(floor(firstPosition / hopSamples) * hopSamples + c * hopsPerColumn * hopSamples) / sampleRate`.
- **CSV:** the `Spectral Cutoff (Hz)` column, from the first audio stream's combined spectrum, empty where no cutoff is found, the `Spectral Bandwidth (Hz)`, `Nyquist Edge Rate (Hz)` (the lower rate of the highest Nyquist edge, empty where none is found), `Spectral Slope (dB/kHz)` (with one decimal, empty where none is found), `Partial Cutoff (Hz)`, `Side Cutoff (Hz)` (the side spectrum's cutoff), `Inter-Channel Coherence From (Hz)` (the start of the coherence, empty where none is found), `Replicated Bands From (Hz)` (the lower edge of the replicated bands' stretch, empty where none is found) and `Spectral Holes (%)` (with one decimal, empty where no cell has signal) columns after it, likewise empty where none is found or there is no pair, and the `Sample Peak (dBFS)` column, the highest over the channels of the first audio stream, with one decimal and empty for a stream whose samples are all 0, and `Maximum True Peak Level (dBTP)`, `Integrated Loudness (LUFS)` and `Loudness Range (LU)` of the first audio stream, empty where the stream has no figure, and the four columns `Clipping Runs`, `Digital Silence Stretches`, `Changes of Low Bits Unused` and `Grid of the Changes (samples)` after the sample peak (the first two are the stream's counts, the stretches empty for a stream that states no sample rate; the last two empty where the stream has no grid or is not integer); all are empty for every file of an analysis without `--measure`, and `Is Verified` is filled with `--measure` too. The numeric columns are written as they are, so a negative peak reads back as `-0.3`, not `'-0.3`.
- **Exit codes:** unchanged; `--fail-on` sees only the host's `measure.*` findings (see below).

### What the decoders are for

- Encspect decodes audio only to analyze it: to compare the checksums a stream stores (`--verify`) and to measure the decoded audio (`--measure`, Decode Audio in the GUI).
- It does not play audio, and it does not convert or export it.
- Some formats Encspect decodes may be covered by patents or other rights in some countries. Users are responsible for complying with the laws where they live.

### `--measure-grids`

As `--measure`, and writes the spectrogram and the waveform into the JSON, as base64 of the bytes (the text and CSV never hold them, so `--measure-grids` with either is wrong usage). The grids belong to the `spectrum` measurement: `--measure-grids` with a list of kinds that leaves `spectrum` out is wrong usage too.

- `spectrogram`: `columns`, `rows` (512), `hopsPerColumn`, `hopSamples`, `unit`, `valueOffset` (200), `noData` (0) and `power`, the cells column by column, one byte each (the level in dB plus 200, 1 to 220; 0 is no data).
- `waveform`: `columns`, `channels`, `unit` and `minimum` and `maximum`, 16-bit little-endian sample codes channel by channel.
- A grid of 1,024 columns is 512 KiB, 683 KiB as base64.

### The findings of the measurements

Measurements raise no finding about the audio, since a figure is not a verdict; the one exception is a warning for samples that no reader can play as written.

- `measure.non-finite-samples` (warning): float samples that are NaN or infinite; they were measured as 0.
- `measure.limit` (info): measuring stopped at the budget.
- `measure.channels-limited` (info): more than 32 channels; the first 32 were measured.
- `measure.streams-limited` (info): more streams than the memory bound allows were decoded; this one is not measured.
- `measure.all-withheld` (info): the decoder withheld every sample it decoded (the record's withheld samples by reason say why), so none of the stream is measured; the record keeps the withheld counts, and the rest of the stream's samples count as lost.
- `measure.positions-jump` (info): a block's position went back; measuring stopped there.
- `measure.format-changed` (info): a block's channels or sample format differed from the declared output; measuring stopped there.
- `measure.failed` (error): a bug in a measurement; that stream's figures are dropped and the analysis goes on.

### The verification of a stream

A stream of a coding that declares its checksums has a verification, with or without `--verify`. FLAC (frame header CRC-8, frame CRC-16 and STREAMINFO MD5), WavPack, Monkey's Audio, TrueHD and MLP, TTA, MPEG audio (the frame CRC-16, a header checksum), OptimFROG (the CRC-32 of every data block and the MD5, which no decoder compares) and TAK (the CRC-24 of every metadata object, of every frame header and of every frame's data, which the parser compares, and the MD5, which the decoder compares) declare theirs. The model also carries a verification for the streams of WAV, Wave64 and AIFF, which declare no checksum: it says only whether the audio was decoded (`notRequested`, or `decoded` with `--measure`), the front ends read it, and the text tree, the JSON and the GUI's `Verified` line leave out a verification that declares no checksum, so those reports are the same with and without it. A stream is verified when every checksum it stores was compared and holds, and at least one of them covers all of its audio (`encspect --learn verification` explains it).

- **Text tree:** a line under the stream's first node.
  - `Verified: yes (the decoded audio matches the stored checksums; frame header CRC-8 40 of 40, frame CRC-16 40 of 40, STREAMINFO MD5 1 of 1)`: a `yes` starts with what it rests on, from the checksums that cover all of the audio: `the decoded audio matches the stored checksums` where one of them is over decoded audio (an MD5), `the coded data matches the stored checksums` where they are over coded data (frame CRCs). It says what was compared and nothing about where the audio came from. Each checksum follows with the values compared of those stored.
  - `Verified: no (STREAMINFO MD5 1 of 1 differ)`: a stored checksum differs.
  - `Verified: unknown (STREAMINFO MD5 not compared: decoding was not asked for)`: something stored was not compared, or nothing compared covers all of the audio.
  - `Verified: yes (the decoded audio matches the stored checksums; lossy stream; block header CRC 120 of 120)`: the checksums vouch for the output of a lossy coding (a WavPack hybrid file without its correction file).
  - `Verified: yes (the coded data matches the stored checksums; with correction file; block CRC-32 1 of 1, correction block CRC-32 1 of 1)`: the checksums vouch for the stream together with its correction file, a consistent pair.
- **JSON:** `verification` in the stream, after `protection`:
  - `isVerified`, written where it is not null;
  - `isLossy` and `isCorrected`, written where they are true;
  - `decoding`: `notRequested`, `noDecoder`, `notPossible`, `decoded`, `stopped` or `failed`;
  - `decodedSamples`, the samples per channel the decoder decoded;
  - `checksums`, each with `name`, `covers` (`header`, `codedData` or `decodedAudio`), `coversAllAudio`, `stored`, `checked` and `failed`.
- **CSV:** the `Is Verified` column, filled with `--verify` or `--measure`: `false` where a stream's verification is false, `true` where every audio stream's is true, empty otherwise. Without either it is empty for every file, so a folder export never mixes verdicts from coded data alone with empty ones.

### `--learn`

`encspect --learn` lists the background articles, and `encspect --learn mid-side-stereo` prints one as plain text: why a coding tool such as mid/side stereo or scfsi exists, how it works, what seeing it in a file means and where it is specified.

### `--only-format`

`--only-format mpeg-audio` (or `mp4`, `aac`, `ogg`, `musepack`, `wavpack`, `flac`, `monkeys-audio`, `tta`, `truehd`, `ac-3`, `asf`, `dts`, `dts-hd`, `matroska`, `wav`, `wave64`, `aiff`, several separated by commas) analyzes only files whose detected format starts with that name and skips the rest. Detection looks at the bytes, not the extension. A name that starts no known format is wrong usage, as is a missing list (`--only-format` followed by a file or folder).

- **Names:** the same as for `--as` (see below), so `ac3` is `ac-3`. A prefix several formats share (`a`) selects all of them. `dts` is the DTS parser's own name, so `--only-format dts` selects raw DTS files and not `.dtshd` files, which are `dts-hd`.

### `--as <format>`

`--as aac` skips format detection and analyzes every file as that format, for a file whose format detection does not find (a damaged one) or finds wrongly. The format is named like this, ignoring case, spaces, hyphens, underscores and apostrophes; one that fits no format, or several (`a`), is wrong usage, as is a missing name (`--as` followed by a file or folder).

- **The formats and the start of their names:** `mpeg-audio` (MPEG Audio; `mpeg` still works, as the start of the name), `mpeg-2 extension bitstream` (the second file of an MPEG-2 multichannel stream; its name is written further than `mpeg-2`), `mp4`, `aac`, `ogg`, `musepack`, `wavpack`, `flac`, `monkeys-audio`, `tta`, `truehd`, `ac-3` (also `ac3`), `asf`, `dts`, `dts-hd`, `matroska`, `wav`, `wave64`, `aiff`, `dcc-studio`.
- **Other names a format goes by:** `mp1`, `mp2`, `mp3` for MPEG Audio; `m4a`, `m4b`, `mov`, `3gp` for MP4; `adts`, `adif` for AAC; `eac3`, `ec3` for AC-3; `vorbis`, `opus`, `speex`, `spx`, `oga` for Ogg; `wma` for ASF; `mkv`, `mka`, `webm` for Matroska; `mpc` for Musepack; `wv` for WavPack; `ape` for Monkey's Audio; `thd`, `mlp`, `dolbytruehd` for TrueHD (`dolbytruehd` is "Dolby TrueHD", the name the stream's codec goes by, with its space dropped); `wave`, `rf64`, `bw64` for WAV; `w64` for Wave64; `aif`, `aifc` for AIFF. `dtshd` is the name of DTS-HD itself (ignoring the hyphen), so `--as dtshd` analyzes a file as a DTS-HD file, with its chunks; before the DTS-HD parser existed it meant DTS. `--as dts` reads the same file as a raw DTS stream.

- **Tags:** found as always; only the format parser changes. The forced format's declared size decides which signatures inside the data are no tags only where the format matches the data; otherwise the detected format's does, so forcing a format that is not there leaves the tags as detection finds them.
- **Report:** says it was forced and what detection would have chosen (see "Format detection" below), in the text tree, in JSON and in the `format.forced` finding. A CSV row does not mark it: `--as` applies to the whole run, so the command line says which files were forced.
- **With `--only-format`:** wrong usage. `--only-format` selects files by the format detection finds and `--as` skips detection, so the two cannot both say which files are meant.
- **Wrong format:** a format forced on a file that is none of it gives findings (leading junk, sync lost, invalid data), never a failed parser.

### `--version`

Prints `encspect <version>` and exits with 0, for example `encspect 0.5.5+4da770c4bc662c9524f4f219682b00c7634a48fc`.

- **Same string everywhere:** it is the `version` in a JSON report's `tool` object and the version the GUI's About window shows.
- **Commit suffix:** the part after `+` names the commit the build was made from, so a bug report identifies the exact source. A build without Git metadata has no suffix.
- **Alone:** with any other argument it is wrong usage.

### The coding class of a stream

Every stream states whether its coding is lossless, lossy or hybrid, a property of the coding and never of the audio's history ([the article](../src/Encspect.Host/Topics/coding-class.md), `encspect --learn coding-class`).

- **Text tree:** a line under the stream's first node, before `Verified`: `Coding: lossless coding`, `Coding: lossy coding`, `Coding: hybrid coding (lossless with its correction file)`, `Coding: hybrid coding (lossy without its correction file)` or `Coding: hybrid coding (lossy, no correction file written)`, with `Coding (stream 2): ...` for several streams. The evidence about the file's history stands beside it, one level in: `Processor: lossyWAV 1.4.2 (high)` where a processor claim is made and, with `--measure`, `Spectral Cutoff:` and `Low Bits Unused:` with the basis they were measured on, which then are not repeated among the measurements' lines (their sub-figures, such as `Low Bits Unused per Span`, stay under `Measured:`). A stream whose coding has no class has no `Coding:` line.
- **JSON:** `codingClass`, after `codec`.
- **CSV:** `Coding Class`, after `Codec`.
- **Where it comes from:** the parsers' codec names map to a class in one table (`CodingClasses` in `Encspect.Core.Abstractions`), applied by the host to a stream a parser left without one; `CodingClassFixtureTests` holds every golden stream to it.
- **The classes:**
  - lossless: linear and floating-point PCM, FLAC, Apple Lossless, Monkey's Audio, TTA, TAK (also its lossyWAV codec), OptimFROG where every whole data block shows the pattern of a lossless file, WavPack lossless, TrueHD and MLP, WMA Lossless, DTS-HD Master Audio, MPEG-4 ALS and DST;
  - lossy: A-law and mu-law (ITU-T G.711 rounds 13- or 14-bit samples to 8 bits), the ADPCM codings, MACE and ACE, GSM and the other speech codings, MPEG audio, AAC in all its object types, AC-3 and E-AC-3, DTS (core, ES, 96/24, Express) and DTS-HD High Resolution Audio, Vorbis, Opus, Speex, Musepack, WMA 1, 2, Professional and Voice, ATRAC, and the legacy lossy mode of WavPack 1 to 3 (`WavPack lossy`, which has no correction file);
  - hybrid: WavPack 4 and 5 and version 3 hybrid files (`WavPack hybrid`), and OptimFROG files that make the DualStream lossy-part claim. A pair is lossless with its consistent correction file and lossy without it ("The correction file of a stream"), which `StreamVerification.IsLossy` follows for the audio its checksums vouch for;
  - none: an unlisted coding (`Other`), a `WavPack lossy` stream of version 4 or 5 (an extra bitstream is missing), an OptimFROG file whose data blocks mix the patterns or has no whole one, a DTS-HD track that no parser reads, encrypted audio, streams that are not audio, correction files, and MPEG-4 SLS, whose enhancement layer can be cut short of lossless, so the class is not in the stream alone.
- **lossyWAV:** a file it processed keeps the class of its coding, with the processor claim beside it.

### Stated gain and loudness

What a file states about its gain or loudness is listed per stream, under one name and unit for every format, apart from what is measured ([design](design/stated-gain.md); [the article](../src/Encspect.Host/Topics/stated-gain-and-loudness.md)). Nothing is applied but Opus's output gain (RFC 7845), nothing is compared, and contradicting values are all listed.

- **Read so far:** the fields of the LAME tag, Musepack's header and ReplayGain packet, WAV's `bext` chunk, AC-3's and E-AC-3's and DTS's dialogue normalization, AAC's program reference level and loudnessInfoSet, Dolby TrueHD's dialogue normalization per presentation, AC-3's and E-AC-3's EMDF loudness data, Opus's output gain, MP4's `ludt` box, and in tags ReplayGain (APEv2, Vorbis comments, ID3v2 `TXXX` and MP4's freeform items), the peak of iTunNORM, Opus's `R128_TRACK_GAIN` and `R128_ALBUM_GAIN` and the master volume of ID3v2's `RVA2`, Matroska's ReplayGain and `EBU_R128_*` SimpleTags, and ASF's `replaygain_*` attributes.
- **Text tree:** a block under the stream's first node, before `Measured:`, printed with and without `--measure`, headed `Stated: what the file says about its gain and loudness, not checked here` (`Stated (stream 2): ...` for several streams): one line per value, such as `Track Gain: -6.00 dB (Radio Replay Gain, LAME tag; reference 89 dB SPL)`, with `applied by the decoder` for Opus's output gain. `--explain` adds each value's description and article.
- **Order and limits:** the stream's own fields before the file-level ones, each group by the offset of the field; at most 256 values of a stream, and `Left Out: N more entries` (JSON `statedLevelsOmitted`) where there are more.
- **Values left out:** a value the format gives no meaning (a reserved code, a zero that means none) or one a finding reports as out of range has no entry.
- **JSON:** `statedLevels` in the stream, after `verification` and `correction` and before `measurements`: `quantity` (`gain`, `integratedLoudness`, `anchorLoudness`, `speechGatedLoudness`, `loudnessRange`, `maximumLoudnessRange`, `maximumMomentaryLoudness`, `maximumShortTermLoudness`, `dialogueLevel`, `programReferenceLevel`, `samplePeak`, `truePeak` or `peak`), `scope` (`track`, `album`, `twoChannelPresentation`, `sixChannelPresentation`, `eightChannelPresentation`, `sixteenChannelPresentation` or null), `value` (or `lowest` and `highest` where the stream states several), `unit`, `reference` (`{value, unit}` or null), `field`, `carrier`, `isFileLevel`, `isApplied`, `path` (the node the value is read from), and, for MPEG-D DRC values and those of `ludt`, `drcSetId`, `downmixId`, `eqSetId`, `measurementSystem` and `reliability`; `--explain` adds `description` and `topic`. Values are exact hundredths. A field is added and none changes meaning, so `schemaVersion` stays 1.
- **CSV:** `Stated Levels` (the number of values), `Stated Track Gain (dB)`, `Stated Album Gain (dB)`, `Stated Gain Reference`, `Stated Peak (dBFS)`, `Stated Maximum True Peak Level (dBTP)`, `Stated Integrated Loudness (LUFS)`, `Stated Loudness Range (LU)` and `Stated Dialogue Level (dBFS)` (only levels stated in dBFS go there; a level stated in another unit, as Dolby TrueHD's in LUFS per presentation, is in the report's list, not in this column), before `Sample Peak (dBFS)`, from the first audio stream: the first value of each kind in record order that is not the album's (the album's where there is no other), of DRC set 0, downmix 0 and EQ set 0; the album gain only where its carrier, kind (ReplayGain, R128, RVA2) and reference level are the track gain's, and the reference is that of the track gain (the album's where there is no track gain); a value that varies over the stream is empty, and a gain that is applied or has no scope fills no gain column.
- **Exit codes:** unchanged.

### The correction file of a stream

A stream that may have a correction file (a WavPack hybrid `.wv` and an OptimFROG DualStream `.ofs` that makes the lossy-part claim) says how it stands with it, the same way for every format.

- **Text tree:** a line under the stream, after `Verified`: `Correction file: consistent (x.ofc), lossless with its correction file`, `inconsistent (x.ofc: 3 correction blocks missing), lossy without its correction file`, `missing (x.ofc), lossy without its correction file`, `none written`, or `unchecked (no folder to look in: the input is a stream), lossy without its correction file`. After the file's report comes the correction file's own (`x.ofc (correction file)`), with its tree and findings, offsets those of its own file.
- **JSON:** `correction` in the stream, after `verification`: `status` (`consistent`, `inconsistent`, `missing`, `notWritten` or `unchecked`), `source`, `basis` (`structure`, or `decodedAudio` for WavPack 3, whose pair is `unchecked` until it is decoded), `problems` (each a `kind`: `notCorrectionData`, `streamDiffers`, `blocksMissing`, `blocksUnmatched`, `checksumsFail` or `cut`; a `count`; the `offset` and `length` of the main tree's node it concerns) and `reason`. `companions` at the end of the report lists each correction file as a report of its own: `role` (`correction`) and the fields of a report. `isCorrectionFile` is true in the stream of a correction file. Fields are added, so the schema version stays 1.
- **CSV:** `Correction File`, the first audio stream's status (the JSON word), after `Lossy Part Confidence`, beside the claim a consistent pair confirms; empty for a stream without a correction file to speak of.
- **Findings:** `correction.missing` (Info), `correction.inconsistent` (Warning, once for each kind of problem), `correction.unchecked` (Info: not looked for, with the reason) and `correction.unreadable` (Warning: the file exists and cannot be read). They point at the main file's nodes. A consistent pair and `none written` raise none.

### The extension bitstream of a stream

An MPEG-1 Layer II stream with MPEG-2 multichannel data may have an extension bitstream, `x.ext` beside `x.mp2` ([mpeg-audio.md](formats/mpeg-audio.md#layer-ii-audio-data-and-multichannel)). It is found and reported as a correction file is, with its own words.

- **Text tree:** a line under the stream, `Extension bitstream: consistent (x.ext)`, `inconsistent (x.ext: 2 extension frames missing)`, `missing (x.ext)` or `unchecked` with the reason; after the file's report the extension file's own.
- **JSON:** `extension` in the stream: `status` (`consistent`, `inconsistent`, `missing` or `unchecked`), `source`, `isUsed`, `problems` (each a `kind`, a `count` and the `offset` and `length` of the main tree's node) and `reason`; its entry in `companions` has the role `extension`.
- **CSV:** `Extension Bitstream`, next to `Correction File`; empty for a stream that announces none.

### `--fail-on info|warning|error`

Makes the exit code 1 when a finding of that severity or worse turns up, those of a correction file in a pair included.

## Format detection

The host picks the format from the evidence each parser finds: its class, where the matched structure starts, and how many consistent and checksum-verified frames it found (see [Format detection](architecture.md#format-detection)). Two things show in the report when detection is not the whole story, and only then:

- **Also matches:** other formats whose evidence is real, not a stray header-like match: the chosen format's class, or, above class 30, a frame that passes a checksum or a chain of eight frames or more. A format whose data lies inside a container's declared data (AC-3 frames in an MP4 file) is the container's payload and not listed.
- **Forced:** the analysis ran the format `--as` named.

The text tree ends with a "Format detection:" section:

```
Format detection:
  Analyzed as AAC as requested; detection would take MPEG Audio.
  Also matches: MPEG Audio (class 90, starting at 0x0, 16 consistent units, 0 checksum-verified)
```

Findings: `format.forced` (info) for a forced analysis, and `format.ambiguous` (info) when two formats match with exactly the same evidence, in which case the one the host lists first is taken. An unrecognized file may carry `format.weak-candidate` (info): a format's sniff found a chain it distrusts, which is too little to take the file for that format, and the finding names its offset and frame count.

## JSON reports

A JSON report (schema version 1) is an object:

```json
{
  "schemaVersion": 1,
  "tool": { "name": "encspect", "version": "0.5.5+…" },
  "source": "song.mp3",
  "root": { "name": "File", "value": "MPEG Audio", "offset": 0, "length": 4096, "children": [
    { "name": "MPEG Audio", "kind": "Stream", "value": 10, "unit": "frames", "offset": 0, "length": 4096, "children": [ … ] } ] },
  "streams": [
    { "nodes": [[0]], "codec": "MPEG-1 Layer III", "sampleRate": 44100, "channels": 2, "channelMode": "Joint stereo",
      "channelLayout": ["front left", "front right"], "channelLayoutName": "stereo", "samples": 11520, "duration": 0.26122448979591836, "averageBitrate": 138.97, "isVbr": true, "encoder": "LAME 3.100", "encoderConfidence": "High", "writer": "FFmpeg (Lavf60.16.100)", "writerConfidence": "Low",
      "series": [ { "name": "Bitrate", "unit": "kbps", "axis": "frameOffset", "x": [0, 417, …], "values": [128, 160, …] } ] } ],
  "findings": [
    { "severity": "Warning", "code": "mpeg-audio.crc-mismatch", "message": "2 frames fail the CRC check, …", "offset": 421, "length": 2, "path": [0, 4, 1], "count": 2 } ]
}
```

- **Nodes** have:
  - `name`;
  - `kind`, unless the node is a plain detail (`Tag`, `Stream`, `Frame`, `SideInfo`, `Statistics` or `FrameExtension`);
  - `value`, as a JSON string, number or boolean, with its `unit` where it has one (`"value": 128, "unit": "kbps"`). A CRC or flags field is a number too;
  - `offset` and `length`;
  - `bitOffset` and `bitLength` for a bit field;
  - `ranges` for a node whose bytes are not contiguous (`"ranges": [{ "offset": 26, "length": 2 }, { "offset": 64, "length": 2 }]`), with `offset` and `length` covering them from the first to the last;
  - `children`.
- **Streams** are the audio streams as the format defines them; an MPEG stream continues across a tag embedded in it and ends where the version, layer or sample rate changes.
  - An mp3PRO stream (MPEG audio whose elements pass the evidence test and whose first frame does not gate it, [mpeg-audio.md](formats/mpeg-audio.md#mp3pro-elements)) states the sample rate and the samples of an mp3PRO decoder's output, twice the core's rate and 1,152 samples per frame, in the summary, the JSON and the CSV; the core's rate is the statistic "Core Sample Rate". A stream the parser decodes as MPEG audio keeps the core's rate.
  - `nodes` are the paths of the nodes that hold the stream.
  - `codingClass` follows `codec`: `lossless`, `lossy` or `hybrid` (see "The coding class of a stream"); left out for a stream whose coding has no class.
  - `duration` is in seconds and `averageBitrate` in kbps.
  - `playbackGroup` is present on streams that play at the same time (the tracks of an MP4 movie or of a Matroska Segment, the streams of one link of an Ogg chain, the streams of one ASF file, the independent substreams of an E-AC-3 file or track); streams with the same number are one presentation, and a summary counts the longest of them once (a movie with one audio track has a group of one). Streams without it, and streams of different groups, follow one another and add up.
    - An MP4 or Matroska track whose codec parser reports several streams that play together (E-AC-3 independent substreams) gives all of them its movie's or Segment's group. Several streams of a track that follow one another (a configuration change) are not grouped: no one number says that they follow each other beside the other tracks.
    - An ASF file's streams are interleaved in one Data Object and play at the same time, or are bitrate alternatives of which one plays: either way the longest counts once.
  - `encoder` and `encoderConfidence` name the software that turned the audio into the stream; `writer` and `writerConfidence` the software that put it into the file (the muxer, the container writer, a tagger). They are resolved apart, each from its own evidence, and either is left out where nothing names one. A writer that differs from the encoder is not a conflict. `encoder` holds what the stream and the tags that name an encoder show (a TSSE frame, a BUILDVER chunk, ffmpeg's `Lavc…` ID); `writer` holds what the container's layout and the tags that name a writer show (ASF attributes, MP4's ©too and ©swr, an APEv2 Encoder item, ffmpeg's `Lavf…` text).
  - `processor` and `processorConfidence` name software that changed the audio before it was encoded (lossyWAV, from the text it writes into a `fact` chunk with high confidence, or without a version and with low confidence from the counts of wasted bits of FLAC and WavPack); they are resolved apart from the encoder and the writer, and left out where nothing names one. The schema version stays 1.
  - `claims` lists the claims the analysis makes about the stream from evidence of different strength, each `{kind, value, confidence, evidence}` and left out where there are none. The only kind so far is `lossy-part` (value `DualStream`): the stream looks like the lossy part of an OptimFROG DualStream, from the reserved bytes of the data blocks (`Low`), raised to `Medium` when the file name ends in `.ofs`; the evidence names each signal. It is a claim, not a finding, and the verification does not change with it. The field is new and optional; the schema version stays 1.
  - `channelLayout` lists the speaker each channel feeds, in the stream's channel order as its format defines it. A channel without a speaker position, such as either program of dual channel, is `"discrete"`.
  - `channelLayoutName` is the layout's common name where it has one: `mono`, `stereo`, `quadraphonic`, `5.1`, `7.1`, `22.2` and others.
  - `hasObjectAudio` is `true` for a stream whose data carry object audio that was parsed (E-AC-3 with joint object coding); DTS:X is reported through the profile and the `HasDtsX` statistics, not through this flag, and `jocObjectCount` is the number of objects its JOC payload reconstructs (joc_num_objects, not the OAMD object_count); both are left out otherwise.
  - `kind` is `Video` or `Other` for a stream that is not audio (an ASF video stream that is protected, reported so that its protection is not lost), which then has no `sampleRate`, `channels`, `samples` or `isVbr`; it is left out for audio. The summary and the CSV take the codec, sample rate, channel mode, duration and samples from the audio streams only (empty where there is none), and the protection from all streams.
  - A track counts as encrypted unless its key information says no sample is protected and nothing in the file says otherwise; Encspect does not prove sample by sample that encrypted tracks are partly clear.
  - `isProtected` is `true` for a stream that its container protects, with `protection` (both are left out otherwise): `scheme` names it ("Common Encryption, AES-CTR (cenc)", "iTunes protection (drms)", "Microsoft Digital Rights Manager version 1"), `isEncrypted` says whether its samples are encrypted, so that the analyzer read no frames of them (false only where the key information says that no sample is protected and nothing in the file says otherwise), and `systems` lists the DRM systems the file names, from the DASH-IF registry for MP4's pssh boxes and from the specification for ASF's Advanced Content Encryption Object; a system the tables do not list is its ID, in lower case as the registry writes it (`ProtectionSystems.Text`), in both formats. Nothing is decrypted, and no key or license is read.
  - `verification` is written for a stream of a coding that stores checksums (see "The verification of a stream"); the schema version stays 1, since it adds a field.
  - `multilingualChannels` counts the MPEG-2 multilingual channels a stream carries besides its layout.
  - `lostSamples`, after `samples`, is the samples per channel that the units counted in `samples` declare and the parser could not show to be whole (units cut by the end of the data, units that break the syntax, units that cannot be read until the next sync point); it is written only above 0, so an absent field reads as 0, and the schema version stays 1 since it adds a field. It is the parser's figure, apart from `measurements.lostSamples`, which counts the positions between the first and the last coded sample that no decoded block covers (see the topic "Samples and lost samples").
  - `series` are numbers for graphs, per frame (`axis` `frameOffset`, `x` the frame's byte offset) and per second of audio (`seconds`, `x` the start of each second). MPEG gives the bitrate and, for Layer III, the bit reservoir fill, both ways, the coded bandwidth of Layers I and II in Hz and, for streams of two channels, the channel bit share in percent (the first channel's share of the frame's audio bits). A series that belongs to a shared concept also has `concept`.
  - `quantity` names the quantity a numeric series shows, such as `Bitrate`, where the series of one stream that show it in other forms (per frame, per second of audio) carry the same text; the GUI offers them as one entry with the forms to choose from. It is left out where a series stands alone. MPEG sets it on the bitrate (`Bitrate`), the bit reservoir fill (`Reservoir Fill`), the coded bandwidth and the channel bit share.
  - `frameRuns` marks a series over frames whose points are runs of frames instead of single frames, written after `declaredRange` and only where the parser sets it: `firstFrames` has the number of the frame each point's run starts at (counted from 1, in the numbering of the stream's frame nodes; past the limit of recorded frames, whose frames have no node, it is the count of frames), `frameCount` the stream's frames and `samples`, where given, the samples per channel each run codes (a front end places a time in the stream by them). A run ends where the next begins, the last at the stream's last frame, and frames before the first run belong to it for a front end; a front end names, rings, marks and finds a frame by the run that holds it. TrueHD and MLP set it on the bitrate: a run closes after 16 access units, at a change of the sampling rate, and access units without a major sync that follow damage lie in the run before them, so runs differ in size.
  - `declaredRange` is the range the series' format defines for its values, in the series' `unit`, written after `quantity` and only where the parser sets one; a front end can shade by it so that a color means the same in every file of that kind. It has one of two shapes:
    - `{"steps": [32, 40, 48, ...]}`: the steps the format allows, strictly ascending, such as the bitrate table of an MPEG version and layer.
    - `{"minimum": 0, "maximum": 100}`: a fixed minimum and maximum, such as a percentage.
  - MPEG sets it on `Bitrate` (not on a free-format stream, whose computed bitrates fall between the steps) and on both forms of `Channel Bit Share`. The text report does not print it. A field was added, so the schema version stays 1.
  - `concept` is `stereoCoding`, `blockSwitching`, `codedBandwidth`, `bitDistribution` or `prediction` (the predictor a lossless coder chooses per frame or block), on a numeric series or a category series, and is left out where a series has none. Front ends group graphs by it, never by name.
  - `categorySeries` holds the category of each value of each unit (a frame, packet or block) of the stream, for graphs and for the summary over the stream. It is left out when the stream has none, and a field was added, so the schema version stays 1. Each entry has:
    - `name`, the name of the tally node it is anchored to, and `valueLabel`, what one value is (`granule and channel`);
    - `valuesPerUnit` and `valueNames` for a unit of a fixed number of values (`granule 1, channel 1`, …); a variable layout writes `valueCounts`, the number of values of each unit as runs of `[count, units]`; a fixed layout of one value writes neither, and one value per unit is meant;
    - `categories`, each with its `name` and `count` (weighted, and including values past the caps), and `isReserved` where the category marks a value the specification does not allow; with `--explain` also `description` and `topic`, as the series itself has;
    - `total`, the sum of the counts, and `uncodedValues` where values with a category past 254 of a unit or 2^24 of the series were counted without a code;
    - `xSeries`, the name of the per-frame series whose `x` the units share, or `x` with the byte offset of each unit where they share none (a grouping has its source's);
    - `runs`, the codes as runs of `[code, length]`, value by value within each unit and unit by unit, `null` for a value without a category; the codes index `categories`. A steady stream is a few runs. `weights` gives runs of weights where a value stands for more than one;
    - `seconds`, the first unit of each interval of audio time (the starts are the `x` of the stream's per-second series), absent without one;
    - for a grouping of another series (long, start and stop blocks as "long"), `groupOf`, the name of its source, and `map`, the category of the group for each source category, and no runs.

    ```json
    "categorySeries": [ { "name": "Block Usage", "concept": "blockSwitching", "valueLabel": "granule and channel", "valuesPerUnit": 4,
      "valueNames": ["granule 1, channel 1", "granule 1, channel 2", "granule 2, channel 1", "granule 2, channel 2"],
      "categories": [ { "name": "Long", "count": 432 }, { "name": "Start", "count": 12 }, { "name": "Short", "count": 24 }, { "name": "Mixed", "count": 0 }, { "name": "Stop", "count": 12 }, { "name": "Reserved", "count": 0 } ],
      "total": 480, "xSeries": "Bitrate", "runs": [[0, 198], [1, 2], [2, 4], [4, 2], [0, 76], …], "seconds": [0, 40, 80] } ]
    ```
- **Detection:** `detection`, present only when other formats also match or the analysis was forced, has:
  - `format`, the format that ran, and `evidence` for it (`class`, `offset`, `frames`, `verifiedFrames` and, where the parser gives one, `note`);
  - `isForced`, and with it `detected`, the format detection would have chosen (null if it finds none);
  - `alternatives`, a list of `format` and `evidence`.
- **Findings:** `path` is the child indexes from the root to the node a finding points to. `count` is the number of cases it stands for, since findings of one kind are reported once per stream.
- **Depth:** trees are written down to 64 levels below the root. Deeper children are left out, which JSON marks with `"hasOmittedChildren": true` on the node and the text tree with a line. No parser nests that deep today; a damaged container could.
- **Schema version:** `schemaVersion` changes when a field changes meaning or type or goes away, not when one is added.

## Shares over time

A category series that has a time index and an anchor in the tree prints, after its anchor node and its children and at the anchor's depth, one line for each category that occurs, in the series' category order: the category's share of the values in each interval of audio time, in percent rounded half to even to 0.1, as the tallies round, and `-` for an interval without values.

The lines follow the anchor and its entries (the tally's own lines, not shown here):

```
      Block Usage: 480 granules
      Long Share Over Time: 100,90,80
      Start Share Over Time: 0,2.5,5
      Short Share Over Time: 0,5,10
      Stop Share Over Time: 0,2.5,5
```

- **Cost:** each interval is counted once for all categories, so the lines cost a pass over the values however many categories there are.
- **Several streams** anchored to one node label their lines with the stream's number (`Long Share Over Time (stream 2)`).
- **`--offsets`** adds the anchor's location to each line, **`--hide statistics`** hides the lines with their anchor, and **`--explain`** adds each category's description.
- **The per-frame codes** are not printed, as per-frame numeric series are not; the JSON has them.
- **CSV** has no category columns.

## CSV rows

The CSV row of a file has:

- its format and the number of streams;
- the first audio stream's codec and, in the column after it, its coding class (`Coding Class`: `lossless`, `lossy` or `hybrid`, empty where it has none);
- the duration and samples of the audio streams together, where streams that play at the same time (a playback group: the tracks of a movie or a Matroska Segment, the streams of one Ogg chain link, the streams of one ASF file, the independent substreams of an E-AC-3 file or track) count the longest once;
- their average bitrate, weighted by duration;
- the first audio stream's sample rate, channel mode and channel layout (`5.1 (front left, front right, front center, back left, back right, LFE)`, or only the speakers where the layout has no common name);
- the first encoder named by an audio stream and its confidence (`Encoder`, `Encoder Confidence`), and the first writer named by any stream and its confidence (a fact about the file) (`Writer`, `Writer Confidence`, the two columns after the encoder's), and the first processor named by any stream and its confidence (`Processor`, `Processor Confidence`, the two after the writer's), and what the first stream with a claim of being the lossy part of a pair is the lossy part of and the confidence in it (`Lossy Part`, `Lossy Part Confidence`, the two after the processor's: `DualStream`, `Low`, `Medium` or `High`), and `Correction File`, the first audio stream's pairing status with its correction file, after the claim's columns (`consistent`, `inconsistent`, `missing`, `notWritten` or `unchecked`; empty for a stream without the concept);
- the tags, including those a container holds in its chunks;
- the number of errors, warnings and infos;
- `Has Object Audio`, `true` or `false` for a file with a stream (empty without one), and `JOC Object Count`, the most objects a stream's joint object coding reconstructs, empty where it is not known;
- `Is Protected`, `true` if any stream is protected and `false` otherwise (empty for a file without a stream), `Protection Scheme`, the schemes of the protected streams, and `DRM Systems`, the systems their files name; several are separated by `; `; then `Is Verified` (see `--verify`);
- `Spectral Cutoff (Hz)`, `Spectral Bandwidth (Hz)`, `Nyquist Edge Rate (Hz)`, `Spectral Slope (dB/kHz)`, `Partial Cutoff (Hz)`, `Side Cutoff (Hz)`, `Inter-Channel Coherence From (Hz)`, `Replicated Bands From (Hz)` and `Spectral Holes (%)` (see `--measure`), empty without the figure, and `Sample Peak (dBFS)` (the highest over the channels of the first audio stream; empty without `--measure` and for silence), `Maximum True Peak Level (dBTP)`, `Integrated Loudness (LUFS)` and `Loudness Range (LU)` (of the first audio stream; empty without `--measure`, and where the stream has no figure).
- the stated columns, from `Stated Levels` to `Stated Dialogue Level (dBFS)`, before `Sample Peak (dBFS)` (see "Stated gain and loudness"); for a stream that states nothing `Stated Levels` is 0 and the others are empty.
- `Lost Samples`, after `Samples`: the lost samples (see the stream's `lostSamples`) of the streams the `Samples` column adds, 0 where there are none, empty where `Samples` is.
- `Clipping Runs`, after `Maximum True Peak Level (dBTP)`, and `Digital Silence Stretches`, after `Loudness Range (LU)`: the runs of 3 or more samples at the extremes of the bits in use and the stretches of zero frames of 10 ms or more of the first audio stream (see `--measure`); empty without `--measure`, and the stretches for a stream that states no sample rate.
- `Changes of Low Bits Unused` and `Grid of the Changes (samples)`, after `Digital Silence Stretches`: the changes between spans of the first audio stream and the grid they fall on (see `--measure`); empty without `--measure`, for a stream that is not integer, and for the grid where none is found.

## Exit codes

| Code | Meaning |
|---|---|
| 0 | Success |
| 1 | Findings, as `--fail-on` says |
| 2 | Wrong usage |
| 3 | A file or folder could not be read, or is not a regular file |
| 4 | The output could not be written, as on a full disk; the run stops there |

- A closed pipe, as with `| head`, is not an error.
- A parser that fails on a file (a bug, not damage in the file) leaves an error finding `parse.failed` in that file's report, and the run goes on.
- A file or folder that cannot be read, and anything that is not a regular file, still gets a report with one error finding (`file.unreadable`, `folder.unreadable` or `file.not-regular`), so JSON, NDJSON and CSV list every input. A line goes to stderr too.
