# The MPEG-2 multichannel extension bitstream and multilingual channels

Status: design of 2026-12-24, with the lead's [decisions](#decisions-for-the-lead) of that day. All three pull requests are built: 1 (the extension file and the pair), 2 (the main channels decoded) and 3 (the multilingual channels). Plan 0.6, "The MPEG-2 multichannel extension bitstream and multilingual channels" ([plan.md](../plan.md)). Written at `main` 0db0d7ce6.

An MPEG-1 Layer II frame can carry the data of further channels in its ancillary data (ISO/IEC 13818-3 2.5). Where they do not fit, they continue in a second file, the extension bitstream. Encspect reads and decodes the part in the base frames today; this design adds the second file and the multilingual channels, up to seven further programs coded beside the main ones.

## In short

- **The second file is simple:** a chain of frames of 5 to 2,047 bytes, each with a sync word, a CRC and its length, one for each base frame. Its data are the continuation of the base frame's multichannel data, bit by bit.
- **It can be checked:** all eight Layer II conformance streams with an extension were decoded for this design with a throwaway script. Every main and every multilingual channel is within 1 LSB of 16 bits of its reference ([What the streams confirmed](#what-the-streams-confirmed)).
- **The reconstruction needs nothing new for the main channels.** New are the reading of the second file, the joining of the two parts and the multilingual channels, which are plain Layer II channels.
- **Nothing numbers the frames.** Base and extension frames pair by their order alone, so a lost extension frame can shift every pair after it without a checksum noticing. That is the one hard part of the design ([Pairing](#pairing)).
- **An encoder writes such files:** Philips' `pub_enc.exe`, which the repository already uses, so fixtures come from a real encoder.
- **Multilingual channels also occur without an extension bitstream.** The Philips encoder writes them into the base frames, which two sentences of today's docs rule out ([What today's code and docs get wrong](#what-todays-code-and-docs-get-wrong)).
- **Three pull requests**, about 1,900 lines of C# without tests ([Pull requests, in order](#pull-requests-in-order)).

## Scope

- **In:**
  - the extension bitstream of a Layer II base stream, found as a companion file (`x.ext` beside `x.mp2`) and recognized when opened alone;
  - decoding the main channels of a stream whose multichannel data continue in it;
  - the Layer II multilingual channels, at the full and at half the sample rate, with and without an extension bitstream.
- **Out**, each with the trigger that brings it back:
  - Layer I and Layer III with the extension (test22 and test23 of ISO/IEC 13818-4): the parser does not read their multichannel data at all. Trigger: the item that reads them;
  - multilingual channels coded in Layer III under a Layer II base (2.5.1.22, 2.5.1.23): counted and named, not decoded. Trigger: a file that has them. No conformance stream has them and no encoder at hand writes them;
  - playing a multilingual channel in place of a main one: a player's choice, not the stream's;
  - copyright identification data beyond what the parser reads today.

## Sources

| Source | What it gives |
| --- | --- |
| ISO/IEC 13818-3:1998, 2.5 | syntax and semantics of both parts, and the reconstruction |
| ISO/IEC 11172-3:1993, Tables B.1 and B.2; 13818-3 Table B.1 | scalefactors and bit allocation tables |
| ISO/IEC 13818-4:2004 | the conformance streams, their reference PCM and the accuracy criterion (7.4, 7.4.1) |
| mctoolamed | a second decoder, run as a black box; its source was not read |
| Philips `pub_enc.exe` 2.5 | an encoder, run as a black box under Wine |

Clause numbers below without a standard's name are those of ISO/IEC 13818-3:1998. The syntax was read from the page images, not from recognized text.

## What the extension holds

### The extension frame

The extension bitstream is a sequence of `ext_frame()` (2.5.1.1.2). For Layers I and II a frame is `ext_header`, `ext_data` and `ext_ancillary_data` (2.5.1.5).

| Field | Bits | Clause | Meaning |
| --- | --- | --- | --- |
| `ext_syncword` | 12 | 2.5.1.10, 2.5.2.10 | 0x7FF. The base stream's sync word is 0xFFF, so neither can be taken for the other at the same bit |
| `ext_crc_check` | 16 | the same | a CRC that is always there. It covers the 128 bits from `ext_length` on; the text says fewer where the data end earlier, which the encoder does not follow ([as built](#as-built-pull-request-1)) |
| `ext_length` | 11 | the same | the bytes of the whole extension frame, header included, so at most 2,047 |
| `ext_ID_bit` | 1 | the same | reserved, 0 |
| `ext_data` | varies | 2.5.1.12.3 | the continuation of the base frame's multichannel data |
| `ext_ancillary_data` | the rest | 2.5.1.11, 2.5.2.11 | what `ext_length` leaves after the header and the data |

- **The header is 40 bits**, so an extension frame's data start on a byte.
- **A header alone is a legal frame** of 5 bytes, for a base frame that needs no continuation (2.5.2.13).
- **The CRC protects little:** the length, the reserved bit and the 116 bits after them. The rest has no check.

### The joined data

For Layer II the multichannel data of one frame are one string of bits in two parts (2.5.1.12.3):

1. the base frame's part: from the end of the MPEG-1 audio data to the end of the frame, less the `n_ad_bytes` of MPEG-1 ancillary data at its end (2.5.1.9);
2. `ext_data`.

- The break may fall anywhere, in the middle of a field too. The base part holds at least the multichannel header (2.5.2.1).
- The joined string is `mc_header`, `mc_error_check`, `mc_composite_status_info`, `mc_audio_data`, `ml_audio_data` (2.5.1.12.1): the multilingual data come last, so they are the first to spill.
- `mc_error_check` covers the multichannel header and side information as far as the scalefactor selection of the main channels (2.5.2.14). It covers no scalefactor, no sample and nothing of the multilingual data.
- A base frame and its extension frame together hold 1,152 samples of each main channel, 12 of the LFE and 1,152 or 576 of each multilingual channel (2.5.2.1).
- **Other layers:** a Layer I base spreads its multichannel data over three base frames and one extension frame (2.5.1.2, 2.5.1.12.3).

### The header fields that announce it

In `mc_header` (2.5.1.13, 2.5.2.13), all read by the parser today:

| Field | Bits | Meaning |
| --- | --- | --- |
| `ext_bit_stream_present` | 1 | an extension bitstream exists. A change of its value within a stream may make a decoder reset |
| `n_ad_bytes` | 8 | the MPEG-1 ancillary bytes at the end of the base frame; read only where the bit above is set |
| `no_of_multi_lingual_ch` | 3 | 0 to 7 multilingual channels |
| `multi_lingual_fs` | 1 | 1: they are coded at half the sample rate |
| `multi_lingual_layer` | 1 | 0: Layer II, 1: Layer III. Under a Layer I base they are always Layer II |

### The multilingual data

`ml_audio_data` for Layers I and II (2.5.1.18, 2.5.2.18), in this order:

1. the allocation of each subband and channel, 2 to 4 bits;
2. `scfsi`, 2 bits for each allocated subband and channel;
3. the scalefactors, 6 bits each;
4. the sample codes: 12 groups of three samples at the full rate, 6 at half rate, by subband and then channel, grouped as Layer II groups them.

- **Tables:** 11172-3 Table B.2a at 48 kHz and B.2b at 44.1 and 32 kHz, whatever the bitrate; at half rate 13818-3 Table B.1, the table of MPEG-2's low sampling rates, which `Layer2AudioData` has as table 4.
- **Reconstruction:** that of a mono Layer II channel. No crosstalk, prediction, dematrixing or de-normalization applies.
- **No check** covers any of it, but for the bits that fall into the extension CRC's first 116.

## What the streams confirmed

Run on the ISO/IEC 13818-4 streams, their reference PCM, mctoolamed and encodes of `pub_enc.exe`, with throwaway scripts that are not committed.

### The eight Layer II streams

| Stream | Base frames, extension frames | Extension frame bytes | Frames whose side information continues in the extension | Largest difference from the reference, LSB of 16 bits, before rounding |
| --- | --- | --- | --- | --- |
| test07 | 27, 27 | 384 | 0 | at most 1.002 (truncated reference) |
| test08 | 123, 123 | 768 | 121 | at most 0.59 |
| test10 | 27, 27 | 2,047 | 0 | at most 1.002 (truncated reference) |
| test12 | 20, 20 | 1,152 | 0 | at most 0.59 |
| test13 | 39, 39 | 2,046 | 39 | at most 0.59 |
| test17 | 27, 27 | 768 | 0 | at most 1.002 (truncated reference) |
| test20 | 27, 27 | 5 to 719 | 0 | at most 0.59 |
| test21 | 30, 30 | 710 to 1,385 | 12 | at most 0.59 |

The last column covers all main channels, the LFE and the multilingual channels. Its figure is the largest of its group, the streams with rounded or with truncated references.

- **The chain:** in every file the frames follow each other from byte 0 to the last byte, `ext_ID_bit` is 0 and every extension CRC holds.
- **Header-only frames:** test20 has two of 5 bytes. Their CRC covers the 12 bits there are.
- **The joining:** read as one string, the multichannel CRC holds in every frame of all eight, wherever the side information crosses into the extension. No frame's data run past the joined string.
- **The base part's end:** `n_ad_bytes` is 25 in test10, 1 in test12, test20 and test21, and 0 in the others, and the joining depends on it.
- **Only the multilingual data spill in test12:** its main channels lie in the base frames whole.
- **Left-over bits** after the data: 1 to 65, and about 2,800 to 3,900 in test12. In test07, test10 and test17 some are not zero, so they are no sign of damage.
- **Multilingual channels:** test10 has seven at 48 kHz and test12 seven at 24 kHz, half its rate. All fourteen agree with `testNN_m1.pcm` to `_m7.pcm`.
- **mctoolamed** agrees with the references on both too, once its clipping is allowed for.

### Pairs shifted by one frame

Extension frame i + 1 joined to base frame i, to see what a decoder can notice:

| Stream | Pairs that show an error |
| --- | --- |
| test13 | all |
| test08 | 34 of 39 tried |
| test21 | 21 of 29 (12 by the CRC, 9 by data that run past the end) |
| test10 | 18 of 26, by data that run past the end |
| test20 | 12 of 26, by data that run past the end |
| test07, test12, test17 | none |

Where the side information ends in the base frame, the multichannel CRC says nothing about the extension.

### The encoder

- **Extension:** `pub_enc.exe` writes `out.ext` when the total bitrate (`-b`) is above the MPEG-1 bitrate (`-B`). Tried with 3/2 and LFE at 448, 640, 900 and 1,002 kbps over 384, and 384 over 192; in the last every frame's side information continues in the extension. Every CRC of both kinds holds.
- **Multilingual channels:** `-g` codes them from a file `in.aiff.ml`: tried with one and seven at the full rate and two at half rate with an extension, and **two without any extension bitstream** (`-b 384 -B 384`).
  - The input is an AIFF file whose samples must be little-endian.
  - `-v 0` writes empty files; `-v 1` works.
- The script's decode and mctoolamed's agree within 0.5 LSB on all of them.

### mctoolamed as a black box

- It writes the multilingual channels to `<output>.ml`, 16-bit little-endian PCM without a header, interleaved.
- It clips, and its exit code is 1 on success too.
- It crashes where the extension file is missing, and stops at the first extension frame that is cut or whose sync word or CRC fails.
- It pairs by order alone: with extension frame 10 of test08 removed, 109 frames fail their multichannel CRC and it never finds the pairing again.

So it is a reference for whole pairs, not for damaged ones.

### Layers I and III, for the record

- **test22 (Layer I):** 20 extension frames for 60 base frames, as 2.5.1.12.3 has it. Every extension CRC holds.
- **test23 (Layer III):** 342 frames of 960 bytes, the last cut by 640 bytes. Every one stores an extension CRC of 0, and none holds.

### What rests on the text alone

- `ext_ID_bit` set to 1;
- the extension CRC of a frame whose data end before the 128 bits (settled by the encoder's pairs, [as built](#as-built-pull-request-1));
- multilingual channels in Layer III, and under a Layer I base;
- `ext_bit_stream_present` changing within a stream, and whether a base frame that clears it has an extension frame;
- multilingual channels at 32 and 44.1 kHz (Table B.2b), and at half of those rates. The encoder can write them; the fixtures of [pull request 3](#pull-requests-in-order) settle it.

## What exists today

- **The parser** reads the multichannel header, side information and its CRC from the base frame (`Layer2Multichannel`), decides over the whole file whether the ancillary data are the extension (`DecideMultichannel`) and plans the decoding (`PlanFor`). A stream with `ext_bit_stream_present` gets no plan and decodes to its stereo base.
- **Findings:** `mpeg-audio.multichannel-in-extension` where the side information continues in the other file, and `mpeg-audio.multichannel-unverified` where that is so in every frame and nothing can be checked. The Philips encode at 384 over 192 kbps gives the second.
- **An `.ext` file opened alone** is `format.unrecognized`: tried with all ten conformance files and the Philips files.
- **Companion files** ([architecture.md](../architecture.md#companion-files), [correction-files.md](correction-files.md)): a parser calls `ParseContext.OpenCompanion(extension)`, the host looks for the input's name with that extension and gives the parser a context over the file, whose tree, findings and streams become a report of their own in `Report.Companions`. The host knows one role, `correction`: the root node's name, the report's role and some reasons are written for correction files.
- **Multilingual channels** are counted (`StreamInfo.MultilingualChannels`) and never read.

### What today's code and docs get wrong

- **A wrong name:** the node "Multilingual Layer" shows `multi_lingual_layer` 1 as "I". It is Layer III (2.5.2.13). `Layer2Multichannel.cs` and the model in `make_layer2_fixtures.py` both have it, so the fixtures agree with the error.
- **A wrong statement:** [lossy-decoders.md](lossy-decoders.md#mpeg-2-multichannel) and [mpeg-audio.md](../formats/mpeg-audio.md#not-yet-covered) say that no stream without an extension bitstream holds multilingual channels. That is true of the conformance streams and not of the Philips encoder.

Pull request 1 corrects both.

## Finding the second file

### The name and the question

- **The rule stays as it is:** the input's name without its last extension, and `.ext`, in the case of the input's extension. `x.mp2`, `x.mpg` and `x.m2a` all look for `x.ext`. The conformance streams (`test07.mpg`, `test07.ext`) and the encoder's names fit it.
- **When the parser asks:** once per file, after all frames are read, and only where at least two candidate frames set `ext_bit_stream_present` and the multichannel decision does not reject them. A plain MP2 file never causes a lookup.
- **One extension file per input.** Where a file holds several streams that announce one, only the first gets it; the others keep their stereo base, with the reason in the pairing.
- **The joined data decide:** with the file found, `DecideMultichannel` reads the joined strings. A stream that is "possible, unverified" today is then confirmed or rejected by its multichannel CRCs.

### What the host learns

- `OpenCompanion` takes the role beside the extension: `CompanionReport.Extension` (`extension`, root node "Extension Bitstream") next to `CompanionReport.Correction`. Root name, description and the reasons that say "correction file" follow the role.
- Everything else of [Companion files](../architecture.md#companion-files) applies unchanged: tags at both ends, a stream and not a loaded file, `Missing`, `Unchecked`, a file that cannot be read, `CompanionSource` for callers without a file system.

### The pairing in the report

`StreamInfo.Extension`, a record of its own (`ExtensionPairing`), with the status words of correction files, so that one concept keeps one set of words:

| Status | When | Decoded to |
| --- | --- | --- |
| consistent | every base frame that announces an extension has its frame, every CRC of both kinds holds, no extension frame is left over | all channels |
| inconsistent | the file belongs, but frames are missing, damaged or left over | all channels, with the frames that cannot be read as lost |
| inconsistent, not used | fewer than half of the announcing frames can be read with it, or it holds no extension frames | as without the file |
| missing, unchecked | as for correction files | as without the file |

- It carries the source name, the counts of the problems, each with the node of the main tree it concerns, and the reason.
- **Why not `StreamInfo.Correction`:** its words, its claim and its verification are about a lossless pair. An extension changes how many channels there are, not whether they are lossless.
- **Without the file** a stream decodes to its stereo base, as today, with one exception: where every frame's main multichannel data end in the base frame (test12), all main channels are decoded and only the multilingual ones are missing. Frames whose multichannel side information itself continues in the file are lost then, and the finding gives their number.

### The extension file opened alone

- **Recognized** by a chain from the start of the data (after tags): at least three frames whose sync word, length and CRC hold; or fewer that end exactly at the end of the data.
- A chain of at least eight frames with matching sync words and lengths but failing CRCs counts at a lower class, for files like test23's.
- **Reported:** format "MPEG-2 extension bitstream", with the frame nodes, sizes and CRC count, and one stream of the kind `Other`, since the file states no rate, layer or channels. `mpeg-audio.extension-bitstream` (Info) says that it belongs to a base stream and cannot be decoded alone.
- **No search for the base file:** the lookup runs from the main file only, as for a `.wvc`.
- **Folder walks:** each file keeps its row, as with correction files. `.ext` is no usual audio extension, so the walk lists it only because it recognizes files by content.

## Pairing

### The rule

1. The k-th base frame that announces an extension takes the k-th extension frame. A cut base frame counts. A base frame whose multichannel CRC fails counts as the frames around it do.
2. The extension file is read as a chain: from a sync word by `ext_length` to the next. Where no sync word follows, or a frame's CRC fails and the next sync word is not at its end, the parser searches on for the next frame whose CRC holds and that another frame or the end of the file follows. The bytes between are a gap.
3. **After a gap in either file** the number of lost frames has to be known, or every pair after it is a guess:
   - where the extension frames on both sides of a gap in that file have one length and the gap is a multiple of it, that many frames were lost;
   - for a gap in the base file the same holds with the frame length its bitrate gives, padding allowed for;
   - otherwise the count is unknown, and no frame after the gap is paired.
4. The multichannel CRC and data that run past the joined string are checked for every pair, before and after a gap. Where two or more of the first eight pairs after a gap show an error, the count was wrong and nothing after the gap is paired.

- **Why so strict:** in three of the eight streams a shift by one frame passes every check there is, and the decoder would write noise into the surround channels and measure it.
- **What it covers:** six of the eight conformance files and every Philips encode have extension frames of one length. In test20 and test21 the lengths vary, so what follows a gap in them would be lost.

### Damaged, short and missing data

| Case | What happens to the frame | Reported as |
| --- | --- | --- |
| Extension CRC fails, the chain goes on | read with the joined data; where the multichannel CRC holds and the data fit, decoded and written, but left out of the measurements as "checksum failed", with its dependent span; otherwise lost | `mpeg-audio.extension-crc-mismatch` |
| Multichannel CRC fails in the joined data | lost, a gap follows (today's rule for the base part) | `mpeg-audio.multichannel-crc-mismatch` |
| Data run past the joined string | lost, a gap follows; where only the multilingual data do, only their frame is | `mpeg-audio.multichannel-too-long`, `mpeg-audio.multilingual-too-long` |
| Bytes that are no extension frame | a gap in the file, see the rule | `mpeg-audio.extension-junk` |
| An extension frame is cut | where the file ends inside it, read as far as it goes and lost unless its data fit; in the middle of the file, where the lost bytes may be anywhere, not read: lost unless the data fit the base frame | `mpeg-audio.extension-truncated` |
| Bytes that are no whole frames follow a frame, with no sync word at its stated end | the frame may have gained bytes, and is not read: lost unless the data fit the base frame | `mpeg-audio.extension-junk` |
| Fewer extension frames than announced | the base frames without one are lost, unless their main data fit the base part | `mpeg-audio.extension-frames-missing` |
| More extension frames than announced | paired as far as there are base frames; the rest is counted | `mpeg-audio.extension-frames-left` |
| The file holds none, or belongs to another stream | not used, stereo base | `mpeg-audio.extension-mismatch` |

- **"Lost" means lost, not stereo:** the decoder's channel count is fixed when it starts, and a frame with two of its six channels would be concealment. The base channels of such a frame are not written either, as [damaged-units.md](damaged-units.md) and the multichannel decoder have it today.
- **Damage nothing detects:** beyond the first 116 bits of `ext_data` no checksum covers the samples. The document of the format says so, as it does for Layer III main data.

## Decoding

### The main channels

- **Input:** the feed (`FeedLayer2`) builds the joined string of a frame in a buffer of at most 1,728 + 2,047 bytes and gives it to `Layer2Multichannel`, which reads it as it reads the base part today. Everything after that is the decoder as built.
- **The plan** (`PlanFor`) is given where the pairing is used, or where the main data all fit the base part.
- **State after a gap:** as built. 768 samples are withheld after a gap or a lost frame, for the synthesis filter and the prediction's history; a frame with a failing CRC withholds itself and the same span.

### The multilingual channels

- **A session of their own**, codec ID `mpeg-multilingual`, beside the main one, fed frame by frame after it. E-AC-3's independent substreams already run several sessions of one file.
- **Decoder:** requantization and the filter bank of the Layer II decoder, for one to seven channels at the stream's rate or half of it.
- **Where the data start** is known only once the main data's allocation is read. So a frame whose multichannel CRC fails has no readable multilingual data either.
- **After a gap:** 480 samples at the stream's own rate are withheld, the Layer II span.
- **Layer III multilingual data, a changing count, rate or layer:** no session, the count and the reason in the report.

### Work and memory

- **Main channels:** no change. The charge is by output samples (22 + 29 + 8 units a sample and channel).
- **Multilingual channels:** 22 + 29 units a sample and channel, as Layer II, charged before the frame is decoded.
- **The allowance** stays 6,144 units a byte, and the extension frame's bytes count toward it:
  - the most a frame can cost is 6 x 1,152 x 59 + 7 x 1,152 x 51 = 819,072 units, which 134 bytes allow;
  - the smallest stereo base frame of MPEG-1 Layer II (64 kbps at 48 kHz) has 192 bytes.
- **Memory:** 16 bytes a frame for the list of extension frames; the bytes of an extension frame that its side information reaches, kept as the base part's are today; one joined buffer; seven more lent planes and four more filter histories. All but the first two are independent of the stream's length.
- **Reading:** the companion is read once in file order to build the chain, and a second time while decoding, both as a stream.

## What the multilingual channels become

**A stream of their own**, after the main stream in the same report ([decision 3](#decisions-for-the-lead)).

- `Codec` "MPEG-2 multilingual Layer II", `SampleRate` the full or half rate, `Channels` one to seven, `ChannelLayout` discrete channels, `Samples` 1,152 or 576 a frame.
- It shares a `PlaybackGroup` with the main stream, so summaries count the duration once. Its average bitrate is null, since its bytes are already in the main stream's file.
- It is not counted toward the 64 streams a raw file may have.
- `StreamInfo.MultilingualChannels` of the main stream stays as it is, and its layout and channel count do not include them.
- **It is reported whether or not anything decodes it**, for Layer II channels: a frame whose multilingual data lie in a missing extension file counts as lost, and the measurements say why. Channels in Layer III are only counted.
- **PCM output:** a stream of its own in the sink, in the order of the channels in the bitstream.
- **Measurements:** levels, peaks and spectrum per channel. Loudness is measured for one or two channels and "not possible" for three or more, today's rule for channels without positions.

Why not further channels of the main stream:

- at half rate they have half as many samples, and a stream has one rate;
- the layout would hold channels that are not played with the others, and loudness of 5.1 would be lost, since a discrete channel makes it impossible;
- E-AC-3's independent substreams, the same idea, are streams of their own.

## Nodes, statistics, series

### Nodes

- **Companion report:** root "Extension Bitstream", then "Extension Frames" with one "Extension Frame" each (a lazy list): "Sync Word", "CRC", "Length", "ID Bit" and "Extension Data"; gaps as nodes of their own.
- **Main tree:** the node of a frame's multichannel data keeps the fields that lie in the base frame.
- **Fields in the extension** are shown under "Extension Data" of the companion's frame when the pair is analyzed, since nothing in one tree points into another file. A field cut by the break is shown in the main tree with the bits it has there and its whole value, and as "Continued Field" in the other.
- **Multilingual data:** "Multilingual Data" with allocation, scalefactor selection, scalefactors and the span of the samples, per channel, in the tree their bytes lie in.

### Statistics

- **Main stream, under the multichannel statistics:** "Extension Bitstream" with "Frames With an Extension", "Header-Only Frames", "Extension Frame Size" (smallest, most common, largest) and "Extension Bitrate".
- **Multilingual stream:** "Channel Bit Share" per channel, "Coded Bandwidth" and "Lost Samples", the names other streams use.
- **Checksums:** "extension CRC-16" is declared beside "frame CRC-16", with header coverage, and counted for the pair. The companion's own report counts it as well.

### Coding graphs

The rows the survey of [coding-graphs.md](coding-graphs.md#the-survey) gets, each with the pull request that builds it:

| Candidate | Field and source | Tallied | Kept per unit | Built in |
| --- | --- | --- | --- | --- |
| Extension frame size (new) | `ext_length` (2.5.2.10) | "Extension Frame Size" | 8 bytes per frame, a numeric series on the main stream, in bytes, concept `bitDistribution` | 1 |
| Extension bitrate over time (new) | the bytes of the extension frames that start in each second | "Extension Bitrate" | per second, beside the base stream's bitrate over time | 1 |
| Multichannel extension, MPEG-2 Layer II (existing) | the same fields, read from the joined data | "Transmission Channel Coding" | as today; now also for frames whose side information continues in the extension | 2 |
| Channel bit share, multilingual channels (new) | allocation, scalefactor selection, scalefactors and samples of each channel (2.5.1.18) | "Channel Bit Share" | 1 numeric series per channel, in percent | 3 |
| Coded bandwidth, multilingual channels (new) | the highest subband with an allocation, at the stream's rate | "Coded Bandwidth" | 8 bytes per frame | 3 |

- **Counterparts:** no other format of Encspect splits a frame's data over two files, but a WavPack pair has the size of its correction blocks. That row belongs to WavPack and is a follow-up, not part of this item.
- **Not a graph:** the multilingual rate and layer, which are one value per stream.

### Findings

The codes of the table in [Damaged, short and missing data](#damaged-short-and-missing-data), and:

| Code | Severity | When |
| --- | --- | --- |
| `mpeg-audio.extension-missing` | Info | the stream announces an extension bitstream and no file was found |
| `mpeg-audio.extension-unchecked` | Info | nothing was looked for, with the reason |
| `mpeg-audio.extension-unreadable` | Warning | the file exists and cannot be read |
| `mpeg-audio.extension-bitstream` | Info | an extension bitstream opened alone |
| `mpeg-audio.extension-id-bit` | Info | the reserved bit is set |
| `mpeg-audio.multilingual-value-forbidden` | Warning | scalefactor index 63 or a sample code of all ones in the multilingual data |
| `mpeg-audio.multilingual-not-decoded` | Info | Layer III, or a count, rate or layer that changes |

- All are Warning in the damage table. Each is raised once per file with a count.
- `mpeg-audio.multichannel-in-extension` and `mpeg-audio.multichannel-unverified` stay for a stream whose file is missing or not used; with a pair in use neither is raised.
- Left-over bits after the data are no finding, since three conformance streams have them.

### Descriptions and articles

- Every new node and series gets its description, citing the clauses above.
- `mpeg-multichannel` is corrected where it says that a stream with an extension bitstream decodes to its stereo base.
- New: `mpeg-extension-bitstream` (why a second file, how the frames join, what the CRC covers, pairing by order) and `multilingual-channels` (what they are for, half rate, how they are reported).

### Front ends

- **Text, JSON, CSV:** a line "Extension bitstream: consistent (x.ext)" under the stream, the JSON object `extension`, the CSV column "Extension Bitstream" next to "Correction File".
- **GUI:** the pair's line in the summary and the companion's tree in the detail view, as for a correction file.

## Fixtures and checks

### Fixtures

In a new topic folder `tests/fixtures/mpeg-audio/extension`. The extension files keep a stem of their own, as the correction files do (`<case>-ext.ext` beside `<case>.mp2`), and the manifest's `companion` field joins them.

- **From the encoder** (`philips_mc_tool.py`, 25 frames, 30 to 75 KB a pair):
  - 448, 640 and 1,002 kbps over 384;
  - 384 over 192, where every frame's side information continues;
  - one, two and seven multilingual channels; half rate; two channels without an extension; 44.1 and 32 kHz.
- **Crafted** (the `Multichannel` writer of `make_layer2_fixtures.py`, which gets an extension writer): a header-only frame, short frames of 6 to 19 bytes, the break in the middle of a field, `n_ad_bytes` above 0, a changing `ext_bit_stream_present`, `ext_ID_bit` 1, Layer III multilingual channels, forbidden multilingual values.
- **Damaged** (derived from the 640 kbps pair by a script): a flipped bit inside and outside the CRC's reach, a frame removed, half a frame removed, a sync word destroyed, junk between frames, a cut file, frames left over, an empty file, another stream's extension, a base file with a gap; and the same on a pair of varying lengths.
- **Alone:** two of the `.ext` files with goldens of their own, and a tagged one.
- `CorruptFiles` and the fuzzer get the pair: damage goes into either file.

### Conformance

- `conformance_mpeg_pcm.py` compares all channels of the eight streams instead of the base channels: main, LFE and `_m1` to `_m7`.
- **The criterion:** each sample within 1 LSB of 16 bits after the script's rounding, as for the 14 streams without an extension. The references are 16-bit files, some truncated, so the full-accuracy bound of ISO/IEC 13818-4 7.4 (RMS below 2^-15 / sqrt(12), largest difference 2^-14 of full scale) is reported beside it but cannot be the tighter test: truncation alone gives an RMS of about 0.58 LSB.
- **mctoolamed** gets both files and gives the second column, its `.ml` file included, with its clipping allowed for.
- `mpeg2-audio.json` pins the `.ext` and `_m` files; the streams are downloaded and never committed.
- **Fixtures against mctoolamed:** `crosscheck_mpeg_pcm.py` hands it the pairs of undamaged fixtures.
- **What a decoder cannot be checked against:** damaged pairs, where mctoolamed stops or runs on out of step. Their expected values come from the generator's model.

### Tests

- `DecoderDeterminismTests`: the PCM of one pair and of one multilingual stream.
- `DecoderWorkTests`: seven multilingual channels at full rate.
- `MemoryTests`: a long pair, for the list of extension frames.
- `DecodingBoundaryTests`, `DescriptionTests`, `CategorySummaryTests`: pick the new code and fixtures up as they are.

## Pull requests, in order

Lines are estimates from the size of the existing code (`Layer2Multichannel.cs` has 816, `MultichannelDecoder.cs` 376).

| Pull request | Holds | C# without tests | Tests and scripts |
| --- | --- | --- | --- |
| 1. The extension file and the pair | the companion's role in the host, the chain parser, detection alone, the pairing with its rule for gaps, joined side information, nodes, findings, statistics, front ends, the two corrections, one article, fixtures | 1,100 | 900 |
| 2. The main channels decoded | the joined feed and plan, withheld and lost frames, the eight streams' main channels, damaged pairs, determinism and work tests | 250 | 450 |
| 3. The multilingual channels | reading, their stream and session, decoder, statistics and series, one article, fixtures without an extension, `_m1` to `_m7` | 550 | 500 |

- Each needs the one before it. In pull request 3, reading multilingual data from the base frames alone needs only pull request 1's correction, so it could start beside pull request 2.
- **Risk:** the pairing after gaps is the part most likely to grow. If it does, it can leave pull request 1 with "no pairing after a gap" and come back as a fourth.
- Each updates [mpeg-audio.md](../formats/mpeg-audio.md), [development.md](../development.md), the survey and [plan.md](../plan.md); pull request 1 also [architecture.md](../architecture.md#companion-files), [cli.md](../cli.md) and [gui.md](../gui.md).

## As built: pull request 1

The rules below were decided in the review of pull request 1 (the lead, 2026-12-24) and replace what [Pairing](#pairing) says where they differ.

- **A gap before the base file's first frame** leaves the file unused: any bytes there may be what is left of a lost frame. Bytes that are all zero are padding, not a gap: the pair is used, and the totals check is the guard.
- **Bytes before the extension file's first frame** leave it unused for the same reason.
- **A gap in the base file** is counted only where one number of frames fits it, from the lengths of the frames on both sides (mixes of the two included; a byte of padding per frame at 44.1 kHz only). Otherwise nothing after it is paired.
- **A difference of counts that no gap or cut explains** (an extension file that ends between two frames short, frames left over) is stated as such, with the place unknown. **Pull request 2 does not decode such a stream with its extension:** it decodes the base channels only and says why, since pairs that are shifted would reach the measurements.
- **The extension CRC:** 2.5.2.10 says it covers 128 bits from `ext_length` on, or fewer where the end of `ext_data` is reached earlier. Philips' encoder covers 128 bits even where `ext_data` ends earlier (pairs with 24-byte frames: 392 over 384, 328 over 320, 200 over 192, 136 over 128 kbps), and mctoolamed, as a black box, checks 128 and rejects the shorter reading. So a CRC holds where it holds over the 128 bits (to the frame's end where that is nearer), and also over `ext_data` as far as a pair shows it (where `ext_data` holds no multilingual data; for a file alone, over the length and ID bit alone).
- **A file that does not belong** is judged by its first pairs: the probe reads 64 extension frames past those of the base frames before the first one whose multichannel CRC holds by itself (all of them where none does), and rejects the file where no pair can be read. Otherwise the file is read and the rule of half of the announcing frames decides. No more than twice the stream's frames and 64 are read or listed, and a search of 1 MiB without a frame ends the reading.
- **An unused file says why:** it ends early, the frames after a gap cannot be counted, bytes come before a first frame, or it does not fit.
- **Asked only** for a stream the multichannel decision accepts; a possible, unverified extension whose header reads forbidden values (padding) asks for nothing.
- **Not in the fixtures:** a changing `ext_bit_stream_present`, the 640 and 1,002 kbps pairs and a pair of varying frame lengths, and a forbidden scalefactor that lies in the extension.

- **The joined side information** gives the figures of the transmission channels for continued frames already, which the survey listed with pull request 2.
- **A removed extension frame that leaves no gap** shifts the pairs; only the CRCs and lengths can show it.

## As built: pull request 2

- **Which pairs are decoded** with the extension: the pair is used and the pairing states no `FramesShort` or `FramesLeft`. Without that, a stream still gets the plan where every frame's main data fit its base frame.
- **Lost frames** of a damaged pair are lost in all channels, as planned; no stereo concealment.
- **A cut extension frame in the middle of the file:** a frame that no sync word follows, inside whose stated length another frame starts, ends there and is reported as cut. Its extension frame is not read, however much of the data seem to fit, since where the bytes went is not known; the base frame is decoded where it holds the data whole, else lost.
- **A frame followed by bytes that are no whole frames,** with no sync word at its stated end, may have gained bytes, and is not read either. A gap of a whole number of frames says nothing against the frame before it.
- **Damage** is tested in every frame of two Philips pairs, one at a time: the base frame zeroed or cut; the extension frame with a failing CRC, without its sync word, cut in half, or with 1, 3 or 20 bytes deleted or inserted. Every measured sample is within 4 LSB of 16 bits of the undamaged pair's (`ExtensionDamageTests`); a case that falls back to the stereo base, or that changes the file's first frame, is left out. Damage past the bits a CRC covers that changes no length is not tested and passes unseen.
- **The first frame:** after a lost or failed first frame the same span is withheld as after any other, for every MPEG audio stream. Bytes between a VBR header frame and the first audio frame count as leading junk does: nothing is withheld for them.
- **The limit of pairing by order** (two faults, one without a trace): an extension frame removed whole, with a gap that cannot be counted further on, leaves the frames between them paired with the wrong extension frames, since after such a gap the counts are not compared. The stricter rule, no decoding with the extension after any uncountable gap, would cost the good half of every file with one bad gap, so it is not taken.
- **Determinism:** the decode goldens of the pairs' fixtures hold the PCM hash, checked on every platform.
- **Checked against:** the eight conformance streams with an extension file, within 1 LSB of 16 bits of ISO's reference, and mctoolamed as a black box on the conformance streams and the pairs' fixtures.

## As built: pull request 3

- **What is read and reported** is as in [What the multilingual channels become](#what-the-multilingual-channels-become); the account for users is in [mpeg-audio.md](../formats/mpeg-audio.md#multilingual-channels).
- **Half rate at 32 and 16 kHz, and 44.1 kHz:** Philips' encoder writes them with Tables B.2a, B.2b and B.1 of 13818-3 as the design assumed; the fixtures `philips-ml-2-16` and `philips-ml-2-441` agree with mctoolamed.
- **A 2/0 stream with multilingual channels only** has a multichannel header, so its base channels are de-normalized by the extension (the factor 1 + √2 for Philips' files). minimp3 and FFmpeg decode without it and differ by that factor; mctoolamed agrees with Encspect.
- **Damage** is tested in every frame of three Philips files (`ExtensionDamageTests`): every measured multilingual sample is within 4 LSB of 16 bits of the undamaged file's. Damage in the multilingual data that no checksum or length shows is not tested.
- **Determinism:** the decode goldens of the fixtures hold the PCM hash of each stream.
- **The configuration:** a frame whose multichannel CRC fails sets and changes nothing, for the main channels and the multilingual ones; frames whose CRC cannot be checked count only where no frame's CRC holds (one damaged allocation could otherwise drop the whole stream). The same holds for whether the stream is decoded to its main channels at all; a fall back to the stereo base is `mpeg-audio.multichannel-base-only`.
- **Lost frames:** `multilingual-too-long` is said only of a frame that has its pair or announces no extension. A stream whose every frame is lost says so in its measurements ("every frame's data were lost", with the lost samples). The span after a lost first frame is withheld, as for every MPEG audio stream: the host marks the next frame as following a gap.
- **Containers** compare what they state (channels, rate) with a track's main stream only, not with the streams that play beside it (Matroska and ASF).
- **Extension CRC and multilingual data:** its 128 bits reach up to the first 116 bits of `ext_data`, which are multilingual data where only those spill.

## Decisions for the lead

1. **Where the pairing is stated.**
   - (a) `StreamInfo.Extension`, a record of its own with the status words of correction files; the companion role `extension`.
   - (b) `StreamInfo.Correction` widened to both.
   - Decided (the lead, 2026-12-24): (a). The correction record's claim and verification are about lossless pairs, and front ends would have to tell the two apart anyway.
2. **After a gap in either file.**
   - (a) Pair again only where the lost frames can be counted from frames of one length; otherwise the rest of the stream is lost.
   - (b) Never pair again after a gap.
   - (c) Try shifts of a few frames and take the one the CRCs and lengths like best.
   - Decided (the lead, 2026-12-24): (a). Shifted pairs pass every check in three of the eight streams, so (c) would guess exactly where it matters; (b) loses a whole file for one damaged frame.
3. **What the multilingual channels are.**
   - (a) A stream of their own in the main stream's playback group.
   - (b) Further channels of the main stream where the rate is the full one, and a stream at half rate.
   - (c) Counted only, as today.
   - Decided (the lead, 2026-12-24): (a). One form for both rates, and the main stream's layout and loudness stay whole.
4. **A base frame whose extension frame is lost.**
   - (a) Lost for all channels, a gap in the output.
   - (b) The base channels written and the others silent.
   - Decided (the lead, 2026-12-24): (a), the rule for a frame that cannot be decoded; (b) is concealment. A file whose extension serves fewer than half of its frames falls back to the stereo base for the whole stream.
5. **Fields that lie in the extension.**
   - (a) Shown in the companion's tree when the pair is analyzed, so that this tree holds more than the one of the file opened alone.
   - (b) "Extension Data" stays opaque, and only statistics show what is in it.
   - Decided (the lead, 2026-12-24): (a). With (b), the allocation of streams such as test13 could not be seen anywhere. It departs from the statement in [architecture.md](../architecture.md#companion-files) that both trees are equal, which would then say "but for fields that need the main file".
6. **Layers I and III.**
   - (a) Out of this item, as [Scope](#scope) says.
   - (b) Added to it, with test22 and test23 as their check.
   - Decided (the lead, 2026-12-24): (a). The parser reads nothing of their multichannel data yet, so they are a parser and a decoder of their own.
