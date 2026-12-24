# mp3HD: can the lossless part be decoded?

**Status:** study, written on 2026-12-24 by a Claude agent (Opus) for the 0.6 item "mp3HD: whether the lossless part can be decoded, a study" of [plan.md](../plan.md). The recommendation was taken, and "named and sized" is built; encodes of our own signals made after the study confirmed the frame ([The files](#confirmed-by-encodes)).

mp3HD is Thomson's (later Technicolor's) and Fraunhofer's lossless extension of MP3, released in March 2009: an ordinary MP3 stream, and the data that restores the original samples in an ID3v2 frame.

## Result

- **Recommendation: name and size only, in 0.6.** The method is well documented in public, the bit stream is not. No public source found here gives a field layout, an entropy code or the integer tables, and a lossless decoder needs all of them exactly.
- **The basis for the method is better than expected.** Thomson's own patents describe the codec under its working name "hd3", and lead step by step to its design: the MP3 frequency lines are mapped to an integer MDCT and the difference is entropy coded ([The method](#the-method-as-the-patents-describe-it)).
- **It is not MPEG-4 SLS** as ISO/IEC 14496-3 specifies it. The idea is related, by the inventors' own words ([SLS](#the-claim-that-mp3hd-is-mpeg-4-sls)).
- **The files were not probed.** Inferring the format from crafted inputs touches a clause of the tools' license, so the study stopped there ([The files](#the-files-what-was-not-done-and-why)). The study ran no tool on audio, so the only observations on files are those of the encodes made after it ([Confirmed by encodes](#confirmed-by-encodes)).
- **What would change the recommendation:** the bitstream specification. One is said to have been public until about 2013 ([What to try next](#what-to-try-next)).

## How the sources were read

- **In full text:** the descriptions of US 8,326,639, US 8,326,618, US 8,428,941, US 8,731,946, US 8,620,671, US 9,093,065 and US 8,566,083, on Google Patents.
- **Through a machine summary of the page only:** US 2009/0306993 with its Japanese counterpart JP 5123303, EP 1903559, the forum thread and the press articles. What rests on them should be checked against the text before anything is built on it.
- **ISO/IEC 14496-3:2019, subpart 12:** 12.2.1, 12.4.1, Table 12.11 and Figure 12.1 on the page images; the rest of its structure from an OCR index.
- **Not reachable from the study's environment:** web.archive.org, the EPO Register and Espacenet. The archived pages of the former mp3HD site were therefore not read.
- **Left unread on purpose:** a search lists a pull request of Librempeg, a fork of FFmpeg, about decoding mp3HD. It was not opened: the project does not read such source, and how its author came by the format is unknown. The search result itself showed a few claimed details; they are not repeated or used here.

## Confirmed by encodes

The lead allowed accepting the license for ordinary encodes on 2026-12-24. Three one-second encodes of the project's own signals with the tools 1.5.0 (`tests/fixtures/mpeg-audio/mp3hd`) showed:

- The tool's decoder returns the input bit for bit (the two files checked).
- The ID3v2.4 tag before the MP3 frames holds one frame `XHD3`, the last frame of the tag, followed by 3 bytes of padding.
- The frame's flags are 0x1000 (read only) without other frames and 0x2000 (discard when the file is altered) with a title and artist.
- The MP3 stream starts with a Xing header frame and carries an Original File Length block with a delay of 1,201 samples; with a title the tool also writes TENC and an ID3v1 tag.
- Nothing was probed beyond these ordinary encodes, and nothing inside the frame was looked at.

## Public sources

"hd3" is the working name in Thomson's patents. US 8,731,946 describes an hd3 file as an MP3 file plus data that restores its source bit by bit, for one or two channels, 32, 44.1 or 48 kHz and 16 bits, which are the limits the mp3HD tools' readme gives. That hd3 is mp3HD is an inference from this match and from the dates; no source found says it outright.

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

## The method, as the patents describe it

What US 8,731,946 says of the hd3 codec narrows the choice between the three designs. Bit-exact reconstruction needs state from three previously decoded MP3 frames because of "the mapping processing" of application EP 08102308.7. That application is the priority of US 8,620,671, which names the mapping from MP3's filter bank to an integer MDCT for lossless coding as a main use.

The decoder that follows from these patents (US 8,566,083 gives the order, US 9,093,065 and US 8,620,671 the parts):

1. Decode the MP3 frame's Huffman data and restore its frequency lines with a defined inverse quantizer. The MP3 synthesis filter bank is not run.
2. Map these lines to the domain of an MDCT over the whole band and round them. Each MP3 granule contributes to three MDCT frames.
3. Decode the residual from the lossless data with the entropy decoder and add it.
4. Run the inverse integer MDCT, which returns the original samples exactly.

**The MP3 decoder it needs:**

- In this design no MP3 decoder's PCM is used, so agreement with one decoder's output samples is not the question.
- Steps 1, 2 and 4 must give the same integers as the encoder's. US 9,093,065 says the decoder's inverse quantizer and its mapping with rounding are identical to the encoder's, and US 8,326,618 asks for a fixed-point implementation with bit-exact results on every platform. None of them publishes that arithmetic.
- One wrong rounding changes a residual's meaning, and the output is then no longer lossless. There is no "nearly right" for a decoder whose purpose is to be exact.

**Entropy coding:** not given for this design. The Golomb-Rice code belongs to the older one, and bit-plane coding appears only as an option in the third.

## The claim that mp3HD is MPEG-4 SLS

The claim is in [a blog post of 2009-03-25](https://daniel.haxx.se/blog/?p=635), without a source for it. In the Hydrogenaudio thread a user says the same of the principle, with MP3 as the core.

- **What supports it:** only the principle. US 9,093,065 calls its concept comparable to that of MPEG SLS, and both add a residual to a deterministic core spectrum before an inverse integer MDCT (ISO/IEC 14496-3:2019, 12.5.1 and Figure 12.1).
- **What contradicts it as a statement about the bit stream:**
  - The core layer of SLS is an MPEG-4 AAC or BSAC stream. The audio object types it supports are listed in 12.2.1, and MP3 is not among them.
  - Its integer MDCT frames have 1,024, 2,048 or 4,096 lines (Table 12.11; other values are reserved). The patents' MDCT has MP3's frame advance, 576 lines.
  - The same patent argues that plain subtraction, as in SLS, does not reduce the entropy enough for MP3's filter bank, and puts the mapping in its place. Subpart 12 has no such mapping.
  - SLS without a core (`aac_core_present` 0, 12.4.1) would not depend on the MP3 stream. Users report a lossless part that shrinks as the MP3 bitrate rises.
- **What stays open:** whether the residual is coded with SLS's bit-plane codes (BPGC, CBAC, LEMC) adapted to 576 lines. No source found says so or rules it out.
- **Conclusion:** 14496-3 cannot serve as the specification of a decoder. Encspect should not call the data SLS.

## The files: what was not done, and why

The plan of the study was to encode crafted signals with the evaluation tools 1.5.0 and to read the lossless data's structure from the results.

- **The clause:** the license's second prohibition is to "reverse assemble, reverse engineer, reverse compile or otherwise attempt to create a source code equivalent of the Software". The grant covers "non-commercial evaluation purposes" only, and the license ends by itself on any other use. The one exception it names is Art. 69e of the German Copyright Act.
- **Why the study stopped:** feeding an encoder chosen signals to find out an unpublished coding, with a decoder of one's own as the aim, may be read as reverse engineering the software even though no program is opened. This page does not decide that; it is the lead's question, if need be with legal advice.
- **The license prompt:** the tools do nothing until the user answers "Y" to accepting the license, which says it then counts as signed. The study did not answer it. Ordinary encoding for test files needs that answer too, so it comes before the fixtures of "named and sized".

**Not verified for these reasons:** every property of the lossless data. That the tool's round trip is bit-exact and that the frame is `XHD3` were confirmed by the encodes made later ([Confirmed by encodes](#confirmed-by-encodes)).

### Certain, likely and open

- **Certain, from the documents cited:** the method of each patent; what each leaves out; that SLS as standardized has no MP3 core.
- **Likely:** that mp3HD is the hd3 codec; that it uses the mapping to an integer MDCT; that the data is in an ID3v2 frame `XHD3` (the blog post names it, the press and the users only the tag).
- **Open:** the entropy code, all syntax, the arithmetic, stereo processing in the lossless layer, and whether the product departs from the patents.

## Patents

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
- **Fraunhofer's integer MDCT:** Google lists [US 7,873,227](https://patents.google.com/patent/US7873227B2/en) (term 2028-05-29) and [US 7,917,564](https://patents.google.com/patent/US7917564B2/en) (term 2028-08-04), both with international filings of 2004-09-28, as active. Their fee records and counterparts were not found on the parts of the pages read. Whether mp3HD's transform uses what they describe is unknown.
- **Not complete:** the search went by the known inventors and by citations. Other patents may exist.

## The options

| Option | Basis | Effort (estimate) | Assessment |
|---|---|---|---|
| Name and size | The ID3v2 specifications and the published frame ID | One small pull request, well under a day of agent work without the wait for CI and review | **Recommended for 0.6** |
| Show fields of the lossless data | None: the sources give names of fields, but no widths, order or signatures | – | Not possible without guessing |
| Decode, with the specification | A specification that covers syntax, codes, tables and arithmetic | Four to six pull requests: the syntax walk; the integer inverse quantizer and mapping; the integer MDCT with window switching; the entropy decoder; damage, trims and fixtures; coding graphs. Comparable to a lossless codec plus a fixed-point transform codec | Worth planning if a specification turns up |
| Decode from experiments | Inputs and outputs of the tools, if the license question is cleared | Cannot be bounded | Not recommended |

**The experiments a decoder without a specification would need**, listed for completeness and only after the license question is cleared:

- Silence, constants, single impulses at each position in a granule, sines at line centers and noise, in mono and in stereo with one silent or two equal channels, at several MP3 bitrates and with each window type, to separate headers, lengths and coded lines.
- The same signal at two bitrates, to see how the residual depends on the MP3 lines.
- Files changed one bit at a time, with the decoder's output as the answer.

**The risks:**

- **Exactness:** the mapping's tables and every rounding must be recovered exactly. The outputs show their effect only after the entropy code is solved, and then only mixed together.
- **Law:** the license clause above, and a patent listed as in force in the United States until 2030.
- **Value:** the format was given up around 2013, so few files exist. Their MP3 part plays and is analyzed already.

## What "named and sized" can report

**Reliable once a fixture confirms the frame ID:**

- **The name:** an ID3v2 frame with the ID `XHD3` in the tag before the MP3 stream is "mp3HD lossless data (not decoded)". The format stays MP3 and lossy, since that is what Encspect decodes.
- **Position and size:** the frame's offset and length from its ID3v2 header, its flags, and the tag's version. The readme says that version 1.5.0 of the encoder changed its default tag version to ID3v2.4, so both ways to write a frame's size can occur (plain in ID3v2.3, syncsafe in ID3v2.4), and the tag parser reads both.
- **Shares:** the lossless data as a share of the file, and its average bitrate over the duration of the MP3 stream, stated as computed from these two.
- **The audio it goes with:** the encoder's readme limits it to 32, 44.1 or 48 kHz, mono or stereo, which of MP3 means MPEG-1 Layer III. The first stream after the tag decides. Where it is Layer I or II, MPEG-2 or 2.5 (half-rate mp3PRO and MP3+V included, judged by the core's rate) or another format, a warning (`mp3hd.unexpected-stream`) says the data probably do not belong to this audio: "probably", since these are the tool's limits and no public source says what the format allows. MP3 Surround and full-rate MP3+V are warned about too, with the fact that no known encoder writes both (the lead, 2026-12-24: the mp3HD encoder takes mono or stereo WAV and has no surround or PlusV option, and the encoders of the other two write no lossless data). Both parts stay in the report, since each original decoder still reads its own.
- **The MP3 stream** as in any other file, with its own figures. File size divided by duration is not the MP3 bitrate here, and an overall bitrate should not suggest it.

**What the report must not claim:**

- **That the file is lossless or intact.** Whether the lossless data still belongs to the MP3 stream cannot be checked. The patents mention a CRC, but not over what or where.
- **Sample rate, channels or bit depth of the lossless audio.** The readme limits the encoder to 16 bits, mono or stereo, and 32, 44.1 or 48 kHz. That is a property of the tool, for the article, not a field of the file.
- **Measurements of the lossless audio.** Cutoff, levels and loudness are the MP3 stream's, and the report should say so where it names the extension.

**The encoder's delay:**

- The MP3 stream carries the encoder's delay and padding like any other, so its frames hold more samples than the original.
- US 8,428,941 describes a preferred form that puts the delay and the original length in the ancillary data of the first one or two MP3 frames and in the first lossless frame, and US 8,731,946 an ID section with the length. Neither gives a layout, so Encspect reports only what a Xing, Info, LAME or VBRI header or an iTunSMPB comment states, and otherwise the untrimmed count.
- How long the delay is was not measured.

**ID3v2's size limit:** the tag's size field has 28 bits, at most 268,435,455 bytes. One observation with mp3hdEncoder 1.5.0 (30 minutes of our own noise, 44.1 kHz stereo): the encoder ends the whole file, MP3 stream included, when the tag is full, with exit code 0 and no message; 1,713.8 s of 1,800 remain, the tag has 268,414,756 bytes, and Xing's frame count and the Original File Length block state the shortened length. Encspect does not read the lossless data, so it judges by the tag's size alone and says no more than "may". At 28 minutes (tag 263,131,067 bytes) the file is complete. So a tag with mp3HD data that ends less than 64 KiB below the limit is noted (`mp3hd.tag-size-limit`, info): the recording may be cut short. Not where an Original File Length block states a count that is no multiple of 1,152 samples, since the encoder cuts at whole frames, so that file is complete. A warning for a certain cut needs the lossless data's header and table.

**Damage:** a frame that runs past the tag or the file is a finding of the tag parser already. A file whose frame a tag editor removed is an ordinary MP3 file, and nothing is left to report.

**Fixtures:** short encodes of the project's own signals (stereo with constant and with variable bitrate, mono), with the tool's hash in the manifest, and hand-built tags for a truncated frame and for ID3v2.3 beside ID3v2.4. The lead decided on 2026-12-10 that encodes may be committed.

## What to try next

In this order.

1. **The license prompt:** done. Accepted for ordinary encodes on 2026-12-24.
2. **The archived pages** of the former site ([the format's page](https://web.archive.org/web/20130216021454/http://www.all4mp3.com/learn/mp3HD.php), [the tools' page](https://web.archive.org/web/20130322024023/http://www.all4mp3.com/tools/mp3HD-tools.php)): done. The lead looked at them on 2026-12-24 and found no documentation of the bit stream; they lead to a download form, which the archive cannot submit.
3. **Asking Fraunhofer IIS** for the specification, with the permission to implement a decoder from it. This remains.

If that brings no specification, decoding belongs under "Not planned" in the plan, with a public specification as the trigger that would bring it back.
