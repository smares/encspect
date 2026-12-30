# mp3HD: the study and the decoder's design

**Status:** two parts, both written on 2026-12-24 by Claude agents (Opus).

- **The design** ([below](#the-decoder-design)) of the decoder that the lead put into 0.6 on 2026-12-24. [Steps 1 to 4](#10-steps) (route, header and table; residuals, lines and checks; the decoder; damage) are built ([mpeg-audio.md](../formats/mpeg-audio.md#mp3hd)); the [decisions](#decisions) are made.
- **The study** ([after it](#the-study)) that came first and asked whether the lossless part can be decoded. Its first answer, "named and sized", is built. Its findings on sources, patents and license stand as written; where later work settled a question, the text says so.

mp3HD is Thomson's (later Technicolor's) and Fraunhofer's lossless extension of MP3, released in March 2009: an ordinary MP3 stream, and the data that restores the original samples in an ID3v2 frame.

## The decoder: design

### Basis

- **The clean-room description:** no published specification of the format was found ([Public sources](#public-sources)). The implementer works from a description of the bit stream and the arithmetic, in words, formulas and number tables, written under the project's clean-room split ([CLAUDE.md](../../CLAUDE.md), "Architecture rules"). It is kept privately.
- **The black-box comparison with Fraunhofer's mp3HD decoder** (1.5.0), whose output the description was checked against:
  - Encspect's three fixtures and 81 further encodes of synthetic signals, 78 of them equal to their source in every sample (the encoder itself cut the other 3 short: heavily clipped signals at the lowest bitrate);
  - about 20 further encodes of 60 to 35,000 frames, for what the entries of the frame access table count;
  - more than 280 crafted streams, and about 150 files with changed header fields or damage.
- **What this design checked itself,** with a script written from the description, on the three fixtures: the header, the table and the entropy code. Every frame that has a table entry ends on the byte the table states, and the last frame ends on the last byte of the data. About 120 more encodes were read for the table's layout and ID3v2's size limit ([below](#at-id3v2s-size-limit)).
- **MP3 itself:** ISO/IEC 11172-3, as Encspect's parser implements it.

"The description" below means this document. Its arithmetic is not repeated here: an implementer works from it, and the fields become public with the code and [mpeg-audio.md](../formats/mpeg-audio.md).

### Terms

- **Core:** the MP3 frames. **Lines:** the 576 frequency values of a granule and channel, as integers of a defined dequantizer.
- **Lossless frame:** two granules of coded residual, the counterpart of one MP3 frame. The first MP3 audio frame has none.
- **Frame access table:** an optional list of sizes of the lossless frames and, optionally, of the MP3 frames. An entry is the sum over a **group** of frames ([Finding the place again](#finding-the-place-again)). A set top bit in the entry count or in an entry drops the table alone (`header-invalid`): the count is read without that bit, so the lossless frames behind the table are still read.
- **Check:** the short checksum that ends each granule of a lossless frame.

### How a frame is decoded

1. The core's side information, scalefactors and Huffman values are read, and dequantized and joint stereo decoded in fixed point: the lines.
2. The lines of the present and the four earlier granules are mapped to an MDCT over the whole band and rounded.
3. The residual, coded with an adaptive Golomb code, is added.
4. An inverse integer MDCT gives 576 samples a channel. Its overlap is one granule.

Three rules of the clean-room description matter for few granules only. Each is held to Fraunhofer's mp3HD decoder by fixtures:

- **Mixed blocks in joint stereo:** a mixed block of the right channel counts the short bands 0 to 2 (in the window counts, and in the band count where its lines pass the start of long band 7, so that the left channel's short bands 0 to 2 are treated, intensity or mid/side, also above its own last line). Those bands are at position 0 where the right channel had no pure short block before. Held by crafted files only; no encode reaches the rule.
- **Very short collections:** a short block with at most 8 lines, then two granules of other types that are as short (the middle one up to 10 lines if long), give the mapping a collection that ends at 9 or 10 lines, and its last line takes part in the middle step only. Held by a crafted file only; on the encodes the rule changes no sample.
- **Quiet audio and the transform:** lines of only 0 and -1 are not shifted before the transform or after its FFT. The block scale falls to -6 then, the shifts that follow take their counts mod 32, and the result restores the samples. Held by encodes of very quiet signals and by crafted files.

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
| Line values | the fixed-point dequantizer and joint stereo, which wrap at 32 bits where the description says so; an exponent outside 0 to 127 gives lines of zero |
| Plan | which lossless frame goes with which MP3 frame, and whether the data belong to the stream |

- **The parser reads all residuals and compares all checks in every analysis,** as FLAC's parser walks its residuals. The check is a sum of lines and residual before any transform, so it covers coded values and is the parser's to compare. That puts the dequantizer and joint stereo in parser code, not in the decoder ([decision 6](#decisions)). Gain: whether the data belong to the MP3 frames is known without `--measure`, and the report does not depend on it.
- **Shared with the MP3 parser:** `MpegHeader`, the reservoir's main data placement, `Layer3Syntax` (side information, scalefactors, Huffman values, band widths) through `Layer3Walker`. The walker gives one more fact per granule and channel: how many lines were coded, by the description's rule. That rule drops the last quadruple when a granule runs past its length, where the walker reads on. The MPEG decoder's behavior does not change.
- **Where a granule's big values run past its part2_3_length** (damaged or crafted streams only; no encode does it), nothing we have says what a decoder of mp3HD reads there. Encspect reads on into the frame's following main data, as its MP3 decoder does (following minimp3), counts 4 lines fewer by the rule above, and leaves it to the granule's check. This is deterministic and needs no code of its own; the MP3 finding `mpeg-audio.huffman-overrun` names the frame.
- **Not shared:** the dequantizer and joint stereo of `Layer3Kernels`. They are floating point, and their bounds for intensity stereo differ in cases the description lists. A second, integer version is needed; merging the two would endanger both.

#### Decoder

- **`Encspect.Formats.MpegAudio.Decoding.Lossless`,** codec ID `mp3hd`: the mapping, the inverse integer MDCT and the output. The namespace is the one [CLAUDE.md](../../CLAUDE.md) sets aside for a lossless decoder in a lossy project, so `Vector<T>` is allowed.
- **It reads no bits.** The lent buffers hold, per channel and granule, the lines, the residual after the stereo step, the block type and the number of coded lines. `DecodingBoundaryTests` covers the direction parser to decoder as for every format.
- **The unit** is one MP3 frame with its lossless frame: `CodedFrame.Bytes` is the MP3 frame, `CodedFrame.Correction` the lossless frame, as for a WavPack pair. So the work allowance counts both, with no new contract. The last lossless frames have no MP3 frame (see [the length](#the-length)); there `Bytes` is the lossless frame and `Node` names it.
- **Emphasis** is not undone: the output is the encoder's input, whatever the MP3 header says.

#### Nodes

- Under "Lossless Data" in the tag's tree: "Header" with its fields, "Lossless Layer" with "Header", "Frame Access Table" and the "Lossless Frame" nodes, and one node for each extra layer. Offsets are those of the tag's bytes.
- A lossless frame shows, per granule, the stereo coding and the stored check, and its size. The frames are built when asked for (`BlockedChildren`); the table shows its number of entries, the frames per entry, the widths, and how many lossless frames lie past its last entry, not one node per entry.
- Bytes that could not be assigned to frames, from a damaged frame to the next known place, are one node with their size and the numbers of the frames lost in them.
- The MP3 frames' tree stays as it is. The header frame gains the text and the frame ID that the encoder writes after its Xing fields.

#### Deciding to decode

The parser decides once the whole stream is read, and feeds the decoder afterwards from its frame records, as it does for streams that may be mp3PRO. With `--measure` the coded values are therefore read twice. The stream is mp3HD where all of these hold:

- it is MPEG-1 Layer III and the first stream after the tag;
- the header has the signature, a version and flags the description covers, and the lossless layer has its own signature;
- of the checks compared, more than half hold. Granules whose lines and residual are all zero do not count, since their checks hold beside any silent MP3. Where none is left to count, the sizes must fit: the reading passes every place the table gives, and the last frame ends on the last byte of the data.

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
- **`--measure` measures the restored samples** ([decision 2](#decisions)). They are what the coding stands for, as with a WavPack pair. The MP3 part alone is measured where the lossless data are missing or do not belong.
- **The name changes with the decoder,** in step 3. Until then the stream stays "MPEG-1 Layer III" and lossy, so that no release loses the MP3's measurements.

#### The length

- The first 961 samples of the output are the transforms' delay. Then follow the original's samples, then padding.
- The parser states the range with `IDecodeSession.Trim`: from 961, plus the start offset where the header has one, for the original's count less that offset. So "Samples" is the original's count, with "Coded Samples" beside it.
- The MP3's own delay (1,201 samples in the fixtures' Original File Length block) stays among the MP3 figures. It describes what an MP3 decoder gives, and trims nothing here.
- The core ends before the restored signal does. The last lossless frames are decoded with lines of zero, and the last one may hold only one granule.
- A count larger than the frames can give is `mp3hd.size-mismatch`, and "Samples" is what the frames give. A count of 0 beside coded frames is the same finding, and "Samples" is 0: the count is taken as stated.
- The first MP3 frame gives no output, so the frames give 576 samples for each granule of the MP3 frames after it, or of the lossless frames where those go further, less the delay and the start offset.
- **A cut MP3 stream** (its last frame cut, or shorter than the header's MP3 size): the lines past the cut are unknown, not zero. Nothing is decoded there and the samples are lost, also where lossless frames are there; those frames are read, to count the samples. Without one check to compare, such data do not count as belonging.
- A stream is "mp3HD" only with at least one whole lossless frame.

### 3. What "verified" may claim

- **What a check covers:** the low 4 to 11 bits of one sum over the granule's lines and residuals. The mapping, the transform and the samples are not covered.
- **How often damage passes:** a random sum would pass one check in 16 to one in 2,048, but damage does not give a random sum. A flipped sign bit changes the sum by twice the line, and large lines are often multiples of a power of two, as they are under a changed gain, so the low bits can stay as they were. Measured with 2,400 single bit flips in the main data of eight encodes of encoder 1.5.0: 1,707 failed a check, 14 more showed only by samples beyond 16 bits, and 266 failed nothing and left measured samples more than 4 LSB off. That is 1 in 7.5 of the flips that damage the output, and 1 in 4 on the noise encode (71 of 299).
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
| A check fails: the MP3 frames that hold main data of its MP3 frame, and those that read theirs from its bytes | as decoded | as above (checksum failed): damage seen by one check can have passed another, as a check is a few bits of one sum |
| Lossless frame unreadable, missing, past the end of the data, or [without a known place](#finding-the-place-again); lines good | the core alone | the unit and the 576 samples after it (checksum failed, as WavPack's missing correction block) |
| MP3 frame unreadable, cut or without its main data | nothing | the unit lost, and the 2,880 samples after it withheld (after a gap) |
| The MP3 frame's own CRC-16 fails, its Huffman data show damage (a code past its part, a table that does not exist, scalefactors longer than their part), right after it sync is lost or a frame's main data overlap it, or its main data reach back across lost sync, or the channel mode changes between it and the MP3 frame before or after it (no encode of the encoder changes it; files built for the tests do, and lose the samples there) | as decoded | the unit and the 2,880 samples after it (damaged data; checksum failed where the CRC-16 fails) |
| A granule is given intensity stereo by a position not read again since MP3 frames were lost (only where its two channels differ in block type, which no encode of the encoder was seen to do) | as decoded | the unit and the 2,880 samples after it (damaged data). No check can show it: intensity stereo splits the left line in two, and another position keeps their sum |
| The MP3 size in the header or the table does not fit, or a search changed a number, and the frame's number is [not proven](#11-numbering-after-lost-or-repeated-mp3-frames) | as decoded | the unit and the 2,880 samples after it (damaged data) |
| A lossless frame has a granule without a check, and a failed check follows with only such frames between | as decoded | the unit and the 2,880 samples after it (checksum failed) |
| A restored sample is beyond 16 bits (no encode of the encoder has one) | its low 16 bits | the three units before, the unit and the 2,880 samples after it (damaged data). The decoder writes each unit three units late for this: damage can reach that far before the first such sample |

Every unit that the table leaves out together with the samples after it also loses the 576 samples before it, into which the transform of a doubtful frame reaches; a lost or unreadable MP3 frame does not.

The cost of the second of these rows is audio that is mostly right: on 16 encodes, a damage to an MP3 frame that a check reveals leaves out 1,752 samples more on average (4,747 before, 6,499 with it), none more at 320 kbit/s, where hardly a frame borrows main data, about 5,700 more at 64 kbit/s mono, and at most 6,912.

- **Data that end after a frame's first granule** while MP3 frames follow: both granules are written, the second from the MP3 frame alone, so that nothing after moves.
- **The core alone** ([decision 4](#decisions)): steps 2 and 4 with a residual of zero. This gives the lossy signal at the right position and level, from the same code. Switching to the MP3 decoder would shift the time line by 912 samples and need its start-up.
- **Not seen:** damage that passes every check, as in an MP3 without CRC. It is outside the bound ("damage that nothing in the file reveals", [plan.md](../plan.md)) and listed under "not covered".
- **Lost samples** are the units of rows 2 and 3.
- **A run of lost lossless frames** counts unit by unit: the core alone for all of them, and 576 samples after the last.

#### Finding the place again

There is no sync word in the lossless data. What helps is the table, and it is coarse:

- **The encoder writes at most 100 entries.** Up to 103 MP3 frames (2.7 s at 44.1 kHz) an entry is one frame. Above that there are 100 entries of g frames each, g being a hundredth of the number of MP3 frames (the header frame included, less 2), rounded down: 2 from about 200 frames (5 s), 10 at 1,000, about 1,380 for an hour. So several frames per entry is the normal case.
- **What it gives** is the start of every g-th lossless frame and of the MP3 frame that goes with it. An entry covers about a hundredth of the file.
- **The last frames have no entry,** up to about 100 of them, since the division leaves a rest.
- Playing from the start needs none of it: a table of zeros or none at all changes nothing in the output.

**Known places** are therefore the starts of the groups, as long as the table has agreed with every place read before, and the end of the data. For the MP3 frames they are the starts of the groups.

**After a bad lossless frame** (failed check or unreadable):

1. If it could be read to its end, reading goes on from there. This is the usual case, since damage to an MP3 frame leaves the lossless data whole.
2. At the next known place the two are compared. If they agree, the place was never lost, and each frame in between stands by its own check.
3. If they differ and a frame since the last place that agreed has a failed check or none, every frame since that place is lost, and reading goes on at the known place. The frame that shifted the others may have passed its own check by chance, so nothing since the last agreement is kept. A zeroed frame has no check (all ones), which is why that counts. Where all checks hold, the table is taken to be wrong.
4. If a frame cannot be read, step 3 applies at once.
5. Past the last entry the end of the data is the only known place, and nothing can be read backward from it. Where it is not met, or MP3 frames are left without a lossless frame and one since the last place that agreed has a failed check or none, every frame since that place is lost.
6. A frame with a granule without a check right before the stretch is lost with it: damage that starts in its last bytes may leave it readable.

So one flipped bit in the lossless data can cost up to a hundredth of the file, or all after the last entry (up to about 100 frames), where it changes a length, as most flips do: 2.4 s for 4 minutes at 44.1 kHz, 36 s for an hour. A change that keeps the length costs the unit and 2,880 samples. The core is still there for those frames: they are written as the core alone and left out of the measurements. The report names the frames and the time they cover.

**After lost MP3 frames** the number of the next good frame is needed, since it says which lossless frame goes with it:

- The frames found after the gap are counted up to the next known place, and numbered back from it. This is exact however many frames an entry covers.
- A gap right after the information frame is one like any other.
- Where the table gives no number (two gaps before one known place, no MP3 sizes, frames rewritten, stream cut) and the frames have one bitrate, the distance from the last numbered frame, or from the information frame, gives it. Otherwise the units are lost. A distance that bytes inserted into a frame have stretched by half a frame or more gives a number that is too high: the checks then fail, and the [numbering](#11-numbering-after-lost-or-repeated-mp3-frames) searches the right one; a run for which it finds none is left out.
- A run that gets no number is lost; the time line stays right where a later run has its number.
- **Where frames are gone or repeated** without a break, or the table or the distance gave a wrong number, the [numbering](#11-numbering-after-lost-or-repeated-mp3-frames) follows the numbers by the checks and takes another only with a proof.

The parser does all this before it feeds the decoder, so nothing written has to be taken back. **Loops** end on bytes, never on a stated size. A size that does not add up is a finding.

#### At ID3v2's size limit

An ID3v2 tag holds at most 268,435,455 bytes. An hour of audio reaches that when its lossless data average about 600 kbit/s. The encoder 1.5.0 then ends the whole file, the MP3 frames included, and reports no error.

It was tested with ordinary encodes of generated noise, some with tones: 11 whose data go past the limit, 4 complete ones just below it, and 106 short ones (41 to 1,003 MP3 frames, the three fixtures among them; constant and variable bitrate, mono and stereo, 32, 44.1 and 48 kHz).

- **Nothing in a cut file is damaged.** The header states the shortened length, the sizes fit, the last lossless frame is whole, and it decodes like any other.
- **The tag** of the cut files ends 436 to 28,760 bytes below the limit.
- **The group size shows the cut.** It is laid out for the source, before encoding. In complete files with a full table of 100 entries it is (N - 2) / 100, rounded down, N being the number of MP3 frames with the header frame; in a cut file it is the source's. The shorter tables of very short files take other forms: 1 entry of 2 frames for 4 MP3 frames, 1 of 3 or 2 of 1 for 5, 2 of 2 or 3 of 1 for 6 (1,152 to 3,455 samples). The rule is applied to full tables only.
- **The sample count** of a cut file is a multiple of 1,152 in all 11.
- **Empty entries at the table's end** occur in 9 of the 11 and in no complete file. They add nothing: those 9 are the ones the group size shows, and a smaller cut leaves none.

| Encode | Samples lost | Bytes below the limit | Frames per entry: table, by the header's samples | Empty entries |
| --- | --- | --- | --- | --- |
| 44.1 kHz stereo, 128 kbit/s, 1,713.3 s, complete | 0 | 88,498 | 655, 655 | 0 |
| the same, 1,713.7 s, complete | 0 | 26,752 | 656, 656 | 0 |
| the same, 75,575,808 samples (65,604 × 1,152), complete | 0 | 20,699 | 656, 656 | 0 |
| the same and one sample more, complete | 0 | 20,700 | 656, 656 | 0 |
| the same, 1,714.5 s | 33,642 (0.8 s) | 20,699 | 656, 656 | 0 |
| the same, 1,714.5 s, with title and artist | 35,946 (0.8 s) | 28,760 | 656, 656 | 0 |
| the same, 1,720 s | 276,192 (6.3 s) | 20,699 | 658, 656 | 1 |
| the same, 1,800 s | 3,804,192 (86 s) | 20,699 | 689, 656 | 5 |
| 48 kHz stereo, 320 kbit/s, 1,650 s | 76,032 (1.6 s) | 17,164 | 687, 686 | 1 |
| 48 kHz stereo, 320 kbit/s, 1,900 s, full scale | 19,741,440 (411 s) | 13,733 | 791, 620 | 22 |
| 32 kHz stereo, 128 kbit/s, 2,500 s | 2,054,528 (64 s) | 22,149 | 694, 676 | 3 |
| 44.1 kHz mono, 64 kbit/s, 3,600 s | 7,259,328 (165 s) | 436 | 1,378, 1,315 | 5 |
| 44.1 kHz stereo, VBR mode 1, 1,850 s | 2,449,512 (56 s) | 23,076 | 708, 686 | 3 |
| 44.1 kHz stereo, VBR mode 5, 1,745 s | 727,812 (17 s) | 21,005 | 668, 661 | 1 |
| 44.1 kHz stereo, 128 kbit/s, tones and noise, 1,900 s | 3,088,944 (70 s) | 22,939 | 727, 700 | 4 |

**The rule** for `mp3hd.tag-size-limit`, on a tag that ends less than 64 KiB below the limit. With S the header's sample count, a complete file has at most g = (S / 1,152, rounded up, + 1) / 100, rounded down.

- **Certain (warning),** where the table's frames per entry are more than that: the encoder stopped before the end of its source. The source had about 1,152 × (100g - 1) samples or up to 100 frames more, so the message gives the least that is missing. This holds for 9 of the 11.
- **Possible (info),** where they are not, or there is no table, and S is a multiple of 1,152: the file may be cut. With a table less than 100 frames are missing (2.6 s at 44.1 kHz). A complete file whose source happens to have such a length looks the same (the third row), so the text says "may".
- **None** otherwise: a sample count that is not a multiple of 1,152 is the source's own.

A group size too large in a tag well below the limit is a `size-mismatch` of the table. Empty entries at the end are no known places. The rule rests on the encoder 1.5.0, the only one at hand.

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
| Bytes removed from the lossless data or added to them | the table no longer fits after that point: the end of the data and the checks are what is left |
| Files joined | the first tag's data go with the first stream, held against it up to the next information frame. A second file's tag lies inside the stream and shows as lost sync; `mp3hd.not-decoded` comes for a second tag before the stream only |

### 5. What is named and not decoded

| Data | Handling |
| --- | --- |
| Extra layers "high resolution", "surround", "extension" and one without a name | a node with name and size, `mp3hd.extra-layer` (info). Their content is unknown, and no file with one is known. The 16-bit result is decoded and called that |
| Variants no known decoder plays: a refused version, reserved flags, a streaming mode and one more | `mp3hd.not-decoded` with the reason; the stream is reported as MP3 |
| Header fields without a known meaning | hexadecimal nodes whose description says so; `mp3hd.unknown-value` (info) where the value differs from every file seen |
| The optional 4-byte field for the MP3 data | shown, not compared, and not in the verification |
| Intensity positions above 7 | the granule counts as unreadable. MP3 does not define them |
| MPEG-2 and MPEG-2.5 | `mp3hd.unexpected-stream`, as now |

MP3 Surround and full-rate MP3+V exclude mp3HD: no known encoder writes both. A file that holds both all the same gets the warning `mp3hd.unexpected-stream`. It is still decoded as mp3HD where [the checks hold](#deciding-to-decode), and the other data are read and reported.

**Where Fraunhofer's decoder 1.5.0 decodes and Encspect calls a frame unreadable.** Only damaged or crafted data reach these; no encode was seen to. The program was run as a black box on crafted files.

- **The transform without headroom** (a block scale r below 1 from large values, DCT results near 2^28): the program goes on with every shift count taken mod 32. That gives no meaningful audio.
- **Codes beyond the limits** (a prefix above 37 one bits, or a code parameter above 2^26): the program still reads some of them. The description is not confirmed there.
- **Intensity positions above 7:** the program reads on past the table's positions. MP3 does not define them.
- **Block type 0 with window switching** (`mpeg-audio.block-type-reserved`): MP3 reserves it, and the program decodes such a frame.

The other way round, a header whose MP3 size is smaller than the stream: the program takes the stream to end there, Encspect reports `mp3hd.size-mismatch` and reads the frames that are there, whose lines are known.

### 6. Findings, figures, articles

#### Findings

All with the prefix `mp3hd.`, which the host already uses.

- **Warnings:** `header-invalid`, `data-truncated`, `data-mismatch`, `size-mismatch` (samples, MP3 size, layer size or table, once per kind), `frame-invalid`, `frame-size-mismatch`, `checksum-mismatch`, `frames-missing`, `position-lost`, `data-after-frames`, `sample-out-of-range`, `duplicate-data`, `tag-size-limit` (info where the cut is only possible), and the host's `unexpected-stream`.
- `frame-size-mismatch` compares at the start of each group, so with several frames per entry it names the group, not the frame.
- `frames-missing` names the frames lost, their time and where reading went on, once per run.
- **Info:** `not-decoded`, `extra-layer`, `unknown-value`.
- `mp3hd.lossless-data` (info) says that the data are not decoded. From step 3 it is added only where that is so (data that do not belong, cannot be read, or hold no whole lossless frame); for a decoded stream the sizes and bitrates are statistics.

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

- **The computed tables are exact by formula.** This design found it: the value in single precision (the integer MDCT's tangents with their argument in single precision too) times 2^31 - 1, rounded to the nearest; the twiddles the same in double precision with halves toward zero, at the angle (k m) (pi / 72) formed in that order. Every value agrees but one, the last power, which is higher by 1 and is stated as an exception. The intensity ratios are computed differently, since a single precision argument gives two of the 14 wrong: the tangent and the ratio tan / (1 + tan) in double precision, rounded once to single precision, then scaled and rounded as the others. (The description has one more table of 32 values, for intensity positions above 7, which the decoder does not need.)
- **Generator:** `scripts/fixtures/mp3hd_tables.py` writes the C# files from a committed JSON file of the 49 data tables and from the formulas. `--check` runs in CI and recomputes the first two groups.
- **The 49 data tables have no formula.** They approximate a known chain: MP3's synthesis (ISO/IEC 11172-3) followed by an MDCT of 576 lines. Their checks:
  - a test runs that chain in floating point and holds the mapping to it, per block type and line, within bounds measured in step 3;
  - the SHA-256 of the JSON file is pinned;
  - an audit, run once by hand: each value is changed by its smallest step, and some fixture must fail. A value no fixture notices gets a crafted fixture or is listed in [development.md](../development.md).
- **Origin:** [development.md](../development.md) names the clean-room description as the source, with the fixtures and the black-box comparison with Fraunhofer's mp3HD decoder as the checks, as it does for mp3PRO with MusicMatch Jukebox 10.

### 8. Work, memory, reading

- **Work per sample and channel:** 16 for the output and 280 for the mapping and the inverse transform. The first weight was 200, counted from the description; why it was raised: [decoders.md](decoders.md#as-built-the-mp3hd-decoder).
- **Allowance:** the default of 2,048 units a byte. The cheapest coded value takes one bit, so a stereo frame of silence has at least 288 bytes of residual, plus its MP3 frame: about 1,700 units a byte. Step 3 confirms it on the silent fixture.
- **Parser:** the residuals cost about what FLAC's do; the dequantizer adds a table lookup and two multiplications a line.
- **Reading:** the file has two places of interest, the tag and the MP3 frames, so each has its own block window of 64 KiB, and the table a third. Nothing is loaded whole. A tag can have 256 MiB.
- **Memory:** about 100 bytes a lossless frame (position, size, stereo modes, results, and where its parts lie in the file). Frames are read only as far as MP3 frames and the tail need them. The decoder holds about 55 KiB a channel, the three units it has not written included, whatever the length.
- **Limits of the entropy code:** a prefix of more than 37 one bits, or a code parameter above 2^26, makes the block unreadable (`frame-invalid`). That is as far as the description is confirmed. 16-bit audio needs at most 28 bits and 2^22. Sums are unsigned 32-bit, the product with the table value 64-bit.

### 9. Fixtures and tests

#### Encodes of our own signals

With mp3HD encoder 1.5.0, 0.25 to 0.5 s each unless stated, imported by `import_mp3hd_encodes.py`. Each manifest holds the SHA-256 of the source's samples, and the test compares it with the decoded range. This is the acceptance test: bit-exact or failed.

| Encode | Path |
| --- | --- |
| The three committed ones | long blocks, mono and stereo, stereo modes 0 and 1, table |
| Clicks, stereo, 44.1 kHz, 128 and 320 kbit/s | start, short and stop blocks, all lines |
| Clicks in one channel only | channels of unlike content (the block types are equal in every granule) |
| Stereo, 32 kHz, 80 kbit/s | intensity stereo, in one band of one granule (position 3) |
| Stereo, 48 kHz, VBR; mono, 32 kHz | the other rates, changing frame sizes |
| Loud noise (the encoder refuses a full-scale one) | large residuals, long prefixes, wide products |
| Loud low tone, 320 kbit/s | large quantized values, escapes |
| Silence; one silent channel; equal and opposite channels | shortest codes, no lines, mid/side |
| Lengths around the frame and granule limits, and one sample | the tail, a last frame of one granule |
| Mostly silent, 5.5 s | two frames per entry, and frames past the last entry |
| With a comment | the text after the Xing fields |

- **Not committed:** the encodes around the size limit (about 290 MB each). Tests for `mp3hd.tag-size-limit` generate the tag as a stream, without a file on disk: one for each wording, and a complete file just below the limit without the finding.

#### Crafted files

Written by `mp3hd_model.py`, a second reader and writer in Python written from the description. It does not copy the C# code, and it can write random MP3 frames, random residuals and right checks. An independent reader written in the review of step 2 gives the same hashes for the lines and for joint stereo.

- **Paths no encode uses:** stereo modes 2 and 3, the wider mode field, mixed blocks, every pair of block types in sequence, intensity stereo with and without mid/side in each block kind, exponents outside 0 to 127, small exponents whose values wrap at 32 bits, unchecked granules, checks with a stuffed byte, tables of more frames per entry and with wrong or zero entries, no table, no stuffing, the skipped extension, the start offset, extra layers, each refused variant.
- **Damage:** a bit flipped in a lossless frame at the start of a group, inside one and past the last entry; a bit flipped in main data and in side information; a check changed; the data cut in each section; an MP3 frame removed, doubled or zeroed; stale sizes; an unsynchronized and a compressed tag; `XHD3` before another encode.
- **Their expected samples** come from the Python model and from Fraunhofer's decoder, run as a black box on the same files; the manifests record its hashes, since CI cannot run it ([decision 5](#decisions)). Limits of that comparison:
  - Joint stereo and streams of short frames compare in full. Damaged files compare only in the stretches where both are exact, since Fraunhofer's decoder falls back to silence and plain MP3 for some frames after damage.
  - It takes a crafted file only with the encoder's own header frame and with right sizes in the header.
  - For some files it gives no result. Those rest on the Python model alone, and the manifest says so.

#### Tests

- Each stage against vectors from the Python model: entropy code, lines, mapping, transform.
- A test over every unit of several fixtures: lose or break one unit and compare what is measured with the undamaged decode. The result must be equal, not only within 4 LSB.
- The usual ones: goldens, descriptions, finding coverage, fuzzing, the decoder boundary, work, memory with a large tag, two threads.

### 10. Steps

Each one pull request, sizes without fixtures and goldens.

1. **Route, header and table** (about 900 lines): `TagPayload` with unsynchronization, header, layers and table as nodes, their findings, the changed `Mp3Hd` in the host. The stream stays MP3.
2. **Residuals, lines and checks** (about 1,300 lines): the bit reader, the Golomb code, dequantizer and joint stereo, the pairing of frames, the decision whether the data belong, lossless frames as nodes, the tally, two series; the Python model; the encodes.
3. **The decoder** (about 1,200 lines and 60 KB of tables): generator, mapping, transform, trims; the stream becomes "mp3HD"; bitrate and compression ratio; both articles; work weights. Done when every encode is bit-exact.
4. **Damage** (about 700 lines): first, data that end after the first granule of a frame while the MP3 stream goes on (the unit is written with 576 samples today, so that all that follows is 576 samples early; both granules are to be decoded, the second without a residual, and the unit withheld); spans, the core alone, finding the place again, changed files, crafted fixtures, the test over every unit, the table audit.

Steps 1 and 2 do not touch `--measure`. If 0.6 has to close early, they stand on their own.

### 11. Numbering after lost or repeated MP3 frames

Status: design for 0.6 (part 6 of [measured-bound.md](measured-bound.md#parts-and-order)), decided on 2026-12-27, built. The [decisions](#decisions-on-the-numbering) stand at the end.

**The problem:** a number too low or too high pairs every later MP3 frame with the wrong lossless frame. The checks then fail to the end of the stream, or most of them do and the data "do not belong".

**The approach:** each MP3 frame has an **offset**, its number less its place in the file. The offset is 0 in an undamaged file and changes only where frames are gone or repeated. The parser follows it through the stream and, where the checks stop holding, looks for the one offset whose checks hold. A wrong offset pairs wrong lines with a residual but never moves the time line, which the lossless frames give.

#### What ties a unit to its MP3 frame

A check is the low bits of the lines' sum plus the residual's sum. With both sums kept, an offset is tried with two additions a frame, without reading anything again.

| Signal | Checks that hold with a wrong offset | Longest row of them |
| --- | --- | --- |
| Sound throughout (4 encodes of 101 to 252 frames, 10 wrong offsets each) | 0 to 5.6 % (1.5 to 1.6 % expected from the bits kept, 7.5 on average) | 16 bits |
| Nearly silent (2 encodes of 8 frames) | nearly all | 96 bits |
| Tone that repeats after n frames | all, at multiples of n | no limit |
| Digital silence | all | no limit; counts as 0 bits |

- **Only a difference counts.** A check that holds is evidence against another offset only where it fails under that one. In silence and for a periodic tone the evidence stays at 0, however long the row is.
- **An offset is proven against each rival by 32 bits** of such checks, about 4 to 5 granules, without a failed one between. For random data that is 1 in 4 billion for each rival; counting one bit less per check, as measured, and 50 candidates, about 1 in 5 million for a search. Today's rule asks for the same 32 bits, but against one rival only, the MP3 frame before, which is why two frames cut from a tone that repeats mirrored can pass.
- **The first and the last offset** need no checks:
  - the first is 0 where the information frame is there;
  - the last follows from the sample count. All 52 encodes at hand have 2 + (samples + 1,201) / 1,152 MP3 frames, rounded down, the information frame included (1,201 is the MP3's delay, as its Original File Length block states). The number of frames found then gives the last offset, at constant bitrate too, where the table's places say nothing;
  - where the last offset is 0, all frames are there, so the first is 0 too, also without the information frame;
  - where all sizes fit, the last is 0 without the formula.

#### The search

- **When:** the numbering runs where a check failed, sync was lost or a size does not fit, never in an undamaged file. In it, a search starts at a failed check and at a run of frames after lost sync.
- **Candidates:** 8 on either side of the present offset, of the number that today's rules give a run after a gap (the table's places counted from the front, or the distance), and of the last offset. At most 51.
- **Order:** none. All candidates are held against each MP3 frame in turn, and the first one proven against all others wins. If two agree, neither is ever proven.
- **Where it changes:** at the first frame of the winner's unbroken row. Numbers left out get no MP3 frame; a number given twice keeps its first frame.
- **No winner** up to the end of the run: the run keeps its present number, as today.
- **After it,** the parser follows the new offset from the end of the proof. So each MP3 frame is in one search at most.
- **Places counted from the end of the table** add nothing to the last offset and are not used.

**What is measured.** Where a size does not fit or a search changed the offset, a unit is measured only if its offset is proven on both sides, each within the stretch of that offset and without a failed check between:

- by 32 bits at or before it, or by the first offset;
- by 32 bits at or after it, or by the last offset.

A number whose lossless frame lies past the last one read fails there. Where the reading ended before the lossless frames that the sample count needs (cut or unreadable data), it says nothing instead: nothing is known there, and failing would tell numbers apart that the data cannot. For the same reason the last offset anchors no proof there, so that a change hidden past the list, which cancels an earlier one, proves nothing.

The cost: rivals up to 64 frames past a short list cannot be ruled out, so where numbers need a proof, up to the 64 MP3 frames (1.7 s at 44.1 kHz) before its end are mostly left out.

Today's rule looks only forward, which is enough while a number, once wrong, stays wrong. The rivals here are the 64 offsets on either side (1.7 s at 44.1 kHz), those of the stretches before and after, and the last one: a signal that repeats within that time proves nothing.

**Digital silence** needs no proof: where the residual and the lines of both granules are all zero and the check is 0, the unit is the same with every MP3 frame that is silent ([decision 3](#decisions-on-the-numbering)).

**Work and memory**

- One more walk over the MP3 frames for their sums; the lossless frames are read a second time only where numbers changed. A damaged file takes at most about twice today's parser time.
- The parser has no work allowance; the decoder's work does not change. In a search a frame costs at most 102 comparisons and 5,100 additions, and the proof about 270 comparisons in each direction, of the order of reading the frame itself. The total is linear in the number of frames, also for crafted input, and both loops check the cancellation token.
- About 30 bytes for each MP3 frame, 4 MB for an hour of audio, and one table of 51 × 51 numbers. An undamaged file keeps only the lossless frames' sums, 16 bytes a frame.

#### What each damage costs

A trial of this design outside the repository: 12 damages of each kind in each of 12 encodes (7 committed), today's code and the trial on the same damaged files. Share of the samples left out; a file reported as "do not belong" counts as 100 %, the number of such files is in brackets.

| Damage | 3.4 to 4 s (3 encodes), today | then | About 1 s (3 encodes), today | then | Mostly silent, 5.5 s, today | then |
| --- | ---: | ---: | ---: | ---: | ---: | ---: |
| One frame removed | 35 % (9 of 36) | 6 % | 42 % (9) | 23 % | 35 % (2 of 12) | 8 % |
| One repeated | 34 % (9) | 5 % | 39 % (9) | 19 % | 35 % (2) | 7 % |
| 2 to 8 removed | 35 % (9) | 8 % | 42 % (9) | 28 % | 35 % (2) | 9 % |
| 2 to 8 repeated | 37 % (7) | 5 % | 36 % (9) | 14 % | 38 % (3) | 10 % |
| One removed, another repeated, same size | 51 % (15) | 10 % | 54 % (13) | 33 % | 28 % (3) | 10 % |
| Bytes inserted | 50 % (14) | 5 % | 55 % (12) | 20 % | 53 % (3) | 6 % |
| Cut inside | 57 % (15) | 9 % | 61 % (15) | 30 % | 56 % (3) | 11 % |
| Cut at the end | 46 % | 47 % | 53 % | 55 % | 54 % | 49 % |
| MP3 header bit flipped | 4 % | 4 % | 16 % | 17 % | 3 % | 3 % |
| Table bit flipped | 4 % | 3 % | 2 % | 0 % | 5 % | 0 % |
| mp3HD header bit flipped | 2 % | 1 % | 5 % | 3 % | 5 % | 0 % |
| Information frame gone | 2 % | 0 % | 7 % | 0 % | 9 % | 0 % |
| Information frame and up to 5 after it gone | 92 % (33) | 6 % | 92 % (33) | 21 % | 92 % (11) | 8 % |

- **The cost is a fixed time for each change, not a share:** about 7 units, 0.17 to 0.19 s in this trial (about 0.3 s for a removed frame as built, with the measured bound, below). That is the lost unit, the frames that read main data from it, about two units of proof on either side, and the 2,880 samples after. In three encodes of 25 to 30 s a removed frame or inserted bytes cost 0.8 to 0.9 % (today 77 and 60 %, with 14 of the 30 files reported as MP3).
- **Clips of 10 to 12 frames** gain nothing in most cases (one frame removed: 62 % today, 63 % then): 7 units are most of the file. The committed encodes are mostly that short, which also raises the averages of the earlier campaign (67 % after a removed frame).
- **A cut at the end** loses the audio behind the cut, 47 % on average at a random place. Nothing can give that back; what is left out before the cut is about 2 units.
- **Measured wrong:** none from a wrong number, in 1,872 cases with 64 offsets on either side (in the trial also in the search; the table above) and 5,148 with 8. Two cases in which the first audio frame changed places with another are wrong today and stay so.
- **Periodic signals:** no long tone was among the encodes, so the search and the proof also ran on made-up sums, with one to three places of 1 to 80 frames removed or repeated, 3,000 cases a signal:

| Made-up signal | Cases with a wrong unit measured, 64 rivals on either side | with 8 | Units kept, 64 | with 8 |
| --- | ---: | ---: | ---: | ---: |
| Random | 0 | 0 | 89 % | 90 % |
| Exact repeat after 1 to 40 frames | 0 | 0 | 4 % | 28 % |
| The same sums with other lines after 1 to 40 frames | 1 | 50 | 4 % | 29 % |
| The same, with a few other sounds | 2 | 38 | 24 % | 46 % |
| Digital silence with a few sounds | 0 | 0 | 40 % | 41 % |

- Every wrong case looked at had two or more damages, one of them a shift by a whole number of repeats.
- **"Do not belong"** went from 576 to 128 of the 2,448 files (the kinds above and four more). 105 of the 128 come from the one wholly silent encode, which has no check to compare, so that the sizes must fit, as today. The other 23 are clips of 10 to 12 frames, mostly with a cut that leaves too few frames.

#### What stays unmeasured, and the findings

- **Unmeasured:** the fixed time above; stretches between two proofs in which every check holds for several offsets (constant and periodic signals: after one damaged place such a file can lose nearly everything, more than today); a run between two gaps in which nothing is proven.
- **Can still pass:** two changes that cancel each other out inside a stretch where no check fails. That needs two damages and a signal whose sums repeat exactly, over more than 64 frames or with offsets that cancel out.
- **Can still pass, as before the numbering:** an MP3 frame replaced by another where no check can object, which is the first one (it has no lossless frame) and one whose lossless frame is lost. In the review's damage campaigns, two swapped frames of a 128 kbit/s encode also left 170 samples measured 77 LSB off. Two cases of copied frames that did the same are gone since a failed check leaves out the frames that share main data with its frame: there a garbled frame had passed its own check.
- **`mp3hd.data-mismatch`** keeps its rule, more than half of the checks, over the new numbers. It no longer comes where only the numbers were wrong and a run of frames is long enough to be proven.
- **`mp3hd.checksum-mismatch`** counts the damaged frames only, and `frames-missing` and `position-lost` no longer come for bytes inserted into the MP3 part. `size-mismatch` stays.
- **New: `mp3hd.frames-renumbered`** (warning), once: from which MP3 frame on a search found other numbers than the table or the distance gave, and how many frames are missing or repeated at or before it (the checks cannot tell a place more closely than their first failure). A number that only the table or the distance gives is not reported, nor one of theirs that the search confirms.
- **The end of the audio:** where the last number is known, a stream with a frame gone from its middle is not a cut one, so the lossless frames past its last MP3 frame are decoded again.

#### With the measured bound

Built on part 2 (MPEG audio) of the [measured bound](measured-bound.md), which changed what a unit leaves out:

- **A unit whose number is not proven is doubtful** like one with a wrong CRC: the reason is "damaged data", and the unit, the granule (576 samples) before it and the 2,880 samples after it are left out. The granule before is part 2's: the transform of a doubtful frame reaches into it.
- **So a change of the numbers costs one granule more** than the trial's figures above, which were taken before part 2. Neighboring unproven units overlap, so it counts once for each stretch.
- **As built,** a removed frame costs about 0.3 s (13,824 samples at 44.1 kHz in one encode), a repeated one about 0.23 s and inserted bytes about 0.16 s.
- **The frames the numbering takes** are those part 2's frame loop finds; its pinned sample counts are taken on that base.

#### Build plan

One pull request, about 350 new lines and 80 fewer, without tests.

| File in `src/Encspect.Formats.MpegAudio` | Change |
| --- | --- |
| `MpegAudioParser.Mp3HdNumbering.cs`, new, about 280 lines | sums, candidates, search, proof on both sides |
| `Mp3Hd/Mp3HdFrames.cs` | keeps the residual's sum and the check's width; `IsTelling` and `SumsBefore` go |
| `MpegAudioParser.Mp3HdFrames.cs` | `PlaceRun` proposes a number instead of fixing it; the frames are read again after a change; the cut rule; the finding |
| `MpegAudioParser.Mp3HdDecoding.cs` | `ProvenFrames` goes, the proof comes from the numbering |

**Tests that fail without it:**

- In `Mp3HdDamageTests`: "frame removed", "frame doubled" and "bytes inserted" no longer allow `data-mismatch` for encodes of 40 frames or more, and the samples kept in `Each_sign_of_damage_leaves_out_what_it_makes_doubtful` rise.
- New damages there: two frames removed, one removed with another repeated, a cut inside, the information frame gone with frames after it. Each states the samples kept.
- The search on sums alone, without a file: random sums, sums that repeat after 1, 2, 12 and 40 frames, silence, the right offset outside the window. What it proves must be right.
- The formula for the number of MP3 frames, over every committed encode.
- Time for a long stream in which every check fails (`Mp3HdBuilder.Repeated`), on GitHub.

**With part 2 (MPEG audio) of the measured bound,** which merges first and changes the same parser:

- It changes the lines of `FeedMp3Hd` where a unit becomes suspect, and gives units with an unproven number the reason "damaged data". The proof is read there from another source, a few lines above, so a conflict is small.
- It also changes which frames the parser finds after damage (free format, a frame that holds the next one's header). The numbering takes the frames as found, but its pinned sample counts must be taken after the merge.
- Both touch the damage table of this document and the mp3HD part of [mpeg-audio.md](../formats/mpeg-audio.md#mp3hd).

#### Decisions on the numbering

Option A was chosen in all five.

1. **Build it?** A: as designed. B: leave today's rule, which measures nothing wrong but loses a third to a half of a file, or all of its lossless audio, after one lost MP3 frame. Chosen: A. The gain is large for every file longer than a second.
2. **The number of MP3 frames from the sample count,** which is a habit of the encoder 1.5.0 and not a rule of the format. A: use it. B: only the sizes. B leaves out one to three units more at the end of a damaged file, and where only the information frame is gone 5 to 26 % in place of 0 % in the first two groups above. If another encoder counted differently, A would mostly cost the same units. Chosen: A.
3. **Digital silence without a proof.** A: measure it. B: leave it out. With B the mostly silent encode loses 29 % after a removed frame, as against 7 %. Chosen: A; a wrong unit would need a residual of only zeros beside lines that are not.
4. **The new finding.** A: `mp3hd.frames-renumbered`. B: only `size-mismatch`, which does not say where. Chosen: A.
5. **How strict the proof is.** A: 32 bits, against 64 offsets on either side. B: 32 bits, against 8: up to one unit less lost at a change and much more kept of periodic signals, but 88 wrong cases above in place of 3. C: 16 bits: about one unit less again, but 16 bits were seen to agree by chance. Chosen: A.

### Decisions

Made on 2026-12-24, the first by the lead, the others as recommended.

1. **Sources in public text,** as for mp3PRO: the clean-room description, the fixtures and the black-box comparison with Fraunhofer's mp3HD decoder.
2. **One stream named "mp3HD", lossless, and `--measure` on the restored samples,** as DTS-HD Master Audio is named and a WavPack pair measured.
3. **"Verified" never says yes for mp3HD,** since the checks do not cover the samples.
4. **Where lossless data are lost, the core alone is written** and left out of the measurements, instead of silence or a jump in time.
5. **Fraunhofer's decoder runs on the crafted files as a black box,** and the manifests record the hashes of its output.
6. **The parser reads residuals and compares the checks in every analysis.** The cost is about 12 seconds for an hour of stereo (measured with step 2: 2 s on top of the MP3 analysis for 10 minutes, two cores), and the report says the same with and without `--measure`.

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

"hd3" is the working name in Thomson's patents. US 8,731,946 describes an hd3 file as an MP3 file plus data that restores its source bit by bit, for one or two channels, 32, 44.1 or 48 kHz and 16 bits, which are the limits the mp3HD tools' readme gives. For the study, that hd3 is mp3HD was an inference from this match and from the dates. The lossless data in the fixtures start with the three letters "hd3".

| Source | What it states about the bit stream | What is missing |
|---|---|---|
| [US 8,731,946](https://patents.google.com/patent/US8731946B2/en) (priority 2008-06-02: application 08157417.0, published 2009-12-09 as [EP 2131590 A1](https://patentimages.storage.googleapis.com/da/f7/47/4d4cea4b54da73/EP2131590A1.pdf), Deutsche Thomson OHG, read in full on 2026-12-24, the same description as the US text), file format, streaming and cutting. Its Table 1 gives a width only for the two flags `FileMode` and `MuteIfFirstSuperFrame` (1 bit each) and "X" for every other field; [0050] names an optional "hd-data" section for sources of up to 24 bits and 192 kHz, beyond the limits of the mp3HD tools (16 bits, 32 to 48 kHz) | The closest to a format description. The sections of an hd3 file: an ID section with file mode, length and CRC in the ancillary data of a silent MP3 frame, after a Xing or VBRI header where there is one; the MP3 data, whose sync words may be scrambled; the lossless data, optionally unsynchronized; optional ID3v2 and ID3v1 tags. Header fields by name: original file length, file mode, a flag for a cut file, the frames and samples to mute, a checksum of the previous super frame | Most field widths (given as "X"), field positions, signatures, the CRC, everything inside a lossless frame. It speaks of "the current version" of a format still in development, and does not say that the data is in an ID3v2 frame |
| [US 8,620,671](https://patents.google.com/patent/US8620671B2/en) (priority 2008-03-05), mapping in two steps | The mapping from MP3's hybrid filter bank to an integer MDCT through an intermediate domain, with the formula of its phase term, the structure of its matrices and the total size of the tables (12,664 bytes) | The tables' values, their word lengths and the rounding |
| [US 9,093,065](https://patents.google.com/patent/US9093065B2/en) (priority 2006-09-20), mapping in one step | An encoder and decoder for lossless coding on top of MP3: integer MDCT with MP3's frame advance, line count and window switching, predicted from the mapped and rounded MP3 lines | The residual's code, the integer MDCT's steps, the inverse quantizer's arithmetic |
| [US 8,566,083](https://patents.google.com/patent/US8566083B2/en) (priority 2009-09-04), decoding with less power | The order of the bit-exact decoder's steps, with an entropy decoder for the residual | Which entropy code; mp3HD is not named |
| [US 8,326,639](https://patents.google.com/patent/US8326639B2/en) (priority 2006-07-18), data structure | The contents of a header and of frames: ID, header length, optional fingerprint, mode, side information (codec delay, original length, word size, sample rate, MP3 frames per block), a cue point table; frames with an optional sync word and a length | No width, value or signature. It offers several arrangements (one, two or three files, streaming) and does not say which one shipped |
| [US 8,326,618](https://patents.google.com/patent/US8326618B2/en) and [US 8,428,941](https://patents.google.com/patent/US8428941B2/en) (priority 2006-05-05) | An older, different design: a residual in the time domain, whitened by finer quantization of the spectrum and by prediction with a filter derived from MP3's scale factors, coded with Golomb-Rice codes in the preferred form of the second | Tables and syntax. Nothing says the product uses it |
| [US 2009/0306993](https://patents.google.com/patent/US20090306993A1/en) (priority 2006-07-24) | A third design: an integer MDCT per subband of MP3's filter bank, with one residual in the frequency and one in the time domain | As above |
| [HydrogenAudio thread](https://hydrogenaudio.org/index.php/topic,70548.0.html), [knowledge base](https://wiki.hydrogenaudio.org/index.php?title=Mp3HD), [Wikipedia](https://en.wikipedia.org/wiki/Mp3HD), [Network World](https://www.networkworld.com/article/789402/applications-thomson-pumps-up-volume-with-tools-for-mp3hd-lossless-codec.html), [RareWares](https://www.rarewares.org/rrw/fhgmp3hd.php) | Users' and press statements: the data is in the ID3v2 tag, whose limit is 256 MB; the lossless part gets smaller as the MP3 bitrate rises; tag editors have removed it | No layout |

- **No paper** on mp3HD or hd3 was found, in the AES library's search results or elsewhere.
- **No published specification** was found. Wikipedia says that the website, the specification and the encoder were no longer available in April 2013.

### The method, as the patents describe it

What US 8,731,946 says of the hd3 codec narrows the choice between the three designs. Bit-exact reconstruction needs state from three previously decoded MP3 frames because of "the mapping processing" of application EP 08102308.7. That application is the priority of US 8,620,671, which names the mapping from MP3's filter bank to an integer MDCT for lossless coding as a main use.

The format's own steps, from the clean-room description, are under [How a frame is decoded](#how-a-frame-is-decoded).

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

The claim is in [a blog post of 2009-03-25](https://daniel.haxx.se/blog/?p=635), without a source for it. In the HydrogenAudio thread a user says the same of the principle, with MP3 as the core.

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
- **Since then:** the clean-room description answers the open points about the format. What it leaves open does not change the 16-bit output: the content of the extra layers, some header fields and two refused variants ([What is named and not decoded](#5-what-is-named-and-not-decoded)).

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
- **Fraunhofer's integer MDCT:** Google lists [US 7,873,227](https://patents.google.com/patent/US7873227B2/en) (term 2028-05-29) and [US 7,917,564](https://patents.google.com/patent/US7917564B2/en) (term 2028-08-04), both with international filings of 2004-09-28, as active. Their fee records and counterparts were not found on the parts of the pages read.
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

This was built first; step 3 of the design has replaced it (#614).

**Reliable once a fixture confirms the frame ID:**

- **The name:** an ID3v2 frame with the ID `XHD3` in the tag before the MP3 stream is "mp3HD lossless data (not decoded)". The format stays MP3 and lossy, since that is what Encspect decodes.
- **Position and size:** the frame's offset and length from its ID3v2 header, its flags, and the tag's version. The readme says that version 1.5.0 of the encoder changed its default tag version to ID3v2.4, so both ways to write a frame's size can occur (plain in ID3v2.3, syncsafe in ID3v2.4), and the tag parser reads both.
- **Shares:** the lossless data as a share of the file, and its average bitrate over the duration of the MP3 stream, stated as computed from these two.
- **The audio it goes with:** the encoder's readme limits it to 32, 44.1 or 48 kHz, mono or stereo, which of MP3 means MPEG-1 Layer III. The first stream after the tag decides. Where it is Layer I or II, MPEG-2 or 2.5 (half-rate mp3PRO and MP3+V included, judged by the core's rate) or another format, a warning (`mp3hd.unexpected-stream`) says the data probably do not belong to this audio: "probably", since these are the tool's limits and no public source says what the format allows. MP3 Surround and full-rate MP3+V are warned about too, with the fact that no known encoder writes both (the lead, 2026-12-24: the mp3HD encoder takes mono or stereo WAV and has no surround or PlusV option, and the encoders of the other two write no lossless data). Both parts stay in the report, since each original decoder still reads its own.
- **The MP3 stream** as in any other file, with its own figures. File size divided by duration is not the MP3 bitrate here, and an overall bitrate should not suggest it.

**What the report must not claim:**

- **That the file is lossless or intact.** Without reading the data, whether they still belong to the MP3 stream cannot be checked. The patents mention a CRC, but not over what or where.
- **Sample rate, channels or bit depth of the lossless audio.** The readme limits the encoder to 16 bits, mono or stereo, and 32, 44.1 or 48 kHz. That is a property of the tool, for the article, not a field of the file.
- **Measurements of the lossless audio.** Cutoff, levels and loudness are the MP3 stream's, and the report should say so where it names the extension.

**The encoder's delay:**

- The MP3 stream carries the encoder's delay and padding like any other, so its frames hold more samples than the original.
- US 8,428,941 describes a preferred form that puts the delay and the original length in the ancillary data of the first one or two MP3 frames and in the first lossless frame, and US 8,731,946 an ID section with the length. Neither gives a layout, so Encspect reports only what a Xing, Info, LAME or VBRI header or an iTunSMPB comment states, and otherwise the untrimmed count.
- **Since then:** the header of the lossless data gives the original's sample count, and the decoder's delay is known ([The length](#the-length)).

**ID3v2's size limit:** the tag's size field has 28 bits, at most 268,435,455 bytes. mp3hdEncoder 1.5.0 ended all 11 test files of our own signals that would have gone beyond the limit there, MP3 stream included, with exit code 0 and no message. For example, of 30 minutes of noise at 44.1 kHz stereo 1,713.8 s remain, the tag has 268,414,756 bytes, and Xing's frame count and the Original File Length block state the shortened length. Encspect does not read the lossless data, so it judges by the tag's size alone and says no more than "may". At 28 minutes (tag 263,131,067 bytes) the file is complete. So a tag with mp3HD data that ends less than 64 KiB below the limit is noted (`mp3hd.tag-size-limit`, info): the recording may be cut short. Not where an Original File Length block states a count that is no multiple of 1,152 samples, since the encoder cuts at whole frames, so that file is complete. A warning for a certain cut needs the lossless data's header and table. **Since then:** they are read, and the rule is the design's ([At ID3v2's size limit](#at-id3v2s-size-limit)).

**Damage:** a frame that runs past the tag or the file is a finding of the tag parser already. A file whose frame a tag editor removed is an ordinary MP3 file, and nothing is left to report.

**Fixtures:** short encodes of the project's own signals (stereo with constant and with variable bitrate, mono), with the tool's hash in the manifest, and hand-built tags for a truncated frame and for ID3v2.3 beside ID3v2.4. The lead decided on 2026-12-10 that encodes may be committed.

### What to try next

The study's list, with what became of it.

1. **The license prompt:** done. Accepted for ordinary encodes on 2026-12-24.
2. **The archived pages** of the former site ([the format's page](https://web.archive.org/web/20130216021454/http://www.all4mp3.com/learn/mp3HD.php), [the tools' page](https://web.archive.org/web/20130322024023/http://www.all4mp3.com/tools/mp3HD-tools.php)): done. The lead looked at them on 2026-12-24 and found no documentation of the bit stream; they lead to a download form, which the archive cannot submit.
3. **Asking Fraunhofer IIS** for the specification, with the permission to implement a decoder from it. Not done. A specification would still help with the extra layers and the unknown fields.

The study ended with: without a specification, decoding belongs under "Not planned". The lead decided otherwise on 2026-12-24.
