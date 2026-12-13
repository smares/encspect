---
id: wma-standard
title: Windows Media Audio, versions 1 and 2
related: wma-superframes, wma-bit-reservoir, wma-frames-and-blocks, wma-exponents, noise-substitution, wma-pro, wma-voice, wma-lossless, waveformatex, asf-container
references: Advanced Systems Format (ASF) Specification, revision 01.20.03, section 11.1.1; docs/design/wma-standard-format.md
---

**The problem.** Music has to be coded at a bitrate a small fraction of the original, and the coder has to decide where the bits are heard. Windows Media Audio is the codec of the Windows Media platform for this.

**What the codec is.** Windows Media Audio is a transform codec, in the family of MP3 and AAC. Version 1 has the format tag 0x0160 and version 2 the tag 0x0161, which the ASF specification lists for the Windows Media Audio 7, 8 and 9 Series. Windows Media Audio 9 Professional, Lossless and Voice are different codecs with their own format tags.

**Encode options.** The codec-specific data of the stream carries a word of encode options. Its bits say whether the exponents are coded with a scale factor codebook or as line spectral pairs, whether superframes use a bit reservoir, whether frames may be divided into blocks of several sizes, and, with variable block lengths, how many sizes there are. The version, the sampling rate, the channels and the bitrate fix the rest: the frame length, whether noise substitution is used, and the widths of some fields.

**What you see in a file.** The analyzer reads the codec-specific data, every superframe, every frame and every block down to the end of its coefficients, with the figures counted over them. Where decoding is asked for, the decoder rebuilds the audio from them: each coefficient is multiplied by its line's exponent and the block's gain, noise fills the bands that were replaced by it, mid/side blocks are summed and differenced, and an inverse transform with overlapped sine windows gives the samples. Its output starts two frames after the first frame where the stream uses the bit reservoir and one frame after where it does not, because the overlap of the first blocks is not complete before.

**Where it is specified.** The ASF specification gives the layout of version 2's type-specific data in section 11.1.1, without the meaning of its fields, and none for version 1; the frame syntax is not part of it. Encspect reads it from a description of the syntax written for it.
