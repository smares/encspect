---
id: encoder-detection
title: Encoder detection and confidence
related: flac-compression-levels, writer-detection, wavpack-blocks, wavpack-sub-blocks, lame-tag, vbri-header, ancillary-data, id3v2, aac-raw-data-blocks, usac, sbr, vorbis-comments, musepack-sv8-packets, asf-metadata
references: mp3guessenc; EncSpot; LAME tag specification (Gabriel Bouvigne); lib/info.c of libvorbis and aoTuV
---

**Why it is possible.** The standards define only decoding; encoders choose freely and leave traces. The [writer](writer-detection), resolved apart, put the stream into the file.

**The evidence, from strongest to weakest:**

- A header naming the encoder: the [LAME tag](lame-tag) (high where its CRC holds, else medium) or Fraunhofer's [VBRI header](vbri-header), which has no CRC and is taken to name Fraunhofer (high).
- A signature in the [ancillary data](ancillary-data): LAME's version text, or an extension (mp3PRO, MP3 Surround).
- Habits (low): in Encspect's test files Shine 3.1.1 never used the bit reservoir or short blocks; a habit counts over 20 or more frames. Where Encspect's test files of other encoders match the same habit, a second evidence line names them: the name is not exclusive.
- In AAC, ffmpeg's or FAAC 1.x's version text in a [fill element](aac-raw-data-blocks) (high); exhale's [xHE-AAC](usac) layout and FAAC 2.x's [SBR](sbr) layout (medium). afconvert (macOS 15.7) writes no text; in Encspect's test files its MP4 files hold an sbtd box (the PCM source of an encode), which with stream type byte 0x14 is taken for Apple's encoder (medium).
- The [comment](vorbis-comments)'s vendor string in Vorbis, Opus and Speex; the version in Musepack ([SV8 packets](musepack-sv8-packets)).
- In WavPack, a new config block or a block checksum, which libwavpack has written since 5.0 ([sub-blocks](wavpack-sub-blocks)) (medium). In WMA, a claim in the file's metadata names an encoder (low); the codec-specific data and padding of versions 1 and 2 are read as stream traits (Microsoft's encoder from its block size and flags, medium; FFmpeg's from the padding of its superframes, medium or high), while Professional and Voice streams are named by metadata alone.
- An [ID3v2](id3v2) TSSE frame, DTS-HD's BUILDVER chunk and ffmpeg's libavcodec ID (`Lavc60.31.102 libvorbis`), low to medium: whatever wrote the tag filled it in.

**Settable fields.** A header field that a user can set (the copyright and original bits, a CRC, the block size, the coefficient precision, a preset) is weak evidence: another tool or another setting writes the same value, so such a trait alone never earns high confidence.

**Not the encoder.** DTS' VERNUM is a revision field, and ffmpeg's muxer version names the writer. A writer of the same name only completes an encoder's version ("FAAC" becomes "FAAC 2.2.0 (6acbe23)").

**Confidence.** High: the encoder signed the file in a way that checks out. Medium: specific but weaker evidence. Low: habits, or text other software may have written. A claim naming another encoder than the stream is a finding.

**What you see.** An Encoder node with its Confidence and Evidence, at the bytes that hold it; for WMA it covers the stream, and the evidence gives the offset.
