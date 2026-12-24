# Planned formats

The formats not read yet, in the order of the [plan's milestones](../plan.md#milestones). The planned work beside the formats follows under [Other work](#other-work). Each gets its own page when it is built, and each is its own pull request with fixtures, cross-checks and a review; a container's routes to these codecs follow as they did for the lossless formats.

The order follows two rules: formats whose audio the existing parsers and decoders already read come first, since they cost a container or a transport and no codec; among the rest, the better documented a format is, the sooner it comes, so the most exotic come last (the lead, 2026-11-17). Where a format has no reason of its own below, its place follows from these rules alone.

## In 0.2: header level only

- **TAK and OptimFROG:** what their headers reveal. OptimFROG and TAK are done ([optimfrog.md](optimfrog.md), [tak.md](tak.md)).
- **Encoder settings:** where a header stores them (OptimFROG's mode and speedup, TAK's preset), they are read and named, once a verifiable source and files the encoders write confirm the fields.
- **OptimFROG DualStream:** an `.ofs` is named "OptimFROG" with a claim that it is the lossy part of a DualStream (low confidence from the data blocks' reserved bytes, medium when the file name ends in `.ofs`), and a correction file opened alone "OptimFROG correction data"; the pair is checked with WavPack's, as built in 0.4 ([tak-optimfrog-headers.md](../design/tak-optimfrog-headers.md#optimfrog-dualstream)).
- **Why no deeper in 0.2:** both are poorly documented. TAK got a decoder in 0.4 through a clean-room description of FFmpeg's decoder ([tak.md](tak.md)); OptimFROG has no open source for its coding, so no decoder is planned ([plan](../plan.md#not-planned)).

## In 0.6

### mp3HD

- **What:** Fraunhofer's lossless extension of MP3: an ordinary MP3 stream plus a lossless residual in its ID3v2 tag.
- **Status:** named and sized ([ID3v2](../tags/id3.md#mp3hd), [mpeg-audio.md](mpeg-audio.md#not-yet-covered)); decoding waits for a specification ([mp3hd.md](../design/mp3hd.md#what-to-try-next)).
- **Scope:** naming the extension and the residual's size and position; no decoding of the residual.
- **Fixtures:** encodes of the project's own signals with Fraunhofer's mp3HD tools 1.5.0 (Linux), in `tests/fixtures/mpeg-audio/mp3hd`, and hand-built tags.

### MP3+V (PlusV)

- **Design:** [mp3v.md](../design/mp3v.md), with the bit stream, the detection, the parser, the decoder and the decisions.
- **What:** VLSI Solution's PlusV, from 2001: the upper half of the bandwidth coded parametrically (sines and noise per band, in fat and lean data blocks) and carried in the unused bytes between a Layer III frame's main data and the next frame's, as mp3PRO's data is. A field of the fat block selects blocks of 576 or 384 samples. Plain MP3 decoders play the core only.
- **Specification:** the PlusV Specification, revision 1.1 (2001-12-17), a public document of VLSI Solution (SHA-256 `0f4b2dfb…d875c`; mp3-tech.org's programmer documents have revision 1.0 of 2001-10-12, which lacks full-rate PlusV): the bit stream, the block playback, decoder compliance (upsampling, sine and noise generation, delay) and the embedding in MP3.
- **Scope:** a parser and a decoder of the high band, both in 0.6, as two pull requests. The parser is in progress ([what is read](mpeg-audio.md#mp3v-plusv)); the decoder follows.
- **Licenses:** the reference source (PlusV 1.10) is GPL and is not read. Chapter 10 of the specification (revision 1.1) asks, among other terms, for a patent license, free for GPL software (other software needs a separate one), a credit text in the program's help or documentation and a report of the software product to VLSI Solution. The patent license covers Finnish patent application FI-2001 1924 (filed 2001-10-02); a Finnish patent lasts at most 20 years from filing, so rights from it ended by October 2021 at the latest ([what was checked](../design/mp3v.md#patents)).
- **Fixtures:** the PlusV 1.10 command-line encoder for Windows (Rarewares), run under Wine as a black box.
- **Detection:** the bytes sit where the MPEG audio parser looks for mp3PRO's data, so its fixtures also check that a PlusV stream is not named mp3PRO, nor its bytes reported as junk.

## After 0.6: more formats

Later milestones, in this order.

### 1. CAF

- **What:** Apple's Core Audio Format, the container of ALAC, AAC and PCM on Apple systems (`.caf`).
- **Specification:** Apple's public Core Audio Format specification.
- **Scope:** its chunks, the packet table, and routes to the codec parsers that exist.
- **Why first:** Apple's specification is public, and the committed ALAC fixtures from Apple's encoders include CAF files that wait for a CAF parser.

### 2. MPEG transport and program streams

- **What:** `.ts`, `.m2ts`, `.mpg` and `.vob` as audio containers.
- **Specification:** ITU-T H.222.0 (free): the packets and PES headers.
- **Scope:** their audio streams (MPEG audio, AAC, AC-3, E-AC-3, DTS, TrueHD, LPCM) handed to the codec parsers; video streams are named, not read.
- **DVD-Audio LPCM:** FFmpeg 9.1 demuxes it from program streams and decodes it (`pcm_dvda`), so it is the black-box cross-check of that LPCM form (the lead, 2026-12-10).

### 3. AAC in LATM and LOAS

- **What:** the transport of broadcast AAC.
- **Specification:** ISO/IEC 14496-3, 1.7.
- **Scope:** the transport, handed to the AAC codec parser.

### 4. XMA, XMA2 and xWMA

- **What:** XMA and XMA2, the Xbox 360's variant of WMA Professional (WAV format tags 0x0165 and 0x0166, the XMA2 header and seek table, packets that frames span, several streams interleaved), and xWMA, WMA in XAudio2's RIFF `XWMA` files.
- **Sources:** the coding is WMA Professional's, which the decoder already reads; for XMA's packets and interleaving FFmpeg's LGPL decoder is the only detailed source, so the clean-room split of item 14 applies. Structure layouts may be taken as facts from Microsoft's public SDK headers (`xma2defs.h`); nothing comes from the Xbox development kit, which is under a confidentiality agreement.
- **Fixtures:** no free encoder writes XMA, and game audio is not ours to commit, so the fixtures are hand-built by a writer of our own, and FFmpeg's decoder is a black-box cross-check on files that are not committed.
- **Why here:** the decoder of its audio exists, so it comes before the formats that need a new one (the lead, 2026-12-05).

### 5. Sun AU, VOC, IRCAM and NIST SPHERE

- **What:** `.au` and `.snd`, Creative's `.voc`, IRCAM's `.sf`, NIST's `.sph`.
- **Scope:** small headers of their own and the encodings they name.

### 6. DSF and DSDIFF

- **What:** the DSD files of SACD rips and downloads (`.dsf`, `.dff`).
- **Specifications:** Sony's DSF specification and Philips' DSDIFF specification.
- **Scope:** headers and chunks; the DST-compressed form of DSDIFF named and measured.
- **Fixtures:** DSD made from the project's own signals by FFmpeg 9.1's `dsd_msbf` encoder (the lead, 2026-12-10), so the files are of known origin; the same signals give WavPack further DSD inputs.
- **Cross-check:** Hydrogenaudio's DSD decoder test pack (src.hydrogenaudio.org/testsamples/dsd_test_files.zip, SHA-256 efe3a70f1a2127ff3f9266144d3628506976bb9f1ee893f706d9d09a83ce0d85, 34 files of DSD64 to DSD512, 30 of them in the 44.1 kHz family; the pack states no license, so its files are not committed): their conversion to PCM is compared with sox's and FFmpeg's at the conversion's own rate, 176.4 or 192 kHz (the lead, 2026-12-15). Hydrogenaudio's own comparison asks for 96 kHz WAVs, which needs a converter from the 44.1 kHz family that the analyzer does not have and does not need, so Encspect does not take part in it.

### 7. AMR and AMR-WB

- **What:** the `.amr` storage format, and 3GP's `samr` and `sawb` entries in the MP4 routes.
- **Specifications:** RFC 4867 for the storage format; 3GPP TS 26.101 and 26.201 (free) for the frames.
- **Reference code** (the lead, 2026-11-23): opencore-amr (sourceforge.net/projects/opencore-amr), the AMR codecs extracted from the Android Open Source Project under the Apache License 2.0: OpenCORE's AMR-NB decoder and encoder and AMR-WB decoder, and VisualOn's AMR-WB encoder (vo-amrwbenc, whose license is read when the item starts). The decoders follow it with its notice; its encoders write fixtures.

### 8. MPEG-4 ALS

- **What:** the ALS configuration and frames.
- **Specification:** ISO/IEC 14496-3 subpart 11, and the reference software where its license allows (decision 10 in [decoders.md](../design/decoders.md)).

### 9. AC-4

- **What:** raw AC-4, and MP4's `ac-4` sample entry with `dac4` in the MP4 routes.
- **Specification:** ETSI TS 103 190-1 and -2, which are free.
- **Scope:** the TOC, presentations and substreams.
- **Decoder:** a follow-up after the parser, with a design of its own (the lead, 2026-11-16).

### 10. Dolby TrueHD as IEC 61937 MAT bursts in WAV

- **What:** the TrueHD stream that HDMI captures and FFmpeg's spdif muxer write as MAT bursts (data type 22): the MAT frames are unpacked and their access units handed to the TrueHD parser as file ranges, the pieces a MAT code cuts joined again.
- **Needs:** the walk of the multichannel high-bit-rate carriers that hold MAT bursts; the burst walker reads 16-bit stereo carriers only ([wav.md](wav.md)).
- **Sources:** no public description of the MAT frame is known; FFmpeg's spdif muxer (LGPL) is the only detailed source, so the clean-room split of item 14 applies. Fixtures come from FFmpeg's spdif muxer, run as a program.
- **Moved here** from "not planned" by the lead on 2026-11-17: the TrueHD parser and decoder now exist, and the packet routes read payloads as file ranges with their byte pairs swapped back.

### 11. MPEG-H 3D Audio

- **What:** MHAS packets and the configuration, and MP4's `mha1` and `mhm1` entries.
- **Specification:** ISO/IEC 23008-3.
- **Decoder:** a follow-up after the parser, with a design of its own (the lead, 2026-11-16); the specification is not free.
- **Conformance:** ISO/IEC 23008-9:2023's bitstreams are free on ISO's maintenance portal (`MPEG-H_3D_audio_conformanceData.zip`, 1.7 GB: 161 MHAS streams, 113 MB, each with its reference output as WAV, and `ConformanceTables.xlsx`), for the parser's tests and the decoder's PCM check.
- **Fraunhofer's decoder:** `mpeghdec` (github.com/Fraunhofer-IIS/mpeghdec) is under the Software License for The Fraunhofer FDK MPEG-H Software, which grants no patent license and allows use only for purposes that patent licenses authorize (checked 2026-12-07). As with FDK AAC, its code is not read or followed; built from source, it can serve as a black-box reference decoder for the PCM check, next to the conformance references.

### 12. Shorten

- **What:** `.shn`.
- **Specification:** Tony Robinson's technical report (CUED/F-INFENG/TR.156).
- **Why late:** its reference code is not freely licensed, so it is not followed.
- **Fixtures:** Shorten 3.6.1 from Rarewares, whose license forbids commercial use; whether its output may be committed is checked when the item starts.

### 13. Formats whose only detailed public source is FFmpeg

- **What,** in this order:
  - OSQ, WaveLab's lossless format;
  - ATRAC, ATRAC3 and ATRAC3plus (`.oma`/`.aa3`, `.at3`, and ATRAC in WAV), with fixtures from Sony's command-line at3tool (the PSP and PS3 builds Rarewares keeps);
  - RealAudio: the RealMedia container with Cook, RealAudio 14.4 and 28.8, and RealAudio Lossless;
  - ACELP.net, Sipro Lab Telecom's speech codec (format tag 0x0130; RealAudio's `sipr`, which FFmpeg 6.1.1 names "RealAudio SIPR / ACELP.NET" and decodes from Windows Media Encoder's files), as one codec parser for ASF, WAV and RealMedia (the lead, 2026-11-27): today only its header is shown (`asf.codec-not-analyzed`); the private sample kit holds Windows Media Encoder 9's four modes (5, 6.5, 8.5 and 16 kbit/s) and Windows Media Encoder 7.1's 6.5 kbit/s profile;
  - TwinVQ (`.vqf`), with fixtures from NTT's encoder and, as a second encoder, Yamaha's SoundVQ 2.60b9 (Rarewares), whose terms are not stated, so it is run by hand and its output is not committed unless they allow it;
  - QDesign Music, in QuickTime;
  - Nellymoser, in FLV.
- **Scope:** header and frame level.
- **How:** each is built clean-room, as TrueHD was: a format description written from FFmpeg first, then an implementation by an agent that has not read FFmpeg's code.
- **Why this late:** FFmpeg's LGPL code is the only detailed source, so each needs the clean-room split.

### 14. Game and console middleware

- **What:** ADX and HCA (CRI), BRSTM (Nintendo), VAG (Sony), FSB (FMOD) and Bink Audio.
- **Sources:** none of them has a public specification; each is reverse-engineered. A reference whose license allows it is followed with its notice, after its license is read; where FFmpeg's LGPL code is the only detailed source, the clean-room split of item 14 applies.
- **Moved here** from "not planned" by the lead on 2026-11-16: they are coded audio, so they fit the project's domain, and the plan already takes formats whose only source is reverse-engineered.

### 15. Older lossless compressors and speech codecs

- **What:** the lossless compressors and speech codecs (vocoders) no item above names. Each is named, with its sources and fixtures, when its turn comes.
- **Moved here** from "not planned" by the lead on 2026-11-16: Shorten (item 12), AMR (item 7) and WMA Voice are already planned, so the blanket exclusion no longer held.

### 16. HALAC

- **What:** `.halac`, a lossless codec (a lossy mode since 1.6.1) by Hakan Abbas, under the MIT license (github.com/Hakan-Abbas/HALAC-High-Availability-Lossless-Audio-Compression).
- **Specification:** none; the repository holds the source of 0.1.9, while the releases are at 1.6.1 (Windows x64 binaries).
- **Why late:** no stated file signature and no statement that the format is stable (the levels were renumbered in 0.5.7); it starts once the source of the current format is published or the format is stated stable.
- **Fixtures:** the release's own encoder, whose MIT license allows committing its output.

### 17. LC3 and LC3plus

- **What:** the Low Complexity Communication Codec of Bluetooth LE Audio, and LC3plus.
- **Specifications:** the Bluetooth SIG's LC3 specification and ETSI TS 103 634 (LC3plus), both free.
- **Reference code:** Google's liblc3 (github.com/google/liblc3, Apache 2.0), which implements both; the decoder follows it with its notice.
- **Fixtures:** liblc3's tools `elc3` and `dlc3`. Their files use the non-standard format of the reference encoder and decoder tools, as liblc3's README says, so the format they write is the one read first, and any other container (such as LC3 in MP4 or Matroska) when one is found.

### 18. HXLC

- **What:** `.hxlc`, a lossless codec by GladosAudio, announced on Hydrogenaudio on 2026-11-04: integer PCM up to 32 channels, a layered mode that stores hi-res audio as a 44.1 or 48 kHz base layer plus lossless upper bands, and DSD from DSF and DSDIFF.
- **Specification:** the author's bitstream description, `FORMAT.md`, shipped with each release.
- **Why late:** the format changed from version 1 to version 6 within four weeks (releases 1.0 to 1.4.0), and the author has not yet stated it frozen; it starts once the author does.
- **Licenses:** releases 1.0 to 1.3.1 came with MIT source; from 1.4.0 the decoder library is LGPL v3 and the encoder and programs are GPL v3; the 1.4.0 source is not read. Format versions 1 to 5 may follow the MIT source of 1.3.1, with its notice; version 6, which 1.4.0 writes for almost every PCM file, is written from `FORMAT.md`, or through a clean-room split where that is not enough, by someone who has not read the 1.4.0 source.
- **Reuse:** its DSD part uses the DSD-to-PCM conversion that DSF and DSDIFF need.
- **Fixtures:** files written by the release's own encoder from Encspect's signals.

## Other work

The details of the plan's items that are not formats and have no design of their own yet.

### Stated gain and loudness

- **What:** what a file states about its gain or loudness, under one name and unit for every format, next to the measured loudness (with 0.6). The design is [stated-gain.md](../design/stated-gain.md).
- **Today:** each format shows its own fields in its own tree and nothing applies them, apart from Opus's output gain, which RFC 7845 requires the decoder to apply. Covered:
  - AC-3 and E-AC-3: dialogue normalization, compression gain, dynamic range gain;
  - DTS: dialogue normalization, the dynamic range coefficient;
  - AAC: dynamic range control, the program reference level, the loudness info extension;
  - WMA Professional: the dynamic range gain;
  - the LAME tag's ReplayGain and peak, Musepack's ReplayGain and Max Level, WAV's `bext` loudness values, MP4's iTunNORM as text;
  - tags: the ReplayGain items of APEv2, Vorbis comments and ID3v2 TXXX, the R128 comments of Opus, and ID3v2's RVA2 (RVAD states no unit).
- **The figure:** one entry per stated value on the stream: the value with its unit and the reference level its specification gives, track or album where the field says so, and the field it came from. It is the file's claim, shown as such; the measured integrated loudness stands beside it as a second figure, with no difference or verdict drawn from the two.
- **Built:** the record, the writers, the GUI, and the values of the fields the format parsers read: the LAME tag, Musepack, WAV's `bext`, AC-3 and E-AC-3, DTS, AAC, Opus, TrueHD's dialogue normalization and the tags. MP4, Sound Check, E-AC-3's EMDF payloads, Matroska and ASF are not yet.
- **DTS extension substream:** built: its dynamic range codes are in the "DRC Gain" series beside the core's RANGE, so a stream without a core has one ([dts.md](dts.md)).
- **Read in the same change:** Opus's and Vorbis comments' `R128_TRACK_GAIN` and `R128_ALBUM_GAIN` (RFC 7845 section 5.2.1), the iTunNORM values, and MP4's `udta/ludt` loudness box (`tlou`), shown as an unread box today.
- **Matroska and ASF** (the lead, 2026-12-23): Matroska's ReplayGain and EBU R 128 SimpleTags and ASF's `replaygain_*` attributes, which the tree shows as plain text or bytes today, are entries too.
- **Not in it:** applying any of these values when decoding; the decoders keep the coded samples, as the AC-3 design decided (decision 9 of [lossy-decoders.md](../design/lossy-decoders.md#decisions)).

### One page of the reference tools' differences

- **What:** the cross-check scripts keep, per tool and version, the files where a reference tool reads or decodes differently from the analyzer, each with its evidence and failing once the tool agrees; the entries are spread over a dozen scripts. One generated page gathers them for other tools' maintainers.
- **Generated:** `docs/reference-tool-differences.md`, written by a script from those entries and checked in CI to match them, grouped by tool and version.
- **A kind per entry:** the tool breaks a specification (FFmpeg 6.1.1 applying a Matroska block's DiscardPadding to every laced frame, RFC 9559), the tool reads otherwise within what the specification allows (MediaInfo taking the LAME tag's ABR target as the bitrate), or open (the cause not established).
- **A case for it:** FFmpeg 9.1 and mpg123 1.33.7 decode the largest MPEG-2 Layer III intensity position, which ISO/IEC 13818-3 2.4.3.2 makes illegal and decodes with the mid/side equations, as an ordinary position; the crafted fixture `layer3/intensity-mpeg2-largest-position.mp3` shows it, and Fastencc 1.02 writes such positions ([mpeg-audio.md](mpeg-audio.md#fastencc-102)).
- **What it is for:** the starting point for reporting the violations upstream, which stays the lead's decision per report.

### Columns the user chooses

- **What:** which columns the GUI's file list shows, with a set per format and the fields the formats share (after 0.6, a design first).
- **Merged tag columns:** an "Artist" from ID3v1, ID3v2, APEv2, Vorbis comments or MP4 metadata, whichever the file holds, with a rule for tags that disagree.
- **The CSV export:** what it does with the chosen columns.

### The GUI closer to each desktop platform

- **Places** at the top of the directory tree on every platform: Desktop, Documents, Music, Downloads, the drives and mounted volumes, from each system's known-folder and volume APIs, with the system's icons.
- **Windows' own navigation tree:** the shell's `INameSpaceTreeControl` (This PC, Network, Libraries, OneDrive, the Recycle Bin), hosted in the left pane through Avalonia's `NativeControlHost`, with Encspect's own tree on the other platforms. An item without a file system path is browsed, not analyzed; the control's theme follows the system's.
- **File-type icons in the file list,** from the system: the Windows shell's, macOS's workspace icons and the freedesktop icon theme on Linux.
- **The Windows 11 look:** the Mica or acrylic window backdrop (Avalonia's transparency levels) and controls styled like WinUI's, and macOS's vibrancy where the platform offers it. Whether a managed theme library may be used for the controls is the lead's decision when the item starts.

### Open-source MPEG encoders, among them the first that write mixed blocks

- **What:** encodes from open-source MPEG audio encoders, among them the first that write Layer III mixed blocks (ISO/IEC 11172-3 2.4.2.7, `mixed_block_flag`). Uzura3 0.4b and OxideAV's MP3 encoder came as fixtures with #457 ([mpeg-audio.md](mpeg-audio.md#decoding)); Uzura1 and mp2enc remain (0.6).
- **Encoders:**
  - Uzura3 (2002, Rarewares), an open-source Fortran MP3 encoder: done (#457), version 0.4b run under Wine; it writes mixed blocks.
  - Uzura1 (2002, Rarewares), an open-source Fortran Layer I encoder: a further encoder, not for mixed blocks.
  - OxideAV's MP3 encoder (github.com/OxideAV/oxideav-mp3, Rust, MIT): its README says the start and stop granules around short blocks carry the mixed-block flag and that a forced-mixed mode exists at every rate, and that decoders differ on mixed blocks at the MPEG-2 and 2.5 rates. It has encoder examples, no command-line tool. Done (#457), version 0.1.4: it writes mixed blocks only through its testing switch.
  - mp2enc 0.10 (Rarewares), an open-source Layer II encoder: a further encoder, not for mixed blocks.
- **Checks:** the encodes cross-checked against FFmpeg, mpg123, libmad and minimp3 as the other encoders' are, with the differences explained; the encoders named where their traits allow it.
- **Fixtures:** their licenses and whether their output may be committed are checked when the item starts.

### TAK 1.0 and 1.1.1 fixtures and the codec 0 decoder

- **What:** files written by Takc 1.0 (2007-01-23), the first TAK release, from Encspect's own signals at its presets Turbo to Extra (`-p0` to `-p4`). They are codec 0 ("Integer 24 bit (TAK 1.0)"), which Encspect reads to the header and names "TAK 1.0" with medium confidence when no encoder info object is present; today one real file backs that ([tak.md](tak.md)).
- **And 1.1.1:** TAK 1.1.1 Beta 1 (2009-02-14), the one other old release the lead found, whose encodes test that the last frame info object came with 1.1.1 ([tak.md](tak.md)), and whose decoder library is a second black-box reader of the files.
- **Source:** the two old TAK archives the lead found (1.0 is the only one still attached on Hydrogenaudio), kept in the private repository next to TAK 2.3.3 and pinned by SHA-256; the TAK workflow reaches it with the private repository's read-only token.
- **Terms:** freeware for private, non-commercial, educational and scientific use, as TAK 2.3.3: the files Takc writes are committed, the archive is not.
- **Checks:** the header fields, the seek table and the last frame without the last frame info object (that came with 1.1.1), Takc 1.0's own test decode (`-t`), and FFmpeg's reading of the files.
- **Then the codec 0 decoder** (the lead, 2026-12-01): the clean-room description of TAK's coded samples ([tak-format.md](../design/tak-format.md)) extended to codec 0 by an agent who reads FFmpeg's decoder (first finding out how far it decodes TAK 1.0 files), implemented by another who has not; cross-checked against TAK 2.3.3's decoder library and the 1.1.1 library as black boxes, and FFmpeg where it decodes the files. Codecs 1 and 3 stay not planned until files exist ([plan.md](../plan.md#not-planned)).

### A shorter development page

- **What:** [development.md](../development.md), about 2,100 lines today, trimmed to what a reader outside the repository needs: what Encspect can and cannot do, and briefly why.
- **What moves:** internal decisions and build history go to the private repository.
- **When:** as Encspect approaches its final version.

## Not planned

- **Sequenced formats** (MIDI, tracker modules and chiptunes): dropped by the project lead on 2026-11-08, as a different domain from bitstream and encoder analysis. The scope they had is recorded in [history.md](../history.md#dropped-plans).
- The other formats that are not planned are listed in the [plan](../plan.md#not-planned).
