# DCC-Studio (.mpp)

The audio files of DCC-Studio, a PC program for Digital Compact Cassette (DCC) recorders. They hold PASC, DCC's coding, which is a restricted form of MPEG-1 Layer I. The frames are read, reported and decoded by the MPEG audio parser ([mpeg-audio.md](mpeg-audio.md)); what is not said here is as there. The background article is "PASC and DCC-Studio's files"; the sources are collected in [pasc.md](../design/pasc.md).

**No file written by DCC-Studio itself was available.** The layout is what two independent encoders write, wav2pasc and CrO2 0.5.0; a public source states only the 44.1 kHz form, and CrO2's author has not tested their files in DCC-Studio.

## What is read

- **The first two bytes:** the sampling rate in kHz, little-endian: 32, 44 or 48.
- **Then the frames:** MPEG-1 Layer I, 384 kbit/s, two channels, no CRC, each in a record of one length:

| Sampling rate | Record | Frame | Filling |
|---|---|---|---|
| 32 kHz | 576 bytes | 576 bytes | none |
| 44.1 kHz | 420 bytes | 416 bytes, padding bit clear | 4 bytes, zero |
| 48 kHz | 384 bytes | 384 bytes | none |

- **Tags** before and after the file are found as for MPEG audio.

## Detection

- By structure, never by the extension (`.mpp` is also Musepack's old extension): a rate field of 32, 44 or 48, a Layer I header of the kind above right after it, and frames at the record's length.
- A file needs three such records. Fewer are enough where the rate field agrees with the frames, the data ends within them or just after them, and the frames read well.
- A plain Layer I stream starts with a frame header, never with a rate field, so it is not taken for such a file. A `.mpp` file holds a Layer I chain two bytes in; the two candidates are of the same class, and the one that starts first wins.

## What is reported

- **Format** DCC-Studio; the stream is MPEG-1 Layer I, with the figures, series and graphs of MPEG audio.
- **Sample Rate Field** and, after each frame at 44.1 kHz, a **Record Filling**.
- **Bitrates** are the headers' 384 kbit/s. The filling is not counted, so the file is slightly larger than the bitrate gives at 44.1 kHz.
- **Decoding** for `--measure` and the verification, as for Layer I.
- **Findings:**

| Code | Meaning |
|---|---|
| `dcc-studio.rate-mismatch` | the rate field disagrees with the frames' sampling rate |
| `dcc-studio.filling-not-zero` | a filling holds a byte that is not zero |
| `dcc-studio.padding-bit-set` | a frame sets the padding bit |
| `dcc-studio.record-cut` | a record ends before its length, after a whole frame |

A frame cut short, lost sync and bytes after the last record are reported with the codes of MPEG audio (`mpeg-audio.*`), and the damage rule of [damaged-units.md](../design/damaged-units.md) is that of Layer I.

## Channel layout

Left and right, as the Layer I header's channel mode gives them (stereo, joint stereo or dual channel).

## Encoder detection

None is named. No trait of wav2pasc's or CrO2's frames holds against every other Layer I fixture.

## What is not covered

- The `.lvl` file (level data beside the audio) and the `.trk` file (the files used): neither is read.
- A claim that a plain Layer I stream is PASC: nothing checkable separates them ([pasc.md](../design/pasc.md)).
