# MP3 Surround: what can be built, and on what basis

**Status:** study, written on 2026-12-24 by a Claude agent (Opus) for the 0.6 item "MP3 Surround decoding" of [plan.md](../plan.md). The study built nothing; what 0.6 built after it is in [mpeg-audio.md](../formats/mpeg-audio.md#mp3-surround-elements). It collects the public sources, the patents, what the committed fixtures show and what a black-box study would need, and ends with a [recommendation](#recommendation), which the lead took on 2026-12-24: the frame around the data in 0.6, decoding after it.

MP3 Surround codes a stereo downmix as MPEG-1 Layer III and puts a description of the 5.1 image into the ancillary bytes of every frame. Encspect detects it and decodes the downmix ([mpeg-audio.md](../formats/mpeg-audio.md#ancillary-data), [the background article](../../src/Encspect.Host/Topics/mp3-surround.md)).

## Result

- **No public source found states the bit stream.** The papers and patents describe the method (Binaural Cue Coding, BCC) and a research prototype; none gives a field order, a field width or a code table of MP3 Surround.
- **The frame around the data can be read now.** The fixtures show a sync pattern, a length in bytes and a CRC-12 that holds in all 22 different elements they contain. No source found describes it.
- **What the CRC protects cannot be read.** Its fields, codebooks and band edges are unknown, and four fixtures of one steady signal cannot give them.
- **Decoding is possible only through a black-box study** of Fraunhofer's encoder and decoder. Whether their license allows that is a decision for the lead ([License](#license)).
- **Recommendation:** read the frame around the data in 0.6, and move decoding after 0.6 behind that decision.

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
- Whether MP3 Surround's decoder uses what a given patent claims is unknown, since its algorithm is not public.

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

### Guesses

Each fits the bytes and none is proven.

- **The sync pattern may be shorter than 12 bits.** The four bits 0011 could be a version or a type. The detection rule in use asks for the bits 0x30 there, which fits both readings.
- **A length of 255 or more** may have an extension, as in ISO/IEC 23003-1; no element comes near it.
- **Two parameter sets per frame, each with a mask of six channels**, would explain the two groups of six bits, and match the thesis's update every 13 ms (half a frame is 576 samples, 13.06 ms).
- **21 bands** would explain the runs of 20 zeros after a longer code in frame 0 (one start value and 20 differences of zero), and match subbands of 2 ERB, of which 44.1 kHz has 21.3.
- **Prefix codes of differences**, as in the thesis, would explain the variable lengths and the repeated short patterns.

### Not shown

- How the data follow the signal: the signal is steady, so only its start and end change it. Frames 0, 1 and 21 differ in kind from the rest.
- Which bits are levels, which coherence, whether time differences are sent, the quantizers, the codebooks, the band edges, and the offset in time between the data and the downmix.
- 48 kHz, other channel layouts and other encoder versions.

## The reference programs

### Where they are

- **On this machine and in the private repository:** no copy was found by file name on 2026-12-24, and the download cache has no entry for the encoder's archive. The private notes hold results of a probe of 2026-12-08, not the programs.
- **Source:** Rarewares' [MP3 Surround page](https://www.rarewares.org/rrw/fhgmp3s.php), which lists the command line releases 1.5 and 1.4 (2008-05-30). `scripts/fixtures/fhg_tool.py` pins the encoder of 1.5 by SHA-256. By the probe's notes, the archive of 1.4 holds the decoder. Fraunhofer no longer distributes them.
- **Running them:** by the same notes the decoder's static 64-bit Linux build runs without Wine and writes six channels of 16 bits (left, right, center, LFE, left surround, right surround). Both programs ask for the license to be accepted.

### License

- By the project's notes on its text, the programs carry a limited use agreement of Agere Systems and Fraunhofer: personal use for non-commercial evaluation, no transfer or distribution, no further copies.
- It also excludes reverse engineering, except in the context of Article 69e of the German Copyright Act.
- **Open for the lead, with legal advice where wanted:** whether encoding and decoding crafted files in order to find the syntax falls under that exclusion. This study takes no position. The committed fixtures were made as ordinary encodes, and reading their bytes needs neither program.

### Experiments

Only if the lead decides they may be run. The CRC is what makes the second group possible: a changed element can be given a valid checksum.

| Group | Input | What it would settle |
|---|---|---|
| Encodes | one channel active, each pair alike, silence | the order of channels and parameter groups, the masks |
| Encodes | level steps of 0.5 dB between two channels, -40 to +40 dB | the level quantizer's steps and range |
| Encodes | one narrow band of noise, moved over the spectrum | the number and edges of the bands |
| Encodes | pairs from equal to independent noise | the coherence quantizer and which pairs have one |
| Encodes | the LFE over level and frequency | its fields and cut-off |
| Encodes | clicks and level jumps at known samples | the parameter sets per frame, the offset in time |
| Encodes | delays between channels of 0 to 1 ms | whether time differences are sent |
| Encodes | 48 kHz, 5.0 input, other bit rates | what the constant fields mean |
| Changed elements | one bit or one code changed, CRC renewed, then decoded | each code's length and meaning, the codebooks, the difference coding |
| Changed elements | a failed CRC, a missing element | the decoder's handling of damage |
| Decoder math | noise and clicks as downmix under constant parameters | gains per band, windows, delay, smoothing, the decorrelators |

- **Size:** about 150 to 200 short encodes and a few thousand changed elements, all scripted.
- **What is likely to come out:** the syntax and the level quantizer, since both can be tested bit by bit. Band edges and windows can be fitted.
- **What may not:** the decorrelators and any smoothing that depends on the signal. A decoder built from fits would be compared within a tolerance, not bit for bit.

## Options

The estimates are rough and are for agents' work. Their basis is mp3PRO decoding: design on 2026-12-15, three steps merged by 2026-12-18, follow-ups until 2026-12-24, with a standard (ISO/IEC 14496-3 SBR) for most of the format and a finished description before the design.

### A. Decode in 0.6

- **Work:** the black-box study (several days, end open), a description, a design, a parser and a decoder (at least mp3PRO's ten days), and a tolerance for the cross-check.
- **Risks:**
  - The license question comes first and may end it.
  - The study may stall on codebooks or decorrelators after most of the cost is spent.
  - The only reference is one decoder, and the only test material comes from one encoder.
  - Six US patents are shown as active.
  - It holds up 0.6 for a format of which the committed test material is four encodes of one signal.

### B. Read the frame around the data in 0.6, without decoding

- **Work:** one small pull request, well below mp3PRO's parser step (built and merged within two days of the design):
  - nodes for the sync pattern, the length, the CRC and the undecoded data;
  - the CRC checked in every frame, with a finding where it fails and the project's usual checksum tally;
  - the size of the elements as a series, and the data rate from the elements and not from the padding;
  - valid elements as further evidence for the detection;
  - fixtures derived from the committed ones (a failed CRC, a length past the segment, a cut element), and the format doc and the article brought up to date.
- **Basis:** the committed fixtures, named as such in the descriptions, since no specification exists.
- **Risks:** small. The frame is known from one encoder version and one signal, so an element that does not fit must stay a plain ancillary segment and not an error in the file. The two groups of six bits stay unnamed.

### C. Leave it at detection

- **Work:** none.
- **Risk:** none to the release. The report keeps counting padding as MP3 Surround data and cannot tell a damaged element from a sound one.

## Recommendation

**B in 0.6, and decoding after 0.6.**

- B is cheap, checks itself through the CRC and needs no program and no license decision.
- Decoding moves behind 0.6 with this trigger: the lead's decision that crafted experiments with Fraunhofer's programs may be run, or a published description of the syntax.
- If the decision is yes, the first step is a study limited to about two days: the changed elements of the table above, aimed at the codebook of the level differences. It decides whether the rest is worth doing.
