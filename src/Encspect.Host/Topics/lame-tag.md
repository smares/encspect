---
id: lame-tag
title: The LAME tag
related: xing-header, gapless-playback, replaygain, encoder-detection, lowpass, ath, noise-shaping
references: LAME tag specification (Gabriel Bouvigne), Mp3 Info Tag revision 1; MediaInfoLib v24.01 File_Mpega.cpp (Header_Xing)
---

**What it is.** LAME extends the [Xing or Info header](xing-header) of the first frame with 36 bytes of its own, specified as the Mp3 Info Tag. It records how the file was made and what a player needs to play it exactly:

- the encoder's version string, nine bytes such as "LAME3.100";
- the bitrate mode ([VBR method](bitrate-modes)), the [lowpass](lowpass), the [ATH type](ath), the [noise shaping](noise-shaping) mode, the stereo mode, the preset and the source sample rate;
- the [encoder delay and padding](gapless-playback), for gapless playback;
- [ReplayGain](replaygain) values and the peak sample;
- an MP3 Gain field for later volume changes;
- the music length and a CRC of the audio frames, and a CRC of the tag itself.

**When it is left out.** At low constant bitrates a frame is too small for the tag, and LAME 3.100 then writes no header frame. In Encspect's test files at 44.1 kHz stereo, it does so at 56 kbps but not at 64. The analyzer does not use the tag's absence, which does not speak against LAME.

**Two CRCs.** Both are CRC-16 with polynomial 0x8005 and reflected bits, not the CRC of MPEG frames. The tag CRC covers the frame up to the CRC field and shows whether the tag is intact; where it fails, readers such as ffmpeg ignore the tag's encoder string and ReplayGain. The music CRC covers the audio frames and shows whether the audio changed after encoding, as when MP3Gain edits the gains.

**Other writers.** ffmpeg writes a LAME tag into the MP3s it creates, with "Lavc" or "Lavf" as its encoder string, the Helix encoder writes one starting "LAMEH", and Velvet MP3 writes "LAME/VMP3".

**What the fields hold.** In Encspect's test files, LAME 3.100 writes the radio gain by default and the peak only with `--replaygain-accurate`, so the peak usually reads Unknown, and no LAME-written file sets the audiophile gain. ffmpeg's tag holds the delay and padding but zero in the other settings fields, which read as the values zero means (stereo mode "Mono", source rate "32 kHz or lower"). The analyzer does not treat them differently.

**What you see.** All fields under LAME Tag, the tag's encoder string as evidence for the [encoder](encoder-detection), and findings where a CRC fails.
