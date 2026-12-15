# mp3PRO decoding

**Status:** design, written on 2026-12-15 by a Claude agent (Opus) for the 0.6 item "mp3PRO decoding" of [plan.md](../plan.md). Nothing of it is built yet. It fixes where the decoder lives, what the parser reads and reports in every analysis, what the decoder adds, how damaged data are handled, what it costs and how it is checked; the steps under [Implementation order](#implementation-order) each end in one pull request.

mp3PRO keeps spectral band replication (SBR) data in the ancillary bytes of an MPEG-2 Layer III stream, which an mp3PRO decoder uses to rebuild the upper half of the spectrum on top of the MP3 core at twice its sample rate. Encspect detects mp3PRO today from a signature and does not read the data ([mpeg-audio.md](../formats/mpeg-audio.md#ancillary-data)). No specification of the format is public.

## Sources

- **ISO/IEC 14496-3, 4.6.18 (SBR):** mp3PRO's band replication follows it in most places: the band tables (4.6.18.3), the QMF banks (4.6.18.4), the HF generation and envelope adjustment (4.6.18.6 and 4.6.18.7), the syntax of `sbr_header`, `sbr_grid`, `sbr_dtdf`, `sbr_envelope` and `sbr_noise` (4.4.2.8), the Huffman tables (Annex 4.A, Tables 4.A.78 to 4.A.87), the QMF prototype window (Table 4.A.89) and the noise table V (Table 4.A.91). This document cites the clause, table or figure where mp3PRO follows SBR, and says where it departs.
- **The clean-room description:** where mp3PRO departs from 14496-3 (the element's framing and CRC, the fields 14496-3 does not have, the band tables' offsets and limits, the decisions a decoder takes on each frame, concealment, pseudo-stereo), the implementer works from a words-only description written under the project's clean-room split ([CLAUDE.md](../../CLAUDE.md), "Architecture rules") and from the prototype decoder built with it. Both are kept privately with the reference decodes they were checked against. Nothing of them is copied into the repository but the facts this document states.
- **The reference decoder, as a black box:** Musicmatch Jukebox 10's mp3PRO decoder, driven privately under Wine on files the project made and on files derived from them by a fuzz harness. Its output is the reference for the band replication layer ([Verification](#verification)). The MP3 core under it is Encspect's own, unchanged.
- **The committed fixtures:** the four mp3PRO encodes of Nero's plug-in in `tests/fixtures/mpeg-audio/sample-kit/external-nero-rom-mp3pro-*.mp3` (Nero Burning ROM 28.0.1.7, mp3PRO Audio Plugin 28.0.1.3, from the sample kit's synthetic `music-44k-stereo.wav`), and the encodes this design adds ([Fixtures](#fixtures)). Every statement about the element's layout below can be checked on them.
- **Not sources:** the patents on mp3PRO (EP1315148A1, US7334176) and AES paper 5553 describe the method, not the bit stream; this design takes nothing from them.

## Scope

**Built:**

- The band replication data of every frame read in every analysis, as nodes, statistics, series and findings, with its CRC verified.
- A decoder that outputs the band-replicated stream at twice the core rate, on top of the MP3 decoder's core, with mp3PRO's pseudo-stereo for mono streams.
- Concealment of frames that fail, as the reference decoder does, and the damaged-unit rules of [damaged-units.md](damaged-units.md).

**Not built, by decision (the lead, 2026-12-08 and 2026-12-09):**

- **What the reference decoder's plug-in does to its output:** it writes 1,152 zero samples for a VBR header frame, drops 576 samples where the continuity bit flips, and saturates to 16 bits. Encspect writes its usual untrimmed float output ([Output](#output)) and the cross-check aligns the two.
- **Effects of the reference decoder's memory state:** where it reads past an element's end into bytes of an earlier element still in its buffer, Encspect reads no further and treats the read as failed.
- **Defects of the reference decoder's arithmetic:** after tables with the crossover above band 32 it outputs values that are not numbers to the end of the stream; Encspect outputs the core alone from that frame on, with a finding ([Findings](#findings)).
- **A change of the output channel count in mid-stream:** the session keeps the channel count it opened with, as the MPEG decoder does ([Channels](#channels)).
- **Damaged input the reference decoder rejects, mutes, conceals or reads unchecked** (groups 1 and 3 of [Damaged and missing data](#damaged-and-missing-data)): Encspect reports a finding and does not imitate the output.

**Out of scope:** MPEG-1 cores (no mp3PRO encoder writes them, and the reference decoder does not apply band replication at a core rate of 32 kHz or more), MPEG-2.5 cores (rates of 8 to 12 kHz, which the reference decoder refuses), and MP3 Surround, which is the next 0.6 item.

## Terms

- **Core:** the MPEG-2 Layer III stream at 16, 22.05 or 24 kHz; 576 samples per frame and channel.
- **Output rate:** twice the core rate (32, 44.1 or 48 kHz); 1,152 output samples per frame and channel.
- **Segment:** the bytes of one MP3 frame's ancillary data that carry mp3PRO's data; it starts at the first byte after the frame's main data.
- **Element:** the band replication data in the segment: a 4-bit prefix, then the data after the length field. Its bits are counted from its first bit with the length field taken out.
- **Header frame:** a frame whose element carries a header (about one a second in Encspect's test files).
- **QMF slot:** 32 core samples in, 64 output samples out; a frame has 18 slots and a grid of 9 time slots of two QMF slots each.
- **kx, k2:** the first replicated QMF band and the end of the replicated range (14496-3 4.6.18.3); band k starts at k × output rate / 128 Hz.
- **Status of a channel:** off (the core alone, at the output rate), or on (band replication applied); a frame that fails while on is concealed.
- **Concealed frame:** a frame whose band replication data are replaced by values stepped from the frame before.

## Where it lives

- **Project:** `Encspect.Formats.MpegAudio`. The syntax, the CRC, the band tables and the per-frame decisions are parser code (namespace `Encspect.Formats.MpegAudio`); the reconstruction is decoder code under `Encspect.Formats.MpegAudio.Decoding`. Parser code references no decoder ([CLAUDE.md](../../CLAUDE.md)); `DecodingBoundaryTests` holds it.
- **Decoder:** `Mp3ProDecoder`, codec ID `mp3pro`, beside `MpegDecoder`; the host registers it next to the parsers. It owns a core `FrameDecoder` and runs it on each frame before the band replication, so the core stays the one the MPEG decoder uses; nothing in the core changes for mp3PRO.
- **Determinism:** the decoder is a lossy decoder under the rules of [CLAUDE.md](../../CLAUDE.md), and so is the parser code that computes in floating point (the re-bordering's logarithm and the band tables). See [Determinism and precision](#determinism-and-precision).
- **Checksum:** `DeclaresChecksums` is true; the parser declares "SBR CRC-7" ([Checksums](#checksums)).

### Sharing with AAC's SBR

Parsers do not reference each other, so the AAC project's SBR code cannot be called from the MPEG project.

- **Shared through `Core.Abstractions`:** the format data both use, which 14496-3 defines and which are not code: the QMF prototype window (Table 4.A.89, kept at its 31-bit precision), the noise table V (Table 4.A.91) and the ten SBR Huffman tables (Annex 4.A). They move from `Encspect.Formats.Aac` (`HuffmanData`, `Decoding/SbrTableData`) to one class, `SbrFormatData`, written by `scripts/fixtures/make_sbr_tables.py` as now, and [CLAUDE.md](../../CLAUDE.md)'s list of what parsers may use gains it. AAC's tables in single precision are derived from it at load; `AacSbrTablesTests`' pinned hash and `DecoderDeterminismTests`' AAC hashes stay unchanged, which shows the move changed nothing.
- **Not shared, by design:** the band table builder and the reconstruction. AAC's follow 14496-3 and libxaac in single precision, with the low delay, enhanced low delay and USAC variants woven in. mp3PRO differs in the start offsets, the range limits, the table check, the limiter and noise band division, the patch rule, the time grid, the handling of bands the analysis does not finish, the crossfade between frames, the chirp factors and the gain cap, and it needs double precision ([Determinism and precision](#determinism-and-precision)). A shared builder would carry a switch at each of these points through both decoders, and a change for one format would move the other's hashes. mp3PRO's code is written apart, in the MPEG project, from 14496-3 and the clean-room description; it does not follow AAC's.
- **Shared names:** nodes, statistics and series that mean the same as AAC's carry AAC's names ([What the parser reports](#what-the-parser-reports)).

## The stream

### Deciding to decode as mp3PRO

The parser decides, per stream, whether the decoding session is an mp3PRO session (`mp3pro`) or an MPEG one (`mpeg-audio`). Frames wait for the decision, as AAC's frames wait for the SBR decision (`DecodeFeed.Decide`).

- **Candidates:** MPEG-2 Layer III at 16, 22.05 or 24 kHz. Every other stream decodes as now.
- **The first-frame gate:** the reference decoder fixes its output format at the first MP3 frame of the file, a VBR header frame included. When that frame has no segment ([The segment](#the-segment)) or its element carries a header whose first field is not 0, it decodes the whole file as the core alone at the core rate, also after later valid headers; a CRC failure in the first frame does not gate. Encspect applies the same rule: such a stream decodes as MPEG, with the info finding `mpeg-audio.mp3pro-decoded-as-core` where the stream carries verified elements. An `Info` or `Xing` frame holds its tag where the segment would start, so it always gates; a VBRI frame's segment counts. This is [Decision 1](#decisions-for-the-lead).
- **Evidence:** besides the gate, at least eight frames among the first 32 frames with side information (all of them in a shorter stream) carry an element whose CRC holds and that ends where its length says. The decision is taken at the 32nd frame or at the stream's end. The reference decoder has no such test; it keeps an MPEG-2 file whose first bytes after the main data happen to pass the gate from being decoded at twice its rate with band replication off throughout.
- **Detection stays as it is:** the info finding `mpeg-audio.mp3pro` and the Enhancement node follow the signature rules of [mpeg-audio.md](../formats/mpeg-audio.md#ancillary-data), which mp3guessenc's cross-check holds. Verified elements become further evidence in the 0.6 item "mp3PRO detection in damaged files", which this design does not change.

### Channels

- **Stereo core:** two output channels.
- **Mono core:** the element's pseudo-stereo bit, latched in the first frame whose element carries verified channel data (before the first header too), decides between one and two output channels. The decision above is taken after at least one verified element, so the latch is known when the session opens with `DecodeSetup.Channels`.
- **A latch the reference decoder sets later** (a mono header after stereo headers sets it whatever the bit says) or a core whose channel mode changes in mid-stream: the session keeps its channel count, as the MPEG decoder does (decision 13 of [lossy-decoders.md](lossy-decoders.md#decisions)); a mono frame in a two-channel session is written to both channels, and a two-channel frame in a one-channel session as its first channel. The info finding `mpeg-audio.mp3pro-channels-changed` names the frame. The reference decoder changes its channel count there; this is a listed residual.

### The segment

- **Where it starts:** at the first byte after the frame's main data, rounded up to a byte, in the reservoir's coordinates (the main data of all frames joined, without headers and side information).
- **Where it may end:** at the end of the frame's own bytes, at most 510 bytes on. This range is longer than the frame's ancillary data of [mpeg-audio.md](../formats/mpeg-audio.md#ancillary-data) (rule R1, which ends where the next frame's main data start): the next frame's main data usually reach back into this frame, in Nero's files by 255 bytes, and the reference decoder extracts an element that runs over them.
- **Mapping to the file:** the parser maps the element's bytes to file positions through the reservoir's runs, as the Original File Length block is mapped today; a node whose bytes are not contiguous carries its `Ranges`.
- **An element that runs into the next frame's main data** is read as the reference decoder reads it; the bytes belong to two frames, so the parser reports `mpeg-audio.mp3pro-element-overlaps-main-data` (warning). Encoders do not write such elements.
- **A frame has no segment** when its first two bits are not 1 and 1, its mono flag disagrees with the core frame's channel mode, its CRC-present bit is 0, its length is 0 or 1 (an element too short for channel data), or its length runs past the range. Nothing of it is read then.
- **The last one to four frames** of an encode can be the encoder's flush frames: no element, a one-byte element, a continuity bit of 0 or no CRC. They are reported as such and raise no finding ([Findings](#findings)).

### The element

Checked on the four Nero fixtures; the layout below is what the parser reads.

- **Prefix, 4 bits:** 1, 1, the header flag, the mono flag (1 for a single-channel core frame). Stereo prefixes are therefore 0xE with a header and 0xC without.
- **Length, 8 bits:** N; 255 is followed by 8 more bits, added. The element is N + 1 bytes: the prefix nibble and the first body nibble form its first byte.
- **CRC, element bits 4 to 11:** a CRC-present bit, then a 7-bit CRC: a CRC-8 register with the generator x^8 + x^6 + x^2 + 1, set to all ones, fed most significant bit first, not inverted, of which the low 7 bits are stored. It covers the element's bits from bit 12 on, at most 60 bits for a mono element, 92 for a mono element with a header, 108 for stereo and 140 for stereo with a header, and up to the element's end where it holds fewer bits. Test vectors, from `external-nero-rom-mp3pro-cbr64.mp3`: frame 100 (stereo, no header, 52 bits covered), element `c8 98 21 ff a0 00 00 00`, CRC 0x09; frame 38 (stereo with a header, 84 bits covered), `ea 13 52 01 84 28 a0 01 c6 00 18 00`, CRC 0x21.
- **Header, when flagged:** a 2-bit field without a counterpart in 14496-3, which only 0 passes; `bs_amp_res`, `bs_start_freq`, `bs_stop_freq`, `bs_xover_band` and 2 reserved bits as in 14496-3's `sbr_header`; a 1-bit field that switches on a 3-bit patch field in each frame; `bs_header_extra_1` and `bs_header_extra_2`; for a mono element, a 2-bit pseudo-stereo width; then the extra fields of 14496-3 when flagged, and one more bit after the second group. Omitted extras take the values 2, 1, 2 and 2, 2, 1, 1.
- **Channel data:** a continuity bit; for a mono element the pseudo-stereo bit, for a stereo one `bs_coupling`; the grid, the direction bits, one inverse filtering mode per channel, a 2-bit frame field the reference decoder does not use, the 3-bit patch field where the header switches it on, the envelopes and noise floors, a slot-coded block per channel and `bs_extended_data` as in 14496-3. The grid has 9 time slots, 3-bit absolute borders and a leading border of at most 3 and a trailing one of at most 12; with coupling, the envelopes come in the order level envelope, level noise, balance envelope, balance noise.
- **End:** the bits read, rounded up to a byte, must equal the element's length. Because `bs_extended_data`'s flag is always read, a frame whose fields end on a byte boundary still has a padding byte.
- **Not in mp3PRO:** `bs_data_extra`, per-band inverse filtering, `bs_add_harmonic_flag` and the sinusoids of 14496-3.
- **The slot-coded block** (no counterpart in 14496-3): per channel, behind its own presence bit, up to 4 components of up to 4 consecutive QMF bands, each over the frame's first, second or both halves of 18 slots, with a scale index and one signed magnitude per slot. The decoder adds it to the high band after the envelope adjustment.

The bit-level rules of the grid, the Huffman tables chosen for each field, the band tables and the per-frame decisions come from the clean-room description; the implementer reads them there, and this document does not restate them.

## Parser and decoder

The work is split so that every analysis reports the same nodes, findings, statistics and series whether or not it decodes ([CLAUDE.md](../../CLAUDE.md): decoding never changes the parser's nodes).

**The parser, in every analysis:**

1. Locates each frame's element ([The segment](#the-segment)) and checks its CRC.
2. Reads the header and the channel data with the Huffman tables, as the MPEG entropy pass reads the core's.
3. Keeps the stream's state: the stored header and its band tables, noise and limiter bands and patches, the stored continuity bit, the envelope and noise references, each channel's status and error state, the last border, the coupling role, the 3-bit field.
4. Takes each frame's decision as the reference decoder does: off, decoded, re-bordered or concealed (a CRC failure, a read that fails, a continuity mismatch, a rejected header, a border check or range check that fails, a second channel that fails after the first was decoded), and steps the concealed levels.
5. Writes the nodes, findings and tallies of the frame.

**Where decoding runs,** the parser writes each frame's decision into the lent buffer's slots after the core's values, as AAC writes its `SbrRecord`: per channel, the status, the grid's borders and frequency resolutions, the transient envelope, the inverse filtering mode and the previous one, the envelope and noise levels after summing, re-bordering and concealment (doubles, stored as their bits), the coupling role, the slot-coded block's values, and the events the decoder acts on (tables rebuilt, patches rebuilt, history cleared, noise index and smoothing restarted). The band tables are passed when they change, in the same slots, so the decoder holds no copy of the parser's state beyond its own filter memories.

**The decoder:**

1. Decodes the core frame with `FrameDecoder` to 576 samples per channel, in floats at full scale 1.0, as the MPEG decoder outputs them.
2. Scales them by 32,768: the band replication works at 16-bit scale (its energies and the constant in its gain formula are in units of 16-bit sample energy), on the core's output before any rounding.
3. Dequantizes the levels and unmaps coupled pairs; runs the QMF analysis (32 bands), the HF generation, the envelope adjustment, the slot-coded block and the QMF synthesis (64 bands), keeping a buffer of 26 QMF slots per channel; for a mono stream with the latch set, the pseudo-stereo.
4. Writes 1,152 samples per channel, divided by 32,768.

Off frames pass the core through the two banks without generation; frames before the first header are off.

## Output

- **Rate and length:** the output rate, 1,152 samples per channel for every frame the core decodes. The stream's sample count and duration in the report stay those of the core, which the parser states; the decode record states the decoded count at the output rate.
- **Delay:** below the crossover the output equals the core's output at twice its rate, 962 output samples later (481 core samples), counted from the core's own untrimmed output: 384 samples from the slot buffer's offsets and 578 from the filter pair. Nothing is trimmed; the delay is reported as a figure of the stream ("SBR Delay", samples), not applied.
- **VBR header frame:** decoded as by the MPEG decoder (it has no position in the output); its segment counts for the first-frame gate only and is not applied to any core frame, so the next frame's segment belongs to the next core frame.
- **A flipped continuity bit:** the frame is concealed. The reference decoder's plug-in also writes 576 instead of 1,152 samples for it; Encspect writes 1,152, and the cross-check aligns after such frames.
- **Scale:** full scale 1.0, unclipped. The reference decoder saturates to 16 bits; the cross-check compares after clipping Encspect's output the same way.
- **Gated streams:** the MPEG decoder's output at the core rate ([Deciding to decode](#deciding-to-decode-as-mp3pro)).

## What the parser reports

Every analysis reads the elements, decoding or not. Names follow AAC's SBR nodes where the field is the same ([CLAUDE.md](../../CLAUDE.md): one concept, one name); fields 14496-3 does not have get names of their own, which the descriptions explain without claiming a meaning nobody has documented.

### Per frame

The frame node gains an "SBR Element" child after its "Ancillary Data" nodes, built on demand like the frame's other children: the parser keeps per frame the element's position and length, the index of the header in force and the frame's decision, and rebuilds the nodes by reading the element again under that header.

- **"SBR Element"** (bytes; `Ranges` where it spans frames), with:
  - "HasSbrHeader" and "IsMonoElement" (the prefix's flags), "Element Length" (bytes), "HasSbrCrc", "SBR CRC" (hex, with its check in the description: verified or failed);
  - **"SBR Header"** where flagged: "Header Field 1" (the 2-bit field without a counterpart, which only 0 passes), `bs_amp_res`, `bs_start_freq`, `bs_stop_freq`, `bs_xover_band`, `bs_reserved`, "HasPatchField" (the switch of the 3-bit field), "HasHeaderExtra1", "HasHeaderExtra2", "Pseudo-Stereo Width" (mono elements), the extra fields with AAC's names, and "Header Extra Bit" (the bit after the second extra group);
  - **"Replicated Range"** (Hz, from the tables in force: "kx" and "k2" as bands, with the edges at the output rate), on header frames and on the first frame after the tables change;
  - **"SBR Data"** (bits): "Continuity Bit", "IsCoupled" or "HasPseudoStereo", and per channel "SBR Grid" (frame class with AAC's four names, envelope count, borders as QMF time slots, pointer), "Inverse Filtering", "Frame Field" (the 2-bit field), "Patch Field" (where read), "Envelope Data" and "Noise Floor Data" (bits, not opened value by value), "Slot-Coded Block" (components with first band, band count, range, scale indices; bits) and "Extended Data" where present;
  - "Padding" (bits to the element's end);
  - **"SBR Decision"**: decoded, re-bordered, concealed or off, with the reason (a value from a fixed list: CRC failed, read failed, continuity bit, header rejected, border, range, second channel failed, no element, tables not built, before the first header, after the crossover limit).
- **A frame without an element** gets no "SBR Element" node; its decision is in the statistics and the series.

### Per stream

The stream's statistics gain an **"SBR"** node (as AAC's, with the children that apply):

- "SBR Frames" (frames with an element), "SBR Headers", "Unread SBR Data" (elements that could not be read), "Verified SBR Checksums" and "Failed SBR Checksums" (AAC's names), "Flush Frames" (the last frames without a readable element);
- "SBR Data Rate" (bit/s) and its share of the stream's bitrate, "SBR Element Size" (smallest, most common, largest, bytes);
- the header in force at the start and each distinct one after it: "Start Frequency", "Stop Frequency", "Crossover Band", "Amplitude Resolution" (AAC's names), "Replicated Range" (Hz);
- "SBR Frame Classes" and "SBR Envelopes" (AAC's), "Coupled Frames" (share), "Slot-Coded Blocks" (share of channels), "Pseudo-Stereo" (on or off, with the widths used);
- "SBR Decisions": frames decoded, re-bordered, concealed and off, each with a count;
- "SBR Delay" (962 samples at the output rate), stated for decoded streams only.

`StreamInfo` states the output rate as the stream's "Output Sample Rate" beside the core's, and the codec as "MPEG-2 Layer III with mp3PRO".

### Descriptions and articles

Each node carries a description naming 14496-3's clause where the field is SBR's (4.4.2.8 and 4.5.2.8) and saying, for the fields without a counterpart, what the field does in a decoder, as the reference decoder's output shows it, without a name for its purpose.

Articles (`src/Encspect.Host/Topics`):

- **`mp3pro`, rewritten:** what the element carries, how it is framed and protected, where it sits in the reservoir, the first-frame gate, what Encspect decodes and checks it against.
- **`sbr`, extended:** a paragraph on mp3PRO as SBR on an MP3 core, linking `mp3pro`.
- **`sbr-concealment`, new:** what a decoder does with SBR data it cannot use (stepping the levels down, the error state, off frames until the next header), and how Encspect withholds that output. Shared with AAC, whose SBR concealment it describes in one paragraph.
- **`mp3pro-slot-coded-block`, new:** the block 14496-3 does not have, what it adds to the high band, and how often it occurs in Encspect's test files (with the encoders and settings).
- **`pseudo-stereo`, new:** mp3PRO's time-domain widening of a mono stream (a low-pass part kept in the middle, a delayed and filtered high part added to one side and taken from the other, the width from the header), and how it differs from parametric stereo (`parametric-stereo`).
- **`replicated-bands`, extended:** the replicated range of mp3PRO streams beside HE-AAC's.

## Findings

All are per frame unless marked, collected as the MPEG parser's other per-frame findings are (one finding with a count and the first frames, pointing to the first frame's node). The last four frames of a stream are exempt from the first four when they look like flush frames (no element, a one-byte element, a continuity bit of 0 or no CRC).

| Finding | Severity | Rule it breaks |
| --- | --- | --- |
| `mpeg-audio.mp3pro-element-missing` | warning | a frame of an mp3PRO stream without an element while band replication is on; band replication stays off until the next header |
| `mpeg-audio.mp3pro-crc-mismatch` | warning | the element's 7-bit CRC does not match its covered bits |
| `mpeg-audio.mp3pro-data-invalid` | warning | the element cannot be read: a grid outside its limits (more than 4 envelopes, 8 in FIXFIX, a pointer past the envelopes, a leading border above 3, a trailing border outside 9 to 12, borders not increasing), more than 192 envelope values, a slot-coded block's range code 0, extended data that runs past the element, or bits that do not end at the element's length; the message names the field and its rule |
| `mpeg-audio.mp3pro-continuity-mismatch` | warning | the continuity bit differs from the stored one (1 for every mp3PRO core) |
| `mpeg-audio.mp3pro-header-rejected` | warning | header field 1 differs from the stored header's (only 0 is accepted) |
| `mpeg-audio.mp3pro-header-invalid` | warning | the header's band tables cannot be built: the range k2 − k0 outside 1 to 48 (36 at 44.1 kHz, 33 at 48 kHz), the crossover at or past the master table's top or above band 32, a low-resolution table of more than 24 bands, or no valid patch layout (none, or more than 6 patches); band replication is off until the next header |
| `mpeg-audio.mp3pro-crossover-above-limit` | warning | tables with kx above 32 after a continuity bit of 0; the reference decoder's output is not a number from there on, Encspect's is the core alone ([Scope](#scope)) |
| `mpeg-audio.mp3pro-border-mismatch` | warning | the first envelope starts at another time slot than where the previous frame's last envelope ended; the frame is re-bordered (first envelope coded across frequency) or concealed (across time), which the message says |
| `mpeg-audio.mp3pro-envelope-out-of-range` | warning | a summed envelope level outside 0 to 35 steps (0 to 70 at 1.5 dB) |
| `mpeg-audio.mp3pro-element-type-changed` | warning | a mono element after stereo headers, or the reverse, without a header of its own type |
| `mpeg-audio.mp3pro-element-overlaps-main-data` | warning | the element runs into the next frame's main data ([The segment](#the-segment)) |
| `mpeg-audio.mp3pro-before-header` | info, per stream | frames with elements before the first header, which decoders cannot apply (as `aac.sbr-before-header`) |
| `mpeg-audio.mp3pro-reserved-bits` | info | `bs_reserved` of a header not 0 |
| `mpeg-audio.mp3pro-decoded-as-core` | info, per stream | the first-frame gate holds although the stream carries verified elements; decoders that follow the reference decoder play the core alone |
| `mpeg-audio.mp3pro-channels-changed` | info, per stream | the output channel count changes in mid-stream ([Channels](#channels)) |

- The messages follow the MPEG parser's style: what was found, in which field, and what the decoder does with the frame.
- Each finding has a fixture (`FindingCoverageTests`): derived files of [Fixtures](#fixtures), one per finding.
- The existing `mpeg-audio.mp3pro` stays as it is.

## Checksums

- **"SBR CRC-7":** `ChecksumTally` with `Covers = ChecksumCoverage.CodedData`, counted in every analysis (stored, checked, failed); the decode record lists it beside "frame CRC-16".
- A frame whose element fails it is `FailsChecksum` for the band replication: the MPEG decoder's core is still decoded, the frame concealed as the reference decoder conceals it, and its output withheld as "checksum failed" ([Damaged and missing data](#damaged-and-missing-data)).
- [damaged-units.md](damaged-units.md)'s survey gains the row: mp3PRO, SBR CRC-7 over the element's first 60 to 140 bits, the frame concealed and its output and the dependent frames withheld.
- No checksum covers decoded audio.

## Damaged and missing data

### What the decoder outputs

The decoder follows the reference decoder's decisions, which the parser takes ([Parser and decoder](#parser-and-decoder)):

- **No element while on:** the frame is off: the core passes through the two banks at the output rate, the high band is empty, and band replication stays off until the next header that builds tables.
- **A frame that fails while on** (CRC, a read, the continuity bit, a rejected header, the border or range check): the frame is concealed: its levels are the previous frame's stepped down, the noise floors kept, and the error state set; the following frames stay concealed until one reads without error with its first envelopes coded across frequency in every channel.
- **A second channel that fails after the first was decoded:** the frame is concealed in both channels.
- **Tables that cannot be built:** off until the next header.
- **The core's frame lost or failing its CRC:** the core decoder's output as the MPEG decoder gives it, then band replication on it as on any core output.

### What is withheld

Following [damaged-units.md](damaged-units.md) and the lead's decision on damaged input (2026-12-09):

- **A failed element CRC:** the frame's output, the output of the concealed frames that follow until the error state clears, and the next frame (its first QMF slots and the crossfade carry the concealed frame's state) are withheld as "checksum failed", with a gap after them.
- **Other damage that makes the decoder conceal or go off** (a read that fails, a continuity mismatch, a rejected header, a border or range failure, a missing element while on, tables that cannot be built, the crossover limit): the same span, withheld with a new reason, "damaged data" (`WithholdReason.DamagedData`, appended after `FilterEdge`). [Decision 2](#decisions-for-the-lead) settles the reason.
- **A withheld or lost core span:** the MPEG decoder's span at the core rate, mapped to the output rate (twice the position, plus the 962-sample delay), widened to whole frames and to the end of the next frame, whose HF generation reads two slots of history.
- **After a gap:** the QMF banks, the slot buffer and the pseudo-stereo filters and delay line are cleared, recursive states flushed, and the first frame after the gap withheld (`AfterGap`), so the filter pair has refilled. The parser's state (header, references, error state) continues, as the reference decoder's would.
- **Frames before the first header and gated streams** are not withheld: every decoder outputs the core there.

### The three groups of damaged input

The lead's decision of 2026-12-09 sorts damaged input by what the reference decoder does with it:

- **Group 1, the reference decoder rejects, mutes or conceals:** Encspect reports the finding that names the field and withholds the span above. Where its concealment differs from the reference decoder's (the content of concealed frames after some mutations, the first off frame after a zeroed element), the difference is listed and does not count against the acceptance bar.
- **Group 2, values the format allows:** the output must match the reference decoder within the acceptance bar, wherever the values come from.
- **Group 3, values the reference decoder reads unchecked into noise or clipping** (a coupling bit raised in a frame coded without coupling, and similar): Encspect decodes them by its own arithmetic, reports a finding where the format gives the field a range, and does not imitate the output.

## Coding graphs and figures

The parser reads every element in every analysis, so the figures below need no decoding. The survey of [coding-graphs.md](coding-graphs.md#the-survey) gains an mp3PRO block under "MPEG audio, all layers" with these rows, in the first parser pull request ([Implementation order](#implementation-order), step 1):

| Row | Field and source | Series | Status |
| --- | --- | --- | --- |
| SBR per frame | a verified element in the frame | "SBR", a flag series per frame (AAC's name) | built in step 1 |
| SBR data size | the element's length | "SBR Data Size", bytes per frame (numeric) | built in step 1; AAC's counterpart (the SBR payload's bytes per access unit) queued for 0.6 under "Coding figures carried over from 0.5" |
| SBR frame classes and envelopes | the grid of each channel | "SBR Frame Classes" and "SBR Envelopes", per channel (AAC's) | built in step 1 |
| SBR crossover and replicated range | kx and k2 of the tables in force, in Hz at the output rate | "SBR Crossover" and "SBR Upper Edge", Hz per frame (numeric) | built in step 1; AAC's queued row (decision S32 of [spectral-analysis.md](spectral-analysis.md#beside-the-coded-data)) takes the same names |
| SBR patches | each patch's first band, width and source of the tables in force | the patch layout of each header in force, under "SBR" (no series: it changes only with the header) | built in step 1; AAC's queued row takes the same form |
| SBR coupling | `bs_coupling` of stereo elements | "SBR Coupling", a flag series per frame | built in step 1; AAC's counterpart queued for 0.6 |
| SBR delta coding | the direction bits: envelopes coded across time | "SBR Delta Coding", the share of a frame's envelopes coded across time (numeric) | built in step 1; AAC's counterpart queued for 0.6 |
| SBR inverse filtering | the mode of each channel (mp3PRO codes one per channel and frame, AAC one per noise band) | "SBR Inverse Filtering", a category series per channel (modes 0 to 3) | built in step 1; AAC's per-band modes queued for 0.6 as the share of each mode |
| SBR decisions | the parser's decision per frame | "SBR Decisions" (Decoded, Re-bordered, Concealed, Off), a category series per frame | built in step 2; AAC cannot have it from the parser, since its concealment is the decoder's, which [aac.md](../formats/aac.md) states under what is not covered |
| Slot-coded blocks | the block's presence bit per channel | "Slot-Coded Blocks", a flag series per channel | built in step 1; mp3PRO only |
| Pseudo-stereo width | header field 10 of mono elements in force | "Pseudo-Stereo Width", 0 to 3 per frame (numeric) | built in step 1; mp3PRO only |
| SBR CRC-7 | the element's CRC | statistics only, as AAC's SBR CRC-10: a pass or fail per unit is not a graph | built in step 1 |

- Units and axes follow AAC's rows; series descriptions name 14496-3's fields where they are SBR's.
- The figures of the replicated bands that measurements take ([spectral-analysis.md](spectral-analysis.md)) need decoded PCM at the output rate: they follow from step 3 with no change to the measurers, and the measurement goldens of the Nero fixtures change then.

### Gap items this unlocks

- **[mpeg-audio.md](../formats/mpeg-audio.md#not-yet-covered):** the mp3PRO lines of "Not yet covered" (detected but not decoded; the sizes, the bitrate and its share, the header fields and the replicated range without decoding) are replaced by a section on mp3PRO in step 1 (the fields) and step 3 (the decoding).
- **[plan.md](../plan.md):** "mp3PRO detection in damaged files" gains the verified elements as evidence where a damaged frame hides the signature; its rule and fixture stay that item's.
- **[lossy-decoders.md](lossy-decoders.md):** the table of decoders, work units, per-byte allowances and memory gains mp3PRO's rows in step 3, with an "As built: mp3PRO" section.

## Determinism and precision

- **Double precision for the band replication.** The reference decoder computes in double precision. The prototype in double precision agrees with it within 1 LSB on the encodes; in single precision the prediction coefficients of the HF generation move by up to a quarter in bands whose covariance is nearly singular (tonal source bands), which reaches the output by several LSB. The QMF banks, the HF generation, the adjustment and the synthesis work in doubles; the pseudo-stereo too (the reference's own precision there is single, and doubles agree with it within the bar).
- **The core** is the MPEG decoder's, in its own precision, unchanged. Its output enters the band replication as doubles before any rounding.
- **DetMath** for every transcendental function: `Log2` (band tables, the noise band count, the re-bordering raise), `Exp` and `Pow` (dequantization of real-valued levels, the pseudo-stereo's smoothing constant), `Tan` (the pseudo-stereo's filter constant, once per session), `SinCos(k, n)` for the QMF modulation and the crossfade windows, built once per process into tables. `PowerOfTwo` where the exponent is an integer.
- **Transforms** in an order that depends only on their length: the QMF modulation as a direct matrix product or a fixed-order fast transform, not a port of any library's butterflies.
- **No fused multiply-add, no `*Native` or `*Estimate` API, no BCL span sums, no `TensorPrimitives`, element-wise `Vector128` only**, each float kernel `[MethodImpl(MethodImplOptions.AggressiveOptimization)]`, no `ArrayPool<T>.Shared` ([CLAUDE.md](../../CLAUDE.md)).
- **Clamps:** gains are capped as the format caps them (the limiter's cap of 10^10 in energy, 10^5 in amplitude); dequantization exponents are held to the ranges the parser's checks allow (levels 0 to 35 steps, 0 to 70 at 1.5 dB; noise 0 to 35; balance in doubled steps), so no exponent leaves them even if a check is wrong.
- **Flushing:** the recursive states (the gain and noise smoothing of the adjustment, the pseudo-stereo's two filters) are flushed below 1e-30 at the start of each frame and after a gap.
- **Hashes:** `DecoderDeterminismTests` pins the PCM of a stereo and a pseudo-stereo fixture; `MeasurementDeterminismTests` scans the assembly, which it already does for the MPEG decoder.

## Cost

### Work units

Charged through `DecodeContext.AddWork` before the work, per frame, in the units of [decoders.md](decoders.md):

| Stage | Units | Basis |
| --- | --- | --- |
| Core | 41 per core sample and channel | the MPEG decoder's Layer III stage, unchanged |
| Output | 22 per output sample and channel | the charge every decoder makes per sample written |
| Band replication | 400 per output sample and channel, off frames included | AAC's SBR weight for the same stages (analysis and synthesis banks, generation, adjustment), as a first weight; step 3 measures it in double precision and sets it so that `DecoderWorkTests` holds |
| Pseudo-stereo | 16 per output sample | a first-order and a second-order filter, the delay line and the mix |

A stereo frame costs 2 × (41 × 576 + (22 + 400) × 1,152) = 1,019,520 units; a mono frame with pseudo-stereo 41 × 576 + 22 × 2 × 1,152 + 400 × 1,152 + 16 × 1,152 = 553,536.

### Per-byte allowance

`WorkPerInputByte` of `Mp3ProDecoder` is **16,384** (the MPEG decoder's is 4,096): the densest encodes in the fixtures must fit.

| Stream | Bytes per frame | Units per byte |
| --- | --- | --- |
| Nero's 18 kbit/s mono, 16 kHz core, with pseudo-stereo | 81 | 6,834 |
| 32 kbit/s stereo, 22.05 kHz core | 104.5 | 9,756 |
| 20 kbit/s stereo, 22.05 kHz core | 65.3 | 15,612 |
| 24 kbit/s stereo, 24 kHz core | 72 | 14,160 |

A stereo stream below about 22 kbit/s at a 24 kHz core exceeds it; the budget is the larger of 2^35 units and the sum, so such a file stops with `decode.limit` only when it is longer than about 34,000 frames (13 minutes), and then near its end. Step 3 checks every fixture against the allowance, as the MPEG pull request checked its free-format files.

### Memory

Per stream beside the core decoder: per channel a slot buffer of 26 slots of 64 complex doubles (26.6 KB), the analysis and synthesis states (2.6 and 10.2 KB), the previous gains and noise levels of the smoothing and the patch and band tables; the pseudo-stereo's delay line of at most 336 samples. About 85 KB for a stereo stream, bounded whatever the stream's length. The parser's state per stream is the stored header, the tables and the references (under 4 KB), and per frame the record it keeps for the nodes and the series (about 12 bytes).

## Verification

### Fixtures

- **Nero's four encodes** (`mpeg-audio/sample-kit/external-nero-rom-mp3pro-*`): stereo at 64 kbit/s and VBR (22.05 kHz cores), mono at 32 kbit/s (22.05 kHz) and 18 kbit/s (16 kHz). Their reports gain the nodes, statistics and series in step 1; their decode goldens change in step 3 (twice the samples, the new hash, the "SBR CRC-7" tally).
- **New encodes, in `mpeg-audio/mp3pro/`:** the project's own generated audio (the sample kit's `sources/make_sources.py`, which writes its signals from nothing), encoded on the lead's machine by Musicmatch Jukebox 10 (build 10.0.4033), Adobe Audition 3.0 and iMPload where it adds coverage, committed with provenance files that give each tool's name, version and settings and each file's SHA-256, and no installer or binary. Short sources (about 10 s), so each file stays under about 100 KB. They are chosen to cover:
  - constant bitrates from 18 to 96 kbit/s and Musicmatch's quality-based VBR (with its VBRI header frame);
  - mono cores with pseudo-stereo off and on, at more than one width (Audition's "LC Stereo" encodes set it);
  - each core rate: 16 kHz (32 kHz output), 22.05 kHz and 24 kHz (48 kHz output, from a 48 kHz source);
  - coupling on and off, the slot-coded block, header extras and Musicmatch's dual channel setting.
  The private fuzz harness used Musicmatch 10 encodes of the same generated signals as its seeds; picking the public files among them carries the cross-check's figures over.
- **Derived files, in `mpeg-audio/mp3pro/`:** written by a public script, `scripts/fixtures/make_mp3pro_fixtures.py`, from the committed encodes (reproducible, checked by the `fixtures are reproducible` job): one file per finding, each changing one thing in one or a few frames, with the CRC recomputed where the case needs it to hold (a broken CRC, a zeroed element, a length byte changed, the continuity bit flipped, header field 1 set, a header whose tables cannot be built, a border mismatch coded across frequency and one across time, a level out of range, a frame 0 that gates, the crossover above band 32 after a continuity bit of 0, an element that runs into the next frame's main data, reserved bits set, two encodes of different channel modes joined). Each derived file carries the reference decoder's behavior in its description where the private cross-check measured it.
- **The hand-built signature fixtures** (`layer3/mp3pro-*.mp3`, `vbr/vbri-mp3pro.mp3`) carry the signature without valid elements. They keep testing detection; their reports gain the findings their bytes give and they decode as MPEG (the evidence test fails), which step 1 states in their descriptions.
- Every fixture gets its golden report, expected values and decode golden, and its folder's README is regenerated.

### Tests in the repository

- **The CRC:** the two test vectors of [The element](#the-element), and the covered bit counts of all four element kinds.
- **Band tables and patches:** the tables of each header in the fixtures against the reference decoder's crossover and stop band as its output shows them (the band where its high band starts at each output rate), and the 14496-3 cases the clean-room description does not change.
- **The core is unchanged:** the core stage of `Mp3ProDecoder` on `external-nero-rom-mp3pro-cbr64.mp3` gives the PCM the MPEG decoder gives today (`cfe1b5e3…`, the decode golden before step 3).
- **Goldens, descriptions, findings:** `DescriptionTests` and `FindingCoverageTests` over the fixtures; the decode goldens of every fixture.
- **Damaged input:** `CorruptFiles` covers the new fixtures (truncation, flips, garbage). A new `Mp3ProMutationTests` applies the mutation families of the private fuzz harness to the elements of two encodes (bit flips, field values set to 0, 1 and their maximum, the header flag raised and cleared, length changes, zeroed and copied elements, each with the CRC fixed and broken) and requires: no exception and no hang, the findings of the rule each breaks, the work within the allowance, and every concealed or off frame inside a withheld span.
- **`DecoderWorkTests`:** cases for a stereo and a pseudo-stereo stream, at most twice the FLAC reference's time per unit.
- **`DecoderDeterminismTests`:** the PCM hashes above; AAC's hashes unchanged after step 0.
- **`DecodingBoundaryTests`:** no parser code references `Mp3ProDecoder` or the decoder's namespace.

### The cross-check against Musicmatch 10 (private)

- **What runs:** Musicmatch Jukebox 10's mp3PRO decoder (build 10.0.4033) under Wine, as a black box, on every committed mp3PRO fixture and on the private corpus of encodes the fuzz harness used. Its decodes are cached by the input's SHA-256 outside the repository; the cache was emptied on 2026-12-14 and is rebuilt by the private harness (about 4,300 decodes an hour). It cannot run in CI: the decoder is not redistributable.
- **How it compares:** Encspect's output times 32,768, rounded to the nearest and saturated to 16 bits as the reference saturates; 1,152 zero samples in front for a VBR header frame, which the reference writes and Encspect does not; after a frame whose continuity bit flipped, the reference's 576 missing samples taken out of Encspect's output at the place the reference drops them. Per frame and channel, the largest difference in LSB.
- **When:** at the end of step 3 and step 4, and again whenever a decoder change moves a decode golden; the decode goldens and the PCM hashes in CI catch every change in between.
- **Results in the repository:** [development.md](../development.md) gains a section with the files, the tool versions, the figures per file (frames within 2 LSB, the largest difference, the residual frames and their cause), and how to rerun it; no PCM of the reference decoder is committed.

### Acceptance bar (the lead, 2026-12-09)

- **Real encodes:** within 1 to 2 LSB of Musicmatch 10, frame by frame, after clipping and alignment, except frames where the band replication gain reaches its cap. Those frames are measured and listed as residuals with their cause; the comparison reports them apart from the rest.
- **The core** is not changed to match the reference decoder's core.
- **Damaged input:** group 2 within the same bar; groups 1 and 3 by design, listed.

### Residuals known from the prototype

The prototype that the clean-room description was checked with gives these against Musicmatch 10; the implementation is expected to show the same and lists what it shows in [development.md](../development.md):

- **Gain at its cap:** a Musicmatch 10 encode at 32 kbit/s with a 16 kHz core, frames 132 to 134 and similar, up to 55 LSB. The reference takes the same decisions in every frame, and its dequantized envelopes and gains agree to float precision; where the generated high band's energy is far below the gain formula's constant, the gain reaches its cap and amplifies the source band up to 10^5 times, so a difference between the two MP3 cores far below 1 LSB shows through.
- **Core precision under large gains:** up to 14 LSB in a few frames whose bands are patched from source bands 60 to 90 dB below the target; scaling the core by 1 ± 2^-21 reproduces the pattern.
- **Nearly singular covariance:** 3 to 8 LSB on crafted streams whose source bands are pure tones, where float rounding in the core and the analysis moves the prediction coefficients.
- **Output length of one VBR encode** whose next-to-last frame is single-channel in a two-channel stream with a main-data pointer past the reservoir: Encspect's core outputs neither of the last two frames, the reference outputs 288 and 576 samples for them; within 3 LSB over the common length.
- **Two encodes of different channel modes joined:** the reference changes its channel count at the join; Encspect keeps it ([Channels](#channels)).
- **Damaged input** (the fuzz harness's 6,000 mutants of 16 seeds, 231 minimized inputs at its last recount): 85 in group 1 and 22 in group 3 by design; 12 core precision; 15 rows of the capped-gain residual; 95 in group 2 at 3 to 10 LSB, not traced; 2 where the reference's output did not change.

## Implementation order

Each step is one pull request, reviewed by an agent that has not seen the author's conclusions, with the fast checks of [CLAUDE.md](../../CLAUDE.md) green. The implementer reads this document, the clean-room description and the prototype, and never anything the description was written from.

0. **SBR format data to `Core.Abstractions`.** `SbrFormatData` (QMF window at 31-bit precision, noise table V, the ten Huffman tables) written by `make_sbr_tables.py`, AAC reading it; [CLAUDE.md](../../CLAUDE.md)'s list of shared types and [development.md](../development.md)'s table sources updated. Done when AAC's goldens, `AacSbrTablesTests` and `DecoderDeterminismTests` are unchanged and the generator's `--check` passes in the fixtures job.
1. **The parser reads the elements.** The segment's range and mapping, the CRC and its tally, the header with its band tables and patches, the channel data with the Huffman tables, the nodes of [Per frame](#per-frame) without "SBR Decision", the statistics, the series of [Coding graphs and figures](#coding-graphs-and-figures) but "SBR Decisions", the findings that need no decision (`-element-missing`, `-crc-mismatch`, `-data-invalid`, `-continuity-mismatch`, `-header-rejected`, `-header-invalid`, `-element-type-changed`, `-element-overlaps-main-data`, `-before-header`, `-reserved-bits`), the articles, the new encodes and the first derived files, the survey rows and the mp3PRO section of [mpeg-audio.md](../formats/mpeg-audio.md). Done when every fixture's golden is regenerated and explained, `DescriptionTests` and `FindingCoverageTests` pass, the mp3guessenc cross-check is unchanged and the parser's speed on the Nero files is within the entropy pass's bound of 1.5 ([development.md](../development.md#analysis-speed-of-the-lossy-formats)).
2. **The parser takes the decisions.** Status, error state, continuity, the border check and re-bordering, the range check, concealment, the second channel's failure, element type changes, the crossover limit; "SBR Decision", "SBR Decisions" and the remaining findings; the per-frame record for the lent buffer. Done when the decisions of every frame of every fixture and of the private corpus equal the prototype's (compared privately, a list per file).
3. **The decoder.** `Mp3ProDecoder` and its registration, the stream decision and the first-frame gate, the channel count, the reconstruction and the pseudo-stereo, the work units and the allowance, the determinism tests, the decode goldens, the private cross-check meeting the bar with its residuals in [development.md](../development.md), the "As built" section of [lossy-decoders.md](lossy-decoders.md), the measurement goldens that move. Done when the cross-check's figures are in and `DecoderWorkTests` and `DecoderDeterminismTests` pass on every platform.
4. **Damaged units.** The withheld spans of [What is withheld](#what-is-withheld), `WithholdReason.DamagedData` (after Decision 2), the row of [damaged-units.md](damaged-units.md), `Mp3ProMutationTests`, the remaining derived files and their decode goldens, the cross-check rerun on them. Done when every concealed or off frame of the mutation tests and the derived files lies in a withheld span and group 2 meets the bar.

Steps 1 and 2 need no decoder and can land in 0.6 before it; step 3 depends on both, step 4 on step 3.

## Decisions for the lead

1. **The first-frame gate.**
   - (a) Follow the reference decoder: a stream whose first frame has no element, or a header with field 1 not 0, decodes as the core alone at the core rate, with the info finding `mpeg-audio.mp3pro-decoded-as-core`; decoding as mp3PRO also needs the evidence of [Deciding to decode](#deciding-to-decode-as-mp3pro).
   - (b) Decode as mp3PRO whenever the evidence holds, ignoring the gate. A file whose first frame was replaced by an `Info` or `Xing` frame (by a tagger or a cutting tool) would then decode with its band replication, unlike in the reference decoder, and the cross-check would need a second rule for such files.
   - **Recommendation: (a).** The reference decoder is the bar the lead set, the finding tells the user what a player does, and the fields are reported either way.
2. **The reason for withheld output after damage without a failed CRC.**
   - (a) A new reason, "damaged data" (`WithholdReason.DamagedData`), appended to the list; the GUI and the reports show it as they show the others.
   - (b) "Checksum failed" for every case, which is wrong where no checksum failed (an unprotected bit past the CRC's cover).
   - (c) No withholding where no checksum failed, which leaves concealed output in the measurements against the lead's decision on group 1.
   - **Recommendation: (a).**

## Not determined

- **The purpose of the fields without a counterpart in 14496-3** (header field 1, the 2-bit frame field, the bit after the second extra group): what a decoder does with them is known from the reference decoder's output; why an encoder sets them is not. The descriptions say only what is known.
- **Inverse filtering modes:** mp3PRO sends one mode per channel and frame and maps it to chirp factors by a table of its own; whether its four modes mean what 14496-3's "off" to "strong" mean is not shown, so the series names them 0 to 3.
- **Decoders other than Musicmatch 10:** the plan names no second reference; where other decoders differ (the first-frame gate after a CRC failure, the first frames before a header), Encspect follows Musicmatch 10, and its format doc says so.
- **Streams the encoders do not write** (a channel mode change with band replication data on both sides of it, headers whose extras change mid-stream): the reference decoder's behavior there is partly measured only; the derived files cover what was measured, and the rest is group 1 or 3.
