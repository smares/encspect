---
id: bitrate-modes
title: CBR, VBR and ABR
related: tta-stream, dts-extension-substream, wavpack-hybrid-mode, bit-reservoir, xing-header, lame-tag, padding, adts, musepack-subband-coding
references: ISO/IEC 11172-3 2.4.2.3, 2.4.3.1; LAME documentation; ISO/IEC 14496-3 4.5.3.2, 1.A.3.2.2; ISO/IEC 14496-1 7.2.6.6; ETSI TS 102 114 5.4.2 Table 5-7
---

Every MPEG audio frame states its own bitrate, so a stream can use one bitrate throughout or change it from frame to frame. ISO/IEC 11172-3 does not require a decoder to support a continuously variable bitrate in Layers I and II; Layer III supports it by switching the bitrate index.

**CBR**, constant bitrate, uses the same bitrate in every frame. Frames have nearly the same size, the file's size grows evenly with time, and a player can find any point by simple arithmetic. In Layer III the [bit reservoir](bit-reservoir) still moves bits between frames, so the audio inside a CBR stream is not coded at a constant rate.

**VBR**, variable bitrate, lets the encoder choose each frame's bitrate by what the music needs, typically aiming at a constant quality setting. Simple passages get low bitrates, complex ones high bitrates. The file's size is not known in advance, and since time and bytes no longer grow together, players need help to show the duration and to seek: a [Xing or VBRI header](xing-header) in the first frame.

**ABR**, average bitrate, is a mode of LAME and other encoders: the bitrate varies like VBR but is steered toward a target average, so the file's size is predictable.

**AAC** frames state no bitrate. An [ADTS](adts) buffer fullness of 0x7FF and an average bitrate of 0 in MP4's decoder configuration mark a variable bitrate.

**In DTS** RATE states a targeted bitrate; a stream counts as variable when its frame sizes or targeted rates differ, and with the lossless XLL component ([extension substreams](dts-extension-substream)).

**What you see.** Bitrate Mode in the statistics says whether the frames use more than one bitrate, from the frames themselves. A VBR header alone does not make a file VBR: LAME can write an "Info" header into CBR files too. The LAME tag's VBR Method says which mode the encoder was set to, and the bitrate distribution shows how many frames use each bitrate.

**In TTA** the frames of Encspect's test files differ in length, so the bitrate varies from frame to frame ([TTA](tta-stream)). **In WavPack** hybrid blocks aim at one bitrate ([hybrid mode](wavpack-hybrid-mode)). **In Musepack** SV7 and SV8 frames are as long as their data, so the bitrate always varies ([Musepack subband coding](musepack-subband-coding)).
