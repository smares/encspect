# mp3HD: the study and the decoder's design

**Status:** two parts, both written on 2026-12-24 by Claude agents (Opus).

- **The design** ([below](#the-decoder-design)) of the decoder that the lead put into 0.6 on 2026-12-24. Nothing of it is built; the [decisions](#decisions-for-the-lead) are open.
- **The study** ([after it](#the-study)) that came first and asked whether the lossless part can be decoded. Its first answer, "named and sized", is built. Its findings on sources, patents and license stand as written; where later work settled a question, the text says so.

mp3HD is Thomson's (later Technicolor's) and Fraunhofer's lossless extension of MP3, released in March 2009: an ordinary MP3 stream, and the data that restores the original samples in an ID3v2 frame.

## The decoder: design

### Basis

- **The clean-room description:** a description of the bit stream and the arithmetic, in words, formulas and number tables, without code. The project splits the work ([CLAUDE.md](../../CLAUDE.md), "Architecture rules"): the agent that wrote the description writes no analyzer code, and this design and the implementation rest on the description alone. It is kept privately. It is not a published specification, and none was found ([Public sources](#public-sources)); what its author worked from is recorded with it, and how the public documents state that is [decision 1](#decisions-for-the-lead).
- **What the description was checked against:** Fraunhofer's decoder 1.5.0, by its output:
  - Encspect's three fixtures and 81 further encodes of synthetic signals, 78 of them equal to their source in every sample (the encoder itself cut the other 3 short: heavily clipped signals at the lowest bitrate);
  - more than 200 crafted streams, and about 150 files with changed header fields or damage.
- **What this design checked itself,** with a script written from the description, on the three fixtures: the header, the table and the entropy code. Every frame that has a table entry ends on the byte the table states, and the last frame ends on the last byte of the data.
- **MP3 itself:** ISO/IEC 11172-3, as Encspect's parser implements it.

"The description" below means this document. Its arithmetic is not repeated here: an implementer works from it, and the fields become public with the code and [mpeg-audio.md](../formats/mpeg-audio.md).

### Terms

- **Core:** the MP3 frames. **Lines:** the 576 frequency values of a granule and channel, as integers of a defined dequantizer.
- **Lossless frame:** two granules of coded residual, the counterpart of one MP3 frame. The first MP3 audio frame has none.
- **Frame access table:** an optional list of the sizes of the lossless frames and, optionally, of the MP3 frames.
- **Check:** the short checksum that ends each granule of a lossless frame.

### How a frame is decoded

1. The core's side information, scalefactors and Huffman values are read, and dequantized and joint stereo decoded in fixed point: the lines.
2. The lines of the present and the four earlier granules are mapped to an MDCT over the whole band and rounded.
3. The residual, coded with an adaptive Golomb code, is added.
4. An inverse integer MDCT gives 576 samples a channel. Its overlap is one granule.

Two properties carry the design:

- **Every rounding is normative,** and everything is integer arithmetic of 32 and 64 bits, so the result is the same on every platform.
- **The memory is short.** A granule's lines reach six granules of output, a residual two. No state runs on without an end, so output after damage is exact again after a known span.

### 1. Where the code lives and how the parts meet

#### The route from the tag

The lossless data lie in the ID3v2 tag, which the host reads before it calls the MPEG audio parser. A parser must not reach into a tag's tree, so the tag offers the data as tags already offer encoder and gapless claims.

- **`TagPayload` (new, `Core.Abstractions`):** `Id` ("XHD3"), `Node` (the frame's "Lossless Data" node), `Length`, `Read(position, buffer)`, `RangesOf(position, length)` for nodes, and `Refusal`, a text where the bytes cannot be read (compressed or encrypted frame).
- **`TagProbe.Payloads`:** the ID3v2 parser fills it for `XHD3`. The frame stays bytes on disk, read in blocks.
- **`ParseContext.TagPayloads`:** the host passes the payloads of the leading tags, in file order.
- **Unsynchronization** (a whole ID3v2.3 tag, or one ID3v2.4 frame) is undone while reading, with one checkpoint every 64 KiB so that a position is found without rereading. A tag editor may apply it to a file the encoder wrote without it.
- **Rejected:**
  - `ParseStream` with a codec of its own for the payload: the payload can only be read together with the MP3 frames (the channel count and the lines come from there).
  - Joining the two in the host: the host would need to know the format. Its present `Mp3Hd` class shrinks to the one case no parser sees, `mp3hd.unexpected-stream`.

#### Parser code

In `src/Encspect.Formats.MpegAudio/Mp3Hd`, and `MpegAudioParser.Mp3Hd.cs` for the feed and the report:

| Part | Does |
| --- | --- |
| Header, layer and table reader | the fields, the variants refused, the extra layers |
| Bit reader | the data's own bit stuffing, which keeps an MP3 sync word out of them |
| Residual reader | the adaptive Golomb code |
| Line values | the fixed-point dequantizer and joint stereo |
| Plan | which lossless frame goes with which MP3 frame, and whether the data belong to the stream |

- **The parser reads all residuals and compares all checks in every analysis,** as FLAC's parser walks its residuals. The check is a sum of lines and residual before any transform, so it covers coded values and is the parser's to compare. That puts the dequantizer and joint stereo in parser code, not in the decoder ([decision 6](#decisions-for-the-lead)). Gain: whether the data belong to the MP3 frames is known without `--measure`, and the report does not depend on it.
- **Shared with the MP3 parser:** `MpegHeader`, the reservoir's main data placement, `Layer3Syntax` (side information, scalefactors, Huffman values, band widths) through `Layer3Walker`. The walker gives one more fact per granule and channel: how many lines were coded, by the description's rule. That rule drops the last quadruple when a granule runs past its length, where the walker reads on. The MPEG decoder's behavior does not change.
- **Not shared:** the dequantizer and joint stereo of `Layer3Kernels`. They are floating point, and their bounds for intensity stereo differ in cases the description lists. A second, integer version is needed; merging the two would endanger both.

#### Decoder

- **`Encspect.Formats.MpegAudio.Decoding.Lossless`,** codec ID `mp3hd`: the mapping, the inverse integer MDCT and the output. The namespace is the one [CLAUDE.md](../../CLAUDE.md) sets aside for a lossless decoder in a lossy project, so `Vector<T>` is allowed.
- **It reads no bits.** The lent buffers hold, per channel and granule, the lines, the residual after the stereo step, the block type and the number of coded lines. `DecodingBoundaryTests` covers the direction parser to decoder as for every format.
- **The unit** is one MP3 frame with its lossless frame: `CodedFrame.Bytes` is the MP3 frame, `CodedFrame.Correction` the lossless frame, as for a WavPack pair. So the work allowance counts both, with no new contract. The last lossless frames have no MP3 frame (see [the length](#the-length)); there `Bytes` is the lossless frame and `Node` names it.
- **Emphasis** is not undone: the output is the encoder's input, whatever the MP3 header says.

#### Nodes

- Under "Lossless Data" in the tag's tree: "Header" with its fields, "Lossless Layer" with "Header", "Frame Access Table" and the "Lossless Frame" nodes, and one node for each extra layer. Offsets are those of the tag's bytes.
- A lossless frame shows, per granule, the stereo coding and the stored check, and its size. The frames are built when asked for (`BlockedChildren`); the table shows its counts and widths, not one node per entry.
- The MP3 frames' tree stays as it is. The header frame gains the text and the frame ID that the encoder writes after its Xing fields.

#### Deciding to decode

The parser decides once the whole stream is read, and feeds the decoder afterwards from its frame records, as it does for streams that may be mp3PRO. With `--measure` the coded values are therefore read twice. The stream is mp3HD where all of these hold:

- it is MPEG-1 Layer III and the first stream after the tag;
- the header has the signature, a version and flags the description covers, and the lossless layer has its own signature;
- of the checks compared, more than half hold. Granules whose lines and residual are all zero do not count, since their checks hold beside any silent MP3. Where none is left to count, each lossless frame must end where the table says.

The first frames alone are not enough: many recordings start with silence. Sizes decide nothing: a tool may rewrite the frames at other bitrates, which leaves the lines and the restored samples as they were. Otherwise the stream is reported and decoded as MP3, as today, with a finding that says why.

### 2. What the report shows

**One stream,** as for the two precedents:

| | Lossy part | Extension | Report |
| --- | --- | --- | --- |
| DTS-HD Master Audio | core frame | XLL, same file | one stream with the extension's name, rate and bit depth, lossless; the core's figures as "Core ..." |
| WavPack hybrid | `.wv` | `.wvc` | one stream; lossless where the pair is consistent; decoding and measurements use the lossless audio |
| **mp3HD** | MP3 frames | `XHD3` | one stream; as below |

| Field | Value |
| --- | --- |
| Codec | "mp3HD"; the format stays "MPEG Audio" |
| Coding class | lossless (a property of the coding; the data are in the same file, so not hybrid) |
| Bits per sample | 16. No field states it: the format as described has no other depth |
| Samples, duration | the original's count from the header |
| Average bitrate | MP3 frames and lossless layer together |
| "Core Bitrate", "Lossless Bitrate" | the two parts |
| "Compression Ratio" | the average bitrate over the PCM bitrate |
| Other Layer III figures | unchanged, under a "Core" node, whose description says they are the MP3 frames' |

- **Not two streams.** A second stream would need a rule everywhere for which of them is the file's audio, and DTS-HD already answered that.
- **`--measure` measures the restored samples** ([decision 2](#decisions-for-the-lead)). They are what the coding stands for, as with a WavPack pair. The MP3 part alone is measured where the lossless data are missing or do not belong.
- **The name changes with the decoder,** in step 3. Until then the stream stays "MPEG-1 Layer III" and lossy, so that no release loses the MP3's measurements.

#### The length

- The first 961 samples of the output are the transforms' delay. Then follow the original's samples, then padding.
- The parser states the range with `IDecodeSession.Trim`: from 961, plus the start offset where the header has one, for the original's count less that offset. So "Samples" is the original's count, with "Coded Samples" beside it.
- The MP3's own delay (1,201 samples in the fixtures' Original File Length block) stays among the MP3 figures. It describes what an MP3 decoder gives, and trims nothing here.
- The core ends before the restored signal does. The last lossless frames are decoded with lines of zero, and the last one may hold only one granule.
- A count larger than the frames can give is `mp3hd.size-mismatch`, and "Samples" is what the frames give. A count of 0 beside coded frames is the same finding.

### 3. What "verified" may claim

- **What a check covers:** the low 4 to 12 bits of one sum over the granule's lines and residuals. A random change passes one check in 16 to one in 4,096. Large lines are often multiples of a power of two, so a changed gain can pass more often. The mapping, the transform and the samples are not covered.
- **What the format lacks:** a checksum of the samples or of the whole file. One optional header field may be a checksum of the MP3 data; the encoder leaves it out in every file seen, and how to compute it is unknown.

So:

- **Never "yes".** The tally is "lossless granule check", coverage `CodedData`, `CoversAllAudio` false. With all checks holding, the verification reads `unknown (lossless granule check 79 of 79, no checksum that was compared covers all of the audio)`. TrueHD's lossless check has the same place.
- **"No" where one fails.**
- The article says that a full row of right checks makes damage unlikely but proves nothing, least of all about a file whose MP3 gain was changed.
- **A second sign:** right data give 16-bit samples. Samples beyond 16 bits are written as their low bits and counted by `OutOfRangeSamples` (`mp3hd.sample-out-of-range`), as in the other lossless formats. This sees some of the damage the checks miss.
- **Not used:** that the 961 leading samples are 0 in the fixtures. It is a habit of the encoder, not a rule. The tests use it.

### 4. Damage

#### Units and spans

The unit is the MP3 frame with its lossless frame, 1,152 samples. The checks count under the rule of [damaged-units.md](damaged-units.md), so a failed one is withheld. The spans follow from the memory above and are exact, so what is measured afterwards equals the undamaged decode. That is stricter than the bound of 4 LSB.

| Case | Written | Left out of the measurements |
| --- | --- | --- |
| A check fails | as decoded | the unit and the 2,880 samples after it (checksum failed) |
| Lossless frame unreadable, missing or past the end of the data; lines good | the core alone | the unit and the 576 samples after it (checksum failed, as WavPack's missing correction block) |
| MP3 frame unreadable, cut or without its main data | nothing | the unit lost, and the 2,880 samples after it withheld (after a gap) |
| The MP3 frame's own CRC-16 fails | as decoded | the unit and the 2,880 samples after it (checksum failed) |

- **The core alone** ([decision 4](#decisions-for-the-lead)): steps 2 and 4 with a residual of zero. This gives the lossy signal at the right position and level, from the same code. Switching to the MP3 decoder would shift the time line by 912 samples and need its start-up.
- **Not seen:** damage that passes every check, as in an MP3 without CRC. It is outside the bound ("damage that nothing in the file reveals", [plan.md](../plan.md)) and listed under "not covered".
- **Lost samples** are the units of rows 2 and 3.

#### Finding the place again

- **Lossless frames** depend on nothing before them. After a bad one the next starts where the table says, if the table agreed with every frame before; otherwise where reading ended, if the bad frame was read to its end; otherwise the rest is lost. There is no sync word to search for.
- **MP3 frames** after a gap: the table's MP3 sizes give each frame's distance from the first, so a frame's offset gives its number. Where frames were rewritten or the table has no MP3 sizes, the number is unknown: the rest of the stream is lost, with `mp3hd.position-lost`. Trying positions until checks hold would be guessing.
- **Loops** end on bytes, never on a stated size. A size that does not add up is a finding.

#### Files changed afterwards

| Change | Effect |
| --- | --- |
| Text frames of the tag edited, ID3v1 or APEv2 tag added | none; the MP3 size in the header excludes trailing tags |
| `XHD3` removed | an ordinary MP3; nothing to report |
| Unsynchronization applied | undone |
| MP3 frames rewritten with the same content | decoded; `mp3hd.size-mismatch` for the stale sizes, which are not used to cut the stream |
| MP3 gain changed | the restored samples would be wrong. Where most checks fail, it is reported and decoded as MP3 (`mp3hd.data-mismatch`). Where they pass by chance, nothing shows it but samples beyond 16 bits. The article names this limit |
| `XHD3` copied to another encode | most checks fail: `mp3hd.data-mismatch`, reported and decoded as MP3 |
| MP3 stream or tag cut | the units present are decoded, the rest is lost |
| Files joined | the first tag's data go with the first stream; a later tag's are `mp3hd.not-decoded` |

### 5. What is named and not decoded

| Data | Handling |
| --- | --- |
| Extra layers "high resolution", "surround", "extension" and one without a name | a node with name and size, `mp3hd.extra-layer` (info). Their content is unknown, and no file with one is known. The 16-bit result is decoded and called that |
| Variants no known decoder plays: a refused version, reserved flags, a streaming mode and one more | `mp3hd.not-decoded` with the reason; the stream is reported as MP3 |
| Header fields without a known meaning | hexadecimal nodes whose description says so; `mp3hd.unknown-value` (info) where the value differs from every file seen |
| The optional 4-byte field for the MP3 data | shown, not compared, and not in the verification |
| Frame access table with several frames per entry | shown; not used to find frames ([question 5](#questions-for-the-reading-side)) |
| Intensity positions above 7 | the granule counts as unreadable. MP3 does not define them |
| MPEG-2 and MPEG-2.5 | `mp3hd.unexpected-stream`, as now |

MP3 Surround and full-rate MP3+V use bytes the lossless data do not touch. A file may hold both; it is decoded as mp3HD, and their data are still read and reported.

### 6. Findings, figures, articles

#### Findings

All with the prefix `mp3hd.`, which the host already uses.

- **Warnings:** `header-invalid`, `data-truncated`, `data-mismatch`, `size-mismatch` (samples, MP3 size, layer size or table, once per kind), `frame-invalid`, `frame-size-mismatch`, `checksum-mismatch`, `frames-missing`, `position-lost`, `data-after-frames`, `sample-out-of-range`, `duplicate-data`, and the host's `unexpected-stream`.
- **Info:** `not-decoded`, `extra-layer`, `unknown-value`.
- `mp3hd.lossless-data`, which says that the data are not decoded, goes in step 3. Its size and bitrate become statistics.

#### Figures, graphs and the survey

| Concept | Name | Form | Survey row |
| --- | --- | --- | --- |
| Bits per frame, both parts | "Bitrate", "Bitrate Over Time" | numeric, per MP3 frame and per second | built with step 3 |
| The core's part | "Core Bitrate" | numeric, with the steps of the bitrate table | the present "Bitrate" series under the name that fits |
| Coded size against PCM | "Compression Ratio", "Compression Ratio Over Time" | the shared `CompressionRatio` | built with step 3 |
| Size of a lossless frame | "Lossless Data Size" | numeric, as "SBR Data Size" and "Surround Data Size" | built with step 2 |
| Stereo step of the residual | "Lossless Stereo Coding" | category series, two granules per frame: "Left/right stereo", "Mid/side stereo", "Left/side stereo", "Side/right stereo" | built with step 2, concept `stereoCoding`; the name sets it apart from the core's "Stereo Coding" |
| Prediction, wasted bits, residual partitions | none | the format has none | not covered |

- "Coded Bandwidth" stays the core's. The lossless layer codes every line.
- The parameter of the Golomb code adapts per value and is not stored, so there is nothing to graph.

#### Articles

- **`mp3hd`,** rewritten: what is decoded, how the parts meet, what the checks cover, what editing a file does.
- **`integer-mdct`,** new: why a transform can be exact in integers, and lifting steps.
- **`adaptive-golomb-coding`:** no new article. `alac-adaptive-golomb` explains the idea, and `mp3hd` says what differs.
- `verification`, `coding-class`, `correction-files`: one sentence each.

### 7. Tables

14,610 values in 63 tables. They are format data: a decoder without exactly these numbers does not restore the samples.

| Group | Values | Form | Check |
| --- | --- | --- | --- |
| Powers of 4/3, gains, intensity ratios | 287 | 32 bits | computed |
| Sines and tangents of the integer MDCT, twiddles | 1,449 | 32 bits | computed |
| Matrices and filters of the mapping (49 tables) | 12,874 | 16 bits | data only, see below |

- **The computed tables are exact by formula.** This design found it: the value in single precision (tangents with their argument in single precision too) times 2^31 - 1, rounded to the nearest; the twiddles the same in double precision with halves toward zero. Every value agrees but one, the last power, which is higher by 1 and is stated as an exception. (The description has one more table of 32 values, for intensity positions above 7, which the decoder does not need.)
- **Generator:** `scripts/fixtures/mp3hd_tables.py` writes the C# files from a committed JSON file of the 49 data tables and from the formulas. `--check` runs in CI and recomputes the first two groups.
- **The 49 data tables have no formula.** They approximate a known chain: MP3's synthesis (ISO/IEC 11172-3) followed by an MDCT of 576 lines. Their checks:
  - a test runs that chain in floating point and holds the mapping to it, per block type and line, within bounds measured in step 3;
  - the SHA-256 of the JSON file is pinned;
  - an audit, run once by hand: each value is changed by its smallest step, and some fixture must fail. A value no fixture notices gets a crafted fixture or is listed in [development.md](../development.md).
- **Origin:** [development.md](../development.md) names the clean-room description as the source, in the words of [decision 1](#decisions-for-the-lead).

### 8. Work, memory, reading

- **Work per sample and channel,** counted from the description and to be measured in step 3: 16 for the output, about 50 for the mapping (80 with short blocks) and about 50 for the inverse transform. First weight: 200 in all.
- **Allowance:** the default of 2,048 units a byte. The cheapest coded value takes one bit, so a stereo frame of silence has at least 288 bytes of residual, plus its MP3 frame: about 1,200 units a byte. Step 3 confirms it on the silent fixture.
- **Parser:** the residuals cost about what FLAC's do; the dequantizer adds a table lookup and two multiplications a line.
- **Reading:** the file has two places of interest, the tag and the MP3 frames, so each has its own block window of 64 KiB, and the table a third. Nothing is loaded whole. A tag can have 256 MiB.
- **Memory:** 16 bytes a lossless frame (position, size, stereo modes, results). Frames are read only as far as MP3 frames and the tail need them. The decoder holds about 40 KiB a channel, whatever the length.
- **Long prefixes:** a run of one bits is cut off at the longest prefix a valid residual can have ([question 1](#questions-for-the-reading-side)), so crafted data end in `frame-invalid`.

### 9. Fixtures and tests

#### Encodes of our own signals

With mp3HD encoder 1.5.0, 0.25 to 0.5 s each, imported by `import_mp3hd_encodes.py`. Each manifest holds the SHA-256 of the source's samples, and the test compares it with the decoded range. This is the acceptance test: bit-exact or failed.

| Encode | Path |
| --- | --- |
| The three committed ones | long blocks, mono and stereo, stereo modes 0 and 1, table |
| Clicks, stereo, 44.1 kHz, 128 and 320 kbit/s | start, short and stop blocks, all lines |
| Clicks in one channel only | block types that differ between the channels |
| Stereo, 32 kHz, 80 kbit/s | intensity stereo |
| Stereo, 48 kHz, VBR; mono, 32 kHz | the other rates, changing frame sizes |
| Loud noise near full scale, lowest bitrate | large residuals, long prefixes, wide products |
| Loud low tone, 320 kbit/s | large quantized values, escapes |
| Silence; one silent channel; equal and opposite channels | shortest codes, no lines, mid/side |
| Lengths around the frame and granule limits, and one sample | the tail, a last frame of one granule |
| A heavily clipped signal at the lowest bitrate | a file the encoder cut short |
| With a comment | the text after the Xing fields |

- **Not committed:** one encode of more than 15 minutes, mostly silent. The table counts its entries in 15 bits, which one frame per entry fills in 14 minutes at 44.1 kHz, so longer files must differ somewhere. A conformance entry records its hashes.

#### Crafted files

Written by `mp3hd_model.py`, a second reader and writer in Python that another agent writes from the description. It does not copy the C# code, and it can write random MP3 frames, random residuals and right checks.

- **Paths no encode uses:** stereo modes 2 and 3, the wider mode field, mixed blocks, every pair of block types in sequence, intensity stereo with and without mid/side in each block kind, negative exponents, no table, no stuffing, the skipped extension, the start offset, extra layers, each refused variant.
- **Damage:** a bit flipped in a lossless frame, in main data and in side information; a check changed; the data cut in each section; an MP3 frame removed, doubled or zeroed; stale sizes; an unsynchronized and a compressed tag; `XHD3` before another encode.
- **Their expected samples** come from the Python model and from Fraunhofer's decoder, run as a black box on the same files; the manifests record its hashes, since CI cannot run it ([decision 5](#decisions-for-the-lead)).

#### Tests

- Each stage against vectors from the Python model: entropy code, lines, mapping, transform.
- A test over every unit of several fixtures: lose or break one unit and compare what is measured with the undamaged decode. The result must be equal, not only within 4 LSB.
- The usual ones: goldens, descriptions, finding coverage, fuzzing, the decoder boundary, work, memory with a large tag, two threads.

### 10. Steps

Each one pull request, sizes without fixtures and goldens.

1. **Route, header and table** (about 900 lines): `TagPayload` with unsynchronization, header, layers and table as nodes, their findings, the changed `Mp3Hd` in the host. The stream stays MP3.
2. **Residuals, lines and checks** (about 1,300 lines): the bit reader, the Golomb code, dequantizer and joint stereo, the pairing of frames, the decision whether the data belong, lossless frames as nodes, the tally, two series; the Python model; the encodes.
3. **The decoder** (about 1,200 lines and 60 KB of tables): generator, mapping, transform, trims; the stream becomes "mp3HD"; bitrate and compression ratio; both articles; work weights. Done when every encode is bit-exact.
4. **Damage** (about 700 lines): spans, the core alone, finding the place again, changed files, crafted fixtures, the test over every unit, the table audit.

Steps 1 and 2 do not touch `--measure`. If 0.6 has to close early, they stand on their own.

### Decisions for the lead

1. **How the public documents state where the knowledge comes from.** They now say "a clean-room description", and that it is no published specification. The project's rule asks a text to name the source of a fact, and the tables need an origin in [development.md](../development.md). **Recommended:** state it plainly and once, before step 1 merges, since the code publishes the format.
2. **One stream named "mp3HD", lossless, and `--measure` on the restored samples.** **Recommended,** as DTS-HD Master Audio is named and a WavPack pair measured.
3. **"Verified" never says yes for mp3HD.** **Recommended;** the checks do not cover the samples.
4. **Where lossless data are lost, the core alone is written** and left out of the measurements. **Recommended;** the alternatives are silence or a jump in time.
5. **Running Fraunhofer's decoder on the crafted files.** **Recommended,** as a black box and by the agent who has done so until now, handing back only hashes. The agreement so far names ordinary encodes only.
6. **The parser reads residuals and computes the checks in every analysis.** **Recommended;** the cost is an estimated 5 to 6 seconds for an hour of stereo, and the report then says the same with and without `--measure`.

### Questions for the reading side

An implementer must not guess these.

1. **Entropy code:** are the running sum and its product with the table value 32 or 64 bits wide, signed or unsigned? The product passes 2^31 for a first value of about 36,400, which loud signals at low bitrates can reach. What is the longest prefix that is still valid, and what happens beyond it?
2. **Check field:** does "all ones, not checked" mean the stored bits or the inverted ones, and is it judged before or after the bit a stuffed byte loses? One worked example each: stuffed byte as the first, partly read byte of the field; as its second byte; none.
3. **Lossless layer header:** does the skipped extension come before or after the table? What do the three lowest flag bits do when set?
4. **Dequantizer with a negative exponent** (global gain above 210): are the shifts then left shifts that wrap at 32 bits, also for a magnitude of 1?
5. **Table of a stream with more than 32,767 frames:** does the encoder put several frames in one entry, and what do both kinds of entries then count? A long, silent encode would show it.
6. **Mapping, "length" of a collection:** the description leaves the exact figures to a script the implementer may not open. A table is needed: per block type and collection, the length as a function of the number of coded lines.
7. **Inverse transform:** what is the result where the normalization has no headroom, or its shift falls below 1? If unknown, such a granule is treated as unreadable.

## The study

Written before the decision to decode. "Now" and "today" in it mean 2026-12-24, before the clean-room description was at hand. What later work settled is marked **Since then**.

### Result

- **Recommendation of the study: name and size only, in 0.6.** **Since then** a clean-room description closed the gap named here, and the lead put the decoder into 0.6 on 2026-12-24 ([the design](#the-decoder-design)). The method is well documented in public, the bit stream is not. No public source found by the study gives a field layout, an entropy code or the integer tables, and a lossless decoder needs all of them exactly.
- **The basis for the method is better than expected.** Thomson's own patents describe the codec under its working name "hd3", and lead step by step to its design: the MP3 frequency lines are mapped to an integer MDCT and the difference is entropy coded ([The method](#the-method-as-the-patents-describe-it)).
- **It is not MPEG-4 SLS** as ISO/IEC 14496-3 specifies it. The idea is related, by the inventors' own words ([SLS](#the-claim-that-mp3hd-is-mpeg-4-sls)).
- **The study did not probe the files.** Inferring the format from crafted inputs touches a clause of the tools' license, so the study stopped there ([The files](#the-files-what-was-not-done-and-why)). The study ran no tool on audio, so the only observations on files are those of the encodes made after it ([Confirmed by encodes](#confirmed-by-encodes)).
- **What would have changed the recommendation:** the bitstream specification. One is said to have been public until about 2013 ([What to try next](#what-to-try-next)).

### How the sources were read

- **In full text:** the descriptions of US 8,326,639, US 8,326,618, US 8,428,941, US 8,731,946, US 8,620,671, US 9,093,065 and US 8,566,083, on Google Patents.
- **Through a machine summary of the page only:** US 2009/0306993 with its Japanese counterpart JP 5123303, EP 1903559, the forum thread and the press articles. What rests on them should be checked against the text before anything is built on it.
- **ISO/IEC 14496-3:2019, subpart 12:** 12.2.1, 12.4.1, Table 12.11 and Figure 12.1 on the page images; the rest of its structure from an OCR index.
- **Not reachable from the study's environment:** web.archive.org, the EPO Register and Espacenet. The archived pages of the former mp3HD site were therefore not read.
- **Left unread on purpose:** a search lists a pull request of Librempeg, a fork of FFmpeg, about decoding mp3HD. It was not opened: the project does not read such source, and how its author came by the format is unknown. The search result itself showed a few claimed details; they are not repeated or used here.

### Confirmed by encodes

The lead allowed accepting the license for ordinary encodes on 2026-12-24. Three one-second encodes of the project's own signals with the tools 1.5.0 (`tests/fixtures/mpeg-audio/mp3hd`) showed:

- The tool's decoder returns the input bit for bit (the two files checked).
- The ID3v2.4 tag before the MP3 frames holds one frame `XHD3`, the last frame of the tag, followed by 3 bytes of padding.
- The frame's flags are 0x1000 (read only) without other frames and 0x2000 (discard when the file is altered) with a title and artist.
- The MP3 stream starts with a Xing header frame and carries an Original File Length block with a delay of 1,201 samples; with a title the tool also writes TENC and an ID3v1 tag.
- The study probed nothing beyond these ordinary encodes and did not look inside the frame. **Since then** the frame's content was read with the clean-room description ([Basis](#basis)).

### Public sources

"hd3" is the working name in Thomson's patents. US 8,731,946 describes an hd3 file as an MP3 file plus data that restores its source bit by bit, for one or two channels, 32, 44.1 or 48 kHz and 16 bits, which are the limits the mp3HD tools' readme gives. For the study, that hd3 is mp3HD was an inference from this match and from the dates. **Since then** the fixtures confirm it: the lossless data start with the three letters "hd3".

| Source | What it states about the bit stream | What is missing |
|---|---|---|
| [US 8,731,946](https://patents.google.com/patent/US8731946B2/en) (priority 2008-06-02: application 08157417.0, published 2009-12-09 as [EP 2131590 A1](https://patentimages.storage.googleapis.com/da/f7/47/4d4cea4b54da73/EP2131590A1.pdf), Deutsche Thomson OHG, read in full on 2026-12-24, the same description as the US text), file format, streaming and cutting. Its Table 1 gives a width only for the two flags `FileMode` and `MuteIfFirstSuperFrame` (1 bit each) and "X" for every other field; [0050] names an optional "hd-data" section for sources of up to 24 bits and 192 kHz, beyond the limits of the mp3HD tools (16 bits, 32 to 48 kHz) | The closest to a format description. The sections of an hd3 file: an ID section with file mode, length and CRC in the ancillary data of a silent MP3 frame, after a Xing or VBRI header where there is one; the MP3 data, whose sync words may be scrambled; the lossless data, optionally unsynchronized; optional ID3v2 and ID3v1 tags. Header fields by name: original file length, file mode, a flag for a cut file, the frames and samples to mute, a checksum of the previous super frame | Most field widths (given as "X"), field positions, signatures, the CRC, everything inside a lossless frame. It speaks of "the current version" of a format still in development, and does not say that the data is in an ID3v2 frame |
| [US 8,620,671](https://patents.google.com/patent/US8620671B2/en) (priority 2008-03-05), mapping in two steps | The mapping from MP3's hybrid filter bank to an integer MDCT through an intermediate domain, with the formula of its phase term, the structure of its matrices and the total size of the tables (12,664 bytes) | The tables' values, their word lengths and the rounding |
| [US 9,093,065](https://patents.google.com/patent/US9093065B2/en) (priority 2006-09-20), mapping in one step | An encoder and decoder for lossless coding on top of MP3: integer MDCT with MP3's frame advance, line count and window switching, predicted from the mapped and rounded MP3 lines | The residual's code, the integer MDCT's steps, the inverse quantizer's arithmetic |
| [US 8,566,083](https://patents.google.com/patent/US8566083B2/en) (priority 2009-09-04), decoding with less power | The order of the bit-exact decoder's steps, with an entropy decoder for the residual | Which entropy code; mp3HD is not named |
| [US 8,326,639](https://patents.google.com/patent/US8326639B2/en) (priority 2006-07-18), data structure | The contents of a header and of frames: ID, header length, optional fingerprint, mode, side information (codec delay, original length, word size, sample rate, MP3 frames per block), a cue point table; frames with an optional sync word and a length | No width, value or signature. It offers several arrangements (one, two or three files, streaming) and does not say which one shipped |
| [US 8,326,618](https://patents.google.com/patent/US8326618B2/en) and [US 8,428,941](https://patents.google.com/patent/US8428941B2/en) (priority 2006-05-05) | An older, different design: a residual in the time domain, whitened by finer quantization of the spectrum and by prediction with a filter derived from MP3's scale factors, coded with Golomb-Rice codes in the preferred form of the second | Tables and syntax. Nothing says the product uses it |
| [US 2009/0306993](https://patents.google.com/patent/US20090306993A1/en) (priority 2006-07-24) | A third design: an integer MDCT per subband of MP3's filter bank, with one residual in the frequency and one in the time domain | As above |
| [Hydrogenaudio thread](https://hydrogenaudio.org/index.php/topic,70548.0.html), [knowledge base](https://wiki.hydrogenaudio.org/index.php?title=Mp3HD), [Wikipedia](https://en.wikipedia.org/wiki/Mp3HD), [Network World](https://www.networkworld.com/article/789402/applications-thomson-pumps-up-volume-with-tools-for-mp3hd-lossless-codec.html), [RareWares](https://www.rarewares.org/rrw/fhgmp3hd.php) | Users' and press statements: the data is in the ID3v2 tag, whose limit is 256 MB; the lossless part gets smaller as the MP3 bitrate rises; tag editors have removed it | No layout |

- **No paper** on mp3HD or hd3 was found, in the AES library's search results or elsewhere.
- **No published specification** was found. Wikipedia says that the website, the specification and the encoder were no longer available in April 2013.

### The method, as the patents describe it

What US 8,731,946 says of the hd3 codec narrows the choice between the three designs. Bit-exact reconstruction needs state from three previously decoded MP3 frames because of "the mapping processing" of application EP 08102308.7. That application is the priority of US 8,620,671, which names the mapping from MP3's filter bank to an integer MDCT for lossless coding as a main use.

**Since then** the clean-room description confirms this design: MP3's lines mapped to an MDCT over the whole band, a residual in the frequency domain and an inverse integer MDCT. Its mapping reaches back four granules.

The decoder that follows from these patents (US 8,566,083 gives the order, US 9,093,065 and US 8,620,671 the parts):

1. Decode the MP3 frame's Huffman data and restore its frequency lines with a defined inverse quantizer. The MP3 synthesis filter bank is not run.
2. Map these lines to the domain of an MDCT over the whole band and round them. Each MP3 granule contributes to three MDCT frames.
3. Decode the residual from the lossless data with the entropy decoder and add it.
4. Run the inverse integer MDCT, which returns the original samples exactly.

**The MP3 decoder it needs:**

- In this design no MP3 decoder's PCM is used, so agreement with one decoder's output samples is not the question.
- Steps 1, 2 and 4 must give the same integers as the encoder's. US 9,093,065 says the decoder's inverse quantizer and its mapping with rounding are identical to the encoder's, and US 8,326,618 asks for a fixed-point implementation with bit-exact results on every platform. None of them publishes that arithmetic.
- One wrong rounding changes a residual's meaning, and the output is then no longer lossless. There is no "nearly right" for a decoder whose purpose is to be exact.

**Entropy coding:** not given for this design. The Golomb-Rice code belongs to the older one, and bit-plane coding appears only as an option in the third. **Since then:** it is an adaptive Golomb code whose parameter follows the last values.

### The claim that mp3HD is MPEG-4 SLS

The claim is in [a blog post of 2009-03-25](https://daniel.haxx.se/blog/?p=635), without a source for it. In the Hydrogenaudio thread a user says the same of the principle, with MP3 as the core.

- **What supports it:** only the principle. US 9,093,065 calls its concept comparable to that of MPEG SLS, and both add a residual to a deterministic core spectrum before an inverse integer MDCT (ISO/IEC 14496-3:2019, 12.5.1 and Figure 12.1).
- **What contradicts it as a statement about the bit stream:**
  - The core layer of SLS is an MPEG-4 AAC or BSAC stream. The audio object types it supports are listed in 12.2.1, and MP3 is not among them.
  - Its integer MDCT frames have 1,024, 2,048 or 4,096 lines (Table 12.11; other values are reserved). The patents' MDCT has MP3's frame advance, 576 lines.
  - The same patent argues that plain subtraction, as in SLS, does not reduce the entropy enough for MP3's filter bank, and puts the mapping in its place. Subpart 12 has no such mapping.
  - SLS without a core (`aac_core_present` 0, 12.4.1) would not depend on the MP3 stream. Users report a lossless part that shrinks as the MP3 bitrate rises.
- **What the study left open:** whether the residual is coded with SLS's bit-plane codes (BPGC, CBAC, LEMC) adapted to 576 lines. **Since then:** it is not; the code is an adaptive Golomb code.
- **Conclusion:** 14496-3 cannot serve as the specification of a decoder. Encspect should not call the data SLS.

### The files: what was not done, and why

This section is about the study alone.

The plan of the study was to encode crafted signals with the evaluation tools 1.5.0 and to read the lossless data's structure from the results.

- **The clause:** the license's second prohibition is to "reverse assemble, reverse engineer, reverse compile or otherwise attempt to create a source code equivalent of the Software". The grant covers "non-commercial evaluation purposes" only, and the license ends by itself on any other use. The one exception it names is Art. 69e of the German Copyright Act.
- **Why the study stopped:** feeding an encoder chosen signals to find out an unpublished coding, with a decoder of one's own as the aim, may be read as reverse engineering the software even though no program is opened. This page does not decide that; it is the lead's question, if need be with legal advice.
- **The license prompt:** the tools do nothing until the user answers "Y" to accepting the license, which says it then counts as signed. The study did not answer it. Ordinary encoding for test files needs that answer too, so it comes before the fixtures of "named and sized".

**Not verified by the study for these reasons:** every property of the lossless data. That the tool's round trip is bit-exact and that the frame is `XHD3` were confirmed by the encodes made later ([Confirmed by encodes](#confirmed-by-encodes)).

#### Certain, likely and open

- **Certain, from the documents cited:** the method of each patent; what each leaves out; that SLS as standardized has no MP3 core.
- **Likely:** that mp3HD is the hd3 codec; that it uses the mapping to an integer MDCT; that the data is in an ID3v2 frame `XHD3` (the blog post names it, the press and the users only the tag).
- **Open for the study:** the entropy code, all syntax, the arithmetic, stereo processing in the lossless layer, and whether the product departs from the patents.
- **Since then:** the three points under "likely" are confirmed, and the open ones are answered by the clean-room description, but for the [questions](#questions-for-the-reading-side) it leaves.

### Patents

Facts from Google Patents, which repeats the offices' published legal events, read on 2026-12-24, and no legal opinion. The EPO Register could not be reached, so check the registers before relying on a line. "Term" is the date Google computes for the full term.

| Family | Filed | United States | Europe and others |
|---|---|---|---|
| Data structure, US 8,326,639 | 2007-07-05 | **In force as listed.** Maintenance fee of the 12th year paid 2024-06-02; term 2030-03-22 (the patent's face states 991 days of adjustment) | EP 2041743 ceased without a grant, CN withdrawn, JP 5249214 and KR 101386270 lapsed |
| Residual coding, US 8,326,618 | 2007-04-18 | Lapsed 2016-12-04, fee not paid | EP 2016583 not in force (DE, FR, GB lapsed in 2016); JP, KR, CN lapsed |
| Whitening data, US 8,428,941 | 2007-04-18 | Lapsed 2025-04-23, fee not paid | EP 2016383 not in force (GB 2016-04-18, FR 2016-05-02, DE 2016-11-01); JP, KR, CN lapsed |
| Integer MDCT per subband, US 2009/0306993 | 2007-07-12 | Never granted, abandoned 2016 | EP 2044589 not in force (GB 2016-07-12, FR 2016-08-01, DE 2017-02-01); JP, KR, CN lapsed |
| Mapping in one step, US 9,093,065 | 2007-09-06 | Lapsed 2019-07-28, fee not paid | EP 2064700 not in force (GB 2016-09-06, FR 2016-09-30, DE 2017-04-01); JP, KR, CA, TW lapsed |
| Mapping in two steps, US 8,620,671 | 2009-02-19 | Lapsed 2017-12-31, fee not paid | EP 2250642 not in force (GB 2016-02-19, FR 2017-02-28, DE 2017-09-01); JP, KR, CN, AU lapsed |
| File format, US 8,731,946 (priority EP 2131590 A1) | 2009-05-11 | Lapsed 2018-05-20, fee not paid | EP 2289245 not in force (GB 2016-05-11, FR 2016-05-31, DE 2016-12-01); JP, CN, TW lapsed |
| Decoding with less power, US 8,566,083 | 2010-09-03 | Lapsed 2017-10-22, fee not paid | EP 2306454 not in force; JP, CN lapsed |

- **The one still listed as in force:** all eleven claims of US 8,326,639 are to a storage medium that holds the data structure. Claim 1 requires a header with an ID, its length, side information and a cue point table, and frames of lossless data after it, in a section of the file apart from the MP3 data.
- **What the design adds to that:** the lossless data hold a header with an ID, lengths and side information, and frames after it. They may hold a table of frame sizes, which could be what the claim calls a cue point table. Whether the claim covers such files, and what that means for reading them or for committing test files, is a legal question this page does not answer.
- **Fraunhofer's integer MDCT:** Google lists [US 7,873,227](https://patents.google.com/patent/US7873227B2/en) (term 2028-05-29) and [US 7,917,564](https://patents.google.com/patent/US7917564B2/en) (term 2028-08-04), both with international filings of 2004-09-28, as active. Their fee records and counterparts were not found on the parts of the pages read. Whether mp3HD's transform uses what they describe was not examined.
- **Not complete:** the search went by the known inventors and by citations. Other patents may exist.

### The options

As the study weighed them. The way taken, a clean-room description, is not in the table.

| Option | Basis | Effort (estimate) | Assessment |
|---|---|---|---|
| Name and size | The ID3v2 specifications and the published frame ID | One small pull request, well under a day of agent work without the wait for CI and review | **Recommended for 0.6** |
| Show fields of the lossless data | None: the sources give names of fields, but no widths, order or signatures | – | Not possible without guessing |
| Decode, with the specification | A specification that covers syntax, codes, tables and arithmetic | Four to six pull requests: the syntax walk; the integer inverse quantizer and mapping; the integer MDCT with window switching; the entropy decoder; damage, trims and fixtures; coding graphs. Comparable to a lossless codec plus a fixed-point transform codec | Worth planning if a specification turns up |
| Decode from experiments | Inputs and outputs of the tools, if the license question is cleared | Cannot be bounded | Not recommended |

**The experiments a decoder without a specification would have needed**, listed for completeness:

- Silence, constants, single impulses at each position in a granule, sines at line centers and noise, in mono and in stereo with one silent or two equal channels, at several MP3 bitrates and with each window type, to separate headers, lengths and coded lines.
- The same signal at two bitrates, to see how the residual depends on the MP3 lines.
- Files changed one bit at a time, with the decoder's output as the answer.

**The risks:**

- **Exactness:** the mapping's tables and every rounding must be known exactly. **Since then:** the description has them, and its results equal the reference output on the files listed under [Basis](#basis).
- **Law:** the license clause above, and a patent listed as in force in the United States until 2030.
- **Value:** the format was given up around 2013, so few files exist. Their MP3 part plays and is analyzed already.

### What "named and sized" can report

This is built and holds until step 3 of the design replaces it.

**Reliable once a fixture confirms the frame ID:**

- **The name:** an ID3v2 frame with the ID `XHD3` in the tag before the MP3 stream is "mp3HD lossless data (not decoded)". The format stays MP3 and lossy, since that is what Encspect decodes.
- **Position and size:** the frame's offset and length from its ID3v2 header, its flags, and the tag's version. The readme says that version 1.5.0 of the encoder changed its default tag version to ID3v2.4, so both ways to write a frame's size can occur (plain in ID3v2.3, syncsafe in ID3v2.4), and the tag parser reads both.
- **Shares:** the lossless data as a share of the file, and its average bitrate over the duration of the MP3 stream, stated as computed from these two.
- **The audio it goes with:** the encoder's readme limits it to 32, 44.1 or 48 kHz, mono or stereo, which of MP3 means MPEG-1 Layer III. The first stream after the tag decides. Where it is Layer I or II, MPEG-2 or 2.5 (half-rate mp3PRO and MP3+V included, judged by the core's rate) or another format, a warning (`mp3hd.unexpected-stream`) says the data probably do not belong to this audio: "probably", since these are the tool's limits and no public source says what the format allows. MP3 Surround and full-rate MP3+V are not ruled out by any source and are not warned about.
- **The MP3 stream** as in any other file, with its own figures. File size divided by duration is not the MP3 bitrate here, and an overall bitrate should not suggest it.

**What the report must not claim:**

- **That the file is lossless or intact.** Without reading the data, whether they still belong to the MP3 stream cannot be checked. The patents mention a CRC, but not over what or where.
- **Sample rate, channels or bit depth of the lossless audio.** The readme limits the encoder to 16 bits, mono or stereo, and 32, 44.1 or 48 kHz. That is a property of the tool, for the article, not a field of the file.
- **Measurements of the lossless audio.** Cutoff, levels and loudness are the MP3 stream's, and the report should say so where it names the extension.

**The encoder's delay:**

- The MP3 stream carries the encoder's delay and padding like any other, so its frames hold more samples than the original.
- US 8,428,941 describes a preferred form that puts the delay and the original length in the ancillary data of the first one or two MP3 frames and in the first lossless frame, and US 8,731,946 an ID section with the length. Neither gives a layout, so Encspect reports only what a Xing, Info, LAME or VBRI header or an iTunSMPB comment states, and otherwise the untrimmed count.
- **Since then:** the header of the lossless data gives the original's sample count, and the decoder's delay is known ([The length](#the-length)).

**Damage:** a frame that runs past the tag or the file is a finding of the tag parser already. A file whose frame a tag editor removed is an ordinary MP3 file, and nothing is left to report.

**Fixtures:** short encodes of the project's own signals (stereo with constant and with variable bitrate, mono), with the tool's hash in the manifest, and hand-built tags for a truncated frame and for ID3v2.3 beside ID3v2.4. The lead decided on 2026-12-10 that encodes may be committed.

### What to try next

The study's list, with what became of it.

1. **The license prompt:** done. Accepted for ordinary encodes on 2026-12-24.
2. **The archived pages** of the former site ([the format's page](https://web.archive.org/web/20130216021454/http://www.all4mp3.com/learn/mp3HD.php), [the tools' page](https://web.archive.org/web/20130322024023/http://www.all4mp3.com/tools/mp3HD-tools.php)): done. The lead looked at them on 2026-12-24 and found no documentation of the bit stream; they lead to a download form, which the archive cannot submit.
3. **Asking Fraunhofer IIS** for the specification, with the permission to implement a decoder from it. Not done. A specification would still help with the extra layers and the unknown fields.

The study ended with: without a specification, decoding belongs under "Not planned". The lead decided otherwise on 2026-12-24.
