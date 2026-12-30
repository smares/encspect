# mp3PRO decoding

**Status:** design, written on 2026-12-15 by a Claude agent (Opus) for the 0.6 item "mp3PRO decoding" of [plan.md](../plan.md), revised the same day after its independent review and with the lead's decisions of 2026-12-15 ([Decisions](#decisions)). Steps 1 and 2 are built (#539, #540) and step 3 (damaged units) is built. The frames before the first accepted header are written as the core upsampled (2026-12-20, from the black-box comparison with MusicMatch Jukebox 10; [What is withheld](#what-is-withheld)). It fixes where the decoder lives, what the parser reads and reports in every analysis, what the decoder adds, how damaged data are handled, what it costs and how it is checked; the steps under [Implementation order](#implementation-order) each end in one pull request.

mp3PRO keeps spectral band replication (SBR) data in the ancillary bytes of an MPEG-2 Layer III stream, which an mp3PRO decoder uses to rebuild the upper half of the spectrum on top of the MP3 core at twice its sample rate. Encspect detects mp3PRO today from a signature and does not read the data ([mpeg-audio.md](../formats/mpeg-audio.md#ancillary-data)). No specification of the format is public.

## Sources

- **ISO/IEC 14496-3, 4.6.18 (SBR):** mp3PRO's band replication follows it in most places: the band tables (4.6.18.3), the QMF banks (4.6.18.4), the HF generation and envelope adjustment (4.6.18.6 and 4.6.18.7), the syntax of `sbr_header`, `sbr_grid`, `sbr_dtdf`, `sbr_envelope` and `sbr_noise` (4.4.2.8), the SBR Huffman tables (Annex 4.A, Tables 4.A.79 to 4.A.88), the QMF prototype window (Table 4.A.89) and the noise table V (Table 4.A.91). This document cites the clause, table or figure where mp3PRO follows SBR, and says where it departs.
- **The clean-room description:** where mp3PRO departs from 14496-3 (the element's framing and CRC, the fields 14496-3 does not have, the band tables' offsets and limits, the checks a decoder applies to each frame, pseudo-stereo), the implementer works from a words-only description written under the project's clean-room split ([CLAUDE.md](../../CLAUDE.md), "Architecture rules") and from the prototype decoder built with it. Both are kept privately with the reference decodes they were checked against. Nothing of them is copied into the repository but the facts this document states.
- **The reference decoder, as a black box:** MusicMatch Jukebox 10's mp3PRO decoder plug-in (`MP3Pro.cdc`, one file shared by builds 10.0.2058 and 10.0.4033), driven privately under Wine by a host program of the project, on encodes the project made and on files derived from them by a fuzz harness. Its output is the reference for the band replication layer ([Verification](#verification)). The MP3 core under it is Encspect's own, unchanged.
- **The committed fixtures:** the four mp3PRO encodes of Nero's plug-in in `tests/fixtures/mpeg-audio/sample-kit/external-nero-rom-mp3pro-*.mp3` (Nero Burning ROM 28.0.1.7, mp3PRO Audio Plugin 28.0.1.3, from the sample kit's synthetic `music-44k-stereo.wav`), and the encodes this design adds ([Fixtures](#fixtures)). The element's framing, CRC and header can be checked on them; the second extra header group, the patch field, extended data and the length escape occur in no encoder's files and are covered by derived files.
- **Not sources:** the patents on mp3PRO (EP1315148A1, US7334176) and AES paper 5553 describe the method, not the bit stream; this design takes nothing from them.

## Scope

**Built:**

- The band replication data of every frame read in every analysis, as nodes, statistics, series and findings, with its CRC verified.
- A decoder that outputs the band-replicated stream at twice the core rate, on top of the MPEG decoder's core, with mp3PRO's pseudo-stereo for mono streams.
- The project's rules for damaged units ([damaged-units.md](damaged-units.md)): a frame that cannot be decoded is lost, a frame whose CRC fails is decoded as read and left out of the measurements.

**Not built, by decision (the lead, 2026-12-08, 2026-12-09 and 2026-12-15):**

- **The reference decoder's concealment and off runs after damage:** it replaces frames it rejects with levels stepped down from the frame before, and switches band replication off until the next header after some failures. Encspect loses such frames as gaps or decodes them as read ([Damaged and missing data](#damaged-and-missing-data)); where the outputs differ there, the difference is a listed residual by design.
- **What the reference decoder's plug-in does to its output:** it writes 1,152 zero samples for a VBR header frame, drops 576 samples where the continuity bit flips, and saturates to 16 bits. Encspect writes its usual untrimmed float output ([Output](#output)) and the cross-check aligns the two.
- **Output that depends on bytes outside the element:** where a header runs past the element's end, the reference decoder's output depends on bytes that are not part of the element; Encspect reads no further and the frame is lost.
- **Output that is not a number:** after a continuity bit of 0, the reference decoder accepts tables with the crossover above band 32 and writes −32,768 in every sample from there to the end of the stream; Encspect treats such a header as one whose tables cannot be built ([Findings](#findings)).
- **A change of the output channel count in mid-stream:** the session keeps the channel count it opened with, as the MPEG decoder does ([Channels](#channels)).

**Out of scope:** MPEG-1 cores (no mp3PRO encoder writes them, and the reference decoder does not apply band replication at a core rate of 32 kHz or more), MPEG-2.5 cores (rates of 8 to 12 kHz, which the reference decoder refuses), and MP3 Surround, which is the next 0.6 item.

## Terms

- **Core:** the MPEG-2 Layer III stream at 16, 22.05 or 24 kHz; 576 samples per frame and channel.
- **Output rate:** twice the core rate (32, 44.1 or 48 kHz); 1,152 output samples per frame and channel.
- **Segment:** the bytes of one MP3 frame's ancillary data that carry mp3PRO's data; it starts at the first byte after the frame's main data.
- **Element:** the band replication data in the segment: a 4-bit prefix, then the data after the length field. Its bits are counted from its first bit with the length field taken out.
- **Header frame:** a frame whose element carries a header (about one a second in Encspect's test files).
- **QMF slot:** 32 core samples in, 64 output samples out; a frame has 18 slots and a grid of 9 time slots of two QMF slots each.
- **kx, k2:** the first replicated QMF band and the end of the replicated range (14496-3 4.6.18.3); band k starts at k × output rate / 128 Hz.
- **Off frame:** a frame decoded without band replication: the core passes through the two QMF banks at the output rate and the high band is empty.
- **Lost frame:** a frame the decoder cannot decode; it has no output and its positions are a gap ([decoders.md](decoders.md)).

## Where it lives

- **Project:** `Encspect.Formats.MpegAudio`. The syntax, the CRC, the band tables and the per-frame decisions are parser code (namespace `Encspect.Formats.MpegAudio`); the reconstruction is decoder code under `Encspect.Formats.MpegAudio.Decoding`. Parser code references no decoder ([CLAUDE.md](../../CLAUDE.md)); `DecodingBoundaryTests` holds it.
- **Decoder:** `Mp3ProDecoder`, codec ID `mp3pro`, beside `MpegDecoder`; the host registers it next to the parsers.
- **Determinism:** the decoder is a lossy decoder under the rules of [CLAUDE.md](../../CLAUDE.md), and so is the parser code that computes in floating point (the re-bordering's logarithm and the band tables). See [Determinism and precision](#determinism-and-precision).
- **Checksums:** `DeclaresChecksums` is false, as for `MpegDecoder` and `AacDecoder`: the element's CRC covers coded data, which the parser tallies in every analysis ([Checksums](#checksums)); nothing the decoder computes is compared.

### The core stage

The MPEG decoder's `FrameDecoder.Decode` writes to the sink, charges its own work (`DecodeWork.ForSample(4) + 41` per sample and channel of a Layer III frame) and withholds output itself (`MainDataUnavailable`, `AfterGap`, the dependent span of a failed frame CRC). The mp3PRO decoder needs the core's floats before any of that, so step 2 splits it:

- **The core stage** (`FrameDecoder.DecodeCore` or a class of its own) decodes a Layer III frame from the lent buffer into planar floats at full scale 1.0 and reports whether the frame's main data were available. It writes nothing, charges nothing and withholds nothing.
- **`FrameDecoder.Decode`** keeps its behavior on top of the stage: the same charges, withholding and writes. The MPEG decoder's decode goldens and `DecoderDeterminismTests` hashes stay unchanged, which shows the split changed nothing.
- **`Mp3ProDecoder`** calls the stage, charges the core's 41 units per core sample and channel itself ([Cost](#cost)), and maps the core's events to its own output: a frame whose main data are not available is a lost frame ([What is withheld](#what-is-withheld)); the core's after-gap and failed-CRC spans are mapped to the output rate.

### Sharing with AAC's SBR

Parsers do not reference each other, so the AAC project's SBR code cannot be called from the MPEG project.

- **Shared through `Core.Abstractions`:** the format data both use, which 14496-3 defines and which are not code: the QMF prototype window (Table 4.A.89, kept at its 31-bit precision), the noise table V (Table 4.A.91) and the ten SBR Huffman tables (Tables 4.A.79 to 4.A.88). They move to one class, `SbrFormatData`:
  - the window and the noise table from `Encspect.Formats.Aac/Decoding/SbrTableData.cs`, which `scripts/fixtures/make_sbr_tables.py` writes from libxaac (the 24-band window of the 8:3 ratio stays in AAC's file, which only AAC uses);
  - the SBR Huffman tables out of `Encspect.Formats.Aac/HuffmanData.cs`, which also holds AAC's own codebooks and band offsets; `scripts/fixtures/check_aac_tables.py` checks them in their new place;
  - the libxaac notice moves with the data, in the generated file's header and in [THIRD-PARTY-NOTICES.md](../../THIRD-PARTY-NOTICES.md), and [CLAUDE.md](../../CLAUDE.md)'s list of what parsers may use gains `SbrFormatData`.
  AAC's single-precision tables are derived from it at load; `AacSbrTablesTests`' pinned hash and `DecoderDeterminismTests`' AAC hashes stay unchanged, which shows the move changed nothing.
- **Not shared, by design:** the band table builder and the reconstruction. AAC's follow 14496-3 and libxaac in single precision, with the low delay, enhanced low delay and USAC variants woven in. mp3PRO differs in the start offsets, the range limits, the table check, the limiter and noise band division, the patch rule, the time grid, the handling of bands the analysis does not finish, the crossfade between frames, the chirp factors and the gain cap, and it needs double precision ([Determinism and precision](#determinism-and-precision)). A shared builder would carry a switch at each of these points through both decoders, and a change for one format would move the other's hashes. mp3PRO's code is written apart, in the MPEG project, from 14496-3 and the clean-room description; it does not follow AAC's.
- **Shared names:** nodes, statistics and series that mean the same as AAC's carry AAC's names ([What the parser reports](#what-the-parser-reports)).
- **Shared rules for unusable data:** HE-AAC has the rules of [Per-frame decisions](#per-frame-decisions) as built in the 0.6 follow-up pull request (the lead, 2026-12-15): an SBR payload that cannot be used (`aac.sbr-data-invalid`, `aac.sbr-past-fill`, and the header frame of `aac.sbr-header-invalid`) is a gap instead of an upsampled core-only frame, with the after-gap span withheld; the frames after a header whose tables cannot be built are decoded as the core alone and withheld (`AfterGap`), not lost; the frames before the first SBR header are the core upsampled, written as 14496-3 4.5.2.8.2 has a decoder write them (the user, 2026-12-18; mp3PRO does the same, as MusicMatch Jukebox 10 does) and left out of the measurements as withheld samples ("no SBR header", `WithholdReason.NoSbrHeader`); the frames after the last of them, up to each channel's first envelope that codes across frequency and the two settle frames, are written and left out with the same reason (`sbr-cut-before-header.aac`: the five frames before the header and the two after, no hole); after a lost frame the span is built as AAC's gap span is: the first frame after it and the two after that (AAC's settle frames), each at least up to the first frame of each channel that codes its first envelope and noise floor across frequency; a failed SBR CRC-10 stays decoded and is withheld as "checksum failed", as before. A header whose tables build is accepted even when the frame that carries it is lost (the frames after the gap decode under it). A frame whose header's tables cannot be built is lost in each frame that carries the header, so a stream whose encoder repeats a bad header in every frame loses every frame. A parametric stereo stream is also withheld until its ps_data codes across frequency. The streams the decoder decodes without SBR (the first block decides AAC LC, or SBR is signaled absent) lose nothing for a broken payload. A frame with no SBR payload while SBR runs is lost in both (before the first accepted header AAC writes it as the core upsampled and leaves it out of the measurements, as it does a payload before the first header; mp3PRO does the same) (the lead, 2026-12-18; 14496-3 4.5.2.8.2.2 puts a payload after each single channel and channel pair element): mp3PRO's "No element ... lost" (the table above) and AAC's block with a single channel or channel pair element and no payload anywhere, with the same span after it, though reference decoders upsample such a frame from the core. The two formats differ in the spans' lengths.

## The stream

### Deciding to decode as mp3PRO

The parser decides, per stream and in every analysis, whether the stream is mp3PRO (decoded by `mp3pro`) or plain MPEG (decoded by `mpeg-audio`). Frames wait for the decision, as AAC's frames wait for the SBR decision (`DecodeFeed.Decide`).

- **Candidates:** MPEG-2 Layer III at 16, 22.05 or 24 kHz. Every other stream decodes as now.
- **The first-frame gate** ([Decision 1](#decisions)): the reference decoder fixes its output format at the first MP3 frame of the file, a VBR header frame included, and decodes the whole file as the core alone at the core rate when that frame gates. Encspect applies the same test to the first frame of the stream whose element lies inside the stream (see "A cut stream" below). It gates when:
  - its segment's first two bits are not 1 and 1;
  - its mono flag disagrees with the frame's channel mode;
  - its CRC-present bit is 0;
  - the segment range is shorter than 2 bytes (a frame whose element starts inside the stream but has no room for a prefix and a length), or the length runs past it;
  - for an audio frame, the length is 0 or 1 (an element too short for channel data);
  - its CRC holds and its header's field 1 is not 0.
  - A VBR header frame does not settle it when it does not gate: the first frame behind it with an element is judged by the last rule alone, a rejected header (field 1 not 0) with a holding CRC. MusicMatch Jukebox 10 plays such a file as the core alone (observed on a variable bit rate encode whose frame 1 carries a rejected header: the samples equal the core decode's, 22,050 Hz, written under a 44,100 Hz header); `derived-musicmatch10-mp3pro-44k-vbr-q25-first-header-rejected` is the fixture.
- **A cut stream** (the lead's decision, 2026-12-16): a frame whose element cannot be located (its main data begin before the stream and the element starts before it too) gets no band replication: it is off, its output is withheld, and `-before-header` is not raised for it (it has no element). The gate judges the first frame whose element lies inside the stream, and applies from there as for an uncut stream; the frames before it do not count toward the evidence window. MusicMatch Jukebox 10 decodes the same where it opens such a file (the cut stream at the SBR rate, the first frames lost); where it refuses to open the file, Encspect still decodes it in full, as the rule says. `external-nero-rom-mp3pro-cbr64.mp3` cut at its frame 40 is the fixture.
- **Not gating:** a failed CRC in the first frame; a VBRI header frame whose element is short (Nero's and MusicMatch's VBR encodes carry a 3-byte segment with a length of 1 there: `external-nero-rom-mp3pro-vbr-low.mp3` has `C0 1E E8` after the VBRI frame's side information); a first frame whose header's tables cannot be built or whose grid cannot be read. An `Info` or `Xing` frame holds its tag where the segment would start, so it gates.
- **A gated stream** decodes as MPEG at the core rate, with the info finding `mpeg-audio.mp3pro-decoded-as-core` where the stream carries verified elements. The finding says that MusicMatch Jukebox 10 and the players that behave like it play the core alone there, and that other mp3PRO players differ. Its measurements show the core's bandwidth, not the replicated band.
- **Evidence:** besides the gate, at least eight frames among the first 32 frames with side information (a stream with fewer than eight such frames has no evidence) carry an element whose CRC holds and that ends where its length says. The decision is taken at the 32nd frame or at the stream's end. The reference decoder has no such test; it keeps an MPEG-2 file whose first bytes after the main data happen to pass the gate from being decoded at twice its rate with band replication off throughout.
- **Naming:** a stream that is decided and decoded as mp3PRO gets the info finding `mpeg-audio.mp3pro` and the Enhancement node from that decision; any other stream follows the signature rules of [mpeg-audio.md](../formats/mpeg-audio.md#ancillary-data), which mp3guessenc's cross-check holds. The 0.6 item "mp3PRO detection in damaged files" leaves frames the analyzer knows are damaged out of the signature check ([mpeg-audio.md](../formats/mpeg-audio.md#r2-signature)).
- **Frames encoders write near the end:** see [below](#frames-encoders-write-near-the-end).

### Frames encoders write near the end

Observed in Encspect's test files (the black-box comparison with MusicMatch Jukebox 10 and the bytes of the files), not specified anywhere:

- **Where:** `external-musicmatch10-mp3pro-48k-vbr-q50.mp3` (MusicMatch Jukebox 10's mp3PRO plug-in, quality 50, variable bit rate with a VBRI header frame) at 0x6690 and `sample-kit/external-nero-rom-mp3pro-vbr-low.mp3` (Nero Burning ROM 2026, mp3PRO output, variable bit rate with a VBRI header frame) at 0xD134. Each is the second-to-last frame of its file.
- **What:** the frame's header byte 3 and the high bits of its main_data_begin are all ones (`FF F3 54 FF` and `FF F3 20 FF`; main_data_begin 255 and 253 against 15 and 14 free bytes), while its side information is laid out as in the stereo frames around it. The parser reports `mpeg-audio.main-data-overlap` for it.
- **Where it does not occur:** the other mp3PRO encodes of Encspect's test files, the constant bit rate encodes and MusicMatch's quality 25 encode.
- **What the analyzer does:** it leaves such a frame out of the signature check, as any frame whose main data begin before the stream or inside the previous frame's main data, and does not count it as damaged where it is among the stream's last four frames: no "left out" evidence, no step of confidence. It uses the observation for that rule only, no other.

### Rate and samples in the report

As for HE-AAC (`AacConfig.OutputSampleRate`; [aac.md](../formats/aac.md) says such a stream "doubles its output rate and samples"), a stream the parser decides to decode as mp3PRO states the output rate as its `StreamInfo.SampleRate` and counts 1,152 samples per frame, in every analysis. The core rate stays in each frame's header node and becomes the stream statistic "Core Sample Rate". The codec name does not change; the Enhancement node already says mp3PRO.

- **What moves:** the sample rate and sample count of mp3PRO streams in the JSON and CSV reports (no column is added) and in the GUI's stream summary, which [cli.md](../cli.md) and [gui.md](../gui.md) note; the goldens of the four Nero fixtures and of `layer3/derived-nero-rom-mp3pro-cbr64-count1-signs-past-part2-3-length.mp3`.
- **Cross-checks:** mp3guessenc, ffprobe and MediaInfo report the core rate; the MPEG cross-checks map the analyzer's output rate back to the core rate for streams with the Enhancement mp3PRO, and `tests/conformance/mp3pro-samples.json` gains the output rate beside the core rate it lists.
- **Gated streams** and streams that fail the evidence test keep the core rate.

### Containers

The MPEG codec parser also reads MP3 that WAV (ACM), MP4, Matroska and ASF hand it ([mpeg-audio.md](../formats/mpeg-audio.md#packets-from-containers)). The reading, the decision and the decoding apply unchanged where the frames arrive in order with their bit reservoir; the first frame of the gate is the first frame of the routed stream. One derived fixture wraps an mp3PRO encode in a WAV file.

### Channels

- **Stereo core:** two output channels.
- **Mono core:** the element's pseudo-stereo bit, latched in the first frame whose element carries verified channel data (before the first header too), decides between one and two output channels. The decision above is taken after at least one verified element, so the latch is known when the session opens with `DecodeSetup.Channels`. Before the first accepted header both channels carry the same signal (the mono core), and the pseudo-stereo starts with the header; MusicMatch Jukebox 10 writes it so (observed: left and right equal in every frame before the header of a mono encode with pseudo-stereo, and from the header on as Encspect's pseudo-stereo). Encspect latches once; the reference decoder unsets the latch where a rejected or failed header restores its default header and latches again in the next frame, which changes nothing while the bit stays the same, as it does in every encode.
- **A core whose channel mode changes in mid-stream:** the session keeps its channel count, as decision 13 of [lossy-decoders.md](lossy-decoders.md#decisions) has the MPEG decoder do: a mono frame is written to both channels of a two-channel session, and a two-channel frame is averaged into a one-channel session. Only a mono first record without the pseudo-stereo latch followed by a stereo core frame changes what a decoder outputs: the info finding `mpeg-audio.mp3pro-channels-changed` names the first such frame, and the reference decoder changes its channel count there, a listed residual. A stream that starts as stereo, or whose mono core latches pseudo-stereo, has two channels throughout and no finding. A mono header after stereo headers, which sets the reference decoder's latch whatever the bit says, is not read as a change.

### The segment

- **Where it starts:** at the first byte after the frame's main data, rounded up to a byte, in the reservoir's coordinates (the main data of all frames joined, without headers and side information).
- **Where it may end:** at the end of the frame's own bytes, at most 510 bytes on. This range is longer than the frame's ancillary data of [mpeg-audio.md](../formats/mpeg-audio.md#ancillary-data) (rule R1, which ends where the next frame's main data start): the next frame's main data usually reach back into this frame, in Nero's files by 255 bytes, and the reference decoder reads an element that runs over them.
- **Mapping to the file:** the parser maps the element's bytes to file positions through the reservoir's runs, as the Original File Length block is mapped today; a node whose bytes are not contiguous carries its `Ranges`.
- **An element that runs into the next frame's main data** is read as the reference decoder reads it; the bytes belong to two frames, so the parser reports `mpeg-audio.mp3pro-element-overlaps-main-data` (warning). Encoders do not write such elements.
- **A frame has no element** when its first two bits are not 1 and 1, its mono flag disagrees with the core frame's channel mode, its CRC-present bit is 0, its length is 0 or 1, or its length runs past the range. Nothing of it is read then.
- **Flush frames:** the last one to four frames of an encode can be the encoder's flush frames: no element, a one-byte element, a continuity bit of 0 or no CRC. They are decoded as off frames, not lost and not withheld, and raise no finding. A frame counts as a flush frame when it is one of the last four frames of the stream and no frame after it carries a readable element; the decoding feed holds up to four frames without one until it knows. Earlier frames of a longer run at the end have no element (`-element-missing`) and are lost.

### The element

The layout below is what the parser reads; the framing, the CRC and the header can be checked on the Nero fixtures.

- **Prefix, 4 bits:** 1, 1, the header flag, the mono flag (1 for a single-channel core frame). Stereo prefixes are therefore 0xE with a header and 0xC without.
- **Length, 8 bits:** N; 255 is followed by 8 more bits, added. The element is N + 1 bytes: the prefix nibble and the first body nibble form its first byte.
- **CRC, element bits 4 to 11:** a CRC-present bit, then a 7-bit CRC: a CRC-8 register with the generator x^8 + x^6 + x^2 + 1, set to all ones, fed most significant bit first, not inverted, of which the low 7 bits are stored. It covers the element's bits from bit 12 on, at most 60 bits for a mono element, 92 for a mono element with a header, 108 for stereo and 140 for stereo with a header, and up to the element's end where it holds fewer bits. Test vectors, from `external-nero-rom-mp3pro-cbr64.mp3`: frame 100 (stereo, no header, 52 bits covered), element `c8 98 21 ff a0 00 00 00`, CRC 0x09; frame 38 (stereo with a header, 84 bits covered), `ea 13 52 01 84 28 a0 01 c6 00 18 00`, CRC 0x21.
- **Header, when flagged:** a 2-bit field without a counterpart in 14496-3, which only 0 passes; `bs_amp_res`, `bs_start_freq`, `bs_stop_freq`, `bs_xover_band` and 2 reserved bits as in 14496-3's `sbr_header`; a 1-bit field that switches on a 3-bit patch field in each frame; `bs_header_extra_1` and `bs_header_extra_2`; for a mono element, a 2-bit pseudo-stereo width; then the extra fields of 14496-3 when flagged, and one more bit after the second group. Omitted extras take the values 2, 1, 2 and 2, 2, 1, 1.
- **Channel data:** a continuity bit; for a mono element the pseudo-stereo bit, for a stereo one `bs_coupling`; the grid, the direction bits, one inverse filtering mode per channel, a 2-bit frame field the reference decoder does not use, the 3-bit patch field where the header switches it on, the envelopes and noise floors, a slot-coded block per channel and `bs_extended_data`, read once in a coupled element and once per channel in an uncoupled stereo one (14496-3's channel pair element reads it once). The grid has 9 time slots, 3-bit absolute borders and a leading border of at most 3 and a trailing one of at most 12; with coupling, the envelopes come in the order level envelope, level noise, balance envelope, balance noise.
- **End:** the bits read, rounded up to a byte, must equal the element's length. Because `bs_extended_data`'s flag is always read, a frame whose fields end on a byte boundary still has a padding byte.
- **Not in mp3PRO:** `bs_data_extra`, per-band inverse filtering, `bs_add_harmonic_flag` and the sinusoids of 14496-3.
- **Differences across time between resolutions:** a low-resolution band k stands for high-resolution bands 2k and 2k + 1, and reads its reference at 2k, also where the high-resolution table has an odd number of bands; 14496-3 4.6.18.3 pairs the bands of the two tables differently there, so this departs from it.
- **The slot-coded block** (no counterpart in 14496-3): per channel, behind its own presence bit, up to 4 components of up to 4 consecutive QMF bands, each over the frame's first, second or both halves of 18 slots, with a scale index and one signed magnitude per slot. After the envelope adjustment the decoder crossfades each of its bands from the value there to the block's values (the existing value scaled by 1 − g, the block's added); its bands start at any band, so it can act on core bands below kx and on bands above k2.

The bit-level rules of the grid, the Huffman tables chosen for each field, the band tables and the per-frame checks come from the clean-room description; the implementer reads them there, and this document does not restate them.

## Parser and decoder

The work is split so that every analysis reports the same nodes, findings, statistics and series whether or not it decodes ([CLAUDE.md](../../CLAUDE.md): decoding never changes the parser's nodes).

**The parser, in every analysis:**

1. Locates each frame's element ([The segment](#the-segment)) and checks its CRC.
2. Reads the header and the channel data with the Huffman tables, as the MPEG entropy pass reads the core's.
3. Keeps the stream's state: the stored header (with its restore after a rejected header or a failed rebuild) and its band tables, noise and limiter bands and patches, the stored continuity bit, the envelope and noise references, the last border, the coupling role, the 3-bit field, and whether band replication can run.
4. Takes each frame's decision ([Per-frame decisions](#per-frame-decisions)).
5. Writes the nodes, findings and tallies of the frame.

**Where decoding runs,** the parser writes each frame's record into the lent buffer's slots after the core's values, as AAC writes its `SbrRecord`: per channel, the decision, the grid's borders and frequency resolutions, the transient envelope, the inverse filtering mode and the previous one, the envelope and noise levels after summing and re-bordering (doubles, stored as their bits), the coupling role, the slot-coded block's values, and the events the decoder acts on (tables rebuilt, patches rebuilt, history cleared, noise index and smoothing restarted). The band tables are passed when they change, in the same slots, so the decoder holds no copy of the parser's state beyond its own filter memories. A lost frame is passed as `IsUnreadable`, so the decoder is not called for it and the next frame has `FollowsGap`, with two exceptions: a frame lost to a level out of range or to a failure in its second channel is passed as a frame, and the decoder keeps its state through it ([Per-frame decisions](#per-frame-decisions)).

**The decoder:**

1. Decodes the core frame with the core stage to 576 samples per channel, in floats at full scale 1.0.
2. Scales them by 32,768: the band replication works at 16-bit scale (its energies and the constant in its gain formula are in units of 16-bit sample energy), on the core's output before any rounding.
3. Dequantizes the levels and unmaps coupled pairs; runs the QMF analysis (32 bands), the HF generation, the envelope adjustment, the slot-coded block and the QMF synthesis (64 bands), keeping a buffer of 26 QMF slots per channel; for a mono stream with the latch set, the pseudo-stereo.
4. Writes 1,152 samples per channel, divided by 32,768.

### Per-frame decisions

The reference decoder takes one of several decisions on each frame. With the lead's decision of 2026-12-15 (no concealment), Encspect keeps those that decode the stream as coded and turns the others into lost frames:

| Case | Reference decoder | Encspect |
| --- | --- | --- |
| A readable element under a valid header | decoded | **decoded** |
| A first envelope coded across frequency whose leading border differs from where the previous frame ended | re-bordered: stretched to the previous border, its levels raised by the logarithm of the length ratio | **re-bordered** the same way, with `-border-mismatch` |
| Frames before the first accepted header (a stream cut mid-way, or a first header that comes late) | off: the core upsampled to the output rate, band replication off, in the frames' own place (observed) | **off**, written as the core upsampled and left out of the measurements as "no SBR header", not lost, with `-before-header`; a frame whose main data are not available or that follows a lost frame opens a span that stays unwritten for its minimum of 3 frames, and the frames after it are written as the core |
| Flush frames at the end of an encode | off | **off** |
| An element whose CRC fails, without a header | concealed, nothing read (observed: the frames that code across time after it fade the energy above the core band by about 3 dB per frame, 74 to 44 dB over 13 frames, until one codes across frequency) | **decoded as read** and left out of the measurements as "checksum failed"; so are the frames after it that code across time, decoded from what was read, until one codes across frequency (no concealment, the lead, 2026-12-21); lost where it cannot be read |
| An element with a header whose CRC fails | the header is not applied: the frames wait for the next header as they do before the first one (observed) | the header is **not applied**: the frame and the frames to the next header with a valid CRC are **off** and written as the core upsampled, left out of the measurements as "no SBR header" (the frame itself also as "checksum failed"), with the next header rebuilding the tables |
| A continuity bit that differs from the stored one | concealed (the plug-in also drops 576 samples) | **decoded as read**, with `-continuity-mismatch` |
| No element while band replication runs | off until the next accepted header | **lost** |
| A read that fails (the grid, more than 192 values, a range code of 0, extended data past the element, a length that does not match) | concealed | **lost** |
| A header whose field 1 differs from the stored one | rejected, frame concealed | **lost**; the stored header stays |
| A header that builds tables other than those in force, or follows a frame with band replication | a decoder built as the next column describes agrees with its output within 1 to 2 LSB; regenerating the first slots from the new layout differs by 3 to 65 LSB ([development.md](../development.md#mp3pro-decoding)) | the six slots ahead of the frame before keep its generation and the new tables add only the rising half of the new prediction; the two oldest low band slots are empty in the frame; from a later leading border the six slots are the new tables' alone; a header that builds the tables in force after a run without band replication is not such a rebuild |
| A header whose tables cannot be built | off until the next accepted header | the header frame **lost**; the frames after it until the next accepted header (whether it rebuilds or repeats the stored one) **off**, their output withheld like an after-gap span, since they are coded for the tables that failed; when the next header repeats the stored one, the replicated range stays unbuilt, so the slot-coded blocks above its top band are written (observed), but not where the last element read with a right CRC before the header frame carries a continuity bit of 0 (observed: MusicMatch Jukebox 10 writes none there) |
| A first envelope coded across frequency that ends at or before where the previous frame ended, so that no stretch fits | not observed | **decoded as read**: neither stretched nor lost, with `-border-mismatch` |
| A first envelope coded across time whose leading border differs from where the previous frame ended | concealed (observed in loud passages: its replicated band drops to near silence from that frame to the first frame coded across frequency, after which it equals the undamaged decode) | **lost**, and the output up to that frame not written, as after a level out of range: the references start from zero, the decoder's state is kept (no restart) and the noise table moves on by the slots the grid covers from where the previous frame ended; the next frame's border is still checked, so a second such frame in a row is found too |
| A summed level outside the range | the frame is the core alone and the decoder's state is kept (observed: the frames after it equal the undamaged decode within 2 LSB, the noise table moved on by the slots the grid covers) | **lost**, its output not written; the decoder's state is kept the same way (no restart), so the frames after the span (the lost frame and the one after it, one more for the second channel) equal the undamaged decode |
| The second channel of a stereo frame fails after the first was decoded | channel 0 not concealed and not the decode of what was read either (3 dB under the undamaged decode's high band, 26 LSB), the failed channel 9 dB under; the state kept | **lost** (state kept as for a level out of range) |
| An element of the other type (mono after stereo headers, or the reverse) without a header | off until a header of that type | **lost** until a header of that type |
| The first-frame gate | the whole stream at the core rate | the same: the stream decodes as MPEG |

- **After a lost frame** the parser starts the channels' references from zero, sets the last border to the start of the frame, skips the border check in the next frame and the range check of each channel until that channel codes its first envelope and first noise floor across frequency; the decoder clears its filter memories, except after a level out of range, a failure in the second channel or a border that differs across time, where it keeps them. After a border that differs across time the parser keeps the last border and checks the next frame's against it. The output there is withheld ([What is withheld](#what-is-withheld)).
- **Where the reference decoder conceals or goes off,** its output differs from Encspect's in those frames and in the frames its own state then carries; these are residuals by design and do not count against the acceptance bar.

## Output

- **Rate and length:** the output rate, 1,152 samples per channel for every frame decoded, off frames included; none for a lost frame ([Rate and samples in the report](#rate-and-samples-in-the-report)).
- **Delay:** below the crossover the output equals the core's output at twice its rate, 962 output samples later (481 core samples), counted from the core's own untrimmed output: 384 samples from the slot buffer's offsets and 578 from the filter pair. Nothing is trimmed; the delay is reported as a figure of the stream ("SBR Delay", samples), not applied.
- **VBR header frame:** decoded as by the MPEG decoder (it has no position in the output); its segment counts for the first-frame gate only and is not applied to any core frame, so the next frame's segment belongs to the next core frame.
- **Scale:** full scale 1.0, unclipped. The reference decoder saturates to 16 bits; the cross-check compares after clipping Encspect's output the same way.
- **Gated streams:** the MPEG decoder's output at the core rate ([Deciding to decode](#deciding-to-decode-as-mp3pro)).

## What the parser reports

Every analysis reads the elements, decoding or not, of every stream that passes the evidence test, gated or not; a stream that fails it gets no SBR nodes. Names follow AAC's SBR nodes where the field is the same ([CLAUDE.md](../../CLAUDE.md): one concept, one name); fields 14496-3 does not have get names of their own, which the descriptions explain without claiming a meaning nobody has documented.

### Per frame

The region gains an "SBR Elements" list with an "SBR Element" for each frame that has one, built on demand in blocks like the frames. It is not a child of the frame: the element starts after the frame's main data, in the bytes of earlier frames where the reservoir reaches back, and a child lies within its parent (`CorruptFiles` checks it). The parser keeps per frame the element's position and length, the index of the header in force and the frame's decision, and rebuilds the nodes by reading the element again under that header.

- **"SBR Element"** (bytes; `Ranges` where it spans frames), with:
  - "HasSbrHeader" and "IsMonoElement" (the prefix's flags), "Element Length" (bytes), "SBR CRC" (hex, with its check in the description: verified or failed); there is no "HasSbrCrc", since an element always has its CRC (a CRC-present bit of 0 means no element);
  - **"SBR Header"** where flagged: "Header Field 1" (the 2-bit field without a counterpart, which only 0 passes), `bs_amp_res`, `bs_start_freq`, `bs_stop_freq`, `bs_xover_band`, `bs_reserved`, "HasPatchField" (the switch of the 3-bit field), "HasHeaderExtra1", "HasHeaderExtra2", "Pseudo-Stereo Width" (mono elements), the extra fields with AAC's names, and "Header Extra Bit" (the bit after the second extra group);
  - **"Replicated Range"** (Hz, from the tables in force: "kx" and "k2" as bands, with the edges at the output rate), on header frames and on the first frame after the tables change;
  - **"SBR Data"** (bits): "Continuity Bit", "IsCoupled" or "HasPseudoStereo", and per channel "SBR Grid" (frame class with AAC's four names, envelope count, borders as QMF time slots, pointer), "Inverse Filtering", "Frame Field" (the 2-bit field), "Patch Field" (where read), "Envelope Data" and "Noise Floor Data" (bits, not opened value by value), "Slot-Coded Block" (components with first band, band count, range, scale indices; bits) and "Extended Data" where present;
  - "Padding" (bits to the element's end);
  - **"SBR Decision"**: decoded, re-bordered, off or lost, with the reason, a value from a fixed list: CRC failed (decoded as read), continuity bit (decoded as read), before the first header, flush frame, no element, read failed, header field 1, tables not built, under tables that failed, border, range, second channel failed, element type, first-frame gate (the stream decodes as MPEG).
- **A frame without an element** gets no "SBR Element" node; its decision is in the statistics and the series.

### Per stream

The stream's statistics gain an **"SBR"** node (as AAC's, with the children that apply):

- "SBR Frames" (frames with an element), "SBR Headers", "Unread SBR Data" (elements that could not be read), "Verified SBR Checksums" and "Failed SBR Checksums" (AAC's names), "Flush Frames";
- "SBR Data Rate" (bit/s) and its share of the stream's bitrate, "SBR Data Size" (smallest, most common, largest, bytes per frame);
- "Core Sample Rate"; the first header: "Start Frequency", "Stop Frequency", "Crossover Band", "Amplitude Resolution" (AAC's names), "Replicated Range" (Hz), and "HasHeaderChanges" where a later header changes the tables;
- "SBR Frame Classes" and "SBR Envelopes" (AAC's), "SBR Coupling" (share of stereo frames), "SBR Delta Coding", "SBR Inverse Filtering", "Slot-Coded Blocks" (share of channels), "Pseudo-Stereo" (on or off, with the widths used);
- "SBR Decisions": frames decoded, re-bordered, off and lost, each with a count;
- "SBR Delay" (962 samples at the output rate), for streams the parser decides to decode as mp3PRO.

The statistics that HE-AAC has the same concept for ("SBR Data Rate" and its share, "SBR Data Size", "SBR Coupling", "SBR Delta Coding", "SBR Inverse Filtering", "SBR Delay") are queued for AAC in 0.6: step 1 adds them to [plan.md](../plan.md)'s "Coding figures carried over from 0.5" and to the AAC rows of the survey ([Coding graphs and figures](#coding-graphs-and-figures)).

### Descriptions and articles

Each node carries a description naming 14496-3's clause where the field is SBR's (4.4.2.8 and 4.5.2.8) and saying, for the fields without a counterpart, what the field does in a decoder, as the reference decoder's output shows it, without a name for its purpose.

Articles (`src/Encspect.Host/Topics`):

- **`mp3pro`, rewritten in two parts:** step 1 writes what the element carries, how it is framed and protected, where it sits in the reservoir and the first-frame gate; step 2 adds what Encspect decodes, how it handles damaged frames and what it is checked against.
- **`sbr`, extended:** a paragraph on mp3PRO as SBR on an MP3 core, linking `mp3pro`.
- **`mp3pro-slot-coded-block`, new:** the block 14496-3 does not have, how it changes the bands it covers, and how often it occurs in Encspect's test files (with the encoders and settings).
- **`pseudo-stereo`, new:** mp3PRO's time-domain widening of a mono stream (a low-pass part kept in the middle, a delayed and filtered high part added to one side and taken from the other, the width from the header), and how it differs from parametric stereo (`parametric-stereo`).
- **`replicated-bands`, extended:** the replicated range of mp3PRO streams beside HE-AAC's.

## Findings

Per-frame findings are collected as the MPEG parser's other per-frame findings are: one finding with a count and the first frames, pointing to the first frame's "SBR Element" node, or its frame node where it has no element (the "SBR Element" lies in the region's "SBR Elements" list). Per-stream findings point to the node named in the table. Flush frames raise none of them.

| Finding | Severity | Rule it breaks |
| --- | --- | --- |
| `mpeg-audio.mp3pro-element-missing` | warning | a frame of an mp3PRO stream without an element after band replication started, other than the flush frames; the frame is lost |
| `mpeg-audio.mp3pro-crc-mismatch` | warning | the element's 7-bit CRC does not match its covered bits; an element without a header is decoded as read and left out of the measurements, one with a header is not applied (the frames wait for the next header) |
| `mpeg-audio.mp3pro-data-invalid` | warning | the element cannot be read: a grid outside its limits (more than 4 envelopes, 8 in FIXFIX, a pointer past the envelopes, a leading border above 3, a trailing border outside 9 to 12, borders not increasing), more than 192 envelope values, a slot-coded block's range code 0, extended data that runs past the element, a header that runs past it, or bits that do not end at the element's length; the message names the field and its rule |
| `mpeg-audio.mp3pro-continuity-mismatch` | warning | the continuity bit differs from the stored one (1 for every mp3PRO core); the frame is decoded as read |
| `mpeg-audio.mp3pro-continuity-bit-clear` | info | an element's continuity bit is 0 outside the flush frames at the end of the stream; the frame is decoded as read (the black-box comparison with MusicMatch Jukebox 10 shows it writing 576 samples fewer for each such frame) |
| `mpeg-audio.mp3pro-header-rejected` | warning | header field 1 differs from the stored header's (only 0 is accepted) |
| `mpeg-audio.mp3pro-header-invalid` | warning | the header's band tables cannot be built: the range k2 − k0 outside 1 to 48 (36 at 44.1 kHz, 33 at 48 kHz), a master table region without bands (such as start 11 with stop 3 at 44.1 kHz), the crossover at or past the master table's top or above band 32 (whatever the continuity bit), a low-resolution table of fewer than 1 or more than 24 bands, or no valid patch layout (none, or more than 6 patches); the header frame is lost, and the frames up to the next accepted header are decoded without band replication and withheld |
| `mpeg-audio.mp3pro-border-mismatch` | warning | the first envelope starts at another time slot than where the previous frame's last envelope ended; the frame is re-bordered (first envelope coded across frequency; decoded as read where it ends at or before that border) or lost (across time), which the message says |
| `mpeg-audio.mp3pro-envelope-out-of-range` | warning | a summed envelope level outside 0 to 35 steps (0 to 70 at 1.5 dB) |
| `mpeg-audio.mp3pro-element-type-changed` | warning | a mono element after stereo headers, or the reverse, without a header of its own type |
| `mpeg-audio.mp3pro-element-overlaps-main-data` | warning | the element runs into the next frame's main data ([The segment](#the-segment)) |
| `mpeg-audio.mp3pro-before-header` | info, per stream, on the first such frame's "SBR Element" | frames with an element and no accepted header in force (before the first header, or after a header whose CRC failed), which decoders cannot apply (as `aac.sbr-before-header`); their output is written as the core upsampled and left out of the measurements |
| `mpeg-audio.mp3pro-reserved-bits` | info | `bs_reserved` of a header not 0 |
| `mpeg-audio.mp3pro-decoded-as-core` | info, per stream, on the first frame's node | the first-frame gate holds although the stream carries verified elements; MusicMatch Jukebox 10 and the players that behave like it play the core alone, other players differ |
| `mpeg-audio.mp3pro-channels-changed` | info, per stream, on the first frame that changes it | a mono stream without the pseudo-stereo latch turns stereo, so the output channel count would change in mid-stream ([Channels](#channels)) |

- The messages follow the MPEG parser's style: what was found, in which field, and what happens to the frame.
- Each finding has a fixture (`FindingCoverageTests`): derived files of [Fixtures](#fixtures), one per finding.
- The existing `mpeg-audio.mp3pro` stays as it is.
- A lost frame's decode carries no `decode.frame-invalid` of its own: the parser's finding names it, and the host counts the frame as not decoded.

## Checksums

- **"SBR CRC-7":** `ChecksumTally` with `Covers = ChecksumCoverage.CodedData`, counted by the parser in every analysis (stored, checked, failed); the decode record lists it beside "frame CRC-16". It covers at most 140 bits of each element, so it never counts as covering the stream's audio, and a stream is never verified by it.
- A frame whose element fails it is `FailsChecksum`: it is decoded as read and written, and the measurements leave its output and the output that depends on its state out as "checksum failed" ([What is withheld](#what-is-withheld)).
- [damaged-units.md](damaged-units.md)'s survey gains the row: mp3PRO, SBR CRC-7 over the element's first 60 to 140 bits, the frame decoded and written, its output and the dependent frames left out of the measurements.

## Damaged and missing data

The project's rules hold unchanged: a unit the decoder cannot decode is a gap (the lead's rule of 2026-11-01, [lossy-decoders.md](lossy-decoders.md)); a unit whose checksum fails is decoded and written and left out of the measurements, and nothing is withheld on suspicion (the decision of 2026-11-20, [damaged-units.md](damaged-units.md)). "Withheld" below means one of two things, as everywhere in Encspect:

- **Not written** (`DecodeContext.Withhold`, reasons `AfterGap` and `MainDataUnavailable`): the samples are decoded but not written; they keep their positions and count as withheld samples. A lost frame, by contrast, has no positions: the host counts it as not decoded.
- **Left out of the measurements** (`DecodeContext.WithholdFromMeasurements`, reason "checksum failed"): the samples are written; the measurers skip them.

### What is withheld

- **A lost frame** (every "lost" case of [Per-frame decisions](#per-frame-decisions)): no output, no positions. The frames after it are not written (`AfterGap`) from the first frame after the gap up to and including the later of:
  - the third frame after the gap (the core's own 1,056 samples after a gap, at twice the rate and with the 962-sample delay, are 3,074 output samples, within three frames);
  - the frame after the first frame in which every channel codes its first envelope and its first noise floor across frequency (before that frame, values coded across time add to references the gap reset; the frame after it still holds six QMF slots that the frame before adjusted, part of the 962-sample delay).
  A border that differs across time is waited out in the same way, since a frame missing from the file also shows as one, with levels that no longer fit (observed: a frame cut from Nero's VBR encode). An after-gap span that was running keeps what is left of its minimum and still waits for a frame coded across frequency.
  After a level out of range or a failure in the second channel the decoder keeps its state, moves the noise index on by the slots the element's grid covers, and the frames after the lost one are withheld for the lost frame's own QMF tail only (one frame, or until the first frequency-coded frame as above; an after-gap span that was still running keeps what is left of its minimum, in each channel). Otherwise the decoder clears the QMF banks, the slot buffer, the smoothing histories and the pseudo-stereo's filters and delay line, and restarts the noise index (as AAC's SBR does after a gap; the noise floor's phase then differs from an undamaged decode, which is a listed difference).
- **A core frame whose main data are not available:** not written (`MainDataUnavailable` for its own 1,152 positions), then the after-gap span as after a lost frame.
- **Frames without a usable header** (the lead, 2026-12-15, and the black-box comparison with MusicMatch Jukebox 10 of 2026-12-20):
  - **Before the first accepted header:** written, and left out of the measurements as withheld samples ("no SBR header", as AAC's), through the first frame at or after the accepted header in which every channel codes its first envelope and first noise floor across frequency, and the frame after it. They are the core upsampled to the output rate with band replication off, at the alignment of the frames after the header (962 samples of delay). The report counts them as "no SBR header", not "after a gap".
  - **After a header whose tables cannot be built,** up to the next accepted header: decoded as off frames and not written (`AfterGap`), never measured as core-only output, as before. A frame that follows a lost frame or whose main data are not available opens its own span, also before the first header; before it the span ends after its minimum of 3 frames, since band replication is off and nothing depends on the lost state, and the frames after it are written as the core and left out of the measurements as "no SBR header" like the others.
  - **What MusicMatch Jukebox 10 writes** (observed on the committed MusicMatch Jukebox 10 encodes with the headers of their first frames removed, and on a Nero encode; the comparison is private and no PCM is kept): the core upsampled to the output rate in the frames before the first accepted header, the full length of the file, in the output rate and channel count the file opens with, within 2 LSB of Encspect's output in every one of them. Band replication is simply off: the band above the core's cutoff is missing. The frames from the first accepted header on are within 2 LSB of Encspect's, except the header frame and the frame after it of the Nero file (up to 63 LSB), which are the frames left out of the measurements. A first header whose tables cannot be built does not change this; it is a lost frame in Encspect, and the frames to the next accepted header are not written (a listed residual, [development.md](../development.md#mp3pro-decoding)).
- **An element whose CRC fails:** the frame is decoded as read and written; its output and that of the following frames up to the frame after the first one in which every channel codes its first envelope and first noise floor across frequency are left out of the measurements ("checksum failed"), with a gap after them for the measurers.
- **An element with a header whose CRC fails:** the header is not applied, and the frame and the frames to the next header with a valid CRC wait for it as the frames before the first header do: written as the core upsampled and left out of the measurements as "no SBR header", the failed frame also as "checksum failed". The next header rebuilds the tables.
- **A core frame whose CRC-16 fails:** the MPEG decoder's dependent span (the frame and 1,056 core samples after it), mapped to the output rate (twice the position, plus the 962-sample delay: 2 × (576 + 1,056) + 962 = 4,226 samples from its first, which end 770 samples into the third frame after it) and widened to whole frames, which is the frame and the three after it, left out of the measurements, and nothing more: the band replication's coded values are intact, so the frequency-coded frame the element rules wait for does not extend it, and a level out of range in that frame or a later one of the span does not end it (`derived-nero-rom-mp3pro-cbr64-core-crc-fails-far-from-frequency-coded`).
- **The second channel of the core's frames** has spans of its own, which count two-channel frames only. Mono frames feed its band replication with their signal but leave its core state (the overlap and the synthesis history) and its coded references alone, so what a loss or a failed checksum did to them is still there at the next two-channel frame. Positions cannot be withheld for one channel alone, so both channels are.
  - **One more after mono frames:** where mono frames lie between the loss and the second channel's next two-channel frame, its after-gap span waits for one more two-channel frame than it has waited for or would have, once, also where a level out of range or the frames already counted have left it another length (11.2 LSB without this). A failed core CRC-16's count of two-channel frames is one longer too, once (12 LSB without it, in random sequences of stereo and mono frames).
  - **The rules above, again on two-channel frames:** the after-gap span, the element CRC's span and the frames that settle after the first accepted header, with their minimum and their frequency-coded frame, run a second time over the two-channel frames after the damage. The damaged frame itself does not count toward its own element CRC span, but a failed core CRC-16 starts that channel's span whatever mode the frame reads, and the after-gap span runs through mono frames also before the first header.
  - **The core's state** reaches 1,056 core samples into the two-channel frames that follow: after a restart of the core, the next 3 two-channel frames are not written; after a failed core CRC-16 of a two-channel frame, the next 3 are left out of the measurements. A frame lost to a level out of range or to a failure in the second channel keeps the core's state, so it counts as one of these frames.
  - **Frames after them, of the core's state:** a two-channel frame withheld for the second channel's core state is itself wrong to its last sample, and what follows depends on it: the first such frame also withholds the next two frames, the second the next one, the third none, whatever their channels.
  - **Mono frames after them, of the coded references:** a mono frame right after a two-channel frame withheld for the second channel's after-gap span, element CRC or settling is withheld for the same reason, since the 962-sample delay carries that frame's output into it; not after the last frame of a span, and flush frames never.
- **A frame without a usable header inside a span** (a failed header CRC in the frames a gap withholds): a gap's span starts again in full with that frame and each frame without a header after it, and a failed core CRC-16's span before it is followed two frames further. The next header restarts band replication, and the mono frames after it are left out of the measurements as "no SBR header" through the frame after the first one coded across frequency. Two-channel frames are not: they decode as in the undamaged file.
- **The pseudo-stereo's width** restarts at 0 after a reset, and the width an undamaged decode has there can be anything up to the widest, 0.7071. The decoder runs the width's recursion from both ends and leaves the frames out of the measurements ("after a gap", written all the same) until both are within 1/16,384 of this decode's width (an error in the width reaches a sample by at most the two signals that make the side, so this is within 4 LSB at full scale); it has no other cap (the lead, 2026-12-24). A frame whose element the decoder cannot use (no usable header) states no width and ends nothing; a frame lost to a level out of range, or read from a unit that failed its checksum, starts the settling, since an undamaged decode may have another width there. No clause defines the tool and the black-box comparison with Musicmatch 10 did not cover what it keeps over a gap, so the state is not kept.
  - How long that is while the headers keep one width index (the figures are frames of 1,152 samples at 32 to 48 kHz, so seconds hardly depend on the rate):

    | Width index | Target | Frames (32 / 44.1 / 48 kHz) | Seconds |
    |---|---|---|---|
    | 0 | 0, set at once | 1 / 1 / 1 | 0.03 |
    | 1 | 0, approached | 828 / 1,141 / 1,242 | 30 |
    | 2 | 0.448 | 740 / 1,019 / 1,109 | 27 |
    | 3 | 0.7071 | 18 / 25 / 27 | 0.65 |

  - Encspect's pseudo-stereo files change the index as they go, and a frame with index 0 ends the span: with one frame lost at 30 places of each of five of them, at most 32 frames (0.8 s) were left out, the core's own spans included.
- **The delayed output** of a frame that is left out, the band replication's 962 samples at the start of the frame after it, is left out the same way: not written after a frame that is not written (`AfterGap`), left out of the measurements after one the measurements leave out ("checksum failed" or "no SBR header"). The frame's other samples are written and measured as the rules above say. The output rate is twice the core's at every sampling frequency, so the figure is the same for all of them.
- **After a parser gap** the core stage resets itself before it decodes the next frame, and the band replication restarts with it, once: the core keeps the state that frame gives it.
- **Not withheld** (but for the delayed output of a left-out frame before them): flush frames (off frames at the end of every encode, neither lost nor withheld), re-bordered frames, frames decoded as read after a continuity mismatch, and gated streams.

Step 3 checks the spans on derived files: past each span, the output equals the undamaged file's decode, but for two things after a gap:

- the noise floor's phase;
- in a mono stream with pseudo-stereo, the width, which restarts at 0: the side signal differs from the undamaged decode's until the widths agree, and the measurements leave those frames out (above).

For a stream cut mid-way, the output equals the uncut file's decode at the same positions, but for the same two things.

- **The chirp factors** (and the last frame's prediction they smooth) are unknown after a reset or a failed SBR CRC-7: the recursion of 4.6.18.6.2 is followed from both ends, as for the width, and the frames, with the two after them, are left out of the measurements until both are within 1/4,096 (up to 28.4 LSB of 16 bits without it, `external-lamex-mp3pro-cbr64-48k`). A frame without a usable header does not make them known again once an element has failed its CRC: a header that fails it is not applied, and the undamaged decode has a history there (31.1 LSB without this).
- **A header the lost frames may have held:** where the next header of the stream differs from the one in force after a gap, a lost frame or a failed SBR CRC-7, the frames up to it are left out of the measurements (22.0 LSB without it, a cut frame of `external-audition3-mp3pro-44k-cbr48-lcs` that changes the width). The header that ends the doubt takes effect at once, but the filter banks still hold what was made with the old one: the first 962 samples of its frame are left out too (the output delay), and where the pseudo-stereo width is still settling in that frame, the first 962 of the next one (12.2 LSB without it, a join of two encodes). Nor do the elements read with a doubted header settle a chirp factor: the factors stay unknown until elements read under an accepted one narrow them (6.5 LSB without it, three frames after the next header change). A header changed and changed back before the next one, and a change no later header states, are not seen.

`Mp3ProFaultSequenceTests` holds the rules on random sequences of LAME-X's stereo and mono frames with one or two faults (a lost frame, a failed element or core CRC, a level out of range): every sample written and measured, with only the noise floor left out of both decodes, is within 4 LSB of 16 bits of the undamaged decode, in all 300 sequences of the test. More sequences (`MP3PRO_FAULT_SEQUENCES`) held none that differs by more in two further runs of 20,000 each.

### The three groups of damaged input

The lead's decision of 2026-12-09 sorts damaged input by what the reference decoder does with it:

- **Group 1, the reference decoder rejects, mutes or conceals:** Encspect reports the finding that names the field and loses or withholds the frames as above. The outputs differ in those frames by design; the difference is listed and does not count against the acceptance bar.
- **Group 2, values the format allows:** the band replication layer must match the reference decoder within the acceptance bar, wherever the values come from.
- **Group 3, values the reference decoder reads unchecked into noise or clipping** (a coupling bit raised in a frame coded without coupling, and similar): Encspect decodes them by its own arithmetic, reports a finding where the format gives the field a range, and does not imitate the output.

## Coding graphs and figures

The parser reads every element in every analysis, so the figures below need no decoding. The survey of [coding-graphs.md](coding-graphs.md#the-survey) gains an mp3PRO block under "MPEG audio, all layers" with these rows, in step 1 ([Implementation order](#implementation-order)):

| Row | Field and source | Series | Status |
| --- | --- | --- | --- |
| SBR per frame | an element in the frame (a valid prefix and length), read or not | "SBR", a flag series per frame (AAC's name and meaning: SBR data present) | built in step 1 |
| SBR data size | the element's length | "SBR Data Size", bytes per frame (numeric) | built in step 1; AAC's counterpart (the SBR payload's bytes per access unit) queued for 0.6 |
| SBR frame classes and envelopes | the grid of each channel | "SBR Frame Classes" and "SBR Envelopes", per channel (AAC's) | built in step 1 |
| SBR crossover and replicated range | kx and k2 of the tables in force, in Hz at the output rate | "SBR Crossover" and "SBR Upper Edge", Hz per frame (numeric) | built in step 1; AAC's queued row (decision S32 of [spectral-analysis.md](spectral-analysis.md#beside-the-coded-data)) takes the same names |
| SBR patches | each patch's first band, width and source of the tables in force | the patch layout of each header in force, under "SBR" (no series: it changes only with the header) | built in step 2: "Patches" under "Replicated Range" (the layout with the 3-bit field 0) and, where a stream uses field 1, "Patches with Patch Field"; AAC's queued row takes the same form |
| SBR coupling | `bs_coupling` of stereo elements | "SBR Coupling", a flag series per frame | built in step 1; AAC's counterpart queued for 0.6 |
| SBR delta coding | the direction bits: envelopes coded across time | "SBR Delta Coding", the share of a frame's envelopes coded across time (numeric) | built in step 1; AAC's counterpart queued for 0.6 |
| SBR inverse filtering | the mode of each channel (mp3PRO codes one per channel and frame, AAC one per noise band) | "SBR Inverse Filtering", a category series per channel (modes 0 to 3) | built in step 1; AAC's per-band modes queued for 0.6 as the share of each mode |
| SBR decisions | the parser's decision per frame | "SBR Decisions" (Decoded, Re-bordered, Off, Lost), a category series per frame | built in step 1; AAC's counterpart is built ("SBR Decisions": Applied, Lost, Withheld, one value per SBR payload; [Sharing with AAC's SBR](#sharing-with-aacs-sbr)) |
| Slot-coded blocks | the block's presence bit per channel | "Slot-Coded Blocks", a flag series per channel | built in step 1; mp3PRO only |
| Pseudo-stereo width | the pseudo-stereo width of the header in force (mono elements) | "Pseudo-Stereo Width", 0 to 3 per frame (numeric) | built in step 1; mp3PRO only |
| SBR CRC-7 | the element's CRC | statistics only, as AAC's SBR CRC-10: a pass or fail per unit is not a graph | built in step 1 |

- Units and axes follow AAC's rows; series descriptions name 14496-3's fields where they are SBR's.
- Step 1 adds the AAC counterparts marked "queued for 0.6" to [plan.md](../plan.md)'s "Coding figures carried over from 0.5", beside the crossover and patch layout already there.
- The figures of the replicated bands that measurements take ([spectral-analysis.md](spectral-analysis.md)) need decoded PCM at the output rate: they follow from step 2 with no change to the measurers, and the measurement goldens of the mp3PRO fixtures change then.

### Gap items this unlocks

- **[mpeg-audio.md](../formats/mpeg-audio.md#not-yet-covered):** the mp3PRO lines of "Not yet covered" (detected but not decoded; the sizes, the bitrate and its share, the header fields and the replicated range without decoding) are replaced by a section on mp3PRO in step 1 (the fields) and step 2 (the decoding).
- **[plan.md](../plan.md):** "mp3PRO detection in damaged files" keeps its rule and fixture: frames known damaged are left out of the signature check. Verified elements as further evidence are not part of it.
- **[lossy-decoders.md](lossy-decoders.md):** the table of decoders, work units, per-byte allowances and memory gains mp3PRO's rows in step 2, with an "As built: mp3PRO" section.
- **[README.md](../../README.md):** the MPEG audio line and the status say that mp3PRO is decoded, in step 2.

## Determinism and precision

- **Double precision for the band replication.** A model in double precision agrees with the reference decoder within 1 LSB on the encodes; in single precision the prediction coefficients of the HF generation move by up to a quarter in bands whose covariance is nearly singular (tonal source bands), which reaches the output by several LSB. The QMF banks, the HF generation, the adjustment, the synthesis and the pseudo-stereo work in doubles.
- **The core** is the MPEG decoder's core stage, in its own precision, unchanged. Its output enters the band replication as doubles before any rounding.
- **DetMath** for every transcendental function: `Log2` (band tables, the noise band count, the re-bordering raise), `Exp` and `Pow` (dequantization of real-valued levels, the pseudo-stereo's smoothing constant), `Tan` (the pseudo-stereo's filter constant, once per session), `SinCos(k, n)` for the QMF modulation and the crossfade windows, built once per process into tables. `PowerOfTwo` where the exponent is an integer.
- **Transforms** in an order that depends only on their length: the QMF modulation as a direct matrix product or a fixed-order fast transform, not a port of any library's butterflies.
- **No fused multiply-add, no `*Native` or `*Estimate` API, no BCL span sums, no `TensorPrimitives`, element-wise `Vector128` only**, each float kernel `[MethodImpl(MethodImplOptions.AggressiveOptimization)]`, no `ArrayPool<T>.Shared` ([CLAUDE.md](../../CLAUDE.md)).
- **Clamps:** gains are capped as the format caps them (the limiter's cap of 10^10 in energy, 10^5 in amplitude); dequantization exponents are held to the ranges the parser's checks allow (levels 0 to 35 steps, 0 to 70 at 1.5 dB; noise 0 to 35; balance in doubled steps), so no exponent leaves them even if a check is wrong.
- **Flushing:** the recursive states (the gain and noise smoothing of the adjustment, the pseudo-stereo's two filters) are flushed below 1e-30 at the start of each frame and after a gap.
- **Hashes:** `DecoderDeterminismTests` pins the PCM of a Nero stereo fixture and of a pseudo-stereo fixture from the new encodes (no Nero fixture has pseudo-stereo: the bit is 0 in every element of both mono files); `MeasurementDeterminismTests` scans the assembly, which it already does for the MPEG decoder.

## Cost

### Work units

`Mp3ProDecoder` charges through `DecodeContext.AddWork` before the work, per frame, in the units of [decoders.md](decoders.md); the core stage charges nothing of its own ([The core stage](#the-core-stage)):

| Stage | Units | Basis |
| --- | --- | --- |
| Core | 41 per core sample and channel | the MPEG decoder's Layer III stage |
| Output | 22 per output sample and channel | `DecodeWork.ForSample(4)`, the charge per sample written |
| Band replication | 400 per output sample and channel, off frames included | AAC's SBR weight for the same stages (analysis and synthesis banks, generation, adjustment), as a first weight; step 2 measures it in double precision and sets it so that `DecoderWorkTests` holds |
| Pseudo-stereo | 16 per output sample | a first-order and a second-order filter, the delay line and the mix |

A stereo frame costs 2 × (41 × 576 + (22 + 400) × 1,152) = 1,019,520 units; a mono frame 41 × 576 + (22 + 400) × 1,152 = 509,760, and 553,536 with pseudo-stereo (22 more per sample of the second channel, 16 for the processing).

### Per-byte allowance

`WorkPerInputByte` of `Mp3ProDecoder` is **16,384** (the MPEG decoder's is 6,144): the densest encodes must fit.

| Stream | Bytes per frame | Units per byte |
| --- | --- | --- |
| Nero's 18 kbit/s mono, 16 kHz core (frames of 16 and 24 kbit/s; no pseudo-stereo) | 81 | 6,293 |
| Mono with pseudo-stereo, 24 kbit/s frames at a 24 kHz core | 72 | 7,688 |
| Stereo, 32 kbit/s frames at a 22.05 kHz core | 104.5 | 9,757 |
| Stereo, 24 kbit/s frames at a 24 kHz core | 72 | 14,160 |
| Stereo, 16 kbit/s frames at a 24 kHz core | 48 | 21,240 |

- Stereo frames below about 20.7 kbit/s at a 24 kHz core exceed it; MPEG-2 has no rate between 16 and 24 kbit/s, so only stereo at 16 kbit/s or less does. No encoder in Encspect's test files writes stereo below 40 kbit/s: MusicMatch's encoder writes mono cores at 32 kbit/s and below.
- The budget is the larger of 2^35 units and the sum, so such a file stops with `decode.limit` only when it is longer than about 34,000 frames (13 minutes), and then near its end.
- Step 2 checks every fixture against the allowance, as the MPEG pull request checked its free-format files.

### Memory

Per stream beside the core stage: per channel a slot buffer of 26 slots of 64 complex doubles (26.6 KB), the analysis and synthesis states (2.6 and 10.2 KB), the previous gains and noise levels of the smoothing and the patch and band tables; the pseudo-stereo's delay line of at most 336 samples. About 85 KB for a stereo stream, bounded whatever the stream's length. The parser's state per stream is the stored header, the tables and the references (under 4 KB), and per frame the record it keeps for the nodes and the series (about 64 bytes, the same size for the stream's every frame, in the parser's scan) and the two ints of `Entry` that bound the frame's main-data runs (8 bytes for every MPEG frame). The decoder's replay of the scan keeps no record per frame (`KeepsRecords` false), so the decoder's own memory stays bounded whatever the stream's length.

## Verification

### Fixtures

- **Nero's four encodes** (`mpeg-audio/sample-kit/external-nero-rom-mp3pro-*`): stereo at 64 kbit/s and VBR (22.05 kHz cores), mono at 32 kbit/s (22.05 kHz) and 18 kbit/s (16 kHz), pseudo-stereo off. Their reports gain the nodes, statistics and series and the output rate in step 1; their decode goldens change in step 2 (twice the samples, the new hash, the "SBR CRC-7" tally). The same holds for `layer3/derived-nero-rom-mp3pro-cbr64-count1-signs-past-part2-3-length.mp3`, which passes the evidence test.
- **New encodes, in `mpeg-audio/mp3pro/`:** encodes of the project's own generated audio: passages of the sample kit's `music-44k-stereo.wav` and `music-48k-stereo.wav` (written from nothing by its `sources/make_sources.py`; the fuzz harness's seeds were cut from the same files, which their SHA-256 sums confirm). Short passages (about 10 s), so each file stays under about 130 KB.
  - **MusicMatch:** MusicMatch Jukebox 10's encoder plug-in `MP3Pro.out` (builds 10.0.2058 and 10.0.4033 write identical files), run under Wine by the project's own host program. 44.1 and 48 kHz stereo sources go into the plug-in without a resampler; sources at other rates and mono sources would need MusicMatch's resampler, which the host replaces with a stand-in, and would give encodes MusicMatch itself does not write, so none are committed. The provenance names the plug-in file with its version and SHA-256, the host, the settings, and that no resampler was in the path.
  - **iMPload complete MP3pro 1.0** (Fraunhofer encoder, run under Wine through its Export Files dialog): three encodes, `external-impload-mp3pro-*`. The application resamples every source to a 22.05 kHz core and makes a mono source joint stereo, so they add a 48 kHz source at a 22.05 kHz core and a mono source as joint stereo. Its 32 kbit/s setting wrote no audio in this setup.
  - **Adobe Audition 3.0** (mp3PRO (FhG) export, run under Wine through its Save As dialog): three encodes, `external-audition3-mp3pro-*`: the current codec at 64 kbit/s, the legacy high quality codec at 64 kbit/s and the current codec at 48 kbit/s with Low Complexity Stereo. They add CRC-protected frames and an Original File Length block. The provenance names the tool, its version, the installer's SHA-256, the settings and the license basis.
  - No installer or binary is committed, only the encodes, their hashes and the versions.
  - They cover: constant bitrates from 18 to 96 kbit/s and MusicMatch's quality-based VBR (with its VBRI header frame); mono cores with pseudo-stereo off and on, at more than one width (MusicMatch's 32 kbit/s encode of a 48 kHz source sets it); each core rate (16 kHz for 32 kHz output, 22.05 and 24 kHz); coupling on and off, the slot-coded block, header extras and MusicMatch's dual channel setting.
- **Derived files, in `mpeg-audio/mp3pro/`:** written by a public script, `scripts/fixtures/make_mp3pro_fixtures.py`, from the committed encodes (reproducible, checked by the `fixtures are reproducible` job): one file per finding, each changing one thing in one or a few frames, with the CRC recomputed where the case needs it to hold (a broken CRC, a zeroed element, a length byte changed, the continuity bit flipped, header field 1 set, a header whose tables cannot be built, a border mismatch coded across frequency and one across time, a level out of range, a first frame that gates, the crossover above band 32 after a continuity bit of 0, an element that runs into the next frame's main data, reserved bits set, two encodes of different channel modes joined; a header with the second extra group, the patch field, extended data with bytes, the 255 length escape and a second channel that fails, written by `mp3pro_elements.py`), and an encode wrapped in a WAV file. Each derived file states the reference decoder's behavior in its description where the private cross-check measured it.
- **The hand-built signature fixtures** (`layer3/mp3pro-*.mp3`, `vbr/vbri-mp3pro.mp3`) carry the signature without valid elements. They keep testing detection; they fail the evidence test, so they gain no SBR nodes and decode as MPEG, which step 1 states in their descriptions.
- **Real files not committed:** the three Thomson-encoded files of `tests/conformance/mp3pro-samples.json` (FFmpeg's sample archive, downloaded and checked by `check_mp3pro_samples.py`). Step 1 adds to the manifest the output rate, the SBR figures and any findings the analyzer must report, and its `--analyzer` mode checks them; they are also the long files of the speed check and part of the private cross-check.
- Every committed fixture gets its golden report, expected values and decode golden, and its folder's README is regenerated.

### Tests in the repository

- **The CRC:** the two test vectors of [The element](#the-element), and the covered bit counts of all four element kinds.
- **Band tables and patches:** the tables of each header in the fixtures, the failure cases of `-header-invalid`, and the 14496-3 cases the clean-room description does not change.
- **The gate:** `external-nero-rom-mp3pro-vbr-low.mp3` decodes as mp3PRO at 44.1 kHz despite its VBRI frame's short element; the derived gating file decodes as MPEG.
- **The core is unchanged:** the core stage gives, through `FrameDecoder.Decode`, the MPEG decode goldens of every MPEG fixture, and on `external-nero-rom-mp3pro-cbr64.mp3` the PCM the MPEG decoder gives before step 2 (`cfe1b5e3…`).
- **Goldens, descriptions, findings:** `DescriptionTests` and `FindingCoverageTests` over the fixtures; the decode goldens of every fixture.
- **Damaged input:** `CorruptFiles` covers the new fixtures (truncation, flips, garbage). A new `Mp3ProMutationTests` applies the mutation families of the private fuzz harness to the elements of two encodes (bit flips, field values set to 0, 1 and their maximum, the header flag raised and cleared, length changes, zeroed and copied elements, each with the CRC fixed and broken) and requires: no exception and no hang, the findings of the rule each breaks, the work within the allowance, every lost frame followed by its after-gap span, every frame without a usable header withheld, and every frame whose CRC fails inside a span left out of the measurements.
- **`DecoderWorkTests`:** cases for a stereo and a pseudo-stereo stream, at most twice the FLAC reference's time per unit.
- **`DecoderDeterminismTests`:** the PCM hashes above; AAC's hashes unchanged after step 0, the MPEG decoder's after the core stage's split.
- **`DecodingBoundaryTests`:** no parser code references `Mp3ProDecoder` or the decoder's namespace.

### The cross-check against MusicMatch Jukebox 10 (private)

- **What runs:** MusicMatch Jukebox 10's decoder plug-in under Wine, through the project's host, as a black box, on every committed mp3PRO fixture, on the three Thomson-encoded files and on the private corpus of encodes the fuzz harness used. Its decodes are cached by the input's SHA-256 outside the repository. It cannot run in CI: the decoder is not redistributable.
- **How it compares:** Encspect's output times 32,768, rounded to the nearest and saturated to 16 bits as the reference saturates; 1,152 zero samples in front for a VBR header frame, which the reference writes and Encspect does not; after a frame whose continuity bit flipped, the reference's 576 missing samples taken out of Encspect's output at the place the reference drops them; lost frames and the reference's frames at the same positions left out. Per frame and channel, the largest difference in LSB.
- **When:** at the end of steps 2 and 3, and again whenever a decoder change moves a decode golden; the decode goldens and the PCM hashes in CI catch every change in between.
- **Results in the repository:** [development.md](../development.md) gains a section with the files, the tool versions, the figures per file (frames within 2 LSB, the largest difference, the residual frames and their cause), and how to rerun it; no PCM of the reference decoder is committed.

### Acceptance bar (the lead, 2026-12-09 and 2026-12-15)

- **The core** is treated as for plain MP3: it is Encspect's MPEG decoder's, its differences from MusicMatch Jukebox 10's output at the core's level are accepted, and it is not changed to match.
- **The band replication layer** is held to 1 to 2 LSB of MusicMatch Jukebox 10 on real encoder files, frame by frame, after clipping and alignment.
- **Sorting a frame above 2 LSB:** the comparison runs Encspect's decode again with the core's output scaled by 1 + 2^-21 and by 1 - 2^-21 (a change far below 1 LSB of 16-bit audio). A frame whose output moves under that perturbation by at least its difference from the reference is core-sensitive and counts as core precision; any other frame above 2 LSB is a listed residual with its cause, or a defect to fix. Frames where the band replication gain reaches its cap fall under the first rule. A frame the scale cannot move because it lies in the replicated bands falls under the second rule: a listed residual whose cause, core precision, is shown by noise added to the core's samples before the analysis bank (step 3; [development.md](../development.md#mp3pro-decoding)).
- **Damaged input:** group 2 under the same rule; groups 1 and 3 by design, listed. The fuzz harness's 95 group-2 inputs at 3 to 10 LSB that the prototype left untraced were sorted by the same perturbation test on the prototype ([Residuals known from the prototype](#residuals-known-from-the-prototype)); step 3 repeats the sort on Encspect's decoder and records it in [development.md](../development.md).

### Residuals known from the prototype

The prototype that the clean-room description was checked with gives these against MusicMatch Jukebox 10; the implementation is expected to show the same and lists what it shows in [development.md](../development.md):

- **Gain at its cap:** a MusicMatch Jukebox 10 encode at 32 kbit/s with a 16 kHz core, frames 132 to 134 and similar, up to 55 LSB. Rounding the model's core input to whole samples moves these frames by up to 23,000 LSB, ±0.5 LSB of noise about the same, and a scale of 1.0001 not at all: where the generated high band's energy is far below the gain formula's constant, the gain reaches its cap and amplifies the source band up to 10^5 times, so a difference between the two MP3 cores far below 1 LSB shows through. Core precision.
- **Core precision under large gains:** up to 14 LSB in a few frames whose bands are patched from source bands 60 to 90 dB below the target; scaling the core by 1 ± 2^-21 reproduces the pattern in the bands the core's own samples reach.
- **Nearly singular covariance:** 3 to 8 LSB on crafted streams whose source bands are pure tones, where float rounding in the core and the analysis moves the prediction coefficients.
- **Output length of one VBR encode** whose next-to-last frame is single-channel in a two-channel stream with a main-data pointer past the reservoir: Encspect's core outputs neither of the last two frames, the reference outputs 288 and 576 samples for them; within 3 LSB over the common length. Core behavior.
- **Two encodes of different channel modes joined:** the reference changes its channel count at the join; Encspect keeps it ([Channels](#channels)).
- **Damaged input** (the fuzz harness's 6,000 mutants of 16 seeds, 231 minimized inputs at its last recount): 85 in group 1 and 22 in group 3 by design; 12 core precision; 15 rows of the capped-gain residual; 95 in group 2 at 3 to 10 LSB, of which the perturbation test counts 57 as core precision (core-sensitive) and leaves 38 as listed residuals (3 to 10 LSB from the reference, moved by 1 or 2 LSB under the perturbation, cause not traced); 2 where the reference's output did not change. With concealment dropped, every input the reference conceals moves to group 1; step 3 replayed 182 distinct minimized recipes of the harness on Encspect's decoder ([development.md](../development.md#mp3pro-decoding)): 171 are flagged by Encspect (group 1), 11 are not and differ above 2 LSB, counting a frame when it is above 2 LSB and above the same frame's difference in the unmutated seed (7 of the 47 seeds differ above 2 LSB by themselves, which excludes their frames for 38 recipes). The 1 - 2^-21 scale of the core cannot move the replicated bands, so none of the 11 is core-sensitive by it; 3 of them (the 2 of group 2 and the 1 called core precision) are listed residuals with the cause core precision, shown by noise added before the analysis bank, and the other 8 are group 3 because MusicMatch Jukebox 10's own output reaches full scale in every frame above the bar. No group 2 residual is left without a cause.

**Against a second decoder** (2026-12-26): mpg123 with dBpoweramp's mp3PRO patch, a black box, on every committed mp3PRO file ([development.md](../development.md#mp3pro-decoding)). The encodes compared as mp3PRO agree within 2 LSB with at most 0.11 LSB RMS, but for two files with frames of 3 to 9 LSB. On the damaged files the two differ where their rules differ; the largest such difference in measured audio is the slot-coded blocks above the top band that Encspect, following MusicMatch Jukebox 10, writes after an unbuildable header (959 LSB from mpg123's decode).

## Implementation order

Each step is one pull request, reviewed by an agent that has not seen the author's conclusions, with the fast checks of [CLAUDE.md](../../CLAUDE.md) green. The implementer reads this document, the clean-room description and the prototype, and never anything the description was written from.

0. **SBR format data to `Core.Abstractions`.** `SbrFormatData` (QMF window at 31-bit precision, noise table V, the ten SBR Huffman tables), with `make_sbr_tables.py` and `check_aac_tables.py` pointed at it, `HuffmanData` split, the libxaac notice moved, AAC reading it; [CLAUDE.md](../../CLAUDE.md)'s list of shared types and [development.md](../development.md)'s table sources updated. Done when AAC's goldens, `AacSbrTablesTests` and `DecoderDeterminismTests` are unchanged and both scripts' checks pass in their jobs.
1. **The parser.** The segment's range and mapping, the CRC and its tally, the header with its acceptance, rejection and restore, the band tables and patches, the channel data with the Huffman tables, every per-frame decision of [Per-frame decisions](#per-frame-decisions) with the state they need (status, continuity, border check and re-bordering, range check, element type, flush frames, the restart after a lost frame), the stream decision with the gate and the evidence, the output rate in `StreamInfo`; the nodes, statistics, series and findings; the first part of the `mp3pro` article and the other articles; the new encodes and the derived files; the survey rows, the AAC counterparts in [plan.md](../plan.md), the mp3PRO section of [mpeg-audio.md](../formats/mpeg-audio.md), the notes in [cli.md](../cli.md) and [gui.md](../gui.md), `mp3pro-samples.json` and the MPEG cross-checks' rate mapping. Done when every fixture's golden is regenerated and explained, `DescriptionTests` and `FindingCoverageTests` pass, the mp3guessenc cross-check is unchanged, the decisions of every frame of the fixtures and of the private corpus equal the prototype's where the prototype decodes, re-borders or runs off before the first header, leaving out the frames from each lost frame to the end of its restart, where Encspect's reset references and skipped checks may decide differently from the prototype's carried state by design (compared privately, a list per file), and the analysis of the Thomson files stays within the entropy pass's bound of 1.5 against the branch before ([development.md](../development.md#analysis-speed-of-the-lossy-formats)).
2. **The decoder.** The core stage's split, `Mp3ProDecoder` and its registration, the channel count, the reconstruction and the pseudo-stereo, the lost frames and the after-gap spans, the work units and the allowance, the determinism tests, the decode goldens, the private cross-check meeting the bar with its residuals in [development.md](../development.md), the "As built" section of [lossy-decoders.md](lossy-decoders.md), the second part of the `mp3pro` article, [README.md](../../README.md)'s line, the measurement goldens that move. Done when the cross-check's figures are in and `DecoderWorkTests` and `DecoderDeterminismTests` pass on every platform.
3. **Damaged units.** The spans left out of the measurements after a failed CRC, the core's spans mapped, the row of [damaged-units.md](damaged-units.md), `Mp3ProMutationTests`, the decode goldens of the derived files, the span checks of [What is withheld](#what-is-withheld), the perturbation sort of the fuzz inputs, the cross-check rerun on them. Done when every lost frame and failed CRC of the mutation tests and the derived files has its span and group 2 meets the bar.

Queued from step 1's reviews for step 2 (each with its decision, none parked):

- **Derived files** for the paths no golden covered (built in step 2): `mp3pro_elements.py` writes elements (`store_bits`, `layout`, `grow`, which shifts the bit reservoir when an element gets longer), and `make_mp3pro_fixtures.py` derives `header-extra-2` (smoothing, interpolation and limiter gains), `patch-field`, `extended-data`, `length-escape` and `second-channel-failed` from it. Step 3 reuses the writer for its fuzz inputs.
- **Flush frames:** decided in step 2: "no frame after it carries a readable element" is meant strictly. `Mp3ProScan.Finish` takes the last frame with a readable element (`SbrFlags.Readable`, a failed CRC included) as the end of the stream's elements, and only the frames after it can be flush frames.
- **`mpeg-audio.mp3pro-channels-changed`** (built in step 2): narrowed to the case where the decoder's channel count would change, a mono stream without the pseudo-stereo latch that turns stereo; the derived fixture `derived-nero-rom-mp3pro-cbr64-channels-changed` joins the mono file to the stereo one for it.
- **Signature fixtures:** `layer3/mp3pro-*.mp3` and `vbr/vbri-mp3pro.mp3` have the "no mp3PRO elements" sentence in their descriptions (built in step 2).

Step 1 needs no decoder and can land before it; step 2 depends on it, step 3 on step 2.

## Decisions

Taken by the lead on 2026-12-15:

1. **The first-frame gate follows MusicMatch Jukebox 10** ([Deciding to decode](#deciding-to-decode-as-mp3pro)): a stream whose first frame gates decodes as the core alone at the core rate, with the info finding `mpeg-audio.mp3pro-decoded-as-core`, which says that MusicMatch Jukebox 10 and the players that behave like it play the core alone and that other players differ. A short element in a VBRI header frame does not gate. The cost: a gated file's measurements show the core's bandwidth, not the replicated band.
2. **No concealment and no new withhold reason:** the project's rule of 2026-11-01 stays as it is. A frame whose band replication data cannot be decoded is lost, as any unit a decoder cannot decode, with the after-gap span withheld; an element whose CRC fails is decoded as read, written and left out of the measurements as "checksum failed"; MusicMatch Jukebox 10's concealment and its off runs after damage are not imitated, and the differences on such frames are listed residuals by design. Flush frames are neither lost nor withheld ([Per-frame decisions](#per-frame-decisions), [Damaged and missing data](#damaged-and-missing-data)).
3. **Frames without a usable header are withheld, not measured as core-only output:** the frames before the first header of a stream that carries band replication, and the frames after a header whose tables cannot be built, are withheld, not lost: the frames after an unbuildable header like an after-gap span, and the frames before the first header, which this clause first withheld like one too, written as the core instead since 2026-12-20 (superseded, below; [What is withheld](#what-is-withheld)). HE-AAC follows the rule for the frames after a lost frame or an unbuildable header; before the first header it writes the core upsampled (14496-3 4.5.2.8.2), and so does mp3PRO since the black-box comparison with MusicMatch Jukebox 10 shows the same (2026-12-20): written and left out of the measurements, not withheld unwritten ([What is withheld](#what-is-withheld), [Sharing with AAC's SBR](#sharing-with-aacs-sbr)).
4. **The acceptance bar holds the band replication layer only:** the core is treated as for plain MP3, and frames above 2 LSB are sorted by the core-perturbation test ([Acceptance bar](#acceptance-bar-the-lead-2026-12-09-and-2026-12-15)).

## Not determined

- **The purpose of the fields without a counterpart in 14496-3** (header field 1, the 2-bit frame field, the bit after the second extra group): what a decoder does with them is known from the reference decoder's output; why an encoder sets them is not. The descriptions say only what is known.
- **Inverse filtering modes:** mp3PRO sends one mode per channel and frame and maps it to chirp factors by a table of its own; whether its four modes mean what 14496-3's "off" to "strong" mean is not shown, so the series names them 0 to 3.
- **Decoders other than MusicMatch Jukebox 10:** the plan names no second reference; where other decoders differ (the first-frame gate after a CRC failure, the first frames before a header), Encspect follows MusicMatch Jukebox 10, and its format doc says so.
- **Streams the encoders do not write** (a channel mode change with band replication data on both sides of it, headers whose extras change mid-stream): the reference decoder's behavior there is partly measured only; the derived files cover what was measured, and the rest is group 1 or 3.
