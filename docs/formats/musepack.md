# Musepack

Musepack SV8, SV7, and SV4 to SV6.

- **Detection:** a stream starts after any ID3v2 tag with its magic number; APEv2 and ID3v1 tags after it are the host's. An ID3v2 tag that an ID3v2.4 SEEK frame finds inside the stream breaks it: the stream is read up to it, and the bytes after it are reported as not read.
- **Sources:**
  - the SV8 specification (Musepack's, which trac.musepack.net no longer serves; mutagen-specs keeps a copy, pinned at its commit);
  - libmpcdec of musepack_src r495 (BSD-3-Clause; Debian's orig tarball, pinned by SHA-256, the source of Ubuntu's musepack-tools); mppenc 1.16 and mpcenc are run, and their output is Encspect's fixtures;
  - libmpcdec 1.2.6 for stream versions 4 to 6 (its `huffsv46.c` and `mpc_decoder.c`: the tables and the frame syntax of the entropy pass and the decoder follow it), with the Portable Musepack decoder (mpc.zip of 2004, pinned by SHA-256 and kept in the private repository), the C++ code libmpcdec 1.2.6 was ported to C from: the same reading in an earlier form, not a second one;
  - ffprobe's mpc and mpc8 demuxers, as cross-checks.

## What is read

- **SV8**, packet by packet:
  - the stream header, with its CRC-32 (SV8; the statistics list **Verified Header Checksums** (1 where it holds, 0 where it fails) and **Failed Header Checksums** (1) only where the packet is whole; a cut header has neither);
  - ReplayGain and encoder info;
  - the seek table, checked against the audio packets;
  - chapters, with their APEv2 tags;
  - the stream end.
  - Once 4,096 packets that are no audio are detailed, further packets that are no audio become runs, one node each with their count, whatever their key. A packet in a run is not read, so its fields are not checked; what needs no fields still counts: a key outside A to Z or one the specification does not reserve, a ReplayGain or seek table offset packet after the first audio packet, a repeated stream header, and that a ReplayGain packet exists.
  - Some are read past the 4,096 all the same: the stream end, and the first 8 each of the stream header, ReplayGain, encoder info, seek table offset and seek table packets that come after them, since the stream info and the seek checks need them.
  - The findings of the packets that are read are counted once per kind, with the first case named, as with unknown keys.
  - A seek table offset that points into a run is not reported, since the table it names may be there. The entries of all seek tables together are kept up to 4,194,304 for the check against the audio packets; later tables are counted and not compared.
  - After more than 4,096 separate runs of packets that belong before the audio (ReplayGain, seek table offset, encoder info, unknown or invalid keys; between audio packets, say) the packets are not followed further (`musepack.packets-interleaved`). Stream headers, chapters and seek tables between audio packets are allowed by the specification and never count.
  - After 4,096 audio packets too short for one bit per frame (empty ones among them), in a row or not, which no encoder writes, the packets are not followed further. libmpcdec reads at least one bit for each frame (its used bands, in `mpc_decoder_read_bitstream_sv8`), and the stream header gives the frames in a packet.
  - A sample count of 0, which the specification uses for an unknown length, is a finding; libmpcdec then outputs no samples, though it decodes every frame.
  - A sample count in the top 481 values of a signed 64-bit integer is a finding too (`musepack.sample-count-overflows`): libmpcdec adds its decoder delay to the count in an `mpc_int64_t`, which wraps negative, so it stops before the first frame and outputs no samples (mpcdec: 0 samples decoded), and the analyzer reports 0 samples. Below those values it decodes.
  - Packets past the header's sample count add no frames, since decoders stop there.
  - A chapter packet cut inside its gain and peak, its tag header or its items is a finding (`musepack.packet-fields-truncated`).
  - A stream header that ends before its two bytes with the sample rate and the channels reports sample rate 0 and no channels (libmpcdec refuses it), and counts no samples.
- **SV7**, frame by frame: the 20-bit frame lengths are followed through the 32-bit words. For each frame, the parser reads the used subbands, the mid/side subbands and the noise-filled ones, then the scalefactors and the samples to the frame's end ([Entropy pass](#entropy-pass)).
  - With true gapless, the last frame's samples come from the 11 bits after it, as libmpcdec takes them, not from the header.
  - The extra frame that gapless may need is read only where it can be there: not where a tag starts at the next word, nor where its subband resolutions run past its length or out of range.
  - After 4,096 frames in a row whose subband resolutions run past their length (a length of 0 among them), which no encoder writes, the frames are not followed further. The same holds for SV4 to SV6.
- **SV4 to SV6**: the header, then frame by frame as libmpcdec 1.2.6 reads them: the used subbands and the mid/side subbands. This covers streams with a variable bitrate, no intensity stereo and one frame per length.
- **SV4 to SV6 streams that libmpcdec 1.2.6 refuses** (a constant bitrate, intensity stereo, blocks of frames): the header only, with a finding that says why.

## Entropy pass

- **Every analysis** walks the coded data of the frames, with or without a decoder ([The parser and decoder split](../design/lossy-decoders.md#the-parser-and-decoder-split)), for the figures below and for damage the headers cannot show:
  - **SV7:** the subband resolutions, the scalefactor selections, the scalefactors (each a difference from the one before it, or 6 bits) and the 36 samples of each subband and channel, as libmpcdec r495 reads them (`mpc_decoder_read_bitstream_sv7`). Resolution -1 codes no samples (the decoder fills the subband with noise).
  - **SV4 to SV6:** the same, as libmpcdec 1.2.6 reads them (`mpc_decoder_read_bitstream_sv6`): resolutions per subband region, a scalefactor bundle per coded subband, and the samples of the left and the right channel one after the other.
  - **SV8:** the frames inside an audio packet, one after the other, with no length of their own (`mpc_decoder_read_bitstream_sv8`): the number of used subbands (absolute in a packet's first frame, a change after it), the resolutions from the highest subband down, the mid/side flags as a count and an enumerative code, the scalefactors (absolute in the first frame, differences after it), and the samples in the canonical Huffman codes of libmpcdec's tables.
- **Damage:** a frame must take exactly the bits its length states (SV4 to SV7), and the frames of an audio packet must end within 7 bits of the packet's end where the packet holds all its frames; libmpcdec stops decoding where they do not. In the last packet, of which the header counts only some frames, one of its frames from the last counted one on must end there (mpccut copies the packet with the frames past the new end; the analyzer walks them for this check only, and libmpcdec does not check it). The analyzer reports `musepack.frame-length-mismatch` (a frame) or `musepack.packet-length-mismatch` (a packet: the frame where the walk fails and the frames after it, whose start is unknown) and counts the samples of those frames as lost. The frames before it in the packet are decoded and written, but the damage lies anywhere before the point where the walk fails, so the measurements leave them out as withheld samples ("damaged data"). A frame whose subband resolutions run past its length keeps `musepack.band-header-overrun`, and one with a resolution outside -1 to 17 `musepack.resolution-invalid`.
- **Tables:** the Huffman codes, the enumerative coding tables, the requantization coefficients and the synthesis window are format data taken from libmpcdec's sources by `scripts/fixtures/musepack_tables.py` ([Where the format tables come from](../development.md#where-the-format-tables-come-from)).
- **A cut SV8 packet** is lost whole: libmpcdec decodes the whole frames it holds, which the analyzer does not.

## Decoding

- **What decodes:** SV7 and SV8, and SV4 to SV6 as libmpcdec 1.2.6 decodes them; the streams libmpcdec refuses (a constant bitrate, intensity stereo, blocks of frames, a max band of 0 or 32 and more, more than 2 channels, a header CRC that fails, an SV7 stream with no frames or of a stream version other than 7) are not decoded, and say so. Two streams libmpcdec accepts but decodes no sample of are not decoded either: an SV8 sample count in the top 481 values (it stops before the first frame) and a beginning silence above 2^31 - 1 (it skips it in 32 bits).
- **Output:** planar floats at full scale, in the stream's rate, as libmpcdec's floating-point build computes them (requantization, mid/side, the 32-band polyphase synthesis of 36 slots a frame, each single-precision operation in libmpcdec's order). Mono SV8 streams decode their left channel, as libmpcdec does; the noise of resolution -1 comes from libmpcdec's generator.
- **Priming and trims (decision 8):** positions are untrimmed. The stream's own syntax trims the first 481 samples (the synthesis filter's delay) and, in SV8, the beginning silence, and the end at the header's sample count (SV7 with true gapless: the last frame's samples; SV6: the 11 bits after the last frame, with the filter's decay decoded from a frame of no coded subband).
- **Gaps and withheld output (decision 4):** a frame the walk cannot read is lost, and the decoder starts again. After a gap it withholds 32 frames in SV4 to SV7 (the scalefactors are differences from the frame before, libmpcdec's seeking window, decision 15) and 480 samples in SV8 (the synthesis filter's history: a packet's first frame codes its scalefactors absolutely, so only the filter depends on what was lost, and the output after the 480 samples differs from an uninterrupted decode only where subbands are noise-substituted, since the generator restarts at its seed), with the reason "after a gap". The noise generator restarts at its seed.
- **The end of an SV6 stream:** where the last frame's 11 bits give no samples (0) or more than 670, libmpcdec 1.2.6 synthesizes one more frame of no coded subband (the synthesis filter's decay) and outputs the samples the 11 bits state from it; the decoder does the same, so the decoded samples at the coded stage, before the trimming, are one frame (1,152) more than Coded Samples counts for such a file (`sv6-seek-tag`, `derived-mppsv5-vbr-as-sv6`, `sv6-padding-word`, `sv6-last-frame-samples-invalid`), which `SamplesDefinitionTests` lists with this reason.
- **Accuracy:** bit for bit equal to libmpcdec's float output on every fixture libmpcdec decodes ([Musepack decoding](../development.md#musepack-decoding)).

## Memory and time

- Every frame or audio packet that is followed costs one record (24 bytes for SV4 to SV7, 32 for SV8) and a point in the bitrate series, for at least 20 bits of the file (a frame's length field) or 3 bytes (a packet's key and size). The memory tests hold SV5 and SV7 to 90 bytes kept and 120 at the peak per frame, and the same per audio packet.
- Units too short to hold what they must (the runs above) stop the walk after 4,096. Damaged audio packets count in all, not in a row, so good ones between them do not escape the stop. SV7 frames and one-frame audio packets (block power 0, where one byte can hold the frame) that interleave damaged ones still cost one record each, for their 20 bits or 3 bytes; that is the bound above.
- Packets that are no audio cost nothing each past the detailed ones where they follow each other: the memory tests hold unknown, ReplayGain, encoder info, seek table offset, seek table and stream header packets in a row to about 1 byte per packet. Between audio packets each run of them is one 32-byte record; more than 4,096 runs of the kinds that belong before the audio stop the walk, while stream headers, chapters and seek tables between audio packets cost a record each, for at least 3 bytes of the file.
- **Measured per frame:** an SV7 stream keeps 42 bytes per frame, with a peak of 59, and SV5 the same; the memory tests' bounds above are about twice that.
- **Measured when the SV4 to SV8 readers were built:** a 227 MB SV7 file of 252,656 frames (110 minutes at --braindead) analyzes in 1.2 s with a peak of 58 MB for the CSV summary, and in 3.9 s with 193 MB for the full JSON report; a 169 MB SV8 file in 0.2 s with 42 MB.
- The check of the seek table offsets against the tables is linear in their number (a hash set of the tables' offsets); the loops that read no input check for cancellation every 4,096 iterations.

## Reported

- **Channel mode:** "Joint stereo" where any frame read codes a subband as mid/side, or an SV4 to SV6 stream has the intensity stereo flag, else "Stereo". Where no frame is read, the header's mid/side flag decides. "Stereo Coding" keeps the shares.
- **Stereo Coding:** a tally and a category series of the frames that code no subband as mid/side (left/right) and those that code at least one, in place of "Frames With Mid/Side"; the per-subband tally "Subband Stereo Coding" stays. SV8's series has one value for each frame of a packet.
- **Noise-Substituted Channels** (SV7 and SV8): beside the tally of subband channels coded with noise substitution, a numeric series (no concept, not a flag series) of their number among the frame's subband channels (SV8: in the frames of each audio packet together); a frame or packet that is cut or damaged has no point. It shares its x values with "Coded Bandwidth".
- **Coded Bandwidth** (every stream version): the upper edge of the highest subband with a resolution other than 0 in either channel, noise-substituted subbands included (a stated bound: the frame's own data, not the encoder's lowpass), in whole hertz as the used subbands times 1/64 of the sample rate, rounded half up. A statistics node with the lowest, most common and highest value, a series per frame (SV8: per audio packet, the highest of its frames) and "Coded Bandwidth Over Time", the highest of each second.
- the samples decoders output, after the gapless trimming;
- **Units counted:** each frame (SV8: each frame of an audio packet) counts 1,152 samples in Coded Samples. A frame cut by the end of the data, and a frame whose subband resolutions run past its length or out of range, count too and are also reported as Lost Samples (and the stream's `lostSamples`); the frame count and the bitrates leave them out. In SV4 and SV5 the last frame is coded, whole or cut, so it counts in Coded Samples, but decoders do not decode it, so it is trimmed from the samples (the end of the last frame); it is lost only where the data cut it; frames the parser does not read after a run of damaged ones count nothing;
- bitrates per frame or packet, and per second;
- the subbands coded mid/side.

## Stated gain and loudness

What the file states is listed in the stream's Stated block ([cli.md](../cli.md#stated-gain-and-loudness)):

- **SV7:** Track and Album Gain (reference 89 dB SPL), their peaks and the Max Level (a sample peak); 0 means not stated.
- **SV8:** Track and Album Gain (64.82 dB minus the stored value / 256) and the peaks (stored / 256 dB against 16-bit full scale); 0 means not stated.

## SV4 and SV5 particulars

- The encoders write whole 32-bit words only, so the last frame can run up to 31 bits past the end of the data.
- Decoders (libmpcdec 1.2.6, mppdec) decode all frames but the last, which is reported and not read.
- A stream whose last frame ends inside its last word, followed by zero bits, is not recognized: the encoders never write one, and accepting it would weaken the check that stands in for a magic number.

## SV6 particulars

- No SV6 encoder was found: every Rarewares mppenc build from 0.90 to 1.15u writes SV7.
- The SV6 frame syntax comes from one decoder lineage: libmpcdec 1.2.6, which reads SV4, SV5 and SV6 frames with one function, and the Portable Musepack decoder, the C++ code it was ported to C from. Fixtures derived from SV5 encodes test that reading; no SV6 encoder output confirms it.
- Unlike SV4 and SV5, libmpcdec 1.2.6 decodes the last counted frame. It then reads 11 bits after it: how many of its samples belong to the audio, 0 meaning all 1,152.
- The parser reports these 11 bits as a node after the last frame, and computes the stream's samples from them as libmpcdec 1.2.6 outputs them.
- More than 1,152 samples in those bits is a finding; libmpcdec 1.2.6 still decodes the frame.
- mppdec (Buschmann, June 2000), the only separate decoder at hand, decodes every counted frame of the derived fixtures. It confirms that the last counted frame is decoded, not the 11 bits or the sample count.
- The stream must end in the word that holds those 11 bits, on the assumption that an SV6 encoder wrote them whole.
- Where they end exactly on a word boundary, one more word of zeros may follow and is shown as its own node, without a finding. mppenc 1.16, the SV7 descendant of the old encoders, writes such a word (the `external-mppenc-standard` and the other 1.16 fixtures end with it).
- Samples assume every frame whole: a damaged frame stops the decoder, which then outputs fewer.
- The SV6 fixtures are SV5 encodes relabeled as version 6, not an encoder's output (see [development](../development.md)).

## Not yet covered

- **Some damage in an SV8 stream's last, partly filled packet** is measured without a finding: a frame of the packet (counted or not) can still end where the packet does. In 3,000 random damages of last packets of Encspect's mpcenc files, 205 went unnoticed and changed the peak or RMS level (peak up to 27 dB above the intact one).
- the frames of a cut SV8 packet, which libmpcdec decodes as far as the data holds them (the analyzer counts the packet's frames as lost);
- the SV4 to SV6 streams libmpcdec 1.2.6 refuses (a constant bitrate, intensity stereo, blocks of frames): their header only.

## Encoder and writer detection

The encoder comes from the stream's version fields (below) and an ID3v2 TSSE frame (low); an APEv2 Encoder item, which SV8 files and trailing tags carry, names the writer, with low confidence, and so does ffmpeg's muxer version (`musepack.writer-claim-differs` for two that name different software, `musepack.writer-other-format` for software known to write another format).

- **SV8**: mpcenc 1.31.1 and 1.30.1, and mpc2sv8 conversions of mppenc 1.16 streams, with high confidence; mpc2sv8 conversions of other SV7 versions, and another version the encoder info packet names ("mpcenc" and the version), with medium confidence.
  - The source of 1.31.1 was published on December 28, 2026 ([source](https://github.com/DEATH923/musepack); Encspect's test files come from its commit 020348212676d6d7f6992ac1d876c9b4abaffe28). Its minor version is odd, which the SV8 specification gives unstable versions: the packet's "Name" reads "unstable 1.31.1", as libmpcdec and the program's banner have it.
- **SV7**: the header's version byte and, where builds share it, the true gapless flag, Max Level and profile 1. Encodes with mppenc 1.16 and every Rarewares Win32 build confirm each name, with high confidence:

| Version byte | Other fields | Encoder |
|---|---|---|
| 116 | | mppenc 1.16 |
| 115 | profile 1 | mppenc 1.15f to 1.15r |
| 115 | other profile | mppenc 1.15t to 1.15u |
| 114 | | mppenc 1.14 |
| 113 | | mppenc 1.13a to 1.13g |
| 112 | | mppenc 1.12 |
| 111 | profile 1 | mppenc 1.11a |
| 111 | other profile | mppenc 1.11b |
| 110 | | mppenc 1.1 |
| 106 | | mppenc 1.06 |
| 0 | true gapless, profile 1 | mppenc 1.05z1 to 1.06 alpha |
| 0 | true gapless, other profile | mppenc 1.01j to 1.04 |
| 0 | no true gapless, Max Level set, ReplayGain 0 | MP+ 1.7.8 to 1.7.9c (Buschmann) |
| 0 | no true gapless, Max Level 0, ReplayGain 0 | mppenc 0.90f to 1.0 (Klemm) |
| 0 | no true gapless, ReplayGain set | both of the above, medium confidence |

- The builds that write profile 1 are the ones in the rows that name it, and they wrote 1 at every setting tried: the default, `--radio` and `--insane`, where the other builds that took these switches wrote 10, 9 and 12. For mppenc 0.90f to 0.90o and Buschmann's MP+ the generator's call, with the switch before the file names, wrote nothing, so only their default encode is recorded (under Wine their messages point at the argument order). `sv7-encoders.json` records every encode, and a test holds the table to them.
- The profile follows the quality preset, so a setting a user chooses could in principle move a build across the rows. `sv7-profile-sweep.json` (`make_external_musepack_fixtures.py --sv7-profile-sweep-only`; Rarewares' builds under Wine) records the profile of every build of the split rows at all seven presets (`--telephone` to `--braindead`) and, for the builds whose help lists it, at `--quality 0` to `10`: 1.05z1, 1.05z2, 1.06 alpha, 1.11a, 1.13a, 1.13g, 1.15f, 1.15i and 1.15r wrote profile 1 at every one of the 18 settings (`--quality` is in the help of 1.05z1 and later; 1.01j, 1.02 and 1.04 lack it), and 1.01j, 1.02, 1.04, 1.11b, 1.15t and 1.15u never wrote 1 (profiles 7 to 13 at the presets, 5 to 15 at `--quality`). A test (`Sv7ProfileRowsHoldAtEveryQualitySetting`) holds the table to the sweep. The expert switches that each build's help lists (`--nmt 12`, `--tmn 28`, `--pns 0.25`, `--ms 0` and `2`, `--bw 16000`, `--ans 0`, `--cvd 0`, `--minSMR 5`, `--shortthr 2`, `--xlevel`) were swept at their default preset too, with the same result: the profile 1 builds wrote 1, the others a profile of their preset (5 to 15, never 1). 1.01j and 1.02 print no help that lists switches, so they were swept at the presets only. The encoders were run on one 44.1 kHz stereo signal.
- ReplayGain tools also fill Max Level, so it separates Buschmann's builds from Klemm's only where the ReplayGain fields are 0.
- A range admits the untested builds between its ends. Builds outside the tested ones that share the fields, such as Buschmann's 1.7.0 to 1.7.7, would be named as the tested ones.
- An SV7 version byte above 116 is named as libmpcdec names it, "stable 0.0.0" (its branch for the later versions, with the bits above the byte, all 0); no encoder writes such a byte, so the encoder is reported with low confidence.
- A tag's claim agrees with the stream's own evidence where both name Musepack software (mpcenc, mppenc, mpc2sv8, mpcgain, "MP+" or Musepack); it does not tell versions apart, so "mppenc 1.15u" on an mppenc 1.16 stream counts as agreeing.
- SV4 to SV6 headers have no encoder field.

## Articles

- **Articles:** `musepack-subband-coding`, `musepack-frame-coding`, `musepack-sv4-to-sv6`, `musepack-sv7-stream`, `musepack-sv8-packets`, `noise-substitution`, `coded-bandwidth`.
- **Shared with other formats:** `lossy-decoding`, `withheld-samples`, `mid-side-stereo`, `intensity-stereo`, `replaygain`, `gapless-playback`, `encoder-detection`, `bitrate-modes`, `crc`, `ape-tag`.
