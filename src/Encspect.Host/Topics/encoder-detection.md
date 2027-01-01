---
id: encoder-detection
title: Encoder detection and confidence
related: flac-compression-levels, writer-detection, wavpack-blocks, wavpack-sub-blocks, lame-tag, vbri-header, ancillary-data, id3v2, aac-raw-data-blocks, usac, sbr, vorbis-comments, musepack-sv8-packets, asf-metadata
references: mp3guessenc; EncSpot; LAME tag specification (Gabriel Bouvigne); lib/info.c of libvorbis and aoTuV
---

**Why it is possible.** Standards define only decoding; encoders choose freely and leave traces. The [writer](writer-detection), resolved apart, put the stream into the file.

**The evidence, from strongest to weakest:**

- A header naming the encoder: the [LAME tag](lame-tag) (high where its CRC holds, else medium) or Fraunhofer's [VBRI header](vbri-header), which has no CRC and is taken to name Fraunhofer (high).
- A signature in the [ancillary data](ancillary-data): LAME's version text, or an extension (mp3PRO, MP3 Surround).
- Habits (low): in Encspect's test files Shine 3.1.1 never used the bit reservoir or short blocks; a habit counts over 20 or more frames. Other encoders whose test files match the same habit are named in a second evidence line.
- In AAC, ffmpeg's or FAAC 1.x's version text in a [fill element](aac-raw-data-blocks) (high); exhale's [Extended HE-AAC](usac) and FAAC 2.x's [SBR](sbr) layouts and traits of Fraunhofer's FDK encoders (medium). afconvert (macOS 15.7) writes no text; its MP4 files hold an sbtd box and stream type byte 0x14, taken for Apple's encoder (medium).
- The [comment](vorbis-comments)'s vendor string in Vorbis, Opus and Speex; the version in Musepack ([SV8 packets](musepack-sv8-packets)).
- In WavPack, a new config block or a block checksum, which libwavpack has written since 5.0 ([sub-blocks](wavpack-sub-blocks)) (medium). In WMA, a claim in the file's metadata (low) or, for versions 1 and 2, the codec-specific data and padding (Microsoft's encoder, medium; FFmpeg's, medium or high); Professional and Voice, metadata alone.
- An [ID3v2](id3v2) TSSE frame, DTS-HD's BUILDVER chunk and ffmpeg's libavcodec ID (`Lavc60.31.102 libvorbis`), low to medium: whatever wrote the tag filled it in.

**Settable fields.** A header field a user can set (the copyright and original bits, a CRC, a preset) is weak evidence unless the encoder's settings were swept and none writes it, as for Musepack's profile.

**Not the encoder.** DTS' VERNUM is a revision field, and ffmpeg's muxer version names the writer. A writer of the same name only completes an encoder's version ("FAAC" becomes "FAAC 2.2.0 (6acbe23)").

**Confidence.** High: the encoder signed the file in a way that checks out. Medium: specific but weaker evidence. Low: habits, or text other software may have written. A claim naming another encoder than the stream is a finding.

**What you see.** An Encoder node with its Confidence and Evidence, at the bytes that hold it (for WMA, the stream).
