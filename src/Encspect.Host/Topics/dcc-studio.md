---
id: dcc-studio
title: PASC and DCC-Studio's files
related: mpeg-layers, frame-header, padding, subband-coding
references: ISO/IEC 11172-3 2.4.1.3, 2.4.2.3; DCC Museum forum (2021 and 2024); DCCU, DCCU/DCCU/DCCU.c, its README and history file (MIT); CrO2 0.5.0 (MIT)
---

**The problem.** The Digital Compact Cassette (DCC), Philips' digital successor to the compact cassette, stores sound with a coding called PASC. DCC-Studio was a PC program for DCC recorders, and its audio files hold that coding.

**How it works.** PASC is a restricted form of MPEG-1 Layer I: 384 kbit/s and no CRC, at 32, 44.1 or 48 kHz. Sources disagree on whether it has a single-channel mode beside the two-channel ones; such files are read. Every Layer I decoder can play it, but not every Layer I stream is PASC. At 44.1 kHz the frames are 416 or 420 bytes long, the longer ones by one padding slot of 4 bytes, which in PASC holds only zeros.

**The .mpp file.** It starts with the sampling rate in kHz as a 16-bit little-endian number: 32, 44 or 48. Then come the frames. At 44.1 kHz each sits in a record of 420 bytes, so that a program can find a frame by its number: a 420-byte frame fills it, and a 416-byte one is followed by 4 zero bytes. Some writers clear the padding bit and write every frame with 416 bytes. At 32 and 48 kHz a record is the frame itself. A file named .lvl beside it holds level data; the analyzer does not read it.

**What you see in a file.** The rate field, then one frame after another with a Record Filling after each at 44.1 kHz. The average bitrate shown is the headers' 384 kbit/s.

**What is known and what is not.** A public description gives the 44.1 kHz form. DCCU, a converter for these files, gives all three rates, and its notes report that DCC-Studio imported and opened a 48 kHz file. The encoder CrO2 writes all three, wav2pasc 44.1 and 48 kHz. No file written by DCC-Studio itself was available to the analyzer's authors. A plain Layer I stream with these settings could be PASC, or could come from any Layer I encoder; the analyzer makes no claim either way.
