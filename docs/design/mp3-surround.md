# MP3 Surround: the study and the decoder's design

**Status:** the study was written on 2026-12-24 by a Claude agent (Opus) for the 0.6 item "MP3 Surround decoding" of [plan.md](../plan.md). The frame around the data was built from it ([mpeg-audio.md](../formats/mpeg-audio.md#mp3-surround-elements)). The same day the lead decided that the decoder goes into 0.6 as well; its design, written then by another Claude agent (Opus) and built in two steps, starts at [Decoder: sources](#decoder-sources). Its five decisions were taken the same day, as recommended ([Decisions](#decisions)).

MP3 Surround codes a stereo downmix as MPEG-1 Layer III and puts a description of the 5.1 image into the ancillary bytes of every frame. Encspect detects it and decodes it to 5.1 ([mpeg-audio.md](../formats/mpeg-audio.md#ancillary-data), [the background article](../../src/Encspect.Host/Topics/mp3-surround.md)).

## Result of the study

- **No published source found states the bit stream.** The papers and patents describe the method (Binaural Cue Coding, BCC) and a research prototype; none gives a field order, a field width or a code table of MP3 Surround.
- **The frame around the data** shows in the fixtures: a sync pattern, a length in bytes and a CRC-12 that holds in all 22 different elements they contain.
- **What the CRC protects** could not be read from the four fixtures of one steady signal. The clean-room description, finished after the study, gives it ([What the description settled](#what-the-description-settled)).

## Public sources

What each says about the bit stream, as opposed to the method.

### Papers

- **Herre, Faller, Ertel, Hilpert, Hoelzer, Spenger: "MP3 Surround: Efficient and Compatible Coding of Multi-Channel Audio"**, AES 116th Convention, 2004, paper 6049 ([Fraunhofer's copy](https://www.iis.fraunhofer.de/content/dam/iis/de/doc/ame/conference/AES-116-Convention_MP3_Surround-EfficientandCompatible_AES6049.pdf), [EPFL's copy](https://infoscience.epfl.ch/record/54903), which was read).
  - States: the parameters are level differences, time differences and coherence between channels (ICLD, ICTD, ICC); they are stored in the ancillary data in a container that identifies them (4.1); 192 kbit/s in all in the listening test (5).
  - Lacks: everything about the container and the coding of the parameters.
- **Faller: "Parametric Coding of Spatial Audio"**, EPFL thesis 3062, 2004 ([record](https://infoscience.epfl.ch/entities/publication/da1d2eb6-c13e-4499-91f5-9fbe2842f2f3)). The most detailed source. Its 5-to-2 BCC was developed with Fraunhofer IIS and led to MP3 Surround (chapter 8).
  - The downmix adds the center at -3 dB to both sides and each surround channel to its side (equation 5.5). The LFE is treated like the center.
  - The decoder takes the left channel as the base for left and left surround, the right for right and right surround, and the sum for the center and the LFE (equation 5.6, 5.3.3).
  - The prototype of the listening test: 44.1 kHz, subbands of 2 ERB (equivalent rectangular bandwidths), a Hann window printed as 2 × 574 samples with 50% overlap, level differences every 13 ms, about 14 kbit/s, no coherence and no time differences (5.3.4).
  - The coding of the parameters in the thesis's experiments: a uniform quantizer of 7 values over ±18 dB for level differences and 8 values for coherence; index differences over time or over frequency, whichever takes fewer bits, one bit to say which, one Huffman codebook (6.2.4).
  - Lacks: the codebook, and any statement that the product codes its data this way.
- **Faller: "Coding of Spatial Audio Compatible with Different Playback Formats"**, AES 117th Convention, 2004, paper 6187 ([record](https://infoscience.epfl.ch/entities/publication/c8ae7c1b-d60e-4c4a-bf63-9d37d79b25da)). Of the 192 kbit/s, about 176 are MP3 and 16 BCC data. It repeats the thesis's downmix and base channels.
- **Faller and Baumgarte: "Binaural Cue Coding, Part II: Schemes and Applications"**, IEEE Transactions on Speech and Audio Processing 11(6), 2003 ([copy](https://typeset.io/pdf/binaural-cue-coding-part-ii-schemes-and-applications-39qaaj3pak.pdf)). The same coding with 4 coherence values (IV-B), and a table of 20 partitions for 32 kHz (Table I). A mono downmix, before MP3 Surround.
- **Herre and others: "Spatial Audio Coding: Next-Generation Efficient and Compatible Coding of Multi-Channel Audio"**, AES 117th Convention, 2004, paper 6186 ([Fraunhofer](https://www.iis.fraunhofer.de/content/dam/iis/de/doc/ame/conference/AES-117-Convention_Spatial_AudioCoding-Next-generation_multi-channelaudio_AES6186.pdf)). Section 5.2 repeats the structure of MP3 Surround and adds nothing on the syntax.

### MPEG Surround

- **ISO/IEC 23003-1:2007** is a later format with its own syntax. The AES papers name MP3 Surround as the first commercial use of the idea that MPEG then took up.
- **A close relative of the frame around the data:** 7.2.4 (Table 107) defines `AncDataElement()` for carrying MPEG Surround in the ancillary data of MPEG-1 and MPEG-2 audio: a 12-bit sync word (0x8E4; 11 bits, 0x472, since Corrigendum 1), type and segment bits, an 8-bit length in bytes with a 16-bit extension at 255, a CRC and the data.
- **MP3 Surround is not that element:** its sync pattern, the meaning of its length and its CRC differ ([Certain](#certain)). The standard therefore supports the reading of the frame by analogy only, and says nothing about the data in it.

### Patents as sources

The texts of US 7,447,317, US 7,394,903, US 7,903,824 and US 7,805,313 were read as OCR of the [USPTO's page images](https://image-ppubs.uspto.gov/dirsearch-public/print/downloadPdf/7447317).

- They place the data in the MP3 ancillary field and describe what a decoder does: base channels, weighting, one coherence value sent for the left and right pairs together (US 7,903,824), the LFE only below a cut-off frequency (US 7,805,313).
- They give parameter rates in general terms and no field, width or table.
- They are not a source of the decoder.

### Searched for without a result

- A specification, a white paper with a syntax, or a decoder under a permissive license.
- Archived pages of mp3surround.com, which could not be opened from here.
- The archived pages of the former all4mp3.com site, which the lead looked at on 2026-12-24: no documentation of the bit stream; they lead to a download form, which the archive cannot submit.

## Patents

Facts only. No source found lists the patents that cover MP3 Surround. These are the ones found from Agere and Fraunhofer whose subject is decoding several channels from a downmix with BCC data, or a part of that. This is not a complete search.

- **Source of the dates:** Google Patents, which marks its status and expiry fields as an assumption and not a legal conclusion. The EPO's register (HTTP 403) and Canada's database (HTTP 429) refused the requests, so no official register has confirmed a date.
- **Countries:** besides the US and EP, the pages of the later families list filings in, among others, AU, BR, CA, CN, JP, KR, MX, NO and RU; only the US and EP entries were looked up. An EP patent's national parts were not checked.

| US patent | Subject | Filed (US) | Expiry shown (US) | EP patent, filed, expiry shown |
|---|---|---|---|---|
| [7,116,787](https://patents.google.com/patent/US7116787B2/en) | synthesis of auditory scenes | 2001-05-04 | 2023-03-19, expired | none listed |
| [7,006,636](https://patents.google.com/patent/US7006636B2/en) | coherence-based coding and synthesis | 2002-05-24 | 2022-11-09, expired | none listed |
| [7,644,003](https://patents.google.com/patent/US7644003B2/en) | cue-based coding and decoding | 2004-09-08 | 2025-06-21, expired | not looked up |
| [7,447,317](https://patents.google.com/patent/US7447317B2/en) | stereo-compatible coding, weighted downmix channel | 2003-10-02 | 2025-12-15, expired | [1668959](https://patents.google.com/patent/EP1668959B1/en), 2004-09-30, 2024-09-30 |
| [7,394,903](https://patents.google.com/patent/US7394903B2/en) | base channels from two downmix channels | 2004-01-20 | 2026-05-16, expired | [1706865](https://patents.google.com/patent/EP1706865B1/en), 2005-01-17, 2025-01-17 |
| [7,391,870](https://patents.google.com/patent/US7391870B2/en) | generating a multi-channel output signal | 2004-09-07 | 2026-12-04, expired | [1774515](https://patents.google.com/patent/EP1774515B1/en), 2005-05-12, 2025-05-12 |
| [7,583,805](https://patents.google.com/patent/US7583805B2/en) | coherence from late reverberation | 2004-04-01 | **2027-01-30**, active | not looked up |
| [7,805,313](https://patents.google.com/patent/US7805313B2/en) | the LFE below a cut-off only | 2004-04-20 | **2027-02-27**, active | [1721489](https://patents.google.com/patent/EP1721489B1/en), 2005-02-23, 2025-02-23 |
| [7,787,631](https://patents.google.com/patent/US7787631B2/en) | cues relative to the transmitted channels | 2005-02-15 | **2028-06-14**, active | 1817768, dates not looked up |
| [7,720,230](https://patents.google.com/patent/US7720230B2/en) | temporal shaping per channel | 2004-12-07 | **2029-02-01**, active | not looked up |
| [7,903,824](https://patents.google.com/patent/US7903824B2/en) | one coherence value for two pairs | 2005-01-10 | **2029-05-04**, active | [1829026](https://patents.google.com/patent/EP1829026B1/en), 2005-09-30, 2025-09-30 |
| [8,204,261](https://patents.google.com/patent/US8204261B2/en) | shaping of diffuse sound | 2004-12-07 | **2030-08-11**, active | [1803325](https://patents.google.com/patent/EP1803325B1/en), 2005-09-12, 2025-09-12 |

- Every EP entry looked up is shown as expired. Six US patents are shown as active, the last until 2030-08-11.
- This is a list of what the pages show, without an assessment.

## What the files show

From the four fixtures `external-fhg-surround-*` (encoder 1.5, 0.5 s of six steady tones, 44.1 kHz), read with throwaway scripts. **Element** is one frame's MP3 Surround data; it starts at the first byte after the frame's main data, or, in the first frame of the files with an Original File Length block, 10 bytes later, behind that block.

### Certain

These hold for every element of the four files.

- **The files hold the same 22 elements**, byte for byte, at constant and at variable bit rate and with and without the block. The data do not depend on the MP3 bit rate here.
- **The first four bytes:**

| Bits | Width | Content |
|---|---|---|
| 0-11 | 12 | 0xCF3 in every element |
| 12-19 | 8 | the element's length in bytes, these four bytes included (29 to 58) |
| 20-31 | 12 | a CRC-12 over the bytes from bit 32 to the element's end |

- **The CRC:** generator x^12 + x^11 + x^3 + x^2 + x + 1 (0x80F), initial value 0xFFF, no final inversion, most significant bit first. It holds in 22 of 22 elements. The first four bytes are not covered.
- **After the element:** in the constant bit rate file the last frame has 384 bytes of ancillary data and an element of 50; the rest is zero. A data rate taken from the ancillary bytes therefore counts padding.
- **The rate:** 16.2 kbit/s over frames 2 to 20, which agrees with the published 16 kbit/s.
- **The data after bit 32 have no fixed positions.** One run of 44 bits and one of 40 bits occur in each of frames 3 to 20, but where they start varies by 68 and 82 bits, so data of variable length come before them.
- **Bits 32 to 43** are 0x603 in every element. **Bits 44 to 55** are two groups of six bits: 000000 000000 in frame 0, 000000 111111 in frame 1, and all ones from frame 2 on. **Bits 56 to 61** are 100100 in every element.

### What the description settled

The study had guesses and open questions here. The clean-room description answers them, and a reader written from it for this design reads all 22 elements to the last bit, with every value in range and the filling bits zero.

| Study | Now |
|---|---|
| The sync pattern may be shorter than 12 bits, the rest a version | 12 bits; the version lies behind the CRC, in the configuration |
| A length of 255 or more may have an extension | there is none; an element has at most 255 bytes |
| Bits 32 to 43, 0x603 in every element | the configuration: present, short form (version 1), two layers, the second of type 3 without a size |
| Bits 44 to 55, two masks of six channels | right: the active channels of the two parameter sets |
| Bits 56 to 61, 100100 in every element | the element needs no earlier one, and the flags of the five parameters coded as plain numbers, set for the LFE only |
| 21 bands of 2 ERB | 20 bands at 44.1 and at 48 kHz |
| Prefix codes of differences | right: pairs of differences, over time or over frequency, with 16 codebooks |
| Whether time differences are sent | no; level differences, and a coherence value per band and set |
| 48 kHz, other layouts | 48 kHz is the same syntax; the only layout is 5.1 |

## The reference programs

- **Source:** Rarewares' [MP3 Surround page](https://www.rarewares.org/rrw/fhgmp3s.php), which lists Fraunhofer's command line releases 1.5 and 1.4 (2008-05-30). `scripts/fixtures/fhg_tool.py` pins the encoder of 1.5 by SHA-256. Fraunhofer no longer distributes them.
- **License:** a limited use agreement of Agere Systems and Fraunhofer: personal use for non-commercial evaluation, no transfer or distribution, no further copies. So neither the programs nor the decoder's PCM go into the repository.
- **The decoder 1.4** runs on 64-bit Linux and writes six channels of 16 or 24 bits. It is the black box the design is checked against ([Cross-check](#cross-check)).

## What was decided after the study

- The study recommended reading the frame around the data in 0.6 (its option B) and decoding later. The lead took that on 2026-12-24, and later the same day moved the decoder into 0.6.
- The study's other options were decoding from black-box experiments alone, which could have stalled on the codebooks, and leaving it at detection.

## Decoder: sources

- **The clean-room description:** no published specification exists. The implementer works from a description without code written under the project's clean-room split ([CLAUDE.md](../../CLAUDE.md), "Architecture rules") and its tables. It is kept privately; the repository gets the facts this document and the format doc state, and the tables as [format data](#tables).
- **What the description was checked against:** the black-box comparison with Fraunhofer's MP3 Surround decoder 1.4. A model written from the description, fed with mpg123's downmix, differs from it by at most 0.83 LSB of 16 bits over 240 s each at 44.1 and 48 kHz, and 99.87% of the 16-bit samples are equal. Crafted streams covered every code of the 16 level codebooks, both versions of the configuration, and about 40 damaged or refused streams. On 16 converter files the model is within 45 units of 24 bits.
- **What this design checked by itself:** a second reader and model, written from the description alone. The reader reads the fixtures (above) and the 147 elements of audio frames and 3 of header frames in the four converter files; the formulas give the band edges exactly and the interpolation weights within 1e-9; all 32 codebooks are complete, prefix-free and without a double entry. The model gave the figures of [Damage](#damage-and-withheld-samples).
- **The committed fixtures**, and new ones ([Fixtures](#fixtures)).

## What the frame reader must change

The description and the detection built from the study agree on the sync pattern, the length, the CRC-12 and its coverage, and the sampling rates. They differ in five places. All but the fourth come from files of another Fraunhofer program, the MP3 SX converter 1.1.0, which adds elements to an existing stereo MP3. The changes were checked with this design's own reader on four of its files.

**What the converter does:** it keeps the audio data and the ancillary bytes of each frame and puts the element behind them, with at most zero bytes after it (other bytes in the last frame). Every frame of its output gets one, silent ones and the header frame included. It takes 44.1 kHz with two channels at 128 to 192 kbit/s, and refuses a file that has elements already.

1. **An element need not come first.** It can follow other ancillary bytes, such as LAME's version string. `ProcessSurround` looks at the segment's first byte only (or behind the Original File Length block), so in the converter's version of a LAME file with silence (192 kbit/s) it finds 24 of 37 elements and reports the other 13 as missing. They lie 44 to 591 bytes into the segment.
   - **Change:** search every byte position of the segment, from the first whole byte behind the frame's main data to where the next frame's main data begin (for the last frame, to the end of its data), for the sync pattern, a length of at least 4 that fits, and a right CRC; the first position where all hold is the element. This also covers the Original File Length block, whose 10-byte skip goes.
   - Without a match, the two places read today (the segment's start, and byte 10 behind the block) still decide between a failed CRC, a wrong length and no element. A sync pattern elsewhere without a right CRC is chance: in random bytes one position in 4,096 has it.
   - The whole segment is read then, not 255 bytes of it. The search skips from one 0xCF to the next.
2. **The naming rule "8 right CRCs, whatever their share"** counted one position per frame. With the search, each byte position of random ancillary data matches by chance once in 2^24, so a long file with 400 random bytes in each of 330,000 frames has about 8.
   - **Change:** at least 8 verified elements, and at least one in 1,000 segments. Chance gives at most one in 11,000 with the largest frames, and a stretch of MP3 Surround in a long joined file still counts.
   - **Short streams** (2026-12-25, the sweep against the reference found the encoder's files of 3 to 7 frames): also named with at least 3 segments, a verified element in every one.
   - The second rule (sync pattern and fitting length in three quarters of the segments) stays, for elements at the two fixed places only.
3. **Elements do not name the encoder of the MP3.** Today they give "Fraunhofer MP3 Surround encoder", before a LAME string in the ancillary data and beside a VBRI header. A converted file was coded by another encoder.
   - **Change:** they name it only where the 12 bits behind the CRC are 0x603, as encoder 1.5 and an older encoder of the family write them in every element (the converter's are 0x152), and no LAME or Gogo string is in the ancillary data. Otherwise they are no encoder evidence, and what follows (string, header, traits) decides.
4. **A mono stream is not MP3 Surround.** The reference decoder ignores elements there. The scan starts at the stream's header whatever its mode.
   - **Change:** only for a stream whose first audio frame has two channels; dual channel is two. Mono frames later in such a stream keep their elements, which are checked and counted.
5. **A header frame can have an element.** The converter gives one to the Xing, Info or VBRI frame of its input, behind that frame's own bytes (381 to 590 bytes in). LAME's and Fraunhofer's own header frames have none.
   - **Change:** search the header frame too, from the end of its side information. A verified element is a node and counts in the checksum tally, and nowhere else: not in the frames, sizes, series, naming or encoder evidence. Without one nothing is reported.
   - **Applied for an Info frame.** Encspect gives no output for header frames. The reference drops the element with a Xing or VBRI frame and applies it to an Info frame's silence, and so does the decoder: its active-channel flags start the activity fade, which moved the back channels of the first frames in four of the 43 converter files, by up to 69 LSB (2026-12-25, the review of step 2).

**A missing element stays a warning,** since both programs write one in every frame.

**Fixtures for the change:** the four converter files ([Fixtures](#fixtures)), and crafted from the committed ones: a chance sync pattern before an element, verified elements in fewer than one in 1,000 segments, a mono stream.

## The data in short

Every frame has an element for its 1,152 samples. Behind the CRC:

- **Configuration:** a bit that repeats the last one, or a short form (version 1) or long form (version 1 or 2, a bit that must be 1, for version 2 an optional 7-bit downmix gain), and the list of layers, each with a type and an optional size.
- **Parameter block (layer type 1):** two parameter sets of 576 samples each. Per set the six active-channel flags; for right, center, LFE, left surround and right surround the level relative to the left channel, in 20 bands (one for the LFE), 17 steps of 3 dB from -24 to +24 dB. A coarse value of 9 steps is coded as pairs of differences or as plain numbers, and an optional bit per value refines it.
- **Layer type 2,** written by the converter: 8 bits, the first a flag, 1 in its files. No decoder that was tried uses it.
- **Coherence (layer type 3),** written by the encoder and the converter: one value of 0 to 7 per band and set, how alike each front channel and its surround channel are, both sides together. No decoder that was tried uses it: with the block as written, all 7, all 0 or removed, decoder 1.4 writes the same samples.
- **Other types,** and a second layer of type 1, are skipped by their size; one without a size ends the element, and the filling bits are not checked then. The same holds for a coherence layer without a size, which decoder 1.4 does not know. Type 2 may occur again and is read each time. No known encoder writes either.

The format doc states the full syntax when the parser is built.

## Where it lives

| Part | Place |
|---|---|
| Element search and CRC | `SurroundElements.cs`, as today |
| Tables, bit syntax of all layers, state between elements | `Surround/SurroundTables.cs`, `Surround/SurroundSyntax.cs` (parser) |
| Decision per frame, figures | `SurroundScan`, extended (parser) |
| Nodes, statistics, series, findings | `MpegAudioParser.Surround.cs`, `ExplainSurround.cs` |
| Synthesis | `Decoding/Surround/`: `SurroundDecoder` (codec ID `mp3surround`), `SurroundFrameDecoder`, `SurroundSynthesis`, `SurroundKernels` |

- **On top of the core's samples, not its subbands.** The synthesis has a transform of its own (1,024 points every 576 samples), and the reference works on the plain decoder output. So it calls `FrameDecoder.DecodeCore`, unchanged, as mp3PRO and MP3+V do, and takes its floats at full scale 1.0.
- **Shared:** the core stage, the held feed and the plan in `DecodeSetup.Shared` (as `PlusVPlan`: the scan's records and the stored bytes, which the decoder reads again with the parser's reader), the spans of the core. New: a real transform of 1,024 points. Nothing goes to `Core.Abstractions`, since no other format uses these tables or codes.
- **Determinism:** the rules for lossy decoders. Doubles throughout, `DetMath` for angles and powers of ten, sums in bin order, with one exception: the smoothing of the levels is in single precision, first the factor, then the two products, then the sum, no fused operation. Its result is rounded to whole decibels and sometimes lies on an exact half, where double precision picks another step. This matches the reference and is as deterministic. Recursive states below 1e-30 are flushed at the start of each frame.
- **Not bit-exact with the reference,** which no tolerance needs: an exact transform stays within 1 LSB of 16 bits.

## When a stream decodes as 5.1

- **The decision** is made where MP3+V's is, on the frames the feed holds (106 at most): the stream is named MP3 Surround by those frames, has two channels, and one of them has a usable element. Then its decoder writes six channels from the first frame on.
- **Elements that begin later** (a joined file): the stream is named, decoded as stereo, and says so (`mpeg-audio.mp3-surround-decoded-as-core`). Waiting for the whole file would make every MP3 be read twice. The reference decides by the first frame with an ancillary byte within the first 8,192 bytes, an Info frame included, so a LAME Info frame without an element gives stereo there; `mpeg-audio.mp3-surround-late-start` looks at the first audio frame and does not say that.
- **A first frame without an element** does not turn the file into stereo, unlike in the reference. The frames before the first usable element are written as the downmix and not measured; an info finding says that programs which decide by the first frame play the file as stereo.
- **Dual channel** decodes as stereo does, to 5.1, with the first channel as left. The channel mode of the header still says dual channel.
- **Frames of the stream that are mono** are off: written as the core in left and right, their elements unused. The reference takes their samples for pairs, applies their elements to these and writes half a frame, which is not copied. A stream that starts in mono is not MP3 Surround.

### Decisions per frame

| Case | Decision | Reason shown |
|---|---|---|
| The element reads whole | decoded | |
| No element | off | no element |
| CRC fails, or a wrong length | off | checksum failed, or length |
| Data end early, a level outside its 17 steps, filling bits not 0 | off, a lost unit ([Damage](#damage-and-withheld-samples)) | data invalid |
| "Same configuration" before any | off | no configuration |
| Version other than 1 or 2, or the bit that must be 1 is 0 | off | configuration not supported |
| Differences over time that refer to an element that is missing or invalid | off, until every parameter is known again | waits for an independent element |
| A mono frame | off | one channel |
| The core's main data are missing | lost | |
| The frame is cut | none, as the frame is left out of the statistics | |

- **Departures from the reference,** only on damaged or crafted streams, listed residuals:
  - It decodes differences against a base it no longer has, which gives wrong levels unnoticed.
  - After a refused configuration it stays off until one with another version comes, while here any accepted one switches back on.
  - It accepts some cut elements by chance, while here data that end early are always invalid.
- **A change of version or form** between elements (joined files) restarts the synthesis, as in the reference. It is judged against the last configuration received, a refused one and one of an invalid element included, and takes place with an accepted one, also where the rest of its element is invalid.
- **A number too large for its group** of plain values or escaped pairs counts modulo the group's range; the element stays valid.
- **Elements far before their frame's end.** The reference does not apply an element whose first byte lies more than 2,048 bytes, less the main data bytes of the next frame, before the end of its frame (1,040 bytes where a 320 kbit/s frame follows at 44.1 kHz). Encspect applies it.
- **An error in the coherence block or in a layer that is skipped** changes nothing in the decoding. It is a finding.

## Synthesis

In the order of the work, per set of 576 samples:

1. Window and transform left and right (1,024 points; the window is flat in the middle, and its two passes add up to 1).
2. How steady each band of the sum is, from recursive averages of 50 ms.
3. Each channel's level in decibels; where the band is steady (over 0.8), smoothed with 500 ms; rounded to whole decibels; scaled so that the powers add up to 1.
4. The base: left for left and left surround, right for right and right surround, the sum for center and LFE. A factor per band brings the base to the common power, at most 3.16, and takes the downmix gain out.
5. A channel that is not active fades out within a few sets.
6. The gains interpolated over the bins, times the base spectrum, back through the inverse transform, window and overlap.
7. The two surround channels delayed by 27 ms (1,190 samples at 44.1 kHz, 1,296 at 48 kHz).

There is no decorrelator and no use of the coherence. The LFE is what its single band leaves: half the amplitude at about 195 Hz, nothing above 300 Hz (44.1 kHz).

**A frame that is off** goes through the same filter bank with the gain 1 for left and right and 0 for the others. The result is the delayed downmix, as the reference writes it, and the change to and from 5.1 is the window's own cross-fade. Steps 1 and 2 go on during it, since they need the downmix only. The reference's synthesis stands still instead, and its first frame with a good element after such a stretch is still the delayed downmix, also before the first element of a file. Its recursive averages then hold other values than here, so the two outputs differ for up to about a second (up to about 3,200 LSB of 16 bits measured); the frames concerned are not measured here.

## What the report shows

### Stream

- **Channels:** 6, in the decoder's order: front left, front right, front center, LFE, back left, back right. That is the WAVE order of 5.1, the reference's order, and the project's rule that a format's only surround pair is the back pair ([architecture.md](../architecture.md#channel-layout)). The nodes of the data use the same names, with "surround" explained in the description.
- **The downmix beside it:** the stream's channel mode stays the frame header's (joint stereo and so on), as for the MPEG-2 multichannel extension, and the Enhancement node gets "Downmix: Stereo" and "Output: 5.1". Whether anything is decoded does not change these fields.
- **Samples:** 1,152 per frame and channel at the core's rate, none trimmed.
- **Delay,** as statistics under "Surround", stated and not removed, as mp3PRO's: "Surround Delay" 576 samples for all channels, "Back Channel Delay" 1,190 or 1,296 more for the back pair.
- **Gapless figures** keep the stored values. A LAME tag's and the Original File Length block's delays count for a stereo decoder; the descriptions say that the 5.1 output lies 576 samples later.
- **Stated gains** (ReplayGain and the like) describe the stereo downmix wherever a stereo tool wrote them. The article says so; the report draws no comparison anyway.

### What `--measure` measures

**Decided: the 5.1 output, and only it.** It is what the stream holds, and every other format measures its full decode: mp3PRO, parametric stereo, the MPEG-2 multichannel extension, although most players play only their core.

- Loudness then follows BS.1770 for 5.1: the back pair counts 1.41, the LFE nothing. The peak can lie above the downmix's, and above full scale, since the output is not clipped.
- **The report says so:** the text of the finding `mpeg-audio.mp3-surround` states that the measurements are those of the 5.1 output, and that players without MP3 Surround play the stereo downmix. The format doc and the article add that a stereo player's loudness and peak differ.
- **Not chosen,** both sets of figures: it needs a second set of measurements per stream in the host, the writers, the CSV and the GUI, and would be due for the four formats above too. If wanted, it is an item of its own.

### Nodes

Under each "Surround Element", in place of "Spatial Data":

- **"Configuration":** "IsRepeated", "IsShortForm", "Version", "IsSupported", "Downmix Gain" (dB, and whether the default), "Layers" with the type and size of each.
- **"Parameter Block":** "Active Channels" per set; "IsIndependent"; "IsDecodedBackward"; per channel a node "Level Differences, Front Right" and so on, with how it is coded (plain numbers, differences over frequency or over time) and the values of both sets in dB. The values are the levels after decoding; the description says that the stream holds differences.
- **"Coherence":** its coding and the values of both sets, 0 to 1 in sevenths. The description says: how alike each front and back channel are, that no decoder the project could compare uses it, and that Encspect shows it and does not apply it.
- **"Converter Flag"** for layer type 2, with what is known: 1 in every element of converted files.
- **"Skipped Layer"** and "Padding".

### Statistics, series and survey rows

Existing: "Surround Frames", the checksums, "Without Surround data", "Surround Data Rate", "Surround Data Size" with its two series.

| Figure and series | Kind | Counterpart |
|---|---|---|
| "Surround Decisions", with the reasons as statistic | category per frame: Decoded, Off, Lost | "SBR Decisions", "PlusV Decisions" |
| "Independent Surround Frames" | flag per frame | "Independent MPEG Surround Frames" |
| "Surround Delta Coding" | share of the frame's level parameters coded over time, percent per frame | "SBR Delta Coding" |
| "Surround Level Refinement" | flag per set | none |
| "Surround Channel Activity" | flag per set and channel | none |
| "Downmix Gain", "Surround Layers", "Surround Configurations" (the number of different ones) | statistics only, constant in practice | "Fixed Downmix Gain" |

- **Not built:** the level and coherence values as graphs, as for MPEG Surround ("not proposed", [eld-mps.md](eld-mps.md#statistics-series-and-survey-rows)); "Surround Parameter Sets", since a frame always has two.
- **The survey** of [coding-graphs.md](coding-graphs.md#the-survey) gets three rows in step 1: decisions and independent frames; delta coding and refinement; channel activity. The row "MP3 Surround element size" loses its remark that nothing else is read.

### Findings

| Finding | Severity | Meaning |
|---|---|---|
| `mpeg-audio.mp3-surround` | info | exists; its text says that 5.1 is decoded and measured, and that players without support play the stereo downmix |
| `-crc-mismatch`, `-element-length`, `-element-missing` | warning | exist; the text adds that these frames are written as the downmix |
| `mpeg-audio.mp3-surround-data-invalid` | warning | an element with a right CRC breaks a rule; the message names it |
| `mpeg-audio.mp3-surround-configuration` | warning | a configuration that is not supported |
| `mpeg-audio.mp3-surround-waits` | warning | frames whose differences refer to a missing element |
| `mpeg-audio.mp3-surround-late-start` | info | the first audio frame has no usable element |
| `mpeg-audio.mp3-surround-decoded-as-core` | info | the elements begin after the frames the decision rests on, or none is usable |
| `mpeg-audio.mp3-surround-coherence-invalid` | info | the coherence block does not read whole or has a value above 7; nothing depends on it |

- **Article:** `mp3-surround` is rewritten: the downmix and the levels, what the coherence says, the converter, stereo and 5.1 players, the delay. No second article; `usac-mpeg-surround` gets a line that points to it.

## Damage and withheld samples

The rule ([plan.md](../plan.md), "One bound for measured audio after damage"): a measured sample is within 4 LSB of 16 bits of the undamaged decode.

**Why a fixed span does not work here.** The smoothing of step 3 remembers levels for as long as a band is steady, and one decibel step is far more than 4 LSB. In a model of the synthesis on synthetic 5.1 signals of 24 s, one missing element changed the output by more than 4 LSB for up to 141 sets (1.8 s), and one lost MP3 frame for up to 274 (3.6 s). The shortest took 3 sets.

**Decided: the decoder carries the bounds of what it does not know.**

- After a loss it keeps, beside the smoothed level, a lowest and a highest possible one per channel and band. A set without a known element sets its level to anything from -24 to +24 dB; each later set moves both bounds by the same formula, and a band that is not steady sets both to the read level.
- The steadiness itself is known where only levels are, as at an Info frame's element, since the downmix is intact. After lost or doubtful MP3 frames it has a margin: per bin (1 - a)^n times the ratio of a reference energy to the present average, weighted as the steadiness is (n sets since the core is right again, a the constant of the 50 ms averages). The reference is the energy of full-scale input, or what the averages hold where that is more, so no lost audio within full scale exceeds it. A band within the margin of 0.8 takes the wider result of both cases.
- Samples count as good once both bounds round to the same decibels in every channel and band, and the overlap and the back channels' delay hold nothing older: 1,152 samples from the start of the last doubtful set for the front, 1,190 or 1,296 more for the back pair. Positions cannot be withheld for one channel, so the later end counts.
- **What it gives** in the model: in 18 cases of a missing element and 24 of one or three lost MP3 frames, no sample past the span differs by more than 4 LSB; in the 24, where this was checked, every sample past it is identical. The spans are 0 to 259 sets (3.4 s), about 110 on average (1.4 s).
- **What counts as lost or doubtful:**
  - A failed CRC-16, lost main data, a gap, and a stream that begins after its first frames.
  - An element with a failed CRC-12, of a wrong length or with invalid data, or a stereo frame without one once elements have begun: what damaged it may have damaged the main data around it, and after dropped or repeated frames the core reads wrong main data, which this is often the only trace of. The 5.1 output can stay wrong long after the core's is right again, so the levels alone are not enough to leave out.
  - An invalid element is often the only trace of frames lost without one in the bit reservoir: its differences over time build on the wrong elements. Nothing builds on an invalid element either.
  - An Info frame's element with a failed CRC-12 or invalid data: the undamaged decode applies it, so levels and activity start unknown. One whose levels are differences over time has nothing to build on and is not applied.
  - The configuration itself, after a unit whose configuration was not read: a failed CRC-12, a wrong length, a missing element, a lost or zeroed frame, or data that end inside the configuration. An element that says "same configuration" is applied as before, under the last one received, but is not measured; only one that brings its own ends this.
  - A change of version or form (which restarts the synthesis) where something is unknown: the undamaged decode may have restarted at an earlier element, so everything is unknown again.
- **What the built decoder leaves out** (2026-12-26):
  - One damage at a time, in encoder 1.5's and the converter's output at 44.1 and 48 kHz. The span runs from the first left-out sample to the last (audio between can be measured again for a while). No measured sample after the first left-out one differed by more than 4 LSB.
  - 30 s files (14: moving voices, channels in turn, LFE sweep, quiet and steady tones, noise bursts, coherence pairs; 12 places each): a lost frame median 1.6 s, average 2.4 s, largest 5.7 s; a failed element 1.6, 2.3 and 6.0 s.
  - 60 s steady files (10: tones, chords, noise, noise common to all channels, a few LSB of signal with dither, each at both rates; 12 places each): a lost frame 2.3, 2.9 and 6.9 s; a failed element 2.3, 2.8 and 7.0 s. A few LSB of signal and tones take longest, noise shortest (1.5 to 1.7 s).
  - 187 files of 3 to 6 s, 2 places each: a lost frame 0.8, 1.0 and 7.1 s, a failed element 0.8, 1.0 and 4.5 s. Many leave out everything to the end, so these are lower bounds.
  - The long spans come from steady material: where every band stays steady, the bounds close only by the smoothing's 2.6 % a set from a width of 48 dB, and a level near the half between two decibels keeps them open longer. The full-scale reference adds its own time, about 1.5 s on noise.
- **What it cannot promise:**
  - A new configuration that only dropped frames carried, without a trace in the elements: an element behind them that says "same configuration" is read with the old gain and measured. Fraunhofer's encoder 1.5 and the converter write no such element; only crafted files do.
  - Samples before the first trace of the damage: main data damaged in a frame whose element still holds are found at the next frame whose element fails, and the transform's overlap reaches about 500 samples back from a damaged frame.
  - Damage that leaves no trace in the elements or the reservoir: whole frames dropped or repeated whose neighbors still parse (a Huffman overrun may be all the core reports), a stream cut at a frame whose main data begin in itself, and corrupted core data without a CRC-16 that damages no element.
- **Cost:** two more levels per channel and band. They are dropped once equal, which single precision never reaches in some steady bands, so there they are held to the end of the stream.

| Case | Written | Measured |
|---|---|---|
| Frame off before the first element, mono, or with data that cannot be applied | the downmix in left and right | no, nor the frames after it until the bounds agree; after a mono frame, as after the frames before the first element |
| A failed CRC-12 (as "checksum failed"), a wrong length, invalid data, or no element once they have begun | the same | no, as a lost unit: with the margin and the doubtful sets as after a lost frame |
| Frames before the first usable element | the downmix | no; from the first usable element on yes, as soon as the overlap and the back channels' delay hold nothing older |
| Lost MP3 frame, main data not available | nothing | no |
| The frames after it (the core is right again after 1,056 samples) | not until the bounds agree ("after a gap") | from there on |
| A stream cut out of a longer one (its first main data are missing) | the same as after a lost frame | the same |
| Core CRC-16 fails | as decoded | no, as "checksum failed", with the margin as after a lost frame |
| Error in the coherence or a skipped layer | 5.1 | yes |

- **A new reason,** `NoSurroundElement`, "no Surround element", beside "no SBR header" and "no fat block", for frames that are off without a failed checksum, and their span.
- **An element whose CRC fails is not applied.** The project's rule decodes a failed unit as read; the unit here is the frame, whose downmix is decoded and written. Its levels would only enter the smoothing and make the span longer, and the reference does not apply them either.
- **The core alone:** the downmix is written wherever the spatial data cannot be used, and never measured in a 5.1 stream. Its two full and four silent channels would mix another program into the figures.
- **Second channel:** the core's spans are counted again over two-channel frames, as in mp3PRO and MP3+V.
- The row of [damaged-units.md](damaged-units.md) is replaced in step 2.

## Combinations

- **mp3PRO:** excluded by the MPEG version (its cores are MPEG-2).
- **MP3+V at the full rate:** both can stand in one frame's ancillary bytes. A stream has one decoder. The rule belongs to the item "Invalid combinations of MP3 extensions" of [plan.md](../plan.md); decided for it: verified elements win over MP3+V's evidence, since they have a checksum and PlusV has none. It is built.
- **mp3HD:** mutually exclusive by the lead's rule, since no known encoder writes both. The host's warning `mp3hd.unexpected-stream` is built; MP3 Surround is decoded as usual.
- **32 kHz, mono, MPEG-2:** not MP3 Surround. The reference programs refuse 32 kHz, and the element has no other band table. Verified elements there get the finding that the same item built.

## Tables

| Table | Size | Form | Check |
|---|---|---|---|
| Codebooks of the level differences | 16 books, 258 codes | `SurroundTables.cs`: per code its length, bits and two values in one 32-bit number | complete (the code lengths fill the code space), prefix-free, no difference pair twice |
| Codebooks of the coherence | 16 books, 285 codes | the same | the same |
| Widths of the plain-number groups | 9 rows | the same file | computed: the width of N^j - 1 |
| Band edges | 2 × 20 numbers | the same file | a test computes them from the ERB formula |
| Interpolation weights | about 1,000 per rate | not stored: computed at the start with `DetMath`, rounded to single | sum 1 per bin; a pinned hash |

- They are format data and get their row in [development.md](../development.md), with the source named as the clean-room description and the crafted streams that used every level code in the black-box comparison.
- The scripts read the codebooks from `SurroundTables.cs`, so there is one copy.

## Cost

- **Work units,** first weights that `DecoderWorkTests` settles: the core's 41 per core sample and channel; 48 per output sample and channel for the synthesis (8 transforms of 1,024 points, the windows, averages and gains of a set come to about 135,000 for its 3,456 output samples); 22 for the write. A frame costs about 578,000.
- **Per byte:** the smallest frames, 32 kbit/s at 48 kHz (96 bytes), need 6,024 units per byte. `WorkPerInputByte` is **8,192**.
- **Memory:** constant, about 200 KB per stream: the input overlap, five averages per bin, the overlap of six channels, the back pair's delay, the weights.
- **Parser:** an element has at most 255 bytes and its reader at most 9 layers, so nothing a file states makes it allocate or loop further. A record keeps the element's bytes (as today) and a few bytes of decisions; the values before it, about 400 bytes, are kept only for an element that refers to them, which no known encoder writes.

## Fixtures

In `tests/fixtures/mpeg-audio/mp3-surround/`, from signals the project makes.

**Encoder 1.5** (`fhg_tool.py`), 3 to 5 s each:

| Fixture | Covers |
|---|---|
| Six voices that move between the channels, 44.1 kHz, 192 kbit/s | the usual case: bands, activity, both difference kinds |
| The same at 48 kHz, variable bit rate | the other band table |
| Each channel alone in turn, silence between | order, activity, silence |
| Quiet steady tones | refined levels, the smoothing |
| Noise bursts at 128 kbit/s | large differences, escapes, no refinement |
| LFE sweep, 20 to 400 Hz | the LFE band's end |
| Front and back pairs from equal to independent noise | the coherence values |

**MP3 SX converter 1.1.0:** four files of 1 s at 44.1 kHz, made as a black box from the project's own noise and tones (committed with step 1):

| Fixture | Input | Covers |
|---|---|---|
| `lame-cbr192-info-gaps` | LAME 3.100, 192 kbit/s, silence at the start and in the middle | elements 44 to 591 bytes in, behind LAME's text and filling; an element in the Info frame |
| `lame-v2-xing` | LAME 3.100, `-V 2` | variable bit rate, an element in the Xing frame |
| `fhg-vbr-vbri` | Fraunhofer's encoder 1.5, stereo, variable bit rate | an element in the VBRI frame |
| `fhg-cbr128-gaps` | Fraunhofer's encoder 1.5, stereo, 128 kbit/s, the same silence | no header frame |

- All have version 2 with the default downmix gain and layer types 1, 2 and 3. There is none at 48 kHz, which the converter refuses.
- The header's frame and byte counts and the LAME tag's CRC-16 no longer fit such a file, since the converter does not update them. The findings on them are right.

**Crafted** (`surround_elements.py`, a writer of elements from values, put into LAME streams without a reservoir):

- random valid elements that use every code of all 32 books, escapes, plain numbers of every group size, both directions;
- version 2 with gain codes 0, 8, 12, 92, 93 and 127, layers with sizes, unknown layers, a second layer of type 1 with and without a size, a repeated configuration, a change of version, refused configurations;
- the errors: a level out of range, filling bits that are not 0, data that end in each block, differences against a missing element, a coherence value above 7;
- the structure: elements missing in the first frame, in all of the first 106, in the middle; a mono frame; a cut start; a lost MP3 frame; a failed core CRC-16.

## Verification

- **Reader:** round trip with the writer, every fixture's elements against the script's reader (`expected.json`), a mutation test like `Mp3ProMutationTests`.
- **Synthesis, as tests without a reference:** an off frame gives the downmix 576 samples later within rounding; equal levels in all channels keep the total power; one active channel leaves the others silent; the delays, by a click.
- **Damage:** `Mp3SurroundDamageTests` loses or fails one unit at many places of the encoder's fixtures and holds every measured sample to the 4 LSB; since the bounds promise more, it also expects identical samples.
- **The usual ones:** report and decode goldens, determinism hashes, `DecoderWorkTests`, `MemoryTests`, `DescriptionTests`, the findings' coverage.

### Cross-check

`scripts/fixtures/check_mp3_surround.py`, the black-box comparison with Fraunhofer's MP3 Surround decoder 1.4: run by hand, not in CI, no PCM committed, the figures in [development.md](../development.md).

- **How:** Encspect's output rounded to 16 bits, halves away from zero, and clipped, against the decoder's 16-bit output; for an `Info` header frame the decoder writes 1,152 samples more at the start, which the script skips; for a Xing or VBRI frame it does not.
- **Bar:** 1 LSB on every sample of every encode, and at least 99% of the samples equal. The core is Encspect's own, so a sample above 1 LSB is sorted by the core's precision: noise at rounding level (up to 2^-21 of each sample) is added to the core, and where that moves it as much it is core precision and listed; otherwise it is a defect. mp3PRO's common factor on the core does not move loud material that clips enough (the sweep of 2026-12-25 found up to 4 LSB in 7 of 576 encodes with core peaks of 2.5 to 3.4 times full scale).
- **A difference in one band** that the noise does not explain is checked against that band's steadiness: at the threshold of 0.8, which switches the smoothing of the levels, rounding decides. Of 49 real files, 46 are within 1 LSB on every sample and three differ by 56 to 477 LSB for this reason ([development.md](../development.md#mp3-surround-decoding)).
- **Listed residuals by design:** the frames after damage and before the first element ([Decisions per frame](#decisions-per-frame)), and samples above full scale at 24 bits, which the program lets wrap.
- **Found by the comparison (built, figures in [development.md](../development.md)):** the listed residuals also hold a refused configuration and one frame of a version change with sized layers, where the program's output differs from what the element states. A converted file's first audio frame reaches into the header frame's bytes; the MP3 Surround decoder keeps them for the bit reservoir, as the program does. The script also has the variants of the crafted fixtures with noise in their frames, and `--surround-core-noise` of PcmDump is the test of core precision.

## Steps

| Step | Content | Rough size |
|---|---|---|
| 0. Frame reader | the five changes of [What the frame reader must change](#what-the-frame-reader-must-change), in its own pull request, before it merges | 150 lines of code, 120 of tests, 8 fixtures |
| 1. Parser | tables, reader, decisions, nodes, statistics, series, findings, survey, format doc, article's first part, the writer script and most fixtures. The report still says stereo | 1,300 code, 900 tests, 900 scripts, about 25 fixtures |
| 2. Decoder (built) | feed and decision, synthesis, registration, six channels in the report, off frames, work, determinism, goldens, the cross-check. After any damage everything to the end of the stream is withheld | 900 code, 600 tests, 300 scripts |
| 3. Damage (built) | the bounds, the spans, the damage tests, [damaged-units.md](damaged-units.md) | 300 code, 500 tests |

- For scale: MP3+V's parser and decoder were about 2,600 lines of code. This one has more syntax and no detection work left.
- Step 2's simple rule for damage is right but wasteful; it keeps the two hard parts in separate reviews. Both steps go into 0.6.

## Decisions

Taken on 2026-12-24, each as this design recommended:

1. **What is measured:** the 5.1 output only, and the report says so ([What `--measure` measures](#what---measure-measures)). Not chosen: the stereo downmix's figures beside it.
2. **Damage:** the level bounds, with about 1.4 s left out after a loss on average, 3.4 s at most in the model ([Damage](#damage-and-withheld-samples)). Not chosen: a fixed span, which would have to be longer than the worst case (3.6 s seen) every time.
3. **Elements whose CRC fails** are not applied; the downmix is written ([Damage](#damage-and-withheld-samples)). Not chosen: decoding them as read, as mp3PRO's.
4. **A file whose first frame has no usable element** is 5.1 all the same, with the info finding `mpeg-audio.mp3-surround-late-start`: one damaged frame at the start does not decide what the rest of the stream is. The reference plays such a file as stereo, and mp3PRO's first-frame gate follows its reference; here the finding says it instead.
5. **Verified elements win over MP3+V data** in one stream, since they have a checksum. Built with the plan's item on invalid combinations ([Combinations](#combinations)).

## Limits of what is known

- **How a decoder should apply the coherence:** no decoder the project could compare does it.
- **Other encoders:** what is said here rests on encoder 1.5, the converter 1.1.0 and one sample file of 2006, whose elements have encoder 1.5's configuration.
