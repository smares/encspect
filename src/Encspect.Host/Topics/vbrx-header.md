---
id: vbrx-header
title: The VBRX header
related: vbri-header, lame-tag, gapless-playback, mp3pro
references: Poikosoft, MP3PRO-VBRI-VBRX.txt (LAME-X repository, commit 922508eb4e210e4d7a989174d42a77085c05d81b); LAME tag specification
---

**What it is.** A private extension of the [VBRI header](vbri-header). LAME-X, Poikosoft's mp3PRO encoder, writes a VBRX header into the first frame, right after the VBRI seek table, to give a player what VBRI lacks: the exact length of the source and the delay and padding for gapless playback. It is no standard; the VBRI header and its seek table stay as they are, so a reader that does not know VBRX loses nothing.

**What it holds.** 56 bytes: the text "VBRX", a version (1), the header's length (56), the number of source samples per channel at full rate, a quality field, and 36 bytes laid out as a [LAME tag](lame-tag) (encoder string, settings, delay and padding, music length and CRC) whose last two bytes are a CRC-16 over the frame's bytes before them, from the frame header on.

**How the figures fit.** The delay and padding count samples of the core (half the full rate in an mp3PRO stream), and half the source samples, rounded up, plus delay and padding give the samples of the audio frames after the header frame. The sample count is exact where the frames only give whole frames, odd counts included.

**What you see in a file.** In Encspect's test files, the LAME-X 4.1.1 encodes with `--mp3pro` (constant and variable bit rate, mono and stereo, 44.1 and 48 kHz sources) all carry a VBRX header, and its plain MP3 encodes carry a Xing or Info header instead. Every one of them has a delay of 1,057 samples and a padding of 747 to 1,055 (Poikosoft's description documents a delay of 1,057 and a padding of at least 529; the analyzer reports another value as stored, with an info finding), the quality field is 60 for constant bit rate and 80 for -V2, and the encoder string is "LAMEX4.1".

**How the analyzer uses it.** The header is used only when it fits its frame, has version 1 and length 56, its CRC-16 holds, its sample count is not 0 and the frames add up. Otherwise a finding says which check failed and the VBRI header stands alone; the audio is never dropped.
