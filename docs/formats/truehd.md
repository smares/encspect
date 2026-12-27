# Dolby TrueHD and MLP

Raw Dolby TrueHD files (`.thd`) and Meridian Lossless Packing files (`.mlp`): access units back to back. The specification Encspect follows is the clean-room description in [the format description](../design/truehd-format.md); the bit layouts, tables and limits are there and are not repeated here.

## Sources

- **The format description:** [truehd-format.md](../design/truehd-format.md), written clean-room from FFmpeg 6.1.1's LGPL source by an agent whose text is the only description the implementer read; FFmpeg serves as a black-box cross-check.
- **Public documents:**
  - the Matroska codec mapping (`A_TRUEHD` and `A_MLP` frames are access units, without CodecPrivate) and the MP4 registry entries `mlpa` and `dmlp`;
  - the AES paper "MLP Lossless Compression" (Stuart, Craven, Gerzon, Law and Wilson, AES 9th Regional Convention, Tokyo, 1999).
    - The plan listed it as read, but the clean-room record says it was not read for the format description ([truehd-format.md](../design/truehd-format.md#sources), "Sources"), so nothing in the parser or this page rests on it.
    - As cited, it describes the stream's CRC check information, its lossless self-check and the substreams, but no bit layout.
- **Dolby's description:** "Dolby TrueHD (MLP), High-level bitstream description, 7 February 2018", read for the major sync's flags, substream info, channel meaning and extension, the substream directory's extra word, the substreams' parity byte and CRC-8, and EXTRA_DATA. It is kept in the project's private copy of the specifications and not in the repository.
- **Not read:** Dolby's "MLP (Dolby TrueHD) streams within the ISO Base Media File Format" (version 1.0, 2009). A field is added to the scope only if a document or FFmpeg's source states it.

## What is read

- Every access unit:
  - the 4-byte header: the check nibble, the length in words and the input timing;
  - the major sync where there is one: sync word, stream type, format info (sampling rate, bit depth, channel arrangement or flags), signature, flags, variable-rate bit, peak data rate, substream count, extended substream info, substream info, channel meaning, the extension of a TrueHD sync, and the CRC-16;
  - the substream directory: for each substream the extra-word bit, the non-restart bit, the check data bit, the reserved bit, the end in words and, in the extra word, the dynamic range control's gain and time update as written; the parity of the header and the directory;
  - each substream of the first three (the fourth is not read, see "Dolby Atmos"; its parity byte and CRC-8 are compared): its blocks, with the restart header (sync, noise type, channels, noise shift and seed, block size check flag, lossless check, channel assignment and CRC-8), the decoding parameters (block size, matrices, output shifts, quantizer step sizes, and for each channel the FIR and IIR filters, the Huffman offset, the codebook and the LSB count), the padding, the end of stream marker, the parity byte and the CRC-8.
  - the bytes after the last substream, as EXTRA_DATA in Dolby TrueHD (see "EXTRA_DATA").
- The residuals are walked: every bit of a block's data is read, so a block whose codewords or length break the syntax is found without decoding.
- Every unit is an entry of the tree, up to 2,097,152 entries (units and skipped stretches); the units past that are read, checked, decoded and counted, and have one node that counts them (`Counted Access Units`, `truehd.units-limit`). The first 512 units (within 4 MiB of their bytes) keep their bytes, so that their blocks are read again for the nodes when the unit is opened; the units with a major sync after them keep their header, major sync, directory and the ends of their substreams (up to 100,000 of them within 32 MiB), and the others their entry alone. A finding that points into a unit whose detail is not kept points to the unit. See "Memory".

## Units and resync

- A file is taken for TrueHD or MLP where a major sync whose CRC-16 holds starts a unit that holds it, in the first MiB of the data, and the units that follow it by their length words are consistent (the same structure as the decoder reads) for at least two units or to the end of the data. The detection class is 94 where the units start at the beginning of the data (or the units before the sync chain to it) and 60 otherwise.
- Units before the first major sync (`TrueHD.raw`, cut from a longer stream, begins with 13) are listed when their length words chain to the sync (`truehd.units-before-major-sync`, info); their substreams are not read, since the substream count and the sampling rate are not known yet. Otherwise those bytes are skipped (`truehd.data-skipped`).
- A unit is accepted where its header and directory hold and the parity nibble is right, or where its structure breaks but another unit follows it by its length word (or the data ends). Where neither holds, the bytes are skipped up to the next major sync unit whose sync checks out (`truehd.data-skipped`), and the units after the gap cannot be read until a major sync (`truehd.units-after-damage`).
- **Samples and lost samples:** a unit counts the samples of its major sync's sampling rate (40 at 48 kHz); the units that cannot be read count too and are lost: a unit cut by the end, one whose major sync, directory or substream breaks the syntax, and the units after it that wait for the next major sync. Lost Samples is their sum, and the decoded stream has a gap of their length. Units before the first major sync, units after an end of stream marker, and units that use what the analyzer leaves aside count nothing, and so do the bytes skipped while searching. Coded Samples (shown where it differs from Samples) is the units' samples before an end of stream marker drops any.
- A unit cut by the end of the data is `truehd.unit-cut`. A unit whose major sync has a CRC-16 that differs (`truehd.major-sync-crc-mismatch`) or fields that are invalid (`truehd.major-sync-invalid`) cannot be read, and the units after it wait for the next major sync (`truehd.units-after-damage`).
- The units after an end of stream marker need a new major sync (`truehd.units-after-end-of-stream`, info), as in FFmpeg.
- What the analyzer leaves aside is not damage: a major sync that gives the two channel groups of an MLP stream different sampling rates, a negative output shift, and a last matrix channel above 5 with noise type 0. The unit is not read (for the major sync, none of its substreams is walked, decoded or counted), `truehd.unsupported` says so as information, and so do the units after it that carry no major sync, up to the next major sync that is read; they are not `truehd.units-after-damage`. A stream none of whose major syncs is read has no stream info and no verification; the stream info is that of the first major sync that is read.
- The stream info (codec, sampling rate, bit depth, channels, channel mode, layout, substream count, presentations) is that of the major sync the decoder was opened with, which is the first sync whose units could be read, as is the verification; where no decoder was opened it is the first usable sync. A later sync with other parameters adds nothing to it.
- Units a container hands over one by one name the stream from the stream type of the first usable major sync, and `truehd.codec-id-mismatch` (warning) says where the container's codec ID names the other type. A unit that follows a gap the container reports waits for the next major sync.
- A major sync that changes the format, the sampling rate or the substream count in the middle of the data is `truehd.stream-parameters-change`, once for all of them. The decoder does not follow such a change: the units from that sync on are handed to it as unreadable units (until a sync with the parameters it was opened with comes back), so the measurements count their samples as lost, the verification stays unknown, and the duration counts each stretch at its own sampling rate; the samples are the total of all stretches. A change of the channel assignments or the bit depth alone is followed while the highest substream outputs the channel count the decoder was opened with.

## Reported

- the sampling rate (the first major sync's), bits per sample (the stream's, 16, 20 or 24), channels and layout of the highest presentation read, the samples (each unit's, less those an end of stream marker drops), the duration and the average bitrate, which counts the bytes of the units;
- **Compression Ratio**, a statistics node ("Lowest", "Overall" and "Highest", in percent) and the series "Compression Ratio" and "Compression Ratio Over Time" (percent, concept `bitDistribution`, sharing the x of "Bitrate"): the coded size over the size of the audio as PCM, the bitrate over the stream's sample rate times channels times bits per sample of the highest presentation read, per run of access units (all the substreams' bits of a run are compared with that presentation's PCM, so an Atmos stream, whose further substreams carry more, can show more than the presentation alone would) (the per-run series carries the same runs as "Bitrate"). The bitrate series carry the concept `bitDistribution` and the quantity "Bitrate".
- the bitrate per run of 16 units and per second as series; the per-run series declares `frameRuns` (see [cli.md](../cli.md)): the number of the access unit each run starts at and the stream's units, because a run also closes at a change of the sampling rate and units without a major sync (leading the stream or following damage) are in no run, so a run can span fewer or more than 16 units: it is taken to end where the next starts, and the leading units come before the first. A unit that codes nothing (one that cannot be read, or follows damage without a major sync) ends its run and trails it; each run states the samples its units code, and together the runs code the stream's samples. The series also gives the smallest and largest run and a distribution; the last run, if it holds fewer than 16 units, is in the series and the average but not in the smallest, largest, minimum, maximum and the distribution, unless it is the only one; the bitrate mode is variable where the run bitrates differ (`IsVbr`);
- "Highest Predictor Order", a numeric series (concept `prediction`, unit "order") that shares the x of "Bitrate": per run, the highest prediction filter order of any coded channel of substream 0 in the run's units, the FIR and IIR taps together (at most 8); a run without a read unit has no point;
- "Stereo Coding", a tally under Statistics and a category series (concept `stereoCoding`, value label "access unit") that shares the x of "Bitrate" and the time index of "Bitrate Over Time" (see [Stereo coding](#stereo-coding));
- statistics: the units and major syncs, the substreams and the presentations, whether the stream signals Dolby Atmos (`SignalsAtmos`), the restart headers, the checksums that held and failed (a substream of which the parity byte and the CRC-8 both differ counts once), the stored lossless checks, and the shortest and longest unit.

## Stated gain and loudness

What a Dolby TrueHD stream states is listed in the stream's Stated block ([cli.md](../cli.md#stated-gain-and-loudness)); MLP has nothing, since no document describes its channel meaning.

- **Dialogue normalization** of the 2-, 6- and 8-channel presentations, and of the 16-channel one where the extension states it: a Dialogue Level in LUFS (the document's LKFS) with the presentation as scope, lowest and highest where the major syncs differ. The reserved code 0 is read as -31. A major sync whose CRC fails adds nothing. The CSV column `Stated Dialogue Level (dBFS)` does not take it.
- **Not entries:** the mixing levels (the studio's level), the dynamic range control start-up gain (no unit) and the `drc_gain_update` of the substream directory's extra word (a gain that follows the signal; no unit).

## Channel layout

- TrueHD: the channel flags of the major sync (the 2-, 6- and 8-channel assignments) name the speakers of each presentation. The layout of the highest substream read is the list of the presentation the channel count selects. The surround pair is the side pair where the presentation also has a rear pair, or a center surround and no surround direct pair.
- MLP: the arrangement of the major sync (a table of 21 arrangements) names the channels.
- Where the restart header's channel assignment places two matrix channels on one position, or a channel count has no list in the sync, the channels are reported in the order of the matrix channels (`truehd.channel-assignment`, info).
- The channel mode of two channels follows "Stereo Coding": "Joint stereo" where any access unit's matrices make the two-channel presentation left/side, side/right, mid/side or a weighted mix, which includes a matrix that gives both outputs from one coded channel. Matrices that only scale a channel (by a factor other than 0) or swap the two leave it left/right, and the mode "Stereo"; one that scales an output to 0 counts as a weighted mix, so as "Joint stereo".

## Stereo coding

- What is counted: the two-channel presentation, which is substream 0 in a unit whose restart header gives it two matrix channels (M = 1). That is the one substream of a stereo stream and, in a TrueHD stream of more channels, the substream that outputs the two-channel presentation, an encoder's downmix. A presentation of more channels gets no category, and a stream without a two-channel presentation (mono, MLP of more than two channels) has no "Stereo Coding" node and no series.
- How a unit is classified: the primitive matrices in force at the end of the unit are composed into the map from the two coded channels to left and right, in exact integer arithmetic and without the rounding after each matrix, the quantizer masks, the bypassed bits and the noise (a noise coefficient or a matrix noise shift adds dither, not a channel). Left and right are the positions the restart header assigns the two matrix channels; where it does not take each position once, matrix channel 0 is left. The rows of the map's adjugate say what each coded channel is in left and right, up to a common factor: left, right, their sum, their difference or another weighting.
- The categories, in the order of FLAC's with "Weighted mix" last (a category is named as in FLAC and ALAC):
  - "Left/right stereo": each channel is rebuilt from one coded channel: no matrices, or matrices that only keep, flip or scale their channel;
  - "Left/side stereo": left, and the difference of left and right;
  - "Side/right stereo": the difference, and right;
  - "Mid/side stereo": the sum (or mean) of left and right, and their difference;
  - "Weighted mix": any other combination, and a map that is singular (both channels rebuilt from one coded channel).
- The format has no mid/side flag: a category describes the arithmetic of the matrices as the decoder applies it, whatever the encoder intended, and every coding is inverted exactly, so it is no measure of loss or quality.
- Where it is computed: where the matrices change (a restart header resets them, a block reads new ones), not in every unit. The tally counts access units; the series has a value per run of the bitrate series, every coding in force in the run's units with the number of its units as its weight, so the series' weighted counts equal the tally. A unit whose substream 0 was not read adds nothing to its run, and a run without such a unit has no value.
- Memory: a count byte and a code and weight byte for each coding of a run, 3 bytes for most runs and at most 11 (a run is also one point of "Bitrate"); a run that closes early at a unit that codes nothing or at a rate change costs the same.
- Observed in Encspect's test files, and not used by the analyzer: FFmpeg 6.1.1's encoder codes a stereo stream by one matrix that adds half of the other channel to one channel, so that one coded channel is that channel less half the other ("Weighted mix"). The exceptions are `external-truehd-stereo-48k-24-silent` (no matrices in its 160 silent units, so "Left/right stereo") and `external-truehd-stereo-44k-24-lossywav` (354 units with a matrix that keeps its channel, so "Left/right stereo"). The two-channel presentation of a stream of more channels has no matrices ("Left/right stereo"). `440hz.mlp` and `luckynight.mlp`, two of the real files of `tests/conformance/truehd-samples.json` (not committed), hold left/side, side/right, left/right and weighted codings; their counts are in the design ([coding-graphs.md](../design/coding-graphs.md#stereo-coding-the-design-2026-11-19)) and checked by `check_truehd_samples.py`.
- The checks: `truehd_model.py` reads the matrix parameters of substream 0's first block in every unit with `fractions.Fraction`, classifies them by the rule above and writes the units by coding and, per run, the codings and their weights into the manifests (`stereo_coding`); `TrueHdFixtureTests` holds the analyzer to them. A change in a later block of a unit, which the model cannot reach without the residuals, is what the builder wrote (`built-stereo-coding-second-block`). The hand-built fixtures `built-stereo-coding`, `built-mlp-stereo-coding` and `built-stereo-coding-51` write each coding with matrices; FFmpeg's decoding gives their lossless checks and PCM hash. No tool the cross-checks run reports the matrices or a stereo coding, so the classification is checked by the model only.

## Checksums

Six checksums are declared: three cover headers, two the coded data and one, for each presentation, the decoded audio; a seventh, EXTRA_DATA's, where a stream has it:

| Checksum | Covers | Counts as covering all of the audio when |
|---|---|---|
| major sync CRC-16 | the major sync | never |
| unit parity nibble | the unit header and the directory | never |
| restart header CRC-8 | the restart header | never |
| substream parity byte | the substream's bytes | every substream has check data, no gap, no unreadable or cut unit |
| substream CRC-8 | the substream's bytes | the same |
| EXTRA_DATA parity byte (only where a unit has one) | the data and padding of EXTRA_DATA | never |
| lossless check (one per presentation) | the decoded audio of the substream since its previous restart header | see "Decoding" |

- A stream is verified when every checksum it stores was compared, none failed, and at least one compared checksum covers all the audio ([`encspect --learn verification`](../cli.md)).
- The lossless check can only be compared after decoding. Without it, a stream whose coded-data checksums all hold and cover all the audio is verified from those alone; the verdict with decoding adds the lossless checks.
- The substream parity byte and CRC-8 are counted for each substream of a unit that has check data, the fourth of an Atmos stream included.

## Decoding

- The decoder (`Encspect.Formats.TrueHd.Decoding`, IDs `truehd` and `mlp`) runs when the front end asks for it: `--verify` on the command line, "Decode Audio" in the detail window (which also measures the audio). The tree is the same either way.
- It reads no syntax of its own where the structure pass lent buffers: the walk stores the residuals and the bypassed bits, and the decoder reads the parameters again with the same reader (the syntax is one piece of code) and adds the prediction filters, the matrices, the noise, the output shifts and the lossless check. Where nothing was lent it reads the blocks itself.
- Decoding is bit exact: for every fixture that FFmpeg reads as the manifest does (the encoder-written files and the hand-built ones whose fault leaves the audio alone), the samples equal FFmpeg's decoder's, checked sample for sample in the cross-check job against FFmpeg 8.0.1 (the manifests' digests were made with 6.1.1; both give the same). For the three real files the cross-check job checks the lossless check of every presentation, ffprobe's and MediaInfo's fields; the samples were also compared with FFmpeg 6.1.1's and 8.0.1's, once and locally, with a throwaway harness over the host's public API (0 samples differ), which the job does not repeat.
- The output is the highest substream read, at the stream's bit depth (16 or 24 bits; a 20-bit stream is output as 24 bits, as FFmpeg passes it, so no bit of a sample is dropped), with the channel order of the layout. Lower substreams are decoded too (their channels feed the higher one) and their presentations' lossless checks are compared.
- **Samples outside the bit depth.** A matrix output or output shift can take a sample past the width it is written at (24 bits, or 16), which no encoder writes.
  - As for [FLAC](flac.md#decoding), such a sample is written as its low bits, sign-extended, as FFmpeg writes it. One `truehd.sample-out-of-range` warning per stream counts the samples and points at the access unit of the first.
  - The lossless check folds the low 24 bits of each sample, so it is the same over the decoded and the confined samples.
  - Fixture: `built-samples-out-of-range` (`make_truehd_fixtures.py`).
- The lossless check of each presentation is compared at its next restart header. `truehd.lossless-check-failed` (a warning on the restart header) names the first substream that differs; the host reports the findings of one code once with a count, so where several substreams differ the message names the first and the count the rest, and the verification lists each. The first restart header and the first after an end of stream marker have nothing to compare, and the output after the last restart header is never compared, so the checks together cover the output between a substream's first and last restart header.
- No check is compared across a break in the stream: the check at a major sync that changes the stream's parameters closes an interval that spans two streams, so it is not counted as stored; the checks inside a stretch the decoder did not decode (units not handed to it, or units it could not decode) are counted as stored and not compared, and the stream stays unverified.
- A unit the decoder cannot decode is `decode.frame-invalid`, once with a count: a unit whose highest substream outputs another channel count than the decoder was opened with, or whose syntax breaks in the decoder's reading. The decoder then drops its state (histories, noise registers, lossless accumulators), as it does after a gap, and decodes again from the next major sync it can follow. A unit with a major sync after a gap is decoded after a reset. A unit without one after a gap is not read by the analysis at all (`truehd.units-after-damage`), and a unit after an unreadable one is handed to the decoder with the gap marked.
- **The work a unit is charged** to the host's work budget, before the decoder does it (see "As built in step 3: TrueHD and MLP" in [the decoder design](../design/decoders.md)):
  - for each output sample of each substream decoded, the fixed work of a 24-bit sample for each matrix channel (19 units) and 48 units for the sample period of the substream (the noise generator, the history moves and the lossless check);
  - for each sample of a block, one unit for each tap of the filters of the coded channels, counted as 8 for a channel with a FIR filter and 4 for one with an IIR filter whatever their orders;
  - for each output sample, 3 units for each input of each primitive matrix (the matrix channels, and the two noise channels where the noise type is 0);
  - for a unit the walk did not store, which the decoder reads itself (the first unit of a stream, and every unit where the structure pass lends nothing), 16 units for each byte.
- The first unit of a stream is read by the decoder itself: the decoding session starts when its major sync has been read, so its walk had nothing to lend.
- A lossless check that differs is reported (`truehd.lossless-check-failed`, on the restart header whose check differs; on the unit where the tree keeps no detail for it, and on the stream for a unit past the limit of records); the verification counts every one that differs. It withholds nothing: it covers output already written and measured, and the substream checks flag the damaged units.
- **Units whose substream check fails:** the parser flags a unit in which the parity byte or the CRC-8 of one of the first three substreams fails. The decoder decodes and writes it as before, so the PCM, the verification and the findings are unchanged, and the measurements leave out the unit and the units after it, up to the next one in which every substream it reads has a restart header, as withheld samples ("checksum failed"). The filter histories run on across restart headers, so damage can outlast that span; the next lossless check then fails and is reported ([the design](../design/damaged-units.md)). A restart header CRC or a major sync CRC that fails, being a header check, withholds nothing.
- **Units in a packet that fails the container's check:** a unit in a packet of a Matroska Cluster or Segment whose CRC-32 fails is flagged like a unit whose substream check fails, and the same span follows it ([the design](../design/damaged-units.md#as-built-pull-request-6)).

## Dolby TrueHD in MP4

An `mlpa` sample entry goes to the codec parser with one access unit to a sample ([mp4.md](mp4.md#dolby-truehd)); the stream type comes from the first usable major sync, as in Matroska.

- **The `dmlp` box** (10 bytes: the 32 bits of format information of the first major sync, its 15-bit peak data rate in the top bits of 16, and 32 reserved bits; no version and flags) is the codec parser's configuration. Its fields are shown under the box, the format information as in a major sync, and compared with the first major sync of the stream: a difference in either figure is `truehd.dmlp-differs`, and a box of fewer than 10 bytes is `truehd.dmlp-short` and is not read. The box describes Dolby TrueHD; for an MLP stream it is not compared.
- **The entry's channels and rate** are compared with the stream's by the container (`mp4.channels-differ`, `mp4.sample-rate-differs`, as infos: the comparison rests on ffmpeg 6.1.1's muxer, and Dolby's rule for the entry was not read); the sample size field (16 in ffmpeg's files) says nothing about the stream, which states no bit depth, and is not compared.
- **Fixtures:** `external-ffmpeg-truehd-in-mp4.mp4` and `external-ffmpeg-truehd-51-in-mp4.mp4` (ffmpeg 6.1.1, `-c:a truehd -strict -2`; its muxer writes the sampling rate of the entry as a 32-bit integer), and the hand-built `truehd-entry-differs-in-mp4` and `truehd-dmlp-short-in-mp4`, in `tests/fixtures/mp4`.

## Memory

- Units are kept as a 16-byte entry each, with a compact record for a unit with a major sync past the first 512; the figures of the series cost a few bytes more: about 50 bytes a unit on linux-x64 (`MemoryTests`).
- A TrueHD stream has 1,200 units a second at 48 kHz and up to 4,800 at 192 kHz, so a feature-length file has millions: past 2,097,152 entries (about 29 minutes at 48 kHz) a unit has no entry and costs about one byte, the share of the graphs' series (`truehd.units-limit`, info). A 2-hour stream projects to about 110 MB at 48 kHz and 140 MB at 192 kHz in all (`TrueHdUnitsPastTheLimitOfRecordsCostOnlyTheirFigures`). Measured with `encspect --csv` on files of a repeated 12-unit stream: 268 MB resident at 2.5 million units (35 minutes of 48 kHz, 270 MB with `--verify`) and 274 MB at 5.2 million units (72 minutes), against about 94 MB at 600,000 units before the limit and a projected 0.8 GB for a feature-length file.
- The decoder holds one unit's planes and the filter histories of three substreams, nothing per unit.

## EXTRA_DATA

- The bytes after the last substream's end are read as EXTRA_DATA (Dolby TrueHD (MLP), High-level bitstream description, 7 February 2018, section 4.8): a first word of 0 makes them padding; else a check nibble, a length one less than the number of 16-bit words, data and padding, and a parity byte (`Extra Data` node). A parity byte that differs is `truehd.extra-data-parity-mismatch` (warning). What the data means is not read.
- Bytes that are neither stay `truehd.unexpected-value` ("belong to no substream"), and so do all of them in MLP, which the description does not cover.
- The description states the length both as the total in words and as one less than it; the second agrees with the bytes of the real Atmos stream of `tests/conformance/truehd-samples.json` and is used.

## Dolby Atmos

- A major sync with an extension and bit 7 of the substream info set states its 16-channel presentation in the extension (Dolby TrueHD (MLP), High-level bitstream description, 7 February 2018, sections 3.3 and 4.4). Each field is a node: the dialogue normalization and mixing level, the channel count, whether all full-bandwidth channels are dynamic objects (then whether an LFE channel comes first), or the content description and what it names: loudspeaker feeds (channel distribute, LFE only or the channel assignment), an Intermediate Spatial Format and the dynamic object count.
  - **Statistics** (lowest and highest where the major syncs differ): "16-Channel Presentation Channels", "16-Channel Presentation Speaker Channels" (the LFE channels among them), "16-Channel Presentation Intermediate Spatial Format Channels" where there are any, and "16-Channel Presentation Dynamic Objects".
  - **Findings:** `truehd.sixteen-channel-invalid` (warning: content description 0, a channel count above 16, or channels that do not add up to the count), `truehd.sixteen-channel-reserved` (info: a reserved content description or Intermediate Spatial Format, or a reserved bit that should be 1 and is 0) and `truehd.sixteen-channel-length` (warning: the extension is too short for the fields). A major sync whose CRC fails adds nothing.
  - **Not read:** what the fourth substream holds, and the positions or other properties of objects. The channel count of the stream stays that of the presentation the analyzer reads.
- With more than three substreams, the extended substream info permits only some values of the substream info's bits 6 to 4 and 3 to 2 (section 4.2); another is `truehd.unexpected-value` (info) on the major sync.
- A major sync with four substreams and bit 7 of the substream info set signals Dolby Atmos (`truehd.atmos-signaled`, info; the statistic `SignalsAtmos`). The wording is what the stream signals: the content of the fourth substream is not described, FFmpeg does not decode it, and the analyzer reads the first three and checks the fourth against the directory and its parity byte and CRC-8.
- The fourth substream's parity byte and CRC-8 are compared and counted with the others' (Dolby TrueHD (MLP), High-level bitstream description, 7 February 2018, sections 3.3 and 4.6). Its audio is not decoded, so a failure there is reported and withholds nothing.

## Encoder detection

- None. The streams carry no encoder string, and the analyzer uses no pattern in their reserved fields as evidence of one: what the description observes of the encoders behind its test files is not a detection rule.

## Tags

- ID3v2 tags before the first unit and ID3v1 and APEv2 tags after the last are the host's. An ID3v2.4 SEEK frame that points between units ends the stream there and the bytes after the tag are reported as data (`truehd.data-after-tag`).

## Findings

- Stream: `truehd.no-units`, `truehd.data-skipped`, `truehd.data-after-tag`, `truehd.units-before-major-sync`, `truehd.units-after-damage`, `truehd.units-after-end-of-stream`, `truehd.stream-parameters-change`, `truehd.atmos-signaled`, `truehd.sixteen-channel-invalid`, `truehd.sixteen-channel-reserved`, `truehd.sixteen-channel-length`, `truehd.units-limit`, `truehd.codec-id-mismatch`, `truehd.dmlp-short` and `truehd.dmlp-differs` (MP4's `dmlp` box).
- `truehd.unexpected-value` (info) also reports what the restart header says that FFmpeg does not check: channels coded past the last matrix channel, and a matrix channel that none of the substreams up to it codes (a matrix may still give it a value).
- Units: `truehd.unit-cut`, `truehd.unit-short`, `truehd.directory-invalid`, `truehd.parity-mismatch`, `truehd.extra-data-parity-mismatch`, `truehd.major-sync-invalid`, `truehd.major-sync-crc-mismatch`, `truehd.unexpected-value`, `truehd.unsupported`.
- Substreams: `truehd.substream-parity-mismatch`, `truehd.substream-crc-mismatch`, `truehd.substream-end-invalid`, `truehd.substream-without-restart-header`, `truehd.restart-header-invalid`, `truehd.restart-header-crc-mismatch`, `truehd.parameters-invalid`, `truehd.block-invalid`, `truehd.block-size-check`, `truehd.parameters-change-within-unit`, `truehd.channel-assignment`.
- Decoding: `truehd.lossless-check-failed` and the host's `decode.*` findings.

## lossyWAV output

- **What was checked:** TrueHD has a count of shifted bits that looks like wasted bits: the output shift of each channel in the restart header (the "Output Shifts" node, and "Largest Output Shift" in the statistics), apart from the quantizer step sizes and each block's LSB count. The two 24-bit stereo noise-floor files (see [tta.md](tta.md#lossywav-output)) coded with FFmpeg's experimental `truehd` encoder, the only TrueHD encoder at hand (`scripts/fixtures/check_lossywav_coders.py`, `-c:a truehd -strict -2`):
  - the signal before lossyWAV: 170,392 and 126,636 bytes, output shifts 0 in all 70 restart headers; lossyWAV's output: 83,016 and 88,736 bytes;
  - lossyWAV's output at −70 dBFS (Low Bits Unused 4, counts of 4 to 9 per span): output shifts 7 and 7 in 27 of 32 restart headers, 6 and 7 or 6 and 6 in the others; at −100 dBFS (Low Bits Unused 0): shifts of 0 to 4, in 12 of 32 headers "3, 4";
  - the decoder's levels read the same pattern as the WAV file's: 68 and 66 changes on a grid of 512.
- **Fixture:** `external-truehd-stereo-44k-24-lossywav.thd` (88,736 bytes, FFmpeg 6.1.1's `truehd` encoder), made by `scripts/fixtures/make_external_truehd_fixtures.py` from the samples of the committed lossyWAV fixture `flac/external-lossyflac-floor-44k.flac` (the input kind `lossywav-floor-44k` of `flac_signal.py`, decoded by `flac_model.py`); its manifest and golden are committed.
- **What it means for this encoder:** the output shift follows the zeroed bits of lossyWAV's output, which this encoder exploits (the files are about half the size or less), but it is stated in the restart headers, which come about every 1,400 samples here (32 in 44,223 samples), not once per 512 samples. The shifts therefore do not change on lossyWAV's grid, and the parser has no per-unit count that matches the FLAC and WavPack statistic. The observation is of one experimental encoder and two inputs; other TrueHD encoders were not tried.
- **No claim:** the restart headers' shifts are not read as lossyWAV's pattern. The measurement (`--measure`) is the figure that shows it.

## Not covered

- **MLP's channel meaning:** shown as the raw 64 bits; no document describes it.
- **Control flags and dynamic range:** the control enabled flags and the start-up gain are shown as written; the document describes neither's meaning or unit.

- The coding of presentations of more than two channels: no category describes how a matrix over more channels combines them, and no committed file has such matrices (FFmpeg's encoder writes none; the real 5.1 file `TrueHD.raw` has them, and is not committed). A committed file whose larger presentation carries matrices, or a user's request, would bring it back (the plan's "Not planned").
- A protected Dolby TrueHD track in MP4 is named by its sample entry and not analyzed. Matroska routes `A_TRUEHD` and `A_MLP` to the codec parser (`truehd` and `mlp`), which reads the packets, one access unit each; a track whose frames are zlib-compressed or header-stripped is not routed (`matroska.track-encoding-not-read`).
- A per-unit check for a substream without check data: its units are never withheld. The fourth (Atmos) substream's check withholds nothing either, since its audio is not decoded.
- The fourth (Atmos) substream, and MLP streams whose two channel groups have different sampling rates (`truehd.unsupported`; the units are not read, decoded or counted).
- A negative output shift, and matrices with more than 5 channels together with noise type 0, which the description marks unsupported in FFmpeg (`truehd.unsupported`).
- Playback and any output other than the checksum comparison.
- Encoder identification (see above).
