# AAC in LATM and LOAS

Status: steps 1 (the bit shift) and 2 (the reader, the LOAS parser and its fixtures) are built; step 2 also reads version 1, subframes, other data, several programs named and a start mid-stream, and stops at a change of the configuration. Plan item: [AAC in LATM and LOAS](../formats/planned.md#aac-in-latm-and-loas).

- **LATM** is the multiplex: an AudioMuxElement holds access units and, now and then, their configuration (StreamMuxConfig).
- **LOAS** is the synchronization around it: AudioSyncStream puts a sync word and a length before each AudioMuxElement.
- **Sources:** ISO/IEC 14496-3:2019, 1.7 (field sizes checked on the page images) and 1.6.3.10; ETSI TS 101 154 V2.7.1, 6.4.1 and 6.5.1. No source of FFmpeg, fdk-aac or faad2 was read; they ran as programs.
- **Measured** with a throwaway reader written from the tables, on files of the writers [below](#fixtures-and-the-second-decoder) and on two broadcast captures of FFmpeg's sample archive (HE-AAC; AAC LC that changes from stereo to 5.1). The captures stay out of every repository.

## What is read

| Part | Decision |
| --- | --- |
| AudioSyncStream (Table 1.43) | read: sync word 0x2B7 (11 bits), length (13 bits), one AudioMuxElement |
| StreamMuxConfig in band (Table 1.49), versions 0 and 1 | read in full, with its CRC-8 |
| audioMuxVersionA 1 | reserved: a finding, the element is not read |
| Subframes (1 to 64 for each element) | all read, each an access unit |
| Other data | its length is read, the bits are one node |
| Several programs or layers | the headers are read, the first layer of the first program is the stream, the others are named in one finding |
| Access units in chunks (allStreamsSameTimeFraming 0) | named, not read |
| Frame length types 0 and 1 | read |
| Frame length types 3 to 7 (CELP, HVXC) | named, not read; type 2 is reserved |
| EPAudioSyncStream (Table 1.44) | left out: it needs the error protection tool of 1.8, and no writer at hand makes it |
| AudioPointerStream (Table 1.45) | left out: it has no sync word, and its frame length comes from the layer below |

- **Why this is enough:** DVB allows AudioSyncStream only, with version 0, one program, one layer and one subframe (TS 101 154, 6.4.1). Every file measured has that form.
- **The configuration's end:** version 0 doesn't state the AudioSpecificConfig's length, so the parser has to say how many bits it read.
  - bits_to_decode() is then 0 (1.6.3.10), so no backward-compatible SBR or PS signal is looked for. The bits that follow belong to StreamMuxConfig.
  - Where the configuration's end is unknown (an object type that isn't analyzed, epConfig 2 or 3), version 0 can't be read past it: a finding, no units. Version 1 states the length.
- **latmBufferFullness** feeds the existing "Buffer Fullness" figures, 0xFF being the variable-bitrate signal. It comes with each StreamMuxConfig, not with each frame.

## Payloads that are not byte-aligned

An AudioMuxElement starts with one bit, so payloads start anywhere in a byte. In the measured files a frame without a configuration has its payload at bit 1 of a byte, and one with a configuration at bit 3, 5 or 6 (AAC LD, LC, HE-AAC).

**Recommendation:** `MappedBytes` learns a bit shift of 0 to 7.

- **Making one:** `SliceBits(startBit, bitLength)` copies the bits into aligned bytes and keeps the source's ranges and the shift. The copy is at most 8,191 bytes, the longest AudioMuxElement, and lives as long as the unit is read.
- **Nodes:** bit `n` of the copy is bit `n + shift` of the source, so every field keeps its exact place. An access unit's node has its bit position, as `Node.FromBits` gives it, and its offset and length cover the bytes it touches.
- **Ranges** cover whole bytes. Two subframes may share a byte.
- **The AAC parser:** `UnitBytes` carries the shift, and `Unit` keeps it in 3 bits of its packed word, so a record stays at 24 bytes. `UnitStore` keeps bits already and doesn't change.
- **The AudioSpecificConfig** is sliced the same way. Its program config element aligns to the configuration's own start (note to Table 4.2), which the copy makes byte 0.
- **The decoder** gets aligned bytes and doesn't change. The copy is one pass over the input, and decoding is charged as today.
- **Not chosen:** opaque bytes (every field would point to the whole frame, and the AAC parser would place nodes wrongly), or bit offsets in every reader (a change to all kernels for the same result).

## Structure

- **`LatmReader`:** reads one AudioMuxElement, given as `MappedBytes`, with the configuration in force. It returns the access units and knows nothing of sync words or files.
- **`LoasParser`:** a format parser named "LOAS", in `Encspect.Formats.Aac`. It walks the sync frames and hands the units to `AacCodecParser.ReadUnits`, as `AdtsPacketParser` does.
- **Nodes:** each frame's fields are rebuilt from a record when asked for. StreamMuxConfig is a full node where it changes, and one field where it repeats. The cap is that of ADTS, 2,097,152 frames.

## Detection

- **A frame** is a sync word and a length above 0. **A chain** is frames that follow one another with no byte between them.
- **Class 91, at the start** (beside ADTS): three frames, or frames to the exact end of the data, one of them with a StreamMuxConfig that reads and whose payloads end within 7 bits of the frame's end. A chain of 16 frames counts without a configuration, which is then a finding.
- **Class 50, further in:** eight frames, or frames to the end of the data, always with such a configuration. The search covers the first MiB, as for ADTS.
- **Verified frames:** those whose StreamMuxConfig has a CRC-8 that holds. None of the measured files has one.
- **No clash at one offset:** a frame starts with 0x56, ADTS and MPEG audio with 0xFF, AC-3 with 0x0B. A look-alike inside another format's frames starts later or has the lower class.
- **Measured:** the first MiB of 1,920 committed fixtures (134 MB) holds 53,683 single look-alike frames, 21 chains of two and none of three.

## Damage and changes

- **No checksum covers a payload.** Damage shows only in the AAC syntax, as in unprotected ADTS.
- **Lost sync:** the next chain of three frames, or frames to the end, is looked for. The bytes between are a node, `aac.sync-lost`, and the next unit follows a gap, so the measurements leave out what [damaged-units.md](damaged-units.md) says.
- **A payload that runs past its frame,** and a last frame that is cut, are lost units. 8 or more bits left over are a finding, and the unit is still read.
- **A StreamMuxConfig that doesn't read or whose CRC-8 fails** is not used.
  - Where its bits equal the one in force, the frame's units are decoded and count as failing their checksum, so their samples are withheld.
  - Otherwise the frame is lost. The next frames are read with the old configuration, and the payload lengths show whether it fits.
- **Frames before the first StreamMuxConfig** can't be read, as in a recording that starts mid-stream. They keep their nodes, are counted in one Info finding and are in no stream.
- **A change of the AudioSpecificConfig** ends the stream and starts another, under the [rule for raw streams](../architecture.md#stream-changes): `aac.stream-changed`, at most 64 streams. Another buffer fullness, subframe count or other data length is no change.

## Extended HE-AAC and ELD

- **Both need nothing of their own:** the object type comes from the AudioSpecificConfig, and the units go the way they go from MP4. AAC LD too.
- **Extended HE-AAC** has a long configuration (UsacConfig with its DRC) without a stated length in version 0, so its fixtures check the configuration's end. Random access, pre-roll and sync sample checks that rest on MP4's sample groups have nothing to check here.
- **Error resilient AAC** has no ADTS form, so LOAS is the first raw file format for it.

## Raw LATM, and what it prepares

- **Raw LATM without LOAS** has no sync word and isn't recognized as a file. It is only read through a container.
- **Codec IDs:** `aac-loas` for a byte stream with sync words, `aac-latm` for packets of one AudioMuxElement each. The second is registered when a container needs it.
- **WAV, ASF and Matroska's A_MS/ACM:** format tag 0x1602 is named "AAC (LOAS)" today and can route to `aac-loas`. No file with it is at hand, so this waits for one.
- **MPEG transport streams (0.8):** stream type 0x11 carries AudioSyncStream in PES packets (TS 101 154, 4.1.6.1). `LatmReader` already takes frames split over several ranges. Left for that item: walking sync frames over a payload in pieces, which ADTS, AC-3 and MPEG audio need as well.

## Fixtures and the second decoder

| Writer | LC, HE-AAC, HE-AAC v2 | LD, ELD | Extended HE-AAC |
| --- | --- | --- | --- |
| `fdkaac` 1.0.0 (`-f 10`) | yes | yes | no |
| FFmpeg 8.0.1, `latm` muxer | yes, from MP4 without re-encoding | refused | refused |
| `xhe-aac-enc`, example program of fdk-aac v3.0.0 | no | no | yes |

- **To probe with step 2:** whether `afconvert` on macOS writes LOAS for LC, HE-AAC, LD and ELD, which would add a writer that shares no code with fdk-aac.
- **Committed:** short files of all three; `-smc-interval` of FFmpeg's muxer sets how often the configuration comes.
- **Not used:** gpac 2.2.1. Its hierarchical SBR configuration is 3 bits short, its Extended HE-AAC configuration is cut, and `aac-dec` refuses its files.
- **Hand-built,** by a Python script that writes LATM around the access units of MP4 fixtures: version 1 with fill bits, subframes, other data, CRC-8 right and wrong, frame length type 1, two programs, a configuration change, a start mid-stream, lost bytes, a cut end.
- **The strongest check:** the units of such a file, and of FFmpeg's copies, are the MP4 file's units, so their bits, statistics and PCM have to be equal to the MP4 report's.

| Reader | Result on these files |
| --- | --- |
| `aac-dec` of fdk-aac v3.0.0 | decodes LC, HE-AAC, HE-AAC v2, LD, ELD, Extended HE-AAC and both captures |
| `xaacdec` of libxaac | decodes LC, HE-AAC v2, Extended HE-AAC and the HE-AAC capture; stops early on ELD and at the 5.1 change |
| FFmpeg 8.0.1 | decodes LC, HE-AAC, HE-AAC v2 and both captures; not LD, ELD or Extended HE-AAC |
| Microsoft's Media Foundation AAC decoder | not run yet. Its page documents payload type 3 from Windows 8 on: AudioSyncStream only, one program, one layer, LC, HE-AAC and HE-AAC v2, at most 6 channels and 48 kHz |
| Core Audio on macOS 15 | not run yet on LOAS. The [probe](official-decoder-crosschecks.md) found LATM/LOAS among the file types it reads, and decoders for LC, HE-AAC, HE-AAC v2, LD, ELD and Extended HE-AAC |
| MediaInfo 26.01 | names object type, rate, channels and, for SBR, the frame count |
| faad2 | reads none |

- **Recommendation:** `aac-dec` as the second decoder, FFmpeg in the routine cross-check. Core Audio joins through the macOS job of `official-decode.yml`: by the probe's lists it is the only other official decoder for LD, ELD and Extended HE-AAC in LOAS. Microsoft's decoder joins in the Windows job for LC, HE-AAC and HE-AAC v2. Both jobs feed the same decoders from MP4 and ADTS today. The [page](https://learn.microsoft.com/en-us/windows/win32/medfound/aac-decoder) also lists LATM transport streams as not supported, so the first run settles it. The captures are a local check through FFmpeg's stream copy, never a fixture.

## Steps

Each is one pull request with its fixtures, goldens, descriptions, article and docs.

| Step | Content | Size |
| --- | --- | --- |
| 1 | The bit shift in `MappedBytes`, `UnitBytes` and the nodes, and an AudioSpecificConfig without a stated length. No report changes. | small |
| 2 | `LatmReader` and `LoasParser`: detection, nodes, one configuration, lost sync, decoding, LC to Extended HE-AAC | large, the main step |
| 3 | Configuration changes, a start mid-stream, CRC-8, version 1, subframes, other data, several programs named | medium |
| 4 | Buffer fullness, its graph and the survey rows; the cross-checks; the harness of [official-decoder-crosschecks.md](official-decoder-crosschecks.md), which dropped LOAS for want of a parser | small |

Steps 1 to 3 run in order. An article on LATM and LOAS comes with step 2.

## Recordings

- **No broadcast recording is at hand** beyond the two captures (the user, 2027-01-02). They are short (222 and 289 frames), and neither starts mid-frame, so the hand-built files cover that case.
- **A LOAS file of AAC ELD with 5.1 channels** (7,477 frames, 48 kHz, 64 kbit/s) is in the private repository. It states no license, so it is a local check only: `aac-dec` decodes it to its end.
