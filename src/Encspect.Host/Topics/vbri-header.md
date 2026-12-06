---
id: vbri-header
title: The VBRI header
related: xing-header, bitrate-modes, encoder-detection
references: Fraunhofer VBRI header; MediaInfoLib v24.01 File_Mpega.cpp (Header_VBRI)
---

**What it is.** Fraunhofer's encoders write their own header into the first frame of a VBR stream, instead of a [Xing header](xing-header): the text "VBRI" 36 bytes into the frame, followed by a version, a delay, a quality, the stream's byte and frame counts, and a seek table.

**The seek table.** Unlike Xing's table of 100 percentages, the VBRI table lists the bytes each stretch of frames takes, scaled by a factor, with entries of 1 to 4 bytes. A player adds them up to find where a point in time lies.

**What you see.** The header's fields in the first frame, and the counts compared with the frames counted, as for a Xing header. The analyzer takes a VBRI header, which Fraunhofer's encoders write, to name Fraunhofer as the encoder with high confidence. A version other than 1 is reported as a warning, since ffmpeg then ignores the header.

**The delay field.** The header's delay is a number of samples. Encspect's test files show encoders filling it differently:

- Fraunhofer's mp3sEncoder 1.5 stores 1,152 (one frame) in all four `external-fhg-*vbr*` files, whatever their settings.
- Nero Burning ROM 2026 (28.0.1.7, mp3PRO Audio Plugin 28.0.1.3), VBR, 44.1 kHz stereo, same source and settings but the quality: `external-nero-rom-mp3-vbr-highest.mp3` stores 2,353 with quality 100, `external-nero-rom-mp3-vbr-high.mp3` stores 3,505 with quality 75, exactly one frame more.
- Measured on the two Nero files with the source (ffmpeg 8.0.1 and `mpg123 --no-gapless`), both decode with the same lag: ffmpeg, which skips the VBRI frame, 1,201 samples, mpg123, which outputs it as a silent frame, 2,353. Read against these, "highest" stores the frame plus the real delay and "high" one frame too many.

These are observations of the stored value in these files, not a rule. Encspect reports the field as stored and trims nothing with it.
