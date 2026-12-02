# MPEG audio

MP1, MP2 and MP3 (MPEG-1, MPEG-2 and MPEG-2.5, Layers I to III).

## What is read

- **Frames:** sync and resync, every header field, free format and the CRC-16.
- **Free format:** the frame length is the distance to the next matching header, and each audio frame shows the bitrate its length gives:
  - The header's **Bitrate** stays "free", the value the header holds.
  - A **Computed Bitrate** node under the frame (not under the header, since it is no header field) shows the frame's bytes, padding included, times 8, over the duration of its samples, in kbps to two decimals (`399.96 kbps`: 1306 bytes at 44100 Hz and 1152 samples). The JSON report holds the unrounded value; the text report and GUI show two decimals.
  - It is the value of the stream's "Bitrate" series at that frame, from the same function. Frames with a fixed bitrate have no such node, and neither has a truncated frame, whose length is not the frame's.
- **Layer III:** the side information of every granule and the bit reservoir. Each frame's bytes are split into its own main data, other frames' main data and ancillary data. The scalefactors and the Huffman-coded values of every complete frame are decoded in every analysis (see "Layer III entropy pass").
- **Layer II:** the bit allocation, scfsi and scalefactors, and the MPEG-2 multichannel extension in the ancillary data.
  - **Dynamic crosstalk:** a channel that dynamic crosstalk leaves out and whose mode names no source copies the base channel on its own side, as ISO/IEC 13818-3 2.5.2.15 says: a left or left surround channel the left one, a right or right surround channel the right one, and a center or surround channel the one `dyn_cross_LR` names. The multichannel CRC checks it, since the number of scfsi fields it covers depends on which base channel a copy took its allocation from.
  - **The reference software's reading:** the ISO reference software was observed to let `dyn_cross_LR` name the source of every copy in 3/1 and 2/2, which the text does not say. A frame is read by the text first; where its multichannel CRC fails and the software's reading holds it, the frame is read that way and a warning (`mpeg-audio.multichannel-reference-software-reading`) says so.
- **VBR headers:** Xing, Info, LAME and VBRI. The LAME tag's CRC and its music CRC are verified.
- **mp3PRO and MP3 Surround:** detected from the signature their encoders put into the ancillary data of every frame.
- **Fraunhofer's Original File Length block.**

### Frames and sync

- **Sync:** a header starts a stream only where one of these holds:
  - two more frames of the same version, layer and sample rate follow at the positions its length predicts;
  - its one or two frames end exactly at the end of the data, and each passes the structural checks: in Layers I and II the audio data fits the frame and uses no forbidden bit allocation; in Layer III the side information fits, passes the side-information checks below, and holds no more main data than the frame and its main_data_begin.
  - So a file of one or two frames still parses, and a single 4-byte match in other data is not taken for audio.
- **Leading junk:** the first frame is searched within 1 MiB after any leading zero bytes, which are common padding and cheap to skip.
- **A VBR header frame with junk after it:** the one exception to the chain rule, decided by the lead (2026-11-27). A file can have a header frame (Xing, Info, VBRI) at the start of the audio with bytes that are not audio between it and the first audio frame (a private sample, "Invalid data after tag": a VBRI frame, about 100 bytes of garbage, then the audio).
  - The header frame is accepted without a chain after it when all of these hold:
    - it is a Layer III frame at the start of an MPEG Audio region, that is after any tags and zero bytes (a header frame after a tag in mid-file is not at the start of the audio, and stays lost sync);
    - its signature is at the offset its version and channel mode give and its side information is zero (`VbrHeader.TryRead`);
    - its fields are plausible: Xing and Info have at least one flag, no flag beyond the four defined, and either no frame count or one that is not zero; VBRI has version 1, TOC entries of 1 to 4 bytes and a frame count that is not zero;
    - the whole frame is in the data, and a chain of audio frames of the same version, layer and sample rate starts after it.
  - Everything between the frame's end and where that chain starts is the gap, whatever its first bytes are (junk that starts with a copy of a frame header is junk, not a cut frame). It is reported as `mpeg-audio.junk-after-vbr-header-frame` (a warning, naming the header's type and where the next frame starts), not as leading junk, which says "before the first frame".
  - A LAME tag's music CRC covers the file's bytes, so it is not verified over such a gap (`mpeg-audio.music-crc-not-verified`); main data that reaches back into the header frame is `mpeg-audio.main-data-in-vbr-header-frame`, which is tested before `mpeg-audio.reservoir-across-gap`.
  - Anything else stays junk: a header with the signature bytes and implausible fields (`xing-implausible-junk`), a header frame of another stream than the audio after it (`xing-other-stream-after`), a header frame after other junk (`xing-after-junk`), or a header frame with no audio after it.
  - Fixtures, in `mpeg-audio/vbr`: `xing-junk-after`, `info-junk-after`, `vbri-junk-after`, `xing-junk-starts-with-header`, `main-data-in-header-frame-after-junk`, and the negative ones named above.
- **Gaps:** everything between frames that is not a frame is a gap: junk before the first frame, lost sync between frames, data after the last one.
  - Zero bytes between frames are junk like any other bytes and break the chain, decided by the lead (2026-12-01). A file whose frames each have a zero byte after them is not recognized where no three frames follow each other directly; where such chains exist, each run of zero bytes between them is a gap of lost sync (`mpeg-audio.sync-lost`). Fixtures: `zero-bytes-after-every-frame`, `zero-bytes-between-chains`.
  - As black boxes on a file with runs of 1 or 2 zero bytes between 153 of its 230 pairs of neighboring frames (128 kbit/s, 44.1 kHz): mpg123 1.32.5 resyncs at each run and plays all 231 frames, with an output that differs from the clean decode (the file without the zero bytes) in 229 of 231 frames, while ffmpeg 6.1.1 detects the format only "with low score" and reports "Invalid data found when processing input" once, as it does for the same file without the zero bytes, with an output equal to the clean decode.
- **Regions:** each stretch of data between tags is one "MPEG Audio" region. Findings of one kind are reported once per stream, with a count.
- **Once in sync,** a frame is taken on its header only while a frame follows it.
  - Where none does, a stream that starts inside the frame, after its header and CRC, cuts it short there. It is reported as a frame that was cut or whose header is damaged, so the next frame is not swallowed and the damage is located.
  - A free-format stream may instead have changed its frame length.
- **Stream changes** are reported both where frames of two streams touch and where sync is found again after a gap.
- **Free format:**
  - A frame too short for the header, CRC and side information or bit allocation is no frame, so data with a header every few bytes does not sync.
  - A free-format stream whose frame length changes breaks the fixed bitrate ISO/IEC 11172-3 requires: a warning.
  - Parsing asks no more of a free-format chain than of any other: a stream that starts at a chain of frames is read, protected or not.
- **Layer II CRC:** it covers the bit allocation and scfsi, so its length follows from the allocation tables.
- **MPEG 2.5** extends only Layer III, so Layer I or II frames at its rates are a warning; decoders play them.

### Layer I audio data

- Bit allocation per subband and channel (one above the joint stereo bound), the scalefactors, the length of the samples and the ancillary data after them (ISO/IEC 11172-3 2.4.1.5 and 2.4.2.5).
- Warnings:
  - the forbidden allocation 15: libmad rejects the frame, mpg123 reads 16-bit samples, as the report does;
  - scalefactor index 63;
  - audio data longer than the frame.

### Layer III side information

- **Fields:** per granule and channel part2_3_length, big_values, global_gain, scalefac_compress, block type and mixed-block flag, table selects, region counts, subblock_gain, preflag, scalefac_scale and count1table_select; scfsi per channel; mid/side and intensity stereo per frame.
- **Reservoir fill:** the free bytes after the previous frame's main data, up to what main_data_begin can reach (511 bytes in MPEG-1, 255 in MPEG-2 and 2.5).
- **The bit reservoir split:** each frame's bytes after the side information are split by owner, so every byte is accounted for:
  - its own main data;
  - main data of later frames ("Bit Reservoir");
  - ancillary data no frame uses.
- **Main data runs** through the data of consecutive frames of one stream, skipping headers and side information, and continue across junk and tags between frames.
  - A stream change, including a switch to or from free format, starts with an empty reservoir.
  - Reported: main data that begins before the stream (a cut file), overlaps the previous frame's (missing frames), reaches back across a gap (decoders disagree there) or does not fit the frame.
- **A Xing, Info or VBRI header frame** stays in the reservoir as a frame without main data, as minimp3 and mp3guessenc keep it.
  - mpg123 and ffmpeg skip it, so main data that begins in it is a warning, as after `ffmpeg -ss -c copy`. The header frame's unused bytes show which frame's main data they hold.
  - The header frame does not count as the stream's first frame, so main data that reaches back past it begins before the stream.
- **Side-information checks:** big_values above 288, the reserved block type, Huffman tables 4 and 14, scalefactors longer than part2_3_length, scfsi on a channel with short blocks, and mid/side or intensity stereo with different block types in the two channels. libmad rejects the last two.
- **The decoder buffer** (ISO/IEC 11172-3 2.4.3.4.4): the text sets a buffer of 7,680 bits, the length of a frame at the highest bitrate (bitrate_index 14, 320 kbps) at 48 kHz, and says that main_data_begin is always 0 at bitrate_index 14. For the lower sampling frequencies it says only that the buffer "should be constrained" so that the same physical buffer size is sufficient.
  - **The check:** main_data_begin plus the frame's length may not exceed the length of a frame at bitrate_index 14 at the stream's own sample rate (960 bytes at 48 kHz, 1,044 at 44.1 kHz, 1,440 at 32 kHz), and main_data_begin is 0 at 320 kbps. The text's "should" for the lower sampling frequencies is read as scaling with the sample rate (the lead's decision, 2026-11-14). At 48 kHz this is the text's rule. At 44.1 and 32 kHz it is looser than a literal 960 bytes, which 26 of the 210 MPEG-1 Layer III fixtures at those rates would break (among them the encodes of LAME 3.90's constant bitrate presets fm, hifi, cd and studio); the text says "should", and encoders and decoders go beyond it.
  - **MPEG-2 and 2.5 are not checked:** ISO/IEC 13818-3 states no buffer rule. Its 2.4.3.2 (Layer III at the lower sampling frequencies) changes the frame length constants, the intensity stereo rule and the scalefactor decoding and takes the rest from 11172-3 2.4.3.4, whose rule is set in MPEG-1 terms (bitrate_index 14 is 320 kbps). LAME's `--strictly-enforce-ISO` applies it to MPEG-2 with its top bitrate of 160 kbps; the text does not say so, so there is no finding and no fixture for it.
  - Breaking it is a warning, which says that encoders such as LAME exceed the limit and that decoders accept it; Encspect's LAME test files show it, in CBR streams too, in releases from 3.20 to 4.0.

### Layer II audio data and multichannel

- **Bit allocation** per subband and channel from the allocation tables: ISO/IEC 11172-3 Tables B.2a to B.2d (2.4.3.3.1 selects among them), and Table B.1 of ISO/IEC 13818-3 (2.4.3.1) for the lower sampling rates.
  - Free format takes Table B.2a at 48 kHz and B.2b at the other rates, as their captions say and libmad reads it; mpg123 takes B.2a at every rate.
  - Also read: scfsi and scalefactors, the length of the sample data and where the ancillary data starts. The same tables let Layer II CRCs be verified.
- **Warnings:**
  - audio data longer than the frame, also where the allocation, scfsi or scalefactors already run past it; the CRC is still verified wherever the allocation and scfsi it covers fit;
  - scalefactor index 63, which Table B.1 of ISO/IEC 11172-3 leaves undefined, although TwoLAME writes it and ffmpeg, mpg123 and libmad decode it.
- **The MPEG-2 multichannel extension** (ISO/IEC 13818-3 2.5) rides in the ancillary data of an MPEG-1 Layer II frame, so the stereo base stays playable.
  - Read: the multichannel header (center, surround and LFE channels, audio mix, dematrix procedure, multilingual channels with their layer and sampling rate, whether an extension bitstream exists), the channel configuration such as 3/2 plus LFE, its CRC, and how many bytes the multichannel data takes.
  - The frame header has no flag for it, so it is detected by structure and consistency across frames, like a tag, never by a single match.
  - A file carries it once the multichannel CRC holds in at least two frames and in at least half of the frames whose multichannel side information fits the frame. Random ancillary data passes the 16-bit CRC about once in 65,536 frames, so a long recording passes it a few times by chance; mp3guessenc likewise wants a share of the stream.
  - Then each frame whose CRC fails is reported, and so is the reserved center value, which is read as no center.
  - An `n_ad_bytes` that declares more ancillary data than the frame holds after the multichannel header and CRC is a warning; the multichannel data of such a frame ends after its CRC.
  - **Forbidden and unassigned values:** a frame whose multichannel CRC holds and whose side information has a value that ISO/IEC 13818-3 forbids or leaves unassigned is a warning (`mpeg-audio.multichannel-value-forbidden`, counted, naming the first value). The cases:
    - a `dyn_cross_mode` outside the configuration's modes (15 in 3/2, 5 to 7 in 3/1 and 2/2; 2.5.2.15);
    - a `tc_allocation` that the tables of 2.5.2.15 leave unassigned (6 and 7 in 3/1, 5 in 3/1 unless `dematrix_procedure` is 2, 3 in 3/0, 3/0 + 2/0 and 2/1), a nonzero one with `dematrix_procedure` 3 (which implies 0), or one that takes the center out of the additional transmission channels in phantom center coding (3/2 keeps it with 0, 3, 4 and 5, 3/1 with 0, 3 and 4; the text limits 3/0 and 3/0 + 2/0 to 0 as well, but the conformance stream test04, in 3/0 with phantom center coding, uses 2, so the analyzer does not check those two);
    - a scalefactor index of 63 in the multichannel data or the LFE channel, which Table B.1 of ISO/IEC 11172-3 does not define.
    - Not among them: an `lfe_allocation` of 15, which the table of `lfe_allocation` in 13818-3 gives 16 bits a sample and 65,535 levels (Layer I forbids its allocation 15, but the LFE has its own table), and which the conformance streams test01 and test17 use.
  - **What the decoder does with them:** it reads on and never rejects the frame. A forbidden `dyn_cross_mode` copies the base channels (3/1 and 2/2 modes 5 to 7) or leaves the three channels silent (3/2 mode 15), an unassigned `tc_allocation` is read as no dematrixing, `dematrix_procedure` 3 ignores `tc_allocation`, and a phantom center allocation that leaves the center out is decoded as it says.
- **Channels with the extension:** the stream's channels follow the extension where the file carries it and every frame whose multichannel CRC holds, or whose side information continues in the extension bitstream, states the same speakers.
  - The order: left and right from the base, then the center (phantom coded or not), the mono surround as the back center, the surround pair as the back pair or a second stereo program's two discrete channels, then the LFE. This is the order of mctoolamed's output channels.
  - 3/2 + LFE is 5.1 in six channels; multilingual channels are counted apart.
  - A possible, unverified extension keeps the stereo base, and so does a stream whose configuration changes, with an info finding.
  - The conformance manifest records each stream's channels and layout, and mctoolamed's channel files and multilingual channels confirm them.
- **The extension bitstream:** where one exists, the multichannel data continues in it, after the base frame's bits minus `n_ad_bytes` of MPEG-1 ancillary data at its end.
  - It is a separate file, so frames whose multichannel side information does not fit the base frame are reported as continuing there, with their CRC not verified.
  - Where no frame's side information fits, no CRC can confirm the extension. If nine in ten candidate frames carry the same multichannel header and continue in an extension bitstream, it is reported as a possible, unverified extension.
- Layers I and III can carry the extension too; the ISO conformance set has one stream of each (tests 22 and 23). They are not read yet.

### Xing, Info and VBRI headers

- **Xing and Info:** flags, frame and byte counts, the seek table, quality.
  - Read only in Layer III, where the side information would end without a CRC (36, 21 or 13 bytes into the frame, as LAME writes them even into a protected frame).
  - Read only when every byte between the frame header, or its CRC, and the header is zero, as mpg123 requires, so audio data that happens to contain "Xing" is not taken for one.
  - A header that does not fit its frame and a TOC that decreases are warnings.
  - The frame decodes as silence in decoders that do not skip it, so it stays in the bit reservoir as a frame without main data (see the bit reservoir above).
- **The LAME extension** is read only after an encoder string that starts `LAME`, `L` and a version (`L3.99a12`), or ffmpeg's `Lavc` or `Lavf`, as mp3guessenc and ffmpeg require. Other text there is shown as a string and names nothing.
  - **Quality** (the Xing header's field): the numbers in Encspect's test files rise with the quality asked for. LAME 3.100's -V0 holds 100 and -V2 80 (80 also in 3.98 beta to 4.0), its MPEG-2 file (-V3) 90 and its MPEG-2.5 file (-V5) 80, so the value is not a function of the -V level alone. The standard preset holds 77 in LAME 3.94 beta to 3.98 and 78 in 3.90 to 3.93. LAME 3.95 and later write 57 in constant and average bitrate streams (3.90 and 3.91 write other values). Helix writes 60, ffmpeg 0 and the one iTunes file 6. The analyzer uses the value only to name old LAME presets.
  - **Info or Xing:** the same LAME files carry "Info" in constant bitrate and "Xing" in average bitrate and variable bitrate streams.
  - **ReplayGain and peak:** LAME 3.100 stores the radio gain by default and the peak only with `--replaygain-accurate` ("find the peak sample" in its help; `external-lame-v0-replaygain`), so the peak reads Unknown in the other test files. The audiophile gain reads Not set in every LAME-written test file; only hand-built fixtures set it.
  - **Fields a writer leaves zero:** ffmpeg (`Lavc`, `Lavf`) writes zero bytes for the VBR method, lowpass, flags, stereo mode and source sample rate, which the report shows as the values zero means (Stereo Mode "Mono", Source Sample Rate "32 kHz or lower") even for a 44.1 kHz joint stereo file. Helix writes stereo mode 7, shown as Undefined.
  - Fields: encoder string, tag revision, VBR method, lowpass, peak, ReplayGain fields, encoding flags, ATH type, minimum or ABR bitrate, delay and padding, noise shaping, stereo mode, source sample rate, MP3 gain (a sign bit and seven bits of steps of global_gain, 2^(1/4) in amplitude, 1.505 dB each, shown to one decimal), preset, music length (0 means not set, an info), tag CRC and music CRC.
  - Both CRCs are CRC-16 with polynomial 0x8005 and reflected bits, initial value 0, which is not the MPEG frame CRC (initial value 0xFFFF, most significant bit first). Every LAME 3.90 to 4.0 tag in Encspect's test files passes both.
  - The tag CRC covers the frame's bytes before it; the music CRC the bytes after the frame up to the music length, which counts from the start of the frame. Both are verified.
- **A failing tag CRC or music CRC** is a warning, also where the encoder is to blame: the field breaks the tag's specification and readers act on it. Two such causes get a finding of their own that names them:
  - ffmpeg writes the tag CRC over the frame's first 190 bytes wherever the tag starts, which is only correct for MPEG-1 stereo, so LAME and ffmpeg itself reject it and ignore the tag's encoder string and ReplayGain;
  - in a file that continues a `--nogap` sequence, LAME continues the previous file's music CRC, so it cannot confirm that the audio is unchanged, and an edit such as MP3Gain's would look no different.
  - Otherwise a failing music CRC means the audio changed after encoding.
- **Music length:** one shorter than the tag's own frame leaves the music CRC unverified, with a finding of its own. So does one that runs past the end of the file: an info where the stream is cut short (its own findings report that), a warning where the stream holds every frame its header counts.
- **Old LAME versions:**
  - LAME before 3.90 wrote only a version string, which is reported as such.
  - LAME 3.90 to 3.92 have Dibrom's `--alt-preset` modes and the older `--preset` names but leave the preset field empty, which 3.93 added. Where the VBR method, Xing quality, noise shaping, stereo mode, ATH type, lowpass and (but for VBR) bitrate field are those a preset sets, the report names the preset next to the empty field.
  - The preset settings come from encodes with every preset by 3.90 and 3.92 built from source, and by the Windows builds of 3.91 and of HydrogenAudio's 3.90.3, the 3.90 line it recommended for years, keyed as getID3 keys them.
  - Those two Windows builds write some lowpasses 100 Hz higher (getID3 lists the same for 3.91), and 3.90.3 shapes noise differently in standard and extreme. getID3's other 3.90.3 values, and its medium presets, belong to a modified build and are not used.
  - 3.90.3's version, "LAME3.90.3", does not fit the tag's nine bytes, which hold "LAME3.90."; LAME writes it whole into the padding of the frames, from where the analyzer completes it, as getID3 and mp3guessenc do.
  - LAME before 3.95 computed ReplayGain against 83 dB instead of 89 dB, so a gain it determined itself reads 6 dB lower than a later version's. The report says so next to the value, which it keeps as stored (mpg123 adds the 6 dB).
- **VBRI** (Fraunhofer): version, delay, quality, byte and frame counts and the seek table, 36 bytes into the frame in every mode, after zero side information of the frame's own length (17 bytes in MPEG-2 stereo, 32 in MPEG-1 stereo, up to the header at byte 36); the bytes between the side information and the header are not required to be zero, and Nero's mp3PRO plug-in sets three of them in the one file of Encspect's test files that has them. Warnings: a version other than 1, which ffmpeg ignores, and a seek table entry size outside 1 to 4 bytes, which leaves the table unread.
- **A VBR header in the middle of a stream,** after any earlier frame of it, across gaps and tags, is a warning: files were probably joined, so the first header's counts and TOC cover only part of the stream, and players that only look at the first frame play the second as a frame of silence.

### Layer III entropy pass

- **What is read:** the scalefactors of each granule and channel (with scfsi, and the MPEG-2 partitions of intensity stereo), and the Huffman-coded values of the big-values and count1 regions with the tables of ISO/IEC 11172-3 Annex B. The tables, the scalefactor band widths and the polyphase window come from minimp3 as format data (`scripts/fixtures/mpeg_tables.py`, `--check` in CI), which names each table's source ([development.md](../development.md#mpeg-audio-decoding)).
- **In every analysis:** the walk runs while the frames are read, with or without a decoder, because it gives Coded Bandwidth. It needs a frame's main data, which `BitReservoir` places: the bytes of the frame's own data and those of earlier frames it reaches back to. A frame whose main data are not available (`mpeg-audio.main-data-before-stream`, `mpeg-audio.main-data-overlap`, `mpeg-audio.main-data-in-vbr-header-frame`, `mpeg-audio.main-data-overflow`) is not walked and has no coded bandwidth.
- **What it finds:** a granule whose Huffman-coded values run past its part2_3_length, which no stuffing explains, is one warning, `mpeg-audio.huffman-overrun`, with a count; the frame is still decoded. Side information that breaks (more than 288 big_values pairs, the reserved block type, part2_3_length beyond the data) makes the frame unreadable: a decoder is not given it. Values past the end read on into the bytes of the frame that follow its main data (as minimp3's Huffman loop does, which the PCM cross-check follows), and as zeros past the frame's end; the specification defines neither.
- **Layers I and II:** the sample codes are read only where a decoder asks for them, since they give no figure.

## Detection

- Sniffing gives class 90 for a stream start: a valid header followed by two more frames of the same stream, or whose one or two frames end exactly at the end of the data. It reports where the chain starts, its frames (up to 16) and how many of them pass the CRC their header gives (ISO/IEC 11172-3 2.4.1.4).
- A chain with a CRC (protection bit 0) further in than the start of the data is class 30, not 90, when none of its frames has the CRC its header gives: another format's frames can hold such a header at a fixed offset (AC-3's 768-byte frames hold a protected MPEG-2.5 Layer I header of 768 bytes). Chains at the start and unprotected chains are class 90.
- A free-format chain is only a header repeating at one distance, which other formats' data can make too. It is class 90 only when it is credible, and 30 otherwise:
  - its first three frames that fit in the data must be well-formed (audio data or side information that fits the frame, no forbidden Layer I allocation 15);
  - in Layers I and II, one of them must also be protected and have the CRC its header and bit allocation give, as an all-zero frame is valid there.
- A class 30 chain never identifies a file (`SniffResult.WeakClass`; the host drops it from the ranking, see [architecture.md](../architecture.md#classes)). Another format's match wins as before. Where nothing else matches, the file is reported as unrecognized, with the info finding `format.weak-candidate` naming the chain, its offset, its frame count and why it is not trusted (`free format` or `protected, no CRC holds`), so a genuine but damaged stream is still pointed out. A free-format stream without a CRC (Layer I or II) or a protected stream whose CRCs all fail is therefore read as MPEG audio only when the parser is forced (`--as`), which parses it as any other chain.
- Fixtures: `free-format-weak-chain` (random data holding a Layer I free-format header six times, as an installer's binary data can) and `protected-weak-chain` (six protected frames whose CRCs all fail, after 300 bytes of data).

## Statistics

Each MPEG Audio region reports:

- **Units counted:** each audio frame counts the samples its header declares (1,152, 576 or 384). A frame cut by the end of the data or by the next frame counts them too, in Samples and Duration, and they are also reported as Lost Samples (and the stream's `lostSamples`); the frame count, the bitrates and the distribution leave the cut frame out.
- duration, a bitrate summary, and the bitrate distribution with the frame sizes of each bitrate;
  - The free-format entry is named with the average bitrate its frame lengths give, in whole kbps: `free (400 kbps): 21 frames (100.0%)`.
- the counts a VBR header claims against the ones counted, and the gapless sample count;
- the coding statistics mp3guessenc and EncSpot print:
  - frames per channel mode;
  - **Stereo Coding** over all frames: left/right stereo, mid/side stereo, intensity stereo, both tools, dual channel and mono. A joint stereo frame of Layer I or II is intensity stereo above its bound, as its header selects, even where a Layer II bound lies at or above the highest coded subband. EncSpot's mode 0 is the entries left/right stereo, dual channel and mono together; mp3guessenc prints the three tools' counts and the sum of all frames;
  - **Joint Stereo Modes**, the stereo coding of the joint stereo frames of Layer III only, or **Intensity Stereo Bounds**, their intensity stereo bound in Layers I and II, as the band the mode extension selects;
  - **Intensity Stereo Bound** (lowest and highest, in whole hertz): the lowest frequency from which a joint stereo frame codes intensity stereo, as the lower edge of its bound subband (Layers I and II: `bound` × a 64th of the sample rate, where the bound is below the highest coded subband) or, in Layer III, of the lowest band, over the frame's granules, whose right channel carries intensity positions: the bands above the last one in which the right channel has a nonzero pair, whose position is legal (ISO/IEC 11172-3 2.4.3.4.9.3; the rule of minimp3's `L3_stereo_top_band`, taken from the quantized values the walk reads, so a band the right channel codes as zero counts as intensity; in a short block, mixed or not, each of the three windows has its own bound, as ISO/IEC 13818-3 2.4.3.2 (bullet 3) has it, which says it does "like ISO/IEC 11172-3", so for MPEG-1 too; the frame's bound is the lowest edge of the three-window group of bands in which any window first codes intensity stereo). A granule whose right channel is all zero has its bound at 0 Hz, which a frame then states. In MPEG-2 and 2.5 the illegal position is the largest value the band's scalefactor length can code (ISO/IEC 13818-3), which the walk keeps as the decoder does. A frame without such a band, and a Layer III frame the entropy pass did not walk, has none;
    - The host reads the series of the same name by the quantity `SeriesQuantities.IntensityStereoBound` and, with `--measure`, sets its median beside the start of the inter-channel coherence of the decoded audio as figures ([cli.md](../cli.md)).
  - Layer III **Block Usage** (long, start, short, mixed, stop, reserved, granules counted per channel) and global gain per channel;
  - **Block Sizes**, the same granules grouped as EncSpot counts them: long (with start and stop), short, mixed, and the reserved block type apart, which EncSpot counts as long;
  - the mean and largest main_data_begin, and the largest and the mean reservoir fill ("Maximum Reservoir Fill" and "Average Reservoir Fill", the bytes the bit reservoir holds as a frame starts);
  - **Verified Frame Checksums** and, above 0, **Failed Frame Checksums**: the protected frames whose stored CRC-16 equals the one computed over the header bits and the side information or bit allocation it covers (a frame whose covered bytes are cut has none and is in neither count);
  - the share of granules with scalefactor scaling;
  - whether padding, scfsi and scalefactor scaling are used;
  - the ancillary data with its share, data rate and smallest and largest amount per frame;
- **Coded Bandwidth:** the lowest, most common and highest of the frames' coded bandwidths, in whole hertz. It is a bound the coded data states, not a measurement of decoded audio and not the encoder's lowpass setting:
  - Layers I and II: the upper edge of the highest subband with a bit allocation other than 0 in either channel, read from the allocation.
  - Layer III: the upper edge of the highest frequency line that the big-values and count1 regions of a granule and channel code, over the frame's granules and channels, from the entropy pass. The count1 region is read a quadruple of lines at a time, so the edge is known to four lines (153 Hz at 44,100 Hz). A quadruple that does not fit in the 576 lines is not read: a count1 region that begins at an even pair of lines leaves 574 lines, and its last quadruple, which BladeEnc, Fraunhofer's encoders, Gogo, Shine and LAME 3.20 write there in Encspect's test files, adds nothing, so those granules end at line 574 (21,973 Hz at 44,100 Hz), as in libmad, mpg123 and FFmpeg (minimp3 decodes its first two lines). No finding is raised for it: the stream is not damaged, and the writer's last quadruple only carries values beyond the spectrum. A short block has three windows of 192 lines, and a line takes its frequency from the band it lies in. A frame the entropy pass did not walk (its main data are not available, or its side information breaks) has no value.
- **Channel Bit Share** (stereo, joint stereo and dual channel frames of all layers): the lowest, overall and highest share of the first channel in a frame's audio bits.
- **Transmission channel figures** (frames whose multichannel CRC holds): the node "Transmission Channel Coding" with "Dynamic Crosstalk" and "Prediction" (subband groups that use them, and the frames by how many do) and "Bits per Transmission Channel" (the share of T0 to T4 and the LFE); the series "Dynamic Crosstalk Use", "Prediction Use" and "Transmission Channel Bit Share T0" to "LFE".  The predictors and the composite status information are counted for no channel.
- Not covered in other formats: none has transmission channels, crosstalk between them or prediction between channels, so these figures have no counterpart there.
  - Layer III counts part2_3_length of every granule and channel (the scalefactors and the Huffman-coded values), not the header, the side information or the padding.
  - Layers I and II count each channel's allocation, scalefactor selection information (scfsi, Layer II), scalefactors and samples. Above the intensity stereo bound both channels share the allocation and the samples, and those bits count toward neither channel nor the total; the scfsi and the scalefactors stay per channel.
  - The first channel is left in left/right stereo, dual channel and intensity stereo frames and mid in mid/side frames (in a frame with both tools only below the intensity stereo region), so a stream that switches between them mixes the two. The overall share is bit-weighted: the first channel's bits over both channels' bits in all frames.

Streams follow the stream rule shared with ADTS, AC-3 and DTS ([architecture](../architecture.md#stream-changes), "Stream changes"):
- A change of version, layer, sample rate or free format ends the stream and starts another, also where an earlier configuration returns. `mpeg-audio.stream-changed` is one Info finding with the number of changes.
- The file has at most 64 streams. The frames from the change that would start stream 65 on are in no stream and are counted in one warning, `mpeg-audio.streams-limited`.

Each stream, which may span regions, reports its codec, duration, average bitrate and encoder, and for graphs:

- the bitrate and the bit reservoir fill per frame and per second, under the heading "Bit Distribution" (concept `bitDistribution`), each pair one `quantity` ("Bitrate", "Reservoir Fill"; the name, unit and axes of "Reservoir Fill" are WMA's too, see [`docs/development.md`](../development.md#names-of-statistics-and-series), "Names of statistics and series");
- a **declared range** on two series (JSON `declaredRange`, see [`docs/cli.md`](../cli.md)): the per-frame "Bitrate" declares the steps of its version and layer's bitrate table (the 14 nonzero, unreserved entries), none for a free-format stream; "Channel Bit Share" and "Channel Bit Share Over Time" declare 0 to 100;
- the **category series** of the coding, derived at the end from the kept frame records (one code per frame, 4 per Layer III frame of two channels for the block types), with the counts of the tally node each is anchored to, under the same names, and a time index of the seconds:
  - "Channel Modes" (no heading, in "Other");
  - "Stereo Coding", "Joint Stereo Modes" (Layer III) and "Intensity Stereo Bounds" (Layers I and II), under "Stereo Coding";
  - "Scalefactor Scaling" (a flag series, no concept: scalefac_scale of each granule and channel, a fixed layout like "Block Usage", held equal to the share the tally states);
  - the numeric series "Global Gain" (steps, no concept, a quantity of its own, per Layer III frame, the highest global_gain over its granules and channels; a frame without side information has no point) and "Global Gain Over Time" (each second's highest), anchored to the tally of "Global Gain" and sharing the bitrate series' x values where every frame has a value;
  - "Block Usage" (the value of each granule and channel: granule 1 channel 1, granule 1 channel 2, granule 2 channel 1, ..., one granule in MPEG-2 and 2.5; the second channel of a mono frame has no value) and "Block Sizes", its grouping, under "Block Switching".
  - The series of a stream that a tag splits are over the stream, the tally's over each region; `CategorySummaryTests` sums them per group of regions and streams that overlap.
  - A series exists where its tally node does: a file without joint stereo frames has no "Joint Stereo Modes".
- the **numeric series** "Intensity Stereo Bound" (Hz, all layers, concept `stereoCoding`, a quantity of its own on the axis of "Coded Bandwidth" (Hz over the frame offset), per frame only, at the joint stereo frames that have a bound; the name, unit and axis Opus and AAC use for the same concept), "Coded Bandwidth" (Hz, all layers, `codedBandwidth`) and "Channel Bit Share" (percent, stereo, joint stereo and dual channel frames, `bitDistribution`), each per frame and per second ("Coded Bandwidth Over Time" is each second's highest, "Channel Bit Share Over Time" bits over bits of the frames that start in it), anchored to the statistics nodes of the same names. A frame without a value (a mono frame in a stream that changes mode, a frame whose bits are all 0, a Layer I or II frame whose allocation does not fit) has no point, so such a series has its own x values; a mono stream has no share.

- **The tools' own labels** for these figures: mp3guessenc's "stereo mode frame count" is "Joint Stereo Modes" in Layer III, its "size distr" the frame sizes under each bitrate, its "Max reservoir" the largest main_data_begin;
  - EncSpot's "Av.
  - Reservoir" (which it truncates to whole bytes) and "Max.
  - Reservoir" are the mean and largest main_data_begin, and its "Scalefac" the share of granules with scalefactor scaling.

### Counting and the VBR header's claims

- **Which frames:** the Statistics node counts the region's complete audio frames: not a frame holding a VBR header, not a truncated last frame.
- **Bitrate Mode:** variable where the frames use more than one bitrate (free format counts as its own), constant where they use one, unknown for a single frame. A VBR header alone does not make a file variable. The statistic is the same concept as in the other formats, beside MPEG audio's own Bitrate Distribution by exact bitrate; the stream's `isVbr` follows it.
- **Clock:** time runs on a clock of 1/14,112,000 s (ffmpeg's time base for MP3, which every MPEG sample rate divides), so frames of different sample rates add up exactly; figures are rounded half to even.
- **When the coding statistics are counted:** the tallies are counted while the frames are read; the category series add a byte per value, derived at the end from the kept frame records.
- **A VBR header's counts** are compared with the frames and bytes counted from the header to the end of its stream (the next header or a change of version, layer or sample rate, across gaps and tags).
  - A truncated last frame was written whole, so it counts there and in the gapless sample count.
  - Either count holds, since writers differ and a mismatch is a warning. In Encspect's test files the byte count includes the header's own frame in every file whose counts match (LAME 3.90 to 4.0, Helix, ffmpeg and Gogo, and the Fraunhofer files whose counted bytes agree). The frame count leaves it out in those, and counts it in the VBR files of Fraunhofer's encoder (`external-fhg-stereo-vbr`, 22 for 21 counted) and in LAME 3.94 beta 1.
  - Behind a LAME tag the count also sets where the music ends, since the delay and padding count from the frames after the header.
    - LAME 3.94 beta 1 counts the header frame too, so ffmpeg and mpg123, which take the length from the count, play one frame more than was encoded.
    - That is a warning, and the report's own sample count follows the frames.
- **Gapless figures from a LAME tag:** the encoder delay, the padding and the exact sample count, the frames' samples minus both.
  - This is what ffmpeg and mpg123 output with their gapless trimming when the padding covers their own 529-sample decoder delay.
  - Delay and padding longer than the stream are a warning.
- **A header names its own frames:** each header's counts and gapless figures cover the frames from it to the next header or a change of stream, and say so where those are not all of the region's.

## Ancillary data

The rules by which the analyzer finds the ancillary data of each frame, counts it and recognizes the mp3PRO and MP3 Surround signatures. No specification is public for these; the rules give the same results as mp3guessenc 0.27.6, which the MPEG cross-check confirms on the fixtures. They are written as rules, and the code follows them, not mp3guessenc's code. The code is not a clean-room rewrite as a whole: only `Segment()` and the Layer I and II count were rewritten from a description of the rules, and the rest of the scan (adding and closing areas, the skip logic) is Encspect's own earlier code, written with its own position arithmetic.

### Terms

- **Stream:** consecutive Layer III frames with the same MPEG version, sample rate and free-format state.
  - Everything the rules keep (reservoir, first frame, signature, segment count, Original File Length block, audio frames and samples) belongs to one stream, and each stream starts afresh.
  - A stream also ends where R1 closes the scan, and at an embedded tag: the statistics are per region, between tags, and sum the counts of the streams in it (R5); detection (R4) and the block (R3) are reported for each stream.
- **Frame data:** in each frame, the bytes after the header, the CRC if present, and the side information.
- **Reservoir:** the frame data of the stream's frames, joined in file order into one numbered byte sequence that starts at 0 for each stream.
  - A Xing, Info or VBRI header frame adds its frame data to the reservoir but has no main data of its own.
  - A truncated frame adds whatever frame data it has. A frame is truncated when it has fewer bytes than its header gives: the file, an embedded tag or the start of another stream ends it early, or a frame header of its own stream begins inside it.
- **A frame's main data:**
  - It starts main_data_begin bytes before the position where that frame's own frame data begins.
  - Its length is the sum of part2_3_length over its granules and channels, in bits, rounded up to whole bytes.
  - **A pointer that reaches past the free bytes** is reported (`mpeg-audio.main-data-overlap`: main_data_begin is larger than the bytes the frames before leave free) even where the frame's own main data is empty (every granule of part2_3_length 0). The syntax gives main_data_begin as where the main data begin (ISO/IEC 11172-3 2.4.2.7). Withholding a frame whose main_data_begin reaches past the free reservoir, also where its granules read no main data, is Encspect's choice for a frame that breaks the main-data placement of ISO/IEC 11172-3 2.4.3.4; the standard does not require it. In `external-nero-rom-mp3pro-vbr-low.mp3`, 387 frames run back to back from 0x400 to the end of the file (the VBRI header's frame count) and the frame at 0xD134 is the one case: its fourth header byte is 0xFF (mono, mode extension 3, copyright set, emphasis CCITT J.17), where the 385 other audio frames have 0x44 or 0x54 (joint stereo, no copyright, no emphasis); its main_data_begin is 253 bytes (byte 0xFD) against 14 free bytes, its part2_3_length is 0, and the bytes after main_data_begin equal the stereo frames' side information byte for byte. The finding is kept, and the frame and the one after it are withheld (`ONLY_IN_MINIMP3` of `crosscheck_mpeg_pcm.py` pins the span where minimp3 outputs them).
- **First frame:** the stream's first frame that has side information, not counting a VBR header frame.

### R1. Segments

- **What a segment is:** each frame with side information, called P, owns at most one ancillary segment. It runs from the byte after P's main data ends to the byte where the next frame with side information, N, starts its main data.
- **The last frame:** the segment of the last such frame runs to the end of the reservoir.
- **The scan closes** at a stream change or a non-Layer-III frame, and anywhere a frame's side information is missing. The frame before that point keeps the rest of the reservoir as its segment. A new stream starts empty.
- **Skips:**
  - P has no segment if P's main data would start before position 0 or would end past the reservoir as it stands after P.
  - The segment between P and N is skipped if N's main data would start before position 0 or before P's main data ends.
- **An empty segment** (start equal to end) is still a segment.
- **Gaps:** junk between two frames of one stream does not close the scan. The reservoir continues across it without the junk's bytes, so a segment can join bytes from both sides of the gap.

### R2. Signature

- **Start value:** the two signature bytes start as 0xFF, 0xFF.
- **An empty segment** sets both to 0x00.
- **Any other segment** ANDs its byte 0 into signature byte 0 and, if it has at least two bytes, its byte 1 into signature byte 1. R3 gives the exceptions for the first frame's segment.

### R3. Original File Length block, each stream's first frame's segment only

- **mp3PRO** (MPEG-2 or 2.5): the segment is longer than 20 bytes and starts 0xE0 0xBA.
  - The delay is a big-endian 16-bit value at bytes 14-15; the original length is a big-endian 32-bit value at bytes 16-19, in samples.
  - Both count at twice the stream's sample rate.
  - The segment still feeds bytes 0 and 1 to the signature as in R2.
- **Plain MP3 or MP3 Surround** (MPEG-1): the segment is longer than 9 bytes, byte 0 is 0xB4, and byte 1 is 0x04 or 0x08.
  - The delay is a big-endian 16-bit value at bytes 1-2; the length is a big-endian 32-bit value at bytes 3-6, at the stream's rate.
  - Report the delay as stored.
  - **Byte 1 is 0x08 (MP3 Surround):** AND byte 10 into signature byte 0 and byte 11 into signature byte 1, each only where the segment is that long, and do not AND bytes 0 and 1.
  - **Byte 1 is 0x04:** the segment changes the signature not at all.
- **Report as:**
  - the block's file offset;
  - the bytes it spans: 20 for mp3PRO and 7 for MPEG-1, mapped through the reservoir to file positions, as ranges where the bytes are not contiguous in the file (a block that continues into the next frame skips that frame's header and side information);
  - a warning where the delay plus the length exceed the stream's samples, counted at the block's rate.

### R4. Detection

- **The test applies to each stream, and only when** the stream has at least 8 segments and their bytes total more than zero.
- **mp3PRO:** the stream is not MPEG-1, signature byte 0 has all of the bits 0xC0 set, and byte 1 has the bit 0x08 set.
- **MP3 Surround:** the stream is MPEG-1 at 44100 or 48000 Hz, byte 0 has all of the bits 0xCF set, and byte 1 has all of the bits 0x30 set.
- **Report:** the total segment bytes and their data rate over the stream's audio frames.
- **What the extensions are:** mp3PRO keeps spectral band replication data, from which an mp3PRO decoder restores the high frequencies of an MPEG-2 or 2.5 core; MP3 Surround keeps the spatial data that turns an MPEG-1 stereo downmix at 44.1 or 48 kHz back into 5.1 channels. What the extension data holds is not read.
- **In the report:** the region gets an Enhancement node with the ancillary bytes and their data rate, and an info finding says that decoders without support play only the core or the downmix.
- **The block's delay** counts the samples before the audio in a plain decoder's output, the decoder's 529 included, which ffmpeg's output of encoder-written fixtures confirms. mp3guessenc adds 576 for MP3 Surround; the report keeps the stored value.
- **mp3PRO's block** counts at twice the core's sample rate, the rate an mp3PRO decoder outputs: a real encode by Thomson's mp3PRO encoder stores 88,200 samples for two seconds at 44,100 Hz in a 22,050 Hz stream.

### R5. Layer III statistics

- **Total:** the bytes of all segments of all streams of the region, except the segments of truncated frames. The statistics set the total against the bytes and the time of the complete audio frames, which leave a truncated frame out; counting its segment would let the share exceed 100 percent.
- **Smallest and largest:** the smallest and largest of the segments counted in the total that are not empty; 0 when there is none.
- **Kept separately:** the bytes of the last segment, for the BladeEnc trait.

### L1. Layers I and II

- **Which frames count:** each complete audio frame whose audio data, meaning header, CRC, allocation, scfsi, scalefactors and samples as ISO/IEC 11172-3 defines them, fits within the frame.
- **Ancillary bytes of a frame:** take the bits from the end of the audio data to the end of the frame, divided by 8 and rounded down. Then subtract the padding slot when the padding bit is set: 4 bytes in Layer I, 1 in Layer II.
- **Padding is Encspect's convention:** ISO/IEC 11172-3 counts the padding slot inside ancillary_data(), so the per-frame "Ancillary Data" node includes it; leaving it out of these statistics matches the cross-check tool. A padded Layer II frame with 5 bytes after the samples shows 5 bytes in its node and counts 4.
- **Count only results greater than zero.** These go into the same total, smallest and largest as R5.

## Channel layout

Mono, stereo, or the two discrete programs of dual channel. Where the file carries the MPEG-2 multichannel extension, its configuration, such as 3/2 + LFE as 5.1, with multilingual channels counted apart.

## Encoder detection

- **Encoder, from the stream:** the LAME tag, and the version string LAME writes into ancillary data, name the encoder with a confidence level. Without a tag, Shine, Helix, BladeEnc, Fraunhofer's encoders and TwoLAME are recognized from habits their encodes show, with low confidence; M3E's VBR modes name it from the version text after their Xing header (medium).
- **Encoder, from tags:** an ID3v2 TSSE frame, which the ID3v2 specification defines as the used audio encoder and its settings, names the encoder with low confidence; naming the same encoder as low-confidence evidence from the stream, it raises that to medium. A different name is an information finding (`mpeg-audio.encoder-claim-differs`).
- **Writer:** ffmpeg's muxer version ("Lavf60.16.100") in a TSSE frame, in an APEv2 Encoder item and in the LAME tag it writes, to seekable output with the Xing header enabled (the `external-ffmpeg-*` fixtures): a tag laid out as its muxer writes it (an encoder string of `Lavc…` or `Lavf…`, or the CRC over the first 190 bytes) names the writer "FFmpeg" without a version, with low confidence; a bare `Lavf` is what it writes without encoder metadata. Any APEv2 Encoder item is the writer's too. ffmpeg's `Lavc…` encoder ID names the encoder. The writer is shown apart from the encoder; two claims that name different software are an information finding (`mpeg-audio.writer-claim-differs`), and software known to write another format is `mpeg-audio.writer-other-format`.

### Tags and headers that name the encoder

- **A LAME tag** names its encoder: high confidence when its CRC holds, medium when not. A VBRI header names Fraunhofer (high).
- **ffmpeg's LAME tag:** ffmpeg writes a LAME tag into every MP3 it muxes, with the encoder string of the stream it copies (a remux of a LAME file keeps `LAME3.100`) or its own.
  - `Lavc` means libavcodec encoded, which it does only with libmp3lame or libshine. So LAME's version in the ancillary data, or Shine's traits behind it, are medium confidence; other evidence keeps its own; without any, `Lavc` names ffmpeg (medium).
  - `Lavf` marks a remux of a stream whose encoder ffmpeg did not know and names no encoder: the stream's evidence names it as it would alone, with the tag as support.
- **Which frames a header names:** a header names the encoder of the frames it describes, from its frame to the next header or a change of stream.
  - Only a header in a region's first frame names the region's encoder from its tag. Where the region also holds frames it does not describe, or headers that name another encoder, files were joined, and that name is at most medium confidence.
  - A header further on names no more than the frames after it: the stream's other evidence names the region's encoder, which such a header supports where it names the same. Without any, the header names it with low confidence.
- **LAME writes its version twice** (the fixtures of `old_lame_tool.py` and `lame_win_tool.py`):
  - into the tag's nine bytes: `LAME`, major.minor and a marker (`a` alpha, `b` beta, `r` a release with a patch level above 0 that does not fit, a space otherwise; 3.99 alphas wrote `L3.99a12`; 3.100 and later have no room for a marker);
  - whole, into the padding it drains into ancillary data (`3.98 (beta)`, `3.99 (alpha 12)`, `3.99.5`).
  - The report spells the version out (`LAME 3.98 (beta)`, `LAME 3.99 (alpha 12)`, `LAME 3.99.x` for an `r` without a patch level) and keeps the raw text in the tag's node.
  - Where the two agree on major.minor and marker, the name takes the more specific one and lists both as evidence when the ancillary one carries a marker. Where they disagree, the tag's is shown, and a warning says the frames and the tag may come from different encoders.
- **LAME before 3.90 has no LAME tag.** Its VBR modes (`-v`, `--r3mix` from 3.88) write a Xing header with the version ("LAME3.20", "LAME3.88 (beta)") in the nine or more bytes after the header's fields, which names the encoder with medium confidence (checked on 3.20 to 3.89b). 3.80 and later also drain the version into the padding (low confidence alone). CBR streams before 3.80 (checked on 3.20, 3.34, 3.57 and 3.70) carry nothing that names the encoder, and the analyzer names none; mp3guessenc says only "dist10 encoder or other encoder". Those builds also leave a truncated last frame (`mpeg-audio.frame-truncated`).
- **Helix:** the maintained Helix encoder (hmp3 5.2.4) writes a LAME tag whose encoder string is `LAMEH5.24`; it names Helix, not LAME, with the tag's confidence.
  - A fork of it with a lossless re-coding step (A1, below) writes the same tag and string, since it identifies itself as 5.2.4; the analyzer names its files "Helix MP3 Encoder 5.24" like the original's, and cannot tell the two apart from the tag.
- **mp3PRO and MP3 Surround** name the encoder with medium confidence: Fraunhofer's MP3 Surround encoder, or an mp3PRO encoder, since several licensees wrote those (see "Ancillary data").
- **The Original File Length block** names Fraunhofer with medium confidence; a VBRI header still decides the encoder, with high confidence.

### Signatures in the padding

- Encoders fill unused bits with their name and version, a strong hint without tags.
- **LAME** writes `LAME3.100` (possibly cut short to `LAME`) into ancillary data mid-stream and into the padding of the last frame, even when the Info tag is disabled.
  - A version that runs to the end of the ancillary data may be cut short there (`LAME3.10`), so a whole one elsewhere is preferred, and a cut one names only LAME.
  - The string starts wherever the main data ends, at any bit position, and can run on into the next frame's data. So it is searched at every bit offset in the ancillary data the bit reservoir split identifies, joined across frames, not in raw frame bytes.
  - Found alone, it is low confidence: the text can be cut short where the ancillary data ends, so a version read from it can lack a marker (beta, alpha) or a patch level, or be no more than `LAME` (the lead, 2026-11-24).
  - The version may be up to 36 bytes long: 3.87 writes `LAME3.87 (beta 1, Sep 29 2000)`.
- **TwoLAME** writes zeros.
- **Gogo-no-coda** (3.12) fills the bits no frame uses with `GOGO` over and over, found at any bit position as two in a row (low confidence alone). In VBR it writes `GOGO` where its Xing header's quality belongs, which names it with medium confidence and is shown as such instead of a number.
- Which other encoders sign their padding, and how, is established from encoder-written fixtures before it is used.

### Habits of encoders without tags

- **The rule:** an encoder's habits are low-confidence evidence, used only where encodes of known signals with that encoder show them every time and the other encoders available for testing do not, over at least 20 frames.
- **Shine** never uses the bit reservoir, short blocks, scalefactor scaling or ancillary data. Behind ffmpeg's `Lavc` tag, which only libmp3lame and libshine encodes carry, that is medium confidence.
- **Helix** without its tag (5.2.4 and 5.0 r11) sets the copyright and original bits in every frame and uses scfsi and scalefactor scaling.
  - **The A1 fork** (IgorCv2/hmp3, branch `exhaustive-huffman-partition`, commit `e3a5993`, one commit on top of hmp3 5.2.4) re-codes every frame of an MPEG-1 VBR encode after the encoder has decided, with the cheapest Huffman coding and side information of the same quantized values. Observed in Encspect's test files (`external-helix-a1-*`, the 2 second `music` signal at 44.1 kHz stereo, `-V60`; the fork run as a black box with its default and with `HMP3_A1=1`):
    - **Bit streams:** the default A1 file is 20,157 bytes against 20,521 for `external-helix-vbr` (1.8 % smaller) with 11 of 81 frames smaller and none larger; with `HMP3_A1=1` it is 20,235 bytes (9 frames smaller), 0.4 % larger than the default. With `-B64` (CBR) the fork writes the bytes of `external-helix-cbr` (checked 2026-11-23, no fixture); at 22.05 kHz (MPEG-2, no fixture) a trial gave the same bytes with and without A1.
    - **Decoded audio:** FFmpeg 6.1.1 decodes the three A1 files to the same 32-bit floats as `external-helix-vbr`, bit for bit, and so does the analyzer's decoder (the same PCM hash for all four). Until 2026-11-23 the analyzer's did not for the default and `-X0` files (27,136 of 184,320 samples, at most 1.6e-7 of full scale): it rounded the gain and the scalefactor's powers of two one after the other as minimp3 does, so a gain that A1 raised and scalefactors that compensated it gave another float; it now takes one power of two for both (see Decoding). minimp3 and the analyzer agree within the PCM cross-check's bound on every file.
    - **Detection:** with its tag (the default) the files are named "Helix MP3 Encoder 5.24" with high confidence, as the 5.2.4 files are. Encoded with `-X0` (no tag, `external-helix-a1-no-tag-vbr`) the file is named "Helix MP3 Encoder" with low confidence, so the habits above still hold, though narrowly: of its 320 granule channels one uses scalefactor scaling, as in the 5.2.4 VBR file.
    - **Coding:** the choices differ widely from the 5.2.4 file's, as the tallies of the granule side information show: Huffman table 0 is selected 153 times (112), tables 1 and 2 58 and 37 times (5 and 7), tables 13 and 15 2 and 19 times (21 and 108); region 0 counts run up to 15 (up to 6), the count1 table A is chosen in 164 granule channels (104), scfsi `0111` in 39 channels (8), and preflag is set in 4 (1); `0101` and `1000`, which the 5.2.4 file never has, occur. The analyzer reports these as they are coded and uses none of them for detection.
- **Xing's encoder** (tompg 3.0) never switches to short blocks, not even at a tone's onset where every other encoder does, never uses scfsi, and sets the original bit in every frame.
- **BladeEnc** switches to short blocks without scalefactor scaling, codes plain stereo or mono at one bitrate in MPEG-1, sets the copyright or the original bit in every frame (the original bit by default), and from 0.82 on leaves ancillary data at most in its last frame.
  - Checked on every surviving source release from 0.80 to 0.94.2 and the Windows builds of 0.82, 0.90 and 0.91.
  - The flag bits are in the rule because of 8hz-MP3 and Plugger: Encspect's test files of those two encoders, which code like BladeEnc (see below), matched the rule without them and were named BladeEnc. Both encoders write neither bit unless asked to, and BladeEnc's test files all set one.
  - **Two limits of the flag bits:** 8hz-MP3 with `-c -o` and Plugger with `-y -o` set the bits and are named BladeEnc (low; `external-8hz-flags`, `external-plugger-original`), and BladeEnc 0.94.2 with `-copy` alone writes neither bit and is not named (`external-blade-copy`; `-copy` also cleared the original bit in `external-blade-flags`, where `-c` set the copyright bit).
  - 0.80 and 0.81 drain an overflowing bit reservoir into ancillary data mid-stream, as the ISO dist10 encoder does, and mp3guessenc does not name them either.
- **Lookalikes:** where other encoders' test files match the rule that names the encoder, its encoder node carries a second evidence line naming them. `TraitLookalikeTests` evaluates every rule on every fixture of `tests/fixtures/mpeg-audio` whose manifest names the encoder, whatever evidence finally names it, and fails when a fixture newly matches a rule of another encoder. Observed in Encspect's test files:

  | Rule | Other encoders' files that match | Settings |
  | --- | --- | --- |
  | Shine | none | |
  | Helix MP3 Encoder | none | |
  | Xing | Shine 3.1.1 (`external-shine-mpeg2`, `external-shine-silence`; named Shine, since that rule comes first) | `shineenc -q -b 64` at 22.05 kHz (MPEG-2); `-q -b 128` on silence |
  | BladeEnc | 8hz-MP3 0.2b-04J (`external-8hz-flags`); Plugger+ 0.4 (`external-plugger-original`) | `-b 192 -c -o -crc`; `-b 128 -y -o` |
  | Fraunhofer | none (iTunes' and Nero's encoders count as Fraunhofer's) | |
  | TwoLAME or Xing | none (both encoders the rule names) | |

  - The Fraunhofer line counts Fraunhofer's own codecs (mp3sEncoder, acmenc over l3codeca and l3codecp), its licensees' encoders (iTunes 12.13.12.3, Nero Burning ROM 2026's MP3 plug-in) and Windows 10's wrapper over l3codeca as the rule's own files, which the rule is written for.
  - Hand-built fixtures without an encoder in their manifest (`layer3/shine-traits`, `vbr/lame-tag-lavf-remux`) are not counted.
  - The line is a constant per rule and lists encoders and settings, not files: a reader sees that the low-confidence name is not exclusive.
- **Fraunhofer's encoders** use scalefactor scaling and short blocks but never scfsi (MPEG-1 only, since MPEG-2 has no scfsi).
  - Observed in Encspect's test files from the private sample kit (`mpeg-audio/sample-kit`, 14 files; [development](../development.md#sample-kit-fixtures)); the analyzer applies the rules above (this habit, the VBRI header, the mp3PRO signature) and no other:
  - Nero Burning ROM 2026's MP3 plug-in: its 44.1 kHz CBR file is named "Fraunhofer" (low) by the habit; its VBR file by the VBRI header (high), a frame of zero side information in front of the stream; the 8 kHz MPEG-2.5 file is not named. Every file starts with an ID3v2.3 tag of 1,024 bytes whose frames are empty (TALB, TIT2, TPE1, TCON, TCOM, a TXXX "ALBUM ARTIST", a COMM and, at 0xA7, a PRIV, which draws `id3v2.frame-empty`) apart from a track number of 0.
  - Nero's mp3PRO files (MPEG-2, from the plug-in's mp3PRO entries): three are named "mp3PRO encoder" (medium) from the signature; the fourth, a VBR file, carries a VBRI header in an MPEG-2 stereo frame whose side information is zero and whose bytes 21 to 23, after it, are not (`C0 1E E8`), and is named "Fraunhofer" (high) from the header; an earlier check, which wanted zeros up to byte 36, read that frame as audio.
  - iTunes 12.13.12.3's MP3 encoder: the 44.1 kHz files are named "Fraunhofer" (low) by the habit, the VBR one with a Xing header (no VBRI header) whose TOC decreases (`mpeg-audio.xing-toc-decreasing`); the file iTunes resampled to 22.05 kHz mono (MPEG-2) is not named. All three carry an iTunes tag.
  - Windows 10's MP3 ACM wrapper over Fraunhofer's `l3codeca.acm` 1.9: the 44.1 kHz mono file is named (low) by the habit, the 16 kHz MPEG-2 file is not; neither has a tag or a VBR header. Its MPEG-2 audio encoder's Layer II files are not named.
- **Plugger+ 0.4, 8hz-MP3 0.2b and M3E 0.99a** are small Windows encoders of 1998 to 2000, run under Wine (`external-plugger-*`, `external-8hz-*` and `external-m3e-*` in `tests/fixtures/mpeg-audio`, [development](../development.md#encoders)). What their files show, in Encspect's test files (two seconds of the project's `music` signal unless the manifest says otherwise):
  - **Plugger+** (`plugger.exe` and `plugger-pro.exe`) writes no tag and no Info frame, and leaves its copyright and original bits clear unless `-y` and `-o` are given. With `-c` it sets the protection bit and writes a CRC of 0000 in every frame, which fails (`mpeg-audio.crc-mismatch`; libmad reports each failure, and mp3guessenc leaves such frames out and reads no stream). It switches to short blocks once in two seconds of music at 44.1 kHz stereo (`plugger.exe`) and not at all in its 48 kHz file or in `plugger-pro.exe`'s. The analyzer names none of them, except the file with `-y -o` (BladeEnc).
  - **8hz-MP3** codes like BladeEnc: 6 to 14 short-block granules in two seconds of music (the mono file 6), no scalefactor scaling and no scfsi, at one bitrate. It writes neither flag bit by default; with `-c -o` it writes both, though its README says the stream does not carry them, and `-crc` changed nothing. The analyzer names none of its default encodes, and names the one with both bits set BladeEnc; mp3guessenc names them BladeEnc.
  - **M3E** writes no tag in CBR; its VBR modes (`-v 1` and `-v 4`) write a Xing header whose flags name no quality but which holds four bytes and then the text `M3E 0.99a beta (Q:0)` (the same text in both), which names it (medium). In its 44.1 kHz files it uses scfsi and no scalefactor scaling (the 48 kHz file uses both), and it sets neither flag bit, and its files end in a last frame cut short (`mpeg-audio.frame-truncated`); mp3guessenc names its 44.1 kHz stereo files "Lame (old) or m3e" and the 48 kHz file "Helix". At the setting `-v 4` its file has frames that reach back further for main data than the decoder buffer allows (`mpeg-audio.main-data-begin-exceeds-buffer`). Its 48 kHz file (`external-m3e-48k`, the project's `music` signal, `-b 160`) selects Huffman table 4, which ISO/IEC 11172-3 leaves unused, in one short-block granule (`mpeg-audio.huffman-table-undefined`; minimp3 reads the same selection). Its last frame is cut short, and a segment of ancillary data runs from the last complete frame into it: mp3guessenc counts the segment's 36 bytes before the cut, and the analyzer's statistics leave the whole segment out with the truncated frame, so the cross-check holds that one figure of the file to the difference (`guessenc_reads_otherwise` in its manifest) and every other figure to mp3guessenc's. Its encoder refused 22.05 kHz input in a trial (no fixture).
  - **EncSpot's rules** (cross-checked in `crosscheck_mpeg_fixtures.py`) name Plugger's stereo CBR files "Plugger", its mono file, the one with the CRC and the one with `-y -o` "Xing (old)", and 8hz-MP3's encodes, flags included, "Gogo (before 3.0)", and M3E's 44.1 kHz files "Lame (old) or m3e" (the 48 kHz file "Gogo (after 3.0)").
- **Fraunhofer's MP3 ACM codecs** (l3codeca 1.9.0.306, l3codecp 3.3.2.44 and 3.4, through acmenc 0.6 under Wine; `external-fhg-acm*` in `tests/fixtures/mpeg-audio`), in Encspect's test files:
  - The frames are the codec's, the Info frame acmenc's: acmenc wrote one in seven of the eight files (flags 15, quality 0; not in the 16 kHz mono file), whose byte count differs from the bytes after it in every one (by 74 in the 44.1 kHz stereo files; `mpeg-audio.vbr-byte-count-mismatch`) and whose table of contents decreases (`mpeg-audio.xing-toc-decreasing`); the 22.05 kHz file of l3codeca 1.9 also counts one frame too few (`mpeg-audio.vbr-frame-count-mismatch`). Its vendor string is empty unless `--tv` sets it: acmenc's presets write `FIIS1.9` and `FIIS3.3`, and `external-fhg-acm34-vendor` holds `FIIS3.4` that way. It is a front end's claim, not the codec's, and the analyzer does not read it as one.
  - l3codecp 3.3 and 3.4 wrote the same frames for the 44.1 kHz stereo file at 128 kbps (the files differ in five bytes, four in the Info frame). Every file has frames of the nominal length with the padding bit never set, so 44.1 kHz at 128 kbps runs at 127.7 kbps. The professional codecs use scalefactor scaling and short blocks and no scfsi, and set neither flag bit; the advanced codec (1.9) sets the original bit.
  - l3codeca 1.9 encoded only 16, 22.05 and 24 kHz files in the trials (it refused 44.1 and 32 kHz, stereo and mono, at 32 and 56 kbps), so its two test files are MPEG-2.
  - The analyzer names the MPEG-1 files "Fraunhofer" (low) by the habit above and the three MPEG-2 files none; mp3guessenc and EncSpot name all of them "FhG (ACM or producer pro)".
- **TwoLAME and Xing** both write scalefactor index 63 into Layer II, which names them together.
- **Philips' multichannel encoder** (2.5, 1999) is not named either: none of its eighteen test streams uses scalefactor index 63 (`layer2/external-philips-*`).
- **mctoolame** (01a, the ISO software's multichannel encoder) is not named: none of its fourteen test streams uses scalefactor index 63, so the rule above does not apply, and the stream has no tag or text in ancillary data. What its streams do show is the multichannel extension, which the analyzer reads and verifies by its CRC (`layer2/external-mctoolame-*`).
- **mp3guessenc** agrees on every Layer III encode of these encoders. Its rules for encoders that cannot be run here (older releases) are not used, since on encoders that can, it names Shine "Xing" and Helix "Lame".
- **Silence** gives an encoder nothing to decide, so its traits do not show there, and a silent stream may match another encoder's habits.

### Fastencc 1.02

FastEnc v1.02 is built on code leaked from Fraunhofer, so it was run by hand once, with a kit that measured and deleted every file it wrote: none of its files is a fixture, so its stereo behavior and detection traits below rest on that run alone, and the analyzer uses none of them. The intensity position case is held by a crafted fixture of its own.

- **Stereo:** the default speed mode loses the side signal at every bitrate and in every VBR setting: about 8 dB where the side is all there is, 2.3 to 3.2 dB of the level of two independent channels, and a tone in one channel comes out about 8 dB weaker in the other. With `-mq` or `-hq` the side keeps its level, and from 192 kbit/s it codes left/right. FFmpeg 9.1 decodes the same levels as Encspect's decoder at 32 kHz and above.
- **Encoder detection:** VBR files with a VBRI header are named "Fraunhofer" at high confidence; CBR files are mostly unnamed or "Fraunhofer" at low confidence, and mono files are misnamed "BladeEnc", which is to be examined and fixed where crafted files can test it.
- **The largest intensity position:** on identical channels coded as mid/side plus intensity stereo at 22.05 and 11.025 kHz, Fastencc writes the largest intensity position, which ISO/IEC 13818-3 2.4.3.2 makes an illegal position decoded with the mid/side equations, as Encspect's decoder does; FFmpeg 9.1 and mpg123 1.33.7 take it as an ordinary position. The crafted fixture `layer3/intensity-mpeg2-largest-position.mp3` records the case.

### The TSSE frame

- An ID3v2 TSSE frame (TSS in ID3v2.2) is the weakest evidence of the encoder: whatever software writes the tag fills it in. That may be the encoder (LAME's front end writes `LAME 64bits version 3.100 (http://lame.sf.net)`), a later tagger or ffmpeg's muxer, and it is kept when the audio is re-encoded.
- The tag parser hands the text to the host, which passes the claims of every accepted tag, in file order, to the format parser.
- Names match on whole words, so `Flame` does not name LAME nor `Remixing` Xing. A claim never lowers or overrides a LAME tag or VBRI header.
- ffmpeg writes its own version (`Lavf60.16.100`) whatever encoder it used, so that text is a claim of the writer role, also in an APEv2 item or the LAME tag ffmpeg writes: it is shown as the writer "FFmpeg (Lavf60.16.100)", never as evidence of the encoder.
- A claim of the encoder role that names another encoder than the stream points to is an info finding on the tag frame, not a change of encoder.

## Decoding

The decoder (`mpeg-audio`, codec ID of the parser) follows minimp3 (CC0 1.0, `third_party/minimp3`) operation by operation, in single precision, and covers Layers I, II and III of MPEG-1, MPEG-2 and MPEG-2.5, free format included. It runs where a front end asks for the samples (`--measure`, `Output`): the stream stores no checksum over its audio, so decoding alone would compare nothing.

- **The split:** the parser's entropy pass reads every coded bit into the buffers the session lends, per channel and granule: the 576 quantized values, the scalefactors and the intensity stereo positions of Layer III, the sample codes of Layers I and II. The decoder reads the side information again from the frame's bytes and adds requantization, mid/side and intensity stereo, reordering of short blocks, the antialias butterflies, the inverse transforms with overlap and the polyphase synthesis.
- **Output:** planar floats at full scale 1.0, unclipped and undithered, at the stream's sample rate and channel count, untrimmed from the first audio frame. A Xing, Info or VBRI header frame holds no audio and is no position. The powers (x^(4/3), 2^(x/4)) come from `DetMath`; the stages use no fused multiply-add and sum in one fixed order, so the output is the same on every platform.
- **Channels:** a mono frame in a stereo stream goes to both channels and a stereo frame in a mono stream is averaged (decision 13 of the design). A Layer II stream that carries the MPEG-2 multichannel extension decodes to its configuration's channels (see "The multichannel extension" below); one whose extension is in a separate bitstream decodes its stereo base only.
- **Verification:** the frame CRC-16 is declared as a header checksum (it covers no sample): streams that store it read "unknown (frame CRC-16 n of n, no checksum that was compared covers all of the audio)", the others "unknown (the stream stores no checksum)", and a stream with a failed CRC reads "no (frame CRC-16 k of n differ)".
- **Measurements of the stereo files:** the four encoder-written stereo streams have measurement goldens (`external-lame-joint-music`, `external-lame-stereo-music`, `external-lame-forced-ms`, `external-shine-joint`; `.measure.json`, [step 7](../design/spectral-analysis.md#as-built-step-7-second-change)). What the mid and side spectra and the holes read for them is recorded there: LAME 3.100 `-m j` and `-m s` at 128 kbps give a mid and a side cutoff within 43 Hz of each other (16,882 Hz and 16,925 Hz) and holes of 0.0 to 0.4 %; the 0.5 s tone of `-m f` has 27 % holes (the gaps between a tone's partials, not a coder's), and Shine's joint stereo at 160 kbps no cutoff in either spectrum. The golden pins the decoder's output as the measurer sees it; it says nothing about the encoder's choices.
- **Gaps and withheld output:**
  - A frame cut by the end of the data or by the next frame, or whose side information breaks, is not decoded and counts as lost; the frame after it, and the frame after a stretch of junk, start from an empty state.
  - After such a gap the output that depends on the lost state is withheld, not played: 1,056 samples of Layer III (the first granule and 480 of the next, the overlap and the synthesis history) and 480 of Layers I and II (the history), 768 of a multichannel stream (the history and the 9 subband slots the prediction reaches back), reason "after a gap".
  - A Layer III frame whose main data are not available (a track split from a continuous stream, a frame cut by the next, junk that could have held a frame) is withheld whole, reason "main data not available", and the next frame that decodes is withheld like after a gap, also at the start of a stream.
- **Frames whose CRC fails:**
  - The parser flags a protected frame whose CRC-16 differs from the one it computes over the header's last 16 bits and the side information (Layer III) or the allocations and scfsi (Layers I and II); a frame whose covered bytes are not all there is not checked and so not flagged. An unprotected frame has no check.
  - The decoder still decodes and writes the frame, so the decoded PCM, the verification and the findings stay as they are. The measurements leave out the frame and the span after it that a gap would withhold, since the overlap and the synthesis history it left are kept (1,056 samples of Layer III, 480 of Layers I and II, 768 of a multichannel stream), as withheld samples ("checksum failed"), and resume after them as after a gap ([the design](../design/damaged-units.md#as-built-pull-request-4)).
  - A Layer I frame holds 384 samples, so the 480 after it cover the next frame and part of the one after.
  - **Frames in packets:** a container that hands the frames over as packets and checks them (Matroska's Cluster and Segment CRC-32) marks the packets, and a frame is flagged when any of its bytes comes from a marked packet, whether the frame is one packet or lies across several; it then counts as a frame whose CRC fails, protected or not, and its span is the same. A Layer III frame is flagged too when main data it reads through the bit reservoir (back from its data by `main_data_begin`) lie in a marked packet, since the container's check covers those bytes ([the design](../design/damaged-units.md#as-built-pull-request-6)).
  - The multichannel extension's CRC is not counted separately: a frame of a stream that carries the extension in full whose CRC fails is not decoded (below), so it is lost, not withheld.
- **The multichannel extension** (ISO/IEC 13818-3 2.5.3.2, [design](../design/lossy-decoders.md#mpeg-2-multichannel)), where the file carries it and no frame has an extension bitstream:
  - **Channels:** left, right, the center, the surround channels (or a second stereo program's two channels), then the LFE, as the stream's layout says.
  - **Steps:** the additional channels' samples, dynamic crosstalk (a missing channel takes its source's quantized samples with its own scalefactors), prediction from the base channels, dematrixing per subband group by `tc_allocation` and `dematrix_procedure`, de-normalization, and the polyphase filter bank. The −90 degree phase shift and dynamic expansion that 2.5.3.2.1.1 allows after dematrixing are not applied.
  - **LFE:** twelve samples a frame at 1/96 of the sample rate, output at the stream's rate by holding each sample for 96 samples, scaled by 2, which is the requantized scale of ISO/IEC 11172-3 itself: the decoder's other subband samples are half of it, and the LFE skips the filter bank that makes up the difference (ISO's reference output of test01 confirms it). The 125 Hz low-pass the standard recommends for reproduction is not applied.
  - **A frame that cannot be decoded** (the multichannel CRC fails, the data run past the base frame, another configuration) counts as not decoded, and the output after it is withheld like after a gap.
- **Step size of a band:** the decoder takes the gain and the scalefactor of a band together as one power of two of the quarter-step exponent, where minimp3 rounds the gain's power first and then multiplies in the scalefactor's. Two codings of the same step (global_gain raised and the scalefactors lowered, as the Helix A1 re-coding does) therefore decode to the same floats. Against the earlier two-step computation, the decoded PCM of 166 of 476 MPEG fixture streams changed, and of 9 MP3 streams in ASF (7) and WAV (2), by at most 9.7e-7 of full scale (`external-nero-rom-mp3-cbr128`), which moved a few measurement figures that sat at a threshold (the 30 dB hole rule in 5 `.measure.json` goldens, among them `external-lame-forced-ms`: holes 873 to 880); the difference from minimp3 stays far inside the PCM cross-check's bound.
- **Intensity stereo in mixed blocks:**
  - **The rule:** in a block of type short, mixed or not, the bound is found for each window: the last short band of the window in which the right channel has a nonzero pair, or, where the window has none, the last nonzero long band (ISO/IEC 13818-3 2.4.3.2, bullet 3: "individually for each window"; it says the same of 11172-3, so the rule is the same in MPEG-1). The short bands of a window above its bound decode as intensity stereo, and so do the long bands of a mixed block above the highest of the three windows' bounds, since the standards do not give the long lines a bound of their own and 11172-3 2.4.3.4.9.1 defines the zero part in coding order, in which a long band lies only where all three windows are zero above it. The top band, which has no transmitted position, takes the center position or the previous band's of its own window.
  - **Where it differs from minimp3:** minimp3 merges the three windows into one bound when a block has long bands (a mixed block), which makes a window code more bands as left/right than the standard has it. The analyzer follows the standard here; `intensity-mixed-windows.mp3` (MPEG-1) and `intensity-mixed-windows-mpeg2.mp3` are hand-built mixed blocks whose windows end in different bands, and minimp3 differs from the analyzer on them by 0.031 and 0.058 of full scale, where FFmpeg 6.1.1 and madplay 0.15.2b match the analyzer on both (largest differences 2.2e-7 and 4.4e-7) and mpg123 1.32.5 on the MPEG-1 file (4e-8). mpg123 1.32.5 differs on the MPEG-2 file (0.023). Black-box tests (varying single positions and left-channel bands of variants of the file; no source read) show that it ignores the transmitted intensity position of short band 11 in windows 1 and 2 of an MPEG-2 mixed block (the last two of the 33 transmitted positions) and decodes those bands at position 0, with the same value 0 to 7 in that position giving bit-identical output; with all positions 0, with intensity only in the long part or in window 0, the output matches, and so it does in the MPEG-1 file and in a pure short block of MPEG-2. The position is legal here (slen 3, values 0 to 6), so this is not the illegal-position difference listed for the FHG MPEG-2 files. The analyzer, FFmpeg and madplay apply the transmitted position, as 13818-3 2.4.3.2 has the right channel's scalefactors carry it. A scratch build of minimp3 with the rule above is bit-identical to the analyzer on both files.
  - **Existing fixtures:** none of the committed fixtures changed: no encoder-written fixture has a mixed block, and the hand-built `side-info-mpeg2-intensity` has mixed blocks with intensity stereo but a zero right channel.
  - **Not covered:** the fixtures code no left-channel lines in the top band, so the per-window position of the top band (which neither standard defines; the other decoders copy band 11's position, as listed for the FHG MPEG-2 files) is not pinned by them; and MPEG-2.5 at 8 kHz, whose first short band straddles the switch point and whose mixed row carries the remainder as long-band entries, is not covered by any fixture.
- **A count1 quadruple that crosses part2_3_length:**
  - **The rule:** the Huffman data of a granule and channel end at its part2_3_length (ISO/IEC 11172-3 2.4.2.7), and the count1 region ends there too (11172-3 2.4.3.4.6). A quadruple whose code word and sign bits do not all lie inside is dropped: its lines are zero, and the walk's coded bandwidth stops before it. The standards say nothing of such a quadruple; this is Encspect's choice. The outputs of FFmpeg 6.1.1 and libmad (madplay 0.15.2b) on the fixture below show the same; their sources were not read, so no general rule of theirs is claimed.
  - **Where it differs:** minimp3 (CC0 source) checks the end of the code word only and reads the sign bits from beyond the granule. mpg123 1.32.5's output on the fixture matches a scratch build of minimp3 that keeps the values whose sign bit lies inside (here one of three); FFmpeg's output matches one that drops the quadruple.
  - **Fixture:** `layer3/derived-nero-rom-mp3pro-cbr64-count1-signs-past-part2-3-length.mp3` is Nero's mp3PRO 64 kbps file with the part2_3_length of one channel raised by 96 bits so that its ancillary data are read as count1 quadruples (`make_layer3_derived_fixtures.py`); the cross-check lists minimp3's difference there (`MINIMP3_RANGES`). No other committed fixture has such a quadruple (a scratch build of minimp3 with the rule gives identical output on all of them).
- **Accuracy:** the output agrees with minimp3's float output and with FFmpeg's float decoders within the bounds of [development.md](../development.md#mpeg-audio-decoding); neither is claimed bit-exact.
- **Cost:** 4,096 work units are allowed per byte of the file. A frame charges 22 units per sample of each channel plus the stages (Layer III 41, Layers I and II 29, and 8 more in a multichannel stream).

## Packets from containers

MP4 (one sample per frame or several), Matroska (`A_MPEG/L1`, `L2`, `L3`, also with its headers stripped), ASF (format tags 0x0050 and 0x0055) and WAV (the payloads of IEC 61937 bursts) hand the stream over as packets, each the bytes of the file it came from. The parser reads them as the same bytes in a file, in one pass and then again for the figures and the decoder, so it keeps only their file ranges (`PacketImage`) and reads the bytes again from the container's reader (`CodecConfiguration.Source`; for IEC 61937 with the pairs of bytes swapped back): its memory does not grow with the stream, and `MemoryTests` holds what it keeps of a long track to what an MP3 file of the same frames costs plus the ranges.

- **Stretches:** packets that follow one another in the file are one stretch; the bytes between stretches (the other tracks' chunks, a Matroska block's header, a burst's preamble and stuffing) belong to the container. A search for sync skips them, the frame after a stretch's end is the one at the next stretch's start, and no gap, junk or lost-sync finding comes of them.
- **Continuity:** the bit reservoir (`main_data_begin`) runs on across stretches, as the frames run on; so does the music CRC of a LAME tag, over the stream's bytes (`MusicLength` counts bytes of the stream, not of the file). The last bytes of a stretch that cannot hold a frame header (the padding word of an IEC 61937 burst of an odd frame length) are not a frame.
- **Nodes:** the stream node and the figures that span it (statistics, encoder, writer) have the stretches as their ranges; frames lie inside one stretch each.
- **Pieces and put-back bytes:** a packet that is not one run of the file is laid out in the image in one run, its pieces one after another (the fragments of an ASF media object across packets, or the bytes a Matroska header stripping took out in front of the block's own, which are read again from the ContentCompSettings they are stored in). The image's offsets are then not the file's: each segment of the image knows where it is in the file (`ImageMap`), and every node, finding, series point and decoder frame is placed through it, with `Ranges` where its bytes are in several runs of the file (a frame of a stripped track has the settings and the block's rest). The stream's own nodes that span all its frames (the region, its statistics, its encoder and writer) are placed as one extent from the first byte to the last without `Ranges`, as a Matroska track's Frames node is, since a list of a range for every frame on each of dozens of nodes would cost memory for every frame. A message that quotes an offset quotes the file offset of the first byte (for a frame with stripped bytes put back, a byte of the ContentCompSettings, where the frame's node starts too); AC-3 and DTS do the same through their pieces. A frame can cross the pieces of one packet, and no frame crosses the gap between two packets that are not adjacent in the file.
- **Word order of IEC 61937:** the pairs of bytes are swapped relative to the first packet's offset in the file, not to the file's start: the 16-bit words of a payload are aligned to the data chunk, which can start at an odd offset (a one-byte chunk before it without its pad byte, `wav.pad-byte-missing`; `built-iec61937-mp3-odd-data-offset`).
- **Not read:** packets that are not bytes of the file (a compressed block, a frame of which the container hands over opaque bytes, or a packet that lies before the one it follows), which are `mpeg-audio.packets-not-analyzed`. Packets in which no frame header with a chain of frames after it is found give `mpeg-audio.packets-no-frame` (a warning), so that a track or burst chain that is no MPEG audio is not left without a word.
- **Fixtures:** `mpeg-audio-header-stripped.mka` (hand-built from the frames of `external-ffmpeg-cbr.mp3`, with `mpeg-audio-frames.mka` as the control it decodes equal to: `MatroskaStrippingTests`), the ASF file `mpeg-audio-object-fragmented.asf` (a frame split over two packets, read whole), `mp3-two-chunks-gap.mp4` (hand-built), `external-ffmpeg-mp3-two-tracks-in-mp4.mp4` (ffmpeg's muxer interleaving two tracks, `make_external_mpeg_in_mp4_fixtures.py`), the Matroska files `external-ffmpeg-mp2.mka`, `external-ffmpeg-mp3.mka` and `external-mkvmerge-mp3.mka`, the three `external-iec61937-mp*.wav` files (ffmpeg's spdif muxer) and `built-iec61937-mp3-odd-data-offset.wav` (the same bursts, the data chunk at an odd offset) and the ASF files `external-ffmpeg-mp3-cbr.asf`, `-mono` and `-vbr` (ffmpeg's `-c copy`, `make_external_asf_fixtures.py`; `AsfRouteTests` holds each file's decoded audio equal to that of its source). `MpegPacketRouteTests` holds each Matroska track's decoded audio equal to that of its own MP2 or MP3 file, and each IEC 61937 file's to that of the elementary stream its burst payloads make; `MpegDecoderFixtureTests` holds their `.decode.json` goldens.

## Not yet covered

- A per-unit check for the audio data: the CRC covers the header and the side information or allocations, not the main data or the sample codes, so damage there fails no check and the frame is measured as decoded. A frame without the protection bit has none at all. A Layer III frame whose main data reach back into a frame whose CRC failed is not withheld for that: only the span after the failed frame is, as after a gap.
- The multilingual channels of the MPEG-2 multichannel extension are read for the CRC and counted, not decoded: no stream without an extension bitstream holds any.
- An extension bitstream, the separate file ISO/IEC 13818-3 allows for data that does not fit the base frame, is never read: a stream whose frames set `ext_bit_stream_present` decodes its two base channels only, and its measurements say in their reason that only those were measured. Layers I and III with the extension (test22 and test23 of ISO/IEC 13818-4) are not read for it either.
- Layer II samples and Layer III Huffman values are not shown as nodes; the report holds figures from them (Coded Bandwidth), not the values.
- The Layer III intensity stereo bound is the frame's lowest intensity band in any granule: which granule or how many granules use intensity stereo is not reported, and the bound is read from the walk's quantized values, not from decoded audio.
- **mp3PRO's and MP3 Surround's enhancement data** are detected, not decoded: both decode as their core or downmix only, since no description or permissively licensed source of the syntax is known.
  - **mp3PRO:** a time-boxed look at seven files of Nero Burning ROM and Thomson's encoder found that the HE-AAC SBR reader cannot read it: a header recurs about once a second, but the data of each frame, read as AAC's `sbr_data` at any bit offset, parses no better than chance, its CRC is not AAC's, and its frames hold 1,152 samples (18 time slots against AAC's 16). Decoding it would need the syntax, a reader of its own and SBR synthesis on 18 slots.
  - **Sources looked at:** AES convention paper 5553 (Dietz, Liljeryd, Kjörling and Kunz, 112th AES Convention, 2002) describes mp3PRO at block-diagram level only (the SBR data in MP3's ancillary data field) and names paper 5560 (Ziegler, Ehret, Ekstrand and Lutzky, the same convention) for the details, which could not be read. Fraunhofer's FDK AAC library (AOSP `platform/external/aac`, read under a clean-room split from its first snapshot to the current head) holds no mp3PRO syntax: its SBR decoder knows no MP3 framing and refuses frames of more than 16 time slots. Thomson's mp3PRO Audio Player 1.1 could serve as a black-box cross-check only (its license allows evaluation).
  - **The fields without decoding** wait for the same description: the size of each frame's enhancement data as a series and a figure of its bitrate and its share of the stream's, beside the MP3 bitrate; the header frames and their fields as nodes; the replicated range in Hz where the band tables are settled. The length field the Thomson patents describe (EP1315148A1, US7334176) is the starting point.
