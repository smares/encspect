---
id: vbrx-header
title: The VBRX header
related: vbri-header, lame-tag, gapless-playback, mp3pro
references: Poikosoft, MP3PRO-VBRI-VBRX.txt (LAME-X repository, commit 922508eb4e210e4d7a989174d42a77085c05d81b); LAME tag specification
---

**What it is.** A private extension of the [VBRI header](vbri-header). LAME-X, Poikosoft's mp3PRO encoder, writes a VBRX header into the first frame, right after the VBRI seek table, to give a player what VBRI lacks: the exact length of the source and the delay and padding for gapless playback. It is no standard; a reader that does not know it loses nothing.

**What it holds.** 56 bytes: the text "VBRX", a version (1), the header's length (56), the source's samples per channel at full rate, a quality field, and 36 bytes laid out as a [LAME tag](lame-tag) whose last two bytes are a CRC-16 over the frame's bytes before them.

**How the figures fit.** Delay and padding count the core's samples (half the full rate in an mp3PRO stream). Half the source samples, rounded up, plus delay and padding give the samples of the audio frames after the header frame, odd counts included.

**What you see in a file.** In Encspect's test files, the LAME-X 4.1.1 encodes with `--mp3pro` all carry a VBRX header; its plain MP3 encodes (constant bit rate and -V2) carry an Info or a Xing header instead. All have a delay of 1,057 and a padding of 670 to 1,055; the quality field is 60 for constant bit rate and 80 for -V2; the encoder string is "LAMEX4.1". A delay other than 1,057 or a padding below 529 is reported as stored, with an info finding.

**How the analyzer uses it.** The block counts when the header fits its frame, has version 1 and length 56 and its CRC-16 holds; the sample count when it is not 0 and the frames add up. The gapless figures are in the samples the stream outputs, twice the stored ones in an mp3PRO stream. Where a check fails, a finding says which, and the VBRI header's figures stand.
