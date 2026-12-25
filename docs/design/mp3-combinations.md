# Invalid combinations of MP3 extensions

The design section of the plan item of the same name ([plan.md](../plan.md)). Built in 0.6 as below; "Today" is how it was before.

- **Extensions:** mp3PRO, MP3+V, MP3 Surround (all in Layer III ancillary bytes), mp3HD (an ID3v2 frame before the stream), and MPEG-2 multichannel (in the base frame's ancillary bytes, with an optional extension file).
- **The rule** (the lead, 2026-12-24): what no known encoder can write counts as mutually exclusive and gets a warning. Both parts stay in the report, nothing is called broken.
- **Today** was measured on the branch of the MP3 Surround data and mp3HD work (2026-12-25) with files built from committed fixtures: real streams joined or interleaved in blocks of 10 frames, hand-built frames with two extensions' data in one segment, and hand-built frames for the places where an extension cannot be. Interleaving breaks the bit reservoir at the block borders.

## Where each extension can be

| Extension | Carried by | Known encoders write it at | Elsewhere today |
| --- | --- | --- | --- |
| mp3PRO | MPEG-2 Layer III, core 16, 22.05 or 24 kHz | Thomson's, Coding Technologies' and LAME-X's (`tests/fixtures/mpeg-audio/mp3pro`) | MPEG-1: nothing. MPEG-2.5: named by the signature alone, not decoded as mp3PRO. Layers I and II: nothing |
| MP3+V | MPEG-1 and MPEG-2 Layer III, 16 kHz and up | `lamepv.exe`: half-rate only (MPEG-2). `plusv.exe -b` writes full-rate blocks, but nothing puts them into an MP3 ([mp3v.md](mp3v.md)) | MPEG-2.5, Layers I and II: nothing |
| MP3 Surround | MPEG-1 Layer III, 44.1 or 48 kHz, two channels | Fraunhofer's MP3 Surround encoder 1.5, the MP3 SX converter 1.1.0 (44.1 kHz only) ([mp3-surround.md](mp3-surround.md)) | MPEG-2, 32 kHz, mono, Layers I and II: nothing |
| mp3HD | Before MPEG-1 Layer III, 32, 44.1 or 48 kHz | mp3hdEncoder 1.5.0 ([mp3hd.md](mp3hd.md)) | Any other audio: `mp3hd.unexpected-stream` |
| MC, base frame | MPEG-1 frames of any layer (ISO/IEC 13818-3 2.5) | mctoolame and Philips' encoder for Layer II ([mpeg-audio.md](../formats/mpeg-audio.md#layer-ii-audio-data-and-multichannel)) | Layers I and III: not read ([mpeg2-extension.md](mpeg2-extension.md)) |
| MC, extension file | A second file beside the base stream | The ISO/IEC 13818-4 streams have one; mctoolame writes none | Base file alone: `mpeg-audio.multichannel-in-extension` |

## Pairs

"Joined" is one stream after the other with the same header fields; "one segment" is both extensions' data in one frame's ancillary bytes.

| Pair | Known encoder writes both | Today | Should |
| --- | --- | --- | --- |
| mp3PRO + MP3+V | No. Both can be half-rate, but `lamepv.exe` encodes its own core | Joined or in turns: MP3+V named if its data are among the first 101 frames, the mp3PRO frames are `mp3v-data-invalid`. mp3PRO first for 200 frames: mp3PRO named, MP3+V not seen, its frames are `mp3pro-element-missing` and **lost** (not written). One segment: the one that starts the segment is named, the other unseen | Name the one with more readable frames; warning; the other's frames are written as the core and left out of the measurements. One segment: as today |
| mp3PRO + MP3 Surround | No: MPEG-2 against MPEG-1 | Joined: two streams (`stream-changed`), each named | As today |
| MP3 Surround + MP3+V | No. Full-rate MP3+V is in no encoder's MP3. The converter would add elements behind existing bytes of a 44.1 kHz file, but no writer of such a file exists | Surround named wherever its elements pass (8 verified, 1 in 1,000), MP3+V dropped silently, also where MP3+V holds most frames (30 Surround, 400 MP3+V). In turns or joined: the MP3+V frames are `mp3-surround-element-missing` | Surround stays the name (its CRC-12 verifies it); warning with the count of MP3+V frames; missing-element warning not repeated for those frames |
| mp3HD + mp3PRO | No: mp3HD is MPEG-1 | `mp3hd.unexpected-stream` | As today. Its message says "MPEG-2 Layer III at 44100 Hz" (the output rate): name the core's rate |
| mp3HD + MP3+V, half-rate | No | `mp3hd.unexpected-stream` | As today, with the same rate wording |
| mp3HD + MP3+V, full-rate; mp3HD + MP3 Surround | No | `mp3hd.unexpected-stream`, "no known encoder writes both" | As today |
| mp3HD + MC (base or extension) | No: MC here is Layer II | `mp3hd.unexpected-stream` | As today |
| MC + mp3PRO | No: MPEG-2 LSF has no MC extension | Cannot be in one stream | Nothing |
| MC + MP3+V or MP3 Surround | No: they are Layer III, MC is read in Layer II only. Layer III MC exists (ISO/IEC 13818-4 test23) but is not read | Joined Layer II and Layer III: `stream-changed`, each named | Nothing until Layer III MC is read; then the same warning |
| MC base + MC extension file | Belongs together, no conflict | The base alone, with `multichannel-in-extension` | [mpeg2-extension.md](mpeg2-extension.md) |

## One new finding

`mpeg-audio.unexpected-extension`, warning, one per stream and extension, pointing to the first such frame, with the count of frames:

- **Mixed:** "N frames carry MP3+V data in a stream that is MP3 Surround; no known encoder writes both."
- **Impossible place:** "N frames carry MP3 Surround data, which belong to MPEG-1 Layer III at 44.1 or 48 kHz with two channels; this stream is …" Nothing is decoded from them.

The mp3HD pairs keep `mp3hd.unexpected-stream`.

## What the code needs

- **Evidence that counts:** only what a chance match cannot give: MP3 Surround's CRC-12 (the naming rule's 8 and 1 in 1,000), mp3PRO's CRC-7 (8 elements), MP3+V's whole read from the sync word. Never a signature alone.
- **Naming:** verified MP3 Surround first (as built). Between mp3PRO and MP3+V, the one with more readable frames, not the one seen in the first 101; the MP3+V scan has to look on where mp3PRO reports missing elements.
- **Decoder:** another extension's frames are the core alone and left out of the measurements, never read as the named extension's data. The withheld reason is "another extension's data" (`otherExtension`).
  - A frame without an extension's data takes that reason only within 33 frames of such a stretch (the longest distance of two PlusV Fat Data Blocks).
  - A second part that the other scan never confirms (MP3+V without any Fat Data Block) is not named, and its frames are reported as the named extension's missing elements, which mp3PRO does not write.
- **Impossible places:** MP3 Surround elements in MPEG-2, 32 kHz or mono Layer III, and MP3+V in MPEG-2.5. Layers I and II are **not** searched: it would be a new scan over every Layer II file for data no tool writes there.
- **The gate:** mp3PRO is judged by the stream's first frame. Where that frame holds MP3+V data, the gate waits for the first element whose CRC holds.
- **No split:** a change of extension does not split the stream. The frame headers go on unchanged, so nothing shows that two files were joined; the finding gives the offset.

## Open

- **mp3PRO at MPEG-2.5:** the signature rule names it, the element reader does not take it, and no fixture shows an encoder writing it. Keep the name until that is known.
