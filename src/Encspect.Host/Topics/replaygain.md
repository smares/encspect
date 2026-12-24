---
id: replaygain
title: ReplayGain
related: stated-gain-and-loudness, lame-tag, global-gain, ape-tag, musepack-sv8-packets, measurements, loudness
references: ReplayGain specification (David Robinson, 2001); ReplayGain 2.0 specification; LAME tag specification (Gabriel Bouvigne); RFC 7845 5.2.1; ID3v2.4.0 native frames 4.11
---

**The problem.** Tracks from different albums and eras are mastered at very different loudness, and listeners keep reaching for the volume.

**How it works.** ReplayGain measures how loud a track sounds, with a model of the ear's sensitivity, and stores the change in level that would play it at a common reference loudness. The original proposal used a reference of 89 dB. Two gains are usual: the track gain, which evens out every track, and the album gain, which applies one change to a whole album, so the loud and quiet tracks within it keep their difference. The peak, a stored amplitude, lets a player avoid clipping when it raises the level. The audio stays unchanged; players apply the gain on playback.

**In MP3 files.** LAME computes ReplayGain while encoding and stores a track ("radio") gain and the peak in its [LAME tag](lame-tag); LAME before 3.95 used a reference of 83 dB, so its gains read 6 dB lower than later versions'. Taggers more often store ReplayGain in APEv2 items (REPLAYGAIN_TRACK_GAIN and so on) or in ID3v2 TXXX frames. MP3Gain instead changes the frames' [global gain](global-gain), which changes the audio data itself, in steps of 1.5 dB.

**Later forms.** Version 2.0 keeps the tags, measures with [ITU-R BS.1770](loudness) and aims at -18 LUFS. Opus has its R128_TRACK_GAIN and R128_ALBUM_GAIN comments, 1/256 dB steps toward -23 LUFS (EBU R 128) on top of the header's output gain, and ID3v2.4 its RVA2 frame, which names no reference level.

**What you see.** Replay Gain and Peak in the LAME tag, and ReplayGain, R128 and RVA2 values in tags. These are stated values, written by whoever tagged the file and not checked here. A loudness or peak the analyzer computes from the decoded audio is a measured figure, another thing; how a tagger found its stored peak is its own choice (see [measurements](measurements)).

**In Musepack.** SV7 stores the track and album gain in its header as an adjustment in hundredths of a dB and the peaks as sample values; SV8 stores them in its ReplayGain packet as loudness and peak in dB, which mpcgain computes after encoding, and mpcdec prints 64.82 dB minus the loudness as the gain ([SV8 packets](musepack-sv8-packets)).
