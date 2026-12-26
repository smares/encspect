# DCC-Studio (.mpp)

The audio files of DCC-Studio, a PC program for Digital Compact Cassette (DCC) recorders. They hold PASC, DCC's coding, which is a restricted form of MPEG-1 Layer I. The frames are read, reported and decoded by the MPEG audio parser ([mpeg-audio.md](mpeg-audio.md)); what is not said here is as there. The background article is "PASC and DCC-Studio's files"; the sources are collected in [pasc.md](../design/pasc.md).

**No file written by DCC-Studio itself was available.** The layout rests on a public description of the 44.1 kHz form, on DCCU (a converter between `.mpp` and `.mp1`, MIT: its README, its history file and `DCCU/DCCU/DCCU.c`), and on two encoders:

- **32 kHz:** CrO2 0.5.0 and DCCU.
- **44.1 kHz:** the public description, DCCU, wav2pasc and CrO2.
- **48 kHz:** wav2pasc, CrO2 and DCCU, whose notes report that DCC-Studio imported and opened such a file.

CrO2's author states that their files are not yet tested on hardware or in DCC-Studio. CrO2 writes no `.mpp` in the joint stereo, mixed or mono modes; the test files of those are its `.mp1` frames put into records.

## What is read

- **The first two bytes:** the sampling rate in kHz, little-endian: 32, 44 or 48.
- **Then the frames:** MPEG-1 Layer I, 384 kbit/s, any channel mode, no CRC, each in a record of one length:

| Sampling rate | Record | Frame | Filling |
|---|---|---|---|
| 32 kHz | 576 bytes | 576 bytes | none |
| 44.1 kHz | 420 bytes | 416 bytes and 4 bytes of zero filling, or 420 bytes with the padding bit set | 4 or 0 bytes |
| 48 kHz | 384 bytes | 384 bytes | none |

- **Tags** before and after the file are found as for MPEG audio.

## Detection

- By structure, never by the extension (`.mpp` is also Musepack's old extension): a rate field of 32, 44 or 48, a Layer I header of the kind above right after it, and frames at the record's length.
- A file needs three such records. Fewer are enough where the rate field agrees with the frames, the data ends within them or just after them, and the frames read well.
- At 32 and 48 kHz the rate field must agree with the frames: otherwise the data are a plain stream with two bytes before it.
- Up to eight damaged records at the start are looked past: with a rate field that agrees with them, three records in a row are looked for at the places the record length gives.
- A plain Layer I stream starts with a frame header, never with a rate field, so it is not taken for such a file. A `.mpp` file holds a Layer I chain two bytes in; the two candidates are of the same class, and the one that starts first wins.

## What is reported

- **Format** DCC-Studio; the stream is MPEG-1 Layer I, with the figures, series and graphs of MPEG audio.
- **Sample Rate Field** and, after each 416-byte frame at 44.1 kHz, a **Record Filling**.
- **A change of sampling rate** is read where three records of the new rate follow (or they reach the end), each rate with its record length: a stream per rate, `mpeg-audio.stream-changed`.
- **Bitrates** are the headers' 384 kbit/s. The filling is not counted, so the file is slightly larger than the bitrate gives at 44.1 kHz.
- **Decoding** for `--measure` and the verification, as for Layer I.
- **Findings:**

| Code | Meaning |
|---|---|
| `dcc-studio.rate-mismatch` | the rate field disagrees with the frames' sampling rate |
| `dcc-studio.filling-not-zero` | a filling holds a byte that is not zero |
| `dcc-studio.padding-bit-set` | a frame at 32 or 48 kHz sets the padding bit, for which its record has no room |
| `dcc-studio.record-short` | a record is shorter than its length, before the next one or before the end of the data: which bytes are lost cannot be told, so the frame is read as cut and not measured, also in a file that was cut off inside the filling |
| `dcc-studio.records-lost` | no frame can be read in the first records of the file; the output starts as after a gap, so its first samples are not measured |

A frame cut short, lost sync and bytes after the last record are reported with the codes of MPEG audio (`mpeg-audio.*`), and the damage rule of [damaged-units.md](../design/damaged-units.md) is that of Layer I.

## Channel layout

Left and right, or one channel, as the Layer I header's channel mode gives them (stereo, joint stereo, dual channel or mono). A change of channel mode is read as in MPEG audio (`mpeg-audio.channel-mode-changed`).

Whether PASC has a single-channel mode, and what recorders do with it and with joint stereo, is open: the sources disagree ([pasc.md](../design/pasc.md)). The notes of a test compilation posted in [the thread on joint stereo](https://forum.dccmuseum.com/t/joint-stero-quo-vadis/1910) say that DCC-Studio 1.2's editor rejects mono.

## Encoder detection

None is named. No trait of wav2pasc's or CrO2's frames holds against every other Layer I fixture.

## What is not covered

- The `.lvl` file (level data beside the audio) and the `.trk` file (the files used): neither is read.
- A claim that a plain Layer I stream is PASC: nothing checkable separates them ([pasc.md](../design/pasc.md)).
