# AIFF

AIFF and AIFF-C files (`.aif`, `.aiff`, `.aifc`): an IFF `FORM` chunk of the form type `AIFF` or `AIFC`, with big-endian integers. The `pcm` decoder (in the WAV project) reads the samples of the uncompressed and the A-law and mu-law types (see [Decoding](#decoding)); it is used for measurements only, since AIFF stores no checksum.

Sources:

- Apple's "Audio Interchange File Format: AIFF, version 1.3" (1989) and the "Audio Interchange File Format AIFF-C" draft of 8/26/91 (`FVER`, the compression types of section 4.0 and the sample frames of the compressed codings in its appendix C).
- For the `CHAN` chunk: Apple's Core Audio Format Specification, "Channel Layout Chunk", "Channel Layout Tags", "Channel Bitmaps", "Channel Description" and "Label Codes for Channel Layouts" (<https://developer.apple.com/library/archive/documentation/MusicAudio/Reference/CAFSpec/CAF_spec/CAF_spec.html>), which gives the structure for CAF files. No Apple document read says that an AIFF file holds the same structure in a `CHAN` chunk; the analyzer reads it so because FFmpeg 6.1.1's muxer writes it (12 bytes: tag, bitmap, a count of 0 descriptions) and QuickTime's `chan` atom holds the same structure. Files written by Apple's own tools were not available, so their `CHAN` chunks (with descriptions, say) are not checked against a real file.
- For the compression types the drafts do not list (`sowt`, `in24`, `in32`, `raw `, `fl32`, `fl64`, `alaw`, `ulaw`, `ima4`): Apple's QuickTime File Format Specification (2001-03-01), "Sound Codec Formats Supported" (Table 3-3), whose sound sample description codes AIFF-C files use, and for the packet of `ima4` (64 samples in 34 bytes for each channel) Apple's Core Audio Format Specification, "Audio Description Chunk".
- For `23ni`, `42n1` and `42ni`: the names libsndfile's AIFF reader and writer use (libsndfile issue #1078 names `23ni` for little-endian 32-bit integers and `42n1` for little-endian 24-bit integers, and a later comment calls `42n1` a typo for `42ni`; the pull request #1113 that would rename it was closed unmerged, so libsndfile still writes `42n1`); libsndfile is a source of facts only, no code is read or copied, and `sndfile-convert` 1.2.2 wrote the fixtures as a black box.
- For the `wave` chunk: Apple's QuickTime File Format Specification (2001-03-01), the sound description extensions (the `wave` atom with its `frma`, `enda` and terminator atoms), which QuickTime writes into AIFF-C files as a chunk. Apple's own decoder was not run; no file QuickTime wrote was available, so the fixtures are crafted by the project's generator.
- `GSM `: no Apple document read lists it; the analyzer names it GSM 6.10 as its own choice, with a built fixture only, no file of an encoder. FFmpeg 6.1.1 wrote `sowt`, `raw `, `fl32`, `fl64`, `alaw`, `ulaw` and `ima4` into the fixtures; FFmpeg and MediaInfo are cross-checks, not sources of the format.

## What is read

- The FORM header: the chunk ID, the size and the form type.
- Every chunk is a node: a 4-character ID, a 32-bit size, the data and, for an odd size, a pad byte. A chunk the parser does not know is named by its ID and size.
- `COMM` (Common Chunk): channels, sample frames, sample size, the sample rate as an 80-bit extended number and, in AIFF-C, the compression type and its name.
- `SSND` (Sound Data Chunk): the offset and block size; the samples are read only to be decoded for measurements.
- `FVER` (AIFF-C format version): the timestamp, which must be 2726318400 (23 May 1990), the version of the draft.
- `MARK` (markers), `INST` (instrument: base note, detune, gains, sustain and release loops), `COMT` (comments with a time stamp, a marker ID and text), `AESD` (audio recording), `MIDI` and `APPL` (application specific, with the signature).
- `NAME`, `AUTH`, `(c) ` and `ANNO`: text chunks.
- `wave` (QuickTime's sound description extensions): a list of atoms, each with a size, a type and data, ended by a terminator atom of eight zero bytes. The format atom `frma` (the code of the coding before it was wrapped) and the endian atom `enda` (a 16-bit field, 1 for little-endian samples) are read, other atoms are named by their type and sized, and `aiff.wave-atom-invalid` (warning) is an atom that does not fit the chunk or an `enda` whose data is not 2 bytes (the atoms after a misfit are not read; an `enda` of the wrong size is not applied). The first valid `enda` counts, and applies to `in24` and `in32` only (see [Decoding](#decoding)).
- `CHAN` (Channel Layout Chunk): Core Audio's layout tag, channel bitmap and channel descriptions (label, flags, coordinates); see Channel layout below.
- `ID3 ` and `id3 `: the chunk's data is handed to the ID3v2 parser through `ParseTag`.
- Limits, so that a small file cannot ask for a large report:
  - at most 2,048 chunks are listed (`aiff.chunk-limit`, info); the walk goes on past them, only for the chunks the stream depends on, the Common Chunk, the Sound Data Chunk, the Format Version Chunk and the Channel Layout Chunk, which are listed under the "Further Chunks" node, so a file with thousands of chunks before its Common Chunk is still decoded; tables inside chunks (markers, comments, channel descriptions) list at most 1,024 entries;
  - the tree holds at most 250,000 nodes in all, as MP4's and Matroska's do: past that the rest of the FORM is one "Chunks Not Shown" node and is not read (`aiff.node-limit`, warning);
  - the references of loops and comments to markers, kept to find one the Marker Chunk does not hold, are limited to 65,536.
- A chunk ID is four printable characters from the space to the tilde, with no space before a printing character and none as its first character (a blank run is padding).
- A Pascal-style string (the compression name, the application name of `pdos` and `stoc`) is followed by its pad byte when its count is even, shown as the file has it.

## Sizes and damage

- A FORM size of 0 or `0xFFFFFFFF` is the placeholder of a writer that could not seek back (`aiff.form-size-placeholder`); a `SSND` size of `0xFFFFFFFF` is the same for the sound data (`aiff.sound-size-placeholder`). The chunk then runs to the end of the file.
- `DeclaredEnd` is the FORM chunk's own end. A tag after it is the host's; the `ID3 ` chunk that taggers write last lies inside it.
- Bytes inside the FORM chunk after its last chunk, too few for another, are `aiff.trailing-bytes`; any bytes after the end the FORM chunk states are `aiff.data-after-form` (whether they look like a chunk is not checked). A cut file is `aiff.truncated`; a chunk that runs past the end `aiff.chunk-past-end`.
- Pad bytes: `aiff.pad-byte-missing` and `aiff.pad-byte-not-zero`.
- A chunk ID outside printable ASCII is `aiff.chunk-id-invalid`; a chunk that has to be shorter than its fixed fields is `aiff.chunk-too-short`; a chunk of a kind the specification allows once, repeated, is `aiff.chunk-repeated`.

## Reported

The Common Chunk's numSampleFrames is also reported as **Container Samples** (times the samples of a packet for ima4, ACE and MACE; none for other packed codings), with **Container Duration** at the sample rate it states, beside the frames the sound data holds.

A file with a Common Chunk reports a stream: codec, sample rate, channels, layout, bits per sample, sample frames, duration and average bitrate. The statistics node adds the compression type, the sample format and the byte order for the linear codings.

- **Samples:** whole sample frames of the bytes the sound data holds in the file (a Common Chunk count the data cannot hold is clipped to it); a partial sample frame counts nothing and no sample is lost, so Lost Samples never appears.

- The sample rate is read from the 80-bit number; infinity, not a number, zero, negative values and values under 1 are `aiff.sample-rate-invalid`, and the stream then has no duration.
- **Compression types.** `NONE` and `twos` (signed big-endian PCM), `sowt` (little-endian PCM), `in24` and `in32` (24 and 32 bits), `raw ` (unsigned 8 bits), `fl32` and `fl64` (floating point), `alaw` and `ulaw`, `ima4`, `GSM `, `ACE2`, `ACE8`, `MAC3` and `MAC6`. The types `FL32`, `ALAW` and `ULAW` (upper case) and `none` (lower case), which some writers use, are read as `fl32`, `alaw`, `ulaw` and `NONE` with `aiff.compression-type-variant` (info) that names both spellings; the names come from the SGI Audio File Library's AIFF-C extension and libsndfile's reader (both LGPL, read for the facts only), and from the decode of crafted files by FFmpeg 8 and sox, which read them so. An unlisted type is `Other` with `aiff.compression-unknown`.
- **libsndfile's little-endian types.** `23ni` (signed 32-bit integers) and `42n1` (signed 24-bit integers, the digit one) are the types libsndfile writes for little-endian integers; they are read as `in32` and `in24` with their bytes in little-endian order, and `sowt`'s rule for the width applies (the type fixes it). `42ni` is read as `42n1`, with `aiff.compression-type-variant` that names the spelling and libsndfile issue #1078; it leaves `aiff.compression-unknown`. No finding is raised for `23ni` and `42n1` themselves. A FORM of type `AIFF` has no compression type (its samples are `NONE`); an `AIFC` Common Chunk that ends with the sample rate is `aiff.compression-type-missing`; one that ends after the type, without the name's count byte, is `aiff.chunk-too-short` and keeps its stream (the name is taken to be empty), and a name of even length with no pad byte after it is `aiff.compression-name-pad-missing` (info).
- **Length.** For the codings that store samples one after another, the Common Chunk's sample frames are checked against the sound data: a count that the data cannot hold is clipped to what it holds (`aiff.sound-data-short`; the exception is a contradiction, below), a count of 0 with data is counted from the data (`aiff.sample-frames-zero`), and bytes beyond the stated frames with no block size to explain them are `aiff.sound-data-extra`.
- **Packed codings.** The Common Chunk counts "the number of sample frames in the Sound Data Chunk" (AIFF-C, section 4.0), and for a compressed coding a sample frame is the unit of appendix C, for each channel:

  | Type | Bytes of a sample frame | Samples it holds |
  |---|---|---|
  | `MAC3` (MACE 3:1) | 2 | 6 |
  | `MAC6` (MACE 6:1) | 1 | 6 |
  | `ACE2` (ACE 2:1) | 1 | 2 |
  | `ACE8` (ACE 8:3) | 3 | 8 |
  | `ima4` | 34 | 64 |

  The length is the frames (the Common Chunk's count, cut to the frames the sound data holds) times the samples one holds, and the bitrate follows from the bytes of the sound data. The table of markers in appendix C maps the same ratios. MediaInfo 26.01 reads the count as sample frames and reports a duration that many times too short; FFmpeg 6.1.1 and 8.0.1 read MACE and `ima4` as the table says and have no ACE types. For `GSM ` and unlisted types no source read says what the count counts (QuickTime's specification gives a GSM block only as "typically 160 samples packed into 33 bytes"; FFmpeg takes the count for blocks), so the stream has no length (`aiff.length-unknown`, info) and no bitrate; `GSM ` of one channel is the exception, whose length is the samples of the whole frames the sound data holds (below).
- `aiff.sample-size-invalid` and `aiff.sample-size-mismatch` (a sample size that disagrees with the width the type fixes, such as 16 bits for `fl32`); the stream is reported with the figures the file states. No samples are output where the type is a float type (`fl32` with 16 bits), since float against integer leaves the bytes without a reading and nothing says which the writer meant; an integer type fixes the bytes of a sample, so `in24`, `in32` and `raw ` with another size are read at the type's width, with the finding.
- `aiff.channels-negative`: the channel count is a signed 16-bit field in the specification, so 0x8000 to 0xFFFF are negative and give no stream.
- The atoms of a wave chunk are listed up to 1,024; the rest of the chunk is shown as Extra Data without a finding.
- `aiff.no-common-chunk` (no stream), `aiff.no-sound-data`, `aiff.sound-offset-past-end`, `aiff.channels-zero`. Findings about what a file holds are warnings, as in the other format parsers; an error is the analysis failing, the host's `parse.*`.
- `aiff.no-format-version` (AIFF-C without `FVER`) and `aiff.format-version-unknown`.
- Markers: `aiff.marker-count-mismatch`, `aiff.marker-id-repeated`, `aiff.marker-id-not-positive` and `aiff.marker-missing` (a loop or comment that refers to a marker ID the Marker Chunk does not hold). Comments: `aiff.comment-count-mismatch`.

## Channel layout

- A `CHAN` chunk states the layout. It has a layout tag, a bitmap and descriptions, and the tag says which gives the layout:
  - the tag `UseChannelDescriptions` (0): the channel descriptions, one for each channel, with a label such as Left or LFEScreen (the labels of the specification: 1 to 18 are the positions of the WAVE channel mask, 33 and 34 the rear surround pair; the specification says only that label 5, LeftSurround, is the WAVE back left, and the analyzer reads the surround pair of 5 and 6 as a side pair when 33 and 34 are there too, as it does for MP4's `chan` atom);
  - the tag `UseChannelBitmap` (0x10000): one channel for each bit of the bitmap, lowest first, in the order of the WAVE channel mask;
  - any other tag names an arrangement in its upper 16 bits and counts the channels in its lower 16: `MPEG_5_1_A` is front left, front right, front center, LFE, back left, back right. The tags 100 to 146 are those of the specification, and the later ones (147 and up) are those of `CoreAudioBaseTypes.h` that QuickTime files use; the table is the one MP4's `chan` atom uses (`CoreAudioLayouts`, shared by the two parsers).
  - `Ls` and `Rs` are the back pair, unless the layout also has `Rls` and `Rrs`, which makes them the side pair. Four tags are read differently: `Octagonal` (111) ends in the side pair, as the specification describes it ("side left, side right"; the 11.3 SDK header's comment says `Lw Rw` for those two, while this table has `Lsd Rsd`); `AAC_6_0` (141, `C L R Ls Rs Cs`) and `AAC_6_1` (142, `C L R Ls Rs Cs LFE`), the layouts of AAC's channel configuration 11, whose surround pair AAC names side left and side right as in configuration 12 (the lead, 2026-12-19); and `WAVE_6_1` (188, `L R C LFE Cs Ls Rs`), which keeps the order of the WAVE channel mask, whose pair after the back center is the side pair. The last rests on the tag's name and on a report of Apple's `afinfo` naming the tag 6.1 (FFmpeg ticket 10321); no file with the tag was available. Every other tag with a pair beside `Cs` (`Hexagonal`, which the specification describes as "rear left, rear right", `MPEG_6_1_A`, the E-AC-3 and DTS ones) keeps it at the back, as the DTS and E-AC-3 parsers name it, until the project names such a pair side everywhere. Channel descriptions and the bitmap read the pair as before (labels 5 and 6 are the side pair only where labels 33 and 34 are present; bit 4 of a bitmap is WAVE's back left). MP4's `chan` atom and ALAC's cookie read the tags the same way (`CoreAudioLayouts`).
  - The speakers are written out in the stream's layout, in the order of the channels in the file, which the tag may put the center first in (`MPEG_3_0_B` is center, front left, front right).
- The number of channels the chunk states is checked against the Common Chunk's: the descriptions' count, the set bits of the bitmap or the lower 16 bits of the tag. A chunk that disagrees is `aiff.channel-layout-differs` (the Common Chunk's count and the layout of its channel count stand); one whose descriptions do not fit is `aiff.chan-descriptions-exceed-chunk`; a tag that is none of the table's is `aiff.layout-tag-unknown` (info) and gives no layout. A second `CHAN` chunk is `aiff.chunk-repeated`; no document defines the chunk for AIFF files, so that only the first is used is the analyzer's choice.
- Without a `CHAN` chunk: one channel is front center, two are front left and front right and three are front left, front right and front center (specification, "Common Chunk").
- More channels without a `CHAN` chunk give no layout: the specification lists two conventions for four channels that disagree on what the channels are, and one for six that places a "surround" channel nowhere.

## Encoder and writer detection

None. AIFF has no field for the writer; the text chunks (`ANNO`, `AUTH`) are shown as the file states them and are not evidence. An ID3v2 tag in the `ID3 ` chunk is read by the tag parser as any other, and its claims are weighed there.

## Decoding

The AIFF parser starts a `pcm` session (the decoder is the one WAV uses, described in [wav.md](wav.md#decoding)) for the types that store samples one after another, and hands over the sound data from its offset in slices of whole sample frames.

- **Types decoded:** `NONE` and `twos` (big-endian signed integers of 1 to 32 bits, in the whole bytes that hold the sample size), `sowt` (little-endian), `in24` and `in32` (big-endian, or little-endian where a `wave` chunk's `enda` atom is 1; `enda` is not applied to other types), `23ni`, `42n1` and `42ni` (little-endian signed 32-bit and 24-bit integers), `raw ` (unsigned 8 bits), `fl32` and `fl64` (big-endian floats), and `alaw` and `ulaw` (8 bits, expanded to 16-bit integers).
- **Sample points are left-justified in their bytes with the rest zero** (AIFF 1.3, "Sample Points", read for this) and are output as stored, whatever the sample size says: a 12-bit file's samples are the 16-bit values stored, and its bit-depth usage shows the low bits that are never set (in `built-12-bit.aiff`, which pads at the low end: 4).
- **No session** for the packed codings ACE and MACE (`ima4` and `GSM ` have the decoders below), an unlisted type, a sample size of 0 for the types that follow it, or a file with no Sound Data Chunk. A sample size over 32 bits starts a session the decoder refuses (`decode.not-possible`), since AIFF 1.3, "Common Chunk", limits `sampleSize` to 1 to 32 and `aiff.sample-size-invalid` names that limit (WAV decodes 64-bit integers, which its `fmt ` chunk allows, as their top 32 bits); `sowt` is read at the stated width (24 and 32 bits too, where FFmpeg 6.1.1 reads 16).
- **A contradiction between two whole fields.** A Sound Data Chunk that is whole (its stated size lies inside the file and is not the placeholder) and holds room for fewer than half of the sample frames the Common Chunk states (`held * 2 < stated`) contradicts the Common Chunk, as 65 channels over the sound data of a 2-channel file do. The stream is then reported at the stated count with `aiff.sound-data-short` (its message says that the two contradict each other; where the Sound Data Chunk's offset points past the end of the chunk, `aiff.sound-offset-past-end` names the cause alone), and the decoder refuses it (`decode.not-possible`, the reason naming the contradiction; no samples, no measurements). The threshold of one half keeps frames that are merely missing at the end (a writer that stopped early, a count a few frames too high) decoded at what the chunk holds, and the lead (2026-12-19) decided that clearly fewer frames than stated is a contradiction; the threshold of one half is the implementation's reading of it. Fixtures hold the edges: exactly half (`built-sound-data-exactly-half`), a cut chunk and a placeholder size with 10 of 50 frames (`built-truncated-10-of-50`, `built-ssnd-size-ffffffff-10-of-50`). A chunk cut by the end of the file, or one whose size is the placeholder, is never a contradiction: its whole frames are decoded. The rule is for the codings that store samples one after another; the packed codings count packets (below) and keep what the data holds.
- The sample frames are the Common Chunk's count, cut to those the sound data holds (`aiff.sound-data-short`, unless the chunk contradicts the count, above); bytes after them are not decoded (`aiff.sound-data-extra`), where FFmpeg decodes them.
- The report shows no verification, as for WAV; `--verify` alone reads no samples.

## ADPCM and GSM 6.10

AIFF-C's `ima4` and `GSM ` go to the decoders `adpcm` and `gsm610` that WAV uses ([wav.md](wav.md#adpcm-and-gsm-610)); like `pcm` they store no checksum, so a session opens only for measurements or output.

- **`ima4`** (QuickTime's IMA 4:1): a packet of 34 bytes for each channel holds 64 samples, the packets of the channels one after another. A packet starts with 16 bits, big-endian: the top 9 bits are the top 9 bits of the predictor and the low 7 the step index (past 88 is taken as 88); then 32 bytes of 64 codes, the low nibble first. Every whole packet of the sound data is decoded, of one or more channels.
- **`GSM `**: frames of 33 bytes of one channel, each 160 samples, the first nibble the magic 0xD and then the 260 bits most significant bit first. Every whole frame of the sound data is decoded, whatever the Common Chunk's count says (what it counts for this type is not stated by a source read; the stream's Sample Frames are the 160 samples of each whole frame the data holds, with no Container Samples). A frame whose first nibble is not 0xD is lost (`decode.frame-invalid`, no output, a gap), and the five frames after it are withheld from the measurements ([wav.md](wav.md#adpcm-and-gsm-610)). Two or more channels start no session.
- **A header's low bits:** the predictor of an `ima4` packet has 9 bits, so the decoder starts every packet from the header's value, as the format states it. FFmpeg 6.1.1 keeps the running predictor when a packet's step index is the running one and its predictor is within 127 of it, which reproduces what the encoder tracked; the two differ by at most 127 least significant bits at each packet's start and the difference builds up within the packet (`external-ima4-*`: [development.md](../development.md#adpcm-and-gsm-610-decoding)). Which one Apple's decoder computes is not known. Open decision for the lead.
- **Trimming:** the Common Chunk's count of packets is the trimmed stage of `ima4` (`Samples`): packets the sound data holds past it are decoded and written, and the measurements leave them out as trimmed samples, with "Coded Samples" showing what the packets hold; a count of 0 is no count (the packets the data holds are counted, nothing is trimmed, `aiff.sample-frames-zero`); a count past what the sound data holds is `aiff.sound-data-short` (the same finding that the packed codings ACE and MACE now raise). `GSM ` has no count that means frames, so nothing is trimmed.
- **Findings:** `aiff.ima4-step-index-invalid` (warning): packets of `ima4` whose header states a step index past 88 (once per stream with the count of blocks and the offset of the first); the decoders' findings are in [wav.md](wav.md#adpcm-and-gsm-610).
- **Figures:** `GSM ` frames give the statistics and series of GSM 6.10 as in WAV ([wav.md](wav.md#adpcm-and-gsm-610)): "Long-Term Gains", "RPE Grid Positions" and "Block Amplitudes", and the pitch as "Shortest Pitch", "Longest Pitch" and the "Pitch" series; `ima4` has none.
- **Not covered:** what the Common Chunk's count means for `GSM ` (above), and `ima4` of unusual packets (a packet size other than 34 bytes a channel).

## What is not covered

- **A channel count the Sound Data Chunk does not fit** (65 channels over the sound data of a 2-channel file): the stream is reported at the stated count and `aiff.sound-data-short` says the two contradict each other; the stream is not decoded ([Length](#reported), the lead, 2026-12-19, which replaces the rule of 2026-12-18 that decoded the whole frames).
- A check of the samples: AIFF stores no checksum.
- The contents of the packed codings ACE and MACE (the blocks of `ima4` and `GSM ` are decoded, above).
- Other chunks Apple's tools add: they are listed by their ID and size. The coordinates of a channel description are shown, not interpreted, and `CHAN` chunks written by Apple's tools were not checked, and nothing read says that Apple's tools write the chunk into AIFF files.
- sox was not used for the cross-check.

## Tests and fixtures

See "WAV and AIFF" in [development.md](../development.md).

## Articles

- **Articles:** `aiff-container`, `aiff-common-chunk`, `extended-sample-rate`, `aiff-sound-data`, `aiff-c-compression`, `gsm-610`, `aiff-markers-and-loops`.
- **Shared with other formats:** `channel-layouts`, `id3v2-in-chunks`.
